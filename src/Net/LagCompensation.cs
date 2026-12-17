using System;
using System.Collections.Generic;
using Godot;
using IronFlow.Combat;
using IronFlow.Core;

namespace IronFlow.Net
{
    // =====================================================================================
    // 铁流行动 / IRONFLOW PROTOCOL —— 延迟补偿 (服务器端回滚命中判定)
    //
    // 【解决什么问题】
    // 客户端在 t_client 开火, 包到达服务器已经是 t_server = t_client + RTT/2 + 抖动。
    // 如果服务器拿"此刻"的位置去判定命中, 高延迟玩家会大量打空 (他屏幕上明明打中了)。
    // 标准解法是**回滚 (rewind)**: 服务器存下每个单位过去 ~1 秒的位置/朝向历史,
    // 把候选单位瞬移到"客户端开火那一刻"的状态, 重跑射线, 再还原。
    //
    // 【防滥用】回滚时长必须被夹住 (默认上限 250 ms)。
    // 否则高延迟玩家可以把回滚窗口拉得极大, 等价于"看到人就判定命中" —— 那是外挂行为。
    // 同时时钟偏移估计必须是**平滑**的, 否则单次抖动会让回滚方向乱跳。
    //
    // 【时钟域】
    // ClientTimeToServerTime 用平滑后的偏移把客户端时钟映射到服务器时钟。
    // 服务器侧调用方传入的 clientTime 必须是"客户端自己认为的开火时刻"。
    // =====================================================================================

    /// <summary>单个单位在某一时刻的位置历史样本。</summary>
    internal struct RewindSample
    {
        /// <summary>服务器时钟时间戳 (秒)。</summary>
        public double Time;
        public float X, Y, Z;
        /// <summary>已归一化的 yaw (弧度)。</summary>
        public float Yaw;
        public float Pitch;
        public UnitState State;
        public float Health01;
        /// <summary>碰撞胶囊半径 (回滚时用同一半径重跑射线, 否则判定会偏)。</summary>
        public float Radius;
    }

    /// <summary>单个单位的回滚历史环形缓冲。</summary>
    internal sealed class RewindHistory
    {
        public readonly List<RewindSample> Samples = new();
        /// <summary>最近一次记录时刻。</summary>
        public double LastTime = double.NegativeInfinity;
    }

    /// <summary>一次回滚判定的结果。</summary>
    public struct LagCompResult

    {
        /// <summary>是否命中。</summary>
        public bool Hit;
        /// <summary>命中的单位 (未命中为 null)。</summary>
        public UnitBody? Unit;
        /// <summary>命中点 (世界坐标)。</summary>
        public Vector3 HitPoint;
        /// <summary>命中距离 (米)。</summary>
        public float Distance;
        /// <summary>命中的是哪个部位。</summary>
        public HitBone Bone;
        /// <summary>实际回滚了多少毫秒 (0 = 没回滚, 用的当前状态)。</summary>
        public float RewoundMs;
        /// <summary>回滚是否因为超过上限而被夹住 (true = 这个客户端延迟很高, 值得关注)。</summary>
        public bool ClampApplied;
        /// <summary>回滚是否因为历史不足而退化成了"用当前状态判定"。</summary>
        public bool InsufficientHistory;
    }

    /// <summary>
    /// 服务器端延迟补偿: 存单位历史, 按客户端开火时刻回滚后重跑射线判定命中。
    /// **仅服务器侧使用**。客户端不需要它 (客户端做正向预测, 不需要回滚自己)。
    /// </summary>
    public partial class LagCompensation : Node
    {
        // ---------------------------------------------------------------------------
        // 配置
        // ---------------------------------------------------------------------------

        /// <summary>历史记录时长 (秒)。默认 1.0 s。</summary>
        [Export] public double HistorySeconds { get; set; } = 1.0;

        /// <summary>记录频率 (Hz)。默认 64 —— 与任务书"1 秒 @64Hz"一致。</summary>
        [Export] public int RecordRateHz { get; set; } = 64;

