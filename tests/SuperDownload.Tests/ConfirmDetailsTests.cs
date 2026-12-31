using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.ConsoleApp.UI;
using SuperDownload.Core.Models;

namespace SuperDownload.Tests;

[TestClass]
public sealed class ConfirmDetailsTests
{
    private static readonly ConsoleStrings ZhCn = ConsoleStrings.FromLanguage("zh-cn");
    private static readonly ConsoleStrings ZhTw = ConsoleStrings.FromLanguage("zh-tw");
    private static readonly ConsoleStrings EnUs = ConsoleStrings.FromLanguage("en-us");

    private static string Flatten(IReadOnlyList<ColoredSegment> line) =>
        string.Concat(line.Select(s => s.Text));

    [TestMethod]
    public void FormatRemoteIpValue_DoesNotDoubleWrapParentheses()
    {
        Assert.AreEqual(
            "36.150.13.29 (Nanjing, Jiangsu, China)",
            ConfirmScreen.FormatRemoteIpValue("36.150.13.29", "(Nanjing, Jiangsu, China)"));

        Assert.AreEqual(
            "36.150.13.29 (Nanjing, Jiangsu, China)",
            ConfirmScreen.FormatRemoteIpValue("36.150.13.29", "((Nanjing, Jiangsu, China))"));

        Assert.AreEqual(
            "36.150.13.29 (Nanjing, Jiangsu, China)",
            ConfirmScreen.FormatRemoteIpValue("36.150.13.29", "Nanjing, Jiangsu, China"));

        Assert.AreEqual(
            "36.150.13.29",
            ConfirmScreen.FormatRemoteIpValue("36.150.13.29", null));

        Assert.AreEqual(
            "Tokyo, Japan",
            ConfirmScreen.FormatRemoteIpValue(null, "(Tokyo, Japan)"));
    }

    [TestMethod]
    public void BuildDetailsContentLines_OverviewFieldsHaveConsistentIndentAndLocalizedRemoteIp()
    {
        var probe = new HttpHeadRequestItem
        {
            Url = "https://example.com/file.iso",
            FinalUrl = "https://cdn.example.com/file.iso",
            HttpStatusLine = "HTTP/1.1 200 OK",
            HttpStatusCode = HttpStatusCode.OK,
            RemoteIp = "36.150.13.29",
            ServerLocation = "(Nanjing, Jiangsu, China)",
            ResponseHeaders =
            [
                new KeyValuePair<string, IReadOnlyList<string>>("Server", ["Kestrel"])
            ]
        };

        List<IReadOnlyList<ColoredSegment>> lines = ConfirmScreen.BuildDetailsContentLines(probe, ZhCn, 80);
        List<string> textLines = lines.Select(Flatten).ToList();

        string statusLine = textLines.Single(l => l.Contains("HTTP/1.1 200 OK"));
        string urlLine = textLines.Single(l => l.Contains("最终 URL"));
        string ipLine = textLines.Single(l => l.Contains("36.150.13.29"));

        Assert.IsTrue(statusLine.StartsWith("  ", StringComparison.Ordinal), "Status line should have 2-space indent.");
        Assert.IsTrue(urlLine.StartsWith("  ", StringComparison.Ordinal), "Final URL line should have 2-space indent.");
        Assert.IsTrue(ipLine.StartsWith("  ", StringComparison.Ordinal), "Remote IP line should have 2-space indent.");
        Assert.IsTrue(ipLine.Contains("远端 IP"), "Remote IP label should be localized in zh-cn.");
        Assert.IsFalse(ipLine.Contains("(("), "Remote IP location must not have double parentheses.");
    }

