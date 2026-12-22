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
using Nobu14Viewer.Data;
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
        const double Budget = 3.0, ClickBudget = 50, Frame160 = 1000.0 / 160;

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
                await MapFrames();
                sb.AppendLine();
                sb.AppendLine("【表格滚动】（从顶到底再回顶；每步 25 行是极限参考，不计入达标）");
                w.OnTab("list"); await Idle();
                await Scroll("武将列表", ((OfficerListPage)w.Page("list")).Table);
                w.OnTab("team"); await Idle();
                await Scroll("配队页 · 已标记武将", ((TeamPage)w.Page("team")).Pool);
                w.OnTab("deploy"); await Idle();
                await Scroll("部署页 · 城池列表", ((DeployPage)w.Page("deploy")).CastleTable);
                w.OnTab("castles"); await Idle();
                await Scroll("城池列表", ((CastleListPage)w.Page("allcastles")).Table);
                w.OnTab("dispatch"); await Idle();
                await Scroll("调度", ((DispatchPage)w.Page("dispatch")).Table);
                w.OnTab("allskill"); await Idle();
                await Scroll("全部专长", ((SkillListPage)w.Page("allskill")).Table);
                w.OnTab("allgrowth"); await Idle();
                await Scroll("全部成长类型", ((GrowthListPage)w.Page("allgrowth")).Table);
                sb.AppendLine();
                await Clicks();
            }
            catch (Exception ex) { bad++; sb.AppendLine("EXCEPTION " + ex); }
            sb.Insert(0, (bad == 0 ? "全部达标" : $"未达标 {bad} 项") + "\r\n\r\n");
            File.WriteAllText(report, sb.ToString(), new UTF8Encoding(true));
            w.Store.TeamDirty = w.Store.DeployDirty = false;
            w.Close();

            // 地图：每一帧动一次鼠标，让它真的画出来，读两条线程这一帧用掉的 CPU 周期：
            //   界面 = 处理鼠标 + 排版 + 提交；渲染 = 合成、把像素写进窗口。两段加起来就是这一帧要算多久，不含等屏幕刷新，和显示器、远程桌面的刷新率无关。
            // 160 Hz 一帧 6.25 ms，要求最慢的 1% 也在一帧以内。「只改 1 个像素」是一帧的固定开销。
            async Task MapFrames()
            {
                sb.AppendLine($"【地图跟手】（每帧实际计算量；目标 P99 ≤ {Frame160:0.00} ms）");
                w.OnTab("map"); await Idle();
                var mv = ((HomePage)w.Page("map")).Map; var st = w.Store; var at = st.Castles.First(x => x.Name == "石山御坊");
                double W = mv.ActualWidth, H = mv.ActualHeight; var mid = new Point(W / 2, H / 2);
                var dot = new System.Windows.Shapes.Rectangle { Width = 1, Height = 1, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Fill = System.Windows.Media.Brushes.Black };
                ((System.Windows.Controls.Panel)System.Windows.Media.VisualTreeHelper.GetParent(mv)).Children.Add(dot); w.UpdateLayout();
                double hz; var ui = OpenThread(0x0040, false, GetCurrentThreadId()); { ulong c0 = Cycles(ui); var sw = Stopwatch.StartNew(); while (sw.ElapsedMilliseconds < 80) { } hz = (Cycles(ui) - c0) / sw.Elapsed.TotalMilliseconds; }
                async Task Settle() { await Task.Delay(150); for (int i = 0; i < 200 && !(mv.Baked && ((HomePage)w.Page("map")).Warmed); i++) await Task.Delay(30); await Task.Delay(300); await Idle(); }
                // 每次「画一帧」的时候动一下，下一帧开头结账
                async Task Frames(int n, Action<int> step, Action<int> bill)
                {
                    var done = new TaskCompletionSource<bool>(); int i = 0; TimeSpan rt = TimeSpan.MinValue;
                    EventHandler f = (s, e) =>
                    {
                        var a = ((System.Windows.Media.RenderingEventArgs)e).RenderingTime; if (a == rt) return; rt = a;
                        bill(i - 1); if (i >= n) { done.TrySetResult(true); return; }
                        step(i++);
                    };
                    System.Windows.Media.CompositionTarget.Rendering += f; await Task.WhenAny(done.Task, Task.Delay(60000)); System.Windows.Media.CompositionTarget.Rendering -= f;
                }
                // 渲染线程 = 拖动整张地图时，除了界面线程以外、按帧稳定干活的那条（后台烘图的线程是临时的，不在开头的名单里）
                await Settle(); IntPtr render;
                {
                    int me = GetCurrentThreadId(); var hs = Process.GetCurrentProcess().Threads.Cast<ProcessThread>().Where(x => x.Id != me).Select(x => OpenThread(0x0040, false, x.Id)).Where(x => x != IntPtr.Zero).ToList();
                    var hit = hs.ToDictionary(x => x, x => 0); var was = hs.ToDictionary(x => x, Cycles); DirectBlit.Off = true; mv.DragFrom(mid);
                    await Frames(40, k => mv.DragTo(new Point(mid.X + 40 * Math.Sin(k / 4.0), mid.Y)), k => { foreach (var h in hs) { var c = Cycles(h); if (c - was[h] > hz * 0.01) hit[h]++; was[h] = c; } });
                    mv.DragEnd(); DirectBlit.Off = false; render = hit.OrderByDescending(x => x.Value).First().Key; sb.AppendLine($"  （渲染线程：40 帧里有 {hit[render]} 帧在干活；直接送屏 {(DirectBlit.On ? "开" : "关，有显卡加速")}）");
                }
                async Task Go(string name, int n, Action<int> step, bool judge = true)
                {
                    await Settle(); var us = new List<double>(); var rs = new List<double>(); var ps = new[] { new List<double>(), new List<double>(), new List<double>(), new List<double>() }; ulong u0 = 0, r0 = 0;
                    await Frames(n + 1, k => { u0 = Cycles(ui); r0 = Cycles(render); DirectBlit.MsTop = DirectBlit.MsMix = DirectBlit.MsShow = 0; var one = Stopwatch.StartNew(); step(k); ps[0].Add(one.Elapsed.TotalMilliseconds); ps[1].Add(DirectBlit.MsTop); ps[2].Add(DirectBlit.MsMix); ps[3].Add(DirectBlit.MsShow); }, k => { if (k < 1) return; us.Add((Cycles(ui) - u0) / hz); rs.Add((Cycles(render) - r0) / hz); });
                    double P(IEnumerable<double> l, double q) { var o = l.OrderBy(x => x).ToList(); return o.Count == 0 ? 0 : o[Math.Min(o.Count - 1, (int)(o.Count * q))]; }
                    var all = us.Zip(rs, (a, z) => a + z).ToList();
                    // 真实的鼠标动作随时会来，不跟着画面节拍：隔几毫秒动一次，从动作到这一帧送进窗口
                    var wall = new List<double>(); var rnd = new Random(7);
                    if (DirectBlit.On && judge)
                        for (int i = 1; i <= 300; i++)
                        {
                            await Task.Delay(rnd.Next(1, 5)); await w.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Input);
                            var one = Stopwatch.StartNew(); step(i % (n + 1)); wall.Add(one.Elapsed.TotalMilliseconds);
                        }
                    bool ok = P(wall.Count > 0 ? wall : all, 0.99) <= Frame160; if (judge && !ok) bad++;
                    sb.AppendLine($"  {name}：" + (wall.Count > 0 ? $"动作 → 送进窗口 中位 {P(wall, 0.5):0.00}　P95 {P(wall, 0.95):0.00}　P99 {P(wall, 0.99):0.00}　最大 {P(wall, 1):0.00} ms　｜　" : "") + $"每帧 CPU 中位 {P(all, 0.5):0.00}　P95 {P(all, 0.95):0.00}（界面 {P(us, 0.5):0.00}　渲染 {P(rs, 0.5):0.00}）　｜　浮层 {P(ps[1], 0.5):0.00}　拼 {P(ps[2], 0.5):0.00}　送 {P(ps[3], 0.5):0.00}{(judge ? ok ? "　✓" : "　✗" : "")}");
                }
                var on = st.Castles.Where(k => k.Force == st.PlayerCid).ToList();
                DirectBlit.Off = true; mv.FitAll(); await Settle(); mv.DragFrom(mid); await Go("对照：拖动，全交给 WPF", 100, k => mv.DragTo(new Point(mid.X + 260 * Math.Sin(k / 25.0), mid.Y + 160 * Math.Sin(k / 33.0))), false); mv.DragEnd(); DirectBlit.Off = false;
                foreach (var (label, set) in new (string, Action)[] { ("全国", mv.FitAll), ("放大", () => mv.Focus(at, 6)) })
                {
                    set(); await Go("只改 1 个像素 · " + label, 100, k => dot.Opacity = k % 2 == 0 ? 0.4 : 0.9, false);
                    mv.DragFrom(mid); await Go("拖动 · " + label, 400, k => mv.DragTo(new Point(mid.X + 260 * Math.Sin(k / 25.0), mid.Y + 160 * Math.Sin(k / 33.0)))); mv.DragEnd();
                    set(); await Settle(); mv.DragFrom(mid); await Go("一直往一边拖 · " + label, 300, k => mv.DragTo(new Point(mid.X + 6 * k, mid.Y))); mv.DragEnd();
                    set(); await Settle(); var pts = on.Select(mv.PointOf).Where(q => q.X > 0 && q.Y > 0 && q.X < W && q.Y < H).ToList();
                    await Go("鼠标在城上移动，信息跟着走 · " + label, 200, k => mv.HoverAt(pts[0] + new Vector(4 * Math.Sin(k / 5.0), 4 * Math.Cos(k / 5.0))));
                    await Go("鼠标扫过一座座城（第一次） · " + label, Math.Min(100, pts.Count - 1), k => mv.HoverAt(pts[k % pts.Count]));
                    await Go("鼠标扫过一座座城（再来一遍） · " + label, 200, k => mv.HoverAt(pts[k % pts.Count]));
                }
                mv.FitAll(); await Go("滚轮缩放", 200, k => mv.ZoomAt(mid, k % 40 < 20 ? 120 : -120));
                await Settle(); sb.AppendLine($"  停手以后换上清楚的图：后台 {mv.BakeMs:0} ms（不占界面线程）");
                w.OnTab("list"); await Idle();
            }
            // 点一下等多久：从操作开始到页面排好版（第一次单列，后面取中位）
            async Task Clicks()
            {
                sb.AppendLine($"【点一下等多久】（操作 + 排版；目标中位 ≤ {ClickBudget} ms）");
                var st = w.Store;
                async Task Op(string name, Action act, Action undo = null, int times = 7)
                {
                    double first = 0; var ms = new List<double>();
                    for (int i = 0; i < times; i++)
                    {
                        await Idle();
                        var sw = Stopwatch.StartNew();
                        act(); PageKit.FrameRefresh.FlushAll(); w.UpdateLayout();
                        double t = sw.Elapsed.TotalMilliseconds;
                        if (i == 0) first = t; else ms.Add(t);
                        if (undo != null) { undo(); w.UpdateLayout(); }
                    }
                    ms.Sort();
                    double mid = ms[ms.Count / 2];
                    bool ok = mid <= ClickBudget;
                    if (!ok) bad++;
                    sb.AppendLine($"  {name}：第一次 {first:0.0}　中位 {mid:0.0}　最大 {ms[ms.Count - 1]:0.0} ms　{(ok ? "✓" : "✗")}");
                }
                foreach (var (key, label) in new[] { ("map", "地图"), ("home", "调度"), ("alltactic", "战法"), ("allgrowth", "成长类型"), ("allskill", "专长"), ("castles", "城池"), ("train", "培养"), ("team", "配队"), ("deploy", "部署"), ("dispatch", "完整对账") })
                    await Op("页签 · " + label, () => w.OnTab(key), () => w.OnTab("list"));
                await Op("页签 · 武将", () => w.OnTab("list"), () => w.OnTab("allskill"));
                var o1 = st.CorpsMembers().OrderByDescending(x => x.Lead + x.Valor + x.Intel + x.Politics).First();
                await Op("武将详情", () => w.ShowOfficer(o1), w.GoBack);
                await Op("成长类型详情", () => w.ShowGrowthType(o1.Growth), w.GoBack);
                await Op("专长详情", () => w.ShowSkill(st.S.Skills[0].Id), w.GoBack);
                var cs = st.Castles.First(x => x.Name == "石山御坊");
                await Op("城池详情 · 现状", () => w.ShowCastle(cs), w.GoBack);
                await Op("属性 基准 / 当前", () => w.SetStatMode(!Officer.ShowCurrent), null, 8);
                await Op("标记武将", () => w.ToggleMark(o1), null, 8);
                await Op("对账（调度计数）", () => st.Reconcile());
                await Op("打开全局搜索", () => w.Pick("测试", Find.All(w)), () => w.Modal.Close());
                w.Pick("测试", Find.All(w)); int kq = 0;
                await Op("搜索 · 每打一个字", () => ((Palette)w.Modal.Card).Box.Text = new[] { "s", "sy", "石", "zhao", "军", "松永", "x" }[kq++ % 7]);
                w.Modal.Close();
                w.OnTab("home"); await Idle();
                { var mv = ((HomePage)w.Page("home")).Map; int z = 0; await Op("地图重画（全国 / 本家）", () => { if (z++ % 2 == 0) mv.FitAll(); else mv.FitOwn(); }); }

                w.ShowCastle(cs); await Idle();
                DistrictPanel P() => (DistrictPanel)((CastleDetailPage)w.Page("castle")).DistrictView.Content;
                void Press(string n) => P().Buttons[n].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                await Op("区块 · 切到规划", () => Press("规划"), () => Press("现状"));
                Press("规划"); Press("清空规划");
                foreach (var g in new[] { "一:合计", "一:石高", "一:商业", "一:兵舍" }) await Op("自动规划 · " + g, () => { Press(g); Press("自动规划"); });
                Press("兵舍不超过石高"); await Op("自动规划 · 一:兵舍（不超过石高）", () => { Press("一:兵舍"); Press("自动规划"); }); Press("兵舍不超过石高");
                await Op("区块 · 打开设施弹窗", () => P().OpenPicker(8), () => w.Modal.Close());
                Press("恢复现状"); Press("现状");
                w.OnTab("list"); await Idle();

                // 算法本身：全部城 × 四目标 × 两个开关
                var all = new List<double>(); string worst = "";
                foreach (var k in st.Castles.Where(k => k.Districts.Count > 0))
                    for (int m = 0; m < 16; m++)
                    {
                        var pl = new Core.DevPlan(k.Districts, st.Tables.Facilities);
                        var r = pl.Optimize(new Core.DevAim((m & 3) == 0 ? 3 : (m & 3) - 1, m % 5 % 4), (m & 8) != 0, (m & 4) != 0 ? pl.Built.ToList() : null);
                        if (all.Count == 0 || r.Ms > all.Max()) worst = $"{k.Name} {new Core.DevAim((m & 3) == 0 ? 3 : (m & 3) - 1, m % 5 % 4)}";
                        all.Add(r.Ms);
                    }
                sb.AppendLine($"  自动规划算法（{all.Count} 次）：平均 {all.Average():0.00}　最慢 {all.Max():0.0} ms（{worst}）　合计 {all.Sum() / 1000:0.0} s");
            }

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

        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern int GetCurrentThreadId();
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern IntPtr OpenThread(int access, bool inherit, int id);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool QueryThreadCycleTime(IntPtr h, out ulong cycles);
        static ulong Cycles(IntPtr h) { QueryThreadCycleTime(h, out var c); return c; }
    }
}
