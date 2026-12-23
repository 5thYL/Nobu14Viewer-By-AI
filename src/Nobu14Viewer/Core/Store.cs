using System;
using System.Collections.Generic;
using System.Linq;
using Nobu14Viewer.Data;
using Nobu14Viewer.Infra;

namespace Nobu14Viewer.Core
{
    public sealed class CorpsItem
    {
        /// <summary>null = 全部势力；-1 = 无势力；其余 = 势力序号。</summary>
        public int? Key;
        public string Label = "";
        public int Count;
        public override string ToString() => Label;
    }

    /// <summary>刷新结果（后台线程算好，UI 线程一次性提交）。</summary>
    public sealed class Snapshot
    {
        public IGameSource Source;
        public List<Officer> Offs;
        public List<Castle> Castles;
        public Dictionary<int, string> ForceNames;
        public PlayerForce GamePlayer;
        public int CurrentYear, CurrentMonth;
        public GameTables Tables;
        public WorldMap Map;
    }

    /// <summary>
    /// 应用状态：游戏数据 + 派生显示值 + 用户数据（标记 / 配队 / 前线后方 / 部署计划）。
    /// </summary>
    public sealed partial class Store
    {
        /// <summary>专长 / 成长类型 / 战法（由数据源的 GameTables 生成；没连上游戏也没开快照时是空的）。</summary>
        public StaticData S { get; private set; } = new StaticData(GameTables.Empty);
        /// <summary>数据源读到的原始三张表（导出快照用）。</summary>
        public GameTables Tables { get; private set; } = GameTables.Empty;
        GameTables _raw;   // 上面那份是从它换成简体的；数据源没换就不重做

        public IGameSource Source;
        public List<Officer> Offs = new List<Officer>();
        public Dictionary<int, Officer> ByIdx = new Dictionary<int, Officer>();
        public List<Castle> Castles = new List<Castle>();
        Dictionary<string, Castle> _castleById = new Dictionary<string, Castle>();
        Dictionary<int, Castle> _castleByIdx = new Dictionary<int, Castle>();
        /// <summary>城名 → 城（命令「去 X」只有名字）。同名的不收：宁可认不出，也不认错。</summary>
        public Dictionary<int, string> ForceNames = new Dictionary<int, string>();
        public int CurrentYear, CurrentMonth;

        public List<CorpsItem> CorpsList = new List<CorpsItem>();
        int? _corps;
        public int? CurCorps { get => _corps; set { _corps = value; Rev++; } }
        /// <summary>
        /// 数据的版本：读档、刷新、换势力、标记、配队、部署……界面上看得到的任何改动都会让它变。
        /// 没变就说明上次画的还是对的，切回那一页直接显示，不用重算（PageBase.Current）。改了内存就一定会存盘，所以加在 Persist 里就不会漏。
        /// </summary>
        public int Rev { get; private set; }
        public int? PlayerCid;
        public string PlayerSrc;      // "saved" / "game" / null
        PlayerForce _gamePlayer;

        // ---- 用户数据 ----
        public JObj UserDataObj;
        public HashSet<int> Marked = new HashSet<int>();
        public bool TeamDirty;
        public HashSet<int> FrontIds = new HashSet<int>();
        public HashSet<int> RearIds = new HashSet<int>();
        public bool DeployDirty;

        // 区块自动规划的两个选项：所有城共用，改了立即保存（存档键 "district_options"，全是默认值时不写这个键）
        /// <summary>铁炮、基督教已经传入（铁砲锻造、教会、大圣堂能建）。</summary>
        public bool PlanGated = true;
        /// <summary>兵舍不超过石高：游戏里兵舍的值最高到石高的值，除非开了特殊政策。</summary>
        public bool PlanLink;

        void LoadPlanOptions(JObj d)
        {
            var o = d.Obj("district_options") ?? new JObj();
            PlanGated = o.Bool("gated", true);
            PlanLink = o.Bool("barrack_le_koku", false);
        }

        public bool PersistPlanOptions() { StartPeaks(); return Persist(WritePlanOptions); }
        void WritePlanOptions(JObj d)
        {
            if (PlanGated && !PlanLink) { d.Remove("district_options"); return; }
            var o = new JObj();
            o["gated"] = PlanGated; o["barrack_le_koku"] = PlanLink;
            d["district_options"] = o;
        }

