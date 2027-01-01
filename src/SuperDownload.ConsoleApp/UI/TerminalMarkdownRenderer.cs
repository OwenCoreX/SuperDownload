using System;
using System.Collections.Generic;
using System.Text;

namespace SuperDownload.ConsoleApp.UI
{
    /// <summary>
    /// Options controlling terminal Markdown layout and indentation.
    /// 控制终端 Markdown 渲染宽度与缩进的选项。
    /// </summary>
    public readonly record struct MarkdownRenderOptions(
        int Width,
        int LeftIndent = 2,
        bool RenderLinksWithUrls = false);

    /// <summary>
    /// Clickable bounding region for a rendered HTTP/HTTPS link inside Markdown output.
    /// Markdown 渲染输出中 HTTP/HTTPS 链接的可点击命中区域。
    /// </summary>
    public readonly record struct MarkdownLinkHitbox(
        int LineIndex,
        int StartCol,
        int EndColExclusive,
        string Url);

    /// <summary>
    /// Result of rendering Markdown into styled terminal lines and clickable link hitboxes.
    /// Markdown 渲染结果，包含样式行列表与可点击链接区域。
    /// </summary>
    public sealed record MarkdownRenderResult(
        IReadOnlyList<IReadOnlyList<ColoredSegment>> Lines,
        IReadOnlyList<MarkdownLinkHitbox> LinkHitboxes);

    /// <summary>
    /// Zero-dependency terminal Markdown renderer supporting GFM headings, lists, task lists,
    /// fenced code blocks, blockquotes, GitHub Alerts, tables, inline emphasis, code, strikethrough,
    /// and clickable HTTP/HTTPS links with CJK/emoji-safe display-width wrapping.
    /// 零依赖终端 Markdown 渲染器，支持标题、列表、任务列表、代码块、引用块、GitHub Alerts、
    /// 表格、行内样式及可点击链接，并支持 CJK 与 Emoji 安全换行。
    /// </summary>
    public static partial class TerminalMarkdownRenderer
    {
        private static readonly Rgb CodeBlockFg = new(165, 243, 252);
        private static readonly Rgb InlineCodeFg = new(125, 211, 252);
        private static readonly Rgb AlertImportantFg = new(192, 132, 252);
        private static readonly Rgb MentionFg = new(96, 165, 250);

        private static readonly InlineStyle DefaultProseStyle = new(UIColors.White, ConsoleColor.White);
        private static readonly InlineStyle QuoteProseStyle = new(UIColors.Gray, ConsoleColor.Gray);

        private readonly record struct AlertDescriptor(string Key, string Label, Rgb Color, ConsoleColor Fallback);

        private static readonly AlertDescriptor[] KnownAlerts =
        [
            new("NOTE", "ℹ Note", UIColors.Cyan, ConsoleColor.Cyan),
            new("TIP", "★ Tip", UIColors.Green, ConsoleColor.Green),
            new("IMPORTANT", "◆ Important", AlertImportantFg, ConsoleColor.Magenta),
            new("WARNING", "▲ Warning", UIColors.Yellow, ConsoleColor.Yellow),
            new("CAUTION", "✕ Caution", UIColors.Red, ConsoleColor.Red)
        ];

        /// <summary>
        /// Renders <paramref name="markdown"/> into terminal-ready <see cref="ColoredSegment"/> lines.
        /// 将 Markdown 文本渲染为可直接用于终端输出的样式行与可点击链接区域。
        /// </summary>
        public static MarkdownRenderResult Render(string? markdown, MarkdownRenderOptions options)
        {
            if (string.IsNullOrWhiteSpace(markdown))
            {
                return new MarkdownRenderResult(Array.Empty<IReadOnlyList<ColoredSegment>>(), Array.Empty<MarkdownLinkHitbox>());
            }

            int totalWidth = Math.Max(20, options.Width);
            int indent = Math.Clamp(options.LeftIndent, 0, Math.Max(0, totalWidth - 12));
            int contentWidth = Math.Max(12, totalWidth - indent);

            string[] preprocessed = PreprocessLines(markdown);
            if (preprocessed.Length == 0)
            {
                return new MarkdownRenderResult(Array.Empty<IReadOnlyList<ColoredSegment>>(), Array.Empty<MarkdownLinkHitbox>());
            }

            var outputLines = new List<IReadOnlyList<ColoredSegment>>(preprocessed.Length + 8);
            var hitboxes = new List<MarkdownLinkHitbox>(8);
            ColoredSegment[] basePrefix = indent > 0
                ? [new ColoredSegment(new string(' ', indent), UIColors.Gray, null, Bold: false, FallbackFg: ConsoleColor.Gray)]
                : Array.Empty<ColoredSegment>();

            RenderBlocks(
                preprocessed,
                contentWidth,
                basePrefix,
                isQuoteContext: false,
                DefaultProseStyle,
                options,
                outputLines,
                hitboxes);

            // Trim trailing blank lines for clean framing.
            while (outputLines.Count > 0 && IsBlankRenderedLine(outputLines[^1], isQuoteContext: false))
            {
                outputLines.RemoveAt(outputLines.Count - 1);
            }

            return new MarkdownRenderResult(outputLines, hitboxes);
        }

