using System.Net;
using System.Text;
using DarkDownloader.Core.Downloads;
using DarkDownloader.Core.Networking;
using DarkDownloader.Core.Security;
using Xunit;

namespace DarkDownloader.Core.Tests;

public sealed class DownloadEngineTests
{
    private sealed class AllowList(params string[] hosts) : ISourceApproval
    {
        private readonly HashSet<string> _hosts = hosts.ToHashSet(StringComparer.Ordinal);
        public bool Contains(string normalizedHost) => _hosts.Contains(normalizedHost);
    }

    private sealed class FakeTransport(params OutboundResponse[] responses) : IOutboundTransport
    {
        private readonly Queue<OutboundResponse> _responses = new(responses);
        public int Calls { get; private set; }

        public Task<OutboundResponse> SendAsync(OutboundRequest request, NetworkRoutePolicy route,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            if (_responses.Count == 0) throw new InvalidOperationException("No fake response remains.");
            return Task.FromResult(_responses.Dequeue());
        }
    }

    private sealed class FailsAfterFirstReadStream(byte[] firstRead) : Stream
    {
        private bool _read;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_read) throw new IOException("Simulated interrupted response.");
            _read = true;
            firstRead.AsMemory().CopyTo(buffer);
            return ValueTask.FromResult(firstRead.Length);
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class InterruptedTransport(Uri uri) : IOutboundTransport
    {
        public Task<OutboundResponse> SendAsync(OutboundRequest request, NetworkRoutePolicy route,
            CancellationToken cancellationToken = default)
        {
            IReadOnlyDictionary<string, IReadOnlyList<string>> headers =
                new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Content-Length"] = new[] { "6" },
                    ["ETag"] = new[] { "\"revision-1\"" },
                    ["Content-Disposition"] = new[] { "attachment; filename=archive.bin" }
                };
            return Task.FromResult(new OutboundResponse(HttpStatusCode.OK, uri, headers,
                new FailsAfterFirstReadStream(new byte[] { 1, 2, 3 })));
        }
    }

    private static OutboundResponse Response(HttpStatusCode status, Uri uri, string body,
        params (string Name, string Value)[] headers)
    {
        var map = headers.ToDictionary(x => x.Name,
            x => (IReadOnlyList<string>)new[] { x.Value }, StringComparer.OrdinalIgnoreCase);
        return new OutboundResponse(status, uri, map,
            new MemoryStream(Encoding.UTF8.GetBytes(body)));
    }

    [Fact]
    public async Task DownloadsApprovedResponseIntoSafeStorage()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-engine", Guid.NewGuid().ToString("N"));
        try
        {
            var queue = new DownloadQueue();
            var request = queue.Submit("https://media.example/files/clip.bin");
            var allow = new AllowList("media.example");
            queue.Approve(request.Id, allow);
            var transport = new FakeTransport(Response(HttpStatusCode.OK, request.Source, "payload",
                ("Content-Length", "7")));
            var engine = new DownloadEngine(queue, allow, transport, NetworkRoutePolicy.TorStrict(TorProviderMode.External),
                new SafeDownloadWriter(root), 100);

            var stored = await engine.DownloadAsync(request.Id);

            Assert.Equal("clip.bin", stored.FileName);
            Assert.Equal("payload", await File.ReadAllTextAsync(stored.FullPath));
            Assert.Equal(DownloadStatus.Completed, queue.Get(request.Id).Status);
            Assert.Equal(1, transport.Calls);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task RechecksApprovalForRedirectAndRefusesUnapprovedHost()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-engine", Guid.NewGuid().ToString("N"));
        try
        {
            var queue = new DownloadQueue();
            var request = queue.Submit("https://media.example/start");
            var allow = new AllowList("media.example");
            queue.Approve(request.Id, allow);
            var transport = new FakeTransport(Response(HttpStatusCode.Found, request.Source, "",
                ("Location", "https://other.example/file")));
            var engine = new DownloadEngine(queue, allow, transport, NetworkRoutePolicy.TorStrict(TorProviderMode.External),
                new SafeDownloadWriter(root), 100);

            await Assert.ThrowsAsync<InvalidOperationException>(() => engine.DownloadAsync(request.Id));
            Assert.Equal(DownloadStatus.Failed, queue.Get(request.Id).Status);
            Assert.Equal(1, transport.Calls);
            Assert.Empty(Directory.EnumerateFiles(root));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task RejectsOversizedContentLengthBeforeWriting()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-engine", Guid.NewGuid().ToString("N"));
        try
        {
            var queue = new DownloadQueue();
            var request = queue.Submit("https://media.example/file.bin");
            var allow = new AllowList("media.example");
            queue.Approve(request.Id, allow);
            var transport = new FakeTransport(Response(HttpStatusCode.OK, request.Source, "too large",
                ("Content-Length", "9")));
            var engine = new DownloadEngine(queue, allow, transport, NetworkRoutePolicy.TorStrict(TorProviderMode.External),
                new SafeDownloadWriter(root), 8);

            await Assert.ThrowsAsync<InvalidDataException>(() => engine.DownloadAsync(request.Id));
            Assert.Equal(DownloadStatus.Failed, queue.Get(request.Id).Status);
            Assert.Empty(Directory.EnumerateFiles(root));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task FreshDownloadAutomaticallyCheckpointsAndCanResumeAfterInterruption()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-resume", Guid.NewGuid().ToString("N"));
        var partialRoot = Path.Combine(Path.GetTempPath(), "darkdl-resume-state", Guid.NewGuid().ToString("N"));
        try
        {
            var queue = new DownloadQueue();
            var request = queue.Submit("https://media.example/files/archive.bin");
            var allow = new AllowList("media.example");
            queue.Approve(request.Id, allow);
            var partialStore = new PartialDownloadStore(partialRoot);
            var engine = new DownloadEngine(queue, allow, new InterruptedTransport(request.Source),
                NetworkRoutePolicy.Direct(), new SafeDownloadWriter(root), 100, partialStore: partialStore);

            await Assert.ThrowsAsync<IOException>(() => engine.DownloadAsync(request.Id));

            var partial = await partialStore.LoadAsync(request.Id);
            Assert.NotNull(partial);
            Assert.Equal(3, partial.BytesReceived);
            Assert.Equal(DownloadStatus.Failed, queue.Get(request.Id).Status);

            var resumeTransport = new FakeTransport(Response(HttpStatusCode.PartialContent, request.Source, "def",
                ("Content-Range", "bytes 3-5/6"),
                ("Content-Length", "3"),
                ("ETag", "\"revision-1\"")));
            var resumeEngine = new DownloadEngine(queue, allow, resumeTransport,
                NetworkRoutePolicy.Direct(), new SafeDownloadWriter(root), 100, partialStore: partialStore);

            var stored = await resumeEngine.ResumeAsync(request.Id, partialStore);

            Assert.Equal(new byte[] { 1, 2, 3, 100, 101, 102 }, await File.ReadAllBytesAsync(stored.FullPath));
            Assert.Equal(DownloadStatus.Completed, queue.Get(request.Id).Status);
            Assert.Null(await partialStore.LoadAsync(request.Id));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
            if (Directory.Exists(partialRoot)) Directory.Delete(partialRoot, true);
        }
    }

    [Fact]
    public async Task ResumesValidatedPartialAndPublishesCompletedFile()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-resume", Guid.NewGuid().ToString("N"));
        var partialRoot = Path.Combine(Path.GetTempPath(), "darkdl-resume-state", Guid.NewGuid().ToString("N"));
        try
        {
            var queue = new DownloadQueue();
            var request = queue.Submit("https://media.example/files/archive.bin");
            var allow = new AllowList("media.example");
            queue.Approve(request.Id, allow);

            var partialStore = new PartialDownloadStore(partialRoot);
            var validator = new ResumeValidator("ETag", "\"revision-1\"");
            var state = await partialStore.CreateAsync(
                request.Id, "media.example", "archive.bin", 6, validator);
            state = await partialStore.AppendValidatedAsync(
                state, new ValidatedContentRange(0, 2, 6),
                new MemoryStream(Encoding.UTF8.GetBytes("abc")), 100);

            var transport = new FakeTransport(Response(HttpStatusCode.PartialContent, request.Source, "def",
                ("Content-Range", "bytes 3-5/6"),
                ("Content-Length", "3"),
                ("ETag", "\"revision-1\"")));
            var engine = new DownloadEngine(queue, allow, transport,
                NetworkRoutePolicy.TorStrict(TorProviderMode.External),
                new SafeDownloadWriter(root), 100);

            var stored = await engine.ResumeAsync(request.Id, partialStore);

            Assert.Equal("abcdef", await File.ReadAllTextAsync(stored.FullPath));
            Assert.Equal(6, stored.BytesWritten);
            Assert.Equal(DownloadStatus.Completed, queue.Get(request.Id).Status);
            Assert.Null(await partialStore.LoadAsync(request.Id));
            Assert.Equal(1, transport.Calls);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
            if (Directory.Exists(partialRoot)) Directory.Delete(partialRoot, true);
        }
    }

    [Fact]
    public async Task RetriesPublicationWhenPartialAlreadyContainsAllBytes()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-resume", Guid.NewGuid().ToString("N"));
        var partialRoot = Path.Combine(Path.GetTempPath(), "darkdl-resume-state", Guid.NewGuid().ToString("N"));
        try
        {
            var queue = new DownloadQueue();
            var request = queue.Submit("https://media.example/files/archive.bin");
            var allow = new AllowList("media.example");
            queue.Approve(request.Id, allow);

            var partialStore = new PartialDownloadStore(partialRoot);
            var state = await partialStore.CreateAsync(request.Id, "media.example", "archive.bin", 6,
                new ResumeValidator("ETag", "\"revision-1\""));
            await partialStore.AppendValidatedAsync(state, new ValidatedContentRange(0, 5, 6),
                new MemoryStream(Encoding.UTF8.GetBytes("abcdef")), 100);

            var transport = new FakeTransport();
            var engine = new DownloadEngine(queue, allow, transport,
                NetworkRoutePolicy.TorStrict(TorProviderMode.External),
                new SafeDownloadWriter(root), 100);

            var stored = await engine.ResumeAsync(request.Id, partialStore);

            Assert.Equal("abcdef", await File.ReadAllTextAsync(stored.FullPath));
            Assert.Equal(6, stored.BytesWritten);
            Assert.Equal(DownloadStatus.Completed, queue.Get(request.Id).Status);
            Assert.Null(await partialStore.LoadAsync(request.Id));
            Assert.Equal(0, transport.Calls);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
            if (Directory.Exists(partialRoot)) Directory.Delete(partialRoot, true);
        }
    }

    [Fact]
    public async Task ResumeRejectsChangedValidatorWithoutAppendingBytes()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-resume", Guid.NewGuid().ToString("N"));
        var partialRoot = Path.Combine(Path.GetTempPath(), "darkdl-resume-state", Guid.NewGuid().ToString("N"));
        try
        {
            var queue = new DownloadQueue();
            var request = queue.Submit("https://media.example/files/archive.bin");
            var allow = new AllowList("media.example");
            queue.Approve(request.Id, allow);
            var partialStore = new PartialDownloadStore(partialRoot);
            var state = await partialStore.CreateAsync(request.Id, "media.example", "archive.bin", 6,
                new ResumeValidator("ETag", "\"revision-1\""));
            await partialStore.AppendValidatedAsync(state, new ValidatedContentRange(0, 2, 6),
                new MemoryStream(Encoding.UTF8.GetBytes("abc")), 100);

            var transport = new FakeTransport(Response(HttpStatusCode.PartialContent, request.Source, "def",
                ("Content-Range", "bytes 3-5/6"), ("ETag", "\"revision-2\"")));
            var engine = new DownloadEngine(queue, allow, transport,
                NetworkRoutePolicy.TorStrict(TorProviderMode.External),
                new SafeDownloadWriter(root), 100);

            await Assert.ThrowsAsync<InvalidDataException>(() => engine.ResumeAsync(request.Id, partialStore));

            Assert.False(partialStore.HasPartial(request.Id));
            Assert.Equal(DownloadStatus.Failed, queue.Get(request.Id).Status);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
            if (Directory.Exists(partialRoot)) Directory.Delete(partialRoot, true);
        }
    }


    [Fact]
    public async Task RetriesTransientServiceUnavailableResponseAndHonorsRetryAfter()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-engine", Guid.NewGuid().ToString("N"));
        try
        {
            var queue = new DownloadQueue();
            var request = queue.Submit("https://media.example/files/retry.bin");
            var allow = new AllowList("media.example");
            queue.Approve(request.Id, allow);
            var transport = new FakeTransport(
                Response(HttpStatusCode.ServiceUnavailable, request.Source, "",
                    ("Retry-After", "0")),
                Response(HttpStatusCode.OK, request.Source, "ok", ("Content-Length", "2")));
            var engine = new DownloadEngine(queue, allow, transport, NetworkRoutePolicy.Direct(),
                new SafeDownloadWriter(root), 100);

            var stored = await engine.DownloadAsync(request.Id);

            Assert.Equal("ok", await File.ReadAllTextAsync(stored.FullPath));
            Assert.Equal(2, transport.Calls);
            Assert.Equal(DownloadStatus.Completed, queue.Get(request.Id).Status);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task AllowsThreeRetriesAfterInitialTransientFailure()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-engine", Guid.NewGuid().ToString("N"));
        try
        {
            var queue = new DownloadQueue();
            var request = queue.Submit("https://media.example/files/retry-limit.bin");
            var allow = new AllowList("media.example");
            queue.Approve(request.Id, allow);
            var transport = new FakeTransport(
                Response(HttpStatusCode.ServiceUnavailable, request.Source, "", ("Retry-After", "0")),
                Response(HttpStatusCode.ServiceUnavailable, request.Source, "", ("Retry-After", "0")),
                Response(HttpStatusCode.ServiceUnavailable, request.Source, "", ("Retry-After", "0")),
                Response(HttpStatusCode.OK, request.Source, "ok", ("Content-Length", "2")));
            var engine = new DownloadEngine(queue, allow, transport, NetworkRoutePolicy.Direct(),
                new SafeDownloadWriter(root), 100);

            var stored = await engine.DownloadAsync(request.Id);

            Assert.Equal("ok", await File.ReadAllTextAsync(stored.FullPath));
            Assert.Equal(4, transport.Calls);
            Assert.Equal(DownloadStatus.Completed, queue.Get(request.Id).Status);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task DoesNotRetryPermanentClientError()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-engine", Guid.NewGuid().ToString("N"));
        try
        {
            var queue = new DownloadQueue();
            var request = queue.Submit("https://media.example/files/missing.bin");
            var allow = new AllowList("media.example");
            queue.Approve(request.Id, allow);
            var transport = new FakeTransport(
                Response(HttpStatusCode.NotFound, request.Source, ""),
                Response(HttpStatusCode.OK, request.Source, "must-not-be-used"));
            var engine = new DownloadEngine(queue, allow, transport, NetworkRoutePolicy.Direct(),
                new SafeDownloadWriter(root), 100);

            await Assert.ThrowsAsync<HttpRequestException>(() => engine.DownloadAsync(request.Id));

            Assert.Equal(1, transport.Calls);
            Assert.Equal(DownloadStatus.Failed, queue.Get(request.Id).Status);
            Assert.Empty(Directory.EnumerateFiles(root));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

}