        public Store()
        {
            UserDataObj = UserData.Load();
            LoadMarks(UserDataObj);
            LoadCastlePlan(UserDataObj);
            LoadSquads(UserDataObj);
            LoadDeployPlan(UserDataObj);
            LoadPoint(); LoadHistory();
            LoadTraining(UserDataObj);
            LoadPlanOptions(UserDataObj);
            LoadPlotPlans(UserDataObj);
        }

        // ======================= 刷新 =======================
        /// <summary>后台线程：打开数据源并读出全部数据。哪张表读不到就整个报错，不拿空的顶上（空城池列表会被当成真的）。</summary>
        public static Snapshot ReadAll(Func<IGameSource> open)
        {
            var src = open();
            var offs = src.Officers();
            var heads = src.KokujinHeads();
            foreach (var o in offs) o.Kokujin = heads.TryGetValue(o.Idx, out var k) ? k : "";
            var castles = src.Castles();
            var names = offs.Select(o => o.Force).Concat(castles.Select(c => c.Force)).Where(f => f >= 0).Distinct().ToDictionary(f => f, f => src.ForceName(f));
            var pf = src.FindPlayerForce();
            var tables = src.Tables();
            var map = src.Map();
            return new Snapshot { Source = src, Offs = offs, Castles = castles, ForceNames = names, GamePlayer = pf, CurrentYear = src.Date.year, CurrentMonth = src.Date.month, Tables = tables, Map = map };
        }

        /// <summary>UI 线程：提交刷新结果并重算派生值。</summary>
        public void Commit(Snapshot snap)
        {
            if (Source != null && !ReferenceEquals(Source, snap.Source)) { try { Source.Dispose(); } catch { } }
            Source = snap.Source; Rev++;
            if (!ReferenceEquals(_raw, snap.Tables))   // 三张表是静态的：数据源没换就沿用，F5 不重建
            {
                _raw = snap.Tables; Tables = (_raw ?? GameTables.Empty).ToHans();
                S = new StaticData(Tables);
                if (Tables.Params != null) { DevPlan.ExtendCost = Tables.Params.Extend; DevPlan.RezoneCost = Tables.Params.Rezone; }
            }
            foreach (var d in snap.Castles.SelectMany(c => c.Districts)) { d.Facility = Hans.FromHant(d.Facility); d.Building = Hans.FromHant(d.Building); d.Resource = Hans.FromHant(d.Resource); }
            Offs = snap.Offs;
            ForceNames = snap.ForceNames;
            _gamePlayer = snap.GamePlayer;
            CurrentYear = snap.CurrentYear; CurrentMonth = snap.CurrentMonth;

            ByIdx = new Dictionary<int, Officer>();
            foreach (var o in Offs)
            {
                ByIdx[o.Idx] = o;
            }
            foreach (var o in Offs)
            {
                o.GrowthName = S.GrowthName(o.Growth);
                o.TacticName = TacticName(o);
                if (o.TacticName.Length == 0) o.TacticName = "—";
                o.DebutText = DebutOf(o);
                o.CorpsLabel = !string.IsNullOrEmpty(o.Kokujin) ? o.Kokujin : ForceLabel(o.Force);
            }

            // 玩家势力：用户指定(★) 优先，否则读游戏内存
            var groups = Groups();
            int? saved = SavedPlayerCid();
            PlayerSrc = null; PlayerCid = null;
            if (saved.HasValue && groups.ContainsKey(saved.Value)) { PlayerCid = saved; PlayerSrc = "saved"; }
            else if (_gamePlayer != null && groups.ContainsKey(_gamePlayer.Idx)) { PlayerCid = _gamePlayer.Idx; PlayerSrc = "game"; }
            RebuildCorps(resetSelection: true);

            // 城池 + 城内武将 + 本地计划
            Castles = snap.Castles;
            _castleById = new Dictionary<string, Castle>();
            _castleByIdx = new Dictionary<int, Castle>();
            var byCastle = new Dictionary<int, List<int>>();
            foreach (var o in Offs)
                if (o.CastleIdx >= 0 && o.Status != OfficerStatus.Absent)   // 没启用的特典也挂着城，但人不在本局
                {
                    if (!byCastle.TryGetValue(o.CastleIdx, out var l)) byCastle[o.CastleIdx] = l = new List<int>();
                    l.Add(o.Idx);
                }
            foreach (var c in Castles)
            {
                _castleById[c.Id] = c;
                _castleByIdx[c.Idx] = c;
                c.Officers = byCastle.TryGetValue(c.Idx, out var l) ? l : new List<int>();
                c.NOfficers = c.Officers.Count(i => ByIdx.TryGetValue(i, out var o) && o.InPlay && o.Force == c.Force);
            }
            foreach (var o in Offs.Where(o => o.UnitLead >= 0)) o.UnitText = UnitText(o);
            foreach (var o in Offs.Where(o => o.Held)) o.HeldText = HeldBy(o) is var by && o.Status == OfficerStatus.Hostage ? "人质 · " + by : "被俘 · " + by;
            BuildGeo(snap.Map);
        }

