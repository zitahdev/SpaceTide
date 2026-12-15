using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Spacetide.Core;

namespace Spacetide.UI.Views
{
    internal partial class PermissionsDialog : UserControl
    {
        internal static void AddItem(ContextMenu menu, Window owner, FileTree tree, int node, string path)
        {
            if (tree.Has(node, NodeFlags.Virtual) || Wsl.IsBridgePath(path)) return;
            var item = new MenuItem { Header = Words.Get("Inspect NTFS permissions"), Icon = V.Icon("IcShield", 14, V.Res("Text2")) };
            item.Click += (s, e) => Show(owner, tree, node, path);
            menu.Items.Add(item);
        }

        PermissionsDialog(Window window, string path)
        {
            InitializeComponent();
            HeaderHost.Content = Dialogs.Header(window.Title, window.Close);
            ItemPath.Text = path;
            ItemPath.ToolTip = path;
        }

        internal static async void Show(Window owner, FileTree tree, int node, string path)
        {
            var reading = Task.Run(() => FilePermissions.Read(path));
            var window = Dialogs.NewWindow(owner, Words.Get("NTFS permissions"));
            double scale = MainWindow.UiScale;
            var view = new PermissionsDialog(window, path)
            {
                Width = Math.Min(600, SystemParameters.WorkArea.Width / scale - 80),
                Height = Math.Min(460, SystemParameters.WorkArea.Height / scale - 80),
            };
            window.Content = Dialogs.Shadowed(new Border { Style = V.StyleOf("Card"), Padding = new Thickness(20),
                Margin = new Thickness(16), LayoutTransform = new ScaleTransform(scale, scale), Child = view });
            window.KeyDown += (s, e) => { if (e.Key == Key.Escape) window.Close(); };
            view.ReportButton.Click += (s, e) => PermissionReportDialog.Show(window, tree, new[] { node });
            window.Show();
            await view.Load(window, reading);
        }

        async Task Load(Window window, Task<FilePermissions> reading)
        {
            using var indicator = Loading.Begin(this, Words.Get("Reading permissions and accounts"), report: false);
            FilePermissions permissions;
            try { permissions = await reading; }
            catch (Exception ex) when (ex is Win32Exception || ex is NotSupportedException || ex is ArgumentException)
            {
                if (window.IsVisible) Message.Text = "Could not read permissions. " + ex.Message;
                return;
            }
            if (!window.IsVisible) return;
            string owner = permissions.Owner?.Value;
            OwnerLine.Text = "Owner: " + (owner ?? "Unspecified");
            OwnerLine.ToolTip = owner;
            int count = permissions.Entries.Length;
            Sources.IsEnabled = count > 0;
            CopyRules.IsEnabled = true;
            CopyRules.Click += (s, e) =>
            {
                try { Clipboard.SetText(permissions.Sddl()); }
                catch (Exception ex) { Dialogs.Info(window, Words.Get("Could not copy the security descriptor"), ex.Message); }
            };
            Status.Text = (permissions.InheritanceEnabled ? "Inheritance enabled" : "Inheritance disabled")
                + $" ({count:N0} permission " + (count == 1 ? "entry)" : "entries)");
            if (count == 0) Message.Text = permissions.EmptyMessage;
            else
            {
                Message.Visibility = Visibility.Collapsed;
                Rules.ItemsSource = permissions.Entries;
                Rules.Visibility = Visibility.Visible;
            }
            void Filter(object sender, RoutedEventArgs args)
            {
                if (count == 0) return;
                Rules.Items.Filter = row => All.IsChecked == true || ((FilePermissions.Entry)row).Inherited == (Inherited.IsChecked == true);
                Message.Text = Inherited.IsChecked == true ? Words.Get("No inherited entries.") : Words.Get("No explicit entries.");
                Message.Visibility = Rules.Items.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
            }
            All.Checked += Filter;
            Own.Checked += Filter;
            Inherited.Checked += Filter;
            if (!Settings.Current.ResolvePermissionAccounts) return;
            var names = await Task.Run(permissions.ResolveAccounts);
            if (!window.IsVisible || names.Count == 0) return;
            if (permissions.Owner != null && names.TryGetValue(permissions.Owner, out string ownerName))
                OwnerLine.Text = "Owner: " + ownerName;
            foreach (var entry in permissions.Entries)
                if (entry.Identity != null && names.TryGetValue(entry.Identity, out string name)) entry.SetAccount(name);
        }
    }
}
