using Godot;
using IronFlow.Core;
using System;
using System.Collections.Generic;
using System.IO;

namespace IronFlow.Game
{
    /// <summary>
    /// 全局配置。data/config_global.yaml 只在这里解析一次, 其它模块通过
    /// <see cref="Current"/> 读取, 避免各模块各自解析 YAML。
    /// </summary>
    public sealed class GameConfig
    {
        public static GameConfig? Current { get; private set; }

        public PlayerConfig Player = new();
        public ThrowableConfig Throwable = new();
        public BombConfig Bomb = new();
        public MatchConfigGlobal Match = new();
        public BotConfig Bot = new();
        public ScoringConfig Scoring = new();
        public Dictionary<string, string> Teams = new();

        /// <summary>武器数据表 (data/weapons.yaml)。</summary>
        public WeaponTable? Weapons;

        // ---------------------------------------------------------------------
        //  原始配置段 (Variant 字典)
        //
        //  为什么除了强类型字段还要留一份原始字典:
        //  PlayerConfig / BotConfig 只覆盖了"每个字段一个标量"的情况, 但 config_global.yaml
        //  里还有一些**结构化**的值 (例如 bot.strafe_change_interval 是 [min, max] 数组),
        //  以及 BotBrain 这类下游模块想自己按 key 读取的参数。
        //  BotBrain.Configure(map, state, configBot, configPlayer) 要的就是这两个字典 ——
        //  之前没人传, 机器人一直用的是代码兜底值, 配置表形同虚设。
        // ---------------------------------------------------------------------

        /// <summary>config_global.yaml 的 <c>player:</c> 段原始字典。</summary>
        public Godot.Collections.Dictionary? PlayerRaw { get; private set; }

        /// <summary>config_global.yaml 的 <c>bot:</c> 段原始字典。</summary>
        public Godot.Collections.Dictionary? BotRaw { get; private set; }

        public static GameConfig Load(string path)
        {
            var cfg = new GameConfig();
            Current = cfg;

            string text = File.ReadAllText(path);
            var v = Json.ParseString(MapLoader.YamlToJsonPublic(text));
            if (v.VariantType != Variant.Type.Dictionary)
                throw new Exception("config_global.yaml 解析失败: " + path);

            var root = (Godot.Collections.Dictionary)v;

            cfg.Player.Read(MapLoader.ChildDict(root, "player"));
            cfg.Throwable.Read(MapLoader.ChildDict(root, "throwable"));
            cfg.Bomb.Read(MapLoader.ChildDict(root, "bomb"));
            cfg.Match.Read(MapLoader.ChildDict(root, "match"));
            cfg.Bot.Read(MapLoader.ChildDict(root, "bot"));
            cfg.Scoring.Read(MapLoader.ChildDict(root, "scoring"));

            // 原始段留给下游模块按 key 自取 (见上面 PlayerRaw / BotRaw 的说明)
            cfg.PlayerRaw = MapLoader.ChildDict(root, "player");
            cfg.BotRaw = MapLoader.ChildDict(root, "bot");

            var teams = MapLoader.ChildDict(root, "teams");
            if (teams != null)
                foreach (var k in teams.Keys)
                    cfg.Teams[k.AsString()] = MapLoader.StrOf(teams, k.AsString(), k.AsString());

            string weaponPath = Path.Combine(Path.GetDirectoryName(path) ?? ".", "weapons.yaml");
            if (File.Exists(weaponPath))
                cfg.Weapons = WeaponTable.Load(weaponPath);

            return cfg;
        }
    }

