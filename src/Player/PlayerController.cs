using Godot;
using IronFlow.Combat;
using IronFlow.Core;

namespace IronFlow.Player
{
    /// <summary>
    /// 玩家侧目标物交互接口 (下包/拆包)。由模式模块 (任务 D) 实现并注入,
    /// PlayerController 只负责"玩家按下了 E 且模式说可以", 不关心具体规则。
    ///
    /// 命名说明: 任务 E 的 <c>IronFlow.AI</c> 里已有一个同名的 <c>IObjectiveHandler</c>
    /// (面向机器人的 actor 版本, 签名是 BeginObjective(UnitBody))。两者语义不同且分属不同
    /// 消费者, 因此这里保持独立接口, 并在本文件内**全限定引用**避免 using 歧义。
    /// 模式模块如果要同时服务玩家和机器人, 实现两个接口即可。
    /// </summary>
    public interface IPlayerObjectiveHandler
    {
        /// <summary>当前是否可以下包 (在包点内且携带 C4)。</summary>
        bool CanPlant();

        /// <summary>当前是否可以拆包 (对着已放置的 C4)。</summary>
        bool CanDefuse();

        /// <summary>开始下包 (本控制器在按住期间每帧调用, 直到松键或打断)。</summary>
        void BeginPlant();

        /// <summary>开始拆包。</summary>
        void BeginDefuse();

        /// <summary>取消进行中的目标物操作 (松键/被打断/死亡)。</summary>
        void CancelObjective();
    }

    /// <summary>
    /// 玩家控制器。持有 <see cref="UnitBody"/> 驱动移动, 持有 <see cref="PlayerCamera"/> 处理视角,
    /// 持有若干 <see cref="WeaponInstance"/> 管理武器槽位。
    ///
    /// **为什么不是 partial class PlayerController : UnitBody**:
    /// UnitBody 是契约文件里已定义的类 (任务 B 共享), 继承它会要求改动它的构造/生命周期,
    /// 而 AI 与模式模块都依赖它现有的公开接口。因此这里采用"组合而非继承":
    /// PlayerController 是一个普通 Node, 通过 [Export] 引用外部注入的 UnitBody,
    /// 每帧把输入算成的速度写进 body.Velocity 并调用 MoveAndSlide。
    /// 这样 UnitBody 的公开接口一行没动, AI/模式/网络模块零感知。
    /// </summary>
    public partial class PlayerController : Node
    {
        // ---- 单位 ----
        [Export] public UnitBody? Body { get; set; }

        // ---- 相机 ----
        [Export] public PlayerCamera? Camera { get; set; }

        // ---- 武器槽位 (1=主武器 2=副武器 3=近战 4=投掷物) ----
        [Export] public WeaponInstance? SlotPrimary { get; set; }
        [Export] public WeaponInstance? SlotSecondary { get; set; }
        [Export] public WeaponInstance? SlotMelee { get; set; }
        [Export] public WeaponInstance? SlotThrowable { get; set; }

        // ---- 目标物交互 (由模式模块注入) ----
        [Export] public IPlayerObjectiveHandler? Objective { get; set; }

        // ================================================================== 配置
        // 数值来源: data/config_global.yaml → player 段。
        // GameConfig (任务 G) 尚未落地前, 这里用 [Export] + 默认值兜底,
        // GameBootstrap 实例化玩家时把 yaml 的值灌进来即可, 不需要改本文件。

        [Export] public float SpeedRun = 5.4f;
        [Export] public float SpeedWalk = 3.1f;
        [Export] public float SpeedCrouch = 1.7f;
        [Export] public float AirControl = 0.30f;
        [Export] public float AccelGround = 12.0f;
        [Export] public float AccelAir = 2.0f;
        [Export] public float Friction = 9.0f;
        [Export] public float HitFlinchMultiplier = 0.45f;
        [Export] public float HitFlinchTime = 0.28f;
        [Export] public float JumpVelocity = 5.0f;
        [Export] public float CrouchHeight = 1.15f;
        [Export] public float StandHeight = 1.75f;
        [Export] public float EyeHeight = 1.60f;
        [Export] public float EyeHeightCrouch = 1.02f;
        [Export] public float StepSpeedThreshold = 2.2f;
        [Export] public float CapsuleRadius = 0.36f;

        [Export] public float Fov = 78f;
        [Export] public float AdsFov = 58f;
        [Export] public float MouseSensitivity = 0.0022f;

        // MeleeDamage / MeleeRange / MeleeCooldown 已删除 (连带的 config 键
        // player.melee_damage / melee_range / melee_cooldown 一起删)。
        // 近战参数唯一来源是 weapons.yaml 的 melee 段, 由 WeaponInstance 直接读 Def;
        // 这三个 [Export] 字段全仓库零读取, 是"配了不生效"的死键 (docs/fix_grenade_cooldown.md §任务C)。
        [Export] public float GrenadeCooldown = 0.95f;
        [Export] public float SwitchTimeDefault = 0.55f;

        // 投掷物通用物理 (config throwable 段)
        [Export] public float ThrowableFuse = 1.7f;
        [Export] public float ThrowableCookMax = 2.6f;
        [Export] public float ThrowSpeedMin = 8.0f;
        [Export] public float ThrowSpeedMax = 19.0f;
        [Export] public float ThrowUpAngle = 0.22f;
        [Export] public float ThrowableGravityScale = 1.0f;
        [Export] public float ThrowableBounceDamping = 0.42f;
        [Export] public float ThrowableFriction = 0.82f;
        [Export] public float ThrowableRadiusDamage = 3.6f;
        [Export] public float ThrowableMass = 0.25f;

        // ================================================================== 运行时状态

        /// <summary>当前激活的武器槽位 (1-4)。</summary>
        public int ActiveSlot { get; private set; } = 1;

        /// <summary>当前武器实例 (HUD 直接读这个)。</summary>
        public WeaponInstance? Current => SlotFor(ActiveSlot);

        /// <summary>当前弹匣/备弹 (HUD 用)。近战/投掷物返回 -1 表示"弹药不适用"。</summary>
        public int MagAmmo => AmmoApplicable ? (Current != null ? Current.MagAmmo : 0) : -1;
        public int ReserveAmmo => AmmoApplicable ? (Current != null ? Current.ReserveAmmo : 0) : -1;

        /// <summary>
        /// 当前武器是否"有弹药概念"。只有枪械 (主/副武器) 才是。
        ///
        /// <para><b>为什么需要这个</b>: <see cref="Core.WeaponDef"/> 的字段默认值是
        /// <c>Mag = 30</c> / <c>MaxReserve = 120</c>, 而 <c>data/weapons.yaml</c> 的
        /// 近战与投掷物段**根本没有弹匣字段** (它们靠 swing_time / count 工作)。
        /// 于是近战武器读出来的 MagSize 是 30、MaxReserve 是 120 ——
        /// **HUD 会给一把刀显示"30 / 120"的弹药**, 纯噪声。
        ///
        /// <para>实测确认 (tests/SmokeTest/weapons.gd):
        /// <code>
        /// 槽3 近战  MagSize=30  MaxReserve=120
        /// 槽4 投掷  MagSize=30  MaxReserve=120
        /// </code>
        /// 两把完全非枪的东西数值一模一样, 就是字段默认值的指纹。</para>
        ///
        /// <para>HudRoot 自己的注释早就写了 <c>剩余弹药 (-1 = 不适用, 例如近战)</c> ——
        /// 设计意图一直在那, 只是没人把 -1 传进去。</para>
        /// </summary>
        public bool AmmoApplicable => Current?.Def == null || Current.Def.IsGun;

