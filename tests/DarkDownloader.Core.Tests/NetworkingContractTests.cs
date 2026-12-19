using System.Net;
using System.Net.Http;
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
}
