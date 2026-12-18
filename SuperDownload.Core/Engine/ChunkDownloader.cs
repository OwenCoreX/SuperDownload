using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32.SafeHandles;
using SuperDownload.Core.Chunking;
using SuperDownload.Core.Engine.Helpers;
using SuperDownload.Core.Models;

namespace SuperDownload.Core.Engine
{
    public class ChunkDownloader(HttpClient httpClient, DownloadOption options, ILogger<ChunkDownloader>? logger = null)
    {
        private readonly HttpClient _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        private readonly DownloadOption _options = options ?? throw new ArgumentNullException(nameof(options));
        private readonly ILogger<ChunkDownloader> _logger = logger ?? NullLogger<ChunkDownloader>.Instance;
        // Rent reusable buffers from ArrayPool instead of allocating large arrays on the LOH (>85 KB) to reduce GC pressure.
        // 从共享池租用可复用缓冲区，避免每次 new 大数组进入 LOH（>85KB）增加 GC 压力。
        private readonly int _bufferSize = options.BufferSize;

        public async Task DownloadChunkAsync(DownloadContext context, Chunk chunk, IProgress<DownloadReport>? progressReport = null, CancellationToken cancelToken = default)
        {
            if (chunk.IsCompleted) return;

            // Rent a per-call buffer from the shared pool (safe across concurrent workers) and always return it in finally.
            // 每次调用从共享池租用独立缓冲区（并发 Worker 互不干扰），并在 finally 中归还以防异常泄漏。
            byte[] buffer = ArrayPool<byte>.Shared.Rent(_bufferSize);

            bool forceHttp11 = false;

            try
            {
                for (int retryCount = 1; ; retryCount++)
                {
                    try
                    {
                        await DownloadSingleAttemptAsync(context, chunk, buffer, progressReport, forceHttp11, cancelToken).ConfigureAwait(false);
                        // Succeeded; exit without retrying.
                        // 成功则直接退出，无需重试。
                        return;
                    }
                    catch (Exception ex) when (!cancelToken.IsCancellationRequested &&
                                               retryCount <= _options.MaxConsecutiveRetries &&
                                               RetryPolicyHelper.ShouldRetryOnTransient(ex))
                    {
                        chunk.RetryCount = retryCount;
                        chunk.LastErrorMessage = ex.Message;

                        if (!forceHttp11 && RetryPolicyHelper.ShouldFallbackToHttp11(ex))
                        {
                            forceHttp11 = true;
                            _logger.LogWarning(
                                ex,
                                "Chunk #{ChunkIndex} encountered HTTP/2+ protocol error or HTTP 421; downgrading retries to HTTP/1.1.",
                                chunk.Index);
                        }

                        TimeSpan? retryAfter = RetryPolicyHelper.GetRetryAfterHint(ex);
                        TimeSpan delay = RetryPolicyHelper.CalculateDelay(retryCount, _options, retryAfter);

                        _logger.LogWarning(
                            ex,
                            "Chunk #{ChunkIndex} failed, retrying in {DelaySeconds:F1}s (attempt {Attempt}/{MaxRetries}).",
                            chunk.Index,
                            delay.TotalSeconds,
                            retryCount,
                            _options.MaxConsecutiveRetries);
                        await Task.Delay(delay, cancelToken).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (cancelToken.IsCancellationRequested)
            {
                // External cancellation; do not treat as a chunk error.
                // 外部主动取消，不记录为错误。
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

        private async Task DownloadSingleAttemptAsync(
            DownloadContext context,
            Chunk chunk,
            byte[] buffer,
            IProgress<DownloadReport>? progressReport,
            bool forceHttp11,
            CancellationToken cancelToken)
        {
            // File handle is supplied by the caller via context.FileHandle (lock-free RandomAccess writes), resuming from chunk.CurrentOffset.
            // 文件句柄由调用方通过 context.FileHandle 提供（RandomAccess 无锁写盘），断点续传时从 chunk.CurrentOffset 处继续写入。

            using var request = new HttpRequestMessage(HttpMethod.Get, context.Url);
            request.Headers.AcceptEncoding.ParseAdd("identity");

            // Range header is an inclusive [start, end] interval and must be sent unconditionally for both initial download and resume.
            // Range 头语义为 [起始字节, 结束字节]（闭区间），无论首次下载还是断点续传都必须无条件携带。
            long requestedStart = chunk.CurrentOffset;
            request.Headers.Range = new RangeHeaderValue(requestedStart, chunk.EndByte);
            if (forceHttp11)
            {
                request.Version = HttpVersion.Version11;
                request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
            }

            // Use ResponseHeadersRead with HeaderTimeout to start streaming immediately without buffering the response body.
            // 使用 ResponseHeadersRead 配合 HeaderTimeout 仅等待响应头返回即开始流式读取，避免大文件预缓冲或响应头假死。
            using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(cancelToken);
            headerCts.CancelAfter(_options.HeaderTimeout);

            HttpResponseMessage response;
            try
            {
                response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headerCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancelToken.IsCancellationRequested && headerCts.IsCancellationRequested)
            {
                throw new TimeoutException($"HTTP response header timed out after {_options.HeaderTimeout.TotalSeconds:F1}s for Chunk #{chunk.Index}.");
            }

            using (response)
            {
                // Run full 5-dimension pre-flight validation (status codes, 200 fallback, 204/205, 206 Content-Range, HTML hijacking, ETag).
                // 执行完整五维前置响应校验（状态码分类、200 单流降级、204/205、206 Content-Range、HTML 劫持、ETag 一致性）。
                RetryPolicyHelper.ValidateChunkResponse(
                    response,
                    chunk.Index,
                    requestedStart,
                    expectedEtag: context.ExpectedEtag,
                    expectedTotalLength: context.ContentLength > 0 ? context.ContentLength : null);

                if (requestedStart == chunk.StartByte && !string.IsNullOrEmpty(response.Headers.ETag?.Tag))
                {
                    // Record the latest ETag on the chunk for subsequent resume verification.
                    // 首次成功后将最新 ETag 记录到 Chunk，供后续断点续传一致性校验使用。
                    chunk.ETag = response.Headers.ETag.Tag;
                }

                // Open response body stream; await using guarantees underlying connection cleanup on both normal and error paths.
                // 打开响应体流式读取通道；await using 确保正常或异常退出都能释放底层连接资源。
                await using var networkStream = await response.Content.ReadAsStreamAsync(cancelToken).ConfigureAwait(false);
                using var readTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancelToken);

                // Loop while RemainingBytes > 0 (equivalent to CurrentOffset <= EndByte) and cap read size to prevent out-of-bounds writes.
                // 使用 RemainingBytes > 0（等价于 CurrentOffset <= EndByte）避免闭区间少读最后 1 字节，并限制读取长度不越界。
                while (chunk.RemainingBytes > 0 && !cancelToken.IsCancellationRequested)
                {
                    int toRead = (int)Math.Min(_bufferSize, chunk.RemainingBytes);
                    readTimeoutCts.CancelAfter(_options.ReadIdleTimeout);
                    int bytesRead;
                    try
                    {
                        bytesRead = await networkStream.ReadAsync(buffer.AsMemory(0, toRead), readTimeoutCts.Token).ConfigureAwait(false);
                        readTimeoutCts.CancelAfter(Timeout.InfiniteTimeSpan);
                    }
                    catch (OperationCanceledException) when (!cancelToken.IsCancellationRequested && readTimeoutCts.IsCancellationRequested)
                    {
                        throw new TimeoutException(
                            $"Network stream read idle timeout ({_options.ReadIdleTimeout.TotalSeconds:F1}s without data) on Chunk #{chunk.Index}.");
                    }

                    // Stream ended prematurely (e.g., server disconnect); exit loop to trigger retry.
                    // 流意外提前结束（如服务端中断），退出循环并交由重试逻辑处理。
                    if (bytesRead == 0) break;

                    // Write downloaded bytes to the exact absolute file offset (CurrentOffset).
                    // 将已下载的字节写入本地文件的对应绝对偏移位置 (CurrentOffset)。
                    await RandomAccess.WriteAsync(context.FileHandle, buffer.AsMemory(0, bytesRead), chunk.CurrentOffset, cancelToken).ConfigureAwait(false);

                    // Advance chunk progress and thread-safely accumulate total downloaded bytes.
                    // 更新 Chunk 内部进度并线程安全地累加全局已下载字节数。
                    chunk.AdvanceProgress(bytesRead);
                    long totalDownloaded = context.AddDownloadedBytes(bytesRead);

                    // Report aggregate progress if a reporter is provided (skipped when null, e.g., unit tests or headless mode).
                    // 上报整体下载进度；ProgressReport 为 null 时跳过（如单元测试或无 UI 场景）。
                    if (progressReport != null)
                        progressReport.Report(new DownloadReport
                        {
                            DownloadedBytes = totalDownloaded,
                            TotalBytes = context.ContentLength,
                            // Aggregated by upper layer; speed is not computed per chunk here.
                            // 由上层聚合计算，此处不单独统计速度。
                            BytesPerSecond = 0,
                            ProgressPercentage = context.ContentLength > 0 ? (double)totalDownloaded / context.ContentLength * 100 : 0
                        });
                }

                // Mark chunk completed once CurrentOffset reaches EndByte + 1.
                // 当 CurrentOffset 达到 EndByte + 1 时标记 Chunk 已完成。
                if (chunk.IsCompleted)
                    chunk.MarkCompleted();

                // Server closed the stream before the chunk finished: throw transient EndOfStreamException for outer retry loop.
                // 服务端提前关闭流但 Chunk 未下完：抛出瞬时 EndOfStreamException 交由外层重试循环续传。
                if (!chunk.IsCompleted && !cancelToken.IsCancellationRequested)
                    throw new EndOfStreamException($"Connection closed prematurely; Chunk #{chunk.Index} downloaded {chunk.DownloadedBytes}/{chunk.TotalBytes} bytes.");
            }
        }

        /// <summary>
        /// Computes the SHA-256 checksum for a single chunk for upper-layer integrity verification.
        /// 计算单个 Chunk 的 SHA-256 校验值（供上层在 Chunk 完成后做完整性验证）。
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
                // Total bytes of this inclusive chunk range.
                // Chunk 总字节数（闭区间）。
                long remaining = chunk.TotalBytes;

                while (remaining > 0)
                {
                    int toRead = (int)Math.Min(remaining, _bufferSize);
                    int read = await stream.ReadAsync(buffer.AsMemory(0, toRead), cancelToken).ConfigureAwait(false);
                    // File ended early; hash available data.
                    // 文件长度不足，按实际数据计算。
                    if (read == 0) break;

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
        /// Opens the destination file handle and performs optional sparse pre-allocation before starting download.
        /// 按需打开目标文件句柄并完成稀疏预分配（由上层在启动下载前调用一次）。
        /// </summary>
        public static SafeFileHandle OpenTargetFile(DownloadContext context)
        {
            if (string.IsNullOrEmpty(context.OutputFilePath))
                throw new InvalidOperationException("OutputFilePath 未设置，无法打开目标文件");

            // Use FileOptions.RandomAccess with RandomAccess API for lock-free concurrent writes.
            // 配合 FileOptions.RandomAccess 与 RandomAccess API 实现无锁并发写盘。
            var handle = File.OpenHandle(
                context.OutputFilePath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None,
                FileOptions.Asynchronous | FileOptions.RandomAccess);

            // Pre-allocate only when the file has not yet reached the target ContentLength.
            // 预分配：仅首次下载（文件尚未达到目标大小）时执行。
            if (context.EnablePreAllocation && context.ContentLength > 0 && RandomAccess.GetLength(handle) < context.ContentLength)
                RandomAccess.SetLength(handle, context.ContentLength);

            return handle;
        }
    }
}