using System;
using System.Collections.Generic;
using System.Linq;
using Spacetide.Core;
using Spacetide.Core.Copy;
using Spacetide.UI.Views;

namespace Spacetide.UI
{
    /// <summary>The file tool and the Explorer window report the same work, including partial moves.</summary>
    internal static class CopyStatus
    {
        /// <summary>What a file counts for on the bar beside its bytes: making one takes about as long as writing this
        /// much (measured: some 12,000 small files a second where data goes at 2 GB/s).</summary>
        const long FileWeight = 128 << 10;

        internal static (string Title, double Fraction, string Count, string Speed) Read(CopyPlan plan, CopyProgress progress, TimeSpan active)
        {
            long files = progress.Files(), bytes = progress.Bytes(), total = plan.Files + plan.Kept;
            if (progress.Phase == 3)
                return ("Removing the originals", -1, $"{progress.Removed():N0} of {ToolList.Count(files, "file", "files")}", "");
            double seconds = Math.Max(0.05, active.TotalSeconds);
            string speed = bytes / seconds >= 1 << 20 ? $"{Format.Bytes((long)(bytes / seconds))}/s" : files > 0 ? $"{files / seconds:N0} files/s" : "";
            double fraction = (bytes + (double)files * FileWeight) / Math.Max(1, plan.Bytes + (double)total * FileWeight);
            string title = progress.Phase == 2 ? Words.Get("Finishing") : plan.Move ? Words.Get("Moving") : Words.Get("Copying");
            string count = $"{files:N0} of {ToolList.Count(total, "file", "files")} · {Format.Bytes(bytes)} of {Format.Bytes(plan.Bytes)}";
            return (title, plan.WholeFolders > 0 && total == 0 ? -1 : Math.Min(1, fraction), count, speed);
        }

        internal static (string Summary, string Details) Describe(CopyResult r, TimeSpan took)
        {
            bool move = r.Move;
            long gone = r.Moved + r.Removed;
            string done = move
                ? "Moved " + (gone == 0 && r.FoldersMoved > 0 ? ToolList.Count(r.FoldersMoved, "folder", "folders")
                    : ToolList.Count(gone, "file", "files") + (r.FoldersMoved > 0 ? " and " + ToolList.Count(r.FoldersMoved, "whole folder", "whole folders") : ""))
                : "Copied " + ToolList.Count(r.Files, "file", "files");
            if (r.Bytes > 0) done += " (" + Format.Bytes(r.Bytes) + ")";
            done += " in " + Format.Duration(took);
            if (r.Verified && r.Files > 0 && r.Checked > 0) done += r.Files == 1 ? ", read back from the drive" : ", each read back from the drive";
            done = (r.Stopped ? "Stopped. " : "") + done + ".";
            var notes = new List<string>();
            if (r.Skipped > 0) notes.Add(ToolList.Count(r.Skipped, "file was", "files were") + " already there and left as " + (r.Skipped == 1 ? "it is." : "they are."));
            if (r.Kept > 0)
                notes.Add(ToolList.Count(r.Kept, "original was", "originals were") + " copied but not removed: a program has " +
                          (r.Kept == 1 ? "it" : "them") + " open, or " + (r.Kept == 1 ? "it" : "they") + " changed meanwhile.");
            if (r.LinksLeft > 0) notes.Add(ToolList.Count(r.LinksLeft, "link to another folder was", "links to other folders were") + " not followed.");
            if (r.StreamsLost > 0)
                notes.Add(ToolList.Count(r.StreamsLost, "file", "files") + " lost data stored beside " + (r.StreamsLost == 1 ? "it" : "them") +
                          ", which the drive written to cannot keep.");
            if (r.DatesLeft > 0) notes.Add(ToolList.Count(r.DatesLeft, "copy", "copies") + " could not be given the original's dates.");
            if (r.Failed == 0 && r.Kept == 0 && r.StreamsLost == 0)
                return (done + (notes.Count > 0 ? " " + string.Join(" ", notes) : ""), null);
            var errors = new List<string>(r.Errors.Take(12).Select(error => error.Replace("\n", "\n    ")));
            if (r.ErrorCount > errors.Count) errors.Add($"… and {r.ErrorCount - errors.Count:N0} more.");
            string failed = r.Failed == 0 ? "" :
                ToolList.Count(r.Failed, "item", "items") + " could not be " + (move ? "moved" : "copied") + (move ? ", and stayed where " + (r.Failed == 1 ? "it was." : "they were.") : ".");
            return (r.Failed > 0 ? failed : done,
                string.Join("\n\n", new[] { r.Failed > 0 ? done : null }.Concat(notes).Concat(errors).Where(text => !string.IsNullOrEmpty(text))));
        }
    }
}
