using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;

namespace DarkDownloader.Core.Storage;

/// <summary>
/// Resolves and hardens the application's private state directory.
/// Linux directories are restricted to the current user (0700).
/// Windows ACL hardening remains a separate platform requirement.
/// </summary>
public static class PrivateStateDirectory
{
    public static string ResolvePath()
    {
        if (OperatingSystem.IsWindows())
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(local))
                throw new InvalidOperationException("The local application data directory is unavailable.");
            return Path.Combine(local, "DarkDownloader", "State");
        }

        if (OperatingSystem.IsLinux())
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
            if (!string.IsNullOrWhiteSpace(xdg) && Path.IsPathFullyQualified(xdg))
                return Path.Combine(xdg, "dark-downloader");

            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrWhiteSpace(home))
                throw new InvalidOperationException("The user home directory is unavailable.");
            return Path.Combine(home, ".local", "state", "dark-downloader");
        }

        throw new PlatformNotSupportedException("Private state storage is currently supported on Windows and Linux.");
    }

    /// <summary>
    /// Creates the directory one component at a time, rejecting symbolic links
    /// and reparse points in every existing component of the supplied path.
    /// </summary>
    public static string EnsureCreated(string? path = null)
    {
        var fullPath = Path.GetFullPath(path ?? ResolvePath());
        var root = Path.GetPathRoot(fullPath)
            ?? throw new ArgumentException("The state directory path has no root.", nameof(path));
        var current = root;

        RejectLinkOrReparsePoint(current);
        var relative = fullPath[root.Length..];
        foreach (var component in relative.Split(
                     new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, component);
            if (!Directory.Exists(current) && !File.Exists(current))
                Directory.CreateDirectory(current);

            RejectLinkOrReparsePoint(current);
            if (!Directory.Exists(current))
                throw new IOException("A component of the private state path is not a directory.");
        }

        if (OperatingSystem.IsLinux())
        {
            File.SetUnixFileMode(fullPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        else if (OperatingSystem.IsWindows())
        {
            ApplyWindowsAcl(fullPath);
        }

        return fullPath;
    }

    private static void ApplyWindowsAcl(string path)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var userSid = identity.User
            ?? throw new SecurityException("The current Windows user SID is unavailable.");
        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);

        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(userSid);
        var inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        security.AddAccessRule(new FileSystemAccessRule(userSid, FileSystemRights.FullControl,
            inheritance, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl,
            inheritance, PropagationFlags.None, AccessControlType.Allow));

        new DirectoryInfo(path).SetAccessControl(security);
    }

    private static void RejectLinkOrReparsePoint(string path)
    {
        FileSystemInfo info = Directory.Exists(path)
            ? new DirectoryInfo(path)
            : new FileInfo(path);
        info.Refresh();

        if (info.LinkTarget is not null ||
            (info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0))
            throw new SecurityException("The private state path must not contain symbolic links or reparse points.");
    }
}
