using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.ConsoleApp.Configuration;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.ConsoleApp.UI;
using SuperDownload.ConsoleApp.Updates;

namespace SuperDownload.Tests;

[TestClass]
public sealed class UpdateScreenTests
{
    private static UpdateCheckResult CreateSampleResult(
        bool hasAsset = true,
        bool isSkipped = false,
        string? sha256 = null)
    {
        string expectedSha = sha256 ?? new string('d', 64);
        var asset = hasAsset
            ? new MatchedReleaseAsset(
                "win-x64",
                "SuperDownload-ConsoleApp-win-x64.zip",
                "SuperDownload-ConsoleApp-win-x64.zip",
                "https://github.com/OwenCoreX/SuperDownload/releases/download/v1.2.0/SuperDownload-ConsoleApp-win-x64.zip",
                12_345_678,
                expectedSha)
            : new MatchedReleaseAsset(
                "freebsd-x64",
                "SuperDownload-ConsoleApp-freebsd-x64.tar.gz",
                null,
                null,
                null,
                null);

        var release = new CachedReleaseInfo
        {
            TagName = "v1.2.0",
            Name = "v1.2.0",
            Body = "## What's New\n- Faster downloads\n- Auto update checker",
            HtmlUrl = "https://github.com/OwenCoreX/SuperDownload/releases/tag/v1.2.0",
            IsPreRelease = false,
            PublishedAtUtc = new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero)
        };

