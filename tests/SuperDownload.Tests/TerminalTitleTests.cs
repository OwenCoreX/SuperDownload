using System;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.ConsoleApp.Configuration;
using SuperDownload.ConsoleApp.UI;

namespace SuperDownload.Tests;

[TestClass]
public sealed class TerminalTitleTests
{
    [TestMethod]
    public void Sanitize_StripsControlCharactersAndCollapsesWhitespace()
    {
        string raw = "  \x1b]0;evil\x07  file\r\nname\t\t(1).zip  ";
        string cleaned = TerminalTitle.Sanitize(raw);

        Assert.AreEqual("]0;evil file name (1).zip", cleaned);
        Assert.IsFalse(cleaned.Contains('\x1b'));
        Assert.IsFalse(cleaned.Contains('\x07'));
        Assert.IsFalse(cleaned.Contains('\r'));
        Assert.IsFalse(cleaned.Contains('\n'));
    }

    [TestMethod]
    public void Sanitize_TruncatesLongTextWithEllipsis()
    {
        string cleaned = TerminalTitle.Sanitize("abcdefghijklmnopqrstuvwxyz", maxLength: 10);

        Assert.AreEqual(10, cleaned.Length);
        Assert.IsTrue(cleaned.EndsWith('…'));
    }

    [TestMethod]
    public void TruncateFileName_PreservesExtensionForLongNames()
    {
        string longName = "very-long-archive-name-with-many-segments-2026-release.tar.gz";
        string truncated = TerminalTitle.TruncateFileName(longName, maxLength: 24);

        Assert.IsTrue(truncated.Length <= 24, truncated);
        Assert.IsTrue(truncated.EndsWith(".gz", StringComparison.Ordinal));
        Assert.IsTrue(truncated.Contains('…'));
    }

    [TestMethod]
    public void FormatAppTitle_FormatsDefaultAndSectionTitles()
    {
        Assert.AreEqual("SuperDownload", TerminalTitle.FormatAppTitle());
        Assert.AreEqual("Settings - SuperDownload", TerminalTitle.FormatAppTitle("Settings"));
        Assert.AreEqual("设置 - SuperDownload", TerminalTitle.FormatAppTitle("设置"));
    }

    [TestMethod]
    public void FormatDownloadProgressTitle_KnownTotal_IncludesPercentSpeedAndFileName()
    {
        string title = TerminalTitle.FormatDownloadProgressTitle(
            percent: 42.7,
            totalBytes: 1024 * 1024 * 100,
            bytesPerSecond: 10 * 1024 * 1024,
            fileName: "ubuntu.iso",
            isPaused: false,
            pausedLabel: "Paused");

        Assert.IsTrue(title.StartsWith("42% · ", StringComparison.Ordinal), title);
        Assert.IsTrue(title.Contains("ubuntu.iso", StringComparison.Ordinal), title);
        Assert.IsTrue(title.EndsWith(" - SuperDownload", StringComparison.Ordinal), title);
    }

    [TestMethod]
    public void FormatDownloadProgressTitle_UnknownTotal_OmitsPercent()
    {
        string title = TerminalTitle.FormatDownloadProgressTitle(
            percent: 0,
            totalBytes: 0,
            bytesPerSecond: 2 * 1024 * 1024,
            fileName: "stream.bin",
            isPaused: false,
            pausedLabel: "Paused");

        Assert.IsFalse(title.Contains('%'), title);
        Assert.IsTrue(title.Contains("stream.bin", StringComparison.Ordinal), title);
        Assert.IsTrue(title.EndsWith(" - SuperDownload", StringComparison.Ordinal), title);
    }

    [TestMethod]
    public void FormatDownloadProgressTitle_Paused_ShowsPausedTag()
    {
        string title = TerminalTitle.FormatDownloadProgressTitle(
            percent: 65.2,
            totalBytes: 10_000,
            bytesPerSecond: 0,
            fileName: "archive.zip",
            isPaused: true,
            pausedLabel: "已暂停");

        Assert.AreEqual("[已暂停] 65% · archive.zip - SuperDownload", title);
    }

    [TestMethod]
    public void FormatDownloadStateTitle_WithAndWithoutPercent()
    {
        Assert.AreEqual(
            "校验中 78% · movie.mkv - SuperDownload",
            TerminalTitle.FormatDownloadStateTitle("校验中", "movie.mkv", 78.9));

        Assert.AreEqual(
            "已完成 · movie.mkv - SuperDownload",
            TerminalTitle.FormatDownloadStateTitle("已完成", "movie.mkv"));
    }

    [TestMethod]
    public void Settings_EnableTerminalTitle_DefaultsTrueAndRoundTripsThroughJsonc()
    {
        var original = new ConsoleAppSettings();
        Assert.IsTrue(original.EnableTerminalTitle);

        original.EnableTerminalTitle = false;
        ConsoleAppSettings cloned = original.Clone();
        Assert.IsFalse(cloned.EnableTerminalTitle);

        string tempDir = Path.Combine(Path.GetTempPath(), $"sd-title-test-{Guid.NewGuid():N}");
        try
        {
            string configPath = ConsoleSettingsManager.GetConfigFilePath(tempDir);
            ConsoleSettingsManager.Save(original, configPath);

            SettingsLoadResult loaded = ConsoleSettingsManager.LoadOrCreate(tempDir);
            Assert.IsFalse(loaded.WasCreated);
            Assert.IsNull(loaded.WarningMessage);
            Assert.IsFalse(loaded.Settings.EnableTerminalTitle);
        }
        finally
        {
            TerminalTitle.SetEnabled(true);
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
