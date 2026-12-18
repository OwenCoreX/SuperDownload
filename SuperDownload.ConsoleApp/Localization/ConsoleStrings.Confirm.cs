using System;

namespace SuperDownload.ConsoleApp.Localization
{
    public sealed partial class ConsoleStrings
    {
        public string ConfirmScreenTitle => IsZhCn
            ? "SuperDownload.ConsoleApp ─ 下载确认"
            : "SuperDownload.ConsoleApp ─ Download Confirmation";

        public string ConfirmLabelUrl => IsZhCn ? "URL" : "URL";
        public string ConfirmLabelRedirects => IsZhCn ? "重定向" : "Redirects";
        public string ConfirmLabelFinalUrl => IsZhCn ? "最终 URL" : "Final URL";
        public string ConfirmLabelFileName => IsZhCn ? "文件名" : "File Name";
        public string ConfirmLabelSize => IsZhCn ? "大小" : "Size";
        public string ConfirmLabelMime => IsZhCn ? "MIME" : "MIME";
        public string ConfirmLabelETag => IsZhCn ? "ETag" : "ETag";
        public string ConfirmLabelLastModified => IsZhCn ? "上次修改时间" : "Last Modified";
        public string ConfirmLabelDownloadable => IsZhCn ? "是否可下载" : "Downloadable";
        public string ConfirmLabelRangeSupport => IsZhCn ? "断点续传" : "Range / Resume";
        public string ConfirmLabelResumeProgress => IsZhCn ? "续传进度" : "Resume Progress";
        public string ConfirmLabelSaveDir => IsZhCn ? "保存目录" : "Save Directory";
        public string ConfirmLabelProxyMode => IsZhCn ? "代理模式" : "Proxy Mode";
        public string ConfirmLabelHttpStatus => IsZhCn ? "HTTP 状态" : "HTTP Status";

        public string ConfirmExpandHint => IsZhCn ? "[E 展开]" : "[E Expand]";
        public string ConfirmCollapseHint => IsZhCn ? "[E 收起]" : "[E Collapse]";

        public string ConfirmRedirectCountSummary(int count, string chain) => IsZhCn
            ? $"{count} 次 ({chain})"
            : $"{count} hop(s) ({chain})";

        public string ConfirmHttpsDowngradeWarning => IsZhCn
            ? "⚠ 检测到 HTTPS → HTTP 协议降级"
            : "⚠ HTTPS → HTTP downgrade detected";

        public string ConfirmYes => IsZhCn ? "是" : "Yes";
        public string ConfirmNo => IsZhCn ? "否" : "No";
        public string ConfirmUnknown => IsZhCn ? "未知" : "Unknown";

        public string ConfirmRangeSupported(int estimatedChunks) => estimatedChunks > 0
            ? (IsZhCn ? $"是（预计 {estimatedChunks} 个分块）" : $"Yes (~{estimatedChunks} chunks)")
            : (IsZhCn ? "是" : "Yes");

        public string ConfirmRangeNotSupported => IsZhCn
            ? "否（将回退单线程下载）"
            : "No (single-stream fallback)";

        public string ConfirmProxyModeSystem => IsZhCn
            ? "System（跟随系统代理）"
            : "System (OS Default Proxy)";

        public string ConfirmProxyModeDirect => IsZhCn
            ? "Direct（强制直连，绕过 Clash / TUN）"
            : "Direct (Bypass System Proxy & Clash TUN)";

        public string ConfirmProxyModeCustom(string? url) => !string.IsNullOrWhiteSpace(url)
            ? (IsZhCn ? $"Custom（{url}）" : $"Custom ({url})")
            : (IsZhCn ? "Custom（未配置有效代理地址，回退直连）" : "Custom (Empty URL, direct fallback)");

        public string ConfirmOpenFolderSuccess(string path) => IsZhCn
            ? $"已打开目录: {path}"
            : $"Opened folder: {path}";

        public string ConfirmOpenFolderFailed(string error) => IsZhCn
            ? $"打开目录失败: {error}"
            : $"Failed to open folder: {error}";

        public string ConfirmEditHint => IsZhCn
            ? "(Enter 确认, Esc 取消)"
            : "(Enter confirm, Esc cancel)";

