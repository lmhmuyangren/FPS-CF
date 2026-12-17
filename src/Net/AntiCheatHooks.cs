using System;
using System.Collections.Generic;
using Godot;

namespace IronFlow.Net
{
    // =====================================================================================
    // 铁流行动 / IRONFLOW PROTOCOL —— 防作弊扩展点 (防作弊接口预留)
    //
    // 【定位: 这是"预留接口", 不是完整反外挂】
    // 任务书要求 "防作弊接口预留"。本文件提供:
    //   - 一套**真实可跑**的校验逻辑 (射速/弹药/移速/甩枪/伤害/穿墙), 数值都来自
    //     data/config_global.yaml 与 data/weapons.yaml 的量级, 不是摆设;
    //   - 明确的**权威服务器 vs 启发式**标注 —— 哪些检查在真服务器上必须做且能直接踢,
    //     哪些只能"可疑", 需要多信号叠加才敢动手;
    //   - 清晰的"真服务器该在哪里 kick"的落点 (见 <see cref="ViolationSeverity"/> 注释)。
    //
    // 【为什么本机原型不踢人】
    // 默认是单机原型, 踢自己人没有意义还会打断开发。所以:
    //   EnforcePolicy = false (默认) 时只统计 + GD.Print + 触发事件, 不改变游戏状态;
    //   EnforcePolicy = true 时调用方**应当**按返回的 verdict 执行 (拒绝该发子弹/踢出)。
    // 真服务器把 EnforcePolicy 打开即可。
    //
    // 【权威 vs 启发式 —— 判据】
    //   权威 (authoritative): 服务器自己就知道真相, 不依赖客户端自报。可以直接判定并踢。
    //     例: 弹匣弹药 (服务器记账)、射速 (服务器有服务器时间)、伤害上限 (服务器算伤害)。
    //   启发式 (heuristic): 只能看到客户端声称的数据, 存在合法解释 (高延迟/丢包/外设)。
    //     例: 甩枪角度 (可能是 1000Hz 鼠标 + 低帧率采样)、穿墙 (需要真实场景几何)。
    //     这类**必须**累积可疑分再动手, 单次违规绝不踢。
    // =====================================================================================

    /// <summary>违规严重程度。决定调用方该做什么。</summary>
    public enum ViolationSeverity : byte
    {
        /// <summary>无违规。</summary>
        None = 0,
        /// <summary>信息级: 仅记录, 不做任何处理。</summary>
        Info = 1,
        /// <summary>可疑: 累积可疑分, 单次不处理。</summary>
        Suspicious = 2,
        /// <summary>严重: 本次操作应被拒绝 (例如这发子弹不算)。</summary>
        Reject = 3,
        /// <summary>确定作弊: 应当踢出。<b>只有权威服务器的确定证据才允许到这一级。</b></summary>
        Kick = 4,
    }

    /// <summary>违规原因。每个原因都标注了它是权威判据还是启发式判据。</summary>
    public enum ViolationReason : byte
    {
        None = 0,

        // --- 权威 (服务器自己记账, 可直接判定) ---
        /// <summary>射速超过武器 rpm 允许的上限。[权威]</summary>
        FireRateExceeded = 10,
        /// <summary>弹匣弹药数与服务器记账不一致 (多发子弹)。[权威]</summary>
        AmmoInconsistent = 11,
        /// <summary>伤害超过武器+距离衰减允许的上限。[权威]</summary>
        ImpossibleDamage = 12,
        /// <summary>本 tick 移动距离超过物理允许的最大值 (加速外挂)。[权威]</summary>
        MoveDistanceExceeded = 13,
        /// <summary>伤害对象是已死亡/不存在的单位。[权威]</summary>
        InvalidTarget = 14,
        /// <summary>自报的单位 id 不属于该连接。[权威]</summary>
        IdentityMismatch = 15,

        // --- 启发式 (需要多信号叠加才敢动手) ---
        /// <summary>甩枪角度超过人类生理极限。[启发式] 高刷鼠标+低帧率可产生合法大角度。</summary>
        AimSnapExceeded = 30,
        /// <summary>射线被墙挡住却声称命中。[启发式] 依赖服务器场景几何; 几何不同步会误判。</summary>
        ShotThroughWall = 31,
        /// <summary>命中距离超出武器有效射程。[启发式]</summary>
        RangeExceeded = 32,
        /// <summary>换弹后弹药数不回到弹匣上限。[启发式] 依赖客户端自报。</summary>
        ReloadAnomaly = 33,
        /// <summary>输入序号回退/跳跃 (可能是重放攻击)。[启发式]</summary>
        SeqAnomaly = 34,
        /// <summary>时钟偏移异常大。[启发式]</summary>
        ClockAnomaly = 35,
    }

