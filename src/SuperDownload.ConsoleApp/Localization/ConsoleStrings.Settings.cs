using SuperDownload.ConsoleApp.UI;

namespace SuperDownload.ConsoleApp.Localization
{
    public sealed partial class ConsoleStrings
    {
        public string TaskBarEditSettingsLabel => T("Edit Settings", "修改设置", "修改設定");
        public string TaskBarPasteLabel => T("Paste", "粘贴", "貼上");

        public string SettingsEditorTitle => T(
            "SuperDownload Settings Editor (settings.superdownload.jsonc)",
            "SuperDownload 设置编辑器 (settings.superdownload.jsonc)",
            "SuperDownload 設定編輯器 (settings.superdownload.jsonc)");

        public string SettingsEditorDeveloperTitle => T(
            "SuperDownload Developer Options (settings.superdownload.jsonc)",
            "SuperDownload 开发者选项 (settings.superdownload.jsonc)",
            "SuperDownload 開發者選項 (settings.superdownload.jsonc)");

        public string SettingsEditorCardTitle => T(
            "SuperDownload Settings",
            "SuperDownload 设置",
            "SuperDownload 設定");

        public string SettingsEditorCardDeveloperTitle => T(
            "SuperDownload Developer Options",
            "SuperDownload 开发者选项",
            "SuperDownload 開發者選項");

        public string SettingsTabAll => T("All", "全部", "全部");
        public string SettingsTabGeneral => T("General", "常规界面", "一般介面");
        public string SettingsTabConcurrency => T("Concurrency", "并发调度", "並行排程");
        public string SettingsTabNetwork => T("Network", "网络代理", "網路代理");
        public string SettingsTabStorage => T("Storage", "存储分块", "儲存分塊");
        public string SettingsTabVerification => T("Verify", "校验安全", "校驗安全");

        public string SettingsCardBoolOn => T("Enabled", "开启", "開啟");
        public string SettingsCardBoolOff => T("Disabled", "关闭", "關閉");
        public string SettingsCardUnset => T("(Unset)", "(未设置)", "(未設定)");
        public string SettingsCardNone => T("(None)", "(无)", "(無)");

        public string SettingsEditorModifiedTag => T("[Modified]", "[已修改]", "[已修改]");
        public string SettingsEditorBarEditToggle => T("Edit/Toggle", "编辑/切换", "編輯/切換");
        public string SettingsEditorBarBrowseFolder => T("Browse Folder", "选择文件夹", "選擇資料夾");
        public string SettingsEditorBarDeveloperOptions => T("Developer Options", "开发者选项", "開發者選項");
        public string SettingsEditorBarStandardSettings => T("Standard Settings", "常规设置", "一般設定");
        public string SettingsEditorBarSave => T("Save & Apply", "保存并热生效", "儲存並即時套用");
        public string SettingsEditorBarReset => T("Reset Defaults", "恢复默认", "還原預設值");
        public string SettingsEditorBarBack => T("Back", "返回", "返回");
        public string SettingsEditorBarCommit => T("Confirm", "确认修改", "確認修改");
        public string SettingsEditorBarCancelEdit => T("Cancel", "取消编辑", "取消編輯");

        public string SettingsEditorFolderDialogTitle => T(
            "Select Destination Folder",
            "选择目的文件夹",
            "選擇目的資料夾");

        public string SettingsEditorBrowseHint => T(
            "(Enter to type path, F2 Browse)",
            "(Enter 手动输入, F2 选择文件夹)",
            "(Enter 手動輸入, F2 選擇資料夾)");

        public string SettingsEditorFolderSelected(string path) => T(
            $"✓ Destination folder set: {path}",
            $"✓ 已选择目的文件夹: {path}",
            $"✓ 已選擇目的資料夾: {path}");

        public string SettingsEditorFolderPickerUnavailable(string reason) => T(
            $"System folder picker unavailable ({reason}). Enter the path manually.",
            $"系统文件夹选择窗口不可用（{reason}），请手动输入绝对路径。",
            $"系統資料夾選擇視窗不可用（{reason}），請手動輸入絕對路徑。");

        public string SettingsEditorFolderPickerFailed(string reason) => T(
            $"Folder picker failed: {reason}",
            $"打开文件夹选择窗口失败: {reason}",
            $"開啟資料夾選擇視窗失敗: {reason}");

        public string SettingsEditorSavedHotReloadNotice => T(
            "✓ Settings saved and hot-reloaded immediately.",
            "✓ 已保存并立即热生效。",
            "✓ 已儲存並立即即時套用。");

        public string SettingsEditorSavedRestartNotice => T(
            "⚠ Saved. Restart is recommended for some changes to take full effect.",
            "⚠ 已保存。部分设置更改建议重启程序以完全生效。",
            "⚠ 已儲存。部分設定變更建議重新啟動程式以完全生效。");

        public string SettingsEditorResetNotice => T(
            $"Defaults restored (press {HtopBar.CtrlShortcut("S")} to save).",
            $"已恢复默认配置（按 {HtopBar.CtrlShortcut("S")} 保存生效）。",
            $"已還原預設設定（按 {HtopBar.CtrlShortcut("S")} 儲存生效）。");

