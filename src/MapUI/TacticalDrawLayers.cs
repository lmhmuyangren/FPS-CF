using Godot;
using System;
using System.Collections.Generic;
using IronFlow.Core;

namespace IronFlow.MapUI
{
    /// <summary>
    /// 战术大地图的"面板与装饰层"绘制: 顶部比分条、坐标标注、图例面板、路线侧栏、
    /// 缩放读数、光标十字。
    ///
    /// 与 <see cref="MapDrawLayers"/> 的分工: 那个文件画"地图上有什么", 这个文件画
    /// "地图外面的读数"。拆两个文件只是为了各自都不必逼近 2000 行上限 (契约 §4)。
    /// </summary>
    internal static class TacticalDrawLayers
    {
        /// <summary>侧栏宽度 (像素)。</summary>
        public const float SidePanelWidth = 268f;

        /// <summary>顶部条高度 (像素)。</summary>
        public const float HeaderHeight = 46f;

        /// <summary>侧栏内边距 (像素)。</summary>
        public const float PanelPadding = 12f;

        /// <summary>侧栏标题行高度 (像素)。</summary>
        public const float TitleHeight = 22f;

        /// <summary>路线列表单行高度 (像素)。输入层用它做命中判定, 两处必须同一个数。</summary>
        public const float RouteRowHeight = 20f;

        /// <summary>底部操作提示的单行高度 (像素)。</summary>
        public const float HintLineHeight = 15f;

        // ------------------------------------------------------------------
        //  背板
        // ------------------------------------------------------------------

        /// <summary>
        /// 画整屏半透明背板。用接近全黑而不是纯黑, 让底下还在运行的世界透出一点点,
        /// 玩家不会误以为游戏卡住了 (打开地图不冻结世界)。
        /// </summary>
        public static void DrawBackdrop(CanvasItem ci, Rect2 area)
        {
            if (ci == null) return;
            ci.DrawRect(area, new Color(0.02f, 0.03f, 0.045f, 0.90f));
        }

        // ------------------------------------------------------------------
        //  顶部: 比分 / 回合时间 / 阶段
        // ------------------------------------------------------------------

        /// <summary>
        /// 顶部读数条: 赤焰比分 — 回合时间 — 苍流比分 — 当前阶段。
        /// 全部读自 <see cref="RuntimeState"/>, 与雷达同源。
        /// </summary>
        public static void DrawHeader(CanvasItem ci, Rect2 area, RuntimeState? state, string mapName)
        {
            if (ci == null) return;

            Rect2 bar = new(area.Position, new Vector2(area.Size.X, HeaderHeight));
            ci.DrawRect(bar, MapTheme.WithAlpha(MapTheme.BackdropColor, 0.92f));
            ci.DrawLine(bar.Position + new Vector2(0f, bar.Size.Y),
                        bar.End + new Vector2(0f, 0f),
                        MapTheme.WithAlpha(MapTheme.BoundaryColor, 0.45f), 1.5f);

            if (state == null)
            {
                MapTheme.DrawText(ci, mapName.Length > 0 ? mapName : "TACTICAL MAP",
                    bar.Position + new Vector2(14f, 14f), MapTheme.TextColor, MapTheme.FontSizeMedium);
                return;
            }

            float y = bar.Position.Y + 12f;

            // 赤焰 (左)
            DrawScoreBlock(ci, bar.Position + new Vector2(18f, y), MapTheme.TeamColor(Team.Red),
                MapTheme.TeamName(Team.Red), state.Scores[0], HorizontalAlignment.Left);

            // 苍流 (右, 右对齐)
            DrawScoreBlock(ci, bar.End + new Vector2(-18f, y), MapTheme.TeamColor(Team.Blue),
                MapTheme.TeamName(Team.Blue), state.Scores[1], HorizontalAlignment.Right);

            // 中间: 时间 + 阶段
            string clock = MapTheme.FormatClock(state.MatchTimeRemaining);
            Vector2 cs = MapTheme.MeasureText(ci, clock, MapTheme.FontSizeLarge);
            MapTheme.DrawText(ci, clock,
                new Vector2(bar.GetCenter().X - cs.X * 0.5f, bar.Position.Y + 6f),
                MapTheme.TextColor, MapTheme.FontSizeLarge);

            if (state.MatchPhaseText.Length > 0)
            {
                Vector2 ps = MapTheme.MeasureText(ci, state.MatchPhaseText, MapTheme.FontSizeSmall);
                MapTheme.DrawText(ci, state.MatchPhaseText,
                    new Vector2(bar.GetCenter().X - ps.X * 0.5f, bar.Position.Y + 30f),
                    MapTheme.TextDimColor, MapTheme.FontSizeSmall);
            }
        }

