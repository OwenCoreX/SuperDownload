using System.Net;
using System.Security.Authentication;
using SuperDownload.Core.Models;

namespace SuperDownload.Core.Engine.Helpers
{
    public static class RetryPolicyHelper
    {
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
        /// Calculates retry delay, honoring server Retry-After when present, or falling back to exponential backoff with half-jitter.
        /// 计算重试延迟：优先遵循服务端 Retry-After 指示，否则使用带随机半抖动的指数退避。
        /// </summary>
        public static TimeSpan CalculateDelay(int retryCount, DownloadOption options, TimeSpan? retryAfter = null)
        {
            if (retryAfter is TimeSpan serverDelay && serverDelay > TimeSpan.Zero)
            {
                // Add small positive jitter (0% - 15%) to spread out concurrent workers resuming after Retry-After.
                // 在 Retry-After 基础上叠加少量正向抖动（0% ~ 15%），避免并发 Worker 在同一毫秒同时重连。
                double jitterFactor = 1.0 + Random.Shared.NextDouble() * 0.15;
                TimeSpan maxAllowed = TimeSpan.FromTicks(Math.Max(options.MaxRetryDelay.Ticks, TimeSpan.FromMinutes(2).Ticks));
                double seconds = Math.Min(serverDelay.TotalSeconds * jitterFactor, maxAllowed.TotalSeconds);
                return TimeSpan.FromSeconds(seconds);
            }

            // Exponential backoff: 1s, 2s, 4s, 8s ... capped at MaxRetryDelay.
            // 指数退避：1s, 2s, 4s, 8s ... 并以 MaxRetryDelay 封顶。
            double exponentialSeconds = Math.Pow(2, retryCount - 1);
            double cappedSeconds = Math.Min(exponentialSeconds, options.MaxRetryDelay.TotalSeconds);

            // Half-jitter: sample uniformly in [0.5 * delay, delay] to spread out reconnect spikes.
            // 半抖动：在 [0.5 * delay, delay] 区间内取随机值以分散重连峰值。
            double jitteredSeconds = cappedSeconds * (0.5 + Random.Shared.NextDouble() * 0.5);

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

            if (requestException.StatusCode is not HttpStatusCode statusCode)
            {
                // Missing HTTP status code usually indicates a lower-level transport error (DNS, TCP reset, premature disconnect).
                // 没有 HTTP 状态码通常意味着底层传输异常（DNS、TCP 重置、连接意外断开等）。
                return true;
            }

            return IsTransientStatusCode(statusCode);
        }

        public static bool IsTransientStatusCode(HttpStatusCode statusCode)
        {
            int code = (int)statusCode;
            return code switch
            {
                408 => true, // Request Timeout
                425 => true, // Too Early
                429 => true, // Too Many Requests
                500 => true, // Internal Server Error
                502 => true, // Bad Gateway
                503 => true, // Service Unavailable
                504 => true, // Gateway Timeout
                >= 520 and <= 524 => true, // Cloudflare / CDN origin transient errors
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

                425 => new DownloadException(
                    DownloadErrorCategory.ServerTransient,
                    $"{prefix}HTTP 425 Too Early.",
                    statusCode,
                    isRetryable: true,
                    retryAfter: retryAfter),

                429 => new RateLimitedException(
                    $"{prefix}HTTP 429 Too Many Requests (rate limited by server/CDN).",
                    retryAfter),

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
                500 or 502 or 503 or 504 or (>= 520 and <= 524) => new DownloadException(
                    DownloadErrorCategory.ServerTransient,
                    $"{prefix}HTTP {code} {statusCode}: transient upstream/CDN server error.",
                    statusCode,
                    isRetryable: true,
                    retryAfter: retryAfter),

                // 5xx fatal / special errors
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

                511 => new DownloadException(
                    DownloadErrorCategory.FatalClientError,
                    $"{prefix}HTTP 511 Network Authentication Required: complete captive portal / Wi-Fi login first.",
                    statusCode,
                    isRetryable: false),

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
            string? expectedMimeType = null)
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

            // Strictly validate Content-Range presence and starting offset to prevent file corruption.
            // 严格校验 Content-Range 标头存在性及起始偏移量，杜绝数据错位写坏文件。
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

            ValidateContentTypeNotHijacked(response, expectedMimeType, label);
            ValidateEtagConsistency(response, expectedEtag, label);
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

        private static void ValidateEtagConsistency(
            HttpResponseMessage response,
            string? expectedEtag,
            string label)
        {
            if (string.IsNullOrWhiteSpace(expectedEtag))
            {
                return;
            }

            string? responseEtag = response.Headers.ETag?.Tag;
            if (!string.IsNullOrWhiteSpace(responseEtag) &&
                !string.Equals(expectedEtag, responseEtag, StringComparison.Ordinal))
            {
                throw new ResourceChangedException(
                    $"[{label}] Remote ETag changed ({expectedEtag} -> {responseEtag}); remote file was modified and must be restarted.",
                    response.StatusCode);
            }
        }
    }
}
