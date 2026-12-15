using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Spacetide.Core;

namespace Spacetide.UI.Controls
{
    // The same chart controls as Explore, rendered against a small, in-memory folder.
    internal sealed class ChartPreview : Border
    {
        static readonly Lazy<FileTree> Sample = new Lazy<FileTree>(BuildSample);
        readonly ChartKind _kind;
        IFolderChart _chart;
        StackPanel _key;

        public ChartPreview(ChartKind kind)
        {
            _kind = kind;
            Width = 318;
            Height = 166;
            Padding = new Thickness(6);
            SetResourceReference(CornerRadiusProperty, "Radius6");
            IsHitTestVisible = false;
            SetResourceReference(BackgroundProperty, "SegmentHostBg");
            AutomationProperties.SetName(this, Charts.Of(kind).Name + " preview using sample files");
            IsVisibleChanged += (s, e) => { if (!IsVisible) _onScreen = false; };
        }

        bool _onScreen;

        internal void ShowInViewport(ScrollViewer scroll, bool browsing)
        {
            bool visible = IsVisible && IsArrangeValid && ActualHeight > 0 && scroll.IsAncestorOf(this);
            if (visible && !browsing)
            {
                double y = TranslatePoint(new Point(), scroll).Y;
                visible = y < scroll.ViewportHeight && y + ActualHeight > 0;
            }
            if (_onScreen == visible) return;
            _onScreen = visible;
            if (visible) Update();
        }

        internal void Update()
        {
            if (!_onScreen) return;
            var tree = Sample.Value;
            if (_chart == null)
            {
                _chart = CreateChart(_kind);
                var pane = new DockPanel { Width = 540, Height = 270 };
                _key = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                DockPanel.SetDock(_key, Dock.Bottom);
                pane.Children.Add(_key);
                pane.Children.Add((FrameworkElement)_chart);
                Child = new Viewbox { Child = pane };
                _chart.SetData(tree, tree.Root);
            }
            _chart.ShowNames = Settings.Current.ChartNames;
            Settings.Current.Appearance(_kind).ApplyTo(_chart);
            _key.Children.Clear();
            if (_chart is TreemapChart map && Settings.Current.TreemapLegend)
            {
                void Chip(string label, uint color)
                {
                    _key.Children.Add(new Border { Width = 10, Height = 10, Margin = new Thickness(10, 0, 4, 0),
                        Background = new SolidColorBrush(Visuals.FromArgb(color)) });
                    _key.Children.Add(new TextBlock { Text = label, Foreground = Theme.Text, FontSize = 14 });
                }
                if (map.ByExtension)
                    foreach (var item in map.ExtensionLegend(tree, tree.Root).Take(4)) Chip(item.Name, TreemapChart.BranchColour(item.Slot));
                else if (map.Mode == ColorMode.Type)
                    foreach (var category in FileTypes.All.Take(4)) Chip(FileTypes.ShortName(category), Settings.Current.Treemap.TypeColour(category));
                else if (map.Mode == ColorMode.Age)
                    for (int i = 0; i < 4; i++) Chip(FileTypes.AgeBucketNames[i], Settings.Current.Treemap.AgeColour(i));
                else
                    for (int i = 0; i < 4; i++) Chip(tree.GetName(tree.ChildList[tree.ChildStart[tree.Root] + i]), TreemapChart.BranchColour(i));
            }
        }

        internal static IFolderChart CreateChart(ChartKind kind)
        {
            switch (kind)
            {
                case ChartKind.Pie3D:
                case ChartKind.Pie:
                case ChartKind.Sunburst: return new SunburstChart();
                case ChartKind.Treemap: return new TreemapChart { ExploreMode = true };
                case ChartKind.Icicle: return new IcicleChart();
                case ChartKind.Bars: return new BarsChart();
                case ChartKind.Bubbles: return new BubbleChart();
                case ChartKind.Flow: return new FlowChart();
                case ChartKind.Squares: return new SquaresChart();
                case ChartKind.Scatter: return new ScatterChart();
                case ChartKind.Cloud: return new CloudChart();
                case ChartKind.Timeline: return new SpreadChart { By = Spread.When };
                case ChartKind.Sizes: return new SpreadChart { By = Spread.Size };
                case ChartKind.Kinds: return new SpreadChart { By = Spread.Kind };
                case ChartKind.FolderMap: return new FolderMapChart();
                default: throw new ArgumentOutOfRangeException(nameof(kind));
            }
        }

        static FileTree BuildSample()
        {
            var b = new TreeBuilder(160, 2048, false);
            int root = b.AddNode(-1, "Sample drive", NodeFlags.Directory);
            string[] folders = { "Photos", "Projects", "Movies", "Music", "Documents", "Archives" };
            string[] files = { "Coast.jpg", "Budget.xlsx", "Clip.mp4", "Song.flac", "Notes.pdf", "Backup.zip" };
            var today = DateTime.UtcNow;
            for (int i = 0; i < folders.Length; i++)
            {
                int parent = b.AddNode(root, folders[i], NodeFlags.Directory);
                for (int depth = 0; depth < 5; depth++)
                {
                    for (int f = 0; f < 3; f++)
                    {
                        int id = b.AddNode(parent, files[(i + f) % files.Length], NodeFlags.None);
                        b.Size[id] = b.Alloc[id] = (long)(9 - i) << (12 + (i * 3 + f * 4 + depth) % 14);
                        b.Modified[id] = today.AddDays(-(i * 47 + depth * 13 + f * 3)).ToFileTimeUtc();
                    }
                    if (depth < 4) parent = b.AddNode(parent, folders[(i + depth + 1) % folders.Length], NodeFlags.Directory);
                }
            }
            var tree = FileTree.Build(b, root, "Sample drive");
            tree.VolumeRoot = tree.RootPath;
            tree.VolumeFreeBytes = tree.MetricOf(root) / 4;
            tree.VolumeTotalBytes = tree.MetricOf(root) + tree.VolumeFreeBytes * 3 / 2;
            return tree;
        }
    }
}
