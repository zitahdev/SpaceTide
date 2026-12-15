using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Threading;
using Spacetide.Core.Duplicates;
using Spacetide.Core.Rename;
using Spacetide.Core.Scanning;

namespace Spacetide.Core
{
    internal static partial class FileErasure
    {
        internal static Target PreviewFolder(FileTree tree, int node, string path)
        {
            CheckLocalPath(path);
            var stamp = ScannedDelete.Review(tree, node, path, exactLocation: true);
            CheckFolderKind(File.GetAttributes(path));
            return new Target(path, stamp, tree.Size[node], tree.Files[node], tree.Dirs[node]);
        }

        internal static Target ReviewFolder(string path, ScannedDelete.Stamp? selected = null,
            ScanProgress progress = null, CancellationToken stop = default)
        {
            stop.ThrowIfCancellationRequested();
            path = path.TrimEnd('\\');
            CheckLocalPath(path);
            string why = Safety.WhyKept(path, folder: true);
            if (why != null) throw new IOException(why);
            if (selected is ScannedDelete.Stamp queued)
            {
                // Use the stamp from the start of this read for retries. A change before this read only
                // affects the totals on the confirmation, provided it is still the same folder.
                using var h = Open(path, 0, Native.FILE_SHARE_ALL, folder: true);
                if (!RawFiles.GetFileInformationByHandle(h, out var info)) throw new Win32Exception();
                CheckFolderKind((FileAttributes)info.Attributes);
                CheckOriginalLocation(path, h, "folder");
                var current = new ScannedDelete.Stamp(info);
                if (!queued.IdentifiesSameObject(current))
                    throw new IOException("A different folder is now at this path. Refresh the scan and select it again.");
                selected = current;
            }
            else CheckFolderKind(File.GetAttributes(path));

            var options = new ScanOptions
            {
                Path = path, LimitToFolder = true, KeepRefreshState = false, Method = ScanMethod.Enumerate, RequireCompleteListing = true,
                Metric = SizeMetric.Logical
            };
            progress ??= new ScanProgress();
            for (int attempt = 0; ; attempt++)
            {
                // Keep a private index of the names and identities accepted into this queue.
                progress.Phase = "Starting";
                Interlocked.Exchange(ref progress.Files, 0);
                Interlocked.Exchange(ref progress.Dirs, 0);
                Interlocked.Exchange(ref progress.Bytes, 0);
                Interlocked.Exchange(ref progress.Errors, 0);
                var tree = ScanEngine.Scan(options, progress, stop);
                if (tree.DeniedCount > 0 || tree.OrphanCount > 0)
                    throw new IOException("The folder could not be read in full. Review an accessible subfolder instead.");
                var reviewed = ScannedDelete.ReviewFolderRoot(tree, path);
                if (selected == null || selected.Value.Matches(reviewed)) return new Target(path, tree, reviewed);
                if (!selected.Value.IdentifiesSameObject(reviewed))
                    throw new IOException("A different folder is now at this path. Refresh the scan and select it again.");
                if (attempt != 0)
                    throw new IOException("The folder changed while SpaceTide was reviewing it. Add it again when it stops changing.");
                // A write can change the directory timestamp during the read. Retry only for the same directory.
                selected = reviewed;
            }
        }

        static void CheckFolderKind(FileAttributes attributes)
        {
            if ((attributes & FileAttributes.Directory) == 0 ||
                (attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.System)) != 0)
                throw new IOException("Choose an ordinary local folder at its original location.");
        }

        internal static IEnumerable<string> FilesInFolders(string[] folders, bool includeSubfolders)
        {
            var pending = new Stack<string>();
            for (int i = folders.Length - 1; i >= 0; i--) pending.Push(folders[i]);
            while (pending.Count > 0)
            {
                string folder = pending.Pop();
                CheckLocalPath(folder);
                CheckFolderKind(File.GetAttributes(folder));
                var entries = FolderListing.List(folder) ?? throw new IOException("Could not read " + folder);
                foreach (var entry in entries)
                {
                    if (!entry.IsFolder) yield return Path.Combine(folder, entry.Name);
                    else if (includeSubfolders && !entry.IsLink && !entry.IsCloudOnly && (entry.Attributes & Native.FILE_ATTRIBUTE_SYSTEM) == 0)
                        pending.Push(Path.Combine(folder, entry.Name));
                }
            }
        }

        internal static void CheckFolder(Target target, CancellationToken stop)
        {
            var tree = target.Folder;
            if (IgnoredPaths.Current.Block(target.Path, true) is string reason) throw new IOException(reason);
            if (tree == null) throw new IOException("Review the current folder contents before deleting it.");
            if (!target.Stamp.Matches(ScannedDelete.ReviewFolderRoot(tree, target.Path)))
                throw new IOException("The folder changed since review. Remove it from the list and add it again.");
            ScannedDelete.CheckRecycleContents(tree, tree.Root, target.Path, stop, exactLocation: true);
        }

        internal static FastDelete.Result RemoveFolder(Target target, Writer writer, FastDelete.Progress progress, CancellationToken stop)
        {
            CheckFolder(target, stop);
            var tree = target.Folder;
            Action<int, string> erase = writer == null ? null : (node, path) => writer.RemoveFromScan(tree, node, path, stop);
            return ScannedDelete.Remove(tree, tree.Root, target.Path, target.Stamp, progress, stop,
                writer == null ? FastDelete.DefaultThreads(target.Path) : 1, exactLocation: true, eraseFile: erase);
        }
    }
}
