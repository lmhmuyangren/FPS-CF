using Godot;
using IronFlow.Combat;
using IronFlow.Core;
using System;
using System.Collections.Generic;

namespace IronFlow.AI
{
    /// <summary>导航图上的一条边 (含高度差与坡度惩罚)。</summary>
    public readonly struct NavEdge
    {
        /// <summary>目标节点在 <see cref="BotNavigator.Nodes"/> 中的下标。</summary>
        public readonly int ToIndex;
        /// <summary>通行代价 (米 + 坡度惩罚)。</summary>
        public readonly float Cost;

        public NavEdge(int toIndex, float cost)
        {
            ToIndex = toIndex;
            Cost = cost;
        }
    }

    /// <summary>
    /// 由 <see cref="MapData.NavNodes"/> 构建的 waypoint 图 + A* 寻路 + 局部避让。
    ///
    /// <para>建图策略: 初始化时对每一对节点做"直连可行性"检查 ——
    /// 先用 <see cref="MapData.SolidAtTopDown"/> 在俯视平面上按固定步长采样 (便宜),
    /// 再对通过采样的候选边做一次世界几何射线 (准确, 但只在采样通过后才花这个钱)。
    /// 结果缓存在 <see cref="_adjacency"/> 里, 每张地图只建一次。</para>
    ///
    /// <para>坐标系: <see cref="MapData"/> 用俯视 (x, y); 世界用 Godot (x, y, -z)。
    /// 本类内部一律用**俯视 Vector2** 做寻路, 只在 <see cref="ToWorld"/> 时转换。</para>
    /// </summary>
    public sealed class BotNavigator
    {
        // ------------------------------------------------------------------
        // 建图参数
        // ------------------------------------------------------------------

        /// <summary>两条 nav 节点之间允许直连的最大水平距离 (米)。</summary>
        public float MaxLinkDistance = 22f;

        /// <summary>单位半径 + 余量: 走廊中心离墙至少留这么远才算可走 (米)。</summary>
        public float Clearance = 0.75f;

        /// <summary>俯视采样的步长 (米)。越小越准越慢。</summary>
        public float SampleStep = 0.6f;

        /// <summary>
        /// 可跨越的高度差 (米)。超过这个值就认为需要坡道/楼梯, 不能直连。
        /// 地图上的坡道由 <see cref="MapBox.IsSlope"/> 描述, 会走单独的坡度检查。
        /// </summary>
        public float MaxStepHeight = 0.55f;

        /// <summary>可接受的最大坡度 (tan)。0.9 ≈ 42°, 对应地图上的 ramp 楔形体。</summary>
        public float MaxSlopeTan = 0.9f;

        /// <summary>坡道代价倍率: 走坡比走平地累。</summary>
        public float SlopeCostMultiplier = 1.35f;

        /// <summary>
        /// 自动栅格节点的间距 (米)。手写 nav 节点只覆盖"大路", 门洞 / 绕掩体 / 坡道口
        /// 这些窄通路经常没有手写点 (§CV: 货场 21 个点主干只有 9 个, 盐厂更是 4/24),
        /// 于是 A* 找不到路、机器人直接朝墙走。建图时用规则栅格补点兜底。
        ///
        /// <para>取 1.0 且对齐整数格点是有讲究的: SolidCells 是 1 m 格, 宽度 2 格的
        /// 门洞只有正中那条**格线**(整数坐标 x=a+1) 满足 ±0.75 m 净空。间距 2.5 的
        /// 栅格相位固定, 绝大多数 2 格门洞一个点都落不进去 (§CV 复核: 盐厂 B 区窄口
        /// 两侧仍各成一块)。1 m 整数格点保证每个 2 格门洞的正中线上都有节点。</para>
        /// </summary>
        public float LatticeSpacing = 1.0f;

        /// <summary>栅格节点之间允许直连的最大水平距离 (米)。1 m 栅格下 2.1 覆盖 8 邻域 + 2 格轴向。</summary>
        public float LatticeLinkDistance = 2.1f;

        /// <summary>
        /// 栅格点与已有节点 (手写或已加的栅格点) 的最小间距 (米), 避免贴脸重复。
        /// 【必须 < 栅格间距】: 原来取 1.2 > 1.0, 把每个点的轴线邻居 (间距正好 1.0) 全筛掉,
        /// 只剩对角线相连 → 变成"棋盘格", 2 格宽门洞里排不成一条直线节点链 (§CW)。
        /// </summary>
        public float LatticeMinNodeDistance = 0.5f;

        /// <summary>是否在世界几何就绪时用物理射线复核每条候选边。</summary>
        public bool UsePhysicsVerification = true;

        /// <summary>
        /// 物理复核射线离"节点脚下地面"的高度 (米)。
        /// 取 0.9 而不是 1.0: 1.0m 高的路障/护栏顶面正好在 1.0, 贴顶射线会浮点擦边
        /// (命中与否取决于精度); 压低 0.1m 让这类矮掩体稳定被判为阻挡。
        /// </summary>
        private const float VerifyRayClearance = 0.9f;

        // ------------------------------------------------------------------
        // 运行时参数
        // ------------------------------------------------------------------

        /// <summary>卡住判定时长 (秒): 这么久没有接近目标就重新挑目标。</summary>
        public float StuckTimeoutSec = 2.5f;

        /// <summary>卡住判定的最小位移 (米)。</summary>
        public float StuckDistanceEpsilon = 0.35f;

        /// <summary>避让时与其他单位的期望间距 (米)。</summary>
        public float AvoidanceRadius = 1.6f;

        /// <summary>避让推力权重 (相对前进方向)。</summary>
        public float AvoidanceWeight = 1.4f;

        /// <summary>平移抖动幅度 (米/秒) —— 让 bots 不站成一条线。</summary>
        public float StrafeJitter = 0.55f;

        // ------------------------------------------------------------------
        // 状态
        // ------------------------------------------------------------------

        private readonly MapData _map;
        private readonly List<NavNode> _nodes = new();
        private readonly List<List<NavEdge>> _adjacency = new();
        private readonly List<Vector2> _nodeWorld = new();   // 每个节点的俯视坐标缓存

        private bool _graphBuilt;
        private bool _physicsVerified;
        private UnitBody? _self;
        private IReadOnlyList<UnitBody>? _peers;

        /// <summary>
        /// 可被其他导航器复用的"图模板"。图 (节点表 + 邻接表) 是只读的, 所以可以共享;
        /// 路径/卡住检测/避让是每机器人可变状态, 绝不能共享。
        /// </summary>
        private BotNavigator? _graphTemplate;

        // A* 复用缓冲 (避免每次寻路都分配)
        private readonly List<float> _gScore = new();
        private readonly List<int> _cameFrom = new();
        private readonly List<byte> _closed = new();
        private readonly List<int> _openHeap = new();
        private readonly List<float> _openKey = new();

        // 卡住检测
        private Vector2 _stuckAnchor;
        private float _stuckAnchorTime = -1f;
        private float _lastProgressTime;
        private Vector2 _lastPosition;
        private float _lastReplanTime = -1f;

        // 平移抖动
        private float _strafePhase;
        private int _strafeSign = 1;

        /// <summary>地图数据 (提供 NavNodes / Boxes / SolidCells)。</summary>
        public MapData Map => _map;

        /// <summary>建好的节点表 (与 <see cref="MapData.NavNodes"/> 同序)。</summary>
        public IReadOnlyList<NavNode> Nodes => _nodes;

        /// <summary>邻接表 (下标 = <see cref="Nodes"/> 下标)。</summary>
        public IReadOnlyList<List<NavEdge>> Adjacency => _adjacency;

        /// <summary>图是否已建好。</summary>
        public bool IsGraphBuilt => _graphBuilt;

        /// <summary>
        /// 当前导航目标 (世界坐标)。由 <see cref="BotBrain"/> 设置。
        /// </summary>
        public Vector3 GoalWorld { get; set; }

        /// <summary>是否已到达目标。</summary>
        public bool HasGoal { get; private set; }

        /// <summary>当前路径 (世界坐标序列)。</summary>
        public List<Vector3> PathWorld { get; } = new();

