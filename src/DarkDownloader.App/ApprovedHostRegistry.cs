using DarkDownloader.Core.Downloads;

namespace DarkDownloader.App;

/// <summary>
/// In-memory, exact-host approvals made explicitly in the current UI session.
/// It intentionally does not persist host approvals.
/// </summary>
public sealed class ApprovedHostRegistry : ISourceApproval
{
    private readonly object _gate = new();
    private readonly HashSet<string> _hosts = new(StringComparer.OrdinalIgnoreCase);

    public void Approve(string normalizedHost)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(normalizedHost);
        if (normalizedHost.Contains('/') || normalizedHost.Contains('@') ||
            normalizedHost.Contains(':') ||
            !string.Equals(normalizedHost, normalizedHost.Trim(), StringComparison.Ordinal))
            throw new ArgumentException("Approval must be an exact normalized hostname.", nameof(normalizedHost));
        lock (_gate) _hosts.Add(normalizedHost);
    }

    public bool Contains(string normalizedHost)
    {
        lock (_gate) return _hosts.Contains(normalizedHost);
    }
}