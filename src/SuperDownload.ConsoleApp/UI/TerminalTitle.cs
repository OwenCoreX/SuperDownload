using System;
using System.Globalization;
using System.Text;
using SuperDownload.Core.Helpers;

namespace SuperDownload.ConsoleApp.UI
{
    /// <summary>
    /// Cross-platform terminal tab / window title manager using OSC 0 sequences (with Windows conhost fallback),
    /// control-character sanitization, deduplication, and automatic title restoration on exit or disable.
    /// Opt out via environment variable SUPERDOWNLOAD_NO_TERMINAL_TITLE=1 or setting enableTerminalTitle=false.
    /// 跨平台终端标签页 / 窗口标题管理器：基于 OSC 0 转义序列（Windows 旧控制台自动降级到 Console.Title），
    /// 支持控制字符过滤、去重防抖以及退出或关闭设置时自动恢复原标题。
    /// </summary>
    public static class TerminalTitle
    {
        public const string AppTitle = "SuperDownload";
        private const int DefaultMaxTitleLength = 120;
        private const int DefaultMaxFileNameLength = 36;

        private static readonly object Sync = new();
        private static readonly bool VtEnabled = ComputeVtEnabled();
        private static readonly bool EnvironmentSupported = ComputeEnvironmentSupported();

        private static bool _settingEnabled = true;
        private static bool _hasModifiedTitle;
        private static bool _exitHookInstalled;
        private static string? _lastTitle;
        private static string? _originalConsoleTitle;

        public static bool IsEnabled
        {
            get
            {
                lock (Sync)
                {
                    return EnvironmentSupported && _settingEnabled;
                }
            }
        }

        /// <summary>
        /// Enables or disables dynamic terminal title updates at runtime (hot-reload friendly).
        /// Disabling restores the previous terminal title if it was modified.
        /// 运行时启用或禁用动态终端标题（支持设置热生效）；关闭时若已修改过标题会自动恢复。
        /// </summary>
        public static void SetEnabled(bool enabled)
        {
            lock (Sync)
            {
                if (_settingEnabled == enabled)
                {
                    return;
                }

                _settingEnabled = enabled;
                if (!enabled && _hasModifiedTitle)
                {
                    RestoreLocked();
                }
            }
        }

        /// <summary>
        /// Sets the terminal tab / window title if enabled and changed.
        /// Callers rendering inside an active TUI loop should invoke this from the render thread to avoid interleaving.
        /// 当已启用且标题发生变化时更新终端标签页 / 窗口标题。
        /// </summary>
        public static void Set(string? title)
        {
            string sanitized = Sanitize(title);
            if (string.IsNullOrEmpty(sanitized))
            {
                return;
            }

            lock (Sync)
            {
                if (!EnvironmentSupported || !_settingEnabled)
                {
                    return;
                }

                if (string.Equals(_lastTitle, sanitized, StringComparison.Ordinal))
                {
                    return;
                }

                EnsureHookAndSaveOriginalLocked();

                try
                {
                    if (VtEnabled)
                    {
                        Console.Out.Write($"\x1b]0;{sanitized}\x07");
                        Console.Out.Flush();
                    }
                    else if (OperatingSystem.IsWindows())
                    {
                        Console.Title = sanitized;
                    }
                    else
                    {
                        return;
                    }

                    _hasModifiedTitle = true;
                    _lastTitle = sanitized;
                }
                catch
                {
                    // Console may be unavailable or detached during shutdown; ignore.
                }
            }
        }

        /// <summary>
        /// Restores the terminal title that was active before SuperDownload modified it.
        /// 恢复 SuperDownload 修改前的终端标题。
        /// </summary>
        public static void Restore()
        {
            lock (Sync)
            {
                RestoreLocked();
            }
        }

        /// <summary>
        /// Formats a standard application view title (e.g. "SuperDownload" or "Settings - SuperDownload").
        /// 格式化标准应用页面标题。
        /// </summary>
        public static string FormatAppTitle(string? section = null)
        {
            string cleanSection = Sanitize(section, maxLength: 48);
            return string.IsNullOrEmpty(cleanSection)
                ? AppTitle
                : $"{cleanSection} - {AppTitle}";
        }

