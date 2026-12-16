using System;
using Microsoft.Extensions.Logging;

namespace SuperDownload.ConsoleApp
{
    /// <summary>
    /// Lightweight ILoggerFactory based on Microsoft.Extensions.Logging.Abstractions that routes colored structured logs into <see cref="ConsoleUILayout"/> without corrupting the pinned bottom taskbar.
    /// 基于 Microsoft.Extensions.Logging.Abstractions 的轻量级 ILoggerFactory，将彩色结构化日志安全路由至 <see cref="ConsoleUILayout"/>，避免破坏底部固定任务栏布局。
    /// </summary>
    public sealed class ConsoleUiLoggerFactory : ILoggerFactory
    {
        private readonly ConsoleUILayout _ui;
        private readonly LogLevel _coreMinLevel;
        private readonly LogLevel _appMinLevel;

        public ConsoleUiLoggerFactory(
            ConsoleUILayout ui,
            LogLevel coreMinLevel = LogLevel.Warning,
            LogLevel appMinLevel = LogLevel.Information)
        {
            _ui = ui ?? throw new ArgumentNullException(nameof(ui));
            _coreMinLevel = coreMinLevel;
            _appMinLevel = appMinLevel;
        }

        public ILogger CreateLogger(string categoryName)
        {
            bool isCoreCategory = categoryName.StartsWith("SuperDownload.Core.", StringComparison.Ordinal);
            int lastDot = categoryName.LastIndexOf('.');
            string shortName = lastDot >= 0 ? categoryName[(lastDot + 1)..] : categoryName;
            LogLevel effectiveMinLevel = isCoreCategory ? _coreMinLevel : _appMinLevel;

            return new ConsoleUiLogger(_ui, shortName, effectiveMinLevel);
        }

        public void AddProvider(ILoggerProvider provider)
        {
            // No-op: standalone console bridge.
            // 空实现：独立控制台日志桥接器。
        }

        public void Dispose()
        {
            // UI layout lifetime is owned by the caller.
            // UI 布局生命周期由调用方管理。
        }

        private sealed class ConsoleUiLogger(ConsoleUILayout ui, string categoryName, LogLevel minLevel) : ILogger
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

                string body = exception != null
                    ? $"{message} ({exception.Message})"
                    : message;

                ui.WriteColoredSegments(
                    ($"[{timeStamp}] ", ConsoleColor.DarkGray),
                    ($"[{levelTag}] ", levelColor),
                    ($"[{categoryName}] ", categoryColor),
                    (body, messageColor));
            }
        }
    }
}
