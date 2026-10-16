using System.Diagnostics;

namespace SuperDownload.Core.Metrics
{
    /// <summary>
    /// Task Speed Tracker
    /// 单任务速度采样与追踪器
    /// </summary>
    public class TaskSpeedTracker
    {
        private long _previousBytes;
        private readonly Stopwatch _stopwatch = new();
        private double _currentSpeedBps; // 字节/秒 (Bytes per Second)

        /// <summary>
        /// Bytes/s
        /// 平滑后的实时下载速度
        /// </summary>
        public double CurrentSpeedBps => Volatile.Read(ref _currentSpeedBps);

        public void Start(long initialBytes)
        {
            _previousBytes = initialBytes;
            _stopwatch.Restart(); // 修复：归零后立即启动秒表，开始记录首轮采样的流逝时间
            Volatile.Write(ref _currentSpeedBps, 0.0);
        }

        /// <summary>
        /// 采样速度，采样计算一次实时速度
        /// </summary>
        /// <param name="currentDownloadBytes">当前任务累计已下载总字节</param>
        /// <param name="useSmoothedSpeed">是否使用指数移动平均 (EMA)，即平滑速度</param>
        /// <returns>当前采样的计算速度 (Bytes/s)</returns>
        public double SampleSpeed(long currentDownloadBytes, bool useSmoothedSpeed = true)
        {
            long elapsedMs = _stopwatch.ElapsedMilliseconds;

            // 采样间隔太短（小于1ms）则放弃重置，继续累积计时，防止除以零或时间截断丢失
            if (elapsedMs <= 0)
            {
                return Volatile.Read(ref _currentSpeedBps);
            }

            _stopwatch.Restart();

            // 计算已下载字节增量
            long deltaBytes = currentDownloadBytes - _previousBytes;
            _previousBytes = currentDownloadBytes;

            // 防回滚保护
            deltaBytes = Math.Max(0L, deltaBytes);

            // 瞬时速度 (Bytes/s)
            double instantSpeed = (deltaBytes * 1000.0) / elapsedMs;

            if (!useSmoothedSpeed)
            {
                Volatile.Write(ref _currentSpeedBps, instantSpeed);
                return instantSpeed;
            }

            double lastSpeed = Volatile.Read(ref _currentSpeedBps);
            double smoothedSpeed = (lastSpeed <= 0)
                ? instantSpeed
                : (lastSpeed * 0.8 + instantSpeed * 0.2);

            Volatile.Write(ref _currentSpeedBps, smoothedSpeed);
            return smoothedSpeed;
        }

        public void Reset()
        {
            _stopwatch.Reset();
            _previousBytes = 0;
            Volatile.Write(ref _currentSpeedBps, 0.0);
        }
    }
}