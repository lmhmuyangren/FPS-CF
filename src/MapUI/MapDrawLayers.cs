using Godot;
using System;
using System.Collections.Generic;
using IronFlow.Core;

namespace IronFlow.MapUI
{
    /// <summary>
    /// 雷达与大地图**共用**的图层绘制函数。
    ///
    /// 存在的意义只有一条: 契约 §3.3 要求"单位位置、朝向、状态、C4、比分必须逐帧一致",
    /// 而保证一致的最省事办法不是"两边都小心写", 而是**两边调同一个函数**。
    /// 因此所有随时间变化的图形 (单位/敌情/C4/声音/标点/路线) 都在这里,
    /// 两个视图只负责"投影怎么算"和"自己那块面板怎么排版"。
    ///
    /// 每个函数都遵守同一条铁律: 敌人只画
    /// <see cref="MapMarkerStore.QueryEnemyVisibility"/> 返回非 null 的那些,
    /// 视图层不做任何额外判断, 也不留任何旁路。
    /// </summary>
    internal static class MapDrawLayers
    {
        // ------------------------------------------------------------------
        //  静态底图
        // ------------------------------------------------------------------

        /// <summary>
        /// 画地面片。地板必须画在墙体**之前**, 否则会被墙盖住。
        /// 高度传 0, 让 <see cref="MapTheme.DrawWallPolygon"/> 不要把地面误判成"半高掩体"。
        /// </summary>
        /// <param name="viewRect">当前可见的俯视范围; 给了就跳过完全在外面的地块。</param>
        public static void DrawFloors(CanvasItem ci, MapProjection p, MapData map, Rect2? viewRect = null)
        {
            if (ci == null || map == null) return;

            for (int i = 0; i < map.Floors.Count; i++)
            {
                MapFloor f = map.Floors[i];
                if (viewRect.HasValue && !viewRect.Value.Intersects(f.Rect)) continue;
                MapTheme.DrawWallPolygon(ci, p, f.Rect, f.Material, 0f, true);
            }
        }

        /// <summary>
        /// 画墙体 footprint。半高掩体与承重墙由 <see cref="MapTheme.DrawWallPolygon"/>
        /// 按高度自动区分 (提亮 + 虚线边), 这里不重复判断。
        /// </summary>
        public static void DrawWalls(CanvasItem ci, MapProjection p, MapData map, Rect2? viewRect = null)
        {
            if (ci == null || map == null) return;

            for (int i = 0; i < map.Boxes.Count; i++)
            {
                MapBox b = map.Boxes[i];
                if (viewRect.HasValue && !viewRect.Value.Intersects(b.Rect)) continue;
                MapTheme.DrawWallPolygon(ci, p, b.Rect, b.Material, b.Height, b.BlocksSight);
            }
        }

        /// <summary>
        /// 画 POI 区域框 (A/B 包点、出生区、通道、狙击位)。
        /// 中央字母来自 <c>poi_kinds.short</c>, 因此 A 区永远显示 A。
        /// </summary>
        /// <param name="onlyKeySites">true 时只画包点与出生区 (小窗口雷达用, 避免糊成一片)。</param>
        public static void DrawPois(CanvasItem ci, MapProjection p, MapData map, int fontSize,
            bool onlyKeySites = false)
        {
            if (ci == null || map == null) return;

            for (int i = 0; i < map.Poi.Count; i++)
            {
                MapPoi poi = map.Poi[i];
                Rect2 r = poi.Rect;
                if (r.Size.X <= 0f || r.Size.Y <= 0f) continue;

                bool key = MapTheme.PoiIsBombSite(poi.Kind) || MapTheme.PoiIsSafeZone(poi.Kind);
                if (onlyKeySites && !key) continue;

                MapTheme.DrawPoiBox(ci, p, r, poi.Kind, fontSize, true);
            }
        }

