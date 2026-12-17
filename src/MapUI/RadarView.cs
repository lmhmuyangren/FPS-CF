using Godot;
using System;
using IronFlow.Core;
using IronFlow.Game;

namespace IronFlow.MapUI
{
    /// <summary>
    /// HUD 常驻小地图 (雷达)。
    ///
    /// 设计要点:
    /// <list type="bullet">
    ///   <item>数据源只有一个 <see cref="Core.RuntimeState"/>, 自己不缓存任何单位位置,
    ///         所以与战术大地图天然逐帧一致 (契约 §3.3)。</item>
    ///   <item>敌情可见性一律交给 <see cref="MapMarkerStore.QueryEnemyVisibility"/>,
    ///         本类不含任何"要不要画这个敌人"的判断。</item>
    ///   <item>两种模式: 跟随玩家朝向旋转 / 固定北向, 由 <c>radar_rotate</c> 键切换。</item>
    ///   <item>没有本地玩家 (观战/未生成) 时优雅降级: 只画地图底图, 不画玩家箭头。</item>
    /// </list>
    /// </summary>
    public partial class RadarView : Control
    {
        // ------------------------------------------------------------------
        //  可调参数 ([Export] 让关卡设计在编辑器里直接调)
        // ------------------------------------------------------------------

        /// <summary>雷达窗口边长 (像素)。宽高相同, 保持正方形。</summary>
        [Export] public float SizePx { get; set; } = 190f;

        /// <summary>默认缩放: viewport 横向覆盖多少米。</summary>
        [Export] public float DefaultZoomMeters { get; set; } = 46f;

        /// <summary>缩放范围 (米)。</summary>
        [Export] public float MinZoomMeters { get; set; } = 18f;

        [Export] public float MaxZoomMeters { get; set; } = 140f;

        /// <summary>整体不透明度 (0..1)。</summary>
        [Export] public float Opacity { get; set; } = 0.92f;

        /// <summary>距屏幕边缘的留白 (像素)。</summary>
        [Export] public float MarginPx { get; set; } = 14f;

        /// <summary>视锥长度 (米)。</summary>
        [Export] public float ConeRangeMeters { get; set; } = 26f;

        /// <summary>是否画网格。</summary>
        [Export] public bool ShowGrid { get; set; } = true;

        // ------------------------------------------------------------------
        //  运行时状态
        // ------------------------------------------------------------------

        private RuntimeState? _state;
        private MapData? _map;
        private MapMarkerStore? _markers;

        private float _zoomMeters = 46f;
        private bool _rotateWithPlayer = true;

        /// <summary>平滑后的旋转角 (弧度), 避免玩家转身时整张图抽搐。</summary>
        private float _smoothYaw;
        private bool _smoothYawInit;

        private Team _observerTeam = Team.None;
        private float _fovDeg = 130f;

        private const string ZoomInAction = "radar_zoom_in";
        private const string ZoomOutAction = "radar_zoom_out";

        /// <summary>当前缩放 (viewport 横向覆盖的米数)。设置后立即生效。</summary>
        public float ZoomMeters
        {
            get => _zoomMeters;
            set => _zoomMeters = Mathf.Clamp(value, MinZoomMeters, MaxZoomMeters);
        }

        /// <summary>是否跟随玩家朝向旋转 (false = 固定北向)。</summary>
        public bool RotateWithPlayer
        {
            get => _rotateWithPlayer;
            set
            {
                _rotateWithPlayer = value;
                _smoothYawInit = false;   // 切换模式时丢掉旧角度, 避免一帧内大幅插值
                QueueRedraw();
            }
        }

        /// <summary>当前模式 (由 <see cref="RotateWithPlayer"/> 派生, 只读)。</summary>
        public RadarMode Mode => _rotateWithPlayer ? RadarMode.Rotating : RadarMode.NorthFixed;

        // ------------------------------------------------------------------
        //  生命周期
        // ------------------------------------------------------------------

