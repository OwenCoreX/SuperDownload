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
        private static void Render(List<SettingEntry> entries, EditorState state, ConsoleStrings strings)
        {
            GetWindowSize(out int width, out int height);
            state.WindowWidth = width;

            // 1. Top title bar
            string baseTitle = state.InDeveloperView
                ? strings.SettingsEditorDeveloperTitle
                : strings.SettingsEditorTitle;
            string title = state.IsDirty
                ? $"{baseTitle} {strings.SettingsEditorModifiedTag}"
                : baseTitle;
            AnsiWriter.WriteAt(0, 0, HtopBar.Title(title, width), width, padRight: true);

            // 2. Bottom htop bar
            List<HtopItem> barItems = BuildBarItems(entries, state, strings);
            IReadOnlyList<IReadOnlyList<ColoredSegment>> barRows = HtopBar.Layout(barItems, width, out IReadOnlyList<HtopHitbox> hitboxes);
            int barHeight = Math.Max(1, barRows.Count);
            int bottomBarStartRow = Math.Max(3, height - barHeight);
            int statusRow = Math.Max(2, bottomBarStartRow - 1);
            int contentStartRow = 1;
            int contentViewportRows = Math.Max(1, statusRow - contentStartRow);

            state.ContentStartRow = contentStartRow;
            state.ContentViewportRows = contentViewportRows;
            state.StatusRow = statusRow;
            state.BottomBarStartRow = bottomBarStartRow;
            state.Hitboxes = hitboxes;

            // 3. Build JSONC visual lines
            int contentWidth = Math.Max(24, width - 1); // reserve 1 col for scrollbar
            state.VisualLines = BuildJsoncVisualLines(entries, state, strings, contentWidth);
            state.TotalVisualLines = state.VisualLines.Count;

            int maxScroll = GetMaxScroll(state);
            state.ScrollOffset = Math.Clamp(state.ScrollOffset, 0, maxScroll);

            // 4. Render viewport with VS Code gutter and scrollbar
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

            for (int r = 0; r < contentViewportRows; r++)
            {
                int screenRow = contentStartRow + r;
                int lineIdx = state.ScrollOffset + r;

                if (lineIdx < state.VisualLines.Count)
                {
                    VisualLine vline = state.VisualLines[lineIdx];
                    bool isSelectedValueRow = vline.EntryIndex == state.SelectedEntryIndex && !vline.IsCommentLine;
                    Rgb? rowBg = isSelectedValueRow ? (state.IsEditing ? VsEditBg : VsSelectedBg) : null;

                    AnsiWriter.WriteAt(
                        0,
                        screenRow,
                        vline.Segments,
                        contentWidth,
                        padRight: true,
                        padBg: rowBg);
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
            items.Add(new HtopItem("Ctrl+S", strings.SettingsEditorBarSave, "save", Enabled: true));
            items.Add(new HtopItem("R", strings.SettingsEditorBarReset, "reset", Enabled: true));
            items.Add(new HtopItem("Esc", strings.SettingsEditorBarBack, "back", Enabled: true));
            return items;
        }

        private static List<VisualLine> BuildJsoncVisualLines(
            List<SettingEntry> entries,
            EditorState state,
            ConsoleStrings strings,
            int contentWidth)
        {
            var lines = new List<VisualLine>(entries.Count * 3 + 6);
            int lineNum = 1;
            const int gutterWidth = 6; // e.g. "  12 │"

            void AddRawLine(int entryIdx, bool isComment, IReadOnlyList<ColoredSegment> body, Rgb? rowBg = null, bool activeNum = false)
            {
                var segs = new List<ColoredSegment>(body.Count + 2)
                {
                    new(
                        $"{lineNum,4} ",
                        Fg: activeNum ? VsLineNumActive : VsLineNum,
                        Bg: rowBg,
                        Bold: activeNum,
                        FallbackFg: activeNum ? ConsoleColor.White : ConsoleColor.DarkGray),
                    new(
                        "│ ",
                        Fg: UIColors.DarkGray,
                        Bg: rowBg,
                        FallbackFg: ConsoleColor.DarkGray)
                };
                segs.AddRange(body);
                lines.Add(new VisualLine(lineNum, entryIdx, isComment, segs));
                lineNum++;
            }

            // Opening brace "{"
            AddRawLine(-1, false, [new ColoredSegment("{", Fg: VsBrace, Bold: true, FallbackFg: ConsoleColor.Yellow)]);

            string? currentSection = null;
            for (int i = 0; i < entries.Count; i++)
            {
                SettingEntry entry = entries[i];
                string? entrySection = entry.SectionName ?? (entry.IndentLevel == 2 ? "download" : null);
                string? nextSection = i + 1 < entries.Count
                    ? (entries[i + 1].SectionName ?? (entries[i + 1].IndentLevel == 2 ? "download" : null))
                    : null;

                if (!string.Equals(entrySection, currentSection, StringComparison.Ordinal))
                {
                    if (currentSection != null)
                    {
                        bool hasFollowingSection = entrySection != null;
                        AddRawLine(-1, false,
                        [
                            new ColoredSegment("  "),
                            new ColoredSegment("}", Fg: VsBrace, Bold: true, FallbackFg: ConsoleColor.Yellow),
                            new ColoredSegment(hasFollowingSection ? "," : string.Empty, Fg: VsPunctuation, FallbackFg: ConsoleColor.Gray)
                        ]);
                    }

                    if (entrySection != null)
                    {
                        if (i > 0)
                        {
                            AddRawLine(-1, false, Array.Empty<ColoredSegment>());
                        }

                        string sectionComment = entrySection == "developer"
                            ? (strings.IsZh
                                ? "  // 开发者选项（高级调试与手动引擎参数控制）"
                                : "  // Developer options (advanced diagnostics and manual engine overrides)")
                            : (strings.IsZh
                                ? "  // 映射到 DownloadOption 的下载引擎选项"
                                : "  // Download engine options mapped to DownloadOption");
                        AddRawLine(-1, true, [new ColoredSegment(sectionComment, Fg: VsComment, FallbackFg: ConsoleColor.DarkGreen)]);

                        AddRawLine(-1, false,
                        [
                            new ColoredSegment("  "),
                            new ColoredSegment($"\"{entrySection}\"", Fg: VsKey, FallbackFg: ConsoleColor.Cyan),
                            new ColoredSegment(": ", Fg: VsPunctuation, FallbackFg: ConsoleColor.Gray),
                            new ColoredSegment("{", Fg: VsBrace, Bold: true, FallbackFg: ConsoleColor.Yellow)
                        ]);
                    }

                    currentSection = entrySection;
                }

                string indent = entrySection == null ? "  " : "    ";
                bool isSelected = i == state.SelectedEntryIndex;
                Rgb? rowBg = isSelected ? (state.IsEditing ? VsEditBg : VsSelectedBg) : null;

                // Single-language comment line strictly following strings.IsZh!
                string commentText = strings.IsZh ? entry.ZhComment : entry.EnComment;
                int commentBudget = Math.Max(16, contentWidth - gutterWidth - indent.Length - 4);
                foreach (string wrapped in TextWidth.Wrap(commentText, commentBudget))
                {
                    AddRawLine(i, true,
                    [
                        new ColoredSegment($"{indent}// {wrapped}", Fg: VsComment, FallbackFg: ConsoleColor.DarkGreen)
                    ]);
                }

                // Key-Value line
                bool isLastInSection = !string.Equals(nextSection, entrySection, StringComparison.Ordinal);
                bool hasTrailingComma = entrySection == null
                    ? i + 1 < entries.Count
                    : !isLastInSection;

                var kvSegs = new List<ColoredSegment>
                {
                    new(indent, Bg: rowBg),
                    new($"\"{entry.Key}\"", Fg: VsKey, Bg: rowBg, Bold: isSelected, FallbackFg: ConsoleColor.Cyan),
                    new(": ", Fg: VsPunctuation, Bg: rowBg, FallbackFg: ConsoleColor.Gray)
                };

                if (isSelected && state.IsEditing)
                {
                    AppendInlineEditorSegments(kvSegs, state.EditBuffer, state.EditCursor, Math.Max(16, contentWidth - gutterWidth - indent.Length - entry.Key.Length - 8));
                    if (entry.Key == "taskbarColor" && UIColors.TryParseHexRgb(state.EditBuffer, out Rgb liveRgb))
                    {
                        kvSegs.Add(new ColoredSegment(" ", Bg: rowBg));
                        kvSegs.Add(new ColoredSegment("■", Fg: liveRgb, Bg: rowBg, FallbackFg: AnsiWriter.ApproximateConsoleColor(liveRgb)));
                    }
                }
                else
                {
                    AppendFormattedValueSegments(kvSegs, entry, state.Edited, rowBg);

                    if (hasTrailingComma)
                    {
                        kvSegs.Add(new ColoredSegment(",", Fg: VsPunctuation, Bg: rowBg, FallbackFg: ConsoleColor.Gray));
                    }

                    if (isSelected)
                    {
                        string hint = entry.Kind is SettingKind.Bool or SettingKind.Enum
                            ? "  " + strings.SettingsEditorToggleHint
                            : entry.SupportsFolderPicker
                                ? "  " + strings.SettingsEditorBrowseHint
                                : "  " + strings.SettingsEditorEditHint;
                        kvSegs.Add(new ColoredSegment(hint, Fg: UIColors.Yellow, Bg: rowBg, FallbackFg: ConsoleColor.Yellow));
                    }
                }

                AddRawLine(i, false, kvSegs, rowBg, activeNum: isSelected);

                if (!isLastInSection)
                {
                    AddRawLine(-1, false, Array.Empty<ColoredSegment>());
                }
            }

            if (currentSection != null)
            {
                AddRawLine(-1, false,
                [
                    new ColoredSegment("  "),
                    new ColoredSegment("}", Fg: VsBrace, Bold: true, FallbackFg: ConsoleColor.Yellow)
                ]);
            }

            AddRawLine(-1, false, [new ColoredSegment("}", Fg: VsBrace, Bold: true, FallbackFg: ConsoleColor.Yellow)]);

            return lines;
        }

        private static void AppendFormattedValueSegments(
            List<ColoredSegment> segs,
            SettingEntry entry,
            ConsoleAppSettings settings,
            Rgb? rowBg)
        {
            string token = entry.GetDisplayToken(settings);

            if (entry.Kind == SettingKind.StringArray)
            {
                List<string> list = settings.HashAlgorithms ?? [];
                segs.Add(new ColoredSegment("[", Fg: VsBrace, Bg: rowBg, FallbackFg: ConsoleColor.Yellow));
                for (int i = 0; i < list.Count; i++)
                {
                    if (i > 0)
                    {
                        segs.Add(new ColoredSegment(", ", Fg: VsPunctuation, Bg: rowBg, FallbackFg: ConsoleColor.Gray));
                    }

                    segs.Add(new ColoredSegment(JsonSerializer.Serialize(list[i]), Fg: VsString, Bg: rowBg, FallbackFg: ConsoleColor.DarkYellow));
                }

                segs.Add(new ColoredSegment("]", Fg: VsBrace, Bg: rowBg, FallbackFg: ConsoleColor.Yellow));
                return;
            }

            if (entry.IsNullValue(settings))
            {
                segs.Add(new ColoredSegment("null", Fg: VsBoolNull, Bg: rowBg, FallbackFg: ConsoleColor.Blue));
                return;
            }

            (Rgb fg, ConsoleColor fallback) = token.StartsWith('"')
                ? (VsString, ConsoleColor.DarkYellow)
                : entry.Kind switch
                {
                    SettingKind.Bool => (VsBoolNull, ConsoleColor.Blue),
                    SettingKind.Int or SettingKind.Long or SettingKind.Double => (VsNumber, ConsoleColor.Green),
                    _ => (VsString, ConsoleColor.DarkYellow)
                };

            segs.Add(new ColoredSegment(token, Fg: fg, Bg: rowBg, FallbackFg: fallback));

            if (entry.Key == "taskbarColor" && UIColors.TryParseHexRgb(entry.GetEditText(settings), out Rgb previewRgb))
            {
                segs.Add(new ColoredSegment(" ", Bg: rowBg));
                segs.Add(new ColoredSegment("■", Fg: previewRgb, Bg: rowBg, FallbackFg: AnsiWriter.ApproximateConsoleColor(previewRgb)));
            }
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
