using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Spacetide.UI.Views
{
    public sealed partial class SettingsView
    {
        Border PageSizeSettings() => Section("IcBars", "Entries per page", PageSizes.Options.Select(option =>
        {
            var box = new TextBox
            {
                Text = S.PageSize(option.List).ToString(),
                Width = 88,
                TextAlignment = TextAlignment.Center,
                ToolTip = $"Enter a whole number from 1 to {option.Maximum:N0}."
            };
            void Save()
            {
                if (int.TryParse(box.Text, out int size) && size != S.PageSize(option.List) && S.SetPageSize(option.List, size))
                    S.Save();
                box.Text = S.PageSize(option.List).ToString();
            }
            box.LostKeyboardFocus += (sender, args) => Save();
            box.KeyDown += (sender, args) =>
            {
                if (args.Key != Key.Enter) return;
                Save();
                box.SelectAll();
                args.Handled = true;
            };
            return Row(option.Label, $"Default {option.Default:N0}", box);
        }).ToArray());
    }
}
