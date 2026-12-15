using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Spacetide.Core;
using Spacetide.Core.Recover;

namespace Spacetide.UI.Views
{
    // Record numbers, cluster numbers and restore points belong to one volume.
    internal sealed class RecoverySource
    {
        internal readonly VolumeInfo Volume;
        internal readonly string[] Paths;
        internal readonly bool WholeDrive;
        internal readonly bool? ErasesDeleted;
        internal DeletedSearch Search;
        internal FreeSpace Free;
        internal List<int> Candidates = new List<int>(), Gone = new List<int>();
        internal int CouldBeWhole, LostPart, CheckPosition;
        internal readonly Queue<int> PriorityChecks = new Queue<int>();
        internal readonly HashSet<int> Checking = new HashSet<int>();
        internal Task CheckTask = Task.CompletedTask;
        internal int CheckedCount;
        // Common verdicts need only a flag per record for browsing. A restore checks the
        // written copy again when there is no detailed outcome to reuse.
        enum Brief : byte { Unchecked, Empty, Resident, Erased, NameOnly }
        Brief[] _simple;
        BitArray _namesOnly;
        readonly Recovery.Outcome[] _examples = new Recovery.Outcome[(int)Brief.NameOnly + 1];
        internal RecycleBinList.Result Bin = new RecycleBinList.Result();
        internal readonly Dictionary<int, Recovery.Outcome> Outcomes = new Dictionary<int, Recovery.Outcome>();
        internal readonly HashSet<int> Restored = new HashSet<int>();

        internal Recovery.Outcome ListedOutcome(int key)
        {
            if (Outcomes.TryGetValue(key, out var detailed)) return detailed;
            if (key >= 0) return _simple == null ? null : _examples[(int)_simple[key]];
            return _namesOnly != null && _namesOnly[-2 - key] ? _examples[(int)Brief.NameOnly] : null;
        }

        internal bool HasOutcome(int key) => ListedOutcome(key) != null;

        internal void RememberCheck(int key, Recovery.Outcome result)
        {
            CheckedCount++;
            var kind = Brief.Unchecked;
            if (key >= 0 && result.Proof == Proof.InRecord)
                kind = result.Bytes == 0 ? Brief.Empty : Brief.Resident;
            else if (key >= 0 && result.Proof == Proof.Erased && result.Taken == 0 && result.Copy == null &&
                     !Search.Files.Has(key, DeletedFiles.InPieces))
                kind = Brief.Erased;
            else if (key < 0 && result.What.StartsWith("only its name", StringComparison.Ordinal))
                kind = Brief.NameOnly;
            if (kind == Brief.Unchecked) { Outcomes[key] = result; return; }
            // Only proof and explanation are shared. File sizes, hashes and damage maps
            // from one file must never be offered as evidence when restoring another.
            _examples[(int)kind] ??= new Recovery.Outcome { Proof = result.Proof, What = result.What };
            if (key >= 0) (_simple ??= new Brief[Search.Files.Count])[key] = kind;
            else (_namesOnly ??= new BitArray(Search.Files.Journal.Count))[-2 - key] = true;
        }

        internal void RememberRestore(RecoverRow row, Recovery.Outcome outcome)
        {
            if (row.Found < 0 && !HasOutcome(row.Key)) CheckedCount++;
            Outcomes[row.Key] = outcome;
        }

        internal void ClearChecks()
        {
            CheckPosition = CheckedCount = 0;
            PriorityChecks.Clear();
            Checking.Clear();
            Outcomes.Clear();
            _simple = null;
            _namesOnly = null;
        }

