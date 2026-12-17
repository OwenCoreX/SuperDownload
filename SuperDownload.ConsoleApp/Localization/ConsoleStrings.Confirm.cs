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

        public string ConfirmYes => IsZhCn ? "✔ 是" : "✔ Yes";
        public string ConfirmNo => IsZhCn ? "✘ 否" : "✘ No";

        public string ConfirmRangeSupported(int estimatedChunks) => estimatedChunks > 0
            ? (IsZhCn ? $"✔ 支持（预计 {estimatedChunks} 个分块）" : $"✔ Supported (~{estimatedChunks} chunks)")
            : (IsZhCn ? "✔ 支持" : "✔ Supported");

        public string ConfirmRangeNotSupported => IsZhCn
            ? "✘ 不支持（将回退单线程下载）"
            : "✘ Not supported (single-stream fallback)";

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
        public string ConfirmBarExpand => IsZhCn ? "展开" : "Expand";
        public string ConfirmBarCollapse => IsZhCn ? "收起" : "Collapse";
        public string ConfirmBarCancel => IsZhCn ? "取消" : "Cancel";
        public string ConfirmBarRetry => IsZhCn ? "重试" : "Retry";
        public string ConfirmBarBack => IsZhCn ? "返回" : "Back";
        public string ConfirmBarConfirmEdit => IsZhCn ? "确认文件名" : "Apply Name";
        public string ConfirmBarCancelEdit => IsZhCn ? "取消编辑" : "Cancel Edit";
    }
}
