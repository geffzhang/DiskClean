using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DiskClean.Services;

internal sealed class WindowsTrashFileSystem : IHandleBasedTrashFileSystem
{
    private const uint FileListDirectory = 0x00000001;
    private const uint FileReadAttributes = 0x00000080;
    private const uint Delete = 0x00010000;
    private const uint Synchronize = 0x00100000;
    private const uint ShareAll = 0x00000007;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileFlagOpenReparsePoint = 0x00200000;
    private const uint FileAttributeDirectory = 0x00000010;
    private const uint FileAttributeReparsePoint = 0x00000400;
    private const uint FileDirectoryFile = 0x00000001;
    private const uint FileSynchronousIoNonAlert = 0x00000020;
    private const uint FileOpenReparsePoint = 0x00200000;
    private const uint FileOpen = 1;
    private const uint ObjectCaseInsensitive = 0x00000040;
    private const int FileDirectoryInformation = 1;
    private const int FileAttributeTagInfoClass = 9;
    private const int FileDispositionInfoClass = 4;
    private const int DirectoryInformationHeaderSize = 64;
    private const int DirectoryBufferSize = 64 * 1024;
    private const int StatusNoMoreFiles = unchecked((int)0x80000006);
    private const int StatusObjectNameNotFound = unchecked((int)0xC0000034);
    private const int StatusObjectPathNotFound = unchecked((int)0xC000003A);
    private const int StatusNotADirectory = unchecked((int)0xC0000103);
    private const int StatusAccessDenied = unchecked((int)0xC0000022);
    private const int StatusReparsePointEncountered = unchecked((int)0xC000050B);
    private const int ErrorAccessDenied = 5;
    private const int ErrorSharingViolation = 32;

    public ITrashDirectoryHandle OpenRoot(string absolutePath)
    {
        var (volumeRoot, components) = SplitAbsolutePath(absolutePath);
        IntPtr rootHandle = CreateFileNative(
            volumeRoot,
            FileListDirectory | FileReadAttributes | Synchronize,
            ShareAll,
            IntPtr.Zero,
            OpenExisting,
            FileFlagBackupSemantics | FileFlagOpenReparsePoint,
            IntPtr.Zero);
        if (rootHandle == new IntPtr(-1))
            throw CreateWin32Exception("open volume root", volumeRoot, Marshal.GetLastWin32Error());

        var current = new WindowsTrashDirectoryHandle(rootHandle);
        try
        {
            ValidateOpenedDirectory(current, volumeRoot);
            foreach (string component in components)
            {
                var next = OpenRelative(
                    current,
                    component,
                    FileListDirectory | FileReadAttributes | Synchronize,
                    FileDirectoryFile | FileOpenReparsePoint | FileSynchronousIoNonAlert);
                try
                {
                    ValidateOpenedDirectory(next, component);
                }
                catch
                {
                    next.Dispose();
                    throw;
                }

                current.Dispose();
                current = next;
            }

            return current;
        }
        catch
        {
            current.Dispose();
            throw;
        }
    }

    public IEnumerable<ITrashDirectoryEntry> EnumerateEntries(ITrashDirectoryHandle directory)
    {
        var handle = GetHandle(directory);
        return EnumerateEntriesCore(handle);
    }