    public sealed class PlayerConfig
    {
        public float MaxHealth = 100f;
        public float MaxArmor = 100f;
        public float ArmorCapPerHit = 0.5f;
        public float RespawnDelayTeam = 3f;
        public float SpeedRun = 5.4f;
        public float SpeedWalk = 3.1f;
        public float SpeedCrouch = 1.7f;
        public float AirControl = 0.30f;
        public float AccelGround = 12f;
        public float AccelAir = 2f;
        public float Friction = 9f;
        public float HitFlinchMultiplier = 0.45f;
        public float HitFlinchTime = 0.28f;
        public float JumpVelocity = 5f;
        public float CrouchHeight = 1.15f;
        public float StandHeight = 1.75f;
        public float EyeHeight = 1.60f;
        public float EyeHeightCrouch = 1.02f;
        public float StepSpeedThreshold = 2.2f;
        public float Radius = 0.36f;
        public float Fov = 78f;
        public float AdsFov = 58f;
        public float MouseSensitivity = 0.0022f;
        public float MeleeDamage = 55f;
        public float MeleeRange = 2f;
        public float MeleeCooldown = 0.62f;
        public float GrenadeCooldown = 0.95f;
        public float SwitchTimeDefault = 0.55f;
        public float HealthRegenDelay = 6f;
        public float HealthRegenRate = 22f;

        public void Read(Godot.Collections.Dictionary? d)
        {
            if (d == null) return;
            MaxHealth = F(d, "max_health", MaxHealth);
            MaxArmor = F(d, "max_armor", MaxArmor);
            ArmorCapPerHit = F(d, "armor_cap_per_hit", ArmorCapPerHit);
            RespawnDelayTeam = F(d, "respawn_delay_team", RespawnDelayTeam);
            SpeedRun = F(d, "speed_run", SpeedRun);
            SpeedWalk = F(d, "speed_walk", SpeedWalk);
            SpeedCrouch = F(d, "speed_crouch", SpeedCrouch);
            AirControl = F(d, "speed_air_control", AirControl);
            AccelGround = F(d, "accel_ground", AccelGround);
            AccelAir = F(d, "accel_air", AccelAir);
            Friction = F(d, "friction", Friction);
            HitFlinchMultiplier = F(d, "hit_flinch_multiplier", HitFlinchMultiplier);
            HitFlinchTime = F(d, "hit_flinch_time", HitFlinchTime);
            JumpVelocity = F(d, "jump_velocity", JumpVelocity);
            CrouchHeight = F(d, "crouch_height", CrouchHeight);
            StandHeight = F(d, "stand_height", StandHeight);
            EyeHeight = F(d, "eye_height", EyeHeight);
            EyeHeightCrouch = F(d, "eye_height_crouch", EyeHeightCrouch);
            StepSpeedThreshold = F(d, "step_speed_threshold", StepSpeedThreshold);
            Radius = F(d, "radius", Radius);
            Fov = F(d, "fov", Fov);
            AdsFov = F(d, "ads_fov", AdsFov);
            MouseSensitivity = F(d, "mouse_sensitivity_default", MouseSensitivity);
            MeleeDamage = F(d, "melee_damage", MeleeDamage);
            MeleeRange = F(d, "melee_range", MeleeRange);
            MeleeCooldown = F(d, "melee_cooldown", MeleeCooldown);
            GrenadeCooldown = F(d, "grenade_cooldown", GrenadeCooldown);
            SwitchTimeDefault = F(d, "switch_time_default", SwitchTimeDefault);
            HealthRegenDelay = F(d, "health_regen_delay", HealthRegenDelay);
            HealthRegenRate = F(d, "health_regen_rate", HealthRegenRate);
        }

        public static float F(Godot.Collections.Dictionary d, string k, float def)
        {
            if (d == null || !d.ContainsKey(k)) return def;
            var v = (Variant)d[k];
            return v.VariantType switch
            {
                Variant.Type.Int => v.AsInt32(),
                Variant.Type.Float => (float)v.AsDouble(),
                _ => def,
            };
        }
    }

    public sealed class ThrowableConfig
    {
        public float Fuse = 1.7f;
        public float CookMax = 2.6f;
        public float ThrowSpeedMin = 8f;
        public float ThrowSpeedMax = 19f;
        public float ThrowUpAngle = 0.22f;
        public float GravityScale = 1f;
        public float BounceDamping = 0.42f;
        public float Friction = 0.82f;
        public float RadiusDamage = 3.6f;
        public float Mass = 0.25f;

