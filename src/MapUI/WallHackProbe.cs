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
    }
}