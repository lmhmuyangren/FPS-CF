using Godot;
using System;
using System.Collections.Generic;
using IronFlow.Core;

namespace IronFlow.MapUI
{
    /// <summary>
    /// 敌人情报的"可视化等级"。防透视的唯一裁决结果就是这个枚举 ——
    /// <see cref="MapMarkerStore.QueryEnemyVisibility"/> 返回 null 即"绝对不画"。
    /// </summary>
    public enum RadarStyle : byte
    {
        /// <summary>直接视野确认: 实心箭头 + 朝向, 位置可信。</summary>
        Sight = 0,
        /// <summary>声音情报 (脚步/枪声/受击): 模糊点 + 不确定圆。</summary>
        Sound = 1,
        /// <summary>队友报点 / C4 蜂鸣: 脉冲环, 位置是"当时报的位置"。</summary>
        Radio = 2,
    }

    /// <summary>一次声音情报 (脚步/枪声/爆音) 的瞬时记录。</summary>
    public sealed class SoundPing
    {
        /// <summary>俯视坐标 (米)。</summary>
        public Vector2 Position;
        /// <summary>产生时刻 (秒, 与 <c>Time.GetTicksMsec()/1000</c> 同一时间轴)。</summary>
        public float Time;
        /// <summary>可听半径 (米), 画扩散圈用。</summary>
        public float Radius;
        /// <summary>情报来源。</summary>
        public IntelSource Source;
        /// <summary>产生该声音的单位 id (-1 = 环境声, 例如 C4 蜂鸣)。</summary>
        public int SourceUnitId = -1;

        /// <summary>存活时长 (秒); &lt; 0 表示已过期。</summary>
        public float Age(float now) => now - Time;
    }

    /// <summary>玩家手动落下的地图标记。</summary>
    public sealed class MapMarker
    {
        /// <summary>俯视坐标 (米)。</summary>
        public Vector2 Position;
        /// <summary>标记文本 (数字序号或自定义文字), 空串则只画十字。</summary>
        public string Text = "";
        /// <summary>颜色。</summary>
        public Color Color = MapTheme.MarkerColor;
        /// <summary>落下时刻 (秒), 用于淡入与排序。</summary>
        public float Time;

        /// <summary>存活时长 (秒)。</summary>
        public float Age(float now) => now - Time;
    }

    /// <summary>一条玩家自绘的折线路线 (命名后显示在侧栏列表里)。</summary>
    public sealed class DrawnRoute
    {
        /// <summary>唯一 id。</summary>
        public string Id = "";
        /// <summary>侧栏显示名。</summary>
        public string Label = "";
        /// <summary>折线顶点 (俯视坐标, 米)。</summary>
        public List<Vector2> Points = new();
        /// <summary>线条颜色。</summary>
        public Color Color = MapTheme.MarkerColor;
        /// <summary>创建时刻 (秒)。</summary>
        public float Time;
        /// <summary>是否仍在绘制中 (未命名/未收尾)。</summary>
        public bool Drawing;
    }

    /// <summary>
    /// 雷达与大地图**共享**的瞬时情报仓库 (不是 Node)。
    /// 存三类易失数据: 声音情报、玩家标点、玩家自绘路线, 外加"队友高亮"开关。
    /// 地图静态几何一律不存 —— 那属于 <see cref="MapData"/>, 两个视图各自只读。
    ///
    /// 最重要的职责是 <see cref="QueryEnemyVisibility"/>: 敌人能不能上图、以什么样式上图,
    /// 全部由它一处裁决, 视图不得自行判断 (契约 §3.3 / §4.4)。
    /// </summary>
    public sealed class MapMarkerStore
    {
        // ------------------------------------------------------------------
        //  过期参数 (秒)。做成常量而不是配置项: 这些只影响手感, 不影响公平性。
        // ------------------------------------------------------------------

        /// <summary>声音情报的总寿命。超过即移除。</summary>
        public const float SoundPingLifetime = 4.0f;

