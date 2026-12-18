using Godot;
using IronFlow.Core;
using IronFlow.Game;
using System;
using System.Collections.Generic;

namespace IronFlow.UI
{
    /// <summary>击杀播报里的一条记录。</summary>
    internal sealed class KillFeedLine
    {
        public string Attacker = "";
        public string Victim = "";
        public string WeaponId = "";
        public bool Headshot;
        public bool TeamKill;
        public Team AttackerTeam = Team.None;
        public Team VictimTeam = Team.None;

        /// <summary>生成时刻 (模拟时间, 秒)。用于淡出与淘汰。</summary>
        public double BornAt;

        /// <summary>该行是否属于本地玩家 (本地参与的击杀高亮显示)。</summary>
        public bool InvolvesLocal;
    }

    /// <summary>
    /// 击杀播报 —— 屏幕右上滚动的短条列表。
    ///
    /// <para>设计: 每条 = <c>攻击者 ▸ 武器图标 ▸ 受害者</c>, 爆头在末尾加一个菱形标记。
    /// 武器图标是**纯代码画的几何图形** (见 <see cref="DrawWeaponGlyph"/>),
    /// 不加载任何图片 —— 原型阶段保证零素材依赖, 也不会引入任何第三方 likeness。</para>
    ///
    /// <para>行为: 最多保留 <see cref="MaxLines"/> 条; 每条在屏幕上停留
    /// <see cref="HoldSeconds"/> 秒后开始淡出, 再 <see cref="FadeSeconds"/> 秒完全消失。
    /// 最新的插在最上面 (玩家视线习惯先看最近的)。</para>
    ///
    /// <para>订阅: <see cref="EventBus.Feed"/> (纯文本, 模式直接发的播报) 与
    /// <see cref="EventBus.Kill"/> (结构化击杀, 用来画图标与队伍配色)。
    /// 两者都收 —— 模式发的文本播报兜住"非击杀类"信息 (复活/下包/换边),
    /// 结构化事件负责视觉表现。</para>
    /// </summary>
    public partial class KillFeed : Control
    {
        /// <summary>最多同时显示的条数。再多就挤占画面且没人看得完。</summary>
        private const int MaxLines = 6;

        /// <summary>每条在屏幕上保持完全不透明的时长 (秒)。</summary>
        private const float HoldSeconds = 4.5f;

        /// <summary>淡出时长 (秒)。</summary>
        private const float FadeSeconds = 1.2f;

        /// <summary>行高 (像素)。</summary>
        private const float LineHeight = 22f;

        /// <summary>行间距。</summary>
        private const float LineGap = 3f;

        /// <summary>右侧留白。</summary>
        private const float RightPad = HudTokens.Margin;

        /// <summary>顶部留白 (要避开顶部的比分板)。</summary>
        private const float TopPad = 76f;

        private readonly List<KillFeedLine> _lines = new();
        private int _localUnitId = -1;
        private double _now;
        private bool _subscribed;

        // ==================================================================
        //  生命周期
        // ==================================================================

        public override void _Ready()
        {
            MouseFilter = Control.MouseFilterEnum.Ignore;
            // 铺满父节点, 但绘制只发生在右上角一块区域
            SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);

            _localUnitId = IronFlow.Game.GameSession.Instance?.State.LocalUnitId ?? -1;

            Subscribe();
            GD.Print("[HUD] KillFeed 就绪");
        }

        public override void _ExitTree()
        {
            base._ExitTree();
            Unsubscribe();
        }

        public override void _Process(double delta)
        {
            _now += delta;

            bool removed = false;
            for (int i = _lines.Count - 1; i >= 0; i--)
            {
                float age = (float)(_now - _lines[i].BornAt);
                if (age > HoldSeconds + FadeSeconds)
                {
                    _lines.RemoveAt(i);
                    removed = true;
                }
            }

            if (_lines.Count > 0 || removed) QueueRedraw();
        }

