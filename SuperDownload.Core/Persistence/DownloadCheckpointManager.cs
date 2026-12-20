using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SuperDownload.Core.Chunking;
using SuperDownload.Core.Models;

namespace SuperDownload.Core.Persistence
{
    /// <summary>
    /// Summary metadata for an incomplete resumable task discovered in a download directory.
    /// 在下载目录中发现的未完成断点续传任务摘要信息。
    /// </summary>
    public sealed record IncompleteDownloadInfo
    {
        public required string CheckpointFilePath { get; init; }
        public required string TemporaryFilePath { get; init; }
        public required string DestinationPath { get; init; }
        public required string FileName { get; init; }
        public required string Url { get; init; }
        public long DownloadedBytes { get; init; }
        public long TotalBytes { get; init; }
        public double ProgressPercentage => TotalBytes > 0
            ? Math.Clamp((double)DownloadedBytes / TotalBytes * 100.0, 0.0, 100.0)
            : 0.0;
        public DateTime UpdatedAtUtc { get; init; }
        public bool IsIntegrityValid { get; init; }
        public string? ValidationError { get; init; }
        public string? MimeType { get; init; }
        public string? Etag { get; init; }
        public DateTime? LastModifiedUtc { get; init; }
        public bool SupportsRange { get; init; }
        public int ChunkCount { get; init; }
        public ExpectedHashInfo? ExpectedHash { get; init; }
    }

    /// <summary>
    /// Serializable checkpoint snapshot stored in *.superdownload.downloading.json with HMAC-SHA256 tamper protection.
    /// 存储于 *.superdownload.downloading.json 的可序列化断点快照，内置 HMAC-SHA256 防篡改签名。
    /// </summary>
    public sealed class DownloadCheckpointRecord
    {
        public int FormatVersion { get; set; } = 1;
        public string TaskId { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public string DestinationPath { get; set; } = string.Empty;
        public string TemporaryFilePath { get; set; } = string.Empty;
        public string MimeType { get; set; } = "application/octet-stream";
        public string? Etag { get; set; }
        public DateTime LastModifiedUtc { get; set; }
        public long? ContentLength { get; set; }
        public bool SupportsRange { get; set; }
        public long InitialChunkSize { get; set; }
        public long LastChunkSize { get; set; }
        public bool UsedMultiThread { get; set; }
        public long AccumulatedElapsedMilliseconds { get; set; }
        public DateTime CreatedAtUtc { get; set; }
        public DateTime UpdatedAtUtc { get; set; }
        public List<ChunkCheckpointRecord> Chunks { get; set; } = [];
        public string? ExpectedHashAlgorithm { get; set; }
        public string? ExpectedHashValue { get; set; }
        public string? ExpectedHashSource { get; set; }
        public string IntegritySignature { get; set; } = string.Empty;
    }

    public sealed class ChunkCheckpointRecord
    {
        public int Index { get; set; }
        public long StartByte { get; set; }
        public long EndByte { get; set; }
        public long DownloadedBytes { get; set; }
        public ChunkState State { get; set; }
        public string? ETag { get; set; }
    }

    /// <summary>
    /// Manages saving, scanning, integrity verification (anti-tamper HMAC-SHA256), and restoration of resumable download checkpoints.
    /// 管理断点续传文件的原子落盘、目录扫描、防篡改完整性校验（HMAC-SHA256）以及任务恢复。
    /// </summary>
    public static class DownloadCheckpointManager
    {
        public const string DownloadingExtension = ".superdownload.downloading";
        public const string CheckpointExtension = ".superdownload.downloading.json";
        public const string CheckpointSearchPattern = "*.superdownload.downloading.json";

        // Internal HMAC key used to detect manual tampering or corruption in *.superdownload.downloading.json.
        // 内置 HMAC 密钥，用于检测 *.superdownload.downloading.json 是否被用户手动修改或损坏。
        private static readonly byte[] IntegrityKey = SHA256.HashData(
            Encoding.UTF8.GetBytes("SuperDownload::Core::Checkpoint::Integrity::v1::8f3a9d2e-4c71-4b5a-9e12-6a0f7c3d8b11"));

