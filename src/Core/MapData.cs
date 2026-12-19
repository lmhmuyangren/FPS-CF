using Godot;
using System.Collections.Generic;

namespace IronFlow.Core
{
    /// <summary>
    /// 只读地图数据 —— 由 maps/*.yaml 解析而来。
    /// 小地图、大地图、AI 寻路、命中判定共用同一份 <see cref="MapData"/>。
    /// </summary>
    public sealed class MapData
    {
        public string Id = "";
        public string DisplayName = "";
        public string DisplayNameEn = "";
        public string Description = "";
        public string[] SupportedModes = System.Array.Empty<string>();
        public int[] RecommendedPlayers = System.Array.Empty<int>();

        public Rect2 Bounds;              // 俯视矩形 (x0,y0,x1,y1)
        public float GridCell = 4f;

        public readonly List<MapFloor> Floors = new();
        public readonly List<MapBox> Boxes = new();
        public readonly List<MapPoi> Poi = new();
        public readonly List<NavNode> NavNodes = new();
        public readonly List<PresetRoute> PresetRoutes = new();

        public readonly Dictionary<string, Vector2> SpawnRed = new();
        public readonly Dictionary<string, Vector2> SpawnBlue = new();
        public readonly List<Vector2> SpawnPointsRed = new();
        public readonly List<Vector2> SpawnPointsBlue = new();
        public Rect2 SafeRectRed;
        public Rect2 SafeRectBlue;

        /// <summary>用于雷达裁剪的粗栅格: 每格是否被实心墙占据。</summary>
        public bool[] SolidCells = System.Array.Empty<bool>();
        public int SolidCellsX, SolidCellsY;
        public float SolidCellSize = 1f;

        public MapPoi? FindPoi(string id) => Poi.Find(p => p.Id == id);
        public MapPoi? FindPoiByKind(string kind) => Poi.Find(p => p.Kind == kind);

        public List<Vector2> SpawnPoints(Team t) => t == Team.Red ? SpawnPointsRed : SpawnPointsBlue;
        public Rect2 SafeZone(Team t) => t == Team.Red ? SafeRectRed : SafeRectBlue;

        /// <summary>把俯视坐标 (x, y) 转成 Godot 世界坐标 (x, y, z)。</summary>
        public static Vector3 TopDownToWorld(float x, float y, float height = 0f)
            => new(x, height, -y);

        /// <summary>把 Godot 世界坐标转成俯视坐标。</summary>
        public static Vector2 WorldToTopDown(Vector3 w) => new(w.X, -w.Z);

        /// <summary>
        /// 求俯视点 (x, y) 的可站立地面高度: 地面片 top 与盒体顶面 (坡道按线性插值) 取最高。
        ///
        /// <para>【唯一高度图】AI 建图、初始出生、复活点都必须用这一份 —— 原来
        /// 复活走 <c>FloorHeightAt</c> (只看 floors)、初始出生写死 <c>y = 0.1</c>,
        /// 盐厂东侧 3.2 m 高台/实心台体上就会出现"初次出生在台体里、复活却站在台面上"
        /// 的错位 (ISSUES_LOG §CW)。</para>
        /// </summary>
        public static float GroundHeightAt(MapData map, Vector2 topDown)
        {
            if (map == null) return 0f;
            float best = float.NegativeInfinity;

            // 先看地面片
            foreach (var f in map.Floors)
            {
                if (f == null || !f.Rect.HasPoint(topDown)) continue;
                if (f.Top > best) best = f.Top;
            }

            // 再看盒体 (平台/坡道)。坡道按线性插值求高度。
            foreach (var b in map.Boxes)
            {
                if (b == null || !b.Rect.HasPoint(topDown)) continue;
                float h = b.IsSlope ? SlopeHeightAt(b, topDown) : b.Top;
                if (h > best) best = h;
            }

            return float.IsNegativeInfinity(best) ? 0f : best;
        }

