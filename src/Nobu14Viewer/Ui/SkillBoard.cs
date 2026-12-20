using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Ui
{
    /// <summary>一张专长卡的内容。</summary>
    public sealed class SkillTile
    {
        public int Sid;
        public string Name = "", Cond = "", Rank = "";
        /// <summary>右上角状态文字（「✓ 已解锁」「差 7 点」「10 / 35」）。</summary>
        public string State = "";
        /// <summary>进度 0..1；小于 0 = 不画进度条。</summary>
        public double Frac = -1;
        /// <summary>0 = 已达成（绿），1 = 进行中（金），2 = 中性。</summary>
        public int Tone = 2;
        public bool Goal;
        public string Tip;
    }

    /// <summary>
    /// 专长卡片墙：标题行 + 自适应列数的卡片网格。悬停卡片 → Hover(卡片内容，离开整块为 null)，双击 → Open(专长 id)。
    /// 取代旧版「专长行和武将行挤在同一张 13 列表里」的做法。
    /// </summary>
    public sealed class SkillBoard : Border
    {
        public event Action<SkillTile> Hover;
        public event Action<int> Open;

        readonly TextBlock _title = Kit.Txt("", 15, "Gold", true);
        readonly TextBlock _sub = Kit.Txt("", 13, "Muted");
        readonly TextBlock _right = Kit.Txt("", 12, "Dim");
        readonly UniformGrid _grid = new UniformGrid { Columns = 4, Margin = new Thickness(0, 0, -8, -8) };
        const double TileMin = 232;

        static readonly Brush OkFg = Frz(0xA7, 0xCF, 0x93), OkBar = Frz(0x6F, 0xA8, 0x62);
        static readonly Brush TileBg = Frz(0x19, 0x19, 0x1E), TileHover = Frz(0x24, 0x22, 0x1D), GoalLine = Frz(0x8A, 0x72, 0x34);
        static Brush Frz(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }

        public SkillBoard()
        {
            Style = (Style)Application.Current.Resources["Card"];
            Padding = new Thickness(16, 12, 16, 16);
            var head = Kit.Cols(Kit.Auto, Kit.Star, Kit.Auto);
            head.Margin = new Thickness(0, 0, 0, 10);
            _sub.Margin = new Thickness(12, 2, 0, 0);
            _sub.VerticalAlignment = VerticalAlignment.Center;
            _right.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(_title.At(0, 0));
            head.Children.Add(_sub.At(0, 1));
            head.Children.Add(_right.At(0, 2));
            var root = new DockPanel();
            DockPanel.SetDock(head, Dock.Top);
            root.Children.Add(head);
            root.Children.Add(_grid);
            Child = root;
            _grid.SizeChanged += (s, e) => Relayout();
            MouseLeave += (s, e) => Hover?.Invoke(null);
        }

        public string Legend { set => _right.Text = value ?? ""; }

        void Relayout()
        {
            double w = _grid.ActualWidth;
            if (w <= 0) return;
            int cols = Math.Max(2, Math.Min(6, (int)(w / TileMin)));
            if (_grid.Columns != cols) _grid.Columns = cols;
        }

        public void Set(string title, string sub, IEnumerable<SkillTile> tiles)
        {
            _title.Text = title;
            _sub.Text = sub ?? "";
            _grid.Children.Clear();
            foreach (var t in tiles) _grid.Children.Add(Build(t));
            Relayout();
        }

        public int Count => _grid.Children.Count;

        FrameworkElement Build(SkillTile t)
        {
            var name = Kit.Txt((t.Goal ? "◎ " : "") + t.Name, 15.5, "Fg", false, true);
            name.FontWeight = FontWeights.SemiBold;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            if (t.Goal) name.Foreground = Kit.B("Gold");

            var rank = new Border
            {
                CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 0, 6, 1), Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = (Brush)new RankConv(true).Convert(t.Rank, null, null, null),
                Child = new TextBlock
                {
                    Text = t.Rank, FontSize = 11.5, FontWeight = FontWeights.SemiBold, FontFamily = Kit.UiFont,
                    Foreground = (Brush)new RankConv(false).Convert(t.Rank, null, null, null),
                },
                Visibility = string.IsNullOrEmpty(t.Rank) ? Visibility.Collapsed : Visibility.Visible,
            };
            var top = Kit.Cols(Kit.Star, Kit.Auto);
            top.Children.Add(name.At(0, 0));
            top.Children.Add(rank.At(0, 1));

            var cond = Kit.Txt(t.Cond, 12.5, "CondFg");
            cond.TextTrimming = TextTrimming.CharacterEllipsis;
            var state = Kit.Txt(t.State, 12, t.Tone == 0 ? "Fg" : "Muted");
            if (t.Tone == 0) state.Foreground = OkFg;
            state.Margin = new Thickness(8, 0, 0, 0);
            var mid = Kit.Cols(Kit.Star, Kit.Auto);
            mid.Margin = new Thickness(0, 3, 0, 0);
            mid.Children.Add(cond.At(0, 0));
            mid.Children.Add(state.At(0, 1));

            var body = new StackPanel();
            body.Children.Add(top);
            body.Children.Add(mid);
            if (t.Frac >= 0)
            {
                var track = new Border { Height = 3, CornerRadius = new CornerRadius(1.5), Background = Kit.B("BarTrack"), Margin = new Thickness(0, 7, 0, 0) };
                var fill = new Border { CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left, Background = t.Tone == 0 ? OkBar : Kit.B("BarFill") };
                double f = Math.Max(0, Math.Min(1, t.Frac));
                track.Child = fill;
                track.SizeChanged += (s, e) => fill.Width = f * track.ActualWidth;
                body.Children.Add(track);
            }

            var card = new Border
            {
                Background = TileBg, BorderBrush = t.Goal ? GoalLine : Kit.B("Line"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7), Padding = new Thickness(12, 8, 12, 10), Margin = new Thickness(0, 0, 8, 8),
                Child = body, Cursor = Cursors.Hand, Tag = t.Sid,
            };
            AutomationProperties_Name(card, t.Name + " " + t.Cond + " " + t.State);
            card.MouseEnter += (s, e) => { card.Background = TileHover; Hover?.Invoke(t); };
            card.MouseLeave += (s, e) => card.Background = TileBg;
            card.MouseLeftButtonDown += (s, e) => { if (e.ClickCount == 2) { Open?.Invoke(t.Sid); e.Handled = true; } };
            return card;
        }

        static void AutomationProperties_Name(DependencyObject d, string name) =>
            System.Windows.Automation.AutomationProperties.SetName(d, name);

        // ---------------- 常用构造 ----------------
        /// <summary>某武将在这条专长上的进度卡。</summary>
        public static SkillTile ForOfficer(StaticData s, Officer o, int sid, int val, bool goal)
        {
            var (ok, pts, exp) = StaticData.Progress(o, val);
            var need = StaticData.NeedOf(val);
            double frac = -1;
            if (need != null)
            {
                int tot = need.Sum(), have = 0;
                for (int k = 0; k < 4; k++) have += Math.Min(need[k], o.Grow(k));
                frac = tot == 0 ? 1 : (double)have / tot;
            }
            s.SkillById.TryGetValue(sid, out var sk);
            return new SkillTile
            {
                Sid = sid, Name = s.SkillName(sid), Cond = s.ConditionShort(val), Rank = sk?.Rank ?? "",
                State = ok ? "✓ 已解锁" : $"差 {pts} 点", Frac = frac, Tone = ok ? 0 : 1, Goal = goal,
                Tip = Tip(sk, ok ? "已解锁" : $"还差 {pts} 点（{exp} 经验）"),
            };
        }

        /// <summary>不针对某个武将：显示条件 + 一段统计（如「本势力 10 / 35」）。</summary>
        public static SkillTile Plain(StaticData s, int sid, int val, string state, double frac)
        {
            s.SkillById.TryGetValue(sid, out var sk);
            return new SkillTile
            {
                Sid = sid, Name = s.SkillName(sid), Cond = s.ConditionShort(val), Rank = sk?.Rank ?? "",
                State = state ?? "", Frac = frac, Tone = frac >= 1 ? 0 : frac >= 0 ? 1 : 2, Tip = Tip(sk, null),
            };
        }

        /// <summary>专长说明一段话：描述 + 「系统 · 等级 · 发动率 · 效果」。</summary>
        public static string Describe(Skill sk)
        {
            if (sk == null) return "";
            var attrs = new List<string>();
            if (sk.Sys.Length > 0) attrs.Add("系统 " + sk.Sys);
            if (sk.Rank.Length > 0) attrs.Add("等级 " + sk.Rank);
            if (sk.Rate.Length > 0) attrs.Add("发动率 " + sk.Rate);
            if (sk.Effect.Length > 0) attrs.Add(sk.Effect);
            return sk.Desc + (attrs.Count > 0 ? "\n" + string.Join("　·　", attrs) : "");
        }

        static string Tip(Skill sk, string extra)
        {
            if (sk == null) return extra;
            return Describe(sk) + (extra != null ? "　·　" + extra : "");
        }
    }
}