    [TestMethod]
    public void BuildDetailsContentLines_NarrowWidthNeverOverflowsLineBudget()
    {
        var probe = new HttpHeadRequestItem
        {
            Url = "https://example.com/a/very/long/path/to/archive.tar.gz?token=abcdef1234567890",
            HttpStatusLine = "HTTP/1.1 200 OK",
            HttpStatusCode = HttpStatusCode.OK,
            ResponseHeaders =
            [
                new KeyValuePair<string, IReadOnlyList<string>>(
                    "Access-Control-Expose-Headers",
                    ["X-Custom-Header-One, X-Custom-Header-Two, Content-Disposition"]),
                new KeyValuePair<string, IReadOnlyList<string>>(
                    "X-Cache-Status",
                    ["MISS from KS-CLOUD-GZ-CT-61-24, HIT from KS-CLOUD-CS-MP-17-26, HIT from KS-CLOUD-HA-CM-011-05-L"])
            ]
        };

        const int width = 44;
        List<IReadOnlyList<ColoredSegment>> lines = ConfirmScreen.BuildDetailsContentLines(probe, EnUs, width);

        foreach (IReadOnlyList<ColoredSegment> line in lines)
        {
            string flat = Flatten(line);
            int cols = TextWidth.Measure(flat);
            Assert.IsTrue(cols <= width, $"Line exceeded width {width} (actual {cols}): \"{flat}\"");
        }
    }

    [TestMethod]
    public void BuildDetailsContentLines_SanitizesAnsiEscapeSequencesAndControlChars()
    {
        string sanitized = ConfirmScreen.SanitizeHeaderText("Kestrel\x1b[31mINJECTED\x1b[0m\tOK\r\nNext");
        Assert.AreEqual("KestrelINJECTED OK  Next", sanitized);
    }

