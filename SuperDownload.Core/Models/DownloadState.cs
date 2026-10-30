namespace SuperDownload.Core.Models
{
    public enum DownloadState
    {
        Idle = 0, // 空闲
        Preparing = 1, // 准备中 or 元数据嗅探 or 预分配空间
        Downloading = 2, // 下载中
        Pausing = 3, // 正在暂停 or 刷盘
        Paused = 4, // 已暂停
        Completed = 5, // 完成
        Failed = 6 //失败
    }
}