using System.Globalization;
using System.Net;
using System.Net.Sockets;

namespace ControlledVideoApp;

public sealed record InspectedUrl(Uri Uri, string Host, bool IsOnion);

public static class UrlPolicy
{
    private const string OnionSuffix = ".onion";
    private const int V3OnionLabelLength = 56;

    public static InspectedUrl Inspect(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 4096 ||
            !Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            throw new ArgumentException("Saisis une URL absolue valide.");
        }

        if (uri.Scheme is not ("http" or "https"))
        {
            throw new ArgumentException("Seuls les protocoles HTTP et HTTPS sont acceptés.");
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new ArgumentException("Les URL contenant un nom d’utilisateur ou un mot de passe sont refusées.");
        }

        if (!string.IsNullOrEmpty(uri.Fragment))
        {
            throw new ArgumentException("Les URL avec fragment (#...) sont refusées.");
        }

        var host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        if (host.Length == 0 || IPAddress.TryParse(host, out _) ||
            uri.HostNameType != UriHostNameType.Dns)
        {
            throw new ArgumentException("Les adresses IP directes ne sont pas acceptées; utilise un nom d’hôte approuvé.");
        }

        var isOnion = host.EndsWith(OnionSuffix, StringComparison.Ordinal);
        if (isOnion)
        {
            var label = host[..^OnionSuffix.Length];
            if (label.Length != V3OnionLabelLength ||
                label.Any(character => !(character is >= 'a' and <= 'z' or >= '2' and <= '7')))
            {
                throw new ArgumentException("Seules les adresses onion v3 de 56 caractères sont acceptées.");
            }
        }
        else if (IsLocalHostname(host))
        {
            throw new ArgumentException("Les noms d’hôte locaux ou réservés ne sont pas acceptés.");
        }

        if (!isOnion && uri.Scheme != "https")
        {
            throw new ArgumentException("Les sources publiques doivent utiliser HTTPS.");
        }

        if (uri.Port != (uri.Scheme == "https" ? 443 : 80))
        {
            throw new ArgumentException("Seuls les ports HTTP/HTTPS standards sont acceptés.");
        }

        return new InspectedUrl(uri, host, isOnion);
    }

    public static string NormalizeSourceHost(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 253)
        {
            throw new ArgumentException("Saisis un nom d’hôte, sans chemin ni joker.");
        }

        var candidate = value.Trim().TrimEnd('.').ToLowerInvariant();
        if (candidate.Contains("://", StringComparison.Ordinal) ||
            candidate.Contains('/') ||
            candidate.Contains('?') ||
            candidate.Contains('#') ||
            candidate.Contains('@'))
        {
            throw new ArgumentException("Saisis uniquement le nom d’hôte exact, sans chemin ni joker.");
        }

        var asciiHost = new IdnMapping().GetAscii(candidate).ToLowerInvariant();
        if (IPAddress.TryParse(asciiHost, out _) || IsLocalHostname(asciiHost))
        {
            throw new ArgumentException("Les IP et noms d’hôte locaux ne peuvent pas être approuvés.");
        }

        if (asciiHost.EndsWith(OnionSuffix, StringComparison.Ordinal))
        {
            var label = asciiHost[..^OnionSuffix.Length];
            if (label.Length != V3OnionLabelLength ||
                label.Any(character => !(character is >= 'a' and <= 'z' or >= '2' and <= '7')))
            {
                throw new ArgumentException("Seules les adresses onion v3 de 56 caractères peuvent être approuvées.");
            }
        }
        else if (Uri.CheckHostName(asciiHost) != UriHostNameType.Dns)
        {
            throw new ArgumentException("Le nom d’hôte n’est pas valide.");
        }

        return asciiHost;
    }

    public static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            return IsPublicAddress(address.MapToIPv4());
        }

        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return !(
                bytes[0] == 0 ||
                bytes[0] == 10 ||
                bytes[0] == 127 ||
                bytes[0] >= 224 ||
                (bytes[0] == 100 && bytes[1] is >= 64 and <= 127) ||
                (bytes[0] == 169 && bytes[1] == 254) ||
                (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) ||
                (bytes[0] == 192 && bytes[1] == 168) ||
                (bytes[0] == 192 && bytes[1] == 0 && bytes[2] == 0) ||
                (bytes[0] == 192 && bytes[1] == 0 && bytes[2] == 2) ||
                (bytes[0] == 198 && bytes[1] is 18 or 19) ||
                (bytes[0] == 198 && bytes[1] == 51 && bytes[2] == 100) ||
                (bytes[0] == 203 && bytes[1] == 0 && bytes[2] == 113));
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return false;
        }

        var isGlobalUnicast = bytes[0] is >= 0x20 and <= 0x3F;
        var isSpecialPurpose = (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] <= 0x01) ||
                               (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x0D && bytes[3] == 0xB8) ||
                               (bytes[0] == 0x20 && bytes[1] == 0x02) ||
                               (bytes[0] == 0x3F && bytes[1] == 0xFF);
        return isGlobalUnicast && !isSpecialPurpose && !(
            address.Equals(IPAddress.IPv6Any) ||
            address.Equals(IPAddress.IPv6Loopback) ||
            address.IsIPv6LinkLocal ||
            address.IsIPv6SiteLocal ||
            address.IsIPv6Multicast ||
            (bytes[0] & 0xFE) == 0xFC);
    }

    private static bool IsLocalHostname(string host) =>
        host.Equals("localhost", StringComparison.Ordinal) ||
        host.EndsWith(".localhost", StringComparison.Ordinal) ||
        host.EndsWith(".local", StringComparison.Ordinal) ||
        host.EndsWith(".internal", StringComparison.Ordinal);
}
