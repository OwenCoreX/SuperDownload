using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.ConsoleApp.Persistence;
using SuperDownload.Core.Helpers;

namespace SuperDownload.ConsoleApp.UI
{
    public static partial class HistoryScreen
    {
        private static void Render(ScreenState state, bool isZh)
        {
            GetWindowSize(out int width, out int height);

            // 1. Top title bar
            string titleText = isZh
                ? $"SuperDownload - 下载历史记录 ({state.Entries.Count} 条)"
                : $"SuperDownload - Download History ({state.Entries.Count} entries)";
            AnsiWriter.WriteAt(0, 0, HtopBar.Title(titleText, width), width, padRight: true);

            // 2. Bottom htop action bar
            List<HtopItem> barItems = BuildBarItems(state, isZh);
            IReadOnlyList<IReadOnlyList<ColoredSegment>> barRows = HtopBar.Layout(
                barItems,
                width,
                out IReadOnlyList<HtopHitbox> hitboxes,
                hoveredActionId: state.HoveredBarActionId);
            int barHeight = Math.Max(1, barRows.Count);
            int bottomBarStartRow = Math.Max(3, height - barHeight);
            state.BottomBarStartRow = bottomBarStartRow;
            state.Hitboxes = hitboxes;

            // Optional 1-row status or delete-confirmation notice directly above the bottom bar
            int contentBottomRow = bottomBarStartRow;
            bool hasNoticeRow = (state.ConfirmingDelete || !string.IsNullOrWhiteSpace(state.StatusMessage)) && bottomBarStartRow >= 4;
            if (hasNoticeRow)
            {
                contentBottomRow = bottomBarStartRow - 1;
            }

            // 3. Body: Detail view or Table view
            if (state.ShowDetail && state.SelectedEntry != null)
            {
                RenderDetailView(state, state.SelectedEntry, width, contentBottomRow, isZh);
            }
            else
            {
                RenderTableView(state, width, contentBottomRow, isZh);
            }

            // 4. Notice / delete confirmation row
            if (hasNoticeRow)
            {
                if (state.ConfirmingDelete && state.SelectedEntry != null)
                {
                    string prompt = isZh
                        ? $" 确认删除历史记录 \"{state.SelectedEntry.FileName}\"？(仅移除记录，不删除本地文件) [Y] 确认 / [N] 取消"
                        : $" Delete history entry \"{state.SelectedEntry.FileName}\"? (Record only; file on disk is kept) [Y] Yes / [N] No";
                    AnsiWriter.WriteAt(
                        0,
                        contentBottomRow,
                        [
                            new ColoredSegment(
                                TextWidth.Fit(TextWidth.Ellipsize(prompt, width), width, padRight: true),
                                Fg: UIColors.Yellow,
                                Bg: DangerConfirmBg,
                                Bold: true,
                                FallbackFg: ConsoleColor.Yellow,
                                FallbackBg: ConsoleColor.DarkRed)
                        ],
                        width,
                        padRight: true);
                }
                else if (!string.IsNullOrWhiteSpace(state.StatusMessage))
                {
                    string notice = " " + state.StatusMessage;
                    AnsiWriter.WriteAt(
                        0,
                        contentBottomRow,
                        [
                            new ColoredSegment(
                                TextWidth.Fit(TextWidth.Ellipsize(notice, width), width, padRight: true),
                                Fg: state.StatusColor,
                                Bg: StatusNoticeBg,
                                Bold: false,
                                FallbackFg: AnsiWriter.ApproximateConsoleColor(state.StatusColor),
                                FallbackBg: ConsoleColor.Black)
                        ],
                        width,
                        padRight: true);
                }
            }

            // 5. Render bottom htop bar
            for (int i = 0; i < barRows.Count; i++)
            {
                int row = bottomBarStartRow + i;
                if (row < height)
                {
                    AnsiWriter.WriteAt(0, row, barRows[i], width, padRight: true);
                }
            }
        }

