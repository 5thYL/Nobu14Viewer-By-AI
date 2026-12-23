using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Nobu14Viewer.Infra;

namespace Nobu14Viewer.Data
{
    /// <summary>游戏数据来源：运行中的游戏进程（只读）或离线快照。</summary>
    public interface IGameSource : IDisposable
    {
        bool IsSnapshot { get; }
        string SourceLabel { get; }
        /// <summary>游戏里现在的年、月。</summary>
        (int year, int month) Date { get; }
        List<Officer> Officers();
        List<Castle> Castles();
        Dictionary<int, string> KokujinHeads();
        string ForceName(int idx);
        PlayerForce FindPlayerForce();
        /// <summary>专长 / 成长类型 / 战法三张静态表（游戏原文，不做换算）。</summary>
        GameTables Tables();
        /// <summary>路口和街道（每次刷新都重读）。</summary>
        WorldMap Map();
    }

    /// <summary>离线快照（JSON）：读用构造函数，写用 Export（--export、--livetest 用）；两边字段一一对应。</summary>
    public sealed class SnapshotGame : IGameSource
    {
        readonly JObj _snap;
        readonly Dictionary<int, string> _kokujin = new Dictionary<int, string>();
        readonly Dictionary<int, string> _forceNames = new Dictionary<int, string>();
        public string Path { get; }
        public bool IsSnapshot => true;
        public string SourceLabel => "游戏快照";
        public (int year, int month) Date { get; }
        const string Schema = "nobu14pk-viewer-snapshot-v2";

        public SnapshotGame(string path)
        {
            Path = System.IO.Path.GetFullPath(path);
            _snap = (JObj)Json.Parse(File.ReadAllText(Path, Encoding.UTF8));
            if (_snap.Obj("_meta")?.Str("schema") != Schema) throw new InvalidOperationException("这份快照是旧版导出的，格式不兼容，请重新导出");
            if (_snap.Obj("kokujin_heads") is JObj k)
                foreach (var key in k.Keys) if (int.TryParse(key, out int i)) _kokujin[i] = Convert.ToString(k[key]);
            if (_snap.Obj("force_names") is JObj f)
                foreach (var key in f.Keys) if (int.TryParse(key, out int i)) _forceNames[i] = Convert.ToString(f[key]);
            Date = (_snap.Int("year"), _snap.Int("month"));
        }

        public List<Officer> Officers()
        {
            var outp = new List<Officer>();
            foreach (JObj o in _snap.Arr("officers") ?? new List<object>())
            {
                var tid = o["tactic_id"];
                outp.Add(new Officer
                {
                    Idx = o.Int("idx", -1), Name = o.Str("name"),
                    Lead = o.Int("lead"), Valor = o.Int("valor"), Intel = o.Int("intel"), Politics = o.Int("politics"),
                    Growth = o.Int("growth"), Birth = o.Int("birth"), Debut = o.Int("debut"), Death = o.Int("death"),
                    Status = (OfficerStatus)o.Int("status"), Force = o.Int("force", -1), CastleIdx = o.Int("castle_idx", -1), Castle = o.Str("castle"),
                    TacticId = tid == null ? (int?)null : (int)Json.ToLong(tid),
                    Action = o.Str("action"), DestIdx = o.Int("dest_idx", -1), UnitLead = o.Int("unit_lead", -1), UnitTo = o.Int("unit_to", -1), UnitHalt = o.Int("unit_halt") == 1,
                    Exp = new[] { o.Int("lead_exp"), o.Int("valor_exp"), o.Int("intel_exp"), o.Int("politics_exp") },
                });
            }
            return outp;
        }

