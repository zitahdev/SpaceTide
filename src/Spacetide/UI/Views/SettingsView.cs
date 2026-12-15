using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    /// <summary>
    /// Every preference in one place, in sections listed beside the page: one section shows at a time, and the search
    /// over them finds a setting in any of them.  Each row is one sentence and one control; changes apply at once and
    /// are saved to settings.ini.  The page keeps its search, focus and scroll position when a setting changes elsewhere.
    /// </summary>
    public sealed partial class SettingsView : UserControl, IActivatable
    {
        readonly MainWindow _main;

        /// <summary>A section of the page: its place in the list beside it, and how it puts its cards on the page.</summary>
        sealed class Category
        {
            public string Key, Name, Icon, About;
            public Action<Panel> Add;
            public RadioButton Nav;
            public TextBlock NavCount;       // how many settings the search found in it
            public bool Reusable;            // these cards have no folds and CanReuse checks their live values
            public FrameworkElement PageTitle, SearchTitle;
            public int NavFound = -1;
            public readonly Decorator Slot = new Decorator { Visibility = Visibility.Collapsed };
            public StackPanel Group;         // its part of the search's results
            public TextBlock GroupCount;
            public readonly List<CardInfo> Cards = new List<CardInfo>();
            public int Found;                // how many of its settings the search found
        }

        readonly Category[] _categories;
        /// <summary>The section on show, while the app runs.</summary>
        static string _shown = "general";
        bool _syncingNav;

        const double NavWidth = 206, Gap = 28;

        readonly SearchBox _search = new SearchBox { Tag = Words.Get("Search settings (Ctrl+F)"), OffersRegex = false, VerticalAlignment = VerticalAlignment.Center };
        readonly StackPanel _nav = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Margin = V.Space(top: 18) };
        readonly StackPanel _body = new StackPanel { MaxWidth = V.ReadingPage, HorizontalAlignment = HorizontalAlignment.Left };
        readonly ScrollViewer _scroll;
        bool _searched;   // the cards were built to be searched: every section's, nothing folded away
        readonly List<CardInfo> _cards = new List<CardInfo>();
        Category _building;   // the section whose cards are being made

        public SettingsView(MainWindow main)
        {
            _main = main;
            _categories = new[]
            {
                NewSection("general", "General", "IcCog", "Startup, background tasks and Windows integration.", AddGeneral, reusable: true),
                NewSection("appearance", "Appearance", "IcSparkle", "Colors, icons, layout, zoom and motion.", AddAppearance, reusable: true),
                NewSection("sizes", "Sizes and lists", "IcSizes", "File sizes, dates and the number of results per page.", AddSizes, reusable: true),
                NewSection("explore", "Explore", "IcFolderOpen", "Folder highlights, proportion bars and filters.", AddExploreSettings),
                NewSection("charts", "Charts", "IcPie", "Chart shortcuts, palettes and detail in Explore.", AddCharts, reusable: true),
                NewSection("scanning", "Scanning", "IcBolt", "Scan speed, refresh and access to files.", AddScanning, reusable: true),
                NewSection("ignore", "Ignore list", "IcShield", "Exclude files and folders throughout SpaceTide.", AddIgnoreList),
                NewSection("schedule", "Scheduled scans", "IcCalendar", "When to check for changes and which locations to scan.", AddSchedule, reusable: true),
                NewSection("data", "History and data", "IcHistory", "Saved scans, undo history and other data on this PC.", AddData),
            };
            foreach (var c in _categories)
            {
                string group = c.Key switch { "general" => "Application", "explore" => "Explore results", "scanning" => "Scans and storage", _ => null };
                if (group != null)
                {
                    var label = V.Text(Words.Get(group), "Label");
                    label.Margin = V.Space(left: 12, top: _nav.Children.Count == 0 ? 0 : 16, bottom: 5);
                    _nav.Children.Add(label);
                }
                _nav.Children.Add(NavItem(c));
                _body.Children.Add(c.Slot);
            }

            var titles = new StackPanel();
            titles.Children.Add(V.Text(Words.Get("Settings"), "H1"));
            var sub = V.Text(Words.Get("Changes save automatically."), "Sub");
            sub.Margin = V.Space(top: 4);
            titles.Children.Add(sub);
            // as wide as the list and the cards under it: the search box ends where they do (the scroll bar's room too)
            var head = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
            head.Children.Add(titles);
            _search.Margin = V.Space(left: 24);
            AutomationProperties.SetName(_search, Words.Get("Search settings"));
            Grid.SetColumn(_search, 1);
            head.Children.Add(_search);
            _search.FilterChanged += (s, e) =>
            {
                if (Searching != _searched) SetSearchMode();
                else if (_searched && EditorKind() != _shownEditor) Build();
                else Filter();
            };
            _search.PreviewKeyDown += (s, e) =>
            {
                if ((e.Key == Key.Enter || e.Key == Key.Down) && _searched && FocusFirstResult()) e.Handled = true;
            };

            var content = new Border { Padding = V.Space(left: (int)Gap, right: 24, bottom: 24), Child = _body };
            _scroll = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

            _scroll.ScrollChanged += (s, e) => { if (e.OriginalSource == _scroll) QueueViewport(); };

            // the page: the heading over the list of sections and the section, the two in the middle of a wide window
            var page = new SettingsGrid(head);
            page.SetResourceReference(MarginProperty, "SettingsInset");
            page.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            page.ColumnDefinitions.Add(new ColumnDefinition());
            page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            page.RowDefinitions.Add(new RowDefinition());
            Grid.SetColumn(head, 1);
            Grid.SetColumnSpan(head, 2);
            page.Children.Add(head);
            var navigation = new ScrollViewer
            {
                Content = _nav, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false
            };
            var sections = SectionGrid.Create("settings", "Categories|Settings", 22, navigation, _scroll);
            // Keep the grip alongside the categories even when a search leaves the page mostly empty.
            var divider = sections.ColumnDivider;
            divider.VerticalAlignment = VerticalAlignment.Top;
            divider.Margin = _nav.Margin;
            divider.SetResourceReference(BackgroundProperty, "CardLine");
            void FitDivider(object sender, SizeChangedEventArgs e)
            {
                divider.Height = Math.Min(_nav.ActualHeight, Math.Max(0, navigation.ActualHeight - _nav.Margin.Top));
            }
            _nav.SizeChanged += FitDivider;
            navigation.SizeChanged += FitDivider;
            Grid.SetRow(sections, 1);
            Grid.SetColumn(sections, 1);
            Grid.SetColumnSpan(sections, 2);
            page.Children.Add(sections);
            Content = page;
        }

        sealed class SettingsGrid : Grid
        {
            readonly Grid _heading;
            readonly ColumnDefinition _spacer = new ColumnDefinition();

            public SettingsGrid(Grid heading)
            {
                _heading = heading;
                ColumnDefinitions.Add(_spacer);
            }

            protected override Size MeasureOverride(Size available)
            {
                const double pageWidth = NavWidth + Gap + V.ReadingPage;
                double room = available.Width - Margin.Left - SystemParameters.VerticalScrollBarWidth;
                double left = double.IsPositiveInfinity(room) ? 0 : Math.Max(0, Math.Floor((room - pageWidth) / 2));
                var spacer = new GridLength(left);
                if (_spacer.Width != spacer) _spacer.Width = spacer;
                double width = Math.Max(0, Math.Min(pageWidth, room - left));
                if (_heading.Width != width) _heading.Width = width;
                return base.MeasureOverride(available);
            }
        }

        static Category NewSection(string key, string name, string icon, string about, Action<Panel> add, bool reusable = false) =>
            new Category { Key = key, Name = Words.Get(name), Icon = icon, About = Words.Get(about), Add = add, Reusable = reusable };

        public void Activated()
        {
            if (_searched || !CurrentControls || !CanReuse(Shown)) Build();
            else
            {
                foreach (var c in _categories)
                    if (c != Shown) Discard(c);
                QueueViewport();
            }
        }

        /// <summary>Shows the settings as they are now (something outside this page changed one).</summary>
        public void Refresh() => Build();

        internal void ShowTaskAnimation() => _search.Text = Words.Get("Task animation");

        /// <summary>Opens a section of the page, as a click on its name in the list does (the search is emptied).</summary>
        internal void ShowCategory(string key)
        {
            _shown = Array.Exists(_categories, c => c.Key == key) ? key : _categories[0].Key;
            if (_search.Text.Length > 0) _search.Text = "";   // builds the section
            else Build();
            _scroll.ScrollToTop();
        }

        void ShowCard(string section, string heading)
        {
            ShowCategory(section);
            _scroll.UpdateLayout();
            var card = _cards.Find(c => c.Heading == heading)?.Card;
            if (card != null) _scroll.ScrollToVerticalOffset(Math.Max(0, card.TranslatePoint(new Point(), (UIElement)_scroll.Content).Y - 8));
        }

        /// <summary>Ctrl+F: the keyboard to the search box, unless it is there already (then Ctrl+F is Search's).</summary>
        internal bool FocusSearch()
        {
            if (_search.IsKeyboardFocusWithin) return false;
            _search.Focus();
            _search.SelectAll();
            return true;
        }

