using System;
using System.Collections.Concurrent;
using System.Threading;
using Spacetide.Core.Duplicates;
using static Spacetide.Core.Copy.CopyNative;

namespace Spacetide.Core.Copy
{
    internal sealed unsafe partial class CopyRun
    {
        /// <summary>A large file goes in pieces of this size, and so many may be read and not yet written.</summary>
        internal const int LargeChunk = 4 << 20, LargeBuffers = 6, CheckBuffers = 3;

        /// <summary>A thread that copies large files, one after another, as the others hand them over.</summary>
        void LargeLoop(Worker w)
        {
            foreach (var job in _large.GetConsumingEnumerable())
            {
                if (_ct.IsCancellationRequested) continue;      // (the rest stay as they are: not copied)
                Allocate(w, true);
                w.Folder = job.Folder;
                CopyLarge(w, job.Folder, job.Part, job.Index);
            }
            w.Folder = -1;
        }

        /// <summary>
        /// A large file: one thread reads it past the cache, this one writes the pieces past the cache as they come,
        /// and others read each written piece back from the drive and compare it (<see cref="Pipe"/>) - all at once,
        /// so the copy is checked by the time it is written.  It is written
        /// under a name that says it is not finished and gets its own name once it is whole and checked: a copy cut
        /// short, by a crash or a pulled cable, is never taken for the file.
        /// </summary>
        void CopyLarge(Worker w, int d, CopyPlan.Part part, int i)
        {
            string name = part.Name(i);
            long before = w.Bytes, planned = part.Size[i];
            IntPtr source = IntPtr.Zero, folder = IntPtr.Zero, target = IntPtr.Zero, reread = IntPtr.Zero;
            string why = null;
            bool done = false;
            try
            {
                if (!EnsureFolder(d)) { why = "Its folder could not be made: " + _plan.Problem[d]; return; }
                int status = OpenFolder(_plan.From[d], out IntPtr from);
                if (status != 0) { why = "Its folder could not be opened: " + Message(status); return; }
                fixed (char* p = name) status = OpenSource(from, p, name.Length, true, out source);
                Native.NtClose(from);
                if (status != 0) { why = "It could not be opened: " + Message(status); return; }
                if (!Query(source, out OpenInfo info)) { why = "It could not be read."; return; }
                if ((info.Attributes & OwnWay) != 0)
                {
                    Close(ref source);
                    CopySpecial(w, d, part, i);
                    done = true;
                    return;
                }
                long size = info.Size;
                if (_fat32 && size >= 4L << 30) { why = "It is too large for a FAT32 drive, which holds files of up to 4 GB."; return; }
                if ((status = OpenFolder(_plan.To[d], out folder)) != 0) { why = "Its folder could not be opened: " + Message(status); return; }

                // the name it gets at the end, and whether a file of that name gives way to it
                string final = NameThere(part, i) ?? name;
                bool replace = false;
                const uint look = FILE_READ_ATTRIBUTES | SYNCHRONIZE;
                if (Create(folder, final, look, Native.FILE_SHARE_ALL, FILE_OPEN, FILE_SYNCHRONOUS_IO_NONALERT, 0, 0, out IntPtr there) == 0)
                {
                    bool older = Query(there, out OpenInfo its) && its.Modified < info.Modified;
                    Native.NtClose(there);
                    var clash = _plan.Clash;
                    if (clash == CopyClash.ReplaceOlder) clash = older ? CopyClash.Replace : CopyClash.Skip;
                    if (clash == CopyClash.Skip) { part.Result[i] = CopyPlan.Skipped; w.Skipped++; done = true; return; }
                    if (clash == CopyClash.Replace) replace = true;
                    else
                    {
                        Organize.Organizer.Split(final, out string stem, out string ext);
                        for (int n = 2; ; n++)
                        {
                            final = stem + " (" + n + ")" + ext;
                            if (Create(folder, final, look, Native.FILE_SHARE_ALL, FILE_OPEN, FILE_SYNCHRONOUS_IO_NONALERT, 0, 0, out there) != 0) break;
                            Native.NtClose(there);
                        }
                    }
                }

                bool direct = _direct;
                string unfinished = final.Length + PartEnding.Length <= 255 ? final + PartEnding : TempName();
                const uint options = FILE_SYNCHRONOUS_IO_NONALERT | FILE_NON_DIRECTORY_FILE | FILE_SEQUENTIAL_ONLY;
                uint attributes = info.Attributes & Unfinished;
                status = Create(folder, unfinished, TargetAccess, Native.FILE_SHARE_READ, FILE_OVERWRITE_IF,
                    options | (direct ? FILE_NO_INTERMEDIATE_BUFFERING : 0), attributes, size, out target);
                if (status == STATUS_INVALID_PARAMETER && direct)
                {
                    direct = false;
                    status = Create(folder, unfinished, TargetAccess, Native.FILE_SHARE_READ, FILE_OVERWRITE_IF, options, attributes, size, out target);
                }
                if (status != 0) { why = "The copy could not be made: " + Message(status); return; }
                if (_verify && Reopen(target, out reread) != 0 &&
                    (status = Create(target, "", FILE_READ_DATA | SYNCHRONIZE, Native.FILE_SHARE_ALL, FILE_OPEN, options, 0, 0, out reread)) != 0)
                { why = "The copy could not be opened to check it: " + Message(status); return; }

                why = Pipe(w, source, target, reread, size, direct);
                if (why == null && _streamsFrom[_plan.Root[d]])
                {
                    // (what is stored beside a file is small: two of this thread's buffers carry it)
                    w.Data = (byte*)w.Pool[0];
                    w.Check = (byte*)w.Pool[LargeBuffers];
                    try { why = CopyStreams(w, source, target, LargeChunk); }
                    finally { w.Data = w.Check = null; }
                }
                if (why != null) return;
                Close(ref reread);
                if (_flushEach || _o.Move && !direct && _volume == IntPtr.Zero) Flush(target, dataOnly: !_flushEach);
                if (SetBasic(target, info.Created, info.Modified, 0) != 0) w.DatesLeft++;
                if ((status = MoveTo(target, folder, final, replace)) != 0)
                { why = "The finished copy could not be given its name: " + Message(status); return; }
                if ((info.Attributes & Native.FILE_ATTRIBUTE_READONLY) != 0) SetBasic(target, 0, 0, info.Attributes & Settable);
                part.Size[i] = size;
                part.Modified[i] = info.Modified;
                part.Result[i] = CopyPlan.Copied;
                w.Files++;
                w.Written += size;
                done = true;
            }
            finally
            {
                Close(ref reread);
                if (!done)
                {
                    if (target != IntPtr.Zero) Unlink(target, 0);
                    if (why != Stopped) Fail(w, d, part, i, why ?? "It was not copied.");
                }
                w.Bytes = before + planned;
                Close(ref target);
                Close(ref folder);
                Close(ref source);
            }
        }