        /// <summary>玩家标记的寿命 (0 = 永久, 直到手动清除)。</summary>
        public const float MarkerLifetime = 0f;

        /// <summary>声音情报淡出到不可见的时间点 (之后 <c>Tick</c> 直接删)。</summary>
        public const float SoundPingFadeEnd = SoundPingLifetime;

        /// <summary>标记数量上限, 防止刷屏。</summary>
        public const int MaxMarkers = 24;

        /// <summary>路线数量上限。</summary>
        public const int MaxRoutes = 12;

        private readonly List<SoundPing> _pings = new();
        private readonly List<MapMarker> _markers = new();
        private readonly List<DrawnRoute> _routes = new();
        private int _nextMarkerIndex = 1;
        private int _nextRouteIndex = 1;

        /// <summary>时间轴基准: 所有 Time 字段都用 <see cref="NowSeconds"/> 同源的秒数。</summary>
        private float _now;

        /// <summary>是否高亮队友 (大地图侧栏开关; 关掉后队友仍然画, 只是不额外加粗描边)。</summary>
        public bool HighlightTeammates = true;

        /// <summary>是否在地图上显示队友编号。</summary>
        public bool ShowTeammateSlots = true;

        /// <summary>当前时间 (秒)。由视图每帧用 <see cref="Tick"/> 更新, 也可外部直接给。</summary>
        public float NowSeconds => _now;

        /// <summary>只读的声音情报列表。</summary>
        public IReadOnlyList<SoundPing> Pings => _pings;

        /// <summary>只读的标点列表。</summary>
        public IReadOnlyList<MapMarker> Markers => _markers;

        /// <summary>只读的自绘路线列表 (含正在绘制的半成品)。</summary>
        public IReadOnlyList<DrawnRoute> Routes => _routes;

        /// <summary>
        /// 当前时间轴读数。默认走 Godot 的系统时间, 这样"爆炸倒计时"和声音衰减
        /// 与游戏内部计时无关, 单机/联机都一致。
        /// </summary>
        public static float SystemSeconds() => Time.GetTicksMsec() / 1000f;

        // ------------------------------------------------------------------
        //  每帧推进
        // ------------------------------------------------------------------

        /// <summary>
        /// 推进时间轴并清理过期项。两个视图**每帧都调用一次**即可 (重复调用无副作用,
        /// 因为过期判定只看时间差)。返回被清掉的声音情报数量, 供调试。
        /// </summary>
        public int Tick(float now)
        {
            _now = now;
            int removed = 0;

            for (int i = _pings.Count - 1; i >= 0; i--)
            {
                if (now - _pings[i].Time > SoundPingFadeEnd)
                {
                    _pings.RemoveAt(i);
                    removed++;
                }
            }

            if (MarkerLifetime > 0f)
            {
                for (int i = _markers.Count - 1; i >= 0; i--)
                {
                    if (now - _markers[i].Time > MarkerLifetime) _markers.RemoveAt(i);
                }
            }

            // 正在绘制中的半成品路线不删 (它属于"未提交"状态, 由 Finish/Clear 决定去向)
            return removed;
        }

        /// <summary>便捷重载: 用系统时间推进。</summary>
        public int Tick() => Tick(SystemSeconds());

        /// <summary>清空全部瞬时情报 (换局/死亡重开时调用)。</summary>
        public void ClearAll()
        {
            _pings.Clear();
            _markers.Clear();
            _routes.Clear();
            _nextMarkerIndex = 1;
            _nextRouteIndex = 1;
        }

        // ------------------------------------------------------------------
        //  声音情报
        // ------------------------------------------------------------------

