using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

namespace Spacetide.Core
{
    internal sealed class PermissionReport
    {
        internal enum Scope { Selection, Children, Folders, Everything }
        internal enum Source { All, Explicit, Inherited }
        internal enum Right { Any, Read, Write, Execute, Delete, ChangePermissions, FullControl }
        internal sealed class Filter
        {
            internal string Account = "", Owner = "";
            internal TextFilter AccountFilter, OwnerFilter;
            internal Source Origin;
            internal AceQualifier? Access;
            internal Right Permission;
            internal bool ProtectedOnly, ErrorsOnly;
            internal bool HasRuleFilter => Account.Length != 0 || Origin != Source.All || Access.HasValue || Permission != Right.Any;
        }

        internal sealed class Profile
        {
            internal FilePermissions Acl;
            internal string Error;
        }
        internal struct Item { internal int Node; internal Profile Profile; }
        internal sealed class Progress { internal int Done, Total; }
        internal readonly Item[] Items;
        internal readonly FileTree Tree;
        readonly int _version;
        readonly Dictionary<SecurityIdentifier, string> _names;
        readonly Profile[] _profiles;

        internal PermissionReport(FileTree tree, int version, Item[] items, Profile[] profiles, Dictionary<SecurityIdentifier, string> names)
        {
            Tree = tree; _version = version; Items = items; _profiles = profiles; _names = names;
        }

        internal void CheckVersion()
        {
            if (Tree.Version != _version) throw new IOException("The scan changed. Refresh the permission report.");
        }
        internal string Name(SecurityIdentifier sid) => sid == null ? "" : _names.TryGetValue(sid, out var name) ? name : sid.Value;

        // One short-lived buffer per worker. Only distinct descriptors get decoded and retained, even across hard links.
        sealed unsafe class DescriptorComparer : IEqualityComparer<ArraySegment<byte>>
        {
            public static readonly DescriptorComparer Instance = new DescriptorComparer();

            public int GetHashCode(ArraySegment<byte> key)
            {
                ulong h = Duplicates.XxHash64.Hash(key.Array, key.Offset, key.Count);
                return unchecked((int)(h ^ (h >> 32)));
            }

            public bool Equals(ArraySegment<byte> a, ArraySegment<byte> b)
            {
                if (a.Count != b.Count) return false;
                return BytesEqual(a.Array, b.Array, a.Count);
            }

            internal static bool BytesEqual(byte[] a, byte[] b, int len)
            {
                if (ReferenceEquals(a, b)) return true;
                fixed (byte* pa = a, pb = b)
                {
                    int i = 0;
                    for (; i + 8 <= len; i += 8)
                        if (*(ulong*)(pa + i) != *(ulong*)(pb + i)) return false;
                    for (; i < len; i++)
                        if (pa[i] != pb[i]) return false;
                }
                return true;
            }
        }

        sealed class DescriptorPool
        {
            readonly Dictionary<ArraySegment<byte>, (byte[] Copy, Profile Profile)> _profiles =
                new Dictionary<ArraySegment<byte>, (byte[], Profile)>(DescriptorComparer.Instance);

            internal Profile Get(byte[] buffer, int length, out byte[] canonicalCopy)
            {
                var key = new ArraySegment<byte>(buffer, 0, length);
                lock (_profiles)
                {
                    if (_profiles.TryGetValue(key, out var found))
                    {
                        canonicalCopy = found.Copy;
                        return found.Profile;
                    }
                    canonicalCopy = new byte[length];
                    Buffer.BlockCopy(buffer, 0, canonicalCopy, 0, length);
                    var profile = new Profile { Acl = new FilePermissions(new RawSecurityDescriptor(canonicalCopy, 0)) };
                    _profiles.Add(new ArraySegment<byte>(canonicalCopy), (canonicalCopy, profile));
                    return profile;
                }
            }

            internal Profile[] ToArray()
            {
                var result = new Profile[_profiles.Count];
                int i = 0;
                foreach (var entry in _profiles.Values) result[i++] = entry.Profile;
                return result;
            }
        }

        // Per-worker lock-free cache: checks the previous sibling's descriptor first (usually identical), then a local
        // table referencing the pool's canonical copies, falling back to the shared lock only on unseen descriptors.
        sealed class WorkerState
        {
            public readonly FilePermissions.Reader Reader = new FilePermissions.Reader();
            public readonly Func<byte[], int, Profile> Decode;
            readonly DescriptorPool _pool;
            readonly Dictionary<ArraySegment<byte>, (byte[] Copy, Profile Profile)> _local =
                new Dictionary<ArraySegment<byte>, (byte[], Profile)>(DescriptorComparer.Instance);
            byte[] _lastBytes;
            int _lastLen;
            Profile _lastProfile;

