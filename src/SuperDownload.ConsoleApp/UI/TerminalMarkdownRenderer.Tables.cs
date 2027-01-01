using System;
using System.Collections.Generic;
using System.Text;

namespace SuperDownload.ConsoleApp.UI
{
    public static partial class TerminalMarkdownRenderer
    {
        private enum TableAlignment
        {
            Left = 0,
            Center = 1,
            Right = 2
        }

        private sealed record MarkdownTable(
            IReadOnlyList<string> Headers,
            IReadOnlyList<TableAlignment> Alignments,
            IReadOnlyList<IReadOnlyList<string>> Rows);

        private static bool TryParseTable(
            string[] lines,
            int startIndex,
            out MarkdownTable table,
            out int consumedLines)
        {
            table = null!;
            consumedLines = 0;

            if (startIndex + 1 >= lines.Length)
            {
                return false;
            }

            string headerLine = lines[startIndex];
            string sepLine = lines[startIndex + 1];
            if (!headerLine.Contains('|') || !sepLine.Contains('|'))
            {
                return false;
            }

            List<string> headers = SplitTableCells(headerLine);
            List<string> sepCells = SplitTableCells(sepLine);
            if (headers.Count == 0 || headers.Count != sepCells.Count)
            {
                return false;
            }

            var alignments = new List<TableAlignment>(sepCells.Count);
            foreach (string sepCell in sepCells)
            {
                if (!TryParseTableAlignment(sepCell, out TableAlignment align))
                {
                    return false;
                }
                alignments.Add(align);
            }

            var rows = new List<IReadOnlyList<string>>();
            int idx = startIndex + 2;
            while (idx < lines.Length)
            {
                string rowLine = lines[idx];
                if (string.IsNullOrWhiteSpace(rowLine) ||
                    !rowLine.Contains('|') ||
                    TryParseFenceOpen(rowLine, out _, out _, out _) ||
                    TryParseAtxHeading(rowLine, out _, out _) ||
                    TryParseBlockquoteLine(rowLine, out _))
                {
                    break;
                }

                List<string> cells = SplitTableCells(rowLine);
                while (cells.Count < headers.Count)
                {
                    cells.Add(string.Empty);
                }
                if (cells.Count > headers.Count)
                {
                    cells.RemoveRange(headers.Count, cells.Count - headers.Count);
                }

                rows.Add(cells);
                idx++;
            }

            table = new MarkdownTable(headers, alignments, rows);
            consumedLines = idx - startIndex;
            return true;
        }

        private static List<string> SplitTableCells(string line)
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith('|'))
            {
                trimmed = trimmed[1..];
            }
            if (trimmed.EndsWith('|') && !(trimmed.Length >= 2 && trimmed[^2] == '\\'))
            {
                trimmed = trimmed[..^1];
            }

            var cells = new List<string>();
            var current = new StringBuilder();
            bool inInlineCode = false;

            for (int i = 0; i < trimmed.Length; i++)
            {
                char ch = trimmed[i];
                if (ch == '\\' && i + 1 < trimmed.Length && trimmed[i + 1] == '|')
                {
                    current.Append('|');
                    i++;
                    continue;
                }

                if (ch == '`')
                {
                    inInlineCode = !inInlineCode;
                    current.Append(ch);
                    continue;
                }

                if (ch == '|' && !inInlineCode)
                {
                    cells.Add(current.ToString().Trim());
                    current.Clear();
                    continue;
                }

                current.Append(ch);
            }

