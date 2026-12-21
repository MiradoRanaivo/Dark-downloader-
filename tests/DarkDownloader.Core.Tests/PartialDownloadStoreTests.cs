using DarkDownloader.Core.Downloads;
using DarkDownloader.Core.Networking;
using Xunit;

namespace DarkDownloader.Core.Tests;

public sealed class PartialDownloadStoreTests
{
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
            if (_read) throw new IOException("Simulated interrupted network stream.");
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
    [Fact]
    public async Task CreatesPartialAndMetadataFilesWithOwnerOnlyPermissionsOnLinux()
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = Path.Combine(Path.GetTempPath(), "darkdl-partial", Guid.NewGuid().ToString("N"));
        var id = Guid.NewGuid();
        try
        {
            var store = new PartialDownloadStore(root);
            await store.CreateAsync(id, "media.example", "archive.bin", 6,
                new ResumeValidator("ETag", "\"revision-1\""));
            var expected = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            Assert.Equal(expected, File.GetUnixFileMode(store.GetPartialPath(id)));
            Assert.Equal(expected, File.GetUnixFileMode(store.GetMetadataPath(id)));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(root));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task RejectsSymbolicLinkForPartialData()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), "darkdl-partial", Guid.NewGuid().ToString("N"));
        var target = Path.Combine(Path.GetTempPath(), "darkdl-target-" + Guid.NewGuid().ToString("N"));
        var id = Guid.NewGuid();
        try
        {
            var store = new PartialDownloadStore(root);
            await store.CreateAsync(id, "media.example", "archive.bin", 6,
                new ResumeValidator("ETag", "\"revision-1\""));
            File.Delete(store.GetPartialPath(id));
            await File.WriteAllBytesAsync(target, Array.Empty<byte>());
            File.CreateSymbolicLink(store.GetPartialPath(id), target);
            await Assert.ThrowsAsync<System.Security.SecurityException>(() => store.LoadAsync(id));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
            if (File.Exists(target)) File.Delete(target);
        }
    }

    [Fact]
    public async Task PersistsOnlyMinimalMetadataAndAppendsValidatedBytes()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-partial", Guid.NewGuid().ToString("N"));
        var id = Guid.NewGuid();
        try
        {
            var store = new PartialDownloadStore(root);
            var state = await store.CreateAsync(id, "media.example", "archive.bin", 6,
                new ResumeValidator("ETag", "\"revision-1\""));

            var range = new ValidatedContentRange(0, 2, 6);
            state = await store.AppendValidatedAsync(state, range,
                new MemoryStream(new byte[] { 1, 2, 3 }), 100);

            var loaded = await store.LoadAsync(id);
            Assert.NotNull(loaded);
            Assert.Equal(3, loaded.BytesReceived);
            Assert.Equal("media.example", loaded.Host);
            Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(store.GetPartialPath(id)));

            var metadata = await File.ReadAllTextAsync(store.GetMetadataPath(id));
            Assert.DoesNotContain("https://", metadata, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("query-secret", metadata, StringComparison.Ordinal);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ValidatedAppendReportsProgressForEachReceivedChunk()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-partial", Guid.NewGuid().ToString("N"));
        var id = Guid.NewGuid();
        try
        {
            var store = new PartialDownloadStore(root);
            const int totalBytes = 160 * 1024;
            var state = await store.CreateAsync(id, "media.example", "archive.bin", totalBytes,
                new ResumeValidator("ETag", "\"revision-1\""));
            var reported = new List<DownloadProgress>();
            var progress = new InlineProgress<DownloadProgress>(reported.Add);

            state = await store.AppendValidatedAsync(state,
                new ValidatedContentRange(0, totalBytes - 1, totalBytes),
                new MemoryStream(new byte[totalBytes]), totalBytes, progress: progress);

            Assert.Equal(totalBytes, state.BytesReceived);
            Assert.True(reported.Count >= 2);
            Assert.Equal(totalBytes, reported[^1].BytesReceived);
            Assert.True(reported.Zip(reported.Skip(1), (left, right) =>
                right.BytesReceived > left.BytesReceived).All(isIncreasing => isIncreasing));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task RejectsOverlongValidatedResponseBeforeCommittingFinalChunk()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-partial", Guid.NewGuid().ToString("N"));
        var id = Guid.NewGuid();
        try
        {
            var store = new PartialDownloadStore(root);
            var state = await store.CreateAsync(id, "media.example", "archive.bin", 6,
                new ResumeValidator("ETag", "\"revision-1\""));
            state = await store.AppendValidatedAsync(state, new ValidatedContentRange(0, 2, 6),
                new MemoryStream(new byte[] { 1, 2, 3 }), 100);

            await Assert.ThrowsAsync<InvalidDataException>(() => store.AppendValidatedAsync(
                state, new ValidatedContentRange(3, 5, 6),
                new MemoryStream(new byte[] { 4, 5, 6, 7 }), 100));

            var loaded = await store.LoadAsync(id);
            Assert.NotNull(loaded);
            Assert.Equal(3, loaded.BytesReceived);
            Assert.Equal(new byte[] { 1, 2, 3 },
                await File.ReadAllBytesAsync(store.GetPartialPath(id)));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task PreservesCheckpointedBytesFromShortValidatedResponse()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-partial", Guid.NewGuid().ToString("N"));
        var id = Guid.NewGuid();
        try
        {
            var store = new PartialDownloadStore(root);
            var state = await store.CreateAsync(id, "media.example", "archive.bin", 6,
                new ResumeValidator("ETag", "\"revision-1\""));
            state = await store.AppendValidatedAsync(state, new ValidatedContentRange(0, 2, 6),
                new MemoryStream(new byte[] { 1, 2, 3 }), 100);

            await Assert.ThrowsAsync<EndOfStreamException>(() => store.AppendValidatedAsync(
                state, new ValidatedContentRange(3, 5, 6), new MemoryStream(new byte[] { 4, 5 }), 100));

            Assert.Equal(5, new FileInfo(store.GetPartialPath(id)).Length);
            Assert.Equal(5, (await store.LoadAsync(id))!.BytesReceived);
            Assert.Equal(new byte[] { 1, 2, 3, 4, 5 },
                await File.ReadAllBytesAsync(store.GetPartialPath(id)));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task RejectsPartialFileWhoseLengthDoesNotMatchMetadata()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-partial", Guid.NewGuid().ToString("N"));
        var id = Guid.NewGuid();
        try
        {
            var store = new PartialDownloadStore(root);
            await store.CreateAsync(id, "media.example", "archive.bin", 6,
                new ResumeValidator("ETag", "\"revision-1\""));
            await File.WriteAllBytesAsync(store.GetPartialPath(id), new byte[] { 9 });

            await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync(id));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task StreamedAppendKeepsCommittedBytesWhenResponseIsInterrupted()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-partial", Guid.NewGuid().ToString("N"));
        var id = Guid.NewGuid();
        try
        {
            var store = new PartialDownloadStore(root);
            var state = await store.CreateAsync(id, "media.example", "archive.bin", 6,
                new ResumeValidator("ETag", "\"revision-1\""));

            await Assert.ThrowsAsync<IOException>(() => store.AppendStreamedAsync(
                state, new FailsAfterFirstReadStream(new byte[] { 1, 2, 3 }), 100));

            var loaded = await store.LoadAsync(id);
            Assert.NotNull(loaded);
            Assert.Equal(3, loaded.BytesReceived);
            Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(store.GetPartialPath(id)));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task DeleteRemovesPartialAndMetadata()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-partial", Guid.NewGuid().ToString("N"));
        var id = Guid.NewGuid();
        try
        {
            var store = new PartialDownloadStore(root);
            await store.CreateAsync(id, "media.example", "archive.bin", 6,
                new ResumeValidator("ETag", "\"revision-1\""));
            store.Delete(id);
            Assert.False(File.Exists(store.GetPartialPath(id)));
            Assert.False(File.Exists(store.GetMetadataPath(id)));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task DeleteRemovesPartialPathReplacedByDirectorySymbolicLinkWithoutTouchingTarget()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), "darkdl-partial", Guid.NewGuid().ToString("N"));
        var target = Path.Combine(Path.GetTempPath(), "darkdl-partial-target-" + Guid.NewGuid().ToString("N"));
        var id = Guid.NewGuid();
        Directory.CreateDirectory(target);
        var targetData = Path.Combine(target, "keep.txt");
        await File.WriteAllTextAsync(targetData, "outside partial store");

        try
        {
            var store = new PartialDownloadStore(root);
            await store.CreateAsync(id, "media.example", "archive.bin", 6,
                new ResumeValidator("ETag", "\"revision-1\""));
            var partialPath = store.GetPartialPath(id);
            File.Delete(partialPath);
            Directory.CreateSymbolicLink(partialPath, target);

            store.Delete(id);

            Assert.False(Directory.Exists(partialPath));
            Assert.False(File.Exists(partialPath));
            Assert.Equal("outside partial store", await File.ReadAllTextAsync(targetData));
        }
        finally
        {
            var partialPath = Path.Combine(root, $".darkdl-{id:N}.part");
            if (Directory.Exists(partialPath)) Directory.Delete(partialPath, recursive: false);
            if (Directory.Exists(root)) Directory.Delete(root, true);
            if (Directory.Exists(target)) Directory.Delete(target, true);
        }
    }

    [Fact]
    public async Task DeleteRemovesPartialFileSymbolicLinkWithoutDeletingItsTarget()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), "darkdl-partial", Guid.NewGuid().ToString("N"));
        var target = Path.Combine(Path.GetTempPath(), "darkdl-partial-target-" + Guid.NewGuid().ToString("N"));
        var id = Guid.NewGuid();
        await File.WriteAllTextAsync(target, "outside partial store");

        try
        {
            var store = new PartialDownloadStore(root);
            await store.CreateAsync(id, "media.example", "archive.bin", 6,
                new ResumeValidator("ETag", "\"revision-1\""));
            var partialPath = store.GetPartialPath(id);
            File.Delete(partialPath);
            File.CreateSymbolicLink(partialPath, target);

            store.Delete(id);

            Assert.False(File.Exists(partialPath));
            Assert.Equal("outside partial store", await File.ReadAllTextAsync(target));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
            if (File.Exists(target)) File.Delete(target);
        }
    }

    [Fact]
    public async Task ConcurrentAppendsUsingSameStateCannotBothCommit()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-partial", Guid.NewGuid().ToString("N"));
        var id = Guid.NewGuid();
        try
        {
            var store = new PartialDownloadStore(root);
            var state = await store.CreateAsync(id, "media.example", "archive.bin", 6,
                new ResumeValidator("ETag", "\"revision-1\""));
            var range = new ValidatedContentRange(0, 2, 6);

            var attempts = await Task.WhenAll(
                CaptureAppendAsync(store, state, range, new byte[] { 1, 2, 3 }),
                CaptureAppendAsync(store, state, range, new byte[] { 4, 5, 6 }));

            Assert.Single(attempts.Where(result => result is null));
            Assert.Single(attempts.Where(result => result is InvalidDataException));
            Assert.Equal(3, new FileInfo(store.GetPartialPath(id)).Length);
            Assert.Equal(3, (await store.LoadAsync(id))!.BytesReceived);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task RejectsMetadataWithMissingResumeValidator()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-partial", Guid.NewGuid().ToString("N"));
        var id = Guid.NewGuid();
        try
        {
            var store = new PartialDownloadStore(root);
            await store.CreateAsync(id, "media.example", "archive.bin", 6,
                new ResumeValidator("ETag", "\"revision-1\""));
            var invalidMetadata = """
                {"requestId":"REQUEST_ID","host":"media.example","fileName":"archive.bin","bytesReceived":0,"totalBytes":6,"validator":null,"updatedAt":"2026-12-20T00:00:00+00:00"}
                """.Replace("REQUEST_ID", id.ToString());
            await File.WriteAllTextAsync(store.GetMetadataPath(id), invalidMetadata);

            await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync(id));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public async Task LockWaitHonorsCancellationWhenAnotherOperationHoldsTheLock()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-partial", Guid.NewGuid().ToString("N"));
        var id = Guid.NewGuid();
        try
        {
            var store = new PartialDownloadStore(root);
            var lockPath = Path.Combine(root, $".darkdl-{id:N}.lock");
            await using var heldLock = new FileStream(lockPath, FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                store.LoadAsync(id, cancellation.Token));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private static async Task<Exception?> CaptureAppendAsync(
        PartialDownloadStore store,
        PartialDownloadState state,
        ValidatedContentRange range,
        byte[] bytes)
    {
        try
        {
            await store.AppendValidatedAsync(state, range, new MemoryStream(bytes), 100);
            return null;
        }
        catch (Exception exception) { return exception; }
    }

}
