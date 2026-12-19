namespace DarkDownloader.Core.Security;

/// <summary>A validated URL and its network-routing classification.</summary>
public sealed record InspectedUrl(Uri Uri, string Host, bool IsOnion);
