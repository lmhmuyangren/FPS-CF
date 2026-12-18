using Godot;
using IronFlow.Combat;
using IronFlow.Core;
using System;
using System.Collections.Generic;
using System.Reflection;

namespace IronFlow.AI
{
    /// <summary>
    /// 视线阻挡体积的最小契约。任务 A 的 <c>IronFlow.World.SmokeVolume</c> 只要实现它,
    /// 本模块就能读到 <c>BlocksSight</c>; 未实现时退化为反射读取 + 保守默认值 (视为挡住)。
    /// </summary>
    public interface IBotSightBlocker
    {
        /// <summary>true = 该体积会挡住视线 (烟雾弹)。</summary>
        bool BlocksSight { get; }
    }

    /// <summary>一次"听到"的事件。由 <see cref="BotPerception"/> 产出, BotBrain 据此进入 Alert。</summary>
    public struct SoundCue
    {
        /// <summary>声源世界坐标 (注意: 不是任何单位的真实位置)。</summary>
        public Vector3 WorldPos;
        /// <summary>声源所属队伍。</summary>
        public Team SourceTeam;
        /// <summary>情报来源位 (Footstep / Gunshot)。</summary>
        public IntelSource Source;
        /// <summary>0..1, 1 = 就在耳边。</summary>
        public float Loudness01;
        /// <summary>枪声归因到的单位 id; 归因失败为 -1。</summary>
        public int SourceUnitId;
        /// <summary>是否穿墙 (穿墙时雷达上只画方向, 不画精确点)。</summary>
        public bool ThroughWall;

        public bool IsValid => Source != IntelSource.None && Loudness01 > 0f;
    }

    /// <summary>
    /// 感知层 —— 视野锥 + 物理视线 (含烟雾) + 听觉 (含墙体衰减)。
    ///
    /// <para><b>反透视铁律 (本文件最核心的约定)</b>:</para>
    /// <list type="bullet">
    /// <item>
    /// <description>
    /// 敌人被"看到/听到"这件事, 唯一会写进 <see cref="UnitIntel"/> 的字段是
    /// <see cref="UnitIntel.Known"/> / <see cref="UnitIntel.PositionUncertainty"/> /
    /// <see cref="UnitIntel.LastSeenTime"/> / <see cref="UnitIntel.LastHeardTime"/>。
    /// 雷达与小地图**只**读这几个字段, 所以"机器人看见谁"就等于"小地图上出现红箭头"。
    /// </description>
    /// </item>
    /// <item>
    /// <description>
    /// 写入必须**只为观察方队伍**服务。因为本原型只有一份共享的 <see cref="RuntimeState"/>、
    /// 一份共享的 <see cref="UnitIntel"/>、一个本地玩家, 所以"消费方队伍" == 本地玩家队伍。
    /// 敌方 AI 的观察结果只进它自己的私有记忆 (<see cref="EnemyMemory"/>), 绝不写 UnitIntel;
    /// 否则等于给玩家开透视。这条由 <see cref="PublishIntel"/> 里的
    /// <c>ObserverTeam != ResolveConsumerTeam()</c> 硬门槛强制。
    /// </description>
    /// </item>
    /// <item>
    /// <description>
    /// 没有任何"全图已知"通道: 不读别的队伍的记忆, 不直接读 <see cref="UnitBody"/> 之外的位置信息。
    /// 声音情报写的是"声源位置的不确定度", 而不是敌人此刻的真实位置精度。
    /// </description>
    /// </item>
    /// </list>
    /// </summary>
    public sealed class BotPerception
    {
        // ------------------------------------------------------------------
        // 物理层约定 (见 project.godot 的 [layer_names])
        //   layer_1 = world, layer_2 = player, layer_3 = bot, layer_4 = hitbox
        // ------------------------------------------------------------------

        /// <summary>烟雾体积所在的节点组名。</summary>
        public const string SmokeGroup = "smoke_volumes";

        /// <summary>世界几何层 (project.godot: 3d_physics/layer_1="world")。</summary>
        public const uint LayerWorld = 1u << 0;      // 1

        /// <summary>玩家胶囊层 (layer_2="player")。</summary>
        public const uint LayerPlayer = 1u << 1;     // 2

        /// <summary>机器人胶囊层 (layer_3="bot")。</summary>
        public const uint LayerBot = 1u << 2;        // 4

        /// <summary>单位受击盒层 (layer_4="hitbox")。</summary>
        public const uint LayerHitbox = 1u << 3;     // 8

        /// <summary>
        /// 视线射线掩码 = 世界(1) + 受击盒(8)。
        /// 刻意**不含** player/bot 胶囊层: 否则观察者会打到自己或队友的胶囊上, 造成永远看不见人。
        /// </summary>
        public const uint SightRayMask = LayerWorld | LayerHitbox;

        /// <summary>所有会挡视线/挡子弹的实体层合计, 用于"穿墙听声"的粗判定。</summary>
        public const uint SoundRayMask = LayerWorld | LayerPlayer | LayerBot | LayerHitbox;

        /// <summary>枪声默认传播半径 (米)。ReportGunshot 不传 radius 时使用。</summary>
        public const float GunshotDefaultRadius = 34f;

        /// <summary>脚步默认传播半径 (米)。</summary>
        public const float FootstepDefaultRadius = 18f;

        // ------------------------------------------------------------------
        // 可调参数 —— 默认值对齐 data/config_global.yaml 的 bot: 段。
        // 宿主 (BotBrain / GameSession) 应从配置表覆写这些字段, 不要在这里改数字。
        // ------------------------------------------------------------------

        /// <summary>视野距离上限 (米) —— config: bot.sight_range。</summary>
        public float SightRange = 90f;

        /// <summary>水平视野锥全角 (度) —— config: bot.fov_deg。</summary>
        public float FovDeg = 130f;

        /// <summary>听觉距离上限 (米) —— config: bot.hear_range。</summary>
        public float HearRange = 34f;

        /// <summary>穿墙听声的有效距离倍率 (0.45 = 隔墙只能听到 45% 的距离)。</summary>
        public float WallAttenuation = 0.45f;

        /// <summary>枪声归因到具体单位的最大误差 (米)。</summary>
        public float AttributionRadius = 3.0f;

