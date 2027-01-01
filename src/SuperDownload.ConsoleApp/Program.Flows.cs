using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SuperDownload.ConsoleApp;
using SuperDownload.ConsoleApp.Configuration;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.ConsoleApp.Logging;
using SuperDownload.ConsoleApp.Persistence;
using SuperDownload.ConsoleApp.UI;
using SuperDownload.Core.Chunking;
using SuperDownload.Core.Engine;
using SuperDownload.Core.Helpers;
using SuperDownload.Core.Models;
using SuperDownload.Core.Persistence;
using SuperDownload.Core.Services;

public partial class Program
{
    private static async Task<SessionFlowResult> RunBatchResumeAsync(
        IReadOnlyList<IncompleteDownloadInfo> tasksToResume,
        ConsoleAppSettings settings,
        ConsoleStrings strings,
        bool isInteractive)
    {
        int executed = 0;
        int exitCode = AppExitCodes.Success;
        foreach (IncompleteDownloadInfo info in tasksToResume)
        {
            if (!info.IsIntegrityValid)
            {
                var prevFg = Console.ForegroundColor;
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine(strings.TamperedTaskSkippedNotice(info.FileName, info.ValidationError ?? "Invalid signature"));
                Console.ForegroundColor = prevFg;
                if (exitCode == AppExitCodes.Success)
                {
                    exitCode = AppExitCodes.IntegrityMismatch;
                }
                continue;
            }

            executed++;
            SessionFlowResult result = await RunResumedDownloadFlowAsync(info, settings, strings, isInteractive);
            if (result.ExitCode != AppExitCodes.Success && exitCode == AppExitCodes.Success)
            {
                exitCode = result.ExitCode;
            }

            if (result.Outcome == SessionFlowOutcome.QuitApp)
            {
                return new SessionFlowResult(SessionFlowOutcome.QuitApp, exitCode);
            }
        }

        if (executed == 0)
        {
            Console.WriteLine(strings.NoValidResumableTasksNotice);
            if (isInteractive)
            {
                WaitAnyKeyAndClear(strings);
            }

            if (exitCode == AppExitCodes.Success)
            {
                exitCode = AppExitCodes.GeneralFailure;
            }
        }

        return new SessionFlowResult(SessionFlowOutcome.ReturnHome, exitCode);
    }


