using Godot;
using IronFlow.Player;
using System;

namespace IronFlow.UI
{
    /// <summary>
    /// 对局内暂停菜单 (ESC 弹出)。
    ///
    /// <para><b>本原型是单机/离线的, 所以"暂停 = 冻结世界"在这里是可接受的。</b></para>
    /// <para>
    /// <b>联机对局里绝对不能这样</b>: 冻结世界等于让对手白打你, 而且会把回合计时
    /// 一起卡住。正确的做法是把暂停做成**只影响本地视图/输入**的覆盖层,
    /// 世界的模拟必须继续跑。本项目已经在
    /// <c>IronFlow.MapUI.TacticalMapView.ShouldFreezeWorld</c> 里立了这条规矩
    /// (它返回 <c>false</c>, 打开大地图**不**冻结世界), 暂停菜单接的是同一根线:
    /// 真要联机时, 把 <see cref="InputCapture"/> 的 <c>FreezeWorld</c> 调用摘掉即可,
    /// 菜单本身一行都不用改。
    /// </para>
    ///
    /// <para><b>为什么整个界面在代码里搭, 不带 .tscn</b></para>
    /// <para>
    /// 只有三个按钮的菜单, 用代码搭比多一个场景文件更好维护:
    /// 装配层直接 <c>AddChild(new PauseMenu())</c> 就能用, 不需要保证场景文件的 uid
    /// 在版本合并时不冲突。字体/配色沿用 <see cref="HudTokens"/> 的既有令牌,
    /// 和 HUD 视觉一致。
    /// </para>
    /// </summary>
    public partial class PauseMenu : Control
    {
        // ==================================================================
        //  配置
        // ==================================================================

        /// <summary>
        /// 主菜单场景路径。"退出到主菜单"按钮用它。
        /// </summary>
        public const string MainMenuScenePath = "res://scenes/main_menu.tscn";

        private const int FontTitle = 34;
        private const int FontBody = 16;
        private const int FontHint = 13;
        private const int ButtonHeight = 52;
        private const int PanelWidth = 360;

        // ==================================================================
        //  依赖
        // ==================================================================

        /// <summary>暂停源。由 MatchRunner 注入; 为 null 时菜单只隐藏, 不接管逻辑。</summary>
        public InputCapture? Capture { get; set; }

        // ==================================================================
        //  节点
        // ==================================================================

        private Label? _reason;
        private Button? _resumeBtn;

        private event Action<bool>? _capturedHandler;

        // ==================================================================
        //  生命周期
        // ==================================================================

        public override void _Ready()
        {
            // 铺满父节点。GrowHorizontal/GrowVertical 是**属性**,
            // Godot 4.8 的 Control 没有 Grow(...) 方法。
            SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            GrowHorizontal = Control.GrowDirection.Both;
            GrowVertical = Control.GrowDirection.Both;

            // 菜单要吃鼠标 (否则点不到按钮), 但只在可见时吃 ——
            // 隐藏时 Godot 不会把输入派发给不可见的 CanvasItem, 所以这里用 Stop 是安全的。
            MouseFilter = Control.MouseFilterEnum.Stop;

            // 默认隐藏: 只有 ESC / 失焦才弹出来
            Visible = false;

            // 排在 HUD 之上, 否则会被 HudRoot 的绘制盖住
            ZIndex = 100;

            BuildUi();

            // 订阅暂停源。用缓存的委托而不是 lambda, 才能在 _ExitTree 里精确退订。
            if (Capture != null)
            {
                _capturedHandler = OnPauseChanged;
                Capture.PauseChanged += _capturedHandler;
            }
        }

        public override void _ExitTree()
        {
            // 退订, 避免 Capture 比菜单活得久时调用到已释放的节点
            if (Capture != null && _capturedHandler != null)
            {
                Capture.PauseChanged -= _capturedHandler;
                _capturedHandler = null;
            }
            base._ExitTree();
        }

        // ==================================================================
        //  对外接口
        // ==================================================================

        /// <summary>接线暂停源。必须在 AddChild 之前调用 (依赖 _Ready 已跑则改用 SetCaptureAfterReady)。</summary>
        public void SetCapture(InputCapture? capture)
        {
            // 已经进树了才接线: 手动补一次订阅
            if (IsInsideTree())
            {
                if (Capture != null && _capturedHandler != null)
                    Capture.PauseChanged -= _capturedHandler;

                Capture = capture;
                if (Capture != null)
                {
                    _capturedHandler = OnPauseChanged;
                    Capture.PauseChanged += _capturedHandler;
                }
                return;
            }

            Capture = capture;
        }

        /// <summary>强制显示 (调试用)。</summary>
        public void ShowMenu()
        {
            Visible = true;
            _resumeBtn?.GrabFocus();
        }

        /// <summary>强制隐藏。</summary>
        public void HideMenu() => Visible = false;

        // ==================================================================
        //  暂停事件
        // ==================================================================

