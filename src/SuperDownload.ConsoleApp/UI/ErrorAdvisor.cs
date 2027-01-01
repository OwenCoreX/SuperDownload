using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.Core.Models;

namespace SuperDownload.ConsoleApp.UI
{
    /// <summary>
    /// Structured bilingual error diagnosis containing human-readable title, causes, suggestions, and raw details.
    /// 结构化双语错误诊断信息，包含标题、可能原因、建议操作与完整原始错误链。
    /// </summary>
    public sealed record ErrorAdvice(
        string Title,
        IReadOnlyList<string> Reasons,
        IReadOnlyList<string> Suggestions,
        string RawMessage,
        int? HttpStatusCode = null);

    /// <summary>
    /// Diagnoses download exceptions and HEAD probe failures into actionable bilingual guidance,
    /// and renders them as multi-line TrueColor blocks.
    /// 将下载异常与 HEAD 探测失败诊断为可执行的双语排查建议，并渲染为多行彩色提示块。
    /// </summary>
    public static class ErrorAdvisor
    {
        public static ErrorAdvice Describe(Exception ex, ConsoleStrings strings)
        {
            ArgumentNullException.ThrowIfNull(ex);
            ArgumentNullException.ThrowIfNull(strings);

            Exception primary = UnwrapPrimaryException(ex);
            string rawMessage = BuildFullExceptionChain(ex, strings);
            int? statusCode = ExtractStatusCode(primary) ?? ExtractStatusCode(ex);
            DownloadErrorCategory? category = ExtractCategory(primary) ?? ExtractCategory(ex);

            // 1. Specific domain exceptions first
            if (primary is InsufficientDiskSpaceException || category == DownloadErrorCategory.InsufficientDiskSpace || IsDiskFullIoException(primary))
            {
                return new ErrorAdvice(strings.ErrTitleDiskSpace, strings.ErrReasonsDiskSpace, strings.ErrSuggestionsDiskSpace, rawMessage, statusCode);
            }

            if (primary is PermissionDeniedException || primary is UnauthorizedAccessException || category == DownloadErrorCategory.PermissionDenied)
            {
                return new ErrorAdvice(strings.ErrTitlePermissionDenied, strings.ErrReasonsPermissionDenied, strings.ErrSuggestionsPermissionDenied, rawMessage, statusCode);
            }

            if (primary is CheckpointTamperedException || category == DownloadErrorCategory.CheckpointTampered)
            {
                return new ErrorAdvice(strings.ErrTitleCheckpointTampered, strings.ErrReasonsCheckpointTampered, strings.ErrSuggestionsCheckpointTampered, rawMessage, statusCode);
            }

            if (primary is ResourceChangedException || category == DownloadErrorCategory.ResourceChanged || statusCode is 412 or 416)
            {
                return new ErrorAdvice(strings.ErrTitleResourceChanged, strings.ErrReasonsResourceChanged, strings.ErrSuggestionsResourceChanged, rawMessage, statusCode);
            }

            if (primary is RateLimitedException || category == DownloadErrorCategory.RateLimited || statusCode is 429 or 503)
            {
                return new ErrorAdvice(strings.ErrTitleRateLimited, strings.ErrReasonsRateLimited, strings.ErrSuggestionsRateLimited, rawMessage, statusCode);
            }

            // 2. TLS / SSL certificate errors
            if (category == DownloadErrorCategory.TlsCertificateError || HasExceptionInChain<AuthenticationException>(ex) || LooksLikeTlsError(rawMessage))
            {
                return new ErrorAdvice(strings.ErrTitleTlsCertificate, strings.ErrReasonsTlsCertificate, strings.ErrSuggestionsTlsCertificate, rawMessage, statusCode);
            }

            // 3. HTTP status code classification
            if (statusCode.HasValue)
            {
                ErrorAdvice? byStatus = ClassifyByHttpStatus(statusCode.Value, rawMessage, strings);
                if (byStatus != null)
                {
                    return byStatus;
                }
            }

            // 4. HTML hijacking / Captive Portal / Protocol violation
            if (category == DownloadErrorCategory.ProtocolViolation || LooksLikeHtmlHijack(rawMessage))
            {
                return new ErrorAdvice(strings.ErrTitleHtmlHijack, strings.ErrReasonsHtmlHijack, strings.ErrSuggestionsHtmlHijack, rawMessage, statusCode);
            }

            // 5. Redirect errors
            if (category == DownloadErrorCategory.RedirectError || LooksLikeRedirectError(rawMessage))
            {
                return new ErrorAdvice(strings.ErrTitleRedirectError, strings.ErrReasonsRedirectError, strings.ErrSuggestionsRedirectError, rawMessage, statusCode);
            }

            // 6. 0 B/s stall / ReadIdleTimeout
            if (LooksLikeStallTimeout(ex, rawMessage))
            {
                return new ErrorAdvice(strings.ErrTitleStallTimeout, strings.ErrReasonsStallTimeout, strings.ErrSuggestionsStallTimeout, rawMessage, statusCode);
            }

            // 7. DNS / socket / proxy tunnel / transient network errors
            if (category == DownloadErrorCategory.NetworkTransient ||
                HasExceptionInChain<SocketException>(ex) ||
                HasExceptionInChain<HttpRequestException>(ex) ||
                HasExceptionInChain<TimeoutException>(ex))
            {
                return new ErrorAdvice(strings.ErrTitleNetworkConnection, strings.ErrReasonsNetworkConnection, strings.ErrSuggestionsNetworkConnection, rawMessage, statusCode);
            }

            // 8. Server transient (5xx)
            if (category == DownloadErrorCategory.ServerTransient)
            {
                return new ErrorAdvice(strings.ErrTitleServerTransient, strings.ErrReasonsServerTransient, strings.ErrSuggestionsServerTransient, rawMessage, statusCode);
            }

            return new ErrorAdvice(strings.ErrTitleGeneric, strings.ErrReasonsGeneric, strings.ErrSuggestionsGeneric, rawMessage, statusCode);
        }

