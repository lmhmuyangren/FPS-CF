using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using IronFlow.Core;

namespace IronFlow.MapUI
{
    /// <summary>
    /// 地图俯视坐标(米) -> CanvasItem 局部像素坐标 的投影。
    /// 雷达与大地图各自构造一个投影闭包, 因此"旋转/翻转/缩放"只写在视图里一处;
    /// 所有绘制原语只认投影, 保证两个视图画出来的东西像素级一致。
    /// </summary>
    public readonly struct MapProjection

    {
        private readonly Func<Vector2, Vector2> _toCanvas;
        private readonly Func<Vector2, Vector2>? _toMap;
        private readonly float _pxPerMeter;

        public MapProjection(Func<Vector2, Vector2> toCanvas, float pixelsPerMeter,
            Func<Vector2, Vector2>? toMap = null)
        {
            _toCanvas = toCanvas;
            _toMap = toMap;
            _pxPerMeter = pixelsPerMeter;
        }

        /// <summary>1 米等于多少像素。</summary>
        public readonly float PixelsPerMeter => _pxPerMeter <= 0f ? 1f : _pxPerMeter;

        /// <summary>俯视坐标 -> 画布坐标。</summary>
        public Vector2 Project(Vector2 topDown) => _toCanvas(topDown);

        /// <summary>画布坐标 -> 俯视坐标 (只有大地图需要, 用于标点/画线)。</summary>
        public Vector2 Unproject(Vector2 canvas) => _toMap == null ? Vector2.Zero : _toMap(canvas);

        public readonly bool CanUnproject => _toMap != null;

        /// <summary>把"米"换算成当前投影下的像素长度。</summary>
        public float ScaleMeters(float meters) => meters * PixelsPerMeter;

        /// <summary>
        /// 把一个俯视方向向量转成画布方向。
        /// 必须"投影两个点再相减"而不是直接把分量取反: 旋转模式下整张图被转过一个角度,
        /// 直接翻转 Y 会让箭头朝向和大地图对不上。
        /// </summary>
        public Vector2 DirectionOnCanvas(Vector2 from, Vector2 dirTopDown)
        {
            Vector2 a = _toCanvas(from);
            Vector2 b = _toCanvas(from + dirTopDown);
            Vector2 d = b - a;
            return d.LengthSquared() < 1e-8f ? new Vector2(0f, -1f) : d.Normalized();
        }

        /// <summary>由 yaw 求俯视平面上的单位朝向向量 (Yaw=0 指向 +X)。</summary>
        public static Vector2 DirFromYaw(float yaw) => new(MathF.Cos(yaw), MathF.Sin(yaw));
    }

    /// <summary>图例条目前的图标形状。</summary>
    public enum LegendSwatch
    {
        Square = 0,   // 实心方块 = 墙体/地面材质
        Arrow = 1,    // 朝向箭头 = 单位
        Ring = 2,     // 圆环 = 报点/范围
        Dot = 3,      // 实心圆点 = 声音情报
        Cross = 4,    // 十字 = 玩家标点
        DashLine = 5, // 虚线 = 路线参考线
        Bomb = 6,     // C4 图形
    }

    /// <summary>图例中的一行。</summary>
    public sealed class LegendEntry
    {
        public string Category = "";
        public string Label = "";
        public string Hint = "";
        public Color Color = Colors.White;
        public LegendSwatch Swatch = LegendSwatch.Square;
        public bool IsHeader;

        public static LegendEntry Header(string text) =>
            new() { Category = text, Label = text, IsHeader = true, Swatch = LegendSwatch.Square };

        public static LegendEntry Item(string category, string label, Color color,
            LegendSwatch swatch, string hint = "") =>
            new() { Category = category, Label = label, Hint = hint, Color = color, Swatch = swatch };
    }

    /// <summary>小地图的显示模式: 跟随玩家朝向旋转 / 固定北向。</summary>
    public enum RadarMode
    {
        Rotating = 0,
        NorthFixed = 1,
    }

    /// <summary>
    /// 雷达/大地图共享的主题: 颜色、材质查表、绘制原语。
    /// 颜色来自 data/materials.yaml (与 3D 灰盒同一份表), 图例由同一份表反向生成,
    /// 因此"画出来的"与"图例里写的"永远不会漂移。
    /// </summary>
    public static class MapTheme
    {
        // ------------------------------------------------------------------
        //  队伍配色 (原创命名: 赤焰 / 苍流, 不借用任何现有产品的名称与美术)
        // ------------------------------------------------------------------

        /// <summary>赤焰 (红队)。</summary>
        public static readonly Color TeamRed = new(0.90f, 0.28f, 0.26f, 1f);
        /// <summary>苍流 (蓝队)。</summary>
        public static readonly Color TeamBlue = new(0.28f, 0.55f, 0.95f, 1f);

        /// <summary>敌意提示色 (敌方图标描边/辉光), 让"威胁"一眼可辨。</summary>
        public static readonly Color HostileColor = new(1.00f, 0.36f, 0.22f, 1f);
        /// <summary>友方提示色。</summary>
        public static readonly Color FriendlyColor = new(0.42f, 0.92f, 0.62f, 1f);
        /// <summary>C4 相关图形统一色。</summary>
        public static readonly Color BombColor = new(0.62f, 0.95f, 0.45f, 1f);
        /// <summary>玩家自绘标记/路线色。</summary>
        public static readonly Color MarkerColor = new(1.00f, 0.86f, 0.30f, 1f);
        /// <summary>地图底图 (空白区)。</summary>
        public static readonly Color BackdropColor = new(0.07f, 0.08f, 0.10f, 1f);
        /// <summary>面板/半透明底板。</summary>
        public static readonly Color PanelColor = new(0.05f, 0.06f, 0.08f, 0.82f);
        /// <summary>网格线。</summary>
        public static readonly Color GridColor = new(0.55f, 0.62f, 0.72f, 0.16f);
        /// <summary>地图边界线。</summary>
        public static readonly Color BoundaryColor = new(0.75f, 0.80f, 0.88f, 0.75f);
        /// <summary>主文字色。</summary>
        public static readonly Color TextColor = new(0.92f, 0.94f, 0.97f, 1f);
        /// <summary>次级文字色。</summary>
        public static readonly Color TextDimColor = new(0.66f, 0.70f, 0.76f, 1f);
        /// <summary>预置参考路线色。</summary>
        public static readonly Color PresetRouteColor = new(0.62f, 0.78f, 0.95f, 0.55f);
        /// <summary>已阵亡残影色。</summary>
        public static readonly Color CorpseColor = new(0.72f, 0.42f, 0.42f, 1f);
        /// <summary>队友报点 (RadioCall) 情报色。</summary>
        public static readonly Color RadioColor = new(1.00f, 0.55f, 0.85f, 1f);
        /// <summary>声音情报 (脚步/枪声) 扩散圈色。</summary>
        public static readonly Color SoundPingColor = new(0.80f, 0.86f, 0.95f, 1f);

