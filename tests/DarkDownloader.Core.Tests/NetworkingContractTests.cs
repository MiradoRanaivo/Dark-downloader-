using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using DarkDownloader.Core.Networking;
using DarkDownloader.Core.Security;
using Xunit;

namespace DarkDownloader.Core.Tests;

public sealed class NetworkingContractTests
{
    [Fact]
    public void DirectRouteDoesNotAcceptTorProvider() =>
        Assert.Throws<ArgumentException>(() =>
            new NetworkRoutePolicy(PrivacyMode.Direct, TorProviderMode.External));

    [Fact]
    public void TorStrictRequiresExplicitProvider() =>
        Assert.Throws<ArgumentException>(() =>
            new NetworkRoutePolicy(PrivacyMode.TorStrict));

    [Theory]
    [InlineData(TorProviderMode.External)]
    [InlineData(TorProviderMode.Managed)]
    public void TorStrictAcceptsExplicitProvider(TorProviderMode provider)
    {
        var policy = NetworkRoutePolicy.TorStrict(provider);
        Assert.Equal(PrivacyMode.TorStrict, policy.PrivacyMode);
        Assert.Equal(provider, policy.TorProvider);
    }

    [Fact]
    public void OutboundRequestRejectsMethodsOtherThanGet()
    {
        var source = UrlPolicy.Inspect("https://media.example/file");
        Assert.Throws<ArgumentException>(() =>
            new OutboundRequest(source, HttpMethod.Post));
    }

    [Fact]
    public void OutboundRequestRejectsIfRangeWithoutRange()
    {
        var source = UrlPolicy.Inspect("https://media.example/file");
        Assert.Throws<ArgumentException>(() =>
            new OutboundRequest(source, HttpMethod.Get, ifRange: "\"etag\""));
    }

    [Fact]
    public void OutboundRequestRejectsHeaderInjectionInValidator()
    {
        var source = UrlPolicy.Inspect("https://media.example/file");
        Assert.Throws<ArgumentException>(() =>
            new OutboundRequest(source, HttpMethod.Get, 100, "etag\r\nHost: attacker.example"));
    }

    [Fact]
    public void OutboundRequestAcceptsSafeRangeResume()
    {
        var source = UrlPolicy.Inspect("https://media.example/file");
        var request = new OutboundRequest(source, HttpMethod.Get, 100, "\"v1\"");
        Assert.Equal(100, request.RangeStart);
        Assert.Equal("\"v1\"", request.IfRange);
    }

    [Fact]
    public void ResponseRejectsNonHttpUri()
    {
        Assert.Throws<ArgumentException>(() =>
            new OutboundResponse(HttpStatusCode.OK, new Uri("file:///tmp/data"),
                new Dictionary<string, IReadOnlyList<string>>(), new MemoryStream()));
    }

    [Fact]
    public void ResponseRejectsUriWithUserInformation()
    {
        Assert.Throws<ArgumentException>(() =>
            new OutboundResponse(HttpStatusCode.OK, new Uri("https://user:pass@media.example/file"),
                new Dictionary<string, IReadOnlyList<string>>(), new MemoryStream()));
    }

    [Fact]
    public void ResponseSnapshotsHeaderValues()
    {
        var values = new List<string> { "private-value" };
        var headers = new Dictionary<string, IReadOnlyList<string>>
        {
            ["ETag"] = values
        };

        using var response = new OutboundResponse(HttpStatusCode.OK,
            new Uri("https://media.example/file"), headers, new MemoryStream());
        values[0] = "changed";

        Assert.Equal("private-value", Assert.Single(response.Headers["ETag"]));
    }

    [Fact]
    public async Task TorConnectorSendsDestinationAsRemoteDnsDomain()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = (IPEndPoint)listener.LocalEndpoint;

        var proxyTask = Task.Run(async () =>
        {
            using var accepted = await listener.AcceptTcpClientAsync();
            var stream = accepted.GetStream();

            var greeting = new byte[3];
            await stream.ReadExactlyAsync(greeting);
            Assert.Equal(new byte[] { 5, 1, 0 }, greeting);
            await stream.WriteAsync(new byte[] { 5, 0 });

            var header = new byte[5];
            await stream.ReadExactlyAsync(header);
            Assert.Equal((byte)5, header[0]);
            Assert.Equal((byte)1, header[1]);
            Assert.Equal((byte)3, header[3]);

            var hostLength = header[4];
            var hostAndPort = new byte[hostLength + 2];
            await stream.ReadExactlyAsync(hostAndPort);
            var host = Encoding.ASCII.GetString(hostAndPort, 0, hostLength);
            var port = (hostAndPort[^2] << 8) | hostAndPort[^1];

            await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 127, 0, 0, 1, 0, 1 });
            return (host, port);
        });

        await using var connection = await new TorSocks5Connector()
            .ConnectAsync("example.com", 443, endpoint);
        var observed = await proxyTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("example.com", observed.host);
        Assert.Equal(443, observed.port);
    }

    [Fact]
    public async Task TorConnectorRejectsNonLoopbackProxyEndpoint()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            new TorSocks5Connector().ConnectAsync("example.com", 443,
                new IPEndPoint(IPAddress.Parse("203.0.113.1"), 9050)));
    }

    [Fact]
    public async Task TorConnectorRejectsNonStandardDestinationPort()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            new TorSocks5Connector().ConnectAsync("example.com", 9050,
                new IPEndPoint(IPAddress.Loopback, 9050)));
    }

    [Fact]
    public async Task TorConnectorFailsClosedWhenProxyRequiresUnsupportedAuthentication()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = (IPEndPoint)listener.LocalEndpoint;

        var proxyTask = Task.Run(async () =>
        {
            using var accepted = await listener.AcceptTcpClientAsync();
            var stream = accepted.GetStream();
            var greeting = new byte[3];
            await stream.ReadExactlyAsync(greeting);
            await stream.WriteAsync(new byte[] { 5, 2 });
        });

        await Assert.ThrowsAsync<IOException>(() =>
            new TorSocks5Connector().ConnectAsync("example.com", 443, endpoint));
        await proxyTask.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
