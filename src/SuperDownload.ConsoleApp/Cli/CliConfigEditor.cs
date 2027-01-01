using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.ConsoleApp.UI;

namespace SuperDownload.ConsoleApp.Cli
{
    /// <summary>
    /// Cross-platform editor launcher for <c>config edit</c>, supporting GUI desktops as well as
    /// headless/SSH environments via <c>$VISUAL</c>, <c>$EDITOR</c>, and <c>nano</c>/<c>vi</c> fallbacks.
    /// <c>config edit</c> 的跨平台编辑器启动器，支持桌面 GUI 环境及无图形界面的 SSH/终端环境
    /// （按 <c>$VISUAL</c> → <c>$EDITOR</c> → <c>nano</c>/<c>vi</c> 顺序探测）。
    /// </summary>
    internal static class CliConfigEditor
    {
        public static (bool Success, int ExitCode, string? Error) OpenInEditor(
            string filePath,
            ConsoleStrings strings,
            Func<string, string?>? envVarGetter = null,
            Func<string, string?>? executableResolver = null,
            Func<string, bool, (bool Success, string? Error)>? guiOpener = null)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return (false, AppExitCodes.FileSystemOrPermissionError, strings.CliEditorFileNotFound(filePath));
            }

            envVarGetter ??= Environment.GetEnvironmentVariable;
            executableResolver ??= FindExecutableOnPath;
            guiOpener ??= static (path, fallbackToNotepad) =>
            {
                bool ok = ShellLauncher.OpenFile(path, fallbackToNotepadOnWindows: fallbackToNotepad, out string? error);
                return (ok, error);
            };

            // 1. Honor $VISUAL and $EDITOR across all platforms when set.
            string? envEditor = envVarGetter("VISUAL");
            if (string.IsNullOrWhiteSpace(envEditor))
            {
                envEditor = envVarGetter("EDITOR");
            }

            if (!string.IsNullOrWhiteSpace(envEditor))
            {
                if (TryLaunchConfiguredEditor(envEditor, filePath, executableResolver, out string? envError))
                {
                    return (true, AppExitCodes.Success, null);
                }

                return (false, AppExitCodes.FileSystemOrPermissionError, envError ?? strings.CliConfigNoEditorFound);
            }

            // 2. Windows default: detached explorer.exe / notepad.exe fallback.
            if (OperatingSystem.IsWindows())
            {
                (bool opened, string? winError) = guiOpener(filePath, true);
                if (opened)
                {
                    return (true, AppExitCodes.Success, null);
                }

                return (false, AppExitCodes.FileSystemOrPermissionError, winError ?? strings.CliConfigNoEditorFound);
            }

            // 3. Unix (Linux / macOS): if a GUI session is present, try OS default opener first;
            //    otherwise (headless/SSH or GUI opener unavailable) fall back to nano / vi.
            if (HasUnixGuiSession(envVarGetter))
            {
                (bool opened, _) = guiOpener(filePath, false);
                if (opened)
                {
                    return (true, AppExitCodes.Success, null);
                }
            }

            foreach (string candidate in new[] { "nano", "vi" })
            {
                string? resolved = executableResolver(candidate);
                if (!string.IsNullOrWhiteSpace(resolved))
                {
                    if (TryRunInteractiveEditorProcess(resolved, Array.Empty<string>(), filePath, out string? procError))
                    {
                        return (true, AppExitCodes.Success, null);
                    }

                    return (false, AppExitCodes.FileSystemOrPermissionError, procError ?? strings.CliConfigNoEditorFound);
                }
            }

