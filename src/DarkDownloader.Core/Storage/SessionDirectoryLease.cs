namespace DarkDownloader.Core.Storage;

/// <summary>
/// Owns one uniquely named session directory using retained directory handles
/// and keeps an exclusive marker open for the session lifetime. Cleanup only
/// removes single entries relative to those handles; it never recursively
/// traverses a directory tree or resolves a child path again.
/// </summary>
public sealed class SessionDirectoryLease : IDisposable
{
    private const string MarkerName = ".darkdl-session-lock";
    private const string CleanupLockName = ".darkdl-cleanup-lock";
    private readonly AnchoredDirectory _sessionsRoot;
    private readonly AnchoredDirectory _sessionDirectory;
    private readonly FileStream _lock;
    private bool _disposed;

    public string DirectoryPath { get; }

    private SessionDirectoryLease(string directoryPath, AnchoredDirectory sessionsRoot,
        AnchoredDirectory sessionDirectory, FileStream sessionLock)
    {
        DirectoryPath = directoryPath;
        _sessionsRoot = sessionsRoot;
        _sessionDirectory = sessionDirectory;
        _lock = sessionLock;
    }

    internal AnchoredDirectory OpenDirectoryHandle()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _sessionDirectory.Duplicate();
    }

    public static SessionDirectoryLease Create(string sessionsRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionsRoot);
        var rootPath = PrivateStateDirectory.EnsureCreated(sessionsRoot);
        CleanupOrphanedSessions(rootPath);
        var root = AnchoredDirectory.Open(rootPath);
        try
        {
            for (var attempt = 0; attempt < 10; attempt++)
            {
                var name = Guid.NewGuid().ToString("N");
                try { root.CreateDirectory(name); }
                catch (IOException) { continue; }

                AnchoredDirectory? session = null;
                FileStream? marker = null;
                try
                {
                    session = root.OpenDirectory(name);
                    marker = OpenExclusiveMarker(session, FileMode.CreateNew);
                    return new SessionDirectoryLease(Path.Combine(rootPath, name), root, session, marker);
                }
                catch
                {
                    marker?.Dispose();
                    session?.Dispose();
                    TryDeleteSession(root, name);
                    throw;
                }
            }
            throw new IOException("Could not allocate a unique session directory.");
        }
        catch
        {
            root.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Removes orphaned GUID-named sessions whose marker can be acquired
    /// exclusively. Each child is removed as one anchored entry. Unexpected
    /// subdirectories cause non-recursive removal to fail closed.
    /// </summary>
    public static void CleanupOrphanedSessions(string sessionsRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionsRoot);
        var rootPath = PrivateStateDirectory.EnsureCreated(sessionsRoot);
        using var root = AnchoredDirectory.Open(rootPath);

        FileStream cleanupLock;
        try
        {
            cleanupLock = root.OpenFile(CleanupLockName, FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None, bufferSize: 1);
        }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }
        catch (System.Security.SecurityException) { return; }

        using (cleanupLock)
        {
            foreach (var name in root.EnumerateEntries())
            {
                if (!Guid.TryParseExact(name, "N", out _)) continue;

                AnchoredDirectory? session = null;
                FileStream? marker = null;
                try
                {
                    session = root.OpenDirectory(name);
                    marker = OpenExclusiveMarker(session, FileMode.Open);
                }
                catch (IOException)
                {
                    marker?.Dispose();
                    session?.Dispose();
                    continue;
                }
                catch (UnauthorizedAccessException)
                {
                    marker?.Dispose();
                    session?.Dispose();
                    continue;
                }
                catch (System.Security.SecurityException)
                {
                    marker?.Dispose();
                    session?.Dispose();
                    continue;
                }

                try
                {
                    var entries = session!.EnumerateEntries()
                        .Where(entry => !string.Equals(entry, MarkerName, StringComparison.Ordinal))
                        .ToArray();
                    if (entries.Any(entry => !session.IsRegularFileEntry(entry)))
                        continue;

                    foreach (var entry in entries)
                    {
                        session.DeleteFile(entry);
                    }
                    session.DeleteOpenFile(marker!, MarkerName);
                    marker!.Dispose();
                    marker = null;
                    session.Dispose();
                    session = null;
                    root.DeleteDirectory(name);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (System.Security.SecurityException) { }
                finally
                {
                    marker?.Dispose();
                    session?.Dispose();
                }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            var entries = _sessionDirectory.EnumerateEntries()
                .Where(entry => !string.Equals(entry, MarkerName, StringComparison.Ordinal))
                .ToArray();
            if (entries.All(_sessionDirectory.IsRegularFileEntry))
            {
                foreach (var entry in entries) _sessionDirectory.DeleteFile(entry);
                _sessionDirectory.DeleteOpenFile(_lock, MarkerName);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.SecurityException) { }
        finally
        {
            _lock.Dispose();
            _sessionDirectory.Dispose();
        }

        try { _sessionsRoot.DeleteDirectory(Path.GetFileName(DirectoryPath)); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.SecurityException) { }
        finally { _sessionsRoot.Dispose(); }
    }

    private static FileStream OpenExclusiveMarker(AnchoredDirectory session, FileMode mode)
    {
        if (!OperatingSystem.IsWindows())
            return session.OpenFile(MarkerName, mode, FileAccess.ReadWrite, FileShare.None, bufferSize: 1);

        // Windows needs FILE_SHARE_DELETE on an open child file before its
        // containing directory can be renamed. Use a byte-range lock to retain
        // exclusive session ownership while permitting that safe rename.
        var marker = session.OpenFile(MarkerName, mode, FileAccess.ReadWrite,
            FileShare.ReadWrite | FileShare.Delete, bufferSize: 1);
        try
        {
            marker.Lock(0, 1);
            return marker;
        }
        catch
        {
            marker.Dispose();
            throw;
        }
    }

    private static void TryDeleteSession(AnchoredDirectory root, string name)
    {
        try
        {
            using var session = root.OpenDirectory(name);
            foreach (var entry in session.EnumerateEntries()) session.DeleteEntry(entry);
            session.Dispose();
            root.DeleteDirectory(name);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.SecurityException) { }
    }
}
