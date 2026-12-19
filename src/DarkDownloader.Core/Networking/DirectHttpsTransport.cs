using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using DarkDownloader.Core.Security;

namespace DarkDownloader.Core.Networking;

/// <summary>
/// Direct HTTPS transport with connection-time DNS validation and IP pinning.
/// All DNS answers must pass the conservative public-address policy; the socket
/// connects to one of those exact addresses. HttpClient retains the original
/// hostname for TLS SNI and certificate validation. Onion destinations are
/// never accepted. This is not an OS-level firewall or kill switch.
/// </summary>
public sealed class DirectHttpsTransport : IOutboundTransport, IDisposable
{
    private readonly HttpClient _client;
    private bool _disposed;

    public DirectHttpsTransport()
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            UseCookies = false,
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(20),
            PooledConnectionLifetime = TimeSpan.FromMinutes(1),
            ConnectCallback = ConnectToValidatedAddressAsync
        };
        _client = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    public async Task<OutboundResponse> SendAsync(
        OutboundRequest request,
        NetworkRoutePolicy route,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(route);

        if (route.PrivacyMode != PrivacyMode.Direct || route.TorProvider is not null)
            throw new NotSupportedException("DirectHttpsTransport accepts Direct mode only.");
        if (request.Source.IsOnion || request.Source.Uri.Scheme != Uri.UriSchemeHttps)
            throw new NotSupportedException("Direct transport accepts public HTTPS destinations only.");

        using var message = new HttpRequestMessage(HttpMethod.Get, request.Source.Uri)
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
        if (request.RangeStart is long start)
        {
            message.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(start, null);
            if (request.IfRange is not null)
                message.Headers.TryAddWithoutValidation("If-Range", request.IfRange);
        }

        var response = await _client.SendAsync(
            message, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        try
        {
            var responseUri = response.RequestMessage?.RequestUri
                ?? throw new IOException("The HTTP response has no associated request URI.");
            var headers = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in response.Headers)
                headers[header.Key] = header.Value.ToArray();
            foreach (var header in response.Content.Headers)
                headers[header.Key] = header.Value.ToArray();

            var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            return new OutboundResponse(response.StatusCode, responseUri, headers,
                new OwnedResponseStream(body, response));
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private static async ValueTask<Stream> ConnectToValidatedAddressAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        var host = context.DnsEndPoint.Host;
        if (string.IsNullOrWhiteSpace(host) ||
            host.EndsWith(".onion", StringComparison.OrdinalIgnoreCase) ||
            context.DnsEndPoint.Port != 443)
            throw new IOException("The direct route refused a non-public HTTPS destination.");

        IPAddress[] addresses;
        try
        {
            addresses = await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
        }
        catch (SocketException ex)
        {
            throw new IOException("DNS resolution failed; direct connection refused.", ex);
        }

        if (addresses.Length == 0 || addresses.Any(address => !UrlPolicy.IsPublicAddress(address)))
            throw new IOException("DNS returned an address outside the allowed public-address policy.");

        Exception? lastError = null;
        foreach (var address in addresses.Distinct())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var client = new TcpClient(address.AddressFamily) { NoDelay = true };
            try
            {
                await client.ConnectAsync(address, context.DnsEndPoint.Port, cancellationToken)
                    .ConfigureAwait(false);
                if (!client.Connected || !Equals(client.Client.RemoteEndPoint is IPEndPoint remote
                        ? remote.Address : null, address))
                    throw new IOException("Connected socket endpoint did not match the validated DNS address.");
                return new OwnedSocketStream(client);
            }
            catch (Exception ex) when (ex is SocketException or IOException)
            {
                lastError = ex;
                client.Dispose();
            }
        }

        throw new IOException("Unable to connect to any validated public DNS address.", lastError);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _client.Dispose();
    }

    private sealed class OwnedSocketStream(TcpClient client) : Stream
    {
        private NetworkStream Inner => client.GetStream();
        public override bool CanRead => Inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => Inner.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => Inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => Inner.ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => Inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override void Write(byte[] buffer, int offset, int count) => Inner.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => Inner.WriteAsync(buffer, cancellationToken);
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => Inner.WriteAsync(buffer, offset, count, cancellationToken);
        public override void Flush() => Inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => Inner.FlushAsync(cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) client.Dispose(); base.Dispose(disposing); }
        public override ValueTask DisposeAsync() { client.Dispose(); GC.SuppressFinalize(this); return ValueTask.CompletedTask; }
    }

    private sealed class OwnedResponseStream(Stream inner, HttpResponseMessage response) : Stream
    {
        private bool _disposed;
        public override bool CanRead => !_disposed && inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed) { _disposed = true; inner.Dispose(); response.Dispose(); }
            base.Dispose(disposing);
        }
        public override async ValueTask DisposeAsync()
        {
            if (!_disposed) { _disposed = true; await inner.DisposeAsync().ConfigureAwait(false); response.Dispose(); }
            GC.SuppressFinalize(this);
        }
    }
}