#if TESTS
        internal ScrollViewer Scroller => _scroll;
        internal SearchBox SearchField => _search;
        internal IEnumerable<string> CategoryKeys { get { foreach (var c in _categories) yield return c.Key; } }
#endif

        static Settings S => Settings.Current;

        bool Searching => _search.Text.Trim().Length > 0;

        Category Shown => Array.Find(_categories, c => c.Key == _shown) ?? _categories[0];

        // ------------------------------------------------------------------ the list of sections

        RadioButton NavItem(Category c)
        {
            var name = new TextBlock { Text = c.Name, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            var item = new RadioButton
            {
                Style = V.StyleOf("SettingsSection"), GroupName = "settings-section", Content = name,
                Margin = V.Space(top: 1, bottom: 1), ToolTip = c.About, IsChecked = c.Key == _shown,
            };
            item.SetResourceReference(TagProperty, c.Icon);
            AutomationProperties.SetName(item, c.Name);
            AutomationProperties.SetAutomationId(item, "settings-section-" + c.Key);
            item.Checked += (s, e) =>
            {
                if (_syncingNav) return;
                if (_searched) { JumpTo(c); return; }   // the search's results stay: its part of them comes up
                _shown = c.Key;
                Build();
                _scroll.ScrollToTop();
            };
            c.Nav = item;
            return item;
        }

        static void AddNavCount(Category c)
        {
            var name = (TextBlock)c.Nav.Content;
            c.Nav.Content = null;
            c.NavCount = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = V.Space(left: 8) };
            c.NavCount.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            var content = new DockPanel();
            DockPanel.SetDock(c.NavCount, Dock.Right);
            content.Children.Add(c.NavCount);
            content.Children.Add(name);
            c.Nav.Content = content;
        }

        /// <summary>The list says which section is on show, or, while the page is searched, how much each has.</summary>
        void SyncNav()
        {
            _syncingNav = true;
            foreach (var c in _categories)
            {
                if (!_searched)
                {
                    c.Nav.IsChecked = c.Key == _shown;
                    if (c.NavFound == -1) continue;
                    c.NavFound = -1;
                    c.Nav.IsEnabled = true;
                    if (c.NavCount != null) Show(c.NavCount, false);
                    AutomationProperties.SetItemStatus(c.Nav, "");
                    continue;
                }
                int n = c.Found;
                c.Nav.IsChecked = false;   // the results are every section's; a click brings one's part up
                if (n == c.NavFound) continue;
                c.NavFound = n;
                c.Nav.IsEnabled = n > 0;
                if (n > 0)
                {
                    if (c.NavCount == null) AddNavCount(c);
                    c.NavCount.Text = n.ToString();
                }
                if (c.NavCount != null) Show(c.NavCount, n > 0);
                AutomationProperties.SetItemStatus(c.Nav, n == 1 ? "1 setting found" : n + " settings found");
            }
            _syncingNav = false;
        }

        /// <summary>A section's part of the search's results to the top of the page.</summary>
        void JumpTo(Category c)
        {
            if (c.Group == null || c.Found == 0) return;
            ShowAllGroups();
            _scroll.UpdateLayout();
            var at = c.Group.TranslatePoint(new Point(), (UIElement)_scroll.Content);
            _scroll.ScrollToVerticalOffset(Math.Max(0, at.Y - 8));
        }

        /// <summary>The top of a section: its name and what it holds, by its icon.</summary>
        static FrameworkElement PageHeading(Category c)
        {
            var row = new DockPanel { Margin = V.Space(top: 18, bottom: 2) };
            row.Children.Add(new LayoutBorder(11)
            {
                Width = 40, Height = 40, Background = V.Res("AccentSoft"), VerticalAlignment = VerticalAlignment.Center,
                Child = V.Icon(c.Icon, 19, V.Res("AccentHover")),
            });
            var text = new StackPanel { Margin = V.Space(left: 14), VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(V.Text(c.Name, "H2"));
            var about = V.Text(c.About, "Sub");
            about.Margin = V.Space(top: 2);
            text.Children.Add(about);
            row.Children.Add(text);
            return row;
        }

        // ------------------------------------------------------------------ building blocks

        /// <summary>A card of the page, with what the search needs of it.</summary>
        sealed class CardInfo
        {
            public Border Card;
            public string Heading;
            public Category Section;
            public Func<FrameworkElement> Example;
            public FrameworkElement Sample;
            public readonly List<(SettingRow Row, Border Line)> Rows = new List<(SettingRow Row, Border Line)>();
        }

        Border Section(string icon, string title, params FrameworkElement[] rows) => Section(icon, title, null, rows);

        Border Section(string icon, string title, Func<FrameworkElement> example, params FrameworkElement[] rows)
        {
            var card = new Border { Style = V.StyleOf("Card") };
            card.SetResourceReference(MarginProperty, "SectionMargin");
            card.SetResourceReference(Border.PaddingProperty, "SectionPadding");
            var sp = new StackPanel();
            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = V.Space(bottom: 4) };
            head.Children.Add(new LayoutBorder(8)
            {
                Width = 28, Height = 28, Background = V.Res("AccentSoft"), VerticalAlignment = VerticalAlignment.Center,
                Child = V.Icon(icon, 14, V.Res("AccentHover")),
            });
            title = Words.Get(title);
            var t = V.Text(title, "H3", size: 15);
            t.Margin = V.Space(left: 11);
            t.VerticalAlignment = VerticalAlignment.Center;   // level with the middle of its icon
            head.Children.Add(t);
            sp.Children.Add(head);
            var info = new CardInfo { Card = card, Heading = title, Section = _building, Example = example };
            bool first = true;
            foreach (var row in rows)
            {
                if (row == null) continue;   // a row that does not apply as things are set
                if (row is MoreRows more)   // the page is searched: its rows are the card's, each with its own line
                {
                    sp.Children.Add(more);
                    info.Rows.AddRange(more.Rows);
                }
                else
                {
                    var line = first ? null : new Border { Height = 1, Background = V.Res("Line") };
                    if (line != null) sp.Children.Add(line);
                    sp.Children.Add(row);
                    if (row is SettingRow setting) info.Rows.Add((setting, line));
                }
                first = false;
            }
            card.Child = sp;
            _building.Cards.Add(info);
            return card;
        }

        Border Section(string icon, string title, List<FrameworkElement> rows) => Section(icon, title, rows.ToArray());

        /// <summary>The rows under a collapsed group, each with the line over it.</summary>
        sealed class MoreRows : StackPanel
        {
            public readonly List<(SettingRow Row, Border Line)> Rows = new List<(SettingRow Row, Border Line)>();
        }

        /// <summary>The settings of a section most people leave alone, grouped by topic (the same fold as
        /// everywhere, <see cref="V.Fold"/>); open from the start when one of them was changed.  While the page is
        /// searched nothing is folded away: the rows come back as they are, for the search to show the ones it finds.</summary>
        FrameworkElement More(string key, string title, bool changed, params FrameworkElement[] rows)
        {
            var sp = new MoreRows();
            foreach (var r in rows)
            {
                if (r == null) continue;
                var line = new Border { Height = 1, Background = V.Res("Line") };
                sp.Children.Add(line);
                sp.Children.Add(r);
                if (r is SettingRow setting) sp.Rows.Add((setting, line));
            }
            if (_searched) return sp;
            title = Words.Get(title);
            var fold = V.Fold("settings-" + key, title, title, changed, sp);
            fold.Margin = V.Space(top: 2);
            return fold;
        }

        /// <summary>
        /// One setting: its name and sentence on the left, its control on the right - or, where the row is too narrow
        /// for both side by side (a small window, a wide control), its control under them.
        /// </summary>
        sealed class SettingRow : Panel
        {
            internal readonly TextBlock Title, About;
            internal readonly string TitleText, AboutText;   // as written, for the marks of a search to be taken off again
            internal readonly FrameworkElement Control;
            internal readonly bool Wide;          // a list under its name, the whole width
            internal readonly string Keys;        // the other words people use for it
            internal string Folded;               // all it says, as the search compares it
            internal string[] FoldedWords;
            internal bool Match;
            internal int MarkedQuery;
            internal bool TitleMarked, AboutMarked;   // the search's words are marked in its name, in its sentence
            bool _stacked;

            const double Space = 24, LeastText = 230, Under = 10;

            internal SettingRow(string title, string about, FrameworkElement control, bool wide)
            {
                TitleText = Words.Get(title);
                AboutText = Words.Get(about);
                Title = new TextBlock { Text = TitleText, FontSize = 13.5, Foreground = V.Res("Text"), TextWrapping = TextWrapping.Wrap };
                Children.Add(Title);
                if (!string.IsNullOrEmpty(about))
                {
                    About = new TextBlock { Text = AboutText, Style = V.StyleOf("Caption"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = V.Space(top: 3), LineHeight = 17 };
                    Children.Add(About);
                }
                Control = control;
                Wide = wide;
                SearchWords.TryGetValue(title, out string keys);
                Keys = TitleText == title ? keys : title + " " + keys;
                SetResourceReference(MarginProperty, "SettingMargin");
                Children.Add(control);
            }

            double TextHeight => Title.DesiredSize.Height + (About?.DesiredSize.Height ?? 0);

            protected override Size MeasureOverride(Size available)
            {
                var full = new Size(available.Width, double.PositiveInfinity);
                Control.Measure(Wide ? full : new Size(double.PositiveInfinity, double.PositiveInfinity));
                var control = Control.DesiredSize;
                _stacked = !Wide && available.Width - control.Width - Space < LeastText;
                if (_stacked)
                {
                    Control.Measure(full);
                    control = Control.DesiredSize;
                }
                bool under = Wide || _stacked;
                var label = under ? full : new Size(available.Width - control.Width - Space, double.PositiveInfinity);
                Title.Measure(label);
                About?.Measure(label);
                double textWidth = Math.Max(Title.DesiredSize.Width, About?.DesiredSize.Width ?? 0);
                double width = Wide ? Math.Max(textWidth, control.Width) :
                    double.IsInfinity(available.Width) ? textWidth + Space + control.Width : available.Width;
                return new Size(width, under ? TextHeight + (_stacked ? Under : 0) + control.Height : Math.Max(TextHeight, control.Height));
            }

            protected override Size ArrangeOverride(Size final)
            {
                var control = Control.DesiredSize;
                bool under = Wide || _stacked;
                double top = under ? 0 : (final.Height - TextHeight) / 2;
                double width = under ? final.Width : Math.Max(0, final.Width - control.Width - Space);
                Title.Arrange(new Rect(0, top, width, Title.DesiredSize.Height));
                About?.Arrange(new Rect(0, top + Title.DesiredSize.Height, width, About.DesiredSize.Height));
                if (under)
                    Control.Arrange(new Rect(0, TextHeight + (_stacked ? Under : 0),
                        Wide ? final.Width : Math.Min(control.Width, final.Width), control.Height));
                else
                    Control.Arrange(new Rect(final.Width - control.Width, (final.Height - control.Height) / 2, control.Width, control.Height));
                return final;
            }
        }

        static FrameworkElement Row(string title, string description, FrameworkElement control)
        {
            var row = new SettingRow(title, description, control, wide: false);
            AutomationProperties.SetLabeledBy(control, row.Title);
            if (description != null) AutomationProperties.SetHelpText(control, row.AboutText);
            return row;
        }

        /// <summary>A row whose content takes the whole width under its title (lists).</summary>
        static FrameworkElement Wide(string title, FrameworkElement content)
        {
            content.Margin = V.Space(top: 8);
            return new SettingRow(title, null, content, wide: true);
        }

        static FrameworkElement Pair(FrameworkElement text, FrameworkElement button)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            text.Margin = V.Space(right: 14);
            text.VerticalAlignment = VerticalAlignment.Center;
            sp.Children.Add(text);
            sp.Children.Add(button);
            return sp;
        }

        static ToggleSwitch Toggle(bool value, Action<bool> set)
        {
            var c = new ToggleSwitch { IsChecked = value };
            c.Checked += (s, e) => { set(true); Settings.Current.Save(); };
            c.Unchecked += (s, e) => { set(false); Settings.Current.Save(); };
            return c;
        }

        /// <summary>A segmented choice whose every change is saved straight away.</summary>
        static Border Choice<T>(string group, T current, Action<T> set, params (string Label, T Value)[] options)
        {
            var host = V.Segments("settings-" + group, current, v =>
            {
                set(v);
                Settings.Current.Save();
            }, options);
            host.HorizontalAlignment = HorizontalAlignment.Stretch;   // the row places it
            return host;
        }
    }
}
