using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace DarkDownloader.Core.Security;

/// <summary>
/// Applies syntax and destination-class policy before any network connection.
/// This is not a replacement for connection-time IP validation.
/// </summary>
public static class UrlPolicy
{
    private const string OnionSuffix = ".onion";
    private const int V3OnionLabelLength = 56;

    public static InspectedUrl Inspect(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 4096 ||
            !Uri.TryCreate(value, UriKind.Absolute, out var uri))
            throw new ArgumentException("A valid absolute URL is required.", nameof(value));

        if (uri.Scheme is not ("http" or "https"))
            throw new ArgumentException("Only HTTP and HTTPS are supported.", nameof(value));
        if (!string.IsNullOrEmpty(uri.UserInfo))
            throw new ArgumentException("URLs containing user information are refused.", nameof(value));
        if (!string.IsNullOrEmpty(uri.Fragment))
            throw new ArgumentException("URLs containing fragments are refused.", nameof(value));

        var host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        if (host.Length == 0 || IPAddress.TryParse(host, out _) ||
            uri.HostNameType != UriHostNameType.Dns)
            throw new ArgumentException("IP literals and non-DNS hosts are refused.", nameof(value));

        var isOnion = host.EndsWith(OnionSuffix, StringComparison.Ordinal);
        if (isOnion)
        {
            var label = host[..^OnionSuffix.Length];
            if (label.Length != V3OnionLabelLength ||
                label.Any(c => !(c is >= 'a' and <= 'z' or >= '2' and <= '7')))
                throw new ArgumentException("Only v3 onion hostnames are supported.", nameof(value));
        }
        else if (IsLocalHostname(host))
        {
            throw new ArgumentException("Local or reserved hostnames are refused.", nameof(value));
        }

        if (!isOnion && uri.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("Public sources must use HTTPS.", nameof(value));
        if (uri.Port != (uri.Scheme == Uri.UriSchemeHttps ? 443 : 80))
            throw new ArgumentException("Only standard HTTP/HTTPS ports are supported.", nameof(value));

        return new InspectedUrl(uri, host, isOnion);
    }

    public static string NormalizeSourceHost(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 253)
            throw new ArgumentException("An exact hostname without a path or wildcard is required.", nameof(value));

        var candidate = value.Trim().TrimEnd('.').ToLowerInvariant();
        if (candidate.Contains("://", StringComparison.Ordinal) ||
            candidate.IndexOfAny(['/', '?', '#', '@', '*']) >= 0)
            throw new ArgumentException("Only an exact hostname may be approved.", nameof(value));

        string asciiHost;
        try { asciiHost = new IdnMapping().GetAscii(candidate).ToLowerInvariant(); }
        catch (ArgumentException) { throw new ArgumentException("The hostname is invalid.", nameof(value)); }

        if (IPAddress.TryParse(asciiHost, out _) || IsLocalHostname(asciiHost))
            throw new ArgumentException("IP and local hostnames cannot be approved.", nameof(value));

        if (asciiHost.EndsWith(OnionSuffix, StringComparison.Ordinal))
        {
            var label = asciiHost[..^OnionSuffix.Length];
            if (label.Length != V3OnionLabelLength ||
                label.Any(c => !(c is >= 'a' and <= 'z' or >= '2' and <= '7')))
                throw new ArgumentException("Only v3 onion hostnames may be approved.", nameof(value));
        }
        else if (Uri.CheckHostName(asciiHost) != UriHostNameType.Dns)
        {
            throw new ArgumentException("The hostname is invalid.", nameof(value));
        }

        return asciiHost;
    }

    /// <summary>Conservative IP classification. Recheck the actual connected IP.</summary>
    public static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            return IsPublicAddress(address.MapToIPv4());

        var b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return !(b[0] == 0 || b[0] == 10 || b[0] == 127 || b[0] >= 224 ||
                (b[0] == 100 && b[1] is >= 64 and <= 127) ||
                (b[0] == 169 && b[1] == 254) ||
                (b[0] == 172 && b[1] is >= 16 and <= 31) ||
                (b[0] == 192 && b[1] == 168) ||
                (b[0] == 192 && b[1] == 0) ||
                (b[0] == 192 && b[1] == 88 && b[2] == 99) ||
                (b[0] == 198 && b[1] is 18 or 19) ||
                (b[0] == 198 && b[1] == 51 && b[2] == 100) ||
                (b[0] == 203 && b[1] == 0 && b[2] == 113));
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
            return false;

        // Public IPv6 unicast space is 2000::/3. Explicitly reject known
        // special-purpose ranges and all non-global address categories.
        var globalUnicast = (b[0] & 0xE0) == 0x20;
        var special = (b[0] == 0x20 && b[1] == 0x01 &&
                       (b[2] == 0x00 || b[2] == 0x02 || b[2] == 0x0D)) ||
                      (b[0] == 0x3F && b[1] == 0xFF);
        return globalUnicast && !special &&
            !address.Equals(IPAddress.IPv6Any) &&
            !address.Equals(IPAddress.IPv6Loopback) &&
            !address.IsIPv6LinkLocal &&
            !address.IsIPv6SiteLocal &&
            !address.IsIPv6Multicast &&
            (b[0] & 0xFE) != 0xFC;
    }

    private static bool IsLocalHostname(string host) =>
        host.Equals("localhost", StringComparison.Ordinal) ||
        host.EndsWith(".localhost", StringComparison.Ordinal) ||
        host.EndsWith(".local", StringComparison.Ordinal) ||
        host.EndsWith(".internal", StringComparison.Ordinal);
}
