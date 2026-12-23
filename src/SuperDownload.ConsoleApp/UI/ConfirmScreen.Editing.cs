using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using SuperDownload.ConsoleApp.Configuration;
using SuperDownload.ConsoleApp.Localization;
using SuperDownload.Core.Helpers;
using SuperDownload.Core.Models;

namespace SuperDownload.ConsoleApp.UI
{
    public static partial class ConfirmScreen
    {
        private static void ClearAllInlineEdits(RenderState state)
        {
            state.IsEditingFileName = false;
            state.IsEditingSaveDirectory = false;
            state.IsEditingProxyUrl = false;
            state.IsEditingHeader = false;
            state.IsEditingMirror = false;
            state.IsEditingExpectedHash = false;
        }

        private static void EnterSaveDirectoryEditMode(RenderState state)
        {
            ClearAllInlineEdits(state);
            state.IsEditingSaveDirectory = true;
            state.EditBuffer = state.CurrentSaveDirectory;
            state.EditCursor = state.EditBuffer.Length;
        }

        private static void PickSaveDirectoryWithDialog(
            ConsoleStrings strings,
            RenderState state,
            BlockingCollection<ScreenEvent> events)
        {
            string? initialDir = state.CurrentSaveDirectory;
            if (state.IsEditingSaveDirectory && !string.IsNullOrWhiteSpace(state.EditBuffer))
            {
                try
                {
                    initialDir = SaveDirectoryResolver.Resolve(state.EditBuffer.Trim().Trim('"'));
                }
                catch
                {
                    // Fall back to CurrentSaveDirectory.
                }
            }

            FolderPickerResult pickerResult = FolderPicker.PickFolder(
                initialDirectory: initialDir,
                title: strings.SettingsEditorFolderDialogTitle);

            // Drain any stale console input events queued while the OS dialog was open.
            while (events.TryTake(out _))
            {
            }

            switch (pickerResult.Status)
            {
                case FolderPickerStatus.Selected when !string.IsNullOrWhiteSpace(pickerResult.SelectedPath):
                    state.CurrentSaveDirectory = pickerResult.SelectedPath;
                    state.SaveDirectoryChanged = true;
                    state.IsEditingSaveDirectory = false;
                    state.EditBuffer = pickerResult.SelectedPath;
                    state.EditCursor = state.EditBuffer.Length;
                    state.StatusMessage = strings.ConfirmSaveDirUpdated(pickerResult.SelectedPath);
                    state.StatusIsError = false;
                    break;

                case FolderPickerStatus.Cancelled:
                    break;

                case FolderPickerStatus.Unavailable:
                    state.StatusMessage = strings.SettingsEditorFolderPickerUnavailable(
                        pickerResult.ErrorMessage ?? "Unavailable");
                    state.StatusIsError = false;
                    break;

                default:
                    state.StatusMessage = strings.SettingsEditorFolderPickerFailed(
                        pickerResult.ErrorMessage ?? "Unknown error");
                    state.StatusIsError = true;
                    break;
            }
        }

        private static void EnterFileNameEditMode(RenderState state)
        {
            ClearAllInlineEdits(state);
            state.IsEditingFileName = true;
            state.EditBuffer = state.CurrentFileName;

            // Place cursor right before the file extension (e.g. before ".iso").
            // 将光标定位到扩展名之前（例如 ".iso" 之前）。
            string ext = Path.GetExtension(state.EditBuffer);
            if (!string.IsNullOrEmpty(ext) && state.EditBuffer.Length > ext.Length)
            {
                state.EditCursor = state.EditBuffer.Length - ext.Length;
            }
            else
            {
                state.EditCursor = state.EditBuffer.Length;
            }
        }

        private static void EnterHeaderEditMode(RenderState state)
        {
            ClearAllInlineEdits(state);
            state.IsEditingHeader = true;
            state.EditBuffer = string.Empty;
            state.EditCursor = 0;
        }

