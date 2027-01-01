using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SuperDownload.ConsoleApp.UI;

namespace SuperDownload.Tests;

[TestClass]
public sealed class TerminalMarkdownRendererTests
{
    private static string JoinLine(IReadOnlyList<ColoredSegment> segments)
    {
        var sb = new StringBuilder();
        foreach (ColoredSegment seg in segments)
        {
            sb.Append(seg.Text);
        }
        return sb.ToString();
    }

    private static string JoinAll(MarkdownRenderResult result) =>
        string.Join('\n', result.Lines.Select(JoinLine));

    [TestMethod]
    public void Render_EmptyOrCommentOnlyMarkdown_ReturnsEmptyLines()
    {
        MarkdownRenderResult empty = TerminalMarkdownRenderer.Render("", new MarkdownRenderOptions(80));
        Assert.AreEqual(0, empty.Lines.Count);
        Assert.AreEqual(0, empty.LinkHitboxes.Count);

        MarkdownRenderResult commentOnly = TerminalMarkdownRenderer.Render(
            "<!-- 在这里粘贴你的版本更新说明（Release Notes） -->\n   \n<!-- multi\nline -->",
            new MarkdownRenderOptions(80));
        Assert.AreEqual(0, commentOnly.Lines.Count);
    }

    [TestMethod]
    public void Render_HeadingsAndSetextAndHorizontalRule_AppliesExpectedHierarchy()
    {
        string md = """
            # Release v1.2.0
            ## Highlights
            ### Details
            Subtitle
            ---
            ***
            """;

        MarkdownRenderResult result = TerminalMarkdownRenderer.Render(md, new MarkdownRenderOptions(80));
        string text = JoinAll(result);

        StringAssert.Contains(text, "Release v1.2.0");
        StringAssert.Contains(text, "═══");
        StringAssert.Contains(text, "Highlights");
        StringAssert.Contains(text, "───");
        StringAssert.Contains(text, "▸ Details");
        StringAssert.Contains(text, "Subtitle");

        ColoredSegment h1Seg = result.Lines
            .SelectMany(l => l)
            .First(s => s.Text.Contains("Release v1.2.0", StringComparison.Ordinal));
        Assert.IsTrue(h1Seg.Bold);
        Assert.AreEqual(UIColors.HtopCyan, h1Seg.Fg);

        ColoredSegment h2Seg = result.Lines
            .SelectMany(l => l)
            .First(s => s.Text.Contains("Highlights", StringComparison.Ordinal));
        Assert.IsTrue(h2Seg.Bold);
        Assert.AreEqual(UIColors.Yellow, h2Seg.Fg);
    }

