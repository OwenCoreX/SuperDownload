using System.Buffers;
using System.Net.Http.Headers;
using System.Threading.Channels;
using SuperDownload.Core.Chunking;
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

        private async Task WorkLoopAsync(ChannelReader<DownloadChunkTask> channelReader, CancellationToken cancellationToken)
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent(_downloadOption.BufferSize);

            try
            {
                while (await channelReader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    while (channelReader.TryRead(out var task))
                    {
                        if (task.Chunk.IsCompleted || cancellationToken.IsCancellationRequested)
                            continue;

                        await ExecuteDownloadAsync(task, buffer, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException)
            {

            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        private async Task ExecuteDownloadAsync(DownloadChunkTask task , byte[] buffer, CancellationToken cancellationToken)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, task.Url);
                request.Headers.Range = new RangeHeaderValue(task.Chunk.CurrentOffset, task.Chunk.EndByte);
                
                using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);

                using var networkStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                
                int bytesRead;
                while ((bytesRead = await networkStream.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await RandomAccess.WriteAsync(task.FileHandle, buffer.AsMemory(0, bytesRead),
                        task.Chunk.CurrentOffset,cancellationToken).ConfigureAwait(false);
                    
                    task.Chunk.AdvanceProgress(bytesRead);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Worker] Chunk exception: {ex.Message}");
            }
        }

        public async ValueTask DisposeAsync()
        {
            _channel.Writer.Complete();
            _cancellationTokenSource.Cancel();
            await Task.WhenAll(_workers).ConfigureAwait(false);
            _cancellationTokenSource.Dispose();
        }
    }
}