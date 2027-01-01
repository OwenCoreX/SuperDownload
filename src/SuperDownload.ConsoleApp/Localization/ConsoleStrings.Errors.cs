using System;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using SuperDownload.Core.Engine;
using SuperDownload.Core.Models;

namespace SuperDownload.ConsoleApp.Localization
{
    public sealed partial class ConsoleStrings
    {
        public string ErrorSectionHttpStatus => T("HTTP Status Code:", "HTTP 状态码:", "HTTP 狀態碼:");
        public string ErrorSectionCauses => T("Possible Causes:", "可能原因:", "可能原因:");
        public string ErrorSectionSuggestions => T("What to do:", "建议操作:", "建議操作:");
        public string ErrorSectionRawDetails => T("Error Details:", "详细错误信息:", "詳細錯誤訊息:");

        public (string CodeLabel, string Explanation) DescribeHttpStatusCode(int? statusCode)
        {
            if (!statusCode.HasValue || statusCode.Value <= 0)
            {
                return (
                    T("0 (No HTTP Response)", "0 (无 HTTP 响应)", "0 (無 HTTP 回應)"),
                    T(
                        "No HTTP response was received from the server (failed during DNS, TCP, proxy, TLS handshake, or local I/O).",
                        "请求未收到服务器 HTTP 响应（通常在 DNS 解析、TCP 连接、代理隧道、TLS 握手阶段或本地系统发生错误）。",
                        "請求未收到伺服器 HTTP 回應（通常在 DNS 解析、TCP 連線、代理通道、TLS 交握階段或本機系統發生錯誤）。"));
            }

            int code = statusCode.Value;
            (string phrase, string en, string zhCn, string zhTw) = code switch
            {
                200 => ("OK",
                    "Request succeeded and the server returned the resource.",
                    "请求成功，服务器已正常返回资源。",
                    "請求成功，伺服器已正常傳回資源。"),
                206 => ("Partial Content",
                    "Server returned the requested byte range (supports resumable/chunked download).",
                    "请求成功，服务器已返回指定字节范围的分块内容（支持断点续传）。",
                    "請求成功，伺服器已傳回指定位元組範圍的分塊內容（支援斷點續傳）。"),
                301 => ("Moved Permanently",
                    "Resource has permanently moved to a new URL.",
                    "资源已永久重定向到新的 URL。",
                    "資源已永久重新導向到新的 URL。"),
                302 => ("Found",
                    "Resource is temporarily redirected to another URL.",
                    "资源已临时重定向到其他 URL。",
                    "資源已暫時重新導向到其他 URL。"),
                303 => ("See Other",
                    "Redirect to the target URL using GET.",
                    "请通过 GET 方法重定向至目标 URL 获取资源。",
                    "請透過 GET 方法重新導向至目標 URL 取得資源。"),
                304 => ("Not Modified",
                    "Resource has not been modified since the last request.",
                    "资源自上次请求后未发生变化。",
                    "資源自上次請求後未發生變更。"),
                307 => ("Temporary Redirect",
                    "Temporary redirect preserving the original HTTP method.",
                    "资源临时重定向，保持原请求方法不变。",
                    "資源暫時重新導向，保持原請求方法不變。"),
                308 => ("Permanent Redirect",
                    "Permanent redirect preserving the original HTTP method.",
                    "资源永久重定向，保持原请求方法不变。",
                    "資源永久重新導向，保持原請求方法不變。"),
                400 => ("Bad Request",
                    "The server could not understand the request due to invalid syntax or parameters.",
                    "请求格式无效或参数错误，服务器无法解析该请求。",
                    "請求格式無效或參數錯誤，伺服器無法解析該請求。"),
                401 => ("Unauthorized",
                    "Authentication is required and valid credentials or token were not provided.",
                    "需要身份认证，未提供有效的登录凭据或令牌。",
                    "需要身分驗證，未提供有效的登入認證或權杖。"),
                403 => ("Forbidden",
                    "The server refused access (insufficient permissions, anti-hotlinking, or expired signature).",
                    "服务器拒绝访问该资源（可能是权限不足、防盗链拦截或链接签名过期）。",
                    "伺服器拒絕存取該資源（可能是權限不足、防盜鏈攔截或連結簽章過期）。"),
                404 => ("Not Found",
                    "The requested resource could not be found on the server.",
                    "请求的资源在服务器上不存在或已被移除。",
                    "請求的資源在伺服器上不存在或已被移除。"),
                405 => ("Method Not Allowed",
                    "The server does not allow the HTTP method used for this resource.",
                    "服务器不支持当前请求方法（如 HEAD 或 GET）。",
                    "伺服器不支援目前的請求方法（如 HEAD 或 GET）。"),
                407 => ("Proxy Authentication Required",
                    "The proxy server requires authentication before forwarding the request.",
                    "当前代理服务器要求进行身份验证。",
                    "目前的代理伺服器要求進行身分驗證。"),
                408 => ("Request Timeout",
                    "The server timed out waiting for the request.",
                    "服务器等待客户端发送请求超时。",
                    "伺服器等待用戶端傳送請求逾時。"),
                410 => ("Gone",
                    "The requested resource is permanently gone and no longer available.",
                    "目标资源已被永久删除且不再可用。",
                    "目標資源已被永久刪除且不再可用。"),
                412 => ("Precondition Failed",
                    "A request precondition failed (e.g., remote ETag or Last-Modified changed).",
                    "前置条件不满足（例如远端文件 ETag 或修改时间已变化）。",
                    "前置條件不符（例如遠端檔案 ETag 或修改時間已變更）。"),
                416 => ("Range Not Satisfiable",
                    "The requested byte range is outside the remote file's size.",
                    "请求的字节范围超出远端文件实际大小。",
                    "請求的位元組範圍超出遠端檔案實際大小。"),
                421 => ("Misdirected Request",
                    "The request was directed to a server unable to produce a response (often HTTP/2 coalescing).",
                    "请求被发送到了无法处理该域名的服务器（常见于 HTTP/2 连接复用）。",
                    "請求被傳送到無法處理該網域的伺服器（常見於 HTTP/2 連線多工）。"),
                429 => ("Too Many Requests",
                    "Too many requests were sent in a given time window (rate limited).",
                    "请求过于频繁，触发了服务器或 CDN 的速率限制。",
                    "請求過於頻繁，觸發了伺服器或 CDN 的速率限制。"),
                451 => ("Unavailable For Legal Reasons",
                    "The resource is unavailable due to legal or regional restrictions.",
                    "因法律或地区合规限制，服务器拒绝提供该资源。",
                    "因法律或地區合規限制，伺服器拒絕提供該資源。"),
                500 => ("Internal Server Error",
                    "The server encountered an unexpected internal error.",
                    "服务器内部发生未预期的错误。",
                    "伺服器內部發生未預期的錯誤。"),
                502 => ("Bad Gateway",
                    "The gateway or proxy received an invalid response from the upstream server.",
                    "网关错误，代理或 CDN 从上游源站收到了无效响应。",
                    "閘道錯誤，代理或 CDN 從上游來源站收到了無效回應。"),
                503 => ("Service Unavailable",
                    "The server is temporarily overloaded or down for maintenance.",
                    "服务器暂时过载或正在维护，当前无法处理请求。",
                    "伺服器暫時過載或正在維護，目前無法處理請求。"),
                504 => ("Gateway Timeout",
                    "The gateway or proxy timed out waiting for the upstream server.",
                    "网关超时，代理或 CDN 等待上游源站响应超时。",
                    "閘道逾時，代理或 CDN 等待上游來源站回應逾時。"),
                511 => ("Network Authentication Required",
                    "Network authentication is required (typical of a Wi-Fi captive portal).",
                    "当前网络需要进行认证登录（常见于校园网或公共 Wi-Fi 的 Captive Portal）。",
                    "目前網路需要進行驗證登入（常見於校園網或公共 Wi-Fi 的 Captive Portal）。"),
                520 => ("Web Server Returned an Unknown Error",
                    "CDN (e.g., Cloudflare) received an unknown or unexpected response from the origin.",
                    "CDN（如 Cloudflare）从源站收到未知或异常响应。",
                    "CDN（如 Cloudflare）從來源站收到未知或異常回應。"),
                521 => ("Web Server Is Down",
                    "The origin web server refused connections from the CDN.",
                    "源站服务器拒绝了 CDN 的连接。",
                    "來源站伺服器拒絕了 CDN 的連線。"),
                522 => ("Connection Timed Out",
                    "CDN timed out while connecting to the origin server.",
                    "CDN 连接源站服务器超时。",
                    "CDN 連線來源站伺服器逾時。"),
                523 => ("Origin Is Unreachable",
                    "CDN could not reach the origin server.",
                    "CDN 无法路由或访问到源站服务器。",
                    "CDN 無法路由或存取來源站伺服器。"),
                524 => ("A Timeout Occurred",
                    "CDN connected to the origin, but timed out waiting for an HTTP response.",
                    "CDN 已连上源站，但等待源站返回响应超时。",
                    "CDN 已連上來源站，但等待來源站傳回回應逾時。"),
                525 => ("SSL Handshake Failed",
                    "SSL/TLS handshake failed between the CDN and the origin server.",
                    "CDN 与源站之间的 SSL/TLS 握手失败。",
                    "CDN 與來源站之間的 SSL/TLS 交握失敗。"),
                526 => ("Invalid SSL Certificate",
                    "CDN could not validate the origin server's SSL certificate.",
                    "源站 SSL 证书无效，CDN 校验未通过。",
                    "來源站 SSL 憑證無效，CDN 校驗未通過。"),
                >= 100 and <= 199 => ("Informational",
                    "Informational response indicating the request is being processed.",
                    "信息性响应，表示请求已接收并正在继续处理。",
                    "資訊性回應，表示請求已接收並正在繼續處理。"),
                >= 200 and <= 299 => ("Success",
                    "The request was successfully received and processed.",
                    "请求已被服务器成功接收并处理。",
                    "請求已被伺服器成功接收並處理。"),
                >= 300 and <= 399 => ("Redirection",
                    "Further redirection is required to complete the request.",
                    "需要进一步的重定向操作以完成请求。",
                    "需要進一步的重新導向操作以完成請求。"),
                >= 400 and <= 499 => ("Client Error",
                    "Client-side error: the server rejected or could not fulfill the request.",
                    "客户端请求错误，服务器拒绝或无法完成该请求。",
                    "用戶端請求錯誤，伺服器拒絕或無法完成該請求。"),
                >= 500 and <= 599 => ("Server Error",
                    "Server-side error: the server failed to fulfill a valid request.",
                    "服务端错误，服务器在处理合法请求时发生故障。",
                    "伺服器端錯誤，伺服器在處理合法請求時發生故障。"),
                _ => ("Unknown Status",
                    "Unrecognized HTTP status code.",
                    "未识别的 HTTP 状态码。",
                    "無法識別的 HTTP 狀態碼。")
            };

            return ($"{code} {phrase}", T(en, zhCn, zhTw));
        }

