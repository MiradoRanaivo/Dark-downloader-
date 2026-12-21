using DarkDownloader.Core.Storage;
using Xunit;

namespace DarkDownloader.Core.Tests;

public sealed class SessionDirectoryLeaseTests
{
    [Fact]
    public void CleanupRemovesOrphanedSessionButPreservesActiveSession()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-session-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var stale = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stale);
        File.WriteAllText(Path.Combine(stale, ".darkdl-session-lock"), string.Empty);
        File.WriteAllText(Path.Combine(stale, ".darkdl-test-data"), "orphan");

        var active = SessionDirectoryLease.Create(root);
        var activeData = Path.Combine(active.DirectoryPath, ".darkdl-test-data");
        File.WriteAllText(activeData, "active");

        try
        {
            SessionDirectoryLease.CleanupOrphanedSessions(root);

            Assert.False(Directory.Exists(stale));
            Assert.True(Directory.Exists(active.DirectoryPath));
            Assert.Equal("active", File.ReadAllText(activeData));
        }
        finally
        {
            active.Dispose();
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CleanupSkipsWhenAnotherProcessOwnsCleanupLock()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-session-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var stale = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stale);
        File.WriteAllText(Path.Combine(stale, ".darkdl-session-lock"), string.Empty);
        var cleanupLockPath = Path.Combine(root, ".darkdl-cleanup-lock");

        try
        {
            using (new FileStream(cleanupLockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                FileShare.None))
            {
                SessionDirectoryLease.CleanupOrphanedSessions(root);
                Assert.True(Directory.Exists(stale));
            }

            SessionDirectoryLease.CleanupOrphanedSessions(root);
            Assert.False(Directory.Exists(stale));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CleanupIgnoresDirectoriesWithoutSessionMarker()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-session-tests", Guid.NewGuid().ToString("N"));
        var unrelated = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(unrelated);
        var data = Path.Combine(unrelated, "keep.txt");
        File.WriteAllText(data, "not a session");

        try
        {
            SessionDirectoryLease.CleanupOrphanedSessions(root);
            Assert.True(File.Exists(data));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
