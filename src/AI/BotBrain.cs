using Godot;
using IronFlow.Combat;
using IronFlow.Core;
using System;
using System.Collections.Generic;

namespace IronFlow.AI
{
    /// <summary>
    /// 机器人开火所需的最小武器契约。
    /// <para>宿主 (任务 B 的 <c>IronFlow.Combat.WeaponInstance</c>) 只要包一层适配器即可:
    /// <c>CanFireNow</c> 映射到"弹匣有余弹 且 不在换弹 且 冷却结束",
    /// <c>FireAt</c> 映射到"把枪口转向 aimDirection 并打一发 hitscan",
    /// <c>Reload</c> 映射到装填。</para>
    /// </summary>
    public interface IBotWeapon
    {
        /// <summary>true = 此刻可以开火 (弹匣非空、不在换弹、冷却结束)。</summary>
        bool CanFireNow { get; }

        /// <summary>
        /// 朝指定方向开火。
        /// </summary>
        /// <param name="worldTargetPoint">希望命中的世界点 (头部或躯干)。</param>
        /// <param name="aimDirection">枪口朝向 (单位向量)。命中判定以此为准, 而不是直接指向 targetPoint。</param>
        void FireAt(Vector3 worldTargetPoint, Vector3 aimDirection);

        /// <summary>装填。</summary>
        void Reload();
    }

    /// <summary>
    /// 目标点行为契约 (爆破模式的下包/拆包)。
    /// <para>任务 D 的 <c>IronFlow.Modes.Demolition</c> 实现它并注入到 <see cref="BotBrain.Objective"/>。
    /// 未注入时机器人只会站到包点上, 不会假装下包。</para>
    /// </summary>
    public interface IObjectiveHandler
    {
        /// <summary>开始下包/拆包。返回 false = 当前不允许 (例如不是持包者)。</summary>
        bool BeginObjective(UnitBody actor);

        /// <summary>
        /// 该单位的目标物操作是否仍在进行 (模式层登记表里还有它)。
        /// <para>进度由模式层每帧统一推进 (见 <c>Demolition.TickBotObjectives</c>);
        /// 机器人侧**不再自己调 TickObjective 推进**, 只靠这个查询观察完成/被打断,
        /// 从而清掉自己的 <c>_planting</c> 锁存。两处都推进 = 2 倍速 (§CJ)。</para>
        /// </summary>
        bool IsObjectiveActive(UnitBody actor);

        /// <summary>被打断/放弃。</summary>
        void CancelObjective(UnitBody actor);

        /// <summary>该单位是否携带 C4。</summary>
        bool IsCarrier(UnitBody actor);

        /// <summary>
        /// 该单位本回合是不是**防守方** (C4 放下后负责拆包的一方)。
        /// 攻防每回合互换 (Demolition._attackTeam), 所以不能按队伍常量判;
        /// BotBrain 的 ShouldDefuse 开关是"模式是爆破"级别的, 不含队伍信息。
        /// </summary>
        bool IsDefender(UnitBody actor);

        /// <summary>当前该单位应去的目标包点 id ("A"/"B")。</summary>
        string TargetSiteId(UnitBody actor);
    }

    /// <summary>机器人战术状态。</summary>
    public enum BotState : byte
    {
        Patrol = 0,      // 沿路线巡逻
        Alert = 1,       // 听到/看到动静, 正在靠近或转头
        Engage = 2,      // 交火中
        Reposition = 3,  // 换个位置打
        Flank = 4,       // 绕后
        GuardSite = 5,   // 守点
        Retreat = 6,     // 残血撤退
        Dead = 7,        // 已死亡, 等复活
    }

    /// <summary>出生时的角色分工。</summary>
    public enum BotRole : byte
    {
        Attacker = 0,    // 进攻: 推 site_a / site_b / mid
        Defender = 1,    // 防守: 守 guard_a / guard_b / nest_*
        PushMid = 2,     // 团队竞技: 全员压中 / 压敌方出生
    }

    /// <summary>
    /// 机器人大脑 —— 驱动一个已存在的 <see cref="UnitBody"/>, 不继承它。
    ///
    /// <para>宿主场景的搭建方式:</para>
    /// <code>
    /// Node3D (单位根)
    ///  └─ UnitBody            (res://scenes/units/unit.tscn, 任务 G/B 提供)
    ///       └─ BotBrain       (本脚本, 作为 UnitBody 的子节点或场景根)
    /// </code>
    /// <para>然后在 Inspector 里把 <c>Body</c> 指到那个 UnitBody。
    /// 宿主负责在生成机器人前调用 <see cref="Configure"/> 注入地图/状态/武器/导航。</para>
    ///
    /// <para>决策频率由 <c>config_global.yaml</c> 的 <c>bot.tick_think</c> 控制 (默认 0.12s),
    /// 而不是每帧。每帧只做移动与开火这两件必须高频的事。</para>
    /// </summary>
    public partial class BotBrain : Node
    {
        // ------------------------------------------------------------------
        // 注入点
        // ------------------------------------------------------------------

        /// <summary>被驱动的单位。必须由宿主在启动前设置。</summary>
        [Export] public UnitBody? Body { get; set; }

        /// <summary>武器。为 null 时机器人只会移动不会开火 (便于单元测试/占位)。</summary>
        [Export] public IBotWeapon? Weapon { get; set; }

        /// <summary>目标点处理器 (爆破模式)。为 null 时下包行为退化为"站住不动"。</summary>
        [Export] public IObjectiveHandler? Objective { get; set; }

        /// <summary>导航图。为 null 时 <see cref="_Ready"/> 里会按 Map 自动建。</summary>
        [Export] public BotNavigator? Navigator { get; set; }

        // ---- 导航图健康度 (诊断/测试用; GDScript 通过 brain.get("NavMainComponentSize") 读取) ----

        /// <summary>导航图主连通分量节点数 (0 = 未建图)。</summary>
        public int NavMainComponentSize => Navigator?.MainComponentSize ?? 0;
        /// <summary>导航图连通分量个数 (未建图 = 0)。</summary>
        public int NavComponentCount => Navigator?.ComponentCount ?? 0;
        /// <summary>导航图节点总数 (手写 + 自动栅格)。</summary>
        public int NavNodeCount => Navigator?.Nodes.Count ?? 0;
        /// <summary>导航图是否已经过物理射线复核。</summary>
        public bool NavVerified => Navigator?.IsPhysicsVerified ?? false;

        /// <summary>
        /// 诊断/测试用: 用本机器人的导航图求"世界坐标 A → B"的路径点数 (含起终点)。
        /// 0 = 不可达或图未建好 (A* 失败时 <see cref="BotNavigator.FindPath"/> 返回空表)。
        /// 不会改动机器人当前的寻路/卡住状态, 可随时调用。
        /// </summary>
        public int NavProbePathPoints(Vector3 fromWorld, Vector3 toWorld)
        {
            var nav = Navigator;
            if (nav == null || !nav.IsGraphBuilt) return 0;
            return nav.FindPathWorld(fromWorld, toWorld).Count;
        }

        /// <summary>感知层。为 null 时 <see cref="_Ready"/> 里会自动建。</summary>
        [Export] public BotPerception? Perception { get; set; }

        /// <summary>共享运行时状态 (雷达数据源)。由宿主注入。</summary>
        public RuntimeState? Runtime { get; set; }

        /// <summary>地图数据。由宿主注入; 导航图与出生点都从这里取。</summary>
        public MapData? Map { get; set; }

        /// <summary>同场所有单位 (避让 + 找敌人 + 声音归因)。由宿主注入。</summary>
        public IReadOnlyList<UnitBody>? PeerUnits { get; set; }

        /// <summary>爆破模式: 是否应该去下包。由 Demolition 模式每帧/每 tick 设置。</summary>
        [Export] public bool ShouldPlant { get; set; }

        /// <summary>
        /// 是否启用"去拆包"意图。爆破模式由装配层置真 (与 <see cref="ShouldPlant"/> 同一套机制)。
        ///
        /// <para>为什么单独一个开关而不复用 ShouldPlant: 语义不同 ——
        /// ShouldPlant 是"我这队要下包", ShouldDefuse 是"我这队要拆包"。
        /// 装配层目前对两个都置真 (机器人两件事都可能做), 但**分开命名**
        /// 便于以后按队伍/角色差异化, 也让"谁开的这个开关"在读代码时一目了然。</para>
        /// </summary>
        [Export] public bool ShouldDefuse { get; set; }

        /// <summary>当前模式 id ("team_deathmatch" / "demolition")。影响复活延迟与角色分配。</summary>
        [Export] public string ModeId { get; set; } = "team_deathmatch";

        /// <summary>当前角色。由 <see cref="AssignRole"/> 在出生时设定; 宿主也可覆盖。</summary>
        [Export] public BotRole Role { get; set; } = BotRole.Attacker;

        /// <summary>当前战术状态 (只读, 给 HUD/调试用)。</summary>
        public BotState CurrentState { get; private set; } = BotState.Patrol;

        /// <summary>当前锁定的敌人 (只读)。</summary>
        public UnitBody? Target { get; private set; }

        /// <summary>调试: 把状态机变化打到控制台。</summary>
        [Export] public bool DebugLog { get; set; }

        // ------------------------------------------------------------------
        // 来自 config_global.yaml 的 bot: 段 —— 由 Configure() 注入, 这里只放兜底默认值
        // ------------------------------------------------------------------