        /// <summary>当前路径在俯视平面的等价物 (供调试绘制)。</summary>
        public List<Vector2> PathTopDown { get; } = new();

        /// <summary>路径索引 (指向 <see cref="PathWorld"/> 的下一个拐点)。</summary>
        public int PathIndex { get; private set; }

        /// <summary>被宿主注入的自身单位 (物理复核 + 避让用)。</summary>
        public UnitBody? Self
        {
            get => _self;
            set
            {
                _self = value;
                _physicsVerified = false;   // 换了物理空间, 需要重新复核
            }
        }

        /// <summary>被宿主注入的同场单位列表 (局部避让用)。</summary>
        public IReadOnlyList<UnitBody>? Peers
        {
            get => _peers;
            set => _peers = value;
        }

        public BotNavigator(MapData map)
        {
            _map = map ?? throw new ArgumentNullException(nameof(map));
            foreach (var n in _map.NavNodes)
            {
                _nodes.Add(n);
                _nodeWorld.Add(n.Pos);
            }
            _lastPosition = MapData.WorldToTopDown(Vector3.Zero);
        }

        // ------------------------------------------------------------------
        // 每张地图的共享图缓存 —— N 个机器人不该各建一遍同样的图
        // ------------------------------------------------------------------

        private static readonly Dictionary<MapData, BotNavigator> Shared = new();

        /// <summary>
        /// 取得该地图的**共享图模板**。第一次调用时建图并缓存; 之后所有机器人都拿到同一个模板,
        /// 因此 <see cref="BuildGraph"/> 的开销只付一次。
        /// <para>用法: 每个机器人自己 new 一个 <see cref="BotNavigator"/>, 然后
        /// <c>nav.AttachSharedGraph(BotNavigator.SharedGraphFor(map))</c>。
        /// 图 (节点表 + 邻接表 + 地面高度) 是只读的所以可共享; 路径/卡住检测/避让这些
        /// 每机器人可变状态留在各自实例里, 互不干扰。</para>
        /// </summary>
        public static BotNavigator SharedGraphFor(MapData map)
        {
            if (map == null) throw new ArgumentNullException(nameof(map));
            lock (Shared)
            {
                if (Shared.TryGetValue(map, out var nav) && nav != null) return nav;
                nav = new BotNavigator(map);
                nav.BuildGraph(false);   // 栅格建图; 物理复核延后到有人注入 Self 时补做
                Shared[map] = nav;
                return nav;
            }
        }

        /// <summary>清掉共享缓存 (换图时调用)。</summary>
        public static void ClearSharedCache()
        {
            lock (Shared) Shared.Clear();
        }

        /// <summary>
        /// 复用另一张已建好的图 (节点表 + 邻接表), 但保留自己的路径/卡住/避让状态。
        /// <para>只在双方地图相同、且对方图已建好时生效; 否则静默返回 false,
        /// 调用方仍可自己 <see cref="BuildGraph"/>。</para>
        /// </summary>
        public bool AttachSharedGraph(BotNavigator graph)
        {
            if (graph == null || ReferenceEquals(graph, this)) return false;
            if (!ReferenceEquals(graph._map, _map)) return false;
            if (!graph._graphBuilt) return false;

            _nodes.Clear(); _nodes.AddRange(graph._nodes);
            _nodeWorld.Clear(); _nodeWorld.AddRange(graph._nodeWorld);
            _adjacency.Clear();
            for (int i = 0; i < graph._adjacency.Count; i++)
                _adjacency.Add(new List<NavEdge>(graph._adjacency[i]));

            _graphTemplate = graph;
            _graphBuilt = true;
            // 物理复核状态跟随模板, 避免每个机器人重复打射线。
            //
            // 【注意】模板的 _physicsVerified 只有在**真的复核过**之后才可信。
            // BuildGraph(false) 会把它置成 true (`!verifyWithPhysics`),
            // 那是"建图时不复核"的意思, **不是**"已经复核过了" ——
            // 这两个含义混用一个字段, 就是 §AN6 那个"复核一次都没跑"的根因。
            // 现在 VerifyWithPhysics 会在剔完边后把结论写回模板, 所以这里
            // 沿用模板的值是对的; 但模板必须由 VerifyWithPhysics 写过才算数。
            _physicsVerified = graph._physicsVerified;
            _compId = System.Array.Empty<int>();
            _mainCompId = -1;
            return true;
        }

        /// <summary>节点在 <see cref="Nodes"/> 中的下标; 找不到返回 -1。</summary>
        public int NodeIndexOf(NavNode n) => _nodes.IndexOf(n);

        // ------------------------------------------------------------------
        // 建图
        // ------------------------------------------------------------------

        /// <summary>
        /// 建立 waypoint 图。重复调用是安全的 (已建好则直接返回)。
        /// </summary>
        /// <param name="verifyWithPhysics">
        /// 是否用世界几何射线复核候选边。第一次调用时若物理空间未就绪可传 false,
        /// 之后 <see cref="EnsurePhysicsVerification"/> 会补做。
        /// </param>
        public void BuildGraph(bool verifyWithPhysics = true)
        {
            if (_graphBuilt) return;
            _graphBuilt = true;

            // 手写节点在前 (下标 < authoredCount), 自动栅格节点追加在后。两类的连边上限不同:
            // 手写点之间沿用 MaxLinkDistance (长直大路), 栅格点只用 LatticeLinkDistance 连近邻。
            int authoredCount = _nodes.Count;
            if (authoredCount > 0) AppendLatticeNodes();

            int n = _nodes.Count;
            _adjacency.Clear();
            for (int i = 0; i < n; i++) _adjacency.Add(new List<NavEdge>(8));

            if (n == 0)
            {
                GD.PushWarning("[BotNavigator] 地图没有任何 nav 节点, AI 将无法寻路。");
                return;
            }

            for (int i = 0; i < n; i++)
            {
                Vector2 a = _nodeWorld[i];
                for (int j = i + 1; j < n; j++)
                {
                    Vector2 b = _nodeWorld[j];
                    Vector2 seg = b - a;
                    float len = seg.Length();
                    float maxLink = (i >= authoredCount && j >= authoredCount)
                        ? LatticeLinkDistance : MaxLinkDistance;
                    if (len < 1e-3f || len > maxLink) continue;
                    Vector2 dir = seg / len;

                    // --- 便宜的第一道筛: 俯视栅格采样 ---
                    if (!TopDownCorridorClear(a, dir, len)) continue;

                    // --- 高度/坡度: 沿路径采样地图盒体, 求出地面高度曲线 ---
                    float heightDev = GroundHeightAlong(a, dir, len, out bool isRamp, out float maxSlope);
                    if (!isRamp)
                    {
                        // 非坡道: 沿途任一点相对起点高过可跨越范围 = 踩上了掩体/高台, 不能直连
                        if (heightDev > MaxStepHeight) continue;
                    }
                    else if (maxSlope > MaxSlopeTan)
                    {
                        continue;   // 坡太陡, 走不上去
                    }

                    float cost = len * (isRamp ? SlopeCostMultiplier : 1f);
                    _adjacency[i].Add(new NavEdge(j, cost));
                    _adjacency[j].Add(new NavEdge(i, cost));   // 无向图: 地图 nav 是对称的
                }
            }

            // 【这里原来是 `_physicsVerified = !verifyWithPhysics;`】
            //
            // 那一行把两件事混成了一个字段:
            //   · "建图阶段要不要顺手复核" (调用方的意图)
            //   · "这份图有没有被物理射线复核过" (图的客观状态)
            // 传 false 时它算出 true, 于是**一份从没复核过的图**一出生就自称已复核,
            // 然后 VerifyWithPhysics 的门闩读到它就当场 return —— 复核从未执行。
            // 详见 §AN6。
            //
            // 正确写法: 新建的图**一律未复核**, 复核状态只能由 VerifyWithPhysics 置真。
            _physicsVerified = false;
            if (verifyWithPhysics) VerifyWithPhysics();
            else LogGraphHealth();   // 未做物理复核也要能看到断连 (模板建图时)
        }

