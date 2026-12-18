using Godot;
using IronFlow.Combat;
using IronFlow.Core;
using IronFlow.Game;
using System;
using System.Collections.Generic;

namespace IronFlow.Modes
{
    /// <summary>
    /// 模式基类 —— 团队竞技与爆破模式共同的骨架。
    ///
    /// <para>设计约束:</para>
    /// <list type="bullet">
    /// <item>模式**不持有任何地图/状态副本**: 比分、倒计时、阶段文案、C4 全部写进注入的
    /// <see cref="RuntimeState"/>, 这样雷达 / 战术大地图 / HUD 读的是同一个对象,
    /// 不会出现"雷达一个比分、HUD 另一个比分"。</item>
    /// <item>装配层 (<see cref="MatchRunner"/>) 只调 <c>Attach / Start / Tick</c>,
    /// 因此单位注册必须由本类**自己从场景组里发现** —— Start() 时单位还没生成,
    /// 所以发现逻辑放在 Tick 的低频重扫里, 见 <see cref="ReconcileUnits"/>。</item>
    /// <item>所有时间/分值常量来自 <see cref="GameConfig"/> (data/config_global.yaml),
    /// 本文件不出现"魔数分值"。</item>
    /// </list>
    /// </summary>
    public abstract partial class MatchMode : Node
    {
        // ==================================================================
        //  身份
        // ==================================================================

        /// <summary>模式 id, 与主菜单/地图 yaml 的 mode 标识一致。</summary>
        public virtual string ModeId => _modeId;
        protected string _modeId = "team_deathmatch";

        /// <summary>模式展示名 (HUD 顶栏 / 日志用)。</summary>
        public virtual string DisplayName => _displayName;
        protected string _displayName = "对局";

        // ==================================================================
        //  注入的数据源
        // ==================================================================

        /// <summary>共享运行时状态 (雷达/大地图/HUD 的唯一数据源)。</summary>
        protected RuntimeState State { get; private set; } = new();

        /// <summary>当前地图 (出生点 / 包点 / 地面高度都从这里取)。</summary>
        protected MapData? Map { get; private set; }

        /// <summary>全局配置。Config 载入失败时用带默认值的空配置兜底, 避免 NullReference。</summary>
        protected GameConfig Cfg { get; private set; } = new();

        /// <summary>事件总线。GameSession 缺失时退化为本地总线 (只影响播报, 不影响规则)。</summary>
        protected EventBus Bus { get; private set; } = new();

        /// <summary>本局累计模拟时间 (秒)。所有"多少秒前"的比较都基于它, 不用墙钟。</summary>
        protected float SimTime { get; private set; }

        /// <summary>受确定性种子控制的随机源 (换边、包点选择要可复现)。</summary>
        protected System.Random Rng { get; private set; } = new(0x1F10);

        /// <summary>对局是否已结束。结束后 <see cref="Tick"/> 仍会被调用 (装配层要重载场景)。</summary>
        public bool MatchOver { get; protected set; }

        /// <summary>对局结束回调。装配层订阅它做播报与场景重载。</summary>
        public event Action<MatchOutcome>? OnMatchEnd;

        // ==================================================================
        //  单位注册表
        // ==================================================================

        private readonly List<UnitBody> _units = new();
        private readonly Dictionary<int, UnitBody> _byId = new();

        /// <summary>已登记的全部单位 (玩家 + 机器人)。</summary>
        public IReadOnlyList<UnitBody> Units => _units;

        /// <summary>距上次重扫场景组的时间 (秒)。重扫频率见 <see cref="ReconcileInterval"/>。</summary>
        private float _reconcileTimer;

        /// <summary>重扫间隔。装配层 Start() 早于单位生成, 必须靠重扫补登记。</summary>
        private const float ReconcileInterval = 0.25f;

        /// <summary>场景组名 —— 与 <see cref="Ballistics.GroupUnits"/> 一致。</summary>
        private const string UnitsGroupName = "units";

        // ==================================================================
        //  装配 (由 MatchRunner 调用)
        // ==================================================================

        /// <summary>
        /// 注入共享数据源。必须在 <see cref="Start"/> 之前调用。
        /// </summary>
        /// <param name="state">雷达/大地图/HUD 共用的运行时状态。</param>
        /// <param name="map">当前地图数据 (可为 null, 此时禁用出生点与包点相关逻辑)。</param>
        /// <param name="cfg">全局配置 (可为 null, 此时用默认值)。</param>
        public void Attach(RuntimeState state, MapData map, GameConfig cfg)
        {
            State = state ?? new RuntimeState();
            Map = map;
            Cfg = cfg ?? new GameConfig();

            var session = GameSession.Instance;
            Bus = session != null ? session.Bus : new EventBus();
            if (session == null)
                GD.PrintErr("[Mode] GameSession 缺失, 事件走本地总线 (播报不会被 UI 收到)");

            _modeId = ModeIdOf(cfg, map);
            _displayName = DisplayNameOf();

            // 比分与模式标识是"全局唯一数据源"的入口, 在这里归零,
            // 保证 HUD/雷达第一次读到就是干净状态。
            State.Scores[0] = 0;
            State.Scores[1] = 0;
            State.ModeId = _modeId;
            State.MatchPhaseText = "";
            State.Bomb = new BombIntel();
        }

        /// <summary>模式 id 的推导: 优先按地图声明的 supported_modes 与配置反查。</summary>
        private string ModeIdOf(GameConfig cfg, MapData map)
        {
            // 装配层已经在构造本实例时就确定了模式 (new TeamDeathmatch / new Demolition),
            // 派生类通过覆写 ModeId 给出; 这里只做"地图不支持时打警告"。
            if (map != null && map.SupportedModes != null && map.SupportedModes.Length > 0)
            {
                bool ok = false;
                foreach (var m in map.SupportedModes)
                    if (string.Equals(m, ModeId, StringComparison.OrdinalIgnoreCase)) { ok = true; break; }
                if (!ok)
                    GD.PrintErr($"[Mode] 地图 {map.Id} 未声明支持模式 {ModeId}, 仍按 {ModeId} 运行");
            }
            _ = cfg;
            return ModeId;
        }

