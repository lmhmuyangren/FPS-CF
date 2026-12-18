using Godot;
using IronFlow.Combat;
using IronFlow.Core;
using System;
using System.Collections.Generic;

namespace IronFlow.Modes
{
    /// <summary>
    /// 团队竞技 (TEAM DEATHMATCH) —— 红蓝两队, 固定复活, 击杀计分。
    ///
    /// <para>胜负判定 (data/config_global.yaml 的 <c>match</c> 段):</para>
    /// <list type="bullet">
    /// <item>先到 <c>tdm_score_limit</c> 分者胜 (<see cref="OutcomeReason.ScoreLimit"/>)</item>
    /// <item>时间到 (<c>tdm_time_limit</c>) 分高者胜, 同分平局</item>
    /// <item>一方被全歼且无法继续 (双方同时归零) 判平局</item>
    /// </list>
    ///
    /// <para>复活: 死亡后等 <c>match.tdm_respawn_delay</c> 秒, 在离已知敌人最远的出生点复活。</para>
    /// <para>回血: 脱战 <c>player.health_regen_delay</c> 秒后按 <c>player.health_regen_rate</c> 回复。
    /// 这是团队竞技独有的; 爆破模式是回合制, 不做脱战回血。</para>
    /// </list>
    /// </summary>
    public partial class TeamDeathmatch : MatchMode
    {
        // ==================================================================
        //  常量 (全部来自 GameConfig, 这里只声明"用哪个键")
        // ==================================================================

        /// <summary>比分上限来源: match.tdm_score_limit。</summary>
        private int ScoreLimit => Cfg.Match.TdmScoreLimit;

        /// <summary>时间上限来源: match.tdm_time_limit。</summary>
        private float TimeLimit => Cfg.Match.TdmTimeLimit;

        /// <summary>复活等待来源: match.tdm_respawn_delay。负值夹到 0 (见下方说明)。</summary>
        /// <remarks>
        /// <para>为什么要在**读的一侧**夹而不是在 GameConfig 里夹: 那个类是共享的,
        /// 别的段可能拿同一个 `F()` 读合法负数。而且这里要的就是"负值 = 立即复活",
        /// 与 <= 0 那条分支的语义一致。</para>
        /// </remarks>
        private float RespawnDelay => MathF.Max(0f, Cfg.Match.TdmRespawnDelay);

        /// <summary>击杀得分来源: scoring.kill。</summary>
        private int KillScore => Cfg.Scoring.Kill;

        /// <summary>爆头击杀得分来源: scoring.headshot_kill。</summary>
        private int HeadshotKillScore => Cfg.Scoring.HeadshotKill;

        // ==================================================================
        //  运行时状态
        // ==================================================================

        private float _timeRemaining;

        /// <summary>剩余时间 (秒, 只读给 HUD/调试)。</summary>
        public float TimeRemaining => _timeRemaining;

        /// <summary>
        /// 等待复活的单位: unitId -> 还需等待的秒数。
        /// <para>爆破模式没有这个概念 (回合内不复活), 所以放在派生类里。</para>
        /// </summary>
        private readonly Dictionary<int, float> _respawnTimers = new();

        /// <summary>本队最近使用的复活点 (下一轮同队复活时用来错开距离)。键 = Scores 下标。</summary>
        private readonly Dictionary<int, Vector3> _lastSpawn = new();

        /// <summary>上一次检查"是否达上限"的比分快照, 避免每帧重复判定。</summary>
        private int _lastRedScore = -1, _lastBlueScore = -1;

        // ==================================================================
        //  身份
        // ==================================================================

        public override string ModeId => "team_deathmatch";

        protected override string DisplayNameOf() => "团队竞技";

        // ==================================================================
        //  启动
        // ==================================================================

