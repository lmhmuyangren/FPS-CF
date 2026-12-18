using Godot;
using IronFlow.Core;

namespace IronFlow.Combat
{
    /// <summary>
    /// 命中判定的物理底座：物理层常量、子弹穿透力表、可穿透性判定、命中盒名 -> 骨骼解析。
    /// 由 <c>HitscanResolver</c> 调用；同时被投掷物用于"能否穿透当前表面"的粗判。
    /// </summary>
    public static class Ballistics
    {
        // 物理层与 project.godot 的 [layer_names] 一一对应。
        // 这里写成位掩码常量而不是硬编码数字, 任何读代码的人都能对回 project.godot。
        public const int LayerWorld = 1 << 0;      // 1  world
        public const int LayerPlayer = 1 << 1;     // 2  player
        public const int LayerBot = 1 << 2;        // 3  bot
        public const int LayerHitbox = 1 << 3;     // 4  hitbox
        public const int LayerThrowable = 1 << 4;  // 5  throwable
        public const int LayerVehicle = 1 << 5;    // 6  vehicle

        /// <summary>命中盒所在层 + 世界层: 所有弹道查询都打这两层。</summary>
        public const int MaskHitscan = LayerHitbox | LayerWorld;

        /// <summary>投掷物只与"世界 + 命中盒"碰撞, 避免和玩家胶囊互相弹开。</summary>
        public const int MaskThrowable = LayerWorld | LayerHitbox;

        /// <summary>命中盒节点必须加入的场景组 (给 HitscanResolver 反查 UnitBody 用)。</summary>
        public const string GroupUnits = "units";
        public const string GroupThrowable = "throwable";

        /// <summary>各穿透分档的阈值 (武器穿透力低于此值就打不穿该表面)。</summary>
        public static float SurfaceThreshold(SurfaceKind kind) => kind switch
        {
            SurfaceKind.None => 0f,
            SurfaceKind.Glass => 2f,        // 玻璃: 几乎任何枪都能打穿
            SurfaceKind.Foliage => 2f,
            SurfaceKind.Wood => 18f,        // 木箱掩体
            SurfaceKind.Drywall => 20f,
            SurfaceKind.Plaster => 26f,
            SurfaceKind.MetalThin => 40f,   // 油桶 / 铁板 / 栅栏
            SurfaceKind.Concrete => 60f,    // 混凝土路障 / 半高墙
            SurfaceKind.Metal => 66f,       // 厚钢板 / 承重钢构
            SurfaceKind.Brick => 72f,
            SurfaceKind.Stone => 78f,
            SurfaceKind.ConcreteHeavy => 84f,// 承重墙
            _ => 60f,
        };

        /// <summary>
        /// 穿透后的伤害保留率。数据表 0-100 → 25%..100% 线性映射:
        /// 100 穿透力几乎无损, 0 穿透力则被任何表面削掉四分之三。
        /// </summary>
        public static float PenetrationRetention(float penetration01)
        {
            float p = System.Math.Clamp(penetration01, 0f, 100f) / 100f;
            return 0.25f + 0.75f * p;
        }

        /// <summary>最多允许穿透的表面数 (契约: 3)。</summary>
        public const int MaxPenetrations = 3;

        /// <summary>命中盒名 -> 骨骼。名字形如 head / body / limb / armor。</summary>
        public static HitBone BoneFromName(string nodeName)
        {
            string n = nodeName.ToLowerInvariant();
            if (n.Contains("head")) return HitBone.Head;
            if (n.Contains("armor") || n.Contains("vest")) return HitBone.Armor;
            if (n.Contains("limb") || n.Contains("arm") || n.Contains("leg") || n.Contains("hand") || n.Contains("foot"))
                return HitBone.Limb;
            return HitBone.Body;
        }