        /// <summary>启动对局。派生类覆写 <see cref="OnStart"/> 做各自的初始化。</summary>
        public void Start()
        {
            SimTime = 0f;
            MatchOver = false;
            _reconcileTimer = 0f;
            OnStart();
            GD.Print($"[Mode] 启动 {DisplayName} ({ModeId})");
        }

        /// <summary>派生类的启动钩子。</summary>
        protected abstract void OnStart();

        /// <summary>
        /// 每帧推进。装配层无条件调用 (即使 MatchOver), 因此这里必须先判结束再分发。
        /// </summary>
        public void Tick(float delta)
        {
            if (delta < 0f || float.IsNaN(delta)) return;
            // 单帧上限 0.1s: 掉帧/切后台时不要一次推进好几秒, 否则倒计时会跳过阶段。
            float dt = delta > 0.1f ? 0.1f : delta;

            SimTime += dt;
            ReconcileUnits(dt);

            if (MatchOver) return;
            OnTick(dt);
        }

        /// <summary>派生类的每帧钩子。</summary>
        protected abstract void OnTick(float delta);

        // ==================================================================
        //  单位注册
        // ==================================================================

        /// <summary>登记一个单位 (幂等)。同时挂上"受击"监听, 供脱战回血与目标物打断使用。</summary>
        public void RegisterUnit(UnitBody u)
        {
            if (u == null) return;
            if (_byId.ContainsKey(u.UnitId) && _byId[u.UnitId] == u) return;

            // 同一 id 被换掉: 先摘掉旧的
            if (_byId.TryGetValue(u.UnitId, out var old) && old != null && old != u)
                UnregisterUnit(old);

            _byId[u.UnitId] = u;
            _units.Add(u);

            // intel 一定存在 (MatchRunner 已建), GetOrCreate 只是兜底
            var intel = State.GetOrCreate(u.UnitId);
            intel.Id = u.UnitId;
            if (string.IsNullOrEmpty(intel.Name)) intel.Name = u.DisplayName;
            intel.Team = u.Team;
            intel.IsLocal = u.IsLocalController;
            if (u.Intel == null) u.Intel = intel;

            u.Damaged += OnUnitDamagedEvent;
            u.Died += OnUnitDied;

            // 【脱战计时必须真的有人喂 (§BD)】
            //
            // NoteDamage 是 _lastDamageAt 的**唯一写入口**, 而它全仓库零调用方。
            // 后果: LastDamageAt 恒返回 -1, 而 ApplyRegen 里
            //     if (last < 0f) last = -Cfg.Player.HealthRegenDelay;
            // 于是 `SimTime - last` 恒 >= delay ⇒ **一受伤就开始回血**,
            // 配置的 health_regen_delay: 6.0 完全失效。
            // "脱战 6 秒后回血"变成"受伤立刻回血" —— 对枪变成打不死的橡皮泥。
            //
            // 为什么不在 OnUnitDamagedEvent 里调: 那个回调的签名里
            // **没有受害者的 id** (只有 amount/headshot/fromPos/attackerId),
            // 而它是注册时就绑定的同一个方法, 分不出是谁在受伤。
            // 所以这里用闭包把 unitId 捕进去。
            //
            // 闭包必须**存下来**才能在 UnregisterUnit 里退订 ——
            // 直接 `+= lambda` 会让那个委托永远挂在单位上 (泄漏 + 二次计数)。
            int uid = u.UnitId;
            Action<float, bool, Vector3, int> regenNote =
                (amount, headshot, fromPos, attackerId) => NoteDamage(uid, amount);
            u.Damaged += regenNote;
            _regenNotes[u.UnitId] = regenNote;

            // 【受害者 id 的闭包 (§BG)】
            //
            // 上面那个 OnUnitDamagedEvent 拿不到"谁在挨打" (签名里没有 sender),
            // 所以它只能靠距离反推 —— 而 fromPos 是**射手**的眼睛, 反推必然错。
            // 这个闭包把 victim 的 id 直接带上, 走 PublishDamageEvent 的确定路径。
            Action<float, bool, Vector3, int> damageNote =
                (amount, headshot, fromPos, attackerId) =>
                    PublishDamageEvent(amount, headshot, fromPos, attackerId, uid);
            u.Damaged += damageNote;
            _damageNotes[u.UnitId] = damageNote;

            OnUnitRegistered(u);
        }

        /// <summary>注销一个单位 (单位被释放时调用)。</summary>
        public void UnregisterUnit(UnitBody u)
        {
            if (u == null) return;
            u.Damaged -= OnUnitDamagedEvent;
            u.Died -= OnUnitDied;

            // 退订那个捕获了 unitId 的闭包 (见 RegisterUnit 里的说明)。
            // 不退订的话它会一直挂在单位上 —— 单位复用时二次计数, 且是泄漏。
            if (_regenNotes.TryGetValue(u.UnitId, out var note))
            {
                u.Damaged -= note;
                _regenNotes.Remove(u.UnitId);
            }
            if (_damageNotes.TryGetValue(u.UnitId, out var dmgNote))
            {
                u.Damaged -= dmgNote;
                _damageNotes.Remove(u.UnitId);
            }

            _units.Remove(u);
            if (_byId.TryGetValue(u.UnitId, out var cur) && cur == u)
                _byId.Remove(u.UnitId);

            OnUnitUnregistered(u);
        }

        /// <summary>派生类钩子: 新单位入册。</summary>
        protected virtual void OnUnitRegistered(UnitBody u) { }

        /// <summary>派生类钩子: 单位离册。</summary>
        protected virtual void OnUnitUnregistered(UnitBody u) { }

