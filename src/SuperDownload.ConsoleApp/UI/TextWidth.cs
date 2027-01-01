using System;
using System.Collections.Generic;
using System.Text;

namespace SuperDownload.ConsoleApp.UI
{
    /// <summary>
    /// Display-width utilities for terminal rendering with CJK / fullwidth character support.
    /// 终端渲染显示宽度工具类，支持中日韩（CJK）与全角字符宽度计算。
    /// </summary>
    public static class TextWidth
    {
        /// <summary>
        /// Returns true if <paramref name="ch"/> occupies two columns in a standard monospace terminal.
        /// 判断字符在等宽终端中是否占据 2 列宽度（CJK / 全角字符）。
        /// </summary>
        public static bool IsWide(char ch)
        {
            return (ch >= 0x1100 && ch <= 0x115F) ||
                   (ch >= 0x2329 && ch <= 0x232A) ||
                   (ch >= 0x2E80 && ch <= 0xA4CF) ||
                   (ch >= 0xAC00 && ch <= 0xD7A3) ||
                   (ch >= 0xF900 && ch <= 0xFAFF) ||
                   (ch >= 0xFE10 && ch <= 0xFE6F) ||
                   (ch >= 0xFF00 && ch <= 0xFF60) ||
                   (ch >= 0xFFE0 && ch <= 0xFFE6);
        }

        /// <summary>
        /// Measures the terminal display column width of <paramref name="text"/>.
        /// 计算字符串在终端中的总显示列宽。
        /// </summary>
        public static int Measure(string? text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return 0;
            }

            int width = 0;
            foreach (char ch in text)
            {
                if (ch is '\r' or '\n' or '\0')
                {
                    continue;
                }

                width += IsWide(ch) ? 2 : 1;
            }

            return width;
        }

        /// <summary>
        /// Truncates <paramref name="text"/> to at most <paramref name="maxColumns"/> display columns,
        /// optionally padding the right side with spaces to reach exactly <paramref name="maxColumns"/>.
        /// 将字符串截断至不超过 <paramref name="maxColumns"/> 显示列，并可选在右侧补齐空格。
        /// </summary>
        public static string Fit(string? text, int maxColumns, bool padRight = false)
        {
            if (maxColumns <= 0)
            {
                return string.Empty;
            }

            if (string.IsNullOrEmpty(text))
            {
                return padRight ? new string(' ', maxColumns) : string.Empty;
            }

            var sb = new StringBuilder(Math.Min(text.Length, maxColumns));
            int currentWidth = 0;

            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch is '\r' or '\n' or '\0')
                {
                    continue;
                }

                if (char.IsHighSurrogate(ch) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    if (currentWidth + 2 > maxColumns)
                    {
                        break;
                    }

                    sb.Append(ch);
                    sb.Append(text[i + 1]);
                    currentWidth += 2;
                    i++;
                    continue;
                }

                int charWidth = IsWide(ch) ? 2 : 1;
                if (currentWidth + charWidth > maxColumns)
                {
                    break;
                }