        /// <summary>把共享模板上已复核 (剔过边) 的图拷进本实例 (节点表 + 邻接表)。</summary>
        private void AdoptVerifiedGraphFrom(BotNavigator template)
        {
            _nodes.Clear(); _nodes.AddRange(template._nodes);
            _nodeWorld.Clear(); _nodeWorld.AddRange(template._nodeWorld);
            _adjacency.Clear();
            for (int i = 0; i < template._adjacency.Count; i++)
                _adjacency.Add(new List<NavEdge>(template._adjacency[i]));
            _compId = System.Array.Empty<int>();
            _mainCompId = -1;
        }

        /// <summary>主连通分量大小 (节点数; 未建图返回 0)。诊断/测试用。</summary>
        public int MainComponentSize
        {
            get
            {
                int n = _nodes.Count;
                if (n == 0 || _adjacency.Count != n) return 0;
                if (_compId.Length != n) ComputeComponents();
                return _mainCompSize;
            }
        }

        /// <summary>连通分量个数 (未建图返回 0)。诊断/测试用。</summary>
        public int ComponentCount
        {
            get
            {
                int n = _nodes.Count;
                if (n == 0 || _adjacency.Count != n) return 0;
                if (_compId.Length != n) ComputeComponents();
                return _compCount;
            }
        }

        /// <summary>这份图是否已经过物理射线复核。</summary>
        public bool IsPhysicsVerified => _physicsVerified;

        /// <summary>
        /// 规则栅格补点: 在地图边界内按 <see cref="LatticeSpacing"/> 采样, 只保留
        /// "站得下" 的点 (中心及周围 8 个方向 Clearance 内都不是实心格), 追加到节点表末尾 (无标签)。
        ///
        /// <para>【为什么需要 (§CV)】手写 nav 节点是给"大路"画的, 宽度 ≤ 2 格的通道
        /// (门洞、掩体间的缝、坡道口) 常常没点; A* 在没有节点覆盖的通道上找不到跨区边,
        /// 于是 FindPath 返回空表 → 机器人直线撞墙。栅格点不依赖地图作者画点,
        /// 只为连通性兜底; 边仍要过走廊 / 高度 / 物理射线三道筛子, 不会穿墙。</para>
        ///
        /// <para>落点筛选 (四道):
        /// ① 9 偏移 (轴向 ±Clearance, 对角 ±0.73·Clearance) 都不在 SolidCells;
        /// ② 脚下高度不是"非 platform 盒体"的顶面 (护栏 4.2 / 矮墙 1.25 / 箱桶顶 1.0~1.1 → 不放点);
        /// ③ 邻域高差: 周围 Clearance 内任一点与脚下高差 ≤ MaxStepHeight (掩体棱线上、台面边缘不放点;
        ///    缓坡相邻点高差只有 ~0.2, 不受影响);
        /// ④ 离已有节点 (手写或先加的栅格点) ≥ LatticeMinNodeDistance (必须 < 间距, 否则退化成棋盘格)。</para>
        /// </summary>
        private void AppendLatticeNodes()
        {
            var map = _map;
            Rect2 bounds = map.Bounds;
            float x0 = bounds.Position.X, y0 = bounds.Position.Y;
            float x1 = bounds.End.X, y1 = bounds.End.Y;

            float spacing = System.MathF.Max(0.25f, LatticeSpacing);
            // 边界内缩: 外墙厚 1.2 m, 再留一点余量, 不往墙根上放点
            const float inset = 1.5f;
            float usableX = x1 - x0 - inset * 2f;
            float usableY = y1 - y0 - inset * 2f;
            if (usableX <= 0f || usableY <= 0f) return;

            // 间距 ≈ 1 时把点对齐到整数格线 (1 m 格的门洞中心线就是整数坐标);
            // 间距不是整数时退化为从内缩边界起排。
            bool integerGrid = System.MathF.Abs(spacing - System.MathF.Round(spacing)) < 1e-3f;
            float startX = integerGrid ? System.MathF.Ceiling(x0 + inset) : x0 + inset;
            float startY = integerGrid ? System.MathF.Ceiling(y0 + inset) : y0 + inset;
            float endX = x1 - inset, endY = y1 - inset;

            // 站得下判定用的 9 个偏移 (中心 + 8 方向, 与走廊检查的 Clearance 同一量级)
            float c = Clearance;
            float d = c * 0.73f;   // 对角线 ≈ 0.55 (c = 0.75 时)
            Vector2[] offsets =
            {
                new(0f, 0f),
                new(c, 0f), new(-c, 0f), new(0f, c), new(0f, -c),
                new(d, d), new(-d, d), new(d, -d), new(-d, -d),
            };

            float minDist2 = LatticeMinNodeDistance * LatticeMinNodeDistance;
            int added = 0;
            for (int iy = 0; ; iy++)
            {
                float y = startY + iy * spacing;
                if (y > endY + 1e-3f) break;
                for (int ix = 0; ; ix++)
                {
                    float x = startX + ix * spacing;
                    if (x > endX + 1e-3f) break;
                    Vector2 p = new(x, y);

                    bool clear = true;
                    for (int k = 0; k < offsets.Length; k++)
                    {
                        Vector2 q = p + offsets[k];
                        if (map.SolidAtTopDown(q.X, q.Y)) { clear = false; break; }
                    }
                    if (!clear) continue;

                    // 不站在"非台面盒体"的顶上: 护栏 / 玻璃 / 矮墙 / 箱 / 桶 / 路障的顶面
                    // 也会被 GroundHeightAt 当成可站立高度 (如 4.2 = 护栏顶, 1.25 = 矮墙顶)。
                    // 只有 platform 材质的台面 (塔基 / 回廊) 是真正的通路, 其余顶面上放点
                    // 只会得到一堆与地面高差 > MaxStepHeight 的孤立噪声节点。
                    float hHere = GroundHeightAt(p);
                    bool onJunkTop = false;
                    foreach (var b in map.Boxes)
                    {
                        if (b.IsSlope || !b.Rect.HasPoint(p)) continue;
                        if (System.MathF.Abs(b.Top - hHere) > 0.02f) continue;
                        if (b.Material != "platform") { onJunkTop = true; break; }
                    }
                    if (onJunkTop) continue;

                    // 邻域高差筛: 周围 Clearance 内任意一点的地面高度与脚下差超过 MaxStepHeight
                    // (踩上了箱子/矮墙/坡道侧面) 或低出一截 (站在台面边缘, 一步之外就是悬崖)
                    // → 不放点。SolidCells 不含矮掩体/坡道, 只靠它筛会让节点落在掩体棱线上,
                    // 物理复核时贴着棱线的射线被削掉 → 一堆"孤立节点" (盐厂 §CW 复核)。
                    // 缓坡相邻点高差只有 ~0.2, 在 MaxStepHeight 之内, 坡道点不受影响。
                    bool stepOk = true;
                    for (int k = 1; k < offsets.Length; k++)
                    {
                        Vector2 q = p + offsets[k];
                        if (System.MathF.Abs(GroundHeightAt(q) - hHere) > MaxStepHeight) { stepOk = false; break; }
                    }
                    if (!stepOk) continue;

                    // 贴脸重复: 与已有节点 (手写 / 先前追加的栅格点) 太近就跳过
                    bool near = false;
                    for (int i = 0; i < _nodeWorld.Count; i++)
                    {
                        if (_nodeWorld[i].DistanceSquaredTo(p) < minDist2) { near = true; break; }
                    }
                    if (near) continue;

                    _nodes.Add(new NavNode { Id = $"lg_{x:0.0}_{y:0.0}", Pos = p, Tags = new List<string>() });
                    _nodeWorld.Add(p);
                    added++;
                }
            }

            if (added > 0)
                GD.Print($"[Nav][栅格] 手写节点 {_nodes.Count - added} 个, 追加栅格节点 {added} 个 " +
                         $"(间距 {spacing} m, 连边上限 {LatticeLinkDistance} m)");
        }

