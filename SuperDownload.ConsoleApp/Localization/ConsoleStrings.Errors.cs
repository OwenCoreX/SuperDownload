using System;

namespace SuperDownload.ConsoleApp.Localization
{
    public sealed partial class ConsoleStrings
    {
        public string ErrorSectionHttpStatus => IsZhCn ? "HTTP 状态码:" : "HTTP Status Code:";
        public string ErrorSectionCauses => IsZhCn ? "可能原因:" : "Possible Causes:";
        public string ErrorSectionSuggestions => IsZhCn ? "建议操作:" : "What to do:";
        public string ErrorSectionRawDetails => IsZhCn ? "详细错误信息:" : "Error Details:";

        public (string CodeLabel, string Explanation) DescribeHttpStatusCode(int? statusCode)
        {
            if (!statusCode.HasValue || statusCode.Value <= 0)
            {
                return IsZhCn
                    ? ("0 (无 HTTP 响应)", "请求未收到服务器 HTTP 响应（通常在 DNS 解析、TCP 连接、代理隧道、TLS 握手阶段或本地系统发生错误）。")
                    : ("0 (No HTTP Response)", "No HTTP response was received from the server (failed during DNS, TCP, proxy, TLS handshake, or local I/O).");
            }

            int code = statusCode.Value;
            (string phrase, string zh, string en) = code switch
            {
                200 => ("OK", "请求成功，服务器已正常返回资源。", "Request succeeded and the server returned the resource."),
                206 => ("Partial Content", "请求成功，服务器已返回指定字节范围的分块内容（支持断点续传）。", "Server returned the requested byte range (supports resumable/chunked download)."),
                301 => ("Moved Permanently", "资源已永久重定向到新的 URL。", "Resource has permanently moved to a new URL."),
                302 => ("Found", "资源已临时重定向到其他 URL。", "Resource is temporarily redirected to another URL."),
                303 => ("See Other", "请通过 GET 方法重定向至目标 URL 获取资源。", "Redirect to the target URL using GET."),
                304 => ("Not Modified", "资源自上次请求后未发生变化。", "Resource has not been modified since the last request."),
                307 => ("Temporary Redirect", "资源临时重定向，保持原请求方法不变。", "Temporary redirect preserving the original HTTP method."),
                308 => ("Permanent Redirect", "资源永久重定向，保持原请求方法不变。", "Permanent redirect preserving the original HTTP method."),
                400 => ("Bad Request", "请求格式无效或参数错误，服务器无法解析该请求。", "The server could not understand the request due to invalid syntax or parameters."),
                401 => ("Unauthorized", "需要身份认证，未提供有效的登录凭据或令牌。", "Authentication is required and valid credentials or token were not provided."),
                403 => ("Forbidden", "服务器拒绝访问该资源（可能是权限不足、防盗链拦截或链接签名过期）。", "The server refused access (insufficient permissions, anti-hotlinking, or expired signature)."),
                404 => ("Not Found", "请求的资源在服务器上不存在或已被移除。", "The requested resource could not be found on the server."),
                405 => ("Method Not Allowed", "服务器不支持当前请求方法（如 HEAD 或 GET）。", "The server does not allow the HTTP method used for this resource."),
                407 => ("Proxy Authentication Required", "当前代理服务器要求进行身份验证。", "The proxy server requires authentication before forwarding the request."),
                408 => ("Request Timeout", "服务器等待客户端发送请求超时。", "The server timed out waiting for the request."),
                410 => ("Gone", "目标资源已被永久删除且不再可用。", "The requested resource is permanently gone and no longer available."),
                412 => ("Precondition Failed", "前置条件不满足（例如远端文件 ETag 或修改时间已变化）。", "A request precondition failed (e.g., remote ETag or Last-Modified changed)."),
                416 => ("Range Not Satisfiable", "请求的字节范围超出远端文件实际大小。", "The requested byte range is outside the remote file's size."),
                421 => ("Misdirected Request", "请求被发送到了无法处理该域名的服务器（常见于 HTTP/2 连接复用）。", "The request was directed to a server unable to produce a response (often HTTP/2 coalescing)."),
                429 => ("Too Many Requests", "请求过于频繁，触发了服务器或 CDN 的速率限制。", "Too many requests were sent in a given time window (rate limited)."),
                451 => ("Unavailable For Legal Reasons", "因法律或地区合规限制，服务器拒绝提供该资源。", "The resource is unavailable due to legal or regional restrictions."),
                500 => ("Internal Server Error", "服务器内部发生未预期的错误。", "The server encountered an unexpected internal error."),
                502 => ("Bad Gateway", "网关错误，代理或 CDN 从上游源站收到了无效响应。", "The gateway or proxy received an invalid response from the upstream server."),
                503 => ("Service Unavailable", "服务器暂时过载或正在维护，当前无法处理请求。", "The server is temporarily overloaded or down for maintenance."),
                504 => ("Gateway Timeout", "网关超时，代理或 CDN 等待上游源站响应超时。", "The gateway or proxy timed out waiting for the upstream server."),
                511 => ("Network Authentication Required", "当前网络需要进行认证登录（常见于校园网或公共 Wi-Fi 的 Captive Portal）。", "Network authentication is required (typical of a Wi-Fi captive portal)."),
                520 => ("Web Server Returned an Unknown Error", "CDN（如 Cloudflare）从源站收到未知或异常响应。", "CDN (e.g., Cloudflare) received an unknown or unexpected response from the origin."),
                521 => ("Web Server Is Down", "源站服务器拒绝了 CDN 的连接。", "The origin web server refused connections from the CDN."),
                522 => ("Connection Timed Out", "CDN 连接源站服务器超时。", "CDN timed out while connecting to the origin server."),
                523 => ("Origin Is Unreachable", "CDN 无法路由或访问到源站服务器。", "CDN could not reach the origin server."),
                524 => ("A Timeout Occurred", "CDN 已连上源站，但等待源站返回响应超时。", "CDN connected to the origin, but timed out waiting for an HTTP response."),
                525 => ("SSL Handshake Failed", "CDN 与源站之间的 SSL/TLS 握手失败。", "SSL/TLS handshake failed between the CDN and the origin server."),
                526 => ("Invalid SSL Certificate", "源站 SSL 证书无效，CDN 校验未通过。", "CDN could not validate the origin server's SSL certificate."),
                >= 100 and <= 199 => ("Informational", "信息性响应，表示请求已接收并正在继续处理。", "Informational response indicating the request is being processed."),
                >= 200 and <= 299 => ("Success", "请求已被服务器成功接收并处理。", "The request was successfully received and processed."),
                >= 300 and <= 399 => ("Redirection", "需要进一步的重定向操作以完成请求。", "Further redirection is required to complete the request."),
                >= 400 and <= 499 => ("Client Error", "客户端请求错误，服务器拒绝或无法完成该请求。", "Client-side error: the server rejected or could not fulfill the request."),
                >= 500 and <= 599 => ("Server Error", "服务端错误，服务器在处理合法请求时发生故障。", "Server-side error: the server failed to fulfill a valid request."),
                _ => ("Unknown Status", "未识别的 HTTP 状态码。", "Unrecognized HTTP status code.")
            };

            return ($"{code} {phrase}", IsZhCn ? zh : en);
        }