        /// <summary>画两侧出生区的安全框 (队伍色虚线)。</summary>
        public static void DrawSpawnZones(CanvasItem ci, MapProjection p, MapData map)
        {
            if (ci == null || map == null) return;
            DrawSafeZone(ci, p, map.SafeRectRed, MapTheme.TeamColor(Team.Red));
            DrawSafeZone(ci, p, map.SafeRectBlue, MapTheme.TeamColor(Team.Blue));
        }

        private static void DrawSafeZone(CanvasItem ci, MapProjection p, Rect2 rect, Color teamColor)
        {
            if (rect.Size.X <= 0f || rect.Size.Y <= 0f) return;

            Vector2 a = p.Project(new Vector2(rect.Position.X, rect.Position.Y));
            Vector2 b = p.Project(new Vector2(rect.End.X, rect.Position.Y));
            Vector2 c = p.Project(new Vector2(rect.End.X, rect.End.Y));
            Vector2 d = p.Project(new Vector2(rect.Position.X, rect.End.Y));

            MapTheme.DrawDashedLoop(ci, new[] { a, b, c, d, a },
                MapTheme.WithAlpha(teamColor, 0.55f), 1.4f);
        }

        /// <summary>
        /// 画地图预置参考线 (虚线)。这些是关卡设计给的推荐进攻线, 不是玩家画的,
        /// 因此用与自绘路线不同的颜色, 两者不会混淆。
        /// </summary>
        public static void DrawPresetRoutes(CanvasItem ci, MapProjection p, MapData map)
        {
            if (ci == null || map == null) return;

            for (int i = 0; i < map.PresetRoutes.Count; i++)
            {
                PresetRoute r = map.PresetRoutes[i];
                if (r.Points.Count < 2) continue;
                MapTheme.DrawDashedPolyline(ci, p, r.Points, MapTheme.PresetRouteColor, 1.6f, 7f, 5f);
            }
        }

        // ------------------------------------------------------------------
        //  单位图层
        // ------------------------------------------------------------------

        /// <summary>
        /// 画所有单位。**唯一的敌情裁决点**在这里: 每个单位都先过
        /// <see cref="MapMarkerStore.QueryEnemyVisibility"/>, 返回 null 就直接 continue,
        /// 后面的绘制代码一行都不会执行。
        /// </summary>
        /// <param name="observerTeam">本地玩家队伍; Team.None 时只画底图, 不画任何单位。</param>
        /// <param name="now">当前时间 (秒)。</param>
        /// <param name="localId">本地玩家单位 id (-1 = 无本地玩家)。</param>
        /// <param name="arrowPx">箭头基准边长 (像素)。</param>
        /// <param name="showSlots">是否画队友编号。</param>
        /// <param name="corpseFadeSeconds">尸体残影淡出时长 (秒)。</param>
        public static void DrawUnits(CanvasItem ci, MapProjection p, RuntimeState? state,
            MapMarkerStore markers, Team observerTeam, float now, int localId,
            float arrowPx = MapTheme.UnitArrowSizePx, bool showSlots = true,
            float corpseFadeSeconds = 5f)
        {
            if (ci == null || state == null || markers == null) return;
            if (observerTeam == Team.None) return;   // 无队伍 ⇒ 不做任何单位裁决

            foreach (KeyValuePair<int, UnitIntel> kv in state.Units)
            {
                UnitIntel u = kv.Value;
                if (u == null) continue;

                bool isLocal = localId >= 0 && u.Id == localId;

                // --- 已阵亡: 画淡出的 X。尸体不是情报优势, 不做敌情裁决 ---
                if (u.State == UnitState.Dead || u.State == UnitState.Spectating)
                {
                    DrawCorpse(ci, p, u, now, corpseFadeSeconds);
                    continue;
                }

                // ================= 唯一的可见性闸门 =================
                RadarStyle? style = markers.QueryEnemyVisibility(u, observerTeam, now);
                if (style == null) continue;
                // ===================================================

                Vector2 pos = MapTheme.TopDownOf(u);
                bool teammate = !isLocal && TeamUtil.Same(u.Team, observerTeam);

                switch (style.Value)
                {
                    case RadarStyle.Sight:
                        DrawSightedUnit(ci, p, u, pos, teammate, isLocal, arrowPx, showSlots);
                        break;
                    case RadarStyle.Sound:
                        DrawHeardEnemy(ci, p, u, pos, markers, now, arrowPx);
                        break;
                    case RadarStyle.Radio:
                        DrawRadioEnemy(ci, p, u, pos, markers, now, arrowPx);
                        break;
                }

                // 携包者在任何样式下都要标出来 —— 下包/拆包的关键信息不能丢
                if (u.CarriesBomb) MapTheme.DrawBombMarker(ci, p, pos, false, 0f, "", 5.5f);
            }
        }