        /// <summary>
        /// 低于这个高度的墙体在雷达上按"半高掩体"绘制 (整体提亮),
        /// 这样玩家一眼能分辨"能跳/能蹲射的掩体"和"完全挡人的承重墙"。
        /// </summary>
        public const float LowCoverHeightMeters = 1.40f;

        /// <summary>雷达上单位箭头的基准边长 (像素)。</summary>
        public const float UnitArrowSizePx = 9f;

        /// <summary>默认字号 (与主题默认字号无关, 保证雷达在小尺寸下依然可读)。</summary>
        public const int FontSizeSmall = 11;
        public const int FontSizeMedium = 14;
        public const int FontSizeLarge = 20;

        // ------------------------------------------------------------------
        //  材质表 / POI 表
        // ------------------------------------------------------------------

        private sealed class MaterialLook
        {
            public string Id = "";
            public string Label = "";
            public string Kind = "";       // wall / floor
            public Color Fill = new(0.35f, 0.36f, 0.40f, 1f);
            public Color Edge = new(0.55f, 0.58f, 0.64f, 1f);
        }

        private sealed class PoiLook
        {
            public string Id = "";
            public string Label = "";
            public string Short = "";
            public string Icon = "";
            public Color Color = new(0.7f, 0.72f, 0.78f, 1f);
            public bool SafeZone;
            public bool BombSite;
        }

        private static readonly Dictionary<string, MaterialLook> _materials = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, PoiLook> _poiKinds = new(StringComparer.Ordinal);
        private static readonly List<string> _matOrder = new();
        private static readonly HashSet<string> _matOrderSeen = new(StringComparer.Ordinal);

        private static List<LegendEntry>? _legendCache;
        private static bool _loaded;

        /// <summary>materials.yaml 里出现过的材质 id (按文件顺序, 供图例遍历)。</summary>
        public static IReadOnlyList<string> MaterialIdList => _matOrder;

        /// <summary>materials.yaml 里出现过的 POI kind (按文件顺序)。</summary>
        public static IEnumerable<string> PoiKindIds => _poiKinds.Keys;

        /// <summary>材质是否已成功载入 (false = 用了兜底灰配色)。</summary>
        public static bool IsLoaded => _loaded;

        // ------------------------------------------------------------------
        //  加载
        // ------------------------------------------------------------------

        /// <summary>
        /// 载入 data/materials.yaml。复用 Core.MapLoader 的 YAML 辅助方法,
        /// 绝不自己再写第二个解析器 (契约 §4)。文件缺失/损坏时退化成中性灰, UI 依旧可用。
        /// </summary>
        public static void Load(string? materialsPath = null)
        {
            _materials.Clear();
            _poiKinds.Clear();
            _matOrder.Clear();
            _matOrderSeen.Clear();
            _legendCache = null;
            _loaded = false;
            // 每次载入都重置降级标志 —— 它是上一次载入的结论, 不能带过来。
            UsingFallbackMaterials = false;
            UsingFallbackPoiKinds = false;

            string path = materialsPath ?? ProjectSettings.GlobalizePath("res://data/materials.yaml");
            if (File.Exists(path))
            {
                try
                {
                    string text = File.ReadAllText(path);
                    Variant v = Json.ParseString(MapLoader.YamlToJsonPublic(text));
                    if (v.VariantType == Variant.Type.Dictionary)
                    {
                        var root = (Godot.Collections.Dictionary)v;

                        // 用 ValueOf 而不是 root["materials"] —— 缺键时 Dictionary 会抛
                        // KeyNotFoundException, 而下面的 catch 会把它上报成"整张表解析失败",
                        // 于是**只少了 poi_kinds 也会连带把 materials 一起丢掉**。
                        // 两个段彼此独立, 缺一个不该影响另一个。
                        ReadMaterials(MapLoader.DictOf(MapLoader.ValueOf(root, "materials")));
                        ReadPoiKinds(MapLoader.DictOf(MapLoader.ValueOf(root, "poi_kinds")));

                        if (_materials.Count == 0 && _poiKinds.Count == 0)
                            GD.PushWarning("[MapUI] materials.yaml 里既没有 materials 也没有 poi_kinds 段。");
                    }
                    else
                    {
                        GD.PushWarning("[MapUI] materials.yaml 根节点不是映射表。");
                    }
                }
                catch (Exception e)
                {
                    GD.PushWarning("[MapUI] materials.yaml 解析失败, 使用默认配色: " + e.Message);
                }
            }

            if (_materials.Count == 0) { SeedFallbackMaterials(); UsingFallbackMaterials = true; }
            if (_poiKinds.Count == 0) { SeedFallbackPoiKinds(); UsingFallbackPoiKinds = true; }
            _loaded = true;
        }

        /// <summary>
        /// 材质配色是否来自**内置兜底表**（而不是 materials.yaml）。
        ///
        /// <para><b>为什么必须有这个标志</b>（§BF）：
        /// 原来 <c>WallHackProbe</c> 靠"图例里有没有出现兜底灰
        /// <c>(0.35,0.36,0.40)</c>"来判断材质表有没有读进来。
        /// 而 <c>SeedFallbackMaterials</c> 里 11 个颜色**没有一个等于那个值**
        /// （最接近的是 <c>(0.34,0.36,0.42)</c>）。
        /// 于是材质表整个挂了，自检仍然打"配色全部来自数据表（无兜底灰）" ——
        /// 一个**永远不会失败**的检查。</para>
        ///
        /// <para>判"有没有降级"的正解不是猜颜色，而是**在降级发生的地方记一笔**。</para>
        /// </summary>
        public static bool UsingFallbackMaterials { get; private set; }

        /// <summary>POI 种类配色是否来自内置兜底表。同上。</summary>
        public static bool UsingFallbackPoiKinds { get; private set; }

        /// <summary>幂等的懒加载入口, 两个视图每帧调用无副作用。</summary>
        public static void EnsureLoaded()
        {
            if (!_loaded) Load(null);
        }

        private static void ReadMaterials(Godot.Collections.Dictionary? root)
        {
            if (root == null) return;
            foreach (var key in root.Keys)
            {
                string id = key.AsString();
                var d = MapLoader.DictOf(root[key]);
                if (d == null) continue;

                // 同 ReadPoiKinds: 一律走 ValueOf, 不直接下标 —— 缺键是"用默认值",
                // 不是"整张表作废"。ramp / platform 就没有 color_edge 之外的可选键,
                // 而将来任何一张材质表少写一个字段都不该让 3D 与雷达一起降级成灰色。
                _materials[id] = new MaterialLook
                {
                    Id = id,
                    Label = MapLoader.StrOf(d, "label", id),
                    Kind = MapLoader.StrOf(d, "kind", "wall"),
                    Fill = ReadColor(MapLoader.ArrayOf(MapLoader.ValueOf(d, "color")),
                        new Color(0.35f, 0.36f, 0.40f, 1f)),
                    Edge = ReadColor(MapLoader.ArrayOf(MapLoader.ValueOf(d, "color_edge")),
                        new Color(0.55f, 0.58f, 0.64f, 1f)),
                };
                if (_matOrderSeen.Add(id)) _matOrder.Add(id);
            }
        }

