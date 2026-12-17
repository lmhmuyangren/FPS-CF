using System;
using System.Collections.Generic;
using Godot;

namespace IronFlow.Net
{
    // =====================================================================================
    // 铁流行动 / IRONFLOW PROTOCOL —— 本地回环传输 (默认路径, 真实可用)
    //
    // 【这是什么 / 为什么需要它】
    // 这是本原型的**默认**传输实现: 在同一台机器上模拟一个服务器, 但**不是**直接函数调用,
    // 而是真的走 序列化 → 队列 → 延迟 → 丢包 → 反序列化 → 事件 的完整链路。
    // 目的: 让 ack / tick / 回滚 / 插值 / 防作弊 这些时序相关的代码路径被**真实地跑到**,
    // 而不是被"同一帧内同步返回"掩盖掉。真联机时换成真实 UDP 实现, 上层一行不改。
    //
    // 【明确标注: 本原型默认是单机】
    //   默认场景不接任何真实网络。本类只是把"网络"变成可配置的本地模拟,
    //   把 SimulatedLatencyMs/Jitter/Loss 全调到 0 时, 行为就等价于单机直连。
    //   这就是"如只做单机原型, 必须明确标注并保留网络接口"的落点。
    //
    // 【两端同进程】
    //   一个 LocalLoopbackTransport 实例里同时存在两个 peer:
    //     - LoopbackServerPeerId (0) = 模拟的权威服务器, 宿主的服务器逻辑绑到它;
    //     - LoopbackClientPeerId (1) = 本地玩家, IsLocal = true。
    //   两个方向各自独立排队, 所以 ack 的往返延迟是真实测量出来的, 不是硬编码。
    //
    // 【模拟的是什么, 不模拟什么】
    //   模拟: 单向延迟、延迟抖动、随机丢包、双向独立路径 (因此 RTT ≈ 2×单向)。
    //   不模拟: 乱序重排、重复包、带宽拥塞、NAT/打洞。真联机才需要那些。
    // =====================================================================================

    /// <summary>
    /// 本地回环传输 —— 同机模拟服务器, 带可配置延迟/抖动/丢包。
    /// 这是原型的默认路径, 也是"网络接缝真实可用"的证明。
    /// </summary>
    public partial class LocalLoopbackTransport : NetTransport
    {
        // ---------------------------------------------------------------------------
        // 模拟参数 (宿主可用 [Export] 覆盖, 也可以在 Inspector 里调)
        // ---------------------------------------------------------------------------

        /// <summary>单向模拟延迟 (毫秒)。默认 25 ms ≈ 真实局域网水平。</summary>
        [Export] public double SimulatedLatencyMs { get; set; } = 25.0;

        /// <summary>延迟抖动 (毫秒, ±)。每个包在 [lat-jit, lat+jit] 内均匀采样。</summary>
        [Export] public double SimulatedJitterMs { get; set; } = 4.0;

        /// <summary>丢包率 (百分比, 0..100)。默认 0 —— 原型默认要稳。</summary>
        [Export] public double SimulatedLossPercent { get; set; } = 0.0;

        /// <summary>true = 引擎暂停时模拟时钟也停 (调试用)。默认 false: 网络不受暂停影响。</summary>
        [Export] public bool PauseStopsSimulation { get; set; } = false;

        /// <summary>发送队列上限 (每方向)。超过则丢最老的包 (背压保护, 防内存无界增长)。</summary>
        [Export] public int MaxQueuedPackets { get; set; } = 512;

        /// <summary>丢包统计窗口 (秒)。</summary>
        [Export] public double LossStatsWindowSec { get; set; } = 2.0;

        // ---------------------------------------------------------------------------
        // 常量
        // ---------------------------------------------------------------------------

        /// <summary>模拟服务器端的 peer id。</summary>
        public const int LoopbackServerPeerId = 0;

        /// <summary>本地客户端的 peer id。</summary>
        public const int LoopbackClientPeerId = 1;

        private const string LoopbackEndpoint = "loopback:0";

        // ---------------------------------------------------------------------------
        // 内部状态
        // ---------------------------------------------------------------------------

        private readonly List<QueuedPacket> _upQueue = new();   // 客户端 → 服务器
        private readonly List<QueuedPacket> _downQueue = new(); // 服务器 → 客户端
        private readonly Random _rng = new();

        private bool _listening;
        private bool _connected;
        private int _localPeer = LoopbackClientPeerId;

        // 丢包统计
        private int _sentCount;
        private int _droppedCount;
        private double _statsWindowSec;

