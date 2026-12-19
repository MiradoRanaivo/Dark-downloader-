using System.Runtime.InteropServices;

namespace ControlledVideoApp;

public sealed record AppPaths(string DataDirectory, string DownloadDirectory)
{
    public static AppPaths Create()
    {
        var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var root = string.IsNullOrWhiteSpace(localData)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share")
            : localData;

        var dataDirectory = Path.Combine(root, "ControlledVideoApp");
        var downloadDirectory = Path.Combine(dataDirectory, "Downloads");
        Directory.CreateDirectory(downloadDirectory);

        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            File.SetUnixFileMode(dataDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.SetUnixFileMode(downloadDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return new AppPaths(dataDirectory, downloadDirectory);
    }
}
