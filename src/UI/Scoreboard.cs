using Godot;
using IronFlow.Core;
using System;
using System.Collections.Generic;

namespace IronFlow.UI
{
    /// <summary>计分板上的一行 (一名玩家)。</summary>
    internal sealed class ScoreboardRow
    {
        public int UnitId;
        public string Name = "";
        public Team Team = Team.None;
        public bool IsLocal;
        public bool IsBot;
        public int Kills;
        public int Deaths;
        public bool Dead;
        /// <summary>爆破模式: 该玩家当前回合是否存活 (给回合分用)。</summary>
        public bool RoundAlive;
    }

    /// <summary>
    /// 计分板 —— 按住/按下 TAB 显示的覆盖层。
    ///
    /// <para>信息层级 (从上到下):</para>
    /// <list type="number">
    /// <item>顶部: 模式名 + 大比分 + (爆破模式) 回合比分与当前回合</item>
    /// <item>中部: 两支队伍各一张表, 红队在上蓝队在下 —— 与顶部的红:蓝顺序一致</item>
    /// <item>表内列: 编号 / 名字 / 击杀 / 死亡 / (爆破) 回合状态</item>
    /// <item>本地玩家所在行整行高亮 + 左侧队伍色条 —— "我在哪"必须一秒找到</item>
    /// </list>
    ///
    /// <para>击杀/死亡从哪里来: <see cref="EventBus.Kill"/>。本类自己累计,
    /// 不去问模式模块 —— 这样即使模式没实现计分, 计分板也能显示真实的击杀数。</para>
    ///
    /// <para>开关: 输入动作 <c>scoreboard</c> (project.godot 里已绑定 TAB)。
    /// 用 <c>_UnhandledInput</c> 而不是按钮, 因为它必须在游戏进行时也能响应。</para>
    /// </summary>
    public partial class Scoreboard : Control
    {
        // ---- 版面 ----
        private const float PanelWidth = 720f;
        private const float RowHeight = 22f;
        private const float HeaderHeight = 26f;
        private const float TeamBlockGap = 18f;
        private const float TopOffset = 60f;

        // ---- 列宽 (从左到右) ----
        private const float ColSlot = 34f;
        private const float ColName = 232f;
        private const float ColKills = 56f;
        private const float ColDeaths = 56f;
        private const float ColStatus = 96f;

        private bool _open;
        private int _localUnitId = -1;

        private readonly Dictionary<int, ScoreboardRow> _rows = new();

        // 比分 (由外部 setter 喂; 没喂就退回 RuntimeState.Scores)
        private int _redScore = -1;
        private int _blueScore = -1;
        private string _modeLabel = "";
        private string _phaseText = "";
        private int _roundIndex;
        private int _roundWinsRed = -1;
        private int _roundWinsBlue = -1;
        private bool _isRoundBased;

        // ==================================================================
        //  生命周期
        // ==================================================================

        public override void _Ready()
        {
            MouseFilter = Control.MouseFilterEnum.Ignore;
            SetAnchorsPreset(Control.LayoutPreset.FullRect, false);
            Visible = false;

            var st = IronFlow.Game.GameSession.Instance?.State;
            _localUnitId = st?.LocalUnitId ?? -1;

            GD.Print("[HUD] Scoreboard 就绪 (TAB 开关)");
        }

        public override void _UnhandledInput(InputEvent @event)
        {
            if (!Visible && !Input.IsActionPressed("scoreboard")) return;

            // 按下即显示, 松开即隐藏 (竞技 FPS 的惯例: 看一眼战绩不需要"点掉")
            bool want = Input.IsActionPressed("scoreboard");
            if (want == _open) return;

            _open = want;
            Visible = want;
            if (want) RebuildRows();
            QueueRedraw();
            GetViewport().SetInputAsHandled();
        }

        public override void _Process(double delta)
        {
            if (!_open) return;

            // 计分板打开时也要跟着比分走 (刚打死一个敌人, 松手前就该看到 +1)
            RebuildRows();
            QueueRedraw();
        }

        public override void _Draw()
        {
            if (!_open) return;

            float cx = Size.X * 0.5f;
            float y = TopOffset;

            DrawPanelBackdrop(cx, y);
            DrawHeader(cx, ref y);
            DrawTeamBlock(Team.Red, cx, ref y);
            DrawTeamBlock(Team.Blue, cx, ref y);
            DrawFooter(cx, y);
        }

        // ==================================================================
        //  对外 setter
        // ==================================================================

