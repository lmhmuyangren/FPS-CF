using Godot;
using IronFlow.Player;
using IronFlow.Core;

namespace IronFlow.Combat
{
    /// <summary>武器状态机的状态。</summary>
    public enum WeaponState : byte
    {
        Idle = 0,
        Firing = 1,
        Reloading = 2,
        Deploying = 3,
        BoltCycle = 4,
        MeleeSwing = 5,
        Throwing = 6,
    }

    /// <summary>
    /// 一把武器的运行时实例: 弹药 / 状态机 / 散布 / 后坐力 / 开火表现。
    ///
    /// 设计要点:
    /// - 所有数值来自 <see cref="WeaponDef"/> (data/weapons.yaml), 代码里不写任何伤害/射速字面量;
    /// - 状态机集中在一处, PlayerController 只管"什么时候允许开火", 不管"开火内部怎么转";
    /// - 命中判定全部走 <see cref="HitscanResolver"/>, 与机器人共用同一条路径。
    /// </summary>
    public partial class WeaponInstance : Node3D
    {
        // ---- 输入 ----
        [Export] public WeaponDef? Def { get; set; }

        [Export] public int OwnerUnitId { get; set; } = -1;
        [Export] public Team OwnerTeam { get; set; } = Team.None;

        /// <summary>玩家身体 (取位置/朝向/移动状态)。</summary>
        [Export] public UnitBody? Body { get; set; }

        /// <summary>相机 (取瞄准射线/FOV/ADS)。</summary>
        [Export] public PlayerCamera? Cam { get; set; }

        // ---- 投掷物物理 (由 PlayerController 从 config throwable 段灌入) ----
        [Export] public float ThrowSpeedMin = 8.0f;
        [Export] public float ThrowSpeedMax = 19.0f;
        [Export] public float ThrowUpAngle = 0.22f;
        [Export] public float ThrowableGravityScale = 1.0f;
        [Export] public float ThrowableBounceDamping = 0.42f;
        [Export] public float ThrowableFriction = 0.82f;
        [Export] public float ThrowableRadiusDamage = 3.6f;
        [Export] public float ThrowableMass = 0.25f;

        /// <summary>
        /// 两次投掷之间的最短间隔 (秒), 来自 config_global.yaml 的
        /// <c>player.grenade_cooldown</c>, 由 <c>PlayerController.EnsureSlots</c> 灌入。
        /// <para><b>默认值故意是 0 而不是 0.95</b>: 0 表示"还没人灌进来",
        /// 于是 <c>TryThrow</c> 走 0.95 兜底 —— 行为与写死时代完全一致,
        /// 但自检可以靠 <c>GrenadeCooldown &gt; 0</c> 判断"到底接线了没有"。
        /// 如果这里也写 0.95, 断言在"没接线"时同样成立, 就是一条永远通过的假断言
        /// (PROJECT_MEMORY §8.33 / ISSUES_LOG §BZ)。</para>
        /// <para>顺带纠正一处假注释: 原来这里写"由 PlayerController 统一管", 但
        /// PlayerController 只是把这个值读进了自己的 [Export] 字段, 从来没有下发到槽位,
        /// TryThrow 一直用写死的 0.95f —— 改配置永远没反应
        /// (见 docs/fix_grenade_cooldown.md)。</para>
        /// </summary>
        [Export] public float GrenadeCooldown = 0f;

        /// <summary>
        /// 当前近战武器真正生效的三项参数, **全部直接取自 weapons.yaml 的 melee 段**
        /// (伤害 <c>damage</c> / 距离 <c>range</c> / 冷却 <c>cooldown</c>),
        /// 消费点分别是 <c>TryMelee</c> 里的 <c>d.Damage</c> / <c>dist &gt; d.Range</c> /
        /// <c>now + d.Cooldown</c>。
        /// <para><b>为什么要单独暴露</b>: config_global.yaml 里曾有一组全局单值
        /// <c>player.melee_damage / melee_range / melee_cooldown</c> (55 / 2.0 / 0.62),
        /// 与武器表的逐项值 (58+72 / 2.1+2.3 / 0.58+0.80) **已经不一致**, 而武器表才是
        /// 唯一生效的那套。那三个键已删除; 暴露这三个只读量是为了让"近战参数来自武器表"
        /// 这件事可断言 —— 否则删掉旧键之后, "近战参数没接上"这类缺陷没有信号
        /// (docs/fix_grenade_cooldown.md §任务C)。</para>
        /// <para>非近战武器时为 0 (weapons.yaml 的枪械段没有这三项的有效语义)。</para>
        /// </summary>
        public float MeleeDamageEffective => Def != null && Def.IsMelee ? Def.Damage : 0f;
        public float MeleeRangeEffective => Def != null && Def.IsMelee ? Def.Range : 0f;
        public float MeleeCooldownEffective => Def != null && Def.IsMelee ? Def.Cooldown : 0f;

