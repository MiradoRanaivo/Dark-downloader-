using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DarkDownloader.Core.Storage;

/// <summary>
/// Directory capability whose children are opened, enumerated, renamed, and
/// removed relative to a retained OS handle. No child operation resolves an
/// absolute path. Unsupported platforms and unrecognized filesystem objects
/// fail closed.
/// </summary>
internal sealed class AnchoredDirectory : IDisposable
{
    private const int LinuxO_RDONLY = 0;
    private const int LinuxO_WRONLY = 1;
    private const int LinuxO_RDWR = 2;
    private const int LinuxO_CREAT = 0x40;
    private const int LinuxO_EXCL = 0x80;
    private const int LinuxO_TRUNC = 0x200;
    private const int LinuxO_APPEND = 0x400;
    private const int LinuxO_NONBLOCK = 0x800;
    private const int LinuxO_DIRECTORY = 0x10000;
    private const int LinuxO_NOFOLLOW = 0x20000;
    private const int LinuxO_CLOEXEC = 0x80000;
    private const int LinuxO_PATH = 0x200000;
    private const int LinuxAT_EMPTY_PATH = 0x1000;
    private const uint LinuxSTATX_TYPE = 0x0001;
    private const int LinuxAT_REMOVEDIR = 0x200;
    private const int LinuxLOCK_EX = 2;
    private const int LinuxLOCK_NB = 4;

    private const uint WindowsDelete = 0x00010000;
    private const uint WindowsListDirectory = 0x00000001;
    private const uint WindowsAddFile = 0x00000002;
    private const uint WindowsReadAttributes = 0x00000080;
    private const uint WindowsSynchronize = 0x00100000;
    private const uint WindowsShareRead = 0x00000001;
    private const uint WindowsShareWrite = 0x00000002;
    private const uint WindowsShareDelete = 0x00000004;
    private const uint WindowsFileDirectoryFile = 0x00000001;
    private const uint WindowsFileNonDirectoryFile = 0x00000040;
    private const uint WindowsFileSynchronousIoNonAlert = 0x00000020;
    private const uint WindowsFileOpenReparsePoint = 0x00200000;
    private const uint WindowsFileAttributeDirectory = 0x00000010;
    private const uint WindowsFileAttributeReparsePoint = 0x00000400;
    private const int WindowsFileNamesInformation = 12;
    private const int WindowsFileAttributeTagInfo = 9;
    private const int WindowsFileDispositionInfo = 4;
    private const int WindowsFileIdInfo = 18;
    private const int StatusNoMoreFiles = unchecked((int)0x80000006);

    private readonly SafeFileHandle _handle;
    private readonly bool _isWindows;
    private bool _disposed;

    private AnchoredDirectory(SafeFileHandle handle, bool isWindows)
    {
        _handle = handle;
        _isWindows = isWindows;
    }

    public static AnchoredDirectory Open(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);

        if (OperatingSystem.IsLinux())
        {
            if (IntPtr.Size != 8)
                throw new PlatformNotSupportedException("Anchored directory operations require 64-bit Linux.");

            var rootFd = Native.open("/", LinuxO_RDONLY | LinuxO_DIRECTORY | LinuxO_NOFOLLOW | LinuxO_CLOEXEC);
            if (rootFd < 0) ThrowLinuxError("open filesystem root");
            var current = new SafeFileHandle((IntPtr)rootFd, ownsHandle: true);
            try
            {
                foreach (var component in fullPath.Split('/', StringSplitOptions.RemoveEmptyEntries))
                {
                    ValidateComponent(component);
                    var next = OpenLinuxDirectoryAt(current, component, createIfMissing: true);
                    current.Dispose();
                    current = next;
                }
                return new AnchoredDirectory(current, isWindows: false);
            }
            catch
            {
                current.Dispose();
                throw;
            }
        }

        if (OperatingSystem.IsWindows())
        {
            var root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(root) || root.StartsWith("\\\\", StringComparison.Ordinal))
                throw new PlatformNotSupportedException("Anchored Windows storage currently requires a local drive path.");

