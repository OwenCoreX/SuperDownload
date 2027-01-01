using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.Core.Helpers;
using SuperDownload.Core.Models;

namespace SuperDownload.ConsoleApp.UI
{
    public static partial class ConfirmScreen
    {
        private static readonly Regex AnsiEscapeRegex = new(
            @"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\)|[@-Z\\-_])",
            RegexOptions.Compiled);

        private static readonly Regex FallbackFilenameStarRegex = new(
            @"filename\*\s*=\s*(?:[^']*''\s*)?([^;\r\n]+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex FallbackFilenameRegex = new(
            @"(?:^|;\s*)filename\s*=\s*(?:""([^""]*)""|([^;\r\n]+))",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static void EnterDetailsView(RenderState state)
        {
            state.SavedMainScrollOffset = state.ScrollOffset;
            state.ScrollOffset = 0;
            state.StatusMessage = null;
            state.StatusIsError = false;
            state.IsViewingDetails = true;
        }

        private static void ExitDetailsView(RenderState state)
        {
            state.IsViewingDetails = false;
            state.ScrollOffset = state.SavedMainScrollOffset;
            state.StatusMessage = null;
            state.StatusIsError = false;
        }

        private static void CopyDetailsToClipboard(HttpHeadRequestItem probe, ConsoleStrings strings, RenderState state)
        {
            string payload = BuildDetailsCopyText(probe);
            if (string.IsNullOrWhiteSpace(payload))
            {
                state.StatusMessage = strings.ConfirmDetailsEmptyNotice;
                state.StatusIsError = true;
                return;
            }

            if (ClipboardHelper.TrySetText(payload))
            {
                state.StatusMessage = strings.ConfirmDetailsCopiedNotice;
                state.StatusIsError = false;
            }
            else
            {
                state.StatusMessage = strings.ConfirmDetailsCopyFailedNotice;
                state.StatusIsError = true;
            }
        }

        internal static string BuildDetailsCopyText(HttpHeadRequestItem probe)
        {
            var sb = new StringBuilder();

            if (!string.IsNullOrWhiteSpace(probe.HttpStatusLine))
            {
                sb.AppendLine(probe.HttpStatusLine);
            }
            else if (probe.HttpStatusCodeInt > 0)
            {
                string ver = probe.HttpVersion != null ? FormatHttpVersion(probe.HttpVersion) : "1.1";
                sb.AppendLine($"HTTP/{ver} {probe.HttpStatusCodeInt} {probe.HttpStatusCode}");
            }

            if (probe.ResponseHeaders.Count > 0 || probe.ContentHeaders.Count > 0)
            {
                if (sb.Length > 0)
                {
                    sb.AppendLine();
                }

                sb.AppendLine("[HttpResponseMessage.Headers]");
                if (probe.ResponseHeaders.Count == 0)
                {
                    sb.AppendLine("(None)");
                }
                else
                {
                    foreach (var header in probe.ResponseHeaders)
                    {
                        foreach (string value in ExpandHeaderValues(header.Key, header.Value))
                        {
                            sb.AppendLine($"{header.Key}: {value}");
                        }
                    }
                }

                sb.AppendLine();
                sb.AppendLine("[HttpResponseMessage.Content.Headers]");
                if (probe.ContentHeaders.Count == 0)
                {
                    sb.AppendLine("(None)");
                }
                else
                {
                    foreach (var header in probe.ContentHeaders)
                    {
                        foreach (string value in ExpandHeaderValues(header.Key, header.Value))
                        {
                            sb.AppendLine($"{header.Key}: {value}");
                        }
                    }
                }
            }
            else if (!string.IsNullOrWhiteSpace(probe.HttpHeadersString))
            {
                sb.Clear();
                sb.AppendLine(probe.HttpHeadersString);
            }

            return sb.ToString().TrimEnd();
        }

        internal static List<IReadOnlyList<ColoredSegment>> BuildDetailsContentLines(
            HttpHeadRequestItem probe,
            ConsoleStrings strings,
            int width,
            bool maskSensitiveData = true)
        {
            var lines = new List<IReadOnlyList<ColoredSegment>>
            {
                Array.Empty<ColoredSegment>()
            };

            int safeWidth = Math.Max(20, width);

            // 1. Overview Section (Status Line + Final URL + Remote IP)
            AddDetailsSectionHeader(lines, strings.ConfirmDetailsSectionOverview, safeWidth);

            string statusLine = !string.IsNullOrWhiteSpace(probe.HttpStatusLine)
                ? probe.HttpStatusLine.Trim()
                : probe.HttpStatusCodeInt > 0
                    ? $"HTTP/{(probe.HttpVersion != null ? FormatHttpVersion(probe.HttpVersion) : "1.1")} {probe.HttpStatusCodeInt} {probe.HttpStatusCode}"
                    : string.Empty;

            if (!string.IsNullOrWhiteSpace(statusLine))
            {
                lines.Add(HighlightStatusLine(SanitizeHeaderText(statusLine), probe.HttpStatusCodeInt, safeWidth));
            }

            int overviewLabelWidth = strings.IsZh ? 10 : 12;

            string effectiveUrl = !string.IsNullOrWhiteSpace(probe.FinalUrl) ? probe.FinalUrl : (probe.Url ?? string.Empty);
            if (!string.IsNullOrWhiteSpace(effectiveUrl))
            {
                string displayedEffectiveUrl = maskSensitiveData
                    ? UrlCredentialMasker.MaskSensitiveUrl(effectiveUrl)
                    : effectiveUrl;
                AddOverviewWrappedField(
                    lines,
                    strings.ConfirmLabelFinalUrl,
                    SanitizeHeaderText(displayedEffectiveUrl),
                    overviewLabelWidth,
                    safeWidth,
                    UIColors.Cyan,
                    ConsoleColor.Cyan);
            }

            string ipVal = FormatRemoteIpValue(probe.RemoteIp, probe.ServerLocation);
            if (!string.IsNullOrWhiteSpace(ipVal))
            {
                AddOverviewWrappedField(
                    lines,
                    strings.ConfirmDetailsLabelRemoteIp,
                    SanitizeHeaderText(ipVal),
                    overviewLabelWidth,
                    safeWidth,
                    UIColors.Gray,
                    ConsoleColor.Gray);
            }

            bool hasStructuredHeaders = probe.ResponseHeaders.Count > 0 || probe.ContentHeaders.Count > 0;
            if (!hasStructuredHeaders)
            {
                lines.Add(Array.Empty<ColoredSegment>());
                if (!string.IsNullOrWhiteSpace(probe.HttpHeadersString))
                {
                    AddDetailsSectionHeader(lines, strings.ConfirmDetailsSectionRawHeaders, safeWidth);
                    bool skippedLeadingStatusLine = false;
                    foreach (string rawLine in probe.HttpHeadersString.Split('\n'))
                    {
                        string trimmed = rawLine.TrimEnd('\r').Trim();
                        if (string.IsNullOrWhiteSpace(trimmed))
                        {
                            continue;
                        }

                        // Avoid duplicating the HTTP status line already displayed in the Overview section.
                        if (!skippedLeadingStatusLine &&
                            !string.IsNullOrWhiteSpace(statusLine) &&
                            trimmed.StartsWith("HTTP/", StringComparison.OrdinalIgnoreCase))
                        {
                            skippedLeadingStatusLine = true;
                            continue;
                        }

                        skippedLeadingStatusLine = true;

                        int colon = trimmed.IndexOf(':');
                        if (colon > 0)
                        {
                            string key = trimmed[..colon].Trim();
                            string val = trimmed[(colon + 1)..].Trim();
                            AddHighlightedHeaderEntry(lines, key, val, safeWidth, strings, maskSensitiveData);
                        }
                        else
                        {
                            string safeLine = SanitizeHeaderText(trimmed);
                            foreach (string wrapped in TextWidth.Wrap(safeLine, Math.Max(12, safeWidth - 2)))
                            {
                                lines.Add(
                                [
                                    new ColoredSegment("  "),
                                    new ColoredSegment(wrapped, Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray)
                                ]);
                            }
                        }
                    }
                }
                else
                {
                    lines.Add(
                    [
                        new ColoredSegment("  " + strings.ConfirmDetailsEmptyNotice, Fg: UIColors.Yellow, FallbackFg: ConsoleColor.Yellow)
                    ]);
                }

                lines.Add(Array.Empty<ColoredSegment>());
                return lines;
            }

            // 2. HttpResponseMessage.Headers
            lines.Add(Array.Empty<ColoredSegment>());
            AddDetailsSectionHeader(lines, strings.ConfirmDetailsSectionResponseHeaders(probe.ResponseHeaders.Count), safeWidth);
            if (probe.ResponseHeaders.Count == 0)
            {
                lines.Add([new ColoredSegment("  " + strings.ConfirmDetailsEmptyGroup, Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray)]);
            }
            else
            {
                foreach (var header in probe.ResponseHeaders)
                {
                    foreach (string value in ExpandHeaderValues(header.Key, header.Value))
                    {
                        AddHighlightedHeaderEntry(lines, header.Key, value, safeWidth, strings, maskSensitiveData);
                    }
                }
            }

            // 3. HttpResponseMessage.Content.Headers
            lines.Add(Array.Empty<ColoredSegment>());
            AddDetailsSectionHeader(lines, strings.ConfirmDetailsSectionContentHeaders(probe.ContentHeaders.Count), safeWidth);
            if (probe.ContentHeaders.Count == 0)
            {
                lines.Add([new ColoredSegment("  " + strings.ConfirmDetailsEmptyGroup, Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray)]);
            }
            else
            {
                foreach (var header in probe.ContentHeaders)
                {
                    foreach (string value in ExpandHeaderValues(header.Key, header.Value))
                    {
                        AddHighlightedHeaderEntry(lines, header.Key, value, safeWidth, strings, maskSensitiveData);
                    }
                }
            }

            lines.Add(Array.Empty<ColoredSegment>());
            return lines;
        }

        internal static string FormatRemoteIpValue(string? remoteIp, string? serverLocation)
        {
            string ip = remoteIp?.Trim() ?? string.Empty;
            string loc = StripOuterParentheses(serverLocation);

            if (!string.IsNullOrEmpty(ip) && !string.IsNullOrEmpty(loc))
            {
                return $"{ip} ({loc})";
            }

            if (!string.IsNullOrEmpty(ip))
            {
                return ip;
            }

            return loc;
        }

        private static string StripOuterParentheses(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return string.Empty;
            }

            string s = text.Trim();
            while (s.Length >= 2 &&
                   ((s[0] == '(' && s[^1] == ')') || (s[0] == '（' && s[^1] == '）')))
            {
                s = s[1..^1].Trim();
            }

            return s;
        }

