using Godot;
using IronFlow.Core;
using System;
using System.Collections.Generic;

namespace IronFlow.Game
{
    /// <summary>
    /// 对局装配器。挂在关卡场景根节点上, 负责把所有模块按正确顺序拼起来:
    ///   地图几何 -> 单位 -> 模式规则 -> 机器人 -> 网络 -> HUD/雷达/大地图
    /// 这样各模块之间不互相引用, 装配顺序集中在一处, 便于调试与替换。
    /// </summary>
    public partial class MatchRunner : Node3D
    {
        [Export] public Node3D WorldRoot { get; set; } = null!;

        // UnitRoot / HudRoot 用可空 + 兜底查找: match.tscn 里的 NodePath 导出赋值
        // 在部分情况下运行时拿到 null (实测 UnitRoot 就是 null, 导致 SpawnUnits
        // 直接 return、一个单位都生不出来)。所以这两个不能声明成 null!,
        // 否则兜底逻辑没有落点。
        [Export] public Node? UnitRoot { get; set; }
        [Export] public Node? HudRoot { get; set; }

        [Export] public PackedScene UnitScene { get; set; } = null!;

        /// <summary>鼠标捕获 + 暂停闸门 (由本类在 _Ready 里创建)。</summary>
        public Player.InputCapture? Input { get; private set; }

        /// <summary>暂停菜单 (由本类在 _Ready 里创建)。</summary>
        public UI.PauseMenu? PauseMenu { get; private set; }

        /// <summary>控制器懒重试的间隔 (秒) 与已累计时间。</summary>
        private const float AttachRetryInterval = 0.5f;
        private float _attachRetryElapsed;
        private double _attachRetryDelta;

        /// <summary>已装配的本地控制器。空的话玩家根本不能操作。</summary>
        private Player.PlayerController? _playerCtrl;

        /// <summary>已装配的机器人。用来判断是否还需要补建。</summary>
        private readonly List<AI.BotBrain> _bots = new();

        /// <summary>机器人武器适配器池, 与 <see cref="_bots"/> 同索引。</summary>
        private readonly List<BotWeaponAdapter> _botWeapons = new();

        /// <summary>地图侧常驻自检 (防透视 / 数据同源 / 图例 / 视线降级)。</summary>
        private MapUI.WallHackProbe? _whProbe;

        /// <summary>弹道起点自检 (§AS / §AW)。</summary>
        private TrajectoryProbe? _trajProbe;

        /// <summary>做过降级计数器自测的机器人数。应等于 _bots.Count。</summary>
        private int _degradedSelfTested;

        /// <summary>自测**成功**读回计数的机器人数。少于 _degradedSelfTested 就是探针没接上。</summary>
        private int _degradedSelfTestPassed;

        /// <summary>
        /// HUD。HudRoot **不订阅任何事件**, 是纯被动视图 —— 血量/弹药/命中标记/散布/
        /// 复活倒计时全都得由装配层喂。之前这里一直是 null, 于是 16 个喂数据接口
        /// 只被用到 1 个 (AttachMapViews), HUD 上除了模式标签全是空的。
        /// </summary>
        private UI.HudRoot? _hud;

        // _localRespawnTimer / _localAwaitingRespawn 已删除:
        // 复活收敛到模式层后装配层不再计时 (倒计时数据源 =
        // TeamDeathmatch.RespawnCountdown, 见 FeedRespawnCountdown)。
        // 留着不删会变成"两个复活计时器并行"的温床 —— 那正是本轮收敛要消灭的东西。

        /// <summary>
        /// 最近一帧的 dt (秒)。
        /// 单独存一个而不是复用 _attachRetryDelta —— 那个名字说的是"重试节流",
        /// 拿它做通用计时会让人误以为可以随便改它的用途。
        /// </summary>
        private float _lastDelta;

        public RuntimeState State => GameSession.Instance != null ? GameSession.Instance.State : _fallbackState;
        private readonly RuntimeState _fallbackState = new();

        public MapData? Map { get; private set; }
        public Node? ModeNode { get; private set; }
        public readonly List<Combat.UnitBody> Units = new();

        private Combat.UnitBody? _localUnit;
        private bool _started;

        public override void _Ready()
        {
            var session = GameSession.Instance;
            if (session == null)
            {
                GD.PrintErr("[Match] 找不到 GameSession autoload, 无法装配对局");
                return;
            }

            // 【§CY 先清上一局的残留 (§QA #2, P0)】
            //
            // 事件总线是进程级单例 (GameSession.Bus)。上一局的 HudRoot / 探针 / 雷达 / 计分板
            // 都在上面挂了订阅, 场景重载后这些节点已被释放 (C# 包装已 Dispose), 但委托还留在
            // 总线里。第二局 EndMatch → Publish(MatchEndEvent) 时先调到上一局 HudRoot 的
            // ShowMatchResult → ObjectDisposedException 抛出在多播链中间 →
            // 本局 HudRoot 的横幅、OnMatchEnd (4 秒自动重开) 全部被跳过 → 卡死在已结束的对局。
            // ResetForNewMatch 里有 Bus.ClearAll() 但此前全仓库零调用 —— 这里接上:
            // 必须在任何本局订阅之前调 (本函数后面 SetupMode/SetupHud/探针都会重新订阅)。
            // AudioBus 是常驻节点 (autoload 子节点), ResetForNewMatch 内部会让它重新挂上订阅。
            session.ResetForNewMatch();

            var req = session.PendingRequest;

            // -1. 兜底解析根节点。match.tscn 里的 NodePath 导出赋值实测可能不生效
            //     (UnitRoot 拿到 null → SpawnUnits 直接 return → 一个单位都生不出来),
            //     所以这里按名字补一遍。必须在其它步骤之前做。
            EnsureRoots();

            // 0. 鼠标捕获 + 暂停闸门。**必须最先建**:
            //    它一进场景树就把 Input.MouseMode 置为 Captured, 晚于其它步骤的话
            //    会有一段时间光标是可见的, 玩家会看到光标闪一下。
            //    为什么在代码里 new 而不是写进 match.tscn:
            //    这两个节点没有任何需要在编辑器里摆的属性, 用代码建就不需要维护
            //    .tscn 里的 uid / 节点顺序, 少一个合并冲突点。
            SetupInputCapture();

            // 0.5 帧率采样器。**必须早建**: 它要覆盖整个对局的帧分布,
            // 晚建就漏掉开局那几帧 (往往是加载峰值, 最能暴露问题)。
            // 需求写死"普通笔记本稳定 45 FPS, 最低 30", 之前项目里一行帧率测量都没有 ——
            // 这条硬性验收标准根本没法验证。
            SetupPerfSampler();

            // 0.6 音频总线。**必须触碰一次 Instance 才会被创建**。
            //
            // AudioBus 有自举机制 (Bootstrap 会把自己挂到 GameSession 下),
            // 但自举是**懒的** —— 得有人碰 AudioBus.Instance 才触发。
            // 而全仓库之前**没有任何代码碰过它** (只有它自己的注释提到),
            // 于是它从未被实例化: 9 个事件订阅 (WeaponFired/Hit/Damage/Kill/
            // Footstep/Gunshot/BombExploded/Plant/RoundEnd) 全部不存在 ——
            // **整个游戏是完全没有声音的**。
            //
            // 在装配层显式碰一次, 把它确定性地拉起来。
            SetupAudio();

            // 0.7 网络层。主菜单有"启用网络同步原型"复选框, 但 MatchRunner
            // 之前**从不读 req.UseNetwork** —— 玩家勾了不起任何作用。
            // 需求要求"若只做单机必须明确标注并保留网络接口", 所以这里:
            //   · 勾选时: 真正实例化传输层并连上回环, 让消息循环跑起来
            //   · 未勾选: 只建 SnapshotMerger 的离线兜底 (TickOffline), 行为不变
            // 无论哪种情况, 网络层都**在场景树里**, 接口是活的而不是摆设。
            SetupNetwork(session, req);

            // 1. 地图
            //
            // **必须先比对 req.MapId 与 session.Map.Id, 一致才复用。**
            //
            // 原来写的是 `session.Map ?? session.LoadMap(req.MapId)` —— 看起来只是
            // "省一次重复解析"的小优化, 实际是个**静默失效的功能 bug**:
            //
            //   主菜单的 UpdateDesc() 会预载**当前下拉框选中项**的地图做描述,
            //   于是 session.Map 总是"上一次预览过的那张"。玩家把下拉框从
            //   断轨货场改到盐厂回廊再点开始, 请求里写的是 saltworks_arcade,
            //   但 session.Map 非 null (还是 railyard_cut), `??` 直接短路 ——
            //   **玩家选的图被无声丢掉, 永远玩第一张。**
            //
            // 实测日志 (选第 2 张图):
            //   [Game] 地图载入: 断轨货场 (railyard_cut)   ← 菜单预览预载的
            //   [Menu] 开始对局: saltworks_arcade / ...     ← 请求是对的
            //   [World] 地图几何构建完成: railyard_cut      ← 建出来的却是错的
            //
            // 复用只在"确实是同一张图"时才安全, 那样才真的省掉一次 YAML 解析。
            bool sameMap = session.Map != null
                && string.Equals(session.Map.Id, req.MapId, System.StringComparison.Ordinal);

            Map = sameMap ? session.Map : session.LoadMap(req.MapId);
            if (Map == null)
            {
                GD.PrintErr($"[Match] 地图载入失败 (请求 {req.MapId}), 中止装配");
                return;
            }
            if (!string.Equals(Map.Id, req.MapId, System.StringComparison.Ordinal))
            {
                // 走到这里说明 LoadMap 返回了别的图 —— 不该发生, 但要说出来而不是将就用
                GD.PrintErr($"[Match] 警告: 请求 {req.MapId} 但实际载入 {Map.Id}");
            }
            GD.Print($"[Match] 地图: {Map.DisplayName} ({Map.Id}) — " +
                     (sameMap ? "复用菜单预览" : "本次按请求载入"));

            // 2. 世界几何
            BuildWorld(session);

            // 3. 模式规则
            SetupMode(session, req);

            // 3b. 伤害结算管线 (**必须在建单位之前**)
            //
            // 【为什么这一步是必须的 (§BA)】
            // DamagePipeline 是全仓库唯一做"爆头倍率 / 背刺倍率 / 护甲吸收"的地方
            // (UnitBody.cs:91 的 HeadshotMultOf 就在它里面)。
            // 而它**从来没有被实例化过** —— 全仓库零 `new DamagePipeline`,
            // 场景里没挂, autoload 也没有。于是 5 个调用点全部走 `else` 兜底:
            //     if (pipeline != null) pipeline.Apply(in req, target);
            //     else target.ApplyDamage(hit.RawDamage, headshot, ...);   // ← 一直走这条
            //
            // 探针实测 (接上之前):
            //     DamagePipeline.Current = null
            //     躯干扣血 31.0, 爆头扣血 31.0, 比值 **1.00** (weapons.yaml 配的是 3.4)
            //     挨两枪后护甲仍是 100/100  —— 护甲一次都不掉
            //
            // 也就是说: 爆头只是播报里多两个字 + 一声 ding, **伤害完全一样**;
            // HUD 蓝条全程钉在 100。
            //
            // 必须在 SpawnUnits 之前: 单位一造出来就可能被打 (机器人之间也会交火),
            // 晚一步就会有几发伤害走了兜底路径。
            SetupDamagePipeline(session);

            // 4. 单位 (本地玩家 + 机器人)
            SpawnUnits(session, req);

            // 4b. 单位齐了才启动模式规则 (爆破模式要在这一刻发 C4, 见 SetupMode 注释)
            StartModeAfterUnits();

            // 5. HUD / 雷达 / 大地图
            SetupHud(session);

            // 6. 暂停菜单 (放在最后: 它要盖在 HUD 之上)
            SetupPauseMenu(session);

            // 7. 应用画质档位 (玩家的偏好, 见 SettingsPanel 的画质滑块)
            //
            // 【返回 0 时必须报出来】主菜单里改画质时场景还没有灯, 所以那里
            // 会返回 0 —— 那是正常的。但**对局里**返回 0 就说明灯没找到,
            // 玩家以为改了画质其实什么都没变 (§AL3 静默降级)。
            int qualityLevel = World.QualitySettings.CurrentLevel;
            int lights = World.QualitySettings.Apply(this, qualityLevel);
            if (lights == 0)
                GD.PrintErr($"[Match][画质] 档位 {qualityLevel} 应用失败: " +
                            $"场景里一个 Light3D 都没找到 —— 画质设置对本局**无效**");

            _started = true;
            SnapshotBotPositions();

            GD.Print($"[Match] 对局装配完成: 地图 {Map.DisplayName}, 模式 {req.ModeId}, 单位 {Units.Count}");

            // 装配自检: 延迟一点跑, 让第一帧 _Process 先把 HUD 喂上。
            // 只在编辑器/无头调试时输出, 正式游玩不受影响 (它只是打日志)。
            GetTree().CreateTimer(0.6).Timeout += VerifyAssembly;

            // 机器人是否真的在动: 0.6 秒太短 (刚出生可能还没起步), 3 秒更能说明问题
            GetTree().CreateTimer(3.0).Timeout += () => CompareBotMovement();

            // 命中盒自检 (常驻): 每局都验一次"命中盒真的有碰撞形状"。
            //
            // 为什么值得常驻: 命中盒缺形状时**不产生任何 ERROR** ——
            // 机器人照常开火、弹匣照常消耗、装配日志照常打"完成",
            // 只有子弹打不中人。团队竞技 480 秒零死亡就是这么来的 (§AH)。
            AddChild(new HitboxProbe { Name = "HitboxProbe" });
            var whProbe = new MapUI.WallHackProbe
            {
                Name = "WallHackProbe",
                Markers = _markers,
                Radar = _radarView,
                TacticalMap = _tacticalView,
                // 现算, 不存快照: 机器人是中途造的, 建探针这一刻 _bots 还是空的。
                DegradedCounters = () =>
                {
                    var list = new System.Collections.Generic.List<int>(_bots.Count);
                    foreach (var b in _bots)
                        if (b.Perception != null) list.Add(b.Perception.DegradedLosCalls);
                    return list;
                },
            };
            _whProbe = whProbe;
            AddChild(whProbe);

            // 弹道起点自检 (常驻): 每个机器人的真实开火起点必须在它自己身上。
            //
            // 【为什么要单独一条自检, 而不是看比分】§AW 的教训:
            // 曾经用"单局比分合计"当判据, 结果好代码分布 0~6、坏代码 0~2,
            // 两个分布完全重叠 —— 拿随机量判确定性事实, 阈值怎么调都是赌博。
            // 而"开火起点离射手多远"是**几何量**, 与运气无关。
            //
            // §AS 那个 bug (起点被放在敌人身上) 就是这么抓到的。
            var trajProbe = new TrajectoryProbe { Name = "TrajectoryProbe" };
            _trajProbe = trajProbe;
            trajProbe.Attach(session?.Bus);
            AddChild(trajProbe);

            // 降级计数器自测: 逼每个机器人走一次降级判定, 确认探针**读得到**这个计数。
            //
            // 为什么值得为"自检的自检"花这一下:
            // 正常运行下这个计数恒为 0, 于是"0 次降级"这条日志**永远不会区分**
            // "真的没降级" 和 "探针根本没接上、读的是空集合"。这两种情况打出来
            // 一模一样 —— 正是 §AL3 说的"降级你以为一切正常"。
            //
            // 【为什么必须在这里做, 不能放在 AttachBot 里】
            // 装配顺序是 SpawnUnits (建机器人) → SetupHud (建探针)。
            // 放在 AttachBot 里时 _whProbe 还是 null, 自测**一次都没跑成**
            // —— 这条是被 VerifyAssembly 的"0/9 成功"当场抓出来的, 不是读代码看出来的。
            foreach (var b in _bots)
            {
                _degradedSelfTested++;
                if (_whProbe.SelfTestDegradedCounter(b.Perception)) _degradedSelfTestPassed++;
            }

        }

