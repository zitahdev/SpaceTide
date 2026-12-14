using System;
using System.Collections.Generic;

namespace Spacetide.Core.Rename
{
    /// <summary>
    /// Names as Windows compares them - the same in any case of the letters - for the sets and tables of the Rename
    /// page (and, letter by letter, for Search).  The same answers as <see cref="StringComparer.OrdinalIgnoreCase"/>,
    /// several times as fast.
    /// </summary>
    sealed class NameComparer : IEqualityComparer<string>
    {
        public static readonly NameComparer Instance = new NameComparer();

        /// <summary>A letter as it compares: in upper case.  English letters, digits and signs - nearly all of any
        /// name - without a call into .NET's tables.</summary>
        internal static char Fold(char c) => c < 128 ? ((uint)(c - 'a') <= 25 ? (char)(c - 32) : c) : char.ToUpperInvariant(c);

        public bool Equals(string a, string b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i] && Fold(a[i]) != Fold(b[i])) return false;
            return true;
        }

        public int GetHashCode(string s) => Hash(s);

        const uint HashSeed = 2166136261;
        static uint AddChar(uint hash, char c) => (hash ^ Fold(c)) * 16777619;

        public static int Hash(string s)
        {
            uint h = HashSeed;
            for (int i = 0; i < s.Length; i++) h = AddChar(h, s[i]);
            return (int)h;
        }

        internal static uint Hash<T>(T s, int start, int length) where T : struct, ILetters
        {
            uint h = HashSeed;
            int end = start + length;
            for (int i = start; i < end; i++) h = AddChar(h, s[i]);
            return h;
        }
    }

    /// <summary>
    /// A name with its hash worked out.  A plan asks of every new name whether it is taken in three or four tables;
    /// with the hash carried along, the name is gone through once, not once per table - and the names the files have
    /// now keep theirs from one plan to the next (<see cref="RenameList.Hashes"/>).
    /// </summary>
    struct NameKey
    {
        public readonly string Name;
        public readonly int Hash;

        public NameKey(string name, int hash)
        {
            Name = name;
            Hash = hash;
        }

        public NameKey(string name) : this(name, NameComparer.Hash(name)) { }
    }

    sealed class NameKeys : IEqualityComparer<NameKey>
    {
        public static readonly NameKeys Instance = new NameKeys();
        public bool Equals(NameKey a, NameKey b) => a.Hash == b.Hash && NameComparer.Instance.Equals(a.Name, b.Name);
        public int GetHashCode(NameKey k) => k.Hash;
    }

    /// <summary>Names that are taken in a folder, in any case of the letters.</summary>
    public sealed class NameSet
    {
        public static readonly NameSet None = new NameSet(0);

        readonly HashSet<NameKey> _names;

        internal NameSet(int capacity)
        {
            _names = new HashSet<NameKey>(NameKeys.Instance);
        }

        NameSet(HashSet<NameKey> names)
        {
            _names = names;
        }

        public int Count => _names.Count;
        public bool Contains(string name) => _names.Contains(new NameKey(name));
        internal bool Contains(NameKey name) => _names.Contains(name);
        internal void Add(string name) => _names.Add(new NameKey(name));

        /// <summary>A set of its own with the same names, to add to.</summary>
        internal NameSet Copy() => new NameSet(new HashSet<NameKey>(_names, NameKeys.Instance));

#if TESTS   // the developer copy only: tests and checks use it
        public bool SetEquals(IEnumerable<string> names)
        {
            int n = 0;
            foreach (string name in names)
            {
                if (!Contains(name)) return false;
                n++;
            }
            return n == _names.Count;
        }
#endif
    }
}