        public string ConfirmExtensionRemovedWarning(string originalExt) => IsZhCn
            ? $"⚠ 警告：已移除原始文件扩展名 \"{originalExt}\"，可能导致系统无法识别文件类型。"
            : $"⚠ Warning: Original file extension \"{originalExt}\" was removed; the file may not open properly.";

        public string ConfirmDuplicateAutoRenameNotice => IsZhCn
            ? "ℹ 目标目录已存在同名文件，开始下载时将自动重命名（如追加 (1)）。"
            : "ℹ A file with this name already exists in the save directory and will be auto-renamed (e.g., (1)).";

        public string ConfirmBytesSuffix(long bytes) => IsZhCn
            ? $"({bytes:N0} 字节)"
            : $"({bytes:N0} bytes)";

        // Htop bottom bar items
        public string ConfirmBarStart => IsZhCn ? "开始" : "Start";
        public string ConfirmBarRename => IsZhCn ? "重命名" : "Rename";
        public string ConfirmBarProxy => IsZhCn ? "代理" : "Proxy";
        public string ConfirmBarOpenFolder => IsZhCn ? "打开目录" : "Open Folder";
        public string ConfirmBarExpand => IsZhCn ? "展开" : "Expand";
        public string ConfirmBarCollapse => IsZhCn ? "收起" : "Collapse";
        public string ConfirmBarCancel => IsZhCn ? "取消" : "Cancel";
        public string ConfirmBarRetry => IsZhCn ? "重试" : "Retry";
        public string ConfirmBarBack => IsZhCn ? "返回" : "Back";
        public string ConfirmBarConfirmEdit => IsZhCn ? "确认文件名" : "Apply Name";
        public string ConfirmBarConfirmProxy => IsZhCn ? "确认代理" : "Apply Proxy";
        public string ConfirmBarCancelEdit => IsZhCn ? "取消编辑" : "Cancel Edit";

        // Extended metadata & TLS override strings
        public string ConfirmLabelMirrors => IsZhCn ? "镜像源" : "Mirrors";
        public string ConfirmLabelHeaders => IsZhCn ? "请求头/认证" : "Headers / Auth";
        public string ConfirmLabelExpectedHash => IsZhCn ? "预期哈希" : "Expected Hash";
        public string ConfirmLabelServerLocation => IsZhCn ? "服务器位置" : "Server Location";
        public string ConfirmLabelTlsMode => IsZhCn ? "TLS 证书校验" : "TLS Verification";

        public string ConfirmTlsStrict => IsZhCn
            ? "严格校验 (默认)"
            : "Strict (Default)";

        public string ConfirmTlsInsecure => IsZhCn
            ? "⚠ 已忽略证书校验 (不安全)"
            : "⚠ Certificate Check Bypassed (Insecure)";

        public string ConfirmBarIgnoreTls => IsZhCn ? "忽略TLS" : "Ignore TLS";
        public string ConfirmBarStrictTls => IsZhCn ? "恢复TLS" : "Strict TLS";
        public string ConfirmBarConfirmInsecureTls => IsZhCn ? "确认忽略证书" : "Confirm Insecure TLS";
        public string ConfirmBarCancelInsecureTls => IsZhCn ? "保持严格校验" : "Keep Strict TLS";

        public string ConfirmInsecureTlsWarning => IsZhCn
            ? "⚠ 安全警告：忽略 TLS 证书校验存在中间人攻击风险！确认仅对本次任务禁用证书校验吗？[Y] 确认 / [N] 取消"
            : "⚠ Security Warning: Bypassing TLS certificate validation exposes this download to MITM attacks! Proceed for this task only? [Y] Yes / [N] No";

        public string ConfirmMirrorsSummary(int compatible, int total) => IsZhCn
            ? $"{compatible}/{total} 个镜像兼容可用"
            : $"{compatible}/{total} mirror(s) compatible";

        public string ConfirmHeadersSummary(int count) => IsZhCn
            ? $"已配置 {count} 项请求头/认证"
            : $"{count} header/auth item(s) configured";

        public string ConfirmExpectedHashValue(string algorithm, string hexValue, string source) => IsZhCn
            ? $"{algorithm}: {hexValue} (来源: {source})"
            : $"{algorithm}: {hexValue} (source: {source})";
    }
}
