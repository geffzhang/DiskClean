using System.Runtime.InteropServices;
using System.Text;

namespace DiskClean.Services;

internal sealed class PosixTrashFileSystem : IHandleBasedTrashFileSystem
{
    private const int ReadOnly = 0;
    private const int LinuxODirectory = 0x10000;
    private const int LinuxONoFollow = 0x20000;
    private const int LinuxOCloseOnExec = 0x80000;
    private const int LinuxAtRemoveDirectory = 0x200;
    private const int MacODirectory = 0x100000;
    private const int MacONoFollow = 0x100;
    private const int MacOCloseOnExec = 0x1000000;
    private const int MacAtRemoveDirectory = 0x80;
    private const byte DirectoryType = 4;
    private const byte SymbolicLinkType = 10;
    private const byte UnknownType = 0;

    public ITrashDirectoryHandle OpenRoot(string absolutePath)
    {
        EnsureSupportedPlatform();
        var components = SplitAbsolutePath(absolutePath);
        var root = OpenDirectoryPath("/");

        try
        {
            foreach (var component in components)
            {
                var next = OpenAt(
                    root,
                    EncodePathComponent(component),
                    DirectoryOpenFlags);
                    root.Dispose();
                root = next;
            }

            return root;
        }
        catch
        {
            root.Dispose();
            throw;
        }
    }

    public IEnumerable<ITrashDirectoryEntry> EnumerateEntries(ITrashDirectoryHandle directory)
    {
        var handle = GetHandle(directory);
        return EnumerateEntries(handle);
    }

    public ITrashDirectoryHandle? TryOpenDirectory(
        ITrashDirectoryHandle parent,
        ITrashDirectoryEntry entry)
    {
        var parentHandle = GetHandle(parent);
        var posixEntry = GetEntry(entry);
        int fileDescriptor = OpenAtNative(
            parentHandle.FileDescriptor,
            Terminate(posixEntry.NameBytes),
            DirectoryOpenFlags);
        if (fileDescriptor >= 0)
            return new PosixDirectoryHandle(fileDescriptor);

        int error = GetErrno();
        if (error == NotDirectoryError || error == TooManySymbolicLinksError)
            return null;

        throw CreateException("openat directory", posixEntry.DisplayName, error);
    }

    public void DeleteEntry(ITrashDirectoryHandle parent, ITrashDirectoryEntry entry)
    {
        var parentHandle = GetHandle(parent);
        var posixEntry = GetEntry(entry);
        if (UnlinkAtNative(
                parentHandle.FileDescriptor,
                Terminate(posixEntry.NameBytes),
                flags: 0) != 0)
        {
            throw CreateException("unlinkat entry", posixEntry.DisplayName, GetErrno());
        }
    }

    public void DeleteDirectory(ITrashDirectoryHandle parent, ITrashDirectoryEntry entry)
    {
        var parentHandle = GetHandle(parent);
        var posixEntry = GetEntry(entry);
        if (UnlinkAtNative(
                parentHandle.FileDescriptor,
                Terminate(posixEntry.NameBytes),
                RemoveDirectoryFlag) != 0)
        {
            throw CreateException("unlinkat directory", posixEntry.DisplayName, GetErrno());
        }
    }

    private static IEnumerable<ITrashDirectoryEntry> EnumerateEntries(PosixDirectoryHandle directory)
    {
        int streamFileDescriptor = OpenAtNative(
            directory.FileDescriptor,
            [ (byte)'.', 0 ],
            DirectoryOpenFlags);
        if (streamFileDescriptor < 0)
            throw CreateException("openat directory stream", ".", GetErrno());

        IntPtr stream = FdOpenDirectoryNative(streamFileDescriptor);
        if (stream == IntPtr.Zero)
        {
            int error = GetErrno();
            CloseNative(streamFileDescriptor);
            throw CreateException("fdopendir", ".", error);
        }

        try
        {
            while (true)
            {
                SetErrno(0);
                IntPtr entryPointer = ReadDirectoryNative(stream);
                if (entryPointer == IntPtr.Zero)
                {
                    int error = GetErrno();
                    if (error != 0)
                        throw CreateException("readdir", ".", error);
                    yield break;
                }

                var entry = ParseDirectoryEntry(entryPointer);
                if (entry is not null)
                    yield return entry;
            }
        }
        finally
        {
            CloseDirectoryNative(stream);
        }
    }