        return new UpdateCheckResult(
            UpdateCheckStatus.UpdateAvailable,
            SemVerVersion.Parse("1.1.0"),
            "v1.1.0",
            SemVerVersion.Parse("1.2.0"),
            release,
            asset,
            UpdateChannels.Stable,
            FromCache: false,
            IsSkipped: isSkipped,
            CheckedAtUtc: DateTimeOffset.UtcNow);
    }

    private static string JoinLineText(IReadOnlyList<ColoredSegment> segments)
    {
        var sb = new StringBuilder();
        foreach (ColoredSegment seg in segments)
        {
            sb.Append(seg.Text);
        }
        return sb.ToString();
    }

    [TestMethod]
    public void BuildBarItems_IncludesDownloadWhenAssetAvailable_AndHidesWhenUnavailable()
    {
        ConsoleStrings en = ConsoleStrings.FromLanguage("en-us");
        var availableState = new UpdateScreen.ScreenState { Result = CreateSampleResult(hasAsset: true) };
        HtopItem[] availableItems = UpdateScreen.BuildBarItems(availableState, en);
        Assert.IsTrue(availableItems.Any(i => i.ActionId == UpdateScreen.ActionDownload));
        Assert.IsTrue(availableItems.Any(i => i.ActionId == UpdateScreen.ActionToggleSkip));

        var unavailableState = new UpdateScreen.ScreenState { Result = CreateSampleResult(hasAsset: false) };
        HtopItem[] unavailableItems = UpdateScreen.BuildBarItems(unavailableState, en);
        Assert.IsFalse(unavailableItems.Any(i => i.ActionId == UpdateScreen.ActionDownload));
        Assert.IsTrue(unavailableItems.Any(i => i.ActionId == UpdateScreen.ActionOpenBrowser));
    }

    [TestMethod]
    public void HandleAction_DownloadAsset_ReturnsUrlAndExpectedSha256()
    {
        ConsoleStrings zh = ConsoleStrings.FromLanguage("zh-cn");
        var settings = new ConsoleAppSettings();
        string expectedSha = new('f', 64);
        var state = new UpdateScreen.ScreenState { Result = CreateSampleResult(hasAsset: true, sha256: expectedSha) };

        UpdateScreenResult? result = UpdateScreen.HandleAction(
            UpdateScreen.ActionDownload,
            settings,
            state,
            zh);

        Assert.IsNotNull(result);
        Assert.AreEqual(UpdateScreenAction.DownloadAsset, result.Action);
        Assert.AreEqual("https://github.com/OwenCoreX/SuperDownload/releases/download/v1.2.0/SuperDownload-ConsoleApp-win-x64.zip", result.DownloadUrl);
        Assert.AreEqual("SuperDownload-ConsoleApp-win-x64.zip", result.FileName);
        Assert.IsNotNull(result.ExpectedHash);
        Assert.AreEqual("SHA256", result.ExpectedHash.Algorithm);
        Assert.AreEqual(expectedSha, result.ExpectedHash.HexValue);
    }

    [TestMethod]
    public void HandleAction_ToggleSkip_PersistsAndClearsSkippedVersion()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SuperDownloadUpdateScreenTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string statePath = Path.Combine(tempDir, "update-state.json");

        try
        {
            ConsoleStrings en = ConsoleStrings.FromLanguage("en-us");
            var settings = new ConsoleAppSettings { UpdateChannel = UpdateChannels.Stable };
            var state = new UpdateScreen.ScreenState { Result = CreateSampleResult(hasAsset: true, isSkipped: false) };

            UpdateScreenResult? r1 = UpdateScreen.HandleAction(
                UpdateScreen.ActionToggleSkip,
                settings,
                state,
                en,
                stateFilePath: statePath);
            Assert.IsNull(r1);
            Assert.IsTrue(state.Result!.IsSkipped);
            Assert.AreEqual("v1.2.0", UpdateStateStore.LoadForChannel(UpdateChannels.Stable, statePath).SkippedVersion);

            UpdateScreenResult? r2 = UpdateScreen.HandleAction(
                UpdateScreen.ActionToggleSkip,
                settings,
                state,
                en,
                stateFilePath: statePath);
            Assert.IsNull(r2);
            Assert.IsFalse(state.Result!.IsSkipped);
            Assert.IsNull(UpdateStateStore.LoadForChannel(UpdateChannels.Stable, statePath).SkippedVersion);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [TestMethod]
    public void BuildContentLines_DisplaysReleaseNotesAndBrowserHitbox()
    {
        ConsoleStrings en = ConsoleStrings.FromLanguage("en-us");
        var settings = new ConsoleAppSettings();
        UpdateCheckResult result = CreateSampleResult(hasAsset: true);

        List<IReadOnlyList<ColoredSegment>> lines = UpdateScreen.BuildContentLines(
            settings,
            result,
            isChecking: false,
            en,
            width: 90,
            out IReadOnlyList<UpdateScreen.ContentHitbox> hitboxes);

        string fullText = string.Join('\n', lines.Select(JoinLineText));
        StringAssert.Contains(fullText, "v1.1.0");
        StringAssert.Contains(fullText, "v1.2.0");
        StringAssert.Contains(fullText, "SuperDownload-ConsoleApp-win-x64.zip");
        StringAssert.Contains(fullText, "Faster downloads");
        Assert.IsTrue(hitboxes.Any(h => h.ActionId == UpdateScreen.ActionOpenBrowser));
    }

    [TestMethod]
    public void BuildContentLines_RendersMarkdownReleaseNotesWithClickableLinks()
    {
        ConsoleStrings en = ConsoleStrings.FromLanguage("en-us");
        var settings = new ConsoleAppSettings();
        UpdateCheckResult baseResult = CreateSampleResult(hasAsset: true);
        var richRelease = new CachedReleaseInfo
        {
            TagName = baseResult.Release!.TagName,
            Name = baseResult.Release.Name,
            HtmlUrl = baseResult.Release.HtmlUrl,
            PublishedAtUtc = baseResult.Release.PublishedAtUtc,
            Body = """
                <!-- hidden comment -->
                ## Highlights
                - Added **SwarmShift** [guide](https://example.com/guide)
                """
        };
        UpdateCheckResult richResult = baseResult with { Release = richRelease };

        List<IReadOnlyList<ColoredSegment>> lines = UpdateScreen.BuildContentLines(
            settings,
            richResult,
            isChecking: false,
            en,
            width: 90,
            out IReadOnlyList<UpdateScreen.ContentHitbox> hitboxes);

        string fullText = string.Join('\n', lines.Select(JoinLineText));
        Assert.IsFalse(fullText.Contains("hidden comment", StringComparison.Ordinal));
        StringAssert.Contains(fullText, "Highlights");
        StringAssert.Contains(fullText, "• Added SwarmShift guide");

        UpdateScreen.ContentHitbox? linkHitbox = hitboxes.FirstOrDefault(h =>
            h.ActionId == $"{UpdateScreen.ActionOpenUrlPrefix}https://example.com/guide");
        Assert.IsNotNull(linkHitbox);
        Assert.IsTrue(linkHitbox.Value.EndColExclusive > linkHitbox.Value.StartCol);

        string? openedUrl = null;
        var state = new UpdateScreen.ScreenState { Result = richResult };
        UpdateScreenResult? actionRes = UpdateScreen.HandleAction(
            linkHitbox.Value.ActionId,
            settings,
            state,
            en,
            openUrl: (string? url, out string? error) =>
            {
                openedUrl = url;
                error = null;
                return true;
            });

        Assert.IsNull(actionRes);
        Assert.AreEqual("https://example.com/guide", openedUrl);
    }

    [DataTestMethod]
    [DataRow("javascript:alert(1)", false)]
    [DataRow("file:///C:/Windows/System32/cmd.exe", false)]
    [DataRow("https://github.com/OwenCoreX/SuperDownload", true)]
    public void HandleAction_OpenUrlPrefix_OnlyOpensHttpAndHttpsSchemes(string candidateUrl, bool shouldOpen)
    {
        ConsoleStrings en = ConsoleStrings.FromLanguage("en-us");
        var settings = new ConsoleAppSettings();
        var state = new UpdateScreen.ScreenState { Result = CreateSampleResult() };
        string? openedUrl = null;
        int callCount = 0;

        UpdateScreenResult? res = UpdateScreen.HandleAction(
            UpdateScreen.ActionOpenUrlPrefix + candidateUrl,
            settings,
            state,
            en,
            openUrl: (string? url, out string? error) =>
            {
                callCount++;
                openedUrl = url;
                error = null;
                return true;
            });

        Assert.IsNull(res);
        if (shouldOpen)
        {
            Assert.AreEqual(1, callCount);
            Assert.AreEqual(candidateUrl, openedUrl);
        }
        else
        {
            Assert.AreEqual(0, callCount);
            Assert.IsNull(openedUrl);
        }
    }

    [TestMethod]
    public void BuildContentLines_CommentOnlyReleaseNotes_FallsBackToEmptyPlaceholder()
    {
        ConsoleStrings en = ConsoleStrings.FromLanguage("en-us");
        var settings = new ConsoleAppSettings();
        UpdateCheckResult baseResult = CreateSampleResult();
        UpdateCheckResult commentOnly = baseResult with
        {
            Release = new CachedReleaseInfo
            {
                TagName = baseResult.Release!.TagName,
                HtmlUrl = baseResult.Release.HtmlUrl,
                Body = "<!-- 在这里粘贴你的版本更新说明 -->\n   \n"
            }
        };

        List<IReadOnlyList<ColoredSegment>> lines = UpdateScreen.BuildContentLines(
            settings,
            commentOnly,
            isChecking: false,
            en,
            width: 80,
            out _);

        string fullText = string.Join('\n', lines.Select(JoinLineText));
        StringAssert.Contains(fullText, en.UpdateNotesEmpty);
    }

    [TestMethod]
    public void AboutScreen_ExecuteAction_CheckUpdates_SetsOpenUpdatesRequestedAndExitsSession()
    {
        var info = AboutInfoProvider.Collect(AppContext.BaseDirectory);
        ConsoleStrings en = ConsoleStrings.FromLanguage("en-us");
        var state = new AboutScreen.ScreenState();

        bool exited = AboutScreen.ExecuteAction(AboutScreen.ActionCheckUpdates, info, state, en);
        Assert.IsTrue(exited);
        Assert.IsTrue(state.OpenUpdatesRequested);
    }
}
