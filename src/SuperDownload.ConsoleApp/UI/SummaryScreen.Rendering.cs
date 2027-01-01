using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SuperDownload.ConsoleApp.Configuration;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.Core.Engine;
using SuperDownload.Core.Helpers;
using SuperDownload.Core.Models;

namespace SuperDownload.ConsoleApp.UI
{
    public static partial class SummaryScreen
    {
        private static void Render(
            SummaryData data,
            ConsoleAppSettings settings,
            ConsoleStrings strings,
            RenderState state)
        {
            GetWindowSize(out int width, out int height);

            // 1. Top title bar (green on success, amber on HTML warning, red on failure)
            string fileName = data.Task.FileName ?? Path.GetFileName(data.FullFilePath);
            bool hasHtmlWarning = HasHtmlContentWarning(data);
            string titleText = state.IsViewingErrorDetails
                ? strings.SummaryErrorDetailsTitle(fileName)
                : !data.IsSuccess
                    ? strings.SummaryScreenFailureTitle(fileName)
                    : hasHtmlWarning
                        ? strings.SummaryScreenHtmlWarningTitle(fileName)
                        : strings.SummaryScreenTitle(fileName);
            IReadOnlyList<ColoredSegment> titleSegs = (state.IsViewingErrorDetails || !data.IsSuccess)
                ? HtopBar.TitleRed(titleText, width)
                : hasHtmlWarning
                    ? HtopBar.TitleWarning(titleText, width)
                    : HtopBar.TitleGreen(titleText, width);
            AnsiWriter.WriteAt(0, 0, titleSegs, width, padRight: true);

            // 2. Bottom htop action bar
            List<HtopItem> barItems = BuildBarItems(data, state, strings);
            IReadOnlyList<IReadOnlyList<ColoredSegment>> barRows = HtopBar.Layout(
                barItems,
                width,
                out IReadOnlyList<HtopHitbox> hitboxes,
                hoveredActionId: state.HoveredBarActionId);

            int barHeight = Math.Max(1, barRows.Count);
            int bottomBarStartRow = Math.Max(3, height - barHeight);
            state.BottomBarStartRow = bottomBarStartRow;
            state.Hitboxes = hitboxes;

            bool hasStatusNotice = !string.IsNullOrWhiteSpace(state.StatusNotice) && bottomBarStartRow >= 5;
            int contentBottomRow = hasStatusNotice ? bottomBarStartRow - 1 : bottomBarStartRow;

            if (state.IsViewingErrorDetails)
            {
                state.TopBarHitboxes = Array.Empty<HtopHitbox>();
                RenderErrorDetailsView(data, strings, width, 1, contentBottomRow, state);
            }
            else
            {
                // 2.2 Top htop section tab bar
                HtopItem[] topTabItems = BuildTopTabItems(data, strings);
                IReadOnlyList<IReadOnlyList<ColoredSegment>> topTabRows = HtopBar.LayoutTabs(
                    topTabItems,
                    state.ActiveTab,
                    width,
                    out IReadOnlyList<HtopHitbox> topHitboxes,
                    hoveredActionId: state.HoveredTopTabActionId);
                state.TopBarStartRow = 1;
                state.TopBarHitboxes = topHitboxes;

                int topBarRowCount = Math.Max(1, topTabRows.Count);
                for (int i = 0; i < topTabRows.Count; i++)
                {
                    AnsiWriter.WriteAt(0, 1 + i, topTabRows[i], width, padRight: true);
                }

                int bodyStartRow = 1 + topBarRowCount;
                bool renderedBanner = false;

                // 2.5 Prominent banner right below top tab bar (Hash MISMATCH > HTML Content Warning > Diagnostics > Hash MATCH)
                if (state.CurrentVerification is { HasExpected: true, IsMatch: false } mismatchVer && contentBottomRow >= bodyStartRow + 3)
                {
                    string alg = mismatchVer.Expected?.Algorithm ?? "HASH";
                    string bannerText = " " + strings.SummaryHashVerifyBannerMismatch(alg);
                    AnsiWriter.WriteAt(
                        0,
                        bodyStartRow,
                        [
                            new ColoredSegment(
                                TextWidth.Fit(TextWidth.Ellipsize(bannerText, width), width, padRight: true),
                                Fg: UIColors.Yellow,
                                Bg: ErrorBannerBg,
                                Bold: true,
                                FallbackFg: ConsoleColor.Yellow,
                                FallbackBg: ConsoleColor.DarkRed)
                        ],
                        width,
                        padRight: true);
                    bodyStartRow++;
                    renderedBanner = true;
                }
                else if (data.IsSuccess && hasHtmlWarning && contentBottomRow >= bodyStartRow + 3)
                {
                    string bannerText = " " + strings.SummaryHtmlContentBanner;
                    AnsiWriter.WriteAt(
                        0,
                        bodyStartRow,
                        [
                            new ColoredSegment(
                                TextWidth.Fit(TextWidth.Ellipsize(bannerText, width), width, padRight: true),
                                Fg: UIColors.Yellow,
                                Bg: HtmlWarningBannerBg,
                                Bold: true,
                                FallbackFg: ConsoleColor.Yellow,
                                FallbackBg: ConsoleColor.DarkYellow)
                        ],
                        width,
                        padRight: true);
                    bodyStartRow++;
                    renderedBanner = true;
                }
                else if (data.IsSuccess && data.Diagnostics is { Count: > 0 })
                {
                    int warnCount = data.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Warning);
                    int errCount = data.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error);
                    if ((warnCount > 0 || errCount > 0) && contentBottomRow >= bodyStartRow + 3)
                    {
                        bool hasErrors = errCount > 0;
                        string bannerText = " " + strings.SummaryDiagnosticsBanner(warnCount, errCount);
                        Rgb bannerFg = hasErrors ? UIColors.Yellow : WarningBannerFg;
                        Rgb bannerBg = hasErrors ? ErrorBannerBg : WarningBannerBg;
                        ConsoleColor bannerFallbackBg = hasErrors ? ConsoleColor.DarkRed : ConsoleColor.Black;
                        AnsiWriter.WriteAt(
                            0,
                            bodyStartRow,
                            [
                                new ColoredSegment(
                                    TextWidth.Fit(TextWidth.Ellipsize(bannerText, width), width, padRight: true),
                                    Fg: bannerFg,
                                    Bg: bannerBg,
                                    Bold: hasErrors,
                                    FallbackFg: ConsoleColor.Yellow,
                                    FallbackBg: bannerFallbackBg)
                            ],
                            width,
                            padRight: true);
                        bodyStartRow++;
                        renderedBanner = true;
                    }
                }
                else if (state.CurrentVerification is { HasExpected: true, IsMatch: true } matchVer && contentBottomRow >= bodyStartRow + 3)
                {
                    string alg = matchVer.Expected?.Algorithm ?? "HASH";
                    string bannerText = " " + strings.SummaryHashVerifyBannerMatch(alg);
                    AnsiWriter.WriteAt(
                        0,
                        bodyStartRow,
                        [
                            new ColoredSegment(
                                TextWidth.Fit(TextWidth.Ellipsize(bannerText, width), width, padRight: true),
                                Fg: UIColors.BrightGreen,
                                Bg: SuccessBannerBg,
                                Bold: true,
                                FallbackFg: ConsoleColor.Green,
                                FallbackBg: ConsoleColor.DarkGreen)
                        ],
                        width,
                        padRight: true);
                    bodyStartRow++;
                    renderedBanner = true;
                }