        // ---- 弹药 ----
        public int MagAmmo { get; private set; }
        public int ReserveAmmo { get; private set; }
        public int MaxReserve => Def != null ? Def.MaxReserve : 0;
        public int MagSize => Def != null ? Def.Mag : 0;

        // ---- 状态 ----
        public WeaponState State { get; private set; } = WeaponState.Idle;
        public bool IsReloading => State == WeaponState.Reloading;
        public bool IsDeploying => State == WeaponState.Deploying;
        /// <summary>
        /// 此刻能否开火: 状态允许 (Idle / Firing) **并且弹匣里还有子弹**。
        ///
        /// <para><b>原来只判状态, 不判弹药 —— 这是个契约不符的 bug。</b></para>
        ///
        /// <para><c>AI.IBotWeapon.CanFireNow</c> 的注释写的是
        /// "true = 此刻可以开火 (**弹匣非空**、不在换弹、冷却结束)"。
        /// 而实现是 <c>State == Idle || State == Firing</c>, **完全没看弹药**。</para>
        ///
        /// <para>后果: 机器人把弹匣打空后 <c>CanFireNow</c> 仍然返回 true,
        /// 于是 <c>BotBrain.TickCombat</c> 里那个
        /// <c>if (!wpn.CanFireNow) { wpn.Reload(); }</c> **永远不会走到** ——
        /// 机器人打空一梭子后就再也开不了枪, 也不换弹。
        /// 实测团队竞技: 弹匣总剩余 30 秒内从 254 掉到 **0**, 之后全场无人受伤。</para>
        ///
        /// <para>修法: 把"弹匣非空"补进判据, 让实现和契约一致。
        /// 没有 <c>Def</c> 时视为可开火 (和原来一致, 避免空引用)。</para>
        /// </summary>
        public bool CanFireNow =>
            (State == WeaponState.Idle || State == WeaponState.Firing) &&
            (Def == null || MagAmmo > 0);

        /// <summary>当前散布角 (度), PlayerCamera/HUD 读取。</summary>
        public float CurrentSpreadDeg { get; private set; }

        /// <summary>后坐力模型 (相机直接引用它做冲拳)。</summary>
        public RecoilModel Recoil { get; } = new();

        /// <summary>开火事件 (给音效/枪声情报/网络用)。</summary>
        public event System.Action<WeaponInstance, HitResult>? Fired;

        /// <summary>换弹开始/结束。</summary>
        public event System.Action<WeaponInstance, bool>? ReloadChanged;

        /// <summary>切枪完成。</summary>
        public event System.Action<WeaponInstance>? Deployed;

        // ---- 内部计时 ----
        private float _nextFireTime;
        private float _reloadEndTime;
        private float _deployEndTime;
        private float _boltEndTime;
        private float _meleeEndTime;
        private float _throwEndTime;
        private bool _reloadTactical;
        private bool _triggerHeld;
        private bool _triggerHeldPrev;
        private int _shotsFired;
        private int _throwCount;
        private float _cookTime;
        private float _cookMax;
        private bool _cooking;
        private Node3D? _viewModel;
        private MeshInstance3D? _muzzleFlash;
        private float _muzzleFlashTime;

        public override void _Ready()
        {
            // 视图模型挂在相机下, 才能跟着视角一起动
            BuildViewModel();
        }

        // ================================================================== 初始化

        /// <summary>当前视图模型节点 (未建时为 null)。由 PlayerController 在装枪后绑给相机。</summary>
        public Node3D? ViewModelNode => _viewModel;

        /// <summary>装载武器 (切枪时调用)。清空弹药状态并按 deploy_time 进入 deploying。</summary>
        public void Load(WeaponDef def, bool fullAmmo = true)
        {
            Def = def;
            Recoil.Weapon = def;
            State = WeaponState.Deploying;

            if (def != null)
            {
                if (fullAmmo)
                {
                    MagAmmo = def.Mag;
                    ReserveAmmo = def.Reserve;
                }
                else
                {
                    // MagAmmo / def.Mag 都是 int -> 用 Math.Min (MathF 只处理 float)
                    MagAmmo = System.Math.Min(MagAmmo, def.Mag);
                    ReserveAmmo = System.Math.Min(ReserveAmmo, def.MaxReserve);
                }
                _throwCount = def.IsThrowable ? def.Count : 0;
            }

            _deployEndTime = (float)Time.GetTicksMsec() / 1000f + (def != null ? def.DeployTime : 0.5f);
            _nextFireTime = _deployEndTime;
            _shotsFired = 0;
            CurrentSpreadDeg = def != null ? def.SpreadBase : 0f;
            RebuildViewModel();
            Deployed?.Invoke(this);
        }

