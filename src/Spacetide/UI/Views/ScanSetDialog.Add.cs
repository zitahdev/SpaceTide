using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Spacetide.Core;

namespace Spacetide.UI.Views
{
    sealed partial class ScanSetDialog
    {
        bool IsAdding => _use is LocationUse.Add or LocationUse.Delete or LocationUse.Copy;

        /// <summary>The picker of Add in Rename, Delete and Copy / Move. After <see cref="Show"/>, its Result holds what was chosen.</summary>
        internal FindFilesDialog Search { get; private set; }

        /// <param name="copying">Items to copy or move: a folder is one item with everything in it, as for
        /// <paramref name="deleting"/>, and what a deletion would refuse can be picked too.</param>
        internal static ScanSetDialog AddItems(Window owner, string source, IEnumerable<string> listed, bool deleting, bool includeSubfolders = false,
            bool copying = false)
        {
            var state = AppState.I;
            if (source == null && state.Tree != null && state.Tree.LiveSession == null)
                source = state.BrowseTarget;
            source ??= state.Trees.Values.Where(t => t.LiveSession == null)
                .OrderByDescending(t => t.ScannedAt).FirstOrDefault()?.Target;
            if (source == null && Settings.Current.ReopenLastScan) source = Settings.Current.LastScan;
            return new ScanSetDialog(owner, null, new List<VolumeInfo>(), copying ? LocationUse.Copy : deleting ? LocationUse.Delete : LocationUse.Add,
                initialFolder: source, includeSubfolders: includeSubfolders, listed: listed);
        }

        /// <summary>Asked when folders are dropped or pasted on the Rename page: what to add from each of them.
        /// The same items to add as in the picker, without the list to find in.</summary>
        internal static ScanSetDialog AddDropped(Window owner, IList<(string Path, bool Folder)> dropped, IEnumerable<string> listed,
            FindFilesDialog.FolderUse rule) =>
            new ScanSetDialog(owner, null, new List<VolumeInfo>(), LocationUse.Add, listed: listed, dropped: dropped, dropRule: rule);

        internal bool Show() => Dialogs.ShowModal(_w) == true;

        void BuildAddPicker(DockPanel panel, string source, bool includeSubfolders, IEnumerable<string> listed,
            IList<(string Path, bool Folder)> dropped, FindFilesDialog.FolderUse dropRule)
        {
            Search = new FindFilesDialog(_w, source, listed, _use == LocationUse.Add, includeSubfolders, dropped, dropRule, _use == LocationUse.Copy);
            panel.Children.Add(Search.Body);
        }
    }
}
