using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Threading.Channels;
using Microsoft.Win32.SafeHandles;
using SuperDownload.Core.Chunking;
using SuperDownload.Core.Engine.Helpers;
using SuperDownload.Core.Models;

namespace SuperDownload.Core.Engine
{
    public class WorkerPoolScheduler : IAsyncDisposable
    {
        private readonly HttpClient _httpClient;
        private readonly int _maxWorkers;
        private readonly Task[] _workers;
        private readonly Channel<DownloadChunkTask> _channel;
        private readonly CancellationTokenSource _cancellationTokenSource = new();
        private readonly DownloadOption _downloadOption;

        public WorkerPoolScheduler(HttpClient? httpClient = null, DownloadOption? downloadOption = null)
        {
            _httpClient = httpClient ?? new HttpClient();
            _downloadOption = downloadOption ?? new DownloadOption();

            _maxWorkers = _downloadOption.MaxDegreeOfParallelism;

            _channel = Channel.CreateUnbounded<DownloadChunkTask>(new UnboundedChannelOptions
            {
                SingleReader = false,
                SingleWriter = false,
                AllowSynchronousContinuations = false
            });
            
            _workers = new Task[_maxWorkers];

            for (int i = 0; i < _maxWorkers; i++)
            {
                _workers[i] = Task.Run(() => WorkLoopAsync(_channel.Reader, _cancellationTokenSource.Token));
            }
        }