    /// <summary>一次校验的结论。</summary>
    public struct ValidationVerdict
    {
        /// <summary>是否通过 (无违规)。</summary>
        public bool Valid => Severity <= ViolationSeverity.Info;

        /// <summary>严重程度。调用方据此决定: 放行 / 拒绝这一发 / 踢出。</summary>
        public ViolationSeverity Severity;

        /// <summary>首个违规原因 (无违规为 None)。</summary>
        public ViolationReason Reason;

        /// <summary>人类可读说明 (给日志/HUD 用, 已本地化)。</summary>
        public string Message;

        /// <summary>该判据是权威的还是启发式的。</summary>
        public bool IsAuthoritative;

        /// <summary>本次可疑分增量 (0 = 无违规)。累积到阈值才该动手。</summary>
        public float SuspicionDelta;

        public static ValidationVerdict Ok() => new() { Severity = ViolationSeverity.None, Reason = ViolationReason.None };

        public static ValidationVerdict Fail(ViolationSeverity sev, ViolationReason reason, string message,
            bool authoritative, float suspicion = 0f)
            => new()
            {
                Severity = sev,
                Reason = reason,
                Message = message,
                IsAuthoritative = authoritative,
                SuspicionDelta = suspicion,
            };

        public override string ToString()
            => Valid ? "OK" : $"[{Severity}] {Reason}: {Message}";
    }

    /// <summary>
    /// 一次开火的校验请求。服务器收到客户端的开火申报后填这个。
    /// 注意: 标注 [客户端自报] 的字段服务器**不能全信**, 只能用来做启发式判断。
    /// </summary>
    public struct ShotValidationRequest
    {
        /// <summary>攻击者单位 id。[权威] 由连接身份决定, 不是客户端随便填的。</summary>
        public int AttackerId;

        /// <summary>声称命中的单位 id (-1 = 没打中人)。</summary>
        public int ClaimedHitUnitId;

        /// <summary>声称的命中距离 (米)。[客户端自报]</summary>
        public float ClaimedDistance;

        /// <summary>开火原点 (世界坐标)。</summary>
        public Vector3 FireOrigin;

        /// <summary>开火方向 (单位向量)。</summary>
        public Vector3 FireDirection;

        /// <summary>服务器 tick。</summary>
        public ushort Tick;

        /// <summary>武器 id (用于查 rpm/mag/damage)。</summary>
        public string WeaponId;

        /// <summary>自本次换弹以来已发射的子弹数。[客户端自报]</summary>
        public int ShotsSinceReload;

        /// <summary>声称的伤害值。[客户端自报]</summary>
        public float ClaimedDamage;

        /// <summary>是否声称爆头。</summary>
        public bool Headshot;

        /// <summary>服务器实测的射线是否被墙挡住 (由场景射线填)。false 表示没挡住。</summary>
        public bool RayBlockedByWorld;

        /// <summary>服务器实测的命中点 (由服务器射线填)。未填为 Zero。</summary>
        public Vector3 ServerHitPoint;

        /// <summary>上一发到这一发的间隔 (秒)。服务器实测, 不是客户端自报。</summary>
        public float SecondsSinceLastShot;

        /// <summary>服务器记账的该武器弹匣剩余弹药。</summary>
        public int ServerMagAmmo;

        /// <summary>武器弹匣容量 (从武器表查)。</summary>
        public int MagCapacity;

        /// <summary>武器射速 (发/分钟, 从武器表查)。</summary>
        public float WeaponRpm;

        /// <summary>武器单发基础伤害 (从武器表查)。</summary>
        public float WeaponBaseDamage;

        /// <summary>武器爆头倍率 (从武器表查)。</summary>
        public float HeadshotMult;

        /// <summary>目标单位当前存活状态 (服务器权威)。</summary>
        public bool TargetAlive;

        /// <summary>
        /// 本次开火的绝对伤害上限。0 = 由 WeaponBaseDamage × HeadshotMult × 容差推导。
        /// 服务器可以直接填自己算出的值 (含距离衰减/护甲), 避免重复推导。
        /// </summary>
        public float MaxPlausibleDamage;

        /// <summary>开火时的朝向 (弧度)。甩枪检查用; 与 PreviousYaw 相减。</summary>
        public float Yaw;

        /// <summary>被挡时墙与射线的距离 (米)。未挡为 0。</summary>
        public float WallDistance;

        /// <summary>是否为爆炸伤害。爆炸一次可以命中多个目标, 上限单独放宽。</summary>
        public bool IsExplosion;

        /// <summary>爆炸最大伤害 (config_global.yaml: bomb.explosion_damage_max = 480)。</summary>
        public float ExplosionDamageMax;

        /// <summary>上一帧该单位的朝向 (弧度), 用于甩枪检查。无上一帧时用当前值。</summary>
        public float PreviousYaw;

