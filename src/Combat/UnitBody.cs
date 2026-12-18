using Godot;
using IronFlow.Core;
using System;

namespace IronFlow.Combat
{
    /// <summary>命中部位。由命中盒节点名归一化得到。</summary>
    public enum HitBone : byte
    {
        Body = 0,
        Head = 1,
        Limb = 2,
        Armor = 3,
        World = 4,
        Prop = 5,
    }

    /// <summary>
    /// 一次射线命中的完整结果。
    /// <see cref="RawDamage"/> 已含距离衰减与穿透衰减, **不含**爆头/护甲 ——
    /// 那两步属于 <see cref="DamagePipeline"/> 的职责, 这样职责边界清晰。
    /// </summary>
    /// <summary>
    /// 注意: 这里刻意**不用** `readonly struct` —— 调用方 (WeaponInstance / 投掷物 / 机器人)
    /// 全部用对象初始化器语法 `new HitResult { ... }` 构造, 那要求字段可写。
    /// </summary>
    public struct HitResult
    {
        public bool Hit;
        public HitBone Bone;
        public float Distance;
        public Vector3 WorldPos;
        public Vector3 WorldNormal;
        public int TargetUnitId;
        public Node3D? TargetNode;
        public float RawDamage;
        public bool Penetrated;
        public int PenetrationCount;
    }

    /// <summary>
    /// 一次伤害申请的完整上下文 —— 玩家与机器人共用同一条结算路径,
    /// 保证"我对机器人造成的伤害"与"机器人对我造成的伤害"数值规则完全一致。
    /// </summary>
    public struct DamageRequest
    {
        public int AttackerUnitId;
        public Team AttackerTeam;
        public string WeaponId;
        public float BaseDamage;
        public bool Headshot;
        public float Distance;
        public Vector3 SourcePosition;
        public bool IsExplosion;
        public float ExplosionRadius;
        public bool Backstab;
    }

    /// <summary>
    /// 伤害结算管线。挂在 <c>GameSession</c> 下, 单例访问。
    /// 负责: 爆头倍率 -> 护甲吸收 -> 扣血 -> 事件广播 -> 死亡处理。
    /// </summary>
    public partial class DamagePipeline : Node
    {
        public static DamagePipeline? Current { get; private set; }

        /// <summary>护甲吸收效率: 被护甲吸收的部分只有这个比例真正减免伤害。</summary>
        [Export] public float ArmorAbsorbRatio = 0.6f;

        /// <summary>单次命中护甲最多吸收伤害的比例 (config: armor_cap_per_hit)。</summary>
        [Export] public float ArmorCapPerHit = 0.5f;

        public override void _EnterTree()
        {
            base._EnterTree();
            Current = this;
        }

        public override void _ExitTree()
        {
            base._ExitTree();
            if (Current == this) Current = null;
        }

        /// <summary>申请一次伤害。返回实际扣除的生命值。</summary>
        public float Apply(in DamageRequest req, UnitBody victim)
        {
            if (victim == null || victim.State != UnitState.Alive) return 0f;

            float dmg = req.BaseDamage;
            if (req.Headshot) dmg *= HeadshotMultOf(req.WeaponId);
            if (req.Backstab) dmg *= BackstabMultOf(req.WeaponId);

            // 护甲吸收: 先按"放大后的伤害"算上限, 再按比例减免。
            if (victim.Armor > 0f)
            {
                float cap = dmg * ArmorCapPerHit;
                float absorbed = MathF.Min(victim.Armor, cap);
                victim.SetArmor(victim.Armor - absorbed);
                dmg -= absorbed * ArmorAbsorbRatio;
            }

            victim.ApplyDamage(dmg, req.Headshot, req.AttackerUnitId, req.SourcePosition);
            return dmg;
        }

        private static float HeadshotMultOf(string weaponId)
        {
            var wt = Game.GameConfig.Current?.Weapons;
            var w = wt?.Get(weaponId);
            return w != null ? w.HeadshotMult : 3.0f;
        }

