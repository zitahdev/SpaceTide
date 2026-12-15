using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Media;
using Spacetide.Core;

namespace Spacetide.UI.Controls
{
    /// <summary>One shared shape and live theme brush per kind, resolved only when a row is displayed.</summary>
    public sealed class ItemSymbol
    {
        internal readonly Geometry Shape;
        internal readonly Brush Fill;

        ItemSymbol(string key, string colour)
        {
            Shape = Visuals.Icon(key);
            Fill = Theme.Live(colour);
        }

        static readonly ItemSymbol[] Files = new ItemSymbol[(int)FileCategory.Folder];
        static readonly ItemSymbol Locations = new ItemSymbol("ItemLocations", "Accent");
        static readonly ItemSymbol Drive = new ItemSymbol("ItemDrive", "Text2");
        static readonly ItemSymbol Folder = new ItemSymbol("ItemFolder", "FolderIcon");
        static readonly ItemSymbol Metadata = new ItemSymbol("ItemFolder", "MetaIcon");
        static readonly ItemSymbol Link = new ItemSymbol("ItemLink", "Text2");
        internal static readonly ItemSymbol HardLink = new ItemSymbol("ItemLink", "Accent");
        internal static readonly ItemSymbol SharedName = Link;
        internal static readonly ItemSymbol FreeSpace = new ItemSymbol("ItemDrive", "Success");
        internal static readonly ItemSymbol Unaccounted = new ItemSymbol("ItemDrive", "Warning");
        static readonly ItemSymbol Denied = new ItemSymbol("ItemAlert", "Warning");
        /// <summary>Every match of a search, taken as one.</summary>
        internal static readonly ItemSymbol Results = new ItemSymbol("IcSearch", "Accent");

        internal static ItemSymbol File(FileCategory category) =>
            Files[(int)category] ??= new ItemSymbol("Item" + category, "ItemInk" + category);

        /// <summary>For an item known only by its path, which no scan holds. No path: a list of locations.</summary>
        internal static ItemSymbol ForPath(string path, bool folder) => path == null ? Locations :
            !folder ? File(FileTypes.OfName(System.IO.Path.GetFileName(path))) : ScanSet.IsDriveRoot(path) ? Drive : Folder;

        internal static ItemSymbol For(FileTree tree, int node, string name)
        {
            if (tree.Has(node, NodeFlags.Junction)) return Link;
            var kind = FileTypes.Of(tree, node);
            if (kind != FileCategory.Folder) return File(kind);
            if (tree.Has(node, NodeFlags.Denied)) return Denied;
            if (tree.Has(node, NodeFlags.Metadata)) return Metadata;
            if (node == tree.Root && tree.IsSet) return Locations;
            if (node == tree.Root) return ScanSet.IsDriveRoot(tree.RootPath) ? Drive : Folder;
            return tree.IsSet && tree.Parent[node] == tree.Root && ScanSet.IsDriveRoot(name) ? Drive : Folder;
        }
    }

    /// <summary>The entire icon is the hover target. Ordinary rows need no second element for a hidden shield.</summary>
    public sealed class ItemIcon : FrameworkElement
    {
        public static readonly DependencyProperty SymbolProperty = DependencyProperty.Register(nameof(Symbol),
            typeof(ItemSymbol), typeof(ItemIcon), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public ItemSymbol Symbol { get => (ItemSymbol)GetValue(SymbolProperty); set => SetValue(SymbolProperty, value); }

        public static readonly DependencyProperty ProtectionReasonProperty = DependencyProperty.Register(nameof(ProtectionReason),
            typeof(string), typeof(ItemIcon), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender,
                (sender, change) =>
                {
                    var icon = (ItemIcon)sender;
                    icon.ToolTip = change.NewValue;
                    AutomationProperties.SetName(icon, change.NewValue == null ? "" : Words.Get("Protected"));
                    AutomationProperties.SetHelpText(icon, (string)change.NewValue ?? "");
                }));
        public string ProtectionReason { get => (string)GetValue(ProtectionReasonProperty); set => SetValue(ProtectionReasonProperty, value); }

        public ItemIcon()
        {
            Width = 18;
            Height = 16;
            HorizontalAlignment = HorizontalAlignment.Left;
            VerticalAlignment = VerticalAlignment.Center;
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

        static readonly Geometry Edge = Visuals.Icon("ItemShieldEdge");
        static readonly Geometry Shield = Visuals.Icon("ItemShield");
        static readonly Geometry Highlight = Visuals.Icon("ItemShieldLight");
        static readonly Brush Background = Theme.Live("CardBg");
        static readonly Brush Protection = Theme.Live("ItemProtection");

        protected override void OnRender(DrawingContext dc)
        {
            var symbol = Symbol;
            if (symbol == null) return;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            dc.DrawGeometry(symbol.Fill, null, symbol.Shape);
            if (ProtectionReason == null) return;
            dc.DrawGeometry(Background, null, Edge);
            dc.DrawGeometry(Protection, null, Shield);
            dc.DrawGeometry(Background, null, Highlight);
        }
    }
}
