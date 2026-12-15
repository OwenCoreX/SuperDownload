using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using SuperDownload.Core.Chunking;
using SuperDownload.Core.Engine.Helpers;
using SuperDownload.Core.Models;

namespace SuperDownload.Core.Engine
{
    public class ChunkDownloader(HttpClient httpClient, DownloadOption options)
    {
        private readonly HttpClient _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        private readonly DownloadOption _options = options ?? throw new ArgumentNullException(nameof(options));
        // 从共享池中租 (Rent) 一个数组，而不是直接 new。
        // new byte[1MB] 会进入 Large Object Heap (>85KB)，GC 压力大且回收慢
        // Shared Pool 内部维护了一组可复用的缓冲区，用完 Return 回去即可复用
        private readonly int _bufferSize = options.BufferSize;

        public async Task DownloadChunkAsync(DownloadContext context, Chunk chunk, IProgress<DownloadReport>? progressReport = null, CancellationToken cancelToken = default)
        {
            if (chunk.IsCompleted) return;

            // 每次调用从 Pool 租一个 buffer（方法级租约，WorkerPool 场景下多个并发
            // 任务不会互相干扰）；finally 中 Return，确保异常路径也能归还
            byte[] buffer = ArrayPool<byte>.Shared.Rent(_bufferSize);

            try
            {
                for (int retryCount = 1; ; retryCount++)
                {
                    try
                    {
                        await DownloadSingleAttemptAsync(context, chunk, buffer, progressReport, cancelToken).ConfigureAwait(false);
                        return; // 成功则直接退出，无需重试
                    }
                    catch (Exception ex) when (!cancelToken.IsCancellationRequested &&
                                               retryCount <= _options.MaxConsecutiveRetries &&
                                               RetryPolicyHelper.ShouldRetryOnTransient(ex))
                    {
                        chunk.RetryCount = retryCount;
                        chunk.LastErrorMessage = ex.Message;
                        TimeSpan delay = RetryPolicyHelper.CalculateDelay(retryCount, _options);

                        Console.WriteLine($"[ChunkDownloader] Chunk #{chunk.Index} failed: {ex.Message}, retrying in {delay.TotalSeconds:F1}s (attempt {retryCount}/{_options.MaxConsecutiveRetries})");
                        await Task.Delay(delay, cancelToken).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (cancelToken.IsCancellationRequested)
            {
                // 外部主动取消，不记录为错误
                throw;
            }
            catch (Exception ex)
            {
                chunk.MarkFailed(ex.Message);
                throw;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        private async Task DownloadSingleAttemptAsync(DownloadContext context, Chunk chunk, byte[] buffer, IProgress<DownloadReport>? progressReport, CancellationToken cancelToken)
        {
            // 文件句柄由调用方通过 context.FileHandle 提供（RandomAccess 无锁写盘）；断点续传时从 chunk.CurrentOffset 处继续写入

            using var request = new HttpRequestMessage(HttpMethod.Get, context.Url);

            // Range 头语义为 [起始字节, 结束字节]（闭区间），无论首次下载还是断点续传都必须无条件携带
            long requestedStart = chunk.CurrentOffset;
            request.Headers.Range = new RangeHeaderValue(requestedStart, chunk.EndByte);

            // 发送请求，ResponseHeadersRead：只等待响应头到达即可返回，不预加载整个 Body；
            // 对于大文件下载，这样可以尽早拿到流并开始逐块读取，而不是等全部内容缓冲完毕
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancelToken).ConfigureAwait(false);

            // 确保响应成功（非 4xx / 5xx），否则直接抛出 HttpRequestException；
            // 该异常若属于瞬时故障，会被外层重试循环捕获并触发指数退避重试
            response.EnsureSuccessStatusCode();

            // 严格校验 206 Partial Content，防止服务端忽略 Range 返回 200 整文件导致覆盖写坏
            if (response.StatusCode != HttpStatusCode.PartialContent)
            {
                throw new InvalidOperationException(
                    $"服务端未返回 206 Partial Content（实际状态码: {(int)response.StatusCode} {response.StatusCode}），无法执行分块下载 Chunk #{chunk.Index}");
            }

            if (response.Content.Headers.ContentRange is { From: long actualFrom } && actualFrom != requestedStart)
            {
                throw new InvalidOperationException(
                    $"服务端返回的 Content-Range 起始偏移不匹配（预期 {requestedStart}，实际 {actualFrom}），Chunk #{chunk.Index}");
            }

            // ETag 一致性校验：仅对首次请求（CurrentOffset == StartByte）检查服务端返回的 ETag。
            // 断点续传时服务端可能因缓存过期等原因返回不同的 ETag，此时强制从头下载以保证完整性；
            // ExpectedEtag 为空时跳过此校验（兼容不支持 ETag 的服务端）。
            if (requestedStart == chunk.StartByte && !string.IsNullOrEmpty(context.ExpectedEtag))
            {
                var responseETag = response.Headers.ETag?.Tag;

                if (!string.IsNullOrEmpty(responseETag) && context.ExpectedEtag != responseETag)
                    throw new InvalidOperationException($"服务端 ETag 已变更（{context.ExpectedEtag} → {responseETag}），文件已被修改，需从头下载");

                // 首次成功后将最新 ETag 记录到 Chunk，供后续断点续传一致性校验使用
                chunk.ETag = responseETag;
            }

            // 打开响应 Body 的流式读取通道；using 确保无论正常退出还是异常都会释放底层连接资源
            await using var networkStream = await response.Content.ReadAsStreamAsync(cancelToken).ConfigureAwait(false);

            // 使用 RemainingBytes > 0（等价于 CurrentOffset <= EndByte）避免闭区间少读最后 1 字节，并限制读取长度不越界
            while (chunk.RemainingBytes > 0 && !cancelToken.IsCancellationRequested)
            {
                int toRead = (int)Math.Min(_bufferSize, chunk.RemainingBytes);
                int bytesRead = await networkStream.ReadAsync(buffer.AsMemory(0, toRead), cancelToken).ConfigureAwait(false);
                if (bytesRead == 0) break; // 流意外提前结束（如服务端中断），退出循环

                // 将已下载的字节写入本地文件的对应偏移位置；
                // CurrentOffset 即当前 Chunk 在目标文件中的绝对写入位置
                await RandomAccess.WriteAsync(context.FileHandle, buffer.AsMemory(0, bytesRead), chunk.CurrentOffset, cancelToken).ConfigureAwait(false);

                chunk.AdvanceProgress(bytesRead); // 更新 Chunk 内部进度（CurrentOffset += bytesRead）
                long totalDownloaded = context.AddDownloadedBytes(bytesRead); // 线程安全地累加全局已下载字节数

                // 上报整体下载进度：DownloadedBytes / ContentLength 得到百分比及速度信息；
                // ProgressReport 为 null 时跳过（如单元测试或无 UI 场景）
                if (progressReport != null)
                    progressReport.Report(new DownloadReport
                    {
                        DownloadedBytes = totalDownloaded,
                        TotalBytes = context.ContentLength,
                        BytesPerSecond = 0, // 由上层聚合计算，此处不单独统计速度
                        ProgressPercentage = context.ContentLength > 0 ? (double)totalDownloaded / context.ContentLength * 100 : 0
                    });
            }

            // Chunk 下载完成：标记为已完成，防止下次启动时重复下载；
            // CurrentOffset == EndByte + 1（闭区间末尾的下一个位置）是判断完成的依据
            if (chunk.IsCompleted)
                chunk.MarkCompleted();

            // 服务端提前关闭流但 Chunk 未下完：视为瞬时故障，交由外层重试循环重新发起请求续传
            if (!chunk.IsCompleted && !cancelToken.IsCancellationRequested)
                throw new IOException($"连接被服务端中断，Chunk #{chunk.Index} 仅下载至 {chunk.DownloadedBytes}/{chunk.TotalBytes} 字节");
        }

        /// <summary>
        /// 计算单个 Chunk 的校验值（供上层在 Chunk 完成后做完整性验证）
        /// </summary>
        public async Task<string?> CalculateChecksumAsync(DownloadContext context, Chunk chunk, CancellationToken cancelToken = default)
        {
            if (string.IsNullOrEmpty(chunk.Checksum) || string.IsNullOrEmpty(context.OutputFilePath)) return null;

            await using var stream = new FileStream(context.OutputFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, _bufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
            stream.Seek(chunk.StartByte, SeekOrigin.Begin);

            using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = ArrayPool<byte>.Shared.Rent(_bufferSize);

            try
            {
                long remaining = chunk.TotalBytes; // Chunk 总字节数（闭区间）

                while (remaining > 0)
                {
                    int toRead = (int)Math.Min(remaining, _bufferSize);
                    int read = await stream.ReadAsync(buffer.AsMemory(0, toRead), cancelToken).ConfigureAwait(false);
                    if (read == 0) break; // 文件长度不足，按实际数据计算

                    sha256.AppendData(buffer.AsSpan(0, read));
                    remaining -= read;
                }

                byte[] hash = sha256.GetHashAndReset();
                return Convert.ToHexStringLower(hash);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        /// <summary>
        /// 按需打开目标文件句柄并完成稀疏预分配（由上层在启动下载前调用一次）。
        /// EnablePreAllocation=true 时将文件扩展到目标大小，避免下载过程中频繁追加导致磁盘碎片；
        /// 断点续传恢复后文件大小已正确，无需重复扩展。
        /// </summary>
        public static SafeFileHandle OpenTargetFile(DownloadContext context)
        {
            if (string.IsNullOrEmpty(context.OutputFilePath))
                throw new InvalidOperationException("OutputFilePath 未设置，无法打开目标文件");

            // FileOptions.RandomAccess：禁用 OS 缓存与元数据同步干扰，配合 RandomAccess API 实现无锁并发写
            var handle = File.OpenHandle(
                context.OutputFilePath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None,
                FileOptions.Asynchronous | FileOptions.RandomAccess);

            // 预分配：仅首次下载（文件尚未达到目标大小）时执行
            if (context.EnablePreAllocation && context.ContentLength > 0 && RandomAccess.GetLength(handle) < context.ContentLength)
                RandomAccess.SetLength(handle, context.ContentLength);

            return handle;
        }
    }
}