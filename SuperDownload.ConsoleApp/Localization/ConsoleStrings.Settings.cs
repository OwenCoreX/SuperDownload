namespace SuperDownload.ConsoleApp.Localization
{
    public sealed partial class ConsoleStrings
    {
        public string TaskBarEditSettingsLabel => IsZhCn
            ? "修改设置"
            : "Edit Settings";

        public string TaskBarPasteLabel => IsZhCn
            ? "粘贴"
            : "Paste";

        public string SettingsEditorTitle => IsZhCn
            ? "SuperDownload 设置编辑器 (settings.superdownload.jsonc)"
            : "SuperDownload Settings Editor (settings.superdownload.jsonc)";

        public string SettingsEditorModifiedTag => IsZhCn
            ? "[已修改]"
            : "[Modified]";

        public string SettingsEditorBarEditToggle => IsZhCn
            ? "编辑/切换"
            : "Edit/Toggle";

        public string SettingsEditorBarSave => IsZhCn
            ? "保存并热生效"
            : "Save & Apply";

        public string SettingsEditorBarReset => IsZhCn
            ? "恢复默认"
            : "Reset Defaults";

        public string SettingsEditorBarBack => IsZhCn
            ? "返回"
            : "Back";

        public string SettingsEditorBarCommit => IsZhCn
            ? "确认修改"
            : "Confirm";

        public string SettingsEditorBarCancelEdit => IsZhCn
            ? "取消编辑"
            : "Cancel";

        public string SettingsEditorSavedHotReloadNotice => IsZhCn
            ? "✓ 已保存并立即热生效。"
            : "✓ Settings saved and hot-reloaded immediately.";

        public string SettingsEditorSavedRestartNotice => IsZhCn
            ? "⚠ 已保存。部分设置更改建议重启程序以完全生效。"
            : "⚠ Saved. Restart is recommended for some changes to take full effect.";

        public string SettingsEditorResetNotice => IsZhCn
            ? "已恢复默认配置（按 Ctrl+S 保存生效）。"
            : "Defaults restored (press Ctrl+S to save).";

        public string SettingsEditorSaveError(string reason) => IsZhCn
            ? $"保存失败: {reason}"
            : $"Save failed: {reason}";

        public string SettingsEditorValidationError(string reason) => IsZhCn
            ? $"输入无效: {reason}"
            : $"Invalid value: {reason}";

        public string SettingsEditorToggleHint => IsZhCn
            ? "(点击或 Space/←→ 切换)"
            : "(Click or Space/←→ to toggle)";

        public string SettingsEditorEditHint => IsZhCn
            ? "(点击或 Enter 编辑)"
            : "(Click or Enter to edit)";

        public string SettingsEditorInlineEditHint => IsZhCn
            ? "编辑中: Enter 确认 | Esc 取消 | Ctrl+V/右键 粘贴"
            : "Editing: Enter Confirm | Esc Cancel | Ctrl+V/Right-Click Paste";

        public string SettingsEditorStatusPath(string path) => IsZhCn
            ? $"文件: {path}"
            : $"File: {path}";

        public string SettingsEditorValidationPositiveInt => IsZhCn
            ? "请输入大于 0 的整数"
            : "Enter an integer > 0";

        public string SettingsEditorValidationNonNegativeInt => IsZhCn
            ? "请输入大于等于 0 的整数"
            : "Enter an integer >= 0";

        public string SettingsEditorValidationMinInt(int min) => IsZhCn
            ? $"请输入不小于 {min} 的整数"
            : $"Enter an integer >= {min}";

        public string SettingsEditorValidationMinLong(long min) => IsZhCn
            ? $"请输入不小于 {min} 的整数"
            : $"Enter an integer >= {min}";

        public string SettingsEditorValidationRangeDouble(double min, double max) => IsZhCn
            ? $"请输入 ({min}, {max}] 范围内的数值"
            : $"Enter a number in ({min}, {max}]";

        public string SettingsEditorValidationInvalidHash(string algorithm) => IsZhCn
            ? $"不支持的哈希算法: {algorithm}"
            : $"Unsupported hash algorithm: {algorithm}";

        public string SettingsDescMaxBytesPerSecond => IsZhCn
            ? "全局下载速率上限（字节/秒，0 表示不限速）"
            : "Global download speed limit in bytes/sec (0 = unlimited)";

        public string SettingsDescHttpVersionMode => IsZhCn
            ? "首选 HTTP 协议版本模式 (auto / http3 / http2 / http1.1)"
            : "Preferred HTTP version mode (auto / http3 / http2 / http1.1)";

        public string SettingsDescAutoProbeCompanionHash => IsZhCn
            ? "自动探测伴随校验文件 (.sha256 / SHA256SUMS)"
            : "Auto-probe companion checksum files (.sha256 / SHA256SUMS)";

        public string SettingsDescReferer => IsZhCn
            ? "默认 HTTP Referer 请求头"
            : "Default HTTP Referer request header";

        public string SettingsDescCookie => IsZhCn
            ? "默认 HTTP Cookie 请求头"
            : "Default HTTP Cookie request header";

        public string SettingsDescAuthorization => IsZhCn
            ? "默认 HTTP Authorization 认证请求头"
            : "Default HTTP Authorization request header";

        public string SettingsDescTelemetryMode => IsZhCn
            ? "下载会话底部遥测面板模式 (geek / compact)"
            : "Session telemetry footer display mode (geek / compact)";

        public string SettingsDescEnableAdaptiveWorkers => IsZhCn
            ? "启用自适应并发探测，吞吐提升时自动递增 Worker 数量"
            : "Enable adaptive worker probing to scale concurrency when throughput improves";

        public string SettingsDescMaxAdaptiveWorkers => IsZhCn
            ? "自适应 Worker 扩容硬上限（默认 128）"
            : "Hard upper cap for adaptive worker scaling (default: 128)";

        public string SettingsDescSlowStartWorkerThreshold => IsZhCn
            ? "启用慢启动的并发配置阈值（默认 16，从低并发平稳爬坡）"
            : "Configured worker count threshold for slow-start ramp-up (default: 16)";
    }
}
