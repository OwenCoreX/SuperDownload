using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SuperDownload.ConsoleApp;
using SuperDownload.ConsoleApp.Configuration;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.ConsoleApp.Logging;
using SuperDownload.ConsoleApp.Persistence;
using SuperDownload.ConsoleApp.UI;
using SuperDownload.Core.Chunking;
using SuperDownload.Core.Engine;
using SuperDownload.Core.Helpers;
using SuperDownload.Core.Models;
using SuperDownload.Core.Persistence;
using SuperDownload.Core.Services;

public partial class Program
{
    private static readonly string[] AsciiBannerLines =
    [
        @"   _____                       ____                      __                __",
        @"  / ___/__  ______  ___  _____/ __ \____ _      ______  / /___  ____ _____/ /",
        @"  \__ \/ / / / __ \/ _ \/ ___/ / / / __ \ | /| / / __ \/ / __ \/ __ `/ __  / ",
        @" ___/ / /_/ / /_/ /  __/ /  / /_/ / /_/ / |/ |/ / / / / / /_/ / /_/ / /_/ /  ",
        @"/____/\__,_/ .___/\___/_/  /_____/\____/|__/|__/_/ /_/_/\____/\__,_/\__,_/   ",
        @"          /_/                                                                "
    ];

    private static void RenderDownloadCenter(
        string saveDirectory,
        IReadOnlyList<IncompleteDownloadInfo> incompleteTasks,
        ConsoleStrings strings)
    {
        var origFg = Console.ForegroundColor;
        WriteGradientAsciiBanner();
        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.WriteLine($"{strings.DownloadCenterSaveDirLabel}: {saveDirectory}");
        Console.WriteLine();

        if (incompleteTasks.Count > 0)
        {
            Console.ForegroundColor = ConsoleColor.White;
            Console.WriteLine(strings.DownloadCenterIncompleteHeader);

            for (int i = 0; i < incompleteTasks.Count; i++)
            {
                IncompleteDownloadInfo item = incompleteTasks[i];
                string downloaded = FileHelper.ToReadableFileSize(item.DownloadedBytes);
                string total = item.TotalBytes > 0 ? FileHelper.ToReadableFileSize(item.TotalBytes) : strings.UnknownSize;
                string updatedLocal = item.UpdatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.Write($"  [{i + 1}] ");

                Console.ForegroundColor = item.IsIntegrityValid ? ConsoleColor.White : ConsoleColor.Red;
                Console.Write(item.FileName);

                Console.ForegroundColor = ConsoleColor.DarkGray;
                Console.Write(" | ");

                if (item.IsIntegrityValid)
                {
                    Console.ForegroundColor = ConsoleColor.Cyan;
                    Console.Write($"{item.ProgressPercentage,6:F2}%");
                    Console.ForegroundColor = ConsoleColor.Gray;
                    Console.Write($" ({downloaded} / {total})");
                    Console.ForegroundColor = ConsoleColor.DarkGray;
                    Console.WriteLine($" | {updatedLocal}");
                }
                else
                {
                    Console.ForegroundColor = ConsoleColor.Red;
                    Console.WriteLine($"{strings.DownloadCenterTamperedTag} {item.ValidationError}");
                }
            }

            int separatorWidth = Console.IsOutputRedirected
                ? 68
                : Math.Min(68, Math.Max(1, Console.WindowWidth - 1));
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine(new string('=', separatorWidth));
        }

        Console.ForegroundColor = origFg;
    }

    private static void WriteGradientAsciiBanner()
    {
        if (Console.IsOutputRedirected)
        {
            foreach (string line in AsciiBannerLines)
            {
                Console.WriteLine(line);
            }
            return;
        }

        bool vtEnabled = DownloadCenterTaskBar.TryEnableVirtualTerminalOutput();
        int maxCols = Math.Max(1, Console.WindowWidth - 1);
        int totalCols = AsciiBannerLines.Max(l => l.Length);

        if (vtEnabled)
        {
            var sb = new StringBuilder(totalCols * 24);
            foreach (string line in AsciiBannerLines)
            {
                sb.Clear();
                int len = Math.Min(line.Length, maxCols);
                for (int x = 0; x < len; x++)
                {
                    char ch = line[x];
                    if (ch == ' ')
                    {
                        sb.Append(' ');
                        continue;
                    }

                    double t = totalCols > 1 ? (double)x / (totalCols - 1) : 0.0;
                    (byte r, byte g, byte b) = InterpolateGreenToBlue(t);
                    sb.Append($"\x1b[38;2;{r};{g};{b}m{ch}");
                }

                sb.Append("\x1b[0m");
                Console.WriteLine(sb.ToString());
            }
            return;
        }

        var origFg = Console.ForegroundColor;
        foreach (string line in AsciiBannerLines)
        {
            int len = Math.Min(line.Length, maxCols);
            for (int x = 0; x < len; x++)
            {
                double t = totalCols > 1 ? (double)x / (totalCols - 1) : 0.0;
                Console.ForegroundColor = t < 0.35
                    ? ConsoleColor.Green
                    : t < 0.70
                        ? ConsoleColor.Cyan
                        : ConsoleColor.Blue;
                Console.Write(line[x]);
            }
            Console.WriteLine();
        }
        Console.ForegroundColor = origFg;
    }