        private static void EnterMirrorEditMode(RenderState state)
        {
            ClearAllInlineEdits(state);
            state.IsEditingMirror = true;
            state.EditBuffer = string.Empty;
            state.EditCursor = 0;
        }

        private static void EnterExpectedHashEditMode(RenderState state)
        {
            ClearAllInlineEdits(state);
            state.IsEditingExpectedHash = true;

            string? clip = ClipboardHelper.TryGetText();
            ExpectedHashInfo? clipHash = ExpectedHashExtractor.TryParseUserInput(clip);
            if (clipHash != null)
            {
                state.EditBuffer = $"{clipHash.Algorithm}:{clipHash.HexValue}";
            }
            else if (state.CurrentExpectedHash != null)
            {
                state.EditBuffer = $"{state.CurrentExpectedHash.Algorithm}:{state.CurrentExpectedHash.HexValue}";
            }
            else
            {
                state.EditBuffer = string.Empty;
            }

            state.EditCursor = state.EditBuffer.Length;
        }

        private static void CycleOrEditProxyMode(RenderState state, bool editIfAlreadyCustom)
        {
            if (string.Equals(state.CurrentProxyMode, "custom", StringComparison.OrdinalIgnoreCase))
            {
                if (editIfAlreadyCustom)
                {
                    EnterProxyUrlEditMode(state, previousMode: "custom");
                    return;
                }

                state.CurrentProxyMode = "system";
                state.ProxyChanged = true;
                return;
            }

            if (string.Equals(state.CurrentProxyMode, "system", StringComparison.OrdinalIgnoreCase))
            {
                state.CurrentProxyMode = "direct";
                state.ProxyChanged = true;
                return;
            }

            // direct -> custom (enter inline proxy URL editor immediately)
            EnterProxyUrlEditMode(state, previousMode: state.CurrentProxyMode);
        }

        private static void EnterProxyUrlEditMode(RenderState state, string previousMode)
        {
            state.PreviousProxyModeBeforeEdit = previousMode;
            state.CurrentProxyMode = "custom";
            ClearAllInlineEdits(state);
            state.IsEditingProxyUrl = true;
            state.EditBuffer = state.CurrentProxyUrl;
            state.EditCursor = state.EditBuffer.Length;
        }