        private float _tickThink = 0.12f;
        private float _reactionMin = 0.16f;
        private float _reactionMax = 0.42f;
        private float _aimTurnSpeed = 7.5f;
        private float _aimErrorRad = 0.042f;      // 2.4°
        private float _burstPauseMin = 0.12f;
        private float _burstPauseMax = 0.55f;
        private float _preferredRange = 12.0f;
        private float _hearRange = 34.0f;
        private float _sightRange = 90.0f;
        private float _fovRad = Godot.Mathf.DegToRad(130.0f);
        private float _strafeMin = 0.5f;
        private float _strafeMax = 1.4f;
        private float _headshotChance = 0.18f;

        // 移动参数 (对齐 config 的 player: 段)
        private float _speedRun = 5.4f;
        private float _speedWalk = 3.1f;

        // ------------------------------------------------------------------
        // 运行时状态
        // ------------------------------------------------------------------

        private float _thinkTimer;
        private float _reactionTimer;        // > 0 表示还在反应延迟里, 不开枪
        private float _burstTimer;           // > 0 表示正在射击间隔里
        private int _shotsInBurst;
        private float _strafeTimer;
        private float _strafeDir;            // -1..1
        private float _objectiveProgress;
        private bool _planting;
        private float _repositionTimer;

        /// <summary>
        /// 本 tick 的状态是"刚切入"的 (SetState 换状态时置真, Think 分发完状态 tick 后清掉)。
        /// 用于"切入某状态时立刻按该状态的意图重设导航目标" —— 原来 TickAlert / TickReposition /
        /// TickFlank / TickRetreat 只在 IsPathFinished 或卡住时才 SetGoal, 而刚切状态时机器人手里
        /// 还揣着上一个状态的目标 (巡逻点等), 于是它会先走去旧目标、最多 2.5 秒卡住检测超时后才
        /// 换目标 (§CN #3 剩余项)。
        /// </summary>
        private bool _stateFresh;
        private float _guardHoldTimer;

        // ---- 目标物赶路状态 (爆破模式下包/拆包的"走过去") ----

        /// <summary>
        /// 上一次为"下包/拆包"设的导航目标。**只在它变化时才 ClearGoal + SetGoal。**
        ///
        /// <para>原来每次 Tick 都无条件 ClearGoal + SetGoal, 这不只是浪费:
        /// <see cref="BotNavigator.SetGoal"/> 会把卡住检测的锚点复位
        /// (_stuckAnchor / _stuckAnchorTime / _lastProgressTime), 于是
        /// <c>UpdateStuckDetection</c> 的"2.5 秒内位移不足 0.35 米"判定
        /// **每 0.12 秒就被清一次, 永远不会触发** —— 撞墙/走不通的机器人
        /// 会一直朝同一个走不到的点推, 从不换目标。</para>
        /// </summary>
        private Vector3 _objectiveGoal;
        private bool _hasObjectiveGoal;

        /// <summary>是否曾经设过目标 (_objectiveGoal 是否有效) —— 与 _hasObjectiveGoal 分开:
        /// 超时放弃后 _hasObjectiveGoal=false (状态机接管), 但仍记得是**同一个**目标,
        /// 不能因为"标记被清"就把它当成"目标变了"再续一次预算 (§CN #2)。</summary>
        private bool _hasObjectiveGoalEver;

        /// <summary>本次目标已超时放弃 (锁存到目标变化 / 到达 / 复活为止)。</summary>
        private bool _objectiveGaveUp;

        /// <summary>赶路预算耗尽的时刻 (秒, 引擎时钟)。用完就不再强行赶路。</summary>
        private float _objectiveTravelDeadline;

        private readonly List<NavNode> _patrolRoute = new();
        private int _patrolIndex;
        private bool _routeReversed;
        private System.Random _rng = new();

        private float _yaw;                  // 当前朝向 (弧度, 0 = +X)
        private float _pitch;
        private Vector2 _lastFootstepAnchor;  // 上次报脚步时的俯视位置
        private float _stepSpeedThreshold = 2.2f;   // config: player.step_speed_threshold
        private float _stepDistance = 2.2f;         // 每走这么多米报一次脚步

        /// <summary>是否已初始化完成。</summary>
        public bool IsReady { get; private set; }

        // ------------------------------------------------------------------
        // 宿主入口
        // ------------------------------------------------------------------

        /// <summary>
        /// 宿主在把机器人放进场景前调用一次, 注入所有外部依赖并读取配置表。
        /// <paramref name="configBot"/> 是 <c>data/config_global.yaml</c> 里 <c>bot:</c> 段的键值表
        /// (通常来自 <c>GameConfig.Current.Bots</c>); 传 null 时用本文件的兜底默认值。
        /// <para>导航图按地图缓存, 多机器人共享同一张图 (建图只跑一次)。</para>
        /// </summary>
        public void Configure(MapData map, RuntimeState? runtime,
            Godot.Collections.Dictionary? configBot = null, Godot.Collections.Dictionary? configPlayer = null)
        {
            Map = map;
            Runtime = runtime;
            ReadConfig(configBot, configPlayer);

            // 导航图: 图是每地图共享的 (建图只跑一次), 但路径/卡住/避让状态是每机器人自己的
            if (Navigator == null || !ReferenceEquals(Navigator.Map, map))
                Navigator = new BotNavigator(map);
            if (!Navigator.IsGraphBuilt)
            {
                var shared = BotNavigator.SharedGraphFor(map);
                if (!Navigator.AttachSharedGraph(shared))
                    Navigator.BuildGraph(false);   // 共享模板不可用时退回自建 (栅格)
            }
            Navigator.Self = Body;
            Navigator.Peers = PeerUnits;

            // 感知层
            if (Perception == null) Perception = new BotPerception(Body, runtime, map);
            else Perception.Bind(map, runtime);
            Perception.SetObserver(Body);
            Perception.SightRange = _sightRange;
            Perception.FovDeg = Godot.Mathf.RadToDeg(_fovRad);
            Perception.HearRange = _hearRange;
            Perception.PeerUnits = PeerUnits;
            Perception.SoundHeard += OnSoundHeard;

            if (Body != null)
            {
                _yaw = Body.GlobalRotation.Y;
                _pitch = Body.GlobalRotation.X;
            }
        }

        /// <summary>从配置表读取 bot: 段。所有键名与 data/config_global.yaml 一致。</summary>
        private void ReadConfig(Godot.Collections.Dictionary? bot, Godot.Collections.Dictionary? player)
        {
            if (bot != null)
            {
                _tickThink = Num(bot, "tick_think", _tickThink);
                _reactionMin = Num(bot, "reaction_time_min", _reactionMin);
                _reactionMax = Num(bot, "reaction_time_max", _reactionMax);
                _aimTurnSpeed = Num(bot, "aim_turn_speed", _aimTurnSpeed);
                _aimErrorRad = Godot.Mathf.DegToRad(Num(bot, "aim_error_deg", 2.4f));
                _burstPauseMin = Num(bot, "burst_pause_min", _burstPauseMin);
                _burstPauseMax = Num(bot, "burst_pause_max", _burstPauseMax);
                _preferredRange = Num(bot, "preferred_range", _preferredRange);
                _hearRange = Num(bot, "hear_range", _hearRange);
                _sightRange = Num(bot, "sight_range", _sightRange);
                _headshotChance = Num(bot, "headshot_chance", _headshotChance);

                // strafe_change_interval 是个 [min, max] 数组
                if (bot.ContainsKey("strafe_change_interval"))
                {
                    Variant vArr = bot["strafe_change_interval"];
                    if (vArr.VariantType == Variant.Type.Array)
                    {
                        var arr = (Godot.Collections.Array)vArr;
                        if (arr.Count >= 2)
                        {
                            _strafeMin = (float)arr[0].AsDouble();
                            _strafeMax = (float)arr[1].AsDouble();
                        }
                    }
                }
            }

            if (player != null)
            {
                _speedRun = Num(player, "speed_run", _speedRun);
                _speedWalk = Num(player, "speed_walk", _speedWalk);
                // respawn_delay_team 不再在这里读 —— 复活延迟的唯一来源是
                // 模式层的 match.tdm_respawn_delay (复活已收敛到模式层)。
                // 留着不读也不会怎样, 但"读了没人用"就是 §BD 那种死字段的温床。
            }
        }

        private static float Num(Godot.Collections.Dictionary d, string key, float def)
        {
            if (!d.ContainsKey(key)) return def;
            Variant v = d[key];
            return v.VariantType switch
            {
                Variant.Type.Int => (float)v.AsDouble(),
                Variant.Type.Float => (float)v.AsDouble(),
                _ => def,
            };
        }

        /// <summary>
        /// 出生/复活后调用: 分配角色、挑巡逻路线、进入 Patrol。
        /// 宿主在实例化机器人后调用一次; <see cref="Body"/> 的 Respawn 之后也会被内部调用。
        /// </summary>
        public void Spawn(BotRole role, Vector3 spawnWorldPos)
        {
            Role = role;
            Target = null;
            _planting = false;
            _objectiveProgress = 0f;
            ClearObjectiveTravel();
            _shotsInBurst = 0;
            _burstTimer = 0f;
            _reactionTimer = 0f;
            _repositionTimer = 0f;
            _guardHoldTimer = 0f;
            _thinkTimer = 0f;
            _strafeTimer = 0f;
            _strafeDir = 0f;
            _lastFootstepAnchor = default;

            if (Body != null)
            {
                Body.GlobalPosition = spawnWorldPos;
                _yaw = Body.GlobalRotation.Y;
            }

            BuildPatrolRoute();
            SetState(BotState.Patrol);

            if (Navigator != null)
            {
                // 【第一个巡逻点 = _patrolRoute[0] (BuildPatrolRoute 特意挑的"离出生最近"点)】
                // 原来调 NextPatrolNode() —— 它先 `_patrolIndex++` 再取, 于是开局直接
                // 跳过 0 号点, 从 1 号点开始。 (§CN #3)
                var first = _patrolRoute.Count > 0 ? _patrolRoute[0] : null;
                if (first != null) Navigator.SetGoal(NodeWorldOf(first));
            }

            if (DebugLog)
                GD.Print($"[BotBrain] {Body?.UnitId} 出生 role={Role} state=Patrol");
        }

