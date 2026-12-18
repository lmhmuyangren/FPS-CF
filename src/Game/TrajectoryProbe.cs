using Godot;

namespace IronFlow.Game
{
    /// <summary>
    /// 机器人弹道自检 (常驻)。
    ///
    /// <para><b>它抓到的 bug</b> (§AS): <c>BotWeaponAdapter.FireAt</c> 给机器人
    /// 造临时相机时, 把相机放在了 <c>worldTargetPoint</c> ——
    /// 也就是**敌人的身体上**。而 <c>WeaponInstance.TryFire</c> 用
    /// <c>Cam.GetAimOrigin()</c> 当射线**起点**, 于是子弹从敌人身上出发、
    /// 沿"射手眼睛→目标"的方向飞 —— <b>朝远离那个敌人的方向</b>飞走。</para>
    ///
    /// <para>实测后果: 团队竞技 10 个单位打了 60 秒, <b>只有 1 个击杀事件</b>,
    /// 两个机器人贴到 4.7m 内持续 25 秒也几乎不掉血。</para>
    ///
    /// <para><b>为什么这个判据是确定性的</b> (对照 §AW 的教训):
    /// §AT 曾经用"单局比分合计"当判据, 结果好代码分布 0~6、坏代码 0~2,
    /// 两个分布完全重叠 —— 拿随机量判确定性事实, 阈值怎么调都是赌博。
    /// 而"弹道起点离射手多远"是个<b>几何量</b>: 起点在射手眼睛上就是 ~0m,
    /// 在敌人身上就是两人之间的距离。与运气、帧率、出生点全都无关。</para>
    ///
    /// <para><b>怎么测</b>: 机器人开火时会临时造一个相机并立刻 QueueFree,
    /// 从外面看不到。所以这里不去抓那一刻, 而是<b>直接复算适配器的输入输出</b>:
    /// 拿一个机器人的身体, 问"如果现在开火, 弹道起点会在哪" ——
    /// 用 <c>IBotWeapon</c> 契约能拿到的信息复算一遍。</para>
    /// </summary>
    public partial class TrajectoryProbe : Node
    {
        private int _frames;
        private bool _done;

        /// <summary>检查过的机器人数。-1 = 还没跑。</summary>
        public int BotsChecked { get; private set; } = -1;

        /// <summary>弹道起点离射手身体过远 (>2m) 的机器人数。必须为 0。</summary>
        public int BotsWithBadOrigin { get; private set; } = -1;

        /// <summary>最坏的那个偏差 (米)。用来在日志里给出量级。</summary>
        public float WorstOriginOffsetM { get; private set; } = -1f;

        /// <summary>允许的偏差上限。弹道起点应当在射手身上, 2m 已经非常宽松。</summary>
        public const float MaxOriginOffsetM = 2.0f;

        public void Arm() => _done = false;

        public override void _Process(double delta)
        {
            // 【等"第一条枪声", 而且按**真实秒表**等, 不按帧数】
            //
            // 第一版写 `if (_frames < 200) return;`, 第二版改成"等枪声 + 1200 帧上限"。
            // 两版都在 tdmwin 里报"还没收到任何机器人枪声" —— 而那个测试**明明在打仗**
            // (同一轮的日志里有"受伤峰值 2/10")。
            //
            // 原因是 tdmwin 设了 `Engine.time_scale = 12`:
            // 1200 帧只对应 **1.7 秒真实时间**, 而机器人最早的交火在 10 秒之后。
            // 用帧数当"等多久"的判据, 会被时间缩放直接骗过。
            //
            // 所以判据换成 Time.GetTicksMsec() 的**真实墙钟**。
            if (_done) return;

            if (_startMs == 0) _startMs = Time.GetTicksMsec();

            // 【等待条件必须盯住"要验的那个量"】
            //
            // 走过三次弯路 (§AX):
            //   1. 等固定帧数 -> 被 Engine.time_scale=12 骗过 (1200 帧 = 1.7 秒);
            //   2. 改成真实墙钟 -> 仍然太早: 本地玩家 (#1) 一开火表就非空,
            //      检查立刻跑, 而机器人最早的枪声在 10 秒之后;
            //   3. 现在: 等到**至少一个机器人在 "bots" 组里且已记录起点**,
            //      或者真实时间到上限。
            //
            // 教训还是 §8.10 那条的变体: **等待条件要和断言看的是同一个量**。
            // "有没有发生过开火" 和 "有没有机器人开火" 是不同的量。
            // 等到"每个在场机器人都至少开了一火", 或者真实时间到上限。
            //
            // 【为什么要等齐而不是等到第一个就走】
            // 第一版等到"至少一个机器人开火"就查, 于是常常只量到 1 条起点。
            // 量 1 条确实能抓到大偏差 (§AX 的负向测试: 52.8m 当场抓到),
            // 但**样本太少** —— 万一只有第一个机器人起点是对的、后面几个是错的,
            // 就会漏。等齐了再查, 日志里的"n 条"才有意义。
            //
            // 上限兜底: 有些机器人可能整局都没找到目标 (那很正常),
            // 所以不能无限等 —— 到上限就用已有样本查。
            if (!AllBotsMeasuredOrTimedOut())
            {
                if (_startMs == 0) _startMs = Time.GetTicksMsec();
                if (Time.GetTicksMsec() - _startMs < MaxWaitMs) return;
            }

            _done = true;
            Check();
        }