            public WorkerState(DescriptorPool pool)
            {
                _pool = pool;
                Decode = Resolve;
            }

            Profile Resolve(byte[] buffer, int length)
            {
                if (_lastBytes != null && _lastLen == length && DescriptorComparer.BytesEqual(buffer, _lastBytes, length))
                    return _lastProfile;
                var key = new ArraySegment<byte>(buffer, 0, length);
                if (!_local.TryGetValue(key, out var hit))
                {
                    var profile = _pool.Get(buffer, length, out byte[] copy);
                    hit = (copy, profile);
                    _local.Add(new ArraySegment<byte>(copy), hit);
                }
                _lastBytes = hit.Copy;
                _lastLen = length;
                _lastProfile = hit.Profile;
                return hit.Profile;
            }
        }

        struct FolderBatch
        {
            public int Parent;
            public int Start;
            public int Count;
        }

        static IEnumerable<int> Nodes(FileTree tree, int[] selected, Scope scope, CancellationToken token)
        {
            foreach (int node in selected)
            {
                token.ThrowIfCancellationRequested();
                if (tree.Has(node, NodeFlags.Deleted | NodeFlags.Virtual)) continue;
                yield return node;
                if (scope == Scope.Selection || !tree.IsDir(node) || tree.Has(node, NodeFlags.Junction)) continue;
                var pending = new Stack<int>();
                pending.Push(node);
                while (pending.Count > 0)
                {
                    int parent = pending.Pop();
                    foreach (int child in tree.Children(parent))
                    {
                        token.ThrowIfCancellationRequested();
                        if (tree.Has(child, NodeFlags.Virtual | NodeFlags.Deleted)) continue;
                        bool dir = tree.IsDir(child);
                        if (dir || scope != Scope.Folders) yield return child;
                        if (dir && scope != Scope.Children && !tree.Has(child, NodeFlags.Junction)) pending.Push(child);
                    }
                }
            }
        }

        internal static PermissionReport Read(FileTree tree, int[] selected, Scope scope, bool resolveNames, Progress progress, CancellationToken token)
        {
            int version = tree.Version;
            if (selected.Length != 1) scope = Scope.Selection;
            var ids = Nodes(tree, selected, scope, token).ToArray();
            var items = new Item[ids.Length];
            Volatile.Write(ref progress.Total, ids.Length);
            var pool = new DescriptorPool();
            var errors = new Dictionary<string, Profile>();
            // On a local NTFS volume, NtOpenFile + NtQuerySecurityObject contends on Windows' per-volume security
            // lock above ~4 threads (4 threads ran ~1.8x faster than 16 on C:\Windows\System32). Keep 16 for network shares / sets.
            bool networkOrSet = tree.IsSet ||
                (!string.IsNullOrEmpty(tree.VolumeRoot) && (tree.VolumeRoot.StartsWith(@"\\", StringComparison.Ordinal) || Native.GetDriveTypeW(tree.VolumeRoot) == 4));
            int maxThreads = Math.Min(networkOrSet ? 16 : 4, Environment.ProcessorCount);
            var options = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = maxThreads };

            Profile RecordError(Exception ex)
            {
                lock (errors)
                {
                    if (!errors.TryGetValue(ex.Message, out var p))
                        errors.Add(ex.Message, p = new Profile { Error = ex.Message });
                    return p;
                }
            }

