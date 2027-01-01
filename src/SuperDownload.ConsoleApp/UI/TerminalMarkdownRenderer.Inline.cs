using System;
using System.Collections.Generic;
using System.Text;

namespace SuperDownload.ConsoleApp.UI
{
    public static partial class TerminalMarkdownRenderer
    {
        private readonly record struct InlineStyle(
            Rgb Fg,
            ConsoleColor FallbackFg,
            Rgb? Bg = null,
            ConsoleColor? FallbackBg = null,
            bool Bold = false,
            bool Italic = false,
            bool Underline = false,
            bool Strikethrough = false,
            string? LinkUrl = null);

        private readonly record struct StyledRun(string Text, InlineStyle Style);

        private readonly record struct StyledToken(string Text, InlineStyle Style, bool IsWhitespace);

        private static List<StyledRun> ParseInline(string text, InlineStyle baseStyle, MarkdownRenderOptions options)
        {
            var runs = new List<StyledRun>();
            if (string.IsNullOrEmpty(text))
            {
                return runs;
            }

            ParseInlineRange(text, 0, text.Length, baseStyle, options, runs);
            return MergeAdjacentRuns(runs);
        }

        private static void ParseInlineRange(
            string text,
            int start,
            int end,
            InlineStyle style,
            MarkdownRenderOptions options,
            List<StyledRun> runs)
        {
            var plain = new StringBuilder();

            void FlushPlain()
            {
                if (plain.Length > 0)
                {
                    runs.Add(new StyledRun(plain.ToString(), style));
                    plain.Clear();
                }
            }

            int i = start;
            while (i < end)
            {
                char ch = text[i];

                // 1. Backslash escape
                if (ch == '\\' && i + 1 < end && IsEscapablePunctuation(text[i + 1]))
                {
                    plain.Append(text[i + 1]);
                    i += 2;
                    continue;
                }

                // 2. Inline code (`...` or ``...``)
                if (ch == '`')
                {
                    int ticks = 0;
                    while (i + ticks < end && text[i + ticks] == '`')
                    {
                        ticks++;
                    }

                    int closeIdx = FindClosingBackticks(text, i + ticks, end, ticks);
                    if (closeIdx >= 0)
                    {
                        FlushPlain();
                        string code = text[(i + ticks)..closeIdx];
                        if (code.Length >= 2 && code[0] == ' ' && code[^1] == ' ' && !string.IsNullOrWhiteSpace(code))
                        {
                            code = code[1..^1];
                        }

                        var codeStyle = new InlineStyle(
                            InlineCodeFg,
                            ConsoleColor.Cyan,
                            Bg: UIColors.DarkSlateBlueBg,
                            FallbackBg: ConsoleColor.DarkBlue,
                            Bold: style.Bold,
                            LinkUrl: style.LinkUrl);
                        runs.Add(new StyledRun(code, codeStyle));
                        i = closeIdx + ticks;
                        continue;
                    }

                    plain.Append(ch, ticks);
                    i += ticks;
                    continue;
                }

                // 3. Inline HTML (<br>, <a href="...">, <b>, <code>, <https://...>)
                if (ch == '<')
                {
                    if (TryConsumeHtmlOrAutolink(text, i, end, style, options, runs, FlushPlain, out int nextIndex))
                    {
                        i = nextIndex;
                        continue;
                    }
                }

                // 4. Image ![alt](url)
                if (ch == '!' && i + 1 < end && text[i + 1] == '[')
                {
                    if (TryParseLinkOrImage(text, i + 1, end, out string alt, out _, out int nextIndex))
                    {
                        FlushPlain();
                        string label = string.IsNullOrWhiteSpace(alt) ? "[Image]" : $"[IMG: {alt}]";
                        runs.Add(new StyledRun(label, style with { Fg = UIColors.Gray, FallbackFg = ConsoleColor.Gray }));
                        i = nextIndex;
                        continue;
                    }
                }

                // 5. Link [label](url)
                if (ch == '[')
                {
                    if (TryParseLinkOrImage(text, i, end, out string label, out string url, out int nextIndex))
                    {
                        FlushPlain();
                        string? safeUrl = IsSafeHttpUrl(url) ? url : null;
                        InlineStyle linkStyle = style with
                        {
                            Fg = UIColors.Cyan,
                            FallbackFg = ConsoleColor.Cyan,
                            Underline = true,
                            LinkUrl = safeUrl
                        };

                        if (string.IsNullOrEmpty(label))
                        {
                            runs.Add(new StyledRun(url, linkStyle));
                        }
                        else
                        {
                            ParseInlineRange(label, 0, label.Length, linkStyle, options, runs);
                            if (options.RenderLinksWithUrls &&
                                safeUrl != null &&
                                !string.Equals(label.Trim(), safeUrl, StringComparison.OrdinalIgnoreCase))
                            {
                                runs.Add(new StyledRun($" ({safeUrl})", style with { Fg = UIColors.DarkGray, FallbackFg = ConsoleColor.DarkGray }));
                            }
                        }

                        i = nextIndex;
                        continue;
                    }
                }

                // 6. Emphasis / Bold / Strikethrough (***, **, *, ___, __, _, ~~)
                if (ch is '*' or '_' or '~')
                {
                    if (TryConsumeEmphasis(text, i, end, style, options, runs, FlushPlain, out int nextIndex))
                    {
                        i = nextIndex;
                        continue;
                    }
                }

                // 7. Bare HTTP/HTTPS URL
                if ((ch == 'h' || ch == 'H') &&
                    IsWordBoundaryBefore(text, i, start) &&
                    TryConsumeBareUrl(text, i, end, out string bareUrl, out int urlEnd))
                {
                    FlushPlain();
                    InlineStyle linkStyle = style with
                    {
                        Fg = UIColors.Cyan,
                        FallbackFg = ConsoleColor.Cyan,
                        Underline = true,
                        LinkUrl = bareUrl
                    };
                    runs.Add(new StyledRun(bareUrl, linkStyle));
                    i = urlEnd;
                    continue;
                }

                // 8. GitHub @mention or #issue reference
                if (ch == '@' &&
                    IsWordBoundaryBefore(text, i, start) &&
                    TryConsumeGitHubMention(text, i, end, out string mention, out int mentionEnd))
                {
                    FlushPlain();
                    runs.Add(new StyledRun(mention, style with { Fg = MentionFg, FallbackFg = ConsoleColor.Blue }));
                    i = mentionEnd;
                    continue;
                }

                if (ch == '#' &&
                    IsWordBoundaryBefore(text, i, start) &&
                    TryConsumeIssueRef(text, i, end, out string issueRef, out int issueEnd))
                {
                    FlushPlain();
                    runs.Add(new StyledRun(issueRef, style with { Fg = UIColors.Cyan, FallbackFg = ConsoleColor.Cyan }));
                    i = issueEnd;
                    continue;
                }

                plain.Append(ch);
                i++;
            }

            FlushPlain();
        }

