using System;
using Microsoft.Extensions.Logging;
using SuperDownload.ConsoleApp.Logging;
using SuperDownload.ConsoleApp.UI;

namespace SuperDownload.ConsoleApp
{
    /// <summary>
    /// Lightweight ILoggerFactory based on Microsoft.Extensions.Logging.Abstractions that routes colored structured logs into <see cref="ILogSink"/> and optionally mirrors them into an IDE-friendly ./Logs file.
    /// 基于 Microsoft.Extensions.Logging.Abstractions 的轻量级 ILoggerFactory，将彩色结构化日志路由至 <see cref="ILogSink"/>，并可同步写入支持 IDE 彩色解析的 ./Logs 文件。
    /// </summary>
    public sealed class ConsoleUILoggerFactory : ILoggerFactory
    {
        private readonly ILogSink _logSink;
        private readonly LogLevel _coreMinLevel;
        private readonly LogLevel _appMinLevel;
        private readonly DownloadFileLogger? _fileLogger;

        public ConsoleUILoggerFactory(
            ILogSink logSink,
            LogLevel coreMinLevel = LogLevel.Warning,
            LogLevel appMinLevel = LogLevel.Information,
            DownloadFileLogger? fileLogger = null)
        {
            _logSink = logSink ?? throw new ArgumentNullException(nameof(logSink));
            _coreMinLevel = coreMinLevel;
            _appMinLevel = appMinLevel;
            _fileLogger = fileLogger;
        }

        public ILogger CreateLogger(string categoryName)
        {
            bool isCoreCategory = categoryName.StartsWith("SuperDownload.Core.", StringComparison.Ordinal);
            int lastDot = categoryName.LastIndexOf('.');
            string shortName = lastDot >= 0 ? categoryName[(lastDot + 1)..] : categoryName;
            LogLevel effectiveMinLevel = isCoreCategory
                ? _coreMinLevel
                : shortName is "WorkSteal" or "Hedge"
                    ? LogLevel.Debug
                    : _appMinLevel;

            return new LogSinkLogger(_logSink, shortName, effectiveMinLevel, _fileLogger);
        }

        public void AddProvider(ILoggerProvider provider)
        {
            // No-op: standalone console bridge.
            // 空实现：独立控制台日志桥接器。
        }

        public void Dispose()
        {
            // UI sink and file logger lifetimes are owned by the caller.
            // UI 输出接收器与文件日志器生命周期由调用方管理。
        }

        private sealed class LogSinkLogger(
            ILogSink logSink,
            string categoryName,
            LogLevel minLevel,
            DownloadFileLogger? fileLogger) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= minLevel && logLevel != LogLevel.None;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (!IsEnabled(logLevel))
                {
                    return;
                }

                string timeStamp = DateTime.Now.ToString("HH:mm:ss");
                string message = formatter(state, exception);

                (string levelTag, Rgb levelRgb, ConsoleColor levelFallback, Rgb bodyRgb, ConsoleColor bodyFallback) = logLevel switch
                {
                    LogLevel.Trace => ("TRC", UIColors.DarkGray, ConsoleColor.DarkGray, UIColors.DarkGray, ConsoleColor.DarkGray),
                    LogLevel.Debug => ("DBG", UIColors.DarkGray, ConsoleColor.DarkGray, UIColors.Gray, ConsoleColor.Gray),
                    LogLevel.Information => ("INF", UIColors.Green, ConsoleColor.Green, UIColors.White, ConsoleColor.White),
                    LogLevel.Warning => ("WRN", UIColors.Orange, ConsoleColor.DarkYellow, UIColors.Yellow, ConsoleColor.Yellow),
                    LogLevel.Error => ("ERR", UIColors.Red, ConsoleColor.Red, UIColors.Red, ConsoleColor.Red),
                    LogLevel.Critical => ("CRT", UIColors.Red, ConsoleColor.Magenta, UIColors.Red, ConsoleColor.Red),
                    _ => ("LOG", UIColors.Gray, ConsoleColor.Gray, UIColors.Gray, ConsoleColor.Gray)
                };

                (Rgb catRgb, ConsoleColor catFallback) = categoryName switch
                {
                    "WorkSteal" => (UIColors.Green, ConsoleColor.Green),
                    "Hedge" => (UIColors.DarkGreen, ConsoleColor.DarkGreen),
                    "State" => (UIColors.Cyan, ConsoleColor.Cyan),
                    "Progress" => (UIColors.HtopCyan, ConsoleColor.DarkCyan),
                    _ => (UIColors.HtopCyan, ConsoleColor.DarkCyan)
                };

                if (logLevel == LogLevel.Debug && categoryName == "WorkSteal")
                {
                    levelRgb = UIColors.Green;
                    levelFallback = ConsoleColor.Green;
                    bodyRgb = UIColors.Green;
                    bodyFallback = ConsoleColor.Green;
                }
                else if (logLevel == LogLevel.Debug && categoryName == "Hedge")
                {
                    levelRgb = UIColors.DarkGreen;
                    levelFallback = ConsoleColor.DarkGreen;
                    bodyRgb = UIColors.DarkGreen;
                    bodyFallback = ConsoleColor.DarkGreen;
                }

                string? formattedEx = exception != null
                    ? SuperDownload.ConsoleApp.Localization.ConsoleStrings.FormatRawExceptionWithInnermost(exception)
                    : null;
                string body = !string.IsNullOrWhiteSpace(formattedEx) && !message.Contains(formattedEx, StringComparison.Ordinal)
                    ? $"{message} ({formattedEx})"
                    : message;

                fileLogger?.Write(logLevel, categoryName, message, exception);

                string shortCat = AbbreviateCategory(categoryName);
                string plainText = $"[{timeStamp}] [{levelTag}] [{shortCat}] {body}";

                ColoredSegment[] segments =
                [
                    new ColoredSegment($"[{timeStamp}] ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                    new ColoredSegment("[", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                    new ColoredSegment(levelTag, Fg: levelRgb, Bold: logLevel >= LogLevel.Warning, FallbackFg: levelFallback),
                    new ColoredSegment("] ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                    new ColoredSegment("[", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                    new ColoredSegment(shortCat, Fg: catRgb, FallbackFg: catFallback),
                    new ColoredSegment("] ", Fg: UIColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                    new ColoredSegment(body, Fg: bodyRgb, FallbackFg: bodyFallback)
                ];

                logSink.AppendLog(segments, plainText);
            }

            private static string AbbreviateCategory(string name)
            {
                return name switch
                {
                    "DownloadEngine" => "Engine",
                    "HttpRangeDownloader" => "Http",
                    "MultiThreadDownloadEngine" => "Engine",
                    "WorkSteal" => "Steal",
                    _ => name.Length > 12 ? name[..12] : name
                };
            }
        }
    }
}