        private void OnPauseChanged(bool paused)
        {
            if (paused)
            {
                UpdateReasonText();
                ShowMenu();
            }
            else
            {
                Visible = false;
            }
        }

        private void UpdateReasonText()
        {
            var r = _reason;
            if (r == null || Capture == null) return;

            r.Text = Capture.PauseReason switch
            {
                PauseReason.FocusLost => "窗口失去焦点, 已自动暂停",
                PauseReason.Escape => "已暂停",
                _ => "已暂停",
            };
        }

        // ==================================================================
        //  按钮动作
        // ==================================================================

        private void OnResume()
        {
            Visible = false;

            // 恢复动作交给 InputCapture —— 它负责重抓鼠标 + 解冻 + 放开输入闸门。
            // 菜单自己不碰 Input.MouseMode, 避免两处抢着设置。
            Capture?.RequestResume();

            if (Capture != null && Capture.IsPaused)
            {
                // 没接上 Capture 或恢复失败: 至少把鼠标还回去, 别让菜单点不了
                Input.MouseMode = Input.MouseModeEnum.Visible;
            }
        }

        private void OnQuitToMenu()
        {
            GD.Print("[Pause] 退出到主菜单");

            var tree = GetTree();
            if (tree == null) return;

            // 先让 InputCapture 走完恢复流程 (它会解冻世界 + 放开输入闸门)。
            // **注意顺序**: RequestResume 内部会把鼠标重新置成 Captured,
            // 所以释放鼠标必须放在它**后面**。先 Visible 再 RequestResume
            // 会让光标被重新锁住, 主菜单直接点不动。
            var cap = Capture;
            if (cap != null && cap.IsPaused) cap.RequestResume();

            // 再释放鼠标。ChangeSceneToFile 是异步的 (下一帧才真正换场景),
            // 中间这几帧主菜单要能被点到, 所以光标必须是可见的。
            // 另外 InputCapture._ExitTree 也会兜一道 Visible。
            Input.MouseMode = Input.MouseModeEnum.Visible;

            // GameSession.InMenu 让主菜单把 autoload 状态标回"在菜单里"
            var session = IronFlow.Game.GameSession.Instance;
            if (session != null) session.InMenu = true;

            Error err = tree.ChangeSceneToFile(MainMenuScenePath);
            if (err != Error.Ok)
            {
                GD.Print($"[Pause] 切换主菜单场景失败: {err}, 路径 {MainMenuScenePath}");
            }
        }

        // ==================================================================
        //  UI 构建
        // ==================================================================

