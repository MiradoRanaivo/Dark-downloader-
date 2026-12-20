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

            Assert.Equal("abc", Encoding.UTF8.GetString(await File.ReadAllBytesAsync(partialStore.GetPartialPath(request.Id))));
            Assert.Equal(DownloadStatus.Failed, queue.Get(request.Id).Status);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
            if (Directory.Exists(partialRoot)) Directory.Delete(partialRoot, true);
        }
    }

}
