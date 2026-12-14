using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Spacetide.Core.Copy
{
    /// <summary>The Windows calls a copy is made of.  A file is opened by its name alone, inside its folder that is
    /// already open, so Windows does not walk the path from the drive's root for each one; a new file gets its size
    /// and attributes in the call that makes it.</summary>
    [System.Security.SuppressUnmanagedCodeSecurity]
    internal static unsafe class CopyNative
    {
        // ---- access ----
        internal const uint FILE_READ_DATA = 0x1, FILE_WRITE_DATA = 0x2, FILE_APPEND_DATA = 0x4, FILE_READ_ATTRIBUTES = 0x80,
            FILE_WRITE_ATTRIBUTES = 0x100, DELETE = 0x10000, SYNCHRONIZE = 0x100000, FILE_LIST_DIRECTORY = 0x1,
            FILE_ADD_FILE = 0x2, FILE_ADD_SUBDIRECTORY = 0x4, FILE_TRAVERSE = 0x20;
        // ---- what to do when the name is taken ----
        internal const uint FILE_OPEN = 1, FILE_CREATE = 2, FILE_OPEN_IF = 3, FILE_OVERWRITE_IF = 5;
        // ---- options ----
        internal const uint FILE_DIRECTORY_FILE = 0x1, FILE_SEQUENTIAL_ONLY = 0x4, FILE_NO_INTERMEDIATE_BUFFERING = 0x8,
            FILE_SYNCHRONOUS_IO_NONALERT = 0x20, FILE_NON_DIRECTORY_FILE = 0x40, FILE_OPEN_FOR_BACKUP_INTENT = 0x4000,
            FILE_OPEN_REPARSE_POINT = 0x200000;
        // ---- kinds of information ----
        internal const int FileBasicInformation = 4, FileRenameInformation = 10, FileDispositionInformation = 13,
            FileEndOfFileInformation = 20, FileStreamInformation = 22, FileNetworkOpenInformation = 34,
            FileDispositionInformationEx = 64, FileRenameInformationEx = 65;
        // ---- answers ----
        internal const int STATUS_OBJECT_NAME_COLLISION = unchecked((int)0xC0000035),
            STATUS_OBJECT_NAME_NOT_FOUND = unchecked((int)0xC0000034),
            STATUS_OBJECT_PATH_NOT_FOUND = unchecked((int)0xC000003A),
            STATUS_SHARING_VIOLATION = unchecked((int)0xC0000043),
            STATUS_END_OF_FILE = unchecked((int)0xC0000011),
            STATUS_DIRECTORY_NOT_EMPTY = unchecked((int)0xC0000101),
            STATUS_FILE_IS_A_DIRECTORY = unchecked((int)0xC00000BA),
            STATUS_NOT_A_DIRECTORY = unchecked((int)0xC0000103),
            STATUS_INVALID_PARAMETER = unchecked((int)0xC000000D),
            STATUS_NOT_SAME_DEVICE = unchecked((int)0xC00000D4),
            STATUS_BUFFER_OVERFLOW = unchecked((int)0x80000005);

        /// <summary>The attributes a copy takes from its original: read-only, hidden, system, archive, "not indexed".
        /// The others say how a file is stored where it is (compressed, encrypted, a link), which the place it goes
        /// to decides for itself.</summary>
        internal const uint Settable = 0x1 | 0x2 | 0x4 | 0x20 | 0x2000;

        /// <summary>Times, sizes and attributes of an open file in one answer (FILE_NETWORK_OPEN_INFORMATION).</summary>
        [StructLayout(LayoutKind.Sequential)]
        internal struct OpenInfo
        {
            public long Created, Accessed, Modified, Changed, Allocated, Size;
            public uint Attributes;
            uint _pad;
        }

        /// <summary>FILE_BASIC_INFORMATION: a time of 0 and attributes of 0 are left as they are.</summary>
        [StructLayout(LayoutKind.Sequential)]
        internal struct BasicInfo
        {
            public long Created, Accessed, Modified, Changed;
            public uint Attributes;
            uint _pad;
        }

        [DllImport("ntdll.dll")]
        static extern int NtCreateFile(out IntPtr handle, uint access, ref Native.OBJECT_ATTRIBUTES attributes,
            out Native.IO_STATUS_BLOCK io, long* allocationSize, uint fileAttributes, uint share, uint disposition,
            uint options, IntPtr ea, uint eaLength);

        [DllImport("ntdll.dll")]
        internal static extern int NtReadFile(IntPtr file, IntPtr ev, IntPtr apc, IntPtr apcContext,
            out Native.IO_STATUS_BLOCK io, byte* buffer, uint length, long* offset, IntPtr key);

        [DllImport("ntdll.dll")]
        internal static extern int NtWriteFile(IntPtr file, IntPtr ev, IntPtr apc, IntPtr apcContext,
            out Native.IO_STATUS_BLOCK io, byte* buffer, uint length, long* offset, IntPtr key);

        [DllImport("ntdll.dll")]
        internal static extern int NtSetInformationFile(IntPtr file, out Native.IO_STATUS_BLOCK io, void* info, uint length, int kind);

        [DllImport("ntdll.dll")]
        internal static extern int NtFlushBuffersFile(IntPtr file, out Native.IO_STATUS_BLOCK io);

        // (the C runtime's compare, part of every Windows: 58 GB/s on one thread where Windows' own RtlCompareMemory
        // does 12 - a checksum of both sides, at 24 GB/s each, would be a quarter as fast)
        [DllImport("msvcrt.dll", CallingConvention = CallingConvention.Cdecl)]
        static extern int memcmp(byte* a, byte* b, UIntPtr length);

        [DllImport("ntdll.dll")]
        static extern int RtlNtStatusToDosError(int status);

        /// <summary>Opens or makes a file or folder.  <paramref name="parent"/>: an open folder the name is in, or zero
        /// for a whole path as Windows names it inside (<see cref="NtPath"/>).  Returns Windows' answer; 0 is success.</summary>
        internal static int Create(IntPtr parent, char* name, int chars, uint access, uint share, uint disposition, uint options,
            uint attributes, long allocation, out IntPtr handle)
        {
            var text = new Native.UNICODE_STRING { Length = (ushort)(chars * 2), MaximumLength = (ushort)(chars * 2), Buffer = (IntPtr)name };
            var oa = new Native.OBJECT_ATTRIBUTES
            {
                Length = sizeof(Native.OBJECT_ATTRIBUTES),
                RootDirectory = parent,
                ObjectName = (IntPtr)(&text),
                Attributes = Native.OBJ_CASE_INSENSITIVE,
            };
            int status = NtCreateFile(out handle, access, ref oa, out _, allocation > 0 ? &allocation : null, attributes, share,
                disposition, options, IntPtr.Zero, 0);
            if (status != 0) handle = IntPtr.Zero;
            return status;
        }

        internal static int Create(IntPtr parent, string name, uint access, uint share, uint disposition, uint options,
            uint attributes, long allocation, out IntPtr handle)
        {
            // a name longer than Windows can be told in one piece: refused here as Windows would refuse it
            if (name.Length > 32766) { handle = IntPtr.Zero; return STATUS_OBJECT_NAME_NOT_FOUND; }
            fixed (char* p = name)
                return Create(parent, p, name.Length, access, share, disposition, options, attributes, allocation, out handle);
        }

        /// <summary>Opens a folder at a whole path, making it when it is not there (the folder it is in must be).
        /// <paramref name="made"/>: it was not there before.</summary>
        internal static int CreateFolder(string path, uint attributes, out IntPtr handle, out bool made)
        {
            string nt = NtPath(path);
            fixed (char* p = nt)
            {
                var text = new Native.UNICODE_STRING { Length = (ushort)(nt.Length * 2), MaximumLength = (ushort)(nt.Length * 2), Buffer = (IntPtr)p };
                var oa = new Native.OBJECT_ATTRIBUTES
                {
                    Length = sizeof(Native.OBJECT_ATTRIBUTES), ObjectName = (IntPtr)(&text), Attributes = Native.OBJ_CASE_INSENSITIVE,
                };
                int status = NtCreateFile(out handle, FILE_LIST_DIRECTORY | FILE_READ_ATTRIBUTES | SYNCHRONIZE, ref oa, out var io, null,
                    attributes == 0 ? Native.FILE_ATTRIBUTE_NORMAL : attributes, Native.FILE_SHARE_ALL, FILE_OPEN_IF,
                    FILE_DIRECTORY_FILE | FILE_SYNCHRONOUS_IO_NONALERT | FILE_OPEN_FOR_BACKUP_INTENT, IntPtr.Zero, 0);
                made = status == 0 && (long)io.Information == 2;    // FILE_CREATED
                if (status != 0) handle = IntPtr.Zero;
                return status;
            }
        }

        /// <summary>A path as Windows names it inside: any length, nothing in it read as a pattern.</summary>
        internal static string NtPath(string path) =>
            path.StartsWith(@"\\?\", StringComparison.Ordinal) ? @"\??\" + path.Substring(4) :
            path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\??\UNC\" + path.Substring(2) : @"\??\" + path;

        /// <summary>A folder opened to list it and to open what is in it by name.</summary>
        internal static int OpenFolder(string path, out IntPtr handle, uint extraAccess = 0) =>
            Create(IntPtr.Zero, NtPath(path), FILE_LIST_DIRECTORY | FILE_TRAVERSE | FILE_READ_ATTRIBUTES | SYNCHRONIZE | extraAccess,
                Native.FILE_SHARE_ALL, FILE_OPEN, FILE_DIRECTORY_FILE | FILE_SYNCHRONOUS_IO_NONALERT | FILE_OPEN_FOR_BACKUP_INTENT,
                0, 0, out handle);

        internal static bool Query(IntPtr file, out OpenInfo info)
        {
            fixed (OpenInfo* p = &info)
                return Native.NtQueryInformationFile(file, out _, p, (uint)sizeof(OpenInfo), FileNetworkOpenInformation) == 0;
        }

        /// <summary>Gives a file its times and, unless 0, its attributes.</summary>
        internal static int SetBasic(IntPtr file, long created, long modified, uint attributes)
        {
            var info = new BasicInfo { Created = created, Modified = modified, Attributes = attributes };
            return NtSetInformationFile(file, out _, &info, (uint)sizeof(BasicInfo), FileBasicInformation);
        }

        internal static int SetLength(IntPtr file, long length) =>
            NtSetInformationFile(file, out _, &length, 8, FileEndOfFileInformation);

        /// <summary>Marks an open file or folder to be removed when it is closed.  A read-only file goes too where
        /// Windows can do that in one step (Windows 10 1809 and later); older ones have the attribute lifted first.</summary>
        internal static int Unlink(IntPtr file, uint attributes)
        {
            const uint Delete = 0x1, PosixSemantics = 0x2, IgnoreReadOnly = 0x10;
            uint flags = Delete | PosixSemantics | IgnoreReadOnly;
            int status = NtSetInformationFile(file, out _, &flags, 4, FileDispositionInformationEx);
            if (status == 0) return 0;
            if ((attributes & Native.FILE_ATTRIBUTE_READONLY) != 0)
            {
                uint rest = attributes & Settable & ~Native.FILE_ATTRIBUTE_READONLY;
                SetBasic(file, 0, 0, rest != 0 ? rest : Native.FILE_ATTRIBUTE_NORMAL);
            }
            byte delete = 1;
            return NtSetInformationFile(file, out _, &delete, 1, FileDispositionInformation);
        }

        /// <summary>Gives an open file another name in the folder <paramref name="parent"/> (zero: <paramref name="name"/>
        /// is a whole path as <see cref="NtPath"/> gives it).  <paramref name="replace"/>: a file of that name is
        /// replaced in the same step, so there is no moment without one.</summary>
        internal static int MoveTo(IntPtr file, IntPtr parent, string name, bool replace)
        {
            // FILE_RENAME_INFORMATION: ReplaceIfExists or flags (padded to a pointer), RootDirectory, FileNameLength, FileName
            int bytes = name.Length * 2, nameAt = 2 * IntPtr.Size + 4;
            byte* info = stackalloc byte[nameAt + bytes + 8];
            for (int i = 0; i < nameAt; i++) info[i] = 0;
            *(IntPtr*)(info + IntPtr.Size) = parent;
            *(int*)(info + 2 * IntPtr.Size) = bytes;
            fixed (char* p = name) Buffer.MemoryCopy(p, info + nameAt, bytes, bytes);
            if (replace)
            {
                // Windows 10 1809 and later: a read-only file gives way too, and so does one a program has open
                const uint ReplaceIfExists = 0x1, PosixSemantics = 0x2, IgnoreReadOnly = 0x40;
                *(uint*)info = ReplaceIfExists | PosixSemantics | IgnoreReadOnly;
                if (NtSetInformationFile(file, out _, info, (uint)(nameAt + bytes), FileRenameInformationEx) == 0) return 0;
                *(uint*)info = 1;       // (an older Windows, or a drive that knows only the plain way)
            }
            return NtSetInformationFile(file, out _, info, (uint)(nameAt + bytes), FileRenameInformation);
        }

        internal static bool Same(byte* a, byte* b, int length) =>
            length == 0 || memcmp(a, b, (UIntPtr)(uint)length) == 0;

        /// <summary>Windows' own words for one of its answers.</summary>
        internal static string Message(int status)
        {
            int error = RtlNtStatusToDosError(status);
            // 317: Windows has no words for this answer
            return error == 317 ? "Windows answered 0x" + status.ToString("X8") : new Win32Exception(error).Message.TrimEnd('.', ' ');
        }

        internal static void Close(ref IntPtr handle)
        {
            if (handle != IntPtr.Zero) Native.NtClose(handle);
            handle = IntPtr.Zero;
        }
    }
}
