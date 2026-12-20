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
        public static List<Col> LineupCols() => new List<Col>
        {
            new Col("name", "武将", 90, CellKind.Name, TextAlignment.Left),
            new Col("stats", "四维", 110),
            new Col("growth", "成长类型", 92),
            new Col("castle", "所在城", 80, CellKind.Text, TextAlignment.Left),
            new Col("status", "状态", 80, CellKind.Status),
        };

        public static string Stats(Officer o) => o.StatsText;

        /// <summary>所在城；正在移动（命令「去 X」）时显示「所在→X」——所属城池要到了才变，调度按目的地判断。</summary>
        public static string Where(Store st, Officer o)
        {
            if (o == null) return "—";
            var c = st.CastleOfOfficer(o);
            var here = c != null ? c.Name : o.CastleText;
            var d = st.DestOf(o);
            return d != null && d != c ? here + "→" + d.Name : here;
        }

        public static Row Lineup(Store st, Officer o, string id, string status) => new Row
        {
            Id = id, Tag = o, T = new[] { o.Name, Stats(o), o.GrowthName, Where(st, o), status ?? "" },
        };

        public static Button Small(string text, Action click, string tip)
        {
            var b = Kit.Btn(text, click, "Btn.Small", tip);
            b.Padding = new Thickness(8, 0, 8, 0);
            b.FontSize = 12.5;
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

        public static Grid Footer(string note, Action save, Action reset)
        {
            var foot = Kit.Cols(Kit.Star, Kit.Auto, Kit.Auto);
            foot.Margin = new Thickness(0, 10, 0, 0);
            foot.Children.Add(Kit.Txt(note, 12.5, "Muted").At(0, 0));
            var bReset = Kit.Btn("重置", reset, null, "放弃未保存的修改，读回上次保存的内容");
            var bSave = Kit.Btn("保存", save, "Btn.Primary", "写入 nobu14viewer_userdata.json（Ctrl+S）");
            bSave.MinWidth = 88; bReset.MinWidth = 76; bReset.Margin = new Thickness(0, 0, 8, 0);
            foot.Children.Add(bReset.At(0, 1));
            foot.Children.Add(bSave.At(0, 2));
            return foot;
        }

        /// <summary>配队列表的状态：部署偏差看「当前 + 候补」（随配队部署的人）；待换 = 目标里还没进当前的人。</summary>
        public static string SquadStatus(Store st, Squad s, Recon r)
        {
            var dep = s.Deployed().ToList();
            int issues = dep.Count(i => r.Planned.TryGetValue(i, out var it) && it.IsIssue);
            if (issues > 0) return $"偏差 {issues}";
            int pending = s.TargetPending().Count;
            if (pending > 0) return $"待换 {pending}";
            if (st.SquadCastle(s) == null) return s.All().Any() ? "未部署" : "空";
            if (dep.Any(i => r.Planned.TryGetValue(i, out var it) && it.Kind == ReconKind.Moving)) return "调动中";
            return "就位";
        }
    }
}