        // 401 / 403
        public string ErrTitleAuthForbidden => IsZhCn
            ? "访问被拒绝 (HTTP 401/403)"
            : "Access Denied (HTTP 401/403)";
        public string[] ErrReasonsAuthForbidden => IsZhCn
            ?
            [
                "下载链接中的临时签名或令牌（Token）可能已过期。",
                "目标服务器要求特定的 Referer、User-Agent、Cookie 或登录凭据。",
                "服务器限制了当前 IP 地区或单 IP 并发访问权限。"
            ]
            :
            [
                "The signed download URL or temporary access token may have expired.",
                "The server requires specific Referer, User-Agent, cookies, or authentication.",
                "Access may be restricted by IP region or anti-hotlinking rules."
            ];
        public string[] ErrSuggestionsAuthForbidden => IsZhCn
            ?
            [
                "重新从原网页获取最新的下载链接后再试。",
                "在配置文件 (.jsonc) 中尝试修改 userAgent 为常见浏览器标识。",
                "若该资源需要登录态，请先在浏览器中确认可公开直链下载。"
            ]
            :
            [
                "Obtain a fresh download URL from the source page and retry.",
                "Try changing userAgent in settings (.jsonc) to a standard browser User-Agent.",
                "Verify whether the resource requires browser cookies or an authenticated session."
            ];