        int? SavedPlayerCid()
        {
            var v = UserDataObj["player_cid"];
            if (v == null || (v is string s && s.Length == 0)) return null;
            long l = Json.ToLong(v, long.MinValue);
            return l == long.MinValue ? (int?)null : (int)l;
        }

        // ======================= 派生显示值 =======================
        /// <summary>
        /// 「登场」列。只看游戏自己记的身份（Officer.Status），不拿元服年和今年比：到了年份未元服、早死、没进这局的都会比错。
        /// 不在的三种分开写：特典没启用；没年已过；其余（这局没安排他，或者提前退场了）。
        /// </summary>
        string DebutOf(Officer o)
        {
            switch (o.Status)
            {
                case OfficerStatus.Serving: return "是";
                case OfficerStatus.Ronin: return "浪人";
                case OfficerStatus.Captive: return "俘虏";
                case OfficerStatus.Hostage: return "人质";
                case OfficerStatus.Princess: return "公主";
                case OfficerStatus.Unfound: return "未发现";
                case OfficerStatus.Unborn: case OfficerStatus.Child: return o.Debut.ToString();
                default: return o.Bonus ? "未启用" : o.Death < CurrentYear ? "已故" : "不在";
            }
        }

        static readonly string[] DebutOrder = { "不在", "已故", "未启用", "未发现", "公主", "人质", "俘虏", "浪人", "是" };
        public long DebutSortKey(string s) => long.TryParse(s, out var y) ? 10000 - y : 20000 + Array.IndexOf(DebutOrder, s);

        string TacticName(Officer o)
        {
            return o.TacticId.HasValue && S.TacticById.TryGetValue(o.TacticId.Value, out var nm) ? nm ?? "" : "";
        }

        /// <summary>武将详情第二行用的 生 / 没年（动态武将用内存值兜底，占位年份不显示）。</summary>
        public int MetaYear(Officer o, bool birth)
        {
            if (o.Bonus) return 0;
            return birth ? o.Birth : o.Death;
        }

        public string ForceLabel(int fid) => fid < 0 ? "—" : (ForceNames.TryGetValue(fid, out var n) ? n : "#" + fid);

        // ======================= 势力下拉 =======================
        Dictionary<int, List<Officer>> Groups()
        {
            var g = new Dictionary<int, List<Officer>>();
            foreach (var o in Offs)
                if (o.Force >= 0)
                {
                    if (!g.TryGetValue(o.Force, out var l)) g[o.Force] = l = new List<Officer>();
                    l.Add(o);
                }
            return g;
        }