    private static async Task<SessionFlowResult> RunNewDownloadFlowAsync(
        string initialUrl,
        ConsoleAppSettings settings,
        ConsoleStrings strings,
        bool isInteractive,
        IReadOnlyList<string>? initialMirrors = null,
        ExpectedHashInfo? initialExpectedHash = null,
        string? initialFileNameOverride = null,
        bool? initialOverwriteExisting = null)
    {
        string saveDirectory = SaveDirectoryResolver.Resolve(settings.SaveDirectory);
        string? pendingUrl = initialUrl;
        bool overwriteExisting = initialOverwriteExisting ??
            (!isInteractive && string.Equals(settings.RedownloadConflict, "overwrite", StringComparison.OrdinalIgnoreCase));

        while (!string.IsNullOrWhiteSpace(pendingUrl))
        {
            string currentUrl = pendingUrl;
            pendingUrl = null;

            HttpHeadRequestItem? probe = null;
            string? confirmedFileName = string.IsNullOrWhiteSpace(initialFileNameOverride) ? null : initialFileNameOverride.Trim();
            ConsoleAppSettings effectiveSettings = settings;
            List<string> activeMirrors = initialMirrors != null ? [.. initialMirrors] : [];
            List<string> compatibleMirrors = [];
            ExpectedHashInfo? manualExpectedHash = initialExpectedHash;
            ExpectedHashInfo? activeExpectedHash = initialExpectedHash;

            if (isInteractive)
            {
                // Probe -> ConfirmScreen loop with Retry support.
                // 探测 -> 确认界面循环（支持重试）。
                while (true)
                {
                    ClearConsoleSafe();
                    TerminalTitle.Set(TerminalTitle.FormatAppTitle(strings.TabTitleProbing));
                    WriteProbingNotice(currentUrl, strings);

                    probe = await ProbeUrlAsync(currentUrl, effectiveSettings);
                    compatibleMirrors = [];
                    if (probe.IsSuccess && activeMirrors.Count > 0)
                    {
                        compatibleMirrors = await ProbeCompatibleMirrorsAsync(activeMirrors, probe, effectiveSettings);
                    }

                    activeExpectedHash = manualExpectedHash ?? probe.DetectedExpectedHash;
                    int estimatedChunks = EstimateChunkCount(probe, effectiveSettings);
                    string initialFileName = !string.IsNullOrWhiteSpace(probe.FileName)
                        ? probe.FileName
                        : DeriveUrlLabel(currentUrl);

                    TerminalTitle.Set(TerminalTitle.FormatDownloadStateTitle(strings.TabTitleConfirm, initialFileName));
                    ConfirmResult confirmResult = ConfirmScreen.Show(
                        probe: probe,
                        saveDirectory: saveDirectory,
                        initialFileName: initialFileName,
                        settings: effectiveSettings,
                        strings: strings,
                        readOnlyFileName: false,
                        resumeProgressPercent: null,
                        estimatedChunkCount: estimatedChunks,
                        initialMirrors: activeMirrors,
                        compatibleMirrorCount: compatibleMirrors.Count,
                        initialExpectedHash: activeExpectedHash);

                    if (confirmResult.Action == ConfirmAction.Cancel)
                    {
                        ClearConsoleSafe();
                        return new SessionFlowResult(SessionFlowOutcome.ReturnHome, AppExitCodes.Cancelled);
                    }

                    if (!string.IsNullOrWhiteSpace(confirmResult.SaveDirectoryOverride))
                    {
                        saveDirectory = confirmResult.SaveDirectoryOverride;
                    }

                    effectiveSettings = ApplyConfirmOverrides(effectiveSettings, confirmResult);

                    if (confirmResult.MirrorUrlsOverride != null)
                    {
                        activeMirrors = [.. confirmResult.MirrorUrlsOverride];
                    }

                    if (confirmResult.ExpectedHashOverride != null)
                    {
                        manualExpectedHash = confirmResult.ExpectedHashOverride;
                        activeExpectedHash = manualExpectedHash;
                    }

                    if (confirmResult.Action == ConfirmAction.Retry)
                    {
                        continue;
                    }

                    confirmedFileName = confirmResult.FileName;
                    break;
                }
            }

            bool skipUniqueRename = overwriteExisting;
            overwriteExisting = false;

            SessionFlowResult result = await RunDownloadSessionAsync(
                prepareTaskAsync: async (service, ct) =>
                {
                    HttpHeadRequestItem effectiveProbe = probe ?? await service.ProbeAsync(currentUrl, ct);
                    if (!isInteractive && activeMirrors.Count > 0 && effectiveProbe.IsSuccess)
                    {
                        IReadOnlyList<MirrorProbeResult> mirrorResults = await service.ProbeMirrorsAsync(activeMirrors, effectiveProbe, ct);
                        compatibleMirrors = mirrorResults
                            .Where(r => r.IsCompatible)
                            .OrderBy(r => r.LatencyMs ?? double.MaxValue)
                            .Select(r => r.Url)
                            .ToList();
                    }

                    DownloadTask prepared = await service.PrepareTaskAsync(
                        effectiveProbe,
                        saveDirectory,
                        customFileName: confirmedFileName,
                        cancellationToken: ct);

                    if (compatibleMirrors.Count > 0)
                    {
                        foreach (string mirrorUrl in compatibleMirrors)
                        {
                            if (!prepared.MirrorUrls.Contains(mirrorUrl, StringComparer.Ordinal))
                            {
                                prepared.MirrorUrls.Add(mirrorUrl);
                            }
                        }
                    }

                    ExpectedHashInfo? finalExpectedHash = activeExpectedHash ?? effectiveProbe.DetectedExpectedHash ?? prepared.ExpectedHash;
                    if (finalExpectedHash != null)
                    {
                        prepared.ExpectedHash = finalExpectedHash;
                    }

                    string? renamedFrom = null;
                    if (!skipUniqueRename)
                    {
                        string originalFileName = prepared.FileName;
                        var (uniqueFileName, uniqueFullPath, wasRenamed) =
                            SaveDirectoryResolver.ResolveUniqueFilePath(saveDirectory, originalFileName);

                        if (wasRenamed)
                        {
                            prepared = CloneTaskWithDestination(prepared, uniqueFileName, uniqueFullPath);
                            renamedFrom = originalFileName;
                        }
                    }

                    return (prepared, renamedFrom, effectiveProbe);
                },
                initialLogName: confirmedFileName ?? DeriveUrlLabel(currentUrl),
                saveDirectory: saveDirectory,
                settings: effectiveSettings,
                strings: strings,
                isInteractive: isInteractive);

            if (result.Outcome == SessionFlowOutcome.RedownloadKeep)
            {
                pendingUrl = currentUrl;
                overwriteExisting = false;
                continue;
            }

            if (result.Outcome == SessionFlowOutcome.RedownloadOverwrite)
            {
                pendingUrl = currentUrl;
                overwriteExisting = true;
                continue;
            }

            return result;
        }

        return new SessionFlowResult(SessionFlowOutcome.ReturnHome);
    }

