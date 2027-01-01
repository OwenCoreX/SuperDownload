using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using SuperDownload.ConsoleApp.Configuration;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.Core.Helpers;
using SuperDownload.Core.Models;

namespace SuperDownload.ConsoleApp.UI
{
    public static partial class ConfirmScreen
    {
        private static void Render(
            HttpHeadRequestItem probe,
            ConsoleAppSettings settings,
            ConsoleStrings strings,
            bool readOnlyFileName,
            bool readOnlySaveDirectory,
            double? resumeProgressPercent,
            int estimatedChunkCount,
            RenderState state)
        {
            GetWindowSize(out int width, out int height);

            // 1. Top title bar (dark green on probe success, dark amber when HTML/non-downloadable, dark red on probe failure)
            string titleText = state.IsViewingDetails ? strings.ConfirmDetailsTitle : strings.ConfirmScreenTitle;
            bool isHtmlOrNonDownloadable = IsHtmlOrNonDownloadableProbe(probe);
            IReadOnlyList<ColoredSegment> titleSegs = !probe.IsSuccess
                ? HtopBar.TitleRed(titleText, width)
                : isHtmlOrNonDownloadable
                    ? HtopBar.TitleWarning(titleText, width)
                    : HtopBar.TitleGreen(titleText, width);
            AnsiWriter.WriteAt(0, 0, titleSegs, width, padRight: true);

            // 2. Bottom htop bar items
            List<HtopItem> barItems = BuildBarItems(probe, readOnlyFileName, readOnlySaveDirectory, state, strings);
            IReadOnlyList<IReadOnlyList<ColoredSegment>> barRows = HtopBar.Layout(
                barItems,
                width,
                out IReadOnlyList<HtopHitbox> hitboxes,
                hoveredActionId: state.HoveredBarActionId);

            bool showTlsBanner = !state.IsViewingDetails &&
                                 (state.ConfirmingInsecureTls ||
                                  ((settings.Download?.AllowInsecureTls == true || state.AllowInsecureTlsOverride == true) &&
                                   string.IsNullOrWhiteSpace(state.StatusMessage)));
            bool showHtmlBanner = !state.IsViewingDetails &&
                                  !showTlsBanner &&
                                  string.IsNullOrWhiteSpace(state.StatusMessage) &&
                                  isHtmlOrNonDownloadable;
            bool hasStatusLine = !string.IsNullOrWhiteSpace(state.StatusMessage) || showTlsBanner || showHtmlBanner;
            int barHeight = Math.Max(1, barRows.Count);
            int bottomBarStartRow = Math.Max(2, height - barHeight);
            int statusRow = hasStatusLine && bottomBarStartRow > 2 ? bottomBarStartRow - 1 : -1;
            int contentStartRow = 1;
            int contentEndRowExclusive = statusRow >= 0 ? statusRow : bottomBarStartRow;
            int contentViewportRows = Math.Max(1, contentEndRowExclusive - contentStartRow);

            state.ContentStartRow = contentStartRow;
            state.ContentViewportRows = contentViewportRows;
            state.BottomBarStartRow = bottomBarStartRow;
            state.Hitboxes = hitboxes;

            // 3. Build content lines
            int contentWidth = Math.Max(20, width - 2); // reserve 1 col left padding + 1 col right scrollbar
            List<IReadOnlyList<ColoredSegment>> lines = state.IsViewingDetails
                ? BuildDetailsContentLines(probe, strings, contentWidth, state.MaskSensitiveData)
                : BuildContentLines(
                    probe,
                    settings,
                    strings,
                    readOnlyFileName,
                    readOnlySaveDirectory,
                    resumeProgressPercent,
                    estimatedChunkCount,
                    contentWidth,
                    state);

            state.TotalContentLines = lines.Count;
            int maxScroll = GetMaxScroll(state);
            state.ScrollOffset = Math.Clamp(state.ScrollOffset, 0, maxScroll);

            // 4. Render visible content rows with optional scrollbar
            bool showScrollbar = lines.Count > contentViewportRows;
            int thumbStart = 0;
            int thumbSize = contentViewportRows;
            if (showScrollbar)
            {
                thumbSize = Math.Max(1, (int)Math.Round((double)contentViewportRows * contentViewportRows / lines.Count));
                thumbStart = maxScroll > 0
                    ? (int)Math.Round((double)state.ScrollOffset / maxScroll * (contentViewportRows - thumbSize))
                    : 0;
            }

            for (int r = 0; r < contentViewportRows; r++)
            {
                int screenRow = contentStartRow + r;
                int lineIdx = state.ScrollOffset + r;

                if (lineIdx < lines.Count)
                {
                    var rowSegs = new List<ColoredSegment>(lines[lineIdx].Count + 1)
                    {
                        new(" ")
                    };
                    rowSegs.AddRange(lines[lineIdx]);
                    AnsiWriter.WriteAt(0, screenRow, rowSegs, width - 1, padRight: true);
                }
                else
                {
                    AnsiWriter.ClearRow(screenRow, width - 1);
                }

                if (showScrollbar)
                {
                    bool isThumb = r >= thumbStart && r < thumbStart + thumbSize;
                    AnsiWriter.WriteAt(
                        width - 1,
                        screenRow,
                        [
                            new ColoredSegment(
                                isThumb ? "█" : "│",
                                Fg: isThumb ? UIColors.HtopCyan : UIColors.DarkGray,
                                FallbackFg: isThumb ? ConsoleColor.Cyan : ConsoleColor.DarkGray)
                        ],
                        1);
                }
                else
                {
                    AnsiWriter.WriteAt(width - 1, screenRow, [new ColoredSegment(" ")], 1);
                }
            }

            // 5. Render optional transient status / TLS / HTML warning banner right above bottom bar
            if (statusRow >= 0)
            {
                if (showTlsBanner)
                {
                    AnsiWriter.WriteAt(
                        0,
                        statusRow,
                        [
                            new ColoredSegment(
                                TextWidth.Fit(TextWidth.Ellipsize(" " + strings.ConfirmInsecureTlsWarning, width), width, padRight: true),
                                Fg: UIColors.Yellow,
                                Bg: TlsWarningBannerBg,
                                Bold: true,
                                FallbackFg: ConsoleColor.Yellow,
                                FallbackBg: ConsoleColor.DarkRed)
                        ],
                        width,
                        padRight: true);
                }
                else if (showHtmlBanner)
                {
                    string bannerText = HtmlContentDetector.IsHtmlMimeType(probe.MimeType)
                        ? strings.ConfirmHtmlPageBanner
                        : strings.ConfirmNonDownloadableWarning;
                    AnsiWriter.WriteAt(
                        0,
                        statusRow,
                        [
                            new ColoredSegment(
                                TextWidth.Fit(TextWidth.Ellipsize(" " + bannerText, width), width, padRight: true),
                                Fg: UIColors.Yellow,
                                Bg: HtmlWarningBannerBg,
                                Bold: true,
                                FallbackFg: ConsoleColor.Yellow,
                                FallbackBg: ConsoleColor.DarkYellow)
                        ],
                        width,
                        padRight: true);
                }
                else if (!string.IsNullOrWhiteSpace(state.StatusMessage))
                {
                    AnsiWriter.WriteAt(
                        0,
                        statusRow,
                        [
                            new ColoredSegment(
                                " " + TextWidth.Ellipsize(state.StatusMessage, Math.Max(10, width - 2)),
                                Fg: state.StatusIsError ? UIColors.Red : UIColors.Cyan,
                                Bold: state.StatusIsError,
                                FallbackFg: state.StatusIsError ? ConsoleColor.Red : ConsoleColor.Cyan)
                        ],
                        width,
                        padRight: true);
                }
            }

            // 6. Render bottom htop bar
            for (int i = 0; i < barRows.Count; i++)
            {
                int row = bottomBarStartRow + i;
                if (row < height)
                {
                    AnsiWriter.WriteAt(0, row, barRows[i], width, padRight: true);
                }
            }
        }

