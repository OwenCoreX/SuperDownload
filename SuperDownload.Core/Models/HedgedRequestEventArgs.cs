namespace SuperDownload.Core.Models;

/// <summary>
/// Event payload raised when a hedged backup worker finishes a slow tail chunk before the original worker.
/// 当对冲备份 Worker 抢先完成慢速尾块下载时触发的事件载荷。
/// </summary>
public sealed record HedgedRequestEventArgs(
    int WinnerWorkerId,
    int OriginalWorkerId,
    int ChunkIndex,
    long BytesDownloaded,
    TimeSpan Elapsed);
