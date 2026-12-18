using Godot;
using IronFlow.Core;
using System;
using System.Collections.Generic;
using System.IO;

namespace IronFlow.World
{
    /// <summary>
    /// 单个灰盒材质在 <c>data/materials.yaml</c> 里的一行。
    /// 3D 外观与雷达/大地图配色**同源**: 这里既存俯视填充色 (给任务 C 的 UI 用),
    /// 也存 3D albedo / 贴图 / 粗糙度 (给任务 A 的 <see cref="MapBuilder"/> 用),
    /// 因此"地图上画的颜色"与"玩家看到的墙"永远不会漂移。
    /// </summary>
    public sealed class MapMaterialDef
    {
        /// <summary>yaml 里的键, 例如 <c>wall_solid</c>。也是节点元数据 <c>bullet_material</c> 的值。</summary>
        public string Id = "";

        /// <summary>中文显示名 (给调试/图例用)。</summary>
        public string Label = "";

        /// <summary>大类: <c>floor</c> / <c>wall</c>。floor 不参与墙体高度推导。</summary>
        public string Kind = "wall";

        // ---- 俯视 (雷达/大地图) ----
        /// <summary>雷达填充色 (RGBA 0..1)。</summary>
        public Color RadarColor = new(0.35f, 0.36f, 0.40f, 1f);
        /// <summary>雷达轮廓/边线色。</summary>
        public Color RadarEdge = new(0.55f, 0.58f, 0.64f, 1f);

        // ---- 3D 世界 ----
        /// <summary>3D 基础色。贴图缺失时它就是最终外观, 所以必须有值。</summary>
        public Color Albedo = new(0.45f, 0.46f, 0.50f, 1f);
        /// <summary>粗糙度 0..1 (0=镜面, 1=全漫反射)。</summary>
        public float Roughness = 0.85f;
        /// <summary>金属度 0..1。由材质类别推导 (金属类贴图偏金属感)。</summary>
        public float Metallic;

        /// <summary>yaml 的 <c>height</c>: 灰盒墙体默认生成高度 (米)。floor / ramp / platform 为 0。</summary>
        public float Height;
        /// <summary>yaml 的 <c>slope: true</c>, 表示该材质天生是坡道。</summary>
        public bool IsSlopeMaterial;

        public bool BlocksBullet = true;
        public bool BlocksSight = true;
        public bool Destructible;
        public float Hp = 100f;
        public bool ExplodeOnDestroy;

        /// <summary>yaml 的 <c>penetrable: true</c> (玻璃)。等价于 <c>blocks_bullet: false</c>, 单独留一份供弹道判定读。</summary>
        public bool Penetrable;

        /// <summary>贴图族名 (对应 <c>assets/textures/raw/tex_&lt;Name&gt;_diff.jpg</c>)。空串 = 不上贴图。</summary>
        public string TextureName = "";

        /// <summary>贴图平铺米数: 一个贴图周期覆盖多少米。决定 UV 缩放, 防止贴图被拉伸。</summary>
        public float TileMeters = 3f;

        /// <summary>是否为透明材质 (玻璃/水)。影响 <c>Transparency</c> 与排序。</summary>
        public bool Transparent => Albedo.A < 0.999f;

