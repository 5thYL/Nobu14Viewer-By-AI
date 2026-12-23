using System;
using System.Collections.Generic;
using System.Linq;
using Nobu14Viewer.Data;
using Nobu14Viewer.Infra;

namespace Nobu14Viewer.Core
{
    /// <summary>
    /// 配队（存档 squads[]）：固定 id，供部署引用。
    /// 当前阵容（现在实际出征）· 目标阵容（最优组合）· 候补；人数都不限（游戏里一队通常 3 人，但不强制，方便自由规划）。
    /// 实际部署只认「当前 + 候补」（随配队整队部署）；目标只是规划，人可能还在别处练级，不进部署 / 待办。
    /// 规则：一个人只能在一个配队的当前里；在当前里就不能作为散将（见 Store.CheckJoin / CheckLoose）。
    /// </summary>
    public sealed class Squad
    {
        public readonly JObj Raw;
        public readonly List<int> Current, Target, Bench;

        public Squad(JObj raw)
        {
            Raw = raw ?? new JObj();
            Current = Store.Ints(Raw.Arr("current"));
            Target = Store.Ints(Raw.Arr("target"));
            Bench = Store.Ints(Raw.Arr("bench"));
        }

        public static Squad New(string id, string name)
        {
            var o = new JObj();
            o["id"] = id; o["name"] = name;
            return new Squad(o);
        }

        public string Id { get => Raw.Str("id"); set => Raw["id"] = value; }
        public string Name { get => Raw.Str("name"); set => Raw["name"] = value; }

        public List<int> Lineup(string which) => which == "target" ? Target : which == "bench" ? Bench : Current;
        public static string LineupText(string which) => which == "target" ? "目标阵容" : which == "bench" ? "候补" : "当前阵容";

        /// <summary>目标里有、当前还没有的人。</summary>
        public List<int> TargetPending() => Target.Where(x => !Current.Contains(x)).ToList();
        public IEnumerable<int> All() => Current.Concat(Target).Concat(Bench).Distinct();
        /// <summary>配队部署到城时一起去的人：当前 + 候补（不含只在目标里的人）。</summary>
        public IEnumerable<int> Deployed() => Current.Concat(Bench).Distinct();

        public JObj ToJson()
        {
            Raw["current"] = Current.Select(x => (object)(long)x).ToList();
            Raw["target"] = Target.Select(x => (object)(long)x).ToList();
            Raw["bench"] = Bench.Select(x => (object)(long)x).ToList();
            return Raw;
        }
    }

    /// <summary>一座城的部署计划（存档 deploy_plan["城序号"]）：挂哪些配队 + 哪些散将。</summary>
    public sealed class CastlePlan
    {
        public readonly List<string> Squads = new List<string>();
        public readonly List<int> Loose = new List<int>();
        public bool IsEmpty => Squads.Count == 0 && Loose.Count == 0;
    }

    public enum ReconKind { Ok, Moving, Off, Missing, Extra, Conflict, Away }

    /// <summary>核对结果的一条：计划 vs 游戏实际。</summary>
    public sealed class ReconItem
    {
        public ReconKind Kind;
        public int Idx;
        public Officer O;
        public Castle Plan, Actual;
        public Castle Dest;          // 正在移动去的城（命令「去 X」）；没在移动 = null
        /// <summary>人在外面时往哪座城走：移动的目的地，或者返回的所属城；在打仗、没在外面 = null。</summary>
        public Castle Toward => Dest ?? (O != null && O.Returning ? Actual : null);
        /// <summary>在外面做什么：「前往信貴山城」「出阵→石山御坊」。</summary>
        public string RoadText => Toward != null ? "前往" + Toward.Name : O?.UnitText ?? "";
        public Squad Squad;          // null = 散将 / 计划外
        public string Note = "";

        public string OwnerText => Squad != null ? Squad.Name : Kind == ReconKind.Extra ? "（不在计划内）" : "散将";
        public string Name => O?.Name ?? ("#" + Idx);

        public static string KindText(ReconKind k)
        {
            switch (k)
            {
                case ReconKind.Ok: return "已到位";
                case ReconKind.Moving: return "调动中";
                case ReconKind.Off: return "需调动";
                case ReconKind.Away: return "在途";
                case ReconKind.Missing: return "不可用";
                case ReconKind.Extra: return "计划外";
                default: return "冲突";
            }
        }
        public string StatusText => KindText(Kind);
        /// <summary>和计划不符（算进城池的未到位人数）。计划外只是提示：计划通常只写关键人物，其余守城的人不算偏差。</summary>
        public bool IsIssue => Kind == ReconKind.Off || Kind == ReconKind.Away || Kind == ReconKind.Missing || Kind == ReconKind.Conflict;
    }