        private static void ReadPoiKinds(Godot.Collections.Dictionary? root)
        {
            if (root == null) return;
            foreach (var key in root.Keys)
            {
                string id = key.AsString();
                var d = MapLoader.DictOf(root[key]);
                if (d == null) continue;

                // 每一项都走 MapLoader 的"取不到就给默认值"辅助方法, **不要直接下标**。
                //
                // 之前写的是 ArrayOf(d["color"]) / ArrayOf(d["safe_zone"]), 两个坑:
                // 1) 直接下标 d["key"] 在 Godot 的 Dictionary 上是**抛 KeyNotFoundException**,
                //    不是返回 null —— 于是整个 poi_kinds 解析炸掉, 被上层 catch 吞成
                //    "materials.yaml 解析失败, 使用默认配色", 而那张表其实绝大部分是好的。
                //    choke / sniper_nest / mid / route 这四项没有 safe_zone 键, 就踩在这里。
                // 2) safe_zone / bomb_site 在 YAML 里是**标量布尔**, 不是数组;
                //    就算键存在, ArrayOf 也会拿到 null, 于是 SafeZone 永远是 false ——
                //    雷区/安全区的标记会静默失效。
                //
                // 正确写法: NumOf / StrOf 负责标量, ArrayOf 只喂真正是数组的 color。
                _poiKinds[id] = new PoiLook
                {
                    Id = id,
                    Label = MapLoader.StrOf(d, "label", id),
                    Short = MapLoader.StrOf(d, "short", ""),
                    Icon = MapLoader.StrOf(d, "icon", ""),
                    Color = ReadColor(MapLoader.ArrayOf(MapLoader.ValueOf(d, "color")),
                        new Color(0.70f, 0.72f, 0.78f, 1f)),
                    SafeZone = BoolOf(d, "safe_zone"),
                    BombSite = BoolOf(d, "bomb_site"),
                };
            }
        }

        /// <summary>
        /// 从字典里读一个标量布尔。YAML 的 true/false 会经 YamlToJson 变成 Variant 的 Bool,
        /// 但写成 1/0 或 "true" 的表也得能认 —— 所以 Bool / Int / Float / String 都试。
        /// </summary>
        private static bool BoolOf(Godot.Collections.Dictionary d, string key)
        {
            Variant v = MapLoader.ValueOf(d, key);
            if (v.VariantType == Variant.Type.Nil) return false;
            return v.VariantType switch
            {
                Variant.Type.Bool => v.AsBool(),
                Variant.Type.Int => v.AsInt32() != 0,
                Variant.Type.Float => !Mathf.IsZeroApprox(v.AsDouble()),
                Variant.Type.String => v.AsString().ToLowerInvariant() is "true" or "yes" or "1",
                _ => false,
            };
        }

        private static Color ReadColor(Godot.Collections.Array? a, Color def)
        {
            if (a == null || a.Count < 3) return def;
            float r = (float)a[0].AsDouble();
            float g = (float)a[1].AsDouble();
            float b = (float)a[2].AsDouble();
            float al = a.Count >= 4 ? (float)a[3].AsDouble() : 1f;
            return new Color(r, g, b, al);
        }

        // 旧的 ReadBool(Array?) 已删除: 它按"布尔藏在数组里"的假设写的,
        // 而 YAML 里 safe_zone/bomb_site 是标量, 于是永远返回默认值。
        // 现在的 BoolOf(Dictionary, key) 直接从标量判, 见上方。

        // 兜底表: 只有 data/materials.yaml 完全读不到时才会用到, 键集合与该文件一致,
        // 保证图例/墙体在缺表情况下仍然可读 (但配色是降级的)。
        private static void SeedFallbackMaterials()
        {
            AddFallbackMat("concrete_floor", "地面", "floor", 0.20f, 0.21f, 0.24f, 0.30f, 0.31f, 0.35f);
            AddFallbackMat("asphalt", "外部路面", "floor", 0.15f, 0.16f, 0.18f, 0.24f, 0.25f, 0.28f);
            AddFallbackMat("wall_solid", "承重墙(不可穿透)", "wall", 0.34f, 0.36f, 0.42f, 0.55f, 0.58f, 0.66f);
            AddFallbackMat("wall_low", "半高掩体墙", "wall", 0.40f, 0.42f, 0.48f, 0.62f, 0.65f, 0.72f);
            AddFallbackMat("cover_crate", "木箱掩体", "wall", 0.52f, 0.42f, 0.28f, 0.72f, 0.58f, 0.38f);
            AddFallbackMat("cover_barrel", "油桶掩体", "wall", 0.55f, 0.28f, 0.24f, 0.78f, 0.40f, 0.32f);
            AddFallbackMat("cover_barrier", "混凝土路障", "wall", 0.46f, 0.47f, 0.50f, 0.68f, 0.70f, 0.74f);
            AddFallbackMat("ramp", "坡道", "wall", 0.30f, 0.34f, 0.38f, 0.50f, 0.55f, 0.60f);
            AddFallbackMat("platform", "高台", "wall", 0.30f, 0.32f, 0.38f, 0.52f, 0.55f, 0.62f);
            AddFallbackMat("glass", "玻璃(可击穿)", "wall", 0.36f, 0.55f, 0.62f, 0.55f, 0.78f, 0.86f, 0.55f);
            AddFallbackMat("water", "水面", "floor", 0.12f, 0.26f, 0.36f, 0.20f, 0.42f, 0.55f);
        }

        private static void AddFallbackMat(string id, string label, string kind,
            float r, float g, float b, float er, float eg, float eb, float ea = 1f)
        {
            _materials[id] = new MaterialLook
            {
                Id = id,
                Label = label,
                Kind = kind,
                Fill = new Color(r, g, b, 1f),
                Edge = new Color(er, eg, eb, ea),
            };
            if (_matOrderSeen.Add(id)) _matOrder.Add(id);
        }