        /// <summary>最大回滚时长 (秒)。默认 0.25 s = 250 ms, 防滥用上限。</summary>
        [Export] public double MaxRewindSeconds { get; set; } = 0.25;

        /// <summary>
        /// 时钟偏移平滑系数 (0..1)。越小越平滑但跟得越慢。默认 0.05 ⇒ 约 20 个样本收敛。
        /// </summary>
        [Export] public double ClockOffsetSmoothing { get; set; } = 0.05;

        /// <summary>单次偏移样本的合理上限 (秒)。超过视为垃圾数据, 丢弃。</summary>
        [Export] public double MaxPlausibleClockOffset { get; set; } = 5.0;

        /// <summary>单位胶囊半径 (米)。与 data/config_global.yaml 的 player.radius 对齐。</summary>
        [Export] public float UnitRadius { get; set; } = 0.36f;

        /// <summary>头部额外半径 (爆头判定用)。</summary>
        [Export] public float HeadRadius { get; set; } = 0.22f;

        /// <summary>眼高 (米) —— 射击原点通常从这里发出。</summary>
        [Export] public float EyeHeight { get; set; } = 1.60f;

        // ---------------------------------------------------------------------------
        // 状态
        // ---------------------------------------------------------------------------

        private readonly Dictionary<int, RewindHistory> _history = new();

        /// <summary>平滑后的 客户端时钟 → 服务器时钟 偏移 (秒)。</summary>
        public double ClockOffset { get; private set; }

        /// <summary>是否已经收到过至少一个偏移样本 (没收到时 ClientTimeToServerTime 是恒等映射)。</summary>
        public bool HasClockSample { get; private set; }

        /// <summary>最近一次记录的样本数 (调试用)。</summary>
        public int RecordedUnits => _history.Count;

        /// <summary>本 tick 是否有单位因历史不足被跳过。</summary>
        public int InsufficientHistoryCount { get; private set; }

        private double _recordAccum;
        private double _recordInterval => 1.0 / Math.Max(1, RecordRateHz);

        // ---------------------------------------------------------------------------
        // 时钟偏移估计
        // ---------------------------------------------------------------------------

        /// <summary>
        /// 灌入一个时钟偏移样本 (服务器时钟 - 客户端时钟, 秒)。
        /// 典型来源: 客户端发 Ping, 服务器收到后算 (serverReceiveTime - clientSendTime) - RTT/2。
        /// 内部做指数平滑, 所以调用方可以每包都灌, 不必自己攒平均。
        /// </summary>
        public void SubmitClockOffsetSample(double offsetSec)
        {
            if (double.IsNaN(offsetSec) || double.IsInfinity(offsetSec)) return;
            if (Math.Abs(offsetSec) > MaxPlausibleClockOffset)
            {
                // 明显是垃圾数据 (比如客户端时钟没同步)。丢弃而不是污染估计值。
                return;
            }

            if (!HasClockSample)
            {
                ClockOffset = offsetSec;
                HasClockSample = true;
                return;
            }

            double a = Math.Clamp(ClockOffsetSmoothing, 0.0, 1.0);
            ClockOffset += (offsetSec - ClockOffset) * a;
        }

        /// <summary>
        /// 把客户端时钟时刻映射到服务器时钟时刻。
        /// 没收到过样本时是恒等映射 (单机/回环模式下两边同钟, 这是正确行为)。
        /// </summary>
        public double ClientTimeToServerTime(double clientTime)
            => HasClockSample ? clientTime + ClockOffset : clientTime;

        /// <summary>把服务器时钟时刻映射回客户端时钟 (服务器回包时告诉客户端"你那次开火发生在你的几点")。</summary>
        public double ServerTimeToClientTime(double serverTime)
            => HasClockSample ? serverTime - ClockOffset : serverTime;

        // ---------------------------------------------------------------------------
        // 记录
        // ---------------------------------------------------------------------------