    public ITrashDirectoryHandle? TryOpenDirectory(
        ITrashDirectoryHandle parent,
        ITrashDirectoryEntry entry)
    {
        var windowsEntry = GetEntry(entry);
        if (windowsEntry.IsReparsePoint || !windowsEntry.IsDirectory)
            return null;

        WindowsTrashDirectoryHandle handle;
        try
        {
            handle = OpenRelative(
                GetHandle(parent),
                windowsEntry.Name,
                FileListDirectory | FileReadAttributes | Synchronize,
                FileDirectoryFile | FileOpenReparsePoint | FileSynchronousIoNonAlert);
        }
        catch (IOException exception) when (IsNotDirectoryOrReparse(exception))
        {
            return null;
        }

        try
        {
            var attributes = GetAttributes(handle);
            if ((attributes.FileAttributes & FileAttributeReparsePoint) != 0
                || (attributes.FileAttributes & FileAttributeDirectory) == 0)
            {
                handle.Dispose();
                return null;
            }

            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public void DeleteEntry(ITrashDirectoryHandle parent, ITrashDirectoryEntry entry)
    {
        var windowsEntry = GetEntry(entry);
        var handle = OpenRelative(
            GetHandle(parent),
            windowsEntry.Name,
            Delete | FileReadAttributes | Synchronize,
            FileOpenReparsePoint | FileSynchronousIoNonAlert);
        using (handle)
        {
            var attributes = GetAttributes(handle);
            ValidateEntryType(windowsEntry, attributes, deletingDirectory: false);
            MarkForDeletion(handle, windowsEntry.Name);
        }
    }

    public void DeleteDirectory(ITrashDirectoryHandle parent, ITrashDirectoryEntry entry)
    {
        var windowsEntry = GetEntry(entry);
        var handle = OpenRelative(
            GetHandle(parent),
            windowsEntry.Name,
            Delete | FileReadAttributes | Synchronize,
            FileDirectoryFile | FileOpenReparsePoint | FileSynchronousIoNonAlert);
        using (handle)
        {
            var attributes = GetAttributes(handle);
            ValidateEntryType(windowsEntry, attributes, deletingDirectory: true);
            MarkForDeletion(handle, windowsEntry.Name);
        }
    }

    private static IEnumerable<ITrashDirectoryEntry> EnumerateEntriesCore(
        WindowsTrashDirectoryHandle directory)
    {
        bool addedReference = false;
        IntPtr buffer = IntPtr.Zero;
        try
        {
            directory.DangerousAddRef(ref addedReference);
            buffer = Marshal.AllocHGlobal(DirectoryBufferSize);
            bool restartScan = true;
            while (true)
            {
                var ioStatus = default(IoStatusBlock);
                int status = NtQueryDirectoryFileNative(
                    directory.DangerousGetHandle(),
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    ref ioStatus,
                    buffer,
                    DirectoryBufferSize,
                    FileDirectoryInformation,
                    returnSingleEntry: 0,
                    IntPtr.Zero,
                    restartScan ? (byte)1 : (byte)0);
                restartScan = false;

                if (status == StatusNoMoreFiles)
                    yield break;
                if (status < 0)
                    throw CreateNtException("enumerate directory", ".", status);

                int offset = 0;
                while (true)
                {
                    uint nextOffset = unchecked((uint)Marshal.ReadInt32(buffer, offset));
                    uint fileAttributes = unchecked((uint)Marshal.ReadInt32(buffer, offset + 56));
                    uint nameLength = unchecked((uint)Marshal.ReadInt32(buffer, offset + 60));
                    int available = nextOffset == 0
                        ? DirectoryBufferSize - offset - DirectoryInformationHeaderSize
                        : checked((int)nextOffset) - DirectoryInformationHeaderSize;
                    if ((nameLength & 1) != 0 || nameLength > available)
                        throw new IOException("NtQueryDirectoryFile returned an invalid file name.");

                    string name = ReadUnicodeString(
                        IntPtr.Add(buffer, offset + DirectoryInformationHeaderSize),
                        checked((int)nameLength));
                    if (!IsDotEntry(name))
                    {
                        ValidateEntryName(name);
                        yield return new WindowsTrashDirectoryEntry(
                            name,
                            (fileAttributes & FileAttributeDirectory) != 0,
                            (fileAttributes & FileAttributeReparsePoint) != 0);
                    }

                    if (nextOffset == 0)
                        break;
                    if (nextOffset < DirectoryInformationHeaderSize
                        || (nextOffset & 3) != 0
                        || nextOffset > DirectoryBufferSize - offset - DirectoryInformationHeaderSize)
                    {
                        throw new IOException("NtQueryDirectoryFile returned an invalid entry offset.");
                    }

                    offset += checked((int)nextOffset);
                }
            }
        }
        finally
        {
            if (buffer != IntPtr.Zero)
                Marshal.FreeHGlobal(buffer);
            if (addedReference)
                directory.DangerousRelease();
        }
    }

    private static WindowsTrashDirectoryHandle OpenRelative(
        WindowsTrashDirectoryHandle parent,
        string name,
        uint desiredAccess,
        uint createOptions)
    {
        ValidateEntryName(name);
        int byteLength = checked(name.Length * sizeof(char));
        IntPtr nameBuffer = Marshal.StringToHGlobalUni(name);
        IntPtr unicodeStringBuffer = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeString>());
        bool addedReference = false;
        try
        {
            Marshal.StructureToPtr(
                new UnicodeString
                {
                    Length = checked((ushort)byteLength),
                    MaximumLength = checked((ushort)(byteLength + sizeof(char))),
                    Buffer = nameBuffer
                },
                unicodeStringBuffer,
                fDeleteOld: false);
            var attributes = new ObjectAttributes
            {
                Length = Marshal.SizeOf<ObjectAttributes>(),
                RootDirectory = IntPtr.Zero,
                ObjectName = unicodeStringBuffer,
                Attributes = ObjectCaseInsensitive,
                SecurityDescriptor = IntPtr.Zero,
                SecurityQualityOfService = IntPtr.Zero
            };
            parent.DangerousAddRef(ref addedReference);
            attributes.RootDirectory = parent.DangerousGetHandle();
            var ioStatus = default(IoStatusBlock);
            int status = NtCreateFileNative(
                out IntPtr fileHandle,
                desiredAccess,
                ref attributes,
                ref ioStatus,
                IntPtr.Zero,
                0,
                ShareAll,
                FileOpen,
                createOptions,
                IntPtr.Zero,
                0);
            if (status < 0)
                throw CreateNtException("open relative entry", name, status);

            return new WindowsTrashDirectoryHandle(fileHandle);
        }
        finally
        {
            if (addedReference)
                parent.DangerousRelease();
            Marshal.FreeHGlobal(unicodeStringBuffer);
            Marshal.FreeHGlobal(nameBuffer);
        }
    }

    private static void ValidateOpenedDirectory(WindowsTrashDirectoryHandle handle, string path)
    {
        var attributes = GetAttributes(handle);
        if ((attributes.FileAttributes & FileAttributeReparsePoint) != 0)
            throw new IOException($"Refusing to traverse reparse point '{path}'.");
        if ((attributes.FileAttributes & FileAttributeDirectory) == 0)
            throw new IOException($"Expected a directory at '{path}'.");
    }

    private static FileAttributeTagInfo GetAttributes(WindowsTrashDirectoryHandle handle)
    {
        bool addedReference = false;
        try
        {
            handle.DangerousAddRef(ref addedReference);
            if (GetFileInformationByHandleExNative(
                    handle.DangerousGetHandle(),
                    FileAttributeTagInfoClass,
                    out FileAttributeTagInfo attributes,
                    Marshal.SizeOf<FileAttributeTagInfo>()) == 0)
            {
                throw CreateWin32Exception(
                    "read handle attributes",
                    string.Empty,
                    Marshal.GetLastWin32Error());
            }

            return attributes;
        }
        finally
        {
            if (addedReference)
                handle.DangerousRelease();
        }
    }

    private static void ValidateEntryType(
        WindowsTrashDirectoryEntry entry,
        FileAttributeTagInfo attributes,
        bool deletingDirectory)
    {
        bool isDirectory = (attributes.FileAttributes & FileAttributeDirectory) != 0;
        bool isReparsePoint = (attributes.FileAttributes & FileAttributeReparsePoint) != 0;
        if (isDirectory != entry.IsDirectory
            || isReparsePoint != entry.IsReparsePoint
            || (deletingDirectory && (!isDirectory || isReparsePoint))
            || (!deletingDirectory && isDirectory && !isReparsePoint))
        {
            throw new IOException($"Directory entry '{entry.Name}' changed during cleanup.");
        }
    }

    private static void MarkForDeletion(WindowsTrashDirectoryHandle handle, string name)
    {
        bool addedReference = false;
        try
        {
            handle.DangerousAddRef(ref addedReference);
            var disposition = new FileDispositionInfo { DeleteFile = 1 };
            if (SetFileInformationByHandleNative(
                    handle.DangerousGetHandle(),
                    FileDispositionInfoClass,
                    ref disposition,
                    Marshal.SizeOf<FileDispositionInfo>()) == 0)
            {
                throw CreateWin32Exception(
                    "mark entry for deletion",
                    name,
                    Marshal.GetLastWin32Error());
            }
        }
        finally
        {
            if (addedReference)
                handle.DangerousRelease();
        }
    }

    private static bool IsNotDirectoryOrReparse(IOException exception) =>
        exception.HResult == StatusNotADirectory
        || exception.HResult == StatusReparsePointEncountered;

    private static (string Root, IReadOnlyList<string> Components) SplitAbsolutePath(string path)
    {
        if (string.IsNullOrEmpty(path)
            || path.Length < 3
            || !char.IsAsciiLetter(path[0])
            || path[1] != ':'
            || path[2] != '\\')
        {
            throw new ArgumentException(
                "An absolute local-volume path is required.",
                nameof(path));
        }

        if (path.Contains('/'))
            throw new ArgumentException("Path components must use Windows separators.", nameof(path));

        string remainder = path[3..];
        if (remainder.EndsWith('\\'))
            remainder = remainder[..^1];
        if (remainder.Length == 0)
            return (path[..3], []);

        var components = remainder.Split('\\', StringSplitOptions.None);
        foreach (string component in components)
            ValidateEntryName(component);

        return (path[..3], components);
    }

    private static void ValidateEntryName(string name)
    {
        if (string.IsNullOrEmpty(name)
            || name is "." or ".."
            || name.Contains('\\')
            || name.Contains('/')
            || name.Contains(':')
            || name.Contains('\0'))
        {
            throw new ArgumentException("A single, non-traversal directory entry name is required.", nameof(name));
        }
    }

    private static bool IsDotEntry(string name) => name is "." or "..";

    private static string ReadUnicodeString(IntPtr buffer, int byteLength)
    {
        var characters = new char[byteLength / sizeof(char)];
        for (int index = 0; index < characters.Length; index++)
            characters[index] = (char)Marshal.ReadInt16(buffer, index * sizeof(char));
        return new string(characters);
    }

    private static Exception CreateNtException(string operation, string name, int status)
    {
        string message =
            $"{operation} failed for '{name}' with NTSTATUS 0x{unchecked((uint)status):X8}.";
        if (status == StatusAccessDenied)
            return new UnauthorizedAccessException(message);
        if (status is StatusObjectNameNotFound or StatusObjectPathNotFound)
            return new DirectoryNotFoundException(message);
        return new IOException(message, status);
    }

    private static Exception CreateWin32Exception(string operation, string path, int error)
    {
        string message =
            $"{operation} failed for '{path}' with Win32 error {error}: {new Win32Exception(error).Message}";
        if (error == ErrorAccessDenied)
            return new UnauthorizedAccessException(message);
        if (error == 2 || error == 3)
            return new DirectoryNotFoundException(message);
        if (error == ErrorSharingViolation)
            return new IOException(message, error);
        return new IOException(message, error);
    }

    private static WindowsTrashDirectoryHandle GetHandle(ITrashDirectoryHandle handle) =>
        handle as WindowsTrashDirectoryHandle
        ?? throw new ArgumentException("The directory handle belongs to another filesystem.");

    private static WindowsTrashDirectoryEntry GetEntry(ITrashDirectoryEntry entry) =>
        entry as WindowsTrashDirectoryEntry
        ?? throw new ArgumentException("The directory entry belongs to another filesystem.");

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileNative(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    private static extern int GetFileInformationByHandleExNative(
        IntPtr fileHandle,
        int fileInformationClass,
        out FileAttributeTagInfo fileInformation,
        int bufferSize);

    [DllImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", SetLastError = true)]
    private static extern int SetFileInformationByHandleNative(
        IntPtr fileHandle,
        int fileInformationClass,
        ref FileDispositionInfo fileInformation,
        int bufferSize);

    [DllImport("ntdll.dll", EntryPoint = "NtCreateFile")]
    private static extern int NtCreateFileNative(
        out IntPtr fileHandle,
        uint desiredAccess,
        ref ObjectAttributes objectAttributes,
        ref IoStatusBlock ioStatusBlock,
        IntPtr allocationSize,
        uint fileAttributes,
        uint shareAccess,
        uint createDisposition,
        uint createOptions,
        IntPtr eaBuffer,
        uint eaLength);

    [DllImport("ntdll.dll", EntryPoint = "NtQueryDirectoryFile")]
    private static extern int NtQueryDirectoryFileNative(
        IntPtr fileHandle,
        IntPtr eventHandle,
        IntPtr apcRoutine,
        IntPtr apcContext,
        ref IoStatusBlock ioStatusBlock,
        IntPtr fileInformation,
        int length,
        int fileInformationClass,
        byte returnSingleEntry,
        IntPtr fileName,
        byte restartScan);

    [DllImport("kernel32.dll", EntryPoint = "CloseHandle", SetLastError = true)]
    private static extern int CloseHandleNative(IntPtr handle);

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
    private struct FileDispositionInfo
    {
        public int DeleteFile;
    }

    private sealed class WindowsTrashDirectoryEntry(
        string name,
        bool isDirectory,
        bool isReparsePoint) : ITrashDirectoryEntry
    {
        public string Name { get; } = name;
        public string DisplayName { get; } = name;
        public bool IsDirectory { get; } = isDirectory;
        public bool IsReparsePoint { get; } = isReparsePoint;
    }

    private sealed class WindowsTrashDirectoryHandle : SafeHandle, ITrashDirectoryHandle
    {
        public WindowsTrashDirectoryHandle(IntPtr handle)
            : base(new IntPtr(-1), ownsHandle: true)
        {
            SetHandle(handle);
        }

        public override bool IsInvalid => handle == new IntPtr(-1) || handle == IntPtr.Zero;

        protected override bool ReleaseHandle() => CloseHandleNative(handle) != 0;
    }
}