        /// <summary>
        /// 用世界几何射线复核已建好的边, 剔掉"栅格说能走但实际有墙"的边。
        ///
        /// <para>去重按共享模板判 (一张地图只复核一次); 剔除发生在 <c>this._adjacency</c>
        /// 上, 完成后整体写回模板, 后续 attach 模板的机器人都拿到剔好的图。</para>
        /// <para>宿主应在场景进树、物理空间就绪后调用一次。</para>
        /// </summary>
        public void VerifyWithPhysics()
        {
            // 【去重放在最前面, 且按地图判】
            //
            // 原先的去重靠 _physicsVerified 字段, 而它是**实例**上的 ——
            // 每个机器人一个实例, 于是 9 个机器人打 9 遍射线、打 9 条日志。
            // 复核的对象是"这张地图的边", 与哪个机器人在看无关, 所以去重
            // 必须按地图 (即按模板) 判。
            //
            // 没有模板 = 自己是模板, 用自己的字段就够了。
            var template = _graphTemplate;
            if (template != null && !ReferenceEquals(template, this))
            {
                if (template._physicsVerified)
                {
                    // 【本实例的副本还没换成复核过的版本】
                    // AttachSharedGraph 是在模板复核**之前**做的深拷贝 (9 个机器人几乎同时
                    // attach)。第一个机器人复核完把剔过边的图写回模板, 其余 8 个实例手里
                    // 还是那份没剔边的副本 —— 以前这里直接 return, 于是 8/9 的机器人一直
                    // 用着"能穿掩体"的旧边 (§CV 复核时发现)。现在把模板的复核结果拷进来。
                    if (!_physicsVerified)
                    {
                        AdoptVerifiedGraphFrom(template);
                        _physicsVerified = true;
                    }
                    return;   // 复核本身别的机器人已经做过了
                }
            }
            else if (_physicsVerified) return;

            if (!_graphBuilt)
            {
                GD.PrintErr($"[Nav][复核] 图未建好, 复核跳过 —— 栅格边未经真实几何校验");
                return;
            }
            // 【为什么门闩必须查 this 而不是 target】
            //
            // 原先是 `if (!target._graphBuilt || target._physicsVerified) return;`
            // 其中 target = _graphTemplate ?? this。而模板是用 BuildGraph(false) 建的,
            // BuildGraph 里写的是 `_physicsVerified = !verifyWithPhysics` ⇒ **true**。
            //
            // 于是: 实例的 Self setter 把**自己**的 _physicsVerified 置成 false
            // ("换了物理空间, 需要重新复核"), 紧接着 VerifyWithPhysics 被调用,
            // 门闩却去读**模板**上那个出生就是 true 的标记 ⇒ 当场 return,
            // **一条射线都没打**。实测: 实例与模板邻接表度数都是 30, 完全相等。
            //
            // 【去重要放在正确的层】
            // 不能每个机器人打一遍射线, 但也不能靠"模板出生即已复核"来去重 ——
            // 那正是上面那个 bug。正确做法是**复核只发生在模板上, 且只做一次**
            // (用静态的 _verifiedTemplates 记), 实例复核完把剔好的图拷回模板,
            // 后续实例 attach 时就自动拿到剔过的版本。
            if (!_graphBuilt || _physicsVerified) return;
            var self = _self;
            // 【为什么这里必须打日志】
            //
            // 这两个 return 是"复核没做成"的静默出口。§AN6 的教训正是如此:
            // 复核一次都没跑, 而日志里干干净净 —— 因为这条路径根本没有日志。
            // 门闩放开之后仍然可能卡在这里 (场景没进树 / 物理空间没就绪),
            // 那时候**必须能看出来**, 否则又变回静默降级。
            if (self == null)
            {
                GD.PrintErr("[Nav][复核] 跳过: 没有注入 Self (物理复核无法执行) —— " +
                            "栅格边未经真实几何校验, 机器人可能贴着墙走或穿过实心位置");
                return;
            }
            var space = self.GetWorld3D()?.DirectSpaceState;
            if (space == null)
            {
                GD.PrintErr("[Nav][复核] 跳过: 物理空间不可用 (场景未进树?) —— " +
                            "栅格边未经真实几何校验");
                return;
            }

            _physicsVerified = true;

            // 【复核的是 this 的邻接表副本, 不是共享模板】
            //
            // AttachSharedGraph 把模板深拷贝进 this._adjacency, 模板本身是所有机器人
            // 共享的底稿。原先这里在 target(=模板) 上剔边, 再调 SyncVerifiedToTemplate
            // 把 this (未剔除的原版) 覆盖写回模板 —— 剔掉的边被原样写回, 物理复核 100%
            // 失效; 而 before/after 都在 this 上量, 差值恒为 0, 日志还谎报"未剔边"。
            // 正确顺序: 剔 this._adjacency → 量 this 的度数 → 把剔好的 this 写回模板。
            var target = _graphTemplate ?? this;
            int before = TotalDegree(this);

            // 排除自身碰撞体 (所有射线共用一份)。
            var exclude = new Godot.Collections.Array<Rid>();
            var selfRid = BotPerception.ColliderRidOf(self);
            if (selfRid.IsValid) exclude.Add(selfRid);

            for (int i = 0; i < _adjacency.Count; i++)
            {
                var list = _adjacency[i];
                for (int k = list.Count - 1; k >= 0; k--)
                {
                    int j = list[k].ToIndex;

                    // 射线高度 = 该节点脚下的地面高度 + 离地余量。
                    // 不能写死世界 y=1.0: 双层图上层 (y=3.2) 和高台 (1.35 / 1.6) 的
                    // 节点会把射线打在楼板下方 / 平台内部, 误删合法的上层与高台连边。
                    Vector3 a = ToWorld(_nodeWorld[i], GroundHeightAt(_nodeWorld[i]) + VerifyRayClearance);
                    Vector3 b = ToWorld(_nodeWorld[j], GroundHeightAt(_nodeWorld[j]) + VerifyRayClearance);

                    var q = PhysicsRayQueryParameters3D.Create(a, b, BotPerception.LayerWorld, exclude);
                    q.CollideWithBodies = true;
                    q.CollideWithAreas = false;
                    q.HitFromInside = false;
                    q.HitBackFaces = true;

                    Godot.Collections.Dictionary hit = space.IntersectRay(q);
                    if (hit != null && hit.Count > 0)
                    {
                        // 实际有几何挡住 -> 删掉这条边 (双向)
                        list.RemoveAt(k);
                        var rev = _adjacency[j];
                        for (int r = rev.Count - 1; r >= 0; r--)
                            if (rev[r].ToIndex == i) rev.RemoveAt(r);
                    }
                }
            }

            // 复核完再写回模板: 剔边结果要一并同步, 否则下一个机器人
            // 看到"模板已复核"却拿着一份没剔过的图。
            SyncVerifiedToTemplate(target);

            int after = TotalDegree(this);
            int culled = System.Math.Max(0, before - after);

            // 【兜底可见性 §AL3】复核是"栅格结果 vs 真实几何"的对账。
            // 剔掉 0 条和剔掉 20 条是完全不同的地图质量, 原来两者都不打日志。
            if (culled > 0)
                GD.Print($"[Nav][复核] 物理射线剔掉 {culled} 条栅格边 " +
                         $"(栅格说能走但实际有墙) —— 度数 {before} → {after}");
            else
                GD.Print($"[Nav][复核] 物理射线复核完成, 未剔边 (栅格与几何一致, 度数 {after})");

            LogGraphHealth();
        }

