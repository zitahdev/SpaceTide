using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Spacetide.Core;

namespace Spacetide.UI.Controls
{
    /// <summary>Nested folder frames. Each folder's immediate files share a tile inside their own parent.</summary>
    public sealed class FolderMapChart : CellChart
    {
        internal const int LevelCount = 7;
        internal const int DirectFiles = -3, FreeSpace = -4, Unaccounted = -5, SmallFolders = -6, FolderAllocation = -7;
        const double TitleHeight = 19, Pad = 3;
        static readonly uint[] Blues = { 0xFF172F52, 0xFF203F69, 0xFF2C5080, 0xFF385F92, 0xFF476FA5, 0xFF5A83B8, 0xFF779DD0 };
        internal static uint LevelColor(int level) => Blues[level];

        // Reuse each depth's working set across siblings and resizes. Only folders large enough to draw need a slot.
        sealed class Layer
        {
            public readonly List<Cell> Items = new List<Cell>();
            public readonly List<double> Areas = new List<double>();
            public Rect[] Boxes = Array.Empty<Rect>();
            public void InsertGroup(int kind, int count, long bytes)
            {
                if (bytes <= 0) return;
                int index = 0;
                while (index < Items.Count && Items[index].Bytes >= bytes) index++;
                Items.Insert(index, new Cell { Node = kind, Bytes = bytes, Count = count });
            }
        }

        readonly Layer[] _layers = new Layer[LevelCount];
        readonly Brush[] _levelInk = new Brush[LevelCount];
        internal static Brush LabelInk(uint color) => Theme.Contrast(color, 0xFFFFFFFF) >= 4.58 ? Brushes.White : Brushes.Black;
        long _capacity;
        internal int LevelsOverride;
        internal bool? FreeSpaceOverride;
        internal bool ClassicSpace;
        internal int Levels => LevelsOverride > 0 ? LevelsOverride : Settings.Current.FolderMapLevels;

        protected override void Layout(Size size, long now)
        {
            for (int level = 0; level < LevelCount; level++) _levelInk[level] = LabelInk((Palette ?? Blues)[level]);
            var area = new Rect(size);
            long bytes = Tree.MetricOf(Root);
            _capacity = 0;
            if ((FreeSpaceOverride ?? Settings.Current.FolderMapFreeSpace) && Tree.Metric == SizeMetric.OnDisk)
            {
                var drive = Tree.Capacity(Root);
                _capacity = drive.Total;
                if (_capacity > 0)
                {
                    long free = Math.Max(0, Math.Min(drive.Free, _capacity));
                    long used = _capacity - free;
                    bool horizontal = area.Width >= area.Height;
                    CutCapacity(ref area, FreeSpace, free, _capacity, horizontal);
                    CutCapacity(ref area, Unaccounted, used - bytes, used, horizontal);
                }
            }
            if (area.Width < Px || area.Height < Px) return;
            Cells.Add(new Cell { Node = UpNode, Parent = Root, Bytes = bytes, Box = area, Color = (Palette ?? Blues)[0] });
            if (bytes > 0) LayoutChildren(Root, area, 1, Levels);
        }

        void CutCapacity(ref Rect area, int kind, long bytes, long total, bool horizontal)
        {
            if (bytes <= 0 || total <= 0) return;
            double used = 1 - bytes / (double)total;
            double edge = horizontal ? area.X + area.Width * used : area.Y + area.Height * used;
            var tile = horizontal ? new Rect(edge, area.Y, Math.Max(0, area.Right - edge), area.Height)
                                  : new Rect(area.X, edge, area.Width, Math.Max(0, area.Bottom - edge));
            area = horizontal ? new Rect(area.X, area.Y, Math.Max(0, edge - area.X), area.Height)
                              : new Rect(area.X, area.Y, area.Width, Math.Max(0, edge - area.Y));
            if (tile.Width < Px || tile.Height < Px) return;
            uint color = ClassicSpace ? (kind == FreeSpace ? ChartAppearance.ClassicFree : ChartAppearance.ClassicOther)
                                      : (kind == FreeSpace ? 0xFFAC13B7 : 0xFF4F5464);
            Cells.Add(new Cell { Node = kind, Parent = -1, Bytes = bytes, Box = tile, Color = color });
        }

