using DarkDownloader.Core.Downloads;
using DarkDownloader.Core.Networking;

namespace DarkDownloader.App;

/// <summary>
/// Explicit Direct HTTPS runtime. The UI and engine receive the same queue
/// and the same mutable approval registry. Tor remains a separate, explicit
/// runtime and is not silently substituted for Direct.
/// </summary>
public sealed class DownloadRuntime : IDisposable
{
    private readonly IDisposable _transport;

    public DownloadQueue Queue { get; }
    public DownloadEngine Engine { get; }
    public NetworkRoutePolicy Route { get; }

    private DownloadRuntime(DownloadQueue queue, DownloadEngine engine,
        IDisposable transport, NetworkRoutePolicy route)
    {
        Queue = queue;
        Engine = engine;
        _transport = transport;
        Route = route;
    }

    public static DownloadRuntime CreateDirect(
        DownloadQueue queue,
        ISourceApproval approvedSources,
        string destinationDirectory,
        long maximumBytes)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(approvedSources);
        var route = NetworkRoutePolicy.Direct();
        var transport = new DirectHttpsTransport();
        try
        {
            var engine = new DownloadEngine(queue, approvedSources, transport, route,
                new SafeDownloadWriter(destinationDirectory), maximumBytes);
            return new DownloadRuntime(queue, engine, transport, route);
        }
        catch
        {
            transport.Dispose();
            throw;
        }
    }

    public void Dispose() => _transport.Dispose();
}