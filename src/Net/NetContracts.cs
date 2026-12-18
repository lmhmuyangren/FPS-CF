using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Godot;
using IronFlow.Combat;
using IronFlow.Core;

namespace IronFlow.Net
{
    // =====================================================================================
    // 铁流行动 / IRONFLOW PROTOCOL —— 网络线格式契约 (wire format contract)
    //
    // 【本模块定位 / 为什么这样设计】
    // 本交付物是"单机原型 + 真实可用的网络接缝"。要求 (docs/BUILD_CONTRACT.md 与本任务书):
    //   "如只做单机原型，必须明确标注并保留网络接口"
    // 因此:
    //   1) 线格式是**完整的、可编译的、可真实过网络的**实现, 不是占位 stub;
    //   2) 但默认**不接进主场景** —— project.godot / 主场景由任务 G 负责, 默认走 LocalLoopbackTransport。
    //
    // 【字节序】所有多字节整数一律 **小端 (little-endian)**。
    //   System.IO.BinaryWriter/BinaryReader 在 .NET 上恒为小端, 因此直接用它即可;
    //   量化/反量化原语用 System.Buffers.Binary.BinaryPrimitives 显式处理, 与字节序无关。
    //
    // 【为什么用 System.IO.BinaryWriter 而不是手写 BitWriter】
    //   Godot 的 wire path 上确实没有 ENet 那种 bitstream, 但 .NET 的 BinaryWriter over MemoryStream
    //   就是"手写 BinaryWriter 等价物", 在 net8.0 上完全可用且零依赖。
    //   包很小 (一个快照 ~19 字节/单位), 分配压力远低于收益。
    //   真正上量时把 Pack/Unpack 换成 span-based 编码器即可, 契约字段不变。
    //
    // 【如何升级协议版本 (ProtocolVersion)】
    //   规则:
    //     - 只要**字段的顺序、类型、宽度或含义**发生任何变化, 就必须 +1 (即使只是新增一个字段);
    //     - 只改常量/默认值/注释, 不改字节布局, 则**不必**升版;
    //     - 升版后: ① 本常量 +1; ② 同步修改所有 Pack/Unpack; ③ NetPacket.TryParse 遇到版本不符
    //       会直接丢包并打印一次警告 (绝不静默错读);
    //     - 需要同时兼容新旧客户端时 (正式版), 应在 NetHandshakeMessage 握手阶段协商,
    //       而不是放宽 TryParse 的版本检查。
    //   当前版本历史:
    //     v1 —— 初始版本 (Snapshot / Event / Input / Hello / Ping / Pong / Disconnect / ConsoleCommand)
    // =====================================================================================

    /// <summary>线协议常量与量化原语。SnapshotMerger / LagCompensation / AntiCheatHooks 共用。</summary>
    public static class NetProtocol
    {
        /// <summary>当前线协议版本。改动任何字段布局/宽度/含义时 +1。</summary>
        public const ushort ProtocolVersion = 1;

        /// <summary>包头的固定宽度 (字节)。见 <see cref="NetPacket"/>。</summary>
        public const int HeaderSize = 4;

        /// <summary>包头魔数: 用于在 ENet 的不可靠通道上快速丢弃明显损坏/串道的包。</summary>
        public const byte HeaderMagic = (byte)'F';

        // --- 量化常量 ---

        /// <summary>位置量化步长: 1/100 米。int16 范围 ⇒ ±327.67 m, 足够任何原型地图。</summary>
        public const float PositionScale = 100f;

        /// <summary>输入方向量化: [-1,1] 映射到 int16 全域。</summary>
        public const float AxisScale = 32767f;

        /// <summary>2π, 避免每处重复写常量。</summary>
        public const float TwoPi = 6.283185307179586f;

        /// <summary>
        /// 单个单位在快照里的定长字节数 (供容量估算与截包防御用)。
        ///
        /// <para><b>4+2+2+2+2+2+1+1+1+1+1 = 19</b>:
        /// int Id, short X/Y/Z, ushort Yaw01/Pitch01, byte State/Health01/Armor01/Flags/TeamByte。</para>
        ///
        /// <para><b>这里原来写的是 18</b> (§AQ1)。`Pack` 用同一个常量估容量,
        /// 所以**写侧的错误自我抵消**了 (缓冲区只是略小, BinaryWriter 会扩容) ——
        /// 真正被坑的是**读侧**: `Unpack` 拿它算 `maxByBytes` 的除数,
        /// 除数偏小 ⇒ 算出的"最多能放几个单位"**偏大** ⇒ 截断防御失效 ⇒
        /// 循环读到流末尾抛 EndOfStreamException, 整包被丢弃。</para>
        ///
        /// <para>为什么没早点发现: 旁边 <see cref="InputMessageBytes"/> 的注释写了
        /// "4+4+2+2+2+2+4+1 = 21" 的推导, 而这个常量**没写** ——
        /// 没有推导过程, 就没法核对。</para>
        /// </summary>
        public const int UnitSnapshotBytes = 19;

        /// <summary>
        /// InputMessage 的定长字节数: 4+4+2+2+2+2+4+1 = 21。
        /// 改字段必须同步改这里 (否则 Unpack 的长度门槛会错)。
        /// </summary>
        public const int InputMessageBytes = 21;

        /// <summary>ClockSyncMessage 的定长字节数: 8+1+8 = 17。</summary>
        public const int ClockSyncMessageBytes = 17;

        /// <summary>EventMessage 固定头部字节数: 1(kind)+2(tick)+4(time)+4(actor) = 11。</summary>
        public const int EventHeaderBytes = 11;

        /// <summary>NetHandshakeMessage 的最小字节数: 2+2+2(len)+1+1 = 8。</summary>
        public const int HandshakeMinBytes = 8;

        /// <summary>快照定长头部字节数 (tick + serverTime + ackedTick + count)。</summary>
        public const int SnapshotHeaderBytes = 10;

        // ---------------------------------------------------------------------------
        // 量化 / 反量化原语
        // ---------------------------------------------------------------------------

