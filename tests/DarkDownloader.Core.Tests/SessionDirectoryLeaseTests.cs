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
    public void DisposeOnAnotherThreadRemovesSession()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-session-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var session = SessionDirectoryLease.Create(root);
            Exception? failure = null;
            var thread = new Thread(() => failure = Record.Exception(session.Dispose));
            thread.Start();
            thread.Join();

            Assert.Null(failure);
            Assert.False(Directory.Exists(session.DirectoryPath));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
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

    [Fact]
    public void CleanupSkipsSessionDirectoryThatIsSymbolicLink()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-session-tests", Guid.NewGuid().ToString("N"));
        var target = Path.Combine(Path.GetTempPath(), "darkdl-session-target-" + Guid.NewGuid().ToString("N"));
        var link = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, ".darkdl-session-lock"), string.Empty);
        var targetData = Path.Combine(target, "keep.txt");
        File.WriteAllText(targetData, "outside session root");
        try
        {
            SymbolicLinkTestHelper.CreateDirectory(link, target);
            SessionDirectoryLease.CleanupOrphanedSessions(root);

            Assert.True(Directory.Exists(link));
            Assert.Equal("outside session root", File.ReadAllText(targetData));
            Assert.True(File.Exists(Path.Combine(target, ".darkdl-session-lock")));
        }
        finally
        {
            if (Directory.Exists(link)) Directory.Delete(link, recursive: false);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
        }
    }

    [Fact]
    public void CleanupLeavesSessionContainingNestedSymbolicLinkUntouched()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-session-tests", Guid.NewGuid().ToString("N"));
        var target = Path.Combine(Path.GetTempPath(), "darkdl-session-target-" + Guid.NewGuid().ToString("N"));
        var stale = Path.Combine(root, Guid.NewGuid().ToString("N"));
        var link = Path.Combine(stale, "nested-link");
        Directory.CreateDirectory(stale);
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(stale, ".darkdl-session-lock"), string.Empty);
        var targetData = Path.Combine(target, "keep.txt");
        File.WriteAllText(targetData, "outside session root");
        try
        {
            SymbolicLinkTestHelper.CreateDirectory(link, target);
            SessionDirectoryLease.CleanupOrphanedSessions(root);

            Assert.True(Directory.Exists(stale));
            Assert.True(Directory.Exists(link));
            Assert.Equal("outside session root", File.ReadAllText(targetData));
        }
        finally
        {
            if (Directory.Exists(link)) Directory.Delete(link, recursive: false);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
        }
    }

    [Fact]
    public void DisposeLeavesSessionContainingSymbolicLinkUntouched()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-session-tests", Guid.NewGuid().ToString("N"));
        var target = Path.Combine(Path.GetTempPath(), "darkdl-session-target-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(target);
        var targetData = Path.Combine(target, "keep.txt");
        File.WriteAllText(targetData, "outside session root");
        var session = SessionDirectoryLease.Create(root);
        var link = Path.Combine(session.DirectoryPath, "nested-link");
        try
        {
            SymbolicLinkTestHelper.CreateDirectory(link, target);
            session.Dispose();

            Assert.True(Directory.Exists(session.DirectoryPath));
            Assert.True(Directory.Exists(link));
            Assert.Equal("outside session root", File.ReadAllText(targetData));
        }
        finally
        {
            if (Directory.Exists(link)) Directory.Delete(link, recursive: false);
            if (Directory.Exists(session.DirectoryPath)) Directory.Delete(session.DirectoryPath, recursive: true);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
        }
    }

    [Fact]
    public void DisposeAfterSessionsRootPathReplacementDoesNotTouchReplacementTarget()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-session-tests", Guid.NewGuid().ToString("N"));
        var movedRoot = root + "-moved";
        var outside = Path.Combine(Path.GetTempPath(), "darkdl-session-outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(outside);
        var outsideData = Path.Combine(outside, "keep.txt");
        File.WriteAllText(outsideData, "outside session root");
        var session = SessionDirectoryLease.Create(root);
        var actualSessionPath = Path.Combine(movedRoot, Path.GetFileName(session.DirectoryPath));
        File.WriteAllText(Path.Combine(session.DirectoryPath, "session-data"), "session data");

        try
        {
            Directory.Move(root, movedRoot);
            SymbolicLinkTestHelper.CreateDirectory(root, outside);

            session.Dispose();

            Assert.False(Directory.Exists(actualSessionPath));
            Assert.Equal("outside session root", File.ReadAllText(outsideData));
        }
        finally
        {
            // Remove the test target first so deleting the directory symlink
            // cannot recurse into any populated external directory.
            if (Directory.Exists(outside)) Directory.Delete(outside, recursive: true);
            if (Directory.Exists(movedRoot)) Directory.Delete(movedRoot, recursive: true);
            try { Directory.Delete(root, recursive: false); }
            catch (DirectoryNotFoundException) { }
            catch (IOException) { /* A dangling directory link may not be removable through managed APIs. */ }
        }
    }
}
