using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Nobu14Viewer.Core;
using Nobu14Viewer.Data;
using Nobu14Viewer.Ui.Pages;

namespace Nobu14Viewer.Ui
{
    /// <summary>
    /// 互联：界面上写着的人名、城名、配队名点了就到它自己那一页，悬停变金色。所有页面都用这一份，去哪、长什么样只在这里定：
    /// 武将 → 武将详情；城（人现在在哪）→ 城池详情；城（计划去哪）→ 部署页选中这座城；配队 → 配队页选中这一队；战法 → 战法页。
    /// 表格里的格子用 Col.Link（RowView 画，规则相同）。要改动计划的「加入 / 移出 / 部署」在 Acts。
    /// </summary>
    public static class Links
    {
        /// <summary>给一段现成的文字加上点击；go = null 时去掉。同一个 TextBlock 可以反复改（页面标题换人、换城）。</summary>
        public static TextBlock To(this TextBlock t, Action go)
        {
            if (t.Tag is Hook h) { h.Go = go; h.Sync(); return t; }
            if (go != null) t.Tag = new Hook(t, go);
            return t;
        }

        sealed class Hook
        {
            readonly TextBlock _t; Brush _idle; public Action Go;
            public Hook(TextBlock t, Action go)
            {
                _t = t; Go = go;
                t.MouseEnter += (s, e) => { if (Go == null) return; _idle = t.Foreground; t.Foreground = Kit.B("Gold"); };
                t.MouseLeave += (s, e) => { if (_idle != null) t.Foreground = _idle; _idle = null; };
                t.MouseLeftButtonUp += (s, e) => { if (Go == null) return; e.Handled = true; Go(); };
                Sync();
            }
            public void Sync() => _t.Cursor = Go == null ? null : Cursors.Hand;
        }

        public static TextBlock Officer(IShell sh, Officer o, double size = 14, bool bold = false) => Kit.Txt(o?.Name ?? "？", size, "Fg", bold, true).To(o == null ? (Action)null : () => sh.ShowOfficer(o));
        public static TextBlock Castle(IShell sh, Castle c, double size = 14, string fg = "Fg", string after = "") => Kit.Txt(c.Name + after, size, fg, false, true).To(() => sh.ShowCastle(c));
        /// <summary>计划去的城：到部署页看它。</summary>
        public static TextBlock Post(IShell sh, Castle c, double size = 14, string fg = "Fg", string after = "") => Kit.Txt(c.Name + after, size, fg, false, true).To(() => sh.ShowDeploy(c));
        public static TextBlock Squad(IShell sh, Squad s, double size = 14, string fg = "Fg", bool bold = false) => Kit.Txt(s.Name, size, fg, bold).To(() => sh.ShowSquad(s));

        /// <summary>一句话里夹着的名字。</summary>
        public static Run Word(string text, Action go)
        {
            var r = new Run(text) { Cursor = Cursors.Hand };
            r.MouseEnter += (s, e) => r.Foreground = Kit.B("Gold"); r.MouseLeave += (s, e) => r.ClearValue(TextElement.ForegroundProperty);
            r.MouseLeftButtonUp += (s, e) => { e.Handled = true; go(); };
            return r;
        }

        /// <summary>武将在哪、去哪、在干什么：详情页和武将面板写的是同一份，每项 = 标签 + 值。</summary>
        public static IEnumerable<(string label, TextBlock value)> Facts(IShell sh, Officer o, double size)
        {
            var st = sh.Store; TextBlock T(string s, string fg = "Fg") => Kit.Txt(s, size, fg, false, true);
            if (o.Force != st.PlayerCid && o.CorpsLabel != "—") yield return ("势力", T(o.CorpsLabel));
            if (st.CastleOfOfficer(o) is Castle at) yield return ("所属", Castle(sh, at, size)); else if (o.CastleText != "—") yield return ("所属", T(o.CastleText));
            var (to, there) = st.DeployOf(o); if (to != null) yield return ("部署到", Post(sh, to, size, there ? "Live" : "Alert", there ? "" : "（未到位）"));
            if (o.Held) yield return (o.DebutText, T(st.HeldNote(o), "Alert").Wrap());
            else
            {
                if (o.ActionText != "—") yield return ("命令", T(o.ActionText, "RearFg"));
                if (!o.InPlay) yield return ("登场", T(o.DebutText, "DirtyFg"));
            }
            int b = st.MetaYear(o, true), d = st.MetaYear(o, false);
            if (b != 0) yield return ("生卒", T($"{b}–{(d != 0 ? d.ToString() : "?")}"));
        }
    }
}