        /// <summary>
        /// 背刺倍率 (config: weapons.&lt;id&gt;.backstab_mult)。
        ///
        /// <para><b>为什么必须查表, 不能写死一个魔数 (§BX)</b>:
        /// 原来这里写的是 <c>dmg *= 2.2f</c>, 而 <see cref="WeaponDef.BackstabMult"/>
        /// 早就声明并从 weapons.yaml 读进来了 —— 读了, 但**没有任何人读那个字段**。
        /// 这是本项目最常见的缺陷形态第三次出现 (前面有 deploy_time / hit_flinch /
        /// health_regen_delay / SetMagSize): 配置链每一环看起来都对, 只有最后一环断了。</para>
        ///
        /// <para>数值影响 (两把近战都在背刺时踩坑):</para>
        /// <list type="bullet">
        /// <item>BR-3 断齿: 配 2.4, 实走 2.2 → 背刺伤害 139.2 变 127.6 (<b>被低估 9%</b>)</item>
        /// <item>KG-8 撬棍: 配 2.0, 实走 2.2 → 背刺伤害 144.0 变 158.4 (<b>被高估 10%</b>)</item>
        /// </list>
        /// 两把枪的偏差方向还相反, 所以"感觉不对"是查不出来的 —— 一把变强一把变弱。
        ///
        /// <para><b>兜底值必须仍是 2.2</b>: 查不到武器时 (武器表没加载 / id 拼错)
        /// 保持原行为, 免得"修一个 bug 顺手改掉另一个"。</para>
        /// </summary>
        private static float BackstabMultOf(string weaponId)
        {
            var wt = Game.GameConfig.Current?.Weapons;
            var w = wt?.Get(weaponId);
            return w != null ? w.BackstabMult : 2.2f;
        }
    }

    /// <summary>
    /// 可被控制器驱动的单位实体。玩家与机器人共用。
    /// 本文件是**契约文件**: 其它模块按此接口读写单位状态, 不要破坏已有公开成员。
    /// </summary>
    public partial class UnitBody : CharacterBody3D
    {
        // ---- 身份 ----
        [Export] public int UnitId { get; set; } = -1;
        [Export] public Team Team { get; set; } = Team.None;
        [Export] public string DisplayName { get; set; } = "";
        [Export] public int SlotNumber { get; set; }

        // ---- 生命 ----
        [Export] public float MaxHealth = 100f;
        [Export] public float MaxArmor = 100f;

        public float Health { get; private set; } = 100f;
        public float Armor { get; private set; } = 100f;
        public UnitState State { get; private set; } = UnitState.Alive;

        /// <summary>true = 由本地玩家输入驱动; false = 由 AI 或网络快照驱动。</summary>
        public bool IsLocalController { get; set; }

        /// <summary>该单位在 RuntimeState 中的情报条目 (小地图/大地图的数据源)。</summary>
        public UnitIntel? Intel { get; set; }

        public event Action<UnitIntel>? IntelChanged;

        /// <summary>
        /// 受伤事件。
        /// <para>参数: (伤害值, 是否爆头, **伤害来源世界坐标**, 攻击者 id)。</para>
        /// <para>为什么必须带来源坐标: 受击方向指示器 (DamageIndicator) 要算"从哪打来的",
        /// 受击减速 (ApplyHitFlinch) 也常配合方向做镜头抖动。只有伤害数值是不够的。</para>
        /// <para>保留旧的 (float,bool) 重载签名兼容: 见 <see cref="DamagedLegacy"/>。</para>
        /// </summary>
        public event Action<float, bool, Vector3, int>? Damaged;

        /// <summary>
        /// 死亡事件。
        /// <para>参数: (死亡单位, **击杀者 id**, 是否爆头)。</para>
        /// <para>为什么必须带击杀者: 模式层要靠它算击杀加分。之前 Died 只传受害者,
        /// 导致 TeamDeathmatch.ScoreKill() 虽然实现完整却**没有任何调用方** ——
        /// 杀人不加分, 整局永远打不完。这是"实现了但没接线"的典型断链。</para>
        /// <para>击杀者 id 为 -1 表示环境死亡/自杀, 不计分。</para>
        /// </summary>
        public event Action<UnitBody, int, bool>? Died;