        /// <summary>本 tick 的间隔 (秒), 甩枪检查用。</summary>
        public float TickDeltaSec;

        /// <summary>本 tick 该单位的位移 (米), 移速检查用。</summary>
        public float MoveDistanceThisTick;

        /// <summary>该单位本 tick 允许的最大速度 (m/s), 移速检查用。0 = 用默认值。</summary>
        public float MaxAllowedSpeed;

        /// <summary>输入序号 (用于序号回退检查)。</summary>
        public uint InputSeq;

        /// <summary>上一次见过的输入序号。</summary>
        public uint LastInputSeq;
    }

    /// <summary>一次移动校验请求。</summary>
    public struct MovementValidationRequest
    {
        public int UnitId;
        public ushort Tick;
        /// <summary>本 tick 起点位置。</summary>
        public Vector3 From;
        /// <summary>本 tick 终点位置。</summary>
        public Vector3 To;
        /// <summary>本 tick 间隔 (秒)。</summary>
        public float DeltaSec;
        /// <summary>该单位允许的最大水平速度 (m/s)。0 = 用 <see cref="AntiCheatHooks.DefaultMaxSpeed"/>。</summary>
        public float MaxAllowedSpeed;
        /// <summary>是否允许滞空位移 (跳跃/掉落)。</summary>
        public bool Airborne;
        /// <summary>本 tick 的垂直位移绝对值上限 (米)。跳跃/掉落需要放宽。</summary>
        public float MaxVerticalDelta;
        /// <summary>输入序号。</summary>
        public uint InputSeq;
        /// <summary>上一次见过的输入序号。</summary>
        public uint LastInputSeq;
    }

    /// <summary>一次伤害校验请求。</summary>
    public struct DamageValidationRequest
    {
        public int AttackerId;
        public int VictimId;
        public string WeaponId;
        /// <summary>声称造成的伤害。</summary>
        public float ClaimedDamage;
        /// <summary>服务器算出的应受伤害 (含距离衰减/护甲/爆头)。</summary>
        public float ServerComputedDamage;
        /// <summary>受害单位当前血量 0..1。</summary>
        public float VictimHealth01;
        /// <summary>受害单位是否存活。</summary>
        public bool VictimAlive;
        /// <summary>是否为爆炸伤害 (爆炸半径内允许多目标, 上限单独放宽)。</summary>
        public bool IsExplosion;
        /// <summary>爆炸最大伤害 (config_global.yaml: bomb.explosion_damage_max)。</summary>
        public float ExplosionDamageMax;
        /// <summary>该武器允许的绝对上限倍率 (爆头 × 满伤 × 容差)。</summary>
        public float MaxPlausibleDamage;
    }

    /// <summary>一次违规的上报。事件订阅者 (HUD/日志/真服务器的踢出逻辑) 消费它。</summary>
    public struct ViolationReport
    {
        public int UnitId;
        public ValidationVerdict Verdict;
        /// <summary>发生时刻 (Godot 单调秒)。</summary>
        public double AtSec;
        /// <summary>累计可疑分。</summary>
        public float TotalSuspicion;
        /// <summary>该原因的累计次数。</summary>
        public int ReasonCount;
        /// <summary>人类可读说明。</summary>
        public string Message;
    }

    /// <summary>
    /// 防作弊钩子 —— **静态扩展点**。
    ///
    /// 用法 (服务器侧):
    /// <code>
    ///   var verdict = AntiCheatHooks.ValidateShot(req);
    ///   if (!verdict.Valid) AntiCheatHooks.HandleViolation(unitId, verdict);
    ///   if (verdict.Severity >= ViolationSeverity.Reject) { /* 这发子弹不算 */ }
    ///   if (verdict.Severity >= ViolationSeverity.Kick)   { /* 真服务器: 踢出 */ }
    /// </code>
    ///
    /// 默认 EnforcePolicy = false: 只统计 + 打日志 + 触发事件, 不改变游戏状态。
    /// </summary>
    public static class AntiCheatHooks
    {
        // ---------------------------------------------------------------------------
        // 可调阈值 (量级来自 data/config_global.yaml 与 weapons.yaml)
        // ---------------------------------------------------------------------------

        /// <summary>默认最大水平速度 (m/s)。config_global.yaml: speed_run = 5.4, 留 60% 余量 ⇒ 8.6。</summary>
        public const float DefaultMaxSpeed = 8.6f;

        /// <summary>默认最大垂直位移 (m/tick @64Hz)。跳跃初速 5.0 m/s ⇒ 单 tick 约 0.078 m, 留大余量。</summary>
        public const float DefaultMaxVerticalDelta = 0.9f;

        /// <summary>射速容差倍率。1.35 = 允许比武器 rpm 快 35% (抵消 tick 对齐误差/客户端提前开火)。</summary>
        public const float FireRateTolerance = 1.35f;