        private static void SeedFallbackPoiKinds()
        {
            AddFallbackPoi("spawn_red", "赤焰出生点", "R", "spawn", 0.90f, 0.28f, 0.26f, true, false);
            AddFallbackPoi("spawn_blue", "苍流出生点", "B", "spawn", 0.28f, 0.55f, 0.95f, true, false);
            AddFallbackPoi("site_a", "A 包点", "A", "site", 0.98f, 0.72f, 0.20f, false, true);
            AddFallbackPoi("site_b", "B 包点", "B", "site", 0.98f, 0.52f, 0.20f, false, true);
            AddFallbackPoi("choke", "狭窄通道", "ch", "choke", 0.70f, 0.72f, 0.78f, false, false);
            AddFallbackPoi("sniper_nest", "狙击位", "sn", "nest", 0.72f, 0.45f, 0.85f, false, false);
            AddFallbackPoi("mid", "中部控制点", "M", "mid", 0.45f, 0.85f, 0.60f, false, false);
            AddFallbackPoi("route", "冲锋路线", "", "route", 0.85f, 0.85f, 0.90f, false, false);
        }

        private static void AddFallbackPoi(string id, string label, string shortText, string icon,
            float r, float g, float b, bool safeZone, bool bombSite)
        {
            _poiKinds[id] = new PoiLook
            {
                Id = id,
                Label = label,
                Short = shortText,
                Icon = icon,
                Color = new Color(r, g, b, 1f),
                SafeZone = safeZone,
                BombSite = bombSite,
            };
        }

        // ------------------------------------------------------------------
        //  颜色查表
        // ------------------------------------------------------------------

        /// <summary>材质在雷达/大地图上的填充色。未知 id 返回中性灰。</summary>
        public static Color RadarColor(string materialId)
        {
            EnsureLoaded();
            return materialId.Length > 0 && _materials.TryGetValue(materialId, out var m)
                ? m.Fill
                : new Color(0.35f, 0.36f, 0.40f, 1f);
        }

        /// <summary>材质在雷达/大地图上的轮廓色。</summary>
        public static Color RadarEdge(string materialId)
        {
            EnsureLoaded();
            return materialId.Length > 0 && _materials.TryGetValue(materialId, out var m)
                ? m.Edge
                : new Color(0.55f, 0.58f, 0.64f, 1f);
        }

        /// <summary>材质在地图上的中文名 (图例用)。</summary>
        public static string MaterialLabel(string materialId)
        {
            EnsureLoaded();
            return materialId.Length > 0 && _materials.TryGetValue(materialId, out var m) ? m.Label : materialId;
        }

        /// <summary>POI 类型的主色 (图例与区域框共用同一来源)。</summary>
        public static Color PoiColor(string kind)
        {
            EnsureLoaded();
            return kind.Length > 0 && _poiKinds.TryGetValue(kind, out var p)
                ? p.Color
                : new Color(0.70f, 0.72f, 0.78f, 1f);
        }

        /// <summary>POI 类型的完整名称。</summary>
        public static string PoiLabel(string kind)
        {
            EnsureLoaded();
            return kind.Length > 0 && _poiKinds.TryGetValue(kind, out var p) ? p.Label : kind;
        }

        /// <summary>POI 类型的缩写 (画在区域框中心的大字母, 例如 A / B / R)。</summary>
        public static string PoiShort(string kind)
        {
            EnsureLoaded();
            return kind.Length > 0 && _poiKinds.TryGetValue(kind, out var p) ? p.Short : "";
        }

        /// <summary>POI 类型是否属于安全区 (出生区)。</summary>
        public static bool PoiIsSafeZone(string kind)
        {
            EnsureLoaded();
            return kind.Length > 0 && _poiKinds.TryGetValue(kind, out var p) && p.SafeZone;
        }

        /// <summary>POI 类型是否是包点。</summary>
        public static bool PoiIsBombSite(string kind)
        {
            EnsureLoaded();
            return kind.Length > 0 && _poiKinds.TryGetValue(kind, out var p) && p.BombSite;
        }

        /// <summary>材质是否属于"地面"类 (floor)。</summary>
        public static bool IsFloorMaterial(string materialId)
        {
            EnsureLoaded();
            return materialId.Length > 0 && _materials.TryGetValue(materialId, out var m)
                && string.Equals(m.Kind, "floor", StringComparison.Ordinal);
        }

        /// <summary>队伍主色。</summary>
        public static Color TeamColor(Team t) => t switch
        {
            Team.Red => TeamRed,
            Team.Blue => TeamBlue,
            _ => new Color(0.70f, 0.72f, 0.76f, 1f),
        };

        /// <summary>队伍名 (中文, 用于比分/图例)。</summary>
        public static string TeamName(Team t) => t switch
        {
            Team.Red => "赤焰",
            Team.Blue => "苍流",
            _ => "中立",
        };

        /// <summary>把颜色向白色提亮 (amt 0..1), 用于"半高掩体更亮"的区分。</summary>
        public static Color Lighten(Color c, float amt)
        {
            float a = Clamp01(amt);
            return new Color(c.R + (1f - c.R) * a, c.G + (1f - c.G) * a, c.B + (1f - c.B) * a, c.A);
        }

        /// <summary>把颜色乘暗 (amt 0..1), 用于死亡残影/过期情报。</summary>
        public static Color Darken(Color c, float amt)
        {
            float a = Clamp01(amt);
            return new Color(c.R * (1f - a), c.G * (1f - a), c.B * (1f - a), c.A);
        }

        /// <summary>保持色相、只调透明度。</summary>
        public static Color WithAlpha(Color c, float alpha) => new(c.R, c.G, c.B, Clamp01(alpha));

        /// <summary>整圆 = 2π。Godot 的 <c>Mathf.Tau</c> 就是这个值。</summary>
        private const float Tau = Mathf.Tau;

        /// <summary>半圆 = π/2。Godot 没有这个常量, 用 π/2 现算。</summary>
        private const float HalfPi = Mathf.Pi * 0.5f;

        private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);

        // ------------------------------------------------------------------
        //  共享绘制原语 (雷达 + 大地图共用, 保证两个视图视觉一致)
        // ------------------------------------------------------------------

        /// <summary>
        /// 画一个墙体/地面 footprint (俯视矩形 -> 画布上的四边形)。
        /// 半高掩体整体提亮 + 虚线描边, 实心墙用材质原色 + 实线描边,
        /// 于是"能不能跳过去"从视觉上直接可读。
        /// </summary>
        public static void DrawWallPolygon(CanvasItem ci, MapProjection p, Rect2 rectTopDown,
            string materialId, float heightMeters, bool blocksSight = true, float edgeWidth = 1f)
        {
            if (ci == null) return;

            Vector2 a = p.Project(new Vector2(rectTopDown.Position.X, rectTopDown.Position.Y));
            Vector2 b = p.Project(new Vector2(rectTopDown.End.X, rectTopDown.Position.Y));
            Vector2 c = p.Project(new Vector2(rectTopDown.End.X, rectTopDown.End.Y));
            Vector2 d = p.Project(new Vector2(rectTopDown.Position.X, rectTopDown.End.Y));

            Color fill = RadarColor(materialId);
            Color edge = RadarEdge(materialId);

            bool lowCover = heightMeters > 0f && heightMeters < LowCoverHeightMeters;
            if (lowCover)
            {
                // 半高掩体提亮, 与承重墙在同一色域里拉开明度差
                fill = Lighten(fill, 0.16f);
                edge = Lighten(edge, 0.22f);
            }
            if (!blocksSight)
                fill = WithAlpha(fill, fill.A * 0.72f);

            ci.DrawColoredPolygon(new Vector2[] { a, b, c, d }, fill);

            var pts = new Vector2[] { a, b, c, d, a };
            if (lowCover) DrawDashedLoop(ci, pts, WithAlpha(edge, edge.A * 0.9f), edgeWidth);
            else ci.DrawPolyline(pts, WithAlpha(edge, edge.A * 0.9f), edgeWidth);
        }

