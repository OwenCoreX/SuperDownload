using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32.SafeHandles;
using SuperDownload.Core.Chunking;
using SuperDownload.Core.Models;

namespace SuperDownload.Core.Engine
{
    public partial class WorkerPoolScheduler
    {
        /// <summary>
        /// Single-stream fallback download for servers that do not support Range requests or omit Content-Length.
        /// 单流降级下载：用于服务端不支持 Range 或无法确定 Content-Length 的场景。
        /// </summary>
        public async Task DownloadSingleStreamAsync(DownloadTask task, SafeFileHandle fileHandle,
            CancellationToken cancellationToken)
        {
            using var linkedCts =
                CancellationTokenSource.CreateLinkedTokenSource(_cancellationTokenSource.Token, cancellationToken);
            var ct = linkedCts.Token;

            byte[] buffer = ArrayPool<byte>.Shared.Rent(_bufferSize);
            Interlocked.Increment(ref _activeWorkers);
            if (_workerMetrics.Length > 0)
            {
                Volatile.Write(ref _workerMetrics[0].IsWorking, 1);
            }

            long workStartTimestamp = Stopwatch.GetTimestamp();
            bool forceHttp11 = false;
            try
            {
                for (int retryCount = 1; ; retryCount++)
                {
                    try
                    {
                        await WaitForRateLimitCooldownAsync(ct).ConfigureAwait(false);

                        task.ResetSingleStreamProgress();
                        if (_workerMetrics.Length > 0)
                        {
                            Interlocked.Exchange(ref _workerMetrics[0].DownloadedBytes, 0);
                        }

                        RandomAccess.SetLength(fileHandle, 0);

                        using var request = new HttpRequestMessage(HttpMethod.Get, task.Url);
                        request.Headers.AcceptEncoding.ParseAdd("identity");
                        if (forceHttp11)
                        {
                            request.Version = HttpVersion.Version11;
                            request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
                        }
                        else
                        {
                            request.Version = _httpClient.DefaultRequestVersion;
                            request.VersionPolicy = _httpClient.DefaultVersionPolicy;
                        }

                        using var response = await SendWithHeaderTimeoutAsync(request, ct).ConfigureAwait(false);
                        RetryPolicyHelper.ValidateSingleStreamResponse(response, task.MimeType);

                        if (task.ContentLength is not > 0 &&
                            response.Content.Headers.ContentLength is long contentLength and > 0)
                        {
                            task.ContentLength = contentLength;
                        }

                        await using var networkStream =
                            await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                        using var readTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

                        long offset = 0;
                        int bytesRead;
                        while ((bytesRead = await ReadWithIdleTimeoutAsync(
                                   networkStream,
                                   buffer.AsMemory(0, _bufferSize),
                                   readTimeoutCts,
                                   ct).ConfigureAwait(false)) > 0)
                        {
                            await _rateLimiter.ThrottleAsync(bytesRead, ct).ConfigureAwait(false);
                            long writeStart = Stopwatch.GetTimestamp();
                            await RandomAccess.WriteAsync(fileHandle, buffer.AsMemory(0, bytesRead), offset, ct)
                                .ConfigureAwait(false);
                            _diagnostics.ObserveDiskWriteLatency(Stopwatch.GetElapsedTime(writeStart)
                                .TotalMilliseconds);
                            offset += bytesRead;
                            task.ReportSingleStreamProgress(bytesRead);
                            if (_workerMetrics.Length > 0)
                            {
                                Interlocked.Add(ref _workerMetrics[0].DownloadedBytes, bytesRead);
                            }
                        }

                        if (task.ContentLength is long expectedLength and > 0 && offset < expectedLength)
                        {
                            throw new IOException(
                                $"Single-stream download ended prematurely: received {offset}/{expectedLength} bytes.");
                        }

                        if (task.ContentLength is not > 0)
                        {
                            task.ContentLength = offset;
                        }

                        if (_workerMetrics.Length > 0)
                        {
                            Interlocked.Increment(ref _workerMetrics[0].CompletedChunks);
                        }

                        return;
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested &&
                                               retryCount <= _runtimeMaxConsecutiveRetries &&
                                               RetryPolicyHelper.ShouldRetryOnTransient(ex))
                    {
                        TimeSpan? retryAfter = RetryPolicyHelper.GetRetryAfterHint(ex);
                        int? statusCode = TryExtractStatusCode(ex);
                        bool isRateLimited = ex is RateLimitedException || RetryPolicyHelper.IsHttp2EnhanceYourCalm(ex);
                        if (isRateLimited)
                        {
                            NotifyRateLimited(retryAfter);
                        }
                        else if (statusCode is 503 or (>= 600 and <= 699))
                        {
                            NotifyServerOverloaded(retryAfter);
                        }

                        bool downgradedToHttp11 = false;
                        if (!forceHttp11 && RetryPolicyHelper.ShouldFallbackToHttp11(ex))
                        {
                            forceHttp11 = true;
                            downgradedToHttp11 = true;
                            _logger.LogDebug(
                                ex,
                                "Single-stream download for task {TaskId} encountered HTTP/2+ protocol error; downgrading retries to HTTP/1.1.",
                                task.Id);
                        }

                        TimeSpan delay = RetryPolicyHelper.CalculateDelay(retryCount, _downloadOption, retryAfter, maxRetryDelayOverride: _runtimeMaxRetryDelay);
                        var retryKind = isRateLimited
                            ? DiagnosticKind.RateLimited
                            : (downgradedToHttp11 ? DiagnosticKind.Http11Fallback : DiagnosticKind.ChunkRetry);
                        _diagnostics.Report(
                            DiagnosticSeverity.Warning,
                            retryKind,
                            $"Single-stream retry {retryCount}/{_runtimeMaxConsecutiveRetries} in {delay.TotalSeconds:F1}s: {ex.Message}",
                            ex,
                            TryExtractStatusCode(ex));
                        _logger.LogDebug(
                            ex,
                            "Single-stream retry detail for task {TaskId} (attempt {Attempt}/{MaxRetries}).",
                            task.Id,
                            retryCount,
                            _runtimeMaxConsecutiveRetries);
                        await Task.Delay(delay, ct).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                if (_workerMetrics.Length > 0)
                {
                    Volatile.Write(ref _workerMetrics[0].IsWorking, 0);
                    Interlocked.Add(ref _workerMetrics[0].ActiveStopwatchTicks,
                        Stopwatch.GetTimestamp() - workStartTimestamp);
                }

                Interlocked.Decrement(ref _activeWorkers);
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        private bool HasCandidateWork(ChannelReader<DownloadChunkTask> channelReader)
        {
            if (channelReader.TryPeek(out _))
            {
                return true;
            }

            if (_runtimeEnableWorkStealing &&
                ActiveWorkers < Math.Min(EffectiveMaxWorkers, _maxWorkStealConcurrency))
            {
                foreach (var job in _activeJobs.Values)
                {
                    var (chunkIdx, remaining) = job.GetSlowestActiveChunkSnapshot();
                    if (chunkIdx.HasValue && remaining >= _effectiveMinStealChunkSize * 2)
                    {
                        return true;
                    }
                }
            }

            if (_runtimeEnableHedgedRequests && HasHedgeableStraggler())
            {
                return true;
            }

            return false;
        }

        private bool TryReserveWorkerSlot(out Task slotSignal)
        {
            lock (_throttleLock)
            {
                if (_activeWorkerSlots < _effectiveMaxWorkers)
                {
                    _activeWorkerSlots++;
                    slotSignal = Task.CompletedTask;
                    return true;
                }

                slotSignal = _slotSignal.Task;
                return false;
            }
        }

        private void ReleaseWorkerSlot()
        {
            TaskCompletionSource toRelease;
            lock (_throttleLock)
            {
                if (_activeWorkerSlots > 0)
                {
                    _activeWorkerSlots--;
                }

                toRelease = _slotSignal;
                _slotSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            toRelease.TrySetResult();
        }

        private async Task WorkLoopAsync(int workerId, ChannelReader<DownloadChunkTask> channelReader,
            CancellationToken schedulerToken)
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent(_bufferSize);

            try
            {
                while (!schedulerToken.IsCancellationRequested)
                {
                    // Capture the current signal version before checking predicates to prevent lost wakeups.
                    // 先捕获信号版本，避免检查队列/窃取与挂起等待之间出现 lost wakeup。
                    Task workSignal = GetWorkSignalTask();

                    if (!HasCandidateWork(channelReader))
                    {
                        if (channelReader.Completion.IsCompleted)
                        {
                            break;
                        }

                        await workSignal.WaitAsync(schedulerToken).ConfigureAwait(false);
                        continue;
                    }

                    // Enforce effective concurrency cap before dequeuing/stealing/hedging so excess workers stay parked after AIMD pullback.
                    // 在出队、窃取或对冲前严格执行有效并发上限，确保主动回退后多余 Worker 立即休眠回收。
                    if (!TryReserveWorkerSlot(out Task slotSignal))
                    {
                        if (channelReader.Completion.IsCompleted)
                        {
                            break;
                        }

                        await slotSignal.WaitAsync(schedulerToken).ConfigureAwait(false);
                        continue;
                    }

                    try
                    {
                        // 1. Prioritize consuming queued work items from the Channel.
                        // 1. 优先消费 Channel 中待执行的工单。
                        if (channelReader.TryRead(out var task))
                        {
                            await ProcessChunkTaskAsync(workerId, task, buffer, schedulerToken).ConfigureAwait(false);
                            continue;
                        }

                        // 2. Never stay idle when the queue is empty: steal half of an active slow chunk.
                        // 2. 队列为空时绝不空转：主动从其他正在下载的慢速分块窃取一半剩余区间。
                        if (_runtimeEnableWorkStealing &&
                            TryStealChunk(workerId, out var stolenTask, out var stealEvent) &&
                            stolenTask != null)
                        {
                            if (stealEvent != null)
                            {
                                Interlocked.Increment(ref _workerMetrics[workerId - 1].StolenTaskCount);
                                Interlocked.Add(ref _workerMetrics[workerId - 1].StolenBytes, stealEvent.StolenBytes);

                                _logger.LogDebug(
                                    "Worker #{ThiefWorkerId} stole {StolenBytes} bytes from Worker #{VictimWorkerId} (Chunk #{VictimChunkIndex} -> Chunk #{StolenChunkIndex}).",
                                    stealEvent.ThiefWorkerId,
                                    stealEvent.StolenBytes,
                                    stealEvent.VictimWorkerId,
                                    stealEvent.VictimChunkIndex,
                                    stealEvent.StolenChunkIndex);
                                WorkStolen?.Invoke(this, stealEvent);
                            }

                            await ProcessChunkTaskAsync(workerId, stolenTask, buffer, schedulerToken)
                                .ConfigureAwait(false);
                            continue;
                        }

                        // 3. Endgame hedged backup requests: race slow tail straggler chunks on a fresh connection.
                        // 3. 收尾阶段对冲备份请求：在全新连接上竞速慢速尾块以消除长尾卡顿。
                        if (_runtimeEnableHedgedRequests &&
                            TryAcquireHedgedWork(workerId, out var hedgedWork) &&
                            hedgedWork != null)
                        {
                            await ExecuteHedgedRequestAsync(workerId, hedgedWork, buffer, schedulerToken)
                                .ConfigureAwait(false);
                            continue;
                        }
                    }
                    finally
                    {
                        ReleaseWorkerSlot();
                    }

                    if (channelReader.Completion.IsCompleted)
                    {
                        break;
                    }

                    // 4. No queued work, no stealable chunks, and no hedgeable stragglers: suspend with zero CPU usage until signaled.
                    // 4. 暂时无待执行工单、无可窃取分块也无可对冲尾块，零开销挂起等待新信号。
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

        private async Task ProcessChunkTaskAsync(int workerId, DownloadChunkTask task, byte[] buffer,
            CancellationToken schedulerToken)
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

            Interlocked.Increment(ref _activeWorkers);
            Volatile.Write(ref _workerMetrics[workerId - 1].IsWorking, 1);
            long workStartTimestamp = Stopwatch.GetTimestamp();
            CancellationToken raceToken = task.JobTracker != null
                ? task.JobTracker.RegisterActiveChunk(task.Chunk, workerId)
                : CancellationToken.None;
            using var linkedCts = raceToken.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(schedulerToken, task.CancellationToken, raceToken)
                : CancellationTokenSource.CreateLinkedTokenSource(schedulerToken, task.CancellationToken);

            if (_runtimeEnableWorkStealing &&
                ActiveWorkers < Math.Min(EffectiveMaxWorkers, _maxWorkStealConcurrency) &&
                task.Chunk.GetRemainingBytesSnapshot() >= _effectiveMinStealChunkSize * 2)
            {
                // Wake sleeping idle workers so they can help split and download this large chunk.
                // 唤醒可能正在休眠的空闲 Worker 来协助分担大块。
                NotifyWorkAvailable();
            }

            try
            {
                await ExecuteDownloadAsync(workerId, task, buffer, linkedCts.Token).ConfigureAwait(false);
                bool originalWon = task.JobTracker?.TryClaimOriginalCompletion(task.Chunk) ?? true;
                if (originalWon)
                {
                    Interlocked.Increment(ref _workerMetrics[workerId - 1].CompletedChunks);
                }

                task.JobTracker?.CompleteChunk(task.Chunk);
                task.Completion?.TrySetResult();
            }
            catch (OperationCanceledException) when (task.Chunk.IsCompleted)
            {
                // A hedged backup racer already completed this chunk and canceled RaceCts.
                // 对冲备份竞速 Worker 已抢先完成该分块并取消了 RaceCts，按正常完成收尾。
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
                if (ex is not RangeNotSupportedException)
                {
                    _diagnostics.Report(
                        DiagnosticSeverity.Error,
                        ClassifyChunkFailureKind(ex),
                        $"Chunk #{task.Chunk.Index} failed: {ex.Message}",
                        ex,
                        TryExtractStatusCode(ex),
                        task.Chunk.Index);
                }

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
                Volatile.Write(ref _workerMetrics[workerId - 1].IsWorking, 0);
                Interlocked.Add(ref _workerMetrics[workerId - 1].ActiveStopwatchTicks,
                    Stopwatch.GetTimestamp() - workStartTimestamp);
                Interlocked.Decrement(ref _activeWorkers);
            }
        }

        private async Task ExecuteDownloadAsync(int workerId, DownloadChunkTask task, byte[] buffer,
            CancellationToken cancellationToken)
        {
            bool forceHttp11 = false;
            string? excludeUrl = null;
            int stragglerEvictions = 0;
            int lowSpeedReconnects = 0;

            for (int retryCount = 1; ;)
            {
                await WaitForRateLimitCooldownAsync(cancellationToken).ConfigureAwait(false);
                await AcquireTransferSlotAsync(cancellationToken).ConfigureAwait(false);
                bool slotHeld = true;
                string? lastAttemptUrl = null;
                WorkerMetricSlot slot = _workerMetrics[workerId - 1];
                using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                slot.BeginAttempt(task.Chunk.Index, task.Chunk.GetRemainingBytesSnapshot(), attemptCts);

                try
                {
                    await ExecuteSingleAttemptAsync(
                        workerId,
                        task,
                        buffer,
                        forceHttp11,
                        excludeUrl,
                        allowLowSpeedAbort: lowSpeedReconnects < MaxLowSpeedReconnectsPerChunk,
                        url => lastAttemptUrl = url,
                        attemptCts.Token).ConfigureAwait(false);
                    NotifyChunkSuccess();
                    return;
                }
                catch (ChunkLowSpeedException lowSpeedEx) when (!cancellationToken.IsCancellationRequested)
                {
                    RecordStrategyFault(null, lowSpeedEx, isLowSpeedReconnect: true);
                    excludeUrl = lastAttemptUrl;
                    lowSpeedReconnects++;
                    // Soft low-speed reconnect: do not deplete the hard retry budget. Once the soft cap is reached,
                    // the next attempt runs with allowLowSpeedAbort=false and degrades gracefully to finish downloading.
                    TimeSpan cooldown = TimeSpan.FromSeconds(1.5 + lowSpeedReconnects + Random.Shared.NextDouble() * 1.0);
                    _diagnostics.Report(
                        DiagnosticSeverity.Warning,
                        DiagnosticKind.ChunkRetry,
                        $"Chunk #{task.Chunk.Index} low-speed reconnect {lowSpeedReconnects}/{MaxLowSpeedReconnectsPerChunk} in {cooldown.TotalSeconds:F1}s: {lowSpeedEx.Message}",
                        lowSpeedEx,
                        chunkIndex: task.Chunk.Index);
                    _logger.LogDebug(
                        lowSpeedEx,
                        "Chunk #{ChunkIndex} soft low-speed reconnect ({Attempt}/{MaxAttempts}); degrading to persistent download after cap.",
                        task.Chunk.Index,
                        lowSpeedReconnects,
                        MaxLowSpeedReconnectsPerChunk);

                    ReleaseTransferSlot();
                    slotHeld = false;
                    await Task.Delay(cooldown, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested &&
                                                         slot.ConsumeEvictionRequest())
                {
                    excludeUrl = lastAttemptUrl;
                    stragglerEvictions++;
                    if (stragglerEvictions <= MaxStragglerEvictionsPerChunk)
                    {
                        // Soft eviction: reconnect promptly on a fresh socket/IP without counting as a hard retry
                        // or triggering AIMD concurrency pullback.
                        ReleaseTransferSlot();
                        slotHeld = false;
                        await Task.Delay(TimeSpan.FromMilliseconds(150 + Random.Shared.Next(0, 150)), cancellationToken)
                            .ConfigureAwait(false);
                        continue;
                    }

                    // Exceeded soft eviction cap for this chunk; stop evicting and treat as normal transient retry if allowed.
                    if (retryCount <= _runtimeMaxConsecutiveRetries)
                    {
                        retryCount++;
                        ReleaseTransferSlot();
                        slotHeld = false;
                        await Task.Delay(TimeSpan.FromMilliseconds(300), cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    throw;
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested &&
                                           retryCount <= _runtimeMaxConsecutiveRetries &&
                                           RetryPolicyHelper.ShouldRetryOnTransient(ex))
                {
                    excludeUrl = lastAttemptUrl;
                    task.Chunk.RetryCount = retryCount;
                    task.Chunk.LastErrorMessage = ex.Message;

                    TimeSpan? retryAfter = RetryPolicyHelper.GetRetryAfterHint(ex);
                    int? statusCode = TryExtractStatusCode(ex);
                    RecordStrategyFault(statusCode, ex, isLowSpeedReconnect: false);
                    bool isRateLimited = ex is RateLimitedException || RetryPolicyHelper.IsHttp2EnhanceYourCalm(ex);
                    if (isRateLimited)
                    {
                        NotifyRateLimited(retryAfter);
                    }
                    else if (statusCode is 503 or (>= 600 and <= 699))
                    {
                        NotifyServerOverloaded(retryAfter);
                    }

                    int burstCount = 0;
                    if (RetryPolicyHelper.IsConnectionResetOrAbort(ex))
                    {
                        burstCount = RecordConnectionResetAndMaybeThrottle();
                    }

                    bool downgradedToHttp11 = false;
                    bool shouldDowngradeOnBurst = !forceHttp11 &&
                                                  retryCount >= 2 &&
                                                  burstCount >= 4 &&
                                                  _diagnostics.LastHttpVersion is { Major: >= 2 };
                    if (!forceHttp11 && (RetryPolicyHelper.ShouldFallbackToHttp11(ex) || shouldDowngradeOnBurst))
                    {
                        forceHttp11 = true;
                        downgradedToHttp11 = true;
                        _logger.LogDebug(
                            ex,
                            "Chunk #{ChunkIndex} encountered HTTP/2+ protocol error or repeated connection resets; downgrading retries to HTTP/1.1.",
                            task.Chunk.Index);
                    }

                    TimeSpan delay =
                        RetryPolicyHelper.CalculateDelay(retryCount, _downloadOption, retryAfter, burstCount, _runtimeMaxRetryDelay);
                    var retryKind = isRateLimited
                        ? DiagnosticKind.RateLimited
                        : (downgradedToHttp11 ? DiagnosticKind.Http11Fallback : DiagnosticKind.ChunkRetry);
                    _diagnostics.Report(
                        DiagnosticSeverity.Warning,
                        retryKind,
                        $"Chunk #{task.Chunk.Index} retry {retryCount}/{_runtimeMaxConsecutiveRetries} in {delay.TotalSeconds:F1}s: {ex.Message}",
                        ex,
                        TryExtractStatusCode(ex),
                        task.Chunk.Index);
                    _logger.LogDebug(
                        ex,
                        "Chunk #{ChunkIndex} retry detail (attempt {Attempt}/{MaxRetries}).",
                        task.Chunk.Index,
                        retryCount,
                        _runtimeMaxConsecutiveRetries);

                    retryCount++;

                    // Release concurrency slot before waiting so other workers are not blocked during backoff.
                    // 在退避等待前释放并发槽位，避免等待期间占用有效并发名额。
                    ReleaseTransferSlot();
                    slotHeld = false;

                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    slot.EndAttempt();
                    if (slotHeld)
                    {
                        ReleaseTransferSlot();
                    }
                }
            }
        }

        private async Task ExecuteSingleAttemptAsync(
            int workerId,
            DownloadChunkTask task,
            byte[] buffer,
            bool forceHttp11,
            string? excludeUrl,
            bool allowLowSpeedAbort,
            Action<string>? onUrlSelected,
            CancellationToken cancellationToken)
        {
            if (task.Chunk.GetRemainingBytesSnapshot() <= 0)
            {
                return;
            }

            var mirrorManager = task.JobTracker?.MirrorManager;
            string requestUrl = mirrorManager != null
                ? mirrorManager.AcquireUrl(excludeUrl)
                : task.Url;
            onUrlSelected?.Invoke(requestUrl);
            task.JobTracker?.SetActiveChunkUrl(task.Chunk, requestUrl);

            long attemptStartTimestamp = Stopwatch.GetTimestamp();
            long attemptBytesRead = 0;
            bool attemptSucceeded = false;
            bool attemptRateLimited = false;

            try
            {
                long requestedStart = task.Chunk.CurrentOffset;
                long requestedEnd = task.Chunk.EndByte;

                using var request = new HttpRequestMessage(HttpMethod.Get, requestUrl);
                request.Headers.AcceptEncoding.ParseAdd("identity");
                request.Headers.Range = new RangeHeaderValue(requestedStart, requestedEnd);
                // In Auto mode, prefer independent HTTP/1.1 TCP pipes for multi-chunk ranged downloads so every worker
                // gets its own TCP congestion window, avoids HTTP/2 single-connection HoL blocking, and maximizes Multi-IP striping.
                // Auto 模式下多线程分块默认使用 HTTP/1.1 独立 TCP 管道，避免 HTTP/2 单连接队头阻塞并吃满多 IP 条带化。
                if (forceHttp11 || _downloadOption.HttpVersionMode == HttpVersionMode.Auto)
                {
                    request.Version = HttpVersion.Version11;
                    request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
                }
                else
                {
                    request.Version = _httpClient.DefaultRequestVersion;
                    request.VersionPolicy = _httpClient.DefaultVersionPolicy;
                }

                using var response = await SendWithHeaderTimeoutAsync(request, cancellationToken).ConfigureAwait(false);
                if (_reportedFirstResponses.TryAdd(task.Chunk.Index, 0))
                {
                    _diagnostics.ReportChunkFirstResponse(
                        task.Chunk.Index,
                        (int)response.StatusCode,
                        response.Content.Headers.ContentRange?.ToString(),
                        response.Version);
                }

                var parentTask = task.JobTracker?.Task;
                bool isPrimaryUrl = parentTask == null ||
                                    string.Equals(requestUrl, parentTask.Url, StringComparison.Ordinal);
                RetryPolicyHelper.ValidateChunkResponse(
                    response,
                    task.Chunk.Index,
                    requestedStart,
                    expectedEtag: isPrimaryUrl ? parentTask?.Etag : null,
                    expectedMimeType: parentTask?.MimeType,
                    expectedTotalLength: parentTask?.ContentLength,
                    expectedLastModifiedUtc: isPrimaryUrl && parentTask is { LastModified: var lm } && lm != default
                        ? lm
                        : null);

                await using var networkStream =
                    await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                using var readTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                TimeSpan chunkReadTimeout = GetEffectiveChunkReadTimeout();
                TimeSpan lowSpeedGraceWindow = GetEffectiveLowSpeedGraceWindow(chunkReadTimeout);
                TimeSpan recentSpeedWindow = GetEffectiveRecentSpeedWindow();
                attemptStartTimestamp = Stopwatch.GetTimestamp();
                WorkerMetricSlot activeSlot = _workerMetrics[workerId - 1];
                Volatile.Write(ref activeSlot.ActiveHost,
                    Uri.TryCreate(requestUrl, UriKind.Absolute, out Uri? reqUri) ? reqUri.Host : null);
                Interlocked.Exchange(ref activeSlot.ActiveAttemptStartTimestamp, attemptStartTimestamp);
                Interlocked.Exchange(ref activeSlot.ActiveAttemptBytes, 0);
                Interlocked.Exchange(ref activeSlot.ActiveChunkRemainingBytes, task.Chunk.GetRemainingBytesSnapshot());
                long recentWindowStartTimestamp = attemptStartTimestamp;
                long recentWindowBytesRead = 0;

                // Adaptive large buffer (256 KiB for large chunks >= 8 MiB or high-speed links > 20 MB/s)
                // paired with Ping-Pong double buffering so network ReadAsync overlaps 100% with disk RandomAccess.WriteAsync.
                // 自适应大缓冲区（单块 >= 8 MiB 或高速任务 > 20 MB/s 时自动升至 256 KiB）配合 Ping-Pong 双缓冲实现网络读与磁盘写 100% 重叠。
                int effectiveReadBufferSize = _bufferSize;
                if (_bufferSize < AdaptiveLargeBufferSize &&
                    (task.Chunk.TotalBytes >= LargeChunkBufferThresholdBytes ||
                     Volatile.Read(ref _lastObservedAggregateBps) >= HighSpeedBufferThresholdBps))
                {
                    effectiveReadBufferSize = AdaptiveLargeBufferSize;
                }

                byte[]? rentedPrimary = effectiveReadBufferSize > _bufferSize
                    ? ArrayPool<byte>.Shared.Rent(effectiveReadBufferSize)
                    : null;
                byte[] rentedSecondary = ArrayPool<byte>.Shared.Rent(effectiveReadBufferSize);
                byte[] readBuf = rentedPrimary ?? buffer;
                byte[] writeBuf = rentedSecondary;

                ValueTask pendingWrite = ValueTask.CompletedTask;
                bool hasPendingWrite = false;
                long pendingWriteStart = 0;
                int pendingWriteBytes = 0;
                long nextWriteOffset = task.Chunk.CurrentOffset;

                try
                {
                    while (true)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        long liveRemaining = task.Chunk.GetRemainingBytesSnapshot() - pendingWriteBytes;
                        if (liveRemaining <= 0)
                        {
                            // Chunk completed (including when its trailing range was stolen and shrunk to the current offset).
                            // 当前分块已完成（含尾部被其他 Worker 窃取后提前收缩到当前位置的情况）。
                            break;
                        }

                        int toRead = (int)Math.Min(effectiveReadBufferSize, liveRemaining);
                        int bytesRead = await ReadWithIdleTimeoutAsync(
                            networkStream,
                            readBuf.AsMemory(0, toRead),
                            readTimeoutCts,
                            cancellationToken,
                            chunkReadTimeout).ConfigureAwait(false);

                        // Await previous overlapped disk write before swapping buffers or advancing chunk progress.
                        if (hasPendingWrite)
                        {
                            await pendingWrite.ConfigureAwait(false);
                            _diagnostics.ObserveDiskWriteLatency(Stopwatch.GetElapsedTime(pendingWriteStart)
                                .TotalMilliseconds);
                            task.Chunk.AdvanceProgress(pendingWriteBytes);
                            hasPendingWrite = false;
                            pendingWriteBytes = 0;
                        }

                        if (bytesRead == 0)
                        {
                            if (task.Chunk.GetRemainingBytesSnapshot() <= 0)
                            {
                                break;
                            }

                            throw new EndOfStreamException(
                                $"Stream ended prematurely for chunk #{task.Chunk.Index}: downloaded {task.Chunk.DownloadedBytes}/{task.Chunk.TotalBytes} bytes.");
                        }

                        await _rateLimiter.ThrottleAsync(bytesRead, cancellationToken).ConfigureAwait(false);

                        // Clamp write length against live remaining bytes to guarantee we never overwrite a stolen range.
                        // 再次按实时剩余字节数钳制写入长度，确保绝不越界覆盖被窃取区间。
                        long remainingBeforeWrite = task.Chunk.GetRemainingBytesSnapshot();
                        int bytesToWrite = (int)Math.Min(bytesRead, remainingBeforeWrite);
                        if (bytesToWrite <= 0)
                        {
                            break;
                        }

                        // Swap Ping-Pong buffers and kick off overlapped asynchronous disk write immediately.
                        (readBuf, writeBuf) = (writeBuf, readBuf);
                        long writeOffset = nextWriteOffset;
                        nextWriteOffset += bytesToWrite;
                        pendingWriteStart = Stopwatch.GetTimestamp();
                        pendingWriteBytes = bytesToWrite;
                        pendingWrite = RandomAccess.WriteAsync(task.FileHandle, writeBuf.AsMemory(0, bytesToWrite),
                            writeOffset, cancellationToken);
                        hasPendingWrite = true;

                        Interlocked.Add(ref activeSlot.DownloadedBytes, bytesToWrite);
                        Interlocked.Add(ref activeSlot.ActiveAttemptBytes, bytesToWrite);
                        Interlocked.Exchange(ref activeSlot.ActiveChunkRemainingBytes,
                            Math.Max(0L, remainingBeforeWrite - bytesToWrite));
                        attemptBytesRead += bytesToWrite;
                        recentWindowBytesRead += bytesToWrite;

                        // RTT-aware & dynamic per-chunk sustained low-speed circuit breaker:
                        // scales threshold with pool fair-share throughput (min(configured, totalSpeed / activeWorkers * 0.2))
                        // so slow/high-RTT links are never falsely aborted while genuinely stalled edges still reconnect.
                        // RTT 与全局速率自适应单分块持续低速熔断器：按当前平均单块速率的 20% 动态调整阈值，
                        // 避免弱网高并发下误杀正常分块（用户主动限速或已达软重连上限降级续传时跳过）。
                        if (allowLowSpeedAbort &&
                            _runtimeMinChunkSpeedBps > 0 &&
                            _rateLimiter.RateLimitBytesPerSecond <= 0 &&
                            remainingBeforeWrite - bytesToWrite > 0)
                        {
                            long nowTs = Stopwatch.GetTimestamp();
                            TimeSpan attemptElapsed = Stopwatch.GetElapsedTime(attemptStartTimestamp, nowTs);
                            TimeSpan recentElapsed = Stopwatch.GetElapsedTime(recentWindowStartTimestamp, nowTs);

                            if (attemptElapsed >= lowSpeedGraceWindow && recentElapsed >= recentSpeedWindow)
                            {
                                double effectiveThresholdBps = GetEffectiveLowSpeedThresholdBps();
                                double attemptAvgSpeed = attemptBytesRead / attemptElapsed.TotalSeconds;
                                double recentAvgSpeed = recentWindowBytesRead / recentElapsed.TotalSeconds;
                                if (effectiveThresholdBps > 0 &&
                                    attemptAvgSpeed < effectiveThresholdBps &&
                                    recentAvgSpeed < effectiveThresholdBps)
                                {
                                    throw new ChunkLowSpeedException(
                                        $"Chunk #{task.Chunk.Index} sustained low speed (avg {attemptAvgSpeed:F0} Byte/s, recent {recentAvgSpeed:F0} Byte/s < {effectiveThresholdBps:F0} Byte/s over {attemptElapsed.TotalSeconds:F1}s); reconnecting.");
                                }

                                recentWindowStartTimestamp = nowTs;
                                recentWindowBytesRead = 0;
                            }
                            else if (recentElapsed >= recentSpeedWindow)
                            {
                                recentWindowStartTimestamp = nowTs;
                                recentWindowBytesRead = 0;
                            }
                        }
                    }

                    if (hasPendingWrite)
                    {
                        await pendingWrite.ConfigureAwait(false);
                        _diagnostics.ObserveDiskWriteLatency(Stopwatch.GetElapsedTime(pendingWriteStart)
                            .TotalMilliseconds);
                        task.Chunk.AdvanceProgress(pendingWriteBytes);
                        hasPendingWrite = false;
                        pendingWriteBytes = 0;
                    }
                }
                finally
                {
                    if (hasPendingWrite)
                    {
                        try
                        {
                            await pendingWrite.ConfigureAwait(false);
                            task.Chunk.AdvanceProgress(pendingWriteBytes);
                        }
                        catch
                        {
                            // Ensure the in-flight RandomAccess.WriteAsync finishes before returning buffers to ArrayPool.
                        }
                    }

                    ArrayPool<byte>.Shared.Return(rentedSecondary);
                    if (rentedPrimary != null)
                    {
                        ArrayPool<byte>.Shared.Return(rentedPrimary);
                    }
                }

                attemptSucceeded = true;
            }
            catch (Exception ex)
            {
                attemptRateLimited = ex is RateLimitedException || RetryPolicyHelper.IsHttp2EnhanceYourCalm(ex);
                throw;
            }
            finally
            {
                if (mirrorManager != null)
                {
                    bool treatAsSuccess = attemptSucceeded || cancellationToken.IsCancellationRequested;
                    mirrorManager.ReleaseUrl(
                        requestUrl,
                        attemptBytesRead,
                        Stopwatch.GetElapsedTime(attemptStartTimestamp),
                        succeeded: treatAsSuccess,
                        isRateLimited: attemptRateLimited);
                }
            }
        }

        private async Task ExecuteHedgedRequestAsync(
            int workerId,
            HedgedChunkWork hedgedWork,
            byte[] buffer,
            CancellationToken schedulerToken)
        {
            CancellationToken raceToken = hedgedWork.Entry.RaceToken;
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(schedulerToken, raceToken);
            var ct = linkedCts.Token;

            Interlocked.Increment(ref _activeWorkers);
            Volatile.Write(ref _workerMetrics[workerId - 1].IsWorking, 1);
            long workStartTimestamp = Stopwatch.GetTimestamp();
            bool slotHeld = false;
            var mirrorManager = hedgedWork.JobTracker.MirrorManager;
            string? leasedUrl = null;
            long leaseStartTimestamp = 0;
            long hedgedBytesRead = 0;
            bool hedgedSucceeded = false;
            bool hedgedRateLimited = false;

            try
            {
                long expectedLength = hedgedWork.EndByte - hedgedWork.StartOffset + 1;
                if (expectedLength <= 0 || hedgedWork.Chunk.IsCompleted || ct.IsCancellationRequested)
                {
                    return;
                }

                await WaitForRateLimitCooldownAsync(ct).ConfigureAwait(false);
                await AcquireTransferSlotAsync(ct).ConfigureAwait(false);
                slotHeld = true;

                if (hedgedWork.Chunk.IsCompleted || ct.IsCancellationRequested)
                {
                    return;
                }

                string requestUrl;
                if (mirrorManager != null)
                {
                    string? excludePrimaryUrl = Volatile.Read(ref hedgedWork.Entry.CurrentUrl) ?? hedgedWork.Url;
                    requestUrl = mirrorManager.AcquireUrl(excludePrimaryUrl);
                    leasedUrl = requestUrl;
                    leaseStartTimestamp = Stopwatch.GetTimestamp();
                }
                else
                {
                    requestUrl = hedgedWork.Url;
                }

                bool useHttp11ForHedge = _downloadOption.HttpVersionMode == HttpVersionMode.Auto;
                using var request = new HttpRequestMessage(HttpMethod.Get, requestUrl)
                {
                    Version = useHttp11ForHedge ? HttpVersion.Version11 : _httpClient.DefaultRequestVersion,
                    VersionPolicy = useHttp11ForHedge
                        ? HttpVersionPolicy.RequestVersionExact
                        : _httpClient.DefaultVersionPolicy
                };
                request.Headers.AcceptEncoding.ParseAdd("identity");
                request.Headers.Range = new RangeHeaderValue(hedgedWork.StartOffset, hedgedWork.EndByte);

                using var response = await SendWithHeaderTimeoutAsync(request, ct).ConfigureAwait(false);

                var parentTask = hedgedWork.JobTracker.Task;
                bool isPrimaryUrl = string.Equals(requestUrl, parentTask.Url, StringComparison.Ordinal);
                RetryPolicyHelper.ValidateChunkResponse(
                    response,
                    hedgedWork.Chunk.Index,
                    hedgedWork.StartOffset,
                    expectedEtag: isPrimaryUrl ? parentTask.Etag : null,
                    expectedMimeType: parentTask.MimeType,
                    expectedTotalLength: parentTask.ContentLength,
                    expectedLastModifiedUtc: isPrimaryUrl && parentTask.LastModified != default
                        ? parentTask.LastModified
                        : null);

                await using var networkStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var readTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                TimeSpan chunkReadTimeout = GetEffectiveChunkReadTimeout();

                using var memoryStream = new MemoryStream((int)Math.Min(expectedLength, int.MaxValue));
                while (memoryStream.Length < expectedLength)
                {
                    ct.ThrowIfCancellationRequested();
                    if (hedgedWork.Chunk.IsCompleted)
                    {
                        return;
                    }

                    int toRead = (int)Math.Min(buffer.Length, expectedLength - memoryStream.Length);
                    int bytesRead = await ReadWithIdleTimeoutAsync(
                        networkStream,
                        buffer.AsMemory(0, toRead),
                        readTimeoutCts,
                        ct,
                        chunkReadTimeout).ConfigureAwait(false);

                    if (bytesRead == 0)
                    {
                        break;
                    }

                    hedgedBytesRead += bytesRead;
                    await _rateLimiter.ThrottleAsync(bytesRead, ct).ConfigureAwait(false);
                    memoryStream.Write(buffer, 0, bytesRead);
                }

                if (memoryStream.Length < expectedLength || hedgedWork.Chunk.IsCompleted || ct.IsCancellationRequested)
                {
                    return;
                }

                hedgedSucceeded = true;

                ReadOnlyMemory<byte> payload = memoryStream.TryGetBuffer(out ArraySegment<byte> segment)
                    ? segment.AsMemory(0, (int)expectedLength)
                    : memoryStream.ToArray().AsMemory(0, (int)expectedLength);

                long writeStart = Stopwatch.GetTimestamp();
                await RandomAccess.WriteAsync(hedgedWork.FileHandle, payload, hedgedWork.StartOffset, ct)
                    .ConfigureAwait(false);
                _diagnostics.ObserveDiskWriteLatency(Stopwatch.GetElapsedTime(writeStart).TotalMilliseconds);

                if (hedgedWork.JobTracker.TryCompleteByHedge(hedgedWork))
                {
                    TimeSpan elapsed = Stopwatch.GetElapsedTime(workStartTimestamp);
                    Interlocked.Add(ref _workerMetrics[workerId - 1].DownloadedBytes, expectedLength);
                    Interlocked.Increment(ref _workerMetrics[workerId - 1].CompletedChunks);
                    Interlocked.Increment(ref _workerMetrics[workerId - 1].StolenTaskCount);
                    Interlocked.Add(ref _workerMetrics[workerId - 1].StolenBytes, expectedLength);

                    _logger.LogInformation(
                        "Hedged request won: Worker #{WinnerWorkerId} beat Worker #{OriginalWorkerId} on Chunk #{ChunkIndex} ({BytesDownloaded} bytes in {ElapsedMs:F0} ms).",
                        workerId,
                        hedgedWork.OriginalWorkerId,
                        hedgedWork.Chunk.Index,
                        expectedLength,
                        elapsed.TotalMilliseconds);

                    _diagnostics.Report(
                        DiagnosticSeverity.Info,
                        DiagnosticKind.HedgedRaceWon,
                        $"Hedged request won: Worker #{workerId} beat Worker #{hedgedWork.OriginalWorkerId} on Chunk #{hedgedWork.Chunk.Index} ({expectedLength} bytes in {elapsed.TotalMilliseconds:F0} ms).",
                        chunkIndex: hedgedWork.Chunk.Index);

                    Interlocked.Increment(ref _hedgeWonCount);

                    HedgedRequestWon?.Invoke(
                        this,
                        new HedgedRequestEventArgs(
                            WinnerWorkerId: workerId,
                            OriginalWorkerId: hedgedWork.OriginalWorkerId,
                            ChunkIndex: hedgedWork.Chunk.Index,
                            BytesDownloaded: expectedLength,
                            Elapsed: elapsed));
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested || hedgedWork.Chunk.IsCompleted)
            {
                // Original worker or another hedged racer already won, or the download was canceled.
                // 原 Worker 或其他对冲竞速 Worker 已率先完成，或任务已取消，静默退出。
            }
            catch (ObjectDisposedException) when (ct.IsCancellationRequested || hedgedWork.Chunk.IsCompleted)
            {
                // File handle or CTS disposed after chunk/job already completed.
                // 分块或任务完成后句柄已释放，静默退出。
            }
            catch (Exception ex)
            {
                hedgedRateLimited = ex is RateLimitedException || RetryPolicyHelper.IsHttp2EnhanceYourCalm(ex);
                // Hedged requests are speculative backups and must never fail the download task.
                // 对冲请求属于投机备份，失败时绝不导致主任务报错。
                _logger.LogDebug(
                    ex,
                    "Hedged request attempt by Worker #{WorkerId} on Chunk #{ChunkIndex} did not complete.",
                    workerId,
                    hedgedWork.Chunk.Index);
            }
            finally
            {
                if (leasedUrl != null && mirrorManager != null)
                {
                    mirrorManager.ReleaseUrl(
                        leasedUrl,
                        hedgedBytesRead,
                        Stopwatch.GetElapsedTime(leaseStartTimestamp),
                        succeeded: hedgedSucceeded || ct.IsCancellationRequested || hedgedWork.Chunk.IsCompleted,
                        isRateLimited: hedgedRateLimited);
                }

                if (slotHeld)
                {
                    ReleaseTransferSlot();
                }

                hedgedWork.JobTracker.ReleaseHedgeAttempt(hedgedWork);
                Volatile.Write(ref _workerMetrics[workerId - 1].IsWorking, 0);
                Interlocked.Add(ref _workerMetrics[workerId - 1].ActiveStopwatchTicks,
                    Stopwatch.GetTimestamp() - workStartTimestamp);
                Interlocked.Decrement(ref _activeHedgeWorkers);
                Interlocked.Decrement(ref _activeWorkers);
            }
        }

        private static int? TryExtractStatusCode(Exception ex) => ex switch
        {
            DownloadException dex when dex.StatusCode.HasValue => (int)dex.StatusCode.Value,
            HttpRequestException hre when hre.StatusCode.HasValue => (int)hre.StatusCode.Value,
            _ => null
        };

        private static DiagnosticKind ClassifyChunkFailureKind(Exception ex)
        {
            if (ex is PermissionDeniedException or InsufficientDiskSpaceException or UnauthorizedAccessException)
            {
                return DiagnosticKind.DiskOrPermission;
            }

            if (ex is DownloadException { Category: DownloadErrorCategory.TlsCertificateError } ||
                RetryPolicyHelper.IsTlsCertificateError(ex))
            {
                return DiagnosticKind.TlsError;
            }

            if (ex is DownloadException
                {
                    Category: DownloadErrorCategory.FatalClientError
                    or DownloadErrorCategory.ProtocolViolation
                    or DownloadErrorCategory.RedirectError
                    or DownloadErrorCategory.ResourceChanged
                })
            {
                return DiagnosticKind.FatalHttp;
            }

            return DiagnosticKind.ChunkFailed;
        }

        private sealed class ChunkLowSpeedException(string message) : TimeoutException(message);

        private sealed class WorkerMetricSlot
        {
            private readonly object _attemptLock = new();
            private CancellationTokenSource? _attemptCts;

            public long DownloadedBytes;
            public int CompletedChunks;
            public int StolenTaskCount;
            public long StolenBytes;
            public long ActiveStopwatchTicks;
            public int IsWorking;
            public long LastSampledBytes;
            public double RecentBps;
            public long ActiveAttemptStartTimestamp;
            public long ActiveAttemptBytes;
            public long ActiveChunkRemainingBytes;
            public int ActiveAttemptChunkIndex = -1;
            public string? ActiveHost;
            public int ConsecutiveSlowTicks;
            private int _evictionRequested;

            public void BeginAttempt(int chunkIndex, long remainingBytes, CancellationTokenSource attemptCts)
            {
                lock (_attemptLock)
                {
                    _attemptCts = attemptCts;
                    Interlocked.Exchange(ref _evictionRequested, 0);
                    Volatile.Write(ref ConsecutiveSlowTicks, 0);
                    Volatile.Write(ref ActiveAttemptChunkIndex, chunkIndex);
                    Interlocked.Exchange(ref ActiveAttemptStartTimestamp, 0);
                    Interlocked.Exchange(ref ActiveAttemptBytes, 0);
                    Interlocked.Exchange(ref ActiveChunkRemainingBytes, remainingBytes);
                }
            }

            public void EndAttempt()
            {
                lock (_attemptLock)
                {
                    _attemptCts = null;
                    Volatile.Write(ref ActiveAttemptChunkIndex, -1);
                    Volatile.Write(ref ActiveHost, null);
                    Interlocked.Exchange(ref ActiveAttemptStartTimestamp, 0);
                    Interlocked.Exchange(ref ActiveAttemptBytes, 0);
                    Interlocked.Exchange(ref ActiveChunkRemainingBytes, 0);
                    Volatile.Write(ref ConsecutiveSlowTicks, 0);
                }
            }

            public bool TryRequestEviction(out int chunkIndex)
            {
                CancellationTokenSource? cts;
                lock (_attemptLock)
                {
                    chunkIndex = ActiveAttemptChunkIndex;
                    cts = _attemptCts;
                    if (cts == null || chunkIndex < 0 || Interlocked.CompareExchange(ref _evictionRequested, 1, 0) != 0)
                    {
                        return false;
                    }
                }

                try
                {
                    cts.Cancel();
                    return true;
                }
                catch (ObjectDisposedException)
                {
                    return false;
                }
            }

            public bool ConsumeEvictionRequest() => Interlocked.Exchange(ref _evictionRequested, 0) != 0;

            public void Reset()
            {
                EndAttempt();
                Interlocked.Exchange(ref DownloadedBytes, 0);
                Interlocked.Exchange(ref CompletedChunks, 0);
                Interlocked.Exchange(ref StolenTaskCount, 0);
                Interlocked.Exchange(ref StolenBytes, 0);
                Interlocked.Exchange(ref ActiveStopwatchTicks, 0);
                Volatile.Write(ref IsWorking, 0);
                LastSampledBytes = 0;
                RecentBps = 0;
                Interlocked.Exchange(ref _evictionRequested, 0);
            }
        }
    }
}