        /// <summary>
        /// 单位受伤。
        /// <para><c>UnitBody.Damaged</c> 的签名是 (amount, headshot) —— **不带 sender**,
        /// 所以无法从回调本身知道是谁在挨打。归属由伤害管线在结算时通过
        /// <see cref="NoteDamage"/> 显式给出 (它同时握着 attacker 与 victim)。</para>
        /// <para>这里给派生类留一个"任意单位受伤"的钩子 (爆破模式用它打断下包/拆包),
        /// 基类默认什么都不做 —— 计时存储走 <see cref="NoteDamage"/>。</para>
        /// </summary>
        protected virtual void OnUnitDamagedEvent(float amount, bool headshot, Vector3 fromPos, int attackerId)
        {
            // 【这里**不再**广播 DamageEvent (§BG)】
            //
            // 原来这行是 `PublishDamageEvent(amount, headshot, fromPos, attackerId);`
            // 而注册时又挂了一个带 victim id 的闭包 (RegisterUnit 里) ——
            // 于是**一次受伤发两个 DamageEvent**: 一个受害者正确、一个走距离反推
            // 猜错人。探针实测一次受伤触发 145 次反推兜底告警。
            //
            // 广播统一由那个闭包做, 它手上才有确定的 victim id。
            // 这个虚方法保留为"派生类钩子" (爆破模式用它打断下包/拆包), 只发一次派生。
            _ = amount; _ = headshot; _ = fromPos; _ = attackerId;
        }

        /// <summary>
        /// 把一次受伤广播到事件总线。
        ///
        /// <para>为什么需要这一步: <see cref="IronFlow.UI.DamageIndicator"/> 订阅的是
        /// <c>EventBus.Damage</c>, 而 <c>UnitBody.Damaged</c> 是节点级事件 ——
        /// 两者之间必须有人搭桥, 否则受击方向指示器永远不会亮。</para>
        ///
        /// <para><paramref name="victimId"/> >= 0 时用**已知**的受害者 id;
        /// 小于 0 时才退回到"按距离反推"的老路 (保留只为兼容, 走它会打 ERROR)。</para>
        /// </summary>
        private void PublishDamageEvent(float amount, bool headshot, Vector3 fromPos,
            int attackerId, int victimId = -1)
        {
            var bus = GameSession.Instance?.Bus;
            if (bus == null) return;

            // 【受害者 id 由注册时的闭包给出, 不再靠距离反推 (§BG)】
            //
            // 原来这段是"离 fromPos 最近的那个不是攻击者的活人"。注释写着
            // "弹道命中时来源点必然贴着受害者" —— **而这是错的**:
            // fromPos 是 `Cam.GetAimOrigin()`, 也就是**射手的眼睛**
            // (WeaponInstance.cs:376)。射手是受害者的敌人, 他身边最近的多半是
            // **自己的队友**。于是反推出来的受害者经常是错的人。
            //
            // 玩家看到: 挨打时屏幕上的红色方向弧**指向错的方向或干脆不亮**
            // (受击方向指示器订阅的正是这个 DamageEvent)。
            //
            // 修法与 §BD 同一个手法: 注册时用闭包把 victim 的 id 捕进去,
            // 那是**唯一确定的**答案, 不需要猜。
            int resolved = victimId;
            if (resolved < 0)
            {
                // 兜底路径: 没有已知 id 时才走老路。**保留但必须留痕** (§AL3) ——
                // 静默降级比报错危险。
                GD.PrintErr("[Mode] 受伤事件没有已知受害者 id, 退回按距离反推 —— " +
                            "方向指示器可能指错 (fromPos 是射手的眼睛, 不是受害者)");
                UnitBody? v = null;
                float bestDist = float.MaxValue;
                foreach (var cand in _units)
                {
                    if (cand == null || cand.UnitId == attackerId) continue;
                    if (cand.State != Core.UnitState.Alive) continue;
                    float d = cand.GlobalPosition.DistanceTo(fromPos);
                    if (d < bestDist) { bestDist = d; v = cand; }
                }
                if (v == null) return;
                resolved = v.UnitId;
            }

            bus.Publish(new IronFlow.Game.DamageEvent
            {
                VictimUnitId = resolved,
                AttackerUnitId = attackerId,
                Amount = amount,
                Headshot = headshot,
                SourcePosition = fromPos,
            });
        }

        /// <summary>单位死亡。派生类用它做"全歼判定"与爆破回合判定。</summary>
        protected virtual void OnUnitDied(UnitBody u, int byUnitId, bool headshot)
        {
            var intel = State.GetOrCreate(u.UnitId);

            // DiedAt 统一用**系统时间** (Time.GetTicksMsec()/1000), 和
            // UnitBody.Kill / SnapshotMerger / MapMarkerStore.SystemSeconds 同一基准。
            //
            // 之前这里写的是 SimTime (对局开始至今), 而另外三处写的是系统时间 ——
            // 同一个字段混了三种基准, 后果是下游拿它做减法会得到荒谬结果:
            //   MapDrawLayers 拿 DiedAt 和 LastUpdateReal 比 → 死亡标记时长乱跳
            //   复活倒计时拿 diedAt + delay - SystemSeconds() → 直接变成巨大的负数
            // SimTime 仍然用于对局内的计时 (回合时长等), 但不要写进 DiedAt。
            if (intel.DiedAt < 0f)
                intel.DiedAt = (float)Time.GetTicksMsec() / 1000f;

            ClearObjectiveFlags(intel);

            // 先接击杀计分, 再走派生类钩子 —— 计分要在回合判定之前完成,
            // 否则"最后一杀同时达成胜利条件"时会漏判。
            OnKilled(u, byUnitId, headshot);

            // 发布结构化击杀事件。三个订阅方都在等它, 而它之前**零发布**:
            //   KillFeed    → 击杀播报 (带图标与队伍配色)
            //   Scoreboard  → 击杀/死亡统计 (它自己累计, 全靠这个事件)
            //   AudioBus    → 击杀确认音
            // 放在 OnKilled 之后: 计分先完成, 事件里带的就是"已经加过分"的事实。
            PublishKillEvent(u, byUnitId, headshot);

            OnDeath(u);
        }