        private static readonly object SaveLock = new();

        private static readonly JsonSerializerOptions SerializerOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        /// <summary>
        /// Atomically saves a signed checkpoint snapshot for the specified download task.
        /// 为指定下载任务原子写入带防篡改签名的断点续传快照文件。
        /// </summary>
        public static void Save(DownloadTask task, long accumulatedElapsedMilliseconds = 0)
        {
            ArgumentNullException.ThrowIfNull(task);

            List<Chunk> chunks = task.GetChunksSnapshot();
            var record = new DownloadCheckpointRecord
            {
                FormatVersion = 2,
                TaskId = task.Id,
                Url = task.Url,
                FileName = task.FileName,
                DestinationPath = Path.GetFullPath(task.DestinationPath),
                TemporaryFilePath = Path.GetFullPath(task.TemporaryFilePath),
                MimeType = task.MimeType,
                Etag = task.Etag,
                LastModifiedUtc = task.LastModified.Kind == DateTimeKind.Utc
                    ? task.LastModified
                    : task.LastModified.ToUniversalTime(),
                ContentLength = task.ContentLength,
                SupportsRange = task.SupportsRange,
                InitialChunkSize = task.InitialChunkSize,
                LastChunkSize = task.LastChunkSize,
                UsedMultiThread = task.UsedMultiThread,
                AccumulatedElapsedMilliseconds = Math.Max(0L, accumulatedElapsedMilliseconds),
                CreatedAtUtc = task.CreatedAt.Kind == DateTimeKind.Utc
                    ? task.CreatedAt
                    : task.CreatedAt.ToUniversalTime(),
                UpdatedAtUtc = DateTime.UtcNow,
                Chunks = chunks.Select(c => new ChunkCheckpointRecord
                {
                    Index = c.Index,
                    StartByte = c.StartByte,
                    EndByte = c.EndByte,
                    DownloadedBytes = c.DownloadedBytes,
                    State = c.IsCompleted ? ChunkState.Completed : ChunkState.Pending,
                    ETag = c.ETag
                }).ToList(),
                ExpectedHashAlgorithm = task.ExpectedHash?.Algorithm,
                ExpectedHashValue = task.ExpectedHash?.HexValue,
                ExpectedHashSource = task.ExpectedHash?.Source
            };

            WriteSignedRecord(record, task.CheckpointFilePath);
        }

        /// <summary>
        /// Updates only the persisted expected hash metadata in an existing verified checkpoint JSON file.
        /// 仅更新已校验断点续传 JSON 文件中持久化的预期哈希信息并重新签名落盘。
        /// </summary>
        public static void UpdateExpectedHash(string checkpointFilePath, ExpectedHashInfo? expectedHash)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(checkpointFilePath);

            DownloadCheckpointRecord record = ReadAndVerifyRecord(checkpointFilePath);
            record.FormatVersion = 2;
            record.ExpectedHashAlgorithm = expectedHash?.Algorithm;
            record.ExpectedHashValue = expectedHash?.HexValue;
            record.ExpectedHashSource = expectedHash?.Source;
            record.UpdatedAtUtc = DateTime.UtcNow;

            WriteSignedRecord(record, checkpointFilePath);
        }