        internal static List<HtopItem> BuildBarItems(
            HttpHeadRequestItem probe,
            bool readOnlyFileName,
            bool readOnlySaveDirectory,
            RenderState state,
            ConsoleStrings strings)
        {
            if (state.IsViewingDetails)
            {
                return
                [
                    new HtopItem("C", strings.ConfirmDetailsBarCopy, "details_copy", Enabled: true),
                    HtopBar.CreateBooleanToggleItem("T", strings.TaskBarMaskDataLabel, "toggle_mask_data", state.MaskSensitiveData, strings.TaskBarYes, strings.TaskBarNo),
                    new HtopItem("Esc", strings.ConfirmDetailsBarBack, "details_back", Enabled: true)
                ];
            }

            if (state.ConfirmingInsecureTls)
            {
                return
                [
                    new HtopItem("Y", strings.ConfirmBarConfirmInsecureTls, "confirm_insecure_tls", Enabled: true),
                    new HtopItem("N/Esc", strings.ConfirmBarCancelInsecureTls, "cancel_insecure_tls", Enabled: true)
                ];
            }

            if (state.IsEditingFileName)
            {
                return
                [
                    new HtopItem("Enter", strings.ConfirmBarConfirmEdit, "edit_confirm", Enabled: true),
                    new HtopItem("Esc", strings.ConfirmBarCancelEdit, "edit_cancel", Enabled: true)
                ];
            }

            if (state.IsEditingSaveDirectory)
            {
                return
                [
                    new HtopItem("Enter", strings.ConfirmBarConfirmSaveDir, "edit_confirm", Enabled: true),
                    new HtopItem("F2", strings.ConfirmBarBrowseFolder, "pick_save_dir", Enabled: true),
                    new HtopItem("Esc", strings.ConfirmBarCancelEdit, "edit_cancel", Enabled: true)
                ];
            }

            if (state.IsEditingProxyUrl)
            {
                return
                [
                    new HtopItem("Enter", strings.ConfirmBarConfirmProxy, "edit_confirm", Enabled: true),
                    new HtopItem("Esc", strings.ConfirmBarCancelEdit, "edit_cancel", Enabled: true)
                ];
            }

            if (state.IsAnyInlineEdit)
            {
                return
                [
                    new HtopItem("Enter", strings.SettingsEditorBarCommit, "edit_confirm", Enabled: true),
                    new HtopItem("Esc", strings.ConfirmBarCancelEdit, "edit_cancel", Enabled: true)
                ];
            }

            string expandLabel = state.Expanded ? strings.ConfirmBarCollapse : strings.ConfirmBarExpand;
            bool hasSaveDir = !string.IsNullOrWhiteSpace(state.CurrentSaveDirectory);

            if (!probe.IsSuccess)
            {
                var failItems = new List<HtopItem>
                {
                    new("R", strings.ConfirmBarRetry, "retry", Enabled: true)
                };

                if (IsTlsError(probe))
                {
                    failItems.Add(new HtopItem("I", strings.ConfirmBarIgnoreTls, "ignore_tls", Enabled: true));
                }

                failItems.Add(new HtopItem("F3", strings.ConfirmBarProxy, "proxy", Enabled: true));
                if (state.AllowManualStrategy)
                {
                    failItems.Add(new HtopItem("F7", strings.ConfirmBarStrategy, "strategy", Enabled: true));
                }
                if (!readOnlySaveDirectory)
                {
                    failItems.Add(new HtopItem("F4", strings.ConfirmBarSaveDir, "edit_save_dir", Enabled: true));
                    failItems.Add(new HtopItem("F5", strings.ConfirmBarBrowseFolder, "pick_save_dir", Enabled: true));
                }

                failItems.Add(new HtopItem("H", strings.ConfirmLabelHeaders, "edit_header", Enabled: true));
                failItems.Add(new HtopItem("D", strings.ConfirmBarOpenFolder, "open_folder", Enabled: hasSaveDir));
                failItems.Add(new HtopItem("E", expandLabel, "expand", Enabled: true));
                failItems.Add(new HtopItem("F6", strings.ConfirmBarDetails, "details", Enabled: true));
                failItems.Add(HtopBar.CreateBooleanToggleItem("T", strings.TaskBarMaskDataLabel, "toggle_mask_data", state.MaskSensitiveData, strings.TaskBarYes, strings.TaskBarNo));
                failItems.Add(new HtopItem("Esc", strings.ConfirmBarBack, "cancel", Enabled: true));
                return failItems;
            }

            var items = new List<HtopItem>
            {
                new("Enter", strings.ConfirmBarStart, "start", Enabled: true)
            };

            if (!readOnlyFileName)
            {
                items.Add(new HtopItem("F2", strings.ConfirmBarRename, "rename", Enabled: true));
            }

            items.Add(new HtopItem("F3", strings.ConfirmBarProxy, "proxy", Enabled: true));
            if (state.AllowManualStrategy)
            {
                items.Add(new HtopItem("F7", strings.ConfirmBarStrategy, "strategy", Enabled: true));
            }
            if (!readOnlySaveDirectory)
            {
                items.Add(new HtopItem("F4", strings.ConfirmBarSaveDir, "edit_save_dir", Enabled: true));
                items.Add(new HtopItem("F5", strings.ConfirmBarBrowseFolder, "pick_save_dir", Enabled: true));
            }

            items.Add(new HtopItem("H", strings.ConfirmLabelHeaders, "edit_header", Enabled: true));
            items.Add(new HtopItem("M", strings.ConfirmLabelMirrors, "add_mirror", Enabled: true));
            items.Add(new HtopItem("V", strings.ConfirmLabelExpectedHash, "edit_hash", Enabled: true));
            items.Add(new HtopItem("D", strings.ConfirmBarOpenFolder, "open_folder", Enabled: hasSaveDir));
            items.Add(new HtopItem("E", expandLabel, "expand", Enabled: true));
            items.Add(new HtopItem("F6", strings.ConfirmBarDetails, "details", Enabled: true));
            items.Add(HtopBar.CreateBooleanToggleItem("T", strings.TaskBarMaskDataLabel, "toggle_mask_data", state.MaskSensitiveData, strings.TaskBarYes, strings.TaskBarNo));
            items.Add(new HtopItem("Esc", strings.ConfirmBarCancel, "cancel", Enabled: true));
            return items;
        }