        /// <summary>情报不确定度: 视野 (米)。</summary>
        public float UncertaintySight = 1.2f;

        /// <summary>情报不确定度: 枪声 (米) —— 声音天然比视野模糊得多。</summary>
        public float UncertaintyGunshot = 9.0f;

        /// <summary>情报不确定度: 脚步 (米)。</summary>
        public float UncertaintyFootstep = 5.5f;

        /// <summary>声音去重窗口 (秒) —— 同一声源在窗口内只报一次。</summary>
        public float SoundDedupWindow = 0.30f;

        /// <summary>
        /// 情报消费方队伍。只有等于它的队伍的观察结果才会写进 <see cref="UnitIntel"/>。
        /// <see cref="Team.None"/> = 自动取本地玩家所在队伍 (<see cref="RuntimeState"/> 里
        /// <see cref="UnitIntel.IsLocal"/> 为 true 的那条)。
        /// </summary>
        public Team IntelConsumerTeam = Team.None;

        /// <summary>观察方所属队伍 —— intel 写入的硬门槛。由 BotBrain 从 Body.Team 同步。</summary>
        public Team ObserverTeam { get; set; } = Team.None;

        /// <summary>观察者自身 (射线排除自身碰撞体; 朝向与耳高取自它)。</summary>
        public UnitBody? Observer { get; set; }

        /// <summary>共享运行时状态 (雷达/大地图数据源)。</summary>
        public RuntimeState? State { get; set; }

        /// <summary>地图数据 (提供 SolidCells 粗栅格 + Boxes 几何, 是物理空间未就绪时的降级路径)。</summary>
        public MapData? Map { get; set; }

        /// <summary>可选: 注入的单位列表 (用于找可见敌人 / 声音归因)。为空则无法枚举节点。</summary>
        public IReadOnlyList<UnitBody>? PeerUnits { get; set; }

        /// <summary>听到事件回调 —— BotBrain 订阅它来进入 Alert。</summary>
        public event Action<SoundCue>? SoundHeard;

        /// <summary>本机器人私有的敌人短时记忆。**绝不写 UnitIntel**, 只用于它自己的决策。</summary>
        public readonly List<EnemyMemory> Memory = new();

        private readonly Dictionary<int, EnemyMemory> _memoryById = new();
        private readonly Dictionary<long, float> _recentSounds = new();
        private static readonly Dictionary<Type, PropertyInfo?> BlocksSightPropCache = new();
        private static readonly Dictionary<Type, PropertyInfo?> SightRadiusPropCache = new();
        private static readonly List<BotPerception> All = new();

        /// <summary>
        /// 降级视线判定被调用的累计次数。<b>0 才说明物理空间一直可用</b>。
        /// 由外部自检读取并打印 (ISSUES_LOG §AL3: 兜底路径必须有可见性)。
        /// </summary>
        public int DegradedLosCalls { get; private set; }

        /// <summary>已警告过的次数门槛, 避免降级态下每帧刷日志。</summary>
        private int _degradedWarnLevel;

        /// <summary>
        /// 自检期静音标志: 装配期 <c>WallHackProbe.SelfTestDegradedCounter</c> 会故意把
        /// Map 置空、调一次 <see cref="MapLosFallback"/> (用来证明计数器通路可用)。
        /// 那一下**不是真实降级** —— 不静音的话开局日志会打 9 条
        /// "[AI][降级] 物理视线不可用 ... Map=缺失", 看起来像真的全员降级,
        /// 而且把"第 1 次"这条门槛告警的额度用掉了 (真实降级时不再有第一次提醒)。
        /// 计数照常累加 (WallHackProbe 要靠它算自测基线)。
        /// </summary>
        public bool SuppressDegradedWarning { get; set; }

        // ------------------------------------------------------------------
        // 静态声音入口 —— 玩家/战斗模块直接调这里
        // ------------------------------------------------------------------

        /// <summary>
        /// 上报一次枪声。所有队伍里距离够近、且穿墙衰减后仍可闻的观察者都会收到。
        /// <para>情报发布: 只有"消费方队伍"的机器人会把这条声音写成 UnitIntel 的 Gunshot 位,
        /// 敌方机器人只更新自己的私有记忆。</para>
        /// </summary>
        /// <param name="worldPos">枪口世界坐标。</param>
        /// <param name="radius">传播半径 (米)。&lt;= 0 时用 <see cref="GunshotDefaultRadius"/>。</param>
        /// <param name="shooterTeam">开枪者队伍。</param>
        public static void ReportGunshot(Vector3 worldPos, float radius, Team shooterTeam)
        {
            Dispatch(worldPos, radius <= 0f ? GunshotDefaultRadius : radius, shooterTeam,
                IntelSource.Gunshot, UncertaintyFor(IntelSource.Gunshot), -1, -1f);
        }

        /// <summary>上报一次枪声, 并给出开枪者 id (归因更准, 雷达误差圈更贴)。</summary>
        public static void ReportGunshot(Vector3 worldPos, float radius, Team shooterTeam, int shooterUnitId)
        {
            Dispatch(worldPos, radius <= 0f ? GunshotDefaultRadius : radius, shooterTeam,
                IntelSource.Gunshot, UncertaintyFor(IntelSource.Gunshot), shooterUnitId, -1f);
        }

        /// <summary>
        /// 上报一次脚步。静步 (<c>silent = true</c>) 不产生任何情报 —— 这是"静步有意义"的唯一实现点。
        /// </summary>
        /// <param name="worldPos">脚点世界坐标。</param>
        /// <param name="shooterTeam">移动者队伍。</param>
        /// <param name="silent">true = 静步, 直接丢弃。</param>
        /// <param name="loudness01">可选响度 0..1 (由移动速度推出); 负数 = 按距离自动算。</param>
        public static void ReportFootstep(Vector3 worldPos, Team shooterTeam, bool silent = false,
            float loudness01 = -1f)
        {
            if (silent) return;   // 静步: 不产生情报
            Dispatch(worldPos, FootstepDefaultRadius, shooterTeam, IntelSource.Footstep,
                UncertaintyFor(IntelSource.Footstep), -1, loudness01);
        }

