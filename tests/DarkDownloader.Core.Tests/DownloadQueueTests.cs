using DarkDownloader.Core.Downloads;
using Xunit;

namespace DarkDownloader.Core.Tests;

public sealed class DownloadQueueTests
{
    private sealed class AllowList(params string[] hosts) : ISourceApproval
    {
        private readonly HashSet<string> _hosts = hosts.ToHashSet(StringComparer.Ordinal);
        public bool Contains(string normalizedHost) => _hosts.Contains(normalizedHost);
    }

    [Fact]
    public void RequiresApprovalAndRechecksSourceBeforeConnecting()
    {
        var queue = new DownloadQueue();
        var request = queue.Submit("https://media.example/video");
        Assert.Equal(DownloadStatus.Pending, request.Status);
        Assert.Throws<InvalidOperationException>(() => queue.Approve(request.Id, new AllowList()));
        request = queue.Approve(request.Id, new AllowList("media.example"));
        Assert.Equal(DownloadStatus.Approved, request.Status);
        Assert.Throws<InvalidOperationException>(() => queue.BeginDownload(request.Id, new AllowList()));
    }

    [Fact]
    public void TracksSuccessfulTransfer()
    {
        var queue = new DownloadQueue();
        var request = queue.Submit("https://media.example/video");
        request = queue.Approve(request.Id, new AllowList("media.example"));
        request = queue.BeginDownload(request.Id, new AllowList("media.example"));
        Assert.Equal(DownloadStatus.Connecting, request.Status);
        request = queue.MarkDownloading(request.Id);
        request = queue.Complete(request.Id, "download.bin");
        Assert.Equal(DownloadStatus.Completed, request.Status);
        Assert.Equal("download.bin", request.FileName);
    }
}
