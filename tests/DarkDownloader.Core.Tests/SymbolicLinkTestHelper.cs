namespace DarkDownloader.Core.Tests;

internal static class SymbolicLinkTestHelper
{
    public static void CreateFile(string linkPath, string targetPath)
    {
        try { File.CreateSymbolicLink(linkPath, targetPath); }
        catch (Exception exception) when (OperatingSystem.IsWindows())
        {
            throw new InvalidOperationException(
                "Windows symbolic-link security test setup failed; grant symlink privilege or enable Developer Mode. The test is not skipped.",
                exception);
        }
    }

    public static void CreateDirectory(string linkPath, string targetPath)
    {
        try { Directory.CreateSymbolicLink(linkPath, targetPath); }
        catch (Exception exception) when (OperatingSystem.IsWindows())
        {
            throw new InvalidOperationException(
                "Windows directory reparse-point security test setup failed; grant symlink privilege or enable Developer Mode. The test is not skipped.",
                exception);
        }
    }
}
