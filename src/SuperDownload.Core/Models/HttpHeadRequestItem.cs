using System.Net;

namespace SuperDownload.Core.Models;

public class HttpHeadRequestItem
{
    public string? Url { get; init; }
    /// <summary>
    /// Final resolved URL after following 3xx redirects, reused by chunk requests to avoid repeated redirect overhead.
    /// 跟随 3xx 重定向后的最终落地 URL，供后续分块请求直接复用以避免重复跳转损耗。
    /// </summary>
    public string? FinalUrl { get; init; }
    public bool IsDownloadable { get; init; }

    public string? MimeType { get; init; }
    public string? FileName { get; init; }

    public long? ContentLength { get; init; }
    public bool SupportsRange { get; init; }

    public string? ETag { get; init; }
    public DateTimeOffset? LastModified { get; init; }

    public string? ContentMd5 { get; set; }
    public string? DigestHeader { get; set; }
    public string? ReprDigestHeader { get; set; }
    public string? CosMetaMd5 { get; set; }
    public string? OssMetaMd5 { get; set; }
    public ExpectedHashInfo? DetectedExpectedHash { get; set; }

    /// <summary>
    /// Compatible alternative mirror URLs automatically discovered via RFC 6249 headers or companion Metalink files.
    /// 通过 RFC 6249 响应头或伴随 Metalink 文件自动发现并验证兼容的等价镜像 URL 列表。
    /// </summary>
    public IReadOnlyList<string> DetectedMirrorUrls { get; set; } = [];

    /// <summary>
    /// Remote server IP address observed during HTTP probing, if available.
    /// 探测阶段观测到的远端服务器 IP 地址（如有）。
    /// </summary>
    public string? RemoteIp { get; set; }

    /// <summary>
    /// Measured RTT in milliseconds observed during HTTP probing, if available.
    /// 探测阶段观测到的网络往返延迟 RTT（毫秒，如有）。
    /// </summary>
    public double? ProbeRttMs { get; set; }

    /// <summary>
    /// Measured HTTP response header duration (TTFB) in milliseconds observed during probing, if available.
    /// 探测阶段观测到的完整 HTTP 响应头耗时 TTFB（毫秒，如有；代理场景下可避免本地回环连接 RTT 误判）。
    /// </summary>
    public double? ProbeTtfbMs { get; set; }

    /// <summary>
    /// Resolved physical server location in "{City}, {Region}, {Country}" format (or "Local Proxy"), if enabled and resolved within timeout.
    /// 探测到的服务器物理位置（"{City}, {Region}, {Country}" 格式或 "Local Proxy"）。
    /// </summary>
    public string? ServerLocation { get; set; }

    public bool IsSuccess { get; init; }
    public HttpStatusCode HttpStatusCode { get; init; }
    public int HttpStatusCodeInt => (int)HttpStatusCode;
    public DownloadErrorCategory? ErrorCategory { get; init; }
    public string? ErrorMessage { get; init; }
    public Exception? Exception { get; init; }

    public string? HttpHeadersString { get; init; }
    public string? RequestHeadersString { get; init; }
    public string? HttpStatusLine { get; init; }
    public IReadOnlyList<KeyValuePair<string, IReadOnlyList<string>>> ResponseHeaders { get; init; } = [];
    public IReadOnlyList<KeyValuePair<string, IReadOnlyList<string>>> ContentHeaders { get; init; } = [];
    public Version? HttpVersion { get; init; }
    public IReadOnlyList<HttpRedirectHop> RedirectHops { get; init; } = [];
    public int RedirectCount => RedirectHops.Count;
    public bool HasHttpsToHttpDowngrade { get; init; }
    public HttpResponseMessage? HttpRawResponseMessage { get; init; }

    public string FileSize => Helpers.FileHelper.ToReadableFileSize(ContentLength);

}