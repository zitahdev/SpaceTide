using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Spacetide.Core;
using Spacetide.Core.Scanning;
using Mode = Spacetide.Core.FileCompression.Mode;

namespace Spacetide.Cli
{
    static partial class Fixtures
    {
        static void CompressionFixture(StringBuilder sb, string root)
        {
            Directory.CreateDirectory(root);
            var volume = VolumeInfo.ForPath(root);
            if (!volume.IsNtfs) { sb.AppendLine("Compression requires a local NTFS test folder."); return; }
            FileTree Scan() => DirectoryScanner.Scan(root, volume, 2, new ScanProgress(), CancellationToken.None,
                SizeMetric.OnDisk, 7, requireCompleteListing: true);
            FileCompression.Plan Review(FileTree t, params int[] nodes) => FileCompression.Review(t, nodes, true, CancellationToken.None);
            FileCompression.Result Apply(FileCompression.Plan plan, Mode mode, CancellationToken token = default)
            {
                var result = new FileCompression.Result();
                FileCompression.Run(plan, mode, result, token);
                sb.AppendLine($"{mode} changed {result.Changed}, saved {result.Released}, skipped {result.Skipped}, failed {result.Failed} " +
                    string.Join(" ", result.Notes));
                return result;
            }
            var data = new byte[2 * 1024 * 1024 + 41];
            for (int i = 0; i < data.Length; i++) data[i] = (byte)(i % 251);
            string path = Path.Combine(root, "sample.dat");
            File.WriteAllBytes(path, data);
            FileCompression.Plan Single()
            {
                var tree = Scan();
                return Review(tree, tree.FindByPath(path));
            }
            foreach (var mode in new[] { Mode.Ntfs, Mode.Xpress4K, Mode.Xpress8K, Mode.Xpress16K, Mode.Lzx })
            {
                var reduced = Apply(Single(), mode);
                Check(sb, reduced.Changed == 1 && File.ReadAllBytes(path).SequenceEqual(data), mode + " compresses in place without changing file data");
                var repeat = Apply(Single(), Mode.Sparse);
                Check(sb, !repeat.Touched && repeat.Skipped == 1, mode + " stays compressed when Sparsify skips it");
                var restored = Apply(Single(), Mode.Remove);
                Check(sb, restored.Changed == 1 && File.ReadAllBytes(path).SequenceEqual(data) &&
                    (File.GetAttributes(path) & FileAttributes.Compressed) == 0, mode + " decompresses without changing file data");
            }
            var noZeros = Apply(Single(), Mode.Sparse);
            Check(sb, noZeros.Skipped == 1 && !File.GetAttributes(path).HasFlag(FileAttributes.SparseFile), "Sparsify leaves a dense file unchanged");
            Array.Clear(data, 65536, 65536 * 30);
            data[1048576 - 1] = 1;
            data[1048576] = 1;
            File.WriteAllBytes(path, data);
            var sparse = Apply(Single(), Mode.Sparse);
            Check(sb, sparse.Changed == 1 && sparse.Released > 0 && File.GetAttributes(path).HasFlag(FileAttributes.SparseFile) &&
                File.ReadAllBytes(path).SequenceEqual(data), "Sparsify preserves nonzero bytes at block boundaries, the file length and the last partial block");
            string sub = Directory.CreateDirectory(Path.Combine(root, "Nested")).FullName;
            string other = Path.Combine(sub, "other.dat");
            File.WriteAllBytes(other, data);
            var t = Scan();
            var all = Review(t, t.Root, t.FindByPath(other));
            Check(sb, all.Files.Count == 2 && FileCompression.Review(t, new[] { t.Root }, false, CancellationToken.None).Files.Count == 1,
                "Compression counts overlapping selections once and respects the subfolder option");
            var plan = Review(t, t.FindByPath(other));
            using (File.Open(other, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var locked = Apply(plan, Mode.Sparse);
                Check(sb, locked.Failed == 1 && !locked.Touched, "An open file cannot be sparsified");
            }
            var hidden = new bool[t.Count];
            hidden[t.FindByPath(other)] = true;
            var filtered = t.WithHidden(hidden);
            Check(sb, Review(filtered, filtered.Root).Files.SequenceEqual(new[] { t.FindByPath(path) }),
                "Folder compression respects the current Explore filter");
            File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
            try
            {
                var mixed = Scan();
                var subset = Review(mixed, mixed.FindByPath(path), mixed.FindByPath(other));
                Check(sb, subset.Skipped == 1 && subset.Files.SequenceEqual(new[] { mixed.FindByPath(other) }),
                    "A read-only selection does not block other files");
            }
            finally { File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly); }
            File.AppendAllText(other, "changed");
            var stale = Apply(plan, Mode.Sparse);
            Check(sb, stale.Failed == 1 && !stale.Touched && File.ReadAllText(other).EndsWith("changed"), "A changed file fails closed before sparsifying");
            Check(sb, Apply(all, Mode.Ntfs, new CancellationToken(true)).Stopped, "Stop cancels compression before the first file");
        }
    }
}