        /// <summary>
        /// 发布 <see cref="KillEvent"/>。
        ///
        /// <para>为什么在模式层发而不是在 WeaponInstance 里发: 一次死亡**不等于**一次击杀 ——
        /// 摔死、毒死、自杀、爆炸物间接致死都要区分。模式层拿到的是
        /// <c>UnitBody.Died(victim, byUnitId, headshot)</c> 这个已经归因过的信号,
        /// 是唯一能准确判断"谁杀的"的地方。</para>
        ///
        /// <para><c>byUnitId &lt; 0</c> 表示环境死亡/自杀, 仍然发事件 (播报要显示"摔死了"),
        /// 但 <see cref="KillEvent.TeamKill"/> 由派生类的计分结果决定。</para>
        /// </summary>
        private void PublishKillEvent(UnitBody victim, int byUnitId, bool headshot)
        {
            if (Bus == null) return;

            var attacker = byUnitId >= 0 ? UnitById(byUnitId) : null;

            Bus.Publish(new KillEvent
            {
                AttackerUnitId = byUnitId,
                VictimUnitId = victim.UnitId,
                AttackerTeam = attacker != null ? attacker.Team : Team.None,
                VictimTeam = victim.Team,
                Headshot = headshot,
                // 枪名: 优先用击杀者当前武器; 拿不到就留空, UI 会退化成通用图标
                WeaponId = attacker != null ? WeaponLabelOf(attacker) : "",
                Distance = -1f,     // 模式层不知道距离, 由命中链路负责 (见 WeaponInstance)
                TeamKill = IsTeamKill(victim, byUnitId),
            });
        }

        /// <summary>取单位当前武器的显示名。拿不到就返回空串。</summary>
        private static string WeaponLabelOf(UnitBody u)
        {
            // 武器实例挂在单位下面 (本地是 PlayerController 的子节点, 机器人是 BotWeapon)
            foreach (Node n in u.GetChildren())
            {
                if (n is IronFlow.Combat.WeaponInstance w && w.Def != null)
                    return w.Def.DisplayName;
                foreach (Node c in n.GetChildren())
                    if (c is IronFlow.Combat.WeaponInstance w2 && w2.Def != null)
                        return w2.Def.DisplayName;
            }
            return "";
        }

        /// <summary>
        /// 是否友军误杀。击杀者存在、且与受害者同队、且不是自杀时成立。
        /// </summary>
        private bool IsTeamKill(UnitBody victim, int byUnitId)
        {
            if (byUnitId < 0 || byUnitId == victim.UnitId) return false;
            var attacker = UnitById(byUnitId);
            return attacker != null && victim.Team != Team.None
                   && attacker.Team == victim.Team;
        }

        /// <summary>派生类钩子: 单位死亡。</summary>
        protected virtual void OnDeath(UnitBody u) { }

        /// <summary>
        /// 死亡总线: 由 <c>UnitBody.Died</c> 触发, 负责把击杀**接到计分上**。
        /// <para>为什么需要这一层: 各模式的计分规则不同 (团队竞技看人头, 爆破只在下包/拆包/
        /// 回合胜负上给分), 所以击杀加分做成虚方法由派生类决定。</para>
        /// <para>历史教训: 之前 <c>TeamDeathmatch.ScoreKill()</c> 实现完整却没有任何调用方 ——
        /// 杀人不加分, 整局永远打不完。"实现了但没接线"是这类断链的典型形态。</para>
        /// </summary>
        /// <param name="byUnitId">击杀者 id; -1 表示环境死亡/自杀, 不计分。</param>
        /// <param name="headshot">是否爆头击杀。</param>
        protected virtual void OnKilled(UnitBody victim, int byUnitId, bool headshot)
        {
            // 基类默认不计分。团队竞技在派生类里覆盖它。
            _ = victim; _ = byUnitId; _ = headshot;
        }

        /// <summary>清掉 intel 上的目标物标记 (死亡/复活都要清)。</summary>
        protected static void ClearObjectiveFlags(UnitIntel intel)
        {
            intel.PerformingObjective = false;
            intel.ObjectiveProgress01 = 0f;
            intel.ObjectiveKind = ObjectiveKind.None;
            intel.CarriesBomb = false;
        }

        // ------------------------------------------------------------------
        //  最近受伤时刻 (脱战回血用)
        // ------------------------------------------------------------------

        private readonly Dictionary<int, float> _lastDamageAt = new();

        /// <summary>
        /// 每个单位的"脱战计时"闭包。存起来是为了能在 UnregisterUnit 里退订 ——
        /// 匿名 lambda 直接 += 之后没法 -= (委托实例不同)。
        /// </summary>
        private readonly Dictionary<int, Action<float, bool, Vector3, int>> _regenNotes = new();

        /// <summary>
        /// 每个单位的"受伤广播"闭包 (带上了确定的 victim id, 见 §BG)。
        /// 存起来是为了能在 UnregisterUnit 里退订。
        /// </summary>
        private readonly Dictionary<int, Action<float, bool, Vector3, int>> _damageNotes = new();

        /// <summary>
        /// 记录一次受伤时刻。由于 <c>UnitBody.Damaged</c> 不带 sender,
        /// 受伤归属由**伤害管线** (它知道 attacker/victim) 或本方法显式调用提供。
        /// 团队竞技的脱战回血依赖它。
        /// </summary>
        public void NoteDamage(int unitId, float amount)
        {
            if (amount <= 0f) return;
            _lastDamageAt[unitId] = SimTime;
        }

