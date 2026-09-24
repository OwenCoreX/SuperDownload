using System.Net;
using System.Net.Http.Headers;
using System.Net.Http;
using System;
using System.Buffers;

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

        public async Task<HttpHeadRequestItem> GetHeadAsync(string url, CancellationToken cancellationToken = default)
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, url);

            try
            {
                using var response = await _httpClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken);

                return ParseResponse(url, response);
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

        private HttpHeadRequestItem ParseResponse(string url, HttpResponseMessage response)
        {
            throw new NotImplementedException();
        }

        private string GetFileName(HttpResponseMessage response, Func<string> fallbackNameStrategy)
        {
            throw new NotImplementedException();
        }
    }

    public class HttpHeadRequestItem
    {
        public string Url { get; init; }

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
    }
}