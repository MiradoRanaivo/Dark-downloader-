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
            TryDeletePlainSessionDirectory(sessionPath);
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

        // Serialize cleanup across app processes. Per-session locks protect live
        // sessions; this root lock prevents two startup cleaners racing while a
        // stale marker is released and removed.
        FileStream cleanupLock;
        var cleanupLockPath = Path.Combine(root, ".darkdl-cleanup-lock");
        try
        {
            EnsureNotLinkOrReparsePoint(cleanupLockPath);
            cleanupLock = new FileStream(cleanupLockPath, FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None, 1, FileOptions.None);
            if (OperatingSystem.IsLinux())
                File.SetUnixFileMode(cleanupLockPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }

        using (cleanupLock)
        {
            foreach (var candidate in Directory.EnumerateDirectories(root))
            {
                var name = Path.GetFileName(candidate);
                if (!Guid.TryParseExact(name, "N", out _))
                    continue;

                if (!IsPlainSessionDirectory(candidate))
                    continue;

                var markerPath = Path.Combine(candidate, MarkerName);
                if (!File.Exists(markerPath) || IsLinkOrReparsePoint(markerPath))
                    continue;

                try
                {
                    using (var marker = new FileStream(markerPath, FileMode.Open, FileAccess.ReadWrite,
                        FileShare.None, 1, FileOptions.None))
                    {
                        if (!IsPlainSessionDirectory(candidate))
                            continue;

                        foreach (var file in Directory.EnumerateFiles(candidate))
                        {
                            if (!string.Equals(Path.GetFileName(file), MarkerName, StringComparison.Ordinal))
                                File.Delete(file);
                        }
                    }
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

                // The exclusive marker is released before deletion because Windows
                // does not permit deleting an open file without delete sharing.
                try
                {
                    if (!IsPlainSessionDirectory(candidate))
                        continue;
                    File.Delete(markerPath);
                    if (Directory.Exists(candidate))
                        Directory.Delete(candidate, recursive: false);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lock.Dispose();
        TryDeletePlainSessionDirectory(DirectoryPath);
    }

    private static bool TryDeletePlainSessionDirectory(string path)
    {
        try
        {
            if (!IsPlainSessionDirectory(path))
                return false;

            foreach (var file in Directory.EnumerateFiles(path))
            {
                if (IsLinkOrReparsePoint(file))
                    return false;
            }

            foreach (var file in Directory.EnumerateFiles(path))
                File.Delete(file);
            Directory.Delete(path, recursive: false);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static bool IsPlainSessionDirectory(string path)
    {
        try
        {
            if (!Directory.Exists(path) || IsLinkOrReparsePoint(path))
                return false;

            // Session contents are flat. Nested directories are unexpected and
            // are never traversed or recursively deleted.
            return !Directory.EnumerateDirectories(path).Any();
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static bool IsLinkOrReparsePoint(string path)
    {
        FileSystemInfo info = new DirectoryInfo(path);
        info.Refresh();
        return info.LinkTarget is not null ||
            (info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0);
    }

    private static void EnsureNotLinkOrReparsePoint(string path)
    {
        if (IsLinkOrReparsePoint(path))
            throw new System.Security.SecurityException("Session storage must not contain links or reparse points.");
    }
}