        /// <summary>
        /// 补满弹药 (弹匣 + 备弹)。复活时由 <see cref="ResetForRespawn"/> 调用;
        /// 也是外部"补弹"的唯一入口 (原来全仓库零调用 —— 机器人 150 发打完永久空枪)。
        /// </summary>
        public void RefillAmmo()
        {
            var d = Def;
            if (d == null) return;
            MagAmmo = d.Mag;
            ReserveAmmo = d.Reserve;
        }

        // ================================================================== 每帧

        public override void _Process(double delta)
        {
            float dt = (float)delta;
            var d = Def;
            if (d == null) return;

            float now = (float)Time.GetTicksMsec() / 1000f;

            switch (State)
            {
                case WeaponState.Deploying:
                    if (now >= _deployEndTime)
                    {
                        State = WeaponState.Idle;
                        Deployed?.Invoke(this);
                    }
                    break;

                case WeaponState.Reloading:
                    if (now >= _reloadEndTime) FinishReload();
                    break;

                case WeaponState.BoltCycle:
                    if (now >= _boltEndTime) State = WeaponState.Idle;
                    break;

                case WeaponState.MeleeSwing:
                    if (now >= _meleeEndTime) State = WeaponState.Idle;
                    break;

                case WeaponState.Throwing:
                    UpdateCooking(dt);
                    if (now >= _throwEndTime) State = WeaponState.Idle;
                    break;
            }

            UpdateSpread(dt, d);
            UpdateRecoil(dt);
            UpdateMuzzleFlash(dt);
            UpdateViewModelMotion(dt, d);
        }

        // ================================================================== 开火

        /// <summary>
        /// 尝试开火。由 PlayerController 在 fire 动作按下时调用 (auto 武器每帧调, semi/bolt 只在按下瞬间调)。
        /// 返回 true 表示这一帧真的打出去了一发。
        /// </summary>
        public bool TryFire(bool triggerHeld, bool ads)
        {
            _triggerHeld = triggerHeld;

            // 半自动/栓动 weapons 的"新按下"沿: 只有本帧从松到紧才算一次扣扳机。
            //  latch 必须在任何提前 return 之前清除, 否则空仓时卡住 latch 会导致
            //  "打空一梭子后重新装弹, 按住扳机却打不出第二发"。
            var d0 = Def;
            bool semiOrBolt = d0 != null && d0.FireMode != "auto";
            bool freshPull = triggerHeld && !_triggerHeldPrev;
            _triggerHeldPrev = triggerHeld;

            // 【没有扣扳机就不开火 (§CJ)】
            //
            // 原来这里没有这一句 —— 而 PlayerController 每帧在"没按左键"时调的是
            //   else if (!fireHeld) cur.TryFire(false, ads);
            // (本意: 清掉扳机标记, 让后坐力回中)。
            // TryFire(false) 之后一路走到 TryGunFire(triggerHeld=false) ——
            // 而 TryGunFire **从不检查 triggerHeld** ⇒ **不按左键枪也会一直开火**,
            // 直到弹匣打空。近战 (TryMelee) / 投掷 (TryThrow) 同病: 不按也会砍/扔。
            //
            // 实测证据 (真窗口截图 + 测试日志):
            //   · 开局 2 秒、没碰鼠标: 弹匣 30 → 13 (shot.tscn 的 02_match_start.png)
            //   · play.gd: "开火前" 弹匣已经是 17 (移动那 1.4 秒里自己打掉了 13 发),
            //     "武器静止" 之后又自己从 14 掉到 0("重试换弹 (弹匣=0/30)")。
            // 以前的测试全绿是因为它们只断言"按了会减少", 没人断言"没按不会减少"。
            //
            // 修法: 扣扳机是开火的**必要条件**。这里放在 latch 记账**之后**,
            // 所以 `_triggerHeld=false` 与 `_triggerHeldPrev=false` 仍然会被写 ——
            // 松手时清零扳机标记 (后坐力回中) 的既定行为不受影响。
            if (!triggerHeld) return false;

            var d = Def;
            if (d == null || Body == null) return false;

            float now = (float)Time.GetTicksMsec() / 1000f;

            if (State == WeaponState.Deploying || State == WeaponState.Reloading) return false;
            if (now < _nextFireTime) return false;

            if (d.IsThrowable) return TryThrow(ads);
            if (d.IsMelee) return TryMelee();
            if (semiOrBolt && !freshPull) return false;

            return TryGunFire(triggerHeld, ads, now, d);
        }

