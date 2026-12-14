using System;
using System.Collections.Generic;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Spacetide.Core;

namespace Spacetide.UI.Views
{
    internal partial class PermissionReportDialog
    {
        // Use the report window, list selection and ACL parser. The paths and identities are made up for the README.
        internal static async Task PreviewForDocs(Window owner, string output, bool narrow, bool filters)
        {
            const string path = @"D:\Studio projects";
            var builder = new TreeBuilder(16, 512, false);
            int root = builder.AddNode(-1, path, NodeFlags.Directory);
            var names = new[] { "Client handover", "Design library", "Finance", "Production", "Templates", "Project brief.docx", "Schedule.xlsx" };
            for (int i = 0; i < names.Length; i++) builder.AddNode(root, names[i], i < 5 ? NodeFlags.Directory : NodeFlags.None);
            var tree = FileTree.Build(builder, root, path);
            const string editors = "S-1-5-21-111-222-333-1000", leads = "S-1-5-21-111-222-333-1001";
            PermissionReport.Profile Profile(string rules) => new PermissionReport.Profile
            {
                Acl = new FilePermissions(new RawSecurityDescriptor("O:" + leads + "D:" + rules))
            };
            var common = Profile("(A;OICIID;FA;;;BA)(A;OICIID;FR;;;BU)");
            var delivery = Profile("(D;;FW;;;BG)(A;OICI;0x1301bf;;;" + editors + ")(A;OICIID;FA;;;BA)(A;OICIID;FR;;;BU)");
            var protectedFolder = Profile("P(A;;FA;;;BA)(A;;FR;;;" + editors + ")");
            var file = Profile("(A;ID;FA;;;BA)(A;ID;FR;;;BU)");
            var records = new PermissionReport.Item[names.Length + 1];
            for (int i = 0; i < records.Length; i++)
            {
                int node = i == 0 ? root : tree.FindByPath(path + "\\" + names[i - 1]);
                records[i] = new PermissionReport.Item { Node = node, Profile = i == 1 ? delivery : i == 3 ? new PermissionReport.Profile { Error = "Access is denied." }
                    : i == 4 ? protectedFolder : tree.IsDir(node) ? common : file };
            }
            var accounts = new Dictionary<SecurityIdentifier, string>();
            void AccountName(string sid, string name) => accounts.Add(new SecurityIdentifier(sid), name);
            AccountName(leads, @"STUDIO\Project leads"); AccountName(editors, @"STUDIO\Project editors");
            AccountName("S-1-5-32-546", @"BUILTIN\Guests"); AccountName("S-1-5-32-544", @"BUILTIN\Administrators"); AccountName("S-1-5-32-545", @"BUILTIN\Users");
            var data = new PermissionReport(tree, tree.Version, records, new[] { common, delivery, protectedFolder, file }, accounts);
            var view = Create(owner, tree, new[] { root });
            var window = view._window;
            if (narrow) { window.Width = window.MinWidth; window.Height = window.MinHeight; }
            // Render without presenting a second window on the desktop.
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -30000; window.Top = -30000; window.ShowActivated = false;
            window.Show();
            try
            {
                view.Stop.Visibility = Visibility.Collapsed;
                view._report = data;
                view._readAt = DateTime.Today.AddHours(10).AddMinutes(42);
                view._matches = data.Find(new PermissionReport.Filter(), default);
                view.ShowPage();
                view.Results.SelectedIndex = 1;
                if (filters) view.Filters_Click(null, null);
                await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
                var card = (FrameworkElement)window.Content;
                var dpi = VisualTreeHelper.GetDpi(window);
                var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth * dpi.DpiScaleX),
                    (int)Math.Ceiling(window.ActualHeight * dpi.DpiScaleY), 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
                bitmap.Render(card);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(output);
                png.Save(stream);
            }
            finally { window.Close(); }
        }
    }
}
