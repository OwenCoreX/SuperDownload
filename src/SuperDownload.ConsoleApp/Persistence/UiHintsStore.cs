using System;
using System.IO;
using System.Text;
using System.Text.Json;
using SuperDownload.ConsoleApp.Configuration;

namespace SuperDownload.ConsoleApp.Persistence
{
    /// <summary>
    /// Lightweight persistent store for one-time UI onboarding hints (e.g. dismissing mouse click hint after first use).
    /// Persisted at <c>&lt;AppContext.BaseDirectory&gt;/Configurations/ui-state.json</c>.
    /// 轻量级 UI 引导状态持久化存储器（例如用户首次点击鼠标后自动隐藏交互提示），
    /// 持久化于 <c>&lt;AppContext.BaseDirectory&gt;/Configurations/ui-state.json</c>。
    /// </summary>
    public static class UiHintsStore
    {
        public const string StateFileName = "ui-state.json";

        private static readonly object SyncLock = new();
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        private static readonly JsonSerializerOptions SerializerOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        private static bool? _cachedHasUsedMouse;

        private sealed class UiHintsState
        {
            public bool HasUsedMouse { get; set; }
        }

        public static string DefaultStateFilePath =>
            Path.Combine(AppContext.BaseDirectory, ConsoleSettingsManager.ConfigDirectoryName, StateFileName);

        /// <summary>
        /// Returns true if the user has already interacted with the TUI using a mouse click at least once.
        /// 返回用户是否已在终端界面中使用过至少一次鼠标点击。
        /// </summary>
        public static bool HasUsedMouse(string? filePath = null)
        {
            bool useCache = string.IsNullOrWhiteSpace(filePath);
            string targetPath = useCache ? DefaultStateFilePath : filePath!;

            lock (SyncLock)
            {
                if (useCache && _cachedHasUsedMouse.HasValue)
                {
                    return _cachedHasUsedMouse.Value;
                }

                bool value = LoadStateUnsafe(targetPath).HasUsedMouse;
                if (useCache)
                {
                    _cachedHasUsedMouse = value;
                }

                return value;
            }
        }

        /// <summary>
        /// Records that the user has performed a mouse click so the mouse onboarding hint is permanently dismissed.
        /// 记录用户已完成首次鼠标点击，此后不再显示鼠标交互引导提示。
        /// </summary>
        public static void MarkMouseUsed(string? filePath = null)
        {
            bool useCache = string.IsNullOrWhiteSpace(filePath);
            string targetPath = useCache ? DefaultStateFilePath : filePath!;

            lock (SyncLock)
            {
                if (useCache && _cachedHasUsedMouse == true)
                {
                    return;
                }

                UiHintsState state = LoadStateUnsafe(targetPath);
                if (state.HasUsedMouse)
                {
                    if (useCache)
                    {
                        _cachedHasUsedMouse = true;
                    }

                    return;
                }

                state.HasUsedMouse = true;
                if (useCache)
                {
                    _cachedHasUsedMouse = true;
                }

                SaveStateAtomicUnsafe(targetPath, state);
            }
        }

        private static UiHintsState LoadStateUnsafe(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return new UiHintsState();
                }

                string raw = File.ReadAllText(path, Encoding.UTF8);
                return JsonSerializer.Deserialize<UiHintsState>(raw, SerializerOptions) ?? new UiHintsState();
            }
            catch
            {
                return new UiHintsState();
            }
        }

        private static void SaveStateAtomicUnsafe(string path, UiHintsState state)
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
                // Best-effort persistence: never disrupt interactive UI on read-only file systems.
            }
        }
    }
}