        public override void _Draw()
        {
            if (_lines.Count == 0) return;

            float y = TopPad;
            foreach (var line in _lines)
            {
                float age = (float)(_now - line.BornAt);
                float alpha = AlphaFor(age);
                if (alpha <= 0.01f) { y += LineHeight + LineGap; continue; }

                DrawLine(line, new Vector2(0f, y), alpha);
                y += LineHeight + LineGap;
            }
        }

        /// <summary>给定行龄, 返回不透明度 (1 -> 0)。</summary>
        private static float AlphaFor(float age)
        {
            if (age <= HoldSeconds) return 1f;
            float t = (age - HoldSeconds) / FadeSeconds;
            return Math.Clamp(1f - t, 0f, 1f);
        }

        // ==================================================================
        //  事件订阅
        // ==================================================================

        private void Subscribe()
        {
            var bus = IronFlow.Game.GameSession.Instance?.Bus;
            if (bus == null)
            {
                GD.PrintErr("[HUD] KillFeed: GameSession 缺失, 订阅不到事件总线");
                return;
            }

            bus.Kill += OnKill;
            bus.Feed += OnFeed;
            _subscribed = true;
        }

        private void Unsubscribe()
        {
            if (!_subscribed) return;
            var bus = IronFlow.Game.GameSession.Instance?.Bus;
            if (bus == null) { _subscribed = false; return; }

            bus.Kill -= OnKill;
            bus.Feed -= OnFeed;
            _subscribed = false;
        }

        /// <summary>结构化击杀: 画完整的一行 (攻击者/图标/受害者/爆头/队伍色)。</summary>
        private void OnKill(KillEvent e)
        {
            var st = IronFlow.Game.GameSession.Instance?.State;

            var line = new KillFeedLine
            {
                Attacker = NameOf(st, e.AttackerUnitId),
                Victim = NameOf(st, e.VictimUnitId),
                WeaponId = e.WeaponId,
                Headshot = e.Headshot,
                TeamKill = e.TeamKill,
                AttackerTeam = e.AttackerTeam,
                VictimTeam = e.VictimTeam,
                BornAt = _now,
                InvolvesLocal = e.AttackerUnitId == _localUnitId || e.VictimUnitId == _localUnitId,
            };

            Push(line);
        }

        /// <summary>纯文本播报 (模式发的下包/复活/换边等) —— 当成一条"整行文本"插入。</summary>
        private void OnFeed(string message)
        {
            if (string.IsNullOrEmpty(message)) return;

            // 【探针消息不上屏 (§CH)】
            //
            // 装配自检 (MatchRunner.ProbeFeed) 会发一条 "__probe__" 的 Feed 事件
            // 来验证链路通不通 —— 这条消息本来只是探针, 但它走的是**真实总线**,
            // KillFeed 会把它当普通播报画出来。
            // 实测 (真窗口截图): 屏幕左上角一直挂着一条 "probe" 的文字, 整局不消。
            //
            // 约定: 以 "__" 开头的 Feed 是内部探针, 不显示给玩家。
            if (message.StartsWith("__")) return;

            var line = new KillFeedLine
            {
                Attacker = message,
                WeaponId = "",
                BornAt = _now,
            };

            Push(line);
        }

        private void Push(KillFeedLine line)
        {
            // 最新的插在最前
            _lines.Insert(0, line);
            while (_lines.Count > MaxLines) _lines.RemoveAt(_lines.Count - 1);
            QueueRedraw();
        }

        private static string NameOf(RuntimeState? st, int unitId)
        {
            if (st == null) return unitId >= 0 ? $"#{unitId}" : "?";
            if (st.Units.TryGetValue(unitId, out var i) && i != null)
                return string.IsNullOrEmpty(i.Name) ? $"#{unitId}" : i.Name;
            return unitId >= 0 ? $"#{unitId}" : "?";
        }

        // ==================================================================
        //  单行绘制
        // ==================================================================

