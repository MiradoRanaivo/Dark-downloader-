# Dark Downloader cross-platform migration

## Goals

- Preserve the existing Windows implementation on the `main` branch.
- Introduce a platform-neutral .NET core before replacing the UI.
- Support Windows and Linux through a cross-platform UI.
- Support Direct, Tor External and Tor Managed connection profiles.
- Make Tor Strict fail closed: a missing or unhealthy Tor route must never
  trigger a direct-network fallback.
- Support arbitrary HTTP response bodies while retaining URL/source approval,
  TLS validation, size limits and safe file handling.

## Current branch

This work is performed on `feature/cross-platform-core`.

## Stages

1. **Core extraction** — introduce platform-neutral download models and
   lifecycle states; migrate existing policy and queue logic in small steps.
2. **Network boundary** — define a single outbound transport abstraction.
   Direct and Tor transports must be separate implementations. Tor Strict
   must not be able to obtain a direct transport.
3. **Tor providers** — implement External and Managed providers with explicit
   readiness checks, remote hostname resolution, timeouts and fail-closed
   behavior. Do not claim leak protection based only on a UI status.
4. **Universal download engine** — stream arbitrary content, enforce limits
   while streaming, sanitize filenames, support cancellation and safe resume.
5. **Cross-platform UI** — migrate to Avalonia after Core and transport
   contracts are testable.
6. **Verification and packaging** — add Windows/Linux CI, network leak tests,
   security tests and platform packaging.

## Security invariants

- TLS certificate validation remains enabled.
- Automatic redirects are disabled until each redirect target is revalidated.
- No direct fallback is permitted in Tor Strict.
- Onion destinations are only reachable through a Tor transport.
- Public-source DNS/IP validation must be resistant to rebinding and
  connection-time resolution changes.
- Full URLs, credentials, query strings and fragments must not be written to
  logs or analytics.
- Downloads are data only: never execute or extract them automatically.
- Enforce the maximum byte count while streaming, regardless of
  Content-Length.
- Resume only when the server validators and partial-file state are compatible.

## Compatibility and migration

The existing root-level Windows application remains untouched during the
initial extraction. New code lives under `src/` and tests under `tests/`.
A later migration commit can move shared logic after parity tests exist.

## Validation checklist

- [ ] Core builds on the selected .NET SDK.
- [ ] Existing self-tests still pass on the legacy application.
- [ ] Tor unavailable in Tor Strict results in a blocked transfer.
- [ ] No DNS request for a remote destination escapes the Tor transport.
- [ ] IPv4 and IPv6 leak tests pass.
- [ ] Redirects to loopback, private and link-local addresses are rejected.
- [ ] Oversized streams are stopped even without Content-Length.
- [ ] Windows and Linux builds run in CI.
