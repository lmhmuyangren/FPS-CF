using Godot;
using IronFlow.Core;
using System;
using System.Collections.Generic;

namespace IronFlow.World
{
    /// <summary>
    /// 地图几何构建器: 把只读的 <see cref="MapData"/> 变成场景树里的 StaticBody3D + MeshInstance3D。
    ///
    /// 关键约定 (与 docs/BUILD_CONTRACT.md §0/§3 一致):
    /// - 俯视 (x, y) → 世界 (x, height, -y), 一律走 <see cref="MapData.TopDownToWorld"/>, 不自己重写。
    /// - 每个 yaml 条目生成一个**以自身中心为原点**的节点, 节点名 = yaml 的 id, 便于调试与反查。
    /// - 物理层: layer 1 = "world" (project.godot [layer_names]), collision_mask = 0
    ///   (静态世界不主动撞任何人; 谁要打它由查询掩码决定, 见 Combat.Ballistics.MaskHitscan)。
    /// - 贴图平铺按"米"计算 UV, 因此 4m 一格的混凝土在任何尺寸的墙上重复次数一致, 不会被拉伸。
    ///
    /// 之所以是静态类: 地图一局只建一次, 没有实例状态; 做成静态方法能让 MatchRunner
    /// 的装配顺序保持"一行一句话"。
    /// </summary>
    public static class MapBuilder
    {
        // ------------------------------------------------------------------
        //  物理层 / 元数据常量
        // ------------------------------------------------------------------

        /// <summary>project.godot 的 3d_physics/layer_1 = "world"。</summary>
        public const int LayerWorld = 1 << 0;

        /// <summary>静态世界不参与"主动碰撞", 只作为被查询目标。</summary>
        public const uint CollisionMaskWorld = 0u;

        /// <summary>命中判定 (Combat.SurfaceProbe) 读取的材质元数据键。</summary>
        public const string MetaMaterial = "bullet_material";
        public const string MetaBlocksBullet = "blocks_bullet";
        public const string MetaBlocksSight = "blocks_sight";
        public const string MetaDestructible = "destructible";
        public const string MetaHp = "prop_hp";
        public const string MetaMapBoxId = "map_box_id";
        public const string MetaMapFloorId = "map_floor_id";

        /// <summary>可破坏掩体所在组 (给 AI/事件系统按组查询)。</summary>
        public const string GroupDestructibles = "destructible_props";

        /// <summary>地面网格的厚度 (米)。做成极薄盒子而不是纯 quad, 是为了让角色脚底有真实碰撞面。</summary>
        private const float FloorThickness = 0.25f;

        /// <summary>坡道低端至少保留的高度, 避免除零与"完全贴地"的退化三角。</summary>
        private const float SlopeMinRise = 0.05f;

        // ------------------------------------------------------------------
        //  公共入口
        // ------------------------------------------------------------------

        /// <summary>
        /// 把材质表里的 blocks_bullet / blocks_sight / destructible / hp 推到解析出来的 <see cref="MapBox"/> 上。
        ///
        /// 为什么需要: <see cref="MapLoader"/> 只读几何, 不查材质表 (契约里注明"MapLoader 不做这件事"),
        /// 而雷达实心栅格、AI 视线、命中穿透全都依赖这几个标志。这里补齐, 且**幂等** ——
        /// 重复调用只会把同一批值再写一遍, 因此 MatchRunner 多次 Build 也安全。
        ///
        /// 注意 <see cref="MapBox"/> 是普通 C# 类 (不是 GodotObject), 所以只能写它的公开字段,
        /// 元数据要写到真正生成的 CollisionObject3D 节点上 (见 <see cref="TagBody"/>)。
        /// </summary>
        public static void ApplyMaterialOverrides(MapData map, MapMaterialLibrary mats)
        {
            if (map == null || mats == null) return;
            mats.EnsureLoaded();

            foreach (MapBox box in map.Boxes)
            {
                MapMaterialDef def = mats.GetMaterial(box.Material);

                box.BlocksBullet = def.BlocksBullet;
                box.BlocksSight = def.BlocksSight;
                box.Destructible = def.Destructible;
                // 只在材质确实声明了可破坏与血量时才覆盖, 避免把 yaml 里刻意留空的 hp 冲成默认值。
                if (def.Destructible && def.Hp > 0f) box.Hp = def.Hp;
            }
        }

