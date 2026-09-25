using System.Net;
using System.Net.Http.Headers;
using System.Net.Http;
using System;
using System.Buffers;
using System.Text.RegularExpressions;
using System.Web;
using SuperDownload.Core.Strings;

namespace SuperDownload.Core.Requests
{
    public class HttpHeadRequest
    {
        private readonly HttpClient _httpClient;

        // SearcherValues features underlying SIMD hardware acceleration optimization,
        // delivering extremely high search efficiency.
        // SearchValues 在底层进行了 SIMD 硬件加速优化，查找效率极高。 

        // Used to sanitize filenames to prevent characters unsupported by Windows.
        //用于清洗文件名，以防止出现 Windows 不支持的字符。
        private static readonly SearchValues<char> InvalidChars =
            SearchValues.Create(Path.GetInvalidFileNameChars());

        public HttpHeadRequest(HttpClient httpClient)
        {
            _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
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
            using var request = new HttpRequestMessage(HttpMethod.Head, url);

            try
            {
                using var response = await _httpClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken);

                return await ParseResponse(url, response);
            }
            catch (Exception exception)
            {
                return new HttpHeadRequestItem()
                {
                    Url = url,
                    IsSuccess = false,
                    ErrorMessage = exception.Message
                };
            }
        }

        private async Task<HttpHeadRequestItem> ParseResponse(string url, HttpResponseMessage response)
        {
            return new HttpHeadRequestItem()
            {
                Url = url,
                FileName = GetFileName(response),
                ContentLength = GetContentLength(response),
                SupportsRange = await SupportsRangeAsync(response, url),
                ETag = GetETag(response),
                LastModified = GetLastModified(response),
                HttpStatusCode = response.StatusCode
            };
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
            string url, CancellationToken  cancellationToken = default)
        {
            if (response == null)
                return false;
            
            // Check 1: Status code is directly 206 Partial Content
            // 检查 1：状态码直接是 206 Partial Content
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
            
            // Fallback check 4: Send actual request to test response status code
            // 兜底检测 4：发送实际请求以测试响应状态码
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            request.Headers.Range = new RangeHeaderValue(0, 0);

            try
            {
                using var responseReal = await _httpClient.SendAsync(
                    request, 
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken);
                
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

            // 1. Priority read Content.Headers
            // 1. 优先读取 Content.Headers
            if (response.Content?.Headers?.ContentLength is long length)
            {
                return length;
            }

            // 2. Fallback, if Content-Length is in Header
            // 2. 兜底，如果 Content-Length 在 Header 中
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

            // Attempt to retrieve the filename from the Content-Disposition header
            // 1. 尝试从 Content-Disposition 标头获取文件名
            ContentDispositionHeaderValue? disposition = response.Content.Headers.ContentDisposition;
            if (disposition != null)
            {
                // Prioritize obtaining UTF-8 encoded filenames (filename*) that comply with RFC 5987
                // 优先获取符合 RFC 5987 规范的 UTF-8 编码文件名 (filename*)
                if (!string.IsNullOrWhiteSpace(disposition.FileNameStar))
                {
                    fileName = disposition.FileNameStar;
                }
                // Select the standard filename
                // 次选择普通的 filename
                else if (!string.IsNullOrWhiteSpace(disposition.FileName))
                {
                    fileName = disposition.FileName;
                }
            }

            // Some non-compliant servers may have manually crafted the `Content-Disposition` header;
            // use regular expressions to perform secondary extraction.
            // 某些不规范服务器可能手写了 Content-Disposition 标头，使用正则二次挖掘
            if (string.IsNullOrWhiteSpace(fileName))
            {
                bool hasHeader =
                    response.Content.Headers.NonValidated.TryGetValues("Content-Disposition", out var values);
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
                fallbackNameStrategy ??= FallbackNameStrategies.Default;
                fileName = CleanFileName(fallbackNameStrategy());
            }

            return fileName;
        }

        // Extract the filename from a non-standard header using regular expressions
        // 使用正则表达式提取不规范标头中的 filename
        private string? ExtractFileNameFromRawHeader(string? rawHeader)
        {
            // 匹配 filename*=utf-8''xxxx 或 filename="xxxx"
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
            // Strip quotes and surrounding whitespace
            // 剥离引号和前后空白符
            fileName = fileName.Trim().Trim('"').Trim('\'');

            // 2. If it does not contain illegal characters, return immediately.
            // 2. 如果不包含非法字符，直接返回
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

            return fileName;
        }

        /// <summary>
        /// Get ETag header value from response
        /// 从响应中获取 ETag 标头值
        /// </summary>
        private string? GetETag(HttpResponseMessage? response)
        {
            if (response == null || response.Headers?.ETag == null)
                return null;

            // ETag header value is already properly formatted
            // ETag 标头值已正确格式化
            return response.Headers.ETag.ToString();
        }

        /// <summary>
        /// Get Last-Modified header value from response and parse to DateTimeOffset
        /// 从响应中获取 Last-Modified 标头值并解析为 DateTimeOffset
        /// </summary>
        private DateTimeOffset? GetLastModified(HttpResponseMessage? response)
        {
            if (response == null || response.Content?.Headers?.LastModified == null)
                return null;

            // TryParse the LastModified header value
            // 尝试解析 LastModified 标头值
            if (DateTimeOffset.TryParse(response.Content.Headers.LastModified.ToString(), out var result))
            {
                return result;
            }

            return null;
        }
    }

