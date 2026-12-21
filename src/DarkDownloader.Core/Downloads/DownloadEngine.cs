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
    private readonly PartialDownloadStore _partialStore;
    private readonly long _maximumBytes;
    private readonly int _maximumRedirects;

    public DownloadEngine(
        DownloadQueue queue,
        ISourceApproval approvedSources,
        IOutboundTransport transport,
        NetworkRoutePolicy route,
        SafeDownloadWriter writer,
        long maximumBytes,
        int maximumRedirects = RedirectPolicy.DefaultMaximumRedirects,
        PartialDownloadStore? partialStore = null)
    {
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _approvedSources = approvedSources ?? throw new ArgumentNullException(nameof(approvedSources));
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _route = route ?? throw new ArgumentNullException(nameof(route));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _partialStore = partialStore ?? new PartialDownloadStore();
        if (maximumBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        if (maximumRedirects is < 0 or > 20) throw new ArgumentOutOfRangeException(nameof(maximumRedirects));
        _maximumBytes = maximumBytes;
        _maximumRedirects = maximumRedirects;
    }

    public async Task<StoredDownload> DownloadAsync(
        Guid requestId,
        CancellationToken cancellationToken = default,
        IProgress<DownloadProgress>? progress = null)
    {
        var request = _queue.BeginDownload(requestId, _approvedSources);
        try
        {
            var current = UrlPolicy.Inspect(request.Source.AbsoluteUri);
            var redirects = 0;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var response = await SendWithRetryAsync(
                    new OutboundRequest(current, HttpMethod.Get), cancellationToken).ConfigureAwait(false);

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

                long? contentLength = TryGetContentLength(response.Headers, out var length)
                    ? length : null;
                if (contentLength > _maximumBytes)
                    throw new InvalidDataException("Response Content-Length exceeds the configured download limit.");

                var fileName = GetSuggestedFileName(response.Headers, current.Uri);
                _queue.MarkDownloading(requestId);

                var validator = TryGetResumeValidator(response.Headers);
                if (contentLength is > 0 && validator is not null)
                {
                    var partial = await _partialStore.CreateAsync(
                        requestId, request.Host, fileName, contentLength.Value,
                        validator, cancellationToken).ConfigureAwait(false);
                    var checkpoint = await _partialStore.AppendStreamedAsync(
                        partial, response.Content, _maximumBytes, cancellationToken, progress).ConfigureAwait(false);
                    if (checkpoint.BytesReceived != checkpoint.TotalBytes)
                        throw new EndOfStreamException("The response ended before the declared representation was complete.");

                    var resumableStored = await _writer.PublishPartialAsync(
                        _partialStore.GetPartialPath(requestId), checkpoint.FileName,
                        checkpoint.TotalBytes, _maximumBytes, cancellationToken).ConfigureAwait(false);
                    _partialStore.Delete(requestId);
                    _queue.Complete(requestId, resumableStored.FileName);
                    return resumableStored;
                }

                var stored = await _writer.WriteAsync(
                    response.Content, fileName, _maximumBytes, cancellationToken,
                    progress, contentLength).ConfigureAwait(false);
                _queue.Complete(requestId, stored.FileName);
                return stored;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Pause marks the queue item before signalling cancellation and keeps
            // only validated checkpoints. Explicit cancellation removes all
            // partial data immediately, as required by the privacy policy.
            var paused = false;
            try { paused = _queue.Get(requestId).Status == DownloadStatus.Paused; }
            catch (KeyNotFoundException) { }
            if (!paused) _partialStore.Delete(requestId);
            try { _queue.Cancel(requestId); }
            catch (InvalidOperationException) { }
            throw;
        }
        catch (InvalidDataException)
        {
            _partialStore.Delete(requestId);
            try { _queue.Fail(requestId); }
            catch (InvalidOperationException) { }
            throw;
        }
        catch
        {
            try { _queue.Fail(requestId); }
            catch (InvalidOperationException) { /* The item may have failed before entering an active state. */ }
            throw;
        }
    }

    /// <summary>
    /// Resumes a previously persisted partial transfer. The stored request must
    /// still be approved; redirects are re-inspected and re-approved, and bytes
    /// are appended only after strict 206/Content-Range/validator verification.
    /// </summary>
    public async Task<StoredDownload> ResumeAsync(
        Guid requestId,
        PartialDownloadStore partialStore,
        CancellationToken cancellationToken = default,
        IProgress<DownloadProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(partialStore);
        _queue.PrepareResume(requestId, _approvedSources);
        var request = _queue.BeginDownload(requestId, _approvedSources);
        try
        {
            var state = await partialStore.LoadAsync(requestId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("No resumable partial download exists for this request.");
            if (!string.Equals(state.Host, request.Host, StringComparison.Ordinal) ||
                state.BytesReceived <= 0 || state.BytesReceived > state.TotalBytes)
                throw new InvalidDataException("Partial state does not match this request or is not resumable.");
            if (state.TotalBytes > _maximumBytes)
                throw new InvalidDataException("The partial download exceeds the configured size limit.");

            // A previous attempt may have received and committed every byte but
            // failed or was cancelled while publishing the final destination file.
            // In that case, retry publication locally without issuing another request.
            if (state.BytesReceived == state.TotalBytes)
            {
                _queue.MarkDownloading(requestId);
                var completed = await _writer.PublishPartialAsync(
                    partialStore.GetPartialPath(requestId), state.FileName,
                    state.TotalBytes, _maximumBytes, cancellationToken).ConfigureAwait(false);
                partialStore.Delete(requestId);
                progress?.Report(new DownloadProgress(state.BytesReceived, state.TotalBytes));
                _queue.Complete(requestId, completed.FileName);
                return completed;
            }

            var current = UrlPolicy.Inspect(request.Source.AbsoluteUri);
            var redirects = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var response = await SendWithRetryAsync(
                    new OutboundRequest(current, HttpMethod.Get, state.BytesReceived, state.Validator.Value),
                    cancellationToken).ConfigureAwait(false);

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

                var range = PartialContentValidator.Validate(
                    response.StatusCode, response.Headers, state.BytesReceived, state.Validator);
                if (range.Total != state.TotalBytes || range.End != state.TotalBytes - 1 ||
                    range.Length > _maximumBytes - state.BytesReceived)
                    throw new InvalidDataException("The resumed response does not complete the expected bounded representation.");

                _queue.MarkDownloading(requestId);
                state = await partialStore.AppendValidatedAsync(
                    state, range, response.Content, _maximumBytes, cancellationToken, progress).ConfigureAwait(false);
                if (state.BytesReceived != state.TotalBytes)
                    throw new EndOfStreamException("The resumed transfer did not complete the stored representation.");

                var stored = await _writer.PublishPartialAsync(
                    partialStore.GetPartialPath(requestId), state.FileName,
                    state.TotalBytes, _maximumBytes, cancellationToken).ConfigureAwait(false);
                partialStore.Delete(requestId);
                _queue.Complete(requestId, stored.FileName);
                return stored;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            var paused = false;
            try { paused = _queue.Get(requestId).Status == DownloadStatus.Paused; }
            catch (KeyNotFoundException) { }
            if (!paused) partialStore.Delete(requestId);
            try { _queue.Cancel(requestId); }
            catch (InvalidOperationException) { }
            throw;
        }
        catch (InvalidDataException)
        {
            partialStore.Delete(requestId);
            try { _queue.Fail(requestId); }
            catch (InvalidOperationException) { }
            throw;
        }
        catch
        {
            try { _queue.Fail(requestId); }
            catch (InvalidOperationException) { /* Preserve the original failure. */ }
            throw;
        }
    }

    private const int MaximumSendAttempts = 4;
    private static readonly TimeSpan MaximumRetryDelay = TimeSpan.FromSeconds(4);

    /// <summary>
    /// Retries only transient failures while establishing/receiving response
    /// headers. Response-body failures are deliberately not retried here: a
    /// partial transfer must go through the validated Range resume path.
    /// </summary>
    private async Task<OutboundResponse> SendWithRetryAsync(
        OutboundRequest request,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OutboundResponse response;
            try
            {
                response = await _transport.SendAsync(request, _route, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (
                attempt < MaximumSendAttempts &&
                exception is HttpRequestException or IOException or TimeoutException or System.Net.Sockets.SocketException)
            {
                await Task.Delay(GetBackoffDelay(attempt), cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (attempt >= MaximumSendAttempts || !IsTransientStatus(response.StatusCode))
                return response;

            var delay = GetRetryAfterDelay(response.Headers) ?? GetBackoffDelay(attempt);
            response.Dispose();
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool IsTransientStatus(HttpStatusCode status) =>
        status == HttpStatusCode.RequestTimeout || (int)status == 429 ||
        status == HttpStatusCode.InternalServerError || status == HttpStatusCode.BadGateway ||
        status == HttpStatusCode.ServiceUnavailable || status == HttpStatusCode.GatewayTimeout;

    private static TimeSpan GetBackoffDelay(int attempt)
    {
        var milliseconds = Math.Min(1000 * Math.Pow(2, attempt - 1), MaximumRetryDelay.TotalMilliseconds);
        return TimeSpan.FromMilliseconds(milliseconds);
    }

    private static TimeSpan? GetRetryAfterDelay(
        IReadOnlyDictionary<string, IReadOnlyList<string>> headers)
    {
        if (!headers.TryGetValue("Retry-After", out var values) || values.Count != 1)
            return null;

        var value = values[0].Trim();
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
            return TimeSpan.FromSeconds(Math.Clamp(seconds, 0, (int)MaximumRetryDelay.TotalSeconds));

        if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date))
        {
            var delay = date - DateTimeOffset.UtcNow;
            return delay <= TimeSpan.Zero ? TimeSpan.Zero :
                delay > MaximumRetryDelay ? MaximumRetryDelay : delay;
        }

        return null;
    }

    private static ResumeValidator? TryGetResumeValidator(
        IReadOnlyDictionary<string, IReadOnlyList<string>> headers)
    {
        if (headers.TryGetValue("ETag", out var etags) && etags.Count == 1 &&
            !string.IsNullOrWhiteSpace(etags[0]) &&
            !etags[0].TrimStart().StartsWith("W/", StringComparison.OrdinalIgnoreCase))
        {
            try { return new ResumeValidator("ETag", etags[0].Trim()); }
            catch (ArgumentException) { }
        }

        if (headers.TryGetValue("Last-Modified", out var modified) && modified.Count == 1 &&
            !string.IsNullOrWhiteSpace(modified[0]))
        {
            try { return new ResumeValidator("Last-Modified", modified[0].Trim()); }
            catch (ArgumentException) { }
        }
        return null;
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