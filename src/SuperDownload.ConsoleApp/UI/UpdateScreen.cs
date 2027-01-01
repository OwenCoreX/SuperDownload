using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SuperDownload.ConsoleApp.Configuration;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.ConsoleApp.Updates;
using SuperDownload.Core.Helpers;
using SuperDownload.Core.Models;

namespace SuperDownload.ConsoleApp.UI
{
    public enum UpdateScreenAction
    {
        Back = 0,
        DownloadAsset = 1
    }

    public sealed record UpdateScreenResult(
        UpdateScreenAction Action,
        string? DownloadUrl = null,
        ExpectedHashInfo? ExpectedHash = null,
        string? FileName = null);

    /// <summary>
    /// Full-screen interactive <c>htop</c>-style Update Details screen.
    /// 全屏交互式 <c>htop</c> 风格「检查更新与版本详情」界面。
    /// </summary>
    public static class UpdateScreen
    {
        internal const string ActionDownload = "download";
        internal const string ActionOpenBrowser = "open-browser";
        internal const string ActionOpenUrlPrefix = "open-url:";
        internal const string ActionToggleSkip = "toggle-skip";
        internal const string ActionRefresh = "refresh";
        internal const string ActionBack = "back";

        internal const string LinkIcon = "[↗]";

        internal readonly record struct ContentHitbox(
            int LineIndex,
            int StartCol,
            int EndColExclusive,
            string ActionId);

        public delegate bool OpenUrlDelegate(string? url, out string? error);

        private static readonly Rgb StatusNoticeBg = new(24, 34, 48);

        private abstract record ScreenEvent;
        private sealed record KeyScreenEvent(ConsoleKeyEvent Key) : ScreenEvent;
        private sealed record MouseScreenEvent(ConsoleMouseClick Click) : ScreenEvent;
        private sealed record MouseMoveEvent(ConsoleMouseMove Move) : ScreenEvent;
        private sealed record WheelScreenEvent(ConsoleMouseWheel Wheel) : ScreenEvent;
        private sealed record ResizeScreenEvent(int Width, int Height) : ScreenEvent;
        private sealed record CheckCompletedEvent(UpdateCheckResult Result, bool FromRefresh) : ScreenEvent;

        internal sealed class ScreenState
        {
            public UpdateCheckResult? Result { get; set; }
            public bool IsChecking { get; set; }
            public int ScrollOffset { get; set; }
            public int TotalLines { get; set; }
            public int ViewportRows { get; set; } = 1;
            public int ContentStartRow { get; set; } = 1;
            public int LastWindowTop { get; set; }
            public string? StatusMessage { get; set; }
            public Rgb StatusColor { get; set; } = UIColors.Cyan;
            public int BottomBarStartRow { get; set; }
            public string? HoveredBarActionId { get; set; }
            public IReadOnlyList<HtopHitbox> Hitboxes { get; set; } = Array.Empty<HtopHitbox>();
            public IReadOnlyList<ContentHitbox> ContentHitboxes { get; set; } = Array.Empty<ContentHitbox>();
        }

        public static UpdateScreenResult Show(
            ConsoleAppSettings settings,
            ConsoleStrings strings,
            UpdateCheckResult? initialResult = null,
            GitHubUpdateChecker? checker = null,
            Action<UpdateCheckResult>? onResultUpdated = null,
            OpenUrlDelegate? openUrl = null)
        {
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentNullException.ThrowIfNull(strings);

            GitHubUpdateChecker activeChecker = checker ?? new GitHubUpdateChecker();
            OpenUrlDelegate urlOpener = openUrl ?? ShellLauncher.OpenUrl;

            if (Console.IsInputRedirected || Console.IsOutputRedirected)
            {
                return new UpdateScreenResult(UpdateScreenAction.Back);
            }

            var state = new ScreenState
            {
                Result = initialResult
            };

            using var events = new BlockingCollection<ScreenEvent>();
            using var input = new ConsoleInput();
            using var cts = new CancellationTokenSource();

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
                // Ignore cursor visibility errors.
            }

            input.Start();

