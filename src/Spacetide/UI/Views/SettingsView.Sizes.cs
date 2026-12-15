using System;
using System.Windows.Controls;
using Spacetide.Core;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    public sealed partial class SettingsView
    {
        static readonly (string Label, int Value)[] SizeUnits =
        {
            ("Automatic", 0), ("Bytes", 1), ("KB", 2), ("MB", 3), ("GB", 4), ("TB", 5), ("PB", 6),
        };

        /// <summary>Sizes and lists: how file sizes are counted and written on every page, and how many entries a
        /// page of each long list shows.</summary>
        void AddSizes(Panel page)
        {
            Action updateSample = null;
            void FormatChanged()
            {
                S.Apply();
                updateSample?.Invoke();
                AppState.I.NotifyDataChanged();
            }

            page.Children.Add(Section("IcSizes", "File sizes", () => FileSample(out updateSample),
                Row("Sizes", "On disk shows space used on the drive. Logical shows the full file size, including cloud-only content.",
                    Choice("metric", S.LogicalSize, v =>
                    {
                        S.LogicalSize = v;
                        AppState.I.SetMetric(v ? SizeMetric.Logical : SizeMetric.OnDisk);
                        updateSample?.Invoke();
                    }, (Words.Get("On disk"), false), (Words.Get("Logical"), true))),
                Row("Units", "Windows uses 1,024 MB per GB. Drive manufacturers use 1,000 MB per GB on the label.",
                    Choice("units", S.DecimalUnits, v =>
                    {
                        S.DecimalUnits = v;
                        FormatChanged();
                    }, ("Windows", false), (Words.Get("Drive label"), true))),
                Row("Size unit", "Automatic picks a unit for each size. Choose a fixed unit to compare values across rows.",
                    Picker.Of("", "settings-size-unit", S.DisplayUnit, v =>
                    {
                        S.DisplayUnit = v;
                        S.Save();
                        updateSample?.Invoke();
                        AppState.I.NotifyDataChanged();
                    }, SizeUnits)),
                Row("Decimal places", "Automatic shows more digits for small numbers. Bytes are always whole.",
                    Choice("decimals", S.DecimalPlaces, v =>
                    {
                        S.DecimalPlaces = v;
                        FormatChanged();
                    }, (Words.Get("Automatic"), -1), ("0", 0), ("1", 1), ("2", 2), ("3", 3)))));
            page.Children.Add(Section("IcCalendar", "File dates",
                Row("Last change", "Show the age or local date and time in Explore, Search, Largest files and Rename.",
                    Choice("file-dates", S.FileDates, v =>
                    {
                        S.FileDates = v;
                        FormatChanged();
                    }, (Words.Get("Age"), FileDateStyle.Relative), (Words.Get("Date"), FileDateStyle.Date), (Words.Get("Date and time"), FileDateStyle.Time), (Words.Get("With seconds"), FileDateStyle.Seconds)))));
            page.Children.Add(PageSizeSettings());
        }
    }
}