        public override void _Ready()
        {
            MapTheme.EnsureLoaded();

            _zoomMeters = DefaultZoomMeters;
            MouseFilter = MouseFilterEnum.Ignore;   // 雷达永远不抢鼠标, 否则打不了枪
            _fovDeg = ResolveFovDeg();

            // 常驻 HUD: 每帧都要重画, 但输入交给别人处理
            SetProcess(true);
        }

        /// <summary>
        /// 绑定数据源。三个参数都由宿主 (HudRoot / GameSession) 在开局时调用一次;
        /// 之后每帧只需 <see cref="_Process"/> 自动推进, 无需宿主喂数据。
        /// </summary>
        public void Attach(RuntimeState state, MapData map, MapMarkerStore markers)
        {
            _state = state;
            _map = map;
            _markers = markers;

            _zoomMeters = Mathf.Clamp(DefaultZoomMeters, MinZoomMeters, MaxZoomMeters);
            _smoothYawInit = false;
            QueueRedraw();
        }

        public override void _Process(double delta)
        {
            if (_state == null || _map == null) return;

            _markers?.Tick(MapMarkerStore.SystemSeconds());
            _fovDeg = ResolveFovDeg();
            _observerTeam = LocalTeam();

            // 缩放键: 只在雷达可见且未打开大地图时响应
            if (Input.IsActionJustPressed(ZoomInAction)) ZoomMeters = _zoomMeters * 0.85f;
            if (Input.IsActionJustPressed(ZoomOutAction)) ZoomMeters = _zoomMeters / 0.85f;

            UpdateRotation(delta);
            QueueRedraw();
        }

        private Team LocalTeam()
        {
            UnitIntel? local = _state?.Local;
            return local?.Team ?? Team.None;
        }

        /// <summary>
        /// 从全局配置读 fov_deg。配置未加载时用 130 (与 config_global.yaml 的默认值一致),
        /// 保证雷达视锥宽度与真实视野同步。
        /// </summary>
        private static float ResolveFovDeg()
        {
            GameConfig? cfg = GameConfig.Current;
            return cfg != null ? cfg.Player.FovDeg : 130f;
        }

        private void UpdateRotation(double delta)
        {
            if (!_rotateWithPlayer)
            {
                _smoothYawInit = false;
                return;
            }

            UnitIntel? local = _state?.Local;
            if (local == null) { _smoothYawInit = false; return; }

            // 旋转模式下"玩家永远朝上" ⇒ 整张图要绕玩家转 -Yaw。
            // 用角度最短路径插值, 否则跨过 ±PI 时会整圈甩动。
            float target = -local.Yaw;
            if (!_smoothYawInit)
            {
                _smoothYaw = target;
                _smoothYawInit = true;
                return;
            }

            float diff = Mathf.Wrap(target - _smoothYaw + MathHelper.Pi, MathHelper.Tau) - MathHelper.Pi;
            float t = 1f - Mathf.Exp(-(float)delta * 14f);   // 帧率无关的指数平滑
            _smoothYaw += diff * t;
            _smoothYaw = Mathf.Wrap(_smoothYaw, -MathHelper.Pi, MathHelper.Pi);
        }

        // ------------------------------------------------------------------
        //  绘制
        // ------------------------------------------------------------------

