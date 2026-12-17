namespace IronFlow.Core
{
    /// <summary>队伍标识。</summary>
    public enum Team : byte
    {
        None = 0,
        Red = 1,
        Blue = 2,
    }

    public static class TeamUtil
    {
        public static Team Other(this Team t) => t switch
        {
            Team.Red => Team.Blue,
            Team.Blue => Team.Red,
            _ => Team.None,
        };

        public static bool Same(Team a, Team b) => a != Team.None && a == b;
    }

    /// <summary>
    /// 单位在雷达/大地图上的存活状态。死亡状态需要在小地图上保留一段时间
    /// (由 <see cref="Core.Combat.Timeline"/> 决定何时移除)。
    /// </summary>
    public enum UnitState : byte
    {
        Alive = 0,
        Downed = 1,   // 倒地(可选模式用)
        Dead = 2,
        Spectating = 3,
    }

    /// <summary>
    /// 敌人被"发现"的来源。绝不无条件全图透视：只有以下来源能在小/大地图上留下敌情标记。
    /// </summary>
    [System.Flags]
    public enum IntelSource : byte
    {
        None = 0,
        Sight = 1 << 0,      // 直接视野(含队友共享)
        Footstep = 1 << 1,   // 静步以外的脚步声
        Gunshot = 1 << 2,    // 枪声(方向性弱, 用扇形近似)
        HitTaken = 1 << 3,   // 我方被打中, 知道 shooter 大致方向
        RadioCall = 1 << 4,  // 队友报点(X 键 ping)
        BombBeep = 1 << 5,   // C4 蜂鸣
    }

    /// <summary>
    /// 全局运行时状态 —— 小地图(HUD Radar)与战术大地图(TacticalMap)的唯一数据源。
    /// 两个 UI 只读取本对象, 不各自缓存位置信息, 从而保证"位置/朝向/状态完全同步"。
    /// 单机模式下它就是本地权威状态; 联机模式下由 <c>Net.SnapshotMerger</c> 写入。
    /// </summary>
    public sealed class RuntimeState
    {
        public const string MapIdNone = "";

        public string MapId = MapIdNone;

        /// <summary>key = 单位 id。</summary>
        public readonly System.Collections.Generic.Dictionary<int, UnitIntel> Units = new();

        public int LocalUnitId = -1;

        /// <summary>C4 状态 (爆破模式)。</summary>
        public BombIntel Bomb = new();

        /// <summary>比分: [Red, Blue]。</summary>
        public int[] Scores = new int[2];

        public string ModeId = "team_deathmatch";
        public float MatchTimeRemaining;
        public string MatchPhaseText = "";

        public UnitIntel? Local => Units.TryGetValue(LocalUnitId, out var u) ? u : null;

        public UnitIntel GetOrCreate(int id)
        {
            if (!Units.TryGetValue(id, out var u))
            {
                u = new UnitIntel { Id = id };
                Units[id] = u;
            }
            return u;
        }

        public void Remove(int id) => Units.Remove(id);

        public void Clear()
        {
            Units.Clear();
            Bomb = new BombIntel();
            Scores[0] = Scores[1] = 0;
        }

        public System.Collections.Generic.IEnumerable<UnitIntel> OfTeam(Team t)
        {
            foreach (var u in Units.Values)
                if (u.Team == t) yield return u;
        }
    }

    /// <summary>单个单位在地图层面上的全部信息 (小地图与大地图共用)。</summary>
    public sealed class UnitIntel
    {
        public int Id;
        public string Name = "";
        public Team Team = Team.None;
        public bool IsLocal;
        public bool IsBot;
        public int SlotNumber;          // 队友编号 1..N, 小地图上显示
        public int RoleIndex;           // 角色索引, 用于小队配色

        // --- 位置/朝向 (世界坐标: XZ 平面; Yaw 弧度, 0 = +X) ---
        public float PosX, PosY, PosZ;
        public float Yaw;               // 水平朝向
        public float Pitch;

        public UnitState State = UnitState.Alive;
        public float Health01 = 1f;
        public float Armor01 = 1f;

        // --- 情报 ---
        /// <summary>已知情报来源。None 时该单位不会显示在雷达上 (防透视)。</summary>
        public IntelSource Known = IntelSource.None;

        /// <summary>首次被感知的时间戳 (秒), 用于淡出。</summary>
        public float LastSeenTime = -1f;
        public float LastHeardTime = -1f;
        public float LastUpdateReal;

        /// <summary>位置不确定度 (米)。声音情报比视野情报误差大。</summary>
        public float PositionUncertainty;

        /// <summary>携带 C4。</summary>
        public bool CarriesBomb;
        /// <summary>掉落/放置的 C4 位置 (地图标记)。</summary>
        public bool HasDroppedBombMarker;
        public float DroppedBombX, DroppedBombZ;

        /// <summary>正在下包/拆包 (大地图上显示进度环)。</summary>
        public bool PerformingObjective;
        public float ObjectiveProgress01;
        public ObjectiveKind ObjectiveKind = ObjectiveKind.None;

        /// <summary>换弹中 (可选雷达提示)。</summary>
        public bool Reloading;

        /// <summary>死亡时间, 用于延迟移除尸体标记。</summary>
        public float DiedAt = -1f;

        /// <summary>该单位最近一次开火的方向 (用于受击/枪声方向提示)。</summary>
        public float LastShotYaw;

        public bool VisibleToTeam => State == UnitState.Alive;
    }

    public enum ObjectiveKind : byte
    {
        None = 0,
        Planting = 1,
        Defusing = 2,
    }

    /// <summary>C4 在地图层的状态。</summary>
    public sealed class BombIntel
    {
        public bool Present;
        public bool Planted;
        public bool Defused;
        public bool Exploded;
        public Team CarrierTeam = Team.None;
        public int CarrierUnitId = -1;
        public string SiteId = "";           // "A" / "B"
        public float PlantX, PlantZ;
        public float TimeToExplode = -1f;    // 下包后倒计时
        public float DefuseProgress01;
        public bool BeingDefused;
    }
}