using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Spacetide.Core;
using Spacetide.Core.Duplicates;

namespace Spacetide.UI.Views
{
    public partial class DuplicatesView
    {
        // The search owns its groups. The dispatcher owns these rows and can keep selections while more copies arrive.
        sealed class LiveResults
        {
            public readonly ObservableCollection<DupRow> Rows = new ObservableCollection<DupRow>();
            readonly ConcurrentQueue<(DupFile First, DupFile Copy)> _pending = new ConcurrentQueue<(DupFile, DupFile)>();
            readonly Dictionary<DupFile, DupRow> _headers = new Dictionary<DupFile, DupRow>();
            long _wasted;

            public void Found(DupFile first, DupFile copy, bool newSet, DuplicateSafety safety, FileTree tree)
            {
                if (newSet) first.ProgramFile = safety.ProgramFile(tree, first);
                copy.ProgramFile = safety.ProgramFile(tree, copy);
                _pending.Enqueue((first, copy));
            }

            public void Drain(DuplicatesView view, bool finishing = false, int limit = 256)
            {
                if (_pending.IsEmpty) return;
                if (finishing) limit = int.MaxValue;
                var additions = new Dictionary<DupFile, List<DupFile>>();
                while (limit-- > 0 && _pending.TryDequeue(out var pair))
                {
                    if (!additions.TryGetValue(pair.First, out var copies)) additions[pair.First] = copies = new List<DupFile>();
                    copies.Add(pair.Copy);
                }
                foreach (var entry in additions)
                {
                    var first = entry.Key;
                    var copies = entry.Value;
                    if (!_headers.TryGetValue(first, out var header))
                    {
                        var group = new DuplicateGroup { Size = first.Size };
                        group.Files.Add(first);
                        header = new DupRow { IsHeader = true, Group = group };
                        _headers.Add(first, header);
                        view._groups.Add(group);
                        if (!finishing)
                        {
                            Rows.Add(header);
                            Rows.Add(view.FileRow(group, first));
                        }
                    }
                    var g = header.Group;
                    if (finishing) { g.Files.AddRange(copies); continue; }   // ShowResults builds the final rows once
                    int insert = Rows[Rows.Count - 1].Group == g ? Rows.Count : Rows.IndexOf(header) + 1 + g.Files.Count;
                    g.Files.AddRange(copies);
                    foreach (var file in copies) Rows.Insert(insert++, view.FileRow(g, file));
                    header.UpdateHeader(g.Files.Any(f => f.ProgramFile));
                    _wasted += copies.Count * g.Size;
                }
                if (finishing) return;
                view.ShowState(true);
                view.ResultSummary.Text = $"{_headers.Count:N0} {(_headers.Count == 1 ? "set" : "sets")} so far, {Format.Bytes(_wasted)} in extra copies";
                if (view._ticked > 0) view.UpdateSelection();
            }
        }
    }
}