        /// <summary>把米量化成 int16 (1/100 m), 饱和裁剪。</summary>
        public static short QuantizePosition(float meters)
        {
            if (float.IsNaN(meters) || float.IsInfinity(meters)) return 0;
            int q = (int)MathF.Round(meters * PositionScale);
            if (q > short.MaxValue) q = short.MaxValue;
            if (q < short.MinValue) q = short.MinValue;
            return (short)q;
        }

        /// <summary>反量化位置 (米)。量化误差 ±5 mm, 对雷达/大地图无感。</summary>
        public static float DenormalizePosition(short q) => q / PositionScale;

        /// <summary>
        /// 把弧度量化成 uint16, 覆盖完整 2π。
        /// 注意: 俯仰角实际只用到 [-π/2, π/2], 用满 2π 会浪费一半精度
        /// (~0.0055°/LSB, 仍可接受); 这里刻意让 yaw/pitch 用同一套编码, 以便 Snapshot 里对称处理。
        /// </summary>
        public static ushort QuantizeAngle(float radians)
        {
            if (float.IsNaN(radians) || float.IsInfinity(radians)) return 0;
            float t = radians / TwoPi;
            t -= MathF.Floor(t);                       // 归一到 [0,1)
            uint q = (uint)MathF.Round(t * 65536f);
            return (ushort)(q & 0xFFFFu);
        }

        /// <summary>反量化角度到 [0, 2π)。</summary>
        public static float DenormalizeAngle(ushort q) => (q / 65536f) * TwoPi;

        /// <summary>
        /// 把任意弧度归一到 (-π, π]。
        /// 反量化后必须调一次, 否则 Yaw 会落在 [0,2π), 与项目"内部用弧度"的约定不符。
        /// </summary>
        public static float NormalizeAngle(float radians)
        {
            if (float.IsNaN(radians) || float.IsInfinity(radians)) return 0f;
            float a = radians;
            while (a > MathF.PI) a -= TwoPi;
            while (a <= -MathF.PI) a += TwoPi;
            return a;
        }

        /// <summary>沿最短弧插值两个角度 (处理 ±π 环绕)。</summary>
        public static float LerpAngle(float a, float b, float t)
        {
            float d = b - a;
            while (d > MathF.PI) d -= TwoPi;
            while (d < -MathF.PI) d += TwoPi;
            return a + d * t;
        }

        /// <summary>把 0..1 的血量比例量化成 byte (0..255)。</summary>
        public static byte QuantizeHealth01(float v)
        {
            if (float.IsNaN(v)) return 0;
            float c = Mathf.Clamp(v, 0f, 1f);
            return (byte)MathF.Round(c * 255f);
        }

        /// <summary>反量化血量/护甲比例。</summary>
        public static float DenormalizeHealth01(byte q) => q / 255f;

        /// <summary>把 [-1,1] 的移动轴量化成 int16。</summary>
        public static short QuantizeAxis(float v)
        {
            if (float.IsNaN(v)) return 0;
            float c = Mathf.Clamp(v, -1f, 1f);
            int q = (int)MathF.Round(c * AxisScale);
            if (q > short.MaxValue) q = short.MaxValue;
            if (q < short.MinValue) q = short.MinValue;
            return (short)q;
        }

        /// <summary>反量化移动轴。</summary>
        public static float DenormalizeAxis(short q) => q / AxisScale;

        /// <summary>把时间戳量化到 1 ms 精度 (省掉无意义的 float 尾数噪声, 且不会把 NaN 写进包里)。</summary>
        public static float QuantizeTime(float seconds)
        {
            if (float.IsNaN(seconds) || float.IsInfinity(seconds)) return 0f;
            return MathF.Round(seconds * 1000f) / 1000f;
        }

        // ---------------------------------------------------------------------------
        // 字符串 (长度前缀 UTF-8, 不用 BinaryWriter.Write(string) —— 它的 7-bit 长度编码不直观)
        // ---------------------------------------------------------------------------

        /// <summary>写入长度前缀字符串。超过 65535 字节会被截断 (原型可接受)。</summary>
        public static void WriteString(BinaryWriter w, string s)
        {
            if (string.IsNullOrEmpty(s)) { w.Write((ushort)0); return; }
            byte[] bytes = Encoding.UTF8.GetBytes(s);
            if (bytes.Length > ushort.MaxValue)
                Array.Resize(ref bytes, ushort.MaxValue);
            w.Write((ushort)bytes.Length);
            w.Write(bytes);
        }

        /// <summary>读取长度前缀字符串。包被截断时返回空串而不是抛异常。</summary>
        public static string ReadString(BinaryReader r)
        {
            ushort len = r.ReadUInt16();
            if (len == 0) return "";
            byte[] bytes = r.ReadBytes(len);
            if (bytes.Length != len) return "";     // 截包: 返回空串
            return Encoding.UTF8.GetString(bytes);
        }
    }

    /// <summary>包类型。包头第 2 字节。</summary>
    public enum NetPacketKind : byte
    {
        None = 0,
        Hello = 1,          // 握手 + 版本协商
        Snapshot = 2,       // 权威世界快照 (服务器 -> 客户端)
        Event = 3,          // 离散事件 (击杀/下包/拆包/回合...)
        Input = 4,          // 客户端输入 (客户端 -> 服务器)
        Ping = 5,           // 时钟同步/RTT
        Pong = 6,           // 对 Ping 的应答
        Disconnect = 7,     // 主动断开
        ConsoleCommand = 8, // [扩展] 调试: 服务器控制台指令
    }