        internal RecoverySource(VolumeInfo volume, string[] paths)
        {
            Volume = volume;
            ErasesDeleted = volume.Trim.HasValue ? TrimStatus.ErasesDeleted(volume,
                TrimStatus.WindowsSendsTrim(string.Equals(volume.FileSystem, "ReFS", StringComparison.OrdinalIgnoreCase))) : null;
            Paths = paths;
            WholeDrive = paths.Any(p => string.Equals(p.TrimEnd('\\'), volume.Root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
        }

        internal bool Includes(string path)
        {
            if (WholeDrive) return true;
            foreach (string folder in Paths)
                if (ScanSet.Contains(folder, path)) return true;
            return false;
        }

        internal delegate DeletedSearch OpenDrive(VolumeInfo volume, CancellationToken token, out string why, DeletedSearchProgress progress);

        internal string Look(CancellationToken token, DeletedSearchProgress progress, OpenDrive open)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                Search = open(Volume, token, out string why, progress);
                token.ThrowIfCancellationRequested();
                if (Search == null) return why ?? "The drive could not be searched.";
                progress.PhasePercent = -1;
                progress.Read.Phase = Words.Get("Preparing results");
                Collect(token);
                token.ThrowIfCancellationRequested();
                return null;
            }
            catch (OperationCanceledException) { ClearSearch(); return null; }
            catch (Exception ex) { ClearSearch(); return ex.Message; }
        }

        internal void Collect(CancellationToken token)
        {
            var files = Search.Files;
            Candidates = Search.Candidates(inPart: true, all: Search.Points.Points.Count > 0);
            Gone = Search.Gone();
            if (!WholeDrive)
            {
                Candidates.RemoveAll(i =>
                {
                    token.ThrowIfCancellationRequested();
                    string path = files.PathOf(i, out int kind);
                    return kind == DeletedFiles.PathLost || !Includes(path);
                });
                Gone.RemoveAll(i =>
                {
                    token.ThrowIfCancellationRequested();
                    string path = Recovery.PathOfGone(files, i, out int kind);
                    return kind == DeletedFiles.PathLost || !Includes(path);
                });
            }
            CouldBeWhole = LostPart = 0;
            foreach (int i in Candidates)
            {
                token.ThrowIfCancellationRequested();
                if (Recovery.WhyNot(files, i) == null) CouldBeWhole++;
                else if (Recovery.WhyNot(files, i, true) == null) LostPart++;
            }
        }

        internal void ClearSearch()
        {
            Search?.Dispose();
            Search = null;
            Candidates.Clear();
            Gone.Clear();
            Free = null;
            CouldBeWhole = LostPart = 0;
            ClearChecks();
            Restored.Clear();
        }
    }

    public partial class RecoverView
    {
        bool _switching;
        bool _choosing;
        internal string InitialLocations { get; set; }
        internal string SelectedLocations => _target;

        async void LoadInitialLocations()
        {
            var target = InitialLocations;
            InitialLocations = null;
            using var loading = Loading.Begin(this, Words.Get("Reading available drives"));
            var drives = await Task.Run(ScanSet.LocalDrives);
            if (_madeUp || _detached || _target != null) return;
            await SelectLocations(target, drives);
            if (_sources.Length > 0) ShowDeleted.IsChecked = true;
        }

        async void Locations_Click(object sender, RoutedEventArgs e)
        {
            if (_choosing || _switching || !_work.IsCompleted) return;
            _choosing = true;
            try
            {
                var (target, drives) = await ScanSetDialog.AskRecoveryAsync(Window.GetWindow(this), _target);
                if (target == null || !IsVisible || _detached || _switching || !_work.IsCompleted) return;
                await SelectLocations(target, drives);
            }
            finally { _choosing = false; }
        }

        static (RecoverySource[] Sources, string Missing) ResolveLocations(string target, List<VolumeInfo> drives)
        {
            var paths = new Dictionary<VolumeInfo, List<string>>();
            foreach (string path in ScanSet.Parts(target))
            {
                string real = Safety.RealPath(path) ?? path;
                string root = VolumeInfo.GetVolumeRoot(real);
                var volume = drives.FirstOrDefault(d => string.Equals(d.Root, root, StringComparison.OrdinalIgnoreCase));
                if (volume == null) return (null, path);
                if (!paths.TryGetValue(volume, out var selected)) paths[volume] = selected = new List<string>();
                selected.Add(real);
            }
            return (paths.Select(group => new RecoverySource(group.Key, ScanSet.Parts(ScanSet.Canonical(group.Value)))).ToArray(), null);
        }