        public static ErrorAdvice DescribeProbeFailure(HttpHeadRequestItem probe, ConsoleStrings strings)
        {
            ArgumentNullException.ThrowIfNull(probe);
            ArgumentNullException.ThrowIfNull(strings);

            int? statusCode = probe.HttpStatusCodeInt > 0 ? probe.HttpStatusCodeInt : null;
            string rawMessage = probe.Exception != null
                ? strings.FormatExceptionMessage(probe.Exception)
                : !string.IsNullOrWhiteSpace(probe.ErrorMessage)
                    ? strings.LocalizeKnownCoreMessage(probe.ErrorMessage)
                    : (statusCode.HasValue
                        ? $"HTTP {statusCode.Value} ({probe.HttpStatusCode})"
                        : strings.T(
                            "HEAD/GET probe failed without a detailed error message.",
                            "HEAD/GET 探测失败，且未返回详细错误信息。",
                            "HEAD/GET 探測失敗，且未傳回詳細錯誤訊息。"));

            if (probe.ErrorCategory == DownloadErrorCategory.TlsCertificateError || LooksLikeTlsError(rawMessage))
            {
                return new ErrorAdvice(strings.ErrTitleTlsCertificate, strings.ErrReasonsTlsCertificate, strings.ErrSuggestionsTlsCertificate, rawMessage, statusCode);
            }

            if (probe.ErrorCategory == DownloadErrorCategory.RedirectError || LooksLikeRedirectError(rawMessage))
            {
                return new ErrorAdvice(strings.ErrTitleRedirectError, strings.ErrReasonsRedirectError, strings.ErrSuggestionsRedirectError, rawMessage, statusCode);
            }

            if (probe.ErrorCategory == DownloadErrorCategory.RateLimited || statusCode is 429 or 503)
            {
                return new ErrorAdvice(strings.ErrTitleRateLimited, strings.ErrReasonsRateLimited, strings.ErrSuggestionsRateLimited, rawMessage, statusCode);
            }

            if (probe.ErrorCategory == DownloadErrorCategory.ResourceChanged || statusCode is 412 or 416)
            {
                return new ErrorAdvice(strings.ErrTitleResourceChanged, strings.ErrReasonsResourceChanged, strings.ErrSuggestionsResourceChanged, rawMessage, statusCode);
            }

            if (statusCode is 403 or 404 or 410)
            {
                string? emptySignedParam = TryFindEmptySignedUrlParam(probe);
                if (!string.IsNullOrEmpty(emptySignedParam))
                {
                    return new ErrorAdvice(
                        strings.ErrTitleSignedUrlIncomplete(statusCode.Value),
                        strings.ErrReasonsSignedUrlIncomplete(emptySignedParam, statusCode.Value),
                        strings.ErrSuggestionsSignedUrlIncomplete,
                        rawMessage,
                        statusCode);
                }
            }

            if (statusCode.HasValue)
            {
                ErrorAdvice? byStatus = ClassifyByHttpStatus(statusCode.Value, rawMessage, strings);
                if (byStatus != null)
                {
                    return byStatus;
                }
            }

            if (probe.ErrorCategory == DownloadErrorCategory.ProtocolViolation ||
                LooksLikeHtmlHijack(rawMessage) ||
                (!probe.IsDownloadable && !string.IsNullOrWhiteSpace(probe.MimeType) &&
                 probe.MimeType.Contains("text/html", StringComparison.OrdinalIgnoreCase)))
            {
                return new ErrorAdvice(strings.ErrTitleHtmlHijack, strings.ErrReasonsHtmlHijack, strings.ErrSuggestionsHtmlHijack, rawMessage, statusCode);
            }

            if (LooksLikeStallTimeout(null, rawMessage))
            {
                return new ErrorAdvice(strings.ErrTitleStallTimeout, strings.ErrReasonsStallTimeout, strings.ErrSuggestionsStallTimeout, rawMessage, statusCode);
            }

            if (probe.ErrorCategory == DownloadErrorCategory.NetworkTransient)
            {
                return new ErrorAdvice(strings.ErrTitleNetworkConnection, strings.ErrReasonsNetworkConnection, strings.ErrSuggestionsNetworkConnection, rawMessage, statusCode);
            }

            if (probe.ErrorCategory == DownloadErrorCategory.ServerTransient)
            {
                return new ErrorAdvice(strings.ErrTitleServerTransient, strings.ErrReasonsServerTransient, strings.ErrSuggestionsServerTransient, rawMessage, statusCode);
            }

            return new ErrorAdvice(strings.ErrTitleGeneric, strings.ErrReasonsGeneric, strings.ErrSuggestionsGeneric, rawMessage, statusCode);
        }

