using Microsoft.Win32.SafeHandles;
using SuperDownload.Core.Chunking;

namespace SuperDownload.Core.Models
{
    public sealed record DownloadChunkTask(
        string Url,
        Chunk chunk,
        SafeFileHandle FileHandle
    );
}