        /// <summary>是否是地面类材质。</summary>
        public bool IsFloor => string.Equals(Kind, "floor", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// POI 种类样式 (yaml 的 <c>poi_kinds</c> 一节)。
    /// 任务 C 的雷达与大地图共用这一份查表, 保证图例文案与图标颜色同源。
    /// </summary>
    public sealed class PoiKindDef
    {
        public string Id = "";
        public string Label = "";
        /// <summary>图例短字 (如 "A" / "B" / "R" / "ch")。</summary>
        public string Short = "";
        public string Icon = "";
        public Color Color = new(0.70f, 0.72f, 0.78f, 1f);
        public bool SafeZone;
        public bool BombSite;
    }

    /// <summary>
    /// 材质库: 把 <c>data/materials.yaml</c> 读成可查表的运行时对象, 并预生成 3D 用
    /// <see cref="StandardMaterial3D"/>。整个对局只构造一次, 所有墙体共享同一批材质实例
    /// (Godot 材质是资源, 共享不会增加 draw call 之外的成本)。
    ///
    /// 设计取舍:
    /// - YAML 复用 <see cref="MapLoader"/> 的子集解析器, 不引入第二个实现 (契约 §4)。
    /// - 贴图一律走 <c>ResourceLoader.Exists</c> 守卫; 文件缺失就退回纯色 albedo, **绝不抛异常**,
    ///   这样美术贴图没导入时灰盒仍然能跑起来做玩法验证。
    /// - 平铺尺寸取自 <c>scripts/fetch_textures.py</c> 的 <c>TEXTURES</c> 表 (每套贴图的实际平铺米数),
    ///   与 <c>assets/textures/CREDITS.md</c> 一致。
    /// </summary>
    public sealed class MapMaterialLibrary
    {
        /// <summary>默认材质文件 (相对工程根)。</summary>
        public const string DefaultMaterialsPath = "res://data/materials.yaml";

        /// <summary>贴图目录 (raw 为原始下载, game 为导入后的游戏用贴图; 两者都试)。</summary>
        private static readonly string[] TextureDirs =
        {
            "res://assets/textures/game/",
            "res://assets/textures/raw/",
        };

        private static readonly string[] TextureSuffixes = { "_diff.jpg", "_nor.jpg", "_rough.jpg" };

        /// <summary>yaml 材质键 -> 材质定义。</summary>
        private readonly Dictionary<string, MapMaterialDef> _byId = new(StringComparer.Ordinal);

        /// <summary>保持 yaml 里的书写顺序, 供图例/调试遍历。</summary>
        private readonly List<string> _order = new();

        private readonly Dictionary<string, PoiKindDef> _poiKinds = new(StringComparer.Ordinal);

        /// <summary>材质键 -> 已生成的 StandardMaterial3D (惰性创建并缓存)。</summary>
        private readonly Dictionary<string, StandardMaterial3D> _material3D = new(StringComparer.Ordinal);

        /// <summary>yaml 是否成功解析。false 时所有查询走内置兜底, 不崩。</summary>
        public bool Loaded { get; private set; }

        /// <summary>上次加载失败的原因 (供调试打印)。</summary>
        public string LastError { get; private set; } = "";

        private readonly List<string> _droppedEntries = new();

        /// <summary>
        /// 本次载入中**被丢弃的条目** id (材质是裸 id, POI 带 "poi:" 前缀)。
        ///
        /// <para>非空 = 材质表里有条目格式不对, 那些位置会渲染成兜底外观。
        /// 每条丢弃都已经单独打了 ERROR, 这里留集合是为了让自检能汇总报数
        /// (ISSUES_LOG §AL3: 兜底路径必须有可见性)。</para>
        /// </summary>
        public IReadOnlyList<string> DroppedEntries => _droppedEntries;

        /// <summary>材质总数 (含兜底)。</summary>
        public int Count => _order.Count;

        /// <summary>yaml 中声明的材质键, 按书写顺序。</summary>
        public IEnumerable<string> MaterialIds => _order;

        /// <summary>yaml 中声明的 POI 种类键, 按书写顺序。</summary>
        public IEnumerable<string> PoiKindIds => _poiKinds.Keys;

        // ------------------------------------------------------------------
        //  加载
        // ------------------------------------------------------------------

        /// <summary>
        /// 载入材质表。任何异常都会被吞掉并落到内置兜底表, 因此调用方不必 try/catch。
        /// 幂等: 重复调用会整体重建 (地图切换时安全)。
        /// </summary>
        /// <param name="path">yaml 路径, 可用 <c>res://</c> 或已绝对化的路径。null = 用默认路径。</param>
        public void Load(string? path = null)
        {
            _byId.Clear();
            _order.Clear();
            _poiKinds.Clear();
            _material3D.Clear();
            Loaded = false;
            LastError = "";
            // 每次载入都重置"被丢弃条目"的计数 —— 它是上一局的结论, 不能带过来。
            _droppedEntries.Clear();

            string resPath = string.IsNullOrEmpty(path) ? DefaultMaterialsPath : path!;
            string absolute = resPath.StartsWith("res://", StringComparison.Ordinal)
                ? ProjectSettings.GlobalizePath(resPath)
                : resPath;

            try
            {
                if (!File.Exists(absolute))
                {
                    LastError = "材质表不存在: " + absolute;
                    GD.PrintErr($"[World] {LastError} — 使用内置兜底材质");
                    SeedFallback();
                    return;
                }

                string text = File.ReadAllText(absolute);
                Variant v = Json.ParseString(MapLoader.YamlToJsonPublic(text));
                if (v.VariantType != Variant.Type.Dictionary)
                {
                    LastError = "材质表 YAML 解析失败: " + absolute;
                    GD.PrintErr($"[World] {LastError} — 使用内置兜底材质");
                    SeedFallback();
                    return;
                }

                var root = (Godot.Collections.Dictionary)v;
                ReadMaterials(MapLoader.ChildDict(root, "materials"));
                ReadPoiKinds(MapLoader.ChildDict(root, "poi_kinds"));

                // yaml 里没写到的键补上兜底, 保证 GetMaterial 永不返回 null。
                SeedMissingDefaults();
                Loaded = true;
                GD.Print($"[World] 材质表载入完成: 材质 {_order.Count} 项, POI 种类 {_poiKinds.Count} 项");
            }
            catch (Exception e)
            {
                LastError = e.Message;
                GD.PrintErr($"[World] 材质表载入异常: {e.Message} — 使用内置兜底材质");
                SeedFallback();
            }
        }

        /// <summary>确保已加载 (未加载时自动用默认路径加载一次)。</summary>
        public void EnsureLoaded()
        {
            if (!Loaded) Load(null);
        }

        private void ReadMaterials(Godot.Collections.Dictionary? root)
        {
            if (root == null) return;
            foreach (var key in root.Keys)
            {
                string id = key.AsString();
                var d = MapLoader.DictOf(root[key]);
                // 【被丢弃的条目必须留痕】
                //
                // 原先是 `if (d == null) continue;` —— 材质表里写错一个块
                // (缩进错、值不是字典) 就会**静默丢掉这个材质**:
                // 不报错、不计数, 世界里那个位置照常渲染成兜底灰。
                // 玩家看到的是"墙颜色不对", 而日志里一个字都没有。
                // 这正是 §AL3 说的静默降级。
                if (d == null)
                {
                    _droppedEntries.Add(id);
                    GD.PrintErr($"[World] 材质 '{id}' 的条目不是字典, 已丢弃 " +
                                $"—— 该材质会渲染成兜底外观");
                    continue;
                }

                var def = new MapMaterialDef
                {
                    Id = id,
                    Label = MapLoader.StrOf(d, "label", id),
                    Kind = MapLoader.StrOf(d, "kind", "wall"),
                    RadarColor = ReadColor(MapLoader.ChildArray(d, "color"), new Color(0.35f, 0.36f, 0.40f, 1f)),
                    RadarEdge = ReadColor(MapLoader.ChildArray(d, "color_edge"), new Color(0.55f, 0.58f, 0.64f, 1f)),
                    Albedo = ReadColor(MapLoader.ChildArray(d, "albedo"), new Color(0.45f, 0.46f, 0.50f, 1f)),
                    Roughness = (float)MapLoader.NumOf(d, "roughness", 0.85),
                    Height = (float)MapLoader.NumOf(d, "height", 0.0),
                    IsSlopeMaterial = BoolOf(d, "slope", false),
                    BlocksBullet = BoolOf(d, "blocks_bullet", true),
                    BlocksSight = BoolOf(d, "blocks_sight", true),
                    Destructible = BoolOf(d, "destructible", false),
                    Hp = (float)MapLoader.NumOf(d, "hp", 100.0),
                    ExplodeOnDestroy = BoolOf(d, "explode_on_destroy", false),
                    Penetrable = BoolOf(d, "penetrable", false),
                };

                // yaml 没写 blocks_* 时, 用 penetrable 反推 (玻璃只写 penetrable + blocks_bullet: false)。
                if (!d.ContainsKey("blocks_bullet") && def.Penetrable) def.BlocksBullet = false;
                if (def.Hp <= 0f) def.Hp = 100f;

                ApplyTextureMapping(def);
                Add(def);
            }

            // 汇总: 逐条 ERROR 可能被其它日志冲掉, 这一行是"到底丢没丢"的总账。
            if (_droppedEntries.Count > 0)
                GD.PrintErr($"[World] 材质表载入完成, 但**丢弃了 {_droppedEntries.Count} 条** " +
                            $"({string.Join(", ", _droppedEntries)}) —— 这些位置是兜底外观");
        }

        private void ReadPoiKinds(Godot.Collections.Dictionary? root)
        {
            if (root == null) return;
            foreach (var key in root.Keys)
            {
                string id = key.AsString();
                var d = MapLoader.DictOf(root[key]);
                // 同 ReadMaterials: 丢条目必须留痕 (静默丢弃 = 大地图上少一个图标,
                // 而玩家只会觉得"这图怎么没标点")。
                if (d == null)
                {
                    _droppedEntries.Add("poi:" + id);
                    GD.PrintErr($"[World] POI 种类 '{id}' 的条目不是字典, 已丢弃 " +
                                $"—— 大地图/雷达上不会出现这个点位");
                    continue;
                }
                _poiKinds[id] = new PoiKindDef
                {
                    Id = id,
                    Label = MapLoader.StrOf(d, "label", id),
                    Short = MapLoader.StrOf(d, "short", ""),
                    Icon = MapLoader.StrOf(d, "icon", ""),
                    Color = ReadColor(MapLoader.ChildArray(d, "color"), new Color(0.70f, 0.72f, 0.78f, 1f)),
                    SafeZone = BoolOf(d, "safe_zone", false),
                    BombSite = BoolOf(d, "bomb_site", false),
                };
            }
        }

        // ------------------------------------------------------------------
        //  查询
        // ------------------------------------------------------------------

        /// <summary>按 id 取材质定义。未知 id 返回一个中性混凝土兜底项 (绝不返回 null)。</summary>
        public MapMaterialDef GetMaterial(string? id)
        {
            if (!string.IsNullOrEmpty(id) && _byId.TryGetValue(id!, out var def)) return def;

            // 未知材质: 按名字猜一个最接近的, 猜不出就用中性灰。
            // 这样地图里写错一个 mat 名字也不会变成黑色方块。
            MapMaterialDef fallback = GuessFromName(id);
            if (fallback != null) return fallback;

            if (!_byId.TryGetValue("wall_solid", out var solid))
            {
                solid = new MapMaterialDef { Id = "wall_solid", Label = "承重墙", Kind = "wall" };
                ApplyTextureMapping(solid);
            }
            return solid;
        }

        /// <summary>便捷判空: 该材质键是否真的在 yaml 里声明过。</summary>
        public bool HasMaterial(string? id) => !string.IsNullOrEmpty(id) && _byId.ContainsKey(id!);

        /// <summary>按 id 取 POI 种类样式。未知种类返回中性兜底 (绝不返回 null)。</summary>
        public PoiKindDef GetPoiKind(string? kind)
        {
            if (!string.IsNullOrEmpty(kind) && _poiKinds.TryGetValue(kind!, out var def)) return def;
            return new PoiKindDef
            {
                Id = kind ?? "",
                Label = kind ?? "",
                Short = "",
                Icon = "default",
                Color = new Color(0.70f, 0.72f, 0.78f, 1f),
            };
        }

        public bool HasPoiKind(string? kind) => !string.IsNullOrEmpty(kind) && _poiKinds.ContainsKey(kind!);

        /// <summary>
        /// 取 (并惰性生成) 该材质的 3D 资源。所有几何体共享同一实例,
        /// 因此地图里 40 面承重墙只有一份材质、一份贴图显存。
        /// </summary>
        public StandardMaterial3D GetMaterial3D(string? id)
        {
            MapMaterialDef def = GetMaterial(id);
            if (_material3D.TryGetValue(def.Id, out var existing)) return existing;

            var mat = new StandardMaterial3D { ResourceName = "mat_" + def.Id };
            mat.AlbedoColor = def.Albedo;
            mat.Roughness = System.Math.Clamp(def.Roughness, 0.02f, 1f);
            mat.Metallic = System.Math.Clamp(def.Metallic, 0f, 1f);
            mat.TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmaps;
            mat.Anisotropy = 1f;                 // 斜看地面时贴图不糊成一片
            mat.CullMode = BaseMaterial3D.CullModeEnum.Back;
            mat.Uv1Scale = new Vector3(1f, 1f, 1f);

            if (def.Transparent)
            {
                // 玻璃/水面: alpha 混合 + 双面 + 不投影, 避免半透明物体把场景照成一块黑。
                mat.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
                mat.CullMode = BaseMaterial3D.CullModeEnum.Disabled;
                mat.BlendMode = BaseMaterial3D.BlendModeEnum.Mix;
                mat.Roughness = 0.08f;
                mat.Metallic = 0.0f;
            }

            ApplyTexture(mat, def);
            _material3D[def.Id] = mat;
            return mat;
        }

        /// <summary>
        /// 把材质表里所有已生成的 3D 资源释放掉 (切换地图时调用, 防止贴图显存泄漏)。
        /// 调用后本对象仍可继续 <see cref="Load"/>。
        /// </summary>
        public void ReleaseMaterial3D()
        {
            foreach (var kv in _material3D)
                if (GodotObject.IsInstanceValid(kv.Value)) kv.Value.Dispose();
            _material3D.Clear();
        }

        // ------------------------------------------------------------------
        //  贴图映射
        // ------------------------------------------------------------------

        /// <summary>
        /// yaml 材质 -> 贴图族 + 平铺米数。
        /// 映射表与任务说明一致; 平铺米数取自 <c>scripts/fetch_textures.py</c> 的 TEXTURES 表,
        /// 保证"一张贴图在墙上重复几次"和美术下载时的预期一致。
        /// </summary>
        private static void ApplyTextureMapping(MapMaterialDef def)
        {
            switch (def.Id)
            {
                case "concrete_floor": Set(def, "tex_concrete_floor", 4.0f); break;
                case "asphalt":        Set(def, "tex_asphalt", 5.0f); break;
                case "wall_solid":     Set(def, "tex_wall_concrete", 3.0f); break;
                case "wall_low":       Set(def, "tex_wall_concrete", 3.0f); break;
                case "wall_plaster":   Set(def, "tex_wall_plaster", 3.0f); break;
                case "cover_crate":    Set(def, "tex_crate_wood", 2.0f); break;
                case "cover_barrel":   Set(def, "tex_metal_plate", 2.0f); break;
                case "cover_barrier":  Set(def, "tex_wall_concrete", 3.0f); break;
                case "platform":       Set(def, "tex_floor_tiles", 3.0f); break;
                case "glass":          Set(def, "", 3.0f); break;          // 玻璃不上贴图, 只靠透明度
                case "ramp":           Set(def, "tex_metal_rust", 3.0f); break;
                case "water":          Set(def, "", 4.0f); break;          // 水面同样纯色调制
                default:
                    // 未登记的新材质: 按名字里的关键字猜一套, 猜不出就不上贴图。
                    Set(def, GuessTextureName(def.Id), 3.0f);
                    break;
            }

            // 金属度: 铁板/锈蚀/格栅这类明显是金属, 其余按非金属处理。
            def.Metallic = def.TextureName switch
            {
                "tex_metal_plate" => 0.85f,
                "tex_metal_rust" => 0.35f,
                "tex_grate" => 0.70f,
                _ => 0.0f,
            };
        }

        private static void Set(MapMaterialDef def, string texName, float tileMeters)
        {
            def.TextureName = texName;
            def.TileMeters = tileMeters > 0.1f ? tileMeters : 3f;
        }

        /// <summary>按材质名关键字猜贴图族 (给 yaml 里新增但映射表未登记的材质用)。</summary>
        private static string GuessTextureName(string? id)
        {
            if (string.IsNullOrEmpty(id)) return "";
            string m = id!.ToLowerInvariant();
            if (m.Contains("crate") || m.Contains("wood")) return "tex_crate_wood";
            if (m.Contains("barrel") || m.Contains("metal_plate") || m.Contains("steel")) return "tex_metal_plate";
            if (m.Contains("rust") || m.Contains("ramp")) return "tex_metal_rust";
            if (m.Contains("grate") || m.Contains("fence")) return "tex_grate";
            if (m.Contains("tile")) return "tex_floor_tiles";
            if (m.Contains("asphalt") || m.Contains("road")) return "tex_asphalt";
            if (m.Contains("plaster") || m.Contains("drywall")) return "tex_wall_plaster";
            if (m.Contains("concrete") || m.Contains("wall") || m.Contains("barrier")
                || m.Contains("platform") || m.Contains("floor")) return "tex_wall_concrete";
            return "";
        }

        /// <summary>按材质名猜一个最接近的已声明材质 (处理 yaml 拼写差异)。</summary>
        private MapMaterialDef? GuessFromName(string? id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            string m = id!.ToLowerInvariant();
            foreach (string key in new[]
                     {
                         "wall_solid", "wall_low", "wall_plaster", "cover_crate", "cover_barrel",
                         "cover_barrier", "platform", "ramp", "glass", "water",
                         "concrete_floor", "asphalt",
                     })
            {
                if (_byId.TryGetValue(key, out var def) && m.Contains(key)) return def;
            }
            return null;
        }

        /// <summary>
        /// 给材质贴 albedo/normal/roughness 三张图。
        /// 全部走 <see cref="ResourceLoader.Exists"/> 守卫: 缺哪张就跳哪张, 一张都没有就保持纯色。
        /// </summary>
        private static void ApplyTexture(StandardMaterial3D mat, MapMaterialDef def)
        {
            if (string.IsNullOrEmpty(def.TextureName)) return;

            Texture2D? albedo = LoadTexture(def.TextureName, 0);
            if (albedo != null)
            {
                mat.AlbedoTexture = albedo;
                mat.TextureRepeat = true;
            }

            Texture2D? normal = LoadTexture(def.TextureName, 1);
            if (normal != null)
            {
                mat.NormalTexture = normal;
                mat.NormalEnabled = true;
                mat.NormalScale = 1.0f;
                mat.TextureRepeat = true;
            }

            Texture2D? rough = LoadTexture(def.TextureName, 2);
            if (rough != null)
            {
                // 粗糙度贴图按 Godot 约定读 G 通道 (ORM 打包里 G=roughness)。
                mat.RoughnessTexture = rough;
                mat.RoughnessTextureChannel = BaseMaterial3D.TextureChannel.Green;
                mat.TextureRepeat = true;
            }

            if (albedo == null && normal == null && rough == null)
                GD.PrintErr($"[World] 贴图缺失: {def.TextureName} (材质 {def.Id}) — 退回纯色 albedo");
        }

        /// <summary>
        /// 在 <see cref="TextureDirs"/> 里找 <c>tex_&lt;name&gt;_&lt;suffix&gt;</c>。
        /// <paramref name="index"/>: 0=diffuse, 1=normal, 2=roughness。
        /// </summary>
        private static Texture2D? LoadTexture(string textureName, int index)
        {
            if (index < 0 || index >= TextureSuffixes.Length) return null;
            string file = textureName + TextureSuffixes[index];

            foreach (string dir in TextureDirs)
            {
                string path = dir + file;
                if (!ResourceLoader.Exists(path)) continue;
                try
                {
                    var tex = ResourceLoader.Load<Texture2D>(path);
                    if (tex != null) return tex;
                }
                catch (Exception e)
                {
                    // 贴图损坏/导入未完成时不让整张地图挂掉。
                    GD.PrintErr($"[World] 贴图载入失败 {path}: {e.Message}");
                }
            }
            return null;
        }

        // ------------------------------------------------------------------
        //  兜底与取值辅助
        // ------------------------------------------------------------------

        /// <summary>yaml 完全不可用时的最小可用表: 保证灰盒能建出来、能玩。</summary>
        private void SeedFallback()
        {
            _byId.Clear();
            _order.Clear();
            foreach (string id in new[]
                     {
                         "concrete_floor", "asphalt", "wall_solid", "wall_low", "wall_plaster",
                         "cover_crate", "cover_barrel", "cover_barrier", "ramp", "platform",
                         "glass", "water",
                     })
            {
                var def = new MapMaterialDef
                {
                    Id = id,
                    Label = id,
                    Kind = (id == "concrete_floor" || id == "asphalt" || id == "water") ? "floor" : "wall",
                    RadarColor = new Color(0.30f, 0.32f, 0.36f, 1f),
                    RadarEdge = new Color(0.55f, 0.58f, 0.64f, 1f),
                    Albedo = new Color(0.42f, 0.43f, 0.48f, 1f),
                };
                if (id == "cover_crate") { def.Destructible = true; def.Hp = 180f; }
                if (id == "cover_barrel") { def.Destructible = true; def.Hp = 120f; def.ExplodeOnDestroy = true; }
                if (id == "glass") { def.Penetrable = true; def.BlocksBullet = false; def.Albedo = new Color(0.55f, 0.78f, 0.86f, 0.35f); }
                ApplyTextureMapping(def);
                Add(def);
            }

            foreach (string id in new[] { "spawn_red", "spawn_blue", "site_a", "site_b", "mid", "choke", "sniper_nest", "route" })
                _poiKinds[id] = new PoiKindDef { Id = id, Label = id, Icon = "default" };

            Loaded = true;
        }

        /// <summary>给 yaml 里没声明但地图可能用到的键补默认值。</summary>
        private void SeedMissingDefaults()
        {
            string[] wanted =
            {
                "concrete_floor", "asphalt", "wall_solid", "wall_low", "wall_plaster",
                "cover_crate", "cover_barrel", "cover_barrier", "ramp", "platform", "glass", "water",
            };
            foreach (string id in wanted)
            {
                if (_byId.ContainsKey(id)) continue;
                var def = new MapMaterialDef { Id = id, Label = id, Kind = "wall" };
                ApplyTextureMapping(def);
                Add(def);
            }
        }

        private void Add(MapMaterialDef def)
        {
            if (_byId.ContainsKey(def.Id)) return;
            _byId[def.Id] = def;
            _order.Add(def.Id);
        }

        /// <summary>yaml 的 bool 字段: 支持 true/false, 缺失时给默认值。</summary>
        private static bool BoolOf(Godot.Collections.Dictionary d, string key, bool def)
        {
            if (d == null || !d.ContainsKey(key)) return def;
            var v = (Variant)d[key];
            return v.VariantType switch
            {
                Variant.Type.Bool => v.AsBool(),
                // 容错: yaml 写成 1/0 或 "true"/"false" 时也能读。
                Variant.Type.Int => v.AsInt32() != 0,
                Variant.Type.Float => v.AsDouble() != 0.0,
                Variant.Type.String => v.AsString().Equals("true", StringComparison.OrdinalIgnoreCase),
                _ => def,
            };
        }

        /// <summary>把 <c>[r, g, b, a]</c> 数组读成 <see cref="Color"/>。长度不足时缺省分量为 1。</summary>
        private static Color ReadColor(Godot.Collections.Array? a, Color fallback)
        {
            if (a == null || a.Count == 0) return fallback;
            float r = Component(a, 0, fallback.R);
            float g = Component(a, 1, fallback.G);
            float b = Component(a, 2, fallback.B);
            float al = a.Count >= 4 ? Component(a, 3, 1f) : fallback.A;
            return new Color(
                System.Math.Clamp(r, 0f, 1f),
                System.Math.Clamp(g, 0f, 1f),
                System.Math.Clamp(b, 0f, 1f),
                System.Math.Clamp(al, 0f, 1f));
        }

        private static float Component(Godot.Collections.Array a, int i, float def)
        {
            if (i >= a.Count) return def;
            var v = (Variant)a[i];
            return v.VariantType switch
            {
                Variant.Type.Int => v.AsInt32(),
                Variant.Type.Float => (float)v.AsDouble(),
                _ => def,
            };
        }
    }
}