using System.Net;
using SuperDownload.Core.Models;

namespace SuperDownload.Core.Engine.Helpers
{
    public static class RetryPolicyHelper
    {
        /// <summary>
        /// 判断任意异常是否属于可重试的瞬时故障 (Transient Fault)
        /// </summary>
        public static bool ShouldRetryOnTransient(Exception exception) => exception switch
        {
            HttpRequestException httpEx => IsTransientHttpException(httpEx),
            IOException => true, // 底层网络流 / 磁盘 IO 瞬时中断
            TimeoutException => true, // 读空闲超时等时限类异常
            _ => false
        };

        /// <summary>
        /// 计算指数退避重试延迟 (带随机抖动，避免并发 Worker 同时重连造成雪崩)
        /// </summary>
        public static TimeSpan CalculateDelay(int retryCount, DownloadOption options)
        {
            // 指数退避：1s, 2s, 4s, 8s ... 并以 MaxRetryDelay 封顶
            double exponentialSeconds = Math.Pow(2, retryCount - 1);
            double cappedSeconds = Math.Min(exponentialSeconds, options.MaxRetryDelay.TotalSeconds);

            // 半抖动：在 [0.5 * delay, delay] 区间内取随机值以分散重连峰值
            double jitteredSeconds = cappedSeconds * (0.5 + Random.Shared.NextDouble() * 0.5);

            return TimeSpan.FromSeconds(jitteredSeconds);
        }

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