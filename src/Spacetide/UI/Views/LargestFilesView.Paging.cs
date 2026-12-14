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

        async void TurnPage(int direction)
        {
            int offset = _pageOffset + direction * _pageSize;
            if (_ranked == null || !IsReady || _pageLoad != null || _searchDelay.IsEnabled || offset < 0 || offset >= _matched) return;
            if (offset + Math.Min(_pageSize, _matched - offset) > _ranked.Count)
            {
                var first = _ranked;
                var tree = _tree;
                int version = _version;
                using var pending = _pageLoad = new CancellationTokenSource();
                using var activity = Loading.Begin(this, "Ordering the remaining files");
                Pages.IsEnabled = false;
                try
                {
                    var readAll = _readAll;
                    var all = await Task.Run(() => readAll(pending.Token), pending.Token);
                    if (pending.IsCancellationRequested || tree != AppState.I.Tree || tree.Version != version || first != _ranked) return;
                    _ranked = all;
                }
                catch (OperationCanceledException) { return; }
                catch (AggregateException ex) when (ex.Flatten().InnerExceptions.Any(error => error is RegexMatchTimeoutException))
                {
                    _main?.Toast("The pattern takes too long on some names.");
                    return;
                }
                finally
                {
                    _pageLoad = null;
                    if (!pending.IsCancellationRequested) Pages.IsEnabled = true;
                }
            }
            _pageOffset = offset;
            ShowPage();
            if (_shown.Count > 0) List.ScrollIntoView(_shown[0]);
        }
    }
}
