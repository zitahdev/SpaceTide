using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Spacetide.UI.Views
{
    // Resolve only the selected rows, and only when a path command runs.
    internal static class PathCopy
    {
        internal enum Form { Full, Quoted, Name, Parent }

        // Drive and share roots have no parent. Keep them intact, including the drive separator.
        static string Part(string path, bool parent)
        {
            try
            {
                var trimmed = path.TrimEnd('\\', '/');
                var root = Path.GetPathRoot(path);
                if (trimmed.Length <= root.Length) return path;
                string part = parent ? Path.GetDirectoryName(trimmed) : Path.GetFileName(trimmed);
                return string.IsNullOrEmpty(part) ? path : part;
            }
            // Offline scans and recovery results can include paths Windows cannot parse.
            catch (ArgumentException) { return path; }
            catch (NotSupportedException) { return path; }
            catch (PathTooLongException) { return path; }
        }

        internal static string Format(IEnumerable<string> paths, Form form)
        {
            var valid = paths.Where(p => !string.IsNullOrEmpty(p));
            switch (form)
            {
                case Form.Quoted: valid = valid.Select(p => "\"" + p + "\""); break;
                case Form.Name: valid = valid.Select(p => Part(p, false)); break;
                case Form.Parent:
                    valid = valid.Select(p => Part(p, true))
                        .Distinct(StringComparer.OrdinalIgnoreCase);
                    break;
            }
            return string.Join(Environment.NewLine, valid);
        }

        static void Copy(FrameworkElement owner, Func<IEnumerable<string>> paths, Form form)
        {
            var text = Format(paths(), form);
            if (text.Length != 0) Actions.CopyPath(text, Window.GetWindow(owner));
        }

        internal static void Keys(ListBox list, Func<IEnumerable<string>> paths)
        {
            list.KeyDown += (s, e) =>
            {
                if (e.Key != Key.C || list.SelectedItems.Count == 0 || Keyboard.FocusedElement is TextBoxBase) return;
                var mods = Keyboard.Modifiers;
                if (mods != ModifierKeys.Control && mods != (ModifierKeys.Control | ModifierKeys.Shift)) return;
                e.Handled = true;
                Copy(list, paths, mods == ModifierKeys.Control ? Form.Full : Form.Quoted);
            };
        }

        internal static MenuItem Add(ContextMenu menu, FrameworkElement owner, Func<IEnumerable<string>> paths,
            string label = "Copy path", bool shortcuts = true, Action ignored = null, bool canIgnore = true)
        {
            var copy = new MenuItem { Header = label, Icon = V.Icon("IcCopy", 14, V.Res("Text2")) };
            if (shortcuts) copy.InputGestureText = "Ctrl+C";
            copy.Click += (s, e) => Copy(owner, paths, Form.Full);
            menu.Items.Add(copy);
            var formats = new MenuItem { Header = Words.Get("Copy as") };
            void AddForm(string title, Form form)
            {
                var item = new MenuItem { Header = title };
                if (shortcuts && form == Form.Quoted) item.InputGestureText = "Ctrl+Shift+C";
                item.Click += (s, e) => Copy(owner, paths, form);
                formats.Items.Add(item);
            }
            AddForm(Words.Get("Quoted paths"), Form.Quoted);
            AddForm(Words.Get("Names only"), Form.Name);
            AddForm(Words.Get("Containing folders"), Form.Parent);
            menu.Items.Add(formats);
            if (canIgnore) AddIgnore(menu, paths, ignored);
            return copy;
        }

        internal static void AddIgnore(ContextMenu menu, Func<IEnumerable<string>> paths, Action ignored = null, string title = "Add to ignore list")
        {
            var item = new MenuItem { Header = title, Icon = V.Icon("IcShield", 14, V.Res("Text2")) };
            item.Click += (s, e) =>
            {
                if (Application.Current.MainWindow is MainWindow main && main.Ignore(paths())) ignored?.Invoke();
            };
            menu.Items.Add(item);
        }

        internal static void Attach<T>(ListBox list, Func<T, string> path, Action remove = null, Action ignored = null)
        {
            IEnumerable<string> Paths() => list.SelectedItems.OfType<T>().Select(path);
            Keys(list, Paths);
            var menu = list.ContextMenu = new ContextMenu();
            if (remove != null) menu.Items.Add(ToolList.RemoveItem(remove));
            var copy = Add(menu, list, Paths, ignored: ignored);
            list.ContextMenuOpening += (s, e) =>
            {
                if (e.Handled || !ToolList.PickRowAt(list, e) || remove == null && !Paths().Any(p => !string.IsNullOrEmpty(p)))
                {
                    e.Handled = true;
                    return;
                }
                copy.Header = list.SelectedItems.Count == 1 ? Words.Get("Copy path") : Words.Get("Copy paths");
            };
        }
    }
}
