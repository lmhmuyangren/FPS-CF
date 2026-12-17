using Godot;
using System;
using System.Collections.Generic;

namespace IronFlow.Core
{
    /// <summary>一把武器的完整可配置参数 (对应 data/weapons.yaml 的一项)。</summary>
    public sealed class WeaponDef
    {
        public string Id = "";
        public string DisplayName = "";
        public string Slot = "primary";        // primary / secondary / melee / throwable
        public string ClassId = "";

        // --- 弹道 ---
        public float Damage = 30f;
        public float Rpm = 600f;
        public int Mag = 30;
        public int Reserve = 90;
        public int MaxReserve = 120;
        public float Penetration = 30f;
        public float HeadshotMult = 3f;
        public string FireMode = "auto";       // auto / semi / bolt
        public float BoltTime;

        // --- 后坐力 / 散布 (度) ---
        public float RecoilV = 1f;
        public float RecoilH = 0.4f;
        public float RecoilRecovery = 6f;
        public float SpreadBase = 0.5f;
        public float SpreadMove = 2f;
        public float SpreadAddPerShot = 0.3f;
        public float SpreadMax = 4f;
        public float SpreadRecovery = 7f;
        public float MovePenalty = 1f;

        // --- 时间 ---
        public float ReloadTactical = 2f;
        public float ReloadEmpty = 2.5f;
        public float AdsTime = 0.15f;
        public float DeployTime = 0.5f;

        // --- 表现 ---
        public int TracerEvery = 2;
        public float MuzzleFlashScale = 1f;
        public string SoundSet = "rifle_light";

        // --- 距离衰减 (按距离升序) ---
        public List<(float dist, float mult)> Falloff = new();

        // --- 近战 ---
        public float Range = 2f;
        public float SwingTime = 0.3f;
        public float Cooldown = 0.6f;
        public float BackstabMult = 2f;

        // --- 投掷物 ---
        public float DamageMin, DamageMax, Radius, Fuse;
        public int Count = 1;
        public float ThrowSpeed = 1f;
        public float PenaltyTeammate;
        public float SmokeDuration, SmokeGrowTime, SmokeFadeTime;

        public float Interval => Rpm > 0f ? 60f / Rpm : 0.1f;

        public float DamageAt(float distance)
        {
            if (Falloff.Count == 0) return Damage;
            float mult = 1f;
            foreach (var (d, m) in Falloff)
            {
                if (distance >= d) mult = m;
                else break;
            }
            return Damage * mult;
        }

        public bool IsGun => Slot == "primary" || Slot == "secondary";
        public bool IsMelee => Slot == "melee";
        public bool IsThrowable => Slot == "throwable";
    }

    /// <summary>武器数据表: 从 data/weapons.yaml 载入, 供运行时按 id 查询。</summary>
    public sealed class WeaponTable
    {
        private readonly Dictionary<string, WeaponDef> _byId = new();
        private readonly List<WeaponDef> _primaries = new();
        private readonly List<WeaponDef> _secondaries = new();
        private readonly List<WeaponDef> _melees = new();
        private readonly List<WeaponDef> _throwables = new();

        public IReadOnlyList<WeaponDef> Primaries => _primaries;
        public IReadOnlyList<WeaponDef> Secondaries => _secondaries;
        public IReadOnlyList<WeaponDef> Melees => _melees;
        public IReadOnlyList<WeaponDef> Throwables => _throwables;

        public static WeaponTable Load(string path)
        {
            var table = new WeaponTable();
            string text = System.IO.File.ReadAllText(path);
            var v = Json.ParseString(MapLoader.YamlToJsonPublic(text));
            if (v.VariantType != Variant.Type.Dictionary)
                throw new Exception("weapons.yaml 解析失败: " + path);

            var root = (Godot.Collections.Dictionary)v;
            foreach (string section in new[] { "primary", "secondary", "melee", "throwable" })
            {
                var d = MapLoader.ChildDict(root, section);
                if (d == null) continue;
                foreach (var key in d.Keys)
                {
                    string id = key.AsString();
                    var wd = (Godot.Collections.Dictionary)d[key];
                    var def = FromDef(id, wd, section);
                    table._byId[id] = def;
                    switch (section)
                    {
                        case "primary": table._primaries.Add(def); break;
                        case "secondary": table._secondaries.Add(def); break;
                        case "melee": table._melees.Add(def); break;
                        case "throwable": table._throwables.Add(def); break;
                    }
                }
            }
            return table;
        }

