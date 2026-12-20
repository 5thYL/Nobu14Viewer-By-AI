using System.Collections.Generic;

namespace Nobu14Viewer.Data
{
    /// <summary>一条武将记录（字段与旧版 memread / 快照一致）。</summary>
    public sealed class Officer
    {
        public long Addr;
        public string Name = "";
        public int Lead, Valor, Intel, Politics;
        public int Growth;
        /// <summary>四维成长经验（统·武·智·政，0..2000；每 100 = +1，上限 +20）。快照/内存没有这项时全 0。</summary>
        public int[] Exp = new int[4];
        public long ForcePtr, LocPtr, CastlePtr;
        public string Castle = "";
        public int Birth, Debut, Death;
        public long State;
        public int ExtraFlag, AppearStatus, Service;
        public int Idx = -1;
        public bool IsDaimyo, Blank;
        public int Force;
        public int? TacticId;
        public string Action = "";
        public string Kokujin = "";

        // ---- 刷新后算好的显示值（避免每次重绘都重算）----
        public string GrowthName = "";
        public string TacticName = "";
        public string DebutText = "—";
        public string CorpsLabel = "—";
        public string CastleText => string.IsNullOrEmpty(Castle) ? "—" : Castle;
        public string ActionText => string.IsNullOrEmpty(Action) ? "—" : Action;
        public JMeta Meta;

        /// <summary>全局显示模式：false = 基准（原四维），true = 当前（原四维 + 成长）。</summary>
        public static bool ShowCurrent;
        public const int MaxGrow = 20;
        public int Base(int k) => k == 0 ? Lead : k == 1 ? Valor : k == 2 ? Intel : Politics;
        public int Grow(int k) => System.Math.Min(MaxGrow, Exp[k] / 100);
        /// <summary>离下一点还差的经验（已满 20 返回 0）。</summary>
        public int ToNext(int k) => Grow(k) >= MaxGrow ? 0 : 100 - Exp[k] % 100;
        public int Now(int k) => Base(k) + Grow(k);
        public int Shown(int k) => ShowCurrent ? Now(k) : Base(k);
        public static string GrowText(int g) => g > 0 ? "+" + g : "";
        public string StatsText => $"{Shown(0)}·{Shown(1)}·{Shown(2)}·{Shown(3)}";
    }

    /// <summary>officer_meta.json 的一行（身分、生没年等静态信息）。</summary>
    public sealed class JMeta
    {
        public string Status = "";
        public int Birth, Death;
        public int Lead, Valor, Intel, Politics;
        public string Tactic = "";
    }

    public sealed class Castle
    {
        public string Id = "";
        public int Idx;
        public long Addr;
        public string Name = "", Kind = "";
        public bool IsMain;
        public int Force;
        public long Population;
        public int CurrentSoldiers, Loyalty;
        public int Commercial, Koku, Barrack, CommercialMax, KokuMax, BarrackMax;
        public long MaxLevy, MaxStanding, LevyBase, StandingBase;
        public int F8, F9, P11, P12, P45, PolicyModStand;
        public List<(string name, int v8, int v9)> FacilityDetail = new List<(string, int, int)>();

        // 刷新后绑定
        public List<int> Officers = new List<int>();
        public int NOfficers;
        public long Troops => MaxLevy + MaxStanding;
    }

    public sealed class Skill
    {
        public int Id;
        public string Name = "", Desc = "";
        public string FullText = "";
        /// <summary>拆开的属性（表格分列显示用）：系统、等级、发动率（含 %）、效果（或强度）。</summary>
        public string Sys = "", Rank = "", Rate = "", Effect = "";
        /// <summary>合战专长发动时另外放出的同名「特性战法」效果（日文 atwiki 叫特性系）；没有 = 空。</summary>
        public string Trigger = "";
        /// <summary>表格「效果」列：效果 + 有触发效果时的「＋合战触发」记号（全文在悬停 / 详情里）。</summary>
        public string EffectCell => Trigger.Length == 0 ? Effect : (Effect.Length > 0 ? Effect + "　" : "") + "＋合战触发";
    }

    public sealed class GrowthType
    {
        public int Id;
        public string Name = "";
        public List<(int skill, int val)> Skills = new List<(int, int)>();
    }

    public sealed class PlayerForce
    {
        public int Idx;
        public string Name = "";
    }
}