        /// <summary>"bots" 组里每个单位都已经有记录到的开火起点了吗?</summary>
        private bool AllBotsMeasuredOrTimedOut()
        {
            int total = 0;
            foreach (Node n in GetTree().GetNodesInGroup("bots"))
            {
                if (n is not Combat.UnitBody body) continue;
                total++;
                if (_firedOrigins.ContainsKey(body.UnitId)) continue;
                return false;       // 还有机器人没开火
            }
            return total > 0;
        }

        /// <summary>开始等待的墙钟时刻 (0 = 还没开始)。</summary>
        private ulong _startMs;

        /// <summary>
        /// 等第一条枪声的硬上限 (30 秒真实时间)。
        /// 超过它就查一次 —— 报"未验证"也比永远不出声好。
        /// </summary>
        private const ulong MaxWaitMs = 30_000;

        /// <summary>
        /// 正面验证: 每个机器人的<b>真实弹道起点</b>必须在它自己身上。
        ///
        /// <para>关键: 必须量**开火那一刻**的起点。适配器只在
        /// <c>FireAt</c> 执行期间把临时相机挂上去, 用完立刻摘掉 ——
        /// 所以"开火后去看 Cam"永远是 null, 量不到东西。</para>
        ///
        /// <para>做法: 订阅 <c>WeaponFiredEvent</c>, 它的 <c>Origin</c> 字段
        /// 就是武器实际取的那个射线起点 (<c>WeaponInstance.cs:333</c> 里
        /// <c>Origin = origin</c>, 而 <c>origin</c> 来自 <c>Cam.GetAimOrigin()</c>)。
        /// 拿它和该射手的身体位置比 —— 这是**真实开火用的起点**, 不是复算的。
        /// §AS 当初就是这么抓到的。</para>
        ///
        /// <para><b>这是确定性判据</b>: 起点在射手眼睛上就是 ~0.1m,
        /// 在敌人身上就是两人间距 (几米到几十米)。与运气/帧率/出生点无关,
        /// 不像"单局比分"那样会漂 (§AW)。</para>
        /// </summary>
        private void Check()
        {
            int checkedN = 0, bad = 0, measured = 0;
            float worst = 0f;

            // 【"bots" 组里装的是 UnitBody, 不是 BotBrain】
            //
            // 装配层写的是 `body.AddToGroup("bots")` —— 进组的是**身体节点**。
            // 而这里原来写的是 `if (n is not AI.BotBrain brain) continue;`,
            // 于是**每个节点都被跳过**, checkedN 恒为 0, 检查永远空转。
            //
            // 这类错误的形态很典型: 组的语义("这些是机器人")和组的**内容类型**
            // 是两件事。加组的人想的是"标记这个单位", 读组的人想的是"拿到 AI 对象"。
            // 修法有两种 (改加组 / 改读法), 这里选**读法** —— 因为探针要的是
            // 身体位置与 UnitId, 那本来就在 UnitBody 上, 不必绕道 BotBrain。
            foreach (Node n in GetTree().GetNodesInGroup("bots"))
            {
                if (n is not Combat.UnitBody body) continue;
                checkedN++;

                // 这一版是"静态观测": 不主动开火, 只检查**已经记录下来的**枪声起点。
                if (!_firedOrigins.TryGetValue(body.UnitId, out FireSample sample))
                    continue;    // 还没开过火, 跳过 (不算失败)

                measured++;

                // 拿不到开火那一刻的参照位置 = 无法判定, **不算偏差**。
                if (sample.ShooterEye.Y < -9000f)
                {
                    GD.PrintErr($"[Match][自检] 弹道: 机器人 #{body.UnitId} 开火时找不到它的身体, " +
                                $"无法判定起点 (不计入偏差)");
                    continue;
                }

                float off = sample.Origin.DistanceTo(sample.ShooterEye);
                if (off > worst) worst = off;

                if (off > MaxOriginOffsetM)
                {
                    bad++;
                    GD.PrintErr($"[Match][自检] 弹道: 机器人 #{body.UnitId} 的开火起点离自己的眼睛 " +
                               $"{off:0.0}m —— 起点应当在身上 (§AS 的形态: 起点被放在敌人身上)");
                }
            }

            BotsChecked = checkedN;
            BotsWithBadOrigin = bad;
            WorstOriginOffsetM = worst;

            if (measured == 0)
            {
                // 一条枪声都没收到 = 没数据。**不能**报成通过 (§AL3 / §8.33:
                // "没数据" 和 "数据全对" 打出同样的话, 就等于假通过)。
                //
                // 把两个计数打出来, 才能区分"订阅没成"和"订阅成了但没人发":
                //   收到 0 条 -> 订阅/发布链断了
                //   收到但全是哨兵 -> 过滤条件写错了
                GD.PrintErr($"[Match][自检] 弹道: 还没收到任何机器人枪声, 本次未验证 " +
                            $"(收到事件 {_receivedEvents} 条, 其中通过过滤 {_acceptedEvents} 条)");
                return;
            }

            if (bad > 0)
                GD.PrintErr($"[Match][自检] 弹道: {bad}/{checkedN} 个机器人的开火起点不在自己身上 " +
                            $"(最坏 {worst:0.0}m) —— **打不中人**");
            else
                GD.Print($"[Match][自检] 弹道: 量到 {measured} 条真实枪声起点, 全部在射手自身 " +
                         $"(最大偏差 {worst:0.00}m, 容差 {MaxOriginOffsetM}m; " +
                         $"场上机器人 {checkedN} 个, 其中 {measured} 个已开火)");
        }