        // 401 / 403
        public string ErrTitleAuthForbidden => T(
            "Access Denied (HTTP 401/403)",
            "访问被拒绝 (HTTP 401/403)",
            "存取被拒 (HTTP 401/403)");
        public string[] ErrReasonsAuthForbidden => IsZhTw
            ?
            [
                "下載連結中的暫時簽章或權杖（Token）可能已過期。",
                "目標伺服器要求特定的 Referer、User-Agent、Cookie 或登入認證。",
                "伺服器限制了目前的 IP 地區或單 IP 併發存取權限。"
            ]
            : IsZhCn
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
        public string[] ErrSuggestionsAuthForbidden => IsZhTw
            ?
            [
                "重新從原網頁取得最新的下載連結後再試。",
                "在設定檔 (.jsonc) 中嘗試修改 userAgent 為常見瀏覽器識別字串。",
                "若該資源需要登入狀態，請先在瀏覽器中確認可公開直鏈下載。"
            ]
            : IsZhCn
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
        public string ErrTitleSignedUrlIncomplete(int statusCode) => T(
            $"Server Returned Incomplete Signed URL (HTTP {statusCode})",
            $"服务端返回了参数残缺的签名链接 (HTTP {statusCode})",
            $"伺服器傳回了參數殘缺的簽章連結 (HTTP {statusCode})");

