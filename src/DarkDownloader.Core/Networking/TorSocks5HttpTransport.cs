using System.Net;
using System.Net.Http;
using System.Net.Sockets;

namespace DarkDownloader.Core.Networking;

/// <summary>
/// HTTP transport that sends every connection through an explicitly configured
/// local SOCKS5 endpoint. It never resolves destination hostnames locally,
/// follows no redirects, stores no cookies, and has no direct-network fallback.
/// Only the External Tor provider is supported by this transport.
/// </summary>
public sealed class TorSocks5HttpTransport : IOutboundTransport, IDisposable
{
    private readonly IPEndPoint _proxyEndpoint;
    private readonly TorSocks5Connector _connector;
    private readonly HttpClient _client;
    private bool _disposed;

    public TorSocks5HttpTransport(IPEndPoint proxyEndpoint, TorSocks5Connector? connector = null)
    {
        ArgumentNullException.ThrowIfNull(proxyEndpoint);
        if (!IPAddress.IsLoopback(proxyEndpoint.Address) || proxyEndpoint.Port is < 1 or > 65535)
            throw new ArgumentException("The Tor SOCKS endpoint must be a loopback IP and a valid port.", nameof(proxyEndpoint));

        _proxyEndpoint = new IPEndPoint(proxyEndpoint.Address, proxyEndpoint.Port);
        _connector = connector ?? new TorSocks5Connector();

        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            UseCookies = false,
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = TimeSpan.FromSeconds(20),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectCallback = ConnectThroughTorAsync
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

        if (route.PrivacyMode != PrivacyMode.TorStrict ||
            route.TorProvider != TorProviderMode.External)
            throw new NotSupportedException("This transport supports TorStrict with an external Tor SOCKS5 provider only. No direct fallback is available.");

        var uri = request.Source.Uri;
        using var message = new HttpRequestMessage(HttpMethod.Get, uri)
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact
        };

        if (request.RangeStart is long rangeStart)
        {
            message.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(rangeStart, null);
            if (request.IfRange is not null)
                message.Headers.TryAddWithoutValidation("If-Range", request.IfRange);
        }

        var response = await _client.SendAsync(
            message, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);

        try
        {
            var responseUri = response.RequestMessage?.RequestUri
                ?? throw new IOException("The HTTP response has no associated request URI.");

            // A redirect is returned to the caller, never followed here.
            var headers = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in response.Headers)
                headers[header.Key] = header.Value.ToArray();
            foreach (var header in response.Content.Headers)
                headers[header.Key] = header.Value.ToArray();

            var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var ownedBody = new ResponseOwnedStream(body, response, _client);
            return new OutboundResponse(response.StatusCode, responseUri, headers, ownedBody);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private async ValueTask<Stream> ConnectThroughTorAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        var connection = await _connector.ConnectAsync(
            context.DnsEndPoint.Host,
            context.DnsEndPoint.Port,
            _proxyEndpoint,
            cancellationToken).ConfigureAwait(false);

        return new ConnectionOwnedStream(connection);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _client.Dispose();
    }

    private sealed class ConnectionOwnedStream : Stream
    {
        private readonly Socks5Connection _connection;
        public ConnectionOwnedStream(Socks5Connection connection) => _connection = connection;
        private Stream Inner => _connection.Stream;
        public override bool CanRead => Inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => Inner.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => Inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => Inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => Inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => Inner.ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => Inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override void Write(byte[] buffer, int offset, int count) => Inner.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => Inner.WriteAsync(buffer, cancellationToken);
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => Inner.WriteAsync(buffer, offset, count, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) _connection.Dispose();
            base.Dispose(disposing);
        }
        public override async ValueTask DisposeAsync()
        {
            await _connection.DisposeAsync().ConfigureAwait(false);
            GC.SuppressFinalize(this);
        }
    }

    private sealed class ResponseOwnedStream : Stream
    {
        private readonly Stream _inner;
        private readonly HttpResponseMessage _response;
        private readonly HttpClient _client;
        private bool _disposed;

        public ResponseOwnedStream(Stream inner, HttpResponseMessage response, HttpClient client)
        {
            _inner = inner;
            _response = response;
            _client = client;
        }

        public override bool CanRead => !_disposed && _inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => _inner.ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => _inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;
                _inner.Dispose();
                _response.Dispose();
            }
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                _disposed = true;
                await _inner.DisposeAsync().ConfigureAwait(false);
                _response.Dispose();
            }
            GC.SuppressFinalize(this);
        }
    }
}
