using Godot;
using IronFlow.Core;
using IronFlow.Game;
using System;
using System.Collections.Generic;

namespace IronFlow.UI
{
    /// <summary>一条正在衰减的受击方向指示。</summary>
    internal sealed class DamageArc
    {
        /// <summary>受击方向相对玩家朝向的**有向角** (弧度)。0 = 正前方, +π/2 = 右侧。</summary>
        public float RelativeYaw;

        /// <summary>伤害占比 0..1 (相对满血)。决定弧的粗细与不透明度。</summary>
        public float Severity01;

        /// <summary>是否为爆头 (爆头的弧更短促、颜色更亮)。</summary>
        public bool Headshot;

        /// <summary>生成时刻 (模拟秒)。</summary>
        public double BornAt;

        /// <summary>该弧的总存活时长 (秒)。</summary>
        public float Lifetime;
    }

    /// <summary>
    /// 受击方向指示器 + 低血 vignette。
    ///
    /// <para>受击方向: 订阅 <see cref="EventBus.Damage"/>。对**本地玩家**受到的每一次伤害,
    /// 在屏幕中央周围画一段圆弧, 圆弧指向"子弹是从哪个方向来的"。方向由
    /// <c>attackerPos - victimPos</c> 的世界角 与 玩家朝向 (<c>UnitIntel.Yaw</c>) 相减得到,
    /// 因此玩家转身之后旧弧会留在**旧方向**上 —— 这是正确的行为: 它记录的是"当时被打的方向"。</para>
    ///
    /// <para>低血 vignette: 屏幕四边泛红, 血量越低越浓, 并带缓慢脉动。
    /// 与 HudRoot 的血条互补 —— 血条要低头看, vignette 用余光就能感知。</para>
    ///
    /// <para>两条视觉规则, 让"被谁打"和"被打得多重"一眼可分:</para>
    /// <list type="bullet">
    /// <item>弧的**长度**随伤害占比增长 (轻擦伤一小段, 重击接近半环)</item>
    /// <item>弧的**不透明度**随时间线性衰减, 到期自动消失; 爆头的弧衰减更快</item>
    /// </list>
    /// </summary>
    public partial class DamageIndicator : Control
    {
        /// <summary>圆弧半径 (像素)。取屏幕短边的一半多一点, 保证在宽屏上也不会太靠边。</summary>
        private const float ArcRadiusFactor = 0.30f;

        /// <summary>圆弧粗细基准 (像素), 会随伤害占比加粗。</summary>
        private const float ArcBaseThickness = 7f;

        /// <summary>普通受击弧的存活时长 (秒)。</summary>
        private const float ArcLifetime = 1.1f;

        /// <summary>爆头弧的存活时长 (秒) —— 更短, 因为它已经由命中标记强调过了。</summary>
        private const float HeadshotArcLifetime = 0.7f;

        /// <summary>同一方向的最多叠几条弧。多了会糊成一团红, 反而看不清方向。</summary>
        private const int MaxArcs = 5;

        /// <summary>触发 vignette 的血量比例阈值。</summary>
        private const float VignetteThreshold = 0.35f;

        /// <summary>vignette 的最大不透明度。</summary>
        private const float VignetteMaxAlpha = 0.45f;

        private readonly List<DamageArc> _arcs = new();
        private double _now;
        private int _localUnitId = -1;
        private bool _subscribed;

        // 血量 (由外部 setter 喂进来; 没有装配时退回 RuntimeState 的 Local.Health01)
        private float _health01 = 1f;
        private bool _healthIsExternal;

        // ==================================================================
        //  生命周期
        // ==================================================================

        public override void _Ready()
        {
            MouseFilter = Control.MouseFilterEnum.Ignore;
            SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);

            _localUnitId = IronFlow.Game.GameSession.Instance?.State.LocalUnitId ?? -1;

            Subscribe();
            GD.Print("[HUD] DamageIndicator 就绪");
        }

        public override void _ExitTree()
        {
            base._ExitTree();
            Unsubscribe();
        }

        public override void _Process(double delta)
        {
            _now += delta;

            bool dirty = false;
            for (int i = _arcs.Count - 1; i >= 0; i--)
            {
                if (_now - _arcs[i].BornAt >= _arcs[i].Lifetime)
                {
                    _arcs.RemoveAt(i);
                    dirty = true;
                }
            }

            if (_arcs.Count > 0) dirty = true;

            // vignette 需要持续脉动, 所以只要它可见就一直重绘
            if (CurrentHealth01() < VignetteThreshold) dirty = true;

            if (dirty) QueueRedraw();
        }

