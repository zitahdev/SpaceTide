using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using Spacetide.Core;
using static Spacetide.Core.FileErasure;

namespace Spacetide.UI.Views
{
    internal partial class DeleteFilesView : UserControl, IDetachable
    {
        readonly MainWindow _main;
        readonly Dictionary<string, Target> _queue = new Dictionary<string, Target>(StringComparer.Ordinal);
        CancellationTokenSource _stop, _reviewStop;
        bool _adding;
        internal Controls.SearchBox Filter => Picked.Filters.Names;
        internal Controls.SizePicker SizeFilter => Picked.Filters.Sizes;
#if TESTS
        // (the checks look at the list through the page)
        internal ListView Files => Picked.Files;
        internal DockPanel ListTools => Picked.ListTools;
        internal Button ClearList => Picked.ClearList;
        internal TextBlock Status => Picked.Status;
        internal StackPanel EmptyPreview => Picked.EmptyPreview;
        internal GridViewColumn SizeColumn => Picked.SizeColumn;
        internal Controls.QueueFilters QueueTools => Picked.Filters;
#endif
        Method Choice => (Method)MethodPicker.Choices.IndexOf(MethodPicker.Choices.First(c => c.IsChecked == true));
        internal DeleteFilesView(MainWindow main)
        {
            InitializeComponent();
            _main = main;
            // the list is the one Copy / Move has: what is picked is kept here, what is seen and done in it is there
            Picked.Init(this, "delete", _queue, item => item.Path, item => item.Name, item => item.Bytes, item => item.IsFolder,
                () => !_adding && _stop == null);
            Picked.AddRequested += () => Add_Click(null, null);
            Picked.PathsGiven += paths => { _ = AddPaths(paths); };
            Picked.Changed += UpdateBar;
            for (int i = 0; i < MethodPicker.Choices.Count; i++)
            {
                var choice = MethodPicker.Choices[i];
                string help = (string)choice.ToolTip;
                if ((Method)i >= Method.Zero)
                    help += " Each pass writes the whole file. SSDs, remapped sectors, snapshots and backups can retain earlier copies.";
                Descriptions.Children.Add(new TextBlock { Text = help, Style = V.StyleOf("Sub"), VerticalAlignment = VerticalAlignment.Top });
                choice.Checked += (s, e) => ShowOptions();
            }
            Passes.TextChanged += (s, e) => UpdateBar();
            SizeFilter.ToolTip = Words.Get("Filter the listed items by size. A folder’s size includes its contents.");
            ShowOptions();
            Refilter();
        }

        public void Detach()
        {
            _reviewStop?.Cancel();
            _stop?.Cancel();
        }

        void ShowOptions()
        {
            var method = Choice;
            bool overwrite = method >= Method.Zero;
            // Hidden descriptions still measure at this width, so changing methods never shifts the list.
            for (int i = 0; i < Descriptions.Children.Count; i++)
                Descriptions.Children[i].Visibility = i == (int)method ? Visibility.Visible : Visibility.Hidden;
            Verify.Visibility = overwrite && method != Method.ThreePass ? Visibility.Visible : Visibility.Collapsed;
            RequiredVerify.Visibility = method == Method.ThreePass ? Visibility.Visible : Visibility.Collapsed;
            PassOptions.Visibility = overwrite && FixedPasses(method) == 0 ? Visibility.Visible : Visibility.Collapsed;
            OverwriteOptions.Visibility = overwrite ? Visibility.Visible : Visibility.Hidden;
            UpdateBar();
        }

#if TESTS
        internal void PreviewFiles()
        {
            for (int i = 0; i < 12; i++)
            {
                string path = $@"C:\Users\Alex\Pictures\Lisbon\IMG_{1407 + i:D4}.jpg";
                var info = new Core.Duplicates.RawFiles.BY_HANDLE_FILE_INFORMATION { SizeLow = (uint)(3500000 + i * 81821) };
                _queue.Add(path, new Target(path, info));
            }
            Refilter();
        }
#endif

        internal void ExclusionsChanged()
        {
            if (_stop != null) return;
            var rules = IgnoredPaths.Current;
            foreach (string path in _queue.Keys.Where(rules.Below).ToList()) _queue.Remove(path);
            Refilter();
        }

        void Refilter() => Picked.Refresh();

        bool TryPasses(out int passes)
        {
            passes = FixedPasses(Choice);
            if (passes != 0) return true;
            passes = 1;
            return Choice is Method.Recycle or Method.Delete ||
                int.TryParse(Passes.Text, out passes) && passes >= 1 && passes <= MaxPasses;
        }

        void UpdateBar()
        {
            if (_main == null || _stop != null) return;
            bool valid = TryPasses(out _);
            Review.IsEnabled = Picked.BatchCount > 0 && Picked.Filters.Problem == null && valid;
            ListSelection.ShowActions(Review, Review.IsEnabled);
            string label = Picked.BatchLabel;
            Review.Content = Choice switch
            {
                Method.Recycle => $"Move {label} to Recycle Bin…",
                Method.Delete => $"Delete {label} permanently…",
                _ => $"Overwrite and delete {label}…"
            };
            PassProblem.Visibility = valid ? Visibility.Collapsed : Visibility.Visible;
        }

        static string QueueLabel(int count, int folders) => ToolList.Items(count, folders);

        static string CountLabel(long count, string one, string many) => ToolList.Count(count, one, many);

        internal void DefaultAction(bool typing)
        {
            if (_adding || _stop != null) return;
            if (Review.IsEnabled) Review_Click(null, null);
            else if (!typing && _queue.Count == 0) Add_Click(null, null);
        }
    }
}
