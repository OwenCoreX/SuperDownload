using System.Security.Cryptography;
using SuperDownload.Core.Models;

namespace SuperDownload.Core.Helpers
{
    public static class FileHelper
    {
        private static readonly string[] SizeSuffixes = { "B", "KB", "MB", "GB", "TB", "PB" };

        /// <summary>
        /// Formats byte size to the most readable unit string (Human Readable File Size).
        /// 将字节大小格式化为最易读的单位字符串 (Human Readable File Size)。
        /// </summary>
        /// <param name="contentLength">
        /// Nullable byte count.
        /// 可空字节数 (Nullable Bytes)。
        /// </param>
        /// <param name="useBinary">
        /// true uses 1024 base (KiB/MiB), false uses 1000 base (KB/MB).
        /// true 使用 1024 进位 (KiB/MiB)，false 使用 1000 进位 (KB/MB)。
        /// </param>
        public static string ToReadableFileSize(long? contentLength, bool useBinary = true)
        {
            if (!contentLength.HasValue || contentLength.Value < 0)
                return "Unknown";

            long bytes = contentLength.Value;

            if (bytes == 0)
                return "0 B";

            double unitBase = useBinary ? 1024.0 : 1000.0;

            // For sizes less than 1 KB, no logarithmic calculation is needed, directly return in bytes
            // 对于小于 1 KB 的情况，无需计算对数(Log)，直接返回字节(B)
            if (bytes < unitBase)
                return $"{bytes} B";

            // Calculate the corresponding unit index.
            // 计算对应的单位索引
            int i = (int)Math.Floor(Math.Log(bytes, unitBase));

            // Boundary protection: Prevent exceeding the array's upper bound.
            // 边界防护：防止超过数组上限
            if (i >= SizeSuffixes.Length)
                i = SizeSuffixes.Length - 1;

            double size = bytes / Math.Pow(unitBase, i);

            return $"{size:N3} {SizeSuffixes[i]}";
        }
        
        /// <summary>
        /// Formats transfer speed into a human-readable string using Byte/s, KB/s, MB/s, GB/s (1024-based).
        /// 将传输速度格式化为人类可读的字符串，自动在 Byte/s、KB/s、MB/s、GB/s（1024 进制）间切换。
        /// </summary>
        /// <param name="bytesPerSecond">
        /// Transfer speed in bytes per second.
        /// 当前传输速度（字节/秒）。
        /// </param>
        /// <returns>
        /// Formatted speed string (e.g., "512 Byte/s", "245.60 KB/s", "12.50 MB/s", "1.08 GB/s").
        /// 格式化后的速度字符串（例如 "512 Byte/s"、"245.60 KB/s"、"12.50 MB/s"、"1.08 GB/s"）。
        /// </returns>
        public static string FormatSpeed(double bytesPerSecond)
        {
            if (double.IsNaN(bytesPerSecond) || double.IsInfinity(bytesPerSecond) || bytesPerSecond <= 0)
            {
                return "0 Byte/s";
            }

            ReadOnlySpan<string> units = ["Byte/s", "KB/s", "MB/s", "GB/s"];

            int unitIndex = 0;
            while (bytesPerSecond >= 1024.0 && unitIndex < units.Length - 1)
            {
                bytesPerSecond /= 1024.0;
                unitIndex++;
            }

            return unitIndex == 0
                ? $"{bytesPerSecond:F0} {units[unitIndex]}"
                : $"{bytesPerSecond:F2} {units[unitIndex]}";
        }

        /// <summary>
        /// Formats transfer speed into a human-readable network bandwidth string using bps, Kbps, Mbps, Gbps, Tbps (1000-based, 1 Byte = 8 bits).
        /// 将传输速度换算并格式化为人类可读的网络带宽字符串，自动在 bps、Kbps、Mbps、Gbps、Tbps（1000 进制，1 字节 = 8 比特）间切换。
        /// </summary>
        /// <param name="bytesPerSecond">
        /// Transfer speed in bytes per second.
        /// 当前传输速度（字节/秒）。
        /// </param>
        /// <returns>
        /// Formatted bandwidth string (e.g., "0 bps", "512.00 Kbps", "100.00 Mbps", "1.00 Gbps").
        /// 格式化后的带宽字符串（例如 "0 bps"、"512.00 Kbps"、"100.00 Mbps"、"1.00 Gbps"）。
        /// </returns>
        public static string FormatBandwidth(double bytesPerSecond)
        {
            if (double.IsNaN(bytesPerSecond) || double.IsInfinity(bytesPerSecond) || bytesPerSecond <= 0)
            {
                return "0 bps";
            }

            double bitsPerSecond = bytesPerSecond * 8.0;
            ReadOnlySpan<string> units = ["bps", "Kbps", "Mbps", "Gbps", "Tbps"];

            int unitIndex = 0;
            while (bitsPerSecond >= 1000.0 && unitIndex < units.Length - 1)
            {
                bitsPerSecond /= 1000.0;
                unitIndex++;
            }

            return unitIndex == 0
                ? $"{bitsPerSecond:F0} {units[unitIndex]}"
                : $"{bitsPerSecond:F2} {units[unitIndex]}";
        }

