using System.Windows.Controls;

namespace Spacetide.UI.Views
{
    public sealed partial class SettingsView
    {
        Settings _builtSettings;
        int _revision;
        bool _shellShortcut, _transferShortcuts;
        bool CurrentControls => ReferenceEquals(S, _builtSettings) && _revision == S.Revision;

        void Build()
        {
            foreach (var c in _categories) Discard(c);
            SetSearchMode();
        }

        bool CanReuse(Category c) => c.Group != null && c.Reusable &&
            (c.Key != "scanning" || _workersShown == ScanWorkers()) &&
            (c.Key != "schedule" || S.Schedule.IsOff) &&
            (c.Key != "charts" || EditorKind() == _shownEditor) &&
            (c.Key != "general" || _shellShortcut == Core.ShellIntegration.IsEnabled &&
                _transferShortcuts == Core.ShellIntegration.TransfersEnabled);

        void Discard(Category c)
        {
            if (c.Group == null) return;
            c.Slot.Child = null;
            c.Group = null;
            c.PageTitle = c.SearchTitle = c.GroupCount = null;
            c.Cards.Clear();
            if (c.Key == "charts") { _preview = null; _refreshChartEditor = null; }
            if (c.Key == "appearance") _zoomShown = null;
            if (c.Key == "explore") { _filterState = null; _clearFilters = null; }
            if (c.Key == "data") ForgetUsage();
        }

        void PrepareSection(Category c)
        {
            if (!CanReuse(c))
            {
                Discard(c);
                c.Group = new StackPanel();
                _building = c;
                c.Add(c.Group);
                _building = null;
                if (c.Key == "data") UpdateUsage();
            }
            if (_searched)
            {
                if (c.SearchTitle == null) c.Group.Children.Insert(0, c.SearchTitle = GroupHeading(c));
                Show(c.SearchTitle, true);
                if (c.PageTitle != null) Show(c.PageTitle, false);
            }
            else
            {
                if (c.PageTitle == null) c.Group.Children.Insert(0, c.PageTitle = PageHeading(c));
                Show(c.PageTitle, true);
                if (c.SearchTitle != null) Show(c.SearchTitle, false);
            }
            // Samples illustrate a group of settings. A search only needs the individual controls.
            foreach (var card in c.Cards)
            {
                if (card.Example == null) continue;
                if (!_searched && card.Sample == null)
                {
                    card.Sample = card.Example();
                    ((StackPanel)card.Card.Child).Children.Insert(1, card.Sample);
                }
                if (card.Sample != null) Show(card.Sample, !_searched);
            }
            _cards.AddRange(c.Cards);
        }

        void SetSearchMode()
        {
            _builds++;
            _searched = Searching;
            bool current = CurrentControls;
            foreach (var c in _categories)
            {
                if (!current) Discard(c);
                Show(c.Slot, false);
            }
            _builtSettings = S;
            _revision = S.Revision;
            _cards.Clear();
            if (_searched)
            {
                if (_summary == null) _body.Children.Insert(0, SearchSummary());
                foreach (var c in _categories) PrepareSection(c);
                _shownGroups = 0;
                Filter();
                QueueRemainingGroups();
                return;
            }

            _marking++;
            if (_summary != null) Show(_summary, false);
            if (_nothing != null) Show(_nothing, false);
            var shown = Shown;
            PrepareSection(shown);
            foreach (var c in _categories)
                foreach (var card in c.Cards)
                    foreach (var (row, _) in card.Rows)
                        Mark(row, null, false);
            foreach (var card in shown.Cards)
            {
                Show(card.Card, true);
                foreach (var (row, line) in card.Rows)
                {
                    Show(row, true);
                    if (line != null) Show(line, true);
                }
            }
            Reveal(shown, true);
            SyncNav();
            QueueViewport();
        }

        static void Reveal(Category c, bool visible)
        {
            if (visible && c.Slot.Child != c.Group) c.Slot.Child = c.Group;
            Show(c.Slot, visible);
        }
    }
}