        private void DrawLine(KillFeedLine line, Vector2 origin, float alpha)
        {
            // 整行文本 (非击杀类播报): 直接画, 不带图标。
            // 【必须右对齐】原来从 origin (x = 0) 开始画 —— 整条播报贴着**屏幕左缘**,
            // 正好压在左上角的雷达上 (真窗口截图 02: "赤3 … 赤4 爆头" 盖住小地图)。
            // 击杀行是靠右排的 (Size.X − RightPad), 文字播报也跟它同一列。
            if (string.IsNullOrEmpty(line.WeaponId) && string.IsNullOrEmpty(line.Victim))
            {
                var c = line.InvolvesLocal ? HudTokens.Text : HudTokens.TextDim;
                int fs = (int)HudTokens.FontSmall;
                Vector2 ts = HudTokens.Measure(this, line.Attacker, fs);
                HudTokens.DrawText(this, line.Attacker,
                    new Vector2(Size.X - RightPad - ts.X, origin.Y),
                    new Color(c, alpha * 0.92f), fs);
                return;
            }

            // 击杀行: 从右往左排版 [受害者] [图标] [攻击者]
            // 理由: 靠屏幕右缘的是"谁死了", 视线扫过来时最先看到的是结果。
            float xRight = Size.X - RightPad;
            float yMid = origin.Y + LineHeight * 0.5f;

            // --- 爆头标记 (最右) ---
            float markerW = 0f;
            if (line.Headshot)
            {
                markerW = 14f;
                var mc = new Color(HudTokens.HeadshotColor, alpha);
                Vector2 center = new(xRight - 6f, yMid);
                DrawDiamond(center, 5f, mc);
                xRight -= markerW;
            }

            // --- 受害者 ---
            var vName = line.Victim;
            Vector2 vSize = HudTokens.Measure(this, vName, (int)HudTokens.FontSmall);
            var vCol = new Color(HudTokens.TeamColor(line.VictimTeam), alpha);
            HudTokens.DrawText(this, vName, new Vector2(xRight - vSize.X, origin.Y + 4f), vCol,
                (int)HudTokens.FontSmall);
            xRight -= vSize.X + 8f;

            // --- 武器图标 ---
            const float glyphW = 22f;
            DrawWeaponGlyph(line.WeaponId, new Vector2(xRight - glyphW, origin.Y + 1f),
                new Color(HudTokens.Text, alpha * 0.9f));
            xRight -= glyphW + 6f;

            // --- 攻击者 ---
            var aName = line.Attacker;
            Vector2 aSize = HudTokens.Measure(this, aName, (int)HudTokens.FontSmall);
            var aCol = line.TeamKill
                ? new Color(HudTokens.HealthCritical, alpha)
                : new Color(HudTokens.TeamColor(line.AttackerTeam), alpha);
            HudTokens.DrawText(this, aName, new Vector2(xRight - aSize.X, origin.Y + 4f), aCol,
                (int)HudTokens.FontSmall);
            xRight -= aSize.X;

            // --- 左侧标记条: 本地参与高亮, 其余画一条暗边 ---
            // 注意: 即时模式绘制没有 z 序, "底板"只能画在文字之前。因此这里不铺整块底板,
            // 只画左缘细线 + 依赖 DrawStringOutline 保证可读性 (见 HudTokens)。
            float pad = 6f;
            float barX = xRight - pad;
            if (line.InvolvesLocal)
            {
                DrawRect(new Rect2(barX - 4f, origin.Y, 2.5f, LineHeight),
                    new Color(HudTokens.TeamColor(line.AttackerTeam), alpha));
            }
            else
            {
                DrawRect(new Rect2(barX - 4f, origin.Y, 1.5f, LineHeight),
                    new Color(HudTokens.PanelEdge, alpha * 0.7f));
            }
        }

        /// <summary>画一个菱形标记 (爆头用)。</summary>
        private void DrawDiamond(Vector2 center, float r, Color col)
        {
            // 用闭合折线画菱形轮廓。Godot 4 的 DrawPolygon/DrawColoredPolygon 都要
            // 4 个参数 (含 uv 与 texture), 轮廓线在这里视觉差异为零, 因此用更简单的
            // DrawPolyline —— 首尾同点即闭合。
            Vector2[] pts =
            {
                center + new Vector2(0f, -r),
                center + new Vector2(r, 0f),
                center + new Vector2(0f, r),
                center + new Vector2(-r, 0f),
                center + new Vector2(0f, -r),
            };
            DrawPolyline(pts, col, 1.8f, true);
        }

