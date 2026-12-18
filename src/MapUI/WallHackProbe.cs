using Godot;
using IronFlow.Core;

namespace IronFlow.MapUI
{
    /// <summary>
    /// 地图侧的两项常驻自检 (DESIGN §8.2)。
    ///
    /// <para><b>第 3 项 —— 防透视</b>:
    /// <c>Known == IntelSource.None</c> 的敌人**不出现在任何地图上**。
    /// 做法是遍历 <c>State.Units</c>, 对每个"敌方且完全没情报"的单位
    /// 调 <see cref="MapMarkerStore.QueryEnemyVisibility"/>, **断言返回 null**。
    /// 这是对"唯一可见性入口"的正面验证 —— 不是"读代码觉得它拦得住",
    /// 而是"真的问它一次, 它确实说不画"。</para>
    ///
    /// <para><b>第 1/2 项 —— 数据同源</b>: 雷达与战术大地图必须读
    /// **同一个 <see cref="RuntimeState"/> 实例**。两个视图各自持有
    /// <c>_state</c> 字段、装配层分别注入; 如果哪天有一条路径给它们喂了不同实例
    /// (例如大地图用了快照), 就会出现"同一敌人在两张图上位置偏移" ——
    /// 那正是验收清单点名的项。判据: 两个视图的 <c>State</c> 引用
    /// 必须与 <c>GameSession.State</c> 引用相等。</para>
    ///
    /// <para><b>为什么必须在 C# 侧验</b>: <see cref="UnitIntel"/> 与
    /// <see cref="RuntimeState"/> 都是纯 C# 类, GDScript 的
    /// <c>obj.get("Prop")</c> 只认 Godot 属性系统 —— 读 C# 自动属性一律返回 null。
    /// 踩过两次 (PROJECT_MEMORY §8.7): 第一次是 <c>GameSession.State</c>,
    /// 这次是 <c>UnitBody.Intel</c>。</para>
    /// </summary>
    public partial class WallHackProbe : Node
    {
        private int _frames;
        private bool _done;

        /// <summary>由装配层注入的可见性入口 (它不是 Node, 所以只能注入)。</summary>
        public MapMarkerStore? Markers { get; set; }

        /// <summary>
        /// 由装配层注入的两个地图视图, 供数据同源自检比对引用。
        ///
        /// <para>为什么注入而不是自己去树里找: <c>GetTree().Root.GetChildren(true)</c>
        /// **不递归** (§Z1 踩过 —— 暂停闸门就是这么没接上的),
        /// 实测报"雷达=无 大地图=无"。装配层手上本来就有这两个对象,
        /// 存一份引用比让自检去树里摸可靠得多。</para>
        /// </summary>
        public RadarView? Radar { get; set; }

        public TacticalMapView? TacticalMap { get; set; }

        /// <summary>查过多少个"敌方未察觉"单位。-1 = 还没跑。</summary>
        public int CheckedUnseenEnemies { get; private set; } = -1;

        /// <summary>其中被错误判定为"可见"的数量。必须为 0。</summary>
        public int LeakedEnemies { get; private set; } = -1;

        public void Arm() => _done = false;

        public override void _Process(double delta)
        {
            if (_done) return;
            _frames++;
            if (_frames < 240) return;          // 等装配 + 第一次情报刷新
            _done = true;

            var state = Game.GameSession.Instance?.State;
            if (state == null)
            {
                GD.PrintErr("[Match][自检] 防透视: 拿不到 RuntimeState, 无法验证");
                return;
            }
            if (Markers == null)
            {
                GD.PrintErr("[Match][自检] 防透视: 装配层没注入 MapMarkerStore, 无法验证");
                return;
            }

            CheckAntiWallHack(state);
            CheckSameState();
            CheckLegendCoverage();
        }

        // ------------------------------------------------------------------
        //  §8.2 第 3 项: 防透视
        // ------------------------------------------------------------------