        /// <summary>把表面材质名归一成穿透分档。匹配不到时按"未知固体"处理, 取保守中等档。</summary>
        public static SurfaceKind ClassifyMaterial(string? material)
        {
            if (string.IsNullOrEmpty(material)) return SurfaceKind.Concrete;
            string m = material.ToLowerInvariant();

            if (m.Contains("glass")) return SurfaceKind.Glass;
            if (m.Contains("grate") || m.Contains("fence") || m.Contains("wire") || m.Contains("metal_thin")) return SurfaceKind.MetalThin;
            if (m.Contains("crate") || m.Contains("wood") || m.Contains("plywood")) return SurfaceKind.Wood;
            if (m.Contains("barrel") || m.Contains("steel") || m.Contains("metal_plate") || m.Contains("metal")) return SurfaceKind.Metal;
            if (m.Contains("brick")) return SurfaceKind.Brick;
            if (m.Contains("stone") || m.Contains("rock") || m.Contains("granite")) return SurfaceKind.Stone;
            if (m.Contains("plaster") || m.Contains("drywall")) return SurfaceKind.Plaster;
            if (m.Contains("wall_solid") || m.Contains("bearing") || m.Contains("heavy")) return SurfaceKind.ConcreteHeavy;
            if (m.Contains("concrete") || m.Contains("barrier") || m.Contains("platform") || m.Contains("wall_low") || m.Contains("ramp"))
                return SurfaceKind.Concrete;
            if (m.Contains("bush") || m.Contains("foliage") || m.Contains("plant")) return SurfaceKind.Foliage;
            return SurfaceKind.Concrete;
        }
    }

    /// <summary>子弹可穿透的表面类型 (决定穿透阈值)。</summary>
    public enum SurfaceKind : byte
    {
        None = 0,
        Glass,
        Wood,
        Drywall,
        Plaster,
        Brick,
        MetalThin,
        Metal,
        Concrete,
        ConcreteHeavy,
        Stone,
        Foliage,
    }

    /// <summary>
    /// 一次表面接触的物理事物: 材质名 + 是否挡子弹 + 是否可破坏。
    /// <see cref="SurfaceProbe"/> 从 Godot 节点推断它, <see cref="HitscanResolver"/> 消费它。
    /// </summary>
    public readonly struct SurfaceInfo

    {
        public readonly string Material;
        public readonly bool BlocksBullet;
        public readonly bool Destructible;
        public readonly SurfaceKind Kind;

        public SurfaceInfo(string material, bool blocksBullet, bool destructible)
        {
            Material = material ?? "";
            BlocksBullet = blocksBullet;
            Destructible = destructible;
            Kind = Ballistics.ClassifyMaterial(Material);
        }

        public readonly float PenetrationThreshold => Ballistics.SurfaceThreshold(Kind);
    }

    /// <summary>
    /// 从物理节点推断表面属性。材质名的来源优先级:
    /// 节点元数据 (bullet_material) → 节点名 → 父节点名。
    /// 这样任务 A 的 MapBuilder 不需要为我们改任何东西也能给出合理结果
    /// (灰盒墙体节点名直接用 materials.yaml 的 key, 例如 wall_solid / cover_crate)。
    ///
    /// 注意: Godot 4.8 的 C# 绑定里 CollisionObject3D **没有** UserData 属性
    /// (已用反射核实 GodotSharp.dll), 所以这里只用 Node 元数据 + 节点名, 不碰 UserData。
    /// </summary>
    public static class SurfaceProbe
    {
        public const string MetaMaterial = "bullet_material";
        public const string MetaBlocks = "blocks_bullet";
        public const string MetaDestructible = "destructible";

        public static SurfaceInfo Probe(Node? body)
        {
            string mat = "";
            bool blocks = true;
            bool destructible = false;

            if (body != null)
            {
                mat = MetaOf(body);
                if (mat.Length == 0 && body.GetParent() != null) mat = MetaOf(body.GetParent());

                if (body.HasMeta(MetaBlocks)) blocks = body.GetMeta(MetaBlocks).AsBool();
                if (body.HasMeta(MetaDestructible)) destructible = body.GetMeta(MetaDestructible).AsBool();
            }

            return new SurfaceInfo(mat, blocks, destructible);
        }