        public List<Castle> Castles()
        {
            var outp = new List<Castle>();
            foreach (JObj c in _snap.Arr("castles") ?? new List<object>())
            {
                var x = new Castle
                {
                    Id = Convert.ToString(c["id"]), Idx = c.Int("idx"),
                    Name = c.Str("name"), Kind = c.Str("kind"), IsMain = c.Bool("is_main"), Force = c.Int("force", -1),
                    Population = c.Long("population"), CurrentSoldiers = c.Int("current_soldiers"), Loyalty = c.Int("loyalty"),
                    Commercial = c.Int("commercial"), Koku = c.Int("koku"), Barrack = c.Int("barrack"),
                    CommercialMax = c.Int("commercial_max"), KokuMax = c.Int("koku_max"), BarrackMax = c.Int("barrack_max"),
                    MaxLevy = c.Long("max_levy"), MaxStanding = c.Long("max_standing"),
                    LevyBase = c.Long("levy_base"), StandingBase = c.Long("standing_base"),
                    PolicyModStand = c.Int("policy_mod_stand"),
                };
                if (c.Arr("facility_mods") is List<object> fm && fm.Count >= 2) { x.F8 = (int)Json.ToLong(fm[0]); x.F9 = (int)Json.ToLong(fm[1]); }
                if (c.Arr("policy_mods") is List<object> pm && pm.Count >= 3)
                { x.P11 = (int)Json.ToLong(pm[0]); x.P12 = (int)Json.ToLong(pm[1]); x.P45 = (int)Json.ToLong(pm[2]); }
                if (c.Arr("facility_detail") is List<object> fd)
                    foreach (var it in fd)
                        if (it is List<object> t && t.Count >= 3)
                            x.FacilityDetail.Add((Convert.ToString(t[0]), (int)Json.ToLong(t[1]), (int)Json.ToLong(t[2])));
                int[] Three(List<object> a) => Enumerable.Range(0, 3).Select(k => a != null && k < a.Count ? (int)Json.ToLong(a[k]) : 0).ToArray();
                foreach (JObj q in c.Arr("districts") ?? new List<object>())
                    x.Districts.Add(new District
                    {
                        Slot = q.Int("slot"), Kind = q.Int("kind"), Cap = q.Int("cap"), Cur = q.Int("cur"), Next = q.Int("next", District.Undeveloped),
                        Facility = q.Str("facility"), Building = q.Str("building"), Resource = q.Str("resource"),
                        FacId = q.Int("fac_id", -1), ResId = q.Int("res_id", -1), Cells = q.Int("cells"),
                        Apt = Three(q.Arr("apt")), Inc = Three(q.Arr("inc")),
                        Links = (q.Arr("links") ?? new List<object>()).Select(v => (int)Json.ToLong(v)).ToList(),
                        Poly = q.Str("poly").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                            .Select(p => p.Split(',')).Where(p => p.Length == 2).Select(p => (int.Parse(p[0]), int.Parse(p[1]))).ToList(),
                    });
                outp.Add(x);
            }
            return outp;
        }

        public Dictionary<int, string> KokujinHeads() => new Dictionary<int, string>(_kokujin);
        public string ForceName(int idx) => _forceNames.TryGetValue(idx, out var n) ? n ?? "" : "";

        public PlayerForce FindPlayerForce()
        {
            if (!(_snap["player_force"] is JObj p)) return null;
            return new PlayerForce { Idx = p.Int("idx"), Name = p.Str("name") };
        }

        GameTables _tables;
        public WorldMap Map() => WorldMap.FromJson(_snap.Obj("map"));
        public GameTables Tables() => _tables ?? (_tables = GameTables.FromJson(_snap.Obj("tables")));

        public void Dispose() { }

