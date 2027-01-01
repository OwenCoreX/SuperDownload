using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using SuperDownload.ConsoleApp.Configuration;
using SuperDownload.ConsoleApp.Localization;

namespace SuperDownload.ConsoleApp.UI
{
    public static partial class SettingsEditorScreen
    {
        private static readonly Rgb ActiveItemBg = new(33, 47, 68);
        private static readonly Rgb HoverItemBg = new(24, 34, 49);
        private static readonly Rgb MutedGray = new(128, 128, 128);
        private static readonly Rgb CardTitleFg = new(226, 232, 240);

        private static void Render(List<SettingEntry> entries, EditorState state, ConsoleStrings strings)
        {
            GetWindowSize(out int width, out int height);
            state.WindowWidth = width;

            // 1. Top title bar
            string baseTitle = state.InDeveloperView
                ? strings.SettingsEditorCardDeveloperTitle
                : strings.SettingsEditorCardTitle;
            string title = state.IsDirty
                ? $"{baseTitle} {strings.SettingsEditorModifiedTag}"
                : baseTitle;
            AnsiWriter.WriteAt(0, 0, HtopBar.Title(title, width), width, padRight: true);

            // 2. Top htop category tab bar
            HtopItem[] topTabItems = BuildTopTabItems(state, strings);
            IReadOnlyList<IReadOnlyList<ColoredSegment>> topTabRows = HtopBar.LayoutTabs(
                topTabItems,
                GetCategoryActionId(state.ActiveCategory),
                width,
                out IReadOnlyList<HtopHitbox> topHitboxes,
                hoveredActionId: state.HoveredTopTabActionId);
            int topBarRowCount = Math.Max(1, topTabRows.Count);
            state.TopBarStartRow = 1;
            state.TopBarRowCount = topBarRowCount;
            state.TopBarHitboxes = topHitboxes;

            for (int i = 0; i < topTabRows.Count; i++)
            {
                AnsiWriter.WriteAt(0, 1 + i, topTabRows[i], width, padRight: true);
            }

            // 3. Bottom htop bar
            List<HtopItem> barItems = BuildBarItems(entries, state, strings);
            IReadOnlyList<IReadOnlyList<ColoredSegment>> barRows = HtopBar.Layout(
                barItems,
                width,
                out IReadOnlyList<HtopHitbox> hitboxes,
                hoveredActionId: state.HoveredBarActionId);
            int barHeight = Math.Max(1, barRows.Count);
            int bottomBarStartRow = Math.Max(4 + topBarRowCount, height - barHeight);
            int statusRow = Math.Max(3 + topBarRowCount, bottomBarStartRow - 1);
            int contentStartRow = 1 + topBarRowCount;
            int contentViewportRows = Math.Max(1, statusRow - contentStartRow);

            state.ContentStartRow = contentStartRow;
            state.ContentViewportRows = contentViewportRows;
            state.StatusRow = statusRow;
            state.BottomBarStartRow = bottomBarStartRow;
            state.Hitboxes = hitboxes;

            // 4. Build visual lines for Settings form view
            int contentWidth = Math.Max(24, width - 1); // reserve 1 col for scrollbar
            state.VisualLines = BuildCardVisualLines(entries, state, strings, contentWidth);
            state.TotalVisualLines = state.VisualLines.Count;

            int maxScroll = GetMaxScroll(state);
            state.ScrollOffset = Math.Clamp(state.ScrollOffset, 0, maxScroll);

            // 5. Render viewport with scrollbar and bottom-clipping protection
            bool showScrollbar = state.TotalVisualLines > contentViewportRows;
            int thumbSize = contentViewportRows;
            int thumbStart = 0;
            if (showScrollbar)
            {
                thumbSize = Math.Max(1, (int)Math.Round((double)contentViewportRows * contentViewportRows / state.TotalVisualLines));
                thumbStart = maxScroll > 0
                    ? (int)Math.Round((double)state.ScrollOffset / maxScroll * (contentViewportRows - thumbSize))
                    : 0;
            }

            // Prevent cutting a multi-line Card item in half at the bottom edge of the viewport.
            int visibleLineLimit = state.ScrollOffset + contentViewportRows;
            if (visibleLineLimit < state.VisualLines.Count)
            {
                int lastVisibleEntry = state.VisualLines[visibleLineLimit - 1].EntryIndex;
                if (lastVisibleEntry >= 0 && state.VisualLines[visibleLineLimit].EntryIndex == lastVisibleEntry)
                {
                    while (visibleLineLimit > state.ScrollOffset &&
                           state.VisualLines[visibleLineLimit - 1].EntryIndex == lastVisibleEntry)
                    {
                        visibleLineLimit--;
                    }
                }
            }

            state.VisibleLineLimit = visibleLineLimit;

            for (int r = 0; r < contentViewportRows; r++)
            {
                int screenRow = contentStartRow + r;
                int lineIdx = state.ScrollOffset + r;

                if (lineIdx < state.VisualLines.Count && lineIdx < visibleLineLimit)
                {
                    VisualLine vline = state.VisualLines[lineIdx];
                    AnsiWriter.WriteAt(
                        0,
                        screenRow,
                        vline.Segments,
                        contentWidth,
                        padRight: true,
                        padBg: vline.RowBg);
                }
                else
                {
                    AnsiWriter.ClearRow(screenRow, contentWidth);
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

            // 5. Render status/hint bar directly above bottom htop bar
            RenderStatusRow(state, strings, width);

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

        private static void RenderStatusRow(EditorState state, ConsoleStrings strings, int width)
        {
            var segs = new List<ColoredSegment>();

            if (!string.IsNullOrWhiteSpace(state.StatusMessage))
            {
                Rgb fg = state.StatusColor ?? UIColors.Cyan;
                segs.Add(new ColoredSegment(
                    " " + state.StatusMessage,
                    Fg: fg,
                    Bg: VsStatusBg,
                    Bold: true,
                    FallbackFg: AnsiWriter.ApproximateConsoleColor(fg),
                    FallbackBg: ConsoleColor.DarkGray));
            }
            else if (state.IsEditing)
            {
                segs.Add(new ColoredSegment(
                    " " + strings.SettingsEditorInlineEditHint,
                    Fg: UIColors.Yellow,
                    Bg: VsStatusBg,
                    Bold: false,
                    FallbackFg: ConsoleColor.Yellow,
                    FallbackBg: ConsoleColor.DarkGray));
            }
            else
            {
                string pathInfo = strings.SettingsEditorStatusPath(state.ConfigFilePath);
                segs.Add(new ColoredSegment(
                    " " + TextWidth.Ellipsize(pathInfo, Math.Max(10, width - 2)),
                    Fg: UIColors.Gray,
                    Bg: VsStatusBg,
                    Bold: false,
                    FallbackFg: ConsoleColor.Gray,
                    FallbackBg: ConsoleColor.DarkGray));
            }

            AnsiWriter.WriteAt(0, state.StatusRow, segs, width, padRight: true, padBg: VsStatusBg);
        }

        private static List<HtopItem> BuildBarItems(List<SettingEntry> entries, EditorState state, ConsoleStrings strings)
        {
            bool canBrowseFolder = IsFolderPickerSelected(entries, state);

            if (state.IsEditing)
            {
                var editItems = new List<HtopItem>
                {
                    new("Enter", strings.SettingsEditorBarCommit, "commit", Enabled: true)
                };
                if (canBrowseFolder)
                {
                    editItems.Add(new HtopItem("F2", strings.SettingsEditorBarBrowseFolder, "browse_folder", Enabled: true));
                }

                editItems.Add(new HtopItem("Esc", strings.SettingsEditorBarCancelEdit, "cancel_edit", Enabled: true));
                return editItems;
            }

            var items = new List<HtopItem>
            {
                new("Enter", strings.SettingsEditorBarEditToggle, "edit", Enabled: true)
            };
            if (canBrowseFolder)
            {
                items.Add(new HtopItem("F2", strings.SettingsEditorBarBrowseFolder, "browse_folder", Enabled: true));
            }

            items.Add(new HtopItem(
                "D",
                state.InDeveloperView ? strings.SettingsEditorBarStandardSettings : strings.SettingsEditorBarDeveloperOptions,
                "toggle_developer",
                Enabled: true));
            items.Add(new HtopItem(HtopBar.CtrlShortcut("S"), strings.SettingsEditorBarSave, "save", Enabled: true));
            items.Add(new HtopItem("R", strings.SettingsEditorBarReset, "reset", Enabled: true));
            items.Add(new HtopItem("Esc", strings.SettingsEditorBarBack, "back", Enabled: true));
            return items;
        }

        private static HtopItem[] BuildTopTabItems(EditorState state, ConsoleStrings strings)
        {
            List<SettingEntry> baseEntries = GetBaseEntries(state);
            bool HasCat(SettingCategory cat) => baseEntries.Any(e => e.Category == cat);

            return
            [
                new("0", strings.SettingsTabAll, "tab_all", Enabled: true),
                new("1", strings.SettingsTabGeneral, "tab_general", Enabled: HasCat(SettingCategory.General)),
                new("2", strings.SettingsTabConcurrency, "tab_concurrency", Enabled: HasCat(SettingCategory.Concurrency)),
                new("3", strings.SettingsTabNetwork, "tab_network", Enabled: HasCat(SettingCategory.Network)),
                new("4", strings.SettingsTabStorage, "tab_storage", Enabled: HasCat(SettingCategory.Storage)),
                new("5", strings.SettingsTabVerification, "tab_verify", Enabled: HasCat(SettingCategory.Verification))
            ];
        }

        private static string GetCategoryActionId(SettingCategory category) => category switch
        {
            SettingCategory.General => "tab_general",
            SettingCategory.Concurrency => "tab_concurrency",
            SettingCategory.Network => "tab_network",
            SettingCategory.Storage => "tab_storage",
            SettingCategory.Verification => "tab_verify",
            _ => "tab_all"
        };

        private static List<VisualLine> BuildCardVisualLines(
            List<SettingEntry> entries,
            EditorState state,
            ConsoleStrings strings,
            int contentWidth)
        {
            var lines = new List<VisualLine>(entries.Count * 3 + 2);
            int lineNum = 1;
            int nameColWidth = Math.Min(24, Math.Max(16, contentWidth / 2 - 4));

            // 1-row top breathing space below the htop tab bar
            lines.Add(new VisualLine(lineNum++, -1, true, Array.Empty<ColoredSegment>(), null));

            for (int i = 0; i < entries.Count; i++)
            {
                SettingEntry entry = entries[i];
                bool isSelected = i == state.SelectedEntryIndex;
                bool isHovered = !isSelected && i == state.HoveredEntryIndex;
                Rgb? itemBg = isSelected
                    ? (state.IsEditing ? VsEditBg : ActiveItemBg)
                    : (isHovered ? HoverItemBg : null);
                ConsoleColor? fallbackBg = isSelected
                    ? ConsoleColor.DarkBlue
                    : (isHovered ? ConsoleColor.DarkGray : null);

                // Fixed-width CJK-aware name column for crisp vertical alignment of values
                string rawName = strings.IsZh ? entry.ZhName : entry.EnName;
                string fittedName = TextWidth.Fit(TextWidth.Ellipsize(rawName, nameColWidth), nameColWidth, padRight: true);
                string prefix = isSelected ? "▌ " : (isHovered ? "▎ " : "  ");

                var headerSegs = new List<ColoredSegment>
                {
                    new(
                        prefix,
                        Fg: isSelected ? UIColors.HtopCyan : (isHovered ? UIColors.Gray : MutedGray),
                        Bg: itemBg,
                        Bold: isSelected,
                        FallbackFg: isSelected ? ConsoleColor.Cyan : (isHovered ? ConsoleColor.Gray : ConsoleColor.DarkGray),
                        FallbackBg: fallbackBg),
                    new(
                        fittedName,
                        Fg: isSelected || isHovered ? UIColors.White : CardTitleFg,
                        Bg: itemBg,
                        Bold: isSelected,
                        FallbackFg: isSelected || isHovered ? ConsoleColor.White : ConsoleColor.Gray,
                        FallbackBg: fallbackBg),
                    new("  ", Bg: itemBg, FallbackBg: fallbackBg)
                };

                if (isSelected && state.IsEditing)
                {
                    int editBudget = Math.Max(16, contentWidth - nameColWidth - 6);
                    AppendInlineEditorSegments(headerSegs, state.EditBuffer, state.EditCursor, editBudget);
                    if (entry.Key == "taskbarColor" && UIColors.TryParseHexRgb(state.EditBuffer, out Rgb liveRgb))
                    {
                        headerSegs.Add(new ColoredSegment(" ", Bg: itemBg, FallbackBg: fallbackBg));
                        headerSegs.Add(new ColoredSegment("■", Fg: liveRgb, Bg: itemBg, FallbackFg: AnsiWriter.ApproximateConsoleColor(liveRgb), FallbackBg: fallbackBg));
                    }
                }
                else
                {
                    string valueText = GetCardValueText(entry, state.Edited, strings);
                    headerSegs.Add(new ColoredSegment(
                        valueText,
                        Fg: VsString,
                        Bg: itemBg,
                        Bold: isSelected,
                        FallbackFg: ConsoleColor.DarkYellow,
                        FallbackBg: fallbackBg));

                    if (entry.Key == "taskbarColor" && UIColors.TryParseHexRgb(entry.GetEditText(state.Edited), out Rgb previewRgb))
                    {
                        headerSegs.Add(new ColoredSegment(" ", Bg: itemBg, FallbackBg: fallbackBg));
                        headerSegs.Add(new ColoredSegment("■", Fg: previewRgb, Bg: itemBg, FallbackFg: AnsiWriter.ApproximateConsoleColor(previewRgb), FallbackBg: fallbackBg));
                    }

                    if (isSelected)
                    {
                        string badge = entry.SupportsFolderPicker ? "  [↗ F2]" : "  [↗]";
                        headerSegs.Add(new ColoredSegment(
                            badge,
                            Fg: UIColors.HtopCyan,
                            Bg: itemBg,
                            FallbackFg: ConsoleColor.Cyan,
                            FallbackBg: fallbackBg));
                    }
                }

                lines.Add(new VisualLine(lineNum++, i, false, headerSegs, itemBg));

                // Muted gray explanation row(s), indented 2 cols under the title (2-col left margin + 2-col indent)
                string commentText = strings.IsZh ? entry.ZhComment : entry.EnComment;
                int commentBudget = Math.Max(16, contentWidth - 6);
                foreach (string wrapped in TextWidth.Wrap(commentText, commentBudget))
                {
                    lines.Add(new VisualLine(
                        lineNum++,
                        i,
                        true,
                        [
                            new ColoredSegment("    ", Bg: itemBg, FallbackBg: fallbackBg),
                            new ColoredSegment(
                                wrapped,
                                Fg: MutedGray,
                                Bg: itemBg,
                                FallbackFg: ConsoleColor.DarkGray,
                                FallbackBg: fallbackBg)
                        ],
                        itemBg));
                }

                // Clean 1-row blank gap between items (default dark background)
                if (i + 1 < entries.Count)
                {
                    lines.Add(new VisualLine(lineNum++, -1, true, Array.Empty<ColoredSegment>(), null));
                }
            }

            return lines;
        }

        private static string GetCardValueText(SettingEntry entry, ConsoleAppSettings settings, ConsoleStrings strings)
        {
            if (entry.Kind == SettingKind.StringArray)
            {
                List<string> list = settings.HashAlgorithms ?? [];
                return list.Count == 0 ? strings.SettingsCardNone : string.Join(", ", list);
            }

            if (entry.Kind == SettingKind.Bool)
            {
                return entry.GetEditText(settings) == "true"
                    ? strings.SettingsCardBoolOn
                    : strings.SettingsCardBoolOff;
            }

            if (entry.IsNullValue(settings))
            {
                return strings.SettingsCardUnset;
            }

            string raw = entry.GetEditText(settings);
            return string.IsNullOrEmpty(raw) ? strings.SettingsCardUnset : raw;
        }

        private static void AppendInlineEditorSegments(
            List<ColoredSegment> segs,
            string buffer,
            int cursor,
            int maxCols)
        {
            int safeCursor = Math.Clamp(cursor, 0, buffer.Length);
            string before = buffer[..safeCursor];
            string cursorChar = safeCursor < buffer.Length ? buffer[safeCursor].ToString() : " ";
            string after = safeCursor < buffer.Length ? buffer[(safeCursor + 1)..] : string.Empty;

            segs.Add(new ColoredSegment("[", Fg: UIColors.Yellow, Bg: VsEditBg, Bold: true, FallbackFg: ConsoleColor.Yellow));

            // Keep cursor visible within maxCols
            int budget = Math.Max(8, maxCols - 2);
            if (TextWidth.Measure(before) > budget - 2)
            {
                while (before.Length > 0 && TextWidth.Measure(before) > budget - 3)
                {
                    before = before[1..];
                }

                before = "…" + before;
            }

            if (before.Length > 0)
            {
                segs.Add(new ColoredSegment(before, Fg: UIColors.White, Bg: VsEditBg, Bold: true, FallbackFg: ConsoleColor.White));
            }

            segs.Add(new ColoredSegment(cursorChar, Fg: VsCursorFg, Bg: VsCursorBg, Bold: true, FallbackFg: ConsoleColor.Black, FallbackBg: ConsoleColor.White));

            if (after.Length > 0)
            {
                int remaining = Math.Max(0, budget - TextWidth.Measure(before) - TextWidth.Measure(cursorChar));
                string fittedAfter = TextWidth.Fit(after, remaining);
                if (fittedAfter.Length > 0)
                {
                    segs.Add(new ColoredSegment(fittedAfter, Fg: UIColors.White, Bg: VsEditBg, Bold: true, FallbackFg: ConsoleColor.White));
                }
            }

            segs.Add(new ColoredSegment("]", Fg: UIColors.Yellow, Bg: VsEditBg, Bold: true, FallbackFg: ConsoleColor.Yellow));
        }

        private static void EnsureSelectedVisible(EditorState state)
        {
            if (state.VisualLines.Count == 0)
            {
                return;
            }

            int firstIdx = state.VisualLines.FindIndex(l => l.EntryIndex == state.SelectedEntryIndex);
            int lastIdx = state.VisualLines.FindLastIndex(l => l.EntryIndex == state.SelectedEntryIndex);
            if (firstIdx < 0 || lastIdx < 0)
            {
                return;
            }

            if (firstIdx < state.ScrollOffset)
            {
                state.ScrollOffset = Math.Max(0, firstIdx - 1);
            }
            else if (lastIdx >= state.ScrollOffset + state.ContentViewportRows)
            {
                state.ScrollOffset = Math.Min(GetMaxScroll(state), lastIdx - state.ContentViewportRows + 2);
            }
        }

        private static void ScrollToScreenRow(int screenRow, EditorState state)
        {
            int maxScroll = GetMaxScroll(state);
            if (maxScroll <= 0 || state.ContentViewportRows <= 1)
            {
                state.ScrollOffset = 0;
                return;
            }

            int rel = Math.Clamp(screenRow - state.ContentStartRow, 0, state.ContentViewportRows - 1);
            double ratio = (double)rel / (state.ContentViewportRows - 1);
            state.ScrollOffset = Math.Clamp((int)Math.Round(ratio * maxScroll), 0, maxScroll);
        }

        private static int GetMaxScroll(EditorState state)
        {
            return Math.Max(0, state.TotalVisualLines - state.ContentViewportRows);
        }

        private static string CycleOption(string current, string[] options)
        {
            for (int i = 0; i < options.Length; i++)
            {
                if (string.Equals(current, options[i], StringComparison.OrdinalIgnoreCase))
                {
                    return options[(i + 1) % options.Length];
                }
            }

            return options[0];
        }

    }
}