        /// <summary>甩枪角速度上限 (度/秒)。人类极限约 1000°/s (职业选手甩枪), 给到 3600°/s 才算异常。</summary>
        public const float MaxAimTurnDegPerSec = 3600f;

        /// <summary>伤害容差倍率 (抵消 float 精度/距离衰减量化)。</summary>
        public const float DamageTolerance = 1.25f;

        /// <summary>可疑分阈值。累积超过它才升级为 Suspicious (启发式判据绝不单次动手)。</summary>
        public const float SuspicionThreshold = 10f;

        /// <summary>可疑分随时间衰减的半衰期 (秒)。防止"历史违规"永久累积导致误踢。</summary>
        public const float SuspicionHalfLifeSec = 30f;

        /// <summary>
        /// 是否执行策略。false = 只观察 (单机原型默认); true = 调用方必须按 verdict 行动。
        /// </summary>
        public static bool EnforcePolicy { get; set; } = false;

        /// <summary>是否打印违规日志。</summary>
        public static bool LogViolations { get; set; } = true;

        // ---------------------------------------------------------------------------
        // 状态 (每单位的可疑分与计数)
        // ---------------------------------------------------------------------------

        private static readonly Dictionary<int, PlayerSuspicion> _suspicion = new();

        private static double _lastDecaySec;

        /// <summary>违规事件。HUD / 日志 / 真服务器的踢出逻辑订阅它。</summary>
        public static event Action<ViolationReport>? OnViolation;

        /// <summary>某个单位当前的累计可疑分。</summary>
        public static float GetSuspicion(int unitId)
            => _suspicion.TryGetValue(unitId, out var s) ? s.Total : 0f;

        /// <summary>某个单位某个原因的累计次数。</summary>
        public static int GetReasonCount(int unitId, ViolationReason reason)
            => _suspicion.TryGetValue(unitId, out var s) && s.Counts.TryGetValue(reason, out int c) ? c : 0;

        /// <summary>重置所有统计 (换局/重连时调)。</summary>
        public static void ResetAll()
        {
            _suspicion.Clear();
            _lastDecaySec = 0;
        }

        /// <summary>重置单个单位的统计 (重生/换边时调, 避免把重生瞬间的大位移算成加速)。</summary>
        public static void ResetUnit(int unitId) => _suspicion.Remove(unitId);

        // ---------------------------------------------------------------------------
        // 主校验入口
        // ---------------------------------------------------------------------------

