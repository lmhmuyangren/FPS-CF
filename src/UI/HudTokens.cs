using Godot;
using IronFlow.Core;
using System;

namespace IronFlow.UI
{
    /// <summary>
    /// HUD 共享视觉令牌 —— 颜色、字号、间距。
    /// <para>全部为**原创配色与原创排版**, 不借用任何现有产品的名称、UI 素材或美术。
    /// 设计目标: 竞技 FPS 的信息层级 —— 一眼看到"我还能打多久"(血量),
    /// 第二眼"我还能打多少"(弹药), 第三眼"场上形势"(比分/回合), 其余全部退到次级。</para>
    /// <para>为什么单独一个静态类: <see cref="HudRoot"/> / <see cref="KillFeed"/> /
    /// <see cref="DamageIndicator"/> / <see cref="Scoreboard"/> 四块 UI 必须同色同字号,
    /// 否则屏幕上会出现四种灰、三种蓝。</para>
    /// </summary>
    public static class HudTokens
    {
        // ------------------------------------------------------------------
        //  队伍色 (与 MapTheme 的赤焰/苍流一致, 但不引用它 —— UI 不依赖地图模块)
        // ------------------------------------------------------------------

        /// <summary>赤焰 (红队)。</summary>
        public static readonly Color TeamRed = new(0.90f, 0.28f, 0.26f, 1f);
        /// <summary>苍流 (蓝队)。</summary>
        public static readonly Color TeamBlue = new(0.30f, 0.56f, 0.95f, 1f);
        /// <summary>中立 / 无队伍。</summary>
        public static readonly Color TeamNeutral = new(0.62f, 0.66f, 0.72f, 1f);

        // ------------------------------------------------------------------
        //  功能色
        // ------------------------------------------------------------------

        /// <summary>面板底 (半透明深灰蓝, 保证在亮场景上也读得清)。</summary>
        public static readonly Color PanelBg = new(0.04f, 0.05f, 0.07f, 0.72f);
        /// <summary>面板底 (更实, 用于计分板这种大面积底)。</summary>
        public static readonly Color PanelSolid = new(0.03f, 0.04f, 0.06f, 0.93f);
        /// <summary>面板描边。</summary>
        public static readonly Color PanelEdge = new(0.42f, 0.48f, 0.58f, 0.30f);
        /// <summary>主文字。</summary>
        public static readonly Color Text = new(0.93f, 0.95f, 0.98f, 1f);
        /// <summary>次级文字。</summary>
        public static readonly Color TextDim = new(0.62f, 0.67f, 0.74f, 1f);
        /// <summary>弱文字 (提示、占位)。</summary>
        public static readonly Color TextFaint = new(0.42f, 0.46f, 0.52f, 0.85f);

        /// <summary>生命 (绿, 代表"还能打")。</summary>
        public static readonly Color HealthColor = new(0.36f, 0.86f, 0.52f, 1f);
        /// <summary>生命偏低 (黄)。</summary>
        public static readonly Color HealthWarn = new(0.95f, 0.78f, 0.24f, 1f);
        /// <summary>生命危急 (红, 带脉动)。</summary>
        public static readonly Color HealthCritical = new(0.94f, 0.26f, 0.22f, 1f);
        /// <summary>护甲 (青)。</summary>
        public static readonly Color ArmorColor = new(0.36f, 0.72f, 0.92f, 1f);

        /// <summary>弹药充足。</summary>
        public static readonly Color AmmoColor = new(0.92f, 0.94f, 0.97f, 1f);
        /// <summary>弹药偏低 (进入"要换弹了")。</summary>
        public static readonly Color AmmoLow = new(0.98f, 0.72f, 0.26f, 1f);
        /// <summary>弹药耗尽。</summary>
        public static readonly Color AmmoEmpty = new(0.95f, 0.32f, 0.26f, 1f);

        /// <summary>准星。</summary>
        public static readonly Color CrosshairColor = new(0.95f, 0.97f, 1.00f, 0.92f);
        /// <summary>命中标记 (普通命中)。</summary>
        public static readonly Color HitmarkerColor = new(1.00f, 1.00f, 1.00f, 0.95f);
        /// <summary>命中标记 (爆头)。</summary>
        public static readonly Color HeadshotColor = new(1.00f, 0.80f, 0.28f, 1.00f);
        /// <summary>命中标记 (击杀)。</summary>
        public static readonly Color KillColor = new(1.00f, 0.34f, 0.26f, 1.00f);

        /// <summary>C4 / 目标物 (绿黄, 与雷达 C4 色一致)。</summary>
        public static readonly Color BombColor = new(0.64f, 0.94f, 0.42f, 1f);
        /// <summary>C4 危险 (已放置, 引信在走)。</summary>
        public static readonly Color BombDanger = new(1.00f, 0.42f, 0.22f, 1f);
        /// <summary>下包进度 (绿)。</summary>
        public static readonly Color PlantProgress = new(0.42f, 0.90f, 0.50f, 1f);
        /// <summary>拆包进度 (青)。</summary>
        public static readonly Color DefuseProgress = new(0.36f, 0.80f, 0.95f, 1f);

