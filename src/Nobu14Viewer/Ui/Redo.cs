using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Nobu14Viewer.Ui
{
    /// <summary>
    /// 按位置复用：内容会反复变、项数也不定的一块界面，每次照样从头到尾列一遍，但同一位置上同一种控件直接拿来改字、改颜色，不新建也不拆；多出来的藏起来。
    /// 和表格「换内容不换行」（Table.SetRows）是一回事。用法：Redo.Fill(容器, r => { r.Txt(...); r.Row(..., x => x.Txt(...)); })。
    /// 同一种控件每次都要把用到的属性全设一遍（这里的方法都是），否则会带着上一次的样子；要另外设属性的，换一个 kind 名字。
    /// </summary>
    public sealed class Redo
    {
        static readonly DependencyProperty MeProperty = DependencyProperty.RegisterAttached("Me", typeof(Redo), typeof(Redo));
        readonly Panel _host; readonly List<string> _kinds = new List<string>(); int _at;
        Redo(Panel host) { _host = host; }

        public static void Fill(Panel host, Action<Redo> body)
        {
            var r = (Redo)host.GetValue(MeProperty); if (r == null) host.SetValue(MeProperty, r = new Redo(host));
            r._at = 0; body(r); for (int i = r._at; i < r._kinds.Count; i++) r._host.Children[i].Visibility = Visibility.Collapsed;
        }
        /// <summary>这一位的控件：种类对得上就用现成的，对不上换一个。</summary>
        public T Next<T>(string kind, Func<T> make) where T : FrameworkElement
        {
            if (_at < _kinds.Count && _kinds[_at] == kind) { var x = (T)_host.Children[_at++]; x.Visibility = Visibility.Visible; return x; }
            var made = make(); if (_at < _kinds.Count) { _host.Children.RemoveAt(_at); _host.Children.Insert(_at, made); _kinds[_at] = kind; } else { _host.Children.Add(made); _kinds.Add(kind); }
            _at++; return made;
        }

        public static Thickness M(double l, double t, double r, double b) => new Thickness(l, t, r, b);
        static void Say(TextView t, string text, double size, string fg, bool bold, bool game)
        {
            t.Text = text; t.FontSize = Math.Max(Kit.Least, size); t.Foreground = Kit.B(fg); t.FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal; t.FontFamily = game ? Kit.GameFont : Kit.UiFont;
        }
        /// <summary>一段字；whole = 不省略。</summary>
        public void Txt(string text, double size = 14, string fg = "Fg", bool bold = false, bool game = false, Thickness m = default, bool whole = false)
        {
            var t = Next(whole ? "字全" : "字", () => { var n = Kit.Txt(""); if (whole) n.TextTrimming = TextTrimming.None; return n; }); Say(t, text, size, fg, bold, game); t.Margin = m;
        }
        /// <summary>横着排的一组。</summary>
        public void Row(Thickness m, Action<Redo> body) { var p = Next("行", () => new StackPanel { Orientation = Orientation.Horizontal }); p.Margin = m; Fill(p, body); }
        /// <summary>小胶囊：一段字，带底和边。bg = null 就是没有底。</summary>
        public void Pill(string text, string bg, string fg, string line, double size, double radius, Thickness pad, Thickness m, bool game = false)
        {
            var b = Next("胶囊", () => new Border { BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center, Child = Kit.Txt("") }); Look(b, bg, line, radius, pad, m); Say((TextView)b.Child, text, size, fg, false, game);
        }
        /// <summary>大胶囊：里面横着排几样。</summary>
        public void Box(string bg, string line, double radius, Thickness pad, Thickness m, Action<Redo> body)
        {
            var b = Next("框", () => new Border { BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center, Child = new StackPanel { Orientation = Orientation.Horizontal } }); Look(b, bg, line, radius, pad, m); Fill((Panel)b.Child, body);
        }
        static void Look(Border b, string bg, string line, double radius, Thickness pad, Thickness m)
        {
            b.Background = bg == null ? Brushes.Transparent : Kit.B(bg); b.BorderBrush = Kit.B(line); b.CornerRadius = new CornerRadius(radius); b.Padding = pad; b.Margin = m;
        }
        /// <summary>和 Kit.Pill 一个样子的胶囊。</summary>
        public void Tag(string text, string bg, string fg, string line, Thickness m) => Pill(text, bg, fg, line, 12, 5, M(7, 1, 7, 2), m);
        /// <summary>竖线。</summary>
        public void Bar(double height, Thickness m) { var b = Next("竖线", () => new Border { Width = 1, Background = Kit.B("Line"), VerticalAlignment = VerticalAlignment.Center }); b.Height = height; b.Margin = m; }
    }

    /// <summary>左右两头：右边先占够，左边用剩下的宽度。</summary>
    public sealed class Ends : Grid
    {
        public readonly Panel Left; public readonly StackPanel Right = new StackPanel { Orientation = Orientation.Horizontal };
        public Ends(Panel left, Thickness m = default)
        {
            Margin = m; ColumnDefinitions.Add(new ColumnDefinition { Width = Kit.Star }); ColumnDefinitions.Add(new ColumnDefinition { Width = Kit.Auto }); Children.Add((Left = left).At(0, 0)); Children.Add(Right.At(0, 1));
        }
    }
}