        /// <summary>
        /// 当前武器的弹匣容量 (HUD 画低弹药比例条用)。不适用时返回 -1。
        ///
        /// <para>为什么需要: <see cref="MagAmmo"/> 只有"还剩多少", 没有"总共多少",
        /// HUD 无法算出百分比。之前这个属性不存在, 测试脚本访问它直接报
        /// "Invalid access to property or key 'MagSize'", 整个测试从第 4 项起崩掉。</para>
        /// </summary>
        public int MagSize => AmmoApplicable ? (Current != null ? Current.MagSize : 0) : -1;
        public bool IsReloading => Current != null && Current.IsReloading;

        /// <summary>
        /// 武器是否正在"切出" (deploy_time 期间, 各枪 0.30~0.80 秒不等)。
        ///
        /// <para>这段时间武器**不能开火**, 按 R / 左键都会被状态机静默拒绝。
        /// HUD 拿它收窄准星作为反馈 —— 否则那半秒里界面上一片正常,
        /// 玩家不知道是"还在切枪"还是"自己按错了"。</para>
        /// </summary>
        public bool IsDeploying => Current != null && Current.IsDeploying;

        public float SpreadDeg => Current != null ? Current.CurrentSpreadDeg : 0f;

        /// <summary>
        /// 当前水平速度 (m/s, 忽略垂直分量)。
        ///
        /// <para><b>为什么要公开这一个数</b>: 测试要量"受击后跑多慢"、
        /// "起跳后掉不掉速"这类**物理量**。而 <c>UnitBody.Velocity</c> 是 C# 属性,
        /// GDScript 的 <c>obj.get("Velocity")</c> 读不到 (返回 Nil,
        /// PROJECT_MEMORY §8.7 / §8.31 踩过两次)。
        /// 公开这个只读浮点属性, GDScript 侧就能直接读。</para>
        /// </summary>
        public float CurrentSpeedMps => _currentSpeed;

        /// <summary>是否正在下包/拆包 (HUD 进度环用)。</summary>
        public bool PerformingObjective { get; private set; }
        public ObjectiveKind ObjectiveKind { get; private set; } = ObjectiveKind.None;

        /// <summary>
        /// 输入总闸门。由 <c>InputCapture</c> 在暂停/失焦时置 false, 恢复时置 true。
        /// <para>
        /// 默认 true —— 没有 InputCapture 时行为与之前完全一致。
        /// 置 false 时: 移动/跳跃/蹲下/开火/换弹/切枪/下包/鼠标视角全部被忽略,
        /// 但**物理仍继续** (角色会按惯性滑行到停, 不会悬停在半空)。
        /// </para>
        /// </summary>
        public bool InputEnabled { get; set; } = true;

        private WeaponInstance? _lastGun;
        private float _flinchUntil;
        private float _flinchScale = 1f;
        private float _stepAccum;
        private bool _wasOnFloor;
        private float _fallSpeed;
        private bool _crouchHeld;
        private bool _walkHeld;
        private Vector2 _wishDir;
        private float _currentSpeed;
        private float _wheelAccum;

        /// <summary>
        /// 换弹请求锁存。在 <c>_UnhandledInput</c> 里按到 R 时置位,
        /// 由物理帧的 <c>HandleWeaponInput</c> 消费并清除。
        ///
        /// <para>为什么需要: <c>Input.IsActionJustPressed</c> 是**边沿**检测,
        /// 而武器输入跑在 <c>_PhysicsProcess</c> 里。玩家短按 (短于一个物理帧)
        /// 或帧率抖动时, 边沿可能整段落在两帧之间 → 换弹被**静默丢掉**。
        /// 锁存保证"按过一次"一定会被处理一次。</para>
        ///
        /// <para><b>为什么只有换弹用锁存, jump / 切枪 / 开火不用</b>:
        /// 实测对比过 —— 给全部动作都加锁存 14/20 通过, 只给换弹加 18/20。
        /// 那些断言的失败不是"边沿被丢掉", 而是武器/角色状态机还没到位
        /// (Deploying 中不能开火、空中不能跳、切枪中不能连切),
        /// 锁存把迟到的输入塞进物理帧反而制造更多冲突。详见 _UnhandledInput 的注释。</para>
        /// </summary>
        private bool _reloadQueued;

        /// <summary>
        /// 切枪请求锁存。键 = 动作名 ("slot_primary" 等)。
        ///
        /// <para><b>为什么切枪必须锁存, 而开火/跳跃不必</b> —— 实测证据:</para>
        /// <para>诊断打印显示, 注入 '2' 后**第一次轮询就是 JustPressed=true**,
        /// 但槽位始终没变。原因是那次边沿被 <c>HandleWeaponInput</c> 的物理帧
        /// 消费掉了, 而消费时 <c>SwitchTo</c> 因为某个原因没生效 ——
        /// 于是这一枪的切枪意图**永久丢失**, 轮询到超时也等不来结果。</para>
        ///
        /// <para>开火与跳跃不加锁存的理由 (实测 14/20 vs 18/20): 它们的失败模式是
        /// "状态机还没到位" (Deploying 中不能开火、空中不能跳),
        /// 锁存把迟到的输入塞进去反而制造更多冲突。
        /// 而切枪是**纯离散状态切换**, 没有"时机不对"这种说法 ——
        /// 玩家按了 2 就是要切到副武器, 晚一帧也应该切。</para>
        /// </summary>
        private readonly System.Collections.Generic.HashSet<string> _slotQueued = new();

        /// <summary>需要"按了就一定要生效"的离散动作 (切枪)。</summary>
        private static readonly string[] SlotActions =
        {
            "slot_primary", "slot_secondary", "slot_melee", "slot_throw", "last_weapon",
        };

        /// <summary>
        /// 读一个切枪动作: 边沿命中, **或**之前按过但还没被消费。命中即清除锁存。
        /// </summary>
        private bool ConsumeSlot(string action)
        {
            if (Input.IsActionJustPressed(action)) { _slotQueued.Remove(action); return true; }
            return _slotQueued.Remove(action);   // HashSet.Remove 返回是否真的移除了
        }

        /// <summary>是否打印换弹被拒的原因。默认关 —— 弹匣满时按 R 被拒是正常行为。</summary>
        public static bool VerboseWeaponInput { get; set; }

        // 碰撞胶囊 (运行时构建, 因为高度要随蹲下平滑变化)
        private CollisionShape3D? _capsule;
        private CapsuleShape3D? _capsuleShape;

        // ================================================================== 生命周期

