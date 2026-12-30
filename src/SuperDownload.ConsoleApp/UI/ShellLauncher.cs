using System;
using System.Diagnostics;
using System.IO;

namespace SuperDownload.ConsoleApp.UI
{
    /// <summary>
    /// Safe shell launcher for opening files and folders without leaking child GUI/Electron
    /// process stdout/stderr into the active console TUI.
    /// 安全的系统外壳启动器，用于打开文件与目录，同时避免子 GUI/Electron 进程（如 VS Code）将日志泄漏到控制台界面。
    /// </summary>
    public static class ShellLauncher
    {
        /// <summary>
        /// Opens a file using the OS default handler. On Windows, delegates through <c>explorer.exe</c>
        /// with <c>UseShellExecute = false, CreateNoWindow = true</c> so desktop GUI/Electron apps
        /// never inherit or attach to the console handle.
        /// 使用系统默认程序打开文件；在 Windows 上通过 <c>explorer.exe</c> 委派启动，避免 GUI/Electron 应用继承控制台句柄并输出日志。
        /// </summary>
        public static bool OpenFile(string? filePath, bool fallbackToNotepadOnWindows, out string? error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(filePath))
            {
                error = "Path is empty.";
                return false;
            }

            try
            {
                string fullPath = Path.GetFullPath(filePath);
                if (!File.Exists(fullPath))
                {
                    error = $"File not found: {fullPath}";
                    return false;
                }

                if (OperatingSystem.IsWindows())
                {
                    try
                    {
                        StartDetachedWindows("explorer.exe", $"\"{fullPath}\"");
                        return true;
                    }
                    catch when (fallbackToNotepadOnWindows)
                    {
                        StartDetachedWindows("notepad.exe", $"\"{fullPath}\"");
                        return true;
                    }
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = fullPath,
                    UseShellExecute = true
                });
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Opens a folder in the OS file manager. Creates the directory first if <paramref name="createIfMissing"/> is true.
        /// 在系统文件管理器中打开目录；当 <paramref name="createIfMissing"/> 为 true 时自动创建不存在的目录。
        /// </summary>
        public static bool OpenFolder(string? folderPath, bool createIfMissing, out string? error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(folderPath))
            {
                error = "Directory path is empty.";
                return false;
            }

            try
            {
                string fullPath = Path.GetFullPath(folderPath);
                if (createIfMissing && !Directory.Exists(fullPath))
                {
                    Directory.CreateDirectory(fullPath);
                }

                if (!Directory.Exists(fullPath))
                {
                    error = $"Directory not found: {fullPath}";
                    return false;
                }

                if (OperatingSystem.IsWindows())
                {
                    StartDetachedWindows("explorer.exe", $"\"{fullPath}\"");
                    return true;
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = fullPath,
                    UseShellExecute = true
                });
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Opens the containing folder and selects the file in Windows Explorer (or opens the folder if the file is missing or on non-Windows).
        /// 打开所在目录并在 Windows 资源管理器中选中该文件（若文件不存在或非 Windows 平台则直接打开目录）。
        /// </summary>
        public static bool OpenFolderAndSelectFile(string? filePath, string? fallbackFolderPath = null)
        {
            try
            {
                string? fullFilePath = string.IsNullOrWhiteSpace(filePath) ? null : Path.GetFullPath(filePath);
                string? fullFolderPath = !string.IsNullOrWhiteSpace(fallbackFolderPath)
                    ? Path.GetFullPath(fallbackFolderPath)
                    : (!string.IsNullOrWhiteSpace(fullFilePath) ? Path.GetDirectoryName(fullFilePath) : null);

                if (OperatingSystem.IsWindows())
                {
                    if (!string.IsNullOrWhiteSpace(fullFilePath) && File.Exists(fullFilePath))
                    {
                        StartDetachedWindows("explorer.exe", $"/select,\"{fullFilePath}\"");
                        return true;
                    }

                    if (!string.IsNullOrWhiteSpace(fullFolderPath) && Directory.Exists(fullFolderPath))
                    {
                        StartDetachedWindows("explorer.exe", $"\"{fullFolderPath}\"");
                        return true;
                    }

                    return false;
                }

                if (!string.IsNullOrWhiteSpace(fullFolderPath) && Directory.Exists(fullFolderPath))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = fullFolderPath,
                        UseShellExecute = true
                    });
                    return true;
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Opens an HTTP/HTTPS URL in the system default web browser without leaking GUI process output to the console.
        /// 使用系统默认浏览器打开 HTTP/HTTPS 链接，同时避免浏览器进程向控制台输出日志。
        /// </summary>
        public static bool OpenUrl(string? url, out string? error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(url))
            {
                error = "URL is empty.";
                return false;
            }

            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                error = "Only http:// and https:// URLs are supported.";
                return false;
            }

            try
            {
                if (OperatingSystem.IsWindows())
                {
                    StartDetachedWindows("explorer.exe", $"\"{uri.AbsoluteUri}\"");
                    return true;
                }

                if (OperatingSystem.IsMacOS())
                {
                    StartDetachedUnix("open", uri.AbsoluteUri);
                    return true;
                }

                if (OperatingSystem.IsLinux())
                {
                    StartDetachedUnix("xdg-open", uri.AbsoluteUri);
                    return true;
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = uri.AbsoluteUri,
                    UseShellExecute = true
                });
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static void StartDetachedWindows(string executable, string arguments)
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = executable,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true
            });
        }

        private static void StartDetachedUnix(string executable, string argument)
        {
            var psi = new ProcessStartInfo
            {
                FileName = executable,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(argument);
            Process.Start(psi);
        }
    }
}