        /// <summary>
        /// 导航图健康度: 孤立节点 / 主连通分量之外的节点。
        ///
        /// <para>地图 nav 定义写错 (节点落在实心柱里、上层回廊没接坡道) 时图会断开,
        /// 而寻路**不会报错** —— 机器人只是"走不到", 看起来像 AI 笨。把断连节点名
        /// 打出来, 地图问题一眼可见 (盐厂回廊 n_mid_c 嵌在塔柱里就是这么查出来的)。</para>
        /// </summary>
        private void LogGraphHealth()
        {
            int n = _adjacency.Count;
            if (n == 0) return;
            ComputeComponents();
            if (n != _nodes.Count) return;   // 防御: 邻接表与节点表不一致时不打 (状态坏了, 由别处报)

            int comps = _compCount, bestId = _mainCompId, bestSize = _mainCompSize;
            var comp = _compId;
            var isolated = new System.Collections.Generic.List<string>();
            var outside = new System.Collections.Generic.List<string>();
            for (int i = 0; i < n; i++)
            {
                string id = _nodes[i].Id;
                if (_adjacency[i].Count == 0) isolated.Add(id);
                else if (comp[i] != bestId) outside.Add(id);
            }

            int edges = _degreeSum / 2;
            if (isolated.Count == 0 && outside.Count == 0)
            {
                GD.Print($"[Nav][健康度] 节点 {n}, 无向边 {edges}, 全图连通 ✓");
                return;
            }
            GD.PrintErr($"[Nav][健康度] 节点 {n}, 无向边 {edges}, 分量 {comps}, 主分量 {bestSize}/{n}; " +
                        $"孤立({isolated.Count})=[{NameList(isolated)}]; " +
                        $"主分量外({outside.Count})=[{NameList(outside)}]");

            // 【只打"主分量之外"的细节】
            // 加了自动栅格节点后主分量有几百个节点 / 几千条边, 把主分量的成员表和整张
            // 边表全打出来是几十万字符的噪声 (还会拖慢日志)。排障只需要看断掉的那几块:
            // 主分量外节点之间的边 + 每个小分量的成员。
            var edgeList = new System.Collections.Generic.List<string>();
            for (int i = 0; i < n; i++)
            {
                if (comp[i] == bestId) continue;
                foreach (var e in _adjacency[i])
                    if (e.ToIndex >= 0 && e.ToIndex < n && i < e.ToIndex)
                        edgeList.Add(_nodes[i].Id + "-" + _nodes[e.ToIndex].Id);
            }
            if (edgeList.Count > 0) GD.Print("[Nav][断块边] " + string.Join(" ", edgeList));
            for (int c = 0; c < comps; c++)
            {
                if (c == bestId) continue;
                var members = new System.Collections.Generic.List<string>();
                for (int i = 0; i < n; i++)
                {
                    if (comp[i] != c) continue;
                    members.Add($"{_nodes[i].Id}({_adjacency[i].Count})");
                }
                GD.Print($"[Nav][断块 {c}] {members.Count}: {NameList(members, 64)}");
            }
        }

        /// <summary>诊断列表截断: 最多列出 <paramref name="cap"/> 项, 其余写成 "+N 个"。</summary>
        private static string NameList(System.Collections.Generic.List<string> items, int cap = 16)
        {
            if (items.Count <= cap) return string.Join(", ", items);
            return string.Join(", ", items.GetRange(0, cap)) + $", …(+{items.Count - cap})";
        }

        // 连通分量缓存 (供 NearestNodeIndex 优先选主分量节点) —— 由 ComputeComponents 写入
        private int[] _compId = System.Array.Empty<int>();
        private int _mainCompId = -1;
        private int _compCount;
        private int _mainCompSize;
        private int _degreeSum;

        /// <summary>按当前邻接表算连通分量。结果缓存在 _compId 等字段。</summary>
        private void ComputeComponents()
        {
            int n = _adjacency.Count;
            var comp = new int[n];
            for (int i = 0; i < n; i++) comp[i] = -1;
            var q = new System.Collections.Generic.Queue<int>();
            int comps = 0, bestId = -1, bestSize = 0, degreeSum = 0;
            for (int s = 0; s < n; s++)
            {
                if (comp[s] >= 0) continue;
                int cid = comps++;
                q.Clear(); q.Enqueue(s); comp[s] = cid;
                int size = 0;
                while (q.Count > 0)
                {
                    int u = q.Dequeue(); size++;
                    degreeSum += _adjacency[u].Count;
                    foreach (var e in _adjacency[u])
                    {
                        if (e.ToIndex < 0 || e.ToIndex >= n) continue;
                        if (comp[e.ToIndex] < 0) { comp[e.ToIndex] = cid; q.Enqueue(e.ToIndex); }
                    }
                }
                if (size > bestSize) { bestSize = size; bestId = cid; }
            }
            _compId = comp; _mainCompId = bestId; _compCount = comps;
            _mainCompSize = bestSize; _degreeSum = degreeSum;
        }

        /// <summary>
        /// 把剔好的图与"已复核"标记写回共享模板。
        ///
        /// <para>只在模板存在且不是自己时做。剔边是在**本实例的深拷贝副本**上做的
        /// (见 <see cref="AttachSharedGraph"/>), 所以必须把邻接表整体拷回去,
        /// 否则模板还是那份没剔过的图 —— 下一个机器人 attach 它就把剔边成果丢了。</para>
        /// </summary>
        private void SyncVerifiedToTemplate(BotNavigator? target)
        {
            if (target == null || ReferenceEquals(target, this)) return;

            target._adjacency.Clear();
            for (int i = 0; i < _adjacency.Count; i++)
                target._adjacency.Add(new List<NavEdge>(_adjacency[i]));

            target._nodeWorld.Clear();
            target._nodeWorld.AddRange(_nodeWorld);
            target._nodes.Clear();
            target._nodes.AddRange(_nodes);   // 含自动栅格节点 (若本实例是独立建图, 顺序与模板一致)

            target._graphBuilt = true;
            target._physicsVerified = true;
            target._compId = System.Array.Empty<int>();   // 邻接表变了, 分量缓存作废
            target._mainCompId = -1;
        }

        /// <summary>邻接表总度数 (双向计数之和)。用来观测剔边前后的差别。</summary>
        private int TotalDegree(BotNavigator n)
        {
            int sum = 0;
            for (int i = 0; i < n._adjacency.Count; i++) sum += n._adjacency[i].Count;
            return sum;
        }

        /// <summary>俯视栅格走廊检查: 沿路径采样, 任一点落在实心格或离实心格太近就判不通。</summary>
        private bool TopDownCorridorClear(Vector2 a, Vector2 dir, float len)
        {
            var map = _map;
            int steps = System.Math.Max(2, (int)(len / SampleStep));
            for (int i = 0; i <= steps; i++)
            {
                float t = (i / (float)steps) * len;
                Vector2 p = a + dir * t;
                if (map.SolidAtTopDown(p.X, p.Y)) return false;

                // 走廊宽度: 检查左右各一个偏移点。只看中心线会让 bot 贴着墙走然后卡住。
                Vector2 perp = new(-dir.Y, dir.X);
                if (map.SolidAtTopDown((p + perp * Clearance).X, (p + perp * Clearance).Y)) return false;
                if (map.SolidAtTopDown((p - perp * Clearance).X, (p - perp * Clearance).Y)) return false;
            }
            return true;
        }

        /// <summary>
        /// 沿路径求地面高度曲线。<paramref name="isRamp"/> = 路径上确实踩到了坡道 (<see cref="MapBox.IsSlope"/>)。
        /// 返回**相对起点高度的最大偏离** max|h − h0| (不是终点−起点: 翻过一只 1.1m 箱子再落回地面
        /// 净差是 0, 只看净差会把"翻掩体"当成平地放行 —— 字符串拉直 Simplify 正是这样给机器人
        /// 拉出一条穿箱直线的)。
        /// </summary>
        private float GroundHeightAlong(Vector2 a, Vector2 dir, float len, out bool isRamp, out float maxSlope)
        {
            isRamp = RampAt(a) != null;
            maxSlope = 0f;

            float h0 = GroundHeightAt(a);
            float hPrev = h0;
            float maxDev = 0f;
            int steps = System.Math.Max(4, (int)(len / 0.5f));

            for (int i = 1; i <= steps; i++)
            {
                float t = (i / (float)steps) * len;
                Vector2 p = a + dir * t;
                float h = GroundHeightAt(p);

                // 检测这段是否踩在坡道上
                if (!isRamp && RampAt(p) != null) isRamp = true;

                float dev = System.MathF.Abs(h - h0);
                if (dev > maxDev) maxDev = dev;

                float segLen = len / steps;
                float slope = System.MathF.Abs(h - hPrev) / System.MathF.Max(0.01f, segLen);
                if (slope > maxSlope) maxSlope = slope;
                hPrev = h;
            }

            return maxDev;
        }