        /// <summary>
        /// 模式层复活 / 爆破新回合复位时调用 —— 统一入口是 <c>MatchMode.RespawnUnit</c>。
        ///
        /// <para><b>为什么必须有这个入口</b>: 死亡时 <see cref="HandleDeath"/> 把状态置为
        /// <see cref="BotState.Dead"/>, 而 <see cref="Think"/> 的 <c>case BotState.Dead: break;</c>
        /// 没有任何出口 —— 看不见敌人时永远出不来。模式层复活只调了 <c>UnitBody.Respawn</c>
        /// (身体活了), 从没通知过 BotBrain: TDM 复活后的机器人、爆破新回合的机器人
        /// 会卡在 Dead / 上一回合的旧状态、旧巡逻路线、旧赶路锁存里原地不动。</para>
        ///
        /// <para>这里一次性重置: 撤掉未完成的目标物、清赶路锁存、重算角色、重建巡逻路线、
        /// 状态回到 Patrol。弹药/武器状态由调用方 (MatchMode.RespawnUnit) 负责。</para>
        /// </summary>
        public void ResetForRespawn(Vector3 spawnWorldPos, float yaw)
        {
            var body = Body;
            if (body != null && GodotObject.IsInstanceValid(body))
            {
                // 死亡/换回合前正在下包: 让模式侧撤掉登记, 否则 _planting 锁存会残留。
                if (_planting) Objective?.CancelObjective(body);

                // UnitBody.Respawn 只写位置/血量/Intel.Yaw, 不改节点旋转;
                // 而 Spawn 从 Body.GlobalRotation.Y 读 _yaw —— 先把复活朝向写进去。
                body.GlobalRotation = new Vector3(0f, yaw, 0f);
            }

            _pitch = 0f;
            AssignRole();
            Spawn(Role, spawnWorldPos);
        }

        // ------------------------------------------------------------------
        // Godot 生命周期
        // ------------------------------------------------------------------

        public override void _EnterTree()
        {
            base._EnterTree();

            // Body 可能是在 Inspector 里指的, 也可能宿主还没设 —— 两种情况都要能起来
            if (Body == null)
            {
                Body = GetParentOrNull<UnitBody>();
                if (Body == null)
                    GD.PushWarning("[BotBrain] 没有 Body: 请在 Inspector 里指派, 或把 BotBrain 挂在 UnitBody 下面。");
            }

            if (Map != null && Perception == null)
            {
                // 宿主只设了 Map 没调 Configure 的兜底路径
                Perception = new BotPerception(Body, Runtime, Map);
                Perception.SoundHeard += OnSoundHeard;
            }
            if (Map != null && Navigator == null)
            {
                Navigator = new BotNavigator(Map);
                if (!Navigator.IsGraphBuilt)
                {
                    var shared = BotNavigator.SharedGraphFor(Map);
                    if (!Navigator.AttachSharedGraph(shared)) Navigator.BuildGraph(false);
                }
            }
            if (Navigator != null && Body != null) Navigator.Self = Body;
            if (Navigator != null) Navigator.Peers = PeerUnits;
            if (Perception != null) Perception.PeerUnits = PeerUnits;

            // 物理空间此时才真正就绪 (_EnterTree 里世界已挂上), 补做建图时的射线复核。
            // 只跑一次: VerifyWithPhysics 内部有 _physicsVerified 门闩。
            Navigator?.VerifyWithPhysics();

            IsReady = true;
        }

        public override void _ExitTree()
        {
            base._ExitTree();
            if (Perception != null)
            {
                Perception.SoundHeard -= OnSoundHeard;
                Perception.Dispose();
            }
            IsReady = false;
        }

        public override void _Process(double delta)
        {
            var body = Body;
            if (!IsReady || body == null) return;
            if (!GodotObject.IsInstanceValid(body)) return;

            // --- 死亡: 等复活延迟后重生并回到 Patrol ---
            if (body.State != UnitState.Alive)
            {
                HandleDeath((float)delta);
                return;
            }

            float dt = (float)delta;

            // 【单帧 dt 上限 (§CN)】
            //
            // 卡顿帧 (切场景/GC/磁盘) 的 delta 可能是几百毫秒 → MoveAndSlide 拿着这个
            // dt 算的位移会一步跨过薄墙 / 冲出地图边界。MatchMode.Tick 早就有同样的
            // 0.1s 上限, 这里一直没加。
            if (dt > 0.1f) dt = 0.1f;

            // --- 思考节拍 ---
            _thinkTimer -= dt;
            if (_thinkTimer <= 0f)
            {
                _thinkTimer = _tickThink;
                Think();
            }

            // --- 高频部分: 移动 + 开火 ---
            TickMovement(dt);
            TickCombat(dt);
            EmitFootsteps();
        }

        // ------------------------------------------------------------------
        // 死亡 / 复活
        // ------------------------------------------------------------------

        private void HandleDeath(float dt)
        {
            if (CurrentState != BotState.Dead) SetState(BotState.Dead);

            Target = null;
            _planting = false;
            ClearObjectiveTravel();
            Navigator?.ClearGoal();

            // 【复活已收敛到模式层, 机器人不再自己复活】
            //
            // 原来这里有一条完整的自持复活链: _respawnTimer 计时 →
            // PickSafeSpawn 选点 → Body.Respawn → Spawn。
            // 它是三套并行复活链之一 (另外两套: MatchMode.TickRespawns 与
            // MatchRunner.TickLocalRespawn), 各有一份**不同的**选点算法,
            // 且这条链**没有 MatchOver 闸门** —— 对局结束后结算画面上
            // 机器人照样死、照样站起来。
            //
            // 现在"死了多久站起来"由模式层的复活队列统一决定
            // (TeamDeathmatch.TickRespawns → MatchMode.RespawnUnit, 延迟取
            //  match.tdm_respawn_delay, 有 MatchOver 闸门, 选点是硬淘汰版)。
            // 机器人只需要保持 Dead 状态, 等模式层把 Body.Respawn 调了,
            // 下一帧 _Process 走 Alive 分支时 Think 会把状态切回巡逻。
            //
            // 爆破模式"回合内不复活"也是同一处表达: Demolition 根本不入队,
            // 不需要 ModeId == "demolition" 这种类型硬编码。
        }
        // ------------------------------------------------------------------
        // 角色分配
        // ------------------------------------------------------------------

        /// <summary>
        /// 按模式与队伍分配角色。
        /// <para>团队竞技: 全员 <see cref="BotRole.PushMid"/> —— 大家都往中/敌方出生压。</para>
        /// <para>爆破: 按 <see cref="IObjectiveHandler.TargetSiteId"/> 或随机分成进攻方/防守方,
        /// 进攻方拿 site_a/site_b/mid 节点, 防守方拿 guard_a/guard_b/nest_* 节点。</para>
        /// </summary>
        public void AssignRole()
        {
            var body = Body;
            if (body == null) return;

            if (ModeId == "team_deathmatch")
            {
                Role = BotRole.PushMid;
                return;
            }

            // 爆破: 持包者一定算进攻方
            if (Objective != null && Objective.IsCarrier(body))
            {
                Role = BotRole.Attacker;
                return;
            }

            // 没有目标点信息时按 UnitId 奇偶分队 (确定性, 不会每次都变)
            int parity = Math.Abs(body.UnitId) % 2;
            Role = parity == 0 ? BotRole.Attacker : BotRole.Defender;

            if (DebugLog) GD.Print($"[BotBrain] {body.UnitId} 分配角色 {Role}");
        }

        // ------------------------------------------------------------------
        // 巡逻路线
        // ------------------------------------------------------------------

        /// <summary>按角色挑一条巡逻/驻守路线 (基于节点 tag)。</summary>
        private void BuildPatrolRoute()
        {
            var nav = Navigator;
            _patrolRoute.Clear();
            _patrolIndex = 0;
            _routeReversed = false;
            if (nav == null || !nav.IsGraphBuilt) nav?.BuildGraph(false);
            if (nav == null) return;

            List<NavNode> pool;
            switch (Role)
            {
                case BotRole.Defender:
                    // 守点: guard_a / guard_b / nest_*
                    pool = new List<NavNode>();
                    pool.AddRange(nav.NodesWithTag("guard_a"));
                    pool.AddRange(nav.NodesWithTag("guard_b"));
                    foreach (var n in nav.Nodes)
                        foreach (var t in n.Tags)
                            if (t.StartsWith("nest_") && !pool.Contains(n)) pool.Add(n);
                    if (pool.Count == 0) pool.AddRange(nav.NodesWithTag("site_a"));
                    break;

                case BotRole.PushMid:
                    // 团队竞技: 压中路
                    pool = nav.NodesWithTag("mid");
                    if (pool.Count == 0) pool.AddRange(nav.NodesWithTag("route_mid"));
                    if (pool.Count == 0) pool.AddRange(nav.Nodes);
                    break;

                default:
                    // 进攻: site_a / site_b / mid 轮换
                    pool = new List<NavNode>();
                    pool.AddRange(nav.NodesWithTag("site_a"));
                    pool.AddRange(nav.NodesWithTag("site_b"));
                    pool.AddRange(nav.NodesWithTag("mid"));
                    if (pool.Count == 0) pool.AddRange(nav.Nodes);
                    break;
            }

            if (pool.Count == 0) return;

            // 从离自己最近的那个开始, 避免"出生在家门口却要去地图另一头"
            Vector2 me = Body != null ? MapData.WorldToTopDown(Body.GlobalPosition) : Vector2.Zero;
            int best = 0;
            float bestD = float.MaxValue;
            for (int i = 0; i < pool.Count; i++)
            {
                float d = me.DistanceTo(pool[i].Pos);
                if (d >= bestD) continue;
                bestD = d;
                best = i;
            }
            _patrolRoute.Add(pool[best]);

            // 再挑 2 个不同的点, 形成一条小环线
            int guard = 0;
            while (_patrolRoute.Count < 3 && guard++ < pool.Count * 3)
            {
                var cand = pool[_rng.Next(pool.Count)];
                bool dup = false;
                foreach (var p in _patrolRoute) if (p == cand) { dup = true; break; }
                if (dup) continue;
                _patrolRoute.Add(cand);
            }
        }

