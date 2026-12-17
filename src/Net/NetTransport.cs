using System;
using System.Collections.Generic;
using Godot;

namespace IronFlow.Net
{
    // =====================================================================================
    // 铁流行动 / IRONFLOW PROTOCOL —— 传输层抽象
    //
    // 【网络接缝的位置】
    // 整个网络层的唯一入口是 <see cref="NetTransport"/>。上层 (SnapshotMerger / 预测 / 服务器逻辑)
    // 只认这个抽象, 不认具体实现。因此:
    //   - 单机原型走 <see cref="LocalLoopbackTransport"/> (默认, 真实可用, 带模拟延迟/丢包);
    //   - 真联机走 <see cref="ENetUDPTransport"/> (完整实现, 但**默认不接进主场景**)。
    // 换实现只需要换掉宿主场景里那一个 Node, 上层一行不改 —— 这就是"保留网络接口"的含义。
    //
    // 【为什么基类是 Node 而不是纯 C# 类】
    // 需要 Godot 的 _Process 驱动 tick / 队列 flush / RTT 采样, 并且要能被场景树持有。
    // 纯 C# 传输层也可以 (把 Update 由宿主调), 但那样宿主就得自己管生命周期, 更容易漏。
    // =====================================================================================

    /// <summary>传输层的运行模式。</summary>
    public enum NetMode : byte
    {
        /// <summary>未初始化。</summary>
        Closed = 0,
        /// <summary>客户端 (连到一个服务器)。</summary>
        Client = 1,
        /// <summary>服务器 (等客户端连进来)。</summary>
        Server = 2,
        /// <summary>监听中 (服务器, 或回环模式的"假服务器")。</summary>
        Listening = 3,
    }

    /// <summary>传输层错误/状态通知的原因码。</summary>
    public enum NetEventReason : byte
    {
        None = 0,
        /// <summary>连接建立。</summary>
        Connected = 1,
        /// <summary>连接断开。</summary>
        Disconnected = 2,
        /// <summary>超时。</summary>
        Timeout = 3,
        /// <summary>被服务器踢出。</summary>
        Kicked = 4,
        /// <summary>线格式/协议版本不匹配。</summary>
        ProtocolMismatch = 5,
        /// <summary>绑定端口失败。</summary>
        BindFailed = 6,
        /// <summary>本地回环的模拟丢包/延迟统计更新。</summary>
        Stats = 7,
    }

    /// <summary>连接状态变化通知。</summary>
    public struct NetConnectionInfo
    {
        public NetEventReason Reason;
        public int PeerId;
        public string Message;
        public ConnectedPeer? Peer;
    }

    /// <summary>
    /// 传输层抽象基类。上层唯一认的网络接口。
    ///
    /// 宿主场景 (任务 G) 的典型用法见文件末尾"接口请求"注释块。
    /// </summary>
    public abstract partial class NetTransport : Node
    {
        /// <summary>广播目标: 发给所有已连接 peer。</summary>
        public const int BROADCAST = -1;

        /// <summary>单包上限 (字节)。超过则丢弃并告警 —— 原型里没有分片。</summary>
        public const int MaxPacketSize = 1400;

        // ---------------------------------------------------------------------------
        // 公共状态
        // ---------------------------------------------------------------------------

        /// <summary>true = 本实例承担服务器权威角色。</summary>
        public virtual bool IsServer { get; protected set; }

        /// <summary>本端地址描述 ("loopback:0" / "0.0.0.0:7777" / "1.2.3.4:7777")。</summary>
        public abstract string Endpoint { get; }

        /// <summary>当前运行模式。</summary>
        public NetMode Mode { get; protected set; } = NetMode.Closed;

        /// <summary>已连接 peer 数 (回环模式下含假服务器)。</summary>
        public int PeerCount => _peers.Count;

        /// <summary>最近一次测得的往返时延 (毫秒)。</summary>
        public double RoundTripMs { get; protected set; }

        /// <summary>最近一次测得的时延抖动 (毫秒, 平滑值)。</summary>
        public double JitterMs { get; protected set; }

        /// <summary>最近一次测得的丢包率 (0..1)。</summary>
        public double LossPercent01 { get; protected set; }

        /// <summary>网络 tick 序号 (服务器侧单调递增; 客户端侧是收到的最新服务器 tick)。</summary>
        public ushort Tick { get; protected set; }

        /// <summary>服务器每秒 tick 数。宿主据此调 <c>Engine.Time</c> 或自己做固定步长。</summary>
        [Export] public int TickRate { get; set; } = 64;

        /// <summary>本地时钟 (秒)。用 Godot 单调时间, 不受场景暂停影响。</summary>
        public double NowSec { get; protected set; }

