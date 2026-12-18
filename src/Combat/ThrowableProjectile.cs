using Godot;
using IronFlow.Core;

namespace IronFlow.Combat
{
    /// <summary>
    /// 投掷物: 手雷 (frag) / 烟雾弹 (smoke)。
    /// 物理层 5 (throwable), 碰撞掩码 = 世界(1) | 命中盒(4), 避免和玩家胶囊互相弹开。
    ///
    /// 为什么用 RigidBody3D 而不是手动积分: 手雷的弹跳轨迹是"手感"的核心,
    /// 刚体 + 合适的 bounce/friction 比手写弹射公式自然得多, 且与地图几何天然一致。
    /// 引信计时放在 _PhysicsProcess 而不是 Timer, 保证和物理步进同相位、暂停时一起停。
    /// </summary>
    public partial class ThrowableProjectile : RigidBody3D
    {
        // ---- 配置缓存 (由 WeaponInstance 在生成时注入, 全部来自 data/weapons.yaml) ----
        [Export] public WeaponDef? Def { get; set; }

        [Export] public int OwnerUnitId { get; set; } = -1;
        [Export] public Team OwnerTeam { get; set; } = Team.None;

        /// <summary>剩余引信时间 (秒)。</summary>
        public float FuseRemaining { get; private set; }

        /// <summary>已烹饪时长 (按住投掷键不放累计的时间)。</summary>
        public float CookedTime { get; private set; }

        public bool HasExploded { get; private set; }
        public bool IsSmoke => Def != null && Def.ClassId == "smoke";

        /// <summary>爆炸/成烟事件, 给模式/音效/AI 感知用。</summary>
        public event System.Action<ThrowableProjectile>? Exploded;

        private float _fuse;
        private bool _primed;
        private float _restTimer;

        public override void _Ready()
        {
            // 投掷物只和世界 + 命中盒碰撞
            CollisionLayer = Ballistics.LayerThrowable;
            CollisionMask = (uint)Ballistics.MaskThrowable;
            AddToGroup(Ballistics.GroupThrowable);

            // 弹跳/摩擦由 WeaponInstance.Configure 用 config 值覆盖; 这里的初值只是兜底
            PhysicsMaterialOverride = new PhysicsMaterial
            {
                Bounce = 0.4f,
                Friction = 0.8f,
                Absorbent = false,
                Rough = false,
            };

            Mass = 0.25f;
            ContactMonitor = true;
            GravityScale = 1.0f;
        }

        /// <summary>
        /// 应用 config_global.yaml 的 throwable 段 + 武器表数值。
        /// 由 WeaponInstance 在生成节点之后立刻调用。
        /// </summary>
        public void Configure(WeaponDef def, int ownerUnitId, Team ownerTeam,
                              float fuse, float cookMax,
                              float throwSpeedMin, float throwSpeedMax, float throwUpAngle,
                              float gravityScale, float bounceDamping, float friction,
                              float radiusDamage, float mass)
        {
            Def = def;
            OwnerUnitId = ownerUnitId;
            OwnerTeam = ownerTeam;

            // 引信: 武器表优先, 表里没填则用 config 的通用引信
            _fuse = def != null && def.Fuse > 0f ? def.Fuse : fuse;
            FuseRemaining = _fuse;
            CookedTime = 0f;

            GravityScale = gravityScale;
            Mass = System.MathF.Max(0.01f, mass);

            if (PhysicsMaterialOverride != null)
            {
                PhysicsMaterialOverride.Bounce = bounceDamping;
                PhysicsMaterialOverride.Friction = friction;
            }

            _ = cookMax;        // 烹饪上限由 WeaponInstance 控制蓄力时长, 这里不重复限制
            _ = throwSpeedMin;
            _ = throwSpeedMax;
            _ = throwUpAngle;
            _ = radiusDamage;
        }

