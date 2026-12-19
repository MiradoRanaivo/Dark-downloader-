# Dark Downloader desktop app

Cross-platform Avalonia desktop shell for Windows and Linux.

## Current scope
- Dark Fluent UI and URL submission.
- URLs are passed through `DarkDownloader.Core.DownloadQueue` and its URL policy.
- The visible queue uses safe summaries (hostname/status only), not complete URLs.
- A user can explicitly approve or deny a pending request for its exact hostname.
- Approval is per queue item and in-memory only; it is not a persistent allow-list.
- Adding or approving a URL never starts network activity.

## Runtime integration status
The UI shell currently exposes safe queue and source-decision operations only. It does not yet execute downloads. The Core now contains a Direct HTTPS transport with connection-time DNS answer checks and exact-IP socket connection, plus the Tor SOCKS5 external transport. Neither transport has yet been wired to the desktop UI. Managed-Tor lifecycle and OS firewall/kill-switch integration are not implemented. The current runtime composition is not yet wired to the UI. A future runtime must provide a transport matching the selected route and must fail closed. Do not add an automatic direct fallback.

## Build/run with .NET 11 SDK
```sh
dotnet restore DarkDownloader.sln
dotnet build DarkDownloader.sln --configuration Release
dotnet run --project src/DarkDownloader.App/DarkDownloader.App.csproj
dotnet test DarkDownloader.sln --configuration Release
```