    public sealed class Recon
    {
        public readonly List<ReconItem> Items = new List<ReconItem>();
        /// <summary>有计划位置的武将 → 其状态（冲突者也在这里）。</summary>
        public readonly Dictionary<int, ReconItem> Planned = new Dictionary<int, ReconItem>();
        /// <summary>城序号 → 该城需待办的条数。</summary>
        public readonly Dictionary<int, int> CastleIssues = new Dictionary<int, int>();
        public int Count(ReconKind k) => Items.Count(i => i.Kind == k);
        /// <summary>现在就能处理的（页签上的待办数）：在途的人要等抵达，不算。</summary>
        public int Issues => Items.Count(i => i.IsIssue && i.Kind != ReconKind.Away);
    }

    public sealed partial class Store
    {
        public List<Squad> Squads = new List<Squad>();
        string _activeId; Dictionary<int, CastlePlan> _plan = new Dictionary<int, CastlePlan>();
        public string ActiveSquadId { get => _activeId; set { if (_activeId == value) return; _activeId = value; Rev++; } }
        public Dictionary<int, CastlePlan> Plan { get => _plan; set { _plan = value; Rev++; } }

        internal static List<int> Ints(List<object> arr)
        {
            var l = new List<int>();
            foreach (var x in arr ?? new List<object>())
            {
                long v = Json.ToLong(x, long.MinValue);
                if (v != long.MinValue && !l.Contains((int)v)) l.Add((int)v);
            }
            return l;
        }

        // ======================= 读取 =======================
        void LoadSquads(JObj d)
        {
            Squads = new List<Squad>();
            foreach (var o in (d.Arr("squads") ?? new List<object>()).OfType<JObj>()) Squads.Add(new Squad(o));
            // id 补齐 / 去重
            var seen = new HashSet<string>();
            foreach (var s in Squads)
                if (string.IsNullOrEmpty(s.Id) || !seen.Add(s.Id)) { s.Id = NewSquadId(); seen.Add(s.Id); }
            if (Squads.Count == 0) Squads.Add(Squad.New(NewSquadId(), "配队 1"));
            ActiveSquadId = d.Str("active_squad", null);
            if (SquadById(ActiveSquadId) == null) ActiveSquadId = Squads[0].Id;
            TeamDirty = false;
        }

        void LoadDeployPlan(JObj d)
        {
            Plan = new Dictionary<int, CastlePlan>();
            var dp = d.Obj("deploy_plan") ?? new JObj();
            foreach (var k in dp.Keys)
            {
                if (!int.TryParse(k, out int cid) || !(dp[k] is JObj e)) continue;
                var p = new CastlePlan();
                foreach (var x in e.Arr("squads") ?? new List<object>())
                    if (x is string sid && SquadById(sid) != null && !p.Squads.Contains(sid) && SquadCastle(SquadById(sid)) == null) p.Squads.Add(sid);
                p.Loose.AddRange(Ints(e.Arr("loose")));
                if (!p.IsEmpty) Plan[cid] = p;
            }
            DeployDirty = false;
        }

        public string NewSquadId()
        {
            int n = 1;
            foreach (var s in Squads)
                if (s.Id != null && s.Id.StartsWith("s") && int.TryParse(s.Id.Substring(1), out int v)) n = Math.Max(n, v + 1);
            return "s" + n;
        }

        // ======================= 保存 =======================
        public bool PersistSquads()
        {
            bool ok = Persist(d =>
            {
                d["squads"] = Squads.Select(s => (object)s.ToJson()).ToList();
                d["active_squad"] = ActiveSquadId;
            });
            if (ok) TeamDirty = false;
            return ok;
        }

        public bool PersistDeployPlan()
        {
            bool wroteSquads = false;
            var dp = new JObj();
            foreach (var kv in Plan.OrderBy(k => k.Key))
            {
                if (kv.Value.IsEmpty) continue;
                var e = new JObj();
                e["squads"] = kv.Value.Squads.Select(x => (object)x).ToList();
                e["loose"] = kv.Value.Loose.Select(x => (object)(long)x).ToList();
                dp[kv.Key.ToString()] = e;
            }
            bool ok = Persist(d =>
            {
                d["deploy_plan"] = dp;
                // 部署引用了配队：文件里还没有配队（新用户的默认「配队 1」）时一起写入，避免 id 对不上
                if (d.Arr("squads") is List<object>) return;
                d["squads"] = Squads.Select(s => (object)s.ToJson()).ToList();
                d["active_squad"] = ActiveSquadId;
                wroteSquads = true;
            });
            if (ok) { DeployDirty = false; if (wroteSquads) TeamDirty = false; }
            return ok;
        }