        // ---- 移动状态 (给脚步声/散布/雷达速度提示用) ----
        public float Speed01 { get; private set; }
        public bool IsCrouching { get; private set; }
        public bool IsWalking { get; private set; }
        public bool IsAirborne => !IsOnFloor();
        public float MoveYawRad { get; private set; }

        /// <summary>
        /// 身体朝向 (弧度)。由 <see cref="ReportMotion"/> 每帧写入。
        ///
        /// <para><b>为什么不直接读 GlobalRotation.Y</b>: <see cref="SyncIntel"/>
        /// 对**本地玩家也会跑** (每帧调 ReportMotion), 而本地玩家的朝向权威来源是
        /// **相机** (PlayerController.SyncIntel 写 intel.Yaw)。无条件写会两边抢
        /// 同一个字段 —— 玩家甩枪时两者差一帧且不相等, 谁后跑谁赢,
        /// 结果是"身体朝向覆盖镜头朝向", 雷达视角锥与准星脱节。</para>
        ///
        /// <para>所以这里中转一份, 由 SyncIntel 判断"该不该写"。
        /// 机器人的朝向来源才是身体 (BotBrain 写 GlobalRotation),
        /// 它没有 PlayerController, 所以没人替它写 intel.Yaw ——
        /// 于是 Intel.Yaw 只在 Respawn 那一刻被设过一次, 整局不变,
        /// 雷达上的朝向箭头是死的 (§BG 遗留项)。</para>
        /// </summary>
        public float BodyYawRad { get; private set; }

        protected virtual void Awake()
        {
            Health = MaxHealth;
            Armor = MaxArmor;
        }

        public virtual void SetHealth(float v)
        {
            Health = Math.Clamp(v, 0f, MaxHealth);
            SyncIntel();
        }

        public virtual void SetArmor(float v)
        {
            Armor = Math.Clamp(v, 0f, MaxArmor);
            SyncIntel();
        }

        // ------------------------------------------------------------------
        //  出生保护 (spawn protection)
        //
        //  为什么需要: 固定复活点的图里, 防守方蹲在复活口是常见打法。
        //  没有短暂无敌的话, 玩家一复活就被秒, 连续死亡几次就直接想退游戏了 ——
        //  这对"快节奏对抗"的体验是硬伤。
        //
        //  设计取舍: 无敌时间要给得**短** (默认 1.5s), 且**主动开火即解除**。
        //  否则会变成"复活后站着让人打也死不了"的赖皮机制。
        // ------------------------------------------------------------------
        //  越界 / 掉图保护
        // ------------------------------------------------------------------

        /// <summary>
        /// 地图边界 (俯视 x0,y0,x1,y1)。由装配层注入。
        /// null = 不检查 (例如 headless 冒烟测试里没有地图)。
        /// </summary>
        public Godot.Rect2? WorldBounds { get; set; }

        /// <summary>掉到这个世界高度以下就判定为"掉出地图"。</summary>
        [Export] public float VoidY = -20f;

        /// <summary>单位掉出地图的次数 (调试用)。</summary>
        public int VoidFalls { get; private set; }

