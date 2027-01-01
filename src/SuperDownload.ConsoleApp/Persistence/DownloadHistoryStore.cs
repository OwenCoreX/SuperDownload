using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace SuperDownload.ConsoleApp.Persistence
{
    /// <summary>
    /// Persistent record representing a completed or failed download task in the history log.
    /// 表示历史记录中已完成或失败下载任务的持久化条目。
    /// </summary>
    public sealed record DownloadHistoryEntry
    {
        public string Id { get; init; } = Guid.NewGuid().ToString("N");
        public DateTimeOffset TimestampUtc { get; init; } = DateTimeOffset.UtcNow;
        public string FileName { get; init; } = string.Empty;
        public string Url { get; init; } = string.Empty;
        public List<string> MirrorUrls { get; init; } = new();
        public string DestinationPath { get; init; } = string.Empty;
        public long TotalBytes { get; init; }
        public long DownloadedBytes { get; init; }
        public double AverageSpeedBps { get; init; }
        public long DurationMs { get; init; }
        public bool IsSuccess { get; init; }
        public string? ErrorSummary { get; init; }
        public Dictionary<string, string> Hashes { get; init; } = new();
        public string? ExpectedHashAlgorithm { get; init; }
        public string? ExpectedHashValue { get; init; }
        public string HashVerificationStatus { get; init; } = "None";
        public bool HasHtmlWarning { get; init; }
    }

    /// <summary>
    /// Thread-safe JSON store for download history persisted at <c>&lt;AppContext.BaseDirectory&gt;/History/history.json</c>.
    /// 线程安全的下载历史记录 JSON 存储器，持久化于 <c>&lt;AppContext.BaseDirectory&gt;/History/history.json</c>。
    /// </summary>
    public static class DownloadHistoryStore
    {
        private const int MaxEntries = 500;

        private static readonly object SyncLock = new();
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        private static readonly JsonSerializerOptions SerializerOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        /// <summary>
        /// Gets the absolute path to the history JSON file.
        /// 获取历史记录 JSON 文件的绝对路径。
        /// </summary>
        public static string HistoryFilePath =>
            Path.Combine(AppContext.BaseDirectory, "History", "history.json");

        /// <summary>
        /// Loads all saved download history entries ordered newest first.
        /// Returns an empty list if the file does not exist or cannot be parsed.
        /// 加载所有已保存的下载历史条目（按时间倒序）；若文件不存在或损坏则返回空列表。
        /// </summary>
        public static List<DownloadHistoryEntry> LoadAll()
        {
            lock (SyncLock)
            {
                return LoadAllUnsafe();
            }
        }

        /// <summary>
        /// Prepends a new history entry (newest first), caps the store at 500 entries, and persists atomically.
        /// 将新历史条目插入队首（最新在前），限制最多保留 500 条并执行原子写入。
        /// </summary>
        public static void Append(DownloadHistoryEntry entry)
        {
            ArgumentNullException.ThrowIfNull(entry);

            DownloadHistoryEntry normalized = string.IsNullOrWhiteSpace(entry.Id)
                ? entry with { Id = Guid.NewGuid().ToString("N") }
                : entry;

            lock (SyncLock)
            {
                List<DownloadHistoryEntry> entries = LoadAllUnsafe();
                entries.RemoveAll(e => string.Equals(e.Id, normalized.Id, StringComparison.OrdinalIgnoreCase));
                entries.Insert(0, normalized);

                if (entries.Count > MaxEntries)
                {
                    entries.RemoveRange(MaxEntries, entries.Count - MaxEntries);
                }

                SaveAllAtomicUnsafe(entries);
            }
        }

        /// <summary>
        /// Removes the history entry matching <paramref name="id"/> and persists the change atomically.
        /// 按 <paramref name="id"/> 删除对应历史条目并执行原子持久化。
        /// </summary>
        public static bool Remove(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return false;
            }

            lock (SyncLock)
            {
                List<DownloadHistoryEntry> entries = LoadAllUnsafe();
                int removed = entries.RemoveAll(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
                if (removed == 0)
                {
                    return false;
                }

                SaveAllAtomicUnsafe(entries);
                return true;
            }
        }

        /// <summary>
        /// Removes all history entries and persists an empty list atomically.
        /// 清空所有历史条目并原子持久化空列表。
        /// </summary>
        public static void Clear()
        {
            lock (SyncLock)
            {
                SaveAllAtomicUnsafe([]);
            }
        }

        private static List<DownloadHistoryEntry> LoadAllUnsafe()
        {
            string path = HistoryFilePath;
            if (!File.Exists(path))
            {
                return [];
            }

            try
            {
                string json = File.ReadAllText(path, Utf8NoBom);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return [];
                }

                List<DownloadHistoryEntry>? parsed = JsonSerializer.Deserialize<List<DownloadHistoryEntry>>(json, SerializerOptions);
                if (parsed == null)
                {
                    return [];
                }

                var result = new List<DownloadHistoryEntry>(parsed.Count);
                foreach (DownloadHistoryEntry? item in parsed)
                {
                    if (item == null)
                    {
                        continue;
                    }

                    result.Add(item with
                    {
                        Id = string.IsNullOrWhiteSpace(item.Id) ? Guid.NewGuid().ToString("N") : item.Id,
                        FileName = item.FileName ?? string.Empty,
                        Url = item.Url ?? string.Empty,
                        MirrorUrls = item.MirrorUrls ?? new List<string>(),
                        DestinationPath = item.DestinationPath ?? string.Empty,
                        Hashes = item.Hashes ?? new Dictionary<string, string>(),
                        HashVerificationStatus = string.IsNullOrWhiteSpace(item.HashVerificationStatus)
                            ? "None"
                            : item.HashVerificationStatus
                    });
                }

                return result;
            }
            catch
            {
                return [];
            }
        }

        private static void SaveAllAtomicUnsafe(List<DownloadHistoryEntry> entries)
        {
            string targetPath = HistoryFilePath;
            string? directory = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                string json = JsonSerializer.Serialize(entries, SerializerOptions);
                File.WriteAllText(tempPath, json, Utf8NoBom);
                File.Move(tempPath, targetPath, overwrite: true);
            }
            catch
            {
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch
                {
                    // Ignore cleanup errors for orphaned temp file.
                }

                throw;
            }
        }
    }
}
