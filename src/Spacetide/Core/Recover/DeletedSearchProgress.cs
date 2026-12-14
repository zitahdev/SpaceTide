using System.Collections.Generic;
using System.Threading;
using Spacetide.Core.Scanning;

namespace Spacetide.Core.Recover
{
    /// <summary>One drive's progress. Readers publish at the end of a block or folder, never per record.</summary>
    internal sealed class DeletedSearchProgress
    {
        internal const string IndexPhase = "Reading records";
        internal double Fraction => Read.Phase == IndexPhase ? Read.Fraction : PhasePercent / 100.0;
        internal readonly ScanProgress Read = new ScanProgress();
        internal readonly struct Preview
        {
            internal readonly string Name;
            internal readonly int Record;
            internal readonly long Bytes, Modified;
            internal Preview(DeletedFiles files, int i)
            {
                Name = files.NameOf(i);
                Record = files.Record[i];
                Bytes = files.Size[i];
                Modified = files.Modified[i];
            }
        }

        // Folder membership and recovery status depend on other records. Only preview names for whole drives.
        const int Limit = 128;
        readonly bool _preview;
        readonly List<Preview> _names = new List<Preview>();
#if TESTS
        internal System.Action IndexBlockForTest;   // lets the window trial hold a drive partway through its index
#endif
        internal int Version;
        internal volatile string LatestName;
        // Only the phase used for the index has a byte total. Later phases report their own units of work.
        internal volatile int PhasePercent = -1;
        volatile bool _full;
        internal DeletedSearchProgress(bool preview) { _preview = preview; }

        internal void Found(DeletedFiles files, int start)
        {
            if (files == null || start == files.Count) return;
            Interlocked.Add(ref Read.Files, files.Count - start);
            if (!_preview) return;
            for (int i = files.Count - 1; i >= start; i--)
                if ((files.Flags[i] & DeletedFiles.IsFolder) == 0) { LatestName = files.NameOf(i); break; }
            if (_full) return;
            lock (_names)
            {
                int previous = _names.Count;
                for (int i = start; i < files.Count && _names.Count < Limit; i++)
                    if ((files.Flags[i] & DeletedFiles.IsFolder) == 0) _names.Add(new Preview(files, i));
                _full = _names.Count == Limit;
                if (previous != _names.Count) Interlocked.Increment(ref Version);
            }
        }

        internal Preview[] Names() { lock (_names) return _names.ToArray(); }

        internal void Retry()
        {
            lock (_names) { _names.Clear(); _full = false; Interlocked.Increment(ref Version); }
            LatestName = null;
            PhasePercent = -1;
            Interlocked.Exchange(ref Read.BytesRead, 0);
            Interlocked.Exchange(ref Read.Files, 0);
            Read.Phase = "Retrying through the volume";
        }
    }
}
