using Godot;
using IronFlow.Core;
using System;
using System.Collections.Generic;

namespace IronFlow.Game
{
    /// <summary>
    /// 全局会话 (autoload "Game")。
    /// 职责: 载入配置、持有 <see cref="RuntimeState"/> 与 <see cref="EventBus"/>、
    /// 提供跨场景切换的持久状态。**它不直接构造对局** —— 对局由
    /// <see cref="MatchRunner"/> 在关卡场景里装配, 这样"菜单 -> 对局 -> 回菜单"
    /// 不会把模式实例泄漏到autoload里。
    /// </summary>
    public partial class GameSession : Node
    {
        public static GameSession? Instance { get; private set; }

        /// <summary>小地图 / 大地图 / HUD / 模式规则共用的唯一地图数据源。</summary>
        public RuntimeState State { get; } = new();

        /// <summary>跨模块事件总线。</summary>
        public EventBus Bus { get; } = new();

        /// <summary>全局配置 (data/config_global.yaml + weapons.yaml)。</summary>
        public GameConfig Config { get; private set; } = null!;

        /// <summary>当前载入的地图数据。</summary>
        public MapData? Map { get; private set; }

        /// <summary>最近一次请求的对局参数, 由主菜单写入, 由 MatchRunner 消费。</summary>
        public MatchRequest PendingRequest { get; set; } = MatchRequest.Default;

        /// <summary>是否在菜单/结算界面 (此时 HUD 应隐藏)。</summary>
        public bool InMenu { get; set; } = true;

        public override void _EnterTree()
        {
            base._EnterTree();
            Instance = this;
        }

        public override void _ExitTree()
        {
            base._ExitTree();
            if (Instance == this) Instance = null;
        }

        public override void _Ready()
        {
            string cfgPath = ProjectSettings.GlobalizePath("res://data/config_global.yaml");
            try
            {
                Config = GameConfig.Load(cfgPath);
                GD.Print($"[Game] 配置载入完成: 主武器 {Config.Weapons?.Primaries.Count ?? 0} 把, " +
                         $"副武器 {Config.Weapons?.Secondaries.Count ?? 0} 把, " +
                         $"近战 {Config.Weapons?.Melees.Count ?? 0} 把, " +
                         $"投掷物 {Config.Weapons?.Throwables.Count ?? 0} 种");
            }
            catch (Exception e)
            {
                GD.PrintErr($"[Game] 配置载入失败: {e.Message}");
            }
        }

        /// <summary>载入一张地图 (解析 yaml + 建立 MapData)。失败返回 null。</summary>
        public MapData? LoadMap(string mapId)
        {
            string path = ProjectSettings.GlobalizePath($"res://maps/{mapId}.yaml");
            if (!System.IO.File.Exists(path))
            {
                GD.PrintErr($"[Game] 地图不存在: {mapId}");
                return null;
            }

            try
            {
                Map = MapLoader.LoadFromFile(path);
                State.MapId = Map.Id;
                GD.Print($"[Game] 地图载入: {Map.DisplayName} ({Map.Id}), " +
                         $"墙 {Map.Boxes.Count}, 兴趣点 {Map.Poi.Count}, 导航点 {Map.NavNodes.Count}");
                return Map;
            }
            catch (Exception e)
            {
                GD.PrintErr($"[Game] 地图解析失败 {mapId}: {e.Message}");
                return null;
            }
        }

        /// <summary>清掉上一局遗留的运行时状态与订阅。</summary>
        public void ResetForNewMatch()
        {
            Bus.ClearAll();
            State.Clear();

            // 【AudioBus 是常驻节点, ClearAll 会把它的订阅一起清掉】
            //
            // AudioBus 在 _EnterTree 里只 Subscribe 一次 (挂在 GameSession 下, 跨场景常驻);
            // 它的 ResolveBus() 注释写着"下一次发声前自动重挂", 但那个函数从没被调用过。
            // 一旦真的 ClearAll, 下一局会整局静音。这里显式让它重新挂上。
            IronFlow.Audio.AudioBus.Instance?.ResubscribeAfterBusReset();
        }
    }

    /// <summary>一次对局的请求参数 (主菜单选择, MatchRunner 执行)。</summary>
    public sealed class MatchRequest
    {
        public string MapId = "railyard_cut";
        public string ModeId = "team_deathmatch";   // team_deathmatch / demolition
        public int PlayersPerTeam = 5;
        public int BotPerTeam = 4;
        public bool UseNetwork = false;             // 原型默认单机; 网络接口保留
        public int SimulatedLatencyMs = 0;

        public static MatchRequest Default => new();
    }
}