using System.Net;
using System.Net.Http.Headers;
using System.Net.Http;
using System;
using System.Buffers;
using System.Text;
using System.Text.RegularExpressions;
using System.Web;
using SuperDownload.Core.Strings;
using Microsoft.AspNetCore.StaticFiles;

namespace SuperDownload.Core.Requests
{
    public class HttpHeadRequest
    {
        private readonly HttpClient _httpClient;

        // SearchValues features underlying SIMD hardware acceleration optimization,
        // delivering extremely high search efficiency.
        // SearchValues 在底层进行了 SIMD 硬件加速优化，查找效率极高。

        // Used to sanitize filenames to prevent characters unsupported by Windows.
        // 用于清洗文件名，以防止出现 Windows 不支持的字符。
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
                // Send HTTP HEAD request with response headers read option
                // 发送 HTTP HEAD 请求，使用响应头读取选项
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
            // Build HttpHeadRequestItem from response data
            // 从响应数据构建 HttpHeadRequestItem
            return new HttpHeadRequestItem()
            {
                Url = url,
                FileName = GetFileName(response),
                ContentLength = GetContentLength(response),
                SupportsRange = await SupportsRangeAsync(response, url),
                ETag = GetETag(response),
                LastModified = GetLastModified(response),
                HttpStatusCode = response.StatusCode,
                MimeType = GetMimeType(response, url),
                IsSuccess = true,
                IsDownloadable = IsDownloadableBinaryFile(response),
                HttpHeadersString = GetHttpHeaderString(response),
                HttpRawResponseMessage = response
            };
        }

        private string GetHttpHeaderString(HttpResponseMessage? response)
        {
            if (response == null)
                return string.Empty;

            StringBuilder builder = new StringBuilder();

            // Status line (e.g., HTTP/1.1 200 OK)
            // 状态行（例如：HTTP/1.1 200 OK）
            builder.AppendLine($"HTTP/{(response.Version)} {(int)response.StatusCode} {response.ReasonPhrase}");
            builder.AppendLine();

            // Append response headers
            // 添加响应头
            builder.AppendLine(response.Headers.ToString());
            builder.AppendLine();

            if (response.Content is not null)
            {
                // Append content headers
                // 添加内容头
                builder.AppendLine(response.Content.Headers.ToString());
                builder.AppendLine();
                builder.AppendLine(response.Content.ToString());
            }

            return builder.ToString();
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

            // 2. Fallback: If Content-Length is present in the response headers
            // 2. 兜底方案：如果 Content-Length 标头在响应头中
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

            // 1. 标准 HTTP ETag
            string? etag = response.Headers.ETag?.Tag ?? response.Headers.ETag?.ToString();

            // 2. 兜底方案：如果标准 ETag 拿不到，尝试获取对象存储(COS/OSS)自定义的 MD5 标头
            if (string.IsNullOrEmpty(etag))
            {
                if (response.Headers.TryGetValues("X-COS-META-MD5", out var cosMd5Values))
                {
                    etag = cosMd5Values.FirstOrDefault();
                }
                else if (response.Headers.TryGetValues("x-oss-hash-metamd5", out var ossMd5Values)) // 阿里云 OSS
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

        private string GetMimeType(HttpResponseMessage? response, string url)
        {
            if (response == null || response.Content.Headers.ContentType?.MediaType == null)
                return null;

            // 1. Priority: Attempt to extract the MIME type from HTTP response headers
            // 1. 优先尝试从 HTTP 响应标头中提取 MIME 类型
            string? mimeType = response.Content.Headers.ContentType?.MediaType;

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

                // If the provider identifies a generic octet-stream and the extension is .exe,
                // perform a secondary correction to identify it as an executable.

                // StringComparison.OrdinalIgnoreCase is a C# string comparison option that
                // performs ordinal (binary) comparison while ignoring case.
                // StringComparison.OrdinalIgnoreCase 是 C# 中用于字符串比较的枚举选项，
                // 表示忽略大小写并按字符的二进制序数进行快速比较。
                if (mimeType == "application/octet-stream" &&
                    filename.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    mimeType = "application/x-msdownload";
                }
            }

            // 3. Final fallback: If still no match, default to binary stream
            string result = !string.IsNullOrWhiteSpace(mimeType)
                ? mimeType
                : "application/octet-stream";

            return result;
        }

        private bool IsDownloadableBinaryFile(HttpResponseMessage? response)
        {
            if (response == null || !response.IsSuccessStatusCode)
            {
                return false;
            }

            // 1. 检查 Content-Disposition 标头 (Content-Disposition Header)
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

            // 2. 检查 URL 扩展名 (URL File Extension Check - 补漏极佳手段)
            Uri? requestUri = response.RequestMessage?.RequestUri;
            if (requestUri != null)
            {
                string absolutePath = requestUri.AbsolutePath;
                string extension = Path.GetExtension(absolutePath).ToLowerInvariant();

                // 如果 URL 包含明显的二进制/可执行文件扩展名
                string[] binaryExtensions = new[]
                    { ".exe", ".msi", ".zip", ".tar", ".gz", ".7z", ".rar", ".dmg", ".pkg", ".iso", ".bin" };
                if (binaryExtensions.Contains(extension))
                {
                    return true;
                }
            }

            // 3. 检查 Content-Type 标头 (MIME Type Check)
            MediaTypeHeaderValue? contentType = response.Content.Headers.ContentType;
            if (contentType?.MediaType == null)
            {
                return false;
            }

            string mediaType = contentType.MediaType.ToLowerInvariant();

            // 排除明确的非二进制文本类型 (Non-binary Text Types)
            string[] nonBinaryMediaTypes = new[]
            {
                "text/html",
                "text/plain",
                "application/json",
                "text/json",
                "application/xml",
                "text/xml",
                "application/javascript",
                "text/javascript",
                "text/css"
            };

            if (nonBinaryMediaTypes.Contains(mediaType))
            {
                return false;
            }

            // 显式支持通用的二进制流类型 (Generic Binary Streams)
            if (mediaType == "application/octet-stream" || mediaType == "binary/octet-stream")
            {
                return true;
            }

            // 匹配常见的二进制类型
            if (mediaType.StartsWith("image/") ||
                mediaType.StartsWith("audio/") ||
                mediaType.StartsWith("video/") ||
                mediaType.StartsWith("font/") ||
                mediaType.StartsWith("binary/") || // 增加 binary/ 通用匹配
                mediaType.EndsWith("+zip") ||
                (!mediaType.EndsWith("+xml") && mediaType.StartsWith("application/")))
            {
                return true;
            }

            return false;
        }
    }