        // ---------------------------------------------------------------------------
        // 事件
        // ---------------------------------------------------------------------------

        /// <summary>收到一个数据包。<paramref name="data"/> 是**完整包 (含 4 字节头)</paramref>, 由接收方自行 TryParse。</summary>
        public event Action<byte[], int>? OnPacket;

        /// <summary>有 peer 连进来。</summary>
        public event Action<ConnectedPeer>? OnPeerConnected;

        /// <summary>有 peer 断开。</summary>
        public event Action<ConnectedPeer>? OnPeerDisconnected;

        /// <summary>连接级事件 (超时/踢出/协议不符...)。单机原型里用于 HUD 提示。</summary>
        public event Action<NetConnectionInfo>? OnConnectionEvent;

        // ---------------------------------------------------------------------------
        // 内部状态
        // ---------------------------------------------------------------------------

        /// <summary>已连接 peer 表。</summary>
        protected readonly Dictionary<int, ConnectedPeer> _peers = new();

        /// <summary>本地 peer id (客户端自己)。服务器侧为 0。</summary>
        protected int _localPeerId = -1;

        private double _lastProcessSec;
        private bool _disposed;

        // ---------------------------------------------------------------------------
        // 生命周期
        // ---------------------------------------------------------------------------

        public override void _Ready()
        {
            base._Ready();
            NowSec = Time.GetTicksMsec() / 1000.0;
        }

        public override void _Process(double delta)
        {
            NowSec += delta;
            OnPreUpdate(delta);
            UpdateStats();
            OnPostUpdate(delta);
            OnUpdate(delta);
        }

        /// <summary>子类在每帧开始时调用 (flush 发送队列 / 模拟网络栈)。</summary>
        protected virtual void OnPreUpdate(double delta) { }

        /// <summary>子类在每帧结束时调用 (推进模拟时钟 / 采样 RTT)。</summary>
        protected virtual void OnPostUpdate(double delta) { }

        /// <summary>
        /// 子类每帧驱动点 (在 _Process 末尾, 统计更新之后)。
        /// 回环传输用它推进延迟队列; 真实 ENet 实现留空 (由 ENet 自己的轮询驱动)。
        /// </summary>
        protected virtual void OnUpdate(double delta) { }

        /// <summary>连接到一个服务器地址。失败返回 false。</summary>
        public abstract bool Connect(string address, int port = DefaultPort);

        /// <summary>在指定端口开始监听, 等待客户端。</summary>
        public abstract bool Listen(int port = DefaultPort);

        /// <summary>关闭连接 / 停止监听。必须幂等。</summary>
        public abstract void Close();

        /// <summary>
        /// 发送一个**完整包 (含 4 字节头)**。
        /// <paramref name="targetPeer"/> = <see cref="BROADCAST"/> 发给所有人; 否则只发给该 peer。
        /// </summary>
        public abstract void Send(byte[] data, int targetPeer = BROADCAST);

        /// <summary>默认端口。原型用 7777。</summary>
        public const int DefaultPort = 7777;

        // ---------------------------------------------------------------------------
        // 子类共用的辅助
        // ---------------------------------------------------------------------------

        /// <summary>
        /// 把包分发给订阅者。子类 flush 队列时调用。
        /// 事件签名按任务书固定为 <c>Action&lt;byte[], int&gt;</c>, 其中 int = **包长度**。
        /// "这个包是发给谁的"通过 <see cref="CurrentPacketPeer"/> 在派发窗口内暴露 (单线程 Godot, 无竞争)。
        /// </summary>
        protected void RaisePacket(int targetPeer, byte[] data, int length)
        {
            if (data == null || length <= 0) return;
            var h = OnPacket;
            if (h == null) return;
            int prev = _currentPacketPeer;
            _currentPacketPeer = targetPeer;
            try { h(data, length); }
            finally { _currentPacketPeer = prev; }
        }

        private int _currentPacketPeer = BROADCAST;

        /// <summary>
        /// 当前正在派发的包的目标 peer (<see cref="BROADCAST"/> = 广播)。
        /// 上层需要区分"服务器发给我的快照"与"我发给服务器的输入"时用。
        /// 仅在 <see cref="OnPacket"/> 回调期间有效。
        /// </summary>
        public int CurrentPacketPeer => _currentPacketPeer;

        /// <summary>注册/更新一个 peer。</summary>
        protected ConnectedPeer AddPeer(int id, string name, string endpoint, bool isLocal = false, object? native = null)
        {
            if (_peers.TryGetValue(id, out var existing))
            {
                existing.Name = name;
                existing.RemoteEndpoint = endpoint;
                existing.IsLocal = isLocal;
                existing.NativeHandle = native;
                existing.ConnectedAtSec = NowSec;
                return existing;
            }
            var p = new ConnectedPeer
            {
                Id = id,
                Name = name,
                RemoteEndpoint = endpoint,
                IsLocal = isLocal,
                NativeHandle = native,
                ConnectedAtSec = NowSec,
            };
            _peers[id] = p;
            return p;
        }

