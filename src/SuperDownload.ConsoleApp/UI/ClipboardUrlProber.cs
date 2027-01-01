using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using SuperDownload.Core.Models;
using SuperDownload.Core.Requests;

namespace SuperDownload.ConsoleApp.UI
{
    /// <summary>
    /// Lightweight startup helper that checks whether clipboard text is a single HTTP/HTTPS URL
    /// and probes it with a single HTTP HEAD request to determine if it points to a downloadable resource.
    /// 启动期轻量级剪贴板 URL 探测助手：检查剪贴板是否为单个 HTTP/HTTPS 链接，并发送轻量 HEAD 请求探测是否可下载。
    /// </summary>
    public static class ClipboardUrlProber
    {
        private const int MaxCandidateLength = 4096;
        private static readonly TimeSpan DefaultProbeTimeout = TimeSpan.FromSeconds(3);

        /// <summary>
        /// Extracts a single clean HTTP/HTTPS URL from raw clipboard text.
        /// Rejects empty text, overly long text, multi-token/multi-line text, and non-HTTP(S) schemes.
        /// 从原始剪贴板文本中提取单个干净的 HTTP/HTTPS 链接；若为空、过长、包含空白分隔或非 HTTP(S) 协议则返回 false。
        /// </summary>
        public static bool TryExtractSingleHttpUrl(string? clipboardText, out string url)
        {
            url = string.Empty;
            if (string.IsNullOrWhiteSpace(clipboardText))
            {
                return false;
            }

            string trimmed = clipboardText.Trim();
            if (trimmed.Length == 0 || trimmed.Length > MaxCandidateLength)
            {
                return false;
            }

            for (int i = 0; i < trimmed.Length; i++)
            {
                if (char.IsWhiteSpace(trimmed[i]))
                {
                    return false;
                }
            }

            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri))
            {
                return false;
            }

            if ((uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
                string.IsNullOrWhiteSpace(uri.Host))
            {
                return false;
            }

            url = trimmed;
            return true;
        }

        /// <summary>
        /// Sends a lightweight HTTP HEAD request using proxy/TLS/User-Agent settings from <paramref name="option"/>
        /// and returns true if the target responds with a downloadable resource.
        /// 使用 <paramref name="option"/> 中的代理/TLS/User-Agent 配置发送轻量 HTTP HEAD 请求，判断目标是否可下载。
        /// </summary>
        public static async Task<bool> IsDownloadableAsync(
            string url,
            DownloadOption option,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return false;
            }

            TimeSpan effectiveTimeout = timeout is TimeSpan t && t > TimeSpan.Zero
                ? t
                : DefaultProbeTimeout;

            using var handler = CreateLightweightHandler(option, effectiveTimeout);
            using var client = new HttpClient(handler)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };

            if (!string.IsNullOrWhiteSpace(option.UserAgent))
            {
                if (!client.DefaultRequestHeaders.UserAgent.TryParseAdd(option.UserAgent))
                {
                    client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", option.UserAgent);
                }
            }

            return await IsDownloadableAsync(client, url, effectiveTimeout, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Sends a lightweight HTTP HEAD request through <paramref name="httpClient"/> and evaluates downloadability.
        /// 通过指定的 <paramref name="httpClient"/> 发送轻量 HTTP HEAD 请求并判断是否可下载。
        /// </summary>
        public static async Task<bool> IsDownloadableAsync(
            HttpClient httpClient,
            string url,
            TimeSpan? timeout = null,
            CancellationToken cancellationToken = default)
        {
            if (httpClient == null || string.IsNullOrWhiteSpace(url))
            {
                return false;
            }

            TimeSpan effectiveTimeout = timeout is TimeSpan t && t > TimeSpan.Zero
                ? t
                : DefaultProbeTimeout;

            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(effectiveTimeout);

                using var request = new HttpRequestMessage(HttpMethod.Head, url);
                request.Headers.AcceptEncoding.ParseAdd("identity");

                using HttpResponseMessage response = await httpClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    cts.Token).ConfigureAwait(false);

                if (HttpHeadRequest.ShouldFallbackToRangeGet(response.StatusCode))
                {
                    using var getRequest = new HttpRequestMessage(HttpMethod.Get, url);
                    getRequest.Headers.AcceptEncoding.ParseAdd("identity");
                    getRequest.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 0);

                    using HttpResponseMessage getResponse = await httpClient.SendAsync(
                        getRequest,
                        HttpCompletionOption.ResponseHeadersRead,
                        cts.Token).ConfigureAwait(false);

                    return HttpHeadRequest.IsDownloadableResponse(getResponse);
                }

                return HttpHeadRequest.IsDownloadableResponse(response);
            }
            catch
            {
                return false;
            }
        }

        private static SocketsHttpHandler CreateLightweightHandler(DownloadOption option, TimeSpan connectTimeout)
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = Math.Clamp(option.MaxAutomaticRedirections, 1, 10),
                ConnectTimeout = connectTimeout,
                AutomaticDecompression = DecompressionMethods.None
            };

            if (option.ProxyMode == ProxyMode.Direct)
            {
                handler.UseProxy = false;
                handler.Proxy = null;
            }
            else if (option.ProxyMode == ProxyMode.Custom || option.Proxy != null)
            {
                if (option.Proxy != null)
                {
                    handler.UseProxy = true;
                    handler.Proxy = option.Proxy;
                }
                else
                {
                    handler.UseProxy = false;
                    handler.Proxy = null;
                }
            }
            else
            {
                handler.UseProxy = true;
                handler.Proxy = HttpClient.DefaultProxy;
            }

            if (option.AllowInsecureTls)
            {
                handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
            }

            return handler;
        }
    }
}
