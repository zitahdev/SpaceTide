using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Spacetide.Core
{
    /// <summary>
    /// Zero-allocation bytecode matcher for common regular expressions over ASCII filenames in the one-byte name pool.
    /// Guarantees identical leftmost-first match position and length to .NET <see cref="Regex"/> on ASCII names without
    /// line feeds; any non-ASCII name, line feed, unsupported construct or deep backtrack falls back to .NET.
    /// </summary>
    internal sealed unsafe class FastRegex
    {
        enum OpKind : byte
        {
            Match,          // accept current position
            Start,          // ^ / \A
            End,            // $ / \Z / \z
            WordBoundary,   // \b (Arg == 1) or \B (Arg == 0)
            Byte,           // single ASCII byte (Arg = byte, Arg2 = alt case or same)
            Literal,        // slice of _literals[Arg .. Arg + Arg2)
            Any,            // . (any ASCII byte except \n, already excluded by CanRead)
            Mask,           // 128-bit ASCII class _masks[Arg]
            Repeat,         // single-atom quantifier: AtomKind in Sub, Arg = byte/maskIdx, Min, Max, Lazy
            Split,          // push (Arg2, pos) and continue at Arg (leftmost-first)
            Jump,           // pc = Arg
        }

        enum AtomKind : byte { Any, Byte, Mask }

        struct Op
        {
            public OpKind Kind;
            public AtomKind Sub;
            public byte Lazy;
            public int Arg;
            public int Arg2;
            public int Min;
            public int Max;
        }

        struct BitMask
        {
            public ulong Lo; // bytes 0..63
            public ulong Hi; // bytes 64..127

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public bool Has(int b) => (b < 64 ? ((Lo >> b) & 1UL) : ((Hi >> (b - 64)) & 1UL)) != 0;

            public void Set(int b)
            {
                if (b < 64) Lo |= 1UL << b;
                else Hi |= 1UL << (b - 64);
            }

            public void SetFolded(int b, bool ignoreCase)
            {
                Set(b);
                if (!ignoreCase) return;
                if ((uint)(b - 'a') <= 25) Set(b - 32);
                else if ((uint)(b - 'A') <= 25) Set(b + 32);
            }

            public BitMask Invert() => new BitMask { Lo = ~Lo, Hi = ~Hi };
            public static BitMask Union(BitMask a, BitMask b) => new BitMask { Lo = a.Lo | b.Lo, Hi = a.Hi | b.Hi };
            public bool IsAll => Lo == ulong.MaxValue && Hi == ulong.MaxValue;
        }

        static readonly BitMask MaskDigit = MakeMask(c => c >= '0' && c <= '9');
        static readonly BitMask MaskWord = MakeMask(c => (c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '_');
        static readonly BitMask MaskSpace = MakeMask(c => c == ' ' || c == '\t' || c == '\r' || c == '\n' || c == '\f' || c == '\v');
        static readonly BitMask MaskAny = new BitMask { Lo = ulong.MaxValue, Hi = ulong.MaxValue };

        static BitMask MakeMask(Func<int, bool> pred)
        {
            var m = new BitMask();
            for (int c = 0; c < 128; c++)
                if (pred(c)) m.Set(c);
            return m;
        }

        readonly Op[] _ops;
        readonly byte[] _literals;
        readonly BitMask[] _masks;
        readonly bool _ignoreCase;
        readonly int _minLen;
        readonly bool _startAnchored;
        readonly bool _endAnchored;
        readonly BitMask _startMask;
        readonly bool _hasStartMask;
        // Literal prefix at offset 0 of a match (folded uppercase when _ignoreCase)
        readonly byte[] _prefix;
        // A fixed-offset required literal byte (e.g. '-' at offset 4 for \d{4}-\d{2})
        readonly int _anchorOffset;
        readonly byte _anchorLo, _anchorHi;
        // Exact suffix-only pattern (e.g. \.mp4$)
        readonly byte[] _exactSuffix;
        // Required end-anchored suffix alternatives (e.g. .dll / .exe or .jpg / .jpeg / .heic)
        readonly byte[][] _endSuffixes;
        readonly BitMask _endLastByteMask;
        readonly int _minEndSuffixLen;

        FastRegex(Op[] ops, byte[] literals, BitMask[] masks, bool ignoreCase, int minLen, bool startAnchored, bool endAnchored,
            BitMask startMask, bool hasStartMask, byte[] prefix, int anchorOffset, byte anchorLo, byte anchorHi,
            byte[] exactSuffix, byte[][] endSuffixes, BitMask endLastByteMask, int minEndSuffixLen)
        {
            _ops = ops;
            _literals = literals;
            _masks = masks;
            _ignoreCase = ignoreCase;
            _minLen = minLen;
            _startAnchored = startAnchored;
            _endAnchored = endAnchored;
            _startMask = startMask;
            _hasStartMask = hasStartMask;
            _prefix = prefix;
            _anchorOffset = anchorOffset;
            _anchorLo = anchorLo;
            _anchorHi = anchorHi;
            _exactSuffix = exactSuffix;
            _endSuffixes = endSuffixes;
            _endLastByteMask = endLastByteMask;
            _minEndSuffixLen = minEndSuffixLen;
        }

        /// <summary>Compiles <paramref name="regex"/> if it uses the supported ASCII subset; null otherwise.</summary>
        internal static FastRegex Create(Regex regex)
        {
            if (regex == null) return null;
            if ((regex.Options & ~(RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled)) != 0)
                return null;
            bool ignoreCase = (regex.Options & RegexOptions.IgnoreCase) != 0;
            if (ignoreCase && (regex.Options & RegexOptions.CultureInvariant) == 0) return null;
            string pattern = regex.ToString();
            if (pattern.Length == 0 || pattern.Length > 512) return null;
            for (int i = 0; i < pattern.Length; i++)
                if (pattern[i] >= 128) return null;
            var compiler = new Compiler(pattern, ignoreCase);
            return compiler.Compile();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool CanRead(byte[] names, int start, int length)
        {
            if (length > 512) return false;
            fixed (byte* p0 = names)
                return CanRead(p0 + start, length);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static bool CanRead(NativeArray<byte> names, int start, int length)
        {
            if (length > 512) return false;
            bool ok = CanRead(names.Ptr + start, length);
            GC.KeepAlive(names);
            return ok;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool CanRead(byte* p, int length)
        {
            int i = 0;
            for (; i + 8 <= length; i += 8)
            {
                ulong v = *(ulong*)(p + i);
                if ((v & 0x8080808080808080UL) != 0) return false;
                ulong x = v ^ 0x0A0A0A0A0A0A0A0AUL;
                if (((x - 0x0101010101010101UL) & ~x & 0x8080808080808080UL) != 0) return false;
            }
            for (; i < length; i++)
            {
                byte b = p[i];
                if (b >= 128 || b == (byte)'\n') return false;
            }
            return true;
        }

        /// <summary>
        /// Evaluates this pattern against <paramref name="names"/>[<paramref name="start"/> .. <paramref name="start"/>+<paramref name="length"/>).
        /// Returns true if handled (<paramref name="at"/> >= 0 on match, -1 on miss); false if the caller must fall back to .NET Regex.
        /// </summary>
        internal bool TryMatch(byte[] names, int start, int length, out int at, out int matchLength)
        {
            at = -1;
            matchLength = 0;
            if (length < _minLen) return true;
            if (length > 512) return false;
            fixed (byte* p0 = names)
                return TryMatchCore(p0 + start, start, length, out at, out matchLength);
        }

        internal bool TryMatch(NativeArray<byte> names, int start, int length, out int at, out int matchLength)
        {
            at = -1;
            matchLength = 0;
            if (length < _minLen) return true;
            if (length > 512) return false;
            bool res = TryMatchCore(names.Ptr + start, start, length, out at, out matchLength);
            GC.KeepAlive(names);
            return res;
        }

        bool TryMatchCore(byte* p, int start, int length, out int at, out int matchLength)
        {
            at = -1;
            matchLength = 0;
            {
                byte lastByte = length > 0 ? p[length - 1] : (byte)0;

                // Fast path 1: pure end-anchored literal (e.g. \.mp4$). No Latin-1 byte >= 128 folds to ASCII under
                // CultureInvariant | IgnoreCase, so a mismatch when not ending in '\n' is guaranteed to miss in .NET too.
                if (_exactSuffix != null)
                {
                    if (lastByte != (byte)'\n')
                    {
                        int slen = _exactSuffix.Length;
                        if (!MatchesFolded(p + length - slen, _exactSuffix, _ignoreCase)) return true;
                        if (!CanRead(p, length)) return false;
                        at = start + length - slen;
                        matchLength = slen;
                        return true;
                    }
                    return false;
                }

                // Fast path 2: end-anchored suffix alternation prefilter (e.g. \.(dll|exe)$ or \.(jpe?g|heic)$)
                if (_endSuffixes != null && lastByte != (byte)'\n')
                {
                    if (length < _minEndSuffixLen || lastByte >= 128 || !_endLastByteMask.Has(lastByte))
                    {
                        if (lastByte < 128) return true;
                        // A non-ASCII last byte cannot match any ASCII suffix byte.
                        return true;
                    }
                    bool suffixOk = false;
                    var suffixes = _endSuffixes;
                    for (int s = 0; s < suffixes.Length; s++)
                    {
                        var suf = suffixes[s];
                        if (length >= suf.Length && MatchesFolded(p + length - suf.Length, suf, _ignoreCase))
                        {
                            suffixOk = true;
                            break;
                        }
                    }
                    if (!suffixOk) return true;
                }

                if (!CanRead(p, length)) return false;

                if (_startAnchored)
                {
                    if (_prefix != null && !MatchesFolded(p, _prefix, _ignoreCase)) return true;
                    if (_hasStartMask && !_startMask.Has(p[0])) return true;
                    int status = RunAt(p, length, 0, out int endPos);
                    if (status < 0) return false;
                    if (status > 0) { at = start; matchLength = endPos; }
                    return true;
                }

                int maxStart = length - _minLen;

                // Fast path 3: fixed-offset required literal byte (e.g. '-' at offset 4 for \d{4}-\d{2})
                if (_anchorOffset >= 0)
                {
                    int off = _anchorOffset;
                    byte lo = _anchorLo, hi = _anchorHi;
                    int limit = maxStart + off;
                    for (int k = off; k <= limit; k++)
                    {
                        byte b = p[k];
                        if (b != lo && b != hi) continue;
                        int pos = k - off;
                        if (_hasStartMask && !_startMask.Has(p[pos])) continue;
                        int status = RunAt(p, length, pos, out int endPos);
                        if (status < 0) return false;
                        if (status > 0) { at = start + pos; matchLength = endPos - pos; return true; }
                    }
                    return true;
                }

                // Fast path 4: literal prefix scan
                if (_prefix != null)
                {
                    byte first = _prefix[0];
                    byte alt = _ignoreCase && (uint)(first - 'A') <= 25 ? (byte)(first + 32) : first;
                    for (int pos = 0; pos <= maxStart; pos++)
                    {
                        byte b = p[pos];
                        if (b != first && b != alt) continue;
                        if (!MatchesFolded(p + pos, _prefix, _ignoreCase)) continue;
                        int status = RunAt(p, length, pos, out int endPos);
                        if (status < 0) return false;
                        if (status > 0) { at = start + pos; matchLength = endPos - pos; return true; }
                    }
                    return true;
                }

                // General scan with optional StartMask skip
                for (int pos = 0; pos <= maxStart; pos++)
                {
                    if (_hasStartMask && !_startMask.Has(p[pos])) continue;
                    int status = RunAt(p, length, pos, out int endPos);
                    if (status < 0) return false;
                    if (status > 0) { at = start + pos; matchLength = endPos - pos; return true; }
                }
                return true;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool MatchesFolded(byte* p, byte[] upper, bool ignoreCase)
        {
            int n = upper.Length;
            if (!ignoreCase)
            {
                for (int i = 0; i < n; i++)
                    if (p[i] != upper[i]) return false;
                return true;
            }
            for (int i = 0; i < n; i++)
            {
                byte b = p[i];
                if ((uint)(b - 'a') <= 25) b = (byte)(b - 32);
                if (b != upper[i]) return false;
            }
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        bool MatchAtom(AtomKind kind, int arg, int arg2, byte b)
        {
            switch (kind)
            {
                case AtomKind.Any: return true;
                case AtomKind.Byte: return b == arg || b == arg2;
                default: return _masks[arg].Has(b);
            }
        }

        struct Frame
        {
            public int Pc;
            public int Pos;
        }

        // Returns 1 on match (endPos set), 0 on no match, -1 if step/stack budget exceeded (caller falls back to .NET).
        int RunAt(byte* p, int len, int pos, out int endPos)
        {
            endPos = 0;
            var ops = _ops;
            var lits = _literals;
            var masks = _masks;
            bool ignoreCase = _ignoreCase;
            const int MaxStack = 64;
            const int MaxSteps = 2048;
            Frame* stack = stackalloc Frame[MaxStack];
            int sp = 0, pc = 0, steps = 0;

            while (true)
            {
                if (++steps > MaxSteps) return -1;
                ref readonly Op op = ref ops[pc];
                switch (op.Kind)
                {
                    case OpKind.Match:
                        endPos = pos;
                        return 1;

                    case OpKind.Start:
                        if (pos != 0) goto Backtrack;
                        pc++;
                        continue;

                    case OpKind.End:
                        if (pos != len) goto Backtrack;
                        pc++;
                        continue;

                    case OpKind.WordBoundary:
                    {
                        bool left = pos > 0 && MaskWord.Has(p[pos - 1]);
                        bool right = pos < len && MaskWord.Has(p[pos]);
                        if ((left != right) != (op.Arg != 0)) goto Backtrack;
                        pc++;
                        continue;
                    }

                    case OpKind.Any:
                        if (pos >= len) goto Backtrack;
                        pos++;
                        pc++;
                        continue;

                    case OpKind.Byte:
                        if (pos >= len) goto Backtrack;
                        {
                            byte b = p[pos];
                            if (b != op.Arg && b != op.Arg2) goto Backtrack;
                        }
                        pos++;
                        pc++;
                        continue;

                    case OpKind.Literal:
                    {
                        int n = op.Arg2;
                        if (pos + n > len) goto Backtrack;
                        int ofs = op.Arg;
                        if (!ignoreCase)
                        {
                            for (int i = 0; i < n; i++)
                                if (p[pos + i] != lits[ofs + i]) goto Backtrack;
                        }
                        else
                        {
                            for (int i = 0; i < n; i++)
                            {
                                byte b = p[pos + i];
                                if ((uint)(b - 'a') <= 25) b = (byte)(b - 32);
                                if (b != lits[ofs + i]) goto Backtrack;
                            }
                        }
                        pos += n;
                        pc++;
                        continue;
                    }

                    case OpKind.Mask:
                        if (pos >= len || !masks[op.Arg].Has(p[pos])) goto Backtrack;
                        pos++;
                        pc++;
                        continue;

                    case OpKind.Repeat:
                    {
                        int min = op.Min, max = op.Max;
                        int avail = len - pos;
                        if (avail < min) goto Backtrack;
                        int cap = max < avail ? max : avail;
                        int matched = 0;
                        if (op.Sub == AtomKind.Any)
                        {
                            matched = cap;
                        }
                        else if (op.Sub == AtomKind.Byte)
                        {
                            int a1 = op.Arg, a2 = op.Arg2;
                            while (matched < cap)
                            {
                                byte b = p[pos + matched];
                                if (b != a1 && b != a2) break;
                                matched++;
                            }
                        }
                        else
                        {
                            BitMask m = masks[op.Arg];
                            while (matched < cap && m.Has(p[pos + matched])) matched++;
                        }
                        if (matched < min) goto Backtrack;
                        int nextPc = pc + 1;
                        if (matched == min)
                        {
                            pos += min;
                            pc = nextPc;
                            continue;
                        }
                        // Deterministic fast path: if the next op is End ($), only matched == avail can match.
                        if (ops[nextPc].Kind == OpKind.End)
                        {
                            if (pos + matched != len) goto Backtrack;
                            pos = len;
                            pc = nextPc;
                            continue;
                        }
                        if (op.Lazy == 0)
                        {
                            // Greedy: push shorter lengths on stack in increasing order so stack pops longest-1 first.
                            int count = matched - min;
                            if (sp + count > MaxStack) return -1;
                            for (int k = min; k < matched; k++)
                                stack[sp++] = new Frame { Pc = nextPc, Pos = pos + k };
                            pos += matched;
                            pc = nextPc;
                            continue;
                        }
                        else
                        {
                            // Lazy: try min first, push longer lengths in decreasing order so min+1 is popped next.
                            int count = matched - min;
                            if (sp + count > MaxStack) return -1;
                            for (int k = matched; k > min; k--)
                                stack[sp++] = new Frame { Pc = nextPc, Pos = pos + k };
                            pos += min;
                            pc = nextPc;
                            continue;
                        }
                    }

                    case OpKind.Split:
                        if (sp >= MaxStack) return -1;
                        stack[sp++] = new Frame { Pc = op.Arg2, Pos = pos };
                        pc = op.Arg;
                        continue;

                    case OpKind.Jump:
                        pc = op.Arg;
                        continue;
                }

            Backtrack:
                if (sp == 0) return 0;
                Frame f = stack[--sp];
                pc = f.Pc;
                pos = f.Pos;
            }
        }

        // ------------------------------------------------------------------ parser / compiler

        sealed class Compiler
        {
            readonly string _pat;
            readonly bool _ignoreCase;
            int _pos;
            readonly List<Op> _ops = new List<Op>();
            readonly List<byte> _lits = new List<byte>();
            readonly List<BitMask> _masks = new List<BitMask>();
            bool _failed;

            public Compiler(string pattern, bool ignoreCase)
            {
                _pat = pattern;
                _ignoreCase = ignoreCase;
            }

            // AST for clean analysis (min length, anchors, prefix, suffixes, fixed-offset anchor)
            abstract class Node { public abstract int MinLen { get; } public abstract bool Nullable { get; } }
            sealed class EmptyNode : Node { public override int MinLen => 0; public override bool Nullable => true; }
            sealed class AnchorNode : Node { public OpKind Kind; public int Arg; public override int MinLen => 0; public override bool Nullable => true; }
            sealed class AtomNode : Node
            {
                public AtomKind Kind;
                public byte ByteVal;
                public BitMask Mask;
                public override int MinLen => 1;
                public override bool Nullable => false;
            }
            sealed class RepeatNode : Node
            {
                public Node Inner;
                public int Min, Max;
                public bool Lazy;
                public override int MinLen => Min == 0 ? 0 : (int)Math.Min(1024, (long)Min * Inner.MinLen);
                public override bool Nullable => Min == 0 || Inner.Nullable;
            }
            sealed class SeqNode : Node
            {
                public List<Node> Items = new List<Node>();
                public override int MinLen
                {
                    get
                    {
                        int sum = 0;
                        foreach (var it in Items) sum = Math.Min(1024, sum + it.MinLen);
                        return sum;
                    }
                }
                public override bool Nullable
                {
                    get
                    {
                        foreach (var it in Items) if (!it.Nullable) return false;
                        return true;
                    }
                }
            }
            sealed class AltNode : Node
            {
                public List<Node> Branches = new List<Node>();
                public override int MinLen
                {
                    get
                    {
                        int best = int.MaxValue;
                        foreach (var b in Branches) best = Math.Min(best, b.MinLen);
                        return best == int.MaxValue ? 0 : best;
                    }
                }
                public override bool Nullable
                {
                    get
                    {
                        foreach (var b in Branches) if (b.Nullable) return true;
                        return false;
                    }
                }
            }

            public FastRegex Compile()
            {
                Node root = ParseAlt();
                if (_failed || _pos != _pat.Length) return null;

                Emit(root);
                if (_failed) return null;
                _ops.Add(new Op { Kind = OpKind.Match });

                int minLen = root.MinLen;
                bool startAnchored = IsStartAnchored(root);
                bool endAnchored = IsEndAnchored(root);

                bool hasStartMask = TryFirstMask(root, out BitMask startMask) && !startMask.IsAll;
                byte[] prefix = ExtractPrefix(root);
                byte[] exactSuffix = TryExactSuffix(root);
                byte[][] endSuffixes = null;
                var endLastMask = new BitMask();
                int minEndSuffixLen = 0;
                if (exactSuffix == null && endAnchored)
                {
                    var sufs = ExtractEndSuffixes(root);
                    if (sufs != null && sufs.Count > 0 && sufs.Count <= 8)
                    {
                        minEndSuffixLen = int.MaxValue;
                        foreach (var s in sufs)
                        {
                            if (s.Length == 0) { sufs = null; break; }
                            minEndSuffixLen = Math.Min(minEndSuffixLen, s.Length);
                            endLastMask.SetFolded(s[s.Length - 1], _ignoreCase);
                        }
                        if (sufs != null) endSuffixes = sufs.ToArray();
                    }
                }

                int anchorOffset = -1;
                byte anchorLo = 0, anchorHi = 0;
                if (!startAnchored && exactSuffix == null && prefix == null)
                    FindFixedAnchor(root, out anchorOffset, out anchorLo, out anchorHi);

                return new FastRegex(
                    _ops.ToArray(), _lits.ToArray(), _masks.ToArray(), _ignoreCase, minLen,
                    startAnchored, endAnchored, startMask, hasStartMask, prefix,
                    anchorOffset, anchorLo, anchorHi, exactSuffix, endSuffixes, endLastMask, minEndSuffixLen);
            }

            Node ParseAlt()
            {
                var first = ParseSeq();
                if (_failed) return null;
                if (_pos >= _pat.Length || _pat[_pos] != '|') return first;
                var alt = new AltNode();
                alt.Branches.Add(first);
                while (_pos < _pat.Length && _pat[_pos] == '|')
                {
                    _pos++;
                    var next = ParseSeq();
                    if (_failed) return null;
                    alt.Branches.Add(next);
                }
                return alt;
            }

            Node ParseSeq()
            {
                var seq = new SeqNode();
                while (_pos < _pat.Length && !_failed)
                {
                    char c = _pat[_pos];
                    if (c == '|' || c == ')') break;
                    var atom = ParseAtom();
                    if (_failed) return null;
                    atom = ParseQuantifier(atom);
                    if (_failed) return null;
                    seq.Items.Add(atom);
                }
                if (seq.Items.Count == 0) return new EmptyNode();
                if (seq.Items.Count == 1) return seq.Items[0];
                return seq;
            }

            Node ParseAtom()
            {
                char c = _pat[_pos++];
                switch (c)
                {
                    case '^': return new AnchorNode { Kind = OpKind.Start };
                    case '$': return new AnchorNode { Kind = OpKind.End };
                    case '.': return new AtomNode { Kind = AtomKind.Any };
                    case '(':
                        if (_pos < _pat.Length && _pat[_pos] == '?')
                        {
                            if (_pos + 1 < _pat.Length && _pat[_pos + 1] == ':')
                                _pos += 2;
                            else if (_pos + 1 < _pat.Length && _pat[_pos + 1] == '<')
                            {
                                // Named capture (?<name>...), NOT lookbehind (?<= or (?<!)
                                int nameStart = _pos + 2;
                                if (nameStart >= _pat.Length || _pat[nameStart] == '=' || _pat[nameStart] == '!') { _failed = true; return null; }
                                int close = _pat.IndexOf('>', nameStart);
                                if (close < 0 || _pat.IndexOf('-', nameStart, close - nameStart) >= 0) { _failed = true; return null; }
                                _pos = close + 1;
                            }
                            else { _failed = true; return null; }
                        }
                        var inner = ParseAlt();
                        if (_failed || _pos >= _pat.Length || _pat[_pos] != ')') { _failed = true; return null; }
                        _pos++;
                        return inner;

                    case '[':
                        return ParseCharClass();

                    case '\\':
                        return ParseEscape();

                    case '*': case '+': case '?': case '{':
                        _failed = true;
                        return null;

                    default:
                        return new AtomNode { Kind = AtomKind.Byte, ByteVal = (byte)c };
                }
            }

            Node ParseEscape()
            {
                if (_pos >= _pat.Length) { _failed = true; return null; }
                char e = _pat[_pos++];
                switch (e)
                {
                    case 'd': return new AtomNode { Kind = AtomKind.Mask, Mask = MaskDigit };
                    case 'D': return new AtomNode { Kind = AtomKind.Mask, Mask = MaskDigit.Invert() };
                    case 'w': return new AtomNode { Kind = AtomKind.Mask, Mask = MaskWord };
                    case 'W': return new AtomNode { Kind = AtomKind.Mask, Mask = MaskWord.Invert() };
                    case 's': return new AtomNode { Kind = AtomKind.Mask, Mask = MaskSpace };
                    case 'S': return new AtomNode { Kind = AtomKind.Mask, Mask = MaskSpace.Invert() };
                    case 'A': return new AnchorNode { Kind = OpKind.Start };
                    case 'Z': case 'z': return new AnchorNode { Kind = OpKind.End };
                    case 'b': return new AnchorNode { Kind = OpKind.WordBoundary, Arg = 1 };
                    case 'B': return new AnchorNode { Kind = OpKind.WordBoundary, Arg = 0 };
                    case 't': return new AtomNode { Kind = AtomKind.Byte, ByteVal = (byte)'\t' };
                    case 'r': return new AtomNode { Kind = AtomKind.Byte, ByteVal = (byte)'\r' };
                    case 'n': return new AtomNode { Kind = AtomKind.Byte, ByteVal = (byte)'\n' };
                    case 'f': return new AtomNode { Kind = AtomKind.Byte, ByteVal = (byte)'\f' };
                    case 'v': return new AtomNode { Kind = AtomKind.Byte, ByteVal = (byte)'\v' };
                    default:
                        // Backreferences, Unicode categories, hex/octal escapes fall back to .NET.
                        if ((e >= '0' && e <= '9') || (e >= 'a' && e <= 'z') || (e >= 'A' && e <= 'Z'))
                        {
                            _failed = true;
                            return null;
                        }
                        return new AtomNode { Kind = AtomKind.Byte, ByteVal = (byte)e };
                }
            }

            Node ParseCharClass()
            {
                bool negate = false;
                if (_pos < _pat.Length && _pat[_pos] == '^') { negate = true; _pos++; }
                var mask = new BitMask();
                bool first = true;
                while (_pos < _pat.Length)
                {
                    char c = _pat[_pos];
                    if (c == ']' && !first) { _pos++; return new AtomNode { Kind = AtomKind.Mask, Mask = negate ? mask.Invert() : mask }; }
                    first = false;
                    // Reject character class subtraction like [a-z-[m-p]]
                    if (c == '-' && _pos + 1 < _pat.Length && _pat[_pos + 1] == '[') { _failed = true; return null; }
                    if (!ReadClassAtom(out int single, out BitMask atomMask)) { _failed = true; return null; }
                    if (single >= 0 && _pos + 1 < _pat.Length && _pat[_pos] == '-' && _pat[_pos + 1] != ']')
                    {
                        // In [A-[B]] the dash follows a single character, but still starts subtraction.
                        if (_pat[_pos + 1] == '[') { _failed = true; return null; }
                        _pos++; // consume '-'
                        if (!ReadClassAtom(out int endChar, out _) || endChar < single) { _failed = true; return null; }
                        for (int ch = single; ch <= endChar; ch++) mask.SetFolded(ch, _ignoreCase);
                    }
                    else if (single >= 0) mask.SetFolded(single, _ignoreCase);
                    else mask = BitMask.Union(mask, atomMask);
                }
                _failed = true;
                return null;
            }

            bool ReadClassAtom(out int single, out BitMask mask)
            {
                single = -1;
                mask = default;
                if (_pos >= _pat.Length) return false;
                char c = _pat[_pos++];
                if (c != '\\') { single = c; return true; }
                if (_pos >= _pat.Length) return false;
                char e = _pat[_pos++];
                switch (e)
                {
                    case 'd': mask = MaskDigit; return true;
                    case 'D': mask = MaskDigit.Invert(); return true;
                    case 'w': mask = MaskWord; return true;
                    case 'W': mask = MaskWord.Invert(); return true;
                    case 's': mask = MaskSpace; return true;
                    case 'S': mask = MaskSpace.Invert(); return true;
                    case 't': single = '\t'; return true;
                    case 'r': single = '\r'; return true;
                    case 'n': single = '\n'; return true;
                    case 'f': single = '\f'; return true;
                    case 'v': single = '\v'; return true;
                    default:
                        if ((e >= '0' && e <= '9') || (e >= 'a' && e <= 'z') || (e >= 'A' && e <= 'Z')) return false;
                        single = e;
                        return true;
                }
            }

            Node ParseQuantifier(Node atom)
            {
                if (_pos >= _pat.Length) return atom;
                int min, max;
                char c = _pat[_pos];
                if (c == '*') { min = 0; max = int.MaxValue; _pos++; }
                else if (c == '+') { min = 1; max = int.MaxValue; _pos++; }
                else if (c == '?') { min = 0; max = 1; _pos++; }
                else if (c == '{')
                {
                    int saved = _pos;
                    if (!TryParseBraces(out min, out max)) { _pos = saved; return atom; }
                }
                else return atom;

                bool lazy = false;
                if (_pos < _pat.Length && _pat[_pos] == '?') { lazy = true; _pos++; }
                // Quantifying an anchor or a nullable group with unbounded repeats falls back to .NET.
                if (atom is AnchorNode || atom is EmptyNode) { _failed = true; return null; }
                if (!(atom is AtomNode) && atom.Nullable && max == int.MaxValue) { _failed = true; return null; }
                if (!(atom is AtomNode) && max > 8 && max != int.MaxValue) { _failed = true; return null; }
                if (!(atom is AtomNode) && min > 8) { _failed = true; return null; }
                return new RepeatNode { Inner = atom, Min = min, Max = max, Lazy = lazy };
            }

            bool TryParseBraces(out int min, out int max)
            {
                min = max = 0;
                _pos++; // '{'
                int start = _pos;
                while (_pos < _pat.Length && _pat[_pos] >= '0' && _pat[_pos] <= '9') _pos++;
                if (_pos == start || _pos - start > 4) return false;
                min = int.Parse(_pat.Substring(start, _pos - start));
                if (_pos < _pat.Length && _pat[_pos] == '}') { _pos++; max = min; return true; }
                if (_pos >= _pat.Length || _pat[_pos] != ',') return false;
                _pos++;
                if (_pos < _pat.Length && _pat[_pos] == '}') { _pos++; max = int.MaxValue; return true; }
                int mStart = _pos;
                while (_pos < _pat.Length && _pat[_pos] >= '0' && _pat[_pos] <= '9') _pos++;
                if (_pos == mStart || _pos - mStart > 4 || _pos >= _pat.Length || _pat[_pos] != '}') return false;
                max = int.Parse(_pat.Substring(mStart, _pos - mStart));
                _pos++;
                if (max < min) { _failed = true; return false; }
                return true;
            }

            byte Fold(byte b) => _ignoreCase && (uint)(b - 'a') <= 25 ? (byte)(b - 32) : b;

            void BytePair(byte b, out int lo, out int hi)
            {
                if (!_ignoreCase) { lo = hi = b; return; }
                if ((uint)(b - 'a') <= 25) { lo = b; hi = b - 32; }
                else if ((uint)(b - 'A') <= 25) { lo = b + 32; hi = b; }
                else { lo = hi = b; }
            }

            int AddMask(BitMask m)
            {
                int idx = _masks.Count;
                _masks.Add(m);
                return idx;
            }

            void Emit(Node node)
            {
                if (_failed) return;
                // Nested counted groups multiply as they unroll. Leave large programs to .NET.
                if (_ops.Count >= 2048) { _failed = true; return; }
                if (node is EmptyNode) return;
                if (node is AnchorNode an)
                {
                    _ops.Add(new Op { Kind = an.Kind, Arg = an.Arg });
                    return;
                }
                if (node is AtomNode at)
                {
                    if (at.Kind == AtomKind.Any) _ops.Add(new Op { Kind = OpKind.Any });
                    else if (at.Kind == AtomKind.Byte)
                    {
                        BytePair(at.ByteVal, out int lo, out int hi);
                        _ops.Add(new Op { Kind = OpKind.Byte, Arg = lo, Arg2 = hi });
                    }
                    else _ops.Add(new Op { Kind = OpKind.Mask, Arg = AddMask(at.Mask) });
                    return;
                }
                if (node is SeqNode seq)
                {
                    var items = seq.Items;
                    for (int i = 0; i < items.Count; i++)
                    {
                        // Coalesce consecutive literal bytes into a single Literal instruction.
                        if (items[i] is AtomNode b0 && b0.Kind == AtomKind.Byte &&
                            i + 1 < items.Count && items[i + 1] is AtomNode b1 && b1.Kind == AtomKind.Byte)
                        {
                            int ofs = _lits.Count;
                            int j = i;
                            while (j < items.Count && items[j] is AtomNode bx && bx.Kind == AtomKind.Byte)
                            {
                                _lits.Add(Fold(bx.ByteVal));
                                j++;
                            }
                            _ops.Add(new Op { Kind = OpKind.Literal, Arg = ofs, Arg2 = j - i });
                            i = j - 1;
                            continue;
                        }
                        Emit(items[i]);
                    }
                    return;
                }
                if (node is AltNode alt)
                {
                    var jumps = new List<int>();
                    for (int i = 0; i < alt.Branches.Count - 1; i++)
                    {
                        int splitPc = _ops.Count;
                        _ops.Add(new Op { Kind = OpKind.Split });
                        int leftPc = _ops.Count;
                        Emit(alt.Branches[i]);
                        jumps.Add(_ops.Count);
                        _ops.Add(new Op { Kind = OpKind.Jump });
                        int rightPc = _ops.Count;
                        var sp = _ops[splitPc];
                        sp.Arg = leftPc;
                        sp.Arg2 = rightPc;
                        _ops[splitPc] = sp;
                    }
                    Emit(alt.Branches[alt.Branches.Count - 1]);
                    int endPc = _ops.Count;
                    foreach (int j in jumps)
                    {
                        var jp = _ops[j];
                        jp.Arg = endPc;
                        _ops[j] = jp;
                    }
                    return;
                }
                if (node is RepeatNode rep)
                {
                    if (rep.Inner is AtomNode innerAtom)
                    {
                        var op = new Op { Kind = OpKind.Repeat, Sub = innerAtom.Kind, Min = rep.Min, Max = rep.Max, Lazy = (byte)(rep.Lazy ? 1 : 0) };
                        if (innerAtom.Kind == AtomKind.Byte)
                        {
                            BytePair(innerAtom.ByteVal, out int lo, out int hi);
                            op.Arg = lo;
                            op.Arg2 = hi;
                        }
                        else if (innerAtom.Kind == AtomKind.Mask)
                        {
                            op.Arg = AddMask(innerAtom.Mask);
                        }
                        _ops.Add(op);
                        return;
                    }
                    // Group repeat: unroll min mandatory copies, then optional/unbounded loop.
                    for (int i = 0; i < rep.Min; i++) Emit(rep.Inner);
                    if (rep.Max == int.MaxValue)
                    {
                        int loopStart = _ops.Count;
                        int splitPc = _ops.Count;
                        _ops.Add(new Op { Kind = OpKind.Split });
                        int bodyPc = _ops.Count;
                        Emit(rep.Inner);
                        _ops.Add(new Op { Kind = OpKind.Jump, Arg = loopStart });
                        int afterPc = _ops.Count;
                        var sp = _ops[splitPc];
                        sp.Arg = rep.Lazy ? afterPc : bodyPc;
                        sp.Arg2 = rep.Lazy ? bodyPc : afterPc;
                        _ops[splitPc] = sp;
                    }
                    else
                    {
                        for (int i = rep.Min; i < rep.Max; i++)
                        {
                            int splitPc = _ops.Count;
                            _ops.Add(new Op { Kind = OpKind.Split });
                            int bodyPc = _ops.Count;
                            Emit(rep.Inner);
                            int afterPc = _ops.Count;
                            var sp = _ops[splitPc];
                            sp.Arg = rep.Lazy ? afterPc : bodyPc;
                            sp.Arg2 = rep.Lazy ? bodyPc : afterPc;
                            _ops[splitPc] = sp;
                        }
                    }
                    return;
                }
                _failed = true;
            }

            // ---------------------------------------------------------- analysis helpers

            static bool IsStartAnchored(Node n)
            {
                if (n is AnchorNode a) return a.Kind == OpKind.Start;
                if (n is SeqNode s) return s.Items.Count > 0 && IsStartAnchored(s.Items[0]);
                if (n is AltNode al)
                {
                    foreach (var b in al.Branches) if (!IsStartAnchored(b)) return false;
                    return al.Branches.Count > 0;
                }
                return false;
            }

            static bool IsEndAnchored(Node n)
            {
                if (n is AnchorNode a) return a.Kind == OpKind.End;
                if (n is SeqNode s) return s.Items.Count > 0 && IsEndAnchored(s.Items[s.Items.Count - 1]);
                if (n is AltNode al)
                {
                    foreach (var b in al.Branches) if (!IsEndAnchored(b)) return false;
                    return al.Branches.Count > 0;
                }
                return false;
            }

            bool TryFirstMask(Node n, out BitMask mask)
            {
                mask = default;
                if (n is AtomNode a)
                {
                    if (a.Kind == AtomKind.Any) { mask = MaskAny; return true; }
                    if (a.Kind == AtomKind.Byte) { mask.SetFolded(a.ByteVal, _ignoreCase); return true; }
                    mask = a.Mask;
                    return true;
                }
                if (n is RepeatNode r)
                {
                    if (r.Min == 0) return false;
                    return TryFirstMask(r.Inner, out mask);
                }
                if (n is SeqNode s)
                {
                    bool any = false;
                    foreach (var it in s.Items)
                    {
                        if (it is AnchorNode || it is EmptyNode) continue;
                        if (!TryFirstMask(it, out var sub)) return false;
                        mask = any ? BitMask.Union(mask, sub) : sub;
                        any = true;
                        if (!it.Nullable) return true;
                    }
                    return false;
                }
                if (n is AltNode al)
                {
                    bool any = false;
                    foreach (var b in al.Branches)
                    {
                        if (!TryFirstMask(b, out var sub)) return false;
                        mask = any ? BitMask.Union(mask, sub) : sub;
                        any = true;
                    }
                    return any;
                }
                return false;
            }

            byte[] ExtractPrefix(Node n)
            {
                var bytes = new List<byte>();
                CollectPrefix(n, bytes);
                return bytes.Count >= 2 ? bytes.ToArray() : null;
            }

            void CollectPrefix(Node n, List<byte> bytes)
            {
                if (n is AtomNode a && a.Kind == AtomKind.Byte) { bytes.Add(Fold(a.ByteVal)); return; }
                if (n is SeqNode s)
                {
                    foreach (var it in s.Items)
                    {
                        if (it is AnchorNode an && an.Kind == OpKind.Start) continue;
                        if (it is AtomNode ax && ax.Kind == AtomKind.Byte) { bytes.Add(Fold(ax.ByteVal)); continue; }
                        break;
                    }
                }
            }

            byte[] TryExactSuffix(Node n)
            {
                if (!(n is SeqNode s) || s.Items.Count < 2) return null;
                if (!(s.Items[s.Items.Count - 1] is AnchorNode end) || end.Kind != OpKind.End) return null;
                var bytes = new List<byte>();
                for (int i = 0; i < s.Items.Count - 1; i++)
                {
                    if (s.Items[i] is AtomNode a && a.Kind == AtomKind.Byte) bytes.Add(Fold(a.ByteVal));
                    else return null;
                }
                return bytes.Count > 0 ? bytes.ToArray() : null;
            }

            // Extracts a small finite set of required literal suffixes when the pattern is end-anchored.
            List<byte[]> ExtractEndSuffixes(Node n)
            {
                if (!(n is SeqNode s) || s.Items.Count < 2) return null;
                if (!(s.Items[s.Items.Count - 1] is AnchorNode end) || end.Kind != OpKind.End) return null;
                var current = new List<List<byte>> { new List<byte>() };
                for (int i = s.Items.Count - 2; i >= 0; i--)
                {
                    var piece = ExpandFiniteLiterals(s.Items[i], 8);
                    if (piece == null) break;
                    if (current.Count * piece.Count > 8) break;
                    var combined = new List<List<byte>>(current.Count * piece.Count);
                    foreach (var p in piece)
                        foreach (var c in current)
                        {
                            var merged = new List<byte>(p.Length + c.Count);
                            merged.AddRange(p);
                            merged.AddRange(c);
                            combined.Add(merged);
                        }
                    current = combined;
                }
                var result = new List<byte[]>(current.Count);
                foreach (var c in current)
                    if (c.Count > 0) result.Add(c.ToArray());
                return result.Count == current.Count && result.Count > 0 ? result : null;
            }

            List<byte[]> ExpandFiniteLiterals(Node n, int limit)
            {
                if (n is EmptyNode) return new List<byte[]> { new byte[0] };
                if (n is AtomNode a && a.Kind == AtomKind.Byte) return new List<byte[]> { new[] { Fold(a.ByteVal) } };
                if (n is RepeatNode r && r.Max <= 2 && r.Max - r.Min <= 1 && r.Inner is AtomNode ra && ra.Kind == AtomKind.Byte)
                {
                    byte b = Fold(ra.ByteVal);
                    var list = new List<byte[]>();
                    for (int k = r.Min; k <= r.Max; k++)
                    {
                        var arr = new byte[k];
                        for (int j = 0; j < k; j++) arr[j] = b;
                        list.Add(arr);
                    }
                    return list;
                }
                if (n is SeqNode s)
                {
                    var cur = new List<byte[]> { new byte[0] };
                    foreach (var it in s.Items)
                    {
                        var sub = ExpandFiniteLiterals(it, limit);
                        if (sub == null || cur.Count * sub.Count > limit) return null;
                        var next = new List<byte[]>(cur.Count * sub.Count);
                        foreach (var a0 in cur)
                            foreach (var b0 in sub)
                            {
                                var m = new byte[a0.Length + b0.Length];
                                Buffer.BlockCopy(a0, 0, m, 0, a0.Length);
                                Buffer.BlockCopy(b0, 0, m, a0.Length, b0.Length);
                                next.Add(m);
                            }
                        cur = next;
                    }
                    return cur;
                }
                if (n is AltNode al)
                {
                    var list = new List<byte[]>();
                    foreach (var br in al.Branches)
                    {
                        var sub = ExpandFiniteLiterals(br, limit);
                        if (sub == null || list.Count + sub.Count > limit) return null;
                        list.AddRange(sub);
                    }
                    return list;
                }
                return null;
            }

            // Finds a literal byte occurring at a fixed offset from the start of a match (e.g. '-' at offset 4 in \d{4}-\d{2}).
            void FindFixedAnchor(Node n, out int offset, out byte lo, out byte hi)
            {
                offset = -1; lo = hi = 0;
                if (!(n is SeqNode s)) return;
                int at = 0;
                foreach (var it in s.Items)
                {
                    if (it is AtomNode a && a.Kind == AtomKind.Byte)
                    {
                        BytePair(a.ByteVal, out int l, out int h);
                        offset = at;
                        lo = (byte)l;
                        hi = (byte)h;
                        return;
                    }
                    if (it is AtomNode) { at++; continue; }
                    if (it is RepeatNode r && r.Min == r.Max && r.Inner is AtomNode) { at += r.Min; continue; }
                    break;
                }
            }
        }
    }
}