    private static async Task<SessionFlowResult> RunResumedDownloadFlowAsync(
        IncompleteDownloadInfo info,
        ConsoleAppSettings settings,
        ConsoleStrings strings,
        bool isInteractive)
    {
        string saveDirectory = Path.GetDirectoryName(info.DestinationPath)
            ?? SaveDirectoryResolver.Resolve(settings.SaveDirectory);

        ConsoleAppSettings effectiveSettings = settings;
        List<string> activeMirrors = [];
        List<string> compatibleMirrors = [];
        ExpectedHashInfo? manualExpectedHash = null;
        ExpectedHashInfo? activeExpectedHash = info.ExpectedHash;
        HttpHeadRequestItem? lastResumeProbe = null;

        if (isInteractive)
        {
            while (true)
            {
                ClearConsoleSafe();
                TerminalTitle.Set(TerminalTitle.FormatAppTitle(strings.TabTitleProbing));
                WriteProbingNotice(info.Url, strings);

                HttpHeadRequestItem liveProbe = await ProbeUrlAsync(info.Url, effectiveSettings);
                HttpHeadRequestItem resumeProbe = BuildResumeConfirmProbe(info, liveProbe);
                lastResumeProbe = resumeProbe;

                if (resumeProbe.IsSuccess && activeMirrors.Count > 0)
                {
                    compatibleMirrors = await ProbeCompatibleMirrorsAsync(activeMirrors, resumeProbe, effectiveSettings);
                }
                else
                {
                    compatibleMirrors = [];
                }

                activeExpectedHash = manualExpectedHash ?? info.ExpectedHash ?? resumeProbe.DetectedExpectedHash;
                int estimatedChunks = info.ChunkCount > 0
                    ? info.ChunkCount
                    : EstimateChunkCount(resumeProbe, effectiveSettings);

                TerminalTitle.Set(TerminalTitle.FormatDownloadStateTitle(strings.TabTitleConfirm, info.FileName));
                ConfirmResult confirm = ConfirmScreen.Show(
                    probe: resumeProbe,
                    saveDirectory: saveDirectory,
                    initialFileName: info.FileName,
                    settings: effectiveSettings,
                    strings: strings,
                    readOnlyFileName: true,
                    resumeProgressPercent: info.ProgressPercentage,
                    estimatedChunkCount: estimatedChunks,
                    initialMirrors: activeMirrors,
                    compatibleMirrorCount: compatibleMirrors.Count,
                    initialExpectedHash: activeExpectedHash,
                    readOnlySaveDirectory: true);

                if (confirm.Action == ConfirmAction.Cancel)
                {
                    ClearConsoleSafe();
                    return new SessionFlowResult(SessionFlowOutcome.ReturnHome, AppExitCodes.Cancelled);
                }

                effectiveSettings = ApplyConfirmOverrides(effectiveSettings, confirm);

                if (confirm.MirrorUrlsOverride != null)
                {
                    activeMirrors = [.. confirm.MirrorUrlsOverride];
                }

                if (confirm.ExpectedHashOverride != null)
                {
                    manualExpectedHash = confirm.ExpectedHashOverride;
                    activeExpectedHash = manualExpectedHash;
                    try
                    {
                        DownloadCheckpointManager.UpdateExpectedHash(info.CheckpointFilePath, manualExpectedHash);
                    }
                    catch
                    {
                        // Best-effort immediate persistence; PrepareResumeTaskAsync will validate the checkpoint on start.
                    }
                }

                if (confirm.Action == ConfirmAction.Retry)
                {
                    continue;
                }

                break;
            }
        }

        SessionFlowResult result = await RunDownloadSessionAsync(
            prepareTaskAsync: async (service, ct) =>
            {
                DownloadTask restored = await service.PrepareResumeTaskAsync(info.CheckpointFilePath, lastResumeProbe, ct);

                if (compatibleMirrors.Count > 0)
                {
                    foreach (string mirrorUrl in compatibleMirrors)
                    {
                        if (!restored.MirrorUrls.Contains(mirrorUrl, StringComparer.Ordinal))
                        {
                            restored.MirrorUrls.Add(mirrorUrl);
                        }
                    }
                }

                ExpectedHashInfo? finalExpectedHash = activeExpectedHash ?? restored.ExpectedHash;
                if (finalExpectedHash != null)
                {
                    restored.ExpectedHash = finalExpectedHash;
                }

                return (restored, null, null);
            },
            initialLogName: info.FileName,
            saveDirectory: saveDirectory,
            settings: effectiveSettings,
            strings: strings,
            isInteractive: isInteractive);

        if (result.Outcome == SessionFlowOutcome.RedownloadKeep)
        {
            return await RunNewDownloadFlowAsync(info.Url, settings, strings, isInteractive);
        }

        if (result.Outcome == SessionFlowOutcome.RedownloadOverwrite)
        {
            return await RunNewDownloadFlowAsync(info.Url, settings, strings, isInteractive);
        }

        return result;
    }