        private bool TryGunFire(bool triggerHeld, bool ads, float now, WeaponDef d)
        {
            if (MagAmmo <= 0)
            {
                if (triggerHeld) TryReload();
                return false;
            }

            if (State == WeaponState.BoltCycle) return false;

            // ---- 消耗弹药 ----
            MagAmmo--;
            _shotsFired++;
            _nextFireTime = now + d.Interval;

            // 开火即解除出生保护 —— 否则"复活后无敌"会变成赖皮机制。
            // 见 UnitBody 的 spawn protection 说明。
            Body?.ConsumeSpawnProtection();

            // ---- 弹道 ----
            Vector3 origin = Cam != null ? Cam.GetAimOrigin() : Body.GlobalPosition + Vector3.Up * 1.5f;
            Vector3 dir = Cam != null ? Cam.GetAimRay() : -Body.GlobalTransform.Basis.Z;
            float spread = CurrentSpreadDeg;

            // 射程: 用武器自身衰减表的最远距离 ×2 作为弹道上限, 保证衰减段完整生效
            float range = BulletRange(d);

            var hit = HitscanResolver.Resolve(origin, dir, range, spread, d, OwnerUnitId, OwnerTeam, Body);

            ApplyHit(hit, d);

            // ---- 跨模块事件发布 ----
            // 这两个事件之前**全仓库零发布**, 导致一整批功能断链:
            //   WeaponFiredEvent → 枪声情报 (IntelSource.Gunshot)、曳光同步、后坐同步
            //   HitEvent         → 命中标记、命中确认音
            // 订阅方: BotPerception (声音情报)、AudioBus (音效)、雷达 (声音波纹)。
            // 发布点放在这里而不是别处, 是因为"真的打出去一发"只有这里知道。
            PublishFireEvents(origin, dir, hit, d);

            // ---- 后坐力 / 散布 ----
            Recoil.OnShot(d);
            AddSpreadPerShot(d);

            // ---- 表现 ----
            SpawnMuzzleFlash(d);
            if (d.TracerEvery > 0 && _shotsFired % d.TracerEvery == 0)
                SpawnTracer(origin, hit);

            // ---- 状态推进 ----
            if (d.FireMode == "bolt" && d.BoltTime > 0f)
            {
                State = WeaponState.BoltCycle;
                _boltEndTime = now + d.BoltTime;
            }
            else
            {
                State = WeaponState.Firing;
            }

            Fired?.Invoke(this, hit);
            return true;
        }

        /// <summary>
        /// 发布开火与命中事件。
        ///
        /// <para>这两个事件之前**全仓库零发布**, 一批功能因此断链:
        /// <list type="bullet">
        /// <item><see cref="Game.WeaponFiredEvent"/> → 枪声情报 (IntelSource.Gunshot)、
        ///       雷达声音波纹、枪声方位音频、曳光/后坐同步</item>
        /// <item><see cref="Game.HitEvent"/> → 命中标记、命中确认音</item>
        /// </list></para>
        ///
        /// <para>枪声半径按 config 的 hear_range 兜底 34m (与 BotPerception.GunshotDefaultRadius
        /// 一致), 这样"听见枪声"的范围和机器人的听觉范围是同一个数。</para>
        ///
        /// <para>GameSession 缺失时静默跳过 —— 事件是**通知**, 不是主流程,
        /// 不能因为没人听就把开火搞失败。</para>
        /// </summary>
        private void PublishFireEvents(Vector3 origin, Vector3 dir, HitResult hit, WeaponDef d)
        {
            var session = Game.GameSession.Instance;
            if (session == null) return;

            var team = Body != null ? Body.Team : OwnerTeam;
            float loudness = Mathf.Clamp(1f - (hit.Distance / 120f), 0.15f, 1f);

            session.Bus.Publish(new Game.WeaponFiredEvent
            {
                AttackerUnitId = OwnerUnitId,
                AttackerTeam = team,
                WeaponId = d.Id,
                Origin = origin,
                Direction = dir,
                Distance = hit.Distance,
            });

            // 枪声情报: 让所有队伍里够近、穿墙后仍可闻的观察者收到
            AI.BotPerception.ReportGunshot(origin, AI.BotPerception.GunshotDefaultRadius, team, OwnerUnitId);

            // 命中确认 (只在本局真的打中人时发)
            if (hit.Hit && hit.TargetUnitId >= 0)
            {
                session.Bus.Publish(new Game.HitEvent
                {
                    AttackerUnitId = OwnerUnitId,
                    VictimUnitId = hit.TargetUnitId,
                    Bone = hit.Bone,
                    Damage = hit.RawDamage,
                    Headshot = hit.Bone == HitBone.Head,
                    Killed = false,     // 致死由 UnitBody.Died 那条链负责, 这里不猜
                    Distance = hit.Distance,
                });
            }
        }

        private void ApplyHit(HitResult hit, WeaponDef d)
        {
            if (!hit.Hit || hit.TargetUnitId < 0) return;

            var target = hit.TargetNode as UnitBody;
            if (target == null) return;
            if (target.State != UnitState.Alive) return;

            bool headshot = hit.Bone == HitBone.Head;

            var req = new DamageRequest
            {
                AttackerUnitId = OwnerUnitId,
                AttackerTeam = OwnerTeam,
                WeaponId = d.Id,
                BaseDamage = hit.RawDamage,
                Headshot = headshot,
                Distance = hit.Distance,
                SourcePosition = Cam != null ? Cam.GetAimOrigin() : Body != null ? Body.GlobalPosition : Vector3.Zero,
                IsExplosion = false,
                ExplosionRadius = 0f,
                Backstab = false,
            };

            var pipeline = DamagePipeline.Current;
            if (pipeline != null) pipeline.Apply(in req, target);
            else target.ApplyDamage(hit.RawDamage, headshot, OwnerUnitId, req.SourcePosition);
        }

