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

    private static readonly BannerGradientPalette StartupBannerPalette = BannerGradientPalette.CreateRandom();

    private static void RenderDownloadCenter(
        string saveDirectory,
        IReadOnlyList<IncompleteDownloadInfo> incompleteTasks,
        ConsoleStrings strings)
    {
        var origFg = Console.ForegroundColor;
        WriteGradientAsciiBanner(strings);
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

    private static void WriteGradientAsciiBanner(ConsoleStrings strings)
    {
        int bannerWidth = AsciiBannerLines.Max(l => l.Length);

        if (Console.IsOutputRedirected)
        {
            string plain = BannerGradientRenderer.RenderPlainBanner(AsciiBannerLines) +
                           BannerGradientRenderer.RenderPlainColorEndpointsLine(StartupBannerPalette, bannerWidth, strings);
            Console.Write(plain);
            return;
        }

        int maxCols = GetSafeBannerMaxColumns();
        int captionWidth = Math.Min(bannerWidth, maxCols);
        bool vtEnabled = DownloadCenterTaskBar.TryEnableVirtualTerminalOutput();

        if (BannerGradientRenderer.CanUseAnsiColor(isOutputRedirected: false, isVtEnabled: vtEnabled))
        {
            string rendered = BannerGradientRenderer.RenderAnsiBanner(AsciiBannerLines, StartupBannerPalette, maxCols) +
                              BannerGradientRenderer.RenderAnsiColorEndpointsLine(StartupBannerPalette, captionWidth, strings);
            Console.Write(rendered);
            return;
        }

        if (BannerGradientRenderer.IsNoColorOrDumbTerminal())
        {
            string plain = BannerGradientRenderer.RenderPlainBanner(AsciiBannerLines, maxCols) +
                           BannerGradientRenderer.RenderPlainColorEndpointsLine(StartupBannerPalette, captionWidth, strings);
            Console.Write(plain);
            return;
        }

        // Legacy interactive console without ANSI VT support: fall back to ConsoleColor without escape codes.
        // 不支持 ANSI VT 的传统交互终端：回退为 ConsoleColor 渲染，避免输出乱码转义序列。
        var origFg = Console.ForegroundColor;
        try
        {
            Rgb midColor = BannerGradientRenderer.InterpolateHsl(StartupBannerPalette, 0.5);
            Console.ForegroundColor = AnsiWriter.ApproximateConsoleColor(midColor);
            Console.Write(BannerGradientRenderer.RenderPlainBanner(AsciiBannerLines, maxCols));

            (string leftLabel, Rgb leftRgb, int gap, string rightLabel, Rgb rightRgb) =
                BannerGradientRenderer.BuildColorEndpointsLayout(StartupBannerPalette, captionWidth, strings);

            if (leftLabel.Length > 0)
            {
                Console.ForegroundColor = AnsiWriter.ApproximateConsoleColor(leftRgb);
                Console.Write(leftLabel);
            }

            if (gap > 0)
            {
                Console.Write(new string(' ', gap));
            }

            if (rightLabel.Length > 0)
            {
                Console.ForegroundColor = AnsiWriter.ApproximateConsoleColor(rightRgb);
                Console.Write(rightLabel);
            }

            Console.WriteLine();
        }
        finally
        {
            Console.ForegroundColor = origFg;
        }
    }

    private static int GetSafeBannerMaxColumns()
    {
        try
        {
            return Math.Max(1, Console.WindowWidth - 1);
        }
        catch
        {
            return int.MaxValue;
        }
    }

    private static void WriteTaskPrompt(bool vtEnabled)
    {
        if (Console.IsOutputRedirected || BannerGradientRenderer.IsNoColorOrDumbTerminal())
        {
            Console.Write("SuperDownload |> ");
            return;
        }

        if (vtEnabled)
        {
            string brand = BannerGradientRenderer.RenderAnsiGradientText("SuperDownload", StartupBannerPalette, bold: true);
            Rgb endRgb = BannerGradientRenderer.InterpolateHsl(StartupBannerPalette, 1.0);
            Console.Write($"{brand} \x1b[1;38;2;{endRgb.R};{endRgb.G};{endRgb.B}m|>\x1b[0m ");
            return;
        }

        var origFg = Console.ForegroundColor;
        try
        {
            Rgb startRgb = BannerGradientRenderer.InterpolateHsl(StartupBannerPalette, 0.0);
            Rgb endRgb = BannerGradientRenderer.InterpolateHsl(StartupBannerPalette, 1.0);
            Console.ForegroundColor = AnsiWriter.ApproximateConsoleColor(startRgb);
            Console.Write("SuperDownload");
            Console.ForegroundColor = AnsiWriter.ApproximateConsoleColor(endRgb);
            Console.Write(" |> ");
        }
        finally
        {
            Console.ForegroundColor = origFg;
        }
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