        // 404 / 410
        public string ErrTitleNotFound => IsZhCn
            ? "远端文件不存在 (HTTP 404/410)"
            : "Remote File Not Found (HTTP 404/410)";
        public string[] ErrReasonsNotFound => IsZhCn
            ?
            [
                "目标文件已被服务器移除、下架或链接已失效。",
                "输入的 URL 存在拼写错误、截断或缺少查询参数。"
            ]
            :
            [
                "The target file has been removed, expired, or permanently deleted (410).",
                "The URL may contain a typo, be truncated, or be missing query parameters."
            ];
        public string[] ErrSuggestionsNotFound => IsZhCn
            ?
            [
                "仔细核对下载链接是否完整无误。",
                "返回原发布页面确认该文件是否已更换新版本链接。"
            ]
            :
            [
                "Double-check that the entire URL was pasted accurately.",
                "Visit the source page to check if the file was moved or replaced."
            ];

        // 407
        public string ErrTitleProxyAuth => IsZhCn
            ? "代理服务器需要身份验证 (HTTP 407)"
            : "Proxy Authentication Required (HTTP 407)";
        public string[] ErrReasonsProxyAuth => IsZhCn
            ?
            [
                "当前使用的 HTTP/HTTPS 代理服务器要求提供用户名和密码。",
                "配置文件中的 proxyUrl 未包含认证信息或凭据有误。"
            ]
            :
            [
                "The configured HTTP/HTTPS proxy server requires authentication.",
                "The proxyUrl setting is missing credentials or contains invalid credentials."
            ];
        public string[] ErrSuggestionsProxyAuth => IsZhCn
            ?
            [
                "在配置文件 (.jsonc) 的 proxyUrl 中按 http://user:pass@host:port 格式填写代理凭据。",
                "若不需要代理，可将 proxyMode 设为 \"direct\" 直接连接。"
            ]
            :
            [
                "Configure credentials in proxyUrl in settings (.jsonc) using http://user:pass@host:port.",
                "If a proxy is not required, set proxyMode to \"direct\" to bypass the proxy."
            ];

        // 412 / 416 / ResourceChanged
        public string ErrTitleResourceChanged => IsZhCn
            ? "远端资源已变更或分块区间失效 (HTTP 412/416)"
            : "Remote Resource Changed or Range Invalid (HTTP 412/416)";
        public string[] ErrReasonsResourceChanged => IsZhCn
            ?
            [
                "服务器上的文件在下载期间被更新，ETag 或文件大小与本地断点不一致。",
                "本地断点记录的分块字节区间已超出远端文件当前长度。"
            ]
            :
            [
                "The remote file was updated while downloading (ETag or size mismatch).",
                "The requested byte range from the local checkpoint is no longer valid."
            ];
        public string[] ErrSuggestionsResourceChanged => IsZhCn
            ?
            [
                "删除对应的 .superdownload.downloading 和 .superdownload.downloading.json 断点文件。",
                "重新发起该链接的下载任务以获取最新完整文件。"
            ]
            :
            [
                "Delete the .superdownload.downloading and .superdownload.downloading.json checkpoint files.",
                "Start a fresh download for this URL to fetch the updated file."
            ];