        private static void DrawScoreBlock(CanvasItem ci, Vector2 anchor, Color teamColor,
            string teamName, int score, HorizontalAlignment align)
        {
            string text = teamName + "  " + score.ToString();
            Vector2 ts = MapTheme.MeasureText(ci, text, MapTheme.FontSizeMedium);

            // 右对齐时从 anchor 往左画; 左对齐时直接往右画
            Vector2 pos = align == HorizontalAlignment.Right
                ? anchor - new Vector2(ts.X, 0f)
                : anchor;

            // 队伍色小竖条, 让比分一眼对应到队伍
            float barX = align == HorizontalAlignment.Right ? pos.X - 10f : pos.X + ts.X + 4f;
            ci.DrawRect(new Rect2(new Vector2(barX, pos.Y - 2f), new Vector2(4f, ts.Y + 4f)), teamColor);

            MapTheme.DrawText(ci, text, pos, MapTheme.TextColor, MapTheme.FontSizeMedium);
        }

        // ------------------------------------------------------------------
        //  坐标标注
        // ------------------------------------------------------------------

        /// <summary>
        /// 在地图边缘标出网格坐标 (米)。有了它, 队友说"我在 32, 34"才真的找得到人。
        /// 标注跟着缩放走: 网格自动退到 2 倍格时, 标注也同步退。
        /// </summary>
        public static void DrawCoordinateLabels(CanvasItem ci, MapProjection p, Rect2 bounds,
            Rect2 area, float cellMeters)
        {
            if (ci == null || area.Size.X <= 0f) return;

            float cell = cellMeters > 0.1f ? cellMeters : 4f;

            // 与 MapTheme.DrawGrid 相同的自适应规则: 像素太密就退到 2 倍格
            float px = cell * p.PixelsPerMeter;
            int guard = 0;
            while (px < 46f && guard++ < 8) { cell *= 2f; px = cell * p.PixelsPerMeter; }

            Color c = MapTheme.WithAlpha(MapTheme.TextDimColor, 0.75f);
            int fs = MapTheme.FontSizeSmall;

            // 顶部: X 坐标
            float x0 = MathF.Floor(bounds.Position.X / cell) * cell;
            for (float x = x0; x <= bounds.End.X + 0.001f; x += cell)
            {
                Vector2 pt = p.Project(new Vector2(x, bounds.Position.Y));
                if (pt.X < area.Position.X || pt.X > area.End.X) continue;
                string s = ((int)x).ToString();
                Vector2 ts = MapTheme.MeasureText(ci, s, (float)fs);
                MapTheme.DrawText(ci, s, new Vector2(pt.X - ts.X * 0.5f, area.Position.Y + 2f), c, fs);
            }

            // 左侧: Y 坐标
            float y0 = MathF.Floor(bounds.Position.Y / cell) * cell;
            for (float y = y0; y <= bounds.End.Y + 0.001f; y += cell)
            {
                Vector2 pt = p.Project(new Vector2(bounds.Position.X, y));
                if (pt.Y < area.Position.Y + HeaderHeight || pt.Y > area.End.Y) continue;
                string s = ((int)y).ToString();
                Vector2 ts = MapTheme.MeasureText(ci, s, (float)fs);
                MapTheme.DrawText(ci, s,
                    new Vector2(area.Position.X + 4f, pt.Y - ts.Y * 0.5f), c, fs);
            }
        }

        // ------------------------------------------------------------------
        //  图例
        // ------------------------------------------------------------------