        private static string[] PreprocessLines(string markdown)
        {
            string normalized = markdown.Replace("\r\n", "\n").Replace('\r', '\n');
            string[] rawLines = normalized.Split('\n');
            var result = new List<string>(rawLines.Length);

            bool inCodeFence = false;
            char fenceChar = '\0';
            int fenceLen = 0;
            bool inHtmlComment = false;

            foreach (string rawLine in rawLines)
            {
                if (!inHtmlComment && TryParseFenceOpen(rawLine, out char openChar, out int openLen, out _))
                {
                    if (!inCodeFence)
                    {
                        inCodeFence = true;
                        fenceChar = openChar;
                        fenceLen = openLen;
                        result.Add(rawLine);
                        continue;
                    }
                }

                if (inCodeFence)
                {
                    result.Add(rawLine);
                    if (IsFenceClose(rawLine, fenceChar, fenceLen))
                    {
                        inCodeFence = false;
                    }
                    continue;
                }

                string stripped = StripHtmlCommentsFromLine(rawLine, ref inHtmlComment, out bool strippedSomething);
                if (strippedSomething && string.IsNullOrWhiteSpace(stripped))
                {
                    continue;
                }

                result.Add(stripped);
            }

            // Skip leading/trailing purely empty lines.
            int start = 0;
            while (start < result.Count && string.IsNullOrWhiteSpace(result[start]))
            {
                start++;
            }

            int end = result.Count - 1;
            while (end >= start && string.IsNullOrWhiteSpace(result[end]))
            {
                end--;
            }

            if (start > end)
            {
                return Array.Empty<string>();
            }

            return result.GetRange(start, end - start + 1).ToArray();
        }

        private static string StripHtmlCommentsFromLine(string line, ref bool inComment, out bool strippedSomething)
        {
            strippedSomething = false;
            if (!inComment && !line.Contains("<!--", StringComparison.Ordinal))
            {
                return line;
            }

            var sb = new StringBuilder(line.Length);
            int i = 0;
            while (i < line.Length)
            {
                if (inComment)
                {
                    strippedSomething = true;
                    int endIdx = line.IndexOf("-->", i, StringComparison.Ordinal);
                    if (endIdx < 0)
                    {
                        break;
                    }

                    inComment = false;
                    i = endIdx + 3;
                    continue;
                }

                int startIdx = line.IndexOf("<!--", i, StringComparison.Ordinal);
                if (startIdx < 0)
                {
                    sb.Append(line, i, line.Length - i);
                    break;
                }

                sb.Append(line, i, startIdx - i);
                inComment = true;
                strippedSomething = true;
                i = startIdx + 4;
            }

            return sb.ToString();
        }