        /// <summary>
        /// 记一次声音情报。位置是**俯视坐标 (米)**; 调用方若持有世界坐标,
        /// 先过 <see cref="MapData.WorldToTopDown"/>, 不要自己换算。
        /// </summary>
        /// <param name="topDownPos">声音发生的俯视位置。</param>
        /// <param name="time">发生时刻 (秒)。</param>
        /// <param name="src">情报来源。</param>
        /// <param name="radiusMeters">可听半径; &lt;=0 时按来源取默认值。</param>
        /// <param name="sourceUnitId">发声单位 id, -1 表示环境声 (如 C4 蜂鸣)。</param>
        public SoundPing AddSoundPing(Vector2 topDownPos, float time, IntelSource src,
            float radiusMeters = 0f, int sourceUnitId = -1)
        {
            var p = new SoundPing
            {
                Position = topDownPos,
                Time = time,
                Source = src,
                SourceUnitId = sourceUnitId,
                Radius = radiusMeters > 0f ? radiusMeters : DefaultHearRadius(src),
            };
            _pings.Add(p);

            // 极端情况下 (同一帧大量脚步) 保留最近的若干条, 避免列表无界增长
            while (_pings.Count > MaxRoutes * 8) _pings.RemoveAt(0);
            return p;
        }

        /// <summary>不同来源的默认可听半径 (米)。枪声比脚步传得远。</summary>
        public static float DefaultHearRadius(IntelSource src) => src switch
        {
            IntelSource.Gunshot => 42f,
            IntelSource.BombBeep => 26f,
            IntelSource.HitTaken => 30f,
            IntelSource.Footstep => 22f,
            IntelSource.RadioCall => 30f,
            _ => 24f,
        };

        /// <summary>移除某个单位产生的全部声音情报 (该单位死亡/被清除时)。</summary>
        public void ClearPingsFrom(int unitId)
        {
            for (int i = _pings.Count - 1; i >= 0; i--)
                if (_pings[i].SourceUnitId == unitId) _pings.RemoveAt(i);
        }

        /// <summary>清空声音情报。</summary>
        public void ClearPings() => _pings.Clear();

        // ------------------------------------------------------------------
        //  玩家标点
        // ------------------------------------------------------------------

        /// <summary>
        /// 在指定位置落一个标记, 自动分配递增编号文本。
        /// </summary>
        public MapMarker AddMarker(Vector2 pos, string text, Color c)
        {
            var m = new MapMarker
            {
                Position = pos,
                Text = text,
                Color = c,
                Time = _now,
            };
            _markers.Add(m);

            while (_markers.Count > MaxMarkers) _markers.RemoveAt(0);
            return m;
        }

        /// <summary>
        /// 在指定位置落一个"自动编号"标记 (文本为 1, 2, 3 ...), 颜色用主题标记色。
        /// 这是大地图左键标点走的路径。
        /// </summary>
        public MapMarker AddMarkerAt(Vector2 pos)
        {
            string text = _nextMarkerIndex.ToString();
            _nextMarkerIndex++;
            if (_nextMarkerIndex > 99) _nextMarkerIndex = 1;   // 编号环形复用, 不无限增长
            return AddMarker(pos, text, MapTheme.MarkerColor);
        }

        /// <summary>清除全部标点, 并把编号重置回 1。</summary>
        public void ClearMarkers()
        {
            _markers.Clear();
            _nextMarkerIndex = 1;
        }

        /// <summary>
        /// 清除离 <paramref name="pos"/> 最近的一个标记 (大地图右键"清除单个")。
        /// </summary>
        /// <param name="pos">点击位置的俯视坐标。</param>
        /// <param name="maxDist">最大命中距离 (米)。</param>
        /// <returns>被清除的标记; 附近没有则 null。</returns>
        public MapMarker? ClearNearestMarker(Vector2 pos, float maxDist)
        {
            if (_markers.Count == 0) return null;

            int best = -1;
            float bestD2 = maxDist * maxDist;
            for (int i = 0; i < _markers.Count; i++)
            {
                float d2 = (_markers[i].Position - pos).LengthSquared();
                if (d2 <= bestD2) { bestD2 = d2; best = i; }
            }

            if (best < 0) return null;
            MapMarker removed = _markers[best];
            _markers.RemoveAt(best);
            return removed;
        }