        internal static string SanitizeHeaderText(string? text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            string withoutAnsi = AnsiEscapeRegex.Replace(text, string.Empty);
            var sb = new StringBuilder(withoutAnsi.Length);
            foreach (char ch in withoutAnsi)
            {
                if (ch is '\t' or '\r' or '\n')
                {
                    sb.Append(' ');
                }
                else if (!char.IsControl(ch))
                {
                    sb.Append(ch);
                }
            }

            return sb.ToString();
        }

        private static IEnumerable<string> ExpandHeaderValues(string key, IReadOnlyList<string> values)
        {
            if (values == null || values.Count == 0)
            {
                yield return string.Empty;
                yield break;
            }

            // RFC 6265: Set-Cookie headers must not be folded with commas because Expires contains commas.
            if (key.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase))
            {
                foreach (string v in values)
                {
                    yield return v ?? string.Empty;
                }

                yield break;
            }

            yield return string.Join(", ", values);
        }

        private static void AddOverviewWrappedField(
            List<IReadOnlyList<ColoredSegment>> lines,
            string label,
            string value,
            int labelColWidth,
            int totalWidth,
            Rgb fg,
            ConsoleColor fallbackFg)
        {
            const int leftIndent = 2;
            int prefixCols = leftIndent + labelColWidth + 2; // "  " + label + ": "
            int valueWidth = Math.Max(12, totalWidth - prefixCols);
            string paddedLabel = TextWidth.Fit(label, labelColWidth, padRight: true) + ": ";

            IReadOnlyList<string> wrapped = TextWidth.Wrap(value, valueWidth);
            if (wrapped.Count == 0)
            {
                lines.Add(
                [
                    new ColoredSegment("  "),
                    new ColoredSegment(paddedLabel, Fg: UIColors.HtopCyan, Bold: true, FallbackFg: ConsoleColor.Cyan)
                ]);
                return;
            }

            for (int i = 0; i < wrapped.Count; i++)
            {
                if (i == 0)
                {
                    lines.Add(
                    [
                        new ColoredSegment("  "),
                        new ColoredSegment(paddedLabel, Fg: UIColors.HtopCyan, Bold: true, FallbackFg: ConsoleColor.Cyan),
                        new ColoredSegment(wrapped[i], Fg: fg, FallbackFg: fallbackFg)
                    ]);
                }
                else
                {
                    lines.Add(
                    [
                        new ColoredSegment(new string(' ', prefixCols)),
                        new ColoredSegment(wrapped[i], Fg: fg, FallbackFg: fallbackFg)
                    ]);
                }
            }
        }

