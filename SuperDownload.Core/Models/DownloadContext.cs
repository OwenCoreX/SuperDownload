using Microsoft.Win32.SafeHandles;

namespace SuperDownload.Core.Models
{
    public record DownloadContext
    {
        /// <summary>
        /// 任务唯一标识 (用于跟踪 Worker 日志与工单分流)
        /// </summary>
        public string Id { get; init; }
        
        /// <summary>
        /// 物理文件底层句柄 (供 RandomAccess 执行无锁落盘)
        /// </summary>
        public SafeFileHandle FileHandle { get; init; }
        
        /// <summary>
        /// 目标资源总字节长度 (用于 Content-Range 与分块越界防御)
        /// </summary>
        public long ContentLength { get; init; }
        
        /// <summary>
        /// 周期性宏观报表上报通道 (可选，供节流循环使用)
        /// </summary>
        public IProgress<DownloadReport>? ProgressReport { get; init; }
        
        /// <summary>
        /// 预期的 ETag 标头 (用于断点续传强一致性校验)
        /// </summary>
        public string? ExpectedEtag { get; init; }
        
        /// <summary>
        /// 目标资源下载 URL
        /// </summary>
        public string Url { get; init; }
        
        /// <summary>
        /// 管线生命周期取消令牌 (支持 Pause / Cancel 级联退出)
        /// </summary>
        public CancellationToken CancellationToken { get; init; }
    }
}