        /// <summary>上报一次脚步并指定移动者 id。</summary>
        public static void ReportFootstep(Vector3 worldPos, Team shooterTeam, int unitId, bool silent = false)
        {
            if (silent) return;
            Dispatch(worldPos, FootstepDefaultRadius, shooterTeam, IntelSource.Footstep,
                UncertaintyFor(IntelSource.Footstep), unitId, -1f);
        }

        /// <summary>
        /// 注册一张地图 / 运行时状态。宿主 (GameSession) 在切图时调用一次,
        /// 让所有已存在的 BotPerception 实例拿到地图。
        /// </summary>
        public static void BindContext(MapData? map, RuntimeState? state)
        {
            lock (All)
            {
                foreach (var p in All)
                {
                    p.Map = map;
                    p.State = state;
                }
            }
        }

        private static float UncertaintyFor(IntelSource s) => s switch
        {
            IntelSource.Sight => 1.2f,
            IntelSource.Footstep => 5.5f,
            IntelSource.Gunshot => 9.0f,
            _ => 6.0f,
        };

        private static void Dispatch(Vector3 pos, float radius, Team sourceTeam, IntelSource source,
            float uncertainty, int sourceUnitId, float loudnessOverride)
        {
            // 没有任何 BotPerception 实例 (还没生成机器人) 时什么都不做 —— 刻意不缓存,
            // 因为声音有时效性, 缓存下来会让出生后的机器人"听见"出生前的枪声。
            BotPerception[] snapshot;
            lock (All) snapshot = All.ToArray();
            foreach (var p in snapshot)
            {
                if (p != null && p.IsNodeValid())
                    p.HandleIncomingSound(pos, radius, sourceTeam, source, uncertainty,
                        sourceUnitId, loudnessOverride);
            }
        }

        /// <summary>静态 Dispatch 的实例入口。</summary>
        private void HandleIncomingSound(Vector3 pos, float radius, Team sourceTeam, IntelSource source,
            float uncertainty, int sourceUnitId, float loudnessOverride)
        {
            var obs = Observer;
            if (obs == null || !IsNodeValid(obs)) return;
            if (obs.State != UnitState.Alive) return;
            // 友队声音不产生敌情 (原型里同队不开共享报点)
            if (sourceTeam == Team.None || sourceTeam == ObserverTeam) return;

            // 源头单位 id 要一直带到穿墙判定: 射线必须排除发声者自己的身体。
            var cue = EvaluateHearing(pos, radius, sourceTeam, source, uncertainty, loudnessOverride,
                sourceUnitId);
            if (!cue.IsValid) return;

            // 去重: 同一枪 / 同一串脚步在窗口内只报一次 (武器模块可能重复上报)
            long key = SoundKey(pos, sourceTeam, source);
            float now = NowSeconds();
            if (_recentSounds.TryGetValue(key, out float last) && now - last < SoundDedupWindow) return;
            _recentSounds[key] = now;

            // 情报发布: 归因到单位才写 UnitIntel (雷达要以单位为中心画误差圈)。
            if (cue.SourceUnitId >= 0)
            {
                PublishIntelByUnit(cue.SourceUnitId, source, cue.WorldPos,
                    uncertainty, throughWall: cue.ThroughWall);
            }

            if (SoundHeard != null) SoundHeard(cue);
        }

        // ------------------------------------------------------------------
        // 构造 / 生命周期
        // ------------------------------------------------------------------

        public BotPerception(UnitBody? observer, RuntimeState? state, MapData? map)
        {
            Observer = observer;
            State = state;
            Map = map;
            if (observer != null) ObserverTeam = observer.Team;
            Register(this);
        }

        /// <summary>构造后补绑地图/状态 (宿主先建 AI 再载入地图的场合)。</summary>
        public void Bind(MapData? map, RuntimeState? state)
        {
            Map = map;
            State = state;
        }

        /// <summary>更新观察者引用 (宿主重建 UnitBody 时调用)。</summary>
        public void SetObserver(UnitBody? body)
        {
            Observer = body;
            if (body != null) ObserverTeam = body.Team;
        }

        /// <summary>释放: 从静态注册表移除并解绑事件。</summary>
        public void Dispose()
        {
            Unregister(this);
            SoundHeard = null;
            _memoryById.Clear();
            Memory.Clear();
            _recentSounds.Clear();
        }

        private static void Register(BotPerception p)
        {
            lock (All) All.Add(p);
        }

        private static void Unregister(BotPerception p)
        {
            lock (All) All.Remove(p);
        }

        private bool IsNodeValid() => Observer == null || IsNodeValid(Observer);

        private static bool IsNodeValid(Node? n)
        {
            try { return n != null && GodotObject.IsInstanceValid(n); }
            catch (Exception) { return false; }   // 已释放的 Godot 对象会抛 ObjectDisposedException
        }

        // ------------------------------------------------------------------
        // 情报发布 —— 反透视核心
        // ------------------------------------------------------------------

        /// <summary>
        /// 把一次感知写成 <see cref="UnitIntel"/>。**只为观察方队伍服务**:
        /// 只有 <c>ObserverTeam == 情报消费方队伍</c> 时才写, 否则直接返回 false。
        /// </summary>
        /// <param name="target">被感知到的敌人。</param>
        /// <param name="source">情报来源位标志。</param>
        /// <param name="observedPos">被观察到的位置 (声音用声源位置)。</param>
        /// <param name="extraUncertainty">额外不确定度 (米), 叠加在基础值上。</param>
        /// <returns>true = 确实写入了 UnitIntel。</returns>
        public bool PublishIntel(UnitBody? target, IntelSource source, Vector3 observedPos,
            float extraUncertainty = 0f)
        {
            // 硬门槛 1: 没有观察方 / 没有状态 / 目标无效 -> 不写
            if (target == null || State == null) return false;
            if (ObserverTeam == Team.None || target.Team == Team.None) return false;

            // 硬门槛 2: 同队不产生"敌情"标记 (同队图标由 UnitBody.SyncIntel 自己维护)
            if (target.Team == ObserverTeam) return false;

            // 硬门槛 3 (反透视核心): 观察方必须就是情报消费方。
            // 本原型只有一份共享 UnitIntel 和一个本地玩家, 敌方 AI 看见的东西
            // 一旦写进来就等于给玩家透视图, 所以这里必须硬性拒绝。
            if (ObserverTeam != ResolveConsumerTeam()) return false;

            // 硬门槛 4: 死人不再产生新情报
            if (target.State != UnitState.Alive) return false;

            return PublishIntelCore(target.UnitId, source, observedPos, extraUncertainty);
        }

