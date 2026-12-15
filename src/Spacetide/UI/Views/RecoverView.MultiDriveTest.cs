#if TESTS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Spacetide.Core;
using Spacetide.Core.Recover;

namespace Spacetide.UI.Views
{
    public partial class RecoverView
    {
        async Task<bool> CheckTwoSources(string folder, RecoverySource first, List<string> report)
        {
            // Both indexes have exactly the same record numbers. Give the second resident file different bytes.
            var scan = Spacetide.Cli.RestoreFixtures.SampleDrive(out var original);
            scan.Files.Root = "Y:";
            int record = Enumerable.Range(0, scan.Files.Count).Single(i => scan.Files.NameOf(i) == "tiny.txt");
            scan.Files.Inline[scan.Files.InlineStart[record]] ^= 1;
            var otherBytes = (byte[])original["tiny.txt"].Clone();
            otherBytes[0] ^= 1;
            string path = scan.Files.PathOf(record, out _);
            var vol = new VolumeInfo { Root = @"Y:\", Letter = 'Y', FileSystem = "NTFS", IsReady = true };
            var second = new RecoverySource(vol, new[] { Path.GetDirectoryName(path) }) { Search = DeletedSearch.From(scan) };
            try
            {
                second.Collect(CancellationToken.None);
                _sources = new[] { first, second };
                _target = ScanSet.Canonical(_sources.SelectMany(s => s.Paths));
                Locations.SetTarget(_target);
                first.ClearChecks();
                first.Restored.Clear();
                second.Bin.Items.Add(new RecycleBinList.Item { Original = path, Present = true });
                second.Bin.Items.Add(new RecycleBinList.Item { Original = @"Y:\Other\not-in-scope.txt", Present = true });
                ShowBin.IsChecked = true;
                Rebuild();
                bool bins = _shown.Count == 3 && _shown.Any(r => r.Source == second && r.BinItem.Original == path)
                    && _shown.All(r => r.BinItem.Original != @"Y:\Other\not-in-scope.txt");
                MaxRows = 2;
                Rebuild();
                var firstBinPage = _shown.Select(r => r.BinItem.Original).ToArray();
                bool binPaging = firstBinPage.Length == 2 && !Pages.Previous.IsEnabled && Pages.Next.IsEnabled;
                Pages.Next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                binPaging &= _shown.Count == 1 && !firstBinPage.Contains(_shown[0].BinItem.Original) &&
                    Pages.Previous.IsEnabled && !Pages.Next.IsEnabled;
                Pages.Previous.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                binPaging &= _shown.Select(r => r.BinItem.Original).SequenceEqual(firstBinPage);
                ShowDeleted.IsChecked = true;
                Search.Text = "tiny.txt";
                _searchDelay.Stop();
                MaxRows = 1;
                Rebuild();
                var one = _shown.Single();
                Pages.Next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var two = _shown.Single();
                bool paging = one.Source != two.Source && one.Key == two.Key && !Pages.Next.IsEnabled;
                Pages.Previous.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                paging &= _shown.Single().Source == one.Source;
                MaxRows = 20000;
                Rebuild();
                var both = _shown.ToList();
                StartCheck(both);
                await _checkTask;
                bool checkedBoth = both.Count == 2 && both.All(r => r.State == RecoverState.Whole && r.Source.HasOutcome(r.Key));
                bool destinations = IsSourceDrive(first.Volume.Root) && IsSourceDrive(second.Volume.Root) && !IsSourceDrive(folder);
                var written = await RestoreRows(both, Path.Combine(folder, "two-drives"), false);
                bool bytes = written.Restored == 2 && both.All(r => File.ReadAllBytes(r.Source.Outcomes[r.Key].Path)
                    .SequenceEqual(r.Source == first ? original["tiny.txt"] : otherBytes));
                bool folders = !second.WholeDrive && second.Candidates.All(i => second.Includes(scan.Files.PathOf(i, out _))) &&
                    !second.Includes(@"Y:\Other\outside.txt") && !second.Includes(second.Paths[0] + @"-sibling\outside.txt");
                _sources = new[] { second };
                UpdateFreeSpaceButton();
                folders &= !LostBtn.IsEnabled;
                _sources = new[] { first, second };
                Search.Text = "";
                _searchDelay.Stop();
                Rebuild();
                report.Add($"Two volumes with identical file IDs: merged bins {bins}, Recycle Bin paging {binPaging}, cross-drive paging {paging}, folder boundaries {folders}, both checked {checkedBoth}, source drives protected {destinations}, both restored byte for byte {bytes}.");
                return bins && binPaging && paging && folders && checkedBoth && destinations && bytes;
            }
            finally
            {
                if (!_sources.Contains(second)) second.ClearSearch();
            }
        }
    }
}
#endif