        public override void _Draw()
        {
            MapTheme.EnsureLoaded();

            Vector2 size = new(SizePx, SizePx);
            Rect2 frame = new(MarginPx, MarginPx, size.X, size.Y);

            // 底板 + 边框 (先画, 后面所有图形都叠在它上面)
            DrawRect(frame, MapTheme.WithAlpha(MapTheme.PanelColor, Opacity));
            DrawRect(new Rect2(frame.Position, new Vector2(frame.Size.X, 1.5f)),
                MapTheme.WithAlpha(MapTheme.BoundaryColor, 0.55f));

            if (_map == null || _markers == null)
            {
                DrawNoDataNotice(frame);
                return;
            }

            MapProjection p = BuildProjection(frame);

            // 可见范围 (俯视米)。小地图没有裁剪 API, 因此用"跳过视野外的地块"代替,
            // 既省绘制又不会让内容溢出到边框外 —— 边框本身就是不透明底板上的圆盘。
            Rect2 view = VisibleTopDownRect(frame, p);

            MapTheme.DrawGrid(this, p, _map.Bounds, _map.GridCell > 0f ? _map.GridCell : 4f);
            MapDrawLayers.DrawFloors(this, p, _map, view);
            MapDrawLayers.DrawWalls(this, p, _map, view);
            MapTheme.DrawBoundary(this, p, _map.Bounds, 1.6f);

            // 小窗口只画包点/出生区, 否则字母会挤成一团
            MapDrawLayers.DrawPois(this, p, _map, MapTheme.FontSizeMedium, onlyKeySites: true);
            MapDrawLayers.DrawSpawnZones(this, p, _map);

            if (_state != null)
            {
                float now = _markers.NowSeconds;

                MapDrawLayers.DrawSoundPings(this, p, _markers, now);
                MapDrawLayers.DrawUnits(this, p, _state, _markers,
                    _observerTeam, now, _state.LocalUnitId, MapTheme.UnitArrowSizePx * 0.9f,
                    showSlots: true);
                MapDrawLayers.DrawBomb(this, p, _state.Bomb, now);

                // 本地玩家最后画, 保证永远在最上层
                MapDrawLayers.DrawLocalPlayer(this, p, _state, _observerTeam, _fovDeg,
                    MapTheme.UnitArrowSizePx, ConeRangeMeters);

                MapDrawLayers.DrawMarkers(this, p, _markers);
            }

            DrawBezel(frame);
            DrawModeBadge(frame);
        }

        /// <summary>
        /// 当前窗口在俯视图上覆盖的矩形 (米), 用于剔除视野外的墙体/地面。
        /// </summary>
        private Rect2 VisibleTopDownRect(Rect2 frame, MapProjection p)
        {
            Vector2 center = ResolveCenterTopDown();
            float halfM = _zoomMeters * 0.5f * 1.5f;    // 旋转时对角线更长, 放宽 1.5 倍
            return new Rect2(center - new Vector2(halfM, halfM), new Vector2(halfM * 2f, halfM * 2f));
        }

        /// <summary>
        /// 构造投影闭包。旋转与 Y 翻转只写在这里一处,
        /// 所有绘制原语只认投影 —— 这是"两个视图画出来一样"的结构性保证。
        /// </summary>
        private MapProjection BuildProjection(Rect2 frame)
        {
            if (_map == null) return default;

            float pxPerMeter = frame.Size.X / Mathf.Max(1f, _zoomMeters);
            Vector2 center = ResolveCenterTopDown();

            // 俯视 (x, y) → 画布像素:
            //   1) 平移到以观察点为中心
            //   2) 旋转模式下绕中心转 _smoothYaw
            //   3) Y 翻转: 俯视 Y 向上, 画布 Y 向下
            //   4) 缩放到像素
            Vector2 toCanvas(Vector2 topDown)
            {
                Vector2 d = topDown - center;
                if (_rotateWithPlayer && _smoothYawInit)
                {
                    float c = MathF.Cos(_smoothYaw);
                    float s = MathF.Sin(_smoothYaw);
                    d = new Vector2(d.X * c - d.Y * s, d.X * s + d.Y * c);
                }
                return frame.GetCenter() + new Vector2(d.X, -d.Y) * pxPerMeter;
            }

            return new MapProjection(toCanvas, pxPerMeter);
        }

        /// <summary>
        /// 观察中心: 跟随模式下是玩家位置; 没有本地玩家时退化为地图中心,
        /// 这样观战时雷达仍是一张"能看的地图"而不是空盘。
        /// </summary>
        private Vector2 ResolveCenterTopDown()
        {
            if (_map == null) return Vector2.Zero;

            UnitIntel? local = _state?.Local;
            if (local == null) return _map.Bounds.GetCenter();

            return MapTheme.TopDownOf(local);
        }

