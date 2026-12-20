namespace SuperDownload.Core.Models
{
    /// <summary>
    /// Event payload raised whenever an idle worker steals an unfinished byte range from another active worker.
    /// 当空闲 Worker 从其他活跃 Worker 窃取未完成的字节区间时触发的事件载荷。
    /// </summary>
    public sealed record WorkStealEventArgs(
        int ThiefWorkerId,
        int VictimWorkerId,
        int VictimChunkIndex,
        int StolenChunkIndex,
        long StolenBytes,
        long StartByte,
        long EndByte
    );
}
