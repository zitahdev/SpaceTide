using System;
using System.Collections;
using System.ComponentModel;
using System.Windows.Media;
using Spacetide.Core;
using Spacetide.Core.Organize;
using Spacetide.Core.Rename;
using Spacetide.UI.Controls;

namespace Spacetide.UI.Views
{
    // The Rename page: the rows of its list.
    public partial class RenameView
    {
        static string ModifiedText(long time) => Organizer.HasFileDate(time) ? Settings.Current.LastChange(time) : "Unavailable";

        /// <summary>
        /// The current page's rows, made as WPF asks for them. Their indices still point into the full rename plan.
        /// </summary>
        sealed class RowList : IList
        {
            readonly RenameView _page;
            readonly Row[] _rows;
            readonly int[] _indices;
            readonly int _offset;
            public RowList(RenameView page, int offset, int count, int[] indices)
            {
                _page = page;
                _offset = offset;
                _indices = indices;
                _rows = new Row[count];
            }

            public int Count => _rows.Length;
            public object this[int index]
            {
                get => _rows[index] ??= new Row(_page, _indices?[_offset + index] ?? _offset + index, index);
                set => throw new NotSupportedException();
            }
            public int IndexOf(object value) => value is Row r && r.Position < _rows.Length && ReferenceEquals(_rows[r.Position], r) ? r.Position : -1;
            public bool Contains(object value) => IndexOf(value) >= 0;
            public IEnumerator GetEnumerator()
            {
                for (int i = 0; i < _rows.Length; i++) yield return this[i];
            }
            public void CopyTo(Array array, int index)
            {
                for (int i = 0; i < _rows.Length; i++) array.SetValue(this[i], index + i);
            }

            /// <summary>The rows on screen read their names again (the plan changed).</summary>
            public void Refresh()
            {
                foreach (var r in _rows) r?.Refresh();
            }

            public bool IsFixedSize => true;
            public bool IsReadOnly => true;
            public bool IsSynchronized => false;
            public object SyncRoot => this;
            public int Add(object value) => throw new NotSupportedException();
            public void Clear() => throw new NotSupportedException();
            public void Insert(int index, object value) => throw new NotSupportedException();
            public void Remove(object value) => throw new NotSupportedException();
            public void RemoveAt(int index) => throw new NotSupportedException();
        }

        /// <summary>One row: what it shows is worked out when it is looked at, from the plan then on screen.</summary>
        sealed class Row : INotifyPropertyChanged
        {
            static readonly PropertyChangedEventArgs Everything = new PropertyChangedEventArgs(string.Empty);
            static readonly NamePart[] Nothing = new NamePart[0];

            readonly RenameView _page;
            public readonly int Index, Position;
            int _madeFor = -1;
            NameLine _before, _after;
            Geometry _icon;
            Brush _brush;
            string _tip, _folder, _changed, _kind;

            public Row(RenameView page, int index, int position)
            {
                _page = page;
                Index = index;
                Position = position;
            }

            public event PropertyChangedEventHandler PropertyChanged;

            public void Refresh() => PropertyChanged?.Invoke(this, Everything);

            public NameLine Before { get { Make(); return _before; } }
            public NameLine After { get { Make(); return _after; } }
            public Geometry StateIcon { get { Make(); return _icon; } }
            public Brush StateBrush { get { Make(); return _brush; } }
            public string Tip { get { Make(); return _tip; } }
            public string Folder { get { Make(); return _folder; } }
            public string Changed { get { Make(); return _changed; } }
            public string Kind { get { Make(); return _kind; } }

            void Make()
            {
                if (_madeFor == _page._shownVersion) return;
                _madeFor = _page._shownVersion;
                var plan = _page._shown;
                if (!_page._result && !ReferenceEquals(plan?.List, _page._list)) plan = null;
                var list = plan?.List ?? _page._list;
                int i = Index;
                _icon = null;
                _brush = null;
                _tip = _folder = _changed = _kind = "";
                _before = _after = new NameLine { Parts = Nothing };
                if (i >= list.Count) return;
                string name = list.Name[i], next = plan?.NewName[i];
                bool directory = list.IsDirectory(i);
                _kind = directory ? "Folder" : "File";
                var state = plan?.State[i] ?? FileState.Unchanged;
                var folder = list.Folders[list.Folder[i]];
                _folder = _page._result ? _page._list.Folders[_page._list.Folder[i]].Path : folder.Path;
                _changed = ModifiedText(list.Modified[i]);
                Brush text = V.Res("Text"), muted = V.Res("Muted");
                string note = null, icon = null;
                switch (state)
                {
                    case FileState.Pending: _brush = muted; note = Words.Get("Select to preview"); break;
                    case FileState.Ready: icon = "IcArrowRight"; _brush = V.Res("Accent2"); break;
                    case FileState.Numbered: icon = "IcArrowRight"; _brush = V.Res("Warning"); note = Words.Get("a number added: the name was taken"); break;
                    case FileState.Taken: icon = "IcAlert"; _brush = V.Res("Warning"); note = Words.Get("this name is taken"); break;
                    case FileState.Ring: icon = "IcAlert"; _brush = V.Res("Warning"); note = Words.Get("names would swap. Rename one item to a temporary name first"); break;
                    case FileState.Invalid: icon = "IcAlert"; _brush = V.Res("DangerText"); note = RuleError(plan.Note[i]); break;
                    case FileState.Protected: icon = "IcShield"; _brush = V.Res("Warning"); note = folder.Why ?? (directory ? "protected or linked folder" : "a file Windows uses: not renamed"); break;
                    case FileState.Gone: icon = "IcClose"; _brush = muted; note = folder.Why ?? "no longer there"; break;
                    case FileState.Renamed: icon = "IcCheck"; _brush = V.Res("Success"); break;
                    case FileState.Failed: icon = "IcAlert"; _brush = V.Res("DangerText"); note = "not renamed: " + plan.Note[i]; break;
                }
                if (icon != null) _icon = Visuals.Icon(icon);
                bool stays = state == FileState.Unchanged || state == FileState.Protected || state == FileState.Gone;
                if (next != null && !stays)
                {
                    // a regular expression alone made it: each of its groups in a colour of its own, in the old name and
                    // where it went in the new one; else what goes and what comes, letter by letter
                    NamePart[] gone, added;
                    if (directory || plan?.Rules == null || !plan.Rules.Explain(name, next, out gone, out added))
                        NameDiff.Compare(name, next, out gone, out added);
                    _before = new NameLine { Parts = gone, Old = true, Text = text, KeepInView = true };
                    _after = new NameLine { Parts = added, Text = text, Note = note, NoteBrush = _brush, KeepInView = true };
                }
                else
                {
                    // nothing to compare: the name, and beside it nothing but the reason if it is not renamed
                    _before = new NameLine { Parts = new[] { new NamePart { Text = name } }, Old = true, Text = state == FileState.Unchanged ? text : muted, KeepInView = true };
                    _after = new NameLine { Parts = note == null ? new[] { new NamePart { Text = name } } : Nothing, Text = muted, Note = note?.TrimStart(), NoteBrush = _brush, KeepInView = true };
                }
                _tip = folder.PathOf(name) + (next != null && !stays ? Environment.NewLine + "→ " + next : "") + (note != null ? Environment.NewLine + note : "");
            }
        }
    }
}