        public override void _Draw()
        {
            DrawVignette();
            if (_arcs.Count == 0) return;

            Vector2 c = Size * 0.5f;
            float radius = Math.Min(Size.X, Size.Y) * ArcRadiusFactor;

            foreach (var arc in _arcs)
            {
                float age = (float)(_now - arc.BornAt);
                float t = Math.Clamp(age / arc.Lifetime, 0f, 1f);
                float alpha = (1f - t) * (0.35f + 0.65f * arc.Severity01);
                if (alpha <= 0.01f) continue;

                DrawDirectionArc(c, radius, arc, alpha);
            }
        }

        // ==================================================================
        //  对外接口
        // ==================================================================

        /// <summary>
        /// 外部喂血量比例 (0..1)。装配层若已经把血量同步给 <see cref="HudRoot"/>,
        /// 这里可以不调 —— 本类会自己从 <see cref="RuntimeState"/> 读 <c>Local.Health01</c>。
        /// </summary>
        public void SetHealth01(float v)
        {
            float clamped = float.IsNaN(v) ? 1f : Math.Clamp(v, 0f, 1f);
            if (Math.Abs(clamped - _health01) < 0.005f && _healthIsExternal) return;
            _health01 = clamped;
            _healthIsExternal = true;
            QueueRedraw();
        }

        /// <summary>当前生效的血量比例。</summary>
        public float CurrentHealth01()
        {
            if (_healthIsExternal) return _health01;

            var st = IronFlow.Game.GameSession.Instance?.State;
            var local = st?.Local;
            if (local != null) return Math.Clamp(local.Health01, 0f, 1f);
            return 1f;
        }

        /// <summary>
        /// 手动追加一条受击弧 (给网络回放/调试用)。
        /// 正常游戏流程走 <see cref="EventBus.Damage"/>, 不需要调这个。
        /// </summary>
        public void PushArc(float relativeYawRad, float severity01, bool headshot)
        {
            var arc = new DamageArc
            {
                RelativeYaw = relativeYawRad,
                Severity01 = Math.Clamp(severity01, 0.05f, 1f),
                Headshot = headshot,
                BornAt = _now,
                Lifetime = headshot ? HeadshotArcLifetime : ArcLifetime,
            };

            _arcs.Insert(0, arc);
            while (_arcs.Count > MaxArcs) _arcs.RemoveAt(_arcs.Count - 1);
            QueueRedraw();
        }

        // ==================================================================
        //  事件订阅
        // ==================================================================

        private void Subscribe()
        {
            var bus = IronFlow.Game.GameSession.Instance?.Bus;
            if (bus == null)
            {
                GD.PrintErr("[HUD] DamageIndicator: GameSession 缺失, 订阅不到事件总线");
                return;
            }

            bus.Damage += OnDamage;
            _subscribed = true;
        }

        private void Unsubscribe()
        {
            if (!_subscribed) return;
            var bus = IronFlow.Game.GameSession.Instance?.Bus;
            if (bus == null) { _subscribed = false; return; }

            bus.Damage -= OnDamage;
            _subscribed = false;
        }

        /// <summary>
        /// 只处理**本地玩家受到的伤害**。别人的伤害不画 —— 那不是"我被打", 画出来只会误导。
        /// </summary>
        private void OnDamage(DamageEvent e)
        {
            if (e.VictimUnitId != _localUnitId) return;

            var st = IronFlow.Game.GameSession.Instance?.State;
            if (st == null) return;
            var victim = st.Units.TryGetValue(e.VictimUnitId, out var v) ? v : null;
            if (victim == null) return;

            // 方向: 从受害者指向攻击者的世界角, 减去玩家朝向 = 相对角
            float worldYaw = AngleToward(e.SourcePosition, victim);
            float relative = worldYaw - victim.Yaw;
            relative = NormalizeAngle(relative);

            // 伤害占比: 用"这一发占满血的比例"做严重度。
            // 上限截到 1, 避免一发狙击把弧画成整环。
            float severity = Math.Clamp(e.Amount / 100f, 0.08f, 1f);

            PushArc(relative, severity, e.Headshot);
        }

        /// <summary>
        /// 从 <paramref name="from"/> 指向 <paramref name="to"/> 的世界角 (弧度, 0 = +X)。
        /// 世界坐标里 Y 向上、俯视为 XZ 平面, 与地图模块一致: yaw = atan2(-dz, dx)。
        /// </summary>
        private static float AngleToward(Vector3 from, UnitIntel to)
        {
            float dx = to.PosX - from.X;
            float dz = to.PosZ - from.Z;
            if (Math.Abs(dx) < 1e-4f && Math.Abs(dz) < 1e-4f) return 0f;
            return (float)Math.Atan2(-dz, dx);
        }