        public async ValueTask EnqueueChunkAsync(DownloadChunkTask downloadChunkTask, CancellationToken cancellationToken = default)
        {
            await _channel.Writer.WriteAsync(downloadChunkTask, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 单流降级下载：用于服务端不支持 Range 或无法确定 Content-Length 的场景
        /// </summary>
        public async Task DownloadSingleStreamAsync(DownloadTask task, SafeFileHandle fileHandle, CancellationToken cancellationToken)
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(_cancellationTokenSource.Token, cancellationToken);
            var ct = linkedCts.Token;

            byte[] buffer = ArrayPool<byte>.Shared.Rent(_downloadOption.BufferSize);
            try
            {
                for (int retryCount = 1; ; retryCount++)
                {
                    try
                    {
                        task.ResetSingleStreamProgress();
                        RandomAccess.SetLength(fileHandle, 0);

                        using var request = new HttpRequestMessage(HttpMethod.Get, task.Url);
                        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                        response.EnsureSuccessStatusCode();

                        if (task.ContentLength is not > 0 && response.Content.Headers.ContentLength is long contentLength and > 0)
                        {
                            task.ContentLength = contentLength;
                        }

                        await using var networkStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);

                        long offset = 0;
                        int bytesRead;
                        while ((bytesRead = await networkStream.ReadAsync(buffer.AsMemory(0, _downloadOption.BufferSize), ct).ConfigureAwait(false)) > 0)
                        {
                            await RandomAccess.WriteAsync(fileHandle, buffer.AsMemory(0, bytesRead), offset, ct).ConfigureAwait(false);
                            offset += bytesRead;
                            task.ReportSingleStreamProgress(bytesRead);
                        }

                        if (task.ContentLength is long expectedLength and > 0 && offset < expectedLength)
                        {
                            throw new IOException($"单流下载提前中断，仅收到 {offset}/{expectedLength} 字节");
                        }

                        if (task.ContentLength is not > 0)
                        {
                            task.ContentLength = offset;
                        }

                        return;
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested &&
                                               retryCount <= _downloadOption.MaxConsecutiveRetries &&
                                               RetryPolicyHelper.ShouldRetryOnTransient(ex))
                    {
                        TimeSpan delay = RetryPolicyHelper.CalculateDelay(retryCount, _downloadOption);
                        await Task.Delay(delay, ct).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        private async Task WorkLoopAsync(ChannelReader<DownloadChunkTask> channelReader, CancellationToken schedulerToken)
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent(_downloadOption.BufferSize);

            try
            {
                while (await channelReader.WaitToReadAsync(schedulerToken).ConfigureAwait(false))
                {
                    while (channelReader.TryRead(out var task))
                    {
                        if (schedulerToken.IsCancellationRequested)
                        {
                            task.Completion?.TrySetCanceled(schedulerToken);
                            return;
                        }

                        if (task.CancellationToken.IsCancellationRequested)
                        {
                            task.Completion?.TrySetCanceled(task.CancellationToken);
                            continue;
                        }

                        if (task.Chunk.IsCompleted)
                        {
                            task.Completion?.TrySetResult();
                            continue;
                        }

                        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(schedulerToken, task.CancellationToken);

                        try
                        {
                            await ExecuteDownloadAsync(task, buffer, linkedCts.Token).ConfigureAwait(false);
                            task.Completion?.TrySetResult();
                        }
                        catch (OperationCanceledException) when (linkedCts.IsCancellationRequested)
                        {
                            var canceledToken = task.CancellationToken.IsCancellationRequested
                                ? task.CancellationToken
                                : schedulerToken;
                            task.Completion?.TrySetCanceled(canceledToken);

                            if (schedulerToken.IsCancellationRequested)
                            {
                                return;
                            }
                        }
                        catch (Exception ex)
                        {
                            task.Chunk.MarkFailed(ex.Message);
                            task.Completion?.TrySetException(ex);
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (schedulerToken.IsCancellationRequested)
            {
                // 调度器正常关闭
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        private async Task ExecuteDownloadAsync(DownloadChunkTask task, byte[] buffer, CancellationToken cancellationToken)
        {
            for (int retryCount = 1; ; retryCount++)
            {
                try
                {
                    await ExecuteSingleAttemptAsync(task, buffer, cancellationToken).ConfigureAwait(false);
                    return;
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested &&
                                           retryCount <= _downloadOption.MaxConsecutiveRetries &&
                                           RetryPolicyHelper.ShouldRetryOnTransient(ex))
                {
                    task.Chunk.RetryCount = retryCount;
                    task.Chunk.LastErrorMessage = ex.Message;
                    TimeSpan delay = RetryPolicyHelper.CalculateDelay(retryCount, _downloadOption);
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        private async Task ExecuteSingleAttemptAsync(DownloadChunkTask task, byte[] buffer, CancellationToken cancellationToken)
        {
            long requestedStart = task.Chunk.CurrentOffset;

            using var request = new HttpRequestMessage(HttpMethod.Get, task.Url);
            request.Headers.Range = new RangeHeaderValue(requestedStart, task.Chunk.EndByte);

            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            if (response.StatusCode != HttpStatusCode.PartialContent)
            {
                throw new InvalidOperationException(
                    $"Expected HTTP 206 Partial Content for chunk #{task.Chunk.Index}, but received {(int)response.StatusCode} {response.StatusCode}.");
            }

            if (response.Content.Headers.ContentRange is { From: long actualFrom } && actualFrom != requestedStart)
            {
                throw new InvalidOperationException(
                    $"Mismatched Content-Range start for chunk #{task.Chunk.Index}: expected {requestedStart}, got {actualFrom}.");
            }

            await using var networkStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);

            while (task.Chunk.RemainingBytes > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();

                int toRead = (int)Math.Min(buffer.Length, task.Chunk.RemainingBytes);
                int bytesRead = await networkStream.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);

                if (bytesRead == 0)
                {
                    throw new IOException(
                        $"Stream ended prematurely for chunk #{task.Chunk.Index}: downloaded {task.Chunk.DownloadedBytes}/{task.Chunk.TotalBytes} bytes.");
                }

                await RandomAccess.WriteAsync(task.FileHandle, buffer.AsMemory(0, bytesRead), task.Chunk.CurrentOffset, cancellationToken).ConfigureAwait(false);
                task.Chunk.AdvanceProgress(bytesRead);
            }
        }

        public async ValueTask DisposeAsync()
        {
            _channel.Writer.Complete();
            await _cancellationTokenSource.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(_workers).ConfigureAwait(false);

            while (_channel.Reader.TryRead(out var pending))
            {
                pending.Completion?.TrySetCanceled(_cancellationTokenSource.Token);
            }

            _cancellationTokenSource.Dispose();
        }
    }
}