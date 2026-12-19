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

## Resuming a partial transfer

The engine exposes `ResumeAsync(requestId, partialStore)` for a partial state
already present in `PartialDownloadStore`. It re-checks source approval, sends
`Range` and `If-Range` through the selected transport, re-authorizes every
redirect, requires a matching HTTP 206 / Content-Range / representation
validator, appends only validated bytes, then hashes and publishes the completed
file without overwriting an existing destination.

A failed or paused queue item can be explicitly re-authorized for another
resume attempt; approval is checked again. A changed validator, HTTP 200,
incorrect range, short body, or oversized body fails closed and does not append
unvalidated bytes.

**Not yet automatic:** fresh downloads do not yet create resumable state as
they stream, and the queue itself is in-memory. The caller must create/manage a
partial state through `PartialDownloadStore`; process-restart recovery of the
request/approval is not implemented. Do not describe this as automatic pause /
resume yet.

## Direct HTTPS transport

`DirectHttpsTransport` is an explicit Direct-mode-only transport. It disables
system proxy use, cookies, automatic redirects and automatic decompression. At
connection time it resolves the destination, rejects the entire DNS answer set
if any address fails the conservative `UrlPolicy.IsPublicAddress` check, and
connects to an exact validated IP address. The HTTP request retains its original
hostname for TLS SNI and normal certificate validation. Onion destinations and
non-Direct route policies are refused.

This is application-level DNS/IP validation, not an OS firewall or kill switch.
The conservative address classifier is not a substitute for a complete,
maintained special-purpose IP registry. IPv4/IPv6 leak behavior, DNS behavior
on each supported OS, and TLS hostname validation still require integration
testing before making security guarantees.
