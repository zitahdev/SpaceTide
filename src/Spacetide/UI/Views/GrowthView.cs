using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Spacetide.Core;
using Spacetide.Core.Scanning;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    /// <summary>
    /// "What is eating my disk?" - every recorded scan of the drive on a tide chart; pick any earlier scan (or two of
    /// them) and the page lists the folders that grew or shrank in between.  Without any history it ranks folders by
    /// how much data was written to them recently.
    /// </summary>
    public sealed partial class GrowthView : UserControl, IActivatable
    {
        readonly MainWindow _main;
        readonly Grid _root = new Grid();
        readonly WrapPanel _liveLocations = new WrapPanel { Visibility = Visibility.Collapsed, Margin = V.Space(16, 8, 16, 0) };
        readonly StackPanel _page = new StackPanel();
        readonly ContentControl _empty = new ContentControl { Visibility = Visibility.Collapsed };
        readonly TideChart _chart = new TideChart { Height = 200, Margin = V.Space(top: 10) };
        readonly ScanCalendar _calendar = new ScanCalendar { Margin = V.Space(top: 8) };
        readonly Popup _historyPopup;
        readonly TextBlock _calendarHeading, _calendarHint, _historyFromText, _historyToText, _fromText, _toText;
        readonly RadioButton _historyFromButton, _historyToButton;
        readonly Button _calendarButton, _currentScan;
        int? _historyClosedAt;
        int _historyFrom, _historyTo;
        bool _historyPickingTo;
        bool _pickTo;
        RadioButton _allRange;
        TextBlock _tideTitle, _tideText;
        internal LocationButton Locations { get; } = new LocationButton();
        readonly WrapPanel _scopePaths = new WrapPanel();
        readonly TextBlock _scopeLine;
        readonly TextBlock _historyLine;
        readonly TextBlock _chartContext;
        readonly TextBlock _noComparison;
        readonly WrapPanel _pickDates = new WrapPanel { Visibility = Visibility.Collapsed };
        readonly RadioButton _fromDate, _toDate;
        readonly Button _previousScan, _nextScan;
        readonly TextBlock _snapSummary;
        readonly ListView _snapList;
        readonly HeaderSort _changeSort;
        readonly TextBlock _noChanges = V.Text("", "Caption");
        readonly System.Windows.Controls.Primitives.UniformGrid _stats = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Margin = V.Space(top: 18, bottom: 2) };
        // what changed, and the filters on it: computed once per comparison, filtered as the user types and clicks
        readonly StackPanel _filters = new StackPanel { Margin = V.Space(bottom: 10) };
        readonly SearchBox _changeSearch = new SearchBox { Tag = "Filter folders...", Width = 280 };
        readonly TextBlock _filterSummary;
        readonly ActiveFilterBar _changeFilters = new ActiveFilterBar { Margin = V.Space(top: 6) };
        readonly RadioButton _allChanges, _defaultMinimum;
        bool _clearingChangeFilters;
        readonly StackPanel _changePages;
        readonly Button _previousChanges, _nextChanges;
        readonly TextBlock _changeRange;
        List<Snapshots.Change> _changes = new List<Snapshots.Change>();
        bool _changesToNow;
        string _direction = "all";      // all, grew, shrank
        const long DefaultMinimum = 10L << 20;
        long _minChange = DefaultMinimum;
        List<Snapshots.Change> _matching;
        long _largestChange;
        int _changeOffset;
        int PageSize => Settings.Current.PageSize(PagedList.Growth);
        int _shownPageSize;
        readonly ListView _recentList;
        readonly HeaderSort _recentSort;
        readonly TextBlock _noRecent = V.Text("Nothing significant was written in this period.", "Caption");
        int[] _hotFolders = Array.Empty<int>();
        long _largestRecent;
        readonly TextBlock _recentSummary;
        const int DefaultRecentDays = 30;
        int _recentDays = new[] { 1, 7, 30, 90 }.Contains(Settings.Current.RecentDays) ? Settings.Current.RecentDays : DefaultRecentDays;
        FileTree _tree;
        int _scope = -2;
        string _target;
        bool DriveScope => _target.Length == 3 && _target[1] == ':' && _target[2] == '\\';
        int _sizeFormat;
        int _version = -1;
        int _compareToken;
        int _loadToken, _locationsToken;
        DateTime _shownAt;
        bool _recording;
#if TESTS
        internal int EarlierPointsForTest => _snaps.Count;
#endif
        List<Snapshots.Info> _snaps = new List<Snapshots.Info>();   // oldest first; the chart's points are these plus "now"
        /// <summary>The chart shows the drive's used space for a whole drive, else the scanned size.</summary>
        bool _useDriveSpace;
#if TESTS
        bool _pickOldest;   // screenshots: compare with the oldest scan rather than the latest

        public void PrepareForRender(string action)
        {
            if (action == "calendar")
            {
                _showCalendar = true;
                ShowScanHistory();
                return;
            }
            if (action != "oldest") return;
            _pickOldest = true;
            if (_snaps.Count > 1) OnPointPicked(0, false);
        }

        bool _showCalendar;   // screenshots: the calendar open
#else
        const bool _pickOldest = false;
