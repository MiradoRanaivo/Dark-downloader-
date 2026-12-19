namespace DarkDownloader.Core.Downloads;

/// <summary>Exact-host allow-list boundary used by the download workflow.</summary>
public interface ISourceApproval
{
    bool Contains(string normalizedHost);
}