            using var volumeRoot = OpenWindowsRoot(root);
            var current = DuplicateWindowsHandle(volumeRoot);
            try
            {
                var relative = fullPath[root.Length..];
                foreach (var component in relative.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                             StringSplitOptions.RemoveEmptyEntries))
                {
                    ValidateComponent(component);
                    var next = OpenWindowsDirectoryAt(current, component, createIfMissing: true);
                    current.Dispose();
                    current = next;
                }
                return new AnchoredDirectory(current, isWindows: true);
            }
            catch
            {
                current.Dispose();
                throw;
            }
        }

        throw new PlatformNotSupportedException("Anchored storage is supported on Windows and Linux only.");
    }

    public AnchoredDirectory OpenDirectory(string name)
    {
        ThrowIfDisposed();
        ValidateComponent(name);
        if (_isWindows)
            return new AnchoredDirectory(OpenWindowsDirectoryAt(_handle, name, createIfMissing: false), isWindows: true);
        return new AnchoredDirectory(OpenLinuxDirectoryAt(_handle, name, createIfMissing: false), isWindows: false);
    }

    public AnchoredDirectory Duplicate()
    {
        ThrowIfDisposed();
        if (_isWindows)
            return new AnchoredDirectory(DuplicateWindowsHandle(_handle), isWindows: true);

        var fd = Native.dup(_handle.DangerousGetHandle().ToInt32());
        if (fd < 0) ThrowLinuxError("duplicate anchored directory");
        return new AnchoredDirectory(new SafeFileHandle((IntPtr)fd, ownsHandle: true), isWindows: false);
    }

    /// <summary>Volume serial number and file ID of this directory (Windows only).</summary>
    public DirectoryIdentity GetIdentity()
    {
        ThrowIfDisposed();
        if (!_isWindows) throw new PlatformNotSupportedException("Directory identity is only used on Windows.");
        if (!Native.GetFileIdInfo(_handle, WindowsFileIdInfo, out var identity,
                (uint)Marshal.SizeOf<DirectoryIdentity>()))
            ThrowWindowsError("read anchored directory identity");
        return identity;
    }

    public void CreateDirectory(string name)
    {
        ThrowIfDisposed();
        ValidateComponent(name);
        if (_isWindows)
        {
            using var created = OpenWindowsDirectoryAt(_handle, name, createIfMissing: true);
            return;
        }

        if (Native.mkdirat(_handle.DangerousGetHandle().ToInt32(), name, Convert.ToUInt32("700", 8)) != 0 && Marshal.GetLastPInvokeError() != 17)
            ThrowLinuxError("create anchored directory");
        using var verified = OpenLinuxDirectoryAt(_handle, name, createIfMissing: false);
    }

    public FileStream OpenFile(string name, FileMode mode, FileAccess access, FileShare share,
        FileOptions options = FileOptions.None, int bufferSize = 4096)
    {
        ThrowIfDisposed();
        ValidateComponent(name);
        if (bufferSize <= 0) throw new ArgumentOutOfRangeException(nameof(bufferSize));
        return _isWindows
            ? OpenWindowsFile(name, mode, access, share, bufferSize)
            : OpenLinuxFile(name, mode, access, share, bufferSize);
    }

    public IReadOnlyList<string> EnumerateEntries()
    {
        ThrowIfDisposed();
        return _isWindows ? EnumerateWindowsEntries() : EnumerateLinuxEntries();
    }

    /// <summary>Returns true only when the exact anchored child is a regular, non-link file.</summary>
    public bool IsRegularFileEntry(string name)
    {
        ThrowIfDisposed();
        ValidateComponent(name);
        if (_isWindows)
        {
            using var entry = OpenWindowsEntryAt(_handle, name);
            var attributes = GetWindowsAttributes(entry);
            return (attributes & (WindowsFileAttributeDirectory | WindowsFileAttributeReparsePoint)) == 0;
        }

        var fd = Native.openat(_handle.DangerousGetHandle().ToInt32(), name,
            LinuxO_PATH | LinuxO_NOFOLLOW | LinuxO_CLOEXEC, 0);
        if (fd < 0)
        {
            if (Marshal.GetLastPInvokeError() == 2) throw new FileNotFoundException("Anchored entry disappeared.", name);
            ThrowLinuxError("open entry for type verification");
        }

        using var entryHandle = new SafeFileHandle((IntPtr)fd, ownsHandle: true);
        var statx = Marshal.AllocHGlobal(256);
        try
        {
            for (var i = 0; i < 256; i++) Marshal.WriteByte(statx, i, 0);
            if (Native.statx(fd, string.Empty, LinuxAT_EMPTY_PATH, LinuxSTATX_TYPE, statx) != 0)
                ThrowLinuxError("verify anchored entry type");
            var mode = unchecked((ushort)Marshal.ReadInt16(statx, 28));
            return (mode & 0xF000) == 0x8000; // S_IFREG
        }
        finally { Marshal.FreeHGlobal(statx); }
    }

    public void DeleteFile(string name)
    {
        ThrowIfDisposed();
        ValidateComponent(name);
        if (_isWindows)
        {
            using var entry = OpenWindowsEntryAt(_handle, name);
            var attributes = GetWindowsAttributes(entry);
            if ((attributes & WindowsFileAttributeDirectory) != 0 &&
                (attributes & WindowsFileAttributeReparsePoint) == 0)
                throw new IOException("The anchored entry is a directory.");
            DeleteWindowsHandle(entry);
            return;
        }

        if (Native.unlinkat(_handle.DangerousGetHandle().ToInt32(), name, 0) != 0)
            ThrowLinuxError("delete anchored file entry");
    }

    public void DeleteOpenFile(FileStream stream, string name)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ThrowIfDisposed();
        ValidateComponent(name);
        if (_isWindows)
        {
            var attributes = GetWindowsAttributes(stream.SafeFileHandle);
            if ((attributes & (WindowsFileAttributeDirectory | WindowsFileAttributeReparsePoint)) != 0)
                throw new System.Security.SecurityException("Only a verified regular file may be deleted through its open handle.");
            DeleteWindowsHandle(stream.SafeFileHandle);
            return;
        }

        DeleteFile(name);
    }

    public void DeleteDirectory(string name)
    {
        ThrowIfDisposed();
        ValidateComponent(name);
        if (_isWindows)
        {
            using var entry = OpenWindowsDirectoryAt(_handle, name, createIfMissing: false);
            DeleteWindowsHandle(entry);
            return;
        }

        if (Native.unlinkat(_handle.DangerousGetHandle().ToInt32(), name, LinuxAT_REMOVEDIR) != 0)
            ThrowLinuxError("delete anchored directory");
    }

    public void DeleteEntry(string name)
    {
        ThrowIfDisposed();
        ValidateComponent(name);
        if (_isWindows)
        {
            using var entry = OpenWindowsEntryAt(_handle, name);
            DeleteWindowsHandle(entry);
            return;
        }

        // unlinkat without AT_REMOVEDIR removes a symbolic link itself, even if
        // it names a directory; it never traverses the link target.
        if (Native.unlinkat(_handle.DangerousGetHandle().ToInt32(), name, 0) != 0)
            ThrowLinuxError("delete anchored entry");
    }

    public void MoveFile(string sourceName, string destinationName, bool overwrite)
    {
        ThrowIfDisposed();
        ValidateComponent(sourceName);
        ValidateComponent(destinationName);
        if (_isWindows)
        {
            using var source = OpenWindowsEntryAt(_handle, sourceName);
            var attrs = GetWindowsAttributes(source);
            if ((attrs & (WindowsFileAttributeDirectory | WindowsFileAttributeReparsePoint)) != 0)
                throw new System.Security.SecurityException("Only regular files can be moved by the partial store.");
            RenameWindowsHandle(source, _handle, destinationName, overwrite);
            return;
        }

        var renameFlags = overwrite ? 0u : 1u; // RENAME_NOREPLACE
        if (Native.renameat2(_handle.DangerousGetHandle().ToInt32(), sourceName,
            _handle.DangerousGetHandle().ToInt32(), destinationName, renameFlags) != 0)
            ThrowLinuxError("move anchored file");
    }

    private FileStream OpenLinuxFile(string name, FileMode mode, FileAccess access, FileShare share, int bufferSize)
    {
        var flags = access switch
        {
            FileAccess.Read => LinuxO_RDONLY,
            FileAccess.Write => LinuxO_WRONLY,
            FileAccess.ReadWrite => LinuxO_RDWR,
            _ => throw new ArgumentOutOfRangeException(nameof(access))
        };
        flags |= LinuxO_CLOEXEC | LinuxO_NOFOLLOW | LinuxO_NONBLOCK;
        flags |= mode switch
        {
            FileMode.CreateNew => LinuxO_CREAT | LinuxO_EXCL,
            FileMode.Create => LinuxO_CREAT | LinuxO_TRUNC,
            FileMode.Open => 0,
            FileMode.OpenOrCreate => LinuxO_CREAT,
            FileMode.Truncate => LinuxO_TRUNC,
            FileMode.Append => LinuxO_CREAT | LinuxO_APPEND,
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
        var fd = Native.openat(_handle.DangerousGetHandle().ToInt32(), name, flags, Convert.ToUInt32("600", 8));
        if (fd < 0) ThrowLinuxError("open anchored file");
        var safeHandle = new SafeFileHandle((IntPtr)fd, ownsHandle: true);
        try
        {
            if (!IsLinuxRegularFd(fd))
                throw new System.Security.SecurityException("Anchored files must be regular non-link files.");
            // A delete-only share mode still denies every other read/write
            // open, so it must retain the same exclusive lock semantics as
            // FileShare.None while allowing the containing directory to move.
            if (!share.HasFlag(FileShare.Read) && !share.HasFlag(FileShare.Write) &&
                Native.flock(fd, LinuxLOCK_EX | LinuxLOCK_NB) != 0)
                ThrowLinuxError("lock anchored file");
            return new FileStream(safeHandle, access, bufferSize, isAsync: false);
        }
        catch
        {
            safeHandle.Dispose();
            throw;
        }
    }

    private IReadOnlyList<string> EnumerateLinuxEntries()
    {
        // dup() shares the same open-file-description directory offset. Open "."
        // relative to the retained descriptor instead to get an independent stream
        // while remaining anchored to the exact same directory object.
        var duplicate = Native.openat(_handle.DangerousGetHandle().ToInt32(), ".",
            LinuxO_RDONLY | LinuxO_DIRECTORY | LinuxO_NOFOLLOW | LinuxO_CLOEXEC, 0);
        if (duplicate < 0) ThrowLinuxError("open anchored directory enumeration handle");
        var dir = Native.fdopendir(duplicate);
        if (dir == IntPtr.Zero)
        {
            Native.close(duplicate);
            ThrowLinuxError("open anchored directory enumeration");
        }

        try
        {
            var result = new List<string>();
            while (true)
            {
                Marshal.WriteInt32(Native.errno_location(), 0);
                var entry = Native.readdir(dir);
                if (entry == IntPtr.Zero)
                {
                    var error = Marshal.ReadInt32(Native.errno_location());
                    if (error != 0) ThrowLinuxError("enumerate anchored directory", error);
                    return result;
                }

                var recordLength = unchecked((ushort)Marshal.ReadInt16(entry, 16));
                const int nameOffset = 19;
                var maxLength = recordLength - nameOffset;
                if (maxLength <= 0) throw new IOException("The filesystem returned an invalid directory entry.");
                var bytes = new List<byte>(Math.Min(maxLength, 256));
                for (var i = 0; i < maxLength; i++)
                {
                    var value = Marshal.ReadByte(entry, nameOffset + i);
                    if (value == 0) break;
                    bytes.Add(value);
                }
                var name = Encoding.UTF8.GetString(bytes.ToArray());
                if (name is not "." and not "..") result.Add(name);
            }
        }
        finally { Native.closedir(dir); }
    }

    private FileStream OpenWindowsFile(string name, FileMode mode, FileAccess access, FileShare share, int bufferSize)
    {
        var desired = WindowsReadAttributes | WindowsSynchronize | WindowsDelete;
        if (access is FileAccess.Read or FileAccess.ReadWrite) desired |= 0x00000001;
        if (access is FileAccess.Write or FileAccess.ReadWrite) desired |= 0x00000002;
        if (mode == FileMode.Append)
        {
            desired |= 0x00000004;
        }
        var disposition = mode switch
        {
            FileMode.CreateNew => 2u,
            FileMode.Create => 5u,
            FileMode.Open => 1u,
            FileMode.OpenOrCreate => 3u,
            FileMode.Truncate => 4u,
            FileMode.Append => 3u,
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
        var shareFlags = (share.HasFlag(FileShare.Read) ? WindowsShareRead : 0) |
                         (share.HasFlag(FileShare.Write) ? WindowsShareWrite : 0) |
                         (share.HasFlag(FileShare.Delete) ? WindowsShareDelete : 0);
        var handle = OpenWindowsRelative(_handle, name, desired, shareFlags,
            WindowsFileOpenReparsePoint | WindowsFileNonDirectoryFile | WindowsFileSynchronousIoNonAlert,
            disposition);
        try
        {
            var attributes = GetWindowsAttributes(handle);
            if ((attributes & (WindowsFileAttributeDirectory | WindowsFileAttributeReparsePoint)) != 0)
                throw new System.Security.SecurityException("Anchored files must be regular non-reparse files.");
            if (share == FileShare.None && mode is FileMode.CreateNew or FileMode.Create or FileMode.OpenOrCreate)
            {
                // The native handle is already opened exclusively by share mode.
            }
            var stream = new FileStream(handle, access, bufferSize, isAsync: false);
            // NtCreateFile grants FILE_APPEND_DATA for append handles, but the
            // FileStream wrapper starts with a logical position of zero. Set the
            // initial position explicitly so rollback/checkpoint logic and the
            // first write both operate at the existing end of the partial file.
            if (mode == FileMode.Append)
                stream.Position = stream.Length;
            return stream;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private IReadOnlyList<string> EnumerateWindowsEntries()
    {
        var result = new List<string>();
        var buffer = Marshal.AllocHGlobal(64 * 1024);
        try
        {
            var restart = true;
            while (true)
            {
                var status = Native.NtQueryDirectoryFile(_handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                    out var ioStatus, buffer, 64 * 1024, WindowsFileNamesInformation, 0,
                    IntPtr.Zero, restart ? (byte)1 : (byte)0);
                restart = false;
                if (status == StatusNoMoreFiles) return result;
                if (status < 0) ThrowWindowsStatus("enumerate anchored directory", status);

                var offset = 0;
                while (true)
                {
                    var next = unchecked((uint)Marshal.ReadInt32(buffer, offset));
                    var nameLength = Marshal.ReadInt32(buffer, offset + 8);
                    if (nameLength < 0 || (nameLength & 1) != 0 || nameLength > 64 * 1024 - offset - 12)
                        throw new IOException("Windows returned an invalid directory entry.");
                    var name = Marshal.PtrToStringUni(buffer + offset + 12, nameLength / 2)
                        ?? throw new IOException("Windows returned an unreadable directory entry.");
                    if (name is not "." and not "..") result.Add(name);
                    if (next == 0) break;
                    if (next > 64 * 1024 - offset - 12) throw new IOException("Windows returned an invalid directory entry offset.");
                    offset += checked((int)next);
                }
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static SafeFileHandle OpenWindowsDirectoryAt(SafeFileHandle parent, string name, bool createIfMissing)
    {
        var handle = OpenWindowsRelative(parent, name,
            WindowsListDirectory | WindowsAddFile | WindowsReadAttributes | WindowsDelete | WindowsSynchronize,
            WindowsShareRead | WindowsShareWrite | WindowsShareDelete,
            WindowsFileDirectoryFile | WindowsFileOpenReparsePoint | WindowsFileSynchronousIoNonAlert,
            createIfMissing ? 3u : 1u);
        try
        {
            var attributes = GetWindowsAttributes(handle);
            if ((attributes & WindowsFileAttributeReparsePoint) != 0 ||
                (attributes & WindowsFileAttributeDirectory) == 0)
                throw new System.Security.SecurityException("Anchored directory components must be real directories, not reparse points.");
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static SafeFileHandle OpenWindowsEntryAt(SafeFileHandle parent, string name)
    {
        var handle = OpenWindowsRelative(parent, name, WindowsDelete | WindowsReadAttributes | WindowsSynchronize,
            WindowsShareRead | WindowsShareWrite | WindowsShareDelete,
            WindowsFileOpenReparsePoint | WindowsFileSynchronousIoNonAlert, 1);
        return handle;
    }

    private static SafeFileHandle OpenWindowsRelative(SafeFileHandle parent, string name,
        uint desiredAccess, uint shareAccess, uint createOptions, uint disposition)
    {
        ValidateComponent(name);
        var nameBuffer = Marshal.StringToHGlobalUni(name);
        var unicode = new UnicodeString
        {
            Length = checked((ushort)(name.Length * 2)),
            MaximumLength = checked((ushort)(name.Length * 2 + 2)),
            Buffer = nameBuffer
        };
        var unicodePtr = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeString>());
        var objectAttributes = new ObjectAttributes
        {
            Length = Marshal.SizeOf<ObjectAttributes>(),
            RootDirectory = parent.DangerousGetHandle(),
            ObjectName = unicodePtr,
            Attributes = 0x00001000 // OBJ_DONT_REPARSE
        };
        var attributesPtr = Marshal.AllocHGlobal(Marshal.SizeOf<ObjectAttributes>());
        Marshal.StructureToPtr(unicode, unicodePtr, false);
        Marshal.StructureToPtr(objectAttributes, attributesPtr, false);
        try
        {
            var status = Native.NtCreateFile(out var rawHandle, desiredAccess, attributesPtr,
                out _, IntPtr.Zero, 0, shareAccess, disposition, createOptions, IntPtr.Zero, 0);
            if (status < 0) ThrowWindowsStatus("open anchored entry", status);
            return new SafeFileHandle(rawHandle, ownsHandle: true);
        }
        finally
        {
            Marshal.FreeHGlobal(attributesPtr);
            Marshal.FreeHGlobal(unicodePtr);
            Marshal.FreeHGlobal(nameBuffer);
        }
    }

    private static SafeFileHandle OpenWindowsRoot(string root)
    {
        var handle = Native.CreateFileW(root, WindowsListDirectory | WindowsReadAttributes | WindowsSynchronize,
            WindowsShareRead | WindowsShareWrite | WindowsShareDelete, IntPtr.Zero, 3,
            0x02000000 | 0x00200000, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            ThrowWindowsError("open volume root");
        }
        var attrs = GetWindowsAttributes(handle);
        if ((attrs & WindowsFileAttributeDirectory) == 0 || (attrs & WindowsFileAttributeReparsePoint) != 0)
        {
            handle.Dispose();
            throw new System.Security.SecurityException("The Windows volume root was not a verified directory.");
        }
        return handle;
    }

    private static SafeFileHandle DuplicateWindowsHandle(SafeFileHandle source)
    {
        if (!Native.DuplicateHandle(Native.GetCurrentProcess(), source, Native.GetCurrentProcess(), out var duplicate,
                0, false, 2))
            ThrowWindowsError("duplicate directory handle");
        return duplicate;
    }

    private static uint GetWindowsAttributes(SafeFileHandle handle)
    {
        if (!Native.GetFileInformationByHandleEx(handle, WindowsFileAttributeTagInfo,
                out var info, (uint)Marshal.SizeOf<FileAttributeTagInfo>()))
            ThrowWindowsError("verify anchored handle attributes");
        return info.FileAttributes;
    }

    private static void DeleteWindowsHandle(SafeFileHandle handle)
    {
        var disposition = new FileDispositionInformation { DeleteFile = 1 };
        if (!Native.SetFileInformationByHandle(handle, WindowsFileDispositionInfo,
                ref disposition, (uint)Marshal.SizeOf<FileDispositionInformation>()))
            ThrowWindowsError("delete anchored handle");
    }

    private static void RenameWindowsHandle(SafeFileHandle source, SafeFileHandle destinationDirectory,
        string destinationName, bool overwrite)
    {
        var nameBytes = Encoding.Unicode.GetBytes(destinationName);
        var headerSize = IntPtr.Size == 8 ? 20 : 12;
        var buffer = Marshal.AllocHGlobal(headerSize + nameBytes.Length);
        try
        {
            for (var i = 0; i < headerSize + nameBytes.Length; i++) Marshal.WriteByte(buffer, i, 0);
            Marshal.WriteByte(buffer, 0, overwrite ? (byte)1 : (byte)0);
            var rootOffset = IntPtr.Size == 8 ? 8 : 4;
            Marshal.WriteIntPtr(buffer, rootOffset, destinationDirectory.DangerousGetHandle());
            var lengthOffset = IntPtr.Size == 8 ? 16 : 8;
            Marshal.WriteInt32(buffer, lengthOffset, nameBytes.Length);
            Marshal.Copy(nameBytes, 0, buffer + headerSize, nameBytes.Length);
            var status = Native.NtSetInformationFile(source, out _, buffer,
                checked((uint)(headerSize + nameBytes.Length)), 10 /* FileRenameInformation */);
            if (status < 0) ThrowWindowsStatus("rename anchored file", status);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static void ThrowLinuxError(string operation, int? error = null)
    {
        var code = error ?? Marshal.GetLastPInvokeError();
        if (code == 2) throw new FileNotFoundException($"Unable to {operation}; the entry does not exist.", new Win32Exception(code));
        if (code is 20 or 40) throw new System.Security.SecurityException($"Unable to {operation}; a link or non-directory entry was rejected.", new Win32Exception(code));
        if (code is 13 or 1) throw new UnauthorizedAccessException($"Unable to {operation}.", new Win32Exception(code));
        if (code is 17 or 21 or 22 or 39 or 95) throw new IOException($"Unable to {operation}.", new Win32Exception(code));
        throw new IOException($"Unable to {operation}; native error {code}.", new Win32Exception(code));
    }

    private static void ThrowWindowsError(string operation)
    {
        var error = Marshal.GetLastPInvokeError();
        if (error is 2 or 3) throw new FileNotFoundException($"Unable to {operation}.", new Win32Exception(error));
        if (error is 5 or 1314) throw new UnauthorizedAccessException($"Unable to {operation}.", new Win32Exception(error));
        throw new IOException($"Unable to {operation}.", new Win32Exception(error));
    }

    private static void ThrowWindowsStatus(string operation, int status) =>
        throw new IOException($"Unable to {operation}; NTSTATUS 0x{status:X8}.");

    private static SafeFileHandle OpenLinuxDirectoryAt(SafeFileHandle parent, string name, bool createIfMissing)
    {
        var parentFd = parent.DangerousGetHandle().ToInt32();
        var fd = Native.openat(parentFd, name,
            LinuxO_RDONLY | LinuxO_DIRECTORY | LinuxO_NOFOLLOW | LinuxO_CLOEXEC, 0);
        if (fd < 0 && createIfMissing && Marshal.GetLastPInvokeError() == 2)
        {
            if (Native.mkdirat(parentFd, name, Convert.ToUInt32("700", 8)) != 0 && Marshal.GetLastPInvokeError() != 17)
                ThrowLinuxError("create directory component");
            fd = Native.openat(parentFd, name,
                LinuxO_RDONLY | LinuxO_DIRECTORY | LinuxO_NOFOLLOW | LinuxO_CLOEXEC, 0);
        }
        if (fd < 0) ThrowLinuxError("open anchored directory");
        return new SafeFileHandle((IntPtr)fd, ownsHandle: true);
    }

    private static void ValidateComponent(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Length == 0 || name is "." or ".." || Path.IsPathRooted(name) ||
            name.IndexOfAny(new[] { '/', '\\', '\0' }) >= 0)
            throw new ArgumentException("An anchored path must be exactly one relative component.", nameof(name));
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(AnchoredDirectory));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _handle.Dispose();
    }

    private static bool IsLinuxRegularFd(int fd)
    {
        var statx = Marshal.AllocHGlobal(256);
        try
        {
            for (var i = 0; i < 256; i++) Marshal.WriteByte(statx, i, 0);
            if (Native.statx(fd, string.Empty, LinuxAT_EMPTY_PATH, LinuxSTATX_TYPE, statx) != 0)
                ThrowLinuxError("verify opened anchored file type");
            var mode = unchecked((ushort)Marshal.ReadInt16(statx, 28));
            return (mode & 0xF000) == 0x8000;
        }
        finally { Marshal.FreeHGlobal(statx); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes
    {
        public int Length;
        public IntPtr RootDirectory;
        public IntPtr ObjectName;
        public uint Attributes;
        public IntPtr SecurityDescriptor;
        public IntPtr SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock
    {
        public IntPtr Status;
        public UIntPtr Information;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileAttributeTagInfo
    {
        public uint FileAttributes;
        public uint ReparseTag;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileDispositionInformation
    {
        public byte DeleteFile;
    }

    private static class Native
    {
        [DllImport("libc", EntryPoint = "open", SetLastError = true)]
        internal static extern int open(string path, int flags);
        [DllImport("libc", EntryPoint = "openat", SetLastError = true)]
        internal static extern int openat(int dirfd, string path, int flags, uint mode);
        [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
        internal static extern int statx(int dirfd, string path, int flags, uint mask, IntPtr statxBuffer);
        [DllImport("libc", EntryPoint = "mkdirat", SetLastError = true)]
        internal static extern int mkdirat(int dirfd, string path, uint mode);
        [DllImport("libc", EntryPoint = "unlinkat", SetLastError = true)]
        internal static extern int unlinkat(int dirfd, string path, int flags);
        [DllImport("libc", EntryPoint = "renameat", SetLastError = true)]
        internal static extern int renameat(int olddirfd, string oldpath, int newdirfd, string newpath);
        [DllImport("libc", EntryPoint = "renameat2", SetLastError = true)]
        internal static extern int renameat2(int olddirfd, string oldpath, int newdirfd, string newpath, uint flags);
        [DllImport("libc", EntryPoint = "dup", SetLastError = true)]
        internal static extern int dup(int fd);
        [DllImport("libc", EntryPoint = "close", SetLastError = true)]
        internal static extern int close(int fd);
        [DllImport("libc", EntryPoint = "fdopendir", SetLastError = true)]
        internal static extern IntPtr fdopendir(int fd);
        [DllImport("libc", EntryPoint = "readdir", SetLastError = true)]
        internal static extern IntPtr readdir(IntPtr dir);
        [DllImport("libc", EntryPoint = "closedir", SetLastError = true)]
        internal static extern int closedir(IntPtr dir);
        [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
        internal static extern int flock(int fd, int operation);
        [DllImport("libc", EntryPoint = "__errno_location")]
        internal static extern IntPtr errno_location();

        [DllImport("ntdll.dll")]
        internal static extern int NtCreateFile(out IntPtr fileHandle, uint desiredAccess,
            IntPtr objectAttributes, out IoStatusBlock ioStatusBlock, IntPtr allocationSize,
            uint fileAttributes, uint shareAccess, uint createDisposition, uint createOptions,
            IntPtr eaBuffer, uint eaLength);
        [DllImport("ntdll.dll")]
        internal static extern int NtQueryDirectoryFile(SafeFileHandle fileHandle, IntPtr @event,
            IntPtr apcRoutine, IntPtr apcContext, out IoStatusBlock ioStatusBlock,
            IntPtr fileInformation, uint length, int fileInformationClass,
            byte returnSingleEntry, IntPtr fileName, byte restartScan);
        [DllImport("ntdll.dll")]
        internal static extern int NtSetInformationFile(SafeFileHandle fileHandle,
            out IoStatusBlock ioStatusBlock, IntPtr fileInformation, uint length, int fileInformationClass);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
        internal static extern SafeFileHandle CreateFileW(string fileName, uint desiredAccess, uint shareMode,
            IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);
        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool DuplicateHandle(IntPtr sourceProcess, SafeFileHandle sourceHandle,
            IntPtr targetProcess, out SafeFileHandle targetHandle, uint desiredAccess,
            bool inheritHandle, uint options);
        [DllImport("kernel32.dll")]
        internal static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int fileInformationClass,
            out FileAttributeTagInfo fileInformation, uint bufferSize);
        [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "GetFileInformationByHandleEx")]
        internal static extern bool GetFileIdInfo(SafeFileHandle file, int fileInformationClass,
            out DirectoryIdentity fileInformation, uint bufferSize);
        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool SetFileInformationByHandle(SafeFileHandle file, int fileInformationClass,
            ref FileDispositionInformation fileInformation, uint bufferSize);
    }
}

/// <summary>Layout of the Win32 FILE_ID_INFO structure.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct DirectoryIdentity(ulong VolumeSerialNumber, ulong FileIdLow, ulong FileIdHigh);
