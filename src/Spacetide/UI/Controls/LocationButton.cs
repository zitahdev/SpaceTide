using System.Windows;
using System.Windows.Controls;
using System.Collections.Generic;
using System.Linq;
using Spacetide.Core;
using Spacetide.UI.Views;

namespace Spacetide.UI.Controls
{
    public sealed class LocationButton : Button
    {
        static string _thisPc;
        static readonly Dictionary<string, string> DriveLabels = new Dictionary<string, string>(System.StringComparer.OrdinalIgnoreCase);
        bool _header;
        string _label;
        readonly FrameworkElement _arrow;
        internal string Target { get; private set; }

        // Only the complete set of ready local drives has this name. A single drive always keeps its own letter.
        internal static void NoteLocalDrives(List<VolumeInfo> drives)
        {
            _thisPc = ScanSet.Canonical(drives.Select(d => d.Root));
            DriveLabels.Clear();
            foreach (var drive in drives) DriveLabels[drive.Root] = drive.DisplayLabel;
        }

        static string HeaderLabel(string label)
        {
            if (label == null || label.Length != 3 || label[1] != ':' || label[2] != '\\') return label;
            DriveLabels.TryGetValue(label, out var name);
            return (string.IsNullOrWhiteSpace(name) ? "Local disk" : name) + " (" + label.Substring(0, 2) + ")";
        }

        internal static bool CoversThisPc(string target) =>
            !string.IsNullOrEmpty(target) && string.Equals(_thisPc, target, System.StringComparison.OrdinalIgnoreCase);

        internal static string Label(string target) =>
            ScanSet.IsSet(target) && CoversThisPc(target) ? Words.Get("This PC") : ScanSet.Label(target);

        readonly TextBlock _where;
        readonly FrameworkElement _icon;

        internal void UseInHeader(bool besideTrail = false)
        {
            MaxWidth = besideTrail ? 375 : double.PositiveInfinity;
            if (_header) return;
            SetResourceReference(StyleProperty, "Ghost");
            MinHeight = 0;
            MinWidth = 0;
            Padding = V.Space(4, 1, 6, 2);
            _header = true;
            _where.Text = HeaderLabel(_label);
            _icon.Visibility = _arrow.Visibility = Visibility.Collapsed;
            _where.FontSize = 15;
            var row = (DockPanel)Content;
            row.Children.Remove(_where);
            var path = new ScrollViewer { Content = _where, Focusable = false, IsHitTestVisible = false,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
            path.ScrollChanged += (s, e) =>
            {
                if (e.ExtentWidthChange != 0 || e.ViewportWidthChange != 0) path.ScrollToRightEnd();
            };
            row.Children.Add(path);
        }
        public LocationButton()
        {
            SetResourceReference(StyleProperty, typeof(Button));
            HorizontalAlignment = HorizontalAlignment.Left;
            VerticalAlignment = VerticalAlignment.Center;
            MaxWidth = 330;
            var row = new DockPanel();
            var icon = V.Icon("IcFolderOpen", 14, V.Res("Accent"));
            icon.Margin = V.Space(right: 8);
            row.Children.Add(_icon = icon);
            var arrow = V.Icon("IcChevronDown", 9, V.Res("Text2"));
            arrow.Margin = V.Space(left: 9);
            DockPanel.SetDock(arrow, Dock.Right);
            row.Children.Add(_arrow = arrow);
            _where = V.Text(Words.Get("Choose locations"), weight: FontWeights.SemiBold);
            row.Children.Add(_where);
            Content = row;
            SetTarget(null);
        }

        internal void SetTarget(string target)
        {
            Target = target;
            SetSummary(string.IsNullOrEmpty(target) ? Words.Get("Choose locations") : Label(target),
                string.IsNullOrEmpty(target) ? Words.Get("Choose folders and drives") : ScanSet.Describe(target) + "\nChoose folders and drives");
        }

        internal void SetFolder(FileTree tree, int node, System.Action<int> pick)
        {
            SetTarget(node == tree.Root ? tree.Target : tree.GetPath(node));
            ContextMenu = null;
            if (node == tree.Root) return;
            var menu = new ContextMenu();
            for (int parent = tree.Parent[node]; parent >= 0; parent = tree.Parent[parent])
            {
                int ancestor = parent;
                var item = new MenuItem { Header = tree.GetPath(ancestor) };
                item.Click += (s, e) => pick(ancestor);
                menu.Items.Add(item);
                if (parent == tree.Root) break;
            }
            ContextMenu = menu;
            ToolTip += "\nRight-click to go up to a parent folder";
        }

        internal void SetSummary(string label, string tip)
        {
            _label = label;
            _where.Text = _header ? HeaderLabel(label) : label;
            ToolTip = tip;
            System.Windows.Automation.AutomationProperties.SetName(this,
                label == "Choose locations" ? label : "Choose locations. Current selection: " + label);
        }
    }
}
