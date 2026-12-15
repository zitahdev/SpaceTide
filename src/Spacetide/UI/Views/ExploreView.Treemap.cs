using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace Spacetide.UI.Views
{
    public partial class ExploreView
    {
        readonly Stack<int> _reselectChildren = new Stack<int>();
        bool _steppingSelection;
        int _selectionDelta, _zoomDelta;
        ContextMenu _treemapMenu;

        void ResetTreemapInput()
        {
            _reselectChildren.Clear();
            _selectionDelta = _zoomDelta = 0;
            if (_treemapMenu != null) _treemapMenu.IsOpen = false;
        }

        int ZoomFolder(int node) => node < 0 || S.Tree.IsDir(node) ? node : S.Tree.Parent[node];

        bool CanSelectParent => S.Selected >= 0 && S.Selected != S.ExploreRoot &&
            S.Tree.IsAncestorOrSelf(S.ExploreRoot, S.Selected);

        bool CanReselectChild => _reselectChildren.Count > 0 && _reselectChildren.Peek() < S.Tree.Count &&
            S.Tree.IsAlive(_reselectChildren.Peek()) && S.Tree.Parent[_reselectChildren.Peek()] == S.Selected;

        void StepSelection(bool parent)
        {
            if (parent ? !CanSelectParent : !CanReselectChild) return;
            _steppingSelection = true;
            try
            {
                int next;
                if (parent)
                {
                    _reselectChildren.Push(S.Selected);
                    next = S.Tree.Parent[S.Selected];
                }
                else next = _reselectChildren.Pop();
                S.Select(next);
            }
            finally { _steppingSelection = false; }
        }

        void TreemapWheel(int delta, bool control)
        {
            // High-resolution wheels can deliver fractions of a notch. Keep the two gestures independent.
            ref int remainder = ref (control ? ref _zoomDelta : ref _selectionDelta);
            int total = remainder + delta;
            int steps = total / 120;
            remainder = total % 120;
            for (int i = 0; i < Math.Abs(steps); i++)
            {
                if (control)
                {
                    int before = S.Folder;
                    if (steps > 0)
                    {
                        int folder = ZoomFolder(S.Selected);
                        if (folder >= 0 && folder != before && S.Tree.IsAncestorOrSelf(S.ExploreRoot, folder)) S.Navigate(folder);
                    }
                    else S.GoUp();
                    if (before == S.Folder) break;
                }
                else
                {
                    int before = S.Selected;
                    StepSelection(steps > 0);
                    if (before == S.Selected) break;
                }
            }
        }

        internal ContextMenu TreemapMenu(int hit, Point at) => TreemapMenu(Treemap, hit, at);

        ContextMenu TreemapMenu(Controls.TreemapChart map, int hit, Point at)
        {
            // A right-click inside a selected folder acts on that folder. The initial scan-root selection
            // is implicit, so the first right-click there can still pick a file.
            if (hit >= 0 && (S.Selected < 0 || S.Selected == S.ExploreRoot && _reselectChildren.Count == 0 ||
                !S.Tree.IsAncestorOrSelf(S.Selected, hit))) S.Select(hit);
            int target = hit >= 0 ? S.Selected : hit == -1 ? map.NodeAt(at) : -1;
            int zoom = ZoomFolder(target);
            var menu = ItemMenu();
            var items = menu.Items;
            if (target >= 0)
                items.Add(new MenuItem { Header = S.Tree.GetName(target).Replace("_", "__"), ToolTip = S.Tree.GetPath(target), IsEnabled = false });
            Choice(items, Words.Get("Zoom in"), () => S.Navigate(zoom)).IsEnabled = zoom >= 0 && zoom != S.Folder;
            Choice(items, Words.Get("Zoom out"), S.GoUp).IsEnabled = S.Folder != S.ExploreRoot;
            Choice(items, Words.Get("Reset zoom"), () => S.Navigate(S.ExploreRoot)).IsEnabled = S.Folder != S.ExploreRoot;
            items.Add(TreemapOptionsMenu(_panels.Find(panel => panel.Chart == map)));
            if (hit >= 0)
            {
                Choice(items, Words.Get("Select parent"), () => StepSelection(true)).IsEnabled = CanSelectParent;
                Choice(items, Words.Get("Reselect child"), () => StepSelection(false)).IsEnabled = CanReselectChild;
                items.Add(new Separator());
                BuildMenu(target, menu);
            }
            _treemapMenu = menu;
            menu.Closed += (s, e) => { if (_treemapMenu == menu) _treemapMenu = null; };
            return menu;
        }
    }
}
