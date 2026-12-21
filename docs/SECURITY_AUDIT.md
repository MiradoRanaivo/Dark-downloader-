# Security audit — Core foundation

**Scope:** source review of the cross-platform Core URL policy, in-memory download queue, and xUnit tests on `feature/cross-platform-core`.

**Status:** partial code audit. This document is not a penetration-test report and does not certify the application as secure.

## Changes made in this audit

- The queue's `GetAll()` method now returns `DownloadRequestSummary`, which excludes the complete source URI, query string, and path. The full URI remains transient runtime data for the transfer layer.
- IPv6 destination classification now rejects additional special-purpose and transition ranges, including the 2001:0000/23 block and 2002::/16 (6to4).
- Hostname normalization rejects an empty hostname after trimming and trailing-dot normalization.
- Regression tests were added for special-purpose IPv6 ranges, IPv4-mapped private IPv6 addresses, invalid allow-list hostnames, and URL-free queue summaries.

## Network contract added

- Added `NetworkRoutePolicy` with explicit Direct and TorStrict modes. TorStrict requires choosing External or Managed and its contract forbids direct fallback.
- Added `IOutboundTransport`, `OutboundRequest`, and disposable `OutboundResponse` contracts. The interface documents manual redirect handling, remote DNS for Tor SOCKS5, connection-time IP pinning, and normal TLS validation.
- Added a low-level `TorSocks5Connector` that sends destination hostnames using SOCKS5 domain-address mode (ATYP=3), accepts only a loopback proxy IP, restricts destination ports to 80/443, uses a bounded handshake timeout, and fails closed if the proxy does not accept no-auth SOCKS5.
- `InspectedUrl` now has an internal constructor, preventing callers in other assemblies from forging a supposedly inspected URL.
- Added `TorSocks5HttpTransport`, an HTTP/1.1 transport wired through `SocketsHttpHandler.ConnectCallback` and the SOCKS5 connector. It passes destination hostnames to SOCKS5 (remote DNS), disables system proxy use, cookies, automatic redirects and automatic decompression, and has no direct fallback. Its current supported route is TorStrict with an external Tor SOCKS5 listener. The managed Tor provider and Direct transport are not implemented.

## Current transport limits and remaining risks

- The HTTP transport is covered by a local fake-SOCKS integration test, but it has not yet been exercised against a real Tor daemon or public/onion services. This is not proof against DNS, IPv4/IPv6, or operating-system-level leaks.
- Redirect responses are returned to the caller and are not followed. Added `RedirectPolicy.InspectTarget` to resolve relative Location values, re-run URL inspection, reject HTTPS downgrade, enforce a bounded redirect count, and require exact-host approval before the caller issues another request. The caller remains responsible for invoking this policy for each redirect.
- The transport currently handles one HTTP response at a time; safe file creation, size limits, content classification, hashing, and persistent download state remain separate work.
- The Tor Managed provider, Direct transport with validated-IP pinning, and OS firewall kill switch are not implemented.

## Safe download storage added

- Added `SafeDownloadWriter`, which writes to a randomly named temporary file inside the selected destination directory and only moves it into the final name after the stream completes.
- Enforces a caller-supplied positive maximum byte count while streaming; it aborts before writing bytes beyond the limit and removes its temporary file on failure or cancellation.
- Sanitizes untrusted filenames, replaces path separators/control characters, handles Windows device names on all platforms, and never overwrites an existing file (a numbered name is selected instead).
- Calculates SHA-256 incrementally and returns the digest with the final path and byte count. No source URL or response headers are persisted by this component.
- Tests cover successful writing/hash calculation, existing-file preservation, size-limit cleanup, and filename sanitization.
- **Remaining boundary:** this class assumes the selected destination directory itself is trusted. It does not defend against an attacker concurrently replacing that directory or its ancestors with symlinks/reparse points. A future platform-specific hardened directory handle implementation is required before claiming resistance to hostile local filesystem races.

## Download orchestration added