            if (scope == Scope.Selection || ids.Length < 16)
            {
                Parallel.For(0, ids.Length, options, () => new WorkerState(pool), (i, loop, worker) =>
                {
                    int node = ids[i];
                    Profile profile;
                    try
                    {
                        string path = tree.GetPath(node);
                        if (path.StartsWith(@"\\", StringComparison.Ordinal) && Wsl.IsBridgePath(path))
                            throw new NotSupportedException("Linux locations use Linux permissions.");
                        profile = worker.Reader.ReadDescriptor(path, worker.Decode);
                    }
                    catch (Exception ex) when (ex is Win32Exception || ex is NotSupportedException || ex is ArgumentException)
                    {
                        profile = RecordError(ex);
                    }
                    items[i] = new Item { Node = node, Profile = profile };
                    Interlocked.Increment(ref progress.Done);
                    return worker;
                }, worker => { });
            }
            else
            {
                // Verify volume ACL support once on the root; Nodes() never enters junctions, so non-reparse
                // descendants stay on the same volume and can skip redundant NtQueryVolumeInformationFile calls.
                bool rootHasAcls = false;
                bool rootIsWsl = false;
                if (selected.Length == 1 && !tree.IsSet)
                {
                    string rootPath = tree.GetPath(selected[0]);
                    if (rootPath.StartsWith(@"\\", StringComparison.Ordinal) && Wsl.IsBridgePath(rootPath))
                        rootIsWsl = true;
                    else
                    {
                        var probe = new FilePermissions.Reader();
                        IntPtr rh = probe.OpenParentForRelative(rootPath, out rootHasAcls);
                        if (rh != IntPtr.Zero) Native.NtClose(rh);
                    }
                }

                // Group contiguous siblings by parent folder (capped at 256 per batch so huge folders still fan out
                // across all workers). Open a parent handle for relative opens only when a batch has >= 6 items.
                const int MaxBatch = 256;
                var batches = new List<FolderBatch>(Math.Max(16, ids.Length / 16));
                for (int i = 0; i < ids.Length;)
                {
                    int parent = tree.Parent[ids[i]];
                    int start = i++;
                    if (parent >= 0 && !(tree.IsSet && parent == tree.Root))
                    {
                        while (i < ids.Length && i - start < MaxBatch && tree.Parent[ids[i]] == parent) i++;
                    }
                    batches.Add(new FolderBatch { Parent = parent, Start = start, Count = i - start });
                }

                Parallel.For(0, batches.Count, options, () => new WorkerState(pool), (bIndex, loop, worker) =>
                {
                    var batch = batches[bIndex];
                    int end = batch.Start + batch.Count;
                    IntPtr parentHandle = IntPtr.Zero;
                    bool persistentAcls = rootHasAcls;
                    bool parentIsWsl = rootIsWsl;

                    if (!parentIsWsl && batch.Count >= 6 && batch.Parent >= 0 && !(tree.IsSet && batch.Parent == tree.Root))
                    {
                        string parentPath = tree.GetPath(batch.Parent);
                        if (parentPath.StartsWith(@"\\", StringComparison.Ordinal) && Wsl.IsBridgePath(parentPath))
                            parentIsWsl = true;
                        else
                            parentHandle = worker.Reader.OpenParentForRelative(parentPath, out persistentAcls, skipVolumeCheck: rootHasAcls);
                    }

                    int pendingDone = 0;
                    try
                    {
                        for (int i = batch.Start; i < end; i++)
                        {
                            if ((i & 31) == 0) token.ThrowIfCancellationRequested();
                            int node = ids[i];
                            Profile profile;
                            try
                            {
                                if (parentIsWsl)
                                    throw new NotSupportedException("Linux locations use Linux permissions.");
                                bool skipVol = persistentAcls && !tree.Has(node, NodeFlags.Reparse | NodeFlags.Junction);
                                if (parentHandle != IntPtr.Zero)
                                    profile = worker.Reader.ReadDescriptorRelative(parentHandle, tree, node, skipVol, worker.Decode);
                                else
                                {
                                    string path = tree.GetPath(node);
                                    if (!rootHasAcls && path.StartsWith(@"\\", StringComparison.Ordinal) && Wsl.IsBridgePath(path))
                                        throw new NotSupportedException("Linux locations use Linux permissions.");
                                    profile = worker.Reader.ReadDescriptor(path, worker.Decode, skipVol);
                                }
                            }
                            catch (Exception ex) when (ex is Win32Exception || ex is NotSupportedException || ex is ArgumentException)
                            {
                                profile = RecordError(ex);
                            }
                            items[i] = new Item { Node = node, Profile = profile };
                            if (++pendingDone == 32)
                            {
                                Interlocked.Add(ref progress.Done, pendingDone);
                                pendingDone = 0;
                            }
                        }
                    }
                    finally
                    {
                        if (pendingDone > 0) Interlocked.Add(ref progress.Done, pendingDone);
                        if (parentHandle != IntPtr.Zero) Native.NtClose(parentHandle);
                    }
                    return worker;
                }, worker => { });
            }

            var result = new PermissionReport(tree, version, items, pool.ToArray(), new Dictionary<SecurityIdentifier, string>());
            result.CheckVersion();
            return resolveNames ? result.WithAccountNames(token) : result;
        }

        internal PermissionReport WithAccountNames(CancellationToken token)
        {
            var unique = new HashSet<SecurityIdentifier>();
            foreach (var profile in _profiles)
            {
                token.ThrowIfCancellationRequested();
                if (profile.Acl.Owner != null) unique.Add(profile.Acl.Owner);
                foreach (var e in profile.Acl.Entries) if (e.Identity != null) unique.Add(e.Identity);
            }
            var names = FilePermissions.ResolveAccounts(unique, token);
            return names.Count == 0 ? this : new PermissionReport(Tree, _version, Items, _profiles, names);
        }

