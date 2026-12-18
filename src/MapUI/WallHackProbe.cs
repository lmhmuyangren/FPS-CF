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

        /// <summary>
        /// 各机器人的降级视线调用计数, 由装配层在单位装配完成后注入。
        /// null = 没验过 (不等于 0 次降级)。
        /// </summary>
        public System.Func<System.Collections.Generic.List<int>>? DegradedCounters { get; set; }

        /// <summary>
        /// 装配期"计数器自测"贡献的基线增量总数。运行期判定要减掉它,
        /// 否则每个机器人凭空多 1, 每局都会误报降级。
        /// </summary>
        public int SelfTestBaseline { get; set; }

        /// <summary>
        /// 自测: 逼一个 <paramref name="p"/> 走一次降级判定, 看计数器有没有 +1。
        ///
        /// <para>没有这一下, "0 次降级" 这条日志无法区分"真没降级"和"探针没接上"
        /// —— 两者输出完全相同。</para>
        ///
        /// <para><b>副作用是有意保留的</b>: 这一下会被计入 <c>DegradedLosCalls</c>。
        /// 自检跑在装配阶段, 而"运行期有没有降级"看的是那个数**有没有增长**,
        /// 多这 1 个基线不影响判断 (日志打的是累计值, 读的人看的是 0 还是非 0 的量级跳变)。
        /// 反过来, 如果为了"干净"而设计一条不计数的路径, 计数器就永远验不到自己。</para>
        /// </summary>
        /// <param name="p">要拿来自测的感知对象; null 返回 false。</param>
        /// <returns>true = 探针那条路真的读到了非零降级总量。</returns>
        public bool SelfTestDegradedCounter(AI.BotPerception? p)
        {
            if (p == null) return false;

            // 把 Map 置空: 没有几何信息时 MapLosFallback 必定判定完成并计数。
            // 参数取一个远低于地面的点, 保证即使 map 非空也判不出通视。
            //
            // 同时静音这次调用的 [AI][降级] 告警: 它是自检注入的假降级, 不是真的
            // 物理空间没就绪 —— 不静音的话开局会打 9 条 "[AI][降级] ... Map=缺失",
            // 看起来像全员降级 (排障时被它误导过), 还占掉了"第 1 次"的告警额度。
            var saved = p.Map;
            bool savedSuppress = p.SuppressDegradedWarning;
            p.Map = null;
            p.SuppressDegradedWarning = true;
            try { p.MapLosFallback(new Vector3(0f, -50f, 0f), new Vector3(0f, -50f, 900f)); }
            finally { p.Map = saved; p.SuppressDegradedWarning = savedSuppress; }

            var now = DegradedCounters?.Invoke();
            if (now == null || now.Count == 0) return false;

            int total = 0;
            foreach (var c in now) total += c;
            return total > 0;
        }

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
            CheckLosDegradation();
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

            // 【已感知过的敌人也必须会过期 —— 原来这条根本没测 (§CN)】
            //
            // 上面只查了 Known == None 的单位。而真正的透视泄漏走的是另一条路：
            // 被感知过一次的敌人，在 6/10/4 秒窗口全部过期之后，旧版
            // QueryEnemyVisibility 仍返回 RadarStyle.Radio —— **整局永久实时跟踪**。
            // 那条 bug 不会让上面这条检查失败（它只看 Known==None 的）。
            //
            // 判据：把时间拨到 +60s（远超 6/10/4 的过期窗口），必须返回 null。
            int expiredChecked = 0, expiredLeaked = 0;
            foreach (var kv in state.Units)
            {
                var intel = kv.Value;
                if (intel == null || intel.IsLocal) continue;
                if (TeamUtil.Same(intel.Team, observer)) continue;
                if (intel.Known == IntelSource.None) continue;

                expiredChecked++;
                var style = Markers!.QueryEnemyVisibility(intel, observer, now + 60f);
                if (style != null)
                {
                    expiredLeaked++;
                    GD.PrintErr($"[Match][自检] 防透视泄漏(过期): 单位 {intel.Id} " +
                               $"情报过期 60s 后仍可见 ({style})");
                }
            }

            if (expiredLeaked > 0)
                GD.PrintErr($"[Match][自检] 防透视: {expiredLeaked}/{expiredChecked} 个已知敌人的过期情报仍可见");
            else if (expiredChecked > 0)
                GD.Print($"[Match][自检] 防透视: {expiredChecked} 个已感知敌人在过期后正确隐藏");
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

            // 【判"降级"要看权威标志, 不能猜颜色 (§BF)】
            //
            // 原来这里数"填充色等于 (0.35,0.36,0.40) 的条目有几个"。
            // 而 SeedFallbackMaterials 的 11 个颜色**没有一个等于那个值**
            // (最接近的是 (0.34,0.36,0.42)) —— 于是材质表整个挂了也报"无兜底灰"。
            // 一个永远不会失败的检查, 比没有检查更糟: 它会让人以为验过了。
            //
            // 现在直接读 MapTheme 在**降级发生的地方**记下的标志。
            // 颜色统计仍然保留, 但只当辅助信息打出来, 不再当判据。
            var fallbackFill = new Color(0.35f, 0.36f, 0.40f, 1f);
            int degraded = 0;
            foreach (var e in legend)
            {
                if (e.IsHeader) continue;
                if (e.Color.IsEqualApprox(fallbackFill)) degraded++;
            }

            if (MapTheme.UsingFallbackMaterials || MapTheme.UsingFallbackPoiKinds)
            {
                GD.PrintErr($"[Match][自检] 图例: 材质配色**来自内置兜底表** " +
                            $"(材质表降级={MapTheme.UsingFallbackMaterials}, " +
                            $"POI 降级={MapTheme.UsingFallbackPoiKinds}) —— " +
                            $"图例与 3D 世界的配色不同源");
                return;
            }

            if (degraded > 0)
                GD.PrintErr($"[Match][自检] 图例: {degraded}/{items} 条用的是硬编码灰 " +
                            $"(辅助信息, 判据是上面那个降级标志)");
            else
                GD.Print($"[Match][自检] 图例: {items} 条 (+{headers} 个分类标题), " +
                        $"配色全部来自数据表 (降级标志 = false)");
        }

        // ------------------------------------------------------------------
        //  §AL3: 视线降级可见性
        // ------------------------------------------------------------------

        /// <summary>
        /// 验"机器人有没有在悄悄走降级视线判定"。
        ///
        /// <para><c>BotPerception.MapLosFallback</c> 是物理空间未就绪时的退路。
        /// 它和物理路径**不等价**: 不查烟雾、精度更低。原本这条路完全静默 ——
        /// 降级期间机器人能隔着烟雾看见人, 而日志里一个字都没有。</para>
        ///
        /// <para>为什么用委托现算而不是存快照: 机器人是**中途造出来**的,
        /// 装配层建探针时 <c>_bots</c> 还是空的; 存快照会永远记成 0, 变成假通过。
        /// 委托让检查点现场读, 数值才有意义。</para>
        ///
        /// <para>没注入 = 没验过, **不能报成通过** (§AL3)。</para>
        /// </summary>
        private void CheckLosDegradation()
        {
            if (DegradedCounters == null)
            {
                GD.Print("[Match][自检] 视线降级: 装配层未注入计数器, 本次未验证 " +
                         "(降级告警仍由 BotPerception 门槛日志负责)");
                return;
            }

            var counters = DegradedCounters();
            if (counters == null || counters.Count == 0)
            {
                GD.Print("[Match][自检] 视线降级: 场上还没有机器人, 本次跳过");
                return;
            }

            int total = 0;
            foreach (var c in counters) total += c;

            // 减掉装配期自测贡献的基线 —— 那是"证明计数器可用"的一下, 不是降级。
            int real = System.Math.Max(0, total - SelfTestBaseline);

            if (real > 0)
                GD.PrintErr($"[Match][自检] 视线降级: {counters.Count} 个机器人" +
                            $"累计 {real} 次降级判定 (不查烟雾、精度更低) —— 物理空间未就绪");
            else
                GD.Print($"[Match][自检] 视线降级: {counters.Count} 个机器人" +
                        $"全部走物理射线 (0 次降级; 装配期自测基线 {SelfTestBaseline})");
        }
    }
}