        /// <summary>配队 + 部署一起存（界面上每次改动都走这里：立即保存，一步撤销）。</summary>
        public bool PersistPlan()
        {
            bool a = !TeamDirty || PersistSquads(), b = !DeployDirty || PersistDeployPlan();
            return a && b;
        }

        // ---- 保存点 ----
        // 每次改动都已经自动存盘，「保存」多做两件事：和磁盘上的文件核对一遍，把现在的配队和部署记成可以回来的一点。「重置」回到那一点。
        static readonly string[] PointKeys = { "squads", "deploy_plan" };
        Dictionary<string, string> _point;
        /// <summary>那一点的时间。<see cref="PointSaved"/> = 点「保存」记下的；否则是打开程序时的样子（从没点过「保存」）。写在文件里，关掉再打开还在。</summary>
        public DateTime PointAt { get; private set; }
        public bool PointSaved { get; private set; }
        /// <summary>有改动没写进文件（文件夹写不了、文件被占用）。</summary>
        public bool PlanUnsaved => TeamDirty || DeployDirty;

        void SetPoint(DateTime at, bool saved) { _point = PointKeys.ToDictionary(k => k, k => UserDataObj.Has(k) ? Json.Write(UserDataObj[k]) : null); PointAt = at; PointSaved = saved; }
        static DateTime Now() { var n = DateTime.Now; return n.AddTicks(-(n.Ticks % TimeSpan.TicksPerSecond)); }
        const string PointTime = "yyyy-MM-dd HH:mm:ss";

        void LoadPoint()
        {
            var f = UserData.LoadExtra(UserData.SavePointPath);
            if (f?.Arr("squads") != null && DateTime.TryParseExact(f.Str("at", ""), PointTime, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var at))
            { _point = PointKeys.ToDictionary(k => k, k => f.Has(k) ? Json.Write(f[k]) : null); PointAt = at; PointSaved = f.Str("by", "") != "open"; }
            else SetPoint(Now(), false);
        }

        internal void ReloadPoint() => LoadPoint();

        bool WritePoint(DateTime at, bool saved)
        {
            var f = new JObj(); f["at"] = at.ToString(PointTime, System.Globalization.CultureInfo.InvariantCulture); f["by"] = saved ? "save" : "open";
            foreach (var k in PointKeys)
            {
                if (saved) { if (UserDataObj.Has(k)) f[k] = UserDataObj[k]; }
                else if (_point[k] != null) f[k] = Json.Parse(_point[k]);
            }
            return UserData.SaveExtra(UserData.SavePointPath, f);
        }

        /// <summary>「保存」：不管有没有改动都和文件核对，不一致就写；存上了才记下这一点，并写进保存点文件。返回哪个文件没写进去，都好 = null。</summary>
        public string SavePoint()
        {
            if (!(PersistSquads() & PersistDeployPlan())) return UserData.DataPath;
            var now = Now();
            if (!WritePoint(now, true)) return UserData.SavePointPath;   // 旧的保存点还在，内存里也不换，免得重启前后对不上
            SetPoint(now, true);
            return null;
        }

        /// <summary>和保存点比，几个配队、几座城的部署不一样（增、删、改都算）。</summary>
        public (int squads, int castles) SincePoint()
        {
            var a = Json.Parse(_point["squads"] ?? "[]") as List<object> ?? new List<object>();
            var was = a.OfType<JObj>().GroupBy(o => o.Str("id", "")).ToDictionary(g => g.Key, g => Json.Write(g.First()));
            var now = (UserDataObj.Arr("squads") ?? new List<object>()).OfType<JObj>().GroupBy(o => o.Str("id", "")).ToDictionary(g => g.Key, g => Json.Write(g.First()));
            int Diff(Dictionary<string, string> x, Dictionary<string, string> y) => x.Keys.Union(y.Keys).Count(k => !x.TryGetValue(k, out var p) || !y.TryGetValue(k, out var q) || p != q);
            Dictionary<string, string> Castles(JObj o) => o == null ? new Dictionary<string, string>() : o.Keys.ToDictionary(k => k, k => Json.Write(o[k]));
            int squads = Diff(was, now);
            if (squads == 0 && !was.Keys.SequenceEqual(now.Keys)) squads = 1;   // 只挪了次序
            return (squads, Diff(Castles(Json.Parse(_point["deploy_plan"] ?? "{}") as JObj), Castles(UserDataObj.Obj("deploy_plan"))));
        }