        /// <summary>
        /// 求某俯视点的可行走地面高度 (与出生/复活共用的同一张高度图, 见
        /// <see cref="MapData.GroundHeightAt"/>): 地面片 + 盒体顶面 (坡道插值) 取最高。
        /// </summary>
        public float GroundHeightAt(Vector2 topDown) => MapData.GroundHeightAt(_map, topDown);

        /// <summary>找到覆盖该点的坡道盒体 (没有则 null)。</summary>
        public MapBox? RampAt(Vector2 topDown)
        {
            foreach (var b in _map.Boxes)
            {
                if (!b.IsSlope) continue;
                if (!b.Rect.HasPoint(topDown)) continue;
                return b;
            }
            return null;
        }

        // ------------------------------------------------------------------
        // 查询
        // ------------------------------------------------------------------

        /// <summary>俯视 -> 世界。</summary>
        public Vector3 ToWorld(Vector2 topDown, float y = 0f) => MapData.TopDownToWorld(topDown.X, topDown.Y, y);

        /// <summary>世界 -> 俯视。</summary>
        public Vector2 ToTopDown(Vector3 world) => MapData.WorldToTopDown(world);

        /// <summary>
        /// 离世界坐标最近的 nav 节点。用平面距离 + 高度差惩罚 (避免选到楼上/楼下的同名点)。
        /// </summary>
        public NavNode? NearestNode(Vector3 worldPos)
        {
            if (_nodes.Count == 0) return null;
            Vector2 td = MapData.WorldToTopDown(worldPos);
            float best = float.MaxValue;
            NavNode? bestNode = null;
            for (int i = 0; i < _nodes.Count; i++)
            {
                float d = td.DistanceTo(_nodeWorld[i]);
                // 高度差惩罚: 每差 1 米加 3 米等效距离, 防止选到垂直错开的节点
                float dh = System.MathF.Abs(worldPos.Y - GroundHeightAt(_nodeWorld[i]));
                float cost = d + dh * 3f;
                if (cost >= best) continue;
                best = cost;
                bestNode = _nodes[i];
            }
            return bestNode;
        }

        /// <summary>按标签挑一个节点 (多个匹配时返回第一个)。</summary>
        public NavNode? PickNodeByTag(string tag)
        {
            for (int i = 0; i < _nodes.Count; i++)
                if (_nodes[i].Has(tag)) return _nodes[i];
            return null;
        }

        /// <summary>
        /// 按标签挑一个**离参考点最近**的节点。参考点为 null 时等价于 <see cref="PickNodeByTag"/>。
        /// </summary>
        public NavNode? PickNodeByTag(string tag, Vector3 referenceWorldPos)
        {
            NavNode? best = null;
            float bestD = float.MaxValue;
            Vector2 td = MapData.WorldToTopDown(referenceWorldPos);
            for (int i = 0; i < _nodes.Count; i++)
            {
                if (!_nodes[i].Has(tag)) continue;
                float d = td.DistanceTo(_nodeWorld[i]);
                if (d >= bestD) continue;
                bestD = d;
                best = _nodes[i];
            }
            return best;
        }

        /// <summary>带某标签的所有节点。</summary>
        public List<NavNode> NodesWithTag(string tag)
        {
            var res = new List<NavNode>(4);
            for (int i = 0; i < _nodes.Count; i++)
                if (_nodes[i].Has(tag)) res.Add(_nodes[i]);
            return res;
        }

        /// <summary>带某标签的所有节点的下标。</summary>
        public List<int> NodeIndicesWithTag(string tag)
        {
            var res = new List<int>(4);
            for (int i = 0; i < _nodes.Count; i++)
                if (_nodes[i].Has(tag)) res.Add(i);
            return res;
        }

        /// <summary>
        /// 在候选下标里挑离参考点最近的一个 (用于"随机挑一个 A 点掩体"这类行为)。
        /// </summary>
        public int NearestIndexOf(IEnumerable<int> candidates, Vector3 referenceWorldPos)
        {
            Vector2 td = MapData.WorldToTopDown(referenceWorldPos);
            int best = -1;
            float bestD = float.MaxValue;
            foreach (int i in candidates)
            {
                if (i < 0 || i >= _nodes.Count) continue;
                float d = td.DistanceTo(_nodeWorld[i]);
                if (d >= bestD) continue;
                bestD = d;
                best = i;
            }
            return best;
        }

        /// <summary>取节点下标对应的俯视坐标。</summary>
        public Vector2 NodePos(int index)
            => index >= 0 && index < _nodeWorld.Count ? _nodeWorld[index] : Vector2.Zero;

        /// <summary>取节点下标对应的世界坐标 (含地面高度)。</summary>
        public Vector3 NodeWorldPos(int index)
        {
            Vector2 td = NodePos(index);
            return ToWorld(td, GroundHeightAt(td));
        }

        /// <summary>
        /// A* 寻路。返回**世界坐标**路径 (首点 = from, 末点 = to 附近的目标点)。
        /// 找不到路径时返回空表 (调用方应改成直线靠近或直接换目标)。
        /// </summary>
        public List<Vector2> FindPath(Vector2 from, Vector2 to)
        {
            var res = new List<Vector2>();
            if (!_graphBuilt) BuildGraph(false);
            if (_nodes.Count < 2) return res;

            int start = NearestNodeIndex(from);
            int goal = NearestNodeIndex(to);
            if (start < 0 || goal < 0) return res;

            // 同一点 (或已在目标节点上) -> 直接过去
            if (start == goal)
            {
                res.Add(from);
                res.Add(to);
                return res;
            }

            if (!AStar(start, goal)) return res;

            // 回溯
            var pathIdx = new List<int>();
            int cur = goal;
            int guard = 0;
            while (cur != -1 && guard++ <= _nodes.Count)
            {
                pathIdx.Add(cur);
                if (cur == start) break;
                cur = _cameFrom[cur];
            }
            pathIdx.Reverse();
            if (pathIdx.Count == 0 || pathIdx[0] != start) return res;

            // 俯视坐标序列: 起点 + 中间节点 + 终点
            res.Add(from);
            for (int i = 1; i < pathIdx.Count - 1; i++) res.Add(_nodeWorld[pathIdx[i]]);
            res.Add(to);

            // 视线简化 (string-pulling): 能直连的拐点直接跳过, 让 bot 走直线而不是折线
            return Simplify(res);
        }

        /// <summary>世界坐标版的 <see cref="FindPath"/>。</summary>
        public List<Vector2> FindPathWorld(Vector3 from, Vector3 to)
            => FindPath(MapData.WorldToTopDown(from), MapData.WorldToTopDown(to));

        /// <summary>
        /// A* 核心。结果写入 <see cref="_cameFrom"/> / <see cref="_gScore"/>。
        /// </summary>
        private bool AStar(int start, int goal)
        {
            int n = _nodes.Count;
            if (_gScore.Count != n)
            {
                _gScore.Clear(); _cameFrom.Clear(); _closed.Clear();
                for (int i = 0; i < n; i++)
                {
                    _gScore.Add(float.MaxValue);
                    _cameFrom.Add(-1);
                    _closed.Add(0);
                }
            }
            else
            {
                for (int i = 0; i < n; i++)
                {
                    _gScore[i] = float.MaxValue;
                    _cameFrom[i] = -1;
                    _closed[i] = 0;
                }
            }

            _openHeap.Clear();
            _openKey.Clear();

            Vector2 goalPos = _nodeWorld[goal];
            _gScore[start] = 0f;
            _cameFrom[start] = -1;
            HeapPush(start, Heuristic(start, goalPos));

            while (_openHeap.Count > 0)
            {
                int cur = HeapPop();
                if (_closed[cur] != 0) continue;
                _closed[cur] = 1;
                if (cur == goal) return true;

                var edges = _adjacency[cur];
                for (int k = 0; k < edges.Count; k++)
                {
                    int nb = edges[k].ToIndex;
                    if (_closed[nb] != 0) continue;
                    float tentative = _gScore[cur] + edges[k].Cost;
                    if (tentative >= _gScore[nb]) continue;
                    _gScore[nb] = tentative;
                    _cameFrom[nb] = cur;
                    HeapPush(nb, Heuristic(nb, goalPos));
                }
            }
            return false;
        }