    [TestMethod]
    public void Render_InlineFormatting_HandlesBoldItalicCodeStrikeLinksAndSnakeCase()
    {
        string md = "Use `SuperDownload_win_x64` with **bold**, *italic*, ***both***, ~~old~~, and [Docs](https://example.com/docs).";
        MarkdownRenderResult result = TerminalMarkdownRenderer.Render(md, new MarkdownRenderOptions(120));

        List<ColoredSegment> allSegs = result.Lines.SelectMany(l => l).ToList();
        string fullText = JoinAll(result);

        StringAssert.Contains(fullText, "SuperDownload_win_x64");
        Assert.IsFalse(fullText.Contains("**bold**", StringComparison.Ordinal));
        Assert.IsFalse(fullText.Contains("~~old~~", StringComparison.Ordinal));
        Assert.IsFalse(fullText.Contains("https://example.com/docs", StringComparison.Ordinal));

        ColoredSegment snakeSeg = allSegs.First(s => s.Text.Contains("SuperDownload_win_x64", StringComparison.Ordinal));
        Assert.IsFalse(snakeSeg.Italic, "Underscores inside snake_case identifiers must not trigger italics.");
        Assert.IsNotNull(snakeSeg.Bg);

        ColoredSegment boldSeg = allSegs.First(s => s.Text == "bold");
        Assert.IsTrue(boldSeg.Bold);

        ColoredSegment italicSeg = allSegs.First(s => s.Text == "italic");
        Assert.IsTrue(italicSeg.Italic);

        ColoredSegment bothSeg = allSegs.First(s => s.Text == "both");
        Assert.IsTrue(bothSeg.Bold);
        Assert.IsTrue(bothSeg.Italic);

        ColoredSegment strikeSeg = allSegs.First(s => s.Text == "old");
        Assert.IsTrue(strikeSeg.Strikethrough);

        ColoredSegment linkSeg = allSegs.First(s => s.Text == "Docs");
        Assert.IsTrue(linkSeg.Underline);
        Assert.AreEqual(UIColors.Cyan, linkSeg.Fg);

        Assert.AreEqual(1, result.LinkHitboxes.Count);
        MarkdownLinkHitbox hb = result.LinkHitboxes[0];
        Assert.AreEqual("https://example.com/docs", hb.Url);
        string renderedLine = JoinLine(result.Lines[hb.LineIndex]);
        Assert.AreEqual("Docs", renderedLine.Substring(hb.StartCol, hb.EndColExclusive - hb.StartCol));

        string ansi = AnsiWriter.RenderLine(result.Lines[0], 120);
        StringAssert.Contains(ansi, ";1;"); // bold
        StringAssert.Contains(ansi, ";3;"); // italic
        StringAssert.Contains(ansi, ";4;"); // underline
        StringAssert.Contains(ansi, ";9;"); // strikethrough
    }

    [TestMethod]
    public void Render_ListsAndTaskListsAndNestedItems_WrapWithHangingIndent()
    {
        string md = """
            - Top item with a fairly long description that should wrap neatly across lines without breaking alignment
              - Nested bullet item
              * Another nested item
            - [x] Completed task
            - [ ] Pending task
            1. First ordered step
            2. Second ordered step
            """;

        MarkdownRenderResult result = TerminalMarkdownRenderer.Render(md, new MarkdownRenderOptions(50, LeftIndent: 2));
        string text = JoinAll(result);

        StringAssert.Contains(text, "• Top item");
        StringAssert.Contains(text, "◦ Nested bullet item");
        StringAssert.Contains(text, "[✓] Completed task");
        StringAssert.Contains(text, "[ ] Pending task");
        StringAssert.Contains(text, "1. First ordered step");
        StringAssert.Contains(text, "2. Second ordered step");

        // Verify continuation line of first bullet is indented past "• " (2 + 2 = 4 spaces).
        string secondLine = JoinLine(result.Lines[1]);
        Assert.IsTrue(secondLine.StartsWith("    ", StringComparison.Ordinal), $"Expected hanging indent on line: '{secondLine}'");

        foreach (IReadOnlyList<ColoredSegment> line in result.Lines)
        {
            Assert.IsTrue(TextWidth.Measure(JoinLine(line)) <= 50);
        }
    }

    [TestMethod]
    public void Render_FencedCodeBlock_PreservesHtmlCommentsAndRawMarkdownSyntax()
    {
        string md = """
            ```powershell
            # Not a heading
            <!-- Not stripped -->
            ./SuperDownload.ConsoleApp.exe --help
            ```
            """;

        MarkdownRenderResult result = TerminalMarkdownRenderer.Render(md, new MarkdownRenderOptions(80));
        string text = JoinAll(result);

        StringAssert.Contains(text, "┌─ powershell");
        StringAssert.Contains(text, "│ # Not a heading");
        StringAssert.Contains(text, "│ <!-- Not stripped -->");
        StringAssert.Contains(text, "│ ./SuperDownload.ConsoleApp.exe --help");
        StringAssert.Contains(text, "└");
    }