        public string[] ErrReasonsSignedUrlIncomplete(string paramName, int statusCode) => IsZhTw
            ?
            [
                $"遠端伺服器或 CDN 邊緣節點在 302 重新導向/簽章時產生了殘缺連結（參數 {paramName}= 為空）。",
                $"下載器僅依標準 HTTP 協定請求該連結，因此伺服器本身傳回了 HTTP {statusCode} 錯誤，並非下載器異常。"
            ]
            : IsZhCn
            ?
            [
                $"远端服务器或 CDN 边缘节点在 302 重定向/签名时生成了残缺链接（参数 {paramName}= 为空）。",
                $"下载器仅按标准 HTTP 协议请求该链接，因此服务器自身返回了 HTTP {statusCode} 错误，并非下载器异常。"
            ]
            :
            [
                $"The remote server or CDN edge generated an incomplete signed URL (parameter {paramName}= is empty).",
                $"The downloader followed standard HTTP redirects as instructed, so the HTTP {statusCode} error comes from the server itself."
            ];

        public string[] ErrSuggestionsSignedUrlIncomplete => IsZhTw
            ?
            [
                "可按 F3 切換代理模式或更換代理節點，避開異常 CDN 邊緣節點後按 R 重試。",
                "若仍失敗，請在瀏覽器重新取得完整下載連結後再試。"
            ]
            : IsZhCn
            ?
            [
                "可按 F3 切换代理模式或更换代理节点，避开异常 CDN 边缘节点后按 R 重试。",
                "若仍失败，请在浏览器重新获取完整下载链接后再试。"
            ]
            :
            [
                "Press F3 to switch proxy mode or node to bypass the faulty CDN edge, then press R to retry.",
                "If it still fails, obtain a fresh download URL from your browser and try again."
            ];

