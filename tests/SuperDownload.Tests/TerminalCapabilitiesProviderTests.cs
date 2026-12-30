using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.ConsoleApp.UI;

namespace SuperDownload.Tests;

[TestClass]
public sealed class TerminalCapabilitiesProviderTests
{
    private static Func<string, string?> Env(params (string Key, string Value)[] pairs)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string k, string v) in pairs)
        {
            dict[k] = v;
        }

        return key => dict.TryGetValue(key, out string? val) ? val : null;
    }

    [TestMethod]
    public void Detect_WindowsTerminal_ReportsFullCapabilities()
    {
        var probe = new TerminalEnvironmentProbe(
            GetEnv: Env(("WT_SESSION", "abc-123")),
            IsWindows: true,
            WindowsBuild: 26100,
            IsInputRedirected: false,
            IsOutputRedirected: false,
            WindowWidth: 120,
            WindowHeight: 30,
            OutputEncodingName: "utf-8",
            OutputCodePage: 65001,
            IsVtEnabled: true,
            IsTaskbarProgressEnabled: true);

        TerminalCapabilitiesSnapshot snap = TerminalCapabilitiesProvider.Detect(probe);

        Assert.AreEqual("Windows Terminal", snap.TerminalName);
        Assert.IsTrue(snap.IsInteractive);
        Assert.IsTrue(snap.IsVtEnabled);
        Assert.IsTrue(snap.IsUtf8Output);
        Assert.AreEqual("UTF-8", snap.OutputEncodingName);
        Assert.AreEqual(TerminalColorLevel.TrueColor24Bit, snap.ColorLevel);
        Assert.AreEqual(TerminalCapabilitySupport.Supported, snap.AlternateScreen);
        Assert.AreEqual(TerminalCapabilitySupport.Supported, snap.TaskbarProgress);
        Assert.AreEqual(TerminalCapabilitySupport.Supported, snap.MouseInput);
        Assert.AreEqual(TerminalCapabilitySupport.Supported, snap.Clipboard);
        Assert.IsFalse(snap.TaskbarProgressOptedOut);
        Assert.IsFalse(snap.NoColorRequested);
    }

    [TestMethod]
    public void Detect_LegacyWindowsConhostWithoutVt_FallsBackToAnsi16AndNoAltScreen()
    {
        var probe = new TerminalEnvironmentProbe(
            GetEnv: Env(),
            IsWindows: true,
            WindowsBuild: 14393,
            IsInputRedirected: false,
            IsOutputRedirected: false,
            WindowWidth: 80,
            WindowHeight: 25,
            OutputEncodingName: "gb2312",
            OutputCodePage: 936,
            IsVtEnabled: false,
            IsTaskbarProgressEnabled: false);

        TerminalCapabilitiesSnapshot snap = TerminalCapabilitiesProvider.Detect(probe);

        Assert.AreEqual("Windows Console (conhost)", snap.TerminalName);
        Assert.IsFalse(snap.IsVtEnabled);
        Assert.IsFalse(snap.IsUtf8Output);
        Assert.AreEqual(TerminalColorLevel.Ansi16, snap.ColorLevel);
        Assert.AreEqual(TerminalCapabilitySupport.Unsupported, snap.AlternateScreen);
        Assert.AreEqual(TerminalCapabilitySupport.Unsupported, snap.TaskbarProgress);
        Assert.AreEqual(TerminalCapabilitySupport.Supported, snap.MouseInput);
        Assert.AreEqual(TerminalCapabilitySupport.Supported, snap.Clipboard);

        ConsoleStrings en = ConsoleStrings.FromLanguage("en-us");
        Assert.AreEqual("16-Color (Legacy)", AboutInfoProvider.FormatColorSummary(snap, en));
    }

    [TestMethod]
    public void Detect_MacOsITermWithTmuxAndSsh_ReportsTrueColorAndUnixCapabilities()
    {
        var probe = new TerminalEnvironmentProbe(
            GetEnv: Env(
                ("TERM_PROGRAM", "iTerm.app"),
                ("TERM_PROGRAM_VERSION", "3.5.0"),
                ("TERM", "tmux-256color"),
                ("TMUX", "/tmp/tmux-501/default,123,0"),
                ("SSH_CONNECTION", "10.0.0.1 12345 10.0.0.2 22")),
            IsWindows: false,
            WindowsBuild: 0,
            IsInputRedirected: false,
            IsOutputRedirected: false,
            WindowWidth: 140,
            WindowHeight: 40,
            OutputEncodingName: "utf-8",
            OutputCodePage: 65001,
            IsVtEnabled: true,
            IsTaskbarProgressEnabled: true);

        TerminalCapabilitiesSnapshot snap = TerminalCapabilitiesProvider.Detect(probe);

        Assert.AreEqual("iTerm2 3.5.0", snap.TerminalName);
        Assert.AreEqual(TerminalColorLevel.TrueColor24Bit, snap.ColorLevel);
        Assert.AreEqual(TerminalCapabilitySupport.Supported, snap.AlternateScreen);
        Assert.AreEqual(TerminalCapabilitySupport.Supported, snap.TaskbarProgress);
        Assert.AreEqual(TerminalCapabilitySupport.Unsupported, snap.MouseInput);
        Assert.AreEqual(TerminalCapabilitySupport.Unsupported, snap.Clipboard);
        Assert.IsTrue(snap.IsInsideTmux);
        Assert.IsTrue(snap.IsSshSession);

        ConsoleStrings en = ConsoleStrings.FromLanguage("en-us");
        string summary = AboutInfoProvider.FormatTerminalSummary(snap, en);
        StringAssert.Contains(summary, "iTerm2 3.5.0");
        StringAssert.Contains(summary, "[tmux]");
        StringAssert.Contains(summary, "[SSH]");
        StringAssert.Contains(summary, "140×40");
    }

    [TestMethod]
    public void Detect_LinuxXterm256Color_Reports256ColorAndLimitedTaskbarProgress()
    {
        var probe = new TerminalEnvironmentProbe(
            GetEnv: Env(("TERM", "xterm-256color")),
            IsWindows: false,
            WindowsBuild: 0,
            IsInputRedirected: false,
            IsOutputRedirected: false,
            WindowWidth: 100,
            WindowHeight: 30,
            OutputEncodingName: "utf-8",
            OutputCodePage: 65001,
            IsVtEnabled: true,
            IsTaskbarProgressEnabled: true);

        TerminalCapabilitiesSnapshot snap = TerminalCapabilitiesProvider.Detect(probe);

        Assert.AreEqual("xterm-256color", snap.TerminalName);
        Assert.AreEqual(TerminalColorLevel.Palette256, snap.ColorLevel);
        Assert.AreEqual(TerminalCapabilitySupport.Supported, snap.AlternateScreen);
        Assert.AreEqual(TerminalCapabilitySupport.Limited, snap.TaskbarProgress);
    }

    [TestMethod]
    public void Detect_OptOutAndNoColorFlags_AreReflectedInSnapshotAndFormatting()
    {
        var probe = new TerminalEnvironmentProbe(
            GetEnv: Env(
                ("WT_SESSION", "abc-123"),
                ("NO_COLOR", "1"),
                ("SUPERDOWNLOAD_NO_TASKBAR_PROGRESS", "1")),
            IsWindows: true,
            WindowsBuild: 26100,
            IsInputRedirected: false,
            IsOutputRedirected: false,
            WindowWidth: 120,
            WindowHeight: 30,
            OutputEncodingName: "utf-8",
            OutputCodePage: 65001,
            IsVtEnabled: true,
            IsTaskbarProgressEnabled: false);

        TerminalCapabilitiesSnapshot snap = TerminalCapabilitiesProvider.Detect(probe);

        Assert.IsTrue(snap.NoColorRequested);
        Assert.IsTrue(snap.TaskbarProgressOptedOut);
        Assert.AreEqual(TerminalCapabilitySupport.Unsupported, snap.TaskbarProgress);

        ConsoleStrings zh = ConsoleStrings.FromLanguage("zh-cn");
        StringAssert.Contains(AboutInfoProvider.FormatColorSummary(snap, zh), "(NO_COLOR)");
        var badges = AboutInfoProvider.BuildCapabilityBadges(snap, zh);
        Assert.IsTrue(badges.Any(b => b.Label == zh.AboutTerminalCapTaskbarDisabled && b.Support == TerminalCapabilitySupport.Unsupported));
    }

    [TestMethod]
    public void Detect_RedirectedStreams_ReportsNonInteractiveAndDisabledCapabilities()
    {
        var probe = new TerminalEnvironmentProbe(
            GetEnv: Env(),
            IsWindows: false,
            WindowsBuild: 0,
            IsInputRedirected: true,
            IsOutputRedirected: true,
            WindowWidth: 0,
            WindowHeight: 0,
            OutputEncodingName: "utf-8",
            OutputCodePage: 65001,
            IsVtEnabled: false,
            IsTaskbarProgressEnabled: false);

        TerminalCapabilitiesSnapshot snap = TerminalCapabilitiesProvider.Detect(probe);

        Assert.IsFalse(snap.IsInteractive);
        Assert.AreEqual(TerminalColorLevel.None, snap.ColorLevel);
        Assert.AreEqual(TerminalCapabilitySupport.Unsupported, snap.AlternateScreen);
        Assert.AreEqual(TerminalCapabilitySupport.Unsupported, snap.TaskbarProgress);
        Assert.AreEqual(TerminalCapabilitySupport.Unsupported, snap.MouseInput);

        ConsoleStrings en = ConsoleStrings.FromLanguage("en-us");
        string summary = AboutInfoProvider.FormatTerminalSummary(snap, en);
        StringAssert.Contains(summary, en.AboutTerminalRedirected);
    }

    [TestMethod]
    public void FormatDiagnosticReport_IncludesTerminalCapabilitiesSection()
    {
        AboutInfoSnapshot info = AboutInfoProvider.Collect(AppContext.BaseDirectory);
        ConsoleStrings zh = ConsoleStrings.FromLanguage("zh-cn");

        string report = AboutInfoProvider.FormatDiagnosticReport(info, zh, includeTransitive: false);

        StringAssert.Contains(report, $"#### {zh.AboutSectionTerminal}");
        StringAssert.Contains(report, $"**{zh.AboutLabelTerminal}**");
        StringAssert.Contains(report, $"**{zh.AboutLabelColor}**");
        StringAssert.Contains(report, $"**{zh.AboutLabelFeatures}**");
        StringAssert.Contains(report, $"**{zh.AboutLabelEngine}**");
        StringAssert.Contains(report, "SwarmShift™");
        Assert.AreEqual($"v{SuperDownload.ConsoleApp.Configuration.ConsoleAppConfigurationData.Version}", info.Version);
    }

    [TestMethod]
    public void Detect_WindowsTerminalDefTermWithoutWtSession_ReportsWindowsTerminalAndFullTaskbarSupport()
    {
        var probe = new TerminalEnvironmentProbe(
            GetEnv: Env(),
            IsWindows: true,
            WindowsBuild: 26100,
            IsInputRedirected: false,
            IsOutputRedirected: false,
            WindowWidth: 120,
            WindowHeight: 30,
            OutputEncodingName: "utf-8",
            OutputCodePage: 65001,
            IsVtEnabled: true,
            IsTaskbarProgressEnabled: true,
            IsWindowsTerminalHost: true);

        TerminalCapabilitiesSnapshot snap = TerminalCapabilitiesProvider.Detect(probe);

        Assert.AreEqual("Windows Terminal", snap.TerminalName);
        Assert.AreEqual(TerminalColorLevel.TrueColor24Bit, snap.ColorLevel);
        Assert.AreEqual(TerminalCapabilitySupport.Supported, snap.TaskbarProgress);

        ConsoleStrings zh = ConsoleStrings.FromLanguage("zh-cn");
        var badges = AboutInfoProvider.BuildCapabilityBadges(snap, zh);
        Assert.IsTrue(badges.All(b => b.Support == TerminalCapabilitySupport.Supported && b.Reason == null));
    }

    [TestMethod]
    public void Detect_ExplicitTerminalEnv_TakesPrecedenceOverWindowsTerminalHostProbe()
    {
        var probe = new TerminalEnvironmentProbe(
            GetEnv: Env(("TERM_PROGRAM", "vscode")),
            IsWindows: true,
            WindowsBuild: 26100,
            IsInputRedirected: false,
            IsOutputRedirected: false,
            WindowWidth: 120,
            WindowHeight: 30,
            OutputEncodingName: "utf-8",
            OutputCodePage: 65001,
            IsVtEnabled: true,
            IsTaskbarProgressEnabled: true,
            IsWindowsTerminalHost: true);

        TerminalCapabilitiesSnapshot snap = TerminalCapabilitiesProvider.Detect(probe);

        Assert.AreEqual("VS Code Terminal", snap.TerminalName);
        Assert.AreEqual(TerminalCapabilitySupport.Limited, snap.TaskbarProgress);
    }

    [TestMethod]
    public void BuildCapabilityBadges_PopulatesReasonsForLimitedAndUnsupportedCapabilities()
    {
        var probe = new TerminalEnvironmentProbe(
            GetEnv: Env(),
            IsWindows: true,
            WindowsBuild: 14393,
            IsInputRedirected: false,
            IsOutputRedirected: false,
            WindowWidth: 80,
            WindowHeight: 25,
            OutputEncodingName: "gb2312",
            OutputCodePage: 936,
            IsVtEnabled: false,
            IsTaskbarProgressEnabled: true);

        TerminalCapabilitiesSnapshot snap = TerminalCapabilitiesProvider.Detect(probe);
        ConsoleStrings zh = ConsoleStrings.FromLanguage("zh-cn");
        var badges = AboutInfoProvider.BuildCapabilityBadges(snap, zh);

        var nonSupported = badges.Where(b => b.Support != TerminalCapabilitySupport.Supported).ToList();
        Assert.IsTrue(nonSupported.Count >= 4);
        Assert.IsTrue(nonSupported.All(b => !string.IsNullOrWhiteSpace(b.Reason)));
        Assert.AreEqual(zh.AboutCapReasonVtUnavailable, badges.First(b => b.Label == zh.AboutTerminalCapAnsiVt).Reason);
        Assert.AreEqual(zh.AboutCapReasonRequiresVt, badges.First(b => b.Label == zh.AboutTerminalCapAltScreen).Reason);
        Assert.AreEqual(zh.AboutCapReasonRequiresVt, badges.First(b => b.Label == zh.AboutTerminalCapTaskbarProgress).Reason);
        StringAssert.Contains(badges.First(b => b.Label == zh.AboutTerminalCapUnicode).Reason!, "GB2312");
    }

    [TestMethod]
    public void BuildCapabilityBadges_TaskbarDisabledByConfigAndLimited_ReportsExactReasons()
    {
        ConsoleStrings en = ConsoleStrings.FromLanguage("en-us");

        var configDisabledProbe = new TerminalEnvironmentProbe(
            GetEnv: Env(("WT_SESSION", "abc-123")),
            IsWindows: true,
            WindowsBuild: 26100,
            IsInputRedirected: false,
            IsOutputRedirected: false,
            WindowWidth: 120,
            WindowHeight: 30,
            OutputEncodingName: "utf-8",
            OutputCodePage: 65001,
            IsVtEnabled: true,
            IsTaskbarProgressEnabled: false);

        var disabledBadges = AboutInfoProvider.BuildCapabilityBadges(
            TerminalCapabilitiesProvider.Detect(configDisabledProbe), en);
        Assert.AreEqual(
            en.AboutCapReasonTaskbarDisabledByConfig,
            disabledBadges.First(b => b.Label == en.AboutTerminalCapTaskbarProgress).Reason);

        var limitedProbe = new TerminalEnvironmentProbe(
            GetEnv: Env(),
            IsWindows: true,
            WindowsBuild: 26100,
            IsInputRedirected: false,
            IsOutputRedirected: false,
            WindowWidth: 120,
            WindowHeight: 30,
            OutputEncodingName: "utf-8",
            OutputCodePage: 65001,
            IsVtEnabled: true,
            IsTaskbarProgressEnabled: true);

        var limitedBadges = AboutInfoProvider.BuildCapabilityBadges(
            TerminalCapabilitiesProvider.Detect(limitedProbe), en);
        Assert.AreEqual(
            en.AboutCapReasonTaskbarLimited,
            limitedBadges.First(b => b.Label == en.AboutTerminalCapTaskbarProgress).Reason);
    }
}
