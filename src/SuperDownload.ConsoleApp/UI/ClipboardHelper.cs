using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;

namespace SuperDownload.ConsoleApp.UI
{
    /// <summary>
    /// Cross-platform clipboard helper supporting Windows (Win32 P/Invoke), macOS (<c>pbcopy</c>/<c>pbpaste</c>),
    /// and Linux (<c>wl-copy</c>/<c>wl-paste</c>, <c>xclip</c>, <c>xsel</c>).
    /// 跨平台剪贴板读写助手，支持 Windows（原生 Win32 P/Invoke）、macOS（pbcopy/pbpaste）与 Linux（wl-copy/xclip/xsel）。
    /// </summary>
    public static partial class ClipboardHelper
    {
        private const uint CfUnicodeText = 13;
        private const uint GmemMoveable = 0x0002;
        private const int ExternalToolTimeoutMs = 2000;
        private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

        /// <summary>
        /// Returns <c>true</c> if clipboard access is available on the current OS.
        /// 检查当前操作系统是否支持剪贴板读写（Windows 原生 API，macOS 的 pbcopy/pbpaste，或 Linux 的 wl-copy/xclip/xsel）。
        /// </summary>
        public static bool IsAvailable()
        {
            if (OperatingSystem.IsWindows())
            {
                return true;
            }

            if (OperatingSystem.IsMacOS())
            {
                return IsCommandAvailable("pbcopy") && IsCommandAvailable("pbpaste");
            }

            if (OperatingSystem.IsLinux())
            {
                return IsCommandAvailable("wl-copy")
                    || IsCommandAvailable("xclip")
                    || IsCommandAvailable("xsel");
            }

            return false;
        }

        private static bool IsCommandAvailable(string command)
        {
            string? pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (string.IsNullOrEmpty(pathEnv))
            {
                return false;
            }

            foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                string candidate = Path.Combine(dir, command);
                if (File.Exists(candidate))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Attempts to read Unicode text from the system clipboard. Returns <c>null</c> if unavailable.
        /// 尝试从系统剪贴板读取 Unicode 文本；若不可用则返回 <c>null</c>。
        /// </summary>
        public static string? TryGetText()
        {
            if (OperatingSystem.IsWindows())
            {
                return TryGetTextWindows();
            }

            if (OperatingSystem.IsMacOS())
            {
                return TryReadFromProcess("pbpaste");
            }

            if (OperatingSystem.IsLinux())
            {
                if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
                {
                    string? wayland = TryReadFromProcess("wl-paste", "--no-newline");
                    if (wayland != null)
                    {
                        return wayland;
                    }
                }

                return TryReadFromProcess("xclip", "-selection", "clipboard", "-o")
                    ?? TryReadFromProcess("xsel", "--clipboard", "--output")
                    ?? TryReadFromProcess("wl-paste", "--no-newline");
            }

            return null;
        }

        /// <summary>
        /// Attempts to write Unicode text to the system clipboard. Returns <c>false</c> on failure.
        /// 尝试向系统剪贴板写入 Unicode 文本；若失败则返回 <c>false</c>。
        /// </summary>
        public static bool TrySetText(string text)
        {
            if (text == null)
            {
                return false;
            }

            if (OperatingSystem.IsWindows())
            {
                return TrySetTextWindows(text);
            }

            if (OperatingSystem.IsMacOS())
            {
                return TryWriteToProcess(text, "pbcopy");
            }

            if (OperatingSystem.IsLinux())
            {
                if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) &&
                    TryWriteToProcess(text, "wl-copy"))
                {
                    return true;
                }

                return TryWriteToProcess(text, "xclip", "-selection", "clipboard", "-i")
                    || TryWriteToProcess(text, "xsel", "--clipboard", "--input")
                    || TryWriteToProcess(text, "wl-copy");
            }

            return false;
        }

        private static string? TryReadFromProcess(string fileName, params string[] arguments)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = fileName,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Utf8NoBom,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                foreach (string arg in arguments)
                {
                    psi.ArgumentList.Add(arg);
                }

                using Process? process = Process.Start(psi);
                if (process == null)
                {
                    return null;
                }

                string output = process.StandardOutput.ReadToEnd();
                if (!process.WaitForExit(ExternalToolTimeoutMs))
                {
                    try { process.Kill(entireProcessTree: true); } catch { }
                    return null;
                }

