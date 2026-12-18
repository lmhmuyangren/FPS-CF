using Godot;
using System;
using System.Collections.Generic;
using IronFlow.Core;
using IronFlow.Game;

namespace IronFlow.MapUI
{
    /// <summary>
    /// 战术大地图: <c>toggle_map</c> (M) 打开的全屏覆盖层。
    ///
    /// 与 <see cref="RadarView"/> 的关系是"同一份数据、同一套原语、不同相机":
    /// <list type="bullet">
    ///   <item>数据源: 同一个 <see cref="RuntimeState"/> 实例 (不是副本)。</item>
    ///   <item>绘制原语: 同一个 <see cref="MapTheme"/> + 同一组 <see cref="MapDrawLayers"/>。</item>
    ///   <item>瞬时情报: 同一个 <see cref="MapMarkerStore"/> (标点/路线/声音两边都看得到)。</item>
    ///   <item>唯一区别: 这里有缩放/平移/标点/路线/图例, 雷达没有。</item>
    /// </list>
    ///
    /// 打开地图**不冻结世界** —— 见 <see cref="ShouldFreezeWorld"/>。
    /// </summary>
    public partial class TacticalMapView : Control
    {
        // ------------------------------------------------------------------
        //  可调参数
        // ------------------------------------------------------------------

        /// <summary>默认缩放: 整幅地图的宽占屏幕宽度的比例 (1 = 刚好铺满)。</summary>
        [Export] public float FitZoomFactor { get; set; } = 0.92f;

        /// <summary>缩放范围 (米, viewport 横向覆盖量)。</summary>
        [Export] public float MinZoomMeters { get; set; } = 12f;

        [Export] public float MaxZoomMeters { get; set; } = 260f;

        /// <summary>整体不透明度 (0..1)。</summary>
        [Export] public float Opacity { get; set; } = 0.96f;

        /// <summary>是否默认显示图例。</summary>
        [Export] public bool ShowLegendOnOpen { get; set; } = true;

        // ------------------------------------------------------------------
        //  数据源
        // ------------------------------------------------------------------

        private RuntimeState? _state;

        /// <summary>只读暴露当前使用的 RuntimeState, 供数据同源自检使用 (同 RadarView.State)。</summary>
        public RuntimeState? State => _state;
        private MapData? _map;
        private MapMarkerStore? _markers;
        private TacticalInput? _input;

        // 相机
        private Vector2 _center = Vector2.Zero;
        private float _zoomMeters = 64f;
        private bool _viewInitialized;

        // UI 状态
        private bool _open;
        private bool _routeMode;
        private bool _showLegend = true;
        private bool _naming;
        private List<LegendEntry>? _legend;

        private float _fovDeg = 78f;

        // ------------------------------------------------------------------
        //  公开状态
        // ------------------------------------------------------------------

        /// <summary>
        /// 打开大地图**不应该**冻结世界。
        ///
        /// 这不是"暂时这样", 而是设计约束: 联机模式下暂停世界等于让对手白打,
        /// 单机模式下也会把 AI 计时器一起冻住, 导致打开地图期间回合计时错乱。
        /// 需要暂停时应该由"菜单/暂停界面"负责, 而不是地图界面。
        /// </summary>
        public bool ShouldFreezeWorld => false;

        /// <summary>大地图当前是否打开。</summary>
        public bool IsOpen => _open;

        /// <summary>
        /// 打开/关闭大地图。设为 false 会同时退出路线模式并放弃半成品路线,
        /// 避免"下次打开还挂着上次没画完的线"。
        /// </summary>
        public bool Visible2
        {
            get => _open;
            set
            {
                if (value == _open) return;
                if (value) Open();
                else Close();
            }
        }

        /// <summary>是否处于路线绘制模式。</summary>
        public bool RouteMode
        {
            get => _routeMode;
            set
            {
                if (value == _routeMode) return;
                _routeMode = value;
                if (!_routeMode) CancelRoute();
                QueueRedraw();
            }
        }

