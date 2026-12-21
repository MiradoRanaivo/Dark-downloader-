using DarkDownloader.Core.Security;

namespace DarkDownloader.Core.Downloads;

public sealed record DownloadRequest(Guid Id, Uri Source, string Host, bool IsOnion,
    DateTimeOffset SubmittedAt, DownloadStatus Status, string? FileName);

public sealed record DownloadRequestSummary(Guid Id, string Host, bool IsOnion,
    DateTimeOffset SubmittedAt, DownloadStatus Status, string? FileName);

public sealed class DownloadQueue
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, DownloadRequest> _requests = [];

    public IReadOnlyList<DownloadRequestSummary> GetAll()
    {
        lock (_gate)
            return _requests.Values.OrderByDescending(x => x.SubmittedAt)
                .Select(x => new DownloadRequestSummary(x.Id, x.Host, x.IsOnion,
                    x.SubmittedAt, x.Status, x.FileName)).ToArray();
    }

    public DownloadRequest Get(Guid id) { lock (_gate) return GetLocked(id); }

    public DownloadRequest Submit(string url)
    {
        var inspected = UrlPolicy.Inspect(url);
        lock (_gate)
        {
            var item = new DownloadRequest(Guid.NewGuid(), inspected.Uri, inspected.Host,
                inspected.IsOnion, DateTimeOffset.UtcNow, DownloadStatus.Pending, null);
            _requests.Add(item.Id, item);
            return item;
        }
    }

    public DownloadRequest Approve(Guid id, ISourceApproval sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        lock (_gate)
        {
            var item = GetLocked(id);
            Require(item.Status == DownloadStatus.Pending, "Only pending requests can be approved.");
            Require(sources.Contains(item.Host), "The exact hostname is not in the approved source list.");
            return Set(item with { Status = DownloadStatus.Approved });
        }
    }

    public DownloadRequest Deny(Guid id)
    {
        lock (_gate)
        {
            var item = GetLocked(id);
            Require(item.Status == DownloadStatus.Pending, "Only pending requests can be denied.");
            return Set(item with { Status = DownloadStatus.Denied });
        }
    }

    public DownloadRequest Cancel(Guid id)
    {
        lock (_gate)
        {
            var item = GetLocked(id);
            Require(item.Status is DownloadStatus.Connecting or DownloadStatus.Downloading,
                "Only an active download can be cancelled.");
            return Set(item with { Status = DownloadStatus.Cancelled });
        }
    }

    /// <summary>Marks an active transfer paused before its cancellation token is signalled.</summary>
    public DownloadRequest Pause(Guid id)
    {
        lock (_gate)
        {
            var item = GetLocked(id);
            Require(item.Status is DownloadStatus.Connecting or DownloadStatus.Downloading,
                "Only an active download can be paused.");
            return Set(item with { Status = DownloadStatus.Paused });
        }
    }

    public DownloadRequest PrepareResume(Guid id, ISourceApproval sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        lock (_gate)
        {
            var item = GetLocked(id);
            Require(item.Status is DownloadStatus.Approved or DownloadStatus.Failed or
                DownloadStatus.Paused or DownloadStatus.Cancelled,
                "Only an approved, failed, paused or cancelled request can be resumed.");
            Require(sources.Contains(item.Host), "The source is no longer approved.");
            return Set(item with { Status = DownloadStatus.Approved });
        }
    }

    public DownloadRequest BeginDownload(Guid id, ISourceApproval sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        lock (_gate)
        {
            var item = GetLocked(id);
            Require(item.Status == DownloadStatus.Approved, "Approval is required before downloading.");
            Require(sources.Contains(item.Host), "The source is no longer approved.");
            return Set(item with { Status = DownloadStatus.Connecting });
        }
    }

    public DownloadRequest MarkDownloading(Guid id)
    {
        lock (_gate)
        {
            var item = GetLocked(id);
            Require(item.Status == DownloadStatus.Connecting, "The request is not connecting.");
            return Set(item with { Status = DownloadStatus.Downloading });
        }
    }

    public DownloadRequest Complete(Guid id, string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        lock (_gate)
        {
            var item = GetLocked(id);
            Require(item.Status is DownloadStatus.Downloading or DownloadStatus.Paused,
                "The request is not active.");
            return Set(item with { Status = DownloadStatus.Completed, FileName = fileName });
        }
    }

    public DownloadRequest Fail(Guid id)
    {
        lock (_gate)
        {
            var item = GetLocked(id);
            Require(item.Status is DownloadStatus.Connecting or DownloadStatus.Downloading,
                "The request is not active.");
            return Set(item with { Status = DownloadStatus.Failed });
        }
    }

    private DownloadRequest GetLocked(Guid id) =>
        _requests.TryGetValue(id, out var item) ? item :
            throw new KeyNotFoundException("Download request not found.");

    private DownloadRequest Set(DownloadRequest item) { _requests[item.Id] = item; return item; }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}