        /// <summary>
        /// 每 tick 调用, 记录一个单位当前位置。
        /// 由服务器主循环在每次权威模拟后对所有单位调一遍。
        /// </summary>
        public void RecordSample(UnitBody u)
        {
            if (u == null) return;
            RecordSampleAt(u.UnitId, u.GlobalPosition, u.MoveYawRad,
                u.HeadPosition.Y - u.GlobalPosition.Y, u.State,
                u.MaxHealth > 0 ? u.Health / u.MaxHealth : 0f, UnitRadius, CurrentServerTime);
        }

        /// <summary>显式记录 (不依赖 UnitBody, 便于服务器逻辑/机器人/测试直接灌)。</summary>
        public void RecordSampleAt(int unitId, Vector3 pos, float yaw, float pitch,
            UnitState state, float health01, float radius, double serverTime)
        {
            var h = GetOrCreate(unitId);
            // 时间倒流 (乱序/重复 tick) 的样本直接丢: 回滚域必须单调。
            if (h.Samples.Count > 0 && serverTime <= h.LastTime) return;

            h.Samples.Add(new RewindSample
            {
                Time = serverTime,
                X = pos.X, Y = pos.Y, Z = pos.Z,
                Yaw = yaw, Pitch = pitch,
                State = state, Health01 = health01, Radius = radius,
            });
            h.LastTime = serverTime;

            // 裁剪超出历史时长的旧样本。
            double cutoff = serverTime - HistorySeconds;
            while (h.Samples.Count > 2 && h.Samples[0].Time < cutoff)
                h.Samples.RemoveAt(0);

            // 硬上限: 防止 RecordRateHz 配大了导致内存增长。
            int maxSamples = (int)(HistorySeconds * RecordRateHz) + 8;
            while (h.Samples.Count > maxSamples)
                h.Samples.RemoveAt(0);
        }

        private RewindHistory GetOrCreate(int id)
        {
            if (_history.TryGetValue(id, out var h)) return h;
            var n = new RewindHistory();
            _history[id] = n;
            return n;
        }

        /// <summary>服务器当前时钟。宿主可以覆写 (比如用自己的固定步长计时)。</summary>
        public double CurrentServerTime { get; set; }

        /// <summary>清除某个单位的历史 (重生时必须调, 否则会回滚到出生前的位置)。</summary>
        public void ResetUnit(int unitId) => _history.Remove(unitId);

        /// <summary>清除全部历史 (换局/换图)。</summary>
        public void ResetAll() => _history.Clear();

        /// <summary>移除不再存在的单位。</summary>
        public void PruneMissing(IEnumerable<int> presentIds)
        {
            if (presentIds == null) return;
            var keep = new HashSet<int>(presentIds);
            var toRemove = new List<int>();
            foreach (var kv in _history)
                if (!keep.Contains(kv.Key)) toRemove.Add(kv.Key);
            foreach (var id in toRemove) _history.Remove(id);
        }

        // ---------------------------------------------------------------------------
        // 回滚 + 射线判定
        // ---------------------------------------------------------------------------

        /// <summary>
        /// 把服务器时刻映射到"该往回滚多久"。返回 [0, MaxRewindSeconds] 内的秒数。
        /// 超过上限会被夹住并置 <paramref name="clampApplied"/>。
        /// </summary>
        public double ResolveRewindAmount(double clientFireTime, out bool clampApplied, out double requestedSec)
        {
            double serverFireTime = ClientTimeToServerTime(clientFireTime);
            double now = CurrentServerTime;
            requestedSec = now - serverFireTime;
            if (requestedSec < 0)
            {
                // 客户端时钟超前于服务器 (时钟没同步/作弊嫌疑)。不回滚, 但要标记。
                clampApplied = true;
                return 0.0;
            }
            clampApplied = requestedSec > MaxRewindSeconds;
            return Math.Clamp(requestedSec, 0.0, MaxRewindSeconds);
        }