        /// <summary>弹道射程 = 衰减表最远点 ×2, 没有衰减表时用武器默认。</summary>
        private static float BulletRange(WeaponDef d)
        {
            float max = 0f;
            foreach (var (dist, _) in d.Falloff) max = System.MathF.Max(max, dist);
            return max > 0f ? max * 2f : 120f;
        }

        // ================================================================== 近战

        private bool TryMelee()
        {
            var d = Def;
            if (d == null || Body == null) return false;

            float now = (float)Time.GetTicksMsec() / 1000f;
            if (now < _nextFireTime) return false;
            if (State == WeaponState.MeleeSwing) return false;

            State = WeaponState.MeleeSwing;
            _meleeEndTime = now + d.SwingTime;
            _nextFireTime = now + d.Cooldown;

            // 近战命中: 圆锥检测 (范围 = d.Range, 角度 = 60 度锥)
            Vector3 origin = Cam != null ? Cam.GetAimOrigin() : Body.GlobalPosition + Vector3.Up * 1.5f;
            Vector3 dir = Cam != null ? Cam.GetAimRay() : -Body.GlobalTransform.Basis.Z;
            if (dir.LengthSquared() < 1e-6f) dir = new Vector3(0f, 0f, -1f);
            dir = dir.Normalized();

            float bestDot = Mathf.Cos(Mathf.DegToRad(30f));   // 60 度锥
            UnitBody? best = null;
            float bestDist = 0f;

            var tree = GetTree();
            if (tree != null)
            {
                foreach (Node n in tree.GetNodesInGroup(Ballistics.GroupUnits))
                {
                    if (n is not UnitBody ub) continue;
                    if (ub.State != UnitState.Alive) continue;
                    if (ub.UnitId == OwnerUnitId) continue;

                    Vector3 to = ub.CenterPosition - origin;
                    float dist = to.Length();
                    if (dist > d.Range) continue;
                    if (dist < 0.001f) continue;

                    float dot = dir.Dot(to / dist);
                    if (dot < bestDot) continue;

                    best = ub;
                    bestDist = dist;
                }
            }

            if (best != null)
            {
                // 背刺判定: 目标背对本方向 = 打在背后
                bool backstab = IsBackstab(best, dir);
                var req = new DamageRequest
                {
                    AttackerUnitId = OwnerUnitId,
                    AttackerTeam = OwnerTeam,
                    WeaponId = d.Id,
                    BaseDamage = d.Damage,
                    Headshot = false,
                    Distance = bestDist,
                    SourcePosition = origin,
                    IsExplosion = false,
                    ExplosionRadius = 0f,
                    Backstab = backstab,
                };

                var pipeline = DamagePipeline.Current;
                if (pipeline != null) pipeline.Apply(in req, best);
                else best.ApplyDamage(d.Damage, false, OwnerUnitId, origin);
            }

            Fired?.Invoke(this, new HitResult
            {
                Hit = best != null,
                Bone = HitBone.Limb,
                Distance = bestDist,
                WorldPos = origin + dir * (best != null ? bestDist : d.Range),
                WorldNormal = Vector3.Up,
                TargetUnitId = best != null ? best.UnitId : -1,
                TargetNode = best,
                RawDamage = d.Damage,
            });
            return true;
        }

        private static bool IsBackstab(UnitBody target, Vector3 attackDir)
        {
            // 目标的"前方"是它的 -Z (Godot 约定), 投到水平面。
            // 攻击方向也投到水平面; 两者点积大 = 我们是顺着目标面朝的方向打过去 = 打在它背后。
            Vector3 targetForward = -target.GlobalTransform.Basis.Z;
            targetForward.Y = 0f;
            if (targetForward.LengthSquared() < 1e-4f) return false;
            targetForward = targetForward.Normalized();

            Vector3 away = attackDir;
            away.Y = 0f;
            if (away.LengthSquared() < 1e-4f) return false;
            away = away.Normalized();

            return targetForward.Dot(away) > 0.35f;
        }

        // ================================================================== 投掷物

        private bool TryThrow(bool ads)
        {
            var d = Def;
            if (d == null) return false;

            float now = (float)Time.GetTicksMsec() / 1000f;
            if (_throwCount <= 0) return false;
            if (now < _nextFireTime) return false;

            _throwCount--;
            _cooking = false;
            _cookTime = 0f;
            State = WeaponState.Throwing;
            _throwEndTime = now + Mathf.Max(0.15f, d.SwingTime);
            // 投掷冷却来自 config_global.yaml 的 player.grenade_cooldown
            // (GameConfig -> PlayerController.ApplyGameConfig -> EnsureSlots -> 这里)。
            // <=0 视为"没配", 退回字段默认 0.95s —— 与近战/枪械一致, 冷却不允许是 0 或负。
            float cd = GrenadeCooldown > 0f ? GrenadeCooldown : 0.95f;
            _nextFireTime = now + cd;

            SpawnProjectile(d, now);
            return true;
        }

