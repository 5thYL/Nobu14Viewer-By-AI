using System;
using System.Collections.Generic;
using System.Linq;
using Nobu14Viewer.Data;
using Nobu14Viewer.Infra;

namespace Nobu14Viewer.Core
{
    /// <summary>旧版（≤2.0）配队格式，只用于把存档里的 teams 迁移成 squads；新版不再写入。</summary>
    public sealed class Team
    {
        public readonly JObj Raw;
        public readonly List<int> Members = new List<int>();

        public Team(JObj raw)
        {
            Raw = raw ?? new JObj();
            if (Raw.Arr("members") is List<object> m)
                foreach (var x in m)
                    if (Json.IsNumber(x) || x is string) { int v = (int)Json.ToLong(x, int.MinValue); if (v != int.MinValue && !Members.Contains(v)) Members.Add(v); }
        }

        public static Team New(string name)
        {
            var o = new JObj();
            o["name"] = name; o["members"] = new List<object>(); o["deployed"] = false;
            return new Team(o);
        }

        public string Name { get => Raw.Str("name"); set => Raw["name"] = value; }
        public bool Deployed { get => Raw.Bool("deployed"); set => Raw["deployed"] = value; }

        public JObj ToJson()
        {
            Raw["members"] = Members.Select(x => (object)(long)x).ToList();
            return Raw;
        }
    }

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
    }

    /// <summary>
    /// 应用状态：游戏数据 + 派生显示值 + 用户数据（标记 / 配队 / 前线后方 / 部署计划）。
    /// 对应旧版 app.py 里的数据与持久化部分。
    /// </summary>
    public sealed partial class Store
    {
        public readonly StaticData S = new StaticData();

        public IGameSource Source;
        public List<Officer> Offs = new List<Officer>();
        public Dictionary<int, Officer> ByIdx = new Dictionary<int, Officer>();
        public Dictionary<long, Officer> ByAddr = new Dictionary<long, Officer>();
        public List<Castle> Castles = new List<Castle>();
        Dictionary<string, Castle> _castleById = new Dictionary<string, Castle>();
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
        public List<Team> Teams = new List<Team>();
        public int ActiveTeam;
        public bool TeamDirty;
        public HashSet<int> FrontIds = new HashSet<int>();
        public HashSet<int> RearIds = new HashSet<int>();
        public Dictionary<int, List<int>> Deployments = new Dictionary<int, List<int>>();
        public bool DeployDirty;

        public Store()
        {
            UserDataObj = UserData.Load();
            LoadTeamsAndMarks(UserDataObj);
            LoadCastlePlan(UserDataObj);
            LoadSquads(UserDataObj);         // 新格式；没有就从旧版 teams 迁移
            LoadDeployPlan(UserDataObj);     // 新格式；没有就从旧版 deployments 迁移
            LoadTraining(UserDataObj);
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
            return new Snapshot { Source = src, Offs = offs, Castles = castles, ForceNames = names, GamePlayer = pf, CurrentYear = src.CurrentYear };
        }

        /// <summary>UI 线程：提交刷新结果并重算派生值。</summary>
        public void Commit(Snapshot snap)
        {
            if (Source != null && !ReferenceEquals(Source, snap.Source)) { try { Source.Dispose(); } catch { } }
            Source = snap.Source;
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
            var meta = S.Align(Offs);
            foreach (var o in Offs)
            {
                meta.TryGetValue(o.Addr, out o.Meta);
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
                c.Officers = byPtr.TryGetValue(c.Addr, out var l) ? l : new List<int>();
                c.NOfficers = c.Officers.Count(i => ByIdx.TryGetValue(i, out var o) && o.DebutText == "是");
            }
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
            if (o.TacticId.HasValue && S.TacticById.TryGetValue(o.TacticId.Value, out var nm) && !string.IsNullOrEmpty(nm)) return nm;
            return o.Meta?.Tactic ?? "";
        }

        /// <summary>武将详情第二行用的 生 / 没年（动态武将用内存值兜底，占位年份不显示）。</summary>
        public int MetaYear(Officer o, bool birth)
        {
            if (PlaceholderYears(o)) return 0;
            int v = o.Meta == null ? 0 : (birth ? o.Meta.Birth : o.Meta.Death);
            if (v == 0) v = birth ? o.Birth : o.Death;
            return v;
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
                RebuildCorps(resetSelection: false);
                return "已取消「我的势力」指定，改回自动识别";
            }
            PersistField("player_cid", (long)cid.Value);
            PlayerCid = cid; PlayerSrc = "saved";
            RebuildCorps(resetSelection: false);
            return "已记住「我的势力」，下次启动沿用";
        }

        public bool IsSavedPlayer(int? cid) => cid.HasValue && cid != -1 && SavedPlayerCid() == cid;

        // ======================= 列筛选值域（全量） =======================
        public List<string> FilterUniverse(string col)
        {
            IEnumerable<string> vals;
            switch (col)
            {
                case "name":
                    vals = Offs.Select(o => o.Name).Concat(S.GrowthTypes.Select(g => g.Name)).Concat(S.Skills.Select(s => s.Name)); break;
                case "lead": vals = Offs.Select(o => o.Shown(0).ToString()); break;
                case "valor": vals = Offs.Select(o => o.Shown(1).ToString()); break;
                case "intel": vals = Offs.Select(o => o.Shown(2).ToString()); break;
                case "politics": vals = Offs.Select(o => o.Shown(3).ToString()); break;
                case "growth": vals = S.GrowthTypes.Select(g => g.Name); break;
                case "tactic": vals = Offs.Select(o => o.TacticName).Concat(S.TacticById.Values); break;
                case "service": vals = Offs.Select(o => o.DebutText); break;
                case "corps": vals = Offs.Select(o => o.CorpsLabel).Concat(new[] { "—" }); break;
                case "castle": vals = Offs.Select(o => o.CastleText).Concat(new[] { "—" }); break;
                case "action": vals = Offs.Select(o => o.ActionText).Concat(new[] { "—" }); break;
                case "cond":
                    vals = S.GrowthTypes.SelectMany(g => g.Skills.Select(e => S.ConditionOf(e.val)))
                        .Concat(new[] { "·", "双击查看该武将的详情" }); break;
                case "mark": vals = new[] { Marks.On, Marks.Off }; break;
                default: return null;
            }
            var l = vals.Distinct().ToList();
            l.Sort(string.CompareOrdinal);
            return l;
        }

        // ======================= 用户数据 =======================
        void LoadTeamsAndMarks(JObj d)
        {
            Marked = new HashSet<int>();
            foreach (var x in d.Arr("marked") ?? new List<object>())
            {
                long v = Json.ToLong(x, long.MinValue);
                if (v != long.MinValue) Marked.Add((int)v);
            }
            Teams = (d.Arr("teams") ?? new List<object>()).OfType<JObj>().Select(t => new Team(t)).ToList();
            if (Teams.Count == 0) Teams.Add(Team.New("配队 1"));
            ActiveTeam = Math.Max(0, Math.Min(d.Int("active_team"), Teams.Count - 1));
            TeamDirty = false;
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
            RearIds.ExceptWith(FrontIds);     // 互斥：旧数据重叠时前线优先
            Deployments = new Dictionary<int, List<int>>();
            if (d.Obj("deployments") is JObj deps)
                foreach (var k in deps.Keys)
                {
                    if (!int.TryParse(k, out int cid)) continue;
                    if (!(deps[k] is List<object> v)) continue;
                    var vals = new List<int>();
                    foreach (var x in v)
                    {
                        long xi = Json.ToLong(x, long.MinValue);
                        if (xi != long.MinValue && !vals.Contains((int)xi)) vals.Add((int)xi);
                    }
                    Deployments[cid] = vals;
                }
            DeployDirty = false;
        }

        /// <summary>读回磁盘上最后一次保存的内容（不覆盖内存里未保存的修改）。</summary>
        JObj FileData() => UserData.Load();

        bool Save(JObj d)
        {
            bool ok = UserData.Save(d);
            if (ok) UserDataObj = d;
            return ok;
        }

        static List<object> SortedLongs(IEnumerable<int> s) => s.OrderBy(x => x).Select(x => (object)(long)x).ToList();

        public bool PersistMarks() { var d = FileData(); d["marked"] = SortedLongs(Marked); return Save(d); }

        public bool PersistField(string key, object value) { var d = FileData(); d[key] = value; return Save(d); }

        public bool PersistCastleMarks()
        {
            var d = FileData();
            d["frontline_castles"] = SortedLongs(FrontIds);
            d["rear_castles"] = SortedLongs(RearIds);
            return Save(d);
        }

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
