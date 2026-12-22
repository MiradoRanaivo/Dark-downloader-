using DarkDownloader.Core.Downloads;
using DarkDownloader.Core.Networking;
using DarkDownloader.Core.Storage;

namespace DarkDownloader.App;

public sealed class DownloadRuntime : IDisposable
{
    private readonly IDisposable _transport;
    private readonly SessionDirectoryLease _sessionLease;
    private bool _disposed;

    public DownloadQueue Queue { get; }
    public DownloadEngine Engine { get; }
    public NetworkRoutePolicy Route { get; }
    public PartialDownloadStore PartialStore { get; }

    private DownloadRuntime(DownloadQueue queue, DownloadEngine engine, IDisposable transport,
        NetworkRoutePolicy route, SessionDirectoryLease sessionLease, PartialDownloadStore partialStore)
    {
        Queue = queue;
        Engine = engine;
        _transport = transport;
        Route = route;
        _sessionLease = sessionLease;
        PartialStore = partialStore;
    }

    public static DownloadRuntime CreateDirect(DownloadQueue queue, ISourceApproval approvedSources,
        string destinationDirectory, long maximumBytes)
    {
        var sessionsRoot = Path.Combine(PrivateStateDirectory.ResolvePath(), "sessions");
        return CreateDirect(queue, approvedSources, destinationDirectory, maximumBytes, sessionsRoot);
    }

    internal static DownloadRuntime CreateDirect(DownloadQueue queue, ISourceApproval approvedSources,
        string destinationDirectory, long maximumBytes, string sessionsRoot)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(approvedSources);
        var sessionLease = SessionDirectoryLease.Create(sessionsRoot);
        PartialDownloadStore? partialStore = null;
        DirectHttpsTransport? transport = null;
        try
        {
            partialStore = new PartialDownloadStore(sessionLease.DirectoryPath, sessionLease.OpenDirectoryHandle());
            var route = NetworkRoutePolicy.Direct();
            transport = new DirectHttpsTransport();
            var engine = new DownloadEngine(queue, approvedSources, transport, route,
                new SafeDownloadWriter(destinationDirectory), maximumBytes, partialStore: partialStore);
            return new DownloadRuntime(queue, engine, transport, route, sessionLease, partialStore);
        }
        catch
        {
            transport?.Dispose();
            partialStore?.Dispose();
            sessionLease.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _transport.Dispose(); }
        finally
        {
            PartialStore.Dispose();
            _sessionLease.Dispose();
        }
    }
}