        /// <summary>按 id 语义清除单个标记 (侧栏列表用)。</summary>
        public bool RemoveMarker(MapMarker m) => m != null && _markers.Remove(m);

        // ------------------------------------------------------------------
        //  自绘路线
        // ------------------------------------------------------------------

        /// <summary>新增一条路线 (可以是空点集, 之后用 AppendRoutePoint 续画)。</summary>
        public DrawnRoute AddRoute(string id, string label, List<Vector2> pts)
        {
            var r = new DrawnRoute
            {
                Id = id,
                Label = label,
                Color = MapTheme.MarkerColor,
                Time = _now,
            };
            if (pts != null) r.Points.AddRange(pts);
            _routes.Add(r);

            while (_routes.Count > MaxRoutes)
            {
                // 优先淘汰已收尾的旧路线, 保护正在绘制的那条
                int victim = 0;
                for (int i = 1; i < _routes.Count; i++)
                {
                    if (!_routes[i].Drawing && _routes[victim].Drawing) victim = i;
                }
                _routes.RemoveAt(victim);
            }
            return r;
        }

        /// <summary>开始一条新的"正在绘制"路线 (大地图路线模式第一次点击)。</summary>
        public DrawnRoute BeginRoute()
        {
            string id = "usr_" + _nextRouteIndex.ToString();
            _nextRouteIndex++;
            return AddRoute(id, "路线 " + _nextRouteIndex, new List<Vector2>());
        }

        /// <summary>给正在绘制的路线追加一个顶点。</summary>
        public void AppendRoutePoint(DrawnRoute? route, Vector2 topDownPos)
        {
            if (route == null) return;
            route.Drawing = true;
            route.Points.Add(topDownPos);
        }

        /// <summary>给路线命名并收尾 (从绘制状态转为完成)。</summary>
        public void FinishRoute(DrawnRoute? route, string? label)
        {
            if (route == null) return;
            route.Drawing = false;
            if (!string.IsNullOrWhiteSpace(label)) route.Label = label.Trim();
        }

        /// <summary>路线是否至少有 2 个顶点 (不足 2 点画不出线)。</summary>
        public static bool IsDrawable(DrawnRoute? r) => r != null && r.Points.Count >= 2;

        /// <summary>清除指定路线。</summary>
        public bool ClearRoute(string id)
        {
            for (int i = 0; i < _routes.Count; i++)
            {
                if (string.Equals(_routes[i].Id, id, StringComparison.Ordinal))
                {
                    _routes.RemoveAt(i);
                    return true;
                }
            }
            return false;
        }

        /// <summary>清除指定路线对象。</summary>
        public bool ClearRoute(DrawnRoute? route) => route != null && ClearRoute(route.Id);

        /// <summary>清除全部路线。</summary>
        public void ClearRoutes()
        {
            _routes.Clear();
            _nextRouteIndex = 1;
        }

        /// <summary>放弃正在绘制的半成品路线 (按 Esc)。</summary>
        public void CancelDrawingRoute()
        {
            for (int i = _routes.Count - 1; i >= 0; i--)
            {
                if (_routes[i].Drawing) _routes.RemoveAt(i);
            }
        }

        /// <summary>当前正在绘制的路线 (没有则 null)。</summary>
        public DrawnRoute? DrawingRoute
        {
            get
            {
                for (int i = 0; i < _routes.Count; i++)
                    if (_routes[i].Drawing) return _routes[i];
                return null;
            }
        }

        // ------------------------------------------------------------------
        //  防透视裁决 (本模块最重要的方法)
        // ------------------------------------------------------------------