        public void Read(Godot.Collections.Dictionary? d)
        {
            if (d == null) return;
            Fuse = PlayerConfig.F(d, "fuse", Fuse);
            CookMax = PlayerConfig.F(d, "cook_max", CookMax);
            ThrowSpeedMin = PlayerConfig.F(d, "throw_speed_min", ThrowSpeedMin);
            ThrowSpeedMax = PlayerConfig.F(d, "throw_speed_max", ThrowSpeedMax);
            ThrowUpAngle = PlayerConfig.F(d, "throw_up_angle", ThrowUpAngle);
            GravityScale = PlayerConfig.F(d, "gravity_scale", GravityScale);
            BounceDamping = PlayerConfig.F(d, "bounce_damping", BounceDamping);
            Friction = PlayerConfig.F(d, "friction", Friction);
            RadiusDamage = PlayerConfig.F(d, "radius_damage", RadiusDamage);
            Mass = PlayerConfig.F(d, "body_physics_mass", Mass);
        }
    }

    public sealed class BombConfig
    {
        public float PlantHoldTime = 3.2f;
        public float DefuseHoldTime = 5f;
        public float DefuseHoldTimeKit = 2.5f;
        public bool PlantInterruptDamage = true;
        public bool DefuseInterruptDamage = true;
        public float ExplosionRadius = 9f;
        public float ExplosionDamageMax = 480f;
        public float ExplosionDelayAfterPlant = 45f;

        public void Read(Godot.Collections.Dictionary? d)
        {
            if (d == null) return;
            PlantHoldTime = PlayerConfig.F(d, "plant_hold_time", PlantHoldTime);
            DefuseHoldTime = PlayerConfig.F(d, "defuse_hold_time", DefuseHoldTime);
            DefuseHoldTimeKit = PlayerConfig.F(d, "defuse_hold_time_kit", DefuseHoldTimeKit);
            PlantInterruptDamage = B(d, "plant_interrupt_damage", PlantInterruptDamage);
            DefuseInterruptDamage = B(d, "defuse_interrupt_damage", DefuseInterruptDamage);
            ExplosionRadius = PlayerConfig.F(d, "explosion_radius", ExplosionRadius);
            ExplosionDamageMax = PlayerConfig.F(d, "explosion_damage_max", ExplosionDamageMax);
            ExplosionDelayAfterPlant = PlayerConfig.F(d, "explosion_delay_after_plant", ExplosionDelayAfterPlant);
        }

        public static bool B(Godot.Collections.Dictionary d, string k, bool def)
        {
            if (d == null || !d.ContainsKey(k)) return def;
            var v = (Variant)d[k];
            return v.VariantType == Variant.Type.Bool ? v.AsBool() : def;
        }
    }

    public sealed class MatchConfigGlobal
    {
        public int TdmScoreLimit = 50;
        public float TdmTimeLimit = 480f;
        public float TdmRespawnDelay = 3f;
        public float BombRoundTime = 105f;
        public float BombDefuseTime = 45f;
        public float BombRoundPrep = 12f;
        public int BombRoundsToWin = 8;
        public int BombSideswapRound = 7;
        public float BombFreezeTime = 3f;

        public void Read(Godot.Collections.Dictionary? d)
        {
            if (d == null) return;
            TdmScoreLimit = I(d, "tdm_score_limit", TdmScoreLimit);
            TdmTimeLimit = PlayerConfig.F(d, "tdm_time_limit", TdmTimeLimit);
            TdmRespawnDelay = PlayerConfig.F(d, "tdm_respawn_delay", TdmRespawnDelay);
            BombRoundTime = PlayerConfig.F(d, "bomb_round_time", BombRoundTime);
            BombDefuseTime = PlayerConfig.F(d, "bomb_defuse_time", BombDefuseTime);
            BombRoundPrep = PlayerConfig.F(d, "bomb_round_prep", BombRoundPrep);
            BombRoundsToWin = I(d, "bomb_rounds_to_win", BombRoundsToWin);
            BombSideswapRound = I(d, "bomb_sideswap_round", BombSideswapRound);
            BombFreezeTime = PlayerConfig.F(d, "bomb_freeze_time", BombFreezeTime);
        }

