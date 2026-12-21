using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Nobu14Viewer.Ui;
using Nobu14Viewer.Ui.Pages;

namespace Nobu14Viewer
{
    /// <summary>
    /// --perf &lt;报告&gt;：按 160 Hz 显示器的标准压测「拖动换选（右侧实时跟）」和「表格滚动」。
    ///
    /// 量的是 UI 线程每一步的实际工作量（操作 + 页面响应 + 布局），步与步之间让出线程给渲染，
    /// 但渲染本身不计入（它在渲染线程 / 显卡上）。160 Hz 一帧 6.25 ms，目标 P99 ≤ 3 ms（留一半给渲染与系统）。
    /// 远程桌面里 WPF 是软件渲染（Tier 0），按帧计时会被渲染抢 CPU 放大十倍左右，不能代表本地显卡直出，
    /// 所以这里不按帧计时；报告注明本机渲染模式。
    ///
    /// 拖动走 Table.DragTo（与真拖动同一条路），每步推进 1 行（慢拖）/ 4 行（4K DPI 甩），每步都把右侧刷新到最新；
    /// 滚动每步 3 行（滚轮）/ 10 行（快拖滚动条）/ 25 行（极限，只作参考）滚完整张表再滚回来。
    /// 只读：不保存，但应配 --userdata 副本运行。
    /// </summary>
    static class PerfTest
    {
        const double Budget = 3.0, Frame160 = 1000.0 / 160;

        public static async Task Run(MainWindow w, string report)
        {
            var sb = new StringBuilder();
            int bad = 0;
            async Task Idle() => await w.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            async Task Yield() => await w.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
            try
            {
                sb.AppendLine($"窗口 {w.ActualWidth:0}×{w.ActualHeight:0}，配队 {w.Store.Squads.Count} 个，已标记 {w.Store.Marked.Count} 人");
                sb.AppendLine($"本机渲染：Tier {RenderCapability.Tier >> 16}（2 = 显卡加速，0 = 软件）　远程会话 {SystemParameters.IsRemoteSession}");
                sb.AppendLine($"目标：UI 线程每步工作 P99 ≤ {Budget} ms（160 Hz 一帧 {Frame160:0.00} ms）");
                sb.AppendLine();
                sb.AppendLine("【拖动换选，右侧每步刷新到最新】");
                w.OnTab("team"); await Idle();
                await Drag("配队页 · 配队列表", ((TeamPage)w.Page("team")).SquadTable);
                w.OnTab("deploy"); await Idle();
                await Drag("部署页 · 城池列表", ((DeployPage)w.Page("deploy")).CastleTable);

                sb.AppendLine();
                sb.AppendLine("【表格滚动】（从顶到底再回顶；每步 25 行是极限参考，不计入达标）");
                w.OnTab("list"); await Idle();
                await Scroll("武将列表", ((OfficerListPage)w.Page("list")).Table);
                w.OnTab("team"); await Idle();
                await Scroll("配队页 · 已标记武将", ((TeamPage)w.Page("team")).Pool);
                w.OnTab("deploy"); await Idle();
                await Scroll("部署页 · 城池列表", ((DeployPage)w.Page("deploy")).CastleTable);
                await Scroll("部署页 · 已标记武将", ((DeployPage)w.Page("deploy")).MarkPanel.Table);
                w.OnTab("castles"); await Idle();
                await Scroll("城池列表", ((CastleListPage)w.Page("allcastles")).Table);
                w.OnTab("dispatch"); await Idle();
                await Scroll("调度", ((DispatchPage)w.Page("dispatch")).Table);
                w.OnTab("allskill"); await Idle();
                await Scroll("全部专长", ((SkillListPage)w.Page("allskill")).Table);
                w.OnTab("allgrowth"); await Idle();
                await Scroll("全部成长类型", ((GrowthListPage)w.Page("allgrowth")).Table);
            }
            catch (Exception ex) { bad++; sb.AppendLine("EXCEPTION " + ex); }
            sb.Insert(0, (bad == 0 ? "全部达标" : $"未达标 {bad} 项") + "\r\n\r\n");
            File.WriteAllText(report, sb.ToString(), new UTF8Encoding(true));
            w.Store.TeamDirty = w.Store.DeployDirty = false;
            w.Close();

            // 连续做 n 步：每步计时（操作 + 刷新 + 布局），步间让出线程（渲染照常进行，但不计入）
            async Task<List<double>> Steps(int n, Action<int> step)
            {
                var ms = new List<double>();
                for (int i = 0; i < n; i++)
                {
                    var sw = Stopwatch.StartNew();
                    step(i);
                    PageKit.FrameRefresh.FlushAll();
                    w.UpdateLayout();
                    sw.Stop();
                    if (i >= 3) ms.Add(sw.Elapsed.TotalMilliseconds);   // 头几步预热
                    await Yield();
                }
                return ms;
            }

            string Stat(List<double> ms, out bool ok)
            {
                if (ms.Count == 0) { ok = true; return "（无数据）"; }
                var a = ms.OrderBy(x => x).ToList();
                double P(double q) => a[Math.Min(a.Count - 1, Math.Max(0, (int)Math.Ceiling(q * a.Count) - 1))];
                ok = P(0.99) <= Budget;
                return $"{a.Count} 步　中位 {P(0.5):0.000}　P95 {P(0.95):0.000}　P99 {P(0.99):0.000}　最大 {a[a.Count - 1]:0.000} ms" + (ok ? "　✓" : "　✗");
            }

            async Task Drag(string name, Table t)
            {
                var rows = t.Rows.Where(r => !r.IsSection).ToList();
                if (rows.Count < 3) { sb.AppendLine($"  {name}：行数不足，跳过"); return; }
                foreach (int stride in new[] { 1, 4 })
                {
                    var path = new List<Row>();
                    for (int pass = 0; pass < 2; pass++)
                    {
                        for (int k = 0; k < rows.Count; k += stride) path.Add(rows[k]);
                        for (int k = rows.Count - 1; k >= 0; k -= stride) path.Add(rows[k]);
                    }
                    var ms = await Steps(path.Count, i => t.DragTo(path[i]));
                    t.EndDragForTest();
                    sb.AppendLine($"  {name}　每步 {stride} 行：{Stat(ms, out bool ok)}");
                    if (!ok) bad++;
                    await Idle();
                }
            }

            async Task Scroll(string name, Table t)
            {
                var sv = t.Scroller;
                if (sv == null) { sb.AppendLine($"  {name}：没有滚动区，跳过"); return; }
                w.UpdateLayout();
                double rowH = 32, max = sv.ScrollableHeight;
                if (max < rowH * 4) { sb.AppendLine($"  {name}：{t.Shown.Count} 行，一屏放得下，跳过"); return; }
                foreach (int rowsPerStep in new[] { 3, 10, 25 })
                {
                    sv.ScrollToVerticalOffset(0); w.UpdateLayout(); await Idle();
                    double step = rowH * rowsPerStep;
                    int half = (int)Math.Ceiling(max / step);
                    var ms = await Steps(half * 2, i =>
                    {
                        double off = i < half ? (i + 1) * step : max - (i - half + 1) * step;
                        sv.ScrollToVerticalOffset(Math.Max(0, Math.Min(max, off)));
                    });
                    sb.AppendLine($"  {name}（{t.Shown.Count} 行）　每步 {rowsPerStep} 行：{Stat(ms, out bool ok)}");
                    if (!ok && rowsPerStep <= 10) bad++;
                }
                sv.ScrollToVerticalOffset(0);
            }
        }
    }

}
