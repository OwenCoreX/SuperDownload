using Microsoft.Win32.SafeHandles;
using SuperDownload.Core.Chunking;
using SuperDownload.Core.Engine;

namespace SuperDownload.Core.Models
{
    public sealed record DownloadChunkTask(
        string Url,
        Chunk Chunk,
        SafeFileHandle FileHandle,
        CancellationToken CancellationToken = default,
        TaskCompletionSource? Completion = null,
        DownloadJobTracker? JobTracker = null
    );
}