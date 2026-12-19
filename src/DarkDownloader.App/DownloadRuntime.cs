using System.Net;
using DarkDownloader.Core.Downloads;
using DarkDownloader.Core.Networking;

namespace DarkDownloader.App;

/// <summary>
/// Explicit runtime composition. No transport is silently selected and no
/// direct fallback is created. The caller must supply an approved-host list,
/// a configured Tor SOCKS endpoint and a destination folder.
/// </summary>
public sealed class DownloadRuntime : IDisposable
{
    private readonly IDisposable _transport;

    public DownloadQueue Queue { get; }
    public DownloadEngine Engine { get; }
    public NetworkRoutePolicy Route { get; }

    private DownloadRuntime(
        DownloadQueue queue,
        DownloadEngine engine,
        IDisposable transport,
        NetworkRoutePolicy route)
    {
        Queue = queue;
        Engine = engine;
        _transport = transport;
        Route = route;
    }

    public static DownloadRuntime CreateTorExternal(
        IPEndPoint loopbackSocksEndpoint,
        IEnumerable<string> approvedHosts,
        string destinationDirectory,
        long maximumBytes)
    {
        ArgumentNullException.ThrowIfNull(approvedHosts);
        var approval = new ExactHostApproval(approvedHosts);
        var queue = new DownloadQueue();
        var route = NetworkRoutePolicy.TorStrict(TorProviderMode.External);
        var transport = new TorSocks5HttpTransport(loopbackSocksEndpoint);
        try
        {
            var engine = new DownloadEngine(
                queue, approval, transport, route,
                new SafeDownloadWriter(destinationDirectory), maximumBytes);
            return new DownloadRuntime(queue, engine, transport, route);
        }
        catch
        {
            transport.Dispose();
            throw;
        }
    }


    public static DownloadRuntime CreateDirect(
        IEnumerable<string> approvedHosts,
        string destinationDirectory,
        long maximumBytes)
    {
        ArgumentNullException.ThrowIfNull(approvedHosts);
        var approval = new ExactHostApproval(approvedHosts);
        var queue = new DownloadQueue();
        var route = NetworkRoutePolicy.Direct();
        var transport = new DirectHttpsTransport();
        try
        {
            var engine = new DownloadEngine(
                queue, approval, transport, route,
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

    private sealed class ExactHostApproval : ISourceApproval
    {
        private readonly HashSet<string> _hosts;

        public ExactHostApproval(IEnumerable<string> hosts)
        {
            _hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var host in hosts)
            {
                if (string.IsNullOrWhiteSpace(host) || host.Contains('/') ||
                    host.Contains('@') || host.Contains(':') ||
                    !string.Equals(host, host.Trim(), StringComparison.Ordinal))
                    throw new ArgumentException("Approved sources must be bare normalized hostnames.", nameof(hosts));
                _hosts.Add(host.ToLowerInvariant());
            }
            if (_hosts.Count == 0)
                throw new ArgumentException("At least one explicitly approved hostname is required.", nameof(hosts));
        }

        public bool Contains(string normalizedHost) => _hosts.Contains(normalizedHost);
    }
}
