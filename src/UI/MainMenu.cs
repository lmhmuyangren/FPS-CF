using Godot;
using IronFlow.Game;
using System.Collections.Generic;

namespace IronFlow.UI
{
    /// <summary>
    /// 主菜单: 选地图 / 选模式 / 选人数, 然后进入游戏。
    /// 全部为原创文案与原创配色, 不使用任何 CF 素材。
    /// </summary>
    public partial class MainMenu : Control
    {
        private OptionButton _mapOpt = null!;
        private OptionButton _modeOpt = null!;
        private OptionButton _sizeOpt = null!;
        private CheckBox _netOpt = null!;
        private Label _desc = null!;
        private Label _title = null!;

        /// <summary>
        /// 设置面板。UI 用代码构建 (SettingsPanel 自己拼控件), 没有对应的 .tscn;
        /// "设置"按钮在 main_menu.tscn 的 BtnRow 里声明, 这里只负责连线。
        /// </summary>
        private SettingsPanel _settings = null!;

        private static readonly (string Id, string Label)[] Maps =
        {
            ("railyard_cut", "断轨货场 RAILYARD CUT"),
            ("saltworks_arcade", "盐厂回廊 SALTWORKS ARCADE"),
        };

        private static readonly (string Id, string Label)[] Modes =
        {
            ("team_deathmatch", "团队竞技 TEAM DEATHMATCH"),
            ("demolition", "爆破模式 DEMOLITION"),
        };

        private static readonly (int PerTeam, string Label)[] Sizes =
        {
            (5, "5v5"),
            (8, "8v8"),
            (16, "16v16"),
        };

        public override void _Ready()
        {
            var session = GameSession.Instance;
            if (session != null) session.InMenu = true;

            // 节点路径必须和 main_menu.tscn 的实际层级**逐字一致**。
            // 这里之前写的是 Layout/Desc、Layout/Panel/MapRow/... —— 少了一层
            // Panel/Margin/VBox, 运行时全部报 "Node not found" 然后 NullReferenceException。
            // 场景真实层级 (见 scenes/main_menu.tscn):
            //   Layout (VBoxContainer)
            //     ├ Title / Subtitle / Spacer / Hint
            //     ├ Panel (PanelContainer)
            //     │   └ Margin (MarginContainer)
            //     │        └ VBox (VBoxContainer)
            //     │             ├ MapRow/MapLbl, MapRow/MapOpt
            //     │             ├ ModeRow/ModeLbl, ModeRow/ModeOpt
            //     │             ├ SizeRow/SizeLbl, SizeRow/SizeOpt
            //     │             ├ NetRow/NetLbl, NetRow/NetChk
            //     │             └ Desc
            //     └ BtnRow ├ StartBtn / SettingsBtn / QuitBtn
            const string VBox = "Layout/Panel/Margin/VBox";

            _title = GetNode<Label>("Layout/Title");
            _desc = GetNode<Label>(VBox + "/Desc");
            _mapOpt = GetNode<OptionButton>(VBox + "/MapRow/MapOpt");
            _modeOpt = GetNode<OptionButton>(VBox + "/ModeRow/ModeOpt");
            _sizeOpt = GetNode<OptionButton>(VBox + "/SizeRow/SizeOpt");
            _netOpt = GetNode<CheckBox>(VBox + "/NetRow/NetChk");

            foreach (var (id, label) in Maps) _mapOpt.AddItem(label);
            foreach (var (id, label) in Modes) _modeOpt.AddItem(label);
            foreach (var (n, label) in Sizes) _sizeOpt.AddItem(label);

            _mapOpt.ItemSelected += _ => UpdateDesc();
            _modeOpt.ItemSelected += _ => UpdateDesc();
            _sizeOpt.Select(0);
            _mapOpt.Select(0);
            _modeOpt.Select(0);

            // 【§CY 主菜单按钮接线修正】
            //
            // 原来 Panel 里还有一个空的 `Layout/Panel/StartBtn` (PanelContainer 直属子节点):
            // 容器会把所有子 Control 都铺满整个内容区 → 这个"隐形按钮"盖在地图/模式/人数
            // 下拉框和说明文字上, 点可见的 `开始对局`(StartBtn2) 没反应, 点下拉框反而直接开局
            // (QA 报告 #1, P0)。现在: 隐形 StartBtn 已从 main_menu.tscn 删除, 可见按钮
            // 改名 StartBtn 并接上 StartMatch; 回归测试 tests/SmokeTest/menu.tscn 钉住:
            // 选项区里没有 Button 子节点、选选项不开局、按 StartBtn 才开局。
            GetNode<Button>("Layout/BtnRow/StartBtn").Pressed += StartMatch;
            GetNode<Button>("Layout/BtnRow/QuitBtn").Pressed += () => GetTree().Quit();

            // ---- 设置面板 ----
            // 面板控件全部由 SettingsPanel 代码构建 (没有独立 .tscn);
            // "设置"按钮在 main_menu.tscn 的 BtnRow 里声明, 这里连线切换显隐。
            _settings = new SettingsPanel { Name = "SettingsPanel", Visible = false };
            AddChild(_settings);
            // Button.Pressed 是 Action (无参)。写成 `_ => ...` 会 CS1593
            // "委托 Action 未采用 1 个参数" —— 那只适用于 ToggleOn 之类带参事件。
            GetNode<Button>("Layout/BtnRow/SettingsBtn").Pressed += () => _settings.Toggle();

            UpdateDesc();
            GD.Print("[Menu] 主菜单就绪");
        }

        private void UpdateDesc()
        {
            int mi = _mapOpt.Selected;
            int di = _modeOpt.Selected;
            if (mi < 0) mi = 0;
            if (di < 0) di = 0;

            var session = GameSession.Instance;
            string mapDesc = "";
            if (session != null)
            {
                var map = session.LoadMap(Maps[mi].Id);
                mapDesc = map?.Description ?? "";
            }

            string modeDesc = di == 0
                ? "红蓝两队固定复活, 击杀计分, 先到目标分数或时间结束。"
                : "回合制攻防。进攻方下包, 防守方拆包。A/B 双包点。";

            _desc.Text = $"【{Maps[mi].Label}】\n{mapDesc}\n\n【模式】{modeDesc}";
        }

        private void StartMatch()
        {
            var session = GameSession.Instance;
            if (session == null)
            {
                GD.PrintErr("[Menu] GameSession 缺失, 无法开始");
                return;
            }

            int mi = System.Math.Max(0, _mapOpt.Selected);
            int di = System.Math.Max(0, _modeOpt.Selected);
            int si = System.Math.Max(0, _sizeOpt.Selected);

            session.PendingRequest = new MatchRequest
            {
                MapId = Maps[mi].Id,
                ModeId = Modes[di].Id,
                PlayersPerTeam = Sizes[si].PerTeam,
                BotPerTeam = System.Math.Max(0, Sizes[si].PerTeam - 1),
                UseNetwork = _netOpt.ButtonPressed,
            };

            GD.Print($"[Menu] 开始对局: {session.PendingRequest.MapId} / " +
                     $"{session.PendingRequest.ModeId} / {Sizes[si].PerTeam}v{Sizes[si].PerTeam}");

            GetTree().ChangeSceneToFile("res://scenes/match.tscn");
        }
    }
}