        private NavNode? NextPatrolNode()
        {
            if (_patrolRoute.Count == 0) return null;
            _patrolIndex++;
            if (_patrolIndex >= _patrolRoute.Count)
            {
                // 走完一圈 → 掉头。
                //
                // 【反转后必须跳过 [0]】反转后的 [0] 还是**刚才站着的那个点**
                // (例: [A,B,C] 走到 C → 反转成 [C,B,A]) —— 原来 `_patrolIndex = 0`
                // 直接把它当"下一个点"返回: 下一 tick 的 IsPathFinished 立刻成立
                // (就在脚下 ≤1.2m), 白吃一个 tick, 原地"到站"一次再往 B 走。
                // 掉头后的下一个点应是 [1] (来路上刚走过的相邻点)。 (§CN #3)
                _routeReversed = !_routeReversed;
                if (_routeReversed) _patrolRoute.Reverse();
                _patrolIndex = _patrolRoute.Count > 1 ? 1 : 0;
            }
            return _patrolRoute[_patrolIndex];
        }

        // ------------------------------------------------------------------
        // 状态机
        // ------------------------------------------------------------------

        private void SetState(BotState s)
        {
            if (CurrentState == s) return;
            CurrentState = s;
            _stateFresh = true;
            if (DebugLog && Body != null)
                GD.Print($"[BotBrain] {Body.UnitId}: {CurrentState}");
        }

        /// <summary>每个 tick_think 跑一次的决策。</summary>
        private void Think()
        {
            var body = Body;
            if (body == null || !GodotObject.IsInstanceValid(body)) return;
            if (body.State != UnitState.Alive) { SetState(BotState.Dead); return; }

            Perception?.PruneMemory(20f);
            Perception?.PruneSoundCache();

            // 刷新目标: 优先已锁定的, 其次扫一遍找新的
            UpdateTarget();

            // 低血 -> 撤退
            if (body.Health <= body.MaxHealth * 0.25f && CurrentState != BotState.Retreat)
            {
                SetState(BotState.Retreat);
                _repositionTimer = 0f;
            }

            var dispatchedState = CurrentState;
            switch (CurrentState)
            {
                case BotState.Patrol: TickPatrol(body); break;
                case BotState.Alert: TickAlert(body); break;
                case BotState.Engage: TickEngage(body); break;
                case BotState.Reposition: TickReposition(body); break;
                case BotState.Flank: TickFlank(body); break;
                case BotState.GuardSite: TickGuardSite(body); break;
                case BotState.Retreat: TickRetreat(body); break;
                case BotState.Dead: break;
            }
            // 只对"切进来的这一刻"有效: 本 tick 分发完毕、状态没再变 → 消费掉;
            // 若状态 tick 里又 SetState (如 Engage→Retreat), 标志留给下一 tick 的新状态。
            if (CurrentState == dispatchedState) _stateFresh = false;

            // 下包意图优先级最高 (爆破模式)
            if (ShouldPlant) TickPlantIntent(body);

            // 拆包意图: 和"走到包点"是同一类问题 ——
            // Demolition.TickBotAutoDefuse 只在"防守方已经站在 C4 旁边"时才动作,
            // **"走过去"这一步没人负责**。不补的话防守方永远不会拆包,
            // 实测进攻方 4:0 单方面碾压 (ISSUES_LOG §AE4)。
            if (ShouldDefuse) TickDefuseIntent(body);
        }

        /// <summary>
        /// 拆包意图: C4 已放下时, 防守方赶路去它旁边。
        ///
        /// <para><b>为什么需要</b>: <c>Demolition.TickBotAutoDefuse</c> 的判据是
        /// <c>WithinDefuseReachFrom(u, bombPos)</c> —— 人已经到跟前了才成立。
        /// 而机器人对 C4 的位置**一无所知** (全文件搜不到 PlantX/PlantZ),
        /// 巡逻路线也不会特意绕到包点。于是"走过去"永远不会发生。</para>
        ///
        /// <para>和 <see cref="TickPlantIntent"/> 里补的那段是**同一个模式**:
        /// 状态机负责战斗, 目标物意图负责赶路, 两者都在 Tick 末尾追加。</para>
        /// </summary>
        private void TickDefuseIntent(UnitBody body)
        {
            // 注意属性名是 **Runtime** 不是 State (BotBrain 里叫 Runtime)。
            var st = Runtime;
            if (st == null) return;

            var bomb = st.Bomb;
            if (bomb == null || !bomb.Planted) return;

            // 【坐标系: PlantX / PlantZ 是**世界坐标**, 不是俯视坐标】
            //
            // 写这一行时的假设是"BombIntel 存俯视 (PlantX, PlantZ), 所以要按
            // TopDownToWorld 的 (x, h, -y) 把 z 取负"。**那个假设是错的。**
            //
            // Demolition.CompletePlant 写的是:
            //     bomb.PlantX = u.GlobalPosition.X;
            //     bomb.PlantZ = u.GlobalPosition.Z;      // ← 已经是世界 Z
            //
            // 所以这里再取一次负, 得到的导航目标是 C4 关于 z=0 的**镜像点**。
            // 后果: 防守方一路朝镜像点走, 到那儿之后就停住 (镜像点通常落在
            // 地图外的实心区/墙上, 导航图上最近的节点也就那几个),
            // **永远进不了 2.2m 的拆包半径** —— 正是"距离从 27 米缩到 12 米
            // 就再也不动了"的直接原因 (ISSUES_LOG §AE6)。
            //
            // 判据: 同一个 PlantZ 在仓库里有两种读法, 而且它们互相矛盾 ——
            //   · Demolition.WithinDefuseReachFrom / Detonate 按**世界 Z** 用 (正确)
            //   · 本函数原来按**俯视 y** 用 (错误, 多取了一次负)
            // 两个消费者打架 = 必有一处错。WithDefuseReach 那条能和玩家路径
            // 对上 (玩家走 CanDefuse → 同一个 WithinDefuseReach), 所以错的是这里。
            Vector3 bombPos = new(bomb.PlantX, body.GlobalPosition.Y, bomb.PlantZ);

            // 【只有防守方才去拆包】ShouldDefuse 是装配层按"模式是爆破"统一打开的
            // (不分队伍), 而攻防每回合互换 —— 不判队的话进攻方也会跑去 C4 旁边站桩
            // (TickBotAutoDefuse 又不让进攻方拆): 攻守 9 个人全挤在 C4 上。
            var obj = Objective;
            if (obj != null && !obj.IsDefender(body)) return;

            // 已经进了拆包圈 (2.2m; 停止距离 2.0 留 0.2 余量) → 交给 TickBotAutoDefuse
            // 【原来是 3.0m: 在 2.2~3.0 之间就停止赶路、又不满足拆包判定 —— 死区 (§CN #2)】
            float dist = body.GlobalPosition.DistanceTo(bombPos);
            if (dist <= DefuseApproachStopMeters) return;

            // 交火/撤退中不打断战斗 —— 顶着枪声去拆包等于白给
            if (CurrentState == BotState.Engage || CurrentState == BotState.Retreat) return;

            TravelTo(body, bombPos, 30f);
        }

