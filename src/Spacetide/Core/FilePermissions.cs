using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Spacetide.Core
{
    /// <summary>The current owner and access list of one file system object, in Windows' entry order.</summary>
    [SuppressUnmanagedCodeSecurity]
    internal sealed class FilePermissions
    {
        internal readonly SecurityIdentifier Owner;
        internal readonly bool InheritanceEnabled;
        internal readonly Entry[] Entries;
        internal readonly string EmptyMessage;
        readonly RawSecurityDescriptor _descriptor;
        internal string Sddl() => _descriptor.GetSddlForm(AccessControlSections.Owner | AccessControlSections.Access);

        internal sealed class Entry : INotifyPropertyChanged
        {
            internal readonly SecurityIdentifier Identity;
            internal int AccessMask;
            internal bool Inherited;
            internal AceQualifier? Qualifier;
            public bool IsGrant => Qualifier == AceQualifier.AccessAllowed;
            public bool IsDenial => Qualifier == AceQualifier.AccessDenied;
            public string Sid => Identity?.Value;
            public string Account { get; private set; }
            public string Type { get; internal set; }
            public string Rights { get; internal set; }
            public string Scope { get; internal set; }
            public string Mask { get; internal set; }
            public event PropertyChangedEventHandler PropertyChanged;

            internal Entry(SecurityIdentifier sid)
            {
                Identity = sid;
                Account = sid?.Value ?? "Unspecified account";
            }

            internal void SetAccount(string name)
            {
                if (Account == name) return;
                Account = name;
                PropertyChanged?.Invoke(this, AccountChanged);
            }

            static readonly PropertyChangedEventArgs AccountChanged = new PropertyChangedEventArgs(nameof(Account));
        }

        const int FileFsAttributeInformation = 5, PersistentAcls = 8;
        const int BufferTooSmall = unchecked((int)0xc0000023);
        const int OwnerAndDacl = 1 | 4;

        [DllImport("ntdll.dll")]
        static extern unsafe int NtQueryVolumeInformationFile(IntPtr file, out Native.IO_STATUS_BLOCK io,
            int* information, int bytes, int informationClass);
        [DllImport("ntdll.dll")]
        static extern unsafe int NtQuerySecurityObject(IntPtr file, int sections, byte* descriptor,
            int bytes, out int needed);
        [DllImport("ntdll.dll")]
        static extern int RtlNtStatusToDosError(int status);

        static readonly Func<byte[], int, FilePermissions> Decode = (data, length) => new FilePermissions(new RawSecurityDescriptor(data, 0));
        internal static FilePermissions Read(string path) => new Reader().ReadDescriptor(path, Decode);

        internal sealed unsafe class Reader
        {
            byte[] _data = new byte[512];

            static bool TryOpenPathNt(string path, uint desiredAccess, uint openOptions, out IntPtr handle, out int ntStatus)
            {
                handle = IntPtr.Zero;
                ntStatus = 0;
                int len = path.Length;
                if (len >= 3 && path[1] == ':' && path[2] == '\\' && len < 1020 &&
                    path.IndexOf('/') < 0 && path.IndexOf("..", StringComparison.Ordinal) < 0)
                {
                    int total = len + 4;
                    char* buf = stackalloc char[total];
                    buf[0] = '\\'; buf[1] = '?'; buf[2] = '?'; buf[3] = '\\';
                    fixed (char* src = path)
                        Buffer.MemoryCopy(src, buf + 4, (long)len * 2, (long)len * 2);
                    var us = new Native.UNICODE_STRING
                    {
                        Length = (ushort)(total * 2),
                        MaximumLength = (ushort)(total * 2),
                        Buffer = (IntPtr)buf
                    };
                    var oa = new Native.OBJECT_ATTRIBUTES
                    {
                        Length = sizeof(Native.OBJECT_ATTRIBUTES),
                        ObjectName = (IntPtr)(&us),
                        Attributes = Native.OBJ_CASE_INSENSITIVE
                    };
                    ntStatus = Native.NtOpenFile(out handle, desiredAccess, ref oa, out _, Native.FILE_SHARE_ALL, openOptions);
                    return true;
                }
                return false;
            }

            static bool HasPersistentAcls(IntPtr file, out int status)
            {
                int* attrs = stackalloc int[8];
                status = NtQueryVolumeInformationFile(file, out var io, attrs, 8 * sizeof(int), FileFsAttributeInformation);
                if (status != 0 && !(status == Native.STATUS_BUFFER_OVERFLOW && io.Information.ToInt64() >= sizeof(int)))
                    return false;
                status = 0;
                return (attrs[0] & PersistentAcls) != 0;
            }

            /// <summary>Opens a parent directory once so its children can be opened relative to it without full-path walks.</summary>
            internal IntPtr OpenParentForRelative(string path, out bool persistentAcls, bool skipVolumeCheck = false)
            {
                persistentAcls = skipVolumeCheck;
                IntPtr handle = IntPtr.Zero;
                uint access = Native.FILE_TRAVERSE | Native.FILE_READ_ATTRIBUTES;
                uint options = Native.FILE_DIRECTORY_FILE | Native.FILE_OPEN_FOR_BACKUP_INTENT | Native.FILE_OPEN_REPARSE_POINT;
                if (TryOpenPathNt(path, access, options, out handle, out int st))
                {
                    if (st != 0) return IntPtr.Zero;
                }
                else
                {
                    string nt = path.StartsWith(@"\\?\") ? @"\??\" + path.Substring(4)
                              : path.StartsWith(@"\\") ? @"\??\UNC\" + path.Substring(2)
                              : @"\??\" + path;
                    if (nt.Length >= short.MaxValue) return IntPtr.Zero;
                    fixed (char* p = nt)
                    {
                        var us = new Native.UNICODE_STRING { Length = (ushort)(nt.Length * 2), MaximumLength = (ushort)(nt.Length * 2), Buffer = (IntPtr)p };
                        var oa = new Native.OBJECT_ATTRIBUTES { Length = sizeof(Native.OBJECT_ATTRIBUTES), ObjectName = (IntPtr)(&us), Attributes = Native.OBJ_CASE_INSENSITIVE };
                        if (Native.NtOpenFile(out handle, access, ref oa, out _, Native.FILE_SHARE_ALL, options) != 0)
                            return IntPtr.Zero;
                    }
                }
                if (!skipVolumeCheck)
                    persistentAcls = HasPersistentAcls(handle, out int qst) && qst == 0;
                return handle;
            }

            internal T ReadDescriptor<T>(string path, Func<byte[], int, T> decode, bool skipVolumeCheck = false)
            {
                // Open the link itself with READ_CONTROL. Even a cloud placeholder needs no content read.
                uint access = (uint)FileSystemRights.ReadPermissions;
                uint options = Native.FILE_OPEN_FOR_BACKUP_INTENT | Native.FILE_OPEN_REPARSE_POINT;
                if (TryOpenPathNt(path, access, options, out IntPtr ntHandle, out int ntStatus))
                {
                    if (ntStatus != 0) throw new Win32Exception(RtlNtStatusToDosError(ntStatus));
                    try { return ReadFromHandle(ntHandle, skipVolumeCheck, decode); }
                    finally { Native.NtClose(ntHandle); }
                }

                using var file = Native.CreateFileW(Duplicates.RawFiles.LongPath(path), (uint)FileSystemRights.ReadPermissions,
                    Native.FILE_SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING,
                    Native.FILE_FLAG_BACKUP_SEMANTICS | Native.FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
                if (file.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                return ReadFromHandle(file.DangerousGetHandle(), skipVolumeCheck, decode);
            }

            /// <summary>Opens a child relative to an already-open parent folder handle, avoiding full-path walks and redundant volume queries.</summary>
            internal T ReadDescriptorRelative<T>(IntPtr parentHandle, FileTree tree, int node, bool skipVolumeCheck, Func<byte[], int, T> decode)
            {
                int start = tree.NameStart[node];
                int len = tree.NameLen[node];
                int status;
                IntPtr handle;
                uint access = (uint)FileSystemRights.ReadPermissions;
                uint options = Native.FILE_OPEN_FOR_BACKUP_INTENT | Native.FILE_OPEN_REPARSE_POINT;
                if (start < 0)
                {
                    status = OpenRelative(parentHandle, tree.WideNames.Ptr + ~start, len, access, options, out handle);
                }
                else if (len <= 1024)
                {
                    char* name = stackalloc char[len];
                    Letters.Widen(tree.Names.Ptr + start, name, len);
                    status = OpenRelative(parentHandle, name, len, access, options, out handle);
                }
                else
                {
                    string text = Letters.Text(tree.Names, start, len);
                    fixed (char* name = text)
                        status = OpenRelative(parentHandle, name, len, access, options, out handle);
                }
                if (status != 0) throw new Win32Exception(RtlNtStatusToDosError(status));
                try { return ReadFromHandle(handle, skipVolumeCheck, decode); }
                finally { Native.NtClose(handle); }
            }

            static int OpenRelative(IntPtr parent, char* name, int chars, uint access, uint options, out IntPtr handle)
            {
                var us = new Native.UNICODE_STRING
                {
                    Length = (ushort)(chars * 2),
                    MaximumLength = (ushort)(chars * 2),
                    Buffer = (IntPtr)name
                };
                var oa = new Native.OBJECT_ATTRIBUTES
                {
                    Length = sizeof(Native.OBJECT_ATTRIBUTES),
                    RootDirectory = parent,
                    ObjectName = (IntPtr)(&us),
                    Attributes = Native.OBJ_CASE_INSENSITIVE
                };
                return Native.NtOpenFile(out handle, access, ref oa, out _, Native.FILE_SHARE_ALL, options);
            }

            T ReadFromHandle<T>(IntPtr file, bool skipVolumeCheck, Func<byte[], int, T> decode)
            {
                if (!skipVolumeCheck)
                {
                    // Query this handle so a mounted folder or network share is checked on the right file system.
                    // Only the flags matter when the variable-length file system name exceeds the buffer.
                    bool hasAcls = HasPersistentAcls(file, out int vst);
                    if (vst != 0) throw new Win32Exception(RtlNtStatusToDosError(vst));
                    if (!hasAcls) throw new NotSupportedException("This file system does not store Windows access rules.");
                }

                while (true)
                {
                    int status, needed;
                    fixed (byte* dp = _data)
                        status = NtQuerySecurityObject(file, OwnerAndDacl, dp, _data.Length, out needed);
                    if (status == 0) return decode(_data, needed);
                    if (status != BufferTooSmall || needed <= _data.Length) throw new Win32Exception(RtlNtStatusToDosError(status));
                    _data = new byte[needed];
                }
            }
        }

        internal FilePermissions(RawSecurityDescriptor descriptor)
        {
            _descriptor = descriptor;
            Owner = descriptor.Owner;
            InheritanceEnabled = (descriptor.ControlFlags & ControlFlags.DiscretionaryAclProtected) == 0;
            var acl = descriptor.DiscretionaryAcl;
            Entries = new Entry[acl?.Count ?? 0];
            if (acl == null) EmptyMessage = "No access list. Discretionary permissions place no restrictions on this item.";
            else if (acl.Count == 0) EmptyMessage = "Empty access list. No access is granted by this list.";
            for (int i = 0; i < Entries.Length; i++)
            {
                var ace = acl[i];
                var known = ace as KnownAce;
                var sid = known?.SecurityIdentifier;
                string type = ace.AceType switch
                {
                    AceType.AccessAllowed => "Allow",
                    AceType.AccessDenied => "Deny",
                    AceType.AccessAllowedObject => "Allow (object)",
                    AceType.AccessDeniedObject => "Deny (object)",
                    AceType.AccessAllowedCallback => "Allow (callback)",
                    AceType.AccessDeniedCallback => "Deny (callback)",
                    AceType.AccessAllowedCallbackObject => "Allow (object callback)",
                    AceType.AccessDeniedCallbackObject => "Deny (object callback)",
                    _ => ace.AceType.ToString(), // retain object-specific and callback types as such
                };
                string scope = ((ace.AceFlags & AceFlags.Inherited) != 0 ? "Inherited" : "Explicit") + " (" + AppliesTo(ace.AceFlags) + ")";
                if (ace is ObjectAce obj)
                {
                    if ((obj.ObjectAceFlags & ObjectAceFlags.ObjectAceTypePresent) != 0) scope += " (object " + obj.ObjectAceType + ")";
                    if ((obj.ObjectAceFlags & ObjectAceFlags.InheritedObjectAceTypePresent) != 0) scope += " (child object " + obj.InheritedObjectAceType + ")";
                }
                Entries[i] = new Entry(sid)
                {
                    Type = type, Scope = scope,
                    Inherited = (ace.AceFlags & AceFlags.Inherited) != 0, Qualifier = (ace as QualifiedAce)?.AceQualifier,
                    AccessMask = known?.AccessMask ?? 0,
                    Rights = known == null ? "Unrecognized access entry" : DescribeRights(known.AccessMask),
                    Mask = known == null ? null : $"Access mask 0x{known.AccessMask:X8}"
                };
            }
        }

        static string AppliesTo(AceFlags flags)
        {
            bool self = (flags & AceFlags.InheritOnly) == 0;
            string children = (flags & (AceFlags.ContainerInherit | AceFlags.ObjectInherit)) switch
            {
                AceFlags.ContainerInherit => "subfolders",
                AceFlags.ObjectInherit => "files",
                AceFlags.ContainerInherit | AceFlags.ObjectInherit => "subfolders and files",
                _ => null,
            };
            if (children == null) return self ? "this item only" : "inherit only, no child scope";
            string scope = self ? "this folder, " + children : children + " only";
            return (flags & AceFlags.NoPropagateInherit) != 0 ? scope + ", one level deep" : scope;
        }

        static string DescribeRights(int mask)
        {
            var rights = (FileSystemRights)mask;
            if (rights == FileSystemRights.FullControl) return "Full control";
            switch (rights & ~FileSystemRights.Synchronize)
            {
                case FileSystemRights.Modify: return "Modify";
                case FileSystemRights.ReadAndExecute: return "Read and execute";
                case FileSystemRights.Read: return "Read";
                case FileSystemRights.Write: return "Write";
                case FileSystemRights.Write | FileSystemRights.ReadPermissions: return "Write and read permissions";
            }
            var names = new List<string>();
            uint bits = unchecked((uint)mask);
            foreach (var (flag, name) in RightNames)
            {
                if ((bits & flag) == 0) continue;
                names.Add(name);
                bits &= ~flag;
            }
            if (bits != 0) names.Add($"0x{bits:X8}");
            return names.Count == 0 ? "No rights" : string.Join(", ", names);
        }

        // Directory and file meanings share the same bits. A single inheritable rule can apply to both.
        static readonly (uint Flag, string Name)[] RightNames =
        {
            (0x80000000, "Generic read"), (0x40000000, "Generic write"),
            (0x20000000, "Generic execute"), (0x10000000, "Generic all"),
            (1, "List folder / read data"), (2, "Create files / write data"), (4, "Create folders / append data"),
            (8, "Read extended attributes"), (16, "Write extended attributes"), (32, "Traverse folder / execute file"),
            (64, "Delete children"), (128, "Read attributes"), (256, "Write attributes"), (0x10000, "Delete"),
            (0x20000, "Read permissions"), (0x40000, "Change permissions"), (0x80000, "Take ownership"),
            (0x100000, "Synchronize"),
        };

        // Account translation can wait for a domain controller. The dialog already has the complete ACL by SID.
        internal Dictionary<SecurityIdentifier, string> ResolveAccounts()
        {
            var unique = new HashSet<SecurityIdentifier>();
            if (Owner != null) unique.Add(Owner);
            foreach (var row in Entries) if (row.Identity != null) unique.Add(row.Identity);
            return ResolveAccounts(unique, default);
        }

        internal static Dictionary<SecurityIdentifier, string> ResolveAccounts(HashSet<SecurityIdentifier> unique, System.Threading.CancellationToken token)
        {
            var result = new Dictionary<SecurityIdentifier, string>();
            var ids = new IdentityReferenceCollection(Math.Min(unique.Count, 256));
            void Translate()
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var names = ids.Translate(typeof(NTAccount), false);
                    for (int i = 0; i < ids.Count; i++)
                        if (names[i] is NTAccount name) result.Add((SecurityIdentifier)ids[i], name.Value);
                }
                catch (SystemException ex) when (ex.GetType() == typeof(SystemException) || ex is UnauthorizedAccessException || ex is SecurityException) { }
                ids.Clear();
            }
            foreach (var sid in unique) { ids.Add(sid); if (ids.Count == 256) Translate(); }
            if (ids.Count > 0) Translate();
            return result;
        }
    }
}