#endif

        public GrowthView(MainWindow main)
        {
            _main = main;
            var heading = new DockPanel();
            var history = FileHistoryDialog.Link(main);
            history.Margin = V.Space(left: 14);
            DockPanel.SetDock(history, Dock.Right);
            heading.Children.Add(history);
            heading.Children.Add(V.Text("Changes over time", "H1"));
            _page.Children.Add(heading);
            var sub = V.Text("Compare folder sizes between scans or see which files changed recently.", "Sub");
            sub.Margin = V.Space(top: 4, bottom: 6);
            _page.Children.Add(sub);
            // what this history is of: only scans of exactly the same drives and folders are compared
            _scopeLine = V.Text("", "Caption");
            _scopeLine.TextWrapping = TextWrapping.Wrap;
            _scopeLine.TextTrimming = TextTrimming.None;
            Locations.Click += (s, e) => main.ChooseLocations("changes", _target, sharedFolder: true);
            _page.Children.Add(_scopePaths);
            _scopeLine.Margin = V.Space(bottom: 12);
            _page.Children.Add(_scopeLine);

            // ---- the tide: every scan of this drive
            var c1 = new Border { Style = V.StyleOf("Card") };
            var s1 = new StackPanel();
            var hdr1 = new Grid();
            hdr1.ColumnDefinitions.Add(new ColumnDefinition());
            hdr1.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            hdr1.Children.Add(Header("IcLogo", "Your drive over time",
                "Pick From or To, then click a scan dot or drag a marker.",
                out _tideTitle, out _tideText));
            var chartTools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Margin = V.Space(left: 16) };
            _calendarButton = V.Button("Scan history", (o, e) =>
            {
                if (_historyPopup.IsOpen) _historyPopup.IsOpen = false;
                else if (!_historyClosedAt.HasValue || unchecked((uint)(Environment.TickCount - _historyClosedAt.Value)) > 250) ShowScanHistory();
            }, null, "IcCalendar");
            _calendarButton.ToolTip = "Choose comparison dates and manage saved scans";
            _calendarButton.Margin = V.Space(left: 8);
            _calendarButton.Visibility = Visibility.Collapsed;
            var range = new Border { Style = V.StyleOf("SegmentHost"), VerticalAlignment = VerticalAlignment.Center };
            var rangePanel = new StackPanel { Orientation = Orientation.Horizontal };
            var chartFilters = new ActiveFilterBar { Margin = V.Space(top: 6) };
            void ResetRange() => _allRange.IsChecked = true;
            foreach (var (label, span) in new (string, TimeSpan?)[] { ("Day", TideChart.DaySpan), ("Week", TimeSpan.FromDays(7)), ("Month", TimeSpan.FromDays(31)), ("Year", TimeSpan.FromDays(366)), ("All", null) })
            {
                var rb = new RadioButton { Style = V.StyleOf("Segment"), GroupName = "tide-range", Content = label, IsChecked = span == null };
                if (span == TideChart.DaySpan) rb.ToolTip = "Show the calendar day of the current scan";
                rb.Checked += (o, e) =>
                {
                    _chart.SetSpan(span);
                    chartFilters.Show(ResetRange, (span.HasValue ? "Range: " + label : null, ResetRange, null));
                    UpdateChartContext();
                };
                if (span == null) _allRange = rb;
                rangePanel.Children.Add(rb);
            }
            range.Child = rangePanel;
            chartTools.Children.Add(range);
            chartTools.Children.Add(_calendarButton);
            Grid.SetColumn(chartTools, 1);
            hdr1.Children.Add(chartTools);
            s1.Children.Add(hdr1);
            s1.Children.Add(chartFilters);
            s1.Children.Add(_stats);
            _chart.PointPicked += OnPointPicked;
            _chart.EndpointSelected += SelectEndpoint;

            var comparisonBar = new Grid { Margin = V.Space(top: 10) };
            comparisonBar.ColumnDefinitions.Add(new ColumnDefinition());
            comparisonBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var historyText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            _noComparison = V.Text("Nothing to compare with yet", weight: FontWeights.SemiBold);
            _noComparison.Visibility = Visibility.Collapsed;
            _fromDate = EndpointButton("From", out _fromText);
            _toDate = EndpointButton("To", out _toText);
            _fromDate.Checked += (o, e) => SelectEndpoint(false);
            _toDate.Checked += (o, e) => SelectEndpoint(true);
            _fromDate.PreviewKeyDown += StepWithArrowKey;
            _toDate.PreviewKeyDown += StepWithArrowKey;
            _fromDate.IsChecked = true;
            _pickDates.Children.Add(EndpointGroup(_fromDate, _toDate));
            var stepButtons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = V.Space(left: 8) };
            _previousScan = Step("IcArrowLeft", "Previous scan for the selected endpoint (Left arrow)", -1);
            _nextScan = Step("IcArrowRight", "Next scan for the selected endpoint (Right arrow)", +1);
            stepButtons.Children.Add(_previousScan);
            stepButtons.Children.Add(_nextScan);
            _pickDates.Children.Add(stepButtons);
            _pickDates.Margin = V.Space(left: 12);
            _historyLine = V.Text("", "Caption");
            _historyLine.TextWrapping = TextWrapping.Wrap;
            _chartContext = V.Text("", "Caption");
            _chartContext.TextWrapping = TextWrapping.Wrap;
            _chartContext.Visibility = Visibility.Collapsed;
            historyText.Children.Add(_noComparison);
            historyText.Children.Add(_historyLine);
            historyText.Children.Add(_chartContext);
            comparisonBar.Children.Add(historyText);
            Grid.SetColumn(_pickDates, 1);
            comparisonBar.Children.Add(_pickDates);
            s1.Children.Add(comparisonBar);
            s1.Children.Add(_chart);
            var historyContent = new StackPanel();
            var calendarHeader = new DockPanel { Margin = V.Space(bottom: 8) };
            var closeHistory = new Button { Style = V.StyleOf("IconButton"), Content = V.Icon("IcClose", 14, V.Res("Text2")), ToolTip = "Close scan history" };
            System.Windows.Automation.AutomationProperties.SetName(closeHistory, "Close scan history");
            closeHistory.Click += (o, e) => CloseScanHistory();
            DockPanel.SetDock(closeHistory, Dock.Right);
            calendarHeader.Children.Add(closeHistory);
            var historyTitle = V.Text("Scan history", "H3");
            historyTitle.VerticalAlignment = VerticalAlignment.Center;
            calendarHeader.Children.Add(historyTitle);
            historyContent.Children.Add(calendarHeader);
            var historyDates = new StackPanel { Orientation = Orientation.Horizontal };
            _currentScan = V.Button("Use current scan", (o, e) => PickHistoryPoint(_chart.Points.Count - 1), "LinkButton");
            _currentScan.VerticalAlignment = VerticalAlignment.Center;
            _currentScan.Margin = V.Space(left: 12);
            _historyFromButton = EndpointButton("From", out _historyFromText);
            _historyToButton = EndpointButton("To", out _historyToText);
            _historyFromButton.Checked += (o, e) => FocusHistoryEndpoint(false);
            _historyToButton.Checked += (o, e) => FocusHistoryEndpoint(true);
            var historyEndpoints = EndpointGroup(_historyFromButton, _historyToButton);
            historyEndpoints.HorizontalAlignment = HorizontalAlignment.Left;
            historyDates.Children.Add(historyEndpoints);
            historyDates.Children.Add(_currentScan);
            historyContent.Children.Add(historyDates);
            _calendarHeading = V.Text("", weight: FontWeights.SemiBold, brush: V.Res("AccentHover"));
            _calendarHeading.Margin = V.Space(top: 12, bottom: 2);
            historyContent.Children.Add(_calendarHeading);
            _calendarHint = V.Text("", "Caption");
            historyContent.Children.Add(_calendarHint);
            historyContent.Children.Add(_calendar);
            var historyCard = new Border { Style = V.StyleOf("Card"), Child = historyContent };
            historyCard.SetResourceReference(Border.BackgroundProperty, "Elevated");
            _historyPopup = new Popup
            {
                PlacementTarget = _calendarButton, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true,
                Child = new Border { Padding = new Thickness(0, ButtonMenu.Gap, 0, ButtonMenu.Gap), Child = historyCard }
            };
            _historyPopup.PreviewKeyDown += (o, e) =>
            {
                if (e.Key != Key.Escape) return;
                CloseScanHistory();
                e.Handled = true;
            };
            _historyPopup.Closed += (o, e) => _historyClosedAt = Environment.TickCount;
            hdr1.Children.Add(_historyPopup);
            _calendar.Picked += PickHistoryPoint;
            _calendar.DeleteRequested += DeleteHistoryScan;
            c1.Child = s1;
            _page.Children.Add(c1);

            // ---- what changed between the two picked scans
            var c3 = new Border { Style = V.StyleOf("Card"), Margin = V.Space(top: 16) };
            var s3 = new StackPanel();
            s3.Children.Add(Header("IcHistory", "What changed", "Folders with the largest changes appear first. Select one to open it in Explore."));
            _snapSummary = V.Text("", "Sub");
            _snapSummary.TextWrapping = TextWrapping.Wrap;
            _snapSummary.TextTrimming = TextTrimming.None;
            _snapSummary.Margin = V.Space(top: 12, bottom: 12);
            s3.Children.Add(_snapSummary);
            // which folders (by name or path), which way, how much - and, on a line of its own under them, what that
            // comes to (beside them, a long summary took their room and pushed the sizes onto a second line)
            _filterSummary = V.Text("", "Caption");
            _filterSummary.Margin = V.Space(left: 2, right: 10);
            _filterSummary.VerticalAlignment = VerticalAlignment.Center;
            _filterSummary.TextTrimming = TextTrimming.CharacterEllipsis;
            _filterSummary.SetBinding(ToolTipProperty, new System.Windows.Data.Binding("Text") { Source = _filterSummary });
            var controls = new WrapPanel();
            _changeSearch.FilterChanged += (o, e) => Refilter();
            controls.Children.Add(_changeSearch);
            var directions = V.Segments("growth-direction", _direction, v =>
            {
                _direction = v;
                Refilter();
            }, ("All changes", "all"), ("Grew", "grew"), ("Shrank", "shrank"));
            _allChanges = (RadioButton)((StackPanel)directions.Child).Children[0];
            controls.Children.Add(Pad(directions, 10));
            var minimum = Controls.Picker.Of("At least", "growth-min", _minChange, v =>
            {
                _minChange = v;
                Refilter();
            }, ("1 MB", 1L << 20), ("10 MB", DefaultMinimum), ("100 MB", 100L << 20), ("1 GB", 1L << 30));
            _defaultMinimum = (RadioButton)minimum.Choices[1];
            controls.Children.Add(Pad(minimum, 10));
            _filters.Children.Add(controls);
            _filters.Children.Add(_changeFilters);
            s3.Children.Add(_filters);
            _changePages = new StackPanel { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
            _previousChanges = V.Button("Previous", (o, e) => TurnChangePage(-PageSize));
            _nextChanges = V.Button("Next", (o, e) => TurnChangePage(PageSize));
            _nextChanges.Margin = V.Space(left: 4);
            _changeRange = V.Text("", "Caption");
            _changeRange.Margin = V.Space(right: 10);
            _changeRange.VerticalAlignment = VerticalAlignment.Center;
            _changePages.Children.Add(_changeRange);
            _changePages.Children.Add(_previousChanges);
            _changePages.Children.Add(_nextChanges);
            var counts = new DockPanel { MinHeight = 30, Margin = V.Space(top: 8) };
            DockPanel.SetDock(_changePages, Dock.Right);
            counts.Children.Add(_changePages);
            counts.Children.Add(_filterSummary);
            _filters.Children.Add(counts);
            _snapList = FolderTable("changes", "Change", "Before and after", 190, () =>
            {
                _changeOffset = 0;
                if (_matching != null) ShowChangePage();
            }, out _changeSort);
            s3.Children.Add(_snapList);
            _noChanges.Margin = V.Space(6, 6, 0, 6);
            _noChanges.Visibility = Visibility.Collapsed;
            s3.Children.Add(_noChanges);
            c3.Child = s3;
            _page.Children.Add(c3);

            // ---- recently written
            var c2 = new Border { Style = V.StyleOf("Card"), Margin = V.Space(top: 16) };
            var s2 = new StackPanel();
            var hdr = new Grid();
            hdr.ColumnDefinitions.Add(new ColumnDefinition());
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            hdr.Children.Add(Header("IcPulse", "Recently written data", "See which folders contain recently changed files, even on your first scan."));
            var seg = new Border { Style = V.StyleOf("SegmentHost"), VerticalAlignment = VerticalAlignment.Top };
            var segPanel = new StackPanel { Orientation = Orientation.Horizontal };
            var recentFilters = new ActiveFilterBar { Margin = V.Space(top: 6) };
            RadioButton defaultRecent = null;
            string RecentLabel(int days) => days == 1 ? "24 hours" : days + " days";
            void ResetRecent() => defaultRecent.IsChecked = true;
            void UpdateRecentFilter(int days) => recentFilters.Show(ResetRecent,
                (days == DefaultRecentDays ? null : "Last " + RecentLabel(days), ResetRecent, null));
            foreach (int d in new[] { 1, 7, 30, 90 })
            {
                var rb = new RadioButton { Style = V.StyleOf("Segment"), GroupName = "recent", Content = RecentLabel(d), IsChecked = d == _recentDays };
                if (d == DefaultRecentDays) defaultRecent = rb;
                rb.Checked += (s, e) =>
                {
                    SetRecentDays(d);
                    UpdateRecentFilter(d);
                };
                segPanel.Children.Add(rb);
            }
            UpdateRecentFilter(_recentDays);
            seg.Child = segPanel;
            Grid.SetColumn(seg, 1);
            hdr.Children.Add(seg);
            s2.Children.Add(hdr);
            s2.Children.Add(recentFilters);
            _recentSummary = V.Text("", "Sub");
            _recentSummary.Margin = V.Space(top: 12, bottom: 8);
            s2.Children.Add(_recentSummary);
            _recentList = FolderTable("recent-changes", "Recently written", "Last change", 120, ShowRecentRows, out _recentSort);
            s2.Children.Add(_recentList);
            _noRecent.Visibility = Visibility.Collapsed;
            s2.Children.Add(_noRecent);
            c2.Child = s2;
            _page.Children.Add(c2);

            _root.Children.Add(V.Page(_page, V.WidePage));
            _root.Children.Add(_empty);
            var layout = new DockPanel();
            var liveLocationsScroll = new ScrollViewer { Content = _liveLocations, MaxHeight = 92, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            DockPanel.SetDock(liveLocationsScroll, Dock.Top);
            layout.Children.Add(liveLocationsScroll);
            layout.Children.Add(_root);
            Content = layout;
        }

        Button Step(string icon, string tip, int dir)
        {
            var b = new Button { Style = V.StyleOf("IconButton"), ToolTip = tip, Margin = V.Space(left: 2) };
            b.Content = V.Icon(icon, 14, V.Res("Text2"));
            b.Click += (o, e) => _chart.StepEndpoint(dir);
            return b;
        }

        void StepWithArrowKey(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Left && e.Key != Key.Right) return;
            _chart.StepEndpoint(e.Key == Key.Left ? -1 : 1);
            e.Handled = true;
        }

        static FrameworkElement Header(string icon, string title, string text) => Header(icon, title, text, out _, out _);

        static FrameworkElement Header(string icon, string title, string text, out TextBlock titleBlock, out TextBlock textBlock)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var ic = new LayoutBorder(9) { Width = 32, Height = 32, Background = V.Res("AccentSoft"), VerticalAlignment = VerticalAlignment.Top };
            ic.Child = V.Icon(icon, 15, V.Res("AccentHover"));
            g.Children.Add(ic);
            var sp = new StackPanel();
            sp.Children.Add(titleBlock = V.Text(title, "H3"));
            var t = textBlock = V.Text(text, "Sub");
            t.FontSize = 12.5;
            t.TextWrapping = TextWrapping.Wrap;
            t.Margin = V.Space(top: 2);
            sp.Children.Add(t);
            Grid.SetColumn(sp, 1);
            g.Children.Add(sp);
            return g;
        }

        /// <summary>What the history on this page is of - and that nothing else is mixed into it.</summary>
        void ShowScope(FileTree t)
        {
            _scopePaths.Children.Clear();
            if (t.IsSet && _scope == t.Root)
            {
                _tideTitle.Text = "These drives and folders over time";
                foreach (string path in ScanSet.Parts(t.Target))
                {
                    var label = V.Text(path, weight: FontWeights.SemiBold);
                    label.Margin = V.Space(right: 14, bottom: 2);
                    label.TextWrapping = TextWrapping.Wrap;
                    label.TextTrimming = TextTrimming.None;
                    _scopePaths.Children.Add(label);
                }
                _scopeLine.Text = "Only scans of this exact set are compared. Each location also has its own history." +
                                  (t.MissingParts.Length > 0 ? " Missing from this scan: " + string.Join(", ", t.MissingParts) : "");
            }
            else
            {
                _tideTitle.Text = DriveScope ? "Your drive over time" : "This folder over time";
                _scopeLine.Text = $"Only scans of {_target} are compared here.";
            }
        }

        static RadioButton EndpointButton(string label, out TextBlock date)
        {
            date = new TextBlock { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center };
            var title = new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
            var content = new StackPanel { Children = { title, date } };
            return new RadioButton { Style = V.StyleOf("Segment"), Content = content, Width = 172 };
        }

        static Border EndpointGroup(RadioButton from, RadioButton to) => new Border
        {
            Style = V.StyleOf("SegmentHost"),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { from, to } }
        };

        void SelectEndpoint(bool to)
        {
            if (_pickTo == to) return;
            _pickTo = to;
            _chart.SetActiveEndpoint(to);
            (to ? _toDate : _fromDate).IsChecked = true;
            UpdateScanSteps();
        }

        void UpdateScanSteps()
        {
            int index = _pickTo ? _chart.To : _chart.From;
            _previousScan.IsEnabled = _chart.CanPick(index - 1, _pickTo);
            _nextScan.IsEnabled = _chart.CanPick(index + 1, _pickTo);
        }

        void UpdateChartContext()
        {
            string text = "";
            if (_chart.VisibleDay is DateTime day)
            {
                bool single = !_chart.IsPointVisible(_chart.Points.Count - 2);
                text = day.ToLongDateString() + (single ? " · Only one scan on this day" : "");
            }
            if (_chart.From >= 0 && !_chart.IsPointVisible(_chart.From))
            {
                if (text.Length > 0) text += " · ";
                text += _chart.IsPointVisible(_chart.To) ? "From is outside the chart range." : "From and To are outside the chart range.";
            }
            _chartContext.Text = text;
            _chartContext.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        static void SetEndpointDate(RadioButton button, TextBlock date, string label, DateTime? time, string empty = "Current scan")
        {
            date.Text = time.HasValue
                ? time.Value.ToShortDateString() + " " + time.Value.ToString("HH:mm:ss", CultureInfo.CurrentCulture) : empty;
            button.ToolTip = label + " " + (time.HasValue ? When(time.Value) : empty);
            System.Windows.Automation.AutomationProperties.SetName(button, label + " " + date.Text);
        }

        void ShowScanHistory(bool? editingTo = null)
        {
            if (_chart.From < 0) return;
            _historyFrom = _chart.From;
            _historyTo = _chart.To;
            _historyPickingTo = editingTo ?? _pickTo;
            UpdateHistoryPicker(center: true);
            _historyPopup.IsOpen = true;
            (_historyPickingTo ? _historyToButton : _historyFromButton).Focus();
        }

        void CloseScanHistory()
        {
            _historyPopup.IsOpen = false;
            _calendarButton.Focus();
        }

        void FocusHistoryEndpoint(bool to)
        {
            if (_historyPickingTo == to) return;
            _historyPickingTo = to;
            UpdateHistoryPicker(center: true);
        }

        void UpdateHistoryPicker(bool center = false)
        {
            DateTime? ScanTime(int index) => index >= 0 && index < _snaps.Count ? _snaps[index].Taken : (DateTime?)null;
            SetEndpointDate(_historyFromButton, _historyFromText, "From", ScanTime(_historyFrom));
            SetEndpointDate(_historyToButton, _historyToText, "To", ScanTime(_historyTo), _historyTo < 0 ? "Select an end scan" : "Current scan");
            (_historyPickingTo ? _historyToButton : _historyFromButton).IsChecked = true;
            _calendarHeading.Text = _historyPickingTo ? "Editing To" : "Editing From";
            _calendarHint.Text = _historyPickingTo ? "Choose a scan after From." : _historyTo < 0
                ? "Choose a start scan, then select To to complete the range." : "Choose a start scan. Select To when you want to edit the end.";
            _currentScan.Visibility = _historyPickingTo ? Visibility.Visible : Visibility.Hidden;
            _calendar.SetSelection(_historyFrom, _historyTo, _historyPickingTo, center);
        }

        void PickHistoryPoint(int index)
        {
            if (index < 0 || index >= _chart.Points.Count) return;
            if (_historyPickingTo)
            {
                if (index <= _historyFrom) return;
                _historyTo = index;
            }
            else
            {
                if (index >= _snaps.Count) return;
                _historyFrom = index;
                _historyTo = _chart.To > _historyFrom ? _chart.To : -1;
            }
            if (_historyTo >= 0)
            {
                if (!_chart.IsPointVisible(_historyFrom)) _allRange.IsChecked = true;
                SetComparison(_historyFrom, _historyTo);
            }
            UpdateHistoryPicker();
        }

        public void Activated()
        {
            if (_matching != null && _shownPageSize != PageSize)
            {
                _changeOffset = _changeOffset / PageSize * PageSize;
                ShowChangePage();
            }
            ShowLiveLocations(_main.ActiveScan);
            UpdateLocation();
        }

        internal void UpdateLocation()
        {
            var state = AppState.I;
            var t = state.Tree;
            int scope = state.Folder;
            if (t != null && t == _tree && scope == _scope && t.Version == _version &&
                _sizeFormat == Format.SizeFormatKey && _shownAt == t.ScannedAt && _recording == Settings.Current.KeepHistory) return;
            string target = state.FolderTarget;
            if (_tree == null && (t == null || t.LiveSession != null) && _scope == scope && _target == target) return;
            bool changedLocation = !string.Equals(_target, target, StringComparison.OrdinalIgnoreCase);
            _scope = scope;
            _target = target;
            Locations.SetTarget(target);
            if (changedLocation)
            {
                _snaps.Clear();
                _chart.SetPoints(null, -1, -1);
                UpdateChartContext();
                _stats.Visibility = _calendarButton.Visibility = Visibility.Collapsed;
                _historyPopup.IsOpen = false;
                SelectEndpoint(false);
                _filters.Visibility = Visibility.Collapsed;
                _noComparison.Visibility = _pickDates.Visibility = Visibility.Collapsed;
                _historyLine.Text = "";
            }
            if (t?.LiveSession != null)
            {
                _tree = null;
                ClearChanges();
                ++_loadToken;
                ++_compareToken;
                _empty.Content = new TextBlock { Text = t.IsSet && scope == t.Root
                    ? "Choose a ready location above to see its changes. The combined comparison will appear when the scan finishes."
                    : "Changes will appear when this location finishes scanning.",
                    TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(24) };
                _empty.Visibility = Visibility.Visible;
                ((ScrollViewer)_root.Children[0]).Visibility = Visibility.Collapsed;
                return;
            }
            if (t == null)
            {
                _tree = null;
                ClearChanges();
                ++_loadToken;
                ++_compareToken;
                var empty = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                empty.Children.Add(V.NeedScan(_main, "Nothing scanned yet", "Scan a drive or folder, then scan it again to compare folder sizes.", "changes"));
                var history = FileHistoryDialog.Link(_main);
                history.HorizontalAlignment = HorizontalAlignment.Center;
                history.Margin = V.Space(top: 10);
                empty.Children.Add(history);
                _empty.Content = empty;
                _empty.Visibility = Visibility.Visible;
                ((ScrollViewer)_root.Children[0]).Visibility = Visibility.Collapsed;
                return;
            }
            _empty.Visibility = Visibility.Collapsed;
            ((ScrollViewer)_root.Children[0]).Visibility = Visibility.Visible;
            _tree = t;
            _version = t.Version;
            _sizeFormat = Format.SizeFormatKey;
            _shownAt = t.ScannedAt;
            _recording = Settings.Current.KeepHistory;
            LoadSnapshots();
            if (t.RecentDays != _recentDays) t.ComputeRecent(_recentDays);
            ShowRecent();
        }

        // ------------------------------------------------------------------ snapshots

        internal async void ShowLiveLocations(LiveScan scan)
        {
            int token = ++_locationsToken;
            _liveLocations.Children.Clear();
            _liveLocations.Visibility = scan?.Parts.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
            if (_liveLocations.Visibility != Visibility.Visible) return;
            var badge = (DataTemplate)FindResource("LocationScanBadge");
            foreach (var part in scan.Parts)
            {
                string path = part.Path, status = part.Status;
                var ready = part.Ready;
                var button = V.Button(null, async (o, e) => await _main.OpenLocations("changes", path));
                var face = new StackPanel { Orientation = Orientation.Horizontal };
                var name = V.Text(ScanSet.ShortName(path));
                name.MaxWidth = 200;
                name.TextTrimming = TextTrimming.CharacterEllipsis;
                name.VerticalAlignment = VerticalAlignment.Center;
                face.Children.Add(name);
                face.Children.Add(new ContentPresenter { Content = status, ContentTemplate = badge, VerticalAlignment = VerticalAlignment.Center });
                button.Content = face;
                System.Windows.Automation.AutomationProperties.SetName(button, path + ", " + status);
                button.IsEnabled = ready != null;
                button.ToolTip = path;
                button.Margin = V.Space(right: 8, bottom: 4);
                _liveLocations.Children.Add(button);
            }
            // The buttons are usable immediately. Compare each completed location with its own earlier scan.
            using var loading = Loading.Begin(this, "Comparing completed locations");
            for (int i = 0; i < scan.Parts.Length; i++)
            {
                var part = scan.Parts[i];
                var source = part.Ready;
                if (source == null || !Snapshots.Enabled) continue;
                string note = await Task.Run(() =>
                {
                    var before = Snapshots.List(part.Path).FirstOrDefault(s => s.Taken < scan.SetStarted);
                    if (before == null) return "First scan";
                    int node = source.FindByPath(part.Path);
                    if (node < 0) return null;
                    long delta = source.Alloc[node] - before.TotalAlloc;
                    return delta == 0 ? "No size change" : (delta > 0 ? "Grew " : "Shrank ") + Format.Bytes(Math.Abs(delta));
                });
                if (token != _locationsToken) return;
                if (note == null) continue;
                var button = (Button)_liveLocations.Children[i];
                var summary = V.Text(note, "Caption");
                summary.Margin = V.Space(left: 7);
                summary.VerticalAlignment = VerticalAlignment.Center;
                ((Panel)button.Content).Children.Add(summary);
                System.Windows.Automation.AutomationProperties.SetHelpText(button, note);
            }
        }

        internal void HistorySaved(string target, bool showing)
        {
            if (_tree == null || !string.Equals(_target, target, StringComparison.OrdinalIgnoreCase)) return;
            if (!showing) _version = -1;
            else if (_shownAt != _tree.ScannedAt) Activated();
            else LoadSnapshots();
        }

        async void LoadSnapshots(int fallbackFrom = -1, int fallbackTo = -1)
        {
            var t = _tree;
            if (t == null) return;
            int scope = _scope;
            string target = _target;
            string path = scope == t.Root ? t.RootPath : target;
            int token = ++_loadToken;
            ++_compareToken;
            ClearChanges();
            _snapSummary.Text = "";
            List<Snapshots.Info> snaps;
            ShowScope(t);
            using var loading = Loading.Begin(this, "Reading scan history");
            try { snaps = await Task.Run(() => Snapshots.List(target)); }
            catch { snaps = new List<Snapshots.Info>(); }
            if (t != _tree || token != _loadToken) return;
            // oldest first; the scan on screen itself is "now", not an earlier scan
            _snaps = snaps.Where(s => s.Taken < t.ScannedAt).OrderBy(s => s.Taken).ToList();
            var capacity = t.Capacity(scope);
            long nowUsed = capacity.Total - capacity.Free;
            _useDriveSpace = nowUsed > 0 && _snaps.All(s => s.UsedBytes > 0);
            _chart.ValueName = _useDriveSpace ? "used" : "scanned";
            string SelectedFile(int index) => index >= 0 && index < _chart.Points.Count
                ? (_chart.Points[index].Tag as Snapshots.Info)?.File : null;
            string oldFrom = SelectedFile(_chart.From), oldTo = SelectedFile(_chart.To);
            var pts = new List<TideChart.Pt>(_snaps.Count + 1);
            int keptFrom = -1, keptTo = -1;
            foreach (var s in _snaps)
            {
                if (string.Equals(s.File, oldFrom, StringComparison.OrdinalIgnoreCase)) keptFrom = pts.Count;
                if (string.Equals(s.File, oldTo, StringComparison.OrdinalIgnoreCase)) keptTo = pts.Count;
                pts.Add(new TideChart.Pt { Time = s.Taken, Value = _useDriveSpace ? s.UsedBytes : s.TotalAlloc, Tag = s });
            }
            pts.Add(new TideChart.Pt { Time = t.ScannedAt, Value = _useDriveSpace ? nowUsed : t.Alloc[scope], IsNow = true });
            int now = pts.Count - 1;
            int to = keptTo > 0 ? keptTo : fallbackTo > Math.Max(0, keptFrom) && fallbackTo < now ? fallbackTo : now;
            int from = keptFrom >= 0 && keptFrom < to ? keptFrom : _pickOldest && to > 0 ? 0
                : fallbackFrom >= 0 && fallbackFrom < to ? fallbackFrom : to - 1;
            _chart.SetPoints(pts, from, to);
            UpdateScanSteps();
            UpdateChartContext();
            ShowStats(pts);
            long bytes = snaps.Sum(s => s.Bytes);
            _calendar.SetScans(_snaps.Select(s => new ScanCalendar.Scan { Time = s.Taken, Bytes = _useDriveSpace ? s.UsedBytes : s.TotalAlloc }).ToList());
            _calendarButton.Visibility = _snaps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_snaps.Count == 0) _historyPopup.IsOpen = false;
            else if (_historyPopup.IsOpen)
            {
                _historyFrom = from;
                _historyTo = to;
                UpdateHistoryPicker(center: true);
            }
#if TESTS
            else if (_showCalendar) ShowScanHistory();
#endif
            _historyLine.Text = _snaps.Count == 0
                ? _recording ? (t.IsSet && scope == t.Root ? "No earlier scans of this set of drives and folders." : "No earlier scans of " + path + ".")
                    : "Scan history is turned off in Settings."
                : $"{snaps.Count:N0} scans since {snaps.Min(s => s.Taken):MMM d, yyyy} ({Format.Bytes(bytes)} on disk)";
            _noComparison.Visibility = from < 0 ? Visibility.Visible : Visibility.Collapsed;
            _pickDates.Visibility = from < 0 ? Visibility.Collapsed : Visibility.Visible;
            if (from < 0)
            {
                _snapSummary.Text = _recording ? "Press F5 to scan this location. Changes appear once it has two recorded scans."
                    : "Turn on “Record every scan” in Settings to compare future scans.";
                _filters.Visibility = _changePages.Visibility = Visibility.Collapsed;
                return;
            }
            Compare();
        }

        void OnPointPicked(int index, bool toEnd)
        {
            if (!_chart.CanPick(index, toEnd)) return;
            SetComparison(toEnd ? _chart.From : index, toEnd ? index : _chart.To);
        }

        void SetComparison(int from, int to)
        {
            if (from == _chart.From && to == _chart.To) return;
            _chart.SetSelection(from, to);
            UpdateScanSteps();
            UpdateChartContext();
            Compare();
        }

        async void Compare()
        {
            var t = _tree;
            if (t == null) return;
            int scope = _scope;
            var missingParts = scope == t.Root ? t.MissingParts : Array.Empty<string>();
            int from = _chart.From, to = _chart.To;
            if (from < 0 || from >= _snaps.Count) return;
            var fromInfo = _snaps[from];
            var toInfo = to >= 0 && to < _snaps.Count ? _snaps[to] : null;   // null = the scan on screen
            SetEndpointDate(_fromDate, _fromText, "From", fromInfo.Taken);
            SetEndpointDate(_toDate, _toText, "To", toInfo?.Taken);
            using var loading = Loading.Begin(this, "Comparing saved scans");
            _snapSummary.Text = "Comparing...";
            ClearChanges();
            int token = ++_compareToken;
            List<Snapshots.Change> changes = null;
            Snapshots.Info then = null, later = null;
            Snapshots.Data livePrior = null;
            int unreadable = 0;
            try
            {
                await Task.Run(() =>
                {
                    if (toInfo == null)
                    {
                        livePrior = Snapshots.Load(fromInfo.File);
                        then = livePrior.Info;
                        changes = Snapshots.Compare(t, scope, livePrior, 1L << 20);
                        // Folders this scan could not read (a standard scan without administrator rights) are not gone:
                        // leave them out of the list rather than report them as deleted, and say why the total may be off.
                        if (t.DeniedCount > 0) unreadable = changes.RemoveAll(c => c.Delta < 0 && Unreadable(t, c));
                        // a folder of the set that was not there this time is not gone: leave it out of the comparison
                        foreach (string m in missingParts) changes.RemoveAll(c => ScanSet.Contains(m, c.Path));
                    }
                    else changes = Snapshots.CompareSaved(fromInfo.File, toInfo.File, 1L << 20, out then, out later);
                });
            }
            catch (Exception ex)
            {
                if (token == _compareToken) _snapSummary.Text = "Could not read that scan: " + ex.Message;
                return;
            }
            if (token != _compareToken || t != _tree) return;   // another scan was picked meanwhile
            long thenAlloc = then.TotalAlloc, laterAlloc = later?.TotalAlloc ?? t.Alloc[scope];
            if (toInfo == null)
                foreach (string m in missingParts)
                    if (livePrior.ByPath.TryGetValue(m.TrimEnd('\\'), out var gone)) thenAlloc -= gone.Alloc;   // compared without it
            var capacity = t.Capacity(scope);
            long thenUsed = then.UsedBytes, laterUsed = later?.UsedBytes ?? (capacity.Total - capacity.Free);
            string usedDelta = thenUsed > 0 && laterUsed > 0 && DriveScope
                ? $" Used space on the drive changed by {Format.SignedBytes(laterUsed - thenUsed)}."
                : "";
            var span = (toInfo?.Taken ?? t.ScannedAt) - fromInfo.Taken;
            string missing = toInfo == null && missingParts.Length > 0
                ? $" {string.Join(", ", missingParts)} {(missingParts.Length == 1 ? "was" : "were")} not there for this scan and {(missingParts.Length == 1 ? "is" : "are")} left out." : "";
            _snapSummary.Text = $"In {Span(span)} the scanned data changed by {Format.SignedBytes(laterAlloc - thenAlloc)}.{usedDelta}{missing}" +
                                (unreadable > 0 ? $" {unreadable} folders that look smaller could not be read by this scan (Fast scan, as administrator, reads them) and are left out." : "");
            // the drive or folder itself: its change is the sentence above, not a row of the list
            string top = Snapshots.KeyOf(t, scope);
            changes.RemoveAll(c => string.Equals(c.Path, top, StringComparison.OrdinalIgnoreCase));
            _changes = changes;
            _changesToNow = toInfo == null;
            _filters.Visibility = Visibility.Visible;
            Refilter();
        }

        void ClearChanges()
        {
            _snapList.ItemsSource = null;
            _snapList.Visibility = _noChanges.Visibility = Visibility.Collapsed;
            _matching = null;
            _changeOffset = 0;
            if (_changes.Count > 0) _changes = new List<Snapshots.Change>();
            _filterSummary.Text = "";
            _changePages.Visibility = Visibility.Collapsed;
        }

        /// <summary>The comparison through the current filters, largest change first.</summary>
        void Refilter()
        {
            if (_clearingChangeFilters) return;
            string query = _changeSearch.Text.Trim();
            _changeFilters.Show(ClearChangeFilters,
                (_direction == "all" ? null : _direction == "grew" ? "Grew" : "Shrank", () => _allChanges.IsChecked = true, null),
                (_minChange == DefaultMinimum ? null : "At least " + Format.Bytes(_minChange), () => _defaultMinimum.IsChecked = true, null),
                (query.Length == 0 ? null : "Search: " + query, () => _changeSearch.Text = "", null));
            var filter = _changeSearch.ReadFilter();
            var matching = _changes.Where(c => Math.Abs(c.Delta) >= _minChange
                                            && (_direction == "all" || (_direction == "grew") == (c.Delta > 0))
                                            && filter.Matches(c.Path)).ToList();
            if (filter.Problem != null) matching.Clear();
            // what they add up to: a folder inside another one of the list is already in that one's change
            var listed = new HashSet<string>(matching.Select(c => c.Path), StringComparer.OrdinalIgnoreCase);
            bool InsideAnother(string path)
            {
                for (int cut = path.LastIndexOf('\\'); cut > 0; cut = path.LastIndexOf('\\', cut - 1))
                    if (listed.Contains(path.Substring(0, cut))) return true;
                return false;
            }
            var outermost = matching.Where(c => !InsideAnother(c.Path)).ToList();
            long grew = outermost.Where(c => c.Delta > 0).Sum(c => c.Delta), shrank = -outermost.Where(c => c.Delta < 0).Sum(c => c.Delta);
            _filterSummary.Text = matching.Count == 0 ? filter.Problem ?? ""
                : $"{matching.Count:N0} {(matching.Count == 1 ? "folder" : "folders")}" +
                  (grew > 0 ? $", grew {Format.Bytes(grew)}" : "") + (shrank > 0 ? $", shrank {Format.Bytes(shrank)}" : "");
            _matching = matching;
            _largestChange = matching.Count > 0 ? Math.Abs(matching[0].Delta) : 1;
            _changeOffset = 0;
            ShowChangePage();
        }

        void ClearChangeFilters()
        {
            _clearingChangeFilters = true;
            try
            {
                _allChanges.IsChecked = true;
                _defaultMinimum.IsChecked = true;
                _changeSearch.Text = "";
            }
            finally { _clearingChangeFilters = false; }
            Refilter();
        }

        void TurnChangePage(int step)
        {
            int next = _changeOffset + step;
            if (_matching == null || next < 0 || next >= _matching.Count) return;
            var button = step > 0 ? _nextChanges : _previousChanges;
            bool focused = button.IsKeyboardFocused;
            _changeOffset = next;
            ShowChangePage();
            if (focused && !button.IsEnabled)
                (step > 0 ? _previousChanges : _nextChanges).Focus();
        }

        void ShowChangePage()
        {
            _shownPageSize = PageSize;
            int total = _matching.Count;
            int end = _changeOffset + Math.Min(PageSize, total - _changeOffset);
            _previousChanges.IsEnabled = _changeOffset > 0;
            _nextChanges.IsEnabled = end < total;
            _changePages.Visibility = total > PageSize ? Visibility.Visible : Visibility.Collapsed;
            _snapList.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
            _noChanges.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (total == 0)
            {
                _snapList.ItemsSource = null;
                _noChanges.Text = _changes.Count == 0 ? "No folder changed by 1 MB or more." : "No folder matches these filters.";
                return;
            }
            if (total > PageSize) _changeRange.Text = $"{_changeOffset + 1:N0}–{end:N0} of {total:N0}";
            var t = _tree;
            var rows = new List<FolderRow>(end - _changeOffset);
            for (int i = _changeOffset; i < end; i++)
            {
                var c = _matching[_changeSort.Descending ? i : total - 1 - i];
                if (c.Node < 0 && t != null) c.Node = t.FindByPath(c.Path);   // between two earlier scans: find the folder in this one
                rows.Add(ChangeRow(c, _largestChange, _changesToNow));
            }
            _snapList.ItemsSource = rows;
        }

        // ------------------------------------------------------------------ the history in figures

        /// <summary>The size now, and how much it changed since the first scan, in the last 30 days and in a typical week.</summary>
        void ShowStats(List<TideChart.Pt> pts)
        {
            _stats.Children.Clear();
            _stats.Visibility = pts.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            if (pts.Count < 2) return;
            var nowPt = pts[pts.Count - 1];
            var first = pts[0];
            long now = nowPt.Value, sinceFirst = now - first.Value;
            _stats.Children.Add(Stat("Now", Format.Bytes(now), _useDriveSpace ? "used on the drive" : "in this scan", null));
            _stats.Children.Add(Stat("Since " + first.Time.ToString("MMM d, yyyy", CultureInfo.CurrentCulture), Format.SignedBytes(sinceFirst),
                $"over {Span(nowPt.Time - first.Time)}, {pts.Count - 1:N0} earlier {(pts.Count == 2 ? "scan" : "scans")}", sinceFirst));
            var monthAgo = pts.LastOrDefault(p => !p.IsNow && p.Time <= nowPt.Time.AddDays(-30));
            _stats.Children.Add(monthAgo != null
                ? Stat("Last 30 days", Format.SignedBytes(now - monthAgo.Value), "since the scan of " + monthAgo.Time.ToString("MMM d", CultureInfo.CurrentCulture), now - monthAgo.Value)
                : Stat("Last 30 days", "-", "no scan from 30 days ago or earlier", null));
            double days = (nowPt.Time - first.Time).TotalDays;
            _stats.Children.Add(days >= 7
                ? Stat("Weekly average", Format.SignedBytes((long)(sinceFirst / (days / 7))), "since the first scan", sinceFirst)
                : days >= 1
                    ? Stat("Daily average", Format.SignedBytes((long)(sinceFirst / days)), "since the first scan", sinceFirst)
                    : Stat("Weekly average", "-", "less than a day of history", null));
            for (int i = 0; i < _stats.Children.Count; i++)
                ((FrameworkElement)_stats.Children[i]).Margin = new Thickness(i == 0 ? 0 : 5, 0, i == _stats.Children.Count - 1 ? 0 : 5, 0);
        }

        /// <summary>One figure: what it is, the figure (red when it grew, green when it shrank) and what it is measured from.</summary>
        static FrameworkElement Stat(string label, string value, string sub, long? change)
        {
            var b = new LayoutBorder(10) { Background = V.Res("Track"), Padding = V.Space(14, 10, 14, 11) };
            var sp = new StackPanel();
            sp.Children.Add(V.Text(label.ToUpperInvariant(), "Label"));
            var v = V.Text(value, size: 21, weight: FontWeights.SemiBold,
                brush: change == null || change == 0 ? V.Res("Text") : change > 0 ? V.Res("DangerBrush") : V.Res("Success"));
            v.Margin = V.Space(top: 3, bottom: 1);
            sp.Children.Add(v);
            sp.Children.Add(V.Text(sub, "Caption"));
            b.Child = sp;
            return b;
        }

        /// <summary>
        /// The scan on screen could not read the folder or something inside it - or, for a folder it does not have at
        /// all, the nearest folder above it that it does have.
        /// </summary>
        static bool Unreadable(FileTree t, Snapshots.Change c)
        {
            if (c.Node >= 0) return UnderDenied(t, c.Node);
            for (string p = System.IO.Path.GetDirectoryName(c.Path); !string.IsNullOrEmpty(p); p = System.IO.Path.GetDirectoryName(p))
            {
                int n = t.FindByPath(p);
                if (n >= 0) return t.Has(n, NodeFlags.Denied);
            }
            return false;
        }

        /// <summary>The folder, or one inside it, could not be read by the scan on screen.</summary>
        static bool UnderDenied(FileTree t, int node)
        {
            if (t.Has(node, NodeFlags.Denied)) return true;
            int checkedCount = 0;
            foreach (int d in t.Descendants(node))
            {
                if (t.Has(d, NodeFlags.Denied)) return true;
                if (++checkedCount > 200000) break;
            }
            return false;
        }

        static string When(DateTime taken) =>
            taken.ToString("ddd, MMM d yyyy, HH:mm:ss", CultureInfo.CurrentCulture) + " (" + Format.Age(taken.ToUniversalTime().ToFileTimeUtc()) + ")";

        static string Span(TimeSpan s) =>
            s.TotalSeconds < 1 ? "less than a second"
            : s.TotalMinutes < 1 ? Format.Duration(s)
            : s.TotalMinutes < 1.5 ? "1 minute"
            : s.TotalHours < 1.5 ? $"{(int)Math.Round(s.TotalMinutes)} minutes"
            : s.TotalDays < 2 ? $"{(int)Math.Round(s.TotalHours)} hours"
            : s.TotalDays < 60 ? $"{(int)Math.Round(s.TotalDays)} days"
            : s.TotalDays < 730 ? $"{(int)Math.Round(s.TotalDays / 30.4)} months"
            : $"{s.TotalDays / 365.25:0.#} years";

        async void DeleteHistoryScan(int index)
        {
            if (index < 0 || index >= _snaps.Count) return;
            var info = _snaps[index];
            string target = _target;
            bool editingTo = _historyPickingTo;
            int fallbackFrom = index == _chart.From ? Math.Max(0, index - 1) : -1;
            int fallbackTo = index == _chart.To ? index : -1;
            CloseScanHistory();
            if (!Dialogs.Confirm(Window.GetWindow(this), "Delete this saved scan?",
                    $"The saved scan from {When(info.Taken)} will be removed from your history.", "Delete scan", danger: true))
            {
                ShowScanHistory(editingTo);
                return;
            }
            using var loading = Loading.Begin(this, "Removing the saved scan");
            int deleted;
            try { deleted = await Task.Run(() => Snapshots.Delete(new[] { info })); }
            catch (Exception ex)
            {
                _main.Toast("Could not delete that scan: " + ex.Message);
                return;
            }
            _main.Toast(deleted > 0 ? "Saved scan deleted" : "That scan is no longer in history");
            if (string.Equals(target, _target, StringComparison.OrdinalIgnoreCase)) LoadSnapshots(fallbackFrom, fallbackTo);
        }

        sealed class FolderRow
        {
            public string Path;
            public FrameworkElement Name { get; set; }
            public double Proportion { get; set; }
            public Brush BarBrush { get; set; }
            public FrameworkElement Size { get; set; }
            public FrameworkElement Detail { get; set; }
            public int Node;
        }

        ListView FolderTable(string settingsKey, string sizeTitle, string detailTitle, double detailWidth, Action sorted, out HeaderSort sort)
        {
            var view = new GridView();
            GridViewColumn Add(string title, double width, FrameworkElementFactory visual)
            {
                var column = new GridViewColumn { Header = title, Width = width, CellTemplate = new DataTemplate { VisualTree = visual } };
                view.Columns.Add(column);
                return column;
            }
            FrameworkElementFactory Cell(string property)
            {
                var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
                presenter.SetBinding(ContentPresenter.ContentProperty, new Binding(property));
                return presenter;
            }

            var name = Add("Folder", 330, Cell(nameof(FolderRow.Name)));
            var bar = new FrameworkElementFactory(typeof(FolderShareBar));
            bar.SetValue(HeightProperty, 16d);
            bar.SetBinding(FolderShareBar.TotalFractionProperty, new Binding(nameof(FolderRow.Proportion)));
            bar.SetBinding(FolderShareBar.FillProperty, new Binding(nameof(FolderRow.BarBrush)));
            var proportion = Add("Size Proportion", 132, bar);
            var size = Add(sizeTitle, 110, Cell(nameof(FolderRow.Size)));
            var detail = Add(detailTitle, detailWidth, Cell(nameof(FolderRow.Detail)));
            var list = new ListView { View = view, Visibility = Visibility.Collapsed };
            PathCopy.Attach<FolderRow>(list, row => row.Path);
            new GridColumns(list, settingsKey)
                .Add(name, "name").Add(proportion, "bar").Add(size, "size").Add(detail, "detail");
            sort = new HeaderSort(list, (key, descending) => sorted()).Column(proportion, "share", descendingFirst: true);
            sort.Set("share", true);
            // The page owns vertical scrolling. The table only scrolls sideways.
            ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            list.PreviewMouseWheel += (s, e) =>
            {
                e.Handled = true;
                _page.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = Mouse.MouseWheelEvent });
            };
            list.MouseLeftButtonUp += (s, e) =>
            {
                if (ListSelection.ItemAt(list, e)?.Content is FolderRow row && row.Node >= 0) Actions.ShowInExplore(row.Node);
            };
            list.KeyDown += (s, e) =>
            {
                if (e.Key != Key.Enter || !(list.SelectedItem is FolderRow row) || row.Node < 0) return;
                e.Handled = true;
                Actions.ShowInExplore(row.Node);
            };
            return list;
        }

        static TextBlock RightText(string text, Brush brush, bool emphatic = false)
        {
            var block = V.Text(text, weight: emphatic ? FontWeights.SemiBold : FontWeights.Normal, brush: brush);
            block.HorizontalAlignment = HorizontalAlignment.Right;
            block.VerticalAlignment = VerticalAlignment.Center;
            block.TextTrimming = TextTrimming.CharacterEllipsis;
            return block;
        }

        static FolderRow ChangeRow(Snapshots.Change c, long max, bool toNow)
        {
            var brush = c.Delta > 0 ? V.Res("DangerBrush") : V.Res("Success");
            var chips = new List<FrameworkElement>();
            if (c.IsNew) chips.Add(V.Chip("NEW", V.Res("WarningSoft"), V.Res("Warning")));
            if (c.IsGone) chips.Add(V.Chip("GONE", V.Res("SuccessSoft"), V.Res("Success")));
            var detail = RightText(c.IsNew ? "new, " + Format.Bytes(c.Now) : c.IsGone ? "was " + Format.Bytes(c.Then)
                : Format.Bytes(c.Then) + "  →  " + Format.Bytes(c.Now), V.Res("Text2"));
            detail.ToolTip = toNow ? "Size in the starting scan and the current scan" : "Size in the starting and ending scans";
            return new FolderRow
            {
                Path = c.Path, Name = NameCell(c.Path, chips), Node = c.Node, BarBrush = brush,
                Proportion = Math.Abs(c.Delta) / (double)Math.Max(1, max),
                Size = RightText(Format.SignedBytes(c.Delta), brush, emphatic: true), Detail = detail,
            };
        }

        /// <summary>A folder as two lines: its own name, then where it is - easier to scan down than whole paths.</summary>
        static FrameworkElement NameCell(string path, IEnumerable<FrameworkElement> chips = null)
        {
            string p = path.TrimEnd('\\');
            int cut = p.LastIndexOf('\\');
            string name = cut < 0 ? (p.Length == 2 && p[1] == ':' ? p + "\\" : p) : p.Substring(cut + 1);
            string parent = cut < 0 ? "" : cut == 2 && p[1] == ':' ? p.Substring(0, 3) : p.Substring(0, cut);
            var g = new Grid { Margin = V.Space(6, 5, 8, 5), ToolTip = path };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var ic = V.Icon("IcFolder", 15, Visuals.FolderBrush);
            ic.VerticalAlignment = VerticalAlignment.Top;
            ic.Margin = V.Space(top: 2);
            g.Children.Add(ic);
            var text = new StackPanel { Margin = V.Space(left: 9) };
            var line = new DockPanel();
            var nt = V.Text(name, weight: FontWeights.SemiBold);
            nt.TextTrimming = TextTrimming.CharacterEllipsis;
            if (chips != null)
                foreach (var c in chips)
                {
                    DockPanel.SetDock(c, Dock.Right);
                    line.Children.Add(Pad(c, 8));
                }
            line.Children.Add(nt);
            text.Children.Add(line);
            if (parent.Length > 0)
            {
                var pt = V.Text(parent, "Caption");
                pt.HorizontalAlignment = HorizontalAlignment.Left;   // else centred in a row wider than 620
                pt.TextTrimming = TextTrimming.CharacterEllipsis;
                text.Children.Add(pt);
            }
            Grid.SetColumn(text, 1);
            g.Children.Add(text);
            return g;
        }

        static FrameworkElement Pad(FrameworkElement e, double left)
        {
            e.Margin = new Thickness(left, 0, 0, 0);
            return e;
        }

        // ------------------------------------------------------------------ recent activity

        void SetRecentDays(int days)
        {
            _recentDays = days;
            Settings.Current.RecentDays = days;
            Settings.Current.Save();
            if (_tree == null) return;
            _tree.ComputeRecent(days);
            _version = _tree.Version;
            AppState.I.NotifyDataChanged();
            ShowRecent();
        }

        void ShowRecent()
        {
            var t = _tree;
            long total = t.Recent[_scope];
            string window = _recentDays == 1 ? "24 hours" : _recentDays + " days";
            string path = _scope == t.Root ? t.RootPath : _target;
            _recentSummary.Text = $"{Format.Bytes(total)} was written on {path} in the last {window}. Most of it is here:";
            _hotFolders = HotFolders(t, _scope, Math.Max(32L << 20, total / 200)).Take(30).ToArray();
            _largestRecent = _hotFolders.Length > 0 ? Math.Max(1, t.Recent[_hotFolders[0]]) : 1;
            ShowRecentRows();
        }

        void ShowRecentRows()
        {
            bool hasRows = _hotFolders.Length > 0;
            _recentList.Visibility = hasRows ? Visibility.Visible : Visibility.Collapsed;
            _noRecent.Visibility = hasRows ? Visibility.Collapsed : Visibility.Visible;
            var t = _tree;
            var brush = V.Res("Warning");
            var nodes = _recentSort.Descending ? _hotFolders : _hotFolders.Reverse();
            _recentList.ItemsSource = nodes.Select(n =>
            {
                string path = t.GetPath(n);
                return new FolderRow
                {
                    Path = path, Name = NameCell(path), Node = n, BarBrush = brush,
                    Proportion = t.Recent[n] / (double)_largestRecent,
                    Size = RightText(Format.Bytes(t.Recent[n]), brush, emphatic: true),
                    Detail = RightText(Format.Age(t.Modified[n]), V.Res("Text2")),
                };
            }).ToList();
        }

        /// <summary>Folders with recent data where no single sub folder accounts for 80% or more of it.</summary>
        static List<int> HotFolders(FileTree t, int scope, long min)
        {
            var result = new List<int>();
            var stack = new Stack<int>();
            stack.Push(scope);
            while (stack.Count > 0)
            {
                int v = stack.Pop();
                long r = t.Recent[v];
                if (r < min) continue;
                long maxChild = 0;
                int s = t.ChildStart[v], c = t.ChildCount[v];
                for (int k = 0; k < c; k++)
                {
                    int ch = t.ChildList[s + k];
                    if (!t.IsDir(ch)) continue;
                    if (t.Recent[ch] > maxChild) maxChild = t.Recent[ch];
                    if (t.Recent[ch] >= min) stack.Push(ch);
                }
                if (maxChild < r * 0.8 && v != scope) result.Add(v);
            }
            result.Sort((a, b) => t.Recent[b].CompareTo(t.Recent[a]));
            return result;
        }
    }
#if TESTS
    public partial class GrowthView : IRenderPrep { }
#endif
}