        /// <summary>
        /// 为"目标物赶路"(下包/拆包) 设导航目标, 并保证**没有任何状态机能把它盖掉**。
        ///
        /// <para><b>必须挡住 Reposition</b>: 这是"距离在缩短但从没进过 3 米"的第二个真因。
        /// 调用方原来会 <c>SetState(BotState.Reposition)</c>, 而
        /// <see cref="TickReposition"/> 在同一批 tick 里跑, 它做的是:
        /// <code>if (Target == null) { SetState(Patrol); return; }</code>
        /// 以及
        /// <code>if (nav.IsPathFinished || stuck) { ...nav.SetGoal(环上某点...); }</code>
        /// 两条路径都会**把刚设好的 bombPos 目标立刻换成别的目标**。
        /// 没有敌人时的第一条尤其致命: 切进 Reposition 的第一次 tick 就被打回 Patrol,
        /// 而 <see cref="TickPatrol"/> 用的是巡逻路线的下一个节点 —— 于是
        /// "走过去"这一步实际上又被巡逻路线接管了, 只能碰巧路过 C4。</para>
        ///
        /// <para>这里不改状态机, 而是把"正在为哪个目标物赶路"记下来,
        /// 让 <see cref="TickReposition"/> / <see cref="TickPatrol"/> 在赶路期间
        /// 不要覆盖导航目标。战斗状态 (Engage/Flank) 仍然优先 —— 顶枪拆包是白给。</para>
        /// </summary>
        /// <param name="body">执行赶路的单位。</param>
        /// <param name="goalWorld">目标世界坐标。</param>
        /// <param name="travelSeconds">赶路预算 (秒)。超时后放弃强推, 让状态机正常接管,
        /// 避免"永远朝一个走不到的点推"把机器人锁死。</param>
        private void TravelTo(UnitBody body, Vector3 goalWorld, float travelSeconds)
        {
            // 目标变了 (例如 C4 被换点、或从下包切成拆包) → 重新给预算
            //
            // 【超时必须是"锁存"的, 不能靠清 _hasObjectiveGoal 来表达 (§CN #2)】
            // 旧写法: 超时 → `_hasObjectiveGoal = false; return;`。可是调用方
            // (TickPlantIntent / TickDefuseIntent) 每个 tick 都会再调一次 TravelTo ——
            // 下一 tick 看到 `!_hasObjectiveGoal` 就判成"目标变了" → 重新
            // deadline = now + travelSeconds。于是超时**永远不成立** (1 tick 死循环),
            // "超时后放弃强推"是句空话。
            // 现在: 用 _hasObjectiveGoalEver 记住"同一个目标", 用 _objectiveGaveUp 锁存
            // "已放弃" —— 目标没变就直接 return, 不碰 deadline 也不碰导航;
            // 目标换了才会清掉放弃标记、重新给预算。
            bool sameGoal = _hasObjectiveGoalEver
                            && (goalWorld - _objectiveGoal).LengthSquared() <= 1.0f;

            float now = (float)(Godot.Time.GetTicksMsec() / 1000.0);
            if (!sameGoal)
            {
                _objectiveTravelDeadline = now + travelSeconds;
                _hasObjectiveGoal = true;
                _hasObjectiveGoalEver = true;
                _objectiveGaveUp = false;
                _objectiveGoal = goalWorld;
            }
            else if (_objectiveGaveUp || now > _objectiveTravelDeadline)
            {
                if (!_objectiveGaveUp)
                {
                    // 预算用完: 放弃这一次赶路, 把导航交还给状态机; 但记住"已经放弃",
                    // 下一个 tick 同一目标再来时不重新计时。
                    _objectiveGaveUp = true;
                    _hasObjectiveGoal = false;
                }
                return;
            }

            var nav = Navigator;
            if (nav == null) return;

            // 目标没变且路径还在 → 什么都不做。
            // 原来每 0.12 秒 ClearGoal+SetGoal 一次, 会把 BotNavigator 的卡住检测锚点
            // 反复复位, 于是 UpdateStuckDetection 永远不成立 —— 走不通的机器人
            // 会一直朝同一个点推, 从不换路。
            if (sameGoal && nav.HasGoal && !nav.IsPathFinished) return;

            nav.ClearGoal();
            nav.SetGoal(goalWorld);
        }

        /// <summary>
        /// 当前是否正在为某个目标物赶路。是 → 状态机不要覆盖导航目标。
        /// <para>只排除 Reposition / Patrol / GuardSite 这类"移动意图"状态;
        /// Engage / Flank / Retreat / Alert 是战斗行为, 优先于赶路 (见 <see cref="TickDefuseIntent"/>
        /// 里"交火中不打断战斗"那条)。</para>
        /// </summary>
        private bool IsTravelingForObjectives => _hasObjectiveGoal;

        /// <summary>
        /// 清掉"正在赶路"标记。**到达目标 / 目标物完成 / 死亡复活 / 死亡期间都必须调**
        /// —— 它是一个只会被少数出口清掉的锁存状态, 漏一个出口就会永久卡住
        /// (PROJECT_MEMORY §8.11: 加锁存状态时先问"它什么时候该被丢弃")。
        /// </summary>
        private void ClearObjectiveTravel()
        {
            _hasObjectiveGoal = false;
            _hasObjectiveGoalEver = false;
            _objectiveGaveUp = false;
            _objectiveGoal = Vector3.Zero;
            _objectiveTravelDeadline = 0f;
        }

        /// <summary>
        /// 离 C4 多近就算"到了", 不再赶路 (米)。
        /// 必须 **小于** 拆包判定半径 2.2m (<c>Demolition.DefuseReachMeters</c>) ——
        /// 原来写 3.0: 机器人在 2.2~3.0m 之间就停止被驱动, 又够不到拆包判定 (死区 §CN #2)。
        /// 取 2.0 留 0.2m 余量: 进入这个圈时已经在拆包圈内, TickBotAutoDefuse 的
        /// "站定 0.6s" 必然成立。
        /// </summary>
        private const float DefuseApproachStopMeters = 2.0f;

        /// <summary>刷新/校验当前锁定目标。</summary>
        private void UpdateTarget()
        {
            var body = Body;
            var per = Perception;
            if (body == null || per == null) return;

            // 已有目标还看得见就继续用 (避免目标在两人之间跳动)
            if (Target != null)
            {
                if (!GodotObject.IsInstanceValid(Target) || Target.State != UnitState.Alive)
                {
                    Target = null;
                }
                else if (per.CanSee(Target))
                {
                    return;
                }
                else
                {
                    // 暂时看不见: 给 2 秒缓冲再丢
                    var mem = per.GetMemory(Target.UnitId);
                    if (mem == null || !mem.IsFresh(2.0f)) Target = null;
                }
            }

            if (Target != null) return;

            Target = per.NearestVisibleEnemy();
            if (Target != null && CurrentState is BotState.Patrol or BotState.GuardSite)
                SetState(BotState.Alert);
        }

        private void TickPatrol(UnitBody body)
        {
            var nav = Navigator;
            if (nav == null) return;

            // 正在为下包/拆包赶路 → 巡逻路线不要抢目标
            // (TickPlantIntent / TickDefuseIntent 在本函数**之后**跑, 但下一个 tick
            // 又从这里开始, 所以巡逻必须在赶路期间主动让路)
            if (IsTravelingForObjectives) return;

            // 走到巡逻点就换下一个
            if (nav.IsPathFinished)
            {
                var next = NextPatrolNode();
                if (next != null) nav.SetGoal(NodeWorldOf(next));
            }
            else if (nav.UpdateStuckDetection(body.GlobalPosition, _tickThink))
            {
                // 卡住 -> 重挑路线上的点
                var next = NextPatrolNode();
                if (next != null) nav.SetGoal(NodeWorldOf(next));
            }

            // 防守方在守点区域里站着不动更符合战术
            if (Role == BotRole.Defender && InOwnSite(body))
            {
                SetState(BotState.GuardSite);
                _guardHoldTimer = 0f;
            }
        }

        private void TickAlert(UnitBody body)
        {
            var nav = Navigator;
            var per = Perception;
            if (nav == null || per == null) return;

            if (Target != null && per.CanSee(Target))
            {
                SetState(BotState.Engage);
                _reactionTimer = _reactionMin + (float)_rng.NextDouble() * (_reactionMax - _reactionMin);
                return;
            }

            // 有记忆里的最后位置 -> 走过去看看
            Vector3? lastKnown = null;
            foreach (var m in per.Memory)
            {
                if (m.Team == Team.None || m.Team == body.Team) continue;
                if (!m.IsFresh(8f)) continue;
                lastKnown = m.LastPos;
                break;
            }

            if (lastKnown.HasValue)
            {
                // 【刚切入 Alert / 卡住 / 走完 → 立刻把目标换成最后已知位置】
                // 原来只有 IsPathFinished || 卡住 才 SetGoal: 从 Patrol 切进 Alert 时手里
                // 还是巡逻点目标, 会先走去巡逻点 (最多 2.5 秒卡住超时) 才回头找敌人 (§CN #3)。
                // 已经在往 lastKnown 走的时间段里 (距离 ≤1.5m, 即 GoalWorld 就是它) 不重复 SetGoal
                // —— SetGoal 会复位卡住检测锚点, 每 0.12 秒设一次等于把卡住检测废掉。
                bool stuckA = nav.UpdateStuckDetection(body.GlobalPosition, _tickThink);
                if (_stateFresh || stuckA || nav.DistanceToGoal(lastKnown.Value) > 1.5f)
                    nav.SetGoal(lastKnown.Value);

                // 走到附近还没人 -> 放弃, 回巡逻
                if (nav.DistanceToGoal(body.GlobalPosition) < 2.5f)
                {
                    _repositionTimer += _tickThink;
                    if (_repositionTimer > 3f)
                    {
                        _repositionTimer = 0f;
                        Target = null;
                        SetState(BotState.Patrol);
                        BuildPatrolRoute();
                    }
                }
            }
            else
            {
                // 什么都没剩下 -> 回巡逻
                Target = null;
                SetState(BotState.Patrol);
            }
        }

