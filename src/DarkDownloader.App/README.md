# Dark Downloader desktop app

Cross-platform Avalonia desktop shell for Windows and Linux.

## Current scope
- Dark Fluent UI and URL submission.
- URLs are passed through the Core queue and URL policy.
- The visible queue shows host/status summaries, not complete source URLs.
- Each pending public HTTPS request requires an explicit exact-host approval.
- Approval is in-memory for the current app session; it is not persisted.
- Adding a URL or approving a host never starts network activity by itself.

## Direct HTTPS integration
- The UI and DownloadEngine share the same DownloadQueue instance.
- An in-memory ApprovedHostRegistry is shared with the engine.
- The Download button starts the Core DownloadEngine using Direct HTTPS only.
- Completed files are saved under the user's Documents/Dark Downloader directory.
- The current per-file size limit is 10 GiB.
- Onion requests are shown as requiring Tor and cannot be approved in this Direct-only UI.
- The queue row is refreshed after completion or failure.

## Deliberate limitations
- Tor external and managed modes are not yet exposed in the UI. There is no silent direct fallback.
- Pause, cancel, live byte progress, concurrency controls, and resume UI are not implemented.
- The app currently supports public HTTPS downloads only; HTTP and onion destinations are not enabled by this UI.
- Direct transport DNS/IP pinning and the filesystem writer still require broader adversarial testing on Windows and Linux.
- No OS-level kill switch is implemented. Do not interpret Direct mode as providing Tor-style anonymity or firewall leak protection.

## Build/run with .NET 11 SDK
```sh
dotnet restore DarkDownloader.sln
dotnet build DarkDownloader.sln --configuration Release
dotnet run --project src/DarkDownloader.App/DarkDownloader.App.csproj
dotnet test DarkDownloader.sln --configuration Release
```