        /// <summary>「重置」：配队和部署回到保存点，别的（标记、定位、培养、区块规划）不动。算一步，能撤销。</summary>
        public bool ResetToPoint()
        {
            var active = ActiveSquadId;
            _stepOpen = false;   // 单独算一步，不和紧挨着的上一次改动并在一起
            if (!Persist(d => { foreach (var k in PointKeys) if (_point[k] == null) d.Remove(k); else d[k] = Json.Parse(_point[k]); })) return false;
            LoadSquads(UserDataObj); LoadDeployPlan(UserDataObj);
            if (SquadById(active) != null) ActiveSquadId = active;
            return true;
        }

        public void ResetSquadsFromDisk()
        {
            var d = FileData();
            UserDataObj = d;
            LoadMarks(d);
            LoadSquads(d);
            // 配队变了，部署里引用不到的配队要剔掉
            foreach (var p in Plan.Values) p.Squads.RemoveAll(id => SquadById(id) == null);
        }

        public void ResetDeployPlanFromDisk()
        {
            var d = FileData();
            LoadCastlePlan(d);
            LoadDeployPlan(d);
        }

        // ======================= 查询 / 编辑 =======================
        public Squad SquadById(string id) => id == null ? null : Squads.FirstOrDefault(s => s.Id == id);

        public Squad ActiveSquad
        {
            get
            {
                var s = SquadById(ActiveSquadId);
                if (s == null)
                {
                    if (Squads.Count == 0) Squads.Add(Squad.New(NewSquadId(), "配队 1"));
                    s = Squads[0];
                    ActiveSquadId = s.Id;
                }
                return s;
            }
        }

        /// <summary>配队部署在哪座城（城序号）；没部署 = null。</summary>
        public int? SquadCastle(Squad s)
        {
            if (s == null) return null;
            foreach (var kv in Plan) if (kv.Value.Squads.Contains(s.Id)) return kv.Key;
            return null;
        }

        public CastlePlan PlanOf(int castleIdx)
        {
            if (!Plan.TryGetValue(castleIdx, out var p)) Plan[castleIdx] = p = new CastlePlan();
            return p;
        }

        /// <summary>把配队挂到某城（一个配队只能在一座城：从原城撤下）。返回原城序号。</summary>
        public int? PlaceSquad(Squad s, int castleIdx)
        {
            var from = SquadCastle(s);
            if (from == castleIdx) return from;
            if (from.HasValue) Plan[from.Value].Squads.Remove(s.Id);
            PlanOf(castleIdx).Squads.Add(s.Id);
            DeployDirty = true;
            return from;
        }

        public void UnplaceSquad(Squad s)
        {
            foreach (var p in Plan.Values) if (p.Squads.Remove(s.Id)) DeployDirty = true;
        }

        public void DeleteSquad(Squad s)
        {
            Squads.Remove(s);
            foreach (var p in Plan.Values) if (p.Squads.Remove(s.Id)) DeployDirty = true;
            TeamDirty = true;
        }