        // Ping 往返测量: key = 发起时刻 (double 秒), value = 本地发出时刻
        private readonly Dictionary<double, double> _pingInFlight = new();
        private bool _autoPing;
        private double _nextPingAtSec;

        /// <summary>一个待投递的包。</summary>
        private struct QueuedPacket
        {
            public byte[] Data;
            public int Length;
            public double DeliverAtSec;   // 模拟时钟下的投递时刻
            public int TargetPeer;        // 投递给谁 (对端 peer id)
        }

        // ---------------------------------------------------------------------------
        // 生命周期
        // ---------------------------------------------------------------------------

        public override void _Ready()
        {
            base._Ready();
            NowSec = Time.GetTicksMsec() / 1000.0;
        }

        /// <summary>本端地址描述。回环模式没有真端口, 这里给出可读的模拟描述。</summary>
        public override string Endpoint
            => _listening ? "loopback:0 (simulated server)" : LoopbackEndpoint;

        /// <summary>
        /// 连接到一个服务器。回环模式不需要真地址, 但**保留签名**以便宿主代码与真联机完全一致。
        /// </summary>
        public override bool Connect(string address, int port = DefaultPort)
        {
            if (_connected) return true;

            // 建服务器侧 peer (模拟的权威端)
            var server = AddPeer(LoopbackServerPeerId, "LoopbackServer", $"loopback:{LoopbackServerPeerId}");
            server.Handshook = true;

            // 建本地客户端 peer
            var client = AddPeer(_localPeer, "LoopbackLocal", LoopbackEndpoint, isLocal: true);
            client.Handshook = true;

            _localPeerId = _localPeer;
            _connected = true;
            Mode = IsServer ? NetMode.Listening : NetMode.Client;

            // 回环模式下立刻发一个 Hello, 让上层握手逻辑真实跑一遍 (而不是被跳过)。
            var hs = new NetHandshakeMessage
            {
                ProtocolVersion = NetProtocol.ProtocolVersion,
                PlayerName = "Loopback",
                RequestedTeam = IronFlow.Core.Team.Red,
                Headless = false,
            };
            EnqueuePacket(_localPeer, NetPacket.Create(NetPacketKind.Hello, hs.Pack()), uplink: true);

            RaiseConnectionEvent(NetEventReason.Connected, LoopbackServerPeerId, "回环连接已建立", server);
            RaisePeerConnected(client);

            GD.Print($"[Net] 本地回环已连接 (延迟 {SimulatedLatencyMs:F0}ms ±{SimulatedJitterMs:F0}ms, " +
                     $"丢包 {SimulatedLossPercent:F1}%)");
            return true;
        }

        /// <summary>开始"监听"。回环模式没有真端口, 只是把模式切到 Listening 并建好服务器 peer。</summary>
        public override bool Listen(int port = DefaultPort)
        {
            if (_listening) return true;
            _listening = true;
            IsServer = true;                       // 回环模式: 本实例同时是权威端
            Mode = NetMode.Listening;

            var server = AddPeer(LoopbackServerPeerId, "LoopbackServer", $"loopback:{LoopbackServerPeerId}");
            server.Handshook = true;

            GD.Print($"[Net] 本地回环服务器已就绪 (端口 {port} 为模拟值, 不占用真实端口)");
            return true;
        }

        /// <summary>关闭。幂等。</summary>
        public override void Close()
        {
            bool wasOpen = _connected || _listening || _upQueue.Count > 0 || _downQueue.Count > 0;
            _connected = false;
            _listening = false;
            _upQueue.Clear();
            _downQueue.Clear();
            _pingInFlight.Clear();
            _autoPing = false;
            Mode = NetMode.Closed;

            if (!wasOpen) return;

            var p = _peers.TryGetValue(LoopbackServerPeerId, out var s) ? s : null;
            RaiseConnectionEvent(NetEventReason.Disconnected, LoopbackServerPeerId, "回环连接已关闭", p);
            // 可能没有服务器 peer (连接前就 Close 了), 那就不发断开通知。
            if (p != null) RaisePeerDisconnected(p);
            _peers.Clear();
        }

        // ---------------------------------------------------------------------------
        // 发送
        // ---------------------------------------------------------------------------

