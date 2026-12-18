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
        ExpectedHashInfo? ExpectedHashOverride = null);

    /// <summary>
    /// Interactive htop-style pre-download confirmation screen with inline filename editing,
    /// expandable URL/redirect chain inspection, and structured error advice on probe failure.
    /// 交互式 htop 风格下载确认界面，支持内联重命名、可展开 URL/重定向链以及探测失败错误诊断。
    /// </summary>
    public static class ConfirmScreen
    {
        private static readonly HashSet<char> InvalidFileNameChars = new(Path.GetInvalidFileNameChars());
        private static readonly Rgb TlsWarningBannerBg = new(127, 29, 29);

        private abstract record ScreenEvent;
        private sealed record KeyScreenEvent(ConsoleKeyEvent Key) : ScreenEvent;
        private sealed record MouseScreenEvent(ConsoleMouseClick Click) : ScreenEvent;
        private sealed record WheelScreenEvent(ConsoleMouseWheel Wheel) : ScreenEvent;
        private sealed record ResizeScreenEvent(int Width, int Height) : ScreenEvent;

        private sealed class RenderState
        {
            public string CurrentFileName { get; set; } = string.Empty;
            public string OriginalExtension { get; init; } = string.Empty;
            public string CurrentProxyMode { get; set; } = "system";
            public string CurrentProxyUrl { get; set; } = string.Empty;
            public string PreviousProxyModeBeforeEdit { get; set; } = "system";
            public bool ProxyChanged { get; set; }
            public bool Expanded { get; set; }
            public bool IsEditingFileName { get; set; }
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
                IsEditingFileName || IsEditingProxyUrl || IsEditingHeader || IsEditingMirror || IsEditingExpectedHash;
            public string EditBuffer { get; set; } = string.Empty;
            public int EditCursor { get; set; }
            public int ScrollOffset { get; set; }
            public int FileNameContentLineIndex { get; set; } = -1;
            public int ProxyContentLineIndex { get; set; } = -1;
            public int ContentStartRow { get; set; } = 1;
            public int ContentViewportRows { get; set; }
            public int TotalContentLines { get; set; }
            public int BottomBarStartRow { get; set; }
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
            ExpectedHashInfo? initialExpectedHash = null)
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
                CurrentProxyMode = initialProxyMode,
                CurrentProxyUrl = initialProxyUrl,
                PreviousProxyModeBeforeEdit = initialProxyMode,
                CurrentMirrors = initialMirrors != null ? [.. initialMirrors] : [],
                CompatibleMirrorCount = Math.Max(0, compatibleMirrorCount),
                CurrentHeaders = initialHeaders,
                CurrentExpectedHash = initialExpectedHash ?? probe.DetectedExpectedHash
            };

            using var events = new BlockingCollection<ScreenEvent>();
            using var input = new ConsoleInput();

            input.KeyPressed += k => TryAddEvent(events, new KeyScreenEvent(k));
            input.MouseClicked += m => TryAddEvent(events, new MouseScreenEvent(m));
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

            try
            {
                ClearConsoleSafe();
                Render(probe, saveDirectory, settings, strings, readOnlyFileName, resumeProgressPercent, estimatedChunkCount, state);

                while (true)
                {
                    ScreenEvent ev = events.Take();

                    if (ev is ResizeScreenEvent)
                    {
                        ClearConsoleSafe();
                        Render(probe, saveDirectory, settings, strings, readOnlyFileName, resumeProgressPercent, estimatedChunkCount, state);
                        continue;
                    }

                    if (ev is WheelScreenEvent wheelEv)
                    {
                        int delta = wheelEv.Wheel.Delta > 0 ? -3 : 3;
                        state.ScrollOffset = Math.Clamp(state.ScrollOffset + delta, 0, GetMaxScroll(state));
                        Render(probe, saveDirectory, settings, strings, readOnlyFileName, resumeProgressPercent, estimatedChunkCount, state);
                        continue;
                    }

                    if (ev is MouseScreenEvent mouseEv)
                    {
                        ConfirmResult? mouseResult = HandleMouseClick(
                            mouseEv.Click,
                            probe,
                            saveDirectory,
                            strings,
                            readOnlyFileName,
                            state);

                        if (mouseResult != null)
                        {
                            return mouseResult;
                        }

                        Render(probe, saveDirectory, settings, strings, readOnlyFileName, resumeProgressPercent, estimatedChunkCount, state);
                        continue;
                    }

                    if (ev is KeyScreenEvent keyEv)
                    {
                        ConfirmResult? keyResult = HandleKeyPress(
                            keyEv.Key,
                            probe,
                            saveDirectory,
                            strings,
                            readOnlyFileName,
                            state);

                        if (keyResult != null)
                        {
                            return keyResult;
                        }

                        Render(probe, saveDirectory, settings, strings, readOnlyFileName, resumeProgressPercent, estimatedChunkCount, state);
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
            string saveDirectory,
            ConsoleStrings strings,
            bool readOnlyFileName,
            RenderState state)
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
                        return ExecuteAction(hb.ActionId, probe, saveDirectory, strings, readOnlyFileName, state);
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
                }
            }

            return null;
        }

        private static ConfirmResult? HandleKeyPress(
            ConsoleKeyEvent key,
            HttpHeadRequestItem probe,
            string saveDirectory,
            ConsoleStrings strings,
            bool readOnlyFileName,
            RenderState state)
        {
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
                return HandleEditKey(key, strings, state);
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

                case ConsoleKey.D:
                    OpenFolderInShell(saveDirectory, strings, state);
                    return null;

                case ConsoleKey.E:
                    state.Expanded = !state.Expanded;
                    state.ScrollOffset = 0;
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
            string saveDirectory,
            ConsoleStrings strings,
            bool readOnlyFileName,
            RenderState state)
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

                case "open_folder":
                    OpenFolderInShell(saveDirectory, strings, state);
                    return null;

                case "expand":
                    state.Expanded = !state.Expanded;
                    state.ScrollOffset = 0;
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

            return new ConfirmResult(
                Action: action,
                FileName: state.CurrentFileName,
                ProxyModeOverride: proxyModeOverride,
                ProxyUrlOverride: proxyUrlOverride,
                AllowInsecureTlsOverride: state.AllowInsecureTlsOverride,
                MirrorUrlsOverride: mirrorsOverride,
                CustomHeadersOverride: headersOverride,
                ExpectedHashOverride: expectedHashOverride);
        }

        private static void ClearAllInlineEdits(RenderState state)
        {
            state.IsEditingFileName = false;
            state.IsEditingProxyUrl = false;
            state.IsEditingHeader = false;
            state.IsEditingMirror = false;
            state.IsEditingExpectedHash = false;
        }

        private static void EnterFileNameEditMode(RenderState state)
        {
            ClearAllInlineEdits(state);
            state.IsEditingFileName = true;
            state.EditBuffer = state.CurrentFileName;

            // Place cursor right before the file extension (e.g. before ".iso").
            // 将光标定位到扩展名之前（例如 ".iso" 之前）。
            string ext = Path.GetExtension(state.EditBuffer);
            if (!string.IsNullOrEmpty(ext) && state.EditBuffer.Length > ext.Length)
            {
                state.EditCursor = state.EditBuffer.Length - ext.Length;
            }
            else
            {
                state.EditCursor = state.EditBuffer.Length;
            }
        }

        private static void EnterHeaderEditMode(RenderState state)
        {
            ClearAllInlineEdits(state);
            state.IsEditingHeader = true;
            state.EditBuffer = string.Empty;
            state.EditCursor = 0;
        }

        private static void EnterMirrorEditMode(RenderState state)
        {
            ClearAllInlineEdits(state);
            state.IsEditingMirror = true;
            state.EditBuffer = string.Empty;
            state.EditCursor = 0;
        }

        private static void EnterExpectedHashEditMode(RenderState state)
        {
            ClearAllInlineEdits(state);
            state.IsEditingExpectedHash = true;

            string? clip = ClipboardHelper.TryGetText();
            ExpectedHashInfo? clipHash = ExpectedHashExtractor.TryParseUserInput(clip);
            if (clipHash != null)
            {
                state.EditBuffer = $"{clipHash.Algorithm}:{clipHash.HexValue}";
            }
            else if (state.CurrentExpectedHash != null)
            {
                state.EditBuffer = $"{state.CurrentExpectedHash.Algorithm}:{state.CurrentExpectedHash.HexValue}";
            }
            else
            {
                state.EditBuffer = string.Empty;
            }

            state.EditCursor = state.EditBuffer.Length;
        }

        private static void CycleOrEditProxyMode(RenderState state, bool editIfAlreadyCustom)
        {
            if (string.Equals(state.CurrentProxyMode, "custom", StringComparison.OrdinalIgnoreCase))
            {
                if (editIfAlreadyCustom)
                {
                    EnterProxyUrlEditMode(state, previousMode: "custom");
                    return;
                }

                state.CurrentProxyMode = "system";
                state.ProxyChanged = true;
                return;
            }

            if (string.Equals(state.CurrentProxyMode, "system", StringComparison.OrdinalIgnoreCase))
            {
                state.CurrentProxyMode = "direct";
                state.ProxyChanged = true;
                return;
            }

            // direct -> custom (enter inline proxy URL editor immediately)
            EnterProxyUrlEditMode(state, previousMode: state.CurrentProxyMode);
        }

        private static void EnterProxyUrlEditMode(RenderState state, string previousMode)
        {
            state.PreviousProxyModeBeforeEdit = previousMode;
            state.CurrentProxyMode = "custom";
            ClearAllInlineEdits(state);
            state.IsEditingProxyUrl = true;
            state.EditBuffer = state.CurrentProxyUrl;
            state.EditCursor = state.EditBuffer.Length;
        }

        private static ConfirmResult? CommitEdit(ConsoleStrings strings, RenderState state)
        {
            if (state.IsEditingFileName)
            {
                string sanitized = SanitizeFileName(state.EditBuffer).Trim();
                if (!string.IsNullOrWhiteSpace(sanitized))
                {
                    state.CurrentFileName = sanitized;
                }

                state.IsEditingFileName = false;
                return null;
            }

            if (state.IsEditingProxyUrl)
            {
                state.CurrentProxyUrl = state.EditBuffer.Trim();
                state.CurrentProxyMode = "custom";
                state.ProxyChanged = true;
                state.IsEditingProxyUrl = false;
                return null;
            }

            if (state.IsEditingHeader)
            {
                string raw = state.EditBuffer.Trim();
                state.IsEditingHeader = false;
                if (string.IsNullOrEmpty(raw))
                {
                    return null;
                }

                int colon = raw.IndexOf(':');
                if (colon <= 0)
                {
                    state.StatusMessage = strings.IsZhCn
                        ? "请求头格式无效，请使用 \"Key: Value\" 格式（如 Referer: https://...）。"
                        : "Invalid header format. Use \"Key: Value\" (e.g. Referer: https://...).";
                    state.StatusIsError = true;
                    return null;
                }

                string key = raw[..colon].Trim();
                string val = raw[(colon + 1)..].Trim();
                if (string.IsNullOrEmpty(key))
                {
                    return null;
                }

                if (string.IsNullOrEmpty(val))
                {
                    state.CurrentHeaders.Remove(key);
                }
                else
                {
                    state.CurrentHeaders[key] = val;
                }

                state.HeadersChanged = true;
                state.StatusMessage = strings.IsZhCn
                    ? $"已更新请求头: {key}"
                    : $"Updated header: {key}";
                state.StatusIsError = false;
                return null;
            }

            if (state.IsEditingMirror)
            {
                string raw = state.EditBuffer.Trim();
                state.IsEditingMirror = false;
                if (string.IsNullOrEmpty(raw))
                {
                    return null;
                }

                ParsedInputResult parsed = InputUrlParser.Parse(raw, strings.IsZhCn);
                if (!parsed.IsValid)
                {
                    state.StatusMessage = strings.IsZhCn
                        ? "无效的镜像 URL，请输入有效的 HTTP/HTTPS 链接。"
                        : "Invalid mirror URL. Enter a valid HTTP/HTTPS URL.";
                    state.StatusIsError = true;
                    return null;
                }

                bool added = false;
                var candidates = new List<string> { parsed.PrimaryUrl };
                candidates.AddRange(parsed.MirrorUrls);
                foreach (string url in candidates)
                {
                    if (!state.CurrentMirrors.Contains(url, StringComparer.Ordinal))
                    {
                        state.CurrentMirrors.Add(url);
                        added = true;
                    }
                }

                if (added)
                {
                    state.MirrorsChanged = true;
                    return BuildResult(ConfirmAction.Retry, state);
                }

                state.StatusMessage = strings.IsZhCn
                    ? "该镜像链接已存在于列表中。"
                    : "Mirror URL is already in the list.";
                state.StatusIsError = false;
                return null;
            }

            if (state.IsEditingExpectedHash)
            {
                string raw = state.EditBuffer.Trim();
                state.IsEditingExpectedHash = false;
                if (string.IsNullOrEmpty(raw))
                {
                    state.CurrentExpectedHash = null;
                    state.ExpectedHashChanged = true;
                    return null;
                }

                ExpectedHashInfo? parsed = ExpectedHashExtractor.TryParseUserInput(raw);
                if (parsed == null)
                {
                    state.StatusMessage = strings.SummaryVerifyPasteInvalid;
                    state.StatusIsError = true;
                    return null;
                }

                state.CurrentExpectedHash = parsed;
                state.ExpectedHashChanged = true;
                state.StatusMessage = strings.IsZhCn
                    ? $"已设置预期哈希 ({parsed.Algorithm})"
                    : $"Expected hash set ({parsed.Algorithm})";
                state.StatusIsError = false;
                return null;
            }

            return null;
        }

        private static void CancelEdit(RenderState state)
        {
            if (state.IsEditingFileName)
            {
                state.IsEditingFileName = false;
                state.EditBuffer = state.CurrentFileName;
                return;
            }

            if (state.IsEditingProxyUrl)
            {
                state.IsEditingProxyUrl = false;
                if (string.IsNullOrWhiteSpace(state.CurrentProxyUrl))
                {
                    state.CurrentProxyMode = state.PreviousProxyModeBeforeEdit;
                }

                state.EditBuffer = state.CurrentProxyUrl;
                return;
            }

            ClearAllInlineEdits(state);
            state.EditBuffer = string.Empty;
            state.EditCursor = 0;
        }

        private static ConfirmResult? HandleEditKey(ConsoleKeyEvent key, ConsoleStrings strings, RenderState state)
        {
            if (key.Ctrl && key.ConsoleKey == ConsoleKey.V)
            {
                string? clip = ClipboardHelper.TryGetText();
                if (!string.IsNullOrEmpty(clip))
                {
                    var sanitized = new StringBuilder(clip.Length);
                    foreach (char c in clip)
                    {
                        if (c < 0x20 || char.IsControl(c))
                        {
                            continue;
                        }

                        if (state.IsEditingFileName && InvalidFileNameChars.Contains(c))
                        {
                            continue;
                        }

                        sanitized.Append(c);
                    }

                    if (sanitized.Length > 0)
                    {
                        string text = sanitized.ToString();
                        state.EditBuffer = state.EditBuffer.Insert(state.EditCursor, text);
                        state.EditCursor += text.Length;
                    }
                }

                return null;
            }

            switch (key.ConsoleKey)
            {
                case ConsoleKey.Enter:
                    return CommitEdit(strings, state);

                case ConsoleKey.Escape:
                    CancelEdit(state);
                    return null;

                case ConsoleKey.LeftArrow:
                    state.EditCursor = Math.Max(0, state.EditCursor - 1);
                    return null;

                case ConsoleKey.RightArrow:
                    state.EditCursor = Math.Min(state.EditBuffer.Length, state.EditCursor + 1);
                    return null;

                case ConsoleKey.Home:
                    state.EditCursor = 0;
                    return null;

                case ConsoleKey.End:
                    state.EditCursor = state.EditBuffer.Length;
                    return null;

                case ConsoleKey.Backspace:
                    if (state.EditCursor > 0 && state.EditBuffer.Length > 0)
                    {
                        state.EditBuffer = state.EditBuffer.Remove(state.EditCursor - 1, 1);
                        state.EditCursor--;
                    }

                    return null;

                case ConsoleKey.Delete:
                    if (state.EditCursor < state.EditBuffer.Length)
                    {
                        state.EditBuffer = state.EditBuffer.Remove(state.EditCursor, 1);
                    }

                    return null;

                default:
                    char ch = key.UnicodeChar;
                    bool isValidChar = !key.Ctrl && !key.Alt && ch >= 0x20 && !char.IsControl(ch);
                    if (state.IsEditingFileName)
                    {
                        isValidChar = isValidChar && !InvalidFileNameChars.Contains(ch);
                    }

                    if (isValidChar)
                    {
                        state.EditBuffer = state.EditBuffer.Insert(state.EditCursor, ch.ToString());
                        state.EditCursor++;
                    }

                    return null;
            }
        }

        private static void OpenFolderInShell(string saveDirectory, ConsoleStrings strings, RenderState state)
        {
            if (string.IsNullOrWhiteSpace(saveDirectory))
            {
                return;
            }

            try
            {
                string fullDir = Path.GetFullPath(saveDirectory);
                if (ShellLauncher.OpenFolder(fullDir, createIfMissing: true, out string? error))
                {
                    state.StatusMessage = strings.ConfirmOpenFolderSuccess(fullDir);
                    state.StatusIsError = false;
                }
                else
                {
                    state.StatusMessage = strings.ConfirmOpenFolderFailed(error ?? "Unknown error");
                    state.StatusIsError = true;
                }
            }
            catch (Exception ex)
            {
                state.StatusMessage = strings.ConfirmOpenFolderFailed(ex.Message);
                state.StatusIsError = true;
            }
        }

        private static void Render(
            HttpHeadRequestItem probe,
            string saveDirectory,
            ConsoleAppSettings settings,
            ConsoleStrings strings,
            bool readOnlyFileName,
            double? resumeProgressPercent,
            int estimatedChunkCount,
            RenderState state)
        {
            GetWindowSize(out int width, out int height);

            // 1. Top title bar (dark green on probe success, dark red on probe failure)
            IReadOnlyList<ColoredSegment> titleSegs = probe.IsSuccess
                ? HtopBar.TitleGreen(strings.ConfirmScreenTitle, width)
                : HtopBar.TitleRed(strings.ConfirmScreenTitle, width);
            AnsiWriter.WriteAt(0, 0, titleSegs, width, padRight: true);

            // 2. Bottom htop bar items
            List<HtopItem> barItems = BuildBarItems(probe, saveDirectory, readOnlyFileName, state, strings);
            IReadOnlyList<IReadOnlyList<ColoredSegment>> barRows = HtopBar.Layout(barItems, width, out IReadOnlyList<HtopHitbox> hitboxes);

            bool showTlsBanner = state.ConfirmingInsecureTls ||
                                 (settings.Download?.AllowInsecureTls == true) ||
                                 state.AllowInsecureTlsOverride == true;
            bool hasStatusLine = !string.IsNullOrWhiteSpace(state.StatusMessage) || showTlsBanner;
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
            List<IReadOnlyList<ColoredSegment>> lines = BuildContentLines(
                probe,
                saveDirectory,
                settings,
                strings,
                readOnlyFileName,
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

            // 5. Render optional transient status / TLS warning banner right above bottom bar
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

        private static List<HtopItem> BuildBarItems(
            HttpHeadRequestItem probe,
            string saveDirectory,
            bool readOnlyFileName,
            RenderState state,
            ConsoleStrings strings)
        {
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
            bool hasSaveDir = !string.IsNullOrWhiteSpace(saveDirectory);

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
                failItems.Add(new HtopItem("H", strings.ConfirmLabelHeaders, "edit_header", Enabled: true));
                failItems.Add(new HtopItem("D", strings.ConfirmBarOpenFolder, "open_folder", Enabled: hasSaveDir));
                failItems.Add(new HtopItem("E", expandLabel, "expand", Enabled: true));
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
            items.Add(new HtopItem("H", strings.ConfirmLabelHeaders, "edit_header", Enabled: true));
            items.Add(new HtopItem("M", strings.ConfirmLabelMirrors, "add_mirror", Enabled: true));
            items.Add(new HtopItem("V", strings.ConfirmLabelExpectedHash, "edit_hash", Enabled: true));
            items.Add(new HtopItem("D", strings.ConfirmBarOpenFolder, "open_folder", Enabled: hasSaveDir));
            items.Add(new HtopItem("E", expandLabel, "expand", Enabled: true));
            items.Add(new HtopItem("Esc", strings.ConfirmBarCancel, "cancel", Enabled: true));
            return items;
        }

        private static List<IReadOnlyList<ColoredSegment>> BuildContentLines(
            HttpHeadRequestItem probe,
            string saveDirectory,
            ConsoleAppSettings settings,
            ConsoleStrings strings,
            bool readOnlyFileName,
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

            // URL
            string url = probe.Url ?? string.Empty;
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
                        string hopText = $"#{i + 1} [{hop.StatusCode}] {hop.FromUrl} -> {hop.ToUrl}";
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
                    if (state.Expanded)
                    {
                        AddWrappedField(lines, strings.ConfirmLabelFinalUrl, probe.FinalUrl, labelColWidth, valueWidth, UIColors.Blue, ConsoleColor.Blue);
                    }
                    else
                    {
                        lines.Add(
                        [
                            MakeLabel(strings.ConfirmLabelFinalUrl, labelColWidth),
                            new ColoredSegment(TextWidth.Ellipsize(probe.FinalUrl, valueWidth), Fg: UIColors.Blue, FallbackFg: ConsoleColor.Blue)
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
                !string.IsNullOrWhiteSpace(saveDirectory) &&
                !string.IsNullOrWhiteSpace(activeFileNameForChecks))
            {
                try
                {
                    string candidatePath = Path.Combine(saveDirectory, activeFileNameForChecks);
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
                AddSimpleField(
                    lines,
                    strings.ConfirmLabelRangeSupport,
                    probe.SupportsRange ? strings.ConfirmRangeSupported(estimatedChunkCount) : strings.ConfirmRangeNotSupported,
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

            // Save Directory
            AddSimpleField(lines, strings.ConfirmLabelSaveDir, saveDirectory ?? string.Empty, labelColWidth, valueWidth, UIColors.White, ConsoleColor.White);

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
                        lines.Add(
                        [
                            new ColoredSegment(new string(' ', labelColWidth + 4)),
                            new ColoredSegment(TextWidth.Ellipsize($"#{i + 1} {state.CurrentMirrors[i]}", Math.Max(12, valueWidth - 2)), Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray)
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
