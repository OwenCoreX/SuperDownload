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
    /// <summary>
    /// Result returned by <see cref="SettingsEditorScreen.Show"/>.
    /// <see cref="SettingsEditorScreen.Show"/> 返回的编辑结果。
    /// </summary>
    public sealed record SettingsEditorResult(
        bool Saved,
        bool RestartRecommended,
        ConsoleAppSettings UpdatedSettings);

    /// <summary>
    /// Full-screen interactive VS Code Dark+ style JSONC settings editor with mouse wheel,
    /// scrollbar drag, click-to-toggle, inline text editing, and hot-reload saving.
    /// 全屏交互式 VS Code Dark+ 风格 JSONC 设置编辑器，支持鼠标滚轮、滚动条拖动、点击切换、内联文本编辑与热生效保存。
    /// </summary>
    public static class SettingsEditorScreen
    {
        // VS Code Dark+ JSONC syntax highlighting palette
        private static readonly Rgb VsComment = new(106, 153, 85);       // #6A9955
        private static readonly Rgb VsKey = new(156, 220, 254);          // #9CDCFE
        private static readonly Rgb VsString = new(206, 145, 120);       // #CE9178
        private static readonly Rgb VsNumber = new(181, 206, 168);       // #B5CEA8
        private static readonly Rgb VsBoolNull = new(86, 156, 214);      // #569CD6
        private static readonly Rgb VsBrace = new(255, 215, 0);          // #FFD700
        private static readonly Rgb VsPunctuation = new(212, 212, 212);  // #D4D4D4
        private static readonly Rgb VsLineNum = new(133, 133, 133);      // #858585
        private static readonly Rgb VsLineNumActive = new(220, 220, 220);
        private static readonly Rgb VsSelectedBg = new(38, 79, 120);     // #264F78
        private static readonly Rgb VsEditBg = new(30, 58, 95);          // #1E3A5F
        private static readonly Rgb VsCursorBg = new(243, 244, 246);
        private static readonly Rgb VsCursorFg = new(15, 23, 42);
        private static readonly Rgb VsStatusBg = new(24, 34, 48);

        private static readonly string[] SupportedHashAlgorithms =
        [
            "MD5", "SHA1", "SHA256", "SHA384", "SHA512",
            "SHA3-256", "SHA3-384", "SHA3-512", "CRC32", "XxHash64"
        ];

        private enum SettingKind
        {
            Bool,
            Enum,
            String,
            NullableString,
            Int,
            Long,
            Double,
            StringArray
        }

        private sealed class SettingEntry
        {
            public required string Key { get; init; }
            public required int IndentLevel { get; init; }
            public required SettingKind Kind { get; init; }
            public required string EnComment { get; init; }
            public required string ZhComment { get; init; }
            public string[]? EnumOptions { get; init; }
            public bool RequiresRestart { get; init; }
            public required Func<ConsoleAppSettings, string> GetEditText { get; init; }
            public required Func<ConsoleAppSettings, string> GetDisplayToken { get; init; }
            public required Func<ConsoleAppSettings, bool> IsNullValue { get; init; }
            public required Action<ConsoleAppSettings> ToggleOrCycle { get; init; }
            public required Func<ConsoleAppSettings, string, ConsoleStrings, string?> TryApplyText { get; init; }
            public required Func<ConsoleAppSettings, ConsoleAppSettings, bool> HasChanged { get; init; }
        }

        private sealed record VisualLine(
            int LineNumber,
            int EntryIndex,
            bool IsCommentLine,
            IReadOnlyList<ColoredSegment> Segments);

        private abstract record ScreenEvent;
        private sealed record KeyScreenEvent(ConsoleKeyEvent Key) : ScreenEvent;
        private sealed record MouseClickEvent(ConsoleMouseClick Click) : ScreenEvent;
        private sealed record MouseRightClickEvent(ConsoleMouseClick Click) : ScreenEvent;
        private sealed record MouseWheelEvent(ConsoleMouseWheel Wheel) : ScreenEvent;
        private sealed record MouseDragEvent(ConsoleMouseClick Drag) : ScreenEvent;
        private sealed record ResizeScreenEvent(int Width, int Height) : ScreenEvent;

        private sealed class EditorState
        {
            public required ConsoleAppSettings Original { get; init; }
            public required ConsoleAppSettings Edited { get; set; }
            public required string ConfigFilePath { get; init; }
            public int SelectedEntryIndex { get; set; }
            public int ScrollOffset { get; set; }
            public bool IsEditing { get; set; }
            public string EditBuffer { get; set; } = string.Empty;
            public int EditCursor { get; set; }
            public bool IsDirty { get; set; }
            public string? StatusMessage { get; set; }
            public Rgb? StatusColor { get; set; }
            public bool DraggingScrollbar { get; set; }

            // Layout metrics updated during Render
            public int ContentStartRow { get; set; } = 1;
            public int ContentViewportRows { get; set; } = 10;
            public int TotalVisualLines { get; set; }
            public int StatusRow { get; set; }
            public int BottomBarStartRow { get; set; }
            public int WindowWidth { get; set; } = 80;
            public List<VisualLine> VisualLines { get; set; } = [];
            public IReadOnlyList<HtopHitbox> Hitboxes { get; set; } = Array.Empty<HtopHitbox>();
        }

        /// <summary>
        /// Opens the full-screen interactive VS Code Dark+ JSONC settings editor.
        /// 打开全屏交互式 VS Code Dark+ 风格 JSONC 设置编辑器。
        /// </summary>
        public static SettingsEditorResult Show(
            ConsoleAppSettings currentSettings,
            string configFilePath,
            ConsoleStrings strings)
        {
            ArgumentNullException.ThrowIfNull(currentSettings);
            ArgumentNullException.ThrowIfNull(strings);

            if (Console.IsInputRedirected || Console.IsOutputRedirected)
            {
                return new SettingsEditorResult(Saved: false, RestartRecommended: false, UpdatedSettings: currentSettings);
            }

            List<SettingEntry> entries = BuildEntries();
            var state = new EditorState
            {
                Original = currentSettings.Clone(),
                Edited = currentSettings.Clone(),
                ConfigFilePath = configFilePath
            };

            using var events = new BlockingCollection<ScreenEvent>();
            using var input = new ConsoleInput();

            input.KeyPressed += k => TryAddEvent(events, new KeyScreenEvent(k));
            input.MouseClicked += m => TryAddEvent(events, new MouseClickEvent(m));
            input.MouseRightClicked += m => TryAddEvent(events, new MouseRightClickEvent(m));
            input.MouseWheelScrolled += w => TryAddEvent(events, new MouseWheelEvent(w));
            input.MouseDragged += d => TryAddEvent(events, new MouseDragEvent(d));
            input.Resized += (w, h) => TryAddEvent(events, new ResizeScreenEvent(w, h));

            bool previousCursorVisible = true;
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    previousCursorVisible = Console.CursorVisible;
                }

                Console.CursorVisible = false;
            }
            catch
            {
                // Ignore cursor visibility failures on unsupported terminals.
            }

            input.Start();

            try
            {
                ClearConsoleSafe();
                Render(entries, state, GetActiveStrings(state, strings));

                while (true)
                {
                    ScreenEvent ev = events.Take();
                    ConsoleStrings activeStrings = GetActiveStrings(state, strings);

                    if (ev is ResizeScreenEvent)
                    {
                        ClearConsoleSafe();
                        Render(entries, state, activeStrings);
                        continue;
                    }

                    if (ev is MouseWheelEvent wheelEv)
                    {
                        int step = wheelEv.Wheel.Delta > 0 ? -3 : 3;
                        state.ScrollOffset = Math.Clamp(state.ScrollOffset + step, 0, GetMaxScroll(state));
                        Render(entries, state, activeStrings);
                        continue;
                    }

                    if (ev is MouseDragEvent dragEv)
                    {
                        if (state.DraggingScrollbar || dragEv.Drag.X >= state.WindowWidth - 2)
                        {
                            state.DraggingScrollbar = true;
                            ScrollToScreenRow(dragEv.Drag.Y, state);
                            Render(entries, state, activeStrings);
                        }

                        continue;
                    }

                    if (ev is MouseRightClickEvent)
                    {
                        if (state.IsEditing)
                        {
                            PasteIntoEditBuffer(state);
                            Render(entries, state, activeStrings);
                        }

                        continue;
                    }

                    if (ev is MouseClickEvent mouseEv)
                    {
                        state.DraggingScrollbar = false;
                        SettingsEditorResult? mouseResult = HandleMouseClick(mouseEv.Click, entries, state, activeStrings, events);
                        if (mouseResult != null)
                        {
                            return mouseResult;
                        }

                        Render(entries, state, GetActiveStrings(state, strings));
                        continue;
                    }

                    if (ev is KeyScreenEvent keyEv)
                    {
                        SettingsEditorResult? keyResult = HandleKeyPress(keyEv.Key, entries, state, activeStrings, events);
                        if (keyResult != null)
                        {
                            return keyResult;
                        }

                        Render(entries, state, GetActiveStrings(state, strings));
                    }
                }
            }
            finally
            {
                try
                {
                    Console.ResetColor();
                    Console.CursorVisible = previousCursorVisible;
                }
                catch
                {
                    // Ignore cleanup failures.
                }
            }
        }

        private static ConsoleStrings GetActiveStrings(EditorState state, ConsoleStrings fallback)
        {
            if (string.IsNullOrWhiteSpace(state.Edited.Language))
            {
                return fallback;
            }

            return ConsoleStrings.FromLanguage(state.Edited.Language);
        }

        private static SettingsEditorResult? HandleMouseClick(
            ConsoleMouseClick click,
            List<SettingEntry> entries,
            EditorState state,
            ConsoleStrings strings,
            BlockingCollection<ScreenEvent> events)
        {
            if (!click.IsLeftButton)
            {
                return null;
            }

            // 1. Check bottom htop bar hitboxes
            int barRowOffset = click.Y - state.BottomBarStartRow;
            if (barRowOffset >= 0)
            {
                foreach (HtopHitbox hb in state.Hitboxes)
                {
                    if (hb.RowOffset == barRowOffset && click.X >= hb.StartCol && click.X < hb.EndColExclusive)
                    {
                        return ExecuteBarAction(hb.ActionId, entries, state, strings, events);
                    }
                }

                return null;
            }

            // 2. Check scrollbar click
            if (click.Y >= state.ContentStartRow &&
                click.Y < state.ContentStartRow + state.ContentViewportRows &&
                click.X >= state.WindowWidth - 1 &&
                state.TotalVisualLines > state.ContentViewportRows)
            {
                state.DraggingScrollbar = true;
                ScrollToScreenRow(click.Y, state);
                return null;
            }

            // 3. Check content row click
            if (click.Y >= state.ContentStartRow && click.Y < state.ContentStartRow + state.ContentViewportRows)
            {
                int visualIdx = state.ScrollOffset + (click.Y - state.ContentStartRow);
                if (visualIdx >= 0 && visualIdx < state.VisualLines.Count)
                {
                    int clickedEntry = state.VisualLines[visualIdx].EntryIndex;
                    if (clickedEntry >= 0 && clickedEntry < entries.Count)
                    {
                        if (state.IsEditing && clickedEntry != state.SelectedEntryIndex)
                        {
                            TryCommitEdit(entries, state, strings);
                        }

                        if (clickedEntry == state.SelectedEntryIndex)
                        {
                            ActivateSelectedEntry(entries, state);
                        }
                        else
                        {
                            state.SelectedEntryIndex = clickedEntry;
                            state.StatusMessage = null;
                            EnsureSelectedVisible(state);

                            // Single-click on a bool/enum value row toggles immediately without needing a second click or Enter.
                            // 单击布尔/枚举值行直接切换，无需二次点击或按 Enter。
                            if (!state.VisualLines[visualIdx].IsCommentLine &&
                                entries[clickedEntry].Kind is SettingKind.Bool or SettingKind.Enum)
                            {
                                ActivateSelectedEntry(entries, state);
                            }
                        }
                    }
                }
            }

            return null;
        }

        private static SettingsEditorResult? HandleKeyPress(
            ConsoleKeyEvent key,
            List<SettingEntry> entries,
            EditorState state,
            ConsoleStrings strings,
            BlockingCollection<ScreenEvent> events)
        {
            if (state.IsEditing)
            {
                HandleInlineEditKey(key, entries, state, strings);
                return null;
            }

            // Ctrl+S -> Save & Hot-Apply
            if (key.Ctrl && !key.Alt && (key.ConsoleKey == ConsoleKey.S || key.UnicodeChar == '\u0013'))
            {
                return SaveAndFinish(entries, state, strings, events);
            }

            // Ctrl+C -> Cancel/Back
            if (key.Ctrl && !key.Alt && (key.ConsoleKey == ConsoleKey.C || key.UnicodeChar == '\u0003'))
            {
                return new SettingsEditorResult(Saved: false, RestartRecommended: false, UpdatedSettings: state.Original);
            }

            switch (key.ConsoleKey)
            {
                case ConsoleKey.Escape:
                    return new SettingsEditorResult(Saved: false, RestartRecommended: false, UpdatedSettings: state.Original);

                case ConsoleKey.UpArrow:
                    if (state.SelectedEntryIndex > 0)
                    {
                        state.SelectedEntryIndex--;
                        state.StatusMessage = null;
                        EnsureSelectedVisible(state);
                    }
                    else
                    {
                        state.ScrollOffset = 0;
                    }

                    return null;

                case ConsoleKey.DownArrow:
                    if (state.SelectedEntryIndex < entries.Count - 1)
                    {
                        state.SelectedEntryIndex++;
                        state.StatusMessage = null;
                        EnsureSelectedVisible(state);
                    }
                    else
                    {
                        state.ScrollOffset = GetMaxScroll(state);
                    }

                    return null;

                case ConsoleKey.PageUp:
                    state.SelectedEntryIndex = Math.Max(0, state.SelectedEntryIndex - 5);
                    state.StatusMessage = null;
                    EnsureSelectedVisible(state);
                    return null;

                case ConsoleKey.PageDown:
                    state.SelectedEntryIndex = Math.Min(entries.Count - 1, state.SelectedEntryIndex + 5);
                    state.StatusMessage = null;
                    EnsureSelectedVisible(state);
                    return null;

                case ConsoleKey.Home:
                    state.SelectedEntryIndex = 0;
                    state.ScrollOffset = 0;
                    state.StatusMessage = null;
                    return null;

                case ConsoleKey.End:
                    state.SelectedEntryIndex = entries.Count - 1;
                    state.ScrollOffset = GetMaxScroll(state);
                    state.StatusMessage = null;
                    return null;

                case ConsoleKey.LeftArrow:
                case ConsoleKey.RightArrow:
                    if (state.SelectedEntryIndex >= 0 && state.SelectedEntryIndex < entries.Count)
                    {
                        SettingEntry selectedEntry = entries[state.SelectedEntryIndex];
                        if (selectedEntry.Kind is SettingKind.Bool or SettingKind.Enum)
                        {
                            selectedEntry.ToggleOrCycle(state.Edited);
                            state.IsDirty = true;
                            state.StatusMessage = null;
                        }
                    }

                    return null;

                case ConsoleKey.Enter:
                case ConsoleKey.Spacebar:
                    ActivateSelectedEntry(entries, state);
                    return null;

                case ConsoleKey.R:
                    if (!key.Ctrl && !key.Alt)
                    {
                        ResetToDefaults(state, strings);
                    }

                    return null;

                default:
                    return null;
            }
        }

        private static SettingsEditorResult? ExecuteBarAction(
            string actionId,
            List<SettingEntry> entries,
            EditorState state,
            ConsoleStrings strings,
            BlockingCollection<ScreenEvent> events)
        {
            switch (actionId)
            {
                case "edit":
                    ActivateSelectedEntry(entries, state);
                    return null;

                case "save":
                    if (state.IsEditing && !TryCommitEdit(entries, state, strings))
                    {
                        return null;
                    }

                    return SaveAndFinish(entries, state, strings, events);

                case "reset":
                    ResetToDefaults(state, strings);
                    return null;

                case "back":
                    return new SettingsEditorResult(Saved: false, RestartRecommended: false, UpdatedSettings: state.Original);

                case "commit":
                    TryCommitEdit(entries, state, strings);
                    return null;

                case "cancel_edit":
                    state.IsEditing = false;
                    state.StatusMessage = null;
                    return null;

                default:
                    return null;
            }
        }

        private static void ActivateSelectedEntry(List<SettingEntry> entries, EditorState state)
        {
            if (state.SelectedEntryIndex < 0 || state.SelectedEntryIndex >= entries.Count)
            {
                return;
            }

            SettingEntry entry = entries[state.SelectedEntryIndex];
            state.StatusMessage = null;

            if (entry.Kind is SettingKind.Bool or SettingKind.Enum)
            {
                entry.ToggleOrCycle(state.Edited);
                state.IsDirty = true;
            }
            else
            {
                state.IsEditing = true;
                state.EditBuffer = entry.GetEditText(state.Edited);
                state.EditCursor = state.EditBuffer.Length;
            }
        }

        private static void HandleInlineEditKey(
            ConsoleKeyEvent key,
            List<SettingEntry> entries,
            EditorState state,
            ConsoleStrings strings)
        {
            // Ctrl+V -> Paste
            if (key.Ctrl && !key.Alt && (key.ConsoleKey == ConsoleKey.V || key.UnicodeChar == '\u0016'))
            {
                PasteIntoEditBuffer(state);
                return;
            }

            switch (key.ConsoleKey)
            {
                case ConsoleKey.Enter:
                    TryCommitEdit(entries, state, strings);
                    return;

                case ConsoleKey.Escape:
                    state.IsEditing = false;
                    state.StatusMessage = null;
                    return;

                case ConsoleKey.LeftArrow:
                    state.EditCursor = Math.Max(0, state.EditCursor - 1);
                    return;

                case ConsoleKey.RightArrow:
                    state.EditCursor = Math.Min(state.EditBuffer.Length, state.EditCursor + 1);
                    return;

                case ConsoleKey.Home:
                    state.EditCursor = 0;
                    return;

                case ConsoleKey.End:
                    state.EditCursor = state.EditBuffer.Length;
                    return;

                case ConsoleKey.Backspace:
                    if (state.EditCursor > 0 && state.EditBuffer.Length > 0)
                    {
                        state.EditBuffer = state.EditBuffer.Remove(state.EditCursor - 1, 1);
                        state.EditCursor--;
                    }

                    return;

                case ConsoleKey.Delete:
                    if (state.EditCursor < state.EditBuffer.Length)
                    {
                        state.EditBuffer = state.EditBuffer.Remove(state.EditCursor, 1);
                    }

                    return;

                default:
                    char ch = key.UnicodeChar;
                    if ((!key.Ctrl || key.Alt) && ch >= 0x20 && ch != '\u007F' && !char.IsControl(ch))
                    {
                        state.EditBuffer = state.EditBuffer.Insert(state.EditCursor, ch.ToString());
                        state.EditCursor++;
                    }

                    return;
            }
        }

        private static void PasteIntoEditBuffer(EditorState state)
        {
            string? clip = ClipboardHelper.TryGetText();
            if (string.IsNullOrEmpty(clip))
            {
                return;
            }

            string cleaned = new(clip.Where(c => c >= ' ' && c != '\u007F' && c != '\r' && c != '\n').ToArray());
            if (cleaned.Length == 0)
            {
                return;
            }

            state.EditBuffer = state.EditBuffer.Insert(state.EditCursor, cleaned);
            state.EditCursor += cleaned.Length;
        }

        private static bool TryCommitEdit(List<SettingEntry> entries, EditorState state, ConsoleStrings strings)
        {
            if (state.SelectedEntryIndex < 0 || state.SelectedEntryIndex >= entries.Count)
            {
                state.IsEditing = false;
                return true;
            }

            SettingEntry entry = entries[state.SelectedEntryIndex];
            string? error = entry.TryApplyText(state.Edited, state.EditBuffer, strings);
            if (!string.IsNullOrWhiteSpace(error))
            {
                state.StatusMessage = strings.SettingsEditorValidationError(error);
                state.StatusColor = UIColors.Red;
                return false;
            }

            state.IsEditing = false;
            state.IsDirty = true;
            state.StatusMessage = null;
            return true;
        }

        private static void ResetToDefaults(EditorState state, ConsoleStrings strings)
        {
            state.IsEditing = false;
            state.Edited = ConsoleSettingsManager.CreateDefaultSettings();
            state.IsDirty = true;
            state.StatusMessage = strings.SettingsEditorResetNotice;
            state.StatusColor = UIColors.Yellow;
        }

        private static SettingsEditorResult? SaveAndFinish(
            List<SettingEntry> entries,
            EditorState state,
            ConsoleStrings strings,
            BlockingCollection<ScreenEvent> events)
        {
            try
            {
                ConsoleSettingsManager.Save(state.Edited, state.ConfigFilePath);
            }
            catch (Exception ex)
            {
                state.StatusMessage = strings.SettingsEditorSaveError(ex.Message);
                state.StatusColor = UIColors.Red;
                return null;
            }

            bool restartRecommended = entries.Any(e => e.RequiresRestart && e.HasChanged(state.Original, state.Edited));
            ConsoleStrings finalStrings = GetActiveStrings(state, strings);

            state.IsDirty = false;
            state.StatusMessage = restartRecommended
                ? finalStrings.SettingsEditorSavedRestartNotice
                : finalStrings.SettingsEditorSavedHotReloadNotice;
            state.StatusColor = restartRecommended ? UIColors.Orange : UIColors.BrightGreen;

            Render(entries, state, finalStrings);
            // Allow immediate single-key/click dismissal instead of blocking unconditionally.
            // 支持任意按键或点击立即跳过保存提示，避免无谓阻塞等待。
            events.TryTake(out _, restartRecommended ? 900 : 450);

            return new SettingsEditorResult(
                Saved: true,
                RestartRecommended: restartRecommended,
                UpdatedSettings: state.Edited);
        }

        private static void Render(List<SettingEntry> entries, EditorState state, ConsoleStrings strings)
        {
            GetWindowSize(out int width, out int height);
            state.WindowWidth = width;

            // 1. Top title bar
            string title = state.IsDirty
                ? $"{strings.SettingsEditorTitle} {strings.SettingsEditorModifiedTag}"
                : strings.SettingsEditorTitle;
            AnsiWriter.WriteAt(0, 0, HtopBar.Title(title, width), width, padRight: true);

            // 2. Bottom htop bar
            List<HtopItem> barItems = BuildBarItems(state, strings);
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

        private static List<HtopItem> BuildBarItems(EditorState state, ConsoleStrings strings)
        {
            if (state.IsEditing)
            {
                return
                [
                    new HtopItem("Enter", strings.SettingsEditorBarCommit, "commit", Enabled: true),
                    new HtopItem("Esc", strings.SettingsEditorBarCancelEdit, "cancel_edit", Enabled: true)
                ];
            }

            return
            [
                new HtopItem("Enter", strings.SettingsEditorBarEditToggle, "edit", Enabled: true),
                new HtopItem("Ctrl+S", strings.SettingsEditorBarSave, "save", Enabled: true),
                new HtopItem("R", strings.SettingsEditorBarReset, "reset", Enabled: true),
                new HtopItem("Esc", strings.SettingsEditorBarBack, "back", Enabled: true)
            ];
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

            bool openedDownloadBlock = false;
            int lastRootIndex = entries.FindLastIndex(e => e.IndentLevel == 1);
            int lastDownloadIndex = entries.FindLastIndex(e => e.IndentLevel == 2);

            for (int i = 0; i < entries.Count; i++)
            {
                SettingEntry entry = entries[i];

                if (entry.IndentLevel == 2 && !openedDownloadBlock)
                {
                    openedDownloadBlock = true;
                    AddRawLine(-1, false, Array.Empty<ColoredSegment>());

                    string sectionComment = strings.IsZhCn
                        ? "  // 映射到 DownloadOption 的下载引擎选项"
                        : "  // Download engine options mapped to DownloadOption";
                    AddRawLine(-1, true, [new ColoredSegment(sectionComment, Fg: VsComment, FallbackFg: ConsoleColor.DarkGreen)]);

                    AddRawLine(-1, false,
                    [
                        new ColoredSegment("  "),
                        new ColoredSegment("\"download\"", Fg: VsKey, FallbackFg: ConsoleColor.Cyan),
                        new ColoredSegment(": ", Fg: VsPunctuation, FallbackFg: ConsoleColor.Gray),
                        new ColoredSegment("{", Fg: VsBrace, Bold: true, FallbackFg: ConsoleColor.Yellow)
                    ]);
                }

                string indent = entry.IndentLevel == 1 ? "  " : "    ";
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
                bool hasTrailingComma = entry.IndentLevel == 1
                    ? true // "download" object follows root entries
                    : i < lastDownloadIndex;

                var kvSegs = new List<ColoredSegment>
                {
                    new(indent, Bg: rowBg),
                    new($"\"{entry.Key}\"", Fg: VsKey, Bg: rowBg, Bold: isSelected, FallbackFg: ConsoleColor.Cyan),
                    new(": ", Fg: VsPunctuation, Bg: rowBg, FallbackFg: ConsoleColor.Gray)
                };

                if (isSelected && state.IsEditing)
                {
                    AppendInlineEditorSegments(kvSegs, state.EditBuffer, state.EditCursor, Math.Max(16, contentWidth - gutterWidth - indent.Length - entry.Key.Length - 8));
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
                            : "  " + strings.SettingsEditorEditHint;
                        kvSegs.Add(new ColoredSegment(hint, Fg: UIColors.Yellow, Bg: rowBg, FallbackFg: ConsoleColor.Yellow));
                    }
                }

                AddRawLine(i, false, kvSegs, rowBg, activeNum: isSelected);

                if (i != lastRootIndex && i != lastDownloadIndex)
                {
                    AddRawLine(-1, false, Array.Empty<ColoredSegment>());
                }
            }

            if (openedDownloadBlock)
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

            (Rgb fg, ConsoleColor fallback) = entry.Kind switch
            {
                SettingKind.Bool => (VsBoolNull, ConsoleColor.Blue),
                SettingKind.Int or SettingKind.Long or SettingKind.Double => (VsNumber, ConsoleColor.Green),
                _ => (VsString, ConsoleColor.DarkYellow)
            };

            segs.Add(new ColoredSegment(token, Fg: fg, Bg: rowBg, FallbackFg: fallback));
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

        private static List<SettingEntry> BuildEntries()
        {
            return
            [
                // Root settings
                MakeEnumEntry(
                    "language", 1, ["system", "en-us", "zh-cn", "zh-tw"],
                    "Display language for ConsoleApp (\"system\", \"en-us\", \"zh-cn\", \"zh-tw\").",
                    "控制台应用程序显示语言（\"system\"、\"en-us\"、\"zh-cn\"、\"zh-tw\"）。",
                    s => s.Language, (s, v) => s.Language = v),

                MakeStringEntry(
                    "saveDirectory", 1,
                    "Save directory: \"download\", \"user/download\", or an absolute path.",
                    "保存目录：\"download\"（默认）、\"user/download\"（系统下载目录）或绝对路径。",
                    s => s.SaveDirectory, (s, v) => s.SaveDirectory = v, allowEmpty: false),

                MakeEnumEntry(
                    "workerSummaryMode", 1, ["ask", "always", "never"],
                    "Display Worker Summary after completion (\"ask\", \"always\", \"never\").",
                    "下载完成后是否显示工人工作总结（\"ask\" 询问、\"always\" 总是、\"never\" 从不）。",
                    s => s.WorkerSummaryMode, (s, v) => s.WorkerSummaryMode = v),

                MakeEnumEntry(
                    "saveDownloadLog", 1, ["always", "never"],
                    "Save per-download IDE-friendly log files into ./Logs (\"always\", \"never\").",
                    "是否将每个下载任务的日志保存至 ./Logs 目录（\"always\" 总是、\"never\" 从不）。",
                    s => s.SaveDownloadLog, (s, v) => s.SaveDownloadLog = v),

                MakeEnumEntry(
                    "performanceBarStyle", 1, ["htop", "text"],
                    "System performance bar style during downloads (\"htop\", \"text\").",
                    "下载期间顶部系统性能栏风格（\"htop\" 仪表条、\"text\" 紧凑文本）。",
                    s => s.PerformanceBarStyle, (s, v) => s.PerformanceBarStyle = v),

                MakeEnumEntry(
                    "telemetryMode", 1, ["geek", "compact"],
                    "Session telemetry footer display mode (\"geek\" 4-category detailed, \"compact\" classic 2-row).",
                    "下载会话底部遥测面板模式（\"geek\" 四类极客详情、\"compact\" 经典双行紧凑）。",
                    s => s.TelemetryMode, (s, v) => s.TelemetryMode = v),

                MakeEnumEntry(
                    "summaryLayout", 1, ["dual", "classic"],
                    "Post-download summary layout style (\"dual\", \"classic\").",
                    "下载完成后总结界面的排版布局（\"dual\" 双栏、\"classic\" 经典单栏）。",
                    s => s.SummaryLayout, (s, v) => s.SummaryLayout = v),

                new SettingEntry
                {
                    Key = "hashAlgorithms",
                    IndentLevel = 1,
                    Kind = SettingKind.StringArray,
                    EnComment = "Hash algorithms computed after download (comma-separated, empty disables: MD5, SHA1, SHA256, SHA384, SHA512, SHA3-256, SHA3-384, SHA3-512, CRC32, XxHash64).",
                    ZhComment = "下载完成后计算的校验哈希算法（逗号分隔，留空禁用：MD5, SHA1, SHA256, SHA384, SHA512, SHA3-256, SHA3-384, SHA3-512, CRC32, XxHash64）。",
                    GetEditText = s => string.Join(", ", s.HashAlgorithms ?? []),
                    GetDisplayToken = s => JsonSerializer.Serialize(s.HashAlgorithms ?? []),
                    IsNullValue = _ => false,
                    ToggleOrCycle = _ => { },
                    TryApplyText = (s, raw, str) =>
                    {
                        string trimmed = raw.Trim().Trim('[', ']');
                        if (string.IsNullOrWhiteSpace(trimmed))
                        {
                            s.HashAlgorithms = [];
                            return null;
                        }

                        var parsed = new List<string>();
                        foreach (string part in trimmed.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
                        {
                            string clean = part.Trim().Trim('"', '\'');
                            string? canonical = SupportedHashAlgorithms.FirstOrDefault(a => a.Equals(clean, StringComparison.OrdinalIgnoreCase));
                            if (canonical == null)
                            {
                                return str.SettingsEditorValidationInvalidHash(clean);
                            }

                            if (!parsed.Contains(canonical, StringComparer.OrdinalIgnoreCase))
                            {
                                parsed.Add(canonical);
                            }
                        }

                        s.HashAlgorithms = parsed;
                        return null;
                    },
                    HasChanged = (a, b) => !(a.HashAlgorithms ?? []).SequenceEqual(b.HashAlgorithms ?? [], StringComparer.OrdinalIgnoreCase)
                },

                MakeEnumEntry(
                    "serverHashVerifyMode", 1, ["always", "never"],
                    "Whether to always compute and verify server-provided hashes (\"always\", \"never\").",
                    "当服务器提供哈希时是否始终计算并验证（\"always\" 总是、\"never\" 从不）。",
                    s => s.ServerHashVerifyMode, (s, v) => s.ServerHashVerifyMode = v),

                MakeEnumEntry(
                    "redownloadConflict", 1, ["ask", "keep", "overwrite"],
                    "Conflict handling when re-downloading an existing file (\"ask\", \"keep\", \"overwrite\").",
                    "重新下载已存在文件时的冲突策略（\"ask\" 询问、\"keep\" 保留重命名、\"overwrite\" 覆盖）。",
                    s => s.RedownloadConflict, (s, v) => s.RedownloadConflict = v),

                // Nested download.* settings
                MakeIntEntry(
                    "maxDegreeOfParallelism", 2, 1,
                    "Maximum concurrent workers (recommended: 16-32, suggested cap: 64).",
                    "最大并发 Worker 数量（推荐 16 ~ 32，上限建议 64）。",
                    s => s.Download.MaxDegreeOfParallelism, (s, v) => s.Download.MaxDegreeOfParallelism = v),

                MakeBoolEntry(
                    "enableAdaptiveWorkers", 2,
                    "Enable adaptive worker probing to scale concurrency upward when throughput improves (default: true).",
                    "启用自适应并发探测：吞吐持续提升时自动递增 Worker，遇瓶颈或 429/503 自动回退锁定（默认 true）。",
                    s => s.Download.EnableAdaptiveWorkers, (s, v) => s.Download.EnableAdaptiveWorkers = v),

                MakeIntEntry(
                    "maxAdaptiveWorkers", 2, 1,
                    "Hard upper cap for adaptive worker scaling (default: 128).",
                    "自适应 Worker 扩容的硬上限（默认 128）。",
                    s => s.Download.MaxAdaptiveWorkers, (s, v) => s.Download.MaxAdaptiveWorkers = v),

                MakeIntEntry(
                    "slowStartWorkerThreshold", 2, 1,
                    "Configured worker count threshold at or above which low-cap slow-start is applied (default: 16).",
                    "触发慢启动的并发配置阈值，当配置并发数 >= 该值时从低并发平稳爬坡（默认 16）。",
                    s => s.Download.SlowStartWorkerThreshold, (s, v) => s.Download.SlowStartWorkerThreshold = v),

                MakeIntEntry(
                    "headerTimeoutSeconds", 2, 1,
                    "Timeout in seconds for HTTP probing and response header handshake.",
                    "HTTP 探测与响应头握手超时时限（单位：秒）。",
                    s => s.Download.HeaderTimeoutSeconds, (s, v) => s.Download.HeaderTimeoutSeconds = v),

                MakeIntEntry(
                    "readIdleTimeoutSeconds", 2, 1,
                    "Idle timeout in seconds while reading from the network stream (default: 60).",
                    "网络数据流读取空闲超时时限（单位：秒，默认 60 秒）。",
                    s => s.Download.ReadIdleTimeoutSeconds, (s, v) => s.Download.ReadIdleTimeoutSeconds = v),

                MakeIntEntry(
                    "maxConsecutiveRetries", 2, 0,
                    "Maximum consecutive retry attempts for a single chunk on transient failures.",
                    "单个分块遭遇瞬时故障时的最大连续重试次数。",
                    s => s.Download.MaxConsecutiveRetries, (s, v) => s.Download.MaxConsecutiveRetries = v),

                MakeIntEntry(
                    "maxRetryDelaySeconds", 2, 1,
                    "Upper bound in seconds for exponential backoff retry delay.",
                    "指数退避重试的最大延迟时限（单位：秒）。",
                    s => s.Download.MaxRetryDelaySeconds, (s, v) => s.Download.MaxRetryDelaySeconds = v),

                MakeIntEntry(
                    "bufferSize", 2, 4096,
                    "Buffer size in bytes per read/write operation (default: 65536 = 64 KiB).",
                    "网络流读取与写入的单块缓冲区大小（单位：字节，默认 65536 = 64 KiB）。",
                    s => s.Download.BufferSize, (s, v) => s.Download.BufferSize = v),

                MakeBoolEntry(
                    "enablePreAllocation", 2,
                    "Pre-allocate disk space at startup to prevent file fragmentation.",
                    "启动时进行磁盘空间预分配，防止文件碎片化。",
                    s => s.Download.EnablePreAllocation, (s, v) => s.Download.EnablePreAllocation = v),

                MakeBoolEntry(
                    "flushToDiskWhenCompleted", 2,
                    "Flush file buffers to physical disk on completion or pause.",
                    "任务完成或暂停时强制执行底层物理刷盘。",
                    s => s.Download.FlushToDiskWhenCompleted, (s, v) => s.Download.FlushToDiskWhenCompleted = v),

                MakeStringEntry(
                    "userAgent", 2,
                    "Custom User-Agent request header string.",
                    "自定义请求头中的 User-Agent 字符串。",
                    s => s.Download.UserAgent, (s, v) => s.Download.UserAgent = v, allowEmpty: false),

                MakeEnumEntry(
                    "proxyMode", 2, ["system", "direct", "custom"],
                    "Proxy mode: \"system\" (OS default), \"direct\" (bypass proxy/TUN), or \"custom\".",
                    "代理模式：\"system\"（跟随系统）、\"direct\"（强制直连）、\"custom\"（自定义代理）。",
                    s => s.Download.ProxyMode, (s, v) => s.Download.ProxyMode = v),

                MakeNullableStringEntry(
                    "proxyUrl", 2,
                    "Custom proxy URL when proxyMode is \"custom\" (e.g. \"http://127.0.0.1:7890\"), or empty/null.",
                    "自定义代理地址（如 \"http://127.0.0.1:7890\" 或 \"socks5://127.0.0.1:7891\"；留空或 null 表示无）。",
                    s => s.Download.ProxyUrl, (s, v) => s.Download.ProxyUrl = v),

                MakeBoolEntry(
                    "enableWorkStealing", 2,
                    "Enable work stealing so idle workers split and help slow active chunks.",
                    "启用工作窃取：空闲 Worker 自动拆分并接管慢速分块的一半剩余区间。",
                    s => s.Download.EnableWorkStealing, (s, v) => s.Download.EnableWorkStealing = v),

                MakeLongEntry(
                    "minStealChunkSize", 2, 1024,
                    "Minimum byte size per chunk after a work-stealing split (default: 524288 = 512 KiB).",
                    "工作窃取拆分后每个分块的最小字节数（默认 524288 = 512 KiB）。",
                    s => s.Download.MinStealChunkSize, (s, v) => s.Download.MinStealChunkSize = v),

                MakeBoolEntry(
                    "enableSpeedSmoothing", 2,
                    "Apply Exponential Moving Average (EMA) smoothing to reported download speed.",
                    "对实时下载速度启用指数移动平均（EMA）平滑处理，减少速度跳变。",
                    s => s.Download.EnableSpeedSmoothing, (s, v) => s.Download.EnableSpeedSmoothing = v),

                MakeDoubleEntry(
                    "speedSmoothingAlpha", 2, 0.0, 1.0,
                    "EMA smoothing factor alpha in (0, 1]; smaller values are smoother (default: 0.2).",
                    "EMA 速度平滑系数 alpha，范围 (0, 1]；值越小越平滑（默认 0.2）。",
                    s => s.Download.SpeedSmoothingAlpha, (s, v) => s.Download.SpeedSmoothingAlpha = v),

                MakeIntEntry(
                    "progressReportIntervalMs", 2, 50,
                    "Interval in milliseconds between progress updates (default: 500 ms).",
                    "下载进度事件上报的时间间隔（单位：毫秒，默认 500 毫秒）。",
                    s => s.Download.ProgressReportIntervalMs, (s, v) => s.Download.ProgressReportIntervalMs = v),

                MakeIntEntry(
                    "checkpointSaveIntervalSeconds", 2, 1,
                    "Interval in seconds between periodic checkpoint saves (default: 2 s).",
                    "断点续传校验文件周期性落盘间隔（单位：秒，默认 2 秒）。",
                    s => s.Download.CheckpointSaveIntervalSeconds, (s, v) => s.Download.CheckpointSaveIntervalSeconds = v),

                MakeIntEntry(
                    "maxAutomaticRedirections", 2, 0,
                    "Maximum number of HTTP 3xx redirections followed automatically (default: 10).",
                    "单次请求允许自动跟随的最大 HTTP 3xx 重定向次数（默认 10 次）。",
                    s => s.Download.MaxAutomaticRedirections, (s, v) => s.Download.MaxAutomaticRedirections = v),

                MakeLongEntry(
                    "minChunkSize", 2, 4096,
                    "Minimum chunk size in bytes for multi-threaded splitting (default: 524288 = 512 KiB).",
                    "多线程分块策略的最小分块字节数（默认 524288 = 512 KiB）。",
                    s => s.Download.MinChunkSize, (s, v) => s.Download.MinChunkSize = v),

                MakeLongEntry(
                    "maxChunkSize", 2, 4096,
                    "Maximum chunk size in bytes for multi-threaded splitting (default: 33554432 = 32 MiB).",
                    "多线程分块策略的最大分块字节数（默认 33554432 = 32 MiB）。",
                    s => s.Download.MaxChunkSize, (s, v) => s.Download.MaxChunkSize = v),

                MakeIntEntry(
                    "chunkReadTimeoutSeconds", 2, 1,
                    "Per-chunk read idle timeout in seconds to rapidly abort zombie TCP connections (default: 8 s).",
                    "多线程单分块读取空闲超时时限（单位：秒，默认 8 秒），用于快速掐断僵尸 TCP 连接。",
                    s => s.Download.ChunkReadTimeoutSeconds, (s, v) => s.Download.ChunkReadTimeoutSeconds = v),

                MakeLongEntry(
                    "minChunkSpeedBytesPerSecond", 2, 0,
                    "Minimum sustained per-chunk throughput in bytes/sec (default: 32768 = 32 KiB/s; 0 disables).",
                    "单分块最低持续速率阈值（单位：字节/秒，默认 32768 = 32 KiB/s；设为 0 表示禁用）。",
                    s => s.Download.MinChunkSpeedBytesPerSecond, (s, v) => s.Download.MinChunkSpeedBytesPerSecond = v),

                MakeBoolEntry(
                    "enableHedgedRequests", 2,
                    "Enable endgame hedged backup requests so idle workers race slow tail chunks (default: true).",
                    "启用收尾阶段对冲备份请求，让空闲 Worker 并发竞速慢速尾块以消除长尾卡顿（默认 true）。",
                    s => s.Download.EnableHedgedRequests, (s, v) => s.Download.EnableHedgedRequests = v),

                MakeIntEntry(
                    "hedgeTriggerDelaySeconds", 2, 1,
                    "Delay in seconds before an idle worker launches a hedged backup request for a slow tail chunk (default: 3 s).",
                    "空闲 Worker 对慢速尾块发起对冲备份请求前的触发等待延迟（单位：秒，默认 3 秒）。",
                    s => s.Download.HedgeTriggerDelaySeconds, (s, v) => s.Download.HedgeTriggerDelaySeconds = v),

                MakeIntEntry(
                    "maxHedgedCopiesPerChunk", 2, 1,
                    "Maximum concurrent hedged backup racers per chunk (clamped to 1..4, default: 2).",
                    "单个分块允许同时发起的最大对冲备份竞速并发数（自动钳制在 1..4 范围内，默认 2）。",
                    s => s.Download.MaxHedgedCopiesPerChunk, (s, v) => s.Download.MaxHedgedCopiesPerChunk = v),

                MakeLongEntry(
                    "maxBytesPerSecond", 2, 0,
                    "Global download speed limit in bytes/sec (0 = unlimited).",
                    "全局下载速率上限（单位：字节/秒，0 表示不限速）。",
                    s => s.Download.MaxBytesPerSecond, (s, v) => s.Download.MaxBytesPerSecond = v),

                MakeEnumEntry(
                    "httpVersionMode", 2, ["auto", "http3", "http2", "http1.1"],
                    "Preferred HTTP protocol version mode: \"auto\", \"http3\", \"http2\", or \"http1.1\".",
                    "首选 HTTP 协议版本协商模式：\"auto\"、\"http3\"、\"http2\" 或 \"http1.1\"。",
                    s => s.Download.HttpVersionMode, (s, v) => s.Download.HttpVersionMode = v),

                MakeBoolEntry(
                    "autoProbeCompanionHash", 2,
                    "Automatically probe companion checksum files (e.g. .sha256, SHA256SUMS) when no hash is in headers/URL.",
                    "当响应头与链接均未提供预期哈希时，自动探测伴随校验文件（如 .sha256、SHA256SUMS）。",
                    s => s.Download.AutoProbeCompanionHash, (s, v) => s.Download.AutoProbeCompanionHash = v),

                MakeNullableStringEntry(
                    "referer", 2,
                    "Optional default HTTP Referer header value, or empty/null.",
                    "可选的默认 HTTP Referer 请求头（留空或 null 表示不设置）。",
                    s => s.Download.Referer, (s, v) => s.Download.Referer = v),

                MakeNullableStringEntry(
                    "cookie", 2,
                    "Optional default HTTP Cookie header value, or empty/null.",
                    "可选的默认 HTTP Cookie 请求头（留空或 null 表示不设置）。",
                    s => s.Download.Cookie, (s, v) => s.Download.Cookie = v),

                MakeNullableStringEntry(
                    "authorization", 2,
                    "Optional default HTTP Authorization header value (e.g. \"Bearer <token>\"), or empty/null.",
                    "可选的默认 HTTP Authorization 认证头（如 \"Bearer <token>\"；留空或 null 表示不设置）。",
                    s => s.Download.Authorization, (s, v) => s.Download.Authorization = v)
            ];
        }

        private static SettingEntry MakeBoolEntry(
            string key,
            int indent,
            string en,
            string zh,
            Func<ConsoleAppSettings, bool> getter,
            Action<ConsoleAppSettings, bool> setter) => new()
        {
            Key = key,
            IndentLevel = indent,
            Kind = SettingKind.Bool,
            EnComment = en,
            ZhComment = zh,
            GetEditText = s => getter(s) ? "true" : "false",
            GetDisplayToken = s => getter(s) ? "true" : "false",
            IsNullValue = _ => false,
            ToggleOrCycle = s => setter(s, !getter(s)),
            TryApplyText = (s, raw, _) =>
            {
                if (bool.TryParse(raw.Trim(), out bool val))
                {
                    setter(s, val);
                    return null;
                }

                return "true / false";
            },
            HasChanged = (a, b) => getter(a) != getter(b)
        };

        private static SettingEntry MakeEnumEntry(
            string key,
            int indent,
            string[] options,
            string en,
            string zh,
            Func<ConsoleAppSettings, string> getter,
            Action<ConsoleAppSettings, string> setter) => new()
        {
            Key = key,
            IndentLevel = indent,
            Kind = SettingKind.Enum,
            EnumOptions = options,
            EnComment = en,
            ZhComment = zh,
            GetEditText = getter,
            GetDisplayToken = s => JsonSerializer.Serialize(getter(s)),
            IsNullValue = _ => false,
            ToggleOrCycle = s => setter(s, CycleOption(getter(s), options)),
            TryApplyText = (s, raw, _) =>
            {
                string trimmed = raw.Trim().Trim('"');
                string? matched = options.FirstOrDefault(o => o.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
                if (matched == null)
                {
                    return string.Join(" / ", options);
                }

                setter(s, matched);
                return null;
            },
            HasChanged = (a, b) => !string.Equals(getter(a), getter(b), StringComparison.OrdinalIgnoreCase)
        };

        private static SettingEntry MakeStringEntry(
            string key,
            int indent,
            string en,
            string zh,
            Func<ConsoleAppSettings, string> getter,
            Action<ConsoleAppSettings, string> setter,
            bool allowEmpty) => new()
        {
            Key = key,
            IndentLevel = indent,
            Kind = SettingKind.String,
            EnComment = en,
            ZhComment = zh,
            GetEditText = getter,
            GetDisplayToken = s => JsonSerializer.Serialize(getter(s)),
            IsNullValue = _ => false,
            ToggleOrCycle = _ => { },
            TryApplyText = (s, raw, str) =>
            {
                string trimmed = raw.Trim();
                if (!allowEmpty && string.IsNullOrWhiteSpace(trimmed))
                {
                    return str.IsZhCn ? "不能为空" : "Cannot be empty";
                }

                setter(s, trimmed);
                return null;
            },
            HasChanged = (a, b) => !string.Equals(getter(a), getter(b), StringComparison.Ordinal)
        };

        private static SettingEntry MakeNullableStringEntry(
            string key,
            int indent,
            string en,
            string zh,
            Func<ConsoleAppSettings, string?> getter,
            Action<ConsoleAppSettings, string?> setter) => new()
        {
            Key = key,
            IndentLevel = indent,
            Kind = SettingKind.NullableString,
            EnComment = en,
            ZhComment = zh,
            GetEditText = s => getter(s) ?? string.Empty,
            GetDisplayToken = s => getter(s) == null ? "null" : JsonSerializer.Serialize(getter(s)),
            IsNullValue = s => getter(s) == null,
            ToggleOrCycle = _ => { },
            TryApplyText = (s, raw, _) =>
            {
                string trimmed = raw.Trim();
                if (string.IsNullOrEmpty(trimmed) || trimmed.Equals("null", StringComparison.OrdinalIgnoreCase))
                {
                    setter(s, null);
                }
                else
                {
                    setter(s, trimmed);
                }

                return null;
            },
            HasChanged = (a, b) => !string.Equals(getter(a), getter(b), StringComparison.Ordinal)
        };

        private static SettingEntry MakeIntEntry(
            string key,
            int indent,
            int minValue,
            string en,
            string zh,
            Func<ConsoleAppSettings, int> getter,
            Action<ConsoleAppSettings, int> setter) => new()
        {
            Key = key,
            IndentLevel = indent,
            Kind = SettingKind.Int,
            EnComment = en,
            ZhComment = zh,
            GetEditText = s => getter(s).ToString(CultureInfo.InvariantCulture),
            GetDisplayToken = s => getter(s).ToString(CultureInfo.InvariantCulture),
            IsNullValue = _ => false,
            ToggleOrCycle = _ => { },
            TryApplyText = (s, raw, str) =>
            {
                if (!int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int val) || val < minValue)
                {
                    if (minValue == 1) return str.SettingsEditorValidationPositiveInt;
                    if (minValue == 0) return str.SettingsEditorValidationNonNegativeInt;
                    return str.SettingsEditorValidationMinInt(minValue);
                }

                setter(s, val);
                return null;
            },
            HasChanged = (a, b) => getter(a) != getter(b)
        };

        private static SettingEntry MakeLongEntry(
            string key,
            int indent,
            long minValue,
            string en,
            string zh,
            Func<ConsoleAppSettings, long> getter,
            Action<ConsoleAppSettings, long> setter) => new()
        {
            Key = key,
            IndentLevel = indent,
            Kind = SettingKind.Long,
            EnComment = en,
            ZhComment = zh,
            GetEditText = s => getter(s).ToString(CultureInfo.InvariantCulture),
            GetDisplayToken = s => getter(s).ToString(CultureInfo.InvariantCulture),
            IsNullValue = _ => false,
            ToggleOrCycle = _ => { },
            TryApplyText = (s, raw, str) =>
            {
                if (!long.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long val) || val < minValue)
                {
                    return str.SettingsEditorValidationMinLong(minValue);
                }

                setter(s, val);
                return null;
            },
            HasChanged = (a, b) => getter(a) != getter(b)
        };

        private static SettingEntry MakeDoubleEntry(
            string key,
            int indent,
            double exclusiveMin,
            double inclusiveMax,
            string en,
            string zh,
            Func<ConsoleAppSettings, double> getter,
            Action<ConsoleAppSettings, double> setter) => new()
        {
            Key = key,
            IndentLevel = indent,
            Kind = SettingKind.Double,
            EnComment = en,
            ZhComment = zh,
            GetEditText = s => getter(s).ToString("0.####", CultureInfo.InvariantCulture),
            GetDisplayToken = s => getter(s).ToString("0.####", CultureInfo.InvariantCulture),
            IsNullValue = _ => false,
            ToggleOrCycle = _ => { },
            TryApplyText = (s, raw, str) =>
            {
                if (!double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double val) ||
                    double.IsNaN(val) || double.IsInfinity(val) ||
                    val <= exclusiveMin || val > inclusiveMax)
                {
                    return str.SettingsEditorValidationRangeDouble(exclusiveMin, inclusiveMax);
                }

                setter(s, val);
                return null;
            },
            HasChanged = (a, b) => Math.Abs(getter(a) - getter(b)) > 1e-9
        };

        private static void TryAddEvent(BlockingCollection<ScreenEvent> events, ScreenEvent ev)
        {
            try
            {
                events.Add(ev);
            }
            catch
            {
                // Ignore events arriving during disposal.
            }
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
                width = 80;
                height = 24;
            }
        }

        private static void ClearConsoleSafe()
        {
            try
            {
                Console.ResetColor();
                Console.Clear();
            }
            catch
            {
                // Ignore clear failures.
            }
        }
    }
}