        private static void WriteSignedRecord(DownloadCheckpointRecord record, string checkpointFilePath)
        {
            record.IntegritySignature = ComputeSignature(record);

            string checkpointPath = Path.GetFullPath(checkpointFilePath);
            string tempJsonPath = $"{checkpointPath}.tmp";

            lock (SaveLock)
            {
                string? directory = Path.GetDirectoryName(checkpointPath);
                if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                string json = JsonSerializer.Serialize(record, SerializerOptions);
                File.WriteAllText(tempJsonPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                File.Move(tempJsonPath, checkpointPath, overwrite: true);
            }
        }

        /// <summary>
        /// Scans a directory for all *.superdownload.downloading.json checkpoint files and verifies their integrity.
        /// 扫描指定目录下所有 *.superdownload.downloading.json 断点文件并检查其完整性。
        /// </summary>
        public static IReadOnlyList<IncompleteDownloadInfo> ScanIncompleteTasks(string directoryPath)
        {
            if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
            {
                return [];
            }

            string[] files;
            try
            {
                files = Directory.GetFiles(directoryPath, CheckpointSearchPattern, SearchOption.TopDirectoryOnly);
            }
            catch
            {
                return [];
            }

            var items = new List<IncompleteDownloadInfo>(files.Length);

            foreach (string checkpointPath in files)
            {
                items.Add(InspectCheckpoint(checkpointPath));
            }

            return items
                .OrderByDescending(x => x.UpdatedAtUtc)
                .ThenBy(x => x.FileName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// Loads and verifies a checkpoint file, throwing <see cref="CheckpointTamperedException"/> if tampered or corrupted.
        /// 读取并校验断点续传文件；若发现文件被篡改、签名不匹配或数据不一致，则抛出 <see cref="CheckpointTamperedException"/>。
        /// </summary>
        public static DownloadTask LoadAndVerifyTask(string checkpointFilePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(checkpointFilePath);

            if (!File.Exists(checkpointFilePath))
            {
                throw new CheckpointTamperedException(
                    checkpointFilePath,
                    $"Checkpoint file does not exist: '{checkpointFilePath}'.");
            }

            DownloadCheckpointRecord record = ReadAndVerifyRecord(checkpointFilePath);

            var restoredChunks = record.Chunks
                .OrderBy(c => c.Index)
                .Select(c =>
                {
                    var chunk = new Chunk(c.Index, c.StartByte, c.EndByte)
                    {
                        DownloadedBytes = c.DownloadedBytes,
                        ETag = c.ETag
                    };
                    chunk.ResetToPendingIfIncomplete();
                    return chunk;
                })
                .ToList();

            var task = new DownloadTask
            {
                Id = record.TaskId,
                Url = record.Url,
                DestinationPath = record.DestinationPath,
                FileName = record.FileName,
                MimeType = record.MimeType,
                Etag = record.Etag,
                LastModified = record.LastModifiedUtc,
                ContentLength = record.ContentLength,
                SupportsRange = record.SupportsRange,
                CreatedAt = record.CreatedAtUtc,
                State = DownloadState.Paused,
                Chunks = restoredChunks,
                InitialChunkSize = record.InitialChunkSize,
                LastChunkSize = record.LastChunkSize,
                UsedMultiThread = record.UsedMultiThread,
                IsResumedTask = true,
                AccumulatedElapsedMilliseconds = record.AccumulatedElapsedMilliseconds,
                ExpectedHash = BuildExpectedHashInfo(record)
            };

            return task;
        }

        /// <summary>
        /// Deletes the checkpoint JSON file and optionally the temporary *.superdownload.downloading data file.
        /// 删除断点续传 JSON 文件，并按需删除临时 *.superdownload.downloading 数据文件。
        /// </summary>
        public static void DeleteCheckpointFiles(string checkpointPath, string? temporaryFilePath = null, bool deleteTemporaryDataFile = false)
        {
            TryDeleteFile(checkpointPath);
            TryDeleteFile($"{checkpointPath}.tmp");

            if (deleteTemporaryDataFile && !string.IsNullOrWhiteSpace(temporaryFilePath))
            {
                TryDeleteFile(temporaryFilePath);
            }
        }

        public static void DeleteCheckpointFiles(DownloadTask task, bool deleteTemporaryDataFile = false)
        {
            ArgumentNullException.ThrowIfNull(task);
            DeleteCheckpointFiles(task.CheckpointFilePath, task.TemporaryFilePath, deleteTemporaryDataFile);
        }

        private static IncompleteDownloadInfo InspectCheckpoint(string checkpointPath)
        {
            string fallbackFileName = Path.GetFileName(checkpointPath);
            if (fallbackFileName.EndsWith(CheckpointExtension, StringComparison.OrdinalIgnoreCase))
            {
                fallbackFileName = fallbackFileName[..^CheckpointExtension.Length];
            }

            string fallbackTempPath = checkpointPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                ? checkpointPath[..^5]
                : $"{checkpointPath}{DownloadingExtension}";

            string fallbackDestPath = Path.Combine(
                Path.GetDirectoryName(checkpointPath) ?? string.Empty,
                fallbackFileName);

            DownloadCheckpointRecord? parsed = null;
            try
            {
                string raw = File.ReadAllText(checkpointPath, Encoding.UTF8);
                parsed = JsonSerializer.Deserialize<DownloadCheckpointRecord>(raw, SerializerOptions);
            }
            catch (Exception ex)
            {
                return new IncompleteDownloadInfo
                {
                    CheckpointFilePath = Path.GetFullPath(checkpointPath),
                    TemporaryFilePath = Path.GetFullPath(fallbackTempPath),
                    DestinationPath = Path.GetFullPath(fallbackDestPath),
                    FileName = fallbackFileName,
                    Url = string.Empty,
                    DownloadedBytes = 0,
                    TotalBytes = 0,
                    UpdatedAtUtc = File.GetLastWriteTimeUtc(checkpointPath),
                    IsIntegrityValid = false,
                    ValidationError = $"Invalid JSON format: {ex.Message}"
                };
            }

            if (parsed == null)
            {
                return new IncompleteDownloadInfo
                {
                    CheckpointFilePath = Path.GetFullPath(checkpointPath),
                    TemporaryFilePath = Path.GetFullPath(fallbackTempPath),
                    DestinationPath = Path.GetFullPath(fallbackDestPath),
                    FileName = fallbackFileName,
                    Url = string.Empty,
                    DownloadedBytes = 0,
                    TotalBytes = 0,
                    UpdatedAtUtc = File.GetLastWriteTimeUtc(checkpointPath),
                    IsIntegrityValid = false,
                    ValidationError = "Checkpoint file is empty."
                };
            }

            string? validationError = ValidateRecord(parsed, checkpointPath);
            long downloaded = parsed.Chunks?.Sum(c => Math.Max(0L, c.DownloadedBytes)) ?? 0L;
            long total = parsed.ContentLength ?? 0L;

            return new IncompleteDownloadInfo
            {
                CheckpointFilePath = Path.GetFullPath(checkpointPath),
                TemporaryFilePath = !string.IsNullOrWhiteSpace(parsed.TemporaryFilePath)
                    ? Path.GetFullPath(parsed.TemporaryFilePath)
                    : Path.GetFullPath(fallbackTempPath),
                DestinationPath = !string.IsNullOrWhiteSpace(parsed.DestinationPath)
                    ? Path.GetFullPath(parsed.DestinationPath)
                    : Path.GetFullPath(fallbackDestPath),
                FileName = !string.IsNullOrWhiteSpace(parsed.FileName) ? parsed.FileName : fallbackFileName,
                Url = parsed.Url ?? string.Empty,
                DownloadedBytes = downloaded,
                TotalBytes = total,
                UpdatedAtUtc = parsed.UpdatedAtUtc != default
                    ? parsed.UpdatedAtUtc
                    : File.GetLastWriteTimeUtc(checkpointPath),
                IsIntegrityValid = validationError == null,
                ValidationError = validationError,
                MimeType = parsed.MimeType,
                Etag = parsed.Etag,
                LastModifiedUtc = parsed.LastModifiedUtc != default ? parsed.LastModifiedUtc : null,
                SupportsRange = parsed.SupportsRange,
                ChunkCount = parsed.Chunks?.Count ?? 0,
                ExpectedHash = BuildExpectedHashInfo(parsed)
            };
        }

        private static DownloadCheckpointRecord ReadAndVerifyRecord(string checkpointPath)
        {
            DownloadCheckpointRecord? record;
            try
            {
                string raw = File.ReadAllText(checkpointPath, Encoding.UTF8);
                record = JsonSerializer.Deserialize<DownloadCheckpointRecord>(raw, SerializerOptions);
            }
            catch (Exception ex)
            {
                throw new CheckpointTamperedException(
                    checkpointPath,
                    $"Checkpoint JSON is corrupted or unreadable: {ex.Message}",
                    ex);
            }

            if (record == null)
            {
                throw new CheckpointTamperedException(checkpointPath, "Checkpoint JSON is empty.");
            }

            string? error = ValidateRecord(record, checkpointPath);
            if (error != null)
            {
                throw new CheckpointTamperedException(checkpointPath, error);
            }

            return record;
        }

        private static string? ValidateRecord(DownloadCheckpointRecord record, string checkpointPath)
        {
            if (record.FormatVersion is not (1 or 2))
            {
                return $"Unsupported checkpoint format version: {record.FormatVersion}.";
            }

            if (string.IsNullOrWhiteSpace(record.IntegritySignature))
            {
                return "Missing integrity signature (checkpoint may have been manually edited).";
            }

            string expectedSignature = ComputeSignature(record);
            if (!FixedTimeHexEquals(record.IntegritySignature, expectedSignature))
            {
                return "Integrity signature mismatch: checkpoint file was tampered with or corrupted.";
            }

            if (string.IsNullOrWhiteSpace(record.Url) ||
                string.IsNullOrWhiteSpace(record.DestinationPath) ||
                string.IsNullOrWhiteSpace(record.TemporaryFilePath))
            {
                return "Checkpoint is missing required URL or file path fields.";
            }

            string expectedTempPath = Path.GetFullPath(record.TemporaryFilePath);
            if (!File.Exists(expectedTempPath))
            {
                return $"Companion data file is missing: '{Path.GetFileName(expectedTempPath)}'.";
            }

            long actualDataLength = new FileInfo(expectedTempPath).Length;
            if (record.ContentLength is long contentLength and > 0 && actualDataLength > contentLength)
            {
                return $"Data file length ({actualDataLength:N0} B) exceeds expected ContentLength ({contentLength:N0} B).";
            }

            if (record.Chunks is { Count: > 0 })
            {
                var ordered = record.Chunks.OrderBy(c => c.StartByte).ToList();
                long prevEnd = -1;
                long maxWrittenOffset = 0;

                foreach (var c in ordered)
                {
                    if (c.StartByte < 0 || c.EndByte < c.StartByte)
                    {
                        return $"Chunk #{c.Index} has an invalid byte range [{c.StartByte}, {c.EndByte}].";
                    }

                    long totalBytes = c.EndByte - c.StartByte + 1;
                    if (c.DownloadedBytes < 0 || c.DownloadedBytes > totalBytes)
                    {
                        return $"Chunk #{c.Index} has invalid downloaded progress ({c.DownloadedBytes}/{totalBytes}).";
                    }

                    if (prevEnd >= 0 && c.StartByte <= prevEnd)
                    {
                        return $"Overlapping byte ranges detected around Chunk #{c.Index}.";
                    }

                    if (record.ContentLength is long cl and > 0 && c.EndByte >= cl)
                    {
                        return $"Chunk #{c.Index} exceeds file ContentLength ({cl}).";
                    }

                    if (c.DownloadedBytes > 0)
                    {
                        maxWrittenOffset = Math.Max(maxWrittenOffset, c.StartByte + c.DownloadedBytes);
                    }

                    prevEnd = c.EndByte;
                }

                if (actualDataLength < maxWrittenOffset)
                {
                    return $"Data file was truncated ({actualDataLength:N0} B < recorded offset {maxWrittenOffset:N0} B).";
                }
            }

            // Ensure checkpoint filename still matches the recorded destination path to prevent cross-file swapping.
            // 确保断点文件路径与记录的目标路径一致，防止将其他任务的 JSON 改名顶替。
            string expectedCheckpointName = Path.GetFileName($"{record.DestinationPath}{CheckpointExtension}");
            string actualCheckpointName = Path.GetFileName(checkpointPath);
            if (!string.Equals(expectedCheckpointName, actualCheckpointName, StringComparison.OrdinalIgnoreCase))
            {
                return $"Checkpoint filename mismatch: expected '{expectedCheckpointName}', found '{actualCheckpointName}'.";
            }

            return null;
        }

        private static string ComputeSignature(DownloadCheckpointRecord record)
        {
            var sb = new StringBuilder(1024);
            sb.Append("v=").Append(record.FormatVersion).Append('\n');
            sb.Append("id=").Append(record.TaskId).Append('\n');
            sb.Append("url=").Append(record.Url).Append('\n');
            sb.Append("file=").Append(record.FileName).Append('\n');
            sb.Append("dest=").Append(record.DestinationPath).Append('\n');
            sb.Append("temp=").Append(record.TemporaryFilePath).Append('\n');
            sb.Append("mime=").Append(record.MimeType).Append('\n');
            sb.Append("etag=").Append(record.Etag ?? string.Empty).Append('\n');
            sb.Append("lm=").Append(record.LastModifiedUtc.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("len=").Append(record.ContentLength?.ToString(CultureInfo.InvariantCulture) ?? "null").Append('\n');
            sb.Append("range=").Append(record.SupportsRange ? '1' : '0').Append('\n');
            sb.Append("initChunk=").Append(record.InitialChunkSize.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("lastChunk=").Append(record.LastChunkSize.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("mt=").Append(record.UsedMultiThread ? '1' : '0').Append('\n');
            sb.Append("elapsed=").Append(record.AccumulatedElapsedMilliseconds.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("created=").Append(record.CreatedAtUtc.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("updated=").Append(record.UpdatedAtUtc.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture)).Append('\n');

            if (record.Chunks != null)
            {
                foreach (var c in record.Chunks)
                {
                    sb.Append("c=")
                      .Append(c.Index.ToString(CultureInfo.InvariantCulture)).Append('|')
                      .Append(c.StartByte.ToString(CultureInfo.InvariantCulture)).Append('|')
                      .Append(c.EndByte.ToString(CultureInfo.InvariantCulture)).Append('|')
                      .Append(c.DownloadedBytes.ToString(CultureInfo.InvariantCulture)).Append('|')
                      .Append(((int)c.State).ToString(CultureInfo.InvariantCulture)).Append('|')
                      .Append(c.ETag ?? string.Empty).Append('\n');
                }
            }

            if (record.FormatVersion >= 2)
            {
                sb.Append("expectedHash=")
                  .Append(record.ExpectedHashAlgorithm ?? string.Empty).Append('|')
                  .Append(record.ExpectedHashValue ?? string.Empty).Append('|')
                  .Append(record.ExpectedHashSource ?? string.Empty).Append('\n');
            }

            byte[] payloadBytes = Encoding.UTF8.GetBytes(sb.ToString());
            byte[] mac = HMACSHA256.HashData(IntegrityKey, payloadBytes);
            return Convert.ToHexStringLower(mac);
        }

        private static ExpectedHashInfo? BuildExpectedHashInfo(DownloadCheckpointRecord record)
        {
            if (string.IsNullOrWhiteSpace(record.ExpectedHashAlgorithm) ||
                string.IsNullOrWhiteSpace(record.ExpectedHashValue))
            {
                return null;
            }

            string source = string.IsNullOrWhiteSpace(record.ExpectedHashSource)
                ? "User"
                : record.ExpectedHashSource;
            return new ExpectedHashInfo(
                record.ExpectedHashAlgorithm.Trim(),
                record.ExpectedHashValue.Trim().ToLowerInvariant(),
                source);
        }

        private static bool FixedTimeHexEquals(string left, string right)
        {
            byte[] a = Encoding.UTF8.GetBytes(left.Trim().ToLowerInvariant());
            byte[] b = Encoding.UTF8.GetBytes(right.Trim().ToLowerInvariant());
            return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // Ignore best-effort cleanup errors.
                // 忽略清理过程中的非致命异常。
            }
        }
    }
}