        public static int I(Godot.Collections.Dictionary d, string k, int def)
        {
            if (d == null || !d.ContainsKey(k)) return def;
            var v = (Variant)d[k];
            return v.VariantType switch
            {
                Variant.Type.Int => v.AsInt32(),
                Variant.Type.Float => (int)v.AsDouble(),
                _ => def,
            };
        }
    }

    public sealed class BotConfig
    {
        public float TickThink = 0.12f;
        public float ReactionMin = 0.16f;
        public float ReactionMax = 0.42f;
        public float AimTurnSpeed = 7.5f;
        public float AimErrorDeg = 2.4f;
        public float BurstPauseMin = 0.12f;
        public float BurstPauseMax = 0.55f;
        public float PreferredRange = 12f;
        public float HearRange = 34f;
        public float SightRange = 90f;
        public float FovDeg = 130f;
        public float StrafeMin = 0.5f;
        public float StrafeMax = 1.4f;
        public float HeadshotChance = 0.18f;

        public void Read(Godot.Collections.Dictionary? d)
        {
            if (d == null) return;
            TickThink = PlayerConfig.F(d, "tick_think", TickThink);
            ReactionMin = PlayerConfig.F(d, "reaction_time_min", ReactionMin);
            ReactionMax = PlayerConfig.F(d, "reaction_time_max", ReactionMax);
            AimTurnSpeed = PlayerConfig.F(d, "aim_turn_speed", AimTurnSpeed);
            AimErrorDeg = PlayerConfig.F(d, "aim_error_deg", AimErrorDeg);
            BurstPauseMin = PlayerConfig.F(d, "burst_pause_min", BurstPauseMin);
            BurstPauseMax = PlayerConfig.F(d, "burst_pause_max", BurstPauseMax);
            PreferredRange = PlayerConfig.F(d, "preferred_range", PreferredRange);
            HearRange = PlayerConfig.F(d, "hear_range", HearRange);
            SightRange = PlayerConfig.F(d, "sight_range", SightRange);
            FovDeg = PlayerConfig.F(d, "fov_deg", FovDeg);
            StrafeMin = PlayerConfig.F(d, "strafe_change_interval.0", StrafeMin);
            StrafeMax = PlayerConfig.F(d, "strafe_change_interval.1", StrafeMax);
            HeadshotChance = PlayerConfig.F(d, "headshot_chance", HeadshotChance);

            // strafe_change_interval 在 yaml 里是行内数组, 单独取
            if (d.ContainsKey("strafe_change_interval"))
            {
                var arr = MapLoader.ArrayOf((Variant)d["strafe_change_interval"]);
                if (arr != null && arr.Count >= 2)
                {
                    StrafeMin = (float)arr[0].AsDouble();
                    StrafeMax = (float)arr[1].AsDouble();
                }
            }
        }
    }

    public sealed class ScoringConfig
    {
        public int Kill = 1;
        public int HeadshotKill = 1;
        public int Plant = 5;
        public int Defuse = 5;
        public int RoundWinElimination = 3;
        public int RoundWinBomb = 4;
        public int RoundWinTime = 1;

        public void Read(Godot.Collections.Dictionary? d)
        {
            if (d == null) return;
            Kill = MatchConfigGlobal.I(d, "kill", Kill);
            HeadshotKill = MatchConfigGlobal.I(d, "headshot_kill", HeadshotKill);
            Plant = MatchConfigGlobal.I(d, "plant", Plant);
            Defuse = MatchConfigGlobal.I(d, "defuse", Defuse);
            RoundWinElimination = MatchConfigGlobal.I(d, "round_win_elimination", RoundWinElimination);
            RoundWinBomb = MatchConfigGlobal.I(d, "round_win_bomb", RoundWinBomb);
            RoundWinTime = MatchConfigGlobal.I(d, "round_win_time", RoundWinTime);
        }
    }
}