        private static bool TryConsumeHtmlOrAutolink(
            string text,
            int pos,
            int end,
            InlineStyle style,
            MarkdownRenderOptions options,
            List<StyledRun> runs,
            Action flushPlain,
            out int nextIndex)
        {
            nextIndex = pos;
            int closeAngle = text.IndexOf('>', pos + 1);
            if (closeAngle < 0 || closeAngle >= end)
            {
                return false;
            }

            string innerAngle = text[(pos + 1)..closeAngle].Trim();
            if (innerAngle.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                innerAngle.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                flushPlain();
                string? safeUrl = IsSafeHttpUrl(innerAngle) ? innerAngle : null;
                runs.Add(new StyledRun(innerAngle, style with
                {
                    Fg = UIColors.Cyan,
                    FallbackFg = ConsoleColor.Cyan,
                    Underline = true,
                    LinkUrl = safeUrl
                }));
                nextIndex = closeAngle + 1;
                return true;
            }

            if (innerAngle.Equals("br", StringComparison.OrdinalIgnoreCase) ||
                innerAngle.Equals("br/", StringComparison.OrdinalIgnoreCase) ||
                innerAngle.Equals("br /", StringComparison.OrdinalIgnoreCase))
            {
                flushPlain();
                runs.Add(new StyledRun("\n", style));
                nextIndex = closeAngle + 1;
                return true;
            }

            // Anchor tag <a href="...">label</a>
            if (innerAngle.StartsWith("a ", StringComparison.OrdinalIgnoreCase))
            {
                int closeTag = text.IndexOf("</a>", closeAngle + 1, StringComparison.OrdinalIgnoreCase);
                if (closeTag >= 0 && closeTag < end && TryExtractHref(innerAngle, out string href))
                {
                    flushPlain();
                    string? safeUrl = IsSafeHttpUrl(href) ? href : null;
                    InlineStyle linkStyle = style with
                    {
                        Fg = UIColors.Cyan,
                        FallbackFg = ConsoleColor.Cyan,
                        Underline = true,
                        LinkUrl = safeUrl
                    };
                    string label = text[(closeAngle + 1)..closeTag];
                    ParseInlineRange(label, 0, label.Length, linkStyle, options, runs);
                    nextIndex = closeTag + 4;
                    return true;
                }
            }

            // Simple inline paired tags
            string tagLower = innerAngle.ToLowerInvariant();
            string? closeTagName = tagLower switch
            {
                "b" => "</b>",
                "strong" => "</strong>",
                "i" => "</i>",
                "em" => "</em>",
                "u" => "</u>",
                "s" => "</s>",
                "del" => "</del>",
                "code" => "</code>",
                "kbd" => "</kbd>",
                _ => null
            };

            if (closeTagName != null)
            {
                int closeTag = text.IndexOf(closeTagName, closeAngle + 1, StringComparison.OrdinalIgnoreCase);
                if (closeTag >= 0 && closeTag < end)
                {
                    flushPlain();
                    string innerText = text[(closeAngle + 1)..closeTag];
                    if (tagLower is "code" or "kbd")
                    {
                        runs.Add(new StyledRun(innerText, new InlineStyle(
                            InlineCodeFg,
                            ConsoleColor.Cyan,
                            Bg: UIColors.DarkSlateBlueBg,
                            FallbackBg: ConsoleColor.DarkBlue,
                            Bold: style.Bold,
                            LinkUrl: style.LinkUrl)));
                    }
                    else
                    {
                        InlineStyle nextStyle = tagLower switch
                        {
                            "b" or "strong" => WithBold(style),
                            "i" or "em" => style with { Italic = true },
                            "u" => style with { Underline = true },
                            "s" or "del" => style with { Strikethrough = true, Fg = UIColors.DarkGray, FallbackFg = ConsoleColor.DarkGray },
                            _ => style
                        };
                        ParseInlineRange(innerText, 0, innerText.Length, nextStyle, options, runs);
                    }

                    nextIndex = closeTag + closeTagName.Length;
                    return true;
                }
            }

            // Image tag <img ... alt="...">
            if (tagLower == "img" || tagLower.StartsWith("img ", StringComparison.Ordinal))
            {
                flushPlain();
                string alt = TryExtractAttribute(innerAngle, "alt");
                string label = string.IsNullOrWhiteSpace(alt) ? "[Image]" : $"[IMG: {alt}]";
                runs.Add(new StyledRun(label, style with { Fg = UIColors.Gray, FallbackFg = ConsoleColor.Gray }));
                nextIndex = closeAngle + 1;
                return true;
            }

            // Harmless wrapper tags
            if (IsWrapperHtmlTag(tagLower))
            {
                flushPlain();
                nextIndex = closeAngle + 1;
                return true;
            }

            return false;
        }