        private static void RenderBlocks(
            string[] lines,
            int contentWidth,
            IReadOnlyList<ColoredSegment> basePrefix,
            bool isQuoteContext,
            InlineStyle proseStyle,
            MarkdownRenderOptions options,
            List<IReadOnlyList<ColoredSegment>> outputLines,
            List<MarkdownLinkHitbox> hitboxes)
        {
            int index = 0;
            var listIndentStack = new Stack<int>();

            void AddBlankIfNeeded()
            {
                if (outputLines.Count == 0)
                {
                    return;
                }

                if (!IsBlankRenderedLine(outputLines[^1], isQuoteContext))
                {
                    outputLines.Add(isQuoteContext ? [.. basePrefix] : Array.Empty<ColoredSegment>());
                }
            }

            while (index < lines.Length)
            {
                string line = lines[index];

                if (string.IsNullOrWhiteSpace(line))
                {
                    listIndentStack.Clear();
                    AddBlankIfNeeded();
                    index++;
                    continue;
                }

                // 1. Fenced code block
                if (TryParseFenceOpen(line, out char fenceChar, out int fenceLen, out string language))
                {
                    listIndentStack.Clear();
                    AddBlankIfNeeded();
                    index = RenderFencedCodeBlock(lines, index, fenceChar, fenceLen, language, contentWidth, basePrefix, outputLines);
                    continue;
                }

                // 2. Horizontal rule (must precede unordered list check for `* * *` / `- - -`)
                if (IsHorizontalRule(line) || IsHtmlHorizontalRule(line))
                {
                    listIndentStack.Clear();
                    RenderHorizontalRule(contentWidth, basePrefix, outputLines);
                    index++;
                    continue;
                }

                // 3. ATX Heading (# .. ######)
                if (TryParseAtxHeading(line, out int headingLevel, out string headingText))
                {
                    listIndentStack.Clear();
                    AddBlankIfNeeded();
                    RenderHeading(headingLevel, headingText, contentWidth, basePrefix, options, outputLines, hitboxes);
                    index++;
                    continue;
                }

                // 4. Lightweight HTML container tags (<details>, </details>, <summary>...</summary>)
                if (TryHandleBlockHtmlLine(line, contentWidth, basePrefix, proseStyle, options, outputLines, hitboxes))
                {
                    listIndentStack.Clear();
                    index++;
                    continue;
                }

                // 5. Blockquote / GitHub Alert
                if (TryParseBlockquoteLine(line, out _))
                {
                    listIndentStack.Clear();
                    AddBlankIfNeeded();
                    index = RenderBlockquote(lines, index, contentWidth, basePrefix, options, outputLines, hitboxes);
                    continue;
                }

                // 6. GFM Table
                if (TryParseTable(lines, index, out MarkdownTable table, out int tableConsumed))
                {
                    listIndentStack.Clear();
                    AddBlankIfNeeded();
                    RenderTable(table, contentWidth, basePrefix, options, outputLines, hitboxes);
                    index += tableConsumed;
                    continue;
                }

                // 7. List item (unordered, ordered, task)
                if (TryParseListItem(line, out ListItemInfo itemInfo))
                {
                    index = RenderListItem(
                        lines,
                        index,
                        itemInfo,
                        listIndentStack,
                        contentWidth,
                        basePrefix,
                        proseStyle,
                        options,
                        outputLines,
                        hitboxes);
                    continue;
                }

                // 8. Setext Heading (Title \n === or ---)
                if (index + 1 < lines.Length && TryParseSetextUnderline(lines[index + 1], out int setextLevel))
                {
                    listIndentStack.Clear();
                    AddBlankIfNeeded();
                    RenderHeading(setextLevel, line.Trim(), contentWidth, basePrefix, options, outputLines, hitboxes);
                    index += 2;
                    continue;
                }

                // 9. Paragraph / prose line
                listIndentStack.Clear();
                List<StyledRun> runs = ParseInline(line.TrimEnd(), proseStyle, options);
                if (runs.Count == 0)
                {
                    index++;
                    continue;
                }

                int totalLineWidth = MeasureSegmentsWidth(basePrefix) + contentWidth;
                EmitWrappedRuns(
                    runs,
                    totalLineWidth,
                    firstLinePrefix: basePrefix,
                    continuationPrefix: basePrefix,
                    outputLines,
                    hitboxes);
                index++;
            }
        }

        private static bool IsBlankRenderedLine(IReadOnlyList<ColoredSegment> segments, bool isQuoteContext)
        {
            if (segments.Count == 0)
            {
                return true;
            }

            if (!isQuoteContext)
            {
                return false;
            }

            foreach (ColoredSegment seg in segments)
            {
                string trimmed = seg.Text.Replace('│', ' ').Replace('┃', ' ').Trim();
                if (trimmed.Length > 0)
                {
                    return false;
                }
            }

            return true;
        }