        /// <summary>
        /// 裁决某个单位在地图上"能不能画、以什么样式画"。
        ///
        /// 这是全项目**唯一**的敌情可见性入口: <c>RadarView</c> 与 <c>TacticalMapView</c>
        /// 都必须调用它, 且必须"返回 null 就什么都不画"。没有调试开关、没有旁路、
        /// 没有异常分支 —— 想加透视只能改这份逻辑本身, 从而在代码评审里无处可藏。
        ///
        /// 规则 (与契约 §3.3 / §4.4 一致):
        /// <list type="bullet">
        ///   <item>我方单位与本地玩家: 永远可见, 返回 <see cref="RadarStyle.Sight"/>。</item>
        ///   <item>敌方且 <c>Known == IntelSource.None</c>: 返回 <b>null</b> ⇒ 不画。</item>
        ///   <item>敌方且最近被**直接看见**: <see cref="RadarStyle.Sight"/>。</item>
        ///   <item>敌方且只有声音情报: <see cref="RadarStyle.Sound"/> (模糊 + 不确定圆)。</item>
        ///   <item>敌方且只有报点/蜂鸣情报: <see cref="RadarStyle.Radio"/> (脉冲环)。</item>
        ///   <item>敌方且视野/声音/报点窗口全部过期: 返回 <b>null</b> ⇒ 不画。
        ///         (<c>Known</c> 永不清零, 过期后绝不能再兜底成 Radio —— 那会变成永久透视。)</item>
        /// </list>
        /// </summary>
        /// <param name="u">单位情报。null 时返回 null。</param>
        /// <param name="observerTeam">观察者 (本地玩家) 所属队伍。</param>
        /// <param name="nowSeconds">当前时间 (秒), 用于情报过期判定。</param>
        /// <returns>绘制样式; null = 绝对不画。</returns>
        public RadarStyle? QueryEnemyVisibility(UnitIntel? u, Team observerTeam, float nowSeconds)
        {
            if (u == null) return null;

            // 观战/无队伍时不做任何敌情裁决 —— 宁可漏画也不透视
            if (observerTeam == Team.None) return null;

            // 本地玩家自己: 永远画 (自己看自己不构成信息优势)
            if (u.IsLocal) return RadarStyle.Sight;

            // 队友: 永远画
            if (TeamUtil.Same(u.Team, observerTeam)) return RadarStyle.Sight;

            // === 以下都是敌人 ===
            IntelSource known = u.Known;

            // 唯一的"不画"出口。没有例外。
            if (known == IntelSource.None) return null;

            // 情报过期判定: 视野情报超过 staleness 窗口后降级为"声音级",
            // 连声音情报都过期了就彻底不画。这样"回头看一眼敌人"不会永久点亮他。
            bool sightFresh = (known & IntelSource.Sight) != 0
                              && IsFresh(u.LastSeenTime, nowSeconds, SightStaleSeconds);
            bool radioFresh = ((known & (IntelSource.RadioCall | IntelSource.BombBeep)) != 0)
                              && IsFresh(MathF.Max(u.LastSeenTime, u.LastHeardTime),
                                         nowSeconds, RadioStaleSeconds);
            bool soundFresh = ((known & (IntelSource.Footstep | IntelSource.Gunshot | IntelSource.HitTaken)) != 0)
                              && IsFresh(u.LastHeardTime, nowSeconds, SoundStaleSeconds);

            if (sightFresh) return RadarStyle.Sight;
            if (radioFresh) return RadarStyle.Radio;
            if (soundFresh) return RadarStyle.Sound;

            // 所有来源的时效窗口都已过期 (或时间戳从未写过): 返回 null ⇒ 绝对不画。
            //
            // 【不能再退化成 Radar 兜底】旧代码在这里写的是
            //     if (LastSeenTime < 0 && LastHeardTime < 0) return null;
            //     return RadarStyle.Radio;
            // 而 `Known` 在全仓库从不清零: 一个敌人只要被感知过一次, 即使
            // 视野(6s)/声音(4s)/报点(10s) 窗口全部失效, 也会永远以 Radio 样式
            // 用其实时刷新的 PosX/PosZ 画在雷达与大地图上 —— 等于整局永久透视。
            return null;
        }

        /// <summary>视野情报的失效窗口 (秒)。超过就当作"可能已经走了"。</summary>
        public const float SightStaleSeconds = 6.0f;

