using System.Net;
using DarkDownloader.Core.Networking;
using DarkDownloader.Core.Security;
using Xunit;

namespace DarkDownloader.Core.Tests;

public sealed class DirectHttpsTransportTests
{
    private const string OnionHost = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.onion";

    [Fact]
    public async Task DirectTransportRejectsTorRouteWithoutFallback()
    {
        using var transport = new DirectHttpsTransport();
        var source = UrlPolicy.Inspect("https://media.example/file.bin");

        await Assert.ThrowsAsync<NotSupportedException>(() =>
            transport.SendAsync(new OutboundRequest(source, HttpMethod.Get),
                NetworkRoutePolicy.TorStrict(TorProviderMode.External)));
    }

    [Fact]
    public async Task DirectTransportRejectsOnionDestination()
    {
        using var transport = new DirectHttpsTransport();
        var source = UrlPolicy.Inspect($"http://{OnionHost}/file.bin");

        await Assert.ThrowsAsync<NotSupportedException>(() =>
            transport.SendAsync(new OutboundRequest(source, HttpMethod.Get),
                NetworkRoutePolicy.Direct()));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.0.0.1")]
    [InlineData("169.254.1.1")]
    [InlineData("192.168.1.1")]
    [InlineData("::1")]
    [InlineData("fc00::1")]
    [InlineData("fe80::1")]
    public void UrlPolicyRejectsNonPublicResolvedAddress(string value)
    {
        Assert.False(UrlPolicy.IsPublicAddress(IPAddress.Parse(value)));
    }

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("1.1.1.1")]
    public void UrlPolicyAcceptsRepresentativePublicAddress(string value)
    {
        Assert.True(UrlPolicy.IsPublicAddress(IPAddress.Parse(value)));
    }
}
