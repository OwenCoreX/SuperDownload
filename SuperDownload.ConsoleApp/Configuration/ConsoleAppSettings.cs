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

            IWebProxy? proxy = null;
            if (!string.IsNullOrWhiteSpace(d.ProxyUrl) && Uri.TryCreate(d.ProxyUrl.Trim(), UriKind.Absolute, out Uri? proxyUri))
            {
                proxy = new WebProxy(proxyUri);
            }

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
                BufferSize = d.BufferSize > 0
                    ? d.BufferSize
                    : defaults.BufferSize,
                EnablePreAllocation = d.EnablePreAllocation,
                FlushToDiskWhenCompleted = d.FlushToDiskWhenCompleted,
                UserAgent = !string.IsNullOrWhiteSpace(d.UserAgent)
                    ? d.UserAgent
                    : defaults.UserAgent,
                Proxy = proxy,
                EnableWorkStealing = d.EnableWorkStealing,
                MinStealChunkSize = d.MinStealChunkSize > 0
                    ? d.MinStealChunkSize
                    : defaults.MinStealChunkSize
            };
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

        public string? ProxyUrl { get; set; } = null;

        public bool EnableWorkStealing { get; set; } = true;

        public long MinStealChunkSize { get; set; } = 256 * 1024;
    }
}
