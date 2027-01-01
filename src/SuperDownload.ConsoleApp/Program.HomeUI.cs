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
using SuperDownload.ConsoleApp.Updates;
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

    private static readonly string[] EngineSubtitleBannerLines =
    [
        @"   ____                           ____ __    _  ___ __™",
        @"  / __/_    __ ___ _ ___ __ _    / __// /   (_)/ _// /_",
        @" _\ \ | |/|/ // _ `// _//  ' \  _\ \ / _ \ / // _// __/",
        @"/___/ |__,__/ \_,_/ /_/ /_/_/_//___//_//_//_//_/  \__/ "
    ];

    private static readonly BannerGradientPalette StartupBannerPalette = BannerGradientPalette.CreateRandom();
    private static readonly BannerGradientPalette StartupEngineBannerPalette = BannerGradientPalette.CreateRandom();

    private static void RenderDownloadCenter(
        string saveDirectory,
        IReadOnlyList<IncompleteDownloadInfo> incompleteTasks,
        ConsoleStrings strings,
        Action<int, int, int, int>? registerResumeHitbox = null,
        UpdateCheckResult? updateResult = null)
    {
        var origFg = Console.ForegroundColor;
        WriteGradientAsciiBanner(strings);
        Console.WriteLine();
        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.WriteLine($"{strings.DownloadCenterSaveDirLabel}: {saveDirectory}");

        if (updateResult is { IsUpdateAvailable: true, IsSkipped: false, LatestVersion: { } latestVer })
        {
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine(strings.UpdateHomeBannerNotice(latestVer.ToDisplayString(), updateResult.CurrentDisplayVersion));
        }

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
                    Console.Write($" | {updatedLocal}");
                    WriteClickableResumeArrow(i, registerResumeHitbox);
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

    private static void WriteClickableResumeArrow(
        int taskIndex,
        Action<int, int, int, int>? registerResumeHitbox)
    {
        const string arrowToken = "[→]";
        const int arrowWidth = 3;

        if (Console.IsOutputRedirected)
        {
            Console.WriteLine($" {arrowToken}");
            return;
        }

        try
        {
            int windowWidth = Math.Max(1, Console.WindowWidth);
            if (windowWidth >= 10 && Console.CursorLeft + 1 + arrowWidth >= windowWidth)
            {
                Console.WriteLine();
                Console.Write("     ");
            }
            else
            {
                Console.Write(" ");
            }

            int startCol = Console.CursorLeft;
            int row = Console.CursorTop;
            if (!AnsiWriter.IsInAlternateScreen && DownloadCenterTaskBar.TryEnableVirtualTerminalOutput())
            {
                row = Math.Max(0, row - Console.WindowTop);
            }

            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.Write(arrowToken);
            registerResumeHitbox?.Invoke(row, startCol, startCol + arrowWidth, taskIndex);
            Console.WriteLine();
        }
        catch
        {
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine($" {arrowToken}");
        }
    }

    private static void WriteGradientAsciiBanner(ConsoleStrings strings)
    {
        WriteGradientAsciiBannerBlock(AsciiBannerLines, StartupBannerPalette, strings);

        string prefix = strings.T("Powered by ", "搭载 ", "搭載 ");
        string suffix = strings.T(string.Empty, " 引擎", " 引擎");
        WriteGradientAsciiBannerBlock(
            EngineSubtitleBannerLines,
            StartupEngineBannerPalette,
            strings,
            inlinePrefix: prefix,
            inlineSuffix: suffix,
            inlineLabelRow: 2);
    }

    private static void WriteGradientAsciiBannerBlock(
        IReadOnlyList<string> lines,
        BannerGradientPalette palette,
        ConsoleStrings strings,
        string inlinePrefix = "",
        string inlineSuffix = "",
        int inlineLabelRow = -1)
    {
        int bannerWidth = lines.Max(l => l.Length);
        int prefixWidth = TextWidth.Measure(inlinePrefix);
        int suffixWidth = TextWidth.Measure(inlineSuffix);
        string indent = prefixWidth > 0 ? new string(' ', prefixWidth) : string.Empty;

        if (Console.IsOutputRedirected)
        {
            var sb = new StringBuilder();
            for (int row = 0; row < lines.Count; row++)
            {
                if (prefixWidth > 0)
                {
                    sb.Append(row == inlineLabelRow ? inlinePrefix : indent);
                }

                sb.Append(lines[row]);
                if (row == inlineLabelRow && suffixWidth > 0)
                {
                    sb.Append(inlineSuffix);
                }

                sb.AppendLine();
            }

            if (prefixWidth > 0)
            {
                sb.Append(indent);
            }

            sb.Append(BannerGradientRenderer.RenderPlainColorEndpointsLine(palette, bannerWidth, strings));
            Console.Write(sb.ToString());
            return;
        }

        int maxCols = GetSafeBannerMaxColumns();
        int artMaxCols = Math.Max(0, maxCols - prefixWidth);
        int captionWidth = Math.Min(bannerWidth, artMaxCols);
        bool vtEnabled = DownloadCenterTaskBar.TryEnableVirtualTerminalOutput();

        if (BannerGradientRenderer.CanUseAnsiColor(isOutputRedirected: false, isVtEnabled: vtEnabled))
        {
            var sb = new StringBuilder();
            for (int row = 0; row < lines.Count; row++)
            {
                if (prefixWidth > 0 && prefixWidth <= maxCols)
                {
                    sb.Append(row == inlineLabelRow ? inlinePrefix : indent);
                }

                string line = lines[row];
                int len = Math.Min(line.Length, artMaxCols);
                for (int col = 0; col < len; col++)
                {
                    char ch = line[col];
                    if (ch == ' ')
                    {
                        sb.Append(' ');
                        continue;
                    }

                    double t = BannerGradientRenderer.CalculateDiagonalProgress(row, col, bannerWidth, lines.Count);
                    Rgb rgb = BannerGradientRenderer.InterpolateHsl(palette, t);
                    sb.Append("\x1b[38;2;")
                        .Append(rgb.R).Append(';')
                        .Append(rgb.G).Append(';')
                        .Append(rgb.B).Append('m')
                        .Append(ch);
                }

                sb.Append("\x1b[0m");
                if (row == inlineLabelRow && suffixWidth > 0 && prefixWidth + len + suffixWidth <= maxCols)
                {
                    sb.Append(inlineSuffix);
                }

                sb.AppendLine();
            }

            if (captionWidth > 0)
            {
                if (prefixWidth > 0 && prefixWidth <= maxCols)
                {
                    sb.Append(indent);
                }

                sb.Append(BannerGradientRenderer.RenderAnsiColorEndpointsLine(palette, captionWidth, strings));
            }

            Console.Write(sb.ToString());
            return;
        }

        if (BannerGradientRenderer.IsNoColorOrDumbTerminal())
        {
            var sb = new StringBuilder();
            for (int row = 0; row < lines.Count; row++)
            {
                if (prefixWidth > 0 && prefixWidth <= maxCols)
                {
                    sb.Append(row == inlineLabelRow ? inlinePrefix : indent);
                }

                string line = lines[row];
                int len = Math.Min(line.Length, artMaxCols);
                sb.Append(line, 0, len);
                if (row == inlineLabelRow && suffixWidth > 0 && prefixWidth + len + suffixWidth <= maxCols)
                {
                    sb.Append(inlineSuffix);
                }

                sb.AppendLine();
            }

            if (captionWidth > 0)
            {
                if (prefixWidth > 0 && prefixWidth <= maxCols)
                {
                    sb.Append(indent);
                }

                sb.Append(BannerGradientRenderer.RenderPlainColorEndpointsLine(palette, captionWidth, strings));
            }

            Console.Write(sb.ToString());
            return;
        }

        // Legacy interactive console without ANSI VT support: fall back to ConsoleColor without escape codes.
        // 不支持 ANSI VT 的传统交互终端：回退为 ConsoleColor 渲染，避免输出乱码转义序列。
        var origFg = Console.ForegroundColor;
        try
        {
            Rgb midColor = BannerGradientRenderer.InterpolateHsl(palette, 0.5);
            ConsoleColor artColor = AnsiWriter.ApproximateConsoleColor(midColor);
            for (int row = 0; row < lines.Count; row++)
            {
                if (prefixWidth > 0 && prefixWidth <= maxCols)
                {
                    Console.ForegroundColor = origFg;
                    Console.Write(row == inlineLabelRow ? inlinePrefix : indent);
                }

                string line = lines[row];
                int len = Math.Min(line.Length, artMaxCols);
                Console.ForegroundColor = artColor;
                Console.Write(line[..len]);

                if (row == inlineLabelRow && suffixWidth > 0 && prefixWidth + len + suffixWidth <= maxCols)
                {
                    Console.ForegroundColor = origFg;
                    Console.Write(inlineSuffix);
                }

                Console.WriteLine();
            }

            if (captionWidth > 0)
            {
                if (prefixWidth > 0 && prefixWidth <= maxCols)
                {
                    Console.ForegroundColor = origFg;
                    Console.Write(indent);
                }

                (string leftLabel, Rgb leftRgb, int gap, string rightLabel, Rgb rightRgb) =
                    BannerGradientRenderer.BuildColorEndpointsLayout(palette, captionWidth, strings);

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

    private static void WriteDownloadCenterPrompt(bool hasResumableTasks, ConsoleStrings strings, bool vtEnabled)
    {
        string prefix = strings.DownloadCenterPromptPrefix;
        string highlight = strings.DownloadCenterPromptRightClickHighlight;
        string suffix = hasResumableTasks
            ? strings.DownloadCenterPromptSuffixWithResumable
            : strings.DownloadCenterPromptSuffix;

        if (Console.IsOutputRedirected || BannerGradientRenderer.IsNoColorOrDumbTerminal())
        {
            Console.WriteLine($"{prefix}{highlight}{suffix}");
            return;
        }

        if (vtEnabled)
        {
            Rgb green = UIColors.BrightGreen;
            Console.WriteLine($"{prefix}\x1b[1;38;2;{green.R};{green.G};{green.B}m{highlight}\x1b[0m{suffix}");
            return;
        }

        var origFg = Console.ForegroundColor;
        try
        {
            Console.Write(prefix);
            Console.ForegroundColor = ConsoleColor.Green;
            Console.Write(highlight);
            Console.ForegroundColor = origFg;
            Console.WriteLine(suffix);
        }
        finally
        {
            Console.ForegroundColor = origFg;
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
            Rgb green = UIColors.BrightGreen;
            Rgb blue = UIColors.Blue;
            Console.Write($"\x1b[1;38;2;{green.R};{green.G};{green.B}mSuperDownload\x1b[0m \x1b[1;38;2;{blue.R};{blue.G};{blue.B}m|>\x1b[0m ");
            return;
        }

        var origFg = Console.ForegroundColor;
        try
        {
            Console.ForegroundColor = ConsoleColor.Green;
            Console.Write("SuperDownload");
            Console.ForegroundColor = ConsoleColor.Blue;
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

    internal static bool IsValidHttpUrl(string url)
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