                // Add a 1-row visual breathing gap below the tab bar when there is no banner and enough height.
                if (!renderedBanner && height >= 16 && contentBottomRow > bodyStartRow + 1)
                {
                    AnsiWriter.ClearRow(bodyStartRow, width);
                    bodyStartRow++;
                }

                RenderSingleColumn(data, strings, width, bodyStartRow, contentBottomRow, state);
            }

            // 2.9 Optional transient status notice row (e.g. clipboard hash verification feedback)
            if (hasStatusNotice)
            {
                Rgb noticeFg = state.StatusNoticeIsError ? UIColors.Red : UIColors.BrightGreen;
                ConsoleColor noticeFallbackFg = state.StatusNoticeIsError ? ConsoleColor.Red : ConsoleColor.Green;
                AnsiWriter.WriteAt(
                    0,
                    contentBottomRow,
                    [
                        new ColoredSegment(
                            TextWidth.Fit(TextWidth.Ellipsize(" " + state.StatusNotice!, width), width, padRight: true),
                            Fg: noticeFg,
                            Bg: StatusNoticeBg,
                            Bold: true,
                            FallbackFg: noticeFallbackFg,
                            FallbackBg: ConsoleColor.Black)
                    ],
                    width,
                    padRight: true);
            }

            // 3. Render bottom htop bar
            for (int i = 0; i < barRows.Count; i++)
            {
                int row = bottomBarStartRow + i;
                if (row < height)
                {
                    AnsiWriter.WriteAt(0, row, barRows[i], width, padRight: true);
                }
            }
        }

        internal static bool HasHtmlContentWarning(SummaryData data)
        {
            if (data.Task.IsHtmlContentDetected)
            {
                return true;
            }

            if (data.Diagnostics != null)
            {
                for (int i = 0; i < data.Diagnostics.Count; i++)
                {
                    if (data.Diagnostics[i].Kind == DiagnosticKind.HtmlContentDetected)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        internal static HtopItem[] BuildTopTabItems(SummaryData data, ConsoleStrings strings)
        {
            int issueCount = data.Diagnostics?
                .Count(d => d.Severity is DiagnosticSeverity.Warning or DiagnosticSeverity.Error) ?? 0;

            return
            [
                new("0", strings.SummarySectionAll, ActionTabAll),
                new("1", strings.SummarySectionGeneralShort, ActionTabGeneral),
                new("2", strings.SummarySectionWorkersShort, ActionTabWorkers),
                new("3", strings.SummarySectionDiagnosticsTab(issueCount), ActionTabDiagnostics)
            ];
        }

        private static void RenderSingleColumn(
            SummaryData data,
            ConsoleStrings strings,
            int width,
            int bodyStartRow,
            int bottomBarStartRow,
            RenderState state)
        {
            state.ScrollbarCol = width - 1;

            int contentWidth = Math.Max(20, width - 2);
            List<IReadOnlyList<ColoredSegment>> lines = BuildContentLines(data, state, strings, contentWidth);

            int contentStartRow = bodyStartRow;
            int viewportRows = Math.Max(1, bottomBarStartRow - contentStartRow);

            state.ContentStartRow = contentStartRow;
            state.ViewportRows = viewportRows;
            state.TotalLines = lines.Count;

            int maxScroll = Math.Max(0, lines.Count - viewportRows);
            state.ScrollOffset = Math.Clamp(state.ScrollOffset, 0, maxScroll);

            ComputeScrollbar(lines.Count, viewportRows, state.ScrollOffset, out bool showBar, out int thumbStart, out int thumbSize);

            for (int r = 0; r < viewportRows; r++)
            {
                int screenRow = contentStartRow + r;
                int idx = state.ScrollOffset + r;

                if (idx < lines.Count)
                {
                    var segs = new List<ColoredSegment>(lines[idx].Count + 1) { new(" ") };
                    segs.AddRange(lines[idx]);
                    AnsiWriter.WriteAt(0, screenRow, segs, width - 1, padRight: true);
                }
                else
                {
                    AnsiWriter.WriteAt(0, screenRow, Array.Empty<ColoredSegment>(), width - 1, padRight: true);
                }

                WriteScrollbarCell(width - 1, screenRow, showBar, r >= thumbStart && r < thumbStart + thumbSize, focused: true);
            }
        }

        internal static List<IReadOnlyList<ColoredSegment>> BuildContentLines(
            SummaryData data,
            RenderState state,
            ConsoleStrings strings,
            int width)
        {
            var lines = new List<IReadOnlyList<ColoredSegment>>();

            bool ShowSection(string tabActionId) =>
                string.Equals(state.ActiveTab, ActionTabAll, StringComparison.Ordinal) ||
                string.Equals(state.ActiveTab, tabActionId, StringComparison.Ordinal);

            void AddSectionGapIfNeeded()
            {
                if (lines.Count > 0)
                {
                    lines.Add(Array.Empty<ColoredSegment>());
                }
            }

            if (ShowSection(ActionTabGeneral))
            {
                lines.AddRange(BuildGeneralLines(data, strings, width));
                AddSectionGapIfNeeded();
                lines.AddRange(BuildHashLines(data, strings, width, state.CurrentVerification));
            }

            if (ShowSection(ActionTabWorkers))
            {
                AddSectionGapIfNeeded();
                lines.AddRange(BuildWorkerLines(data, strings, width));
            }

            if (ShowSection(ActionTabDiagnostics))
            {
                AddSectionGapIfNeeded();
                lines.AddRange(BuildDiagnosticsLines(data, strings, width));
            }

            return lines;
        }

        private static List<IReadOnlyList<ColoredSegment>> BuildGeneralLines(
            SummaryData data,
            ConsoleStrings strings,
            int width)
        {
            var lines = new List<IReadOnlyList<ColoredSegment>>();
            int labelColWidth = strings.IsZhCn ? 14 : 16;
            int valueWidth = Math.Max(12, width - labelColWidth - 2);

            // Prominent failure diagnosis block when download failed
            if (!data.IsSuccess && data.FailureAdvice != null)
            {
                lines.AddRange(ErrorAdvisor.RenderMultiLine(data.FailureAdvice, width, strings));
                lines.Add(Array.Empty<ColoredSegment>());
            }

            // General Summary section
            lines.Add(MakeSectionHeader(strings.SummarySectionGeneral, width));

            AddField(
                lines,
                strings.SummaryLabelFileName,
                data.Task.FileName ?? Path.GetFileName(data.FullFilePath),
                labelColWidth,
                valueWidth,
                data.IsSuccess ? UIColors.BrightGreen : UIColors.Red,
                data.IsSuccess ? ConsoleColor.Green : ConsoleColor.Red,
                bold: true);

            long? sizeBytes = data.Task.ContentLength ?? (data.Task.DownloadBytes > 0 ? data.Task.DownloadBytes : null);
            string sizeStr = sizeBytes.HasValue
                ? $"{FileHelper.ToReadableFileSize(sizeBytes)} ({sizeBytes.Value:N0} B)"
                : strings.UnknownSize;
            AddField(lines, strings.SummaryLabelFileSize, sizeStr, labelColWidth, valueWidth, UIColors.White, ConsoleColor.White, bold: true);

            if (data.IsSuccess && HasHtmlContentWarning(data))
            {
                AddField(
                    lines,
                    strings.SummaryLabelContentWarning,
                    strings.SummaryHtmlContentDetailValue,
                    labelColWidth,
                    valueWidth,
                    UIColors.Orange,
                    ConsoleColor.Yellow,
                    bold: true);
            }

            string summaryUnknownLoc = strings.IsZhCn ? "未知(Unknown)" : "Unknown";
            string summaryLocText = !string.IsNullOrWhiteSpace(data.ServerLocation)
                ? data.ServerLocation.Trim()
                : summaryUnknownLoc;
            AddField(
                lines,
                strings.SummaryLabelServerLocation,
                summaryLocText,
                labelColWidth,
                valueWidth,
                !string.IsNullOrWhiteSpace(data.ServerLocation) ? UIColors.Cyan : UIColors.Gray,
                !string.IsNullOrWhiteSpace(data.ServerLocation) ? ConsoleColor.Cyan : ConsoleColor.Gray);

            if (!data.IsSuccess)
            {
                long downloaded = Math.Max(0, data.Task.DownloadBytes);
                string progressStr;
                if (data.Task.ContentLength.HasValue && data.Task.ContentLength.Value > 0)
                {
                    double pct = Math.Clamp((double)downloaded / data.Task.ContentLength.Value * 100.0, 0.0, 100.0);
                    progressStr = $"{FileHelper.ToReadableFileSize(downloaded)} / {FileHelper.ToReadableFileSize(data.Task.ContentLength.Value)} ({pct:F1}%)";
                }
                else
                {
                    progressStr = FileHelper.ToReadableFileSize(downloaded);
                }

                AddField(lines, strings.SummaryLabelPartialProgress, progressStr, labelColWidth, valueWidth, UIColors.Orange, ConsoleColor.Yellow, bold: true);
            }

            AddField(
                lines,
                strings.SummaryLabelMultiThread,
                data.Task.UsedMultiThread ? strings.SummaryMultiThreadYes : strings.SummaryMultiThreadNo,
                labelColWidth,
                valueWidth,
                data.Task.UsedMultiThread ? UIColors.Green : UIColors.Yellow,
                data.Task.UsedMultiThread ? ConsoleColor.Green : ConsoleColor.Yellow);

            int chunkCount = data.Task.GetChunksSnapshot().Count;
            if (chunkCount > 0)
            {
                string chunksDetail = strings.SummaryChunksDetail(
                    chunkCount,
                    FileHelper.ToReadableFileSize(data.Task.InitialChunkSize),
                    FileHelper.ToReadableFileSize(data.Task.LastChunkSize),
                    data.StealCount);
                AddField(lines, strings.SummaryLabelChunks, chunksDetail, labelColWidth, valueWidth, UIColors.Cyan, ConsoleColor.Cyan);
            }

            AddField(lines, strings.SummaryLabelTransferDuration, FormatDuration(data.TransferDuration), labelColWidth, valueWidth, UIColors.White, ConsoleColor.White);
            AddField(lines, strings.SummaryLabelAvgSpeed, FileHelper.FormatSpeedWithBandwidth(data.AverageSpeedBps), labelColWidth, valueWidth, UIColors.BrightGreen, ConsoleColor.Green, bold: true);
            AddField(lines, strings.SummaryLabelPeakSpeed, FileHelper.FormatSpeedWithBandwidth(data.PeakSpeedBps), labelColWidth, valueWidth, UIColors.Cyan, ConsoleColor.Cyan);
            AddField(lines, strings.SummaryLabelHashDuration, FormatDuration(data.HashDuration), labelColWidth, valueWidth, UIColors.Gray, ConsoleColor.Gray);
            AddField(lines, strings.SummaryLabelTotalDuration, FormatDuration(data.TotalDuration), labelColWidth, valueWidth, UIColors.White, ConsoleColor.White, bold: true);

            // Paths
            lines.Add(Array.Empty<ColoredSegment>());
            AddField(lines, strings.SummaryLabelFilePath, data.FullFilePath, labelColWidth, valueWidth, UIColors.White, ConsoleColor.White);
            AddField(lines, strings.SummaryLabelFolderPath, data.FullFolderPath, labelColWidth, valueWidth, UIColors.Gray, ConsoleColor.Gray);
            if (!string.IsNullOrWhiteSpace(data.LogFilePath))
            {
                AddField(lines, strings.SummaryLabelLogPath, data.LogFilePath, labelColWidth, valueWidth, UIColors.Gray, ConsoleColor.Gray);
            }

            return lines;
        }

        private static List<IReadOnlyList<ColoredSegment>> BuildHashLines(
            SummaryData data,
            ConsoleStrings strings,
            int width,
            HashVerificationResult? verification = null)
        {
            var lines = new List<IReadOnlyList<ColoredSegment>>();
            int labelColWidth = strings.IsZhCn ? 14 : 16;
            int valueWidth = Math.Max(12, width - labelColWidth - 2);

            lines.Add(MakeSectionHeader(strings.SummarySectionHashes, width));

            if (verification is { HasExpected: true } ver && ver.Expected != null)
            {
                AddField(
                    lines,
                    strings.SummaryLabelExpectedHash,
                    ver.IsMatch ? strings.SummaryHashMatchYes : strings.SummaryHashMatchNo,
                    labelColWidth,
                    valueWidth,
                    ver.IsMatch ? UIColors.BrightGreen : UIColors.Red,
                    ver.IsMatch ? ConsoleColor.Green : ConsoleColor.Red,
                    bold: true);
                AddField(
                    lines,
                    strings.SummaryLabelExpectedHashValue,
                    $"{ver.Expected.Algorithm}: {ver.Expected.HexValue}",
                    labelColWidth,
                    valueWidth,
                    UIColors.Cyan,
                    ConsoleColor.Cyan);
                if (!string.IsNullOrWhiteSpace(ver.Expected.Source))
                {
                    AddField(
                        lines,
                        strings.SummaryLabelExpectedHashSource,
                        ver.Expected.Source,
                        labelColWidth,
                        valueWidth,
                        UIColors.Gray,
                        ConsoleColor.Gray);
                }
            }

            if (data.Hashes == null || data.Hashes.Count == 0)
            {
                lines.Add([new ColoredSegment(strings.SummaryHashesDisabled, Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray)]);
            }
            else
            {
                foreach (HashResult hash in data.Hashes)
                {
                    if (hash.Supported && !string.IsNullOrWhiteSpace(hash.Hex))
                    {
                        AddField(lines, hash.Algorithm, hash.Hex, labelColWidth, valueWidth, UIColors.Green, ConsoleColor.Green);
                    }
                    else
                    {
                        string reason = string.IsNullOrWhiteSpace(hash.Error) ? "Unsupported" : hash.Error;
                        AddField(lines, hash.Algorithm, strings.SummaryHashUnsupported(reason), labelColWidth, valueWidth, UIColors.Orange, ConsoleColor.Yellow);
                    }
                }
            }

            return lines;
        }

        private static List<IReadOnlyList<ColoredSegment>> BuildWorkerLines(
            SummaryData data,
            ConsoleStrings strings,
            int width)
        {
            if (data.Workers == null || data.Workers.Count == 0)
            {
                return
                [
                    MakeSectionHeader(strings.SummarySectionWorkers, width),
                    [new ColoredSegment(strings.SummaryNoWorkers, Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray)]
                ];
            }

            double maxShare = 0.0;
            foreach (WorkerStatistics w in data.Workers)
            {
                if (w.DidWork && w.SharePercentage > maxShare)
                {
                    maxShare = w.SharePercentage;
                }
            }

            int barScale = ResolveWorkerBarScale(maxShare);
            var lines = new List<IReadOnlyList<ColoredSegment>>
            {
                MakeSectionHeader(strings.SummarySectionWorkersWithScale(barScale), width)
            };

            int barWidth = width >= 56 ? 12 : 8;

            foreach (WorkerStatistics worker in data.Workers)
            {
                string idTag = $"#{worker.WorkerId:00} ";
                if (!worker.DidWork)
                {
                    lines.Add(
                    [
                        new ColoredSegment(idTag, Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                        new ColoredSegment($"[{new string('-', barWidth)}] ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                        new ColoredSegment("  0.0% ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                        new ColoredSegment(strings.WorkerIdleText, Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray)
                    ]);
                    continue;
                }

                double pct = Math.Clamp(worker.SharePercentage, 0.0, 100.0);
                double scaledRatio = Math.Clamp(pct / barScale, 0.0, 1.0);
                int filled = Math.Clamp((int)Math.Round(scaledRatio * barWidth), 0, barWidth);
                if (filled == 0 && worker.DownloadedBytes > 0)
                {
                    filled = 1;
                }

                int empty = barWidth - filled;

                string pctText = $"{pct,5:F1}% ";
                string sizeText = $"{worker.FormattedDownloadedSize,10}";
                string durationText = $"{FormatWorkerDuration(worker.ActiveDuration),5}";
                string metaText = $" {strings.SummaryWorkerChunksShort(worker.CompletedChunks)} {strings.SummaryWorkerStealsShort(worker.StolenTaskCount)} {durationText}";

                lines.Add(
                [
                    new ColoredSegment(idTag, Fg: UIColors.HtopCyan, Bold: true, FallbackFg: ConsoleColor.Cyan),
                    new ColoredSegment("[", Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray),
                    new ColoredSegment(new string('=', filled), Fg: UIColors.BrightGreen, Bold: true, FallbackFg: ConsoleColor.Green),
                    new ColoredSegment(new string('-', empty), Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                    new ColoredSegment("] ", Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray),
                    new ColoredSegment(pctText, Fg: UIColors.White, Bold: true, FallbackFg: ConsoleColor.White),
                    new ColoredSegment(sizeText, Fg: UIColors.Cyan, FallbackFg: ConsoleColor.Cyan),
                    new ColoredSegment(metaText, Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray)
                ]);
            }

            return lines;
        }

        internal static int ResolveWorkerBarScale(double maxSharePercentage)
        {
            if (maxSharePercentage <= 5.0) return 10;
            if (maxSharePercentage <= 10.0) return 15;
            if (maxSharePercentage <= 20.0) return 20;
            if (maxSharePercentage <= 30.0) return 30;
            if (maxSharePercentage <= 50.0) return 50;
            return 100;
        }

        private static string FormatWorkerDuration(TimeSpan duration)
        {
            int totalMinutes = (int)duration.TotalMinutes;
            return $"{totalMinutes:00}:{duration.Seconds:00}";
        }

        private static List<IReadOnlyList<ColoredSegment>> BuildDiagnosticsLines(
            SummaryData data,
            ConsoleStrings strings,
            int width)
        {
            var lines = new List<IReadOnlyList<ColoredSegment>>
            {
                MakeSectionHeader(strings.SummarySectionDiagnostics, width)
            };

            List<DiagnosticEvent> issues = data.Diagnostics?
                .Where(d => d.Severity is DiagnosticSeverity.Warning or DiagnosticSeverity.Error)
                .ToList() ?? [];

            if (issues.Count == 0)
            {
                lines.Add(
                [
                    new ColoredSegment(strings.SummaryNoDiagnostics, Fg: UIColors.Green, Bold: true, FallbackFg: ConsoleColor.Green)
                ]);
                return lines;
            }

            int warnCount = issues.Count(d => d.Severity == DiagnosticSeverity.Warning);
            int errCount = issues.Count(d => d.Severity == DiagnosticSeverity.Error);

            lines.Add(
            [
                new ColoredSegment(
                    strings.SummaryDiagnosticsCounts(warnCount, errCount),
                    Fg: errCount > 0 ? UIColors.Red : UIColors.Orange,
                    Bold: true,
                    FallbackFg: errCount > 0 ? ConsoleColor.Red : ConsoleColor.Yellow)
            ]);

            foreach (DiagnosticEvent diag in issues)
            {
                bool isErr = diag.Severity == DiagnosticSeverity.Error;
                string badge = isErr ? "[ERR] " : "[WRN] ";
                string timeStr = $"{diag.Time.ToLocalTime():HH:mm:ss} ";
                string context = diag.HttpStatusCode.HasValue
                    ? $"(HTTP {diag.HttpStatusCode.Value}) "
                    : string.Empty;
                string chunkPart = diag.ChunkIndex.HasValue
                    ? $"[#{diag.ChunkIndex.Value}] "
                    : string.Empty;

                string body = $"{context}{chunkPart}{strings.FormatDiagnosticMessage(diag)}";
                int prefixWidth = TextWidth.Measure(timeStr) + TextWidth.Measure(badge);
                int bodyWidth = Math.Max(12, width - prefixWidth);
                IReadOnlyList<string> wrapped = TextWidth.Wrap(body, bodyWidth);

                for (int i = 0; i < wrapped.Count; i++)
                {
                    if (i == 0)
                    {
                        lines.Add(
                        [
                            new ColoredSegment(timeStr, Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                            new ColoredSegment(badge, Fg: isErr ? UIColors.Red : UIColors.Orange, Bold: true, FallbackFg: isErr ? ConsoleColor.Red : ConsoleColor.Yellow),
                            new ColoredSegment(wrapped[i], Fg: UIColors.White, FallbackFg: ConsoleColor.White)
                        ]);
                    }
                    else
                    {
                        lines.Add(
                        [
                            new ColoredSegment(new string(' ', prefixWidth)),
                            new ColoredSegment(wrapped[i], Fg: UIColors.White, FallbackFg: ConsoleColor.White)
                        ]);
                    }
                }
            }

            return lines;
        }

        private static List<HtopItem> BuildBarItems(
            SummaryData data,
            RenderState state,
            ConsoleStrings strings)
        {
            if (state.IsViewingErrorDetails)
            {
                return
                [
                    new HtopItem("C", strings.SummaryErrorDetailsBarCopy, "error_details_copy", Enabled: true),
                    new HtopItem("Esc", strings.SummaryErrorDetailsBarBack, "error_details_back", Enabled: true)
                ];
            }

            if (state.ConfirmingDelete)
            {
                return
                [
                    new HtopItem("Y", strings.SummaryBarConfirmDelete, "confirm_delete", Enabled: true),
                    new HtopItem("N", strings.SummaryBarCancelDelete, "cancel_delete", Enabled: true)
                ];
            }

            if (state.ConfirmingRedownload)
            {
                return
                [
                    new HtopItem("K", strings.SummaryBarRedownloadKeep, "redownload_keep", Enabled: true),
                    new HtopItem("O", strings.SummaryBarRedownloadOverwrite, "redownload_overwrite", Enabled: true),
                    new HtopItem("Esc", strings.SummaryBarCancelRedownload, "cancel_redownload", Enabled: true)
                ];
            }

            bool fileExists = FileExistsSafe(data.FullFilePath);
            bool folderExists = DirectoryExistsSafe(data.FullFolderPath);
            bool logExists = FileExistsSafe(data.LogFilePath);

            var items = new List<HtopItem>
            {
                new("Enter", strings.SummaryBarDone, "done", Enabled: true),
                new("O", strings.SummaryBarOpenFile, "open_file", Enabled: fileExists),
                new("D", strings.SummaryBarOpenFolder, "open_folder", Enabled: folderExists),
                new("Del", strings.SummaryBarDelete, "delete", Enabled: fileExists),
                new("R", strings.SummaryBarRedownload, "redownload", Enabled: true),
                new("L", strings.SummaryBarShowLog, "show_log", Enabled: logExists)
            };

            if (data.IsSuccess && data.Hashes is { Count: > 0 })
            {
                items.Add(new HtopItem("V", strings.SummaryBarVerifyPaste, "verify_paste", Enabled: true));
            }

            if (HasErrorDetails(data))
            {
                items.Add(new HtopItem("E", strings.SummaryBarErrorDetails, "error_details", Enabled: true));
            }

            items.Add(new HtopItem(HtopBar.CtrlShortcut("Q"), strings.SummaryBarQuit, "quit", Enabled: true));
            return items;
        }

        private static string BuildErrorDetailsText(SummaryData data)
        {
            if (data.FailureException != null)
            {
                return $"Exception: {data.FailureException}";
            }

            if (!string.IsNullOrWhiteSpace(data.FailureAdvice?.RawMessage))
            {
                return data.FailureAdvice.RawMessage;
            }

            return data.Task.ErrorMessage ?? string.Empty;
        }

        private static void RenderErrorDetailsView(
            SummaryData data,
            ConsoleStrings strings,
            int width,
            int bodyStartRow,
            int contentBottomRow,
            RenderState state)
        {
            state.ScrollbarCol = width - 1;
            state.ContentStartRow = bodyStartRow;

            int viewportRows = Math.Max(1, contentBottomRow - bodyStartRow);
            state.ViewportRows = viewportRows;

            int contentWidth = Math.Max(20, width - 2);
            var lines = new List<IReadOnlyList<ColoredSegment>>
            {
                Array.Empty<ColoredSegment>(),
                MakeSectionHeader(strings.SummaryErrorDetailsTitle(data.Task.FileName ?? Path.GetFileName(data.FullFilePath)), contentWidth)
            };

            string rawText = BuildErrorDetailsText(data);
            if (string.IsNullOrWhiteSpace(rawText))
            {
                lines.Add([new ColoredSegment(strings.SummaryErrorDetailsEmptyNotice, Fg: UIColors.Yellow, FallbackFg: ConsoleColor.Yellow)]);
            }
            else
            {
                foreach (string rawLine in rawText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
                {
                    if (string.IsNullOrEmpty(rawLine))
                    {
                        lines.Add(Array.Empty<ColoredSegment>());
                        continue;
                    }

                    foreach (string wrapped in TextWidth.Wrap(rawLine, contentWidth))
                    {
                        lines.Add(HighlightExceptionLine(wrapped));
                    }
                }
            }

            state.ErrorDetailsTotalLines = lines.Count;
            int maxScroll = Math.Max(0, lines.Count - viewportRows);
            state.ErrorDetailsScrollOffset = Math.Clamp(state.ErrorDetailsScrollOffset, 0, maxScroll);

            ComputeScrollbar(lines.Count, viewportRows, state.ErrorDetailsScrollOffset, out bool showBar, out int thumbStart, out int thumbSize);

            for (int r = 0; r < viewportRows; r++)
            {
                int screenRow = bodyStartRow + r;
                int idx = state.ErrorDetailsScrollOffset + r;
                if (idx < lines.Count)
                {
                    var rowSegs = new List<ColoredSegment>(lines[idx].Count + 1) { new(" ") };
                    rowSegs.AddRange(lines[idx]);
                    AnsiWriter.WriteAt(0, screenRow, rowSegs, width - 1, padRight: true);
                }
                else
                {
                    AnsiWriter.ClearRow(screenRow, width - 1);
                }

                bool isThumb = r >= thumbStart && r < thumbStart + thumbSize;
                WriteScrollbarCell(width - 1, screenRow, showBar, isThumb, focused: true);
            }
        }

        private static IReadOnlyList<ColoredSegment> HighlightExceptionLine(string line)
        {
            string trimmed = line.TrimStart();
            if (trimmed.StartsWith("Exception:", StringComparison.Ordinal))
            {
                int firstColon = line.IndexOf(':');
                string prefix = line[..(firstColon + 1)];
                string rest = line[(firstColon + 1)..];
                int secondColon = rest.IndexOf(':');
                if (secondColon > 0)
                {
                    return
                    [
                        new ColoredSegment(prefix, Fg: UIColors.Yellow, Bold: true, FallbackFg: ConsoleColor.Yellow),
                        new ColoredSegment(rest[..secondColon], Fg: UIColors.Red, Bold: true, FallbackFg: ConsoleColor.Red),
                        new ColoredSegment(rest[secondColon..], Fg: UIColors.White, FallbackFg: ConsoleColor.White)
                    ];
                }

                return [new ColoredSegment(line, Fg: UIColors.Red, Bold: true, FallbackFg: ConsoleColor.Red)];
            }

            if (trimmed.StartsWith("--->", StringComparison.Ordinal) ||
                trimmed.StartsWith("--- End of", StringComparison.Ordinal))
            {
                return [new ColoredSegment(line, Fg: UIColors.Orange, Bold: true, FallbackFg: ConsoleColor.DarkYellow)];
            }

            if (trimmed.StartsWith("at ", StringComparison.Ordinal))
            {
                int inIdx = line.IndexOf(" in ", StringComparison.Ordinal);
                if (inIdx > 0)
                {
                    string methodPart = line[..inIdx];
                    string locationPart = line[inIdx..];
                    int lineMarkerIdx = locationPart.LastIndexOf(":line ", StringComparison.Ordinal);
                    if (lineMarkerIdx > 0)
                    {
                        return
                        [
                            new ColoredSegment(methodPart, Fg: UIColors.Cyan, FallbackFg: ConsoleColor.Cyan),
                            new ColoredSegment(locationPart[..lineMarkerIdx], Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray),
                            new ColoredSegment(locationPart[lineMarkerIdx..], Fg: UIColors.Yellow, FallbackFg: ConsoleColor.Yellow)
                        ];
                    }

                    return
                    [
                        new ColoredSegment(methodPart, Fg: UIColors.Cyan, FallbackFg: ConsoleColor.Cyan),
                        new ColoredSegment(locationPart, Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray)
                    ];
                }

                return [new ColoredSegment(line, Fg: UIColors.Cyan, FallbackFg: ConsoleColor.Cyan)];
            }

            return [new ColoredSegment(line, Fg: UIColors.White, FallbackFg: ConsoleColor.White)];
        }

        private static IReadOnlyList<ColoredSegment> MakeSectionHeader(string title, int width)
        {
            string label = $"── {title} ";
            int remaining = Math.Max(0, width - TextWidth.Measure(label));
            return
            [
                new ColoredSegment(label, Fg: UIColors.Yellow, Bold: true, FallbackFg: ConsoleColor.Yellow),
                new ColoredSegment(new string('─', remaining), Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray)
            ];
        }

        private static void AddField(
            List<IReadOnlyList<ColoredSegment>> lines,
            string label,
            string value,
            int labelColWidth,
            int valueWidth,
            Rgb fg,
            ConsoleColor fallbackFg,
            bool bold = false)
        {
            string labelPart = TextWidth.Fit(label, labelColWidth, padRight: true) + ": ";
            IReadOnlyList<string> wrapped = TextWidth.Wrap(value ?? string.Empty, valueWidth);
            if (wrapped.Count == 0)
            {
                lines.Add([new ColoredSegment(labelPart, Fg: UIColors.HtopCyan, Bold: true, FallbackFg: ConsoleColor.Cyan)]);
                return;
            }

            for (int i = 0; i < wrapped.Count; i++)
            {
                lines.Add(
                [
                    i == 0
                        ? new ColoredSegment(labelPart, Fg: UIColors.HtopCyan, Bold: true, FallbackFg: ConsoleColor.Cyan)
                        : new ColoredSegment(new string(' ', labelColWidth + 2)),
                    new ColoredSegment(wrapped[i], Fg: fg, Bold: bold, FallbackFg: fallbackFg)
                ]);
            }
        }

        private static void ComputeScrollbar(
            int totalLines,
            int viewportRows,
            int scrollOffset,
            out bool showBar,
            out int thumbStart,
            out int thumbSize)
        {
            showBar = totalLines > viewportRows && viewportRows > 0;
            if (!showBar)
            {
                thumbStart = 0;
                thumbSize = viewportRows;
                return;
            }

            int maxScroll = Math.Max(1, totalLines - viewportRows);
            thumbSize = Math.Max(1, (int)Math.Round((double)viewportRows * viewportRows / totalLines));
            thumbStart = (int)Math.Round((double)scrollOffset / maxScroll * (viewportRows - thumbSize));
        }

        private static void WriteScrollbarCell(int col, int row, bool showBar, bool isThumb, bool focused)
        {
            if (!showBar)
            {
                AnsiWriter.WriteAt(col, row, [new ColoredSegment(" ")], 1);
                return;
            }

            Rgb thumbColor = focused ? UIColors.HtopCyan : UIColors.Gray;
            ConsoleColor thumbFallback = focused ? ConsoleColor.Cyan : ConsoleColor.Gray;

            AnsiWriter.WriteAt(
                col,
                row,
                [
                    new ColoredSegment(
                        isThumb ? "█" : "│",
                        Fg: isThumb ? thumbColor : UIColors.DarkGray,
                        FallbackFg: isThumb ? thumbFallback : ConsoleColor.DarkGray)
                ],
                1);
        }

    }
}