        /// <summary>画地图边界。</summary>
        public static void DrawBoundary(CanvasItem ci, MapProjection p, Rect2 bounds, float width = 2f)
        {
            if (ci == null) return;
            Vector2 a = p.Project(new Vector2(bounds.Position.X, bounds.Position.Y));
            Vector2 b = p.Project(new Vector2(bounds.End.X, bounds.Position.Y));
            Vector2 c = p.Project(new Vector2(bounds.End.X, bounds.End.Y));
            Vector2 d = p.Project(new Vector2(bounds.Position.X, bounds.End.Y));
            ci.DrawPolyline(new Vector2[] { a, b, c, d, a }, BoundaryColor, width);
        }

        /// <summary>
        /// 画一个 POI 区域框: 淡填充 + 描边 + 中央大字 (包点就是 A / B)。
        /// </summary>
        public static void DrawPoiBox(CanvasItem ci, MapProjection p, Rect2 rectTopDown, string kind,
            int fontSize = FontSizeLarge, bool showShort = true, float width = 1.5f)
        {
            if (ci == null) return;

            Color c = PoiColor(kind);
            Vector2 a = p.Project(new Vector2(rectTopDown.Position.X, rectTopDown.Position.Y));
            Vector2 b = p.Project(new Vector2(rectTopDown.End.X, rectTopDown.Position.Y));
            Vector2 cc = p.Project(new Vector2(rectTopDown.End.X, rectTopDown.End.Y));
            Vector2 d = p.Project(new Vector2(rectTopDown.Position.X, rectTopDown.End.Y));

            // 填充非常淡: 大地图上区域框不能盖住墙体信息
            ci.DrawColoredPolygon(new Vector2[] { a, b, cc, d }, WithAlpha(c, 0.10f));
            ci.DrawPolyline(new Vector2[] { a, b, cc, d, a }, WithAlpha(c, 0.75f), width);

            if (!showShort) return;
            string letter = PoiShort(kind);
            if (letter.Length == 0) return;

            Vector2 center = p.Project(rectTopDown.GetCenter());
            Vector2 ts = MeasureText(ci, letter, (float)fontSize);
            DrawText(ci, letter, center - ts * 0.5f, WithAlpha(c, 0.95f), fontSize);
        }

        /// <summary>
        /// 画单位朝向箭头 (雷达与大地图共用同一图形)。
        /// </summary>
        /// <param name="teamColor">队伍色。</param>
        /// <param name="isLocal">是否本地玩家 (本地多一圈白色描边, 一眼找到自己)。</param>
        /// <param name="yaw">朝向 (弧度, 0 = +X)。</param>
        /// <param name="size">箭头边长 (像素)。</param>
        public static void DrawUnitArrow(CanvasItem ci, MapProjection p, Vector2 topDownPos,
            Color teamColor, bool isLocal, float yaw, float size, float alpha = 1f)
        {
            if (ci == null || size <= 0f) return;

            // 投影"中心 + 朝向点"两点差求画布朝向, 旋转/北固定/翻转都能正确对齐
            Vector2 center = p.Project(topDownPos);
            Vector2 dir = p.DirectionOnCanvas(topDownPos, MapProjection.DirFromYaw(yaw));
            Vector2 right = new(-dir.Y, dir.X);

            float s = size;
            Vector2 tip = center + dir * s * 1.15f;
            Vector2 backL = center - dir * s * 0.75f + right * s * 0.70f;
            Vector2 backR = center - dir * s * 0.75f - right * s * 0.70f;
            Vector2 notch = center - dir * s * 0.25f;

            var tri = new Vector2[] { tip, backL, notch, backR };
            Color body = WithAlpha(teamColor, alpha);
            ci.DrawColoredPolygon(tri, body);

            float w = isLocal ? 2f : 1.2f;
            ci.DrawPolyline(new Vector2[] { tip, backL, notch, backR, tip },
                WithAlpha(isLocal ? Colors.White : Darken(body, 0.45f), alpha), w);

            if (isLocal)
            {
                // 本地玩家: 外面再套一圈细环, 在密集人群中也不会认错
                ci.DrawArc(center, s * 1.45f, 0f, Tau, 24,
                    WithAlpha(Colors.White, alpha * 0.55f), 1.2f, true);
            }
        }

        /// <summary>本地玩家的视野扇形 (雷达用来说明"我现在看的是哪个方向")。</summary>
        public static void DrawViewCone(CanvasItem ci, MapProjection p, Vector2 topDownPos,
            float yaw, float halfAngleRad, float rangeMeters, Color color, int segments = 18)
        {
            if (ci == null) return;
            Vector2 center = p.Project(topDownPos);
            var pts = new List<Vector2>(segments + 2) { center };
            for (int i = 0; i <= segments; i++)
            {
                float a = yaw - halfAngleRad + (2f * halfAngleRad) * (i / (float)segments);
                // 在俯视平面上取点再投影, 旋转模式才不会把扇形画歪
                pts.Add(p.Project(topDownPos + new Vector2(MathF.Cos(a), MathF.Sin(a)) * rangeMeters));
            }
            ci.DrawColoredPolygon(pts.ToArray(), color);
        }