        public string SettingsEditorSaveError(string reason) => T(
            $"Save failed: {reason}",
            $"保存失败: {reason}",
            $"儲存失敗: {reason}");

        public string SettingsEditorValidationError(string reason) => T(
            $"Invalid value: {reason}",
            $"输入无效: {reason}",
            $"輸入無效: {reason}");

        public string SettingsEditorToggleHint => T(
            "(Click or Space/←→ to toggle)",
            "(点击或 Space/←→ 切换)",
            "(點擊或 Space/←→ 切換)");

        public string SettingsEditorEditHint => T(
            "(Click or Enter to edit)",
            "(点击或 Enter 编辑)",
            "(點擊或 Enter 編輯)");

        public string SettingsEditorInlineEditHint => T(
            $"Editing: Enter Confirm | Esc Cancel | {HtopBar.CtrlShortcut("V")}/Right-Click Paste",
            $"编辑中: Enter 确认 | Esc 取消 | {HtopBar.CtrlShortcut("V")}/右键 粘贴",
            $"編輯中: Enter 確認 | Esc 取消 | {HtopBar.CtrlShortcut("V")}/右鍵 貼上");

        public string SettingsEditorStatusPath(string path) => T(
            $"File: {path}",
            $"文件: {path}",
            $"檔案: {path}");

        public string SettingsEditorValidationPositiveInt => T(
            "Enter an integer > 0",
            "请输入大于 0 的整数",
            "請輸入大於 0 的整數");

        public string SettingsEditorValidationNonNegativeInt => T(
            "Enter an integer >= 0",
            "请输入大于等于 0 的整数",
            "請輸入大於等於 0 的整數");

        public string SettingsEditorValidationMinInt(int min) => T(
            $"Enter an integer >= {min}",
            $"请输入不小于 {min} 的整数",
            $"請輸入不小於 {min} 的整數");

        public string SettingsEditorValidationMinLong(long min) => T(
            $"Enter an integer >= {min}",
            $"请输入不小于 {min} 的整数",
            $"請輸入不小於 {min} 的整數");

        public string SettingsEditorValidationRangeDouble(double min, double max) => T(
            $"Enter a number in ({min}, {max}]",
            $"请输入 ({min}, {max}] 范围内的数值",
            $"請輸入 ({min}, {max}] 範圍內的數值");

        public string SettingsEditorValidationInvalidHash(string algorithm) => T(
            $"Unsupported hash algorithm: {algorithm}",
            $"不支持的哈希算法: {algorithm}",
            $"不支援的雜湊演算法: {algorithm}");

        public string SettingsDescMaxBytesPerSecond => T(
            "Global download speed limit in bytes/sec (0 = unlimited)",
            "全局下载速率上限（字节/秒，0 表示不限速）",
            "全域下載速率上限（位元組/秒，0 表示不限速）");

        public string SettingsDescHttpVersionMode => T(
            "Preferred HTTP version mode (auto / http3 / http2 / http1.1)",
            "首选 HTTP 协议版本模式 (auto / http3 / http2 / http1.1)",
            "首選 HTTP 協定版本模式 (auto / http3 / http2 / http1.1)");

        public string SettingsDescAutoProbeCompanionHash => T(
            "Auto-probe companion checksum files (.sha256 / SHA256SUMS)",
            "自动探测伴随校验文件 (.sha256 / SHA256SUMS)",
            "自動偵測伴隨校驗檔 (.sha256 / SHA256SUMS)");

        public string SettingsDescReferer => T(
            "Default HTTP Referer request header",
            "默认 HTTP Referer 请求头",
            "預設 HTTP Referer 請求標頭");

        public string SettingsDescCookie => T(
            "Default HTTP Cookie request header",
            "默认 HTTP Cookie 请求头",
            "預設 HTTP Cookie 請求標頭");

        public string SettingsDescAuthorization => T(
            "Default HTTP Authorization request header",
            "默认 HTTP Authorization 认证请求头",
            "預設 HTTP Authorization 驗證請求標頭");

        public string SettingsDescTelemetryMode => T(
            "Session telemetry footer display mode (detail / simple)",
            "下载会话底部遥测面板模式 (detail / simple)",
            "下載工作階段底部遙測面板模式 (detail / simple)");

        public string SettingsDescEnableAdaptiveWorkers => T(
            "Enable adaptive worker probing to scale concurrency when throughput improves",
            "启用自适应并发探测，吞吐提升时自动递增 Worker 数量",
            "啟用自適應並行偵測，吞吐量提升時自動遞增 Worker 數量");

        public string SettingsDescMaxAdaptiveWorkers => T(
            "Hard upper cap for adaptive worker scaling (default: 64, max: 64)",
            "自适应 Worker 扩容硬上限（默认 64，最高 64）",
            "自適應 Worker 擴容硬上限（預設 64，最高 64）");

        public string SettingsDescSlowStartWorkerThreshold => T(
            "Configured worker count threshold for slow-start ramp-up (default: 16)",
            "启用慢启动的并发配置阈值（默认 16，从低并发平稳爬坡）",
            "啟用慢啟動的並行設定閾值（預設 16，從低並行平穩爬坡）");
    }
}