        /// <summary>
        /// 构建整张地图的几何。返回的节点**尚未入树**, 调用方负责 AddChild。
        /// 结构:
        /// <code>
        /// MapGeometry (Node3D)
        ///   ├─ Floors/  每个 MapFloor 一个 StaticBody3D (薄板 + 碰撞)
        ///   ├─ Walls/   每个非破坏 MapBox 一个 StaticBody3D
        ///   └─ Props/   每个可破坏 MapBox 一个 DestructibleProp
        /// </code>
        /// </summary>
        public static Node3D Build(MapData map, MapMaterialLibrary mats)
        {
            var root = new Node3D { Name = "MapGeometry" };
            if (map == null)
            {
                GD.PrintErr("[World] Build: map 为 null, 返回空几何");
                return root;
            }

            if (mats == null)
            {
                GD.PrintErr("[World] Build: 材质库为 null, 使用空材质库 (纯色灰盒)");
                mats = new MapMaterialLibrary();
                mats.Load(null);
            }

            // 先把材质标志推到 MapBox 上, 后面的几何/碰撞/元数据都读这份权威值。
            ApplyMaterialOverrides(map, mats);

            // 【材质覆盖之后必须重建实心栅格 (§CN)】
            //
            // MapLoader.LoadFromFile 末尾那份 BuildSolidGrid 跑在材质覆盖**之前** ——
            // 那时每个 box 的 BlocksSight 还是默认 true, 于是 blocks_sight:false 的
            // 半高掩体 / 玻璃墙照样被烘进 SolidCells。
            // 降级视线 MapLosFallback 读的就是这张栅格 → 会把半高掩体当实心墙挡住视线。
            // 这里用覆盖后的权威 BlocksSight 重烘一次 (BuildSolidGrid 是幂等的)。
            MapLoader.BuildSolidGrid(map);

            var floors = new Node3D { Name = "Floors" };
            var walls = new Node3D { Name = "Walls" };
            var props = new Node3D { Name = "Props" };
            root.AddChild(floors);
            root.AddChild(walls);
            root.AddChild(props);

            int floorCount = 0, wallCount = 0, propCount = 0, wedgeCount = 0, wedgeFailCount = 0;

            foreach (MapFloor f in map.Floors)
            {
                Node3D? n = BuildFloor(f, mats);
                if (n == null) continue;
                floors.AddChild(n);
                floorCount++;
            }

            foreach (MapBox b in map.Boxes)
            {
                if (b.Destructible)
                {
                    var prop = BuildDestructible(b, mats);
                    if (prop == null) continue;
                    props.AddChild(prop);
                    propCount++;
                    continue;
                }

                Node3D? n = BuildBox(b, mats);
                if (n == null) continue;

                // 坡道单独计数并单独校验网格非空。
                //
                // 为什么要专门盯它: 坡道的网格是手工拼的 (其余全是 BoxMesh 这类
                // 图元), 一旦构建失败就会得到一个**空网格的 MeshInstance3D** ——
                // 节点在树里、碰撞也在、计数也加, 但画面上什么都没有。
                // 实测踩过: AddSurfaceFromArrays 那条路静默失败, 3 个坡道全部
                // invisible, 而当时的日志只报"墙体 30", 根本看不出少了东西。
                if (b.IsSlope)
                {
                    wedgeCount++;
                    var mi = n.GetChildren().Count > 0
                        ? n.GetChildren()[0] as MeshInstance3D
                        : null;
                    if (mi == null || mi.Mesh == null ||
                        ((ArrayMesh)mi.Mesh).GetSurfaceCount() == 0)
                    {
                        wedgeFailCount++;
                        GD.PrintErr($"[World] 坡道网格构建失败: {b.Id} (mat={b.Material})");
                    }
                }

                walls.AddChild(n);
                wallCount++;
            }

            GD.Print($"[World] 地图几何构建完成: {map.Id} — 地面 {floorCount}, 墙体 {wallCount}" +
                     $" (含坡道 {wedgeCount}), 可破坏掩体 {propCount}");
            if (wedgeFailCount > 0)
                GD.PrintErr($"[World] 警告: {wedgeFailCount}/{wedgeCount} 个坡道网格为空");
            return root;
        }

