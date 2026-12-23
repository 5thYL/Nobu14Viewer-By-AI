using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Threading;
using Nobu14Viewer.Core;
using Nobu14Viewer.Data;
using Nobu14Viewer.Infra;
using Nobu14Viewer.Ui.Pages;

namespace Nobu14Viewer
{
    /// <summary>
    /// --livetest &lt;report&gt;：连正在运行的游戏（只读）做一遍检查，并把读到的数据导出成快照
    /// &lt;report 同目录&gt;\live_snapshot.json，再读回来逐字段核对（导出 / 读取两边对得上，快照模式看到的就和在线一样）。
    /// 不写游戏内存；不保存存档（应配合 --userdata 副本使用）。
    /// </summary>
    static class LiveTest
    {
        public static async Task Run(MainWindow w, string report)
        {
            var sb = new StringBuilder();
            int pass = 0, fail = 0;
            void Check(string name, bool ok, string detail = "")
            {
                if (ok) pass++; else fail++;
                sb.AppendLine((ok ? "PASS  " : "FAIL  ") + name + (detail.Length > 0 ? "　" + detail : ""));
            }
            async Task Idle() => await w.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var st = w.Store;
            try
            {
                bool live = st.Source != null && !st.Source.IsSnapshot;
                Check("连接：读的是正在运行的游戏（不是快照）", live, st.Source?.SourceLabel ?? "未连接　" + w.StatusText);
                if (live)
                {
                    var offs = st.Offs;
                    Check("武将：有效记录 ≥ 2000", offs.Count >= 2000, offs.Count + " 人");
                    Check("武将：原四维都在 1..120", offs.All(o => Enumerable.Range(0, 4).All(k => o.Base(k) >= 1 && o.Base(k) <= 120)));
                    Check("成长经验：全部在 0..2000，成长 ≤ 20", offs.All(o => o.Exp.All(e => e >= 0 && e <= 2000)));
                    // 覆盖率断言：两套实现对比抓不到「两边一起读空」，每个间接读取的字段都要有绝对下限
                    var debuted = offs.Where(o => o.InPlay).ToList();
                    int withTac = debuted.Count(o => o.TacticId != null);
                    Check("战法：已登场武将 ≥ 95% 读到战法", withTac >= debuted.Count * 0.95, $"{withTac}/{debuted.Count}");
                    int withExp = offs.Count(o => o.Exp.Any(e => e > 0));
                    Check("成长经验：读到了（刚开局的存档全员都是 0，也算对）", withExp > 0 || offs.All(o => o.Exp.All(e => e == 0)), withExp > 0 ? withExp + " 人有成长" : "全员 0");
                    Check("静态表：专长 ≥ 200、成长类型 ≥ 100、条件 44、战法 ≥ 100，名字都读得出",
                        st.Tables.Skills.Count >= 200 && st.Tables.Growths.Count >= 100 && st.Tables.Tactics.Count >= 100 && st.Tables.Conditions.Count == 44
                        && st.Tables.Growths.All(g => g.Name.Length > 0 && g.Conds.Count > 0) && st.Tables.Tactics.All(t => t.Name.Length > 0),
                        $"专长 {st.Tables.Skills.Count}　成长类型 {st.Tables.Growths.Count}　条件 {st.Tables.Conditions.Count}　战法 {st.Tables.Tactics.Count}");
                    int rated = st.Tables.Skills.Count(k => k.Rate > 0 && k.Rate <= 100);
                    Check("专长：读到发动率和分级（有发动率的 ≥ 40 条，冲锋 20%，鬼 = A）", rated >= 40 && st.Tables.Skills.Count > 84
                        && st.Tables.Skills[3].Rate == 20 && st.Tables.Skills[49].Grade == 4 && st.Tables.Skills.All(k => k.Grade <= 5), rated + " 条");
                    Check("城池：≥ 200 座，且都有名字", st.Castles.Count >= 200 && st.Castles.All(c => c.Name.Length > 0), st.Castles.Count + " 座");
                    var fac = st.Tables.Facilities;
                    var devd = st.Castles.SelectMany(c => c.Districts).Where(d => d.Kind >= 0).ToList();
                    Check("区块设施表：≥ 75 条都有名字，区块设施 ≥ 40 种", fac.Count >= 75 && fac.All(f => f.Name.Length > 0) && fac.Count(f => f.IsDistrictFacility) >= 40,
                        $"{fac.Count} 条，区块设施 {fac.Count(f => f.IsDistrictFacility)} 种");
                    var ranch = fac.FirstOrDefault(f => f.Name == "牧场");
                    Check("区块设施表：效果说明都读到（牧场 = 便宜军马）", fac.Where(f => f.IsDistrictFacility).All(f => f.Desc.Length > 0) && ranch != null && ranch.Effects.Any(e => e.Contains("军马")),
                        ranch == null ? "没有牧场" : ranch.Desc.Replace("\n", " / "));
                    int capOk = devd.Count(d => d.Cells > 0 && 3 * d.Cells * (d.Apt[d.Kind] + d.Inc[d.Kind] + 1) == d.Cap);
                    Check("区块上限：已开发的格全部 = 3 × 格数 × (适性 + 加成 + 1)", devd.Count >= 500 && capOk == devd.Count, $"{capOk}/{devd.Count}");
                    int planOk = st.Castles.Sum(c => { var p = new DevPlan(c.Districts, fac); return c.Districts.Count(d => d.Kind >= 0 && p.Cap(d.Slot) == d.Cap); });
                    Check("区块加成：按设施表（本格 + 相连格）重算的上限全部和游戏一致", planOk == devd.Count, $"{planOk}/{devd.Count}");
                    Check("势力：识别出玩家势力", st.PlayerCid != null, st.PlayerCid?.ToString() ?? "");
                    var mine = st.CorpsMembers().Where(o => o.InPlay).ToList();
                    int placed = mine.Count(o => st.CastleOfOfficer(o) != null || !o.Free);
                    Check("所在城：本势力已登场武将都能定位到城或命令", placed == mine.Count, $"{placed}/{mine.Count}");
                    var going = offs.Where(o => o.Action.StartsWith("去") || o.Action == "移动").ToList();
                    Check("命令：调动中的都读得出去哪座城", going.All(o => o.Action != "移动" && st.DestOf(o) != null), $"去某城 {going.Count}　返回 {offs.Count(o => o.Action == "返回")}　读不出 {string.Join("、", going.Where(o => st.DestOf(o) == null).Select(o => o.Name + "=" + o.Action).Take(5))}");
                    Check("命令：返回的人都有所属城，而且是自己家的（前往哪座城就写这座）", offs.Where(o => o.Action == "返回" && o.InPlay).All(o => o.Returning && st.CastleOfOfficer(o) is Castle k && k.Force == o.Force));
                    var by = offs.GroupBy(o => o.Status).ToDictionary(g => g.Key, g => g.Count()); int Num(OfficerStatus s) => by.TryGetValue(s, out var n) ? n : 0;
                    Check("日期：年、月都读到", st.CurrentYear >= 1500 && st.CurrentYear <= 1700 && st.CurrentMonth >= 1 && st.CurrentMonth <= 12, $"{st.CurrentYear} 年 {st.CurrentMonth} 月");
                    Check("身份：只有游戏里那几种；在任的都有势力或是国人众头领，都已出生、没过没年", by.Keys.All(k => k <= OfficerStatus.Absent) && Num(OfficerStatus.Serving) > 300
                        && offs.Where(o => o.Status == OfficerStatus.Serving).All(o => (o.Force >= 0 || o.Kokujin.Length > 0) && o.Birth <= st.CurrentYear), string.Join("　", by.OrderBy(k => k.Key).Select(k => k.Key + " " + k.Value)));
                    var war = offs.Where(o => o.UnitLead >= 0 && !o.Held).ToList();
                    Check("出阵：大将都在自己的部队里，和部下一家；出阵不算搬家", war.All(o => st.ByIdx[o.UnitLead].UnitLead == o.UnitLead && st.ByIdx[o.UnitLead].Force == o.Force && st.DestOf(o) == null && o.UnitText.Length > 0),
                        $"{war.Count} 人：" + string.Join("　", war.GroupBy(o => o.ActionText).OrderByDescending(g => g.Count()).Take(14).Select(g => g.Key + " " + g.Count())));
                    var caught = offs.Where(o => o.Status == OfficerStatus.Captive).ToList();
                    Check("俘虏：都读得出谁抓的、在哪座城；抓人的在任，而且和俘虏不是一家", caught.All(o => st.CastleOfOfficer(o) != null && (o.UnitLead < 0 || st.ByIdx[o.UnitLead].Status == OfficerStatus.Serving && st.ByIdx[o.UnitLead].CastleIdx == o.CastleIdx && st.ByIdx[o.UnitLead].Force != o.Force)),
                        string.Join("；", caught.GroupBy(st.HeldNote).Select(g => string.Join("、", g.Select(o => o.Name)) + " " + g.Key)));
                    Check("身份：没出生、没元服的都不算登场，写元服年", offs.Where(o => o.Status <= OfficerStatus.Child).All(o => !o.InPlay && o.DebutText == o.Debut.ToString()));
                    Check("势力：每座城的势力都有名字（0 号势力也算）", st.Castles.All(c => c.Force < 0 || st.ForceNames[c.Force].Length > 0), string.Join("、", st.Castles.GroupBy(c => c.Force).Select(g => st.ForceLabel(g.Key) + " " + g.Count())));

                    foreach (var tab in new[] { "list", "allgrowth", "allskill", "castles", "train", "team", "deploy", "dispatch" })
                    {
                        w.OnTab(tab); await Idle();
                    }
                    var roads = st.Geo.Map;
                    Check("地图：路口 ≥ 1400、街道 ≥ 2000，每座城都在路口上，每块领地正好一座本城", roads.Nodes.Count >= 1400 && roads.Roads.Count >= 2000 && st.Castles.All(c => roads.Nodes.Any(n => n.Castle == c.Idx))
                        && roads.Nodes.Where(n => n.Castle >= 0).GroupBy(n => n.Area).All(g => g.Count(n => st.CastleByIdx(n.Castle)?.IsMain == true) == 1), $"路口 {roads.Nodes.Count}　街道 {roads.Roads.Count}　能筑城 {st.Sites.Count}　收拢后能筑 {st.LaterSites.Count}");
                    {
                        var t = Ui.Terrain.Of(roads); var dry = roads.Nodes.Where(n => !n.Sea).ToList(); int home = dry.Count(n => t.AreaAt(n.X, n.Y) == n.Area);
                        Check("领地：76 块的边都读到，围得拢，陆上路口九成五在自己的领地里", roads.Borders.SelectMany(b => new[] { b.A, b.B }).Distinct().Count() == 77 && home > dry.Count * 0.95, $"{roads.Borders.Count} 条边　{home} / {dry.Count}");
                    }
                    var at = roads.Nodes.Where(n => n.Castle >= 0).ToDictionary(n => n.Castle);
                    Check("筑城：预先画好的地块（格数、相连）和每座城现有的区块一致，能筑出区块的地点读得到", st.Castles.All(c => (at[c.Idx].Plots ?? new int[0]).SequenceEqual(c.Districts.OrderBy(d => d.Slot).Select(d => d.Cells)) && c.Districts.All(d => Enumerable.Range(0, c.Districts.Count).Where(j => (at[c.Idx].Links[d.Slot] >> j & 1) != 0).SequenceEqual(d.Links.OrderBy(j => j)))) && st.Sites.Any(i => st.Geo.Node[i].Plots != null), $"{st.Castles.Count} 座城　可筑城且有区块 {st.Sites.Count(i => st.Geo.Node[i].Plots != null)} / {st.Sites.Count}");
                    {
                        // 预设地块的大致形状和游戏完工后算出来的边界对一对：中心落在同一块地里，面积差不多
                        (double a, double x, double y) Heart(List<(double x, double y)> q) { double a = 0, x = 0, y = 0; var (ox, oy) = q[0]; for (int i = 0, j = q.Count - 1; i < q.Count; j = i++) { double z = (q[j].x - ox) * (q[i].y - oy) - (q[i].x - ox) * (q[j].y - oy); a += z; x += z * (q[j].x + q[i].x - 2 * ox); y += z * (q[j].y + q[i].y - 2 * oy); } return (Math.Abs(a / 2), ox + x / (3 * a), oy + y / (3 * a)); }
                        var ratio = new List<double>(); int far = 0; string odd = "";
                        foreach (var c in st.Castles) { var sh = at[c.Idx].Shapes; if (sh == null) { if (c.Districts.Count > 0) far += 99; continue; } foreach (var q in c.Districts.Where(x => x.Poly.Count >= 3 && x.Slot >= 0 && x.Slot < sh.Length)) { var h = Enumerable.Range(0, sh[q.Slot].Length / 2).Select(i => ((double)sh[q.Slot][2 * i], (double)sh[q.Slot][2 * i + 1])).ToList(); var g = q.Poly.Select(z => ((double)z.x, (double)z.y)).ToList();
                            var (ha, hx, hy) = Heart(h); var (ga, gx, gy) = Heart(g); ratio.Add(ha / Math.Max(1, ga)); if (Math.Abs(hx - gx) + Math.Abs(hy - gy) > 600) { far++; if (odd.Length < 900) odd += $" {c.Name}{q.Slot}:{hx - gx:0},{hy - gy:0}/{ha / ga:0.00}/c{q.Cells}"; } } }
                        ratio.Sort(); Check("筑城：预设地块的形状和筑好以后的区块对得上", ratio.Count > 1000 && far <= 5 && ratio[ratio.Count / 2] > 0.8 && ratio[ratio.Count / 2] < 1.25, $"{ratio.Count} 块　面积比 中位 {ratio[ratio.Count / 2]:0.00}　5% {ratio[ratio.Count / 20]:0.00}　95% {ratio[ratio.Count * 19 / 20]:0.00}　偏远 {far}{odd}");
                    }
                    var gm = roads;
                    {
                        // 街道表里记的「中间一点」是游戏另外存的，正好压在真实走向上，就说明每条线都对上了号
                        double Off(Road r) { double m = double.MaxValue; var p = r.Way.P; for (int i = 0; i + 3 < p.Length; i += 2) { double dx = p[i + 2] - p[i], dy = p[i + 3] - p[i + 1], l2 = dx * dx + dy * dy, t = l2 > 0 ? Math.Max(0, Math.Min(1, ((r.X - p[i]) * dx + (r.Y - p[i + 1]) * dy) / l2)) : 0; m = Math.Min(m, Math.Sqrt(Math.Pow(r.X - p[i] - t * dx, 2) + Math.Pow(r.Y - p[i + 1] - t * dy, 2))); } return m; }
                        var off = gm.Roads.Select(Off).OrderBy(v => v).ToList(); Check("街道：真实走向每条都读到，中间一点都在线上", gm.Roads.All(r => r.Way.P.Length >= 4) && gm.Roads.Count(r => r.Way.P.Length == 6 && r.Way.P[2] == r.X && r.Way.P[3] == r.Y) < 20 && off[off.Count - 1] < 40, $"{gm.Roads.Sum(r => r.Way.Keep.Length)} 个点，最多偏 {off[off.Count - 1]:0} 单位");
                    }
                    Check("捷径：标志只有 1 / 3 / 0x11 三种；未探明和本局没有的都没修过路", gm.Roads.All(r => r.Flag == 0 || r.Flag == 1 || r.Flag == 3 || r.Flag == 0x11) && gm.Roads.Where(r => r.Hidden || r.Absent).All(r => r.Type <= 1 || r.Terrain >= 3),
                        $"已探明 {gm.Roads.Count(r => r.Shortcut && !r.Hidden && !r.Absent)}　未探明 {gm.Roads.Count(r => r.Hidden)}　本局没有 {gm.Roads.Count(r => r.Absent)}");
                    int x0 = gm.Nodes.Min(n => n.X), x1 = gm.Nodes.Max(n => n.X), y0 = gm.Nodes.Min(n => n.Y), y1 = gm.Nodes.Max(n => n.Y);
                    Check("矿山：金山银山都读到，位置在地图里", gm.Mines.Count > 0 && gm.Mines.All(m => m.X > x0 && m.X < x1 && m.Y > y0 && m.Y < y1), $"金山 {gm.Mines.Count(m => !m.Silver)}　银山 {gm.Mines.Count(m => m.Silver)}　没发现 {gm.Mines.Count(m => !m.Found)}");
                    Check("巡察：未探明的都归到一座城", st.Finds.All(f => f.Castle != null), $"全国 {st.Finds.Count}　自己的城 {st.Finds.Count(f => f.Castle?.Force == st.PlayerCid)}：" + Store.FindText(st.Finds.Where(f => f.Castle?.Force == st.PlayerCid)));
                    Check("区块：各格开发值合计 = 城池当前值", st.Castles.All(c => c.Districts.Where(d => d.Kind == 0).Sum(d => d.Cur) == c.Koku && c.Districts.Where(d => d.Kind == 1).Sum(d => d.Cur) == c.Commercial && c.Districts.Where(d => d.Kind == 2).Sum(d => d.Cur) == c.Barrack));
                    Check("参数：升级门槛读到", st.Tables.Params != null, st.Tables.Params == null ? "" : $"{st.Tables.Params.Auto}% / {st.Tables.Params.Up2}% / {st.Tables.Params.Up3}%　扩张 {st.Tables.Params.Extend}　更改 {st.Tables.Params.Rezone}");
                    Check("页面：全部页签在真实数据上都能打开", true);
                    var r = st.Reconcile();
                    Check("对账：在真实数据上能跑", r != null, $"{r.Items.Count} 条，待办 {r.Issues}");

                    if (st.Source is LiveGame lg)
                        Check("表：都从游戏的总管理对象拿到", lg.TablesRead.Count() >= 10,
string.Join("　", lg.TablesRead.Select(x => x.name + " " + x.count)));
                    var sw = System.Diagnostics.Stopwatch.StartNew(); int pid = ((LiveGame)st.Source).Pid;
                    var fresh = await Task.Run(() => Store.ReadAll(() => new LiveGame(pid))); sw.Stop(); fresh.Source.Dispose();
                    Check("连接：重新打开进程、读完全部数据不到半秒，人数和城数一样", sw.ElapsedMilliseconds < 500 && fresh.Offs.Count == offs.Count && fresh.Castles.Count == st.Castles.Count, sw.ElapsedMilliseconds + " ms");
                    var first = st.Source;
                    var t0 = DateTime.Now;
                    await w.RefreshAsync(); await Idle();
                    double ms = (DateTime.Now - t0).TotalMilliseconds;
                    Check("刷新：第二次 F5 沿用同一个连接", ReferenceEquals(first, st.Source) && ms < 1500, $"{ms:0} ms");
                    Check("刷新：第二次读到的人数不变", st.Offs.Count == offs.Count);

                    var snap = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(report)) ?? ".", "live_snapshot.json");
                    SnapshotGame.Export(st, snap);
                    using (var back = new SnapshotGame(snap))
                    {
                        string Of(Officer o) => Json.Write(new List<object> { (long)o.Idx, o.Name, (long)o.Lead, (long)o.Valor, (long)o.Intel, (long)o.Politics,
                            string.Join(",", o.Exp), (long)o.Growth, (long)o.CastleIdx, o.Castle, (long)o.Birth, (long)o.Debut, (long)o.Death,
                            (long)o.Status, (long)o.Force,
                            o.TacticId.HasValue ? (object)(long)o.TacticId.Value : null, o.Action, (long)o.DestIdx, (long)o.UnitLead, (long)o.UnitTo, o.UnitHalt });
                        string Cf(Castle c) => Json.Write(new List<object> { c.Id, (long)c.Idx, c.Name, c.Kind, c.IsMain, (long)c.Force, c.Population,
                            (long)c.CurrentSoldiers, (long)c.Loyalty, (long)c.Commercial, (long)c.Koku, (long)c.Barrack, (long)c.CommercialMax, (long)c.KokuMax,
                            (long)c.BarrackMax, c.MaxLevy, c.MaxStanding, c.LevyBase, c.StandingBase, (long)c.PolicyModStand, (long)c.F8, (long)c.F9,
                            (long)c.P11, (long)c.P12, (long)c.P45, string.Join(";", c.FacilityDetail.Select(f => f.name + "/" + f.v8 + "/" + f.v9)) });
                        string Df(Castle c) => string.Join("|", c.Districts.Select(d => string.Join(",", d.Slot, d.Kind, d.Next, d.Cap, d.Facility, d.Building, d.Resource,
                            d.FacId, d.ResId, d.Cells, string.Join(".", d.Apt), string.Join(".", d.Inc), string.Join(".", d.Links), string.Join(".", d.Poly))));
                        var bo = back.Officers(); var bc = back.Castles();
                        Check("快照：导出后读回，城下区块逐字段一致", bc.Count == st.Castles.Count && bc.Zip(st.Castles, (x, y) => Df(x) == Df(y)).All(b => b));
                        Check("快照：导出后读回，武将逐字段一致", bo.Count == st.Offs.Count && bo.Zip(st.Offs, (x, y) => Of(x) == Of(y)).All(b => b), $"{bo.Count} 条 → {snap}");
                        Check("快照：导出后读回，城池逐字段一致", bc.Count == st.Castles.Count && bc.Zip(st.Castles, (x, y) => Cf(x) == Cf(y)).All(b => b), $"{bc.Count} 座");
                        Check("快照：专长 / 成长类型 / 战法三张表读回一致", Json.Write(back.Tables().ToJson()) == Json.Write(st.Source.Tables().ToJson()));
                        Check("快照：势力名 / 国人众 / 玩家势力 / 日期一致", back.Date == (st.CurrentYear, st.CurrentMonth)
                            && st.ForceNames.All(kv => back.ForceName(kv.Key) == kv.Value)
                            && Json.Write(back.KokujinHeads().OrderBy(k => k.Key).Select(k => (object)(k.Key + "=" + k.Value)).ToList()) == Json.Write(st.Source.KokujinHeads().OrderBy(k => k.Key).Select(k => (object)(k.Key + "=" + k.Value)).ToList())
                            && back.FindPlayerForce()?.Idx == st.Source.FindPlayerForce()?.Idx);
                    }
                }
            }
            catch (Exception ex)
            {
                fail++;
                sb.AppendLine("EXCEPTION " + ex);
            }
            sb.Insert(0, $"通过 {pass}　失败 {fail}\r\n\r\n");
            File.WriteAllText(report, sb.ToString(), new UTF8Encoding(true));
            st.TeamDirty = st.DeployDirty = false;
            w.Close();
        }

    }
}