        private static int RenderFencedCodeBlock(
            string[] lines,
            int startIndex,
            char fenceChar,
            int fenceLen,
            string language,
            int contentWidth,
            IReadOnlyList<ColoredSegment> basePrefix,
            List<IReadOnlyList<ColoredSegment>> outputLines)
        {
            int idx = startIndex + 1;
            var codeLines = new List<string>();
            while (idx < lines.Length)
            {
                if (IsFenceClose(lines[idx], fenceChar, fenceLen))
                {
                    idx++;
                    break;
                }

                codeLines.Add(lines[idx]);
                idx++;
            }

            int boxWidth = Math.Max(12, contentWidth);
            string rawHeaderLabel = string.IsNullOrWhiteSpace(language) ? " code " : $" {language} ";
            int maxHeaderLabelCols = Math.Max(4, boxWidth - 4);
            string headerLabel = TextWidth.Measure(rawHeaderLabel) > maxHeaderLabelCols
                ? TextWidth.Ellipsize(rawHeaderLabel, maxHeaderLabelCols)
                : rawHeaderLabel;
            int labelCols = TextWidth.Measure(headerLabel);
            int rightDashes = Math.Max(2, boxWidth - 2 - labelCols);

            var topLine = new List<ColoredSegment>(basePrefix.Count + 3);
            topLine.AddRange(basePrefix);
            topLine.Add(new ColoredSegment("┌─", UIColors.DarkGray, null, FallbackFg: ConsoleColor.DarkGray));
            topLine.Add(new ColoredSegment(headerLabel, UIColors.Cyan, null, Bold: true, FallbackFg: ConsoleColor.Cyan));
            topLine.Add(new ColoredSegment(new string('─', rightDashes), UIColors.DarkGray, null, FallbackFg: ConsoleColor.DarkGray));
            outputLines.Add(topLine);

            int innerWidth = Math.Max(8, boxWidth - 2);
            var codePrefix = new List<ColoredSegment>(basePrefix.Count + 1);
            codePrefix.AddRange(basePrefix);
            codePrefix.Add(new ColoredSegment("│ ", UIColors.DarkGray, null, FallbackFg: ConsoleColor.DarkGray));

            if (codeLines.Count == 0)
            {
                outputLines.Add([.. codePrefix]);
            }
            else
            {
                foreach (string rawCodeLine in codeLines)
                {
                    string detabbed = rawCodeLine.Replace("\t", "    ");
                    foreach (string chunk in WrapRawPreservingLeadingSpaces(detabbed, innerWidth))
                    {
                        var row = new List<ColoredSegment>(codePrefix.Count + 1);
                        row.AddRange(codePrefix);
                        row.Add(new ColoredSegment(chunk, CodeBlockFg, null, FallbackFg: ConsoleColor.Cyan));
                        outputLines.Add(row);
                    }
                }
            }

            var bottomLine = new List<ColoredSegment>(basePrefix.Count + 1);
            bottomLine.AddRange(basePrefix);
            bottomLine.Add(new ColoredSegment("└" + new string('─', Math.Max(4, boxWidth - 1)), UIColors.DarkGray, null, FallbackFg: ConsoleColor.DarkGray));
            outputLines.Add(bottomLine);

            return idx;
        }

        private static void RenderHorizontalRule(
            int contentWidth,
            IReadOnlyList<ColoredSegment> basePrefix,
            List<IReadOnlyList<ColoredSegment>> outputLines)
        {
            int ruleWidth = Math.Max(8, contentWidth);
            var row = new List<ColoredSegment>(basePrefix.Count + 1);
            row.AddRange(basePrefix);
            row.Add(new ColoredSegment(new string('─', ruleWidth), UIColors.DarkGray, null, FallbackFg: ConsoleColor.DarkGray));
            outputLines.Add(row);
        }