            return (false, AppExitCodes.FileSystemOrPermissionError, strings.CliConfigNoEditorFound);
        }

        internal static bool HasUnixGuiSession(Func<string, string?> envVarGetter)
        {
            if (OperatingSystem.IsMacOS())
            {
                // On macOS SSH sessions, SSH_CONNECTION / SSH_TTY is set without WindowServer access.
                bool isSsh = !string.IsNullOrWhiteSpace(envVarGetter("SSH_CONNECTION")) ||
                             !string.IsNullOrWhiteSpace(envVarGetter("SSH_TTY"));
                return !isSsh;
            }

            if (OperatingSystem.IsLinux())
            {
                return !string.IsNullOrWhiteSpace(envVarGetter("DISPLAY")) ||
                       !string.IsNullOrWhiteSpace(envVarGetter("WAYLAND_DISPLAY"));
            }

            return false;
        }

        internal static IReadOnlyList<string> SplitEditorCommand(string commandSpec)
        {
            var tokens = new List<string>();
            if (string.IsNullOrWhiteSpace(commandSpec))
            {
                return tokens;
            }

            var current = new System.Text.StringBuilder();
            bool inSingleQuote = false;
            bool inDoubleQuote = false;

            for (int i = 0; i < commandSpec.Length; i++)
            {
                char ch = commandSpec[i];
                if (ch == '\'' && !inDoubleQuote)
                {
                    inSingleQuote = !inSingleQuote;
                    continue;
                }

                if (ch == '"' && !inSingleQuote)
                {
                    inDoubleQuote = !inDoubleQuote;
                    continue;
                }

                if (char.IsWhiteSpace(ch) && !inSingleQuote && !inDoubleQuote)
                {
                    if (current.Length > 0)
                    {
                        tokens.Add(current.ToString());
                        current.Clear();
                    }

                    continue;
                }

                current.Append(ch);
            }

            if (current.Length > 0)
            {
                tokens.Add(current.ToString());
            }

            return tokens;
        }

        internal static string? FindExecutableOnPath(string command)
        {
            if (string.IsNullOrWhiteSpace(command))
            {
                return null;
            }

            if (Path.IsPathRooted(command) || command.Contains(Path.DirectorySeparatorChar) || command.Contains(Path.AltDirectorySeparatorChar))
            {
                return File.Exists(command) ? Path.GetFullPath(command) : null;
            }

            string? pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (string.IsNullOrWhiteSpace(pathEnv))
            {
                return null;
            }

            string[] dirs = pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            string[] extensions = OperatingSystem.IsWindows()
                ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT;.COM")
                    .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : [string.Empty];

            foreach (string dir in dirs)
            {
                foreach (string ext in extensions)
                {
                    string fileName = string.IsNullOrEmpty(ext) || command.EndsWith(ext, StringComparison.OrdinalIgnoreCase)
                        ? command
                        : command + ext;
                    string candidate = Path.Combine(dir, fileName);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }

            return null;
        }

        private static bool TryLaunchConfiguredEditor(
            string editorSpec,
            string filePath,
            Func<string, string?> executableResolver,
            out string? error)
        {
            error = null;
            IReadOnlyList<string> parts = SplitEditorCommand(editorSpec);
            if (parts.Count == 0)
            {
                error = "Editor command is empty.";
                return false;
            }

            string exe = parts[0];
            string? resolved = executableResolver(exe);
            if (string.IsNullOrWhiteSpace(resolved))
            {
                error = $"Editor executable not found: {exe}";
                return false;
            }

            var extraArgs = new List<string>(parts.Count - 1);
            for (int i = 1; i < parts.Count; i++)
            {
                extraArgs.Add(parts[i]);
            }

            return TryRunInteractiveEditorProcess(resolved, extraArgs, filePath, out error);
        }

        private static bool TryRunInteractiveEditorProcess(
            string executablePath,
            IReadOnlyList<string> extraArgs,
            string filePath,
            out string? error)
        {
            error = null;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = executablePath,
                    UseShellExecute = false
                };

                foreach (string arg in extraArgs)
                {
                    psi.ArgumentList.Add(arg);
                }

                psi.ArgumentList.Add(filePath);

                using Process? process = Process.Start(psi);
                if (process == null)
                {
                    error = $"Failed to start editor: {executablePath}";
                    return false;
                }

                process.WaitForExit();
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }
}