        /// <summary>
        /// Formats transfer speed together with its equivalent network bandwidth in parentheses (e.g., "125.00 MB/s (1.05 Gbps)").
        /// 将传输速度与括号内换算后的网络带宽组合格式化（例如 "125.00 MB/s (1.05 Gbps)"）。
        /// </summary>
        /// <param name="bytesPerSecond">
        /// Transfer speed in bytes per second.
        /// 当前传输速度（字节/秒）。
        /// </param>
        public static string FormatSpeedWithBandwidth(double bytesPerSecond)
        {
            return $"{FormatSpeed(bytesPerSecond)} ({FormatBandwidth(bytesPerSecond)})";
        }

        /// <summary>
        /// Computes the SHA-256 hash of a file asynchronously using a 1 MB buffer to minimize memory overhead.
        /// 使用 1 MB 缓冲区异步计算文件的 SHA-256 哈希值，以降低内存开销。
        /// </summary>
        public static async Task<string> ComputeSha256Async(string filePath, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

            using var sha256 = SHA256.Create();
            var fileStreamOptions = new FileStreamOptions
            {
                Mode = FileMode.Open,
                Access = FileAccess.Read,
                Share = FileShare.Read,
                Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
                BufferSize = 1024 * 1024
            };

            await using var stream = new FileStream(filePath, fileStreamOptions);
            byte[] hashBytes = await sha256.ComputeHashAsync(stream, cancellationToken).ConfigureAwait(false);
            return Convert.ToHexStringLower(hashBytes);
        }

        /// <summary>
        /// Verifies that the destination directory exists and is writable by the current process.
        /// 检查目标目录是否存在且当前进程具备写入权限。
        /// </summary>
        public static void VerifyDirectoryWritePermission(string directoryPath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);

            try
            {
                if (!Directory.Exists(directoryPath))
                {
                    Directory.CreateDirectory(directoryPath);
                }

                string probeFile = Path.Combine(directoryPath, $".superdownload.permcheck.{Guid.NewGuid():N}.tmp");
                using (FileStream fs = new(probeFile, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
                {
                    fs.WriteByte(0);
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new PermissionDeniedException(
                    $"Write permission denied for directory '{directoryPath}': {ex.Message}",
                    ex);
            }
            catch (IOException ex) when (ex.HResult is unchecked((int)0x80070005) or unchecked((int)0x80070013))
            {
                throw new PermissionDeniedException(
                    $"Cannot write to directory '{directoryPath}' (access denied or read-only media): {ex.Message}",
                    ex);
            }
        }

        /// <summary>
        /// Verifies that the target drive has enough available free disk space for the download.
        /// 检查目标磁盘驱动器是否具备足够的可用剩余空间以容纳下载文件。
        /// </summary>
        public static void VerifySufficientDiskSpace(string destinationPath, long requiredTotalBytes, long alreadyAllocatedBytes = 0)
        {
            if (requiredTotalBytes <= 0)
            {
                return;
            }

            long additionalBytesNeeded = Math.Max(0L, requiredTotalBytes - Math.Max(0L, alreadyAllocatedBytes));
            if (additionalBytesNeeded == 0)
            {
                return;
            }

            string fullPath = Path.GetFullPath(destinationPath);
            string? root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrWhiteSpace(root))
            {
                return;
            }

            try
            {
                var drive = new DriveInfo(root);
                if (!drive.IsReady)
                {
                    return;
                }

                if (drive.AvailableFreeSpace < additionalBytesNeeded)
                {
                    throw new InsufficientDiskSpaceException(
                        $"Insufficient disk space on '{drive.Name}': required {ToReadableFileSize(additionalBytesNeeded)} ({additionalBytesNeeded:N0} B), available {ToReadableFileSize(drive.AvailableFreeSpace)} ({drive.AvailableFreeSpace:N0} B).",
                        additionalBytesNeeded,
                        drive.AvailableFreeSpace);
                }
            }
            catch (InsufficientDiskSpaceException)
            {
                throw;
            }
            catch (Exception)
            {
                // Ignore unsupported UNC / virtual paths where DriveInfo is unavailable.
                // 忽略不支持 DriveInfo 的网络路径或虚拟挂载路径。
            }
        }
    }
}