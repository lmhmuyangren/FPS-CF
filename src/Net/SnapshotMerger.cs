using System;
using System.Collections.Generic;
using Godot;
using IronFlow.Core;

namespace IronFlow.Net
{
    // =====================================================================================
    // 铁流行动 / IRONFLOW PROTOCOL —— 快照合并器 (网络世界 → RuntimeState)
    //
    // 【这个模块解决什么】
    // docs/BUILD_CONTRACT.md §3.3 的"雷达/大地图数据同源铁律"要求在联机下也成立:
    //   唯一数据源 = Core.RuntimeState, 雷达与大地图都只读它。
    // 单机时 RuntimeState 由本地 UnitBody 直接写; 联机时**必须由本模块写** ——
    // 否则雷达读的是本地预测值, 大地图读的是服务器权威值, 两者必然对不上。
    // 所以 SnapshotMerger 是"地图数据同源"在网络场景下的落点。
    //
    // 【它做四件事】
    //   1) 实体插值缓冲: 每单位存 ~6 个快照 (带时间戳), 在 render_time = now - interpDelay 处插值;
    //      缓冲耗尽时按最后速度外推, 但有**最大外推时长**上限, 超时就不再更新 (宁可僵住也不瞬移)。
    //   2) 权威调和: 服务器血量/状态 vs 本地预测。差异小于阈值 → 轻微推近 (nudge);
    //      超过阈值 → 直接吸附 (snap)。避免"血条抖一下又跳回去"。
    //   3) 事件合并: 把 EventMessage 写进 RuntimeState.Bomb / Scores / MatchPhaseText。
    //   4) 离线兜底: TickOffline() 让零网络流量时雷达/大地图照常工作 (单机路径)。
    //
    // 【时钟域】
    // 插值必须在一个**连续**的时间域里做。这里统一用"服务器时钟域":
    //   serverNow = localNow - clockOffset    (clockOffset 由 LagCompensation 估出)
    // 快照时间戳是服务器时钟, render_time 也是服务器时钟, 两者相减才有意义。
    // =====================================================================================

    /// <summary>单个单位的插值缓冲条目。</summary>
    internal struct SnapshotSample
    {
        /// <summary>服务器时钟时间戳 (秒)。</summary>
        public double Time;
        public float X, Y, Z;
        /// <summary>已归一化的 yaw (弧度)。</summary>
        public float Yaw;
        public float Pitch;
        public UnitState State;
        public float Health01;
        public float Armor01;
        public UnitFlags Flags;
        public Team Team;
        /// <summary>该快照对应的服务器 tick (调试用)。</summary>
        public ushort Tick;
    }

    /// <summary>单个单位的插值状态。</summary>
    internal sealed class UnitInterp
    {
        /// <summary>环形缓冲, 最多 <see cref="SnapshotMerger.MaxSnapshotsPerUnit"/> 条。</summary>
        public readonly List<SnapshotSample> Samples = new();

        /// <summary>上一次已写入 RuntimeState 的位置 (外推起点)。</summary>
        public float LastX, LastY, LastZ;
        public float LastYaw;

        /// <summary>由最后两个样本估出的速度 (米/秒), 外推用。</summary>
        public float VelX, VelY, VelZ;

        /// <summary>是否处于外推状态 (缓冲耗尽)。</summary>
        public bool Extrapolating;

        /// <summary>外推已持续的时长 (秒)。</summary>
        public double ExtrapolatedFor;

        /// <summary>本单位的本地预测位置 (玩家自己)。调和时用。</summary>
        public float PredictedX, PredictedY, PredictedZ;
        public bool HasPrediction;

        /// <summary>本地预测的血量 0..1。</summary>
        public float PredictedHealth01 = 1f;

        /// <summary>该单位最近一次收到快照的服务器时间。</summary>
        public double LastSnapshotTime = double.NegativeInfinity;

        /// <summary>最近一次快照里解出的姿态位标志 (回写 ReportMotion 用)。</summary>
        public UnitFlags LastFlags;

        /// <summary>由 LastFlags 推出的移动速度归一值 (0..1), 供脚步声/回写用。</summary>
        public float Speed01;

        /// <summary>是否蹲下 (从 LastFlags 解出)。</summary>
        public bool IsCrouching;

        /// <summary>是否静步 (从 LastFlags 解出)。</summary>
        public bool IsWalking;

        /// <summary>最后一次写入 RuntimeState 的 RealTime, 给 UnitIntel.LastUpdateReal 用。</summary>
        public float LastRealUpdate;

