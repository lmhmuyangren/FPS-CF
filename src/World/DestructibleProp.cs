using Godot;
using System.Reflection;
using IronFlow.Combat;
using System;

namespace IronFlow.World
{
    /// <summary>
    /// 可破坏掩体 (木箱 / 油桶)。挂在 <see cref="MapBuilder"/> 生成的 StaticBody3D 位置上,
    /// 承伤到 0 后:
    /// - 木箱: 隐藏网格 + 关闭碰撞 (视觉上"碎掉"), 不产生物理碎片 (原型阶段避免刚体开销);
    /// - 油桶 (explode_on_destroy): 以自身为中心做半径伤害, 走 <see cref="DamagePipeline"/> 统一结算。
    ///
    /// 之所以独立成类而不是给 StaticBody3D 挂脚本: 破坏逻辑要能被命中判定 (HitscanResolver)
    /// 通过元数据 <c>destructible</c> 反查, 集中在一处便于后续接网络同步与事件总线。
    /// </summary>
    public partial class DestructibleProp : StaticBody3D
    {
        /// <summary>当前剩余生命。</summary>
        public float Hp { get; private set; }

        /// <summary>初始生命上限。</summary>
        public float MaxHp { get; private set; } = 100f;

        /// <summary>是否已销毁 (销毁后 TakeDamage 直接返回)。</summary>
        public bool Destroyed { get; private set; }

        /// <summary>销毁时是否爆炸 (油桶)。</summary>
        public bool ExplodesOnDestroy { get; set; }

        /// <summary>爆炸半径 (米)。</summary>
        public float ExplosionRadius = 4.0f;

        /// <summary>爆炸中心最大伤害。</summary>
        public float ExplosionDamage = 90f;

        /// <summary>造成爆炸伤害的"虚拟攻击者" id (-1 = 环境)。</summary>
        public int ExplosionAttackerId = -1;

        /// <summary>爆炸伤害所属队伍 (用于队友伤害判定); None = 不区分。</summary>
        public Core.Team ExplosionTeam = Core.Team.None;

        /// <summary>被销毁时触发 (给事件总线/计分用)。</summary>
        public event Action<DestructibleProp>? Destroyed_event;

        private MeshInstance3D? _mesh;

        /// <summary>
        /// 由 <see cref="MapBuilder"/> 调用完成装配。必须在 AddChild 之后、入树之前配置。
        /// </summary>
        /// <param name="hp">初始生命 (来自材质表)。</param>
        /// <param name="explode">销毁时是否爆炸。</param>
        /// <param name="mesh">要隐藏/显示的网格实例 (可为 null)。</param>
        public void Configure(float hp, bool explode, MeshInstance3D? mesh)
        {
            MaxHp = hp > 0f ? hp : 100f;
            Hp = MaxHp;
            ExplodesOnDestroy = explode;
            _mesh = mesh;
            Destroyed = false;
        }

        /// <summary>
        /// 造成伤害。amount&lt;=0 忽略; 降到 0 以下触发销毁逻辑。重复调用安全 (已销毁则空操作)。
        /// </summary>
        public void TakeDamage(float amount)
        {
            if (Destroyed || amount <= 0f) return;
            Hp -= amount;
            if (Hp <= 0f)
            {
                Hp = 0f;
                Die();
            }
        }

        /// <summary>立即销毁 (无视剩余生命)。用于脚本/炸弹连锁。</summary>
        public void ForceDestroy()
        {
            if (Destroyed) return;
            Hp = 0f;
            Die();
        }

        private void Die()
        {
            if (Destroyed) return;
            Destroyed = true;

            // 视觉: 隐藏网格。物理: 关闭所有碰撞形状, 让子弹/角色穿过去。
            if (_mesh != null && GodotObject.IsInstanceValid(_mesh)) _mesh.Visible = false;
            SetDeflectCollision(false);

            GD.Print($"[World] 掩体 destroyed: {Name} (hp={MaxHp:F0}, explode={ExplodesOnDestroy})");

            if (ExplodesOnDestroy) Explode();

            Destroyed_event?.Invoke(this);
        }

        /// <summary>切换碰撞开关 (关闭 = 不再阻挡子弹与角色)。</summary>
        private void SetDeflectCollision(bool enabled)
        {
            // CollisionShape3D 子节点统一开关; 不用 RemoveChild 是为了保留节点便于调试可视化。
            foreach (Node child in GetChildren())
            {
                if (child is CollisionShape3D cs) cs.Disabled = !enabled;
            }
        }