        public void RebuildCorps(bool resetSelection)
        {
            var groups = Groups();
            string FLabel(int fid) => ForceNames.TryGetValue(fid, out var n) ? n : "势力" + fid;
            var list = new List<CorpsItem>();
            if (PlayerCid.HasValue && groups.ContainsKey(PlayerCid.Value))
            {
                var ms = groups[PlayerCid.Value];
                list.Add(new CorpsItem { Key = PlayerCid, Label = $"{FLabel(PlayerCid.Value)}　{ms.Count} 人", Count = ms.Count });
            }
            foreach (var kv in groups.OrderByDescending(x => x.Value.Count))
            {
                if (kv.Key == PlayerCid) continue;
                if (list.Count >= 41) break;
                list.Add(new CorpsItem { Key = kv.Key, Label = $"{FLabel(kv.Key)}　{kv.Value.Count} 人", Count = kv.Value.Count });
            }
            int nNone = NoForceMembers().Count;
            int nAll = groups.Values.Sum(v => v.Count) + nNone;
            var all = new CorpsItem { Key = null, Label = $"全部势力　{nAll} 人", Count = nAll };
            if (PlayerCid == null) list.Insert(0, all); else list.Add(all);
            list.Add(new CorpsItem { Key = -1, Label = $"无势力　{nNone} 人", Count = nNone });
            CorpsList = list;
            if (resetSelection || !list.Any(x => x.Key == CurCorps)) CurCorps = list[0].Key;
        }

        public CorpsItem CurCorpsItem => CorpsList.FirstOrDefault(x => x.Key == CurCorps);

        List<Officer> NoForceMembers() => Offs.Where(o => o.Force < 0).ToList();

        /// <summary>顶部「势力」下拉当前选中的武将。</summary>
        public List<Officer> CorpsMembers()
        {
            if (CurCorps == null) return Offs.ToList();
            if (CurCorps == -1) return NoForceMembers();
            return Offs.Where(o => o.Force == CurCorps).ToList();
        }

        public string ScopeLabel =>
            CurCorps == null ? "全部势力" : CurCorps == -1 ? "无势力" : ForceLabel(CurCorps.Value);

        public List<Castle> CastlesInScope()
        {
            if (CurCorps == null) return Castles.ToList();
            if (CurCorps == -1) return Castles.Where(c => c.Force < 0).ToList();
            return Castles.Where(c => c.Force == CurCorps).ToList();
        }

        public Castle CastleById(string id)
        {
            if (id == null) return null;
            if (_castleById.TryGetValue(id, out var c)) return c;
            // 未建成的地点：刷新时如果城已经筑好，就换成那座真的城
            return id.StartsWith("site:") && int.TryParse(id.Substring(5), out int node) && Geo.Node.TryGetValue(node, out var n) ? (n.Castle >= 0 ? CastleByIdx(n.Castle) : SiteCastle(n)) : null;
        }

        /// <summary>★：把当前势力设为「我的势力」；再点一次取消。返回状态栏提示。</summary>
        public string TogglePlayerCorps()
        {
            var cid = CurCorps;
            if (cid == null || cid == -1) return "「全部势力 / 无势力」不能设为我的势力";
            if (SavedPlayerCid() == cid)
            {
                PersistField("player_cid", null);
                PlayerCid = null; PlayerSrc = null;
                if (_gamePlayer != null) { PlayerCid = _gamePlayer.Idx; PlayerSrc = "game"; }
                BuildGeo(Geo.Map);
                RebuildCorps(resetSelection: false);
                return "已取消「我的势力」指定，改回自动识别";
            }
            PersistField("player_cid", (long)cid.Value);
            PlayerCid = cid; PlayerSrc = "saved";
            BuildGeo(Geo.Map);
            RebuildCorps(resetSelection: false);
            return "已记住「我的势力」，下次启动沿用";
        }

        public bool IsSavedPlayer(int? cid) => cid.HasValue && cid != -1 && SavedPlayerCid() == cid;

        // ======================= 用户数据 =======================
        void LoadMarks(JObj d)
        {
            Marked = new HashSet<int>();
            foreach (var x in d.Arr("marked") ?? new List<object>())
            {
                long v = Json.ToLong(x, long.MinValue);
                if (v != long.MinValue) Marked.Add((int)v);
            }
        }

        public void LoadCastlePlan(JObj d)
        {
            HashSet<int> Ids(string key)
            {
                var s = new HashSet<int>();
                foreach (var x in d.Arr(key) ?? new List<object>())
                {
                    long v = Json.ToLong(x, long.MinValue);
                    if (v != long.MinValue) s.Add((int)v);
                }
                return s;
            }
            FrontIds = Ids("frontline_castles");
            RearIds = Ids("rear_castles");
            RearIds.ExceptWith(FrontIds);     // 互斥：重叠时前线优先
        }