        // 429 / 503 / RateLimited
        public string ErrTitleRateLimited => IsZhCn
            ? "触发服务端限流或服务过载 (HTTP 429/503)"
            : "Rate Limited or Service Overloaded (HTTP 429/503)";
        public string[] ErrReasonsRateLimited => IsZhCn
            ?
            [
                "当前并发连接数过高，触发了目标服务器或 CDN 的频率限制。",
                "目标服务器当前负载过高或正处于临时维护状态。"
            ]
            :
            [
                "Too many concurrent connections triggered server or CDN rate limiting.",
                "The remote server is temporarily overloaded or under maintenance."
            ];
        public string[] ErrSuggestionsRateLimited => IsZhCn
            ?
            [
                "在配置文件 (.jsonc) 中调低 maxDegreeOfParallelism（例如改为 4 或 8）。",
                "稍等片刻后按 R 重试，或更换下载镜像源。"
            ]
            :
            [
                "Lower maxDegreeOfParallelism in settings (.jsonc) (e.g., to 4 or 8).",
                "Wait a short while before retrying, or try an alternative mirror."
            ];

        // TLS / SSL
        public string ErrTitleTlsCertificate => IsZhCn
            ? "TLS / SSL 证书校验失败"
            : "TLS / SSL Certificate Validation Failed";
        public string[] ErrReasonsTlsCertificate => IsZhCn
            ?
            [
                "目标站点的 HTTPS 证书已过期、自签名或与域名不匹配。",
                "本地系统时间不准确，导致证书有效期校验失败。",
                "代理软件、企业防火墙或杀毒软件进行了 HTTPS 中间人（MITM）拦截且根证书未受信任。"
            ]
            :
            [
                "The server's HTTPS certificate is expired, self-signed, or mismatched.",
                "Your system clock may be incorrect, causing certificate validity checks to fail.",
                "A proxy, corporate firewall, or antivirus MITM certificate is not trusted by the OS."
            ];
        public string[] ErrSuggestionsTlsCertificate => IsZhCn
            ?
            [
                "检查并同步本机系统日期与时间。",
                "检查代理工具的 MITM 证书是否已安装到系统受信任根证书颁发机构，或尝试将 proxyMode 设为 \"direct\"。",
                "在浏览器中打开该 URL 确认站点证书状态是否正常。"
            ]
            :
            [
                "Verify and synchronize your system date and time.",
                "Check if your proxy MITM root certificate is trusted, or set proxyMode to \"direct\".",
                "Open the URL in a browser to inspect the site's HTTPS certificate."
            ];

        // Stall / ReadIdleTimeout
        public string ErrTitleStallTimeout => IsZhCn
            ? "传输长时间无数据响应（0 B/s 假死超时）"
            : "Transfer Stalled (0 B/s Idle Timeout)";
        public string[] ErrReasonsStallTimeout => IsZhCn
            ?
            [
                "网络连接不稳定或中间代理节点中断了数据流传输。",
                "远端服务器响应极慢，超过了 readIdleTimeoutSeconds 设定的空闲超时阈值。"
            ]
            :
            [
                "The network connection or proxy node stopped delivering data.",
                "The remote server stalled longer than the configured readIdleTimeoutSeconds limit."
            ];
        public string[] ErrSuggestionsStallTimeout => IsZhCn
            ?
            [
                "检查当前网络与代理节点延迟，尝试切换节点或将 proxyMode 改为 \"direct\"。",
                "在配置文件 (.jsonc) 中适当增大 readIdleTimeoutSeconds（例如 90 或 120）。",
                "若服务器限速严重，可适当降低 maxDegreeOfParallelism。"
            ]
            :
            [
                "Check network stability or proxy node health, or try proxyMode \"direct\".",
                "Increase readIdleTimeoutSeconds in settings (.jsonc) (e.g., 90 or 120).",
                "Lower maxDegreeOfParallelism if the server throttles many concurrent streams."
            ];