        /// <summary>
        /// 爆炸: 对半径内所有 "units" 组单位做径向伤害。
        ///
        /// 为什么用反射构造 <see cref="DamageRequest"/>: 该结构体的字段全是 <c>readonly</c> 且**没有公开构造函数**,
        /// 因此外部代码既不能 <c>new DamageRequest { ... }</c> (CS0191) 也没有构造函数可调。
        /// 契约文件 <c>src/Combat/UnitBody.cs</c> 不归本任务所有, 不能改它, 所以这里用反射填字段 ——
        /// 只在油桶真正炸开的那一刻执行一次, 不在每帧热路径上。
        ///
        /// DamagePipeline.Current 为 null (或反射失败) 时退化为直接 <c>ApplyDamage</c>, 保证永远不抛异常。
        /// </summary>
        private void Explode()
        {
            SceneTree? tree = GetTree();
            if (tree == null) return;

            Vector3 center = GlobalPosition;
            // GetNodesInGroup 返回泛型 Array<Node>; 这里按下面的遍历方式取成非泛型 Array,
            // 以便沿用 Variant 语义逐项判定 (泛型→非泛型只有显式转换)。
            Godot.Collections.Array? nodes = (Godot.Collections.Array?)tree.GetNodesInGroup("units");
            if (nodes == null || nodes.Count == 0) return;

            DamagePipeline? pipeline = DamagePipeline.Current;

            for (int i = 0; i < nodes.Count; i++)
            {
                if (nodes[i].VariantType != Variant.Type.Object) continue;
                var obj = nodes[i].AsGodotObject();
                if (obj is not UnitBody ub) continue;
                if (ub.State != Core.UnitState.Alive) continue;

                float dist = center.DistanceTo(ub.CenterPosition);
                if (dist > ExplosionRadius) continue;

                // 线性衰减: 贴脸满伤, 边缘保留 25%, 避免"擦边即秒杀"。
                float t = 1f - System.Math.Clamp(dist / System.MathF.Max(ExplosionRadius, 0.01f), 0f, 1f);
                float dmg = ExplosionDamage * (0.25f + 0.75f * t);
                if (dmg <= 0f) continue;

                if (pipeline != null &&
                    TryApplyExplosion(pipeline, ub, center, dist, dmg,
                        ExplosionAttackerId, ExplosionTeam, ExplosionRadius)) continue;

                // 兜底路径: 管线不可用时直接扣血, 烟雾弹/油桶的威胁不会因为管线未初始化而消失。
                ub.ApplyDamage(dmg, false, ExplosionAttackerId, center);
            }
        }

        /// <summary>
        /// 通过 <see cref="DamagePipeline"/> 结算一次爆炸伤害。返回 false 表示构造请求失败,
        /// 调用方应走直接扣血的兜底路径。
        /// </summary>
        private bool TryApplyExplosion(DamagePipeline pipeline, UnitBody victim,
            Vector3 center, float dist, float dmg, int attackerId, Core.Team team, float radius)
        {
            try
            {
                DamageRequest req = BuildExplosionRequest(center, dist, dmg, attackerId, team, radius);
                pipeline.Apply(in req, victim);
                return true;
            }
            catch (Exception e)
            {
                // 契约文件的字段名一旦变动, 这里会失败; 不能让油桶因此炸不开, 交给兜底路径。
                GD.PrintErr($"[World] 爆炸伤害结算失败, 改用直接扣血: {e.Message}");
                return false;
            }
        }

        /// <summary>
        /// 用反射拼出一个 <see cref="DamageRequest"/>。
        /// 必须先落到局部变量再 <c>in</c> 传参 —— C# 不允许对"拆箱结果"取修饰 (CS0445)。
        /// </summary>
        private static DamageRequest BuildExplosionRequest(Vector3 center, float dist, float dmg,
            int attackerId, Core.Team team, float radius)
        {
            EnsureRequestFields();
            object box = Activator.CreateInstance(typeof(DamageRequest))!;
            _reqAttackerId!.SetValue(box, attackerId);
            _reqTeam!.SetValue(box, team);
            _reqWeapon!.SetValue(box, ExplosionWeaponId);
            _reqBaseDamage!.SetValue(box, dmg);
            _reqHeadshot!.SetValue(box, false);
            _reqDistance!.SetValue(box, dist);
            _reqSource!.SetValue(box, center);
            _reqIsExplosion!.SetValue(box, true);
            _reqRadius!.SetValue(box, radius);
            _reqBackstab!.SetValue(box, false);
            return (DamageRequest)box;
        }

        // ---- DamageRequest 字段句柄 ----
        //
        // 用可空的静态字段而不是"取不到就抛"的初始化器: 静态字段初始化器抛异常会变成
        // TypeInitializationException, 而且整个类型自此永久损坏 —— 那会让一个"油桶炸不开"
        // 的小问题升级成"所有可破坏掩体都不能用"。这里改成惰性解析 + 失败返回 null,
        // 由 TryApplyExplosion 的 catch 兜住并走直接扣血路径。

        private const string ExplosionWeaponId = "explosion";

        private static FieldInfo? _reqAttackerId;
        private static FieldInfo? _reqTeam;
        private static FieldInfo? _reqWeapon;
        private static FieldInfo? _reqBaseDamage;
        private static FieldInfo? _reqHeadshot;
        private static FieldInfo? _reqDistance;
        private static FieldInfo? _reqSource;
        private static FieldInfo? _reqIsExplosion;
        private static FieldInfo? _reqRadius;
        private static FieldInfo? _reqBackstab;

        private static FieldInfo? FieldOf(string name)
            => typeof(DamageRequest).GetField(name,
                   System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);

        private static void EnsureRequestFields()
        {
            _reqAttackerId ??= FieldOf("AttackerUnitId");
            _reqTeam ??= FieldOf("AttackerTeam");
            _reqWeapon ??= FieldOf("WeaponId");
            _reqBaseDamage ??= FieldOf("BaseDamage");
            _reqHeadshot ??= FieldOf("Headshot");
            _reqDistance ??= FieldOf("Distance");
            _reqSource ??= FieldOf("SourcePosition");
            _reqIsExplosion ??= FieldOf("IsExplosion");
            _reqRadius ??= FieldOf("ExplosionRadius");
            _reqBackstab ??= FieldOf("Backstab");
        }
    }
}