using System;
using SuperDownload.Core.Models;

namespace SuperDownload.ConsoleApp
{
    /// <summary>
    /// Cross-platform process exit codes returned by <c>SuperDownload.ConsoleApp</c>
    /// (kept within 0-255 so Windows, Linux, and macOS shells observe identical values).
    /// <c>SuperDownload.ConsoleApp</c> 跨平台进程退出码定义（范围 0-255，确保 Windows、Linux、macOS 一致）。
    /// </summary>
    internal static class AppExitCodes
    {
        public const int Success = 0;
        public const int GeneralFailure = 1;
        public const int InvalidInput = 2;
        public const int FileSystemOrPermissionError = 3;
        public const int IntegrityMismatch = 4;
        public const int Cancelled = 130;

        /// <summary>
        /// Maps a failure exception to a non-zero exit code.
        /// 将失败异常映射为对应的非零退出码。
        /// </summary>
        public static int FromException(Exception? ex)
        {
            if (ex == null)
            {
                return GeneralFailure;
            }

            Exception current = ex;
            if (current is AggregateException agg && agg.InnerExceptions.Count == 1 && agg.InnerException != null)
            {
                current = agg.InnerException;
            }

            for (Exception? cursor = current; cursor != null; cursor = cursor.InnerException)
            {
                switch (cursor)
                {
                    case OperationCanceledException:
                        return Cancelled;
                    case UriFormatException:
                    case ArgumentException:
                        return InvalidInput;
                    case InsufficientDiskSpaceException:
                    case PermissionDeniedException:
                    case UnauthorizedAccessException:
                        return FileSystemOrPermissionError;
                    case DownloadException dex when dex.Category == DownloadErrorCategory.CheckpointTampered:
                        return IntegrityMismatch;
                    case DownloadException dex when dex.Category is DownloadErrorCategory.InsufficientDiskSpace or DownloadErrorCategory.PermissionDenied:
                        return FileSystemOrPermissionError;
                }
            }

            return GeneralFailure;
        }
    }
}