        public override void _Ready()
        {
            // 配置来源优先级: GameConfig.Current (任务 G 已从 config_global.yaml 解析) > [Export] 默认值。
            // 这样装配层不需要在实例化后逐个字段赋值, 也不会出现"忘了灌配置"导致的默认值漂移。
            ApplyGameConfig();

            // 没注入身体就自己建一个最简的 (方便 headless 冒烟测试)
            if (Body == null)
            {
                Body = new UnitBody { Name = "PlayerBody" };
                AddChild(Body);
            }

            if (Camera == null)
            {
                Camera = new PlayerCamera { Name = "PlayerCamera" };
            }

            // 【相机必须挂在身体 (UnitBody, Node3D) 下 —— 不能挂在本节点 (普通 Node) 下】
            //
            // 原来写的是 `AddChild(Camera)` → 父节点是 PlayerController (普通 Node)。
            // Godot 的 Node3D 若直接父节点不是 Node3D, 会被当成**顶层节点**:
            // GlobalTransform == LocalTransform, 既不继承祖先 UnitBody 的位置, 也不继承
            // 它的朝向。下一行 `if (Camera.GetParent() == null) Body.AddChild(Camera);`
            // 本是补救, 但上一行刚把 Camera 挂到 PlayerController 名下, GetParent()
            // 永远非空 —— 那条是死分支。
            //
            // 实测 (tests/SmokeTest/aimcamera): body 在 (24, 0, −3), 而
            // cam.GlobalPosition 恒为 (0, 1.6, 0) —— 相机永远停在世界原点 (地图角落),
            // 玩家走多远画面都不动; 相机朝向也不跟身体 yaw。玩家看到的 3D 画面
            // 一直在"地图外面" (PROJECT_MEMORY §CH 的截图正是这个视角)。
            if (Camera.GetParent() != Body)
            {
                if (Camera.GetParent() == null)
                    Body.AddChild(Camera);
                else if (Camera.IsInsideTree())
                    Camera.Reparent(Body);
                else
                {
                    Camera.GetParent()!.RemoveChild(Camera);
                    Body.AddChild(Camera);
                }
            }

            // 【Camera3D 必须有人建 —— 全仓库从来没有创建过它 (§CH)】
            //
            // PlayerCamera 只是"眼睛"挂点 (Node3D), 它自己的注释写着
            // "真正的 Camera3D 由 PlayerController 作为它的子节点创建 (或场景里提供)" ——
            // 但**这两条路都没有**:
            //   · 全仓库 grep 不到 `new Camera3D` / `.Current` / `MakeCurrent()` / GetCamera3D
            //   · 场景里也没有 Camera3D 节点
            // 后果: 真窗口里 viewport 没有 current camera → **3D 世界完全不渲染 (整屏灰)**。
            //   headless 测试不渲染, 所以 10 多个测试全绿也暴露不出来;
            //   只有真窗口截图才看得见 (本文件 §CH 的截图)。
            //
            // 修法: 在相机挂点下建一个 Camera3D 并设 Current, 再交给 PlayerCamera.AttachCamera
            // (那个方法一直存在, 只是**零调用方** —— 又一个"实现了但没接线")。
            Camera3D? cam3d = null;
            foreach (Node child in Camera.GetChildren())
            {
                if (child is Camera3D found) { cam3d = found; break; }
            }
            if (cam3d == null)
            {
                cam3d = new Camera3D { Name = "Camera3D" };
                Camera.AddChild(cam3d);
            }
            cam3d.Current = true;
            Camera.AttachCamera(cam3d);

            // 初始视角朝向 = 身体朝向 (CreateUnit 已按"面向地图中心"摆好身体)。
            // 不初始化的话相机 YawDeg 恒为 0, 开局第一帧 SyncBodyYaw 又会把身体
            // 转回 +X —— 把 CreateUnit 设的出生朝向整个覆盖掉。
            Camera.ResetView(Mathf.RadToDeg(Body.GlobalRotation.Y));

            // 物理胶囊
            EnsureCapsule();

            // 把配置灌给相机
            Camera.FovDefault = Fov;
            Camera.FovAds = AdsFov;
            Camera.MouseSensitivity = MouseSensitivity;
            Camera.EyeHeightStand = EyeHeight;
            Camera.EyeHeightCrouch = EyeHeightCrouch;

            // 默认装备: 主武器 + 副武器 + 近战 + 投掷物
            EnsureSlots();

            Body.AddToGroup(Ballistics.GroupUnits);
            Body.IsLocalController = true;
        }

        /// <summary>
        /// 本次 <see cref="ApplyGameConfig"/> 是否真的读到了 GameConfig
        /// (没读到时下面两个快照保持 0)。
        /// </summary>
        [Export] public bool AppliedGameConfig { get; private set; }

        /// <summary>
        /// 配置里 <c>player.grenade_cooldown</c> 的原始值 (秒)。
        /// <para><b>为什么要单独拷一份标量</b>: 对账"配置值有没有落到槽位上"需要同时读到
        /// 配置那一侧和槽位那一侧, 而 GDScript 只能读 Godot 属性系统里的东西:
        ///   · <c>GameConfig.Current</c> / <c>GameSession.Instance</c> 是 C# **静态**属性 → null;
        ///   · <c>cfg.Player</c> 是**纯 C# 类**(不继承 GodotObject), 即使挂 [Export] 也读不到
        ///     (PROJECT_MEMORY §8.7 / ISSUES_LOG §BX 第四次踩同一个坑);
        /// 只有 **float/bool 标量**能被 GDScript 的 obj.get() 读到。
        /// 所以这里把要对账的那几个数摊平成标量 —— 否则测试只能拿硬编码常量去比,
        /// 而硬编码常量正是本轮要消灭的东西。见 docs/fix_grenade_cooldown.md。</para>
        /// </summary>
        [Export] public float AppliedGrenadeCooldown { get; private set; }

        /// <summary>
        /// 从 <see cref="IronFlow.Game.GameConfig.Current"/> 拉取 player / throwable 两段配置。
        /// GameConfig 尚未加载时 (Current == null) 静默跳过, 保留 [Export] 的默认值。
        /// </summary>
        private void ApplyGameConfig()
        {
            var cfg = IronFlow.Game.GameConfig.Current;
            if (cfg == null) return;

            var p = cfg.Player;
            AppliedGameConfig = true;
            if (p != null)
            {
                // 对账用的标量快照 (见上面的说明)
                AppliedGrenadeCooldown = p.GrenadeCooldown;
                SpeedRun = p.SpeedRun;
                SpeedWalk = p.SpeedWalk;
                SpeedCrouch = p.SpeedCrouch;
                AirControl = p.AirControl;
                AccelGround = p.AccelGround;
                AccelAir = p.AccelAir;
                Friction = p.Friction;
                HitFlinchMultiplier = p.HitFlinchMultiplier;
                HitFlinchTime = p.HitFlinchTime;
                JumpVelocity = p.JumpVelocity;
                CrouchHeight = p.CrouchHeight;
                StandHeight = p.StandHeight;
                EyeHeight = p.EyeHeight;
                EyeHeightCrouch = p.EyeHeightCrouch;
                StepSpeedThreshold = p.StepSpeedThreshold;
                CapsuleRadius = p.Radius;
                Fov = p.Fov;
                AdsFov = p.AdsFov;
                MouseSensitivity = p.MouseSensitivity;
                GrenadeCooldown = p.GrenadeCooldown;
                SwitchTimeDefault = p.SwitchTimeDefault;
            }

            var t = cfg.Throwable;
            if (t != null)
            {
                ThrowableFuse = t.Fuse;
                ThrowableCookMax = t.CookMax;
                ThrowSpeedMin = t.ThrowSpeedMin;
                ThrowSpeedMax = t.ThrowSpeedMax;
                ThrowUpAngle = t.ThrowUpAngle;
                ThrowableGravityScale = t.GravityScale;
                ThrowableBounceDamping = t.BounceDamping;
                ThrowableFriction = t.Friction;
                ThrowableRadiusDamage = t.RadiusDamage;
                ThrowableMass = t.Mass;
            }
        }

        private void EnsureCapsule()
        {
            if (Body == null) return;
            _capsule = new CollisionShape3D { Name = "Capsule" };
            _capsuleShape = new CapsuleShape3D { Radius = CapsuleRadius, Height = StandHeight };
            _capsule.Shape = _capsuleShape;
            // 胶囊原点在脚底, 所以中心要抬高半个高度
            _capsule.Position = new Vector3(0f, StandHeight * 0.5f, 0f);
            Body.AddChild(_capsule);
        }

