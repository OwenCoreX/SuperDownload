using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;

namespace SuperDownload.ConsoleApp.UI
{
    /// <summary>
    /// Outcome status of a native OS folder picker dialog invocation.
    /// 系统原生文件夹选择对话框的调用结果状态。
    /// </summary>
    public enum FolderPickerStatus
    {
        Selected,
        Cancelled,
        Unavailable,
        Failed
    }

    /// <summary>
    /// Result returned by <see cref="FolderPicker.PickFolder"/>.
    /// <see cref="FolderPicker.PickFolder"/> 返回的文件夹选择结果。
    /// </summary>
    public readonly record struct FolderPickerResult(
        FolderPickerStatus Status,
        string? SelectedPath = null,
        string? ErrorMessage = null);

    /// <summary>
    /// Cross-platform native folder picker supporting Windows (<c>IFileOpenDialog</c> COM),
    /// macOS (<c>osascript</c>), and Linux (<c>zenity</c> / <c>kdialog</c> / <c>yad</c> / <c>qarma</c>).
    /// 跨平台原生文件夹选择器，适配 Windows（<c>IFileOpenDialog</c> COM）、macOS（<c>osascript</c>）与 Linux（<c>zenity</c> / <c>kdialog</c> / <c>yad</c> / <c>qarma</c>）。
    /// </summary>
    public static partial class FolderPicker
    {
        /// <summary>
        /// Opens the operating system's native folder selection dialog.
        /// 打开当前操作系统的原生文件夹选择窗口。
        /// </summary>
        public static FolderPickerResult PickFolder(string? initialDirectory = null, string? title = null)
        {
            string? resolvedInitial = ResolveExistingDirectory(initialDirectory);
            string effectiveTitle = string.IsNullOrWhiteSpace(title)
                ? "Select Destination Folder"
                : title.Trim();

            if (OperatingSystem.IsWindows())
            {
                return PickFolderWindows(resolvedInitial, effectiveTitle);
            }

            if (OperatingSystem.IsMacOS())
            {
                return PickFolderMacOS(resolvedInitial, effectiveTitle);
            }

            if (OperatingSystem.IsLinux())
            {
                return PickFolderLinux(resolvedInitial, effectiveTitle);
            }

            return new FolderPickerResult(
                FolderPickerStatus.Unavailable,
                ErrorMessage: "Native folder picker is not supported on this operating system.");
        }

        private static string? ResolveExistingDirectory(string? candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                return null;
            }

            try
            {
                string full = Path.GetFullPath(candidate.Trim());
                if (Directory.Exists(full))
                {
                    return full;
                }

                string? parent = Path.GetDirectoryName(full);
                if (!string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent))
                {
                    return parent;
                }
            }
            catch
            {
                // Ignore invalid initial path; let OS dialog use its default location.
            }