        /// <summary>可采纳启发式: 欧氏距离 (忽略坡度惩罚, 所以不会高估)。</summary>
        private float Heuristic(int index, Vector2 goalPos)
            => _nodeWorld[index].DistanceTo(goalPos);

        // --- 二叉小顶堆 (下标堆 + key 堆, 避免分配比较委托) ---

        private void HeapPush(int nodeIndex, float key)
        {
            _openHeap.Add(nodeIndex);
            _openKey.Add(key);
            int i = _openHeap.Count - 1;
            while (i > 0)
            {
                int parent = (i - 1) / 2;
                if (_openKey[parent] <= _openKey[i]) break;
                SwapHeap(parent, i);
                i = parent;
            }
        }

        private int HeapPop()
        {
            int top = _openHeap[0];
            int last = _openHeap.Count - 1;
            _openHeap[0] = _openHeap[last];
            _openKey[0] = _openKey[last];
            _openHeap.RemoveAt(last);
            _openKey.RemoveAt(last);

            int i = 0;
            int count = _openHeap.Count;
            while (true)
            {
                int l = i * 2 + 1, r = l + 1, smallest = i;
                if (l < count && _openKey[l] < _openKey[smallest]) smallest = l;
                if (r < count && _openKey[r] < _openKey[smallest]) smallest = r;
                if (smallest == i) break;
                SwapHeap(i, smallest);
                i = smallest;
            }
            return top;
        }

        private void SwapHeap(int a, int b)
        {
            (int t, float k) = (_openHeap[a], _openKey[a]);
            _openHeap[a] = _openHeap[b]; _openKey[a] = _openKey[b];
            _openHeap[b] = t; _openKey[b] = k;
        }

        /// <summary>
        /// 离俯视点最近的节点下标 (找不到返回 -1)。优先选**主连通分量**里的节点。
        ///
        /// <para>【为什么不能只比距离 (§CV)】加了自动栅格节点后, 地图上会有一些孤点
        /// (矮箱/护栏顶上的点、被物理复核剔光边的点)。如果起点或终点吸附到孤点上,
        /// A* 一步都走不出去 → FindPath 返回空表 → 机器人直线撞墙 (又变回 §CV 之前
        /// 的"AI 笨")。孤点按俯视距离可能比地面节点更近, 所以必须把"是否在主干上"
        /// 作为第一优先, 距离作为第二优先。</para>
        /// </summary>
        public int NearestNodeIndex(Vector2 topDown)
        {
            int n = _nodes.Count;
            if (n == 0) return -1;
            if (_compId.Length != n || _adjacency.Count != n) ComputeComponents();

            int bestMain = -1, bestAny = -1;
            float bestMainD = float.MaxValue, bestAnyD = float.MaxValue;
            bool hasComp = _compId.Length == n && _mainCompId >= 0;
            for (int i = 0; i < n; i++)
            {
                float d = topDown.DistanceTo(_nodeWorld[i]);
                if (d < bestAnyD) { bestAnyD = d; bestAny = i; }
                if (hasComp && _compId[i] == _mainCompId && d < bestMainD)
                {
                    bestMainD = d;
                    bestMain = i;
                }
            }
            return bestMain >= 0 ? bestMain : bestAny;
        }

        /// <summary>
        /// 视线简化: 依次尝试跳过中间点, 只要两点之间直连可行 (栅格 + 高度) 就跳过。
        /// </summary>
        private List<Vector2> Simplify(List<Vector2> path)
        {
            if (path.Count <= 2) return path;
            var res = new List<Vector2>(path.Count) { path[0] };
            int i = 0;
            while (i < path.Count - 1)
            {
                int furthest = i + 1;
                for (int j = path.Count - 1; j > i + 1; j--)
                {
                    Vector2 a = path[i], b = path[j];
                    Vector2 seg = b - a;
                    float len = seg.Length();
                    if (len < 1e-3f || len > MaxLinkDistance) continue;
                    Vector2 dir = seg / len;
                    if (!TopDownCorridorClear(a, dir, len)) continue;
                    if (!HeightProfileOk(a, dir, len)) continue;
                    furthest = j;
                    break;
                }
                res.Add(path[furthest]);
                i = furthest;
            }
            return res;
        }

        /// <summary>高度剖面是否可通行 (与建图用同一套判据)。</summary>
        private bool HeightProfileOk(Vector2 a, Vector2 dir, float len)
        {
            float dev = GroundHeightAlong(a, dir, len, out bool isRamp, out float maxSlope);
            if (!isRamp) return dev <= MaxStepHeight;
            return maxSlope <= MaxSlopeTan;
        }

        // ------------------------------------------------------------------
        // 目标管理 + 卡住处理
        // ------------------------------------------------------------------

        /// <summary>
        /// 设定一个导航目标。会立刻重新规划路径。
        /// </summary>
        /// <returns>true = 规划出了非空路径。</returns>
        public bool SetGoal(Vector3 worldTarget)
        {
            GoalWorld = worldTarget;
            HasGoal = true;
            _lastReplanTime = BotPerception.NowSeconds();
            Vector2 from = _self != null
                ? MapData.WorldToTopDown(_self.GlobalPosition)
                : _lastPosition;
            Vector2 to = MapData.WorldToTopDown(worldTarget);
            Replan(from, to);

            // 复位卡住检测
            _stuckAnchor = from;
            _stuckAnchorTime = BotPerception.NowSeconds();
            _lastProgressTime = _stuckAnchorTime;
            return PathTopDown.Count > 0;
        }

        /// <summary>清除目标。</summary>
        public void ClearGoal()
        {
            HasGoal = false;
            PathWorld.Clear();
            PathTopDown.Clear();
            PathIndex = 0;
        }

        /// <summary>重新规划 (从当前位置到当前目标)。</summary>
        public void Replan(Vector2 from, Vector2 to)
        {
            PathTopDown.Clear();
            PathWorld.Clear();
            PathIndex = 0;
            if (!HasGoal) return;

            var td = FindPath(from, to);
            if (td.Count == 0) return;
            for (int i = 0; i < td.Count; i++)
            {
                PathTopDown.Add(td[i]);
                PathWorld.Add(ToWorld(td[i], GroundHeightAt(td[i])));
            }
            PathIndex = PathTopDown.Count > 1 ? 1 : 0;
        }

        /// <summary>
        /// 卡住检测。返回 true 表示"卡住了, 宿主应换目标"。
        /// 判定: <see cref="StuckTimeoutSec"/> 秒内水平位移不足 <see cref="StuckDistanceEpsilon"/>。
        /// </summary>
        public bool UpdateStuckDetection(Vector3 currentWorldPos, float deltaTime)
        {
            Vector2 now = MapData.WorldToTopDown(currentWorldPos);
            _lastPosition = now;
            float t = BotPerception.NowSeconds();

            if (_stuckAnchorTime < 0f)
            {
                _stuckAnchor = now;
                _stuckAnchorTime = t;
                _lastProgressTime = t;
                return false;
            }

            // 有进展 -> 移动锚点
            if (now.DistanceTo(_stuckAnchor) >= StuckDistanceEpsilon)
            {
                _stuckAnchor = now;
                _stuckAnchorTime = t;
                _lastProgressTime = t;
                return false;
            }

            if (t - _lastProgressTime < StuckTimeoutSec) return false;

            // 真的卡住了: 复位锚点, 让宿主重新挑目标
            _stuckAnchor = now;
            _stuckAnchorTime = t;
            _lastProgressTime = t;
            _ = deltaTime;   // 卡住判定基于真实时间, deltaTime 只用于宿主侧节流
            return true;
        }