        public string ErrTitleNotFound => T(
            "Remote File Not Found (HTTP 404/410)",
            "远端文件不存在 (HTTP 404/410)",
            "遠端檔案不存在 (HTTP 404/410)");
        public string[] ErrReasonsNotFound => IsZhTw
            ?
            [
                "目標檔案已被伺服器移除、下架或連結已失效。",
                "輸入的 URL 存在拼寫錯誤、截斷或缺少查詢參數。"
            ]
            : IsZhCn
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
        public string[] ErrSuggestionsNotFound => IsZhTw
            ?
            [
                "仔細核對下載連結是否完整無誤。",
                "返回原發佈頁面確認該檔案是否已更換新版本連結。"
            ]
            : IsZhCn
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
        public string ErrTitleProxyAuth => T(
            "Proxy Authentication Required (HTTP 407)",
            "代理服务器需要身份验证 (HTTP 407)",
            "代理伺服器需要身分驗證 (HTTP 407)");
        public string[] ErrReasonsProxyAuth => IsZhTw
            ?
            [
                "目前使用的 HTTP/HTTPS 代理伺服器要求提供使用者名稱與密碼。",
                "設定檔中的 proxyUrl 未包含驗證資訊或認證有誤。"
            ]
            : IsZhCn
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
        public string[] ErrSuggestionsProxyAuth => IsZhTw
            ?
            [
                "在設定檔 (.jsonc) 的 proxyUrl 中按 http://user:pass@host:port 格式填寫代理認證。",
                "若不需要代理，可將 proxyMode 設為 \"direct\" 直接連線。"
            ]
            : IsZhCn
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
        public string ErrTitleResourceChanged => T(
            "Remote Resource Changed or Range Invalid (HTTP 412/416)",
            "远端资源已变更或分块区间失效 (HTTP 412/416)",
            "遠端資源已變更或分塊區間失效 (HTTP 412/416)");
        public string[] ErrReasonsResourceChanged => IsZhTw
            ?
            [
                "伺服器上的檔案在下載期間被更新，ETag 或檔案大小與本機斷點不一致。",
                "本機斷點記錄的分塊位元組區間已超出遠端檔案目前長度。"
            ]
            : IsZhCn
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
        public string[] ErrSuggestionsResourceChanged => IsZhTw
            ?
            [
                "刪除對應的 .superdownload.downloading 和 .superdownload.downloading.json 斷點檔案。",
                "重新發起該連結的下載任務以取得最新完整檔案。"
            ]
            : IsZhCn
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
        public string ErrTitleRateLimited => T(
            "Rate Limited or Service Overloaded (HTTP 429/503)",
            "触发服务端限流或服务过载 (HTTP 429/503)",
            "觸發伺服器端限流或服務過載 (HTTP 429/503)");
        public string[] ErrReasonsRateLimited => IsZhTw
            ?
            [
                "目前的併發連線數過高，觸發了目標伺服器或 CDN 的頻率限制。",
                "目標伺服器目前負載過高或正處於暫時維護狀態。"
            ]
            : IsZhCn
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
        public string[] ErrSuggestionsRateLimited => IsZhTw
            ?
            [
                "在設定檔 (.jsonc) 中調低 maxDegreeOfParallelism（例如改為 4 或 8）。",
                "稍等片刻後按 R 重試，或更換下載鏡像來源。"
            ]
            : IsZhCn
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
        public string ErrTitleTlsCertificate => T(
            "TLS / SSL Certificate Validation Failed",
            "TLS / SSL 证书校验失败",
            "TLS / SSL 憑證校驗失敗");
        public string[] ErrReasonsTlsCertificate => IsZhTw
            ?
            [
                "目標站點的 HTTPS 憑證已過期、自簽署或與網域不符。",
                "本機系統時間不準確，導致憑證有效期校驗失敗。",
                "代理軟體、企業防火牆或防毒軟體進行了 HTTPS 中間人（MITM）攔截且根憑證未受信任。"
            ]
            : IsZhCn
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
        public string[] ErrSuggestionsTlsCertificate => IsZhTw
            ?
            [
                "檢查並同步本機系統日期與時間。",
                "檢查代理工具的 MITM 憑證是否已安裝到系統受信任根憑證授權單位，或嘗試將 proxyMode 設為 \"direct\"。",
                "在瀏覽器中開啟該 URL 確認站點憑證狀態是否正常。"
            ]
            : IsZhCn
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
        public string ErrTitleStallTimeout => T(
            "Transfer Stalled (0 Byte/s Idle Timeout)",
            "传输长时间无数据响应（0 Byte/s 假死超时）",
            "傳輸長時間無資料回應（0 Byte/s 假死逾時）");
        public string[] ErrReasonsStallTimeout => IsZhTw
            ?
            [
                "網路連線不穩定或中間代理節點中斷了資料流傳輸。",
                "遠端伺服器回應極慢，超過了 readIdleTimeoutSeconds 設定的閒置逾時門檻。"
            ]
            : IsZhCn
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
        public string[] ErrSuggestionsStallTimeout => IsZhTw
            ?
            [
                "檢查目前網路與代理節點延遲，嘗試切換節點或將 proxyMode 改為 \"direct\"。",
                "在設定檔 (.jsonc) 中適當增大 readIdleTimeoutSeconds（例如 90 或 120）。",
                "若伺服器限速嚴重，可適當降低 maxDegreeOfParallelism。"
            ]
            : IsZhCn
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
        public string ErrTitleNetworkConnection => T(
            "Network, DNS, or Proxy Tunnel Error",
            "网络连接、DNS 解析或代理隧道失败",
            "網路連線、DNS 解析或代理通道失敗");
        public string[] ErrReasonsNetworkConnection => IsZhTw
            ?
            [
                "DNS 無法解析目標網域，或目標主機連接埠拒絕連線。",
                "系統代理 / Clash TUN / 自訂代理未啟動、連接埠設定錯誤或通道交握失敗。",
                "本機防火牆或網路原則攔截了對外連線。"
            ]
            : IsZhCn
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
        public string[] ErrSuggestionsNetworkConnection => IsZhTw
            ?
            [
                "檢查本機網路連線是否正常，以及目標網址網域是否拼寫正確。",
                "檢查設定檔 (.jsonc) 中的 proxyMode 與 proxyUrl；若使用 Clash/TUN，可嘗試將 proxyMode 設為 \"direct\" 繞過。",
                "確認代理用戶端已正常執行且監聽連接埠與設定一致。"
            ]
            : IsZhCn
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
        public string ErrTitleDiskSpace => T(
            "Insufficient Disk Space",
            "目标磁盘可用空间不足",
            "目標磁碟可用空間不足");
        public string[] ErrReasonsDiskSpace => IsZhTw
            ?
            [
                "儲存目錄所在磁碟分割區的剩餘空間小於下載檔案所需大小。"
            ]
            : IsZhCn
            ?
            [
                "保存目录所在磁盘分区的剩余空间小于下载文件所需大小。"
            ]
            :
            [
                "The drive containing the save directory does not have enough free space for this file."
            ];
        public string[] ErrSuggestionsDiskSpace => IsZhTw
            ?
            [
                "清理目標磁碟的冗餘檔案以釋放足夠空間。",
                "或在設定檔 (.jsonc) 中將 saveDirectory 更改為剩餘空間較大的磁碟目錄。"
            ]
            : IsZhCn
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
        public string ErrTitlePermissionDenied => T(
            "File or Directory Permission Denied",
            "文件或目录写入权限不足",
            "檔案或目錄寫入權限不足");
        public string[] ErrReasonsPermissionDenied => IsZhTw
            ?
            [
                "目前使用者對目標儲存目錄缺少建立或寫入權限。",
                "目標檔案正被其他程式佔用、設為唯讀，或位於受保護的系統目錄中。"
            ]
            : IsZhCn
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
        public string[] ErrSuggestionsPermissionDenied => IsZhTw
            ?
            [
                "將設定檔 (.jsonc) 中的 saveDirectory 修改為目前使用者可寫入的目錄（如 Downloads）。",
                "檢查目錄權限、關閉佔用該檔案的程式，或以系統管理員身分執行。"
            ]
            : IsZhCn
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
        public string ErrTitleHtmlHijack => T(
            "HTML Response Detected (Possible Login Page or Captive Portal)",
            "响应内容被劫持为 HTML 页面（可能遇到登录页或 Captive Portal）",
            "回應內容被劫持為 HTML 頁面（可能遇到登入頁或 Captive Portal）");
        public string[] ErrReasonsHtmlHijack => IsZhTw
            ?
            [
                "伺服器傳回了 HTML 網頁而非二進位檔案串流（例如需要網頁登入、防盜鏈攔截頁或網盤中轉頁）。",
                "目前網路環境（如校園網/公共 Wi-Fi）觸發了 Captive Portal 驗證劫持。"
            ]
            : IsZhCn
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
        public string[] ErrSuggestionsHtmlHijack => IsZhTw
            ?
            [
                "在瀏覽器中開啟該連結，確認是否需要先完成網頁驗證或取得真實直鏈。",
                "若處於公共 Wi-Fi / 校園網環境，請先完成網路登入驗證後再試。"
            ]
            : IsZhCn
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
        public string ErrTitleRedirectError => T(
            "HTTP Redirect Error (Too Many Redirects or Protocol Downgrade)",
            "HTTP 重定向异常（跳转过多或协议降级）",
            "HTTP 重新導向異常（跳轉過多或協定降級）");
        public string[] ErrReasonsRedirectError => IsZhTw
            ?
            [
                "目標連結發生了重新導向迴圈或跳轉次數超過安全上限。",
                "重新導向過程中發生了不安全的 HTTPS → HTTP 協定降級。"
            ]
            : IsZhCn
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
        public string[] ErrSuggestionsRedirectError => IsZhTw
            ?
            [
                "在瀏覽器中開啟該連結，複製最終跳轉後的直鏈位址進行下載。",
                "檢查代理規則是否錯誤地重寫了目標網域導致迴圈跳轉。"
            ]
            : IsZhCn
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
        public string ErrTitleCheckpointTampered => T(
            "Checkpoint File Corrupted or Tampered",
            "断点续传校验文件损坏或已被篡改",
            "斷點續傳校驗檔損毀或已被竄改");
        public string[] ErrReasonsCheckpointTampered => IsZhTw
            ?
            [
                "本機 .superdownload.downloading.json 檔案未通過 HMAC 完整性校驗。",
                "檔案可能在異常斷電時寫入不完整，或被外部手動修改。"
            ]
            : IsZhCn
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
        public string[] ErrSuggestionsCheckpointTampered => IsZhTw
            ?
            [
                "刪除損毀的 .superdownload.downloading 及 .json 檔案後重新下載。"
            ]
            : IsZhCn
            ?
            [
                "删除损坏的 .superdownload.downloading 及 .json 文件后重新下载。"
            ]
            :
            [
                "Delete the corrupted .superdownload.downloading and .json files, then start a new download."
            ];