        private void EnsureSlots()
        {
            // 槽位实例由外部 (GameBootstrap / 配装系统) 注入更合适;
            // 这里只在没注入时建空壳, 避免空引用。真正的武器数据由 SetWeapon 填充。
            SlotPrimary ??= MakeSlot("SlotPrimary");
            SlotSecondary ??= MakeSlot("SlotSecondary");
            SlotMelee ??= MakeSlot("SlotMelee");
            SlotThrowable ??= MakeSlot("SlotThrowable");

            foreach (var s in new[] { SlotPrimary, SlotSecondary, SlotMelee, SlotThrowable })
            {
                if (s == null) continue;
                s.Body = Body;
                s.Cam = Camera;
                s.OwnerUnitId = Body != null ? Body.UnitId : -1;
                s.OwnerTeam = Body != null ? Body.Team : Team.None;

                // 投掷物物理参数也要给每个槽位 (切到手雷时 WeaponInstance 直接读自己的字段)
                s.ThrowSpeedMin = ThrowSpeedMin;
                s.ThrowSpeedMax = ThrowSpeedMax;
                s.ThrowUpAngle = ThrowUpAngle;
                s.ThrowableGravityScale = ThrowableGravityScale;
                s.ThrowableBounceDamping = ThrowableBounceDamping;
                s.ThrowableFriction = ThrowableFriction;
                s.ThrowableRadiusDamage = ThrowableRadiusDamage;
                s.ThrowableMass = ThrowableMass;

                // 投掷冷却 (config player.grenade_cooldown)。
                // **这一句就是"统一管"的全部实现** —— 之前 weapon 侧的注释声称
                // PlayerController 管投掷冷却, 但这里从来没有下发过这一项,
                // WeaponInstance.TryThrow 因此一直用写死的 0.95f。
                s.GrenadeCooldown = GrenadeCooldown;
            }
        }

        private WeaponInstance MakeSlot(string name)
        {
            var w = new WeaponInstance { Name = name };
            AddChild(w);
            return w;
        }

        /// <summary>装配武器 (由配装系统/模式调用)。</summary>
        public void SetWeapon(int slot, WeaponDef def, bool fullAmmo = true)
        {
            var w = SlotFor(slot);
            if (w == null || def == null) return;
            w.Load(def, fullAmmo);
            if (def.IsGun) _lastGun = w;

            // 【装配 4 个槽位时会互相抢"相机上的视图模型"】
            // WeaponInstance.Load → RebuildViewModel 里有 `Cam.ViewModel = _viewModel` ——
            // 每装一个槽位, 相机上挂的视图模型就被换成刚装的这一把。开局 EquipSlots
            // 按 1→2→3→4 装完, 留在相机上的是**槽 4 投掷物**的模型, 而 Current 是槽 1。
            // 这里每次装完都按"当前激活槽位"重新绑一次 —— 非激活槽位装完时
            // 绑回的是 Current 的模型 (setter 见相同引用会直接 return, 不会闪烁)。
            if (Camera != null && Current != null) Camera.ViewModel = Current.ViewModelNode;
        }

        private WeaponInstance? SlotFor(int slot) => slot switch
        {
            1 => SlotPrimary,
            2 => SlotSecondary,
            3 => SlotMelee,
            4 => SlotThrowable,
            _ => null,
        };

        // ================================================================== 输入

        public override void _UnhandledInput(InputEvent @event)
        {
            // 暂停时连鼠标视角也要停 —— 否则暂停菜单还开着, 视角却在背后乱转。
            if (!InputEnabled) return;

            // 鼠标视角: 用 UnhandledInput 保证 UI 吃掉输入时相机不转
            if (@event is InputEventMouseMotion mm && Body != null && Body.IsLocalController)
            {
                Camera?.ApplyMouseMotion(mm.Relative);
            }
            // 鼠标滚轮切枪 (project.godot 里没给滚轮绑 action, 所以直接读按钮事件)
            else if (@event is InputEventMouseButton mb && Body != null && Body.IsLocalController)
            {
                if (mb.ButtonIndex == MouseButton.WheelUp && mb.Pressed) _wheelAccum += 1f;
                else if (mb.ButtonIndex == MouseButton.WheelDown && mb.Pressed) _wheelAccum -= 1f;
            }
            // 换弹锁存: 见 HandleWeaponInput 里的说明。
            // 这里置位, 由物理帧消费并清除 —— 保证"按过一次 R"一定会被处理一次,
            // 不会因为边沿没被采到而静默丢掉。
            //
            // 【键位判断走 InputMap 动作, 不硬编码 Key.R (§BK)】
            // 原来查的是 `ek.Keycode == Key.R || ek.PhysicalKeycode == Key.R` ——
            // 两个字段都查所以**不会漏键**, 但它**绕过了 project.godot 的 reload 映射**:
            // 玩家改了键位这里不跟着变。改成问动作, 行为等价而键位以映射为准。
            //
            // 用 InputMap.EventIsAction (GodotSharp 里**真有**的那个)。
            // 我一开始写的是 ActionMatchesEvent —— 那个 API **不存在**
            // (grep tools/godot/GodotSharp/Api/Debug/GodotSharp.xml 查不到)。
            // 这正是 §AY 记的坑: 凭印象写 Godot API 名, 编译器不拦, 运行时静默失效。
            // 注意参数顺序: 真实签名是 EventIsAction(InputEvent, StringName, bool),
            // 事件在前、动作名在后 (写反了编译器会报 CS1503)。
            else if (@event is InputEventKey ek && ek.Pressed && !ek.IsEcho()
                     && InputMap.EventIsAction(ek, "reload", false)
                     && Body != null && Body.IsLocalController)
            {
                _reloadQueued = true;
            }
            // 【切枪锁存】jump / 开火**不**锁存 —— 实测全锁存 14/20, 只锁存切枪更好。
            // 理由见 _slotQueued 的注释: 切枪是纯离散切换, 没有"时机不对"一说。
            else if (@event is InputEventKey ek3 && ek3.Pressed && !ek3.IsEcho()
                     && Body != null && Body.IsLocalController)
            {
                LatchSlotKeys(ek3);
            }
        }

        /// <summary>
        /// 这个键属于哪些切枪动作? 属于就锁存。
        /// 去问 InputMap 而不是比键码, 因为玩家可能改键。
        /// </summary>
        private void LatchSlotKeys(InputEventKey ek)
        {
            foreach (string action in SlotActions)
            {
                if (!InputMap.HasAction(action)) continue;
                foreach (InputEvent ev in InputMap.ActionGetEvents(action))
                {
                    if (ev is not InputEventKey k) continue;
                    // keycode 与 physical_keycode 任一匹配 (InputMap 里两种字段都出现过)
                    if ((k.Keycode != Key.None && k.Keycode == ek.Keycode)
                        || (k.PhysicalKeycode != Key.None && k.PhysicalKeycode == ek.PhysicalKeycode))
                    {
                        _slotQueued.Add(action);
                        break;
                    }
                }
            }
        }