        private static bool IsWrapperHtmlTag(string tagLower)
        {
            string tagName = tagLower;
            int spaceIdx = tagLower.IndexOfAny([' ', '\t', '/']);
            if (spaceIdx > 0)
            {
                tagName = tagLower[..spaceIdx];
            }

            return tagName is "span" or "/span" or
                "p" or "/p" or
                "div" or "/div" or
                "sub" or "/sub" or
                "sup" or "/sup" or
                "center" or "/center" or
                "h1" or "/h1" or
                "h2" or "/h2" or
                "h3" or "/h3" or
                "h4" or "/h4" or
                "h5" or "/h5" or
                "h6" or "/h6";
        }

        private static string TryExtractAttribute(string tagContent, string attrName)
        {
            int idx = tagContent.IndexOf($"{attrName}=", StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
            {
                return string.Empty;
            }

            int pos = idx + attrName.Length + 1;
            if (pos >= tagContent.Length)
            {
                return string.Empty;
            }

            char quote = tagContent[pos];
            if (quote == '"' || quote == '\'')
            {
                int endQuote = tagContent.IndexOf(quote, pos + 1);
                if (endQuote > pos + 1)
                {
                    return tagContent[(pos + 1)..endQuote].Trim();
                }
                return string.Empty;
            }

            int endSpace = tagContent.IndexOfAny([' ', '\t'], pos);
            return (endSpace >= 0 ? tagContent[pos..endSpace] : tagContent[pos..]).Trim();
        }

        private static bool TryExtractHref(string tagContent, out string href)
        {
            href = TryExtractAttribute(tagContent, "href");
            return href.Length > 0;
        }

        private static bool TryConsumeEmphasis(
            string text,
            int pos,
            int end,
            InlineStyle style,
            MarkdownRenderOptions options,
            List<StyledRun> runs,
            Action flushPlain,
            out int nextIndex)
        {
            nextIndex = pos;
            char marker = text[pos];

            if (marker == '~')
            {
                if (pos + 1 >= end || text[pos + 1] != '~')
                {
                    return false;
                }

                int closeIdx = FindClosingMarker(text, pos + 2, end, "~~", requireWordBoundary: false);
                if (closeIdx < 0)
                {
                    return false;
                }

                flushPlain();
                InlineStyle strikeStyle = style with
                {
                    Strikethrough = true,
                    Fg = UIColors.DarkGray,
                    FallbackFg = ConsoleColor.DarkGray
                };
                ParseInlineRange(text, pos + 2, closeIdx, strikeStyle, options, runs);
                nextIndex = closeIdx + 2;
                return true;
            }

            // Count up to 3 emphasis markers (* or _)
            int count = 0;
            while (pos + count < end && text[pos + count] == marker && count < 3)
            {
                count++;
            }

            bool isUnderscore = marker == '_';
            if (isUnderscore && !CanOpenUnderscore(text, pos, end, count))
            {
                return false;
            }

            for (int tryCount = count; tryCount >= 1; tryCount--)
            {
                string delim = new string(marker, tryCount);
                int closeIdx = FindClosingMarker(text, pos + tryCount, end, delim, requireWordBoundary: isUnderscore);
                if (closeIdx < 0 || closeIdx == pos + tryCount)
                {
                    continue;
                }

                flushPlain();
                InlineStyle nextStyle = tryCount switch
                {
                    3 => WithBold(style) with { Italic = true },
                    2 => WithBold(style),
                    _ => style with { Italic = true }
                };

                ParseInlineRange(text, pos + tryCount, closeIdx, nextStyle, options, runs);
                nextIndex = closeIdx + tryCount;
                return true;
            }

            return false;
        }

        private static InlineStyle WithBold(InlineStyle style)
        {
            if (style.Fg == UIColors.Gray)
            {
                return style with { Bold = true, Fg = UIColors.White, FallbackFg = ConsoleColor.White };
            }

            return style with { Bold = true };
        }

        private static bool CanOpenUnderscore(string text, int pos, int end, int markerLen)
        {
            if (pos > 0 && IsAsciiWordChar(text[pos - 1]))
            {
                return false;
            }

            if (pos + markerLen >= end || char.IsWhiteSpace(text[pos + markerLen]))
            {
                return false;
            }

            return true;
        }

        private static int FindClosingMarker(string text, int searchStart, int end, string marker, bool requireWordBoundary)
        {
            int pos = searchStart;
            while (pos <= end - marker.Length)
            {
                if (text[pos] == '\\' && pos + 1 < end)
                {
                    pos += 2;
                    continue;
                }

                if (text[pos] == '`')
                {
                    int ticks = 0;
                    while (pos + ticks < end && text[pos + ticks] == '`')
                    {
                        ticks++;
                    }
                    int codeEnd = FindClosingBackticks(text, pos + ticks, end, ticks);
                    if (codeEnd >= 0)
                    {
                        pos = codeEnd + ticks;
                        continue;
                    }
                }

                if (string.CompareOrdinal(text, pos, marker, 0, marker.Length) == 0)
                {
                    if (pos > searchStart && !char.IsWhiteSpace(text[pos - 1]))
                    {
                        if (!requireWordBoundary || pos + marker.Length >= end || !IsAsciiWordChar(text[pos + marker.Length]))
                        {
                            return pos;
                        }
                    }
                }

                pos++;
            }

            return -1;
        }

        private static int FindClosingBackticks(string text, int searchStart, int end, int count)
        {
            int pos = searchStart;
            while (pos < end)
            {
                if (text[pos] == '`')
                {
                    int run = 0;
                    while (pos + run < end && text[pos + run] == '`')
                    {
                        run++;
                    }

                    if (run == count)
                    {
                        return pos;
                    }

                    pos += run;
                    continue;
                }

                pos++;
            }

            return -1;
        }

        private static bool TryParseLinkOrImage(
            string text,
            int openBracketIndex,
            int end,
            out string label,
            out string url,
            out int nextIndex)
        {
            label = string.Empty;
            url = string.Empty;
            nextIndex = openBracketIndex;

            int depth = 0;
            int closeBracket = -1;
            for (int i = openBracketIndex; i < end; i++)
            {
                char ch = text[i];
                if (ch == '\\' && i + 1 < end)
                {
                    i++;
                    continue;
                }

                if (ch == '[')
                {
                    depth++;
                }
                else if (ch == ']')
                {
                    depth--;
                    if (depth == 0)
                    {
                        closeBracket = i;
                        break;
                    }
                }
            }

            if (closeBracket < 0 || closeBracket + 1 >= end || text[closeBracket + 1] != '(')
            {
                return false;
            }

            int parenDepth = 0;
            int closeParen = -1;
            for (int i = closeBracket + 1; i < end; i++)
            {
                char ch = text[i];
                if (ch == '\\' && i + 1 < end)
                {
                    i++;
                    continue;
                }

                if (ch == '(')
                {
                    parenDepth++;
                }
                else if (ch == ')')
                {
                    parenDepth--;
                    if (parenDepth == 0)
                    {
                        closeParen = i;
                        break;
                    }
                }
            }

            if (closeParen < 0)
            {
                return false;
            }

            label = text[(openBracketIndex + 1)..closeBracket];
            string rawTarget = text[(closeBracket + 2)..closeParen].Trim();

            // Strip optional title: url "title" or url 'title'
            if (rawTarget.StartsWith('<'))
            {
                int gt = rawTarget.IndexOf('>');
                if (gt > 1)
                {
                    url = rawTarget[1..gt].Trim();
                }
            }
            else
            {
                int spaceIdx = rawTarget.IndexOfAny([' ', '\t']);
                url = spaceIdx > 0 ? rawTarget[..spaceIdx].Trim() : rawTarget;
            }

            nextIndex = closeParen + 1;
            return url.Length > 0;
        }

        private static bool TryConsumeBareUrl(string text, int pos, int end, out string url, out int urlEnd)
        {
            url = string.Empty;
            urlEnd = pos;

            string slice = text[pos..end];
            if (!slice.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                !slice.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            int i = pos;
            while (i < end)
            {
                char ch = text[i];
                if (char.IsWhiteSpace(ch) || ch is '<' or '>' or '"' or '\'' or '[' or ']' || TextWidth.IsWide(ch))
                {
                    break;
                }
                i++;
            }

            while (i > pos && text[i - 1] is '.' or ',' or ';' or ':' or '!' or '?')
            {
                i--;
            }

            // Trim unbalanced trailing ')'
            while (i > pos && text[i - 1] == ')')
            {
                string candidate = text[pos..i];
                int opens = 0;
                int closes = 0;
                foreach (char c in candidate)
                {
                    if (c == '(') opens++;
                    else if (c == ')') closes++;
                }

                if (closes > opens)
                {
                    i--;
                }
                else
                {
                    break;
                }
            }

            string raw = text[pos..i];
            if (!IsSafeHttpUrl(raw))
            {
                return false;
            }

            url = raw;
            urlEnd = i;
            return true;
        }

        private static bool TryConsumeGitHubMention(string text, int pos, int end, out string mention, out int mentionEnd)
        {
            mention = string.Empty;
            mentionEnd = pos;

            int i = pos + 1;
            while (i < end && (char.IsAsciiLetterOrDigit(text[i]) || text[i] is '-' or '_'))
            {
                i++;
            }

            if (i <= pos + 1 || (i - pos - 1) > 39)
            {
                return false;
            }

            mention = text[pos..i];
            mentionEnd = i;
            return true;
        }

        private static bool TryConsumeIssueRef(string text, int pos, int end, out string issueRef, out int issueEnd)
        {
            issueRef = string.Empty;
            issueEnd = pos;

            int i = pos + 1;
            while (i < end && char.IsAsciiDigit(text[i]) && (i - pos - 1) < 7)
            {
                i++;
            }

            if (i <= pos + 1 || (i < end && char.IsLetterOrDigit(text[i])))
            {
                return false;
            }

            issueRef = text[pos..i];
            issueEnd = i;
            return true;
        }

        private static bool IsWordBoundaryBefore(string text, int pos, int rangeStart)
        {
            if (pos <= rangeStart)
            {
                return true;
            }

            char prev = text[pos - 1];
            return char.IsWhiteSpace(prev) || prev is '(' or '[' or '{' or ':' or '/' or '（' or '【';
        }

        private static bool IsAsciiWordChar(char ch) => char.IsAsciiLetterOrDigit(ch) || ch == '_';

        private static bool IsEscapablePunctuation(char ch) =>
            ch is '\\' or '`' or '*' or '_' or '{' or '}' or '[' or ']' or '(' or ')' or
                  '#' or '+' or '-' or '.' or '!' or '|' or '~' or '<' or '>';

        internal static bool IsSafeHttpUrl(string? url)
        {
            return !string.IsNullOrWhiteSpace(url) &&
                   Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
                   (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        }

        private static List<StyledRun> MergeAdjacentRuns(List<StyledRun> runs)
        {
            if (runs.Count <= 1)
            {
                return runs;
            }

            var merged = new List<StyledRun>(runs.Count);
            StyledRun current = runs[0];
            for (int i = 1; i < runs.Count; i++)
            {
                StyledRun next = runs[i];
                if (current.Style == next.Style &&
                    !current.Text.Contains('\n') &&
                    !next.Text.Contains('\n'))
                {
                    current = current with { Text = current.Text + next.Text };
                }
                else
                {
                    merged.Add(current);
                    current = next;
                }
            }

            merged.Add(current);
            return merged;
        }

        private static void EmitWrappedRuns(
            List<StyledRun> runs,
            int totalLineWidth,
            IReadOnlyList<ColoredSegment> firstLinePrefix,
            IReadOnlyList<ColoredSegment> continuationPrefix,
            List<IReadOnlyList<ColoredSegment>> outputLines,
            List<MarkdownLinkHitbox> hitboxes)
        {
            List<List<StyledRun>> logicalLines = SplitRunsByNewline(runs);
            if (logicalLines.Count == 0)
            {
                outputLines.Add([.. firstLinePrefix]);
                return;
            }

            int contPrefixWidth = MeasureSegmentsWidth(continuationPrefix);
            int contBudget = Math.Max(8, totalLineWidth - contPrefixWidth);

            for (int logicalIdx = 0; logicalIdx < logicalLines.Count; logicalIdx++)
            {
                IReadOnlyList<ColoredSegment> initialPrefix = logicalIdx == 0 ? firstLinePrefix : continuationPrefix;
                int initialBudget = Math.Max(8, totalLineWidth - MeasureSegmentsWidth(initialPrefix));

                List<List<StyledRun>> wrapped = WrapRunsWithFirstBudget(logicalLines[logicalIdx], initialBudget, contBudget);
                for (int w = 0; w < wrapped.Count; w++)
                {
                    IReadOnlyList<ColoredSegment> prefix = w == 0 ? initialPrefix : continuationPrefix;
                    int lineIndex = outputLines.Count;
                    var segs = new List<ColoredSegment>(prefix.Count + wrapped[w].Count);
                    segs.AddRange(prefix);
                    int colCursor = MeasureSegmentsWidth(prefix);
                    AppendStyledRunsAndTrackLinks(wrapped[w], lineIndex, ref colCursor, segs, hitboxes);
                    outputLines.Add(segs);
                }
            }
        }

        private static List<List<StyledRun>> WrapRunsOnly(List<StyledRun> runs, int maxWidth)
        {
            List<List<StyledRun>> logicalLines = SplitRunsByNewline(runs);
            var result = new List<List<StyledRun>>();
            foreach (List<StyledRun> logical in logicalLines)
            {
                result.AddRange(WrapRunsWithFirstBudget(logical, maxWidth, maxWidth));
            }

            if (result.Count == 0)
            {
                result.Add([]);
            }

            return result;
        }

        private static List<List<StyledRun>> WrapRunsWithFirstBudget(
            List<StyledRun> runs,
            int firstLineBudget,
            int continuationBudget)
        {
            var result = new List<List<StyledRun>>();
            List<StyledToken> tokens = TokenizeStyledRuns(runs);
            if (tokens.Count == 0)
            {
                result.Add([]);
                return result;
            }

            var currentLine = new List<StyledRun>();
            int currentWidth = 0;
            int activeBudget = Math.Max(4, firstLineBudget);

            void FlushCurrentLine()
            {
                TrimTrailingWhitespaceRuns(currentLine);
                result.Add(MergeAdjacentRuns(currentLine));
                currentLine = [];
                currentWidth = 0;
                activeBudget = Math.Max(4, continuationBudget);
            }

            foreach (StyledToken token in tokens)
            {
                if (currentWidth == 0 && token.IsWhitespace)
                {
                    continue;
                }

                int tokenWidth = MeasureStringWidth(token.Text);
                if (currentWidth > 0 && currentWidth + tokenWidth > activeBudget)
                {
                    if (token.IsWhitespace)
                    {
                        FlushCurrentLine();
                        continue;
                    }

                    if (tokenWidth <= Math.Max(4, continuationBudget))
                    {
                        FlushCurrentLine();
                        currentLine.Add(new StyledRun(token.Text, token.Style));
                        currentWidth = tokenWidth;
                        continue;
                    }

                    FlushCurrentLine();
                }

                if (tokenWidth > activeBudget)
                {
                    HardWrapStyledToken(token.Text, token.Style, activeBudget, continuationBudget, ref currentLine, ref currentWidth, ref activeBudget, result);
                }
                else
                {
                    currentLine.Add(new StyledRun(token.Text, token.Style));
                    currentWidth += tokenWidth;
                }
            }

            if (currentLine.Count > 0 || result.Count == 0)
            {
                TrimTrailingWhitespaceRuns(currentLine);
                result.Add(MergeAdjacentRuns(currentLine));
            }

            return result;
        }

        private static void HardWrapStyledToken(
            string text,
            InlineStyle style,
            int initialBudget,
            int continuationBudget,
            ref List<StyledRun> currentLine,
            ref int currentWidth,
            ref int activeBudget,
            List<List<StyledRun>> result)
        {
            var sb = new StringBuilder();
            int i = 0;
            while (i < text.Length)
            {
                int charCount = 1;
                int glyphWidth;
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    charCount = 2;
                    glyphWidth = 2;
                }
                else
                {
                    glyphWidth = TextWidth.IsWide(text[i]) ? 2 : 1;
                }

                if (currentWidth > 0 && currentWidth + glyphWidth > activeBudget)
                {
                    if (sb.Length > 0)
                    {
                        currentLine.Add(new StyledRun(sb.ToString(), style));
                        sb.Clear();
                    }

                    result.Add(MergeAdjacentRuns(currentLine));
                    currentLine = [];
                    currentWidth = 0;
                    activeBudget = Math.Max(4, continuationBudget);
                }

                sb.Append(text, i, charCount);
                currentWidth += glyphWidth;
                i += charCount;

                if (currentWidth >= activeBudget && i < text.Length)
                {
                    currentLine.Add(new StyledRun(sb.ToString(), style));
                    sb.Clear();
                    result.Add(MergeAdjacentRuns(currentLine));
                    currentLine = [];
                    currentWidth = 0;
                    activeBudget = Math.Max(4, continuationBudget);
                }
            }

            if (sb.Length > 0)
            {
                currentLine.Add(new StyledRun(sb.ToString(), style));
            }
        }

        private static List<StyledToken> TokenizeStyledRuns(List<StyledRun> runs)
        {
            var tokens = new List<StyledToken>();
            foreach (StyledRun run in runs)
            {
                string s = run.Text;
                int i = 0;
                while (i < s.Length)
                {
                    if (s[i] == ' ')
                    {
                        int start = i;
                        while (i < s.Length && s[i] == ' ')
                        {
                            i++;
                        }
                        tokens.Add(new StyledToken(s[start..i], run.Style, IsWhitespace: true));
                        continue;
                    }

                    if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                    {
                        tokens.Add(new StyledToken(s.Substring(i, 2), run.Style, IsWhitespace: false));
                        i += 2;
                        continue;
                    }

                    if (TextWidth.IsWide(s[i]))
                    {
                        tokens.Add(new StyledToken(s[i].ToString(), run.Style, IsWhitespace: false));
                        i++;
                        continue;
                    }

                    int wordStart = i;
                    while (i < s.Length &&
                           s[i] != ' ' &&
                           !TextWidth.IsWide(s[i]) &&
                           !(char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])))
                    {
                        i++;
                    }
                    tokens.Add(new StyledToken(s[wordStart..i], run.Style, IsWhitespace: false));
                }
            }
            return tokens;
        }