        public Castle CastleByIdx(int idx) => _castleByIdx.TryGetValue(idx, out var c) ? c : null;
        string AbsentNote(Officer o)
        {
            switch (o.Status)
            {
                case OfficerStatus.Captive: case OfficerStatus.Hostage: return HeldNote(o);
                case OfficerStatus.Unborn: case OfficerStatus.Child: return $"未元服（{o.DebutText} 年）";
                case OfficerStatus.Princess: return "公主，不能部署";
                case OfficerStatus.Unfound: return "尚未发现";
                default: return o.Bonus ? "特典武将，本局未启用" : o.DebutText == "已故" ? $"已故（{o.Death} 年）" : "不在本局";
            }
        }
        /// <summary>他所在的部队在干什么：去打其他势力的城、已经在打、在回来的路上。</summary>
        string UnitText(Officer o)
        {
            var to = CastleByIdx(o.UnitTo); if (to == null) return "出阵";
            if (!o.UnitHalt) return to.Idx == o.CastleIdx ? "出阵返回" : "出阵→" + to.Name;
            return (ByIdx.TryGetValue(o.UnitLead, out var who) && who.Force != to.Force ? "攻打" : "出阵在") + to.Name;
        }
        /// <summary>谁抓着他：跟着部队走的写大将，囚于城里的写那座城的势力。</summary>
        string HeldBy(Officer o) => ByIdx.TryGetValue(o.UnitLead, out var who) ? who.Name : CastleOfOfficer(o) is Castle c && c.Force >= 0 ? ForceLabel(c.Force) : "其他势力";
        /// <summary>俘虏、人质的完整说明：「被北条家的北条氏綱俘虏，部队属小田原城，出阵在富士吉田城」；不是 = 空。</summary>
        public string HeldNote(Officer o)
        {
            if (!o.Held) return "";
            var c = CastleOfOfficer(o); bool unit = ByIdx.TryGetValue(o.UnitLead, out var who);
            string by = unit ? ForceLabel(who.Force) + "的" + who.Name : HeldBy(o);
            return (o.Status == OfficerStatus.Hostage ? $"在{by}为人质" : $"被{by}俘虏") + (c == null ? "" : unit ? $"，部队属{c.Name}，{o.UnitText}" : "，囚于" + c.Name);
        }
        /// <summary>自己的城还没有部署时写的字：地图「部署」图层、各张表的部署列、城的卡片都用它。</summary>
        public const string NoPlan = "无";
        /// <summary>
        /// 地图上写的部署：配队名和散将人数，「三好 +1 | 2散」。all = 配队全写出来（「部署」图层），否则只写第一支，+N = 其余几支。bad = 有人未到位。
        /// </summary>
        public (string text, bool bad) DeployTag(Castle c, Recon r, bool all)
        {
            if (!Plan.TryGetValue(c.Idx, out var p) || p.IsEmpty) return ("", false);
            var l = p.Squads.Select(SquadById).Where(s => s != null).ToList();
            var t = l.Count == 0 ? "" : all ? string.Join("、", l.Select(s => s.Name)) : l[0].Name + (l.Count > 1 ? $" +{l.Count - 1}" : "");
            if (p.Loose.Count > 0) t += (t.Length > 0 ? " | " : "") + p.Loose.Count + "散";
            return (t, l.SelectMany(s => s.Deployed()).Concat(p.Loose).Any(i => r.Planned.TryGetValue(i, out var it) && it.IsIssue));
        }
        /// <summary>待在这座城的浪人（没有势力，自己的城里的可以登用）。</summary>
        public List<Officer> RoninAt(Castle c) => c.Officers.Select(i => ByIdx[i]).Where(o => o.Status == OfficerStatus.Ronin).ToList();
        /// <summary>这座城（和它的部队）关着的俘虏、人质；ours = 只看自己家的人。</summary>
        public List<Officer> HeldAt(Castle c, bool ours = false) => c.Officers.Select(i => ByIdx.TryGetValue(i, out var o) ? o : null).Where(o => o != null && o.Held && (!ours || o.Force == PlayerCid && c.Force != PlayerCid)).ToList();
        public Castle CastleOfOfficer(Officer o) => o != null && _castleByIdx.TryGetValue(o.CastleIdx, out var c) ? c : null;

        public HashSet<int> InAnySquad() { var s = new HashSet<int>(); foreach (var q in Squads) s.UnionWith(q.All()); return s; }

