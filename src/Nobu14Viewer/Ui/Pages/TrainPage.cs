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
        readonly FrameworkElement _skillBox; readonly Button _own;
        string _active = All;

        public TrainPage(IShell shell) : base(shell)
        {
            // ---- 左：成长类型 ----
            var left = Kit.Rows(Kit.Auto, Kit.Star);
            Types = new Table(new List<Col>
            {
                new Col("name", "成长类型", 110, CellKind.Name, TextAlignment.Left) { Fill = true },
                new Col("n", "已标记", 66) { Numeric = true, Tip = "只有已标记的武将参与培养" },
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
            // 高度全给表格：类型、默认目标、练成几人左边都写着，这里不再重复
            var right = Kit.Rows(Kit.Auto, Kit.Auto, Kit.Auto, Kit.Star);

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
            // 选中下面一个武将 + 这里一个专长 → 只给他单独设；放在「说明」表头的空白处
            _own = PlanKit.Small("所选武将单独练这个", SetOwn, "所选武将改用这里选中的专长作为目标（覆盖类型默认）"); _own.Height = 26; Skills.HeadTools(_own); ((FrameworkElement)_own.Parent).Margin = new Thickness(0, 1, 112, 0);
            sb.Children.Add(Skills.At(0)); sb.Margin = new Thickness(0, 0, 0, 12);
            _skillBox = sb;
            right.Children.Add(sb.At(1));

            Members = new Table(new List<Col>
            {
                new Col("name", "武将", 110, CellKind.Name, TextAlignment.Left),
                new Col("tactic", "战法", 88),
                // 四维换成目标专长的「已有成长点 / 需要」（同专长详情）：金 = 尚缺，绿 = 够了，目标不要求的那维留空。
                // 培养页关心的是差在哪一维；原四维在武将列表 / 详情里看。
                new Col("n0", "统＋", 62, CellKind.Need) { SortKey = x => (object)SkillBoard.Deficit(x) },
                new Col("n1", "武＋", 62, CellKind.Need) { SortKey = x => (object)SkillBoard.Deficit(x) },
                new Col("n2", "智＋", 62, CellKind.Need) { SortKey = x => (object)SkillBoard.Deficit(x) },
                new Col("n3", "政＋", 62, CellKind.Need) { SortKey = x => (object)SkillBoard.Deficit(x) },
                new Col("goal", "目标专长", 96, CellKind.Text, TextAlignment.Left),
                new Col("src", "来源", 68, CellKind.Muted) { Shed = 2 },
                // 「进度」列去掉：差几点看四维列、练成没有看分段；练不了的（类型里没有这个专长）写在尚缺经验里
                new Col("exp", "尚缺经验", 96) { Numeric = true },
                new Col("castle", "所属城", 96, CellKind.Text, TextAlignment.Left) { Shed = 3 }, Rows.Plan(132),
                new Col("action", "命令", 116, CellKind.Action, TextAlignment.Left) { Shed = 1 },
                new Col("op", "操作", 96, CellKind.Pick) { Sortable = false, Filterable = false },   // 不培养 / 恢复默认
            }) { EmptyText = "在左侧选择成长类型，再在上方双击专长设定默认目标\n（只有已标记的武将参与培养）" };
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
        public override IEnumerable<Table> Tables { get { yield return Types; yield return Skills; yield return Members; } }
        public override void FocusMain() => Types.FocusSelectedOrList();

        public override void Render(PageState s) => RefreshAll();

        List<Officer> Mine() => St.CorpsMembers().Where(o => o.InPlay && St.Marked.Contains(o.Idx)).ToList();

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
            RefreshRight();
        }

        GrowthType ActiveType => _active.StartsWith("g") && int.TryParse(_active.Substring(1), out int id) && St.S.GrowthById.TryGetValue(id, out var g) ? g : null;

        void RefreshRight()
        {
            var gt = ActiveType;
            var mine = Mine();
            var members = gt == null ? mine.Where(o => St.GoalOf(o) != null).ToList() : mine.Where(o => o.Growth == gt.Id).ToList();
            _skillBox.Visibility = gt == null ? Visibility.Collapsed : Visibility.Visible;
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
            Sec("ht", "培养中", training);
            Sec("hd", "已练成　·　可调动 / 编入当前", done);
            Sec("hn", "没有目标", none);
            Members.SetRows(rows);
        }

        Row MemberRow(Officer o, Goal g)
        {
            bool off = St.OfficerGoal.TryGetValue(o.Idx, out var v) && v == Store.NoGoal;
            var t = new[]
            {
                o.Name, o.TacticName, Need(o, g, 0), Need(o, g, 1), Need(o, g, 2), Need(o, g, 3),
                g == null ? (off ? "不培养" : "—") : St.S.SkillName(g.Skill), g == null ? (off ? "单独" : "") : g.Own ? "单独" : "类型",
                g == null || g.Ok ? "" : !g.Reachable ? g.StateText : g.Exp.ToString(),
                o.CastleText, Rows.PlanCell(St, o), o.ActionText,
                St.OfficerGoal.ContainsKey(o.Idx) ? "恢复默认" : "不培养",
            };
            var frac = new double[t.Length];
            var need = g != null && g.Reachable ? StaticData.NeedOf(g.Cond) : null;
            if (need != null)
                for (int k = 0; k < 4; k++) frac[2 + k] = StaticData.Fraction(o, need[k], k);
            return new Row { Id = "o" + o.Idx, Tag = o, T = t, Frac = frac,
                ProgTip = St.OfficerGoal.ContainsKey(o.Idx) ? "清除单独设置，恢复成长类型默认目标" : "不培养该武将（不再套用类型默认）" };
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
            if (!(Members.Selected?.Tag is Officer o)) { Shell.Status("请先在下方选中一名武将"); return; }
            if (!(Skills.Selected?.Tag is Skill sk) || ActiveType == null) { Shell.Status("请先在左侧选择成长类型，再在上方专长表选中一个专长"); return; }
            if (St.CondIn(o.Growth, sk.Id) < 0) { Shell.Status($"{o.Name} 的成长类型不含「{sk.Name}」"); return; }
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