        private static void RenderTableView(ScreenState state, int width, int contentBottomRow, bool isZh)
        {
            int contentWidth = Math.Max(10, width - 1); // reserve 1 col for right scrollbar
            state.ScrollbarCol = width - 1;
            TableColumnLayout cols = ComputeColumnLayout(contentWidth);

            // Row 1: Table Header
            IReadOnlyList<ColoredSegment> headerSegs = BuildTableHeader(cols, contentWidth, isZh);
            AnsiWriter.WriteAt(0, 1, headerSegs, contentWidth, padRight: true, padBg: TableHeaderBg);
            AnsiWriter.WriteAt(
                width - 1,
                1,
                [new ColoredSegment(" ", Bg: TableHeaderBg, FallbackBg: ConsoleColor.DarkBlue)],
                1);

            int startRow = 2;
            int viewportRows = Math.Max(1, contentBottomRow - startRow);
            state.TableContentStartRow = startRow;
            state.ViewportRows = viewportRows;

            if (state.Entries.Count == 0)
            {
                string emptyMsg = isZh
                    ? "暂无下载历史记录。完成或失败的下载任务将自动记录于此。"
                    : "No download history entries yet. Completed or failed downloads will appear here.";
                int midRow = startRow + viewportRows / 2;

                for (int r = 0; r < viewportRows; r++)
                {
                    int screenRow = startRow + r;
                    if (screenRow == midRow)
                    {
                        int msgCols = TextWidth.Measure(emptyMsg);
                        int padLeft = Math.Max(0, (contentWidth - msgCols) / 2);
                        string centered = new string(' ', padLeft) + emptyMsg;
                        AnsiWriter.WriteAt(
                            0,
                            screenRow,
                            [new ColoredSegment(TextWidth.Ellipsize(centered, contentWidth), Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray)],
                            width,
                            padRight: true);
                    }
                    else
                    {
                        AnsiWriter.ClearRow(screenRow, width);
                    }
                }

                return;
            }

            state.SelectedIndex = Math.Clamp(state.SelectedIndex, 0, state.Entries.Count - 1);
            EnsureSelectionVisible(state);

            ComputeScrollbar(state.Entries.Count, viewportRows, state.TableScrollOffset, out bool showBar, out int thumbStart, out int thumbSize);

            for (int r = 0; r < viewportRows; r++)
            {
                int screenRow = startRow + r;
                int idx = state.TableScrollOffset + r;

                if (idx < state.Entries.Count)
                {
                    DownloadHistoryEntry entry = state.Entries[idx];
                    bool isSelected = idx == state.SelectedIndex;
                    IReadOnlyList<ColoredSegment> rowSegs = BuildTableRow(entry, cols, isSelected, isZh);
                    AnsiWriter.WriteAt(
                        0,
                        screenRow,
                        rowSegs,
                        contentWidth,
                        padRight: true,
                        padBg: isSelected ? SelectedRowBg : null);
                }
                else
                {
                    AnsiWriter.WriteAt(0, screenRow, Array.Empty<ColoredSegment>(), contentWidth, padRight: true);
                }

                WriteScrollbarCell(width - 1, screenRow, showBar, r >= thumbStart && r < thumbStart + thumbSize);
            }
        }