    [TestMethod]
    public void Render_BlockquoteAndGitHubAlerts_RenderRecursivelyWithAccentBars()
    {
        string md = """
            > [!WARNING]
            > Direct mode on Linux falls back cleanly:
            > - Item inside alert
            > - **Important** note
            """;

        MarkdownRenderResult result = TerminalMarkdownRenderer.Render(md, new MarkdownRenderOptions(70));
        string text = JoinAll(result);

        StringAssert.Contains(text, "┃ ▲ Warning");
        StringAssert.Contains(text, "┃ Direct mode on Linux falls back cleanly:");
        StringAssert.Contains(text, "┃ • Item inside alert");

        ColoredSegment warningHeader = result.Lines[0].First(s => s.Text.Contains("Warning", StringComparison.Ordinal));
        Assert.AreEqual(UIColors.Yellow, warningHeader.Fg);
        Assert.IsTrue(warningHeader.Bold);
    }

    [TestMethod]
    public void Render_ReleaseWorkflowChecksumTable_RendersBoxTableAndFitsWidth()
    {
        string sha1 = new('a', 64);
        string sha2 = new('b', 64);
        string md = $"""
            <!-- 在这里粘贴你的版本更新说明（Release Notes） -->

            ## 下载

            - **Windows (x64)**: `SuperDownload-ConsoleApp-win-x64.zip`

            | Name (名称) | SHA256 Fingerprint (SHA256指纹) |
            | --- | --- |
            | SuperDownload-ConsoleApp-win-x64.zip | {sha1} |
            | SuperDownload-ConsoleApp-linux-x64.tar.gz | {sha2} |
            """;

        foreach (int width in new[] { 40, 80, 120 })
        {
            MarkdownRenderResult result = TerminalMarkdownRenderer.Render(md, new MarkdownRenderOptions(width, LeftIndent: 2));
            string fullText = JoinAll(result);

            Assert.IsFalse(fullText.Contains("在这里粘贴", StringComparison.Ordinal), "HTML comment should be stripped.");
            StringAssert.Contains(fullText, "下载");
            StringAssert.Contains(fullText, "SuperDownload-ConsoleApp-win-x64.zip");

            if (width >= 80)
            {
                StringAssert.Contains(fullText, "┌");
                StringAssert.Contains(fullText, "│");
                StringAssert.Contains(fullText, "┘");
            }

            foreach (IReadOnlyList<ColoredSegment> line in result.Lines)
            {
                string lineStr = JoinLine(line);
                Assert.IsTrue(
                    TextWidth.Measure(lineStr) <= width,
                    $"Line width {TextWidth.Measure(lineStr)} exceeded {width}: {lineStr}");
            }
        }
    }

    [TestMethod]
    public void Render_WrappedLinksAndEmojis_NeverSplitSurrogatesAndTrackEachWrappedLinkLine()
    {
        string md = "🚀 Check out the [SuperDownload Telemetry Guide](https://github.com/OwenCoreX/SuperDownload/blob/main/doc/download-telemetry-guide.md) for details.";
        MarkdownRenderResult result = TerminalMarkdownRenderer.Render(md, new MarkdownRenderOptions(42, LeftIndent: 2));

        Assert.IsTrue(result.Lines.Count >= 2);
        Assert.IsTrue(result.LinkHitboxes.Count >= 1);

        foreach (IReadOnlyList<ColoredSegment> line in result.Lines)
        {
            string lineStr = JoinLine(line);
            Assert.IsTrue(TextWidth.Measure(lineStr) <= 42);
            // Verify valid UTF-16 (no unpaired surrogates).
            for (int i = 0; i < lineStr.Length; i++)
            {
                if (char.IsHighSurrogate(lineStr[i]))
                {
                    Assert.IsTrue(i + 1 < lineStr.Length && char.IsLowSurrogate(lineStr[i + 1]));
                    i++;
                }
                else
                {
                    Assert.IsFalse(char.IsLowSurrogate(lineStr[i]));
                }
            }
        }

        foreach (MarkdownLinkHitbox hb in result.LinkHitboxes)
        {
            Assert.AreEqual("https://github.com/OwenCoreX/SuperDownload/blob/main/doc/download-telemetry-guide.md", hb.Url);
            Assert.IsTrue(hb.EndColExclusive > hb.StartCol);
        }
    }