        /// <summary>
        /// 装配自检。
        ///
        /// <para>为什么需要: "编译通过 + 方法存在"不代表功能可用。本轮就抓到过
        /// PlayerController / BotBrain / 雷达 / 标点仓库**全部零实例化**,
        /// 以及 HUD 的 16 个喂数据接口只被用到 1 个 —— 这些都编译得过、
        /// 也不报错, 只有跑起来数一遍才发现。</para>
        ///
        /// <para>所以这里把"应当到位的东西"逐项数一遍并打印, 缺项用 PrintErr 标出。
        /// 无头冒烟测试可以直接读这段输出做断言。</para>
        ///
        /// <para><b>结果必须对外暴露</b> (§BP): 原来这个结论**只进日志**,
        /// 而没有任何测试脚本去读它 —— 于是"打印了结论但没人判它对不对"。
        /// 上面那句"无头冒烟测试可以直接读这段输出"是一句**做不到的承诺**:
        /// GDScript 读不到 C# 的局部变量, 也读不到日志。
        /// 所以这里把缺项列表存成公开属性, 测试才能真的判它。</para>
        /// </summary>
        /// <summary>装配自检的缺项列表。空 = 全部到位。测试断言用 (§BP)。</summary>
        public IReadOnlyList<string> SelfCheckProblems => _selfCheckProblems;

        /// <summary>
        /// 装配自检的缺项**条数**。测试断言用这个而不是列表 (§BP)。
        ///
        /// <para><b>为什么要单独一个 int</b>: <see cref="SelfCheckProblems"/> 是
        /// <c>IReadOnlyList&lt;string&gt;</c>, 而 GDScript 的
        /// <c>obj.get("SelfCheckProblems")</c> 拿到的是 **Variant**,
        /// `raw is Array` 判定**不成立** —— 于是测试侧读到 -1, 断言永远通过。
        /// 这是 PROJECT_MEMORY §8.7 / §8.31 的第三次:
        /// **GDScript 读不到 C# 的集合/自动属性**, 只能读它认得的标量。</para>
        /// </summary>
        public int SelfCheckProblemCount => _selfCheckProblems.Count;

        /// <summary>缺项列表的分号拼接串 (给日志/断言消息用, 标量所以 GDScript 读得到)。</summary>
        public string SelfCheckProblemText => string.Join("; ", _selfCheckProblems);

        private readonly List<string> _selfCheckProblems = new();
        private bool _selfCheckRan;

        /// <summary>自检跑过了吗。没跑过 ≠ 全部通过。</summary>
        public bool SelfCheckRan => _selfCheckRan;

        private void VerifyAssembly()
        {
            var problems = new List<string>();
            _selfCheckProblems.Clear();
            _selfCheckRan = true;

            if (_localUnit == null) problems.Add("本地单位缺失");
            if (_playerCtrl == null) problems.Add("PlayerController 缺失 (玩家不能操作)");
            if (_hud == null) problems.Add("HudRoot 未接线 (HUD 全空)");
            if (_bots.Count == 0) problems.Add("机器人 0 个");
            if (Units.Count == 0) problems.Add("单位 0 个");

            // 降级计数器自测: 做过自测的机器人数必须等于机器人数, 且全部成功读回。
            // 读不到 = "0 次降级" 这条日志是假的 (它分不清"没降级"和"探针没接上")。
            if (_bots.Count > 0)
            {
                if (_whProbe != null) _whProbe.SelfTestBaseline = _degradedSelfTestPassed;
                if (_degradedSelfTested != _bots.Count)
                    problems.Add($"降级计数器自测漏了 {_bots.Count - _degradedSelfTested} 个机器人");
                else if (_degradedSelfTestPassed != _bots.Count)
                    problems.Add($"降级计数器读不到 ({_degradedSelfTestPassed}/{_bots.Count} 成功)");
            }

            // 三个覆盖层 HUD: 它们之前从未被实例化, 挨打没方向提示、没击杀播报、没计分板
            if (_damageIndicator == null) problems.Add("受击方向指示器缺失");
            if (_killFeed == null) problems.Add("击杀播报缺失");
            if (_scoreboard == null) problems.Add("计分板缺失");

            if (_playerCtrl != null)
            {
                if (_playerCtrl.SlotPrimary == null) problems.Add("主武器槽缺失");
                if (_playerCtrl.Current == null) problems.Add("当前武器为空 (玩家手里没枪)");
            }

            if (_hud != null)
            {
                // 活着时复活倒计时必须是负数; 血量/弹药必须已被喂过
                if (_hud.HealthNow <= 0f) problems.Add($"HUD 血量未喂入 ({_hud.HealthNow})");
                if (_hud.ArmorNow <= 0f) problems.Add($"HUD 护甲未喂入 ({_hud.ArmorNow})");
                // 弹药: **-1 是合法值**, 表示"当前武器没有弹药概念" (近战/投掷物)。
                // 只有"既不是 -1、又不大于 0"才是没喂进去 —— 也就是 0 或更小的非 -1 值。
                // 原来写的是 `<= 0`, 玩家一开局切到刀就会误报"弹匣未喂入"。
                if (_hud.MagAmmoNow < -1 || _hud.MagAmmoNow == 0)
                    problems.Add($"HUD 弹匣未喂入 ({_hud.MagAmmoNow})");
                if (_hud.RespawnCountdownNow >= 0f)
                    problems.Add($"HUD 复活倒计时异常 ({_hud.RespawnCountdownNow})");
            }

            // 【配置的上限必须真的落到单位身上 (§BX)】
            //
            // 上面那条 "HUD 血量未喂入" 只查"有没有喂过", 查不出"喂的是不是配置的值" ——
            // max_health 配 150、单位本体还是 100 时, HUD 分母会被
            // SetHealth(body.Health, body.MaxHealth) 覆盖成 100,
            // 于是 HealthNow/MaxNow 全都自洽 (100/100), 那条检查永远通过。
            // 这正是"分裂键"能静默存在这么久的原因。
            //
            // 所以这里直接拿配置值和单位本体的上限对账。
            var cfgP = GameConfig.Current?.Player;
            if (cfgP != null && _localUnit != null)
            {
                if (cfgP.MaxHealth > 0f &&
                    Math.Abs(_localUnit.MaxHealth - cfgP.MaxHealth) > 0.01f)
                    problems.Add($"单位生命上限未取配置 (配置 {cfgP.MaxHealth} / 单位 {_localUnit.MaxHealth})");
                if (cfgP.MaxArmor > 0f &&
                    Math.Abs(_localUnit.MaxArmor - cfgP.MaxArmor) > 0.01f)
                    problems.Add($"单位护甲上限未取配置 (配置 {cfgP.MaxArmor} / 单位 {_localUnit.MaxArmor})");
            }

            // 【命中盒几何必须和瞄准点对得上 (§BZ)】
            //
            // 为什么要在运行时量, 而不是"改代码时记得同步":
            // 命中盒有两份定义 —— scenes/units/unit.tscn (场景) 和
            // MatchRunner.BuildUnitFallback (C#)。§BV 只改了 C# 那份,
            // .tscn 留着旧数字, 于是"哪天 .tscn 实例化成功"就会静默回归:
            // 近距爆头率从 100% 打回 0%, 而代码看起来完全正确。
            //
            // 判据取"躯干上边界必须低于头部**盒下沿**" —— 注意不是低于头部瞄准点。
            //
            // 【为什么第一版判据是错的 (§BZ)】
            // 第一版写的是 `躯干上边界 < 头部瞄准点(1.62)`。用旧几何
            // (高 1.2 / 中心 1.0 ⇒ 上边界 **1.60**) 跑负控实测:
            //     1.60 < 1.62  ->  判"通畅", 不报警
            // 可那正是 §BV 那个 bug 的原始几何, 实测近距爆头率 **0.00%**。
            // 也就是说这条断言**几乎不可能失败** —— 正是 §8.33 说的
            // "永远不可能失败的自检", 比没有检查更糟。
            //
            // 真正的机制是**重叠**: 头盒覆盖 1.49..1.75, 射线从下方打过来时,
            // 只要躯干上边界 ≥ 头盒下沿, 射线就**先**撞躯干表面 —— 瞄得再准也没用。
            // 旧几何 1.60 ≥ 1.49, 重叠 0.11m, 所以 0%。
            // 现几何 1.42 < 1.49, 留 0.07m 暴露区, 所以 100%。
            //
            // 所以判据必须是"两个盒不重叠 + 留余量", 而不是"低于某个点"。
            if (_localUnit != null)
            {
                float bodyTop = HitboxTopOf(_localUnit, "BodyHitbox");
                float headBot = HitboxBottomOf(_localUnit, "HeadHitbox");

                if (bodyTop <= 0f || headBot <= 0f)
                {
                    // 量不到就说明命中盒结构不对 (缺 Area 或缺形状) —— 不能当通过
                    problems.Add($"命中盒量不到 (躯干上边界 {bodyTop:0.###} / 头盒下沿 {headBot:0.###})");
                }
                else if (bodyTop >= headBot)
                {
                    problems.Add($"躯干命中盒({bodyTop:0.###}) 与头盒({headBot:0.###}) 重叠 " +
                                 $"{bodyTop - headBot:0.###}m —— 近距瞄头会被躯干挡住, 爆头率归零 (§BV)");
                }
                else
                {
                    float gap = headBot - bodyTop;
                    if (gap < 0.05f)
                        problems.Add($"躯干与头盒只留 {gap:0.###}m 暴露区, 太薄 " +
                                     $"(要求 ≥ 0.05m) —— 散布一大就被躯干吃掉");
                    else
                        GD.Print($"[Match][自检] 命中盒几何: 躯干上边界 {bodyTop:0.###} / " +
                                 $"头盒下沿 {headBot:0.###} / 暴露区 {gap:0.###}m (爆头链路通畅)");
                }
            }

            if (problems.Count == 0)
            {
                GD.Print($"[Match][自检] 全部通过: 单位 {Units.Count} / 机器人 {_bots.Count} / " +
                         $"控制器已建 / HUD 已喂 (血 {_hud!.HealthNow} 甲 {_hud.ArmorNow} " +
                         $"弹匣 {_hud.MagAmmoNow})");
            }
            else
            {
                GD.PrintErr($"[Match][自检] {problems.Count} 项未到位: " +
                            string.Join("; ", problems));
            }

            // 把结论交给测试判 (§BP)。打印只是给人看的, 判据要能被读到。
            _selfCheckProblems.AddRange(problems);

            // 事件链路统计: 这几个事件之前**全仓库零发布**, 一批功能因此断链
            // (枪声情报 / 命中标记 / 雷达声音波纹 / 方位音频)。
            // 这里直接发一个探针事件, 看订阅方有没有真的收到 —— 比"看画面上有没有波纹"可靠。
            ProbeEventChain();

            // 性能报告: **不在这里打**。
            //
            // 之前在这里调 PerfTimer.PrintReport(), 但自检是装配后 0.6 秒跑的,
            // 那时雷达一次都还没画过 —— 打出来永远是"无分项数据", 白打。
            // 分项报告改由 perf 测试场景在采样结束时调 (见 tests/SmokeTest/perf.gd)。
        }

        /// <summary>装配自检的探针事件计数用: 记录机器人开局位置, 稍后比较是否移动过。</summary>
        private readonly Dictionary<int, Vector3> _botStartPos = new();

        /// <summary>
        /// 量某个命中盒的**世界最高 y** (躯干上边界)。找不到或没形状返回 0。
        ///
        /// <para>为什么必须实算而不是读配置常量: 命中盒有 .tscn 与 C# 两份定义,
        /// 只有"从实际挂上去的节点量出来"才能同时覆盖两条路径。</para>
        /// </summary>
        private static float HitboxTopOf(Node3D body, string areaName)
        {
            Node? area = body.GetNodeOrNull(areaName);
            if (area == null) return 0f;

            float top = float.NegativeInfinity;
            foreach (Node c in area.GetChildren())
            {
                if (c is not CollisionShape3D cs || cs.Shape == null) continue;
                if (cs.Shape is not BoxShape3D box) continue;

                // 盒的世界变换中心 + 半高 = 上边界
                Vector3 worldCenter = cs.GlobalPosition;
                top = MathF.Max(top, worldCenter.Y + box.Size.Y * 0.5f);
            }
            return top == float.NegativeInfinity ? 0f : top;
        }

        /// <summary>量某个命中盒的**世界最低 y** (头盒下沿)。找不到或没形状返回 0。</summary>
        private static float HitboxBottomOf(Node3D body, string areaName)
        {
            Node? area = body.GetNodeOrNull(areaName);
            if (area == null) return 0f;

            float bot = float.PositiveInfinity;
            foreach (Node c in area.GetChildren())
            {
                if (c is not CollisionShape3D cs || cs.Shape == null) continue;
                if (cs.Shape is not BoxShape3D box) continue;

                bot = MathF.Min(bot, cs.GlobalPosition.Y - box.Size.Y * 0.5f);
            }
            return bot == float.PositiveInfinity ? 0f : bot;
        }

        /// <summary>
        /// 记录机器人开局位置 (装配完成时调)。稍后 CompareBotMovement 用它判断
        /// "机器人到底动没动" —— 光看"装配成功"看不出机器人在原地站桩。
        /// </summary>
        private void SnapshotBotPositions()
        {
            _botStartPos.Clear();
            foreach (var b in _bots)
            {
                if (b?.Body == null) continue;
                _botStartPos[b.Body.UnitId] = b.Body.GlobalPosition;
            }
        }

