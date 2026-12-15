using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Spacetide.Core;

namespace Spacetide.UI.Views
{
    public sealed partial class SettingsView
    {
        void AddIgnoreList(Panel page)
        {
            var panel = new StackPanel();
            var list = new ListBox { SelectionMode = SelectionMode.Extended, Height = 128, Background = V.Res("CardBg"), BorderBrush = V.Res("Line"), BorderThickness = new Thickness(1) };
            var empty = V.Text(Words.Get("No ignored paths"), "Sub");
            var count = V.Text("", "Caption");
            Button remove = null, clear = null;
            void Note(string text)
            {
                var label = V.Text(text, "Caption");
                label.TextWrapping = TextWrapping.Wrap;
                label.Margin = V.Space(bottom: 10);
                panel.Children.Add(label);
            }
            Note(Words.Get("SpaceTide skips these paths in results and file tools. Ignoring a folder also hides its contents."));
            var buttons = new WrapPanel();
            var files = V.Button(Words.Get("Add files…"), (s, e) =>
            {
                var picker = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = Words.Get("Choose files to ignore"), DereferenceLinks = false };
                if (picker.ShowDialog(_main) == true) Add(picker.FileNames);
            }, icon: "IcFile");
            var folders = V.Button(Words.Get("Add folders…"), (s, e) =>
            {
                var picked = FolderPicker.PickMany(_main, Words.Get("Choose folders to ignore"), Words.Get("Add folders"));
                if (picked != null) Add(picked);
            }, icon: "IcFolder");
            files.Margin = V.Space(right: 8, bottom: 8);
            folders.Margin = V.Space(bottom: 8);
            buttons.Children.Add(files);
            buttons.Children.Add(folders);
            panel.Children.Add(buttons);

            var input = new TextBox { MinWidth = 80, VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(input, Words.Get("Full file or folder path"));
            var placeholder = V.Text(Words.Get("Type or paste a full path"), "Caption");
            placeholder.IsHitTestVisible = false;
            placeholder.Margin = V.Space(left: 10);
            placeholder.VerticalAlignment = VerticalAlignment.Center;
            var add = V.Button(Words.Get("Add path"), (s, e) => TakePath());
            add.Margin = V.Space(left: 8);
            add.IsEnabled = false;
            input.TextChanged += (s, e) =>
            {
                add.IsEnabled = !string.IsNullOrWhiteSpace(input.Text);
                placeholder.Visibility = input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            };
            input.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter && add.IsEnabled) { e.Handled = true; TakePath(); }
            };
            DockPanel.SetDock(add, Dock.Right);
            panel.Children.Add(new DockPanel { Children = { add, new Grid { Children = { input, placeholder } } } });

            AutomationProperties.SetName(list, Words.Get("Ignored paths"));
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            empty.VerticalAlignment = VerticalAlignment.Center;
            empty.IsHitTestVisible = false;
            panel.Children.Add(new Grid { Margin = V.Space(top: 12, bottom: 10), Children = { list, empty } });
            count.VerticalAlignment = VerticalAlignment.Center;
            count.Margin = V.Space(right: 14);
            remove = V.Button(Words.Get("Remove selected"), (s, e) => Remove());
            remove.Margin = V.Space(right: 8);
            clear = V.Button(Words.Get("Clear list"), (s, e) =>
            {
                if (Dialogs.Confirm(_main, Words.Get("Clear the ignore list?"), Words.Get("All listed paths will be included again."), Words.Get("Clear list")))
                    Save(IgnoredPaths.Empty);
            }, "Quiet");
            panel.Children.Add(new WrapPanel { Children = { count, remove, clear }, Margin = V.Space(bottom: 12) });
            Note(Words.Get("Right-click a file or folder and choose “Add to ignore list”. Ignoring a path never deletes it."));
            list.SelectionChanged += (s, e) => remove.IsEnabled = list.SelectedItems.Count != 0;
            list.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Delete) { e.Handled = true; Remove(); }
            };
            void ShowList()
            {
                var paths = S.Exclusions.Paths;
                list.ItemsSource = paths;
                empty.Visibility = paths.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                count.Text = ToolList.Count(paths.Length, "path", "paths");
                remove.IsEnabled = false;
                clear.IsEnabled = paths.Length != 0;
            }
            void Save(IgnoredPaths rules)
            {
                _main.SetExclusions(rules);
                ShowList();
            }
            void Remove()
            {
                if (list.SelectedItems.Count == 0) return;
                Save(new IgnoredPaths(S.Exclusions.Paths.Except(list.SelectedItems.Cast<string>(), StringComparer.OrdinalIgnoreCase)));
            }
            bool Add(IEnumerable<string> paths)
            {
                if (!_main.Ignore(paths)) return false;
                ShowList();
                list.ScrollIntoView(S.Exclusions.Paths.Last());
                return true;
            }
            void TakePath()
            {
                if (IgnoredPaths.Normalize(input.Text) == null)
                {
                    _main.Toast(@"Enter a full file or folder path, such as C:\Photos.");
                    return;
                }
                if (Add(new[] { input.Text })) input.Clear();
            }
            ShowList();
            page.Children.Add(Section("IcFolder", "Files and folders", Wide("Ignored paths", panel)));
        }
    }
}