        private static void RenderHeading(
            int level,
            string headingText,
            int contentWidth,
            IReadOnlyList<ColoredSegment> basePrefix,
            MarkdownRenderOptions options,
            List<IReadOnlyList<ColoredSegment>> outputLines,
            List<MarkdownLinkHitbox> hitboxes)
        {
            (Rgb fg, ConsoleColor fb, string prefixMarker, char? underlineChar) = level switch
            {
                1 => (UIColors.HtopCyan, ConsoleColor.Cyan, string.Empty, (char?)'═'),
                2 => (UIColors.Yellow, ConsoleColor.Yellow, string.Empty, (char?)'─'),
                3 => (UIColors.Cyan, ConsoleColor.Cyan, "▸ ", (char?)null),
                4 => (UIColors.Green, ConsoleColor.Green, "• ", (char?)null),
                _ => (UIColors.Gray, ConsoleColor.Gray, "· ", (char?)null)
            };

            var headingStyle = new InlineStyle(fg, fb, Bold: true);
            List<StyledRun> runs = ParseInline(headingText, headingStyle, options);
            if (runs.Count == 0)
            {
                return;
            }

            var firstPrefix = new List<ColoredSegment>(basePrefix.Count + 1);
            firstPrefix.AddRange(basePrefix);
            if (!string.IsNullOrEmpty(prefixMarker))
            {
                firstPrefix.Add(new ColoredSegment(prefixMarker, fg, null, Bold: true, FallbackFg: fb));
            }

            int startLine = outputLines.Count;
            int totalLineWidth = MeasureSegmentsWidth(basePrefix) + contentWidth;
            EmitWrappedRuns(
                runs,
                totalLineWidth,
                firstPrefix,
                basePrefix,
                outputLines,
                hitboxes);

            if (underlineChar.HasValue && outputLines.Count > startLine)
            {
                int plainHeadingWidth = 0;
                foreach (StyledRun run in runs)
                {
                    plainHeadingWidth += TextWidth.Measure(run.Text);
                }

                int ruleLen = Math.Clamp(plainHeadingWidth, 6, contentWidth);
                var underlineRow = new List<ColoredSegment>(basePrefix.Count + 1);
                underlineRow.AddRange(basePrefix);
                Rgb ruleColor = level == 1 ? UIColors.Cyan : UIColors.DarkGray;
                ConsoleColor ruleFb = level == 1 ? ConsoleColor.Cyan : ConsoleColor.DarkGray;
                underlineRow.Add(new ColoredSegment(new string(underlineChar.Value, ruleLen), ruleColor, null, FallbackFg: ruleFb));
                outputLines.Add(underlineRow);
            }
        }

        private static int RenderBlockquote(
            string[] lines,
            int startIndex,
            int contentWidth,
            IReadOnlyList<ColoredSegment> basePrefix,
            MarkdownRenderOptions options,
            List<IReadOnlyList<ColoredSegment>> outputLines,
            List<MarkdownLinkHitbox> hitboxes)
        {
            var innerLines = new List<string>();
            int idx = startIndex;
            while (idx < lines.Length && TryParseBlockquoteLine(lines[idx], out string content))
            {
                innerLines.Add(content);
                idx++;
            }

            AlertDescriptor? alert = null;
            if (innerLines.Count > 0 && TryMatchAlert(innerLines[0], out AlertDescriptor matchedAlert, out string remainder))
            {
                alert = matchedAlert;
                if (string.IsNullOrWhiteSpace(remainder))
                {
                    innerLines.RemoveAt(0);
                }
                else
                {
                    innerLines[0] = remainder;
                }
            }

            Rgb barColor = alert?.Color ?? UIColors.Cyan;
            ConsoleColor barFallback = alert?.Fallback ?? ConsoleColor.Cyan;
            string barGlyph = alert.HasValue ? "┃ " : "│ ";

            var quotePrefix = new List<ColoredSegment>(basePrefix.Count + 1);
            quotePrefix.AddRange(basePrefix);
            quotePrefix.Add(new ColoredSegment(barGlyph, barColor, null, Bold: alert.HasValue, FallbackFg: barFallback));

            if (alert.HasValue)
            {
                var headerRow = new List<ColoredSegment>(quotePrefix.Count + 1);
                headerRow.AddRange(quotePrefix);
                headerRow.Add(new ColoredSegment(alert.Value.Label, alert.Value.Color, null, Bold: true, FallbackFg: alert.Value.Fallback));
                outputLines.Add(headerRow);
            }

            if (innerLines.Count > 0)
            {
                int innerWidth = Math.Max(10, contentWidth - TextWidth.Measure(barGlyph));
                RenderBlocks(
                    innerLines.ToArray(),
                    innerWidth,
                    quotePrefix,
                    isQuoteContext: true,
                    QuoteProseStyle,
                    options,
                    outputLines,
                    hitboxes);
            }

            return idx;
        }