        /// <summary>是否显示图例面板。</summary>
        public bool ShowLegend
        {
            get => _showLegend;
            set { _showLegend = value; QueueRedraw(); }
        }

        /// <summary>共享情报仓库 (只读引用, 便于宿主直接读写)。</summary>
        public MapMarkerStore? Markers => _markers;

        /// <summary>当前缩放 (viewport 横向覆盖的米数)。</summary>
        public float ZoomMeters
        {
            get => _zoomMeters;
            set
            {
                float lo = Mathf.Min(MinZoomMeters, MaxZoomMeters);
                float hi = Mathf.Max(MinZoomMeters, MaxZoomMeters);
                _zoomMeters = Mathf.Clamp(value, lo, hi);
                QueueRedraw();
            }
        }

        /// <summary>当前视图中心 (俯视米)。</summary>
        public Vector2 CenterTopDown => _center;

        /// <summary>当前投影下的"1 米 = 多少像素"。</summary>
        public float PixelsPerMeter => _map == null
            ? 1f
            : MapArea().Size.X / Mathf.Max(1f, _zoomMeters);

        // ------------------------------------------------------------------
        //  生命周期
        // ------------------------------------------------------------------

        public override void _Ready()
        {
            MapTheme.EnsureLoaded();

            _input = new TacticalInput(this);
            _showLegend = ShowLegendOnOpen;
            _fovDeg = ResolveFovDeg();

            // 全屏覆盖层: 要吃鼠标, 否则点不到标点
            MouseFilter = MouseFilterEnum.Stop;
            Visible = false;

            // 常驻处理: 需要每帧推进共享时钟与拖拽
            SetProcess(true);
        }

        /// <summary>
        /// 绑定数据源。宿主 (HudRoot / GameSession) 在开局调用一次即可,
        /// 之后每帧无需喂数据 —— 视图自己读 <see cref="RuntimeState"/>。
        /// </summary>
        public void Attach(RuntimeState state, MapData map, MapMarkerStore markers)
        {
            _state = state;
            _map = map;
            _markers = markers;

            _legend = null;     // 换地图后图例要重建 (POI 集合可能不同)
            _viewInitialized = false;
            QueueRedraw();
        }

        public override void _Process(double delta)
        {
            if (!_open) return;

            _fovDeg = ResolveFovDeg();
            _markers?.Tick(MapMarkerStore.SystemSeconds());
            _input?.UpdateDrag(MapArea());

            QueueRedraw();
        }

        /// <summary>
        /// 玩家视野角 (取 <c>PlayerConfig.Fov</c>, 默认 78°), 用于画大地图上的视野扇形。
        /// 不是 <c>BotConfig.FovDeg</c> —— 那个 130° 是机器人的感知角, 与玩家相机视野无关。
        /// 与 RadarView.ResolveFovDeg 保持同源, 保证小地图和大地图的扇形一致。
        /// </summary>
        private static float ResolveFovDeg()
        {
            GameConfig? cfg = GameConfig.Current;
            return cfg != null ? cfg.Player.Fov : 78f;
        }

        // ------------------------------------------------------------------
        //  开关
        // ------------------------------------------------------------------

        /// <summary>切换打开/关闭 (绑定 <c>toggle_map</c>)。</summary>
        public void Toggle()
        {
            if (_open) Close();
            else Open();
        }

        /// <summary>打开大地图。会把视图居中到本地玩家 (没有则地图中心)。</summary>
        public void Open()
        {
            _open = true;
            Visible = true;
            ShowLegend = ShowLegendOnOpen;

            if (!_viewInitialized) ResetView(MapArea());
            else CenterOnLocalPlayer();

            QueueRedraw();
        }

        /// <summary>关闭大地图, 并退出路线模式。</summary>
        public void Close()
        {
            _open = false;
            RouteMode = false;
            _naming = false;
            Visible = false;
            QueueRedraw();
        }