    /// <summary>
    /// 包头解析/构造。
    /// 线格式 (4 字节): [0]=Magic 'F'  [1]=NetPacketKind  [2..3]=ProtocolVersion (小端 ushort)
    /// </summary>
    public static class NetPacket
    {
        /// <summary>
        /// <see cref="TryParse"/> 拒绝一个包的原因。
        ///
        /// <para>为什么用返回码而不是直接 GD.Print:
        /// GD.Print 需要 Godot 引擎运行时。脱离引擎跑纯单元测试时调用它会段错误,
        /// 而且连 <c>Engine.GetMainLoop()</c> 都不能用来探测 —— 访问 Godot.Engine
        /// 的静态成员就会触发类型初始化, 一样崩。所以把"为什么失败"作为状态返回,
        /// 由调用方 (在引擎内) 决定要不要打日志。这样解析函数本身保持纯函数。</para>
        /// </summary>
        public enum RejectReason
        {
            /// <summary>没有被拒绝。</summary>
            None = 0,
            /// <summary>数据太短, 连包头都不完整。</summary>
            TooShort,
            /// <summary>包头魔数不对 (不是本项目的包)。</summary>
            BadMagic,
            /// <summary>协议版本不匹配 —— 真实服务器应在握手阶段就拒掉这类对端。</summary>
            ProtocolVersionMismatch,
        }

        /// <summary>
        /// 最近一次 <see cref="TryParse"/> 的拒绝原因。仅在返回 false 时有意义。
        /// 供引擎内的调用方打日志用; 纯单元测试可以完全忽略它。
        /// </summary>
        public static RejectReason LastParseRejectReason { get; private set; } = RejectReason.None;

        /// <summary>构造一个带包头的完整数据包。</summary>
        public static byte[] Create(NetPacketKind kind, byte[] body)
        {
            int n = body?.Length ?? 0;
            byte[] buf = new byte[NetProtocol.HeaderSize + n];
            buf[0] = NetProtocol.HeaderMagic;
            buf[1] = (byte)kind;
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(2, 2), NetProtocol.ProtocolVersion);
            if (n > 0 && body != null) Buffer.BlockCopy(body, 0, buf, NetProtocol.HeaderSize, n);
            return buf;
        }

        /// <summary>
        /// 解析包头。返回 false 表示包损坏、**版本不匹配**、或长度字段与实际数组不符
        /// (调用方应直接丢弃, 不要尝试解析 body)。
        /// </summary>
        public static bool TryParse(byte[] data, int length, out NetPacketKind kind, out byte[] body)
        {
            kind = NetPacketKind.None;
            body = Array.Empty<byte>();

            if (data == null) return false;
            // 只信实际数组长度: length 参数是"有效字节数", 超过数组大小说明调用方算错了,
            // 直接夹住而不是让 Buffer.BlockCopy 抛异常 (一个坏包不该崩掉整帧)。
            int usable = Math.Min(length, data.Length);
            if (usable < NetProtocol.HeaderSize) return false;
            if (data[0] != NetProtocol.HeaderMagic) return false;

            ushort version = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(2, 2));
            if (version != NetProtocol.ProtocolVersion)
            {
                // 版本不匹配: 明确失败, 绝不猜。真实服务器应当在握手阶段就拒绝这类对端。
                //
                // 这里**不能无条件调 GD.Print**: 它需要 Godot 引擎运行时,
                // 脱离引擎跑纯单元测试 (tests/NetContractsSmoke) 时段错误 0xC0000005。
                // 而且连 Engine.GetMainLoop() 都不能用来探测 —— 访问 Godot.Engine
                // 的静态成员就会触发它的类型初始化, 同样崩。
                // 唯一安全的做法是把日志挪出纯函数路径: 用返回码告诉调用方,
                // 由调用方 (在引擎内) 决定要不要打日志。
                LastParseRejectReason = RejectReason.ProtocolVersionMismatch;
                return false;
            }