        public override void _Process(double delta)
        {
            float dt = (float)delta;
            var body = Body;
            if (body == null) return;

            bool alive = body.State == UnitState.Alive;

            // 暂停: 只停"玩家意图", 不停物理与相机。
            // 顺序很重要 —— 必须先清掉所有"按住"状态, 再进 UpdateMovement,
            // 否则玩家按住 W 时按 ESC, 恢复瞬间 _wishDir 还留着上次的值, 会自己往前冲一步。
            if (!InputEnabled)
            {
                _wishDir = Vector2.Zero;
                _crouchHeld = false;
                _walkHeld = false;
                _wheelAccum = 0f;

                // 【锁存也要清】暂停/死亡期间按下的键不应该在恢复瞬间"补发"。
                //
                // 这里原来只清了"按住"类状态 (_wishDir / _crouchHeld / _walkHeld / _wheelAccum),
                // 漏掉了后来加的两个锁存:
                //   · _reloadQueued  —— 暂停时按 R, 恢复瞬间会自动换弹
                //   · _slotQueued    —— 暂停时按 2, 恢复瞬间会自动切枪
                // 而 _UnhandledInput 在 !InputEnabled 时是**直接 return** 的,
                // 所以暂停期间其实压不进锁存 —— 但**死亡时 InputEnabled 仍为 true**,
                // 那时按的键会进锁存, 而 HandleWeaponInput 有 `if (!alive) return`,
                // 锁存就一直挂着, 直到复活瞬间被消费掉 → "复活第一帧自动切枪/换弹"。
                _reloadQueued = false;
                _slotQueued.Clear();

                // 暂停期间取消进行中的下包/拆包 (松手语义), 否则恢复后会继续读条
                CancelObjectiveIfHolding();

                // 物理照跑 (重力/惯性/落地判定), 只是没有输入 → 角色自然滑行到停
                UpdateMovement(dt, body, alive);
                UpdateCamera(dt, body);
                SyncIntel(body);
                return;
            }

            // 【死亡期间不要攒输入】
            //
            // HandleWeaponInput 开头有 `if (!alive) return`, 所以死后按的键
            // 会一直挂在锁存里, 直到复活瞬间被消费 → "复活第一帧自动切枪/换弹"。
            // 玩家会看到自己明明没按键却动了 —— 明确清掉。
            if (!alive)
            {
                _reloadQueued = false;
                _slotQueued.Clear();
            }

            ReadMovementInput(alive);
            UpdateCrouch(dt, alive);

            // 【朝向必须先于移动更新】
            //
            // 原来 UpdateCamera 排在 UpdateMovement **后面**, 而
            // UpdateMovement 用的是 `body.GlobalRotation.Y` 把按键方向转到世界 XZ ——
            // 那个值此刻还是**上一帧** UpdateCamera 写的。
            //
            // 玩家感受: 甩枪之后角色会往**老方向**跑一下才跟上,
            // 快速转身时尤其明显 (竞技射击里这是硬伤 —— 转身和移动必须同一帧)。
            //
            // 修法不是把整个 UpdateCamera 提前 (它还要算眼高/后坐/相机内插),
            // 而是只把"身体跟 Yaw 转"这一件事提到最前面。
            SyncBodyYaw();

            UpdateMovement(dt, body, alive);
            UpdateFootsteps(dt, body);
            HandleWeaponInput(dt, alive);
            HandleObjective(alive);
            UpdateCamera(dt, body);
            SyncIntel(body);
        }

        /// <summary>
        /// 把身体朝向同步到相机 Yaw (俯仰由相机自己处理)。
        ///
        /// <para>必须在 <see cref="UpdateMovement"/> 之前调 —— 移动要把按键方向
        /// 转到世界 XZ, 用的就是这个 Y。晚一帧 = 玩家甩枪后角色往老方向跑一下。</para>
        /// </summary>
        private void SyncBodyYaw()
        {
            var cam = Camera;
            if (cam == null) return;
            var b = Body;
            if (b == null) return;
            b.GlobalRotation = new Vector3(0f, Mathf.DegToRad(cam.YawDeg), 0f);
        }

        /// <summary>暂停时统一取消进行中的目标物操作。</summary>
        private void CancelObjectiveIfHolding()
        {
            if (!PerformingObjective) return;
            Objective?.CancelObjective();
            PerformingObjective = false;
            ObjectiveKind = ObjectiveKind.None;
        }

        private void ReadMovementInput(bool alive)
        {
            _wishDir = Vector2.Zero;
            if (!alive) return;

            if (Input.IsActionPressed("move_forward")) _wishDir.Y -= 1f;
            if (Input.IsActionPressed("move_back")) _wishDir.Y += 1f;
            if (Input.IsActionPressed("move_left")) _wishDir.X -= 1f;
            if (Input.IsActionPressed("move_right")) _wishDir.X += 1f;

            if (_wishDir.LengthSquared() > 1f) _wishDir = _wishDir.Normalized();

            _crouchHeld = Input.IsActionPressed("crouch");
            _walkHeld = Input.IsActionPressed("walk");

        }

        // ================================================================== 蹲下

        /// <summary>
        /// 蹲下/起身。
        ///
        /// <para><b>本方法是蹲下状态的唯一写入者</b>。
        /// 之前它只改胶囊高度, **从不写 <c>Body.IsCrouching</c></b> ——
        /// 而 <c>IsCrouching</c> 是在 <c>ReportMotion(..., body.IsCrouching, ...)</c> 里
        /// 被"读出来再写回去"的, 于是形成一个断掉的闭环:
        /// UpdateCrouch 决定了要蹲, 但没把决定写回去; ReportMotion 又读旧的 IsCrouching。
        /// 结果蹲下**只有胶囊变形**, 所有依赖 IsCrouching 的逻辑全部不生效:</para>
        /// <list type="bullet">
        /// <item>速度惩罚 SpeedCrouch (蹲下走得更慢)</item>
        /// <item>准星散布 ×0.7 (蹲下更准)</item>
        /// <item>相机视野高度 EyeHeightCrouch</item>
        /// <item>脚步情报里的姿态位</item>
        /// </list>
        /// <para>实测抓法: tests/SmokeTest/play.gd 注入 Ctrl 后
        /// <c>IsActionPressed("crouch")=True</c> 但 <c>IsCrouching=False</c>。</para>
        /// </summary>
        private void UpdateCrouch(float dt, bool alive)
        {
            if (_capsule == null || _capsuleShape == null || Body == null) return;

            bool wantCrouch = _crouchHeld && alive;

            // 站起前检查头顶是否有空间
            if (wantCrouch == false && Body.IsCrouching)
            {
                if (!HasHeadroom()) wantCrouch = true;
            }

            // ---- 把决定写回去 ----
            // 必须在这里写, 不能指望 ReportMotion 自己算出来。
            // 注意 ReportMotion 每帧都会用传入值覆盖 IsCrouching, 所以传进去的
            // 必须是**本方法刚算出来的结果**, 而不是 body.IsCrouching。
            _crouchWanted = wantCrouch;

            float targetHeight = wantCrouch ? CrouchHeight : StandHeight;
            float current = _capsuleShape.Height;

            // 平滑过渡 (蹲下/起身约 0.18 秒)
            float newHeight = Mathf.MoveToward(current, targetHeight, dt * 4.0f);
            if (System.MathF.Abs(newHeight - current) > 0.0001f)
            {
                _capsuleShape.Height = newHeight;
                _capsule.Position = new Vector3(0f, newHeight * 0.5f, 0f);
            }
        }

        /// <summary>
        /// 本帧"想要蹲下"的状态。由 <see cref="UpdateCrouch"/> 写,
        /// <see cref="_PhysicsProcess"/> 里的 ReportMotion 读。
        ///
        /// <para>为什么单独存一个字段而不是直接用 <c>Body.IsCrouching</c>:
        /// 后者是 ReportMotion 的**输出**, 拿输出当输入就是那个断掉的闭环。</para>
        /// </summary>
        private bool _crouchWanted;

        /// <summary>用向上射线检查头顶是否会被挡住 (蹲起判定)。</summary>
        private bool HasHeadroom()
        {
            if (Body == null) return true;

            var space = GetViewport()?.GetWorld3D()?.DirectSpaceState;
            if (space == null) return true;

            Vector3 from = Body.GlobalPosition + Vector3.Up * (CrouchHeight * 0.5f);
            var rp = new PhysicsRayQueryParameters3D
            {
                From = from,
                To = from + Vector3.Up * (StandHeight - CrouchHeight + 0.1f),
                CollisionMask = (uint)Ballistics.LayerWorld,
                CollideWithBodies = true,
                CollideWithAreas = false,
            };

            var res = space.IntersectRay(rp);
            return res == null || !res.ContainsKey("collider");
        }

        // ================================================================== 移动

