using DarkDownloader.Core.Downloads;
using DarkDownloader.Core.Networking;
using DarkDownloader.Core.Storage;

namespace DarkDownloader.App;

/// <summary>
/// Explicit Direct HTTPS runtime. The UI and engine receive the same queue
/// and the same mutable approval registry. Tor remains a separate, explicit
/// runtime and is not silently substituted for Direct.
/// </summary>
public sealed class DownloadRuntime : IDisposable
{
    private readonly IDisposable _transport;
    private readonly string _partialStoreDirectory;
    private bool _disposed;

    public DownloadQueue Queue { get; }
    public DownloadEngine Engine { get; }
    public NetworkRoutePolicy Route { get; }

    private DownloadRuntime(DownloadQueue queue, DownloadEngine engine,
        IDisposable transport, NetworkRoutePolicy route, string partialStoreDirectory)
    {
        Queue = queue;
        Engine = engine;
        _transport = transport;
        Route = route;
        _partialStoreDirectory = partialStoreDirectory;
    }

    public static DownloadRuntime CreateDirect(
        DownloadQueue queue,
        ISourceApproval approvedSources,
        string destinationDirectory,
        long maximumBytes)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(approvedSources);
        var sessionsRoot = PrivateStateDirectory.EnsureCreated(
            Path.Combine(PrivateStateDirectory.ResolvePath(), "sessions"));
        var partialStoreDirectory = Path.Combine(sessionsRoot, Guid.NewGuid().ToString("N"));
        var partialStore = new PartialDownloadStore(partialStoreDirectory);
        var route = NetworkRoutePolicy.Direct();
        var transport = new DirectHttpsTransport();
        try
        {
            var engine = new DownloadEngine(queue, approvedSources, transport, route,
                new SafeDownloadWriter(destinationDirectory), maximumBytes, partialStore: partialStore);
            return new DownloadRuntime(queue, engine, transport, route, partialStoreDirectory);
        }
        catch
        {
            transport.Dispose();
            if (Directory.Exists(partialStoreDirectory))
                Directory.Delete(partialStoreDirectory, recursive: true);
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _transport.Dispose();
        if (Directory.Exists(_partialStoreDirectory))
            Directory.Delete(_partialStoreDirectory, recursive: true);
    }
}