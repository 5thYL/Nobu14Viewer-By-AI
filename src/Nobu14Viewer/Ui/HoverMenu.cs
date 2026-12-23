using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Nobu14Viewer.Ui
{
    /// <summary>
    /// 悬停展开的单选菜单：平时是一个按钮，写着现在选的是什么；鼠标停上去就在下面列出全部选项，点一项就选它，菜单不关，可以接着换；鼠标离开才收。
    /// 只是路过不会弹出来（停够 Wait 才开）；已经开着一个时，移到旁边那个立刻换过去；往菜单里移时手抖出去一下也不会收（Linger）。
    /// 按钮宽度按最长的选项留好，选了什么都不变宽，旁边的按钮不挪。
    /// </summary>
    public sealed class HoverMenu
    {
        internal const int Wait = 90, Linger = 220;
        sealed class Item { public string Key, Text; public Border Row; public TextBlock Name, Note; }

        /// <summary>按钮；展开的那张卡（放进页面最上层）。</summary>
        public readonly Button Face; public readonly Border Drop;
        /// <summary>卡片本身，不含上面那一小条看不见的、连着按钮的边。</summary>
        public readonly Border Card;
        readonly List<Item> _items = new List<Item>(); readonly TextBlock _now, _tail; readonly Border _off; readonly string _idle; readonly Action<string> _pick;
        readonly DispatcherTimer _open = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(Wait) }, _shut = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(Linger) };
        static HoverMenu _live;
        /// <summary>展开或收起了。</summary>
        public event Action Toggled;
        public string Selected { get; private set; }
        public bool IsOpen => Drop.Visibility == Visibility.Visible;
        /// <summary>正等着展开或收起（测试用）。</summary>
        internal bool Pending => _open.IsEnabled || _shut.IsEnabled;
        internal string FaceText => _now.Text; internal Border Off => _off;
        /// <summary>可以不选的菜单里选了一项。</summary>
        bool Chosen => _idle != null && Selected != null;
        void Tail() { _tail.Text = Chosen ? "✕" : "▾"; _tail.Foreground = Kit.B(Chosen ? "Muted" : "Dim"); _off.Background = Brushes.Transparent; _off.ToolTip = Chosen ? "取消" : null; }

        /// <summary>
        /// lead = 按钮上前面的小字（「图层」），可以没有；idle = 什么都没选时写的字，这时第一项应是「全部」（键 = null），再点一次选中的那项也回到它；idle = null 就是必选一项。
        /// note = 选项后面的小字，计数的菜单由 Count 填。
        /// </summary>
        public HoverMenu(string lead, string idle, Action<string> pick, params (string key, string text, string note, string tip)[] items)
        {
            _idle = idle; _pick = pick;
            _now = Kit.Txt("", 13, "Fg"); _now.TextAlignment = TextAlignment.Center; _now.MinWidth = items.Select(x => x.key == null ? idle : x.text).Max(s => s.Sum(ch => ch >= 0x2E80 ? 13.0 : ch == ' ' ? 4 : 7)) + 2;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            if (lead != null) row.Children.Add(Kit.Txt(lead, 12, "Dim").Margin(0, 1, 7, 0));
            // 选了以后箭头换成 ✕：就在自己身上取消，不另占地方；格子一样宽，按钮不变
            _tail = Kit.Txt("▾", 10, "Dim"); _tail.HorizontalAlignment = HorizontalAlignment.Center; _tail.VerticalAlignment = VerticalAlignment.Center;
            _off = new Border { Child = _tail, Width = 18, Height = 20, Margin = new Thickness(3, 0, -4, 0), CornerRadius = new CornerRadius(4), Background = Brushes.Transparent };
            _off.MouseEnter += (s, e) => { if (Chosen) { _off.Background = Kit.B("Bg4"); _tail.Foreground = Kit.B("Fg"); } }; _off.MouseLeave += (s, e) => Tail();
            _off.PreviewMouseLeftButtonDown += (s, e) => { if (!Chosen) return; e.Handled = true; Pick(null); };   // 吃掉这一下，不算点按钮
            row.Children.Add(_now); row.Children.Add(_off);
            Face = Kit.Btn("", () => Open(true), "Btn.Small"); Face.Content = row; Face.Height = 26; Face.BorderThickness = new Thickness(0); Face.Background = Brushes.Transparent;
            AutomationProperties.SetName(Face, lead ?? idle);

            var list = new StackPanel();
            foreach (var (key, text, note, tip) in items)
            {
                var it = new Item { Key = key, Text = text, Name = Kit.Txt(text, 13.5, "Fg"), Note = Kit.Txt(note ?? "", 12, "Dim") };
                var g = Kit.Cols(Kit.Auto, Kit.Star); g.Children.Add(it.Name.At(0, 0)); it.Note.HorizontalAlignment = note == null ? HorizontalAlignment.Right : HorizontalAlignment.Left; g.Children.Add(it.Note.Margin(18, 1, 0, 0).At(0, 1));
                if (note != null) it.Name.MinWidth = items.Max(x => x.text.Length) * 13.5;   // 说明对齐成一列
                it.Row = new Border { Child = g, Height = 30, CornerRadius = new CornerRadius(6), Padding = new Thickness(11, 0, 11, 0), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = tip };
                it.Row.MouseEnter += (s, e) => Look(it, true); it.Row.MouseLeave += (s, e) => Look(it, false);
                it.Row.MouseLeftButtonUp += (s, e) => { e.Handled = true; Pick(it.Key); };
                AutomationProperties.SetName(it.Row, text); _items.Add(it); list.Children.Add(it.Row);
            }
            Card = new Border { Child = list, Background = Kit.B("PopBg"), BorderBrush = Kit.B("BorderB"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(5) };
            Drop = new Border { Child = Card, Padding = new Thickness(0, 7, 0, 0), Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };

            Face.MouseEnter += (s, e) => { _shut.Stop(); if (IsOpen) return; if (_live != null) Open(true); else _open.Start(); };
            Face.MouseLeave += (s, e) => { _open.Stop(); if (IsOpen) _shut.Start(); };
            Drop.MouseEnter += (s, e) => _shut.Stop(); Drop.MouseLeave += (s, e) => _shut.Start();
            _open.Tick += (s, e) => Open(true);
            _shut.Tick += (s, e) => { _shut.Stop(); if (!Face.IsMouseOver && !Drop.IsMouseOver) Open(false); };
            Face.IsVisibleChanged += (s, e) => { if (!Face.IsVisible) Open(false); };
            Select(idle == null ? items[0].key : null);
        }

        public void Open(bool open)
        {
            _open.Stop(); _shut.Stop(); if (open == IsOpen) return;
            if (open) { _live?.Open(false); _live = this; } else if (_live == this) _live = null;
            Drop.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            if (open) Place();
            Toggled?.Invoke();
        }
        /// <summary>点别处、按 Esc：开着的那个收起。返回有没有收。</summary>
        public static bool CloseLive() { if (_live == null) return false; _live.Open(false); return true; }
        /// <summary>开着的菜单（没有 = null）上是不是停着鼠标。</summary>
        public static bool LiveUnderMouse => _live != null && (_live.Face.IsMouseOver || _live.Drop.IsMouseOver);

        /// <summary>对齐按钮左边；右边放不下就往左让。</summary>
        void Place()
        {
            if (!(Drop.Parent is FrameworkElement over) || !Face.IsVisible) return;
            Drop.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); var p = Face.TranslatePoint(new Point(0, Face.ActualHeight), over); double w = Drop.DesiredSize.Width - Drop.Margin.Left;
            Drop.Margin = new Thickness(Math.Max(6, Math.Min(p.X - 3, over.ActualWidth - w - 6)), p.Y, 0, 0); Card.MinWidth = Face.ActualWidth + 6;
        }

        /// <summary>选一项（和点它一样）；可以不选的菜单里，再点选中的那项 = 取消。</summary>
        public void Pick(string key) { if (key == Selected) { if (_idle == null || key == null) return; key = null; } Select(key); _pick(key); }
        /// <summary>只改样子，不回调。</summary>
        public void Select(string key)
        {
            Selected = key; Tail(); _now.Text = key == null ? _idle : _items.First(x => x.Key == key).Text;
            _now.Foreground = Kit.B(key == null ? "Muted" : "Fg"); _now.FontWeight = key == null ? FontWeights.Normal : FontWeights.SemiBold; Face.Background = Chosen ? Kit.B("HeadA") : Brushes.Transparent;
            foreach (var x in _items) Look(x, x.Row.IsMouseOver);
        }
        void Look(Item x, bool hover)
        {
            bool on = x.Key == Selected; x.Row.Background = on ? Kit.B("HeadA") : hover ? Kit.B("Bg4") : Brushes.Transparent; x.Name.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal; x.Name.Foreground = Kit.B(on ? "Gold" : "Fg");
        }
        /// <summary>选项后面写几座；一座都没有的变暗。</summary>
        public void Count(string key, int n) { var x = _items.First(i => i.Key == key); x.Note.Text = n.ToString(); x.Row.Opacity = n == 0 && key != Selected ? 0.45 : 1; }
        internal int CountOf(string key) => int.Parse(_items.First(i => i.Key == key).Note.Text);
        internal FrameworkElement RowOf(string key) => _items.First(i => i.Key == key).Row;
    }
}