    private static PosixTrashDirectoryEntry? ParseDirectoryEntry(IntPtr entryPointer)
    {
        int nameOffset = OperatingSystem.IsMacOS() ? 21 : 19;
        int typeOffset = OperatingSystem.IsMacOS() ? 20 : 18;
        int recordLength = (ushort)Marshal.ReadInt16(entryPointer, 16);
        if (recordLength <= nameOffset)
            throw new IOException("readdir returned an invalid directory entry.");

        var name = new byte[recordLength - nameOffset];
        int length = 0;
        while (length < name.Length)
        {
            byte value = Marshal.ReadByte(entryPointer, nameOffset + length);
            if (value == 0)
                break;
            name[length++] = value;
        }

        if (length == name.Length)
            throw new IOException("readdir returned a directory name without a terminator.");

        if (length == 0 || (length == 1 && name[0] == (byte)'.')
            || (length == 2 && name[0] == (byte)'.' && name[1] == (byte)'.'))
        {
            return null;
        }

        Array.Resize(ref name, length);
        byte type = Marshal.ReadByte(entryPointer, typeOffset);
        return new PosixTrashDirectoryEntry(
            name,
            Encoding.UTF8.GetString(name),
            type is DirectoryType or UnknownType,
            type == SymbolicLinkType);
    }

    private static PosixDirectoryHandle OpenDirectoryPath(string path)
    {
        int fileDescriptor = OpenNative(Terminate(Encoding.UTF8.GetBytes(path)), DirectoryOpenFlags);
        if (fileDescriptor < 0)
            throw CreateException("open directory anchor", path, GetErrno());

        return new PosixDirectoryHandle(fileDescriptor);
    }

    private static PosixDirectoryHandle OpenAt(
        PosixDirectoryHandle parent,
        byte[] name,
        int flags)
    {
        int fileDescriptor = OpenAtNative(parent.FileDescriptor, Terminate(name), flags);
        if (fileDescriptor < 0)
            throw CreateException("openat path component", Encoding.UTF8.GetString(name), GetErrno());

        return new PosixDirectoryHandle(fileDescriptor);
    }

    private static IReadOnlyList<string> SplitAbsolutePath(string absolutePath)
    {
        if (string.IsNullOrEmpty(absolutePath) || absolutePath[0] != '/')
            throw new ArgumentException("An absolute POSIX path is required.", nameof(absolutePath));

        if (absolutePath == "/")
            return [];

        var components = absolutePath[1..].Split('/', StringSplitOptions.None);
        if (components.Any(component =>
                component.Length == 0 || component is "." or ".."))
        {
            throw new ArgumentException(
                "POSIX path components must not be empty, '.' or '..'.",
                nameof(absolutePath));
        }

        return components;
    }

    private static byte[] EncodePathComponent(string component) =>
        Encoding.UTF8.GetBytes(component);

    private static byte[] Terminate(byte[] bytes)
    {
        var terminated = new byte[bytes.Length + 1];
        bytes.CopyTo(terminated, 0);
        return terminated;
    }

    private static PosixDirectoryHandle GetHandle(ITrashDirectoryHandle handle) =>
        handle as PosixDirectoryHandle
        ?? throw new ArgumentException("The directory handle belongs to another filesystem.");

    private static PosixTrashDirectoryEntry GetEntry(ITrashDirectoryEntry entry) =>
        entry as PosixTrashDirectoryEntry
        ?? throw new ArgumentException("The directory entry belongs to another filesystem.");

    private static void EnsureSupportedPlatform()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("POSIX trash access requires Linux or macOS.");

