using ControlledVideoApp;

if (args.Contains("--self-test", StringComparer.Ordinal))
{
    SelfTests.Run();
    return;
}

if (!OperatingSystem.IsWindows())
{
    Console.Error.WriteLine("L’interface native est réservée à Windows. --self-test reste disponible sur Linux.");
    return;
}

var paths = AppPaths.Create();
var sources = new SourceCatalog(Path.Combine(paths.DataDirectory, "approved-sources.json"));
var audit = new AuditLog(Path.Combine(paths.DataDirectory, "audit.jsonl"));
var requests = new RequestQueue();
var downloader = new DirectVideoDownloader(paths.DownloadDirectory, sources);

var application = new NativeWindowsApp(paths, sources, audit, requests, downloader);
application.Run();
