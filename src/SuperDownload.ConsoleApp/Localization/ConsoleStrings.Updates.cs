namespace SuperDownload.ConsoleApp.Localization
{
    public sealed partial class ConsoleStrings
    {
        public string TabTitleUpdate => T("Updates", "检查更新", "檢查更新");

        public string UpdateScreenTitle => T(
            "SuperDownload.ConsoleApp | Updates",
            "SuperDownload.ConsoleApp | 检查更新",
            "SuperDownload.ConsoleApp | 檢查更新");

        public string UpdateHomeBannerNotice(string latestVersion, string currentVersion) => T(
            $"★ Update available: {latestVersion} (current {currentVersion}) — type 'update' to view or download, or press Alt+A for About",
            $"★ 发现新版本 {latestVersion}（当前 {currentVersion}），输入 update 查看详情或下载，或按 Alt+A 进入关于页",
            $"★ 發現新版本 {latestVersion}（目前 {currentVersion}），輸入 update 查看詳情或下載，或按 Alt+A 進入關於頁");

        public string UpdateSectionOverview => T("Version Overview", "版本概览", "版本概覽");
        public string UpdateSectionPackage => T("Platform Package & Verification", "当前平台发布包与校验", "目前平台發佈包與驗證");
        public string UpdateSectionNotes => T("Release Notes", "更新日志 (Release Notes)", "更新日誌 (Release Notes)");

        public string UpdateLabelCurrentVersion => T("Current", "当前版本", "目前版本");
        public string UpdateLabelLatestVersion => T("Latest", "最新版本", "最新版本");
        public string UpdateLabelChannel => T("Channel", "更新通道", "更新通道");
        public string UpdateLabelPublishedAt => T("Published", "发布时间", "發佈時間");
        public string UpdateLabelStatus => T("Status", "检查状态", "檢查狀態");
        public string UpdateLabelAsset => T("Package", "匹配安装包", "匹配安裝包");
        public string UpdateLabelAssetSize => T("Size", "文件大小", "檔案大小");
        public string UpdateLabelSha256 => "SHA256";
        public string UpdateLabelReleaseUrl => T("Release URL", "发布页面", "發佈頁面");

        public string UpdateChannelStable => T("Stable", "稳定版 (Stable)", "穩定版 (Stable)");
        public string UpdateChannelPreRelease => T("Pre-release", "预发布版 (Pre-release)", "預發佈版 (Pre-release)");

        public string UpdateStatusChecking => T("Checking GitHub Releases...", "正在检查 GitHub Releases...", "正在檢查 GitHub Releases...");
        public string UpdateStatusAvailable => T("Update available!", "发现可用新版本！", "發現可用新版本！");
        public string UpdateStatusUpToDate => T("You are up to date.", "当前已是最新版本。", "目前已是最新版本。");
        public string UpdateStatusRateLimited => T("GitHub API rate limit reached.", "已触发 GitHub API 速率限制。", "已觸發 GitHub API 速率限制。");
        public string UpdateStatusNetworkError => T("Network check failed.", "网络检查失败。", "網路檢查失敗。");
        public string UpdateStatusInvalidResponse => T("Invalid release metadata.", "无法解析发布版本信息。", "無法解析發佈版本資訊。");
        public string UpdateStatusNotChecked => T("Not checked yet.", "尚未检查。", "尚未檢查。");
        public string UpdateStatusCachedTag => T("(cached)", "(缓存)", "(快取)");
        public string UpdateStatusSkippedTag => T("(skipped)", "(已跳过此版本)", "(已略過此版本)");

        public string UpdateAssetUnavailableForPlatform(string rid) => T(
            $"No prebuilt archive for '{rid}' in this release. Press B to open Releases in browser.",
            $"当前平台 ({rid}) 在此版本中无对应安装包，请按 B 在浏览器打开 Release 页面。",
            $"目前平台 ({rid}) 在此版本中無對應安裝包，請按 B 在瀏覽器開啟 Release 頁面。");

        public string UpdateSha256Unavailable => T(
            "Not provided in release metadata",
            "未在发布信息中提供",
            "未在發佈資訊中提供");

        public string UpdateNotesEmpty => T(
            "(No release notes provided.)",
            "（该版本未提供更新说明。）",
            "（該版本未提供更新說明。）");

        public string UpdateKeyDownload => T("Download", "下载更新包", "下載更新包");
        public string UpdateKeyBrowser => T("Browser", "浏览器打开", "瀏覽器開啟");
        public string UpdateKeySkip => T("Skip", "跳过此版本", "略過此版本");
        public string UpdateKeyUnskip => T("Unskip", "取消跳过", "取消略過");
        public string UpdateKeyRefresh => T("Refresh", "强制刷新", "強制重新整理");
        public string UpdateKeyBack => T("Back", "返回", "返回");

        public string UpdateStatusOpenedBrowser(string url) => T(
            $"Opened browser: {url}",
            $"已在浏览器打开: {url}",
            $"已在瀏覽器開啟: {url}");

        public string UpdateStatusBrowserFailed(string error) => T(
            $"Failed to open browser: {error}",
            $"无法打开浏览器: {error}",
            $"無法開啟瀏覽器: {error}");

        public string UpdateStatusSkipped(string version) => T(
            $"Skipped {version} on home banner.",
            $"已跳过首页提示版本 {version}。",
            $"已略過首頁提示版本 {version}。");

        public string UpdateStatusUnskipped(string version) => T(
            $"Cleared skip mark for {version}.",
            $"已取消跳过版本 {version}。",
            $"已取消略過版本 {version}。");

        public string UpdateStatusRefreshed => T(
            "Update info refreshed.",
            "已刷新最新版本信息。",
            "已重新整理最新版本資訊。");

        public string UpdateStatusCheckFailed(string detail) => T(
            $"Check failed: {detail}",
            $"检查失败: {detail}",
            $"檢查失敗: {detail}");
    }
}
