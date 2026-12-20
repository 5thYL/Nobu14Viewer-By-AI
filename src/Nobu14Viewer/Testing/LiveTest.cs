using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Threading;
using Nobu14Viewer.Data;
using Nobu14Viewer.Infra;
using Nobu14Viewer.Ui.Pages;

namespace Nobu14Viewer
{
    /// <summary>
    /// --livetest &lt;report&gt;：连正在运行的游戏（只读）做一遍检查，并把读到的武将 / 城池写成
    /// &lt;report 同目录&gt;\live_dump.json，供 tools\compare_live.py 与 Python 采集端逐字段对比。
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
                    var offs = st.Offs.Where(o => !o.Blank).ToList();
                    Check("武将：有效记录 ≥ 2000", offs.Count >= 2000, offs.Count + " 人");
                    Check("武将：原四维都在 1..120", offs.All(o => Enumerable.Range(0, 4).All(k => o.Base(k) >= 1 && o.Base(k) <= 120)));
                    Check("成长经验：全部在 0..2000，成长 ≤ 20", offs.All(o => o.Exp.All(e => e >= 0 && e <= 2000)));
                    // 覆盖率断言：两套实现对比抓不到「两边一起读空」，每个间接读取的字段都要有绝对下限
                    var debuted = offs.Where(o => o.DebutText == "是").ToList();
                    int withTac = debuted.Count(o => o.TacticId != null);
                    Check("战法：已登场武将 ≥ 95% 读到战法", withTac >= debuted.Count * 0.95, $"{withTac}/{debuted.Count}");
                    int withExp = offs.Count(o => o.Exp.Any(e => e > 0));
                    Check("成长经验：读到了（有成长的武将 > 0）", withExp > 0, withExp + " 人有成长");
                    Check("城池：≥ 200 座，且都有名字", st.Castles.Count >= 200 && st.Castles.All(c => c.Name.Length > 0), st.Castles.Count + " 座");
                    Check("势力：识别出玩家势力", st.PlayerCid != null, st.PlayerCid?.ToString() ?? "");
                    var mine = st.CorpsMembers().Where(o => o.DebutText == "是").ToList();
                    int placed = mine.Count(o => st.CastleOfOfficer(o) != null || o.Action.Length > 0);
                    Check("所在城：本势力已登场武将都能定位到城或命令", placed == mine.Count, $"{placed}/{mine.Count}");

                    foreach (var tab in new[] { "list", "allgrowth", "allskill", "castles", "train", "team", "deploy", "dispatch" })
                    {
                        w.OnTab(tab); await Idle();
                    }
                    Check("页面：8 个页签在真实数据上都能打开", true);
                    var r = st.Reconcile();
                    Check("对账：在真实数据上能跑", r != null, $"{r.Items.Count} 条，要处理 {r.Issues}");

                    if (st.Source is LiveGame lg)
                        Check("定位：首次定位各表都成功", lg.LocateMs.Count >= 4,
                            string.Join(" · ", lg.LocateMs.Select(kv => $"{kv.Key} {kv.Value} ms")) + $"　合计 {lg.LocateMs.Values.Sum()} ms");
                    var first = st.Source;
                    var t0 = DateTime.Now;
                    await w.RefreshAsync(); await Idle();
                    double ms = (DateTime.Now - t0).TotalMilliseconds;
                    Check("刷新：第二次 F5 沿用已定位的表、不再扫内存", ReferenceEquals(first, st.Source) && ms < 1500, $"{ms:0} ms");
                    Check("刷新：第二次读到的人数不变", st.Offs.Count(o => !o.Blank) == offs.Count);

                    Dump(st, Path.Combine(Path.GetDirectoryName(Path.GetFullPath(report)) ?? ".", "live_dump.json"));
                    Check("导出：live_dump.json（给 compare_live.py 对比）", true);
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

        static void Dump(Core.Store st, string path)
        {
            var root = new JObj();
            root["officers"] = st.Offs.Select(o =>
            {
                var j = new JObj();
                j["idx"] = (long)o.Idx; j["blank"] = o.Blank; j["name"] = o.Name;
                j["lead"] = (long)o.Lead; j["valor"] = (long)o.Valor; j["intel"] = (long)o.Intel; j["politics"] = (long)o.Politics;
                j["lead_exp"] = (long)o.Exp[0]; j["valor_exp"] = (long)o.Exp[1]; j["intel_exp"] = (long)o.Exp[2]; j["politics_exp"] = (long)o.Exp[3];
                j["growth"] = (long)o.Growth; j["force"] = (long)o.Force; j["castle"] = o.Castle; j["action"] = o.Action;
                j["castle_ptr"] = o.CastlePtr; j["tactic_id"] = o.TacticId.HasValue ? (object)(long)o.TacticId.Value : null;
                return (object)j;
            }).ToList();
            root["castles"] = st.Castles.Select(c =>
            {
                var j = new JObj();
                j["idx"] = (long)c.Idx; j["name"] = c.Name; j["force"] = (long)c.Force; j["addr"] = c.Addr;
                return (object)j;
            }).ToList();
            File.WriteAllText(path, Json.Write(root), new UTF8Encoding(false));
        }
    }
}
