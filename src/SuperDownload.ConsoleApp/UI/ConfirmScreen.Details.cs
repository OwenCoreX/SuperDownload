using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http.Headers;
using System.Text;
using System.Web;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.Core.Helpers;
using SuperDownload.Core.Models;

namespace SuperDownload.ConsoleApp.UI
{
    public static partial class ConfirmScreen
    {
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

        private static string BuildDetailsCopyText(HttpHeadRequestItem probe)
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
                        sb.AppendLine($"{header.Key}: {string.Join(", ", header.Value)}");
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
                        sb.AppendLine($"{header.Key}: {string.Join(", ", header.Value)}");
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

        private static List<IReadOnlyList<ColoredSegment>> BuildDetailsContentLines(
            HttpHeadRequestItem probe,
            ConsoleStrings strings,
            int width)
        {
            var lines = new List<IReadOnlyList<ColoredSegment>>
            {
                Array.Empty<ColoredSegment>()
            };

            int safeWidth = Math.Max(24, width);

            // 1. Overview Section (Status Line + Final URL + Remote IP)
            AddDetailsSectionHeader(lines, strings.ConfirmDetailsSectionOverview, safeWidth);

            string statusLine = !string.IsNullOrWhiteSpace(probe.HttpStatusLine)
                ? probe.HttpStatusLine
                : probe.HttpStatusCodeInt > 0
                    ? $"HTTP/{(probe.HttpVersion != null ? FormatHttpVersion(probe.HttpVersion) : "1.1")} {probe.HttpStatusCodeInt} {probe.HttpStatusCode}"
                    : string.Empty;

            if (!string.IsNullOrWhiteSpace(statusLine))
            {
                lines.Add(HighlightStatusLine(statusLine, probe.HttpStatusCodeInt, safeWidth));
            }

            string effectiveUrl = !string.IsNullOrWhiteSpace(probe.FinalUrl) ? probe.FinalUrl : (probe.Url ?? string.Empty);
            if (!string.IsNullOrWhiteSpace(effectiveUrl))
            {
                int labelWidth = strings.IsZhCn ? 12 : 14;
                int valWidth = Math.Max(16, safeWidth - labelWidth - 2);
                AddWrappedField(lines, strings.ConfirmLabelFinalUrl, effectiveUrl, labelWidth, valWidth, UIColors.Cyan, ConsoleColor.Cyan);
            }

            if (!string.IsNullOrWhiteSpace(probe.RemoteIp))
            {
                int labelWidth = strings.IsZhCn ? 12 : 14;
                int valWidth = Math.Max(16, safeWidth - labelWidth - 2);
                string ipVal = !string.IsNullOrWhiteSpace(probe.ServerLocation)
                    ? $"{probe.RemoteIp} ({probe.ServerLocation})"
                    : probe.RemoteIp;
                AddWrappedField(lines, "Remote IP", ipVal, labelWidth, valWidth, UIColors.Gray, ConsoleColor.Gray);
            }

            bool hasStructuredHeaders = probe.ResponseHeaders.Count > 0 || probe.ContentHeaders.Count > 0;
            if (!hasStructuredHeaders)
            {
                lines.Add(Array.Empty<ColoredSegment>());
                if (!string.IsNullOrWhiteSpace(probe.HttpHeadersString))
                {
                    AddDetailsSectionHeader(lines, "Raw HTTP Headers", safeWidth);
                    foreach (string rawLine in probe.HttpHeadersString.Split('\n'))
                    {
                        string trimmed = rawLine.TrimEnd('\r');
                        if (string.IsNullOrWhiteSpace(trimmed))
                        {
                            continue;
                        }

                        int colon = trimmed.IndexOf(':');
                        if (colon > 0)
                        {
                            string key = trimmed[..colon].Trim();
                            string val = trimmed[(colon + 1)..].Trim();
                            AddHighlightedHeaderEntry(lines, key, val, safeWidth, strings);
                        }
                        else
                        {
                            lines.Add([new ColoredSegment(trimmed, Fg: UIColors.Gray, FallbackFg: ConsoleColor.Gray)]);
                        }
                    }
                }
                else
                {
                    lines.Add(
                    [
                        new ColoredSegment(strings.ConfirmDetailsEmptyNotice, Fg: UIColors.Yellow, FallbackFg: ConsoleColor.Yellow)
                    ]);
                }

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
                    string value = string.Join(", ", header.Value);
                    AddHighlightedHeaderEntry(lines, header.Key, value, safeWidth, strings);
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
                    string value = string.Join(", ", header.Value);
                    AddHighlightedHeaderEntry(lines, header.Key, value, safeWidth, strings);
                }
            }

            lines.Add(Array.Empty<ColoredSegment>());
            return lines;
        }