        async Task SelectLocations(string target, List<VolumeInfo> drives)
        {
            if (_switching || !_work.IsCompleted || string.Equals(target, _target, StringComparison.OrdinalIgnoreCase)) return;
            _switching = true;
            Locations.IsEnabled = FindBtn.IsEnabled = false;
            try
            {
                // Resolving a junction opens its target volume, which can be busy serving another scan.
                var resolved = await Task.Run(() => ResolveLocations(target, drives));
                if (_detached || _madeUp) return;
                if (resolved.Missing != null)
                {
                    Dialogs.Info(Window.GetWindow(this), Words.Get("Choose a ready local drive or folder"), resolved.Missing);
                    return;
                }
                if (resolved.Sources.Length == 0) return;
                bool keepResults = HasSearch || _runs != null;
                SetSearchLocations(target, resolved.Sources);
                await LoadBins(_locations);
                if (_detached) return;
                if (!keepResults)
                {
                    if (!Elevation.IsAdministrator || _locations.Any(s => s.Bin.Items.Any(i => i.Present && s.Includes(i.Original)))) ShowBin.IsChecked = true;
                    else ShowDeleted.IsChecked = true;
                    Rebuild();
                }
            }
            finally { _switching = false; Locations.IsEnabled = true; FindBtn.IsEnabled = _sources.Length > 0; }
        }

        void SetSearchLocations(string target, RecoverySource[] locations)
        {
            bool keepResults = HasSearch || _runs != null;
            _locations = locations;
            _target = target;
            ShowSearchTarget();
            ShowResultLocation();
            if (!keepResults) _sources = locations;
            if (keepResults && ShowDeleted.IsChecked == true)
            {
                if (locations.Length == 1 && locations[0].WholeDrive && _sources.Any(s => s.Volume.Root == locations[0].Volume.Root))
                    ChooseResultDrive(locations[0].Volume.Root);
                if (_runs != null) RefreshScan();
                UpdateFreeSpaceButton();
            }
            else Rebuild();
        }

        void ShowSearchTarget() => Locations.SetTarget(_target);

        string _searchedTarget;
        void ShowResultLocation()
        {
            bool previous = ShowDeleted.IsChecked == true && _searchedTarget != null &&
                !string.Equals(_searchedTarget, _target, StringComparison.OrdinalIgnoreCase);
            Intro.Text = previous ? "Search again to update the results. Previous search included " + ScanSet.Label(_searchedTarget)
                                  : Words.Get("Check the Recycle Bin or look for permanently deleted files.");
            Intro.ToolTip = previous ? ScanSet.Describe(_searchedTarget) : null;
        }

        async Task DropSearch(CancellationToken stop = default)
        {
            var sources = _sources;
            _automaticChecks = false;
            _checking?.Cancel();
            LostBtn.IsEnabled = false;
            try { await _checkTask; }
            catch (OperationCanceledException) { }
            catch (Exception ex) { App.WriteCrash("file checks", ex); }   // the checks are over either way: a new search must still start
            if (!stop.IsCancellationRequested)
                foreach (var source in sources) source.ClearSearch();
            UpdateFreeSpaceButton();
        }

        async Task LoadBins(RecoverySource[] sources)
        {
            using var loading = Loading.Begin(this, Words.Get("Reading Recycle Bin items"));
            int version = ++_binVersion;
            var results = await Task.WhenAll(sources.Select(source => Task.Run(() =>
            {
                try { return (Bin: RecycleBinList.ForDrive(source.Volume.Root), Error: (string)null); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                { return (Bin: new RecycleBinList.Result(), Error: ex.Message + " (" + source.Volume.Root + ")"); }
            })));
            if (_detached || sources != BinSources || version != _binVersion) return;
            for (int i = 0; i < sources.Length; i++) sources[i].Bin = results[i].Bin;
            if (ShowBin.IsChecked == true) Rebuild();
            var errors = results.Where(result => result.Error != null).Select(result => result.Error).ToArray();
            if (errors.Length > 0) _main.Toast(string.Join("\n", errors));
        }

        bool IsSourceDrive(string folder)
        {
            string real = Safety.RealPath(folder);
            string root = VolumeInfo.GetVolumeRoot(real ?? folder);
            // by name, or the same drive through a network path back to this PC (\\localhost\c$)
            bool Same(RecoverySource s) => string.Equals(s.Volume.Root, root, StringComparison.OrdinalIgnoreCase) || VolumeInfo.IsShareOf(real ?? folder, s.Volume.Root);
            return _sources.Any(Same) || (_locations != null && _locations.Any(Same));
        }
    }
}
