using System;
using System.Net;
using SuperDownload.Core.Models;

namespace SuperDownload.ConsoleApp.Configuration
{
    /// <summary>
    /// Root configuration model for SuperDownload.ConsoleApp (stored in ./config/settings.superdownload.jsonc).
    /// SuperDownload.ConsoleApp 的根配置模型（存储于 ./config/settings.superdownload.jsonc）。
    /// </summary>
    public sealed class ConsoleAppSettings
    {
        public string Language { get; set; } = "en-us";

        public string SaveDirectory { get; set; } = SaveDirectoryResolver.DefaultKeyword;

        /// <summary>
        /// Controls whether to display the Worker Summary after download completion ("ask", "always", or "never").
        /// 控制任务完成后是否显示工人工作总结（"ask" 询问、"always" 总是、"never" 从不）。
        /// </summary>
        public string WorkerSummaryMode { get; set; } = "ask";

        /// <summary>
        /// Controls whether to save per-download logs to ./Logs ("always" or "never").
        /// 控制是否将每个下载任务的日志保存至 ./Logs 目录（"always" 总是、"never" 从不）。
        /// </summary>
        public string SaveDownloadLog { get; set; } = "always";

        public DownloadSettings Download { get; set; } = new();

        /// <summary>
        /// Converts ConsoleApp settings into a Core <see cref="DownloadOption"/> instance.
        /// 将控制台应用设置转换为 Core 层的 <see cref="DownloadOption"/> 实例。
        /// </summary>
        public DownloadOption ToDownloadOption()
        {
            var d = Download ?? new DownloadSettings();
            var defaults = new DownloadOption();
            var (proxyMode, proxy, _) = ResolveProxy(d);

            return new DownloadOption
            {
                MaxDegreeOfParallelism = d.MaxDegreeOfParallelism > 0
                    ? d.MaxDegreeOfParallelism
                    : defaults.MaxDegreeOfParallelism,
                HeaderTimeout = d.HeaderTimeoutSeconds > 0
                    ? TimeSpan.FromSeconds(d.HeaderTimeoutSeconds)
                    : defaults.HeaderTimeout,
                ReadIdleTimeout = d.ReadIdleTimeoutSeconds > 0
                    ? TimeSpan.FromSeconds(d.ReadIdleTimeoutSeconds)
                    : defaults.ReadIdleTimeout,
                MaxConsecutiveRetries = d.MaxConsecutiveRetries >= 0
                    ? d.MaxConsecutiveRetries
                    : defaults.MaxConsecutiveRetries,
                MaxRetryDelay = d.MaxRetryDelaySeconds > 0
                    ? TimeSpan.FromSeconds(d.MaxRetryDelaySeconds)
                    : defaults.MaxRetryDelay,
                BufferSize = d.BufferSize >= 4096
                    ? d.BufferSize
                    : defaults.BufferSize,
                EnablePreAllocation = d.EnablePreAllocation,
                FlushToDiskWhenCompleted = d.FlushToDiskWhenCompleted,
                UserAgent = !string.IsNullOrWhiteSpace(d.UserAgent)
                    ? d.UserAgent
                    : defaults.UserAgent,
                ProxyMode = proxyMode,
                Proxy = proxy,
                EnableWorkStealing = d.EnableWorkStealing,
                MinStealChunkSize = d.MinStealChunkSize > 0
                    ? d.MinStealChunkSize
                    : defaults.MinStealChunkSize
            };
        }

        /// <summary>
        /// Returns a human-readable summary of the active proxy routing mode for UI/logging.
        /// 返回当前生效代理路由模式的可读描述，用于界面与日志展示。
        /// </summary>
        public string DescribeProxyMode(bool isZhCn)
        {
            var (mode, _, displayUrl) = ResolveProxy(Download ?? new DownloadSettings());
            return mode switch
            {
                ProxyMode.Direct => isZhCn ? "Direct（强制直连，绕过 Clash / TUN）" : "Direct (Bypass System Proxy & Clash TUN)",
                ProxyMode.Custom => !string.IsNullOrWhiteSpace(displayUrl)
                    ? (isZhCn ? $"Custom（{displayUrl}）" : $"Custom ({displayUrl})")
                    : (isZhCn ? "Custom（未配置有效代理地址，回退直连）" : "Custom (Invalid/Empty URL, no proxy)"),
                _ => isZhCn ? "System（跟随系统代理）" : "System (OS Default Proxy)"
            };
        }

        private static (ProxyMode Mode, IWebProxy? Proxy, string? DisplayUrl) ResolveProxy(DownloadSettings d)
        {
            string rawMode = d.ProxyMode?.Trim().ToLowerInvariant() ?? string.Empty;
            string rawUrl = d.ProxyUrl?.Trim() ?? string.Empty;

            if (rawMode == "direct" || rawUrl.Equals("direct", StringComparison.OrdinalIgnoreCase))
            {
                return (ProxyMode.Direct, null, null);
            }

            bool wantsCustom = rawMode == "custom" ||
                               (!string.IsNullOrEmpty(rawUrl) && !rawUrl.Equals("system", StringComparison.OrdinalIgnoreCase));

            if (wantsCustom)
            {
                if (TryBuildWebProxy(rawUrl, out IWebProxy? webProxy, out string? safeDisplay))
                {
                    return (ProxyMode.Custom, webProxy, safeDisplay);
                }

                return (ProxyMode.Custom, null, null);
            }

            return (ProxyMode.System, null, null);
        }

        private static bool TryBuildWebProxy(string rawUrl, out IWebProxy? proxy, out string? safeDisplay)
        {
            proxy = null;
            safeDisplay = null;

            if (string.IsNullOrWhiteSpace(rawUrl))
            {
                return false;
            }

            string candidate = rawUrl.Contains("://", StringComparison.Ordinal)
                ? rawUrl
                : $"http://{rawUrl}";

            if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri))
            {
                return false;
            }

            var webProxy = new WebProxy(uri);
            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                string[] parts = uri.UserInfo.Split(':', 2);
                string user = Uri.UnescapeDataString(parts[0]);
                string pass = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : string.Empty;
                webProxy.Credentials = new NetworkCredential(user, pass);
            }

            // Redact credentials from log display.
            // 日志展示时隐藏代理密码。
            var displayBuilder = new UriBuilder(uri) { UserName = string.Empty, Password = string.Empty };
            proxy = webProxy;
            safeDisplay = displayBuilder.Uri.ToString().TrimEnd('/');
            return true;
        }
    }

    /// <summary>
    /// User-facing download options mirroring <see cref="DownloadOption"/> for JSONC serialization.
    /// 面向用户的下载配置项，与 <see cref="DownloadOption"/> 对应并用于 JSONC 序列化。
    /// </summary>
    public sealed class DownloadSettings
    {
        public int MaxDegreeOfParallelism { get; set; } = 32;

        public int HeaderTimeoutSeconds { get; set; } = 30;

        public int ReadIdleTimeoutSeconds { get; set; } = 60;

        public int MaxConsecutiveRetries { get; set; } = 3;

        public int MaxRetryDelaySeconds { get; set; } = 30;

        public int BufferSize { get; set; } = 1024 * 64;

        public bool EnablePreAllocation { get; set; } = true;

        public bool FlushToDiskWhenCompleted { get; set; } = true;

        public string UserAgent { get; set; } = "SuperDownload-dev/1.0";

        public string ProxyMode { get; set; } = "system";

        public string? ProxyUrl { get; set; } = null;

        public bool EnableWorkStealing { get; set; } = true;

        public long MinStealChunkSize { get; set; } = 256 * 1024;
    }
}