        /// <summary>
        /// 比较机器人是否真的移动过。位移为 0 说明它没拿到巡逻路线或在站桩。
        /// </summary>
        private void CompareBotMovement(float minMovedMeters = 0.5f)
        {
            if (_botStartPos.Count == 0) return;

            int moved = 0, total = 0;
            float maxMove = 0f;

            foreach (var b in _bots)
            {
                if (b?.Body == null) continue;
                if (!_botStartPos.TryGetValue(b.Body.UnitId, out var start)) continue;

                total++;
                float d = b.Body.GlobalPosition.DistanceTo(start);
                if (d > maxMove) maxMove = d;
                if (d > minMovedMeters) moved++;
            }

            if (total == 0) return;

            GD.Print($"[Match][自检] 机器人移动: {moved}/{total} 个超过 {minMovedMeters}m, " +
                     $"最大位移 {maxMove:F1}m");

            // 掉图统计: 有保护时这个数应该很小且每个单位都被拉回来了
            int falls = 0;
            foreach (var u in Units) falls += u.VoidFalls;
            GD.Print($"[Match][自检] 掉图次数累计: {falls} " +
                     $"(有保护 → 已自动拉回出生点, 不判死不扣分)");

            if (moved == 0)
                GD.PrintErr("[Match][自检] **没有任何机器人移动** —— " +
                            "检查 Spawn/巡逻路线是否建起来 (见 ISSUES_LOG §Q)");
        }
        ///
        /// <para>为什么需要: "方法写好了"和"事件真的送到订阅方了"是两件事。
        /// 之前就出现过 WeaponFiredEvent / HitEvent / KillEvent / FootstepEvent /
        /// GunshotEvent 多个事件零发布, 编译全绿、也不报错, 只有发探针才知道通没通。</para>
        ///
        /// <para>探针发的事件**只进 EventBus, 不产生任何伤害/计分**, 所以不影响对局。
        /// 每条都数一遍"订阅方有没有反应"。</para>
        /// </summary>
        private void ProbeEventChain()
        {
            var session = GameSession.Instance;
            if (session == null) return;
            if (Map == null) return;

            var results = new List<string>();

            // ---- 1. 枪声 → 雷达声音波纹 ----
            int before = _markers?.Pings.Count ?? -1;
            Vector2 c = Map.Bounds.GetCenter();
            Vector3 pos = MapData.TopDownToWorld(c.X, c.Y, 1.5f);

            session.Bus.Publish(new Game.GunshotEvent
            {
                UnitId = -1,                    // 探针: 不属于任何单位
                Team = Team.None,
                Position = pos,
                Loudness01 = 0.5f,
                WeaponId = "probe",
            });

            int after = _markers?.Pings.Count ?? -1;
            results.Add(after > before
                ? $"枪声→雷达波纹 +{after - before}"
                : "枪声→雷达波纹 **未通**");

            // ---- 2. 击杀 → 订阅方计数 ----
            // KillFeed / Scoreboard / AudioBus 三方都订阅 Bus.Kill。
            // 这里只用自己临时挂的计数器验证"事件发得出去、有人接",
            // 不依赖那三个 UI 的内部状态 (它们是 internal, 拿不到)。
            int killSeen = 0;
            void OnProbeKill(Game.KillEvent e) { if (e.VictimUnitId == -12345) killSeen++; }
            session.Bus.Kill += OnProbeKill;

            session.Bus.Publish(new Game.KillEvent
            {
                AttackerUnitId = -2,
                VictimUnitId = -12345,          // 哨兵 id: 只用于探针识别
                AttackerTeam = Team.Red,
                VictimTeam = Team.Blue,
                Headshot = true,
                WeaponId = "probe",
                Distance = -1f,
                TeamKill = false,
            });

            session.Bus.Kill -= OnProbeKill;    // 用完立刻退订, 别留探针在总线上
            results.Add(killSeen > 0 ? "击杀→订阅方 已收到" : "击杀→订阅方 **未通**");

            // ---- 3. 音频: 波形合成是否可用 ----
            // headless 下没有声卡, 播不出声, 但**波形合成是纯计算** ——
            // 合成不出波形说明音频链真的有毛病, 与声卡无关。
            results.Add(ProbeAudio());

            // ---- 5. 网络传输层: 回环能否连上 ----
            // 直接在自检里试连一次回环, 不依赖主菜单勾选 ——
            // 这样无论玩家勾没勾, 都能确认"网络接口是活的"。
            results.Add(ProbeLoopback());

            // ---- 6. 击杀播报: Feed 文本发得出去吗 ----
            // KillFeed 订阅 Kill + Feed 两个事件。Kill 上面已经验过,
            // 这里验 Feed (模式层的回合/持包/交火播报都走它)。
            results.Add(ProbeFeed());

            // ---- 7. 模型资产: 有真模型还是灰盒 ----
            // 现在全是程序化灰盒 (BoxMesh 盒子)。这**不是错误**, 但必须能被看见 ——
            // "以为是真模型其实还是灰盒"和"灰盒却没人知道"一样糟糕。
            results.Add(ProbeModels());

            // ---- 4. 受击方向指示器: DamageEvent 发得出去吗 ----
            // MatchMode.PublishDamageEvent 负责发, DamageIndicator 负责收。
            // 两头之前一个没人发、一个没人建, 现在都接上了, 用探针确认闭环。
            results.Add(ProbeDamageIndicator());

            // ---- 8. 爆破模式: C4 状态有没有真的写进 RuntimeState ----
            // 只在爆破模式下加这一条。团队竞技没有 C4, 不该报。
            if (ModeNode is Modes.Demolition)
                results.Add(ProbeBombState());

            GD.Print($"[Match][自检] 事件链路: {string.Join(" / ", results)}");
        }

        /// <summary>
        /// 探测爆破模式的 C4 状态是否真的落在 <see cref="RuntimeState"/> 上。
        ///
        /// <para><b>为什么要单独探这个</b>: 雷达与小地图上的 C4 标记读的是
        /// <c>State.Bomb</c>, 不是 Demolition 实例的私有字段。所以"模式内部
        /// 算对了"和"玩家能在雷达上看到"是两件事 —— 中间隔着一层写入。
        /// 那一层断了的话, 游戏逻辑全对, 但玩家永远看不到包在哪。</para>
        ///
        /// <para>为什么不能在 GDScript 测试里验: <see cref="RuntimeState"/> 不是
        /// Godot 对象 (<c>sealed class</c>, 不继承 Node), GDScript 的
        /// <c>obj.get("Prop")</c> 只认 Godot 属性系统, 读 C# 自动属性一律返回
        /// null。踩过 —— 报出来的"State 为 null"是**测试写法的假象**, 不是产品 bug。</para>
        /// </summary>
        private string ProbeBombState()
        {
            if (ModeNode is not Modes.Demolition demo)
                return "C4→跳过";

            var bomb = State?.Bomb;
            if (bomb == null)
                return "C4→**State.Bomb 为 null** (雷达无法显示)";

            int carrier = bomb.CarrierUnitId;
            string where = demo.Phase switch
            {
                Modes.DemolitionPhase.PreRound => "准备阶段",
                Modes.DemolitionPhase.Live => "交火中",
                Modes.DemolitionPhase.Planted => "**已下包**",
                Modes.DemolitionPhase.RoundEnd => "回合结束",
                _ => demo.Phase.ToString(),
            };

            string carry = carrier >= 0
                ? $"持包者 单位{carrier}"
                : "无持包者";

            // 准备/交火阶段 C4 必须有持有者; 已下包后 carrier 允许为 -1
            bool suspicious = carrier < 0
                && demo.Phase != Modes.DemolitionPhase.Planted
                && demo.Phase != Modes.DemolitionPhase.RoundEnd;

            return suspicious
                ? $"C4→**{where}, {carry}** (该阶段 C4 应有持有者, 疑似掉链)"
                : $"C4→{where}, {carry}, 回合 {demo.CurrentRound}";
        }

        /// <summary>
        /// 探测模型资产状态: 有真模型还是退回灰盒。
        ///
        /// <para>报三件事: 各类别下**实际存在**多少模型、本局加载成功几个、
        /// 解析失败几个。全 0 就说明还是纯灰盒 —— 这不是错误, 但要让人一眼看见,
        /// 否则会误以为"画面上有东西就是模型做好了"。</para>
        /// </summary>
        private string ProbeModels()
        {
            var chars = World.ModelLibrary.ListAvailable("character");
            var props = World.ModelLibrary.ListAvailable("prop");
            var weapons = World.ModelLibrary.ListAvailable("weapon");

            int loaded = World.ModelLibrary.LoadedCount;
            int missing = World.ModelLibrary.MissingCount;

            if (chars.Count == 0 && props.Count == 0 && weapons.Count == 0)
                return "模型→**仍是灰盒** (assets/models/ 下没有任何 .glb/.gltf/.fbx)";

            string detail = $"角色 {chars.Count} / 道具 {props.Count} / 武器 {weapons.Count}";
            if (missing > 0)
            {
                // 光报"缺 5 个"对修模型的人没用 —— 要报**缺的是哪几个**
                // (id 就是 assets/models/README.md 命名约定里的文件名)。
                var ids = World.ModelLibrary.MissingIds;
                string list = ids.Count > 0 ? string.Join(", ", ids) : "?";
                detail += $", 本局缺失 {missing} 个 (已退回灰盒): {list}";
            }

            return $"模型→已加载 {loaded} 个 ({detail})";
        }

        /// <summary>
        /// 探测击杀播报的 Feed 通道。
        ///
        /// <para>KillFeed 订阅两个事件: Kill (结构化击杀) 和 Feed (纯文本播报)。
        /// Kill 已在上面的探针验过, 这里验 Feed —— 模式层的回合/持包/交火播报全走它。</para>
        /// </summary>
        private string ProbeFeed()
        {
            var session = GameSession.Instance;
            if (session == null) return "播报→Bus **缺失**";
            if (_killFeed == null) return "播报→组件 **未创建**";

            int seen = 0;
            void OnProbeFeed(string msg) { if (msg == "__probe__") seen++; }
            session.Bus.Feed += OnProbeFeed;

            session.Bus.PublishFeed("__probe__");
            session.Bus.Feed -= OnProbeFeed;

            return seen > 0 ? "播报→Feed 已收到" : "播报→Feed **未通**";
        }

        /// <summary>
        /// 探测回环传输层能否连上。
        ///
        /// <para>用一个**临时**实例试连, 连上立刻关掉 —— 不动对局里那个
        /// (那个是否创建取决于玩家的勾选)。</para>
        ///
        /// <para><b>它只验传输层</b>。§AQ4 查过: <c>NetTransport.OnPacket</c>
        /// 全仓库**零订阅者**, <c>SnapshotMerger.ApplySnapshot</c> /
        /// <c>AntiCheatHooks.ValidateShot</c> 也**零调用方** ——
        /// 也就是说快照合并、事件合并、反作弊三段管线整段没接线。
        /// 所以这条结果**不能**读成"联机功能可用", 文案里已写明。</para>
        /// </summary>
        private string ProbeLoopback()
        {
            var t = new Net.LocalLoopbackTransport { Name = "LoopbackProbe" };
            AddChild(t);

            bool ok = t.Connect("127.0.0.1", Net.NetTransport.DefaultPort);

            if (ok)
            {
                t.Close();
                t.QueueFree();
                return "网络→回环 可连接 (仅传输层; 快照/反作弊管线未接线)";
            }

            t.QueueFree();
            return "网络→回环 **连接失败**";
        }

        /// <summary>
        /// 探测受击方向指示器链路。
        ///
        /// <para>发一个**指向虚拟受害者**的 DamageEvent (哨兵 id, 不是真单位),
        /// 看订阅方有没有收到。DamageIndicator 只处理"打在自己身上"的伤害,
        /// 所以这里只验证"事件发得出去且有人接", 不验证画面。</para>
        /// </summary>
        private string ProbeDamageIndicator()
        {
            var session = GameSession.Instance;
            if (session == null) return "受击指示→Bus **缺失**";
            if (_damageIndicator == null) return "受击指示→组件 **未创建**";

            int seen = 0;
            void OnProbeDamage(Game.DamageEvent e)
            {
                if (e.VictimUnitId == -54321) seen++;
            }
            session.Bus.Damage += OnProbeDamage;

            session.Bus.Publish(new Game.DamageEvent
            {
                VictimUnitId = -54321,        // 哨兵: 探针专用, 不是真单位
                AttackerUnitId = -2,
                Amount = 1f,
                Headshot = false,
                SourcePosition = new Vector3(0f, 0f, 0f),
            });

            session.Bus.Damage -= OnProbeDamage;
            return seen > 0 ? "受击指示→订阅方 已收到" : "受击指示→订阅方 **未通**";
        }

        /// <summary>
        /// 探测音频合成链。返回一句可打印的结论。
        ///
        /// <para>验三件事: 1) AudioBus 实例存在; 2) 声音表非空;
        /// 3) 能给一把真实武器合成出波形 (且波形非空)。</para>
        /// </summary>
        private string ProbeAudio()
        {
            if (Audio.AudioBus.Instance == null)
                return "音频→AudioBus **缺失**";

            var sets = new List<string>(Audio.AudioSynth.KnownSoundSets);
            if (sets.Count == 0)
                return "音频→声音表 **为空**";

            // 用本地玩家的当前武器试一把; 拿不到就用表里第一个 sound_set
            string? weaponId = null;
            if (_localUnit != null)
            {
                foreach (Node n in _localUnit.GetChildren())
                {
                    if (n is Combat.WeaponInstance w && w.Def != null) { weaponId = w.Def.Id; break; }
                    foreach (Node c in n.GetChildren())
                        if (c is Combat.WeaponInstance w2 && w2.Def != null)
                        { weaponId = w2.Def.Id; break; }
                    if (weaponId != null) break;
                }
            }

            var wav = weaponId != null
                ? Audio.AudioSynth.GunshotForWeapon(weaponId)
                : Audio.AudioSynth.GunshotForSoundSet(sets[0]);

            if (wav == null)
                return $"音频→波形合成 **失败** (武器 {weaponId ?? sets[0]})";

            return $"音频→波形 OK ({sets.Count} 种音色, 试 {weaponId ?? sets[0]})";
        }

        /// <summary>
        /// 标点仓库 (雷达与大地图共用)。装配时创建, 这里留一份引用供自检数波纹。
        /// </summary>
        private MapUI.MapMarkerStore? _markers;

        // 雷达与大地图的引用: 只为"数据同源"自检服务 (§8.2 第 1/2 项)。
        // 装配层手上本来就有这两个对象, 存一份比让自检去树里找可靠 ——
        // GetTree().Root.GetChildren(true) 不递归 (§Z1 踩过)。
        private MapUI.RadarView? _radarView;
        private MapUI.TacticalMapView? _tacticalView;

        // ------------------------------------------------------------------

        /// <summary>
        /// 建鼠标捕获节点。它必须挂在 MatchRunner 直接子级, 这样
        /// <c>ProcessMode = Always</c> 不会被别的节点的冻结状态传染。
        /// </summary>
        /// <summary>
        /// 拉起音频总线。
        ///
        /// <para>AudioBus 的自举是**懒的**: 只有第一次访问 <c>AudioBus.Instance</c>
        /// 才会真的 new 出来并挂到 GameSession 下。全仓库之前没有任何代码访问过它,
        /// 所以它从未存在 —— 9 个音效事件订阅全部落空, 游戏完全无声。</para>
        ///
        /// <para>这里显式访问一次把它确定性地拉起来。返回 null 时打错误日志
        /// (而不是静默继续) —— "没声音"这种事必须能被看见。</para>
        /// </summary>
        private void SetupAudio()
        {
            var bus = Audio.AudioBus.Instance;
            if (bus == null)
            {
                GD.PrintErr("[Match] AudioBus 拉起失败 —— 本局将**没有声音** " +
                            "(检查 GameSession 是否已在场景树中)");
                return;
            }

            GD.Print($"[Match] 音频总线已就绪 (主音量 {bus.MasterVolume:F2}, " +
                     $"音效 {bus.SfxVolume:F2})");
        }

        /// <summary>网络传输层 (勾选"启用网络同步"时创建)。</summary>
        private Net.NetTransport? _net;

        /// <summary>帧率采样器 (由 SetupPerfSampler 创建)。</summary>
        private Perf.FrameRateSampler? _perf;

        /// <summary>快照合并器 (总是创建; 单机走 TickOffline)。</summary>
        private Net.SnapshotMerger? _merger;

        /// <summary>延迟补偿 (总是创建; 单机下不生效但接口就位)。</summary>
        private Net.LagCompensation? _lag;

