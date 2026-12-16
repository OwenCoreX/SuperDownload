using System;
using Microsoft.Extensions.Logging;

namespace SuperDownload.ConsoleApp
{
    /// <summary>
    /// Lightweight ILoggerFactory that routes Core diagnostic logs into <see cref="ConsoleUILayout"/> without corrupting the pinned bottom taskbar.
    /// 轻量级 ILoggerFactory：将 Core 层的诊断日志安全路由至 <see cref="ConsoleUILayout"/>，避免破坏底部固定任务栏布局。
    /// </summary>
    public sealed class ConsoleUiLoggerFactory : ILoggerFactory
    {
        private readonly ConsoleUILayout _ui;
        private readonly LogLevel _minLevel;

        public ConsoleUiLoggerFactory(ConsoleUILayout ui, LogLevel minLevel = LogLevel.Warning)
        {
            _ui = ui ?? throw new ArgumentNullException(nameof(ui));
            _minLevel = minLevel;
        }

        public ILogger CreateLogger(string categoryName)
        {
            int lastDot = categoryName.LastIndexOf('.');
            string shortName = lastDot >= 0 ? categoryName[(lastDot + 1)..] : categoryName;
            return new ConsoleUiLogger(_ui, shortName, _minLevel);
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
                string levelTag = logLevel switch
                {
                    LogLevel.Trace => "TRC",
                    LogLevel.Debug => "DBG",
                    LogLevel.Information => "INF",
                    LogLevel.Warning => "WRN",
                    LogLevel.Error => "ERR",
                    LogLevel.Critical => "CRT",
                    _ => "LOG"
                };

                ConsoleColor? color = logLevel switch
                {
                    LogLevel.Warning => ConsoleColor.DarkYellow,
                    LogLevel.Error or LogLevel.Critical => ConsoleColor.Red,
                    LogLevel.Debug or LogLevel.Trace => ConsoleColor.DarkGray,
                    _ => ConsoleColor.Gray
                };

                string line = exception != null
                    ? $"[{timeStamp}] [{levelTag}] [{categoryName}] {message} ({exception.Message})"
                    : $"[{timeStamp}] [{levelTag}] [{categoryName}] {message}";

                ui.WriteLog(line, color);
            }
        }
    }
}