        /// <summary>重置视角: 缩放到"整图刚好铺满"并居中。</summary>
        public void ResetView(Rect2 area)
        {
            if (_map == null) { _viewInitialized = true; return; }

            // 【"整图刚好铺满"必须同时照顾纵向 —— 原来只按 Bounds.Size.X 算】
            //
            // zoom 的语义是"视口横向覆盖多少米"。地图区 (去掉右侧栏/顶栏) 的高宽比
            // 约 848/1300 = 0.65, 所以 zoom=64/0.92=69.6m 时纵向只看到 69.6×0.65=45.5m,
            // 而地图高 64m → 上下各被裁掉 ≈ 9m (真窗口截图 05: 左上角"56"被切掉半截,
            // 地图显示不全)。纵向装下整图需要 zoom ≥ Bounds.Size.Y × (宽/高)。
            float aspect = area.Size.Y > 0.1f ? area.Size.X / area.Size.Y : 1f;
            float needMeters = Mathf.Max(_map.Bounds.Size.X, _map.Bounds.Size.Y * aspect);
            _zoomMeters = Mathf.Clamp(
                needMeters / Mathf.Max(0.05f, FitZoomFactor),
                Mathf.Min(MinZoomMeters, MaxZoomMeters),
                Mathf.Max(MinZoomMeters, MaxZoomMeters));

            _center = CenterOnLocalPlayer();
            _viewInitialized = true;
            ClampView(area);
            QueueRedraw();
        }

        /// <summary>把视图中心移到本地玩家 (没有本地玩家则回到地图中心)。</summary>
        public Vector2 CenterOnLocalPlayer()
        {
            if (_map == null) return Vector2.Zero;

            UnitIntel? local = _state?.Local;
            Vector2 target = local == null
                ? _map.Bounds.GetCenter()
                : MapTheme.TopDownOf(local);

            SetCenterTopDown(target);
            return _center;
        }

        // ------------------------------------------------------------------
        //  相机操作 (供 TacticalInput 调用)
        // ------------------------------------------------------------------

        /// <summary>直接设置视图中心 (俯视米)。</summary>
        public void SetCenterTopDown(Vector2 center) => _center = center;

        /// <summary>按像素位移平移视图。</summary>
        public void PanBy(Vector2 canvasDelta)
        {
            float ppm = PixelsPerMeter;
            if (ppm <= 0f) return;
            _center += canvasDelta / ppm;
        }

        /// <summary>
        /// 把视图中心钳制在地图边界内 (允许略微出界, 否则边缘 POI 永远居中不了)。
        /// </summary>
        public void ClampView(Rect2 area)
        {
            if (_map == null) return;

            Rect2 b = _map.Bounds;
            if (b.Size.X <= 0f || b.Size.Y <= 0f) return;

            // 视野半径 (米)
            float halfW = _zoomMeters * 0.5f;
            float halfH = _zoomMeters * 0.5f * (area.Size.Y > 0.1f ? area.Size.Y / area.Size.X : 1f);

            // 地图比视野大 ⇒ 中心不能出界; 地图比视野小 ⇒ 直接居中
            float minX = b.Position.X + halfW, maxX = b.End.X - halfW;
            float minY = b.Position.Y + halfH, maxY = b.End.Y - halfH;

            _center = new Vector2(
                minX > maxX ? b.GetCenter().X : Mathf.Clamp(_center.X, minX, maxX),
                minY > maxY ? b.GetCenter().Y : Mathf.Clamp(_center.Y, minY, maxY));
        }

        /// <summary>屏幕 (画布) 坐标 → 俯视地图坐标 (米)。</summary>
        public Vector2 ScreenToMap(Vector2 canvasPos)
        {
            if (_map == null) return Vector2.Zero;

            Rect2 area = MapArea();
            float ppm = PixelsPerMeter;

            Vector2 d = (canvasPos - MapViewportCenter(area)) / ppm;
            return _center + new Vector2(d.X, -d.Y);   // 画布 Y 向下, 俯视 Y 向上
        }

        /// <summary>俯视地图坐标 (米) → 画布坐标。</summary>
        public Vector2 MapToScreen(Vector2 topDown)
        {
            if (_map == null) return Vector2.Zero;

            Rect2 area = MapArea();
            float ppm = PixelsPerMeter;

            Vector2 d = topDown - _center;
            return MapViewportCenter(area) + new Vector2(d.X, -d.Y) * ppm;
        }

