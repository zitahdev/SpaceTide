using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Spacetide.Core.Duplicates;
using static Spacetide.Core.Copy.CopyNative;

namespace Spacetide.Core.Copy
{
    internal sealed unsafe partial class CopyRun
    {
        const string Stopped = "Stopped.";
        const string NotTheSame = "The copy did not read back the same. It was removed, and the original is untouched.";
        const uint TargetAccess = FILE_WRITE_DATA | FILE_READ_DATA | FILE_WRITE_ATTRIBUTES | FILE_READ_ATTRIBUTES | DELETE | SYNCHRONIZE;

#if TESTS
        /// <summary>Tests: called with the file a block was just written to and the block's place in it, before it is
        /// read back - to write something else there, as a failing drive would.</summary>
        internal static Action<IntPtr, long, int> AfterWriteForTests;
#endif

        /// <summary>The attributes a copy is made with.  Read-only is given last, once the copy is whole and has its
        /// name: until then what is stored beside it can still be written, and a copy that cannot be finished can be
        /// removed on any drive.</summary>
        const uint Unfinished = Settable & ~Native.FILE_ATTRIBUTE_READONLY;

        /// <summary>One file, from its open folder into the open folder it goes to.</summary>
        void CopyOne(Worker w, int d, CopyPlan.Part part, int i, char* names, IntPtr sourceFolder, IntPtr targetFolder)
        {
            if ((part.Flags[i] & CopyPlan.Special) != 0 || _ownWay[d]) { CopySpecial(w, d, part, i); return; }
            long planned = part.Size[i], before = w.Bytes;
            if (planned >= LargeFrom && _large != null)
            {
                _large.Add(new LargeJob { Folder = d, Part = part, Index = i });
                return;
            }
            if (_fat32 && planned >= 4L << 30)
            {
                w.Bytes += planned;
                Fail(w, d, part, i, "It is too large for a FAT32 drive, which holds files of up to 4 GB.");
                return;
            }
            char* name = names + part.NameAt[i];
            int chars = part.NameLength[i];

#if TESTS
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp(), t1 = 0, t2 = 0, t3 = 0, t4 = 0, t5 = 0;
#endif
            int status = OpenSource(sourceFolder, name, chars, planned > _block, out IntPtr source);
#if TESTS
            t1 = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
            if (status != 0)
            {
                w.Bytes += planned;
                Fail(w, d, part, i, "It could not be opened: " + Message(status));
                return;
            }
            IntPtr target = IntPtr.Zero;
            string why = null;
            bool done = false;
            try
            {
                if (!Query(source, out OpenInfo info)) { why = "It could not be read."; return; }
                if ((info.Attributes & OwnWay) != 0)
                {
                    // (it became one of those since it was listed)
                    Close(ref source);
                    CopySpecial(w, d, part, i);
                    done = true;
                    return;
                }
                long size = info.Size;
                bool direct = _direct && size >= _directFrom;
                status = OpenTarget(d, part, i, targetFolder, name, chars, info, size, ref direct, out target, out string publish, out bool skip);
                if (skip) { part.Result[i] = CopyPlan.Skipped; w.Skipped++; w.Bytes = before + planned; done = true; return; }
                if (status != 0) { why = "The copy could not be made: " + Message(status); return; }
#if TESTS
                t2 = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
                why = CopyData(w, source, target, size, direct, _block);
#if TESTS
                t3 = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
                if (why == null && _streamsFrom[_plan.Root[d]]) why = CopyStreams(w, source, target, _block);
                if (why != null) return;
                if ((why = FinishWrite(target, direct)) != null) return;
                if (SetBasic(target, info.Created, info.Modified, 0) != 0) w.DatesLeft++;
                if (publish != null && (status = Publish(d, target, targetFolder, publish, info.Modified, _plan.Clash, out skip)) != 0)
                {
                    if (skip) { part.Result[i] = CopyPlan.Skipped; w.Skipped++; return; }
                    why = "It could not replace the file that is there: " + Message(status);
                    return;
                }
                if ((info.Attributes & Native.FILE_ATTRIBUTE_READONLY) != 0) SetBasic(target, 0, 0, info.Attributes & Settable);
                part.Size[i] = size;                 // what was copied: a move holds the original against it
                part.Modified[i] = info.Modified;
                part.Result[i] = CopyPlan.Copied;
                w.Files++;
                w.Written += size;
                w.Bytes = before + planned;
                done = true;
            }
            finally
            {
                if (!done)
                {
                    if (target != IntPtr.Zero) Unlink(target, 0);     // nothing half written is left behind
                    w.Bytes = before + planned;                       // (dealt with, as far as the bar goes)
                    if (why != Stopped && part.Result[i] != CopyPlan.Skipped) Fail(w, d, part, i, why ?? "It was not copied.");
                }
#if TESTS
                t4 = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
                Close(ref target);
#if TESTS
                t5 = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
                Close(ref source);
#if TESTS
                if (t3 != 0)
                {
                    w.Spent[0] += t1 - t0; w.Spent[1] += t2 - t1; w.Spent[2] += t3 - t2; w.Spent[3] += t4 - t3; w.Spent[4] += t5 - t4;
                    w.Spent[5] += System.Diagnostics.Stopwatch.GetTimestamp() - t5;
                }
#endif
            }
        }