        private static void DrawCorpse(CanvasItem ci, MapProjection p, UnitIntel u, float now,
            float fadeSeconds)
        {
            float diedAt = u.DiedAt >= 0f ? u.DiedAt : u.LastUpdateReal;
            if (diedAt <= 0f) return;

            float age = now - diedAt;
            if (age < 0f || age > fadeSeconds) return;

            float alpha = 1f - (age / fadeSeconds);
            MapTheme.DrawCorpseX(ci, p.Project(MapTheme.TopDownOf(u)), 4.5f,
                MapTheme.CorpseColor, alpha * 0.8f);
        }

        /// <summary>视野确认的单位 (队友或已看见的敌人): 箭头 + 编号 + 血量环。</summary>
        private static void DrawSightedUnit(CanvasItem ci, MapProjection p, UnitIntel u, Vector2 pos,
            bool teammate, bool isLocal, float arrowPx, bool showSlots)
        {
            Color body = isLocal || teammate
                ? MapTheme.TeamColor(u.Team)
                : MapTheme.HostileColor;

            MapTheme.DrawUnitArrow(ci, p, pos, body, isLocal, u.Yaw, arrowPx);

            Vector2 canvas = p.Project(pos);

            if (teammate)
            {
                // 血量环: 队友信息本来就公开, 不构成透视
                MapTheme.DrawHealthRing(ci, canvas, arrowPx * 1.15f, u.Health01, 2f);

                if (showSlots && u.SlotNumber > 0)
                {
                    string slot = u.SlotNumber.ToString();
                    Vector2 ts = MapTheme.MeasureText(ci, slot, MapTheme.FontSizeSmall);
                    MapTheme.DrawText(ci, slot,
                        canvas + new Vector2(arrowPx * 0.95f, -ts.Y * 0.5f - arrowPx * 0.35f),
                        MapTheme.TextColor, MapTheme.FontSizeSmall);
                }
            }
            else if (!isLocal)
            {
                // 已看见的敌人: 敌意色描边圈, 表明"这是打过照面的"
                ArcPulse(ci, canvas, arrowPx * 1.3f, MapTheme.HostileColor, 0.5f, 1.2f);
            }

            if (u.PerformingObjective && u.ObjectiveProgress01 > 0f)
                DrawObjectiveRing(ci, canvas, arrowPx * 1.7f, u);
        }

