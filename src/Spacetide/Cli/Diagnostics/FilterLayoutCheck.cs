using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Spacetide.UI.Controls;
using Spacetide.UI.Views;

namespace Spacetide.UI
{
    public partial class MainWindow
    {
        // --render out.png --demo --view recover --action filter-layout
        async Task CheckFilterLayout(string output)
        {
            var report = new List<string>();
            void Check(bool ok, string text) => report.Add((ok ? "PASS " : "FAIL ") + text);
            async Task SetWidth(double width)
            {
                Width = width;
                await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            }
            ContextMenu Open(OverflowGroup group)
            {
                group.More.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var menu = group.More.ContextMenu;
                Check(group.More.IsVisible && menu.IsOpen, group.Label + " opens from its visible button.");
                return menu;
            }
            void Pick(OverflowGroup group, string value)
            {
                var menu = Open(group);
                var choices = menu.Items.OfType<MenuItem>().SelectMany(m => m.Items.OfType<MenuItem>());
                var item = choices.Single(m => Equals(m.Header, value));
                Check(item.IsEnabled, value + " is available.");
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                menu.IsOpen = false;
            }

            var page = GetView<RecoverView>("recover");
            double start = Width;
            await SetWidth(MinWidth);
            var filters = page.ResultFilters;
            int all = page.List.Items.Count;
            Check(!page.DateFilter.IsVisible && filters.More.IsVisible && page.Search.ActualWidth >= 190 &&
                page.FilterArea.ActualHeight <= page.Search.ActualHeight + 22, "Recover fits the source, query and filters on one line.");
            Pick(filters, "Complete");
            Check(page.StateWhole.IsChecked == true && page.List.Items.Count > 0 && page.List.Items.Count < all,
                "The compact status choice filters actual results.");
            Pick(filters, "Custom range");
            await SetWidth(1600 * UiScale);
            Check(!filters.More.IsVisible && page.StateFilter.IsVisible && page.StateWhole.IsChecked == true &&
                page.DateFilter.IsVisible && page.CustomDates.IsVisible, "Both filters and custom dates survive expanding.");
            Check(Descendants<Button>(page.DateFilter).First().Focus(), "The expanded date picker accepts keyboard focus.");
            await SetWidth(MinWidth);
            Check(filters.More.IsKeyboardFocusWithin, "Keyboard focus follows the filters into the menu button.");
            await SetWidth(1600 * UiScale);
            Check(filters.IsKeyboardFocusWithin && !filters.More.IsVisible, "Keyboard focus returns to the expanded filters.");
            await SetWidth(MinWidth);
            var compact = Open(filters);
            Check(compact.Items.Count == 2 && compact.Items.OfType<MenuItem>().All(m => m.Items.OfType<MenuItem>().Count(i => i.IsChecked) == 1),
                "Shrinking keeps both checked choices and omits an unavailable drive filter.");
            compact.IsOpen = false;

            var bar = page.ActiveFilters;
            bar.MaxWidth = 250;
            UpdateLayout();
            var remove = Open(Descendants<OverflowGroup>(bar).Single());
            Check(remove.Items.Count == 2 && bar.ActualHeight <= 32, "Active filters fit on one line with Clear filters.");
            ((MenuItem)remove.Items[1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            remove.IsOpen = false;
            Check(page.StateAll.IsChecked == true && page.CustomDates.IsVisible, "Removing one filter leaves the other in place.");
            bar.Children.OfType<Button>().Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            bar.ClearValue(MaxWidthProperty);
            Check(page.DateAny.IsChecked == true && page.List.Items.Count == all && !bar.IsVisible, "Clear filters restores all results.");
            await SetWidth(start);
            report.Add(report.Any(line => line.StartsWith("FAIL")) ? "FILTER LAYOUT FAILED" : "FILTER LAYOUT PASSED");
            File.WriteAllLines(output + ".layout.txt", report);
        }
    }
}