        /// <summary>
        /// 装配网络层。
        ///
        /// <para><b>为什么必须接</b>: 主菜单有"启用网络同步原型"复选框,
        /// 但 MatchRunner 之前**从不读 req.UseNetwork** —— 玩家勾了不起任何作用。
        /// 需求写的是"若只做单机, 必须明确标注并保留网络接口",
        /// 一个**假的勾选框**比没有勾选框更糟: 它承诺了一个不存在的功能。</para>
        ///
        /// <para>分层处理:</para>
        /// <list type="bullet">
        /// <item><b>总是建</b>: SnapshotMerger / LagCompensation / AntiCheatHooks。
        /// 单机下 SnapshotMerger 走 <c>TickOffline</c> (只刷新最后更新时间, 不改位置),
        /// 所以行为与之前完全一致, 但接口是活的。</item>
        /// <item><b>勾选时才建</b>: LocalLoopbackTransport 并 Connect。
        /// 这是"回环模式" —— 消息在自己身上往返, 用来验证协议链路, 不是真联机。</item>
        /// </list>
        /// </summary>
        private void SetupNetwork(GameSession session, MatchRequest req)
        {
            // ---- 总是建: 三个单机下也就位的服务 ----
            _merger = new Net.SnapshotMerger { Name = "SnapshotMerger" };
            AddChild(_merger);

            _lag = new Net.LagCompensation { Name = "LagCompensation" };
            AddChild(_lag);
            _lag.SetRegisteredUnits(Units);

            // 注意: AntiCheatHooks 是**静态工具类** (不是 Node), 不需要实例化。
            // 它的开关是静态属性 (EnforcePolicy / LogViolations), 由需要时直接设。
            // 单机原型下保持默认: 不强制 (EnforcePolicy=false), 但记录 (LogViolations=true)。

            // ---- 勾选了才建传输层 ----
            if (!req.UseNetwork)
            {
                GD.Print("[Match] 网络: 单机模式 (SnapshotMerger 走 TickOffline, 接口已就位)");
                return;
            }

            var transport = new Net.LocalLoopbackTransport { Name = "LoopbackTransport" };
            AddChild(transport);

            bool ok = transport.Connect("127.0.0.1", Net.NetTransport.DefaultPort);
            if (!ok)
            {
                GD.PrintErr("[Match] 网络: 回环连接失败 —— 本局按单机继续跑 " +
                            "(传输层仍在场景树里, 不影响其它功能)");
                _net = transport;
                return;
            }

            _net = transport;
            GD.Print($"[Match] 网络: 回环模式已连接 ({transport.Endpoint}) —— " +
                     $"这是协议链路自检, **不是真联机**");
        }

        /// <summary>
        /// 建帧率采样器。
        ///
        /// <para>为什么需要: 需求写死"普通笔记本稳定 45 FPS, 最低 30",
        /// 但项目里之前**一行帧率测量代码都没有** —— 硬性验收标准无法验证。
        /// 采样器每 3 秒输出一次"平均/最差/最长帧/掉帧占比",
        /// 并在低于 30 底线时用 PrintErr 标出。</para>
        /// </summary>
        private void SetupPerfSampler()
        {
            var sampler = new Perf.FrameRateSampler { Name = "FrameRateSampler" };
            AddChild(sampler);
            _perf = sampler;
        }

        private void SetupInputCapture()
        {
            var cap = new Player.InputCapture { Name = "InputCapture" };
            AddChild(cap);
            Input = cap;
        }

        /// <summary>
        /// 建暂停菜单。必须在 HUD 所在的 CanvasLayer 之上 —— 这里新建一个
        /// 独立的 CanvasLayer 并抬高 layer, 避免和 HudRoot 抢 Z 顺序。
        /// </summary>
        private void SetupPauseMenu(GameSession session)
        {
            var layer = new CanvasLayer { Name = "PauseLayer", Layer = 50 };
            AddChild(layer);

            var menu = new UI.PauseMenu { Name = "PauseMenu" };

            // 先接线再 AddChild: PauseMenu._Ready 会订阅 InputCapture.PauseChanged,
            // 若反过来 (先 AddChild 后接线) 就订阅不上, ESC 菜单永远不弹。
            menu.SetCapture(Input);
            layer.AddChild(menu);
            PauseMenu = menu;

            // 把模式节点登记为"暂停时要冻住"的对象
            if (ModeNode != null) Input?.RegisterFreezable(ModeNode);

            // 【单位根也要冻 —— 否则暂停时机器人还在跑、还在开枪 (§CK)】
            //
            // 原来只登记了 ModeNode (模式层的计分/回合计时) —— 可机器人 (BotBrain)
            // 挂在 UnitRoot/unit_N 下面, 它们的 _Process/_PhysicsProcess 照常跑:
            // 暂停时玩家站着不动, 对面 9 个机器人继续走过来把玩家打死。
            // 实测 (审计): ESC 暂停后 UnitRoot 下节点 ProcessMode 仍是 Inherit。
            //
            // UnitRoot 的子树里还有 PlayerController —— 一并被冻住正好 (暂停时
            // 玩家本来也不该能动; 且 InputCapture 那边还会另外关 InputEnabled)。
            // 恢复时 FreezeWorld(false) 把它设回 Inherit。
            if (UnitRoot != null) Input?.RegisterFreezable(UnitRoot);

            _ = session;

            // 把本地玩家控制器接到暂停闸门上。
            // 注意: 当前 scenes/units/unit.tscn 只挂了 UnitBody, **还没有** PlayerController 节点,
            // 所以现在这次探测大概率找不到, Input.HasController 会是 false,
            // 暂停就只释放鼠标而不阻断移动。这是**故意保留的可诊断降级**:
            // 等 PlayerController 真的被装配进单位场景后, 下面的懒重试会自动接上,
            // 不需要再改这个文件。硬造一个控制器出来不属于本轮范围。
            TryAttachController();
        }

        /// <summary>
        /// 在场景树里找 PlayerController 并接到暂停闸门。
        /// 没找到时保持"未接线"状态, 由 <see cref="_Process"/> 懒重试。
        /// </summary>
        private void TryAttachController()
        {
            // 退避: 全树递归遍历不便宜, 而"没接上"是常态 (装配层还没建控制器)。
            // 每 0.5 秒试一次足够, 不必每帧扫。
            // _Process 的 delta 是 double, 累加器是 float —— 必须显式转, 否则 CS0266。
            _attachRetryElapsed += (float)_attachRetryDelta;
            if (_attachRetryElapsed < AttachRetryInterval) return;
            _attachRetryElapsed = 0f;

            var cap = Input;
            if (cap == null || cap.HasController) return;

            var tree = GetTree();
            if (tree == null) return;

            // 【不要靠 GetTree().Root.GetChildren(true) 找控制器】
            //
            // 实测诊断: 那个调用**只返回 3 个节点**, PlayerController 一个都没匹配到 ——
            // 递归标志没有真正下探到单位那一层。于是 HasController 永远是 false,
            // 扫描每 0.5 秒白跑一次, **暂停闸门从未接上**:
            //
            //   日志里从来没有 "[Match] 已把 PlayerController 接到暂停闸门"
            //
            // 后果: 暂停只停 HUD 与相机, **玩家还能移动/开火/切枪**。
            // InputCapture 那段注释写的"暂停将不阻断玩家移动/开火"警告
            // 其实一直在发生, 只是没人看见 —— 因为警告要等 AttachController
            // 被调用才会打, 而它从来没被调用过。
            //
            // 正确路径: PlayerController 是 UnitBody 的子节点, 而单位都在 "units" 组里。
            // 组是 MatchRunner 自己维护的权威列表, 直接遍历它, 不做全树递归。
            foreach (Node u in GetTree().GetNodesInGroup("units"))
            {
                foreach (Node c in u.GetChildren())
                {
                    if (c is not Player.PlayerController pc) continue;
                    cap.AttachController(pc);
                    GD.Print($"[Match] 已把 {pc.Name} 接到暂停闸门 " +
                             $"(单位 {u.Name}, InputEnabled={pc.InputEnabled})");
                    return;
                }
            }

        }

        /// <summary>
        /// 兜底解析 WorldRoot / UnitRoot / HudRoot。
        ///
        /// <para>为什么需要: match.tscn 里虽然写了 <c>UnitRoot = NodePath("UnitRoot")</c>
        /// 这样的导出赋值, 但实测运行时拿到的是 null (导出赋值在某些加载路径下不生效),
        /// 结果 SpawnUnits 第一行就 return, 整局一个单位都没有 —— 而且不报任何错,
        /// 只有一句"对局装配完成: 单位 0", 极难定位。</para>
        ///
        /// <para>兜底策略: 导出值为 null 时, 按 match.tscn 里的节点名找一遍。
        /// 找到就用, 找不到就报错 (而不是静默继续)。</para>
        /// </summary>
        private void EnsureRoots()
        {
            if (WorldRoot == null)
                WorldRoot = GetNodeOrNull<Node3D>("WorldRoot");

            if (UnitRoot == null)
                UnitRoot = GetNodeOrNull<Node>("UnitRoot");

            if (HudRoot == null)
                HudRoot = GetNodeOrNull<Node>("HudLayer/HudRoot");

            // HudRoot 必须是 UI.HudRoot 实例, 不能是裸 Control。
            //
            // match.tscn 里的 HudRoot 节点**没有挂 HudRoot.cs 脚本** (实测: 文件里
            // grep 不到 HudRoot.cs), 于是拿到的是一个普通 Control,
            // `HudRoot is UI.HudRoot` 判定失败 → _hud 一直是 null →
            // 准星/血量/弹药/命中标记/击杀播报**全都不存在**。
            //
            // 为什么不在 .tscn 里补脚本: 本轮已经查明"在无头/未经编辑器导入的环境里,
            // .tscn 内联 path 引用的 C# 脚本挂不上" (见 ISSUES_LOG §M8),
            // 补了也不可靠。所以这里直接 C# 创建并挂到同一个位置。
            if (HudRoot is UI.HudRoot)
                return;

            var layer = GetNodeOrNull<Node>("HudLayer") ?? this;

            // 【先把占位符改名, 否则新 HudRoot 拿不到 "HudRoot" 这个名字 (§CH)】
            //
            // Godot 的 AddChild 遇到同名兄弟节点时, 会把**新节点**自动改名成
            // `@Control@44` 这种。占位符此刻还在树上 (QueueFree 是延迟的), 名字正是
            // "HudRoot" —— 于是我们 new 出来的 HudRoot 被改名了:
            //   实测 (shot.tscn 的树转储): `@Control@44 (Control)` 才是 HudRoot。
            // 后果: `GetNodeOrNull("HudLayer/HudRoot")` 再也找不到它,
            // `find_child("HudRoot")` 也返回 null —— 找 HUD 只能靠 MatchRunner.HudRoot 属性。
            // 这本身不致命, 但会让"按名字找 HUD"的代码 (测试/调试) 静默拿到 null。
            var placeholder = GetNodeOrNull<Node>("HudLayer/HudRoot");
            if (placeholder != null) placeholder.Name = "HudRootPlaceholder";

            var hud = new UI.HudRoot { Name = "HudRoot" };
            layer.AddChild(hud);

            // 把原来那个裸 Control 的**子节点迁过来**再丢弃它。
            //
            // 之前直接 QueueFree 掉裸 Control, 连带把它的子节点 RadarHost /
            // TacticalMapHost 一起带走了 —— 于是 SetupHud 里
            // FindHost("RadarHost") 返回 null, 雷达和大地图**根本没被挂进场景树**,
            // RadarView._Process 一次都不执行 (实测: 诊断计数为 0)。
            // 后果: 雷达不旋转、缩放键无效、每帧重绘请求也发不出来 —— 是个静止的空壳。
            if (placeholder != null && placeholder != hud)
            {
                foreach (Node child in placeholder.GetChildren())
                {
                    // remove_child 会把它从原父节点摘下 (不销毁), 再挂到新 HudRoot 下
                    placeholder.RemoveChild(child);
                    hud.AddChild(child);
                    GD.Print($"[Match] 已把 HUD 宿主控件 {child.Name} 迁移到新建的 HudRoot 下");
                }
                placeholder.QueueFree();
            }

            HudRoot = hud;
            GD.Print("[Match] HudRoot 是裸 Control, 已由装配层改建为 UI.HudRoot");

            if (WorldRoot == null || UnitRoot == null)
                GD.PrintErr($"[Match] 根节点缺失: WorldRoot={(WorldRoot != null ? "ok" : "null")} " +
                            $"UnitRoot={(UnitRoot != null ? "ok" : "null")} —— 检查 match.tscn 的节点名");
        }

        private void BuildWorld(GameSession session)
        {
            if (Map == null || WorldRoot == null) return;

            var mats = new World.MapMaterialLibrary();
            mats.Load();
            var geo = World.MapBuilder.Build(Map, mats);
            geo.Name = "MapGeometry";
            WorldRoot.AddChild(geo);
        }

        /// <summary>
        /// 建伤害结算管线。
        ///
        /// <para><b>它是爆头倍率 / 背刺倍率 / 护甲吸收的唯一实现</b>
        /// (见 §BA)。之前全仓库零实例化, 那些配置全都没生效。</para>
        ///
        /// <para>参数从 config 读, 不写死 —— 与其余系统一致 (所有参数配置驱动)。</para>
        /// </summary>
        private void SetupDamagePipeline(GameSession session)
        {
            // 已经有了就不重建 (切图重开会走这里)
            if (Combat.DamagePipeline.Current != null) return;

            var pipe = new Combat.DamagePipeline { Name = "DamagePipeline" };
            AddChild(pipe);      // _EnterTree 里会把 Current 指向自己

            var cfg = session.Config;
            if (cfg != null)
            {
                pipe.ArmorCapPerHit = cfg.Player.ArmorCapPerHit;
                GD.Print($"[Match][伤害] 管线已接上: 护甲单次上限比例 {pipe.ArmorCapPerHit} " +
                         $"(此前 Current=null, 爆头倍率与护甲吸收全部未生效)");
            }
            else
            {
                // 拿不到 config = 用 [Export] 默认值。这是降级, 必须留痕 (§AL3)。
                GD.PrintErr("[Match][伤害] 管线已接上, 但拿不到 GameConfig —— " +
                            "护甲参数用的是代码默认值");
            }
        }

        private void SetupMode(GameSession session, MatchRequest req)
        {
            Modes.MatchMode? mode = req.ModeId switch
            {
                "demolition" => new Modes.Demolition(),
                _ => new Modes.TeamDeathmatch(),
            };

            if (mode == null) return;

            mode.Name = "MatchMode";

            // **Attach 必须在 AddChild 之前。**
            //
            // AddChild 会立刻触发子节点的 _Ready → 派发到 OnStart()。
            // 原来先 AddChild 再 Attach, 于是 OnStart 跑的时候 State / Map / Config
            // 都还没设上 —— 模式是在"什么都没有"的状态下开局的。
            mode.Attach(session.State, Map!, session.Config);

            AddChild(mode);
            ModeNode = mode;

            // **Start() 必须推迟到单位建好之后**, 不能在 SetupMode 里直接调。
            //
            // 装配顺序是: 世界 → **模式** → 单位 → HUD。
            // 而 Demolition.OnStart() 会立刻 BeginRound() → AssignBombCarrier(),
            // 后者遍历 MatchMode.Units 找进攻方 id 最小的单位发 C4。
            // 那一刻单位还没建, Units 是空的 → **C4 永远发不出去**:
            //
            //   [Demo] 赤焰 / EMBER 队没有单位, 本回合无法发 C4
            //   [Match][自检] C4→准备阶段, 无持包者 (该阶段 C4 应有持有者, 疑似掉链)
            //
            // 后果: 爆破模式**根本没法玩** —— 没人有包, 就没人能下包,
            // 阶段机只会 PreRound → Live → 回合超时, 永远到不了 Planted。
            //
            // 团队竞技不依赖 Units 做开局, 但为了两条路径行为一致,
            // 统一推迟到 SpawnUnits 之后由 StartModeAfterUnits() 触发。
            mode.OnMatchEnd += outcome =>
            {
                GD.Print($"[Match] 对局结束: {outcome}");
                GetTree().CreateTimer(4.0).Timeout += () =>
                {
                    GetTree().ReloadCurrentScene();
                };
            };
        }