        struct Piece
        {
            internal IntPtr Buffer, Check;
            internal int Bytes, Index;
        }

        /// <summary>
        /// Reads, writes and reads back at once, each on a thread that does nothing else, and a fourth compares:
        /// a piece is read from the original, written, read back from the drive into a second buffer and held byte
        /// for byte against the buffer it was written from.  No checksum is taken - comparing is faster than one, and
        /// nothing a thread waits for the drive with is kept busy otherwise - so checking costs what the drive takes
        /// to give the bytes back.  The reader gets a buffer back only when its piece has been compared: it cannot
        /// run far ahead of the check.  On a spinning disk, and through the cache, the pieces are read back once all
        /// are written and held against checksums taken as they were read: a head cannot be in two places, and what
        /// the cache still holds is not on the drive yet.  Returns null, or why the copy does not count.
        /// </summary>
        string Pipe(Worker w, IntPtr source, IntPtr target, IntPtr reread, long size, bool direct)
        {
            int pieces = (int)((size + LargeChunk - 1) / LargeChunk);
            bool behind = _verify && direct && !_spinning;
            var sums = _verify && !behind ? new ulong[pieces] : null;
            using var free = new BlockingCollection<IntPtr>();
            using var freeCheck = new BlockingCollection<IntPtr>();
            using var filled = new BlockingCollection<Piece>(LargeBuffers);
            using var written = new BlockingCollection<Piece>(LargeBuffers);
            using var readBack = new BlockingCollection<Piece>(LargeBuffers);
            for (int k = 0; k < LargeBuffers; k++) free.Add(w.Pool[k]);
            for (int k = 0; k < CheckBuffers; k++) freeCheck.Add(w.Pool[LargeBuffers + k]);
            string readError = null, checkError = null, writeError = null;
            int stop = 0;
            long compared = 0;

            var reader = new Thread(() =>
            {
                try
                {
                    long at = 0;
                    for (int k = 0; Volatile.Read(ref stop) == 0; k++)
                    {
                        IntPtr buffer = free.Take();
                        long pos = at;
                        int status = NtReadFile(source, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out var io, (byte*)buffer, LargeChunk, &pos, IntPtr.Zero);
                        int n = status == 0 ? (int)(long)io.Information : 0;
                        if (status != 0 && status != STATUS_END_OF_FILE) readError = "It could not be read: " + Message(status);
                        if (n > 0 && (k >= pieces || at + n > size)) { n = 0; readError = "It changed while it was copied."; }
                        if (n == 0) { free.Add(buffer); break; }
                        if (sums != null) sums[k] = XxHash64.Hash((byte*)buffer, n);
                        filled.Add(new Piece { Buffer = buffer, Bytes = n, Index = k });
                        at += n;
                        if (n < LargeChunk) break;
                    }
                }
                catch (Exception ex) { readError = ex.Message; }
                finally { filled.CompleteAdding(); }
            }) { IsBackground = true, Name = "Copy (reading)" };

            // (each of these two hands every piece on, whatever happens to it: the buffers must come back)
            Thread rereader = !behind ? null : new Thread(() =>
            {
                foreach (var written1 in written.GetConsumingEnumerable())
                {
                    var piece = written1;
                    try
                    {
                        if (Volatile.Read(ref stop) == 0)
                        {
                            piece.Check = freeCheck.Take();
                            long pos = (long)piece.Index * LargeChunk;
                            int status = NtReadFile(reread, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out var io, (byte*)piece.Check, LargeChunk, &pos, IntPtr.Zero);
                            if (status != 0 || (long)io.Information < piece.Bytes) { checkError = NotTheSame; Volatile.Write(ref stop, 1); }
                        }
                    }
                    catch (Exception ex) { checkError = ex.Message; Volatile.Write(ref stop, 1); }
                    readBack.Add(piece);
                }
                readBack.CompleteAdding();
            }) { IsBackground = true, Name = "Copy (reading back)" };
            Thread comparer = !behind ? null : new Thread(() =>
            {
                foreach (var piece in readBack.GetConsumingEnumerable())
                {
                    if (piece.Check != IntPtr.Zero)
                    {
                        if (Volatile.Read(ref stop) == 0)
                        {
                            if (Same((byte*)piece.Buffer, (byte*)piece.Check, piece.Bytes))
                            {
                                Interlocked.Add(ref compared, piece.Bytes);
                                Interlocked.Add(ref w.Checked, piece.Bytes);
                            }
                            else { checkError = NotTheSame; Volatile.Write(ref stop, 1); }
                        }
                        freeCheck.Add(piece.Check);
                    }
                    free.Add(piece.Buffer);
                }
            }) { IsBackground = true, Name = "Copy (comparing)" };

            reader.Start();
            rereader?.Start();
            comparer?.Start();
            long offset = 0;
            bool clean = false;
            try
            {
                foreach (var piece in filled.GetConsumingEnumerable())
                {
                    if (Volatile.Read(ref stop) == 0)
                    {
                        byte* data = (byte*)piece.Buffer;
                        int length = piece.Bytes;
                        if (direct && (length & (Sector - 1)) != 0)
                        {
                            length = (length + Sector - 1) & ~(Sector - 1);
                            for (byte* p = data + piece.Bytes, end = data + length; p < end; p++) *p = 0;
                        }
                        long pos = offset;
                        int status = NtWriteFile(target, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out var io, data, (uint)length, &pos, IntPtr.Zero);
                        if (status != 0) { writeError = "It could not be written: " + Message(status); Volatile.Write(ref stop, 1); }
                        else if ((long)io.Information != length) { writeError = "It could not be written in full."; Volatile.Write(ref stop, 1); }
                        else
                        {
#if TESTS
                            AfterWriteForTests?.Invoke(target, offset, length);
#endif
                            offset += piece.Bytes;
                            w.Bytes += piece.Bytes;
                        }
                    }
                    if (behind) written.Add(piece);
                    else free.Add(piece.Buffer);
                    if (Volatile.Read(ref stop) == 0)
                    {
                        try { _o.Pause?.Wait(_ct); }
                        catch (OperationCanceledException) { }
                        if (_ct.IsCancellationRequested) Volatile.Write(ref stop, 1);
                    }
                }
                clean = true;
            }
            finally
            {
                if (!clean)
                {
                    // whatever went wrong here, the reader gets its buffers back and ends
                    Volatile.Write(ref stop, 1);
                    foreach (var piece in filled.GetConsumingEnumerable())
                        if (behind) written.Add(piece);
                        else free.Add(piece.Buffer);
                }
                written.CompleteAdding();
                reader.Join();
                rereader?.Join();
                comparer?.Join();
            }
            if (_ct.IsCancellationRequested) return Stopped;
            string why = readError ?? writeError ?? checkError;
            if (why != null) return why;
            if (offset != size) return "It changed while it was copied.";
            if (behind && Interlocked.Read(ref compared) != size) return NotTheSame;
            if (sums != null)
            {
                if (!direct) Flush(target, dataOnly: true);
                for (long k = 0; k < pieces; k++)
                {
                    why = Reread(w, reread, (byte*)w.Pool[LargeBuffers], k, size, sums);
                    if (why != null) return why;
                    if (_ct.IsCancellationRequested) return Stopped;
                }
            }
            int cut;
            if (direct && (size & (Sector - 1)) != 0 && (cut = SetLength(target, size)) != 0)
                return "It could not be given its length: " + Message(cut);
            return null;
        }

        /// <summary>Reads one written piece back from the drive and holds it against the checksum of what was read.</summary>
        string Reread(Worker w, IntPtr reread, byte* buffer, long k, long size, ulong[] sums)
        {
            long pos = k * LargeChunk;
            int status = NtReadFile(reread, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out var io, buffer, LargeChunk, &pos, IntPtr.Zero);
            int n = status == 0 ? (int)Math.Min((long)io.Information, size - k * LargeChunk) : 0;
            if (n <= 0 || XxHash64.Hash(buffer, n) != sums[k]) return NotTheSame;
            Interlocked.Add(ref w.Checked, n);
            return null;
        }
    }
}