        /// <summary>
        /// 校验一次开火申报。这是服务器的**必经路径**: 每收到一发客户端开火申报都要过一遍。
        ///
        /// 内部检查 (按代价从低到高):
        ///   1) 射速 vs 武器 rpm            [权威]
        ///   2) 弹匣弹药一致性              [权威]
        ///   3) 目标有效性 (死人/不存在的id) [权威]
        ///   4) 伤害上限                    [权威]
        ///   5) 移速 (随开火包捎带)         [权威]
        ///   6) 甩枪角度                    [启发式]
        ///   7) 穿墙                        [启发式]
        ///   8) 射程                        [启发式]
        ///   9) 输入序号回退                [启发式]
        /// </summary>
        public static ValidationVerdict ValidateShot(in ShotValidationRequest req)
        {
            DecaySuspicion();

            // --- 1) 射速 [权威] ---
            // 服务器自己有 tick 时间, 不依赖客户端自报的射击间隔。
            if (req.WeaponRpm > 0f && req.SecondsSinceLastShot >= 0f)
            {
                float minInterval = 60f / req.WeaponRpm;
                float allowed = minInterval * FireRateTolerance;
                if (req.SecondsSinceLastShot < allowed && req.SecondsSinceLastShot > 0f)
                {
                    return Report(req.AttackerId, ValidationVerdict.Fail(
                        ViolationSeverity.Reject, ViolationReason.FireRateExceeded,
                        $"射速超限: 间隔 {req.SecondsSinceLastShot * 1000f:F1}ms < 允许 {allowed * 1000f:F1}ms " +
                        $"(rpm {req.WeaponRpm:F0})",
                        authoritative: true, suspicion: 2f));
                }
            }

            // --- 2) 弹匣弹药一致性 [权威] ---
            // 服务器记账: 弹匣里的子弹数不可能超过容量, 也不可能"多发子弹"。
            if (req.MagCapacity > 0 && req.ServerMagAmmo > req.MagCapacity)
            {
                return Report(req.AttackerId, ValidationVerdict.Fail(
                    ViolationSeverity.Kick, ViolationReason.AmmoInconsistent,
                    $"弹匣弹药 {req.ServerMagAmmo} 超过容量 {req.MagCapacity} —— 服务器记账被破坏",
                    authoritative: true, suspicion: 100f));
            }
            if (req.ServerMagAmmo < 0)
            {
                return Report(req.AttackerId, ValidationVerdict.Fail(
                    ViolationSeverity.Reject, ViolationReason.AmmoInconsistent,
                    $"弹匣弹药为负 ({req.ServerMagAmmo})", authoritative: true, suspicion: 5f));
            }
            // 客户端自报的"换弹以来发射数"不该超过弹匣容量 (换弹会重置它)。
            if (req.MagCapacity > 0 && req.ShotsSinceReload > req.MagCapacity)
            {
                return Report(req.AttackerId, ValidationVerdict.Fail(
                    ViolationSeverity.Suspicious, ViolationReason.ReloadAnomaly,
                    $"换弹后发射数 {req.ShotsSinceReload} 超过弹匣容量 {req.MagCapacity} (客户端自报, 仅可疑)",
                    authoritative: false, suspicion: 1.5f));
            }

            // --- 3) 目标有效性 [权威] ---
            if (req.ClaimedHitUnitId >= 0 && !req.TargetAlive)
            {
                return Report(req.AttackerId, ValidationVerdict.Fail(
                    ViolationSeverity.Reject, ViolationReason.InvalidTarget,
                    $"声称命中已死亡/不存在的单位 #{req.ClaimedHitUnitId}",
                    authoritative: true, suspicion: 3f));
            }

            // --- 4) 伤害上限 [权威] ---
            // 上限 = 基础伤害 × 爆头倍率 × 容差。超过它说明客户端在自报伤害里动了手脚。
            float cap = req.MaxPlausibleDamage;
            if (cap <= 0f)
            {
                float baseCap = req.WeaponBaseDamage * Math.Max(1f, req.HeadshotMult) * DamageTolerance;
                cap = baseCap > 0f ? baseCap : 500f;   // 兜底: 没有武器表时用绝对上限
            }
            if (req.IsExplosion && req.ExplosionDamageMax > 0f)
                cap = Math.Max(cap, req.ExplosionDamageMax * DamageTolerance);

            if (req.ClaimedDamage > cap)
            {
                return Report(req.AttackerId, ValidationVerdict.Fail(
                    ViolationSeverity.Reject, ViolationReason.ImpossibleDamage,
                    $"声称伤害 {req.ClaimedDamage:F1} 超过上限 {cap:F1}",
                    authoritative: true, suspicion: 4f));
            }
            if (req.ClaimedDamage < 0f)
            {
                return Report(req.AttackerId, ValidationVerdict.Fail(
                    ViolationSeverity.Reject, ViolationReason.ImpossibleDamage,
                    $"声称伤害为负 ({req.ClaimedDamage:F1})", authoritative: true, suspicion: 4f));
            }

            // --- 5) 移速 [权威] ---
            // 开火包捎带本 tick 位移, 省一个包。
            if (req.MoveDistanceThisTick > 0f && req.TickDeltaSec > 0f)
            {
                float maxSpeed = req.MaxAllowedSpeed > 0f ? req.MaxAllowedSpeed : DefaultMaxSpeed;
                float maxDist = maxSpeed * req.TickDeltaSec;
                if (req.MoveDistanceThisTick > maxDist * 1.5f)
                {
                    return Report(req.AttackerId, ValidationVerdict.Fail(
                        ViolationSeverity.Reject, ViolationReason.MoveDistanceExceeded,
                        $"单 tick 位移 {req.MoveDistanceThisTick:F2}m 超过上限 {maxDist:F2}m (速度 {req.MoveDistanceThisTick / req.TickDeltaSec:F1} m/s)",
                        authoritative: true, suspicion: 6f));
                }
            }

            // --- 6) 甩枪角度 [启发式] ---
            // 只在角速度**远超**人类极限时才报。合法解释很多 (高刷鼠标、低帧率下的一次大采样),
            // 所以这里只加可疑分, 绝不直接拒绝。
            if (req.TickDeltaSec > 0f)
            {
                float dyaw = Math.Abs(NetProtocol.NormalizeAngle(req.Yaw - req.PreviousYaw)) * 180f / MathF.PI;
                float degPerSec = dyaw / req.TickDeltaSec;
                if (degPerSec > MaxAimTurnDegPerSec)
                {
                    return Report(req.AttackerId, ValidationVerdict.Fail(
                        ViolationSeverity.Suspicious, ViolationReason.AimSnapExceeded,
                        $"甩枪 {degPerSec:F0}°/s 超过人类极限 {MaxAimTurnDegPerSec:F0}°/s (仅可疑, 需累积)",
                        authoritative: false, suspicion: 1.5f));
                }
            }

            // --- 7) 穿墙 [启发式] ---
            // 依赖服务器场景几何。几何与客户端不同步 (比如可破坏物刚被炸开) 时会误判,
            // 所以只加可疑分。真服务器可以在这里叠加"同一玩家多次穿墙"再动手。
            if (req.RayBlockedByWorld && req.ClaimedHitUnitId >= 0)
            {
                bool claimedBeyondWall = req.WallDistance > 0f && req.ClaimedDistance > req.WallDistance + 0.5f;
                if (claimedBeyondWall)
                {
                    return Report(req.AttackerId, ValidationVerdict.Fail(
                        ViolationSeverity.Suspicious, ViolationReason.ShotThroughWall,
                        $"声称命中距离 {req.ClaimedDistance:F1}m 超过墙体距离 {req.WallDistance:F1}m " +
                        $"(射线被挡, 仅可疑 —— 可能是可破坏物状态不同步)",
                        authoritative: false, suspicion: 2f));
                }
            }

            // --- 8) 射程 [启发式] ---
            if (req.ClaimedDistance > 300f)
            {
                return Report(req.AttackerId, ValidationVerdict.Fail(
                    ViolationSeverity.Info, ViolationReason.RangeExceeded,
                    $"声称命中距离 {req.ClaimedDistance:F1}m 超出常规交战距离 (仅记录)",
                    authoritative: false, suspicion: 0.2f));
            }

            // --- 9) 输入序号回退 [启发式] ---
            if (req.LastInputSeq > 0 && req.InputSeq > 0 && req.InputSeq < req.LastInputSeq)
            {
                return Report(req.AttackerId, ValidationVerdict.Fail(
                    ViolationSeverity.Suspicious, ViolationReason.SeqAnomaly,
                    $"输入序号回退 {req.LastInputSeq} → {req.InputSeq} (可能是重放攻击, 仅可疑)",
                    authoritative: false, suspicion: 3f));
            }

            return ValidationVerdict.Ok();
        }

