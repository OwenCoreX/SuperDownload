using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.Extensions.Logging;
using SuperDownload.Core.Models;

namespace SuperDownload.ConsoleApp.Logging
{
    /// <summary>
    /// Thread-safe per-download file logger writing strict ISO-8601 + [LEVEL] + [Category] lines into ./Logs so IDEs (Rider Ideolog / VS Code) highlight logs in color automatically.
    /// 线程安全的单任务文件日志记录器，按严格 ISO-8601 + [LEVEL] + [Category] 格式写入 ./Logs，便于 Rider (Ideolog) / VS Code 自动彩色语法高亮。
    /// </summary>
    public sealed class DownloadFileLogger : IDisposable
    {
        public const string LogsDirectoryName = "Logs";

        private readonly object _syncLock = new();
        private readonly StreamWriter? _writer;
        private bool _isDisposed;

        public string? LogFilePath { get; }
        public bool IsEnabled => _writer != null;

        private DownloadFileLogger(string? logFilePath, StreamWriter? writer)
        {
            LogFilePath = logFilePath;
            _writer = writer;
        }

        public static DownloadFileLogger Create(string taskLabel, bool enabled, string? baseDirectory = null)
        {
            if (!enabled)
            {
                return new DownloadFileLogger(null, null);
            }

            try
            {
                string root = string.IsNullOrWhiteSpace(baseDirectory)
                    ? AppContext.BaseDirectory
                    : baseDirectory;
                string logsDir = Path.Combine(root, LogsDirectoryName);
                Directory.CreateDirectory(logsDir);

                string safeName = SanitizeFileName(taskLabel);
                string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                string filePath = Path.Combine(logsDir, $"{timestamp}_{safeName}.log");

                var stream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.Read);
                var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
                {
                    AutoFlush = true
                };

                return new DownloadFileLogger(filePath, writer);
            }
            catch
            {
                return new DownloadFileLogger(null, null);
            }
        }