        /// <summary>
        /// 取第 i 个样本 (0 = 最旧)。
        /// List<T> 的下标器不产生引用, 所以返回拷贝——结构体很小, 拷贝无成本。
        /// </summary>
        public SnapshotSample At(int i) => Samples[i];

        public int Count => Samples.Count;
    }

    /// <summary>
    /// 快照合并器 —— 把权威快照/事件写进 <see cref="RuntimeState"/>, 供雷达与大地图同源读取。
    /// 单机 (零流量) 时调 <see cref="TickOffline"/> 即可保持雷达工作。
    /// </summary>
    public partial class SnapshotMerger : Node
    {

        // 说明: 这里原本有一个 `_lastDelta` 字段, 注释说由宿主的 Tick(delta) 喂入。
        // 那个方法不存在, 字段从未被赋值 —— 已删除, FrameDelta 现在直接问引擎 (§AO1)。
        // ---------------------------------------------------------------------------
        // 配置
        // ---------------------------------------------------------------------------

        /// <summary>每单位保留的快照数。任务书要求 ~6。</summary>
        [Export] public int MaxSnapshotsPerUnit { get; set; } = 6;

        /// <summary>插值延迟下限 (秒)。防止 RTT=0 时缓冲深度为 0 导致抖动。</summary>
        [Export] public float MinInterpolationDelay { get; set; } = 0.05f;

        /// <summary>插值延迟上限 (秒)。RTT 很大时不要无脑加深, 否则手感太肉。</summary>
        [Export] public float MaxInterpolationDelay { get; set; } = 0.25f;

        /// <summary>最大外推时长 (秒)。超过后不再外推 (宁可让单位僵在原地也不让它飞)。</summary>
        [Export] public float MaxExtrapolationSec { get; set; } = 0.30f;

        /// <summary>血量差异超过这个值才 snap, 否则 nudge。</summary>
        [Export] public float HealthSnapThreshold { get; set; } = 0.06f;

        /// <summary>nudge 的收敛速率 (每秒收敛比例)。</summary>
        [Export] public float HealthNudgeRate { get; set; } = 8.0f;

        /// <summary>位置差异超过这个值 (米) 才 snap, 否则 nudge。1.5 m ≈ 半个身位。</summary>
        [Export] public float PositionSnapThreshold { get; set; } = 1.5f;

        /// <summary>本地玩家的位置 nudge 速率 (每秒收敛比例)。</summary>
        [Export] public float PositionNudgeRate { get; set; } = 12.0f;

        /// <summary>
        /// 快照间隔 (秒), 用于推导插值延迟。默认 1/30 ≈ 33 ms (服务器 30 Hz 广播快照)。
        /// </summary>
        [Export] public float SnapshotInterval { get; set; } = 1f / 30f;

        /// <summary>true = 把合并后的位置回写到 UnitBody.GlobalPosition (联机下的远端单位)。</summary>
        [Export] public bool WriteBackToUnits { get; set; } = true;

        // ---------------------------------------------------------------------------
        // 状态
        // ---------------------------------------------------------------------------

        private readonly Dictionary<int, UnitInterp> _interp = new();

        /// <summary>本地时钟 → 服务器时钟 的偏移 (秒)。由宿主从 LagCompensation 灌进来。</summary>
        private double _clockOffset;

        /// <summary>最近一次处理的服务器 tick。</summary>
        public ushort LastServerTick { get; private set; }

        /// <summary>最近一次快照里的 ackedTick (本地预测回滚锚点)。</summary>
        public ushort LastAckedTick { get; private set; }

        /// <summary>当前插值延迟 (秒), 由 RTT 推导并夹在 [Min, Max]。</summary>
        public float InterpolationDelay { get; private set; } = 0.05f;

        /// <summary>当前渲染时间 (服务器时钟域, 秒)。调试面板用。</summary>
        public double RenderTime { get; private set; }

        /// <summary>最近一次快照的到达本地时刻 (秒)。用于检测"快照断了"。</summary>
        public double LastSnapshotLocalTime { get; private set; } = double.NegativeInfinity;

        /// <summary>本帧/本次调用合并的单位数。</summary>
        public int LastMergedUnitCount { get; private set; }

        /// <summary>外推中的单位数。>0 说明快照流不够密。</summary>
        public int ExtrapolatingUnitCount { get; private set; }