        private void UpdateCooking(float dt)
        {
            if (!_cooking) return;
            _cookTime += dt;
        }

        /// <summary>开始蓄力 (按住投掷键)。cookMax 来自 config 的 throwable.cook_max。</summary>
        public void BeginCook(float cookMax)
        {
            _cooking = true;
            _cookTime = 0f;
            _cookMax = System.MathF.Max(0.1f, cookMax);
        }

        /// <summary>松手: 停止烹饪计时。真正的"扔出"由 TryThrow 完成。</summary>
        public void ReleaseCook()
        {
            _cooking = false;
        }

        /// <summary>当前已捏住的时间 (给 HUD 提示用)。</summary>
        public float CookedTime => _cookTime;

        private void SpawnProjectile(WeaponDef d, float now)
        {
            var tree = GetTree();
            if (tree == null || tree.CurrentScene == null) return;

            var proj = new ThrowableProjectile();
            proj.Name = "Projectile_" + d.Id;
            tree.CurrentScene.AddChild(proj);

            // 投掷起点/方向: 用相机的瞄准射线, 保证"看到哪扔到哪"
            Vector3 origin = Cam != null ? Cam.GetAimOrigin()
                              : Body != null ? Body.GlobalPosition + Vector3.Up * 1.5f
                              : Vector3.Zero;
            Vector3 dir = Cam != null ? Cam.GetAimRay() : new Vector3(0f, 0f, -1f);

            // 起手偏移: 从眼睛前方一点生成, 避免贴着墙扔时卡进几何体
            proj.GlobalPosition = origin + dir * 0.4f + Vector3.Up * 0.1f;

            // 速度: 武器系数 throw_speed × config 的投掷速度区间中值。
            // 蓄力越久扔得越远 (cook 比例映射到 min..max)。
            float weaponScale = d.ThrowSpeed > 0f ? d.ThrowSpeed : 1f;
            float charge = _cookMax > 0f ? System.Math.Clamp(_cookTime / _cookMax, 0f, 1f) : 0.5f;
            float speed = Mathf.Lerp(ThrowSpeedMin, ThrowSpeedMax, charge) * weaponScale;

            // 把所有配置一次性交给投掷物 (引信/物理/伤害都从数据表+config 来)
            proj.Configure(d, OwnerUnitId, OwnerTeam,
                           fuse: d.Fuse,
                           cookMax: _cookMax,
                           throwSpeedMin: ThrowSpeedMin,
                           throwSpeedMax: ThrowSpeedMax,
                           throwUpAngle: ThrowUpAngle,
                           gravityScale: ThrowableGravityScale,
                           bounceDamping: ThrowableBounceDamping,
                           friction: ThrowableFriction,
                           radiusDamage: ThrowableRadiusDamage,
                           mass: ThrowableMass);

            proj.Throw(dir, speed);

            // 烹饪时间会缩短实际引信 (捏得越久, 落地后爆得越早)
            if (_cookTime > 0f)
                proj.ReduceFuse(System.MathF.Max(0.25f, _cookTime));

            _cooking = false;
            _cookTime = 0f;

            Fired?.Invoke(this, default);
        }

        // ================================================================== 换弹

        public bool TryReload()
        {
            var d = Def;
            if (d == null || !d.IsGun) return false;
            if (State == WeaponState.Reloading || State == WeaponState.Deploying) return false;
            if (MagAmmo >= d.Mag || ReserveAmmo <= 0) return false;

            _reloadTactical = MagAmmo > 0;
            float dur = _reloadTactical ? d.ReloadTactical : d.ReloadEmpty;
            State = WeaponState.Reloading;
            _reloadEndTime = (float)Time.GetTicksMsec() / 1000f + dur;
            Recoil.Reset();
            ReloadChanged?.Invoke(this, true);
            return true;
        }

        private void FinishReload()
        {
            var d = Def;
            if (d == null) { State = WeaponState.Idle; return; }

            int need = d.Mag - MagAmmo;
            int take = System.Math.Min(need, ReserveAmmo);   // int 运算用 Math.Min
            MagAmmo += take;
            ReserveAmmo -= take;

            State = WeaponState.Idle;
            ReloadChanged?.Invoke(this, false);
        }

        /// <summary>打断换弹 (切枪/死亡)。</summary>
        public void CancelReload()
        {
            if (State != WeaponState.Reloading) return;
            State = WeaponState.Idle;
            ReloadChanged?.Invoke(this, false);
        }