        /// <summary>
        /// 画图例面板。条目由 <see cref="MapTheme.BuildLegend"/> 从同一份
        /// materials.yaml / poi_kinds / 队伍色生成, 因此图例内容不可能与画面上
        /// 实际出现的符号脱节 (契约 §3.3 的"不会漂移")。
        /// </summary>
        /// <param name="origin">面板左上角 (画布坐标)。</param>
        /// <returns>占用尺寸。</returns>
        public static Vector2 DrawLegendPanel(CanvasItem ci, Vector2 origin,
            IReadOnlyList<LegendEntry> entries, float maxWidth)
        {
            if (ci == null || entries.Count == 0) return Vector2.Zero;
            return MapTheme.DrawLegend(ci, origin, entries, 15f, 8f, MapTheme.FontSizeSmall);
        }

        // ------------------------------------------------------------------
        //  侧栏: 路线列表 + 操作提示
        // ------------------------------------------------------------------

        /// <summary>
        /// 画右侧栏: 自绘路线列表 (每条可单独清除) + 当前模式的操作提示。
        /// </summary>
        /// <param name="area">侧栏矩形。</param>
        /// <param name="routes">路线列表。</param>
        /// <param name="drawing">正在绘制的路线 (可能为 null)。</param>
        /// <param name="routeMode">是否处于路线绘制模式。</param>
        /// <param name="pendingName">正在输入的路线名 (空表示未在输入)。</param>
        /// <param name="hintLines">底部操作提示。</param>
        /// <returns>路线行在画布上的 Y 起点, 供宿主做点击命中判定。</returns>
        public static Vector2 DrawRoutesPanel(CanvasItem ci, Rect2 area,
            IReadOnlyList<DrawnRoute> routes, DrawnRoute? drawing, bool routeMode,
            string pendingName, IReadOnlyList<string> hintLines)
        {
            if (ci == null) return area.Position;

            ci.DrawRect(area, MapTheme.WithAlpha(MapTheme.PanelColor, 0.92f));
            ci.DrawRect(new Rect2(area.Position, new Vector2(1.5f, area.Size.Y)),
                MapTheme.WithAlpha(MapTheme.BoundaryColor, 0.45f));

            float pad = PanelPadding;
            float y = area.Position.Y + pad;

            MapTheme.DrawText(ci, "自绘路线 ROUTES", area.Position + new Vector2(pad, y),
                MapTheme.TextColor, MapTheme.FontSizeSmall);
            y += TitleHeight;

            float rowH = RouteRowHeight;
            float listBottom = area.End.Y - pad - (hintLines.Count * HintLineHeight) - 10f;

            if (routes.Count == 0)
            {
                MapTheme.DrawText(ci, "(暂无 —— 按 " + TacticalKeys.RouteModeKeyLabel + " 进入路线模式)",
                    area.Position + new Vector2(pad, y), MapTheme.TextDimColor, MapTheme.FontSizeSmall);
                y += rowH;
            }

            for (int i = 0; i < routes.Count; i++)
            {
                DrawnRoute r = routes[i];
                if (y > listBottom) break;

                Rect2 row = new(area.Position.X + pad - 4f, y - 3f,
                    new Vector2(area.Size.X - pad * 2f + 8f, rowH));

                // Godot.Input 没有 GetMousePosition (它是静态输入单例, 不提供鼠标坐标)。
                // 用调用方 ci 的 GetGlobalMousePosition(): 返回相对所属 CanvasLayer 的坐标,
                // 与 TacticalMapView.MouseCanvas (Viewport 坐标) 在本 HUD 下同一坐标系。
                bool hovered = row.HasPoint(ci.GetGlobalMousePosition());
                if (hovered || r.Drawing)
                    ci.DrawRect(row, MapTheme.WithAlpha(MapTheme.MarkerColor, r.Drawing ? 0.22f : 0.12f));

                // 色块 + 名称 + 点数
                ci.DrawRect(new Rect2(row.Position + new Vector2(2f, 4f), new Vector2(8f, 8f)),
                    r.Drawing
                        ? MapTheme.WithAlpha(MapTheme.MarkerColor, 0.6f + 0.4f * (0.5f + 0.5f * MathF.Sin(TacticalInput.ClockSeconds * 6f)))
                        : MapTheme.MarkerColor);

                string label = r.Label.Length > 0 ? r.Label : "(未命名)";
                string meta = r.Points.Count + "pt";
                MapTheme.DrawText(ci, label, row.Position + new Vector2(16f, 2f),
                    MapTheme.TextColor, MapTheme.FontSizeSmall);

                Vector2 ms = MapTheme.MeasureText(ci, meta, MapTheme.FontSizeSmall);
                MapTheme.DrawText(ci, meta,
                    row.End + new Vector2(-ms.X - 22f, 2f), MapTheme.TextDimColor, MapTheme.FontSizeSmall);

                // 清除按钮 (X)
                MapTheme.DrawText(ci, "X", row.End + new Vector2(-14f, 2f),
                    hovered ? MapTheme.HostileColor : MapTheme.TextDimColor, MapTheme.FontSizeSmall);

                y += rowH;
            }

            // 正在输入路线名时的浮层
            if (pendingName != null)
            {
                DrawNamingBox(ci, area, pendingName);
            }

            // 底部操作提示
            float hy = listBottom + 12f;
            if (routeMode)
            {
                MapTheme.DrawText(ci, "路线模式: 左键加点", area.Position + new Vector2(pad, hy),
                    MapTheme.MarkerColor, MapTheme.FontSizeSmall);
                hy += HintLineHeight;
            }
            for (int i = 0; i < hintLines.Count; i++)
            {
                MapTheme.DrawText(ci, hintLines[i], area.Position + new Vector2(pad, hy),
                    MapTheme.TextDimColor, MapTheme.FontSizeSmall);
                hy += HintLineHeight;
            }

            return new Vector2(area.Position.X + pad, area.Position.Y + TitleHeight + 18f);
        }