        /// <summary>报点情报的失效窗口 (秒)。</summary>
        public const float RadioStaleSeconds = 10.0f;

        /// <summary>声音情报的失效窗口 (秒)。</summary>
        public const float SoundStaleSeconds = 4.0f;

        private static bool IsFresh(float lastTime, float now, float window)
            => lastTime >= 0f && (now - lastTime) <= window;

        /// <summary>
        /// 该单位的"当前可见性"快捷判定。视图里只想问一句"画不画"时用;
        /// 需要样式时仍应调用 <see cref="QueryEnemyVisibility"/>。
        /// </summary>
        public bool IsVisibleOnMap(UnitIntel? u, Team observerTeam, float nowSeconds)
            => QueryEnemyVisibility(u, observerTeam, nowSeconds) != null;

        // ------------------------------------------------------------------
        //  不确定度
        // ------------------------------------------------------------------

        /// <summary>视野情报的基础误差 (米)。</summary>
        public const float SightUncertaintyMeters = 0.6f;

        /// <summary>声音情报的基础误差 (米)。</summary>
        public const float SoundUncertaintyMeters = 6.0f;

        /// <summary>报点情报的基础误差 (米)。</summary>
        public const float RadioUncertaintyMeters = 3.5f;

        /// <summary>情报每过期一秒额外增加的误差 (米), 用于把圆越画越大。</summary>
        public const float UncertaintyGrowthPerSecond = 1.2f;

        /// <summary>误差圆上限 (米), 防止地图被一个大圆糊住。</summary>
        public const float UncertaintyMaxMeters = 18f;

        /// <summary>
        /// 模糊点圆圈的半径 (米)。情报越旧、来源越不可靠, 圆越大 ——
        /// 玩家因此能直观地读出"这个红点大概在哪一片", 而不是"精确在哪"。
        /// </summary>
        /// <param name="u">单位情报。null 时返回 0。</param>
        /// <param name="nowSeconds">当前时间 (秒)。</param>
        public float UncertaintyRadius(UnitIntel? u, float nowSeconds)
        {
            if (u == null) return 0f;

            float baseMeters;
            float age;

            if ((u.Known & IntelSource.Sight) != 0 && u.LastSeenTime >= 0f)
            {
                baseMeters = SightUncertaintyMeters;
                age = nowSeconds - u.LastSeenTime;
            }
            else if (((u.Known & (IntelSource.RadioCall | IntelSource.BombBeep)) != 0)
                     && MathF.Max(u.LastSeenTime, u.LastHeardTime) >= 0f)
            {
                baseMeters = RadioUncertaintyMeters;
                age = nowSeconds - MathF.Max(u.LastSeenTime, u.LastHeardTime);
            }
            else
            {
                baseMeters = SoundUncertaintyMeters;
                age = u.LastHeardTime >= 0f ? nowSeconds - u.LastHeardTime : 0f;
            }

            if (age < 0f) age = 0f;

            // 单位自己上报的位置不确定度 (感知系统算出来的) 也叠加进来,
            // 但只取其一半权重: 我们画的是"地图上的可信度", 不是感知系统内部值。
            float meters = baseMeters + age * UncertaintyGrowthPerSecond + u.PositionUncertainty * 0.5f;
            return ClampMeters(meters);
        }

        /// <summary>把误差圆夹到 [0, <see cref="UncertaintyMaxMeters"/>]。</summary>
        public static float ClampMeters(float v)
            => v < 0f ? 0f : (v > UncertaintyMaxMeters ? UncertaintyMaxMeters : v);

        // ------------------------------------------------------------------
        //  调试辅助 (只在 GD.Print 里用, 不影响绘制决策)
        // ------------------------------------------------------------------

        /// <summary>当前瞬时情报规模的简短描述, 用于调试输出。</summary>
        public string Describe()
            => $"pings={_pings.Count} markers={_markers.Count} routes={_routes.Count}";
    }
}