                return process.ExitCode == 0 ? output : null;
            }
            catch
            {
                return null;
            }
        }

        private static bool TryWriteToProcess(string text, string fileName, params string[] arguments)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = fileName,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardInputEncoding = Utf8NoBom,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                foreach (string arg in arguments)
                {
                    psi.ArgumentList.Add(arg);
                }

                using Process? process = Process.Start(psi);
                if (process == null)
                {
                    return false;
                }

                process.StandardInput.Write(text);
                process.StandardInput.Flush();
                process.StandardInput.Close();

                if (!process.WaitForExit(ExternalToolTimeoutMs))
                {
                    try { process.Kill(entireProcessTree: true); } catch { }
                    return false;
                }

                return process.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        }

        [SupportedOSPlatform("windows")]
        private static string? TryGetTextWindows()
        {
            try
            {
                if (!IsClipboardFormatAvailable(CfUnicodeText))
                {
                    return null;
                }

                if (!TryOpenClipboardWithRetry())
                {
                    return null;
                }

                try
                {
                    IntPtr hData = GetClipboardData(CfUnicodeText);
                    if (hData == IntPtr.Zero)
                    {
                        return null;
                    }

                    IntPtr ptr = GlobalLock(hData);
                    if (ptr == IntPtr.Zero)
                    {
                        return null;
                    }

                    try
                    {
                        return Marshal.PtrToStringUni(ptr);
                    }
                    finally
                    {
                        GlobalUnlock(hData);
                    }
                }
                finally
                {
                    CloseClipboard();
                }
            }
            catch
            {
                return null;
            }
        }

        [SupportedOSPlatform("windows")]
        private static bool TrySetTextWindows(string text)
        {
            try
            {
                if (!TryOpenClipboardWithRetry())
                {
                    return false;
                }

                try
                {
                    if (!EmptyClipboard())
                    {
                        return false;
                    }

                    byte[] bytes = Encoding.Unicode.GetBytes(text + "\0");
                    IntPtr hGlobal = GlobalAlloc(GmemMoveable, (UIntPtr)bytes.Length);
                    if (hGlobal == IntPtr.Zero)
                    {
                        return false;
                    }

                    IntPtr target = GlobalLock(hGlobal);
                    if (target == IntPtr.Zero)
                    {
                        GlobalFree(hGlobal);
                        return false;
                    }

                    try
                    {
                        Marshal.Copy(bytes, 0, target, bytes.Length);
                    }
                    finally
                    {
                        GlobalUnlock(hGlobal);
                    }

                    if (SetClipboardData(CfUnicodeText, hGlobal) == IntPtr.Zero)
                    {
                        GlobalFree(hGlobal);
                        return false;
                    }

                    // Ownership of hGlobal is transferred to the system after SetClipboardData succeeds.
                    return true;
                }
                finally
                {
                    CloseClipboard();
                }
            }
            catch
            {
                return false;
            }
        }

        [SupportedOSPlatform("windows")]
        private static bool TryOpenClipboardWithRetry()
        {
            for (int i = 0; i < 5; i++)
            {
                if (OpenClipboard(IntPtr.Zero))
                {
                    return true;
                }

                Thread.Sleep(10);
            }

            return false;
        }

        [SupportedOSPlatform("windows")]
        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool OpenClipboard(IntPtr hWndNewOwner);

        [SupportedOSPlatform("windows")]
        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool CloseClipboard();

        [SupportedOSPlatform("windows")]
        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool EmptyClipboard();

        [SupportedOSPlatform("windows")]
        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool IsClipboardFormatAvailable(uint format);

        [SupportedOSPlatform("windows")]
        [LibraryImport("user32.dll", SetLastError = true)]
        private static partial IntPtr GetClipboardData(uint uFormat);

        [SupportedOSPlatform("windows")]
        [LibraryImport("user32.dll", SetLastError = true)]
        private static partial IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

        [SupportedOSPlatform("windows")]
        [LibraryImport("kernel32.dll", SetLastError = true)]
        private static partial IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

        [SupportedOSPlatform("windows")]
        [LibraryImport("kernel32.dll", SetLastError = true)]
        private static partial IntPtr GlobalFree(IntPtr hMem);

        [SupportedOSPlatform("windows")]
        [LibraryImport("kernel32.dll", SetLastError = true)]
        private static partial IntPtr GlobalLock(IntPtr hMem);

        [SupportedOSPlatform("windows")]
        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool GlobalUnlock(IntPtr hMem);
    }
}
