using DarkDownloader.Core.Downloads;
using DarkDownloader.Core.Networking;
using DarkDownloader.Core.Security;
using Xunit;

namespace DarkDownloader.Core.Tests;

public sealed class RedirectPolicyTests
{
    private sealed class ApprovedHosts(params string[] hosts) : ISourceApproval
    {
        private readonly HashSet<string> _hosts = new(hosts, StringComparer.OrdinalIgnoreCase);
        public bool Contains(string normalizedHost) => _hosts.Contains(normalizedHost);
    }

    [Fact]
    public void AllowsApprovedRelativeRedirect()
    {
        var current = new Uri("https://media.example/files/start");
        var result = RedirectPolicy.InspectTarget(current, "../next.bin",
            new ApprovedHosts("media.example"), redirectsAlreadyFollowed: 0);

        Assert.Equal("https://media.example/next.bin", result.Uri.AbsoluteUri);
    }

    [Fact]
    public void AllowsApprovedCrossHostHttpsRedirect()
    {
        var current = new Uri("https://media.example/start");
        var result = RedirectPolicy.InspectTarget(current, "https://cdn.example/file",
            new ApprovedHosts("media.example", "cdn.example"), redirectsAlreadyFollowed: 0);

        Assert.Equal("cdn.example", result.Host);
    }

    [Fact]
    public void RejectsUnapprovedRedirectHost()
    {
        Assert.Throws<InvalidOperationException>(() =>
            RedirectPolicy.InspectTarget(new Uri("https://media.example/start"),
                "https://unknown.example/file", new ApprovedHosts("media.example"), 0));
    }

    [Fact]
    public void RejectsHttpsDowngrade()
    {
        Assert.Throws<InvalidOperationException>(() =>
            RedirectPolicy.InspectTarget(new Uri("https://media.example/start"),
                "http://aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.onion/file",
                new ApprovedHosts("media.example", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.onion"), 0));
    }

    [Fact]
    public void RejectsRedirectLimit()
    {
        Assert.Throws<InvalidOperationException>(() =>
            RedirectPolicy.InspectTarget(new Uri("https://media.example/start"),
                "/next", new ApprovedHosts("media.example"), redirectsAlreadyFollowed: 5));
    }

    [Fact]
    public void RejectsUnsafeRedirectUri()
    {
        Assert.Throws<ArgumentException>(() =>
            RedirectPolicy.InspectTarget(new Uri("https://media.example/start"),
                "https://user:pass@media.example/file", new ApprovedHosts("media.example"), 0));
    }
}