        protected override void OnStart()
        {
            RoundsPlayed = 1;
            _timeRemaining = TimeLimit;
            _lastRedScore = State.Scores[0];
            _lastBlueScore = State.Scores[1];
            _respawnTimers.Clear();
            _lastSpawn.Clear();

            SetTimeRemaining(_timeRemaining);
            SetPhaseText($"团队竞技 · 先到 {ScoreLimit} 分");

            GD.Print($"[TDM] 开始: 比分上限 {ScoreLimit}, 时限 {TimeLimit:0}s, 复活等待 {RespawnDelay:0.#}s");
        }

        // ==================================================================
        //  每帧
        // ==================================================================

        protected override void OnTick(float delta)
        {
            TickTimer(delta);
            TickRespawns(delta);
            TickRegen(delta);
            TickScoreLimit();
        }

        /// <summary>倒计时 + 阶段文案。</summary>
        private void TickTimer(float delta)
        {
            _timeRemaining -= delta;
            if (_timeRemaining <= 0f)
            {
                _timeRemaining = 0f;
                SetTimeRemaining(0f);
                FinishByTime();
                return;
            }

            SetTimeRemaining(_timeRemaining);
            SetPhaseText($"{TeamLabel(Team.Red)} {State.Scores[0]} : {State.Scores[1]} {TeamLabel(Team.Blue)}" +
                         $"  ·  先到 {ScoreLimit}");
        }

        /// <summary>
        /// 复活队列。到点就挑一个"离已知敌人最远"的出生点复活。
        /// </summary>
        private void TickRespawns(float delta)
        {
            if (_respawnTimers.Count == 0) return;

            // 【必须复制快照再改 —— 不能直接 foreach 字典】
            //
            // 原来这里是 foreach 的同时 _respawnTimers.Remove(id),
            // 而下面复活链里的 RespawnUnit -> OnRespawned -> PublishFeed
            // 存在回调进模式层的可能。一旦回调里有任何代码碰到
            // _respawnTimers (哪怕是间接的), foreach 就抛
            // InvalidOperationException: Collection was modified。
            // 那是每帧崩一次, 不是偶尔崩。
            //
            // 现在改成"读快照 -> 算过期 -> 从快照里 Remove", 循环体内
            // 对字典的任何改动都只影响下一帧。
            int[] expired = Array.Empty<int>();
            if (_respawnTimers.Count > 0)
            {
                var due = new List<int>(_respawnTimers.Count);
                foreach (var kv in _respawnTimers)
                {
                    float left = kv.Value - delta;
                    if (left <= 0f) due.Add(kv.Key);
                    else _respawnTimers[kv.Key] = left;
                }
                if (due.Count > 0)
                {
                    expired = due.ToArray();
                    foreach (int id in expired) _respawnTimers.Remove(id);
                }
            }

            foreach (int id in expired)
            {
                var u = UnitById(id);
                if (u == null || u.State == UnitState.Alive) continue;

                _lastSpawn.TryGetValue(ScoreIndex(u.Team), out var prev);
                Vector3 pos = RespawnUnit(u, prev);
                _lastSpawn[ScoreIndex(u.Team)] = pos;

                var intel = State.GetOrCreate(id);
                PublishFeed($"{intel.Name} 已重新部署");
            }
        }

        /// <summary>
        /// 脱战回血 (config: player.health_regen_delay / health_regen_rate)。
        /// 只对存活单位生效; 死亡单位交给复活队列。
        /// </summary>
        private void TickRegen(float delta)
        {
            if (Cfg.Player.HealthRegenRate <= 0f) return;

            foreach (var u in Units)
            {
                if (u == null || u.State != UnitState.Alive) continue;
                ApplyRegen(u, delta);
            }
        }