        /// <summary>合并事件 (供 KillFeed / 音效 / HUD 消费)。签 name 与任务 D 的 KillEvent 对齐。</summary>
        public event Action<EventMessage>? OnEvent;

        /// <summary>可选的传输层引用 —— 用于按测得 RTT 推导插值延迟。可以为 null。</summary>
        public NetTransport? Transport { get; set; }

        /// <summary>可选的单位表 —— WriteBackToUnits 为 true 时把插值结果回写。</summary>
        public IReadOnlyList<Combat.UnitBody>? Units { get; set; }

        // ---------------------------------------------------------------------------
        // 时钟
        // ---------------------------------------------------------------------------

        /// <summary>设置 本地时钟 → 服务器时钟 的偏移 (秒)。宿主从 LagCompensation 取。</summary>
        public void SetClockOffset(double offsetSec) => _clockOffset = offsetSec;

        /// <summary>把本地时刻换算到服务器时钟域。</summary>
        public double LocalToServerTime(double localSec) => localSec - _clockOffset;

        /// <summary>Godot 单调秒作为本地时钟。</summary>
        public double LocalNow => Time.GetTicksMsec() / 1000.0;

        // ---------------------------------------------------------------------------
        // 快照入口
        // ---------------------------------------------------------------------------

        /// <summary>
        /// 消费一个服务器快照。这是联机路径的主入口。
        /// 返回 false 表示包不完整 (调用方可选择丢弃并计数)。
        /// </summary>
        public bool ApplySnapshot(SnapshotMessage snap, RuntimeState state)
        {
            if (snap == null || state == null) return false;

            LastServerTick = snap.Tick;
            LastAckedTick = snap.AckedTick;
            double now = LocalNow;
            LastSnapshotLocalTime = now;

            // 用测得 RTT 推导插值深度。Transport 为 null 时用固定值 (单机/无测量场景)。
            InterpolationDelay = Transport != null
                ? (float)Math.Clamp(Transport.SuggestInterpolationDelay(
                      MinInterpolationDelay, MaxInterpolationDelay, SnapshotInterval),
                      MinInterpolationDelay, MaxInterpolationDelay)
                : Math.Clamp(SnapshotInterval * 1.5f, MinInterpolationDelay, MaxInterpolationDelay);

            double serverNow = LocalToServerTime(now);
            RenderTime = serverNow - InterpolationDelay;

            LastMergedUnitCount = 0;
            for (int i = 0; i < snap.Units.Count; i++)
            {
                ref readonly UnitSnapshot us = ref NetContractsHelper.Get(snap, i);
                MergeUnit(us, snap.Tick, snap.ServerTime, state);
                LastMergedUnitCount++;
            }

            return true;
        }

        /// <summary>把单个单位快照塞进插值缓冲, 并在 render_time 处求值写进 RuntimeState。</summary>
        private void MergeUnit(in UnitSnapshot us, ushort tick, float snapServerTime, RuntimeState state)
        {
            var ch = GetOrCreate(us.Id);

            // 【时钟域】包里的 ServerTime **已经在服务器时钟域**, 不需要任何换算。
            // 只有"本地测得的时间"才需要减 _clockOffset。这里刻意不换算, 避免双重偏移。
            double sampleTime = snapServerTime > 0f ? snapServerTime : LocalToServerTime(LocalNow);

            var s = new SnapshotSample
            {
                Time = sampleTime,
                X = us.Position.X,
                Y = us.Position.Y,
                Z = us.Position.Z,
                Yaw = us.Yaw,
                Pitch = us.Pitch,
                State = (UnitState)us.State,
                Health01 = NetProtocol.DenormalizeHealth01(us.Health01),
                Armor01 = NetProtocol.DenormalizeHealth01(us.Armor01),
                Flags = us.UnitFlags,
                Team = us.Team,
                Tick = tick,
            };

            PushSample(ch, s);
            ch.LastSnapshotTime = sampleTime;

            // --- 在 render_time 处求值 ---
            float px, py, pz, pyaw;
            bool extrapolated = EvaluateAt(ch, RenderTime, out px, out py, out pz, out pyaw);
            ch.Extrapolating = extrapolated;

            var intel = state.GetOrCreate(us.Id);
            bool isLocal = us.Id == state.LocalUnitId;

            // --- 本地玩家: 用预测值调和, 而不是被权威值直接顶掉 ---
            if (isLocal && ch.HasPrediction)
            {
                float dx = ch.PredictedX - px;
                float dy = ch.PredictedY - py;
                float dz = ch.PredictedZ - pz;
                float dist = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);

                if (dist > PositionSnapThreshold)
                {
                    // 差异过大 (传送/重生/严重回滚) → 吸附。
                    px = ch.PredictedX; py = ch.PredictedY; pz = ch.PredictedZ;
                }
                else if (dist > 0.01f)
                {
                    // 差异小 → 朝权威值轻微收敛, 避免视觉上"被网络拽着走"。
                    float t = Math.Clamp(PositionNudgeRate * (float)FrameDelta(), 0f, 1f);
                    px += dx * t; py += dy * t; pz += dz * t;
                }
            }

