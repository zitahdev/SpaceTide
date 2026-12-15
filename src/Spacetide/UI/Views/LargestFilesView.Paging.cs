using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Spacetide.UI.Views
{
    public partial class LargestFilesView
    {
        int _pageSize = Settings.Current.PageSize(PagedList.LargestFiles), _pageOffset, _matched;
        List<int> _ranked;
        Func<CancellationToken, List<int>> _readAll;
        CancellationTokenSource _pageLoad;

        bool CanUseResults => CurrentPage && _ranked != null && Pages.IsEnabled && _pageLoad == null && !_searchDelay.IsEnabled;

        // Keep the bounded first page fast. Paging and bulk actions share one full ranking of the same filters.
        async Task<bool> ReadAll()
        {
            var first = _ranked;
            if (first.Count == _matched) return true;
            var tree = _tree;
            int version = _version;
            using var pending = _pageLoad = new CancellationTokenSource();
            using var activity = Loading.Begin(this, Words.Get("Ordering the remaining files"));
            BulkActions.IsEnabled = Pages.IsEnabled = false;
            try
            {
                var readAll = _readAll;
                var all = await Task.Run(() => readAll(pending.Token), pending.Token);
                if (pending.IsCancellationRequested || tree != _tree || tree.Version != version || first != _ranked || !CurrentPage) return false;
                if (all.Count != _matched)
                {
                    _main.Toast(Words.Get("The results changed. Choose the files again."));
                    Refresh(force: true);
                    return false;
                }
                _ranked = all;
                _readAll = null;
                return true;
            }
            catch (OperationCanceledException) { return false; }
            catch (AggregateException ex) when (ex.Flatten().InnerExceptions.Any(error => error is RegexMatchTimeoutException))
            {
                _main?.Toast(Words.Get("The pattern takes too long on some names."));
                return false;
            }
            finally
            {
                _pageLoad = null;
                if (!pending.IsCancellationRequested) BulkActions.IsEnabled = Pages.IsEnabled = true;
            }
        }

        async void TurnPage(int direction)
        {
            int offset = _pageOffset + direction * _pageSize;
            if (!CanUseResults || offset < 0 || offset >= _matched) return;
            if (offset + Math.Min(_pageSize, _matched - offset) > _ranked.Count && !await ReadAll()) return;
            _pageOffset = offset;
            ShowPage();
            if (_shown.Count > 0) List.ScrollIntoView(_shown[0]);
        }
    }
}