        /// <summary>设置大比分。</summary>
        public void SetScore(int red, int blue)
        {
            if (red == _redScore && blue == _blueScore) return;
            _redScore = red;
            _blueScore = blue;
            if (_open) QueueRedraw();
        }

        /// <summary>设置模式标签 (顶栏标题)。</summary>
        public void SetModeLabel(string label)
        {
            if (label == _modeLabel) return;
            _modeLabel = label ?? "";
            if (_open) QueueRedraw();
        }

        /// <summary>设置阶段/比分文案 (与 HUD 顶栏同一句)。</summary>
        public void SetPhaseText(string text)
        {
            if (text == _phaseText) return;
            _phaseText = text ?? "";
            if (_open) QueueRedraw();
        }

        /// <summary>
        /// 切换为"回合制"显示 (爆破模式): 额外显示回合比分与当前回合号。
        /// </summary>
        public void SetRoundInfo(bool roundBased, int roundIndex, int roundWinsRed, int roundWinsBlue)
        {
            _isRoundBased = roundBased;
            _roundIndex = roundIndex;
            _roundWinsRed = roundWinsRed;
            _roundWinsBlue = roundWinsBlue;
            if (_open) QueueRedraw();
        }

        /// <summary>手动记一次击杀 (给单元测试/回放用)。正常流程走事件总线。</summary>
        public void NoteKill(int attackerId, int victimId)
        {
            EnsureRow(attackerId).Kills += 1;
            EnsureRow(victimId).Deaths += 1;
            if (_open) QueueRedraw();
        }

        /// <summary>当前是否展开。</summary>
        public bool IsOpen => _open;

        // ==================================================================
        //  数据
        // ==================================================================

        private void RebuildRows()
        {
            var st = IronFlow.Game.GameSession.Instance?.State;
            if (st == null) return;

            // 已知的行保留 (击杀/死亡计数在行上), 新出现的单位补进去
            foreach (var kv in st.Units)
            {
                var intel = kv.Value;
                if (intel == null) continue;
                EnsureRow(intel.Id);
            }
        }

        private ScoreboardRow EnsureRow(int unitId)
        {
            if (_rows.TryGetValue(unitId, out var r)) return r;

            var st = IronFlow.Game.GameSession.Instance?.State;
            var intel = st != null && st.Units.TryGetValue(unitId, out var i) ? i : null;

            var row = new ScoreboardRow
            {
                UnitId = unitId,
                Name = intel != null && !string.IsNullOrEmpty(intel.Name) ? intel.Name : $"#{unitId}",
                Team = intel?.Team ?? Team.None,
                IsLocal = intel != null && intel.IsLocal,
                IsBot = intel != null && intel.IsBot,
                Dead = intel != null && intel.State != UnitState.Alive,
                RoundAlive = intel != null && intel.State == UnitState.Alive,
            };

            _rows[unitId] = row;
            return row;
        }

        /// <summary>取某队的行, 按"存活优先, 然后击杀降序, 最后名字"排序。</summary>
        private List<ScoreboardRow> RowsOf(Team team)
        {
            var list = new List<ScoreboardRow>();
            foreach (var kv in _rows)
            {
                var r = kv.Value;
                if (r.Team != team) continue;

                var st = IronFlow.Game.GameSession.Instance?.State;
                if (st != null && st.Units.TryGetValue(r.UnitId, out var intel) && intel != null)
                {
                    r.Dead = intel.State != UnitState.Alive;
                    r.RoundAlive = intel.State == UnitState.Alive;
                    r.Name = string.IsNullOrEmpty(intel.Name) ? r.Name : intel.Name;
                    r.IsLocal = intel.IsLocal;
                }

                list.Add(r);
            }

            list.Sort((a, b) =>
            {
                // 存活的排前面
                if (a.RoundAlive != b.RoundAlive) return a.RoundAlive ? -1 : 1;
                // 击杀多的排前面
                int k = b.Kills.CompareTo(a.Kills);
                if (k != 0) return k;
                // 再按死亡少
                int d = a.Deaths.CompareTo(b.Deaths);
                if (d != 0) return d;
                return string.CompareOrdinal(a.Name, b.Name);
            });

            return list;
        }

        private int RedScoreNow()
        {
            if (_redScore >= 0) return _redScore;
            var st = IronFlow.Game.GameSession.Instance?.State;
            return st != null ? st.Scores[0] : 0;
        }

        private int BlueScoreNow()
        {
            if (_blueScore >= 0) return _blueScore;
            var st = IronFlow.Game.GameSession.Instance?.State;
            return st != null ? st.Scores[1] : 0;
        }