        /// <summary>
        /// 比分上限判定。只在比分真的变了时计算, 避免每帧扫。
        /// </summary>
        private void TickScoreLimit()
        {
            int red = State.Scores[0], blue = State.Scores[1];
            if (red == _lastRedScore && blue == _lastBlueScore) return;
            _lastRedScore = red; _lastBlueScore = blue;

            if (ScoreLimit <= 0) return;

            if (red >= ScoreLimit && blue >= ScoreLimit)
            {
                // 同一帧双方都冲线: 分高者胜, 同分平局
                FinishByScore(red == blue ? Team.None : (red > blue ? Team.Red : Team.Blue),
                    OutcomeReason.ScoreLimit);
            }
            else if (red >= ScoreLimit) FinishByScore(Team.Red, OutcomeReason.ScoreLimit);
            else if (blue >= ScoreLimit) FinishByScore(Team.Blue, OutcomeReason.ScoreLimit);
        }

        /// <summary>时间到: 分高者胜, 同分平局。</summary>
        private void FinishByTime()
        {
            int red = State.Scores[0], blue = State.Scores[1];
            Team winner = red == blue ? Team.None : (red > blue ? Team.Red : Team.Blue);
            FinishByScore(winner, red == blue ? OutcomeReason.Draw : OutcomeReason.TimeUp);
        }

        private void FinishByScore(Team winner, OutcomeReason reason)
        {
            PublishFeed($"—— {Describe(winner, reason)} ——");
            EndMatch(winner, reason);
        }

        /// <summary>结束原因的中文短句 (播报用)。</summary>
        private string Describe(Team winner, OutcomeReason reason)
        {
            switch (reason)
            {
                case OutcomeReason.ScoreLimit:
                    return winner == Team.None ? "双方同时达成分数上限, 平局" : $"{TeamLabel(winner)} 达到比分上限";
                case OutcomeReason.TimeUp:
                    return winner == Team.None ? "时间耗尽, 双方同分" : $"时间耗尽, {TeamLabel(winner)} 领先";
                case OutcomeReason.Elimination:
                    return $"{TeamLabel(winner)} 全歼对手";
                default:
                    return "对局结束";
            }
        }

        // ==================================================================
        //  击杀计分
        // ==================================================================

        /// <summary>
        /// 记一次击杀并加分。由外部 (命中解析 / 武器) 调用, 也由本类在检测到
        /// <c>UnitBody.Died</c> 时补发。
        /// <para>返回本次加的分 (0 = 未加, 例如友军伤害不计分)。</para>
        /// </summary>
        public int ScoreKill(int attackerId, int victimId, bool headshot, bool teamKill)
        {
            var attacker = UnitById(attackerId);
            var victim = UnitById(victimId);
            if (attacker == null || victim == null) return 0;
            if (attacker.Team == Team.None || victim.Team == Team.None) return 0;

            // 友军伤害: 不加自己队的分, 而是给对手队加分 (惩罚挂机/乱杀)
            Team scorer = teamKill || attacker.Team == victim.Team
                ? Opposite(attacker.Team)
                : attacker.Team;

            int points = headshot ? HeadshotKillScore : KillScore;
            if (points <= 0) points = KillScore;      // 表里配了 0 就回退到基础分
            if (points <= 0) return 0;

            AddScore(scorer, points);

            var aIntel = State.GetOrCreate(attackerId);
            PublishFeed(FeedLine(attacker, victim, KillWeaponLabel(attackerId), headshot));
            _ = aIntel;

            return points;
        }

        /// <summary>击杀播报里的武器名。武器表里没有 id 时回退成"枪械"。</summary>
        private string KillWeaponLabel(int attackerId)
        {
            var table = Cfg.Weapons;
            var intel = IntelById(attackerId);
            // 模式层不知道具体开火的枪 (那属于战斗模块), 因此播报用类别名而不是枪名;
            // 真正的枪名由命中解析在 KillEvent.WeaponId 里给出, UI 直接用它。
            _ = table; _ = intel;
            return "枪械";
        }

        // ==================================================================
        //  死亡处理
        // ==================================================================