        private static ConfirmResult? CommitEdit(ConsoleStrings strings, RenderState state)
        {
            if (state.IsEditingFileName)
            {
                string sanitized = SanitizeFileName(state.EditBuffer).Trim();
                if (!string.IsNullOrWhiteSpace(sanitized))
                {
                    state.CurrentFileName = sanitized;
                }

                state.IsEditingFileName = false;
                return null;
            }

            if (state.IsEditingSaveDirectory)
            {
                string raw = state.EditBuffer.Trim().Trim('"');
                if (string.IsNullOrWhiteSpace(raw))
                {
                    state.IsEditingSaveDirectory = false;
                    state.EditBuffer = state.CurrentSaveDirectory;
                    return null;
                }

                try
                {
                    string resolved = SaveDirectoryResolver.Resolve(raw);
                    state.CurrentSaveDirectory = resolved;
                    state.SaveDirectoryChanged = true;
                    state.IsEditingSaveDirectory = false;
                    state.StatusMessage = strings.ConfirmSaveDirUpdated(resolved);
                    state.StatusIsError = false;
                }
                catch (Exception ex)
                {
                    state.StatusMessage = strings.ConfirmSaveDirInvalid(ex.Message);
                    state.StatusIsError = true;
                }

                return null;
            }

            if (state.IsEditingProxyUrl)
            {
                state.CurrentProxyUrl = state.EditBuffer.Trim();
                state.CurrentProxyMode = "custom";
                state.ProxyChanged = true;
                state.IsEditingProxyUrl = false;
                return null;
            }

            if (state.IsEditingHeader)
            {
                string raw = state.EditBuffer.Trim();
                state.IsEditingHeader = false;
                if (string.IsNullOrEmpty(raw))
                {
                    return null;
                }

                int colon = raw.IndexOf(':');
                if (colon <= 0)
                {
                    state.StatusMessage = strings.IsZhCn
                        ? "请求头格式无效，请使用 \"Key: Value\" 格式（如 Referer: https://...）。"
                        : "Invalid header format. Use \"Key: Value\" (e.g. Referer: https://...).";
                    state.StatusIsError = true;
                    return null;
                }

                string key = raw[..colon].Trim();
                string val = raw[(colon + 1)..].Trim();
                if (string.IsNullOrEmpty(key))
                {
                    return null;
                }

                if (string.IsNullOrEmpty(val))
                {
                    state.CurrentHeaders.Remove(key);
                }
                else
                {
                    state.CurrentHeaders[key] = val;
                }

                state.HeadersChanged = true;
                state.StatusMessage = strings.IsZhCn
                    ? $"已更新请求头: {key}"
                    : $"Updated header: {key}";
                state.StatusIsError = false;
                return null;
            }

            if (state.IsEditingMirror)
            {
                string raw = state.EditBuffer.Trim();
                state.IsEditingMirror = false;
                if (string.IsNullOrEmpty(raw))
                {
                    return null;
                }

                ParsedInputResult parsed = InputUrlParser.Parse(raw, strings.IsZhCn);
                if (!parsed.IsValid)
                {
                    state.StatusMessage = strings.IsZhCn
                        ? "无效的镜像 URL，请输入有效的 HTTP/HTTPS 链接。"
                        : "Invalid mirror URL. Enter a valid HTTP/HTTPS URL.";
                    state.StatusIsError = true;
                    return null;
                }

                bool added = false;
                var candidates = new List<string> { parsed.PrimaryUrl };
                candidates.AddRange(parsed.MirrorUrls);
                foreach (string url in candidates)
                {
                    if (!state.CurrentMirrors.Contains(url, StringComparer.Ordinal))
                    {
                        state.CurrentMirrors.Add(url);
                        added = true;
                    }
                }

                if (added)
                {
                    state.MirrorsChanged = true;
                    return BuildResult(ConfirmAction.Retry, state);
                }

                state.StatusMessage = strings.IsZhCn
                    ? "该镜像链接已存在于列表中。"
                    : "Mirror URL is already in the list.";
                state.StatusIsError = false;
                return null;
            }

            if (state.IsEditingExpectedHash)
            {
                string raw = state.EditBuffer.Trim();
                state.IsEditingExpectedHash = false;
                if (string.IsNullOrEmpty(raw))
                {
                    state.CurrentExpectedHash = null;
                    state.ExpectedHashChanged = true;
                    return null;
                }

                ExpectedHashInfo? parsed = ExpectedHashExtractor.TryParseUserInput(raw);
                if (parsed == null)
                {
                    state.StatusMessage = strings.SummaryVerifyPasteInvalid;
                    state.StatusIsError = true;
                    return null;
                }

                state.CurrentExpectedHash = parsed;
                state.ExpectedHashChanged = true;
                state.StatusMessage = strings.IsZhCn
                    ? $"已设置预期哈希 ({parsed.Algorithm})"
                    : $"Expected hash set ({parsed.Algorithm})";
                state.StatusIsError = false;
                return null;
            }

            return null;
        }

        private static void CancelEdit(RenderState state)
        {
            if (state.IsEditingFileName)
            {
                state.IsEditingFileName = false;
                state.EditBuffer = state.CurrentFileName;
                return;
            }

            if (state.IsEditingSaveDirectory)
            {
                state.IsEditingSaveDirectory = false;
                state.EditBuffer = state.CurrentSaveDirectory;
                return;
            }

            if (state.IsEditingProxyUrl)
            {
                state.IsEditingProxyUrl = false;
                if (string.IsNullOrWhiteSpace(state.CurrentProxyUrl))
                {
                    state.CurrentProxyMode = state.PreviousProxyModeBeforeEdit;
                }

                state.EditBuffer = state.CurrentProxyUrl;
                return;
            }

            ClearAllInlineEdits(state);
            state.EditBuffer = string.Empty;
            state.EditCursor = 0;
        }

