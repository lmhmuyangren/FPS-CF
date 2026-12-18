using Godot;
using IronFlow.Game;
using IronFlow.Player;
using System;

namespace IronFlow.UI
{
    /// <summary>
    /// 玩家设置面板: 鼠标灵敏度 / FOV / 反转Y / 主音量 / 音效音量。
    ///
    /// UI 全部**代码构建** (没有对应 .tscn): MainMenu 在 _Ready 里
    /// `new SettingsPanel()` 并 AddChild, 用 <see cref="Toggle"/> 切换显隐。
    /// 选择代码构建的原因: 避免手改 .tscn 的格式风险, 且面板布局与
    /// 控件引用一一对应, 便于后续加项。
    ///
    /// 数据流:
    ///   控件值 --ValueChanged/Toggled--> PlayerPrefsStore (标脏)
    ///        --> PushToLiveCamera() (对局中相机在场时立即生效)
    ///   关闭面板 / 点"关闭"按钮 --> PlayerPrefsStore.Save() 落盘。
    ///
    /// 默认值来源: GameConfig.Current (data/config_global.yaml 的
    /// player.mouse_sensitivity_default / player.fov); GameConfig 未加载时
    /// 退回与 yaml 一致的硬编码兜底值。
    /// </summary>
    public partial class SettingsPanel : Control
    {
        // ---- 滑块值域 (契约: 值域在 PrefKeys 注释里有对应说明) ----
        private const float SensMin = 0.0002f;
        private const float SensMax = 0.0100f;
        private const float SensStep = 0.0001f;
        private const float FovMin = 60f;
        private const float FovMax = 120f;
        private const float VolMin = 0f;
        private const float VolMax = 1f;
        private const float VolStep = 0.05f;

        /// <summary>音量未设置时的兜底默认值 (0..1)。</summary>
        private const float DefaultVolume = 1f;

        private HSlider _sensSlider = null!;
        private HSlider _fovSlider = null!;
        private CheckBox _invertChk = null!;
        private HSlider _masterSlider = null!;
        private HSlider _sfxSlider = null!;
        private Label _sensVal = null!;
        private Label _fovVal = null!;
        private Label _masterVal = null!;
        private Label _sfxVal = null!;

        // 画质档位 (0=低 1=中 2=高)
        private HSlider _qualitySlider = null!;
        private Label _qualityVal = null!;
        private Label _qualityHint = null!;

        /// <summary>载入/重置期间为 true, 防止控件回调把默认值又写回偏好。</summary>
        private bool _suppressEvents;

        // ---------------------------------------------------------------- 默认值

        /// <summary>灵敏度默认值: config_global.yaml 的 player.mouse_sensitivity_default。</summary>
        private static float DefaultSensitivity =>
            GameConfig.Current?.Player.MouseSensitivity ?? 0.0022f;

        /// <summary>FOV 默认值: config_global.yaml 的 player.fov。</summary>
        private static float DefaultFov =>
            GameConfig.Current?.Player.Fov ?? 78f;

        // ---------------------------------------------------------------- 生命周期

