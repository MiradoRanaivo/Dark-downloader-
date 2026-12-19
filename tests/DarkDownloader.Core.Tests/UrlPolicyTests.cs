using System.Net;
using DarkDownloader.Core.Security;
using Xunit;

namespace DarkDownloader.Core.Tests;

public sealed class UrlPolicyTests
{
    [Fact]
    public void AcceptsPublicHttpsHostname()
    {
        var result = UrlPolicy.Inspect("https://media.example/video");
        Assert.Equal("media.example", result.Host);
        Assert.False(result.IsOnion);
    }

    [Fact]
    public void AcceptsV3OnionOverHttp()
    {
        var host = new string('a', 56) + ".onion";
        var result = UrlPolicy.Inspect("http://" + host + "/file");
        Assert.Equal(host, result.Host);
        Assert.True(result.IsOnion);
    }

    [Theory]
    [InlineData("file:///etc/passwd")]
    [InlineData("http://media.example/file")]
    [InlineData("https://user:pass@media.example/file")]
    [InlineData("https://127.0.0.1/file")]
    [InlineData("https://localhost/file")]
    [InlineData("https://short.onion/file")]
    [InlineData("https://media.example:8443/file")]
    [InlineData("https://media.example/file#fragment")]
    [InlineData("https://media.example./file")]
    public void RejectsDisallowedUrls(string url) =>
        Assert.Throws<ArgumentException>(() => UrlPolicy.Inspect(url));

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.0.0.1")]
    [InlineData("169.254.1.1")]
    [InlineData("192.0.0.8")]
    [InlineData("::1")]
    [InlineData("fc00::1")]
    [InlineData("fe80::1")]
    [InlineData("2001:db8::1")]
    [InlineData("2001:10::1")]
    [InlineData("2001:20::1")]
    [InlineData("2002:0808:0808::1")]
    public void RejectsNonPublicAddresses(string value) =>
        Assert.False(UrlPolicy.IsPublicAddress(IPAddress.Parse(value)));

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("1.1.1.1")]
    [InlineData("2606:4700:4700::1111")]
    public void AcceptsPublicAddresses(string value) =>
        Assert.True(UrlPolicy.IsPublicAddress(IPAddress.Parse(value)));

    [Fact]
    public void RejectsIpv4MappedPrivateIpv6Address() =>
        Assert.False(UrlPolicy.IsPublicAddress(IPAddress.Parse("::ffff:127.0.0.1")));

    [Fact]
    public void NormalizesInternationalHostname()
    {
        Assert.Equal("xn--bcher-kva.example", UrlPolicy.NormalizeSourceHost("bücher.example"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("*.example.com")]
    [InlineData("example.com/path")]
    [InlineData("127.0.0.1")]
    public void RejectsInvalidApprovedHostnames(string host) =>
        Assert.Throws<ArgumentException>(() => UrlPolicy.NormalizeSourceHost(host));
}