        /// <summary>
        /// **服务器端回滚命中判定的主入口。**
        /// 把所有 <paramref name="candidates"/> 回滚到 <paramref name="clientTime"/> 对应的状态,
        /// 从 <paramref name="origin"/> 沿 <paramref name="dir"/> 投一条射线, 返回最近命中。
        ///
        /// 这是**纯几何**判定: 它只处理"单位胶囊", 不处理墙体。
        /// 穿墙判定必须由调用方 (HitscanResolver / AntiCheatHooks) 用真实场景射线补上 ——
        /// 见 <see cref="RaycastAgainstHistoryWithWorld"/> 的说明。
        /// </summary>
        /// <param name="origin">射击原点 (世界坐标, 客户端眼位)。</param>
        /// <param name="dir">射击方向 (必须归一化; 内部会再归一化一次)。</param>
        /// <param name="range">最大射程 (米)。</param>
        /// <param name="clientTime">客户端认为的开火时刻 (客户端时钟域)。</param>
        /// <param name="hit">命中的单位 (未命中为 null)。</param>
        /// <param name="hitPoint">命中点 (世界坐标)。</param>
        /// <param name="candidates">候选单位列表。null = 用 <see cref="RegisteredUnits"/>。</param>
        public LagCompResult RaycastAgainstHistory(
            Vector3 origin, Vector3 dir, float range, double clientTime,
            out UnitBody? hit, out Vector3 hitPoint,
            IReadOnlyList<UnitBody>? candidates = null)
        {
            var result = RaycastFull(origin, dir, range, clientTime, candidates);
            hit = result.Unit;
            hitPoint = result.HitPoint;
            return result;
        }

        /// <summary>
        /// 与 <see cref="RaycastAgainstHistory"/> 相同, 但额外接受一个"世界遮挡回调"。
        /// 回调返回 true 表示该距离处被墙挡住 —— 由调用方用真实物理射线实现
        /// (本模块不依赖场景, 所以不能自己做 WorldRaycast)。
        /// 传 null 表示"无遮挡" (纯单位判定)。
        /// </summary>
        public LagCompResult RaycastAgainstHistoryWithWorld(
            Vector3 origin, Vector3 dir, float range, double clientTime,
            Func<float, bool>? blockedAtDistance,
            IReadOnlyList<UnitBody>? candidates = null)
        {
            var result = RaycastFull(origin, dir, range, clientTime, candidates);
            if (!result.Hit) return result;

            // 如果命中点比"被挡住的最近距离"更远, 说明这发穿墙了 —— 判为未命中。
            if (blockedAtDistance != null)
            {
                float wallDist = float.MaxValue;
                // 回调是"某距离是否被挡"的查询; 用二分找第一个被挡的距离。
                // 原型里调用方通常直接给一个精确值, 所以这里做一次简单线性扫描即可。
                for (int step = 1; step <= 16; step++)
                {
                    float d = range * step / 16f;
                    if (blockedAtDistance(d)) { wallDist = d; break; }
                }
                if (wallDist < float.MaxValue && wallDist < result.Distance)
                {
                    return new LagCompResult
                    {
                        Hit = false,
                        Unit = null,
                        HitPoint = origin + dir * wallDist,
                        Distance = wallDist,
                        Bone = HitBone.World,
                        RewoundMs = result.RewoundMs,
                        ClampApplied = result.ClampApplied,
                        InsufficientHistory = result.InsufficientHistory,
                    };
                }
            }
            return result;
        }