        /// <summary>把当前读到的全部游戏数据写成快照（字段与上面的读取一一对应）。</summary>
        public static void Export(Core.Store st, string path)
        {
            long L(int v) => v;
            var meta = new JObj();
            meta["schema"] = Schema;
            meta["generated_at"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:sszzz");
            meta["source"] = st.Source?.SourceLabel ?? "";
            meta["officers"] = (long)st.Offs.Count;
            meta["castles"] = (long)st.Castles.Count;
            var root = new JObj();
            root["_meta"] = meta;
            root["year"] = L(st.CurrentYear); root["month"] = L(st.CurrentMonth);
            root["officers"] = st.Offs.Select(o =>
            {
                var j = new JObj();
                j["idx"] = L(o.Idx); j["name"] = o.Name;
                j["lead"] = L(o.Lead); j["valor"] = L(o.Valor); j["intel"] = L(o.Intel); j["politics"] = L(o.Politics);
                j["lead_exp"] = L(o.Exp[0]); j["valor_exp"] = L(o.Exp[1]); j["intel_exp"] = L(o.Exp[2]); j["politics_exp"] = L(o.Exp[3]);
                j["growth"] = L(o.Growth); j["status"] = L((int)o.Status); j["force"] = L(o.Force); j["castle_idx"] = L(o.CastleIdx); j["castle"] = o.Castle;
                j["birth"] = L(o.Birth); j["debut"] = L(o.Debut); j["death"] = L(o.Death);
                j["tactic_id"] = o.TacticId.HasValue ? (object)(long)o.TacticId.Value : null;
                j["action"] = o.Action; if (o.DestIdx >= 0) j["dest_idx"] = L(o.DestIdx);
                if (o.UnitLead >= 0) { j["unit_lead"] = L(o.UnitLead); j["unit_to"] = L(o.UnitTo); j["unit_halt"] = L(o.UnitHalt ? 1 : 0); }
                return (object)j;
            }).ToList();
            root["castles"] = st.Castles.Select(c =>
            {
                var j = new JObj();
                j["id"] = c.Id; j["idx"] = L(c.Idx); j["name"] = c.Name; j["kind"] = c.Kind; j["is_main"] = c.IsMain;
                j["force"] = L(c.Force); j["population"] = c.Population; j["current_soldiers"] = L(c.CurrentSoldiers); j["loyalty"] = L(c.Loyalty);
                j["commercial"] = L(c.Commercial); j["koku"] = L(c.Koku); j["barrack"] = L(c.Barrack);
                j["commercial_max"] = L(c.CommercialMax); j["koku_max"] = L(c.KokuMax); j["barrack_max"] = L(c.BarrackMax);
                j["max_levy"] = c.MaxLevy; j["max_standing"] = c.MaxStanding; j["levy_base"] = c.LevyBase; j["standing_base"] = c.StandingBase;
                j["policy_mod_stand"] = L(c.PolicyModStand);
                j["facility_mods"] = new List<object> { L(c.F8), L(c.F9) };
                j["policy_mods"] = new List<object> { L(c.P11), L(c.P12), L(c.P45) };
                j["facility_detail"] = c.FacilityDetail.Select(f => (object)new List<object> { f.name, L(f.v8), L(f.v9) }).ToList();
                j["districts"] = c.Districts.Select(x =>
                {
                    var q = new JObj();
                    q["slot"] = L(x.Slot); q["kind"] = L(x.Kind); q["cap"] = L(x.Cap); q["cur"] = L(x.Cur); if (x.Next >= 0) q["next"] = L(x.Next);
                    q["facility"] = x.Facility; q["building"] = x.Building; q["resource"] = x.Resource;
                    q["fac_id"] = L(x.FacId); q["res_id"] = L(x.ResId); q["cells"] = L(x.Cells);
                    q["apt"] = x.Apt.Select(v => (object)L(v)).ToList(); q["inc"] = x.Inc.Select(v => (object)L(v)).ToList();
                    q["links"] = x.Links.Select(v => (object)L(v)).ToList();
                    q["poly"] = string.Join(" ", x.Poly.Select(p => p.x + "," + p.y));   // 一行字符串，免得快照每个坐标占一行
                    return (object)q;
                }).ToList();
                return (object)j;
            }).ToList();
            var kh = new JObj();
            foreach (var kv in (st.Source?.KokujinHeads() ?? new Dictionary<int, string>()).OrderBy(k => k.Key)) kh[kv.Key.ToString()] = kv.Value;
            root["kokujin_heads"] = kh;
            var fn = new JObj();
            foreach (var kv in st.ForceNames.OrderBy(k => k.Key)) fn[kv.Key.ToString()] = kv.Value;
            root["force_names"] = fn;
            var pf = st.Source?.FindPlayerForce();
            if (pf != null) { var p = new JObj(); p["idx"] = L(pf.Idx); p["name"] = pf.Name; root["player_force"] = p; }
            else root["player_force"] = null;
            root["map"] = st.Geo.Map.ToJson();
            root["tables"] = st.Source.Tables().ToJson();
            File.WriteAllText(path, Json.Write(root, 1), new UTF8Encoding(false));
        }
    }
}