        /// <summary>读回磁盘上最后一次保存的内容（不覆盖内存里未保存的修改）；读不出来就用这次运行里最后一份好的。</summary>
        JObj FileData()
        {
            try { return UserData.Load(UserDataObj); }
            catch (System.IO.IOException) { return UserDataObj; }
        }

        /// <summary>没存上时通知界面（标记、定位、培养目标都是改了立即保存的，不能悄悄丢）。</summary>
        public event Action SaveFailed;

        /// <summary>保存：读回磁盘内容、只改 edit 负责的键、写回。读不出来就不写（免得冲掉别的数据）。</summary>
        bool Persist(Action<JObj> edit)
        {
            bool ok = false; Rev++;
            try
            {
                var aside = UserData.SetAsidePath;
                var d = UserData.Load(UserDataObj);
                var before = Json.Write(d);
                bool intact = aside == UserData.SetAsidePath && System.IO.File.Exists(UserData.DataPath);   // 文件坏了 / 不见了：内容没变也要写回去
                edit(d);
                var after = Json.Write(d);
                if (after == before && intact) return true;   // 内容没变：不写盘，也不占一步撤销
                ok = UserData.Save(d);
                if (ok) { UserDataObj = d; Remember(before, d); }
            }
            catch (System.IO.IOException) { }
            if (!ok) SaveFailed?.Invoke();
            return ok;
        }

        // ---- 撤销 ----
        // 每次保存记下动过的键原来的值；一次操作连着写几次（比如设目标 + 标记）算一步。撤销只还原这些键，文件里别的内容不动。
        const int UndoMax = 60;
        readonly List<Dictionary<string, string>> _undo = new List<Dictionary<string, string>>();
        /// <summary>
        /// 这一步还没完：同一次操作（一次点击从头到尾）里再写盘都并进来。按操作分，不掐表：电脑忙的时候一次操作里两次写盘可能隔很久，掐表会拆成两步，撤销只退回一半。
        /// _undoAt = 那次操作做完的时刻。
        /// </summary>
        bool _stepOpen; DateTime _undoAt;
        void OpenStep()
        {
            if (_stepOpen) return; _stepOpen = true; var ui = System.Threading.SynchronizationContext.Current; if (ui == null) { CloseStep(); return; }
            ui.Post(_ => CloseStep(), null);   // 排在当前这次操作后面
        }
        void CloseStep() { _stepOpen = false; _undoAt = DateTime.UtcNow; }
        /// <summary>撤销步数有变化就变（界面据此决定提示条上给不给「撤销」）。</summary>
        public int UndoStamp { get; private set; }
        public bool CanUndo => _undo.Count > 0;
        /// <summary>刚刚（一次操作之内）写过一步。</summary>
        public bool JustChanged => _stepOpen || (DateTime.UtcNow - _undoAt).TotalMilliseconds < 500;

        void Remember(string before, JObj after)
        {
            var old = (JObj)Json.Parse(before);
            var moved = old.Keys.Concat(after.Keys).Distinct().Select(k => (k, was: old.Has(k) ? Json.Write(old[k]) : null, now: after.Has(k) ? Json.Write(after[k]) : null)).Where(x => x.was != x.now).ToList();
            if (moved.All(x => x.k == "active_squad")) return;   // 只是换了正在看的配队：不算一步，否则按一次撤销什么也没发生
            bool same = _undo.Count > 0 && _stepOpen; OpenStep();
            if (!same)
            {
                _undo.Add(new Dictionary<string, string>());
                if (_undo.Count > UndoMax) _undo.RemoveAt(0);
                UndoStamp++;
            }
            var step = _undo[_undo.Count - 1];
            foreach (var x in moved) if (!step.ContainsKey(x.k)) step[x.k] = x.was;   // null = 原来没有这个键
        }

        /// <summary>关闭时：撤销记录留到下次；没点过「保存」又有改动的，把「重置」要回到的那一点也留下。</summary>
        public void Leave()
        {
            try
            {
                var (q, c) = SincePoint(); if (!PointSaved && q + c > 0) WritePoint(PointAt, false);
                var f = new JObj(); f["for"] = UserData.Stamp();
                f["steps"] = _undo.Select(step => { var o = new JObj(); foreach (var kv in step) o[kv.Key] = kv.Value; return (object)o; }).ToList();
                UserData.SaveExtra(UserData.UndoPath, f);
            }
            catch (System.IO.IOException) { }
        }

