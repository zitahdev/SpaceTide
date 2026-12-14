using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Spacetide.UI.Controls
{
    /// <summary>
    /// A choice of several that is not the page's main one - the order of a list, the least size shown, the kind of
    /// file - as one button that says what it is and what is chosen ("Sort  Largest"), and opens the choices as a
    /// list.  A page keeps one row of segments for its main switch; the others were more rows of them, every choice
    /// of every one on show at once.
    ///
    /// Radio choices close the list when picked. Checkboxes keep it open so several choices can be made together.
    /// </summary>
    [ContentProperty(nameof(Choices))]
    public sealed class Picker : ContentControl
    {
        readonly TextBlock _caption = new TextBlock { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) };
        readonly TextBlock _value = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        readonly StackPanel _list = new StackPanel { MinWidth = 150 };
        readonly Popup _popup;
        readonly Button _face;
        int _closedAt = unchecked(Environment.TickCount - 251);   // when the list last closed (a click on the button closes it first, and must not open it again)
        bool _fit;       // the button is as wide as its longest choice needs

        /// <summary>What is chosen here, in a word or two: "Sort", "Kind".</summary>
        public string Caption
        {
            get => _caption.Text;
            set
            {
                _caption.Text = value ?? "";
                _caption.Visibility = string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;
            }
        }

        /// <summary>The choices, in the order of the list.</summary>
        public ObservableCollection<ToggleButton> Choices { get; } = new ObservableCollection<ToggleButton>();

        public Picker()
        {
            Focusable = false;
            VerticalAlignment = VerticalAlignment.Center;
            HorizontalAlignment = HorizontalAlignment.Left;
            _caption.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            _caption.Visibility = Visibility.Collapsed;
            var chevron = new Path();
            chevron.SetResourceReference(StyleProperty, "DropdownChevron");
            _face = new Button
            {
                Padding = new Thickness(12, 0, 11, 0),
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { _caption, _value, chevron } },
            };
            _face.SetResourceReference(MinHeightProperty, "FieldHeight");
            _face.Click += (s, e) =>
            {
                if (unchecked((uint)(Environment.TickCount - _closedAt)) > 250) Open();
            };

            // the list: the look of the app's menus, with a shadow behind it rather than on it (which would blur the words)
            var shadow = new LayoutBorder(10) { Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = 0.45, Color = Colors.Black } };
            shadow.SetResourceReference(Border.BackgroundProperty, "Elevated");
            var card = new LayoutBorder(10) { BorderThickness = new Thickness(1), Padding = new Thickness(5), Child = new ScrollViewer { Content = _list, MaxHeight = 260,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled } };
            card.SetResourceReference(Border.BackgroundProperty, "Elevated");
            card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            RenderOptions.SetClearTypeHint(card, ClearTypeHint.Enabled);
            // the gap to the button as room above and below the list, as a menu has it (ButtonMenu.Open): the same when
            // the list opens over the button for want of room under it.  Room inside the popup's content, not a margin
            // on it: WPF puts that content's own box at the button, its margin left out.  (The 10 on the right is the
            // shadow's.)
            _popup = new Popup
            {
                PlacementTarget = _face, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true,
                Child = new Border { Padding = new Thickness(0, ButtonMenu.Gap, 10, ButtonMenu.Gap),
                    Child = new Grid { UseLayoutRounding = true, Children = { shadow, card } } },
            };
            _popup.PreviewKeyDown += (s, e) =>
            {
                if (e.Key != Key.Escape) return;
                _popup.IsOpen = false;
                _face.Focus();
                e.Handled = true;
            };
            _popup.Closed += (s, e) => _closedAt = Environment.TickCount;
            Content = new Grid { Children = { _face, _popup } };
            Choices.CollectionChanged += ChoicesChanged;
        }

        void ChoicesChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            void Detach(ToggleButton choice)
            {
                choice.Checked -= SelectionChanged;
                choice.Unchecked -= SelectionChanged;
                choice.Click -= ChoiceClicked;
            }
            if (e.Action == NotifyCollectionChangedAction.Reset)
            {
                foreach (ToggleButton old in _list.Children) Detach(old);
                _list.Children.Clear();
            }
            if (e.OldItems != null)
                foreach (ToggleButton old in e.OldItems)
                {
                    Detach(old);
                    _list.Children.Remove(old);
                }
            if (e.NewItems != null)
            {
                int index = e.NewStartingIndex;
                foreach (ToggleButton choice in e.NewItems)
                {
                    choice.SetResourceReference(StyleProperty, choice is CheckBox ? "PickCheckRow" : "PickRow");
                    choice.Checked += SelectionChanged;
                    choice.Unchecked += SelectionChanged;
                    choice.Click += ChoiceClicked;
                    _list.Children.Insert(index++, choice);
                }
            }
            _fit = false;
            InvalidateMeasure();
            ShowChosen();
        }

        void SelectionChanged(object sender, RoutedEventArgs e) => ShowChosen();

        void ChoiceClicked(object sender, RoutedEventArgs e)
        {
            if (sender is RadioButton) _popup.IsOpen = false;
        }

        void ShowChosen()
        {
            string chosen = "";
            int count = 0;
            foreach (var choice in Choices)
                if (choice.IsChecked == true)
                {
                    chosen = choice.Content as string ?? "";
                    count++;
                }
            if (count > 1) chosen = SelectedCount(count);
            ShowValue(chosen);
        }

        internal void KeepValueWidth(double width)
        {
            _value.Width = width;
            _value.TextTrimming = TextTrimming.CharacterEllipsis;
        }

        internal void ShowValue(string text, string description = null)
        {
            _value.Text = text;
            System.Windows.Automation.AutomationProperties.SetName(_face, (Caption + " " + (description ?? text)).Trim());
        }

        static string SelectedCount(int count) => $"{count} selected";

        void Open()
        {
            // as wide as its longest choice from the first time on, so the controls beside it stay where they are
            _list.MinWidth = Math.Max(150, _face.ActualWidth);
            _popup.IsOpen = true;
            // the arrow keys then go through the choices, from the one that is chosen
            Dispatcher.BeginInvoke(new Action(() =>
            {
                (Choices.FirstOrDefault(choice => choice.IsChecked == true) ?? Choices.FirstOrDefault())?.Focus();
            }), System.Windows.Threading.DispatcherPriority.Input);
        }

        protected override Size MeasureOverride(Size constraint)
        {
            if (!_fit) FitWidest();
            return base.MeasureOverride(constraint);
        }

        /// <summary>The button keeps the width of the longest choice: choosing another moves nothing beside it.</summary>
        void FitWidest()
        {
            _fit = true;
            if (!double.IsNaN(_value.Width)) return;
            double widest = 0;
            var probe = new TextBlock { FontSize = _value.FontSize, FontWeight = _value.FontWeight, FontFamily = new FontFamily("Segoe UI") };
            foreach (var choice in Choices)
            {
                probe.Text = choice.Content as string ?? "";
                probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                widest = Math.Max(widest, probe.DesiredSize.Width);
            }
            int checks = Choices.Count(choice => choice is CheckBox);
            if (checks > 1)
            {
                probe.Text = SelectedCount(checks);
                probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                widest = Math.Max(widest, probe.DesiredSize.Width);
            }
            _value.MinWidth = Math.Ceiling(widest);
        }

