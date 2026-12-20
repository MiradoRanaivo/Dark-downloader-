using System.Security;

namespace DarkDownloader.Core.Storage;

/// <summary>
/// Resolves and hardens the application's private state directory.
/// Linux directories are restricted to the current user (0700).
/// Windows ACL hardening is intentionally handled by a separate platform
/// implementation before this directory is used for sensitive persisted data.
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
    /// Creates the directory and applies owner-only permissions on Linux.
    /// Refuses a final directory component that is a symbolic link.
    /// </summary>
    public static string EnsureCreated(string? path = null)
    {
        var fullPath = Path.GetFullPath(path ?? ResolvePath());
        Directory.CreateDirectory(fullPath);

        var info = new DirectoryInfo(fullPath);
        info.Refresh();
        if (info.LinkTarget is not null)
            throw new SecurityException("The private state directory must not be a symbolic link.");

        if (OperatingSystem.IsLinux())
            File.SetUnixFileMode(fullPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        return fullPath;
    }
}