        /// <summary>取材质名: 优先元数据, 否则用节点名。</summary>
        private static string MetaOf(Node n)
        {
            if (n.HasMeta(MetaMaterial)) return n.GetMeta(MetaMaterial).AsString();
            return n.Name.ToString();
        }
    }

    /// <summary>
    /// 弹道命中判定 (静态)。玩家与机器人共用同一条路径。
    ///
    /// 判定流程 (每发子弹):
    /// 1. 按散布角做圆锥内均匀采样, 得到真实弹道方向;
    /// 2. 用 <c>PhysicsRayQueryParameters3D</c> 查询 "命中盒层 + 世界层";
    /// 3. 命中盒按节点名 head/body/limb/armor 归到 <see cref="HitBone"/>, 反查所属 <see cref="UnitBody"/>;
    /// 4. 命中世界表面时按材质穿透分档判断能否穿透, 能则扣伤害后继续射线 (最多 3 次);
    /// 5. 伤害按 <see cref="WeaponDef.DamageAt"/> 做距离衰减。
    ///
    /// 之所以是静态类: 开火每秒可能上百次, 且机器人也要用同一条规则,
    /// 挂在节点上反而会造成"玩家的弹道和机器人的弹道规则不一致"。
    /// </summary>
    public static class HitscanResolver
    {
        /// <summary>命中盒节点路径 -> 单位 的解析缓存上限 (5v5~8v8 场景下 32 足够)。</summary>
        private const int CacheCapacity = 32;
        private static readonly System.Collections.Generic.Dictionary<string, UnitBody> Cache =
            new(System.StringComparer.Ordinal);

        /// <summary>查询掩码: 命中盒 + 世界。不含玩家/机器人胶囊层, 避免打到自身碰撞体。</summary>
        private const int QueryMask = Ballistics.MaskHitscan;

        /// <summary>射线循环上限 = 穿透次数上限 + 1 次"不穿透的最终命中"。</summary>
        private const int MaxCastRounds = Ballistics.MaxPenetrations + 1;

        /// <summary>穿透时每次继续射线前抬离表面的距离, 防止自相交重复命中同一面。</summary>
        private const float SurfaceStep = 0.02f;

        private enum CastKind : byte { None, Unit, World }

        private readonly struct Cast
        {
            public readonly CastKind Kind;
            public readonly float Distance;
            public readonly Vector3 Point;
            public readonly Vector3 Normal;
            public readonly UnitBody? Unit;
            public readonly Node? HitNode;
            public readonly Node? BodyRoot;

            /// <summary>
            /// **射线真正打到的那个节点** (最底层 collider), 通常是
            /// "HeadHitbox" / "BodyHitbox"。骨骼判定要靠它的名字 (§BQ) ——
            /// <see cref="HitNode"/> 是往上找到的 UnitBody, 名字里没有骨骼信息。
            /// </summary>
            public readonly Node? HitBoneNode;

            public Cast(CastKind kind, float distance, Vector3 point, Vector3 normal,
                        UnitBody? unit, Node? hitNode, Node? bodyRoot, Node? hitBoneNode = null)
            {
                Kind = kind; Distance = distance; Point = point; Normal = normal;
                Unit = unit; HitNode = hitNode; BodyRoot = bodyRoot;
                HitBoneNode = hitBoneNode ?? hitNode;
            }

            public static readonly Cast Empty =
                new(CastKind.None, 0f, Vector3.Zero, Vector3.Up, null, null, null);
        }

        /// <summary>
        /// 解析一发子弹。返回的 <see cref="HitResult.RawDamage"/> 已含距离衰减与穿透衰减,
        /// 但**不含**爆头倍率与护甲吸收 —— 那是 <see cref="DamagePipeline"/> 的职责,
        /// 这样"玩家打机器人"与"机器人打玩家"的数值规则完全一致。
        /// </summary>
        public static HitResult Resolve(Vector3 origin, Vector3 direction, float range,
                                        float spreadDeg, WeaponDef w, int attackerId, Team attackerTeam)
            => Resolve(origin, direction, range, spreadDeg, w, attackerId, attackerTeam, null);