        private static int RenderListItem(
            string[] lines,
            int startIndex,
            ListItemInfo item,
            Stack<int> indentStack,
            int contentWidth,
            IReadOnlyList<ColoredSegment> basePrefix,
            InlineStyle proseStyle,
            MarkdownRenderOptions options,
            List<IReadOnlyList<ColoredSegment>> outputLines,
            List<MarkdownLinkHitbox> hitboxes)
        {
            while (indentStack.Count > 0 && item.IndentSpaces < indentStack.Peek())
            {
                indentStack.Pop();
            }

            if (indentStack.Count == 0 || item.IndentSpaces > indentStack.Peek())
            {
                indentStack.Push(item.IndentSpaces);
            }

            int depth = Math.Max(0, indentStack.Count - 1);
            string indentStr = depth > 0 ? new string(' ', depth * 2) : string.Empty;

            // Collect continuation lines belonging to this list item.
            var textBuilder = new StringBuilder(item.Text.TrimEnd());
            int idx = startIndex + 1;
            while (idx < lines.Length)
            {
                string next = lines[idx];
                if (string.IsNullOrWhiteSpace(next) ||
                    TryParseFenceOpen(next, out _, out _, out _) ||
                    IsHorizontalRule(next) ||
                    IsHtmlHorizontalRule(next) ||
                    TryParseAtxHeading(next, out _, out _) ||
                    TryParseBlockquoteLine(next, out _) ||
                    TryParseListItem(next, out _) ||
                    TryParseTable(lines, idx, out _, out _))
                {
                    break;
                }

                // Continuation lines in a list item must be indented or follow non-blank text directly.
                int nextLeading = CountLeadingSpaces(next);
                if (nextLeading == 0 && textBuilder.Length == 0)
                {
                    break;
                }

                if (textBuilder.Length > 0)
                {
                    textBuilder.Append(' ');
                }
                textBuilder.Append(next.Trim());
                idx++;
            }

            string markerText;
            Rgb markerColor;
            ConsoleColor markerFb;
            bool markerBold = false;
            InlineStyle itemTextStyle = proseStyle;

            if (item.IsOrdered)
            {
                markerText = $"{item.OrderedNumber}{item.OrderedDelimiter} ";
                markerColor = UIColors.Cyan;
                markerFb = ConsoleColor.Cyan;
            }
            else if (item.TaskState == TaskListState.Checked)
            {
                markerText = "[✓] ";
                markerColor = UIColors.Green;
                markerFb = ConsoleColor.Green;
                markerBold = true;
            }
            else if (item.TaskState == TaskListState.Unchecked)
            {
                markerText = "[ ] ";
                markerColor = UIColors.DarkGray;
                markerFb = ConsoleColor.DarkGray;
            }
            else
            {
                (markerText, markerColor, markerFb) = depth switch
                {
                    0 => ("• ", UIColors.Cyan, ConsoleColor.Cyan),
                    1 => ("◦ ", UIColors.Gray, ConsoleColor.Gray),
                    _ => ("▪ ", UIColors.DarkGray, ConsoleColor.DarkGray)
                };
            }

            var firstPrefix = new List<ColoredSegment>(basePrefix.Count + 2);
            firstPrefix.AddRange(basePrefix);
            if (indentStr.Length > 0)
            {
                firstPrefix.Add(new ColoredSegment(indentStr, UIColors.Gray, null, FallbackFg: ConsoleColor.Gray));
            }
            firstPrefix.Add(new ColoredSegment(markerText, markerColor, null, Bold: markerBold, FallbackFg: markerFb));

            string hangingSpaces = indentStr + new string(' ', TextWidth.Measure(markerText));
            var continuationPrefix = new List<ColoredSegment>(basePrefix.Count + 1);
            continuationPrefix.AddRange(basePrefix);
            if (hangingSpaces.Length > 0)
            {
                continuationPrefix.Add(new ColoredSegment(hangingSpaces, UIColors.Gray, null, FallbackFg: ConsoleColor.Gray));
            }

            List<StyledRun> runs = ParseInline(textBuilder.ToString(), itemTextStyle, options);
            if (runs.Count == 0)
            {
                outputLines.Add(firstPrefix);
            }
            else
            {
                int totalLineWidth = MeasureSegmentsWidth(basePrefix) + contentWidth;
                EmitWrappedRuns(
                    runs,
                    totalLineWidth,
                    firstPrefix,
                    continuationPrefix,
                    outputLines,
                    hitboxes);
            }

            return idx;
        }

