using System;

namespace SuperDownload.ConsoleApp.Localization
{
    public sealed partial class ConsoleStrings
    {
        public string ConfirmScreenTitle => T(
            "SuperDownload.ConsoleApp ─ Download Confirmation",
            "SuperDownload.ConsoleApp ─ 下载确认",
            "SuperDownload.ConsoleApp ─ 下載確認");

        public string ConfirmLabelUrl => "URL";
        public string ConfirmLabelRedirects => T("Redirects", "重定向", "重新導向");
        public string ConfirmLabelFinalUrl => T("Final URL", "最终 URL", "最終 URL");
        public string ConfirmLabelFileName => T("File Name", "文件名", "檔案名稱");
        public string ConfirmLabelSize => T("Size", "大小", "大小");
        public string ConfirmLabelMime => "MIME";
        public string ConfirmLabelETag => "ETag";
        public string ConfirmLabelLastModified => T("Last Modified", "上次修改时间", "上次修改時間");
        public string ConfirmLabelDownloadable => T("Downloadable", "是否可下载", "是否可下載");
        public string ConfirmLabelRangeSupport => T("Range / Resume", "断点续传", "斷點續傳");
        public string ConfirmLabelResumeProgress => T("Resume Progress", "续传进度", "續傳進度");
        public string ConfirmLabelSaveDir => T("Save Directory", "保存目录", "儲存目錄");
        public string ConfirmLabelProxyMode => T("Proxy Mode", "代理模式", "代理模式");
        public string ConfirmLabelHttpStatus => T("HTTP Status", "HTTP 状态", "HTTP 狀態");

        public string ConfirmExpandHint => T("[E Expand]", "[E 展开]", "[E 展開]");
        public string ConfirmCollapseHint => T("[E Collapse]", "[E 收起]", "[E 收合]");

        public string ConfirmRedirectCountSummary(int count, string chain) => T(
            $"{count} hop(s) ({chain})",
            $"{count} 次 ({chain})",
            $"{count} 次 ({chain})");

        public string ConfirmHttpsDowngradeWarning => T(
            "⚠ HTTPS → HTTP downgrade detected",
            "⚠ 检测到 HTTPS → HTTP 协议降级",
            "⚠ 偵測到 HTTPS → HTTP 協定降級");

        public string ConfirmYes => T("Yes", "是", "是");
        public string ConfirmNo => T("No", "否", "否");
        public string ConfirmUnknown => T("Unknown", "未知", "未知");

        public string ConfirmRangeSupported(int estimatedChunks) => estimatedChunks > 0
            ? T($"Yes (~{estimatedChunks} chunks)", $"是（预计 {estimatedChunks} 个分块）", $"是（預計 {estimatedChunks} 個分塊）")
            : T("Yes", "是", "是");

        public string ConfirmRangeNotSupported => T(
            "No (single-stream fallback)",
            "否（将回退单线程下载）",
            "否（將回退單執行緒下載）");

        public string ConfirmProxyModeSystem => T(
            "System (OS Default Proxy)",
            "System（跟随系统代理）",
            "System（跟隨系統代理）");

        public string ConfirmProxyModeDirect => T(
            "Direct (Bypass System Proxy & Clash TUN)",
            "Direct（强制直连，绕过 Clash / TUN）",
            "Direct（強制直連，繞過 Clash / TUN）");

        public string ConfirmProxyModeCustom(string? url) => !string.IsNullOrWhiteSpace(url)
            ? T($"Custom ({url})", $"Custom（{url}）", $"Custom（{url}）")
            : T("Custom (Empty URL, direct fallback)", "Custom（未配置有效代理地址，回退直连）", "Custom（未設定有效代理位址，回退直連）");

        public string ConfirmOpenFolderSuccess(string path) => T(
            $"Opened folder: {path}",
            $"已打开目录: {path}",
            $"已開啟目錄: {path}");

        public string ConfirmOpenFolderFailed(string error) => T(
            $"Failed to open folder: {error}",
            $"打开目录失败: {error}",
            $"開啟目錄失敗: {error}");

        public string ConfirmEditHint => T(
            "(Enter confirm, Esc cancel)",
            "(Enter 确认, Esc 取消)",
            "(Enter 確認, Esc 取消)");

        public string ConfirmExtensionRemovedWarning(string originalExt) => T(
            $"⚠ Warning: Original file extension \"{originalExt}\" was removed; the file may not open properly.",
            $"⚠ 警告：已移除原始文件扩展名 \"{originalExt}\"，可能导致系统无法识别文件类型。",
            $"⚠ 警告：已移除原始副檔名 \"{originalExt}\"，可能導致系統無法識別檔案類型。");

        public string ConfirmDuplicateAutoRenameNotice => T(
            "ℹ A file with this name already exists in the save directory and will be auto-renamed (e.g., (1)).",
            "ℹ 目标目录已存在同名文件，开始下载时将自动重命名（如追加 (1)）。",
            "ℹ 目標目錄已存在同名檔案，開始下載時將自動重新命名（如附加 (1)）。");

        public string ConfirmBytesSuffix(long bytes) => T(
            $"({bytes:N0} bytes)",
            $"({bytes:N0} 字节)",
            $"({bytes:N0} 位元組)");