            // --- 写进 RuntimeState (雷达/大地图的唯一数据源) ---
            intel.PosX = px; intel.PosY = py; intel.PosZ = pz;
            intel.Yaw = pyaw;
            intel.Pitch = s.Pitch;
            intel.Team = s.Team;
            intel.State = s.State;
            intel.Health01 = s.Health01;
            intel.Armor01 = s.Armor01;
            intel.IsLocal = isLocal;
            intel.LastUpdateReal = (float)LocalNow;
            ch.LastRealUpdate = intel.LastUpdateReal;

            // --- 状态位 → UnitIntel 字段 ---
            bool crouch = (s.Flags & UnitFlags.Crouching) != 0;
            bool walk = (s.Flags & UnitFlags.Walking) != 0;
            bool firing = (s.Flags & UnitFlags.Firing) != 0;
            bool reload = (s.Flags & UnitFlags.Reloading) != 0;
            bool carrying = (s.Flags & UnitFlags.CarryingBomb) != 0;
            bool planting = (s.Flags & UnitFlags.Planting) != 0;
            bool defusing = (s.Flags & UnitFlags.Defusing) != 0;

            intel.Reloading = reload;
            intel.CarriesBomb = carrying;
            intel.PerformingObjective = planting || defusing;
            if (planting) intel.ObjectiveKind = ObjectiveKind.Planting;
            else if (defusing) intel.ObjectiveKind = ObjectiveKind.Defusing;
            else if (intel.ObjectiveKind != ObjectiveKind.None) intel.ObjectiveKind = ObjectiveKind.None;

            if (firing) intel.LastShotYaw = pyaw;

            // 缓存姿态位, 供 WriteBack 的 ReportMotion 用 (回写需要"这个单位现在什么姿态")。
            ch.LastFlags = s.Flags;
            ch.IsCrouching = crouch;
            ch.IsWalking = walk;
            ch.Speed01 = walk ? 0.45f : (crouch ? 0.25f : 1f);

            // --- 血量调和 (权威 vs 本地预测) ---
            ReconcileHealth(ch, intel, isLocal);

            // --- 死亡时间戳 ---
            if (s.State == UnitState.Dead && intel.DiedAt < 0f)
                intel.DiedAt = (float)LocalNow;
            else if (s.State == UnitState.Alive)
                intel.DiedAt = -1f;

            // --- 回写到 UnitBody (联机下的远端单位) ---
            if (WriteBackToUnits && Units != null && !isLocal)
                WriteBack(ch, us.Id, px, py, pz, pyaw);

            // 保存"上一次已提交"的位置, 供下一轮外推用。
            ch.LastX = px; ch.LastY = py; ch.LastZ = pz; ch.LastYaw = pyaw;
        }

        /// <summary>血量调和: 差异大 → snap, 差异小 → nudge。</summary>
        private void ReconcileHealth(UnitInterp ch, UnitIntel intel, bool isLocal)
        {
            float auth = intel.Health01;
            if (!isLocal || !ch.HasPrediction)
            {
                // 远端单位或没有本地预测: 权威值直接就是显示值。
                ch.PredictedHealth01 = auth;
                return;
            }

            float pred = ch.PredictedHealth01;
            float delta = auth - pred;
            if (MathF.Abs(delta) <= HealthSnapThreshold)
            {
                // 小差异: 朝权威值收敛 (视觉上血条平滑)。
                float t = Math.Clamp(HealthNudgeRate * (float)FrameDelta(), 0f, 1f);
                ch.PredictedHealth01 = pred + delta * t;
            }
            else
            {
                // 大差异 (被一击打残/回滚纠错): 直接吸附, 不要拖泥带水。
                ch.PredictedHealth01 = auth;
            }
            intel.Health01 = ch.PredictedHealth01;
        }

