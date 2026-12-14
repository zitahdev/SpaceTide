using System;
using System.Collections.Generic;
using Spacetide.Core;

namespace Spacetide.UI
{
    // A tool follows Explore until given its own folder. Navigating again releases that override.
    internal sealed class BrowseScope
    {
        string _base, _chosen;
        int _navigation;
        readonly Stack<string> _back = new Stack<string>();
        internal string Target => UsesOwnFolder ? _chosen : AppState.I.FolderTarget;
        internal bool UsesOwnFolder => _chosen != null && StillCurrent;
        bool StillCurrent => _navigation == AppState.I.NavigationVersion &&
            string.Equals(_base, AppState.I.FolderTarget, StringComparison.OrdinalIgnoreCase);

        internal void Set(FileTree tree, int node)
        {
            int from = Resolve(tree);
            if (from != node) _back.Push(from == tree.Root ? tree.Target : tree.GetPath(from));
            SetTarget(tree, node);
        }

        void SetTarget(FileTree tree, int node)
        {
            AppState.I.RequestFolder(node);
            _navigation = AppState.I.NavigationVersion;
            _base = AppState.I.FolderTarget;
            _chosen = node == AppState.I.Folder && _back.Count == 0 ? null : node == tree.Root ? tree.Target : tree.GetPath(node);
        }

        internal int Resolve(FileTree tree)
        {
            var state = AppState.I;
            if (UsesOwnFolder)
            {
                int node = FindFolder(tree, _chosen);
                if (node >= 0) return node;
            }
            _chosen = null;
            _back.Clear();
            return state.Folder >= 0 ? state.Folder : tree.Root;
        }

        internal int Previous(FileTree tree)
        {
            while (UsesOwnFolder && _back.Count > 0)
            {
                int node = FindFolder(tree, _back.Peek());
                if (node >= 0) return node;
                _back.Pop();
            }
            return -1;
        }

        internal void GoBack(FileTree tree, int node)
        {
            _back.Pop();
            SetTarget(tree, node);
        }

        static int FindFolder(FileTree tree, string path)
        {
            if (string.Equals(path, tree.Target, StringComparison.OrdinalIgnoreCase)) return tree.Root;
            int node = tree.FindByPath(path);
            return node >= 0 && tree.IsDir(node) && tree.IsAlive(node) ? node : -1;
        }
    }
}