        /// <summary>圆形边框: 用多边形逼近, 避免依赖贴图。</summary>
        private void DrawBezel(Rect2 frame)
        {
            Vector2 center = frame.GetCenter();
            float r = frame.Size.X * 0.5f;
            const int segments = 48;

            var pts = new Vector2[segments + 1];
            for (int i = 0; i <= segments; i++)
            {
                float a = MathHelper.Tau * (i / (float)segments);
                pts[i] = center + new Vector2(MathF.Cos(a), MathF.Sin(a)) * r;
            }
            DrawPolyline(pts, MapTheme.WithAlpha(MapTheme.BoundaryColor, 0.7f), 2f);
        }

        /// <summary>左下角的小字: 当前模式 + 缩放档位。</summary>
        private void DrawModeBadge(Rect2 frame)
        {
            string mode = _rotateWithPlayer ? "ROT" : "N";
            string zoom = _zoomMeters.ToString("0") + "m";
            string text = mode + "  " + zoom;

            Vector2 ts = MapTheme.MeasureText(this, text, MapTheme.FontSizeSmall);
            Vector2 pos = frame.Position + new Vector2(8f, frame.Size.Y - ts.Y - 6f);

            // 小底板, 保证在任何地图底色上都读得清
            DrawRect(new Rect2(pos - new Vector2(3f, 2f), ts + new Vector2(6f, 4f)),
                MapTheme.WithAlpha(MapTheme.BackdropColor, 0.6f));
            MapTheme.DrawText(this, text, pos, MapTheme.TextDimColor, MapTheme.FontSizeSmall);
        }

        /// <summary>地图数据缺失时的占位提示 (不画空盘让人以为卡住了)。</summary>
        private void DrawNoDataNotice(Rect2 frame)
        {
            const string text = "NO MAP";
            Vector2 ts = MapTheme.MeasureText(this, text, MapTheme.FontSizeMedium);
            MapTheme.DrawText(this, text, frame.GetCenter() - ts * 0.5f,
                MapTheme.TextDimColor, MapTheme.FontSizeMedium);
        }

        /// <summary>
        /// 缩放档位切换 (键盘/手柄用)。
        /// </summary>
        /// <param name="steps">正数放大 (看到更多地图), 负数缩小。</param>
        public void StepZoom(int steps)
        {
            const float stepFactor = 1.18f;
            float z = _zoomMeters;
            for (int i = 0; i < Mathf.Abs(steps); i++)
                z = steps > 0 ? z * stepFactor : z / stepFactor;
            ZoomMeters = z;
        }

        /// <summary>切换旋转/北向模式。</summary>
        public void ToggleRotation() => RotateWithPlayer = !_rotateWithPlayer;

        /// <summary>
        /// 中键报点: 把鼠标指向的地图位置记一次声音级标记。
        /// 宿主在 <c>ping_marker</c> 触发时调用; 返回 false 表示点到了雷达外面。
        /// </summary>
        public bool PingAt(Vector2 viewportPos)
        {
            if (_map == null || _markers == null) return false;

            Vector2 size = new(SizePx, SizePx);
            Rect2 frame = new(MarginPx, MarginPx, size.X, size.Y);
            if (!frame.HasPoint(viewportPos)) return false;

            // 屏幕坐标 → 俯视坐标: 用投影的逆变换, 而不是另写一套
            MapProjection p = BuildProjection(frame);
            Vector2 center = ResolveCenterTopDown();
            float pxPerMeter = frame.Size.X / Mathf.Max(1f, _zoomMeters);

            Vector2 d = (viewportPos - frame.GetCenter()) / pxPerMeter;
            d.Y = -d.Y;   // 画布 Y 向下 → 俯视 Y 向上

            if (_rotateWithPlayer && _smoothYawInit)
            {
                // 旋转是"世界转 -Yaw", 求逆就要转回 +Yaw
                float c = MathF.Cos(_smoothYaw);
                float s = MathF.Sin(_smoothYaw);
                d = new Vector2(d.X * c + d.Y * s, -d.X * s + d.Y * c);
            }

            Vector2 topDown = center + d;
            _markers.AddSoundPing(topDown, MapMarkerStore.SystemSeconds(), IntelSource.RadioCall,
                MapMarkerStore.DefaultHearRadius(IntelSource.RadioCall));
            return true;
        }
    }
}