        private static ConfirmResult? HandleEditKey(
            ConsoleKeyEvent key,
            ConsoleStrings strings,
            RenderState state,
            BlockingCollection<ScreenEvent> events)
        {
            if (state.IsEditingSaveDirectory && key.ConsoleKey == ConsoleKey.F2)
            {
                PickSaveDirectoryWithDialog(strings, state, events);
                return null;
            }

            if (key.Ctrl && key.ConsoleKey == ConsoleKey.V)
            {
                string? clip = ClipboardHelper.TryGetText();
                if (!string.IsNullOrEmpty(clip))
                {
                    var sanitized = new StringBuilder(clip.Length);
                    foreach (char c in clip)
                    {
                        if (c < 0x20 || char.IsControl(c))
                        {
                            continue;
                        }

                        if (state.IsEditingFileName && InvalidFileNameChars.Contains(c))
                        {
                            continue;
                        }

                        sanitized.Append(c);
                    }

                    if (sanitized.Length > 0)
                    {
                        string text = sanitized.ToString();
                        state.EditBuffer = state.EditBuffer.Insert(state.EditCursor, text);
                        state.EditCursor += text.Length;
                    }
                }

                return null;
            }

            switch (key.ConsoleKey)
            {
                case ConsoleKey.Enter:
                    return CommitEdit(strings, state);

                case ConsoleKey.Escape:
                    CancelEdit(state);
                    return null;

                case ConsoleKey.LeftArrow:
                    state.EditCursor = Math.Max(0, state.EditCursor - 1);
                    return null;

                case ConsoleKey.RightArrow:
                    state.EditCursor = Math.Min(state.EditBuffer.Length, state.EditCursor + 1);
                    return null;

                case ConsoleKey.Home:
                    state.EditCursor = 0;
                    return null;

                case ConsoleKey.End:
                    state.EditCursor = state.EditBuffer.Length;
                    return null;

                case ConsoleKey.Backspace:
                    if (state.EditCursor > 0 && state.EditBuffer.Length > 0)
                    {
                        state.EditBuffer = state.EditBuffer.Remove(state.EditCursor - 1, 1);
                        state.EditCursor--;
                    }

                    return null;

                case ConsoleKey.Delete:
                    if (state.EditCursor < state.EditBuffer.Length)
                    {
                        state.EditBuffer = state.EditBuffer.Remove(state.EditCursor, 1);
                    }

                    return null;

                default:
                    char ch = key.UnicodeChar;
                    bool isValidChar = !key.Ctrl && !key.Alt && ch >= 0x20 && !char.IsControl(ch);
                    if (state.IsEditingFileName)
                    {
                        isValidChar = isValidChar && !InvalidFileNameChars.Contains(ch);
                    }

                    if (isValidChar)
                    {
                        state.EditBuffer = state.EditBuffer.Insert(state.EditCursor, ch.ToString());
                        state.EditCursor++;
                    }

                    return null;
            }
        }

        private static void OpenFolderInShell(string saveDirectory, ConsoleStrings strings, RenderState state)
        {
            if (string.IsNullOrWhiteSpace(saveDirectory))
            {
                return;
            }

            try
            {
                string fullDir = Path.GetFullPath(saveDirectory);
                if (ShellLauncher.OpenFolder(fullDir, createIfMissing: true, out string? error))
                {
                    state.StatusMessage = strings.ConfirmOpenFolderSuccess(fullDir);
                    state.StatusIsError = false;
                }
                else
                {
                    state.StatusMessage = strings.ConfirmOpenFolderFailed(error ?? "Unknown error");
                    state.StatusIsError = true;
                }
            }
            catch (Exception ex)
            {
                state.StatusMessage = strings.ConfirmOpenFolderFailed(ex.Message);
                state.StatusIsError = true;
            }
        }

    }
}
