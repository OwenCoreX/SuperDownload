namespace SuperDownload.Core.Models
{
    /// <summary>
    /// Event payload raised whenever an idle worker steals an unfinished byte range from another active worker.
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
