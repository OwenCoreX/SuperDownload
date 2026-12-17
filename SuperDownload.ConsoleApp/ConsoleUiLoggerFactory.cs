using System;
using Microsoft.Extensions.Logging;
using SuperDownload.ConsoleApp.Logging;
using SuperDownload.ConsoleApp.Ui;

namespace SuperDownload.ConsoleApp
{
    /// <summary>
    /// Lightweight ILoggerFactory based on Microsoft.Extensions.Logging.Abstractions that routes colored structured logs into <see cref="ILogSink"/> or <see cref="ConsoleUILayout"/> and optionally mirrors them into an IDE-friendly ./Logs file.
    /// 基于 Microsoft.Extensions.Logging.Abstractions 的轻量级 ILoggerFactory，将彩色结构化日志路由至 <see cref="ILogSink"/> 或 <see cref="ConsoleUILayout"/>，并可同步写入支持 IDE 彩色解析的 ./Logs 文件。
    /// </summary>
    public sealed class ConsoleUiLoggerFactory : ILoggerFactory
    {
        private readonly ConsoleUILayout? _ui;
        private readonly ILogSink? _logSink;
        private readonly LogLevel _coreMinLevel;
        private readonly LogLevel _appMinLevel;
        private readonly DownloadFileLogger? _fileLogger;

        public ConsoleUiLoggerFactory(
            ConsoleUILayout ui,
            LogLevel coreMinLevel = LogLevel.Warning,
            LogLevel appMinLevel = LogLevel.Information,
            DownloadFileLogger? fileLogger = null)
        {
            _ui = ui ?? throw new ArgumentNullException(nameof(ui));
            _logSink = null;
            _coreMinLevel = coreMinLevel;
            _appMinLevel = appMinLevel;
            _fileLogger = fileLogger;
        }

        public ConsoleUiLoggerFactory(
            ILogSink logSink,
            LogLevel coreMinLevel = LogLevel.Warning,
            LogLevel appMinLevel = LogLevel.Information,
            DownloadFileLogger? fileLogger = null)
        {
            _ui = null;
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
            LogLevel effectiveMinLevel = isCoreCategory ? _coreMinLevel : _appMinLevel;

            if (_logSink != null)
            {
                return new LogSinkLogger(_logSink, shortName, effectiveMinLevel, _fileLogger);
            }

            return new ConsoleUiLogger(_ui!, shortName, effectiveMinLevel, _fileLogger);
        }

        public void AddProvider(ILoggerProvider provider)
        {
            // No-op: standalone console bridge.
            // 空实现：独立控制台日志桥接器。
        }

        public void Dispose()
        {
            // UI layout and file logger lifetimes are owned by the caller.
            // UI 布局与文件日志器生命周期由调用方管理。
        }

        private sealed class ConsoleUiLogger(
            ConsoleUILayout ui,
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

                string timeStamp = DateTime.Now.ToString("HH:mm:ss.fff");
                string message = formatter(state, exception);

                (string levelTag, ConsoleColor levelColor, ConsoleColor messageColor) = logLevel switch
                {
                    LogLevel.Trace => ("TRC", ConsoleColor.DarkGray, ConsoleColor.DarkGray),
                    LogLevel.Debug => ("DBG", ConsoleColor.DarkGray, ConsoleColor.Gray),
                    LogLevel.Information => ("INF", ConsoleColor.Green, ConsoleColor.White),
                    LogLevel.Warning => ("WRN", ConsoleColor.Yellow, ConsoleColor.DarkYellow),
                    LogLevel.Error => ("ERR", ConsoleColor.Red, ConsoleColor.Red),
                    LogLevel.Critical => ("CRT", ConsoleColor.Magenta, ConsoleColor.Red),
                    _ => ("LOG", ConsoleColor.Gray, ConsoleColor.Gray)
                };

                ConsoleColor categoryColor = categoryName switch
                {
                    "WorkSteal" => ConsoleColor.Yellow,
                    "State" => ConsoleColor.Cyan,
                    "Progress" => ConsoleColor.DarkCyan,
                    _ => ConsoleColor.DarkCyan
                };

                string body = exception != null && !message.Contains(exception.Message, StringComparison.Ordinal)
                    ? $"{message} ({exception.Message})"
                    : message;

                fileLogger?.Write(logLevel, categoryName, message, exception);

                ui.WriteColoredSegments(
                    ($"[{timeStamp}] ", ConsoleColor.DarkGray),
                    ($"[{levelTag}] ", levelColor),
                    ($"[{categoryName}] ", categoryColor),
                    (body, messageColor));
            }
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
                    LogLevel.Trace => ("TRC", UiColors.DarkGray, ConsoleColor.DarkGray, UiColors.DarkGray, ConsoleColor.DarkGray),
                    LogLevel.Debug => ("DBG", UiColors.DarkGray, ConsoleColor.DarkGray, UiColors.Gray, ConsoleColor.Gray),
                    LogLevel.Information => ("INF", UiColors.Green, ConsoleColor.Green, UiColors.White, ConsoleColor.White),
                    LogLevel.Warning => ("WRN", UiColors.Orange, ConsoleColor.DarkYellow, UiColors.Yellow, ConsoleColor.Yellow),
                    LogLevel.Error => ("ERR", UiColors.Red, ConsoleColor.Red, UiColors.Red, ConsoleColor.Red),
                    LogLevel.Critical => ("CRT", UiColors.Red, ConsoleColor.Magenta, UiColors.Red, ConsoleColor.Red),
                    _ => ("LOG", UiColors.Gray, ConsoleColor.Gray, UiColors.Gray, ConsoleColor.Gray)
                };

                (Rgb catRgb, ConsoleColor catFallback) = categoryName switch
                {
                    "WorkSteal" => (UiColors.Yellow, ConsoleColor.Yellow),
                    "State" => (UiColors.Cyan, ConsoleColor.Cyan),
                    "Progress" => (UiColors.HtopCyan, ConsoleColor.DarkCyan),
                    _ => (UiColors.HtopCyan, ConsoleColor.DarkCyan)
                };

                string body = exception != null && !message.Contains(exception.Message, StringComparison.Ordinal)
                    ? $"{message} ({exception.Message})"
                    : message;

                fileLogger?.Write(logLevel, categoryName, message, exception);

                string shortCat = AbbreviateCategory(categoryName);
                string plainText = $"{timeStamp} {levelTag} {shortCat} {body}";

                ColoredSegment[] segments =
                [
                    new ColoredSegment($"{timeStamp} ", Fg: UiColors.DarkGray, FallbackFg: ConsoleColor.DarkGray),
                    new ColoredSegment($"{levelTag} ", Fg: levelRgb, Bold: logLevel >= LogLevel.Warning, FallbackFg: levelFallback),
                    new ColoredSegment($"{shortCat} ", Fg: catRgb, FallbackFg: catFallback),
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
