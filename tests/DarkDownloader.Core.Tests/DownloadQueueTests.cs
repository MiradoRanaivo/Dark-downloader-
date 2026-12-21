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

    [Fact]
    public void CancelsOnlyActiveTransfers()
    {
        var queue = new DownloadQueue();
        var request = queue.Submit("https://media.example/video");
        Assert.Throws<InvalidOperationException>(() => queue.Cancel(request.Id));

        request = queue.Approve(request.Id, new AllowList("media.example"));
        request = queue.BeginDownload(request.Id, new AllowList("media.example"));
        request = queue.Cancel(request.Id);

        Assert.Equal(DownloadStatus.Cancelled, request.Status);
        Assert.Throws<InvalidOperationException>(() => queue.Complete(request.Id, "late.bin"));
    }

    [Fact]
    public void PausePreservesPausedStateAndRequiresReapprovalOnResume()
    {
        var queue = new DownloadQueue();
        var approvals = new AllowList("media.example");
        var request = queue.Submit("https://media.example/video");
        queue.Approve(request.Id, approvals);
        queue.BeginDownload(request.Id, approvals);
        queue.MarkDownloading(request.Id);

        request = queue.Pause(request.Id);
        Assert.Equal(DownloadStatus.Paused, request.Status);
        Assert.Throws<InvalidOperationException>(() => queue.Cancel(request.Id));

        request = queue.PrepareResume(request.Id, approvals);
        Assert.Equal(DownloadStatus.Approved, request.Status);
        Assert.Throws<InvalidOperationException>(() =>
            queue.PrepareResume(request.Id, new AllowList()));
    }

    [Fact]
    public void ListProjectionDoesNotExposeFullSourceUri()
    {
        var queue = new DownloadQueue();
        var request = queue.Submit("https://media.example/private/path?token=secret");
        var listed = Assert.Single(queue.GetAll());

        Assert.Equal(request.Id, listed.Id);
        Assert.Equal("media.example", listed.Host);
        Assert.DoesNotContain("Source", typeof(DownloadRequestSummary)
            .GetProperties().Select(property => property.Name));
        Assert.DoesNotContain("token=secret", listed.ToString(), StringComparison.Ordinal);
    }
}