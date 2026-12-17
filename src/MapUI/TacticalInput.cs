using Godot;
using System;
using System.Collections.Generic;
using System.Text;
using IronFlow.Core;

namespace IronFlow.MapUI
{
    /// <summary>
    /// 战术大地图的输入处理: 缩放、平移、标点、路线绘制、面板开关。
    ///
    /// 为什么单独一个文件而不是塞进 <see cref="TacticalMapView"/>:
    /// 大地图的交互逻辑 (拖拽状态机 + 文本输入 + 命中判定) 和绘制逻辑是两套完全不同的
    /// 关注点, 混在一个文件里很快就顶到 2000 行上限 (契约 §4)。
    ///
    /// 按键策略 (契约禁止本模块改 project.godot):
    /// <list type="bullet">
    ///   <item><c>toggle_map</c> (M) 属于项目输入映射, 由宿主统一处理。</item>
    ///   <item>其余快捷键 (V / C / L / R / H / Enter / Esc) 用物理键码直接判定,
    ///         并在 <see cref="TacticalKeys"/> 里集中给出显示标签, 保证提示与实键不写岔。</item>
    /// </list>
    ///
    /// 所有输入都走 <see cref="TacticalMapView"/> 的 <c>_GuiInput</c> /
    /// <c>_UnhandledKeyInput</c> 事件流, 不在 <c>_Process</c> 里轮询按键 ——
    /// 轮询会漏掉"同一帧内按下又抬起"的短按。
    /// </summary>
    internal sealed class TacticalInput
    {
        // 物理键码 (与 project.godot 里已有的 physical_keycode 同一套数值体系)
        private const Key KeyV = Key.V;
        private const Key KeyC = Key.C;
        private const Key KeyL = Key.L;
        private const Key KeyR = Key.R;
        private const Key KeyH = Key.H;
        private const Key KeyEnter = Key.Enter;
        private const Key KeyKpEnter = Key.KpEnter;
        private const Key KeyEscape = Key.Escape;
        private const Key KeyBackspace = Key.Backspace;

        /// <summary>拖拽平移的最小触发距离 (像素), 避免点击被误判成拖拽。</summary>
        private const float DragThresholdPx = 4f;

        /// <summary>滚轮一格对应的缩放系数 (小于 1 = 放大)。</summary>
        private const float ZoomStepFactor = 0.88f;

        /// <summary>路线名最大长度 (字符)。</summary>
        private const int MaxRouteNameChars = 24;

        private readonly TacticalMapView _view;

        // 拖拽状态
        private bool _dragging;
        private Vector2 _dragStartCanvas;
        private Vector2 _dragStartCenter;
        private bool _dragMoved;

        // 文本输入缓冲 (路线命名)
        private readonly StringBuilder _pendingName = new();
        private bool _naming;

        /// <summary>共享时钟 (秒), 供绘制层的闪烁相位使用。</summary>
        public static float ClockSeconds { get; private set; }

        public TacticalInput(TacticalMapView view) => _view = view;

        /// <summary>当前正在输入的路线名 (null = 未在输入)。</summary>
        public string? PendingName => _naming ? _pendingName.ToString() : null;

        /// <summary>是否处于路线命名状态。</summary>
        public bool IsNaming => _naming;

        /// <summary>是否正在拖拽平移。</summary>
        public bool IsDragging => _dragging;

        /// <summary>由视图每帧调用, 统一时间轴。</summary>
        public void SetClock(float now) => ClockSeconds = now;

        // ------------------------------------------------------------------
        //  鼠标事件入口 (由 TacticalMapView._GuiInput 调用)
        // ------------------------------------------------------------------

        /// <summary>
        /// 处理一次鼠标按下/释放。
        /// </summary>
        /// <param name="ev">鼠标事件。</param>
        /// <param name="mapArea">地图绘图区矩形 (画布坐标)。</param>
        /// <param name="sidePanel">右侧栏矩形 (画布坐标)。</param>
        /// <returns>true = 事件已被大地图消费, 宿主不应再转给别的 UI。</returns>
        public bool HandleMouseButton(InputEventMouseButton ev, Rect2 mapArea, Rect2 sidePanel)
        {
            Vector2 pos = ev.Position;
            int btn = (int)ev.ButtonIndex;

            // 命名状态下不吃地图点击 (否则敲字时会误标点)
            if (_naming) return btn == (int)MouseButton.Left;

            // --- 滚轮: 以光标为锚点缩放 ---
            if (btn == (int)MouseButton.WheelUp || btn == (int)MouseButton.WheelDown)
            {
                if (!mapArea.HasPoint(pos)) return false;
                ApplyZoomAt(pos, ev.Pressed ? ZoomStepFactor : 1f / ZoomStepFactor, mapArea);
                return true;
            }

            if (ev.Pressed) return HandlePress(btn, pos, mapArea, sidePanel);
            return HandleRelease(btn, pos, mapArea);
        }

