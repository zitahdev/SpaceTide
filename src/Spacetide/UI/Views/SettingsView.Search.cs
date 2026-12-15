using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace Spacetide.UI.Views
{
    public sealed partial class SettingsView
    {
        TextBlock _summary;
        StackPanel _nothing;
        TextBlock _nothingTitle;
        string[] _markWords;
        bool _near;
        int _marking;   // the search whose words are to be marked: a later one calls off an earlier one's marks
        int _builds;        // which build of the page this is: sections still to come from an earlier one are left out
        int _shownGroups;   // the sections of the search's results on the page so far
        const int FirstScreen = 12;   // settings: about what a window shows

        /// <summary>
        /// The other words people use for a setting, by its name: found by them as by its own ("dark mode" finds Light
        /// or dark, "zoom" Interface size).  Not shown anywhere.
        /// </summary>
        static readonly Dictionary<string, string> SearchWords = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Display language"] = "language windows automatic locale idioma langue sprache lingua язык 语言 言語 언어 اللغة भाषा bahasa",
            ["Save and reopen scans"] = "cache restore remember last scan results startup open",
            ["Refresh on startup"] = "update rescan check open start launch",
            ["Show startup scan progress"] = "progress card update",
            ["Start as administrator"] = "admin elevated elevation uac rights permissions run as fast scan",
            ["Fast scan reminder"] = "admin notice message prompt warning",
            ["Copy and move in File Explorer"] = "context menu right click quick transfer copy move verify shell",
            ["File Explorer shortcut"] = "context menu right click shell integration analyze send to",
            ["Task scheduling"] = "queue parallel jobs concurrent one at a time background",
            ["Keep running in the system tray"] = "notification area background minimize close icon clock low space warning threshold startup sign in",
            ["Low space warning"] = "disk space alerts threshold percentage free nearly full",
            ["Start in the tray at sign-in"] = "startup boot login logon autostart autorun with windows",
            ["Disk space alerts"] = "notification warning low free space full drive",
            ["Restore default settings"] = "reset defaults factory original",
            ["Light or dark"] = "theme dark mode night mode light mode colors color scheme appearance",
            ["Dark palette"] = "theme colors look accent high contrast",
            ["Light palette"] = "theme colors look accent high contrast",
            ["Icon theme"] = "icons symbols style pack shapes outline line pixel retro navigation toolbar files folders",
            ["Sidebar icon colors"] = "icons navigation colours colorful monochrome multicolor",
            ["Simple view"] = "fewer tools more tools basic beginner minimal sidebar",
            ["Classic layout"] = "compact dense density padding rounded edges windows",
            ["Interface size"] = "scale zoom font text size dpi bigger smaller compact large",
            ["Zoom"] = "scale magnify bigger smaller text size font ctrl wheel",
            ["Sidebar width"] = "navigation menu tools list narrow wide panel",
            ["Divider size"] = "splitter resize grab handle pane",
            ["Task animation"] = "spinner chomper pacman pac man pulse progress indicator busy loading",
            ["Progress bars"] = "load loading motion animation still sweep blocks segmented chomper pacman pac man progress indicator",
            ["Animations"] = "motion fade transitions effects reduce slide",
            ["Memory use"] = "ram usage megabytes status title bar",
            ["How drives are scanned"] = "mft fast scan standard scan ntfs fat exfat method",
            ["Folders read at once"] = "threads parallel cores cpu speed workers",
            ["Scan priority"] = "background games cpu performance slow low",
            ["Refresh changed folders"] = "change journal usn f5 update",
            ["Look up permission account names"] = "sid domain controller users groups security ntfs",
            ["Track changes while SpaceTide is closed"] = "change journal helper background follow",
            ["Read duplicates directly from the drive"] = "raw fast hashing compare",
            ["Frequency"] = "schedule automatic timer hourly daily weekly monthly interval days time locations",
            ["Sizes"] = "on disk logical cloud onedrive allocated size on disk",
            ["Units"] = "kib mib gib 1024 1000 binary decimal",
            ["Size unit"] = "bytes kb mb gb tb pb format",
            ["Decimal places"] = "digits precision rounding decimals format",
            ["Last change"] = "file date time format timestamp modified seconds age absolute relative",
            ["Compare bars with"] = "percentage percent relative absolute parent folder total location windirstat",
            ["Bold large folders"] = "highlight threshold emphasis treesize percentage",
            ["Bar color"] = "size proportion bars color tree gradient levels windirstat",
            ["Level colors"] = "size proportion bars color tree palette swatches",
            ["Hide empty folders"] = "empty folders zero bytes",
            ["Show free space"] = "drive capacity available unused disk space tree",
            ["Show unaccounted space"] = "unknown missing disk space tree",
            ["Show hard links"] = "hardlinks hardlink shared file names ntfs tree",
            ["Ignored paths"] = "exclude exclusions ignore skip hide filtering files folders directories",
            ["Hidden folders"] = "exclude ignore skip filter patterns regex regular expressions wildcard",
            ["Hidden files"] = "exclude ignore skip filter patterns regex regular expressions wildcard",
            ["Only files named"] = "include filter patterns regex regular expressions wildcard",
            ["Record every scan"] = "history snapshots changes growth",
            ["Remember recent searches"] = "history privacy suggestions",
            ["Recent searches"] = "history privacy suggestions clear",
            ["Data folder"] = "appdata location settings ini files",
            ["Chart to customize"] = "graph visualization",
        };

        TextBlock SearchSummary()
        {
            _summary = new TextBlock { Style = V.StyleOf("Sub"), Margin = V.Space(top: 18) };
            return _summary;
        }

        /// <summary>What the page says when the search finds nothing: the words it looked for, and some to try.</summary>
        FrameworkElement NothingFound()
        {
            _nothing = new StackPanel { Margin = V.Space(top: 40), HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 480 };
            _nothing.Children.Add(new LayoutBorder(16)
            {
                Width = 56, Height = 56, Background = V.Res("AccentSoft"), HorizontalAlignment = HorizontalAlignment.Center,
                Child = V.Icon("IcSearch", 24, V.Res("AccentHover")),
            });
            _nothingTitle = new TextBlock { Style = V.StyleOf("H3"), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = V.Space(top: 16) };
            _nothing.Children.Add(_nothingTitle);
            var hint = new TextBlock { Text = Words.Get("Check the spelling, or try one of these:"), Style = V.StyleOf("Sub"), TextAlignment = TextAlignment.Center, Margin = V.Space(top: 6) };
            _nothing.Children.Add(hint);
            var tries = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = V.Space(top: 14) };
            foreach (string word in new[] { "Theme", "Zoom", "Tray", "Schedule", "Units", "Filters", "Treemap", "History" })
            {
                var button = V.Button(word, (s, e) =>
                {
                    _search.Text = word;
                    _search.Focus();
                    _search.CaretIndex = word.Length;
                }, "Quiet");
                button.Margin = V.Space(left: 4, right: 4, bottom: 8);
                tries.Children.Add(button);
            }
            _nothing.Children.Add(tries);
            return _nothing;
        }

        /// <summary>The top of a section's part of the search's results, with the way to the section itself.</summary>
        FrameworkElement GroupHeading(Category c)
        {
            var row = new DockPanel { Margin = V.Space(top: 24, bottom: -4) };
            var label = new TextBlock { Text = "Open " + c.Name, Margin = V.Space(right: 7), Foreground = V.Res("Accent2"), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
            var open = new Button
            {
                Style = V.StyleOf("LinkButton"),
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { label, V.Icon("IcChevronRight", 9, V.Res("Accent2")) } },
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Show every setting in " + c.Name,
            };
            System.Windows.Automation.AutomationProperties.SetName(open, "Open " + c.Name);
            open.Click += (s, e) => ShowCategory(c.Key);
            DockPanel.SetDock(open, Dock.Right);
            row.Children.Add(open);
            var name = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            name.Children.Add(V.Icon(c.Icon, 15, V.Res("AccentHover")));
            var title = V.Text(c.Name, "H3");
            title.Margin = V.Space(left: 9);
            title.VerticalAlignment = VerticalAlignment.Center;
            name.Children.Add(title);
            c.GroupCount = V.Text("", "H3", weight: FontWeights.Normal);
            c.GroupCount.Margin = V.Space(left: 9);
            c.GroupCount.VerticalAlignment = VerticalAlignment.Center;
            c.GroupCount.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            name.Children.Add(c.GroupCount);
            row.Children.Add(name);
            return row;
        }

        /// <summary>
        /// Leaves on the page the settings that have every word of the search box in them (<see cref="SettingsSearch"/>):
        /// in their name, their sentence, their choices and buttons, the heading of their card or the name of their
        /// section ("appearance" shows that section whole), or the other words people use for them.  When none has
        /// every word, the ones a letter or two off are shown instead, and the page says so.  What was found is marked
        /// in each name and sentence once it is on screen, unless more is typed first: the marks cost more than the
        /// search.  Without a search the page is as <see cref="Build"/> made it.
        /// </summary>
        void Filter()
        {
            _marking++;
            if (!_searched)
            {
                SyncNav();
                return;
            }
            string[] words = SettingsSearch.Words(_search.Text);
            bool near = false;
            int total = FindMatches(words, false);
            if (total == 0)
            {
                total = FindMatches(words, true);
                near = total > 0;
            }
            foreach (var card in _cards)
            {
                if (card.Section.Found == 0) continue;   // the section itself is hidden
                bool above = false;
                foreach (var (row, line) in card.Rows)
                {
                    Show(row, row.Match);
                    if (line != null) Show(line, row.Match && above);
                    above |= row.Match;
                }
                Show(card.Card, above);
            }
            string query = _search.Text.Trim();
            int sections = 0, shownRows = 0;
            for (int i = 0; i < _categories.Length; i++)
            {
                var c = _categories[i];
                int n = c.Found;
                if (n > 0) sections++;
                if (i < _shownGroups)
                {
                    Reveal(c, n > 0);
                    shownRows += n;
                }
                string count = n == 1 ? "1 setting" : n + " settings";
                if (c.GroupCount.Text != count) c.GroupCount.Text = count;
            }
            _summary.Text = total == 0 ? "" : near
                ? $"Nothing matches “{query}” exactly. " + (total == 1 ? "This setting is the closest." : $"These {total} settings are the closest.")
                : total == 1 ? Words.Get("1 setting matches your search.")
                : $"{total} settings" + (sections > 1 ? $" in {sections} sections" : "") + " match your search.";
            _summary.Visibility = total == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (total == 0)
            {
                if (_nothing == null) _body.Children.Add(NothingFound());
                _nothingTitle.Text = $"No settings match “{query}”";
            }
            if (_nothing != null) Show(_nothing, total == 0);
            while (_shownGroups < _categories.Length && shownRows < FirstScreen) shownRows += ShowNextGroup();
            SyncNav();
            _markWords = Array.Exists(words, w => w.Length >= 2) ? words : null;
            _near = near;
            QueueViewport();
        }

        bool _viewportQueued;

        // Read positions after layout. A scroll and several keystrokes can share one pass over the latest results.
        void QueueViewport()
        {
            if (_viewportQueued || (!_searched && _preview == null)) return;
            _viewportQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(PaintViewport));
        }

        void PaintViewport()
        {
            _viewportQueued = false;
            _preview?.ShowInViewport(_scroll, browsing: !_searched);
            if (!_searched || _scroll.ViewportHeight <= 0) return;
            foreach (var card in _cards)
            {
                if (!card.Card.IsVisible) continue;
                foreach (var (row, _) in card.Rows)
                {
                    if (!row.Match || row.MarkedQuery == _marking || !row.IsArrangeValid || !row.IsVisible) continue;
                    double top = row.TranslatePoint(new Point(), _scroll).Y;
                    if (top >= _scroll.ViewportHeight) return;
                    if (top + row.ActualHeight <= 0) continue;
                    Mark(row, _markWords, _near);
                    row.MarkedQuery = _marking;
                }
            }
        }

        /// <summary>
        /// Puts the sections of the search's results on the page in their order: those that fill the window with the
        /// letter typed, the others in batches between keystrokes.  A word
        /// that finds most settings shows at once instead of after all of them are laid out.
        /// </summary>
        void QueueRemainingGroups()
        {
            if (_shownGroups == _categories.Length) return;
            int build = _builds;
            void Continue()
            {
                if (build != _builds) return;
                int count = 0;
                while (_shownGroups < _categories.Length && count < FirstScreen) count += ShowNextGroup();
                if (_shownGroups < _categories.Length) Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Continue));
            }
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Continue));
        }

        /// <summary>Every section of the search's results on the page now: to go to one of them, or to the first setting.</summary>
        void ShowAllGroups()
        {
            while (_searched && _shownGroups < _categories.Length) ShowNextGroup();
        }

        /// <summary>The next section of the results on the page, over "nothing found"; how many settings it shows.</summary>
        int ShowNextGroup()
        {
            var c = _categories[_shownGroups++];
            Reveal(c, c.Found > 0);
            return c.Found;
        }

        static void Show(UIElement element, bool visible)
        {
            var value = visible ? Visibility.Visible : Visibility.Collapsed;
            if (element.Visibility != value) element.Visibility = value;
        }

        int FindMatches(string[] words, bool near)
        {
            foreach (var c in _categories) c.Found = 0;
            int total = 0;
            foreach (var card in _cards)
            {
                foreach (var (row, _) in card.Rows)
                {
                    if (row.Folded == null)
                    {
                        var text = new StringBuilder(card.Section.Name).Append(' ').Append(card.Heading).Append(' ')
                            .Append(row.Keys).Append(' ').Append(row.TitleText).Append(' ').Append(row.AboutText).Append(' ');
                        // A preview reused from browsing can already contain a legend of sample filenames.
                        if (!(row.Control is Controls.ChartPreview)) Says(row.Control, text);
                        row.Folded = SettingsSearch.Fold(text.ToString(), null);
                    }
                    if (near && row.FoldedWords == null) row.FoldedWords = SettingsSearch.Split(row.Folded);
                    row.Match = SettingsSearch.Matches(row.Folded, row.FoldedWords, words, near);
                    if (row.Match) { card.Section.Found++; total++; }
                }
            }
            return total;
        }

        /// <summary>Everything a row says, as the search reads it: its texts, and what its choices and buttons are called.</summary>
        static void Says(object part, StringBuilder into)
        {
            if (part is string label) into.Append(label).Append(' ');
            else if (part is TextBlock text) into.Append(text.Text).Append(' ');
            else if (part is DependencyObject parent)
                foreach (object child in LogicalTreeHelper.GetChildren(parent)) Says(child, into);
        }

        /// <summary>The words found, marked in a row's name and sentence (null: as they were written).</summary>
        static void Mark(SettingRow row, string[] words, bool near)
        {
            if (words == null && !row.TitleMarked && !row.AboutMarked) return;
            row.TitleMarked = Mark(row.Title, row.TitleText, words, near, row.TitleMarked);
            if (row.About != null) row.AboutMarked = Mark(row.About, row.AboutText, words, near, row.AboutMarked);
        }

        /// <summary>Marks the words in one text; whether any were.</summary>
        static bool Mark(TextBlock block, string text, string[] words, bool near, bool wasMarked)
        {
            var marks = words == null ? null : SettingsSearch.Marks(text, words, near);
            if (marks == null || marks.Count == 0)
            {
                // the text is still what it was, so setting it again would change nothing: the marks are taken off
                if (wasMarked)
                {
                    block.Inlines.Clear();
                    block.Inlines.Add(new Run(text));
                }
                return false;
            }
            block.Inlines.Clear();
            int at = 0;
            Brush mark = V.Res("MatchMark");
            foreach (var (start, length) in marks)
            {
                if (start > at) block.Inlines.Add(new Run(text.Substring(at, start - at)));
                block.Inlines.Add(new Run(text.Substring(start, length)) { Background = mark });
                at = start + length;
            }
            if (at < text.Length) block.Inlines.Add(new Run(text.Substring(at)));
            return true;
        }

        /// <summary>Enter or Down in the search box: the keyboard to the first setting found.</summary>
        bool FocusFirstResult()
        {
            foreach (var card in _cards)
            {
                if (card.Section.Found == 0 || card.Card.Visibility != Visibility.Visible) continue;
                // Early matches may contain only disabled controls. Continue into later sections if needed.
                if (card.Section.Slot.Visibility != Visibility.Visible) ShowAllGroups();
                foreach (var (row, _) in card.Rows)
                {
                    if (row.Visibility != Visibility.Visible) continue;
                    var target = FirstFocusable(row.Control);
                    if (target == null) continue;
                    target.Focus();
                    if (target is FrameworkElement element) element.BringIntoView();
                    return true;
                }
            }
            return false;
        }

        /// <summary>The chosen one of a row of segments, else the first control in it that takes the keyboard.</summary>
        static UIElement FirstFocusable(DependencyObject root)
        {
            UIElement first = null;
            var stack = new Stack<DependencyObject>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                var node = stack.Pop();
                if (node is Control element && element.Focusable && element.IsVisible && element.IsEnabled)
                {
                    if (element is RadioButton radio && radio.IsChecked == true) return radio;
                    first ??= element;
                }
                for (int i = VisualTreeHelper.GetChildrenCount(node) - 1; i >= 0; i--) stack.Push(VisualTreeHelper.GetChild(node, i));
            }
            return first;
        }
    }
}