        /// <summary>便捷重载: 直接校验 (不用 in 参数)。</summary>
        public static ValidationVerdict ValidateShot(ShotValidationRequest req) => ValidateShot(in req);

        /// <summary>
        /// 校验一次移动申报。<see cref="ValidateShot"/> 已经捎带了移速检查,
        /// 这里是**独立的**移动校验入口, 供服务器在纯移动包 (没开火) 上做检查。
        /// </summary>
        public static ValidationVerdict ValidateMovement(in MovementValidationRequest req)
        {
            DecaySuspicion();

            if (req.DeltaSec <= 0f) return ValidationVerdict.Ok();

            Vector3 delta = req.To - req.From;
            float horiz = new Vector2(delta.X, delta.Z).Length();
            float vert = MathF.Abs(delta.Y);

            // --- 水平移速 [权威] ---
            // 位置是服务器自己模拟出来的, 所以这是权威判据, 可以直接拒。
            float maxSpeed = req.MaxAllowedSpeed > 0f ? req.MaxAllowedSpeed : DefaultMaxSpeed;
            float maxHoriz = maxSpeed * req.DeltaSec;
            // 留 50% 余量: 网络抖动导致的 tick 合并/拆分不该被判成作弊。
            if (horiz > maxHoriz * 1.5f)
            {
                return Report(req.UnitId, ValidationVerdict.Fail(
                    ViolationSeverity.Reject, ViolationReason.MoveDistanceExceeded,
                    $"水平位移 {horiz:F2}m 超过上限 {maxHoriz:F2}m " +
                    $"({horiz / req.DeltaSec:F1} m/s > {maxSpeed:F1} m/s)",
                    authoritative: true, suspicion: 6f));
            }

            // --- 垂直位移 [权威] ---
            // 滞空时放宽 (跳跃/掉落), 地面时收紧。
            float maxVert = req.MaxVerticalDelta > 0f ? req.MaxVerticalDelta : DefaultMaxVerticalDelta;
            if (!req.Airborne)
            {
                // 贴地时不该有大幅垂直位移 (除非在坡道上, 所以余量给大一些)。
                if (vert > maxVert * 2f)
                {
                    return Report(req.UnitId, ValidationVerdict.Fail(
                        ViolationSeverity.Suspicious, ViolationReason.MoveDistanceExceeded,
                        $"地面垂直位移 {vert:F2}m 异常 (可能是悬浮/穿地, 仅可疑 —— 也可能在坡道上)",
                        authoritative: false, suspicion: 2f));
                }
            }
            else if (vert > maxVert * 4f)
            {
                return Report(req.UnitId, ValidationVerdict.Fail(
                    ViolationSeverity.Reject, ViolationReason.MoveDistanceExceeded,
                    $"滞空垂直位移 {vert:F2}m 超过上限 {maxVert * 4f:F2}m",
                    authoritative: true, suspicion: 5f));
            }

            // --- 序号回退 [启发式] ---
            if (req.LastInputSeq > 0 && req.InputSeq > 0 && req.InputSeq < req.LastInputSeq)
            {
                return Report(req.UnitId, ValidationVerdict.Fail(
                    ViolationSeverity.Suspicious, ViolationReason.SeqAnomaly,
                    $"输入序号回退 {req.LastInputSeq} → {req.InputSeq}",
                    authoritative: false, suspicion: 3f));
            }

            return ValidationVerdict.Ok();
        }