        /// <summary>
        /// 单位建好之后才真正启动模式规则。
        ///
        /// <para>为什么不能在 <see cref="SetupMode"/> 里直接 <c>Start()</c>:
        /// 装配顺序是 世界 → 模式 → 单位 → HUD, 而爆破模式的
        /// <c>OnStart()</c> 会立刻发 C4 给进攻方 —— 那时候单位还不存在。
        /// 详见 <see cref="SetupMode"/> 里的注释。</para>
        /// </summary>
        private void StartModeAfterUnits()
        {
            if (ModeNode is not Modes.MatchMode mode) return;

            // **显式登记每一个单位, 不要指望模式自己去发现。**
            //
            // MatchMode.ReconcileUnits 靠 `GetNodesInGroup("units")` 扫场景组,
            // 而且是 **0.25 秒一次**的低频重扫。Start() 发生在它第一次跑之前,
            // 所以爆破模式的 OnStart → BeginRound → AssignBombCarrier 那一刻
            // `Units` 必然是空的:
            //
            //   [Match] 模式已启动: demolition (单位 0 个)
            //   [Demo] 赤焰 / EMBER 队没有单位, 本回合无法发 C4
            //
            // 装配层手上本来就有权威的单位列表 (Units), 直接喂给模式即可 ——
            // ReconcileUnits 留着当"运行时动态增删"的兜底, 两条路径都幂等。
            foreach (var u in Units)
                mode.RegisterUnit(u);

            if (mode.Units.Count == 0)
            {
                GD.PrintErr("[Match] 警告: 单位数为 0 就启动模式 —— " +
                           "爆破模式会发不出 C4, 检查 SpawnUnits");
            }

            mode.Start();
            GD.Print($"[Match] 模式已启动: {mode.ModeId} (单位 {mode.Units.Count} 个)");
        }

        private void SpawnUnits(GameSession session, MatchRequest req)
        {
            if (Map == null || UnitRoot == null || UnitScene == null) return;

            // 武器表: 本地玩家和机器人共用同一张, 保证"机器人的枪和玩家的枪参数一致"。
            // 表读不到时不中止对局 —— 单位和模式照样能跑, 只是没有枪 (可诊断的降级)。
            Core.WeaponTable? table = session.Config?.Weapons;
            if (table == null)
                GD.PrintErr("[Match] 武器表缺失, 本局单位将没有武器");

            int id = 1;

            // 本地玩家 —— 红队
            _localUnit = CreateUnit(id++, Team.Red, isLocal: true, name: "你");
            if (_localUnit != null) AttachController(session, _localUnit, table);

            // 友队机器人
            for (int i = 0; i < req.BotPerTeam; i++)
            {
                var b = CreateUnit(id++, Team.Red, isLocal: false, name: $"赤{i + 1}");
                if (b != null) AttachBot(b, session, table);
            }

            // 敌方机器人 —— **数量必须和红队总人数一致**
            //
            // 原来写的是 `req.PlayersPerTeam + req.BotPerTeam`, 那是**双重计数**:
            //
            //   红队 = 1 个本地玩家 + BotPerTeam 个机器人 = 1 + 4 = **5 人**
            //   蓝队 = PlayersPerTeam + BotPerTeam       = 5 + 4 = **9 人**
            //
            // 蓝队凭空多 4 个人。而 `PerTeam` 的语义是"**每队总人数**"
            // (主菜单的 "5v5" / "8v8" / "16v16" 就是这个意思),
            // 红队用"1 玩家 + (PerTeam-1) 机器人"正好凑满 PerTeam,
            // 所以蓝队也应该是 **PerTeam 个**机器人。
            //
            // 实测后果: 团队竞技比分 **0:7**, 蓝队单方面碾压。
            // 当时我把它记成"队伍不均, 可能是出生点分布" (§AH7), **猜错了** ——
            // 真因就是这个多算的加数。
            //
            // 【为什么是 PerTeam 而不是 BotPerTeam】
            // 第一版我写成了 BotPerTeam, 实测断言立刻报"红=5 蓝=4" ——
            // 因为蓝队没有本地玩家, 它的全部成员都是机器人,
            // 而红队那边**本地玩家替掉了一个机器人的位置**。
            // 所以蓝队要 PerTeam 个才凑得满。
            //
            // `tests/SmokeTest/tdmwin.gd` 里有"两队人数必须相等"的断言钉住这件事。
            for (int i = 0; i < req.PlayersPerTeam; i++)
            {
                var b = CreateUnit(id++, Team.Blue, isLocal: false, name: $"苍{i + 1}");
                if (b != null) AttachBot(b, session, table);
            }

            GD.Print($"[Match] 单位装配: 本地控制器 {(_playerCtrl != null ? "已建" : "缺失")}, " +
                     $"机器人 {_bots.Count}");
        }

        // ================================================================== 本地玩家

        /// <summary>
        /// 给本地单位装上 <see cref="Player.PlayerController"/>。
        ///
        /// <para><b>为什么必须由装配层来做</b>: scenes/units/unit.tscn 只挂了 UnitBody,
        /// 而 PlayerController 在全仓库没有任何创建点 —— 也就是说在这一步之前,
        /// 玩家是**完全不能操作**的 (键盘鼠标全部无人接管), 那 33KB 的控制器代码是死代码。
        /// PlayerController._Ready 会自建相机/胶囊/武器槽并自动灌 GameConfig,
        /// 所以宿主只需要注入 Body + 武器 + 目标物接口。</para>
        /// </summary>
        private void AttachController(GameSession session, Combat.UnitBody body,
            Core.WeaponTable? table)
        {
            if (Map == null) return;

            // 出生位置由 **CreateUnit 统一决定** (见那里的 PickSafeSpawnFor 调用),
            // 这里**不再重复摆位**。
            //
            // 之前有 3 处各自摆位 (AttachController 用游标轮转、AttachBot 走 Spawn、
            // CreateUnit 也摆), 互相覆盖且互不知情 —— 结果是所有单位又被挤回同一点。
            // 现在只有 CreateUnit 一处负责, 它同时把坐标写进 intel,
            // 后挑点的单位才能看见先挑的单位占了哪里。
            body.Intel = session.State.GetOrCreate(body.UnitId);

            if (_playerCtrl != null) return;    // 每局只应有一个本地控制器

            var ctrl = new Player.PlayerController
            {
                Name = "PlayerController",
                Body = body,
            };
            body.AddChild(ctrl);
            _playerCtrl = ctrl;

            // 目标物接口: 只有爆破模式实现它 (团队竞技没有包), 所以按实际类型接。
            if (ModeNode is Modes.Demolition demo)
                ctrl.Objective = demo;

            EquipSlots(ctrl, body, table);
            WireLocalFeedback(body, ctrl);

            GD.Print($"[Match] 本地控制器已装配 (单位 {body.UnitId}, 队伍 {body.Team})");
        }

        /// <summary>
        /// 把本地单位的战斗事件接到 HUD 反馈上。
        ///
        /// <para><b>为什么必须由装配层接</b>: 这些反馈方法在各自模块里都实现好了
        /// (HudRoot.ShowHitmarker / PlayerController.ApplyHitFlinch), 但
        /// **全仓库零调用者** —— 于是"打中敌人没有命中标记""中弹没有减速",
        /// 手感层面直接缺一块。EventBus 上也没有任何人发布 HitEvent/KillEvent,
        /// 所以这里直接订阅 UnitBody 的 C# 事件, 不绕 EventBus。</para>
        ///
        /// <para>三种命中标记视觉必须可区分: 普通=白, 爆头=金+外圈, 击杀=红+放大。
        /// "是否致死"要靠"这次伤害把对方打到 0"来判定, 而 UnitBody.Damaged 只在
        /// 真正掉血时触发, Died 才是致死的准确信号 —— 所以两者都订阅,
        /// 由 Died 把上一次命中标记**升级**成击杀样式。</para>
        /// </summary>
        private void WireLocalFeedback(Combat.UnitBody body, Player.PlayerController ctrl)
        {
            // 受击减速: config 里的 hit_flinch_multiplier 配了却从不生效, 就是因为它没人调
            body.Damaged += OnLocalDamaged;

            // 命中确认: 本地玩家打中任何人就给命中标记
            foreach (var u in Units) WireHitmarkerSource(u);

            // 本单位的死亡 → 把命中标记升级成击杀样式
            body.Died += OnLocalDied;
        }

        /// <summary>本地玩家受伤 → 施加减速 (hit_flinch)。</summary>
        private void OnLocalDamaged(float amount, bool headshot, Vector3 fromPos, int attackerId)
        {
            _playerCtrl?.ApplyHitFlinch();
        }

        /// <summary>本地玩家死亡 → 命中标记升级为击杀样式。</summary>
        private void OnLocalDied(Combat.UnitBody victim, int byUnitId, bool headshot)
        {
            if (byUnitId != State.LocalUnitId) return;    // 只关心"我杀的人"
            _hud?.ShowHitmarker(headshot, kill: true);
        }

        /// <summary>
        /// 给一个单位的所有武器槽挂命中标记回调。
        /// 只有本地玩家的武器需要 (别人打中我不给标记, 那是受击方向指示器的事)。
        /// </summary>
        private void WireHitmarkerSource(Combat.UnitBody u)
        {
            if (u != _localUnit) return;
            if (_playerCtrl == null) return;

            var ctrl = _playerCtrl;
            ctrl.SlotPrimary!.Fired += (_, hit) => OnLocalHit(hit);
            ctrl.SlotSecondary!.Fired += (_, hit) => OnLocalHit(hit);
        }

        /// <summary>本地开火命中 → 命中标记。致死判定交给 Died。</summary>
        private void OnLocalHit(Combat.HitResult hit)
        {
            if (!hit.Hit) return;
            if (hit.TargetUnitId <= 0) return;         // 打墙/打地不给标记
            _hud?.ShowHitmarker(hit.Bone == Combat.HitBone.Head, kill: false);
        }

        /// <summary>出生点轮转游标, 避免同队单位重叠出生。</summary>
        private int _spawnCursor;

        /// <summary>
        /// 给控制器的四个槽位装武器。
        /// PlayerController.EnsureSlots 只建**空壳** (它自己的注释写明"真正的武器数据
        /// 由 SetWeapon 填充"), 而 SetWeapon 在全仓库同样没有调用者 —— 所以武器必须
        /// 在这里装上, 否则玩家手里是空的。
        /// </summary>
        private void EquipSlots(Player.PlayerController ctrl, Combat.UnitBody body,
            Core.WeaponTable? table)
        {
            if (table == null) return;

            if (table.Primaries.Count > 0)
                ctrl.SetWeapon(1, table.Primaries[0]);
            if (table.Secondaries.Count > 0)
                ctrl.SetWeapon(2, table.Secondaries[0]);
            if (table.Melees.Count > 0)
                ctrl.SetWeapon(3, table.Melees[0]);
            if (table.Throwables.Count > 0)
                ctrl.SetWeapon(4, table.Throwables[0]);
        }

        // ================================================================== 机器人

        /// <summary>
        /// 给机器人单位装上 <see cref="AI.BotBrain"/>。
        /// BotBrain 自己会建 BotNavigator 和 BotPerception (见它的 Configure),
        /// 宿主只需要注入 Body / Weapon / Objective 然后调 Configure。
        /// </summary>
        private void AttachBot(Combat.UnitBody body, GameSession session, Core.WeaponTable? table)
        {
            if (Map == null) return;

            var brain = new AI.BotBrain
            {
                Name = $"BotBrain_{body.UnitId}",
                Body = body,
                ModeId = ModeIdOf(),
                // 爆破模式: 让机器人也会去下包/拆包。团队竞技没有目标物, 留空。
                Objective = ModeNode as Modes.Demolition,

                // 【ShouldPlant 必须显式打开, 否则机器人永远不下包】
                //
                // 这里原来漏了一行, 后果是爆破模式**根本没法玩** ——
                // 没有任何机器人会去包点下包。
                //
                // 链路是这样的 (每一环都写好了, 就差这一环):
                //   BotBrain.Tick 末尾:  if (ShouldPlant) TickPlantIntent(body);
                //   TickPlantIntent:     在包点里 → Objective.BeginObjective → 推进度
                //   Demolition.BeginObjective: 持包 + 在目标包点 → 登记下包
                //
                // 而 ShouldPlant 的默认值是 false ([Export] bool), **全仓库没有任何
                // 一处给它赋值** —— 于是 TickPlantIntent 一次都没被调用过。
                //
                // 上一轮我把这条记成"BotRole.Attacker 没有行为分支", **那是错的**:
                // default 分支确实把进攻方路由到 site_a/site_b/mid,
                // TickPlantIntent 的逻辑也是完整的。缺的只是这一个开关。
                //
                // 教训: 判断"功能缺失"之前, 先把**整条调用链**走一遍 ——
                // 看到某个 if 从不成立就去找它的条件从哪来, 而不是急着下结论说没实现。
                ShouldPlant = ModeNode is Modes.Demolition,
                // 拆包意图同理 (防守方去 C4 旁边)。见 BotBrain.ShouldDefuse 的说明。
                ShouldDefuse = ModeNode is Modes.Demolition,
            };
            body.AddChild(brain);

            // PeerUnits 是 BotBrain 枚举"可观察单位"的唯一来源
            // (State.Units 里只有情报没有节点)。不注入的话 CanSee/寻路避让全都看不到人。
            // 这里给的是**同一个 List 实例**而不是快照: SpawnUnits 是边建边往 Units 里加的,
            // 传快照会让先建的机器人永远看不见后建的单位。每帧在 _Process 里重挂一次,
            // 保证复活/重建的单位也在册 (赋值一个引用, 开销可忽略)。
            brain.PeerUnits = Units;

            // 机器人武器: 用适配器把 WeaponInstance 接到 BotBrain 的 IBotWeapon 契约上。
            if (table != null && table.Primaries.Count > 0)
            {
                var wpn = new Combat.WeaponInstance { Name = "BotWeapon" };
                body.AddChild(wpn);
                wpn.Body = body;
                wpn.OwnerUnitId = body.UnitId;
                wpn.OwnerTeam = body.Team;
                wpn.Load(table.Primaries[0]);

                // 注意: 只能造**一个**适配器。之前写成
                //   brain.Weapon = new BotWeaponAdapter(wpn);
                //   _botWeapons.Add(new BotWeaponAdapter(wpn));
                // 两个不同实例 —— 池子里那个永远用不上, 白造一个对象,
                // 而且以后想"按索引改机器人武器"会改到错误的实例上。
                var adapter = new BotWeaponAdapter(wpn);
                brain.Weapon = adapter;
                _botWeapons.Add(adapter);
            }

            brain.Configure(Map, session.State, session.Config?.BotRaw, session.Config?.PlayerRaw);

            // ---- 物理复核: Configure 里没做, 必须在这里补 ----
            //
            // 【为什么装配层要管这件事 (§AN6)】
            // BotBrain 把 VerifyWithPhysics 放在 _EnterTree 里, 但装配顺序是:
            //   1264: body.AddChild(brain)   ← _EnterTree 在这一刻就跑完了,
            //                                   而 Map 还是 null ⇒ 建不了图, 复核跳过
            //   1293: brain.Configure(Map, …) ← 图是在这一刻才建的
            // 于是"建图"和"复核"被拆到了两个时刻, 而复核只挂在前一个时刻上 ——
            // **实测 0 次调用**, 复核从来没执行过。
            //
            // 复核要在 Configure 之后、且物理空间已就绪时做。Configure 里
            // Navigator.Self = Body 已经设好了, 这里直接补一次即可
            // (VerifyWithPhysics 内部有 _physicsVerified 门闩, 重复调无害)。
            brain.Navigator?.VerifyWithPhysics();

            // ---- 首次出生: 必须调 Spawn ----
            //
            // Spawn(role, pos) 做三件事: 设 Role、把身体摆到出生点、建巡逻路线。
            // 而它在全仓库**只有 BotBrain 自己的复活路径调过** (BotBrain.cs:440),
            // 装配层从来没调 —— 于是机器人首次出生时:
            //   · Role 一直是默认的 Attacker (爆破模式下防守方也是进攻角色)
            //   · 位置停留在 CreateUnit 摆的那个点, 没走"离已知敌人最远"的挑选
            //   · _patrolRoute 是空的, 机器人不知道往哪巡逻
            // 结果就是"机器人站在一排不动" —— 这是"机器人不像在打仗"的直接原因。
            //
            // 角色分配交给 BotBrain.AssignRole (它按模式/持包者/UnitId 奇偶决定)。
            //
            // Spawn 的第二个参数**传单位当前已在的位置** (CreateUnit 已经用
            // PickSafeSpawnFor 挑好并写进 intel 了), 不要在这里重新挑 ——
            // 否则又会挑到同一个点, 把 CreateUnit 的占用感知成果抹掉。
            // Spawn 仍然要调: 它负责设 Role、建巡逻路线、把状态置为 Patrol。
            brain.AssignRole();
            brain.Spawn(brain.Role, body.GlobalPosition);

            _bots.Add(brain);

            // 把机器人挂进 "bots" 组, 供自检探针枚举。
            //
            // 为什么需要这个组: 探针要知道"哪些单位是机器人", 而 "units" 组里
            // 混着本地玩家。没有专门的组, 探针只能靠猜类型或者遍历全树。
            body.AddToGroup("bots");
        }

