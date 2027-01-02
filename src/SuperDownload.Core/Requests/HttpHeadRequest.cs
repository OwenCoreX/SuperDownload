using System.Net;
using System.Net.Http.Headers;
using System.Net.Http;
using System;
using System.Buffers;
using System.Text;
using System.Text.RegularExpressions;
using System.Web;
using SuperDownload.Core.Engine;
using SuperDownload.Core.Helpers;
using SuperDownload.Core.Strings;
using Microsoft.AspNetCore.StaticFiles;
using SuperDownload.Core.Models;

namespace SuperDownload.Core.Requests
{
    public class HttpHeadRequest
    {
        private readonly HttpClient _httpClient;
        private readonly TimeSpan _headerTimeout;
        private readonly int _maxRedirects;
        private readonly Func<string> _fallbackNameStrategy;

        // SearchValues features underlying SIMD hardware acceleration optimization,
        // delivering extremely high search efficiency.
        // SearchValues 在底层进行了 SIMD 硬件加速优化，查找效率极高。

        // Used to sanitize filenames to prevent characters unsupported by Windows or POSIX filesystems.
        // 用于清洗文件名，以防止出现 Windows 或 POSIX 文件系统不支持的字符（跨平台统一清洗）。
        private static readonly SearchValues<char> InvalidChars =
            SearchValues.Create(
                Path.GetInvalidFileNameChars()
                    .Concat(['<', '>', ':', '"', '/', '\\', '|', '?', '*'])
                    .Concat(Enumerable.Range(0, 32).Select(static c => (char)c))
                    .Distinct()
                    .ToArray());

        public HttpHeadRequest(
            HttpClient httpClient,
            TimeSpan? headerTimeout = null,
            int maxRedirects = 10,
            Func<string>? fallbackNameStrategy = null)
        {
            _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
            _headerTimeout = headerTimeout is TimeSpan t && t > TimeSpan.Zero
                ? t
                : TimeSpan.FromSeconds(30);
            _maxRedirects = Math.Clamp(maxRedirects, 1, 30);
            _fallbackNameStrategy = fallbackNameStrategy ?? FallbackNameStrategies.ShortGuid;
        }

