using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Spacetide.Core;
using Spacetide.Core.Organize;

namespace Spacetide.UI.Views
{
    internal partial class CopyView
    {
        // A move chosen in the results, or a move with a folder rule, keeps the organizer's
        // protected-file checks, exact destinations, no-overwrite policy and undo journal.
        async Task MoveWithPreview(string target, WorkPause pause, CancellationTokenSource stop)
        {
            var rule = new MoveRule
            {
                Destination = target, KeepStructure = !Here && KeepFolders.IsChecked == true,
                Subfolders = MoveRule.Pattern(SortBy, Pattern.Text)
            };
            var clash = MoveClash.Choices[0].IsChecked == true ? ClashMode.Skip : ClashMode.AddNumber;
            var apps = AppState.I.Apps.All.Where(a => !string.IsNullOrEmpty(a.DiskFolder)).Select(a => (a.DiskFolder, a.Name)).ToList();
            string Protected(string path) => Safety.CannotOrganize(path, apps);
            var scan = Picked.Results as ScanFiles;
            // WPF owns SelectedItems. Snapshot just the selection, or use the virtual rows directly.
            IList rows = Picked.BatchRows is ScanRows all ? all : Picked.Batch<Item>().ToArray();
            bool folders = Picked.BatchFolders != 0;
            var token = stop.Token;
            const int group = 65536;
            int count = rows.Count, at = 0;
            string common = null;
            List<Source> contents = null;
            string[] roots = null;
            int Node(int index) => rows is ScanRows entries ? entries.Node(index) : ((Item)rows[index]).Node;

            IEnumerable<string> Parents()
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    int n = Node(i);
                    yield return n >= 0 ? FileTree.FolderOf(scan.Tree.GetPath(n)) : Path.GetDirectoryName(((Item)rows[i]).Path);
                }
                if (contents != null)
                    foreach (var file in contents) yield return file.Dir;
            }

            Plan Next()
            {
                token.ThrowIfCancellationRequested();
                scan?.Check();
                int start = at, end = at + Math.Min(group, count - at);
                var sources = new List<Source>(end - start);
                for (; at < Math.Min(end, rows.Count); at++)
                {
                    if ((at & 255) == 0) token.ThrowIfCancellationRequested();
                    int n = Node(at);
                    sources.Add(n >= 0 ? Source.FromNode(scan.Tree, n) : ReadFile(((Item)rows[at]).Path));
                }
                if (scan != null) Organizer.Refresh(sources);
                for (; at < end; at++) sources.Add(contents[at - rows.Count]);
                token.ThrowIfCancellationRequested();
                scan?.Check();
                var plan = Organizer.Move(sources, rule, clash, Organizer.World.Real(Protected), start, count, common);
                if (plan.Problem != null) throw new IOException(plan.Problem);
                return plan;
            }

            Plan first;
            using (var checking = _main.ShowBusy("copy", Words.Get("Checking where files will go"), stop.Cancel, Words.Get("Stop"), holdsResults: false))
                first = await Task.Run(() =>
                {
                    scan?.Check();
                    if (folders)
                    {
                        var batch = WithoutCovered(rows.Cast<Item>());
                        roots = batch.Where(item => item.IsFolder).Select(item => item.Path).ToArray();
                        foreach (string folder in roots)
                        {
                            var attributes = File.GetAttributes(Organizer.Long(folder));
                            if ((attributes & FileAttributes.ReparsePoint) != 0)
                                throw new IOException("Choose the original folder instead of a link.\n" + folder);
                        }
                        contents = Organizer.FilesIn(roots, true, "", int.MaxValue, out _, token);
                        rows = batch.Where(item => !item.IsFolder).ToArray();
                        count = checked(rows.Count + contents.Count);
                    }
                    if (rule.KeepStructure)
                    {
                        common = Organizer.CommonFolder(Parents());
                        if (common == null && count > 0)
                            throw new IOException(Words.Get("These files have no common parent. Choose files on one drive or turn off Keep folder structure."));
                    }
                    return Next();
                }, token);
            token.ThrowIfCancellationRequested();
            scan?.Check();
            if (!first.CanApply && at == count)
            {
                string reason = first.Steps.FirstOrDefault(s => s.Note.Length > 0)?.Note;
                Dialogs.Info(_main, Words.Get("No files to move"), reason ?? "No files would change folders.");
                return;
            }