        /// <summary>当前模式 id, 供 BotBrain 区分攻防意图。</summary>
        private string ModeIdOf() => ModeNode switch
        {
            Modes.Demolition => "demolition",
            _ => "team_deathmatch",
        };

        // ================================================================== 内部适配器

        /// <summary>
        /// 把 <see cref="Combat.WeaponInstance"/> 适配到 <see cref="AI.IBotWeapon"/>。
        ///
        /// <para><b>为什么需要这层</b>: BotBrain 只认 3 个成员的 IBotWeapon 契约,
        /// 而 WeaponInstance 是全功能实现 (曳光/散布/后坐/穿透/命中)。适配器让
        /// "机器人的枪和玩家的枪是同一套代码", 参数天然一致, 不会出现两边手感不同。</para>
        ///
        /// <para><b>瞄准方向怎么定</b>: WeaponInstance 在有相机时用相机射线定方向,
        /// 机器人没有相机 (也不该有 —— 玩家看不到机器人视角), 所以这里**临时把相机
        /// 指向弹道方向, 打完立刻还原**。这样开火、曳光、命中判定全部走同一条既有路径,
        /// 适配器里不重复实现任何弹道逻辑。</para>
        /// </summary>
        private sealed class BotWeaponAdapter : AI.IBotWeapon
        {
            private readonly Combat.WeaponInstance _w;

            /// <summary>
            /// 机器人的瞄准相机 —— **每个 adapter 一个，不是每发一个**。
            ///
            /// <para>原来每次 FireAt 都 `new PlayerCamera` + QueueFree：
            /// PlayerCamera._Ready → LoadFromUserPrefs 每次打一行
            /// "[Cam] 视角偏好: ..." —— 一局打几千发就是几千行日志；
            /// 而且每发都新建/销毁一个 Node。</para>
            /// </summary>
            private Player.PlayerCamera? _aimCam;

            public BotWeaponAdapter(Combat.WeaponInstance w) => _w = w;

            /// <summary>透传: 弹匣非空、不在换弹/切枪、冷却结束。</summary>
            public bool CanFireNow => _w.CanFireNow;

            public void FireAt(Vector3 worldTargetPoint, Vector3 aimDirection)
            {
                var cam = _w.Cam;
                Player.PlayerCamera? swapIn = null;

                if (cam == null)
                {
                    // 机器人没有相机: 用一个共享的"瞄准相机"把弹道灌进去。
                    if (_aimCam == null || !GodotObject.IsInstanceValid(_aimCam))
                    {
                        _aimCam = new Player.PlayerCamera { Name = "BotAimCamera" };
                        // 注意父节点可能是 Node2D/Node (UnitRoot 就是 Node), 所以只当 Node 用;
                        // 相机的世界位置由 LookAtFromPosition 直接给, 不依赖父节点的 3D 变换。
                        _w.GetParent()?.AddChild(_aimCam);

                        // 它**不是**"玩家相机": 退出 player_camera 组。
                        // PlayerCamera._Ready 会往该组里加自己, 而设置面板的实时调参走
                        // GetFirstNodeInGroup("player_camera") —— 9 个 BotAimCamera 混在
                        // 组里, 一旦顺序变化(重开/换场景) FOV/灵敏度就调到了机器人身上。
                        _aimCam.RemoveFromGroup(Player.PlayerCamera.GroupName);
                    }
                    swapIn = _aimCam;
                    _w.Cam = swapIn;

                    // 【弹道起点必须是**射手的眼睛**, 不是目标身上】
                    //
                    // 这里原来写的是:
                    //     swapIn.GlobalPosition = worldTargetPoint;
                    //     swapIn.LookAtFromPosition(worldTargetPoint,
                    //         worldTargetPoint + aimDirection, Vector3.Up);
                    //
                    // 而 WeaponInstance 用 `Cam.GetAimOrigin()` 当射线**起点**,
                    // 用 `Cam.GetAimRay()` 当方向。于是子弹从**敌人身上**出发,
                    // 沿 aimDirection (它是由射手 EyeHeightOf 指向目标的向量) 飞 ——
                    // 也就是**朝远离那个敌人的方向**飞出去。
                    //
                    // 后果 (实测): 团队竞技 10 个单位打了 60 秒,
                    // **只有 1 个击杀事件**, 血量几乎一直是满的 1000/1000。
                    // 两个机器人贴到 4.7m 内持续 25 秒也几乎不掉血。
                    // 不是"打得不准", 是**枪口根本不在身上**。
                    var body = _w.Body;
                    Vector3 origin = body != null
                        ? AI.BotPerception.EyeHeightOf(body)
                        : _w.GlobalPosition + Vector3.Up * 1.60f;

                    swapIn.GlobalPosition = origin;
                    swapIn.LookAtFromPosition(origin, origin + aimDirection, Vector3.Up);
                }

                try
                {
                    // 【半自动/栓动: 先"松一下扳机"，否则整局只能打 1 发 (§CJ)】
                    //
                    // TryFire 的 latch 是 `freshPull = triggerHeld && !_triggerHeldPrev`。
                    // 原来这里恒传 triggerHeld=true → 第一发之后 `_triggerHeldPrev` 一直是
                    // true → freshPull 恒 false → `if (semiOrBolt && !freshPull) return false;`
                    // ⇒ **semi/bolt 的武器机器人打完第一发就永久哑火**。
                    //
                    // 先调一次 TryFire(false)：它只做 latch 记账（并命中 §CJ 的
                    // `if (!triggerHeld) return false;` 早退），不会开火；
                    // 紧接着的 TryFire(true) 就成了真正的"新按下"。
                    var def = _w.Def;
                    if (def != null && def.FireMode != "auto")
                        _w.TryFire(false, false);

                    // ads: 机器人没有瞄准镜概念, 恒为 false (用腰射散布)。
                    _w.TryFire(true, false);
                }
                finally
                {
                    if (swapIn != null) _w.Cam = cam;
                }
            }

            public void Reload() => _w.TryReload();
        }

        /// <summary>
        /// 造一个单位。
        ///
        /// <para><b>为什么不能只靠 UnitScene.Instantiate()</b>:
        /// Godot 4.8 在无头/未经编辑器导入的环境里, 解析不了 .tscn 里内联 path 引用的
        /// C# 脚本 —— 实例化出来的 CharacterBody3D 上 script 是 null, 于是
        /// <c>node is not UnitBody</c> 成立, 整局一个单位都生不出来, 而且不报任何错。
        /// 实测 C# 侧 <c>new Combat.UnitBody()</c> 是完全正常的。</para>
        ///
        /// <para>所以这里两级策略: 场景实例化成功就用 (能拿到编辑器里摆好的碰撞体/网格);
        /// 失败就用 C# 直接构造, 并补上最小可用的碰撞胶囊 + 占位网格 + 命中区域。
        /// 这样即使场景资源缺失, 对局也照常能跑 —— 可诊断的降级, 而不是静默空局。</para>
        /// </summary>
        private Combat.UnitBody? CreateUnit(int id, Team team, bool isLocal, string name)
        {
            Combat.UnitBody? body = null;

            if (UnitScene != null)
            {
                var node = UnitScene.Instantiate();
                if (node is Combat.UnitBody fromScene)
                {
                    body = fromScene;
                }
                else
                {
                    node.QueueFree();
                }
            }

            if (body == null)
            {
                body = BuildUnitFallback(id);
                if (body == null) return null;
            }

            body.UnitId = id;
            body.Team = team;
            body.DisplayName = name;
            body.SlotNumber = id;
            body.IsLocalController = isLocal;
            body.Name = $"unit_{id}";
            body.AddToGroup("units");

            // 【碰撞层必须显式设置 (§CI)】
            //
            // `BuildUnitFallback` 从来没设过 CollisionLayer —— Godot 的 CharacterBody3D
            // 默认 layer=1 = **LayerWorld**。于是 fallback 路径下 (无头测试走的就是它)
            // 所有单位都挂在"世界"那一层上:
            //   · BotPerception 的视线射线 SightRayMask = LayerWorld|LayerHitbox (1|8)
            //     → **打到单位胶囊** → 一个队友/路人站在中间就把视线挡住 (职业比赛中队友不该挡视线)
            //   · 也解释了为什么"把 SoundRayMask 改成只含 LayerWorld" 也还是挡声 ——
            //     单位本身就在 LayerWorld 上。
            //
            // 按 BotPerception 里定义好的常量分: 本地玩家 = LayerPlayer(2),
            // 机器人 = LayerBot(4)。CollisionMask 用 7 (world|player|bot):
            // 与 fallback 原先"所有单位互为实体"的行为一致 (原来 layer=1, mask=1 时就互相撞)。
            body.CollisionLayer = isLocal
                ? AI.BotPerception.LayerPlayer
                : AI.BotPerception.LayerBot;
            body.CollisionMask =
                AI.BotPerception.LayerWorld |
                AI.BotPerception.LayerPlayer |
                AI.BotPerception.LayerBot;

            // 【生命/护甲上限必须在这里灌进单位本体 (§BX)】
            //
            // 缺陷形态是"分裂键": player.max_health / max_armor 被 GameConfig 正确读进来了,
            // 但**没有任何人把它写到单位身上** —— UnitBody.MaxHealth 一直是 [Export] 的
            // 硬编码 100f (来自 unit.tscn 或 fallback)。而全仓库 9 处运行时判据
            // (回血"是否已满"、AI 撤退阈值 25%/50%、intel.Health01、快照合并、
            //  网络快照、HUD 分母) 读的都是 UnitBody.MaxHealth。
            //
            // 所以把 max_health 从 100 改成 150, 真实后果是:
            //   HUD 分母先被 HudRoot._Ready 设成 150 (看着生效了),
            //   紧接着 MatchRunner.FeedHud 的 SetHealth(body.Health, body.MaxHealth)
            //   又用 100 覆盖回去 —— 于是这个配置键**静默失效**。
            //
            // 失效比出错更难查: 改了配置, 游戏表现一点变化都没有, 而每一环代码
            // 看起来都是对的 (配置读了 / 字段有 / HUD 用了)。
            // 这已经是同型第四次 (deploy_time / hit_flinch / health_regen_delay)。
            //
            // 放在 CreateUnit 而不是 SpawnUnits: 所有单位 (本地 + 两队机器人) 都走这里,
            // 一处覆盖全部, 不会漏掉 fallback 路径。
            var pcfg = GameConfig.Current?.Player;
            if (pcfg != null)
            {
                if (pcfg.MaxHealth > 0f) body.MaxHealth = pcfg.MaxHealth;
                if (pcfg.MaxArmor > 0f) body.MaxArmor = pcfg.MaxArmor;
            }

            UnitRoot.AddChild(body);
            Units.Add(body);

            // 写入共享运行时状态 —— 雷达/大地图读的就是这里
            var intel = new UnitIntel
            {
                Id = id,
                Name = name,
                Team = team,
                IsLocal = isLocal,
                IsBot = !isLocal,
                SlotNumber = id,
                State = UnitState.Alive,
                Health01 = 1f,
                Armor01 = 1f,
                // 队友无条件可见; 敌人初始为"未知", 必须被感知过才上图 (防透视)
                Known = IntelSource.None,
            };
            body.Intel = intel;

            // 注入地图边界与出生点 —— 越界/掉图保护需要这两样。
            // 之前项目里**没有任何越界保护**: 对照实验实测到机器人 3 秒内位移 294.6 米,
            // 而地图只有 64×64 米, 说明它们掉出地图后一路往下掉没人管。
            if (Map != null)
            {
                body.WorldBounds = Map.Bounds;

                // 立刻把初始坐标写进 intel。
                //
                // **这一步是必须的**: intel.PosX/Y/Z 平时由 _Process 每帧写,
                // 但装配阶段 _Process 还没跑, 那些字段全是 0 ——
                // 于是 PickSafeSpawnFor 看到的"已占用位置"全堆在世界原点,
                // 占用判断完全失效, 所有单位又被挑到同一个点。
                // 这正是"14 个角色重叠在 (24,0.1,-3)"的深层根因之一。
                var pts = Map.SpawnPoints(team);
                if (pts.Count > 0)
                {
                    Vector3 spawn = PickSafeSpawnFor(team);
                    body.GlobalPosition = spawn;

                    // 【初始朝向: 面向地图中心 —— 与复活朝向同一约定 (契约 §0)】
                    //
                    // 原来这里不设朝向 → 身体/相机 yaw 默认 0 = 朝世界 +X。
                    // 红方出生区在地图南缘 (俯视 y≈1.2~9), +X 是贴着地图东缘往**外面**看:
                    // 一进对局 (或开局第一帧) 镜头就对着边界外的灰色虚空 ——
                    // 用户实测反馈 "刚刚进去的时候 角色是在整个地图外面" 的来源之一
                    // (另一处是 MatchMode.YawTowardMapCenter 的符号错, 已修)。
                    // 俯视里 to = 中心 − 自身, 契约 yaw = atan2(−dz, dx) = atan2(to.Y, to.X)。
                    Vector2 toCenter = Map.Bounds.GetCenter() - MapData.WorldToTopDown(spawn);
                    float spawnYaw = toCenter.LengthSquared() > 1e-4f
                        ? MathF.Atan2(toCenter.Y, toCenter.X)
                        : 0f;
                    body.GlobalRotation = new Vector3(0f, spawnYaw, 0f);
                    intel.Yaw = spawnYaw;

                    intel.PosX = spawn.X;
                    intel.PosY = spawn.Y;
                    intel.PosZ = spawn.Z;

                    body.MarkSafePositionAt(spawn);
                }
            }

            GameSession.Instance!.State.Units[id] = intel;
            if (isLocal) GameSession.Instance!.State.LocalUnitId = id;

            return body;
        }