        // ==================================================================
        //  绘制
        // ==================================================================

        private void DrawPanelBackdrop(float cx, float y)
        {
            float h = EstimateHeight();
            var r = new Rect2(cx - PanelWidth * 0.5f, y, PanelWidth, h);

            DrawRect(r, HudTokens.PanelSolid);
            // 顶边一条队伍渐变线 (左红右蓝), 一眼分清两支队伍
            DrawRect(new Rect2(r.Position, new Vector2(PanelWidth * 0.5f, 2f)), HudTokens.TeamRed);
            DrawRect(new Rect2(r.Position + new Vector2(PanelWidth * 0.5f, 0f),
                new Vector2(PanelWidth * 0.5f, 2f)), HudTokens.TeamBlue);
            // 底部细线收口
            DrawRect(new Rect2(new Vector2(r.Position.X, r.End.Y - 1f), new Vector2(PanelWidth, 1f)),
                HudTokens.PanelEdge);
        }

        private float EstimateHeight()
        {
            int red = RowsOf(Team.Red).Count;
            int blue = RowsOf(Team.Blue).Count;
            // 标题 + 两张表 (表头 + 行) + 队间空隙 + 页脚
            return HeaderHeight + 14f
                 + (red + 1) * RowHeight + 8f
                 + (blue + 1) * RowHeight + 8f
                 + TeamBlockGap * 2f
                 + 30f;
        }

        private void DrawHeader(float cx, ref float y)
        {
            string title = string.IsNullOrEmpty(_modeLabel) ? "战绩" : _modeLabel;
            HudTokens.TextCentered(this, title, new Vector2(cx, y + 6f),
                HudTokens.Text, (int)HudTokens.FontMedium);
            y += HeaderHeight + 6f;

            // 大比分
            string red = RedScoreNow().ToString();
            string blue = BlueScoreNow().ToString();
            float numY = y;
            Vector2 rs = HudTokens.Measure(this, red, (int)HudTokens.FontLarge);
            Vector2 bs = HudTokens.Measure(this, blue, (int)HudTokens.FontLarge);

            HudTokens.DrawText(this, red, new Vector2(cx - 46f - rs.X, numY),
                HudTokens.TeamColor(Team.Red), (int)HudTokens.FontLarge);
            HudTokens.TextCentered(this, ":", new Vector2(cx, numY + 8f),
                HudTokens.TextDim, (int)HudTokens.FontMedium);
            HudTokens.DrawText(this, blue, new Vector2(cx + 46f, numY),
                HudTokens.TeamColor(Team.Blue), (int)HudTokens.FontLarge);

            y += 30f;

            // 回合比分 (爆破模式)
            if (_isRoundBased && _roundWinsRed >= 0 && _roundWinsBlue >= 0)
            {
                string roundLine = $"回合 {_roundWinsRed} : {_roundWinsBlue}   ·   第 {_roundIndex} 回合";
                HudTokens.TextCentered(this, roundLine, new Vector2(cx, y),
                    HudTokens.BombColor, (int)HudTokens.FontSmall);
                y += 18f;
            }

            // 阶段文案
            if (!string.IsNullOrEmpty(_phaseText))
            {
                HudTokens.TextCentered(this, _phaseText, new Vector2(cx, y),
                    HudTokens.TextDim, (int)HudTokens.FontSmall);
                y += 16f;
            }

            y += 6f;
        }

        private void DrawTeamBlock(Team team, float cx, ref float y)
        {
            var rows = RowsOf(team);
            float left = cx - PanelWidth * 0.5f + 16f;

            // 队名 + 队分
            string teamName = HudTokens.TeamName(team);
            HudTokens.DrawText(this, teamName, new Vector2(left, y),
                HudTokens.TeamColor(team), (int)HudTokens.FontBody);
            string scoreText = $"{RedScoreOf(team)} 分";
            HudTokens.TextRight(this, scoreText, new Vector2(cx + PanelWidth * 0.5f - 16f, y + 1f),
                HudTokens.TeamColor(team), (int)HudTokens.FontSmall);
            y += RowHeight + 4f;

            // 表头
            DrawColumnHeader(left, y);
            y += HeaderHeight - 6f;

            if (rows.Count == 0)
            {
                HudTokens.DrawText(this, "(无队员)", left + ColSlot, y,
                    HudTokens.TextFaint, (int)HudTokens.FontSmall);
                y += RowHeight;
            }
            else
            {
                foreach (var r in rows)
                {
                    DrawRow(r, left, y, cx);
                    y += RowHeight;
                }
            }

            y += TeamBlockGap;
        }

