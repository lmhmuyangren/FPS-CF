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
        //
        //  【这里只剩"间距", 没有"行高"】
        //
        //  原来这里写着 RowHeight = 22 / HeaderHeight = 26 两个**行高常量**,
        //  它们是按 FontSmall=11 / FontBody=13 的年代定的。后来字号上调到
        //  14 / 15 (HudTokens §CR), 这两个常量**一个字都没跟着动** ——
        //  于是 EstimateHeight() 与 Draw*() 一起按旧行高排版, 而实际墨高
        //  (Font.GetHeight) 已经变大了。结果见 docs/fix_scoreboard_height.md。
        //
        //  现在: 每一行文字占多高**一律从字体量** (见 Ink/RowPitch),
        //  常量只保留"两条内容之间留多少缝"这种与字号无关的排版意图。
        //  下次再调字号, 高度会自动跟着走, 不需要有人记得来改这里。
        private const float PanelWidth = 720f;

        /// <summary>
        /// 面板顶边距屏幕顶部的距离。必须**避开 HUD 顶部比分条**:
        /// HudRoot 的顶栏占 y=12..58 (比分底板), 倒计时 ~58..80, 阶段文案 ~80..98
        /// (真窗口截图 04: TopOffset=60 时计分板的"战绩"标题正压在 HUD 的 0:0 与
        /// 阶段文案上, 两套数字叠在一起)。留到 106 让开整块顶栏。
        /// </summary>
        private const float TopOffset = 106f;

        /// <summary>行间距: 一行墨高之上再留的呼吸量 (它不是行高)。</summary>
        private const float RowLead = 5f;
        /// <summary>标题上方留白。</summary>
        private const float TitleLead = 6f;
        /// <summary>一条内容与其后一条内容之间的缝。</summary>
        private const float BlockGap = 6f;
        /// <summary>页脚文字上方留白。</summary>
        private const float FooterLead = 6f;
        /// <summary>页脚之下、面板收口线之上的留白。</summary>
        private const float PanelBottomPad = 8f;
        /// <summary>两队表之间的空隙。</summary>
        private const float TeamBlockGap = 18f;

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
            SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            Visible = false;

            var st = IronFlow.Game.GameSession.Instance?.State;
            _localUnitId = st?.LocalUnitId ?? -1;

            // 【击杀/死亡列必须在这里接线 (§CD)】
            //
            // 原来这个类**没有任何订阅**: NoteKill(int,int) 全仓库零调用方,
            // 而本文件的文档注释还写着"击杀/死亡从哪里来: EventBus.Kill, 本类自己累计"
            // —— 也就是说它**声明了**数据来源却从来没接过。
            //
            // 后果: 计分板照样画出击杀/死亡两列, 但**永远是 0**。
            // "列画出来了"和"列里有数据"是两件事, 而玩家只看到列里是 0 ——
            // 比"没有这一列"更糟, 因为它看起来像是数据丢了。
            //
            // 这是"定义了但没接线"形态在**消费方**侧的第一例
            // (前面几轮全是配置侧: 配了没人读 / 读了没人用)。
            Subscribe();

            GD.Print("[HUD] Scoreboard 就绪 (TAB 开关)");
        }

        public override void _ExitTree()
        {
            base._ExitTree();
            Unsubscribe();
        }

        private bool _subscribed;

        private void Subscribe()
        {
            var bus = IronFlow.Game.GameSession.Instance?.Bus;
            if (bus == null || _subscribed) return;
            bus.Kill += OnBusKill;
            _subscribed = true;
        }

        private void Unsubscribe()
        {
            if (!_subscribed) return;
            var bus = IronFlow.Game.GameSession.Instance?.Bus;
            if (bus != null) bus.Kill -= OnBusKill;
            _subscribed = false;
        }

        /// <summary>
        /// 总线击杀事件 -> 累加击杀/死亡。
        ///
        /// <para>友军误杀也算进双方的击杀/死亡 —— 与模式层 ScoreKill 的计分口径
        /// (误杀给对手队加分) 是两回事: 这里统计的是"每个人做了什么",
        /// 不是"哪一队得分"。所以误杀在本表里就是"我杀了队友"。</para>
        /// </summary>
        private void OnBusKill(IronFlow.Game.KillEvent e)
        {
            // 注意: KillEvent 是 **struct**, 不能判 null (判了编译不过)。
            // 调用方在没有击杀者时把 AttackerUnitId 填 -1, 所以判据是 id 而不是 null。
            if (e.AttackerUnitId < 0 || e.VictimUnitId < 0) return;
            NoteKill(e.AttackerUnitId, e.VictimUnitId);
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

            // 【先量, 再画 (§3.3)】
            //
            // 面板底边必须由**同一份度量**算出来, 不能是另一个独立的手算公式 ——
            // 原来 EstimateHeight() 与 Draw*() 各写一遍 y 累加, 走散之后
            // 蓝队末行与整条页脚画到 PanelSolid 之外 (非爆破 57px / 爆破 75px)。
            var L = MeasureLayout(RowsOf(Team.Red).Count, RowsOf(Team.Blue).Count);

            DrawPanelBackdrop(cx, y, L);
            DrawHeader(cx, ref y, L);
            DrawTeamBlock(Team.Red, cx, ref y, L);
            DrawTeamBlock(Team.Blue, cx, ref y, L);
            DrawFooter(cx, y, L);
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
            TotalKillsRecorded++;
            TotalDeathsRecorded++;
            if (_open) QueueRedraw();
        }

        // 【击杀/死亡累计必须能被外部读到 (§CD)】
        //
        // 行数据是 C# 的 List + 自定义 Row 类 —— GDScript **读不到** (§8.7,
        // 已踩四次)。没有这两个标量, 就没法在无头测试里验证"总线接线到底通没通",
        // 于是"接上了"只能靠读代码猜。
        //
        // 这正是 §BX 那条教训的另一面: 光有"画得出来"不够,
        // 还得有"量得到"。SelfCheckProblemCount 就是为同一个原因加的。
        /// <summary>本局累计击杀总数 (给无头测试读)。</summary>
        public int TotalKillsRecorded { get; private set; }

        /// <summary>本局累计死亡总数 (给无头测试读)。</summary>
        public int TotalDeathsRecorded { get; private set; }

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

        private void DrawPanelBackdrop(float cx, float y, Layout L)
        {
            float h = L.Height;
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

        /// <summary>
        /// 版面预算 —— 面板底边 y (绝对坐标) 与它每一段的来源。
        ///
        /// <para><b>为什么要有这个结构</b>: 原来的 <c>EstimateHeight()</c> 与
        /// <c>Draw*()</c> 是**两套各写一遍的 y 累加**, 于是它俩必然走散 ——
        /// 审查 (§3.3) 查出的 57px 就是这么来的: 绘制侧每队要走"队名行 + 表头行"
        /// 两条非数据行, 估算侧每项只按 1 行算。修一处忘一处是结构性的。</para>
        ///
        /// <para>所以这里改成**一份度量、两处消费**: <see cref="MeasureLayout"/>
        /// 把每一段按它实际使用的字号量出来, <c>Draw*</c> 按它推进,
        /// 面板底边按 <see cref="Layout.Height"/> 画。二者不可能再不一致 ——
        /// 因为它们是同一个数字。</para>
        /// </summary>
        private sealed class Layout
        {
            /// <summary>标题行墨高。</summary>
            public float Title;
            /// <summary>大比分行墨高 (FontLarge)。</summary>
            public float Score;
            /// <summary>回合比分行墨高 (爆破模式才有, 否则 0)。</summary>
            public float Round;
            /// <summary>阶段文案行墨高 (为空则 0)。</summary>
            public float Phase;
            /// <summary>队名行墨高 (FontBody)。</summary>
            public float TeamName;
            /// <summary>表头行墨高 (FontSmall)。</summary>
            public float ColumnHeader;
            /// <summary>单条数据行墨高 (FontSmall)。</summary>
            public float DataRow;
            public int RedRows;
            public int BlueRows;
            /// <summary>页脚文字墨高。</summary>
            public float Footer;

            /// <summary>
            /// 面板需要多高才能装下全部内容 (从 PanelTop 算起)。
            ///
            /// <para><b>这一串必须与 <c>Draw*()</c> 的 y 推进逐项对齐</b> ——
            /// 左边一个加数, 右边对应绘制侧一个 <c>y +=</c>。</para>
            ///
            /// <para>【我第一版在这里写错过一次, 实算才发现】
            /// 第一版把队名/表头/数据行打包成一个 <c>TeamChrome</c>, 凭印象加了一个
            /// <c>TeamBlockGap</c>、漏了 <c>TitleLead</c> / <c>BlockGap</c> /
            /// <c>FooterLead</c> —— 面板比内容**矮 28px**, 与它要修的那个 bug 是同一个
            /// 形态 (两份手算走散), 只是数字小一点。
            /// 教训: "改成从字号推导" 只治好了**行高**, 不会自动治好**加数漏项** ——
            /// 所以这里把每一项都显式列出来, 逐项对着绘制代码数。</para>
            /// </summary>
            public float Height => TitleLead                          // DrawHeader 起点留白
                                 + Title + Score + Round + Phase      // DrawHeader 三/四行
                                 + BlockGap                           // DrawHeader 收尾
                                 + TeamBlock(RedRows) + TeamBlockGap  // DrawTeamBlock(红)
                                 + TeamBlock(BlueRows) + TeamBlockGap // DrawTeamBlock(蓝)
                                 + FooterLead + Footer                // DrawFooter
                                 + PanelBottomPad;                    // 收口线之上留白

            /// <summary>一个队块 (队名 + 表头 + n 条数据行) 的高度。</summary>
            private float TeamBlock(int rows)
                => TeamName + RowLead            // 队名行 (DrawTeamBlock 第一笔)
                 + ColumnHeader + BlockGap       // 表头行
                 + rows * DataRow;               // 数据行 (空队也按 1 行算)
        }

        /// <summary>某一档字号的墨高 (ascent + descent), 与字号常量同源。</summary>
        private static float Ink(int size)
        {
            Font? font = ThemeDB.FallbackFont;
            // 字体没就绪时退回"字号即行高" —— 宁可略高, 不可画出面板。
            return font != null ? font.GetHeight(size) : size;
        }

        /// <summary>
        /// 把整个版面的每一段按**它实际使用的字号**量一遍。
        /// 绘制与估算共用这一个结果 —— 这是本函数存在的唯一理由。
        /// </summary>
        private Layout MeasureLayout(int red, int blue)
        {
            var L = new Layout
            {
                // 每一段用它**实际绘制时传的那个字号**去量 —— 字号一改这里自动跟着变
                Title = Ink(HudTokens.FontMedium),        // DrawHeader: 标题
                Score = Ink(HudTokens.FontLarge),         // DrawHeader: 大比分
                Round = _isRoundBased && _roundWinsRed >= 0 && _roundWinsBlue >= 0
                    ? Ink(HudTokens.FontSmall) : 0f,      // DrawHeader: 回合比分
                Phase = string.IsNullOrEmpty(_phaseText)
                    ? 0f : Ink(HudTokens.FontSmall),      // DrawHeader: 阶段文案
                TeamName = Ink(HudTokens.FontBody),       // DrawTeamBlock: 队名
                ColumnHeader = Ink(HudTokens.FontSmall),  // DrawColumnHeader: 全用它
                DataRow = Ink(HudTokens.FontSmall),       // DrawRow: 全用它
                RedRows = Math.Max(red, 1),               // 空队也要画一行 "(无队员)"
                BlueRows = Math.Max(blue, 1),
                Footer = Ink(HudTokens.FontSmall),        // DrawFooter
            };
            return L;
        }

        private void DrawHeader(float cx, ref float y, Layout L)
        {
            string title = string.IsNullOrEmpty(_modeLabel) ? "战绩" : _modeLabel;
            HudTokens.TextCentered(this, title, new Vector2(cx, y + TitleLead),
                HudTokens.Text, (int)HudTokens.FontMedium);
            y += L.Title + TitleLead;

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

            y += L.Score;

            // 回合比分 (爆破模式)
            if (L.Round > 0f)
            {
                string roundLine = $"回合 {_roundWinsRed} : {_roundWinsBlue}   ·   第 {_roundIndex} 回合";
                HudTokens.TextCentered(this, roundLine, new Vector2(cx, y),
                    HudTokens.BombColor, (int)HudTokens.FontSmall);
                y += L.Round;
            }

            // 阶段文案
            if (L.Phase > 0f)
            {
                HudTokens.TextCentered(this, _phaseText, new Vector2(cx, y),
                    HudTokens.TextDim, (int)HudTokens.FontSmall);
                y += L.Phase;
            }

            y += BlockGap;
        }

        private void DrawTeamBlock(Team team, float cx, ref float y, Layout L)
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
            y += L.TeamName + RowLead;

            // 表头
            DrawColumnHeader(left, y);
            y += L.ColumnHeader + BlockGap;

            if (rows.Count == 0)
            {
                HudTokens.DrawText(this, "(无队员)", left + ColSlot, y,
                    HudTokens.TextFaint, (int)HudTokens.FontSmall);
                y += L.DataRow;
            }
            else
            {
                foreach (var r in rows)
                {
                    DrawRow(r, left, y, cx, L);
                    y += L.DataRow;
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

        /// <summary>数据行的行距 (墨高 + 呼吸量) —— 推进量与高亮块高度共用。</summary>
        private float RowPitch(Layout L) => L.DataRow + RowLead;

        private void DrawRow(ScoreboardRow r, float left, float y, float cx, Layout L)
        {
            // 本地玩家整行高亮
            //
            // 高亮块高度必须跟着字号走 (原来是常量 RowHeight-2 = 20, 与字号无关):
            // FontSmall 从 11 上调到 14 之后墨高已超过 20, 高亮块会**框不住**这一行的字。
            // 取行距 - 2: 与推进量同源, 去掉一点行间缝隙当视觉行距。
            if (r.IsLocal)
            {
                var hl = new Rect2(left - 6f, y - 2f, PanelWidth - 20f, RowPitch(L) - 2f);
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

        private void DrawFooter(float cx, float y, Layout L)
        {
            string hint = "TAB 关闭   ·   M 战术地图";
            HudTokens.TextCentered(this, hint, new Vector2(cx, y + FooterLead),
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