using System.Net;
using SuperDownload.Core.Models;

namespace SuperDownload.Core.Engine.Helpers
{
    public static class RetryPolicyHelper
    {
        /// <summary>
        /// Determines whether an exception represents a retryable transient fault.
        /// 判断任意异常是否属于可重试的瞬时故障 (Transient Fault)。
        /// </summary>
        public static bool ShouldRetryOnTransient(Exception exception) => exception switch
        {
            HttpRequestException httpEx => IsTransientHttpException(httpEx),
            // Transient underlying network stream or disk IO interruption.
            // 底层网络流 / 磁盘 IO 瞬时中断。
            IOException => true,
            // Time-limit exceptions such as read idle timeouts.
            // 读空闲超时等时限类异常。
            TimeoutException => true,
            _ => false
        };

        /// <summary>
        /// Calculates exponential backoff retry delay with random jitter to prevent concurrent worker reconnect storms.
        /// 计算指数退避重试延迟（带随机抖动，避免并发 Worker 同时重连造成雪崩）。
        /// </summary>
        public static TimeSpan CalculateDelay(int retryCount, DownloadOption options)
        {
            // Exponential backoff: 1s, 2s, 4s, 8s ... capped at MaxRetryDelay.
            // 指数退避：1s, 2s, 4s, 8s ... 并以 MaxRetryDelay 封顶。
            double exponentialSeconds = Math.Pow(2, retryCount - 1);
            double cappedSeconds = Math.Min(exponentialSeconds, options.MaxRetryDelay.TotalSeconds);

            // Half-jitter: sample uniformly in [0.5 * delay, delay] to spread out reconnect spikes.
            // 半抖动：在 [0.5 * delay, delay] 区间内取随机值以分散重连峰值。
            double jitteredSeconds = cappedSeconds * (0.5 + Random.Shared.NextDouble() * 0.5);

            return TimeSpan.FromSeconds(jitteredSeconds);
        }

        public static bool IsTransientHttpException(HttpRequestException requestException)
        {
            if (requestException.StatusCode is not HttpStatusCode statusCode)
                // Missing HTTP status code usually indicates a lower-level network error (disconnect, DNS, TLS, etc.).
                // 没有 HTTP 状态码通常意味着底层网络异常，例如连接断开、DNS、TLS 等。
                return true;

            return statusCode switch
            {
                // 408 Request Timeout
                // 408 请求超时
                HttpStatusCode.RequestTimeout => true,
                // 425 Too Early
                // 425 请求过早
                (HttpStatusCode)425 => true,
                // 429 Too Many Requests
                // 429 请求过多
                HttpStatusCode.TooManyRequests => true,
                // 502 Bad Gateway
                // 502 错误网关
                HttpStatusCode.BadGateway => true,
                // 503 Service Unavailable
                // 503 服务不可用
                HttpStatusCode.ServiceUnavailable => true,
                // 504 Gateway Timeout
                // 504 网关超时
                HttpStatusCode.GatewayTimeout => true,
                _ => false
            };
        }
    }
}