        /// <summary>构造投影闭包。大地图固定北向、不旋转, 但投影闭包与雷达同构。</summary>
        private MapProjection BuildProjection(Rect2 area)
        {
            float ppm = PixelsPerMeter;
            Vector2 vc = MapViewportCenter(area);
            Vector2 center = _center;

            Vector2 toCanvas(Vector2 topDown)
            {
                Vector2 d = topDown - center;
                return vc + new Vector2(d.X, -d.Y) * ppm;
            }

            // 反向闭包: 标点/路线/光标坐标都要用它
            Vector2 toMap(Vector2 canvas)
            {
                Vector2 d = (canvas - vc) / ppm;
                return center + new Vector2(d.X, -d.Y);
            }

            return new MapProjection(toCanvas, ppm, toMap);
        }

        // ------------------------------------------------------------------
        //  布局
        // ------------------------------------------------------------------

        /// <summary>控件覆盖的整个视口区域。</summary>
        private Rect2 FullArea() => new(Vector2.Zero, GetViewportRect().Size);

        /// <summary>
        /// 地图绘图区 = 视口减去顶部条与右侧栏。
        /// 侧栏固定宽度, 保证路线列表永远有地方放。
        /// </summary>
        private Rect2 MapArea()
        {
            Rect2 full = FullArea();
            return new Rect2(full.Position + new Vector2(0f, TacticalDrawLayers.HeaderHeight),
                new Vector2(Mathf.Max(80f, full.Size.X - TacticalDrawLayers.SidePanelWidth),
                            Mathf.Max(80f, full.Size.Y - TacticalDrawLayers.HeaderHeight)));
        }

        /// <summary>右侧栏矩形。</summary>
        private Rect2 SidePanel()
        {
            Rect2 full = FullArea();
            float w = TacticalDrawLayers.SidePanelWidth;
            return new Rect2(new Vector2(full.End.X - w, TacticalDrawLayers.HeaderHeight),
                new Vector2(w, full.Size.Y - TacticalDrawLayers.HeaderHeight));
        }

        /// <summary>地图绘图区的视觉中心 (投影锚点)。</summary>
        private static Vector2 MapViewportCenter(Rect2 area) => area.GetCenter();

        // ------------------------------------------------------------------
        //  标点 / 路线 (供 TacticalInput 调用)
        // ------------------------------------------------------------------

        /// <summary>在给定俯视位置落一个标点。</summary>
        public void PlaceMarkerAt(Vector2 topDown)
        {
            _markers?.AddMarkerAt(topDown);
            QueueRedraw();
        }

        /// <summary>清除离 <paramref name="topDown"/> 最近的标点。</summary>
        public bool ClearMarkerNear(Vector2 topDown)
        {
            if (_markers == null) return false;
            bool removed = _markers.ClearNearestMarker(topDown, MarkerClearRadiusMeters) != null;
            if (removed) QueueRedraw();
            return removed;
        }

        /// <summary>"右键清除单个"的命中半径 (米)。</summary>
        public const float MarkerClearRadiusMeters = 3.5f;

        /// <summary>清除全部标点。</summary>
        public void ClearAllMarkers()
        {
            _markers?.ClearMarkers();
            QueueRedraw();
        }

        /// <summary>进入/退出路线绘制模式。</summary>
        public void ToggleRouteMode() => RouteMode = !RouteMode;

        /// <summary>取消正在绘制的路线。</summary>
        public void CancelRoute()
        {
            _markers?.CancelDrawingRoute();
            _naming = false;
            QueueRedraw();
        }

        /// <summary>收尾并命名当前路线。</summary>
        public void FinishRoute(string? label)
        {
            _markers?.FinishRoute(_markers.DrawingRoute, label);
            _naming = false;
            QueueRedraw();
        }

        /// <summary>进入命名状态 (由输入层触发)。</summary>
        public void BeginNaming() => _naming = true;