        /// <summary>
        /// 画 C4 图形。
        /// </summary>
        /// <param name="planted">已放置 (闪烁 + 倒计时)。</param>
        /// <param name="blink01">0..1 闪烁相位。</param>
        /// <param name="countdownText">倒计时文本, 空串则不画。</param>
        public static void DrawBombMarker(CanvasItem ci, MapProjection p, Vector2 topDownPos,
            bool planted, float blink01, string countdownText, float size = 7f)
        {
            if (ci == null) return;

            Vector2 c = p.Project(topDownPos);
            float pulse = 0.55f + 0.45f * Clamp01(blink01);

            if (planted)
            {
                // 已下包: 外圈脉冲环, 越接近爆炸越亮
                ci.DrawArc(c, size * (2.0f + pulse * 1.4f), 0f, Tau, 28,
                    WithAlpha(BombColor, 0.30f + 0.55f * pulse), 1.6f, true);
            }

            // 菱形主体 (比圆形更像"雷管"), 与任何现有产品的 C4 图形无关
            float s = size * (planted ? (0.85f + 0.25f * pulse) : 1f);
            var diamond = new Vector2[]
            {
                c + new Vector2(0f, -s),
                c + new Vector2(s, 0f),
                c + new Vector2(0f, s),
                c + new Vector2(-s, 0f),
            };
            ci.DrawColoredPolygon(diamond, WithAlpha(BombColor, planted ? (0.55f + 0.45f * pulse) : 0.95f));
            ci.DrawPolyline(new Vector2[] { diamond[0], diamond[1], diamond[2], diamond[3], diamond[0] },
                WithAlpha(Darken(BombColor, 0.5f), 0.9f), 1f);

            if (countdownText.Length > 0)
            {
                Vector2 ts = MeasureText(ci, countdownText, 12f);
                DrawText(ci, countdownText, c + new Vector2(s + 4f, -ts.Y * 0.5f),
                    WithAlpha(BombColor, 0.95f), 12);
            }
        }

        /// <summary>
        /// 画一次声音情报 (脚步/枪声)。alpha 随时间衰减, 半径按米给出。
        /// </summary>
        public static void DrawSoundPing(CanvasItem ci, MapProjection p, Vector2 topDownPos,
            float radiusMeters, float age01, Color? color = null)
        {
            if (ci == null) return;
            float a = 1f - Clamp01(age01);
            if (a <= 0f) return;
            a *= a;   // 平方衰减: 先快速变淡, 尾巴拖得长一点, 读起来像"声音散掉"

            Color c = color ?? SoundPingColor;
            float r = p.ScaleMeters(radiusMeters);
            if (r < 2f) r = 2f;

            Vector2 pos = p.Project(topDownPos);
            // 双层环: 外环虚、内环实, 表示"声音正在扩散"
            ci.DrawArc(pos, r, 0f, Tau, 32, WithAlpha(c, 0.55f * a), 1.4f, true);
            ci.DrawArc(pos, r * 0.62f, 0f, Tau, 26, WithAlpha(c, 0.85f * a), 1f, true);
            ci.DrawCircle(pos, 2.2f, WithAlpha(c, 0.9f * a), false, 1f, true);
        }

        /// <summary>不确定度圆 (声音/报点情报的误差范围)。</summary>
        public static void DrawUncertaintyCircle(CanvasItem ci, Vector2 canvasPos, float radiusPx,
            Color color, float alpha)
        {
            if (ci == null || radiusPx < 1.5f) return;
            ci.DrawArc(canvasPos, radiusPx, 0f, Tau, 30, WithAlpha(color, alpha), 1f, true);
        }

        /// <summary>虚线折线 (预置参考线 / 未确认路线)。输入是俯视坐标。</summary>
        public static void DrawDashedPolyline(CanvasItem ci, MapProjection p,
            IReadOnlyList<Vector2> pointsTopDown, Color color, float width = 1.5f,
            float dashPx = 6f, float gapPx = 4f)
        {
            if (ci == null || pointsTopDown.Count < 2) return;

            var pts = new Vector2[pointsTopDown.Count];
            for (int i = 0; i < pts.Length; i++) pts[i] = p.Project(pointsTopDown[i]);
            DrawDashedPolylineLocal(ci, pts, color, width, dashPx, gapPx);
        }

        /// <summary>已经是画布坐标的虚线折线。</summary>
        public static void DrawDashedPolylineLocal(CanvasItem ci, Vector2[] pts, Color color,
            float width = 1.5f, float dashPx = 6f, float gapPx = 4f)
        {
            if (ci == null || pts.Length < 2) return;
            // Godot 的 DrawDashedLine 用固定像素比例分段, 这里手动按像素长度切,
            // 这样无论缩放多大, 虚线段长度都是稳定的 dashPx, 视觉密度一致。
            float dash = dashPx + gapPx;
            for (int i = 0; i + 1 < pts.Length; i++)
            {
                Vector2 a = pts[i];
                Vector2 seg = pts[i + 1] - a;
                float len = seg.Length();
                if (len < 0.01f) continue;
                Vector2 dir = seg / len;
                float travelled = 0f;
                while (travelled < len)
                {
                    float segEnd = MathF.Min(travelled + dashPx, len);
                    ci.DrawLine(a + dir * travelled, a + dir * segEnd, color, width);
                    travelled += dash;
                }
            }
        }

        /// <summary>闭合虚线 (半高掩体的描边)。</summary>
        public static void DrawDashedLoop(CanvasItem ci, Vector2[] closedPoints, Color color,
            float width = 1f, float dashPx = 4f, float gapPx = 3f)
        {
            DrawDashedPolylineLocal(ci, closedPoints, color, width, dashPx, gapPx);
        }

        /// <summary>画网格。cellMeters &lt;= 0 时退到 4m。</summary>
        public static void DrawGrid(CanvasItem ci, MapProjection p, Rect2 bounds,
            float cellMeters, float width = 1f, Color? color = null)
        {
            if (ci == null || bounds.Size.X <= 0f || bounds.Size.Y <= 0f) return;
            float cell = cellMeters > 0.1f ? cellMeters : 4f;

            // 网格太密时会变成一片灰, 按像素间距自适应退到 2 倍格
            float px = cell * p.PixelsPerMeter;
            int guard = 0;
            while (px < 12f && guard++ < 8) { cell *= 2f; px = cell * p.PixelsPerMeter; }

            Color c = color ?? GridColor;
            float x0 = MathF.Floor(bounds.Position.X / cell) * cell;
            float y0 = MathF.Floor(bounds.Position.Y / cell) * cell;

            for (float x = x0; x <= bounds.End.X + 0.001f; x += cell)
            {
                ci.DrawLine(p.Project(new Vector2(x, bounds.Position.Y)),
                            p.Project(new Vector2(x, bounds.End.Y)), c, width);
            }
            for (float y = y0; y <= bounds.End.Y + 0.001f; y += cell)
            {
                ci.DrawLine(p.Project(new Vector2(bounds.Position.X, y)),
                            p.Project(new Vector2(bounds.End.X, y)), c, width);
            }
        }