        /// <summary>低血 vignette 颜色。</summary>
        public static readonly Color LowHealthVignette = new(0.72f, 0.06f, 0.05f, 1f);
        /// <summary>受击方向弧颜色。</summary>
        public static readonly Color DamageArc = new(0.98f, 0.24f, 0.18f, 1f);

        // ------------------------------------------------------------------
        //  字号 / 间距
        // ------------------------------------------------------------------

        /// <summary>特大数字 (弹匣数、比分)。</summary>
        public const int FontXLarge = 40;
        /// <summary>大数字 (血量、备弹)。</summary>
        public const int FontLarge = 26;
        /// <summary>常规强调 (计时、回合)。</summary>
        public const int FontMedium = 17;
        /// <summary>正文。</summary>
        public const int FontBody = 13;
        /// <summary>小字 (提示、标签)。</summary>
        public const int FontSmall = 11;

        /// <summary>面板内边距。</summary>
        public const float Pad = 10f;
        /// <summary>元素间距。</summary>
        public const float Gap = 8f;
        /// <summary>屏幕外框边距。</summary>
        public const float Margin = 18f;

        /// <summary>面板圆角。</summary>
        public const float Corner = 3f;

        // ------------------------------------------------------------------
        //  文本工具
        // ------------------------------------------------------------------

        /// <summary>
        /// 画一行文本。<c>pos</c> 是**文字块左上角** (内部换算基线)。
        /// 走 Godot 默认字体, 不加载任何外部字体资源 —— 原型阶段保证零素材依赖。
        /// </summary>
        /// <summary>
        /// 重载: 分开的 x / y 坐标。表格类 UI (计分板) 按列推进坐标时用这个更顺手,
        /// 避免每格都构造一个 Vector2。
        /// </summary>
        public static void DrawText(CanvasItem ci, string s, float x, float y, Color color, int size = FontBody)
            => DrawText(ci, s, new Vector2(x, y), color, size);

        public static void DrawText(CanvasItem ci, string s, Vector2 pos, Color color, int size = FontBody)
        {
            if (ci == null || string.IsNullOrEmpty(s)) return;
            Font? font = ThemeDB.FallbackFont;
            if (font == null) return;
            float baseline = font.GetAscent(size);
            ci.DrawString(font, pos + new Vector2(0f, baseline), s,
                HorizontalAlignment.Left, -1f, size, color);
        }

        /// <summary>水平居中的文本 (pos.x 是中心)。</summary>
        public static void TextCentered(CanvasItem ci, string s, Vector2 center, Color color,
            int size = FontBody)
        {
            if (ci == null || string.IsNullOrEmpty(s)) return;
            Vector2 sz = Measure(ci, s, size);
            DrawText(ci, s, center - sz * 0.5f, color, size);
        }

        /// <summary>右对齐文本 (pos.x 是右边界)。</summary>
        public static void TextRight(CanvasItem ci, string s, Vector2 right, Color color, int size = FontBody)
        {
            if (ci == null || string.IsNullOrEmpty(s)) return;
            Vector2 sz = Measure(ci, s, size);
            DrawText(ci, s, right - new Vector2(sz.X, 0f), color, size);
        }

        /// <summary>量一行文本的像素尺寸。</summary>
        public static Vector2 Measure(CanvasItem ci, string s, int size)
        {
            if (ci == null || string.IsNullOrEmpty(s)) return Vector2.Zero;
            Font? font = ThemeDB.FallbackFont;
            if (font == null)
            {
                // 没有字体资源时按字符宽估算, 保证排版不崩
                return new Vector2(s.Length * size * 0.60f, size);
            }
            return font.GetStringSize(s, HorizontalAlignment.Left, -1f, size);
        }

        /// <summary>带描边的文本 (亮场景上的可读性兜底)。</summary>
        public static void TextOutlined(CanvasItem ci, string s, Vector2 pos, Color color,
            int size = FontBody, int outline = 3)
        {
            if (ci == null || string.IsNullOrEmpty(s)) return;
            Font? font = ThemeDB.FallbackFont;
            if (font == null) return;
            float baseline = font.GetAscent(size);

            // 【第 8 个实参是 modulate (乘算), 不是描边色 (§BR)】
            //
            // 原来这里传的是 `new Color(0f, 0f, 0f, 0.85f)`, 本意是"描边用深黑"。
            // 而 GodotSharp.xml 对该重载的原文是:
            //     "The text will have its color **multiplied by** modulate."
            // 也就是说这个参数会把**已经传进来的 color 乘上去**。
            //
            // 乘 (0,0,0,0.85) 的效果 = 所有文字变成 **85% 黑**:
            // 顶部红蓝比分、最后 10 秒红字倒计时、"已阵亡"、弹药/血量数字
            // 全部看不清 (黑字配暗场景, 对比度比不加描边还差)。
            // 而 `color` 实参被整个丢弃 —— 传对了也没用。
            //
            // Godot 4 的 DrawStringOutline 没有"描边颜色"参数:
            // 它用 modulate 乘算整体色, 描边颜色由主题的 outline_color 决定。
            // 所以这里传 null (= 用默认白色, 即不改变 color)。
            ci.DrawStringOutline(font, pos + new Vector2(0f, baseline), s,
                HorizontalAlignment.Left, -1f, size, outline,
                null);
        }