        private int RedScoreOf(Team team) => team == Team.Red ? RedScoreNow() : BlueScoreNow();

        private void DrawColumnHeader(float left, float y)
        {
            DrawRect(new Rect2(left - 6f, y - 2f, PanelWidth - 20f, 1f), HudTokens.PanelEdge);

            float x = left;
            HudTokens.DrawText(this, "#", x + 6f, y, HudTokens.TextFaint, (int)HudTokens.FontSmall);
            x += ColSlot;
            HudTokens.DrawText(this, "玩家", x, y, HudTokens.TextFaint, (int)HudTokens.FontSmall);
            x += ColName;
            HudTokens.TextRight(this, "击杀", new Vector2(x + ColKills - 6f, y),
                HudTokens.TextFaint, (int)HudTokens.FontSmall);
            x += ColKills;
            HudTokens.TextRight(this, "死亡", new Vector2(x + ColDeaths - 6f, y),
                HudTokens.TextFaint, (int)HudTokens.FontSmall);
            x += ColDeaths;
            HudTokens.TextRight(this, _isRoundBased ? "回合" : "状态",
                new Vector2(x + ColStatus - 6f, y), HudTokens.TextFaint, (int)HudTokens.FontSmall);
        }

        private void DrawRow(ScoreboardRow r, float left, float y, float cx)
        {
            // 本地玩家整行高亮
            if (r.IsLocal)
            {
                var hl = new Rect2(left - 6f, y - 2f, PanelWidth - 20f, RowHeight - 2f);
                DrawRect(hl, new Color(HudTokens.TeamColor(r.Team), 0.16f));
                DrawRect(new Rect2(hl.Position, new Vector2(2.5f, hl.Size.Y)),
                    HudTokens.TeamColor(r.Team));
            }

            Color nameCol = r.Dead ? HudTokens.TextFaint : HudTokens.Text;
            if (r.IsLocal) nameCol = HudTokens.Text;

            float x = left;

            // 编号
            HudTokens.DrawText(this, r.UnitId.ToString(), x + 6f, y,
                r.IsLocal ? HudTokens.TeamColor(r.Team) : HudTokens.TextDim, (int)HudTokens.FontSmall);
            x += ColSlot;

            // 名字 (+ 机器人后缀)
            string name = r.IsBot ? $"{r.Name} · AI" : r.Name;
            HudTokens.DrawText(this, Truncate(name, ColName - 8f), x, y, nameCol, (int)HudTokens.FontSmall);
            x += ColName;

            // 击杀 / 死亡
            HudTokens.TextRight(this, r.Kills.ToString(), new Vector2(x + ColKills - 6f, y),
                r.Kills > 0 ? HudTokens.HealthColor : HudTokens.TextDim, (int)HudTokens.FontSmall);
            x += ColKills;
            HudTokens.TextRight(this, r.Deaths.ToString(), new Vector2(x + ColDeaths - 6f, y),
                HudTokens.TextDim, (int)HudTokens.FontSmall);
            x += ColDeaths;

            // 状态列
            string status;
            Color statusCol;
            if (_isRoundBased)
            {
                status = r.RoundAlive ? "存活" : "阵亡";
                statusCol = r.RoundAlive ? HudTokens.HealthColor : HudTokens.TextFaint;
            }
            else
            {
                status = r.Dead ? "待复活" : "作战中";
                statusCol = r.Dead ? HudTokens.TextFaint : HudTokens.HealthColor;
            }
            HudTokens.TextRight(this, status, new Vector2(x + ColStatus - 6f, y),
                statusCol, (int)HudTokens.FontSmall);

            _ = cx;
        }

        private void DrawFooter(float cx, float y)
        {
            string hint = "TAB 关闭   ·   M 战术地图";
            HudTokens.TextCentered(this, hint, new Vector2(cx, y + 6f),
                HudTokens.TextFaint, (int)HudTokens.FontSmall);
        }

        /// <summary>按像素宽度截断文本。</summary>
        private string Truncate(string s, float maxWidth)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (HudTokens.Measure(this, s, (int)HudTokens.FontSmall).X <= maxWidth) return s;

            for (int n = s.Length - 1; n > 0; n--)
            {
                string candidate = s.Substring(0, n) + "…";
                if (HudTokens.Measure(this, candidate, (int)HudTokens.FontSmall).X <= maxWidth)
                    return candidate;
            }
            return "…";
        }
    }
}