    private static (byte R, byte G, byte B) InterpolateGreenToBlue(double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        // Smooth 3-stop gradient: Emerald Green (#00E676) -> Bright Cyan (#00D4FF) -> Royal Blue (#3B82F6).
        // 平滑三段渐变：翠绿 (#00E676) -> 亮青 (#00D4FF) -> 亮蓝 (#3B82F6)。
        if (t <= 0.5)
        {
            double u = t * 2.0;
            byte r = 0;
            byte g = (byte)Math.Round(230 + (212 - 230) * u);
            byte b = (byte)Math.Round(118 + (255 - 118) * u);
            return (r, g, b);
        }
        else
        {
            double u = (t - 0.5) * 2.0;
            byte r = (byte)Math.Round(0 + (59 - 0) * u);
            byte g = (byte)Math.Round(212 + (130 - 212) * u);
            byte b = (byte)Math.Round(255 + (246 - 255) * u);
            return (r, g, b);
        }
    }

    private static void WriteUbuntuTaskPrompt(bool vtEnabled)
    {
        if (Console.IsOutputRedirected)
        {
            Console.Write("new-task@super-download:~$ ");
            return;
        }

        if (vtEnabled)
        {
            Console.Write("\x1b[01;32mnew-task@super-download\x1b[00m:\x1b[01;34m~\x1b[00m$ ");
            return;
        }

        var origFg = Console.ForegroundColor;
        Console.ForegroundColor = ConsoleColor.Green;
        Console.Write("new-task@super-download");
        Console.ForegroundColor = ConsoleColor.Gray;
        Console.Write(":");
        Console.ForegroundColor = ConsoleColor.Blue;
        Console.Write("~");
        Console.ForegroundColor = ConsoleColor.Gray;
        Console.Write("$ ");
        Console.ForegroundColor = origFg;
    }

    private static string TryOpenSaveDirectory(string saveDirectory, ConsoleStrings strings)
    {
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(saveDirectory);
        }
        catch (Exception ex)
        {
            return strings.SaveDirOpenFailedNotice(saveDirectory, ex.Message);
        }

        return ShellLauncher.OpenFolder(fullPath, createIfMissing: true, out string? error)
            ? strings.SaveDirOpenedNotice(fullPath)
            : strings.SaveDirOpenFailedNotice(saveDirectory, error ?? "Unknown error");
    }

    private static string TryOpenSettingsFile(string filePath, ConsoleStrings strings)
    {
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(filePath);
        }
        catch (Exception ex)
        {
            return strings.SettingsFileOpenFailedNotice(filePath, ex.Message);
        }

        return ShellLauncher.OpenFile(fullPath, fallbackToNotepadOnWindows: true, out string? error)
            ? strings.SettingsFileOpenedNotice(fullPath)
            : strings.SettingsFileOpenFailedNotice(filePath, error ?? "Unknown error");
    }

    private static void TryOpenFile(string filePath)
    {
        ShellLauncher.OpenFile(filePath, fallbackToNotepadOnWindows: false, out _);
    }

    private static void TryOpenFolderAndSelectFile(string fullFilePath, string fullFolderPath)
    {
        ShellLauncher.OpenFolderAndSelectFile(fullFilePath, fullFolderPath);
    }

    private static void TryOpenLogFile(string? logFilePath)
    {
        ShellLauncher.OpenFile(logFilePath, fallbackToNotepadOnWindows: true, out _);
    }

    private static void ClearConsoleSafe()
    {
        if (Console.IsOutputRedirected)
        {
            return;
        }

        try
        {
            Console.ResetColor();
            Console.Clear();
        }
        catch
        {
            // Ignore clear failures on non-interactive terminals.
        }
    }


    private static bool TryParseTaskIndices(string input, out List<int> indices)
    {
        indices = [];
        string[] parts = input.Split([',', '，', ' '], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return false;
        }

        var seen = new HashSet<int>();
        foreach (string part in parts)
        {
            if (!int.TryParse(part.Trim(), out int number))
            {
                indices.Clear();
                return false;
            }

            if (seen.Add(number))
            {
                indices.Add(number);
            }
        }

        return indices.Count > 0;
    }

    private static bool IsValidHttpUrl(string url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    private static void WaitAnyKeyAndClear(ConsoleStrings strings)
    {
        Console.WriteLine();
        var prevFg = Console.ForegroundColor;
        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.WriteLine(strings.PressAnyKeyToContinue);
        Console.ForegroundColor = prevFg;

        if (!Console.IsInputRedirected)
        {
            try
            {
                Console.ReadKey(intercept: true);
            }
            catch
            {
                Console.ReadLine();
            }

            ClearConsoleSafe();
        }
    }

}
