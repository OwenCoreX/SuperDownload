using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;

namespace SuperDownload.ConsoleApp.UI
{
    /// <summary>
    /// Zero-dependency Windows clipboard helper using native Win32 P/Invoke (<c>CF_UNICODETEXT</c>).
    /// 零依赖的 Windows 剪贴板读写助手，使用原生 Win32 P/Invoke（<c>CF_UNICODETEXT</c>）。
    /// </summary>
    public static partial class ClipboardHelper
    {
        private const uint CfUnicodeText = 13;
        private const uint GmemMoveable = 0x0002;

        /// <summary>
        /// Attempts to read Unicode text from the system clipboard. Returns <c>null</c> if unavailable or on non-Windows platforms.
        /// 尝试从系统剪贴板读取 Unicode 文本；若不可用或非 Windows 平台则返回 <c>null</c>。
        /// </summary>
        public static string? TryGetText()
        {
            if (!OperatingSystem.IsWindows())
            {
                return null;
            }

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

        /// <summary>
        /// Attempts to write Unicode text to the system clipboard. Returns <c>false</c> on failure or on non-Windows platforms.
        /// 尝试向系统剪贴板写入 Unicode 文本；若失败或非 Windows 平台则返回 <c>false</c>。
        /// </summary>
        public static bool TrySetText(string text)
        {
            if (!OperatingSystem.IsWindows() || text == null)
            {
                return false;
            }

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
