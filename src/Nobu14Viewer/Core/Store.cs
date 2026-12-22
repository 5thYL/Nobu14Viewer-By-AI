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
        public int CurrentYear;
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

        public IGameSource Source;
        public List<Officer> Offs = new List<Officer>();
        public Dictionary<int, Officer> ByIdx = new Dictionary<int, Officer>();
        public Dictionary<long, Officer> ByAddr = new Dictionary<long, Officer>();
        public List<Castle> Castles = new List<Castle>();
        Dictionary<string, Castle> _castleById = new Dictionary<string, Castle>();
        Dictionary<int, Castle> _castleByIdx = new Dictionary<int, Castle>();
        Dictionary<long, Castle> _castleByAddr = new Dictionary<long, Castle>();
        /// <summary>城名 → 城（命令「去 X」只有名字）。同名的不收：宁可认不出，也不认错。</summary>
        Dictionary<string, Castle> _castleByName = new Dictionary<string, Castle>();
        public Dictionary<int, string> ForceNames = new Dictionary<int, string>();
        public int CurrentYear = 1539;

        public List<CorpsItem> CorpsList = new List<CorpsItem>();
        public int? CurCorps;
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

        public bool PersistPlanOptions() => Persist(d =>
        {
            if (PlanGated && !PlanLink) { d.Remove("district_options"); return; }
            var o = new JObj();
            o["gated"] = PlanGated; o["barrack_le_koku"] = PlanLink;
            d["district_options"] = o;
        });

        public Store()
        {
            UserDataObj = UserData.Load();
            LoadMarks(UserDataObj);
            LoadCastlePlan(UserDataObj);
            LoadSquads(UserDataObj);
            LoadDeployPlan(UserDataObj);
            LoadTraining(UserDataObj);
            LoadPlanOptions(UserDataObj);
        }

        // ======================= 刷新 =======================
        /// <summary>后台线程：打开数据源并读出全部数据。</summary>
        public static Snapshot ReadAll(Func<IGameSource> open)
        {
            var src = open();
            var offs = src.Officers().Where(o => !o.Blank).ToList();
            Dictionary<int, string> heads;
            try { heads = src.KokujinHeads(); } catch { heads = new Dictionary<int, string>(); }
            foreach (var o in offs) o.Kokujin = heads.TryGetValue(o.Idx, out var k) ? k : "";
            var names = new Dictionary<int, string>();
            foreach (var fid in offs.Where(o => o.Force != 0).Select(o => o.Force).Distinct())
            {
                var nm = src.ForceName(fid);
                names[fid] = string.IsNullOrEmpty(nm) ? "势力" + fid : nm;
            }
            List<Castle> castles;
            try { castles = src.Castles(); } catch { castles = new List<Castle>(); }
            PlayerForce pf = null;
            try { pf = src.FindPlayerForce(); } catch { }
            var tables = src.Tables();
            WorldMap map;
            try { map = src.Map(); } catch { map = new WorldMap(); }
            return new Snapshot { Source = src, Offs = offs, Castles = castles, ForceNames = names, GamePlayer = pf, CurrentYear = src.CurrentYear, Tables = tables, Map = map };
        }

        /// <summary>UI 线程：提交刷新结果并重算派生值。</summary>
        public void Commit(Snapshot snap)
        {
            if (Source != null && !ReferenceEquals(Source, snap.Source)) { try { Source.Dispose(); } catch { } }
            Source = snap.Source;
            if (!ReferenceEquals(Tables, snap.Tables))   // 三张表是静态的：数据源没换就沿用，F5 不重建
            {
                Tables = snap.Tables ?? GameTables.Empty;
                S = new StaticData(Tables);
                if (Tables.Params != null) { DevPlan.ExtendCost = Tables.Params.Extend; DevPlan.RezoneCost = Tables.Params.Rezone; }
            }
            Offs = snap.Offs;
            ForceNames = snap.ForceNames;
            _gamePlayer = snap.GamePlayer;
            if (snap.CurrentYear > 1000 && snap.CurrentYear < 2200) CurrentYear = snap.CurrentYear;

            ByIdx = new Dictionary<int, Officer>();
            ByAddr = new Dictionary<long, Officer>();
            foreach (var o in Offs)
            {
                if (o.Idx >= 0) ByIdx[o.Idx] = o;
                ByAddr[o.Addr] = o;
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
            _castleByAddr = new Dictionary<long, Castle>();
            _castleByName = Castles.GroupBy(c => c.Name).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First());
            var byPtr = new Dictionary<long, List<int>>();
            foreach (var o in Offs)
                if (o.CastlePtr != 0 && o.Idx >= 0)
                {
                    if (!byPtr.TryGetValue(o.CastlePtr, out var l)) byPtr[o.CastlePtr] = l = new List<int>();
                    l.Add(o.Idx);
                }
            foreach (var c in Castles)
            {
                _castleById[c.Id] = c;
                _castleByIdx[c.Idx] = c;
                _castleByAddr[c.Addr] = c;
                c.Officers = byPtr.TryGetValue(c.Addr, out var l) ? l : new List<int>();
                c.NOfficers = c.Officers.Count(i => ByIdx.TryGetValue(i, out var o) && o.DebutText == "是");
            }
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
        static bool PlaceholderYears(Officer o) => o.Birth == 65535 || (o.Birth == 1400 && o.Death == 1700);
        static bool Present(Officer o) => o.State == 3 && (o.AppearStatus == 0x03 || o.AppearStatus == 0x07);
        static bool IsBonus(Officer o) => o.State == 3 && o.Birth == 1400 && o.Death == 1700;

        string DebutOf(Officer o)
        {
            int yr = o.Debut;
            if (IsBonus(o))
            {
                if (Present(o)) return "是";
                if (o.AppearStatus == 0x08) return "未启用";
                return yr != 0 ? yr.ToString() : "—";
            }
            if (PlaceholderYears(o)) return "—";
            if (Present(o) || (yr != 0 && yr <= CurrentYear)) return "是";
            return yr != 0 ? yr.ToString() : "—";
        }

        public long DebutSortKey(string s)
        {
            if (string.IsNullOrEmpty(s) || s == "—" || s == "未启用") return -1;
            if (s == "是") return CurrentYear;
            var digits = new string(s.Where(char.IsDigit).ToArray());
            return digits.Length > 0 && long.TryParse(digits, out var v) ? v : -1;
        }

        string TacticName(Officer o)
        {
            return o.TacticId.HasValue && S.TacticById.TryGetValue(o.TacticId.Value, out var nm) ? nm ?? "" : "";
        }

        /// <summary>武将详情第二行用的 生 / 没年（动态武将用内存值兜底，占位年份不显示）。</summary>
        public int MetaYear(Officer o, bool birth)
        {
            if (PlaceholderYears(o)) return 0;
            return birth ? o.Birth : o.Death;
        }

        public string ForceLabel(int fid) => fid == 0 ? "—" : (ForceNames.TryGetValue(fid, out var n) ? n : "#" + fid);

        // ======================= 势力下拉 =======================
        Dictionary<int, List<Officer>> Groups()
        {
            var g = new Dictionary<int, List<Officer>>();
            foreach (var o in Offs)
                if (o.Force != 0)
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
                string tag = PlayerSrc == "saved" ? "我的势力" : "玩家";
                list.Add(new CorpsItem { Key = PlayerCid, Label = $"{tag} · {FLabel(PlayerCid.Value)}（{ms.Count} 人）", Count = ms.Count });
            }
            foreach (var kv in groups.OrderByDescending(x => x.Value.Count))
            {
                if (kv.Key == PlayerCid) continue;
                if (list.Count >= 41) break;
                list.Add(new CorpsItem { Key = kv.Key, Label = $"{FLabel(kv.Key)}（{kv.Value.Count} 人）", Count = kv.Value.Count });
            }
            int nNone = NoForceMembers().Count;
            int nAll = groups.Values.Sum(v => v.Count) + nNone;
            var all = new CorpsItem { Key = null, Label = $"全部势力（{nAll} 人）", Count = nAll };
            if (PlayerCid == null) list.Insert(0, all); else list.Add(all);
            list.Add(new CorpsItem { Key = -1, Label = $"无势力（{nNone} 人）", Count = nNone });
            CorpsList = list;
            if (resetSelection || !list.Any(x => x.Key == CurCorps)) CurCorps = list[0].Key;
        }

        public CorpsItem CurCorpsItem => CorpsList.FirstOrDefault(x => x.Key == CurCorps);

        List<Officer> NoForceMembers() => Offs.Where(o => o.Force == 0 && o.Name.Trim().Length > 0).ToList();

        /// <summary>顶部「势力」下拉当前选中的武将。</summary>
        public List<Officer> CorpsMembers()
        {
            if (CurCorps == null) return Offs.Where(o => o.Name.Trim().Length > 0).ToList();
            if (CurCorps == -1) return NoForceMembers();
            return Offs.Where(o => o.Force == CurCorps).ToList();
        }

        public string ScopeLabel =>
            CurCorps == null ? "全部势力" : CurCorps == -1 ? "无势力" : ForceLabel(CurCorps.Value);

        public List<Castle> CastlesInScope()
        {
            if (CurCorps == null) return Castles.ToList();
            if (CurCorps == -1) return Castles.Where(c => c.Force == 0).ToList();
            return Castles.Where(c => c.Force == CurCorps).ToList();
        }

        public Castle CastleById(string id) => id != null && _castleById.TryGetValue(id, out var c) ? c : null;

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
            bool ok = false;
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
        DateTime _undoAt;
        /// <summary>撤销步数有变化就变（界面据此决定提示条上给不给「撤销」）。</summary>
        public int UndoStamp { get; private set; }
        public bool CanUndo => _undo.Count > 0;
        /// <summary>刚刚（一次操作之内）写过一步。</summary>
        public bool JustChanged => (DateTime.UtcNow - _undoAt).TotalMilliseconds < 500;

        void Remember(string before, JObj after)
        {
            var now = DateTime.UtcNow;
            bool same = _undo.Count > 0 && (now - _undoAt).TotalMilliseconds < 60;
            _undoAt = now;
            if (!same)
            {
                _undo.Add(new Dictionary<string, string>());
                if (_undo.Count > UndoMax) _undo.RemoveAt(0);
                UndoStamp++;
            }
            var step = _undo[_undo.Count - 1];
            var old = (JObj)Json.Parse(before);
            foreach (var k in old.Keys.Concat(after.Keys).Distinct().ToList())
            {
                var was = old.Has(k) ? Json.Write(old[k]) : null;
                if (!step.ContainsKey(k) && was != (after.Has(k) ? Json.Write(after[k]) : null)) step[k] = was;   // null = 原来没有这个键
            }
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
            _undoAt = default(DateTime);
            UserDataObj = d;
            var active = ActiveSquadId;
            LoadMarks(d); LoadCastlePlan(d); LoadSquads(d); LoadDeployPlan(d); LoadTraining(d); LoadPlanOptions(d);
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