            void StartCheck(bool forceRefresh)
            {
                if (state.IsChecking)
                {
                    return;
                }

                state.IsChecking = true;
                state.StatusMessage = strings.UpdateStatusChecking;
                state.StatusColor = UIColors.Cyan;

                _ = Task.Run(async () =>
                {
                    UpdateCheckResult checkResult = await activeChecker.CheckAsync(
                        settings,
                        forceRefresh: forceRefresh,
                        cancellationToken: cts.Token);
                    TryAddEvent(events, new CheckCompletedEvent(checkResult, forceRefresh));
                }, cts.Token);
            }

            if (state.Result == null)
            {
                StartCheck(forceRefresh: false);
            }

            using IDisposable altScreen = AnsiWriter.EnterAlternateScreen();
            try
            {
                AnsiWriter.ClearViewport();
                Render(settings, state, strings);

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

                        AnsiWriter.ClearViewport();
                        Render(settings, state, strings);
                        continue;
                    }

                    if (ev is CheckCompletedEvent completed)
                    {
                        state.IsChecking = false;
                        state.Result = completed.Result;
                        onResultUpdated?.Invoke(completed.Result);

                        if (completed.Result.Status is UpdateCheckStatus.NetworkError or UpdateCheckStatus.RateLimited or UpdateCheckStatus.InvalidResponse)
                        {
                            state.StatusMessage = strings.UpdateStatusCheckFailed(
                                completed.Result.ErrorMessage ?? completed.Result.Status.ToString());
                            state.StatusColor = UIColors.Red;
                        }
                        else if (completed.FromRefresh)
                        {
                            state.StatusMessage = strings.UpdateStatusRefreshed;
                            state.StatusColor = UIColors.Green;
                        }
                        else
                        {
                            state.StatusMessage = null;
                        }

                        Render(settings, state, strings);
                        continue;
                    }

                    if (ev is WheelScreenEvent wheelEv)
                    {
                        state.ScrollOffset = ClampScroll(state.ScrollOffset + wheelEv.Wheel.Delta * 3, state.TotalLines, state.ViewportRows);
                        Render(settings, state, strings);
                        continue;
                    }

                    if (ev is MouseMoveEvent moveEv)
                    {
                        string? hovered = null;
                        if (TryHitTestBar(moveEv.Move.X, moveEv.Move.Y, state.BottomBarStartRow, state.Hitboxes, out string hitId))
                        {
                            hovered = hitId;
                        }

                        if (!string.Equals(hovered, state.HoveredBarActionId, StringComparison.Ordinal))
                        {
                            state.HoveredBarActionId = hovered;
                            Render(settings, state, strings);
                        }

                        continue;
                    }

                    if (ev is MouseScreenEvent mouseEv)
                    {
                        if (!mouseEv.Click.IsLeftButton)
                        {
                            continue;
                        }

                        if (TryHitTestBar(mouseEv.Click.X, mouseEv.Click.Y, state.BottomBarStartRow, state.Hitboxes, out string barAction))
                        {
                            UpdateScreenResult? result = HandleAction(
                                barAction,
                                settings,
                                state,
                                strings,
                                StartCheck,
                                urlOpener);
                            if (result != null)
                            {
                                return result;
                            }

                            Render(settings, state, strings);
                        }
                        else if (TryHitTestContent(
                            mouseEv.Click.X,
                            mouseEv.Click.Y,
                            state.LastWindowTop,
                            state.ContentStartRow,
                            state.ViewportRows,
                            state.ScrollOffset,
                            state.ContentHitboxes,
                            out string contentAction))
                        {
                            UpdateScreenResult? result = HandleAction(
                                contentAction,
                                settings,
                                state,
                                strings,
                                StartCheck,
                                urlOpener);
                            if (result != null)
                            {
                                return result;
                            }

                            Render(settings, state, strings);
                        }

                        continue;
                    }

