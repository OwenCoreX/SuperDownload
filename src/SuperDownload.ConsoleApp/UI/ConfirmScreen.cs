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
    /// <summary>
    /// User decision returned by <see cref="ConfirmScreen"/>.
    /// <see cref="ConfirmScreen"/> 返回的用户确认操作。
    /// </summary>
    public enum ConfirmAction
    {
        Start,
        Cancel,
        Retry
    }

    /// <summary>
    /// Result of <see cref="ConfirmScreen.Show"/>, containing the chosen action and finalized file name.
    /// <see cref="ConfirmScreen.Show"/> 的返回结果，包含用户操作与最终确认的文件名。
    /// </summary>
    public sealed record ConfirmResult(
        ConfirmAction Action,
        string FileName,
        string? ProxyModeOverride = null,
        string? ProxyUrlOverride = null,
        bool? AllowInsecureTlsOverride = null,
        IReadOnlyList<string>? MirrorUrlsOverride = null,
        Dictionary<string, string>? CustomHeadersOverride = null,
        ExpectedHashInfo? ExpectedHashOverride = null,
        string? SaveDirectoryOverride = null,
        string? StrategyOverride = null);

    /// <summary>
    /// Interactive htop-style pre-download confirmation screen with inline filename editing,
    /// expandable URL/redirect chain inspection, and structured error advice on probe failure.
    /// 交互式 htop 风格下载确认界面，支持内联重命名、可展开 URL/重定向链以及探测失败错误诊断。
    /// </summary>
    public static partial class ConfirmScreen
    {
        private static readonly HashSet<char> InvalidFileNameChars = new(Path.GetInvalidFileNameChars());
        private static readonly Rgb TlsWarningBannerBg = new(127, 29, 29);
        private static readonly Rgb HtmlWarningBannerBg = new(146, 64, 14);

        private abstract record ScreenEvent;
        private sealed record KeyScreenEvent(ConsoleKeyEvent Key) : ScreenEvent;
        private sealed record MouseScreenEvent(ConsoleMouseClick Click) : ScreenEvent;
        private sealed record MouseMoveEvent(ConsoleMouseMove Move) : ScreenEvent;
        private sealed record WheelScreenEvent(ConsoleMouseWheel Wheel) : ScreenEvent;
        private sealed record ResizeScreenEvent(int Width, int Height) : ScreenEvent;

        internal sealed class RenderState
        {
            public string CurrentFileName { get; set; } = string.Empty;
            public string OriginalExtension { get; init; } = string.Empty;
            public string CurrentSaveDirectory { get; set; } = string.Empty;
            public bool SaveDirectoryChanged { get; set; }
            public string CurrentProxyMode { get; set; } = "system";
            public string CurrentProxyUrl { get; set; } = string.Empty;
            public string PreviousProxyModeBeforeEdit { get; set; } = "system";
            public bool ProxyChanged { get; set; }
            public bool AllowManualStrategy { get; set; }
            public string CurrentStrategy { get; set; } = "auto";
            public bool StrategyChanged { get; set; }
            public int StrategyContentLineIndex { get; set; } = -1;
            public long CustomMinChunkSize { get; init; }
            public long CustomMaxChunkSize { get; init; }
            public bool Expanded { get; set; } = true;
            public bool IsEditingFileName { get; set; }
            public bool IsEditingSaveDirectory { get; set; }
            public bool IsEditingProxyUrl { get; set; }
            public bool IsEditingHeader { get; set; }
            public bool IsEditingMirror { get; set; }
            public bool IsEditingExpectedHash { get; set; }
            public bool ConfirmingInsecureTls { get; set; }
            public bool? AllowInsecureTlsOverride { get; set; }
            public List<string> CurrentMirrors { get; set; } = [];
            public bool MirrorsChanged { get; set; }
            public int CompatibleMirrorCount { get; set; }
            public Dictionary<string, string> CurrentHeaders { get; set; } = new(StringComparer.OrdinalIgnoreCase);
            public bool HeadersChanged { get; set; }
            public ExpectedHashInfo? CurrentExpectedHash { get; set; }
            public bool ExpectedHashChanged { get; set; }
            public bool IsAnyInlineEdit =>
                IsEditingFileName || IsEditingSaveDirectory || IsEditingProxyUrl || IsEditingHeader || IsEditingMirror || IsEditingExpectedHash;
            public string EditBuffer { get; set; } = string.Empty;
            public int EditCursor { get; set; }
            public bool IsViewingDetails { get; set; }
            public bool MaskSensitiveData { get; set; } = true;
            public int SavedMainScrollOffset { get; set; }
            public int ScrollOffset { get; set; }
            public int FileNameContentLineIndex { get; set; } = -1;
            public int SaveDirectoryContentLineIndex { get; set; } = -1;
            public int ProxyContentLineIndex { get; set; } = -1;
            public int ContentStartRow { get; set; } = 1;
            public int ContentViewportRows { get; set; }
            public int TotalContentLines { get; set; }
            public int BottomBarStartRow { get; set; }
            public string? HoveredBarActionId { get; set; }
            public string? StatusMessage { get; set; }
            public bool StatusIsError { get; set; }
            public IReadOnlyList<HtopHitbox> Hitboxes { get; set; } = Array.Empty<HtopHitbox>();
        }

        public static ConfirmResult Show(
            HttpHeadRequestItem probe,
            string saveDirectory,
            string initialFileName,
            ConsoleAppSettings settings,
            ConsoleStrings strings,
            bool readOnlyFileName = false,
            double? resumeProgressPercent = null,
            int estimatedChunkCount = 0,
            IReadOnlyList<string>? initialMirrors = null,
            int compatibleMirrorCount = 0,
            ExpectedHashInfo? initialExpectedHash = null,
            bool readOnlySaveDirectory = false)
        {
            ArgumentNullException.ThrowIfNull(probe);
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentNullException.ThrowIfNull(strings);

            string safeInitialName = SanitizeFileName(initialFileName);
            if (string.IsNullOrWhiteSpace(safeInitialName))
            {
                safeInitialName = "download.bin";
            }

            if (Console.IsInputRedirected || Console.IsOutputRedirected)
            {
                return new ConfirmResult(ConfirmAction.Start, safeInitialName);
            }

            string initialProxyMode = NormalizeInitialProxyMode(settings.Download);
            string initialProxyUrl = settings.Download?.ProxyUrl?.Trim() ?? string.Empty;

            var initialHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (settings.Download?.CustomHeaders != null)
            {
                foreach (KeyValuePair<string, string> kv in settings.Download.CustomHeaders)
                {
                    if (!string.IsNullOrWhiteSpace(kv.Key))
                    {
                        initialHeaders[kv.Key] = kv.Value;
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(settings.Download?.Referer))
            {
                initialHeaders["Referer"] = settings.Download.Referer.Trim();
            }

            if (!string.IsNullOrWhiteSpace(settings.Download?.Cookie))
            {
                initialHeaders["Cookie"] = settings.Download.Cookie.Trim();
            }

            if (!string.IsNullOrWhiteSpace(settings.Download?.Authorization))
            {
                initialHeaders["Authorization"] = settings.Download.Authorization.Trim();
            }

            var state = new RenderState
            {
                CurrentFileName = safeInitialName,
                OriginalExtension = Path.GetExtension(safeInitialName),
                CurrentSaveDirectory = saveDirectory ?? string.Empty,
                CurrentProxyMode = initialProxyMode,
                CurrentProxyUrl = initialProxyUrl,
                PreviousProxyModeBeforeEdit = initialProxyMode,
                AllowManualStrategy = settings.Developer?.ManualStrategyControl ?? false,
                CurrentStrategy = (settings.Developer?.ManualStrategyControl ?? false)
                    ? ConsoleAppSettings.NormalizeStrategyKey(settings.Download?.Strategy)
                    : "auto",
                CustomMinChunkSize = settings.Download?.MinChunkSize >= 4096
                    ? settings.Download.MinChunkSize
                    : new DownloadOption().MinChunkSize,
                CustomMaxChunkSize = settings.Download?.MaxChunkSize >= 4096
                    ? settings.Download.MaxChunkSize
                    : new DownloadOption().MaxChunkSize,
                CurrentMirrors = initialMirrors != null ? [.. initialMirrors] : [],
                CompatibleMirrorCount = Math.Max(0, compatibleMirrorCount),
                CurrentHeaders = initialHeaders,
                CurrentExpectedHash = initialExpectedHash ?? probe.DetectedExpectedHash,
                MaskSensitiveData = SensitiveDataDisplayState.IsMaskingEnabled
            };

            using var events = new BlockingCollection<ScreenEvent>();
            using var input = new ConsoleInput();

            input.KeyPressed += k => TryAddEvent(events, new KeyScreenEvent(k));
            input.MouseClicked += m => TryAddEvent(events, new MouseScreenEvent(m));
            input.MouseMoved += m => TryAddEvent(events, new MouseMoveEvent(m));
            input.MouseWheelScrolled += w => TryAddEvent(events, new WheelScreenEvent(w));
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
                Render(probe, settings, strings, readOnlyFileName, readOnlySaveDirectory, resumeProgressPercent, estimatedChunkCount, state);

                ScreenEvent? pendingEvent = null;
                while (true)
                {
                    ScreenEvent ev = pendingEvent ?? events.Take();
                    pendingEvent = null;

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
                        Render(probe, settings, strings, readOnlyFileName, readOnlySaveDirectory, resumeProgressPercent, estimatedChunkCount, state);
                        continue;
                    }

                    if (ev is WheelScreenEvent wheelEv)
                    {
                        int delta = wheelEv.Wheel.Delta > 0 ? -3 : 3;
                        state.ScrollOffset = Math.Clamp(state.ScrollOffset + delta, 0, GetMaxScroll(state));
                        Render(probe, settings, strings, readOnlyFileName, readOnlySaveDirectory, resumeProgressPercent, estimatedChunkCount, state);
                        continue;
                    }

                    if (ev is MouseMoveEvent moveEv)
                    {
                        ConsoleMouseMove latestMove = moveEv.Move;
                        while (events.TryTake(out ScreenEvent? nextEv))
                        {
                            if (nextEv is MouseMoveEvent nextMove)
                            {
                                latestMove = nextMove.Move;
                                continue;
                            }

                            pendingEvent = nextEv;
                            break;
                        }

                        string? nextHovered = HtopBar.HitTest(state.Hitboxes, state.BottomBarStartRow, latestMove.X, latestMove.Y);
                        if (!string.Equals(nextHovered, state.HoveredBarActionId, StringComparison.Ordinal))
                        {
                            state.HoveredBarActionId = nextHovered;
                            Render(probe, settings, strings, readOnlyFileName, readOnlySaveDirectory, resumeProgressPercent, estimatedChunkCount, state);
                        }

                        continue;
                    }

                    if (ev is MouseScreenEvent mouseEv)
                    {
                        ConfirmResult? mouseResult = HandleMouseClick(
                            mouseEv.Click,
                            probe,
                            strings,
                            readOnlyFileName,
                            readOnlySaveDirectory,
                            state,
                            events);

                        if (mouseResult != null)
                        {
                            return mouseResult;
                        }

                        Render(probe, settings, strings, readOnlyFileName, readOnlySaveDirectory, resumeProgressPercent, estimatedChunkCount, state);
                        continue;
                    }

                    if (ev is KeyScreenEvent keyEv)
                    {
                        ConfirmResult? keyResult = HandleKeyPress(
                            keyEv.Key,
                            probe,
                            strings,
                            readOnlyFileName,
                            readOnlySaveDirectory,
                            state,
                            events);

                        if (keyResult != null)
                        {
                            return keyResult;
                        }

                        Render(probe, settings, strings, readOnlyFileName, readOnlySaveDirectory, resumeProgressPercent, estimatedChunkCount, state);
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

        private static ConfirmResult? HandleMouseClick(
            ConsoleMouseClick click,
            HttpHeadRequestItem probe,
            ConsoleStrings strings,
            bool readOnlyFileName,
            bool readOnlySaveDirectory,
            RenderState state,
            BlockingCollection<ScreenEvent> events)
        {
            if (!click.IsLeftButton)
            {
                return null;
            }

            // Check bottom htop bar hitboxes first
            int barRowOffset = click.Y - state.BottomBarStartRow;
            if (barRowOffset >= 0)
            {
                foreach (HtopHitbox hb in state.Hitboxes)
                {
                    if (hb.RowOffset == barRowOffset && click.X >= hb.StartCol && click.X < hb.EndColExclusive)
                    {
                        return ExecuteAction(hb.ActionId, probe, strings, readOnlyFileName, readOnlySaveDirectory, state, events);
                    }
                }
            }

            if (state.IsAnyInlineEdit)
            {
                return null;
            }

            // Clicking on the filename row enters inline edit mode
            if (probe.IsSuccess &&
                !readOnlyFileName &&
                state.FileNameContentLineIndex >= 0)
            {
                int fileNameScreenRow = state.ContentStartRow + (state.FileNameContentLineIndex - state.ScrollOffset);
                if (click.Y == fileNameScreenRow &&
                    click.Y >= state.ContentStartRow &&
                    click.Y < state.ContentStartRow + state.ContentViewportRows)
                {
                    state.StatusMessage = null;
                    EnterFileNameEditMode(state);
                    return null;
                }
            }

            // Clicking on the save directory row enters inline edit mode
            if (!readOnlySaveDirectory &&
                state.SaveDirectoryContentLineIndex >= 0)
            {
                int saveDirScreenRow = state.ContentStartRow + (state.SaveDirectoryContentLineIndex - state.ScrollOffset);
                if (click.Y == saveDirScreenRow &&
                    click.Y >= state.ContentStartRow &&
                    click.Y < state.ContentStartRow + state.ContentViewportRows)
                {
                    state.StatusMessage = null;
                    EnterSaveDirectoryEditMode(state);
                    return null;
                }
            }

            // Clicking on the proxy mode row cycles system -> direct -> custom (and edits URL in custom)
            if (state.ProxyContentLineIndex >= 0)
            {
                int proxyScreenRow = state.ContentStartRow + (state.ProxyContentLineIndex - state.ScrollOffset);
                if (click.Y == proxyScreenRow &&
                    click.Y >= state.ContentStartRow &&
                    click.Y < state.ContentStartRow + state.ContentViewportRows)
                {
                    state.StatusMessage = null;
                    CycleOrEditProxyMode(state, editIfAlreadyCustom: true);
                    return null;
                }
            }

            // Clicking on the strategy row cycles strategies (only when developer manual control is enabled)
            if (state.AllowManualStrategy && state.StrategyContentLineIndex >= 0)
            {
                int strategyScreenRow = state.ContentStartRow + (state.StrategyContentLineIndex - state.ScrollOffset);
                if (click.Y == strategyScreenRow &&
                    click.Y >= state.ContentStartRow &&
                    click.Y < state.ContentStartRow + state.ContentViewportRows)
                {
                    state.StatusMessage = null;
                    CycleStrategy(state);
                }
            }

            return null;
        }

        private static ConfirmResult? HandleKeyPress(
            ConsoleKeyEvent key,
            HttpHeadRequestItem probe,
            ConsoleStrings strings,
            bool readOnlyFileName,
            bool readOnlySaveDirectory,
            RenderState state,
            BlockingCollection<ScreenEvent> events)
        {
            if (state.IsViewingDetails)
            {
                if (key.Ctrl && key.ConsoleKey == ConsoleKey.C)
                {
                    CopyDetailsToClipboard(probe, strings, state);
                    return null;
                }

                switch (key.ConsoleKey)
                {
                    case ConsoleKey.C:
                        CopyDetailsToClipboard(probe, strings, state);
                        return null;

                    case ConsoleKey.T:
                        ToggleMaskSensitiveData(state);
                        return null;

                    case ConsoleKey.Escape:
                    case ConsoleKey.Backspace:
                    case ConsoleKey.F6:
                    case ConsoleKey.Q:
                        ExitDetailsView(state);
                        return null;

                    case ConsoleKey.UpArrow:
                        state.StatusMessage = null;
                        state.ScrollOffset = Math.Max(0, state.ScrollOffset - 1);
                        return null;

                    case ConsoleKey.DownArrow:
                        state.StatusMessage = null;
                        state.ScrollOffset = Math.Min(GetMaxScroll(state), state.ScrollOffset + 1);
                        return null;

                    case ConsoleKey.PageUp:
                        state.StatusMessage = null;
                        state.ScrollOffset = Math.Max(0, state.ScrollOffset - Math.Max(1, state.ContentViewportRows - 1));
                        return null;

                    case ConsoleKey.PageDown:
                        state.StatusMessage = null;
                        state.ScrollOffset = Math.Min(GetMaxScroll(state), state.ScrollOffset + Math.Max(1, state.ContentViewportRows - 1));
                        return null;

                    case ConsoleKey.Home:
                        state.StatusMessage = null;
                        state.ScrollOffset = 0;
                        return null;

                    case ConsoleKey.End:
                        state.StatusMessage = null;
                        state.ScrollOffset = GetMaxScroll(state);
                        return null;

                    default:
                        return null;
                }
            }

            if (state.ConfirmingInsecureTls)
            {
                switch (key.ConsoleKey)
                {
                    case ConsoleKey.Y:
                        state.ConfirmingInsecureTls = false;
                        state.AllowInsecureTlsOverride = true;
                        return BuildResult(ConfirmAction.Retry, state);

                    case ConsoleKey.N:
                    case ConsoleKey.Escape:
                        state.ConfirmingInsecureTls = false;
                        return null;

                    default:
                        return null;
                }
            }

            if (state.IsAnyInlineEdit)
            {
                return HandleEditKey(key, strings, state, events);
            }

            if (key.Ctrl && key.ConsoleKey == ConsoleKey.C)
            {
                return BuildResult(ConfirmAction.Cancel, state);
            }

            switch (key.ConsoleKey)
            {
                case ConsoleKey.Enter:
                case ConsoleKey.Spacebar:
                case ConsoleKey.S:
                    if (probe.IsSuccess)
                    {
                        return BuildResult(ConfirmAction.Start, state);
                    }

                    return null;

                case ConsoleKey.Escape:
                    return BuildResult(ConfirmAction.Cancel, state);

                case ConsoleKey.R:
                    if (!probe.IsSuccess)
                    {
                        return BuildResult(ConfirmAction.Retry, state);
                    }

                    return null;

                case ConsoleKey.I:
                    if (!probe.IsSuccess && IsTlsError(probe))
                    {
                        state.ConfirmingInsecureTls = true;
                        state.StatusMessage = null;
                    }

                    return null;

                case ConsoleKey.H:
                    state.StatusMessage = null;
                    EnterHeaderEditMode(state);
                    return null;

                case ConsoleKey.M:
                    if (probe.IsSuccess)
                    {
                        state.StatusMessage = null;
                        EnterMirrorEditMode(state);
                    }

                    return null;

                case ConsoleKey.V:
                    if (probe.IsSuccess)
                    {
                        state.StatusMessage = null;
                        EnterExpectedHashEditMode(state);
                    }

                    return null;

                case ConsoleKey.F2:
                    if (probe.IsSuccess && !readOnlyFileName)
                    {
                        state.StatusMessage = null;
                        EnterFileNameEditMode(state);
                    }

                    return null;

                case ConsoleKey.F3:
                    state.StatusMessage = null;
                    CycleOrEditProxyMode(state, editIfAlreadyCustom: false);
                    return null;

                case ConsoleKey.F4:
                    if (!readOnlySaveDirectory)
                    {
                        state.StatusMessage = null;
                        EnterSaveDirectoryEditMode(state);
                    }

                    return null;

                case ConsoleKey.F5:
                    if (!readOnlySaveDirectory)
                    {
                        state.StatusMessage = null;
                        PickSaveDirectoryWithDialog(strings, state, events);
                    }

                    return null;

                case ConsoleKey.F6:
                    EnterDetailsView(state);
                    return null;

                case ConsoleKey.F7:
                    if (state.AllowManualStrategy)
                    {
                        state.StatusMessage = null;
                        CycleStrategy(state);
                    }
                    return null;

                case ConsoleKey.D:
                    OpenFolderInShell(state.CurrentSaveDirectory, strings, state);
                    return null;

                case ConsoleKey.E:
                    state.Expanded = !state.Expanded;
                    state.ScrollOffset = 0;
                    return null;

                case ConsoleKey.T:
                    ToggleMaskSensitiveData(state);
                    return null;

                case ConsoleKey.UpArrow:
                    state.ScrollOffset = Math.Max(0, state.ScrollOffset - 1);
                    return null;

                case ConsoleKey.DownArrow:
                    state.ScrollOffset = Math.Min(GetMaxScroll(state), state.ScrollOffset + 1);
                    return null;

                case ConsoleKey.PageUp:
                    state.ScrollOffset = Math.Max(0, state.ScrollOffset - Math.Max(1, state.ContentViewportRows - 1));
                    return null;

                case ConsoleKey.PageDown:
                    state.ScrollOffset = Math.Min(GetMaxScroll(state), state.ScrollOffset + Math.Max(1, state.ContentViewportRows - 1));
                    return null;

                default:
                    return null;
            }
        }

        private static ConfirmResult? ExecuteAction(
            string actionId,
            HttpHeadRequestItem probe,
            ConsoleStrings strings,
            bool readOnlyFileName,
            bool readOnlySaveDirectory,
            RenderState state,
            BlockingCollection<ScreenEvent> events)
        {
            switch (actionId)
            {
                case "start":
                    return probe.IsSuccess ? BuildResult(ConfirmAction.Start, state) : null;

                case "cancel":
                    return BuildResult(ConfirmAction.Cancel, state);

                case "retry":
                    return BuildResult(ConfirmAction.Retry, state);

                case "rename":
                    if (probe.IsSuccess && !readOnlyFileName)
                    {
                        state.StatusMessage = null;
                        EnterFileNameEditMode(state);
                    }

                    return null;

                case "proxy":
                    state.StatusMessage = null;
                    CycleOrEditProxyMode(state, editIfAlreadyCustom: false);
                    return null;

                case "strategy":
                    if (state.AllowManualStrategy)
                    {
                        state.StatusMessage = null;
                        CycleStrategy(state);
                    }
                    return null;

                case "edit_save_dir":
                    if (!readOnlySaveDirectory)
                    {
                        state.StatusMessage = null;
                        EnterSaveDirectoryEditMode(state);
                    }

                    return null;

                case "pick_save_dir":
                    if (!readOnlySaveDirectory)
                    {
                        state.StatusMessage = null;
                        PickSaveDirectoryWithDialog(strings, state, events);
                    }

                    return null;

                case "open_folder":
                    OpenFolderInShell(state.CurrentSaveDirectory, strings, state);
                    return null;

                case "expand":
                    state.Expanded = !state.Expanded;
                    state.ScrollOffset = 0;
                    return null;

                case "details":
                    EnterDetailsView(state);
                    return null;

                case "toggle_mask_data":
                    ToggleMaskSensitiveData(state);
                    return null;

                case "details_copy":
                    CopyDetailsToClipboard(probe, strings, state);
                    return null;

                case "details_back":
                    ExitDetailsView(state);
                    return null;

                case "edit_confirm":
                    return CommitEdit(strings, state);

                case "edit_cancel":
                    CancelEdit(state);
                    return null;

                case "edit_header":
                    state.StatusMessage = null;
                    EnterHeaderEditMode(state);
                    return null;

                case "add_mirror":
                    if (probe.IsSuccess)
                    {
                        state.StatusMessage = null;
                        EnterMirrorEditMode(state);
                    }

                    return null;

                case "edit_hash":
                    if (probe.IsSuccess)
                    {
                        state.StatusMessage = null;
                        EnterExpectedHashEditMode(state);
                    }

                    return null;

                case "ignore_tls":
                    if (!probe.IsSuccess && IsTlsError(probe))
                    {
                        state.ConfirmingInsecureTls = true;
                        state.StatusMessage = null;
                    }

                    return null;

                case "confirm_insecure_tls":
                    state.ConfirmingInsecureTls = false;
                    state.AllowInsecureTlsOverride = true;
                    return BuildResult(ConfirmAction.Retry, state);

                case "cancel_insecure_tls":
                    state.ConfirmingInsecureTls = false;
                    return null;

                default:
                    return null;
            }
        }

        private static ConfirmResult BuildResult(ConfirmAction action, RenderState state)
        {
            string? proxyModeOverride = state.ProxyChanged ? state.CurrentProxyMode : null;
            string? proxyUrlOverride = state.ProxyChanged &&
                                       string.Equals(state.CurrentProxyMode, "custom", StringComparison.OrdinalIgnoreCase)
                ? state.CurrentProxyUrl
                : null;
            IReadOnlyList<string>? mirrorsOverride = state.MirrorsChanged
                ? [.. state.CurrentMirrors]
                : null;
            Dictionary<string, string>? headersOverride = state.HeadersChanged
                ? new Dictionary<string, string>(state.CurrentHeaders, StringComparer.OrdinalIgnoreCase)
                : null;
            ExpectedHashInfo? expectedHashOverride = state.ExpectedHashChanged
                ? state.CurrentExpectedHash
                : null;
            string? saveDirectoryOverride = state.SaveDirectoryChanged && !string.IsNullOrWhiteSpace(state.CurrentSaveDirectory)
                ? state.CurrentSaveDirectory
                : null;
            string? strategyOverride = state.AllowManualStrategy && state.StrategyChanged ? state.CurrentStrategy : null;

            return new ConfirmResult(
                Action: action,
                FileName: state.CurrentFileName,
                ProxyModeOverride: proxyModeOverride,
                ProxyUrlOverride: proxyUrlOverride,
                AllowInsecureTlsOverride: state.AllowInsecureTlsOverride,
                MirrorUrlsOverride: mirrorsOverride,
                CustomHeadersOverride: headersOverride,
                ExpectedHashOverride: expectedHashOverride,
                SaveDirectoryOverride: saveDirectoryOverride,
                StrategyOverride: strategyOverride);
        }

        private static void ToggleMaskSensitiveData(RenderState state)
        {
            state.MaskSensitiveData = !state.MaskSensitiveData;
            SensitiveDataDisplayState.IsMaskingEnabled = state.MaskSensitiveData;
        }

        private static void CycleStrategy(RenderState state)
        {
            if (!state.AllowManualStrategy)
            {
                return;
            }

            state.CurrentStrategy = state.CurrentStrategy switch
            {
                "auto" => "ultra-conservative",
                "ultra-conservative" => "conservative",
                "conservative" => "aggressive",
                "aggressive" => "ultra-aggressive",
                "ultra-aggressive" => "custom",
                _ => "auto"
            };
            state.StrategyChanged = true;
        }

    }
}