        /// <summary>把角度归一到 (-π, π]。</summary>
        private static float NormalizeAngle(float rad)
        {
            const float twoPi = (float)(Math.PI * 2.0);
            float r = rad % twoPi;
            if (r <= -Math.PI) r += twoPi;
            else if (r > Math.PI) r -= twoPi;
            return r;
        }

        // ==================================================================
        //  绘制
        // ==================================================================

        /// <summary>
        /// 画一段方向弧。
        /// <para>屏幕角度约定: 0 = 屏幕右方, 逆时针为负 (Godot 的 Y 向下, 所以
        /// "正前方"在屏幕上是 -Y)。因此相对角 0 (正前方) 要映射到屏幕上的 -90°。</para>
        /// </summary>
        private void DrawDirectionArc(Vector2 c, float radius, DamageArc arc, float alpha)
        {
            // 相对角 -> 屏幕角: 前方(0) 对应屏幕 -90°; 右侧(+90°) 对应屏幕 0°
            float screenDeg = -90f + arc.RelativeYaw * 180f / (float)Math.PI;

            // 弧的半张角随严重度增长: 轻伤 ±14°, 重伤 ±46° (接近四分之一环)
            float halfSpan = 14f + 32f * arc.Severity01;

            float thickness = ArcBaseThickness * (0.6f + 0.8f * arc.Severity01);
            Color col = arc.Headshot
                ? new Color(HudTokens.HeadshotColor, alpha)
                : new Color(HudTokens.DamageArc, alpha);

            // 三层弧: 外层淡、中层实、内层亮 —— 做出"有厚度的光带"而不是单调一条线
            DrawArcCentered(c, radius, screenDeg - halfSpan, screenDeg + halfSpan, 26,
                new Color(col, col.A * 0.30f), thickness * 1.7f, true);
            DrawArcCentered(c, radius, screenDeg - halfSpan, screenDeg + halfSpan, 26,
                col, thickness, true);
            DrawArcCentered(c, radius, screenDeg - halfSpan * 0.55f, screenDeg + halfSpan * 0.55f, 18,
                new Color(col, Math.Min(1f, col.A * 1.35f)), thickness * 0.45f, true);
        }

        private void DrawArcCentered(Vector2 c, float radius, float fromDeg, float toDeg,
            int points, Color col, float width, bool antialiased)
        {
            float from = fromDeg * (float)Math.PI / 180f;
            float to = toDeg * (float)Math.PI / 180f;
            DrawArc(c, radius, from, to, points, col, width, antialiased);
        }

        /// <summary>
        /// 低血 vignette: 四边向内收敛的半透明红环, 带缓慢脉动。
        /// 血量越高越淡; 高于阈值完全不画 (省绘制也避免干扰正常交战)。
        /// </summary>
        private void DrawVignette()
        {
            float hp = CurrentHealth01();
            if (hp >= VignetteThreshold) return;

            float intensity = (VignetteThreshold - hp) / VignetteThreshold;      // 0..1
            float pulse = 0.70f + 0.30f * (float)Math.Sin(_now * 4.6);
            float alpha = intensity * VignetteMaxAlpha * pulse;
            if (alpha <= 0.01f) return;

            // 由外向内 8 层, 每层更窄更淡 —— 近似径向渐变, 比 shader 便宜
            const int rings = 8;
            float maxInset = Math.Min(Size.X, Size.Y) * 0.18f;

            for (int i = 0; i < rings; i++)
            {
                float t = (float)i / rings;                 // 0 = 最外, 接近 1 = 最内
                float w = 4f + t * 30f;                     // 越内层越宽
                float a = alpha * (1f - t * 0.75f);
                if (a <= 0.006f) continue;

                var col = new Color(HudTokens.LowHealthVignette, a);

                DrawRect(new Rect2(Vector2.Zero, new Vector2(Size.X, w)), col);                 // 上
                DrawRect(new Rect2(new Vector2(0f, Size.Y - w), new Vector2(Size.X, w)), col);  // 下
                DrawRect(new Rect2(Vector2.Zero, new Vector2(w, Size.Y)), col);                 // 左
                DrawRect(new Rect2(new Vector2(Size.X - w, 0f), new Vector2(w, Size.Y)), col);  // 右
            }
        }
    }
}