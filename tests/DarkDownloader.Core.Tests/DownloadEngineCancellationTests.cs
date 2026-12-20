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
