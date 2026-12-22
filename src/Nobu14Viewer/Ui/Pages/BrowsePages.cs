using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Nobu14Viewer.Core;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Ui.Pages
{
    static class PageKit
    {
        public static TextBlock Count() => Kit.Txt("", 13.5, "Muted");

        /// <summary>
        /// 每个渲染帧最多做一次的刷新：拖动换选时鼠标一帧内可能划过好几行（4K DPI），每行都请求刷新，
        /// 但只在下一帧出图前（CompositionTarget.Rendering）做一次、按最新状态做，中间的跳过。
        /// </summary>
        public sealed class FrameRefresh
        {
            static readonly List<FrameRefresh> _pending = new List<FrameRefresh>();
            readonly Action _work;
            bool _hooked;
            public FrameRefresh(Action work) { _work = work; }
            public void Request()
            {
                if (_hooked) return;
                _hooked = true;
                _pending.Add(this);
                System.Windows.Media.CompositionTarget.Rendering += OnFrame;
            }
            void OnFrame(object s, EventArgs e) => Now();
            /// <summary>有待办就立刻做（松手、或别的途径要求马上刷新）。</summary>
            public void Now()
            {
                if (!_hooked) return;
                Cancel();
                _work();
            }
            /// <summary>别的途径已经刷新过了，撤掉待办。</summary>
            public void Cancel()
            {
                if (!_hooked) return;
                _hooked = false;
                _pending.Remove(this);
                System.Windows.Media.CompositionTarget.Rendering -= OnFrame;
            }
            /// <summary>性能测试用：立刻做完所有待办。</summary>
            public static void FlushAll() { foreach (var f in _pending.ToArray()) f.Now(); }
        }

        /// <summary>打的字对不对得上：原文、简体、全拼、首字母。</summary>
        public static bool Hit(string q, params string[] fields) =>
            string.IsNullOrEmpty(q) || fields.Any(s => !string.IsNullOrEmpty(s) && (s.Contains(q) || Infra.Hans.FromHant(s).Contains(q) || Pinyin.Matches(q, s)));

        /// <summary>页内找武将：名字 / 战法 / 成长类型 / 所在城；skills = 两个字以上时连会的专长一起找。</summary>
        public static bool Match(Store st, Officer o, string q, bool skills = false)
        {
            if (string.IsNullOrEmpty(q)) return true;
            if (Hit(q, o.Name, o.TacticName, o.GrowthName, o.Castle)) return true;
            return skills && q.Length > 1 && st.S.GrowthById.TryGetValue(o.Growth, out var g) && g.Skills.Any(x => Hit(q, st.S.SkillName(x.skill)));
        }

        /// <summary>专长 / 成长类型 / 战法三页的页头操作：搜索。</summary>
        public static StackPanel RefBar(IShell sh, string key, Action<string> search)
        {
            return Kit.Row(10, Parts.Search("搜索", 220, search));
        }

        /// <summary>副栏里紧跟面包屑的一串（计数、标签…），见 PageBase.HeadBar。列表页不再单占一行大标题。</summary>
        public static StackPanel Bar(params UIElement[] items)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            foreach (var t in items)
                if (t is FrameworkElement fe)
                {
                    fe.Margin = new Thickness(p.Children.Count == 0 ? 0 : 12, 0, 0, 0);
                    fe.VerticalAlignment = VerticalAlignment.Center;
                    p.Children.Add(fe);
                }
            return p;
        }

        /// <summary>表头计数跟着筛选走：没筛选「440 人」，有筛选「37 / 440 人」（分段标题行不算）。</summary>
        public static TextBlock Count(Table t, string unit) => Follow(Count(), t, unit);

        public static TextBlock Follow(TextBlock tb, Table t, string unit)
        {
            t.Applied += () =>
            {
                int all = t.Rows.Count(r => !r.IsSection), shown = t.Shown.Count(r => !r.IsSection);
                tb.Text = t.Filters.Count > 0 && shown != all ? $"{shown} / {all} {unit}" : $"{all} {unit}";
            };
            return tb;
        }

        public static Border StatTile(string label, Officer o, int k)
        {
            int value = o.Shown(k), grow = o.Grow(k);
            var g = new StackPanel();
            var head = Kit.Cols(Kit.Star, Kit.Auto);
            head.Children.Add(Kit.Txt(label, 12, "Muted").At(0, 0));
            if (o.Exp[k] > 0)
                head.Children.Add(Kit.Txt(grow >= Officer.MaxGrow ? "成长已满" : $"下一点差 {o.ToNext(k)}", 11.5, "Dim").At(0, 1));
            g.Children.Add(head);
            var v = Parts.Num(value.ToString(), 26, value >= 90 ? "Tier3" : value >= 80 ? "Tier2" : value < 60 ? "Muted" : "Fg", true);
            v.FontWeight = FontWeights.Bold;
            var line = Kit.Row(6, v);
            // 「当前」模式数值已含成长：不再挂「+x」，拆分放到数值的悬停提示里
            if (grow > 0 && Officer.ShowCurrent)
                v.ToolTip = $"基准 {o.Base(k)} + 成长 {grow} = 当前 {o.Now(k)}（经验 {o.Exp[k]} / 2000）";
            if (grow > 0 && !Officer.ShowCurrent)
            {
                var gt = Kit.Txt("+" + grow, 14, "Gold", true);
                gt.Foreground = new SolidColorBrush(grow >= Officer.MaxGrow ? Color.FromRgb(0x7A, 0xAE, 0x76) : Color.FromRgb(0xB4, 0x9C, 0x64));
                gt.VerticalAlignment = VerticalAlignment.Bottom;
                gt.Margin = new Thickness(0, 0, 0, 4);
                gt.ToolTip = $"成长 +{grow}（经验 {o.Exp[k]} / 2000）　基准 {o.Base(k)} → 当前 {o.Now(k)}";
                line.Children.Add(gt);
            }
            g.Children.Add(line);
            var track = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = Kit.B("BarTrack"), Margin = new Thickness(0, 5, 0, 0) };
            var fill = new Border { CornerRadius = new CornerRadius(2), Background = Kit.B("BarFill"), HorizontalAlignment = HorizontalAlignment.Left };
            track.Child = fill;
            track.SizeChanged += (s, e) => fill.Width = Math.Max(0, Math.Min(100, value)) / 100.0 * track.ActualWidth;
            g.Children.Add(track);
            return new Border
            {
                Padding = new Thickness(12, 8, 12, 10), CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Color.FromArgb(0x38, 0, 0, 0)),
                BorderBrush = Kit.B("Line"), BorderThickness = new Thickness(1), Child = g,
            };
        }

        public static Border NumTile(string label, string value, string brush = "Fg")
        {
            var g = new StackPanel();
            g.Children.Add(Kit.Txt(label, 12, "Muted"));
            var v = Kit.Txt(value, 20, brush, true, true);
            g.Children.Add(v);
            return new Border
            {
                Padding = new Thickness(12, 7, 12, 8), CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Color.FromArgb(0x38, 0, 0, 0)),
                BorderBrush = Kit.B("Line"), BorderThickness = new Thickness(1), Child = g,
            };
        }

        /// <summary>一排数字（标签小字 + 大数字），等宽、竖线隔开，放在卡片里；比一排独立小卡安静。</summary>
        public static Grid KpiStrip(params (string label, string value, string brush)[] items)
        {
            var g = new Grid();
            for (int i = 0; i < items.Length; i++)
            {
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var st = new StackPanel { Margin = new Thickness(i == 0 ? 0 : 20, 0, 8, 0) };
                st.Children.Add(Kit.Txt(items[i].label, 12, "Muted"));
                st.Children.Add(Parts.Num(items[i].value, 23, items[i].brush, true).Margin(0, 2, 0, 0));
                g.Children.Add(new Border
                {
                    BorderBrush = Kit.B("Line"), BorderThickness = new Thickness(i == 0 ? 0 : 1, 0, 0, 0), Child = st,
                }.At(0, i));
            }
            return g;
        }

        public static UniformGrid Tiles(int cols, params UIElement[] tiles)
        {
            var u = new UniformGrid { Columns = cols };
            foreach (var t in tiles) { if (t is FrameworkElement fe) fe.Margin = new Thickness(0, 0, 10, 0); u.Children.Add(t); }
            return u;
        }

        /// <summary>
        /// 详情页的整页滚动：页面内容（含整表展开的表格）放进一个竖向滚动区。
        /// 滚动条挪到主区域右侧留白里（-14 / +14），不压在表格最右一列上。
        /// </summary>
        public sealed class PageScroll : ScrollViewer
        {
            object _key;
            public PageScroll(FrameworkElement content)
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
                Focusable = false;
                Margin = new Thickness(0, 0, -14, 0);
                content.Margin = new Thickness(0, 0, 14, 0);
                Content = content;
                Host = new Grid();
                Host.Children.Add(this);
                Top = new BackToTop { Margin = new Thickness(0, 0, 24, 20) };
                Host.Children.Add(Top);
                Top.Attach(this);
            }
            /// <summary>页面放这个（滚动区 + 右下角「回到顶部」）。</summary>
            public readonly Grid Host;
            public readonly BackToTop Top;
            /// <summary>换了一个实体（另一个武将 / 专长…）就回到顶部；同一实体刷新时保持滚动位置。</summary>
            public void TopIfNew(object key)
            {
                if (Equals(key, _key)) return;
                _key = key;
                ScrollToTop();
            }
        }

        /// <summary>专长信息条的固定高度：名称一行 + 说明两行。</summary>
        public const double InfoH = 90;

        public const string SkillPlaceholder = "将鼠标移到下方专长行上（或点选一行），此处显示完整说明和所缺的四维";

        /// <summary>悬停 / 选中的专长 → 信息条显示说明（都没有时回到提示）。</summary>
        public static void ShowTile(InfoCard card, SkillTile t)
        {
            if (t == null) card.Placeholder(SkillPlaceholder);
            else card.ShowNormal(t.Name, t.Tip ?? "");
        }

        /// <summary>区块小标题：标题 + 金色计数 + 灰色说明。</summary>
        public static FrameworkElement SubHead(string title, TextBlock count, string hint)
        {
            var t = Kit.Txt(title, 15, "Fg", true);
            count.FontSize = 13.5;
            count.Margin = new Thickness(10, 1, 0, 0);
            count.VerticalAlignment = VerticalAlignment.Center;
            var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 0, 8) };
            p.Children.Add(t);
            p.Children.Add(count);
            if (!string.IsNullOrEmpty(hint))
            {
                var h = Kit.Txt(hint, 12, "Dim");
                h.Margin = new Thickness(12, 2, 0, 0);
                h.VerticalAlignment = VerticalAlignment.Center;
                p.Children.Add(h);
            }
            return p;
        }

        /// <summary>金色小按钮（成长类型 ›）。</summary>
        public static Button Chip(Action click, string tip)
        {
            var b = Kit.Btn("", click, "Btn.Small", tip);
            b.Background = Kit.B("Head"); b.BorderBrush = new SolidColorBrush(Color.FromRgb(0x3E, 0x34, 0x1F)); b.Foreground = Kit.B("Gold");
            return b;
        }

        public static Border RankBadge(string rank) => new Border
        {
            CornerRadius = new CornerRadius(5), Padding = new Thickness(9, 1, 9, 2), Margin = new Thickness(0, 4, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = (Brush)new RankConv(true).Convert(rank, null, null, null),
            Child = new TextBlock
            {
                Text = "等级 " + rank, FontSize = 13, FontWeight = FontWeights.SemiBold, FontFamily = Kit.UiFont,
                Foreground = (Brush)new RankConv(false).Convert(rank, null, null, null),
            },
        };

        public static FrameworkElement KeyVal(string k, string v)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 4, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            p.Children.Add(Kit.Txt(k, 12.5, "Dim"));
            var t = Kit.Txt(v, 14, "Fg");
            t.Margin = new Thickness(6, 0, 0, 0);
            p.Children.Add(t);
            return p;
        }
    }

    // ============================== 武将详情 ==============================
    public sealed class OfficerDetailPage : PageBase
    {
        readonly Grid _root = Kit.Rows(Kit.Auto, Kit.Auto, Kit.Auto, Kit.Auto, Kit.Auto, Kit.Auto);
        readonly PageKit.PageScroll _scroll;
        readonly TextBlock _name = Kit.Txt("", 28, "Fg", true, true);
        readonly TextBlock _planCount = PageKit.Count();
        readonly FrameworkElement _planHead;
        /// <summary>所属配队 / 部署：每个「配队 × 阵容」一行，散将一行；「移出」按钮直接拿掉，立即保存。</summary>
        public readonly Table Plans;
        readonly Button _gchip;
        /// <summary>标记 / 取消标记这个武将。</summary>
        public readonly Button Mark;
        readonly WrapPanel _facts = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        readonly ContentControl _goal = new ContentControl { VerticalAlignment = VerticalAlignment.Center };
        readonly ContentControl _tiles = new ContentControl();
        readonly InfoCard _tactic = new InfoCard("战法"), _skill = new InfoCard("专长");
        readonly TextBlock _sameCount = PageKit.Count();
        public readonly SkillBoard Board = new SkillBoard();
        public readonly Table Table;
        Officer _cur;
        /// <summary>信息卡平时显示的专长：培养目标，没有就第一个还没练成的。</summary>
        SkillTile _first;
        PageState _state;

        public OfficerDetailPage(IShell shell) : base(shell)
        {
            _name.FontWeight = FontWeights.Bold;
            _name.Cursor = Cursors.Hand;
            _name.ToolTip = "双击查看该武将的成长类型";
            _name.MouseLeftButtonDown += (s, e) => { if (e.ClickCount == 2 && _cur != null) Shell.ShowGrowthOfOfficer(_cur); };
            _gchip = PageKit.Chip(() => { if (_cur != null) Shell.ShowGrowthOfOfficer(_cur); }, "查看该武将的成长类型与专长条件");
            // 头部三行，从上往下读，眼睛不用左右来回：
            // ① 姓名 + 成长类型 + 势力 / 所属 / 登场 / 生卒 / 命令（标签灰、值亮），最右培养目标；
            // ② 四维（整行等宽）；③ 战法 | 专长（悬停的那条）并排，各自 名字 / 说明 / 属性 三行
            var row1 = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(_goal, Dock.Right);
            row1.Children.Add(_goal);
            Mark = Kit.Btn("☆ 标记", () => { if (_cur == null) return; Shell.ToggleMark(_cur); Render(_state); }, "Btn.Small", "标记 / 取消标记（立即保存）"); Mark.VerticalAlignment = VerticalAlignment.Center;
            var idn = Kit.Row(14, _name, Mark, _gchip);
            idn.VerticalAlignment = VerticalAlignment.Center;
            var left1 = new StackPanel { Orientation = Orientation.Horizontal };
            left1.Children.Add(idn);
            left1.Children.Add(new Border { Width = 1, Height = 22, Background = Kit.B("Line"), Margin = new Thickness(20, 4, 20, 0), VerticalAlignment = VerticalAlignment.Center });
            left1.Children.Add(_facts);
            row1.Children.Add(left1);
            var who = new StackPanel();
            who.Children.Add(row1);
            _tiles.Margin = new Thickness(0, 14, -10, 0);
            who.Children.Add(_tiles);
            var whoCard = new Border { Style = (Style)Application.Current.Resources["Card"], Background = Kit.B("HeroBg"), Padding = new Thickness(20, 14, 20, 16), Child = who };

            var infos = Kit.Cols(Kit.Star, Kit.Px(12), Kit.Star);
            infos.Children.Add(_tactic.At(0, 0));
            infos.Children.Add(new Reserve(_skill, PageKit.InfoH).At(0, 2));

            var hero = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
            hero.Children.Add(whoCard);
            hero.Children.Add(infos.Margin(0, 12, 0, 0));

            Board.Margin = new Thickness(0, 0, 0, 14);
            Board.Open += sid => Shell.ShowSkill(sid);
            Board.Hover += t => PageKit.ShowTile(_skill, t ?? _first);
            Board.Pick += t =>
            {
                if (_cur == null) return;
                var msg = PlanKit.PickForOfficer(Shell, _cur, t);
                Render(_state);
                Shell.Status(msg);
            };

            Plans = new Table(new List<Col>
            {
                Rows.C("squad", "配队", 150, CellKind.Squad, TextAlignment.Left),
                Rows.C("lineup", "阵容", 90),
                new Col("castle", "部署", 160, CellKind.Text, TextAlignment.Left) { Fill = true },
                new Col("op", "操作", 96, CellKind.Pick) { Sortable = false, Filterable = false },   // 操作列放最后
            }) { FitAll = true };
            Plans.List.MinHeight = 0;   // 按行数撑开；没有行时整段隐藏，不用给空表留提示的位置
            Plans.PickClicked += RemovePlan;
            Plans.Activated += r =>
            {
                if (!(r.Tag is PlanRef p)) return;
                if (p.Squad != null) { St.ActiveSquadId = p.Squad.Id; Shell.Navigate(new PageState("team", "team")); }
                else Shell.Navigate(new PageState("deploy", "deploy"));
            };
            Plans.Status += Shell.Status;
            _planHead = PageKit.SubHead("所属配队 / 部署", _planCount, null);

            Table = new Table(Rows.ListCols(St)) { EmptyText = "当前势力没有同类型武将", FitAll = true };
            Table.Activated += r => { if (r.Tag is Officer o) Shell.ShowOfficer(o); };
            Table.MarkClicked += r => { if (r.Tag is Officer o) Shell.ToggleMark(o); };
            Table.Status += Shell.Status;

            _root.Children.Add(hero.At(0));
            _root.Children.Add(_planHead.At(1));
            _root.Children.Add(Plans.Margin(0, 0, 0, 14).At(2));
            _root.Children.Add(Board.At(3));
            _root.Children.Add(PageKit.SubHead("同类型武将", _sameCount, "当前势力中同一成长类型的武将").At(4));
            _root.Children.Add(Table.At(5));
            _scroll = new PageKit.PageScroll(_root);
        }

        public override FrameworkElement View => _scroll.Host;

        /// <summary>头部右上的培养目标：「培养目标」+ 专长名（金）+ 进度（差几点 / 经验，练成绿）+ 类型默认；没目标不显示。</summary>
        FrameworkElement GoalPill(Officer o)
        {
            var g = St.GoalOf(o);
            if (g == null && !(St.OfficerGoal.TryGetValue(o.Idx, out var v) && v == Store.NoGoal)) return null;
            var p = new StackPanel { Orientation = Orientation.Horizontal };
            p.Children.Add(Kit.Txt("培养目标", 12.5, "Muted").Margin(0, 2, 10, 0));
            if (g == null) p.Children.Add(Kit.Txt("不培养", 14, "Dim", true));
            else
            {
                p.Children.Add(Kit.Txt(St.S.SkillName(g.Skill), 15, "Gold", true, true));
                p.Children.Add(g.Ok ? Kit.Txt("已练成", 13, "KokuFg", true).Margin(10, 1, 0, 0)
                    : g.Reachable ? Kit.Txt($"差 {g.Points} 点 · {g.Exp:N0} 经验", 13, "Fg").Margin(10, 1, 0, 0)
                    : Kit.Txt("成长类型不含此专长", 13, "DirtyFg").Margin(10, 1, 0, 0));
                if (!g.Own) p.Children.Add(Kit.Txt("类型默认", 12, "Dim").Margin(10, 2, 0, 0));
            }
            return new Border
            {
                Background = Kit.B("Head"), BorderBrush = Kit.B("HeadLine"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5),
                Padding = new Thickness(14, 4, 16, 5), Child = p,
            };
        }

        /// <summary>专长表标题后的一句培养状态。</summary>
        public static string TrainSummary(Store st, Officer o)
        {
            if (!st.Marked.Contains(o.Idx)) return "未标记（设定目标时一并标记）";
            var g = st.GoalOf(o);
            if (g == null) return st.OfficerGoal.TryGetValue(o.Idx, out var v) && v == Store.NoGoal ? "不培养" : "没有目标";
            return st.S.SkillName(g.Skill) + (g.Own ? "" : "（类型默认）") + " · " + g.StateText;
        }
        public override IEnumerable<Table> Tables { get { yield return Plans; yield return Table; } }
        public override List<string> Crumbs(PageState s) => new List<string> { s.Officer?.Name ?? "" };

        /// <summary>「所属配队 / 部署」一行指向的位置：配队的某个阵容，或某城的散将（Squad = null）。</summary>
        public sealed class PlanRef { public Squad Squad; public string Which; public int Castle; }

        /// <summary>武将在配队 / 部署里的所有位置（当前和目标都在 = 两行，可分别移出）。</summary>
        public static List<Row> PlanRows(Store st, Officer o)
        {
            var rows = new List<Row>();
            string CastleName(int ci) => st.CastleByIdx(ci)?.Name ?? "城#" + ci;
            foreach (var s in st.Squads)
            {
                var ci = st.SquadCastle(s);
                foreach (var which in new[] { "current", "target", "bench" })
                {
                    if (!s.Lineup(which).Contains(o.Idx)) continue;
                    // 部署的是当前 + 候补；目标阵容不随配队部署
                    string where = which == "target" ? "—" : ci.HasValue ? CastleName(ci.Value) : "未部署";
                    rows.Add(new Row
                    {
                        Id = which[0] + ":" + s.Id, Tag = new PlanRef { Squad = s, Which = which },
                        T = new[] { s.Name, which == "current" ? "当前" : which == "target" ? "目标" : "候补", where, "移出" },
                        K = new[] { which, null, null, null },
                    });
                }
            }
            foreach (var (ci, sq) in st.PlacesOf(o.Idx))
                if (sq == null)
                    rows.Add(new Row { Id = "l:" + ci, Tag = new PlanRef { Castle = ci }, T = new[] { "—", "散将", CastleName(ci), "移出" } });
            return rows;
        }

        public void RemovePlan(Row r)
        {
            if (_cur == null || !(r.Tag is PlanRef p)) return;
            if (p.Squad != null) Acts.Leave(Shell, p.Squad, p.Which, _cur); else Acts.RemoveLoose(Shell, p.Castle, _cur.Idx);
        }
        public override void FocusMain() => Table.FocusSelectedOrList();

        public override void Render(PageState s)
        {
            var o = s.Officer;
            if (o == null) return;
            _cur = o;
            _state = s;
            _scroll.TopIfNew(o.Idx);
            St.S.GrowthById.TryGetValue(o.Growth, out var g);
            _name.Text = o.Name;
            bool marked = St.Marked.Contains(o.Idx); Mark.Content = marked ? "★ 已标记" : "☆ 标记"; Mark.Foreground = Kit.B(marked ? "Gold" : "Fg");
            _gchip.Content = (g?.Name ?? "#" + o.Growth) + "  ›";
            _tiles.Content = PageKit.Tiles(4, PageKit.StatTile("统率", o, 0), PageKit.StatTile("武勇", o, 1),
                PageKit.StatTile("智略", o, 2), PageKit.StatTile("政治", o, 3));

            _facts.Children.Clear();
            void Fact(string label, string value, string fg = "Fg")
            {
                var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 26, 0), VerticalAlignment = VerticalAlignment.Center };
                p.Children.Add(Kit.Txt(label, 12.5, "Muted").Margin(0, 2, 8, 0));
                p.Children.Add(Kit.Txt(value, 14, fg, false, true));
                _facts.Children.Add(p);
            }
            if (o.CorpsLabel != "—") Fact("势力", o.CorpsLabel);
            if (o.CastleText != "—") Fact("所属", o.CastleText);
            if (St.DeployOf(o) is var dp && dp.castle != null) Fact("部署到", dp.castle.Name + (dp.there ? "" : "（未到位）"), dp.there ? "Live" : "Alert");
            if (o.Held) Fact(o.DebutText, St.HeldNote(o), "Alert"); else Fact("登场", o.DebutText);
            int b = St.MetaYear(o, true), d = St.MetaYear(o, false);
            if (b != 0) Fact("生卒", $"{b} – {(d != 0 ? d.ToString() : "?")}");
            if (!o.Held && o.ActionText != "—") Fact("命令", o.ActionText);
            _goal.Content = GoalPill(o);

            var plans = PlanRows(St, o);
            _planCount.Text = plans.Count + " 处";
            Plans.SetRows(plans);
            var vis = plans.Count > 0 ? Visibility.Visible : Visibility.Collapsed;   // 不在任何计划里就整段不占高度
            _planHead.Visibility = vis;
            Plans.Visibility = vis;

            if (o.TacticName != "—") _tactic.ShowNormal(o.TacticName, St.S.TacticFullText(o.TacticName));
            else _tactic.ShowNormal("—", "未读取到这名武将的战法");
            var skills = g?.Skills ?? new List<(int, int)>();
            int goalSid = St.GoalOf(o)?.Skill ?? -1;
            var tiles = skills.Select(x => SkillBoard.ForOfficer(St.S, o, x.skill, x.val, x.skill == goalSid)).ToList();
            PlanKit.FillOfficerPicks(St, o, tiles);
            int got = tiles.Count(t => t.Tone == 0);
            int gi = skills.FindIndex(x => x.Item1 == goalSid);
            _first = gi >= 0 ? tiles[gi] : tiles.FirstOrDefault(t => t.Tone != 0) ?? tiles.FirstOrDefault();
            PageKit.ShowTile(_skill, _first);
            Board.Set("专长", $"{skills.Count} 种 · 已练成 {got} · 培养：" + TrainSummary(St, o), tiles);

            var same = St.CorpsMembers().Where(x => x.Growth == o.Growth).ToList();
            _sameCount.Text = same.Count + " 人";
            Table.SetRows(same.Select(x => Rows.Officer(St, x, x.Idx.ToString(), true)));
        }
    }

    // ============================== 全部成长类型 ==============================
    public sealed class GrowthListPage : PageBase
    {
        readonly Grid _root = Kit.Rows(Kit.Auto, Kit.Star);
        readonly TextBlock _count = PageKit.Count();
        public readonly Table Table;

        readonly StackPanel _bar;
        string _q = "";
        public override FrameworkElement HeadBar => _count;
        public override FrameworkElement Actions => _bar;

        public GrowthListPage(IShell shell) : base(shell)
        {
            Table = new Table(new List<Col>
            {
                Rows.C("name", "成长类型", 170, CellKind.Name, TextAlignment.Left),
                new Col("mine", "本势力", 76) { Numeric = true, Tip = "本势力已登场、属此成长类型的人数" }, new Col("marked", "已标记", 76) { Numeric = true },
                Rows.C("n", "专长数", 76, num: true),
                new Col("skills", "专长一览", 600, CellKind.Muted, TextAlignment.Left) { Fill = true },
            });
            Table.Activated += r => { if (r.Tag is GrowthType g) Shell.ShowGrowthType(g.Id); };
            PageKit.Follow(_count, Table, "种");
            Table.Status += Shell.Status;
            _bar = PageKit.RefBar(shell, "allgrowth", q => { _q = q; Render(null); });
            _root.Children.Add(Table.At(1));
        }

        public override FrameworkElement View => _root;
        public override IEnumerable<Table> Tables { get { yield return Table; } }
        public override void FocusMain() => Table.FocusSelectedOrList();

        public override void Render(PageState s)
        {
            var gs = St.S.GrowthTypes;
            var mine = St.CorpsMembers().Where(o => o.InPlay).ToLookup(o => o.Growth);
            Table.SetRows(gs.Where(g => PageKit.Hit(_q, new[] { g.Name }.Concat(g.Skills.Select(e => St.S.SkillName(e.skill))).ToArray())).Select(g => new Row
            {
                Id = g.Id.ToString(), Tag = g,
                T = new[] { g.Name, mine[g.Id].Count().ToString(), mine[g.Id].Count(o => St.Marked.Contains(o.Idx)).ToString(), g.Skills.Count.ToString(), string.Join("　", g.Skills.Select(e => St.S.SkillName(e.skill))) },
            }));
        }
    }

    // ============================== 成长类型详情 ==============================
    public sealed class GrowthDetailPage : PageBase
    {
        /// <summary>信息卡平时显示的专长：培养目标，没有就第一个还没练成的。</summary>
        SkillTile _first;
        readonly Grid _root = Kit.Rows(Kit.Auto, Kit.Auto, Kit.Auto, Kit.Auto, Kit.Auto);
        readonly PageKit.PageScroll _scroll;
        readonly TextBlock _title = Kit.H1(""), _sub = Kit.Txt("", 15, "Gold", false, true);
        readonly InfoCard _tactic = new InfoCard("战法"), _skill = new InfoCard("专长");
        readonly Grid _infos = Kit.Cols(Kit.Star, Kit.Star);
        readonly Reserve _skillBox;
        readonly TextBlock _memCount = PageKit.Count();
        public readonly SkillBoard Board = new SkillBoard();
        public readonly Table Table;
        Officer _from;
        GrowthType _gt;
        PageState _state;

        public GrowthDetailPage(IShell shell) : base(shell)
        {
            _title.FontFamily = Kit.GameFont;
            _title.FontSize = 24;
            _sub.VerticalAlignment = VerticalAlignment.Bottom;
            _sub.Margin = new Thickness(16, 0, 0, 3);
            var head = Kit.Row(16, _title, _sub);
            head.Margin = new Thickness(0, 0, 0, 12);
            _infos.Margin = new Thickness(0, 0, 0, 12);
            _infos.Children.Add(_tactic.At(0, 0));
            _skillBox = new Reserve(_skill, PageKit.InfoH);
            _infos.Children.Add(_skillBox.At(0, 1));

            Board.Margin = new Thickness(0, 0, 0, 14);
            Board.Open += sid => Shell.ShowSkill(sid);
            Board.Hover += t => PageKit.ShowTile(_skill, t ?? _first);
            // 从某个武将进来 = 设他的目标；直接看成长类型 = 设类型默认目标
            Board.Pick += t =>
            {
                if (_gt == null) return;
                var msg = _from != null ? PlanKit.PickForOfficer(Shell, _from, t) : PlanKit.PickForGrowth(Shell, _gt, t);
                Render(_state);
                Shell.Status(msg);
            };

            Table = new Table(Rows.ListCols(St)) { EmptyText = "当前势力没有此成长类型的武将", FitAll = true };
            PageKit.Follow(_memCount, Table, "人");
            Table.Activated += r => { if (r.Tag is Officer o) Shell.ShowOfficer(o); };
            Table.MarkClicked += r => { if (r.Tag is Officer o) Shell.ToggleMark(o); };
            Table.Status += Shell.Status;

            _root.Children.Add(head.At(0));
            _root.Children.Add(_infos.At(1));
            _root.Children.Add(Board.At(2));
            _root.Children.Add(PageKit.SubHead("拥有此成长类型的武将", _memCount, "当前势力").At(3));
            _root.Children.Add(Table.At(4));
            _scroll = new PageKit.PageScroll(_root);
        }

        public override FrameworkElement View => _scroll.Host;
        public override IEnumerable<Table> Tables { get { yield return Table; } }
        public override void FocusMain() => Table.FocusSelectedOrList();

        public override List<string> Crumbs(PageState s)
        {
            var l = new List<string> { s.Growth?.Name ?? "" };
            if (s.Officer != null) l.Add(s.Officer.Name);
            return l;
        }

        public override void Render(PageState s)
        {
            var g = s.Growth;
            if (g == null) return;
            var o = _from = s.Officer;
            _gt = g; _state = s;
            _scroll.TopIfNew((g.Id, o?.Idx));
            _title.Text = g.Name;
            _sub.Text = o == null ? "" : $"{o.Name}　{o.Shown(0)} / {o.Shown(1)} / {o.Shown(2)} / {o.Shown(3)}";

            // 战法条：只在「从某个武将进来」且有战法时显示；没有战法时整行不要（专长说明、效果已经在表里成列，
            // 只剩一块空的悬停说明框没必要单占一行）
            bool showTac = o != null && o.TacticName != "—";
            _tactic.Visibility = showTac ? Visibility.Visible : Visibility.Collapsed;
            _infos.Visibility = showTac ? Visibility.Visible : Visibility.Collapsed;
            if (showTac) _tactic.ShowNormal(o.TacticName, St.S.TacticFullText(o.TacticName));
            Grid.SetColumn(_skillBox, showTac ? 1 : 0);
            Grid.SetColumnSpan(_skillBox, showTac ? 1 : 2);
            _skillBox.Margin = new Thickness(showTac ? 12 : 0, 0, 0, 0);
            var members = St.CorpsMembers().Where(x => x.Growth == g.Id).ToList();
            List<SkillTile> tiles;
            string sub;
            if (o != null)
            {
                int goalSid = St.GoalOf(o)?.Skill ?? -1;
                tiles = g.Skills.Select(x => SkillBoard.ForOfficer(St.S, o, x.skill, x.val, x.skill == goalSid)).ToList();
                PlanKit.FillOfficerPicks(St, o, tiles);
                sub = $"{g.Skills.Count} 种 · {o.Name} 已练成 {tiles.Count(t => t.Tone == 0)} · 培养：" + OfficerDetailPage.TrainSummary(St, o);
            }
            else
            {
                tiles = g.Skills.Select(x =>
                {
                    int n = members.Count(m => StaticData.Progress(m, x.val).ok);
                    return SkillBoard.Plain(St.S, x.skill, x.val, members.Count > 0 ? $"{n} / {members.Count}" : "",
                        members.Count > 0 ? (double)n / members.Count : -1);
                }).ToList();
                PlanKit.FillGrowthPicks(St, g, tiles);
                var marked = members.Where(m => St.Marked.Contains(m.Idx)).ToList();
                var goals = marked.Select(St.GoalOf).Where(x => x != null).ToList();
                sub = $"{g.Skills.Count} 种 · 默认目标：" + (St.GrowthGoal.TryGetValue(g.Id, out var def) ? St.S.SkillName(def) : "无")
                      + (marked.Count > 0 ? $" · 已标记 {marked.Count} 人，有目标 {goals.Count}，已练成 {goals.Count(x => x.Ok)}" : " · 本势力没有已标记的此类型武将");
            }
            _first = tiles.FirstOrDefault(x => x.PickLit) ?? tiles.FirstOrDefault(x => x.Tone != 0) ?? tiles.FirstOrDefault();
            PageKit.ShowTile(_skill, _first);
            Board.Set("专长", sub, tiles);
            Table.SetRows(members.Select(x => Rows.Officer(St, x, x.Idx.ToString(), true)));
        }
    }

    // ============================== 全部专长 ==============================
    public sealed class SkillListPage : PageBase
    {
        readonly Grid _root = Kit.Rows(Kit.Auto, Kit.Star);
        readonly TextBlock _count = PageKit.Count();
        public readonly Table Table;

        readonly StackPanel _bar;
        string _q = "";
        public override FrameworkElement HeadBar => _count;
        public override FrameworkElement Actions => _bar;

        public SkillListPage(IShell shell) : base(shell)
        {
            Table = new Table(new List<Col>
            {
                Rows.C("name", "专长", 132, CellKind.Name, TextAlignment.Left),
                new Col("have", "已练成", 76) { Numeric = true, Tip = "本势力已练成的人数" }, new Col("can", "可培养", 76) { Numeric = true, Tip = "成长类型含此专长、尚未练成的本势力人数" },
                Rows.C("sys", "系统", 76),
                Rows.C("rank", "等级", 72, CellKind.Rank),
                Rows.C("rate", "发动率", 84, num: true),
                Rows.C("eff", "效果", 250, CellKind.Cond, TextAlignment.Left),
                new Col("desc", "说明", 300, CellKind.Muted, TextAlignment.Left) { Fill = true },
            });
            Table.Cols.First(c => c.Key == "rate").SortKey = t => long.TryParse(t.TrimEnd('%'), out var v) ? (object)v : t;
            Table.Cols.First(c => c.Key == "rank").SortKey = t => (object)(long)(4 - RankConv.Tone(t));
            Table.Activated += r => { if (r.Tag is Skill sk) Shell.ShowSkill(sk.Id); };
            PageKit.Follow(_count, Table, "种");
            Table.Status += Shell.Status;
            _bar = PageKit.RefBar(shell, "allskill", q => { _q = q; Render(null); });
            _root.Children.Add(Table.At(1));
        }

        public override FrameworkElement View => _root;
        public override IEnumerable<Table> Tables { get { yield return Table; } }
        public override void FocusMain() => Table.FocusSelectedOrList();

        public override void Render(PageState s)
        {
            var have = new Dictionary<int, int>(); var can = new Dictionary<int, int>();
            foreach (var o in St.CorpsMembers().Where(o => o.InPlay))
                if (St.S.GrowthById.TryGetValue(o.Growth, out var g))
                    foreach (var (sid, val) in g.Skills) { var to = StaticData.Progress(o, val).ok ? have : can; to[sid] = (to.TryGetValue(sid, out int n) ? n : 0) + 1; }
            string N(Dictionary<int, int> d, int id) => (d.TryGetValue(id, out int n) ? n : 0).ToString();
            Table.SetRows(St.S.Skills.Where(k => PageKit.Hit(_q, k.Name, k.Sys, k.EffectCell, k.Desc)).Select(k => new Row { Id = k.Id.ToString(), Tag = k, T = new[] { k.Name, N(have, k.Id), N(can, k.Id), k.Sys, k.Rank, k.Rate, k.EffectCell, k.Desc } }));
        }
    }

    // ============================== 专长详情 ==============================
    public sealed class SkillDetailPage : PageBase
    {
        readonly Grid _root = Kit.Rows(Kit.Auto, Kit.Auto, Kit.Auto);
        readonly PageKit.PageScroll _scroll;
        readonly TextBlock _title = Kit.H1(""), _desc = new TextBlock(), _eff = new TextBlock();
        readonly StackPanel _attrs = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock _gCount = PageKit.Count(), _mCount = PageKit.Count();
        public readonly Table Growths, Members;

        public SkillDetailPage(IShell shell) : base(shell)
        {
            _title.FontFamily = Kit.GameFont; _title.FontSize = 26;
            var head = Kit.Row(16, _title, _attrs);
            head.Margin = new Thickness(0, 0, 0, 10);

            _desc.TextWrapping = TextWrapping.Wrap; _desc.FontSize = 14.5; _desc.Foreground = Kit.B("Fg"); _desc.LineHeight = 23;
            _eff.TextWrapping = TextWrapping.Wrap; _eff.FontSize = 14; _eff.Foreground = Kit.B("CondFg"); _eff.Margin = new Thickness(0, 4, 0, 0);
            var dp = new StackPanel();
            dp.Children.Add(_desc);
            dp.Children.Add(_eff);
            var card = Kit.Card(dp, 14);
            card.Padding = new Thickness(16, 12, 16, 12);
            card.Margin = new Thickness(0, 0, 0, 14);

            Growths = new Table(new List<Col>
            {
                Rows.C("name", "成长类型", 150, CellKind.Name, TextAlignment.Left),
                Rows.C("n", "本势力", 80, num: true),
                new Col("cond", "条件", 130, CellKind.Cond, TextAlignment.Left) { Fill = true },
            }) { EmptyText = "没有成长类型含此专长", FitAll = true };
            Growths.Activated += r => { if (r.Tag is GrowthType g) Shell.ShowGrowthType(g.Id); };
            Growths.Status += Shell.Status;

            Members = new Table(new List<Col>
            {
                Rows.C("name", "武将", 108, CellKind.Name, TextAlignment.Left),
                Rows.C("lead", "统率", 70, CellKind.Stat, num: true), Rows.C("valor", "武勇", 70, CellKind.Stat, num: true),
                Rows.C("intel", "智略", 70, CellKind.Stat, num: true), Rows.C("politics", "政治", 70, CellKind.Stat, num: true),
                Rows.C("growth", "成长类型", 104), Rows.C("tactic", "战法", 88),
                Rows.C("cond", "条件", 96, CellKind.Cond, TextAlignment.Left),
                new Col("prog", "进度", 104, CellKind.Status) { SortKey = t => t.StartsWith("已") ? (object)0L : long.TryParse(new string(t.Where(char.IsDigit).ToArray()), out var v) ? (object)v : t },
                // 条件拆成四维「已有成长点 / 需要」分列（同武将详情专长表）：金 = 尚缺，绿 = 够了，不要求的那维留空
                new Col("n0", "统＋", 62, CellKind.Need) { SortKey = x => (object)SkillBoard.Deficit(x) },
                new Col("n1", "武＋", 62, CellKind.Need) { SortKey = x => (object)SkillBoard.Deficit(x) },
                new Col("n2", "智＋", 62, CellKind.Need) { SortKey = x => (object)SkillBoard.Deficit(x) },
                new Col("n3", "政＋", 62, CellKind.Need) { SortKey = x => (object)SkillBoard.Deficit(x) },
                // 登场 / 势力 / 所属城池 / 命令：和其他武将列表一样
                Rows.Debut(St, 64), Rows.C("corps", "势力", 80, a: TextAlignment.Left),
                new Col("castle", "所属城池", 92, CellKind.Text, TextAlignment.Left) { Fill = true }, Rows.Dest(92),
                Rows.C("action", "命令", 96, CellKind.Action, TextAlignment.Left),
                Rows.C("mark", "标记", 58, CellKind.Mark),
            }) { EmptyText = "当前势力无人可练成此专长", FitAll = true };
            Members.Activated += r => { if (r.Tag is Officer o) Shell.ShowOfficer(o); };
            Members.MarkClicked += r => { if (r.Tag is Officer o) Shell.ToggleMark(o); };
            Members.Status += Shell.Status;

            var left = Kit.Rows(Kit.Auto, Kit.Auto);
            left.Children.Add(PageKit.SubHead("出现于成长类型", _gCount, null).At(0));
            left.Children.Add(Growths.At(1));
            var right = Kit.Rows(Kit.Auto, Kit.Auto);
            right.Children.Add(PageKit.SubHead("当前势力可练成的武将", _mCount, "统＋ 武＋ 智＋ 政＋ = 已有成长点 / 需要（金 = 不足，绿 = 已满足）").At(0));
            right.Children.Add(Members.At(1));
            // 上下排列（宽度比高度珍贵）：先看自己手下谁能练，再看哪些成长类型带这个专长
            var split = Kit.Rows(Kit.Auto, Kit.Auto);
            split.Children.Add(right.At(0));
            split.Children.Add(left.Margin(0, 18, 0, 0).At(1));

            _root.Children.Add(head.At(0));
            _root.Children.Add(card.At(1));
            _root.Children.Add(split.At(2));
            _scroll = new PageKit.PageScroll(_root);
        }

        public override FrameworkElement View => _scroll.Host;
        public override IEnumerable<Table> Tables { get { yield return Growths; yield return Members; } }
        public override void FocusMain() => Members.FocusSelectedOrList();
        public override List<string> Crumbs(PageState s) => new List<string> { St.S.SkillName(s.SkillId ?? -1) };

        public override void Render(PageState s)
        {
            if (s.SkillId == null) return;
            int sid = s.SkillId.Value;
            _scroll.TopIfNew(sid);
            St.S.SkillById.TryGetValue(sid, out var sk);
            _title.Text = St.S.SkillName(sid);
            _attrs.Children.Clear();
            if (sk != null)
            {
                if (sk.Rank.Length > 0) _attrs.Children.Add(PageKit.RankBadge(sk.Rank));
                foreach (var (k, v) in new[] { ("系统", sk.Sys), ("发动率", sk.Rate) })
                    if (v.Length > 0) _attrs.Children.Add(PageKit.KeyVal(k, v));
            }
            _desc.Text = sk?.Desc ?? "";
            _eff.Text = sk == null ? "" : string.Join("\n", new[] { sk.Effect.Length == 0 ? "" : "效果　" + sk.Effect, StaticData.TriggerLine(sk) }.Where(x => x.Length > 0));
            _eff.Visibility = _eff.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

            var corps = St.CorpsMembers();
            var grows = new List<(GrowthType g, int val)>();
            foreach (var g in St.S.GrowthTypes)
                foreach (var e in g.Skills)
                    if (e.skill == sid) { grows.Add((g, e.val)); break; }
            var gv = grows.ToDictionary(x => x.g.Id, x => x.val);
            var members = corps.Where(o => gv.ContainsKey(o.Growth)).ToList();

            _gCount.Text = grows.Count + " 种";
            Growths.SetRows(grows.Select(x => new Row
            {
                Id = "g" + x.g.Id, Tag = x.g,
                T = new[] { x.g.Name, members.Count(o => o.Growth == x.g.Id).ToString(), St.S.ConditionShort(x.val) },
            }));

            int got = 0;
            var rows = new List<Row>();
            foreach (var o in members)
            {
                int val = gv[o.Growth];
                var (ok, pts, _) = StaticData.Progress(o, val);
                if (ok) got++;
                bool m = St.Marked.Contains(o.Idx);
                var t = new[] { o.Name, o.Shown(0).ToString(), o.Shown(1).ToString(), o.Shown(2).ToString(), o.Shown(3).ToString(),
                    o.GrowthName, o.TacticName, St.S.ConditionShort(val), ok ? "已练成" : $"差 {pts} 点", Need(o, val, 0), Need(o, val, 1), Need(o, val, 2), Need(o, val, 3), o.DebutText, o.CorpsLabel, o.CastleText, Rows.DestCell(St, o).text, o.ActionText, m ? Marks.On : Marks.Off };
                var look = new string[t.Length]; look[16] = Rows.DestCell(St, o).look;
                var frac = new double[t.Length];
                var need = StaticData.NeedOf(val);
                if (need != null)
                    for (int k = 0; k < 4; k++) frac[9 + k] = StaticData.Fraction(o, need[k], k);
                rows.Add(new Row { Id = "o" + o.Idx, Tag = o, T = t, K = look, Frac = frac, HasMark = true, Marked = m, G = Rows.Grows(o, t.Length, 1) });
            }
            _mCount.Text = $"{members.Count} 人 · 已练成 {got}";
            if (Members.SortStack.Count == 0) Members.SortStack.Add(("prog", false));
            Members.SetRows(rows);
        }

        /// <summary>第 k 维「已有成长点/需要」；这条件不要求这一维 = 空。</summary>
        static string Need(Officer o, int val, int k)
        {
            var n = StaticData.NeedOf(val);
            return n == null || n[k] == 0 ? "" : o.Grow(k) + "/" + n[k];
        }
    }
}