        /// <summary>内部实现: 回滚 + 胶囊射线。</summary>
        private LagCompResult RaycastFull(
            Vector3 origin, Vector3 dir, float range, double clientTime,
            IReadOnlyList<UnitBody>? candidates)
        {
            InsufficientHistoryCount = 0;

            double rewind = ResolveRewindAmount(clientTime, out bool clampApplied, out _);
            double targetTime = CurrentServerTime - rewind;
            float rewindMs = (float)(rewind * 1000.0);

            var d = dir;
            float len = d.Length();
            if (len < 1e-6f)
            {
                // 零向量方向: 无法判定。返回未命中而不是抛异常。
                return new LagCompResult { Hit = false, Unit = null, HitPoint = origin, Distance = 0f };
            }
            d /= len;
            float maxDist = Math.Max(0f, range);

            UnitBody? bestUnit = null;
            float bestDist = float.MaxValue;
            Vector3 bestPoint = origin;
            HitBone bestBone = HitBone.World;

            var list = candidates ?? RegisteredUnits;
            if (list == null) return new LagCompResult
            {
                Hit = false, Unit = null, HitPoint = origin, Distance = 0f,
                RewoundMs = rewindMs, ClampApplied = clampApplied,
            };

            for (int i = 0; i < list.Count; i++)
            {
                var u = list[i];
                if (u == null || u.UnitId < 0) continue;
                // 死人不该被命中 (也不该被回滚成"活着")。
                if (u.State == UnitState.Dead) continue;

                if (!_history.TryGetValue(u.UnitId, out var h) || h.Samples.Count == 0)
                {
                    // 没有历史: 退化成用当前状态判定, 并标记 (调用方可以据此拒绝或放行)。
                    InsufficientHistoryCount++;
                    TryHitUnit(u, origin, d, maxDist, ref bestUnit, ref bestDist, ref bestPoint, ref bestBone);
                    continue;
                }

                if (!TryFindSample(h, targetTime, out var s))
                {
                    // 回滚时刻比最旧样本还早: 历史不足。用当前状态兜底而不是直接判空
                    // (直接判空会让高延迟玩家永远打不中)。
                    InsufficientHistoryCount++;
                    TryHitUnit(u, origin, d, maxDist, ref bestUnit, ref bestDist, ref bestPoint, ref bestBone);
                    continue;
                }

                // 用回滚后的位置做判定。
                Vector3 basePos = new(s.X, s.Y, s.Z);
                float radius = s.Radius > 0f ? s.Radius : UnitRadius;

                // 身体胶囊。
                float bodyDist = float.MaxValue;
                Vector3 bodyPoint = origin;
                HitBone bodyBone = HitBone.Body;
                TryHitCapsule(basePos, radius, origin, d, maxDist,
                    ref bodyDist, ref bodyPoint, ref bodyBone);

                // 头部球 (爆头)。头部高度与 UnitBody.HeadPosition 的 +1.55 对齐。
                Vector3 headPos = basePos + Vector3.Up * 1.55f;
                float headDist = float.MaxValue;
                Vector3 headPoint = origin;
                if (SphereIntersect(origin, d, headPos, HeadRadius, maxDist, out float tHead))
                {
                    headDist = tHead;
                    headPoint = origin + d * tHead;
                }

                // 取两者中更近的作为该单位的命中结果。
                if (headDist < bodyDist)
                {
                    if (headDist < bestDist)
                    {
                        bestDist = headDist;
                        bestPoint = headPoint;
                        bestBone = HitBone.Head;
                        bestUnit = u;
                    }
                }
                else if (bodyDist < bestDist)
                {
                    bestDist = bodyDist;
                    bestPoint = bodyPoint;
                    bestBone = bodyBone;
                    bestUnit = u;
                }
            }

            bool hit = bestDist < float.MaxValue && bestDist <= maxDist;
            return new LagCompResult
            {
                Hit = hit,
                Unit = bestUnit,
                HitPoint = hit ? bestPoint : origin + d * maxDist,
                Distance = hit ? bestDist : maxDist,
                Bone = hit ? bestBone : HitBone.World,
                RewoundMs = rewindMs,
                ClampApplied = clampApplied,
                InsufficientHistory = InsufficientHistoryCount > 0,
            };
        }

