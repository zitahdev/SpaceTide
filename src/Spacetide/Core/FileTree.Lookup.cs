using System.Collections.Generic;
using Spacetide.Core.Rename;

namespace Spacetide.Core
{
    public sealed partial class FileTree
    {
        sealed class FolderLookup
        {
            internal long Examined;
            volatile int[] _slots;

            internal int Find(FileTree tree, string name, int start, int count)
            {
                var slots = _slots;
                if (slots == null)
                    lock (this) slots = _slots ?? (_slots = Build(tree, start, count));
                int at = (int)((uint)NameComparer.Hash(name) % (uint)slots.Length);
                while (slots[at] != 0)
                {
                    int id = slots[at] - 1;
                    if (tree.NameEquals(id, name)) return id;
                    if (++at == slots.Length) at = 0;
                }
                return -1;
            }

            static int[] Build(FileTree tree, int start, int count)
            {
                var slots = new int[count + count / 2 + 1];
                // Insert in display order so case-equivalent names resolve to the same first child as a linear walk.
                for (int i = 0; i < count; i++)
                {
                    int id = tree.ChildList[start + i];
                    int from = tree.NameStart[id];
                    uint hash = from >= 0 ? NameComparer.Hash(new ByteLetters(tree.Names), from, tree.NameLen[id])
                        : NameComparer.Hash(new CharLetters(tree.WideNames), ~from, tree.NameLen[id]);
                    int at = (int)(hash % (uint)slots.Length);
                    while (slots[at] != 0)
                        if (++at == slots.Length) at = 0;
                    slots[at] = id + 1;
                }
                return slots;
            }
        }

        readonly Dictionary<int, FolderLookup> _folderLookups = new Dictionary<int, FolderLookup>();
        int _lookupVersion = -1;

        // Explore, Search and folder pickers resolve paths against the same size-ordered children.
        // Pay for an index only after repeated lookups have actually walked the equivalent of two full lists.
        FolderLookup LookupFor(int dir)
        {
            lock (_folderLookups)
            {
                if (_lookupVersion != Version)
                {
                    _folderLookups.Clear();
                    _lookupVersion = Version;
                }
                if (!_folderLookups.TryGetValue(dir, out var lookup))
                    _folderLookups[dir] = lookup = new FolderLookup();
                return lookup;
            }
        }
    }
}