- Added `DownloadEngine` to connect the approved in-memory queue, selected `IOutboundTransport`, redirect policy and safe storage writer.
- The engine re-inspects the starting URL, sends one request at a time, handles only the standard redirect status codes, requires exactly one Location header, and re-inspects/re-approves every redirect before issuing another request.
- It refuses HTTPS downgrade through `RedirectPolicy`, enforces a configured redirect limit, accepts only HTTP 200 for a fresh download, checks a valid Content-Length against the configured size ceiling, and still relies on `SafeDownloadWriter` to enforce the limit while streaming when Content-Length is missing or dishonest.
- The caller must provide the privacy route and transport. The engine does not substitute a direct transport if the selected Tor route fails.
- Tests cover a successful approved transfer, refusal of an unapproved redirect target, and early rejection of an oversized Content-Length.
- Added `ResumeValidator` and `PartialContentValidator` as a strict foundation for a future resume flow. It requires HTTP 206, one syntactically valid `Content-Range` with a known total, the exact requested starting offset, a matching strong ETag or Last-Modified value, and a matching Content-Length when present. Weak ETags, ambiguous headers, unknown totals, and mismatches are rejected.
- Added `PartialDownloadStore` to create a request-ID-based `.part` file and compact JSON metadata containing only the normalized host, sanitized filename, byte counts, and selected validator. It excludes the full source URL, query string, credentials, cookies and unrelated response headers.
- The store appends only a caller-supplied `ValidatedContentRange`, enforces a byte ceiling, verifies the on-disk length against metadata, and rolls back appended bytes if the response is short, oversized, or cancelled. Metadata is replaced via a temporary file and rename.
- Tests cover metadata persistence, successful append, short-response rollback, metadata/file length mismatch, and deletion.
- Added an engine-level `ResumeAsync` flow connected to `PartialDownloadStore`: it rechecks source approval, sends Range + If-Range through the selected route, re-authorizes redirects, validates HTTP 206 / Content-Range / validator / total size before append, then hashes and safely publishes the completed partial file. Failed or paused requests can be explicitly re-authorized for another resume attempt.
- Added regression tests for a successful resumed transfer and changed-validator rejection without appending bytes.
- **Remaining limits:** automatic creation of partial state during a fresh interrupted transfer is not implemented; callers must currently create/manage the partial state through `PartialDownloadStore`. The in-memory queue means process-restart recovery of request and approval state is not implemented. Persistent history, content classification, response timeouts beyond the transport, and cancellation-specific queue status are also not implemented. A malformed Content-Length on fresh downloads is ignored as a hint, but the streaming byte limit remains authoritative.

## Important risks still open

These are requirements for the transport and storage layers; the current Core URL policy alone does not mitigate them.

1. **DNS rebinding / TOCTOU:** resolving a hostname and checking its IP is insufficient if the HTTP client resolves it again. The transport must resolve once, reject the entire answer set if any address is non-public (for public HTTPS), and connect to one of the exact validated IPs while preserving the original hostname for TLS SNI and certificate validation. Revalidate every new connection.
2. **Redirects:** automatic redirects must be disabled. Each redirect target must be parsed, re-approved, and routed through the selected privacy transport before following it. Never downgrade public HTTPS to HTTP.
3. **Tor strict mode:** use a real SOCKS5 implementation with remote DNS (hostname passed through SOCKS5), and fail closed. No direct-network fallback, including on proxy startup, DNS, or connection errors.
4. **IPv6 classification:** the current helper is deliberately conservative but is not a substitute for a maintained IANA special-purpose address registry or connection-time enforcement. Keep it deny-by-default and add coverage as the registry changes.
5. **File writes:** the download implementation must canonicalize the destination, prevent path traversal and symlink/reparse-point escapes, use safe temporary files, and enforce configured size limits before finalizing.
6. **Response handling:** enforce maximum header and body sizes, timeouts, redirect limits, and safe filename handling. Treat MIME type and extension as untrusted metadata.
7. **Secrets and logs:** never persist full URLs, credentials, cookies, authorization headers, or Tor control secrets. Redact exception messages and request headers before logging.
8. **Source approval:** implementations of `ISourceApproval` must store canonical values from `UrlPolicy.NormalizeSourceHost`; do not accept suffix, wildcard, or substring matching.
9. **Tor managed binaries:** verify official release provenance and cryptographic hashes/signatures before execution. Run with least privilege and verify process readiness.
10. **OS kill switch:** a C# proxy setting is not a kill switch. OS firewall rules and leak tests are required before claiming network-level leak prevention.

## Verification

- GitHub Actions workflow `Core CI` builds and tests on Ubuntu and Windows.
- The security changes trigger new CI runs. Their final results must be checked before treating this revision as verified.
- No claim is made here that DNS, IPv4/IPv6, or Tor traffic is leak-proof; those tests require the transport implementation.


## Implementation follow-up — 2026-12-21

The initial audit notes above describe an earlier implementation snapshot. The following items have since been implemented on `feature/cross-platform-core` and verified by the current Windows/Linux CI:

- Fresh responses with a positive Content-Length and a usable strong ETag or Last-Modified validator are automatically checkpointed while streaming. The partial state remains scoped to the current app session.
- Pause is exposed in the desktop UI after the first committed checkpoint. Resume rechecks exact-host approval and validates the 206 response, Content-Range and representation validator before appending.
- Validated resume bodies are checkpointed incrementally. An interrupted response preserves only metadata-synchronized bytes; the current uncommitted chunk is rolled back. An overlong response is rejected before its final chunk is committed.
- Explicit cancellation deletes partial bytes and metadata immediately. Pause and transient failures retain validated checkpoints only for the current app session.
- Session directories use unique GUID names and an exclusive marker. Recognized orphaned session directories are cleaned at startup; normal shutdown removes the active session directory.
- Transient request/header failures use a bounded retry policy. Response-body failures are not blindly retried; they must use the validated resume path.
- Final-file publication uses an atomic same-directory move without overwriting existing files. Concurrent publishers choose distinct suffixes without creating reservation files.

These changes do not close the previously documented platform-specific filesystem hardening, real-Tor integration, DNS/IP leak-testing, or OS firewall kill-switch gaps. CI success is build/test evidence, not a penetration-test or anonymity certification.
