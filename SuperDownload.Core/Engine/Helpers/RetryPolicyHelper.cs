using System.Net;

namespace SuperDownload.Core.Engine.Helpers
{
    public static class RetryPolicyHelper
    {
        public static bool IsTransientHttpException(HttpRequestException requestException)
        {
            if (requestException.StatusCode is not HttpStatusCode statusCode)
                // 没有 HTTP 状态码通常意味着底层网络异常，
                // 例如连接断开、DNS、TLS 等。
                return true;

            return statusCode switch
            {
                HttpStatusCode.RequestTimeout => true, // 408
                (HttpStatusCode)425 => true, // 425
                HttpStatusCode.TooManyRequests => true, // 429
                HttpStatusCode.BadGateway => true, // 502
                HttpStatusCode.ServiceUnavailable => true, // 503
                HttpStatusCode.GatewayTimeout => true, // 504
                _ => false
            };
        }
    }
}