        private void UpdateMovement(float dt, UnitBody body, bool alive)
        {
            // 受击减速
            float now = (float)Time.GetTicksMsec() / 1000f;
            float flinch = now < _flinchUntil ? _flinchScale : 1f;

            // 目标速度
            float speed = SpeedRun;
            if (body.IsCrouching) speed = SpeedCrouch;
            else if (_walkHeld) speed = SpeedWalk;
            speed *= flinch;

            // 输入方向 → 世界 XZ。
            // 约定 (契约 §0 + PlayerCamera): yaw = 0 朝世界 +X, yaw 增大朝 -Z (Godot 的"前")。
            // 所以 forward = (cos yaw, 0, -sin yaw), right = (sin yaw, 0, cos yaw)。
            // _wishDir.Y 的语义是"前进为负"(Input 里 move_forward 给 -1), 因此这里取反。
            float yaw = body.GlobalRotation.Y;
            float cosY = Mathf.Cos(yaw), sinY = Mathf.Sin(yaw);
            float fwd = -_wishDir.Y;      // 前进为正
            float right = _wishDir.X;
            Vector3 wish = new Vector3(
                cosY * fwd + sinY * right,
                0f,
                -sinY * fwd + cosY * right);

            bool onFloor = body.IsOnFloor();

            Vector3 vel = body.Velocity;
            Vector3 flat = new Vector3(vel.X, 0f, vel.Z);
            float wishLen = _wishDir.Length();

            if (onFloor)
            {
                // 地面摩擦: 没有输入时按 friction 衰减到停
                if (wishLen < 0.01f)
                {
                    float cur = flat.Length();
                    float drop = Friction * dt * SpeedRun;
                    flat = cur <= drop ? Vector3.Zero : flat.Normalized() * (cur - drop);
                }
                else if (wish.LengthSquared() > 1e-6f)
                {
                    // 加速到目标速度 (Quake 式: 只允许"投影加速", 避免原地螺旋加速)
                    Vector3 desired = wish.Normalized() * (speed * wishLen);
                    float currentSpeed = flat.Dot(wish.Normalized());
                    float addSpeed = speed * wishLen - currentSpeed;
                    if (addSpeed > 0f)
                    {
                        float accelStep = System.MathF.Min(AccelGround * dt * speed, addSpeed);
                        flat += wish.Normalized() * accelStep;
                    }
                    // 【受击减速必须在这里**真的减速度**, 光压低上限没用】
                    //
                    // 原来只有上面那个 `if (addSpeed > 0f)` 分支, 而
                    // `addSpeed = speed - currentSpeed`。受击把 `speed` 乘上
                    // hit_flinch_multiplier (0.45) 之后:
                    //   已经跑到 5.40 m/s → addSpeed = 2.43 - 5.40 = **负数** → 分支不进
                    //   ⇒ 速度一点不掉, 受击减速**完全无效**。
                    //
                    // 探针实测: 自由奔跑 5.40 m/s, 被连续击中 12 次后仍是 **5.40 m/s
                    // (100%)** —— hit_flinch_multiplier / hit_flinch_time 这两个配置
                    // 读得到、算得出、传得进去, 就是**没生效**。
                    //
                    // 这是 §AY 那个形态的第二次出现: "配了参数"不等于"参数生效"。
                    //
                    // 修法: 受击期间把**超出新上限的部分**按减速率削掉。
                    // 只在 `flinch < 1` 时进入, 正常跑动零开销、零影响。
                    float cap = speed * wishLen;
                    if (flinch < 1f)
                    {
                        float over = flat.Length() - cap;
                        if (over > 0f)
                        {
                            // 用 AccelGround 同一个速率往下削 —— 手感与加速对称,
                            // 不会出现"跑得快慢一个脾气, 减速另一个脾气"。
                            float flinchStep = System.MathF.Min(AccelGround * dt * speed, over);
                            flat -= wish.Normalized() * flinchStep;
                        }
                    }
                }
            }
            else if (wishLen > 0.01f && wish.LengthSquared() > 1e-6f)
            {
                // 空中控制: 只能小幅**修正方向**, 不应该改变速率量级。
                //
                // 【原来这里用 MoveToward, 是个手感硬伤】
                //     Vector3 desired = wish.Normalized() * (speed * wishLen * AirControl);
                //     flat = flat.MoveToward(desired, AccelAir * dt * speed);
                //
                // MoveToward 是向量插值 —— 它把当前速度**朝 desired 拉**。
                // 而 desired 的长度只有 speed × AirControl = 5.4 × 0.30 = 1.62 m/s。
                // 于是:
                //   · 从跑动 (5.4 m/s) 起跳 → 空中被**主动拽慢**到 1.62;
                //   · 从高处跳下 (重力已经攒了几 m/s) → 空中掉速更明显;
                //   · 玩家感受: "跳下高台会莫名减速"、"跳跃时手感发黏"。
                //
                // 竞技射击的正确模型 (Quake / CS 系): 空中**只能加**, 不能减 ——
                // 只允许把速度往wish方向**投影增量**补一点, 且投影为负时不动。
                // 这与下面地面分支用的是同一套模型, 两个分支也就一致了。
                Vector3 wishN = wish.Normalized();
                Vector3 addDir = wishN * (speed * wishLen);
                float projected = flat.Dot(addDir.Normalized());
                // 已经在往那个方向跑了 (投影 >= 当前速度的 AirControl 倍) → 不再加
                if (projected < flat.Length() * AirControl)
                {
                    Vector3 add = addDir.Normalized() * (AccelAir * dt * speed);
                    flat += add;
                }

                // 【空中也必须吃受击减速 (§CA)】
                //
                // 上面那句"空中只能加, 不能减"说的是**移动模型**, 不是"空中免疫受击"。
                // 原来这个分支里一个 flinch 都没有, 于是:
                //     玩家中弹 -> 跳一下 -> 受击减速完全消失
                // 探针实测 (tests/SmokeTest/flinchair.tscn):
                //     地面组: 5.40 -> 4.39 m/s (比值 0.81)  正常
                //     空中组: 5.40 -> 5.40 m/s (比值 1.00)  **零减速**
                // 同一注入函数, 唯一变量是脚在不在地上 —— 所以这是机制漏洞, 不是手感偏好。
                //
                // 危害不只是"少扣点速度": 它让**跳跃变成一个严格占优的操作**
                // (既躲子弹又免减速), 竞技射击里这种"没有代价的解"会毁掉整条对局节奏。
                //
                // 削减速率用与地面相同的 AccelGround 速率, 保持"手感一个脾气"。
                // 注意**不**碰 AirControl 那条加速逻辑 —— 那是移动模型, 两者互不相干。
                if (flinch < 1f)
                {
                    float cap = speed * wishLen;
                    float over = flat.Length() - cap;
                    if (over > 0f)
                    {
                        float flinchStep = System.MathF.Min(AccelGround * dt * speed, over);
                        flat -= flat.Normalized() * flinchStep;
                    }
                }
            }

            // 跳跃
            if (alive && onFloor && Input.IsActionJustPressed("jump"))
            {
                vel.Y = JumpVelocity;
            }

            // Godot 4 的 CharacterBody3D 不自动施加重力, 必须自己积分
            vel.Y -= GetGravity() * dt;

            body.Velocity = new Vector3(flat.X, vel.Y, flat.Z);
            body.MoveAndSlide();

            Vector3 postVel = body.Velocity;
            _currentSpeed = new Vector3(postVel.X, 0f, postVel.Z).Length();

            // 落地检测 → 相机沉降 (必须在 MoveAndSlide 之后读 IsOnFloor)
            bool nowOnFloor = body.IsOnFloor();
            if (nowOnFloor && !_wasOnFloor)
            {
                Camera?.OnLanded(_fallSpeed);
                _fallSpeed = 0f;
            }
            else if (!nowOnFloor)
            {
                _fallSpeed = System.MathF.Max(_fallSpeed, -postVel.Y);
            }
            _wasOnFloor = nowOnFloor;

            // 同步速度归一化值给 UnitBody (雷达/散布/脚步声都读它)
            // 第三个参数必须传 _crouchWanted (UpdateCrouch 刚算出的结果),
            // 不能传 body.IsCrouching —— 那是本方法自己写的输出, 传它就等于
            // "把上一次的结论当成这次的前提", 蹲下永远不生效。
            body.ReportMotion(Speed01(_currentSpeed), body.GlobalRotation.Y, _crouchWanted, _walkHeld);
        }

