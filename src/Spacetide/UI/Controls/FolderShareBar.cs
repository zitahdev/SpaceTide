using System;
using System.Windows;
using System.Windows.Media;

namespace Spacetide.UI.Controls
{
    /// <summary>Draws size proportions across the available column width.</summary>
    public sealed class FolderShareBar : FrameworkElement
    {
        public static readonly DependencyProperty FractionProperty = DependencyProperty.Register(nameof(Fraction),
            typeof(double), typeof(FolderShareBar), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
        public double Fraction { get => (double)GetValue(FractionProperty); set => SetValue(FractionProperty, value); }
        public static readonly DependencyProperty TotalFractionProperty = DependencyProperty.Register(nameof(TotalFraction),
            typeof(double), typeof(FolderShareBar), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
        public double TotalFraction { get => (double)GetValue(TotalFractionProperty); set => SetValue(TotalFractionProperty, value); }
        /// <summary>The row's level in the tree: it picks the colour when bars are coloured by level.</summary>
        public static readonly DependencyProperty DepthProperty = DependencyProperty.Register(nameof(Depth),
            typeof(int), typeof(FolderShareBar), new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));
        public int Depth { get => (int)GetValue(DepthProperty); set => SetValue(DepthProperty, value); }

        public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill),
            typeof(Brush), typeof(FolderShareBar), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }

        // Other lists supply a single proportion with their own fill.
        public bool CompareFolders { get; set; }

        internal double SolidFraction => CompareFolders && Settings.Current.CompareBars == BarComparison.Parent ? Fraction : TotalFraction;

        protected override void OnRender(DrawingContext dc)
        {
            bool classic = Settings.Current.WindowsTheme && CompareFolders;
            double height = classic ? 11 : 7;
            double top = (ActualHeight - height) / 2;
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // the whole cell accepts the tooltip
            if (classic) dc.DrawRectangle(Theme.Line, null, new Rect(0, top - 1, ActualWidth, height + 2));
            LayoutMetrics.DrawBox(dc, Theme.Live("Track"), new Rect(0, top, ActualWidth, height), height / 2);
            if (Fraction > 0 && (!CompareFolders || Settings.Current.CompareBars == BarComparison.Both))
                LayoutMetrics.DrawBox(dc, ShareBars.Share(Depth),
                    new Rect(0, top, ActualWidth * Fraction, height), height / 2);
            double solid = SolidFraction;
            if (solid > 0)
            {
                double width = ActualWidth * solid;
                if (Fill != null) width = Math.Min(ActualWidth, Math.Max(2, width));
                LayoutMetrics.DrawBox(dc, Fill ?? ShareBars.Fill(Depth),
                    new Rect(0, top, width, height), height / 2);
            }
        }
    }
}