        /// <summary>投掷: 施加初速度。direction 为单位向量, speed 由 WeaponInstance 按蓄力算好。</summary>
        public void Throw(Vector3 direction, float speed)
        {
            Vector3 dir = direction.LengthSquared() > 1e-6f ? direction.Normalized() : new Vector3(1f, 0f, 0f);
            LinearVelocity = dir * speed;
            // 随机自旋让落地翻滚更自然
            // GD.RandRange 返回 double, Vector3 构造要 float -> 显式转换。
            // (用 float 字面量传参时重载会选 Double 版本, 所以这里必须转。)
            AngularVelocity = new Vector3((float)GD.RandRange(-6.0, 6.0), (float)GD.RandRange(-6.0, 6.0), (float)GD.RandRange(-6.0, 6.0));
            _primed = true;
        }

        /// <summary>按住投掷键时累计烹饪时间 (Cook 越久, 落地后爆炸越早)。</summary>
        public void Cook(float delta, float cookMax)
        {
            CookedTime = System.MathF.Min(cookMax, CookedTime + delta);
        }

        /// <summary>
        /// 捏雷缩短引信: 捏得越久, 出手后剩余引信越短。
        /// 由 WeaponInstance 在扔出前调用 (而不是在这里自己计时),
        /// 因为"什么时候松手"是控制器的职责。
        /// </summary>
        public void ReduceFuse(float cookedSeconds)
        {
            FuseRemaining = System.MathF.Max(0.25f, FuseRemaining - System.MathF.Max(0f, cookedSeconds));
        }

        public override void _PhysicsProcess(double delta)
        {
            base._PhysicsProcess(delta);
            if (HasExploded) return;

            // 还没扔出去 (在手里): 引信不计时
            if (!_primed) return;

            float dt = (float)delta;
            FuseRemaining -= dt;

            // 卡住判定: 贴地且速度接近零超过一小段时间 → 提前引爆。
            // 没有这条, 手雷滚进墙角后会一直等到引信走完, 玩家会觉得"这雷哑了"。
            bool nearlyStill = LinearVelocity.LengthSquared() < 0.35f;
            if (nearlyStill && IsOnGround())
            {
                _restTimer += dt;
                if (_restTimer > 0.35f)
                {
                    Detonate();
                    return;
                }
            }
            else
            {
                _restTimer = 0f;
            }

            if (FuseRemaining <= 0f) Detonate();
        }

        /// <summary>
        /// 是否贴地: 用向下短射线判断, 而不是依赖接触计数
        /// (接触计数在滚动时也会大于 0, 会把"正在滚"误判成"卡住")。
        /// </summary>
        private bool IsOnGround()
        {
            var space = GetWorld3D()?.DirectSpaceState;
            if (space == null) return false;

            var rp = new PhysicsRayQueryParameters3D
            {
                From = GlobalPosition,
                To = GlobalPosition + Vector3.Down * (GroundProbeDistance + 0.05f),
                CollisionMask = (uint)Ballistics.MaskThrowable,
                CollideWithBodies = true,
                CollideWithAreas = false,
                Exclude = new Godot.Collections.Array<Rid> { GetRid() },
            };

            var res = space.IntersectRay(rp);
            return res != null && res.ContainsKey("collider");
        }

        /// <summary>贴地探测距离 (略大于胶囊半径, 够判断"是不是在地上")。</summary>
        private const float GroundProbeDistance = 0.12f;

        private void Detonate()
        {
            if (HasExploded) return;
            HasExploded = true;

            var def = Def;
            Vector3 pos = GlobalPosition;

            Exploded?.Invoke(this);

            // 【手雷爆炸必须发总线事件, 否则**完全无声** (§BM)】
            //
            // 原来只发了 C# 事件 `Exploded` (节点级), 而它**全仓库零订阅方** ——
            // 注释写着"给模式/音效/AI 感知用", 但音效侧从来没接。
            //
            // 对比 C4: `Demolition.cs:1162` 会 Publish `BombExplodedEvent`,
            // 而 `AudioBus` 订阅了它 (`OnBombExploded` 播 Explosion + DebrisTail)。
            // 于是同一个游戏里: **C4 爆炸有声, 手雷爆炸一片死寂**。
            //
            // 复用 BombExplodedEvent 是安全的: 那个处理函数只用 `Position`,
            // `SiteId` / `KilledCount` 它压根不读 —— 所以手雷传空 SiteId 不影响。
            var session = Game.GameSession.Instance;
            if (session != null)
            {
                session.Bus.Publish(new Game.BombExplodedEvent
                {
                    SiteId = "",              // 手雷没有包点概念; 音频侧不读这个字段
                    Position = pos,
                    KilledCount = 0,
                });
            }

            if (def != null && def.ClassId == "smoke")
                SpawnSmoke(pos, def);
            else
                ApplyRadialDamage(pos, def);

            QueueFree();
        }

