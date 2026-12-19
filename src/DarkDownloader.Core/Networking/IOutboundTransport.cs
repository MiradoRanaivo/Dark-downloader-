namespace DarkDownloader.Core.Networking;

/// <summary>
/// Sends one request through the selected route. Implementations must disable
/// automatic redirects and automatic decompression unless decompressed size is
/// independently bounded. Every redirect must be re-inspected and re-approved.
///
/// For TorStrict, implementations MUST use SOCKS5 with remote DNS, MUST NOT
/// resolve destination names locally, and MUST fail closed without direct
/// fallback if Tor cannot be reached. TLS certificate validation remains on.
///
/// For direct public HTTPS, implementations MUST validate every DNS answer
/// against UrlPolicy.IsPublicAddress and connect to the exact validated address
/// without a second uncontrolled DNS lookup. The original hostname must still
/// be used for TLS SNI and certificate validation.
///
/// These are implementation requirements, not guarantees provided by this
/// interface. Do not advertise leak protection until integration tests verify it.
/// </summary>
public interface IOutboundTransport
{
    Task<OutboundResponse> SendAsync(
        OutboundRequest request,
        NetworkRoutePolicy route,
        CancellationToken cancellationToken = default);
}