        private float GetGravity()
        {
            // 从项目设置读重力, 避免和地图/物理设定不一致
            var v = ProjectSettings.GetSetting("physics/3d/default_gravity", 9.8);
            return (float)v.AsDouble();
        }

        /// <summary>速度归一化值 (0..1+), 给散布/脚步声/雷达速度提示用。</summary>
        private float Speed01(float currentSpeed)
            => SpeedRun > 0.01f ? currentSpeed / SpeedRun : 0f;

        // ================================================================== 脚步声

        private void UpdateFootsteps(float dt, UnitBody body)
        {
            if (!body.IsOnFloor()) return;
            if (_walkHeld) return;   // 静步不产生脚步声 (契约: IntelSource.Footstep 只记静步以外的脚步)

            float speed = _currentSpeed;
            if (speed < StepSpeedThreshold) return;

            // 步频与速度成正比
            _stepAccum += speed * dt;
            float stepLength = 1.8f;   // 一步约 1.8 米
            if (_stepAccum < stepLength) return;
            _stepAccum = 0f;

            EmitFootstep(body);
        }

        /// <summary>
        /// 发出脚步声情报。契约要求: 这是 IntelSource.Footstep, 敌人据此在雷达上标记。
        /// 感知钩子 (任务 E 的 BotPerception) 尚未落地, 所以先写 UnitIntel + GD.Print,
        /// 等钩子存在时自动切换 (反射探测, 避免编译期依赖)。
        /// </summary>
        /// <summary>
        /// 发出脚步声情报。
        ///
        /// <para><b>之前这里有两个问题</b>：</para>
        /// <para>1. 只写了 <c>UnitIntel</c>，**没有上报给感知层**。
        /// 结果玩家的脚步在所有机器人耳朵里都不存在 —— 静步机制只约束了机器人，
        /// 对玩家单方面失效。正确入口是静态的
        /// <see cref="AI.BotPerception.ReportFootstep"/>（BotBrain 就是这么调的）。</para>
        /// <para>2. 下面原本有一段"反射调用 perception 组的 OnFootstep"的代码，
        /// 但**全仓库没有任何节点加入过 "perception" 组**，那段循环永远空转，
        /// 是死代码。已删除 —— 契约上感知层就是 ReportFootstep 这个静态入口。</para>
        ///
        /// <para>静步 (Shift) 在 <see cref="UpdateFootsteps"/> 里就已经 return 了，
        /// 所以这里不需要再判一次；ReportFootstep 内部也有 silent 分支做双保险。</para>
        /// </summary>
        private void EmitFootstep(UnitBody body)
        {
            // 【不要再往"自己的 intel"上写 Known (§CL)】
            //
            // 这里原来写的是：
            //     intel.Known |= IntelSource.Footstep;
            //     intel.LastHeardTime = now; intel.PositionUncertainty = 2.5f;
            // 而 `intel` 是 **body.Intel —— 本地玩家自己的那条情报**。
            //
            // `Known` 的语义是"**这个单位**被本地玩家队伍用哪些来源知道了"
            // (BotPerception.PublishIntelCore 里只对 Team != ObserverTeam 的敌人写它,
            // 见 BotPerception.cs 里 `if (intel.Team == ObserverTeam) return false;`)。
            // 把它写到自己身上 = "我方按脚步声知道了自己" —— 语义上不成立,
            // 实际上会让敌方机器人在 PickSafeSpawnFor 里从第一步就把玩家当成
            // "已知敌人"（`u.Team != team && u.Known != None` 的判据被点亮）。
            //
            // 脚步声对外的影响本来就有两条正路：
            //   1. AI.BotPerception.ReportFootstep(...)  —— 机器人能听见玩家
            //   2. session.Bus.Publish(FootstepEvent)   —— 雷达/方位音频的声音波纹
            // 两条都在下面照常发。这一块对"自己"的写入是多余的。

            // 响度由当前速度推: 快跑比慢走更响
            float loudness = Mathf.Clamp(_currentSpeed / Mathf.Max(0.1f, SpeedRun), 0.2f, 1f);

            // 上报给感知层 —— 这是"机器人能听见玩家脚步"的唯一实现点
            AI.BotPerception.ReportFootstep(body.GlobalPosition, body.Team, body.UnitId,
                silent: false);

            // 脚步事件也进 EventBus, 供雷达声音波纹 / 方位音频订阅
            var session = Game.GameSession.Instance;
            if (session != null)
            {
                session.Bus.Publish(new Game.FootstepEvent
                {
                    UnitId = body.UnitId,
                    Team = body.Team,
                    Position = body.GlobalPosition,
                    Loudness01 = loudness,
                });
            }
        }

        // ================================================================== 武器输入

        private void HandleWeaponInput(float dt, bool alive)
        {
            if (!alive) return;

            // ---- 切枪 ----
            // 切枪用 ConsumeSlot: 边沿 + 锁存, 保证"按了就生效"。见 _slotQueued 的说明。
            if (ConsumeSlot("slot_primary")) SwitchTo(1);
            else if (ConsumeSlot("slot_secondary")) SwitchTo(2);
            else if (ConsumeSlot("slot_melee")) SwitchTo(3);
            else if (ConsumeSlot("slot_throw")) SwitchTo(4);
            else if (ConsumeSlot("last_weapon")) SwitchToLastGun();

            // 鼠标滚轮切枪 (在 _UnhandledInput 里累积到 _wheelAccum, 这里消费)
            if (_wheelAccum != 0f)
            {
                int dir = _wheelAccum > 0f ? 1 : -1;
                _wheelAccum = 0f;
                CycleSlot(dir);
            }

            // ---- 开火 / 瞄准 / 换弹 ----
            var cur = Current;
            if (cur == null) return;

            bool fireHeld = Input.IsActionPressed("fire");
            bool adsHeld = Input.IsActionPressed("ads");
            bool ads = adsHeld && cur.Def != null && cur.Def.IsGun;

            // 开镜时间同步给相机 (用当前武器的 ads_time)
            Camera?.SetAds(ads, cur.Def != null ? cur.Def.AdsTime : SwitchTimeDefault);

            // auto 武器按住连发; semi/bolt 只在新按下时打。
            // 松手时也要调一次 TryFire(false), 让武器状态机把扳机标记清掉 (后坐力才会回中)。
            bool isAuto = cur.Def != null && cur.Def.FireMode == "auto";
            // 半自动/栓动: 每一扣一下打一发。**同样要锁存** ——
            // 否则玩家快速点一下会少打一枪 (实测: 注入按下后连等两帧
            // IsActionJustPressed("fire") 仍是 False)。
            // 全自动用 fireHeld (持续按住), 不需要锁存。
            bool trigger = isAuto ? fireHeld : Input.IsActionJustPressed("fire");

            if (trigger) cur.TryFire(true, ads);
            else if (!fireHeld) cur.TryFire(false, ads);

            // ---- 换弹 ----
            //
            // **不能只靠 IsActionJustPressed**: 它是**边沿**检测, 靠 Godot 内部的
            // "上一帧动作状态"判断。而这里跑在 _PhysicsProcess 里, 一帧物理可能
            // 对应多个渲染帧、也可能一帧物理里事件早就被消费掉了 ——
            // 于是"按了 R 但这一帧没采到边沿"就会**静默丢掉一次换弹**。
            //
            // 这不是测试环境特有的问题: 玩家在真机上快速点一下 R (短于一个物理帧)
            // 同样会没反应。FPS 游戏里"按了没反应"是最伤手感的 bug 之一。
            //
            // 所以两条路都走:
            //   · 边沿 (JustPressed) —— 常规路径
            //   · 锁存 (_reloadQueued, 在 _UnhandledInput 里置位) —— 兜底,
            //     保证"按过一次"一定会被处理一次, 处理完立即清掉。
            if (Input.IsActionJustPressed("reload") || _reloadQueued)
            {
                _reloadQueued = false;
                if (!cur.TryReload())
                {
                    // TryReload 返回 false 是**正常情况** (弹匣满 / 无备弹 /
                    // 正在切枪或换弹)。不报错、不刷屏 —— 玩家看到的就是"没反应",
                    // 与真实手感一致。留一行 Verbose 便于排查。
                    if (VerboseWeaponInput)
                        GD.Print($"[Player] 换弹被拒: 弹匣 {cur.MagAmmo}/{cur.MagSize} " +
                                 $"备弹 {cur.ReserveAmmo} 状态 {cur.State}");
                }
            }

            // 投掷蓄力: 按住开火键 = 捏雷, 松手 = 扔出
            if (cur.Def != null && cur.Def.IsThrowable)
            {
                if (fireHeld) cur.BeginCook(ThrowableCookMax);
                else cur.ReleaseCook();
            }
        }