        /// <summary>
        /// 只有声音情报的敌人: 模糊点 + 不确定圆。
        /// **不画朝向** —— 我们只知道"声音大概从那边来", 不知道他面朝哪。
        /// </summary>
        private static void DrawHeardEnemy(CanvasItem ci, MapProjection p, UnitIntel u, Vector2 pos,
            MapMarkerStore markers, float now, float arrowPx)
        {
            Vector2 canvas = p.Project(pos);
            float radiusPx = p.ScaleMeters(markers.UncertaintyRadius(u, now));

            MapTheme.DrawUncertaintyCircle(ci, canvas, radiusPx,
                MapTheme.WithAlpha(MapTheme.HostileColor, 0.30f), 0.55f);

            // 模糊点: 半透明外晕 + 实心核心, 读起来像"一团影子"而不是一个人形
            float blur = Mathf.Max(2.5f, radiusPx * 0.22f);
            ci.DrawCircle(canvas, blur, MapTheme.WithAlpha(MapTheme.HostileColor, 0.35f), false, 1f, true);
            ci.DrawCircle(canvas, blur * 0.5f, MapTheme.WithAlpha(MapTheme.HostileColor, 0.80f),
                false, 1f, true);

            // 只有"最近一次开火方向"已知时才给一条短线, 其余情况什么都不给
            if ((u.Known & (IntelSource.Gunshot | IntelSource.HitTaken)) != 0)
            {
                Vector2 cdir = p.DirectionOnCanvas(pos, MapProjection.DirFromYaw(u.LastShotYaw));
                ci.DrawLine(canvas, canvas + cdir * (arrowPx * 1.2f),
                    MapTheme.WithAlpha(MapTheme.HostileColor, 0.5f), 1.4f);
            }
        }

        /// <summary>
        /// 报点/蜂鸣情报的敌人: 脉冲环。位置是"报点当时的位置",
        /// 环越大越说明信息旧 (由不确定圆表达)。
        /// </summary>
        private static void DrawRadioEnemy(CanvasItem ci, MapProjection p, UnitIntel u, Vector2 pos,
            MapMarkerStore markers, float now, float arrowPx)
        {
            Vector2 canvas = p.Project(pos);

            float phase = (now * 1.6f) % 1f;                 // 0..1 循环
            float pulse = 0.35f + 0.65f * (1f - phase);

            ArcPulse(ci, canvas, arrowPx * (1.1f + phase * 0.9f),
                MapTheme.RadioColor, 0.85f * pulse, 1.8f);
            ci.DrawCircle(canvas, 2.4f, MapTheme.WithAlpha(MapTheme.RadioColor, 0.9f), false, 1f, true);

            float radiusPx = p.ScaleMeters(markers.UncertaintyRadius(u, now));
            MapTheme.DrawUncertaintyCircle(ci, canvas, radiusPx,
                MapTheme.WithAlpha(MapTheme.RadioColor, 0.28f), 0.5f);
        }

        /// <summary>下包/拆包进度环 (暗底圈 + 进度弧)。</summary>
        private static void DrawObjectiveRing(CanvasItem ci, Vector2 canvas, float radius, UnitIntel u)
        {
            Color c = u.ObjectiveKind == ObjectiveKind.Defusing
                ? MapTheme.RadioColor
                : MapTheme.BombColor;

            float prog = Mathf.Clamp(u.ObjectiveProgress01, 0f, 1f);
            ci.DrawArc(canvas, radius, 0f, Mathf.Tau, 24,
                MapTheme.WithAlpha(Colors.Black, 0.45f), 2.4f, true);
            ci.DrawArc(canvas, radius, -(Mathf.Pi * 0.5f), -(Mathf.Pi * 0.5f) + Mathf.Tau * prog,
                24, MapTheme.WithAlpha(c, 0.95f), 2.4f, true);
        }

        /// <summary>简单的单圈脉冲 (MapTheme 里没有对应原语, 这里就地实现)。</summary>
        private static void ArcPulse(CanvasItem ci, Vector2 canvas, float radius, Color color,
            float alpha, float width)
        {
            if (radius <= 0f || alpha <= 0f) return;
            ci.DrawArc(canvas, radius, 0f, Mathf.Tau, 22, MapTheme.WithAlpha(color, alpha),
                width, true);
        }

        // ------------------------------------------------------------------
        //  本地玩家 (视锥 + 中心箭头)
        // ------------------------------------------------------------------