        /// <summary>用 UnitBody 当前状态做一次命中测试 (历史不足时的兜底路径)。</summary>
        private void TryHitUnit(UnitBody u, Vector3 origin, Vector3 dir, float maxDist,
            ref UnitBody? bestUnit, ref float bestDist, ref Vector3 bestPoint, ref HitBone bestBone)
        {
            // 身体胶囊。
            float bodyDist = float.MaxValue;
            Vector3 bodyPoint = origin;
            HitBone bodyBone = HitBone.Body;
            TryHitCapsule(u.GlobalPosition, UnitRadius, origin, dir, maxDist,
                ref bodyDist, ref bodyPoint, ref bodyBone);

            // 头部球。
            float headDist = float.MaxValue;
            Vector3 headPoint = origin;
            if (SphereIntersect(origin, dir, u.HeadPosition, HeadRadius, maxDist, out float tHead))
            {
                headDist = tHead;
                headPoint = origin + dir * tHead;
            }

            if (headDist < bodyDist)
            {
                if (headDist < bestDist)
                {
                    bestDist = headDist;
                    bestPoint = headPoint;
                    bestBone = HitBone.Head;
                    bestUnit = u;
                }
            }
            else if (bodyDist < bestDist)
            {
                bestDist = bodyDist;
                bestPoint = bodyPoint;
                bestBone = bodyBone;
                bestUnit = u;
            }
        }

        /// <summary>
        /// 竖直胶囊 (圆柱 + 两端半球) 与射线的相交。命中则更新 bestDist/bestPoint/bestBone 并返回 true。
        /// 胶囊底面在 basePos, 高 1.75 m (config_global.yaml 的 stand_height), 半径 radius。
        /// 注意: 三个部分都要算完再取最近, 不能命中圆柱就 return —— 半球的 t 可能更小。
        /// </summary>
        private static bool TryHitCapsule(Vector3 basePos, float radius, Vector3 origin, Vector3 dir,
            float maxDist, ref float bestDist, ref Vector3 bestPoint, ref HitBone bestBone)
        {
            const float capsuleHeight = 1.75f;
            float r = Math.Max(0.01f, radius);
            bool any = false;

            // 1) 中段圆柱: 用步进近似 (精度 ~r/2)。原型里够用, 且避免复杂的解析解。
            float step = Math.Max(0.05f, r * 0.5f);
            for (float t = 0f; t <= maxDist; t += step)
            {
                Vector3 p = origin + dir * t;
                float along = Mathf.Clamp((p.Y - basePos.Y) / capsuleHeight, 0f, 1f);
                Vector3 axisPoint = basePos + Vector3.Up * (along * capsuleHeight);
                if ((p - axisPoint).LengthSquared() > r * r) continue;

                if (t < bestDist)
                {
                    bestDist = t;
                    bestPoint = origin + dir * t;
                    bestBone = along > 0.8f ? HitBone.Head : HitBone.Body;
                }
                any = true;
                break;   // 步进足够密, 命中圆柱即取第一个交点
            }

            // 2) 两端半球 (t 可能比圆柱交点更小, 所以必须独立算)
            Vector3 a = basePos + Vector3.Up * r;                        // 下半球心
            Vector3 b = basePos + Vector3.Up * (capsuleHeight - r);      // 上半球心

            if (SphereIntersect(origin, dir, a, r, maxDist, out float ta) && ta < bestDist)
            {
                bestDist = ta;
                bestPoint = origin + dir * ta;
                bestBone = HitBone.Limb;
                any = true;
            }
            if (SphereIntersect(origin, dir, b, r, maxDist, out float tb) && tb < bestDist)
            {
                bestDist = tb;
                bestPoint = origin + dir * tb;
                bestBone = HitBone.Head;
                any = true;
            }
            return any;
        }

        /// <summary>射线 vs 球。返回最近 t。</summary>
        private static bool SphereIntersect(Vector3 origin, Vector3 dir, Vector3 center, float radius,
            float maxDist, out float t)
        {
            t = float.MaxValue;
            Vector3 oc = origin - center;
            float b = Vector3.Dot(oc, dir);
            float c = Vector3.Dot(oc, oc) - radius * radius;
            float disc = b * b - c;
            if (disc < 0f) return false;
            float sq = Mathf.Sqrt(disc);
            float t0 = -b - sq;
            if (t0 < 0f) t0 = -b + sq;          // 原点在球内: 取远端
            if (t0 < 0f || t0 > maxDist) return false;
            t = t0;
            return true;
        }