        public static IReadOnlyList<IReadOnlyList<ColoredSegment>> RenderMultiLine(
            ErrorAdvice advice,
            int width,
            ConsoleStrings strings)
        {
            ArgumentNullException.ThrowIfNull(advice);
            ArgumentNullException.ThrowIfNull(strings);

            int safeWidth = Math.Max(24, width);
            var lines = new List<IReadOnlyList<ColoredSegment>>();

            // Header line: [!] <Title> [HTTP xxx]
            string statusBadge = advice.HttpStatusCode is int httpCode && httpCode > 0
                ? $" [HTTP {httpCode}]"
                : " [HTTP 0]";
            string headerText = $"[!] {advice.Title}{statusBadge}";
            foreach (string wrapped in TextWidth.Wrap(headerText, safeWidth))
            {
                lines.Add(
                [
                    new ColoredSegment(wrapped, Fg: UIColors.Red, Bold: true, FallbackFg: ConsoleColor.Red)
                ]);
            }

            // HTTP Status Code & Explanation
            (string codeLabel, string codeExplanation) = strings.DescribeHttpStatusCode(advice.HttpStatusCode);
            string statusPrefix = $"{strings.ErrorSectionHttpStatus} ";
            int statusPrefixCols = TextWidth.Measure(statusPrefix);
            string fullInline = $"{codeLabel} — {codeExplanation}";
            if (statusPrefixCols + TextWidth.Measure(fullInline) <= safeWidth)
            {
                lines.Add(
                [
                    new ColoredSegment(statusPrefix, Fg: UIColors.HtopCyan, Bold: true, FallbackFg: ConsoleColor.Cyan),
                    new ColoredSegment(codeLabel, Fg: UIColors.Yellow, Bold: true, FallbackFg: ConsoleColor.Yellow),
                    new ColoredSegment($" — {codeExplanation}", Fg: UIColors.White, FallbackFg: ConsoleColor.White)
                ]);
            }
            else
            {
                lines.Add(
                [
                    new ColoredSegment(statusPrefix, Fg: UIColors.HtopCyan, Bold: true, FallbackFg: ConsoleColor.Cyan),
                    new ColoredSegment(TextWidth.Ellipsize(codeLabel, Math.Max(10, safeWidth - statusPrefixCols)), Fg: UIColors.Yellow, Bold: true, FallbackFg: ConsoleColor.Yellow)
                ]);

                int explainWidth = Math.Max(16, safeWidth - 2);
                foreach (string wrapped in TextWidth.Wrap(codeExplanation, explainWidth))
                {
                    lines.Add(
                    [
                        new ColoredSegment("  ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                        new ColoredSegment(wrapped, Fg: UIColors.White, FallbackFg: ConsoleColor.White)
                    ]);
                }
            }

            // Possible causes
            if (advice.Reasons.Count > 0)
            {
                lines.Add(
                [
                    new ColoredSegment(strings.ErrorSectionCauses, Fg: UIColors.Orange, Bold: true, FallbackFg: ConsoleColor.Yellow)
                ]);

                int itemWidth = Math.Max(16, safeWidth - 4);
                foreach (string reason in advice.Reasons)
                {
                    IReadOnlyList<string> wrappedLines = TextWidth.Wrap(reason, itemWidth);
                    for (int i = 0; i < wrappedLines.Count; i++)
                    {
                        string prefix = i == 0 ? "  • " : "    ";
                        lines.Add(
                        [
                            new ColoredSegment(prefix, Fg: UIColors.Orange, FallbackFg: ConsoleColor.Yellow),
                            new ColoredSegment(wrappedLines[i], Fg: UIColors.White, FallbackFg: ConsoleColor.White)
                        ]);
                    }
                }
            }

            // Suggestions ("What to do")
            if (advice.Suggestions.Count > 0)
            {
                lines.Add(
                [
                    new ColoredSegment(strings.ErrorSectionSuggestions, Fg: UIColors.Yellow, Bold: true, FallbackFg: ConsoleColor.Yellow)
                ]);

                int itemWidth = Math.Max(16, safeWidth - 4);
                foreach (string suggestion in advice.Suggestions)
                {
                    IReadOnlyList<string> wrappedLines = TextWidth.Wrap(suggestion, itemWidth);
                    for (int i = 0; i < wrappedLines.Count; i++)
                    {
                        string prefix = i == 0 ? "  → " : "    ";
                        lines.Add(
                        [
                            new ColoredSegment(prefix, Fg: UIColors.Cyan, Bold: true, FallbackFg: ConsoleColor.Cyan),
                            new ColoredSegment(wrappedLines[i], Fg: UIColors.White, FallbackFg: ConsoleColor.White)
                        ]);
                    }
                }
            }

            // Raw error message (including full InnerException chain)
            if (!string.IsNullOrWhiteSpace(advice.RawMessage))
            {
                lines.Add(
                [
                    new ColoredSegment(strings.ErrorSectionRawDetails, Fg: UIColors.Gray, Bold: true, FallbackFg: ConsoleColor.Gray)
                ]);

                int detailWidth = Math.Max(16, safeWidth - 2);
                foreach (string wrapped in TextWidth.Wrap(advice.RawMessage, detailWidth))
                {
                    lines.Add(
                    [
                        new ColoredSegment("  ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                        new ColoredSegment(wrapped, Fg: UIColors.Red, FallbackFg: ConsoleColor.Red)
                    ]);
                }
            }

            return lines;
        }

        private static ErrorAdvice? ClassifyByHttpStatus(int statusCode, string rawMessage, ConsoleStrings strings)
        {
            return statusCode switch
            {
                401 or 403 => new ErrorAdvice(strings.ErrTitleAuthForbidden, strings.ErrReasonsAuthForbidden, strings.ErrSuggestionsAuthForbidden, rawMessage, statusCode),
                404 or 410 => new ErrorAdvice(strings.ErrTitleNotFound, strings.ErrReasonsNotFound, strings.ErrSuggestionsNotFound, rawMessage, statusCode),
                407 => new ErrorAdvice(strings.ErrTitleProxyAuth, strings.ErrReasonsProxyAuth, strings.ErrSuggestionsProxyAuth, rawMessage, statusCode),
                412 or 416 => new ErrorAdvice(strings.ErrTitleResourceChanged, strings.ErrReasonsResourceChanged, strings.ErrSuggestionsResourceChanged, rawMessage, statusCode),
                429 or 503 => new ErrorAdvice(strings.ErrTitleRateLimited, strings.ErrReasonsRateLimited, strings.ErrSuggestionsRateLimited, rawMessage, statusCode),
                511 => new ErrorAdvice(strings.ErrTitleHtmlHijack, strings.ErrReasonsHtmlHijack, strings.ErrSuggestionsHtmlHijack, rawMessage, statusCode),
                >= 500 and <= 599 => new ErrorAdvice(strings.ErrTitleServerTransient, strings.ErrReasonsServerTransient, strings.ErrSuggestionsServerTransient, rawMessage, statusCode),
                _ => null
            };
        }

        private static Exception UnwrapPrimaryException(Exception ex)
        {
            Exception current = ex;
            while (current is AggregateException agg && agg.InnerExceptions.Count > 0)
            {
                current = agg.InnerExceptions[0];
            }

            return current;
        }

        private static string BuildFullExceptionChain(Exception ex, ConsoleStrings strings)
        {
            var sb = new StringBuilder();
            var seen = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
            AppendExceptionChain(sb, ex, seen, strings);
            return sb.ToString();
        }

        private static void AppendExceptionChain(StringBuilder sb, Exception? ex, HashSet<Exception> seen, ConsoleStrings strings)
        {
            while (ex != null && seen.Add(ex))
            {
                if (ex is AggregateException agg && agg.InnerExceptions.Count > 1)
                {
                    if (sb.Length > 0)
                    {
                        sb.Append(" -> ");
                    }

                    sb.Append($"[{ex.GetType().Name}] {strings.FormatExceptionMessage(ex, includeInnermost: false)}");
                    foreach (Exception inner in agg.InnerExceptions)
                    {
                        AppendExceptionChain(sb, inner, seen, strings);
                    }

                    return;
                }

                if (sb.Length > 0)
                {
                    sb.Append(" -> ");
                }

                sb.Append($"[{ex.GetType().Name}] {strings.FormatExceptionMessage(ex, includeInnermost: false)}");
                ex = ex.InnerException;
            }
        }

        private static int? ExtractStatusCode(Exception ex)
        {
            for (Exception? cur = ex; cur != null; cur = cur.InnerException)
            {
                if (cur is DownloadException dex && dex.StatusCode.HasValue)
                {
                    return (int)dex.StatusCode.Value;
                }

                if (cur is HttpRequestException hre && hre.StatusCode.HasValue)
                {
                    return (int)hre.StatusCode.Value;
                }
            }

            return null;
        }

        private static DownloadErrorCategory? ExtractCategory(Exception ex)
        {
            for (Exception? cur = ex; cur != null; cur = cur.InnerException)
            {
                if (cur is DownloadException dex)
                {
                    return dex.Category;
                }
            }

            return null;
        }

        private static bool HasExceptionInChain<T>(Exception ex) where T : Exception
        {
            for (Exception? cur = ex; cur != null; cur = cur.InnerException)
            {
                if (cur is T)
                {
                    return true;
                }

                if (cur is AggregateException agg)
                {
                    foreach (Exception inner in agg.InnerExceptions)
                    {
                        if (HasExceptionInChain<T>(inner))
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private static bool IsDiskFullIoException(Exception ex)
        {
            for (Exception? cur = ex; cur != null; cur = cur.InnerException)
            {
                if (cur is IOException ioEx)
                {
                    // ERROR_DISK_FULL (0x80070070) or ERROR_HANDLE_DISK_FULL (0x80070027)
                    if (ioEx.HResult is unchecked((int)0x80070070) or unchecked((int)0x80070027))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool LooksLikeTlsError(string message)
        {
            return message.Contains("SSL", StringComparison.OrdinalIgnoreCase) ||
                   message.Contains("TLS", StringComparison.OrdinalIgnoreCase) ||
                   message.Contains("certificate", StringComparison.OrdinalIgnoreCase) ||
                   message.Contains("证书", StringComparison.Ordinal);
        }

        private static bool LooksLikeHtmlHijack(string message)
        {
            return message.Contains("text/html", StringComparison.OrdinalIgnoreCase) ||
                   message.Contains("HTML", StringComparison.OrdinalIgnoreCase) ||
                   message.Contains("captive", StringComparison.OrdinalIgnoreCase) ||
                   message.Contains("hijack", StringComparison.OrdinalIgnoreCase) ||
                   message.Contains("劫持", StringComparison.Ordinal);
        }

        private static bool LooksLikeRedirectError(string message)
        {
            return message.Contains("redirect", StringComparison.OrdinalIgnoreCase) ||
                   message.Contains("downgrade", StringComparison.OrdinalIgnoreCase) ||
                   message.Contains("重定向", StringComparison.Ordinal) ||
                   message.Contains("降级", StringComparison.Ordinal);
        }

        private static bool LooksLikeStallTimeout(Exception? ex, string message)
        {
            if (message.Contains("ReadIdleTimeout", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("stall", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("idle timeout", StringComparison.OrdinalIgnoreCase) ||
                message.Contains(" 0 B/s", StringComparison.OrdinalIgnoreCase) ||
                message.Contains(" 0 Byte/s", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("假死", StringComparison.Ordinal))
            {
                return true;
            }

            return ex != null && HasExceptionInChain<TimeoutException>(ex) &&
                   message.Contains("read", StringComparison.OrdinalIgnoreCase);
        }

        private static readonly string[] SignedUrlParamNames =
        [
            "Key-Pair-Id",
            "Signature",
            "Expires",
            "Policy",
            "X-Amz-Signature",
            "X-Amz-Credential"
        ];

        internal static string? TryFindEmptySignedUrlParam(HttpHeadRequestItem probe)
        {
            string? match = FindEmptySignedParamInUrl(probe.FinalUrl)
                ?? FindEmptySignedParamInUrl(probe.Url);

            if (!string.IsNullOrEmpty(match))
            {
                return match;
            }

            if (probe.RedirectHops is { Count: > 0 })
            {
                foreach (HttpRedirectHop hop in probe.RedirectHops)
                {
                    match = FindEmptySignedParamInUrl(hop.ToUrl);
                    if (!string.IsNullOrEmpty(match))
                    {
                        return match;
                    }
                }
            }

            return null;
        }

        private static string? FindEmptySignedParamInUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return null;
            }

            int queryStart = url.IndexOf('?');
            if (queryStart < 0 || queryStart == url.Length - 1)
            {
                return null;
            }

            int fragmentStart = url.IndexOf('#', queryStart + 1);
            string query = fragmentStart >= 0
                ? url.Substring(queryStart + 1, fragmentStart - queryStart - 1)
                : url[(queryStart + 1)..];

            foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int eqIndex = pair.IndexOf('=');
                if (eqIndex <= 0)
                {
                    continue;
                }

                string rawKey = pair[..eqIndex].Trim();
                string rawValue = pair[(eqIndex + 1)..].Trim();
                if (rawValue.Length != 0)
                {
                    continue;
                }

                foreach (string knownParam in SignedUrlParamNames)
                {
                    if (string.Equals(rawKey, knownParam, StringComparison.OrdinalIgnoreCase))
                    {
                        return knownParam;
                    }
                }
            }

            return null;
        }
    }
}
