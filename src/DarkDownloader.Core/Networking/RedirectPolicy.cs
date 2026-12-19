using DarkDownloader.Core.Downloads;
using DarkDownloader.Core.Security;

namespace DarkDownloader.Core.Networking;

/// <summary>
/// Validates one redirect target before the caller sends another request.
/// Redirects are never followed implicitly by the HTTP transport.
/// </summary>
public static class RedirectPolicy
{
    public const int DefaultMaximumRedirects = 5;

    public static InspectedUrl InspectTarget(
        Uri currentUri,
        string location,
        ISourceApproval approvedSources,
        int redirectsAlreadyFollowed,
        int maximumRedirects = DefaultMaximumRedirects)
    {
        ArgumentNullException.ThrowIfNull(currentUri);
        ArgumentNullException.ThrowIfNull(approvedSources);
        ArgumentException.ThrowIfNullOrWhiteSpace(location);

        if (!currentUri.IsAbsoluteUri ||
            currentUri.Scheme is not ("http" or "https") ||
            !string.IsNullOrEmpty(currentUri.UserInfo))
            throw new ArgumentException("The current URI must be an absolute HTTP(S) URI without user information.", nameof(currentUri));

        if (maximumRedirects is < 0 or > 20)
            throw new ArgumentOutOfRangeException(nameof(maximumRedirects));
        if (redirectsAlreadyFollowed < 0 || redirectsAlreadyFollowed >= maximumRedirects)
            throw new InvalidOperationException("The maximum redirect count has been reached.");

        if (location.Length > 4096 ||
            !Uri.TryCreate(currentUri, location, out var target) ||
            !target.IsAbsoluteUri)
            throw new ArgumentException("The redirect target is invalid.", nameof(location));

        var inspected = UrlPolicy.Inspect(target.AbsoluteUri);
        if (currentUri.Scheme == Uri.UriSchemeHttps &&
            inspected.Uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("HTTPS-to-HTTP redirects are refused.");

        if (!approvedSources.Contains(inspected.Host))
            throw new InvalidOperationException("The redirect destination hostname is not approved.");

        return inspected;
    }
}