        // Server 5xx
        public string ErrTitleServerTransient => T(
            "Remote Server Temporary Error (HTTP 5xx)",
            "远端服务器临时错误 (HTTP 5xx)",
            "遠端伺服器暫時錯誤 (HTTP 5xx)");
        public string[] ErrReasonsServerTransient => IsZhTw
            ?
            [
                "目標伺服器或上游閘道目前發生內部錯誤或暫時無法使用。"
            ]
            : IsZhCn
            ?
            [
                "目标服务器或上游网关当前发生内部错误或临时不可用。"
            ]
            :
            [
                "The remote server or upstream gateway returned a temporary server-side error."
            ];
        public string[] ErrSuggestionsServerTransient => IsZhTw
            ?
            [
                "稍後按 R 重試，或更換其他可用的下載鏡像位址。"
            ]
            : IsZhCn
            ?
            [
                "稍后按 R 重试，或更换其他可用的下载镜像地址。"
            ]
            :
            [
                "Retry shortly by pressing R, or try an alternative download mirror."
            ];

        // Generic fallback
        public string ErrTitleGeneric => T(
            "Download Request Failed",
            "下载请求失败",
            "下載請求失敗");
        public string[] ErrReasonsGeneric => IsZhTw
            ?
            [
                "請求過程中遇到未預期的網路、協定或本機系統錯誤。"
            ]
            : IsZhCn
            ?
            [
                "请求过程中遇到未预期的网络、协议或本地系统错误。"
            ]
            :
            [
                "An unexpected network, protocol, or local system error occurred."
            ];
        public string[] ErrSuggestionsGeneric => IsZhTw
            ?
            [
                "檢視下方詳細錯誤訊息，排查網路、代理設定或磁碟狀態後重試。"
            ]
            : IsZhCn
            ?
            [
                "查看下方详细错误信息，排查网络、代理设置或磁盘状态后重试。"
            ]
            :
            [
                "Inspect the error details below, verify network/proxy/disk status, and retry."
            ];

        /// <summary>
        /// Returns a localized description for common <see cref="SocketError"/> codes so OS-language
        /// socket errors do not leak into a different UI language.
        /// 返回常见 <see cref="SocketError"/> 的三语本地化描述，避免系统语言错误文本串入其他界面语言。
        /// </summary>
        public string DescribeSocketError(SocketError error) => error switch
        {
            SocketError.ConnectionRefused => T(
                "No connection could be made because the target machine actively refused it.",
                "由于目标计算机积极拒绝，无法连接。",
                "無法連線，因為目標電腦拒絕連線。"),
            SocketError.HostNotFound => T(
                "No such host is known.",
                "不知道这样的主机。",
                "無法解析主機名稱（找不到指定主機）。"),
            SocketError.NoData => T(
                "The requested host name was found, but no valid data record was returned.",
                "DNS 未返回该主机的有效记录。",
                "DNS 未傳回該主機的有效記錄。"),
            SocketError.TryAgain => T(
                "Temporary failure in name resolution.",
                "域名解析暂时失败。",
                "網域名稱解析暫時失敗。"),
            SocketError.TimedOut => T(
                "A connection attempt failed because the connected party did not properly respond after a period of time.",
                "连接尝试超时，目标主机未在规定时间内响应。",
                "連線嘗試逾時，目標主機未在規定時間內回應。"),
            SocketError.ConnectionReset => T(
                "An existing connection was forcibly closed by the remote host.",
                "远程主机强迫关闭了一个现有的连接。",
                "遠端主機強制關閉了一個現有的連線。"),
            SocketError.ConnectionAborted => T(
                "An established connection was aborted by the software in your host machine.",
                "本机软件中止了一个已建立的连接。",
                "本機軟體中止了一個已建立的連線。"),
            SocketError.NetworkUnreachable => T(
                "A socket operation was attempted to an unreachable network.",
                "目标网络不可达。",
                "目標網路無法連線。"),
            SocketError.HostUnreachable => T(
                "A socket operation was attempted to an unreachable host.",
                "目标主机不可达。",
                "目標主機無法連線。"),
            SocketError.NetworkDown => T(
                "A socket operation encountered a dead network.",
                "当前网络已断开。",
                "目前網路已中斷。"),
            SocketError.AccessDenied => T(
                "An attempt was made to access a socket in a way forbidden by its access permissions.",
                "以访问权限不允许的方式尝试访问套接字。",
                "以存取權限不允許的方式嘗試存取通訊端。"),
            SocketError.AddressAlreadyInUse => T(
                "Only one usage of each socket address (protocol/network address/port) is normally permitted.",
                "通常每个套接字地址只允许使用一次。",
                "通常每個通訊端位址只允許使用一次。"),
            SocketError.OperationAborted => T(
                "The I/O operation has been aborted.",
                "I/O 操作已中止。",
                "I/O 操作已中止。"),
            SocketError.Shutdown => T(
                "The socket has been shut down.",
                "套接字已关闭。",
                "通訊端已關閉。"),
            _ => error.ToString()
        };