        private void CheckAntiWallHack(RuntimeState state)
        {
            var local = state.Local;
            Team observer = local != null ? local.Team : Team.None;
            float now = (float)Time.GetTicksMsec() / 1000f;

            int checkedN = 0, leaked = 0;
            foreach (var kv in state.Units)
            {
                var intel = kv.Value;
                if (intel == null) continue;
                if (intel.IsLocal) continue;

                // 只看敌人
                if (TeamUtil.Same(intel.Team, observer)) continue;

                // 只看"完全没情报"的
                if (intel.Known != IntelSource.None) continue;

                checkedN++;
                var style = Markers!.QueryEnemyVisibility(intel, observer, now);
                if (style != null)
                {
                    leaked++;
                    GD.PrintErr($"[Match][自检] 防透视泄漏: 单位 {intel.Id} " +
                               $"Known=None 却被判为可见 ({style})");
                }
            }

            CheckedUnseenEnemies = checkedN;
            LeakedEnemies = leaked;

            if (leaked > 0)
                GD.PrintErr($"[Match][自检] 防透视: {leaked}/{checkedN} 个未察觉敌人被泄漏");
            else
                GD.Print($"[Match][自检] 防透视: {checkedN} 个未察觉敌人全部正确屏蔽");
        }

        // ------------------------------------------------------------------
        //  §8.2 第 1/2 项: 数据同源
        // ------------------------------------------------------------------

        private void CheckSameState()
        {
            var authoritative = Game.GameSession.Instance?.State;
            if (authoritative == null) return;

            var radar = Radar;
            var tmap = TacticalMap;

            if (radar == null || tmap == null)
            {
                GD.Print($"[Match][自检] 数据同源: 视图未全部就绪 " +
                         $"(雷达={(radar != null ? "有" : "无")} " +
                         $"大地图={(tmap != null ? "有" : "无")}), 本次跳过");
                return;
            }

            bool radarOk = ReferenceEquals(radar.State, authoritative);
            bool tmapOk = ReferenceEquals(tmap.State, authoritative);

            if (radarOk && tmapOk)
                GD.Print("[Match][自检] 数据同源: 雷达与大地图读的是同一个 RuntimeState 实例");
            else
                GD.PrintErr($"[Match][自检] 数据同源不一致: " +
                            $"雷达={(radarOk ? "同源" : "不同源")} " +
                            $"大地图={(tmapOk ? "同源" : "不同源")} —— 两张图会位置偏移");
        }

        // ------------------------------------------------------------------
        //  §8.2 第 4 项: 图例与实绘符号一一对应
        // ------------------------------------------------------------------

        /// <summary>
        /// 验 DESIGN §8.2 第 4 项: **图例内容由数据表生成**, 且每条都有对应的绘制分支。
        ///
        /// <para>静态已确认 <c>DrawLegendSwatch</c> 的 switch 覆盖了
        /// <see cref="LegendSwatch"/> 的全部 7 个成员 (Square/Arrow/Ring/Dot/Cross/
        /// DashLine/Bomb) —— 没有"落到 default 什么都不画"的静默空白。</para>
        ///
        /// <para>但"代码覆盖了"不等于"运行时真的生成得出来"。这里做两件正面验证:</para>
        /// <list type="number">
        /// <item><b>图例非空</b> —— <c>BuildLegend</c> 必须返回条目。
        /// 它读 <c>data/materials.yaml</c> 与 <c>poi_kinds</c>; 表读不到时会走
        /// 兜底种子表, 那时**配色是降级的**, 必须能看出来。</item>
        /// <item><b>配色不是兜底灰</b> —— 兜底表的填充色是固定的中性灰
        /// (0.35, 0.36, 0.40)。如果图例里大量条目都是这个颜色,
        /// 说明材质表没读进来, 图例与 3D 世界的配色**已经不同源了**。</item>
        /// </list>
        /// </summary>
        private void CheckLegendCoverage()
        {
            var legend = MapTheme.BuildLegend();
            if (legend == null || legend.Count == 0)
            {
                GD.PrintErr("[Match][自检] 图例: BuildLegend 返回空 —— 图例框会是空白");
                return;
            }

            int items = 0, headers = 0;
            foreach (var e in legend)
            {
                if (e.IsHeader) { headers++; continue; }
                items++;
            }

            // 统计"兜底灰"占比: 填充色等于兜底默认值就算降级
            var fallbackFill = new Color(0.35f, 0.36f, 0.40f, 1f);
            int degraded = 0;
            foreach (var e in legend)
            {
                if (e.IsHeader) continue;
                if (e.Color.IsEqualApprox(fallbackFill)) degraded++;
            }

            if (degraded > 0)
                GD.PrintErr($"[Match][自检] 图例: {degraded}/{items} 条用的是**兜底灰** " +
                            $"—— 材质表没读进来, 图例与 3D 配色不同源");
            else
                GD.Print($"[Match][自检] 图例: {items} 条 (+{headers} 个分类标题), " +
                        $"配色全部来自数据表 (无兜底灰)");
        }
    }
}