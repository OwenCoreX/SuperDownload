using System.Net;

namespace SuperDownload.Core.Models
{
    /// <summary>
    /// High-level classification of HTTP and transport errors for tiered recovery decisions.
    /// HTTP 与底层传输错误的高层分类，用于分级恢复与处置决策。
    /// </summary>
    public enum DownloadErrorCategory
    {
        /// <summary>
        /// Transient network, DNS, TCP reset, header timeout, read idle timeout, or premature EOF.
        /// 底层网络、DNS、TCP 重置、响应头超时、读假死超时或流提前结束等瞬态故障。
        /// </summary>
        NetworkTransient = 0,

        /// <summary>
        /// Fatal TLS/SSL certificate validation error (expired, untrusted, or hostname mismatch).
        /// 致命 TLS/SSL 证书校验异常（过期、不受信任或域名不匹配），不可盲目重试。
        /// </summary>
        TlsCertificateError = 1,

        /// <summary>
        /// Transient HTTP server or gateway error (408, 425, 500, 502, 503, 504, 520-524).
        /// HTTP 服务端或网关瞬态错误（408、425、500、502、503、504、520-524）。
        /// </summary>
        ServerTransient = 2,

        /// <summary>
        /// Server or CDN rate limiting (429 Too Many Requests); requires backoff and concurrency throttling.
        /// 服务端或 CDN 频控限流（429），需退避重试并动态降低并发度。
        /// </summary>
        RateLimited = 3,

        /// <summary>
        /// Server ignored Range header (e.g., returned 200 OK); requires single-stream fallback.
        /// 服务端忽略 Range 请求头（如返回 200 OK），需降级为单流顺序下载。
        /// </summary>
        RangeNotSupported = 4,

        /// <summary>
        /// Remote resource changed or range became invalid (412, 416, or ETag mismatch); requires task reset.
        /// 远端资源已变更或分块区间失效（412、416 或 ETag 不匹配），需废弃旧断点并重头下载。
        /// </summary>
        ResourceChanged = 5,

        /// <summary>
        /// Protocol or payload violation (204/205 empty response, invalid Content-Range, or HTML hijacking).
        /// 协议或内容完整性违背（204/205 空响应、Content-Range 错位或 Content-Type 被劫持为 HTML）。
        /// </summary>
        ProtocolViolation = 6,

        /// <summary>
        /// Redirect failure (redirect loop or unsafe HTTPS-to-HTTP downgrade).
        /// 重定向异常（重定向循环或非安全的 HTTPS 降级至 HTTP）。
        /// </summary>
        RedirectError = 7,

        /// <summary>
        /// Non-retryable client or business error (400, 401, 403, 404, 407, 410, 451, 501, 505, 511).
        /// 不可重试的致命客户端或业务错误（400、401、403、404、407、410、451、501、505、511），立即熔断。
        /// </summary>
        FatalClientError = 8,

        /// <summary>
        /// Insufficient free disk space on the target drive.
        /// 目标磁盘剩余可用空间不足。
        /// </summary>
        InsufficientDiskSpace = 9,

        /// <summary>
        /// Access denied or insufficient filesystem write permission for the target path.
        /// 目标目录或文件缺少写入权限（访问被拒绝）。
        /// </summary>
        PermissionDenied = 10,

        /// <summary>
        /// Resumable checkpoint metadata failed integrity verification or was tampered with.
        /// 断点续传校验文件未通过完整性校验或已被人为篡改。
        /// </summary>
        CheckpointTampered = 11
    }

    /// <summary>
    /// Base structured exception carrying error category, HTTP status code, retryability, and optional Retry-After delay.
    /// 携带错误分类、HTTP 状态码、可重试标志及可选 Retry-After 延迟的结构化下载异常基类。
    /// </summary>
    public class DownloadException : Exception
    {
        public DownloadErrorCategory Category { get; }
        public HttpStatusCode? StatusCode { get; }
        public bool IsRetryable { get; }
        public TimeSpan? RetryAfter { get; }