        private static bool TryHandleBlockHtmlLine(
            string line,
            int contentWidth,
            IReadOnlyList<ColoredSegment> basePrefix,
            InlineStyle proseStyle,
            MarkdownRenderOptions options,
            List<IReadOnlyList<ColoredSegment>> outputLines,
            List<MarkdownLinkHitbox> hitboxes)
        {
            string trimmed = line.Trim();
            if (trimmed.Equals("<details>", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("<details open>", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("</details>", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (trimmed.StartsWith("<summary", StringComparison.OrdinalIgnoreCase) &&
                trimmed.EndsWith("</summary>", StringComparison.OrdinalIgnoreCase))
            {
                int closeOpen = trimmed.IndexOf('>');
                int endClose = trimmed.LastIndexOf("</summary>", StringComparison.OrdinalIgnoreCase);
                if (closeOpen >= 0 && endClose > closeOpen)
                {
                    string inner = StripSimpleInlineWrapperTags(trimmed[(closeOpen + 1)..endClose].Trim());
                    var summaryPrefix = new List<ColoredSegment>(basePrefix.Count + 1);
                    summaryPrefix.AddRange(basePrefix);
                    summaryPrefix.Add(new ColoredSegment("▸ ", UIColors.Cyan, null, Bold: true, FallbackFg: ConsoleColor.Cyan));
                    List<StyledRun> runs = ParseInline(inner, proseStyle with { Bold = true }, options);
                    int totalLineWidth = MeasureSegmentsWidth(basePrefix) + contentWidth;
                    EmitWrappedRuns(runs, totalLineWidth, summaryPrefix, basePrefix, outputLines, hitboxes);
                    return true;
                }
            }

            return false;
        }

        private static string StripSimpleInlineWrapperTags(string html)
        {
            return html
                .Replace("<b>", "**", StringComparison.OrdinalIgnoreCase)
                .Replace("</b>", "**", StringComparison.OrdinalIgnoreCase)
                .Replace("<strong>", "**", StringComparison.OrdinalIgnoreCase)
                .Replace("</strong>", "**", StringComparison.OrdinalIgnoreCase)
                .Replace("<i>", "*", StringComparison.OrdinalIgnoreCase)
                .Replace("</i>", "*", StringComparison.OrdinalIgnoreCase)
                .Replace("<em>", "*", StringComparison.OrdinalIgnoreCase)
                .Replace("</em>", "*", StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryParseFenceOpen(string line, out char fenceChar, out int fenceLength, out string language)
        {
            fenceChar = '\0';
            fenceLength = 0;
            language = string.Empty;

            int leading = CountLeadingSpaces(line);
            if (leading > 3 || leading >= line.Length)
            {
                return false;
            }

            char ch = line[leading];
            if (ch != '`' && ch != '~')
            {
                return false;
            }

            int count = 0;
            int i = leading;
            while (i < line.Length && line[i] == ch)
            {
                count++;
                i++;
            }

            if (count < 3)
            {
                return false;
            }

            string info = line[i..].Trim();
            if (ch == '`' && info.Contains('`'))
            {
                return false;
            }

            fenceChar = ch;
            fenceLength = count;
            int spaceIdx = info.IndexOfAny([' ', '\t']);
            language = spaceIdx >= 0 ? info[..spaceIdx] : info;
            return true;
        }

        private static bool IsFenceClose(string line, char fenceChar, int minLength)
        {
            int leading = CountLeadingSpaces(line);
            if (leading > 3 || leading >= line.Length)
            {
                return false;
            }

            int count = 0;
            int i = leading;
            while (i < line.Length && line[i] == fenceChar)
            {
                count++;
                i++;
            }

            if (count < minLength)
            {
                return false;
            }

            while (i < line.Length)
            {
                if (!char.IsWhiteSpace(line[i]))
                {
                    return false;
                }
                i++;
            }

            return true;
        }

        private static bool IsHorizontalRule(string line)
        {
            int leading = CountLeadingSpaces(line);
            if (leading > 3 || leading >= line.Length)
            {
                return false;
            }

            char marker = line[leading];
            if (marker != '-' && marker != '*' && marker != '_')
            {
                return false;
            }

            int count = 0;
            for (int i = leading; i < line.Length; i++)
            {
                char ch = line[i];
                if (ch == marker)
                {
                    count++;
                }
                else if (ch != ' ' && ch != '\t')
                {
                    return false;
                }
            }

            return count >= 3;
        }

        private static bool IsHtmlHorizontalRule(string line)
        {
            string trimmed = line.Trim();
            return trimmed.Equals("<hr>", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.Equals("<hr/>", StringComparison.OrdinalIgnoreCase) ||
                   trimmed.Equals("<hr />", StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryParseAtxHeading(string line, out int level, out string text)
        {
            level = 0;
            text = string.Empty;

            int leading = CountLeadingSpaces(line);
            if (leading > 3 || leading >= line.Length)
            {
                return false;
            }

            int i = leading;
            while (i < line.Length && line[i] == '#')
            {
                i++;
            }

            int hashes = i - leading;
            if (hashes is < 1 or > 6)
            {
                return false;
            }

            if (i < line.Length && line[i] != ' ' && line[i] != '\t')
            {
                return false;
            }

            string rawText = i < line.Length ? line[i..].Trim() : string.Empty;
            // Strip optional closing ATX hashes preceded by whitespace.
            int end = rawText.Length;
            while (end > 0 && rawText[end - 1] == '#')
            {
                end--;
            }
            if (end < rawText.Length && (end == 0 || char.IsWhiteSpace(rawText[end - 1])))
            {
                rawText = rawText[..end].TrimEnd();
            }

            level = hashes;
            text = rawText;
            return true;
        }

        private static bool TryParseSetextUnderline(string line, out int level)
        {
            level = 0;
            int leading = CountLeadingSpaces(line);
            if (leading > 3 || leading >= line.Length)
            {
                return false;
            }

            string trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                return false;
            }

            char ch = trimmed[0];
            if (ch != '=' && ch != '-')
            {
                return false;
            }

            for (int i = 1; i < trimmed.Length; i++)
            {
                if (trimmed[i] != ch)
                {
                    return false;
                }
            }

            level = ch == '=' ? 1 : 2;
            return true;
        }

        private static bool TryParseBlockquoteLine(string line, out string content)
        {
            content = string.Empty;
            int leading = CountLeadingSpaces(line);
            if (leading > 3 || leading >= line.Length || line[leading] != '>')
            {
                return false;
            }

            int after = leading + 1;
            if (after < line.Length && line[after] == ' ')
            {
                after++;
            }

            content = after < line.Length ? line[after..] : string.Empty;
            return true;
        }

        private static bool TryMatchAlert(string firstLine, out AlertDescriptor descriptor, out string remainder)
        {
            descriptor = default;
            remainder = string.Empty;
            string trimmed = firstLine.TrimStart();
            if (!trimmed.StartsWith("[!", StringComparison.Ordinal))
            {
                return false;
            }

            int closeBracket = trimmed.IndexOf(']');
            if (closeBracket <= 2)
            {
                return false;
            }

            string key = trimmed[2..closeBracket];
            foreach (AlertDescriptor candidate in KnownAlerts)
            {
                if (string.Equals(key, candidate.Key, StringComparison.OrdinalIgnoreCase))
                {
                    descriptor = candidate;
                    remainder = trimmed[(closeBracket + 1)..].TrimStart();
                    return true;
                }
            }

            return false;
        }

        private enum TaskListState
        {
            None = 0,
            Unchecked = 1,
            Checked = 2
        }

        private readonly record struct ListItemInfo(
            int IndentSpaces,
            bool IsOrdered,
            string OrderedNumber,
            char OrderedDelimiter,
            TaskListState TaskState,
            string Text);

        private static bool TryParseListItem(string line, out ListItemInfo item)
        {
            item = default;
            int indent = CountLeadingSpaces(line);
            if (indent >= line.Length)
            {
                return false;
            }

            char first = line[indent];
            if ((first == '-' || first == '*' || first == '+') &&
                indent + 1 < line.Length &&
                (line[indent + 1] == ' ' || line[indent + 1] == '\t'))
            {
                string body = line[(indent + 2)..].TrimStart();
                TaskListState taskState = TaskListState.None;
                if (body.Length >= 4 && body[0] == '[' && body[2] == ']' && body[3] == ' ')
                {
                    if (body[1] == ' ')
                    {
                        taskState = TaskListState.Unchecked;
                        body = body[4..];
                    }
                    else if (body[1] is 'x' or 'X')
                    {
                        taskState = TaskListState.Checked;
                        body = body[4..];
                    }
                }

                item = new ListItemInfo(indent, IsOrdered: false, string.Empty, '\0', taskState, body);
                return true;
            }

            int pos = indent;
            while (pos < line.Length && char.IsAsciiDigit(line[pos]) && (pos - indent) < 9)
            {
                pos++;
            }

            if (pos > indent &&
                pos + 1 < line.Length &&
                (line[pos] == '.' || line[pos] == ')') &&
                (line[pos + 1] == ' ' || line[pos + 1] == '\t'))
            {
                string num = line[indent..pos];
                char delim = line[pos];
                string body = line[(pos + 2)..].TrimStart();
                item = new ListItemInfo(indent, IsOrdered: true, num, delim, TaskListState.None, body);
                return true;
            }

            return false;
        }

        private static int CountLeadingSpaces(string line)
        {
            int count = 0;
            while (count < line.Length && line[count] == ' ')
            {
                count++;
            }
            return count;
        }
    }
}