        private void TickEngage(UnitBody body)
        {
            var per = Perception;
            if (per == null) { SetState(BotState.Patrol); return; }

            if (Target == null || !per.CanSee(Target))
            {
                // 看不见了 -> 去最后已知位置 (Alert), 而不是愣在原地
                if (Target == null) { SetState(BotState.Patrol); return; }
                SetState(BotState.Alert);
                return;
            }

            float dist = body.GlobalPosition.DistanceTo(Target.GlobalPosition);

            // 残血 -> 撤
            if (body.Health <= body.MaxHealth * 0.25f)
            {
                SetState(BotState.Retreat);
                return;
            }

            // 太远 -> 靠近; 太近 -> 后撤到 preferred_range
            if (dist > _preferredRange * 1.8f)
            {
                SetState(BotState.Reposition);
                _repositionTimer = 0f;
            }
            else if (dist < _preferredRange * 0.45f)
            {
                // 太近了, 靠 strafe 拉开一点距离 (在 TickMovement 里体现)
                _strafeDir = _rng.Next(2) == 0 ? 1f : -1f;
            }

            // 偶尔绕后: 距离合适且没被打的时候
            if (_repositionTimer <= 0f && _rng.NextDouble() < 0.06f)
            {
                SetState(BotState.Flank);
                _repositionTimer = 4f + (float)_rng.NextDouble() * 4f;
            }
            else
            {
                _repositionTimer -= _tickThink;
            }
        }

        private void TickReposition(UnitBody body)
        {
            var nav = Navigator;
            var per = Perception;
            if (nav == null || per == null) { SetState(BotState.Patrol); return; }

            // 【正在为下包/拆包赶路 → 不要覆盖导航目标】
            //
            // 原来这个函数有两条路会立刻把调用方刚设好的目标物目标换掉:
            //   ① Target == null → SetState(Patrol) 然后 return
            //      (紧接着 TickPatrol 用巡逻路线的节点把目标改掉)
            //   ② IsPathFinished || 卡住 → nav.SetGoal(离目标 preferredRange 的环上某点)
            // 爆破模式下 C4 常常在几百米外、周围没敌人, ① 几乎每次 tick 都成立,
            // 于是"走过去"从来没真正生效过。
            if (IsTravelingForObjectives)
            {
                _repositionTimer = 0f;
                return;
            }

            if (Target == null) { SetState(BotState.Patrol); return; }

            float dist = body.GlobalPosition.DistanceTo(Target.GlobalPosition);
            if (dist <= _preferredRange * 1.3f && per.CanSee(Target))
            {
                SetState(BotState.Engage);
                return;
            }

            // 挑一个离目标既不太近也不太远的点 (避开脚下这个点 → 真正机动起来)
            bool stuckR = nav.UpdateStuckDetection(body.GlobalPosition, _tickThink);
            float ringDist = nav.HasGoal ? nav.DistanceToGoal(Target.GlobalPosition) : -1f;
            bool goalIsRing = nav.HasGoal && System.MathF.Abs(ringDist - _preferredRange) <= _preferredRange * 0.6f;
            if (_stateFresh || !goalIsRing || stuckR)
            {
                // 刚切入 / 当前目标不是环上点 (手里还是巡逻点之类的旧目标) / 卡住 → 立刻重挑
                var node = PickRingNode(Target.GlobalPosition, _preferredRange, body.GlobalPosition);
                if (node != null) nav.SetGoal(NodeWorldOf(node));
                else if (!goalIsRing) nav.SetGoal(Target.GlobalPosition);
            }
            else if (nav.IsPathFinished)
            {
                // 到了环上当前点 → 换下一个环上点 (原地站桩不是"机动")
                var node = PickRingNode(Target.GlobalPosition, _preferredRange, body.GlobalPosition);
                if (node != null) nav.SetGoal(NodeWorldOf(node));
            }

            _repositionTimer += _tickThink;
            if (_repositionTimer > 6f) { _repositionTimer = 0f; SetState(BotState.Engage); }
        }

        private void TickFlank(UnitBody body)
        {
            var nav = Navigator;
            var per = Perception;
            if (nav == null || per == null) { SetState(BotState.Patrol); return; }

            if (Target == null) { SetState(BotState.Patrol); return; }

            _repositionTimer -= _tickThink;
            if (_repositionTimer <= 0f)
            {
                SetState(BotState.Engage);
                return;
            }

            // 绕后 = 去目标侧后方约 90° 的节点。刚切入 Flank 时立刻重设目标 (原来要等旧目标走完, §CN #3)
            if (_stateFresh || nav.IsPathFinished || nav.UpdateStuckDetection(body.GlobalPosition, _tickThink))
            {
                // 【传目标朝向, 不是自己的朝向 (§CN)】
                // 侧翼是相对**目标**的视线定义的。原来传的是 body.GlobalRotation.Y
                // (自己的朝向) → 算出来的"侧面"其实是相对自己视线的侧面。
                var node = PickFlankNode(Target.GlobalPosition, Target.GlobalRotation.Y);
                if (node != null) nav.SetGoal(NodeWorldOf(node));
            }

            // 绕路途中发现更好打的目标就切回交火
            if (per.CanSee(Target)) SetState(BotState.Engage);
        }

        private void TickGuardSite(UnitBody body)
        {
            var nav = Navigator;
            if (nav == null) return;

            _guardHoldTimer += _tickThink;

            // 守点时每隔一段时间换个站位, 避免成为固定靶
            if (_guardHoldTimer > 6f + (float)_rng.NextDouble() * 6f)
            {
                _guardHoldTimer = 0f;
                var node = RandomNodeWithTags(nav, new[] { "guard_a", "guard_b", "site_a", "site_b" });
                if (node != null) nav.SetGoal(NodeWorldOf(node));
            }

            // 敌人打到家门口 -> 回到巡逻/交火
            if (Target != null)
            {
                float d = nav.DistanceToGoal(body.GlobalPosition);
                if (d < 8f || PerceiveThreatNear(body, 18f)) SetState(BotState.Engage);
            }
        }

        private void TickRetreat(UnitBody body)
        {
            var nav = Navigator;
            if (nav == null) return;

            // 撤退 = 往自家出生点方向跑
            var map = Map;
            if (map != null && Body != null)
            {
                var spawns = map.SpawnPoints(Body.Team);
                if (spawns != null && spawns.Count > 0)
                {
                    var nearest = spawns[0];
                    float bestD = float.MaxValue;
                    foreach (var s in spawns)
                    {
                        float d = MapData.WorldToTopDown(body.GlobalPosition).DistanceTo(s);
                        if (d >= bestD) continue;
                        bestD = d;
                        nearest = s;
                    }
                    Vector3 homeGoal = MapData.TopDownToWorld(nearest.X, nearest.Y, 0f);
                    // 【刚切入 Retreat 时立刻改目标】原来只看 IsPathFinished/卡住: 残血切入时
                    // 目标还是交火时的巡逻点/环上点 → 先往那边走最多 2.5 秒才回头往回撤 (§CN #3)。
                    // 已经在往出生点走 (目标 ≈ 出生点 ≤1.5m) 时不重复 SetGoal, 免得复位卡住检测。
                    bool stuckT = nav.UpdateStuckDetection(body.GlobalPosition, _tickThink);
                    if (_stateFresh || stuckT || nav.DistanceToGoal(homeGoal) > 1.5f)
                        nav.SetGoal(homeGoal);
                }
            }

            // 血回上来了 ( prototype 里靠脱战回血) 或者跑到安全区就回巡逻
            if (body.Health > body.MaxHealth * 0.5f)
            {
                SetState(BotState.Patrol);
                BuildPatrolRoute();
            }
        }

        /// <summary>
        /// 本队该下的那个包点的**世界坐标** (取 POI 矩形中心)。找不到返回 null。
        ///
        /// <para>为什么需要: <see cref="TickPlantIntent"/> 原来只在"人已经站在包点里"
        /// 时才动作, "走到包点"这一步没人负责 —— 见那里的注释。</para>
        /// </summary>
        private Vector3? ObjectiveSiteWorld(UnitBody body)
        {
            var map = Map;
            if (map == null || Objective == null || body == null) return null;

            string want = Objective.TargetSiteId(body);
            if (string.IsNullOrEmpty(want)) return null;

            string kind = want == "A" ? "site_a" : "site_b";
            foreach (var p in map.Poi)
            {
                if (p == null || p.Kind != kind) continue;

                // MapPoi 直接带 Pos (俯视坐标), Godot 世界坐标是 (x, y, -y)。
                // 注意 MapPoi **没有** Center 属性 —— 那是 MapBox 的, 别搞混 (踩过)。
                Vector2 c = p.Pos;
                return MapData.TopDownToWorld(c.X, c.Y, 0f);
            }
            return null;
        }