        private static WeaponDef FromDef(string id, Godot.Collections.Dictionary d, string section)
        {
            var w = new WeaponDef
            {
                Id = id,
                DisplayName = MapLoader.StrOf(d, "display_name", id),
                Slot = MapLoader.StrOf(d, "slot", section),
                ClassId = MapLoader.StrOf(d, "class", ""),
                Damage = (float)MapLoader.NumOf(d, "damage", 30),
                Rpm = (float)MapLoader.NumOf(d, "rpm", 600),
                Mag = MapLoader.IntOf(d, "mag", 30),
                Reserve = MapLoader.IntOf(d, "reserve", 90),
                MaxReserve = MapLoader.IntOf(d, "max_reserve", 120),
                Penetration = (float)MapLoader.NumOf(d, "penetration", 30),
                HeadshotMult = (float)MapLoader.NumOf(d, "headshot_mult", 3),
                FireMode = MapLoader.StrOf(d, "fire_mode", "auto"),
                BoltTime = (float)MapLoader.NumOf(d, "bolt_time", 0),
                RecoilV = (float)MapLoader.NumOf(d, "recoil_v", 1),
                RecoilH = (float)MapLoader.NumOf(d, "recoil_h", 0.4),
                RecoilRecovery = (float)MapLoader.NumOf(d, "recoil_recovery", 6),
                SpreadBase = (float)MapLoader.NumOf(d, "spread_base", 0.5),
                SpreadMove = (float)MapLoader.NumOf(d, "spread_move", 2),
                SpreadAddPerShot = (float)MapLoader.NumOf(d, "spread_add_per_shot", 0.3),
                SpreadMax = (float)MapLoader.NumOf(d, "spread_max", 4),
                SpreadRecovery = (float)MapLoader.NumOf(d, "spread_recovery", 7),
                MovePenalty = (float)MapLoader.NumOf(d, "move_penalty", 1),
                ReloadTactical = (float)MapLoader.NumOf(d, "reload_tactical", 2),
                ReloadEmpty = (float)MapLoader.NumOf(d, "reload_empty", 2.5),
                AdsTime = (float)MapLoader.NumOf(d, "ads_time", 0.15),
                DeployTime = (float)MapLoader.NumOf(d, "deploy_time", 0.5),
                TracerEvery = MapLoader.IntOf(d, "tracer_every", 2),
                MuzzleFlashScale = (float)MapLoader.NumOf(d, "muzzle_flash_scale", 1),
                SoundSet = MapLoader.StrOf(d, "sound_set", "rifle_light"),
                Range = (float)MapLoader.NumOf(d, "range", 2),
                SwingTime = (float)MapLoader.NumOf(d, "swing_time", 0.3),
                Cooldown = (float)MapLoader.NumOf(d, "cooldown", 0.6),
                BackstabMult = (float)MapLoader.NumOf(d, "backstab_mult", 2),
                DamageMin = (float)MapLoader.NumOf(d, "damage_min", 0),
                DamageMax = (float)MapLoader.NumOf(d, "damage_max", 0),
                Radius = (float)MapLoader.NumOf(d, "radius", 4),
                Fuse = (float)MapLoader.NumOf(d, "fuse", 1.7),
                Count = MapLoader.IntOf(d, "grenades_per_round", 1),
                ThrowSpeed = (float)MapLoader.NumOf(d, "throw_speed", 1),
                PenaltyTeammate = (float)MapLoader.NumOf(d, "penalty_teammate", 0),
                SmokeDuration = (float)MapLoader.NumOf(d, "smoke_duration", 0),
                SmokeGrowTime = (float)MapLoader.NumOf(d, "smoke_grow_time", 0),
                SmokeFadeTime = (float)MapLoader.NumOf(d, "smoke_fade_time", 0),
            };

            var fa = MapLoader.ChildArray(d, "falloff");
            if (fa != null)
            {
                foreach (var item in fa)
                {
                    if (item.VariantType != Variant.Type.Dictionary) continue;
                    var fd = (Godot.Collections.Dictionary)item;
                    w.Falloff.Add(((float)MapLoader.NumOf(fd, "dist", 0),
                                   (float)MapLoader.NumOf(fd, "mult", 1)));
                }
                w.Falloff.Sort((a, b) => a.dist.CompareTo(b.dist));
            }
            return w;
        }

        public WeaponDef Get(string id) => _byId.TryGetValue(id, out var w) ? w : null;
        public WeaponDef GetOrDefault(string id, WeaponDef fallback) => Get(id) ?? fallback;

        /// <summary>按 class 找默认枪 (给机器人/默认配装用)。</summary>
        public WeaponDef FirstOfClass(string cls, List<WeaponDef> list)
        {
            foreach (var w in list) if (w.ClassId == cls) return w;
            return list.Count > 0 ? list[0] : null;
        }
    }
}