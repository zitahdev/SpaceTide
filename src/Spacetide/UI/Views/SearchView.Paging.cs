using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Spacetide.Core;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    public partial class SearchView
    {
        int _pageSize = Settings.Current.PageSize(PagedList.Search), _pageOffset;
        List<int> _hits;
        FileTree _shownTree;
        int _shownTreeVersion;
        NameSearch.Query _shownQuery;
        CancellationTokenSource _pageLoad;

        void ShowPage()
        {
            int count = _hits == null ? 0 : Math.Min(_pageSize, _hits.Count - _pageOffset);
            _rows = new List<Row>(count);
            for (int i = 0; i < count; i++)
                _rows.Add(new Row(_shownTree, _hits[_pageOffset + i], _shownQuery));
            List.ItemsSource = _rows;
            Pages.Update(_pageOffset, _pageSize, _total);
        }

        async void TurnPage(int direction)
        {
            int offset = _pageOffset + direction * _pageSize;
            if (_hits == null || _cts != null || _pageLoad != null || _typing.IsEnabled || offset < 0 || offset >= _total) return;
            if (offset + Math.Min(_pageSize, _total - offset) > _hits.Count)
            {
                var first = _hits;
                var tree = _shownTree;
                int version = tree.Version;
                var query = _shownQuery.WithoutPathCache();
                var within = _shown.Within;
                var kind = _shown.Kind;
                var order = _shown.Order;
                bool descending = _shown.Descending;
                using var pending = _pageLoad = new CancellationTokenSource();
                using var activity = Loading.Begin(this, "Ordering the remaining search results");
                Pages.IsEnabled = false;
                try
                {
                    var all = await Task.Run(() =>
                    {
                        var results = NameSearch.FindIn(tree, within?.Value, query, kind, int.MaxValue, out _,
                            pending.Token, order, descending);
                        ResultPager.KeepFirst(first, results);
                        return results;
                    }, pending.Token);
                    if (pending.IsCancellationRequested || tree != AppState.I.Tree || tree.Version != version || first != _hits) return;
                    _hits = all;
                }
                catch (OperationCanceledException) { return; }
                catch (TimeoutException ex) { _main?.Toast(ex.Message); return; }
                finally
                {
                    _pageLoad = null;
                    if (!pending.IsCancellationRequested) Pages.IsEnabled = true;
                }
            }
            _pageOffset = offset;
            ShowPage();
            if (_rows.Count > 0) List.ScrollIntoView(_rows[0]);
            UpdateBar();
        }
    }
}
