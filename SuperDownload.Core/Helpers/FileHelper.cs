namespace SuperDownload.Core.Helpers
{
    public static class FileHelper
    {
        private static readonly string[] SizeSuffixes = { "B", "KB", "MB", "GB", "TB", "PB" };

        /// <summary>
        /// Format byte size to the most readable unit string (Human Readable File Size)
        /// </summary>
        /// <param name="bytes">Nullable bytes</param>
        /// <param name="useBinary">true uses 1024 base (KiB/MiB), false uses 1000 base (KB/MB) </param>
        /// <summary>
        /// 将字节大小格式化为最易读的单位字符串(Human Readable File Size)
        /// </summary>
        /// <param name="bytes">可空字节数(Nullable Bytes)</param>
        /// <param name="useBinary">true 使用 1024 进位(KiB/MiB)，false 使用 1000 进位(KB/MB)</param>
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
    }
}