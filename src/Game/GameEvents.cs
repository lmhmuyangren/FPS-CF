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
    public readonly struct WeaponFiredEvent
    {
        public readonly int AttackerUnitId;
        public readonly Team AttackerTeam;
        public readonly string WeaponId;
        public readonly Vector3 Origin;
        public readonly Vector3 Direction;
        public readonly float Distance;
    }

    /// <summary>一次命中确认 (给命中标记 / 命中反馈)。</summary>
    public readonly struct HitEvent
    {
        public readonly int AttackerUnitId;
        public readonly int VictimUnitId;
        public readonly HitBone Bone;
        public readonly float Damage;
        public readonly bool Headshot;
        public readonly bool Killed;
        public readonly float Distance;
    }

    /// <summary>一次受伤 (给受击方向指示器 / 屏幕特效)。</summary>
    public readonly struct DamageEvent
    {
        public readonly int VictimUnitId;
        public readonly int AttackerUnitId;
        public readonly float Amount;
        public readonly bool Headshot;
        public readonly Vector3 SourcePosition;
    }

    /// <summary>击杀信息 (击杀播报 / 计分)。</summary>
    public readonly struct KillEvent
    {
        public readonly int AttackerUnitId;
        public readonly int VictimUnitId;
        public readonly Team AttackerTeam;
        public readonly Team VictimTeam;
        public readonly bool Headshot;
        public readonly string WeaponId;
        public readonly float Distance;
        public readonly bool TeamKill;
    }

    /// <summary>脚步声 —— 小地图/大地图的 <see cref="IntelSource.Footstep"/> 来源。</summary>
    public readonly struct FootstepEvent
    {
        public readonly int UnitId;
        public readonly Team Team;
        public readonly Vector3 Position;
        public readonly float Loudness01;
    }

    /// <summary>枪声 —— <see cref="IntelSource.Gunshot"/> 来源。</summary>
    public readonly struct GunshotEvent
    {
        public readonly int UnitId;
        public readonly Team Team;
        public readonly Vector3 Position;
        public readonly float Loudness01;
        public readonly string WeaponId;
    }

    /// <summary>情报更新 —— 任何模块让某队伍"知道"了某个敌人时发。</summary>
    public readonly struct IntelEvent
    {
        public readonly Team ObserverTeam;
        public readonly int TargetUnitId;
        public readonly IntelSource Source;
        public readonly Vector3 Position;
        public readonly float Uncertainty;
    }

    public readonly struct PlantEvent
    {
        public readonly int UnitId;
        public readonly Team Team;
        public readonly string SiteId;
        public readonly Vector3 Position;
    }

    public readonly struct DefuseEvent
    {
        public readonly int UnitId;
        public readonly Team Team;
        public readonly bool Completed;
        public readonly bool HasKit;
    }

    public readonly struct BombExplodedEvent
    {
        public readonly string SiteId;
        public readonly Vector3 Position;
        public readonly int KilledCount;
    }

    public readonly struct RoundEndEvent
    {
        public readonly Team Winner;
        public readonly string Reason;
        public readonly int RedScore;
        public readonly int BlueScore;
        public readonly int RoundIndex;
    }

    public readonly struct MatchEndEvent
    {
        public readonly Team Winner;
        public readonly string Reason;
        public readonly int RedScore;
        public readonly int BlueScore;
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