        // ------------------------------------------------------------------
        //  地面
        // ------------------------------------------------------------------

        /// <summary>
        /// 一个 <see cref="MapFloor"/> → 一块极薄盒子。
        ///
        /// 为什么用薄盒子而不是纯 quad: 角色靠 <c>move_and_slide</c> 踩地面, 纯 quad 没有厚度时
        /// 从下方/侧面会穿过去; 0.25m 的薄板既给了真实碰撞面, 又不会在地形上叠出可见台阶。
        /// UV 按"米"生成, 因此贴图重复次数与真实尺寸成正比。
        /// </summary>
        private static Node3D? BuildFloor(MapFloor floor, MapMaterialLibrary mats)
        {
            if (floor == null) return null;
            MapMaterialDef def = mats.GetMaterial(floor.Material);

            float w = System.MathF.Max(floor.Rect.Size.X, 0.01f);
            float d = System.MathF.Max(floor.Rect.Size.Y, 0.01f);

            // 俯视矩形中心 → 世界 XZ。TopDownToWorld 已处理 y→-z 的翻转。
            Vector2 centerTopDown = floor.CenterOf();
            Vector3 worldCenter = MapData.TopDownToWorld(centerTopDown.X, centerTopDown.Y, floor.Top);

            var body = new StaticBody3D
            {
                Name = SafeName(floor.Id, "floor"),
                Position = worldCenter,
                CollisionLayer = LayerWorld,
                CollisionMask = CollisionMaskWorld,
            };
            TagBody(body, def, MetaMapFloorId, floor.Id);

            // BoxMesh 原点在几何中心, 所以下移半厚度, 让顶面正好落在 floor.Top。
            Vector3 sink = new(0f, -FloorThickness * 0.5f, 0f);
            var mesh = new BoxMesh { Size = new Vector3(w, FloorThickness, d) };
            var mi = new MeshInstance3D
            {
                Mesh = mesh,
                Position = sink,
                MaterialOverride = mats.GetMaterial3D(floor.Material),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            };
            body.AddChild(mi);

            body.AddChild(new CollisionShape3D
            {
                Shape = new BoxShape3D { Size = new Vector3(w, FloorThickness, d) },
                Position = sink,
            });

            // 地面顶面 UV 按米平铺: 用 Uv1Scale 把 0..1 的盒子 UV 换算成"米 / 贴图周期"。
            ApplyTopFaceTiling(mi, def, w, d);

            return body;
        }

        // ------------------------------------------------------------------
        //  普通盒体 / 坡道楔形
        // ------------------------------------------------------------------

        /// <summary>
        /// 一个非破坏 <see cref="MapBox"/> → StaticBody3D。
        /// 普通盒用 BoxMesh; <see cref="MapBox.IsSlope"/> 用手工顶点数组建的三角棱柱 (楔形)。
        /// </summary>
        private static Node3D? BuildBox(MapBox box, MapMaterialLibrary mats)
        {
            if (box == null) return null;
            MapMaterialDef def = mats.GetMaterial(box.Material);

            if (box.IsSlope) return BuildWedge(box, def, mats);

            float w = System.MathF.Max(box.Size.X, 0.01f);
            float d = System.MathF.Max(box.Size.Y, 0.01f);
            float h = System.MathF.Max(box.Height, 0.01f);

            Vector2 c = box.Center;
            // 盒子在 Y 上的中心 = (bottom + top) / 2。
            float midY = (box.Bottom + box.Top) * 0.5f;
            Vector3 worldCenter = MapData.TopDownToWorld(c.X, c.Y, midY);

            var body = new StaticBody3D
            {
                Name = SafeName(box.Id, "box"),
                Position = worldCenter,
                CollisionLayer = LayerWorld,
                CollisionMask = CollisionMaskWorld,
            };
            TagBody(body, def, MetaMapBoxId, box.Id);

            var mi = new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = new Vector3(w, h, d) },
                MaterialOverride = mats.GetMaterial3D(box.Material),
            };
            body.AddChild(mi);

            body.AddChild(new CollisionShape3D
            {
                Shape = new BoxShape3D { Size = new Vector3(w, h, d) },
            });