        // These are rights in a rule. Membership in groups, share permissions, and conditional ACEs affect effective access.
        static bool HasRight(int mask, Right right)
        {
            uint bits = unchecked((uint)mask);
            if (right == Right.Any || (bits & 0x10000000) != 0) return true;
            switch (right)
            {
                case Right.Read: return (bits & 0x80000001) != 0;
                case Right.Write: return (bits & 0x40000006) != 0;
                case Right.Execute: return (bits & 0x20000020) != 0;
                case Right.Delete: return (bits & 0x10000) != 0;
                case Right.ChangePermissions: return (bits & 0x40000) != 0;
                default: return (bits & (uint)FileSystemRights.FullControl) == (uint)FileSystemRights.FullControl;
            }
        }
        bool HasName(SecurityIdentifier sid, string query, TextFilter filter) => query.Length == 0 || sid != null &&
            (filter.Matches(sid.Value) || filter.Matches(Name(sid)));

        internal bool Matches(FilePermissions.Entry e, Filter f) =>
            (f.Origin == Source.All || (f.Origin == Source.Inherited) == e.Inherited) &&
            (!f.Access.HasValue || f.Access == e.Qualifier) && HasRight(e.AccessMask, f.Permission) && HasName(e.Identity, f.Account, f.AccountFilter ??= new TextFilter(f.Account, false));

        internal sealed class Summary
        {
            internal string Owner, Own, Inherited, State;
            internal int ExplicitCount, InheritedCount, DeniedCount;
        }
        internal sealed class MatchesView
        {
            internal readonly List<int> Rows = new List<int>();
            internal readonly Dictionary<Profile, Summary> Summaries = new Dictionary<Profile, Summary>();
            internal readonly Filter Filter;
            internal MatchesView(Filter filter) { Filter = filter; }
        }

        Summary Describe(Profile p, Filter filter)
        {
            var acl = p.Acl;
            if (acl == null) return filter.HasRuleFilter || filter.ProtectedOnly || filter.Owner.Length > 0 ? null : new Summary { State = p.Error };
            if (filter.ErrorsOnly || (filter.ProtectedOnly && acl.InheritanceEnabled) || !HasName(acl.Owner, filter.Owner, filter.OwnerFilter ??= new TextFilter(filter.Owner, false))) return null;
            var own = new Dictionary<(SecurityIdentifier Sid, string Type), int>();
            var inherited = new Dictionary<(SecurityIdentifier Sid, string Type), int>();
            int explicitCount = 0, inheritedCount = 0, deniedCount = 0;
            foreach (var entry in acl.Entries)
            {
                if (!Matches(entry, filter)) continue;
                if (entry.Inherited) inheritedCount++; else explicitCount++;
                if (entry.IsDenial) deniedCount++;
                var groups = entry.Inherited ? inherited : own;
                var key = (entry.Identity, entry.Type);
                groups.TryGetValue(key, out int prior);
                groups[key] = prior | entry.AccessMask;
            }
            if (filter.HasRuleFilter && own.Count == 0 && inherited.Count == 0) return null;
            string Compact(Dictionary<(SecurityIdentifier Sid, string Type), int> groups) => string.Join("; ", groups.Select(pair =>
            {
                int mask = pair.Value;
                string bits = (HasRight(mask, Right.Read) ? "R" : "") + (HasRight(mask, Right.Write) ? "W" : "") +
                    (HasRight(mask, Right.Execute) ? "X" : "");
                return pair.Key.Type + " " + (bits.Length == 0 ? "special" : bits) + " (" + Name(pair.Key.Sid) + ")";
            }));
            return new Summary { Owner = Name(acl.Owner), Own = Compact(own), Inherited = Compact(inherited),
                State = acl.EmptyMessage ?? (acl.InheritanceEnabled ? "Enabled" : "Disabled"),
                ExplicitCount = explicitCount, InheritedCount = inheritedCount, DeniedCount = deniedCount };
        }

        internal MatchesView Find(Filter filter, CancellationToken token)
        {
            CheckVersion();
            var result = new MatchesView(filter);
            var rules = IgnoredPaths.Current;
            if (rules.Hides(Tree.RootPath)) return result;
            var visible = rules.Active ? rules.Apply(Tree) : Tree;
            for (int i = 0; i < Items.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                if (rules.Active && !visible.Has(Items[i].Node, NodeFlags.Exists)) continue;
                var p = Items[i].Profile;
                if (!result.Summaries.TryGetValue(p, out var summary))
                    result.Summaries.Add(p, summary = Describe(p, filter));
                if (summary != null) result.Rows.Add(i);
            }
            return result;
        }
    }
}