        public DownloadException(
            DownloadErrorCategory category,
            string message,
            HttpStatusCode? statusCode = null,
            bool isRetryable = false,
            TimeSpan? retryAfter = null,
            Exception? innerException = null)
            : base(message, innerException)
        {
            Category = category;
            StatusCode = statusCode;
            IsRetryable = isRetryable;
            RetryAfter = retryAfter;
        }
    }

    /// <summary>
    /// Raised when the server ignores a Range request (e.g., returns 200 OK), signaling fallback to single-stream download.
    /// 当服务端忽略 Range 请求（如返回 200 OK）时抛出，用于通知引擎降级为单流下载。
    /// </summary>
    public sealed class RangeNotSupportedException : DownloadException
    {
        public RangeNotSupportedException(string message, HttpStatusCode? statusCode = HttpStatusCode.OK)
            : base(DownloadErrorCategory.RangeNotSupported, message, statusCode, isRetryable: false)
        {
        }
    }

    /// <summary>
    /// Raised when remote file consistency is broken (412, 416, or ETag mismatch), requiring a clean restart.
    /// 当远端文件一致性被破坏（412、416 或 ETag 不一致）时抛出，提示需废弃旧断点并重头下载。
    /// </summary>
    public sealed class ResourceChangedException : DownloadException
    {
        public ResourceChangedException(string message, HttpStatusCode? statusCode = null)
            : base(DownloadErrorCategory.ResourceChanged, message, statusCode, isRetryable: false)
        {
        }
    }

    /// <summary>
    /// Raised when the server responds with HTTP 429 Too Many Requests, triggering backoff and concurrency throttling.
    /// 当服务端返回 HTTP 429 频控限流时抛出，触发退避等待并通知调度器动态降低并发度。
    /// </summary>
    public sealed class RateLimitedException : DownloadException
    {
        public RateLimitedException(string message, TimeSpan? retryAfter = null)
            : base(DownloadErrorCategory.RateLimited, message, HttpStatusCode.TooManyRequests, isRetryable: true, retryAfter: retryAfter)
        {
        }
    }

    /// <summary>
    /// Raised when the target drive does not have enough free space for the download.
    /// 当目标磁盘剩余可用空间不足以容纳待下载文件时抛出。
    /// </summary>
    public sealed class InsufficientDiskSpaceException : DownloadException
    {
        public long RequiredBytes { get; }
        public long AvailableBytes { get; }

        public InsufficientDiskSpaceException(string message, long requiredBytes, long availableBytes)
            : base(DownloadErrorCategory.InsufficientDiskSpace, message, statusCode: null, isRetryable: false)
        {
            RequiredBytes = requiredBytes;
            AvailableBytes = availableBytes;
        }
    }

    /// <summary>
    /// Raised when writing to the target directory or file is denied by OS permissions.
    /// 当操作系统拒绝向目标目录或文件执行写入操作时抛出。
    /// </summary>
    public sealed class PermissionDeniedException : DownloadException
    {
        public PermissionDeniedException(string message, Exception? innerException = null)
            : base(DownloadErrorCategory.PermissionDenied, message, statusCode: null, isRetryable: false, innerException: innerException)
        {
        }
    }

    /// <summary>
    /// Raised when a resumable checkpoint JSON file fails HMAC integrity verification or structural checks.
    /// 当断点续传 JSON 文件未通过 HMAC 完整性验证或结构检查时抛出。
    /// </summary>
    public sealed class CheckpointTamperedException : DownloadException
    {
        public string CheckpointPath { get; }

        public CheckpointTamperedException(string checkpointPath, string message, Exception? innerException = null)
            : base(DownloadErrorCategory.CheckpointTampered, message, statusCode: null, isRetryable: false, innerException: innerException)
        {
            CheckpointPath = checkpointPath;
        }
    }
}