        /// <summary>
        /// 发送。回环模式下的方向判定:
        ///   - 目标是 <see cref="NetTransport.BROADCAST"/> 或 <see cref="LoopbackServerPeerId"/> ⇒ 上行 (客户端→服务器);
        ///   - 目标是 <see cref="LoopbackClientPeerId"/> ⇒ 下行 (服务器→客户端)。
        /// 两个方向独立排队, 因此 ack 的往返延迟是真实的。
        /// </summary>
        public override void Send(byte[] data, int targetPeer = BROADCAST)
        {
            if (data == null || data.Length == 0) return;
            if (!_connected) return;
            if (data.Length > MaxPacketSize)
            {
                GD.Print($"[Net] 丢弃超长包 {data.Length} B (上限 {MaxPacketSize})");
                return;
            }

            bool uplink = targetPeer == BROADCAST || targetPeer == LoopbackServerPeerId;
            EnqueuePacket(uplink ? LoopbackServerPeerId : LoopbackClientPeerId, data, uplink);
        }

        /// <summary>
        /// 把包塞进对应方向的延迟队列。
        /// <paramref name="targetPeer"/> = 这个包投递给谁; <paramref name="uplink"/> = 走哪个队列。
        /// </summary>
        private void EnqueuePacket(int targetPeer, byte[] data, bool uplink)
        {
            _sentCount++;
            var list = uplink ? _upQueue : _downQueue;

            // 背压: 队列满了丢最老的, 保证内存有界。
            while (list.Count >= Math.Max(1, MaxQueuedPackets))
            {
                list.RemoveAt(0);
                _droppedCount++;
            }

            list.Add(new QueuedPacket
            {
                Data = data,
                Length = data.Length,
                DeliverAtSec = NowSec + SampleLatency(),
                TargetPeer = targetPeer,
            });
        }

        /// <summary>在 [lat-jit, lat+jit] 内均匀采样一个单向延迟 (秒)。</summary>
        private double SampleLatency()
        {
            double baseMs = Math.Max(0.0, SimulatedLatencyMs);
            double jit = Math.Max(0.0, SimulatedJitterMs);
            double ms = baseMs;
            if (jit > 0) ms += (_rng.NextDouble() * 2.0 - 1.0) * jit;
            return Math.Max(0.0, ms) / 1000.0;
        }

        // ---------------------------------------------------------------------------
        // 每帧推进
        // ---------------------------------------------------------------------------

        protected override void OnUpdate(double delta)
        {
            if (PauseStopsSimulation)
            {
                var tree = GetTree();
                if (tree != null && tree.Paused) return;
            }

            if (_autoPing && NowSec >= _nextPingAtSec)
            {
                _nextPingAtSec = NowSec + 1.0;
                SendPing();
            }

            PumpQueue(_upQueue);
            PumpQueue(_downQueue);
            UpdateLossStats(delta);
        }

        /// <summary>把队列里到期 (且没被丢包模拟吃掉) 的包投递出去。从后往前扫, 原地移除。</summary>
        private void PumpQueue(List<QueuedPacket> queue)
        {
            if (queue.Count == 0) return;

            for (int i = queue.Count - 1; i >= 0; i--)
            {
                if (queue[i].DeliverAtSec > NowSec) continue;

                QueuedPacket qp = queue[i];
                queue.RemoveAt(i);

                // 丢包模拟: 按配置的丢包率掷骰子。
                if (SimulatedLossPercent > 0.0)
                {
                    double p = Math.Clamp(SimulatedLossPercent / 100.0, 0.0, 1.0);
                    if (_rng.NextDouble() < p)
                    {
                        _droppedCount++;
                        continue;   // 丢掉, 不投递
                    }
                }

                Deliver(qp);
            }
        }

        /// <summary>投递一个包。Ping 包会被自动回 Pong (真实的 RTT 测量)。</summary>
        private void Deliver(QueuedPacket qp)
        {
            if (NetPacket.TryParseInPlace(qp.Data, qp.Length, out var kind, out int off, out int len))
            {
                if (kind == NetPacketKind.Ping)
                {
                    RespondPong(qp.Data, off, len);
                    return;   // Ping 被消费掉, 不上抛给游戏层
                }
            }

            RaisePacket(qp.TargetPeer, qp.Data, qp.Length);
        }

        /// <summary>收到 Ping, 原样回填时间戳后回一个 Pong (反向也走队列, 所以 RTT 是真实往返)。</summary>
        private void RespondPong(byte[] pingData, int offset, int length)
        {
            int bodyLen = Math.Max(0, length - offset);
            if (bodyLen == 0) return;

            var msg = new ClockSyncMessage();
            byte[] body = new byte[bodyLen];
            Array.Copy(pingData, offset, body, 0, bodyLen);
            if (!msg.Unpack(body, bodyLen)) return;

            var reply = new ClockSyncMessage
            {
                ClientSendTime = msg.ClientSendTime,   // 原样带回, 发起方据此算 RTT
                IsPong = true,
                PeerTime = NowSec,
            };
            EnqueuePacket(LoopbackClientPeerId, NetPacket.Create(NetPacketKind.Pong, reply.Pack()), uplink: false);
        }