        private void BuildUi()
        {
            // ---- 半透明遮罩: 让玩家看清"世界停了" ----
            var dim = new ColorRect
            {
                Name = "Dim",
                Color = new Color(0.01f, 0.015f, 0.025f, 0.72f),
                MouseFilter = Control.MouseFilterEnum.Stop,
            };
            AddChild(dim);
            dim.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            dim.GrowHorizontal = Control.GrowDirection.Both;
            dim.GrowVertical = Control.GrowDirection.Both;

            // ---- 居中容器 ----
            var center = new CenterContainer
            {
                Name = "Center",
                MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            AddChild(center);
            center.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            center.GrowHorizontal = Control.GrowDirection.Both;
            center.GrowVertical = Control.GrowDirection.Both;

            var panel = new PanelContainer
            {
                Name = "Panel",
                MouseFilter = Control.MouseFilterEnum.Stop,
            };
            panel.CustomMinimumSize = new Vector2(PanelWidth, 0f);
            center.AddChild(panel);

            var margin = new MarginContainer { Name = "Margin" };
            margin.AddThemeConstantOverride("margin_left", 28);
            margin.AddThemeConstantOverride("margin_top", 26);
            margin.AddThemeConstantOverride("margin_right", 28);
            margin.AddThemeConstantOverride("margin_bottom", 26);
            panel.AddChild(margin);

            var box = new VBoxContainer { Name = "Box" };
            box.AddThemeConstantOverride("separation", 12);
            margin.AddChild(box);

            // ---- 标题 ----
            var title = new Label
            {
                Name = "Title",
                Text = "已暂停",
                HorizontalAlignment = Godot.HorizontalAlignment.Center,
            };
            title.AddThemeFontSizeOverride("font_size", FontTitle);
            title.AddThemeColorOverride("font_color", HudTokens.Text);
            box.AddChild(title);

            // ---- 原因提示 (失焦自动暂停时文案不同) ----
            _reason = new Label
            {
                Name = "Reason",
                Text = "",
                HorizontalAlignment = Godot.HorizontalAlignment.Center,
            };
            _reason.AddThemeFontSizeOverride("font_size", FontHint);
            _reason.AddThemeColorOverride("font_color", HudTokens.TextDim);
            box.AddChild(_reason);

            box.AddChild(new Control
            {
                Name = "Spacer",
                CustomMinimumSize = new Vector2(0f, 6f),
            });

            // ---- 继续 ----
            _resumeBtn = MakeButton("ResumeBtn", "继续  (ESC)", HudTokens.Text);
            _resumeBtn.Pressed += OnResume;
            box.AddChild(_resumeBtn);

            // ---- 设置 ----
            // 只在真的探测到设置面板时才加这个按钮。
            // 探测不到就**不加** —— 一个点了没反应的按钮比没有按钮更糟。
            // 探测方式见 FindSettingsPanel (走 CSharpScript, 不硬引用别人的文件)。
            var settings = FindSettingsPanel();
            if (settings != null)
            {
                var settingsBtn = MakeButton("SettingsBtn", "设置", HudTokens.Text);
                settingsBtn.Pressed += () => OpenSettings(settings);
                box.AddChild(settingsBtn);
            }

            // ---- 退出到主菜单 ----
            var quitBtn = MakeButton("QuitBtn", "退出到主菜单", HudTokens.KillColor);
            quitBtn.Pressed += OnQuitToMenu;
            box.AddChild(quitBtn);

            box.AddChild(new Control
            {
                Name = "Spacer2",
                CustomMinimumSize = new Vector2(0f, 4f),
            });

            var hint = new Label
            {
                Name = "Hint",
                Text = "按 ESC 继续游戏",
                HorizontalAlignment = Godot.HorizontalAlignment.Center,
            };
            hint.AddThemeFontSizeOverride("font_size", FontHint);
            hint.AddThemeColorOverride("font_color", HudTokens.TextFaint);
            box.AddChild(hint);
        }

        private Button MakeButton(string nodeName, string text, Color accent)
        {
            var b = new Button
            {
                Name = nodeName,
                Text = text,
            };
            b.CustomMinimumSize = new Vector2(0f, ButtonHeight);
            b.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            b.AddThemeFontSizeOverride("font_size", FontBody);
            b.AddThemeColorOverride("font_color", accent);
            // 让按钮能被键盘焦点选中, ESC 后玩家可以直接回车继续
            b.FocusMode = Control.FocusModeEnum.All;
            return b;
        }

        /// <summary>
        /// 探测设置面板是否存在。**存在才加"设置"按钮** ——
        /// 一个点了没反应的按钮比没有按钮更糟。
        /// <para>
        /// 用 <see cref="CSharpScript"/> 按脚本路径实例化, 而不是
        /// <c>new SettingsPanel()</c>: 那个文件归另一个智能体所有, 直接引用会在
        /// 它还在改动时把整个程序集编译带崩。反射探测的代价是"面板没了按钮就消失",
        /// 这正好也是需求要的行为。
        /// </para>
        /// </summary>
        private Control? FindSettingsPanel()
        {
            string[] scriptPaths =
            {
                "res://src/UI/SettingsPanel.cs",
            };

            foreach (var p in scriptPaths)
            {
                if (!ResourceLoader.Exists(p)) continue;

                var script = ResourceLoader.Load<CSharpScript>(p);
                if (script == null || !script.CanInstantiate()) continue;

                // 实例化只能走 CSharpScript.New(Variant[]) —— 基类 Godot.Script 没有 New(),
                // Godot.Resource 也没有 Instantiate() (那是 PackedScene 才有的)。
                // 注意它的返回类型是 **Variant** (GodotSharp.xml 的文档串写成 GodotObject,
                // 与实际签名不符)。Variant 取值必须用**显式转换运算符** `(Control)v`:
                //   - `v is Control` 不行 —— CS8121 "Control 类型的模式无法处理 Variant"
                //   - `v.As<Control>()` 不行 —— As 是 out 参数形式, 没有单参重载
                //   - `obj as Node` 不行 —— Variant 不能直接 as
                Control? c = (Control)script.New(System.Array.Empty<Variant>());
                if (c != null)
                {
                    c.Name = "SettingsPanel";
                    return c;
                }
            }

            // 退回: 如果哪天设置面板被打包成场景
            const string scenePath = "res://scenes/settings.tscn";
            if (ResourceLoader.Exists(scenePath))
            {
                var res = ResourceLoader.Load(scenePath);
                if (res is PackedScene scene)
                {
                    var inst = scene.Instantiate();
                    if (inst is Control c) return c;
                    inst?.Free();
                }
            }

            return null;
        }

        private void OpenSettings(Control settings)
        {
            // 把设置面板盖在本菜单之上
            settings.MouseFilter = Control.MouseFilterEnum.Stop;
            settings.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            settings.GrowHorizontal = Control.GrowDirection.Both;
            settings.GrowVertical = Control.GrowDirection.Both;
            AddChild(settings);

            // SettingsPanel 公开了 ShowPanel()。拿不到这个方法也不影响 ——
            // 面板已经加进树里了, 只是可能不自己展开。
            var m = settings.GetType().GetMethod("ShowPanel");
            if (m != null)
            {
                try { m.Invoke(settings, null); }
                catch (System.Exception e) { GD.Print($"[Pause] ShowPanel 调用失败: {e.Message}"); }
            }
        }
    }
}