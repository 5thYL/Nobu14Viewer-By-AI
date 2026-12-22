using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Nobu14Viewer.Data;

namespace Nobu14Viewer.Core
{
    /// <summary>一处可筑城的地点最多能开发到多少（石高、商业、兵舍，算数的部分）：前线那样排（兵舍优先，其次商业）、后方那样排（商业优先，其次石高）。</summary>
    public sealed class SitePeak
    {
        public int[] Front, Rear;
        public int FrontSum => Front[District.Barrack] + Front[District.Commerce];
        public int RearSum => Rear[District.Commerce] + Rear[District.Koku];
    }

    /// <summary>
    /// 最大开发：每处地点用自动规划各排一遍，相连加成都算在里面，和在详情页按同样的优先顺序点「自动规划」得到的一样。
    /// 三百多处共约半秒，放后台算，算完发 PeaksReady；按地块内容记住，刷新时不重算。特产完工时才知道，没算进去。
    /// </summary>
    public sealed partial class Store
    {
        public static readonly DevAim FrontAim = new DevAim(District.Barrack, District.Commerce), RearAim = new DevAim(District.Commerce, District.Koku);
        readonly Dictionary<string, SitePeak> _peaks = new Dictionary<string, SitePeak>();
        string _peakFor; int _peakRun;
        public event Action PeaksReady;
        /// <summary>最近一次后台计算（测试等它）。</summary>
        public Task PeakTask { get; private set; } = Task.CompletedTask;

        string PeakKey(MapNode n) => string.Join(",", n.Plots) + "|" + string.Join(",", n.Links ?? new int[0]) + "|" + PlanGated + PlanLink;
        /// <summary>还没算完 = null。</summary>
        public SitePeak PeakOf(MapNode n) => n != null && n.Size > 0 && _peaks.TryGetValue(PeakKey(n), out var p) ? p : null;
        /// <summary>马上要用：没算过就当场算这一处（几毫秒）。</summary>
        public SitePeak PeakNow(MapNode n)
        {
            if (PeakOf(n) is SitePeak p) return p;
            if (!(SiteCastle(n) is Castle c) || Tables?.Facilities == null || !new DevPlan(c.Districts, Tables.Facilities).Usable) return null;
            return _peaks[PeakKey(n)] = Peak(c.Districts, Tables.Facilities, PlanGated, PlanLink);
        }

        static SitePeak Peak(List<District> ds, List<RawFacility> fac, bool gated, bool link)
        {
            int[] Best(DevAim aim) { aim = aim.WithLink(link); var p = new DevPlan(ds, fac); p.Optimize(aim, gated); return aim.Useful(p.Totals()); }
            return new SitePeak { Front = Best(FrontAim), Rear = Best(RearAim) };
        }

        /// <summary>把还没算过的地点放后台算。</summary>
        void StartPeaks()
        {
            var fac = Tables?.Facilities;
            if (fac == null || AllSites.Count == 0) return;
            var basis = string.Join(";", fac.Select(f => $"{string.Join(",", f.Self)}/{string.Join(",", f.Adj)}/{f.Mask}/{f.Resource}/{f.Cond}/{f.Tier}")) + "|" + string.Join(",", Tables.Params?.NewApt ?? new int[0]);
            if (basis != _peakFor) { _peakFor = basis; _peaks.Clear(); }
            var todo = AllSites.Select(i => Geo.Node[i]).Where(n => n.Size > 0 && PeakOf(n) == null).GroupBy(PeakKey).Select(g => (key: g.Key, ds: SiteCastle(g.First()).Districts)).ToList();
            int run = ++_peakRun;
            if (todo.Count == 0 || SynchronizationContext.Current == null || !new DevPlan(todo[0].ds, fac).Usable) return;
            bool gated = PlanGated, link = PlanLink;
            PeakTask = Task.Run(() =>
            {
                var t = Thread.CurrentThread; var was = t.Priority; t.Priority = ThreadPriority.BelowNormal;
                try { return todo.Select(x => (x.key, peak: Peak(x.ds, fac, gated, link))).ToList(); }
                finally { t.Priority = was; }
            }).ContinueWith(t =>
            {
                if (t.Status != TaskStatus.RanToCompletion || basis != _peakFor) return;
                foreach (var (key, peak) in t.Result) _peaks[key] = peak;
                if (run == _peakRun) PeaksReady?.Invoke();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
    }
}