        /// <summary>Opens a file to read it.  Others may read it meanwhile; where one is writing it, a copy still reads
        /// it, as Windows' own copy does, and a move leaves it.</summary>
        int OpenSource(IntPtr folder, char* name, int chars, bool direct, out IntPtr source)
        {
            uint share = _o.Move ? Native.FILE_SHARE_READ : Native.FILE_SHARE_READ | Native.FILE_SHARE_DELETE;
            const uint options = FILE_SYNCHRONOUS_IO_NONALERT | FILE_NON_DIRECTORY_FILE | FILE_SEQUENTIAL_ONLY;
            const uint access = FILE_READ_DATA | FILE_READ_ATTRIBUTES | SYNCHRONIZE;
            direct &= !_o.Cached;
            int status = Create(folder, name, chars, access, share, FILE_OPEN, options | (direct ? FILE_NO_INTERMEDIATE_BUFFERING : 0), 0, 0, out source);
            if (status == STATUS_INVALID_PARAMETER && direct)
                status = Create(folder, name, chars, access, share, FILE_OPEN, options, 0, 0, out source);
            if (status == STATUS_SHARING_VIOLATION && !_o.Move)
                status = Create(folder, name, chars, access, Native.FILE_SHARE_ALL, FILE_OPEN, options, 0, 0, out source);
            return status;
        }