        /// <summary>
        /// 按单位 id 发布 (声音归因路径)。队伍校验同样不可绕过。
        /// </summary>
        public bool PublishIntelByUnit(int unitId, IntelSource source, Vector3 observedPos,
            float extraUncertainty = 0f, bool throughWall = false)
        {
            var s = State;
            if (s == null) return false;
            if (ObserverTeam == Team.None) return false;
            if (!s.Units.TryGetValue(unitId, out var intel) || intel == null) return false;
            if (intel.Team == Team.None || intel.Team == ObserverTeam) return false;
            if (ObserverTeam != ResolveConsumerTeam()) return false;
            if (intel.State != UnitState.Alive) return false;

            float unc = BaseUncertainty(source) + extraUncertainty;
            if (throughWall) unc += 6f;   // 隔墙 heard: 只知道方向, 误差再放大
            return PublishIntelCore(unitId, source, observedPos, unc);
        }

        private bool PublishIntelCore(int unitId, IntelSource source, Vector3 observedPos,
            float extraUncertainty)
        {
            var s = State;
            if (s == null) return false;
            if (!s.Units.TryGetValue(unitId, out var intel) || intel == null) return false;

            float now = NowSeconds();

            // 每次成功感知都必须刷新对应时间戳。
            //
            // 旧代码只在 `isNew || (Known & source) == 0` 时刷新 —— 而 Known 全仓
            // 从不清零, 于是同一敌人第二次及以后的所有视野/枪声/脚步都不再更新时间戳:
            // 过期窗口 (Sight 6s / Sound 4s / Radio 10s) 一过, 情报就永远被判"过期"。
            // 不能这样写。Sight/RadioCall/BombBeep 刷 LastSeenTime,
            // Footstep/Gunshot/HitTaken 刷 LastHeardTime (按位判断, 允许组合来源位)。
            if ((source & (IntelSource.Sight | IntelSource.RadioCall | IntelSource.BombBeep)) != 0)
                intel.LastSeenTime = now;
            if ((source & (IntelSource.Footstep | IntelSource.Gunshot | IntelSource.HitTaken)) != 0)
                intel.LastHeardTime = now;
            intel.Known |= source;

            // 声音情报的不确定度显著大于视野 —— 雷达据此画误差圈,
            // 玩家不会把"听到"当成"看到"。
            intel.PositionUncertainty = BaseUncertainty(source) + System.MathF.Max(0f, extraUncertainty);

            // 刻意**不写** PosX/PosY/PosZ: 那三个字段由 UnitBody.SyncIntel 每帧维护,
            // 感知层越权写会让雷达上出现"位置=声源位置"的错误图标。
            // 也刻意不写 Name/Team/State —— 同样归 UnitBody 所有。
            intel.LastUpdateReal = now;
            return true;
        }

        /// <summary>解析"情报消费方队伍"。None = 本地玩家所在队伍。</summary>
        public Team ResolveConsumerTeam()
        {
            if (IntelConsumerTeam != Team.None) return IntelConsumerTeam;
            var s = State;
            if (s != null && s.Local != null) return s.Local.Team;
            return ObserverTeam;
        }

        private static float BaseUncertainty(IntelSource source) => source switch
        {
            IntelSource.Sight => 1.2f,
            IntelSource.Footstep => 5.5f,
            IntelSource.Gunshot => 9.0f,
            _ => 6.0f,
        };

        // ------------------------------------------------------------------
        // 视野
        // ------------------------------------------------------------------

        /// <summary>
        /// 完整可见性判定: 距离 + 水平视野锥 + 物理视线 (含烟雾)。
        /// 命中时顺带发布 Sight 情报 (仅消费方队伍会真正落地)。
        /// </summary>
        public bool CanSee(UnitBody? target)
        {
            var obs = Observer;
            if (target == null || obs == null || target == obs) return false;
            if (!IsNodeValid(obs) || !IsNodeValid(target)) return false;
            if (target.State != UnitState.Alive) return false;
            if (target.Team == Team.None || target.Team == ObserverTeam) return false;

            Vector3 eye = EyeHeightOf(obs);
            Vector3 head = target.HeadPosition;
            Vector3 to = head - eye;
            float dist = to.Length();
            if (dist < 1e-4f) return false;
            if (dist > SightRange) return false;

            // 视野锥: 贴脸 (2.2m 内) 跳过锥角判定 —— 否则转身瞬间会被旧朝向骗过去。
            if (dist > 2.2f)
            {
                Vector3 dir = to / dist;
                if (dir.Dot(ForwardOf(obs)) < MathF.Cos(Mathf.DegToRad(FovDeg) * 0.5f))
                    return false;
            }

            if (!HasLineOfSight(eye, head, target)) return false;

            // 只有消费方队伍的观察才落地成 UnitIntel —— 见本文件头部的反透视铁律。
            PublishIntel(target, IntelSource.Sight, head);

            // 无论是否可发布, 都要更新自己的私有记忆, 否则敌方机器人会瞎。
            TouchMemory(target.UnitId, target.Team, head, IntelSource.Sight, UncertaintySight);

            return true;
        }

        /// <summary>
        /// 纯几何视线判定 (不含锥角)。返回 true = 通视。
        /// </summary>
        /// <param name="from">观察者眼部世界坐标。</param>
        /// <param name="to">目标点世界坐标 (通常是目标头部)。</param>
        /// <param name="ignoreTarget">目标单位 (其碰撞体从射线中排除)。</param>
        public bool HasLineOfSight(Vector3 from, Vector3 to, UnitBody? ignoreTarget = null)
        {
            var obs = Observer;
            if (obs == null) return false;

            // 先走物理射线 (最准确)。物理空间未就绪时降级到地图几何。
            if (TryPhysicsLos(from, to, ignoreTarget, out bool blocked))
                return !blocked;

            return MapLosFallback(from, to);
        }

