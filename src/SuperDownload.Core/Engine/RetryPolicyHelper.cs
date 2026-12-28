using System.Net;
using System.Security.Authentication;
using SuperDownload.Core.Models;

namespace SuperDownload.Core.Engine
{
    public static class RetryPolicyHelper
    {
        // RFC 9113 HTTP/2 error code 0x0b (ENHANCE_YOUR_CALM): server-side flow/rate throttling signal.
        // RFC 9113 HTTP/2 错误码 0x0b (ENHANCE_YOUR_CALM)：服务端发出的流控/限流信号。
        private const long Http2EnhanceYourCalmErrorCode = 0x0b;

        /// <summary>
        /// Determines whether an exception represents a retryable transient fault.
        /// 判断任意异常是否属于可重试的瞬时故障 (Transient Fault)。
        /// </summary>
        public static bool ShouldRetryOnTransient(Exception exception)
        {
            if (IsTlsCertificateError(exception))
            {
                // TLS certificate validation failure is a security-critical fatal error; never blindly retry.
                // TLS 证书校验失败属于安全类致命错误，不可盲目重试。
                return false;
            }

            return exception switch
            {
                DownloadException downloadEx => downloadEx.IsRetryable,
                HttpRequestException httpEx => IsTransientHttpException(httpEx),
                HttpIOException httpIoEx => IsTransientHttpRequestError(httpIoEx.HttpRequestError, httpIoEx),
                // Transient underlying network stream or disk IO interruption (including premature EOF).
                // 底层网络流 / 磁盘 IO 瞬时中断（含流提前结束 Premature EOF）。
                IOException => true,
                // Time-limit exceptions such as header timeouts or read idle timeouts.
                // 响应头超时或读空闲假死超时等时限类异常。
                TimeoutException => true,
                _ => false
            };
        }

        /// <summary>
        /// Determines whether the next retry attempt should downgrade from HTTP/2 or HTTP/3 to HTTP/1.1.
        /// 判断下一次重试是否应从 HTTP/2 或 HTTP/3 自动降级至 HTTP/1.1（例如遇到流重置、GOAWAY、421 或版本协商失败）。
        /// </summary>
        public static bool ShouldFallbackToHttp11(Exception exception) => exception switch
        {
            HttpProtocolException => true,
            HttpIOException { HttpRequestError: HttpRequestError.HttpProtocolError } => true,
            HttpRequestException
            {
                HttpRequestError: HttpRequestError.HttpProtocolError or HttpRequestError.VersionNegotiationError
            } => true,
            DownloadException { StatusCode: HttpStatusCode.MisdirectedRequest } => true,
            _ => false
        };