    [TestMethod]
    public void Render_HtmlDetailsSummaryAndBrAndBareUrls_RenderCleanlyWithinWidth()
    {
        string md = """
            <details>
            <summary><b>详细变更</b></summary>
            Line one<br/>Line two with https://github.com/OwenCoreX/SuperDownload/releases and @OwenCoreX (#42).
            </details>

            ```averylonglanguagenameexceedingnarrowterminalwidth
            echo "hello"
            ```
            """;

        MarkdownRenderResult result = TerminalMarkdownRenderer.Render(md, new MarkdownRenderOptions(40, LeftIndent: 2));
        string text = JoinAll(result);

        StringAssert.Contains(text, "▸ 详细变更");
        StringAssert.Contains(text, "Line one");
        StringAssert.Contains(text, "Line two with");
        StringAssert.Contains(text.Replace("\n  ", ""), "https://github.com/OwenCoreX/SuperDownload/releases");
        StringAssert.Contains(text, "@OwenCoreX");
        StringAssert.Contains(text, "(#42)");
        Assert.IsFalse(text.Contains("<details>", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(text.Contains("<br/>", StringComparison.OrdinalIgnoreCase));
        Assert.IsTrue(result.LinkHitboxes.Any(h => h.Url == "https://github.com/OwenCoreX/SuperDownload/releases"));

        foreach (IReadOnlyList<ColoredSegment> line in result.Lines)
        {
            string lineStr = JoinLine(line);
            Assert.IsTrue(
                TextWidth.Measure(lineStr) <= 40,
                $"Line width {TextWidth.Measure(lineStr)} exceeded 40: {lineStr}");
        }
    }

    [TestMethod]
    public void Render_TableEscapedPipesInlineCodePipesAlignmentsAndNarrowFallback_WorkCorrectly()
    {
        string md = """
            | LeftCol | CenterCol | RightCol |
            | :--- | :---: | ---: |
            | `a \| b` | mid | 42 |
            | plain\|pipe | `x` | 100 |
            """;

        MarkdownRenderResult wide = TerminalMarkdownRenderer.Render(md, new MarkdownRenderOptions(80, LeftIndent: 2));
        string wideText = JoinAll(wide);

        StringAssert.Contains(wideText, "a | b");
        StringAssert.Contains(wideText, "plain|pipe");
        // Verify right alignment puts spaces before "42" inside its cell.
        StringAssert.Contains(wideText, "│       42 │");
        // Verify center alignment pads around "mid".
        StringAssert.Contains(wideText, "│    mid    │");

        // Narrow terminal (24 cols) falls back cleanly to compact key-value list without clipping.
        MarkdownRenderResult narrow = TerminalMarkdownRenderer.Render(md, new MarkdownRenderOptions(24, LeftIndent: 2));
        string narrowText = JoinAll(narrow);
        StringAssert.Contains(narrowText, "• LeftCol: a | b");
        StringAssert.Contains(narrowText, "RightCol: 42");
        foreach (IReadOnlyList<ColoredSegment> line in narrow.Lines)
        {
            Assert.IsTrue(TextWidth.Measure(JoinLine(line)) <= 24);
        }
    }

    [TestMethod]
    public void Render_UnsafeUrlsAndHtmlAnchors_FilterSchemesAndPreserveAnchorStyles()
    {
        string md = """
            Ignore [XSS](javascript:alert(1)) and [Local](file:///etc/passwd),
            but keep <a href="https://example.com/safe"><b>Bold</b> Link</a>.
            """;

        MarkdownRenderResult result = TerminalMarkdownRenderer.Render(md, new MarkdownRenderOptions(100));
        string fullText = JoinAll(result);

        StringAssert.Contains(fullText, "XSS");
        StringAssert.Contains(fullText, "Local");
        StringAssert.Contains(fullText, "Bold Link");

        Assert.AreEqual(1, result.LinkHitboxes.Count);
        Assert.AreEqual("https://example.com/safe", result.LinkHitboxes[0].Url);

        List<ColoredSegment> allSegs = result.Lines.SelectMany(l => l).ToList();
        ColoredSegment boldAnchorSeg = allSegs.First(s => s.Text == "Bold");
        Assert.IsTrue(boldAnchorSeg.Bold);
        Assert.IsTrue(boldAnchorSeg.Underline);
        Assert.AreEqual(UIColors.Cyan, boldAnchorSeg.Fg);
    }

    [TestMethod]
    public void Render_EscapedSyntaxRenderLinksWithUrlsAndHtmlWrapperTags_RenderCleanly()
    {
        string md = """
            <h1 align="center">Title</h1>
            <div align="center">
              <img src="demo.png" alt="Demo Screenshot">
            </div>
            Escaped \*not italic\* and \`not code\` and \[not link\].
            See [Release Guide](https://example.com/release) for details.
            """;

        MarkdownRenderResult result = TerminalMarkdownRenderer.Render(
            md,
            new MarkdownRenderOptions(100, LeftIndent: 2, RenderLinksWithUrls: true));
        string text = JoinAll(result);

        StringAssert.Contains(text, "Title");
        StringAssert.Contains(text, "[IMG: Demo Screenshot]");
        StringAssert.Contains(text, "*not italic*");
        StringAssert.Contains(text, "`not code`");
        StringAssert.Contains(text, "[not link]");
        StringAssert.Contains(text, "Release Guide (https://example.com/release)");
        Assert.IsFalse(text.Contains("<h1", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(text.Contains("<div", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(text.Contains("<img", StringComparison.OrdinalIgnoreCase));

        ColoredSegment notItalicSeg = result.Lines
            .SelectMany(l => l)
            .First(s => s.Text.Contains("*not italic*", StringComparison.Ordinal));
        Assert.IsFalse(notItalicSeg.Italic);
    }

    [TestMethod]
    public void Render_NestedBlockquotesAllAlertTypesAndCodeInsideQuote_RenderProperly()
    {
        string md = """
            > Outer quote
            > > Nested quote
            >
            > ```bash
            > echo hi
            > ```

            > [!NOTE]
            > Informational text

            > [!TIP]
            > Helpful tip

            > [!IMPORTANT]
            > Key detail

            > [!CAUTION]
            > Danger zone
            """;

        MarkdownRenderResult result = TerminalMarkdownRenderer.Render(md, new MarkdownRenderOptions(80));
        string text = JoinAll(result);

        StringAssert.Contains(text, "│ Outer quote");
        StringAssert.Contains(text, "│ │ Nested quote");
        StringAssert.Contains(text, "│ ┌─ bash");
        StringAssert.Contains(text, "│ │ echo hi");
        StringAssert.Contains(text, "┃ ℹ Note");
        StringAssert.Contains(text, "┃ ★ Tip");
        StringAssert.Contains(text, "┃ ◆ Important");
        StringAssert.Contains(text, "┃ ✕ Caution");

        ColoredSegment cautionSeg = result.Lines
            .SelectMany(l => l)
            .First(s => s.Text.Contains("Caution", StringComparison.Ordinal));
        Assert.AreEqual(UIColors.Red, cautionSeg.Fg);
    }

    [TestMethod]
    public void TextWidthFit_AndAnsiWriterRenderLine_PreserveSurrogatePairsAndStyleFlags()
    {
        Assert.AreEqual(string.Empty, TextWidth.Fit("🚀Hello", 1));
        Assert.AreEqual("🚀", TextWidth.Fit("🚀Hello", 2));
        Assert.AreEqual("🚀H", TextWidth.Fit("🚀Hello", 3));

        ColoredSegment styled = new(
            "SuperDownload",
            Fg: UIColors.Cyan,
            Bold: true,
            Italic: true,
            Underline: true,
            Strikethrough: true);
        string rendered = AnsiWriter.RenderLine([styled], maxColumns: 8, ellipsize: true);

        StringAssert.Contains(rendered, ";1;3;4;9;");
        StringAssert.Contains(rendered, "SuperDo");
        StringAssert.Contains(rendered, "…");
        StringAssert.EndsWith(rendered, "\x1b[0m");
    }
}
