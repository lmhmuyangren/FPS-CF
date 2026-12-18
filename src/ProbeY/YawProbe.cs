using System;
using System.Collections.Generic;
using Godot;

namespace IronFlow.ProbeY
{
    /// <summary>
    /// 临时探针: 量"机器人转身后 Intel.Yaw 有没有跟着变" (验完即删)。
    /// 只用反射读字段, 不做 Variant 模式匹配, 不碰 GodotSharp 的包装类型。
    /// </summary>
    public partial class YawProbe : Node
    {
        private sealed class Entry
        {
            public Node Body = null!;
            public object Intel = null!;
            public bool IsLocal;
            public bool WasDead;
            public float LastYaw;
            public float MaxDelta;
            public int WritesSeen;
            public int Id;
        }

        private readonly List<Entry> _entries = new();
        private double _nextSample;
        private double _startAt;
        private bool _done;

        /// <summary>探针自测: 0 就是探针没接上。</summary>
        public int UnitsSeen;
        public int BotsSeen;
        public int LocalSeen;

        public double MaxBotDelta;
        public double MaxLocalDelta;
        public int BotsMoved;
        public int RespawnSeen;

        public override void _Ready()
        {
            _nextSample = Time.GetTicksMsec() / 1000.0 + 1.5;
            GD.Print("[YawProbe] 探针已挂上");
        }

        public override void _Process(double delta)
        {
            double now = Time.GetTicksMsec() / 1000.0;

            if (now < _nextSample) return;
            _nextSample = now + 0.10;

            if (_entries.Count == 0)
            {
                Collect();
                if (_entries.Count == 0) return;
            }

            foreach (Entry e in _entries)
            {
                float yaw = ReadFloat(e.Intel, "Yaw");
                bool dead = ReadFloat(e.Intel, "State") > 0.5f;   // UnitState.Dead != Alive

                if (dead != e.WasDead)
                {
                    // 死/活翻转 —— 复活那一刻 MatchMode 会重设 Yaw, 那段不算"转向跟不上"。
                    if (e.WasDead && !dead) RespawnSeen++;
                    e.WasDead = dead;
                    e.LastYaw = yaw;
                    continue;
                }

                float d = MathF.Abs(WrapPi(yaw - e.LastYaw));
                if (d > e.MaxDelta) e.MaxDelta = d;
                if (d > 0.01f) e.WritesSeen++;
                e.LastYaw = yaw;
            }

            if (now > _nextSample + 4.0) Report();
        }

        private void Collect()
        {
            foreach (Node n in GetTree().GetNodesInGroup("units"))
            {
                object? intel = n.Get("Intel");
                if (intel == null) continue;

                _entries.Add(new Entry
                {
                    Body = n,
                    Intel = intel,
                    IsLocal = ReadBool(intel, "IsLocal"),
                    Id = (int)ReadFloat(intel, "Id"),
                    LastYaw = ReadFloat(intel, "Yaw"),
                });
                UnitsSeen++;
                if (ReadBool(intel, "IsLocal")) LocalSeen++; else BotsSeen++;
            }
        }

        private void Report()
        {
            if (_done) return;
            _done = true;

            foreach (Entry e in _entries)
            {
                if (e.IsLocal) MaxLocalDelta = Math.Max(MaxLocalDelta, e.MaxDelta);
                else
                {
                    MaxBotDelta = Math.Max(MaxBotDelta, e.MaxDelta);
                    if (e.MaxDelta > 0.01f) BotsMoved++;
                }
            }

            GD.Print($"[YawProbe] 单位={UnitsSeen} 机器人={BotsSeen} 本地={LocalSeen}");
            GD.Print($"[YawProbe] 机器人 Intel.Yaw 单步最大变化 = {MaxBotDelta:F5} rad, " +
                     $"变化过的机器人数 = {BotsMoved}/{BotsSeen}");
            GD.Print($"[YawProbe] 本地玩家 Intel.Yaw 单步最大变化 = {MaxLocalDelta:F5} rad");
            GD.Print($"[YawProbe] 期间生死翻转次数 = {RespawnSeen}");
            foreach (Entry e in _entries)
                GD.Print($"[YawProbe]   id={e.Id} local={e.IsLocal} " +
                         $"maxΔ={e.MaxDelta:F5} 变动次数={e.WritesSeen}");
            GetTree().Quit(0);
        }

        private static float ReadFloat(object o, string name)
        {
            var t = o.GetType();
            if (t.GetField(name) is System.Reflection.FieldInfo f)
                return f.GetValue(o) is float fv ? fv : 0f;
            if (t.GetProperty(name) is System.Reflection.PropertyInfo pr)
                return pr.GetValue(o, null) is float pv ? pv : 0f;
            return float.NaN;
        }

        private static bool ReadBool(object o, string name)
        {
            var t = o.GetType();
            if (t.GetField(name) is System.Reflection.FieldInfo f)
                return f.GetValue(o) is bool bv && bv;
            if (t.GetProperty(name) is System.Reflection.PropertyInfo pr)
                return pr.GetValue(o, null) is bool pv && pv;
            return false;
        }

        private static float WrapPi(float a)
        {
            while (a > MathF.PI) a -= 2f * MathF.PI;
            while (a < -MathF.PI) a += 2f * MathF.PI;
            return a;
        }
    }
}