        /// <summary>
        /// Formats a live download progress title for the terminal tab.
        /// 格式化实时下载进度标签页标题。
        /// </summary>
        public static string FormatDownloadProgressTitle(
            double percent,
            long totalBytes,
            double bytesPerSecond,
            string? fileName,
            bool isPaused,
            string pausedLabel)
        {
            string shortName = TruncateFileName(fileName, DefaultMaxFileNameLength);
            bool hasKnownTotal = totalBytes > 0 && double.IsFinite(percent);
            int pct = hasKnownTotal ? (int)Math.Clamp(Math.Floor(percent), 0, 100) : -1;

            if (isPaused)
            {
                string cleanPaused = Sanitize(pausedLabel, maxLength: 20);
                if (string.IsNullOrEmpty(cleanPaused))
                {
                    cleanPaused = "Paused";
                }

                string prefix = pct >= 0 ? $"[{cleanPaused}] {pct}%" : $"[{cleanPaused}]";
                return string.IsNullOrEmpty(shortName)
                    ? $"{prefix} - {AppTitle}"
                    : $"{prefix} · {shortName} - {AppTitle}";
            }

            string? speedText = bytesPerSecond > 0 && double.IsFinite(bytesPerSecond)
                ? FileHelper.FormatSpeed(bytesPerSecond)
                : null;

            var sb = new StringBuilder(96);
            if (pct >= 0)
            {
                sb.Append(pct.ToString(CultureInfo.InvariantCulture)).Append('%');
            }

            if (!string.IsNullOrEmpty(speedText))
            {
                if (sb.Length > 0)
                {
                    sb.Append(" · ");
                }

                sb.Append(speedText);
            }

            if (!string.IsNullOrEmpty(shortName))
            {
                if (sb.Length > 0)
                {
                    sb.Append(" · ");
                }

                sb.Append(shortName);
            }

            return sb.Length > 0
                ? $"{sb} - {AppTitle}"
                : AppTitle;
        }

        /// <summary>
        /// Formats a download lifecycle state title (e.g. Preparing, Hashing 68%, Confirm, Done, Failed).
        /// 格式化下载各阶段状态标题（如 准备中、校验中 68%、确认、已完成、失败）。
        /// </summary>
        public static string FormatDownloadStateTitle(
            string stateLabel,
            string? fileName,
            double? percent = null)
        {
            string cleanState = Sanitize(stateLabel, maxLength: 24);
            string shortName = TruncateFileName(fileName, DefaultMaxFileNameLength);

            var sb = new StringBuilder(96);
            if (!string.IsNullOrEmpty(cleanState))
            {
                sb.Append(cleanState);
                if (percent.HasValue && double.IsFinite(percent.Value))
                {
                    int pct = (int)Math.Clamp(Math.Floor(percent.Value), 0, 100);
                    sb.Append(' ').Append(pct.ToString(CultureInfo.InvariantCulture)).Append('%');
                }
            }

            if (!string.IsNullOrEmpty(shortName))
            {
                if (sb.Length > 0)
                {
                    sb.Append(" · ");
                }

                sb.Append(shortName);
            }

            return sb.Length > 0
                ? $"{sb} - {AppTitle}"
                : AppTitle;
        }

        /// <summary>
        /// Strips control characters (including ESC/BEL/CR/LF) to prevent escape-sequence injection,
        /// collapses whitespace, and truncates safely to <paramref name="maxLength"/>.
        /// 过滤控制字符（防止转义序列注入）、折叠空白并安全截断。
        /// </summary>
        public static string Sanitize(string? raw, int maxLength = DefaultMaxTitleLength)
        {
            if (string.IsNullOrWhiteSpace(raw) || maxLength <= 0)
            {
                return string.Empty;
            }

            var sb = new StringBuilder(Math.Min(raw.Length, maxLength + 4));
            bool lastWasSpace = true;

            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (c is '\r' or '\n' or '\t' or ' ')
                {
                    if (!lastWasSpace)
                    {
                        sb.Append(' ');
                        lastWasSpace = true;
                    }

                    continue;
                }

                if (char.IsControl(c))
                {
                    continue;
                }

                sb.Append(c);
                lastWasSpace = false;
            }

