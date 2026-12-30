using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.ConsoleApp.UI;

namespace SuperDownload.Tests;

[TestClass]
public sealed class AboutScreenTests
{
    private static AboutInfoSnapshot CreateSampleSnapshot(
        string configDir,
        string logsDir,
        string downloadDir)
    {
        var hardware = new HardwareInfoSnapshot(
            CpuNames: ["Test CPU"],
            Memory: new MemorySpecInfo(32L * 1024 * 1024 * 1024, 32L * 1024 * 1024 * 1024, 6000, "DDR5", 2, 4),
            GpuDevices: [new HardwareDeviceEntry("Test GPU", true)],
            NicDevices: [new HardwareDeviceEntry("Test NIC", true)]);

        var terminal = new TerminalCapabilitiesSnapshot(
            TerminalName: "Windows Terminal",
            TermEnv: null,
            IsInteractive: true,
            WindowWidth: 82,
            WindowHeight: 53,
            OutputEncodingName: "UTF-8",
            IsUtf8Output: true,
            IsVtEnabled: true,
            ColorLevel: TerminalColorLevel.TrueColor24Bit,
            NoColorRequested: false,
            AlternateScreen: TerminalCapabilitySupport.Supported,
            TaskbarProgress: TerminalCapabilitySupport.Supported,
            TaskbarProgressOptedOut: false,
            MouseInput: TerminalCapabilitySupport.Supported,
            Clipboard: TerminalCapabilitySupport.Supported,
            IsInsideTmux: false,
            IsInsideScreen: false,
            IsSshSession: false);

        return new AboutInfoSnapshot(
            ProjectName: AboutInfoProvider.ProjectName,
            Version: "v1.1.0+test",
            Copyright: AboutInfoProvider.CopyrightText,
            DotNetDescription: ".NET 11.0.1",
            OsDescription: "Microsoft Windows 10.0.26300",
            Architecture: "X64",
            DeploymentMode: "Unpackaged (win-x64, Framework-dependent)",
            Hardware: hardware,
            Terminal: terminal,
            ConfigDirectory: configDir,
            LogsDirectory: logsDir,
            DownloadDirectory: downloadDir,
            DirectDependencies: [new PackageDependencyInfo("System.IO.Hashing", "11.0.1", true)],
            TransitiveDependencies: [],
            DepsManifestFound: true);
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
    public void BuildContentLines_WrapsLongKeyDirectoryPathsAndPlacesClickableFolderIcons()
    {
        string configDir = "/very/long/workspace/path/SuperDownload/src/SuperDownload.ConsoleApp/bin/Release/net11.0/Configurations";
        string logsDir = "/very/long/workspace/path/SuperDownload/src/SuperDownload.ConsoleApp/bin/Release/net11.0/Logs";
        string downloadDir = "/very/long/workspace/path/SuperDownload/src/SuperDownload.ConsoleApp/bin/Release/net11.0/Downloads";

        AboutInfoSnapshot info = CreateSampleSnapshot(configDir, logsDir, downloadDir);
        ConsoleStrings zh = ConsoleStrings.FromLanguage("zh-cn");
        var state = new AboutScreen.ScreenState();

        const int width = 81;
        List<IReadOnlyList<ColoredSegment>> lines = AboutScreen.BuildContentLines(
            info,
            state,
            zh,
            width,
            height: 40,
            out IReadOnlyList<AboutScreen.ContentHitbox> hitboxes);

        // Verify all three directory hitboxes exist and stay within line bounds.
        var configBox = hitboxes.FirstOrDefault(h => h.ActionId == AboutScreen.ActionOpenConfig);
        var logsBox = hitboxes.FirstOrDefault(h => h.ActionId == AboutScreen.ActionOpenLogs);
        var downloadsBox = hitboxes.FirstOrDefault(h => h.ActionId == AboutScreen.ActionOpenDownloads);

        Assert.AreEqual(AboutScreen.ActionOpenConfig, configBox.ActionId);
        Assert.AreEqual(AboutScreen.ActionOpenLogs, logsBox.ActionId);
        Assert.AreEqual(AboutScreen.ActionOpenDownloads, downloadsBox.ActionId);

        foreach (AboutScreen.ContentHitbox box in new[] { configBox, logsBox, downloadsBox })
        {
            Assert.IsTrue(box.EndColExclusive <= width, $"Hitbox {box.ActionId} exceeds width {width}.");
            string lineText = JoinLineText(lines[box.LineIndex]);
            StringAssert.Contains(lineText, AboutScreen.FolderIcon);
            Assert.IsTrue(TextWidth.Measure(lineText) <= width, $"Wrapped path line exceeds width {width}: {lineText}");
        }

        // Verify no suffix of the long paths was truncated away.
        string allText = string.Concat(lines.Select(JoinLineText));
        StringAssert.Contains(allText, "Configurations");
        StringAssert.Contains(allText, "Logs");
        StringAssert.Contains(allText, "Downloads");
    }

    [TestMethod]
    public void TryHitTestContent_AndExecuteAction_OpensTargetDirectoryOnFolderIconClick()
    {
        string configDir = "/tmp/superdownload-test/very/long/path/Configurations";
        string logsDir = "/tmp/superdownload-test/very/long/path/Logs";
        string downloadDir = "/tmp/superdownload-test/very/long/path/Downloads";

        AboutInfoSnapshot info = CreateSampleSnapshot(configDir, logsDir, downloadDir);
        ConsoleStrings zh = ConsoleStrings.FromLanguage("zh-cn");
        var state = new AboutScreen.ScreenState();

        AboutScreen.BuildContentLines(
            info,
            state,
            zh,
            width: 81,
            height: 40,
            out IReadOnlyList<AboutScreen.ContentHitbox> hitboxes);

        var expectedPaths = new Dictionary<string, string>
        {
            [AboutScreen.ActionOpenConfig] = configDir,
            [AboutScreen.ActionOpenLogs] = logsDir,
            [AboutScreen.ActionOpenDownloads] = downloadDir
        };

        const int windowTop = 0;
        const int contentStartRow = 1;
        const int viewportRows = 35;
        const int scrollOffset = 4;

        foreach ((string actionId, string expectedPath) in expectedPaths)
        {
            AboutScreen.ContentHitbox box = hitboxes.First(h => h.ActionId == actionId);
            int clickX = box.StartCol;
            int clickY = windowTop + contentStartRow + (box.LineIndex - scrollOffset);

            bool hit = AboutScreen.TryHitTestContent(
                clickX,
                clickY,
                windowTop,
                contentStartRow,
                viewportRows,
                scrollOffset,
                hitboxes,
                out string hitActionId);

            Assert.IsTrue(hit, $"Expected click at ({clickX}, {clickY}) to hit {actionId}.");
            Assert.AreEqual(actionId, hitActionId);

            string? openedPath = null;
            bool createFlag = false;
            bool exited = AboutScreen.ExecuteAction(
                hitActionId,
                info,
                state,
                zh,
                openFolder: (string? path, bool createIfMissing, out string? error) =>
                {
                    openedPath = path;
                    createFlag = createIfMissing;
                    error = null;
                    return true;
                });

            Assert.IsFalse(exited);
            Assert.AreEqual(expectedPath, openedPath);
            Assert.IsTrue(createFlag);
            Assert.AreEqual(UIColors.Green, state.StatusColor);
            StringAssert.Contains(state.StatusMessage!, expectedPath);
        }

        // Clicking outside any hitbox should not match.
        bool missed = AboutScreen.TryHitTestContent(
            x: 0,
            y: 1,
            windowTop,
            contentStartRow,
            viewportRows,
            scrollOffset,
            hitboxes,
            out _);
        Assert.IsFalse(missed);
    }

    [TestMethod]
    public void BuildContentLines_IncludesOpenSourceSectionWithRepoAndIssueHitboxes()
    {
        AboutInfoSnapshot info = CreateSampleSnapshot("/cfg", "/logs", "/downloads");
        ConsoleStrings zh = ConsoleStrings.FromLanguage("zh-cn");
        var state = new AboutScreen.ScreenState();

        List<IReadOnlyList<ColoredSegment>> lines = AboutScreen.BuildContentLines(
            info,
            state,
            zh,
            width: 81,
            height: 45,
            out IReadOnlyList<AboutScreen.ContentHitbox> hitboxes);

        string allText = string.Join('\n', lines.Select(JoinLineText));
        StringAssert.Contains(allText, zh.AboutSectionOpenSource);
        StringAssert.Contains(allText, AboutInfoProvider.RepositoryUrl);
        StringAssert.Contains(allText, "Issue");

        AboutScreen.ContentHitbox repoBox = hitboxes.First(h => h.ActionId == AboutScreen.ActionOpenRepo);
        AboutScreen.ContentHitbox issuesBox = hitboxes.First(h => h.ActionId == AboutScreen.ActionOpenIssues);

        string? openedRepoUrl = null;
        AboutScreen.ExecuteAction(
            repoBox.ActionId,
            info,
            state,
            zh,
            openUrl: (string? url, out string? error) =>
            {
                openedRepoUrl = url;
                error = null;
                return true;
            });
        Assert.AreEqual(AboutInfoProvider.RepositoryUrl, openedRepoUrl);
        Assert.AreEqual(UIColors.Green, state.StatusColor);

        string? openedIssuesUrl = null;
        AboutScreen.ExecuteAction(
            issuesBox.ActionId,
            info,
            state,
            zh,
            openUrl: (string? url, out string? error) =>
            {
                openedIssuesUrl = url;
                error = null;
                return true;
            });
        Assert.AreEqual(AboutInfoProvider.IssuesUrl, openedIssuesUrl);
        Assert.AreEqual(UIColors.Green, state.StatusColor);
    }

    [TestMethod]
    public void ShellLauncher_OpenUrl_RejectsEmptyAndNonHttpSchemes()
    {
        Assert.IsFalse(ShellLauncher.OpenUrl("", out string? err1));
        Assert.IsFalse(string.IsNullOrWhiteSpace(err1));

        Assert.IsFalse(ShellLauncher.OpenUrl("file:///C:/Windows/notepad.exe", out string? err2));
        Assert.IsFalse(string.IsNullOrWhiteSpace(err2));

        Assert.IsFalse(ShellLauncher.OpenUrl("javascript:alert(1)", out string? err3));
        Assert.IsFalse(string.IsNullOrWhiteSpace(err3));
    }

    [TestMethod]
    public void TopSectionTabs_LayoutAndFiltering_SwitchesSectionsAndPreservesHitboxes()
    {
        AboutInfoSnapshot info = CreateSampleSnapshot("/cfg", "/logs", "/downloads");
        ConsoleStrings zh = ConsoleStrings.FromLanguage("zh-cn");
        var state = new AboutScreen.ScreenState();

        HtopItem[] tabs = AboutScreen.BuildTopTabItems(zh);
        Assert.AreEqual(8, tabs.Length);

        IReadOnlyList<IReadOnlyList<ColoredSegment>> rows = HtopBar.LayoutTabs(
            tabs,
            state.ActiveTab,
            width: 81,
            out IReadOnlyList<HtopHitbox> tabHitboxes);

        Assert.IsTrue(rows.Count >= 1);
        Assert.AreEqual(8, tabHitboxes.Count);

        // Select Open Source tab via ExecuteAction and verify only Open Source section is rendered.
        AboutScreen.ExecuteAction(AboutScreen.ActionTabOpenSource, info, state, zh);
        Assert.AreEqual(AboutScreen.ActionTabOpenSource, state.ActiveTab);

        List<IReadOnlyList<ColoredSegment>> openSourceLines = AboutScreen.BuildContentLines(
            info,
            state,
            zh,
            width: 81,
            height: 40,
            out IReadOnlyList<AboutScreen.ContentHitbox> openSourceHitboxes);

        string openSourceText = string.Join('\n', openSourceLines.Select(JoinLineText));
        StringAssert.Contains(openSourceText, zh.AboutSectionOpenSource);
        Assert.IsFalse(openSourceText.Contains(zh.AboutSectionHardware, StringComparison.Ordinal));
        Assert.IsTrue(openSourceHitboxes.Any(h => h.ActionId == AboutScreen.ActionOpenRepo));
        Assert.IsTrue(openSourceHitboxes.Any(h => h.ActionId == AboutScreen.ActionOpenIssues));

        // Clicking the same active single-section tab toggles back to All.
        AboutScreen.ExecuteAction(AboutScreen.ActionTabOpenSource, info, state, zh);
        Assert.AreEqual(AboutScreen.ActionTabAll, state.ActiveTab);

        // Arrow / Tab delta wraps cleanly across all tabs.
        AboutScreen.SwitchTabByDelta(state, -1);
        Assert.AreEqual(AboutScreen.ActionTabDependencies, state.ActiveTab);
        AboutScreen.SwitchTabByDelta(state, 1);
        Assert.AreEqual(AboutScreen.ActionTabAll, state.ActiveTab);
    }
}