    public enum LengthSizingMode
    {
        Unknown = 0, // 未知长度 (Unknown / Indeterminate)
        Known = 1, // 已知且固定 (Known / Fixed / Bounded)
        Chunked = 2 // 分块/流式 (Unbounded / Chunked - 潜在可扩展项)
    }

    public class HttpHeadRequestItem
    {
        public string? Url { get; init; }
        public bool IsDownloadable { get; init; }

        public string? MimeType { get; init; }
        public string? FileName { get; init; }

        public long? ContentLength { get; init; }
        public bool SupportsRange { get; init; }

        public string? ETag { get; init; }
        public DateTimeOffset? LastModified { get; init; }

        public bool IsSuccess { get; init; }
        public HttpStatusCode HttpStatusCode { get; init; }
        public int HttpStatusCodeInt => (int)HttpStatusCode;
        public string? ErrorMessage { get; init; }

        public string? HttpHeadersString { get; init; }
        public HttpResponseMessage? HttpRawResponseMessage { get; init; }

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
                return "Unknown";

            long bytes = ContentLength.Value;

            if (bytes == 0)
                return "0 B";

            double unitBase = useBinary ? 1024.0 : 1000.0;

            // For sizes less than 1 KB, no logarithmic calculation is needed, directly return in bytes
            // 对于小于 1 KB 的情况，无需计算对数(Log)，直接返回字节(B)
            if (bytes < unitBase)
                return $"{bytes} B";

            // Calculate the corresponding unit index.
            // 计算对应的单位索引
            int i = (int)Math.Floor(Math.Log(bytes, unitBase));

            // Boundary protection: Prevent exceeding the array's upper bound.
            // 边界防护：防止超过数组上限
            if (i >= SizeSuffixes.Length)
                i = SizeSuffixes.Length - 1;

            double size = bytes / Math.Pow(unitBase, i);

            return $"{size:N3} {SizeSuffixes[i]}";
        }
    }
}