        internal static bool IsHtmlOrNonDownloadableProbe(HttpHeadRequestItem probe) =>
            probe.IsSuccess && (HtmlContentDetector.IsHtmlMimeType(probe.MimeType) || !probe.IsDownloadable);

        internal static List<IReadOnlyList<ColoredSegment>> BuildContentLines(
            HttpHeadRequestItem probe,
            ConsoleAppSettings settings,
            ConsoleStrings strings,
            bool readOnlyFileName,
            bool readOnlySaveDirectory,
            double? resumeProgressPercent,
            int estimatedChunkCount,
            int width,
            RenderState state)
        {
            var lines = new List<IReadOnlyList<ColoredSegment>>
            {
                Array.Empty<ColoredSegment>()
            };

            int labelColWidth = strings.IsZhCn ? 14 : 18;
            int valueWidth = Math.Max(16, width - labelColWidth - 2);

            // URL (mask signed query parameters and embedded credentials when MaskSensitiveData is enabled)
            string url = state.MaskSensitiveData ? UrlCredentialMasker.MaskSensitiveUrl(probe.Url) : (probe.Url ?? string.Empty);
            bool urlNeedsEllipsis = TextWidth.Measure(url) > valueWidth;
            string hint = state.Expanded ? strings.ConfirmCollapseHint : strings.ConfirmExpandHint;
            bool showExpandHint = urlNeedsEllipsis || probe.RedirectCount > 0;

            if (state.Expanded)
            {
                AddWrappedField(lines, strings.ConfirmLabelUrl, url, labelColWidth, valueWidth, UIColors.Cyan, ConsoleColor.Cyan, showExpandHint ? hint : null);
            }
            else
            {
                int urlBudget = showExpandHint ? Math.Max(10, valueWidth - TextWidth.Measure(hint) - 1) : valueWidth;
                string displayedUrl = TextWidth.Ellipsize(url, urlBudget);
                var urlSegs = new List<ColoredSegment>
                {
                    MakeLabel(strings.ConfirmLabelUrl, labelColWidth),
                    new(displayedUrl, Fg: UIColors.Cyan, FallbackFg: ConsoleColor.Cyan)
                };
                if (showExpandHint)
                {
                    urlSegs.Add(new ColoredSegment(" " + hint, Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray));
                }

                lines.Add(urlSegs);
            }

            // Redirects (when > 0)
            if (probe.RedirectCount > 0)
            {
                string chain = BuildRedirectChainText(probe);
                string summary = strings.ConfirmRedirectCountSummary(probe.RedirectCount, chain);
                var redirectSegs = new List<ColoredSegment>
                {
                    MakeLabel(strings.ConfirmLabelRedirects, labelColWidth),
                    new(TextWidth.Ellipsize(summary, valueWidth), Fg: UIColors.Yellow, FallbackFg: ConsoleColor.Yellow)
                };
                lines.Add(redirectSegs);

                if (probe.HasHttpsToHttpDowngrade)
                {
                    lines.Add(
                    [
                        new ColoredSegment(new string(' ', labelColWidth + 2)),
                        new ColoredSegment(strings.ConfirmHttpsDowngradeWarning, Fg: UIColors.Orange, Bold: true, FallbackFg: ConsoleColor.Yellow)
                    ]);
                }

                if (state.Expanded)
                {
                    for (int i = 0; i < probe.RedirectHops.Count; i++)
                    {
                        HttpRedirectHop hop = probe.RedirectHops[i];
                        string maskedFrom = state.MaskSensitiveData ? UrlCredentialMasker.MaskSensitiveUrl(hop.FromUrl) : hop.FromUrl;
                        string maskedTo = state.MaskSensitiveData ? UrlCredentialMasker.MaskSensitiveUrl(hop.ToUrl) : hop.ToUrl;
                        string hopText = $"#{i + 1} [{hop.StatusCode}] {maskedFrom} -> {maskedTo}";
                        int hopWrapWidth = Math.Max(16, valueWidth - 2);
                        IReadOnlyList<string> wrappedHop = TextWidth.Wrap(hopText, hopWrapWidth);
                        foreach (string wLine in wrappedHop)
                        {
                            lines.Add(
                            [
                                new ColoredSegment(new string(' ', labelColWidth + 4)),
                                new ColoredSegment(wLine, Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray)
                            ]);
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(probe.FinalUrl))
                {
                    string displayedFinalUrl = state.MaskSensitiveData
                        ? UrlCredentialMasker.MaskSensitiveUrl(probe.FinalUrl)
                        : probe.FinalUrl;
                    if (state.Expanded)
                    {
                        AddWrappedField(lines, strings.ConfirmLabelFinalUrl, displayedFinalUrl, labelColWidth, valueWidth, UIColors.Blue, ConsoleColor.Blue);
                    }
                    else
                    {
                        lines.Add(
                        [
                            MakeLabel(strings.ConfirmLabelFinalUrl, labelColWidth),
                            new ColoredSegment(TextWidth.Ellipsize(displayedFinalUrl, valueWidth), Fg: UIColors.Blue, FallbackFg: ConsoleColor.Blue)
                        ]);
                    }
                }
            }

            // File Name (interactive inline edit)
            state.FileNameContentLineIndex = lines.Count;
            if (state.IsEditingFileName)
            {
                lines.Add(BuildInlineEditorRow(strings.ConfirmLabelFileName, labelColWidth, valueWidth, state, strings));
            }
            else
            {
                var fnSegs = new List<ColoredSegment>
                {
                    MakeLabel(strings.ConfirmLabelFileName, labelColWidth),
                    new(TextWidth.Ellipsize(state.CurrentFileName, Math.Max(8, valueWidth - 3)), Fg: UIColors.BrightGreen, Bold: true, FallbackFg: ConsoleColor.Green)
                };

                if (!readOnlyFileName && probe.IsSuccess)
                {
                    fnSegs.Add(new ColoredSegment(" ✎", Fg: UIColors.Yellow, Bold: true, FallbackFg: ConsoleColor.Yellow));
                }

                lines.Add(fnSegs);
            }

            // Extension removed warning
            string activeFileNameForChecks = state.IsEditingFileName ? SanitizeFileName(state.EditBuffer).Trim() : state.CurrentFileName;
            if (!readOnlyFileName &&
                !string.IsNullOrEmpty(state.OriginalExtension) &&
                !string.IsNullOrEmpty(activeFileNameForChecks) &&
                string.IsNullOrEmpty(Path.GetExtension(activeFileNameForChecks)))
            {
                string warn = strings.ConfirmExtensionRemovedWarning(state.OriginalExtension);
                foreach (string wLine in TextWidth.Wrap(warn, valueWidth))
                {
                    lines.Add(
                    [
                        new ColoredSegment(new string(' ', labelColWidth + 2)),
                        new ColoredSegment(wLine, Fg: UIColors.Orange, Bold: true, FallbackFg: ConsoleColor.Yellow)
                    ]);
                }
            }

            // Existing duplicate file notice
            if (!readOnlyFileName &&
                !resumeProgressPercent.HasValue &&
                !string.IsNullOrWhiteSpace(state.CurrentSaveDirectory) &&
                !string.IsNullOrWhiteSpace(activeFileNameForChecks))
            {
                try
                {
                    string candidatePath = Path.Combine(state.CurrentSaveDirectory, activeFileNameForChecks);
                    if (File.Exists(candidatePath))
                    {
                        foreach (string nLine in TextWidth.Wrap(strings.ConfirmDuplicateAutoRenameNotice, valueWidth))
                        {
                            lines.Add(
                            [
                                new ColoredSegment(new string(' ', labelColWidth + 2)),
                                new ColoredSegment(nLine, Fg: UIColors.Yellow, FallbackFg: ConsoleColor.Yellow)
                            ]);
                        }
                    }
                }
                catch
                {
                    // Ignore invalid path checks while user is mid-edit.
                }
            }

            // Size
            string sizeText = probe.ContentLength.HasValue && probe.ContentLength.Value >= 0
                ? $"{probe.FileSize} {strings.ConfirmBytesSuffix(probe.ContentLength.Value)}"
                : strings.UnknownSize;
            AddSimpleField(lines, strings.ConfirmLabelSize, sizeText, labelColWidth, valueWidth, UIColors.White, ConsoleColor.White, bold: true);

            // MIME
            AddSimpleField(lines, strings.ConfirmLabelMime, string.IsNullOrWhiteSpace(probe.MimeType) ? "-" : probe.MimeType, labelColWidth, valueWidth, UIColors.Gray, ConsoleColor.Gray);

            // ETag
            AddSimpleField(lines, strings.ConfirmLabelETag, string.IsNullOrWhiteSpace(probe.ETag) ? "-" : probe.ETag, labelColWidth, valueWidth, UIColors.Gray, ConsoleColor.Gray);

            // Last Modified (local time)
            string lastModText = probe.LastModified.HasValue
                ? probe.LastModified.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss (zzz)")
                : "-";
            AddSimpleField(lines, strings.ConfirmLabelLastModified, lastModText, labelColWidth, valueWidth, UIColors.Gray, ConsoleColor.Gray);

            // Downloadable (green Yes / red No, no emoji)
            AddSimpleField(
                lines,
                strings.ConfirmLabelDownloadable,
                probe.IsDownloadable ? strings.ConfirmYes : strings.ConfirmNo,
                labelColWidth,
                valueWidth,
                probe.IsDownloadable ? UIColors.Green : UIColors.Red,
                probe.IsDownloadable ? ConsoleColor.Green : ConsoleColor.Red,
                bold: true);

            if (IsHtmlOrNonDownloadableProbe(probe))
            {
                string warn = HtmlContentDetector.IsHtmlMimeType(probe.MimeType)
                    ? strings.ConfirmHtmlPageWarning
                    : strings.ConfirmNonDownloadableWarning;
                foreach (string wLine in TextWidth.Wrap(warn, valueWidth))
                {
                    lines.Add(
                    [
                        new ColoredSegment(new string(' ', labelColWidth + 2)),
                        new ColoredSegment(wLine, Fg: UIColors.Orange, Bold: true, FallbackFg: ConsoleColor.Yellow)
                    ]);
                }
            }

            // Range / Resume support (green Yes / red No / gray Unknown on probe failure)
            if (!probe.IsSuccess)
            {
                AddSimpleField(
                    lines,
                    strings.ConfirmLabelRangeSupport,
                    strings.ConfirmUnknown,
                    labelColWidth,
                    valueWidth,
                    UIColors.Gray,
                    ConsoleColor.Gray);
            }
            else
            {
                int effectiveChunks = estimatedChunkCount;
                if ((state.StrategyChanged || state.ProxyChanged) && probe.ContentLength is > 0)
                {
                    DownloadOption opt = BuildPreviewOptionForConfirm(state);
                    DownloadStrategy effectiveStrat = Core.Engine.DownloadStrategySelector.SelectInitialStrategy(probe, opt).EffectiveStrategy;
                    long minChunk = state.CustomMinChunkSize >= 4096 ? state.CustomMinChunkSize : opt.MinChunkSize;
                    long maxChunk = effectiveStrat == DownloadStrategy.Custom
                        ? Math.Max(minChunk, state.CustomMaxChunkSize)
                        : Math.Max(minChunk, DownloadOption.ForStrategy(effectiveStrat).MaxChunkSize);
                    effectiveChunks = new Core.Chunking.AdaptiveMicroChunkingStrategy(minChunk, maxChunk, effectiveStrat)
                        .CreateChunksList(probe.ContentLength.Value).Count;
                }

                AddSimpleField(
                    lines,
                    strings.ConfirmLabelRangeSupport,
                    probe.SupportsRange ? strings.ConfirmRangeSupported(effectiveChunks) : strings.ConfirmRangeNotSupported,
                    labelColWidth,
                    valueWidth,
                    probe.SupportsRange ? UIColors.Green : UIColors.Red,
                    probe.SupportsRange ? ConsoleColor.Green : ConsoleColor.Red,
                    bold: true);
            }

            // Resume progress (if resuming)
            if (resumeProgressPercent.HasValue)
            {
                AddSimpleField(
                    lines,
                    strings.ConfirmLabelResumeProgress,
                    $"{Math.Clamp(resumeProgressPercent.Value, 0.0, 100.0):F2}%",
                    labelColWidth,
                    valueWidth,
                    UIColors.Cyan,
                    ConsoleColor.Cyan,
                    bold: true);
            }

            // Save Directory (interactive inline path edit & native OS folder picker)
            state.SaveDirectoryContentLineIndex = lines.Count;
            if (state.IsEditingSaveDirectory)
            {
                lines.Add(BuildInlineEditorRow(strings.ConfirmLabelSaveDir, labelColWidth, valueWidth, state, strings));
            }
            else
            {
                var dirSegs = new List<ColoredSegment>
                {
                    MakeLabel(strings.ConfirmLabelSaveDir, labelColWidth),
                    new(
                        TextWidth.Ellipsize(state.CurrentSaveDirectory, Math.Max(8, valueWidth - 3)),
                        Fg: state.SaveDirectoryChanged ? UIColors.Cyan : UIColors.White,
                        Bold: state.SaveDirectoryChanged,
                        FallbackFg: state.SaveDirectoryChanged ? ConsoleColor.Cyan : ConsoleColor.White)
                };

                if (!readOnlySaveDirectory)
                {
                    dirSegs.Add(new ColoredSegment(" ✎", Fg: UIColors.Yellow, Bold: true, FallbackFg: ConsoleColor.Yellow));
                }

                lines.Add(dirSegs);
            }

            // Proxy Mode (interactive cycle & inline URL editor with pencil icon)
            state.ProxyContentLineIndex = lines.Count;
            if (state.IsEditingProxyUrl)
            {
                lines.Add(BuildInlineEditorRow(strings.ConfirmLabelProxyMode, labelColWidth, valueWidth, state, strings));
            }
            else
            {
                string proxyDesc = FormatActiveProxyDescription(state, strings);
                var proxySegs = new List<ColoredSegment>
                {
                    MakeLabel(strings.ConfirmLabelProxyMode, labelColWidth),
                    new(TextWidth.Ellipsize(proxyDesc, Math.Max(8, valueWidth - 3)), Fg: state.ProxyChanged ? UIColors.Cyan : UIColors.Gray, Bold: state.ProxyChanged, FallbackFg: state.ProxyChanged ? ConsoleColor.Cyan : ConsoleColor.Gray),
                    new(" ✎", Fg: UIColors.Yellow, Bold: true, FallbackFg: ConsoleColor.Yellow)
                };
                lines.Add(proxySegs);
            }

            // Strategy Preset (interactive cycle with F7 or click, developer option only)
            if (state.AllowManualStrategy)
            {
                state.StrategyContentLineIndex = lines.Count;
                string strategyDesc;
                if (string.Equals(state.CurrentStrategy, "auto", StringComparison.OrdinalIgnoreCase))
                {
                    DownloadOption previewOpt = BuildPreviewOptionForConfirm(state);
                    Core.Engine.StrategySelectionResult selection = Core.Engine.DownloadStrategySelector.SelectInitialStrategy(probe, previewOpt);
                    string effectiveKey = ConsoleAppSettings.StrategyToKey(selection.EffectiveStrategy);
                    string reason = strings.ConfirmStrategySelectionReason(selection);
                    strategyDesc = $"{strings.FormatStrategyDisplay(isAuto: true, effectiveStrategyKey: effectiveKey)} · {reason}";
                }
                else
                {
                    strategyDesc = strings.ConfirmStrategyDescription(state.CurrentStrategy);
                }

                lines.Add(
                [
                    MakeLabel(strings.ConfirmLabelStrategy, labelColWidth),
                    new ColoredSegment(TextWidth.Ellipsize(strategyDesc, Math.Max(8, valueWidth - 3)), Fg: state.StrategyChanged ? UIColors.Cyan : UIColors.Yellow, Bold: state.StrategyChanged, FallbackFg: state.StrategyChanged ? ConsoleColor.Cyan : ConsoleColor.Yellow),
                    new ColoredSegment(" ✎", Fg: UIColors.Yellow, Bold: true, FallbackFg: ConsoleColor.Yellow)
                ]);

                if (resumeProgressPercent.HasValue)
                {
                    lines.Add(
                    [
                        new ColoredSegment(new string(' ', labelColWidth), Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                        new ColoredSegment(TextWidth.Ellipsize(strings.ConfirmStrategyResumeNote, valueWidth), Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray)
                    ]);
                }
            }
            else
            {
                state.StrategyContentLineIndex = -1;
            }

            // HTTP Status (with localized explanation)
            int? probeStatusCode = probe.HttpStatusCodeInt > 0 ? probe.HttpStatusCodeInt : null;
            (string codeLabel, string codeExplanation) = strings.DescribeHttpStatusCode(probeStatusCode);
            string httpVersion = probe.HttpVersion != null ? $" (HTTP/{FormatHttpVersion(probe.HttpVersion)})" : string.Empty;
            string statusText = $"{codeLabel}{httpVersion} — {codeExplanation}";
            Rgb statusColor = probe.HttpStatusCodeInt is >= 200 and < 300
                ? UIColors.Green
                : probe.HttpStatusCodeInt is >= 300 and < 400
                    ? UIColors.Yellow
                    : UIColors.Red;
            ConsoleColor statusFallback = probe.HttpStatusCodeInt is >= 200 and < 300
                ? ConsoleColor.Green
                : probe.HttpStatusCodeInt is >= 300 and < 400
                    ? ConsoleColor.Yellow
                    : ConsoleColor.Red;
            AddWrappedField(lines, strings.ConfirmLabelHttpStatus, statusText, labelColWidth, valueWidth, statusColor, statusFallback);

            // Custom Headers summary (or inline editor)
            if (state.IsEditingHeader)
            {
                lines.Add(BuildInlineEditorRow(strings.ConfirmLabelHeaders, labelColWidth, valueWidth, state, strings));
            }
            else if (state.CurrentHeaders.Count > 0)
            {
                AddSimpleField(
                    lines,
                    strings.ConfirmLabelHeaders,
                    strings.ConfirmHeadersSummary(state.CurrentHeaders.Count),
                    labelColWidth,
                    valueWidth,
                    UIColors.Cyan,
                    ConsoleColor.Cyan);

                if (state.Expanded)
                {
                    foreach (KeyValuePair<string, string> kv in state.CurrentHeaders)
                    {
                        bool sensitive = kv.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase) ||
                                         kv.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase);
                        string displayVal = sensitive && kv.Value.Length > 12
                            ? kv.Value[..8] + "…"
                            : kv.Value;
                        lines.Add(
                        [
                            new ColoredSegment(new string(' ', labelColWidth + 4)),
                            new ColoredSegment(TextWidth.Ellipsize($"{kv.Key}: {displayVal}", Math.Max(12, valueWidth - 2)), Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray)
                        ]);
                    }
                }
            }

            // Mirror URLs summary (or inline editor)
            if (state.IsEditingMirror)
            {
                lines.Add(BuildInlineEditorRow(strings.ConfirmLabelMirrors, labelColWidth, valueWidth, state, strings));
            }
            else if (state.CurrentMirrors.Count > 0)
            {
                AddSimpleField(
                    lines,
                    strings.ConfirmLabelMirrors,
                    strings.ConfirmMirrorsSummary(state.CompatibleMirrorCount, state.CurrentMirrors.Count),
                    labelColWidth,
                    valueWidth,
                    state.CompatibleMirrorCount > 0 ? UIColors.Green : UIColors.Yellow,
                    state.CompatibleMirrorCount > 0 ? ConsoleColor.Green : ConsoleColor.Yellow);

                if (state.Expanded)
                {
                    for (int i = 0; i < state.CurrentMirrors.Count; i++)
                    {
                        string displayedMirror = state.MaskSensitiveData
                            ? UrlCredentialMasker.MaskSensitiveUrl(state.CurrentMirrors[i])
                            : state.CurrentMirrors[i];
                        lines.Add(
                        [
                            new ColoredSegment(new string(' ', labelColWidth + 4)),
                            new ColoredSegment(TextWidth.Ellipsize($"#{i + 1} {displayedMirror}", Math.Max(12, valueWidth - 2)), Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray)
                        ]);
                    }
                }
            }

            // Expected Hash row (or inline editor)
            if (state.IsEditingExpectedHash)
            {
                lines.Add(BuildInlineEditorRow(strings.ConfirmLabelExpectedHash, labelColWidth, valueWidth, state, strings));
            }
            else if (state.CurrentExpectedHash != null)
            {
                string hexPreview = state.CurrentExpectedHash.HexValue.Length > 24 && !state.Expanded
                    ? state.CurrentExpectedHash.HexValue[..24] + "…"
                    : state.CurrentExpectedHash.HexValue;
                string hashSummary = strings.ConfirmExpectedHashValue(
                    state.CurrentExpectedHash.Algorithm,
                    hexPreview,
                    state.CurrentExpectedHash.Source);
                AddWrappedField(
                    lines,
                    strings.ConfirmLabelExpectedHash,
                    hashSummary,
                    labelColWidth,
                    valueWidth,
                    UIColors.BrightGreen,
                    ConsoleColor.Green);
            }

            // Server physical location row (GeoIP) alongside Expected Hash.
            if (settings.Download?.EnableServerGeoLookup != false)
            {
                string unknownLabel = strings.IsZhCn ? "未知(Unknown)" : "Unknown";
                string locationText = !string.IsNullOrWhiteSpace(probe.ServerLocation)
                    ? probe.ServerLocation.Trim()
                    : unknownLabel;
                Rgb locationColor = !string.IsNullOrWhiteSpace(probe.ServerLocation)
                    ? UIColors.Cyan
                    : UIColors.Gray;
                ConsoleColor locationFallback = !string.IsNullOrWhiteSpace(probe.ServerLocation)
                    ? ConsoleColor.Cyan
                    : ConsoleColor.Gray;
                AddWrappedField(
                    lines,
                    strings.ConfirmLabelServerLocation,
                    locationText,
                    labelColWidth,
                    valueWidth,
                    locationColor,
                    locationFallback);
            }

            // TLS Verification Mode row (highlighted red when insecure TLS is active)
            if (settings.Download?.AllowInsecureTls == true || state.AllowInsecureTlsOverride == true)
            {
                AddSimpleField(
                    lines,
                    strings.ConfirmLabelTlsMode,
                    strings.ConfirmTlsInsecure,
                    labelColWidth,
                    valueWidth,
                    UIColors.Red,
                    ConsoleColor.Red,
                    bold: true);
            }

            // Probe Failure Advice block
            if (!probe.IsSuccess)
            {
                lines.Add(Array.Empty<ColoredSegment>());
                ErrorAdvice advice = ErrorAdvisor.DescribeProbeFailure(probe, strings);
                IReadOnlyList<IReadOnlyList<ColoredSegment>> adviceLines = ErrorAdvisor.RenderMultiLine(advice, width, strings);
                lines.AddRange(adviceLines);
            }

            return lines;
        }

        private static DownloadOption BuildPreviewOptionForConfirm(RenderState state)
        {
            ProxyMode proxyMode = state.CurrentProxyMode?.Trim().ToLowerInvariant() switch
            {
                "direct" => ProxyMode.Direct,
                "custom" => ProxyMode.Custom,
                _ => ProxyMode.System
            };

            return new DownloadOption
            {
                Strategy = ConsoleAppSettings.ParseStrategy(state.CurrentStrategy),
                ProxyMode = proxyMode
            };
        }

        private static IReadOnlyList<ColoredSegment> BuildInlineEditorRow(
            string label,
            int labelColWidth,
            int valueWidth,
            RenderState state,
            ConsoleStrings strings)
        {
            string hint = " " + strings.ConfirmEditHint;
            int hintWidth = TextWidth.Measure(hint);
            int boxBudget = Math.Max(12, valueWidth - hintWidth - 4); // [ ... ]

            string buf = state.EditBuffer;
            int cursor = Math.Clamp(state.EditCursor, 0, buf.Length);

            // Compute visible slice around cursor so cursor is always on-screen
            int startIdx = 0;
            while (startIdx < cursor && TextWidth.Measure(buf.Substring(startIdx, cursor - startIdx)) > Math.Max(4, boxBudget - 3))
            {
                startIdx++;
            }

            var visibleChars = new StringBuilder();
            int usedCols = 0;
            int cursorOffsetInVisible = -1;

            for (int i = startIdx; i < buf.Length; i++)
            {
                int cw = TextWidth.IsWide(buf[i]) ? 2 : 1;
                if (usedCols + cw > boxBudget - 1)
                {
                    break;
                }

                if (i == cursor)
                {
                    cursorOffsetInVisible = visibleChars.Length;
                }

                visibleChars.Append(buf[i]);
                usedCols += cw;
            }

            string visible = visibleChars.ToString();
            var segs = new List<ColoredSegment>
            {
                MakeLabel(label, labelColWidth),
                new("[", Fg: UIColors.Yellow, Bold: true, FallbackFg: ConsoleColor.Yellow)
            };

            if (cursor == buf.Length || cursorOffsetInVisible < 0)
            {
                if (visible.Length > 0)
                {
                    segs.Add(new ColoredSegment(visible, Fg: UIColors.White, Bg: new Rgb(30, 41, 59), FallbackFg: ConsoleColor.White, FallbackBg: ConsoleColor.DarkBlue));
                }

                segs.Add(new ColoredSegment(" ", Fg: UIColors.HtopBlack, Bg: UIColors.White, Bold: true, FallbackFg: ConsoleColor.Black, FallbackBg: ConsoleColor.White));
            }
            else
            {
                string before = visible[..cursorOffsetInVisible];
                string atCursor = visible.Substring(cursorOffsetInVisible, 1);
                string after = visible[(cursorOffsetInVisible + 1)..];

                if (before.Length > 0)
                {
                    segs.Add(new ColoredSegment(before, Fg: UIColors.White, Bg: new Rgb(30, 41, 59), FallbackFg: ConsoleColor.White, FallbackBg: ConsoleColor.DarkBlue));
                }

                segs.Add(new ColoredSegment(atCursor, Fg: UIColors.HtopBlack, Bg: UIColors.White, Bold: true, FallbackFg: ConsoleColor.Black, FallbackBg: ConsoleColor.White));

                if (after.Length > 0)
                {
                    segs.Add(new ColoredSegment(after, Fg: UIColors.White, Bg: new Rgb(30, 41, 59), FallbackFg: ConsoleColor.White, FallbackBg: ConsoleColor.DarkBlue));
                }
            }

            segs.Add(new ColoredSegment("]", Fg: UIColors.Yellow, Bold: true, FallbackFg: ConsoleColor.Yellow));
            segs.Add(new ColoredSegment(hint, Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray));

            return segs;
        }

        private static ColoredSegment MakeLabel(string label, int labelColWidth)
        {
            string padded = TextWidth.Fit(label, labelColWidth, padRight: true) + ": ";
            return new ColoredSegment(padded, Fg: UIColors.HtopCyan, Bold: true, FallbackFg: ConsoleColor.Cyan);
        }

        private static void AddSimpleField(
            List<IReadOnlyList<ColoredSegment>> lines,
            string label,
            string value,
            int labelColWidth,
            int valueWidth,
            Rgb fg,
            ConsoleColor fallbackFg,
            bool bold = false)
        {
            lines.Add(
            [
                MakeLabel(label, labelColWidth),
                new ColoredSegment(TextWidth.Ellipsize(value, valueWidth), Fg: fg, Bold: bold, FallbackFg: fallbackFg)
            ]);
        }

        private static void AddWrappedField(
            List<IReadOnlyList<ColoredSegment>> lines,
            string label,
            string value,
            int labelColWidth,
            int valueWidth,
            Rgb fg,
            ConsoleColor fallbackFg,
            string? trailingHint = null)
        {
            IReadOnlyList<string> wrapped = TextWidth.Wrap(value, valueWidth);
            if (wrapped.Count == 0)
            {
                lines.Add([MakeLabel(label, labelColWidth)]);
                return;
            }

            for (int i = 0; i < wrapped.Count; i++)
            {
                var segs = new List<ColoredSegment>
                {
                    i == 0
                        ? MakeLabel(label, labelColWidth)
                        : new ColoredSegment(new string(' ', labelColWidth + 2)),
                    new ColoredSegment(wrapped[i], Fg: fg, FallbackFg: fallbackFg)
                };

                if (i == 0 && !string.IsNullOrEmpty(trailingHint))
                {
                    segs.Add(new ColoredSegment(" " + trailingHint, Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray));
                }

                lines.Add(segs);
            }
        }

        private static string NormalizeInitialProxyMode(DownloadSettings? download)
        {
            if (download == null)
            {
                return "system";
            }

            string rawMode = download.ProxyMode?.Trim().ToLowerInvariant() ?? string.Empty;
            string rawUrl = download.ProxyUrl?.Trim() ?? string.Empty;

            if (rawMode == "direct" || rawUrl.Equals("direct", StringComparison.OrdinalIgnoreCase))
            {
                return "direct";
            }

            if (rawMode == "custom" ||
                (!string.IsNullOrEmpty(rawUrl) && !rawUrl.Equals("system", StringComparison.OrdinalIgnoreCase)))
            {
                return "custom";
            }

            return "system";
        }

        private static string FormatActiveProxyDescription(RenderState state, ConsoleStrings strings)
        {
            return state.CurrentProxyMode.ToLowerInvariant() switch
            {
                "direct" => strings.ConfirmProxyModeDirect,
                "custom" => strings.ConfirmProxyModeCustom(state.CurrentProxyUrl),
                _ => strings.ConfirmProxyModeSystem
            };
        }

        private static bool IsTlsError(HttpHeadRequestItem probe)
        {
            if (probe.ErrorCategory == DownloadErrorCategory.TlsCertificateError)
            {
                return true;
            }

            string msg = probe.ErrorMessage ?? string.Empty;
            return msg.Contains("SSL", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("TLS", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("certificate", StringComparison.OrdinalIgnoreCase) ||
                   msg.Contains("证书", StringComparison.Ordinal);
        }

        private static string BuildRedirectChainText(HttpHeadRequestItem probe)
        {
            var codes = probe.RedirectHops.Select(h => h.StatusCode.ToString()).ToList();
            if (probe.HttpStatusCodeInt > 0)
            {
                codes.Add(probe.HttpStatusCodeInt.ToString());
            }

            return string.Join(" → ", codes);
        }

        private static string FormatHttpVersion(Version version)
        {
            return version.Minor == 0 ? version.Major.ToString() : $"{version.Major}.{version.Minor}";
        }

        private static string SanitizeFileName(string? name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return string.Empty;
            }

            var sb = new StringBuilder(name.Length);
            foreach (char ch in name)
            {
                if (!InvalidFileNameChars.Contains(ch) && !char.IsControl(ch))
                {
                    sb.Append(ch);
                }
            }

            return sb.ToString();
        }

        private static int GetMaxScroll(RenderState state)
        {
            return Math.Max(0, state.TotalContentLines - state.ContentViewportRows);
        }

        private static void GetWindowSize(out int width, out int height)
        {
            try
            {
                width = Math.Max(40, Console.WindowWidth);
                height = Math.Max(12, Console.WindowHeight);
            }
            catch
            {
                width = 100;
                height = 30;
            }
        }

        private static void ClearConsoleSafe()
        {
            AnsiWriter.ClearViewport();
        }

        private static void TryAddEvent(BlockingCollection<ScreenEvent> queue, ScreenEvent ev)
        {
            try
            {
                if (!queue.IsAddingCompleted)
                {
                    queue.Add(ev);
                }
            }
            catch
            {
                // Ignore events arriving during disposal.
            }
        }
    }
}
