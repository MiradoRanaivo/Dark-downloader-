namespace DarkDownloader.Core.Downloads;

/// <summary>
/// Lifecycle states for a download. Network policy decisions belong to the
/// privacy/network layer and must be completed before a transfer is started.
/// </summary>
public enum DownloadStatus
{
    Pending,
    Approved,
    Denied,
    Queued,
    Connecting,
    Downloading,
    Paused,
    Completed,
    Failed,
    Cancelled,
    Blocked
}
