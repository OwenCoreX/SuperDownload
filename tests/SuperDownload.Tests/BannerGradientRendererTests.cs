using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.ConsoleApp.UI;

namespace SuperDownload.Tests;

[TestClass]
public sealed class BannerGradientRendererTests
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
    [DataRow(0.0, 1.0, 0.5, (byte)255, (byte)0, (byte)0)]
    [DataRow(120.0, 1.0, 0.5, (byte)0, (byte)255, (byte)0)]
    [DataRow(240.0, 1.0, 0.5, (byte)0, (byte)0, (byte)255)]
    [DataRow(180.0, 1.0, 0.5, (byte)0, (byte)255, (byte)255)]
    [DataRow(300.0, 1.0, 0.5, (byte)255, (byte)0, (byte)255)]
    [DataRow(60.0, 1.0, 0.5, (byte)255, (byte)255, (byte)0)]
    [DataRow(360.0, 1.0, 0.5, (byte)255, (byte)0, (byte)0)]
    [DataRow(-120.0, 1.0, 0.5, (byte)0, (byte)0, (byte)255)]
    [DataRow(0.0, 0.0, 0.0, (byte)0, (byte)0, (byte)0)]
    [DataRow(0.0, 0.0, 1.0, (byte)255, (byte)255, (byte)255)]
    [DataRow(180.0, 0.0, 0.5, (byte)128, (byte)128, (byte)128)]
    public void HslToRgb_KnownColors_ConvertAccurately(
        double hue,
        double saturation,
        double lightness,
        byte expectedR,
        byte expectedG,
        byte expectedB)
    {
        Rgb actual = BannerGradientRenderer.HslToRgb(hue, saturation, lightness);

        Assert.AreEqual(new Rgb(expectedR, expectedG, expectedB), actual);
    }

    [TestMethod]
    public void HslToRgb_SweepAndOutOfRangeInputs_AlwaysProduceValidByteRange()
    {
        double[] hues = [-720.5, -180.0, -0.0001, 0.0, 45.0, 137.5, 299.9, 360.0, 540.0, 1080.0];
        double[] sats = [-0.5, 0.0, 0.5, 0.88, 1.0, 1.5];
        double[] lights = [-0.2, 0.0, 0.63, 1.0, 1.4];

        foreach (double h in hues)
        {
            foreach (double s in sats)
            {
                foreach (double l in lights)
                {
                    Rgb rgb = BannerGradientRenderer.HslToRgb(h, s, l);
                    Assert.IsTrue(rgb.R <= 255 && rgb.G <= 255 && rgb.B <= 255);
                }
            }
        }
    }

    [TestMethod]
    public void InterpolateHsl_BoundariesAndClamping_MatchStartAndEndHues()
    {
        var palette = new BannerGradientPalette(StartHue: 300.0, HueOffset: 120.0, Saturation: 0.90, Lightness: 0.62);

        Rgb atStart = BannerGradientRenderer.InterpolateHsl(palette, 0.0);
        Rgb belowZero = BannerGradientRenderer.InterpolateHsl(palette, -0.5);
        Rgb atEnd = BannerGradientRenderer.InterpolateHsl(palette, 1.0);
        Rgb aboveOne = BannerGradientRenderer.InterpolateHsl(palette, 1.75);

        Assert.AreEqual(BannerGradientRenderer.HslToRgb(300.0, 0.90, 0.62), atStart);
        Assert.AreEqual(atStart, belowZero);
        Assert.AreEqual(BannerGradientRenderer.HslToRgb(60.0, 0.90, 0.62), atEnd);
        Assert.AreEqual(atEnd, aboveOne);
    }

    [TestMethod]
    public void InterpolateHsl_NegativeHueOffset_WrapsSmoothlyWithoutGrayMidpoint()
    {
        var palette = new BannerGradientPalette(StartHue: 30.0, HueOffset: -160.0, Saturation: 0.90, Lightness: 0.64);

        Rgb atStart = BannerGradientRenderer.InterpolateHsl(palette, 0.0);
        Rgb atMid = BannerGradientRenderer.InterpolateHsl(palette, 0.5);
        Rgb atEnd = BannerGradientRenderer.InterpolateHsl(palette, 1.0);

        Assert.AreEqual(BannerGradientRenderer.HslToRgb(30.0, 0.90, 0.64), atStart);
        Assert.AreEqual(BannerGradientRenderer.HslToRgb(310.0, 0.90, 0.64), atMid);
        Assert.AreEqual(BannerGradientRenderer.HslToRgb(230.0, 0.90, 0.64), atEnd);

        // HSL interpolation must keep midpoint chroma vivid rather than collapsing toward gray.
        int chroma = Math.Max(atMid.R, Math.Max(atMid.G, atMid.B)) - Math.Min(atMid.R, Math.Min(atMid.G, atMid.B));
        Assert.IsTrue(chroma > 100, $"Expected vivid midpoint color, got {atMid}.");
    }

    [TestMethod]
    public void CreateRandomPalette_StaysWithinConfiguredHighQualityRanges()
    {
        var rng = new Random(42);
        bool sawPositiveOffset = false;
        bool sawNegativeOffset = false;

        for (int i = 0; i < 200; i++)
        {
            BannerGradientPalette palette = BannerGradientPalette.CreateRandom(rng);

            Assert.IsTrue(palette.StartHue is >= 0.0 and < 360.0, $"StartHue out of range: {palette.StartHue}");
            double absOffset = Math.Abs(palette.HueOffset);
            Assert.IsTrue(
                absOffset >= BannerGradientPalette.MinHueOffsetDegrees &&
                absOffset <= BannerGradientPalette.MaxHueOffsetDegrees,
                $"|HueOffset| out of range: {palette.HueOffset}");
            Assert.IsTrue(
                palette.Saturation >= BannerGradientPalette.MinSaturation &&
                palette.Saturation <= BannerGradientPalette.MaxSaturation,
                $"Saturation out of range: {palette.Saturation}");
            Assert.IsTrue(
                palette.Lightness >= BannerGradientPalette.MinLightness &&
                palette.Lightness <= BannerGradientPalette.MaxLightness,
                $"Lightness out of range: {palette.Lightness}");

            if (palette.HueOffset > 0) sawPositiveOffset = true;
            if (palette.HueOffset < 0) sawNegativeOffset = true;
        }

        Assert.IsTrue(sawPositiveOffset, "Expected at least one positive hue offset.");
        Assert.IsTrue(sawNegativeOffset, "Expected at least one negative hue offset.");
    }

    [TestMethod]
    public void CalculateDiagonalProgress_MatchesSlantedFormulaAndBounds()
    {
        double topLeft = BannerGradientRenderer.CalculateDiagonalProgress(row: 0, col: 0, maxWidth: 80, lineCount: 6);
        double rightShift = BannerGradientRenderer.CalculateDiagonalProgress(row: 0, col: 10, maxWidth: 80, lineCount: 6);
        double downShift = BannerGradientRenderer.CalculateDiagonalProgress(row: 4, col: 0, maxWidth: 80, lineCount: 6);
        double bottomRight = BannerGradientRenderer.CalculateDiagonalProgress(row: 5, col: 79, maxWidth: 80, lineCount: 6);

        Assert.AreEqual(0.0, topLeft, 1e-9);
        Assert.AreEqual(rightShift, downShift, 1e-9); // col=10 == row=4 * 2.5
        Assert.IsTrue(rightShift > topLeft);
        Assert.IsTrue(bottomRight <= 1.0);
        Assert.IsTrue(bottomRight > 0.9);
    }

    [TestMethod]
    public void RenderAnsiBanner_SkipsSpacesResetsEachLineAndRespectsMaxColumns()
    {
        string[] lines = [" A B", "C D "];
        var palette = new BannerGradientPalette(StartHue: 180.0, HueOffset: 100.0, Saturation: 0.90, Lightness: 0.62);

        string rendered = BannerGradientRenderer.RenderAnsiBanner(lines, palette, maxColumns: 3, newLine: "\n");
        string[] outputLines = rendered.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.AreEqual(2, outputLines.Length);
        Assert.IsTrue(outputLines[0].StartsWith(" \x1b[38;2;", StringComparison.Ordinal));
        Assert.IsTrue(outputLines[0].Contains(" \x1b[0m", StringComparison.Ordinal)); // trailing space before reset is uncolored
        Assert.IsTrue(outputLines[0].EndsWith("\x1b[0m", StringComparison.Ordinal));
        Assert.IsTrue(outputLines[1].StartsWith("\x1b[38;2;", StringComparison.Ordinal));
        Assert.IsTrue(outputLines[1].EndsWith("\x1b[0m", StringComparison.Ordinal));
        Assert.IsFalse(outputLines[0].Contains('B')); // truncated by maxColumns: 3
    }

    [TestMethod]
    public void RenderPlainBanner_EmitsNoAnsiEscapes()
    {
        string[] lines = ["  ___ ", " / _ \\"];
        string plain = BannerGradientRenderer.RenderPlainBanner(lines, maxColumns: 5, newLine: "\n");

        Assert.IsFalse(plain.Contains('\x1b'));
        Assert.AreEqual("  ___\n / _ \n", plain);
    }

    [TestMethod]
    public void CanUseAnsiColor_RespectsRedirectionVtNoColorAndDumbTerm()
    {
        Assert.IsTrue(BannerGradientRenderer.CanUseAnsiColor(false, true, Env()));
        Assert.IsFalse(BannerGradientRenderer.CanUseAnsiColor(true, true, Env()));
        Assert.IsFalse(BannerGradientRenderer.CanUseAnsiColor(false, false, Env()));
        Assert.IsFalse(BannerGradientRenderer.CanUseAnsiColor(false, true, Env(("NO_COLOR", "1"))));
        Assert.IsFalse(BannerGradientRenderer.CanUseAnsiColor(false, true, Env(("TERM", "dumb"))));
    }

    [TestMethod]
    public void FormatHex_AlwaysOutputsUppercaseRgbHex()
    {
        Assert.AreEqual("#0ABCFF", BannerGradientRenderer.FormatHex(new Rgb(0x0A, 0xBC, 0xFF)));
        Assert.AreEqual("#000000", BannerGradientRenderer.FormatHex(new Rgb(0, 0, 0)));
        Assert.AreEqual("#ABCDEF", BannerGradientRenderer.FormatHex(new Rgb(0xAB, 0xCD, 0xEF)));
    }

    [TestMethod]
    public void GetHueColorName_Provides180UniqueNamesPerLanguageAndWrapsSafely()
    {
        ConsoleStrings enUs = ConsoleStrings.FromLanguage("en-us");
        ConsoleStrings zhCn = ConsoleStrings.FromLanguage("zh-cn");
        ConsoleStrings zhTw = ConsoleStrings.FromLanguage("zh-tw");

        var enNames = new HashSet<string>(StringComparer.Ordinal);
        var zhCnNames = new HashSet<string>(StringComparer.Ordinal);
        var zhTwNames = new HashSet<string>(StringComparer.Ordinal);

        double step = 360.0 / BannerGradientRenderer.NamedHueCount;
        for (int i = 0; i < BannerGradientRenderer.NamedHueCount; i++)
        {
            double hue = i * step + step * 0.5;
            string en = BannerGradientRenderer.GetHueColorName(hue, enUs);
            string cn = BannerGradientRenderer.GetHueColorName(hue, zhCn);
            string tw = BannerGradientRenderer.GetHueColorName(hue, zhTw);

            Assert.IsFalse(string.IsNullOrWhiteSpace(en));
            Assert.IsFalse(string.IsNullOrWhiteSpace(cn));
            Assert.IsFalse(string.IsNullOrWhiteSpace(tw));

            Assert.IsTrue(enNames.Add(en), $"Duplicate English hue name at index {i}: {en}");
            Assert.IsTrue(zhCnNames.Add(cn), $"Duplicate zh-cn hue name at index {i}: {cn}");
            Assert.IsTrue(zhTwNames.Add(tw), $"Duplicate zh-tw hue name at index {i}: {tw}");
        }

        Assert.AreEqual(180, enNames.Count);
        Assert.AreEqual(180, zhCnNames.Count);
        Assert.AreEqual(180, zhTwNames.Count);

        // Verify corrected EN <-> ZH semantic pairings.
        Assert.AreEqual("Glacier Cyan", BannerGradientRenderer.GetHueColorName(187.0, enUs));
        Assert.AreEqual("冰川青", BannerGradientRenderer.GetHueColorName(187.0, zhCn));
        Assert.AreEqual("Aurora Cyan", BannerGradientRenderer.GetHueColorName(193.0, enUs));
        Assert.AreEqual("极光青", BannerGradientRenderer.GetHueColorName(193.0, zhCn));

        // Wrap-around boundaries must map identically to [0, 360).
        Assert.AreEqual(
            BannerGradientRenderer.GetHueColorName(0.0, zhCn),
            BannerGradientRenderer.GetHueColorName(360.0, zhCn));
        Assert.AreEqual(
            BannerGradientRenderer.GetHueColorName(359.99, zhCn),
            BannerGradientRenderer.GetHueColorName(-0.01, zhCn));
    }

    [TestMethod]
    public void FormatColorLabel_UsesLocalizedNameAndUppercaseHex()
    {
        ConsoleStrings zhCn = ConsoleStrings.FromLanguage("zh-cn");
        ConsoleStrings zhTw = ConsoleStrings.FromLanguage("zh-tw");
        ConsoleStrings enUs = ConsoleStrings.FromLanguage("en-us");
        var rgb = new Rgb(0x38, 0xBD, 0xF8);

        Assert.AreEqual("天蓝色(#38BDF8)", BannerGradientRenderer.FormatColorLabel(210.0, rgb, zhCn));
        Assert.AreEqual("天藍色(#38BDF8)", BannerGradientRenderer.FormatColorLabel(210.0, rgb, zhTw));
        Assert.AreEqual("Sky Blue(#38BDF8)", BannerGradientRenderer.FormatColorLabel(210.0, rgb, enUs));
    }

    [TestMethod]
    public void RenderAnsiColorEndpointsLine_AlignsLeftAndRightWithEndpointColors()
    {
        var palette = new BannerGradientPalette(StartHue: 210.0, HueOffset: -90.0, Saturation: 0.88, Lightness: 0.62);
        ConsoleStrings zhCn = ConsoleStrings.FromLanguage("zh-cn");
        const int bannerWidth = 77;

        Rgb leftRgb = BannerGradientRenderer.InterpolateHsl(palette, 0.0);
        Rgb rightRgb = BannerGradientRenderer.InterpolateHsl(palette, 1.0);
        string leftLabel = BannerGradientRenderer.FormatColorLabel(palette.StartHue, leftRgb, zhCn);
        string rightLabel = BannerGradientRenderer.FormatColorLabel(palette.StartHue + palette.HueOffset, rightRgb, zhCn);

        string rendered = BannerGradientRenderer.RenderAnsiColorEndpointsLine(palette, bannerWidth, zhCn, newLine: "\n");
        string line = rendered.TrimEnd('\n');

        Assert.IsTrue(
            line.StartsWith($"\x1b[38;2;{leftRgb.R};{leftRgb.G};{leftRgb.B}m{leftLabel}\x1b[0m", StringComparison.Ordinal),
            $"Unexpected start: {line}");
        Assert.IsTrue(
            line.EndsWith($"\x1b[38;2;{rightRgb.R};{rightRgb.G};{rightRgb.B}m{rightLabel}\x1b[0m", StringComparison.Ordinal),
            $"Unexpected end: {line}");

        string stripped = Regex.Replace(line, @"\x1b\[[0-9;]*m", string.Empty);
        Assert.AreEqual(bannerWidth, TextWidth.Measure(stripped));
        Assert.IsTrue(stripped.StartsWith(leftLabel, StringComparison.Ordinal));
        Assert.IsTrue(stripped.EndsWith(rightLabel, StringComparison.Ordinal));
    }

    [TestMethod]
    public void RenderPlainColorEndpointsLine_EmitsNoEscapesAndRespectsNarrowWidth()
    {
        var palette = new BannerGradientPalette(StartHue: 15.0, HueOffset: 120.0, Saturation: 0.90, Lightness: 0.63);
        ConsoleStrings enUs = ConsoleStrings.FromLanguage("en-us");

        string widePlain = BannerGradientRenderer.RenderPlainColorEndpointsLine(palette, 77, enUs, newLine: "\n");
        Assert.IsFalse(widePlain.Contains('\x1b'));
        Assert.AreEqual(77, TextWidth.Measure(widePlain.TrimEnd('\n')));

        string narrowPlain = BannerGradientRenderer.RenderPlainColorEndpointsLine(palette, 20, enUs, newLine: "\n");
        Assert.IsFalse(narrowPlain.Contains('\x1b'));
        Assert.IsTrue(TextWidth.Measure(narrowPlain.TrimEnd('\n')) <= 20);
    }

    [TestMethod]
    public void RenderAnsiGradientText_AppliesStartToEndGradientAndBoldReset()
    {
        var palette = new BannerGradientPalette(StartHue: 180.0, HueOffset: 120.0, Saturation: 0.90, Lightness: 0.62);
        Rgb startRgb = BannerGradientRenderer.InterpolateHsl(palette, 0.0);
        Rgb endRgb = BannerGradientRenderer.InterpolateHsl(palette, 1.0);

        string rendered = BannerGradientRenderer.RenderAnsiGradientText("SuperDownload", palette, bold: true);

        Assert.IsTrue(rendered.StartsWith($"\x1b[1m\x1b[38;2;{startRgb.R};{startRgb.G};{startRgb.B}mS", StringComparison.Ordinal));
        Assert.IsTrue(rendered.EndsWith($"\x1b[38;2;{endRgb.R};{endRgb.G};{endRgb.B}md\x1b[0m", StringComparison.Ordinal));
        Assert.AreEqual("SuperDownload", Regex.Replace(rendered, @"\x1b\[[0-9;]*m", string.Empty));
    }
}