        /// <summary>武将的计划位置：(城序号, 所属配队或 null=散将)。可能多个 = 冲突。</summary>
        public List<(int castle, Squad squad)> PlacesOf(int idx)
        {
            if (_reading > 0) return (_places ?? (_places = AllPlaces())).TryGetValue(idx, out var hit) ? hit : _nowhere;
            var l = new List<(int, Squad)>();
            foreach (var kv in Plan)
            {
                foreach (var sid in kv.Value.Squads)
                {
                    var s = SquadById(sid);
                    if (s != null && (s.Current.Contains(idx) || s.Bench.Contains(idx))) l.Add((kv.Key, s));   // = Deployed().Contains，但不用每次建去重集合
                }
                if (kv.Value.Loose.Contains(idx)) l.Add((kv.Key, null));
            }
            return l;
        }
        /// <summary>他在哪些配队里；只读着画一页时用现成的索引。</summary>
        public IEnumerable<Squad> TeamsOf(int idx)
        {
            if (_reading == 0) return Squads;
            if (_teams == null) { _teams = new Dictionary<int, List<Squad>>(); foreach (var s in Squads) foreach (int i in s.All()) { if (!_teams.TryGetValue(i, out var l)) _teams[i] = l = new List<Squad>(); l.Add(s); } }
            return _teams.TryGetValue(idx, out var t) ? t : Enumerable.Empty<Squad>();
        }
        Dictionary<int, List<Squad>> _teams;
        static readonly List<(int, Squad)> _nowhere = new List<(int, Squad)>(); int _reading; Dictionary<int, List<(int castle, Squad squad)>> _places;
        /// <summary>
        /// 只读着画一页：里面不会改数据，「谁部署在哪」先一次列好，不用每个人都把全部城和配队翻一遍。用 using 包住，出来就作废。
        /// </summary>
        public IDisposable Reading() { _reading++; return new Done(this); }
        sealed class Done : IDisposable { Store _s; public Done(Store s) { _s = s; } public void Dispose() { if (_s == null) return; if (--_s._reading == 0) { _s._places = null; _s._teams = null; } _s = null; } }
        Dictionary<int, List<(int castle, Squad squad)>> AllPlaces()
        {
            var all = new Dictionary<int, List<(int, Squad)>>(); void Put(int who, int castle, Squad s) { if (!all.TryGetValue(who, out var l)) all[who] = l = new List<(int, Squad)>(); l.Add((castle, s)); }
            foreach (var kv in Plan)
            {
                foreach (var s in kv.Value.Squads.Select(SquadById)) if (s != null) foreach (int i in s.Current.Concat(s.Bench).Distinct()) Put(i, kv.Key, s);
                foreach (int i in kv.Value.Loose.Distinct()) Put(i, kv.Key, null);
            }
            return all;
        }

        /// <summary>
        /// 部署页「已标记武将」变暗的人（不能 / 不必再作为散将加入）：
        /// 任何配队的当前（包括没部署的配队；在当前里就不能当散将）、已部署配队的候补、已经是散将的人。
        /// 只在目标里、或只是没部署配队的候补，不算。
        /// </summary>
        public HashSet<int> InAnyPlan()
        {
            var set = new HashSet<int>();
            foreach (var q in Squads) set.UnionWith(q.Current);
            foreach (var kv in Plan)
            {
                set.UnionWith(kv.Value.Loose);
                foreach (var sid in kv.Value.Squads) { var s = SquadById(sid); if (s != null) set.UnionWith(s.Deployed()); }
            }
            return set;
        }

        /// <summary>
        /// 配队页「已标记武将」变暗的人，随「加入到」变（只是提示，真正拦截的是 CheckJoin）：
        /// 加入当前 = 任何配队的当前 / 候补 + 散将（散将不能进当前）；加入目标 = 任何配队的目标 / 候补；
        /// 加入候补 = 任何配队的当前 / 目标 / 候补 + 散将。
        /// </summary>
        public HashSet<int> TeamStrike(string dest)
        {
            var set = new HashSet<int>();
            foreach (var q in Squads)
            {
                set.UnionWith(q.Bench);
                if (dest != "target") set.UnionWith(q.Current);
                if (dest != "current") set.UnionWith(q.Target);
            }
            if (dest != "target") foreach (var p in Plan.Values) set.UnionWith(p.Loose);
            return set;
        }

        /// <summary>武将作为散将部署在哪座城（城序号）；不是散将 = null。</summary>
        public int? LooseCastle(int idx)
        {
            foreach (var kv in Plan) if (kv.Value.Loose.Contains(idx)) return kv.Key;
            return null;
        }

        string CastleNameOf(int ci) => CastleByIdx(ci)?.Name ?? "城#" + ci;

        /// <summary>能否把武将加入某配队的某阵容；不能则返回原因（null = 可以）。</summary>
        public string CheckJoin(Squad s, string dest, int idx)
        {
            if (dest == "target") return null;
            if (dest == "current")
            {
                var other = Squads.FirstOrDefault(q => q != s && q.Current.Contains(idx));
                if (other != null) return $"已在「{other.Name}」的当前阵容（每人只能编入一个当前阵容）";
            }
            var lc = LooseCastle(idx);
            if (lc.HasValue && (dest == "current" || SquadCastle(s).HasValue))
                return $"已作为散将部署在 {CastleNameOf(lc.Value)}（请先在「部署」页移出）";
            return null;
        }

        /// <summary>能否把武将作为散将加入（城序号 castleIdx）；不能则返回原因（null = 可以）。</summary>
        public string CheckLoose(int idx, int castleIdx)
        {
            var cur = Squads.FirstOrDefault(q => q.Current.Contains(idx));
            if (cur != null) return $"在「{cur.Name}」的当前阵容里，不能作为散将";
            foreach (var kv in Plan)
                foreach (var sid in kv.Value.Squads)
                    if (SquadById(sid) is Squad q && q.Bench.Contains(idx))
                        return $"是「{q.Name}」的候补，已随配队部署在 {CastleNameOf(kv.Key)}";
            return null;
        }

