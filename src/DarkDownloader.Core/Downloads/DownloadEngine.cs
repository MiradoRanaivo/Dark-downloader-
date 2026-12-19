using System.Globalization;
using System.Net;
using DarkDownloader.Core.Networking;
using DarkDownloader.Core.Security;

namespace DarkDownloader.Core.Downloads;

/// <summary>
/// Coordinates an approved queue item, a selected outbound transport, bounded
/// redirect handling and safe storage. It deliberately does not select or
/// weaken the caller's network route.
/// </summary>
public sealed class DownloadEngine
{
    private readonly DownloadQueue _queue;
    private readonly ISourceApproval _approvedSources;
    private readonly IOutboundTransport _transport;
    private readonly NetworkRoutePolicy _route;
    private readonly SafeDownloadWriter _writer;
    private readonly long _maximumBytes;
    private readonly int _maximumRedirects;

    public DownloadEngine(
        DownloadQueue queue,
        ISourceApproval approvedSources,
        IOutboundTransport transport,
        NetworkRoutePolicy route,
        SafeDownloadWriter writer,
        long maximumBytes,
        int maximumRedirects = RedirectPolicy.DefaultMaximumRedirects)
    {
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _approvedSources = approvedSources ?? throw new ArgumentNullException(nameof(approvedSources));
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _route = route ?? throw new ArgumentNullException(nameof(route));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        if (maximumBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        if (maximumRedirects is < 0 or > 20) throw new ArgumentOutOfRangeException(nameof(maximumRedirects));
        _maximumBytes = maximumBytes;
        _maximumRedirects = maximumRedirects;
    }

    public async Task<StoredDownload> DownloadAsync(Guid requestId, CancellationToken cancellationToken = default)
    {
        var request = _queue.BeginDownload(requestId, _approvedSources);
        try
        {
            var current = UrlPolicy.Inspect(request.Source.AbsoluteUri);
            var redirects = 0;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var response = await _transport.SendAsync(
                    new OutboundRequest(current, HttpMethod.Get), _route, cancellationToken).ConfigureAwait(false);

                if (IsRedirect(response.StatusCode))
                {
                    if (!response.Headers.TryGetValue("Location", out var locations) ||
                        locations.Count != 1 || string.IsNullOrWhiteSpace(locations[0]))
                        throw new InvalidDataException("Redirect response has no unambiguous Location header.");

                    current = RedirectPolicy.InspectTarget(
                        current.Uri, locations[0], _approvedSources, redirects, _maximumRedirects);
                    redirects++;
                    continue;
                }

                if (response.StatusCode != HttpStatusCode.OK)
                    throw new HttpRequestException($"The server returned HTTP {(int)response.StatusCode}.");

                if (TryGetContentLength(response.Headers, out var contentLength) && contentLength > _maximumBytes)
                    throw new InvalidDataException("Response Content-Length exceeds the configured download limit.");

                var fileName = GetSuggestedFileName(response.Headers, current.Uri);
                _queue.MarkDownloading(requestId);
                var stored = await _writer.WriteAsync(
                    response.Content, fileName, _maximumBytes, cancellationToken).ConfigureAwait(false);
                _queue.Complete(requestId, stored.FileName);
                return stored;
            }
        }
        catch
        {
            try { _queue.Fail(requestId); }
            catch (InvalidOperationException) { /* The item may have failed before entering an active state. */ }
            throw;
        }
    }

    private static bool IsRedirect(HttpStatusCode status) =>
        status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or
            HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or
            HttpStatusCode.PermanentRedirect;

    private static bool TryGetContentLength(
        IReadOnlyDictionary<string, IReadOnlyList<string>> headers, out long length)
    {
        length = 0;
        if (!headers.TryGetValue("Content-Length", out var values) || values.Count != 1)
            return false;
        return long.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out length)
            && length >= 0;
    }

    private static string GetSuggestedFileName(
        IReadOnlyDictionary<string, IReadOnlyList<string>> headers, Uri uri)
    {
        if (headers.TryGetValue("Content-Disposition", out var values) && values.Count == 1 &&
            System.Net.Http.Headers.ContentDispositionHeaderValue.TryParse(values[0], out var disposition))
        {
            var candidate = disposition.FileNameStar ?? disposition.FileName;
            if (!string.IsNullOrWhiteSpace(candidate))
                return SafeDownloadWriter.SanitizeFileName(candidate.Trim().Trim('"'));
        }

        var segment = uri.Segments.LastOrDefault()?.Trim('/');
        if (string.IsNullOrWhiteSpace(segment)) return "download";
        try { segment = Uri.UnescapeDataString(segment); }
        catch (UriFormatException) { return "download"; }
        return SafeDownloadWriter.SanitizeFileName(segment);
    }
}