        /// <summary>路线命名输入框 (自绘, 不依赖 LineEdit 子节点)。</summary>
        private static void DrawNamingBox(CanvasItem ci, Rect2 area, string typed)
        {
            const string prompt = "输入路线名后按 Enter:";
            Rect2 box = new(new Vector2(area.Position.X + 8f, area.End.Y - 96f),
                new Vector2(area.Size.X - 16f, 62f));

            ci.DrawRect(box, MapTheme.WithAlpha(MapTheme.BackdropColor, 0.96f));
            ci.DrawRect(new Rect2(box.Position, new Vector2(box.Size.X, 1.5f)),
                MapTheme.WithAlpha(MapTheme.MarkerColor, 0.8f));

            MapTheme.DrawText(ci, prompt, box.Position + new Vector2(8f, 8f),
                MapTheme.TextDimColor, MapTheme.FontSizeSmall);

            string text = typed.Length > 0 ? typed : "(空)";
            MapTheme.DrawText(ci, text + "|", box.Position + new Vector2(8f, 26f),
                MapTheme.MarkerColor, MapTheme.FontSizeMedium);
        }

        // ------------------------------------------------------------------
        //  缩放读数 / 光标 / 模式提示
        // ------------------------------------------------------------------

        /// <summary>左下角缩放读数 (米/屏宽 + 倍率)。</summary>
        public static void DrawZoomReadout(CanvasItem ci, Vector2 origin, float metersAcross,
            float fullMapMeters)
        {
            if (ci == null) return;

            string zoom = metersAcross.ToString("0") + " m";
            string pct = fullMapMeters > 0.1f
                ? "  " + (100f * fullMapMeters / metersAcross).ToString("0") + "%"
                : "";
            string text = "ZOOM " + zoom + pct;

            Vector2 ts = MapTheme.MeasureText(ci, text, MapTheme.FontSizeSmall);
            ci.DrawRect(new Rect2(origin - new Vector2(4f, 3f), ts + new Vector2(8f, 6f)),
                MapTheme.WithAlpha(MapTheme.BackdropColor, 0.75f));
            MapTheme.DrawText(ci, text, origin, MapTheme.TextDimColor, MapTheme.FontSizeSmall);
        }

