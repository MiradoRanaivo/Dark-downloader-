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
    private readonly SessionDirectoryLease _sessionLease;
    private bool _disposed;

    public DownloadQueue Queue { get; }
    public DownloadEngine Engine { get; }
    public NetworkRoutePolicy Route { get; }

    private DownloadRuntime(DownloadQueue queue, DownloadEngine engine,
        IDisposable transport, NetworkRoutePolicy route, SessionDirectoryLease sessionLease)
    {
        Queue = queue;
        Engine = engine;
        _transport = transport;
        Route = route;
        _sessionLease = sessionLease;
    }

    public static DownloadRuntime CreateDirect(
        DownloadQueue queue,
        ISourceApproval approvedSources,
        string destinationDirectory,
        long maximumBytes)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(approvedSources);
        var sessionsRoot = Path.Combine(PrivateStateDirectory.ResolvePath(), "sessions");
        var sessionLease = SessionDirectoryLease.Create(sessionsRoot);
        var partialStore = new PartialDownloadStore(sessionLease.DirectoryPath);
        var route = NetworkRoutePolicy.Direct();
        var transport = new DirectHttpsTransport();
        try
        {
            var engine = new DownloadEngine(queue, approvedSources, transport, route,
                new SafeDownloadWriter(destinationDirectory), maximumBytes, partialStore: partialStore);
            return new DownloadRuntime(queue, engine, transport, route, sessionLease);
        }
        catch
        {
            transport.Dispose();
            sessionLease.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _transport.Dispose();
        _sessionLease.Dispose();
    }
}
