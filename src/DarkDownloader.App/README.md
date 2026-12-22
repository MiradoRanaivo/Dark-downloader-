# Dark Downloader desktop app

Cross-platform Avalonia desktop shell for Windows and Linux.

## Current scope
- Dark Fluent UI and URL submission.
- URLs are passed through the Core queue and URL policy.
- The visible queue shows host/status summaries, not complete source URLs.
- Each pending public HTTPS request requires an explicit exact-host approval.
- Approval is held in memory for the current app session; it is not persisted.
- Adding a URL or approving a host never starts network activity by itself.

## Direct HTTPS integration
- The UI and DownloadEngine share the same DownloadQueue instance.
- An in-memory ApprovedHostRegistry is shared with the engine.
- The Download button starts the Core DownloadEngine using Direct HTTPS only.
- The UI reports actual bytes written by the safe writer. A percentage is shown when a valid Content-Length is available; otherwise the progress indicator is indeterminate and displays received bytes.
- Pause is available after the first committed resumable checkpoint. It marks the queue item Paused before cancelling the active read, preserving only committed bytes for resume during the current app session. Explicit cancellation deletes partial bytes and metadata immediately.
- Resume rechecks the exact source-host approval and validates the HTTP 206 response, Content-Range and representation validator before appending bytes. Progress is reported for resumed transfers too.
- Cancel signals the active request's cancellation token. The Core queue transitions to Cancelled and deletes partial bytes and metadata immediately. Pause is the only action that preserves validated checkpoints for same-session resume.
- Each app launch creates a unique GUID-named partial-download directory in private session storage and holds an exclusive session marker while running. At startup, recognized old session directories whose marker is no longer locked are cleaned up; active sessions and unrecognized directories are left untouched. Normal shutdown removes the current session directory.
- Completed files are saved under the user's Documents/Dark Downloader directory.
- The current per-file size limit is 10 GiB.
- Onion requests are shown as requiring Tor and cannot be approved in this Direct-only UI.

## Deliberate limitations
- Tor external and managed modes are not yet exposed in the UI. There is no silent direct fallback.
- Pause and resume are available in the UI for checkpointed transfers. Pause cannot take effect until the first resumable checkpoint has been committed.
- Concurrency controls and a persistent download history are not implemented. Resume remains limited to the current app session; restarting the application intentionally discards the session's partial state.
- The app currently supports public HTTPS downloads only; HTTP and onion destinations are not enabled by this UI.
- Direct transport DNS/IP pinning and the filesystem writer still require broader adversarial testing on Windows and Linux.
- No OS-level kill switch is implemented. Do not interpret Direct mode as providing Tor-style anonymity or firewall leak protection.

## Linux x64 package

The Linux CI workflow publishes a framework-dependent `linux-x64` application artifact named `dark-downloader-linux-x64`. Download it from the successful GitHub Actions run. The target machine must have the .NET 11 runtime and the native desktop dependencies required by Avalonia installed.

To publish locally from a Linux machine:

```sh
dotnet publish src/DarkDownloader.App/DarkDownloader.App.csproj --configuration Release --runtime linux-x64 --self-contained false --output dist/linux-x64
```

## Build/run with .NET 11 SDK
```sh
dotnet restore DarkDownloader.sln
dotnet build DarkDownloader.sln --configuration Release
dotnet run --project src/DarkDownloader.App/DarkDownloader.App.csproj
dotnet test DarkDownloader.sln --configuration Release
```