            ApplyBoxTiling(mi, def, w, h, d);
            return body;
        }

        /// <summary>
        /// 坡道 → 三角棱柱 (楔形)。
        ///
        /// 坐标换算: 俯视 (x, y) → 世界 (x, height, -y), 因此**俯视 y 越大 = 世界 z 越小**。
        /// 节点无旋转, 所以局部 z 轴与世界 z 轴同向: 局部 z 负方向 = 俯视北 (y 大)。
        ///
        /// 几何: 底面是 rect 的四角, 顶面沿 <see cref="SlopeAxis"/> 指定方向从
        /// <see cref="MapBox.SlopeLow"/> 线性抬升到 <see cref="MapBox.SlopeHigh"/>。
        /// SlopeAxis 指明"往哪边升高", 反方向即低边。
        ///
        /// 碰撞: 用 8 个顶点的 <see cref="ConvexPolygonShape3D"/>。楔形本身就是凸体,
        /// 一个凸形状即可精确覆盖; 不用"两个旋转盒子"近似, 因为近似会在斜坡上留下能卡住角色的台阶缝。
        /// </summary>
        private static Node3D? BuildWedge(MapBox box, MapMaterialDef def, MapMaterialLibrary mats)
        {
            float w = System.MathF.Max(box.Size.X, 0.01f);   // 俯视 X 方向宽度
            float d = System.MathF.Max(box.Size.Y, 0.01f);   // 俯视 Y 方向深度
            float low = box.SlopeLow;
            float high = System.MathF.Max(box.SlopeHigh, low + SlopeMinRise);

            // 节点原点 = rect 中心 (高度 0), 便于调试时直观看出坡道位置。
            Vector2 c = box.Center;
            Vector3 origin = MapData.TopDownToWorld(c.X, c.Y, 0f);

            float hx = w * 0.5f, hz = d * 0.5f;

            // 四个角的高度。命名用"俯视方位": N = 俯视 y 大 = 局部 z 负, S = 俯视 y 小 = 局部 z 正。
            float hN_W, hN_E, hS_W, hS_E;
            switch (box.SlopeAxis)
            {
                case SlopeAxis.East:
                    // 往 +X 升高: 西侧低, 东侧高。
                    hS_W = low; hS_E = high; hN_W = low; hN_E = high;
                    break;
                case SlopeAxis.West:
                    // 往 -X 升高: 东侧低, 西侧高。
                    hS_W = high; hS_E = low; hN_W = high; hN_E = low;
                    break;
                case SlopeAxis.North:
                    // 往俯视 +Y (局部 -Z) 升高: 南侧低, 北侧高。
                    hN_W = high; hN_E = high; hS_W = low; hS_E = low;
                    break;
                case SlopeAxis.South:
                    // 往俯视 -Y (局部 +Z) 升高: 北侧低, 南侧高。
                    hN_W = low; hN_E = low; hS_W = high; hS_E = high;
                    break;
                default:
                    // slope: none / 方向缺失 → 退化成水平平台, 避免生成塌掉的楔形。
                    hN_W = hN_E = hS_W = hS_E = high;
                    break;
            }

            // 局部顶点: [北西, 北东, 南西, 南东]。局部 z = -hz 对应俯视北。
            Vector3[] corners =
            {
                new(-hx, hN_W, -hz),
                new( hx, hN_E, -hz),
                new(-hx, hS_W,  hz),
                new( hx, hS_E,  hz),
            };

            var mesh = BuildWedgeMesh(corners, hx, hz, def);
            var body = new StaticBody3D
            {
                Name = SafeName(box.Id, "ramp"),
                Position = origin,
                CollisionLayer = LayerWorld,
                CollisionMask = CollisionMaskWorld,
            };
            TagBody(body, def, MetaMapBoxId, box.Id);

            var mi = new MeshInstance3D
            {
                Mesh = mesh,
                MaterialOverride = mats.GetMaterial3D(box.Material),
            };
            body.AddChild(mi);

            // 凸包碰撞: 底面 4 点 + 顶面 4 点 = 楔形的全部顶点, 精确无近似。
            var convex = new ConvexPolygonShape3D { Points = WedgeCollisionPoints(corners, hx, hz) };
            body.AddChild(new CollisionShape3D { Shape = convex });

            ApplyBoxTiling(mi, def, w, System.MathF.Max(high, 0.1f), d);
            return body;
        }

        /// <summary>
        /// 用 <see cref="SurfaceTool"/> 建楔形网格: 底面 1 个 quad + 顶面斜坡 1 个 quad + 4 个侧面。
        ///
        /// <para><b>为什么不用 <c>ArrayMesh.AddSurfaceFromArrays</c></b>: 那条路在本项目的
        /// Godot 4.8 mono 绑定下**必然失败**, 而且失败得很安静 —— 只打一行 ERROR 然后
        /// 返回 0 个 surface, 网格是空的。已用运行时探针逐一排除:</para>
        /// <list type="number">
        /// <item><b>槽位数不是问题</b> —— 13 个槽填 <c>default(Variant)</c> 与
        /// 填 <c>Variant.From&lt;GodotObject&gt;((GodotObject?)null)</c> 结果完全相同
        /// (两者都是 <c>Variant.Type.Nil</c>, <c>Mesh.ArrayType.Max == 13</c>)。</item>
        /// <item><b>数组元素类型不是问题</b> —— 非泛型 <c>Array</c> + <c>Variant.From</c>、
        /// 非泛型 + 直接 <c>Add(Vector3)</c>、泛型 <c>Array&lt;Vector3&gt;</c>、
        /// <c>Variant.From(Array&lt;Vector3&gt;)</c> 四种写法**全部**报
        /// "Vertex array must be a PackedVector2Array or PackedVector3Array"。</item>
        /// <item><b>根因是绑定里根本没有打包数组类型</b> —— 反射遍历 GodotSharp 程序集,
        /// <c>Packed*</c> 开头的公开类型只有 <c>PackedDataContainer</c> /
        /// <c>PackedDataContainerRef</c> / <c>PackedScene</c> 三个, 没有
        /// <c>PackedVector3Array</c>。也就是说 C# 侧**无法构造** Godot 要的那种数组。</item>
        /// </list>
        ///
        /// <para>结论: 这条路在 C# 里是死的, 必须走 <see cref="SurfaceTool"/>。
        /// 旧注释说"Commit 会因绑定版本不同而编译失败"是**错的** ——
        /// <c>Commit(ArrayMesh, uint)</c> 在绑定里存在且可用 (运行时实测 surfaces=1,
        /// 12 个三角, UV/法线/PrimitiveType 全部正确)。那是没编译过就写下的推断。</para>
        ///
        /// <para>UV 按米生成, 保证坡面贴图不被拉伸。</para>
        /// </summary>
        /// <param name="corners">[北西, 北东, 南西, 南东] 四个局部顶点 (Y 已是各自高度)。</param>
        private static ArrayMesh BuildWedgeMesh(Vector3[] corners, float hx, float hz, MapMaterialDef def)
        {
            Vector3 nW = corners[0], nE = corners[1], sW = corners[2], sE = corners[3];
            Vector3 baseNW = new(nW.X, 0f, nW.Z), baseNE = new(nE.X, 0f, nE.Z);
            Vector3 baseSW = new(sW.X, 0f, sW.Z), baseSE = new(sE.X, 0f, sE.Z);

            float tile = System.MathF.Max(def.TileMeters, 0.5f);

            var verts = new List<Vector3>();
            var norms = new List<Vector3>();
            var uvs = new List<Vector2>();

            // 底面 (朝下, 从下方看是逆时针)
            AddQuad(verts, norms, uvs, baseSW, baseSE, baseNE, baseNW, new Vector3(0f, -1f, 0f), tile);
            // 顶面斜坡 (法线由三点叉积算出, 自动朝上)
            AddQuad(verts, norms, uvs, sW, sE, nE, nW, SlopeNormal(sW, sE, nE, nW), tile);
            // 四个侧面 (法线朝外)
            AddQuad(verts, norms, uvs, baseSW, baseSE, sE, sW, new Vector3(0f, 0f, 1f), tile);    // 南 (局部 +Z)
            AddQuad(verts, norms, uvs, baseNE, baseNW, nW, nE, new Vector3(0f, 0f, -1f), tile);   // 北 (局部 -Z)
            AddQuad(verts, norms, uvs, baseNW, baseSW, sW, nW, new Vector3(-1f, 0f, 0f), tile);   // 西 (局部 -X)
            AddQuad(verts, norms, uvs, baseSE, baseNE, nE, sE, new Vector3(1f, 0f, 0f), tile);    // 东 (局部 +X)

            var mesh = new ArrayMesh();
            var tool = new SurfaceTool();
            tool.Begin(Mesh.PrimitiveType.Triangles);
            for (int i = 0; i < verts.Count; i++)
            {
                tool.SetNormal(norms[i]);
                tool.SetUV(uvs[i]);
                tool.AddVertex(verts[i]);
            }
            // 不重算法线: 上面每个面都显式给了平坦法线 (侧面/底面必须平坦, 斜坡用叉积算),
            // GenerateNormals 会把它们平滑成圆角, 楔形的棱就没了。
            tool.Commit(mesh);

            if (mesh.GetSurfaceCount() == 0)
                GD.PrintErr($"[World] 楔形网格构建失败: {def.Id} —— 检查 SurfaceTool 路径是否还能用");

            return mesh;
        }

        /// <summary>
        /// 往三个列表里追加一个 quad (两个三角形), 显式给法线与按米平铺的 UV。
        /// 顺序 a→b→c 与 a→c→d 构成逆时针外表面。
        /// </summary>
        private static void AddQuad(List<Vector3> verts, List<Vector3> norms, List<Vector2> uvs,
            Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal, float tileMeters)
        {
            // UV 跨度 = 该 quad 的真实边长 / 贴图周期, 因此贴图重复次数只跟尺寸有关, 与物体无关。
            float uSpan = System.MathF.Max((b - a).Length(), 0.01f) / tileMeters;
            float vSpan = System.MathF.Max((d - a).Length(), 0.01f) / tileMeters;

            verts.Add(a); norms.Add(normal); uvs.Add(new Vector2(0f, 0f));
            verts.Add(b); norms.Add(normal); uvs.Add(new Vector2(uSpan, 0f));
            verts.Add(c); norms.Add(normal); uvs.Add(new Vector2(uSpan, vSpan));

            verts.Add(a); norms.Add(normal); uvs.Add(new Vector2(0f, 0f));
            verts.Add(c); norms.Add(normal); uvs.Add(new Vector2(uSpan, vSpan));
            verts.Add(d); norms.Add(normal); uvs.Add(new Vector2(0f, vSpan));
        }

        /// <summary>
        /// 由四个角点求斜坡法线。
        ///
        /// <para><b>手性看着是"反的"，但那是配套设计，不是笔误 —— 不要"修"它。</b></para>
        ///
        /// <para>Godot 是左手系，而 <c>(b-a)×(c-a)</c> 用的是右手法则，两者差一个负号。
        /// 调用方排点序时已经按"外法线 = -(右手叉积)"排好了。四个坡向实测:</para>
        /// <list type="bullet">
        /// <item>East  → <c>(-0.47, +0.88, 0)</c>，Y &gt; 0 ✓</item>
        /// <item>West  → <c>(+0.47, +0.88, 0)</c>，Y &gt; 0 ✓</item>
        /// <item>North → <c>(0, +0.88, +0.47)</c>，Y &gt; 0 ✓</item>
        /// <item>South → <c>(0, +0.88, -0.47)</c>，Y &gt; 0 ✓</item>
        /// </list>
        /// <para>X/Z 分量各自指向下坡方向，符合预期（坡面朝上并朝低侧倾斜）。</para>
        ///
        /// <para><b>参照面</b>: 底面 <c>AddQuad(baseSW, baseSE, baseNE, baseNW)</c>
        /// 配显式法线 <c>(0,-1,0)</c>，而 <c>(b-a)×(c-a)</c> 在它身上给 <c>(0,+1,0)</c>
        /// —— 正好差一个负号。这说明点序与叉积的手性是**成对设计**的。</para>
        ///
        /// <para>我曾把它改成 <c>(a-c)×(d-a)</c>，理由是"左手系所以叉积反号"，
        /// 实测那个写法让**四个坡向全部 Y &lt; 0**，把本来对的改成了错的。
        /// 教训: 涉及手性的代码，**必须拿一个已知正确的面做参照实测**，
        /// 不能靠"左手系所以……"这类推理下结论。</para>
        /// </summary>
        private static Vector3 SlopeNormal(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            Vector3 n = (b - a).Cross(c - a);
            if (n.LengthSquared() < 1e-8f)
            {
                // 退化四边形 (两点重合) 时换一组点再试
                n = (c - a).Cross(d - a);
            }

            return n.LengthSquared() < 1e-8f ? Vector3.Up : n.Normalized();
        }

        /// <summary>
        /// 楔形的凸包碰撞点。底面 4 点 + 顶面 4 点 (顶面点取各自实际高度), 共 8 点
        /// —— 这正是楔形的全部顶点, 凸包精确无近似。
        /// </summary>
        private static Vector3[] WedgeCollisionPoints(Vector3[] corners, float hx, float hz)
        {
            var pts = new Vector3[8];
            pts[0] = new(-hx, 0f, -hz);
            pts[1] = new(hx, 0f, -hz);
            pts[2] = new(-hx, 0f, hz);
            pts[3] = new(hx, 0f, hz);
            for (int i = 0; i < 4; i++)
            {
                Vector3 top = corners[i];
                pts[4 + i] = new Vector3(top.X, System.MathF.Max(top.Y, 0f), top.Z);
            }
            return pts;
        }

        // ------------------------------------------------------------------
        //  可破坏掩体
        // ------------------------------------------------------------------

        /// <summary>
        /// 可破坏 <see cref="MapBox"/> → <see cref="DestructibleProp"/>。
        /// 网格与碰撞照常生成 (这样玩家能看见、子弹能打中), 只是物理体换成了带血量的子类。
        /// </summary>
        private static DestructibleProp? BuildDestructible(MapBox box, MapMaterialLibrary mats)
        {
            if (box == null) return null;
            MapMaterialDef def = mats.GetMaterial(box.Material);

            float w = System.MathF.Max(box.Size.X, 0.01f);
            float d = System.MathF.Max(box.Size.Y, 0.01f);
            float h = System.MathF.Max(box.Height, 0.01f);

            Vector2 c = box.Center;
            float midY = (box.Bottom + box.Top) * 0.5f;
            Vector3 worldCenter = MapData.TopDownToWorld(c.X, c.Y, midY);

            var prop = new DestructibleProp
            {
                Name = SafeName(box.Id, "prop"),
                Position = worldCenter,
                CollisionLayer = LayerWorld,
                CollisionMask = CollisionMaskWorld,
            };
            TagBody(prop, def, MetaMapBoxId, box.Id);
            prop.SetMeta(MetaHp, box.Hp);

            var mi = new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = new Vector3(w, h, d) },
                MaterialOverride = mats.GetMaterial3D(box.Material),
            };
            prop.AddChild(mi);

            prop.AddChild(new CollisionShape3D
            {
                Shape = new BoxShape3D { Size = new Vector3(w, h, d) },
            });

            ApplyBoxTiling(mi, def, w, h, d);

            // 爆炸参数: 油桶用材质表的 explode_on_destroy; 半径给一个"能炸到人但炸不穿墙"的值。
            prop.Configure(box.Hp, def.ExplodeOnDestroy, mi);
            prop.ExplosionRadius = 4.0f;
            prop.ExplosionDamage = 90f;
            prop.ExplosionAttackerId = -1;
            prop.ExplosionTeam = Core.Team.None;

            prop.AddToGroup(GroupDestructibles);
            return prop;
        }

        // ------------------------------------------------------------------
        //  辅助
        // ------------------------------------------------------------------

        /// <summary>
        /// 给物理体写元数据。命中判定 (Combat.SurfaceProbe) 会读
        /// <c>bullet_material</c> / <c>blocks_bullet</c> / <c>destructible</c>,
        /// 因此这里必须写在**真正的 CollisionObject3D 根节点**上。
        /// </summary>
        private static void TagBody(StaticBody3D body, MapMaterialDef def, string extraKey, string extraValue)
        {
            body.SetMeta(MetaMaterial, def.Id);
            body.SetMeta(MetaBlocksBullet, def.BlocksBullet);
            body.SetMeta(MetaBlocksSight, def.BlocksSight);
            body.SetMeta(MetaDestructible, def.Destructible);
            body.SetMeta(extraKey, extraValue);
        }

        /// <summary>
        /// 盒体 UV 平铺: BoxMesh 六个面的 UV 都是 0..1, 用 <c>Uv1Scale</c> 按"真实米数 / 贴图周期"放大。
        ///
        /// 为什么不能给每个面单独缩放: <c>Uv1Scale</c> 是材质级参数, 一个材质只能有一个缩放值。
        /// 因此这里取"该盒子的平均面尺寸"作为统一基准 —— 视觉上贴图密度一致,
        /// 且不会因为某一面特别小而把贴图压成一条线。真正需要逐面精确平铺的场合
        /// (例如大面积地面) 走 <see cref="ApplyTopFaceTiling"/>, 它按 rect 真实尺寸算。
        /// </summary>
        private static void ApplyBoxTiling(MeshInstance3D mi, MapMaterialDef def, float w, float h, float d)
        {
            if (string.IsNullOrEmpty(def.TextureName)) return;
            float tile = System.MathF.Max(def.TileMeters, 0.5f);

            // 水平方向取较大的那条边, 竖直方向取高度; 两者都不小于半个贴图周期, 防止退化。
            float su = System.MathF.Max(w, d) / tile;
            float sv = System.MathF.Max(h, tile * 0.5f) / tile;
            mi.MaterialOverride = ScaleUv(mi.MaterialOverride as StandardMaterial3D, su, sv);
        }

        /// <summary>
        /// 地面顶面 UV 平铺: 直接按 rect 的真实米数 / 贴图周期。
        /// </summary>
        private static void ApplyTopFaceTiling(MeshInstance3D mi, MapMaterialDef def, float w, float d)
        {
            if (string.IsNullOrEmpty(def.TextureName)) return;
            float tile = System.MathF.Max(def.TileMeters, 0.5f);
            mi.MaterialOverride = ScaleUv(mi.MaterialOverride as StandardMaterial3D, w / tile, d / tile);
        }

        /// <summary>
        /// 复制一份材质并设置 <c>Uv1Scale</c>。
        ///
        /// 为什么复制而不是直接改共享材质: 材质库里的实例是**全图共享**的 (省显存),
        /// 而每个盒子的平铺倍数不同; 直接改会把所有墙一起改掉。
        /// 因此按 (材质, uv 缩放) 缓存副本, 同尺寸的盒子复用同一份。
        /// </summary>
        private static readonly Dictionary<string, StandardMaterial3D> UvScaledCache =
            new(StringComparer.Ordinal);

        private static StandardMaterial3D? ScaleUv(StandardMaterial3D? src, float su, float sv)
        {
            if (src == null) return null;
            if (su <= 0.0001f || sv <= 0.0001f) return src;

            // 缩放接近 1 时直接用原材质, 避免为 1x1 的小物件多复制一份。
            if (System.MathF.Abs(su - 1f) < 0.02f && System.MathF.Abs(sv - 1f) < 0.02f) return src;

            string key = src.ResourceName + "|" + su.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)
                         + "|" + sv.ToString("F3", System.Globalization.CultureInfo.InvariantCulture);
            if (UvScaledCache.TryGetValue(key, out var cached)) return cached;

            var copy = (StandardMaterial3D)src.Duplicate(false);
            copy.Uv1Scale = new Vector3(su, sv, 1f);
            UvScaledCache[key] = copy;
            return copy;
        }

        /// <summary>
        /// 节点名消毒: Godot 节点名不能为空、不能含非法字符。yaml 里 id 缺失时给一个稳定占位名。
        /// </summary>
        private static string SafeName(string? id, string prefix)
        {
            if (string.IsNullOrWhiteSpace(id)) return prefix;
            string s = id!.Trim();
            // 去掉会让节点名冲突/非法的字符, 保留下划线与字母数字。
            var chars = s.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                char c = chars[i];
                if (!(char.IsLetterOrDigit(c) || c == '_' || c == '-')) chars[i] = '_';
            }
            string outS = new string(chars);
            return outS.Length == 0 ? prefix : outS;
        }
    }

    /// <summary>
    /// <see cref="MapFloor"/> 的辅助扩展。放在这里是因为 <c>MapData.cs</c> 是共享契约文件,
    /// 不能为了构建器去改它; 而"矩形中心"是构建几何 every-where 都要用的量。
    /// </summary>
    internal static class MapFloorExtensions
    {
        /// <summary>地面矩形的俯视中心点。</summary>
        public static Vector2 CenterOf(this MapFloor floor)
            => new((floor.Rect.Position.X + floor.Rect.End.X) * 0.5f,
                   (floor.Rect.Position.Y + floor.Rect.End.Y) * 0.5f);
    }
}