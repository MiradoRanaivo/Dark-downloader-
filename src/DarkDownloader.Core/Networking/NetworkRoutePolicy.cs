namespace DarkDownloader.Core.Networking;

public enum PrivacyMode
{
    Direct,
    TorStrict
}

public enum TorProviderMode
{
    External,
    Managed
}

/// <summary>
/// Explicit routing intent. TorStrict is fail-closed: a transport must throw
/// when Tor is unavailable and must never retry through the direct network.
/// </summary>
public sealed record NetworkRoutePolicy
{
    public PrivacyMode PrivacyMode { get; }
    public TorProviderMode? TorProvider { get; }

    public NetworkRoutePolicy(PrivacyMode privacyMode, TorProviderMode? torProvider = null)
    {
        if (!Enum.IsDefined(privacyMode))
            throw new ArgumentOutOfRangeException(nameof(privacyMode));

        if (privacyMode == PrivacyMode.Direct && torProvider is not null)
            throw new ArgumentException("Direct routing cannot select a Tor provider.", nameof(torProvider));

        if (privacyMode == PrivacyMode.TorStrict && torProvider is null)
            throw new ArgumentException("TorStrict requires an explicit Tor provider.", nameof(torProvider));

        if (torProvider is not null && !Enum.IsDefined(torProvider.Value))
            throw new ArgumentOutOfRangeException(nameof(torProvider));

        PrivacyMode = privacyMode;
        TorProvider = torProvider;
    }

    public static NetworkRoutePolicy Direct() => new(PrivacyMode.Direct);

    public static NetworkRoutePolicy TorStrict(TorProviderMode provider) =>
        new(PrivacyMode.TorStrict, provider);
}
