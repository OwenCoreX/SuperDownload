using System;
using System.IO;
using System.Text;
using System.Text.Json;
using SuperDownload.ConsoleApp.Configuration;

namespace SuperDownload.ConsoleApp.Updates
{
    /// <summary>
    /// Thread-safe, atomic JSON persistence for update-check state and cache (<c>Configurations/update-state.json</c>).
    /// 线程安全的原子 JSON 状态存储器（<c>Configurations/update-state.json</c>），支持更新通道切换时自动使旧缓存失效。
    /// </summary>
    public static class UpdateStateStore
    {
        public const string StateFileName = "update-state.json";

        private static readonly object SyncLock = new();
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        private static readonly JsonSerializerOptions SerializerOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        public static string DefaultStateFilePath =>
            Path.Combine(AppContext.BaseDirectory, ConsoleSettingsManager.ConfigDirectoryName, StateFileName);

        /// <summary>
        /// Loads the update state for <paramref name="activeChannel"/>.
        /// If the persisted channel differs from <paramref name="activeChannel"/>, invalidates <c>ETag</c>,
        /// <c>LastCheckedAtUtc</c>, and <c>CachedRelease</c> while preserving <c>SkippedVersion</c>.
        /// </summary>
        public static UpdateStateData LoadForChannel(string activeChannel, string? filePath = null)
        {
            string normalizedChannel = ConsoleAppSettings.NormalizeUpdateChannel(activeChannel);
            string targetPath = ResolvePath(filePath);

            lock (SyncLock)
            {
                UpdateStateData state = LoadRawUnsafe(targetPath);
                string persistedChannel = ConsoleAppSettings.NormalizeUpdateChannel(state.Channel);
                if (!string.Equals(persistedChannel, normalizedChannel, StringComparison.OrdinalIgnoreCase))
                {
                    state.Channel = normalizedChannel;
                    state.ETag = null;
                    state.LastCheckedAtUtc = null;
                    state.CachedRelease = null;
                    SaveRawUnsafe(targetPath, state);
                }
                else
                {
                    state.Channel = normalizedChannel;
                }

                return state;
            }
        }

        public static void Save(UpdateStateData state, string? filePath = null)
        {
            ArgumentNullException.ThrowIfNull(state);
            string targetPath = ResolvePath(filePath);
            state.Channel = ConsoleAppSettings.NormalizeUpdateChannel(state.Channel);

            lock (SyncLock)
            {
                SaveRawUnsafe(targetPath, state);
            }
        }

        public static void SetSkippedVersion(string? skippedVersion, string activeChannel, string? filePath = null)
        {
            string targetPath = ResolvePath(filePath);
            string normalizedChannel = ConsoleAppSettings.NormalizeUpdateChannel(activeChannel);

            lock (SyncLock)
            {
                UpdateStateData state = LoadRawUnsafe(targetPath);
                state.Channel = normalizedChannel;
                state.SkippedVersion = string.IsNullOrWhiteSpace(skippedVersion) ? null : skippedVersion.Trim();
                SaveRawUnsafe(targetPath, state);
            }
        }

        private static string ResolvePath(string? filePath) =>
            string.IsNullOrWhiteSpace(filePath) ? DefaultStateFilePath : filePath;

        private static UpdateStateData LoadRawUnsafe(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return new UpdateStateData();
                }

                string raw = File.ReadAllText(path, Encoding.UTF8);
                return JsonSerializer.Deserialize<UpdateStateData>(raw, SerializerOptions) ?? new UpdateStateData();
            }
            catch
            {
                return new UpdateStateData();
            }
        }

        private static void SaveRawUnsafe(string path, UpdateStateData state)
        {
            try
            {
                string? directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                string json = JsonSerializer.Serialize(state, SerializerOptions);
                string tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
                File.WriteAllText(tempPath, json, Utf8NoBom);
                File.Move(tempPath, path, overwrite: true);
            }
            catch
            {
                // Best-effort persistence: never crash on read-only file systems.
            }
        }
    }
}
