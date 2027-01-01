using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SuperDownload.ConsoleApp.Configuration;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.ConsoleApp.Persistence;
using SuperDownload.ConsoleApp.UI;
using SuperDownload.ConsoleApp.Updates;
using SuperDownload.Core.Models;
using SuperDownload.Core.Persistence;

namespace SuperDownload.ConsoleApp.Cli
{
    /// <summary>
    /// Normalized download request produced by CLI parsing and option merging.
    /// 经 CLI 解析与选项合并后生成的规范化下载请求。
    /// </summary>
    internal sealed record CliDownloadRequest(
        string TargetUrl,
        ConsoleAppSettings EffectiveSettings,
        IReadOnlyList<string> Mirrors,
        ExpectedHashInfo? ExpectedHash,
        string? OutputFileName,
        bool? OverwriteExisting,
        bool Quiet);

    /// <summary>
    /// Optional injectable runtime dependencies for CLI handlers, enabling isolated unit testing.
    /// CLI 处理器的可选可注入运行时依赖，便于在单元测试中隔离外部副作用。
    /// </summary>
    internal sealed class CliRuntimeDependencies
    {
        public Func<CliDownloadRequest, Task<int>>? DownloadExecutor { get; init; }
        public Func<IReadOnlyList<IncompleteDownloadInfo>, ConsoleAppSettings, ConsoleStrings, Task<int>>? ResumeExecutor { get; init; }
        public Func<string, ConsoleStrings, (bool Success, int ExitCode, string? Error)>? ConfigEditorLauncher { get; init; }
        public Func<ConsoleAppSettings, string, Task<UpdateCheckResult>>? UpdateChecker { get; init; }
        public Func<string, IReadOnlyList<IncompleteDownloadInfo>>? IncompleteTasksScanner { get; init; }
        public Func<IReadOnlyList<DownloadHistoryEntry>>? HistoryLoader { get; init; }
        public Action? HistoryClearer { get; init; }
        public Func<string, AboutInfoSnapshot>? AboutCollector { get; init; }
        public Func<string>? ConfigPathProvider { get; init; }
    }
}