            cells.Add(current.ToString().Trim());
            return cells;
        }

        private static bool TryParseTableAlignment(string cell, out TableAlignment alignment)
        {
            alignment = TableAlignment.Left;
            string s = cell.Trim();
            if (s.Length == 0)
            {
                return false;
            }

            bool leftColon = s.StartsWith(':');
            bool rightColon = s.EndsWith(':');

            int start = leftColon ? 1 : 0;
            int end = rightColon ? s.Length - 1 : s.Length;
            if (end - start < 1)
            {
                return false;
            }

            for (int i = start; i < end; i++)
            {
                if (s[i] != '-')
                {
                    return false;
                }
            }

            alignment = (leftColon, rightColon) switch
            {
                (true, true) => TableAlignment.Center,
                (false, true) => TableAlignment.Right,
                _ => TableAlignment.Left
            };
            return true;
        }

        private static void RenderTable(
            MarkdownTable table,
            int contentWidth,
            IReadOnlyList<ColoredSegment> basePrefix,
            MarkdownRenderOptions options,
            List<IReadOnlyList<ColoredSegment>> outputLines,
            List<MarkdownLinkHitbox> hitboxes)
        {
            int colCount = table.Headers.Count;
            var headerStyle = new InlineStyle(UIColors.Cyan, ConsoleColor.Cyan, Bold: true);
            var cellStyle = DefaultProseStyle;

            var parsedHeaders = new List<StyledRun>[colCount];
            var naturalWidths = new int[colCount];
            for (int c = 0; c < colCount; c++)
            {
                parsedHeaders[c] = ParseInline(table.Headers[c], headerStyle, options);
                naturalWidths[c] = Math.Max(1, MeasureRunsWidth(parsedHeaders[c]));
            }

            var parsedRows = new List<List<StyledRun>[]>(table.Rows.Count);
            foreach (IReadOnlyList<string> row in table.Rows)
            {
                var parsedRow = new List<StyledRun>[colCount];
                for (int c = 0; c < colCount; c++)
                {
                    parsedRow[c] = ParseInline(row[c], cellStyle, options);
                    naturalWidths[c] = Math.Max(naturalWidths[c], MeasureRunsWidth(parsedRow[c]));
                }
                parsedRows.Add(parsedRow);
            }

            // Each column needs "│ " before + " " after, plus trailing "│" => 3 * colCount + 1 chars.
            int borderOverhead = 3 * colCount + 1;
            int availableInner = contentWidth - borderOverhead;
            const int minColWidth = 5;

            if (availableInner < colCount * minColWidth)
            {
                RenderTableAsCompactList(table, parsedHeaders, parsedRows, contentWidth, basePrefix, outputLines, hitboxes);
                return;
            }

            int[] colWidths = AllocateTableColumnWidths(naturalWidths, availableInner, minColWidth);

            // Top border: ┌───┬───┐
            outputLines.Add(BuildTableBorderLine(basePrefix, colWidths, '┌', '┬', '┐'));

            // Header row
            EmitTableRow(
                parsedHeaders,
                colWidths,
                table.Alignments,
                basePrefix,
                outputLines,
                hitboxes);

            // Header separator: ├───┼───┤
            outputLines.Add(BuildTableBorderLine(basePrefix, colWidths, '├', '┼', '┤'));

            // Pre-wrap data rows to see if any row spans multiple lines.
            var wrappedRows = new List<List<List<StyledRun>>[]>(parsedRows.Count);
            bool hasMultiLineDataRow = false;
            foreach (List<StyledRun>[] row in parsedRows)
            {
                var wrappedCells = new List<List<StyledRun>>[colCount];
                for (int c = 0; c < colCount; c++)
                {
                    wrappedCells[c] = WrapRunsOnly(row[c], colWidths[c]);
                    if (wrappedCells[c].Count > 1)
                    {
                        hasMultiLineDataRow = true;
                    }
                }
                wrappedRows.Add(wrappedCells);
            }

            for (int r = 0; r < wrappedRows.Count; r++)
            {
                EmitWrappedTableRow(
                    wrappedRows[r],
                    colWidths,
                    table.Alignments,
                    basePrefix,
                    outputLines,
                    hitboxes);

                if (hasMultiLineDataRow && r < wrappedRows.Count - 1)
                {
                    outputLines.Add(BuildTableBorderLine(basePrefix, colWidths, '├', '┼', '┤'));
                }
            }

            // Bottom border: └───┴───┘
            outputLines.Add(BuildTableBorderLine(basePrefix, colWidths, '└', '┴', '┘'));
        }

        private static int[] AllocateTableColumnWidths(int[] naturalWidths, int availableInner, int minColWidth)
        {
            int colCount = naturalWidths.Length;
            int totalNatural = 0;
            foreach (int w in naturalWidths)
            {
                totalNatural += w;
            }

            var result = new int[colCount];
            if (totalNatural <= availableInner)
            {
                Array.Copy(naturalWidths, result, colCount);
                return result;
            }

            // Water-filling: keep short columns at natural width, distribute remaining budget across wide columns.
            bool[] locked = new bool[colCount];
            int remainingBudget = availableInner;
            int remainingCols = colCount;

            while (remainingCols > 0)
            {
                int fairShare = Math.Max(minColWidth, remainingBudget / remainingCols);
                bool lockedAny = false;
                for (int c = 0; c < colCount; c++)
                {
                    if (!locked[c] && naturalWidths[c] <= fairShare)
                    {
                        result[c] = Math.Max(1, naturalWidths[c]);
                        locked[c] = true;
                        remainingBudget -= result[c];
                        remainingCols--;
                        lockedAny = true;
                    }
                }

                if (!lockedAny)
                {
                    break;
                }
            }

            if (remainingCols > 0)
            {
                int unlockedNaturalSum = 0;
                for (int c = 0; c < colCount; c++)
                {
                    if (!locked[c])
                    {
                        unlockedNaturalSum += naturalWidths[c];
                    }
                }

                int allocated = 0;
                int lastUnlocked = -1;
                for (int c = 0; c < colCount; c++)
                {
                    if (locked[c])
                    {
                        continue;
                    }

                    lastUnlocked = c;
                    int share = unlockedNaturalSum > 0
                        ? (int)Math.Floor((double)naturalWidths[c] / unlockedNaturalSum * remainingBudget)
                        : remainingBudget / remainingCols;
                    result[c] = Math.Max(minColWidth, share);
                    allocated += result[c];
                }

                int delta = remainingBudget - allocated;
                while (delta != 0 && lastUnlocked >= 0)
                {
                    bool changed = false;
                    for (int c = 0; c < colCount && delta != 0; c++)
                    {
                        if (locked[c])
                        {
                            continue;
                        }

                        if (delta > 0)
                        {
                            result[c]++;
                            delta--;
                            changed = true;
                        }
                        else if (result[c] > minColWidth)
                        {
                            result[c]--;
                            delta++;
                            changed = true;
                        }
                    }

                    if (!changed)
                    {
                        break;
                    }
                }
            }

            return result;
        }

        private static IReadOnlyList<ColoredSegment> BuildTableBorderLine(
            IReadOnlyList<ColoredSegment> basePrefix,
            int[] colWidths,
            char left,
            char junction,
            char right)
        {
            var sb = new StringBuilder();
            sb.Append(left);
            for (int c = 0; c < colWidths.Length; c++)
            {
                sb.Append('─', colWidths[c] + 2);
                sb.Append(c == colWidths.Length - 1 ? right : junction);
            }

            var row = new List<ColoredSegment>(basePrefix.Count + 1);
            row.AddRange(basePrefix);
            row.Add(new ColoredSegment(sb.ToString(), UIColors.DarkGray, null, FallbackFg: ConsoleColor.DarkGray));
            return row;
        }

        private static void EmitTableRow(
            List<StyledRun>[] cells,
            int[] colWidths,
            IReadOnlyList<TableAlignment> alignments,
            IReadOnlyList<ColoredSegment> basePrefix,
            List<IReadOnlyList<ColoredSegment>> outputLines,
            List<MarkdownLinkHitbox> hitboxes)
        {
            var wrappedCells = new List<List<StyledRun>>[cells.Length];
            for (int c = 0; c < cells.Length; c++)
            {
                wrappedCells[c] = WrapRunsOnly(cells[c], colWidths[c]);
            }

            EmitWrappedTableRow(wrappedCells, colWidths, alignments, basePrefix, outputLines, hitboxes);
        }

        private static void EmitWrappedTableRow(
            List<List<StyledRun>>[] wrappedCells,
            int[] colWidths,
            IReadOnlyList<TableAlignment> alignments,
            IReadOnlyList<ColoredSegment> basePrefix,
            List<IReadOnlyList<ColoredSegment>> outputLines,
            List<MarkdownLinkHitbox> hitboxes)
        {
            int rowHeight = 1;
            for (int c = 0; c < wrappedCells.Length; c++)
            {
                if (wrappedCells[c].Count > rowHeight)
                {
                    rowHeight = wrappedCells[c].Count;
                }
            }

            for (int subRow = 0; subRow < rowHeight; subRow++)
            {
                int lineIndex = outputLines.Count;
                var segs = new List<ColoredSegment>(basePrefix.Count + colWidths.Length * 4 + 2);
                segs.AddRange(basePrefix);
                int colCursor = MeasureSegmentsWidth(basePrefix);

                for (int c = 0; c < colWidths.Length; c++)
                {
                    segs.Add(new ColoredSegment("│ ", UIColors.DarkGray, null, FallbackFg: ConsoleColor.DarkGray));
                    colCursor += 2;

                    List<StyledRun> cellRuns = subRow < wrappedCells[c].Count
                        ? wrappedCells[c][subRow]
                        : [];
                    int cellWidth = MeasureRunsWidth(cellRuns);
                    int padTotal = Math.Max(0, colWidths[c] - cellWidth);
                    int padLeft = alignments[c] switch
                    {
                        TableAlignment.Right => padTotal,
                        TableAlignment.Center => padTotal / 2,
                        _ => 0
                    };
                    int padRight = padTotal - padLeft;

                    if (padLeft > 0)
                    {
                        segs.Add(new ColoredSegment(new string(' ', padLeft), UIColors.White, null, FallbackFg: ConsoleColor.White));
                        colCursor += padLeft;
                    }

                    AppendStyledRunsAndTrackLinks(cellRuns, lineIndex, ref colCursor, segs, hitboxes);

                    if (padRight > 0)
                    {
                        segs.Add(new ColoredSegment(new string(' ', padRight), UIColors.White, null, FallbackFg: ConsoleColor.White));
                        colCursor += padRight;
                    }

                    segs.Add(new ColoredSegment(" ", UIColors.DarkGray, null, FallbackFg: ConsoleColor.DarkGray));
                    colCursor += 1;
                }

                segs.Add(new ColoredSegment("│", UIColors.DarkGray, null, FallbackFg: ConsoleColor.DarkGray));
                outputLines.Add(segs);
            }
        }

        private static void RenderTableAsCompactList(
            MarkdownTable table,
            List<StyledRun>[] parsedHeaders,
            List<List<StyledRun>[]> parsedRows,
            int contentWidth,
            IReadOnlyList<ColoredSegment> basePrefix,
            List<IReadOnlyList<ColoredSegment>> outputLines,
            List<MarkdownLinkHitbox> hitboxes)
        {
            for (int r = 0; r < parsedRows.Count; r++)
            {
                if (r > 0)
                {
                    outputLines.Add(basePrefix.Count > 0 ? [.. basePrefix] : Array.Empty<ColoredSegment>());
                }

                for (int c = 0; c < table.Headers.Count; c++)
                {
                    var combined = new List<StyledRun>(parsedHeaders[c].Count + 1 + parsedRows[r][c].Count);
                    combined.AddRange(parsedHeaders[c]);
                    combined.Add(new StyledRun(": ", new InlineStyle(UIColors.DarkGray, ConsoleColor.DarkGray)));
                    combined.AddRange(parsedRows[r][c]);

                    var bulletPrefix = new List<ColoredSegment>(basePrefix.Count + 1);
                    bulletPrefix.AddRange(basePrefix);
                    bulletPrefix.Add(new ColoredSegment(c == 0 ? "• " : "  ", UIColors.Cyan, null, FallbackFg: ConsoleColor.Cyan));

                    var contPrefix = new List<ColoredSegment>(basePrefix.Count + 1);
                    contPrefix.AddRange(basePrefix);
                    contPrefix.Add(new ColoredSegment("  ", UIColors.Gray, null, FallbackFg: ConsoleColor.Gray));

                    int totalLineWidth = MeasureSegmentsWidth(basePrefix) + contentWidth;
                    EmitWrappedRuns(combined, totalLineWidth, bulletPrefix, contPrefix, outputLines, hitboxes);
                }
            }
        }
    }
}