            string what = ToolList.Count(count, "file", "files");
            string where = target.Length == 0 ? Words.Get("in their current folders") : "to " + target;
            string details = at < count
                ? $"Reviewing the first {at:N0} of {count:N0} files. All groups will be checked and moved {where}. "
                : $"{ToolList.Count(first.Ready, "file", "files")} ({Format.Bytes(first.Order.Sum(s => s.From.Size))}) will move {where}. ";
            if (at == count && first.Ready < count) details += $"{count - first.Ready:N0} will stay in place. ";
            if (rule.Subfolders.Length > 0) details += "Subfolders follow " + rule.Subfolders + ". ";
            details += clash == ClashMode.Skip ? Words.Get("Existing names are skipped.") : Words.Get("Duplicate names get a number.");
            var preview = first.Steps.Select(s => s.From.Path + "  →  " +
                (s.Status == StepStatus.Ready ? s.To : s.Note.Length == 0 ? "No change" : s.Note)).ToArray();
            if (!Dialogs.Confirm(_main, Words.Get("Review move"), details, "Move " + (at == count ?
                ToolList.Count(first.Ready, "file", "files") : what), review: true, paths: preview, pathAt: i => first.Steps[i].From.Path)) return;
            token.ThrowIfCancellationRequested();
            scan?.Check();

            var progress = new OrganizeRun.Progress();
            var removed = scan == null ? null : new BitArray(scan.Tree.Count);
            var completed = new List<string>();
            var issues = new List<string>();
            int checkedFiles = 0;
            IEnumerable<Step> Moves()
            {
                var plan = first;
                while (true)
                {
                    if (token.IsCancellationRequested) yield break;
                    if (target.Length > 0 && AppData.IsHeld(target))
                        throw new IOException(Words.Get("Recover is searching that drive. Finish recovery before moving files there."));
                    foreach (var step in plan.Order)
                    {
                        if (token.IsCancellationRequested) yield break;
                        yield return step;
                        if (step.Status == StepStatus.Done && step.Note.Length == 0)
                        {
                            if (step.From.Node >= 0) removed[step.From.Node] = true;
                            else if (contents == null || _queue.ContainsKey(step.From.Path)) completed.Add(step.From.Path);
                        }
                        else if (issues.Count < 10) issues.Add(step.From.Path + "\n" + step.Note);
                    }
                    Interlocked.Exchange(ref checkedFiles, at);
                    if (at == count || token.IsCancellationRequested) yield break;
                    plan = Next();
                }
            }

            string error = null;
            try
            {
                using var busy = _main.ShowBusy("copy", "Moving " + what, stop.Cancel, Words.Get("Stop"), pause: pause);
                using var tick = Every(150, () =>
                {
                    int done = Math.Max(Volatile.Read(ref checkedFiles), progress.Done + progress.Failed);
                    busy.Update(null, done / (double)count, $"{progress.Done:N0} moved of {count:N0}\n{progress.Current}");
                });
                await Task.Run(() => WorkPause.Run(pause, () =>
                    OrganizeRun.ApplySteps(Moves(), "Moved " + what, progress, token)));
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception ex) { error = ex.Message; }
            if (progress.Done > 0)
            {
                foreach (string path in completed) _queue.Remove(path);
                if (scan != null)
                {
                    scan.Remove(removed);
                    if (scan.Count == 0) Picked.Results = null;
                }
                if (folders && progress.Done == count && issues.Count == 0)
                    foreach (string folder in roots) _queue.Remove(folder);
                if (!_main.IsClosed && AppState.I.Tree != null) _main.RefreshAfterFileChanges();
            }
            if (_main.IsClosed) return;
            var summary = (stop.IsCancellationRequested ? "Stopped. " : "") + $"Moved {progress.Done:N0} of {count:N0} files.";
            if (progress.Done > 0) summary += " Undo is available in Settings.";
            if (error != null) issues.Insert(0, error);
            if (issues.Count == 0) _main.Toast(summary);
            else Dialogs.Info(_main, summary, string.Join("\n\n", issues), review: true);
        }

        static Source ReadFile(string path)
        {
            var file = new FileInfo(Organizer.Long(path));
            if (!file.Exists) throw new IOException("The file is no longer available.\n" + path);
            const FileAttributes hidden = FileAttributes.Hidden | FileAttributes.System;
            return new Source
            {
                Path = path, Kind = FileTypes.OfName(file.Name), Size = file.Length,
                Created = file.CreationTimeUtc.ToFileTimeUtc(), Modified = file.LastWriteTimeUtc.ToFileTimeUtc(),
                HiddenSystem = (file.Attributes & hidden) == hidden,
                Reparse = (file.Attributes & FileAttributes.ReparsePoint) != 0,
                CloudOnly = (file.Attributes & (FileAttributes.Offline | (FileAttributes)Native.FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS |
                    (FileAttributes)Native.FILE_ATTRIBUTE_RECALL_ON_OPEN)) != 0
            };
        }
    }
}