        public override void _Ready()
        {
            // 全屏锚点; MouseFilter=Pass 让空白区域的点击穿透到下层菜单
            // (这样"设置"按钮在面板打开时仍可再点一次来关闭)。
            SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            GrowHorizontal = Control.GrowDirection.Both;
            GrowVertical = Control.GrowDirection.Both;
            MouseFilter = Control.MouseFilterEnum.Pass;

            var bg = new ColorRect
            {
                Name = "Bg",
                Color = new Color(0f, 0f, 0f, 0.62f),
                MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            bg.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            AddChild(bg);

            var box = new PanelContainer
            {
                Name = "Box",
            };
            box.SetAnchorsPreset(Control.LayoutPreset.Center);
            box.GrowHorizontal = Control.GrowDirection.Both;
            box.GrowVertical = Control.GrowDirection.Both;
            box.OffsetLeft = -280f;
            box.OffsetRight = 280f;
            box.OffsetTop = -260f;
            box.OffsetBottom = 260f;
            AddChild(box);

            var margin = new MarginContainer { Name = "Margin" };
            margin.AddThemeConstantOverride("margin_left", 22);
            margin.AddThemeConstantOverride("margin_top", 18);
            margin.AddThemeConstantOverride("margin_right", 22);
            margin.AddThemeConstantOverride("margin_bottom", 18);
            box.AddChild(margin);

            var vbox = new VBoxContainer { Name = "VBox" };
            vbox.AddThemeConstantOverride("separation", 12);
            margin.AddChild(vbox);

            var title = new Label
            {
                Name = "Title",
                Text = "设置 SETTINGS",
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            title.AddThemeFontSizeOverride("font_size", 26);
            vbox.AddChild(title);

            // ---- 鼠标灵敏度 ----
            _sensSlider = new HSlider { Name = "SensSlider", MinValue = SensMin, MaxValue = SensMax, Step = SensStep };
            _sensSlider.ValueChanged += OnSensitivityChanged;
            var sensRow = AddRow(vbox, "鼠标灵敏度", _sensSlider);
            _sensVal = sensRow.Readout;

            // ---- 视野 FOV ----
            _fovSlider = new HSlider { Name = "FovSlider", MinValue = FovMin, MaxValue = FovMax, Step = 1f };
            _fovSlider.ValueChanged += OnFovChanged;
            var fovRow = AddRow(vbox, "视野 FOV", _fovSlider);
            _fovVal = fovRow.Readout;

            // ---- 反转 Y 轴 ----
            var invertRow = new HBoxContainer { Name = "InvertRow" };
            var invertLbl = new Label { Text = "反转 Y 轴", CustomMinimumSize = new Vector2(150, 0) };
            _invertChk = new CheckBox { Name = "InvertChk", Text = "鼠标上推 = 视角向下" };
            _invertChk.Toggled += OnInvertToggled;
            invertRow.AddChild(invertLbl);
            invertRow.AddChild(_invertChk);
            vbox.AddChild(invertRow);

            // ---- 主音量 / 音效音量 ----
            _masterSlider = new HSlider { Name = "MasterSlider", MinValue = VolMin, MaxValue = VolMax, Step = VolStep };
            _masterSlider.ValueChanged += OnMasterChanged;
            var masterRow = AddRow(vbox, "主音量", _masterSlider);
            _masterVal = masterRow.Readout;

            _sfxSlider = new HSlider { Name = "SfxSlider", MinValue = VolMin, MaxValue = VolMax, Step = VolStep };
            _sfxSlider.ValueChanged += OnSfxChanged;
            var sfxRow = AddRow(vbox, "音效音量", _sfxSlider);
            _sfxVal = sfxRow.Readout;

            // ---- 画质档位 ----
            //
            // 【为什么加这一项】需求写死了"普通笔记本稳定 45 FPS, 最低 30"。
            // 面板原本只有灵敏度/FOV/音量 —— 也就是说**卡了玩家没有任何办法**,
            // 只能眼看着掉帧。而阴影与抗锯齿恰好是最贵的两项。
            _qualitySlider = new HSlider
            {
                Name = "QualitySlider",
                MinValue = 0,
                MaxValue = World.QualitySettings.LevelCount - 1,
                Step = 1,
            };
            _qualitySlider.ValueChanged += OnQualityChanged;
            var qualityRow = AddRow(vbox, "画质", _qualitySlider);
            _qualityVal = qualityRow.Readout;

            var qualityHint = new Label
            {
                Name = "QualityHint",
                Text = World.QualitySettings.DescribeOf(World.QualitySettings.DefaultLevel),
            };
            qualityHint.AddThemeFontSizeOverride("font_size", 13);
            qualityHint.Modulate = new Color(1f, 1f, 1f, 0.6f);
            vbox.AddChild(qualityHint);
            _qualityHint = qualityHint;

            // ---- 按钮行: 恢复默认 / 关闭 ----
            var btnRow = new HBoxContainer { Name = "BtnRow" };
            var spacer = new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            var resetBtn = new Button { Name = "ResetBtn", Text = "恢复默认" };
            resetBtn.Pressed += OnReset;
            var closeBtn = new Button { Name = "CloseBtn", Text = "关闭" };
            closeBtn.Pressed += OnClosePressed;
            btnRow.AddChild(spacer);
            btnRow.AddChild(resetBtn);
            btnRow.AddChild(closeBtn);
            vbox.AddChild(btnRow);
        }

        // ---------------------------------------------------------------- 公开接口

        /// <summary>打开面板: 把当前偏好读进控件再显示。</summary>
        public void ShowPanel()
        {
            LoadFromPrefs();
            Visible = true;
        }

        /// <summary>关闭面板: 先落盘再隐藏。</summary>
        public void HidePanel()
        {
            PlayerPrefsStore.Instance.Save();
            Visible = false;
        }

        /// <summary>切换显隐 (主菜单"设置"按钮调用这个)。</summary>
        public void Toggle()
        {
            if (Visible) HidePanel();
            else ShowPanel();
        }

        // ---------------------------------------------------------------- 内部逻辑

        /// <summary>把存储的偏好读进控件 (不写回)。</summary>
        private void LoadFromPrefs()
        {
            var prefs = PlayerPrefsStore.Instance;
            _suppressEvents = true;

            float sens = prefs.GetFloat(PrefKeys.MouseSensitivity, DefaultSensitivity);
            float fov = prefs.GetFloat(PrefKeys.Fov, DefaultFov);
            bool invert = prefs.GetBool(PrefKeys.InvertY, false);
            float master = prefs.GetFloat(PrefKeys.MasterVolume, DefaultVolume);
            float sfx = prefs.GetFloat(PrefKeys.SfxVolume, DefaultVolume);

            SetSlider(_sensSlider, _sensVal, sens, SensMin, SensMax, v => v.ToString("F4"));
            SetSlider(_fovSlider, _fovVal, fov, FovMin, FovMax, v => v.ToString("F0") + "°");
            _invertChk.ButtonPressed = invert;
            SetSlider(_masterSlider, _masterVal, master, VolMin, VolMax, FormatVolume);
            SetSlider(_sfxSlider, _sfxVal, sfx, VolMin, VolMax, FormatVolume);

            int quality = World.QualitySettings.CurrentLevel;
            SetSlider(_qualitySlider, _qualityVal, quality, 0,
                      World.QualitySettings.LevelCount - 1,
                      v => World.QualitySettings.LabelOf((int)v));
            _qualityHint.Text = World.QualitySettings.DescribeOf(quality);

            _suppressEvents = false;
        }

        private static void SetSlider(HSlider s, Label readout, float value, float min, float max, Func<float, string> fmt)
        {
            float clamped = System.Math.Clamp(value, min, max);
            s.Value = clamped;
            readout.Text = fmt(clamped);
        }

        private static string FormatVolume(float v) =>
            (Mathf.Round(v * 100f)).ToString("F0") + "%";

        /// <summary>
        /// 把当前控件值实时推给对局中的 PlayerCamera (通过 "player_camera" 组查找)。
        /// 主菜单里没有相机时静默跳过 —— 值已经写进偏好, 进对局后由
        /// PlayerCamera._Ready 读取。
        /// </summary>
        private void PushToLiveCamera()
        {
            var cam = GetTree()?.GetFirstNodeInGroup(PlayerCamera.GroupName) as PlayerCamera;
            if (cam == null) return;

            cam.ApplyMouseSensitivity((float)_sensSlider.Value);
            cam.ApplyFov((float)_fovSlider.Value);
            cam.InvertYAxis = _invertChk.ButtonPressed;
        }

        // ---------------------------------------------------------------- 控件事件

        private void OnSensitivityChanged(double value)
        {
            float v = (float)value;
            _sensVal.Text = v.ToString("F4");
            if (_suppressEvents) return;

            PlayerPrefsStore.Instance.SetFloat(PrefKeys.MouseSensitivity, v);
            PushToLiveCamera();
        }

        private void OnFovChanged(double value)
        {
            float v = (float)value;
            _fovVal.Text = v.ToString("F0") + "°";
            if (_suppressEvents) return;

            PlayerPrefsStore.Instance.SetFloat(PrefKeys.Fov, v);
            PushToLiveCamera();
        }

        private void OnInvertToggled(bool pressed)
        {
            if (_suppressEvents) return;

            PlayerPrefsStore.Instance.SetBool(PrefKeys.InvertY, pressed);
            PushToLiveCamera();
        }

        private void OnMasterChanged(double value)
        {
            float v = (float)value;
            _masterVal.Text = FormatVolume(v);
            if (_suppressEvents) return;

            // ==================================================================
            // 音频接线说明: 本任务只负责把音量**持久化**到偏好文件。
            // 项目里已有 src/Audio/AudioBus.cs, 它在自己的 _EnterTree 里通过
            // PlayerPrefsStore 读取同一组键 (PrefKeys.MasterVolume / SfxVolume)
            // 并作用到 AudioServer 总线。也就是说: 这里写进偏好的值, 会在下一次
            // 音频系统装配时被自动应用。若将来要做"拖滑块实时变声", 接线点是
            // AudioBus 的 MasterVolume / SfxVolume 公共属性 (它们自带持久化)。
            // ==================================================================
            PlayerPrefsStore.Instance.SetFloat(PrefKeys.MasterVolume, v);
        }

        /// <summary>
        /// 画质档位变化。
        ///
        /// <para>与音量那几项不同, 这一项**要立刻生效** —— 玩家拖滑块就是想看看
        /// "调低了会不会顺一点"。只持久化的话得退出重进对局才看得到,
        /// 等于没有这个功能。</para>
        /// </summary>
        private void OnQualityChanged(double value)
        {
            int level = (int)value;
            _qualityVal.Text = World.QualitySettings.LabelOf(level);
            _qualityHint.Text = World.QualitySettings.DescribeOf(level);
            if (_suppressEvents) return;

            PlayerPrefsStore.Instance.SetInt(PrefKeys.QualityLevel, level);

            // 立刻作用到当前场景 (主菜单没有灯, 返回 0 —— 那是正常的,
            // 进对局时 MatchRunner 会再应用一次)。
            int touched = World.QualitySettings.Apply(GetTree()?.Root, level);
            GD.Print($"[Settings] 画质切到 {World.QualitySettings.LabelOf(level)} " +
                     $"(作用到 {touched} 个光源)");
        }

        private void OnSfxChanged(double value)
        {
            float v = (float)value;
            _sfxVal.Text = FormatVolume(v);
            if (_suppressEvents) return;

            // 音频接线: 同 OnMasterChanged —— 只持久化, 由 AudioBus 装配时读取生效。
            PlayerPrefsStore.Instance.SetFloat(PrefKeys.SfxVolume, v);
        }

        private void OnReset()
        {
            _suppressEvents = true;

            float sens = DefaultSensitivity;
            float fov = DefaultFov;

            SetSlider(_sensSlider, _sensVal, sens, SensMin, SensMax, v => v.ToString("F4"));
            SetSlider(_fovSlider, _fovVal, fov, FovMin, FovMax, v => v.ToString("F0") + "°");
            _invertChk.ButtonPressed = false;
            SetSlider(_masterSlider, _masterVal, DefaultVolume, VolMin, VolMax, FormatVolume);
            SetSlider(_sfxSlider, _sfxVal, DefaultVolume, VolMin, VolMax, FormatVolume);

            var prefs = PlayerPrefsStore.Instance;
            prefs.SetFloat(PrefKeys.MouseSensitivity, sens);
            prefs.SetFloat(PrefKeys.Fov, fov);
            prefs.SetBool(PrefKeys.InvertY, false);
            prefs.SetFloat(PrefKeys.MasterVolume, DefaultVolume);
            prefs.SetFloat(PrefKeys.SfxVolume, DefaultVolume);

            _suppressEvents = false;
            PushToLiveCamera();
        }

        private void OnClosePressed()
        {
            HidePanel();
        }

        // ---------------------------------------------------------------- 布局助手

        /// <summary>一行: 标签 + 控件(占满剩余宽度) + 右侧数值读数。</summary>
        private (HBoxContainer Row, Label Readout) AddRow(VBoxContainer parent, string labelText, Control editor)
        {
            var row = new HBoxContainer { Name = labelText + "Row" };

            var lbl = new Label { Text = labelText, CustomMinimumSize = new Vector2(150, 0) };
            row.AddChild(lbl);

            editor.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            row.AddChild(editor);

            var readout = new Label
            {
                CustomMinimumSize = new Vector2(86, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            row.AddChild(readout);

            parent.AddChild(row);
            return (row, readout);
        }
    }
}