using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using static Spacetide.Core.Recover.FileChecks;

namespace Spacetide.Core.Recover
{
    /// <summary>
    /// What is left of a file that is no longer whole.  The bytes that were written over or erased are gone, and
    /// nothing here guesses at them: a missing stretch is left out, or left blank, and said to be missing.  What can
    /// be done is to save the rest in a form that opens.  Many kinds of file are made of parts that stand on their
    /// own - the entries of a ZIP archive, the frames of sound and film, the rows and strips of a picture - and a
    /// part that is still whole says so itself, by its check sum or by leading exactly to the next.  Those parts are
    /// written out as a new file of the same kind; the caller keeps it apart from files that are complete.
    /// <para>Every kind works in two steps: first the file is gone through and the parts worth keeping are listed,
    /// then they are written.  With no stream to write to, only the first happens - that is how a list can say how
    /// much of a file is left without writing anything anywhere.</para>
    /// </summary>
    public static partial class Salvage
    {
        /// <summary>What was saved of a file.</summary>
        public sealed class Left
        {
            /// <summary>Parts kept, and how many the file had (0: not known).</summary>
            public long Kept, Of;
            /// <summary>How much of the file that is, in percent.</summary>
            public int Share;
            /// <summary>In plain words: what was kept.</summary>
            public string What;
        }

        /// <summary>Where the saved parts go; with no stream, they are only counted.</summary>
        sealed class Sink
        {
            readonly Stream _to;
            readonly byte[] _buf = new byte[1 << 16];
            public long Bytes;

            public Sink(Stream to) { _to = to; }

            public bool Writing => _to != null;

            public void Write(byte[] b, int at, int n)
            {
                _to?.Write(b, at, n);
                Bytes += n;
            }

            public void Write(params byte[] b) => Write(b, 0, b.Length);

            /// <summary>A stretch of the damaged file as it is.</summary>
            public void Copy(Stream s, long from, long to)
            {
                Bytes += to - from;
                if (_to == null) return;
                s.Position = from;
                for (long left = to - from; left > 0;)
                {
                    int n = s.Read(_buf, 0, (int)Math.Min(left, _buf.Length));
                    if (n <= 0) throw new EndOfStreamException();
                    _to.Write(_buf, 0, n);
                    left -= n;
                }
            }

            public void Zeros(long n)
            {
                Bytes += n;
                if (_to == null) return;
                Array.Clear(_buf, 0, _buf.Length);
                for (; n > 0; n -= Math.Min(n, _buf.Length)) _to.Write(_buf, 0, (int)Math.Min(n, _buf.Length));
            }
        }

