using System.Collections.Generic;

namespace Nobu14Viewer.Data
{
    /// <summary>武将的身份。编号和名字都是游戏自己的（游戏里有一张同样顺序的文字表：未出生、元服前、未發現、浪人、俘虜、人質、公主、一般、－）。</summary>
    public enum OfficerStatus : byte { Unborn = 0, Child = 1, Unfound = 2, Ronin = 3, Captive = 4, Hostage = 5, Princess = 6, Serving = 7, Absent = 8 }

    /// <summary>一条武将记录（字段与快照一致）。</summary>
    public sealed class Officer
    {
        /// <summary>武将编号 = 在游戏武将表里排第几，每局都一样；存档里存的就是它。</summary>
        public int Idx = -1;
        public string Name = "";
        public int Lead, Valor, Intel, Politics;
        public int Growth;
        /// <summary>四维成长经验（统·武·智·政，0..2000；每 100 = +1，上限 +20）。</summary>
        public int[] Exp = new int[4];
        public int Birth, Debut, Death;
        public OfficerStatus Status = OfficerStatus.Absent;
        /// <summary>势力编号；没有势力 = -1（0 号是真的势力）。</summary>
        public int Force = -1;
        /// <summary>所在的城（编号）；在部队里、路上 = 出发的城；没有 = -1。</summary>
        public int CastleIdx = -1;
        public string Castle = "";
        public int? TacticId;
        public string Action = "";
        public string Kokujin = "";

        /// <summary>登场了、能用：在势力里任职，或是浪人。</summary>
        public bool InPlay => Status == OfficerStatus.Serving || Status == OfficerStatus.Ronin;
        /// <summary>人还在，只是暂时用不了：被俘，或在别家当人质。名单里照常显示，免得以为人没了。</summary>
        public bool Held => Status == OfficerStatus.Captive || Status == OfficerStatus.Hostage;
        /// <summary>特典武将：生年 1400、没年 1700 是游戏里的占位（游戏自己也用这两个数认）。</summary>
        public bool Bonus => Birth == 1400 && Death == 1700;

        // ---- 刷新后算好的显示值（避免每次重绘都重算）----
        public string GrowthName = "";
        public string TacticName = "";
        /// <summary>「登场」列：是 / 浪人 / 俘虏 …；还没登场的写元服年。见 Store.DebutOf。</summary>
        public string DebutText = "—";
        public string CorpsLabel = "—";
        public string CastleText => string.IsNullOrEmpty(Castle) ? "—" : Castle;
        public string ActionText => string.IsNullOrEmpty(Action) ? "—" : Action;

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

    public sealed class Castle
    {
        public string Id = "";
        public int Idx;
        public string Name = "", Kind = "";
        public bool IsMain;
        public int Force;
        public long Population;
        public int CurrentSoldiers, Loyalty;
        public int Commercial, Koku, Barrack, CommercialMax, KokuMax, BarrackMax;
        public long MaxLevy, MaxStanding, LevyBase, StandingBase;
        public int F8, F9, P11, P12, P45, PolicyModStand;
        public List<(string name, int v8, int v9)> FacilityDetail = new List<(string, int, int)>();
        /// <summary>城下区块（游戏「建設」画面里城周围的地块，每城最多 10 格），按格号排。</summary>
        public List<District> Districts = new List<District>();

        // 刷新后绑定
        public List<int> Officers = new List<int>();
        public int NOfficers;
        public long Troops => MaxLevy + MaxStanding;
    }

    /// <summary>城下区块：类型和上限、设施、特产、相连的区块。全部从内存读（城池记录里的 10 格区画）。</summary>
    public sealed class District
    {
        public const int Koku = 0, Commerce = 1, Barrack = 2, Undeveloped = -1;
        /// <summary>格号（0–9）；界面上显示成 1–10。</summary>
        public int Slot;
        /// <summary>Koku / Commerce / Barrack；三项上限都是 0 = Undeveloped（还没开发，游戏里是灰色地块）。</summary>
        public int Kind = Undeveloped;
        /// <summary>这一格给城池加的上限（石高 / 商业 / 兵舍其中之一）；各格合计 = 城池对应的上限。</summary>
        public int Cap;
        /// <summary>现在开发到多少（各小格的开发值相加；同类各格合计 = 城池的当前值）。</summary>
        public int Cur;
        /// <summary>已建设施、正在建的设施、特产（游戏原文）；没有 = ""。</summary>
        public string Facility = "", Building = "", Resource = "";
        /// <summary>相连的区块格号（游戏里悬停区块时画的连线）。</summary>
        public List<int> Links = new List<int>();
        /// <summary>边界多边形（游戏地图坐标：x 向东、y 向南，同一城的各格在同一坐标系里）。</summary>
        public List<(int x, int y)> Poly = new List<(int, int)>();
        /// <summary>已建设施、特产在「城郭」表（GameTables.Facilities）里的序号；没有 = -1。</summary>
        public int FacId = -1, ResId = -1;
        /// <summary>格数（区块的大小）。上限 = 3 × 格数 × (适性 + 1)。</summary>
        public int Cells;
        /// <summary>
        /// 石高 / 商业 / 兵舍三种适性：Apt = 区块本身的基础值，Inc = 设施加成（本格设施的「本区画」加成 + 相连各格设施的「邻接区画」加成）。
        /// 游戏只给已开发的格存 Inc（未开发的格存 0，开发后才算）。
        /// </summary>
        public int[] Apt = new int[3], Inc = new int[3];

        public string KindText => KindName(Kind);
        public static string KindName(int k) => k == Koku ? "石高" : k == Commerce ? "商业" : k == Barrack ? "兵舍" : "未开发";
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
        /// <summary>表格「效果」列：有触发效果时前面加「〔触发〕」记号（放前面，效果长被截断也看得到；全文在悬停 / 详情里）。</summary>
        public string EffectCell => Trigger.Length == 0 ? Effect : "〔触发〕" + Effect;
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
