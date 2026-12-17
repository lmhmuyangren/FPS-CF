using IronFlow.Core;
using System.Text;

namespace IronFlow.Modes
{
    /// <summary>一次对局结束的原因。由 <see cref="MatchMode"/> 判定, 结算界面与播报共用。</summary>
    public enum OutcomeReason : byte
    {
        /// <summary>未结束 / 未知。</summary>
        None = 0,

        /// <summary>比分达到上限 (团队竞技 <c>match.tdm_score_limit</c>)。</summary>
        ScoreLimit = 1,

        /// <summary>时间耗尽 (团队竞技 <c>match.tdm_time_limit</c>)。</summary>
        TimeUp = 2,

        /// <summary>一方被全部消灭。</summary>
        Elimination = 3,

        /// <summary>C4 起爆 (爆破模式, <c>bomb.explosion_delay_after_plant</c> 到期)。</summary>
        Detonation = 4,

        /// <summary>C4 被拆除。</summary>
        Defused = 5,

        /// <summary>双方同分 (团队竞技时间到且同分; 爆破模式回合数打平)。</summary>
        Draw = 6,
    }

    /// <summary>
    /// 对局结算结果。由模式模块在 <see cref="MatchMode.MatchOver"/> 变为 true 时产出,
    /// 交给装配层 (<c>MatchRunner</c>) 做播发与场景重载。
    /// <para>字段全部只读, 只能通过构造函数赋值 —— 这样"结算快照"一旦生成就不会被后续
    /// 状态变化污染 (模式在结束后可能还会被 Tick 若干帧)。</para>
    /// </summary>
    public readonly struct MatchOutcome
    {
        /// <summary>获胜队伍; <see cref="Core.Team.None"/> 表示平局。</summary>
        public readonly Team Winner;

        /// <summary>结束原因。</summary>
        public readonly OutcomeReason Reason;

        /// <summary>红队最终得分。</summary>
        public readonly int RedScore;

        /// <summary>蓝队最终得分。</summary>
        public readonly int BlueScore;

        /// <summary>已进行的回合数 (团队竞技恒为 1)。</summary>
        public readonly int RoundsPlayed;

        /// <summary>模式 id, 与 <see cref="MatchMode.ModeId"/> 一致。</summary>
        public readonly string ModeId;

        public MatchOutcome(Team winner, OutcomeReason reason, int redScore, int blueScore,
            int roundsPlayed, string modeId)
        {
            Winner = winner;
            Reason = reason;
            RedScore = redScore;
            BlueScore = blueScore;
            RoundsPlayed = roundsPlayed < 0 ? 0 : roundsPlayed;
            ModeId = modeId ?? "";
        }

        /// <summary>是否平局。</summary>
        public bool IsDraw => Winner == Team.None;

        /// <summary>可读的单行文本 (击杀播报 / 结算条 / 日志共用)。</summary>
        public override string ToString()
        {
            var sb = new StringBuilder(96);
            sb.Append("[结算] ");
            sb.Append(DescribeWinner());
            sb.Append(" · ").Append(DescribeReason());
            sb.Append(" · 赤焰 ").Append(RedScore).Append(" : ").Append(BlueScore).Append(" 苍流");
            sb.Append(" · 回合 ").Append(RoundsPlayed);
            return sb.ToString();
        }

        /// <summary>获胜方文案 (原创队名, 与 data/config_global.yaml 的 teams 段一致)。</summary>
        public string DescribeWinner()
        {
            return Winner switch
            {
                Team.Red => "赤焰胜利",
                Team.Blue => "苍流胜利",
                _ => "平局",
            };
        }

        /// <summary>结束原因文案。</summary>
        public string DescribeReason()
        {
            return Reason switch
            {
                OutcomeReason.ScoreLimit => "比分达上限",
                OutcomeReason.TimeUp => "时间耗尽",
                OutcomeReason.Elimination => "全歼对手",
                OutcomeReason.Detonation => "C4 起爆",
                OutcomeReason.Defused => "C4 被拆除",
                OutcomeReason.Draw => "双方同分",
                _ => "对局结束",
            };
        }
    }
}