        // ---------------------------------------------------------------------------
        // 时钟同步 (RTT / 抖动 真实测量)
        // ---------------------------------------------------------------------------

        /// <summary>发起一次 Ping。收到 Pong 时由 <see cref="OnPingReceived"/> 完成测量。</summary>
        public void SendPing()
        {
            if (!_connected) return;
            double sentAt = NowSec;
            var msg = new ClockSyncMessage { ClientSendTime = sentAt, IsPong = false };
            // 用发起时刻当 key: Pong 会原样带回 ClientSendTime, 所以能精确配对。
            _pingInFlight[sentAt] = sentAt;
            EnqueuePacket(LoopbackServerPeerId, NetPacket.Create(NetPacketKind.Ping, msg.Pack()), uplink: true);
        }

        /// <summary>
        /// 收到 Pong 时调 (由上层在 OnPacket 里按 kind 分派后转进来)。完成 RTT/抖动/丢包采样。
        /// </summary>
        public void OnPingReceived(ClockSyncMessage pong)
        {
            if (pong == null || !pong.IsPong) return;
            if (!_pingInFlight.TryGetValue(pong.ClientSendTime, out double sentAt)) return;
            _pingInFlight.Remove(pong.ClientSendTime);

            double rttMs = (NowSec - sentAt) * 1000.0;
            double loss = _sentCount > 0 ? (double)_droppedCount / _sentCount : 0.0;
            SampleRoundTrip(rttMs, loss);
        }

        /// <summary>开启/关闭自动 Ping (每 1 秒一次)。宿主开局调一次即可。</summary>
        public void SetAutoPing(bool enabled)
        {
            _autoPing = enabled;
            if (enabled) _nextPingAtSec = NowSec + 1.0;
        }

        /// <summary>滑动窗口丢包统计 (定期清零, 避免长期平均失去意义)。</summary>
        private void UpdateLossStats(double delta)
        {
            _statsWindowSec += delta;
            if (_statsWindowSec < Math.Max(0.1, LossStatsWindowSec)) return;
            _statsWindowSec = 0.0;
            LossPercent01 = _sentCount > 0 ? (double)_droppedCount / _sentCount : 0.0;
            _sentCount = 0;
            _droppedCount = 0;
        }

        // ---------------------------------------------------------------------------
        // 公共辅助 (宿主用)
        // ---------------------------------------------------------------------------

        /// <summary>当前是否已建立回环连接。</summary>
        public bool IsConnected => _connected;

        /// <summary>模拟服务器 peer id (上层服务器逻辑应绑定到这个 id)。</summary>
        public int ServerPeerId => LoopbackServerPeerId;

        /// <summary>本地客户端 peer id。</summary>
        public int LocalPeerId => _localPeer;

        /// <summary>待投递包数 (上行 + 下行)。调试面板用。</summary>
        public int QueuedPacketCount => _upQueue.Count + _downQueue.Count;

        /// <summary>
        /// 把服务器侧上层产生的包直接塞进下行队列 (带真实延迟)。
        /// 单机原型里, 宿主的"假服务器逻辑"调这个, 而不是直接调 SnapshotMerger ——
        /// 这样快照才有网络延迟, 插值/回滚才被真实检验。
        /// </summary>
        public void SendToClient(byte[] packet)
        {
            if (packet == null || packet.Length == 0) return;
            EnqueuePacket(LoopbackClientPeerId, packet, uplink: false);
        }

        /// <summary>
        /// 便捷方法: 把客户端输入塞进上行队列。与 <see cref="Send"/> 等价但语义更明确。
        /// </summary>
        public void SendInput(byte[] packet) => Send(packet, LoopbackServerPeerId);

        /// <summary>清空两个方向的队列 (切场景/重开局时用)。</summary>
        public void FlushAll()
        {
            _upQueue.Clear();
            _downQueue.Clear();
            _pingInFlight.Clear();
        }

        /// <summary>把模拟参数设成"零延迟零丢包" (等价于纯单机直连)。</summary>
        public void DisableSimulation()
        {
            SimulatedLatencyMs = 0;
            SimulatedJitterMs = 0;
            SimulatedLossPercent = 0;
        }

        /// <summary>把模拟参数设成"弱网" (用于压测回滚/插值路径)。</summary>
        public void EnableWeakNetworkPreset()
        {
            SimulatedLatencyMs = 120;
            SimulatedJitterMs = 30;
            SimulatedLossPercent = 2;
        }
    }
}