using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SuperDownload.ConsoleApp.UI
{
    /// <summary>
    /// Color depth supported by the active terminal.
    /// 当前终端支持的色彩深度级别。
    /// </summary>
    public enum TerminalColorLevel
    {
        None = 0,
        Ansi16 = 1,
        Palette256 = 2,
        TrueColor24Bit = 3
    }

    /// <summary>
    /// Support level for an individual terminal capability.
    /// 单项终端能力的支持级别。
    /// </summary>
    public enum TerminalCapabilitySupport
    {
        Unsupported = 0,
        Limited = 1,
        Supported = 2
    }

    /// <summary>
    /// Raw environment probe inputs used to deterministically evaluate terminal capabilities.
    /// 用于确定性评估终端能力的原始环境探测输入。
    /// </summary>
    internal sealed record TerminalEnvironmentProbe(
        Func<string, string?> GetEnv,
        bool IsWindows,
        int WindowsBuild,
        bool IsInputRedirected,
        bool IsOutputRedirected,
        int WindowWidth,
        int WindowHeight,
        string OutputEncodingName,
        int OutputCodePage,
        bool IsVtEnabled,
        bool IsTaskbarProgressEnabled,
        bool IsWindowsTerminalHost = false,
        bool? IsClipboardAvailable = null);

    /// <summary>
    /// Snapshot of the current host terminal identity and detected capabilities.
    /// 当前宿主终端身份与已探测能力的快照。
    /// </summary>
    public sealed record TerminalCapabilitiesSnapshot(
        string TerminalName,
        string? TermEnv,
        bool IsInteractive,
        int WindowWidth,
        int WindowHeight,
        string OutputEncodingName,
        bool IsUtf8Output,
        bool IsVtEnabled,
        TerminalColorLevel ColorLevel,
        bool NoColorRequested,
        TerminalCapabilitySupport AlternateScreen,
        TerminalCapabilitySupport TaskbarProgress,
        bool TaskbarProgressOptedOut,
        TerminalCapabilitySupport MouseInput,
        TerminalCapabilitySupport Clipboard,
        bool IsInsideTmux,
        bool IsInsideScreen,
        bool IsSshSession,
        bool IsWindows = true,
        bool IsInputRedirected = false,
        bool IsTaskbarProgressEnabled = true);

    /// <summary>
    /// Cross-platform, zero-dependency detector for terminal identity and interactive capabilities
    /// (ANSI/VT, color depth, alternate screen, OSC 9;4 taskbar progress, mouse input, UTF-8, clipboard).
    /// 跨平台零依赖的终端身份与交互能力探测器（ANSI/VT、色彩深度、备用屏幕、OSC 9;4 任务栏进度、鼠标、UTF-8、剪贴板）。
    /// </summary>
    public static partial class TerminalCapabilitiesProvider
    {
        private const int Utf8CodePage = 65001;
        private const int Windows10CreatorsUpdateBuild = 15063;
        private const uint GaRootOwner = 3;

        /// <summary>
        /// Collects a snapshot of the current process's terminal capabilities.
        /// 采集当前进程所在终端的能力快照。
        /// </summary>
        public static TerminalCapabilitiesSnapshot Collect()
        {
            bool isInputRedirected = SafeIsRedirected(() => Console.IsInputRedirected);
            bool isOutputRedirected = SafeIsRedirected(() => Console.IsOutputRedirected);
            (int width, int height) = SafeGetWindowSize();
            (string encodingName, int codePage) = SafeGetOutputEncoding();

            int windowsBuild = OperatingSystem.IsWindows() ? Environment.OSVersion.Version.Build : 0;
            bool isWindowsTerminalHost = OperatingSystem.IsWindows() &&
                                         !isInputRedirected &&
                                         !isOutputRedirected &&
                                         DetectWindowsTerminalHostWindows();

            var probe = new TerminalEnvironmentProbe(
                GetEnv: Environment.GetEnvironmentVariable,
                IsWindows: OperatingSystem.IsWindows(),
                WindowsBuild: windowsBuild,
                IsInputRedirected: isInputRedirected,
                IsOutputRedirected: isOutputRedirected,
                WindowWidth: width,
                WindowHeight: height,
                OutputEncodingName: encodingName,
                OutputCodePage: codePage,
                IsVtEnabled: AnsiWriter.VtEnabled,
                IsTaskbarProgressEnabled: TerminalTaskbarProgress.IsEnabled,
                IsWindowsTerminalHost: isWindowsTerminalHost,
                IsClipboardAvailable: ClipboardHelper.IsAvailable());

            return Detect(probe);
        }

        internal static TerminalCapabilitiesSnapshot Detect(TerminalEnvironmentProbe probe)
        {
            ArgumentNullException.ThrowIfNull(probe);

            string? term = TrimOrNull(probe.GetEnv("TERM"));
            string? colorTerm = TrimOrNull(probe.GetEnv("COLORTERM"));
            string? termProgram = TrimOrNull(probe.GetEnv("TERM_PROGRAM"));
            string? termProgramVersion = TrimOrNull(probe.GetEnv("TERM_PROGRAM_VERSION"));
            string? wtSession = TrimOrNull(probe.GetEnv("WT_SESSION"));
            string? wtProfileId = TrimOrNull(probe.GetEnv("WT_PROFILE_ID"));
            string? conEmuPid = TrimOrNull(probe.GetEnv("ConEmuPID"));
            string? cmderRoot = TrimOrNull(probe.GetEnv("CMDER_ROOT"));
            string? terminalEmulator = TrimOrNull(probe.GetEnv("TERMINAL_EMULATOR"));
            string? kittyWindowId = TrimOrNull(probe.GetEnv("KITTY_WINDOW_ID"));
            string? alacrittySocket = TrimOrNull(probe.GetEnv("ALACRITTY_SOCKET"));
            string? alacrittyLog = TrimOrNull(probe.GetEnv("ALACRITTY_LOG"));
            string? konsoleVersion = TrimOrNull(probe.GetEnv("KONSOLE_VERSION"));
            string? gnomeTerminalScreen = TrimOrNull(probe.GetEnv("GNOME_TERMINAL_SCREEN"));
            string? vteVersionRaw = TrimOrNull(probe.GetEnv("VTE_VERSION"));
            string? tmux = TrimOrNull(probe.GetEnv("TMUX"));
            string? screenSty = TrimOrNull(probe.GetEnv("STY"));
            string? sshConnection = TrimOrNull(probe.GetEnv("SSH_CONNECTION"));
            string? sshTty = TrimOrNull(probe.GetEnv("SSH_TTY"));
            string? noColor = probe.GetEnv("NO_COLOR");
            string? taskbarOptOutRaw = TrimOrNull(probe.GetEnv("SUPERDOWNLOAD_NO_TASKBAR_PROGRESS"));

            bool isInteractive = !probe.IsInputRedirected && !probe.IsOutputRedirected;
            bool isDumbTerm = string.Equals(term, "dumb", StringComparison.OrdinalIgnoreCase);
            bool isUtf8Output = probe.OutputCodePage == Utf8CodePage;
            bool noColorRequested = !string.IsNullOrEmpty(noColor);
            bool taskbarOptedOut = !string.IsNullOrEmpty(taskbarOptOutRaw) && taskbarOptOutRaw != "0";

            int? vteVersion = int.TryParse(vteVersionRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedVte)
                ? parsedVte
                : null;

            bool hasExplicitNonWtTerminalEnv =
                !string.IsNullOrEmpty(conEmuPid) ||
                !string.IsNullOrEmpty(terminalEmulator) ||
                !string.IsNullOrEmpty(kittyWindowId) ||
                !string.IsNullOrEmpty(termProgram) ||
                !string.IsNullOrEmpty(alacrittySocket) ||
                !string.IsNullOrEmpty(alacrittyLog) ||
                !string.IsNullOrEmpty(konsoleVersion) ||
                !string.IsNullOrEmpty(gnomeTerminalScreen) ||
                !string.IsNullOrEmpty(vteVersionRaw) ||
                !string.IsNullOrEmpty(term);

            bool isWindowsTerminal =
                !string.IsNullOrEmpty(wtSession) ||
                !string.IsNullOrEmpty(wtProfileId) ||
                (probe.IsWindows && isInteractive && probe.IsWindowsTerminalHost && !hasExplicitNonWtTerminalEnv);

            string terminalName = ResolveTerminalName(
                probe.IsWindows,
                isInteractive,
                isWindowsTerminal,
                conEmuPid,
                cmderRoot,
                terminalEmulator,
                kittyWindowId,
                termProgram,
                termProgramVersion,
                alacrittySocket,
                alacrittyLog,
                konsoleVersion,
                gnomeTerminalScreen,
                vteVersionRaw,
                term);

            TerminalColorLevel colorLevel = ResolveColorLevel(
                probe.IsWindows,
                probe.WindowsBuild,
                isInteractive,
                probe.IsVtEnabled,
                isDumbTerm,
                term,
                colorTerm,
                termProgram,
                isWindowsTerminal,
                conEmuPid,
                terminalEmulator,
                kittyWindowId,
                alacrittySocket,
                alacrittyLog,
                konsoleVersion,
                vteVersion);

            TerminalCapabilitySupport altScreen = (isInteractive && probe.IsVtEnabled && !isDumbTerm)
                ? TerminalCapabilitySupport.Supported
                : TerminalCapabilitySupport.Unsupported;

            TerminalCapabilitySupport taskbarProgress = ResolveTaskbarProgressSupport(
                isInteractive,
                probe.IsVtEnabled,
                probe.IsTaskbarProgressEnabled,
                taskbarOptedOut,
                isWindowsTerminal,
                conEmuPid,
                kittyWindowId,
                termProgram,
                vteVersion);

            // ConsoleInput supports Win32 ReadConsoleInputW mouse events on Windows and VT/SGR mouse sequences
            // (\x1b[?1000h ... \x1b[?1006h) on macOS/Linux interactive VT terminals.
            TerminalCapabilitySupport mouseInput =
                ((probe.IsWindows && !probe.IsInputRedirected) || (isInteractive && probe.IsVtEnabled && !isDumbTerm))
                    ? TerminalCapabilitySupport.Supported
                    : TerminalCapabilitySupport.Unsupported;

            // ClipboardHelper supports Win32 APIs on Windows, pbcopy/pbpaste on macOS, and wl-copy/xclip/xsel on Linux.
            bool clipboardAvailable = probe.IsClipboardAvailable ?? true;
            TerminalCapabilitySupport clipboard = clipboardAvailable
                ? TerminalCapabilitySupport.Supported
                : TerminalCapabilitySupport.Unsupported;

            return new TerminalCapabilitiesSnapshot(
                TerminalName: terminalName,
                TermEnv: term,
                IsInteractive: isInteractive,
                WindowWidth: probe.WindowWidth,
                WindowHeight: probe.WindowHeight,
                OutputEncodingName: NormalizeEncodingName(probe.OutputEncodingName, isUtf8Output),
                IsUtf8Output: isUtf8Output,
                IsVtEnabled: probe.IsVtEnabled && !isDumbTerm,
                ColorLevel: colorLevel,
                NoColorRequested: noColorRequested,
                AlternateScreen: altScreen,
                TaskbarProgress: taskbarProgress,
                TaskbarProgressOptedOut: taskbarOptedOut,
                MouseInput: mouseInput,
                Clipboard: clipboard,
                IsInsideTmux: !string.IsNullOrEmpty(tmux),
                IsInsideScreen: !string.IsNullOrEmpty(screenSty),
                IsSshSession: !string.IsNullOrEmpty(sshConnection) || !string.IsNullOrEmpty(sshTty),
                IsWindows: probe.IsWindows,
                IsInputRedirected: probe.IsInputRedirected,
                IsTaskbarProgressEnabled: probe.IsTaskbarProgressEnabled);
        }

        private static string ResolveTerminalName(
            bool isWindows,
            bool isInteractive,
            bool isWindowsTerminal,
            string? conEmuPid,
            string? cmderRoot,
            string? terminalEmulator,
            string? kittyWindowId,
            string? termProgram,
            string? termProgramVersion,
            string? alacrittySocket,
            string? alacrittyLog,
            string? konsoleVersion,
            string? gnomeTerminalScreen,
            string? vteVersionRaw,
            string? term)
        {
            if (isWindowsTerminal)
            {
                return "Windows Terminal";
            }

            if (!string.IsNullOrEmpty(conEmuPid))
            {
                return !string.IsNullOrEmpty(cmderRoot) ? "Cmder (ConEmu)" : "ConEmu";
            }

            if (!string.IsNullOrEmpty(terminalEmulator))
            {
                if (terminalEmulator.Contains("JetBrains", StringComparison.OrdinalIgnoreCase))
                {
                    return "JetBrains Terminal";
                }

                return terminalEmulator;
            }

            if (!string.IsNullOrEmpty(kittyWindowId))
            {
                return "Kitty";
            }

            if (!string.IsNullOrEmpty(termProgram))
            {
                string friendlyName = termProgram.ToLowerInvariant() switch
                {
                    "wezterm" => "WezTerm",
                    "ghostty" => "Ghostty",
                    "iterm.app" => "iTerm2",
                    "apple_terminal" => "Apple Terminal",
                    "vscode" => "VS Code Terminal",
                    "warpterminal" => "Warp",
                    "hyper" => "Hyper",
                    "tabby" => "Tabby",
                    "mintty" => "MinTTY",
                    "alacritty" => "Alacritty",
                    _ => termProgram
                };

                if (!string.IsNullOrEmpty(termProgramVersion) && termProgramVersion.Length <= 24)
                {
                    return $"{friendlyName} {termProgramVersion}";
                }

                return friendlyName;
            }

            if (!string.IsNullOrEmpty(alacrittySocket) || !string.IsNullOrEmpty(alacrittyLog))
            {
                return "Alacritty";
            }

            if (!string.IsNullOrEmpty(konsoleVersion))
            {
                return "Konsole";
            }

            if (!string.IsNullOrEmpty(gnomeTerminalScreen))
            {
                return "GNOME Terminal";
            }

            if (!string.IsNullOrEmpty(vteVersionRaw))
            {
                return "VTE Terminal";
            }

            if (!string.IsNullOrEmpty(term))
            {
                if (string.Equals(term, "xterm-kitty", StringComparison.OrdinalIgnoreCase))
                {
                    return "Kitty";
                }

                if (string.Equals(term, "alacritty", StringComparison.OrdinalIgnoreCase))
                {
                    return "Alacritty";
                }

                if (term.Equals("foot", StringComparison.OrdinalIgnoreCase) ||
                    term.StartsWith("foot-", StringComparison.OrdinalIgnoreCase))
                {
                    return "foot";
                }

                if (string.Equals(term, "dumb", StringComparison.OrdinalIgnoreCase))
                {
                    return "Dumb Terminal";
                }

                return term;
            }

            if (isWindows && isInteractive)
            {
                return "Windows Console (conhost)";
            }

            return string.Empty;
        }

        private static TerminalColorLevel ResolveColorLevel(
            bool isWindows,
            int windowsBuild,
            bool isInteractive,
            bool isVtEnabled,
            bool isDumbTerm,
            string? term,
            string? colorTerm,
            string? termProgram,
            bool isWindowsTerminal,
            string? conEmuPid,
            string? terminalEmulator,
            string? kittyWindowId,
            string? alacrittySocket,
            string? alacrittyLog,
            string? konsoleVersion,
            int? vteVersion)
        {
            if (isDumbTerm || (!isInteractive && !isVtEnabled))
            {
                return TerminalColorLevel.None;
            }

            if (!isVtEnabled)
            {
                return isWindows && isInteractive
                    ? TerminalColorLevel.Ansi16
                    : TerminalColorLevel.None;
            }

            if (!string.IsNullOrEmpty(colorTerm) &&
                (colorTerm.Contains("truecolor", StringComparison.OrdinalIgnoreCase) ||
                 colorTerm.Contains("24bit", StringComparison.OrdinalIgnoreCase)))
            {
                return TerminalColorLevel.TrueColor24Bit;
            }

            if (!string.IsNullOrEmpty(term) &&
                (term.Contains("direct", StringComparison.OrdinalIgnoreCase) ||
                 term.Contains("truecolor", StringComparison.OrdinalIgnoreCase)))
            {
                return TerminalColorLevel.TrueColor24Bit;
            }

            if (IsKnownTrueColorTerminal(
                isWindowsTerminal,
                conEmuPid,
                terminalEmulator,
                kittyWindowId,
                termProgram,
                alacrittySocket,
                alacrittyLog,
                konsoleVersion,
                vteVersion))
            {
                return TerminalColorLevel.TrueColor24Bit;
            }

            if (isWindows && windowsBuild >= Windows10CreatorsUpdateBuild)
            {
                return TerminalColorLevel.TrueColor24Bit;
            }

            if ((!string.IsNullOrEmpty(term) && term.Contains("256color", StringComparison.OrdinalIgnoreCase)) ||
                string.Equals(termProgram, "Apple_Terminal", StringComparison.OrdinalIgnoreCase))
            {
                return TerminalColorLevel.Palette256;
            }

            return TerminalColorLevel.Ansi16;
        }

        private static bool IsKnownTrueColorTerminal(
            bool isWindowsTerminal,
            string? conEmuPid,
            string? terminalEmulator,
            string? kittyWindowId,
            string? termProgram,
            string? alacrittySocket,
            string? alacrittyLog,
            string? konsoleVersion,
            int? vteVersion)
        {
            if (isWindowsTerminal ||
                !string.IsNullOrEmpty(conEmuPid) ||
                !string.IsNullOrEmpty(kittyWindowId) ||
                !string.IsNullOrEmpty(alacrittySocket) ||
                !string.IsNullOrEmpty(alacrittyLog) ||
                !string.IsNullOrEmpty(konsoleVersion))
            {
                return true;
            }

            if (!string.IsNullOrEmpty(terminalEmulator) &&
                terminalEmulator.Contains("JetBrains", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (vteVersion is >= 3600)
            {
                return true;
            }

            if (!string.IsNullOrEmpty(termProgram))
            {
                return termProgram.ToLowerInvariant() switch
                {
                    "wezterm" or "ghostty" or "iterm.app" or "vscode" or "warpterminal" or "hyper" or "tabby" or "mintty" or "alacritty" => true,
                    _ => false
                };
            }

            return false;
        }

        private static TerminalCapabilitySupport ResolveTaskbarProgressSupport(
            bool isInteractive,
            bool isVtEnabled,
            bool isTaskbarProgressEnabled,
            bool taskbarOptedOut,
            bool isWindowsTerminal,
            string? conEmuPid,
            string? kittyWindowId,
            string? termProgram,
            int? vteVersion)
        {
            if (taskbarOptedOut || !isTaskbarProgressEnabled || !isVtEnabled || !isInteractive)
            {
                return TerminalCapabilitySupport.Unsupported;
            }

            if (isWindowsTerminal ||
                !string.IsNullOrEmpty(conEmuPid) ||
                !string.IsNullOrEmpty(kittyWindowId) ||
                vteVersion is >= 7900)
            {
                return TerminalCapabilitySupport.Supported;
            }

            if (!string.IsNullOrEmpty(termProgram))
            {
                bool known = termProgram.ToLowerInvariant() switch
                {
                    "wezterm" or "ghostty" or "iterm.app" or "mintty" or "tabby" => true,
                    _ => false
                };

                if (known)
                {
                    return TerminalCapabilitySupport.Supported;
                }
            }

            // VT is enabled so OSC 9;4 sequences are emitted, though host rendering depends on the terminal emulator.
            return TerminalCapabilitySupport.Limited;
        }

        private static string NormalizeEncodingName(string rawName, bool isUtf8)
        {
            if (isUtf8)
            {
                return "UTF-8";
            }

            return string.IsNullOrWhiteSpace(rawName) ? "Unknown" : rawName.Trim().ToUpperInvariant();
        }

        private static string? TrimOrNull(string? value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        private static bool SafeIsRedirected(Func<bool> getter)
        {
            try
            {
                return getter();
            }
            catch
            {
                return true;
            }
        }

        private static (int Width, int Height) SafeGetWindowSize()
        {
            try
            {
                int width = Console.WindowWidth;
                int height = Console.WindowHeight;
                return (width > 0 ? width : 0, height > 0 ? height : 0);
            }
            catch
            {
                return (0, 0);
            }
        }

        private static (string Name, int CodePage) SafeGetOutputEncoding()
        {
            try
            {
                var enc = Console.OutputEncoding;
                return (enc.WebName, enc.CodePage);
            }
            catch
            {
                return (string.Empty, 0);
            }
        }

        [SupportedOSPlatform("windows")]
        private static bool DetectWindowsTerminalHostWindows()
        {
            try
            {
                IntPtr consoleHwnd = GetConsoleWindow();
                if (consoleHwnd == IntPtr.Zero)
                {
                    return false;
                }

                if (IsWindowsTerminalWindow(consoleHwnd, out string? className))
                {
                    return true;
                }

                IntPtr rootOwner = GetAncestor(consoleHwnd, GaRootOwner);
                if (rootOwner != IntPtr.Zero &&
                    rootOwner != consoleHwnd &&
                    IsWindowsTerminalWindow(rootOwner, out _))
                {
                    return true;
                }

                // Windows 11 DefTerm handoff hosts directly launched console apps inside a ConPTY
                // PseudoConsoleWindow (classic conhost uses ConsoleWindowClass) without setting WT_SESSION.
                if (string.Equals(className, "PseudoConsoleWindow", StringComparison.OrdinalIgnoreCase) &&
                    IsWindowsTerminalProcessRunning())
                {
                    return true;
                }
            }
            catch
            {
                // Best-effort probe; never fail capability collection.
            }

            return false;
        }

        [SupportedOSPlatform("windows")]
        private static bool IsWindowsTerminalWindow(IntPtr hwnd, out string? className)
        {
            className = TryGetWindowClassName(hwnd);
            if (string.Equals(className, "CASCADIA_HOSTING_WINDOW_CLASS", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            _ = GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid != 0)
            {
                string? processName = TryGetProcessName(pid);
                if (string.Equals(processName, "WindowsTerminal", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(processName, "OpenConsole", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        [SupportedOSPlatform("windows")]
        private static string? TryGetWindowClassName(IntPtr hwnd)
        {
            char[] buffer = new char[256];
            int length = GetClassName(hwnd, buffer, buffer.Length);
            return length > 0 ? new string(buffer, 0, length) : null;
        }

        [SupportedOSPlatform("windows")]
        private static string? TryGetProcessName(uint pid)
        {
            try
            {
                using Process proc = Process.GetProcessById((int)pid);
                return proc.ProcessName;
            }
            catch
            {
                return null;
            }
        }

        [SupportedOSPlatform("windows")]
        private static bool IsWindowsTerminalProcessRunning()
        {
            try
            {
                Process[] procs = Process.GetProcessesByName("WindowsTerminal");
                try
                {
                    return procs.Length > 0;
                }
                finally
                {
                    foreach (Process proc in procs)
                    {
                        proc.Dispose();
                    }
                }
            }
            catch
            {
                return false;
            }
        }

        [SupportedOSPlatform("windows")]
        [LibraryImport("kernel32.dll")]
        private static partial IntPtr GetConsoleWindow();

        [SupportedOSPlatform("windows")]
        [LibraryImport("user32.dll", EntryPoint = "GetClassNameW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        private static partial int GetClassName(IntPtr hWnd, [Out] char[] lpClassName, int nMaxCount);

        [SupportedOSPlatform("windows")]
        [LibraryImport("user32.dll", SetLastError = true)]
        private static partial uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [SupportedOSPlatform("windows")]
        [LibraryImport("user32.dll")]
        private static partial IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);
    }
}