        /// <param name="context">用于取物理空间的节点 (通常传开火者); 传 null 时退回主视口。</param>
        public static HitResult Resolve(Vector3 origin, Vector3 direction, float range,
                                        float spreadDeg, WeaponDef w, int attackerId, Team attackerTeam,
                                        Node? context)
        {
            Vector3 dir = direction.LengthSquared() > 1e-8f ? direction.Normalized() : new Vector3(1f, 0f, 0f);
            if (spreadDeg > 0.0001f) dir = ConeDirection(dir, spreadDeg);

            PhysicsDirectSpaceState3D? space = SpaceFor(context);

            Vector3 from = origin;
            float remaining = range;
            int penetrations = 0;
            HitResult unitSoFar = default;
            bool unitHit = false;

            for (int round = 0; round < MaxCastRounds; round++)
            {
                Cast c = CastRay(space, from, dir, remaining);
                if (c.Kind == CastKind.None)
                    return Miss(from, dir, remaining, penetrations);

                if (c.Kind == CastKind.Unit)
                {
                    float dmg = w != null ? w.DamageAt(c.Distance) : 0f;
                    unitHit = true;
                    unitSoFar = new HitResult
                    {
                        Hit = true,
                        Bone = BoneFor(c),
                        Distance = c.Distance,
                        WorldPos = c.Point,
                        WorldNormal = SafeNormal(c.Normal, dir),
                        TargetUnitId = c.Unit != null ? c.Unit.UnitId : -1,
                        TargetNode = c.Unit,
                        RawDamage = dmg,
                        Penetrated = penetrations > 0,
                        PenetrationCount = penetrations,
                    };
                    return unitSoFar;
                }

                // ---------------- 世界表面 ----------------
                SurfaceInfo surface = SurfaceProbe.Probe(c.BodyRoot);
                Vector3 worldNormal = SafeNormal(c.Normal, dir);

                HitResult worldResult = new HitResult
                {
                    Hit = true,
                    Bone = HitBone.World,
                    Distance = c.Distance,
                    WorldPos = c.Point,
                    WorldNormal = worldNormal,
                    TargetUnitId = -1,
                    // Cast 里存的是 Node?(命中盒可能是 Area3D 等非 Node3D),
                    // 而 HitResult.TargetNode 声明为 Node3D?。用 as 安全降级,
                    // 拿不到 Node3D 时置 null —— 调用方本来就要判空。
                    TargetNode = (c.BodyRoot ?? c.HitNode) as Node3D,
                    RawDamage = w != null ? w.DamageAt(c.Distance) : 0f,
                    Penetrated = penetrations > 0,
                    PenetrationCount = penetrations,
                };

                // 玻璃这类不挡子弹的表面: 不折伤害, 直接穿过去继续判定
                if (!surface.BlocksBullet)
                {
                    from = c.Point + dir * SurfaceStep;
                    remaining -= c.Distance + SurfaceStep;
                    if (remaining <= 0f) return worldResult;
                    continue;
                }

                bool canPenetrate = w != null
                                    && penetrations < Ballistics.MaxPenetrations
                                    && w.Penetration >= surface.PenetrationThreshold;
                if (!canPenetrate)
                    return worldResult;

                penetrations++;
                from = c.Point + dir * SurfaceStep;
                remaining -= c.Distance + SurfaceStep;
                if (remaining <= 0f) return worldResult;
            }

            return unitHit ? unitSoFar : Miss(from, dir, remaining, penetrations);
        }

        /// <summary>在圆锥内做面积均匀采样, 得到带散布的真实弹道方向。</summary>
        public static Vector3 ConeDirection(Vector3 direction, float spreadDeg)
        {
            Vector3 dir = direction.Normalized();
            float radiusRatio = Mathf.Sin(Mathf.DegToRad(spreadDeg));
            if (radiusRatio <= 0f) return dir;

            float r = radiusRatio * Mathf.Sqrt(GD.Randf());
            float a = GD.Randf() * Mathf.Tau;

            Vector3 refUp = System.MathF.Abs(dir.Y) < 0.99f ? Vector3.Up : Vector3.Right;
            Vector3 tangent = dir.Cross(refUp).Normalized();
            Vector3 bitangent = dir.Cross(tangent);
            return (dir + tangent * (Mathf.Cos(a) * r) + bitangent * (Mathf.Sin(a) * r)).Normalized();
        }