        private static List<List<StyledRun>> SplitRunsByNewline(List<StyledRun> runs)
        {
            var lines = new List<List<StyledRun>>();
            var current = new List<StyledRun>();

            foreach (StyledRun run in runs)
            {
                if (!run.Text.Contains('\n'))
                {
                    current.Add(run);
                    continue;
                }

                string[] parts = run.Text.Split('\n');
                for (int p = 0; p < parts.Length; p++)
                {
                    if (parts[p].Length > 0)
                    {
                        current.Add(new StyledRun(parts[p], run.Style));
                    }

                    if (p < parts.Length - 1)
                    {
                        lines.Add(current);
                        current = [];
                    }
                }
            }

            if (current.Count > 0 || lines.Count == 0)
            {
                lines.Add(current);
            }

            return lines;
        }

        private static void TrimTrailingWhitespaceRuns(List<StyledRun> runs)
        {
            while (runs.Count > 0)
            {
                StyledRun last = runs[^1];
                string trimmed = last.Text.TrimEnd(' ');
                if (trimmed.Length == last.Text.Length)
                {
                    break;
                }

                if (trimmed.Length == 0)
                {
                    runs.RemoveAt(runs.Count - 1);
                }
                else
                {
                    runs[^1] = last with { Text = trimmed };
                    break;
                }
            }
        }

