using System;

namespace SuperDownload.ConsoleApp.UI
{
    /// <summary>
    /// ConEmu / Windows Terminal OSC 9;4 progress states.
    /// OSC 9;4 任务栏进度状态。
    /// </summary>
    public enum TaskbarProgressState
    {
        None = 0,
        Normal = 1,
        Error = 2,
        Indeterminate = 3,
        Paused = 4
    }

    /// <summary>
    /// Emits OSC 9;4 sequences so the host terminal (Windows Terminal, ConEmu, WezTerm, Ghostty, ...)
    /// mirrors download progress on the OS taskbar icon / tab. Terminals that don't understand the
    /// sequence silently ignore it. Opt out with SUPERDOWNLOAD_NO_TASKBAR_PROGRESS=1.
    /// 发送 OSC 9;4 序列，让终端在系统任务栏图标/标签上显示下载进度；不支持的终端会忽略该序列。
    /// </summary>
    public static class TerminalTaskbarProgress
    {
        private static readonly object Sync = new();
        private static readonly bool Enabled = ComputeEnabled();
        private static TaskbarProgressState _lastState = TaskbarProgressState.None;
        private static int _lastPercent = -1;
        private static bool _exitHookInstalled;

        public static bool IsEnabled => Enabled;

        /// <summary>
        /// Writes the sequence only when the state or integer percent changes.
        /// Callers must ensure this does not interleave with other console writes.
        /// </summary>
        public static void Update(TaskbarProgressState state, double percent)
        {
            if (!Enabled)
            {
                return;
            }

            int pct = state is TaskbarProgressState.None or TaskbarProgressState.Indeterminate
                ? 0
                : (int)Math.Clamp(Math.Floor(double.IsFinite(percent) ? percent : 0), 0, 100);

            lock (Sync)
            {
                if (state == _lastState && pct == _lastPercent)
                {
                    return;
                }

                if (!_exitHookInstalled && state != TaskbarProgressState.None)
                {
                    // Never leave a stale progress indicator on the taskbar after exit / Ctrl+C.
                    AppDomain.CurrentDomain.ProcessExit += (_, _) => Clear();
                    _exitHookInstalled = true;
                }

                try
                {
                    Console.Out.Write($"\x1b]9;4;{(int)state};{pct}\x07");
                    Console.Out.Flush();
                    _lastState = state;
                    _lastPercent = pct;
                }
                catch
                {
                    // Console may be gone during shutdown; ignore.
                }
            }
        }

        public static void Clear() => Update(TaskbarProgressState.None, 0);

        private static bool ComputeEnabled()
        {
            try
            {
                if (Console.IsOutputRedirected)
                {
                    return false;
                }

                string? optOut = Environment.GetEnvironmentVariable("SUPERDOWNLOAD_NO_TASKBAR_PROGRESS");
                if (!string.IsNullOrEmpty(optOut) && optOut != "0")
                {
                    return false;
                }

                // VT must be on for the escape to be parsed rather than printed (legacy conhost).
                return DownloadCenterTaskBar.TryEnableVirtualTerminalOutput();
            }
            catch
            {
                return false;
            }
        }
    }
}
