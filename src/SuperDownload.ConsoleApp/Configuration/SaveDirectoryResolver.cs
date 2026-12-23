using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SuperDownload.ConsoleApp.Configuration
{
    /// <summary>
    /// Resolves the configured saveDirectory value ("download", "user/download", or an absolute path) into a full directory path.
    /// 将配置的 saveDirectory（"download"、"user/download" 或绝对路径）解析为完整的目录路径。
    /// </summary>
    public static partial class SaveDirectoryResolver
    {
        public const string DefaultKeyword = "download";
        public const string UserDownloadsKeyword = "user/download";

        private static readonly Guid FolderIdDownloads = new("374DE290-123F-4565-9164-39C4925E467B");

        /// <summary>
        /// Resolves the target directory path according to ConsoleApp configuration rules.
        /// 根据控制台应用配置规则解析目标保存目录的绝对路径。
        /// </summary>
        public static string Resolve(string? configuredValue, string? baseDirectory = null)
        {
            string appBase = string.IsNullOrWhiteSpace(baseDirectory)
                ? AppContext.BaseDirectory
                : baseDirectory;

            string trimmed = configuredValue?.Trim() ?? string.Empty;

            if (string.IsNullOrEmpty(trimmed) ||
                string.Equals(trimmed, DefaultKeyword, StringComparison.OrdinalIgnoreCase))
            {
                return Path.GetFullPath(Path.Combine(appBase, "Downloads"));
            }

            string normalizedKeyword = trimmed.Replace('\\', '/').TrimEnd('/');
            if (string.Equals(normalizedKeyword, UserDownloadsKeyword, StringComparison.OrdinalIgnoreCase))
            {
                return GetUserDownloadsDirectory();
            }

            if (trimmed == "~" || trimmed.StartsWith("~/", StringComparison.Ordinal) || trimmed.StartsWith("~\\", StringComparison.Ordinal))
            {
                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!string.IsNullOrWhiteSpace(userProfile))
                {
                    string relative = trimmed.Length > 2 ? trimmed[2..] : string.Empty;
                    return Path.GetFullPath(string.IsNullOrEmpty(relative) ? userProfile : Path.Combine(userProfile, relative));
                }
            }

            if (Path.IsPathFullyQualified(trimmed) || Path.IsPathRooted(trimmed))
            {
                return Path.GetFullPath(trimmed);
            }

            return Path.GetFullPath(Path.Combine(appBase, trimmed));
        }

        /// <summary>
        /// Resolves a unique file path in the target directory by appending (1), (2), ... if a file with the same name already exists.
        /// 若目标目录中已存在同名文件，则自动在文件名后追加 (1)、(2)... 以生成不重复的文件路径。
        /// </summary>
        public static (string UniqueFileName, string UniqueFullPath, bool WasRenamed) ResolveUniqueFilePath(
            string directoryPath,
            string fileName)
        {
            string fullDirectory = Path.GetFullPath(directoryPath);
            string candidatePath = Path.Combine(fullDirectory, fileName);

            if (!FileOrPartialExists(candidatePath))
            {
                return (fileName, candidatePath, WasRenamed: false);
            }

            string baseName = Path.GetFileNameWithoutExtension(fileName);
            string extension = Path.GetExtension(fileName);

            int suffix = 1;
            while (true)
            {
                string nextFileName = $"{baseName}({suffix}){extension}";
                string nextPath = Path.Combine(fullDirectory, nextFileName);
                if (!FileOrPartialExists(nextPath))
                {
                    return (nextFileName, nextPath, WasRenamed: true);
                }

                suffix++;
            }
        }

        private static bool FileOrPartialExists(string finalPath)
        {
            return File.Exists(finalPath) ||
                   File.Exists($"{finalPath}.superdownload.downloading") ||
                   File.Exists($"{finalPath}.superdownload.downloading.json");
        }

        private static string GetUserDownloadsDirectory()
        {
            if (OperatingSystem.IsWindows())
            {
                IntPtr pathPtr = IntPtr.Zero;
                try
                {
                    int hr = SHGetKnownFolderPath(FolderIdDownloads, 0, IntPtr.Zero, out pathPtr);
                    if (hr == 0 && pathPtr != IntPtr.Zero)
                    {
                        string? knownPath = Marshal.PtrToStringUni(pathPtr);
                        if (!string.IsNullOrWhiteSpace(knownPath))
                        {
                            return Path.GetFullPath(knownPath);
                        }
                    }
                }
                catch
                {
                    // Fall back to UserProfile\Downloads below.
                    // 失败时回退至 UserProfile\Downloads。
                }
                finally
                {
                    if (pathPtr != IntPtr.Zero)
                    {
                        Marshal.FreeCoTaskMem(pathPtr);
                    }
                }
            }

            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            if (OperatingSystem.IsLinux())
            {
                string? xdgDownloads = TryGetLinuxXdgDownloadsDirectory(userProfile);
                if (!string.IsNullOrWhiteSpace(xdgDownloads))
                {
                    return xdgDownloads;
                }
            }

            return Path.GetFullPath(Path.Combine(userProfile, "Downloads"));
        }

        private static string? TryGetLinuxXdgDownloadsDirectory(string userProfile)
        {
            try
            {
                string configHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") ?? string.Empty;
                if (string.IsNullOrWhiteSpace(configHome) && !string.IsNullOrWhiteSpace(userProfile))
                {
                    configHome = Path.Combine(userProfile, ".config");
                }

                if (string.IsNullOrWhiteSpace(configHome))
                {
                    return null;
                }

                string userDirsFile = Path.Combine(configHome, "user-dirs.dirs");
                if (!File.Exists(userDirsFile))
                {
                    return null;
                }

                foreach (string rawLine in File.ReadLines(userDirsFile))
                {
                    string line = rawLine.Trim();
                    if (!line.StartsWith("XDG_DOWNLOAD_DIR=", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    string value = line["XDG_DOWNLOAD_DIR=".Length..].Trim().Trim('"');
                    if (string.IsNullOrWhiteSpace(value))
                    {
                        return null;
                    }

                    if (value.StartsWith("$HOME/", StringComparison.Ordinal) || value == "$HOME")
                    {
                        string suffix = value.Length > "$HOME/".Length ? value["$HOME/".Length..] : string.Empty;
                        value = string.IsNullOrEmpty(suffix) ? userProfile : Path.Combine(userProfile, suffix);
                    }

                    return Path.GetFullPath(value);
                }
            }
            catch
            {
                // Ignore XDG parse errors and fall back to ~/Downloads.
            }

            return null;
        }

        [SupportedOSPlatform("windows")]
        [LibraryImport("shell32.dll")]
        private static partial int SHGetKnownFolderPath(
            in Guid rfid,
            uint dwFlags,
            IntPtr hToken,
            out IntPtr ppszPath);
    }
}