        /// <summary>
        /// 画图例。条目由 <see cref="BuildLegend"/> 从同一份 materials/poi_kinds 生成,
        /// 所以图例内容不可能与画面上实际出现的符号不一致。
        /// </summary>
        /// <param name="origin">面板左上角 (画布坐标)。</param>
        /// <returns>图例占用的像素尺寸。</returns>
        public static Vector2 DrawLegend(CanvasItem ci, Vector2 origin,
            IReadOnlyList<LegendEntry> entries, float lineHeight = 15f,
            float padding = 8f, int fontSize = FontSizeSmall)
        {
            if (ci == null || entries.Count == 0) return Vector2.Zero;

            const float swatch = 9f;
            const float gap = 8f;

            // 先量宽度再画底板, 避免图例框比文字还窄
            float textW = 0f;
            foreach (var e in entries)
            {
                // MeasureText 返回 Vector2, 这里只关心宽度 —— 必须取 .X,
                // 直接把 Vector2 喂给 MathF.Max 会 CS1503。
                if (e.IsHeader) { textW = MathF.Max(textW, MeasureText(ci, e.Label, (float)fontSize).X); continue; }
                string line = e.Hint.Length > 0 ? e.Label + "  ·  " + e.Hint : e.Label;
                textW = MathF.Max(textW, MeasureText(ci, line, (float)fontSize).X);
            }

            float w = swatch + gap + textW + padding * 2f;
            float h = entries.Count * lineHeight + padding * 2f;
            var rect = new Rect2(origin, new Vector2(w, h));

            ci.DrawRect(rect, PanelColor);
            ci.DrawRect(new Rect2(rect.Position, new Vector2(rect.Size.X, 1f)),
                WithAlpha(BoundaryColor, 0.5f));

            float y = origin.Y + padding + lineHeight * 0.5f;
            foreach (var e in entries)
            {
                if (e.IsHeader)
                {
                    DrawText(ci, e.Label, origin + new Vector2(padding, y - lineHeight * 0.5f),
                        TextDimColor, fontSize);
                    y += lineHeight;
                    continue;
                }

                Vector2 sw = origin + new Vector2(padding, y - swatch * 0.5f);
                DrawLegendSwatch(ci, sw, swatch, e.Color, e.Swatch);
                DrawText(ci, e.Label, sw + new Vector2(swatch + gap, swatch * 0.5f - lineHeight * 0.5f),
                    TextColor, fontSize);
                y += lineHeight;
            }

            return new Vector2(w, h);
        }

        private static void DrawLegendSwatch(CanvasItem ci, Vector2 at, float size, Color c,
            LegendSwatch shape)
        {
            Vector2 center = at + new Vector2(size * 0.5f, size * 0.5f);
            switch (shape)
            {
                case LegendSwatch.Square:
                    ci.DrawRect(new Rect2(at, new Vector2(size, size)), c);
                    break;
                case LegendSwatch.Arrow:
                    ci.DrawColoredPolygon(new Vector2[]
                    {
                        center + new Vector2(size * 0.55f, 0f),
                        center + new Vector2(-size * 0.45f, size * 0.45f),
                        center + new Vector2(-size * 0.45f, -size * 0.45f),
                    }, c);
                    break;
                case LegendSwatch.Ring:
                    ci.DrawArc(center, size * 0.5f, 0f, Tau, 18, c, 1.4f, true);
                    break;
                case LegendSwatch.Dot:
                    ci.DrawCircle(center, size * 0.34f, c, false, 1f, true);
                    break;
                case LegendSwatch.Cross:
                    ci.DrawLine(center + new Vector2(-size * 0.45f, 0f),
                                center + new Vector2(size * 0.45f, 0f), c, 1.6f);
                    ci.DrawLine(center + new Vector2(0f, -size * 0.45f),
                                center + new Vector2(0f, size * 0.45f), c, 1.6f);
                    break;
                case LegendSwatch.DashLine:
                    DrawDashedPolylineLocal(ci,
                        new Vector2[] { at + new Vector2(0f, size * 0.5f), at + new Vector2(size, size * 0.5f) },
                        c, 1.6f, 3f, 2.5f);
                    break;
                case LegendSwatch.Bomb:
                    float s = size * 0.42f;
                    ci.DrawColoredPolygon(new Vector2[]
                    {
                        center + new Vector2(0f, -s), center + new Vector2(s, 0f),
                        center + new Vector2(0f, s), center + new Vector2(-s, 0f),
                    }, c);
                    break;
            }
        }

        // ------------------------------------------------------------------
        //  文本 (统一入口, 两个视图用同一个字号与字体)
        // ------------------------------------------------------------------

        /// <summary>
        /// 画一行文本。DrawString 的 pos 是**基线左端**, 所以这里内部做了基线换算,
        /// 调用方只需给"文字块左上角"。
        /// </summary>
        public static void DrawText(CanvasItem ci, string s, Vector2 topLeft, Color color,
            int fontSize = FontSizeSmall)
        {
            if (ci == null || s.Length == 0) return;
            Font? font = ThemeDB.FallbackFont;
            if (font == null) return;
            float baselineOffset = font.GetAscent(fontSize);
            ci.DrawString(font, topLeft + new Vector2(0f, baselineOffset), s,
                HorizontalAlignment.Left, -1f, fontSize, color);
        }

        /// <summary>量一行文本的像素尺寸 (用于居中与底板宽度)。</summary>
        public static Vector2 MeasureText(CanvasItem ci, string s, float fontSize)
        {
            if (ci == null || s.Length == 0) return Vector2.Zero;
            Font? font = ThemeDB.FallbackFont;
            if (font == null)
            {
                // 极端兜底: 没有字体资源时按字符宽估算, 保证排版不崩
                return new Vector2(s.Length * fontSize * 0.62f, fontSize);
            }
            return font.GetStringSize(s, HorizontalAlignment.Left, -1f, (int)fontSize);
        }

        // ------------------------------------------------------------------
        //  图例生成 (唯一来源: materials.yaml + poi_kinds + 队伍色)
        // ------------------------------------------------------------------

