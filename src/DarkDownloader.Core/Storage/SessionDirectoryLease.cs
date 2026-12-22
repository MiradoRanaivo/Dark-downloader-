namespace DarkDownloader.Core.Storage;

/// <summary>
/// Owns one uniquely named session directory. Cleanup only removes single
/// entries relative to retained directory handles; it never recursively
/// traverses a directory tree or resolves an absolute child path again.
///
/// Linux keeps the session directory handle and an flock-ed marker open for the
/// session lifetime. Windows (NTFS) refuses to rename a directory while any
/// handle is open beneath it, so the lease retains only the sessions root
/// handle, proves ownership with a named kernel object, and re-opens the
/// session directory relative to the root, verifying its file identity.
/// </summary>
public sealed class SessionDirectoryLease : IDisposable
{
    private const string MarkerName = ".darkdl-session-lock";
    private const string CleanupLockName = ".darkdl-cleanup-lock";
    private readonly AnchoredDirectory _sessionsRoot;
    private readonly AnchoredDirectory? _retainedDirectory; // Linux only
    private readonly DirectoryIdentity _identity; // Windows only
    private readonly SessionMarkerLease _lock;
    private bool _disposed;

    public string DirectoryPath { get; }

    private SessionDirectoryLease(string directoryPath, AnchoredDirectory sessionsRoot,
        AnchoredDirectory? retainedDirectory, DirectoryIdentity identity, SessionMarkerLease sessionLock)
    {
        DirectoryPath = directoryPath;
        _sessionsRoot = sessionsRoot;
        _retainedDirectory = retainedDirectory;
        _identity = identity;
        _lock = sessionLock;
    }

    internal AnchoredDirectory OpenDirectoryHandle()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return OpenSessionDirectory();
    }

    // Returns a handle owned by the caller.
    private AnchoredDirectory OpenSessionDirectory()
    {
        if (_retainedDirectory is not null) return _retainedDirectory.Duplicate();

        var directory = _sessionsRoot.OpenDirectory(Path.GetFileName(DirectoryPath));
        try
        {
            if (directory.GetIdentity() != _identity)
                throw new System.Security.SecurityException("The session directory was replaced.");
            return directory;
        }
        catch
        {
            directory.Dispose();
            throw;
        }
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
                SessionMarkerLease? marker = null;
                try
                {
                    session = root.OpenDirectory(name);
                    marker = AcquireMarker(session, FileMode.CreateNew, name);
                    DirectoryIdentity identity = default;
                    if (OperatingSystem.IsWindows())
                    {
                        identity = session.GetIdentity();
                        session.Dispose();
                        session = null;
                    }
                    return new SessionDirectoryLease(Path.Combine(rootPath, name), root, session, identity, marker);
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
                SessionMarkerLease? marker = null;
                try
                {
                    session = root.OpenDirectory(name);
                    marker = AcquireMarker(session, FileMode.Open, name);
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
                    session.DeleteFile(MarkerName);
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
            var emptied = false;
            using (var session = OpenSessionDirectory())
            {
                var entries = session.EnumerateEntries()
                    .Where(entry => !string.Equals(entry, MarkerName, StringComparison.Ordinal))
                    .ToArray();
                if (entries.All(session.IsRegularFileEntry))
                {
                    foreach (var entry in entries) session.DeleteFile(entry);
                    session.DeleteFile(MarkerName);
                    emptied = true;
                }
            }
            _retainedDirectory?.Dispose();
            if (emptied) _sessionsRoot.DeleteDirectory(Path.GetFileName(DirectoryPath));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.SecurityException) { }
        finally
        {
            // Ownership is released last so a concurrent cleanup cannot race us.
            _retainedDirectory?.Dispose();
            _lock.Dispose();
            _sessionsRoot.Dispose();
        }
    }

    // Throws IOException when another live lease owns the session.
    private static SessionMarkerLease AcquireMarker(AnchoredDirectory session, FileMode mode, string sessionName)
    {
        if (!OperatingSystem.IsWindows())
            return new SessionMarkerLease(
                session.OpenFile(MarkerName, mode, FileAccess.ReadWrite, FileShare.None, bufferSize: 1));

        // Only the existence of the named object matters: it is never waited on,
        // so unlike a Mutex it is neither re-entrant nor bound to a thread. The
        // OS destroys it when the owning process exits, even after a crash.
        var ownership = new Semaphore(1, 1, @"Global\DarkDownloader.Session." + sessionName, out var createdNew);
        try
        {
            if (!createdNew)
                throw new IOException("The session is already owned by a live lease.");

            // Creates or verifies the regular marker file, then closes it at once
            // so no handle stays open beneath the sessions root.
            session.OpenFile(MarkerName, mode, FileAccess.ReadWrite, FileShare.None, bufferSize: 1).Dispose();
            return new SessionMarkerLease(ownership);
        }
        catch
        {
            ownership.Dispose();
            throw;
        }
    }

    // Holds the flock-ed marker stream (Linux) or the named semaphore (Windows).
    private sealed class SessionMarkerLease(IDisposable ownership) : IDisposable
    {
        public void Dispose() => ownership.Dispose();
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