        // DNS / Connection / Proxy tunnel
        public string ErrTitleNetworkConnection => IsZhCn
            ? "网络连接、DNS 解析或代理隧道失败"
            : "Network, DNS, or Proxy Tunnel Error";
        public string[] ErrReasonsNetworkConnection => IsZhCn
            ?
            [
                "DNS 无法解析目标域名，或目标主机端口拒绝连接。",
                "系统代理 / Clash TUN / 自定义代理未启动、端口配置错误或隧道握手失败。",
                "本地防火墙或网络策略拦截了出站连接。"
            ]
            :
            [
                "DNS failed to resolve the host, or the remote endpoint refused the connection.",
                "The system proxy, Clash TUN, or custom proxy is unreachable or misconfigured.",
                "A local firewall or network policy blocked the outbound connection."
            ];
        public string[] ErrSuggestionsNetworkConnection => IsZhCn
            ?
            [
                "检查本机网络连接是否正常，以及目标网址域名是否拼写正确。",
                "检查配置文件 (.jsonc) 中的 proxyMode 与 proxyUrl；若使用 Clash/TUN，可尝试将 proxyMode 设为 \"direct\" 绕过。",
                "确认代理客户端已正常运行且监听端口与配置一致。"
            ]
            :
            [
                "Verify internet connectivity and check the URL hostname for typos.",
                "Check proxyMode and proxyUrl in settings (.jsonc), or try \"direct\" to bypass Clash/TUN.",
                "Ensure your proxy client is running and listening on the expected port."
            ];

        // Disk space
        public string ErrTitleDiskSpace => IsZhCn
            ? "目标磁盘可用空间不足"
            : "Insufficient Disk Space";
        public string[] ErrReasonsDiskSpace => IsZhCn
            ?
            [
                "保存目录所在磁盘分区的剩余空间小于下载文件所需大小。"
            ]
            :
            [
                "The drive containing the save directory does not have enough free space for this file."
            ];
        public string[] ErrSuggestionsDiskSpace => IsZhCn
            ?
            [
                "清理目标磁盘的冗余文件以释放足够空间。",
                "或在配置文件 (.jsonc) 中将 saveDirectory 更改为剩余空间更大的磁盘目录。"
            ]
            :
            [
                "Free up space on the target drive and retry.",
                "Or change saveDirectory in settings (.jsonc) to a drive with sufficient free space."
            ];

        // Permission denied
        public string ErrTitlePermissionDenied => IsZhCn
            ? "文件或目录写入权限不足"
            : "File or Directory Permission Denied";
        public string[] ErrReasonsPermissionDenied => IsZhCn
            ?
            [
                "当前用户对目标保存目录缺少创建或写入权限。",
                "目标文件正被其他程序占用、设为只读，或位于受保护的系统目录中。"
            ]
            :
            [
                "The current user lacks write permission for the target save directory.",
                "The destination file is locked by another process, read-only, or in a protected folder."
            ];
        public string[] ErrSuggestionsPermissionDenied => IsZhCn
            ?
            [
                "将配置文件 (.jsonc) 中的 saveDirectory 修改为当前用户可写的目录（如 Downloads）。",
                "检查目录权限、关闭占用该文件的程序，或以管理员身份运行。"
            ]
            :
            [
                "Change saveDirectory in settings (.jsonc) to a user-writable folder (e.g., Downloads).",
                "Check folder permissions, close apps locking the file, or run as administrator."
            ];

        // HTML hijacking / Captive Portal
        public string ErrTitleHtmlHijack => IsZhCn
            ? "响应内容被劫持为 HTML 页面（可能遇到登录页或 Captive Portal）"
            : "HTML Response Detected (Possible Login Page or Captive Portal)";
        public string[] ErrReasonsHtmlHijack => IsZhCn
            ?
            [
                "服务器返回了 HTML 网页而非二进制文件流（例如需要网页登录、防盗链拦截页或网盘中转页）。",
                "当前网络环境（如校园网/公共 Wi-Fi）触发了 Captive Portal 认证劫持。"
            ]
            :
            [
                "The server returned an HTML webpage instead of a binary file (e.g., login or interstitial page).",
                "A public Wi-Fi or corporate network captive portal intercepted the HTTP request."
            ];
        public string[] ErrSuggestionsHtmlHijack => IsZhCn
            ?
            [
                "在浏览器中打开该链接，确认是否需要先完成网页认证或获取真实直链。",
                "若处于公共 Wi-Fi / 校园网环境，请先完成网络登录认证后再试。"
            ]
            :
            [
                "Open the URL in a browser to check if authentication or a direct download link is needed.",
                "If on public Wi-Fi or a managed network, complete the captive portal login first."
            ];