        /// <summary>该单位最近一次受伤的时刻 (秒)。从未受伤返回 -1。</summary>
        public float LastDamageAt(int unitId)
            => _lastDamageAt.TryGetValue(unitId, out var t) ? t : -1f;

        /// <summary>
        /// 脱战回血: 距上次受伤超过 <c>player.health_regen_delay</c> 后,
        /// 按 <c>player.health_regen_rate</c> 每秒回复。返回 true 表示本次回复了生命。
        /// </summary>
        protected bool ApplyRegen(UnitBody u, float dt)
        {
            if (u == null || u.State != UnitState.Alive) return false;
            if (u.Health >= u.MaxHealth) return false;

            float last = LastDamageAt(u.UnitId);
            if (last < 0f) last = -Cfg.Player.HealthRegenDelay;   // 开局即视为"已脱战"
            if (SimTime - last < Cfg.Player.HealthRegenDelay) return false;

            float before = u.Health;
            u.SetHealth(before + Cfg.Player.HealthRegenRate * dt);
            return u.Health > before;
        }

        // ==================================================================
        //  单位发现 (装配层顺序问题的兜底)
        // ==================================================================

        /// <summary>
        /// 低频重扫场景组 <c>units</c>, 把新出现的单位登记进来。
        /// <para>为什么需要: <see cref="MatchRunner"/> 在 <c>SetupMode</c> 里就调了
        /// <see cref="Start"/>, 而单位是在那之后才 Instantiate 的。
        /// 如果只靠装配层显式 RegisterUnit, 模式开局会一个单位都看不到。</para>
        /// </summary>
        private void ReconcileUnits(float dt)
        {
            _reconcileTimer += dt;
            if (_reconcileTimer < ReconcileInterval) return;
            _reconcileTimer = 0f;

            var tree = GetTree();
            if (tree == null) return;

            Godot.Collections.Array<Node> nodes = tree.GetNodesInGroup(UnitsGroupName);
            if (nodes == null) return;

            foreach (Node n in nodes)
            {
                if (n is not UnitBody body) continue;
                if (_byId.ContainsKey(body.UnitId) && _byId[body.UnitId] == body) continue;
                RegisterUnit(body);
            }
        }

        // ==================================================================
        //  查询辅助
        // ==================================================================

        /// <summary>按 id 取单位体。找不到返回 null。</summary>
        public UnitBody? UnitById(int id)
            => _byId.TryGetValue(id, out var u) ? u : null;

        /// <summary>按 id 取 intel。找不到返回 null。</summary>
        public UnitIntel? IntelById(int id)
            => State.Units.TryGetValue(id, out var i) ? i : null;

        /// <summary>本地玩家对应的单位体。未找到返回 null。</summary>
        public UnitBody? LocalUnit
        {
            get
            {
                int id = State.LocalUnitId;
                if (id >= 0 && _byId.TryGetValue(id, out var u)) return u;
                foreach (var cand in _units)
                    if (cand.IsLocalController) return cand;
                return null;
            }
        }

        /// <summary>某队存活人数。</summary>
        public int AliveCount(Team team)
        {
            int n = 0;
            foreach (var u in _units)
                if (u.Team == team && u.State == UnitState.Alive) n++;
            return n;
        }

        /// <summary>某队总人数。</summary>
        public int TeamCount(Team team)
        {
            int n = 0;
            foreach (var u in _units)
                if (u.Team == team) n++;
            return n;
        }

        /// <summary>对手队伍。</summary>
        public static Team Opposite(Team t) => t switch
        {
            Team.Red => Team.Blue,
            Team.Blue => Team.Red,
            _ => Team.None,
        };

        /// <summary>该队比分 (写入 <see cref="RuntimeState.Scores"/>, 索引 0=红 1=蓝)。</summary>
        public int ScoreOf(Team t) => ScoreIndex(t) >= 0 ? State.Scores[ScoreIndex(t)] : 0;

        /// <summary>给某队加分, 返回加分后的比分。</summary>
        /// <remarks>
        /// <para><b>对局结束后不再加分 (§CC)</b> —— 原来这里没有 MatchOver 闸门。</para>
        /// <para>为什么放在这里而不是各派生类: AddScore 是**唯一**的写分入口,
        /// 一处堵住就覆盖团队竞技与爆破两个模式, 不会有"改了 A 漏了 B"。</para>
        /// <para>危害不是"多几分"这么简单: MatchEndEvent 已经带着最终比分发出去了
        /// (结算横幅 / 计分板都读它), 之后再改 State.Scores 就会让
        /// **画面上显示的胜负与比分互相矛盾** —— 而且是在对局结束后才发生,
        /// 玩家正好在看结算画面时看到。</para>
        /// </remarks>
        public int AddScore(Team t, int points)
        {
            if (MatchOver) return 0;
            int i = ScoreIndex(t);
            if (i < 0 || points == 0) return 0;
            State.Scores[i] += points;
            return State.Scores[i];
        }

        /// <summary>Team -> Scores 数组下标。</summary>
        public static int ScoreIndex(Team t) => t switch
        {
            Team.Red => 0,
            Team.Blue => 1,
            _ => -1,
        };

        /// <summary>设置倒计时并同步到 <see cref="RuntimeState.MatchTimeRemaining"/>。</summary>
        protected void SetTimeRemaining(float seconds)
        {
            State.MatchTimeRemaining = seconds < 0f ? 0f : seconds;
        }

        /// <summary>设置阶段文案并同步到 <see cref="RuntimeState.MatchPhaseText"/>。</summary>
        protected void SetPhaseText(string text)
        {
            State.MatchPhaseText = text ?? "";
        }

        /// <summary>发一条击杀播报 (UI 的 KillFeed 订阅 <c>Bus.Feed</c>)。</summary>
        protected void PublishFeed(string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            Bus.PublishFeed(message);
        }