    private static HttpHeadRequestItem BuildResumeConfirmProbe(
        IncompleteDownloadInfo info,
        HttpHeadRequestItem liveProbe)
    {
        DateTimeOffset? fallbackLastModified = info.LastModifiedUtc.HasValue && info.LastModifiedUtc.Value != default
            ? new DateTimeOffset(DateTime.SpecifyKind(info.LastModifiedUtc.Value, DateTimeKind.Utc))
            : null;

        if (!liveProbe.IsSuccess)
        {
            return new HttpHeadRequestItem
            {
                Url = info.Url,
                FinalUrl = info.Url,
                FileName = info.FileName,
                MimeType = !string.IsNullOrWhiteSpace(info.MimeType) ? info.MimeType : null,
                ETag = !string.IsNullOrWhiteSpace(info.Etag) ? info.Etag : null,
                LastModified = fallbackLastModified,
                ContentLength = info.TotalBytes > 0 ? info.TotalBytes : null,
                SupportsRange = info.SupportsRange,
                DetectedExpectedHash = info.ExpectedHash,
                IsDownloadable = true,
                IsSuccess = true,
                HttpStatusCode = liveProbe.HttpStatusCode,
                HttpVersion = liveProbe.HttpVersion,
                HttpStatusLine = liveProbe.HttpStatusLine,
                HttpHeadersString = liveProbe.HttpHeadersString,
                ResponseHeaders = liveProbe.ResponseHeaders,
                ContentHeaders = liveProbe.ContentHeaders,
                RemoteIp = liveProbe.RemoteIp,
                ServerLocation = liveProbe.ServerLocation,
                ErrorMessage = liveProbe.ErrorMessage
            };
        }

        return new HttpHeadRequestItem
        {
            Url = !string.IsNullOrWhiteSpace(liveProbe.Url) ? liveProbe.Url : info.Url,
            FinalUrl = !string.IsNullOrWhiteSpace(liveProbe.FinalUrl) ? liveProbe.FinalUrl : info.Url,
            IsDownloadable = liveProbe.IsDownloadable,
            MimeType = !string.IsNullOrWhiteSpace(liveProbe.MimeType) ? liveProbe.MimeType : info.MimeType,
            FileName = !string.IsNullOrWhiteSpace(info.FileName) ? info.FileName : liveProbe.FileName,
            ContentLength = liveProbe.ContentLength is > 0
                ? liveProbe.ContentLength
                : (info.TotalBytes > 0 ? info.TotalBytes : null),
            SupportsRange = liveProbe.SupportsRange || info.SupportsRange,
            ETag = !string.IsNullOrWhiteSpace(liveProbe.ETag) ? liveProbe.ETag : info.Etag,
            LastModified = liveProbe.LastModified ?? fallbackLastModified,
            ContentMd5 = liveProbe.ContentMd5,
            DigestHeader = liveProbe.DigestHeader,
            ReprDigestHeader = liveProbe.ReprDigestHeader,
            CosMetaMd5 = liveProbe.CosMetaMd5,
            OssMetaMd5 = liveProbe.OssMetaMd5,
            DetectedExpectedHash = info.ExpectedHash ?? liveProbe.DetectedExpectedHash,
            DetectedMirrorUrls = liveProbe.DetectedMirrorUrls,
            RemoteIp = liveProbe.RemoteIp,
            ProbeRttMs = liveProbe.ProbeRttMs,
            ProbeTtfbMs = liveProbe.ProbeTtfbMs,
            ServerLocation = liveProbe.ServerLocation,
            IsSuccess = true,
            HttpStatusCode = liveProbe.HttpStatusCode,
            ErrorCategory = liveProbe.ErrorCategory,
            ErrorMessage = liveProbe.ErrorMessage,
            HttpHeadersString = liveProbe.HttpHeadersString,
            HttpStatusLine = liveProbe.HttpStatusLine,
            ResponseHeaders = liveProbe.ResponseHeaders,
            ContentHeaders = liveProbe.ContentHeaders,
            RequestHeadersString = liveProbe.RequestHeadersString,
            HttpVersion = liveProbe.HttpVersion,
            RedirectHops = liveProbe.RedirectHops,
            HasHttpsToHttpDowngrade = liveProbe.HasHttpsToHttpDowngrade,
            HttpRawResponseMessage = liveProbe.HttpRawResponseMessage
        };
    }

