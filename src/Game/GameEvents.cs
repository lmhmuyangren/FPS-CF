using Godot;
using IronFlow.Combat;
using IronFlow.Core;
using System;

namespace IronFlow.Game
{
    // =====================================================================
    //  跨模块事件定义。
    //  放在 Game 命名空间而不是各自模块里, 是为了避免 "模式 -> 战斗 -> 模式"
    //  这类循环依赖: 所有模块都只依赖本文件, 互相之间不需要引用。
    // =====================================================================

    /// <summary>一次开火 (用于枪声情报、曳光、后坐力同步)。</summary>
    /// <remarks>
    /// 刻意**不是** readonly struct: 调用方用对象初始化器语法构造
    /// (`new WeaponFiredEvent { A = 1, B = 2 }`), 而 readonly struct 的字段
    /// 只能在构造函数或 init 里赋值, 会报 CS0191。
    /// 之前它一直是"零发布"状态所以没暴露, 第一次真的去构造就炸了。
    /// </remarks>
    public struct WeaponFiredEvent
    {
        // 字段**不能**加 readonly —— 对象初始化器要求可写 (否则 CS0191)。
        public int AttackerUnitId;
        public Team AttackerTeam;
        public string WeaponId;
        public Vector3 Origin;
        public Vector3 Direction;
        public float Distance;
    }

    /// <summary>一次命中确认 (给命中标记 / 命中反馈)。</summary>
    /// <remarks>同 <see cref="WeaponFiredEvent"/>: 用对象初始化器构造, 不能是 readonly struct。</remarks>
    public struct HitEvent
    {
        // 同上: 字段不能加 readonly
        public int AttackerUnitId;
        public int VictimUnitId;
        public HitBone Bone;
        public float Damage;
        public bool Headshot;
        public bool Killed;
        public float Distance;
    }

    /// <summary>一次受伤 (给受击方向指示器 / 屏幕特效)。</summary>
    public struct DamageEvent
    {
        public int VictimUnitId;
        public int AttackerUnitId;
        public float Amount;
        public bool Headshot;
        public Vector3 SourcePosition;
    }

    /// <summary>击杀信息 (击杀播报 / 计分)。</summary>
    public struct KillEvent
    {
        public int AttackerUnitId;
        public int VictimUnitId;
        public Team AttackerTeam;
        public Team VictimTeam;
        public bool Headshot;
        public string WeaponId;
        public float Distance;
        public bool TeamKill;
    }

    /// <summary>脚步声 —— 小地图/大地图的 <see cref="IntelSource.Footstep"/> 来源。</summary>
    public struct FootstepEvent
    {
        public int UnitId;
        public Team Team;
        public Vector3 Position;
        public float Loudness01;
    }

    /// <summary>枪声 —— <see cref="IntelSource.Gunshot"/> 来源。</summary>
    public struct GunshotEvent
    {
        public int UnitId;
        public Team Team;
        public Vector3 Position;
        public float Loudness01;
        public string WeaponId;
    }

    /// <summary>情报更新 —— 任何模块让某队伍"知道"了某个敌人时发。</summary>
    public struct IntelEvent
    {
        public Team ObserverTeam;
        public int TargetUnitId;
        public IntelSource Source;
        public Vector3 Position;
        public float Uncertainty;
    }

    public struct PlantEvent
    {
        public int UnitId;
        public Team Team;
        public string SiteId;
        public Vector3 Position;
    }

    public struct DefuseEvent
    {
        public int UnitId;
        public Team Team;
        public bool Completed;
        public bool HasKit;
    }

    public struct BombExplodedEvent
    {
        public string SiteId;
        public Vector3 Position;
        public int KilledCount;
    }

    public struct RoundEndEvent
    {
        public Team Winner;
        public string Reason;
        public int RedScore;
        public int BlueScore;
        public int RoundIndex;
    }

    public struct MatchEndEvent
    {
        public Team Winner;
        public string Reason;
        public int RedScore;
        public int BlueScore;
    }

    /// <summary>
    /// 轻量事件总线。用泛型 <c>event Action&lt;T&gt;</c> 多播, 不引入反射,
    /// 因此开销与直接调用接近, 适合每帧高频事件 (脚步声/枪声)。
    /// </summary>
    public sealed class EventBus
    {
        public event Action<WeaponFiredEvent>? WeaponFired;
        public event Action<HitEvent>? Hit;
        public event Action<DamageEvent>? Damage;
        public event Action<KillEvent>? Kill;
        public event Action<FootstepEvent>? Footstep;
        public event Action<GunshotEvent>? Gunshot;
        public event Action<IntelEvent>? Intel;
        public event Action<PlantEvent>? Plant;
        public event Action<DefuseEvent>? Defuse;
        public event Action<BombExplodedEvent>? BombExploded;
        public event Action<RoundEndEvent>? RoundEnd;
        public event Action<MatchEndEvent>? MatchEnd;

        /// <summary>击杀播报文本。由 UI 订阅。</summary>
        public event Action<string>? Feed;

        public void Publish(WeaponFiredEvent e) => WeaponFired?.Invoke(e);
        public void Publish(HitEvent e) => Hit?.Invoke(e);
        public void Publish(DamageEvent e) => Damage?.Invoke(e);
        public void Publish(KillEvent e) => Kill?.Invoke(e);
        public void Publish(FootstepEvent e) => Footstep?.Invoke(e);
        public void Publish(GunshotEvent e) => Gunshot?.Invoke(e);
        public void Publish(IntelEvent e) => Intel?.Invoke(e);
        public void Publish(PlantEvent e) => Plant?.Invoke(e);
        public void Publish(DefuseEvent e) => Defuse?.Invoke(e);
        public void Publish(BombExplodedEvent e) => BombExploded?.Invoke(e);
        public void Publish(RoundEndEvent e) => RoundEnd?.Invoke(e);
        public void Publish(MatchEndEvent e) => MatchEnd?.Invoke(e);
        public void PublishFeed(string message) => Feed?.Invoke(message);

        /// <summary>切局时清掉所有订阅, 防止上一局的 UI 仍在接收事件。</summary>
        public void ClearAll()
        {
            WeaponFired = null;
            Hit = null;
            Damage = null;
            Kill = null;
            Footstep = null;
            Gunshot = null;
            Intel = null;
            Plant = null;
            Defuse = null;
            BombExploded = null;
            RoundEnd = null;
            MatchEnd = null;
            Feed = null;
        }
    }
}