        private static void RenderDetailView(
            ScreenState state,
            DownloadHistoryEntry entry,
            int width,
            int contentBottomRow,
            bool isZh)
        {
            int contentWidth = Math.Max(10, width - 2); // 1 left margin + 1 right scrollbar
            state.ScrollbarCol = width - 1;

            // Row 1: Detail header
            string headerText = isZh
                ? $" ▸ 任务详情: {entry.FileName}  (按 Enter 或 Esc 返回列表)"
                : $" ▸ Entry Detail: {entry.FileName}  (Press Enter or Esc to return to list)";
            AnsiWriter.WriteAt(
                0,
                1,
                [
                    new ColoredSegment(
                        TextWidth.Fit(TextWidth.Ellipsize(headerText, width), width, padRight: true),
                        Fg: UIColors.White,
                        Bg: DetailHeaderBg,
                        Bold: true,
                        FallbackFg: ConsoleColor.White,
                        FallbackBg: ConsoleColor.DarkBlue)
                ],
                width,
                padRight: true);

            List<IReadOnlyList<ColoredSegment>> lines = BuildDetailLines(entry, contentWidth, isZh);

            int startRow = 2;
            int viewportRows = Math.Max(1, contentBottomRow - startRow);
            state.TableContentStartRow = startRow;
            state.ViewportRows = viewportRows;
            state.DetailTotalLines = lines.Count;

            int maxScroll = Math.Max(0, lines.Count - viewportRows);
            state.DetailScrollOffset = Math.Clamp(state.DetailScrollOffset, 0, maxScroll);

            ComputeScrollbar(lines.Count, viewportRows, state.DetailScrollOffset, out bool showBar, out int thumbStart, out int thumbSize);

            for (int r = 0; r < viewportRows; r++)
            {
                int screenRow = startRow + r;
                int lineIdx = state.DetailScrollOffset + r;

                if (lineIdx < lines.Count)
                {
                    var segs = new List<ColoredSegment>(lines[lineIdx].Count + 1) { new(" ") };
                    segs.AddRange(lines[lineIdx]);
                    AnsiWriter.WriteAt(0, screenRow, segs, width - 1, padRight: true);
                }
                else
                {
                    AnsiWriter.WriteAt(0, screenRow, Array.Empty<ColoredSegment>(), width - 1, padRight: true);
                }

                WriteScrollbarCell(width - 1, screenRow, showBar, r >= thumbStart && r < thumbStart + thumbSize);
            }
        }

        private static TableColumnLayout ComputeColumnLayout(int availableWidth)
        {
            // Columns: [Marker+Status] [FileName] [Size] [AvgSpeed?] [Hash/Verify?] [Timestamp]
            const int statusWidth = 4; // " ▸✓ " or "  ✓ "
            const int sizeWidth = 11;
            bool showSpeed = availableWidth >= 72;
            bool showHash = availableWidth >= 92;
            bool compactTime = availableWidth < 82;

            int speedWidth = showSpeed ? 13 : 0;
            int hashWidth = showHash ? 12 : 0;
            int timeWidth = compactTime ? 12 : 17;

            int separators = 1 + 1 + (showSpeed ? 1 : 0) + (showHash ? 1 : 0) + 1;
            int fixedWidth = statusWidth + sizeWidth + speedWidth + hashWidth + timeWidth + separators;
            int fileNameWidth = Math.Max(12, availableWidth - fixedWidth);

            return new TableColumnLayout(
                StatusWidth: statusWidth,
                FileNameWidth: fileNameWidth,
                SizeWidth: sizeWidth,
                SpeedWidth: speedWidth,
                HashWidth: hashWidth,
                TimeWidth: timeWidth,
                ShowSpeed: showSpeed,
                ShowHash: showHash,
                CompactTime: compactTime);
        }

        private static IReadOnlyList<ColoredSegment> BuildTableHeader(TableColumnLayout cols, int contentWidth, bool isZh)
        {
            var segs = new List<ColoredSegment>(12);

            void AddCol(string text, int colWidth)
            {
                segs.Add(new ColoredSegment(
                    TextWidth.Fit(TextWidth.Ellipsize(text, colWidth), colWidth, padRight: true),
                    Fg: UIColors.White,
                    Bg: TableHeaderBg,
                    Bold: true,
                    FallbackFg: ConsoleColor.White,
                    FallbackBg: ConsoleColor.DarkBlue));
            }

            void AddGap()
            {
                segs.Add(new ColoredSegment(" ", Bg: TableHeaderBg, FallbackBg: ConsoleColor.DarkBlue));
            }

            AddCol(isZh ? "状态" : " ST", cols.StatusWidth);
            AddGap();
            AddCol(isZh ? "文件名" : "File Name", cols.FileNameWidth);
            AddGap();
            AddCol(isZh ? "大小" : "Size", cols.SizeWidth);

            if (cols.ShowSpeed)
            {
                AddGap();
                AddCol(isZh ? "平均速度" : "Avg Speed", cols.SpeedWidth);
            }

            if (cols.ShowHash)
            {
                AddGap();
                AddCol(isZh ? "校验/哈希" : "Hash/Verify", cols.HashWidth);
            }

            AddGap();
            AddCol(isZh ? "时间" : "Timestamp", cols.TimeWidth);

            return segs;
        }