        /// <summary>
        /// 坡道在给定俯视点的插值高度。
        /// 方向约定 (与 MapBuilder.BuildWedge 的物理楔形一致): East/North 沿正轴升高,
        /// West/South 沿负轴升高 (西侧/南侧为高端)。
        ///
        /// <para>【§CV 修复】West/South 原来写成 SafeNorm01(−p.X, −lo, −hi), 分子分母
        /// 同乘 −1 → 与 East/North 结果完全相同 (方向反了)。</para>
        /// </summary>
        public static float SlopeHeightAt(MapBox b, Vector2 p)
        {
            Rect2 r = b.Rect;
            float u;
            switch (b.SlopeAxis)
            {
                case SlopeAxis.East:
                    // 沿 +X 升高: u = 0 在低端 (西), 1 在高端 (东)
                    u = SafeNorm01(p.X, r.Position.X, r.End.X);
                    break;
                case SlopeAxis.West:
                    // 沿 −X 升高: 西侧 (r.Position.X) 为高端
                    u = 1f - SafeNorm01(p.X, r.Position.X, r.End.X);
                    break;
                case SlopeAxis.North:
                    // 沿 +Y (俯视) 升高: 北侧 (r.End.Y) 为高端
                    u = SafeNorm01(p.Y, r.Position.Y, r.End.Y);
                    break;
                case SlopeAxis.South:
                    // 沿 −Y 升高: 南侧 (r.Position.Y) 为高端
                    u = 1f - SafeNorm01(p.Y, r.Position.Y, r.End.Y);
                    break;
                default:
                    u = 0.5f;
                    break;
            }
            float lo = System.MathF.Min(b.SlopeLow, b.SlopeHigh);
            float hi = System.MathF.Max(b.SlopeLow, b.SlopeHigh);
            return lo + (hi - lo) * u;
        }

        private static float SafeNorm01(float v, float lo, float hi)
        {
            float span = hi - lo;
            if (System.MathF.Abs(span) < 1e-4f) return 0.5f;
            return System.Math.Clamp((v - lo) / span, 0f, 1f);
        }

        public bool SolidAtTopDown(float x, float y)
        {
            if (SolidCellsX <= 0) return false;
            int ix = (int)(x / SolidCellSize);
            int iy = (int)(y / SolidCellSize);
            if (ix < 0 || iy < 0 || ix >= SolidCellsX || iy >= SolidCellsY) return true;
            return SolidCells[iy * SolidCellsX + ix];
        }
    }

    /// <summary>地面片 (俯视矩形 + 顶面高度)。</summary>
    public sealed class MapFloor
    {
        public string Id = "";
        public string Material = "";
        public Rect2 Rect;
        public float Top;
    }

    /// <summary>
    /// 轴对齐盒体 (墙/掩体/高台/坡道)。
    /// 坡道用 <see cref="SlopeAxis"/> + <see cref="SlopeLow"/>/<see cref="SlopeHigh"/> 描述,
    /// 几何上生成一个楔形体。
    /// </summary>
    public sealed class MapBox
    {
        public string Id = "";
        public string Material = "";
        public Rect2 Rect;
        public float Bottom;
        public float Top;

        public bool IsSlope;
        public SlopeAxis SlopeAxis = SlopeAxis.None;   // 沿哪根轴升高
        public float SlopeLow;                          // 低端高度
        public float SlopeHigh;                         // 高端高度

        public bool Destructible;
        public float Hp = 100f;
        public bool BlocksBullet = true;
        public bool BlocksSight = true;
        public bool IsRamp => IsSlope;
        public float Height => Top - Bottom;

        public Vector2 Center => new((Rect.Position.X + Rect.End.X) * 0.5f,
                                     (Rect.Position.Y + Rect.End.Y) * 0.5f);
        public Vector2 Size => Rect.Size;
    }

    public enum SlopeAxis : byte { None = 0, East, West, North, South }

    /// <summary>兴趣点: 包点/出生点/狙击位/通道等。小地图与大地图共用。</summary>
    public sealed class MapPoi
    {
        public string Id = "";
        public string Kind = "";
        public string Label = "";
        public Vector2 Pos;
        public Rect2 Rect;
    }

    public sealed class NavNode
    {
        public string Id = "";
        public Vector2 Pos;
        public List<string> Tags = new();
        public bool Has(string tag) => Tags.Contains(tag);
    }

    public sealed class PresetRoute
    {
        public string Id = "";
        public string Label = "";
        public List<Vector2> Points = new();
    }
}