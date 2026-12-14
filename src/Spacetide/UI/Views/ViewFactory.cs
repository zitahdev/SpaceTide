using System.Windows;
using System.Windows.Controls;

namespace Spacetide.UI.Views
{
    public static class ViewFactory
    {
        public static FrameworkElement Create(string key, MainWindow main)
        {
            switch (key)
            {
                case "search": return new SearchView(main);
                case "rename": return new RenameView(main);
                case "files": return new LargestFilesView(main);
                case "types": return new FileTypesView(main);
                case "apps": return new AppsView(main);
                case "dupes": return new DuplicatesView(main);
                case "delete": return new DeleteFilesView(main);
                case "copy": return new CopyView(main);
                case "clean": return new CleanupView(main);
                case "recover": return new RecoverView(main);
                case "changes": return new GrowthView(main);
                case "drives": return new DrivesView(main);
                case "about": return new AboutView(main);
                case "settings": return new SettingsView(main);
                default:
                    return new TextBlock { Text = "Unknown page: " + key, Margin = new Thickness(32), Style = (Style)Application.Current.FindResource("Sub") };
            }
        }
    }
}