        /// <summary>
        /// Makes the file to write.  Its name is free: made under it at once.  Its name is taken: left
        /// (<paramref name="skip"/>), made under another name, or - to replace the file that is there - made under a
        /// temporary name that <paramref name="publish"/> then gives it in one step, once the copy is whole and checked,
        /// so the file that was there is never gone before its replacement is.
        /// </summary>
        int OpenTarget(int d, CopyPlan.Part part, int i, IntPtr folder, char* name, int chars, in OpenInfo info, long size, ref bool direct,
            out IntPtr target, out string publish, out bool skip)
        {
            publish = null;
            skip = false;
            uint options = FILE_SYNCHRONOUS_IO_NONALERT | FILE_NON_DIRECTORY_FILE | FILE_SEQUENTIAL_ONLY | (direct ? FILE_NO_INTERMEDIATE_BUFFERING : 0);
            uint attributes = info.Attributes & Unfinished;
            // a file that is to live in the index is given no room of its own
            long room = size < _tiny ? 0 : size;
            string renamed = NameThere(part, i);
            int status;
            // (the plan saw a file of this name, and it gives way: no need to find that out again)
            bool replaces = (part.Flags[i] & CopyPlan.There) != 0 && _plan.Clash != CopyClash.KeepBoth;
            if (replaces) status = STATUS_OBJECT_NAME_COLLISION;
            else
            {
                status = renamed == null
                    ? Create(folder, name, chars, TargetAccess, Native.FILE_SHARE_READ, FILE_CREATE, options, attributes, room, out target)
                    : Create(folder, renamed, TargetAccess, Native.FILE_SHARE_READ, FILE_CREATE, options, attributes, room, out target);
                if (status == STATUS_INVALID_PARAMETER && direct)
                {
                    // a drive that takes nothing past the cache: this file and the ones after it go through it
                    options &= ~FILE_NO_INTERMEDIATE_BUFFERING;
                    _direct = direct = false;
                    status = renamed == null
                        ? Create(folder, name, chars, TargetAccess, Native.FILE_SHARE_READ, FILE_CREATE, options, attributes, room, out target)
                        : Create(folder, renamed, TargetAccess, Native.FILE_SHARE_READ, FILE_CREATE, options, attributes, room, out target);
                }
                if (status != STATUS_OBJECT_NAME_COLLISION) return status;
            }
            target = IntPtr.Zero;

            string final = renamed ?? new string(name, 0, chars);
            var clash = ClashFor(part, i);
            if (clash == CopyClash.Skip) { skip = true; return 0; }
            if (clash == CopyClash.Replace || clash == CopyClash.ReplaceOlder)
            {
                publish = final;
                status = Create(folder, TempName(), TargetAccess, Native.FILE_SHARE_READ, FILE_CREATE, options, attributes, room, out target);
                if (status == STATUS_INVALID_PARAMETER && direct)
                {
                    options &= ~FILE_NO_INTERMEDIATE_BUFFERING;
                    _direct = direct = false;
                    status = Create(folder, TempName(), TargetAccess, Native.FILE_SHARE_READ, FILE_CREATE, options, attributes, room, out target);
                }
                return status;
            }
            foreach (string next in Numbered(d, final))
            {
                status = Create(folder, next, TargetAccess, Native.FILE_SHARE_READ, FILE_CREATE, options, attributes, room, out target);
                if (status != STATUS_OBJECT_NAME_COLLISION) return status;
            }
            return status;
        }

        /// <summary>Whether the file of a name in an open folder was last changed before <paramref name="modified"/>.</summary>
        static bool Older(IntPtr folder, string name, long modified)
        {
            if (Create(folder, name, FILE_READ_ATTRIBUTES | SYNCHRONIZE, Native.FILE_SHARE_ALL, FILE_OPEN,
                    FILE_SYNCHRONOUS_IO_NONALERT, 0, 0, out IntPtr there) != 0) return false;
            bool older = Query(there, out OpenInfo its) && (its.Attributes & Native.FILE_ATTRIBUTE_DIRECTORY) == 0 && its.Modified < modified;
            Native.NtClose(there);
            return older;
        }

        static string TempName() => ".~" + Guid.NewGuid().ToString("N").Substring(0, 12) + PartEnding;

        /// <summary>The same file opened once more, to read it from the drive and not from Windows' memory.</summary>
        static int Reopen(IntPtr file, out IntPtr again) =>
            Create(file, "", FILE_READ_DATA | SYNCHRONIZE, Native.FILE_SHARE_ALL, FILE_OPEN,
                FILE_SYNCHRONOUS_IO_NONALERT | FILE_NON_DIRECTORY_FILE | FILE_NO_INTERMEDIATE_BUFFERING, 0, 0, out again);

        /// <summary>Whether a file's data lies inside its record in the drive's index: it then has no whole cluster.</summary>
        bool InIndex(IntPtr file) => Query(file, out OpenInfo info) && (info.Allocated == 0 || info.Allocated % _cluster != 0);