        // ================================================================== 散布 / 后坐力

        private void UpdateSpread(float dt, WeaponDef d)
        {
            // 移动惩罚: 速度越快散布越大, 蹲下/静步反而更准
            float moveFactor = 1f;
            if (Body != null)
            {
                moveFactor = 1f + Body.Speed01 * (d.SpreadMove - 1f) * d.MovePenalty;
                if (Body.IsCrouching) moveFactor *= 0.7f;
                if (Body.IsWalking) moveFactor *= 0.85f;
                if (Body.IsAirborne) moveFactor *= 1.6f;
            }

            // ADS 收散布
            float adsFactor = 1f;
            if (Cam != null) adsFactor = Mathf.Lerp(1f, AdsSpreadScale, Cam.Ads01);

            float target = d.SpreadBase * moveFactor * adsFactor;

            // 向目标值收敛: spread_recovery 是"每秒恢复的度数", 直接乘 dt 就是本帧步长。
            // 之前误写成 recovery*dt*10 会让恢复快 10 倍, 连发散布根本涨不起来。
            float recovery = d.SpreadRecovery * dt;
            CurrentSpreadDeg = Mathf.MoveToward(CurrentSpreadDeg, target, recovery);
            CurrentSpreadDeg = System.Math.Clamp(CurrentSpreadDeg, d.SpreadBase * 0.5f, d.SpreadMax);

            if (Cam != null) Cam.CurrentSpreadDeg = CurrentSpreadDeg;
        }

        /// <summary>开镜时的散布折扣 (数据表无此字段, 见报告"假设")。</summary>
        public const float AdsSpreadScale = 0.45f;

        private void AddSpreadPerShot(WeaponDef d)
        {
            CurrentSpreadDeg = System.MathF.Min(d.SpreadMax, CurrentSpreadDeg + d.SpreadAddPerShot);
        }

        private void UpdateRecoil(float dt)
        {
            if (!_triggerHeld) Recoil.OnRelease();
            Recoil.Update(dt);
        }

        // ================================================================== 表现

        private void BuildViewModel()
        {
            var d = Def;
            string cls = d != null ? d.ClassId : "";
            _viewModel = ViewModelFactory.Build(cls);
            _viewModel.Name = "ViewModel";
            AddChild(_viewModel);

            // 枪口闪光: 一个小的自发光盒, 平时隐藏。
            // 位置放在枪管末端 (ViewModelFactory.MuzzleLocal) —— 原来留在根节点 (机匣/
            // 握把处), 视图模型挂上相机之后闪光会从枪身中间冒出来。
            _muzzleFlash = new MeshInstance3D
            {
                Name = "MuzzleFlash",
                Mesh = new BoxMesh { Size = new Vector3(0.06f, 0.06f, 0.12f) },
                Position = ViewModelFactory.MuzzleLocal(cls),
                Visible = false,
            };
            _muzzleFlash.MaterialOverride = new StandardMaterial3D
            {
                AlbedoColor = new Color(1f, 0.85f, 0.5f),
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            };
            _viewModel.AddChild(_muzzleFlash);
        }

        private void RebuildViewModel()
        {
            var old = _viewModel;
            _viewModel = null;
            if (old != null) old.QueueFree();

            BuildViewModel();
            if (Cam != null) Cam.ViewModel = _viewModel;
        }

        private void SpawnMuzzleFlash(WeaponDef d)
        {
            if (_muzzleFlash == null) return;
            float scale = d.MuzzleFlashScale;
            _muzzleFlash.Scale = new Vector3(scale, scale, scale);
            _muzzleFlash.Visible = true;
            _muzzleFlashTime = 0.045f;
        }

        private void UpdateMuzzleFlash(float dt)
        {
            if (_muzzleFlash == null || !_muzzleFlash.Visible) return;
            _muzzleFlashTime -= dt;
            if (_muzzleFlashTime <= 0f) _muzzleFlash.Visible = false;
        }

        private void SpawnTracer(Vector3 origin, HitResult hit)
        {
            // 曳光弹: 一条细长的自发光盒子, 从枪口拉到命中点, 极短时间后消失。
            // 用 CreateTimer 而不是每帧遍历列表: 曳光弹存活期只有几帧, 定时器开销更低。
            Vector3 dir = hit.WorldPos - origin;
            float len = dir.Length();
            if (len < 0.1f) return;
            dir /= len;

            Vector3 end = hit.Hit ? hit.WorldPos : origin + dir * 60f;
            Vector3 mid = (origin + end) * 0.5f;

            var tracer = new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = new Vector3(0.015f, 0.015f, len) },
                MaterialOverride = new StandardMaterial3D
                {
                    AlbedoColor = new Color(1f, 0.9f, 0.6f),
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                    Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                    AlphaScissorThreshold = 0.1f,
                },
            };