        // ------------------------------------------------------------------
        //  枪声起点收集
        // ------------------------------------------------------------------

        /// <summary>
        /// 开火那一刻射手的**眼睛位置**。
        ///
        /// <para><b>必须存"当时"的位置, 不能存单位 id 然后事后回查</b> (§AX 踩到)。</para>
        /// <para>机器人是**会动**的。如果只存 UnitId, 检查时拿它**此刻**的位置去比,
        /// 那么"开火后走了 7 米"会被误判成"起点偏离 7 米"。
        /// 实测: 等到所有机器人都开火才查, 报出 7.0 / 8.6 / 18.4m 一堆偏差 ——
        /// 而代码是对的。那不是弹道 bug, 是**判据用错了时刻**。</para>
        /// </summary>
        private struct FireSample
        {
            public Vector3 Origin;      // 弹道起点 (事件里带的)
            public Vector3 ShooterEye;  // 开火那一刻射手的眼睛
        }

        private readonly System.Collections.Generic.Dictionary<int, FireSample> _firedOrigins = new();
        private EventBus? _bus;

        /// <summary>
        /// 订阅开火事件, 把"哪个单位、用什么起点开的火"记下来。
        /// 由装配层在拿到 Bus 之后调 <see cref="Attach"/>。
        /// </summary>
        public void Attach(EventBus? bus)
        {
            if (bus == null || ReferenceEquals(_bus, bus)) return;
            if (_bus != null) _bus.WeaponFired -= OnWeaponFired;
            _bus = bus;
            _bus.WeaponFired += OnWeaponFired;
            // 接线确认: 没这条的话, "订阅根本没成" 和 "订阅了但没人发事件"
            // 在日志里长得一模一样 (§8.33 的假通过)。
            GD.Print("[Match][自检] 弹道探针已订阅 WeaponFired");
        }

        private void OnWeaponFired(WeaponFiredEvent e)
        {
            _receivedEvents++;
            if (e.AttackerUnitId < 0) return;       // 哨兵 id (装配自检用的), 跳过
            _acceptedEvents++;
            // 只记每个单位的第一发: 之后每帧都在打, 记一次就够判定。
            if (_firedOrigins.ContainsKey(e.AttackerUnitId)) return;

            // 【必须在这一刻解析射手身体并记下眼睛位置】
            // 事后回查会把"机器人开火后走开的距离"误判成起点偏差 (§AX)。
            Vector3 shooterEye = ResolveEye(e.AttackerUnitId);
            _firedOrigins[e.AttackerUnitId] = new FireSample
            {
                Origin = e.Origin,
                ShooterEye = shooterEye,
            };
        }

        /// <summary>按 UnitId 找身体并返回它此刻的眼睛位置; 找不到返回 far-away 哨兵值。</summary>
        private Vector3 ResolveEye(int unitId)
        {
            foreach (Node n in GetTree().GetNodesInGroup("units"))
            {
                if (n is not Combat.UnitBody body) continue;
                if (body.UnitId != unitId) continue;
                return AI.BotPerception.EyeHeightOf(body);
            }
            // 找不到 = 无法判定。用一个明显不可能的坐标, 让 Check 那边能区分
            // "偏差很大" 和 "拿不到参照"。
            return new Vector3(0f, -9999f, 0f);
        }

        /// <summary>收到的事件总数 (含被过滤的哨兵)。诊断用 —— 排查"订阅到底成没成"时看它。</summary>
        public int ReceivedEvents => _receivedEvents;

        private int _receivedEvents;
        private int _acceptedEvents;

        /// <summary>通过过滤的事件数。诊断用。</summary>
        public int AcceptedEvents => _acceptedEvents;

        /// <summary>已记录到枪声起点的单位数 (给日志用)。</summary>
        public int RecordedCount => _firedOrigins.Count;
    }
}