        /// <summary>
        /// 光标处的十字准星 + 坐标读数。标点前能先看到"我要标在哪"。
        /// </summary>
        public static void DrawCursorReadout(CanvasItem ci, Vector2 canvasPos, Vector2 topDown,
            bool routeMode)
        {
            if (ci == null) return;

            Color c = routeMode ? MapTheme.MarkerColor : MapTheme.WithAlpha(MapTheme.TextColor, 0.65f);
            float r = routeMode ? 9f : 7f;

            ci.DrawLine(canvasPos + new Vector2(-r, 0f), canvasPos + new Vector2(r, 0f), c, 1.2f);
            ci.DrawLine(canvasPos + new Vector2(0f, -r), canvasPos + new Vector2(0f, r), c, 1.2f);

            string coord = ((int)topDown.X).ToString() + ", " + ((int)topDown.Y).ToString();
            Vector2 ts = MapTheme.MeasureText(ci, coord, MapTheme.FontSizeSmall);
            MapTheme.DrawText(ci, coord, canvasPos + new Vector2(r + 4f, -ts.Y * 0.5f),
                MapTheme.TextDimColor, MapTheme.FontSizeSmall);
        }

        /// <summary>模式提示条 (顶部条下方居中): 路线模式 / 图例开关联结的状态。</summary>
        public static void DrawModeStrip(CanvasItem ci, Rect2 area, bool routeMode, bool legendOn,
            bool highlightTeammates)
        {
            if (ci == null) return;

            var parts = new List<string>();
            if (routeMode) parts.Add("路线绘制中");
            parts.Add(legendOn ? "图例 开" : "图例 关");
            parts.Add(highlightTeammates ? "队友高亮 开" : "队友高亮 关");

            string text = string.Join("   |   ", parts);
            Vector2 ts = MapTheme.MeasureText(ci, text, MapTheme.FontSizeSmall);

            Vector2 pos = new(area.GetCenter().X - ts.X * 0.5f, area.Position.Y + HeaderHeight + 6f);
            ci.DrawRect(new Rect2(pos - new Vector2(8f, 3f), ts + new Vector2(16f, 6f)),
                MapTheme.WithAlpha(MapTheme.BackdropColor, 0.7f));
            MapTheme.DrawText(ci, text, pos,
                routeMode ? MapTheme.MarkerColor : MapTheme.TextDimColor, MapTheme.FontSizeSmall);
        }

        /// <summary>没有地图数据时的占位提示。</summary>
        public static void DrawNoMapNotice(CanvasItem ci, Rect2 area)
        {
            if (ci == null) return;
            const string text = "无地图数据 / NO MAP DATA";
            Vector2 ts = MapTheme.MeasureText(ci, text, MapTheme.FontSizeLarge);
            MapTheme.DrawText(ci, text, area.GetCenter() - ts * 0.5f,
                MapTheme.TextDimColor, MapTheme.FontSizeLarge);
        }
    }

    /// <summary>
    /// 大地图专用按键的**标签文本**。
    ///
    /// 这些键不在 project.godot 的 [input] 里 (契约禁止本模块改 project.godot),
    /// 因此用物理键码直接判定。<see cref="TacticalInput"/> 负责实际判定,
    /// 这里只放"给人看的名字", 保证提示文字与真实按键不会写岔。
    /// </summary>
    internal static class TacticalKeys
    {
        /// <summary>路线模式键的显示标签。</summary>
        public const string RouteModeKeyLabel = "V";

        /// <summary>清除全部标点键的显示标签。</summary>
        public const string ClearAllKeyLabel = "C";

        /// <summary>图例开关键标签。</summary>
        public const string LegendKeyLabel = "L";

        /// <summary>重置视角键标签。</summary>
        public const string ResetViewKeyLabel = "R";

        /// <summary>收尾并命名路线的键标签。</summary>
        public const string FinishRouteKeyLabel = "Enter";

        /// <summary>取消绘制键标签。</summary>
        public const string CancelRouteKeyLabel = "Esc";

        /// <summary>队友高亮开关键标签。</summary>
        public const string HighlightKeyLabel = "H";
    }
}