        /// <summary>击杀播报文本: 攻击者 武器 受害者 [爆头]。</summary>
        protected string FeedLine(UnitBody? attacker, UnitBody victim, string weaponId, bool headshot)
        {
            string a = attacker != null && !string.IsNullOrEmpty(attacker.DisplayName)
                ? attacker.DisplayName
                : (attacker != null ? $"#{attacker.UnitId}" : "环境");
            string v = victim != null && !string.IsNullOrEmpty(victim.DisplayName)
                ? victim.DisplayName
                : (victim != null ? $"#{victim.UnitId}" : "?");
            string w = string.IsNullOrEmpty(weaponId) ? "近战" : weaponId;
            return $"{a}  ▸ {w} ▸  {v}{(headshot ? "  ◈爆头" : "")}";
        }

        /// <summary>击杀播报文本 (只有 id 的版本, 给机器人互杀用)。</summary>
        protected string FeedLineById(int attackerId, int victimId, string weaponId, bool headshot)
        {
            return FeedLine(UnitById(attackerId), UnitById(victimId), weaponId, headshot);
        }

        // ==================================================================
        //  结束对局
        // ==================================================================

        /// <summary>
        /// 结束对局 (幂等)。写入最终比分、发布 <see cref="MatchEndEvent"/>、触发 <see cref="OnMatchEnd"/>。
        /// </summary>
        protected void EndMatch(Team winner, OutcomeReason reason)
        {
            if (MatchOver) return;
            MatchOver = true;

            // 平局统一表达为 Team.None, 结算层不再各自解释
            if (reason == OutcomeReason.Draw) winner = Team.None;

            var outcome = new MatchOutcome(winner, reason,
                State.Scores[0], State.Scores[1], RoundsPlayed, ModeId);

            SetPhaseText(outcome.DescribeWinner());
            SetTimeRemaining(0f);

            Bus.Publish(new MatchEndEvent
            {
                Winner = winner,
                // 【用 DescribeReason(), 不要用 reason.ToString()】
                //
                // 原来写的是 reason.ToString(), 那是**枚举名** ——
                // 玩家看到的是 "TimeUp" / "ScoreLimit" 这种英文标识符。
                // 而 MatchOutcome 早就有 DescribeReason() 给出中文文案
                // ("时间耗尽" / "比分达上限" …), 只是这里没用它。
                //
                // 结算横幅是玩家唯一能看到结束原因的地方, 不能漏英文枚举名。
                Reason = outcome.DescribeReason(),
                RedScore = State.Scores[0],
                BlueScore = State.Scores[1],
            });

            GD.Print($"[Mode] {outcome}");
            OnMatchEnd?.Invoke(outcome);
        }

        /// <summary>已进行的回合数。团队竞技恒为 1, 爆破模式由派生类累加。</summary>
        protected int RoundsPlayed { get; set; } = 1;

        // ==================================================================
        //  出生点选择
        // ==================================================================

        /// <summary>两个出生点的最小间距 (米)。与 MatchRunner.MinSpawnSpacing 同值,
        /// 两处必须一起改 —— 这里管复活选点, 那里管首次出生选点。</summary>
        protected const float MinSpawnSpacing = 1.2f;

        /// <summary>
        /// 给某队挑一个复活点。
        ///
        /// <para><b>策略: 硬淘汰 + 确定性递进</b> (移植自 MatchRunner.PickSafeSpawnFor,
        /// 那段注释是踩坑记录, 别再退回打分法):</para>
        /// <para>第一版只避开"已知敌人", 完全不管友军 → 所有单位挤在同一点,
        /// 14 个角色重叠, 物理引擎互相挤压, 玩家动不了也开不了枪。</para>
        /// <para>第二版加了占用感知但用"打分"方式 (离敌人距离 + 占用距离×0.01)。
        /// 结果仍然重叠 —— 出生点之间只隔 2~3 米, 权重 0.01 让占用距离几乎不影响排名。</para>
        /// <para><b>第三版 (当前): 硬淘汰。</b>
        /// 把所有候选点按"到最近已占用位置的距离"降序排, 从最空的那个开始挑;
        /// 挑完后立刻把它记为已占用, 下一个单位自然挑到次空的。
        /// 这样**同队第 N 个单位一定和第 1..N-1 个不重叠**, 与打分数值无关。</para>
        ///
        /// <para>已占用 = 所有存活单位 (**不分敌友** —— 挤在一起对谁都糟) 加上
        /// 本轮已经挑过的 <c>avoidNear</c> 链。
        /// 敌人判据仍只统计存活单位, 不做"是否被我方发现"过滤 (出生点选择不是绘制行为)。</para>
        ///
        /// <para><b>实测依据</b> (探针 rsprobe, 6 单位同帧死亡后同时复活):
        /// 打分法 (旧版) 最小两两距离 0.00m、15 对里 4 对重叠;
        /// 硬淘汰 (本版) 最小两两距离 2.69m、0 对重叠。</para>
        /// </summary>
        protected Vector3 ChooseSpawn(Team team, Vector3? avoidNear = null)
        {
            var map = Map;
            var fallback = new Vector3(0f, 0f, 0f);
            if (map == null) return fallback;

            List<Vector2> points = map.SpawnPoints(team);
            if (points == null || points.Count == 0)
            {
                // 地图没给该队出生点: 退到安全区中心
                Rect2 safe = map.SafeZone(team);
                if (safe.Size.LengthSquared() > 1e-4f)
                {
                    Vector2 c = safe.GetCenter();
                    return GroundToWorld(c);
                }
                GD.PrintErr($"[Mode] 地图 {map.Id} 没有 {team} 队出生点, 复活点回退到原点");
                return fallback;
            }

            if (points.Count == 1)
                return GroundToWorld(points[0]);

            // ---- 已占用位置: 所有存活单位, 不分敌友 ----
            var occupied = new List<Vector3>();
            foreach (var u in Units)
            {
                if (u == null || u.State != UnitState.Alive) continue;
                occupied.Add(u.GlobalPosition);
            }
            // 同队错开链: 上一轮同队用掉的点也算占用 (硬淘汰版的 avoidNear)
            if (avoidNear.HasValue) occupied.Add(avoidNear.Value);

            // ---- 候选点: 逐个算"到最近占用位置的距离"与"到最近敌人的距离" ----
            var cands = new List<(Vector2 TopDown, float EmptyScore, float EnemyDist)>();
            foreach (var p in points)
            {
                Vector3 cand = GroundToWorld(p);

                float nearestOccupied = float.MaxValue;
                foreach (var o in occupied)
                {
                    float d = cand.DistanceTo(o);
                    if (d < nearestOccupied) nearestOccupied = d;
                }

                float nearestEnemy = NearestEnemyDistanceTopDown(team, p);

                // EmptyScore: 越大越空。被占住的点会得到一个很小的值, 自然排到最后。
                float emptyScore = nearestOccupied == float.MaxValue
                    ? 1000f
                    : nearestOccupied;

                cands.Add((p, emptyScore, nearestEnemy));
            }

            if (cands.Count == 0) return fallback;

            // 排序: 先按"够空" (达到最小间距的都算够空, 它们之间再比离敌人远近),
            //       不够空的排后面。这样既保证不重叠, 又尽量远离敌人。
            cands.Sort((a, b) =>
            {
                bool aFree = a.EmptyScore >= MinSpawnSpacing;
                bool bFree = b.EmptyScore >= MinSpawnSpacing;

                if (aFree != bFree) return aFree ? -1 : 1;      // 空的优先

                if (aFree && bFree)
                    return b.EnemyDist.CompareTo(a.EnemyDist);   // 都空 → 离敌人远的优先

                return b.EmptyScore.CompareTo(a.EmptyScore);     // 都挤 → 相对更空的优先
            });

            return GroundToWorld(cands[0].TopDown);
        }

