using System.Threading;

namespace SuperDownload.ConsoleApp.UI
{
    /// <summary>
    /// Process-scoped session state controlling whether signed URL parameters and credentials are masked in UI display.
    /// Defaults to <see langword="true"/> on every process launch and stays synchronized between Home and Confirm screens.
    /// 进程级会话状态，控制界面是否对签名参数与凭据进行打码脱敏；每次启动默认开启（是），并在主界面与确认界面间保持同步。
    /// </summary>
    internal static class SensitiveDataDisplayState
    {
        private static int _maskSensitiveData = 1;

        public static bool IsMaskingEnabled
        {
            get => Volatile.Read(ref _maskSensitiveData) != 0;
            set => Volatile.Write(ref _maskSensitiveData, value ? 1 : 0);
        }

        public static bool Toggle()
        {
            while (true)
            {
                int current = Volatile.Read(ref _maskSensitiveData);
                int next = current == 0 ? 1 : 0;
                if (Interlocked.CompareExchange(ref _maskSensitiveData, next, current) == current)
                {
                    return next != 0;
                }
            }
        }
    }
}