        /// <summary>
        /// 生成图例条目。结果缓存到第一次调用为止;
        /// 若要在改表后刷新, 调用 <see cref="InvalidateLegendCache"/>。
        /// </summary>
        public static List<LegendEntry> BuildLegend(bool includeUnits = true, bool includePresetRoutes = true)
        {
            EnsureLoaded();
            if (_legendCache != null) return new List<LegendEntry>(_legendCache);

            var list = new List<LegendEntry>();

            list.Add(LegendEntry.Header("地面 / 材质"));
            foreach (string id in _matOrder)
            {
                if (!_materials.TryGetValue(id, out var m)) continue;
                if (!string.Equals(m.Kind, "floor", StringComparison.Ordinal)) continue;
                list.Add(LegendEntry.Item("地面", m.Label, m.Fill, LegendSwatch.Square, id));
            }

            list.Add(LegendEntry.Header("掩体 / 墙体"));
            foreach (string id in _matOrder)
            {
                if (!_materials.TryGetValue(id, out var m)) continue;
                if (string.Equals(m.Kind, "floor", StringComparison.Ordinal)) continue;
                list.Add(LegendEntry.Item("掩体", m.Label, m.Fill, LegendSwatch.Square, id));
            }
            list.Add(LegendEntry.Item("掩体", "半高掩体 (虚线边)", Lighten(RadarEdge("wall_low"), 0.22f),
                LegendSwatch.Square, "高度 < " + LowCoverHeightMeters.ToString("0.0") + "m"));

            list.Add(LegendEntry.Header("兴趣点"));
            foreach (var kv in _poiKinds)
            {
                var p = kv.Value;
                string hint = p.Short.Length > 0 ? p.Short : p.Icon;
                list.Add(LegendEntry.Item("兴趣点", p.Label, p.Color, LegendSwatch.Square, hint));
            }

            if (includePresetRoutes)
            {
                list.Add(LegendEntry.Header("路线"));
                list.Add(LegendEntry.Item("路线", "地图预置冲锋参考线", PresetRouteColor,
                    LegendSwatch.DashLine, "虚线"));
                list.Add(LegendEntry.Item("路线", "玩家自绘路线", MarkerColor, LegendSwatch.DashLine, "实线"));
            }

            list.Add(LegendEntry.Header("队伍"));
            list.Add(LegendEntry.Item("队伍", TeamName(Team.Red) + " (红队)", TeamRed, LegendSwatch.Arrow, "我方"));
            list.Add(LegendEntry.Item("队伍", TeamName(Team.Blue) + " (蓝队)", TeamBlue, LegendSwatch.Arrow, "敌方"));

            if (includeUnits)
            {
                list.Add(LegendEntry.Header("单位"));
                list.Add(LegendEntry.Item("单位", "本地玩家 (带视锥)", TeamRed, LegendSwatch.Arrow, "中心箭头"));
                list.Add(LegendEntry.Item("单位", "队友: 箭头+编号+血量环", FriendlyColor, LegendSwatch.Arrow, ""));
                list.Add(LegendEntry.Item("单位", "已阵亡队友残影", CorpseColor, LegendSwatch.Cross, "数秒后淡出"));
                list.Add(LegendEntry.Item("单位", "敌人·视野确认", HostileColor, LegendSwatch.Arrow, "实心箭头+朝向"));
                list.Add(LegendEntry.Item("单位", "敌人·声音情报", WithAlpha(HostileColor, 0.75f), LegendSwatch.Dot,
                    "模糊点+不确定圆"));
                list.Add(LegendEntry.Item("单位", "敌人·队友报点", RadioColor, LegendSwatch.Ring, "脉冲环"));
                list.Add(LegendEntry.Item("单位", "携包者", BombColor, LegendSwatch.Bomb, "箭头上的 C4 图标"));
            }

            list.Add(LegendEntry.Header("C4 / 标点"));
            list.Add(LegendEntry.Item("C4", "C4 已下包 (闪烁+倒计时)", BombColor, LegendSwatch.Bomb, ""));
            list.Add(LegendEntry.Item("C4", "C4 掉落位置", WithAlpha(BombColor, 0.6f), LegendSwatch.Bomb, ""));
            list.Add(LegendEntry.Item("标点", "声音情报扩散圈", SoundPingColor, LegendSwatch.Ring, ""));
            list.Add(LegendEntry.Item("标点", "玩家标记 (鼠标中键)", MarkerColor, LegendSwatch.Cross, ""));

            _legendCache = list;
            return new List<LegendEntry>(list);
        }

        /// <summary>丢弃图例缓存 (改了 materials.yaml 后调用)。</summary>
        public static void InvalidateLegendCache() => _legendCache = null;

        // ------------------------------------------------------------------
        //  零散工具
        // ------------------------------------------------------------------

        /// <summary>秒 -> "m:ss"。</summary>
        public static string FormatClock(float seconds)
        {
            if (seconds < 0f) seconds = 0f;
            int total = (int)MathF.Floor(seconds);
            return (total / 60).ToString("0") + ":" + (total % 60).ToString("00");
        }

        /// <summary>
        /// 把 UnitIntel 的位置算成俯视坐标。单位存的是世界坐标 (Godot: X, Y高度, Z),
        /// 地图俯视是 (x, -z), 这里统一走 MapData.WorldToTopDown, 不自己重写坐标换算。
        /// </summary>
        public static Vector2 TopDownOf(UnitIntel u)
            => MapData.WorldToTopDown(new Vector3(u.PosX, u.PosY, u.PosZ));

        /// <summary>把俯视坐标算成世界坐标 (需要在地面上放 3D 物件时用)。</summary>
        public static Vector3 WorldOf(Vector2 topDown, float height = 0f)
            => MapData.TopDownToWorld(topDown.X, topDown.Y, height);

        /// <summary>画一个"已阵亡"的 X (带淡出)。</summary>
        public static void DrawCorpseX(CanvasItem ci, Vector2 canvasPos, float size, Color color, float alpha)
        {
            if (ci == null || alpha <= 0f) return;
            Color c = WithAlpha(color, alpha);
            ci.DrawLine(canvasPos + new Vector2(-size, -size), canvasPos + new Vector2(size, size), c, 1.6f);
            ci.DrawLine(canvasPos + new Vector2(-size, size), canvasPos + new Vector2(size, -size), c, 1.6f);
        }

        /// <summary>画一圈血量环 (0..1)。</summary>
        public static void DrawHealthRing(CanvasItem ci, Vector2 canvasPos, float radius,
            float health01, float width = 2f)
        {
            if (ci == null) return;
            float h = Clamp01(health01);

            // 先画暗底环, 再按血量画亮弧; 血量低时转红, 一眼能看出谁在挨打
            ci.DrawArc(canvasPos, radius, 0f, Tau, 24, new Color(0f, 0f, 0f, 0.45f), width, true);
            Color c = h > 0.55f ? FriendlyColor : (h > 0.28f ? MarkerColor : HostileColor);
            ci.DrawArc(canvasPos, radius, -HalfPi, -HalfPi + Tau * h,
                24, WithAlpha(c, 0.9f), width, true);
        }

        /// <summary>玩家标记图形 (十字 + 文本)。</summary>
        public static void DrawPlayerMarker(CanvasItem ci, Vector2 canvasPos, string text, Color c,
            float size = 8f)
        {
            if (ci == null) return;
            ci.DrawLine(canvasPos + new Vector2(-size, 0f), canvasPos + new Vector2(size, 0f), c, 1.6f);
            ci.DrawLine(canvasPos + new Vector2(0f, -size), canvasPos + new Vector2(0f, size), c, 1.6f);
            ci.DrawArc(canvasPos, size * 0.75f, 0f, Tau, 16, WithAlpha(c, 0.7f), 1f, true);
            if (text.Length > 0)
            {
                Vector2 ts = MeasureText(ci, text, 12f);
                DrawText(ci, text, canvasPos + new Vector2(size + 2f, -ts.Y * 0.5f), c, FontSizeSmall);
            }
        }
    }
}