        /// <summary>
        /// 物理视线射线: 世界层 + 受击盒层, 排除自身与目标碰撞体, 再手工检查烟雾体积。
        /// </summary>
        /// <returns>
        /// true = 查询成功 (结果写入 <paramref name="blocked"/>);
        /// false = 物理空间未就绪, 调用方应降级到 <see cref="MapLosFallback"/>。
        /// </returns>
        public bool TryPhysicsLos(Vector3 from, Vector3 to, UnitBody? ignoreTarget, out bool blocked)
        {
            blocked = true;
            var obs = Observer;
            if (obs == null) return false;

            var space = obs.GetWorld3D()?.DirectSpaceState;
            var tree = obs.GetTree();
            if (space == null || tree == null) return false;

            // 排除自身, 否则射线起点在胶囊内会被自己挡住
            var exclude = new Godot.Collections.Array<Rid>();
            var selfRid = ColliderRidOf(obs);
            if (selfRid.IsValid) exclude.Add(selfRid);
            if (ignoreTarget != null && ignoreTarget != obs)
            {
                var targetRid = ColliderRidOf(ignoreTarget);
                if (targetRid.IsValid) exclude.Add(targetRid);
            }

            var q = PhysicsRayQueryParameters3D.Create(from, to, SightRayMask, exclude);
            q.CollideWithBodies = true;
            q.CollideWithAreas = false;   // 烟雾单独按组查询, 不走这条射线
            q.HitFromInside = false;
            q.HitBackFaces = true;

            Godot.Collections.Dictionary hit = space.IntersectRay(q);
            if (hit == null || hit.Count == 0)
            {
                // 实体几何没挡 -> 再看烟雾
                blocked = SmokeBlocksSegment(from, to, tree);
                return true;
            }

            blocked = true;   // 打到了墙/掩体
            return true;
        }