        // ------------------------------------------------------------------ 效果

        private void ApplyRadialDamage(Vector3 center, WeaponDef? def)
        {
            if (def == null) return;

            float radius = def.Radius > 0f ? def.Radius : 3.6f;
            float dmgMax = System.MathF.Max(0f, def.DamageMax);
            float dmgMin = System.MathF.Max(0f, def.DamageMin);

            // 遍历 "units" 组里所有单位, 按距离做线性衰减 (dmgMax 在爆心, dmgMin 在边缘)
            var tree = GetTree();
            if (tree == null) return;

            foreach (Node n in tree.GetNodesInGroup(Ballistics.GroupUnits))
            {
                if (n is not UnitBody ub) continue;
                if (ub.State != UnitState.Alive) continue;
                if (ub.UnitId == OwnerUnitId) continue;   // 不伤自己

                float dist = ub.CenterPosition.DistanceTo(center);
                if (dist > radius) continue;

                float t = radius > 0f ? dist / radius : 1f;
                float dmg = Mathf.Lerp(dmgMax, dmgMin, System.Math.Clamp(t, 0f, 1f));

                // 队友伤害惩罚 (penalty_teammate = 保留比例)
                if (TeamUtil.Same(OwnerTeam, ub.Team)) dmg *= def.PenaltyTeammate;

                if (dmg <= 0f) continue;

                var req = new DamageRequest
                {
                    AttackerUnitId = OwnerUnitId,
                    AttackerTeam = OwnerTeam,
                    WeaponId = def.Id,
                    BaseDamage = dmg,
                    Headshot = false,
                    Distance = dist,
                    SourcePosition = center,
                    IsExplosion = true,
                    ExplosionRadius = radius,
                    Backstab = false,
                };

                var pipeline = DamagePipeline.Current;
                if (pipeline != null) pipeline.Apply(in req, ub);
                else ub.ApplyDamage(dmg, false, OwnerUnitId, center);
            }
        }

        private void SpawnSmoke(Vector3 center, WeaponDef def)
        {
            float radius = def.Radius > 0f ? def.Radius : 4.2f;
            float grow = def.SmokeGrowTime > 0f ? def.SmokeGrowTime : 1.6f;
            float duration = def.SmokeDuration > 0f ? def.SmokeDuration : 17f;
            float fade = def.SmokeFadeTime > 0f ? def.SmokeFadeTime : 2.6f;

            // SmokeVolume 由任务 A 提供 (契约: IronFlow.World.SmokeVolume.Spawn)。
            // 这里用反射调用, 保证本模块在对方尚未落地时也能编译并安全降级运行。
            var asm = typeof(ThrowableProjectile).Assembly;
            var t = asm.GetType("IronFlow.World.SmokeVolume");
            if (t == null)
            {
                GD.Print($"[Combat] SmokeVolume 类型不存在, 烟雾弹 {def.Id} 暂无视觉效果 (调用点已按契约预留)");
                return;
            }

            var spawn = t.GetMethod("Spawn", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            if (spawn == null)
            {
                GD.Print("[Combat] 未找到 SmokeVolume.Spawn, 跳过烟雾生成");
                return;
            }

            try
            {
                Node? parent = GetTree()?.CurrentScene;
                object? vol = spawn.Invoke(null, new object?[] { parent, center, radius, grow, duration, fade });
                if (vol == null) GD.Print("[Combat] SmokeVolume.Spawn 返回 null, 烟雾未生成");
            }
            catch (System.Exception e)
            {
                GD.Print($"[Combat] 生成烟雾失败: {e.Message}");
            }
        }
    }
}