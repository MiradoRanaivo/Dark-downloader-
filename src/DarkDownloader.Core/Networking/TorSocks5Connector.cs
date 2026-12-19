using System.Net;
using System.Net.Sockets;
using System.Text;
using DarkDownloader.Core.Security;

namespace DarkDownloader.Core.Networking;

/// <summary>
/// Minimal SOCKS5 no-auth connector for a local Tor SOCKS listener.
/// Destination hostnames are sent as SOCKS5 domain names (ATYP=3), so the
/// application does not resolve the destination locally. The proxy endpoint
/// itself must be a loopback IP literal; no proxy-host DNS lookup is performed.
/// </summary>
public sealed class TorSocks5Connector
{
    private static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(15);
    public async Task<Socks5Connection> ConnectAsync(
        string destinationHost,
        int destinationPort,
        IPEndPoint proxyEndpoint,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(proxyEndpoint);

        var host = UrlPolicy.NormalizeSourceHost(destinationHost);
        if (destinationPort is not (80 or 443))
            throw new ArgumentOutOfRangeException(nameof(destinationPort), "Only standard HTTP and HTTPS destination ports are allowed.");
        if (!IPAddress.IsLoopback(proxyEndpoint.Address) || proxyEndpoint.Port is < 1 or > 65535)
            throw new ArgumentException("The Tor SOCKS endpoint must be a loopback IP and a valid port.", nameof(proxyEndpoint));

        var hostBytes = Encoding.ASCII.GetBytes(host);
        if (hostBytes.Length is < 1 or > 255)
            throw new ArgumentException("The destination hostname is too long for SOCKS5.", nameof(destinationHost));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(HandshakeTimeout);
        var token = timeout.Token;

        var client = new TcpClient(proxyEndpoint.AddressFamily) { NoDelay = true };
        try
        {
            await client.ConnectAsync(proxyEndpoint, token).ConfigureAwait(false);
            var stream = client.GetStream();

            await stream.WriteAsync(new byte[] { 0x05, 0x01, 0x00 }, token).ConfigureAwait(false);
            var greeting = new byte[2];
            await stream.ReadExactlyAsync(greeting, cancellationToken).ConfigureAwait(false);
            if (greeting[0] != 0x05 || greeting[1] != 0x00)
                throw new IOException("The SOCKS5 proxy does not accept unauthenticated connections.");

            var request = new byte[7 + hostBytes.Length];
            request[0] = 0x05;
            request[1] = 0x01;
            request[2] = 0x00;
            request[3] = 0x03; // domain name: remote DNS at the SOCKS proxy
            request[4] = (byte)hostBytes.Length;
            hostBytes.CopyTo(request, 5);
            request[^2] = (byte)(destinationPort >> 8);
            request[^1] = (byte)destinationPort;
            await stream.WriteAsync(request, cancellationToken).ConfigureAwait(false);

            var reply = new byte[4];
            await stream.ReadExactlyAsync(reply, cancellationToken).ConfigureAwait(false);
            if (reply[0] != 0x05 || reply[2] != 0x00)
                throw new IOException("The SOCKS5 proxy returned an invalid response.");
            if (reply[1] != 0x00)
                throw new IOException($"The SOCKS5 proxy refused the connection (status {reply[1]}).");

            var addressLength = reply[3] switch
            {
                0x01 => 4,
                0x04 => 16,
                0x03 => await ReadDomainLengthAsync(stream, cancellationToken).ConfigureAwait(false),
                _ => throw new IOException("The SOCKS5 proxy returned an unknown address type.")
            };

            var boundAddressAndPort = new byte[addressLength + 2];
            await stream.ReadExactlyAsync(boundAddressAndPort, cancellationToken).ConfigureAwait(false);

            return new Socks5Connection(client, stream);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static async Task<int> ReadDomainLengthAsync(
        Stream stream,
        CancellationToken cancellationToken)
    {
        var length = new byte[1];
        await stream.ReadExactlyAsync(length, cancellationToken).ConfigureAwait(false);
        if (length[0] == 0)
            throw new IOException("The SOCKS5 proxy returned an empty domain address.");
        return length[0];
    }
}

/// <summary>Owns a TCP connection established through the SOCKS5 proxy.</summary>
public sealed class Socks5Connection : IDisposable, IAsyncDisposable
{
    private readonly TcpClient _client;

    public Stream Stream { get; }

    internal Socks5Connection(TcpClient client, Stream stream)
    {
        _client = client;
        Stream = stream;
    }

    public void Dispose() => _client.Dispose();

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }
}