    [TestMethod]
    public void BuildDetailsContentLines_SetCookieHeadersAreRenderedAndCopiedOnSeparateLines()
    {
        var probe = new HttpHeadRequestItem
        {
            HttpStatusLine = "HTTP/1.1 200 OK",
            HttpStatusCode = HttpStatusCode.OK,
            ResponseHeaders =
            [
                new KeyValuePair<string, IReadOnlyList<string>>(
                    "Set-Cookie",
                    ["a=1; Expires=Wed, 21 Oct 2026 07:28:00 GMT", "b=2; Path=/"])
            ]
        };

        List<string> textLines = ConfirmScreen.BuildDetailsContentLines(probe, EnUs, 100).Select(Flatten).ToList();
        Assert.AreEqual(2, textLines.Count(l => l.TrimStart().StartsWith("Set-Cookie:", StringComparison.Ordinal)));

        string copied = ConfirmScreen.BuildDetailsCopyText(probe);
        string[] copiedLines = copied.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.AreEqual(2, copiedLines.Count(l => l.TrimEnd('\r').StartsWith("Set-Cookie:", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void BuildDetailsContentLines_RawHeadersFallbackDoesNotDuplicateStatusLine()
    {
        var probe = new HttpHeadRequestItem
        {
            HttpStatusLine = "HTTP/1.1 200 OK",
            HttpStatusCode = HttpStatusCode.OK,
            HttpHeadersString = "HTTP/1.1 200 OK\r\nServer: nginx\r\nContent-Length: 1024"
        };

        List<string> textLines = ConfirmScreen.BuildDetailsContentLines(probe, ZhCn, 80).Select(Flatten).ToList();
        Assert.AreEqual(1, textLines.Count(l => l.Contains("HTTP/1.1 200 OK")));
        Assert.IsTrue(textLines.Any(l => l.Contains("原始 HTTP 响应头")));
    }

    [TestMethod]
    public void TryParseHeaderAnnotation_ContentDispositionPreservesPlusAndDoesNotDoubleDecode()
    {
        string? starHint = ConfirmScreen.TryParseHeaderAnnotation(
            "Content-Disposition",
            "attachment; filename=\"C++_Guide.pdf\"; filename*=UTF-8''C%2B%2B_Guide%20v1%2B2.pdf",
            ZhCn);

        Assert.IsNotNull(starHint);
        StringAssert.Contains(starHint, "C++_Guide v1+2.pdf");

        string? plusHint = ConfirmScreen.TryParseHeaderAnnotation(
            "Content-Disposition",
            "attachment; filename=\"app-v1.0+build2.zip\"",
            EnUs);

        Assert.IsNotNull(plusHint);
        StringAssert.Contains(plusHint, "app-v1.0+build2.zip");

        string? inlineHint = ConfirmScreen.TryParseHeaderAnnotation("Content-Disposition", "inline", ZhCn);
        Assert.AreEqual("内联显示", inlineHint);

        string? cjkFallbackHint = ConfirmScreen.TryParseHeaderAnnotation(
            "Content-Disposition",
            "attachment; filename=中文安装包.zip",
            ZhCn);

        Assert.IsNotNull(cjkFallbackHint);
        StringAssert.Contains(cjkFallbackHint, "中文安装包.zip");
    }

    [TestMethod]
    public void TryParseHeaderAnnotation_RecognizesXCacheStatusMultiHopChain()
    {
        string? hint = ConfirmScreen.TryParseHeaderAnnotation(
            "X-Cache-Status",
            "MISS from KS-CLOUD-GZ-CT-61-24, HIT from KS-CLOUD-CS-MP-17-26, HIT from KS-CLOUD-HA-CM-011-05-L",
            ZhCn);

        Assert.IsNotNull(hint);
        StringAssert.Contains(hint, "3 跳");
        StringAssert.Contains(hint, "2 命中");
        StringAssert.Contains(hint, "1 未命中");
        StringAssert.Contains(hint, "边缘命中");
    }

    [TestMethod]
    public void FormatDurationCompact_DoesNotOverflowAndIncludesMinutesForDays()
    {
        Assert.AreEqual("2 天 22 小时 52 分钟", ConfirmScreen.FormatDurationCompact(255177, ZhCn));
        Assert.AreEqual("2d 22h 52m", ConfirmScreen.FormatDurationCompact(255177, EnUs));
        Assert.AreEqual("2 天 22 小時 52 分鐘", ConfirmScreen.FormatDurationCompact(255177, ZhTw));

        // Huge max-age must not throw OverflowException.
        string huge = ConfirmScreen.FormatDurationCompact(long.MaxValue, EnUs);
        Assert.IsFalse(string.IsNullOrWhiteSpace(huge));
    }

    [TestMethod]
    public void TryParseHeaderAnnotation_CacheControlAndExpiresEdgeCases()
    {
        string? cc = ConfirmScreen.TryParseHeaderAnnotation(
            "Cache-Control",
            "public, max-age=\"3600\", s-maxage=86400, must-revalidate",
            EnUs);

        Assert.IsNotNull(cc);
        StringAssert.Contains(cc, "shared-cacheable");
        StringAssert.Contains(cc, "cache TTL 1h 0m");
        StringAssert.Contains(cc, "shared/CDN TTL 1d 0h");
        StringAssert.Contains(cc, "must revalidate when stale");

        string? expiredZero = ConfirmScreen.TryParseHeaderAnnotation("Expires", "0", ZhCn);
        Assert.AreEqual("已立即过期（不缓存）", expiredZero);
    }

    [TestMethod]
    public void HtopBarLayout_SeparatesAdjacentItemsWithTrailingSpace()
    {
        HtopItem[] items =
        [
            new("C", "复制", "details_copy", Enabled: true),
            new("Esc", "返回", "details_back", Enabled: true)
        ];

        IReadOnlyList<IReadOnlyList<ColoredSegment>> rows = HtopBar.Layout(items, 40, out IReadOnlyList<HtopHitbox> hitboxes);

        Assert.AreEqual(1, rows.Count);
        string flat = Flatten(rows[0]);
        Assert.IsTrue(flat.StartsWith("C 复制 Esc 返回", StringComparison.Ordinal), $"Unexpected bar text: \"{flat}\"");
        Assert.AreEqual(40, TextWidth.Measure(flat), "Single-row bar should extend last item to full width.");
        Assert.AreEqual(2, hitboxes.Count);
        Assert.AreEqual(hitboxes[0].EndColExclusive, hitboxes[1].StartCol);
    }

    [TestMethod]
    public void HtopBarLayout_MultiRowWrappedBar_DoesNotStretchLastItemOnSecondRow()
    {
        HtopItem[] items =
        [
            new("Enter", "开始", "start", Enabled: true),
            new("F2", "重命名", "rename", Enabled: true),
            new("F3", "代理", "proxy", Enabled: true),
            new("Esc", "取消", "cancel", Enabled: true)
        ];

        // Width 30 forces "Esc 取消" onto row 1.
        IReadOnlyList<IReadOnlyList<ColoredSegment>> rows = HtopBar.Layout(items, 30, out IReadOnlyList<HtopHitbox> hitboxes);

        Assert.AreEqual(2, rows.Count);
        string secondRow = Flatten(rows[1]);
        Assert.AreEqual("Esc 取消 ", secondRow);
        Assert.IsTrue(TextWidth.Measure(secondRow) < 30, "Wrapped row should not stretch last item to full width.");

        HtopHitbox lastHitbox = hitboxes[^1];
        Assert.AreEqual(1, lastHitbox.RowOffset);
        Assert.AreEqual(0, lastHitbox.StartCol);
        Assert.AreEqual(TextWidth.Measure("Esc 取消 "), lastHitbox.EndColExclusive);
    }

    [TestMethod]
    public void FormatStrategyDisplay_AutoAndManual_FormatsSwarmShiftTrilingually()
    {
        TimeSpan duration = TimeSpan.FromSeconds(83); // 1m23s

        // Auto with duration (downloading screen)
        Assert.AreEqual("SwarmShift 自动 (激进, Aggressive | 1m23s)", ZhCn.FormatStrategyDisplay(isAuto: true, "aggressive", duration));
        Assert.AreEqual("SwarmShift 自動 (激進, Aggressive | 1m23s)", ZhTw.FormatStrategyDisplay(isAuto: true, "aggressive", duration));
        Assert.AreEqual("SwarmShift Auto (Aggressive | 1m23s)", EnUs.FormatStrategyDisplay(isAuto: true, "aggressive", duration));

        // Auto without duration (confirm screen)
        Assert.AreEqual("SwarmShift 自动 (激进, Aggressive)", ZhCn.FormatStrategyDisplay(isAuto: true, "aggressive"));
        Assert.AreEqual("SwarmShift Auto (Aggressive)", EnUs.FormatStrategyDisplay(isAuto: true, "aggressive"));

        // Manual with thread range
        Assert.AreEqual("SwarmShift 手动 (激进, Aggressive | 12~16 线程)", ZhCn.FormatStrategyDisplay(isAuto: false, "aggressive", configuredWorkers: 12, maxWorkers: 16));
        Assert.AreEqual("SwarmShift 手動 (激進, Aggressive | 12~16 執行緒)", ZhTw.FormatStrategyDisplay(isAuto: false, "aggressive", configuredWorkers: 12, maxWorkers: 16));
        Assert.AreEqual("SwarmShift Manual (Aggressive | 12-16 threads)", EnUs.FormatStrategyDisplay(isAuto: false, "aggressive", configuredWorkers: 12, maxWorkers: 16));

        // Manual with fixed thread count (e.g. Custom)
        Assert.AreEqual("SwarmShift 手动 (自定义, Custom | 8 线程)", ZhCn.FormatStrategyDisplay(isAuto: false, "custom", configuredWorkers: 8, maxWorkers: 8));
        Assert.AreEqual("SwarmShift Manual (Custom | 8 threads)", EnUs.FormatStrategyDisplay(isAuto: false, "custom", configuredWorkers: 8, maxWorkers: 8));
    }

    [TestMethod]
    public void FormatCompactStrategyDuration_HandlesSecondsMinutesAndHours()
    {
        Assert.AreEqual("0s", ConsoleStrings.FormatCompactStrategyDuration(TimeSpan.FromSeconds(-5)));
        Assert.AreEqual("0s", ConsoleStrings.FormatCompactStrategyDuration(TimeSpan.Zero));
        Assert.AreEqual("42s", ConsoleStrings.FormatCompactStrategyDuration(TimeSpan.FromSeconds(42.9)));
        Assert.AreEqual("1m23s", ConsoleStrings.FormatCompactStrategyDuration(TimeSpan.FromSeconds(83)));
        Assert.AreEqual("1h05m", ConsoleStrings.FormatCompactStrategyDuration(TimeSpan.FromMinutes(65)));
    }
}
