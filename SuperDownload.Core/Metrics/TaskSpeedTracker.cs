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
        // Speed in bytes per second.
        // 速度（字节/秒，Bytes per Second）。
        private double _currentSpeedBps;

        /// <summary>
        /// Smoothed real-time download speed in Bytes/s.
        /// 平滑后的实时下载速度（Bytes/s）。
        /// </summary>
        public double CurrentSpeedBps => Volatile.Read(ref _currentSpeedBps);

        public void Start(long initialBytes)
        {
            _previousBytes = initialBytes;
            // Restart the stopwatch immediately to start timing the first sampling window.
            // 归零后立即启动秒表，开始记录首轮采样的流逝时间。
            _stopwatch.Restart();
            Volatile.Write(ref _currentSpeedBps, 0.0);
        }

        /// <summary>
        /// Samples and computes the current real-time download speed.
        /// 采样并计算一次当前实时下载速度。
        /// </summary>
        /// <param name="currentDownloadBytes">
        /// Cumulative total downloaded bytes for the current task.
        /// 当前任务累计已下载总字节。
        /// </param>
        /// <param name="useSmoothedSpeed">
        /// Whether to apply Exponential Moving Average (EMA) smoothing.
        /// 是否使用指数移动平均 (EMA) 进行平滑。
        /// </param>
        /// <param name="smoothingAlpha">
        /// EMA smoothing factor clamped to [0.05, 1.0]; higher values are more responsive.
        /// EMA 平滑系数（钳制在 [0.05, 1.0]），数值越大响应越快。
        /// </param>
        /// <returns>
        /// Sampled speed in Bytes/s.
        /// 当前采样的计算速度 (Bytes/s)。
        /// </returns>
        public double SampleSpeed(long currentDownloadBytes, bool useSmoothedSpeed = true, double smoothingAlpha = 0.2)
        {
            long elapsedMs = _stopwatch.ElapsedMilliseconds;

            // Skip reset if sampling interval is too short (< 1ms) to avoid division by zero or truncation loss.
            // 采样间隔太短（小于 1ms）则放弃重置，继续累积计时，防止除以零或时间截断丢失。
            if (elapsedMs <= 0)
            {
                return Volatile.Read(ref _currentSpeedBps);
            }

            _stopwatch.Restart();

            // Calculate downloaded byte delta.
            // 计算已下载字节增量。
            long deltaBytes = currentDownloadBytes - _previousBytes;
            _previousBytes = currentDownloadBytes;

            // Guard against negative rollback.
            // 防回滚保护。
            deltaBytes = Math.Max(0L, deltaBytes);

            // Instantaneous speed in Bytes/s.
            // 瞬时速度 (Bytes/s)。
            double instantSpeed = (deltaBytes * 1000.0) / elapsedMs;

            if (!useSmoothedSpeed)
            {
                Volatile.Write(ref _currentSpeedBps, instantSpeed);
                return instantSpeed;
            }

            double alpha = double.IsFinite(smoothingAlpha)
                ? Math.Clamp(smoothingAlpha, 0.05, 1.0)
                : 0.2;
            double lastSpeed = Volatile.Read(ref _currentSpeedBps);
            double smoothedSpeed = (lastSpeed <= 0)
                ? instantSpeed
                : (lastSpeed * (1.0 - alpha) + instantSpeed * alpha);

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