        // Htop bottom bar items
        public string ConfirmBarStart => T("Start", "开始", "開始");
        public string ConfirmBarRename => T("Rename", "重命名", "重新命名");
        public string ConfirmBarProxy => T("Proxy", "代理", "代理");
        public string ConfirmBarSaveDir => T("Save Path", "更改路径", "變更路徑");
        public string ConfirmBarBrowseFolder => T("Browse Folder", "选择文件夹", "選擇資料夾");
        public string ConfirmBarOpenFolder => T("Open Folder", "打开目录", "開啟目錄");
        public string ConfirmBarExpand => T("Expand", "展开", "展開");
        public string ConfirmBarCollapse => T("Collapse", "收起", "收合");
        public string ConfirmBarCancel => T("Cancel", "取消", "取消");
        public string ConfirmBarRetry => T("Retry", "重试", "重試");
        public string ConfirmBarBack => T("Back", "返回", "返回");
        public string ConfirmBarConfirmEdit => T("Apply Name", "确认文件名", "確認檔名");
        public string ConfirmBarConfirmProxy => T("Apply Proxy", "确认代理", "確認代理");
        public string ConfirmBarConfirmSaveDir => T("Apply Path", "确认路径", "確認路徑");
        public string ConfirmBarCancelEdit => T("Cancel Edit", "取消编辑", "取消編輯");

        public string ConfirmSaveDirUpdated(string path) => T(
            $"✓ Save directory updated: {path}",
            $"✓ 已更改保存路径: {path}",
            $"✓ 已變更儲存路徑: {path}");

        public string ConfirmSaveDirInvalid(string reason) => T(
            $"Invalid save directory: {reason}",
            $"无效的保存路径: {reason}",
            $"無效的儲存路徑: {reason}");

        // Extended metadata & TLS override strings
        public string ConfirmLabelMirrors => T("Mirrors", "镜像源", "鏡像來源");
        public string ConfirmLabelHeaders => T("Headers / Auth", "请求头/认证", "請求標頭/驗證");
        public string ConfirmLabelExpectedHash => T("Expected Hash", "预期哈希", "預期雜湊");
        public string ConfirmLabelServerLocation => T("Server Location", "服务器位置", "伺服器位置");
        public string ConfirmLabelTlsMode => T("TLS Verification", "TLS 证书校验", "TLS 憑證校驗");

        public string ConfirmTlsStrict => T("Strict (Default)", "严格校验 (默认)", "嚴格校驗 (預設)");

        public string ConfirmTlsInsecure => T(
            "⚠ Certificate Check Bypassed (Insecure)",
            "⚠ 已忽略证书校验 (不安全)",
            "⚠ 已忽略憑證校驗 (不安全)");

        public string ConfirmBarIgnoreTls => T("Ignore TLS", "忽略TLS", "忽略TLS");
        public string ConfirmBarStrictTls => T("Strict TLS", "恢复TLS", "恢復TLS");
        public string ConfirmBarConfirmInsecureTls => T("Confirm Insecure TLS", "确认忽略证书", "確認忽略憑證");
        public string ConfirmBarCancelInsecureTls => T("Keep Strict TLS", "保持严格校验", "保持嚴格校驗");

        public string ConfirmInsecureTlsWarning => T(
            "⚠ Security Warning: Bypassing TLS certificate validation exposes this download to MITM attacks! Proceed for this task only? [Y] Yes / [N] No",
            "⚠ 安全警告：忽略 TLS 证书校验存在中间人攻击风险！确认仅对本次任务禁用证书校验吗？[Y] 确认 / [N] 取消",
            "⚠ 安全警告：忽略 TLS 憑證校驗存在中間人攻擊風險！確認僅對本次任務停用憑證校驗嗎？[Y] 確認 / [N] 取消");

        public string ConfirmMirrorsSummary(int compatible, int total) => T(
            $"{compatible}/{total} mirror(s) compatible",
            $"{compatible}/{total} 个镜像兼容可用",
            $"{compatible}/{total} 個鏡像相容可用");

        public string ConfirmHeadersSummary(int count) => T(
            $"{count} header/auth item(s) configured",
            $"已配置 {count} 项请求头/认证",
            $"已設定 {count} 項請求標頭/驗證");

        public string ConfirmExpectedHashValue(string algorithm, string hexValue, string source) => T(
            $"{algorithm}: {hexValue} (source: {source})",
            $"{algorithm}: {hexValue} (来源: {source})",
            $"{algorithm}: {hexValue} (來源: {source})");

        // HTTP Response Headers Details subpage
        public string ConfirmBarDetails => T("Details", "详细信息", "詳細資訊");
        public string ConfirmDetailsTitle => T(
            "SuperDownload.ConsoleApp ─ HTTP Response Details",
            "SuperDownload.ConsoleApp ─ HTTP 响应详细信息",
            "SuperDownload.ConsoleApp ─ HTTP 回應詳細資訊");
        public string ConfirmDetailsBarCopy => T("Copy", "复制", "複製");
        public string ConfirmDetailsBarBack => T("Back", "返回", "返回");
        public string ConfirmDetailsCopiedNotice => T(
            "✓ Copied HTTP response headers to clipboard.",
            "✓ 已复制 HTTP 响应头信息到剪贴板。",
            "✓ 已複製 HTTP 回應標頭資訊到剪貼簿。");
        public string ConfirmDetailsCopyFailedNotice => T(
            "Failed to copy to clipboard.",
            "复制到剪贴板失败。",
            "複製到剪貼簿失敗。");
        public string ConfirmDetailsEmptyNotice => T(
            "No HTTP response headers were received from the server.",
            "未从服务器接收到 HTTP 响应头信息。",
            "未從伺服器接收到 HTTP 回應標頭資訊。");
        public string ConfirmDetailsSectionOverview => T("Overview", "响应概览", "回應概覽");
        public string ConfirmDetailsSectionResponseHeaders(int count) =>
            $"HttpResponseMessage.Headers ({count})";
        public string ConfirmDetailsSectionContentHeaders(int count) =>
            $"HttpResponseMessage.Content.Headers ({count})";
        public string ConfirmDetailsEmptyGroup => T("(None)", "（无）", "（無）");
    }
}