        /// <summary>移除并通知 peer 断开。</summary>
        protected void RemovePeer(int id, NetEventReason reason = NetEventReason.Disconnected, string message = "")
        {
            if (!_peers.TryGetValue(id, out var p)) return;
            _peers.Remove(id);
            OnPeerDisconnected?.Invoke(p);
            OnConnectionEvent?.Invoke(new NetConnectionInfo
            {
                Reason = reason,
                PeerId = id,
                Message = message,
                Peer = p,
            });
        }

        /// <summary>触发连接级事件。</summary>
        protected void RaiseConnectionEvent(NetEventReason reason, int peerId, string message, ConnectedPeer? peer = null)
            => OnConnectionEvent?.Invoke(new NetConnectionInfo
            {
                Reason = reason,
                PeerId = peerId,
                Message = message,
                Peer = peer,
            });

        /// <summary>
        /// 触发"peer 连进来"。
        /// 必须由基类方法转发: C# 不允许派生类直接 Invoke 基类声明的事件。
        /// </summary>
        protected void RaisePeerConnected(ConnectedPeer peer)
            => OnPeerConnected?.Invoke(peer);

        /// <summary>触发"peer 断开"。同样必须由基类转发。</summary>
        protected void RaisePeerDisconnected(ConnectedPeer peer)
            => OnPeerDisconnected?.Invoke(peer);

        /// <summary>
        /// RTT / 抖动 / 丢包的统一采样。子类在收到 Pong 时调
        /// <see cref="SampleRoundTrip"/>。
        /// </summary>
        protected void SampleRoundTrip(double rttMs, double loss01)
        {
            double clamped = Math.Clamp(rttMs, 0.0, 5000.0);
            double jitter = Math.Abs(clamped - RoundTripMs);
            // 指数平滑: 新值占 1/8。既跟得上网络变化, 又不会被单包抖动带偏。
            RoundTripMs = RoundTripMs <= 0 ? clamped : RoundTripMs + (clamped - RoundTripMs) * 0.125;
            JitterMs = JitterMs <= 0 ? jitter : JitterMs + (jitter - JitterMs) * 0.125;
            LossPercent01 = loss01;
        }

        /// <summary>更新统计。子类可覆写以接入真实传输层计数器。</summary>
        protected virtual void UpdateStats() { }

        /// <summary>
        /// 推算出一个合理的**插值延迟** (秒)。
        /// 公式: max(minInterpDelay, RTT/2 + 一个快照间隔 + 抖动余量), 再被 maxInterpDelay 夹住。
        /// 这是"用测得的 RTT 推导插值缓冲深度"的标准做法, SnapshotMerger 会调它。
        /// </summary>
        public double SuggestInterpolationDelay(float minDelaySec, float maxDelaySec, float snapshotIntervalSec)
        {
            double half = (RoundTripMs / 1000.0) * 0.5;
            double jitterPad = (JitterMs / 1000.0);
            double want = half + snapshotIntervalSec + jitterPad;
            return Math.Clamp(want, minDelaySec, maxDelaySec);
        }

        /// <summary>清理。</summary>
        public override void _ExitTree()
        {
            base._ExitTree();
            if (_disposed) return;
            _disposed = true;
            Close();
        }

        // =================================================================================
        // 接口请求 (给任务 G)
        // --------------------------------------------------------------------------------
        // 宿主场景要跑起来, 需要做这几件事:
        //
        //  1) 单机 (默认):
        //        var t = new LocalLoopbackTransport { SimulatedLatencyMs = 45, SimulatedLossPercent = 0 };
        //        AddChild(t);
        //        t.Listen(NetTransport.DefaultPort);          // 假服务器, 无需端口
        //        t.Connect("loopback", NetTransport.DefaultPort);
        //     然后把 t 传给 SnapshotMerger / 服务器逻辑。
        //
        //  2) 真联机 (完整实现, 默认不接线):
        //        var t = new ENetUDPTransport();
        //        AddChild(t);
        //        if (isHost) t.Listen(NetTransport.DefaultPort);
        //        else        t.Connect("1.2.3.4", NetTransport.DefaultPort);
        //     其余代码与 (1) 完全相同。
        //
        //  3) 每帧: 宿主调 net.Tick(...) 推进 (若 NetTransport 已挂在场景树里, _Process 会自动跑)。
        // =================================================================================
    }
}