        /// <summary>
        /// 烟雾判定: 查询 <c>"smoke_volumes"</c> 组里的节点, 对每个体积做
        /// "线段 vs 外接球" 粗测, 再用其 <c>BlocksSight</c> 标志决定。
        /// </summary>
        /// <returns>true = 烟雾挡住了这段射线。</returns>
        public bool SmokeBlocksSegment(Vector3 from, Vector3 to, SceneTree? treeOverride = null)
        {
            var tree = treeOverride ?? Observer?.GetTree();
            if (tree == null) return false;

            var nodes = tree.GetNodesInGroup(SmokeGroup);
            if (nodes == null || nodes.Count == 0) return false;

            Vector3 seg = to - from;
            float len = seg.Length();
            if (len < 1e-4f) return false;
            Vector3 dir = seg / len;

            for (int i = 0; i < nodes.Count; i++)
            {
                if (nodes[i] is not Node3D n3 || !IsNodeValid(n3)) continue;
                if (!ReadBlocksSight(n3)) continue;

                // 用节点真实半径, 不要用 AABB 外接球 ——
                // SmokeVolume 是半径 1 的球按 Scale 缩放, 旧代码用 Size=(2s,2s,2s) 的
                // AABB 取 Size.Length()*0.5 = √3·s, 把半径放大了 1.732 倍
                // (4.2m 的烟被当成 7.28m, 烟外 3m 的人也看不见)。
                // SmokeVolume 暴露 CurrentRadius (含膨胀过程的实时半径), 反射读取;
                // 拿不到该属性的未知遮挡物退化为按缩放最大轴取球半径。
                Vector3 center = n3.GlobalPosition;
                float realRadius;
                if (!TryReadSightRadius(n3, out realRadius))
                {
                    Vector3 smokeScale = n3.Scale.Abs();
                    realRadius = System.MathF.Max(smokeScale.X,
                        System.MathF.Max(smokeScale.Y, smokeScale.Z));
                }
                float radius = System.MathF.Max(0.5f, realRadius);

                // 线段参数化 [0, len] 上求最近点距离
                Vector3 oc = center - from;
                float t = System.Math.Clamp(oc.Dot(dir), 0f, len);
                Vector3 closest = from + dir * t;
                if (closest.DistanceTo(center) <= radius)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// 判断一个体积节点是否真的挡视线。
        /// 优先走 <see cref="IBotSightBlocker"/>, 否则反射读 <c>BlocksSight</c> 属性,
        /// 都拿不到就**保守地**当作挡住 (宁可让机器人看不见, 也不要隔烟对枪)。
        /// </summary>
        private static bool ReadBlocksSight(Node? n)
        {
            if (n == null) return true;
            if (!IsNodeValid(n)) return true;
            if (n is IBotSightBlocker b) return b.BlocksSight;

            Type t = n.GetType();
            if (!BlocksSightPropCache.TryGetValue(t, out PropertyInfo? pi))
            {
                // 任务 A 的 SmokeVolume 若没实现接口, 这里按名字读属性。
                // 缓存 PropertyInfo 避免每次查询都反射。
                pi = t.GetProperty("BlocksSight", BindingFlags.Public | BindingFlags.Instance);
                BlocksSightPropCache[t] = pi;
                if (pi == null)
                {
                    GD.PushWarning($"[BotPerception] 类型 {t.Name} 既没实现 IBotSightBlocker 也没有 BlocksSight 属性; 保守视为挡视线。");
                    return true;
                }
            }
            return pi!.GetValue(n) as bool? ?? true;
        }

        /// <summary>
        /// 读遮挡体积的"当前真实半径"(米)。<c>SmokeVolume</c> 暴露 <c>CurrentRadius</c>,
        /// 这里用反射读取 (避免 AI 模块编译期依赖 World 模块); 返回 false = 该类型没有
        /// 可用半径属性, 调用方按节点缩放退化。
        /// </summary>
        private static bool TryReadSightRadius(Node3D n3, out float radius)
        {
            Type t = n3.GetType();
            if (!SightRadiusPropCache.TryGetValue(t, out PropertyInfo? pi))
            {
                pi = t.GetProperty("CurrentRadius", BindingFlags.Public | BindingFlags.Instance);
                if (pi != null && pi.PropertyType != typeof(float)) pi = null;
                SightRadiusPropCache[t] = pi;
            }
            if (pi == null) { radius = 0f; return false; }
            if (pi.GetValue(n3) is float f && f > 0f) { radius = f; return true; }
            radius = 0f;
            return false;   // 0 = 还没开始膨胀 (第一帧之前) → 走缩放退化
        }

        /// <summary>
        /// 降级视线判定: 用 <see cref="MapData.Boxes"/> 做高度感知的盒体遮挡。
        /// 物理空间不可用 (场景还没进树) 时走这条。
        ///
        /// <para><b>两条降级路径都必须有可见性</b> (ISSUES_LOG §AL3) ——
        /// "静默降级"比"直接报错"危险: 报错你会去修, 降级你会以为一切正常。
        /// 这里统计降级次数, 并在**跨过数量门槛时**打一次日志
        /// (不是每次调用都打 —— 降级态下每帧都在调, 会刷屏)。</para>
        ///
        /// <para><b>烟雾在降级态下不判定</b> (物理路径会查 <c>smoke_volumes</c> 组,
        /// 这条不会)。所以降级期间机器人**能隔着烟雾看见人**。这是已知降级,
        /// 由 <see cref="DegradedLosCalls"/> 计数暴露, 不假装它和物理路径等价。</para>
        /// </summary>
        public bool MapLosFallback(Vector3 from, Vector3 to)
        {
            DegradedLosCalls++;
            MaybeWarnDegraded();

            var map = Map;
            // 没有任何几何信息 = **无法判定**。返回 true 等于"看得穿一切",
            // 是最不保守的取值; 原先注释写"保守判为不通视"但代码返回的恰恰相反。
            // 改成 false (不通视): 机器人会停在原地等物理空间就绪, 而不是隔着墙开枪。
            if (map == null) return false;

            Vector2 a = MapData.WorldToTopDown(from);
            Vector2 b = MapData.WorldToTopDown(to);
            Vector2 seg = b - a;
            float len = seg.Length();
            if (len < 1e-4f) return true;
            Vector2 dir = seg / len;

            float yMin = System.MathF.Min(from.Y, to.Y);
            float yMax = System.MathF.Max(from.Y, to.Y);

            foreach (var box in map.Boxes)
            {
                if (!box.BlocksSight) continue;
                if (box.Top <= yMin || box.Bottom >= yMax)
                    continue;   // 高度区间与射线无交 (例如从低台上往下看)
                if (SegmentIntersectsRect(a, dir, len, box.Rect))
                    return false;
            }

            // 栅格粗筛兜底: 沿射线每半米取一次样
            int steps = System.Math.Max(2, (int)(len / 0.5f));
            for (int i = 1; i < steps; i++)
            {
                float t = i / (float)steps;
                Vector2 p = a + dir * (len * t);
                if (map.SolidAtTopDown(p.X, p.Y)) return false;
            }
            return true;
        }

        /// <summary>
        /// 降级态的可见性告警: 在 1 / 50 / 500 / 5000 次时各打一条, 之后静音。
        ///
        /// <para>为什么是"跨门槛打一次"而不是每次调用都打: 物理空间一旦没就绪,
        /// 每个机器人每帧都会走降级, 10 个单位 × 60 帧 = 每秒 600 条, 直接淹没日志。
        /// 但门槛告警又保证了"发生了降级"这件事**一定会被看见**一次。</para>
        /// </summary>
        private void MaybeWarnDegraded()
        {
            // 自检注入的"假降级"只计数、不告警 —— 也不能吃掉"第 1 次"的告警额度。
            if (SuppressDegradedWarning) return;

            int n = DegradedLosCalls;
            int level = n >= 5000 ? 4 : n >= 500 ? 3 : n >= 50 ? 2 : n >= 1 ? 1 : 0;
            if (level <= _degradedWarnLevel) return;
            _degradedWarnLevel = level;

            bool noMap = Map == null;
            GD.PrintErr(
                $"[AI][降级] 物理视线不可用, 第 {n} 次改用地图几何判定 " +
                $"(Map={(noMap ? "缺失 —— 一律判为不通视" : "有")} " +
                $"烟雾不参与判定 => 降级期间机器人能隔烟看见人)");
        }

        /// <summary>二维线段 vs 轴对齐矩形 (slab 法)。</summary>
        private static bool SegmentIntersectsRect(Vector2 origin, Vector2 dir, float maxLen, Rect2 rect)
        {
            float tMin = 0f, tMax = maxLen;
            for (int axis = 0; axis < 2; axis++)
            {
                float o = axis == 0 ? origin.X : origin.Y;
                float d = axis == 0 ? dir.X : dir.Y;
                float lo = axis == 0 ? rect.Position.X : rect.Position.Y;
                float hi = lo + (axis == 0 ? rect.Size.X : rect.Size.Y);

                if (System.MathF.Abs(d) < 1e-6f)
                {
                    if (o < lo || o > hi) return false;   // 与该 slab 平行且在外部
                    continue;
                }
                float inv = 1f / d;
                float t1 = (lo - o) * inv;
                float t2 = (hi - o) * inv;
                if (t1 > t2) { float tmp = t1; t1 = t2; t2 = tmp; }
                tMin = System.MathF.Max(tMin, t1);
                tMax = System.MathF.Min(tMax, t2);
                if (tMin > tMax) return false;
            }
            return true;
        }

        // ------------------------------------------------------------------
        // 听觉
        // ------------------------------------------------------------------

        /// <summary>
        /// 听觉评估: 距离 + 穿墙衰减 + 归因。不发布情报 (由 <see cref="HandleIncomingSound"/> 做)。
        /// </summary>
        /// <param name="sourceUnitId">发声单位 id (-1 = 未知); 用于把发声者自身从穿墙射线里排除。</param>
        public SoundCue EvaluateHearing(Vector3 worldPos, float radius, Team sourceTeam,
            IntelSource source, float uncertainty, float loudnessOverride = -1f,
            int sourceUnitId = -1)
        {
            var obs = Observer;
            var cue = default(SoundCue);
            if (obs == null || !IsNodeValid(obs)) return cue;
            if (obs.State != UnitState.Alive) return cue;
            if (sourceTeam == Team.None || sourceTeam == ObserverTeam) return cue;

            Vector3 listener = obs.GlobalPosition;
            float dist = worldPos.DistanceTo(listener);
            if (dist < 1e-3f) return cue;

            // 发声者优先用调用方给的 id; 没给就按位置归因 (3m 内最近的同队单位)。
            int attributedId = sourceUnitId >= 0 ? sourceUnitId : AttributeToUnit(worldPos, sourceTeam);

            // 墙外听墙内: 有效距离按衰减系数缩水
            bool throughWall = IsSegmentWalled(listener, worldPos, attributedId, sourceTeam);
            float reach = System.MathF.Min(radius, HearRange);
            if (throughWall) reach *= WallAttenuation;
            if (dist > reach) return cue;

            cue.WorldPos = worldPos;
            cue.SourceTeam = sourceTeam;
            cue.Source = source;
            cue.ThroughWall = throughWall;
            cue.Loudness01 = loudnessOverride >= 0f
                ? System.Math.Clamp(loudnessOverride, 0.05f, 1f)
                : System.Math.Clamp(1f - dist / System.MathF.Max(0.001f, reach), 0.05f, 1f);
            cue.SourceUnitId = attributedId;
            return cue;
        }

        /// <summary>
        /// 把声音归因到具体单位 (雷达误差圈要贴着某个单位画)。找不到返回 -1。
        /// </summary>
        private int AttributeToUnit(Vector3 worldPos, Team sourceTeam)
        {
            var obs = Observer;
            if (obs == null) return -1;

            float best = AttributionRadius;
            int bestId = -1;
            foreach (UnitBody u in EnumerateUnits())
            {
                if (u == null || !IsNodeValid(u)) continue;
                if (u.UnitId == obs.UnitId) continue;
                if (u.Team != sourceTeam || u.State != UnitState.Alive) continue;
                float d = u.GlobalPosition.DistanceTo(worldPos);
                if (d > best) continue;
                best = d;
                bestId = u.UnitId;
            }
            return bestId;
        }

        /// <summary>
        /// 穿墙判定 (听觉用): 世界层 + 单位胶囊层射线。命中实体几何 = 穿墙。
        ///
        /// <para><b>必须排除发声者自身</b>: 枪口 (y=1.60) 在发声者 1.75m 胶囊内部,
        /// 脚步点在脚底 (y≈0) —— 不排除时射线会先命中射手/移动者自己的胶囊,
        /// 空地开枪也恒判穿墙, 有效听距被 0.45 衰减砍到 34×0.45=15.3m。</para>
        /// </summary>
        /// <param name="sourceUnitId">发声单位 id (-1 = 未知; 未知时按位置归因)。</param>
        /// <param name="sourceTeam">发声者队伍 (归因时用; None = 不归因)。</param>
        public bool IsSegmentWalled(Vector3 from, Vector3 to, int sourceUnitId = -1,
            Team sourceTeam = Team.None)
        {
            var obs = Observer;
            if (obs == null) return false;
            var space = obs.GetWorld3D()?.DirectSpaceState;
            if (space == null)
            {
                // 降级: 用地图盒体判定
                return !MapLosFallback(from, to);
            }

            var exclude = new Godot.Collections.Array<Rid>();
            var selfRid = ColliderRidOf(obs);
            if (selfRid.IsValid) exclude.Add(selfRid);

            // 发声者自身也排除。优先用调用方给的 id, 没有就按位置归因 ——
            // 否则旧的重载 (不带 id 的 ReportGunshot / ReportFootstep) 依然会自挡。
            UnitBody? source = sourceUnitId >= 0 ? FindPeerUnit(sourceUnitId) : null;
            if (source == null)
            {
                // 调用方没给 id: 按位置归因 (3m 内最近单位)。有 sourceTeam 就只认同队,
                // 没有 (旧的 2 参数签名) 就认最近的存活单位 —— 否则老调用仍会自挡。
                int attributed = sourceTeam != Team.None
                    ? AttributeToUnit(to, sourceTeam)
                    : AttributeNearestUnit(to);
                if (attributed >= 0) source = FindPeerUnit(attributed);
            }
            if (source != null && source != obs)
            {
                var sourceRid = ColliderRidOf(source);
                if (sourceRid.IsValid && !exclude.Contains(sourceRid)) exclude.Add(sourceRid);
            }

            var q = PhysicsRayQueryParameters3D.Create(from, to, SoundRayMask, exclude);
            q.CollideWithBodies = true;
            q.CollideWithAreas = false;
            q.HitFromInside = false;
            q.HitBackFaces = true;

            Godot.Collections.Dictionary hit = space.IntersectRay(q);
            return hit != null && hit.Count > 0;
        }

        /// <summary>按 UnitId 找可观察单位 (先用宿主注入的 PeerUnits; 没有则查 "units" 组)。</summary>
        private UnitBody? FindPeerUnit(int unitId)
        {
            if (unitId < 0) return null;
            foreach (UnitBody u in EnumerateUnits())
            {
                if (u == null || !IsNodeValid(u)) continue;
                if (u.UnitId == unitId) return u;
            }
            var obs = Observer;
            if (obs == null || !IsNodeValid(obs)) return null;
            var tree = obs.GetTree();
            if (tree == null) return null;
            foreach (Node n in tree.GetNodesInGroup("units"))
            {
                if (n is UnitBody ub && IsNodeValid(ub) && ub.UnitId == unitId) return ub;
            }
            return null;
        }

        /// <summary>按位置找 3m 内最近的存活单位 (不限队伍); 找不到返回 -1。</summary>
        private int AttributeNearestUnit(Vector3 worldPos)
        {
            var obs = Observer;
            if (obs == null) return -1;
            float best = AttributionRadius;
            int bestId = -1;
            foreach (UnitBody u in EnumerateUnits())
            {
                if (u == null || !IsNodeValid(u)) continue;
                if (u.UnitId == obs.UnitId) continue;
                if (u.State != UnitState.Alive) continue;
                float d = u.GlobalPosition.DistanceTo(worldPos);
                if (d > best) continue;
                best = d;
                bestId = u.UnitId;
            }
            return bestId;
        }

        /// <summary>
        /// 声音去重键。把世界坐标量化到 0.5m 再哈希, 让"同一枪的两次上报"落到同一个键上。
        /// </summary>
        private long SoundKey(Vector3 pos, Team team, IntelSource source)
        {
            int qx = (int)MathF.Round(pos.X * 2f);
            int qy = (int)MathF.Round(pos.Y * 2f);
            int qz = (int)MathF.Round(pos.Z * 2f);
            long h = 1469598103934665603L;
            h = (h ^ qx) * 1099511628211L;
            h = (h ^ qy) * 1099511628211L;
            h = (h ^ qz) * 1099511628211L;
            h = (h ^ (int)team) * 1099511628211L;
            h = (h ^ (int)source) * 1099511628211L;
            return h;
        }

        /// <summary>true = 这个声音在去重窗口内已经报过。</summary>
        public bool IsDuplicateSound(Vector3 pos, Team team, IntelSource source)
        {
            long key = SoundKey(pos, team, source);
            if (!_recentSounds.TryGetValue(key, out float last)) return false;
            return NowSeconds() - last < SoundDedupWindow;
        }

        /// <summary>清理过期的去重条目 (由 BotBrain 在 tick 里顺带调用)。</summary>
        public void PruneSoundCache()
        {
            float now = NowSeconds();
            List<long>? dead = null;
            foreach (var kv in _recentSounds)
                if (now - kv.Value > SoundDedupWindow * 4f) (dead ??= new List<long>()).Add(kv.Key);
            if (dead == null) return;
            foreach (var k in dead) _recentSounds.Remove(k);
        }

        // ------------------------------------------------------------------
        // 遍历 / 记忆
        // ------------------------------------------------------------------

        /// <summary>枚举可观察的单位: 只使用宿主注入的 PeerUnits (State.Units 里只有情报, 没有节点)。</summary>
        private IEnumerable<UnitBody> EnumerateUnits()
        {
            var peers = PeerUnits;
            if (peers == null) yield break;
            foreach (var u in peers)
                if (u != null) yield return u;
        }

        /// <summary>
        /// 取得/更新一个敌人的私有记忆条目。
        /// </summary>
        public EnemyMemory TouchMemory(int unitId, Team team, Vector3 pos, IntelSource source,
            float uncertainty)
        {
            if (!_memoryById.TryGetValue(unitId, out var m))
            {
                m = new EnemyMemory { UnitId = unitId, Team = team };
                _memoryById[unitId] = m;
                Memory.Add(m);
            }
            m.Team = team;
            m.LastPos = pos;
            float now = NowSeconds();
            m.LastSeen = now;
            m.LastSource = source;
            m.Uncertainty = uncertainty;
            if ((m.Known & source) == 0) m.FirstSeen = now;
            m.Known |= source;
            return m;
        }

        /// <summary>按 id 取私有记忆。</summary>
        public EnemyMemory? GetMemory(int unitId)
            => _memoryById.TryGetValue(unitId, out var m) ? m : null;

        /// <summary>清掉过期记忆 (超过 <paramref name="maxAgeSec"/> 没再被感知)。</summary>
        public void PruneMemory(float maxAgeSec)
        {
            float now = NowSeconds();
            for (int i = Memory.Count - 1; i >= 0; i--)
            {
                if (now - Memory[i].LastSeen <= maxAgeSec) continue;
                _memoryById.Remove(Memory[i].UnitId);
                Memory.RemoveAt(i);
            }
        }

        /// <summary>
        /// 扫一遍所有已知敌人, 返回当前真正看得见的最近一个 (没有则 null)。
        /// 用于 BotBrain 在 Alert 状态下"转头找人"。
        /// </summary>
        public UnitBody? NearestVisibleEnemy()
        {
            var obs = Observer;
            if (obs == null) return null;
            float best = float.MaxValue;
            UnitBody? bestBody = null;
            foreach (var u in EnumerateUnits())
            {
                if (u == null || !IsNodeValid(u)) continue;
                float d = u.GlobalPosition.DistanceTo(obs.GlobalPosition);
                if (d >= best) continue;
                if (!CanSee(u)) continue;
                best = d;
                bestBody = u;
            }
            return bestBody;
        }

        // ------------------------------------------------------------------
        // 小工具
        // ------------------------------------------------------------------

        /// <summary>观察者眼部高度 (config: player.eye_height = 1.60)。单位原点即脚底。</summary>
        public static Vector3 EyeHeightOf(UnitBody b)
            => b.GlobalPosition + Vector3.Up * 1.60f;

        /// <summary>
        /// 单位朝向 (Yaw, 0 = 世界 +X) 对应的单位前向量。
        /// Godot 右手系 Y-up: forward = (cos yaw, 0, -sin yaw)。
        /// </summary>
        public static Vector3 ForwardOf(UnitBody b) => ForwardFromYaw(b.GlobalRotation.Y);

        /// <summary>由朝向角构造前向量 (不依赖节点)。</summary>
        public static Vector3 ForwardFromYaw(float yawRad)
            => new(MathF.Cos(yawRad), 0f, -MathF.Sin(yawRad));

        /// <summary>取一个碰撞体的 Rid (用于射线排除)。</summary>
        public static Rid ColliderRidOf(Node? n)
        {
            if (n is CollisionObject3D co && IsNodeValid(co)) return co.GetRid();
            return default;
        }

        /// <summary>游戏内秒数 (统一时基)。</summary>
        public static float NowSeconds() => (float)Time.GetTicksMsec() / 1000f;
    }

    /// <summary>
    /// 机器人对单个敌人的**私有**短时记忆。
    /// <para>刻意不写任何 <see cref="UnitIntel"/> 字段 —— 这份数据只服务于该机器人自己的决策,
    /// 不会出现在雷达上 (雷达只认 UnitIntel.Known)。</para>
    /// </summary>
    public sealed class EnemyMemory
    {
        public int UnitId;
        public Team Team;
        public Vector3 LastPos;
        public float LastSeen = -1f;
        public float FirstSeen = -1f;
        public IntelSource LastSource = IntelSource.None;
        public IntelSource Known = IntelSource.None;

        /// <summary>该记忆的位置不确定度 (米)。</summary>
        public float Uncertainty;

        /// <summary>最近一次知道的朝向 (Yaw, 0 = +X)。</summary>
        public float LastYaw;

        public float Age => BotPerception.NowSeconds() - LastSeen;
        public bool IsFresh(float maxAgeSec) => LastSeen >= 0f && Age <= maxAgeSec;
    }
}