        /// <summary>距离衰减系数 (1.0 = 无衰减), 给 HUD / AI / 音效衰减用。</summary>
        public static float DistanceFactor(WeaponDef? w, float distance)
        {
            if (w == null || w.Damage <= 0f) return 1f;
            return System.Math.Clamp(w.DamageAt(distance) / w.Damage, 0f, 1f);
        }

        /// <summary>清空命中盒解析缓存 (换图 / 重开关卡时调用)。</summary>
        public static void ResetCache()
        {
            Cache.Clear();
        }

        // ------------------------------------------------------------------ 内部

        private static PhysicsDirectSpaceState3D? SpaceFor(Node? context)
        {
            // 有 context 就用它的视口; 否则从当前场景树的根视口兜底。
            // 注意: Engine.GetMainLoop() 返回 MainLoop 而非 Node/SceneTree,
            // 不能直接当 context 用, 也不能对它用 ?? 。
            // Engine.GetMainLoop() 返回 MainLoop (不是 Node / SceneTree), 不能当 context 用。
            // 调用方没传 context 时返回 null —— 射线查询没有物理空间就是查不了,
            // 与其猜一个视口, 不如让调用方拿到 null 后自行处理 (Resolve 已有判空路径)。
            Viewport? vp = context != null ? context.GetViewport() : null;
            return vp != null ? vp.GetWorld3D()?.DirectSpaceState : null;
        }

        private static HitResult Miss(Vector3 from, Vector3 dir, float distance, int penetrations)
            => new HitResult
            {
                Hit = false,
                Bone = HitBone.World,
                Distance = distance,
                WorldPos = from + dir * distance,
                WorldNormal = Vector3.Up,
                TargetUnitId = -1,
                TargetNode = null,
                RawDamage = 0f,
                Penetrated = penetrations > 0,
                PenetrationCount = penetrations,
            };

        private static Vector3 SafeNormal(Vector3 n, Vector3 fallback)
            => n.LengthSquared() > 1e-6f ? n.Normalized() : -fallback;

        private static Cast CastRay(PhysicsDirectSpaceState3D? space, Vector3 from, Vector3 dir, float maxDist)
        {
            if (space == null || maxDist <= 0f) return Cast.Empty;

            var rp = new PhysicsRayQueryParameters3D
            {
                From = from,
                To = from + dir * maxDist,
                CollisionMask = (uint)QueryMask,
                // 【必须查 Area —— 命中盒就是 Area3D, 查 Body 永远打不中头 (§BQ)】
                //
                // 原来这里是 `CollideWithAreas = false, CollideWithBodies = true`。
                // 而两个命中盒都是 **Area3D** (MatchRunner 里 new Area3D 造的
                // BodyHitbox / HeadHitbox, CollisionLayer = 8)。
                //
                // 于是射线**根本不看命中盒**:
                //   · 躯干之所以还能命中, 是打到了**重叠的碰撞胶囊**;
                //   · 而 BoneFor 从胶囊名字里读不出 "head" —— 一律返回 Body;
                //   · 所以 **HitBone.Head 永远不可能被报出来**。
                //
                // 探针实测 (4 局共 440 个命中): **爆头占比恒 0.00%**,
                // 而配置 headshot_chance 是 0.18。瞄头动作真的在发生
                // (1157 发里 610 发方向指向活人头部), 只是射线看不见那个盒。
                //
                // 后果: §BA 修好的 3.40 倍爆头倍率, 在真实战斗里**一次都没触发过**。
                CollideWithAreas = true,
                CollideWithBodies = true,
                HitBackFaces = false,
                HitFromInside = false,
            };

            Godot.Collections.Dictionary? res = space.IntersectRay(rp);
            if (res == null || !res.ContainsKey("collider")) return Cast.Empty;

            Node? collider = res["collider"].AsGodotObject() as Node;
            if (collider == null) return Cast.Empty;

            Vector3 point = res["position"].AsVector3();
            float dist = from.DistanceTo(point);
            Vector3 normal = res.ContainsKey("normal") ? res["normal"].AsVector3() : Vector3.Up;

            // 命中盒: CollisionShape3D 往上找 UnitBody (最多 8 层, 防止深层嵌套死循环)
            Node? probe = collider;
            for (int i = 0; i < 8 && probe != null; i++)
            {
                UnitBody? ub = ResolveUnit(probe);
                if (ub != null)
                    // hitBoneNode 传**原始的 collider** (那个叫 HeadHitbox/BodyHitbox 的),
                    // 不是往上找到的 probe (§BQ)。
                    return new Cast(CastKind.Unit, dist, point, normal, ub, probe, null, collider);
                probe = probe.GetParent();
            }

            // 世界表面: 往上找到真正的碰撞体节点 (材质元数据挂在它身上)
            Node? bodyRoot = collider;
            for (int i = 0; i < 4 && bodyRoot != null && !(bodyRoot is CollisionObject3D); i++)
                bodyRoot = bodyRoot.GetParent();

            return new Cast(CastKind.World, dist, point, normal, null, collider, bodyRoot ?? collider);
        }

