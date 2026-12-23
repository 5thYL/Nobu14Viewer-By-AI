using System;
using System.Collections.Generic;
using System.Windows;
using Nobu14Viewer.Core;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Ui.Pages
{
    /// <summary>页面状态：页签 + 页面 + 该页面的实体。</summary>
    public sealed class PageState
    {
        public readonly string Tab, Page;
        public readonly Officer Officer;
        public readonly GrowthType Growth;
        public readonly int? SkillId;
        public readonly Castle Castle;

        public PageState(string tab, string page, Officer officer = null, GrowthType growth = null, int? skillId = null, Castle castle = null)
        { Tab = tab; Page = page; Officer = officer; Growth = growth; SkillId = skillId; Castle = castle; }

        public bool Same(PageState o) =>
            o != null && o.Tab == Tab && o.Page == Page && ReferenceEquals(o.Officer, Officer) && ReferenceEquals(o.Growth, Growth)
            && o.SkillId == SkillId && ReferenceEquals(o.Castle, Castle);
    }

    /// <summary>页面访问主窗口的接口。</summary>
    public interface IShell
    {
        Store Store { get; }
        Window Window { get; }
        void Navigate(PageState s);
        void Status(string msg);
        void ShowOfficer(Officer o);
        void ShowGrowthType(int gid);
        void ShowGrowthOfOfficer(Officer o);
        void ShowSkill(int sid);
        void ShowCastle(Castle c);
        /// <summary>到地图上看这个可筑城的路口。</summary>
        void ShowSite(MapNode n);
        /// <summary>到地图上看这座城（未建成的也行）。凡是讲某座城、某个人在哪的页面都有「查看地图」，走的都是这里。</summary>
        void ShowOnMap(Castle c);
        /// <summary>切换标记并立即只写 marked，同步所有表格的勾选。</summary>
        void ToggleMark(Officer o);
        /// <summary>标记集合整体变了（剔除 / 导入 / 重置）。</summary>
        void MarksChanged();
        /// <summary>城池角色（前线/后方）变了。</summary>
        void RolesChanged();
        /// <summary>配队 / 部署计划变了（刷新总览页签的待办数）。</summary>
        void PlanChanged();
        /// <summary>按最新数据重画当前页（留在原位）。</summary>
        void Redraw();
        void ShowTactic(string name);
        void ShowSquad(Squad s);
        /// <summary>到部署页，选中这座城。</summary>
        void ShowDeploy(Castle c);
        /// <summary>弹出挑选窗：打字筛、回车定。</summary>
        void Pick(string title, IEnumerable<FindItem> items);
    }

    public abstract class PageBase
    {
        protected readonly IShell Shell;
        protected Store St => Shell.Store;
        public abstract FrameworkElement View { get; }
        /// <summary>工具条右边的操作（按钮、搜索框、筛选）。</summary>
        public virtual FrameworkElement Actions => null;
        /// <summary>工具条左边的东西（计数、概况）。这个和 Actions 都没有的页，工具条整条收起，高度给内容。</summary>
        public virtual FrameworkElement HeadBar => null;

        protected PageBase(IShell shell) { Shell = shell; }

        readonly List<Action> _resets = new List<Action>();
        /// <summary>登记一个筛选开关 / 搜索框，重置时关掉 / 清空。</summary>
        protected T Filter<T>(T control) where T : FrameworkElement
        {
            _resets.Add(() => { if (control is Parts.Chip c) c.Set(false); else if (control is System.Windows.Controls.TextBox b && b.Text.Length > 0) b.Text = ""; });
            return control;
        }
        /// <summary>登记别的要还原的东西（折叠了的分段、分类页签…）。</summary>
        protected void OnReset(Action act) => _resets.Add(act);
        /// <summary>
        /// 手动刷新时把筛选、排序、搜索、折叠、拖过的列宽还原。不动用户数据，也不动正在看什么（选中的城、配队，地图图层和位置）。
        /// 只改状态，画面由随后的 Render 重画。
        /// </summary>
        public void Reset() { foreach (var a in _resets) a(); foreach (var t in Tables) t.Reset(); }

        /// <summary>按 state 画出页面。</summary>
        public abstract void Render(PageState s);

        PageState _state; int _rev = -1; bool _mode;
        /// <summary>上次画的就是这个状态、之后数据没变过：直接显示就行，不用重画。</summary>
        internal bool Current(PageState s) => _rev == St.Rev && _mode == Officer.ShowCurrent && s.Same(_state);
        /// <summary>画过几次（测试用）。</summary>
        internal int Draws { get; private set; }
        internal void Draw(PageState s) { Draws++; using (St.Reading()) Render(s); _state = s; _rev = St.Rev; _mode = Officer.ShowCurrent; }
        /// <summary>页面自己记着的东西被别处改了（比如先指定看哪座城再打开）：下次打开要重画。</summary>
        protected void Stale() => _rev = -1;

        /// <summary>本页所有表格，藏着的也算（标记同步、重置用）。</summary>
        public virtual IEnumerable<Table> Tables { get { yield break; } }

        /// <summary>键盘焦点放进本页主表（切页后可直接用方向键）。</summary>
        public virtual void FocusMain() { }
    }
}