        /// <summary>
        /// A file's data, block by block, and each block read back from the drive it was written to and compared
        /// byte for byte with what was read from the original, which is read once.  Returns null, or why the copy
        /// does not count.
        /// <para>Past the cache, a block is on the drive when its write returns, and is read back at once through the
        /// same handle.  On a spinning disk the blocks are read back in one run once all are written, and held against
        /// a checksum of each taken as it was read.  Through the cache, the file is sent to the drive first and opened
        /// once more past the cache to read it - except a file small enough to live in the drive's index, which no
        /// program can read from the drive by itself: that one is compared as Windows holds it.</para>
        /// </summary>
        string CopyData(Worker w, IntPtr source, IntPtr target, long size, bool direct, int block)
        {
            if (size == 0) return null;
            bool single = size <= block, atOnce = _verify && direct && (single || !_spinning);
            long at = 0;
            int blocks = 0, status;
            Native.IO_STATUS_BLOCK io;
            for (;;)
            {
                long from = at;
                status = NtReadFile(source, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out io, w.Data, (uint)block, &from, IntPtr.Zero);
                if (status == STATUS_END_OF_FILE) break;
                if (status != 0) return "It could not be read: " + Message(status);
                int n = (int)(long)io.Information;
                if (n == 0) break;
                if (at + n > size) return "It changed while it was copied.";
                int length = n;
                if (direct && (n & (Sector - 1)) != 0)
                {
                    // past the cache a drive takes whole sectors: the rest of the last one is zeros, cut off below
                    length = (n + Sector - 1) & ~(Sector - 1);
                    for (byte* p = w.Data + n, end = w.Data + length; p < end; p++) *p = 0;
                }
                if (_verify && !atOnce && !single)
                {
                    if (blocks == w.Hashes.Length) Array.Resize(ref w.Hashes, blocks * 2);
                    w.Hashes[blocks] = XxHash64.Hash(w.Data, n);
                }
                long to = at;
                status = NtWriteFile(target, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out io, w.Data, (uint)length, &to, IntPtr.Zero);
                if (status != 0) return "It could not be written: " + Message(status);
                if ((long)io.Information != length) return "It could not be written in full.";
#if TESTS
                AfterWriteForTests?.Invoke(target, at, length);
#endif
                if (atOnce)
                {
                    long back = at;
                    status = NtReadFile(target, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out io, w.Check, (uint)length, &back, IntPtr.Zero);
                    if (status != 0 || (long)io.Information < n || !Same(w.Data, w.Check, n)) return NotTheSame;
                    w.Checked += n;
                }
                blocks++;
                at += n;
                w.Bytes += n;
                if (n < block) break;
                _o.Pause?.Wait(_ct);
                if (_ct.IsCancellationRequested) return Stopped;
            }
            if (at != size) return "It changed while it was copied.";
            if (_verify && !atOnce)
            {
                IntPtr check = target;
                if (!direct && !(size < _tiny && InIndex(target)))
                {
                    string why = Flush(target, dataOnly: true);
                    if (why != null) return why;
                    if (Reopen(target, out check) != 0) check = target;     // (a drive that reads nothing past the cache)
                }
                try
                {
                    long back = 0;
                    for (int k = 0; k < blocks; k++)
                    {
                        long pos = back;
                        status = NtReadFile(check, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out io, w.Check, (uint)block, &pos, IntPtr.Zero);
                        int n = status == 0 ? (int)Math.Min((long)io.Information, size - back) : 0;
                        if (n <= 0) return NotTheSame;
                        if (single ? !Same(w.Data, w.Check, n) : XxHash64.Hash(w.Check, n) != w.Hashes[k]) return NotTheSame;
                        back += n;
                        w.Checked += n;
                        if (_ct.IsCancellationRequested) return Stopped;
                    }
                    if (back != size) return NotTheSame;
                }
                finally
                {
                    if (check != target) Native.NtClose(check);
                }
            }
            if (direct && (size & (Sector - 1)) != 0 && (status = SetLength(target, size)) != 0)
                return "It could not be given its length: " + Message(status);
            return null;
        }

        [DllImport("ntdll.dll")]
        internal static extern int NtFlushBuffersFileEx(IntPtr file, uint flags, void* parameters, uint parametersSize, out Native.IO_STATUS_BLOCK io);

        static bool _noFlushEx;

        string FinishWrite(IntPtr file, bool direct) =>
            _flushEach || _o.Move && !direct && _volume == IntPtr.Zero ? Flush(file, dataOnly: !_flushEach) : null;

        /// <summary>Sends what Windows still holds of a file to the drive.  <paramref name="dataOnly"/>: its data,
        /// without waiting for the drive to say that all of it is safe - the one wait at the end of a move
        /// (<see cref="Barrier"/>) covers every file before it.</summary>
        string Flush(IntPtr file, bool dataOnly)
        {
#if TESTS
            if (_o.FailFlush) file = IntPtr.Zero;
#endif
            const uint FLUSH_FLAGS_FILE_DATA_ONLY = 1;
            if (dataOnly && !_noFlushEx)
            {
                try { if (NtFlushBuffersFileEx(file, FLUSH_FLAGS_FILE_DATA_ONLY, null, 0, out _) == 0) return null; }
                catch (EntryPointNotFoundException) { _noFlushEx = true; }      // Windows 7
            }
            int status = NtFlushBuffersFile(file, out _);
            return status == 0 ? null : "The drive could not finish writing the copy: " + Message(status);
        }