        /// <summary>退出命名状态 (由输入层触发)。</summary>
        public void EndNaming()
        {
            _naming = false;
            RouteMode = false;
            QueueRedraw();
        }

        /// <summary>切换队友高亮。</summary>
        public void ToggleTeammateHighlight()
        {
            if (_markers == null) return;
            _markers.HighlightTeammates = !_markers.HighlightTeammates;
            QueueRedraw();
        }

        // ------------------------------------------------------------------
        //  输入
        // ------------------------------------------------------------------

        /// <summary>
        /// 大地图要吃鼠标事件。这里只做分发, 具体逻辑在 <see cref="TacticalInput"/>。
        /// </summary>
        public override void _GuiInput(InputEvent @event)
        {
            if (!_open || _input == null) return;

            if (@event is InputEventMouseButton mb)
            {
                bool consumed = _input.HandleMouseButton(mb, MapArea(), SidePanel());
                if (consumed)
                {
                    GetViewport().SetInputAsHandled();
                    QueueRedraw();
                }
                return;
            }

            if (@event is InputEventMouseMotion) _input.UpdateDrag(MapArea());
        }

        /// <summary>
        /// 快捷键与路线命名输入。用 Unhandled 而不是普通 _Input,
        /// 这样 HUD 上的其它控件 (聊天框之类) 有机会先拿到输入。
        /// </summary>
        public override void _UnhandledKeyInput(InputEvent @event)
        {
            if (!_open || _input == null) return;

            if (@event is InputEventKey k)
            {
                if (k.Echo && k.Keycode is not (Key.Backspace)) return;   // 长按只允许退格连续删

                bool consumed = _input.HandleKey(k, MapArea());
                if (consumed)
                {
                    GetViewport().SetInputAsHandled();
                    QueueRedraw();
                }
            }
        }

        /// <summary>
        /// 宿主可以在这里把字符喂给路线命名框 (例如自定义输入法路径)。
        /// 默认路径已经由 <see cref="_UnhandledKeyInput"/> 的 <c>Unicode</c> 字段覆盖。
        /// </summary>
        public bool FeedRouteNameChar(string? ch) => _input != null && _input.FeedKeyChar(ch);

        // ------------------------------------------------------------------
        //  绘制
        // ------------------------------------------------------------------