            kind = (NetPacketKind)data[1];
            int bodyLen = usable - NetProtocol.HeaderSize;
            body = bodyLen > 0 ? new byte[bodyLen] : Array.Empty<byte>();
            // body 从源数组的 HeaderSize 处开始, 复制到目标数组的 0 处 —— 两个偏移不能写反。
            if (bodyLen > 0) Buffer.BlockCopy(data, NetProtocol.HeaderSize, body, 0, bodyLen);
            return true;
        }

        /// <summary>
        /// 不复制 body 的原位解析 (热路径用)。返回 false 表示坏包/版本不符/长度越界。
        /// body 区间为 <c>data[bodyOffset .. bodyOffset+bodyLength]</c>。
        /// </summary>
        public static bool TryParseInPlace(byte[] data, int length, out NetPacketKind kind, out int bodyOffset, out int bodyLength)
        {
            kind = NetPacketKind.None;
            bodyOffset = 0;
            bodyLength = 0;
            if (data == null) return false;
            int usable = Math.Min(length, data.Length);
            if (usable < NetProtocol.HeaderSize) return false;
            if (data[0] != NetProtocol.HeaderMagic) return false;
            ushort version = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(2, 2));
            if (version != NetProtocol.ProtocolVersion) return false;
            kind = (NetPacketKind)data[1];
            bodyOffset = NetProtocol.HeaderSize;
            bodyLength = usable - NetProtocol.HeaderSize;
            return true;
        }

        /// <summary>把 <see cref="NetPacketKind"/> 转成人类可读名 (日志/调试面板用)。</summary>
        public static string Describe(NetPacketKind k) => k switch
        {
            NetPacketKind.Hello => "Hello",
            NetPacketKind.Snapshot => "Snapshot",
            NetPacketKind.Event => "Event",
            NetPacketKind.Input => "Input",
            NetPacketKind.Ping => "Ping",
            NetPacketKind.Pong => "Pong",
            NetPacketKind.Disconnect => "Disconnect",
            NetPacketKind.ConsoleCommand => "Console",
            _ => "None",
        };
    }

    /// <summary>
    /// 单位状态位标志。塞进 Snapshot 的 1 个字节里。
    /// 注意: 位含义一旦确定就不可改 (改了要升 ProtocolVersion)。
    /// </summary>
    [Flags]
    public enum UnitFlags : byte
    {
        None = 0,
        Crouching = 1 << 0,
        Walking = 1 << 1,
        Airborne = 1 << 2,
        Firing = 1 << 3,
        Reloading = 1 << 4,
        CarryingBomb = 1 << 5,
        Planting = 1 << 6,
        Defusing = 1 << 7,
    }

    /// <summary>
    /// 客户端按键位标志 (InputMessage.Buttons)。
    /// 语义与 Godot <c>Input</c> 动作名一一对应, 便于宿主直接转发。
    /// </summary>
    [Flags]
    public enum InputButtons : uint
    {
        None = 0,
        Attack = 1u << 0,          // 开火 (鼠标左)
        Aim = 1u << 1,             // 瞄准/机瞄 (鼠标右)
        Jump = 1u << 2,
        Crouch = 1u << 3,
        Walk = 1u << 4,            // 静步
        Reload = 1u << 5,
        Use = 1u << 6,             // 交互 / 按住下包拆包
        Sprint = 1u << 7,
        Melee = 1u << 8,
        Throw = 1u << 9,
        Flashlight = 1u << 10,
        Ping = 1u << 11,           // X 键报点 (任务 C 的 MapMarkerStore)
        AttackReleased = 1u << 12, // 半自动武器的"松开再按"判定用
    }

    /// <summary>
    /// 单个单位在一个快照里的全部信息。19 字节定长记录。
    /// 字段集是任务书要求的超集 (多了 Armor01/Team), 因为 UnitIntel 需要这两项才能画雷达配色/护甲。
    /// </summary>
    public struct UnitSnapshot
    {
        public int Id;
        /// <summary>量化后的 X (1/100 m)。</summary>
        public short X;
        /// <summary>量化后的 Y (1/100 m)。</summary>
        public short Y;
        /// <summary>量化后的 Z (1/100 m)。</summary>
        public short Z;
        /// <summary>量化后的水平朝向 (uint16 over 2π)。</summary>
        public ushort Yaw01;
        /// <summary>量化后的俯仰 (uint16 over 2π)。</summary>
        public ushort Pitch01;
        /// <summary><see cref="IronFlow.Core.UnitState"/> 的字节形式。</summary>
        public byte State;
        /// <summary>血量比例 0..255。</summary>
        public byte Health01;
        /// <summary>护甲比例 0..255。[扩展] UnitIntel.Armor01 需要。</summary>
        public byte Armor01;
        /// <summary><see cref="IronFlow.UnitFlags"/> 位标志。</summary>
        public byte Flags;
        /// <summary>队伍字节 (IronFlow.Core.Team)。[扩展] 雷达配色需要。</summary>
        public byte TeamByte;

        /// <summary>反量化成世界坐标。NaN 防护交给调用方 (这里只做纯算术)。</summary>
        public Vector3 Position => new(
            NetProtocol.DenormalizePosition(X),
            NetProtocol.DenormalizePosition(Y),
            NetProtocol.DenormalizePosition(Z));

        /// <summary>反量化并归一化的水平朝向 (弧度)。</summary>
        public float Yaw => NetProtocol.NormalizeAngle(NetProtocol.DenormalizeAngle(Yaw01));

        /// <summary>反量化并归一化的俯仰 (弧度)。</summary>
        public float Pitch => NetProtocol.NormalizeAngle(NetProtocol.DenormalizeAngle(Pitch01));

        /// <summary>状态位标志。</summary>
        public UnitFlags UnitFlags => (UnitFlags)Flags;

        /// <summary>队伍 (反量化)。</summary>
        public Team Team => (Team)TeamByte;

        /// <summary>
        /// 用 <see cref="UnitFlags"/> 直接设置线上字段。
        /// 有了它, 调用方写 <c>Flags = UnitFlags.Crouching</c> 就行, 不必手写 (byte) 强转 ——
        /// 少了这一步很容易在别处漏掉强转或写错常量。
        /// </summary>
        public UnitFlags FlagsEnum
        {
            get => (UnitFlags)Flags;
            set => Flags = (byte)value;
        }
    }

    /// <summary>
    /// 权威世界快照。服务器每 tick 广播, 客户端交给 <see cref="SnapshotMerger"/> 消费。
    ///
    /// 线格式:
    /// <code>
    ///   ushort tick
    ///   float  serverTime        (秒, 1ms 精度)
    ///   ushort ackedTick         (服务器已确认处理到的输入序号 —— 本地预测回滚的锚点)
    ///   ushort unitCount
    ///   unitCount × { int id; short x,y,z; ushort yaw01, pitch01;
    ///                 byte state, health01, armor01, flags, team; }   (19 字节/单位)
    /// </code>
    /// </summary>
    public sealed class SnapshotMessage
    {
        /// <summary>服务器 tick 序号。</summary>
        public ushort Tick;
        /// <summary>服务器时钟 (秒)。客户端只用于插值域, 不当作本地时钟用。</summary>
        public float ServerTime;
        /// <summary>服务器已确认的输入序号 (与 <see cref="InputMessage.Seq"/> 同一计数域)。</summary>
        public ushort AckedTick;
        /// <summary>快照内单位列表。</summary>
        public List<UnitSnapshot> Units = new();

        /// <summary>序列化成线格式。</summary>
        public byte[] Pack()
        {
            using var ms = new MemoryStream(NetProtocol.SnapshotHeaderBytes + Units.Count * NetProtocol.UnitSnapshotBytes);
            using var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

            w.Write((ushort)Tick);
            w.Write(NetProtocol.QuantizeTime(ServerTime));
            w.Write((ushort)AckedTick);
            w.Write((ushort)Units.Count);

            for (int i = 0; i < Units.Count; i++)
            {
                ref readonly UnitSnapshot u = ref SnapshotListAccess.At(Units, i);
                w.Write(u.Id);
                w.Write(u.X);
                w.Write(u.Y);
                w.Write(u.Z);
                w.Write(u.Yaw01);
                w.Write(u.Pitch01);
                w.Write(u.State);
                w.Write(u.Health01);
                w.Write(u.Armor01);
                w.Write(u.Flags);
                w.Write(u.TeamByte);
            }
            w.Flush();
            return ms.ToArray();
        }

        /// <summary>
        /// 从线格式反序列化。<paramref name="length"/> 为有效字节数; 返回 false 表示包不完整。
        /// 刻意**不抛异常**: 一个坏包不该让整帧崩掉。
        /// </summary>
        public bool Unpack(byte[] data, int length = -1)
        {
            if (data == null) return false;
            if (length < 0) length = data.Length;
            Units.Clear();
            if (length < NetProtocol.SnapshotHeaderBytes) return false;

            try
            {
                using var ms = new MemoryStream(data, 0, length);
                using var r = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true);

                Tick = r.ReadUInt16();
                ServerTime = r.ReadSingle();
                AckedTick = r.ReadUInt16();
                ushort count = r.ReadUInt16();

                // 防御: 声明的单位数超出实际可读长度时按可读长度截断, 而不是整包丢弃。
                int maxByBytes = (length - NetProtocol.SnapshotHeaderBytes) / NetProtocol.UnitSnapshotBytes;
                if (count > maxByBytes) count = (ushort)maxByBytes;

                for (int i = 0; i < count; i++)
                {
                    Units.Add(new UnitSnapshot
                    {
                        Id = r.ReadInt32(),
                        X = r.ReadInt16(),
                        Y = r.ReadInt16(),
                        Z = r.ReadInt16(),
                        Yaw01 = r.ReadUInt16(),
                        Pitch01 = r.ReadUInt16(),
                        State = r.ReadByte(),
                        Health01 = r.ReadByte(),
                        Armor01 = r.ReadByte(),
                        Flags = r.ReadByte(),
                        TeamByte = r.ReadByte(),
                    });
                }
                return true;
            }
            catch (EndOfStreamException)
            {
                Units.Clear();
                return false;
            }
        }

        /// <summary>把快照写进一个 <see cref="UnitIntel"/> (量化误差约 ±5 mm, 对雷达无感)。</summary>
        public static void WriteIntel(UnitSnapshot u, UnitIntel intel)
        {
            intel.PosX = NetProtocol.DenormalizePosition(u.X);
            intel.PosY = NetProtocol.DenormalizePosition(u.Y);
            intel.PosZ = NetProtocol.DenormalizePosition(u.Z);
            intel.Yaw = u.Yaw;
            intel.Pitch = u.Pitch;
            intel.State = (UnitState)u.State;
            intel.Health01 = NetProtocol.DenormalizeHealth01(u.Health01);
            intel.Armor01 = NetProtocol.DenormalizeHealth01(u.Armor01);
            intel.Team = u.Team;
        }
    }

    /// <summary>
    /// 事件类型。任务书要求的 10 类 + 2 类扩展 (标 [扩展] 的用于填 RuntimeState.Scores/时间/阶段文本)。
    /// 数值即线格式里的 kind, **不可改动** (改了要升 ProtocolVersion)。
    /// </summary>
    public enum GameEventKind : byte
    {
        None = 0,
        /// <summary>开火 (供服务器端防作弊/弹道审计)。</summary>
        Shot = 1,
        /// <summary>服务器确认命中。</summary>
        HitConfirm = 2,
        /// <summary>服务器否认命中 (回滚后打空)。</summary>
        HitDeny = 3,
        /// <summary>击杀。</summary>
        Kill = 4,
        /// <summary>下包完成。</summary>
        Plant = 5,
        /// <summary>拆包完成/被打断。</summary>
        Defuse = 6,
        /// <summary>回合开始 (冻结期结束, 可移动)。</summary>
        RoundStart = 7,
        /// <summary>回合结束。</summary>
        RoundEnd = 8,
        /// <summary>全场结束。</summary>
        MatchEnd = 9,
        /// <summary>出生 (首次)。</summary>
        Spawn = 10,
        /// <summary>重生。</summary>
        Respawn = 11,
        /// <summary>[扩展] 比分更新。</summary>
        Score = 12,
        /// <summary>[扩展] 回合计时/阶段文本更新。</summary>
        MatchState = 13,
    }

    /// <summary>HitDeny 的原因码。</summary>
    public enum HitDenyReason : byte
    {
        None = 0,
        Missed = 1,           // 回滚到客户端时刻后确实没打中
        BlockedByWall = 2,    // 回滚后射线被墙挡住
        RateOfFire = 3,       // 射速校验失败
        AmmoEmpty = 4,
        OutOfRange = 5,
        Cheating = 6,         // AntiCheatHooks 判定违规
    }

    /// <summary>回合/全场结束原因。</summary>
    public enum RoundEndReason : byte
    {
        None = 0,
        Elimination = 1,
        BombPlanted = 2,
        BombDefused = 3,
        BombExploded = 4,
        TimeExpired = 5,
        Surrender = 6,
    }

    /// <summary>
    /// 离散事件。任务 D (Modes/UI) 需要的所有字段都在这里。
    ///
    /// 线格式:
    /// <code>
    ///   byte   kind
    ///   ushort tick
    ///   float  serverTime
    ///   int    actorId
    ///   ... 按 kind 分支的字段 ...
    /// </code>
    /// 每个分支的字段是**定长或长度前缀**的, 见下面 Pack/Unpack 里的 switch。
    /// Pack 与 Unpack 的分支必须严格对称 —— 改一边必须改另一边并升 ProtocolVersion。
    /// </summary>
    public sealed class EventMessage
    {
        public GameEventKind Kind;
        public ushort Tick;
        public float ServerTime;
        /// <summary>事件主体单位 id (-1 = 无主体)。</summary>
        public int ActorId = -1;

        // --- Shot / Hit / Kill 共用 ---
        /// <summary>开火原点 (世界坐标)。</summary>
        public Vector3 Origin;
        /// <summary>开火方向 (单位向量)。</summary>
        public Vector3 Direction;
        public string WeaponId = "";
        /// <summary>穿透次数 (HitscanResolver 产出)。</summary>
        public ushort PenetrationCount;
        public bool Headshot;
        public bool Penetrated;

        // --- Hit / Kill / Spawn 共用 ---
        /// <summary>受害/目标单位 id (-1 = 无)。</summary>
        public int VictimId = -1;
        /// <summary>命中部位。</summary>
        public HitBone Bone;
        public float RawDamage;
        public float Distance;
        /// <summary>命中点 / 生成点世界坐标。</summary>
        public Vector3 Point;
        /// <summary>HitDeny 的原因。</summary>
        public HitDenyReason DenyReason;

        // --- 目标物 (Plant/Defuse) ---
        public string SiteId = "";
        public float ObjectiveProgress01;
        /// <summary>拆包工具: 0 = 裸拆, 1 = 有钳。</summary>
        public byte DefuseKit;

        // --- 队伍 ---
        public Team ActorTeam;
        public Team VictimTeam;

        // --- 回合/比分 ---
        public int ScoreRed;
        public int ScoreBlue;
        public ushort RoundNumber;
        public float MatchTimeRemaining;
        public string MatchPhaseText = "";
        public RoundEndReason EndReason;

        // --- Spawn/Respawn ---
        public float SpawnYaw;
        /// <summary>队友编号 1..N。</summary>
        public ushort SlotNumber;

        /// <summary>序列化成线格式。</summary>
        public byte[] Pack()
        {
            using var ms = new MemoryStream(64);
            using var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

            w.Write((byte)Kind);
            w.Write((ushort)Tick);
            w.Write(NetProtocol.QuantizeTime(ServerTime));
            w.Write(ActorId);

            switch (Kind)
            {
                case GameEventKind.Shot:
                    WriteVec3(w, Origin);
                    WriteVec3(w, Direction);
                    NetProtocol.WriteString(w, WeaponId);
                    w.Write((byte)(Headshot ? 1 : 0));
                    w.Write((byte)(Penetrated ? 1 : 0));
                    w.Write(PenetrationCount);
                    break;

                case GameEventKind.HitConfirm:
                case GameEventKind.HitDeny:
                    w.Write(VictimId);
                    w.Write((byte)Bone);
                    w.Write(RawDamage);
                    w.Write(Distance);
                    WriteVec3(w, Point);
                    w.Write((byte)DenyReason);
                    w.Write((byte)(Headshot ? 1 : 0));
                    w.Write((byte)(Penetrated ? 1 : 0));
                    break;

                case GameEventKind.Kill:
                    w.Write(VictimId);
                    w.Write((byte)Bone);
                    w.Write(Distance);
                    WriteVec3(w, Point);
                    NetProtocol.WriteString(w, WeaponId);
                    w.Write((byte)ActorTeam);
                    w.Write((byte)VictimTeam);
                    w.Write((byte)(Headshot ? 1 : 0));
                    w.Write(RawDamage);
                    break;

                case GameEventKind.Plant:
                    w.Write((byte)ActorTeam);
                    NetProtocol.WriteString(w, SiteId);
                    w.Write(Point.X);
                    w.Write(Point.Z);
                    w.Write(ObjectiveProgress01);
                    break;

                case GameEventKind.Defuse:
                    w.Write((byte)ActorTeam);
                    NetProtocol.WriteString(w, SiteId);
                    w.Write(ObjectiveProgress01);
                    w.Write(DefuseKit);
                    break;

                case GameEventKind.RoundStart:
                    w.Write((byte)ActorTeam);      // 开始方 (可为 None)
                    w.Write(RoundNumber);
                    NetProtocol.WriteString(w, MatchPhaseText);
                    w.Write(MatchTimeRemaining);
                    break;

                case GameEventKind.RoundEnd:
                    w.Write((byte)ActorTeam);      // 胜方
                    w.Write((byte)EndReason);
                    w.Write(ScoreRed);
                    w.Write(ScoreBlue);
                    NetProtocol.WriteString(w, MatchPhaseText);
                    break;

                case GameEventKind.MatchEnd:
                    w.Write((byte)ActorTeam);      // 胜方
                    w.Write((byte)EndReason);
                    w.Write(ScoreRed);
                    w.Write(ScoreBlue);
                    NetProtocol.WriteString(w, MatchPhaseText);
                    w.Write(MatchTimeRemaining);
                    break;

                case GameEventKind.Spawn:
                case GameEventKind.Respawn:
                    w.Write((byte)ActorTeam);
                    WriteVec3(w, Point);
                    w.Write(SpawnYaw);
                    w.Write(SlotNumber);
                    break;

                case GameEventKind.Score:
                    w.Write((byte)ActorTeam);      // 未使用, 仅为保持分支对称/可扩展
                    w.Write(ScoreRed);
                    w.Write(ScoreBlue);
                    break;

                case GameEventKind.MatchState:
                    w.Write(MatchTimeRemaining);
                    w.Write(RoundNumber);
                    NetProtocol.WriteString(w, MatchPhaseText);
                    break;

                default:
                    // None / 未知 kind: 只发固定头, 反序列化端会走 default 分支返回 false。
                    break;
            }

            w.Flush();
            return ms.ToArray();
        }

        /// <summary>从线格式反序列化。返回 false 表示包不完整或 kind 未知。</summary>
        public bool Unpack(byte[] data, int length = -1)
        {
            if (data == null) return false;
            if (length < 0) length = data.Length;
            if (length < NetProtocol.EventHeaderBytes) return false;

            try
            {
                using var ms = new MemoryStream(data, 0, length);
                using var r = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true);

                Kind = (GameEventKind)r.ReadByte();
                Tick = r.ReadUInt16();
                ServerTime = r.ReadSingle();
                ActorId = r.ReadInt32();

                switch (Kind)
                {
                    case GameEventKind.Shot:
                        Origin = ReadVec3(r);
                        Direction = ReadVec3(r);
                        WeaponId = NetProtocol.ReadString(r);
                        Headshot = r.ReadByte() != 0;
                        Penetrated = r.ReadByte() != 0;
                        PenetrationCount = r.ReadUInt16();
                        break;

                    case GameEventKind.HitConfirm:
                    case GameEventKind.HitDeny:
                        VictimId = r.ReadInt32();
                        Bone = (HitBone)r.ReadByte();
                        RawDamage = r.ReadSingle();
                        Distance = r.ReadSingle();
                        Point = ReadVec3(r);
                        DenyReason = (HitDenyReason)r.ReadByte();
                        Headshot = r.ReadByte() != 0;
                        Penetrated = r.ReadByte() != 0;
                        break;

                    case GameEventKind.Kill:
                        VictimId = r.ReadInt32();
                        Bone = (HitBone)r.ReadByte();
                        Distance = r.ReadSingle();
                        Point = ReadVec3(r);
                        WeaponId = NetProtocol.ReadString(r);
                        ActorTeam = (Team)r.ReadByte();
                        VictimTeam = (Team)r.ReadByte();
                        Headshot = r.ReadByte() != 0;
                        RawDamage = r.ReadSingle();
                        break;

                    case GameEventKind.Plant:
                        ActorTeam = (Team)r.ReadByte();
                        SiteId = NetProtocol.ReadString(r);
                        Point.X = r.ReadSingle();
                        Point.Z = r.ReadSingle();
                        ObjectiveProgress01 = r.ReadSingle();
                        break;

                    case GameEventKind.Defuse:
                        ActorTeam = (Team)r.ReadByte();
                        SiteId = NetProtocol.ReadString(r);
                        ObjectiveProgress01 = r.ReadSingle();
                        DefuseKit = r.ReadByte();
                        break;

                    case GameEventKind.RoundStart:
                        ActorTeam = (Team)r.ReadByte();
                        RoundNumber = r.ReadUInt16();
                        MatchPhaseText = NetProtocol.ReadString(r);
                        MatchTimeRemaining = r.ReadSingle();
                        break;

                    case GameEventKind.RoundEnd:
                        ActorTeam = (Team)r.ReadByte();
                        EndReason = (RoundEndReason)r.ReadByte();
                        ScoreRed = r.ReadInt32();
                        ScoreBlue = r.ReadInt32();
                        MatchPhaseText = NetProtocol.ReadString(r);
                        break;

                    case GameEventKind.MatchEnd:
                        ActorTeam = (Team)r.ReadByte();
                        EndReason = (RoundEndReason)r.ReadByte();
                        ScoreRed = r.ReadInt32();
                        ScoreBlue = r.ReadInt32();
                        MatchPhaseText = NetProtocol.ReadString(r);
                        MatchTimeRemaining = r.ReadSingle();
                        break;

                    case GameEventKind.Spawn:
                    case GameEventKind.Respawn:
                        ActorTeam = (Team)r.ReadByte();
                        Point = ReadVec3(r);
                        SpawnYaw = r.ReadSingle();
                        SlotNumber = r.ReadUInt16();
                        break;

                    case GameEventKind.Score:
                        ActorTeam = (Team)r.ReadByte();
                        ScoreRed = r.ReadInt32();
                        ScoreBlue = r.ReadInt32();
                        break;

                    case GameEventKind.MatchState:
                        MatchTimeRemaining = r.ReadSingle();
                        RoundNumber = r.ReadUInt16();
                        MatchPhaseText = NetProtocol.ReadString(r);
                        break;

                    default:
                        return false;
                }
                return true;
            }
            catch (EndOfStreamException)
            {
                return false;
            }
        }

        private static void WriteVec3(BinaryWriter w, Vector3 v)
        {
            w.Write(v.X);
            w.Write(v.Y);
            w.Write(v.Z);
        }

        private static Vector3 ReadVec3(BinaryReader r) => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

        /// <summary>
        /// 是否属于"传送类"事件 —— 这类事件必须**清空**插值缓冲, 绝不能跨出生点插值
        /// (否则单位会从上一个死亡位置"滑"到出生点)。
        /// </summary>
        public static bool IsTeleportKind(GameEventKind k)
            => k == GameEventKind.Spawn || k == GameEventKind.Respawn;
    }

    /// <summary>
    /// 客户端输入。
    ///
    /// 线格式 (24 字节):
    /// <code>
    ///   uint  seq
    ///   uint  ackedSeq
    ///   short wishX, wishZ      ([-1,1] → int16)
    ///   ushort yaw01, pitch01
    ///   uint  buttons
    ///   byte  weaponSlot
    /// </code>
    /// </summary>
    public sealed class InputMessage
    {
        /// <summary>本包携带的最后一条命令序号 (客户端单调递增)。</summary>
        public uint Seq;
        /// <summary>服务器已确认到的序号 —— 回滚重放的锚点。</summary>
        public uint AckedSeq;
        /// <summary>意愿移动方向 (局部空间, X=右 Y=前; 这里用 Vector2 的 X/Y 承载 wish.X/wish.Y)。</summary>
        public Vector2 WishDirection = Vector2.Zero;
        /// <summary>水平朝向 (弧度, 已归一到 (-π,π])。</summary>
        public float Yaw;
        /// <summary>俯仰 (弧度)。</summary>
        public float Pitch;
        public InputButtons Buttons = InputButtons.None;
        /// <summary>武器槽位 0/1/2/3 (与任务 B 的武器槽一致)。</summary>
        public byte WeaponSlot;

        /// <summary>序列化成线格式 (21 字节, 见 <see cref="NetProtocol.InputMessageBytes"/>)。</summary>
        public byte[] Pack()
        {
            using var ms = new MemoryStream(NetProtocol.InputMessageBytes);
            using var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
            w.Write((uint)Seq);
            w.Write((uint)AckedSeq);
            w.Write(NetProtocol.QuantizeAxis(WishDirection.X));
            w.Write(NetProtocol.QuantizeAxis(WishDirection.Y));
            w.Write(NetProtocol.QuantizeAngle(Yaw));
            w.Write(NetProtocol.QuantizeAngle(Pitch));
            w.Write((uint)Buttons);
            w.Write(WeaponSlot);
            w.Flush();
            return ms.ToArray();
        }

        /// <summary>从线格式反序列化。返回 false 表示包不完整。</summary>
        public bool Unpack(byte[] data, int length = -1)
        {
            if (data == null) return false;
            if (length < NetProtocol.InputMessageBytes) return false;
            try
            {
                using var ms = new MemoryStream(data, 0, length);
                using var r = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true);
                Seq = r.ReadUInt32();
                AckedSeq = r.ReadUInt32();
                WishDirection = new Vector2(
                    NetProtocol.DenormalizeAxis(r.ReadInt16()),
                    NetProtocol.DenormalizeAxis(r.ReadInt16()));
                Yaw = NetProtocol.NormalizeAngle(NetProtocol.DenormalizeAngle(r.ReadUInt16()));
                Pitch = NetProtocol.NormalizeAngle(NetProtocol.DenormalizeAngle(r.ReadUInt16()));
                Buttons = (InputButtons)r.ReadUInt32();
                WeaponSlot = r.ReadByte();
                return true;
            }
            catch (EndOfStreamException) { return false; }
        }

        /// <summary>本包是否是"新命令" (seq 大于已确认)。回滚重放只应处理这类包。</summary>
        public bool IsNewCommand => Seq > AckedSeq;
    }

    /// <summary>
    /// 握手包。连接后第一个包, 用于版本协商 + 名字交换。
    ///
    /// 线格式:
    /// <code>
    ///   ushort protocolVersion
    ///   ushort contentVersion   (客户端内容版本, 例如地图包版本; 服务器可拒绝)
    ///   string playerName
    ///   byte   requestedTeam
    ///   byte   flags            (bit0 = headless server)
    /// </code>
    /// </summary>
    public sealed class NetHandshakeMessage
    {
        public ushort ProtocolVersion = NetProtocol.ProtocolVersion;
        public ushort ContentVersion;
        public string PlayerName = "";
        public Team RequestedTeam = Team.None;
        /// <summary>true = 无渲染专用服务器。</summary>
        public bool Headless;

        public byte[] Pack()
        {
            using var ms = new MemoryStream(32);
            using var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
            w.Write(ProtocolVersion);
            w.Write(ContentVersion);
            NetProtocol.WriteString(w, PlayerName);
            w.Write((byte)RequestedTeam);
            w.Write((byte)(Headless ? 1 : 0));
            w.Flush();
            return ms.ToArray();
        }

        public bool Unpack(byte[] data, int length = -1)
        {
            if (data == null) return false;
            if (length < 0) length = data.Length;
            if (length < NetProtocol.HandshakeMinBytes) return false;
            try
            {
                using var ms = new MemoryStream(data, 0, length);
                using var r = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true);
                ProtocolVersion = r.ReadUInt16();
                ContentVersion = r.ReadUInt16();
                PlayerName = NetProtocol.ReadString(r);
                RequestedTeam = (Team)r.ReadByte();
                Headless = r.ReadByte() != 0;
                return true;
            }
            catch (EndOfStreamException) { return false; }
        }
    }

    /// <summary>
    /// 时钟同步包 (Ping/Pong)。用于估计 客户端时钟 → 服务器时钟 的偏移。
    ///
    /// 线格式: <code>double clientSendTime; byte isPong; double peerTime;</code>
    /// —— 用 double 保住亚毫秒精度, RTT/偏移估计才稳。
    /// </summary>
    public sealed class ClockSyncMessage
    {
        /// <summary>Ping 的发起方本地时间 (秒)。</summary>
        public double ClientSendTime;
        /// <summary>true = 这是 Pong (应答)。</summary>
        public bool IsPong;
        /// <summary>回包时对端填的自己的时钟 (仅 Pong 有效)。</summary>
        public double PeerTime;

        public byte[] Pack()
        {
            using var ms = new MemoryStream(24);
            using var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
            w.Write(ClientSendTime);
            w.Write((byte)(IsPong ? 1 : 0));
            w.Write(PeerTime);
            w.Flush();
            return ms.ToArray();
        }

        public bool Unpack(byte[] data, int length = -1)
        {
            if (data == null) return false;
            if (length < NetProtocol.ClockSyncMessageBytes) return false;
            try
            {
                using var ms = new MemoryStream(data, 0, length);
                using var r = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true);
                ClientSendTime = r.ReadDouble();
                IsPong = r.ReadByte() != 0;
                PeerTime = r.ReadDouble();
                return true;
            }
            catch (EndOfStreamException) { return false; }
        }
    }

    /// <summary>
    /// 已连接的 peer。<see cref="NetTransport.OnPeerConnected"/> 会带上它。
    /// 刻意不引用任何 ENet 类型, 以便 <see cref="LocalLoopbackTransport"/> 也能产出同样的对象。
    /// </summary>
    public sealed class ConnectedPeer
    {
        /// <summary>传输层 peer id。本地回环里就是逻辑槽位号; ENet 里是 <c>ENetConnection.GetId()</c> 压缩后的序号。</summary>
        public int Id;
        /// <summary>握手时报的名字。</summary>
        public string Name = "";
        /// <summary>远端地址字符串 ("loopback:0" / "1.2.3.4:7777")。</summary>
        public string RemoteEndpoint = "";
        /// <summary>连接建立时刻 (Godot 单调秒)。</summary>
        public double ConnectedAtSec;
        /// <summary>测得 RTT (毫秒)。</summary>
        public double PingMs;
        /// <summary>丢包率 0..1。</summary>
        public double LossPercent01;
        /// <summary>该 peer 是否就是本地玩家 (本地回环模式下为 true)。</summary>
        public bool IsLocal;
        /// <summary>底层原生句柄 (ENetConnection 等)。回环模式为 null。</summary>
        public object? NativeHandle;
        /// <summary>是否已通过握手。</summary>
        public bool Handshook;

        public override string ToString() => $"#{Id} {Name} ({RemoteEndpoint}) rtt={PingMs:F1}ms";
    }

    /// <summary>线格式解析失败时抛出。携带原因便于上层提示玩家。</summary>
    public sealed class NetWireException : Exception
    {
        public NetWireException(string message) : base(message) { }
    }

    /// <summary>
    /// List&lt;UnitSnapshot&gt; 的零拷贝访问器。
    /// 用 <c>CollectionsMarshal.AsSpan</c> 拿到 List 内部数组的 span 再按下标取,
    /// 避免 Pack 热路径里把 struct 拷出来。
    /// (刻意不用 <c>GetReference</c>: 它只返回第 0 个元素的引用, 自己加下标很容易写错。)
    /// </summary>
    internal static class SnapshotListAccess
    {
        public static ref readonly UnitSnapshot At(List<UnitSnapshot> list, int index)
        {
            System.Span<UnitSnapshot> span =
                System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list);
            return ref span[index];
        }
    }
}