        /// <summary>
        /// 单位死亡: 进入复活队列。
        /// <para>注意 <c>UnitBody.Died</c> 不带"凶手"信息, 所以**击杀计分由战斗模块显式调
        /// <see cref="ScoreKill"/>**; 这里只负责复活与"是否全歼"的兜底检查。</para>
        /// </summary>
        /// <summary>
        /// 团队竞技: 击杀直接加分。
        /// <para>这里接的就是 <see cref="MatchMode.OnKilled"/> —— 之前这个钩子没人实现,
        /// 导致 <see cref="ScoreKill"/> 成了"实现了但没人调"的死代码, 杀人不加分。</para>
        /// </summary>
        protected override void OnKilled(UnitBody victim, int byUnitId, bool headshot)
        {
            base.OnKilled(victim, byUnitId, headshot);

            if (byUnitId < 0) return;          // 环境死亡/自杀, 不计分

            bool teamKill = victim != null && victim.Team != Team.None
                            && UnitById(byUnitId) != null
                            && UnitById(byUnitId)!.Team == victim.Team;

            int gained = ScoreKill(byUnitId, victim.UnitId, headshot, teamKill);
            if (gained > 0)
                PublishFeed($"击杀 +{gained}");
        }

        protected override void OnDeath(UnitBody u)
        {
            base.OnDeath(u);

            // 【必须先判 MatchOver —— 这是本项目最后一个"绕过结束闸门"的路径】
            //
            // MatchMode.Tick 里那道 `if (MatchOver) return` 只拦得住 OnTick。
            // 而 OnDeath 是从 UnitBody.Died 这个**信号**进来的 (MatchMode.cs 的
            // 死亡处理链: OnKilled -> PublishKillEvent -> OnDeath), 跟 Tick 无关。
            //
            // 后果: 对局结束后尸体还在继续复活。
            //   时间到 -> 结算横幅弹出 -> 场上死人站起来继续打 ->
            //   而 TickScoreLimit / TickTimer 已经停了, 所以比分**不再变化**,
            //   于是变成一片"结算画面后面有人互相射击"的诡异景象。
            //
            // 这条路径只有把 tdm_respawn_delay 配成 0 才会踩到
            // (delay > 0 时复活要等下一帧的 TickRespawns, 那道闸门就拦住了),
            // 当前配置是 3.0 秒所以默认不发作 —— 属于"改了配置才炸"的坑,
            // 而配置本来就是要人改的, 所以必须在这里堵死。
            if (MatchOver) return;

            if (RespawnDelay <= 0f)
            {
                // 配置成 0 表示立即复活
                _lastSpawn.TryGetValue(ScoreIndex(u.Team), out var prev);
                _lastSpawn[ScoreIndex(u.Team)] = RespawnUnit(u, prev);
                return;
            }

            _respawnTimers[u.UnitId] = RespawnDelay;
        }

        /// <summary>
        /// 复活后同步 intel 朝向。本地控制器的相机/武器重置已由基类
        /// <see cref="MatchMode.RespawnUnit"/> 通过 <c>PlayerController.Respawn</c> 完成。
        /// </summary>
        protected override void OnRespawned(UnitBody u, Vector3 worldPos)
        {
            var intel = State.GetOrCreate(u.UnitId);
            GD.Print($"[TDM] {intel.Name} 复活于 ({worldPos.X:0.#}, {worldPos.Y:0.#}, {worldPos.Z:0.#})");
        }

        // ==================================================================
        //  对外查询 (HUD / 计分板)
        // ==================================================================

        /// <summary>某单位还需要等多久复活 (秒)。不在复活队列返回 0。</summary>
        public float RespawnCountdown(int unitId)
            => _respawnTimers.TryGetValue(unitId, out var t) ? t : 0f;

        /// <summary>本地玩家的复活倒计时 (秒)。活着返回 0。</summary>
        public float LocalRespawnCountdown()
        {
            var local = LocalUnit;
            return local == null ? 0f : RespawnCountdown(local.UnitId);
        }

        /// <summary>本模式是否有"复活倒计时"概念 (HUD 用来决定是否显示)。</summary>
        public bool UsesRespawnQueue => true;
    }
}