        private bool HandlePress(int btn, Vector2 pos, Rect2 mapArea, Rect2 sidePanel)
        {
            // 侧栏优先: 侧栏里的点击不该穿透到地图上标点
            if (sidePanel.HasPoint(pos)) return HandleSidePanelClick(pos, sidePanel);

            if (!mapArea.HasPoint(pos)) return false;

            Vector2 topDown = _view.ScreenToMap(pos);

            if (btn == (int)MouseButton.Left)
            {
                if (_view.RouteMode) { AppendRoutePoint(topDown); return true; }
                _view.PlaceMarkerAt(topDown);
                return true;
            }

            if (btn == (int)MouseButton.Right)
            {
                // 右键: 先尝试清除附近标点; 附近没有就开始拖拽平移
                if (_view.ClearMarkerNear(topDown)) return true;
                BeginPan(pos);
                return false;   // 交给拖拽
            }

            if (btn == (int)MouseButton.Middle)
            {
                BeginPan(pos);
                return false;
            }

            return false;
        }

        private bool HandleRelease(int btn, Vector2 pos, Rect2 mapArea)
        {
            if (btn != (int)MouseButton.Right && btn != (int)MouseButton.Middle) return false;
            return EndPan(mapArea);
        }

        /// <summary>
        /// 每帧推进拖拽状态 (放在这里而不是事件里, 因为拖拽要跟随鼠标连续移动)。
        /// </summary>
        public void UpdateDrag(Rect2 mapArea)
        {
            if (!_dragging) return;

            Vector2 now = _view.MouseCanvas;
            Vector2 d = now - _dragStartCanvas;
            if (d.Length() > DragThresholdPx) _dragMoved = true;
            if (!_dragMoved) return;

            // 拖拽方向与地图移动方向相反: 是"抓住地图拖", 不是"拖视角"
            _view.SetCenterTopDown(_dragStartCenter - d / _view.PixelsPerMeter);
            _view.ClampView(mapArea);
        }

        private void BeginPan(Vector2 mouseCanvas)
        {
            _dragging = true;
            _dragMoved = false;
            _dragStartCanvas = mouseCanvas;
            _dragStartCenter = _view.CenterTopDown;
        }

        private bool EndPan(Rect2 mapArea)
        {
            if (!_dragging) return false;

            bool wasDrag = _dragMoved;
            _dragging = false;
            _dragMoved = false;
            _ = mapArea;
            return wasDrag;
        }

        /// <summary>以光标为锚点缩放。</summary>
        public void ApplyZoomAt(Vector2 anchorCanvas, float factor, Rect2 mapArea)
        {
            if (Mathf.IsZeroApprox(factor)) return;

            Vector2 before = _view.ScreenToMap(anchorCanvas);

            float z = _view.ZoomMeters;
            _view.ZoomMeters = factor < 1f ? z * factor : z / factor;

            // 缩放后同一屏幕点应仍对应同一地图点 ⇒ 由偏差反推新中心
            Vector2 after = _view.ScreenToMap(anchorCanvas);
            _view.PanBy(after - before);
            _view.ClampView(mapArea);
        }

        // ------------------------------------------------------------------
        //  侧栏命中
        // ------------------------------------------------------------------

        /// <summary>
        /// 侧栏路线行命中判定。返回被点中的路线 (null = 没点中)。
        /// 行内最右侧 20px 是"清除"按钮, 其余位置是"选中/收起"。
        /// </summary>
        public DrawnRoute? HitTestRouteRow(Vector2 mouseCanvas, Rect2 sidePanel,
            IReadOnlyList<DrawnRoute> routes)
        {
            if (!sidePanel.HasPoint(mouseCanvas)) return null;

            const float rowH = TacticalDrawLayers.RouteRowHeight;
            float y = sidePanel.Position.Y + TacticalDrawLayers.PanelPadding
                      + TacticalDrawLayers.TitleHeight;

            for (int i = 0; i < routes.Count; i++)
            {
                Rect2 row = new(sidePanel.Position.X + TacticalDrawLayers.PanelPadding - 4f,
                    y - 3f, new Vector2(sidePanel.Size.X - TacticalDrawLayers.PanelPadding * 2f + 8f, rowH));

                if (row.HasPoint(mouseCanvas)) return routes[i];
                y += rowH;
            }
            return null;
        }