        /// <summary>
        /// 每帧物理步里调: 掉出地图就拉回出生点。
        ///
        /// <para><b>为什么必须有</b>: 项目里之前**没有任何越界保护**。
        /// 对照实验实测到机器人在 3 秒内位移 294.6 米 —— 而地图只有 64×64 米
        /// (对角线约 90 米), 说明它们穿墙/掉出地图后没人管, 一路掉下去。
        /// 玩家同样会: 跳出去、被击退到墙外、踩空, 之后就是无限下落。</para>
        ///
        /// <para>处理方式: 传送回上一个安全位置 (RespawnPoint), 并计一次 VoidFalls。
        /// **不扣分不判死** —— 掉图是引擎/关卡问题, 不该惩罚玩家。</para>
        /// </summary>
        public void CheckOutOfWorld(Vector3? safeSpawn = null)
        {
            if (State != UnitState.Alive) return;

            Vector3 p = GlobalPosition;
            bool outOfWorld = p.Y < VoidY;

            if (!outOfWorld && WorldBounds.HasValue)
            {
                // 俯视边界 → 世界 XZ 平面 (Godot 约定: 俯视 y 对应世界 -z)
                Rect2 b = WorldBounds.Value;
                float wx0 = b.Position.X, wx1 = b.End.X;
                float wz0 = -b.End.Y, wz1 = -b.Position.Y;

                // 留 4 米余量: 边界墙本身有厚度, 贴太近会误判
                const float margin = 4f;
                outOfWorld = p.X < wx0 - margin || p.X > wx1 + margin
                          || p.Z < wz0 - margin || p.Z > wz1 + margin;
            }

            if (!outOfWorld) return;

            VoidFalls++;
            Vector3 target = safeSpawn ?? _lastSafePos;
            if (target == Vector3.Zero) return;

            GlobalPosition = target;
            Velocity = Vector3.Zero;      // 清掉下落速度, 否则拉回来还在往下坠
            if (DebugLogVoid) GD.Print($"[Unit] {UnitId} 掉出地图, 已拉回 {target}");
        }

        /// <summary>是否在调试日志里报告掉图 (默认关, 14 个单位刷屏很难看)。</summary>
        [Export] public bool DebugLogVoid { get; set; }

        /// <summary>最近一次"确认安全"的位置, 掉图时拉回这里。</summary>
        private Vector3 _lastSafePos;

        /// <summary>
        /// 记录安全位置。由移动代码在"踩在地上且没越界"时调用。
        /// </summary>
        public void MarkSafePosition()
        {
            if (State != UnitState.Alive) return;
            if (!IsOnFloor()) return;
            _lastSafePos = GlobalPosition;
        }

        /// <summary>
        /// 显式指定安全位置 (出生点)。由装配层在生成单位时调用 ——
        /// 那时单位还没落地, <see cref="MarkSafePosition"/> 的 IsOnFloor 判据不成立。
        /// </summary>
        public void MarkSafePositionAt(Vector3 pos)
        {
            _lastSafePos = pos;
        }

        /// <summary>出生保护时长 (秒)。0 = 关闭该机制。</summary>
        [Export] public float SpawnProtectionDuration = 1.5f;

        private float _spawnProtectUntil;

        /// <summary>当前是否处于出生保护中。HUD 可以据此显示护盾图标。</summary>
        public bool IsSpawnProtected
        {
            get
            {
                if (SpawnProtectionDuration <= 0f) return false;
                float now = (float)Time.GetTicksMsec() / 1000f;
                return now < _spawnProtectUntil;
            }
        }

        /// <summary>出生保护剩余秒数 (给 HUD 画进度用)。</summary>
        public float SpawnProtectionRemaining
        {
            get
            {
                if (!IsSpawnProtected) return 0f;
                float now = (float)Time.GetTicksMsec() / 1000f;
                return _spawnProtectUntil - now;
            }
        }

        /// <summary>
        /// 进入出生保护。由模式层在 Respawn 时调用。
        /// </summary>
        public void GrantSpawnProtection(float durationOverride = -1f)
        {
            float d = durationOverride >= 0f ? durationOverride : SpawnProtectionDuration;
            if (d <= 0f) return;
            _spawnProtectUntil = (float)Time.GetTicksMsec() / 1000f + d;
        }

        /// <summary>
        /// 主动解除出生保护。**开火必须调用它** —— 否则无敌就变成赖皮机制。
        /// </summary>
        public void ConsumeSpawnProtection()
        {
            _spawnProtectUntil = 0f;
        }

