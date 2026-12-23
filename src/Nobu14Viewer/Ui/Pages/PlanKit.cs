using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Nobu14Viewer.Core;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Ui.Pages
{
    static class PlanKit
    {
        /// <summary>所在城；正在移动（命令「去 X」）时显示「所在→X」——所属城池要到了才变，待办按目的地判断。</summary>
        public static string Where(Store st, Officer o)
        {
            if (o == null) return "—";
            var c = st.CastleOfOfficer(o);
            var here = c != null ? c.Name : o.CastleText;
            var d = st.DestOf(o);
            return d != null && d != c ? here + "→" + d.Name : here;
        }

        /// <summary>
        /// 部署 / 调动明细的短说明：状态 / 计划城 / 所在 / 命令几列已经说清的不再重复（「从 A 调到 B」「正在前往」「当前命令」之类）；
        /// 只留表格里看不出来的：计划在别的城、会离开计划城、冲突和不可用的原因。完整说明仍在 ReconItem.Note。
        /// </summary>
        /// <summary>窄列里写的原因，几个字说完：「属松平家」「1554 年元服」「→ 津山城」（计划在别的城）。写得开的地方（调动明细）用 ShortNote。</summary>
        public static string TinyNote(ReconItem it, string here = "本城")
        {
            if (it?.Kind == ReconKind.Extra && it.Squad == null && !it.Note.Contains("计划在")) return "";
            if (it?.Kind == ReconKind.Missing && it.O is Officer o) { if (o.Status == OfficerStatus.Unborn || o.Status == OfficerStatus.Child) return o.DebutText + " 年元服"; if (it.Note.StartsWith("现属 ")) return "属" + it.Note.Substring(3); }
            var s = ShortNote(it, here); return s.StartsWith("计划在 ") ? Rows.Arrow + s.Substring(4) : s;
        }
        public static string ShortNote(ReconItem it, string here = "本城")
        {
            if (it == null) return "";
            switch (it.Kind)
            {
                case ReconKind.Ok:
                case ReconKind.Moving: return "";
                case ReconKind.Off: return "";
                case ReconKind.Away: return it.RoadText + (it.Actual != null && it.Plan != null && it.Actual.Idx == it.Plan.Idx ? "，会离开" + here : "");
                case ReconKind.Extra:
                    int k = it.Note.IndexOf("计划在", StringComparison.Ordinal);
                    return k >= 0 ? it.Note.Substring(k) : "";
                default: return it.Note;   // 冲突 / 不可用：原因要写全
            }
        }

        // ---------------- 培养（武将详情 / 成长类型详情的专长表「培养」列） ----------------

        /// <summary>
        /// 武将的专长表：给每行填「培养」按钮。
        /// 是目标：单独设的 = 「◎ 目标」，沿用类型默认的 = 「◎ 类型默认」（都亮）；其它行 = 「设为目标」。
        /// </summary>
        public static void FillOfficerPicks(Store st, Officer o, IEnumerable<SkillTile> tiles)
        {
            var g = st.GoalOf(o);
            bool marked = st.Marked.Contains(o.Idx);
            foreach (var t in tiles)
            {
                bool lit = g != null && g.Skill == t.Sid;
                t.PickLit = lit;
                t.Pick = !lit ? "设为目标" : g.Own ? "◎ 目标" : "◎ 类型默认";
                t.PickTip = !lit ? "把「" + t.Name + "」设为 " + o.Name + " 的培养目标（单独设置，立即保存）" + (marked ? "" : "\n尚未标记，将一并标记（只有已标记的武将参与培养）")
                          : g.Own ? "再次点击 = 清除单独设置，恢复成长类型默认" + (st.GrowthGoal.ContainsKey(o.Growth) ? "（" + st.S.SkillName(st.GrowthGoal[o.Growth]) + "）" : "（类型无默认 → 无目标）")
                          : "成长类型的默认目标\n再次点击 = 不培养该武将（不再套用类型默认）";
            }
        }

        /// <summary>点武将专长表的「培养」按钮。返回状态栏文字。</summary>
        public static string PickForOfficer(IShell shell, Officer o, SkillTile t)
        {
            var st = shell.Store;
            var g = st.GoalOf(o);
            string msg;
            if (g != null && g.Skill == t.Sid)
            {
                if (g.Own)
                {
                    st.SetOfficerGoal(o.Idx, null);
                    var d = st.GoalOf(o);
                    msg = d != null ? $"{o.Name} 恢复用类型默认目标：{st.S.SkillName(d.Skill)}" : $"{o.Name} 已清除单独目标（类型无默认，当前没有目标）";
                }
                else
                {
                    st.SetOfficerGoal(o.Idx, Store.NoGoal);
                    msg = $"{o.Name} 设为不培养";
                }
            }
            else
            {
                st.SetOfficerGoal(o.Idx, t.Sid);
                msg = $"{o.Name} 的培养目标 → {t.Name}（单独设置，已保存）";
                if (!st.Marked.Contains(o.Idx)) { shell.ToggleMark(o); msg += "，并已标记"; }
            }
            shell.MarksChanged();
            shell.PlanChanged();
            return msg;
        }

        /// <summary>成长类型的专长表（没有具体武将）：「◎ 默认目标」（亮）/「设为默认」。</summary>
        public static void FillGrowthPicks(Store st, GrowthType gt, IEnumerable<SkillTile> tiles)
        {
            bool has = st.GrowthGoal.TryGetValue(gt.Id, out var def);
            foreach (var t in tiles)
            {
                bool lit = has && def == t.Sid;
                t.PickLit = lit;
                t.Pick = lit ? "◎ 默认目标" : "设为默认";
                t.PickTip = lit ? "再次点击 = 取消此成长类型的默认目标" : "设为「" + gt.Name + "」所有已标记武将的默认培养目标（单独设过的人不受影响，立即保存）";
            }
        }

        public static string PickForGrowth(IShell shell, GrowthType gt, SkillTile t)
        {
            var st = shell.Store;
            bool same = st.GrowthGoal.TryGetValue(gt.Id, out var cur) && cur == t.Sid;
            st.SetGrowthGoal(gt.Id, same ? (int?)null : t.Sid);
            shell.MarksChanged();
            shell.PlanChanged();
            return same ? $"已取消 {gt.Name} 的默认目标" : $"{gt.Name} 的默认目标 → {t.Name}（已保存）";
        }

        public static Button Small(string text, Action click, string tip)
        {
            var b = Kit.Btn(text, click, "Btn.Small", tip);
            b.Padding = new Thickness(8, 0, 8, 0);
            b.FontSize = 13;
            return b;
        }

        public static void Look(Button b, bool on)
        {
            b.Background = on ? Kit.B("HeadA") : Kit.B("Bg3");
            b.Foreground = on ? Kit.B("Gold") : Kit.B("Muted");
            b.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }

        public static Grid Head(UIElement left, UIElement right, double top = 0)
        {
            var g = Kit.Cols(Kit.Star, Kit.Auto);
            g.Children.Add(left.At(0, 0));
            if (right != null) g.Children.Add(right.At(0, 1));
            g.Margin = new Thickness(0, top, 0, 8);
            g.MinHeight = 30;
            return g;
        }

        /// <summary>配队列表的状态：部署偏差看「当前 + 候补」（随配队部署的人）；待换 = 目标里还没进当前的人。</summary>
        public static string SquadStatus(Store st, Squad s, Recon r)
        {
            var dep = s.Deployed().ToList();
            int issues = dep.Count(i => r.Planned.TryGetValue(i, out var it) && it.IsIssue);
            if (issues > 0) return $"缺 {issues} 人";
            int pending = s.TargetPending().Count;
            if (pending > 0) return $"待换 {pending}";
            if (st.SquadCastle(s) == null) return s.All().Any() ? "未部署" : "空";
            if (dep.Any(i => r.Planned.TryGetValue(i, out var it) && it.Kind == ReconKind.Moving)) return "调动中";
            return "到位";
        }
    }
}