        /// <summary>
        /// Send HTTP HEAD request and parse response to get file information
        /// 发送 HTTP HEAD 请求并解析响应以获取文件信息
        /// </summary>
        /// <param name="url">The URL to request</param>
        /// <param name="cancellationToken">Cancellation token</param>
        /// <returns>HttpHeadRequestItem with parsed response data</returns>
        public async Task<HttpHeadRequestItem> GetHeadAsync(string url, CancellationToken cancellationToken = default)
        {
            var redirectHops = new List<HttpRedirectHop>();
            bool hasHttpsToHttpDowngrade = false;

            try
            {
                var result = await SendWithRedirectsAsync(
                    url,
                    HttpMethod.Head,
                    includeRangeZeroZero: false,
                    redirectHops,
                    hasHttpsToHttpDowngrade,
                    cancellationToken).ConfigureAwait(false);

                hasHttpsToHttpDowngrade = result.HasHttpsToHttpDowngrade;

                using (result.Response)
                {
                    if (result.TooManyRedirects)
                    {
                        return new HttpHeadRequestItem
                        {
                            Url = url,
                            FinalUrl = result.FinalUrl,
                            HttpStatusCode = result.Response.StatusCode,
                            HttpVersion = result.Response.Version,
                            IsSuccess = false,
                            IsDownloadable = false,
                            ErrorCategory = DownloadErrorCategory.RedirectError,
                            ErrorMessage = $"Too many redirects (> {_maxRedirects} hops).",
                            RequestHeadersString = result.RequestHeaders,
                            HttpHeadersString = GetHttpHeaderString(result.Response),
                            HttpStatusLine = GetHttpStatusLine(result.Response),
                            ResponseHeaders = CaptureResponseHeaders(result.Response),
                            ContentHeaders = CaptureContentHeaders(result.Response),
                            RedirectHops = redirectHops,
                            HasHttpsToHttpDowngrade = hasHttpsToHttpDowngrade
                        };
                    }

                    // Fallback: when server disables HEAD (405 / 501) or rejects/misses HEAD on signed URLs / CDN edges (400 / 403 / 404),
                    // probe with GET Range: bytes=0-0 instead (also following redirects manually).
                    // 降级：当服务端禁用 HEAD（405 / 501）或对签名 URL / CDN 节点返回 400 / 403 / 404 时，
                    // 自动改用 GET 配合 Range: bytes=0-0 探测元数据与分片能力（同样手动追踪重定向）。
                    if (ShouldFallbackToRangeGet(result.Response.StatusCode))
                    {
                        return await ProbeWithRangeGetAsync(
                            url,
                            result.FinalUrl,
                            redirectHops,
                            hasHttpsToHttpDowngrade,
                            cancellationToken).ConfigureAwait(false);
                    }

                    return await ParseResponse(
                        url,
                        result.FinalUrl,
                        result.Response,
                        result.RequestHeaders,
                        redirectHops,
                        hasHttpsToHttpDowngrade,
                        cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                return new HttpHeadRequestItem()
                {
                    Url = url,
                    IsSuccess = false,
                    ErrorCategory = DownloadErrorCategory.NetworkTransient,
                    ErrorMessage = $"HTTP HEAD probe timed out after {_headerTimeout.TotalSeconds:F1}s.",
                    RedirectHops = redirectHops,
                    HasHttpsToHttpDowngrade = hasHttpsToHttpDowngrade
                };
            }
            catch (Exception exception)
            {
                DownloadErrorCategory category = RetryPolicyHelper.IsTlsCertificateError(exception)
                    ? DownloadErrorCategory.TlsCertificateError
                    : DownloadErrorCategory.NetworkTransient;

                return new HttpHeadRequestItem()
                {
                    Url = url,
                    IsSuccess = false,
                    ErrorCategory = category,
                    ErrorMessage = exception.Message,
                    Exception = exception,
                    RedirectHops = redirectHops,
                    HasHttpsToHttpDowngrade = hasHttpsToHttpDowngrade
                };
            }
        }

        /// <summary>
        /// Fallback metadata probe using GET with Range: bytes=0-0 when HTTP HEAD is rejected (405 / 501).
        /// 当 HTTP HEAD 被拒绝（405 / 501）时，改用 GET + Range: bytes=0-0 进行元数据与分片能力探测。
        /// </summary>
        private async Task<HttpHeadRequestItem> ProbeWithRangeGetAsync(
            string originalUrl,
            string startUrl,
            List<HttpRedirectHop> redirectHops,
            bool hasHttpsToHttpDowngrade,
            CancellationToken cancellationToken)
        {
            var result = await SendWithRedirectsAsync(
                startUrl,
                HttpMethod.Get,
                includeRangeZeroZero: true,
                redirectHops,
                hasHttpsToHttpDowngrade,
                cancellationToken).ConfigureAwait(false);

            using (result.Response)
            {
                if (result.TooManyRedirects)
                {
                    return new HttpHeadRequestItem
                    {
                        Url = originalUrl,
                        FinalUrl = result.FinalUrl,
                        HttpStatusCode = result.Response.StatusCode,
                        HttpVersion = result.Response.Version,
                        IsSuccess = false,
                        IsDownloadable = false,
                        ErrorCategory = DownloadErrorCategory.RedirectError,
                        ErrorMessage = $"Too many redirects (> {_maxRedirects} hops).",
                        RequestHeadersString = result.RequestHeaders,
                        HttpHeadersString = GetHttpHeaderString(result.Response),
                        HttpStatusLine = GetHttpStatusLine(result.Response),
                        ResponseHeaders = CaptureResponseHeaders(result.Response),
                        ContentHeaders = CaptureContentHeaders(result.Response),
                        RedirectHops = redirectHops,
                        HasHttpsToHttpDowngrade = result.HasHttpsToHttpDowngrade
                    };
                }

                return await ParseResponse(
                    originalUrl,
                    result.FinalUrl,
                    result.Response,
                    result.RequestHeaders,
                    redirectHops,
                    result.HasHttpsToHttpDowngrade,
                    cancellationToken).ConfigureAwait(false);
            }
        }

        private async Task<(HttpResponseMessage Response, string FinalUrl, string RequestHeaders, bool TooManyRedirects, bool HasHttpsToHttpDowngrade)> SendWithRedirectsAsync(
            string initialUrl,
            HttpMethod method,
            bool includeRangeZeroZero,
            List<HttpRedirectHop> redirectHops,
            bool initialHttpsToHttpDowngrade,
            CancellationToken cancellationToken)
        {
            string currentUrl = initialUrl;
            bool hasHttpsToHttpDowngrade = initialHttpsToHttpDowngrade;

            while (true)
            {
                using var request = new HttpRequestMessage(method, currentUrl)
                {
                    Version = _httpClient.DefaultRequestVersion,
                    VersionPolicy = _httpClient.DefaultVersionPolicy
                };
                request.Headers.AcceptEncoding.ParseAdd("identity");
                if (includeRangeZeroZero)
                {
                    request.Headers.Range = new RangeHeaderValue(0, 0);
                }

                string requestHeadersText = FormatRequestHeaders(request);

                using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                headerCts.CancelAfter(_headerTimeout);

                HttpResponseMessage response = await _httpClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    headerCts.Token).ConfigureAwait(false);

                if (IsRedirectStatusCode(response.StatusCode) &&
                    TryResolveRedirectUri(currentUrl, response, out Uri? currentUri, out Uri? nextUri))
                {
                    if (redirectHops.Count >= _maxRedirects)
                    {
                        return (response, currentUrl, requestHeadersText, true, hasHttpsToHttpDowngrade);
                    }

                    string nextUrl = nextUri!.AbsoluteUri;
                    if (string.Equals(currentUri!.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(nextUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
                    {
                        hasHttpsToHttpDowngrade = true;
                    }

                    redirectHops.Add(new HttpRedirectHop(
                        (int)response.StatusCode,
                        currentUrl,
                        nextUrl,
                        requestHeadersText,
                        GetHttpHeaderString(response)));

                    response.Dispose();
                    currentUrl = nextUrl;
                    continue;
                }

                string finalUrl = response.RequestMessage?.RequestUri?.AbsoluteUri ?? currentUrl;
                return (response, finalUrl, requestHeadersText, false, hasHttpsToHttpDowngrade);
            }
        }

        /// <summary>
        /// Determines whether an HTTP HEAD status code should fall back to a GET Range: bytes=0-0 probe.
        /// 判断 HTTP HEAD 响应状态码是否应降级为 GET + Range: bytes=0-0 重试探测。
        /// </summary>
        public static bool ShouldFallbackToRangeGet(HttpStatusCode statusCode) =>
            statusCode is HttpStatusCode.BadRequest
                or HttpStatusCode.Forbidden
                or HttpStatusCode.NotFound
                or HttpStatusCode.MethodNotAllowed
                or HttpStatusCode.NotImplemented;

        private static bool IsRedirectStatusCode(HttpStatusCode statusCode) =>
            statusCode is HttpStatusCode.MovedPermanently
                or HttpStatusCode.Found
                or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect
                or HttpStatusCode.PermanentRedirect;

        private static bool TryResolveRedirectUri(
            string currentUrl,
            HttpResponseMessage response,
            out Uri? currentUri,
            out Uri? nextUri)
        {
            nextUri = null;
            if (!Uri.TryCreate(currentUrl, UriKind.Absolute, out currentUri))
            {
                return false;
            }

            Uri? location = response.Headers.Location;
            if (location != null)
            {
                if (location.IsAbsoluteUri)
                {
                    nextUri = location;
                    return true;
                }

                return Uri.TryCreate(currentUri, location, out nextUri);
            }

            if (response.Headers.NonValidated.TryGetValues("Location", out var values))
            {
                string? rawLocation = values.FirstOrDefault()?.Trim();
                if (!string.IsNullOrWhiteSpace(rawLocation))
                {
                    return Uri.TryCreate(currentUri, rawLocation, out nextUri);
                }
            }

            return false;
        }

        private async Task<HttpHeadRequestItem> ParseResponse(
            string url,
            string finalUrl,
            HttpResponseMessage response,
            string requestHeadersString,
            IReadOnlyList<HttpRedirectHop> redirectHops,
            bool hasHttpsToHttpDowngrade,
            CancellationToken cancellationToken)
        {
            string responseHeadersString = GetHttpHeaderString(response);
            string statusLine = GetHttpStatusLine(response);
            var responseHeaders = CaptureResponseHeaders(response);
            var contentHeaders = CaptureContentHeaders(response);

            if (!response.IsSuccessStatusCode)
            {
                var statusEx = RetryPolicyHelper.CreateHttpStatusException(response, "Probe");
                return new HttpHeadRequestItem()
                {
                    Url = url,
                    FinalUrl = finalUrl,
                    HttpStatusCode = response.StatusCode,
                    HttpVersion = response.Version,
                    IsSuccess = false,
                    IsDownloadable = false,
                    ErrorCategory = statusEx.Category,
                    ErrorMessage = statusEx.Message,
                    RequestHeadersString = requestHeadersString,
                    HttpHeadersString = responseHeadersString,
                    HttpStatusLine = statusLine,
                    ResponseHeaders = responseHeaders,
                    ContentHeaders = contentHeaders,
                    RedirectHops = redirectHops,
                    HasHttpsToHttpDowngrade = hasHttpsToHttpDowngrade
                };
            }

            if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.ResetContent)
            {
                return new HttpHeadRequestItem()
                {
                    Url = url,
                    FinalUrl = finalUrl,
                    HttpStatusCode = response.StatusCode,
                    HttpVersion = response.Version,
                    IsSuccess = false,
                    IsDownloadable = false,
                    ErrorCategory = DownloadErrorCategory.ProtocolViolation,
                    ErrorMessage = $"HTTP {(int)response.StatusCode} {response.StatusCode} returned empty body; no downloadable content.",
                    RequestHeadersString = requestHeadersString,
                    HttpHeadersString = responseHeadersString,
                    HttpStatusLine = statusLine,
                    ResponseHeaders = responseHeaders,
                    ContentHeaders = contentHeaders,
                    RedirectHops = redirectHops,
                    HasHttpsToHttpDowngrade = hasHttpsToHttpDowngrade
                };
            }

            // Build HttpHeadRequestItem from response data.
            // 从响应数据构建 HttpHeadRequestItem。
            return new HttpHeadRequestItem()
            {
                Url = url,
                FinalUrl = finalUrl,
                FileName = GetFileName(response),
                ContentLength = GetContentLength(response),
                SupportsRange = await SupportsRangeAsync(response, finalUrl, cancellationToken).ConfigureAwait(false),
                ETag = GetETag(response),
                LastModified = GetLastModified(response),
                ContentMd5 = GetContentMd5(response),
                DigestHeader = TryGetHeaderValue(response, "Digest"),
                ReprDigestHeader = TryGetHeaderValue(response, "Repr-Digest"),
                CosMetaMd5 = TryGetHeaderValue(response, "X-COS-META-MD5"),
                OssMetaMd5 = TryGetHeaderValue(response, "x-oss-hash-metamd5"),
                HttpStatusCode = response.StatusCode,
                HttpVersion = response.Version,
                MimeType = GetMimeType(response, finalUrl),
                IsSuccess = true,
                IsDownloadable = IsDownloadableBinaryFile(response),
                RequestHeadersString = requestHeadersString,
                HttpHeadersString = responseHeadersString,
                HttpStatusLine = statusLine,
                ResponseHeaders = responseHeaders,
                ContentHeaders = contentHeaders,
                RedirectHops = redirectHops,
                HasHttpsToHttpDowngrade = hasHttpsToHttpDowngrade,
                HttpRawResponseMessage = response
            };
        }

        private string FormatRequestHeaders(HttpRequestMessage request)
        {
            var builder = new StringBuilder();
            string target = request.RequestUri?.PathAndQuery ?? request.RequestUri?.OriginalString ?? "/";
            builder.AppendLine($"{request.Method} {target} HTTP/{request.Version}");

            var writtenHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (request.Headers.Host == null && request.RequestUri != null)
            {
                builder.AppendLine($"Host: {request.RequestUri.Authority}");
                writtenHeaders.Add("Host");
            }

            foreach (var header in request.Headers)
            {
                builder.AppendLine($"{header.Key}: {string.Join(", ", header.Value)}");
                writtenHeaders.Add(header.Key);
            }

            foreach (var header in _httpClient.DefaultRequestHeaders)
            {
                if (!writtenHeaders.Contains(header.Key))
                {
                    builder.AppendLine($"{header.Key}: {string.Join(", ", header.Value)}");
                }
            }

            if (request.Content is not null)
            {
                foreach (var header in request.Content.Headers)
                {
                    builder.AppendLine($"{header.Key}: {string.Join(", ", header.Value)}");
                }
            }

            return builder.ToString().TrimEnd();
        }

        private static string GetHttpStatusLine(HttpResponseMessage? response)
        {
            if (response == null)
            {
                return string.Empty;
            }

            return $"HTTP/{response.Version} {(int)response.StatusCode} {response.ReasonPhrase}".TrimEnd();
        }

        private static IReadOnlyList<KeyValuePair<string, IReadOnlyList<string>>> CaptureResponseHeaders(HttpResponseMessage? response)
        {
            if (response == null)
            {
                return [];
            }

            var list = new List<KeyValuePair<string, IReadOnlyList<string>>>();
            foreach (var header in response.Headers)
            {
                list.Add(new KeyValuePair<string, IReadOnlyList<string>>(header.Key, [.. header.Value]));
            }

            return list;
        }

        private static IReadOnlyList<KeyValuePair<string, IReadOnlyList<string>>> CaptureContentHeaders(HttpResponseMessage? response)
        {
            if (response?.Content == null)
            {
                return [];
            }

            var list = new List<KeyValuePair<string, IReadOnlyList<string>>>();
            foreach (var header in response.Content.Headers)
            {
                list.Add(new KeyValuePair<string, IReadOnlyList<string>>(header.Key, [.. header.Value]));
            }

            return list;
        }

        private static string GetHttpHeaderString(HttpResponseMessage? response)
        {
            if (response == null)
                return string.Empty;

            StringBuilder builder = new StringBuilder();

            // Status line (e.g., HTTP/1.1 200 OK)
            // 状态行（例如：HTTP/1.1 200 OK）
            builder.AppendLine($"HTTP/{response.Version} {(int)response.StatusCode} {response.ReasonPhrase}");

            // Append response headers verbatim (no redaction)
            // 完整追加响应头（不做脱敏处理）
            foreach (var header in response.Headers)
            {
                builder.AppendLine($"{header.Key}: {string.Join(", ", header.Value)}");
            }

            if (response.Content is not null)
            {
                foreach (var header in response.Content.Headers)
                {
                    builder.AppendLine($"{header.Key}: {string.Join(", ", header.Value)}");
                }
            }

            return builder.ToString().TrimEnd();
        }

        /// <summary>
        /// Check if the server supports Range requests for partial content
        /// 检查服务器是否支持 Range 请求以获取部分内容
        /// </summary>
        /// <param name="response">HTTP response message / HTTP 响应消息</param>
        /// <param name="url">The URL to check / 要检查的 URL</param>
        /// <param name="cancellationToken">Cancellation token / 取消令牌</param>
        /// <returns>True if server supports Range requests, false otherwise / 如果服务器支持 Range 请求则为 True，否则为 False</returns>
        private async Task<bool> SupportsRangeAsync(HttpResponseMessage? response,
            string url, CancellationToken cancellationToken = default)
        {
            if (response == null)
                return false;

            // Check 1: Status code is directly 206 Partial Content
            // 检查 1：状态码直接是 Transfer-Encoding: chunkedt
            if (response.StatusCode == HttpStatusCode.PartialContent)
                return true;

            // Check 2: Response headers contain Accept-Ranges: bytes
            // 检查 2：响应头中包含了 Accept-Ranges: bytes
            if (response.Headers.AcceptRanges?.Contains("bytes") == true)
                return true;

            // Check 3: Content-Range information exists in response body headers
            // 检查 3：响应体头中存在 Content-Range 信息
            if (response.Content?.Headers?.ContentRange != null)
                return true;

            // Fallback check 4: Send actual GET Range: bytes=0-0 request to test response status code.
            // 兜底检测 4：发送实际 GET Range: bytes=0-0 请求以测试服务端分片支持。
            try
            {
                var rangeCheckHops = new List<HttpRedirectHop>();
                var rangeResult = await SendWithRedirectsAsync(
                    url,
                    HttpMethod.Get,
                    includeRangeZeroZero: true,
                    rangeCheckHops,
                    initialHttpsToHttpDowngrade: false,
                    cancellationToken).ConfigureAwait(false);

                using var responseReal = rangeResult.Response;
                if (rangeResult.TooManyRedirects)
                {
                    return false;
                }

                // If returning 206 Partial Content, Range is definitely supported
                // 如果返回 206 Partial Content，说明绝对支持 Range
                if (responseReal.StatusCode == System.Net.HttpStatusCode.PartialContent)
                {
                    return true;
                }

                // Fallback: If server ignores Range header and returns 200 but has Content-Range header
                // 兜底：如果服务器忽略了 Range 标头返回了 200，但带有 Content-Range 头
                if (responseReal.Content?.Headers?.ContentRange != null)
                {
                    return true;
                }
            }
            catch (Exception)
            {
                return false;
            }

            return false;
        }

        /// <summary>
        /// Get Content-Length header value from response
        /// 从响应中获取 Content-Length 标头值
        /// </summary>
        private long? GetContentLength(HttpResponseMessage? response)
        {
            if (response == null)
                return null;

            // 1. For 206 Partial Content (e.g., GET Range: bytes=0-0 probe), read total length from Content-Range.
            // 1. 对于 206 Partial Content（如 GET Range: bytes=0-0 探测），优先从 Content-Range 读取总长度。
            if (response.StatusCode == HttpStatusCode.PartialContent &&
                response.Content?.Headers?.ContentRange?.Length is long totalFromRange)
            {
                return totalFromRange;
            }

            // 2. Priority read Content.Headers.ContentLength.
            // 2. 优先读取 Content.Headers.ContentLength。
            if (response.Content?.Headers?.ContentLength is long length)
            {
                return length;
            }

            // 3. Fallback: If Content-Length is present in the response headers.
            // 3. 兜底方案：如果 Content-Length 标头在响应头中。
            if (response.Headers.TryGetValues("Content-Length", out var values))
            {
                var rawValue = values.FirstOrDefault();
                if (long.TryParse(rawValue, out var parsedValue))
                {
                    return parsedValue;
                }
            }

            return null;
        }

        /// <summary>
        /// Get filename from response headers, with fallback strategy support
        /// 从响应标头获取文件名，支持兜底策略
        /// </summary>
        private string GetFileName(HttpResponseMessage response, Func<string>? fallbackNameStrategy = null)
        {
            ArgumentNullException.ThrowIfNull(response);

            string? fileName = null;

            // 1. Attempt to retrieve the filename from the Content-Disposition header
            // 1. 尝试从 Content-Disposition 响应标头中获取文件名
            ContentDispositionHeaderValue? disposition = response.Content.Headers.ContentDisposition;
            if (disposition != null)
            {
                // Prioritize UTF-8 encoded filenames (filename*) compliant with RFC 5987
                // 优先获取符合 RFC 5987 标准的 UTF-8 编码文件名 (filename*)
                if (!string.IsNullOrWhiteSpace(disposition.FileNameStar))
                {
                    fileName = disposition.FileNameStar;
                }
                // Otherwise, use the standard filename parameter
                // 其次使用标准的 filename 参数
                else if (!string.IsNullOrWhiteSpace(disposition.FileName))
                {
                    fileName = disposition.FileName;
                }
            }

            // Some non-compliant servers manually craft the Content-Disposition header;
            // use regular expressions for secondary extraction as a fallback.
            // 某些不符合规范的服务器可能会手动构建 Content-Disposition 标头，此时使用正则表达式进行兜底提取
            if (string.IsNullOrWhiteSpace(fileName))
            {
                bool hasHeader =
                    response.Content.Headers.NonValidated.TryGetValues("Content-Disposition", out var values);
                // Join header values with semicolon-space separator if available
                // 如有多个标头值，使用分号加空格连接
                string? rawDisposition = hasHeader ? string.Join("; ", values) : null;

                if (!string.IsNullOrEmpty(rawDisposition))
                {
                    fileName = ExtractFileNameFromRawHeader(rawDisposition);
                }
            }

            // 2. If not found in the headers, attempt to extract it from the final request URL (accounting for redirects)
            // 2. 如果 Header 中未找到，尝试从最终请求的 URL (考虑了重定向) 中截取
            if (string.IsNullOrWhiteSpace(fileName))
            {
                Uri? requestUri = response.RequestMessage?.RequestUri;
                if (requestUri != null)
                {
                    // Get the last segment of the absolute URL path.
                    // 获取 URL 绝对路径中的最后一段
                    string path = requestUri.AbsolutePath;
                    string rawFileName = Path.GetFileName(path);

                    if (!string.IsNullOrWhiteSpace(rawFileName))
                    {
                        // URL decoding (e.g., converting %20 back to a space)
                        // URL 解码（例如将 %20 还原为空格）
                        fileName = HttpUtility.UrlDecode(rawFileName);
                    }
                }
            }

            // 3. Clean up invalid file characters early before evaluating fallback
            // 3. 在兜底前先行清洗非法字符（防止清洗后变为空串）
            if (!string.IsNullOrWhiteSpace(fileName))
            {
                fileName = CleanFileName(fileName);
            }

            // 4. Fallback handling: If it still hasn't been retrieved or became invalid, use fallback strategy
            // 4. 兜底处理：如果仍未获取到（或清理完变为空），使用兜底文件名
            if (string.IsNullOrWhiteSpace(fileName))
            {
                fallbackNameStrategy ??= _fallbackNameStrategy;
                fileName = CleanFileName(fallbackNameStrategy());
            }

            return fileName;
        }

        // Extract the filename from a non-standard header using regular expressions
        // 使用正则表达式提取不规范标头中的 filename
        private string? ExtractFileNameFromRawHeader(string? rawHeader)
        {
            if (string.IsNullOrWhiteSpace(rawHeader))
            {
                return null;
            }

            // Match filename*=utf-8''xxxx or filename="xxxx".
            // 匹配 filename*=utf-8''xxxx 或 filename="xxxx"。
            var matchStar = Regex.Match(rawHeader, @"filename\*=utf-8''([^;\s]+)", RegexOptions.IgnoreCase);
            if (matchStar.Success)
            {
                return HttpUtility.UrlDecode(matchStar.Groups[1].Value);
            }

            var matchNormal = Regex.Match(rawHeader, @"filename=""?([^"";\s]+)""?", RegexOptions.IgnoreCase);
            if (matchNormal.Success)
            {
                return matchNormal.Groups[1].Value;
            }

            return null;
        }

        private static string CleanFileName(string fileName)
        {
            // Trim leading/trailing whitespace and remove surrounding quotes
            // 移除首尾空白字符并删除外围引号
            fileName = fileName.Trim().Trim('"').Trim('\'');

            // 2. If the filename contains no invalid characters, return it directly
            // 2. 如果文件名不包含非法字符，则直接返回
            if (!fileName.AsSpan().ContainsAny(InvalidChars))
            {
                return fileName;
            }

            // 3. When illegal characters are present, convert to `char` data to perform the replacement.
            // 3. 存在非法字符时，转为 char 数据进行替换
            char[] chars = fileName.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (InvalidChars.Contains(chars[i]))
                {
                    chars[i] = '_';
                }
            }

            return new string(chars);
        }

        /// <summary>
        /// Get ETag header value from response
        /// 从响应中获取 ETag 标头值
        /// </summary>
        private string? GetETag(HttpResponseMessage? response)
        {
            if (response == null || response.Headers?.ETag == null)
                return null;

            // 1. Standard HTTP ETag (preserve W/ prefix for weak validators so callers do not treat weak ETags as strong).
            // 1. 标准 HTTP ETag（弱 ETag 保留 W/ 前缀，避免上层将其误判为强 ETag 用于 If-Match）。
            string? etag = response.Headers.ETag.IsWeak
                ? response.Headers.ETag.ToString()
                : (response.Headers.ETag.Tag ?? response.Headers.ETag.ToString());

            // 2. Fallback: attempt to read custom object storage (COS/OSS) MD5 headers when standard ETag is missing.
            // 2. 兜底方案：如果标准 ETag 拿不到，尝试获取对象存储 (COS/OSS) 自定义的 MD5 标头。
            if (string.IsNullOrEmpty(etag))
            {
                if (response.Headers.TryGetValues("X-COS-META-MD5", out var cosMd5Values))
                {
                    etag = cosMd5Values.FirstOrDefault();
                }
                // Alibaba Cloud OSS custom MD5 header.
                // 阿里云 OSS 自定义 MD5 标头。
                else if (response.Headers.TryGetValues("x-oss-hash-metamd5", out var ossMd5Values))
                {
                    etag = ossMd5Values.FirstOrDefault();
                }
            }

            return etag;
        }

        /// <summary>
        /// Retrieves the Last-Modified header value from the response and parses it as DateTimeOffset
        /// 从响应中获取 Last-Modified 标头值并解析为 DateTimeOffset 类型
        /// </summary>
        private DateTimeOffset? GetLastModified(HttpResponseMessage? response)
        {
            if (response == null || response.Content?.Headers?.LastModified == null)
                return null;

            // Attempt to parse the LastModified header value
            // 尝试解析 LastModified 标头的日期时间值
            if (DateTimeOffset.TryParse(response.Content.Headers.LastModified.ToString(), out var result))
            {
                return result;
            }

            return null;
        }

        private static string? TryGetHeaderValue(HttpResponseMessage? response, string headerName)
        {
            if (response == null)
            {
                return null;
            }

            if (response.Headers.NonValidated.TryGetValues(headerName, out var responseValues))
            {
                string joined = string.Join(", ", responseValues).Trim();
                if (!string.IsNullOrWhiteSpace(joined))
                {
                    return joined;
                }
            }

            if (response.Content?.Headers.NonValidated.TryGetValues(headerName, out var contentValues) == true)
            {
                string joined = string.Join(", ", contentValues).Trim();
                if (!string.IsNullOrWhiteSpace(joined))
                {
                    return joined;
                }
            }

            return null;
        }

        private static string? GetContentMd5(HttpResponseMessage? response)
        {
            string? raw = TryGetHeaderValue(response, "Content-MD5");
            if (!string.IsNullOrWhiteSpace(raw))
            {
                return raw;
            }

            if (response?.Content?.Headers?.ContentMD5 is { Length: > 0 } md5Bytes)
            {
                return Convert.ToBase64String(md5Bytes);
            }

            return null;
        }

        private string? GetMimeType(HttpResponseMessage? response, string url)
        {
            string? mimeType = HtmlContentDetector.GetMediaType(response);
            if (response == null || mimeType == null)
                return null;

            // 1. Priority: Attempt to extract the MIME type from HTTP response headers
            // 1. 优先尝试从 HTTP 响应标头中提取 MIME 类型

            // 2. If the response headers do not return a type and it is not a generic binary stream,
            // attempt to infer the type from the file extension.
            // application/octet-stream represents the generic binary stream in MIME types
            // 2. 如果响应标头未返回类型，且不是通用二进制流，则尝试通过文件名扩展名推断
            // application/octet-stream 是 MIME 类型中的通用二进制流（任意二进制数据）
            if (string.IsNullOrEmpty(mimeType) || mimeType == "application/octet-stream")
            {
                string filename = GetFileName(response);

                if (!string.IsNullOrEmpty(filename))
                {
                    var provider = new FileExtensionContentTypeProvider();
                    if (provider.TryGetContentType(filename, out var inferredMimeType))
                    {
                        mimeType = inferredMimeType;
                    }
                }

                // If the provider identifies a generic octet-stream and the extension is .exe, correct it to an executable MIME type.
                // 如果提供程序识别为通用字节流且扩展名为 .exe，则二次修正为可执行文件类型。

                // StringComparison.OrdinalIgnoreCase performs ordinal (binary) comparison while ignoring case.
                // StringComparison.OrdinalIgnoreCase 表示忽略大小写并按字符的二进制序数进行快速比较。
                if (mimeType == "application/octet-stream" &&
                    filename.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    mimeType = "application/x-msdownload";
                }
            }

            // 3. Final fallback: default to generic binary stream if still unmatched.
            // 3. 最终兜底：若仍未匹配，则默认回退为通用二进制流。
            string result = !string.IsNullOrWhiteSpace(mimeType)
                ? mimeType
                : "application/octet-stream";

            return result;
        }

        /// <summary>
        /// Determines whether an HTTP response represents a downloadable resource (2xx excluding 204/205 and non-HTML unless marked as attachment).
        /// 判断 HTTP 响应是否表示可下载资源（2xx 且排除 204/205，以及未标记为 attachment 的 HTML 页面）。
        /// </summary>
        public static bool IsDownloadableResponse(HttpResponseMessage? response)
        {
            if (response == null ||
                !response.IsSuccessStatusCode ||
                response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.ResetContent)
            {
                return false;
            }

            return IsDownloadableBinaryFile(response);
        }

        internal static bool IsDownloadableBinaryFile(HttpResponseMessage? response)
        {
            if (response == null || !response.IsSuccessStatusCode)
            {
                return false;
            }

            // 1. Check the Content-Disposition header (typed + raw fallback for non-standard headers).
            // 1. 检查 Content-Disposition 标头（强类型解析 + 原始标头回退，兼容不规范格式）。
            ContentDispositionHeaderValue? contentDisposition = response.Content.Headers.ContentDisposition;
            if (contentDisposition != null)
            {
                if (string.Equals(contentDisposition.DispositionType, "attachment",
                        StringComparison.OrdinalIgnoreCase) ||
                    !string.IsNullOrEmpty(contentDisposition.FileName) ||
                    !string.IsNullOrEmpty(contentDisposition.FileNameStar))
                {
                    return true;
                }
            }

            string? rawContentDisposition = TryGetHeaderValue(response, "Content-Disposition");
            if (!string.IsNullOrWhiteSpace(rawContentDisposition) &&
                (rawContentDisposition.Contains("attachment", StringComparison.OrdinalIgnoreCase) ||
                 rawContentDisposition.Contains("filename", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            // 2. Check presigned URL query parameters (e.g. S3/CAS response-content-disposition).
            // 2. 检查预签名 URL 中的下载声明参数（如 S3/CAS 的 response-content-disposition）。
            Uri? requestUri = response.RequestMessage?.RequestUri;
            if (requestUri != null && !string.IsNullOrEmpty(requestUri.Query))
            {
                string decodedQuery = Uri.UnescapeDataString(requestUri.Query);
                if (decodedQuery.Contains("response-content-disposition=", StringComparison.OrdinalIgnoreCase) &&
                    (decodedQuery.Contains("attachment", StringComparison.OrdinalIgnoreCase) ||
                     decodedQuery.Contains("filename", StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }

            // 3. Check the Content-Type (MIME Type) header.
            // 3. 检查 Content-Type 标头 (MIME Type)。
            string? mediaType = HtmlContentDetector.GetMediaType(response);

            // Many object storage / CDN / CAS endpoints omit Content-Type on HEAD/GET responses.
            // Per RFC 9110, a 2xx response without Content-Type can be treated as downloadable binary data.
            // 许多对象存储 / CDN / CAS 接口在 HEAD/GET 响应中不返回 Content-Type；
            // 对于 2xx 成功响应，缺失 Content-Type 时默认视为可下载资源。
            if (string.IsNullOrWhiteSpace(mediaType))
            {
                return true;
            }

            // Exclude HTML pages (likely login/error/anti-hotlink/directory pages) when not marked as attachment.
            // 排除未声明为 attachment 的 HTML 页面（通常是网页、登录页、错误页或防盗链劫持页）。
            if (HtmlContentDetector.IsHtmlMimeType(mediaType))
            {
                return false;
            }

            return true;
        }
    }

    public enum LengthSizingMode
    {
        // Unknown or indeterminate length.
        // 未知长度。
        Unknown = 0,
        // Known, fixed, and bounded length.
        // 已知且固定长度。
        Known = 1,
        // Unbounded chunked/streaming transfer (extensible).
        // 分块/流式传输（潜在可扩展项）。
        Chunked = 2
    }
}