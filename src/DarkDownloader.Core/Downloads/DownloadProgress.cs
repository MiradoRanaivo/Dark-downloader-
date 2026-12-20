namespace DarkDownloader.Core.Downloads;

/// <summary>Actual response bytes written to the temporary destination file.</summary>
public sealed record DownloadProgress(long BytesReceived, long? TotalBytes)
{
    public double? Percentage => TotalBytes is > 0
        ? Math.Clamp(BytesReceived * 100d / TotalBytes.Value, 0d, 100d)
        : null;
}