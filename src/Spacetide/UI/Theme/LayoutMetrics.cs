using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Spacetide.UI
{
    /// <summary>Switch the spacing and corners together. Dynamic resources reach cached pages and popups
    /// without rebuilding them or changing the user's zoom, column widths or divider sizes.</summary>
    internal static class LayoutMetrics
    {
        static ResourceDictionary _current;

        internal static void DrawBox(DrawingContext dc, Brush fill, Rect bounds, double radius, Pen outline = null)
        {
            if (Settings.Current.UseClassicLayout) dc.DrawRectangle(fill, outline, bounds);
            else dc.DrawRoundedRectangle(fill, outline, bounds, radius, radius);
        }

        internal static void Apply()
        {
            bool classic = Settings.Current.UseClassicLayout;
            var metrics = new ResourceDictionary();
            void Space(string key, Thickness normal, Thickness tight) => metrics[key] = classic ? tight : normal;
            void Corners(string key, CornerRadius normal) => metrics[key] = classic ? new CornerRadius(0) : normal;

            foreach (int radius in new[] { 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 14, 16, 18 })
                Corners("Radius" + radius, new CornerRadius(radius));
            Corners("SwatchCorners", new CornerRadius(2.5));
            Corners("SampleCorners", new CornerRadius(3.5));
            Corners("JoinedCorners", new CornerRadius(8, 0, 8, 8));
            Corners("FooterCorners", new CornerRadius(0, 0, 11, 11));
            Corners("BarStartCorners", new CornerRadius(9, 0, 0, 9));
            Corners("BarEndCorners", new CornerRadius(0, 9, 9, 0));
            metrics["SwitchRadius"] = classic ? 0d : 6d;
            metrics["ClipCards"] = !classic;

            Space("NavMargin", new Thickness(10, 2, 10, 2), new Thickness(0));
            Space("NavPadding", new Thickness(12, 9, 12, 9), new Thickness(12, 5, 12, 5));
            Space("NavMarkMargin", new Thickness(0, 9, 0, 9), new Thickness(0));
            Space("NavLabelMargin", new Thickness(18, 10, 8, 4), new Thickness(10, 6, 8, 3));
            Space("PageMargin", new Thickness(24, 18, 24, 24), new Thickness(8));
            Space("ListMargin", new Thickness(24, 18, 24, 18), new Thickness(8));
            Space("LocationMargin", new Thickness(24, 12, 24, 0), new Thickness(6, 5, 6, 0));
            Space("ExploreToolsMargin", new Thickness(24, 14, 24, 12), new Thickness(6, 4, 6, 5));
            Space("ExploreMargin", new Thickness(24, 0, 24, 18), new Thickness(6, 0, 6, 6));
            Space("ScanMargin", new Thickness(24, 14, 24, 16), new Thickness(6));
            Space("TreeFooterPadding", new Thickness(10, 4, 10, 4), new Thickness(5, 0, 5, 0));
            Space("ChartPadding", new Thickness(10), new Thickness(4));
            Space("ChartToolsMargin", new Thickness(2, 0, 2, 8), new Thickness(0, 0, 0, 4));
            Space("ChartFooterMargin", new Thickness(4, 8, 2, 0), new Thickness(0, 4, 0, 0));

            Space("CardPadding", new Thickness(18), new Thickness(10));
            Space("HeroPadding", new Thickness(28, 22, 28, 22), new Thickness(12, 10, 12, 10));
            Space("SummaryPadding", new Thickness(24, 14, 24, 14), new Thickness(12, 8, 12, 8));
            Space("UsagePadding", new Thickness(20, 16, 20, 16), new Thickness(10, 8, 10, 8));
            Space("SectionMargin", new Thickness(0, 18, 0, 0), new Thickness(0, 8, 0, 0));
            Space("SectionPadding", new Thickness(18, 14, 18, 6), new Thickness(10, 8, 10, 2));
            Space("SettingMargin", new Thickness(0, 11, 0, 11), new Thickness(0, 6, 0, 6));
            Space("HeadingActionMargin", new Thickness(0), new Thickness(0, 3, 0, 0));
            Space("ActionPadding", new Thickness(12, 5, 12, 7), new Thickness(9, 2, 9, 4));
            Space("GhostPadding", new Thickness(8, 5, 8, 7), new Thickness(6, 2, 6, 4));
            Space("SegmentPadding", new Thickness(12, 5, 12, 5), new Thickness(9, 2, 9, 4));
            Space("SegmentFramePadding", new Thickness(3), new Thickness(1));
            Space("InputPadding", new Thickness(8, 6, 8, 6), new Thickness(6, 3, 6, 3));
            Space("HeaderPadding", new Thickness(8, 7, 8, 7), new Thickness(8, 4, 8, 4));
            Space("RowPadding", new Thickness(0, 1, 0, 1), new Thickness(0));
            Space("TreeOutline", new Thickness(2), new Thickness(2, 1, 2, 1));
            metrics["FieldHeight"] = classic ? 27d : 35d;

            var dictionaries = Application.Current.Resources.MergedDictionaries;
            if (_current == null) dictionaries.Add(metrics);
            else dictionaries[dictionaries.IndexOf(_current)] = metrics;
            _current = metrics;
        }
    }

    /// <summary>The code-built equivalent of a Border with a dynamic corner radius in XAML.</summary>
    internal sealed class LayoutBorder : Border
    {
        public LayoutBorder(int radius) : this("Radius" + radius) { }
        public LayoutBorder(string key) => SetResourceReference(CornerRadiusProperty, key);
    }
}