        /// <summary>
        /// 场景实例化失败时的兜底: 用 C# 直接搭一个最小可用的单位。
        ///
        /// <para>补齐 unit.tscn 里那些"编辑器里摆好的东西": 碰撞胶囊、占位网格、
        /// 身体/头部命中区域 (Area3D)。命中区域是 HitscanResolver 判定命中的依据,
        /// 少了它就打不中人 —— 所以不能省。</para>
        ///
        /// <para>尺寸与 unit.tscn 保持一致: 胶囊半径 0.36 / 高 1.75, 网格 0.6×1.7×0.4,
        /// 头部命中区在 y=1.62。这样兜底单位和场景单位在物理与命中判定上等价。</para>
        /// </summary>
        /// <summary>
        /// 角色外观 id 表 —— 按 UnitId 确定性分配, 保证**同一个单位每局长得一样**。
        ///
        /// <para>需求明确要求"角色服装身材性别都要有明显的区别, 不要千篇一律"。
        /// 真模型还没做, 但**命名约定必须先定下来**: Blender 那边照着这张表导出
        /// (character_light.glb / character_medium.glb / character_heavy.glb ...),
        /// 丢进 assets/models/characters/ 就自动生效。</para>
        ///
        /// <para>为什么用 UnitId 取模而不是随机: 随机会导致每次重开对局同一个人换样子,
        /// 没法对着模型调优; 确定性分配才能"改完模型立刻看到效果"。</para>
        /// </summary>
        private static readonly string[] UnitVisualIds =
        {
            "light",     // 轻装: 侦察兵型, 体型偏瘦
            "medium",    // 中装: 突击兵型
            "heavy",     // 重装: 体型宽厚
            "slim",      // 轻捷: 女性体型倾向
            "stocky",    // 敦实: 矮壮体型
        };

        /// <summary>按单位 id 取一个确定性的外观 id。</summary>
        private static string UnitVisualIdFor(int unitId)
        {
            int n = UnitVisualIds.Length;
            if (n == 0) return "medium";
            int idx = ((unitId % n) + n) % n;      // 处理负数
            return UnitVisualIds[idx];
        }

        private static Combat.UnitBody? BuildUnitFallback(int unitId)
        {
            var body = new Combat.UnitBody();

            // 碰撞胶囊: 中心在 y=0.875 (半高), 半径 0.36, 高 1.75
            var capsule = new CapsuleShape3D { Radius = 0.36f, Height = 1.75f };
            var col = new CollisionShape3D
            {
                Shape = capsule,
                Position = new Vector3(0f, 0.875f, 0f),
            };
            body.AddChild(col);

            // 视觉: **优先用真模型, 没有才退回程序化灰盒**。
            //
            // 这样 Blender 那边的模型一导出到 assets/models/characters/ 就自动生效,
            // 代码一行不用改 —— 替换路径提前就位, 而不是等模型做好再改一遍加载逻辑。
            Node3D? visual = World.ModelLibrary.InstantiateCharacter(UnitVisualIdFor(unitId));
            if (visual != null)
            {
                visual.Name = "Visual";
                body.AddChild(visual);
            }
            else
            {
                // 灰盒: 一个盒子 + 一个头部占位。碰撞胶囊与命中区域照常建,
                // 所以"没模型"只影响观感, 不影响物理与命中判定。
                var mesh = new BoxMesh { Size = new Vector3(0.6f, 1.7f, 0.4f) };
                var box = new MeshInstance3D
                {
                    Name = "Visual",
                    Mesh = mesh,
                    Position = new Vector3(0f, 0.875f, 0f),
                };
                body.AddChild(box);
                body.AddChild(new Node3D { Name = "Head", Position = new Vector3(0f, 1.62f, 0f) });
            }

            // 命中区域: layer 8, 不探测其它层 (由 HitscanResolver 主动查询)
            //
            // 【必须给 Area3D 挂 CollisionShape3D —— 没有形状的区域永远查不到】
            //
            // 原来这两个 Area3D 是**空的**: 没有 CollisionShape3D 子节点。
            // Godot 的物理查询对"没有形状的 Area"直接跳过, 于是
            // **任何子弹都打不中任何人** —— 包括本地玩家自己。
            //
            // 运行时探针实测 (14 个单位 × 2 个盒 = 28 个):
            //     [HitboxProbe] 命中盒: 有形状 0, 无形状 28
            //
            // 这条 bug 的表现极隐蔽: 机器人**确实在开火** (弹匣在消耗),
            // 弹道也确实发出去了, 只是射线穿过去什么都不碰。
            // 团队竞技 480 秒的实测结果是**零死亡、比分 1:1** ——
            // 当时我按"命中率低"去查, 方向就错了 (§AG3 记了这个误判)。
            //
            // 尺寸依据: 碰撞胶囊 radius 0.36 / height 1.75,
            // 灰盒视觉是 BoxMesh 0.6 × 1.7 × 0.4, 头在 y=1.62。
            // 命中盒略小于视觉体 (子弹"擦边不算中"比"隔空吸弹"手感好),
            // 但**必须和瞄准点对得上** —— BotBrain.AimPoint 用的是
            // CenterPosition (y=1.05) 与 HeadPosition (y=1.55)。
            //
            // 【躯干盒的上边界必须低于 HeadPosition (§BV)】
            //
            // 原来躯干是"高 1.2 / 中心 y=1.0" ⇒ 覆盖 **0.40 .. 1.60**,
            // 而 HeadPosition = **1.55** —— 落在躯干盒**里面**。
            //
            // 后果 (子智能体用受控实验量出来的, 4000 发/格):
            //   距离 2/3/5m  爆头率 **0.00%**, 躯干 100%
            //   距离 8m      3.67%
            //   距离 12m     16.07%
            //   距离 20m     26.35%
            // 近距完全打不中头 —— 因为**头部盒被躯干盒挡住了**:
            // 射线先碰到更近的躯干表面, IntersectRay 就返回躯干。
            //
            // 对照实验证明头部盒本身是可打中的: 瞄盒中心而非 HeadPosition 时,
            // 3m 处爆头率 **100%**。所以链路没断, 是**几何错位**。
            //
            // 修法: 躯干上边界压到 1.42 (给头部留出 1.42..1.68 的暴露区),
            // 同时把 HeadPosition 抬到 1.62 —— **两个必须一起改**,
            // 只改一个会制造新的错位 (报告明确警告过这一点)。
            var bodyHitbox = new Area3D
            {
                Name = "BodyHitbox",
                CollisionLayer = 8u,
                CollisionMask = 0u,
            };
            bodyHitbox.AddChild(new CollisionShape3D
            {
                // 躯干: 宽 0.5 / 高 1.02 / 厚 0.35, 中心 y=0.91
                // => 覆盖 0.40 .. 1.42 (上边界低于 HeadPosition 的 1.62)
                //
                // 【这三处数字与 scenes/units/unit.tscn 是同一份事实, 必须一致 (§BZ)】
                // 走 .tscn 时用的是场景里的数, 走本函数时用的是这里的数 ——
                // 两条路径曾经不一致过: §BV 只改了这里, unit.tscn 还留着
                // "高 1.2 / 中心 1.0 / 头盒偏移 -0.07", 于是
                // **一旦 .tscn 实例化成功, 近距爆头率会打回 0%**。
                // 现在两边都改齐了, 并由 VerifyAssembly 的对账断言钉住。
                Shape = new BoxShape3D { Size = new Vector3(0.5f, 1.02f, 0.35f) },
                Position = new Vector3(0f, 0.91f, 0f),
            });
            body.AddChild(bodyHitbox);

            var headHitbox = new Area3D
            {
                Name = "HeadHitbox",
                CollisionLayer = 8u,
                CollisionMask = 0u,
                Position = new Vector3(0f, 1.62f, 0f),
            };
            headHitbox.AddChild(new CollisionShape3D
            {
                // 头部: 0.26 见方的小盒, 中心对齐 HeadPosition 的 y=1.62
                // (Area 自己在 1.62, 所以局部 y = 1.62 - 1.62 = 0)
                Shape = new BoxShape3D { Size = new Vector3(0.26f, 0.26f, 0.26f) },
                Position = new Vector3(0f, 0f, 0f),
            });
            body.AddChild(headHitbox);

            return body;
        }

        private void AttachController(GameSession session, Combat.UnitBody body)
        {
            // 本地控制器由 PlayerController 自己接管输入; 这里只做位置初始化。
            if (Map == null) return;
            var pts = Map.SpawnPoints(body.Team);
            if (pts.Count == 0) return;
            var p = pts[0];
            body.GlobalPosition = MapData.TopDownToWorld(p.X, p.Y, MapData.GroundHeightAt(Map, p) + 0.1f);
            body.Intel = session.State.GetOrCreate(body.UnitId);
        }

        /// <summary>
        /// 装配 HUD: 建雷达 / 战术大地图 / 标点仓库, 并接成一条链。
        ///
        /// <para><b>为什么必须由装配层做</b>: match.tscn 里只有两个空的宿主控件
        /// (RadarHost / TacticalMapHost), 而 RadarView / TacticalMapView / MapMarkerStore
        /// 在全仓库**没有任何创建点** —— 也就是说在这一步之前, 小地图和大地图根本不存在,
        /// 玩家看不到雷达, 按 M 也打不开大地图。这是"实现了但没接线"的典型断链。</para>
        ///
        /// <para>三个对象的关系:
        /// <list type="bullet">
        /// <item>MapMarkerStore 是**标点仓库**, 玩家画的标记/路线都存这里,
        ///       必须雷达和大地图**共用同一个实例**, 否则"大地图画的标点雷达上看不到"。</item>
        /// <item>RadarView / TacticalMapView 各自 Attach(state, map, markers) 收数据源,
        ///       之后每帧自己读 RuntimeState, 宿主不用喂。</item>
        /// <item>HudRoot.AttachMapViews(radar, tacticalMap) 只是把引用交给 HUD,
        ///       供它按 M 键切换大地图显隐 —— 它本身不画地图。</item>
        /// </list></para>
        /// </summary>
        private void SetupHud(GameSession session)
        {
            if (HudRoot == null || Map == null) return;
            session.InMenu = false;

            // 标点仓库: 雷达与大地图共用。留一份引用供装配自检数波纹。
            var markers = new MapUI.MapMarkerStore();
            _markers = markers;

            var radar = new MapUI.RadarView { Name = "RadarView" };
            var tactical = new MapUI.TacticalMapView { Name = "TacticalMapView" };

            // 挂到 match.tscn 提供的宿主控件下 (它们负责位置/层级)
            var radarHost = FindHost("RadarHost");
            var tacticalHost = FindHost("TacticalMapHost");
            if (radarHost != null) radarHost.AddChild(radar);
            if (tacticalHost != null) tacticalHost.AddChild(tactical);

            // 【宿主必须可见 —— match.tscn 里 TacticalMapHost 是 visible=false (§CH)】
            //
            // 可见性归 TacticalMapView 自己管 (Open()/Close() 改的是 view 的 Visible)。
            // 但 view 挂在 TacticalMapHost 下面, **父节点不可见 → 子节点怎么 Visible=true
            // 都不会画**。tscn 里那个 `visible = false` 本意是"开局别显示地图",
            // 可它把整个宿主都关了 —— 于是按 M 之后查看器 "已展开" (HUD 文案都变了),
            // 屏幕上却什么都没有。实测截图 05_tactical_map.png 就是这个状态。
            if (tacticalHost is CanvasItem thc) thc.Visible = true;

            _radarView = radar;
            _tacticalView = tactical;

            radar.Attach(session.State, Map, markers);
            tactical.Attach(session.State, Map, markers);

            // 交给 HUD, 让它接管 M 键切换与显隐
            UI.HudRoot? hudRoot = HudRoot as UI.HudRoot;
            if (hudRoot != null)
            {
                _hud = hudRoot;
                hudRoot.AttachMapViews(radar, tactical);

                // 【订阅 MatchEndEvent —— 它之前零订阅方 (§BH)】
                //
                // 事件早就定义好了, 字段 (Winner/Reason/RedScore/BlueScore) 也填对了,
                // 而 EventBus.MatchEnd **没有任何 +=**。装配层收到 OnMatchEnd 之后
                // 只打一行日志 + 4 秒后重载场景。
                //
                // 玩家体验: 打着打着画面突然重载回主菜单,
                // 不知道谁赢了、不知道为什么、比分多少。
                session.Bus.MatchEnd += e =>
                {
                    _hud?.ShowMatchResult(e.Winner, e.Reason, e.RedScore, e.BlueScore,
                                          State.Local?.Team ?? Team.None);
                };
            }

            // ---- 三个关键 HUD 组件: 它们之前**从未被实例化** ----
            //
            // DamageIndicator (受击方向指示器) / KillFeed (击杀播报) /
            // Scoreboard (计分板) 全都实现完整、也都自己在 _Ready 里订阅事件,
            // 但全仓库没有任何代码 new 过它们 —— 于是:
            //   · 挨打看不出**从哪个方向**来的 (FPS 最关键的反馈之一)
            //   · 击杀播报不存在, MatchMode 发的 Feed/Kill 事件全落空
            //   · 按 Tab 没有计分板
            //
            // 它们都挂在 HudRoot 下 (HudRoot 是全屏 Control, 自带布局)。
            // 注意顺序: 必须先 AddChild 触发 _Ready, 它们才会在 _Ready 里订阅事件。
            SetupOverlays(hudRoot ?? (UI.HudRoot?)HudRoot);

            GD.Print("[Match] HUD 装配完成: 雷达/大地图/标点仓库/受击指示/击杀播报/计分板已接线");
        }

        /// <summary>
        /// 建三个覆盖层 HUD 组件。传 null 也照常建 (它们自己会去拿 GameSession)。
        /// </summary>
        private void SetupOverlays(UI.HudRoot? hudRoot)
        {
            Node parent = hudRoot ?? (Node)this;

            var dmg = new UI.DamageIndicator { Name = "DamageIndicator" };
            parent.AddChild(dmg);

            var feed = new UI.KillFeed { Name = "KillFeed" };
            parent.AddChild(feed);

            var board = new UI.Scoreboard { Name = "Scoreboard" };
            parent.AddChild(board);

            _damageIndicator = dmg;
            _killFeed = feed;
            _scoreboard = board;
        }

        /// <summary>受击方向指示器 (由 SetupOverlays 创建)。</summary>
        private UI.DamageIndicator? _damageIndicator;

        /// <summary>击杀播报 (由 SetupOverlays 创建)。</summary>
        private UI.KillFeed? _killFeed;

        /// <summary>计分板 (由 SetupOverlays 创建, Tab 键显示)。</summary>
        private UI.Scoreboard? _scoreboard;

        /// <summary>在场景树里按名字找 HUD 宿主控件 (match.tscn 里声明)。</summary>
        private Node? FindHost(string nodePath)
        {
            if (HudRoot == null) return null;
            return HudRoot.GetNodeOrNull<Node>(nodePath)
                   ?? HudRoot.GetNodeOrNull<Node>("../" + nodePath);
        }

