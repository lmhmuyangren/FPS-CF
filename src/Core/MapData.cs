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