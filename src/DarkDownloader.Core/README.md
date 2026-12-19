# DarkDownloader.Core

Platform-neutral domain and security primitives. This project must not depend
on Avalonia, Win32, Linux desktop APIs, or a concrete network transport.

## Build and test

From the repository root:

```bash
dotnet restore DarkDownloader.sln
dotnet build DarkDownloader.sln --configuration Release
dotnet test DarkDownloader.sln --configuration Release
```

## Security boundary

`UrlPolicy` validates URL syntax, protocol, hostname class and standard ports.
It does **not** prove that a hostname resolves to a public IP. A transport must
validate the actual destination at connection time. Tor transports must resolve
remote names through Tor and must never fall back to direct networking in
strict mode.

The download queue is in-memory. Full source URLs are not part of the
persistable `DownloadItem` model or audit contract.