    private static async Task<HttpHeadRequestItem> ProbeUrlAsync(string url, ConsoleAppSettings settings)
    {
        try
        {
            DownloadOption option = settings.ToDownloadOption();
            await using IDownloadService probeService = new DownloadService(option);
            return await probeService.ProbeAsync(url);
        }
        catch (Exception ex)
        {
            return new HttpHeadRequestItem
            {
                Url = url,
                IsSuccess = false,
                IsDownloadable = false,
                ErrorMessage = ConsoleStrings.FormatRawExceptionWithInnermost(ex),
                Exception = ex
            };
        }
    }

    private static async Task<List<string>> ProbeCompatibleMirrorsAsync(
        IReadOnlyList<string> mirrorUrls,
        HttpHeadRequestItem primaryProbe,
        ConsoleAppSettings settings)
    {
        if (mirrorUrls.Count == 0 || !primaryProbe.IsSuccess)
        {
            return [];
        }

        try
        {
            DownloadOption option = settings.ToDownloadOption();
            await using IDownloadService probeService = new DownloadService(option);
            IReadOnlyList<MirrorProbeResult> results = await probeService.ProbeMirrorsAsync(mirrorUrls, primaryProbe);
            return results
                .Where(r => r.IsCompatible)
                .OrderBy(r => r.LatencyMs ?? double.MaxValue)
                .Select(r => r.Url)
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    private static ConsoleAppSettings ApplyParsedInputOverrides(ConsoleAppSettings baseSettings, ParsedInputResult parsed)
    {
        bool hasAnyOverride =
            parsed.Headers.Count > 0 ||
            !string.IsNullOrWhiteSpace(parsed.Referer) ||
            !string.IsNullOrWhiteSpace(parsed.Cookie) ||
            !string.IsNullOrWhiteSpace(parsed.UserAgent) ||
            !string.IsNullOrWhiteSpace(parsed.Authorization);

        if (!hasAnyOverride)
        {
            return baseSettings;
        }

        ConsoleAppSettings effective = baseSettings.Clone();
        effective.Download ??= new DownloadSettings();
        effective.Download.CustomHeaders ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (KeyValuePair<string, string> kv in parsed.Headers)
        {
            if (kv.Key.Equals("Referer", StringComparison.OrdinalIgnoreCase) ||
                kv.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase) ||
                kv.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase) ||
                kv.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            effective.Download.CustomHeaders[kv.Key] = kv.Value;
        }

        if (!string.IsNullOrWhiteSpace(parsed.Referer))
        {
            effective.Download.Referer = parsed.Referer;
        }

        if (!string.IsNullOrWhiteSpace(parsed.Cookie))
        {
            effective.Download.Cookie = parsed.Cookie;
        }

        if (!string.IsNullOrWhiteSpace(parsed.UserAgent))
        {
            effective.Download.UserAgent = parsed.UserAgent;
        }

        if (!string.IsNullOrWhiteSpace(parsed.Authorization))
        {
            effective.Download.Authorization = parsed.Authorization;
        }

        return effective;
    }

    private static ConsoleAppSettings ApplyConfirmOverrides(ConsoleAppSettings baseSettings, ConfirmResult confirmResult)
    {
        bool hasAnyOverride =
            confirmResult.ProxyModeOverride != null ||
            confirmResult.ProxyUrlOverride != null ||
            confirmResult.AllowInsecureTlsOverride.HasValue ||
            confirmResult.CustomHeadersOverride != null ||
            confirmResult.StrategyOverride != null;

        if (!hasAnyOverride)
        {
            return baseSettings;
        }

        ConsoleAppSettings effective = baseSettings.Clone();
        effective.Download ??= new DownloadSettings();

        if (!string.IsNullOrWhiteSpace(confirmResult.ProxyModeOverride))
        {
            effective.Download.ProxyMode = confirmResult.ProxyModeOverride;
            effective.Download.ProxyUrl = confirmResult.ProxyUrlOverride;
        }
        else if (confirmResult.ProxyUrlOverride != null)
        {
            effective.Download.ProxyUrl = confirmResult.ProxyUrlOverride;
        }

        if (confirmResult.StrategyOverride != null)
        {
            effective.Download.Strategy = confirmResult.StrategyOverride;
        }

        if (confirmResult.AllowInsecureTlsOverride.HasValue)
        {
            effective.Download.AllowInsecureTls = confirmResult.AllowInsecureTlsOverride.Value;
        }

        if (confirmResult.CustomHeadersOverride != null)
        {
            effective.Download.CustomHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            effective.Download.Referer = null;
            effective.Download.Cookie = null;
            effective.Download.Authorization = null;

            foreach (KeyValuePair<string, string> kv in confirmResult.CustomHeadersOverride)
            {
                if (kv.Key.Equals("Referer", StringComparison.OrdinalIgnoreCase))
                {
                    effective.Download.Referer = kv.Value;
                }
                else if (kv.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase))
                {
                    effective.Download.Cookie = kv.Value;
                }
                else if (kv.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
                {
                    effective.Download.Authorization = kv.Value;
                }
                else if (kv.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase))
                {
                    effective.Download.UserAgent = kv.Value;
                }
                else
                {
                    effective.Download.CustomHeaders[kv.Key] = kv.Value;
                }
            }
        }

        return effective;
    }