                sb.Append(ch);
                currentWidth += charWidth;
            }

            if (padRight && currentWidth < maxColumns)
            {
                sb.Append(' ', maxColumns - currentWidth);
            }

            return sb.ToString();
        }

        /// <summary>
        /// Truncates <paramref name="text"/> and appends <c>…</c> when its display width exceeds <paramref name="maxColumns"/>,
        /// guaranteeing that the returned string's display width is always less than or equal to <paramref name="maxColumns"/>.
        /// 当显示宽度超出 <paramref name="maxColumns"/> 时截断并追加省略号 <c>…</c>，保证结果宽度绝不超过上限。
        /// </summary>
        public static string Ellipsize(string? text, int maxColumns)
        {
            if (maxColumns <= 0 || string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            int totalWidth = 0;
            bool hasLineBreaks = false;
            foreach (char ch in text)
            {
                if (ch is '\r' or '\n' or '\0')
                {
                    hasLineBreaks = true;
                    continue;
                }

                totalWidth += IsWide(ch) ? 2 : 1;
            }

            if (totalWidth <= maxColumns)
            {
                return hasLineBreaks ? Fit(text, maxColumns, padRight: false) : text;
            }

            if (maxColumns == 1)
            {
                return "…";
            }

            string prefix = Fit(text, maxColumns - 1, padRight: false);
            return prefix + "…";
        }

        /// <summary>
        /// Wraps <paramref name="text"/> into lines whose display width does not exceed <paramref name="maxColumns"/>,
        /// preserving explicit <c>\n</c> line breaks and preferring whole parenthetical groups / words on the next line
        /// so dangling closing parentheses or split suffixes are avoided.
        /// 按显示列宽将文本自动换行为多行，保留显式 <c>\n</c> 换行符，并优先将完整括号短语或单词整体移至下一行，避免孤立右括号或断词。
        /// </summary>
        public static IReadOnlyList<string> Wrap(string? text, int maxColumns)
        {
            if (maxColumns <= 0 || string.IsNullOrEmpty(text))
            {
                return Array.Empty<string>();
            }

            var result = new List<string>();
            string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            string[] paragraphs = normalized.Split('\n');

            foreach (string paragraph in paragraphs)
            {
                if (paragraph.Length == 0)
                {
                    result.Add(string.Empty);
                    continue;
                }

                WrapParagraphTokenAware(paragraph, maxColumns, result);
            }

            return result;
        }

        private static void WrapParagraphTokenAware(string paragraph, int maxColumns, List<string> result)
        {
            List<string> tokens = TokenizeForWrap(paragraph);
            var lineBuilder = new StringBuilder();
            int currentWidth = 0;

            foreach (string token in tokens)
            {
                int tokenWidth = Measure(token);

                // Drop leading spaces at the start of a wrapped continuation line.
                if (currentWidth == 0 && string.IsNullOrWhiteSpace(token))
                {
                    continue;
                }

                if (currentWidth > 0 && currentWidth + tokenWidth > maxColumns)
                {
                    // If the token fits cleanly on a new line by itself, move the whole token to the next line.
                    if (tokenWidth <= maxColumns)
                    {
                        result.Add(lineBuilder.ToString().TrimEnd());
                        lineBuilder.Clear();
                        currentWidth = 0;

                        if (string.IsNullOrWhiteSpace(token))
                        {
                            continue;
                        }

                        lineBuilder.Append(token);
                        currentWidth = tokenWidth;
                        continue;
                    }

                    // Token itself exceeds maxColumns: flush current non-empty line first if it already has content,
                    // then hard-wrap the oversized token (e.g. long hash or file path).
                    if (lineBuilder.Length > 0)
                    {
                        result.Add(lineBuilder.ToString().TrimEnd());
                        lineBuilder.Clear();
                        currentWidth = 0;
                    }
                }

                if (tokenWidth > maxColumns)
                {
                    HardWrapInto(token, maxColumns, result, lineBuilder, out currentWidth);
                }
                else
                {
                    lineBuilder.Append(token);
                    currentWidth += tokenWidth;
                }
            }

            if (lineBuilder.Length > 0)
            {
                result.Add(lineBuilder.ToString().TrimEnd());
            }
        }

        private static List<string> TokenizeForWrap(string text)
        {
            var tokens = new List<string>();
            int i = 0;
            int n = text.Length;

            while (i < n)
            {
                char ch = text[i];
                if (ch == '\0')
                {
                    i++;
                    continue;
                }

                // Keep balanced parenthetical groups like "(来源: Companion (SHA256SUMS))" together as one unit.
                if (ch is '(' or '（')
                {
                    int start = i;
                    int depth = 0;
                    while (i < n)
                    {
                        char c = text[i];
                        if (c is '(' or '（') depth++;
                        else if (c is ')' or '）')
                        {
                            depth--;
                            i++;
                            if (depth <= 0)
                            {
                                break;
                            }
                            continue;
                        }

                        i++;
                    }

                    tokens.Add(text[start..i]);
                    continue;
                }

                if (ch == ' ')
                {
                    int start = i;
                    while (i < n && text[i] == ' ')
                    {
                        i++;
                    }

                    tokens.Add(text[start..i]);
                    continue;
                }

                // Regular non-space, non-open-paren run.
                int wordStart = i;
                while (i < n && text[i] != ' ' && text[i] != '(' && text[i] != '（' && text[i] != '\0')
                {
                    i++;
                }

                tokens.Add(text[wordStart..i]);
            }

            return tokens;
        }

        private static void HardWrapInto(
            string text,
            int maxColumns,
            List<string> result,
            StringBuilder lineBuilder,
            out int currentWidth)
        {
            currentWidth = Measure(lineBuilder.ToString());
            foreach (char ch in text)
            {
                if (ch == '\0')
                {
                    continue;
                }

                int charWidth = IsWide(ch) ? 2 : 1;
                if (currentWidth > 0 && currentWidth + charWidth > maxColumns)
                {
                    result.Add(lineBuilder.ToString());
                    lineBuilder.Clear();
                    currentWidth = 0;
                }

                lineBuilder.Append(ch);
                currentWidth += charWidth;

                if (currentWidth >= maxColumns)
                {
                    result.Add(lineBuilder.ToString());
                    lineBuilder.Clear();
                    currentWidth = 0;
                }
            }
        }
    }
}
