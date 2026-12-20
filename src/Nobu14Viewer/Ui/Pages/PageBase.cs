using System.Collections.Generic;
using System.Windows;
using Nobu14Viewer.Core;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Ui.Pages
{
    /// <summary>页面状态（同旧版 ui/pagestate.PageState）：页签 + 页面 + 该页面的实体。</summary>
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
        /// <summary>切换标记并立即只写 marked，同步所有表格的勾选。</summary>
        void ToggleMark(Officer o);
        /// <summary>标记集合整体变了（剔除 / 导入 / 重置）。</summary>
        void MarksChanged();
        /// <summary>配队 / 部署的未保存状态变了。</summary>
        void DirtyChanged();
        /// <summary>城池角色（前线/后方）变了。</summary>
        void RolesChanged();
        /// <summary>配队 / 部署计划变了（刷新调度页签的待办数）。</summary>
        void PlanChanged();
    }

    public abstract class PageBase
    {
        protected readonly IShell Shell;
        protected Store St => Shell.Store;
        public abstract FrameworkElement View { get; }
        /// <summary>副栏右侧的操作提示。</summary>
        public virtual string Hint => "";
        /// <summary>
        /// 放进副栏、紧跟在面包屑后面的东西（计数、范围标签、等级徽章、定位按钮…）。
        /// 页面标题就是面包屑本身，所以页面里不再单独占一行大标题，表格能多显示一两行。
        /// </summary>
        public virtual FrameworkElement HeadBar => null;
        /// <summary>面包屑（列表页为空）。</summary>
        public virtual List<string> Crumbs(PageState s) => new List<string>();

        protected PageBase(IShell shell) { Shell = shell; }

        /// <summary>按 state 画出页面。</summary>
        public abstract void Render(PageState s);

        /// <summary>本页所有表格（标记同步、刷新清空排序用）。</summary>
        public virtual IEnumerable<Table> Tables { get { yield break; } }

        /// <summary>键盘焦点放进本页主表（切页后可直接用方向键）。</summary>
        public virtual void FocusMain() { }
    }
}