        /// <summary>滚轮循环切换武器槽位 (1→2→3→4→1)。</summary>
        private void CycleSlot(int direction)
        {
            int slot = ActiveSlot;
            for (int i = 0; i < 4; i++)
            {
                slot += direction;
                if (slot < 1) slot = 4;
                else if (slot > 4) slot = 1;
                if (SlotFor(slot) != null)
                {
                    SwitchTo(slot);
                    return;
                }
            }
        }

        private void SwitchTo(int slot)
        {
            if (slot == ActiveSlot) return;
            var w = SlotFor(slot);
            if (w == null) return;

            Current?.CancelReload();
            ActiveSlot = slot;
            if (w.Def != null && w.Def.IsGun) _lastGun = w;

            // 【切枪必须走 Deploying 状态, 否则"切枪有前后摇"这件事不存在】
            //
            // 原来这里只改了 ActiveSlot —— 而 `Current` 是 `SlotFor(ActiveSlot)`
            // 的纯查表, 所以切枪是**瞬间完成**的:
            //   · 武器状态从来没进过 Deploying ⇒ IsDeploying 恒为 false;
            //   · deploy_time (各枪 0.30~0.80 秒) 这个参数**在切枪路径上完全没被用**;
            //   · HUD 拿不到"正在切枪"的信号 (实测探针: 切枪全程 IsDeploying=false)。
            //
            // 竞技射击里这是硬伤: 切枪没有代价, 玩家可以无脑在步枪/刀之间来回切。
            // 而数据表明明配了 deploy_time —— 意图是有的, 只是没接线。
            //
            // 用 Load(def) 而不是自己设状态: Load 就是为"切枪"设计的
            // (它的注释写着"切枪时调用"), 里面已经包含了进 Deploying 与弹药处理。
            // 用 Load(def, fullAmmo: false) —— **不能**用默认参数。
            //
            // Load 的第二个参数默认 true, 而 true 的语义是
            // `MagAmmo = def.Mag; ReserveAmmo = def.Reserve;` (**装满**)。
            // 切枪路径上传 true 等于"每切一次枪就补满弹匣" ——
            // 那是个无限弹药的漏洞, 而且玩家根本察觉不到自己占了便宜。
            //
            // false 走的是 `Math.Min(MagAmmo, def.Mag)` —— 保留当前弹药,
            // 只在超过容量时截断。这才是"把枪收回背上再拿出来"的语义。
            if (w.Def != null) w.Load(w.Def, false);
        }

        private void SwitchToLastGun()
        {
            var gun = _lastGun;
            if (gun == null) return;
            int slot = gun == SlotPrimary ? 1 : gun == SlotSecondary ? 2 : ActiveSlot;
            SwitchTo(slot);
        }

        // ================================================================== 目标物

        private void HandleObjective(bool alive)
        {
            bool held = Input.IsActionPressed("use_objective");
            var obj = Objective;

            if (!alive || obj == null)
            {
                if (PerformingObjective) { obj?.CancelObjective(); PerformingObjective = false; ObjectiveKind = ObjectiveKind.None; }
                return;
            }

            if (!held)
            {
                if (PerformingObjective)
                {
                    obj.CancelObjective();
                    PerformingObjective = false;
                    ObjectiveKind = ObjectiveKind.None;
                }
                return;
            }

            // 按住 E: 优先拆包, 其次下包
            if (obj.CanDefuse())
            {
                PerformingObjective = true;
                ObjectiveKind = ObjectiveKind.Defusing;
                obj.BeginDefuse();
            }
            else if (obj.CanPlant())
            {
                PerformingObjective = true;
                ObjectiveKind = ObjectiveKind.Planting;
                obj.BeginPlant();
            }
            else if (PerformingObjective)
            {
                obj.CancelObjective();
                PerformingObjective = false;
                ObjectiveKind = ObjectiveKind.None;
            }
        }

        // ================================================================== 相机 / 情报同步

        private void UpdateCamera(float dt, UnitBody body)
        {
            var cam = Camera;
            if (cam == null) return;

            // 身体只跟 Yaw 转 (俯仰由相机处理)。
            //
            // 【这一行现在是冗余的, 但故意留着】
            // 真正起作用的是 _Process 里提前调的 SyncBodyYaw() ——
            // 移动必须拿到"本帧"的 Yaw, 所以那件事提到了 UpdateMovement 前面。
            // 这里再写一次是幂等的 (同一个 cam.YawDeg), 保留它的好处是
            // UpdateCamera 单独看仍然自洽 —— 万一以后有别的调用路径直接用
            // UpdateCamera, 朝向不会漏更新。
            body.GlobalRotation = new Vector3(0f, Mathf.DegToRad(cam.YawDeg), 0f);

            // 视线高度: 蹲下平滑过渡
            float targetEye = body.IsCrouching ? EyeHeightCrouch : EyeHeight;
            cam.EyeHeightStand = EyeHeight;
            cam.EyeHeightCrouch = EyeHeightCrouch;

            cam.Update(dt, targetEye, _currentSpeed / System.MathF.Max(0.1f, SpeedRun), body.IsOnFloor());

            // 把后坐力模型接到相机
            var cur = Current;
            if (cur != null && cam.Recoil != cur.Recoil) cam.Recoil = cur.Recoil;
        }

        private void SyncIntel(UnitBody body)
        {
            var intel = body.Intel;
            if (intel == null) return;

            var cam = Camera;
            if (cam != null)
            {
                intel.Yaw = Mathf.DegToRad(cam.YawDeg);
                intel.Pitch = Mathf.DegToRad(cam.PitchDeg);
            }

            var cur = Current;
            if (cur != null) intel.Reloading = cur.IsReloading;

            if (PerformingObjective)
            {
                intel.PerformingObjective = true;
                intel.ObjectiveKind = ObjectiveKind;
            }
            else
            {
                intel.PerformingObjective = false;
                intel.ObjectiveKind = ObjectiveKind.None;
            }
        }

        // ================================================================== 对外接口

        /// <summary>受击时调用: 施加减速 (hit_flinch_multiplier / hit_flinch_time)。</summary>
        public void ApplyHitFlinch()
        {
            _flinchUntil = (float)Time.GetTicksMsec() / 1000f + HitFlinchTime;
            _flinchScale = HitFlinchMultiplier;
        }

        /// <summary>复活: 重置所有状态。</summary>
        public void Respawn(Vector3 worldPos, float yaw)
        {
            Body?.Respawn(worldPos, yaw);
            Camera?.ResetView(Mathf.RadToDeg(yaw));
            foreach (var s in new[] { SlotPrimary, SlotSecondary, SlotMelee, SlotThrowable })
                s?.ResetForRespawn();
            PerformingObjective = false;
            ObjectiveKind = ObjectiveKind.None;
            _flinchUntil = 0f;
            _stepAccum = 0f;
        }

        /// <summary>把身体位置写进 intel (每帧; 供雷达/大地图读取)。</summary>
        public void ForceIntelSync()
        {
            if (Body != null) SyncIntel(Body);
        }
    }
}