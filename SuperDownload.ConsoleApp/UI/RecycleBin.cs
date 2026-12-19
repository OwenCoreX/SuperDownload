using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace SuperDownload.ConsoleApp.UI
{
    /// <summary>
    /// Cross-platform helper that moves files to the OS Recycle Bin on Windows via <c>SHFileOperationW</c>,
    /// and falls back to <see cref="File.Delete(string)"/> on non-Windows platforms.
    /// 跨平台回收站工具：在 Windows 上通过 <c>SHFileOperationW</c> 将文件移入回收站，非 Windows 平台回退为直接删除。
    /// </summary>
    public static partial class RecycleBin
    {
        private const uint FoDelete = 0x0003;
        private const ushort FofSilent = 0x0004;
        private const ushort FofNoConfirmation = 0x0010;
        private const ushort FofAllowUndo = 0x0040;
        private const ushort FofNoErrorUI = 0x0400;

        /// <summary>
        /// Attempts to move <paramref name="filePath"/> to the Recycle Bin (Windows) or delete it (non-Windows).
        /// 尝试将指定文件移入回收站（Windows）或删除（非 Windows）。
        /// </summary>
        public static bool TryMoveToRecycleBin(string filePath, out string? errorMessage)
        {
            errorMessage = null;

            if (string.IsNullOrWhiteSpace(filePath))
            {
                errorMessage = "File path is empty.";
                return false;
            }

            try
            {
                string fullPath = Path.GetFullPath(filePath);
                if (!File.Exists(fullPath))
                {
                    errorMessage = $"File does not exist: {fullPath}";
                    return false;
                }

                if (!OperatingSystem.IsWindows())
                {
                    File.Delete(fullPath);
                    return true;
                }

                return TryMoveToWindowsRecycleBin(fullPath, out errorMessage);
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                return false;
            }
        }

        [SupportedOSPlatform("windows")]
        private static bool TryMoveToWindowsRecycleBin(string fullPath, out string? errorMessage)
        {
            errorMessage = null;

            // SHFileOperationW requires pFrom to be double-null-terminated UTF-16.
            // SHFileOperationW 要求 pFrom 为双空字符结尾的 UTF-16 字符串。
            byte[] pathBytes = Encoding.Unicode.GetBytes(fullPath + "\0\0");
            IntPtr pFrom = Marshal.AllocHGlobal(pathBytes.Length);

            try
            {
                Marshal.Copy(pathBytes, 0, pFrom, pathBytes.Length);

                const ushort flags = FofAllowUndo | FofNoConfirmation | FofSilent | FofNoErrorUI;

                int result;
                bool aborted;

                if (IntPtr.Size == 4)
                {
                    var op32 = new ShFileOpStruct32
                    {
                        hwnd = IntPtr.Zero,
                        wFunc = FoDelete,
                        pFrom = pFrom,
                        pTo = IntPtr.Zero,
                        fFlags = flags,
                        fAnyOperationsAborted = 0,
                        hNameMappings = IntPtr.Zero,
                        lpszProgressTitle = IntPtr.Zero
                    };

                    result = SHFileOperation32(ref op32);
                    aborted = op32.fAnyOperationsAborted != 0;
                }
                else
                {
                    var op64 = new ShFileOpStruct64
                    {
                        hwnd = IntPtr.Zero,
                        wFunc = FoDelete,
                        pFrom = pFrom,
                        pTo = IntPtr.Zero,
                        fFlags = flags,
                        fAnyOperationsAborted = 0,
                        hNameMappings = IntPtr.Zero,
                        lpszProgressTitle = IntPtr.Zero
                    };

                    result = SHFileOperation64(ref op64);
                    aborted = op64.fAnyOperationsAborted != 0;
                }

                if (result != 0)
                {
                    errorMessage = $"SHFileOperationW failed with error code 0x{result:X} ({result}).";
                    return false;
                }

                if (aborted)
                {
                    errorMessage = "Recycle Bin operation was aborted.";
                    return false;
                }

                return true;
            }
            finally
            {
                Marshal.FreeHGlobal(pFrom);
            }
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1, CharSet = CharSet.Unicode)]
        private struct ShFileOpStruct32
        {
            public IntPtr hwnd;
            public uint wFunc;
            public IntPtr pFrom;
            public IntPtr pTo;
            public ushort fFlags;
            public int fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public IntPtr lpszProgressTitle;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ShFileOpStruct64
        {
            public IntPtr hwnd;
            public uint wFunc;
            public IntPtr pFrom;
            public IntPtr pTo;
            public ushort fFlags;
            public int fAnyOperationsAborted;
            public IntPtr hNameMappings;
            public IntPtr lpszProgressTitle;
        }

        [SupportedOSPlatform("windows")]
        [LibraryImport("shell32.dll", EntryPoint = "SHFileOperationW")]
        private static partial int SHFileOperation32(ref ShFileOpStruct32 fileOp);

        [SupportedOSPlatform("windows")]
        [LibraryImport("shell32.dll", EntryPoint = "SHFileOperationW")]
        private static partial int SHFileOperation64(ref ShFileOpStruct64 fileOp);
    }
}