                    if (ev is KeyScreenEvent keyEv)
                    {
                        string? mappedAction = MapKeyToAction(keyEv.Key, state);
                        if (mappedAction != null)
                        {
                            UpdateScreenResult? result = HandleAction(
                                mappedAction,
                                settings,
                                state,
                                strings,
                                StartCheck,
                                urlOpener);
                            if (result != null)
                            {
                                return result;
                            }
                        }

                        Render(settings, state, strings);
                    }
                }
            }
            finally
            {
                cts.Cancel();
                events.CompleteAdding();
                try
                {
                    Console.CursorVisible = previousCursorVisible;
                }
                catch
                {
                    // Ignore cursor restore errors.
                }
            }
        }

        internal static string? MapKeyToAction(ConsoleKeyEvent key, ScreenState state)
        {
            switch (key.ConsoleKey)
            {
                case ConsoleKey.Escape:
                case ConsoleKey.Q:
                case ConsoleKey.Backspace:
                    return ActionBack;

                case ConsoleKey.D:
                case ConsoleKey.Enter:
                    if (state.Result?.MatchedAsset?.IsAvailable == true)
                    {
                        return ActionDownload;
                    }
                    return null;

                case ConsoleKey.B:
                    return ActionOpenBrowser;

                case ConsoleKey.S:
                    if (state.Result is { IsUpdateAvailable: true })
                    {
                        return ActionToggleSkip;
                    }
                    return null;

                case ConsoleKey.R:
                case ConsoleKey.F5:
                    return ActionRefresh;

                case ConsoleKey.UpArrow:
                case ConsoleKey.K:
                    state.ScrollOffset = ClampScroll(state.ScrollOffset - 1, state.TotalLines, state.ViewportRows);
                    return null;

                case ConsoleKey.DownArrow:
                case ConsoleKey.J:
                    state.ScrollOffset = ClampScroll(state.ScrollOffset + 1, state.TotalLines, state.ViewportRows);
                    return null;

                case ConsoleKey.PageUp:
                    state.ScrollOffset = ClampScroll(state.ScrollOffset - Math.Max(1, state.ViewportRows - 2), state.TotalLines, state.ViewportRows);
                    return null;

                case ConsoleKey.PageDown:
                    state.ScrollOffset = ClampScroll(state.ScrollOffset + Math.Max(1, state.ViewportRows - 2), state.TotalLines, state.ViewportRows);
                    return null;

                case ConsoleKey.Home:
                    state.ScrollOffset = 0;
                    return null;

                case ConsoleKey.End:
                    state.ScrollOffset = ClampScroll(state.TotalLines, state.TotalLines, state.ViewportRows);
                    return null;

                default:
                    return null;
            }
        }

        internal static UpdateScreenResult? HandleAction(
            string actionId,
            ConsoleAppSettings settings,
            ScreenState state,
            ConsoleStrings strings,
            Action<bool>? triggerRefresh = null,
            OpenUrlDelegate? openUrl = null,
            string? stateFilePath = null)
        {
            OpenUrlDelegate urlOpener = openUrl ?? ShellLauncher.OpenUrl;

            switch (actionId)
            {
                case ActionBack:
                    return new UpdateScreenResult(UpdateScreenAction.Back);

                case ActionDownload:
                    if (state.Result?.MatchedAsset is { IsAvailable: true, DownloadUrl: { } dlUrl } asset)
                    {
                        ExpectedHashInfo? expectedHash = !string.IsNullOrWhiteSpace(asset.Sha256)
                            ? new ExpectedHashInfo("SHA256", asset.Sha256, "GitHub Release")
                            : null;
                        return new UpdateScreenResult(
                            UpdateScreenAction.DownloadAsset,
                            dlUrl,
                            expectedHash,
                            asset.AssetName);
                    }
                    return null;

                case ActionOpenBrowser:
                    {
                        string targetUrl = !string.IsNullOrWhiteSpace(state.Result?.Release?.HtmlUrl)
                            ? state.Result.Release.HtmlUrl
                            : GitHubUpdateChecker.ReleasesPageUrl;
                        OpenBrowserUrl(targetUrl, state, strings, urlOpener);
                        return null;
                    }

                case ActionToggleSkip:
                    if (state.Result is { LatestVersion: { } latestVer } currentResult)
                    {
                        string channel = ConsoleAppSettings.NormalizeUpdateChannel(settings.UpdateChannel);
                        string? nextSkip = currentResult.IsSkipped ? null : latestVer.ToDisplayString();
                        UpdateStateStore.SetSkippedVersion(nextSkip, channel, stateFilePath);
                        state.Result = currentResult with { IsSkipped = !currentResult.IsSkipped };
                        state.StatusMessage = state.Result.IsSkipped
                            ? strings.UpdateStatusSkipped(latestVer.ToDisplayString())
                            : strings.UpdateStatusUnskipped(latestVer.ToDisplayString());
                        state.StatusColor = UIColors.Cyan;
                    }
                    return null;

                case ActionRefresh:
                    triggerRefresh?.Invoke(true);
                    return null;

                default:
                    if (actionId.StartsWith(ActionOpenUrlPrefix, StringComparison.Ordinal))
                    {
                        string targetUrl = actionId[ActionOpenUrlPrefix.Length..];
                        if (Uri.TryCreate(targetUrl, UriKind.Absolute, out Uri? uri) &&
                            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                        {
                            OpenBrowserUrl(uri.AbsoluteUri, state, strings, urlOpener);
                        }
                    }
                    return null;
            }
        }

        private static void OpenBrowserUrl(
            string targetUrl,
            ScreenState state,
            ConsoleStrings strings,
            OpenUrlDelegate urlOpener)
        {
            if (urlOpener(targetUrl, out string? error))
            {
                state.StatusMessage = strings.UpdateStatusOpenedBrowser(targetUrl);
                state.StatusColor = UIColors.Green;
            }
            else
            {
                state.StatusMessage = strings.UpdateStatusBrowserFailed(error ?? "Unknown error");
                state.StatusColor = UIColors.Yellow;
            }
        }

        private static void Render(ConsoleAppSettings settings, ScreenState state, ConsoleStrings strings)
        {
            int width = Math.Max(40, Console.WindowWidth);
            int height = Math.Max(12, Console.WindowHeight);
            int windowTop = SafeWindowTop();
            state.LastWindowTop = windowTop;

            HtopItem[] barItems = BuildBarItems(state, strings);
            IReadOnlyList<IReadOnlyList<ColoredSegment>> barRows = HtopBar.Layout(
                barItems,
                width,
                out IReadOnlyList<HtopHitbox> hitboxes,
                state.HoveredBarActionId);
            state.Hitboxes = hitboxes;

            int barRowCount = Math.Max(1, barRows.Count);
            int statusRowCount = string.IsNullOrWhiteSpace(state.StatusMessage) ? 0 : 1;
            const int headerRows = 1;
            const int contentStartRow = headerRows;
            int viewportRows = Math.Max(1, height - headerRows - barRowCount - statusRowCount);

            state.ContentStartRow = contentStartRow;
            state.ViewportRows = viewportRows;

            List<IReadOnlyList<ColoredSegment>> lines = BuildContentLines(
                settings,
                state.Result,
                state.IsChecking,
                strings,
                width,
                out IReadOnlyList<ContentHitbox> contentHitboxes);
            state.TotalLines = lines.Count;
            state.ContentHitboxes = contentHitboxes;
            state.ScrollOffset = ClampScroll(state.ScrollOffset, state.TotalLines, state.ViewportRows);

            string scrollInfo = lines.Count > viewportRows
                ? $" [{state.ScrollOffset + 1}-{Math.Min(lines.Count, state.ScrollOffset + viewportRows)}/{lines.Count}]"
                : string.Empty;
            AnsiWriter.WriteAt(0, windowTop, HtopBar.Title($"{strings.UpdateScreenTitle}{scrollInfo}", width), width, padRight: true);

            for (int row = 0; row < viewportRows; row++)
            {
                int targetRow = windowTop + contentStartRow + row;
                int lineIndex = state.ScrollOffset + row;
                if (lineIndex < lines.Count)
                {
                    AnsiWriter.WriteAt(0, targetRow, lines[lineIndex], width, padRight: true);
                }
                else
                {
                    AnsiWriter.ClearRow(targetRow, width);
                }
            }

            if (statusRowCount > 0)
            {
                int statusRow = windowTop + height - barRowCount - 1;
                string statusText = TextWidth.Fit($" {state.StatusMessage}", width, padRight: true);
                AnsiWriter.WriteAt(
                    0,
                    statusRow,
                    [new ColoredSegment(statusText, state.StatusColor, StatusNoticeBg, Bold: false, FallbackFg: AnsiWriter.ApproximateConsoleColor(state.StatusColor), FallbackBg: ConsoleColor.DarkBlue)],
                    width,
                    padRight: true);
            }

            int barStartRow = windowTop + height - barRowCount;
            state.BottomBarStartRow = barStartRow;
            for (int i = 0; i < barRows.Count; i++)
            {
                AnsiWriter.WriteAt(0, barStartRow + i, barRows[i], width, padRight: true);
            }
        }

        internal static HtopItem[] BuildBarItems(ScreenState state, ConsoleStrings strings)
        {
            var items = new List<HtopItem>(5);
            if (state.Result?.MatchedAsset?.IsAvailable == true)
            {
                items.Add(new("D", strings.UpdateKeyDownload, ActionDownload));
            }

            items.Add(new("B", strings.UpdateKeyBrowser, ActionOpenBrowser));

            if (state.Result is { IsUpdateAvailable: true })
            {
                items.Add(new("S", state.Result.IsSkipped ? strings.UpdateKeyUnskip : strings.UpdateKeySkip, ActionToggleSkip));
            }

            items.Add(new("R", strings.UpdateKeyRefresh, ActionRefresh));
            items.Add(new("Esc", strings.UpdateKeyBack, ActionBack));
            return items.ToArray();
        }

        internal static List<IReadOnlyList<ColoredSegment>> BuildContentLines(
            ConsoleAppSettings settings,
            UpdateCheckResult? result,
            bool isChecking,
            ConsoleStrings strings,
            int width,
            out IReadOnlyList<ContentHitbox> hitboxes)
        {
            var lines = new List<IReadOnlyList<ColoredSegment>>(64);
            var localHitboxes = new List<ContentHitbox>(4);
            int labelWidth = Math.Min(18, Math.Max(10, width / 5));

            void AddBlank() => lines.Add(Array.Empty<ColoredSegment>());

            void AddSection(string title)
            {
                lines.Add(
                [
                    new ColoredSegment($"  ── {title} ", UIColors.Cyan, null, Bold: true, FallbackFg: ConsoleColor.Cyan),
                    new ColoredSegment(new string('─', Math.Max(0, width - TextWidth.Measure($"  ── {title} ") - 2)), UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray)
                ]);
            }

            void AddRow(string label, string value, Rgb valueColor, ConsoleColor fallbackFg)
            {
                string prefix = $"  {TextWidth.Fit(label, labelWidth, padRight: true)} : ";
                int maxValWidth = Math.Max(10, width - TextWidth.Measure(prefix) - 1);
                List<string> wrapped = WrapText(value, maxValWidth);
                lines.Add(
                [
                    new ColoredSegment(prefix, UIColors.Gray, null, Bold: false, FallbackFg: ConsoleColor.Gray),
                    new ColoredSegment(wrapped[0], valueColor, null, Bold: false, FallbackFg: fallbackFg)
                ]);

                string indent = new string(' ', TextWidth.Measure(prefix));
                for (int i = 1; i < wrapped.Count; i++)
                {
                    lines.Add(
                    [
                        new ColoredSegment(indent, UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray),
                        new ColoredSegment(wrapped[i], valueColor, null, Bold: false, FallbackFg: fallbackFg)
                    ]);
                }
            }

            string currentDisplay = result?.CurrentDisplayVersion ?? AppVersionResolver.ResolveDisplayVersion();
            string channel = ConsoleAppSettings.NormalizeUpdateChannel(result?.Channel ?? settings.UpdateChannel);
            string channelLabel = string.Equals(channel, UpdateChannels.PreRelease, StringComparison.OrdinalIgnoreCase)
                ? strings.UpdateChannelPreRelease
                : strings.UpdateChannelStable;

            // 1. Version Overview
            AddBlank();
            AddSection(strings.UpdateSectionOverview);
            AddRow(strings.UpdateLabelCurrentVersion, currentDisplay, UIColors.White, ConsoleColor.White);

            if (result?.LatestVersion is { } latestVer)
            {
                string latestText = latestVer.ToDisplayString();
                if (result.Release?.IsPreRelease == true)
                {
                    latestText += $" ({strings.UpdateChannelPreRelease})";
                }
                if (result.IsSkipped)
                {
                    latestText += $" {strings.UpdateStatusSkippedTag}";
                }

                Rgb latestColor = result.IsUpdateAvailable ? UIColors.Yellow : UIColors.Green;
                ConsoleColor latestFb = result.IsUpdateAvailable ? ConsoleColor.Yellow : ConsoleColor.Green;
                AddRow(strings.UpdateLabelLatestVersion, latestText, latestColor, latestFb);
            }

            AddRow(strings.UpdateLabelChannel, channelLabel, UIColors.Cyan, ConsoleColor.Cyan);

            if (result?.Release?.PublishedAtUtc is { } pubAt)
            {
                AddRow(strings.UpdateLabelPublishedAt, pubAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"), UIColors.Gray, ConsoleColor.Gray);
            }

            (string statusText, Rgb statusColor, ConsoleColor statusFb) = FormatStatus(result, isChecking, strings);
            AddRow(strings.UpdateLabelStatus, statusText, statusColor, statusFb);

            // 2. Platform Package & Verification
            AddBlank();
            AddSection(strings.UpdateSectionPackage);

            if (result?.MatchedAsset is { } asset)
            {
                if (asset.IsAvailable)
                {
                    AddRow(strings.UpdateLabelAsset, asset.AssetName ?? asset.ExpectedFileName, UIColors.Green, ConsoleColor.Green);
                    if (asset.SizeBytes is > 0)
                    {
                        AddRow(strings.UpdateLabelAssetSize, FileHelper.ToReadableFileSize(asset.SizeBytes.Value), UIColors.White, ConsoleColor.White);
                    }

                    string shaText = !string.IsNullOrWhiteSpace(asset.Sha256)
                        ? asset.Sha256
                        : strings.UpdateSha256Unavailable;
                    Rgb shaColor = !string.IsNullOrWhiteSpace(asset.Sha256) ? UIColors.Cyan : UIColors.DarkGray;
                    AddRow(strings.UpdateLabelSha256, shaText, shaColor, ConsoleColor.Cyan);
                }
                else
                {
                    AddRow(
                        strings.UpdateLabelAsset,
                        strings.UpdateAssetUnavailableForPlatform(asset.RuntimeIdentifier),
                        UIColors.Yellow,
                        ConsoleColor.Yellow);
                }
            }

            string releaseUrl = !string.IsNullOrWhiteSpace(result?.Release?.HtmlUrl)
                ? result.Release.HtmlUrl
                : GitHubUpdateChecker.ReleasesPageUrl;
            string urlPrefix = $"  {TextWidth.Fit(strings.UpdateLabelReleaseUrl, labelWidth, padRight: true)} : ";
            int urlLineIndex = lines.Count;
            int iconStartCol = TextWidth.Measure(urlPrefix) + TextWidth.Measure(releaseUrl) + 1;
            if (iconStartCol + LinkIcon.Length < width)
            {
                lines.Add(
                [
                    new ColoredSegment(urlPrefix, UIColors.Gray, null, Bold: false, FallbackFg: ConsoleColor.Gray),
                    new ColoredSegment(releaseUrl, UIColors.Cyan, null, Bold: false, FallbackFg: ConsoleColor.Cyan),
                    new ColoredSegment(" ", UIColors.Gray, null, Bold: false, FallbackFg: ConsoleColor.Gray),
                    new ColoredSegment(LinkIcon, UIColors.Cyan, null, Bold: true, FallbackFg: ConsoleColor.Cyan)
                ]);
                localHitboxes.Add(new ContentHitbox(urlLineIndex, iconStartCol, iconStartCol + LinkIcon.Length, ActionOpenBrowser));
            }
            else
            {
                AddRow(strings.UpdateLabelReleaseUrl, releaseUrl, UIColors.Cyan, ConsoleColor.Cyan);
            }

            // 3. Release Notes
            AddBlank();
            AddSection(strings.UpdateSectionNotes);
            string body = result?.Release?.Body ?? string.Empty;
            MarkdownRenderResult renderedNotes = TerminalMarkdownRenderer.Render(
                body,
                new MarkdownRenderOptions(Width: Math.Max(24, width), LeftIndent: 2));

            if (renderedNotes.Lines.Count == 0)
            {
                lines.Add([new ColoredSegment($"  {strings.UpdateNotesEmpty}", UIColors.DarkGray, null, Bold: false, FallbackFg: ConsoleColor.DarkGray)]);
            }
            else
            {
                int notesStartLine = lines.Count;
                lines.AddRange(renderedNotes.Lines);
                foreach (MarkdownLinkHitbox linkBox in renderedNotes.LinkHitboxes)
                {
                    localHitboxes.Add(new ContentHitbox(
                        notesStartLine + linkBox.LineIndex,
                        linkBox.StartCol,
                        linkBox.EndColExclusive,
                        ActionOpenUrlPrefix + linkBox.Url));
                }
            }

            hitboxes = localHitboxes;
            return lines;
        }

        private static (string Text, Rgb Color, ConsoleColor Fallback) FormatStatus(
            UpdateCheckResult? result,
            bool isChecking,
            ConsoleStrings strings)
        {
            if (isChecking)
            {
                return (strings.UpdateStatusChecking, UIColors.Cyan, ConsoleColor.Cyan);
            }

            if (result == null)
            {
                return (strings.UpdateStatusNotChecked, UIColors.DarkGray, ConsoleColor.DarkGray);
            }

            string cachedSuffix = result.FromCache ? $" {strings.UpdateStatusCachedTag}" : string.Empty;
            return result.Status switch
            {
                UpdateCheckStatus.UpdateAvailable => ($"{strings.UpdateStatusAvailable}{cachedSuffix}", UIColors.Yellow, ConsoleColor.Yellow),
                UpdateCheckStatus.UpToDate => ($"{strings.UpdateStatusUpToDate}{cachedSuffix}", UIColors.Green, ConsoleColor.Green),
                UpdateCheckStatus.RateLimited => ($"{strings.UpdateStatusRateLimited} {result.ErrorMessage}", UIColors.Red, ConsoleColor.Red),
                UpdateCheckStatus.NetworkError => ($"{strings.UpdateStatusNetworkError} {result.ErrorMessage}", UIColors.Red, ConsoleColor.Red),
                UpdateCheckStatus.InvalidResponse => ($"{strings.UpdateStatusInvalidResponse} {result.ErrorMessage}", UIColors.Red, ConsoleColor.Red),
                _ => (strings.UpdateStatusNotChecked, UIColors.DarkGray, ConsoleColor.DarkGray)
            };
        }

        private static List<string> WrapText(string text, int maxWidth)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(text) || maxWidth <= 1)
            {
                result.Add(text ?? string.Empty);
                return result;
            }

            int index = 0;
            while (index < text.Length)
            {
                int remaining = text.Length - index;
                if (TextWidth.Measure(text[index..]) <= maxWidth)
                {
                    result.Add(text[index..]);
                    break;
                }

                int take = 0;
                int w = 0;
                while (index + take < text.Length)
                {
                    int charWidth = TextWidth.IsWide(text[index + take]) ? 2 : 1;
                    if (w + charWidth > maxWidth && take > 0)
                    {
                        break;
                    }

                    w += charWidth;
                    take++;
                }

                if (take <= 0)
                {
                    take = 1;
                }

                result.Add(text.Substring(index, take));
                index += take;
            }

            if (result.Count == 0)
            {
                result.Add(string.Empty);
            }

            return result;
        }

        internal static bool TryHitTestContent(
            int x,
            int y,
            int windowTop,
            int contentStartRow,
            int viewportRows,
            int scrollOffset,
            IReadOnlyList<ContentHitbox> hitboxes,
            out string actionId)
        {
            actionId = string.Empty;
            int relRow = y - (windowTop + contentStartRow);
            if (relRow < 0 || relRow >= viewportRows)
            {
                return false;
            }

            int lineIndex = scrollOffset + relRow;
            foreach (ContentHitbox box in hitboxes)
            {
                if (box.LineIndex == lineIndex && x >= box.StartCol && x < box.EndColExclusive)
                {
                    actionId = box.ActionId;
                    return true;
                }
            }

            return false;
        }

        private static bool TryHitTestBar(
            int x,
            int y,
            int barStartRow,
            IReadOnlyList<HtopHitbox> hitboxes,
            out string actionId)
        {
            actionId = string.Empty;
            int windowTop = SafeWindowTop();
            foreach (HtopHitbox box in hitboxes)
            {
                int row = barStartRow + box.RowOffset;
                int viewportRow = row - windowTop;
                if ((y == row || y == viewportRow) && x >= box.StartCol && x < box.EndColExclusive)
                {
                    actionId = box.ActionId;
                    return true;
                }
            }

            return false;
        }

        private static int ClampScroll(int offset, int totalLines, int viewportRows)
        {
            int maxOffset = Math.Max(0, totalLines - Math.Max(1, viewportRows));
            return Math.Clamp(offset, 0, maxOffset);
        }

        private static int SafeWindowTop()
        {
            if (AnsiWriter.IsInAlternateScreen)
            {
                return 0;
            }

            try
            {
                return Console.WindowTop;
            }
            catch
            {
                return 0;
            }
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
