using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Ui
{
    /// <summary>专长表的一行内容。</summary>
    public sealed class SkillTile
    {
        public int Sid;
        public string Name = "", Cond = "", Rank = "";
        /// <summary>进度文字（「已练成」「差 7 点」）或统计（「10 / 35」）。</summary>
        public string State = "";
        /// <summary>进度 0..1；小于 0 = 不适用。</summary>
        public double Frac = -1;
        /// <summary>0 = 已达成，1 = 进行中，2 = 中性。</summary>
        public int Tone = 2;
        public bool Goal;
        public string Tip;
        /// <summary>统·武·智·政各要多少成长点（0 = 不要求）/ 已有多少；没有武将时 Have = null。</summary>
        public int[] Need, Have;
        /// <summary>统·武·智·政四格按经验算的进度 0..1（未满 100 经验也计小数）；没有武将时 null。</summary>
        public double[] StatFrac;
        public int Points, Exp;
        public string Sys = "", Rate = "", Effect = "", Desc = "";
        /// <summary>「培养」列按钮的文字（「设为目标」「◎ 目标」…）；PickLit = 亮（就是现在的目标）。</summary>
        public string Pick = "", PickTip;
        public bool PickLit;
    }

    /// <summary>
    /// 专长表（武将详情 / 成长类型详情）：一行一个专长，条件拆成统 / 武 / 智 / 政四格「已有/需要 + 进度条」，
    /// 一眼看出差在哪一维；效果、说明直接成列，不用悬停也能看。悬停一行 → Hover，双击 / 回车 → Open(专长 id)。
    /// 有武将（ForOfficer）和没有武将（Plain：显示本势力练成人数）两种列，按 Set 进来的内容自动切换。
    /// </summary>
    public sealed class SkillBoard : StackPanel
    {
        /// <summary>信息条该显示哪个专长：悬停的行，鼠标不在表上时是选中的行；null = 回到提示。</summary>
        public event Action<SkillTile> Hover;
        public event Action<int> Open;
        /// <summary>点「培养」列按钮：设 / 取消培养目标（武将详情 = 武将目标，成长类型详情 = 类型默认）。</summary>
        public event Action<SkillTile> Pick;

        readonly TextBlock _title = Kit.Txt("", 15, "Fg", true);
        readonly TextBlock _sub = Kit.Txt("", 13.5, "Muted");
        readonly TextBlock _right = Kit.Txt("", 12, "Dim");
        readonly ContentControl _host = new ContentControl();
        Table _officer, _plain;
        public static readonly string[] StatNames = { "统率", "武勇", "智略", "政治" };

        public SkillBoard()
        {
            var head = Kit.Cols(Kit.Auto, Kit.Star, Kit.Auto);
            head.Margin = new Thickness(2, 0, 0, 8);
            _sub.Margin = new Thickness(10, 1, 0, 0);
            _sub.VerticalAlignment = VerticalAlignment.Center;
            _right.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(_title.At(0, 0));
            head.Children.Add(_sub.At(0, 1));
            head.Children.Add(_right.At(0, 2));
            Children.Add(head);
            Children.Add(_host);
        }


        /// <summary>等同点某行的「培养」按钮（自测用）。</summary>
        public void Press(SkillTile t) => Pick?.Invoke(t);

        /// <summary>当前显示的那张表（自测用）。</summary>
        public Table Table => _host.Content as Table;
        public int Count => Table?.Rows.Count ?? 0;

        internal static long Deficit(string t)
        {
            if (string.IsNullOrEmpty(t)) return -1;
            var p = t.Split('/');
            return p.Length == 2 && int.TryParse(p[0], out var a) && int.TryParse(p[1], out var b) ? Math.Max(0, b - a) : -1;
        }

        static long Pts(string t) => t != null && t.StartsWith("差 ") && int.TryParse(t.Substring(2).Replace(" 点", ""), out var n) ? n : 0;

        Table Make(bool officer)
        {
            var cols = new List<Col>
            {
                new Col("name", "专长", 128, CellKind.Name, TextAlignment.Left),
                new Col("rank", "等级", 56, CellKind.Rank) { SortKey = x => (object)(long)(4 - RankConv.Tone(x)) },
                new Col("cond", "条件", 96, CellKind.Cond, TextAlignment.Left),
            };
            if (officer)
            {
                cols.Add(new Col("state", "进度", 96, CellKind.Status) { SortKey = x => (object)Pts(x) });
                for (int k = 0; k < 4; k++)
                    cols.Add(new Col("n" + k, StatNames[k], 72, CellKind.Need) { SortKey = x => (object)Deficit(x) });
                cols.Add(new Col("exp", "差经验", 76, CellKind.Muted, TextAlignment.Right) { Numeric = true });
            }
            else cols.Add(new Col("done", "本势力练成", 100) { SortKey = x => (object)(long)(int.TryParse((x ?? "").Split('/')[0].Trim(), out var n) ? n : -1) });
            cols.Add(new Col("sys", "系统", 64));
            cols.Add(new Col("rate", "发动率", 70, CellKind.Text) { SortKey = x => (object)(long)(int.TryParse((x ?? "").TrimEnd('%'), out var n) ? n : -1) });
            cols.Add(new Col("eff", "效果", 290, CellKind.Cond, TextAlignment.Left));
            cols.Add(new Col("desc", "说明", 240, CellKind.Muted, TextAlignment.Left) { Fill = true });
            cols.Add(new Col("pick", "培养", 92, CellKind.Pick) { Sortable = false, Filterable = false });   // 操作类按钮列统一放最后
            var t = new Table(cols) { FitAll = true, EmptyText = "这个成长类型没有专长" };
            // 悬停看哪行就说明哪行；鼠标离开表格回到选中的那行（没选中才回到提示）。
            // 换选中（点击或键盘）时先显示选中的那行，鼠标再一动又回到悬停行（不看真实鼠标在哪，避免时好时坏）
            t.Hover += r => Hover?.Invoke((r ?? t.List.SelectedItem as Row)?.Tag as SkillTile);
            t.SelectionChanged += r => Hover?.Invoke(r?.Tag as SkillTile);
            t.Activated += r => { if (r.Tag is SkillTile x) Open?.Invoke(x.Sid); };
            t.EnterPressed += r => { if (r.Tag is SkillTile x) Open?.Invoke(x.Sid); };
            t.PickClicked += r => { if (r.Tag is SkillTile x) Pick?.Invoke(x); };
            return t;
        }

        public void Set(string title, string sub, IEnumerable<SkillTile> tiles)
        {
            _title.Text = title;
            _sub.Text = sub ?? "";
            var list = tiles.ToList();
            bool officer = list.Count == 0 || list[0].Have != null;
            var t = officer ? (_officer ?? (_officer = Make(true))) : (_plain ?? (_plain = Make(false)));
            if (!ReferenceEquals(_host.Content, t)) _host.Content = t;
            _right.Text = officer ? "统 / 武 / 智 / 政 = 已有 / 需要的成长点 · 点表头排序 · 双击 → 专长详情"
                                  : "本势力练成 = 已练成人数 / 该类型人数 · 点表头排序 · 双击 → 专长详情";
            t.SetRows(list.Select((x, i) =>
            {
                var row = new Row
                {
                    Id = x.Sid + ":" + i, Tag = x, Role = x.PickLit ? "pick-on" : null, ProgTip = x.PickTip,
                    T = officer
                        ? new[] { (x.Goal ? "◎ " : "") + x.Name, x.Rank, x.Cond, x.State,
                                  Cell(x, 0), Cell(x, 1), Cell(x, 2), Cell(x, 3), x.Exp > 0 ? x.Exp.ToString("N0") : "",
                                  x.Sys, x.Rate, x.Effect, x.Desc, x.Pick }
                        : new[] { x.Name, x.Rank, x.Cond, x.State, x.Sys, x.Rate, x.Effect, x.Desc, x.Pick },
                };
                if (officer && x.StatFrac != null)
                {
                    row.Frac = new double[row.T.Length];
                    for (int k = 0; k < 4; k++) row.Frac[4 + k] = x.StatFrac[k];
                }
                return row;
            }));
        }


        static string Cell(SkillTile x, int k) => x.Need == null || x.Need[k] == 0 ? "" : x.Have[k] + "/" + x.Need[k];

        // ---------------- 常用构造 ----------------
        /// <summary>某武将在这条专长上的进度。</summary>
        public static SkillTile ForOfficer(StaticData s, Officer o, int sid, int val, bool goal)
        {
            var (ok, pts, exp) = StaticData.Progress(o, val);
            var need = StaticData.NeedOf(val);
            double frac = need == null ? -1 : ok ? 1 : StaticData.Fraction(o, val);
            s.SkillById.TryGetValue(sid, out var sk);
            var t = Base(s, sk, sid, val);
            t.Need = need; t.Have = Enumerable.Range(0, 4).Select(o.Grow).ToArray();
            t.StatFrac = need == null ? null : Enumerable.Range(0, 4).Select(k => StaticData.Fraction(o, need[k], k)).ToArray();
            t.Points = pts; t.Exp = ok ? 0 : exp;
            t.State = need == null ? "" : ok ? "已练成" : $"差 {pts} 点";
            t.Frac = frac; t.Tone = ok ? 0 : 1; t.Goal = goal;
            string detail = need == null ? null : ok ? "已练成" : $"还差 {pts} 点（{exp:N0} 经验）：" + string.Join("、",
                Enumerable.Range(0, 4).Where(k => need[k] > o.Grow(k)).Select(k => $"{StatNames[k]} {o.Grow(k)}/{need[k]}"));
            t.Tip = Tip(sk, detail);
            return t;
        }

        /// <summary>不针对某个武将：显示条件 + 一段统计（如「10 / 35」）。</summary>
        public static SkillTile Plain(StaticData s, int sid, int val, string state, double frac)
        {
            s.SkillById.TryGetValue(sid, out var sk);
            var t = Base(s, sk, sid, val);
            t.State = state ?? ""; t.Frac = frac; t.Tone = frac >= 1 ? 0 : frac >= 0 ? 1 : 2;
            t.Tip = Tip(sk, null);
            return t;
        }

        static SkillTile Base(StaticData s, Skill sk, int sid, int val) => new SkillTile
        {
            Sid = sid, Name = s.SkillName(sid), Cond = s.ConditionShort(val), Rank = sk?.Rank ?? "",
            Sys = sk?.Sys ?? "", Rate = sk?.Rate ?? "", Effect = sk?.EffectCell ?? "", Desc = sk?.Desc ?? "",
        };

        /// <summary>专长说明一段话：描述 + 「系统 · 等级 · 发动率 · 效果」。</summary>
        public static string Describe(Skill sk)
        {
            if (sk == null) return "";
            var attrs = new List<string>();
            if (sk.Sys.Length > 0) attrs.Add("系统 " + sk.Sys);
            if (sk.Rank.Length > 0) attrs.Add("等级 " + sk.Rank);
            if (sk.Rate.Length > 0) attrs.Add("发动率 " + sk.Rate);
            if (sk.Effect.Length > 0) attrs.Add(sk.Effect);
            var trig = StaticData.TriggerLine(sk);
            return sk.Desc + (attrs.Count > 0 ? "\n" + string.Join("　·　", attrs) : "") + (trig.Length > 0 ? "\n" + trig : "");
        }

        static string Tip(Skill sk, string extra)
        {
            if (sk == null) return extra;
            return Describe(sk) + (extra != null ? "\n" + extra : "");
        }
    }
}