        private static IReadOnlyList<ColoredSegment> BuildTableRow(
            DownloadHistoryEntry entry,
            TableColumnLayout cols,
            bool isSelected,
            bool isZh)
        {
            Rgb? bg = isSelected ? SelectedRowBg : null;
            ConsoleColor? fallbackBg = isSelected ? ConsoleColor.DarkBlue : null;

            var segs = new List<ColoredSegment>(14);

            // 1. Status cell
            string marker = isSelected ? "▸" : " ";
            string statusIcon = entry.IsSuccess ? (entry.HasHtmlWarning ? "⚠" : "✓") : "✗";
            Rgb statusFg = !entry.IsSuccess
                ? UIColors.Red
                : entry.HasHtmlWarning
                    ? UIColors.Yellow
                    : UIColors.BrightGreen;
            ConsoleColor statusFallback = !entry.IsSuccess
                ? ConsoleColor.Red
                : entry.HasHtmlWarning
                    ? ConsoleColor.Yellow
                    : ConsoleColor.Green;

            segs.Add(new ColoredSegment(
                $" {marker}",
                Fg: isSelected ? UIColors.HtopCyan : UIColors.DarkGray,
                Bg: bg,
                Bold: isSelected,
                FallbackFg: isSelected ? ConsoleColor.Cyan : ConsoleColor.DarkGray,
                FallbackBg: fallbackBg));
            segs.Add(new ColoredSegment(
                TextWidth.Fit(statusIcon, Math.Max(1, cols.StatusWidth - 2), padRight: true),
                Fg: statusFg,
                Bg: bg,
                Bold: true,
                FallbackFg: statusFallback,
                FallbackBg: fallbackBg));

            void AddGap() => segs.Add(new ColoredSegment(" ", Bg: bg, FallbackBg: fallbackBg));

            // 2. FileName
            AddGap();
            string displayName = string.IsNullOrWhiteSpace(entry.FileName) ? "(unnamed)" : entry.FileName;
            segs.Add(new ColoredSegment(
                TextWidth.Fit(TextWidth.Ellipsize(displayName, cols.FileNameWidth), cols.FileNameWidth, padRight: true),
                Fg: isSelected ? UIColors.White : (entry.IsSuccess ? UIColors.White : UIColors.Gray),
                Bg: bg,
                Bold: isSelected,
                FallbackFg: isSelected ? ConsoleColor.White : ConsoleColor.Gray,
                FallbackBg: fallbackBg));

            // 3. Size
            AddGap();
            long sizeBytes = entry.TotalBytes > 0 ? entry.TotalBytes : entry.DownloadedBytes;
            string sizeText = sizeBytes > 0
                ? FileHelper.ToReadableFileSize(sizeBytes)
                : (isZh ? "未知" : "Unknown");
            segs.Add(new ColoredSegment(
                TextWidth.Fit(TextWidth.Ellipsize(sizeText, cols.SizeWidth), cols.SizeWidth, padRight: true),
                Fg: UIColors.Cyan,
                Bg: bg,
                Bold: isSelected,
                FallbackFg: ConsoleColor.Cyan,
                FallbackBg: fallbackBg));

            // 4. Avg Speed
            if (cols.ShowSpeed)
            {
                AddGap();
                string speedText = entry.AverageSpeedBps > 0
                    ? FileHelper.FormatSpeed(entry.AverageSpeedBps)
                    : "-";
                segs.Add(new ColoredSegment(
                    TextWidth.Fit(TextWidth.Ellipsize(speedText, cols.SpeedWidth), cols.SpeedWidth, padRight: true),
                    Fg: entry.AverageSpeedBps > 0 ? UIColors.Green : UIColors.DarkGray,
                    Bg: bg,
                    Bold: isSelected,
                    FallbackFg: entry.AverageSpeedBps > 0 ? ConsoleColor.Green : ConsoleColor.DarkGray,
                    FallbackBg: fallbackBg));
            }

            // 5. Hash / Verify
            if (cols.ShowHash)
            {
                AddGap();
                (string hashLabel, Rgb hashFg, ConsoleColor hashFallback) = FormatHashCell(entry);
                segs.Add(new ColoredSegment(
                    TextWidth.Fit(TextWidth.Ellipsize(hashLabel, cols.HashWidth), cols.HashWidth, padRight: true),
                    Fg: hashFg,
                    Bg: bg,
                    Bold: isSelected || hashLabel is "MATCH" or "MISMATCH",
                    FallbackFg: hashFallback,
                    FallbackBg: fallbackBg));
            }

            // 6. Timestamp
            AddGap();
            string tsText = entry.TimestampUtc.ToLocalTime().ToString(
                cols.CompactTime ? "MM-dd HH:mm" : "yyyy-MM-dd HH:mm");
            segs.Add(new ColoredSegment(
                TextWidth.Fit(tsText, cols.TimeWidth, padRight: true),
                Fg: isSelected ? UIColors.White : UIColors.Gray,
                Bg: bg,
                Bold: isSelected,
                FallbackFg: isSelected ? ConsoleColor.White : ConsoleColor.Gray,
                FallbackBg: fallbackBg));

            return segs;
        }

