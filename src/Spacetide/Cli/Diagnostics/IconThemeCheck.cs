using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Spacetide.Core;
using Spacetide.UI.Controls;
using Spacetide.UI.Views;

namespace Spacetide.UI
{
    public partial class MainWindow
    {
        // --render out.png --demo --view settings --action icon-check
        async Task CheckIconThemes(string output)
        {
            var report = new List<string>();
            void Check(bool ok, string message) => report.Add((ok ? "PASS " : "FAIL ") + message);
            Task Draw() => Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle).Task;
            var settings = GetView<SettingsView>("settings");
            settings.ShowCategory("appearance");
            await Draw();
            var page = settings.Scroller;
            RadioButton Option(string name) => Descendants<RadioButton>(page).Single(r => r.IsVisible &&
                (Equals(r.Content, name) || r.GroupName == "settings-icons" && AutomationProperties.GetName(r) == name));
            var tree = AppState.I.Tree;
            var folder = ItemSymbol.ForPath("Sample", true);
            var files = FileTypes.All.Select(ItemSymbol.File).ToArray();
            var charts = Charts.All.Select(c => Visuals.Icon(c.Icon)).ToArray();
            var shield = Visuals.Icon("ItemShield");
            bool Matches(Geometry shape, string key, IconTheme theme) => shape is GeometryGroup group &&
                group.Children.Count == 1 && ReferenceEquals(group.Children[0], IconThemes.Sample(theme, key)) && !group.Bounds.IsEmpty;
            foreach (var (theme, colors) in new[] { (IconTheme.Outline, SidebarColors.Multicolor),
                (IconTheme.Pixel, SidebarColors.Accent), (IconTheme.SpaceTide, SidebarColors.Neutral) })
            {
                Option(theme.ToString()).IsChecked = true;
                Option(colors.ToString()).IsChecked = true;
                await Draw();
                Check(Settings.Current.Icons == theme && Settings.Current.SidebarIcons == colors && AppState.I.Tree == tree &&
                    ReferenceEquals(NavHome.Tag, IconThemes.Sample(theme, "IcHome")), $"{theme} applies to the open window and keeps the scan");
                var general = Descendants<RadioButton>(settings).Single(b => AutomationProperties.GetAutomationId(b) == "settings-section-general");
                Check(ReferenceEquals(general.Tag, IconThemes.Sample(theme, "IcCog")), $"{theme} also reaches the Settings category list");
                Check(Matches(folder.Shape, "ItemFolder", theme) && FileTypes.All.Select((kind, i) =>
                    Matches(files[i].Shape, "Item" + kind, theme) && ReferenceEquals(files[i], ItemSymbol.File(kind))).All(x => x)
                    && ReferenceEquals(shield, Visuals.Icon("ItemShield")), $"{theme} updates cached file and folder icons and preserves protection");
                Check(Charts.All.Select((chart, i) => Matches(charts[i], chart.Icon, theme)).All(x => x), $"{theme} updates every chart shortcut");
                var home = (System.Windows.Shapes.Path)NavHome.Template.FindName("Ic", NavHome);
                Check(home.Fill == (colors == SidebarColors.Neutral ? NavHome.Foreground :
                    FindResource(colors == SidebarColors.Accent ? "AccentHover" : "ItemInkDocuments")), $"{colors} sidebar color");
                await Task.Delay(250);
                await Capture(output + "." + theme + ".png");
                if (theme == IconTheme.SpaceTide) continue;
                ShowView("explore");
                await Draw();
                await Task.Delay(250);
                await Capture(output + "." + theme + "-explore.png");
                ShowView("settings");
                await Draw();
                Check(Option(theme.ToString()).IsChecked == true, $"{theme} remains selected after returning to Settings");
            }
            settings.SearchField.Text = "Chomper";
            await Draw();
            Option("Chomper").IsChecked = true;
            Option("Moving chomper").IsChecked = true;
            await Draw();
            var faces = Descendants<Control>(page).Where(c => c.IsVisible && c.Template == FindResource("TaskChomper")).ToArray();
            Check(faces.Length == 2, "The task and progress previews share the Chomper template");
            foreach (var face in faces)
            {
                var upper = (RotateTransform)face.Template.FindName("UpperJaw", face);
                var lower = (RotateTransform)face.Template.FindName("LowerJaw", face);
                var bite = (TranslateTransform)face.Template.FindName("BiteTravel", face);
                double minAngle = upper.Angle, maxAngle = upper.Angle, minX = bite.X, maxX = bite.X;
                bool paired = true;
                for (int i = 0; i < 15; i++)
                {
                    await Task.Delay(47);
                    minAngle = Math.Min(minAngle, upper.Angle);
                    maxAngle = Math.Max(maxAngle, upper.Angle);
                    minX = Math.Min(minX, bite.X);
                    maxX = Math.Max(maxX, bite.X);
                    paired &= Math.Abs(upper.Angle + lower.Angle) < 0.01;
                }
                Check(upper.HasAnimatedProperties && lower.HasAnimatedProperties && paired &&
                    maxAngle - minAngle > 20 && bite.HasAnimatedProperties && maxX - minX > 6,
                    $"The {face.ActualWidth:0}-unit Chomper moves both jaws and the dot");
            }
            await Capture(output + ".chomper.png");
            report.Add(report.All(line => line.StartsWith("PASS ")) ? "ICON THEMES PASSED" : "ICON THEMES FAILED");
            File.WriteAllLines(output + ".icons.txt", report);
        }
    }
}