        /// <summary>侧栏点击: 点中路线行即清除该条路线。</summary>
        public bool HandleSidePanelClick(Vector2 mouseCanvas, Rect2 sidePanel)
        {
            MapMarkerStore? store = _view.Markers;
            if (store == null) return false;

            DrawnRoute? hit = HitTestRouteRow(mouseCanvas, sidePanel, store.Routes);
            if (hit == null) return false;

            store.ClearRoute(hit);
            return true;
        }

        // ------------------------------------------------------------------
        //  键盘事件入口 (由 TacticalMapView._UnhandledKeyInput 调用)
        // ------------------------------------------------------------------

        /// <summary>
        /// 处理一次键盘按下。
        /// </summary>
        /// <param name="ev">键盘事件 (只在 <c>Pressed</c> 时调用)。</param>
        /// <param name="mapArea">地图绘图区矩形。</param>
        /// <returns>true = 事件已消费。</returns>
        public bool HandleKey(InputEventKey ev, Rect2 mapArea)
        {
            // --- 命名状态: 只吃字符键 / 退格 / 回车 / Esc ---
            if (_naming)
            {
                switch (ev.Keycode)
                {
                    case KeyEnter:
                    case KeyKpEnter:
                        FinishNaming();
                        return true;
                    case KeyEscape:
                        CancelNaming();
                        return true;
                    case KeyBackspace:
                        if (_pendingName.Length > 0) _pendingName.Length--;
                        return true;
                }

                // Unicode 走字符通道 (能正确处理中文输入法)
                if (ev.Unicode != 0) return FeedKeyChar(((char)ev.Unicode).ToString());
                return false;
            }

            switch (ev.Keycode)
            {
                case KeyV:
                    _view.ToggleRouteMode();
                    return true;

                case KeyL:
                    _view.ShowLegend = !_view.ShowLegend;
                    return true;

                case KeyH:
                    _view.ToggleTeammateHighlight();
                    return true;

                case KeyR:
                    _view.ResetView(mapArea);
                    return true;

                case KeyC:
                    _view.ClearAllMarkers();
                    return true;

                case KeyEnter:
                case KeyKpEnter:
                    FinishRouteOrNaming();
                    return true;

                case KeyEscape:
                    if (_view.RouteMode) { _view.CancelRoute(); return true; }
                    _view.Close();
                    return true;
            }

            return false;
        }

        // ------------------------------------------------------------------
        //  路线绘制状态机
        // ------------------------------------------------------------------

        private void AppendRoutePoint(Vector2 topDown)
        {
            MapMarkerStore? store = _view.Markers;
            if (store == null) return;

            DrawnRoute? drawing = store.DrawingRoute;
            if (drawing == null)
            {
                drawing = store.BeginRoute();
                BeginNaming();     // 一开始画就进入命名态, 收尾时直接填名字
            }

            store.AppendRoutePoint(drawing, topDown);
        }

        private void FinishRouteOrNaming()
        {
            if (_naming) FinishNaming();
            else _view.Markers?.CancelDrawingRoute();
        }

        /// <summary>进入命名状态。</summary>
        public void BeginNaming()
        {
            _naming = true;
            _pendingName.Clear();
        }

        /// <summary>结束命名并提交路线名 (空名则用默认名)。</summary>
        public void FinishNaming()
        {
            if (!_naming) return;

            MapMarkerStore? store = _view.Markers;
            DrawnRoute? drawing = store?.DrawingRoute;

            string name = _pendingName.ToString().Trim();
            if (store != null && drawing != null)
                store.FinishRoute(drawing, name.Length > 0 ? name : null);

            _naming = false;
            _pendingName.Clear();
            _view.EndNaming();
        }

        /// <summary>取消命名并丢弃正在画的路线。</summary>
        public void CancelNaming()
        {
            if (!_naming) return;

            _view.Markers?.CancelDrawingRoute();
            _naming = false;
            _pendingName.Clear();
            _view.EndNaming();
        }

        /// <summary>
        /// 由视图的 <c>_UnhandledKeyInput</c> 调用: 把字符喂给命名缓冲。
        /// 走事件而不是轮询键码, 中文输入法也能正常工作。
        /// </summary>
        public bool FeedKeyChar(string? ch)
        {
            if (!_naming || string.IsNullOrEmpty(ch)) return false;

            foreach (char c in ch)
            {
                if (c < ' ' || c == '\x7f') return true;   // 控制键: 吞掉但不写入
                if (_pendingName.Length >= MaxRouteNameChars) return true;
                _pendingName.Append(c);
            }
            return true;
        }
    }
}