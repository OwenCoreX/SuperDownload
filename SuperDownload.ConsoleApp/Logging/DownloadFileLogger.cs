using System;
using System.IO;
using System.Text;
using Microsoft.Extensions.Logging;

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
                    _writer.WriteLine($"{timestamp} [{levelTag,-5}] [{category}] Exception: {exception.GetType().FullName}: {exception.Message}");
                    if (!string.IsNullOrWhiteSpace(exception.StackTrace))
                    {
                        _writer.WriteLine(exception.StackTrace);
                    }
                }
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