        /// <summary>
        /// 当前帧长。
        ///
        /// <para><b>直接问引擎, 不靠宿主喂</b> (§AO1 修过的一处)。</para>
        /// <para>原来这里读 <c>_lastDelta</c>, 注释说"宿主每帧调 <c>Tick(delta)</c>
        /// 时会更新它" —— 但 <c>Tick(delta)</c> 这个方法**根本不存在**
        /// (全仓库只有 <c>TickOffline(state)</c>), <c>_lastDelta</c> 声明后从未被赋值。
        /// 于是 <c>FrameDelta()</c> 恒返回 1/60。</para>
        ///
        /// <para>后果: 位置/血量的 nudge 收敛系数被钉死在 60Hz 假设上。
        /// 项目在普通笔记本上的硬指标是 45 FPS、最低 30 FPS ——
        /// 也就是说**恰好在最需要它的场景里算错**, 而且没有任何日志。</para>
        /// </summary>
        private double FrameDelta()
        {
            // Engine.GetFramesPerSecond() 是引擎自己统计的, 不需要宿主配合,
            // 也不会在"忘了调某个方法"时静默退化成常量。
            double fps = Engine.GetFramesPerSecond();
            if (fps > 0.0) return 1.0 / fps;

            // FPS 读不到 (还没开始渲染 / 无头环境) —— 这是**降级**, 必须留痕。
            // 原来这里静默退回 60Hz, 正是 §AL3 说的静默降级。
            if (_deltaWarned != 2)
            {
                _deltaWarned = 2;
                GD.PrintErr("[Net][降级] 读不到引擎帧率, nudge 收敛系数退回 60Hz 假设 " +
                            "—— 低帧率下位置/血量校正会偏慢");
            }
            return 1.0 / 60.0;
        }

        /// <summary>帧率降级只告警一次, 避免每帧刷屏。</summary>
        private int _deltaWarned;

        /// <summary>
        /// 把插值结果回写到远端 <see cref="Combat.UnitBody"/>。
        /// 注意: 契约里的 UnitBody 没有公开的"设置朝向"接口 (只有 MoveYawRad 由 ReportMotion 写),
        /// 所以这里只回写位置 + 通过 ReportMotion 同步姿态, 朝向交给节点自身的视觉层从 Intel.Yaw 读。
        /// 如果任务 B 之后加了 SetYaw, 在这里补一行即可 —— 这是本模块对外的唯一"接口请求"。
        /// </summary>
        private void WriteBack(UnitInterp ch, int id, float x, float y, float z, float yaw)
        {
            if (Units == null) return;
            for (int i = 0; i < Units.Count; i++)
            {
                var u = Units[i];
                if (u == null || u.UnitId != id) continue;
                // 只改远端单位的位置; 本地玩家由 PlayerController 自己管。
                u.GlobalPosition = new Vector3(x, y, z);
                u.ReportMotion(ch.Speed01, yaw, ch.IsCrouching, ch.IsWalking);
                break;
            }
        }

        // ---------------------------------------------------------------------------
        // 插值缓冲
        // ---------------------------------------------------------------------------

        private UnitInterp GetOrCreate(int id)
        {
            if (_interp.TryGetValue(id, out var ch)) return ch;
            var n = new UnitInterp();
            _interp[id] = n;
            return n;
        }

        /// <summary>压入一个样本, 维持缓冲上限, 并按时间顺序去重。</summary>
        private void PushSample(UnitInterp ch, SnapshotSample s)
        {
            // 时间倒流的样本 (乱序/重复包) 直接丢弃: 插值域必须单调。
            if (ch.Count > 0 && s.Time <= ch.At(ch.Count - 1).Time) return;

            ch.Samples.Add(s);
            while (ch.Count > Math.Max(2, MaxSnapshotsPerUnit))
                ch.Samples.RemoveAt(0);

            // 用最后两个样本估速度 (外推用)。
            if (ch.Count >= 2)
            {
                SnapshotSample a = ch.At(ch.Count - 2);
                SnapshotSample b = ch.At(ch.Count - 1);
                double dt = b.Time - a.Time;
                if (dt > 1e-4)
                {
                    ch.VelX = (b.X - a.X) / (float)dt;
                    ch.VelY = (b.Y - a.Y) / (float)dt;
                    ch.VelZ = (b.Z - a.Z) / (float)dt;
                }
            }
        }

