using Godot;
using IronFlow.Core;
using System;
using System.Collections.Generic;

namespace IronFlow.Game
{
    /// <summary>
    /// 对局装配器。挂在关卡场景根节点上, 负责把所有模块按正确顺序拼起来:
    ///   地图几何 -> 单位 -> 模式规则 -> 机器人 -> 网络 -> HUD/雷达/大地图
    /// 这样各模块之间不互相引用, 装配顺序集中在一处, 便于调试与替换。
    /// </summary>
    public partial class MatchRunner : Node3D
    {
        [Export] public Node3D WorldRoot { get; set; } = null!;
        [Export] public Node UnitRoot { get; set; } = null!;
        [Export] public Node HudRoot { get; set; } = null!;
        [Export] public PackedScene UnitScene { get; set; } = null!;

        public RuntimeState State => GameSession.Instance != null ? GameSession.Instance.State : _fallbackState;
        private readonly RuntimeState _fallbackState = new();

        public MapData? Map { get; private set; }
        public Node? ModeNode { get; private set; }
        public readonly List<Combat.UnitBody> Units = new();

        private Combat.UnitBody? _localUnit;
        private bool _started;

        public override void _Ready()
        {
            var session = GameSession.Instance;
            if (session == null)
            {
                GD.PrintErr("[Match] 找不到 GameSession autoload, 无法装配对局");
                return;
            }

            var req = session.PendingRequest;

            // 1. 地图
            Map = session.Map ?? session.LoadMap(req.MapId);
            if (Map == null)
            {
                GD.PrintErr("[Match] 地图载入失败, 中止装配");
                return;
            }

            // 2. 世界几何
            BuildWorld(session);

            // 3. 模式规则
            SetupMode(session, req);

            // 4. 单位 (本地玩家 + 机器人)
            SpawnUnits(session, req);

            // 5. HUD / 雷达 / 大地图
            SetupHud(session);

            _started = true;
            GD.Print($"[Match] 对局装配完成: 地图 {Map.DisplayName}, 模式 {req.ModeId}, 单位 {Units.Count}");
        }

        // ------------------------------------------------------------------

        private void BuildWorld(GameSession session)
        {
            if (Map == null || WorldRoot == null) return;

            var mats = new World.MapMaterialLibrary();
            mats.Load();
            var geo = World.MapBuilder.Build(Map, mats);
            geo.Name = "MapGeometry";
            WorldRoot.AddChild(geo);
        }

        private void SetupMode(GameSession session, MatchRequest req)
        {
            Modes.MatchMode? mode = req.ModeId switch
            {
                "demolition" => new Modes.Demolition(),
                _ => new Modes.TeamDeathmatch(),
            };

            if (mode == null) return;

            mode.Name = "MatchMode";
            AddChild(mode);
            ModeNode = mode;

            mode.Attach(session.State, Map!, session.Config);
            mode.Start();
            mode.OnMatchEnd += outcome =>
            {
                GD.Print($"[Match] 对局结束: {outcome}");
                GetTree().CreateTimer(4.0).Timeout += () =>
                {
                    GetTree().ReloadCurrentScene();
                };
            };
        }

        private void SpawnUnits(GameSession session, MatchRequest req)
        {
            if (Map == null || UnitRoot == null || UnitScene == null) return;

            int id = 1;

            // 本地玩家 —— 红队
            _localUnit = CreateUnit(id++, Team.Red, isLocal: true, name: "你");
            if (_localUnit != null) AttachController(session, _localUnit);

            // 机器人
            for (int i = 0; i < req.BotPerTeam; i++)
                CreateUnit(id++, Team.Red, isLocal: false, name: $"赤{i + 1}");

            for (int i = 0; i < req.PlayersPerTeam + req.BotPerTeam; i++)
                CreateUnit(id++, Team.Blue, isLocal: false, name: $"苍{i + 1}");
        }

        private Combat.UnitBody? CreateUnit(int id, Team team, bool isLocal, string name)
        {
            if (UnitScene == null) return null;

            var node = UnitScene.Instantiate();
            if (node is not Combat.UnitBody body)
            {
                node.QueueFree();
                return null;
            }

            body.UnitId = id;
            body.Team = team;
            body.DisplayName = name;
            body.SlotNumber = id;
            body.IsLocalController = isLocal;
            body.Name = $"unit_{id}";
            body.AddToGroup("units");

            UnitRoot.AddChild(body);
            Units.Add(body);

            // 写入共享运行时状态 —— 雷达/大地图读的就是这里
            var intel = new UnitIntel
            {
                Id = id,
                Name = name,
                Team = team,
                IsLocal = isLocal,
                IsBot = !isLocal,
                SlotNumber = id,
                State = UnitState.Alive,
                Health01 = 1f,
                Armor01 = 1f,
                // 队友无条件可见; 敌人初始为"未知", 必须被感知过才上图 (防透视)
                Known = IntelSource.None,
            };
            body.Intel = intel;
            GameSession.Instance!.State.Units[id] = intel;
            if (isLocal) GameSession.Instance!.State.LocalUnitId = id;

            return body;
        }

        private void AttachController(GameSession session, Combat.UnitBody body)
        {
            // 本地控制器由 PlayerController 自己接管输入; 这里只做位置初始化。
            if (Map == null) return;
            var pts = Map.SpawnPoints(body.Team);
            if (pts.Count == 0) return;
            var p = pts[0];
            body.GlobalPosition = MapData.TopDownToWorld(p.X, p.Y, 0.1f);
            body.Intel = session.State.GetOrCreate(body.UnitId);
        }

        private void SetupHud(GameSession session)
        {
            if (HudRoot == null) return;
            session.InMenu = false;
        }

        public override void _Process(double delta)
        {
            if (!_started) return;

            // 把本地单位的位置/朝向同步到 intel, 保证雷达与大地图逐帧一致
            var state = GameSession.Instance?.State;
            if (state == null) return;

            foreach (var u in Units)
            {
                var i = u.Intel;
                if (i == null) continue;
                var p = u.GlobalPosition;
                i.PosX = p.X;
                i.PosY = p.Y;
                i.PosZ = p.Z;
                i.Health01 = u.MaxHealth > 0 ? u.Health / u.MaxHealth : 0f;
                i.Armor01 = u.MaxArmor > 0 ? u.Armor / u.MaxArmor : 0f;
                i.State = u.State;
            }

            // 注意: 不能写成 `cond ? m.Tick(...) : null` —— Tick 返回 void,
            // void 不是表达式, 条件运算符无法推断类型。必须用 if 语句。
            if (ModeNode is Modes.MatchMode m)
                m.Tick((float)delta);
        }
    }
}