        /// <summary>
        /// 画武器图标。**全部是几何图形**, 没有任何图片资源:
        /// <list type="bullet">
        /// <item>步枪/机枪: 长条 + 弹匣 + 准星缺口</item>
        /// <item>狙击: 长条 + 上方一个圆 (瞄准镜)</item>
        /// <item>霰弹: 短粗双管</item>
        /// <item>手枪: 短条 + 下折握把</item>
        /// <item>近战: 刀刃三角形</item>
        /// <item>投掷物: 圆 + 引信短线</item>
        /// <item>C4 / 爆炸: 方块 + 波形线</item>
        /// </list>
        /// 认不出来是哪个武器没关系 —— 图标的作用是"这一行是一次击杀, 而且是用这类武器",
        /// 形状差异提供的是节奏感, 不是可读性。
        /// </summary>
        private void DrawWeaponGlyph(string weaponId, Vector2 origin, Color col)
        {
            string id = (weaponId ?? "").ToLowerInvariant();
            float w = 22f, h = 14f;
            Vector2 c = origin + new Vector2(w * 0.5f, h * 0.5f);

            switch (id)
            {
                case "sniper":
                case "dmr":
                case "marksman":
                    DrawRect(new Rect2(origin + new Vector2(1f, 7f), new Vector2(19f, 2.5f)), col);
                    DrawCircle(c + new Vector2(2f, -3f), 2.6f, col);      // 瞄准镜
                    break;

                case "shotgun":
                    DrawRect(new Rect2(origin + new Vector2(2f, 5f), new Vector2(16f, 2.2f)), col);
                    DrawRect(new Rect2(origin + new Vector2(2f, 8.2f), new Vector2(16f, 2.2f)), col);
                    break;

                case "pistol":
                case "secondary":
                    DrawRect(new Rect2(origin + new Vector2(4f, 4f), new Vector2(11f, 3f)), col);
                    DrawRect(new Rect2(origin + new Vector2(5f, 7f), new Vector2(3.5f, 6f)), col);
                    break;

                case "melee":
                case "knife":
                case "blade":
                    // 刀刃: 两条平行斜线 + 一条护手横线, 全是线, 不用多边形
                    DrawLine(origin + new Vector2(3f, 12f), origin + new Vector2(16f, 2f), col, 2.2f);
                    DrawLine(origin + new Vector2(5f, 12f), origin + new Vector2(17f, 4f), col, 1.4f);
                    DrawLine(origin + new Vector2(2f, 9f), origin + new Vector2(6f, 13f), col, 1.6f);
                    break;

                case "grenade":
                case "smoke":
                case "flash":
                case "throwable":
                    DrawCircle(c + new Vector2(0f, 1f), 4.2f, col);
                    DrawLine(c + new Vector2(2.5f, -2.5f), c + new Vector2(5f, -5f), col, 1.6f);
                    break;

                case "c4":
                case "bomb":
                    DrawRect(new Rect2(origin + new Vector2(4f, 3f), new Vector2(13f, 8f)), col);
                    DrawLine(origin + new Vector2(6f, 6f), origin + new Vector2(9f, 9f),
                        new Color(0f, 0f, 0f, 0.6f), 1.4f);
                    break;

                case "smg":
                    DrawRect(new Rect2(origin + new Vector2(3f, 5f), new Vector2(13f, 2.8f)), col);
                    DrawRect(new Rect2(origin + new Vector2(6f, 7.8f), new Vector2(3f, 5f)), col);
                    break;

                default:
                    // 步枪 / 未知: 长条 + 弹匣 + 缺口
                    DrawRect(new Rect2(origin + new Vector2(1f, 5.5f), new Vector2(18f, 2.8f)), col);
                    DrawRect(new Rect2(origin + new Vector2(7f, 8.3f), new Vector2(3.2f, 5f)), col);
                    DrawRect(new Rect2(origin + new Vector2(2f, 3.6f), new Vector2(1.8f, 2f)), col);
                    break;
            }
        }
    }
}