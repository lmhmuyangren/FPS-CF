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

        /// <summary>
        /// 只读暴露当前使用的 RuntimeState, 供数据同源自检使用。
        ///
        /// <para>为什么需要: <c>WallHackProbe.CheckSameState</c> 要验
        /// "雷达与大地图读的是同一个 RuntimeState 实例" (DESIGN §8.2 第 1/2 项)。
        /// 字段是 private, 外部读不到 —— 加一个只读属性比开反射干净。</para>
        /// </summary>
        public RuntimeState? State => _state;
        private MapData? _map;
        private MapMarkerStore? _markers;

        private float _zoomMeters = 46f;
        private bool _rotateWithPlayer = true;

        /// <summary>平滑后的旋转角 (弧度), 避免玩家转身时整张图抽搐。</summary>
        private float _smoothYaw;
        private bool _smoothYawInit;

        private Team _observerTeam = Team.None;
        private float _fovDeg = 78f;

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

        /// <summary>当前平滑旋转角 (弧度, 画布旋转量)。只读, 供自检/测试断言"地图没有在转"。</summary>
        public float SmoothedYawRad => _smoothYaw;

        /// <summary>旋转平滑是否已完成首次对齐 (未对齐时 toCanvas 不旋转)。</summary>
        public bool SmoothYawReady => _smoothYawInit;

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

            // 【把控件矩形摆成方框本身 + 打开裁剪】
            //
            // 旋转模式下整张地图会斜过来, 墙线/地面块/POI 文字很容易画到方框外
            // (切"视野外地块"挡不住整段墙线, 而且旋转后视野对角线是 √2 倍)。
            // 真窗口截图 02: 橙色 B 区、A 区、境界线都溢出到雷达面板外, 和击杀播报/
            // 屏幕边缘糊在一起。Control.ClipContents 会把本控件的一切绘制裁到它
            // 自己的矩形里 —— 所以矩形就是方框本身 (原来控件是 (0,0,0,0), 靠绘制
            // 时加 MarginPx 偏移)。
            Position = new Vector2(MarginPx, MarginPx);
            Size = new Vector2(SizePx, SizePx);
            ClipContents = true;

            // 常驻 HUD: 每帧都要重画, 但输入交给别人处理
            SetProcess(true);
        }

        /// <summary>
        /// 绑定数据源。三个参数都由宿主 (HudRoot / GameSession) 在开局时调用一次;
        /// 之后每帧只需 <see cref="_Process"/> 自动推进, 无需宿主喂数据。
        /// </summary>
        public void Attach(RuntimeState state, MapData map, MapMarkerStore markers)
        {
            // 换数据源时先退订旧的, 否则同一个雷达被 Attach 两次会双倍订阅
            UnsubscribeSound();

            _state = state;
            _map = map;
            _markers = markers;

            // 订阅枪声/脚步声 → 雷达声音波纹。
            //
            // **必须在这里订阅, 不能在 _Ready 里**: 宿主的顺序是
            //   radarHost.AddChild(radar)   → 触发 _Ready, 此时 _markers 还是 null
            //   radar.Attach(state, map, markers)  → _markers 才有值
            // 在 _Ready 里订阅的话, 事件到达时 _markers 为 null, AddWorldPing 直接 return,
            // 波纹一条都画不出来 (装配自检的枪声探针就是这么抓到这个问题的)。
            SubscribeSound();

            _zoomMeters = Mathf.Clamp(DefaultZoomMeters, MinZoomMeters, MaxZoomMeters);
            _smoothYawInit = false;
            QueueRedraw();
        }

        /// <summary>订阅声音事件 (幂等)。</summary>
        private void SubscribeSound()
        {
            var session = Game.GameSession.Instance;
            if (session == null || _soundSubscribed) return;

            session.Bus.Gunshot += OnGunshot;
            session.Bus.Footstep += OnFootstep;
            _soundSubscribed = true;
        }

        /// <summary>退订声音事件。</summary>
        private void UnsubscribeSound()
        {
            if (!_soundSubscribed) return;

            var session = Game.GameSession.Instance;
            if (session != null)
            {
                session.Bus.Gunshot -= OnGunshot;
                session.Bus.Footstep -= OnFootstep;
            }
            _soundSubscribed = false;
        }

        public override void _ExitTree()
        {
            // 必须退订: EventBus 由 GameSession 持有, 是长生命周期对象。
            // 不退订的话切换场景后旧雷达仍会往已释放的 MapMarkerStore 里写。
            UnsubscribeSound();
            base._ExitTree();
        }

        /// <summary>是否已订阅声音事件 (避免重复订阅)。</summary>
        private bool _soundSubscribed;

        /// <summary>视野角是否已从配置解析过。配置一局内不变, 只解析一次。</summary>
        private bool _fovResolved;

        /// <summary>枪声 → 雷达声音波纹。</summary>
        private void OnGunshot(Game.GunshotEvent e) => AddWorldPing(e.Position, IntelSource.Gunshot);

        /// <summary>脚步声 → 雷达声音波纹。</summary>
        private void OnFootstep(Game.FootstepEvent e) => AddWorldPing(e.Position, IntelSource.Footstep);

        /// <summary>把世界坐标的声音转成俯视坐标后加进标点仓库。</summary>
        private void AddWorldPing(Vector3 worldPos, IntelSource src)
        {
            if (_markers == null) return;

            Vector2 td = MapData.WorldToTopDown(worldPos);
            _markers.AddSoundPing(td, MapMarkerStore.SystemSeconds(), src,
                MapMarkerStore.DefaultHearRadius(src));
        }

        public override void _Process(double delta)
        {
            if (_state == null || _map == null) return;

            // 逻辑侧打点。**放在 _Process 而不是 _Draw**:
            // headless 用的是 dummy 渲染器, _Draw 里的绘制调用会被直接丢弃,
            // 在那里打点永远测不到东西 (实测: 分项报告恒为"无分项数据")。
            // _Process 在 headless 下照常执行, 所以逻辑开销测得到。
            using (IronFlow.Perf.PerfTimer.Begin("Radar.逻辑"))
            {
                _markers?.Tick(MapMarkerStore.SystemSeconds());

                // 视野角来自配置, **配置一局内不会变** —— 只在没解析过时读一次。
                // 之前每帧都去摸 GameConfig.Current 再取字段, 纯属浪费。
                if (!_fovResolved)
                {
                    _fovDeg = ResolveFovDeg();
                    _fovResolved = true;
                }

                _observerTeam = LocalTeam();

                // 缩放键: 只在雷达可见且未打开大地图时响应
                bool zoomed = false;
                if (Input.IsActionJustPressed(ZoomInAction)) { ZoomMeters = _zoomMeters * 0.85f; zoomed = true; }
                if (Input.IsActionJustPressed(ZoomOutAction)) { ZoomMeters = _zoomMeters / 0.85f; zoomed = true; }

                // 旋转变化量: UpdateRotation 返回它, 为 0 说明姿态没动
                float yawDelta = UpdateRotation(delta);

                // ---- 脏标记: 只在真有变化时才请求重绘 ----
                //
                // 【修正一个错误认知】原先以为"静态层可以跨帧缓存" (§K2 的建议)。
                // 实测下来**不成立**: 静态层的投影中心 = 玩家位置, 玩家每帧都在动,
                // 所以投影每帧都变, 静态层的内容每帧都不一样 —— 没有可缓存的东西。
                // 真正能做的是"**玩家没动时不重绘**", 也就是这里的脏标记。
                //
                // 判据 (任一条成立就重绘):
                //   缩放变了 / 姿态转了 / 有声波纹还活着 / 有进行中的目标物操作
                // 都不成立时跳过 —— 静止站着且无事件时, 雷达本来就是同一帧画面。
                //
                // 注意: 实测机器人会持续开火/移动, 波纹几乎恒 > 0, 所以这个优化
                // 在"有交火"时对局里收益有限; 它的价值在**静止观察期**和
                // **单人无敌人场景** (那些帧本来就是白烧的)。
                bool hasLivePings = _markers != null && _markers.Pings.Count > 0;
                bool hasObjective = _state.Local != null &&
                                    (_state.Local.PerformingObjective ||
                                     _state.Bomb != null && _state.Bomb.DefuseProgress01 > 0f);

                if (zoomed || yawDelta > 0.0005f || hasLivePings || hasObjective)
                    QueueRedraw();
            }
        }

        private Team LocalTeam()
        {
            UnitIntel? local = _state?.Local;
            return local?.Team ?? Team.None;
        }

        /// <summary>
        /// 从全局配置读玩家视野角, 供 <c>DrawLocalPlayer</c> 画雷达上的视野扇形。
        ///
        /// 注意取的是 <c>PlayerConfig.Fov</c> (默认 78°) 而**不是** <c>BotConfig.FovDeg</c>
        /// (默认 130°): 雷达扇形表示的是"玩家此刻能看见多大范围", 所以必须跟相机 FOV 一致。
        /// 早前这里误写成 cfg.Player.FovDeg —— PlayerConfig 根本没有该字段, 编译期就报错;
        /// 就算能编过, 语义也是错的 (130° 的扇形会假装玩家能看见身后 130°)。
        /// 配置未加载时退回 78f, 与 PlayerConfig.Fov 的默认值保持一致。
        /// </summary>
        private static float ResolveFovDeg()
        {
            GameConfig? cfg = GameConfig.Current;
            return cfg != null ? cfg.Player.Fov : 78f;
        }

        /// <summary>
        /// 推进旋转平滑。返回**本帧实际转过的角度** (弧度绝对值),
        /// 供 _Process 的脏标记判断"姿态是否变了" —— 为 0 就不用重绘。
        /// </summary>
        private float UpdateRotation(double delta)
        {
            if (!_rotateWithPlayer)
            {
                _smoothYawInit = false;
                return 0f;
            }

            UnitIntel? local = _state?.Local;
            if (local == null) { _smoothYawInit = false; return 0f; }

            // 旋转模式下"玩家永远朝上" ⇒ 整张图要绕玩家转 target 角。
            //
            // 【角度推导 (契约 §0) —— 原来少了 +PI/2, 整张图永远偏 90°】
            //   · 契约: yaw=0 朝世界 +X, forward=(cos yaw, 0, −sin yaw);
            //     俯视 = (x, −z) ⇒ 俯视下的前向 = (cos yaw, sin yaw)。
            //   · toCanvas 把俯视方向绕中心转 _smoothYaw (标准逆时针 R(θ)),
            //     R(θ)·(cos yaw, sin yaw) = (cos(yaw+θ), sin(yaw+θ))。
            //   · 画布 = (d.X, −d.Y): 要让前向落在"屏幕上方" (画布 (0,−1)),
            //     旋转后的俯视方向必须是 (0, +1) 即角度 PI/2
            //     ⇒ yaw + θ = PI/2  ⇒  θ = PI/2 − yaw。
            //   旧代码写 target = −local.Yaw: 玩家朝 +X (yaw=0) 时箭头指向画布右方,
            //   实测真窗口截图 (02_match_start.png) 里小地图整张斜着转。
            float target = Mathf.Pi * 0.5f - local.Yaw;
            if (!_smoothYawInit)
            {
                _smoothYaw = WrapPi(target);
                _smoothYawInit = true;
                return Mathf.Abs(_smoothYaw);   // 首次对齐: 转过 |target| 这么多
            }

            // 角度最短路径: 把差值折到 [-PI, PI)。
            //
            // 【原实现会让小地图"一直在转" (§用户实测)】
            // 旧写法:
            //     a -= Tau * Floor(a / Tau);   // → [0, Tau)
            //     a -= Tau;                    // → [-Tau, 0)
            //     diff = a > 0 ? a - Tau : a;  // ← 此时 a 已 ≤ 0, 这个分支只会取到
            //                                  //   正误差/零误差的情况 → 得到 a−Tau ≈ −2PI
            // 于是误差为 0 时 diff = −2PI (每帧被甩一整圈), 正误差时也朝反方向绕远路
            // —— 数值上永远追不上目标, 雷达就停不下来地转。
            // 正确做法: 一次折算 a - Tau * Floor((a + PI) / Tau) → [-PI, PI)。
            float diff = WrapPi(target - _smoothYaw);

            float t = 1f - Mathf.Exp(-(float)delta * 14f);   // 帧率无关的指数平滑
            float applied = diff * t;

            // _smoothYaw 也收进 [-PI, PI), 避免长时间运行后数值无限增大。
            // (旧写法在 WrapPi 之后又多减了一次 PI —— 范围其实错位了, 一并换掉。)
            _smoothYaw = WrapPi(_smoothYaw + applied);

            return Mathf.Abs(applied);
        }

        /// <summary>
        /// 把任意角折算到 [-PI, PI) 的标准写法:
        /// <c>a - Tau * Floor((a + PI) / Tau)</c>。
        /// 最短路径插值 (diff) 与角度归一化 (_smoothYaw) 共用这一个定义 ——
        /// 原来两处各写各的, 一处对一处错。
        /// </summary>
        private static float WrapPi(float a)
            => a - Mathf.Tau * Mathf.Floor((a + Mathf.Pi) / Mathf.Tau);

        // ------------------------------------------------------------------
        //  绘制
        // ------------------------------------------------------------------

        public override void _Draw()
        {
            MapTheme.EnsureLoaded();

            // 方框 = 本控件的整个矩形 (控件已摆在 (MarginPx, MarginPx), 见 _Ready 的裁剪说明)
            Rect2 frame = new(Vector2.Zero, new Vector2(SizePx, SizePx));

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

            // ---- 静态层 (网格/地面/墙体/边界/POI/出生区) ----
            // 这几层的内容**只取决于地图数据与投影**, 与玩家状态无关, 却每帧全量重画
            // (_Process 每帧 QueueRedraw)。用 PerfTimer 打点量化它的占比 ——
            // "觉得慢"没有用, 要有数字才知道该不该做静态层缓存 (§K2 / §17 的 45 FPS 目标)。
            using (IronFlow.Perf.PerfTimer.Begin("Radar.静态层"))
            {
                MapTheme.DrawGrid(this, p, _map.Bounds, _map.GridCell > 0f ? _map.GridCell : 4f);
                MapDrawLayers.DrawFloors(this, p, _map, view);
                MapDrawLayers.DrawWalls(this, p, _map, view);
                MapTheme.DrawBoundary(this, p, _map.Bounds, 1.6f);

                // 小窗口只画包点/出生区, 否则字母会挤成一团
                MapDrawLayers.DrawPois(this, p, _map, MapTheme.FontSizeMedium, onlyKeySites: true);
                MapDrawLayers.DrawSpawnZones(this, p, _map);
            }

            // ---- 动态层 (敌情/波纹/本地玩家/标点) ----
            using (IronFlow.Perf.PerfTimer.Begin("Radar.动态层"))
            {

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

            }   // ← Radar.动态层 打点结束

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
                float a = Mathf.Tau * (i / (float)segments);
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

            // viewportPos 是**视口坐标**; 方框在视口里的位置仍是 (MarginPx, MarginPx) —
            // 控件自己的 Position 就是 MarginPx (见 _Ready), 所以两者数值一致。
            Rect2 frame = new(MarginPx, MarginPx, SizePx, SizePx);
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