        /// <summary>正在搬去的城；出阵、被俘跟着部队走的不算（移动中所属城池不变，到了才变，待办要按目的地判断）。</summary>
        public Castle DestOf(Officer o)
        {
            return o == null ? null : CastleByIdx(o.DestIdx);
        }

        // ======================= 对账 =======================
        bool Mine(Officer o) => PlayerCid == null || o.Force == PlayerCid;

        /// <summary>
        /// 计划（部署）对照游戏实际：谁在该在的城、谁调动中、谁跑偏了、谁是计划外的。
        /// 只管实际部署的人（已部署配队的当前 + 候补、散将），目标阵容不进待办。
        /// 判断按「目的地优先」：命令是「去 X」时按 X 算（所属城池要到了才变）。
        /// </summary>
        public Recon Reconcile()
        {
            var r = new Recon();
            var byIdx = _castleByIdx;
            string CName(int ci) => byIdx.TryGetValue(ci, out var c) ? c.Name : "城#" + ci;

            // 1) 每个有计划位置的武将
            var planned = new Dictionary<int, List<(int castle, Squad squad)>>();
            foreach (var kv in Plan)
            {
                foreach (var sid in kv.Value.Squads)
                {
                    var s = SquadById(sid);
                    if (s == null) continue;
                    foreach (var idx in s.Deployed()) Add(idx, kv.Key, s);
                }
                foreach (var idx in kv.Value.Loose) Add(idx, kv.Key, null);
            }
            void Add(int idx, int ci, Squad s)
            {
                if (!planned.TryGetValue(idx, out var l)) planned[idx] = l = new List<(int, Squad)>();
                if (!l.Any(x => x.castle == ci && x.squad == s)) l.Add((ci, s));
            }

            foreach (var kv in planned)
            {
                ByIdx.TryGetValue(kv.Key, out var o);
                var places = kv.Value;
                var first = places[0];
                var it = new ReconItem { Idx = kv.Key, O = o, Squad = first.squad, Plan = byIdx.TryGetValue(first.castle, out var pc) ? pc : null, Actual = CastleOfOfficer(o), Dest = DestOf(o) };
                if (places.Select(p => p.castle).Distinct().Count() > 1)
                {
                    it.Kind = ReconKind.Conflict;
                    it.Note = "同时计划在：" + string.Join("、", places.Select(p => CName(p.castle) + (p.squad != null ? "（" + p.squad.Name + "）" : "（散将）")));
                }
                else if (o == null) { it.Kind = ReconKind.Missing; it.Note = "找不到这名武将"; }
                else if (!Mine(o)) { it.Kind = ReconKind.Missing; it.Note = o.Force < 0 ? "已不属于任何势力" : "现属 " + o.CorpsLabel; }
                else if (!o.InPlay) { it.Kind = ReconKind.Missing; it.Note = AbsentNote(o); }
                else if (it.Dest != null && it.Plan != null && it.Dest.Idx == it.Plan.Idx) { it.Kind = ReconKind.Moving; it.Note = "正在前往，抵达后即到位"; }
                else if (it.Dest != null)
                {
                    it.Kind = ReconKind.Away;
                    it.Note = $"正在前往 {it.Dest.Name}，计划在 {CName(first.castle)}" + (it.Actual != null && it.Plan != null && it.Actual.Idx == it.Plan.Idx ? "（会离开计划城）" : "");
                }
                else if (it.Actual != null && it.Plan != null && it.Actual.Idx == it.Plan.Idx) it.Kind = ReconKind.Ok;
                else if (o.OnRoad)   // 返回、出阵：人在外面，回到所属城以前调不动
                {
                    it.Kind = ReconKind.Away;
                    it.Note = (it.Toward != null ? "正在前往 " + it.Toward.Name : o.ActionText) + $"，计划在 {CName(first.castle)}";
                }
                else
                {
                    it.Kind = ReconKind.Off;
                    it.Note = it.Actual != null ? $"从 {it.Actual.Name} 调往 {CName(first.castle)}" : $"调往 {CName(first.castle)}";
                    if (!o.Free) it.Note += "（当前命令：" + o.ActionText + "）";
                }
                r.Items.Add(it);
                r.Planned[kv.Key] = it;
                if (it.IsIssue) foreach (var ci in places.Select(p => p.castle).Distinct()) Bump(ci);
            }

            // 2) 规则校验：一个人只能在一个当前；在当前里就不能当散将（配队没部署也算）
            foreach (var idx in Squads.SelectMany(q => q.Current).Distinct())
            {
                var curs = Squads.Where(q => q.Current.Contains(idx)).ToList();
                var lc = LooseCastle(idx);
                if (curs.Count < 2 && !lc.HasValue) continue;
                var why = (curs.Count >= 2 ? "同时编入多个当前阵容：" + string.Join("、", curs.Select(q => q.Name)) : "在「" + curs[0].Name + "」的当前阵容里，又是 " + CName(lc.Value) + " 的散将");
                if (r.Planned.TryGetValue(idx, out var ex))
                {
                    if (ex.Kind != ReconKind.Conflict) { ex.Kind = ReconKind.Conflict; ex.Note = why; foreach (var ci in planned[idx].Select(p => p.castle).Distinct()) Bump(ci); }
                    continue;
                }
                ByIdx.TryGetValue(idx, out var o);
                var it = new ReconItem { Kind = ReconKind.Conflict, Idx = idx, O = o, Squad = curs[0], Actual = CastleOfOfficer(o), Dest = DestOf(o), Note = why };
                r.Items.Add(it);
                r.Planned[idx] = it;
            }

            // 3) 计划外：只看做过计划的城；按目的地算——正在离开的人不算在这里，正在赶来的人算
            var coming = Offs.Select(o => (o, to: DestOf(o))).Where(x => x.to != null).ToLookup(x => x.to.Idx, x => x.o.Idx);
            foreach (var kv in Plan)
            {
                if (kv.Value.IsEmpty || !byIdx.TryGetValue(kv.Key, out var c)) continue;
                var here = c.Officers.Where(i => ByIdx.TryGetValue(i, out var oo) && (DestOf(oo) == null || DestOf(oo).Idx == c.Idx))
                    .Concat(coming[c.Idx]).Distinct();
                foreach (var idx in here)
                {
                    if (!ByIdx.TryGetValue(idx, out var o) || !o.InPlay || !Mine(o)) continue;
                    if (planned.TryGetValue(idx, out var pl) && pl.Any(p => p.castle == kv.Key)) continue;
                    var it = new ReconItem { Kind = ReconKind.Extra, Idx = idx, O = o, Plan = c, Actual = CastleOfOfficer(o), Dest = DestOf(o) };
                    string onWay = it.Dest != null ? "正调动至此，" : "";
                    if (pl != null) { it.Squad = pl[0].squad; it.Note = onWay + "计划在 " + CName(pl[0].castle); }
                    else it.Note = onWay + (o.Free || it.Dest != null ? "不在计划内" : "不在计划内（当前命令：" + o.ActionText + "）");
                    r.Items.Add(it);
                }
            }

            return r;

            void Bump(int ci) => r.CastleIssues[ci] = (r.CastleIssues.TryGetValue(ci, out var n) ? n : 0) + 1;
        }

