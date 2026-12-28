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
    public static partial class SettingsEditorScreen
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
            public string? SectionName { get; init; }
            public required SettingKind Kind { get; init; }
            public required string EnComment { get; init; }
            public required string ZhComment { get; init; }
            public string[]? EnumOptions { get; init; }
            public bool RequiresRestart { get; init; }
            public bool SupportsFolderPicker { get; init; }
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
            public bool InDeveloperView { get; set; }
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

            var state = new EditorState
            {
                Original = currentSettings.Clone(),
                Edited = currentSettings.Clone(),
                ConfigFilePath = configFilePath
            };
            List<SettingEntry> entries = GetActiveEntries(state);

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

            using IDisposable altScreen = AnsiWriter.EnterAlternateScreen();
            try
            {
                ClearConsoleSafe();
                Render(entries, state, GetActiveStrings(state, strings));

                ScreenEvent? pendingEvent = null;
                while (true)
                {
                    ScreenEvent ev = pendingEvent ?? events.Take();
                    pendingEvent = null;
                    ConsoleStrings activeStrings = GetActiveStrings(state, strings);

                    if (ev is ResizeScreenEvent)
                    {
                        while (events.TryTake(out ScreenEvent? nextEv))
                        {
                            if (nextEv is ResizeScreenEvent)
                            {
                                continue;
                            }

                            pendingEvent = nextEv;
                            break;
                        }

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

                        entries = RefreshActiveEntries(state);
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

                        entries = RefreshActiveEntries(state);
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
                HandleInlineEditKey(key, entries, state, strings, events);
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
                UIColors.ApplyTaskbarColor(state.Original.TaskbarColor);
                return new SettingsEditorResult(Saved: false, RestartRecommended: false, UpdatedSettings: state.Original);
            }

            switch (key.ConsoleKey)
            {
                case ConsoleKey.Escape:
                    if (state.InDeveloperView)
                    {
                        ToggleDeveloperView(state);
                        return null;
                    }

                    UIColors.ApplyTaskbarColor(state.Original.TaskbarColor);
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

                case ConsoleKey.F2:
                    if (IsFolderPickerSelected(entries, state))
                    {
                        BrowseFolderForSelectedEntry(entries, state, strings, events);
                    }

                    return null;

                case ConsoleKey.D:
                    if (!key.Ctrl && !key.Alt)
                    {
                        ToggleDeveloperView(state);
                    }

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

                case "browse_folder":
                    if (IsFolderPickerSelected(entries, state))
                    {
                        BrowseFolderForSelectedEntry(entries, state, strings, events);
                    }

                    return null;

                case "save":
                    if (state.IsEditing && !TryCommitEdit(entries, state, strings))
                    {
                        return null;
                    }

                    return SaveAndFinish(entries, state, strings, events);

                case "toggle_developer":
                    ToggleDeveloperView(state);
                    return null;

                case "reset":
                    ResetToDefaults(state, strings);
                    return null;

                case "back":
                    if (state.InDeveloperView)
                    {
                        ToggleDeveloperView(state);
                        return null;
                    }

                    UIColors.ApplyTaskbarColor(state.Original.TaskbarColor);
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
            ConsoleStrings strings,
            BlockingCollection<ScreenEvent> events)
        {
            // Ctrl+V -> Paste
            if (key.Ctrl && !key.Alt && (key.ConsoleKey == ConsoleKey.V || key.UnicodeChar == '\u0016'))
            {
                PasteIntoEditBuffer(state);
                return;
            }

            switch (key.ConsoleKey)
            {
                case ConsoleKey.F2:
                    if (IsFolderPickerSelected(entries, state))
                    {
                        BrowseFolderForSelectedEntry(entries, state, strings, events);
                    }

                    return;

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

        private static bool IsFolderPickerSelected(List<SettingEntry> entries, EditorState state)
        {
            return state.SelectedEntryIndex >= 0 &&
                   state.SelectedEntryIndex < entries.Count &&
                   entries[state.SelectedEntryIndex].SupportsFolderPicker;
        }

        private static void BrowseFolderForSelectedEntry(
            List<SettingEntry> entries,
            EditorState state,
            ConsoleStrings strings,
            BlockingCollection<ScreenEvent> events)
        {
            if (!IsFolderPickerSelected(entries, state))
            {
                return;
            }

            string currentRaw = state.IsEditing && !string.IsNullOrWhiteSpace(state.EditBuffer)
                ? state.EditBuffer
                : state.Edited.SaveDirectory;

            string? initialDir = null;
            try
            {
                initialDir = SaveDirectoryResolver.Resolve(currentRaw);
            }
            catch
            {
                // Ignore invalid raw path; let OS dialog use default directory.
            }

            FolderPickerResult pickerResult = FolderPicker.PickFolder(
                initialDirectory: initialDir,
                title: strings.SettingsEditorFolderDialogTitle);

            // Drain any stale console input events queued while the OS dialog was open.
            while (events.TryTake(out _))
            {
            }

            switch (pickerResult.Status)
            {
                case FolderPickerStatus.Selected when !string.IsNullOrWhiteSpace(pickerResult.SelectedPath):
                    state.Edited.SaveDirectory = pickerResult.SelectedPath;
                    state.IsEditing = false;
                    state.EditBuffer = pickerResult.SelectedPath;
                    state.EditCursor = state.EditBuffer.Length;
                    state.IsDirty = true;
                    state.StatusMessage = strings.SettingsEditorFolderSelected(pickerResult.SelectedPath);
                    state.StatusColor = UIColors.BrightGreen;
                    break;

                case FolderPickerStatus.Cancelled:
                    break;

                case FolderPickerStatus.Unavailable:
                    state.StatusMessage = strings.SettingsEditorFolderPickerUnavailable(
                        pickerResult.ErrorMessage ?? "Unavailable");
                    state.StatusColor = UIColors.Yellow;
                    break;

                default:
                    state.StatusMessage = strings.SettingsEditorFolderPickerFailed(
                        pickerResult.ErrorMessage ?? "Unknown error");
                    state.StatusColor = UIColors.Red;
                    break;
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
            UIColors.ApplyTaskbarColor(state.Edited.TaskbarColor);
            state.IsDirty = true;
            state.StatusMessage = strings.SettingsEditorResetNotice;
            state.StatusColor = UIColors.Yellow;
        }

        private static List<SettingEntry> GetActiveEntries(EditorState state)
        {
            if (state.InDeveloperView)
            {
                bool showStrategyControls = state.Edited.Developer?.ManualStrategyControl ?? false;
                return BuildDeveloperEntries(showStrategyControls);
            }

            return BuildStandardEntries();
        }

        private static List<SettingEntry> RefreshActiveEntries(EditorState state)
        {
            List<SettingEntry> entries = GetActiveEntries(state);
            state.SelectedEntryIndex = entries.Count > 0
                ? Math.Clamp(state.SelectedEntryIndex, 0, entries.Count - 1)
                : 0;
            return entries;
        }

        private static void ToggleDeveloperView(EditorState state)
        {
            state.IsEditing = false;
            state.InDeveloperView = !state.InDeveloperView;
            state.SelectedEntryIndex = 0;
            state.ScrollOffset = 0;
            state.StatusMessage = null;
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
    }
}
