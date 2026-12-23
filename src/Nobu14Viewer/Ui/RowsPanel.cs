using System;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Nobu14Viewer.Ui
{
    /// <summary>
    /// 整表展开的表格（详情页）用的行面板：高度照全部行算，但只建外层页面里看得见的那些行，滚到哪建到哪，滚出去的行容器回收再用。
    /// 自带的 VirtualizingStackPanel 只会跟着自己那层滚动；这些表自己不滚，是整页在滚，它就会把几百行全建出来。
    /// 所有行一样高，第几行在哪直接算得出来。
    /// </summary>
    public sealed class RowsPanel : VirtualizingPanel
    {
        /// <summary>看得见的上下各多备几行：方向键往下走时下一行已经在，滚动时不露白。</summary>
        const int Spare = 4;
        double _row = 33; int _from, _to = -1; ScrollViewer _page;

        public RowsPanel() { LayoutUpdated += (s, e) => { if (IsVisible && Moved()) InvalidateMeasure(); }; }

        int Count => ItemsControl.GetItemsOwner(this)?.Items.Count ?? 0;
        /// <summary>外面那层滚动的页面（自己表里那层不算）。</summary>
        ScrollViewer Page()
        {
            if (_page != null && _page.IsAncestorOf(this)) return _page;
            _page = null; int seen = 0;
            for (DependencyObject d = VisualTreeHelper.GetParent(this); d != null; d = VisualTreeHelper.GetParent(d)) if (d is ScrollViewer sv && ++seen == 2) { _page = sv; break; }
            return _page;
        }
        /// <summary>现在该有哪几行。</summary>
        (int from, int to) Seen()
        {
            int n = Count; var page = Page(); if (n == 0) return (0, -1); if (page == null) return (0, n - 1);
            double top = -TranslatePoint(new Point(), page).Y, tall = page.ViewportHeight > 0 ? page.ViewportHeight : page.ActualHeight > 0 ? page.ActualHeight : 1200;
            int a = (int)Math.Floor(top / _row) - Spare, b = (int)Math.Ceiling((top + tall) / _row) + Spare; a = Math.Max(0, Math.Min(n - 1, a)); return (a, Math.Max(a, Math.Min(n - 1, b)));
        }
        /// <summary>页面滚过、上面的东西变高变矮了：看得见的行里有没建的，就要重排。</summary>
        bool Moved() { var (a, b) = Seen(); int slack = Spare - 1; return a + (a > 0 ? slack : 0) < _from || b - (b < Count - 1 ? slack : 0) > _to; }

        protected override Size MeasureOverride(Size room)
        {
            var kids = InternalChildren; var gen = ItemContainerGenerator; int n = Count; (_from, _to) = Seen(); double wide = 0;   // 先取 InternalChildren，生成器才认得这个面板
            for (int i = kids.Count - 1; i >= 0; i--)
            {
                int at = gen.IndexFromGeneratorPosition(new GeneratorPosition(i, 0)); if (at >= _from && at <= _to || at >= 0 && kids[i].IsKeyboardFocusWithin) continue;   // 键盘焦点在上面的那行留着
                if (at >= 0) ((IRecyclingItemContainerGenerator)gen).Recycle(new GeneratorPosition(i, 0), 1); RemoveInternalChildRange(i, 1);
            }
            if (_to >= _from)
            {
                var pos = gen.GeneratorPositionFromIndex(_from); int slot = pos.Offset == 0 ? pos.Index : pos.Index + 1;
                using (gen.StartAt(pos, GeneratorDirection.Forward, true))
                    for (int i = _from; i <= _to; i++, slot++)
                    {
                        if (!(gen.GenerateNext(out _) is UIElement x)) break;
                        if (VisualTreeHelper.GetParent(x) != this)   // 新建的，或回收再用的（生成器不把它算新的）：都要挂回来、换上这一行的内容
                        { if (slot >= kids.Count) AddInternalChild(x); else InsertInternalChild(slot, x); gen.PrepareItemContainer(x); }
                        x.Measure(new Size(room.Width, double.PositiveInfinity)); wide = Math.Max(wide, x.DesiredSize.Width); if (x.DesiredSize.Height > 0) _row = x.DesiredSize.Height;
                    }
            }
            return new Size(double.IsInfinity(room.Width) ? wide : Math.Min(wide, room.Width), n * _row);
        }
        protected override Size ArrangeOverride(Size got)
        {
            var kids = InternalChildren; for (int i = 0; i < kids.Count; i++) { int at = ItemContainerGenerator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0)); if (at >= 0) kids[i].Arrange(new Rect(0, at * _row, got.Width, _row)); }
            return got;
        }
        protected override void OnItemsChanged(object sender, ItemsChangedEventArgs e)
        {
            base.OnItemsChanged(sender, e);
            if (e.Action == NotifyCollectionChangedAction.Remove || e.Action == NotifyCollectionChangedAction.Replace) { if (e.ItemUICount > 0) RemoveInternalChildRange(e.Position.Index, e.ItemUICount); }
            else if (e.Action == NotifyCollectionChangedAction.Move) { if (e.ItemUICount > 0) RemoveInternalChildRange(e.OldPosition.Index, e.ItemUICount); }
            InvalidateMeasure();
        }
        /// <summary>把第几行露出来：先让页面滚过去，那一行才会建。</summary>
        protected override void BringIndexIntoView(int i)
        {
            if (!(Page() is ScrollViewer page) || i < 0 || i >= Count) return;
            double y = TranslatePoint(new Point(0, i * _row), page).Y, low = page.ViewportHeight - _row; if (y < _row * 2) page.ScrollToVerticalOffset(page.VerticalOffset + y - _row * 2); else if (y > low) page.ScrollToVerticalOffset(page.VerticalOffset + y - low);
            UpdateLayout();
        }
        /// <summary>现在建着几行（测试用）。</summary>
        internal int Built => InternalChildren.Count;
    }
}