        /// <summary>
        /// Formats an exception message in the active UI language when the exception comes from
        /// OS-localized sockets or known SuperDownload.Core messages, optionally appending the innermost
        /// <see cref="Exception.InnerException"/> message when present and distinct.
        /// 将系统语言套接字异常或核心库已知诊断异常格式化为当前界面语言，并默认拼出最内层 InnerException.Message。
        /// </summary>
        public string FormatExceptionMessage(Exception ex, bool includeInnermost = true)
        {
            ArgumentNullException.ThrowIfNull(ex);

            string outerMessage = FormatSingleExceptionMessage(ex);
            if (!includeInnermost)
            {
                return outerMessage;
            }

            Exception? innermost = GetInnermostException(ex);
            if (innermost == null)
            {
                return outerMessage;
            }

            string innerMessage = FormatSingleExceptionMessage(innermost);
            if (string.IsNullOrWhiteSpace(innerMessage) ||
                outerMessage.Contains(innerMessage, StringComparison.OrdinalIgnoreCase))
            {
                return outerMessage;
            }

            return $"{outerMessage} -> [{innermost.GetType().Name}] {innerMessage}";
        }

        /// <summary>
        /// Returns <c>ex.Message</c> with the innermost <see cref="Exception.InnerException"/> message appended when present and distinct.
        /// 返回异常消息，若存在最内层 <see cref="Exception.InnerException"/> 且消息不重复则自动拼接在后。
        /// </summary>
        public static string FormatRawExceptionWithInnermost(Exception ex)
        {
            ArgumentNullException.ThrowIfNull(ex);

            string outerMessage = ex.Message;
            Exception? innermost = GetInnermostException(ex);
            if (innermost == null)
            {
                return outerMessage;
            }

            string innerMessage = innermost.Message;
            if (string.IsNullOrWhiteSpace(innerMessage) ||
                outerMessage.Contains(innerMessage, StringComparison.OrdinalIgnoreCase))
            {
                return outerMessage;
            }

            return $"{outerMessage} -> [{innermost.GetType().Name}] {innerMessage}";
        }

        private static Exception? GetInnermostException(Exception ex)
        {
            Exception current = ex;
            var seen = new HashSet<Exception>(ReferenceEqualityComparer.Instance) { current };

            while (true)
            {
                Exception? next = current is AggregateException agg && agg.InnerExceptions.Count > 0
                    ? agg.InnerExceptions[0]
                    : current.InnerException;

                if (next == null || !seen.Add(next))
                {
                    break;
                }

                current = next;
            }

            return ReferenceEquals(current, ex) ? null : current;
        }

        private string FormatSingleExceptionMessage(Exception ex)
        {
            if (ex is SocketException sockEx)
            {
                return DescribeSocketError(sockEx.SocketErrorCode);
            }

            if (ex is HttpRequestException hre && hre.InnerException is SocketException innerSock)
            {
                string localized = DescribeSocketError(innerSock.SocketErrorCode);
                string endpointSuffix = ExtractTrailingEndpoint(hre.Message);
                return $"{localized}{endpointSuffix}";
            }

            if (ex is IOException ioEx && ioEx.HResult is unchecked((int)0x80070070) or unchecked((int)0x80070027))
            {
                return T(
                    "There is not enough space on the disk.",
                    "磁盘空间不足。",
                    "磁碟空間不足。");
            }

            return LocalizeKnownCoreMessage(ex.Message);
        }

        /// <summary>
        /// Formats a <see cref="DiagnosticEvent"/> message in the active UI language (en-us / zh-cn / zh-tw).
        /// 将核心引擎产生的 <see cref="DiagnosticEvent"/> 消息本地化为当前界面语言（en-us / zh-cn / zh-tw）。
        /// </summary>
        public string FormatDiagnosticMessage(DiagnosticEvent evt)
        {
            ArgumentNullException.ThrowIfNull(evt);
            return LocalizeKnownCoreMessage(evt.Message, evt.Exception);
        }

        /// <summary>
        /// Translates known canonical English messages from SuperDownload.Core into en-us / zh-cn / zh-tw.
        /// 将 SuperDownload.Core 的标准英文日志/错误文本翻译为当前界面语言。
        /// </summary>
        public string LocalizeKnownCoreMessage(string message, Exception? exception = null)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                return message;
            }

            // 1. Chunk #{idx} retry {attempt}/{max} in {delay}s: {reason}
            Match chunkRetryMatch = ChunkRetryRegex().Match(message);
            if (chunkRetryMatch.Success)
            {
                string chunk = chunkRetryMatch.Groups["chunk"].Value;
                string attempt = chunkRetryMatch.Groups["attempt"].Value;
                string max = chunkRetryMatch.Groups["max"].Value;
                string delay = chunkRetryMatch.Groups["delay"].Value;
                string reason = exception != null
                    ? FormatExceptionMessage(exception)
                    : LocalizeKnownCoreMessage(chunkRetryMatch.Groups["reason"].Value);
                return T(
                    $"Chunk #{chunk} retry {attempt}/{max} in {delay}s: {reason}",
                    $"分块 #{chunk} 第 {attempt}/{max} 次重试（{delay}s 后）: {reason}",
                    $"分塊 #{chunk} 第 {attempt}/{max} 次重試（{delay}s 後）: {reason}");
            }