        void LayoutChildren(int folder, Rect box, int depth, int levels)
        {
            if (depth >= levels || Tree.ChildCount[folder] == 0 ||
                box.Width < 15 || box.Height < TitleHeight + 8) return;
            var inside = new Rect(box.X + Pad, box.Y + TitleHeight, box.Width - 2 * Pad, box.Height - TitleHeight - Pad);
            long total = Tree.MetricOf(folder);
            double scale = inside.Width * inside.Height / total;
            var layer = _layers[depth] ??= new Layer();
            var items = layer.Items;
            items.Clear();
            int files = 0, small = 0;
            long fileBytes = 0, smallBytes = 0, ownBytes = total;
            int end = Tree.ChildStart[folder] + Tree.ChildCount[folder];
            for (int i = Tree.ChildStart[folder]; i < end; i++)
            {
                int node = Tree.ChildList[i];
                long bytes = Tree.MetricOf(node);
                ownBytes -= bytes;
                if (!Tree.IsDir(node)) { files++; fileBytes += bytes; }
                else if (bytes > 0)
                {
                    if (bytes * scale < 25) { small++; smallBytes += bytes; }
                    else items.Add(new Cell { Node = node, Bytes = bytes });
                }
            }
            layer.InsertGroup(DirectFiles, files, fileBytes);
            layer.InsertGroup(SmallFolders, small, smallBytes);
            layer.InsertGroup(FolderAllocation, 0, ownBytes);
            layer.Areas.Clear();
            foreach (var item in items) layer.Areas.Add(item.Bytes * scale);
            if (layer.Boxes.Length < items.Count) layer.Boxes = new Rect[items.Capacity];
            TreemapChart.Squarify(layer.Areas, inside, layer.Boxes);
            for (int i = 0; i < items.Count; i++)
            {
                var child = items[i];
                var tile = layer.Boxes[i];
                if (tile.Width <= Px || tile.Height <= Px) continue;
                child.Parent = folder;
                child.Depth = depth;
                child.Box = new Rect(tile.X, tile.Y, tile.Width - Px, tile.Height - Px);
                child.Color = (Palette ?? Blues)[depth];
                Cells.Add(child);
                if (child.Node >= 0) LayoutChildren(child.Node, child.Box, depth + 1, levels);
            }
        }

        string Caption(Cell cell)
        {
            switch (cell.Node)
            {
                case UpNode: return NameOf(Root);
                case DirectFiles: return cell.Count == 1 ? "[1 file]" : $"[{cell.Count:N0} files]";
                case SmallFolders: return cell.Count == 1 ? "1 smaller folder" : $"{cell.Count:N0} smaller folders";
                case FolderAllocation: return "Folder overhead";
                case FreeSpace: return "Free space";
                case Unaccounted: return "Unaccounted space";
                default: return NameOf(cell.Node);
            }
        }

        double Share(Cell cell)
        {
            long denominator = cell.Parent < 0 ? _capacity : Tree.MetricOf(cell.Parent);
            return denominator > 0 ? cell.Bytes / (double)denominator : 0;
        }

        protected override string HoverText(Cell cell) => Caption(cell) + "   " + Format.Bytes(cell.Bytes) +
            " (" + Share(cell).ToString("0.0%") + (cell.Parent < 0 ? " of drive)" : " of parent)");

        protected override int BrowsableNode(Cell cell) => cell.Node < UpNode ? cell.Parent : base.BrowsableNode(cell);

        protected override void DrawOver(DrawingContext dc)
        {
            if (!ShowNames) return;
            foreach (var cell in Cells)
            {
                var box = cell.Box;
                if (box.Width < 37 || box.Height < TitleHeight) continue;
                Brush ink = cell.Parent < 0 && cell.Node != UpNode ? LabelInk(cell.Color) : _levelInk[cell.Depth];
                double x = box.X + 4;
                if (box.Width >= 59 && cell.Parent >= 0)
                {
                    bool file = cell.Node == DirectFiles;
                    DrawIcon(dc, file ? "IcFile" : cell.Node == UpNode && Tree.Capacity(Root).Total > 0 ? "IcDrive" : "IcFolder",
                        x, box.Y + 3, 13, file ? ink : Visuals.FolderBrush);
                    x += 17;
                }
                string caption = Caption(cell) + "  (" + Share(cell).ToString("0.0%") + ")";
                dc.DrawText(Line(caption, 11.5, ink,
                    box.Right - x - 2, cell.Depth == 0), new Point(x, box.Y + 1));
            }
        }

#if TESTS
        internal IEnumerable<(int Node, int Parent, int Depth, int Count, long Bytes, Rect Box)> Tiles()
        {
            foreach (var c in Cells) yield return (c.Node, c.Parent, c.Depth, c.Count, c.Bytes, c.Box);
        }
#endif
    }
}