        /// <summary>便捷重载: 直接校验 (不用 in 参数)。</summary>
        public static ValidationVerdict ValidateMovement(MovementValidationRequest req) => ValidateMovement(in req);

        /// <summary>
        /// 校验一次伤害结算。
        /// 与 <see cref="ValidateShot"/> 里的伤害检查不同, 这里校验的是**结算结果**
        /// (已经算完距离衰减/护甲之后的数), 所以判据是"服务器算的 vs 客户端声称的"。
        /// </summary>
        public static ValidationVerdict ValidateDamage(in DamageValidationRequest req)
        {
            DecaySuspicion();

            if (!req.VictimAlive)
            {
                return Report(req.AttackerId, ValidationVerdict.Fail(
                    ViolationSeverity.Reject, ViolationReason.InvalidTarget,
                    $"对已死亡单位 #{req.VictimId} 结算伤害", authoritative: true, suspicion: 3f));
            }

            if (req.ClaimedDamage < 0f)
            {
                return Report(req.AttackerId, ValidationVerdict.Fail(
                    ViolationSeverity.Reject, ViolationReason.ImpossibleDamage,
                    $"伤害为负 ({req.ClaimedDamage:F1})", authoritative: true, suspicion: 4f));
            }

            // 上限: 显式给的最高, 或 服务器计算值 × 容差。
            float cap = req.MaxPlausibleDamage;
            if (cap <= 0f && req.ServerComputedDamage > 0f)
                cap = req.ServerComputedDamage * DamageTolerance;
            if (req.IsExplosion && req.ExplosionDamageMax > 0f)
                cap = Math.Max(cap, req.ExplosionDamageMax * DamageTolerance);
            if (cap <= 0f) cap = 500f;

            if (req.ClaimedDamage > cap)
            {
                return Report(req.AttackerId, ValidationVerdict.Fail(
                    ViolationSeverity.Reject, ViolationReason.ImpossibleDamage,
                    $"结算伤害 {req.ClaimedDamage:F1} 超过上限 {cap:F1} " +
                    $"(服务器算出 {req.ServerComputedDamage:F1})",
                    authoritative: true, suspicion: 5f));
            }

            // 伤害不可能超过目标当前血量太多 (治疗/回血 bug 或自报血量造假)。
            if (req.VictimHealth01 >= 0f && req.ClaimedDamage > (req.VictimHealth01 * 100f) + 600f)
            {
                return Report(req.AttackerId, ValidationVerdict.Fail(
                    ViolationSeverity.Suspicious, ViolationReason.ImpossibleDamage,
                    $"伤害 {req.ClaimedDamage:F1} 远超目标剩余血量 (仅可疑)",
                    authoritative: false, suspicion: 1.5f));
            }

            return ValidationVerdict.Ok();
        }

        /// <summary>便捷重载: 直接校验 (不用 in 参数)。</summary>
        public static ValidationVerdict ValidateDamage(DamageValidationRequest req) => ValidateDamage(in req);

        // ---------------------------------------------------------------------------
        // 违规处理 —— "真服务器该在哪里 kick" 的落点
        // ---------------------------------------------------------------------------