        /// <summary>
        /// Detects HTTP/2 ENHANCE_YOUR_CALM (0x0b) protocol errors, which should trigger concurrency throttling like HTTP 429.
        /// 检测 HTTP/2 ENHANCE_YOUR_CALM (0x0b) 协议限流信号，应按 HTTP 429 同等策略触发降并发。
        /// </summary>
        public static bool IsHttp2EnhanceYourCalm(Exception exception)
        {
            for (var current = exception; current != null; current = current.InnerException)
            {
                if (current is HttpProtocolException protoEx && protoEx.ErrorCode == Http2EnhanceYourCalmErrorCode)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Determines whether an ETag string is a strong ETag (non-empty and not prefixed with weak validator W/).
        /// 判断 ETag 是否为强 ETag（非空且不以弱校验前缀 W/ 开头）。
        /// </summary>
        public static bool IsStrongEtag(string? etag) =>
            !string.IsNullOrWhiteSpace(etag) &&
            !etag.TrimStart().StartsWith("W/", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Detects TLS/SSL certificate validation failures in the exception chain.
        /// 检测异常链中是否存在 TLS/SSL 证书校验失败（证书无效、过期或域名不匹配）。
        /// </summary>
        public static bool IsTlsCertificateError(Exception? exception)
        {
            for (var current = exception; current != null; current = current.InnerException)
            {
                if (current is AuthenticationException)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Extracts an optional server-suggested retry delay from a retryable exception (e.g., 429 / 503 Retry-After).
        /// 从可重试异常中提取服务端建议的重试延迟（如 429 / 503 的 Retry-After）。
        /// </summary>
        public static TimeSpan? GetRetryAfterHint(Exception exception) =>
            exception is DownloadException downloadEx ? downloadEx.RetryAfter : null;

        /// <summary>
        /// Detects transient connection-abort / HTTP/2 stream reset errors that commonly occur in bursts when a shared
        /// HTTP/2 connection receives GOAWAY or RST_STREAM under high concurrency.
        /// 检测共享 HTTP/2 连接收到 GOAWAY / RST_STREAM 时常集中爆发的连接中止或流重置类异常。
        /// </summary>
        public static bool IsConnectionResetOrAbort(Exception exception) => exception switch
        {
            HttpProtocolException => true,
            HttpIOException { HttpRequestError: HttpRequestError.HttpProtocolError or HttpRequestError.ResponseEnded } => true,
            HttpRequestException
            {
                StatusCode: null,
                HttpRequestError: HttpRequestError.HttpProtocolError
                    or HttpRequestError.ConnectionError
                    or HttpRequestError.ResponseEnded
                    or HttpRequestError.Unknown
            } => true,
            IOException => true,
            _ => false
        };

        /// <summary>
        /// Calculates retry delay, honoring server Retry-After when present, or falling back to exponential backoff with half-jitter.
        /// When a burst of simultaneous connection resets is detected, spreads retries across a wider jitter window to avoid thundering-herd reconnects.
        /// 计算重试延迟：优先遵循服务端 Retry-After 指示，否则使用带随机半抖动的指数退避；
        /// 当检测到同批次集中断连风暴时，会按爆发规模拉宽随机退避窗口以避免百个分块同时重连。
        /// </summary>
        public static TimeSpan CalculateDelay(
            int retryCount,
            DownloadOption options,
            TimeSpan? retryAfter = null,
            int burstCount = 0,
            TimeSpan? maxRetryDelayOverride = null)
        {
            TimeSpan effectiveMaxRetryDelay = maxRetryDelayOverride is TimeSpan ov && ov > TimeSpan.Zero
                ? ov
                : options.MaxRetryDelay;

            if (retryAfter is TimeSpan serverDelay && serverDelay > TimeSpan.Zero)
            {
                // Add small positive jitter (0% - 15%) to spread out concurrent workers resuming after Retry-After.
                // 在 Retry-After 基础上叠加少量正向抖动（0% ~ 15%），避免并发 Worker 在同一毫秒同时重连。
                double jitterFactor = 1.0 + Random.Shared.NextDouble() * 0.15;
                TimeSpan maxAllowed = TimeSpan.FromTicks(Math.Max(effectiveMaxRetryDelay.Ticks, TimeSpan.FromMinutes(2).Ticks));
                double seconds = Math.Min(serverDelay.TotalSeconds * jitterFactor, maxAllowed.TotalSeconds);
                return TimeSpan.FromSeconds(seconds);
            }

            // Exponential backoff: 1s, 2s, 4s, 8s ... capped at MaxRetryDelay.
            // 指数退避：1s, 2s, 4s, 8s ... 并以 MaxRetryDelay 封顶。
            double exponentialSeconds = Math.Pow(2, retryCount - 1);
            double cappedSeconds = Math.Min(exponentialSeconds, effectiveMaxRetryDelay.TotalSeconds);

            // Half-jitter: sample uniformly in [0.5 * delay, delay] to spread out reconnect spikes.
            // 半抖动：在 [0.5 * delay, delay] 区间内取随机值以分散重连峰值。
            double jitteredSeconds = cappedSeconds * (0.5 + Random.Shared.NextDouble() * 0.5);

            // During a connection-reset burst (e.g. HTTP/2 GOAWAY hitting dozens of streams at once),
            // spread retries across a broader random window so workers stagger reconnects instead of colliding again.
            // 发生集中断连风暴（如 HTTP/2 GOAWAY 同时击中数十条流）时，额外叠加分散抖动以避免再次同时冲击同一连接。
            if (burstCount >= 4)
            {
                double maxExtraSpread = Math.Min(3.5, 0.5 + burstCount * 0.04);
                double extraSeconds = Random.Shared.NextDouble() * maxExtraSpread;
                jitteredSeconds = Math.Min(jitteredSeconds + extraSeconds, effectiveMaxRetryDelay.TotalSeconds);
            }

            return TimeSpan.FromSeconds(jitteredSeconds);
        }

        /// <summary>
        /// Parses Retry-After (Delta or HTTP-Date) and X-RateLimit-Reset response headers.
        /// 解析响应头中的 Retry-After（秒数或绝对时间）以及 X-RateLimit-Reset 限流重置时间。
        /// </summary>
        public static TimeSpan? TryGetRetryAfterDelay(HttpResponseMessage response)
        {
            var retryAfter = response.Headers.RetryAfter;
            if (retryAfter != null)
            {
                if (retryAfter.Delta is TimeSpan delta && delta > TimeSpan.Zero)
                {
                    return delta;
                }

                if (retryAfter.Date is DateTimeOffset date)
                {
                    TimeSpan untilDate = date - DateTimeOffset.UtcNow;
                    if (untilDate > TimeSpan.Zero)
                    {
                        return untilDate;
                    }
                }
            }

            if (response.Headers.TryGetValues("X-RateLimit-Reset", out var resetValues))
            {
                string? raw = resetValues.FirstOrDefault()?.Trim();
                if (long.TryParse(raw, out long numericValue) && numericValue > 0)
                {
                    // Distinguish Unix epoch timestamp (>= 1_000_000_000) from relative delay in seconds.
                    // 区分 Unix 时间戳（>= 10 亿）与相对秒数延迟。
                    if (numericValue >= 1_000_000_000L)
                    {
                        TimeSpan untilReset = DateTimeOffset.FromUnixTimeSeconds(numericValue) - DateTimeOffset.UtcNow;
                        if (untilReset > TimeSpan.Zero)
                        {
                            return untilReset;
                        }
                    }
                    else
                    {
                        return TimeSpan.FromSeconds(numericValue);
                    }
                }
            }

            return null;
        }

        public static bool IsTransientHttpException(HttpRequestException requestException)
        {
            if (IsTlsCertificateError(requestException))
            {
                return false;
            }

            if (requestException.StatusCode is HttpStatusCode statusCode)
            {
                return IsTransientStatusCode(statusCode);
            }

            return IsTransientHttpRequestError(requestException.HttpRequestError, requestException);
        }

        /// <summary>
        /// Classifies .NET 8+ <see cref="HttpRequestError"/> values into transient retryable vs fail-fast fatal faults.
        /// 基于 .NET 8+ 原生 <see cref="HttpRequestError"/> 枚举区分可重试瞬态故障与不可重试致命故障。
        /// </summary>
        public static bool IsTransientHttpRequestError(HttpRequestError error, Exception exception) => error switch
        {
            HttpRequestError.NameResolutionError => true,
            HttpRequestError.ConnectionError => true,
            HttpRequestError.ProxyTunnelError => true,
            HttpRequestError.ResponseEnded => true,
            HttpRequestError.HttpProtocolError => true,
            HttpRequestError.VersionNegotiationError => true,
            HttpRequestError.SecureConnectionError => !IsTlsCertificateError(exception),
            HttpRequestError.UserAuthenticationError => false,
            HttpRequestError.ConfigurationLimitExceeded => false,
            HttpRequestError.ExtendedConnectNotSupported => false,
            HttpRequestError.InvalidResponse => false,
            _ => !IsTlsCertificateError(exception)
        };

        public static bool IsTransientStatusCode(HttpStatusCode statusCode)
        {
            int code = (int)statusCode;
            return code switch
            {
                408 => true, // Request Timeout
                421 => true, // Misdirected Request (retry on fresh HTTP/1.1 connection)
                425 => true, // Too Early
                429 => true, // Too Many Requests
                499 => true, // Client Closed Request (upstream proxy/CDN transient)
                500 => true, // Internal Server Error
                502 => true, // Bad Gateway
                503 => true, // Service Unavailable
                504 => true, // Gateway Timeout
                >= 520 and <= 524 => true, // Cloudflare / CDN origin transient errors
                530 => true, // Cloudflare Origin DNS Error (bounded retries)
                >= 600 and <= 699 => true, // Non-standard CDN/edge synthetic transient errors (e.g., Fastly/Varnish 618)
                _ => false
            };
        }

        /// <summary>
        /// Classifies a non-success HTTP status code into a structured <see cref="DownloadException"/>.
        /// 将非成功 HTTP 状态码分类并构建为结构化的 <see cref="DownloadException"/>。
        /// </summary>
        public static DownloadException CreateHttpStatusException(HttpResponseMessage response, string? contextLabel = null)
        {
            HttpStatusCode statusCode = response.StatusCode;
            int code = (int)statusCode;
            string prefix = string.IsNullOrWhiteSpace(contextLabel) ? string.Empty : $"[{contextLabel}] ";
            TimeSpan? retryAfter = TryGetRetryAfterDelay(response);

            return code switch
            {
                // 3xx unhandled redirects / 304
                304 => new DownloadException(
                    DownloadErrorCategory.ProtocolViolation,
                    $"{prefix}HTTP 304 Not Modified received unexpectedly during download (empty response body).",
                    statusCode,
                    isRetryable: false),

                >= 300 and < 400 => new DownloadException(
                    DownloadErrorCategory.RedirectError,
                    $"{prefix}HTTP {code} {statusCode} redirect could not be followed (possible redirect loop or HTTPS-to-HTTP downgrade).",
                    statusCode,
                    isRetryable: false),

                // 4xx transient / rate-limited
                408 => new DownloadException(
                    DownloadErrorCategory.ServerTransient,
                    $"{prefix}HTTP 408 Request Timeout.",
                    statusCode,
                    isRetryable: true,
                    retryAfter: retryAfter),

                421 => new DownloadException(
                    DownloadErrorCategory.ServerTransient,
                    $"{prefix}HTTP 421 Misdirected Request (HTTP/2 connection coalescing mismatch; will retry on HTTP/1.1).",
                    statusCode,
                    isRetryable: true,
                    retryAfter: retryAfter),

                425 => new DownloadException(
                    DownloadErrorCategory.ServerTransient,
                    $"{prefix}HTTP 425 Too Early.",
                    statusCode,
                    isRetryable: true,
                    retryAfter: retryAfter),

                429 => new RateLimitedException(
                    $"{prefix}HTTP 429 Too Many Requests (rate limited by server/CDN).",
                    retryAfter),

                499 => new DownloadException(
                    DownloadErrorCategory.ServerTransient,
                    $"{prefix}HTTP 499 Client Closed Request reported by upstream proxy/CDN.",
                    statusCode,
                    isRetryable: true,
                    retryAfter: retryAfter),

                // 4xx resource consistency / range conflicts
                412 => new ResourceChangedException(
                    $"{prefix}HTTP 412 Precondition Failed: remote file changed since download started.",
                    statusCode),

                416 => new ResourceChangedException(
                    $"{prefix}HTTP 416 Range Not Satisfiable: requested byte range exceeds remote file size.",
                    statusCode),

                // 4xx fatal fail-fast errors
                400 => new DownloadException(
                    DownloadErrorCategory.FatalClientError,
                    $"{prefix}HTTP 400 Bad Request: invalid URL or malformed request headers.",
                    statusCode,
                    isRetryable: false),

                401 => new DownloadException(
                    DownloadErrorCategory.FatalClientError,
                    $"{prefix}HTTP 401 Unauthorized: authentication credentials or token required/expired.",
                    statusCode,
                    isRetryable: false),

                403 => new DownloadException(
                    DownloadErrorCategory.FatalClientError,
                    $"{prefix}HTTP 403 Forbidden: access denied (check Referer, User-Agent, cookies, or signed URL expiry).",
                    statusCode,
                    isRetryable: false),

                404 => new DownloadException(
                    DownloadErrorCategory.FatalClientError,
                    $"{prefix}HTTP 404 Not Found: remote file does not exist.",
                    statusCode,
                    isRetryable: false),

                405 => new DownloadException(
                    DownloadErrorCategory.FatalClientError,
                    $"{prefix}HTTP 405 Method Not Allowed.",
                    statusCode,
                    isRetryable: false),

                407 => new DownloadException(
                    DownloadErrorCategory.FatalClientError,
                    $"{prefix}HTTP 407 Proxy Authentication Required: configure proxy credentials.",
                    statusCode,
                    isRetryable: false),

                410 => new DownloadException(
                    DownloadErrorCategory.FatalClientError,
                    $"{prefix}HTTP 410 Gone: remote resource has been permanently removed.",
                    statusCode,
                    isRetryable: false),

                451 => new DownloadException(
                    DownloadErrorCategory.FatalClientError,
                    $"{prefix}HTTP 451 Unavailable For Legal Reasons.",
                    statusCode,
                    isRetryable: false),

                // 5xx standard & CDN transient errors
                500 or 502 or 503 or 504 or (>= 520 and <= 524) or 530 => new DownloadException(
                    DownloadErrorCategory.ServerTransient,
                    $"{prefix}HTTP {code} {statusCode}: transient upstream/CDN server error.",
                    statusCode,
                    isRetryable: true,
                    retryAfter: retryAfter),

                // 5xx CDN origin SSL fatal errors (Cloudflare 525 / 526)
                525 => new DownloadException(
                    DownloadErrorCategory.TlsCertificateError,
                    $"{prefix}HTTP 525 SSL Handshake Failed between CDN and origin server.",
                    statusCode,
                    isRetryable: false),

                526 => new DownloadException(
                    DownloadErrorCategory.TlsCertificateError,
                    $"{prefix}HTTP 526 Invalid SSL Certificate on origin server.",
                    statusCode,
                    isRetryable: false),

                // 5xx quota / fatal / special errors
                501 => new DownloadException(
                    DownloadErrorCategory.FatalClientError,
                    $"{prefix}HTTP 501 Not Implemented: server does not support the requested method or feature.",
                    statusCode,
                    isRetryable: false),

                505 => new DownloadException(
                    DownloadErrorCategory.FatalClientError,
                    $"{prefix}HTTP 505 HTTP Version Not Supported.",
                    statusCode,
                    isRetryable: false),

                509 => new DownloadException(
                    DownloadErrorCategory.FatalClientError,
                    $"{prefix}HTTP 509 Bandwidth Limit Exceeded: remote host bandwidth quota exhausted.",
                    statusCode,
                    isRetryable: false),

                511 => new DownloadException(
                    DownloadErrorCategory.FatalClientError,
                    $"{prefix}HTTP 511 Network Authentication Required: complete captive portal / Wi-Fi login first.",
                    statusCode,
                    isRetryable: false),

                // 6xx non-standard CDN/edge synthetic transient status codes (e.g., Fastly/Varnish 618)
                >= 600 and <= 699 => new DownloadException(
                    DownloadErrorCategory.ServerTransient,
                    $"{prefix}HTTP {code}: transient non-standard CDN/edge status.",
                    statusCode,
                    isRetryable: true,
                    retryAfter: retryAfter),

                _ => new DownloadException(
                    DownloadErrorCategory.FatalClientError,
                    $"{prefix}Unexpected HTTP status {code} {statusCode}.",
                    statusCode,
                    isRetryable: false)
            };
        }

        /// <summary>
        /// Performs strict pre-flight validation on a ranged chunk HTTP response before any bytes are written to disk.
        /// 在写入任何磁盘字节前，对分块 Range HTTP 响应执行严格的前置协议与一致性校验。
        /// </summary>
        public static void ValidateChunkResponse(
            HttpResponseMessage response,
            int chunkIndex,
            long requestedStart,
            string? expectedEtag = null,
            string? expectedMimeType = null,
            long? expectedTotalLength = null,
            DateTime? expectedLastModifiedUtc = null)
        {
            string label = $"Chunk #{chunkIndex}";

            if (!response.IsSuccessStatusCode)
            {
                throw CreateHttpStatusException(response, label);
            }

            if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.ResetContent)
            {
                throw new DownloadException(
                    DownloadErrorCategory.ProtocolViolation,
                    $"[{label}] HTTP {(int)response.StatusCode} {response.StatusCode} returned empty body; cannot download chunk.",
                    response.StatusCode,
                    isRetryable: false);
            }

            // 200 OK when Range was requested means the server ignored Range; trigger single-stream fallback.
            // 携带 Range 头却返回 200 OK，说明服务端不支持分片，必须阻断并发分块并触发单流降级。
            if (response.StatusCode == HttpStatusCode.OK)
            {
                throw new RangeNotSupportedException(
                    $"[{label}] Server returned HTTP 200 OK instead of 206 Partial Content; falling back to single-stream download.");
            }

            if (response.StatusCode != HttpStatusCode.PartialContent)
            {
                throw new DownloadException(
                    DownloadErrorCategory.ProtocolViolation,
                    $"[{label}] Expected HTTP 206 Partial Content, but received {(int)response.StatusCode} {response.StatusCode}.",
                    response.StatusCode,
                    isRetryable: false);
            }

            // Reject compressed 206 chunk responses (gzip/br/deflate) because byte offsets cannot map safely to decompressed payloads.
            // 拒绝带压缩编码（gzip/br/deflate）的 206 分块响应，防止字节偏移量与解压后数据错位写坏文件，触发单流降级。
            if (HasNonIdentityContentEncoding(response))
            {
                string encodings = string.Join(", ", response.Content.Headers.ContentEncoding);
                throw new RangeNotSupportedException(
                    $"[{label}] Server returned compressed 206 chunk (Content-Encoding: {encodings}); falling back to single-stream download.",
                    response.StatusCode);
            }

            // Reject multipart/byteranges wrapper so MIME boundary text is never written directly into the binary file.
            // 拒绝 multipart/byteranges 响应包装，防止将 MIME 分隔符写入目标文件造成损坏。
            string? mediaType = response.Content.Headers.ContentType?.MediaType;
            if (string.Equals(mediaType, "multipart/byteranges", StringComparison.OrdinalIgnoreCase))
            {
                throw new DownloadException(
                    DownloadErrorCategory.ProtocolViolation,
                    $"[{label}] Unexpected multipart/byteranges response for single byte-range request.",
                    response.StatusCode,
                    isRetryable: false);
            }

            // Strictly validate Content-Range presence, starting offset, and total length consistency.
            // 严格校验 Content-Range 标头存在性、起始偏移量及总长度一致性，杜绝数据错位写坏文件。
            var contentRange = response.Content.Headers.ContentRange;
            if (contentRange?.From is not long actualFrom)
            {
                throw new DownloadException(
                    DownloadErrorCategory.ProtocolViolation,
                    $"[{label}] Missing or invalid Content-Range header in HTTP 206 response.",
                    response.StatusCode,
                    isRetryable: false,
                    innerException: new InvalidDataException($"Missing Content-Range header for {label}."));
            }

            if (actualFrom != requestedStart)
            {
                throw new DownloadException(
                    DownloadErrorCategory.ProtocolViolation,
                    $"[{label}] Content-Range start mismatch: expected {requestedStart}, got {actualFrom}.",
                    response.StatusCode,
                    isRetryable: false,
                    innerException: new InvalidDataException($"Content-Range mismatch for {label}."));
            }

            if (expectedTotalLength is > 0 &&
                contentRange.Length is long actualTotalLength &&
                actualTotalLength != expectedTotalLength.Value)
            {
                throw new ResourceChangedException(
                    $"[{label}] Remote file total length drifted ({expectedTotalLength.Value} -> {actualTotalLength}); remote file was modified and must be restarted.",
                    response.StatusCode);
            }

            ValidateContentTypeNotHijacked(response, expectedMimeType, label);
            ValidateResourceConsistency(response, expectedEtag, expectedLastModifiedUtc, label);
        }

        /// <summary>
        /// Validates a single-stream download response before streaming bytes to disk.
        /// 在单流下载写盘前校验 HTTP 响应状态码与内容类型。
        /// </summary>
        public static void ValidateSingleStreamResponse(
            HttpResponseMessage response,
            string? expectedMimeType = null)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw CreateHttpStatusException(response, "SingleStream");
            }

            if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.ResetContent)
            {
                throw new DownloadException(
                    DownloadErrorCategory.ProtocolViolation,
                    $"[SingleStream] HTTP {(int)response.StatusCode} {response.StatusCode} returned empty body.",
                    response.StatusCode,
                    isRetryable: false);
            }

            ValidateContentTypeNotHijacked(response, expectedMimeType, "SingleStream");
        }

        private static bool HasNonIdentityContentEncoding(HttpResponseMessage response)
        {
            foreach (string encoding in response.Content.Headers.ContentEncoding)
            {
                if (!string.IsNullOrWhiteSpace(encoding) &&
                    !string.Equals(encoding, "identity", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static void ValidateContentTypeNotHijacked(
            HttpResponseMessage response,
            string? expectedMimeType,
            string label)
        {
            string? actualMediaType = response.Content.Headers.ContentType?.MediaType;
            if (string.IsNullOrWhiteSpace(actualMediaType))
            {
                return;
            }

            bool responseIsHtml = string.Equals(actualMediaType, "text/html", StringComparison.OrdinalIgnoreCase);
            bool expectedIsHtml = !string.IsNullOrWhiteSpace(expectedMimeType) &&
                                  expectedMimeType.Contains("html", StringComparison.OrdinalIgnoreCase);

            if (responseIsHtml && !expectedIsHtml)
            {
                throw new DownloadException(
                    DownloadErrorCategory.ProtocolViolation,
                    $"[{label}] Response Content-Type unexpectedly changed to text/html (possible captive portal login page or expired authentication).",
                    response.StatusCode,
                    isRetryable: false);
            }
        }

        private static void ValidateResourceConsistency(
            HttpResponseMessage response,
            string? expectedEtag,
            DateTime? expectedLastModifiedUtc,
            string label)
        {
            // Enforce strict ETag comparison only when both expected and response ETags are strong validators (non-weak).
            // 仅当预期与响应 ETag 均为强校验器（非 W/ 弱 ETag）时执行严格 ETag 一致性校验。
            var responseEtagHeader = response.Headers.ETag;
            if (IsStrongEtag(expectedEtag) &&
                responseEtagHeader is { IsWeak: false } &&
                !string.IsNullOrWhiteSpace(responseEtagHeader.Tag))
            {
                if (!string.Equals(expectedEtag, responseEtagHeader.Tag, StringComparison.Ordinal))
                {
                    throw new ResourceChangedException(
                        $"[{label}] Remote ETag changed ({expectedEtag} -> {responseEtagHeader.Tag}); remote file was modified and must be restarted.",
                        response.StatusCode);
                }

                return;
            }

            // Fallback to Last-Modified check when ETag is absent or weak.
            // 当 ETag 缺失或为弱 ETag 时，回退使用 Last-Modified 辅助校验远端文件是否变更。
            if (expectedLastModifiedUtc is DateTime expectedLm &&
                expectedLm != default &&
                response.Content.Headers.LastModified is DateTimeOffset responseLm)
            {
                if (Math.Abs((responseLm.UtcDateTime - expectedLm).TotalSeconds) > 1.0)
                {
                    throw new ResourceChangedException(
                        $"[{label}] Remote Last-Modified changed ({expectedLm:O} -> {responseLm.UtcDateTime:O}); remote file was modified and must be restarted.",
                        response.StatusCode);
                }
            }
        }
    }
}