        public virtual void ApplyDamage(float amount, bool headshot, int attackerId, Vector3 fromPos)
        {
            if (State != UnitState.Alive) return;

            // 出生保护期内免伤。注意: 这里只免伤, 不改变任何其它状态。
            if (IsSpawnProtected) return;

            Health = MathF.Max(0f, Health - amount);

            // 把来源位置一起广播 —— 方向指示器与镜头反馈都依赖它。
            Damaged?.Invoke(amount, headshot, fromPos, attackerId);
            SyncIntel();

            if (Health <= 0f)
                Kill(attackerId, headshot);
        }

        protected virtual void Kill(int byUnitId, bool headshot)
        {
            State = UnitState.Dead;

            if (Intel != null)
            {
                Intel.State = UnitState.Dead;
                Intel.Health01 = 0f;
                Intel.DiedAt = (float)Time.GetTicksMsec() / 1000f;
            }

            Died?.Invoke(this, byUnitId, headshot);
        }

        public virtual void Respawn(Vector3 worldPos, float yaw)
        {
            GlobalPosition = worldPos;
            Health = MaxHealth;
            Armor = MaxArmor;
            State = UnitState.Alive;
            Velocity = Vector3.Zero;

            // 复活即进入短暂无敌 (见上方 spawn protection 说明)
            GrantSpawnProtection();

            if (Intel != null)
            {
                Intel.State = UnitState.Alive;
                Intel.Health01 = 1f;
                Intel.Armor01 = 1f;
                Intel.PosX = worldPos.X;
                Intel.PosY = worldPos.Y;
                Intel.PosZ = worldPos.Z;
                Intel.Yaw = yaw;
            }

            SyncIntel();
        }

        /// <summary>由移动代码每帧调用, 同步速度/姿态到 intel。</summary>
        public void ReportMotion(float speed01, float yawRad, bool crouch, bool walk)
        {
            Speed01 = speed01;
            MoveYawRad = yawRad;
            BodyYawRad = yawRad;      // 机器人朝向的真源 (见 BodyYawRad 的说明)
            IsCrouching = crouch;
            IsWalking = walk;
            SyncIntel();
        }

        protected void SyncIntel()
        {
            var i = Intel;
            if (i == null) return;

            Vector3 p = GlobalPosition;
            i.PosX = p.X;
            i.PosY = p.Y;
            i.PosZ = p.Z;
            i.Health01 = MaxHealth > 0f ? Health / MaxHealth : 0f;
            i.Armor01 = MaxArmor > 0f ? Armor / MaxArmor : 0f;
            i.Team = Team;
            i.State = State;

            // 【只给非本地玩家写朝向 (§BG 遗留)】
            //
            // 本地玩家的 intel.Yaw 由 PlayerController.SyncIntel 每帧从**相机**写 ——
            // 那是权威来源。这里再写一次就会和它抢同一个字段 (详见 BodyYawRad)。
            //
            // 判据用 IsLocalController: 它和 Intel.IsLocal 同源
            // (MatchMode 就是拿它写 intel.IsLocal 的), 所以两者一定一致。
            if (!IsLocalController)
                i.Yaw = BodyYawRad;

            IntelChanged?.Invoke(i);
        }

        /// <summary>头部碰撞点 (给命中判定用)。</summary>
        /// <summary>
        /// 头部瞄准点 (给 <c>BotBrain.AimPoint</c> 用)。
        ///
        /// <para><b>必须与头部命中盒的中心一致 (§BV)</b>。
        /// 原来这里是 1.55, 而躯干盒覆盖 0.40..1.60 —— 头部瞄准点
        /// 落在躯干盒**里面**, 于是近距(2~5m)瞄头射击 100% 打在躯干上,
        /// 头部盒被躯干几何遮住, 爆头率恒 0。</para>
        ///
        /// <para>现在抬到 1.62 (与 HeadHitbox 中心一致), 同时把躯干盒上边界
        /// 压到 1.42。**两个必须一起改** —— 只改一个会制造新的错位。</para>
        /// </summary>
        public virtual Vector3 HeadPosition => GlobalPosition + Vector3.Up * 1.62f;

        /// <summary>躯干中心 (给命中判定用)。</summary>
        public virtual Vector3 CenterPosition => GlobalPosition + Vector3.Up * 1.05f;
    }
}