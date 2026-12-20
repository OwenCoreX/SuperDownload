namespace SuperDownload.Core.Models
{
    /// <summary>
    /// Event payload raised whenever a download task transitions between lifecycle states.
    /// 当下载任务在不同生命周期状态间流转时触发的事件载荷。
    /// </summary>
    public sealed record DownloadStateChangedEventArgs(
        string TaskId,
        DownloadState PreviousState,
        DownloadState NewState,
        string? ErrorMessage = null
    );
}
