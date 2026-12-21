using System.Net;
using DarkDownloader.Core.Downloads;
using DarkDownloader.Core.Networking;
using Xunit;

namespace DarkDownloader.Core.Tests;

public sealed class DownloadEngineCancellationTests
{
    private sealed class AllowList : ISourceApproval
    {
        public bool Contains(string normalizedHost) =>
            string.Equals(normalizedHost, "media.example", StringComparison.Ordinal);
    }

    private sealed class BlockingReadStream : Stream
    {
        private readonly TaskCompletionSource _readStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task ReadStarted => _readStarted.Task;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _readStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class BlockingTransport(BlockingReadStream stream) : IOutboundTransport
    {
        public Task<OutboundResponse> SendAsync(
            OutboundRequest request,
            NetworkRoutePolicy route,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyDictionary<string, IReadOnlyList<string>> headers =
                new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Content-Length"] = new[] { "128" },
                    ["Content-Disposition"] = new[] { "attachment; filename=cancelled.bin" }
                };
            return Task.FromResult(new OutboundResponse(
                HttpStatusCode.OK, request.Source.Uri, headers, stream));
        }
    }

    private sealed class WaitingTransport : IOutboundTransport
    {
        private readonly TaskCompletionSource _sendStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task SendStarted => _sendStarted.Task;

        public async Task<OutboundResponse> SendAsync(
            OutboundRequest request,
            NetworkRoutePolicy route,
            CancellationToken cancellationToken = default)
        {
            _sendStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("Unreachable after cancellation.");
        }
    }

