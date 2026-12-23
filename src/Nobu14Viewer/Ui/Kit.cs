using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Nobu14Viewer.Core;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Ui
{
    /// <summary>界面小部件工厂（统一字号/颜色/间距）。</summary>
    public static class Kit
    {
        static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Brush> _brushes = new System.Collections.Concurrent.ConcurrentDictionary<string, Brush>();
        /// <summary>主题里的颜色。运行中不换主题，查过一次就记住：资源表每次查都要加锁，画一屏表格要查上千次。</summary>
        public static Brush B(string key) => _brushes.TryGetValue(key, out var b) ? b : _brushes[key] = (Brush)Application.Current.Resources[key];
        static readonly Dictionary<Color, Brush> _solid = new Dictionary<Color, Brush>();
        /// <summary>主题以外的纯色：同一个颜色永远是同一把刷子（冻结），排好的字才对得上号。</summary>
        public static Brush Solid(Color c) { if (!_solid.TryGetValue(c, out var b)) { b = new SolidColorBrush(c); b.Freeze(); _solid[c] = b; } return b; }
        static FontFamily _ui, _game, _num;
        public static FontFamily UiFont => _ui ?? (_ui = (FontFamily)Application.Current.Resources["UiFont"]);
        public static FontFamily GameFont => _game ?? (_game = (FontFamily)Application.Current.Resources["GameFont"]);
        public static FontFamily NumFont => _num ?? (_num = (FontFamily)Application.Current.Resources["NumFont"]);

        /// <summary>最小的字。繁体笔画多，再小就糊在一起。</summary>
        public const double Least = 13;
        public static TextView Txt(string text, double size = 14, string brush = "Fg", bool bold = false, bool game = false)
            => new TextView
            {
                Text = text, FontSize = Math.Max(Least, size), Foreground = B(brush),
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                FontFamily = game ? GameFont : UiFont, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };

        /// <summary>一句话里夹着不同颜色、不同大小或能点的字（Inlines）才用这个；平常的字一律用 Txt。</summary>
        public static TextBlock Rich(string text, double size = 14, string brush = "Fg", bool bold = false)
            => new TextBlock { Text = text, FontSize = Math.Max(Least, size), Foreground = B(brush), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, FontFamily = UiFont, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

        public static TextView H1(string text) { var t = Txt(text, 21, "Fg", true); t.FontWeight = FontWeights.Bold; return t; }
        public static TextView H3(string text) { var t = Txt(text, 15, "Fg", true); return t; }

        public static Border Pill(string text, string bg = "Bg3", string fg = "Muted", string line = "BorderB")
            => new Border
            {
                Background = B(bg), BorderBrush = B(line), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 1, 7, 2), VerticalAlignment = VerticalAlignment.Center,
                Child = Txt(text, 12, fg),
            };

        public static Button Btn(string text, Action click, string style = null, string tip = null, string name = null)
        {
            var b = new Button { Content = text };
            if (style != null) b.Style = (Style)Application.Current.Resources[style];
            if (tip != null) b.ToolTip = tip;
            AutomationProperties.SetName(b, name ?? tip ?? text);
            b.Click += (s, e) => click();
            return b;
        }

        public static Button IconBtn(string glyph, Action click, string tip, string style = "Btn.Small")
        {
            var b = Btn(glyph, click, style, tip, tip);
            b.Width = 30; b.Padding = new Thickness(0);
            b.FontSize = 15;
            return b;
        }

        public static StackPanel Row(double gap, params UIElement[] kids)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            for (int i = 0; i < kids.Length; i++)
            {
                if (kids[i] == null) continue;
                if (i > 0 && kids[i] is FrameworkElement fe && fe.Margin == default(Thickness)) fe.Margin = new Thickness(gap, 0, 0, 0);
                p.Children.Add(kids[i]);
            }
            return p;
        }

        public static Grid Rows(params GridLength[] heights)
        {
            var g = new Grid();
            foreach (var h in heights) g.RowDefinitions.Add(new RowDefinition { Height = h });
            return g;
        }

        public static Grid Cols(params GridLength[] widths)
        {
            var g = new Grid();
            foreach (var w in widths) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            return g;
        }

        public static GridLength Auto => GridLength.Auto;
        public static GridLength Star => new GridLength(1, GridUnitType.Star);
        public static GridLength Px(double v) => new GridLength(v);

        public static T At<T>(this T e, int row, int col = 0) where T : UIElement { Grid.SetRow(e, row); Grid.SetColumn(e, col); return e; }
        public static T Margin<T>(this T e, double l, double t, double r, double b) where T : FrameworkElement { e.Margin = new Thickness(l, t, r, b); return e; }

        public static Border Card(UIElement child, double pad = 14) => new Border
        {
            Style = (Style)Application.Current.Resources["Card"], Padding = new Thickness(pad), Child = child,
        };
    }

    /// <summary>
    /// 固定占位高度的容器：向父布局只报 Reserve 的高度，实际按分到的大小摆放子元素。
    /// 用于「悬停时内容会变」的信息条，内容变长也不会把下面的页面顶下去（超出的部分省略号截断）。
    /// </summary>
    public sealed class Reserve : Decorator
    {
        public double Height_;
        public Reserve(UIElement child, double height) { Child = child; Height_ = height; ClipToBounds = true; }
        protected override Size MeasureOverride(Size avail)
        {
            Child?.Measure(new Size(avail.Width, Height_));
            return new Size(Child?.DesiredSize.Width ?? 0, Height_);
        }
        protected override Size ArrangeOverride(Size final)
        {
            Child?.Arrange(new Rect(final));
            return final;
        }
    }

    /// <summary>信息条：标签块 + 名称 + 说明（战法 / 专长）。</summary>
    public sealed class InfoCard : Border
    {
        readonly TextView _tag = new TextView(), _name = new TextView(), _desc = new TextView(), _more = new TextView();

        public InfoCard(string tag)
        {
            Style = (Style)Application.Current.Resources["Card"];
            Padding = new Thickness(14, 11, 16, 12);
            MinHeight = 74;
            var g = Kit.Cols(Kit.Auto, Kit.Star);
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var tagBox = new Border
            {
                Background = Kit.B("Head"), CornerRadius = new CornerRadius(5), Padding = new Thickness(8, 2, 8, 3),
                VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 12, 0), Child = _tag,
            };
            Grid.SetRowSpan(tagBox, 2);
            _tag.Text = tag; _tag.FontSize = 13; _tag.Foreground = Kit.B("Gold");
            _name.FontFamily = Kit.GameFont; _name.FontSize = 16; _name.FontWeight = FontWeights.SemiBold; _name.Foreground = Kit.B("Gold");
            _desc.FontSize = 13.5; _desc.Foreground = Kit.B("Fg"); _desc.TextWrapping = TextWrapping.Wrap; _desc.LineHeight = 21;
            _more.FontSize = 12.5; _more.Foreground = Kit.B("Muted"); _more.TextWrapping = TextWrapping.Wrap; _more.LineHeight = 21;
            g.Children.Add(tagBox);
            g.Children.Add(_name.At(0, 1));
            var words = new StackPanel(); words.Children.Add(_desc); words.Children.Add(_more); g.Children.Add(words.At(1, 1));
            Child = g;
        }

        public void Show(string name, string desc)
        {
            _name.Text = name ?? "";
            _name.Visibility = string.IsNullOrEmpty(name) ? Visibility.Collapsed : Visibility.Visible;
            // 第一行是游戏说明（亮），后面是属性 / 触发（灰、小一号），分开好扫；不弹悬停提示（会挡住下面的内容）
            var text = desc ?? ""; int nl = text.IndexOf('\n');
            _desc.Text = nl < 0 ? text : text.Substring(0, nl); _more.Text = nl < 0 ? "" : text.Substring(nl + 1); _more.Visibility = nl < 0 ? Visibility.Collapsed : Visibility.Visible;
            ToolTip = null;
        }

        public void Placeholder(string text)
        {
            _name.Text = "";
            _name.Visibility = Visibility.Collapsed;
            _desc.Text = text; _more.Visibility = Visibility.Collapsed;
            _desc.Foreground = Kit.B("Muted");
            ToolTip = null;
        }

        public void ShowNormal(string name, string desc)
        {
            _desc.Foreground = Kit.B("Fg");
            Show(name, desc);
        }
    }

    /// <summary>列定义与行构造（所有页面共用，保证表头/列宽/对齐一致）。</summary>
    public static class Rows
    {
        public static Col C(string key, string title, double w, CellKind kind = CellKind.Text, TextAlignment a = TextAlignment.Center, bool num = false)
            => new Col(key, title, w, kind, a) { Numeric = num };

        public static Col Debut(Store st, double w = 84) => new Col("service", "登场", w) { SortKey = s => st.DebutSortKey(s) };

        // 所有武将表同一套叫法、同一个次序：
        //   武将 · 四维 · 成长类型 · 战法 ·（登场 · 势力，整列一样就不出）·（这一页专有的）· 所属城 · 编制 · 命令 ·（状态）· 操作
        /// <summary>武将标准列（12 列，不含标记）。</summary>
        public static List<Col> OfficerCols(Store st, bool name = true) => new List<Col>
        {
            C("name", "武将", 128, CellKind.Trainee, TextAlignment.Left),   // 名字下带培养进度细条（没有目标不画）
            C("lead", "统率", 76, CellKind.Stat, num: true), C("valor", "武勇", 76, CellKind.Stat, num: true),
            C("intel", "智略", 76, CellKind.Stat, num: true), C("politics", "政治", 76, CellKind.Stat, num: true),
            C("growth", "成长类型", 126), C("tactic", "战法", 90), Debut(st, 64),
            C("corps", "势力", 88, a: TextAlignment.Left), Home(), Plan(),
            C("action", "命令", 116, CellKind.Action, TextAlignment.Left),
        };

        public static Col Home(double w = 96) => new Col("castle", "所属城", w, CellKind.Text, TextAlignment.Left);
        /// <summary>编制：在哪个配队的哪一段、是不是散将。计划里他该在的城和「所属城」一样时不重复写；没到位、也没在去的路上才写「→ 城」，标红。</summary>
        public static Col Plan(double w = 190, double least = 120) => new Col("plan", "编制", w, CellKind.Muted, TextAlignment.Left) { Fill = true, Least = least, Tip = "所在的配队和阵容；红色「→ 城」= 部署在那座城，但人没到位、也没在去的路上" };
        public const string Arrow = " → ";
        public static string PlanCell(Store st, Officer o) { var (c, there) = st.DeployOf(o); return st.PlanText(o) + (c != null && !there ? Arrow + c.Name : ""); }
        /// <summary>登场、势力整列都一样就收起来，不占宽度。</summary>
        public static void Trim(Table t, params string[] keys)
        {
            foreach (var k in keys.Length > 0 ? keys : new[] { "service", "corps" }) { int i = t.ColIndex(k); if (i >= 0) t.ShowCol(k, t.Rows.Where(r => !r.IsSection && r.T != null && i < r.T.Length).Select(r => r.T[i]).Distinct().Skip(1).Any()); }
        }


        /// <summary>武将列表：标准列 + 标记（13 列）。</summary>
        public static List<Col> ListCols(Store st)
        {
            var l = OfficerCols(st);
            l.Add(C("mark", "标记", 66, CellKind.Mark));
            return l;
        }

        /// <summary>
        /// 整页宽的武将表（详情页下面那种）地方够，多写几样：专长练成几个、培养目标、生卒。排在登场、势力后面；登场照写，不因为整列一样就收。
        /// 窗口窄了按 Shed 的次序先收这几列，不挤别的。行用 <see cref="Wide(Store, Officer, string)"/>。
        /// </summary>
        public static List<Col> WideCols(Store st)
        {
            var l = ListCols(st);
            foreach (var x in l) if (x.Kind == CellKind.Stat) x.Width = 60; else if (x.Key == "name") x.Width = 116; else if (x.Key == "plan") x.Least = 170; else if (x.Key == "service") x.Shed = 4;
            l.InsertRange(l.FindIndex(x => x.Key == "corps") + 1, new[]
            {
                new Col("skills", "专长", 72) { Shed = 2, Tip = "已练成 / 该成长类型的专长总数", SortKey = s => long.TryParse((s ?? "").Split('/')[0].Trim(), out var n) ? n : -1L },
                new Col("goal", "培养目标", 126, CellKind.Muted, TextAlignment.Left) { Shed = 3, Least = 110, Tip = "目标专长，尚差几点成长；没有标记或没有目标的不写" },
                new Col("life", "生卒", 96) { Shed = 1 },
            });
            return l;
        }
        /// <summary>整张表都没有人有培养目标：这一列收起，宽度给编制。</summary>
        public static void TrimWide(Table t) { int i = t.ColIndex("goal"); t.ShowCol("goal", t.Rows.Any(r => !r.IsSection && r.T[i].Length > 0)); }
        /// <summary>WideCols 里那三格。</summary>
        public static string[] WideCells(Store st, Officer o)
        {
            string skills = st.S.GrowthById.TryGetValue(o.Growth, out var g) && g.Skills.Count > 0 ? $"{g.Skills.Count(x => StaticData.Progress(o, x.val).ok)} / {g.Skills.Count}" : "—";
            var goal = st.GoalOf(o); int b = st.MetaYear(o, true), d = st.MetaYear(o, false);
            return new[] { skills, goal == null ? "" : st.S.SkillName(goal.Skill) + " " + goal.StateText, b <= 0 && d <= 0 ? "—" : $"{(b > 0 ? b.ToString() : "?")}–{(d > 0 ? d.ToString() : "?")}" };
        }
        /// <summary>WideCols 的一行（带标记）。</summary>
        public static Row Wide(Store st, Officer o, string id)
        {
            var r = Officer(st, o, id, true); r.T = r.T.Take(9).Concat(WideCells(st, o)).Concat(r.T.Skip(9)).ToArray(); r.G = Grows(o, r.T.Length, 1); return r;
        }

        /// <summary>和 T 对齐的成长小字（「+13」），只填四维那四格。</summary>
        /// <summary>四维格子后的「+成长」小字。切到「当前」时数值已含成长，不再显示（返回全空）。</summary>
        public static string[] Grows(Officer o, int n, int first)
        {
            var g = new string[n];
            if (Data.Officer.ShowCurrent) return g;
            for (int k = 0; k < 4; k++) g[first + k] = Data.Officer.GrowText(o.Grow(k));
            return g;
        }

        static string[] OfficerCells(Store st, Officer o) => new[]
        {
            o.Name, o.Shown(0).ToString(), o.Shown(1).ToString(), o.Shown(2).ToString(), o.Shown(3).ToString(),
            o.GrowthName, o.TacticName, o.DebutText, o.CorpsLabel, o.CastleText, PlanCell(st, o), o.ActionText,
        };

        public static Row Officer(Store st, Officer o, string id, bool mark)
        {
            var t = OfficerCells(st, o).ToList();
            bool m = st.Marked.Contains(o.Idx);
            if (mark) t.Add(m ? Marks.On : Marks.Off);
            var r = new Row { Id = id, T = t.ToArray(), Tag = o, HasMark = mark, Marked = m, G = Grows(o, t.Count, 1) };
            Nobu14Viewer.Ui.Pages.TeamPage.Train(st, r, o);
            return r;
        }

    }
}