#if TESTS   // the developer copy only
        /// <summary>A choice picked the way a click on the button and then on its line in the list picks it; says how
        /// that went, or null when this picker has no such choice.</summary>
        internal string PickForTest(string label) => PickForTest(label, out _);

        internal string PickForTest(string label, out bool passed)
        {
            passed = false;
            ToggleButton wanted = null;
            foreach (var choice in Choices)
                if ((choice.Content as string) == label) wanted = choice;
            if (wanted == null) return null;
            _closedAt = Environment.TickCount - 1000;
            _face.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            bool opened = _popup.IsOpen;
            int checkedBefore = Choices.Count(choice => choice is CheckBox && choice.IsChecked == true);
            // (a click as the mouse makes it: the choice is taken, then its Click is raised)
            typeof(ButtonBase).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(wanted, null);
            int chosen = 0;
            foreach (var choice in Choices)
                if (choice.IsChecked == true) chosen++;
            passed = opened && wanted.IsChecked == true && (wanted is CheckBox
                ? _popup.IsOpen && chosen == checkedBefore + 1
                : !_popup.IsOpen && chosen == 1);
            return $"\"{Caption}\": the list opened: {opened}; \"{label}\" chosen: {wanted.IsChecked == true}, the only one: {chosen == 1}; " +
                   $"the list closed again: {!_popup.IsOpen}; the button says \"{_value.Text}\"";
        }
#endif

        /// <summary>A picker made in code, as <c>V.Segments</c> makes a row of segments: <paramref name="set"/> runs
        /// when another choice is picked.</summary>
        public static Picker Of<T>(string caption, string group, T current, Action<T> set, params (string Label, T Value)[] options)
        {
            var picker = new Picker { Caption = caption };
            foreach (var o in options)
            {
                var choice = new RadioButton { GroupName = group, Content = o.Label, IsChecked = Equals(o.Value, current) };
                var value = o.Value;
                choice.Checked += (s, e) => set(value);
                picker.Choices.Add(choice);
            }
            return picker;
        }
    }
}
