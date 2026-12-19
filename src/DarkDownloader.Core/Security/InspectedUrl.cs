namespace DarkDownloader.Core.Security;

/// <summary>
/// URL metadata created only by UrlPolicy. The constructor is internal so
/// callers cannot forge a validated destination and bypass inspection.
/// </summary>
public sealed record InspectedUrl
{
    public Uri Uri { get; }
    public string Host { get; }
    public bool IsOnion { get; }

    internal InspectedUrl(Uri uri, string host, bool isOnion)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentException.ThrowIfNullOrWhiteSpace(host);

        Uri = uri;
        Host = host;
        IsOnion = isOnion;
    }
}