        // Redirect error
        public string ErrTitleRedirectError => IsZhCn
            ? "HTTP 重定向异常（跳转过多或协议降级）"
            : "HTTP Redirect Error (Too Many Redirects or Protocol Downgrade)";
        public string[] ErrReasonsRedirectError => IsZhCn
            ?
            [
                "目标链接发生了重定向循环或跳转次数超过安全上限。",
                "重定向过程中发生了不安全的 HTTPS → HTTP 协议降级。"
            ]
            :
            [
                "The URL entered a redirect loop or exceeded the maximum redirect limit.",
                "A redirect attempted an unsafe HTTPS-to-HTTP protocol downgrade."
            ];
        public string[] ErrSuggestionsRedirectError => IsZhCn
            ?
            [
                "在浏览器中打开该链接，复制最终跳转后的直链地址进行下载。",
                "检查代理规则是否错误地重写了目标域名导致循环跳转。"
            ]
            :
            [
                "Open the URL in a browser and copy the final resolved direct link.",
                "Check if proxy rules are rewriting the hostname and causing a redirect loop."
            ];

        // Checkpoint tampered
        public string ErrTitleCheckpointTampered => IsZhCn
            ? "断点续传校验文件损坏或已被篡改"
            : "Checkpoint File Corrupted or Tampered";
        public string[] ErrReasonsCheckpointTampered => IsZhCn
            ?
            [
                "本地 .superdownload.downloading.json 文件未通过 HMAC 完整性校验。",
                "文件可能在异常断电时写入不完整，或被外部手动修改。"
            ]
            :
            [
                "The local .superdownload.downloading.json file failed HMAC integrity verification.",
                "The file may have been corrupted during a crash or manually modified."
            ];
        public string[] ErrSuggestionsCheckpointTampered => IsZhCn
            ?
            [
                "删除损坏的 .superdownload.downloading 及 .json 文件后重新下载。"
            ]
            :
            [
                "Delete the corrupted .superdownload.downloading and .json files, then start a new download."
            ];

        // Server 5xx
        public string ErrTitleServerTransient => IsZhCn
            ? "远端服务器临时错误 (HTTP 5xx)"
            : "Remote Server Temporary Error (HTTP 5xx)";
        public string[] ErrReasonsServerTransient => IsZhCn
            ?
            [
                "目标服务器或上游网关当前发生内部错误或临时不可用。"
            ]
            :
            [
                "The remote server or upstream gateway returned a temporary server-side error."
            ];
        public string[] ErrSuggestionsServerTransient => IsZhCn
            ?
            [
                "稍后按 R 重试，或更换其他可用的下载镜像地址。"
            ]
            :
            [
                "Retry shortly by pressing R, or try an alternative download mirror."
            ];

        // Generic fallback
        public string ErrTitleGeneric => IsZhCn
            ? "下载请求失败"
            : "Download Request Failed";
        public string[] ErrReasonsGeneric => IsZhCn
            ?
            [
                "请求过程中遇到未预期的网络、协议或本地系统错误。"
            ]
            :
            [
                "An unexpected network, protocol, or local system error occurred."
            ];
        public string[] ErrSuggestionsGeneric => IsZhCn
            ?
            [
                "查看下方详细错误信息，排查网络、代理设置或磁盘状态后重试。"
            ]
            :
            [
                "Inspect the error details below, verify network/proxy/disk status, and retry."
            ];
    }
}
