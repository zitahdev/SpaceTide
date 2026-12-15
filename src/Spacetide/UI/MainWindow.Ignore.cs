using System.Collections.Generic;
using System.Linq;
using Spacetide.Core;
using Spacetide.UI.Views;

namespace Spacetide.UI
{
    public partial class MainWindow
    {
        internal bool Ignore(IEnumerable<string> paths)
        {
            var before = Settings.Current.Exclusions;
            var next = new IgnoredPaths(before.Paths.Concat(paths));
            int added = next.Paths.Length - before.Paths.Length;
            if (added == 0)
            {
                Toast(Words.Get("No new paths to ignore. See Settings → Ignore list."));
                return false;
            }
            if (!SetExclusions(next)) return false;
            Toast($"Added {ToolList.Count(added, "path", "paths")} to Settings → Ignore list");
            return true;
        }

        internal bool SetExclusions(IgnoredPaths rules)
        {
            var settings = Settings.Current;
            var previous = settings.Exclusions;
            settings.Exclusions = rules;
            if (!settings.TrySave())
            {
                settings.Exclusions = previous;
                settings.Apply();
                Toast(Words.Get("Could not save the ignore list. Your previous list is still in use."));
                return false;
            }
            AppState.I.ApplyExclusions();
            foreach (var page in _views.Values.ToArray())
            {
                if (page is CopyView copy) copy.ExclusionsChanged();
                if (page is DeleteFilesView delete) delete.ExclusionsChanged();
                if (page is RenameView rename) rename.ExclusionsChanged();
                if (page is DuplicatesView duplicates) duplicates.ExclusionsChanged(previous);
                if (page is GrowthView growth) growth.Refilter();
                if (page is RecoverView recover) recover.ExclusionsChanged();
                if (page is CleanupView cleanup) cleanup.ExclusionsChanged();
            }
            return true;
        }
    }
}