        /// <summary>下包意图: 站在包点里不动, 推进目标点进度。</summary>
        private void TickPlantIntent(UnitBody body)
        {
            var map = Map;
            if (map == null) return;

            // 找当前所在的 site POI
            MapPoi? site = null;
            foreach (var p in map.Poi)
            {
                if (p.Kind != "site_a" && p.Kind != "site_b") continue;
                if (!p.Rect.HasPoint(MapData.WorldToTopDown(body.GlobalPosition))) continue;
                site = p;
                break;
            }

            if (site == null)
            {
                if (_planting) { _planting = false; _objectiveProgress = 0f; Objective?.CancelObjective(body); }

                // 【不在包点里 → 先走过去】
                //
                // 原来这里直接 return, 于是"到包点"这一步**没人负责**:
                //   · 巡逻路线由 BuildPatrolRoute 的 default 分支挑
                //     (site_a / site_b / mid 轮换), 但那是**多目标轮换**,
                //     机器人可能正走在 mid 上
                //   · 而且一旦进入 Engage / Alert / Reposition, 巡逻目标就被
                //     战斗行为覆盖掉了
                //
                // 实测诊断 (持包机器人, ShouldPlant=True Role=Attacker Objective=有):
                //   包点在 A (俯视 x=3..13.5), 机器人一直在 x≈38 附近打转,
                //   状态在 Engage / Alert 之间来回切 —— **整局都没走到过 A**。
                //
                // 所以持包且**没有在交火**时, 直接把目标设成本队该下的那个包点。
                // 交火中不打断战斗 (那样会被白打), 等脱战了再赶路。
                if (Objective != null && Objective.IsCarrier(body)
                    && CurrentState != BotState.Engage
                    && CurrentState != BotState.Retreat)
                {
                    Vector3? goal = ObjectiveSiteWorld(body);
                    if (goal.HasValue) TravelTo(body, goal.Value, 45f);
                }
                return;
            }

            // 站定 —— 已经到了, 赶路结束, 清掉标记让状态机接管
            ClearObjectiveTravel();
            Navigator?.ClearGoal();

            // 【进度只由模式层推进 —— 这里只观察结果 (§CJ)】
            //
            // 原来这里每 0.12s 调一次 Objective.TickObjective(body, _tickThink),
            // 而 Demolition.TickObjectiveActors 每帧又调 TickBotObjectives(delta)
            // 对同一个 _botObjectiving 再 AdvanceObjective 一次 ⇒ 下包 2 倍速
            // (1.6s 而不是 3.2s)。现在唯一的推进点 = Demolition.TickBotObjectives。
            if (_planting)
            {
                if (Objective == null || !Objective.IsObjectiveActive(body))
                {
                    // 已完成 (下包成功) 或被打断 (受击/离范围) → 清锁存, 恢复移动/开火
                    _planting = false;
                    _objectiveProgress = 0f;
                }
            }
            else
            {
                if (Objective == null)
                {
                    // 没有目标点处理器: 只是站着, 不假装下包
                    return;
                }
                if (!Objective.IsCarrier(body)) return;
                if (!Objective.BeginObjective(body)) return;
                _planting = true;
                _objectiveProgress = 0f;
            }
        }

        // ------------------------------------------------------------------
        // 感知事件
        // ------------------------------------------------------------------

        /// <summary>听到声音 -> 进入 Alert, 并把注意力转向声源方向。</summary>
        private void OnSoundHeard(SoundCue cue)
        {
            var body = Body;
            if (body == null || !GodotObject.IsInstanceValid(body)) return;
            if (body.State != UnitState.Alive) return;
            if (CurrentState == BotState.Dead) return;

            // 响度太低 (= 很远/隔墙) 的声音不值得中断当前行为
            if (cue.Loudness01 < 0.25f && CurrentState is BotState.Engage or BotState.GuardSite) return;

            // 把朝向粗略转向声源 (不是精确瞄准 —— 声音只有方向)
            Vector3 to = cue.WorldPos - body.GlobalPosition;
            if (to.LengthSquared() > 1e-4f)
                _yaw = MathF.Atan2(-to.Z, to.X);

            if (CurrentState is BotState.Patrol or BotState.GuardSite)
            {
                SetState(BotState.Alert);
                _repositionTimer = 0f;
            }

            // 归因到具体单位时直接锁定, 省得再扫一遍
            if (cue.SourceUnitId >= 0 && Perception != null && Perception.PeerUnits != null)
            {
                foreach (var u in Perception.PeerUnits)
                {
                    if (u == null || u.UnitId != cue.SourceUnitId) continue;
                    if (u.Team == body.Team) continue;

                    // 【只有真的看得见才锁定为开火目标 (§CN)】
                    //
                    // TickCombat 只要 Target != null 就开枪。而声音归因会直接把
                    // Target = u —— 于是**隔着墙听到枪声就对着墙开火**
                    // (审计: OnSoundHeard 不验 LOS)。
                    // 看不见的声音交给 per.Memory (Alert 会去"看"那个位置), 不当开火目标。
                    if (Perception.CanSee(u)) Target = u;
                    break;
                }
            }
        }

        // ------------------------------------------------------------------
        // 移动 (每帧)
        // ------------------------------------------------------------------

        private void TickMovement(float dt)
        {
            var body = Body;
            var nav = Navigator;
            if (body == null || nav == null) return;

            float speed = _speedRun;
            bool inCombat = CurrentState is BotState.Engage or BotState.Reposition or BotState.Flank;

            // 交火时放慢脚步 (也降低脚步声暴露)
            if (inCombat) speed = _speedWalk * 1.15f;
            if (_planting) speed = 0f;

            // strafe 方向按 strafe_change_interval 切换
            _strafeTimer -= dt;
            if (_strafeTimer <= 0f)
            {
                _strafeTimer = _strafeMin + (float)_rng.NextDouble() * (_strafeMax - _strafeMin);
                _strafeDir = _rng.Next(3) switch { 0 => -1f, 1 => 1f, _ => 0f };
                nav.FlipStrafeSign();
            }

            Vector3 desired = nav.ComputeMoveVelocity(body.GlobalPosition, dt, speed,
                inCombat ? _strafeDir : 0f);

            // 平滑加速 (避免瞬间起步/急停)
            Vector3 accel = (desired - body.Velocity) * System.MathF.Min(1f, dt * 10f);
            body.Velocity = new Vector3(body.Velocity.X + accel.X, body.Velocity.Y, body.Velocity.Z + accel.Z);

            // 重力: CharacterBody3D 自己不会加重力, 需要 AI 侧补。
            // Vector3 是值类型且 Velocity 是属性 —— 必须先读进局部变量改完再整体写回。
            Vector3 vel = body.Velocity;
            if (!body.IsOnFloor())
                vel += Vector3.Down * 9.8f * dt;
            else if (vel.Y < 0f)
                vel.Y = -0.5f;   // 贴地, 防止下坡时飘
            body.Velocity = vel;

            body.MoveAndSlide();

            // 朝向: 交火时瞄准目标, 否则朝移动方向
            float targetYaw = _yaw;
            if (Target != null && GodotObject.IsInstanceValid(Target) && inCombat)
                targetYaw = AimYawToward(Target.GlobalPosition);
            else if (desired.LengthSquared() > 0.01f)
                targetYaw = MathF.Atan2(-desired.Z, desired.X);

            _yaw = RotateToward(_yaw, targetYaw, _aimTurnSpeed * dt);
            body.GlobalRotation = new Vector3(_pitch, _yaw, 0f);

            // 把运动状态同步给 intel (雷达速度提示 / 脚步声判定)
            float speed01 = speed > 0.01f ? System.Math.Clamp(body.Velocity.Length() / _speedRun, 0f, 1f) : 0f;
            body.ReportMotion(speed01, _yaw, false, inCombat);
        }

        /// <summary>
        /// 脚步声: 移动超过阈值距离就报一次, 静步时不报。
        ///
        /// <para><b>两条输出</b>:</para>
        /// <list type="number">
        /// <item>感知层 (<see cref="BotPerception.ReportFootstep"/>): 机器人"听"玩家脚步, 原有逻辑不动。</item>
        /// <item>EventBus (<see cref="FootstepEvent"/>): 玩家"听"机器人脚步 —— 听声辨位。
        /// 之前 <c>src/AI</c> 零发布, 敌人走路对玩家完全无声, 竞技硬伤。</item>
        /// </list>
        ///
        /// <para><b>姿态区别 (竞技公平性关键)</b>:</para>
        /// <list type="bullet">
        /// <item>跑步 (> 阈值): 正常响度。</item>
        /// <item>走路 (IsWalking): 不发声 —— 与玩家静步同一契约。</item>
        /// <item>蹲下 (IsCrouching): 响度打 4 折, 且几乎必然低于阈值不发声。</item>
        /// </list>
        ///
        /// <para><b>节流</b>: 距离门 (每 2.2 米一步) 天然把步频与速度挂钩;
        /// 另加 12 次/秒的全局上限 (<see cref="IronFlow.Audio.AudioBus.Allow"/>),
        /// 多机器人同屏时防止脚步声糊成噪音。站着不动速度为 0, 距离门永远不过, ≈ 0 次。</para>
        /// </summary>
        private void EmitFootsteps()
        {
            var body = Body;
            if (body == null) return;
            if (body.State != UnitState.Alive) return;

            // config: player.step_speed_threshold = 2.2 m/s —— 慢于这个速度不算脚步声
            if (body.Velocity.Length() < _stepSpeedThreshold) return;

            Vector2 td = MapData.WorldToTopDown(body.GlobalPosition);
            if (_lastFootstepAnchor.X == 0f && _lastFootstepAnchor.Y == 0f)
            {
                _lastFootstepAnchor = td;
                return;
            }

            // 每走够 stepDistance 报一次脚步 (对齐真实脚步节奏, 而不是每帧刷屏)
            if (td.DistanceTo(_lastFootstepAnchor) < _stepDistance) return;
            _lastFootstepAnchor = td;

            // 静步: 主动慢走或交火中的谨慎移动不发声。
            // 这是"静步有意义"的另一半 —— 另一半在 BotPerception.ReportFootstep 的 silent 分支。
            bool silent = body.IsWalking || CurrentState == BotState.Engage;
            BotPerception.ReportFootstep(body.GlobalPosition, body.Team, body.UnitId, silent);

            // ---- EventBus: 玩家听见机器人脚步 ----
            // 蹲下响度 4 折; 静步不发声 (与感知层同一判定)。
            if (silent) return;
            float loudness = System.Math.Clamp(body.Velocity.Length() / _speedRun, 0.2f, 1f);
            if (body.IsCrouching) loudness *= 0.4f;

            var session = Game.GameSession.Instance;
            var bus = session != null ? session.Bus : null;

            if (bus == null) return;

            // 节流: 全局脚步声 12 次/秒 (AudioBus.Allow 的滑动窗口)。
            // AudioBus.Instance 为 null (音频未拉起) 时 Allow 帮不上, 直接放行 ——
            // 事件本身对雷达仍有意义, 声音缺失不是节流要解决的事。
            var audio = IronFlow.Audio.AudioBus.Instance;
            if (audio != null && !audio.Allow("footstep")) return;

            bus.Publish(new Game.FootstepEvent
            {
                UnitId = body.UnitId,
                Team = body.Team,
                Position = body.GlobalPosition,
                Loudness01 = loudness,
            });
        }