        private static IReadOnlyList<string> WrapRawPreservingLeadingSpaces(string text, int maxWidth)
        {
            if (maxWidth <= 0)
            {
                return [text];
            }

            if (string.IsNullOrEmpty(text))
            {
                return [string.Empty];
            }

            var result = new List<string>();
            var sb = new StringBuilder();
            int currentWidth = 0;
            int i = 0;

            while (i < text.Length)
            {
                char ch = text[i];
                if (ch is '\r' or '\n' or '\0')
                {
                    i++;
                    continue;
                }

                int charCount = 1;
                int glyphWidth;
                if (char.IsHighSurrogate(ch) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    charCount = 2;
                    glyphWidth = 2;
                }
                else
                {
                    glyphWidth = TextWidth.IsWide(ch) ? 2 : 1;
                }

                if (currentWidth > 0 && currentWidth + glyphWidth > maxWidth)
                {
                    result.Add(sb.ToString());
                    sb.Clear();
                    currentWidth = 0;
                }

                sb.Append(text, i, charCount);
                currentWidth += glyphWidth;
                i += charCount;
            }

            if (sb.Length > 0 || result.Count == 0)
            {
                result.Add(sb.ToString());
            }

            return result;
        }

        private static void AppendStyledRunsAndTrackLinks(
            List<StyledRun> runs,
            int lineIndex,
            ref int colCursor,
            List<ColoredSegment> destination,
            List<MarkdownLinkHitbox> hitboxes)
        {
            foreach (StyledRun run in runs)
            {
                if (string.IsNullOrEmpty(run.Text))
                {
                    continue;
                }

                int width = MeasureStringWidth(run.Text);
                destination.Add(new ColoredSegment(
                    run.Text,
                    Fg: run.Style.Fg,
                    Bg: run.Style.Bg,
                    Bold: run.Style.Bold,
                    FallbackFg: run.Style.FallbackFg,
                    FallbackBg: run.Style.FallbackBg,
                    Italic: run.Style.Italic,
                    Underline: run.Style.Underline,
                    Strikethrough: run.Style.Strikethrough));

                if (!string.IsNullOrWhiteSpace(run.Style.LinkUrl) && width > 0)
                {
                    int startCol = colCursor;
                    int endCol = colCursor + width;
                    if (hitboxes.Count > 0 &&
                        hitboxes[^1].LineIndex == lineIndex &&
                        hitboxes[^1].EndColExclusive == startCol &&
                        string.Equals(hitboxes[^1].Url, run.Style.LinkUrl, StringComparison.Ordinal))
                    {
                        hitboxes[^1] = hitboxes[^1] with { EndColExclusive = endCol };
                    }
                    else
                    {
                        hitboxes.Add(new MarkdownLinkHitbox(lineIndex, startCol, endCol, run.Style.LinkUrl));
                    }
                }

                colCursor += width;
            }
        }

        private static int MeasureRunsWidth(IReadOnlyList<StyledRun> runs)
        {
            int total = 0;
            for (int i = 0; i < runs.Count; i++)
            {
                total += MeasureStringWidth(runs[i].Text);
            }
            return total;
        }

        private static int MeasureSegmentsWidth(IReadOnlyList<ColoredSegment> segments)
        {
            int total = 0;
            for (int i = 0; i < segments.Count; i++)
            {
                total += MeasureStringWidth(segments[i].Text);
            }
            return total;
        }

        private static int MeasureStringWidth(string? text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return 0;
            }

            int width = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch is '\r' or '\n' or '\0')
                {
                    continue;
                }

                if (char.IsHighSurrogate(ch) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    width += 2;
                    i++;
                    continue;
                }

                width += TextWidth.IsWide(ch) ? 2 : 1;
            }

            return width;
        }
    }
}