        // ------------------------------------------------------------------ data stored beside a file's own

        static bool DownloadMark(string stream) =>
            string.Equals(stream, ":Zone.Identifier:$DATA", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(stream, ":SmartScreen:$DATA", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// What is stored beside a file's own data (named streams: where a download came from, a program's notes)
        /// goes with it, and is read back too.  A drive that keeps nothing beside a file (exFAT, FAT32) gets the file
        /// without it on a copy. A move cannot discard named data other than Windows' download marks.
        /// </summary>
        string CopyStreams(Worker w, IntPtr source, IntPtr target, int block)
        {
            int status = Native.NtQueryInformationFile(source, out var io, w.Check, (uint)Math.Min(block, 1 << 16), FileStreamInformation);
            if (status == STATUS_BUFFER_OVERFLOW && block > 1 << 16)
                status = Native.NtQueryInformationFile(source, out io, w.Check, (uint)block, FileStreamInformation);
            if (status != 0) return "The data stored beside the file could not be listed: " + Message(status);
            if ((long)io.Information == 0) return null;
            List<(string Name, long Size)> streams = null;
            for (byte* e = w.Check; ;)
            {
                uint next = *(uint*)e;
                int bytes = *(int*)(e + 4);
                char* text = (char*)(e + 24);
                // "::$DATA" is the file's own data, which every file has
                if (!(bytes == 14 && text[0] == ':' && text[1] == ':' && text[2] == '$'))
                    (streams ??= new List<(string, long)>()).Add((new string(text, 0, bytes / 2), *(long*)(e + 8)));
                if (next == 0) break;
                e += next;
            }
            if (streams == null) return null;
            bool lost = false;
            long counted = w.Bytes;
            foreach (var (stream, size) in streams)
            {
                if (!_streamsTo)
                {
                    if (DownloadMark(stream)) continue;
                    if (_o.Move) return "The destination cannot keep data stored beside this file (" + StreamName(stream) + ").";
                    lost = true;
                    continue;
                }
                // written and read back as a file of its size is
                bool direct = _direct && size >= _directFrom;
                const uint options = FILE_SYNCHRONOUS_IO_NONALERT | FILE_NON_DIRECTORY_FILE;
                status = Create(source, stream, FILE_READ_DATA | SYNCHRONIZE, Native.FILE_SHARE_ALL, FILE_OPEN, options, 0, 0, out IntPtr from);
                if (status != 0) return "What is stored beside it (" + StreamName(stream) + ") could not be read: " + Message(status);
                status = Create(target, stream, FILE_WRITE_DATA | FILE_READ_DATA | FILE_READ_ATTRIBUTES | SYNCHRONIZE, Native.FILE_SHARE_ALL, FILE_OPEN_IF,
                    options | (direct ? FILE_NO_INTERMEDIATE_BUFFERING : 0), 0, 0, out IntPtr to);
                try
                {
                    if (status != 0) return "What is stored beside it (" + StreamName(stream) + ") could not be written: " + Message(status);
                    string why = CopyData(w, from, to, size, direct, block);
                    w.Bytes = counted;      // (the bar counts a file's own data)
                    if (why != null) return why == NotTheSame || why == Stopped ? why : "What is stored beside it (" + StreamName(stream) + "): " + why;
                    if ((why = FinishWrite(to, direct)) != null) return why;
                }
                finally
                {
                    Close(ref from);
                    Close(ref to);
                }
            }
            if (lost) w.StreamsLost++;
            return null;
        }

        /// <summary>"notes" for ":notes:$DATA".</summary>
        static string StreamName(string stream)
        {
            string name = stream.TrimStart(':');
            int end = name.IndexOf(':');
            return end < 0 ? name : name.Substring(0, end);
        }
    }
}