    public class HttpHeadRequestItem
    {
        public string? Url { get; init; }

        public string? ContentType { get; init; }
        public string? FileName { get; init; }

        public long? ContentLength { get; init; }
        public bool SupportsRange { get; init; }

        public string? ETag { get; init; }
        public DateTimeOffset? LastModified { get; init; }

        public bool IsSuccess { get; init; }
        public HttpStatusCode HttpStatusCode { get; init; }
        public int HttpStatusCodeInt => (int)HttpStatusCode;
        public string? ErrorMessage { get; init; }

        public string? HttpHeaders { get; init; }
        public HttpResponseHeader? HttpRawResponseHeader { get; init; }

        public string FileSize => ToReadableFileSize(true);

        private static readonly string[] SizeSuffixes = { "B", "KB", "MB", "GB", "TB", "PB" };

        /// <summary>
        /// Format byte size to the most readable unit string (Human Readable File Size)
        /// </summary>
        /// <param name="bytes">Nullable bytes</param>
        /// <param name="useBinary">true uses 1024 base (KiB/MiB), false uses 1000 base (KB/MB)</param>
        /// <summary>
        /// 将字节大小格式化为最易读的单位字符串(Human Readable File Size)
        /// </summary>
        /// <param name="bytes">可空字节数(Nullable Bytes)</param>
        /// <param name="useBinary">true 使用 1024 进位(KiB/MiB)，false 使用 1000 进位(KB/MB)</param>
        public string ToReadableFileSize(bool useBinary = true)
        {
            if (!ContentLength.HasValue || ContentLength.Value < 0)
                return "未知(Unknown)";

            long bytes = ContentLength.Value;

            if (bytes == 0)
                return "0 B";

            double unitBase = useBinary ? 1024.0 : 1000.0;

            // For sizes less than 1 KB, no logarithmic calculation is needed, directly return in bytes
            // 对于小于 1 KB 的情况，无需计算对数(Log)，直接返回字节(B)
            if (bytes < unitBase)
                return $"{bytes} B";

            // 计算对应的单位索引
            int i = (int)Math.Floor(Math.Log(bytes, unitBase));

            // 边界防护：防止超过数组上限
            if (i >= SizeSuffixes.Length)
                i = SizeSuffixes.Length - 1;

            double size = bytes / Math.Pow(unitBase, i);

            return $"{size:N2} {SizeSuffixes[i]}";
        }
    }
}