        /// <summary>
        /// 画本地玩家的视锥与箭头。<paramref name="fovDeg"/> 来自
        /// <c>data/config_global.yaml</c> 的 <c>player.fov_deg</c>, 与实际视野一致,
        /// 因此"扇形外看不见"是真的看不见。
        /// 没有本地玩家时直接返回 (只画底图, 不画箭头)。
        /// </summary>
        public static void DrawLocalPlayer(CanvasItem ci, MapProjection p, RuntimeState? state,
            Team observerTeam, float fovDeg, float arrowPx = MapTheme.UnitArrowSizePx,
            float coneRangeMeters = 26f)
        {
            if (ci == null || state == null) return;

            UnitIntel? local = state.Local;
            if (local == null) return;    // 观战/未生成: 降级为只画地图

            Vector2 pos = MapTheme.TopDownOf(local);
            Color teamColor = MapTheme.TeamColor(local.Team == Team.None ? observerTeam : local.Team);
            float half = Mathf.DegToRad(Mathf.Max(10f, fovDeg)) * 0.5f;

            // 视锥画在箭头**下面**, 否则箭头会被糊住
            MapTheme.DrawViewCone(ci, p, pos, local.Yaw, half, coneRangeMeters,
                MapTheme.WithAlpha(teamColor, 0.13f));
            MapTheme.DrawViewCone(ci, p, pos, local.Yaw, half, coneRangeMeters * 0.55f,
                MapTheme.WithAlpha(teamColor, 0.10f));

            MapTheme.DrawUnitArrow(ci, p, pos, teamColor, true, local.Yaw, arrowPx * 1.15f);
        }

        // ------------------------------------------------------------------
        //  C4 图层
        // ------------------------------------------------------------------

        /// <summary>
        /// 画 C4: 已下包 (闪烁 + 倒计时) 与正在被拆的进度环。
        /// "携带中"由 <see cref="DrawUnits"/> 画在携包者身上, 这里不重复画。
        /// </summary>
        public static void DrawBomb(CanvasItem ci, MapProjection p, BombIntel? bomb, float now)
        {
            if (ci == null || bomb == null) return;
            if (bomb.Exploded || bomb.Defused) return;
            if (!bomb.Planted) return;

            float blink = 0.5f + 0.5f * MathF.Sin(now * 9f);

            // 【PlantX/PlantZ 是**世界坐标**, 俯视 y = -worldZ (§CM)】
            // 原来写的是 `new(bomb.PlantX, bomb.PlantZ)` —— 把世界 Z 直接当俯视 y,
            // 画出来的 C4 关于 z=0 镜像 (railyard_cut 下包后跑到地图外)。
            // 对照: 单位一律走 MapTheme.TopDownOf(u) → WorldToTopDown = (X, -Z)。
            Vector2 pos = new(bomb.PlantX, -bomb.PlantZ);

            string cd = bomb.TimeToExplode >= 0f ? MapTheme.FormatClock(bomb.TimeToExplode) : "";
            MapTheme.DrawBombMarker(ci, p, pos, true, blink, cd, 7f);

            if (bomb.BeingDefused && bomb.DefuseProgress01 > 0f)
            {
                Vector2 canvas = p.Project(pos);
                float prog = Mathf.Clamp(bomb.DefuseProgress01, 0f, 1f);
                ci.DrawArc(canvas, 16f, 0f, Mathf.Tau, 24,
                    MapTheme.WithAlpha(Colors.Black, 0.45f), 2.4f, true);
                ci.DrawArc(canvas, 16f, -(Mathf.Pi * 0.5f), -(Mathf.Pi * 0.5f) + Mathf.Tau * prog,
                    24, MapTheme.WithAlpha(MapTheme.RadioColor, 0.95f), 2.4f, true);
            }
        }

        // ------------------------------------------------------------------
        //  情报图层 (声音 ping / 标点 / 自绘路线)
        // ------------------------------------------------------------------