        public void Write(LogLevel level, string category, string message, Exception? exception = null)
        {
            if (_writer == null || _isDisposed)
            {
                return;
            }

            string levelTag = level switch
            {
                LogLevel.Trace => "TRACE",
                LogLevel.Debug => "DEBUG",
                LogLevel.Information => "INFO",
                LogLevel.Warning => "WARN",
                LogLevel.Error => "ERROR",
                LogLevel.Critical => "FATAL",
                _ => "INFO"
            };

            string timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");

            lock (_syncLock)
            {
                if (_isDisposed)
                {
                    return;
                }

                _writer.WriteLine($"{timestamp} [{levelTag,-5}] [{category}] {message}");
                if (exception != null)
                {
                    // Only dump full exception stack traces for Debug/Trace and Error/Fatal levels.
                    // Warning-level transient retries keep a concise single-line summary to reduce log noise.
                    // 仅在 Debug/Trace 与 Error/Fatal 级别输出完整异常堆栈；Warning 级瞬时重试保持单行简洁摘要。
                    string formattedEx = SuperDownload.ConsoleApp.Localization.ConsoleStrings.FormatRawExceptionWithInnermost(exception);
                    if (level == LogLevel.Warning)
                    {
                        if (!message.Contains(formattedEx, StringComparison.Ordinal))
                        {
                            _writer.WriteLine($"{timestamp} [{levelTag,-5}] [{category}] Reason: {exception.GetType().Name}: {formattedEx}");
                        }
                    }
                    else
                    {
                        _writer.WriteLine($"{timestamp} [{levelTag,-5}] [{category}] Exception: {exception.GetType().FullName}: {formattedEx}");
                        if (!string.IsNullOrWhiteSpace(exception.StackTrace))
                        {
                            _writer.WriteLine(exception.StackTrace);
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Writes a multi-line block (such as report, hashes, worker summary, or diagnostics) under a single category.
        /// 在同一日志分类下写入多行块内容（如总结报告、哈希、工人统计或诊断告警）。
        /// </summary>
        public void WriteBlock(string category, IEnumerable<string> lines)
        {
            if (_writer == null || _isDisposed || lines == null)
            {
                return;
            }

            string timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
            string safeCategory = string.IsNullOrWhiteSpace(category) ? "Block" : category;

            lock (_syncLock)
            {
                if (_isDisposed)
                {
                    return;
                }

                foreach (string rawLine in lines)
                {
                    if (rawLine == null)
                    {
                        continue;
                    }

                    string[] splitLines = rawLine.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                    foreach (string subLine in splitLines)
                    {
                        _writer.WriteLine($"{timestamp} [INFO ] [{safeCategory}] {subLine}");
                    }
                }
            }
        }

        /// <summary>
        /// Writes complete, unredacted HTTP probe metadata including all redirect hops, request headers, and response headers.
        /// 完整无脱敏地写入 HTTP 探测元数据，包括全部重定向跳、请求头与响应头。
        /// </summary>
        public void WriteHttpProbe(HttpHeadRequestItem probe)
        {
            if (_writer == null || _isDisposed || probe == null)
            {
                return;
            }

            var lines = new List<string>
            {
                "==================== HTTP PROBE METADATA ====================",
                $"Url                     : {probe.Url ?? "(null)"}",
                $"FinalUrl                : {probe.FinalUrl ?? "(null)"}",
                $"IsSuccess               : {probe.IsSuccess}",
                $"IsDownloadable          : {probe.IsDownloadable}",
                $"HttpStatusCode          : {(int)probe.HttpStatusCode} ({probe.HttpStatusCode})",
                $"HttpVersion             : {probe.HttpVersion?.ToString() ?? "(null)"}",
                $"FileName                : {probe.FileName ?? "(null)"}",
                $"MimeType                : {probe.MimeType ?? "(null)"}",
                $"ContentLength           : {(probe.ContentLength.HasValue ? probe.ContentLength.Value.ToString() : "(null)")}",
                $"FileSize                : {probe.FileSize}",
                $"SupportsRange           : {probe.SupportsRange}",
                $"ETag                    : {probe.ETag ?? "(null)"}",
                $"LastModified            : {(probe.LastModified.HasValue ? probe.LastModified.Value.ToString("O") : "(null)")}",
                $"RedirectCount           : {probe.RedirectCount}",
                $"HasHttpsToHttpDowngrade : {probe.HasHttpsToHttpDowngrade}",
                $"ErrorCategory           : {probe.ErrorCategory?.ToString() ?? "(none)"}",
                $"ErrorMessage            : {probe.ErrorMessage ?? "(none)"}"
            };

            if (probe.RedirectHops is { Count: > 0 })
            {
                lines.Add($"--- Redirect Chain ({probe.RedirectHops.Count} hop(s)) ---");
                for (int i = 0; i < probe.RedirectHops.Count; i++)
                {
                    HttpRedirectHop hop = probe.RedirectHops[i];
                    lines.Add($"[Hop #{i + 1}] HTTP {hop.StatusCode}: {hop.FromUrl} -> {hop.ToUrl}");
                    lines.Add($"[Hop #{i + 1}] Request Headers:");
                    if (!string.IsNullOrEmpty(hop.RequestHeadersText))
                    {
                        AppendVerbatimLines(lines, hop.RequestHeadersText, "  ");
                    }
                    else
                    {
                        lines.Add("  (empty)");
                    }

                    lines.Add($"[Hop #{i + 1}] Response Headers:");
                    if (!string.IsNullOrEmpty(hop.ResponseHeadersText))
                    {
                        AppendVerbatimLines(lines, hop.ResponseHeadersText, "  ");
                    }
                    else
                    {
                        lines.Add("  (empty)");
                    }
                }
            }

            lines.Add("--- Final Request Headers ---");
            if (!string.IsNullOrEmpty(probe.RequestHeadersString))
            {
                AppendVerbatimLines(lines, probe.RequestHeadersString, "  ");
            }
            else
            {
                lines.Add("  (empty)");
            }

            lines.Add("--- Final Response Headers ---");
            if (!string.IsNullOrEmpty(probe.HttpHeadersString))
            {
                AppendVerbatimLines(lines, probe.HttpHeadersString, "  ");
            }
            else
            {
                lines.Add("  (empty)");
            }

            lines.Add("=============================================================");

            WriteBlock("HttpProbe", lines);
        }

        private static void AppendVerbatimLines(List<string> target, string text, string indent)
        {
            string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal);
            string[] split = normalized.Split('\n');
            for (int i = 0; i < split.Length; i++)
            {
                if (i == split.Length - 1 && split[i].Length == 0)
                {
                    break;
                }

                target.Add(indent + split[i]);
            }
        }

        public void Dispose()
        {
            lock (_syncLock)
            {
                if (_isDisposed)
                {
                    return;
                }

                _isDisposed = true;
                _writer?.Dispose();
            }
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return "download";
            }

            char[] invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(name.Length);
            foreach (char c in name.Trim())
            {
                sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
            }

            string cleaned = sb.ToString();
            return cleaned.Length > 64 ? cleaned[..64] : cleaned;
        }
    }
}
