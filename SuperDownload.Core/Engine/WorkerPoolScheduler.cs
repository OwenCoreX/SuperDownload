using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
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
        private readonly ILogger<WorkerPoolScheduler> _logger;
        private readonly long _effectiveMinStealChunkSize;

        private readonly ConcurrentDictionary<string, DownloadJobTracker> _activeJobs = new();
        private readonly object _signalLock = new();
        private TaskCompletionSource _workSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _activeWorkers;

        /// <summary>
        /// Total number of workers in this pool.
        /// 调度器线程池中的总 Worker 数量。
        /// </summary>
        public int TotalWorkers => _maxWorkers;

        /// <summary>
        /// Number of workers currently downloading a chunk or stream.
        /// 当前正在执行分块或单流下载的活跃 Worker 数量。
        /// </summary>
        public int ActiveWorkers => Volatile.Read(ref _activeWorkers);

        /// <summary>
        /// Raised when an idle worker steals an unfinished byte range from another active worker.
        /// 当空闲 Worker 从其他活跃 Worker 窃取未完成的字节区间时触发。
        /// </summary>
        public event EventHandler<WorkStealEventArgs>? WorkStolen;

        public WorkerPoolScheduler(
            HttpClient? httpClient = null,
            DownloadOption? downloadOption = null,
            ILogger<WorkerPoolScheduler>? logger = null)
        {
            _httpClient = httpClient ?? new HttpClient();
            _downloadOption = downloadOption ?? new DownloadOption();
            _logger = logger ?? NullLogger<WorkerPoolScheduler>.Instance;

            _maxWorkers = _downloadOption.MaxDegreeOfParallelism;
            // Ensure remaining bytes after stealing stay >= BufferSize so victim and thief write ranges never overlap.
            // 确保窃取后原分块剩余字节数始终 >= BufferSize，从数学上杜绝读写区间重叠。
            _effectiveMinStealChunkSize = Math.Max(_downloadOption.MinStealChunkSize, _downloadOption.BufferSize);

            _channel = Channel.CreateUnbounded<DownloadChunkTask>(new UnboundedChannelOptions
            {
                SingleReader = false,
                SingleWriter = false,
                AllowSynchronousContinuations = false
            });
            
            _workers = new Task[_maxWorkers];

            for (int i = 0; i < _maxWorkers; i++)
            {
                int workerId = i + 1;
                _workers[i] = Task.Run(() => WorkLoopAsync(workerId, _channel.Reader, _cancellationTokenSource.Token));
            }
        }

        public void RegisterJob(DownloadJobTracker job)
        {
            ArgumentNullException.ThrowIfNull(job);
            _activeJobs[job.Task.Id] = job;
        }

        public void UnregisterJob(DownloadJobTracker job)
        {
            ArgumentNullException.ThrowIfNull(job);
            _activeJobs.TryRemove(job.Task.Id, out _);
        }

        public async ValueTask EnqueueChunkAsync(DownloadChunkTask downloadChunkTask, CancellationToken cancellationToken = default)
        {
            await _channel.Writer.WriteAsync(downloadChunkTask, cancellationToken).ConfigureAwait(false);
            NotifyWorkAvailable();
        }

        private Task GetWorkSignalTask()
        {
            lock (_signalLock)
            {
                return _workSignal.Task;
            }
        }

        private void NotifyWorkAvailable()
        {
            TaskCompletionSource toRelease;
            lock (_signalLock)
            {
                toRelease = _workSignal;
                _workSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            toRelease.TrySetResult();
        }

        private bool TryStealChunk(int thiefWorkerId, out DownloadChunkTask? stolenTask, out WorkStealEventArgs? stealEvent)
        {
            stolenTask = null;
            stealEvent = null;

            foreach (var job in _activeJobs.Values)
            {
                if (job.TryStealChunk(thiefWorkerId, _effectiveMinStealChunkSize, out stolenTask, out stealEvent))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Single-stream fallback download for servers that do not support Range requests or omit Content-Length.
        /// 单流降级下载：用于服务端不支持 Range 或无法确定 Content-Length 的场景。
        /// </summary>
        public async Task DownloadSingleStreamAsync(DownloadTask task, SafeFileHandle fileHandle, CancellationToken cancellationToken)
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(_cancellationTokenSource.Token, cancellationToken);
            var ct = linkedCts.Token;

            byte[] buffer = ArrayPool<byte>.Shared.Rent(_downloadOption.BufferSize);
            Interlocked.Increment(ref _activeWorkers);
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
                        _logger.LogWarning(
                            ex,
                            "Single-stream download failed for task {TaskId}, retrying in {DelaySeconds:F1}s (attempt {Attempt}/{MaxRetries}).",
                            task.Id,
                            delay.TotalSeconds,
                            retryCount,
                            _downloadOption.MaxConsecutiveRetries);
                        await Task.Delay(delay, ct).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                Interlocked.Decrement(ref _activeWorkers);
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        private async Task WorkLoopAsync(int workerId, ChannelReader<DownloadChunkTask> channelReader, CancellationToken schedulerToken)
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent(_downloadOption.BufferSize);

            try
            {
                while (!schedulerToken.IsCancellationRequested)
                {
                    // Capture the current signal version before checking predicates to prevent lost wakeups.
                    // 先捕获信号版本，避免检查队列/窃取与挂起等待之间出现 lost wakeup。
                    Task workSignal = GetWorkSignalTask();

                    // 1. Prioritize consuming queued work items from the Channel.
                    // 1. 优先消费 Channel 中待执行的工单。
                    if (channelReader.TryRead(out var task))
                    {
                        await ProcessChunkTaskAsync(workerId, task, buffer, schedulerToken).ConfigureAwait(false);
                        continue;
                    }

                    // 2. Never stay idle when the queue is empty: steal half of an active slow chunk.
                    // 2. 队列为空时绝不空转：主动从其他正在下载的慢速分块窃取一半剩余区间。
                    if (_downloadOption.EnableWorkStealing &&
                        TryStealChunk(workerId, out var stolenTask, out var stealEvent) &&
                        stolenTask != null)
                    {
                        if (stealEvent != null)
                        {
                            _logger.LogDebug(
                                "Worker #{ThiefWorkerId} stole {StolenBytes} bytes from Worker #{VictimWorkerId} (Chunk #{VictimChunkIndex} -> Chunk #{StolenChunkIndex}).",
                                stealEvent.ThiefWorkerId,
                                stealEvent.StolenBytes,
                                stealEvent.VictimWorkerId,
                                stealEvent.VictimChunkIndex,
                                stealEvent.StolenChunkIndex);
                            WorkStolen?.Invoke(this, stealEvent);
                        }

                        await ProcessChunkTaskAsync(workerId, stolenTask, buffer, schedulerToken).ConfigureAwait(false);
                        continue;
                    }

                    if (channelReader.Completion.IsCompleted)
                    {
                        break;
                    }

                    // 3. No queued work and no stealable chunks: suspend with zero CPU usage until signaled.
                    // 3. 暂时无待执行工单也无可窃取分块，零开销挂起等待新信号。
                    await workSignal.WaitAsync(schedulerToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (schedulerToken.IsCancellationRequested)
            {
                // Normal scheduler shutdown.
                // 调度器正常关闭。
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        private async Task ProcessChunkTaskAsync(int workerId, DownloadChunkTask task, byte[] buffer, CancellationToken schedulerToken)
        {
            if (schedulerToken.IsCancellationRequested)
            {
                task.JobTracker?.CancelChunk(task.Chunk);
                task.Completion?.TrySetCanceled(schedulerToken);
                return;
            }

            if (task.CancellationToken.IsCancellationRequested)
            {
                task.JobTracker?.CancelChunk(task.Chunk);
                task.Completion?.TrySetCanceled(task.CancellationToken);
                return;
            }

            if (task.Chunk.IsCompleted)
            {
                task.JobTracker?.CompleteChunk(task.Chunk);
                task.Completion?.TrySetResult();
                return;
            }

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(schedulerToken, task.CancellationToken);

            Interlocked.Increment(ref _activeWorkers);
            task.JobTracker?.RegisterActiveChunk(task.Chunk, workerId);
            if (_downloadOption.EnableWorkStealing && task.Chunk.GetRemainingBytesSnapshot() >= _effectiveMinStealChunkSize * 2)
            {
                // Wake sleeping idle workers so they can help split and download this large chunk.
                // 唤醒可能正在休眠的空闲 Worker 来协助分担大块。
                NotifyWorkAvailable();
            }

            try
            {
                await ExecuteDownloadAsync(task, buffer, linkedCts.Token).ConfigureAwait(false);
                task.JobTracker?.CompleteChunk(task.Chunk);
                task.Completion?.TrySetResult();
            }
            catch (OperationCanceledException) when (linkedCts.IsCancellationRequested)
            {
                var canceledToken = task.CancellationToken.IsCancellationRequested
                    ? task.CancellationToken
                    : schedulerToken;
                task.JobTracker?.CancelChunk(task.Chunk);
                task.Completion?.TrySetCanceled(canceledToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Worker #{WorkerId} failed on Chunk #{ChunkIndex}.", workerId, task.Chunk.Index);
                if (task.JobTracker != null)
                {
                    task.JobTracker.FailChunk(task.Chunk, ex);
                }
                else
                {
                    task.Chunk.MarkFailed(ex.Message);
                }

                task.Completion?.TrySetException(ex);
            }
            finally
            {
                Interlocked.Decrement(ref _activeWorkers);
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
                    _logger.LogWarning(
                        ex,
                        "Chunk #{ChunkIndex} transient failure, retrying in {DelaySeconds:F1}s (attempt {Attempt}/{MaxRetries}).",
                        task.Chunk.Index,
                        delay.TotalSeconds,
                        retryCount,
                        _downloadOption.MaxConsecutiveRetries);
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        private async Task ExecuteSingleAttemptAsync(DownloadChunkTask task, byte[] buffer, CancellationToken cancellationToken)
        {
            if (task.Chunk.GetRemainingBytesSnapshot() <= 0)
            {
                return;
            }

            long requestedStart = task.Chunk.CurrentOffset;
            long requestedEnd = task.Chunk.EndByte;

            using var request = new HttpRequestMessage(HttpMethod.Get, task.Url);
            request.Headers.Range = new RangeHeaderValue(requestedStart, requestedEnd);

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

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                long remaining = task.Chunk.GetRemainingBytesSnapshot();
                if (remaining <= 0)
                {
                    // Chunk completed (including when its trailing range was stolen and shrunk to the current offset).
                    // 当前分块已完成（含尾部被其他 Worker 窃取后提前收缩到当前位置的情况）。
                    break;
                }

                int toRead = (int)Math.Min(buffer.Length, remaining);
                int bytesRead = await networkStream.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);

                if (bytesRead == 0)
                {
                    if (task.Chunk.GetRemainingBytesSnapshot() <= 0)
                    {
                        break;
                    }

                    throw new IOException(
                        $"Stream ended prematurely for chunk #{task.Chunk.Index}: downloaded {task.Chunk.DownloadedBytes}/{task.Chunk.TotalBytes} bytes.");
                }

                // Clamp write length against live remaining bytes to guarantee we never overwrite a stolen range.
                // 再次按实时剩余字节数钳制写入长度，确保绝不越界覆盖被窃取区间。
                long remainingBeforeWrite = task.Chunk.GetRemainingBytesSnapshot();
                int bytesToWrite = (int)Math.Min(bytesRead, remainingBeforeWrite);
                if (bytesToWrite <= 0)
                {
                    break;
                }

                await RandomAccess.WriteAsync(task.FileHandle, buffer.AsMemory(0, bytesToWrite), task.Chunk.CurrentOffset, cancellationToken).ConfigureAwait(false);
                task.Chunk.AdvanceProgress(bytesToWrite);
            }
        }

        public async ValueTask DisposeAsync()
        {
            _channel.Writer.Complete();
            await _cancellationTokenSource.CancelAsync().ConfigureAwait(false);
            NotifyWorkAvailable();
            await Task.WhenAll(_workers).ConfigureAwait(false);

            while (_channel.Reader.TryRead(out var pending))
            {
                pending.JobTracker?.CancelChunk(pending.Chunk);
                pending.Completion?.TrySetCanceled(_cancellationTokenSource.Token);
            }

            _cancellationTokenSource.Dispose();
        }
    }
}