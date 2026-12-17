using System.Collections.Generic;

namespace SuperDownload.ConsoleApp.Ui
{
    /// <summary>
    /// Abstraction for receiving styled log lines from the logging pipeline.
    /// 接收来自日志管线的彩色样式日志行的抽象接口。
    /// </summary>
    public interface ILogSink
    {
        /// <summary>
        /// Appends a single styled log entry along with its plain-text representation.
        /// 追加一条带样式片段及其纯文本表示的日志记录。
        /// </summary>
        void AppendLog(IReadOnlyList<ColoredSegment> segments, string plainText);
    }
}
