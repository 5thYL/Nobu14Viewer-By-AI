using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Nobu14Viewer.Infra;

namespace Nobu14Viewer.Data
{
    /// <summary>游戏数据来源：运行中的游戏进程（只读）或离线快照。</summary>
    public interface IGameSource : IDisposable
    {
        bool IsSnapshot { get; }
        string SourceLabel { get; }
        int CurrentYear { get; }
        List<Officer> Officers();
        List<Castle> Castles();
        Dictionary<int, string> KokujinHeads();
        string ForceName(int idx);
        PlayerForce FindPlayerForce();
    }

    /// <summary>离线快照：data/game_snapshot.json（与旧版 snapshot_mode.SnapshotGame 同语义）。</summary>
    public sealed class SnapshotGame : IGameSource
    {
        readonly JObj _snap;
        readonly Dictionary<int, string> _kokujin = new Dictionary<int, string>();
        readonly Dictionary<int, string> _forceNames = new Dictionary<int, string>();
        public string Path { get; }
        public bool IsSnapshot => true;
        public string SourceLabel => "游戏快照";
        public int CurrentYear { get; }

        public SnapshotGame(string path)
        {
            Path = System.IO.Path.GetFullPath(path);
            _snap = (JObj)Json.Parse(File.ReadAllText(Path, Encoding.UTF8));
            if (_snap.Obj("kokujin_heads") is JObj k)
                foreach (var key in k.Keys) if (int.TryParse(key, out int i)) _kokujin[i] = Convert.ToString(k[key]);
            if (_snap.Obj("force_names") is JObj f)
                foreach (var key in f.Keys) if (int.TryParse(key, out int i)) _forceNames[i] = Convert.ToString(f[key]);
            int y = _snap.Int("current_year");
            if (y == 0 && _snap.Obj("_meta") is JObj m) y = m.Int("current_year");
            CurrentYear = y;
        }

        public List<Officer> Officers()
        {
            var outp = new List<Officer>();
            foreach (JObj o in _snap.Arr("officers") ?? new List<object>())
            {
                var tid = o["tactic_id"];
                outp.Add(new Officer
                {
                    Addr = o.Long("addr"), Name = o.Str("name"),
                    Lead = o.Int("lead"), Valor = o.Int("valor"), Intel = o.Int("intel"), Politics = o.Int("politics"),
                    Growth = o.Int("growth"), ForcePtr = o.Long("force_ptr"), LocPtr = o.Long("loc_ptr"),
                    Castle = o.Str("castle"), Birth = o.Int("birth"), Debut = o.Int("debut"), Death = o.Int("death"),
                    State = o.Long("state"), ExtraFlag = o.Int("extra_flag"), AppearStatus = o.Int("appear_status"),
                    Service = o.Int("service"), Idx = o.Int("idx", -1), IsDaimyo = o.Bool("is_daimyo"),
                    Blank = o.Bool("blank"), Force = o.Int("force"),
                    TacticId = tid == null ? (int?)null : (int)Json.ToLong(tid),
                    CastlePtr = o.Long("castle_ptr"), Action = o.Str("action"),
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
                    Id = Convert.ToString(c["id"]), Idx = c.Int("idx"), Addr = c.Long("addr"),
                    Name = c.Str("name"), Kind = c.Str("kind"), IsMain = c.Bool("is_main"), Force = c.Int("force"),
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

        public void Dispose() { }
    }
}