        // ------------------------------------------------------------------
        // 战斗 (每帧)
        // ------------------------------------------------------------------

        private void TickCombat(float dt)
        {
            var body = Body;
            var wpn = Weapon;
            if (body == null || wpn == null) return;
            if (body.State != UnitState.Alive) return;
            if (_planting) return;

            // 反应延迟: 刚看到人时有一段不可开火的窗口
            if (_reactionTimer > 0f)
            {
                _reactionTimer -= dt;
                return;
            }

            if (Target == null || !GodotObject.IsInstanceValid(Target)) return;
            if (Target.State != UnitState.Alive) return;

            // 射击间隔 (burst pause)
            if (_burstTimer > 0f)
            {
                _burstTimer -= dt;
                return;
            }

            if (!wpn.CanFireNow)
            {
                wpn.Reload();
                _burstTimer = 0.25f;
                return;
            }

            // 瞄准: 转向目标 + aim_error_deg 抖动 + 偶尔瞄头
            Vector3 aimPoint = AimPoint(Target);
            Vector3 from = BotPerception.EyeHeightOf(body);
            Vector3 dir = (aimPoint - from).Normalized();
            dir = ApplyAimError(dir);

            wpn.FireAt(aimPoint, dir);

            // 连发节奏: 打几发停一下
            _shotsInBurst++;
            if (_shotsInBurst >= 3 + _rng.Next(4))
            {
                _shotsInBurst = 0;
                _burstTimer = _burstPauseMin + (float)_rng.NextDouble() * (_burstPauseMax - _burstPauseMin);
            }
            else
            {
                _burstTimer = 0.1f;   // 连发中的最小间隔, 实际射速由武器的 CanFireNow 决定
            }
        }

        /// <summary>选瞄准点: 按 headshot_chance 决定瞄头还是瞄躯干。</summary>
        private Vector3 AimPoint(UnitBody target)
        {
            if (_rng.NextDouble() < _headshotChance) return target.HeadPosition;
            return target.CenterPosition;
        }

        /// <summary>给瞄准方向叠加 aim_error_deg 量级的抖动。</summary>
        private Vector3 ApplyAimError(Vector3 dir)
        {
            if (_aimErrorRad <= 0f) return dir;
            float yawErr = (float)((_rng.NextDouble() * 2.0 - 1.0) * _aimErrorRad);
            float pitchErr = (float)((_rng.NextDouble() * 2.0 - 1.0) * _aimErrorRad * 0.6f);
            // 绕世界上轴转 yaw, 再绕右轴转 pitch
            Basis yawB = Basis.Identity.Rotated(Vector3.Up, yawErr);
            Vector3 d1 = yawB * dir;
            Vector3 right = d1.Cross(Vector3.Up).Normalized();
            Basis pitchB = Basis.Identity.Rotated(right, pitchErr);
            return (pitchB * d1).Normalized();
        }

        /// <summary>把当前朝向以 aim_turn_speed 限幅转向目标 yaw。</summary>
        private float AimYawToward(Vector3 worldTarget)
        {
            Vector3 to = worldTarget - BotPerception.EyeHeightOf(Body!);
            if (to.LengthSquared() < 1e-6f) return _yaw;
            return MathF.Atan2(-to.Z, to.X);
        }

        /// <summary>角度限幅旋转 (处理 ±π 环绕)。</summary>
        private static float RotateToward(float current, float target, float maxDelta)
        {
            float diff = WrapPi(target - current);
            if (System.MathF.Abs(diff) <= maxDelta) return WrapPi(target);
            return WrapPi(current + System.MathF.Sign(diff) * maxDelta);
        }

        private static float WrapPi(float a)
        {
            // .NET 的 MathF 没有 Tau 常量, 这里用 2*PI 明确写出来
            const float twoPi = 6.283185307179586f;
            while (a > MathF.PI) a -= twoPi;
            while (a < -MathF.PI) a += twoPi;
            return a;
        }

        // ------------------------------------------------------------------
        // 节点挑选辅助
        // ------------------------------------------------------------------

        private Vector3 NodeWorldOf(NavNode n)
        {
            var nav = Navigator;
            if (nav == null) return MapData.TopDownToWorld(n.Pos.X, n.Pos.Y, 0f);
            // 用节点表里的同一下标转世界坐标, 避免 IndexOf 线性查找 (每次寻路都会调)
            int idx = nav.NodeIndexOf(n);
            if (idx < 0) return MapData.TopDownToWorld(n.Pos.X, n.Pos.Y, 0f);
            return nav.NodeWorldPos(idx);
        }

        /// <summary>
        /// 挑一个"离参考点大约 ringRadius 米"的节点 (用于拉开/靠近距离)。
        /// <paramref name="avoidNear"/> 给定时跳过离它 2 m 内的节点 (别挑中自己脚下这个点、原地站桩)。
        /// </summary>
        private NavNode? PickRingNode(Vector3 reference, float ringRadius, Vector3? avoidNear = null)
        {
            var nav = Navigator;
            if (nav == null) return null;
            Vector2 refTd = MapData.WorldToTopDown(reference);
            bool hasAvoid = avoidNear.HasValue;
            Vector2 avoidTd = hasAvoid ? MapData.WorldToTopDown(avoidNear.Value) : Vector2.Zero;
            const float avoidRadius = 2.0f;

            NavNode? best = null;
            float bestScore = float.MaxValue;
            foreach (var n in nav.Nodes)
            {
                if (hasAvoid && n.Pos.DistanceTo(avoidTd) < avoidRadius) continue;
                float d = refTd.DistanceTo(n.Pos);
                float score = System.MathF.Abs(d - ringRadius);
                if (score >= bestScore) continue;
                bestScore = score;
                best = n;
            }
            return best;
        }

        /// <summary>挑一个在目标侧后方 (约 90°) 的节点 (用于绕后)。</summary>
        private NavNode? PickFlankNode(Vector3 targetPos, float targetYaw)
        {
            var nav = Navigator;
            if (nav == null) return null;
            Vector2 refTd = MapData.WorldToTopDown(targetPos);
            Vector2 toMe = MapData.WorldToTopDown(Body != null ? Body.GlobalPosition : Vector3.Zero) - refTd;

            // 目标朝向的垂直方向 (左右各一)
            Vector2 fwd = new(MathF.Cos(targetYaw), -MathF.Sin(targetYaw));
            Vector2 sideA = new(-fwd.Y, fwd.X);

            // 我在目标的哪一侧: >0 = 在 sideA 那一侧 (用来偏向"远离我"的绕后侧)
            float mySide = toMe.Dot(sideA);
            bool hasMe = toMe.LengthSquared() > 1e-4f;

            NavNode? best = null;
            float bestScore = float.MaxValue;
            foreach (var n in nav.Nodes)
            {
                Vector2 off = n.Pos - refTd;
                float dotA = off.Dot(sideA);
                float dist = off.Length();
                if (dist < 6f || dist > 40f) continue;

                // 【侧向度必须取绝对值 (§CN)】
                // 原来: sideScore = Min(dotA, dotB) = −|dotA| → score = −sideScore = +|dotA|
                // → 最小化 score 挑出来的是 |dotA|≈0 的**正前/正后共线点**，不是侧翼。
                // 正确: 侧向度 = |dotA|, 越大越好 → score 用 −lateral。
                float lateral = System.MathF.Abs(dotA);

                // 偏好"远离我这一侧"的节点 (真正的绕后)
                bool farSide = hasMe && (dotA * mySide) < 0f;

                float score = -lateral - (farSide ? lateral * 0.5f : 0f)
                            + System.MathF.Abs(dist - 16f) * 0.5f;
                if (score >= bestScore) continue;
                bestScore = score;
                best = n;
            }
            return best;
        }

        /// <summary>随机挑一个带指定 tag 之一的节点。</summary>
        private NavNode? RandomNodeWithTags(BotNavigator nav, string[] tags)
        {
            var pool = new List<NavNode>();
            foreach (var t in tags) pool.AddRange(nav.NodesWithTag(t));
            if (pool.Count == 0) return null;
            return pool[_rng.Next(pool.Count)];
        }

        /// <summary>自己是否站在自家包点范围内。</summary>
        private bool InOwnSite(UnitBody body)
        {
            var map = Map;
            if (map == null) return false;
            Vector2 td = MapData.WorldToTopDown(body.GlobalPosition);
            foreach (var p in map.Poi)
            {
                if (p.Kind != "site_a" && p.Kind != "site_b") continue;
                if (p.Rect.HasPoint(td)) return true;
            }
            return false;
        }

        /// <summary>附近 radius 米内是否有敌人 (用私有记忆粗判, 不做额外射线)。</summary>
        private bool PerceiveThreatNear(UnitBody body, float radius)
        {
            var per = Perception;
            if (per == null) return false;
            Vector2 td = MapData.WorldToTopDown(body.GlobalPosition);
            foreach (var m in per.Memory)
            {
                if (m.Team == Team.None || m.Team == body.Team) continue;
                if (!m.IsFresh(5f)) continue;
                if (MapData.WorldToTopDown(m.LastPos).DistanceTo(td) <= radius) return true;
            }
            return false;
        }
    }
}