        if (IntPtr.Size != 8)
            throw new PlatformNotSupportedException("POSIX directory entry layout requires a 64-bit process.");
    }

    private static int DirectoryOpenFlags =>
        ReadOnly | ODirectory | ONoFollow | OCloseOnExec;

    private static int RemoveDirectoryFlag =>
        OperatingSystem.IsMacOS() ? MacAtRemoveDirectory : LinuxAtRemoveDirectory;

    private static int ODirectory =>
        OperatingSystem.IsMacOS() ? MacODirectory : LinuxODirectory;

    private static int ONoFollow =>
        OperatingSystem.IsMacOS() ? MacONoFollow : LinuxONoFollow;

    private static int OCloseOnExec =>
        OperatingSystem.IsMacOS() ? MacOCloseOnExec : LinuxOCloseOnExec;

    private static int NotDirectoryError => 20;
    private static int TooManySymbolicLinksError =>
        OperatingSystem.IsMacOS() ? 62 : 40;
    private const int AccessDeniedError = 13;
    private const int OperationNotPermittedError = 1;
    private const int NoEntryError = 2;

    private static Exception CreateException(string operation, string path, int error)
    {
        string message = $"{operation} failed for '{path}' with errno {error}.";
        if (error is AccessDeniedError or OperationNotPermittedError)
            return new UnauthorizedAccessException(message);
        if (error == NoEntryError)
            return new DirectoryNotFoundException(message);
        return new IOException(message, error);
    }

    private static int GetErrno()
    {
        IntPtr errnoPointer = OperatingSystem.IsMacOS()
            ? GetMacErrnoLocationNative()
            : GetLinuxErrnoLocationNative();
        return Marshal.ReadInt32(errnoPointer);
    }

    private static void SetErrno(int error)
    {
        IntPtr errnoPointer = OperatingSystem.IsMacOS()
            ? GetMacErrnoLocationNative()
            : GetLinuxErrnoLocationNative();
        Marshal.WriteInt32(errnoPointer, error);
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int OpenNative(byte[] path, int flags);

    [DllImport("libc", EntryPoint = "openat", SetLastError = true)]
    private static extern int OpenAtNative(int directoryFileDescriptor, byte[] path, int flags);

    [DllImport("libc", EntryPoint = "unlinkat", SetLastError = true)]
    private static extern int UnlinkAtNative(int directoryFileDescriptor, byte[] path, int flags);

    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    private static extern int CloseNative(int fileDescriptor);

    [DllImport("libc", EntryPoint = "fdopendir", SetLastError = true)]
    private static extern IntPtr FdOpenDirectoryNative(int fileDescriptor);

    [DllImport("libc", EntryPoint = "readdir", SetLastError = true)]
    private static extern IntPtr ReadDirectoryNative(IntPtr directoryStream);

    [DllImport("libc", EntryPoint = "closedir", SetLastError = true)]
    private static extern int CloseDirectoryNative(IntPtr directoryStream);

    [DllImport("libc", EntryPoint = "__errno_location")]
    private static extern IntPtr GetLinuxErrnoLocationNative();

    [DllImport("libc", EntryPoint = "__error")]
    private static extern IntPtr GetMacErrnoLocationNative();

    private sealed class PosixTrashDirectoryEntry(
        byte[] nameBytes,
        string displayName,
        bool isDirectory,
        bool isReparsePoint) : ITrashDirectoryEntry
    {
        public byte[] NameBytes { get; } = nameBytes;
        public string DisplayName { get; } = displayName;
        public bool IsDirectory { get; } = isDirectory;
        public bool IsReparsePoint { get; } = isReparsePoint;
    }

    private sealed class PosixDirectoryHandle : SafeHandle, ITrashDirectoryHandle
    {
        public PosixDirectoryHandle(int fileDescriptor)
            : base(new IntPtr(-1), ownsHandle: true)
        {
            SetHandle(new IntPtr(fileDescriptor));
        }

        public int FileDescriptor => checked((int)handle);
        public override bool IsInvalid => handle == new IntPtr(-1);

        protected override bool ReleaseHandle() => CloseNative((int)handle) == 0;
    }
}