            return null;
        }

        private static string NormalizePickedPath(string rawPath)
        {
            string trimmed = rawPath.Trim();
            if (trimmed.Length == 0)
            {
                return trimmed;
            }

            try
            {
                string full = Path.GetFullPath(trimmed);
                string? root = Path.GetPathRoot(full);
                if (!string.Equals(full, root, StringComparison.Ordinal))
                {
                    full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                }

                return full;
            }
            catch
            {
                return trimmed;
            }
        }

        #region Windows (Native COM IFileOpenDialog)

        private const uint CoinitApartmentThreaded = 0x2;
        private const uint CoinitDisableOle1Dde = 0x4;
        private const uint ClsctxInprocServer = 0x1;

        private const uint FosPickFolders = 0x00000020;
        private const uint FosForceFileSystem = 0x00000040;
        private const uint FosPathMustExist = 0x00000800;

        private const uint SigdnFileSysPath = 0x80058000;
        private const int HResultErrorCancelled = unchecked((int)0x800704C7);
        private const int RpcEChangedMode = unchecked((int)0x80010106);

        private static readonly IntPtr DpiAwarenessContextPerMonitorAware = new(-3);
        private static readonly IntPtr DpiAwarenessContextPerMonitorAwareV2 = new(-4);

        private static readonly Guid ClsidFileOpenDialog = new("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7");
        private static readonly Guid IidIFileOpenDialog = new("d57c7288-d4ad-4768-be02-9d969532d960");
        private static readonly Guid IidIShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

        [SupportedOSPlatform("windows")]
        private static FolderPickerResult PickFolderWindows(string? initialDirectory, string title)
        {
            FolderPickerResult result = new(FolderPickerStatus.Failed, ErrorMessage: "Dialog did not complete.");

            var staThread = new Thread(() =>
            {
                result = PickFolderWindowsSta(initialDirectory, title);
            })
            {
                IsBackground = true,
                Name = "SuperDownload.FolderPicker.STA"
            };

            staThread.SetApartmentState(ApartmentState.STA);
            staThread.Start();
            staThread.Join();

            return result;
        }

        [SupportedOSPlatform("windows")]
        private static unsafe FolderPickerResult PickFolderWindowsSta(string? initialDirectory, string title)
        {
            // Ensure Per-Monitor V2 DPI awareness before initializing COM / creating IFileOpenDialog
            // so the dialog renders at native 4K/HiDPI resolution instead of bitmap-stretched 96 DPI.
            // 在初始化 COM 与创建 IFileOpenDialog 前启用 Per-Monitor V2 DPI 感知，
            // 避免在高分屏（如 4K）上被系统以 96 DPI 位图拉伸导致模糊。
            TryEnableProcessDpiAwareness();
            IntPtr previousDpiContext = TrySetThreadPerMonitorV2DpiContext();

            int coInitHr = CoInitializeEx(IntPtr.Zero, CoinitApartmentThreaded | CoinitDisableOle1Dde);
            bool shouldUninitialize = coInitHr >= 0;
            if (coInitHr < 0 && coInitHr != RpcEChangedMode)
            {
                TryRestoreThreadDpiContext(previousDpiContext);
                return new FolderPickerResult(
                    FolderPickerStatus.Failed,
                    ErrorMessage: $"CoInitializeEx failed (0x{coInitHr:X8}).");
            }

            IntPtr dialogPtr = IntPtr.Zero;
            IntPtr initialItemPtr = IntPtr.Zero;
            IntPtr resultItemPtr = IntPtr.Zero;
            IntPtr pszFilePath = IntPtr.Zero;

            try
            {
                Guid clsid = ClsidFileOpenDialog;
                Guid iid = IidIFileOpenDialog;
                int hr = CoCreateInstance(in clsid, IntPtr.Zero, ClsctxInprocServer, in iid, out dialogPtr);
                if (hr < 0 || dialogPtr == IntPtr.Zero)
                {
                    return new FolderPickerResult(
                        FolderPickerStatus.Failed,
                        ErrorMessage: $"CoCreateInstance(FileOpenDialog) failed (0x{hr:X8}).");
                }

                void** vtbl = *(void***)dialogPtr;

                // IFileDialog::GetOptions (slot 10)
                var getOptions = (delegate* unmanaged[Stdcall]<IntPtr, out uint, int>)vtbl[10];
                hr = getOptions(dialogPtr, out uint options);
                if (hr < 0)
                {
                    return new FolderPickerResult(
                        FolderPickerStatus.Failed,
                        ErrorMessage: $"IFileDialog::GetOptions failed (0x{hr:X8}).");
                }

                // IFileDialog::SetOptions (slot 9)
                var setOptions = (delegate* unmanaged[Stdcall]<IntPtr, uint, int>)vtbl[9];
                hr = setOptions(dialogPtr, options | FosPickFolders | FosForceFileSystem | FosPathMustExist);
                if (hr < 0)
                {
                    return new FolderPickerResult(
                        FolderPickerStatus.Failed,
                        ErrorMessage: $"IFileDialog::SetOptions failed (0x{hr:X8}).");
                }

                // IFileDialog::SetTitle (slot 17)
                fixed (char* pTitle = title)
                {
                    var setTitle = (delegate* unmanaged[Stdcall]<IntPtr, char*, int>)vtbl[17];
                    setTitle(dialogPtr, pTitle);
                }

                // IFileDialog::SetFolder (slot 12) / SetDefaultFolder (slot 11)
                if (!string.IsNullOrWhiteSpace(initialDirectory))
                {
                    Guid shellItemIid = IidIShellItem;
                    int itemHr = SHCreateItemFromParsingName(initialDirectory, IntPtr.Zero, in shellItemIid, out initialItemPtr);
                    if (itemHr >= 0 && initialItemPtr != IntPtr.Zero)
                    {
                        var setFolder = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)vtbl[12];
                        setFolder(dialogPtr, initialItemPtr);
                    }
                }

                // IModalWindow::Show (slot 3)
                IntPtr ownerHwnd = GetForegroundWindow();
                var show = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)vtbl[3];
                hr = show(dialogPtr, ownerHwnd);
                if (hr == HResultErrorCancelled)
                {
                    return new FolderPickerResult(FolderPickerStatus.Cancelled);
                }

                if (hr < 0)
                {
                    return new FolderPickerResult(
                        FolderPickerStatus.Failed,
                        ErrorMessage: $"IFileOpenDialog::Show failed (0x{hr:X8}).");
                }

                // IFileDialog::GetResult (slot 20)
                var getResult = (delegate* unmanaged[Stdcall]<IntPtr, out IntPtr, int>)vtbl[20];
                hr = getResult(dialogPtr, out resultItemPtr);
                if (hr < 0 || resultItemPtr == IntPtr.Zero)
                {
                    return new FolderPickerResult(
                        FolderPickerStatus.Failed,
                        ErrorMessage: $"IFileDialog::GetResult failed (0x{hr:X8}).");
                }

                // IShellItem::GetDisplayName (slot 5)
                void** itemVtbl = *(void***)resultItemPtr;
                var getDisplayName = (delegate* unmanaged[Stdcall]<IntPtr, uint, out IntPtr, int>)itemVtbl[5];
                hr = getDisplayName(resultItemPtr, SigdnFileSysPath, out pszFilePath);
                if (hr < 0 || pszFilePath == IntPtr.Zero)
                {
                    return new FolderPickerResult(
                        FolderPickerStatus.Failed,
                        ErrorMessage: $"IShellItem::GetDisplayName failed (0x{hr:X8}).");
                }

                string? rawPath = Marshal.PtrToStringUni(pszFilePath);
                if (string.IsNullOrWhiteSpace(rawPath))
                {
                    return new FolderPickerResult(FolderPickerStatus.Cancelled);
                }

                return new FolderPickerResult(FolderPickerStatus.Selected, SelectedPath: NormalizePickedPath(rawPath));
            }
            catch (Exception ex)
            {
                return new FolderPickerResult(FolderPickerStatus.Failed, ErrorMessage: ex.Message);
            }
            finally
            {
                if (pszFilePath != IntPtr.Zero)
                {
                    CoTaskMemFree(pszFilePath);
                }

                ComRelease(resultItemPtr);
                ComRelease(initialItemPtr);
                ComRelease(dialogPtr);

                if (shouldUninitialize)
                {
                    CoUninitialize();
                }

                TryRestoreThreadDpiContext(previousDpiContext);
            }
        }

        [SupportedOSPlatform("windows")]
        private static void TryEnableProcessDpiAwareness()
        {
            try
            {
                if (!SetProcessDpiAwarenessContext(DpiAwarenessContextPerMonitorAwareV2))
                {
                    SetProcessDpiAwarenessContext(DpiAwarenessContextPerMonitorAware);
                }
            }
            catch
            {
                // Ignore on older Windows versions or if already set by manifest.
            }
        }

        [SupportedOSPlatform("windows")]
        private static IntPtr TrySetThreadPerMonitorV2DpiContext()
        {
            try
            {
                IntPtr prev = SetThreadDpiAwarenessContext(DpiAwarenessContextPerMonitorAwareV2);
                if (prev != IntPtr.Zero)
                {
                    return prev;
                }

                return SetThreadDpiAwarenessContext(DpiAwarenessContextPerMonitorAware);
            }
            catch
            {
                return IntPtr.Zero;
            }
        }

        [SupportedOSPlatform("windows")]
        private static void TryRestoreThreadDpiContext(IntPtr previousContext)
        {
            if (previousContext == IntPtr.Zero)
            {
                return;
            }

            try
            {
                SetThreadDpiAwarenessContext(previousContext);
            }
            catch
            {
                // Ignore restore failures.
            }
        }

        [SupportedOSPlatform("windows")]
        private static unsafe void ComRelease(IntPtr comPtr)
        {
            if (comPtr == IntPtr.Zero)
            {
                return;
            }

            try
            {
                void** vtbl = *(void***)comPtr;
                var release = (delegate* unmanaged[Stdcall]<IntPtr, uint>)vtbl[2];
                release(comPtr);
            }
            catch
            {
                // Ignore COM cleanup errors.
            }
        }

        [SupportedOSPlatform("windows")]
        [LibraryImport("ole32.dll")]
        private static partial int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

        [SupportedOSPlatform("windows")]
        [LibraryImport("ole32.dll")]
        private static partial void CoUninitialize();

        [SupportedOSPlatform("windows")]
        [LibraryImport("ole32.dll")]
        private static partial int CoCreateInstance(
            in Guid rclsid,
            IntPtr pUnkOuter,
            uint dwClsContext,
            in Guid riid,
            out IntPtr ppv);

        [SupportedOSPlatform("windows")]
        [LibraryImport("ole32.dll")]
        private static partial void CoTaskMemFree(IntPtr pv);

        [SupportedOSPlatform("windows")]
        [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
        private static partial int SHCreateItemFromParsingName(
            string pszPath,
            IntPtr pbc,
            in Guid riid,
            out IntPtr ppv);

        [SupportedOSPlatform("windows")]
        [LibraryImport("user32.dll")]
        private static partial IntPtr GetForegroundWindow();

        [SupportedOSPlatform("windows")]
        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool SetProcessDpiAwarenessContext(IntPtr value);

        [SupportedOSPlatform("windows")]
        [LibraryImport("user32.dll")]
        private static partial IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

        #endregion

        #region macOS (osascript AppleScript)

        [SupportedOSPlatform("macos")]
        private static FolderPickerResult PickFolderMacOS(string? initialDirectory, string title)
        {
            string escapedTitle = EscapeAppleScriptString(title);
            string script = !string.IsNullOrWhiteSpace(initialDirectory)
                ? $"POSIX path of (choose folder with prompt \"{escapedTitle}\" default location (POSIX file \"{EscapeAppleScriptString(initialDirectory)}\"))"
                : $"POSIX path of (choose folder with prompt \"{escapedTitle}\")";

            if (!TryRunProcess("/usr/bin/osascript", ["-e", script], out int exitCode, out string stdout, out string stderr, out string? startError))
            {
                // Fallback to PATH lookup if /usr/bin/osascript failed.
                if (!TryRunProcess("osascript", ["-e", script], out exitCode, out stdout, out stderr, out startError))
                {
                    return new FolderPickerResult(
                        FolderPickerStatus.Unavailable,
                        ErrorMessage: startError ?? "osascript is not available.");
                }
            }

            if (exitCode == 0)
            {
                string picked = stdout.Trim();
                if (string.IsNullOrWhiteSpace(picked))
                {
                    return new FolderPickerResult(FolderPickerStatus.Cancelled);
                }

                return new FolderPickerResult(FolderPickerStatus.Selected, SelectedPath: NormalizePickedPath(picked));
            }

            if (stderr.Contains("-128", StringComparison.Ordinal) ||
                stderr.Contains("User canceled", StringComparison.OrdinalIgnoreCase) ||
                stderr.Contains("User cancelled", StringComparison.OrdinalIgnoreCase))
            {
                return new FolderPickerResult(FolderPickerStatus.Cancelled);
            }

            return new FolderPickerResult(
                FolderPickerStatus.Failed,
                ErrorMessage: string.IsNullOrWhiteSpace(stderr)
                    ? $"osascript exited with code {exitCode}."
                    : stderr.Trim());
        }

        private static string EscapeAppleScriptString(string value)
        {
            return value
                .Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("\"", "\\\"", StringComparison.Ordinal)
                .Replace("\r", " ", StringComparison.Ordinal)
                .Replace("\n", " ", StringComparison.Ordinal);
        }

        #endregion

        #region Linux (zenity / kdialog / yad / qarma)

        [SupportedOSPlatform("linux")]
        private static FolderPickerResult PickFolderLinux(string? initialDirectory, string title)
        {
            bool hasDisplay =
                !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")) ||
                !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));

            if (!hasDisplay)
            {
                return new FolderPickerResult(
                    FolderPickerStatus.Unavailable,
                    ErrorMessage: "No graphical display session (DISPLAY/WAYLAND_DISPLAY not set).");
            }

            string initialWithSlash = !string.IsNullOrWhiteSpace(initialDirectory)
                ? initialDirectory.TrimEnd('/') + "/"
                : string.Empty;

            // 1. zenity (GNOME / GTK)
            var zenityArgs = new List<string>
            {
                "--file-selection",
                "--directory",
                $"--title={title}"
            };
            if (!string.IsNullOrEmpty(initialWithSlash))
            {
                zenityArgs.Add($"--filename={initialWithSlash}");
            }

            if (TryRunLinuxPicker("zenity", zenityArgs, out FolderPickerResult zenityResult))
            {
                return zenityResult;
            }

            // 2. kdialog (KDE Plasma)
            string kdialogStart = !string.IsNullOrWhiteSpace(initialDirectory)
                ? initialDirectory
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var kdialogArgs = new List<string>
            {
                "--getexistingdirectory",
                kdialogStart,
                "--title",
                title
            };

            if (TryRunLinuxPicker("kdialog", kdialogArgs, out FolderPickerResult kdialogResult))
            {
                return kdialogResult;
            }

            // 3. yad (GTK lightweight)
            var yadArgs = new List<string>
            {
                "--file",
                "--directory",
                $"--title={title}"
            };
            if (!string.IsNullOrEmpty(initialWithSlash))
            {
                yadArgs.Add($"--filename={initialWithSlash}");
            }

            if (TryRunLinuxPicker("yad", yadArgs, out FolderPickerResult yadResult))
            {
                return yadResult;
            }

            // 4. qarma (Qt zenity clone)
            var qarmaArgs = new List<string>
            {
                "--file-selection",
                "--directory",
                $"--title={title}"
            };
            if (!string.IsNullOrEmpty(initialWithSlash))
            {
                qarmaArgs.Add($"--filename={initialWithSlash}");
            }

            if (TryRunLinuxPicker("qarma", qarmaArgs, out FolderPickerResult qarmaResult))
            {
                return qarmaResult;
            }

            return new FolderPickerResult(
                FolderPickerStatus.Unavailable,
                ErrorMessage: "No supported Linux folder dialog found (install zenity, kdialog, yad, or qarma).");
        }

        [SupportedOSPlatform("linux")]
        private static bool TryRunLinuxPicker(
            string executable,
            IReadOnlyList<string> args,
            out FolderPickerResult result)
        {
            if (!TryRunProcess(executable, args, out int exitCode, out string stdout, out string stderr, out _))
            {
                result = default;
                return false;
            }

            if (exitCode == 0)
            {
                string picked = stdout.Trim();
                if (string.IsNullOrWhiteSpace(picked))
                {
                    result = new FolderPickerResult(FolderPickerStatus.Cancelled);
                    return true;
                }

                // Some GTK/Qt dialogs may return multiple lines if misconfigured; take the first non-empty line.
                int newlineIdx = picked.IndexOfAny(['\r', '\n']);
                if (newlineIdx >= 0)
                {
                    picked = picked[..newlineIdx].Trim();
                }

                result = new FolderPickerResult(FolderPickerStatus.Selected, SelectedPath: NormalizePickedPath(picked));
                return true;
            }

            // Standard cancel codes: 1 (zenity/kdialog/yad/qarma), 252 (yad Esc/close)
            if (exitCode is 1 or 252)
            {
                result = new FolderPickerResult(FolderPickerStatus.Cancelled);
                return true;
            }

            result = new FolderPickerResult(
                FolderPickerStatus.Failed,
                ErrorMessage: string.IsNullOrWhiteSpace(stderr)
                    ? $"{executable} exited with code {exitCode}."
                    : stderr.Trim());
            return true;
        }

        #endregion

        private static bool TryRunProcess(
            string fileName,
            IReadOnlyList<string> arguments,
            out int exitCode,
            out string stdout,
            out string stderr,
            out string? startError)
        {
            exitCode = -1;
            stdout = string.Empty;
            stderr = string.Empty;
            startError = null;

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = fileName,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                for (int i = 0; i < arguments.Count; i++)
                {
                    psi.ArgumentList.Add(arguments[i]);
                }

                using Process? process = Process.Start(psi);
                if (process == null)
                {
                    startError = $"Failed to start {fileName}.";
                    return false;
                }

                // Read both streams to avoid deadlocks when stderr has GTK warnings.
                string outText = string.Empty;
                string errText = string.Empty;
                var errThread = new Thread(() =>
                {
                    try { errText = process.StandardError.ReadToEnd(); } catch { }
                })
                {
                    IsBackground = true
                };
                errThread.Start();

                try { outText = process.StandardOutput.ReadToEnd(); } catch { }
                process.WaitForExit();
                errThread.Join(2000);

                exitCode = process.ExitCode;
                stdout = outText;
                stderr = errText;
                return true;
            }
            catch (Win32Exception ex)
            {
                startError = ex.Message;
                return false;
            }
            catch (Exception ex)
            {
                startError = ex.Message;
                return false;
            }
        }
    }
}