        /// <summary>带描边的居中文本。</summary>
        public static void TextOutlinedCentered(CanvasItem ci, string s, Vector2 center,
            Color color, int size = FontBody, int outline = 3)
        {
            Vector2 sz = Measure(ci, s, size);
            TextOutlined(ci, s, center - sz * 0.5f, color, size, outline);
        }

        /// <summary>半透明面板底板 + 描边。</summary>
        public static void Panel(CanvasItem ci, Rect2 r, Color? bg = null, Color? edge = null)
        {
            ci.DrawRect(r, bg ?? PanelBg);
            if (edge.HasValue)
                ci.DrawRect(new Rect2(r.Position, new Vector2(r.Size.X, 1f)), edge.Value);
        }

        /// <summary>队伍色查表。</summary>
        public static Color TeamColor(Team t) => t switch
        {
            Team.Red => TeamRed,
            Team.Blue => TeamBlue,
            _ => TeamNeutral,
        };

        /// <summary>队伍中文名 (与 data/config_global.yaml 的 teams 段一致)。</summary>
        public static string TeamName(Team t) => t switch
        {
            Team.Red => "赤焰",
            Team.Blue => "苍流",
            _ => "中立",
        };

        /// <summary>把秒数格式化成 mm:ss。负数按 0 处理。</summary>
        public static string FormatClock(float seconds)
        {
            if (float.IsNaN(seconds) || seconds <= 0f) return "00:00";
            int total = (int)Math.Ceiling(seconds);
            int m = total / 60;
            int s = total % 60;
            return $"{m:00}:{s:00}";
        }

        /// <summary>把秒数格式化成带一位小数的短倒计时 (最后 10 秒用, 制造压迫感)。</summary>
        public static string FormatShortClock(float seconds)
        {
            if (float.IsNaN(seconds) || seconds <= 0f) return "0.0";
            return seconds.ToString("0.0");
        }

        /// <summary>生命百分比对应的显示色 (绿 -> 黄 -> 红, 危急时带脉动由调用方控制 alpha)。</summary>
        public static Color HealthColorFor(float p01)
        {
            if (p01 > 0.6f) return HealthColor;
            if (p01 > 0.3f) return HealthWarn;
            return HealthCritical;
        }

        /// <summary>弹药余量对应的显示色。</summary>
        public static Color AmmoColorFor(int mag, int magSize)
        {
            if (mag <= 0) return AmmoEmpty;
            if (magSize <= 0) return AmmoColor;
            float p = (float)mag / magSize;
            if (p > 0.35f) return AmmoColor;
            return AmmoLow;
        }

        /// <summary>平滑逼近 (帧率无关)。用于 HUD 数值跳变时的视觉缓冲。</summary>
        public static float Approach(float current, float target, float speed, float dt)
        {
            float step = speed * dt;
            float d = target - current;
            if (Math.Abs(d) <= step) return target;
            return current + Math.Sign(d) * step;
        }
    }

    /// <summary>
    /// HUD 子控件基类 —— 把"铺满父节点、不吃鼠标、每帧重绘"这套样板收在一处。
    /// <para>四个 HUD 控件都继承它, 避免各自重复写 <c>MouseFilter</c> / <c>SetAnchorsPreset</c> /
    /// <c>QueueRedraw</c>。</para>
    /// </summary>
    public abstract partial class HudWidget : Control
    {
        /// <summary>子类覆写: 在这里画。</summary>
        protected abstract void OnDraw();

        public override void _Ready()
        {
            // 铺满父节点 (通常是全屏 HudRoot)
            SetAnchorsPreset(Control.LayoutPreset.FullRect, false);
            // Godot 4.8 的 Control **没有** Grow(GrowDirection, bool) 方法 (已查 GodotSharp.xml),
            // 只有 GrowHorizontal / GrowVertical 两个属性。
            GrowHorizontal = Control.GrowDirection.Both;
            GrowVertical = Control.GrowDirection.Both;
            // HUD 一律不吃鼠标 —— 否则点击会落到 HUD 上而不是游戏里
            MouseFilter = Control.MouseFilterEnum.Ignore;
        }

        public override void _Draw() => OnDraw();

        /// <summary>请求重绘 (子类状态变化后调)。</summary>
        protected void Redraw() => QueueRedraw();
    }
}