        void LoadHistory()
        {
            var f = UserData.LoadExtra(UserData.UndoPath);
            try { if (f == null || f.Str("for", "") != UserData.Stamp()) return; } catch (System.IO.IOException) { return; }
            foreach (var o in (f.Arr("steps") ?? new List<object>()).OfType<JObj>()) _undo.Add(o.Keys.ToDictionary(k => k, k => o[k] as string));
        }

        /// <summary>退回上一步并重新读进来。没有可退的 / 写不了 = false。</summary>
        public bool Undo()
        {
            if (_undo.Count == 0) return false;
            JObj d;
            try
            {
                d = UserData.Load(UserDataObj);
                foreach (var kv in _undo[_undo.Count - 1])
                    if (kv.Value == null) d.Remove(kv.Key); else d[kv.Key] = Json.Parse(kv.Value);
                if (!UserData.Save(d)) { SaveFailed?.Invoke(); return false; }
            }
            catch (System.IO.IOException) { SaveFailed?.Invoke(); return false; }
            _undo.RemoveAt(_undo.Count - 1);
            _stepOpen = false; _undoAt = default(DateTime);
            UserDataObj = d;
            var active = ActiveSquadId;
            LoadMarks(d); LoadCastlePlan(d); LoadSquads(d); LoadDeployPlan(d); LoadTraining(d); LoadPlanOptions(d); LoadPlotPlans(d); StartPeaks();
            if (SquadById(active) != null) ActiveSquadId = active;
            return true;
        }

        static List<object> SortedLongs(IEnumerable<int> s) => s.OrderBy(x => x).Select(x => (object)(long)x).ToList();

        public bool PersistMarks() => Persist(d => d["marked"] = SortedLongs(Marked));

        public bool PersistField(string key, object value) => Persist(d => d[key] = value);

        public bool PersistCastleMarks() => Persist(d =>
        {
            d["frontline_castles"] = SortedLongs(FrontIds);
            d["rear_castles"] = SortedLongs(RearIds);
        });

        // ---- 角色 ----
        public string RoleOf(Castle c) => c == null ? null : FrontIds.Contains(c.Idx) ? "front" : RearIds.Contains(c.Idx) ? "rear" : null;

        public static string RoleText(string role) => role == "front" ? "前线" : role == "rear" ? "后方" : "未标";

        /// <summary>设为 前线 / 后方 / 未标（互斥），立即只写两个角色字段。返回状态栏提示；没变化返回 null。</summary>
        public string SetRole(Castle c, string role)
        {
            var prev = RoleOf(c);
            if (prev == role) return null;
            FrontIds.Remove(c.Idx); RearIds.Remove(c.Idx);
            if (role == "front") FrontIds.Add(c.Idx);
            else if (role == "rear") RearIds.Add(c.Idx);
            PersistCastleMarks();
            if (role == null) return "已取消" + RoleText(prev) + "：" + c.Name;
            var msg = "已标为" + RoleText(role) + "：" + c.Name;
            if (prev != null) msg += "（已取消" + RoleText(prev) + "）";
            return msg;
        }

        /// <summary>某组成员的专长并集：专长 id → 有几人拥有。</summary>
        public List<(int sid, int n)> SkillCounts(IEnumerable<int> members)
        {
            var counts = new Dictionary<int, int>();
            var order = new List<int>();
            foreach (var idx in members)
            {
                if (!ByIdx.TryGetValue(idx, out var o) || !S.GrowthById.TryGetValue(o.Growth, out var g)) continue;
                var seen = new HashSet<int>();
                foreach (var (sid, _) in g.Skills)
                {
                    if (!seen.Add(sid)) continue;
                    if (!counts.ContainsKey(sid)) { counts[sid] = 0; order.Add(sid); }
                    counts[sid]++;
                }
            }
            return order.Select(s => (s, counts[s])).ToList();
        }
    }

    public static class Marks
    {
        public const string On = "☑";
        public const string Off = "☐";
    }
}
