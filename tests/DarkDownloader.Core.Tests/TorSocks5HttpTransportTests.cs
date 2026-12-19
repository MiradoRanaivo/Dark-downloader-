using System.Net;
using System.Net.Sockets;
using System.Text;
using DarkDownloader.Core.Networking;
using DarkDownloader.Core.Security;
using Xunit;

namespace DarkDownloader.Core.Tests;

public sealed class TorSocks5HttpTransportTests
{
    private const string OnionHost = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.onion";

    [Fact]
    public async Task TransportSendsHttpRequestThroughSocksAndReturnsBody()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var proxyEndpoint = (IPEndPoint)listener.LocalEndpoint;
        string? requestedHost = null;

        var proxyTask = Task.Run(async () =>
        {
            using var accepted = await listener.AcceptTcpClientAsync();
            var stream = accepted.GetStream();

            var greeting = new byte[3];
            await stream.ReadExactlyAsync(greeting);
            await stream.WriteAsync(new byte[] { 5, 0 });

            var requestHeader = new byte[5];
            await stream.ReadExactlyAsync(requestHeader);
            Assert.Equal((byte)3, requestHeader[3]);
            var hostAndPort = new byte[requestHeader[4] + 2];
            await stream.ReadExactlyAsync(hostAndPort);
            requestedHost = Encoding.ASCII.GetString(hostAndPort, 0, requestHeader[4]);
            Assert.Equal(80, (hostAndPort[^2] << 8) | hostAndPort[^1]);
            await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 127, 0, 0, 1, 0, 1 });

            var requestBytes = new List<byte>();
            var one = new byte[1];
            while (await stream.ReadAsync(one) == 1)
            {
                requestBytes.Add(one[0]);
                var count = requestBytes.Count;
                if (count >= 4 && requestBytes[count - 4] == 13 &&
                    requestBytes[count - 3] == 10 && requestBytes[count - 2] == 13 &&
                    requestBytes[count - 1] == 10)
                    break;
            }

            var response = Encoding.ASCII.GetBytes(
                "HTTP/1.1 200 OK\r\nContent-Length: 5\r\nConnection: close\r\n\r\nhello");
            await stream.WriteAsync(response);
            return Encoding.ASCII.GetString(requestBytes.ToArray());
        });

        using var transport = new TorSocks5HttpTransport(proxyEndpoint);
        var source = UrlPolicy.Inspect($"http://{OnionHost}/payload.bin");
        await using var response = await transport.SendAsync(
            new OutboundRequest(source, HttpMethod.Get),
            NetworkRoutePolicy.TorStrict(TorProviderMode.External));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var reader = new StreamReader(response.Content);
        Assert.Equal("hello", await reader.ReadToEndAsync());
        var observedRequest = await proxyTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(OnionHost, requestedHost);
        Assert.Contains("GET /payload.bin HTTP/1.1", observedRequest);
    }

    [Fact]
    public async Task TransportRejectsDirectModeWithoutFallback()
    {
        using var transport = new TorSocks5HttpTransport(
            new IPEndPoint(IPAddress.Loopback, 9050));
        var source = UrlPolicy.Inspect($"http://{OnionHost}/file");

        await Assert.ThrowsAsync<NotSupportedException>(() =>
            transport.SendAsync(new OutboundRequest(source, HttpMethod.Get),
                NetworkRoutePolicy.Direct()));
    }

    [Fact]
    public async Task TransportRejectsManagedProviderUntilManagedTorExists()
    {
        using var transport = new TorSocks5HttpTransport(
            new IPEndPoint(IPAddress.Loopback, 9050));
        var source = UrlPolicy.Inspect($"http://{OnionHost}/file");

        await Assert.ThrowsAsync<NotSupportedException>(() =>
            transport.SendAsync(new OutboundRequest(source, HttpMethod.Get),
                NetworkRoutePolicy.TorStrict(TorProviderMode.Managed)));
    }
}
