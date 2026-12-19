# Dark Downloader desktop app

Cross-platform Avalonia desktop shell for Windows and Linux.

## Current scope
- Dark Fluent UI and URL submission.
- URLs are passed through `DarkDownloader.Core.DownloadQueue` and its URL policy.
- The visible queue uses safe summaries (hostname/status only), not complete URLs.
- Adding a URL never starts network activity.

## Runtime integration status
The UI shell is connected to the Core queue. Actual download execution is intentionally not enabled yet: the Core currently has a Tor SOCKS5 external transport, but no verified Direct transport or managed-Tor lifecycle implementation. A future runtime composition must provide a transport matching the selected route and must fail closed. Do not add an automatic direct fallback.

Build/run with .NET 11 SDK:
```sh
dotnet run --project src/DarkDownloader.App/DarkDownloader.App.csproj
```