            // 1b. Chunk #{idx} low-speed reconnect {attempt}/{max} in {delay}s: {reason}
            Match lowSpeedMatch = ChunkLowSpeedReconnectRegex().Match(message);
            if (lowSpeedMatch.Success)
            {
                string chunk = lowSpeedMatch.Groups["chunk"].Value;
                string attempt = lowSpeedMatch.Groups["attempt"].Value;
                string max = lowSpeedMatch.Groups["max"].Value;
                string delay = lowSpeedMatch.Groups["delay"].Value;
                string reason = exception != null
                    ? FormatExceptionMessage(exception)
                    : LocalizeKnownCoreMessage(lowSpeedMatch.Groups["reason"].Value);
                return T(
                    $"Chunk #{chunk} low-speed reconnect {attempt}/{max} in {delay}s: {reason}",
                    $"分块 #{chunk} 第 {attempt}/{max} 次低速重连（{delay}s 后）: {reason}",
                    $"分塊 #{chunk} 第 {attempt}/{max} 次低速重連（{delay}s 後）: {reason}");
            }

            // 2. Single-stream retry {attempt}/{max} in {delay}s: {reason}
            Match singleRetryMatch = SingleStreamRetryRegex().Match(message);
            if (singleRetryMatch.Success)
            {
                string attempt = singleRetryMatch.Groups["attempt"].Value;
                string max = singleRetryMatch.Groups["max"].Value;
                string delay = singleRetryMatch.Groups["delay"].Value;
                string reason = exception != null
                    ? FormatExceptionMessage(exception)
                    : LocalizeKnownCoreMessage(singleRetryMatch.Groups["reason"].Value);
                return T(
                    $"Single-stream retry {attempt}/{max} in {delay}s: {reason}",
                    $"单流下载第 {attempt}/{max} 次重试（{delay}s 后）: {reason}",
                    $"單流下載第 {attempt}/{max} 次重試（{delay}s 後）: {reason}");
            }

            // 3. Chunk #{idx} failed: {reason}
            Match chunkFailMatch = ChunkFailedRegex().Match(message);
            if (chunkFailMatch.Success)
            {
                string chunk = chunkFailMatch.Groups["chunk"].Value;
                string reason = exception != null
                    ? FormatExceptionMessage(exception)
                    : LocalizeKnownCoreMessage(chunkFailMatch.Groups["reason"].Value);
                return T(
                    $"Chunk #{chunk} failed: {reason}",
                    $"分块 #{chunk} 失败: {reason}",
                    $"分塊 #{chunk} 失敗: {reason}");
            }

            // 4. Network stream read idle timeout ({sec}s without data; zombie connection aborted).
            Match idleMatch = ReadIdleTimeoutRegex().Match(message);
            if (idleMatch.Success)
            {
                string sec = idleMatch.Groups["sec"].Value;
                return T(
                    $"Network stream read idle timeout ({sec}s without data; zombie connection aborted).",
                    $"网络流读取空闲超时（{sec}s 无数据；已中止僵死连接）。",
                    $"網路串流讀取閒置逾時（{sec}s 無資料；已中止僵死連線）。");
            }

            // 5. Download stalled at 0 Byte/s for over {sec}s (ReadIdleTimeout exceeded).
            Match stallMatch = StallTimeoutRegex().Match(message);
            if (stallMatch.Success)
            {
                string sec = stallMatch.Groups["sec"].Value;
                return T(
                    $"Download stalled at 0 Byte/s for over {sec}s (ReadIdleTimeout exceeded).",
                    $"下载速度持续 0 Byte/s 超过 {sec}s（已触发空闲超时 ReadIdleTimeout）。",
                    $"下載速度持續 0 Byte/s 超過 {sec}s（已觸發閒置逾時 ReadIdleTimeout）。");
            }

            // 6. Hedged request won: Worker #{w} beat Worker #{o} on Chunk #{c} ({bytes} bytes in {ms} ms).
            Match hedgedMatch = HedgedWonRegex().Match(message);
            if (hedgedMatch.Success)
            {
                string winner = hedgedMatch.Groups["winner"].Value;
                string orig = hedgedMatch.Groups["orig"].Value;
                string chunk = hedgedMatch.Groups["chunk"].Value;
                string bytes = hedgedMatch.Groups["bytes"].Value;
                string ms = hedgedMatch.Groups["ms"].Value;
                return T(
                    $"Hedged request won: Worker #{winner} beat Worker #{orig} on Chunk #{chunk} ({bytes} bytes in {ms} ms).",
                    $"对冲竞速胜出：线程 #{winner} 接管并击败慢速线程 #{orig}（分块 #{chunk}，{bytes} 字节，耗时 {ms} ms）。",
                    $"對沖競速勝出：執行緒 #{winner} 接管並擊敗慢速執行緒 #{orig}（分塊 #{chunk}，{bytes} 位元組，耗時 {ms} ms）。");
            }

            // 7. Chunk #{c} evicted slow connection ({speed} KB/s < 25% of median {median} KB/s); reconnecting on fresh socket/IP.
            Match evictMatch = StragglerEvictedRegex().Match(message);
            if (evictMatch.Success)
            {
                string chunk = evictMatch.Groups["chunk"].Value;
                string speed = evictMatch.Groups["speed"].Value;
                string median = evictMatch.Groups["median"].Value;
                return T(
                    $"Chunk #{chunk} evicted slow connection ({speed} KB/s < 25% of median {median} KB/s); reconnecting on fresh socket/IP.",
                    $"分块 #{chunk} 驱逐慢速连接（{speed} KB/s < 中位数 {median} KB/s 的 25%）；正在重建连接/切换 IP。",
                    $"分塊 #{chunk} 驅逐慢速連線（{speed} KB/s < 中位數 {median} KB/s 的 25%）；正在重建連線/切換 IP。");
            }