        /// <summary>
        /// 在指定服务器时刻求值。缓冲内 → 插值; 缓冲耗尽且未超外推上限 → 外推; 否则返回上次位置。
        /// 返回 true 表示本次是外推结果。
        /// </summary>
        private bool EvaluateAt(UnitInterp ch, double t, out float x, out float y, out float z, out float yaw)
        {
            x = ch.LastX; y = ch.LastY; z = ch.LastZ; yaw = ch.LastYaw;

            int n = ch.Count;
            if (n == 0) return false;

            // 缓冲里只有一个样本: 直接用, 不外推 (没有速度信息)。
            if (n == 1)
            {
                SnapshotSample s0 = ch.At(0);
                x = s0.X; y = s0.Y; z = s0.Z; yaw = s0.Yaw;
                ch.ExtrapolatedFor = 0;
                return false;
            }

            // 找第一个 Time >= t 的样本, 在它与前一个之间插值。
            for (int i = 1; i < n; i++)
            {
                SnapshotSample b = ch.At(i);
                if (b.Time < t) continue;

                SnapshotSample a = ch.At(i - 1);
                double span = b.Time - a.Time;
                float f = span > 1e-6 ? (float)((t - a.Time) / span) : 0f;
                f = Math.Clamp(f, 0f, 1f);

                x = a.X + (b.X - a.X) * f;
                y = a.Y + (b.Y - a.Y) * f;
                z = a.Z + (b.Z - a.Z) * f;
                yaw = NetProtocol.LerpAngle(a.Yaw, b.Yaw, f);

                ch.ExtrapolatedFor = 0;
                return false;
            }

            // t 落在缓冲最新样本之后 → 外推。
            SnapshotSample last = ch.At(n - 1);
            double beyond = t - last.Time;
            if (beyond <= 0)
            {
                // render_time 比最新样本还旧 (缓冲太浅), 用最新样本。
                x = last.X; y = last.Y; z = last.Z; yaw = last.Yaw;
                ch.ExtrapolatedFor = 0;
                return false;
            }

            if (ch.ExtrapolatedFor > MaxExtrapolationSec)
            {
                // 超出最大外推时长: 冻结在最后一个已知位置。
                // 宁可让单位看起来僵住, 也不要让它按错误速度飞出去。
                ch.ExtrapolatedFor += beyond;
                return true;
            }

            ch.ExtrapolatedFor += beyond;
            x = last.X + ch.VelX * (float)beyond;
            y = last.Y + ch.VelY * (float)beyond;
            z = last.Z + ch.VelZ * (float)beyond;
            yaw = last.Yaw;
            return true;
        }

        // ---------------------------------------------------------------------------
        // 事件合并
        // ---------------------------------------------------------------------------