        private static void AddDetailsSectionHeader(List<IReadOnlyList<ColoredSegment>> lines, string title, int width)
        {
            string prefix = $"── {title} ";
            int prefixCols = TextWidth.Measure(prefix);
            int tailLen = Math.Max(2, width - prefixCols);
            lines.Add(
            [
                new ColoredSegment("── ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                new ColoredSegment(title, Fg: UIColors.Yellow, Bold: true, FallbackFg: ConsoleColor.Yellow),
                new ColoredSegment(" " + new string('─', tailLen), Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray)
            ]);
        }

        private static IReadOnlyList<ColoredSegment> HighlightStatusLine(string statusLine, int statusCode, int width)
        {
            string[] parts = statusLine.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                return [new ColoredSegment(TextWidth.Ellipsize(statusLine, width), Fg: UIColors.White, Bold: true, FallbackFg: ConsoleColor.White)];
            }

            (Rgb codeColor, ConsoleColor codeFallback) = statusCode switch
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
            ConsoleStrings strings)
        {
            (Rgb keyColor, ConsoleColor keyFallback, Rgb valColor, ConsoleColor valFallback) = ClassifyHeaderColors(key);

            string keyPrefix = $"  {key}";
            int keyCols = TextWidth.Measure(keyPrefix) + 2; // ": "
            int valueBudget = Math.Max(16, width - keyCols);

            IReadOnlyList<string> wrappedValues = TextWidth.Wrap(string.IsNullOrEmpty(value) ? "-" : value, valueBudget);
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
                        new ColoredSegment(new string(' ', Math.Min(keyCols, Math.Max(4, width / 3)))),
                        new ColoredSegment(wrappedValues[i], Fg: valColor, FallbackFg: valFallback)
                    ]);
                }
            }

            // Parsed human-readable annotation line if applicable
            string? parsedHint = TryParseHeaderAnnotation(key, value, strings);
            if (!string.IsNullOrWhiteSpace(parsedHint))
            {
                int hintBudget = Math.Max(16, width - 6);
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

        private static string? TryParseHeaderAnnotation(string key, string value, ConsoleStrings strings)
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
                if (ContentDispositionHeaderValue.TryParse(value, out ContentDispositionHeaderValue? disp))
                {
                    string? name = !string.IsNullOrWhiteSpace(disp.FileNameStar)
                        ? disp.FileNameStar
                        : disp.FileName?.Trim('"');
                    string typeDesc = string.Equals(disp.DispositionType, "attachment", StringComparison.OrdinalIgnoreCase)
                        ? strings.T("Attachment download", "作为附件下载", "作為附件下載")
                        : disp.DispositionType ?? "inline";
                    return !string.IsNullOrWhiteSpace(name)
                        ? strings.T(
                            $"{typeDesc}, filename = \"{HttpUtility.UrlDecode(name)}\"",
                            $"{typeDesc}，解析文件名 = \"{HttpUtility.UrlDecode(name)}\"",
                            $"{typeDesc}，解析檔名 = \"{HttpUtility.UrlDecode(name)}\"")
                        : typeDesc;
                }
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
                return value.Equals("identity", StringComparison.OrdinalIgnoreCase)
                    ? strings.T("Uncompressed raw bytes", "未压缩原始字节流", "未壓縮原始位元組串流")
                    : strings.T(
                        $"Compressed transfer ({value}); chunk byte-offsets may not align",
                        $"压缩传输（{value}）；分块字节偏移可能无法直接对齐",
                        $"壓縮傳輸（{value}）；分塊位元組偏移可能無法直接對齊");
            }

            if (key.Equals("Date", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Last-Modified", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Expires", StringComparison.OrdinalIgnoreCase))
            {
                if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset dto))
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
                key.Equals("X-Cache", StringComparison.OrdinalIgnoreCase))
            {
                if (value.Contains("HIT", StringComparison.OrdinalIgnoreCase))
                {
                    return strings.T("CDN cache HIT (served from edge)", "CDN 缓存命中（由边缘节点直接返回）", "CDN 快取命中（由邊緣節點直接傳回）");
                }

                if (value.Contains("MISS", StringComparison.OrdinalIgnoreCase))
                {
                    return strings.T("CDN cache MISS (fetched from origin)", "CDN 未命中（回源拉取）", "CDN 未命中（回源拉取）");
                }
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

        private static string? ParseCacheControlAnnotation(string value, ConsoleStrings strings)
        {
            var notes = new List<string>();
            string[] tokens = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (string token in tokens)
            {
                if (token.StartsWith("max-age=", StringComparison.OrdinalIgnoreCase) &&
                    long.TryParse(token["max-age=".Length..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long sec) &&
                    sec >= 0)
                {
                    notes.Add(strings.T(
                        $"cache TTL {FormatDurationCompact(sec, strings)}",
                        $"缓存有效期 {FormatDurationCompact(sec, strings)}",
                        $"快取有效期限 {FormatDurationCompact(sec, strings)}"));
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
                else if (token.Equals("immutable", StringComparison.OrdinalIgnoreCase))
                {
                    notes.Add(strings.T("immutable content", "内容不可变", "內容不可變"));
                }
            }

            return notes.Count > 0 ? string.Join(" · ", notes) : null;
        }

        private static string FormatDurationCompact(long totalSeconds, ConsoleStrings strings)
        {
            if (totalSeconds < 60)
            {
                return strings.T($"{totalSeconds}s", $"{totalSeconds} 秒", $"{totalSeconds} 秒");
            }

            TimeSpan ts = TimeSpan.FromSeconds(totalSeconds);
            if (ts.TotalDays >= 1)
            {
                return strings.T(
                    $"{(int)ts.TotalDays}d {ts.Hours}h",
                    $"{(int)ts.TotalDays} 天 {ts.Hours} 小时",
                    $"{(int)ts.TotalDays} 天 {ts.Hours} 小時");
            }

            if (ts.TotalHours >= 1)
            {
                return strings.T(
                    $"{(int)ts.TotalHours}h {ts.Minutes}m",
                    $"{(int)ts.TotalHours} 小时 {ts.Minutes} 分钟",
                    $"{(int)ts.TotalHours} 小時 {ts.Minutes} 分鐘");
            }

            return strings.T(
                $"{ts.Minutes}m {ts.Seconds}s",
                $"{ts.Minutes} 分 {ts.Seconds} 秒",
                $"{ts.Minutes} 分 {ts.Seconds} 秒");
        }
    }
}