        static readonly HashSet<string> ZipTypes = new HashSet<string>(
            "zip docx xlsx pptx docm xlsm pptm dotx xltx odt ods odp odg epub jar apk aar war ear ipa xpi vsix nupkg kmz cbz whl".Split(' '), StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Saves what is left of the damaged file <paramref name="s"/> (named <paramref name="name"/>) as a file of
        /// the same kind that opens, into <paramref name="to"/> - or, with no <paramref name="to"/>, only finds out
        /// how much that would be.  <paramref name="blank"/>: which of its clusters hold nothing but zeros (erased,
        /// or another file's and not read).  Null: this kind cannot be saved that way, or nothing of it is left.
        /// </summary>
        public static Left Try(string name, Stream s, Blanks blank, Stream to)
        {
            long len = s.Length;
            if (len == 0) return null;
            var h = new byte[512];
            s.Position = 0;
            int n = ReadUpTo(s, h, h.Length);
            string ext = Extension(name).ToLowerInvariant();
            // the kind its contents say - or, where the beginning is gone, the kind its name says, for the kinds
            // whose parts can be found without the beginning
            string kind = Kind(ext, h, n, false);
            if (kind == null && n >= 10 && At(h, n, 0, "ID3")) kind = ext == "flac" ? "flac" : "frames";
            bool named = kind == null;      // nothing in it says what it is: its name is gone by
            if (named)
                kind = ZipTypes.Contains(ext) ? "zip" : SoundTypes.Contains(ext) ? "frames" : ext == "flac" ? "flac"
                     : ext == "ogg" || ext == "opus" || ext == "oga" || ext == "ogv" ? "ogg" : ext == "ts" || ext == "m2ts" || ext == "mts" ? "ts"
                     : TextTypes.Contains(ext) ? "text" : null;
            var sink = new Sink(to);
            Left left = null;
            try
            {
                switch (kind)
                {
                    case "zip": left = Zip(s, len, blank, sink); break;
                    case "png": left = Png(s, len, blank, sink); break;
                    case "jpeg": left = Jpeg(s, len, blank, sink); break;
                    case "frames": left = Frames(s, len, blank, sink); break;
                    case "flac": left = Flac(s, len, blank, sink); break;
                    case "ogg": left = Ogg(s, len, sink); break;
                    case "mkv": left = Matroska(s, len, blank, sink); break;
                    case "ts": left = Ts(s, len, h, n, sink); break;
                    case "text": left = Text(s, len, h, n, blank, sink); break;
                }
                // (a name that two kinds share - .ts is film, and program text: what is no film may still be text)
                if (left == null && named && kind != "text" && sink.Bytes == 0 && TextTypes.Contains(ext)) left = Text(s, len, h, n, blank, sink);
            }
            catch (EndOfStreamException) { return null; }
            catch (Malformed) { return null; }
            return left != null && left.Kept > 0 ? left : null;
        }

        static int Percent(long part, long whole) => whole <= 0 ? 0 : (int)Math.Max(part > 0 ? 1 : 0, Math.Min(100, part * 100 / whole));

        // ------------------------------------------------------------------ text

        /// <summary>
        /// Text: the clusters that still read as text are kept, and where a stretch is gone a line says how much.
        /// (That line is the one thing this class writes that the file never held.)
        /// </summary>
        static Left Text(Stream s, long len, byte[] h, int n, Blanks blank, Sink to)
        {
            bool wide = WideText(h, n, out bool littleEnd);
            int cluster = blank.Cluster;
            var buf = new byte[cluster];
            long kept = 0, clusters = (len + cluster - 1) / cluster, gone = 0;
            // (told first, written second: one pass for each)
            var keep = new List<long>();    // pairs (from, to)
            for (long at = 0; at < len; at += cluster)
            {
                s.Position = at;
                int got = ReadUpTo(s, buf, (int)Math.Min(cluster, len - at));
                if (!IsText(buf, 0, got, wide, littleEnd, at + got >= len)) continue;
                kept++;
                if (keep.Count > 0 && keep[keep.Count - 1] == at) keep[keep.Count - 1] = at + got;
                else { keep.Add(at); keep.Add(at + got); }
            }
            if (kept == 0 || kept == clusters) return null;
            long before = 0;
            for (int k = 0; k < keep.Count; k += 2)
            {
                if (keep[k] > before) Gone(to, keep[k] - before, wide, littleEnd, ref gone);
                to.Copy(s, keep[k], keep[k + 1]);
                before = keep[k + 1];
            }
            if (before < len) Gone(to, len - before, wide, littleEnd, ref gone);
            return new Left { Kept = kept, Of = clusters, Share = Percent(kept, clusters), What = $"text: {Format.Bytes(len - gone)} of it still read as text; a line marks each place where a stretch is gone" };
        }

        static void Gone(Sink to, long bytes, bool wide, bool littleEnd, ref long gone)
        {
            gone += bytes;
            // (the PC's own way of writing a number may group with a character ASCII has not: it came out as "12?345")
            string line = "\r\n[... " + bytes.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " bytes of this file are gone ...]\r\n";
            var b = wide ? (littleEnd ? Encoding.Unicode : Encoding.BigEndianUnicode).GetBytes(line) : Encoding.ASCII.GetBytes(line);
            to.Write(b, 0, b.Length);
        }

        // ------------------------------------------------------------------ helpers

        static void Put16(byte[] b, int at, int v) { b[at] = (byte)v; b[at + 1] = (byte)(v >> 8); }
        static void Put32(byte[] b, int at, long v) { b[at] = (byte)v; b[at + 1] = (byte)(v >> 8); b[at + 2] = (byte)(v >> 16); b[at + 3] = (byte)(v >> 24); }
        static void Put64(byte[] b, int at, long v) { Put32(b, at, v); Put32(b, at + 4, v >> 32); }
        static void PutBE32(byte[] b, int at, long v) { b[at] = (byte)(v >> 24); b[at + 1] = (byte)(v >> 16); b[at + 2] = (byte)(v >> 8); b[at + 3] = (byte)v; }
    }
}
