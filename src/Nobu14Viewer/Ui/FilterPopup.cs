using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Ui
{
    /// <summary>
    /// 列筛选弹窗：
    /// 搜索支持原文 / 全拼 / 首字母 / 多音字；第 0 行永远是「全部」；点行只切换勾选，不动滚动位置；
    /// 全选 / 清空作用于整个值域；Enter 或「确定」应用，Esc / 点弹窗外 = 取消。
    /// </summary>
    public sealed class FilterPopup
    {
        sealed class Item : INotifyPropertyChanged
        {
            public string Value, Text;
            public bool IsAll { get; set; }
            bool _on;
            public bool On { get => _on; set { if (_on != value) { _on = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(On))); } } }
            public string Display => Text;
            public event PropertyChangedEventHandler PropertyChanged;
        }

        readonly Popup _popup = new Popup();
        readonly TextBox _search = new TextBox();
        readonly ListBox _list = new ListBox();
        readonly TextBlock _count = new TextBlock();
        readonly List<Item> _items;
        readonly Item _all;
        readonly Action<HashSet<string>> _apply;
        bool _done;

        static readonly char[] Digits = "0123456789".ToCharArray();

        /// <summary>空闲时预先解析模板，避免第一次打开筛选弹窗时卡一下。</summary>
        public static void Prewarm() { var _ = Xaml.ItemTemplate; }

        public static void Show(FrameworkElement anchor, string title, List<string> universe, HashSet<string> current, Func<string, object> key, Action<HashSet<string>> apply)
            => new FilterPopup(anchor, title, universe, current, key, apply);

        static object SortKey(string s) => long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v) ? (object)v : s;

        FilterPopup(FrameworkElement anchor, string title, List<string> universe, HashSet<string> current, Func<string, object> key, Action<HashSet<string>> apply)
        {
            _apply = apply;
            var uni = universe.Distinct().ToList();
            uni = uni.OrderBy(s => (key ?? SortKey)(s), Comparer<object>.Create(Table.Compare)).ToList();   // 候选和列的排序规则一致
            _items = uni.Select(v => new Item { Value = v, Text = v.Length == 0 ? "(空)" : v, On = current == null || current.Contains(v) }).ToList();
            _all = new Item { IsAll = true, Text = "全部" };

            var res = Application.Current.Resources;
            var root = new Border
            {
                Width = 330, Height = 560, Padding = new Thickness(12), CornerRadius = new CornerRadius(12),
                Background = (Brush)res["PopBg"], BorderBrush = (Brush)res["BorderB"], BorderThickness = new Thickness(1),
                Margin = new Thickness(14),
                Effect = new DropShadowEffect { BlurRadius = 28, ShadowDepth = 8, Opacity = 0.55, Color = Colors.Black },
            };
            var g = new Grid();
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.Child = g;

            var head = new DockPanel { Margin = new Thickness(2, 0, 2, 10), LastChildFill = false };
            var tt = new TextBlock { Text = title + " 筛选", Foreground = (Brush)res["Gold"], FontWeight = FontWeights.SemiBold, FontSize = 14 };
            _count.Foreground = (Brush)res["Muted"]; _count.FontSize = 13; _count.VerticalAlignment = VerticalAlignment.Bottom;
            DockPanel.SetDock(tt, Dock.Left); DockPanel.SetDock(_count, Dock.Right);
            head.Children.Add(tt); head.Children.Add(_count);
            g.Children.Add(head);

            _search.Tag = "搜索：原文 / 拼音 / 首字母";
            _search.Margin = new Thickness(0, 0, 0, 10);
            _search.TextChanged += (s, e) => Rebuild();
            AutomationName(_search, "筛选搜索");
            Grid.SetRow(_search, 1); g.Children.Add(_search);

            _list.Style = (Style)res["PlainList"];
            _list.ItemTemplate = Xaml.ItemTemplate;
            var ics = new Style(typeof(ListBoxItem), (Style)res["PlainListItem"]);
            ics.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 0, 10, 0)));
            ics.Setters.Add(new Setter(FrameworkElement.HeightProperty, 30.0));
            ics.Setters.Add(new EventSetter(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnItemDown)));
            _list.ItemContainerStyle = ics;
            _list.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Space && _list.SelectedItem is Item it) { Toggle(it); e.Handled = true; }
            };
            Grid.SetRow(_list, 2); g.Children.Add(_list);

            var btns = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            for (int i = 0; i < 5; i++) btns.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 2 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            var bAll = Btn("全选", () => SetAll(true), "Btn.Small");
            var bNone = Btn("清空", () => SetAll(false), "Btn.Small");
            var bCancel = Btn("取消", Cancel, "Btn.Small");
            var bOk = Btn("确定", Ok, "Btn.Primary");
            bOk.Height = 28; bOk.Padding = new Thickness(14, 0, 14, 0); bOk.FontSize = 13;
            bNone.Margin = new Thickness(6, 0, 0, 0);
            bCancel.Margin = new Thickness(0, 0, 6, 0);
            Grid.SetColumn(bAll, 0); Grid.SetColumn(bNone, 1); Grid.SetColumn(bCancel, 3); Grid.SetColumn(bOk, 4);
            btns.Children.Add(bAll); btns.Children.Add(bNone); btns.Children.Add(bCancel); btns.Children.Add(bOk);
            Grid.SetRow(btns, 3); g.Children.Add(btns);

            root.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { Cancel(); e.Handled = true; }
                else if (e.Key == Key.Enter) { Ok(); e.Handled = true; }
            };
            // 焦点不在搜索框时，可打印字符也送进搜索框
            root.PreviewTextInput += (s, e) =>
            {
                if (!_search.IsKeyboardFocusWithin && !string.IsNullOrEmpty(e.Text) && !char.IsControl(e.Text[0]))
                {
                    _search.Focus();
                    _search.Text += e.Text;
                    _search.CaretIndex = _search.Text.Length;
                    e.Handled = true;
                }
            };

            _popup.Child = root;
            _popup.AllowsTransparency = true;
            _popup.StaysOpen = false;
            _popup.PopupAnimation = PopupAnimation.None;
            _popup.Placement = PlacementMode.Bottom;
            _popup.PlacementTarget = anchor;
            _popup.HorizontalOffset = -14;
            _popup.VerticalOffset = -10;
            _popup.Closed += (s, e) => { if (!_done) _done = true; };
            _popup.Opened += (s, e) => { _search.Focus(); Keyboard.Focus(_search); };

            SyncAll();
            Rebuild();
            _popup.IsOpen = true;
        }

        static void AutomationName(DependencyObject d, string n) => System.Windows.Automation.AutomationProperties.SetName(d, n);

        static Button Btn(string text, Action a, string style)
        {
            var b = new Button { Content = text, Style = (Style)Application.Current.Resources[style] };
            b.Click += (s, e) => a();
            return b;
        }

        bool AllMode => _items.All(i => i.On);

        void SyncAll()
        {
            _all.On = AllMode;
            int k = _items.Count(i => i.On);
            string txt = _all.On ? $"全部（{_items.Count}）" : $"已选 {k}/{_items.Count}";
            if (_search.Text.Trim().Length > 0) txt += $"　显示 {Math.Max(0, _list.Items.Count - 1)}";
            _count.Text = txt;
        }

        void Rebuild()
        {
            var q = _search.Text;
            var shown = new List<Item> { _all };
            shown.AddRange(string.IsNullOrWhiteSpace(q) ? _items : _items.Where(i => Pinyin.Matches(q, i.Value)));
            _list.ItemsSource = shown;
            if (_list.Items.Count > 0) _list.ScrollIntoView(_list.Items[0]);
            SyncAll();
        }

        void OnItemDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is ListBoxItem li && li.DataContext is Item it)
            {
                Toggle(it);
                e.Handled = true;      // 不改变高亮项，也不触发滚动
            }
        }

        void Toggle(Item it)
        {
            if (it.IsAll) SetAll(!AllMode);
            else { it.On = !it.On; SyncAll(); }
        }

        void SetAll(bool on)
        {
            foreach (var i in _items) i.On = on;
            SyncAll();
        }

        void Ok()
        {
            if (_done) return;
            _done = true;
            var sel = AllMode ? null : new HashSet<string>(_items.Where(i => i.On).Select(i => i.Value));
            _popup.IsOpen = false;
            _apply(sel);
        }

        void Cancel()
        {
            _done = true;
            _popup.IsOpen = false;
        }

        static class Xaml
        {
            static DataTemplate _t;
            public static DataTemplate ItemTemplate => _t ?? (_t = (DataTemplate)System.Windows.Markup.XamlReader.Parse(@"
<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>
  <StackPanel Orientation='Horizontal'>
    <Border x:Name='ck' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' Width='17' Height='17' CornerRadius='4' BorderThickness='1.5' BorderBrush='#55555F' VerticalAlignment='Center'>
      <Path x:Name='m' Data='M3,8.5 L6.5,11.5 12.5,4.5' Stroke='#2A2418' StrokeThickness='2' Width='16' Height='16' Margin='-1.5,-1.5,0,0'
            StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round' Visibility='Hidden'/>
    </Border>
    <TextBlock x:Name='t' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' Text='{Binding Display}' Margin='9,0,0,0' VerticalAlignment='Center'
               FontFamily='Microsoft JhengHei UI, Microsoft YaHei UI, Yu Gothic UI, MS Gothic' FontSize='14' TextTrimming='CharacterEllipsis'/>
  </StackPanel>
  <DataTemplate.Triggers>
    <DataTrigger Binding='{Binding On}' Value='True'>
      <Setter TargetName='ck' Property='Background' Value='#E8C860'/>
      <Setter TargetName='ck' Property='BorderBrush' Value='#E8C860'/>
      <Setter TargetName='m' Property='Visibility' Value='Visible'/>
    </DataTrigger>
    <DataTrigger Binding='{Binding IsAll}' Value='True'>
      <Setter TargetName='t' Property='Foreground' Value='#E8C860'/>
      <Setter TargetName='t' Property='FontWeight' Value='SemiBold'/>
      <Setter TargetName='t' Property='FontFamily' Value='Microsoft YaHei UI'/>
      <Setter TargetName='t' Property='FontSize' Value='13'/>
    </DataTrigger>
  </DataTemplate.Triggers>
</DataTemplate>"));
        }
    }
}