        /// <summary>
        /// 消费一个事件, 写进 RuntimeState (Bomb / Scores / MatchPhaseText) 并转发给订阅者。
        /// </summary>
        public void ApplyEvent(EventMessage ev, RuntimeState state)
        {
            if (ev == null || state == null) return;

            switch (ev.Kind)
            {
                case GameEventKind.Plant:
                    state.Bomb.Present = true;
                    state.Bomb.Planted = true;
                    state.Bomb.Exploded = false;
                    state.Bomb.Defused = false;
                    state.Bomb.CarrierTeam = ev.ActorTeam;
                    state.Bomb.CarrierUnitId = ev.ActorId;
                    state.Bomb.SiteId = ev.SiteId;
                    state.Bomb.PlantX = ev.Point.X;
                    state.Bomb.PlantZ = ev.Point.Z;
                    // 下包倒计时来自 config_global.yaml 的 bomb.explosion_delay_after_plant;
                    // 这里用事件里带的进度/时长, 缺失时保持 -1 (由 Modes 模块填)。
                    break;

                case GameEventKind.Defuse:
                    if (ev.ObjectiveProgress01 >= 0.999f)
                    {
                        state.Bomb.Defused = true;
                        state.Bomb.BeingDefused = false;
                        state.Bomb.DefuseProgress01 = 1f;
                    }
                    else
                    {
                        // 被打断: 保留进度, 标记为正在拆。
                        state.Bomb.BeingDefused = ev.ObjectiveProgress01 > 0f;
                        state.Bomb.DefuseProgress01 = ev.ObjectiveProgress01;
                    }
                    break;

                case GameEventKind.RoundEnd:
                    state.Scores[0] = ev.ScoreRed;
                    state.Scores[1] = ev.ScoreBlue;
                    state.MatchPhaseText = ev.MatchPhaseText;
                    break;

                case GameEventKind.MatchEnd:
                    state.Scores[0] = ev.ScoreRed;
                    state.Scores[1] = ev.ScoreBlue;
                    state.MatchPhaseText = ev.MatchPhaseText;
                    state.MatchTimeRemaining = ev.MatchTimeRemaining;
                    break;

                case GameEventKind.Score:
                    state.Scores[0] = ev.ScoreRed;
                    state.Scores[1] = ev.ScoreBlue;
                    break;

                case GameEventKind.MatchState:
                    state.MatchTimeRemaining = ev.MatchTimeRemaining;
                    state.MatchPhaseText = ev.MatchPhaseText;
                    break;

                case GameEventKind.RoundStart:
                    state.MatchPhaseText = ev.MatchPhaseText;
                    state.MatchTimeRemaining = ev.MatchTimeRemaining;
                    // 新回合: C4 状态复位。
                    state.Bomb = new BombIntel();
                    break;

                case GameEventKind.Spawn:
                case GameEventKind.Respawn:
                    // 传送类事件: 必须清掉该单位的插值缓冲与外推状态, 否则会从上一个位置"滑"过来。
                    if (_interp.TryGetValue(ev.ActorId, out var ch))
                    {
                        ch.Samples.Clear();
                        ch.VelX = ch.VelY = ch.VelZ = 0f;
                        ch.Extrapolating = false;
                        ch.ExtrapolatedFor = 0;
                        ch.HasPrediction = false;
                    }
                    if (state.Units.TryGetValue(ev.ActorId, out var intel))
                    {
                        intel.PosX = ev.Point.X;
                        intel.PosY = ev.Point.Y;
                        intel.PosZ = ev.Point.Z;
                        intel.Yaw = ev.SpawnYaw;
                        intel.State = UnitState.Alive;
                        intel.Health01 = 1f;
                        intel.Armor01 = 1f;
                        intel.Team = ev.ActorTeam;
                        intel.SlotNumber = ev.SlotNumber;
                        intel.DiedAt = -1f;
                    }
                    break;

                case GameEventKind.Kill:
                    if (state.Units.TryGetValue(ev.VictimId, out var v))
                    {
                        v.State = UnitState.Dead;
                        v.Health01 = 0f;
                        if (v.DiedAt < 0f) v.DiedAt = (float)LocalNow;
                    }
                    if (_interp.TryGetValue(ev.VictimId, out var vch))
                    {
                        vch.Samples.Clear();
                        vch.VelX = vch.VelY = vch.VelZ = 0f;
                    }
                    break;

                case GameEventKind.HitConfirm:
                    if (state.Units.TryGetValue(ev.VictimId, out var h))
                    {
                        h.Known |= IntelSource.HitTaken;
                        // 【时间戳必须一起写 (§CN)】
                        // 之前只写 Known 不写时间戳 —— 修 §CN 的感知过期后,
                        // 没有时间戳的 HitTaken 情报会被 MapMarkerStore 判为过期而不显示
                        // (旧代码恰好相反: 会永远 Radio)。按 BotPerception 的约定,
                        // HitTaken 属于"听到/打到"类 -> LastHeardTime。
                        h.LastHeardTime = (float)LocalNow;
                    }
                    break;

                case GameEventKind.HitDeny:
                    // 服务器否认: 本地预测打空了。上层 (预测模块) 应撤销这一发的表现。
                    break;
            }

            OnEvent?.Invoke(ev);
        }

        // ---------------------------------------------------------------------------
        // 本地预测接口 (宿主/PlayerController 调)
        // ---------------------------------------------------------------------------

        /// <summary>
        /// 登记本地玩家的预测位置/血量。调和逻辑会拿它跟权威值比。
        /// 由 PlayerController 在每次本地模拟后调。
        /// </summary>
        public void SetLocalPrediction(int unitId, Vector3 pos, float health01)
        {
            var ch = GetOrCreate(unitId);
            ch.PredictedX = pos.X; ch.PredictedY = pos.Y; ch.PredictedZ = pos.Z;
            ch.PredictedHealth01 = health01;
            ch.HasPrediction = true;
        }

        /// <summary>清除某个单位的预测标记 (重生/换边时)。</summary>
        public void ClearPrediction(int unitId)
        {
            if (_interp.TryGetValue(unitId, out var ch)) ch.HasPrediction = false;
        }

        // ---------------------------------------------------------------------------
        // 离线兜底 (单机路径, 零网络流量)
        // ---------------------------------------------------------------------------

