namespace SuperDownload.Core.Models
{
    public enum DownloadState
    {
        // Idle state.
        // 空闲。
        Idle = 0,
        // Preparing, sniffing metadata, or pre-allocating disk space.
        // 准备中 / 元数据嗅探 / 预分配空间。
        Preparing = 1,
        // Actively downloading.
        // 下载中。
        Downloading = 2,
        // Pausing or flushing data to disk.
        // 正在暂停 / 刷盘。
        Pausing = 3,
        // Paused.
        // 已暂停。
        Paused = 4,
        // Completed.
        // 完成。
        Completed = 5,
        // Failed.
        // 失败。
        Failed = 6,
        // Cancelled by user.
        // 已取消。
        Cancelled = 7
    }
}