            // 8. Redirect chain downgraded from HTTPS to HTTP while probing {url}.
            Match downgradeMatch = HttpsDowngradeRegex().Match(message);
            if (downgradeMatch.Success)
            {
                string url = downgradeMatch.Groups["url"].Value;
                return T(
                    $"Redirect chain downgraded from HTTPS to HTTP while probing {url}.",
                    $"探测 {url} 时重定向链从 HTTPS 降级为 HTTP。",
                    $"探測 {url} 時重新導向鏈從 HTTPS 降級為 HTTP。");
            }

            // 9. HTTP HEAD probe timed out after {sec}s.
            Match headTimeoutMatch = HeadProbeTimeoutRegex().Match(message);
            if (headTimeoutMatch.Success)
            {
                string sec = headTimeoutMatch.Groups["sec"].Value;
                return T(
                    $"HTTP HEAD probe timed out after {sec}s.",
                    $"HTTP HEAD 探测在 {sec}s 后超时。",
                    $"HTTP HEAD 探測在 {sec}s 後逾時。");
            }

            // 10. HTML Content-Type returned by server
            Match htmlMimeMatch = HtmlContentTypeRegex().Match(message);
            if (htmlMimeMatch.Success)
            {
                string mime = htmlMimeMatch.Groups["mime"].Value;
                return T(
                    $"Server returned HTML Content-Type ({mime}); downloaded file may be an anti-crawl verification, login, or error page.",
                    $"服务端返回了 HTML Content-Type（{mime}）；下载内容可能是反爬验证页、登录页或错误页，而非目标文件。",
                    $"伺服器傳回了 HTML Content-Type（{mime}）；下載內容可能是反爬驗證頁、登入頁或錯誤頁，而非目標檔案。");
            }

            // 11. HTML payload detected after download
            Match htmlPayloadMatch = HtmlPayloadRegex().Match(message);
            if (htmlPayloadMatch.Success)
            {
                string mime = htmlPayloadMatch.Groups["mime"].Value;
                return T(
                    $"Downloaded file content appears to be an HTML webpage (Content-Type: {mime}); possible anti-crawl verification, login, or error page.",
                    $"检测到已下载文件内容为 HTML 网页（Content-Type: {mime}）；可能是反爬验证页、登录页或错误页，而非目标文件。",
                    $"偵測到已下載檔案內容為 HTML 網頁（Content-Type: {mime}）；可能是反爬驗證頁、登入頁或錯誤頁，而非目標檔案。");
            }

            return message;
        }

        private static string ExtractTrailingEndpoint(string message)
        {
            // HttpRequestException often appends " (host:port)" at the end.
            int openIdx = message.LastIndexOf(" (", StringComparison.Ordinal);
            if (openIdx >= 0 && message.EndsWith(')'))
            {
                return message[openIdx..];
            }

            return string.Empty;
        }

        [GeneratedRegex(@"^Chunk #(?<chunk>\d+) retry (?<attempt>\d+)/(?<max>\d+) in (?<delay>[\d.]+)s: (?<reason>.+)$", RegexOptions.CultureInvariant)]
        private static partial Regex ChunkRetryRegex();

        [GeneratedRegex(@"^Single-stream retry (?<attempt>\d+)/(?<max>\d+) in (?<delay>[\d.]+)s: (?<reason>.+)$", RegexOptions.CultureInvariant)]
        private static partial Regex SingleStreamRetryRegex();

        [GeneratedRegex(@"^Chunk #(?<chunk>\d+) failed: (?<reason>.+)$", RegexOptions.CultureInvariant)]
        private static partial Regex ChunkFailedRegex();

        [GeneratedRegex(@"^Network stream read idle timeout \((?<sec>[\d.]+)s without data; zombie connection aborted\)\.$", RegexOptions.CultureInvariant)]
        private static partial Regex ReadIdleTimeoutRegex();

        [GeneratedRegex(@"^Chunk #(?<chunk>\d+) low-speed reconnect (?<attempt>\d+)/(?<max>\d+) in (?<delay>[\d.]+)s: (?<reason>.+)$", RegexOptions.CultureInvariant)]
        private static partial Regex ChunkLowSpeedReconnectRegex();

        [GeneratedRegex(@"^Download stalled at 0 (?:B|Byte)/s for over (?<sec>[\d.]+)s \(ReadIdleTimeout exceeded\)\.$", RegexOptions.CultureInvariant)]
        private static partial Regex StallTimeoutRegex();

        [GeneratedRegex(@"^Hedged request won: Worker #(?<winner>\d+) beat Worker #(?<orig>\d+) on Chunk #(?<chunk>\d+) \((?<bytes>\d+) bytes in (?<ms>[\d.]+) ms\)\.$", RegexOptions.CultureInvariant)]
        private static partial Regex HedgedWonRegex();

        [GeneratedRegex(@"^Chunk #(?<chunk>\d+) evicted slow connection \((?<speed>[\d.]+) KB/s < 25% of median (?<median>[\d.]+) KB/s\); reconnecting on fresh socket/IP\.$", RegexOptions.CultureInvariant)]
        private static partial Regex StragglerEvictedRegex();

        [GeneratedRegex(@"^Redirect chain downgraded from HTTPS to HTTP while probing (?<url>.+)\.$", RegexOptions.CultureInvariant)]
        private static partial Regex HttpsDowngradeRegex();

        [GeneratedRegex(@"^HTTP HEAD probe timed out after (?<sec>[\d.]+)s\.$", RegexOptions.CultureInvariant)]
        private static partial Regex HeadProbeTimeoutRegex();

        [GeneratedRegex(@"^Server returned HTML Content-Type \((?<mime>[^)]+)\); downloaded file may be an anti-crawl verification, login, or error page\.$", RegexOptions.CultureInvariant)]
        private static partial Regex HtmlContentTypeRegex();

        [GeneratedRegex(@"^Downloaded file content appears to be an HTML webpage \(Content-Type: (?<mime>[^)]+)\); possible anti-crawl verification, login, or error page\.$", RegexOptions.CultureInvariant)]
        private static partial Regex HtmlPayloadRegex();
    }
}
