using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Nobu14Viewer.Core;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Ui.Pages
{
    /// <summary>
    /// 培养：左 成长类型（默认目标 + 达成数）· 右 该类型的专长（双击设为默认目标）+ 成员进度。
    /// 只看本势力已登场、且已标记的武将（培养要有重心，不是谁都练）。
    /// 目标改了立即保存（同标记），不需要点保存。
    /// </summary>
    public sealed class TrainPage : PageBase
    {
        const string All = "all";
        readonly Grid _root = Kit.Cols(Kit.Px(372), Kit.Px(14), Kit.Star);
        public readonly Table Types, Skills, Members;
        readonly TextBlock _typeCount = Kit.Txt("", 13, "Gold"), _title = Kit.Txt("", 19, "Gold", true, true), _summary = Kit.Txt("", 13, "Muted");
        readonly FrameworkElement _skillBox;
        readonly TextBlock _hint;
        string _active = All;

        public TrainPage(IShell shell) : base(shell)
        {
            // ---- 左：成长类型 ----
            var left = Kit.Rows(Kit.Auto, Kit.Star);
            left.Children.Add(PlanKit.Head(Kit.Row(8, Kit.H3("成长类型"), _typeCount), Kit.Txt("只算已标记武将", 12, "Muted")).At(0));
            Types = new Table(new List<Col>
            {
                new Col("name", "成长类型", 110, CellKind.Name, TextAlignment.Left) { Fill = true },
                new Col("n", "人数", 66) { Numeric = true },
                new Col("goal", "默认目标", 90, CellKind.Text, TextAlignment.Left),
                new Col("done", "练成", 76, CellKind.Status),
            }) { DragSelect = true };
            Types.SelectionChanged += r =>
            {
                if (r == null || r.Id == _active) return;
                _active = r.Id;
                RefreshRight();
            };
            Types.Activated += r => { if (r.Tag is GrowthType g) Shell.ShowGrowthType(g.Id); };
            Types.Status += Shell.Status;
            left.Children.Add(Types.At(1));

            // ---- 右：专长 + 成员 ----
            // 这页不整页滚动，高度留给表格：类型名 + 概况 + 操作提示压成一行，不再单列「专长」小标题
            var right = Kit.Rows(Kit.Auto, Kit.Auto, Kit.Auto, Kit.Star);
            _summary.VerticalAlignment = VerticalAlignment.Center;
            _summary.TextTrimming = TextTrimming.CharacterEllipsis;
            _summary.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding("Text") { Source = _summary });
            _title.VerticalAlignment = VerticalAlignment.Center;
            var info = Kit.Cols(Kit.Auto, Kit.Star);
            info.Children.Add(_title.At(0, 0));
            info.Children.Add(_summary.Margin(14, 1, 12, 0).At(0, 1));
            _hint = Kit.Txt("「培养」列或双击专长 = 设为默认目标（再点取消）", 12, "Muted");
            _hint.VerticalAlignment = VerticalAlignment.Center;
            right.Children.Add(PlanKit.Head(info, _hint).At(0));

            var sb = Kit.Rows(Kit.Auto);
            Skills = new Table(new List<Col>
            {
                new Col("name", "专长", 110, CellKind.Name, TextAlignment.Left),
                new Col("cond", "条件", 110, CellKind.Cond, TextAlignment.Left),
                new Col("rank", "等级", 72, CellKind.Rank) { SortKey = t => (object)(long)(4 - RankConv.Tone(t)) },
                new Col("done", "本势力已练成", 120),
                new Col("eff", "效果", 200, CellKind.Cond, TextAlignment.Left),
                new Col("desc", "说明", 220, CellKind.Muted, TextAlignment.Left) { Fill = true },
                new Col("goal", "培养", 104, CellKind.Pick) { Sortable = false, Filterable = false },   // 操作类按钮列统一放最后
            }) { MaxRows = 6 };
            Skills.Activated += r => ToggleDefault(r);
            Skills.PickClicked += r => ToggleDefault(r);
            Skills.EnterPressed += r => { if (r.Tag is Skill s) Shell.ShowSkill(s.Id); };
            Skills.Status += Shell.Status;
            sb.Children.Add(Skills.At(0));
            _skillBox = sb;
            right.Children.Add(sb.At(1));

            right.Children.Add(PlanKit.Head(Kit.H3("武将进度"),
                PlanKit.Small("单独设为所选专长", SetOwn, "所选武将改用上方选中的专长作为目标（覆盖类型默认）"), 16).At(2));
            Members = new Table(new List<Col>
            {
                new Col("name", "武将", 96, CellKind.Name, TextAlignment.Left),
                new Col("tactic", "战法", 88),
                // 四维换成目标专长的「已有成长点 / 需要」（同专长详情）：金 = 还差，绿 = 够了，目标不要求的那维留空。
                // 培养页关心的是差在哪一维；原四维在武将列表 / 详情里看。
                new Col("n0", "统＋", 62, CellKind.Need) { SortKey = x => (object)SkillBoard.Deficit(x) },
                new Col("n1", "武＋", 62, CellKind.Need) { SortKey = x => (object)SkillBoard.Deficit(x) },
                new Col("n2", "智＋", 62, CellKind.Need) { SortKey = x => (object)SkillBoard.Deficit(x) },
                new Col("n3", "政＋", 62, CellKind.Need) { SortKey = x => (object)SkillBoard.Deficit(x) },
                new Col("goal", "目标专长", 96, CellKind.Text, TextAlignment.Left),
                new Col("src", "来源", 68, CellKind.Muted),
                // 「进度」列去掉：差几点看四维列、练成没有看分段；练不了的（类型里没有这个专长）写在还差经验里
                new Col("exp", "还差经验", 96) { Numeric = true },
                new Col("castle", "所在城", 92, CellKind.Text, TextAlignment.Left),
                new Col("plan", "配队 / 部署", 132, CellKind.Muted, TextAlignment.Left) { Fill = true },
                new Col("action", "当前命令", 120, CellKind.Action, TextAlignment.Left),
                new Col("op", "操作", 96, CellKind.Pick) { Sortable = false, Filterable = false },   // 不培养 / 恢复默认
            }) { EmptyText = "左边选一个成长类型，再在上方双击专长设默认目标\n（只有已标记的武将参与培养）" };
            Members.Activated += r => { if (r.Tag is Officer o) Shell.ShowOfficer(o); };
            Members.EnterPressed += r => { if (r.Tag is Officer o) Shell.ShowOfficer(o); };
            Members.Status += Shell.Status;
            Members.PickClicked += r =>
            {
                if (!(r.Tag is Officer o)) return;
                bool own = St.OfficerGoal.ContainsKey(o.Idx);
                St.SetOfficerGoal(o.Idx, own ? (int?)null : Store.NoGoal);
                Done(o, own ? $"{o.Name} 恢复用类型默认目标" : $"{o.Name} 设为不培养");
            };
            right.Children.Add(Members.At(3));

            _root.Children.Add(left.At(0, 0));
            _root.Children.Add(right.At(0, 2));
        }

        public override FrameworkElement View => _root;
        public override string Hint => "「培养」列 = 设类型默认目标 · 统＋武＋智＋政＋ = 目标专长已有 / 需要的成长点 · 选武将 + 选专长 →「单独设为所选专长」·「操作」= 不培养 / 恢复默认";
        public override IEnumerable<Table> Tables { get { yield return Types; yield return Skills; yield return Members; } }
        public override void FocusMain() => Types.FocusSelectedOrList();

        public override void Render(PageState s) => RefreshAll();

        List<Officer> Mine() => St.CorpsMembers().Where(o => o.DebutText == "是" && St.Marked.Contains(o.Idx)).ToList();

        public void RefreshAll()
        {
            var mine = Mine();
            var groups = mine.GroupBy(o => o.Growth).ToDictionary(g => g.Key, g => g.ToList());
            var rows = new List<Row>();
            var goals = mine.Select(St.GoalOf).Where(g => g != null).ToList();
            rows.Add(new Row { Id = All, T = new[] { "★ 全部目标", goals.Count.ToString(), "", goals.Count == 0 ? "" : $"{goals.Count(g => g.Ok)}/{goals.Count}" } });
            foreach (var gt in St.S.GrowthTypes.Where(g => groups.ContainsKey(g.Id)).OrderByDescending(g => groups[g.Id].Count))
            {
                var gs = groups[gt.Id].Select(St.GoalOf).Where(x => x != null).ToList();
                rows.Add(new Row
                {
                    Id = "g" + gt.Id, Tag = gt,
                    T = new[] { gt.Name, groups[gt.Id].Count.ToString(), St.GrowthGoal.TryGetValue(gt.Id, out var sid) ? St.S.SkillName(sid) : "",
                                gs.Count == 0 ? "" : $"{gs.Count(x => x.Ok)}/{gs.Count}" },
                });
            }
            Types.SetRows(rows);
            if (!rows.Any(r => r.Id == _active)) _active = All;
            Types.Select(_active);
            _typeCount.Text = (rows.Count - 1) + " 种";
            RefreshRight();
        }

        GrowthType ActiveType => _active.StartsWith("g") && int.TryParse(_active.Substring(1), out int id) && St.S.GrowthById.TryGetValue(id, out var g) ? g : null;

        void RefreshRight()
        {
            var gt = ActiveType;
            var mine = Mine();
            var members = gt == null ? mine.Where(o => St.GoalOf(o) != null).ToList() : mine.Where(o => o.Growth == gt.Id).ToList();
            _skillBox.Visibility = _hint.Visibility = gt == null ? Visibility.Collapsed : Visibility.Visible;
            if (gt != null)
            {
                St.GrowthGoal.TryGetValue(gt.Id, out int def);
                var inType = mine.Where(o => o.Growth == gt.Id).ToList();
                Skills.SetRows(gt.Skills.Select(x => new Row
                {
                    Id = "s" + x.skill, Tag = St.S.SkillById.TryGetValue(x.skill, out var sk) ? sk : null,
                    T = new[] { St.S.SkillName(x.skill), St.S.ConditionShort(x.val), sk?.Rank ?? "",
                                $"{inType.Count(o => StaticData.Progress(o, x.val).ok)} / {inType.Count}",
                                sk?.EffectCell ?? "", sk?.Desc ?? "", St.GrowthGoal.ContainsKey(gt.Id) && def == x.skill ? "◎ 默认目标" : "设为默认" },
                    Role = St.GrowthGoal.ContainsKey(gt.Id) && def == x.skill ? "pick-on" : null,
                }));
                _title.Text = gt.Name;
                _summary.Text = St.GrowthGoal.ContainsKey(gt.Id) ? $"默认目标：{St.S.SkillName(def)}（{St.S.ConditionOf(St.CondIn(gt.Id, def))}）" : "还没有默认目标：在下方专长表双击一个";
            }
            else
            {
                _title.Text = "全部有目标的武将";
                _summary.Text = "按还差的经验从少到多排；已练成的可以调去当副将 / 换进目标阵容";
            }

            var withGoal = members.Select(o => (o, g: St.GoalOf(o))).ToList();
            var training = withGoal.Where(x => x.g != null && !x.g.Ok).OrderBy(x => x.g.Reachable ? x.g.Exp : int.MaxValue).ToList();
            var done = withGoal.Where(x => x.g != null && x.g.Ok).ToList();
            var none = withGoal.Where(x => x.g == null).ToList();
            var rows = new List<Row>();
            void Sec(string id, string title, List<(Officer o, Goal g)> list)
            {
                if (list.Count == 0) return;
                rows.Add(Row.Sec(id, $"{title}（{list.Count}）"));
                rows.AddRange(list.Select(x => MemberRow(x.o, x.g)));
            }
            Sec("ht", "还在练", training);
            Sec("hd", "已练成　·　可以调动 / 换上", done);
            Sec("hn", "没有目标", none);
            Members.SetRows(rows);
            int n = withGoal.Count(x => x.g != null);
            if (gt != null) _summary.Text += $"　·　{members.Count} 人，有目标 {n}，已练成 {done.Count}";
        }

        Row MemberRow(Officer o, Goal g)
        {
            bool off = St.OfficerGoal.TryGetValue(o.Idx, out var v) && v == Store.NoGoal;
            var t = new[]
            {
                o.Name, o.TacticName, Need(o, g, 0), Need(o, g, 1), Need(o, g, 2), Need(o, g, 3),
                g == null ? (off ? "不培养" : "—") : St.S.SkillName(g.Skill), g == null ? (off ? "单独" : "") : g.Own ? "单独" : "类型",
                g == null || g.Ok ? "" : !g.Reachable ? g.StateText : g.Exp.ToString(),
                PlanKit.Where(St, o), St.PlanText(o), o.ActionText,
                St.OfficerGoal.ContainsKey(o.Idx) ? "恢复默认" : "不培养",
            };
            var frac = new double[t.Length];
            var need = g != null && g.Reachable ? StaticData.NeedOf(g.Cond) : null;
            if (need != null)
                for (int k = 0; k < 4; k++) frac[2 + k] = StaticData.Fraction(o, need[k], k);
            return new Row { Id = "o" + o.Idx, Tag = o, T = t, Frac = frac,
                ProgTip = St.OfficerGoal.ContainsKey(o.Idx) ? "去掉单独设置，恢复用成长类型默认目标" : "这名武将不培养（类型默认不再算他）" };
        }

        /// <summary>目标专长在第 k 维的「已有成长点/需要」；没目标 / 不要求这一维 = 空。</summary>
        static string Need(Officer o, Goal g, int k)
        {
            var n = g != null && g.Reachable ? StaticData.NeedOf(g.Cond) : null;
            return n == null || n[k] == 0 ? "" : o.Grow(k) + "/" + n[k];
        }

        void ToggleDefault(Row r)
        {
            var gt = ActiveType;
            if (gt == null || !(r.Tag is Skill sk)) return;
            bool same = St.GrowthGoal.TryGetValue(gt.Id, out var cur) && cur == sk.Id;
            St.SetGrowthGoal(gt.Id, same ? (int?)null : sk.Id);
            Shell.PlanChanged();
            RefreshAll();
            Shell.Status(same ? $"已取消 {gt.Name} 的默认目标" : $"{gt.Name} 的默认目标 → {sk.Name}（已保存）");
        }

        void SetOwn()
        {
            if (!(Members.Selected?.Tag is Officer o)) { Shell.Status("先在下方选中一名武将"); return; }
            if (!(Skills.Selected?.Tag is Skill sk) || ActiveType == null) { Shell.Status("先在左边选成长类型，再在上方专长表选中一个专长"); return; }
            if (St.CondIn(o.Growth, sk.Id) < 0) { Shell.Status($"{o.Name} 的成长类型没有「{sk.Name}」"); return; }
            St.SetOfficerGoal(o.Idx, sk.Id);
            Done(o, $"{o.Name} 的目标 → {sk.Name}（单独设置，已保存）");
        }

        void Done(Officer o, string msg)
        {
            Shell.PlanChanged();
            RefreshAll();
            Members.Reveal("o" + o.Idx);
            Shell.Status(msg);
        }
    }
}