            var tree = GetTree();
            if (tree == null || tree.CurrentScene == null) return;
            tree.CurrentScene.AddChild(tracer);
            tracer.GlobalPosition = mid;
            tracer.LookAt(end, Vector3.Up);

            tree.CreateTimer(0.05).Timeout += () =>
            {
                if (GodotObject.IsInstanceValid(tracer)) tracer.QueueFree();
            };
        }

        /// <summary>
        /// 当前武器状态对应的视图模型动作偏移 (换弹下沉 / 切枪抬起 / 挥刀 / 拉栓)。
        /// 由 <see cref="Player.PlayerCamera"/> 叠加到腰射/开镜基准位上。
        /// </summary>
        private Vector3 _vmMotion;

        private void UpdateViewModelMotion(float dt, WeaponDef d)
        {
            // 【不再直接写 vm.Position】
            // 原来这里 `vm.Position = vm.Position.MoveToward(target, 6f * dt)` 与
            // PlayerCamera.UpdateViewModel 写的是同一个 Position —— 两个写者每帧互相
            // 覆盖: 武器侧把枪拖回 (0,0,0) 附近的小偏移, 相机侧又把它放回腰射基准位。
            // 现在武器侧只产出"状态动作偏移", 交给相机统一叠加 (Cam.ViewModelExtra)。
            var cam = Cam;
            var vm = _viewModel;
            if (vm == null || cam == null || cam.ViewModel != vm)
            {
                _vmMotion = Vector3.Zero;
                return;
            }

            // 换弹/切枪/近战时给视图模型一个明显的动作, 让状态"看得见"
            float now = (float)Time.GetTicksMsec() / 1000f;
            Vector3 target = Vector3.Zero;

            switch (State)
            {
                case WeaponState.Reloading:
                    float prog = ReloadProgress(now);
                    target = new Vector3(0f, -0.12f * Mathf.Sin(prog * Mathf.Pi), 0.05f);
                    break;
                case WeaponState.Deploying:
                    target = new Vector3(0f, -0.25f, 0.15f);
                    break;
                case WeaponState.MeleeSwing:
                    float mp = MeleeProgress(now);
                    target = new Vector3(Mathf.Sin(mp * Mathf.Pi) * 0.25f, 0.05f, -0.2f * mp);
                    break;
                case WeaponState.BoltCycle:
                    float bp = BoltProgress(now);
                    target = new Vector3(0.04f * bp, 0f, 0.06f * bp);
                    break;
            }

            _vmMotion = _vmMotion.MoveToward(target, 6f * dt);
            cam.ViewModelExtra = _vmMotion;
        }

        private float ReloadProgress(float now)
        {
            if (State != WeaponState.Reloading) return 0f;
            float dur = _reloadTactical ? (Def != null ? Def.ReloadTactical : 1f) : (Def != null ? Def.ReloadEmpty : 1f);
            float elapsed = _reloadEndTime - now;
            return dur > 0f ? 1f - System.Math.Clamp(elapsed / dur, 0f, 1f) : 1f;
        }

        private float MeleeProgress(float now)
        {
            if (Def == null || State != WeaponState.MeleeSwing) return 0f;
            float elapsed = _meleeEndTime - now;
            return Def.SwingTime > 0f ? 1f - System.Math.Clamp(elapsed / Def.SwingTime, 0f, 1f) : 1f;
        }

        private float BoltProgress(float now)
        {
            if (Def == null || State != WeaponState.BoltCycle) return 0f;
            float elapsed = _boltEndTime - now;
            return Def.BoltTime > 0f ? 1f - System.Math.Clamp(elapsed / Def.BoltTime, 0f, 1f) : 1f;
        }

        // ================================================================== 外部接口

        /// <summary>给 HUD 用: 当前武器是否还有备弹。</summary>
        public bool HasReserveAmmo => ReserveAmmo > 0;

        /// <summary>给 HUD 用: 剩余投掷物数量。</summary>
        public int ThrowableCount => _throwCount;

        /// <summary>
        /// 重置 (复活时调用)。清状态机/后坐/扳机, 并把弹药补满。
        /// <para>补弹必须在这里做: 本地玩家走 <c>PlayerController.Respawn → ResetForRespawn</c>,
        /// 机器人走 <c>MatchMode.RespawnUnit → ResetForRespawn</c> —— 两条复活路径都汇到这里。
        /// 以前这里不调 <see cref="RefillAmmo"/>、调用方也没调, 结果是复活后弹药仍是 0,
        /// KVR-9 的 30+120=150 发打完整局永久空枪 (§CJ)。</para>
        /// </summary>
        public void ResetForRespawn()
        {
            CancelReload();
            State = WeaponState.Idle;
            Recoil.Reset();
            CurrentSpreadDeg = Def != null ? Def.SpreadBase : 0f;
            _triggerHeld = false;
            _triggerHeldPrev = false;
            _cooking = false;
            _cookTime = 0f;
            _nextFireTime = 0f;
            RefillAmmo();
        }
    }
}