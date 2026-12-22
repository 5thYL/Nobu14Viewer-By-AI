using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Threading;
using Nobu14Viewer.Ui;
using Nobu14Viewer.Ui.Pages;

namespace Nobu14Viewer
{
    /// <summary>
    /// 按住鼠标在配队、城池列表里上下拖：每出一帧换一行，量三样——两帧隔多久（真实帧率）、界面线程和渲染线程每帧各算多久。
    /// 没有显卡加速（远程桌面）时画面由处理器画，渲染线程才是瓶颈，只量界面线程看不出来。
    /// </summary>
    static class FrameProbe
    {
        [DllImport("kernel32.dll")] static extern IntPtr OpenThread(int access, bool inherit, int id);
        [DllImport("kernel32.dll")] static extern int GetCurrentThreadId();
        [DllImport("kernel32.dll")] static extern bool QueryThreadCycleTime(IntPtr h, out ulong c);
        static ulong Cycles(IntPtr h) { QueryThreadCycleTime(h, out ulong c); return c; }
        static double P(List<double> l, double q) { var o = l.OrderBy(x => x).ToList(); return o.Count == 0 ? 0 : o[Math.Min(o.Count - 1, (int)(o.Count * q))]; }

        public static async Task Run(MainWindow w, StringBuilder sb)
        {
            async Task Idle() => await w.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var ui = OpenThread(0x0040, false, GetCurrentThreadId()); double hz; { ulong c0 = Cycles(ui); var sw = Stopwatch.StartNew(); while (sw.ElapsedMilliseconds < 80) { } hz = (Cycles(ui) - c0) / sw.Elapsed.TotalMilliseconds; }
            foreach (var (name, tab, get) in new (string, string, Func<Table>)[] { ("配队", "team", () => ((TeamPage)w.Page("team")).SquadTable), ("部署", "deploy", () => ((DeployPage)w.Page("deploy")).CastleTable) })
            {
                w.OnTab(tab); await Idle(); await Task.Delay(700); await Idle();
                var t = get(); var rows = t.Rows.Where(r => !r.IsSection).Take(24).ToList(); int me = GetCurrentThreadId();
                var hs = Process.GetCurrentProcess().Threads.Cast<ProcessThread>().Where(x => x.Id != me).Select(x => OpenThread(0x0040, false, x.Id)).Where(x => x != IntPtr.Zero).ToList();
                var was = hs.ToDictionary(x => x, Cycles); var sum = hs.ToDictionary(x => x, x => new List<double>()); var us = new List<double>(); var gaps = new List<double>(); ulong u0 = 0; int n = 0; var rt = TimeSpan.MinValue; var clock = Stopwatch.StartNew(); double last = -1;
                var done = new TaskCompletionSource<bool>();
                EventHandler f = (s, e) =>
                {
                    var a = ((RenderingEventArgs)e).RenderingTime; if (a == rt) return; rt = a; double now = clock.Elapsed.TotalMilliseconds;
                    ulong u = Cycles(ui); if (n > 20) { gaps.Add(now - last); us.Add((u - u0) / hz); } foreach (var h in hs) { ulong c = Cycles(h); if (n > 20) sum[h].Add((c - was[h]) / hz); was[h] = c; }
                    last = now; u0 = u; if (n++ >= 260) { done.TrySetResult(true); return; }
                    int k = n % (2 * rows.Count - 2); t.DragTo(rows[k < rows.Count ? k : 2 * rows.Count - 2 - k]);
                };
                CompositionTarget.Rendering += f; await Task.WhenAny(done.Task, Task.Delay(30000)); CompositionTarget.Rendering -= f; t.EndDragForTest(); await Idle();
                var r0 = sum.Values.OrderByDescending(l => l.Sum()).First();
                sb.AppendLine($"  {name}列表拖动：{1000 / Math.Max(0.1, gaps.Average()):0} 帧/秒　两帧间隔 中位 {P(gaps, 0.5):0.0}　P95 {P(gaps, 0.95):0.0}　最长 {P(gaps, 1):0.0} ms　｜　每帧 界面 {P(us, 0.5):0.0}（P95 {P(us, 0.95):0.0}）　渲染 {P(r0, 0.5):0.0}（P95 {P(r0, 0.95):0.0}）ms");
            }
        }
    }
}
