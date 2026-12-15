using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Spacetide.Core;

namespace Spacetide.UI.Views
{
    public sealed class AboutView : UserControl
    {
        public AboutView(MainWindow main)
        {
            var page = new StackPanel();

            var head = new StackPanel { Orientation = Orientation.Horizontal };
            var logo = new LayoutBorder(16) { Width = 56, Height = 56, Background = Theme.Live("AccentGradient") };
            logo.Child = V.Icon("IcLogo", 36, V.Res("PrimaryInk"));
            head.Children.Add(logo);
            var ht = new StackPanel { Margin = V.Space(left: 16), VerticalAlignment = VerticalAlignment.Center };
            ht.Children.Add(V.Text(Branding.AppName, "H1"));
            ht.Children.Add(V.Text("Version " + typeof(AboutView).Assembly.GetName().Version.ToString(3), "Caption"));
            ht.Children.Add(V.Text(Branding.Tagline, "Sub"));
            head.Children.Add(ht);
            page.Children.Add(head);

            // ---- project
            var proj = Card("IcCode", Words.Get("Source code"),
                "SpaceTide's source code is public under the Functional Source License (FSL-1.1-MIT). " +
                "You can report bugs and suggest changes on GitHub.");
            var pb = new WrapPanel { Margin = V.Space(top: 14) };
            AddLink(pb, "Source code", Branding.RepoUrl, "IcCode", primary: true);
            AddLink(pb, "Report a problem", Branding.IssuesUrl, "IcAlert");
            ((StackPanel)proj.Child).Children.Add(pb);

            // ---- how it works
            var scanning = Card("IcBolt", Words.Get("How scanning works"),
                "Fast scan reads a supported drive's file index and needs administrator rights. " +
                "Standard scans read several folders at once.");

            // ---- environment
            var t = AppState.I.Tree;
            var pc = Card("IcInfo", Words.Get("This PC"),
                $"{OsVersion.FriendlyName} ({(Environment.Is64BitProcess ? "64-bit" : "32-bit")}), {Environment.ProcessorCount} logical CPUs\n" +
                (MainWindow.FastScanOn ? "Running as administrator (Fast scan on)"
                 : Elevation.IsAdministrator ? "Running as administrator (Fast scan off)"
                 : "Standard user (Fast scan requires administrator rights)") +
                (t != null ? $"\nLast scan: {t.RootPath}, {Format.ScanName(t.ScanMethod)}, {Format.Duration(t.Elapsed)}, {t.Files[t.Root]:N0} files." : "") +
                "\nData folder: " + App.DataDir);

            var credits = Card("IcStar", Words.Get("Credits"),
                "Icons from Material Design Icons by Pictogrammers (Apache License 2.0). xxHash algorithm by Yann Collet (BSD 2-Clause).");
            var sections = Controls.SectionGrid.Create("about", "Source code|How scanning works|This PC|Credits", 0, proj, scanning, pc, credits);
            sections.Margin = V.Space(top: 18);
            page.Children.Add(sections);

            Content = V.Page(page, V.ReadingPage);
        }

        static Border Card(string icon, string title, string text)
        {
            var b = new Border { Style = V.StyleOf("Card") };
            var sp = new StackPanel();
            var h = new StackPanel { Orientation = Orientation.Horizontal };
            h.Children.Add(V.Icon(icon, 16, V.Res("AccentHover")));
            var tt = V.Text(title, "H3");
            tt.Margin = V.Space(left: 10);
            h.Children.Add(tt);
            sp.Children.Add(h);
            var body = new TextBlock { Text = text, Style = V.StyleOf("Sub"), Margin = V.Space(top: 8), LineHeight = 20 };
            sp.Children.Add(body);
            b.Child = sp;
            return b;
        }

        static void AddLink(WrapPanel host, string text, string url, string icon, bool primary = false)
        {
            var b = V.Button(text, (s, e) => ShellOps.OpenWithShell(url), primary ? "Primary" : null, icon);
            b.Margin = V.Space(right: 10, bottom: 8);
            host.Children.Add(b);
        }
    }
}
