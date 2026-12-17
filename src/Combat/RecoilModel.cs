using Godot;
using IronFlow.Core;

namespace IronFlow.Combat
{
    /// <summary>
    /// 后坐力累积模型。每发子弹累加一个 2D 偏移 (X = 水平偏航, Y = 垂直俯仰, 单位: 度),
    /// 松手后按 <see cref="WeaponDef.RecoilRecovery"/> 回中, 并记录"压枪记忆"。
    ///
    /// 设计取舍:
    /// - 用"确定性图案 + 水平随机"而不是纯随机: 前者让高手能压枪 (CF 式可控后坐),
    ///   后者让压枪变成纯运气。水平分量仍带随机, 避免所有人弹道完全一致。
    /// - 图案索引只在连续射击期间推进; 松开扳机后重置, 这样点射永远打第一发。
    /// - 开镜时后坐力打折 (数据表没有这个字段, 所以用常量比例并在报告里注明)。
    /// </summary>
    public sealed class RecoilModel
    {
        /// <summary>开镜时的后坐力折扣 (数据表无对应字段, 见报告"假设")。</summary>
        public const float AdsRecoilScale = 0.75f;

        /// <summary>连续射击索引的上限 —— 超过后图案循环, 防止 long spray 无限累积。</summary>
        public const int PatternLength = 30;

        // 垂直图案: 前几发猛, 中段缓, 尾段抖 (度/发, 相对 recoil_v 的乘数)
        private static readonly float[] VerticalPattern =
        {
            1.00f, 0.92f, 0.86f, 0.84f, 0.82f, 0.80f, 0.78f, 0.80f, 0.84f, 0.88f,
            0.92f, 0.96f, 1.02f, 1.08f, 1.14f, 1.06f, 0.98f, 0.94f, 0.98f, 1.04f,
            1.10f, 1.16f, 1.22f, 1.14f, 1.06f, 1.00f, 0.96f, 1.02f, 1.08f, 1.14f,
        };

        // 水平图案: 左右交替摆动, 幅度随连发递增
        private static readonly float[] HorizontalPattern =
        {
             0.10f, -0.35f, 0.55f, -0.70f, 0.85f, -0.95f, 1.05f, -1.10f, 1.15f, -1.20f,
             1.25f, -1.25f, 1.20f, -1.15f, 1.10f, -1.00f, 0.90f, -0.80f, 0.70f, -0.60f,
             0.55f, -0.50f, 0.45f, -0.40f, 0.38f, -0.35f, 0.32f, -0.30f, 0.28f, -0.26f,
        };

        private WeaponDef? _weapon;
        private bool _firing;
        private int _shotIndex;

        public Vector2 CurrentOffsetDeg { get; private set; } = Vector2.Zero;
        public float ShotIndex => _shotIndex;
        public bool IsFiring => _firing;

        /// <summary>压枪记忆: 玩家上一梭子实际压掉的水平/垂直量 (度)。</summary>
        public Vector2 SprayMemory { get; private set; } = Vector2.Zero;

        /// <summary>当前武器 (切枪时由 WeaponInstance 设置)。</summary>
        public WeaponDef Weapon
        {
            get => _weapon;
            set
            {
                if (_weapon == value) return;
                _weapon = value;
                Reset();
            }
        }

        /// <summary>本发子弹应叠加的后坐力 (不改变内部状态, 给"预读下一发"用)。</summary>
        public Vector2 NextShotOffsetDeg(bool ads = false)
        {
            var w = _weapon;
            if (w == null) return Vector2.Zero;

            int i = _shotIndex % PatternLength;
            float v = w.RecoilV * VerticalPattern[i];
            // 水平: 图案方向 × (1 ± 20% 随机), 让弹道可学但不完全可预测
            float h = w.RecoilH * HorizontalPattern[i] * (0.8f + 0.4f * GD.Randf());
            if (ads) { v *= AdsRecoilScale; h *= AdsRecoilScale; }
            return new Vector2(h, v);
        }

        /// <summary>开火一帧调用一次; auto 武器每发都调, semi/bolt 只在真正击发时调。</summary>
        public void OnShot(WeaponDef w)
        {
            _weapon = w ?? _weapon;
            if (_weapon == null) return;

            Vector2 add = NextShotOffsetDeg();
            CurrentOffsetDeg += add;

            // 偏移上限: 防止超长连发把镜头顶到天上 (以单发 recoil_v × 12 为软上限)
            float maxDeg = _weapon.RecoilV * 12f + 4f;
            // Vector2 是值类型, `CurrentOffsetDeg.X = ...` 会改到属性的**副本**上 (CS1612)。
            // 必须读出来改完再整体赋回。
            Vector2 off = CurrentOffsetDeg;
            off.X = System.Math.Clamp(off.X, -maxDeg, maxDeg);
            off.Y = System.Math.Clamp(off.Y, -maxDeg * 1.4f, maxDeg * 1.4f);
            CurrentOffsetDeg = off;

            _firing = true;
            _shotIndex++;
        }

        /// <summary>
        /// 回中速度曲线: 指数衰减 (速度正比于剩余偏移)。
        /// 用 <c>MoveToward</c> 保证不会过冲抖振, 线性回中在高速回正时会有"卡顿感"。
        /// </summary>
        public void Update(float delta)
        {
            if (delta <= 0f) return;
            var w = _weapon;
            if (w == null) return;

            // 松手后立刻重置连发索引: 点射永远打第一发
            if (!_firing) _shotIndex = 0;

            float recovery = System.MathF.Max(0.1f, w.RecoilRecovery) * delta;
            float step = CurrentOffsetDeg.Length() * recovery * 0.25f + recovery * 0.15f;
            CurrentOffsetDeg = CurrentOffsetDeg.MoveToward(Vector2.Zero, step);
            if (CurrentOffsetDeg.Length() < 0.002f) CurrentOffsetDeg = Vector2.Zero;
        }

        /// <summary>扳机松开: 结算压枪记忆并开始回中。</summary>
        public void OnRelease()
        {
            _firing = false;
            // 记忆 = 这一梭子累积偏移的均值, 供"辅助压枪/统计"使用, 不影响当前射击
            if (_shotIndex > 0)
                SprayMemory = CurrentOffsetDeg / _shotIndex;
            _shotIndex = 0;
        }

        /// <summary>换弹 / 切枪 / 死亡: 完全复位。</summary>
        public void Reset()
        {
            CurrentOffsetDeg = Vector2.Zero;
            _shotIndex = 0;
            _firing = false;
        }

        /// <summary>把累积偏移转成弧度 (相机直接可用)。</summary>
        public Vector2 CurrentOffsetRad =>
            new(Mathf.DegToRad(CurrentOffsetDeg.X), Mathf.DegToRad(CurrentOffsetDeg.Y));
    }
}