        /// <summary>
        /// 上报一次违规: 累加可疑分 + 计数 + GD.Print + 触发 <see cref="OnViolation"/>。
        ///
        /// 【真服务器的踢出点就在这里】
        /// 当 <c>verdict.Severity == ViolationSeverity.Kick</c> 时, 本函数**不**直接踢
        /// (静态类不该持有场景/网络引用), 而是:
        ///   1) 把可疑分推到 100+ (让 <see cref="ShouldKick"/> 返回 true);
        ///   2) 触发 OnViolation, 由宿主 (GameSession / 服务器逻辑) 决定怎么处置。
        /// 宿主的标准做法:
        /// <code>
        ///   AntiCheatHooks.OnViolation += r => {
        ///       if (r.Verdict.Severity >= ViolationSeverity.Kick)
        ///           _server.KickPeer(r.UnitId, r.Message);        // ← 真服务器的踢出点
        ///   };
        /// </code>
        /// 启发式判据 (IsAuthoritative == false) **永远不该**单独走到 Kick ——
        /// 见 <see cref="ShouldKick"/> 的实现, 它要求权威判据且可疑分超阈值。
        /// </summary>
        public static ValidationVerdict Report(int unitId, ValidationVerdict verdict)
        {
            if (verdict.Valid) return verdict;

            var s = GetOrCreateSuspicion(unitId);
            s.Total += verdict.SuspicionDelta;
            if (s.Counts.TryGetValue(verdict.Reason, out int c)) s.Counts[verdict.Reason] = c + 1;
            else s.Counts[verdict.Reason] = 1;
            s.LastReason = verdict.Reason;
            s.LastAtSec = CurrentSec();
            // 权威判据的标记: ShouldKick 要求"累积到阈值 且 出现过权威违规"才踢,
            // 所以这个标记必须在这里维护, 否则那条守卫永远是死代码。
            if (verdict.IsAuthoritative) s.HasAuthoritativeViolation = true;

            var report = new ViolationReport
            {
                UnitId = unitId,
                Verdict = verdict,
                AtSec = s.LastAtSec,
                TotalSuspicion = s.Total,
                ReasonCount = s.Counts[verdict.Reason],
                Message = verdict.Message,
            };

            if (LogViolations && verdict.Severity >= ViolationSeverity.Suspicious)
            {
                GD.Print($"[AntiCheat] #{unitId} {verdict.Severity} {verdict.Reason} " +
                         $"可疑分={s.Total:F1} 次数={report.ReasonCount} :: {verdict.Message}");
            }

            OnViolation?.Invoke(report);
            return verdict;
        }

        /// <summary>
        /// 是否该踢。规则 (刻意保守):
        ///   - 判据必须是**权威的** (服务器自己知道真相), 或
        ///   - 累计可疑分超过 <see cref="SuspicionThreshold"/> **且**权威判据至少出现过一次。
        /// 纯启发式违规**永远不踢** —— 误踢真实玩家的代价远高于漏掉一个外挂。
        /// </summary>
        public static bool ShouldKick(int unitId, out string reason)
        {
            reason = "";
            if (!_suspicion.TryGetValue(unitId, out var s)) return false;

            // 权威判据直接把分推到 Kick 级 (见 ValidateShot 的 AmmoInconsistent: suspicion=100)。
            if (s.Total >= 100f)
            {
                reason = $"权威判据累计可疑分 {s.Total:F0} (最后原因 {s.LastReason})";
                return true;
            }

            // 启发式累积到阈值但没出现过权威判据 → 不踢, 只标记为"需要人工/更多信号"。
            if (s.Total >= SuspicionThreshold && !s.HasAuthoritativeViolation)
            {
                reason = "";
                return false;
            }

            if (s.Total >= SuspicionThreshold * 3f && s.HasAuthoritativeViolation)
            {
                reason = $"累计可疑分 {s.Total:F1} 且存在权威违规 (最后原因 {s.LastReason})";
                return true;
            }
            return false;
        }

        /// <summary>当前被标记为"该踢"的单位列表 (宿主巡检用)。</summary>
        public static List<int> CollectKickCandidates()
        {
            var list = new List<int>();
            foreach (var kv in _suspicion)
                if (ShouldKick(kv.Key, out _)) list.Add(kv.Key);
            return list;
        }

        // ---------------------------------------------------------------------------
        // 内部
        // ---------------------------------------------------------------------------

        private sealed class PlayerSuspicion
        {
            public float Total;
            public readonly Dictionary<ViolationReason, int> Counts = new();
            public ViolationReason LastReason = ViolationReason.None;
            public double LastAtSec;
            /// <summary>是否出现过至少一次权威判据违规。</summary>
            public bool HasAuthoritativeViolation;
        }

        private static PlayerSuspicion GetOrCreateSuspicion(int unitId)
        {
            if (_suspicion.TryGetValue(unitId, out var s)) return s;
            var n = new PlayerSuspicion();
            _suspicion[unitId] = n;
            return n;
        }

        private static double CurrentSec() => Godot.Time.GetTicksMsec() / 1000.0;

        /// <summary>可疑分按半衰期衰减, 防止历史违规永久累积导致误踢。</summary>
        private static void DecaySuspicion()
        {
            double now = CurrentSec();
            if (_lastDecaySec <= 0) { _lastDecaySec = now; return; }
            double elapsed = now - _lastDecaySec;
            if (elapsed <= 0) return;
            _lastDecaySec = now;

            if (elapsed >= SuspicionHalfLifeSec * 4)
            {
                // 隔太久: 直接清零比算衰减更干净。
                _suspicion.Clear();
                return;
            }

            float factor = (float)Math.Pow(0.5, elapsed / SuspicionHalfLifeSec);
            var toRemove = new List<int>();
            foreach (var kv in _suspicion)
            {
                kv.Value.Total *= factor;
                if (kv.Value.Total < 0.01f) toRemove.Add(kv.Key);
            }
            foreach (var id in toRemove) _suspicion.Remove(id);
        }
    }
}