        private static void AddDetailsSectionHeader(List<IReadOnlyList<ColoredSegment>> lines, string title, int width)
        {
            string prefix = $"── {title} ";
            int prefixCols = TextWidth.Measure(prefix);
            int tailLen = Math.Max(0, width - prefixCols);
            var segs = new List<ColoredSegment>(3)
            {
                new("── ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                new(title, Fg: UIColors.Yellow, Bold: true, FallbackFg: ConsoleColor.Yellow)
            };

            if (tailLen > 0)
            {
                segs.Add(new ColoredSegment(" " + new string('─', tailLen), Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray));
            }

            lines.Add(segs);
        }

        private static IReadOnlyList<ColoredSegment> HighlightStatusLine(string statusLine, int statusCode, int width)
        {
            string[] parts = statusLine.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                return [new ColoredSegment("  " + TextWidth.Ellipsize(statusLine, Math.Max(1, width - 2)), Fg: UIColors.White, Bold: true, FallbackFg: ConsoleColor.White)];
            }

            int effectiveCode = statusCode > 0
                ? statusCode
                : int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) ? parsed : 0;

            (Rgb codeColor, ConsoleColor codeFallback) = effectiveCode switch
            {
                >= 200 and < 300 => (UIColors.BrightGreen, ConsoleColor.Green),
                >= 300 and < 400 => (UIColors.Yellow, ConsoleColor.Yellow),
                >= 400 => (UIColors.Red, ConsoleColor.Red),
                _ => (UIColors.White, ConsoleColor.White)
            };