        /// <summary>该俯视点到最近存活敌人的距离 (米)。无敌人时返回一个很大的数。</summary>
        private float NearestEnemyDistanceTopDown(Team team, Vector2 p)
        {
            float nearest = 9999f;
            Team foe = Opposite(team);

            foreach (var kv in State.Units)
            {
                var i = kv.Value;
                if (i == null || i.Team != foe) continue;
                if (i.State != UnitState.Alive) continue;
                float d = TopDownDistance(p, new Vector2(i.PosX, i.PosZ));
                if (d < nearest) nearest = d;
            }

            return nearest;
        }

        /// <summary>俯视坐标之间的欧氏距离 (地图单位 = 米)。</summary>
        protected static float TopDownDistance(Vector2 a, Vector2 b) => (a - b).Length();

        /// <summary>
        /// 俯视坐标 -> 世界坐标, 高度取该点所在地面的顶面高度。
        /// 不直接写死 0, 是因为地图上有 1.35m 的高台与 1.6m 的壁龛。
        /// </summary>
        protected Vector3 GroundToWorld(Vector2 topDown)
        {
            float top = FloorHeightAt(topDown);
            return MapData.TopDownToWorld(topDown.X, topDown.Y, top + SpawnHover);
        }

        /// <summary>复活时在地面之上留的余量, 防止胶囊嵌进地面被弹飞。</summary>
        private const float SpawnHover = 0.12f;

        /// <summary>某俯视点的地面高度。没有覆盖地面时返回 0。</summary>
        protected float FloorHeightAt(Vector2 topDown)
        {
            var map = Map;
            if (map == null) return 0f;

            float best = 0f;
            bool found = false;
            foreach (var f in map.Floors)
            {
                if (f == null) continue;
                if (!f.Rect.HasPoint(topDown)) continue;
                if (!found || f.Top > best) { best = f.Top; found = true; }
            }
            return found ? best : 0f;
        }

        /// <summary>朝地图中心的方向角 (弧度, 0 = +X)。复活朝向用。</summary>
        protected float YawTowardMapCenter(Vector3 worldPos)
        {
            var map = Map;
            if (map == null) return 0f;
            Vector2 c = map.Bounds.GetCenter();
            Vector2 to = c - MapData.WorldToTopDown(worldPos);
            if (to.LengthSquared() < 1e-4f) return 0f;
            // 【符号推导 —— 原来写 atan2(-to.Y, to.X), 朝向正好背对地图中心】
            //
            // 契约 §0: forward = (cos yaw, 0, −sin yaw), 而俯视 = (x, −z):
            //   俯视 to = (Δx, −Δz)  ⇒  Δz = −to.Y
            //   解 cos yaw ∝ Δx, −sin yaw ∝ Δz ⇒ yaw = atan2(−Δz, Δx) = atan2(to.Y, to.X)。
            // 旧代码写的是 atan2(−to.Y, to.X) = −yaw 的镜像 —— 红方出生点 (38,8)
            // 到中心 (32,32): to=(−6, 24), 应为 +104° (面向中心), 旧代码给 −104°
            // (背对中心)。玩家一进对局镜头就朝地图边缘的灰色虚空, 以为"角色在地图外面"。
            return MathF.Atan2(to.Y, to.X);
        }