        private static (string Label, Rgb Fg, ConsoleColor Fallback) FormatHashCell(DownloadHistoryEntry entry)
        {
            if (string.Equals(entry.HashVerificationStatus, "Match", StringComparison.OrdinalIgnoreCase))
            {
                return ("MATCH", UIColors.BrightGreen, ConsoleColor.Green);
            }

            if (string.Equals(entry.HashVerificationStatus, "Mismatch", StringComparison.OrdinalIgnoreCase))
            {
                return ("MISMATCH", UIColors.Red, ConsoleColor.Red);
            }

            if (entry.Hashes is { Count: > 0 })
            {
                string? firstHash = null;
                if (entry.Hashes.TryGetValue("SHA256", out string? sha256) && !string.IsNullOrWhiteSpace(sha256))
                {
                    firstHash = sha256;
                }
                else
                {
                    foreach (string val in entry.Hashes.Values)
                    {
                        if (!string.IsNullOrWhiteSpace(val))
                        {
                            firstHash = val;
                            break;
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(firstHash))
                {
                    string prefix = firstHash.Length > 10 ? firstHash[..10] : firstHash;
                    return (prefix, UIColors.Cyan, ConsoleColor.Cyan);
                }
            }

            return ("-", UIColors.DarkGray, ConsoleColor.DarkGray);
        }

        private static List<IReadOnlyList<ColoredSegment>> BuildDetailLines(
            DownloadHistoryEntry entry,
            int contentWidth,
            bool isZh)
        {
            var lines = new List<IReadOnlyList<ColoredSegment>>();

            void AddBlank() => lines.Add(Array.Empty<ColoredSegment>());

            void AddSection(string title)
            {
                lines.Add([new ColoredSegment($"── {title} ", Fg: UIColors.HtopCyan, Bold: true, FallbackFg: ConsoleColor.Cyan)]);
            }

            void AddKeyValue(string label, string value, Rgb? valueFg = null, ConsoleColor? valueFallback = null, bool boldValue = false)
            {
                string prefix = $"{label}: ";
                int prefixWidth = TextWidth.Measure(prefix);
                int valueBudget = Math.Max(12, contentWidth - prefixWidth);
                IReadOnlyList<string> wrapped = TextWidth.Wrap(value, valueBudget);
                if (wrapped.Count == 0)
                {
                    wrapped = ["-"];
                }

                for (int i = 0; i < wrapped.Count; i++)
                {
                    if (i == 0)
                    {
                        lines.Add(
                        [
                            new ColoredSegment(prefix, Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray),
                            new ColoredSegment(wrapped[i], Fg: valueFg ?? UIColors.White, Bold: boldValue, FallbackFg: valueFallback ?? ConsoleColor.White)
                        ]);
                    }
                    else
                    {
                        lines.Add(
                        [
                            new ColoredSegment(new string(' ', prefixWidth)),
                            new ColoredSegment(wrapped[i], Fg: valueFg ?? UIColors.White, Bold: boldValue, FallbackFg: valueFallback ?? ConsoleColor.White)
                        ]);
                    }
                }
            }

            AddSection(isZh ? "基本信息" : "General");
            AddKeyValue(
                isZh ? "状态" : "Status",
                !entry.IsSuccess
                    ? (isZh ? "✗ 下载失败" : "✗ Failed")
                    : entry.HasHtmlWarning
                        ? (isZh ? "⚠ 下载完成（检测到 HTML 网页）" : "⚠ Success (HTML webpage warning)")
                        : (isZh ? "✓ 下载成功" : "✓ Success"),
                !entry.IsSuccess
                    ? UIColors.Red
                    : entry.HasHtmlWarning
                        ? UIColors.Yellow
                        : UIColors.BrightGreen,
                !entry.IsSuccess
                    ? ConsoleColor.Red
                    : entry.HasHtmlWarning
                        ? ConsoleColor.Yellow
                        : ConsoleColor.Green,
                boldValue: true);
            AddKeyValue(isZh ? "文件名" : "File Name", string.IsNullOrWhiteSpace(entry.FileName) ? "-" : entry.FileName);
            AddKeyValue(isZh ? "时间" : "Timestamp", entry.TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz"));

            long total = entry.TotalBytes > 0 ? entry.TotalBytes : entry.DownloadedBytes;
            string sizeStr = entry.TotalBytes > 0 && entry.DownloadedBytes != entry.TotalBytes
                ? $"{FileHelper.ToReadableFileSize(entry.DownloadedBytes)} / {FileHelper.ToReadableFileSize(entry.TotalBytes)}"
                : FileHelper.ToReadableFileSize(total);
            AddKeyValue(isZh ? "大小" : "Size", sizeStr, UIColors.Cyan, ConsoleColor.Cyan);
            AddKeyValue(
                isZh ? "平均速度" : "Avg Speed",
                entry.AverageSpeedBps > 0 ? FileHelper.FormatSpeedWithBandwidth(entry.AverageSpeedBps) : "-",
                UIColors.Green,
                ConsoleColor.Green);
            AddKeyValue(
                isZh ? "耗时" : "Duration",
                entry.DurationMs > 0 ? TimeSpan.FromMilliseconds(entry.DurationMs).ToString(@"hh\:mm\:ss\.fff") : "-");

            bool existsOnDisk = FileExistsSafe(entry.DestinationPath);
            string diskTag = existsOnDisk
                ? (isZh ? " [文件存在]" : " [Exists]")
                : (isZh ? " [文件不存在]" : " [Missing]");
            AddKeyValue(
                isZh ? "保存路径" : "Destination",
                $"{entry.DestinationPath}{diskTag}",
                existsOnDisk ? UIColors.White : UIColors.Yellow,
                existsOnDisk ? ConsoleColor.White : ConsoleColor.Yellow);

            AddBlank();
            AddSection(isZh ? "下载链接" : "URLs");
            AddKeyValue(isZh ? "主链接" : "Primary URL", string.IsNullOrWhiteSpace(entry.Url) ? "-" : entry.Url, UIColors.Blue, ConsoleColor.Cyan);

            if (entry.MirrorUrls is { Count: > 0 })
            {
                for (int i = 0; i < entry.MirrorUrls.Count; i++)
                {
                    AddKeyValue(
                        isZh ? $"镜像 #{i + 1}" : $"Mirror #{i + 1}",
                        entry.MirrorUrls[i],
                        UIColors.Cyan,
                        ConsoleColor.Cyan);
                }
            }

            AddBlank();
            AddSection(isZh ? "哈希与校验" : "Hashes & Verification");
            (Rgb verifyFg, ConsoleColor verifyFallback) = entry.HashVerificationStatus.ToLowerInvariant() switch
            {
                "match" => (UIColors.BrightGreen, ConsoleColor.Green),
                "mismatch" => (UIColors.Red, ConsoleColor.Red),
                _ => (UIColors.Gray, ConsoleColor.Gray)
            };
            AddKeyValue(
                isZh ? "校验状态" : "Verification",
                entry.HashVerificationStatus,
                verifyFg,
                verifyFallback,
                boldValue: entry.HashVerificationStatus is "Match" or "Mismatch");

            if (!string.IsNullOrWhiteSpace(entry.ExpectedHashValue))
            {
                string alg = string.IsNullOrWhiteSpace(entry.ExpectedHashAlgorithm) ? "Expected" : entry.ExpectedHashAlgorithm;
                AddKeyValue(isZh ? $"期望 ({alg})" : $"Expected ({alg})", entry.ExpectedHashValue, UIColors.Yellow, ConsoleColor.Yellow);
            }

            if (entry.Hashes is { Count: > 0 })
            {
                foreach (KeyValuePair<string, string> kv in entry.Hashes)
                {
                    AddKeyValue(kv.Key, kv.Value, UIColors.Cyan, ConsoleColor.Cyan);
                }
            }
            else
            {
                lines.Add([new ColoredSegment(isZh ? "  (无哈希记录)" : "  (No hashes recorded)", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray)]);
            }

            if (!string.IsNullOrWhiteSpace(entry.ErrorSummary))
            {
                AddBlank();
                AddSection(isZh ? "错误摘要" : "Error Summary");
                IReadOnlyList<string> errLines = TextWidth.Wrap(entry.ErrorSummary, Math.Max(12, contentWidth - 2));
                foreach (string errLine in errLines)
                {
                    lines.Add([new ColoredSegment($"  {errLine}", Fg: UIColors.Red, FallbackFg: ConsoleColor.Red)]);
                }
            }

            return lines;
        }

        private static List<HtopItem> BuildBarItems(ScreenState state, bool isZh)
        {
            if (state.ConfirmingDelete)
            {
                return
                [
                    new HtopItem("Y", isZh ? "确认删除" : "Confirm Delete", "confirm_delete", Enabled: true),
                    new HtopItem("N/Esc", isZh ? "取消" : "Cancel", "cancel_delete", Enabled: true)
                ];
            }

            DownloadHistoryEntry? selected = state.SelectedEntry;
            bool hasSelection = selected != null;
            bool fileExists = hasSelection && FileExistsSafe(selected!.DestinationPath);
            bool folderExists = hasSelection && (fileExists || DirectoryExistsSafe(Path.GetDirectoryName(selected!.DestinationPath)));
            bool hasUrl = hasSelection && !string.IsNullOrWhiteSpace(selected!.Url);

            string detailLabel = state.ShowDetail
                ? (isZh ? "返回列表" : "List")
                : (isZh ? "详情" : "Detail");

            return
            [
                new HtopItem("Enter", detailLabel, "detail", Enabled: hasSelection),
                new HtopItem("O", isZh ? "打开文件" : "Open File", "open_file", Enabled: fileExists),
                new HtopItem("D", isZh ? "打开目录" : "Open Folder", "open_folder", Enabled: folderExists),
                new HtopItem("R", isZh ? "重新下载" : "Redownload", "redownload", Enabled: hasUrl),
                new HtopItem("C", isZh ? "复制链接" : "Copy URL", "copy_url", Enabled: hasUrl),
                new HtopItem("Del", isZh ? "删除" : "Delete", "delete", Enabled: hasSelection),
                new HtopItem("Esc", isZh ? "返回" : "Back", "back", Enabled: true)
            ];
        }

        private static void ComputeScrollbar(
            int totalItems,
            int viewportRows,
            int scrollOffset,
            out bool showBar,
            out int thumbStart,
            out int thumbSize)
        {
            if (totalItems <= viewportRows || viewportRows <= 0)
            {
                showBar = false;
                thumbStart = 0;
                thumbSize = 0;
                return;
            }

            showBar = true;
            thumbSize = Math.Max(1, (int)Math.Round((double)viewportRows * viewportRows / totalItems));
            thumbSize = Math.Min(thumbSize, viewportRows);

            int maxScroll = Math.Max(1, totalItems - viewportRows);
            int maxThumbStart = Math.Max(0, viewportRows - thumbSize);
            thumbStart = (int)Math.Round((double)scrollOffset / maxScroll * maxThumbStart);
            thumbStart = Math.Clamp(thumbStart, 0, maxThumbStart);
        }

        private static void WriteScrollbarCell(int col, int row, bool showBar, bool isThumb)
        {
            if (!showBar)
            {
                AnsiWriter.WriteAt(col, row, [new ColoredSegment(" ")], 1);
                return;
            }

            ColoredSegment seg = isThumb
                ? new ColoredSegment("█", Fg: UIColors.HtopCyan, FallbackFg: ConsoleColor.Cyan)
                : new ColoredSegment("░", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray);

            AnsiWriter.WriteAt(col, row, [seg], 1);
        }

        private static bool TryOpenFile(string? filePath)
        {
            return ShellLauncher.OpenFile(filePath, fallbackToNotepadOnWindows: false, out _);
        }

        private static bool TryOpenFolderAndSelectFile(string? filePath)
        {
            return ShellLauncher.OpenFolderAndSelectFile(filePath);
        }

        private static bool FileExistsSafe(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            try
            {
                return File.Exists(path);
            }
            catch
            {
                return false;
            }
        }

        private static bool DirectoryExistsSafe(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            try
            {
                return Directory.Exists(path);
            }
            catch
            {
                return false;
            }
        }

        private static void WritePlainTextHistory(List<DownloadHistoryEntry> entries, bool isZh)
        {
            Console.WriteLine(isZh
                ? $"=== 下载历史记录 ({entries.Count} 条) ==="
                : $"=== Download History ({entries.Count} entries) ===");

            if (entries.Count == 0)
            {
                Console.WriteLine(isZh ? "(无记录)" : "(empty)");
                return;
            }

            foreach (DownloadHistoryEntry e in entries)
            {
                string status = e.IsSuccess ? "OK" : "FAIL";
                string size = FileHelper.ToReadableFileSize(e.TotalBytes > 0 ? e.TotalBytes : e.DownloadedBytes);
                string speed = e.AverageSpeedBps > 0 ? FileHelper.FormatSpeed(e.AverageSpeedBps) : "-";
                string ts = e.TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                Console.WriteLine($"[{status}] {ts} | {e.FileName} | {size} | {speed} | {e.HashVerificationStatus} | {e.Url}");
            }
        }

        private static void GetWindowSize(out int width, out int height)
        {
            try
            {
                width = Math.Max(40, Console.WindowWidth);
                height = Math.Max(10, Console.WindowHeight);
            }
            catch
            {
                width = 80;
                height = 24;
            }
        }

        private static void ClearConsoleSafe()
        {
            AnsiWriter.ClearViewport();
        }

        private static void TryAddEvent(BlockingCollection<ScreenEvent> events, ScreenEvent ev)
        {
            try
            {
                if (!events.IsAddingCompleted)
                {
                    events.Add(ev);
                }
            }
            catch
            {
                // Ignore events arriving during teardown.
            }
        }
    }
}
