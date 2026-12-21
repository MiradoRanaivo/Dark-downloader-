namespace DarkDownloader.Core.Storage;

/// <summary>
/// Owns one uniquely named session directory and keeps an exclusive marker
/// handle open for the lifetime of the session. Stale-session cleanup only
/// considers GUID-named directories containing the marker created here.
/// </summary>
public sealed class SessionDirectoryLease : IDisposable
{
    private const string MarkerName = ".darkdl-session-lock";
    private readonly FileStream _lock;
    private bool _disposed;

    public string DirectoryPath { get; }

    private SessionDirectoryLease(string directoryPath, FileStream sessionLock)
    {
        DirectoryPath = directoryPath;
        _lock = sessionLock;
    }

    public static SessionDirectoryLease Create(string sessionsRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionsRoot);
        var root = PrivateStateDirectory.EnsureCreated(sessionsRoot);
        CleanupOrphanedSessions(root);

        var sessionPath = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sessionPath);
        try
        {
            var markerPath = Path.Combine(sessionPath, MarkerName);
            var marker = new FileStream(markerPath, FileMode.CreateNew, FileAccess.ReadWrite,
                FileShare.None, 1, FileOptions.None);
            if (OperatingSystem.IsLinux())
                File.SetUnixFileMode(markerPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return new SessionDirectoryLease(sessionPath, marker);
        }
        catch
        {
            if (Directory.Exists(sessionPath))
                Directory.Delete(sessionPath, recursive: true);
            throw;
        }
    }

    /// <summary>
    /// Removes only recognized session directories whose marker can be opened
    /// exclusively. Active sessions hold that marker with FileShare.None.
    /// Unrecognized directories and malformed names are deliberately ignored.
    /// </summary>
    public static void CleanupOrphanedSessions(string sessionsRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionsRoot);
        var root = PrivateStateDirectory.EnsureCreated(sessionsRoot);

        foreach (var candidate in Directory.EnumerateDirectories(root))
        {
            var name = Path.GetFileName(candidate);
            if (!Guid.TryParseExact(name, "N", out _))
                continue;

            var markerPath = Path.Combine(candidate, MarkerName);
            var markerInfo = new FileInfo(markerPath);
            markerInfo.Refresh();
            if (!markerInfo.Exists || markerInfo.LinkTarget is not null ||
                (markerInfo.Attributes & FileAttributes.ReparsePoint) != 0)
                continue;

            try
            {
                using var marker = new FileStream(markerPath, FileMode.Open, FileAccess.ReadWrite,
                    FileShare.None, 1, FileOptions.None);

                // Delete while holding the exclusive marker. If another
                // cleanup races, it cannot acquire this marker concurrently.
                foreach (var file in Directory.EnumerateFiles(candidate))
                {
                    if (!string.Equals(Path.GetFileName(file), MarkerName, StringComparison.Ordinal))
                        File.Delete(file);
                }
                foreach (var directory in Directory.EnumerateDirectories(candidate))
                    Directory.Delete(directory, recursive: true);

            }
            catch (IOException)
            {
                // A live session or an inaccessible/inconsistent directory is
                // left untouched; cleanup must never block app startup.
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }

            // Release the exclusive marker before deleting it (required on
            // Windows). The directory is uniquely named and only stale sessions
            // are considered, so a competing cleanup will simply retry safely.
            try
            {
                File.Delete(markerPath);
                Directory.Delete(candidate, recursive: false);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            }
            catch (IOException)
            {
                // A live session or an inaccessible/inconsistent directory is
                // left untouched; cleanup must never block app startup.
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lock.Dispose();
        if (Directory.Exists(DirectoryPath))
            Directory.Delete(DirectoryPath, recursive: true);
    }
}