        /// <summary>复活一个单位: 挑点 -> 设位置/满血 -> 清目标物标记 -> 重置受伤记录。
        /// 返回实际使用的世界坐标 (给特效/播报用)。</summary>
        /// <remarks>
        /// <para><b>本方法不带 MatchOver 闸门</b> —— 需要"对局结束后不许再复活"的派生类,
        /// 必须自己先判 <see cref="MatchOver"/>。见 TeamDeathmatch.OnDeath 的说明:
        /// 复活不是由 OnTick 触发的, 所以 Tick 里那道 `if (MatchOver) return` 拦不住它。</para>
        /// </remarks>
        protected Vector3 RespawnUnit(UnitBody u, Vector3? avoidNear = null)
        {
            if (u == null) return Vector3.Zero;

            Vector3 pos = ChooseSpawn(u.Team, avoidNear);
            float yaw = YawTowardMapCenter(pos);
            u.Respawn(pos, yaw);

            var intel = State.GetOrCreate(u.UnitId);
            ClearObjectiveFlags(intel);
            intel.DiedAt = -1f;
            intel.Reloading = false;
            intel.Yaw = yaw;
            _lastDamageAt.Remove(u.UnitId);

            // 本地玩家的镜头必须跟着身体转, 否则会出现"身体朝前、画面朝后"。
            // 走 Godot 的 call 机制找 PlayerController, 避免模式模块硬依赖具体控制器类型。
            if (u.IsLocalController)
                TryCallRespawnOnController(u, pos, yaw);
            else
                TryResetBotOnRespawn(u, pos, yaw);

            OnRespawned(u, pos);
            return pos;
        }

        /// <summary>
        /// 唤醒/复位非本地单位 (机器人) 的 <c>BotBrain</c> 与武器 —— 统一复活出口。
        ///
        /// <para><b>为什么必须在这里</b>: 复活已收敛到模式层后, 机器人死亡时
        /// BotBrain 进入 <c>BotState.Dead</c>, 而它的 <c>Think()</c> 里
        /// <c>case BotState.Dead: break;</c> 没有任何出口; 模式层原来只调了
        /// <c>UnitBody.Respawn</c> (身体活了) 从没通知 BotBrain —— 于是 TDM 复活后的
        /// 机器人、爆破第 2 回合起所有机器人站在出生点一动不动,
        /// 第 1 回合幸存的机器人也带着上一回合的状态/巡逻路线/赶路锁存进入新回合。</para>
        ///
        /// <para>放在 <see cref="RespawnUnit"/> 这一个出口, TDM 的 <c>TickRespawns</c>
        /// 与爆破的 <c>SpawnAllForRound</c> 都自动覆盖。武器也在这里补弹:
        /// <c>WeaponInstance.ResetForRespawn</c> 内部调 <c>RefillAmmo</c>
        /// (原来机器人 150 发打完就整局永久空枪)。</para>
        /// </summary>
        private void TryResetBotOnRespawn(UnitBody u, Vector3 pos, float yaw)
        {
            var brain = FindBotBrain(u);
            if (brain == null)
            {
                // 非本地单位却没有 BotBrain = 装配缺失, 要能被发现。
                // 只对 "bots" 组内的单位报错: 避免测试里手工注册、本来就没有 AI 的单位刷假警告。
                if (u.IsInGroup("bots"))
                    GD.PrintErr($"[Mode] 机器人单位 {u.UnitId} 复活, 但没找到 BotBrain 子节点 —— 它将卡在旧状态不动");
                return;
            }

            brain.ResetForRespawn(pos, yaw);

            // 机器人武器是 UnitBody 的子节点 (MatchRunner.AttachBot 命名为 BotWeapon)。
            var wpn = FindNodeByPartialName(u, "BotWeapon") as WeaponInstance;
            wpn?.ResetForRespawn();
        }

        /// <summary>
        /// 在单位的子树里找 BotBrain (MatchRunner.AttachBot 把它挂成 UnitBody 的子节点,
        /// 命名 <c>BotBrain_{UnitId}</c>)。与 <see cref="TryCallRespawnOnController"/>
        /// 一样按名字片段找, 避免模式模块硬依赖 AI 模块的具体装配方式。
        /// </summary>
        protected static AI.BotBrain? FindBotBrain(UnitBody u)
            => u == null ? null : FindNodeByPartialName(u, "BotBrain") as AI.BotBrain;

        /// <summary>
        /// 通知本地控制器执行复活 (重置武器/相机)。
        /// 找不到控制器节点时打警告而不是静默失败 —— 这属于装配缺失, 必须能被发现。
        /// </summary>
        private void TryCallRespawnOnController(UnitBody u, Vector3 pos, float yaw)
        {
            Node? ctrl = FindNodeByPartialName(u, "PlayerController")
                         ?? FindNodeByPartialName(u.GetParent(), "PlayerController");
            if (ctrl == null)
            {
                GD.PrintErr($"[Mode] 本地单位 {u.UnitId} 复活, 但没找到 PlayerController 节点, 相机/武器未重置");
                return;
            }
            if (!ctrl.HasMethod("Respawn"))
            {
                GD.PrintErr($"[Mode] {ctrl.Name} 没有 Respawn(Vector3, float) 方法, 无法重置本地控制器");
                return;
            }

            ctrl.Call("Respawn", pos, yaw);
        }

        /// <summary>在节点子树里按名字片段找第一个匹配节点 (深度优先)。</summary>
        private static Node? FindNodeByPartialName(Node? root, string partialName)
        {
            if (root == null) return null;
            foreach (Node child in root.GetChildren())
            {
                if (child == null) continue;
                string n = child.Name.ToString();
                if (n.Contains(partialName)) return child;
                Node? deeper = FindNodeByPartialName(child, partialName);
                if (deeper != null) return deeper;
            }
            return null;
        }

        /// <summary>派生类钩子: 单位已复活。</summary>
        protected virtual void OnRespawned(UnitBody u, Vector3 worldPos) { }

        // ==================================================================
        //  展示名
        // ==================================================================

        /// <summary>派生类给出中文展示名。</summary>
        protected abstract string DisplayNameOf();

        /// <summary>队伍展示名 (data/config_global.yaml 的 teams 段, 缺省用内置原创名)。</summary>
        protected string TeamLabel(Team t)
        {
            var map = Cfg.Teams;
            if (map != null)
            {
                if (t == Team.Red && map.ContainsKey("red")) return map["red"];
                if (t == Team.Blue && map.ContainsKey("blue")) return map["blue"];
            }
            return t == Team.Red ? "赤焰" : (t == Team.Blue ? "苍流" : "中立");
        }
    }
}