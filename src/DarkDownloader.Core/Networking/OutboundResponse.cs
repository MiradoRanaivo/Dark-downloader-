using System.Collections.ObjectModel;
using System.Net;

namespace DarkDownloader.Core.Networking;

/// <summary>
/// Owns the response content stream. ResponseUri and headers are transient and
/// must not be logged without redaction. Header values are snapshotted on input.
/// </summary>
public sealed class OutboundResponse : IDisposable, IAsyncDisposable
{
    public HttpStatusCode StatusCode { get; }
    public Uri ResponseUri { get; }
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Headers { get; }
    public Stream Content { get; }

    public OutboundResponse(
        HttpStatusCode statusCode,
        Uri responseUri,
        IReadOnlyDictionary<string, IReadOnlyList<string>> headers,
        Stream content)
    {
        ArgumentNullException.ThrowIfNull(responseUri);
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(content);

        if (!responseUri.IsAbsoluteUri ||
            responseUri.Scheme is not ("http" or "https") ||
            !string.IsNullOrEmpty(responseUri.UserInfo))
            throw new ArgumentException("The response URI must be an absolute HTTP(S) URI without user information.", nameof(responseUri));
        if ((int)statusCode is < 100 or > 599)
            throw new ArgumentOutOfRangeException(nameof(statusCode));
        if (!content.CanRead)
            throw new ArgumentException("The response content stream must be readable.", nameof(content));

        var snapshot = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in headers)
        {
            if (string.IsNullOrWhiteSpace(header.Key) ||
                header.Key.Contains('\r') || header.Key.Contains('\n') ||
                header.Value is null)
                throw new ArgumentException("A response header is invalid.", nameof(headers));

            snapshot.Add(header.Key, Array.AsReadOnly(header.Value.ToArray()));
        }

        StatusCode = statusCode;
        ResponseUri = responseUri;
        Headers = new ReadOnlyDictionary<string, IReadOnlyList<string>>(snapshot);
        Content = content;
    }

    public void Dispose() => Content.Dispose();

    public ValueTask DisposeAsync() => Content.DisposeAsync();
}