        /// <summary>
        /// **单机模式入口。** 零网络流量时调这个: 它把本地 UnitBody 的状态传播进 RuntimeState,
        /// 让雷达/战术大地图照常工作 —— 这正是"只做单机原型但雷达不能瞎"的保证。
        /// 联机时**不要**调它 (会与快照写入打架), 只调 ApplySnapshot/ApplyEvent。
        /// </summary>
        public void TickOffline(RuntimeState state)
        {
            if (state == null) return;

            double now = LocalNow;
            foreach (var kv in state.Units)
            {
                var intel = kv.Value;
                // 单机下 RuntimeState 的位置本来就该由 UnitBody.ReportMotion/SyncIntel 写好了;
                // 这里只做两件事: ① 刷新"最后更新时间"让淡出逻辑正常; ② 保证 Intel 条目存在。
                intel.LastUpdateReal = (float)now;
                if (intel.State == UnitState.Alive) intel.DiedAt = -1f;
            }

            // 单机没有快照流, 所以不存在外推。
            ExtrapolatingUnitCount = 0;
            LastMergedUnitCount = state.Units.Count;
        }

        /// <summary>
        /// 把本地 UnitBody 的状态刷进 RuntimeState (单机 + 联机下的本地玩家都用它)。
        /// 这是"本地权威"路径, 与 ApplySnapshot 的"远端权威"路径互补。
        /// </summary>
        public void SyncLocalUnit(Combat.UnitBody body, RuntimeState state)
        {
            if (body == null || state == null) return;
            var intel = state.GetOrCreate(body.UnitId);
            var p = body.GlobalPosition;
            intel.PosX = p.X; intel.PosY = p.Y; intel.PosZ = p.Z;
            intel.Team = body.Team;
            intel.State = body.State;
            intel.Health01 = body.MaxHealth > 0 ? body.Health / body.MaxHealth : 0f;
            intel.Armor01 = body.MaxArmor > 0 ? body.Armor / body.MaxArmor : 0f;
            intel.IsLocal = true;
            intel.LastUpdateReal = (float)LocalNow;

            var ch = GetOrCreate(body.UnitId);
            ch.PredictedX = p.X; ch.PredictedY = p.Y; ch.PredictedZ = p.Z;
            ch.PredictedHealth01 = intel.Health01;
            ch.HasPrediction = true;
        }

        // ---------------------------------------------------------------------------
        // 每帧
        // ---------------------------------------------------------------------------

        public override void _Process(double delta)
        {
            // 统计外推单位数, 给调试面板/HUD 用 (外推过多 = 快照流不够密, 该报警)。
            int ex = 0;
            foreach (var kv in _interp)
                if (kv.Value.Extrapolating) ex++;
            ExtrapolatingUnitCount = ex;
        }

        /// <summary>清掉某个单位的插值缓冲 (重生/传送时必须调)。</summary>
        public void ResetUnit(int unitId)
        {
            if (!_interp.TryGetValue(unitId, out var ch)) return;
            ch.Samples.Clear();
            ch.VelX = ch.VelY = ch.VelZ = 0f;
            ch.Extrapolating = false;
            ch.ExtrapolatedFor = 0;
            ch.HasPrediction = false;
            ch.LastSnapshotTime = double.NegativeInfinity;
        }

        /// <summary>清掉所有单位的插值缓冲 (换局/换图)。</summary>
        public void ResetAll()
        {
            _interp.Clear();
            ExtrapolatingUnitCount = 0;
            LastMergedUnitCount = 0;
        }

        /// <summary>移除不再存在的单位 (服务器快照里消失了)。</summary>
        public void PruneMissing(IEnumerable<int> presentIds)
        {
            if (presentIds == null) return;
            var keep = new HashSet<int>(presentIds);
            var toRemove = new List<int>();
            foreach (var kv in _interp)
                if (!keep.Contains(kv.Key)) toRemove.Add(kv.Key);
            foreach (var id in toRemove) _interp.Remove(id);
        }
    }

    /// <summary>SnapshotMessage 的只读下标访问辅助 (避免 Pack/Apply 路径上的额外拷贝)。</summary>
    internal static class NetContractsHelper
    {
        public static ref readonly UnitSnapshot Get(SnapshotMessage s, int i)
        {
            System.Span<UnitSnapshot> span =
                System.Runtime.InteropServices.CollectionsMarshal.AsSpan(s.Units);
            return ref span[i];
        }
    }
}