        /// <summary>在历史里找最接近 <paramref name="targetTime"/> 的样本, 并在相邻两点间线性插值。</summary>
        private static bool TryFindSample(RewindHistory h, double targetTime, out RewindSample result)
        {
            result = default;
            var s = h.Samples;
            int n = s.Count;
            if (n == 0) return false;

            // 目标比最旧样本还早 → 历史不足。
            if (targetTime < s[0].Time) return false;
            // 目标比最新样本还新 (时钟偏移估计有误差) → 用最新样本。
            if (targetTime >= s[n - 1].Time)
            {
                result = s[n - 1];
                return true;
            }

            // 二分找区间。
            int lo = 0, hi = n - 1;
            while (lo + 1 < hi)
            {
                int mid = (lo + hi) >> 1;
                if (s[mid].Time <= targetTime) lo = mid; else hi = mid;
            }

            // List<T> 的下标器不产生引用, 这里直接取值拷贝 (结构体很小, 拷贝无成本)。
            RewindSample a = s[lo];
            RewindSample b = s[hi];
            double span = b.Time - a.Time;
            double f = span > 1e-9 ? (targetTime - a.Time) / span : 0.0;
            f = Math.Clamp(f, 0.0, 1.0);
            float ff = (float)f;

            result = new RewindSample
            {
                Time = targetTime,
                X = a.X + (b.X - a.X) * ff,
                Y = a.Y + (b.Y - a.Y) * ff,
                Z = a.Z + (b.Z - a.Z) * ff,
                Yaw = NetProtocol.LerpAngle(a.Yaw, b.Yaw, ff),
                Pitch = a.Pitch + (b.Pitch - a.Pitch) * ff,
                State = f < 0.5 ? a.State : b.State,
                Health01 = a.Health01 + (b.Health01 - a.Health01) * ff,
                Radius = a.Radius > 0f ? a.Radius : b.Radius,
            };
            return true;
        }

        // ---------------------------------------------------------------------------
        // 候选单位注册表
        // ---------------------------------------------------------------------------

        /// <summary>
        /// 默认候选单位表。宿主开局调一次 <see cref="SetRegisteredUnits"/> 注册全部单位,
        /// 之后 <see cref="RaycastAgainstHistory"/> 就不用每次传列表了。
        /// </summary>
        private List<UnitBody>? _registered;

        /// <summary>注册候选单位表。</summary>
        public void SetRegisteredUnits(IReadOnlyList<UnitBody>? units) => _registered = units as List<UnitBody>;

        /// <summary>当前候选单位表 (未注册为 null)。</summary>
        public IReadOnlyList<UnitBody>? RegisteredUnits => _registered;

        /// <summary>往候选表里加一个单位。</summary>
        public void AddRegisteredUnit(UnitBody u)
        {
            _registered ??= new List<UnitBody>();
            if (u != null && !_registered.Contains(u)) _registered.Add(u);
        }

        // ---------------------------------------------------------------------------
        // 每帧
        // ---------------------------------------------------------------------------

        /// <summary>
        /// 可选: 自动按 <see cref="RecordRateHz"/> 记录 <see cref="RegisteredUnits"/> 里所有单位。
        /// 如果宿主自己在权威 tick 里调 <see cref="RecordSample"/>, 把这个关掉 (避免重复记录)。
        /// </summary>
        [Export] public bool AutoRecord { get; set; } = false;

        public override void _Process(double delta)
        {
            if (!AutoRecord || _registered == null) return;
            _recordAccum += delta;
            if (_recordAccum < _recordInterval) return;
            _recordAccum = 0.0;
            CurrentServerTime += _recordInterval;
            for (int i = 0; i < _registered.Count; i++)
                RecordSample(_registered[i]);
        }
    }
}