            string cleaned = sb.ToString().Trim();
            if (cleaned.Length <= maxLength)
            {
                return cleaned;
            }

            return maxLength == 1
                ? "…"
                : string.Concat(cleaned.AsSpan(0, maxLength - 1).TrimEnd(), "…");
        }

        /// <summary>
        /// Truncates a filename for compact display inside a terminal tab while preserving its extension when possible.
        /// 在终端标签页中紧凑截断文件名，尽可能保留扩展名。
        /// </summary>
        public static string TruncateFileName(string? fileName, int maxLength = DefaultMaxFileNameLength)
        {
            string clean = Sanitize(fileName, maxLength: 256);
            if (string.IsNullOrEmpty(clean) || clean.Length <= maxLength)
            {
                return clean;
            }

            if (maxLength <= 3)
            {
                return clean[..maxLength];
            }

            int dotIdx = clean.LastIndexOf('.');
            if (dotIdx > 0 && dotIdx < clean.Length - 1)
            {
                string ext = clean[dotIdx..];
                if (ext.Length <= Math.Min(10, maxLength - 4))
                {
                    int prefixLen = maxLength - ext.Length - 1;
                    return string.Concat(clean.AsSpan(0, prefixLen), "…", ext);
                }
            }

            return string.Concat(clean.AsSpan(0, maxLength - 1), "…");
        }

        private static void EnsureHookAndSaveOriginalLocked()
        {
            if (!_exitHookInstalled)
            {
                AppDomain.CurrentDomain.ProcessExit += (_, _) => Restore();
                _exitHookInstalled = true;
            }

            if (!_hasModifiedTitle)
            {
                if (OperatingSystem.IsWindows())
                {
                    try
                    {
                        _originalConsoleTitle = Console.Title;
                    }
                    catch
                    {
                        _originalConsoleTitle = null;
                    }
                }

                if (VtEnabled)
                {
                    try
                    {
                        // Push current window/tab title onto the xterm title stack for clean restoration.
                        Console.Out.Write("\x1b[22;0t");
                        Console.Out.Flush();
                    }
                    catch
                    {
                        // Ignore if terminal cannot accept VT write.
                    }
                }
            }
        }

        private static void RestoreLocked()
        {
            if (!_hasModifiedTitle)
            {
                return;
            }

            try
            {
                if (VtEnabled)
                {
                    // Pop previously pushed title from the xterm title stack.
                    Console.Out.Write("\x1b[23;0t");
                    Console.Out.Flush();
                }

                if (OperatingSystem.IsWindows() && _originalConsoleTitle != null)
                {
                    Console.Title = _originalConsoleTitle;
                }
            }
            catch
            {
                // Ignore restoration errors during shutdown.
            }
            finally
            {
                _hasModifiedTitle = false;
                _lastTitle = null;
            }
        }

        private static bool ComputeEnvironmentSupported()
        {
            try
            {
                if (Console.IsOutputRedirected)
                {
                    return false;
                }

                string? optOut = Environment.GetEnvironmentVariable("SUPERDOWNLOAD_NO_TERMINAL_TITLE");
                if (!string.IsNullOrEmpty(optOut) && optOut != "0")
                {
                    return false;
                }

                return VtEnabled || OperatingSystem.IsWindows();
            }
            catch
            {
                return false;
            }
        }

        private static bool ComputeVtEnabled()
        {
            try
            {
                if (Console.IsOutputRedirected)
                {
                    return false;
                }

                return DownloadCenterTaskBar.TryEnableVirtualTerminalOutput();
            }
            catch
            {
                return false;
            }
        }
    }
}