    private sealed class PartialThenBlockingReadStream : Stream
    {
        private int _reads;
        private readonly TaskCompletionSource _blockedRead =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task BlockedRead => _blockedRead.Task;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _reads) == 1)
            {
                new byte[] { 1, 2, 3 }.AsMemory().CopyTo(buffer);
                return 3;
            }

            _blockedRead.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class PartialThenBlockingTransport(PartialThenBlockingReadStream stream) : IOutboundTransport
    {
        public Task<OutboundResponse> SendAsync(
            OutboundRequest request,
            NetworkRoutePolicy route,
            CancellationToken cancellationToken = default)
        {
            IReadOnlyDictionary<string, IReadOnlyList<string>> headers =
                new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Content-Length"] = new[] { "128" },
                    ["ETag"] = new[] { "\"revision-1\"" },
                    ["Content-Disposition"] = new[] { "attachment; filename=checkpointed.bin" }
                };
            return Task.FromResult(new OutboundResponse(
                HttpStatusCode.OK, request.Source.Uri, headers, stream));
        }
    }

    [Fact]
    public async Task CancellationAfterCheckpointPreservesCommittedBytesForInSessionResume()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-tests", Guid.NewGuid().ToString("N"));
        var partialRoot = Path.Combine(Path.GetTempPath(), "darkdl-tests-state", Guid.NewGuid().ToString("N"));
        var queue = new DownloadQueue();
        var approvals = new AllowList();
        var request = queue.Submit("https://media.example/file");
        queue.Approve(request.Id, approvals);
        var stream = new PartialThenBlockingReadStream();
        var partialStore = new PartialDownloadStore(partialRoot);
        var engine = new DownloadEngine(
            queue, approvals, new PartialThenBlockingTransport(stream), NetworkRoutePolicy.Direct(),
            new SafeDownloadWriter(root), maximumBytes: 1024, partialStore: partialStore);

        try
        {
            using var cancellation = new CancellationTokenSource();
            var download = engine.DownloadAsync(request.Id, cancellation.Token);
            await stream.BlockedRead.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);

            var partial = await partialStore.LoadAsync(request.Id);
            Assert.NotNull(partial);
            Assert.Equal(3, partial.BytesReceived);
            Assert.Equal(new byte[] { 1, 2, 3 },
                await File.ReadAllBytesAsync(partialStore.GetPartialPath(request.Id)));
            Assert.Equal(DownloadStatus.Cancelled, queue.Get(request.Id).Status);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            if (Directory.Exists(partialRoot)) Directory.Delete(partialRoot, recursive: true);
        }
    }

    [Fact]
    public async Task PausingAfterCheckpointPreservesPausedStateAndAllowsValidatedResume()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-tests", Guid.NewGuid().ToString("N"));
        var partialRoot = Path.Combine(Path.GetTempPath(), "darkdl-tests-state", Guid.NewGuid().ToString("N"));
        var queue = new DownloadQueue();
        var approvals = new AllowList();
        var request = queue.Submit("https://media.example/file");
        queue.Approve(request.Id, approvals);
        var stream = new PartialThenBlockingReadStream();
        var partialStore = new PartialDownloadStore(partialRoot);
        var firstEngine = new DownloadEngine(
            queue, approvals, new PartialThenBlockingTransport(stream), NetworkRoutePolicy.Direct(),
            new SafeDownloadWriter(root), maximumBytes: 1024, partialStore: partialStore);

        try
        {
            using var cancellation = new CancellationTokenSource();
            var download = firstEngine.DownloadAsync(request.Id, cancellation.Token);
            await stream.BlockedRead.WaitAsync(TimeSpan.FromSeconds(5));

            queue.Pause(request.Id);
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);

            Assert.Equal(DownloadStatus.Paused, queue.Get(request.Id).Status);
            var partial = await partialStore.LoadAsync(request.Id);
            Assert.NotNull(partial);
            Assert.Equal(3, partial.BytesReceived);

            IReadOnlyDictionary<string, IReadOnlyList<string>> headers =
                new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Content-Range"] = new[] { "bytes 3-5/128" },
                    ["Content-Length"] = new[] { "3" },
                    ["ETag"] = new[] { "\"revision-1\"" }
                };
            var response = new OutboundResponse(HttpStatusCode.PartialContent, request.Source, headers,
                new MemoryStream(new byte[] { 4, 5, 6 }));
            var resumeEngine = new DownloadEngine(
                queue, approvals, new SingleResponseTransport(response), NetworkRoutePolicy.Direct(),
                new SafeDownloadWriter(root), maximumBytes: 1024, partialStore: partialStore);

            var stored = await resumeEngine.ResumeAsync(request.Id, partialStore);

            Assert.Equal(DownloadStatus.Completed, queue.Get(request.Id).Status);
            Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6 }, await File.ReadAllBytesAsync(stored.FullPath));
            Assert.Null(await partialStore.LoadAsync(request.Id));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            if (Directory.Exists(partialRoot)) Directory.Delete(partialRoot, recursive: true);
        }
    }

    private sealed class SingleResponseTransport(OutboundResponse response) : IOutboundTransport
    {
        public Task<OutboundResponse> SendAsync(
            OutboundRequest request,
            NetworkRoutePolicy route,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(response);
        }
    }

    [Fact]
    public async Task CancellationWhileConnectingMarksRequestCancelledWithoutCreatingFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-tests", Guid.NewGuid().ToString("N"));
        var queue = new DownloadQueue();
        var approvals = new AllowList();
        var request = queue.Submit("https://media.example/file");
        queue.Approve(request.Id, approvals);
        var transport = new WaitingTransport();
        var engine = new DownloadEngine(
            queue, approvals, transport, NetworkRoutePolicy.Direct(),
            new SafeDownloadWriter(root), maximumBytes: 1024);

        try
        {
            using var cancellation = new CancellationTokenSource();
            var download = engine.DownloadAsync(request.Id, cancellation.Token);

            await transport.SendStarted.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(DownloadStatus.Connecting, queue.Get(request.Id).Status);

            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);
            Assert.Equal(DownloadStatus.Cancelled, queue.Get(request.Id).Status);
            Assert.True(Directory.Exists(root));
            Assert.Empty(Directory.EnumerateFiles(root));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CancellationDuringBodyReadMarksRequestCancelledAndRemovesTemporaryFile()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-tests", Guid.NewGuid().ToString("N"));
        var queue = new DownloadQueue();
        var approvals = new AllowList();
        var request = queue.Submit("https://media.example/file");
        queue.Approve(request.Id, approvals);
        var stream = new BlockingReadStream();
        var engine = new DownloadEngine(
            queue, approvals, new BlockingTransport(stream), NetworkRoutePolicy.Direct(),
            new SafeDownloadWriter(root), maximumBytes: 1024);

        try
        {
            using var cancellation = new CancellationTokenSource();
            var download = engine.DownloadAsync(request.Id, cancellation.Token);

            await stream.ReadStarted.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(DownloadStatus.Downloading, queue.Get(request.Id).Status);

            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => download);
            Assert.Equal(DownloadStatus.Cancelled, queue.Get(request.Id).Status);
            Assert.Empty(Directory.EnumerateFiles(root));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
