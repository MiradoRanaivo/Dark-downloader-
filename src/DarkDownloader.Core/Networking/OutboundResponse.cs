using System.Net;

namespace DarkDownloader.Core.Networking;

/// <summary>
/// Owns the response content stream. Dispose it to release the underlying
/// connection. ResponseUri and headers are transient and must not be logged
/// without redaction.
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

        if (!responseUri.IsAbsoluteUri || responseUri.Scheme is not ("http" or "https"))
            throw new ArgumentException("The response URI must be an absolute HTTP(S) URI.", nameof(responseUri));
        if (!content.CanRead)
            throw new ArgumentException("The response content stream must be readable.", nameof(content));

        StatusCode = statusCode;
        ResponseUri = responseUri;
        Headers = headers;
        Content = content;
    }

    public void Dispose() => Content.Dispose();

    public ValueTask DisposeAsync() => Content.DisposeAsync();
}