        public override void _Process(double delta)
        {
            if (!_started) return;

            _attachRetryDelta = delta;
            _lastDelta = (float)delta;

            // 懒重试: PlayerController 可能在装配之后才被挂进来 (例如复活时重建)。
            // 只在"还没接上"时扫描, 接上后这条 if 直接短路, 不做无用的全树遍历。
            if (Input != null && !Input.HasController) TryAttachController();

            // 把本地单位的位置/朝向同步到 intel, 保证雷达与大地图逐帧一致
            var state = GameSession.Instance?.State;
            if (state == null) return;

            // 逻辑侧打点: 单位越多这项越贵 (14 单位 × 每帧写 intel)。
            using (IronFlow.Perf.PerfTimer.Begin("Match.同步intel"))
            {
                foreach (var u in Units)
                {
                    var i = u.Intel;
                    if (i == null) continue;
                    var p = u.GlobalPosition;
                    i.PosX = p.X;
                    i.PosY = p.Y;
                    i.PosZ = p.Z;
                    i.Health01 = u.MaxHealth > 0 ? u.Health / u.MaxHealth : 0f;
                    i.Armor01 = u.MaxArmor > 0 ? u.Armor / u.MaxArmor : 0f;
                    i.State = u.State;

                    // 越界/掉图保护 + 安全位置记录。
                    // 之前项目里没有任何这类保护 —— 单位掉出地图后就无限下落。
                    u.MarkSafePosition();
                    u.CheckOutOfWorld();
                }
            }

            // 重挂 PeerUnits: 让复活/重建的单位也进入机器人的可观察名单。
            if (_bots.Count > 0)
                foreach (var b in _bots) b.PeerUnits = Units;

            // 把本地状态喂给 HUD (它是纯被动视图, 不自己订阅任何事件)
            using (IronFlow.Perf.PerfTimer.Begin("Match.喂HUD"))
                FeedHud(state);

            // 网络层的离线兜底。它做两件无害的事: 刷新"最后更新时间"让雷达淡出逻辑正常,
            // 以及保证 Intel 条目存在 —— **不改单位位置** (位置由 UnitBody 自己写)。
            // 勾选了回环模式时同样调它: 回环只是自检消息链路, 本地模拟仍是权威。
            _merger?.TickOffline(state);

            // 注意: 不能写成 `cond ? m.Tick(...) : null` —— Tick 返回 void,
            // void 不是表达式, 条件运算符无法推断类型。必须用 if 语句。
            if (ModeNode is Modes.MatchMode m)
            {
                using (IronFlow.Perf.PerfTimer.Begin("Match.模式Tick"))
                    m.Tick((float)delta);
            }
        }

        /// <summary>
        /// 每帧把本地玩家状态转发给 HUD。
        ///
        /// <para>HudRoot 有 16 个喂数据接口, 但它是**纯被动视图** —— 不订阅 EventBus,
        /// 也不读 PlayerController。之前装配层只调了 AttachMapViews 一个,
        /// 于是血量/护甲/弹药/换弹/准星散布/武器槽/复活倒计时**全是空的**,
        /// HUD 上只剩一个模式标签。这里把它们逐帧接上。</para>
        ///
        /// <para>所有 Set* 方法内部都有"值没变就 return"的短路, 所以逐帧调用是安全的
        /// (不会每帧 QueueRedraw)。</para>
        /// </summary>
        private void FeedHud(RuntimeState state)
        {
            if (_hud == null) return;

            // ---- 比分与回合时间 (来自模式, 不依赖本地玩家) ----
            // RuntimeState.Scores 是 int[2], 下标按 Team 枚举值取 (Red=1, Blue=2)。
            _hud.SetScore(ScoreOf(state, Team.Red), ScoreOf(state, Team.Blue));
            _hud.SetTimer(state.MatchTimeRemaining);
            if (!string.IsNullOrEmpty(state.MatchPhaseText))
                _hud.SetPhaseText(state.MatchPhaseText);

            var ctrl = _playerCtrl;
            if (ctrl == null) return;

            var body = ctrl.Body;
            if (body == null) return;

            // ---- C4 / 目标物状态 (中央进度条 + 右上徽标) ----
            //
            // 【为什么这里必须补 (§AQ2)】
            // HudRoot.SetBombStatus 是**全仓库唯一零调用方**的 Set* 方法 ——
            // 其余 12 个 (SetScore/SetTimer/SetHealth/SetAmmo/…) 都在下面喂了。
            // 后果: _bomb 永远是默认值, HudRoot 里
            // `if (!showBanner && !showProgress) return;` 恒提前返回,
            // **爆破模式下包后 HUD 中央什么都不显示**。
            //
            // 它不报错、不崩, 只是"少了一块界面" —— 而"少一块界面"
            // 恰恰是最容易被当成"本来就没做"的缺陷 (§AL3 同一类)。
            FeedBombStatus(state, body);

            // ---- 生命 / 护甲 ----
            _hud.SetHealth(body.Health, body.MaxHealth);
            _hud.SetArmor(body.Armor, body.MaxArmor);

            // ---- 弹药 / 换弹 / 准星散布 ----
            _hud.SetAmmo(ctrl.MagAmmo, ctrl.ReserveAmmo);

            // 【弹匣容量必须显式喂 (§BS)】
            //
            // HudRoot.SetMagSize 是**零调用方**的 setter —— 而 HudRoot 里
            // 有个注释写着"装配层知道武器表, 由它给准确值", 装配层从来没给。
            // 于是走的是 `if (mag > _magSize) _magSize = mag` 的**单向棘轮**:
            //
            //   步枪满弹 30 发 -> _magSize 棘轮到 30
            //   切到手枪 13/13 -> 比例条画成 13/30 = 43%
            //
            // 玩家看到一条"快打光了"的条, 而**枪是满的**。
            // 比例条与颜色判据 (AmmoColorFor) 全都跟着失真 ——
            // 满弹匣会被判成"该换弹了"的黄/红色。
            //
            // MagSize 在弹药不适用 (近战/投掷) 时返回 -1, HudRoot 那边
            // 已经处理了 -1, 所以这里无条件喂是安全的。
            _hud.SetMagSize(ctrl.MagSize);

            _hud.SetReloading(ctrl.IsReloading);
            // 切出期间给视觉反馈 —— 否则那 0.30~0.80 秒里玩家按什么都没反应,
            // 而界面上一片正常 (见 HudRoot.SetDeploying 的说明)。
            _hud.SetDeploying(ctrl.IsDeploying);
            _hud.SetSpread(ctrl.SpreadDeg);
            _hud.SetActiveSlot(ctrl.ActiveSlot);

            // ---- 复活倒计时 (只喂显示, 不再计时/选点/Respawn) ----
            // 复活收敛到模式层后, 装配层只剩"读倒计时喂 HUD"这一个职责。
            // 原来这里是 TickLocalRespawn: 自己起计时 → 到点自己 PickSafeSpawnFor
            // 选点 → ctrl.Respawn —— 与模式层那条链并行且选点算法不同,
            // 而且**没有 MatchOver 闸门** (对局结束后结算画面上人还会站起来)。
            FeedRespawnCountdown(body);
        }

        /// <summary>
        /// <summary>
        /// 把权威的 <see cref="Core.BombIntel"/> 翻成 HUD 的 <see cref="UI.BombStatusView"/>。
        ///
        /// <para>方向是"运行时状态 → 视图", 与其余 12 个 <c>Set*</c> 一致。
        /// HUD 不自己读 <c>RuntimeState</c> (它是纯被动视图), 所以翻译必须在这里做。</para>
        /// </summary>
        private void FeedBombStatus(Core.RuntimeState state, Combat.UnitBody body)
        {
            if (_hud == null) return;
            var b = state.Bomb;
            if (b == null) return;

            bool localCarries = b.CarrierUnitId >= 0 && b.CarrierUnitId == body.UnitId;

            _hud.SetBombStatus(new UI.BombStatusView(
                present: b.Present,
                planted: b.Planted,
                defused: b.Defused,
                exploded: b.Exploded,
                siteId: b.SiteId ?? "",
                timeToExplode: b.TimeToExplode,
                progress01: b.DefuseProgress01,
                defusing: b.BeingDefused,
                carriedByLocal: localCarries));
        }

        /// <summary>
        /// 本地玩家的复活倒计时 → HUD。**不再计时、不再选点、不再 Respawn。**
        ///
        /// <para>复活已收敛到模式层 (唯一权威 = <c>MatchMode.RespawnUnit</c>):
        /// 死亡 → <c>TeamDeathmatch.OnDeath</c> 入队 → <c>TickRespawns</c> 到点 →
        /// <c>RespawnUnit</c> 选点/满血/清标记/通知控制器 → 播报"已重新部署"。
        /// 那里有 MatchOver 闸门; 本函数原来**没有**, 对局结束后 4 秒内
        /// 本地玩家照样会在结算画面上站起来 (§BE 遗留, 探针实测复现)。</para>
        ///
        /// <para>本函数只保留一个职责: 从模式层读本地玩家的复活倒计时喂 HUD。
        /// 倒计时数据源是 <c>TeamDeathmatch.RespawnCountdown(unitId)</c> ——
        /// 之前 HUD 读的是装配层自己的 <c>_localRespawnTimer</c>,
        /// 收敛后那个字段已删, 不改数据源就会出现"倒计时恒 0 但人躺着不动"
        /// (和"复活坏了"现象一样, 根因却在显示层, 见核查报告风险点 2)。</para>
        ///
        /// <para>爆破模式没有复活队列接口 (回合制不自动复活) → 喂 -1, 不显示倒计时。</para>
        /// </summary>
        private void FeedRespawnCountdown(Combat.UnitBody body)
        {
            if (_hud == null) return;

            if (body.State == UnitState.Alive)
            {
                _hud.SetRespawnCountdown(-1f);
                return;
            }

            if (ModeNode is Modes.Demolition) { _hud.SetRespawnCountdown(-1f); return; }

            if (ModeNode is Modes.TeamDeathmatch tdm)
                _hud.SetRespawnCountdown(Math.Max(0f, tdm.RespawnCountdown(body.UnitId)));
            else
                _hud.SetRespawnCountdown(-1f);   // 没有复活队列概念的模式: 不显示
        }

        /// <summary>
        /// 挑一个离"已知敌人"最远的出生点。
        /// 已知敌人 = 我方 intel 里 <c>Known != IntelSource.None</c> 的敌方单位 —— 防透视。
        /// </summary>
        /// <summary>两个单位的最小间距 (米)。小于这个距离就算"挤在一起"。</summary>
        private const float MinSpawnSpacing = 1.2f;

        /// <summary>
        /// 挑一个出生点。
        ///
        /// <para><b>迭代了两版才对</b>, 记录以免回退:</para>
        /// <para>第一版只避开"已知敌人", 完全不管友军 → 所有单位挤在同一点,
        /// 14 个角色重叠, 物理引擎互相挤压, 玩家动不了也开不了枪。</para>
        /// <para>第二版加了占用感知但用"打分"方式 (离敌人距离 + 占用距离×0.01)。
        /// 结果仍然重叠 —— 因为出生点之间只隔 2~3 米, 而权重 0.01 让占用距离
        /// 几乎不影响排名, 于是每次都挑中同一个"离敌人最远"的点。</para>
        ///
        /// <para><b>第三版 (当前): 硬淘汰 + 确定性递进。</b>
        /// 不用打分, 而是: 把所有候选点按"到最近已占用位置的距离"降序排,
        /// 从最空的那个开始挑; 挑完后立刻把它记为已占用, 下一个单位自然挑到次空的。
        /// 这样**同队第 N 个单位一定和第 1..N-1 个不重叠**, 与打分数值无关。</para>
        ///
        /// <para>敌人判据仍只看 <c>Known != None</c> 的 (防透视, 不能全图透视挑点)。</para>
        /// </summary>
        private Vector3 PickSafeSpawnFor(Team team)
        {
            if (Map == null) return Vector3.Zero;
            var pts = Map.SpawnPoints(team);
            if (pts.Count == 0) return Vector3.Zero;

            var state = GameSession.Instance?.State;

            // 已占用位置: 所有存活单位, **不分敌友** —— 挤在一起对谁都糟
            var occupied = new List<Vector3>();
            // 已知敌人位置: 只取 Known != None 的 (防透视)
            var enemies = new List<Vector3>();

            if (state != null)
            {
                foreach (var kv in state.Units)
                {
                    var u = kv.Value;
                    if (u == null || u.State != UnitState.Alive) continue;

                    Vector3 pos = new(u.PosX, u.PosY, u.PosZ);
                    occupied.Add(pos);

                    if (u.Team != team && u.Team != Team.None && u.Known != IntelSource.None)
                        enemies.Add(pos);
                }
            }

            // 候选点: 算出"到最近占用位置的距离"和"到最近已知敌人的距离"
            var cands = new List<(Vector3 Pos, float EmptyScore, float EnemyDist)>();
            foreach (var pt in pts)
            {
                // 出生高度取该点地面高度 (含高台盒体/坡道) —— 与复活 (MatchMode.GroundToWorld)
                // 共用 MapData.GroundHeightAt 这同一张高度图 (§CW)。
                Vector3 cand = MapData.TopDownToWorld(pt.X, pt.Y, MapData.GroundHeightAt(Map, pt) + 0.1f);

                float nearestOccupied = float.MaxValue;
                foreach (var o in occupied)
                {
                    float d = cand.DistanceTo(o);
                    if (d < nearestOccupied) nearestOccupied = d;
                }

                float nearestEnemy = float.MaxValue;
                foreach (var e in enemies)
                {
                    float d = cand.DistanceTo(e);
                    if (d < nearestEnemy) nearestEnemy = d;
                }
                if (nearestEnemy == float.MaxValue) nearestEnemy = 9999f;

                // EmptyScore: 越大越空。被占住的点会得到一个很小的值, 自然排到最后。
                float emptyScore = nearestOccupied == float.MaxValue
                    ? 1000f
                    : nearestOccupied;

                cands.Add((cand, emptyScore, nearestEnemy));
            }

            if (cands.Count == 0) return Vector3.Zero;

            // 排序: 先按"够空" (超过最小间距的都算够空, 它们之间再比离敌人远近),
            //       不够空的排后面。这样既保证不重叠, 又尽量远离敌人。
            cands.Sort((a, b) =>
            {
                bool aFree = a.EmptyScore >= MinSpawnSpacing;
                bool bFree = b.EmptyScore >= MinSpawnSpacing;

                if (aFree != bFree) return aFree ? -1 : 1;      // 空的优先

                if (aFree && bFree)
                    return b.EnemyDist.CompareTo(a.EnemyDist);   // 都空 → 离敌人远的优先

                return b.EmptyScore.CompareTo(a.EmptyScore);     // 都挤 → 相对更空的优先
            });

            return cands[0].Pos;
        }

        // FaceTowardMapCenter 已删除: 它唯一的调用方是 TickLocalRespawn (装配层复活),
        // 那条链收敛到模式层后无人再用。模式层复活朝向用 MatchMode.YawTowardMapCenter。

        /// <summary>朝地图中心看 (复活后默认面向战场)。</summary>

        /// <summary>按 Team 枚举值取下标读比分 (Scores 是 int[2], Red=1 / Blue=2)。</summary>
        /// <summary>
        /// 取某队的比分。
        ///
        /// <para><b>下标必须显式映射, 不能用 (int)team</b> (§BC)。</para>
        /// <para><c>RuntimeState.Scores</c> 的约定是 <c>[0]=红, [1]=蓝</c>
        /// (见 <c>Demolition.cs:539</c> 的 <c>Scores[0]/Scores[1]</c> 与
        /// <c>MatchMode.cs:112</c> 的归零), 而 <c>Team</c> 枚举是
        /// <c>None=0, Red=1, Blue=2</c>。</para>
        ///
        /// <para>原来写的是 <c>int idx = (int)team</c>, 于是:
        /// 红队 (1) 读到 <c>Scores[1]</c> = **蓝队的分**;
        /// 蓝队 (2) 读到 <c>Scores[2]</c> —— 越界, 走 <c>return 0</c> 恒为 0。</para>
        ///
        /// <para>玩家感受: 顶部比分**红蓝接反**, 而且自己那半边整局恒 0。
        /// 仓库里另两个读比分的地方 (MatchMode.ScoreOf / Scoreboard) 都是对的,
        /// 只有 HUD 这条错 —— 所以一直没暴露。</para>
        /// </summary>
        private static int ScoreOf(RuntimeState state, Team team)
        {
            int idx = team switch
            {
                Team.Red => 0,
                Team.Blue => 1,
                _ => -1,
            };
            if (idx < 0 || idx >= state.Scores.Length) return 0;
            return state.Scores[idx];
        }
    }
}