        /// <summary>计划把他部署到哪座城（没部署 = null），在那里或正在去 = there。所有武将表的「编制」列都用这个。</summary>
        public (Castle castle, bool there) DeployOf(Officer o)
        {
            if (o == null) return (null, false);
            var l = PlacesOf(o.Idx);
            if (l.Count == 0) return (null, false);
            var c = CastleByIdx(l[0].castle);
            return (c, c != null && (DestOf(o) ?? CastleOfOfficer(o))?.Idx == c.Idx);
        }

        /// <summary>武将在计划里的一句话。配队名和「候补」之间不用间隔点：夹在两个汉字中间看着像删除线。</summary>
        /// <param name="except">正在看的那支队：不写它，只写此外还在哪。</param>
        public string PlanText(Officer o, Squad except = null)
        {
            var parts = new List<string>();
            foreach (var s in TeamsOf(o.Idx))
            {
                if (except != null && s.Id == except.Id) continue;
                if (s.Current.Contains(o.Idx)) parts.Add(s.Name + " 当前" + (s.Target.Contains(o.Idx) ? "+目标" : ""));
                else if (s.Target.Contains(o.Idx)) parts.Add(s.Name + " 目标");
                else if (s.Bench.Contains(o.Idx)) parts.Add(s.Name + " 候补");
            }
            if (PlacesOf(o.Idx).Any(x => x.Item2 == null)) parts.Add("散将");
            return string.Join("、", parts);
        }
    }
}
