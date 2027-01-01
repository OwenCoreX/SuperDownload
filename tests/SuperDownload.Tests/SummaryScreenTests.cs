using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.ConsoleApp.UI;
using SuperDownload.Core.Engine;
using SuperDownload.Core.Helpers;
using SuperDownload.Core.Models;

namespace SuperDownload.Tests;

[TestClass]
public sealed class SummaryScreenTests
{
    private static SummaryData CreateSampleSummary(IReadOnlyList<DiagnosticEvent>? diagnostics = null)
    {
        var task = new DownloadTask
        {
            Url = "https://example.com/Windows11.iso",
            FileName = "Windows11.iso",
            ContentLength = 1024L * 1024 * 100,
            UsedMultiThread = true
        };

        return new SummaryData(
            Task: task,
            FullFilePath: "/downloads/Windows11.iso",
            FullFolderPath: "/downloads",
            LogFilePath: "/logs/Windows11.iso.log",
            TransferDuration: TimeSpan.FromSeconds(42),
            HashDuration: TimeSpan.FromSeconds(2),
            TotalDuration: TimeSpan.FromSeconds(44),
            AverageSpeedBps: 50_000_000,
            PeakSpeedBps: 80_000_000,
            StealCount: 3,
            Hashes: [new HashResult("SHA256", "193bbde65ec84e298a1c798959489c8375ed501cf973c6d37fa52bb22ee8d43b", Supported: true)],
            Workers:
            [
                new WorkerStatistics
                {
                    WorkerId = 1,
                    DownloadedBytes = 60L * 1024 * 1024,
                    SharePercentage = 60.0,
                    CompletedChunks = 8,
                    StolenTaskCount = 2,
                    ActiveDuration = TimeSpan.FromSeconds(35)
                }
            ],
            Diagnostics: diagnostics ?? [],
            IsSuccess: true,
            ServerLocation: "Nanjing, Jiangsu, China");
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
    public void BuildTopTabItems_LayoutsFourTabsAndShowsIssueCountBadge()
    {
        var diagnostics = new[]
        {
            new DiagnosticEvent(DateTimeOffset.UtcNow, DiagnosticSeverity.Warning, DiagnosticKind.Other, "Idle timeout", ChunkIndex: 12),
            new DiagnosticEvent(DateTimeOffset.UtcNow, DiagnosticSeverity.Info, DiagnosticKind.StrategyChanged, "Strategy switched")
        };

        SummaryData data = CreateSampleSummary(diagnostics);
        ConsoleStrings zh = ConsoleStrings.FromLanguage("zh-cn");

        HtopItem[] tabs = SummaryScreen.BuildTopTabItems(data, zh);
        Assert.AreEqual(4, tabs.Length);
        Assert.AreEqual(SummaryScreen.ActionTabAll, tabs[0].ActionId);
        Assert.AreEqual(SummaryScreen.ActionTabGeneral, tabs[1].ActionId);
        Assert.AreEqual(SummaryScreen.ActionTabWorkers, tabs[2].ActionId);
        Assert.AreEqual(SummaryScreen.ActionTabDiagnostics, tabs[3].ActionId);
        StringAssert.Contains(tabs[3].Label, "(1)");

        IReadOnlyList<IReadOnlyList<ColoredSegment>> rows = HtopBar.LayoutTabs(
            tabs,
            SummaryScreen.ActionTabAll,
            width: 100,
            out IReadOnlyList<HtopHitbox> hitboxes);

        Assert.IsTrue(rows.Count >= 1);
        Assert.AreEqual(4, hitboxes.Count);
    }

    [TestMethod]
    public void TopTabs_SelectAndSwitchByDelta_FiltersSectionsAndResetsScroll()
    {
        var diagnostics = new[]
        {
            new DiagnosticEvent(DateTimeOffset.UtcNow, DiagnosticSeverity.Warning, DiagnosticKind.Other, "Idle timeout", ChunkIndex: 5)
        };

        SummaryData data = CreateSampleSummary(diagnostics);
        ConsoleStrings zh = ConsoleStrings.FromLanguage("zh-cn");
        var state = new SummaryScreen.RenderState { ScrollOffset = 10 };

        // Default tab points to General Summary (which also includes Hash Checksums).
        Assert.AreEqual(SummaryScreen.ActionTabGeneral, state.ActiveTab);
        string generalText = string.Join('\n', SummaryScreen.BuildContentLines(data, state, zh, width: 100).Select(JoinLineText));
        StringAssert.Contains(generalText, zh.SummarySectionGeneral);
        StringAssert.Contains(generalText, zh.SummarySectionHashes);
        StringAssert.Contains(generalText, "193bbde65ec84e298a1c798959489c8375ed501cf973c6d37fa52bb22ee8d43b");
        Assert.IsFalse(generalText.Contains(zh.SummarySectionWorkers, StringComparison.Ordinal));

        // Select All tab -> includes every section and resets scroll to 0.
        SummaryScreen.SelectTab(state, SummaryScreen.ActionTabAll);
        Assert.AreEqual(SummaryScreen.ActionTabAll, state.ActiveTab);
        Assert.AreEqual(0, state.ScrollOffset);

        string allText = string.Join('\n', SummaryScreen.BuildContentLines(data, state, zh, width: 100).Select(JoinLineText));
        StringAssert.Contains(allText, zh.SummarySectionGeneral);
        StringAssert.Contains(allText, zh.SummarySectionHashes);
        StringAssert.Contains(allText, zh.SummarySectionWorkers);
        StringAssert.Contains(allText, zh.SummarySectionDiagnostics);

        // Select Workers tab -> only Workers section rendered, scroll reset to 0.
        state.ScrollOffset = 7;
        SummaryScreen.SelectTab(state, SummaryScreen.ActionTabWorkers);
        Assert.AreEqual(SummaryScreen.ActionTabWorkers, state.ActiveTab);
        Assert.AreEqual(0, state.ScrollOffset);

        string workersText = string.Join('\n', SummaryScreen.BuildContentLines(data, state, zh, width: 100).Select(JoinLineText));
        StringAssert.Contains(workersText, zh.SummarySectionWorkers);
        Assert.IsFalse(workersText.Contains(zh.SummarySectionGeneral, StringComparison.Ordinal));
        Assert.IsFalse(workersText.Contains(zh.SummarySectionHashes, StringComparison.Ordinal));

        // Clicking active single-section tab toggles back to All.
        SummaryScreen.SelectTab(state, SummaryScreen.ActionTabWorkers);
        Assert.AreEqual(SummaryScreen.ActionTabAll, state.ActiveTab);

        // Delta navigation wraps around cleanly.
        SummaryScreen.SwitchTabByDelta(state, -1);
        Assert.AreEqual(SummaryScreen.ActionTabDiagnostics, state.ActiveTab);
        string diagText = string.Join('\n', SummaryScreen.BuildContentLines(data, state, zh, width: 100).Select(JoinLineText));
        StringAssert.Contains(diagText, zh.SummarySectionDiagnostics);
        Assert.IsFalse(diagText.Contains(zh.SummarySectionGeneral, StringComparison.Ordinal));

        SummaryScreen.SwitchTabByDelta(state, 1);
        Assert.AreEqual(SummaryScreen.ActionTabAll, state.ActiveTab);
    }

    [TestMethod]
    public void SummaryDiagnosticsBanner_PointsToDiagnosticsTabWithoutDualColumnWording()
    {
        ConsoleStrings zhCn = ConsoleStrings.FromLanguage("zh-cn");
        ConsoleStrings zhTw = ConsoleStrings.FromLanguage("zh-tw");
        ConsoleStrings enUs = ConsoleStrings.FromLanguage("en-us");

        string cnBanner = zhCn.SummaryDiagnosticsBanner(warnings: 1, errors: 0);
        StringAssert.Contains(cnBanner, "3");
        Assert.IsFalse(cnBanner.Contains("右侧", StringComparison.Ordinal));

        string twBanner = zhTw.SummaryDiagnosticsBanner(warnings: 1, errors: 2);
        StringAssert.Contains(twBanner, "3");
        Assert.IsFalse(twBanner.Contains("右側", StringComparison.Ordinal));

        string enBanner = enUs.SummaryDiagnosticsBanner(warnings: 0, errors: 1);
        StringAssert.Contains(enBanner, "press 3");
        Assert.IsFalse(enBanner.Contains("on the right", StringComparison.Ordinal));
    }

    [TestMethod]
    public void HtmlContentWarning_SurfacesOnSummaryAndConfirmScreensAndLocalizesDiagnostic()
    {
        SummaryData baseData = CreateSampleSummary(
        [
            new DiagnosticEvent(
                DateTimeOffset.UtcNow,
                DiagnosticSeverity.Warning,
                DiagnosticKind.HtmlContentDetected,
                "Downloaded file content appears to be an HTML webpage (Content-Type: application/octet-stream); possible anti-crawl verification, login, or error page.")
        ]);
        baseData.Task.IsHtmlContentDetected = true;

        Assert.IsTrue(SummaryScreen.HasHtmlContentWarning(baseData));

        ConsoleStrings zhCn = ConsoleStrings.FromLanguage("zh-cn");
        ConsoleStrings zhTw = ConsoleStrings.FromLanguage("zh-tw");
        ConsoleStrings enUs = ConsoleStrings.FromLanguage("en-us");

        var state = new SummaryScreen.RenderState();
        string generalText = string.Join('\n', SummaryScreen.BuildContentLines(baseData, state, zhCn, width: 120).Select(JoinLineText));
        StringAssert.Contains(generalText, zhCn.SummaryLabelContentWarning);
        StringAssert.Contains(generalText, zhCn.SummaryHtmlContentDetailValue);

        string localizedZhCn = zhCn.FormatDiagnosticMessage(baseData.Diagnostics[0]);
        string localizedZhTw = zhTw.FormatDiagnosticMessage(baseData.Diagnostics[0]);
        string localizedEnUs = enUs.FormatDiagnosticMessage(baseData.Diagnostics[0]);
        StringAssert.Contains(localizedZhCn, "HTML");
        StringAssert.Contains(localizedZhCn, "反爬验证页");
        StringAssert.Contains(localizedZhTw, "反爬驗證頁");
        StringAssert.Contains(localizedEnUs, "anti-crawl");

        var htmlProbe = new HttpHeadRequestItem
        {
            Url = "https://example.com/archive.tar.gz",
            FinalUrl = "https://example.com/challenge",
            IsSuccess = true,
            IsDownloadable = false,
            MimeType = "text/html",
            ContentLength = 1024 * 1024,
            HttpStatusCode = System.Net.HttpStatusCode.OK
        };
        Assert.IsTrue(ConfirmScreen.IsHtmlOrNonDownloadableProbe(htmlProbe));

        var confirmState = new ConfirmScreen.RenderState
        {
            CurrentFileName = "archive.tar.gz",
            CurrentSaveDirectory = "/downloads"
        };
        string confirmText = string.Join(
            '\n',
            ConfirmScreen.BuildContentLines(
                htmlProbe,
                new SuperDownload.ConsoleApp.Configuration.ConsoleAppSettings(),
                zhCn,
                readOnlyFileName: false,
                readOnlySaveDirectory: false,
                resumeProgressPercent: null,
                estimatedChunkCount: 0,
                width: 120,
                confirmState).Select(JoinLineText));
        StringAssert.Contains(confirmText, zhCn.ConfirmHtmlPageWarning);
    }
}
