using Godot;
using IronFlow.Combat;
using IronFlow.Core;
using IronFlow.Game;
using System;
using System.Collections.Generic;

namespace IronFlow.Modes
{
    /// <summary>爆破模式的回合阶段。</summary>
    public enum DemolitionPhase : byte
    {
        /// <summary>回合准备: 倒计时, 目标物锁定。时长 = match.bomb_round_prep。</summary>
        PreRound = 0,

        /// <summary>交火: 进攻方推包点下包。时长 = match.bomb_round_time。</summary>
        Live = 1,

        /// <summary>C4 已放置: 进攻方守, 防守方拆。时长 = bomb.explosion_delay_after_plant。</summary>
        Planted = 2,

        /// <summary>回合结束展示: 停顿后开下一回合。</summary>
        RoundEnd = 3,
    }

    /// <summary>
    /// 爆破模式 (DEMOLITION) —— 回合制攻防。
    ///
    /// <para>回合流程: <see cref="DemolitionPhase.PreRound"/> → <see cref="DemolitionPhase.Live"/>
    /// → (下包) <see cref="DemolitionPhase.Planted"/> → <see cref="DemolitionPhase.RoundEnd"/> → 下一回合。</para>
    ///
    /// <para><b>同时实现两套目标物接口</b>, 因为玩家与机器人走的是两条不同的驱动路径:</b>
    /// <list type="bullet">
    /// <item><see cref="IronFlow.Player.IPlayerObjectiveHandler"/> —— PlayerController 按住
    /// <c>use_objective</c> 时每帧调 <c>CanPlant/CanDefuse/BeginPlant/BeginDefuse/CancelObjective</c>,
    /// 它不带 delta, 所以**进度推进放在本类的 Tick 里**, Begin* 只登记"谁在按住"。</item>
    /// <item><see cref="IronFlow.AI.IObjectiveHandler"/> —— BotBrain 调
    /// <c>BeginObjective/CancelObjective/IsObjectiveActive</c> 登记/观察;
    /// 进度推进**唯一**由本类每帧的 <see cref="TickBotObjectives"/> 负责
    /// (BotBrain 不再自带 dt 推进 —— 两处都推 = 2 倍速, §CJ)。</item>
    /// </list>
    /// 两条路径最终都汇到 <see cref="AdvanceObjective"/> 一处推进, 数值规则完全一致。
    /// 两组方法签名不冲突 (有无 UnitBody 参数), 因此不需要显式接口实现。</para>
    ///
    /// <para><b>C4 状态全部写进 <see cref="RuntimeState.Bomb"/></b> —— 雷达与战术大地图读的就是它。</para>
    /// </summary>
    public partial class Demolition : MatchMode,
        IronFlow.Player.IPlayerObjectiveHandler,
        IronFlow.AI.IObjectiveHandler
    {
        // ==================================================================
        //  常量 (全部标注来源配置键)
        // ==================================================================

        /// <summary>准备阶段时长: match.bomb_round_prep。</summary>
        private float PrepTime => Cfg.Match.BombRoundPrep;

        /// <summary>冻结时长: match.bomb_freeze_time —— 准备阶段最前面这段"什么都不能做"。</summary>
        private float FreezeTime => Cfg.Match.BombFreezeTime;

        /// <summary>交火阶段时长: match.bomb_round_time。</summary>
        private float RoundTime => Cfg.Match.BombRoundTime;

        /// <summary>下包后剩余时间: match.bomb_defuse_time (起爆引信的兜底值)。</summary>
        private float DefuseWindow => Cfg.Match.BombDefuseTime;

        /// <summary>下包引信: bomb.explosion_delay_after_plant (为 0 时退到 match.bomb_defuse_time)。</summary>
        private float FuseTime => Cfg.Bomb.ExplosionDelayAfterPlant > 0f
            ? Cfg.Bomb.ExplosionDelayAfterPlant
            : DefuseWindow;

        /// <summary>无包拆弹耗时: bomb.defuse_hold_time。</summary>
        private float DefuseHold => Cfg.Bomb.DefuseHoldTime;

        /// <summary>有拆弹器耗时: bomb.defuse_hold_time_kit。</summary>
        private float DefuseHoldKit => Cfg.Bomb.DefuseHoldTimeKit;

        /// <summary>下包耗时: bomb.plant_hold_time。</summary>
        private float PlantHold => Cfg.Bomb.PlantHoldTime;

        /// <summary>受击是否打断下包: bomb.plant_interrupt_damage。</summary>
        private bool PlantInterrupt => Cfg.Bomb.PlantInterruptDamage;

        /// <summary>受击是否打断拆包: bomb.defuse_interrupt_damage。</summary>
        private bool DefuseInterrupt => Cfg.Bomb.DefuseInterruptDamage;

        /// <summary>爆炸半径: bomb.explosion_radius。</summary>
        private float BlastRadius => Cfg.Bomb.ExplosionRadius;

        /// <summary>爆炸中心最大伤害: bomb.explosion_damage_max。</summary>
        private float BlastDamage => Cfg.Bomb.ExplosionDamageMax;

        /// <summary>先赢几回合: match.bomb_rounds_to_win。</summary>
        private int RoundsToWin => Cfg.Match.BombRoundsToWin;

        /// <summary>第几回合换边: match.bomb_sideswap_round。</summary>
        private int SideSwapRound => Cfg.Match.BombSideswapRound;

        // ---- 无对应配置键的空间阈值 (米)。集中在这里便于调参, 并说明为何没有键 ----

        /// <summary>拆包需要离 C4 多近 (米)。config 里没有这个键, 取贴近"蹲下能摸到包"的距离。</summary>
        private const float DefuseReachMeters = 2.2f;

        /// <summary>拾取/放下掉落 C4 的半径 (米)。同样无配置键, 取"弯腰能捡到"的距离。</summary>
        private const float PickupRadiusMeters = 2.4f;

        /// <summary>回合结束的展示停顿 (秒)。config 无 round_end_delay 键, 用冻结时长代替, 保证可调。</summary>
        private float RoundEndPause => FreezeTime > 0f ? FreezeTime : 3f;

        // ==================================================================
        //  身份
        // ==================================================================

        public override string ModeId => "demolition";

        protected override string DisplayNameOf() => "爆破模式";

        // ==================================================================
        //  运行时状态
        // ==================================================================

        private DemolitionPhase _phase = DemolitionPhase.PreRound;

        /// <summary>当前阶段 (只读, 给 HUD/调试)。</summary>
        public DemolitionPhase Phase => _phase;

        /// <summary>当前回合序号 (1 起)。</summary>
        public int CurrentRound { get; private set; } = 1;

        /// <summary>红队赢下的回合数。</summary>
        public int RoundWinsRed { get; private set; }

        /// <summary>蓝队赢下的回合数。</summary>
        public int RoundWinsBlue { get; private set; }

        /// <summary>本回合的进攻方 (持 C4)。换边后会翻转。</summary>
        private Team _attackTeam = Team.Red;

        /// <summary>阶段剩余时间 (秒)。</summary>
        private float _phaseRemaining;

        /// <summary>回合结束后的停顿计时。</summary>
        private float _roundEndTimer;

        /// <summary>已选定的包点 ("A" / "B")。每回合开始时决定。</summary>
        private string _targetSiteId = "A";

        // ---- 目标物驱动登记 ----

        /// <summary>正在按住下包的玩家单位 id (-1 = 无)。</summary>
        private int _plantHeldBy = -1;

        /// <summary>正在按住拆包的玩家单位 id (-1 = 无)。</summary>
        private int _defuseHeldBy = -1;

        /// <summary>正在被机器人推进目标物的单位 id。</summary>
        private readonly HashSet<int> _botObjectiving = new();

        /// <summary><see cref="TickBotObjectives"/> 遍历用的暂存表 (避免枚举中被修改)。</summary>
        private readonly List<int> _botObjectivesScratch = new();

        /// <summary>各单位挂上的"受伤回调", 注销时必须用**同一个委托实例**摘掉。</summary>
        private readonly Dictionary<int, Action<float, bool, Vector3, int>> _damageHooks = new();

        /// <summary>各单位的下包进度 (秒)。</summary>
        private readonly Dictionary<int, float> _plantProgress = new();

        /// <summary>各单位的拆包进度 (秒)。</summary>
        private readonly Dictionary<int, float> _defuseProgress = new();

        /// <summary>本回合是否已播报过"有人在下包" (避免每次中断都刷一遍)。</summary>
        private bool _plantAnnounced;

        /// <summary>机器人自动拆包: 站在 C4 上的连续秒数, 超过阈值就开始拆。</summary>
        private readonly Dictionary<int, float> _botStandOnBomb = new();

        // ==================================================================
        //  启动
        // ==================================================================

        protected override void OnStart()
        {
            RoundsPlayed = 0;
            RoundWinsRed = 0;
            RoundWinsBlue = 0;
            CurrentRound = 0;
            _attackTeam = Team.Red;       // 首回合赤焰进攻
            _plantAnnounced = false;

            // C4 初始不在场上
            State.Bomb = new BombIntel { Present = false, Planted = false };
            SetTimeRemaining(0f);

            GD.Print($"[Demo] 开始: 先赢 {RoundsToWin} 回合, 第 {SideSwapRound} 回合换边, " +
                     $"下包 {PlantHold:0.#}s, 拆包 {DefuseHold:0.#}s, 引信 {FuseTime:0.#}s");

            BeginRound();
        }

        // ==================================================================
        //  回合生命周期
        // ==================================================================

        /// <summary>开新回合: 选包点、定进攻方、发 C4、进入准备阶段。</summary>
        private void BeginRound()
        {
            CurrentRound += 1;
            RoundsPlayed = CurrentRound;

            // 换边: 到了 bomb_sideswap_round 回合, 攻防互换 (分数仍按队伍记, 只有"角色"翻转)
            if (SideSwapRound > 0 && CurrentRound == SideSwapRound + 1)
            {
                _attackTeam = Opposite(_attackTeam);
                PublishFeed($"—— 第 {CurrentRound} 回合: 攻防互换, {TeamLabel(_attackTeam)} 转为进攻方 ——");
            }

            _targetSiteId = PickTargetSite();
            _phase = DemolitionPhase.PreRound;
            _phaseRemaining = PrepTime;
            _plantAnnounced = false;

            _plantHeldBy = -1;
            _defuseHeldBy = -1;
            _botObjectiving.Clear();
            _plantProgress.Clear();
            _defuseProgress.Clear();
            _damageHooks.Clear();
            _botStandOnBomb.Clear();

            // 全员回到各自出生点, 清掉上一回合的 C4 痕迹
            ResetBombIntel();
            SpawnAllForRound();

            SetTimeRemaining(_phaseRemaining);
            UpdatePhaseText();

            PublishFeed($"第 {CurrentRound} 回合 · 目标包点 {_targetSiteId} · 进攻方 {TeamLabel(_attackTeam)}");
            GD.Print($"[Demo] 回合 {CurrentRound} 开始: 包点 {_targetSiteId}, 进攻 {TeamLabel(_attackTeam)}");
        }

        /// <summary>
        /// 本回合的包点。当前地图只有 A/B 两个包点 POI, 随机二选一
        /// (用确定性种子, 便于复现); 只有一个时直接用那个。
        /// </summary>
        private string PickTargetSite()
        {
            var map = Map;
            if (map == null) return "A";

            MapPoi? a = map.FindPoiByKind("site_a");
            MapPoi? b = map.FindPoiByKind("site_b");

            if (a == null && b == null)
            {
                GD.PrintErr("[Demo] 地图没有 site_a / site_b 兴趣点, 包点回退到 A (将使用地图中心)");
                return "A";
            }
            if (a == null) return "B";
            if (b == null) return "A";

            return Rng.Next(2) == 0 ? "A" : "B";
        }

        /// <summary>把 C4 intel 清干净 (雷达上的 C4 标记随即消失)。</summary>
        private void ResetBombIntel()
        {
            State.Bomb = new BombIntel
            {
                Present = false,
                Planted = false,
                Defused = false,
                Exploded = false,
                CarrierTeam = Team.None,
                CarrierUnitId = -1,
                SiteId = "",
                PlantX = 0f,
                PlantZ = 0f,
                TimeToExplode = -1f,
                DefuseProgress01 = 0f,
                BeingDefused = false,
            };

            foreach (var kv in State.Units)
            {
                var i = kv.Value;
                if (i == null) continue;
                i.CarriesBomb = false;
                i.HasDroppedBombMarker = false;
                i.DroppedBombX = 0f;
                i.DroppedBombZ = 0f;
            }
        }

        /// <summary>全员复位到出生点 (回合制没有中途复活)。</summary>
        private void SpawnAllForRound()
        {
            if (Map == null)
            {
                GD.PrintErr("[Demo] 地图缺失, 无法布防回合");
                return;
            }

            foreach (Team t in new[] { Team.Red, Team.Blue })
            {
                Vector3? prev = null;
                foreach (var u in Units)
                {
                    if (u == null || u.Team != t) continue;
                    prev = RespawnUnit(u, prev);
                }
            }

            AssignBombCarrier();

            // 【发完 C4 后再复位一次每个机器人】
            // 上一轮循环里的 RespawnUnit 已经通过 MatchMode.RespawnUnit 把每个 BotBrain
            // 从 Dead/旧状态唤醒并重置 (角色/状态/巡逻路线/赶路锁存 + 补弹);
            // 但那一刻 C4 还没发出去, AssignRole 看不出谁是持包者。
            // 这里再 ResetForRespawn 一次: 持包者按 AssignRole 的规则重新算成
            // Attacker, 巡逻路线按新身份重建 (位置/朝向保持刚挑好的出生点不变)。
            foreach (var u in Units)
            {
                if (u == null || u.IsLocalController) continue;
                FindBotBrain(u)?.ResetForRespawn(u.GlobalPosition, u.GlobalRotation.Y);
            }
        }

        /// <summary>
        /// 发 C4 给进攻方。
        ///
        /// <para><b>优先给机器人, 本地玩家只在没有机器人时才拿。</b></para>
        ///
        /// <para>原来的写法是"取进攻方 id 最小的存活单位", 而**本地玩家永远是 id=1**,
        /// 于是每一局 C4 都在玩家手上。这在"玩家会玩"的前提下没问题,
        /// 但它带来一个实际后果: **机器人永远不会持包, 于是下包这条链路
        /// 在没有真人操作时就完全跑不起来** —— 无论是 headless 测试还是
        /// "玩家阵亡等待复活"的那段时间, 包都停在原地没人动。</para>
        ///
        /// <para>改成优先机器人之后:</para>
        /// <list type="bullet">
        /// <item>玩家仍然**经常**能拿到包 (机器人数量少时按奇偶轮换会轮到少数机器人,
        ///      而且玩家可以在回合里把包传给队友/捡回来)</item>
        /// <item>更重要的是: **机器人会真的去下包**, 爆破模式在无人操作时也能自己跑完,
        ///      这对测试与"观战"都是必要的</item>
        /// </list>
        ///
        /// <para>选哪个机器人: 取该队 id 最小的**机器人** (确定性, 不随机,
        /// 免得每回合换人 —— 同 <c>AssignRole</c> 的做法)。</para>
        /// </summary>
        private void AssignBombCarrier()
        {
            UnitBody? carrier = null;

            foreach (var u in Units)
            {
                if (u == null || u.Team != _attackTeam) continue;
                // 本地控制器持有的单位不优先 —— 它是玩家
                if (u.IsLocalController) continue;
                if (carrier == null || u.UnitId < carrier.UnitId) carrier = u;
            }

            // 进攻方没有机器人 (例如全是真人) → 退回"任意最小 id", 可能是玩家
            if (carrier == null)
            {
                foreach (var u in Units)
                {
                    if (u == null || u.Team != _attackTeam) continue;
                    if (carrier == null || u.UnitId < carrier.UnitId) carrier = u;
                }
            }

            if (carrier == null)
            {
                GD.PrintErr($"[Demo] {TeamLabel(_attackTeam)} 队没有单位, 本回合无法发 C4");
                return;
            }

            SetCarrier(carrier, dropMarker: false);
            PublishFeed($"{TeamLabel(_attackTeam)} 持有 C4: {carrier.DisplayName}");
        }

        /// <summary>把 C4 交给某个单位 (dropMarker=true 表示原地掉落)。</summary>
        private void SetCarrier(UnitBody? u, bool dropMarker)
        {
            var bomb = State.Bomb;

            // 先清掉旧持包者身上的标记
            foreach (var kv in State.Units)
            {
                var i = kv.Value;
                if (i != null) i.CarriesBomb = false;
            }

            if (u == null)
            {
                bomb.Present = false;
                bomb.CarrierTeam = Team.None;
                bomb.CarrierUnitId = -1;
                return;
            }

            bomb.Present = true;
            bomb.CarrierTeam = u.Team;
            bomb.CarrierUnitId = u.UnitId;

            var intel = State.GetOrCreate(u.UnitId);
            intel.CarriesBomb = true;

            if (dropMarker)
            {
                // 掉落: 在 intel 上留一个地图标记, 大地图会画出来
                intel.HasDroppedBombMarker = true;
                intel.DroppedBombX = u.GlobalPosition.X;
                intel.DroppedBombZ = u.GlobalPosition.Z;
            }
            else
            {
                intel.HasDroppedBombMarker = false;
            }
        }

        /// <summary>当前 C4 携带者 (未携带/已掉落/已放置返回 null)。</summary>
        private UnitBody? CarrierUnit()
        {
            int id = State.Bomb.CarrierUnitId;
            return id >= 0 ? UnitById(id) : null;
        }

        // ==================================================================
        //  每帧
        // ==================================================================

        protected override void OnTick(float delta)
        {
            switch (_phase)
            {
                case DemolitionPhase.PreRound: TickPreRound(delta); break;
                case DemolitionPhase.Live: TickLive(delta); break;
                case DemolitionPhase.Planted: TickPlanted(delta); break;
                case DemolitionPhase.RoundEnd: TickRoundEnd(delta); break;
            }

            // C4 拾取/放下与阶段无关, 任何时候都可能发生
            TickBombHandling(delta);

            // 击杀计分 (爆破模式同样计击杀分)
            TickElimination();
        }

        // ------------------------------------------------------------------
        //  准备阶段
        // ------------------------------------------------------------------

        private void TickPreRound(float delta)
        {
            _phaseRemaining -= delta;
            if (_phaseRemaining <= 0f)
            {
                _phase = DemolitionPhase.Live;
                _phaseRemaining = RoundTime;
                UpdatePhaseText();
                PublishFeed("—— 交火开始 ——");
                return;
            }

            SetTimeRemaining(_phaseRemaining);
            UpdatePhaseText();
        }

        // ------------------------------------------------------------------
        //  交火阶段
        // ------------------------------------------------------------------

        private void TickLive(float delta)
        {
            _phaseRemaining -= delta;

            TickObjectiveActors(delta);
            TickBotAutoDefuse(delta);

            if (_phaseRemaining <= 0f)
            {
                _phaseRemaining = 0f;
                // 时间耗尽且没下包: 防守方守住了回合
                EndRound(_attackTeam.Other(), "时间耗尽, 防守方守住回合", OutcomeReason.TimeUp,
                    Cfg.Scoring.RoundWinTime);
                return;
            }

            SetTimeRemaining(_phaseRemaining);
            UpdatePhaseText();
        }

        // ------------------------------------------------------------------
        //  已下包阶段
        // ------------------------------------------------------------------

        private void TickPlanted(float delta)
        {
            _phaseRemaining -= delta;
            State.Bomb.TimeToExplode = Math.Max(0f, _phaseRemaining);

            TickObjectiveActors(delta);
            TickBotAutoDefuse(delta);

            if (_phaseRemaining <= 0f)
            {
                Detonate();
                return;
            }

            SetTimeRemaining(_phaseRemaining);
            UpdatePhaseText();
        }

        // ------------------------------------------------------------------
        //  回合结束
        // ------------------------------------------------------------------

        private void TickRoundEnd(float delta)
        {
            _roundEndTimer -= delta;
            SetTimeRemaining(Math.Max(0f, _roundEndTimer));

            if (_roundEndTimer > 0f) return;

            // 达到回合数上限 -> 结束整场
            if (RoundWinsRed >= RoundsToWin || RoundWinsBlue >= RoundsToWin)
            {
                FinishMatchByRounds();
                return;
            }
            // 回合打满 (双方各赢一半且总数为偶) 也收尾, 避免无限回合
            int total = RoundWinsRed + RoundWinsBlue;
            if (RoundsToWin > 0 && total >= RoundsToWin * 2)
            {
                FinishMatchByRounds();
                return;
            }

            BeginRound();
        }

        /// <summary>按回合数判定整场胜负 (平则比总分)。</summary>
        private void FinishMatchByRounds()
        {
            Team winner;
            OutcomeReason reason;

            if (RoundWinsRed == RoundWinsBlue)
            {
                // 回合数打平: 比累计分
                int red = State.Scores[0], blue = State.Scores[1];
                winner = red == blue ? Team.None : (red > blue ? Team.Red : Team.Blue);
                reason = red == blue ? OutcomeReason.Draw : OutcomeReason.ScoreLimit;
            }
            else
            {
                winner = RoundWinsRed > RoundWinsBlue ? Team.Red : Team.Blue;
                reason = OutcomeReason.Elimination;   // 回合制里"赢下足够回合"本质是消灭/压制对手
            }

            EndMatch(winner, reason);
        }

        // ==================================================================
        //  回合结算
        // ==================================================================

        /// <summary>
        /// 结束一个回合。
        /// </summary>
        /// <param name="winner">获胜队伍; <see cref="Team.None"/> = 双方都没做成 (罕见)。</param>
        /// <param name="reasonText">播报用短句。</param>
        /// <param name="outcome">整场原因枚举 (回合结束时只用于播报, 不直接结束整场)。</param>
        /// <param name="roundPoints">该回合的回合分 (来自 scoring.* 配置)。</param>
        private void EndRound(Team winner, string reasonText, OutcomeReason outcome, int roundPoints)
        {
            if (_phase == DemolitionPhase.RoundEnd) return;   // 幂等

            _phase = DemolitionPhase.RoundEnd;
            _roundEndTimer = RoundEndPause;

            if (roundPoints > 0) AddScore(winner, roundPoints);
            if (winner == Team.Red) RoundWinsRed += 1;
            else if (winner == Team.Blue) RoundWinsBlue += 1;

            // 目标物状态收尾
            State.Bomb.BeingDefused = false;
            State.Bomb.DefuseProgress01 = 0f;
            _plantHeldBy = -1;
            _defuseHeldBy = -1;
            _plantProgress.Clear();
            _defuseProgress.Clear();

            Bus.Publish(new RoundEndEvent
            {
                Winner = winner,
                Reason = reasonText,
                RedScore = State.Scores[0],
                BlueScore = State.Scores[1],
                RoundIndex = CurrentRound,
            });

            PublishFeed($"第 {CurrentRound} 回合结束 · {reasonText} · " +
                        $"{TeamLabel(Team.Red)} {RoundWinsRed} : {RoundWinsBlue} {TeamLabel(Team.Blue)}");
            GD.Print($"[Demo] 回合 {CurrentRound} 结束: {reasonText} ({RoundWinsRed}:{RoundWinsBlue})");

            SetPhaseText($"回合结束 · {reasonText}");
            SetTimeRemaining(_roundEndTimer);
            _ = outcome;
        }

        // ==================================================================
        //  阶段文案 (写进 RuntimeState, HUD/雷达共用)
        // ==================================================================

        private void UpdatePhaseText()
        {
            string head = _attackTeam == Team.Red ? "赤焰进攻" : "苍流进攻";
            string body;

            switch (_phase)
            {
                case DemolitionPhase.PreRound:
                    bool frozen = _phaseRemaining > PrepTime - FreezeTime && FreezeTime > 0f;
                    body = frozen ? "冻结" : "准备";
                    break;
                case DemolitionPhase.Live:
                    body = $"交火 · 包点 {_targetSiteId}";
                    break;
                case DemolitionPhase.Planted:
                    body = $"C4 已放置 {_targetSiteId} · 拆除或守死";
                    break;
                default:
                    body = "回合结束";
                    break;
            }

            SetPhaseText($"{body} · {head} · {RoundWinsRed} : {RoundWinsBlue}");
        }

        // ==================================================================
        //  C4 拾取 / 放下 (use_objective 键)
        // ==================================================================

        /// <summary>
        /// C4 的拾取与放下。
        /// <para>为什么由模式自己轮询按键: <c>use_objective</c> 已经被 PlayerController 用于
        /// "按住下包/拆包"。为了避免同一个键既捡包又开始下包, 这里的拾取/放下**只在
        /// 当前既不能下包也不能拆包时**才响应 —— 语义上正好互斥:
        /// 站在包点里持包 = 下包; 拿着包不在包点 = 放下; 附近有掉落的包 = 捡起。</para>
        /// </summary>
        private void TickBombHandling(float delta)
        {
            _ = delta;

            var local = LocalUnit;
            if (local == null || local.State != UnitState.Alive) return;

            var bomb = State.Bomb;

            // 已经放置/爆炸/被拆的 C4 不能再捡
            if (bomb.Planted || bomb.Exploded || bomb.Defused) return;

            // 正在下包/拆包时不响应拾放
            if (_plantHeldBy >= 0 || _defuseHeldBy >= 0) return;
            if (CanPlant() || CanDefuse()) return;

            if (!Input.IsActionJustPressed("use_objective")) return;

            // 1) 自己持包 -> 放下
            if (bomb.CarrierUnitId == local.UnitId)
            {
                DropBomb(local);
                return;
            }

            // 2) 自己是进攻方且附近有掉落的包 -> 捡起
            if (local.Team != _attackTeam) return;
            TryPickupDroppedBomb(local);
        }

        /// <summary>放下 C4: 清掉携带标记, 在脚下留一个掉落标记。</summary>
        private void DropBomb(UnitBody u)
        {
            SetCarrier(u, dropMarker: true);
            State.Bomb.CarrierUnitId = -1;
            State.Bomb.CarrierTeam = Team.None;

            var intel = State.GetOrCreate(u.UnitId);
            PublishFeed($"{intel.Name} 放下了 C4");
            GD.Print($"[Demo] C4 被放下于 ({u.GlobalPosition.X:0.#}, {u.GlobalPosition.Z:0.#})");
        }

        /// <summary>捡起附近掉落的 C4。</summary>
        private void TryPickupDroppedBomb(UnitBody u)
        {
            float bestDist = float.MaxValue;
            int bestId = -1;

            foreach (var kv in State.Units)
            {
                var i = kv.Value;
                if (i == null || !i.HasDroppedBombMarker) continue;

                float dx = i.DroppedBombX - u.GlobalPosition.X;
                float dz = i.DroppedBombZ - u.GlobalPosition.Z;
                float d = (float)Math.Sqrt(dx * dx + dz * dz);
                if (d > PickupRadiusMeters) continue;
                if (d < bestDist) { bestDist = d; bestId = i.Id; }
            }

            if (bestId < 0) return;

            var marker = State.Units[bestId];
            marker.HasDroppedBombMarker = false;
            SetCarrier(u, dropMarker: false);

            PublishFeed($"{u.DisplayName} 捡起了 C4");
            GD.Print($"[Demo] C4 被 {u.DisplayName} 捡起");
        }

        // ==================================================================
        //  IPlayerObjectiveHandler  (PlayerController 驱动)
        // ==================================================================

        /// <summary>当前是否可以下包: 持包 + 站在本回合包点内 + 处于交火阶段 + 尚未下包。</summary>
        public bool CanPlant()
        {
            if (_phase != DemolitionPhase.Live) return false;
            if (State.Bomb.Planted) return false;

            var local = LocalUnit;
            if (local == null || local.State != UnitState.Alive) return false;
            if (State.Bomb.CarrierUnitId != local.UnitId) return false;
            if (local.Team != _attackTeam) return false;

            return SiteOf(local) == _targetSiteId;
        }

        /// <summary>当前是否可以拆包: C4 已放置 + 本人在拆包范围内 + 属于防守方。</summary>
        public bool CanDefuse()
        {
            if (_phase != DemolitionPhase.Planted) return false;
            if (!State.Bomb.Planted) return false;

            var local = LocalUnit;
            if (local == null || local.State != UnitState.Alive) return false;
            if (local.Team == _attackTeam) return false;

            return WithinDefuseReach(local);
        }

        /// <summary>
        /// 开始下包。PlayerController 按住期间每帧调一次, 因此必须幂等 ——
        /// 已经在下包就什么都不做, 进度由 <see cref="OnTick"/> 推进。
        /// </summary>
        public void BeginPlant()
        {
            if (_phase != DemolitionPhase.Live || State.Bomb.Planted) return;

            var local = LocalUnit;
            if (local == null || local.State != UnitState.Alive) return;
            if (State.Bomb.CarrierUnitId != local.UnitId) return;

            _defuseHeldBy = -1;
            _defuseProgress.Remove(local.UnitId);

            if (_plantHeldBy == local.UnitId) return;   // 已在按住, 不重置进度

            _plantHeldBy = local.UnitId;
            _plantProgress[local.UnitId] = 0f;

            var intel = State.GetOrCreate(local.UnitId);
            intel.PerformingObjective = true;
            intel.ObjectiveKind = ObjectiveKind.Planting;
            intel.ObjectiveProgress01 = 0f;

            if (!_plantAnnounced)
            {
                _plantAnnounced = true;
                PublishFeed($"{intel.Name} 开始在包点 {_targetSiteId} 下包");
            }
        }

        /// <summary>开始拆包 (幂等, 同上)。</summary>
        public void BeginDefuse()
        {
            if (_phase != DemolitionPhase.Planted || !State.Bomb.Planted) return;

            var local = LocalUnit;
            if (local == null || local.State != UnitState.Alive) return;
            if (local.Team == _attackTeam) return;
            if (!WithinDefuseReach(local)) return;

            _plantHeldBy = -1;
            _plantProgress.Remove(local.UnitId);

            if (_defuseHeldBy == local.UnitId) return;

            _defuseHeldBy = local.UnitId;
            _defuseProgress[local.UnitId] = 0f;

            var intel = State.GetOrCreate(local.UnitId);
            intel.PerformingObjective = true;
            intel.ObjectiveKind = ObjectiveKind.Defusing;
            intel.ObjectiveProgress01 = 0f;

            State.Bomb.BeingDefused = true;
            PublishFeed($"{intel.Name} 开始拆除 C4{(HasKit(local) ? " (已用拆弹器)" : "")}");
        }

        /// <summary>
        /// 取消进行中的目标物操作 (松键 / 被打断 / 死亡)。
        /// 无参版本给玩家控制器用 (操作者是本类记下的那个 id)。
        /// </summary>
        public void CancelObjective()
        {
            if (_plantHeldBy >= 0) CancelObjectiveById(_plantHeldBy);
            if (_defuseHeldBy >= 0) CancelObjectiveById(_defuseHeldBy);
        }

        // ==================================================================
        //  AI.IObjectiveHandler  (BotBrain 驱动)
        // ==================================================================

        /// <summary>机器人开始目标物操作。返回 false = 当前不允许。</summary>
        public bool BeginObjective(UnitBody actor)
        {
            if (actor == null || actor.State != UnitState.Alive) return false;

            // 进攻方持包且在包点 -> 下包
            if (_phase == DemolitionPhase.Live && !State.Bomb.Planted &&
                actor.Team == _attackTeam && State.Bomb.CarrierUnitId == actor.UnitId &&
                SiteOf(actor) == _targetSiteId)
            {
                if (!_plantProgress.ContainsKey(actor.UnitId)) _plantProgress[actor.UnitId] = 0f;
                _botObjectiving.Add(actor.UnitId);

                var intel = State.GetOrCreate(actor.UnitId);
                intel.PerformingObjective = true;
                intel.ObjectiveKind = ObjectiveKind.Planting;
                return true;
            }

            // 防守方在 C4 旁 -> 拆包
            if (_phase == DemolitionPhase.Planted && State.Bomb.Planted &&
                actor.Team != _attackTeam && WithinDefuseReach(actor))
            {
                if (!_defuseProgress.ContainsKey(actor.UnitId)) _defuseProgress[actor.UnitId] = 0f;
                _botObjectiving.Add(actor.UnitId);
                State.Bomb.BeingDefused = true;

                var intel = State.GetOrCreate(actor.UnitId);
                intel.PerformingObjective = true;
                intel.ObjectiveKind = ObjectiveKind.Defusing;
                return true;
            }

            return false;
        }

        /// <summary>
        /// 该单位的目标物操作是否仍在进行 (还在 <see cref="_botObjectiving"/> 里)。
        /// <para><b>不再是 TickObjective(actor, dt)</b>: 进度只能由模式层每帧的
        /// <see cref="TickBotObjectives"/> 推进。原来的 TickObjective 被 BotBrain 每 0.12s
        /// 调一次、同时 TickBotObjectives 每帧又推一次 ⇒ 下包 2 倍速 (实测 1.6s / 配置 3.2s)。
        /// 删掉推进接口、只留查询接口, 从签名上就不可能再出现第二处推进。</para>
        /// </summary>
        public bool IsObjectiveActive(UnitBody actor)
            => actor != null && _botObjectiving.Contains(actor.UnitId);

        /// <summary>机器人被打断/放弃。</summary>
        public void CancelObjective(UnitBody actor)
        {
            if (actor == null) return;
            _botObjectiving.Remove(actor.UnitId);
            CancelObjectiveById(actor.UnitId);
        }

        /// <summary>该单位是否携带 C4。</summary>
        public bool IsCarrier(UnitBody actor)
            => actor != null && State.Bomb.CarrierUnitId == actor.UnitId;

        /// <summary>该单位本回合是否为防守方 (非 _attackTeam)。攻防每回合互换。</summary>
        public bool IsDefender(UnitBody actor)
            => actor != null && actor.Team != _attackTeam;

        /// <summary>
        /// 该单位应去的目标包点。进攻方去本回合选定的包点; 防守方去"还没被下包的另一个点"守。
        /// </summary>
        public string TargetSiteId(UnitBody actor)
        {
            if (actor == null) return _targetSiteId;
            return actor.Team == _attackTeam ? _targetSiteId : OppositeSiteOf(_targetSiteId);
        }

        /// <summary>A/B 互换 (给防守方的守点提示用)。</summary>
        private static string OppositeSiteOf(string siteId) => siteId == "A" ? "B" : "A";

        // ==================================================================
        //  进度推进 (玩家路径与机器人路径共用)
        // ==================================================================

        /// <summary>
        /// 玩家路径: PlayerController 只登记"谁按住了", 真正的秒数推进在这里。
        /// 这样两条驱动路径用的是同一份进度、同一套打断规则、同一个耗时配置。
        /// </summary>
        private void TickObjectiveActors(float delta)
        {
            if (_plantHeldBy >= 0)
            {
                int id = _plantHeldBy;
                var u = UnitById(id);
                if (u == null || u.State != UnitState.Alive || !CanPlant())
                {
                    CancelObjectiveById(id);
                }
                else if (AdvanceObjective(id, delta, plant: true))
                {
                    _plantHeldBy = -1;
                    _plantProgress.Remove(id);
                }
            }

            if (_defuseHeldBy >= 0)
            {
                int id = _defuseHeldBy;
                var u = UnitById(id);
                if (u == null || u.State != UnitState.Alive || !CanDefuse())
                {
                    CancelObjectiveById(id);
                }
                else if (AdvanceObjective(id, delta, plant: false))
                {
                    _defuseHeldBy = -1;
                    _defuseProgress.Remove(id);
                }
            }

            TickBotObjectives(delta);
        }

        /// <summary>
        /// 推进**机器人**发起的目标物进度。完成的单位从登记里摘掉。
        ///
        /// <para><b>这个函数原本不存在, 是"防守方不会拆包"的第二个真因</b>
        /// (第一个是 <c>BotBrain.TickDefuseIntent</c> 的坐标符号错, 见那里的注释)。</para>
        ///
        /// <para>链路是这样断的: <see cref="TickBotAutoDefuse"/> 在防守方站上 C4 后调
        /// <see cref="BeginObjective"/>, 它会把 id 加进 <see cref="_botObjectiving"/>、
        /// 在 <see cref="_defuseProgress"/> 里建一条 0 秒的记录、并置
        /// <c>Bomb.BeingDefused = true</c> —— **然后就再没有人推进那条记录。**</para>
        ///
        /// <para><see cref="TickObjectiveActors"/> 只推进两个**单值槽位**
        /// (<see cref="_plantHeldBy"/> / <see cref="_defuseHeldBy"/>), 而那两个槽位
        /// **只由玩家路径写** (<see cref="BeginPlant"/> / <see cref="BeginDefuse"/>
        /// 从 <see cref="LocalUnit"/> 取单位)。机器人走的是
        /// <c>BeginObjective</c> → <see cref="_botObjectiving"/> 这条路,
        /// 与那两个槽位**没有任何交集**。</para>
        ///
        /// <para>于是形成一个**看起来在工作、实际上什么都不做**的状态:
        /// <c>BeingDefused=True</c> 一直是真 (所以 §AE6 观察到"12 米处 BeingDefused=True" ——
        /// 那个距离根本不是判据, 标志是在"开始拆"的瞬间置的, 之后人还在往包点挤),
        /// 而 <c>DefuseProgress01</c> 恒为 0.00, 5 秒后也永远不会走到
        /// <see cref="CompleteDefuse"/>。</para>
        ///
        /// <para>注意 <c>BeginObjective</c> 的**下包**分支也有同样的洞: 它把 id 放进
        /// <see cref="_botObjectiving"/> 和 <see cref="_plantProgress"/>, 原来还指望
        /// <c>BotBrain.TickPlantIntent</c> 每 0.12s 回调 <c>TickObjective</c> 来推进。
        /// 那条路虽然通, 但和本函数叠加成了**双倍进度** (下包 1.6s / 配置 3.2s, §CJ)。
        /// 现在 <c>TickObjective</c> 已从 <see cref="IronFlow.AI.IObjectiveHandler"/> 删除:
        /// 推进只剩本函数这一处, BotBrain 只用 <see cref="IsObjectiveActive"/> 观察完成/打断。</para>
        /// </summary>
        private void TickBotObjectives(float delta)
        {
            if (_botObjectiving.Count == 0) return;

            // 先复制再遍历: AdvanceObjective → CancelObjectiveById 会改 _botObjectiving,
            // 直接遍历 HashSet 会在枚举过程中被修改。
            // (ImplicitUsings=disable, 这里不引入 System.Linq —— 一个 List 复制就够)
            _botObjectivesScratch.Clear();
            foreach (int id in _botObjectiving) _botObjectivesScratch.Add(id);

            for (int i = 0; i < _botObjectivesScratch.Count; i++)
            {
                int id = _botObjectivesScratch[i];
                var u = UnitById(id);
                if (u == null || u.State != UnitState.Alive)
                {
                    CancelObjectiveById(id);
                    continue;
                }

                bool plant = _plantProgress.ContainsKey(id);
                if (AdvanceObjective(id, delta, plant)) _botObjectiving.Remove(id);
            }
        }

        /// <summary>推进一个单位的目标物进度。返回 true 表示已完成 (下包成功 / 拆包成功)。
        /// 打断条件: 死亡、离开范围; 受击打断在 <see cref="OnObjectiveInterrupt"/> 里即时处理。</summary>
        private bool AdvanceObjective(int unitId, float delta, bool plant)
        {
            var u = UnitById(unitId);
            if (u == null || u.State != UnitState.Alive) { CancelObjectiveById(unitId); return false; }

            bool inRange = plant ? SiteOf(u) == _targetSiteId : WithinDefuseReach(u);
            if (!inRange) { CancelObjectiveById(unitId); return false; }

            float need = plant ? PlantHold : (HasKit(u) ? DefuseHoldKit : DefuseHold);
            if (need <= 0f) need = plant ? PlantHold : DefuseHold;   // 表里配了 0 就回退, 避免瞬间完成
            if (need <= 0f) return false;

            var store = plant ? _plantProgress : _defuseProgress;
            float t = (store.TryGetValue(unitId, out var v) ? v : 0f) + delta;
            store[unitId] = t;

            float p01 = Math.Clamp(t / need, 0f, 1f);
            WriteObjectiveIntel(unitId, plant ? ObjectiveKind.Planting : ObjectiveKind.Defusing, p01);

            if (plant) State.Bomb.DefuseProgress01 = 0f;
            else State.Bomb.DefuseProgress01 = p01;

            if (t < need) return false;

            // --- 完成 ---
            if (plant) CompletePlant(u);
            else CompleteDefuse(u);
            return true;
        }

        /// <summary>把进度写进 intel, 大地图据此画进度环。</summary>
        private void WriteObjectiveIntel(int unitId, ObjectiveKind kind, float p01)
        {
            var intel = State.GetOrCreate(unitId);
            intel.PerformingObjective = true;
            intel.ObjectiveKind = kind;
            intel.ObjectiveProgress01 = p01;
        }

        /// <summary>取消某个单位的目标物操作, 清干净 intel 标记。</summary>
        private void CancelObjectiveById(int unitId)
        {
            if (unitId < 0) return;

            bool wasPlant = _plantProgress.ContainsKey(unitId);
            bool wasDefuse = _defuseProgress.ContainsKey(unitId);

            _plantProgress.Remove(unitId);
            _defuseProgress.Remove(unitId);
            _botObjectiving.Remove(unitId);

            if (_plantHeldBy == unitId) _plantHeldBy = -1;
            if (_defuseHeldBy == unitId) _defuseHeldBy = -1;

            var intel = State.GetOrCreate(unitId);
            intel.PerformingObjective = false;
            intel.ObjectiveProgress01 = 0f;
            intel.ObjectiveKind = ObjectiveKind.None;

            // 只有"正在被拆的那个人"停了才清 BeingDefused
            if (wasDefuse)
            {
                State.Bomb.BeingDefused = false;
                State.Bomb.DefuseProgress01 = 0f;
                PublishFeed($"{intel.Name} 中断了拆包");
            }
            if (wasPlant)
            {
                PublishFeed($"{intel.Name} 中断了下包");
                _plantAnnounced = false;
            }
        }

        // ==================================================================
        //  下包 / 拆包 / 爆炸
        // ==================================================================

        /// <summary>下包完成: 写 C4 状态、进入 Planted 阶段、起引信、发事件。</summary>
        private void CompletePlant(UnitBody u)
        {
            var bomb = State.Bomb;
            bomb.Planted = true;
            bomb.Present = true;
            bomb.SiteId = _targetSiteId;
            bomb.PlantX = u.GlobalPosition.X;
            bomb.PlantZ = u.GlobalPosition.Z;
            bomb.CarrierUnitId = -1;
            bomb.CarrierTeam = Team.None;
            bomb.TimeToExplode = FuseTime;
            bomb.DefuseProgress01 = 0f;
            bomb.BeingDefused = false;

            // 持包者不再"携带"
            foreach (var kv in State.Units)
                if (kv.Value != null) kv.Value.CarriesBomb = false;

            var intel = State.GetOrCreate(u.UnitId);
            intel.PerformingObjective = false;
            intel.ObjectiveKind = ObjectiveKind.None;
            intel.ObjectiveProgress01 = 0f;
            intel.HasDroppedBombMarker = false;

            // 阶段切换
            _phase = DemolitionPhase.Planted;
            _phaseRemaining = FuseTime;
            _plantHeldBy = -1;
            _plantProgress.Clear();

            // 下包本身给分 (scoring.plant)
            AddScore(_attackTeam, Cfg.Scoring.Plant);

            Bus.Publish(new PlantEvent
            {
                UnitId = u.UnitId,
                Team = u.Team,
                SiteId = _targetSiteId,
                Position = u.GlobalPosition,
            });

            PublishFeed($"C4 已在包点 {_targetSiteId} 放置 · 引信 {FuseTime:0} 秒");
            GD.Print($"[Demo] C4 放置于 {_targetSiteId} ({bomb.PlantX:0.#}, {bomb.PlantZ:0.#}), 引信 {FuseTime:0.#}s");

            SetTimeRemaining(_phaseRemaining);
            UpdatePhaseText();
        }

        /// <summary>拆包完成: 写 C4 状态、防守方得分、结束回合。</summary>
        private void CompleteDefuse(UnitBody u)
        {
            var bomb = State.Bomb;
            bomb.Defused = true;
            bomb.BeingDefused = false;
            bomb.DefuseProgress01 = 1f;
            bomb.TimeToExplode = 0f;

            var intel = State.GetOrCreate(u.UnitId);
            intel.PerformingObjective = false;
            intel.ObjectiveKind = ObjectiveKind.None;
            intel.ObjectiveProgress01 = 1f;

            _defuseHeldBy = -1;
            _defuseProgress.Clear();

            // 拆包分给拆的人所在队, 再给一份回合分
            AddScore(u.Team, Cfg.Scoring.Defuse);

            Bus.Publish(new DefuseEvent
            {
                UnitId = u.UnitId,
                Team = u.Team,
                Completed = true,
                HasKit = HasKit(u),
            });

            PublishFeed($"C4 已被 {intel.Name} 拆除");
            GD.Print($"[Demo] C4 被 {intel.Name} 拆除");

            EndRound(u.Team, "C4 被拆除", OutcomeReason.Defused, Cfg.Scoring.RoundWinElimination);
        }

        /// <summary>
        /// C4 起爆: 径向伤害走 <see cref="DamagePipeline"/> (与枪击同一条结算路径,
        /// 因此护甲/爆头规则一致), 然后进攻方按"炸弹得手"结算回合。
        /// </summary>
        private void Detonate()
        {
            var bomb = State.Bomb;
            bomb.Exploded = true;
            bomb.Planted = true;
            bomb.TimeToExplode = 0f;
            bomb.BeingDefused = false;

            Vector3 center = new(bomb.PlantX, FloorHeightAt(new Vector2(bomb.PlantX, -bomb.PlantZ)) + 0.4f, bomb.PlantZ);

            int killed = ApplyExplosion(center);

            Bus.Publish(new BombExplodedEvent
            {
                SiteId = bomb.SiteId,
                Position = center,
                KilledCount = killed,
            });

            PublishFeed($"C4 起爆 · 包点 {bomb.SiteId} · 波及 {killed} 人");
            GD.Print($"[Demo] C4 起爆于 ({center.X:0.#}, {center.Z:0.#}), 半径 {BlastRadius:0.#}m, 命中 {killed} 人");

            EndRound(_attackTeam, "C4 起爆", OutcomeReason.Detonation, Cfg.Scoring.RoundWinBomb);
        }

        /// <summary>
        /// 施加径向爆炸伤害。伤害从中心的 <c>bomb.explosion_damage_max</c> 线性衰减到
        /// 边缘的 20% (边缘仍保留两成, 是为了让"贴着爆炸边"也有实质惩罚, 而不是全有全无)。
        /// 有 <see cref="DamagePipeline"/> 时走它 (护甲/事件一致), 没有就直接扣血兜底。
        /// </summary>
        private int ApplyExplosion(Vector3 center)
        {
            float radius = Math.Max(0.5f, BlastRadius);
            float maxDamage = Math.Max(1f, BlastDamage);
            int killed = 0;

            foreach (var u in Units)
            {
                if (u == null || u.State != UnitState.Alive) continue;

                Vector3 to = u.GlobalPosition - center;
                float dist = to.Length();
                if (dist > radius) continue;

                float t = Math.Clamp(1f - dist / radius, 0f, 1f);
                float dmg = maxDamage * (0.2f + 0.8f * t);

                var pipeline = DamagePipeline.Current;
                if (pipeline != null)
                {
                    var req = new DamageRequest
                    {
                        AttackerUnitId = -1,          // 环境伤害, 不归给任何人
                        AttackerTeam = Team.None,
                        WeaponId = "c4",
                        BaseDamage = dmg,
                        Headshot = false,
                        Distance = dist,
                        SourcePosition = center,
                        IsExplosion = true,
                        ExplosionRadius = radius,
                        Backstab = false,
                    };
                    pipeline.Apply(req, u);
                }
                else
                {
                    // 管线未装配 (例如 headless 冒烟测试): 直接扣血, 保证爆炸仍然有效
                    u.ApplyDamage(dmg, false, -1, center);
                }

                if (u.State != UnitState.Alive) killed += 1;
            }

            return killed;
        }

        // ==================================================================
        //  机器人自动拆包 (BotBrain 不会主动拆包, 见下方说明)
        // ==================================================================

        /// <summary>
        /// 机器人不会主动去拆包 —— <c>BotBrain</c> 只在 <c>ShouldPlant</c> 为真且自己持包时
        /// 调 <c>IObjectiveHandler</c>, 防守方机器人没有任何"去拆包"的意图。
        /// 这里补一个轻量兜底: 防守方机器人**站在 C4 上超过 0.6 秒**就替它开始拆包。
        /// <para>为什么不改 BotBrain: 那是任务 E 的文件。这里只在模式侧驱动已存在的
        /// <see cref="IronFlow.AI.IObjectiveHandler"/> 实现, 不碰对方代码。</para>
        /// </summary>
        private void TickBotAutoDefuse(float delta)
        {
            if (_phase != DemolitionPhase.Planted || !State.Bomb.Planted)
            {
                if (_botStandOnBomb.Count > 0) _botStandOnBomb.Clear();
                return;
            }

            Vector3 bombPos = new(State.Bomb.PlantX, 0f, State.Bomb.PlantZ);

            foreach (var u in Units)
            {
                if (u == null || u.State != UnitState.Alive) continue;
                if (u.Team == _attackTeam) continue;                 // 只有防守方拆包
                if (_defuseProgress.ContainsKey(u.UnitId)) continue;  // 已经在拆了
                if (_botObjectiving.Contains(u.UnitId)) continue;

                if (!WithinDefuseReachFrom(u, bombPos))
                {
                    _botStandOnBomb.Remove(u.UnitId);
                    continue;
                }

                float held = (_botStandOnBomb.TryGetValue(u.UnitId, out var t) ? t : 0f) + delta;
                _botStandOnBomb[u.UnitId] = held;

                // 0.6 秒站立阈值: 无配置键, 取"确认自己真的站在这儿而不是路过"的短暂停顿
                if (held < 0.6f) continue;

                IronFlow.AI.IObjectiveHandler handler = this;
                if (handler.BeginObjective(u))
                {
                    _botStandOnBomb.Remove(u.UnitId);
                    var intel = State.GetOrCreate(u.UnitId);
                    PublishFeed($"{intel.Name} 开始拆除 C4");
                }
            }
        }

        // ==================================================================
        //  受击打断 / 死亡
        // ==================================================================

        /// <summary>
        /// 记录受伤时刻并在受击打断开启时清掉进度。
        /// <para>回调必须用**具名委托实例**挂/摘: 匿名 lambda 每次都是新实例,
        /// <c>-=</c> 摘不掉, 会在单位反复注册/注销时泄漏并重复触发打断。</para>
        /// </summary>
        protected override void OnUnitRegistered(UnitBody u)
        {
            base.OnUnitRegistered(u);

            // UnitBody.Damaged 现在带 (伤害来源世界坐标, 攻击者 id) 两个额外参数,
            // 那是为了"受击方向指示器"和"击杀归因"加的; 下包打断只关心伤害量和是否爆头,
            // 所以这里用 lambda 把多出来的两个参数吃掉。
            Action<float, bool, Vector3, int> hook =
                (amount, headshot, _fromPos, _attackerId) => OnObjectiveInterrupt(u, amount, headshot);
            _damageHooks[u.UnitId] = hook;
            u.Damaged += hook;
        }

        protected override void OnUnitUnregistered(UnitBody u)
        {
            if (_damageHooks.TryGetValue(u.UnitId, out var hook))
            {
                u.Damaged -= hook;
                _damageHooks.Remove(u.UnitId);
            }
            base.OnUnitUnregistered(u);
        }

        /// <summary>
        /// 受击打断下包/拆包 (config: bomb.plant_interrupt_damage / defuse_interrupt_damage)。
        /// 规则: 正在推进目标物时被打中 -> **立即取消**, 进度清零重来。
        /// 这是 CS 系爆破的标准手感, 也让"下包时被压制"成为有效战术。
        /// </summary>
        private void OnObjectiveInterrupt(UnitBody u, float amount, bool headshot)
        {
            if (u == null || amount <= 0f) return;

            if (PlantInterrupt && _plantProgress.ContainsKey(u.UnitId))
                CancelObjectiveById(u.UnitId);

            if (DefuseInterrupt && _defuseProgress.ContainsKey(u.UnitId))
                CancelObjectiveById(u.UnitId);
        }

        /// <summary>死亡: 清掉它的目标物进度, 并检查回合是否因全歼而结束。</summary>
        protected override void OnDeath(UnitBody u)
        {
            base.OnDeath(u);

            CancelObjectiveById(u.UnitId);
            _botStandOnBomb.Remove(u.UnitId);

            // 持包者死亡: C4 掉在原地, 进攻方可以去捡
            if (State.Bomb.CarrierUnitId == u.UnitId && !State.Bomb.Planted)
            {
                SetCarrier(u, dropMarker: true);
                State.Bomb.CarrierUnitId = -1;
                State.Bomb.CarrierTeam = Team.None;
                PublishFeed($"{u.DisplayName} 阵亡, C4 掉落");
            }
        }

        // ==================================================================
        //  全歼判定 (回合内的击杀结算)
        // ==================================================================

        /// <summary>
        /// 回合内的全歼判定。
        /// <para>已下包时**不做**全歼判定 —— CS 规则里下了包就算全歼也要守到爆炸,
        /// 这里保持一致: 全歼防守方且包未下 = 进攻方胜; 全歼进攻方且包未下 = 防守方胜。</para>
        /// </summary>
        private void TickElimination()
        {
            if (_phase == DemolitionPhase.RoundEnd || _phase == DemolitionPhase.PreRound) return;
            if (State.Bomb.Planted) return;

            int attackers = AliveCount(_attackTeam);
            int defenders = AliveCount(_attackTeam.Other());

            if (attackers <= 0 && defenders <= 0)
            {
                // 同时归零 (手雷同归于尽等): 本回合无人得分
                EndRound(Team.None, "双方同归于尽", OutcomeReason.Draw, 0);
                return;
            }
            if (defenders <= 0)
            {
                EndRound(_attackTeam, "防守方被全歼", OutcomeReason.Elimination,
                    Cfg.Scoring.RoundWinElimination);
                return;
            }
            if (attackers <= 0)
            {
                EndRound(_attackTeam.Other(), "进攻方被全歼", OutcomeReason.Elimination,
                    Cfg.Scoring.RoundWinElimination);
            }
        }

        // ==================================================================
        //  空间查询
        // ==================================================================

        /// <summary>该单位所在的包点 id ("A"/"B"/"")。不在任何包点返回空串。</summary>
        private string SiteOf(UnitBody u)
        {
            var map = Map;
            if (u == null || map == null) return "";

            Vector2 td = MapData.WorldToTopDown(u.GlobalPosition);
            foreach (var poi in map.Poi)
            {
                if (poi == null) continue;
                if (poi.Kind != "site_a" && poi.Kind != "site_b") continue;
                if (!poi.Rect.HasPoint(td)) continue;
                return poi.Kind == "site_a" ? "A" : "B";
            }
            return "";
        }

        /// <summary>该单位是否在拆包范围内。</summary>
        private bool WithinDefuseReach(UnitBody u)
        {
            if (u == null || !State.Bomb.Planted) return false;
            Vector3 bombPos = new(State.Bomb.PlantX, u.GlobalPosition.Y, State.Bomb.PlantZ);
            return WithinDefuseReachFrom(u, bombPos);
        }

        /// <summary>拆包距离判定 (只看水平距离, 避免高差把贴地的人判成"够不着")。</summary>
        private static bool WithinDefuseReachFrom(UnitBody u, Vector3 bombPos)
        {
            Vector2 a = new(u.GlobalPosition.X, u.GlobalPosition.Z);
            Vector2 b = new(bombPos.X, bombPos.Z);
            return (a - b).Length() <= DefuseReachMeters;
        }

        /// <summary>
        /// 该单位是否持有拆弹器。
        /// <para>原型里没有"拆弹器"这件道具实体 (武器表里只有枪/近战/投掷),
        /// 因此这里以"配置里 kit 时长小于无 kit 时长"为判据: 两者相等视为没有 kit 系统,
        /// 一律用无 kit 时长。这样改表就能开关 kit, 不需要新增道具模块。</para>
        /// </summary>
        private bool HasKit(UnitBody u)
        {
            _ = u;
            return DefuseHoldKit > 0f && DefuseHoldKit < DefuseHold;
        }

        // ==================================================================
        //  对外查询 (HUD / 计分板)
        // ==================================================================

        /// <summary>本回合目标包点 id。</summary>
        public string TargetSite => _targetSiteId;

        /// <summary>本回合进攻方。</summary>
        public Team AttackTeam => _attackTeam;

        /// <summary>本地玩家的下包/拆包进度 (0..1)。没在做返回 0。</summary>
        public float LocalObjectiveProgress01()
        {
            var local = LocalUnit;
            if (local == null) return 0f;

            if (_plantProgress.TryGetValue(local.UnitId, out var p) && PlantHold > 0f)
                return Math.Clamp(p / PlantHold, 0f, 1f);
            if (_defuseProgress.TryGetValue(local.UnitId, out var d))
            {
                float need = HasKit(local) ? DefuseHoldKit : DefuseHold;
                return need > 0f ? Math.Clamp(d / need, 0f, 1f) : 0f;
            }
            return 0f;
        }

        /// <summary>本地玩家是否正在做目标物操作 (HUD 显示进度条用)。</summary>
        public bool LocalPerformingObjective()
        {
            var local = LocalUnit;
            return local != null && (_plantHeldBy == local.UnitId || _defuseHeldBy == local.UnitId);
        }
    }
}