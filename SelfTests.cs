using System.Net;

namespace ControlledVideoApp;

public static class SelfTests
{
    public static void Run()
    {
        ExpectValid("https://media.example/video.mp4", "media.example", isOnion: false);
        ExpectValid($"http://{new string('a', 56)}.onion/video.mp4", $"{new string('a', 56)}.onion", isOnion: true);
        ExpectInvalid("file:///etc/passwd");
        ExpectInvalid("http://media.example/video.mp4");
        ExpectInvalid("http://user:password@media.example/video.mp4");
        ExpectInvalid("http://127.0.0.1/video.mp4");
        ExpectInvalid("https://short.onion/video.mp4");
        ExpectInvalid("https://media.example:8443/video.mp4");
        ExpectInvalid("http://localhost/video.mp4");

        Assert(!UrlPolicy.IsPublicAddress(IPAddress.Parse("127.0.0.1")), "Loopback must not be public.");
        Assert(!UrlPolicy.IsPublicAddress(IPAddress.Parse("10.0.0.1")), "Private IPv4 must not be public.");
        Assert(!UrlPolicy.IsPublicAddress(IPAddress.Parse("::1")), "IPv6 loopback must not be public.");
        Assert(!UrlPolicy.IsPublicAddress(IPAddress.Parse("2001:db8::1")), "Documentation IPv6 must not be public.");
        Assert(UrlPolicy.IsPublicAddress(IPAddress.Parse("8.8.8.8")), "A public IPv4 address should pass.");

        var testDirectory = Path.Combine(Path.GetTempPath(), $"controlled-video-app-selftest-{Guid.NewGuid():N}");
        Directory.CreateDirectory(testDirectory);
        try
        {
            var catalog = new SourceCatalog(Path.Combine(testDirectory, "sources.json"));
            var queue = new RequestQueue();
            var request = queue.Submit("https://media.example/video.mp4");
            Assert(request.Status == RequestStatus.Pending, "New requests must be pending.");
            ExpectThrows<InvalidOperationException>(() => queue.Approve(request.Id, catalog));
            catalog.Add("media.example");
            request = queue.Approve(request.Id, catalog);
            Assert(request.Status == RequestStatus.Approved, "An approved source should permit manual approval.");
            catalog.Remove("media.example");
            ExpectThrows<InvalidOperationException>(() => queue.BeginDownload(request.Id, catalog));
        }
        finally
        {
            Directory.Delete(testDirectory, recursive: true);
        }

        Console.WriteLine("Tous les tests de sécurité et de workflow ont réussi.");
    }

    private static void ExpectValid(string value, string expectedHost, bool isOnion)
    {
        var result = UrlPolicy.Inspect(value);
        Assert(result.Host == expectedHost, $"Unexpected host for {value}.");
        Assert(result.IsOnion == isOnion, $"Unexpected onion classification for {value}.");
    }

    private static void ExpectInvalid(string value) =>
        ExpectThrows<ArgumentException>(() => UrlPolicy.Inspect(value));

    private static void ExpectThrows<TException>(Action action) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
