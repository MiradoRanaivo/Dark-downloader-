namespace DarkDownloader.Core.Downloads;

/// <summary>
/// Privacy-conscious metadata for a download.
/// The full source URL is intentionally not part of this persisted model.
/// Keep credentials, query strings and fragments out of logs and history.
/// </summary>
public sealed record DownloadItem(
    Guid Id,
    string Host,
    string FileName,
    string DestinationPath,
    DownloadStatus Status,
    long BytesReceived,
    long? ExpectedBytes,
    string? Sha256,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public double? Progress =>
        ExpectedBytes is > 0
            ? Math.Clamp((double)BytesReceived / ExpectedBytes.Value, 0d, 1d)
            : null;
}