        /// <summary>画声音情报扩散圈。</summary>
        public static void DrawSoundPings(CanvasItem ci, MapProjection p, MapMarkerStore markers, float now)
        {
            if (ci == null || markers == null) return;

            for (int i = 0; i < markers.Pings.Count; i++)
            {
                SoundPing ping = markers.Pings[i];
                float age01 = ping.Age(now) / MapMarkerStore.SoundPingFadeEnd;
                if (age01 >= 1f) continue;

                // 枪声比脚步更显眼 —— 用颜色区分而不是靠大小, 小地图上大小差异看不出来
                Color c = ping.Source == IntelSource.Gunshot
                    ? MapTheme.WithAlpha(MapTheme.HostileColor, 0.85f)
                    : (ping.Source == IntelSource.BombBeep
                        ? MapTheme.BombColor
                        : MapTheme.SoundPingColor);

                MapTheme.DrawSoundPing(ci, p, ping.Position, ping.Radius, age01, c);
            }
        }

        /// <summary>画玩家标点。</summary>
        public static void DrawMarkers(CanvasItem ci, MapProjection p, MapMarkerStore markers)
        {
            if (ci == null || markers == null) return;

            for (int i = 0; i < markers.Markers.Count; i++)
            {
                MapMarker m = markers.Markers[i];
                MapTheme.DrawPlayerMarker(ci, p.Project(m.Position), m.Text, m.Color);
            }
        }

        /// <summary>
        /// 画玩家自绘路线。正在绘制中的那条用呼吸闪烁 + 更粗的线,
        /// 让玩家知道"还差一步收尾"。
        /// </summary>
        public static void DrawPlayerRoutes(CanvasItem ci, MapProjection p, MapMarkerStore markers, float now)
        {
            if (ci == null || markers == null) return;

            for (int i = 0; i < markers.Routes.Count; i++)
            {
                DrawnRoute r = markers.Routes[i];
                if (r.Points.Count < 2) continue;

                Color c = r.Drawing
                    ? MapTheme.WithAlpha(MapTheme.MarkerColor,
                        0.65f + 0.35f * (0.5f + 0.5f * MathF.Sin(now * 6f)))
                    : MapTheme.MarkerColor;

                MapTheme.DrawDashedPolyline(ci, p, r.Points, c, r.Drawing ? 2.2f : 1.8f, 8f, 5f);

                // 端点方块: 起点淡、终点实, 一眼看出方向
                Vector2 head = p.Project(r.Points[0]);
                Vector2 tail = p.Project(r.Points[r.Points.Count - 1]);
                ci.DrawRect(new Rect2(head - new Vector2(2.5f, 2.5f), new Vector2(5f, 5f)),
                    MapTheme.WithAlpha(c, 0.55f));
                ci.DrawRect(new Rect2(tail - new Vector2(2.5f, 2.5f), new Vector2(5f, 5f)), c);

                if (r.Label.Length > 0)
                {
                    Vector2 ts = MapTheme.MeasureText(ci, r.Label, MapTheme.FontSizeSmall);
                    MapTheme.DrawText(ci, r.Label, tail + new Vector2(6f, -ts.Y * 0.5f), c,
                        MapTheme.FontSizeSmall);
                }
            }
        }

        /// <summary>
        /// 路线模式下"跟随鼠标的未提交线段": 已有点 + 当前光标位置。
        /// 没有它, 玩家点完几点会不知道下一笔连到哪。
        /// </summary>
        public static void DrawRoutePreview(CanvasItem ci, MapProjection p, MapMarkerStore markers,
            Vector2 cursorTopDown)
        {
            if (ci == null || markers == null) return;

            DrawnRoute? drawing = markers.DrawingRoute;
            if (drawing == null || drawing.Points.Count == 0) return;

            var pts = new List<Vector2>(drawing.Points.Count + 1);
            pts.AddRange(drawing.Points);
            pts.Add(cursorTopDown);
            if (pts.Count < 2) return;

            MapTheme.DrawDashedPolyline(ci, p, pts,
                MapTheme.WithAlpha(MapTheme.MarkerColor, 0.45f), 1.4f, 5f, 4f);
        }
    }
}