        public override void _Draw()
        {
            MapTheme.EnsureLoaded();

            Rect2 full = FullArea();
            TacticalDrawLayers.DrawBackdrop(this, full);

            if (_map == null)
            {
                TacticalDrawLayers.DrawNoMapNotice(this, full);
                TacticalDrawLayers.DrawHeader(this, full, _state, "");
                return;
            }

            Rect2 area = MapArea();
            MapProjection p = BuildProjection(area);
            float now = _markers?.NowSeconds ?? 0f;

            // --- 静态底图 ---
            MapTheme.DrawGrid(this, p, _map.Bounds, _map.GridCell > 0f ? _map.GridCell : 4f);
            TacticalDrawLayers.DrawCoordinateLabels(this, p, _map.Bounds, area,
                _map.GridCell > 0f ? _map.GridCell : 4f);

            MapDrawLayers.DrawFloors(this, p, _map);
            MapDrawLayers.DrawWalls(this, p, _map);
            MapTheme.DrawBoundary(this, p, _map.Bounds, 2f);

            MapDrawLayers.DrawPois(this, p, _map, MapTheme.FontSizeLarge);
            MapDrawLayers.DrawSpawnZones(this, p, _map);
            MapDrawLayers.DrawPresetRoutes(this, p, _map);

            // --- 动态图层 (与雷达调的是同一批函数) ---
            if (_state != null && _markers != null)
            {
                Team observer = LocalTeam();
                MapDrawLayers.DrawSoundPings(this, p, _markers, now);
                MapDrawLayers.DrawUnits(this, p, _state, _markers, observer, now,
                    _state.LocalUnitId, MapTheme.UnitArrowSizePx, _markers.ShowTeammateSlots);
                MapDrawLayers.DrawBomb(this, p, _state.Bomb, now);
                MapDrawLayers.DrawLocalPlayer(this, p, _state, observer, _fovDeg);
                MapDrawLayers.DrawPlayerRoutes(this, p, _markers, now);

                if (_routeMode)
                    MapDrawLayers.DrawRoutePreview(this, p, _markers, ScreenToMap(MouseCanvas));
            }

            MapDrawLayers.DrawMarkers(this, p, _markers ?? new MapMarkerStore());

            // --- 外层 UI ---
            TacticalDrawLayers.DrawHeader(this, full, _state,
                _map.DisplayName.Length > 0 ? _map.DisplayName : _map.Id);

            Rect2 side = SidePanel();
            TacticalDrawLayers.DrawRoutesPanel(this, side,
                _markers?.Routes ?? Array.Empty<DrawnRoute>(),
                _markers?.DrawingRoute, _routeMode, _input?.PendingName ?? "", HintLines());

            if (_showLegend)
            {
                Vector2 legendOrigin = new(area.Position.X + 12f,
                    area.End.Y - LegendHeight() - 12f);
                TacticalDrawLayers.DrawLegendPanel(this, legendOrigin, GetLegend(),
                    side.Size.X - 24f);
            }

            TacticalDrawLayers.DrawZoomReadout(this,
                new Vector2(area.Position.X + 12f, area.End.Y - 26f), _zoomMeters, _map.Bounds.Size.X);

            TacticalDrawLayers.DrawModeStrip(this, full, _routeMode, _showLegend,
                _markers?.HighlightTeammates ?? true);

            // 光标读数只在鼠标真的落在地图区时才画
            if (area.HasPoint(MouseCanvas))
                TacticalDrawLayers.DrawCursorReadout(this, MouseCanvas, ScreenToMap(MouseCanvas),
                    _routeMode);
        }

        private Team LocalTeam()
        {
            UnitIntel? local = _state?.Local;
            return local?.Team ?? Team.None;
        }

        /// <summary>鼠标在画布上的位置。</summary>
        // internal 而不是 private: TacticalInput 是独立文件里的普通类 (不是嵌套类),
        // 它需要读这个坐标换算入口。private 会让它 CS0122。
        internal Vector2 MouseCanvas => GetViewport().GetMousePosition();

        /// <summary>图例高度估算 (行数 × 行高 + 内边距)。</summary>
        private float LegendHeight()
        {
            int rows = GetLegend().Count;
            return rows * 15f + 16f;
        }

        /// <summary>
        /// 图例条目。来自 <see cref="MapTheme.BuildLegend"/>, 也就是
        /// materials.yaml + poi_kinds + 队伍色的同一份数据 —— 图例因此不可能
        /// 与画面上实际出现的符号脱节。缓存到换图为止。
        /// </summary>
        private List<LegendEntry> GetLegend()
        {
            _legend ??= MapTheme.BuildLegend(includeUnits: true, includePresetRoutes: true);
            return _legend;
        }

        /// <summary>侧栏底部的操作提示。按键标签取自 <see cref="TacticalKeys"/>, 与实键同源。</summary>
        private IReadOnlyList<string> HintLines()
        {
            if (_routeMode)
            {
                return new[]
                {
                    "左键: 追加折线点",
                    TacticalKeys.FinishRouteKeyLabel + ": 命名并收尾",
                    TacticalKeys.CancelRouteKeyLabel + ": 放弃本条",
                    "右键拖拽: 平移   滚轮: 缩放",
                };
            }

            return new[]
            {
                "左键: 落标点   右键: 清除附近标点",
                TacticalKeys.RouteModeKeyLabel + ": 路线模式   " + TacticalKeys.ClearAllKeyLabel + ": 清除全部标点",
                TacticalKeys.LegendKeyLabel + ": 图例   " + TacticalKeys.HighlightKeyLabel + ": 队友高亮",
                TacticalKeys.ResetViewKeyLabel + ": 重置视角   M: 关闭",
            };
        }
    }
}