            var segs = new List<ColoredSegment>
            {
                new("  ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                new(parts[0], Fg: UIColors.HtopCyan, Bold: true, FallbackFg: ConsoleColor.Cyan),
                new(" ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                new(parts[1], Fg: codeColor, Bold: true, FallbackFg: codeFallback)
            };

            if (parts.Length >= 3)
            {
                segs.Add(new ColoredSegment(" " + parts[2], Fg: codeColor, FallbackFg: codeFallback));
            }

            return segs;
        }

        private static void AddHighlightedHeaderEntry(
            List<IReadOnlyList<ColoredSegment>> lines,
            string key,
            string value,
            int width,
            ConsoleStrings strings,
            bool maskSensitiveData)
        {
            string safeKey = SanitizeHeaderText(key);
            string safeValue = SanitizeHeaderText(value);
            if (maskSensitiveData && safeKey.Equals("Location", StringComparison.OrdinalIgnoreCase))
            {
                safeValue = UrlCredentialMasker.MaskSensitiveUrl(safeValue);
            }
            string displayValue = string.IsNullOrEmpty(safeValue) ? "-" : safeValue;

            (Rgb keyColor, ConsoleColor keyFallback, Rgb valColor, ConsoleColor valFallback) = ClassifyHeaderColors(safeKey);

            string keyPrefix = $"  {safeKey}";
            int keyCols = TextWidth.Measure(keyPrefix) + 2; // ": "
            int firstLineBudget = width - keyCols;

            if (firstLineBudget < 16)
            {
                // Header name is too wide for this terminal width: place key on its own line and wrap value below.
                lines.Add(
                [
                    new ColoredSegment(TextWidth.Ellipsize(keyPrefix, Math.Max(1, width - 1)), Fg: keyColor, Bold: true, FallbackFg: keyFallback),
                    new ColoredSegment(":", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray)
                ]);

                int indentedBudget = Math.Max(12, width - 4);
                IReadOnlyList<string> wrapped = TextWidth.Wrap(displayValue, indentedBudget);
                if (wrapped.Count == 0)
                {
                    wrapped = ["-"];
                }

                foreach (string wLine in wrapped)
                {
                    lines.Add(
                    [
                        new ColoredSegment("    "),
                        new ColoredSegment(wLine, Fg: valColor, FallbackFg: valFallback)
                    ]);
                }
            }
            else
            {
                int contIndent = Math.Min(keyCols, Math.Max(4, width / 3));
                int contBudget = Math.Max(12, width - contIndent);
                IReadOnlyList<string> wrappedValues = WrapWithFirstLineBudget(displayValue, firstLineBudget, contBudget);
                if (wrappedValues.Count == 0)
                {
                    wrappedValues = ["-"];
                }

                for (int i = 0; i < wrappedValues.Count; i++)
                {
                    if (i == 0)
                    {
                        lines.Add(
                        [
                            new ColoredSegment(keyPrefix, Fg: keyColor, Bold: true, FallbackFg: keyFallback),
                            new ColoredSegment(": ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                            new ColoredSegment(wrappedValues[i], Fg: valColor, FallbackFg: valFallback)
                        ]);
                    }
                    else
                    {
                        lines.Add(
                        [
                            new ColoredSegment(new string(' ', contIndent)),
                            new ColoredSegment(wrappedValues[i], Fg: valColor, FallbackFg: valFallback)
                        ]);
                    }
                }
            }

            // Parsed human-readable annotation line if applicable
            string? parsedHint = TryParseHeaderAnnotation(safeKey, safeValue, strings);
            if (!string.IsNullOrWhiteSpace(parsedHint))
            {
                int hintBudget = Math.Max(12, width - 6);
                IReadOnlyList<string> wrappedHint = TextWidth.Wrap(parsedHint, hintBudget);
                for (int i = 0; i < wrappedHint.Count; i++)
                {
                    string prefix = i == 0 ? "    ↳ " : "      ";
                    lines.Add(
                    [
                        new ColoredSegment(prefix, Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                        new ColoredSegment(wrappedHint[i], Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray)
                    ]);
                }
            }
        }

        private static IReadOnlyList<string> WrapWithFirstLineBudget(string text, int firstLineBudget, int continuationBudget)
        {
            if (TextWidth.Measure(text) <= firstLineBudget || firstLineBudget == continuationBudget)
            {
                return TextWidth.Wrap(text, firstLineBudget);
            }

            IReadOnlyList<string> firstPass = TextWidth.Wrap(text, firstLineBudget);
            if (firstPass.Count <= 1)
            {
                return firstPass;
            }

            string firstLine = firstPass[0];
            // Re-wrap the remaining text using the wider continuationBudget.
            int consumedChars = firstLine.Length;
            string remainder = consumedChars < text.Length
                ? text[consumedChars..].TrimStart()
                : string.Empty;

            if (string.IsNullOrEmpty(remainder))
            {
                return [firstLine];
            }

            var result = new List<string>(firstPass.Count) { firstLine };
            result.AddRange(TextWidth.Wrap(remainder, continuationBudget));
            return result;
        }

        private static (Rgb KeyFg, ConsoleColor KeyFallback, Rgb ValFg, ConsoleColor ValFallback) ClassifyHeaderColors(string key)
        {
            if (key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Content-Range", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Accept-Ranges", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Content-Disposition", StringComparison.OrdinalIgnoreCase))
            {
                return (UIColors.BrightGreen, ConsoleColor.Green, UIColors.White, ConsoleColor.White);
            }

            if (key.Equals("ETag", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Content-MD5", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Digest", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Repr-Digest", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Last-Modified", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Date", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Expires", StringComparison.OrdinalIgnoreCase))
            {
                return (UIColors.Yellow, ConsoleColor.Yellow, UIColors.White, ConsoleColor.White);
            }

            if (key.Equals("Cache-Control", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Age", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Server", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Via", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Location", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("CF-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("X-Cache", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("x-ms-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("x-amz-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("x-oss-", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("x-cos-", StringComparison.OrdinalIgnoreCase))
            {
                return (UIColors.Cyan, ConsoleColor.Cyan, UIColors.White, ConsoleColor.White);
            }

            if (key.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Retry-After", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Strict-Transport-Security", StringComparison.OrdinalIgnoreCase))
            {
                return (UIColors.Orange, ConsoleColor.DarkYellow, UIColors.White, ConsoleColor.White);
            }

            return (UIColors.HtopCyan, ConsoleColor.Cyan, UIColors.White, ConsoleColor.White);
        }

        internal static string? TryParseHeaderAnnotation(string key, string value, ConsoleStrings strings)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            if (key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) &&
                long.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long len) &&
                len >= 0)
            {
                return strings.T(
                    $"File size: {FileHelper.ToReadableFileSize(len)} ({len:N0} bytes)",
                    $"文件大小: {FileHelper.ToReadableFileSize(len)}（{len:N0} 字节）",
                    $"檔案大小: {FileHelper.ToReadableFileSize(len)}（{len:N0} 位元組）");
            }

            if (key.Equals("Accept-Ranges", StringComparison.OrdinalIgnoreCase))
            {
                if (value.Contains("bytes", StringComparison.OrdinalIgnoreCase))
                {
                    return strings.T(
                        "Supports byte-range requests (multi-threaded chunking & resume enabled)",
                        "支持字节范围请求（可多线程分块与断点续传）",
                        "支援位元組範圍請求（可多執行緒分塊與斷點續傳）");
                }

                if (value.Contains("none", StringComparison.OrdinalIgnoreCase))
                {
                    return strings.T(
                        "Server explicitly disables Range requests (single-stream only)",
                        "服务端明确禁用 Range 分片（仅支持单流下载）",
                        "伺服器明確停用 Range 分片（僅支援單流下載）");
                }
            }

            if (key.Equals("ETag", StringComparison.OrdinalIgnoreCase))
            {
                bool isWeak = value.TrimStart().StartsWith("W/", StringComparison.OrdinalIgnoreCase);
                return isWeak
                    ? strings.T(
                        "Weak validator (W/): byte-for-byte identity not guaranteed",
                        "弱校验标识 (W/)：仅表示语义等价，不保证逐字节一致",
                        "弱校驗識別 (W/)：僅表示語意等價，不保證逐位元組一致")
                    : strings.T(
                        "Strong validator: safe for strict resume & integrity consistency checks",
                        "强校验标识：可用于断点续传与远端文件一致性严格校验",
                        "強校驗識別：可用於斷點續傳與遠端檔案一致性嚴格校驗");
            }

            if (key.Equals("Content-Disposition", StringComparison.OrdinalIgnoreCase))
            {
                return TryParseContentDispositionAnnotation(value, strings);
            }

            if (key.Equals("Content-MD5", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    byte[] raw = Convert.FromBase64String(value.Trim());
                    if (raw.Length == 16)
                    {
                        string hex = Convert.ToHexStringLower(raw);
                        return strings.T(
                            $"Base64 MD5 -> Hex: {hex}",
                            $"Base64 MD5 解码 -> Hex: {hex}",
                            $"Base64 MD5 解碼 -> Hex: {hex}");
                    }
                }
                catch
                {
                    // Ignore malformed Base64
                }
            }

            if (key.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase))
            {
                string trimmedEncoding = value.Trim();
                return trimmedEncoding.Equals("identity", StringComparison.OrdinalIgnoreCase)
                    ? strings.T("Uncompressed raw bytes", "未压缩原始字节流", "未壓縮原始位元組串流")
                    : strings.T(
                        $"Compressed transfer ({trimmedEncoding}); chunk byte-offsets may not align",
                        $"压缩传输（{trimmedEncoding}）；分块字节偏移可能无法直接对齐",
                        $"壓縮傳輸（{trimmedEncoding}）；分塊位元組偏移可能無法直接對齊");
            }

            if (key.Equals("Date", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Last-Modified", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Expires", StringComparison.OrdinalIgnoreCase))
            {
                string trimmedDate = value.Trim();
                if (key.Equals("Expires", StringComparison.OrdinalIgnoreCase) &&
                    (trimmedDate == "0" || trimmedDate == "-1"))
                {
                    return strings.T(
                        "Already expired (do not cache)",
                        "已立即过期（不缓存）",
                        "已立即過期（不快取）");
                }

                if (DateTimeOffset.TryParse(trimmedDate, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset dto))
                {
                    string local = dto.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss (zzz)", CultureInfo.InvariantCulture);
                    return strings.T(
                        $"Local time: {local}",
                        $"本地时间: {local}",
                        $"本機時間: {local}");
                }
            }

            if (key.Equals("Cache-Control", StringComparison.OrdinalIgnoreCase))
            {
                return ParseCacheControlAnnotation(value, strings);
            }

            if (key.Equals("Age", StringComparison.OrdinalIgnoreCase) &&
                long.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long ageSec) &&
                ageSec >= 0)
            {
                return strings.T(
                    $"Cached in proxy/CDN for {FormatDurationCompact(ageSec, strings)}",
                    $"已在代理/CDN 缓存 {FormatDurationCompact(ageSec, strings)}",
                    $"已在代理/CDN 快取 {FormatDurationCompact(ageSec, strings)}");
            }

            if (key.Equals("CF-RAY", StringComparison.OrdinalIgnoreCase))
            {
                int dash = value.LastIndexOf('-');
                if (dash > 0 && dash < value.Length - 1)
                {
                    string pop = value[(dash + 1)..].Trim();
                    return strings.T(
                        $"Cloudflare edge node (POP): {pop}",
                        $"Cloudflare 边缘节点 (POP): {pop}",
                        $"Cloudflare 邊緣節點 (POP): {pop}");
                }
            }

            if (key.Equals("CF-Cache-Status", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("X-Cache", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("X-Cache-Status", StringComparison.OrdinalIgnoreCase))
            {
                return TryParseCacheStatusAnnotation(value, strings);
            }

            if (key.Equals("Server", StringComparison.OrdinalIgnoreCase))
            {
                if (value.Contains("Azure-Blob", StringComparison.OrdinalIgnoreCase))
                {
                    return strings.T("Microsoft Azure Blob Storage", "微软 Azure Blob 对象存储", "微軟 Azure Blob 物件儲存");
                }

                if (value.Contains("AmazonS3", StringComparison.OrdinalIgnoreCase))
                {
                    return strings.T("Amazon S3 Object Storage", "亚马逊 Amazon S3 对象存储", "亞馬遜 Amazon S3 物件儲存");
                }

                if (value.Contains("cloudflare", StringComparison.OrdinalIgnoreCase))
                {
                    return strings.T("Cloudflare CDN Edge", "Cloudflare CDN 边缘节点", "Cloudflare CDN 邊緣節點");
                }
            }

            if (key.Equals("x-ms-blob-type", StringComparison.OrdinalIgnoreCase))
            {
                return strings.T(
                    $"Azure Blob storage type: {value}",
                    $"Azure Blob 存储类型: {value}",
                    $"Azure Blob 儲存類型: {value}");
            }

            if (key.Equals("Link", StringComparison.OrdinalIgnoreCase) &&
                value.Contains("duplicate", StringComparison.OrdinalIgnoreCase))
            {
                return strings.T(
                    "RFC 6249 mirror link(s) advertised by server",
                    "服务端宣告的 RFC 6249 等价镜像源链接",
                    "伺服器宣告的 RFC 6249 等價鏡像來源連結");
            }

            return null;
        }

        private static string? TryParseContentDispositionAnnotation(string value, ConsoleStrings strings)
        {
            string? dispositionType = null;
            string? decodedName = null;

            if (ContentDispositionHeaderValue.TryParse(value, out ContentDispositionHeaderValue? disp))
            {
                dispositionType = disp.DispositionType;
                if (!string.IsNullOrWhiteSpace(disp.FileNameStar))
                {
                    // FileNameStar is already RFC 5987 percent-decoded by .NET; do not double-decode or convert '+' to space.
                    decodedName = disp.FileNameStar.Trim();
                }
                else if (!string.IsNullOrWhiteSpace(disp.FileName))
                {
                    decodedName = SafePercentDecodeFileName(disp.FileName.Trim().Trim('"'));
                }
            }
            else
            {
                // Fallback for non-standard headers (e.g., unquoted UTF-8/CJK filenames).
                int semi = value.IndexOf(';');
                dispositionType = (semi >= 0 ? value[..semi] : value).Trim();

                Match starMatch = FallbackFilenameStarRegex.Match(value);
                if (starMatch.Success)
                {
                    decodedName = SafePercentDecodeFileName(starMatch.Groups[1].Value.Trim().Trim('"'));
                }
                else
                {
                    Match nameMatch = FallbackFilenameRegex.Match(value);
                    if (nameMatch.Success)
                    {
                        string rawName = nameMatch.Groups[1].Success
                            ? nameMatch.Groups[1].Value
                            : nameMatch.Groups[2].Value;
                        decodedName = SafePercentDecodeFileName(rawName.Trim().Trim('"'));
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(dispositionType) && string.IsNullOrWhiteSpace(decodedName))
            {
                return null;
            }

            string typeDesc = dispositionType?.ToLowerInvariant() switch
            {
                "attachment" => strings.T("Attachment download", "作为附件下载", "作為附件下載"),
                "inline" => strings.T("Inline display", "内联显示", "內嵌顯示"),
                null or "" => strings.T("Inline display", "内联显示", "內嵌顯示"),
                _ => dispositionType
            };

            return !string.IsNullOrWhiteSpace(decodedName)
                ? strings.T(
                    $"{typeDesc}, filename = \"{decodedName}\"",
                    $"{typeDesc}，解析文件名 = \"{decodedName}\"",
                    $"{typeDesc}，解析檔名 = \"{decodedName}\"")
                : typeDesc;
        }

        private static string SafePercentDecodeFileName(string raw)
        {
            if (string.IsNullOrEmpty(raw) || !raw.Contains('%'))
            {
                return raw;
            }

            try
            {
                // Uri.UnescapeDataString decodes %XX without corrupting literal '+' characters into spaces.
                return Uri.UnescapeDataString(raw);
            }
            catch
            {
                return raw;
            }
        }

        private static string? TryParseCacheStatusAnnotation(string value, ConsoleStrings strings)
        {
            string[] hops = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (hops.Length == 0)
            {
                return null;
            }

            // For multi-hop CDN chains (e.g. "MISS from origin-shield, HIT from edge"), inspect the final edge hop
            // while summarizing multi-tier behavior accurately.
            string lastHop = hops[^1];
            string? edgeStatus = ExtractCacheToken(lastHop);

            if (hops.Length > 1)
            {
                int hitCount = 0;
                int missCount = 0;
                foreach (string hop in hops)
                {
                    string? tok = ExtractCacheToken(hop);
                    if (tok == "HIT") hitCount++;
                    else if (tok == "MISS") missCount++;
                }

                if (edgeStatus != null)
                {
                    string edgeText = edgeStatus switch
                    {
                        "HIT" => strings.T("edge HIT", "边缘命中", "邊緣命中"),
                        "MISS" => strings.T("edge MISS", "边缘未命中", "邊緣未命中"),
                        "BYPASS" => strings.T("edge BYPASS", "边缘绕过缓存", "邊緣繞過快取"),
                        "EXPIRED" => strings.T("edge EXPIRED", "边缘缓存已过期", "邊緣快取已過期"),
                        "STALE" => strings.T("edge STALE", "边缘返回陈旧缓存", "邊緣傳回舊快取"),
                        "REVALIDATED" => strings.T("edge REVALIDATED", "边缘重新校验命中", "邊緣重新校驗命中"),
                        "DYNAMIC" => strings.T("edge DYNAMIC", "动态回源", "動態回源"),
                        _ => edgeStatus
                    };

                    return strings.T(
                        $"Multi-tier CDN chain ({hops.Length} hops: {hitCount} HIT, {missCount} MISS; final: {edgeText})",
                        $"多级 CDN 缓存链（共 {hops.Length} 跳：{hitCount} 命中 / {missCount} 未命中；最终节点：{edgeText}）",
                        $"多級 CDN 快取鏈（共 {hops.Length} 跳：{hitCount} 命中 / {missCount} 未命中；最終節點：{edgeText}）");
                }
            }

            return edgeStatus switch
            {
                "HIT" => strings.T("CDN cache HIT (served from edge)", "CDN 缓存命中（由边缘节点直接返回）", "CDN 快取命中（由邊緣節點直接傳回）"),
                "MISS" => strings.T("CDN cache MISS (fetched from origin)", "CDN 未命中（回源拉取）", "CDN 未命中（回源拉取）"),
                "BYPASS" => strings.T("CDN cache BYPASS (forwarded to origin)", "CDN 绕过缓存（直接回源）", "CDN 繞過快取（直接回源）"),
                "DYNAMIC" => strings.T("Dynamic content (not cached at edge)", "动态内容（边缘节点不缓存）", "動態內容（邊緣節點不快取）"),
                "EXPIRED" => strings.T("CDN cache EXPIRED (refreshed from origin)", "CDN 缓存已过期（回源刷新）", "CDN 快取已過期（回源重新整理）"),
                "STALE" => strings.T("CDN served STALE cache", "CDN 返回陈旧缓存", "CDN 傳回舊快取"),
                "REVALIDATED" => strings.T("CDN cache REVALIDATED with origin", "CDN 缓存经源站校验有效", "CDN 快取經源站校驗有效"),
                _ => null
            };
        }

        private static string? ExtractCacheToken(string hopText)
        {
            string[] words = hopText.Split([' ', '\t', ';', ':'], StringSplitOptions.RemoveEmptyEntries);
            foreach (string word in words)
            {
                string upper = word.ToUpperInvariant();
                if (upper is "HIT" or "MISS" or "BYPASS" or "DYNAMIC" or "EXPIRED" or "STALE" or "REVALIDATED")
                {
                    return upper;
                }
            }

            return null;
        }

        private static string? ParseCacheControlAnnotation(string value, ConsoleStrings strings)
        {
            var notes = new List<string>();
            string[] tokens = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (string token in tokens)
            {
                if (TryParseDurationDirective(token, "max-age=", out long maxAge))
                {
                    notes.Add(strings.T(
                        $"cache TTL {FormatDurationCompact(maxAge, strings)}",
                        $"缓存有效期 {FormatDurationCompact(maxAge, strings)}",
                        $"快取有效期限 {FormatDurationCompact(maxAge, strings)}"));
                }
                else if (TryParseDurationDirective(token, "s-maxage=", out long sMaxAge))
                {
                    notes.Add(strings.T(
                        $"shared/CDN TTL {FormatDurationCompact(sMaxAge, strings)}",
                        $"CDN/代理缓存有效期 {FormatDurationCompact(sMaxAge, strings)}",
                        $"CDN/代理快取有效期限 {FormatDurationCompact(sMaxAge, strings)}"));
                }
                else if (TryParseDurationDirective(token, "stale-while-revalidate=", out long swr))
                {
                    notes.Add(strings.T(
                        $"stale-while-revalidate {FormatDurationCompact(swr, strings)}",
                        $"异步刷新窗口 {FormatDurationCompact(swr, strings)}",
                        $"非同步重新整理視窗 {FormatDurationCompact(swr, strings)}"));
                }
                else if (token.Equals("public", StringComparison.OrdinalIgnoreCase))
                {
                    notes.Add(strings.T("shared-cacheable", "允许公共/CDN 缓存", "允許公共/CDN 快取"));
                }
                else if (token.Equals("private", StringComparison.OrdinalIgnoreCase))
                {
                    notes.Add(strings.T("private client-only cache", "仅限客户端私有缓存", "僅限用戶端私有快取"));
                }
                else if (token.Equals("no-cache", StringComparison.OrdinalIgnoreCase))
                {
                    notes.Add(strings.T("revalidate before reuse", "复用前需向源站校验", "重複使用前需向源站校驗"));
                }
                else if (token.Equals("no-store", StringComparison.OrdinalIgnoreCase))
                {
                    notes.Add(strings.T("do not cache", "禁止缓存", "禁止快取"));
                }
                else if (token.Equals("must-revalidate", StringComparison.OrdinalIgnoreCase))
                {
                    notes.Add(strings.T("must revalidate when stale", "过期后必须校验", "過期後必須校驗"));
                }
                else if (token.Equals("proxy-revalidate", StringComparison.OrdinalIgnoreCase))
                {
                    notes.Add(strings.T("shared caches must revalidate", "代理过期后必须校验", "代理過期後必須校驗"));
                }
                else if (token.Equals("no-transform", StringComparison.OrdinalIgnoreCase))
                {
                    notes.Add(strings.T("no proxy transformation", "禁止代理修改内容", "禁止代理修改內容"));
                }
                else if (token.Equals("immutable", StringComparison.OrdinalIgnoreCase))
                {
                    notes.Add(strings.T("immutable content", "内容不可变", "內容不可變"));
                }
            }

            return notes.Count > 0 ? string.Join(" · ", notes) : null;
        }

        private static bool TryParseDurationDirective(string token, string prefix, out long seconds)
        {
            seconds = 0;
            if (!token.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string raw = token[prefix.Length..].Trim().Trim('"');
            return long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out seconds) && seconds >= 0;
        }

        internal static string FormatDurationCompact(long totalSeconds, ConsoleStrings strings)
        {
            if (totalSeconds < 60)
            {
                return strings.T($"{totalSeconds}s", $"{totalSeconds} 秒", $"{totalSeconds} 秒");
            }

            long days = totalSeconds / 86400;
            long remAfterDays = totalSeconds % 86400;
            long hours = remAfterDays / 3600;
            long remAfterHours = remAfterDays % 3600;
            long minutes = remAfterHours / 60;
            long seconds = remAfterHours % 60;

            if (days >= 1)
            {
                if (minutes > 0)
                {
                    return strings.T(
                        $"{days}d {hours}h {minutes}m",
                        $"{days} 天 {hours} 小时 {minutes} 分钟",
                        $"{days} 天 {hours} 小時 {minutes} 分鐘");
                }

                return strings.T(
                    $"{days}d {hours}h",
                    $"{days} 天 {hours} 小时",
                    $"{days} 天 {hours} 小時");
            }

            if (hours >= 1)
            {
                return strings.T(
                    $"{hours}h {minutes}m",
                    $"{hours} 小时 {minutes} 分钟",
                    $"{hours} 小時 {minutes} 分鐘");
            }

            return strings.T(
                $"{minutes}m {seconds}s",
                $"{minutes} 分 {seconds} 秒",
                $"{minutes} 分 {seconds} 秒");
        }
    }
}