        /// <summary>强制重规划 (换目标 / 被躲开 / 卡住时调用)。</summary>
        public void ForceReplan()
        {
            if (!HasGoal || _self == null) return;
            float t = BotPerception.NowSeconds();
            if (t - _lastReplanTime < 0.25f) return;   // 节流, 避免每帧重规划
            _lastReplanTime = t;
            Replan(MapData.WorldToTopDown(_self.GlobalPosition), MapData.WorldToTopDown(GoalWorld));
        }

        // ------------------------------------------------------------------
        // 局部避让 + 转向
        // ------------------------------------------------------------------

        /// <summary>
        /// 计算朝目标移动的速度向量 (含局部避让与平移抖动)。
        /// 这是 <see cref="BotBrain"/> 每帧要调的主入口。
        /// </summary>
        /// <param name="currentWorldPos">自身当前位置。</param>
        /// <param name="deltaTime">帧时长。</param>
        /// <param name="desiredSpeed">期望速度 (m/s)。</param>
        /// <param name="combatStrafe">
        /// 战斗平移方向 (-1..1)。1 = 向右平移, -1 = 向左, 0 = 不平移。
        /// 由 BotBrain 按 strafe_change_interval 切换。
        /// </param>
        /// <returns>世界空间速度向量 (Y 为 0)。</returns>
        public Vector3 ComputeMoveVelocity(Vector3 currentWorldPos, float deltaTime,
            float desiredSpeed, float combatStrafe = 0f)
        {
            // 抖动相位按真实帧时长推进 (§CN #8): 原来写死 0.016 s → 帧率一变抖动频率就变。
            // 异常 delta (0 / 卡顿大帧) 退回 60 fps 标称值; 0.25 s 上限与 BotBrain 的 dt 上限同量级。
            _strafePhase += (deltaTime > 1e-4f && deltaTime < 0.25f) ? deltaTime : 0.016f;

            Vector2 td = MapData.WorldToTopDown(currentWorldPos);

            // 1) 沿路径前进的方向
            Vector2 dir = PathDirection(td);

            // 2) 局部避让: 推开附近的其他单位
            Vector2 avoid = ComputeAvoidance(currentWorldPos, td);

            // 3) 合成
            Vector2 move = dir + avoid * AvoidanceWeight;

            // 4) 战斗平移: 垂直于前进方向的侧移
            if (System.MathF.Abs(combatStrafe) > 0.01f)
            {
                Vector2 right = new(dir.Y, -dir.X);   // 俯视 (x,y) 中"右"= (y,-x)
                move += right * combatStrafe * 0.9f;
            }

            // 5) 平移抖动: 让 bots 不站成一条线
            float jitter = MathF.Sin(_strafePhase * 2.1f) * StrafeJitter * _strafeSign;
            if (System.MathF.Abs(combatStrafe) < 0.01f)
            {
                Vector2 right2 = new(dir.Y, -dir.X);
                move += right2 * jitter;
            }

            if (move.LengthSquared() < 1e-6f) return Vector3.Zero;
            Vector2 norm = move.Normalized();
            return new Vector3(norm.X, 0f, -norm.Y) * desiredSpeed;
        }

        /// <summary>沿当前路径的前进方向 (俯视)。没有路径时指向目标。</summary>
        public Vector2 PathDirection(Vector2 currentTopDown)
        {
            // 跳过已经走到的拐点 (含"离拐点太近"的容差)
            const float waypointTolerance = 0.9f;
            while (PathIndex < PathTopDown.Count &&
                   currentTopDown.DistanceTo(PathTopDown[PathIndex]) < waypointTolerance)
            {
                PathIndex++;
            }

            if (PathIndex < PathTopDown.Count)
            {
                Vector2 seg = PathTopDown[PathIndex] - currentTopDown;
                if (seg.LengthSquared() > 1e-6f) return seg.Normalized();
            }

            // 路径走完/不存在 -> 直接指向最终目标
            if (HasGoal)
            {
                Vector2 toGoal = MapData.WorldToTopDown(GoalWorld) - currentTopDown;
                if (toGoal.LengthSquared() > 1e-6f) return toGoal.Normalized();
            }
            return Vector2.Zero;
        }

        /// <summary>
        /// 局部避让: 对附近单位施加一个反向推力, 距离越近推力越大。
        /// </summary>
        private Vector2 ComputeAvoidance(Vector3 selfWorld, Vector2 selfTd)
        {
            var peers = _peers;
            var self = _self;
            Vector2 result = Vector2.Zero;
            if (peers == null || self == null) return result;

            foreach (var p in peers)
            {
                if (p == null || p == self) continue;
                if (!p.IsInsideTree()) continue;
                if (p.State != IronFlow.Core.UnitState.Alive) continue;

                Vector2 pTd = MapData.WorldToTopDown(p.GlobalPosition);
                Vector2 away = selfTd - pTd;
                float d = away.Length();
                if (d < 1e-3f || d > AvoidanceRadius) continue;

                // 高度差太大说明不在同一层 (例如楼上楼下), 不需要避让
                float dh = System.MathF.Abs(selfWorld.Y - p.GlobalPosition.Y);
                if (dh > MaxStepHeight * 2f) continue;

                float strength = (AvoidanceRadius - d) / AvoidanceRadius;
                result += away.Normalized() * strength;
            }
            // 限幅: 几个同伴叠在一起时合推力可能到 3~5 倍, 方向被完全盖过 → 机器人被"挤"着
            // 往墙上顶。限制成单位向量: 避让只是权重 (再乘 AvoidanceWeight), 不能压过路径方向。
            float avoidLen = result.Length();
            if (avoidLen > 1f) result /= avoidLen;
            return result;
        }

        /// <summary>
        /// 平移抖动方向周期性翻转 —— 由 BotBrain 在 strafe_change_interval 到时调用,
        /// 保证"换向"这件事有一个明确的、来自配置的触发点。
        /// </summary>
        public void FlipStrafeSign()
        {
            _strafeSign = -_strafeSign;
        }

        /// <summary>当前平移符号 (1 = 正, -1 = 反)。</summary>
        public int StrafeSign => _strafeSign;

        /// <summary>
        /// 当前路径是否已走完 (或没有可走路径)。
        /// 【寻路失败也算"走完"】PathTopDown 为空时以前只靠"距目标 < 1.2m"判到达 ——
        /// 目标在远处就永远不成立 → 宿主一直等一个不存在的路径 (§CN #9)。现在空路径
        /// 直接返回 true, 宿主随即换目标 / 下一巡逻点。
        /// </summary>
        public bool IsPathFinished
        {
            get
            {
                if (!HasGoal) return true;
                if (PathTopDown.Count == 0) return true;
                if (_self == null) return PathIndex >= PathTopDown.Count;
                Vector2 td = MapData.WorldToTopDown(_self.GlobalPosition);
                return td.DistanceTo(MapData.WorldToTopDown(GoalWorld)) < 1.2f;
            }
        }

        /// <summary>到当前目标的水平距离 (米)。</summary>
        public float DistanceToGoal(Vector3 worldPos)
        {
            if (!HasGoal) return float.MaxValue;
            Vector2 a = MapData.WorldToTopDown(worldPos);
            Vector2 b = MapData.WorldToTopDown(GoalWorld);
            return a.DistanceTo(b);
        }

        /// <summary>
        /// 判断某俯视点是否"可达"(存在至少一条边)。用于挑目标时排除孤立节点。
        /// </summary>
        public bool HasAnyLink(int index)
            => index >= 0 && index < _adjacency.Count && _adjacency[index].Count > 0;

        /// <summary>与某个 nav 节点重合的判定 (半径内)。</summary>
        public bool AtNode(Vector3 worldPos, NavNode node, float radius = 1.5f)
            => MapData.WorldToTopDown(worldPos).DistanceTo(node.Pos) <= radius;

        /// <summary>该点是否在某个 POI 矩形内 (俯视坐标)。</summary>
        public bool InPoiRect(Vector3 worldPos, MapPoi poi)
            => poi.Rect.HasPoint(MapData.WorldToTopDown(worldPos));

        /// <summary>把俯视路径转成世界路径 (含地面高度)。</summary>
    }
}