    private static int EstimateChunkCount(HttpHeadRequestItem probe, ConsoleAppSettings settings)
    {
        if (!probe.IsSuccess || !probe.SupportsRange || !probe.ContentLength.HasValue || probe.ContentLength.Value <= 0)
        {
            return 0;
        }

        DownloadOption option = settings.ToDownloadOption();
        DownloadStrategy effectiveStrat = DownloadStrategySelector.SelectInitialStrategy(probe, option).EffectiveStrategy;
        long effectiveMaxChunkSize = effectiveStrat == DownloadStrategy.Custom
            ? option.MaxChunkSize
            : DownloadOption.ForStrategy(effectiveStrat).MaxChunkSize;
        var strategy = new AdaptiveMicroChunkingStrategy(
            option.MinChunkSize,
            Math.Max(option.MinChunkSize, effectiveMaxChunkSize),
            effectiveStrat);
        return strategy.CreateChunksList(probe.ContentLength.Value).Count;
    }

    private static void WriteProbingNotice(string url, ConsoleStrings strings)
    {
        string displayUrl = SensitiveDataDisplayState.IsMaskingEnabled
            ? UrlCredentialMasker.MaskSensitiveUrl(url)
            : url;
        string text = strings.IsZhCn
            ? $"正在探测远端文件元数据: {displayUrl}"
            : $"Probing remote metadata: {displayUrl}";

        if (Console.IsOutputRedirected)
        {
            Console.WriteLine(text);
            return;
        }

        var prevFg = Console.ForegroundColor;
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine(text);
        Console.ForegroundColor = prevFg;
    }

}
