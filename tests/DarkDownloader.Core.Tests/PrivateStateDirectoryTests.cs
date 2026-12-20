using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using DarkDownloader.Core.Storage;
using Xunit;

namespace DarkDownloader.Core.Tests;

public sealed class PrivateStateDirectoryTests
{
    [Fact]
    public void EnsureCreatedCreatesDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "darkdl-state", Guid.NewGuid().ToString("N"));
        try
        {
            var result = PrivateStateDirectory.EnsureCreated(root);
            Assert.Equal(Path.GetFullPath(root), result);
            Assert.True(Directory.Exists(result));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void EnsureCreatedRestrictsLinuxDirectoryToOwner()
    {
        if (!OperatingSystem.IsLinux()) return;

        var root = Path.Combine(Path.GetTempPath(), "darkdl-state", Guid.NewGuid().ToString("N"));
        try
        {
            PrivateStateDirectory.EnsureCreated(root);
            var mode = File.GetUnixFileMode(root);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, mode);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void EnsureCreatedRejectsFinalDirectorySymlink()
    {
        if (OperatingSystem.IsWindows()) return;

        var parent = Path.Combine(Path.GetTempPath(), "darkdl-state", Guid.NewGuid().ToString("N"));
        var target = Path.Combine(parent, "target");
        var link = Path.Combine(parent, "link");
        Directory.CreateDirectory(parent);
        Directory.CreateDirectory(target);
        try
        {
            Directory.CreateSymbolicLink(link, target);
            Assert.Throws<SecurityException>(() => PrivateStateDirectory.EnsureCreated(link));
        }
        finally
        {
            if (Directory.Exists(link)) Directory.Delete(link);
            if (Directory.Exists(target)) Directory.Delete(target);
            if (Directory.Exists(parent)) Directory.Delete(parent);
        }
    }

    [Fact]
    public void EnsureCreatedRejectsIntermediateDirectorySymlink()
    {
        if (OperatingSystem.IsWindows()) return;

        var parent = Path.Combine(Path.GetTempPath(), "darkdl-state", Guid.NewGuid().ToString("N"));
        var target = Path.Combine(parent, "target");
        var link = Path.Combine(parent, "linked-parent");
        Directory.CreateDirectory(parent);
        Directory.CreateDirectory(target);
        try
        {
            Directory.CreateSymbolicLink(link, target);
            var requested = Path.Combine(link, "state");
            Assert.Throws<SecurityException>(() => PrivateStateDirectory.EnsureCreated(requested));
            Assert.False(Directory.Exists(Path.Combine(target, "state")));
        }
        finally
        {
            if (Directory.Exists(link)) Directory.Delete(link);
            if (Directory.Exists(target)) Directory.Delete(target);
            if (Directory.Exists(parent)) Directory.Delete(parent);
        }
    }

    [Fact]
    public void EnsureCreatedProtectsWindowsDirectoryAcl()
    {
        if (!OperatingSystem.IsWindows()) return;

        var root = Path.Combine(Path.GetTempPath(), "darkdl-state", Guid.NewGuid().ToString("N"));
        try
        {
            PrivateStateDirectory.EnsureCreated(root);
            using var identity = WindowsIdentity.GetCurrent();
            var userSid = identity.User;
            Assert.NotNull(userSid);

            var security = new DirectoryInfo(root).GetAccessControl();
            Assert.True(security.AreAccessRulesProtected);
            var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>()
                .Where(rule => rule.AccessControlType == AccessControlType.Allow)
                .ToArray();

            Assert.Contains(rules, rule =>
                rule.IdentityReference == userSid &&
                (rule.FileSystemRights & FileSystemRights.FullControl) == FileSystemRights.FullControl);
            Assert.All(rules, rule =>
                Assert.True(rule.IdentityReference == userSid ||
                    rule.IdentityReference == new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null)));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ResolvePathUsesPlatformPrivateStateLocation()
    {
        var path = PrivateStateDirectory.ResolvePath();
        Assert.True(Path.IsPathFullyQualified(path));
        var xdg = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
        var expectedSuffix = OperatingSystem.IsWindows()
            ? Path.Combine("DarkDownloader", "State")
            : !string.IsNullOrWhiteSpace(xdg) && Path.IsPathFullyQualified(xdg)
                ? Path.Combine(xdg, "dark-downloader")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ".local", "state", "dark-downloader");
        Assert.EndsWith(expectedSuffix, path, OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }
}