        /// <summary>
        /// 把命中盒节点解析成 <see cref="UnitBody"/>。
        /// 优先直接类型判断; 否则要求节点在 "units" 组里, 再向上找 UnitBody 并按节点路径缓存。
        /// 缓存只在换图 (<see cref="ResetCache"/>) 或容量溢出时清空 —— 单位在回合间是复用同一节点的。
        /// </summary>
        private static UnitBody? ResolveUnit(Node n)
        {
            if (n is UnitBody direct) return direct;
            if (!n.IsInGroup(Ballistics.GroupUnits)) return null;

            string key = GetTreePathKey(n);
            if (Cache.TryGetValue(key, out var cached))
            {
                // 节点可能已被 QueueFree, 用 IsInstanceValid 兜底, 避免打到已销毁的单位
                return GodotObject.IsInstanceValid(cached) ? cached : null;
            }

            Node? probe = n;
            for (int i = 0; i < 8 && probe != null; i++)
            {
                if (probe is UnitBody ub)
                {
                    if (Cache.Count >= CacheCapacity) Cache.Clear();
                    Cache[key] = ub;
                    return ub;
                }
                probe = probe.GetParent();
            }
            return null;
        }

        private static string GetTreePathKey(Node n)
        {
            string s = n.Name.ToString();
            Node? p = n.GetParent();
            while (p != null)
            {
                s = p.Name.ToString() + "/" + s;
                p = p.GetParent();
            }
            return s;
        }

        /// <summary>骨骼判定: 命中盒名形如 head/body/limb/armor, 由单位构建方保证。</summary>
        private static HitBone BoneFor(Cast c)
        {
            // 【必须用**命中的那个盒子**的名字, 不是它往上找到的 UnitBody (§BQ)】
            //
            // 原来写的是 `BoneFromName(c.HitNode.Name)`, 而 `HitNode` 在
            // CastRay 里被赋成了 **probe** —— 那是"从 collider 往上走、
            // 走到第一个能解析出 UnitBody 的节点"。也就是说 HitNode 往往是
            // **UnitBody 本身**, 名字里当然没有 "head" —— 于是**一律返回 Body**。
            //
            // 而真正带骨骼信息的是最底层那个 collider:
            // "HeadHitbox" / "BodyHitbox"。所以要把 collider 原名一起带出来。
            if (c.HitBoneNode != null)
            {
                var b = Ballistics.BoneFromName(c.HitBoneNode.Name.ToString());
                if (b != HitBone.Body) return b;      // 命中盒说了是头/甲/肢, 就采信它
            }
            if (c.HitNode != null) return Ballistics.BoneFromName(c.HitNode.Name.ToString());
            return HitBone.Body;
        }
    }
}
