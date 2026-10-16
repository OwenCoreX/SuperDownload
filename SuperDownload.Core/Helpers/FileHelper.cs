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
        
        /// <summary>
        /// 用于将下载字节转换成人类可阅读的格式
        /// </summary>
        /// <param name="bytesPerSecond">目前下载的字节数 Byte/s</param>
        /// <returns></returns>
        public static string FormatSpeed(double bytesPerSecond)
        {
            if (bytesPerSecond < 0) bytesPerSecond = 0;
            
            // C# 12+ 集合表达式 (Collection Expressions)
            // 编译器会直接生成对只读元数据内联常量的切片，连 static 数组对象的开销都不需要
            ReadOnlySpan<string> units = ["Byte/s", "KB/s", "MB/s", "GB/s", "TB/s", "PB/s"];
            
            int unitIndex = 0;

            while (bytesPerSecond >= 1024 && unitIndex < units.Length - 1)
            {
                bytesPerSecond /= 1024;
                unitIndex++;
            }

            return $"{bytesPerSecond:F3} {units[unitIndex]}";
        }
    }
}