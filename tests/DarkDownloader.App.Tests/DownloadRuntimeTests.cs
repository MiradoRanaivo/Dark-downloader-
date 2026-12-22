using DarkDownloader.App;
using DarkDownloader.Core.Downloads;
using DarkDownloader.Core.Networking;
using Xunit;

namespace DarkDownloader.App.Tests;

public sealed class DownloadRuntimeTests
{
    private sealed class ApprovedSources : ISourceApproval
    {
        public bool Contains(string normalizedHost) => true;
    }

    [Fact]
    public async Task DisposeClosesPartialStoreBeforeRemovingItsSessionDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-runtime-sessions", Guid.NewGuid().ToString("N"));
        var destination = Path.Combine(Path.GetTempPath(), "darkdl-runtime-downloads", Guid.NewGuid().ToString("N"));
        var runtime = DownloadRuntime.CreateDirect(new DownloadQueue(), new ApprovedSources(), destination, 1024, root);
        var sessionPath = Path.GetDirectoryName(runtime.PartialStore.GetPartialPath(Guid.NewGuid()))!;
        var id = Guid.NewGuid();

        try
        {
            await runtime.PartialStore.CreateAsync(id, "media.example", "archive.bin", 6,
                new ResumeValidator("ETag", "\"revision-1\""));
            Assert.True(File.Exists(runtime.PartialStore.GetPartialPath(id)));
            Assert.True(Directory.Exists(sessionPath));

            runtime.Dispose();

            Assert.False(Directory.Exists(sessionPath));
        }
        finally
        {
            runtime.Dispose();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            if (Directory.Exists(destination)) Directory.Delete(destination, recursive: true);
        }
    }

    [Fact]
    public void FailedRuntimeConstructionReleasesSessionDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-runtime-sessions", Guid.NewGuid().ToString("N"));
        var destination = Path.Combine(Path.GetTempPath(), "darkdl-runtime-downloads", Guid.NewGuid().ToString("N"));
        try
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => DownloadRuntime.CreateDirect(
                new DownloadQueue(), new ApprovedSources(), destination, 0, root));
            Assert.Empty(Directory.EnumerateDirectories(root));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            if (Directory.Exists(destination)) Directory.Delete(destination, recursive: true);
        }
    }
}
