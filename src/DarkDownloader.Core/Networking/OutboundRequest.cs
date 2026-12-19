using DarkDownloader.Core.Security;
using System.Net.Http;

namespace DarkDownloader.Core.Networking;

/// <summary>
/// A single HTTP request. Redirects are deliberately not represented here:
/// callers must inspect and authorize every redirect as a new destination.
/// </summary>
public sealed record OutboundRequest
{
    public InspectedUrl Source { get; }
    public HttpMethod Method { get; }
    public long? RangeStart { get; }
    public string? IfRange { get; }

    public OutboundRequest(
        InspectedUrl source,
        HttpMethod method,
        long? rangeStart = null,
        string? ifRange = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(method);

        if (method != HttpMethod.Get)
            throw new ArgumentException("Only GET requests are currently supported.", nameof(method));
        if (rangeStart is < 0)
            throw new ArgumentOutOfRangeException(nameof(rangeStart));
        if (ifRange is not null && rangeStart is null)
            throw new ArgumentException("If-Range requires a byte range.", nameof(ifRange));
        if (ifRange is not null &&
            (ifRange.Contains('\r') || ifRange.Contains('\n') || ifRange.Length > 1024))
            throw new ArgumentException("The range validator is invalid.", nameof(ifRange));

        Source = source;
        Method = method;
        RangeStart = rangeStart;
        IfRange = ifRange;
    }
}
