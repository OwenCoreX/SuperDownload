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
        public string ConfirmLabelStrategy => T("Strategy", "下载策略", "下載策略");
        public string ConfirmBarStrategy => T("Strategy", "策略", "策略");
        public string ConfirmStrategyResumeNote => T(
            "Resume: strategy only changes runtime concurrency/retry; existing chunks stay unchanged",
            "断点续传：策略仅影响运行时并发/重试参数，已有分块结构保持不变",
            "斷點續傳：策略僅影響執行時並發/重試參數，既有分塊結構保持不變");
        public string ConfirmLabelHttpStatus => T("HTTP Status", "HTTP 状态", "HTTP 狀態");

        public string ConfirmStrategyShortName(string strategyKey) => strategyKey switch
        {
            "auto" => T("Auto", "自动", "自動"),
            "ultra-conservative" => T("Ultra-Conservative", "特别保守", "特別保守"),
            "aggressive" => T("Aggressive", "激进", "激進"),
            "ultra-aggressive" => T("Ultra-Aggressive", "特别激进", "特別激進"),
            "custom" => T("Custom", "自定义", "自訂"),
            _ => T("Conservative", "保守", "保守")
        };

        public static string ConfirmStrategyEnglishName(string strategyKey) => strategyKey switch
        {
            "auto" => "Auto",
            "ultra-conservative" => "Ultra-Conservative",
            "aggressive" => "Aggressive",
            "ultra-aggressive" => "Ultra-Aggressive",
            "custom" => "Custom",
            _ => "Conservative"
        };

        public string FormatStrategyDisplay(
            bool isAuto,
            string effectiveStrategyKey,
            TimeSpan? elapsed = null,
            int? configuredWorkers = null,
            int? maxWorkers = null)
        {
            string modeLabel = isAuto
                ? T("SwarmShift Auto", "SwarmShift 自动", "SwarmShift 自動")
                : T("SwarmShift Manual", "SwarmShift 手动", "SwarmShift 手動");

            string enName = ConfirmStrategyEnglishName(effectiveStrategyKey);
            string tierText = (!IsZhCn && !IsZhTw)
                ? enName
                : $"{ConfirmStrategyShortName(effectiveStrategyKey)}, {enName}";

            if (isAuto)
            {
                if (elapsed.HasValue)
                {
                    string durationText = FormatCompactStrategyDuration(elapsed.Value);
                    return $"{modeLabel} ({tierText} | {durationText})";
                }

                return $"{modeLabel} ({tierText})";
            }

            if (configuredWorkers is int cfg && cfg > 0)
            {
                int max = maxWorkers is int mw && mw >= cfg ? mw : cfg;
                string threadUnit = T("threads", "线程", "執行緒");
                string threadSpec = max > cfg
                    ? T($"{cfg}-{max} {threadUnit}", $"{cfg}~{max} {threadUnit}", $"{cfg}~{max} {threadUnit}")
                    : $"{cfg} {threadUnit}";
                return $"{modeLabel} ({tierText} | {threadSpec})";
            }

            return $"{modeLabel} ({tierText})";
        }

        public static string FormatCompactStrategyDuration(TimeSpan elapsed)
        {
            long totalSeconds = elapsed.TotalSeconds <= 0
                ? 0
                : (long)Math.Floor(elapsed.TotalSeconds);

            if (totalSeconds < 60)
            {
                return $"{totalSeconds}s";
            }

            if (totalSeconds < 3600)
            {
                long minutes = totalSeconds / 60;
                long seconds = totalSeconds % 60;
                return $"{minutes}m{seconds:D2}s";
            }

            long hours = totalSeconds / 3600;
            long remMinutes = (totalSeconds % 3600) / 60;
            return $"{hours}h{remMinutes:D2}m";
        }

        public string ConfirmStrategyDescription(string strategyKey) => strategyKey switch
        {
            "auto" => T(
                "Auto (RTT/TTFB pre-flight + runtime adaptive)",
                "自动（基于 RTT/TTFB 静态预判 + 运行时自适应）",
                "自動（基於 RTT/TTFB 靜態預判 + 執行時自適應）"),
            "ultra-conservative" => T(
                "Ultra-Conservative (1-4 threads, >=10MB chunks, no steal/hedge, 25s timeout)",
                "特别保守（1~4线程, 大块≥10MB, 禁用窃取/对冲, 25s超时, 高容错重试）",
                "特別保守（1~4執行緒, 大塊≥10MB, 停用竊取/對沖, 25s逾時, 高容錯重試）"),
            "aggressive" => T(
                "Aggressive (12-16 threads, 2-4MB chunks, active steal/hedge, 8s timeout)",
                "激进（12~16线程, 2~4MB分块, 积极窃取/对冲, 8s超时, 适合低延迟高带宽链路）",
                "激進（12~16執行緒, 2~4MB分塊, 積極竊取/對沖, 8s逾時, 適合低延遲高頻寬鏈路）"),
            "ultra-aggressive" => T(
                "Ultra-Aggressive (24-32+ threads, cap 64, <=16MB chunks, tail-guarded hedge, 6s timeout)",
                "特别激进（24~32+线程, 上限64, 细粒度分块, 尾段保护对冲, 6s超时, 适合回环/局域网高速链路）",
                "特別激進（24~32+執行緒, 上限64, 細粒度分塊, 尾段保護對沖, 6s逾時, 適合迴環/區域網路高速鏈路）"),
            "custom" => T(
                "Custom (Use fine-grained download.* parameters from JSONC without preset overrides)",
                "自定义（直接使用 JSONC 中的 download.* 细粒度参数，不应用预设模板）",
                "自訂（直接使用 JSONC 中的 download.* 細粒度參數，不套用預設範本）"),
            _ => T(
                "Conservative (4-8 threads, 4-8MB chunks, tail-only steal/hedge, 14s timeout)",
                "保守（4~8线程, 4~8MB分块, 仅尾段窃取/对冲, 14s超时, 稳定优先）",
                "保守（4~8執行緒, 4~8MB分塊, 僅尾段竊取/對沖, 14s逾時, 穩定優先）")
        };

        public string ConfirmStrategySelectionReason(Core.Engine.StrategySelectionResult selection)
        {
            string metric = string.IsNullOrWhiteSpace(selection.MetricLabel) ? "RTT" : selection.MetricLabel;
            string latency = selection.EffectiveLatencyMs is double ms && double.IsFinite(ms) && ms > 0
                ? $"{ms:F0}ms"
                : "n/a";

            return selection.Rule switch
            {
                Core.Engine.StrategySelectionRule.Manual => T(
                    $"Manual preset ({selection.EffectiveStrategy})",
                    $"手动预设（{selection.EffectiveStrategy}）",
                    $"手動預設（{selection.EffectiveStrategy}）"),
                Core.Engine.StrategySelectionRule.RangeUnsupported => T(
                    "Range unsupported",
                    "不支持分块续传",
                    "不支援分塊續傳"),
                Core.Engine.StrategySelectionRule.SmallFile => T(
                    "Small file (< 10 MB)",
                    "小文件 (< 10 MB)",
                    "小檔案 (< 10 MB)"),
                Core.Engine.StrategySelectionRule.MissingLatencyFallback => T(
                    "Latency unavailable; neutral fallback",
                    "探测延迟缺失，中性保守起步",
                    "探測延遲缺失，中性保守起步"),
                Core.Engine.StrategySelectionRule.PrivateLanUltraLowLatency => T(
                    $"LAN/Loopback, {metric} {latency} (<= 15ms), >= 50 MB",
                    $"局域网/回环，{metric} {latency} (≤ 15ms) 且大文件 ≥ 50 MB",
                    $"區域網路/迴環，{metric} {latency} (≤ 15ms) 且大檔案 ≥ 50 MB"),
                Core.Engine.StrategySelectionRule.LowLatencyLargeFile => T(
                    $"{metric} {latency} (<= 80ms), >= 50 MB",
                    $"{metric} {latency} (≤ 80ms) 且大文件 ≥ 50 MB",
                    $"{metric} {latency} (≤ 80ms) 且大檔案 ≥ 50 MB"),
                Core.Engine.StrategySelectionRule.MediumLatency => T(
                    $"{metric} {latency}",
                    $"{metric} {latency}，稳健起步",
                    $"{metric} {latency}，穩健起步"),
                Core.Engine.StrategySelectionRule.HighLatency => T(
                    $"{metric} {latency} (> 200ms)",
                    $"{metric} {latency} (> 200ms)",
                    $"{metric} {latency} (> 200ms)"),
                _ => selection.FormatDiagnosticReason()
            };
        }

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

        public string ConfirmHtmlPageWarning => T(
            "⚠ Warning: Server returned an HTML webpage (possible anti-crawl challenge, login, or error page) instead of a binary file!",
            "⚠ 警告：服务端返回的是 HTML 网页（可能是反爬验证页、登录页或错误页），并非目标文件！",
            "⚠ 警告：伺服器傳回的是 HTML 網頁（可能是反爬驗證頁、登入頁或錯誤頁），並非目標檔案！");

        public string ConfirmHtmlPageBanner => T(
            "⚠ Warning: HTML webpage detected (possible anti-crawl challenge or login page) — verify before starting!",
            "⚠ 警告：检测到目标返回 HTML 网页（可能是反爬验证页或登录页），继续下载可能仅保存网页源码！",
            "⚠ 警告：偵測到目標傳回 HTML 網頁（可能是反爬驗證頁或登入頁），繼續下載可能僅儲存網頁原始碼！");

        public string ConfirmNonDownloadableWarning => T(
            "⚠ Notice: Resource is not marked as a downloadable file; verify MIME type and response headers before starting.",
            "⚠ 提示：该资源未被识别为可直链下载文件，请在开始前确认 MIME 类型与响应内容。",
            "⚠ 提示：該資源未被識別為可直鏈下載檔案，請在開始前確認 MIME 類型與回應內容。");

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
        public string ConfirmDetailsLabelRemoteIp => T("Remote IP", "远端 IP", "遠端 IP");
        public string ConfirmDetailsSectionRawHeaders => T("Raw HTTP Headers", "原始 HTTP 响应头", "原始 HTTP 回應標頭");
        public string ConfirmDetailsSectionResponseHeaders(int count) =>
            $"HttpResponseMessage.Headers ({count})";
        public string ConfirmDetailsSectionContentHeaders(int count) =>
            $"HttpResponseMessage.Content.Headers ({count})";
        public string ConfirmDetailsEmptyGroup => T("(None)", "（无）", "（無）");
    }
}
