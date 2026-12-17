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

        [Export] public float MeleeDamage = 55f;
        [Export] public float MeleeRange = 2.0f;
        [Export] public float MeleeCooldown = 0.62f;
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

        /// <summary>当前弹匣/备弹 (HUD 用)。</summary>
        public int MagAmmo => Current != null ? Current.MagAmmo : 0;
        public int ReserveAmmo => Current != null ? Current.ReserveAmmo : 0;
        public bool IsReloading => Current != null && Current.IsReloading;
        public float SpreadDeg => Current != null ? Current.CurrentSpreadDeg : 0f;

        /// <summary>是否正在下包/拆包 (HUD 进度环用)。</summary>
        public bool PerformingObjective { get; private set; }
        public ObjectiveKind ObjectiveKind { get; private set; } = ObjectiveKind.None;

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
                AddChild(Camera);
            }

            // 相机挂在身体下, 只继承 Y 轴旋转 (俯仰由相机自己管)
            if (Camera.GetParent() == null) Body.AddChild(Camera);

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
        /// 从 <see cref="IronFlow.Game.GameConfig.Current"/> 拉取 player / throwable 两段配置。
        /// GameConfig 尚未加载时 (Current == null) 静默跳过, 保留 [Export] 的默认值。
        /// </summary>
        private void ApplyGameConfig()
        {
            var cfg = IronFlow.Game.GameConfig.Current;
            if (cfg == null) return;

            var p = cfg.Player;
            if (p != null)
            {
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
                MeleeDamage = p.MeleeDamage;
                MeleeRange = p.MeleeRange;
                MeleeCooldown = p.MeleeCooldown;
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
        }

        public override void _Process(double delta)
        {
            float dt = (float)delta;
            var body = Body;
            if (body == null) return;

            bool alive = body.State == UnitState.Alive;

            ReadMovementInput(alive);
            UpdateCrouch(dt, alive);
            UpdateMovement(dt, body, alive);
            UpdateFootsteps(dt, body);
            HandleWeaponInput(dt, alive);
            HandleObjective(alive);
            UpdateCamera(dt, body);
            SyncIntel(body);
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

        private void UpdateCrouch(float dt, bool alive)
        {
            if (_capsule == null || _capsuleShape == null || Body == null) return;

            bool wantCrouch = _crouchHeld && alive;

            // 站起前检查头顶是否有空间
            if (wantCrouch == false && Body.IsCrouching)
            {
                if (!HasHeadroom()) wantCrouch = true;
            }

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
                }
            }
            else if (wishLen > 0.01f && wish.LengthSquared() > 1e-6f)
            {
                // 空中控制: 只能小幅修正方向 (speed_air_control)
                Vector3 desired = wish.Normalized() * (speed * wishLen * AirControl);
                flat = flat.MoveToward(desired, AccelAir * dt * speed);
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
            body.ReportMotion(Speed01(_currentSpeed), body.GlobalRotation.Y, body.IsCrouching, _walkHeld);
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
        private void EmitFootstep(UnitBody body)
        {
            var intel = body.Intel;
            if (intel != null)
            {
                intel.Known |= IntelSource.Footstep;
                intel.LastHeardTime = (float)Time.GetTicksMsec() / 1000f;
                intel.PositionUncertainty = 2.5f;   // 声音情报误差比视野大
            }

            // 尝试调用感知钩子 (如果存在)
            var tree = GetTree();
            if (tree == null) return;
            foreach (Node n in tree.GetNodesInGroup("perception"))
            {
                var m = n.GetType().GetMethod("OnFootstep",
                    new System.Type[] { typeof(UnitBody), typeof(Vector3), typeof(float) });
                if (m == null) continue;
                try { m.Invoke(n, new object[] { body, body.GlobalPosition, _currentSpeed }); }
                catch (System.Exception e) { GD.Print($"[Player] 感知钩子调用失败: {e.Message}"); }
            }
        }

        // ================================================================== 武器输入

        private void HandleWeaponInput(float dt, bool alive)
        {
            if (!alive) return;

            // ---- 切枪 ----
            if (Input.IsActionJustPressed("slot_primary")) SwitchTo(1);
            else if (Input.IsActionJustPressed("slot_secondary")) SwitchTo(2);
            else if (Input.IsActionJustPressed("slot_melee")) SwitchTo(3);
            else if (Input.IsActionJustPressed("slot_throw")) SwitchTo(4);
            else if (Input.IsActionJustPressed("last_weapon")) SwitchToLastGun();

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
            bool trigger = isAuto ? fireHeld : Input.IsActionJustPressed("fire");

            if (trigger) cur.TryFire(true, ads);
            else if (!fireHeld) cur.TryFire(false, ads);

            if (Input.IsActionJustPressed("reload")) cur.TryReload();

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

            // 身体只跟 Yaw 转 (俯仰由相机处理)
            body.GlobalRotation = new Vector3(0f, cam.YawDeg * Mathf.DegToRad, 0f);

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
                intel.Yaw = cam.YawDeg * Mathf.DegToRad;
                intel.Pitch = cam.PitchDeg * Mathf.DegToRad;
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
            Camera?.ResetView(yaw * Mathf.RadToDeg);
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