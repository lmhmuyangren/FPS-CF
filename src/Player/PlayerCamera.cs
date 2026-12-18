using Godot;
using IronFlow.Combat;
using IronFlow.Game;

namespace IronFlow.Player
{
    /// <summary>
    /// 第一人称相机: 鼠标视角 + FOV/ADS + 后坐力冲拳 + 落地沉降 + 视角摆动 + 蹲下视线高度。
    ///
    /// 结构上它**不是** Camera3D 本身, 而是一个挂在身体上的 Node3D "眼睛" 挂点;
    /// 真正的 Camera3D 由 PlayerController 作为它的子节点创建 (或场景里提供)。
    /// 这样拆分的原因: 后坐力/摆动/沉降都作用在"眼睛"这一层, 而相机本身只负责投影,
    /// 二者解耦后 AI 观战相机、死亡相机都能复用同一套偏移逻辑。
    /// </summary>
    public partial class PlayerCamera : Node3D
    {
        /// <summary>
        /// 加入该组以便设置面板等模块能找到"当前玩家相机"做实时调节
        /// (GetTree().GetFirstNodeInGroup(PlayerCamera.GroupName))。
        /// </summary>
        public const string GroupName = "player_camera";

        // ---- 配置 (由 PlayerController 从 GameConfig 灌入; 这里给的是 config_global.yaml 的当前值兜底) ----
        [Export] public float FovDefault = 78f;
        [Export] public float FovAds = 58f;
        [Export] public float MouseSensitivity = 0.0022f;
        [Export] public float EyeHeightStand = 1.60f;
        [Export] public float EyeHeightCrouch = 1.02f;

        /// <summary>
        /// 反转 Y 轴 (鼠标上推 = 视角向下)。由设置面板写入, 每帧生效。
        /// </summary>
        public bool InvertYAxis { get; set; }

        /// <summary>俯仰限制 (度)。留一点余量给 90 度垂直看不了的情况, 避免画面翻转。</summary>
        [Export] public float PitchMinDeg = -89f;
        [Export] public float PitchMaxDeg = 89f;

        /// <summary>ADS 过渡时间 (秒)。武器开镜时间更短时会覆盖它。</summary>
        [Export] public float AdsTime = 0.15f;

        // ---- 运行时状态 ----
        public float YawDeg { get; private set; }
        public float PitchDeg { get; private set; }

        /// <summary>0 = 腰射, 1 = 完全开镜。</summary>
        public float Ads01 { get; private set; }

        /// <summary>当前实际 FOV (含 ADS 插值)。</summary>
        public float CurrentFov { get; private set; }

        /// <summary>当前散布角 (度), 由 WeaponInstance 每帧写入, 供 HUD 准星扩散用。</summary>
        public float CurrentSpreadDeg { get; set; }

        /// <summary>后坐力模型引用 (由 WeaponInstance 注入)。</summary>
        public RecoilModel? Recoil { get; set; }

        private Camera3D? _camera;
        private float _recoilPitch, _recoilYaw;
        private float _landingDip;
        private float _bobPhase;
        private float _bobAmount;
        private Vector3 _viewmodelRecoilPos;
        private Vector3 _viewmodelRecoilRot;
        private Node3D? _viewModel;

        /// <summary>
        /// 视图模型节点 (由 WeaponInstance 挂载), 用于施加后坐力/摆动偏移。
        ///
        /// <para><b>换手就"接管"节点</b>: 设值时把节点挂到本相机下并显示, 旧的隐藏。
        /// 原来这个属性只存引用 —— 视图模型实际挂在 WeaponInstance (顶层 Node3D) 下,
        /// 位置却是按**相机局部坐标**写的 ((0.16, −0.14, 0.05)), 结果枪模型在
        /// 世界原点附近的地面下, 第一人称画面里**从来没出现过枪** (截图 02/03 可见)。</para>
        /// </summary>
        public Node3D? ViewModel
        {
            get => _viewModel;
            set
            {
                if (_viewModel == value) return;

                // 旧视图模型隐藏 (不删: 切回该槽位时还要用, 槽位自己持有引用)
                if (_viewModel != null && GodotObject.IsInstanceValid(_viewModel))
                    _viewModel.Visible = false;

                _viewModel = value;
                if (value == null || !GodotObject.IsInstanceValid(value)) return;

                // 挂到相机下: 局部坐标 = 相机坐标 (枪口朝 −Z, 右 +X, 上 +Y),
                // 与 ViewModelFactory 的建模约定一致。
                if (value.GetParent() != this)
                {
                    Node? oldParent = value.GetParent();
                    if (IsInsideTree() && value.IsInsideTree()) value.Reparent(this, false);
                    else { oldParent?.RemoveChild(value); AddChild(value); }
                }
                value.Visible = true;
            }
        }

        /// <summary>
        /// 武器状态机给的视图模型动作偏移 (换弹下沉 / 切枪抬起 / 挥刀 / 拉栓),
        /// 相机局部坐标, 由 <c>WeaponInstance.UpdateViewModelMotion</c> 写入。
        /// <para>为什么不是武器自己写 vm.Position: 两侧同时写同一个 Position 会互相覆盖
        /// (武器侧 MoveToward 到 (0,0,0) 附近, 相机侧写腰射/开镜基准位)。</para>
        /// </summary>
        public Vector3 ViewModelExtra { get; set; }

        // ================================================================== 偏好设置接入

        /// <summary>
        /// 入组 + 从用户偏好载入灵敏度/FOV/反转Y。
        ///
        /// 时序说明: PlayerCamera 由 PlayerController._Ready 里 AddChild 创建,
        /// 而 PlayerController 在创建它**之前**已经用 GameConfig 灌过一次
        /// FovDefault / MouseSensitivity (见 PlayerController.ApplyGameConfig 之后的
        /// "把配置灌给相机" 段), 因此本方法里的偏好值天然覆盖配置默认值 ——
        /// 顺序正好是 配置默认 < 用户偏好。
        /// 偏好文件不存在/键缺失时 GetFloat/GetBool 直接回退到传入的默认值, 即
        /// GameConfig 的值, 所以"没设置过"的玩家体验与之前完全一致。
        /// </summary>
        public override void _Ready()
        {
            AddToGroup(GroupName);
            LoadFromUserPrefs();
        }

        private void LoadFromUserPrefs()
        {
            var prefs = PlayerPrefsStore.InstanceOrNull;
            if (prefs == null) return;   // 理论上进不到 (Instance 是 null-safe 的), 防御一下

            MouseSensitivity = prefs.GetFloat(PrefKeys.MouseSensitivity, MouseSensitivity);
            FovDefault = prefs.GetFloat(PrefKeys.Fov, FovDefault);
            InvertYAxis = prefs.GetBool(PrefKeys.InvertY, false);

            // ADS FOV 与腰射 FOV 保持 yaml 里的相对比例, 避免玩家调大腰射 FOV 后开镜反而更宽
            float cfgFov = GameConfig.Current?.Player.Fov ?? FovDefault;
            float cfgAdsFov = GameConfig.Current?.Player.AdsFov ?? FovAds;
            if (cfgFov > 1f && FovDefault > 1f)
            {
                FovAds = System.Math.Clamp(cfgAdsFov * (FovDefault / cfgFov), 10f, FovDefault);
            }

            if (_camera != null) _camera.Fov = CurrentFov;

            GD.Print($"[Cam] 视角偏好: 灵敏度 {MouseSensitivity:F4}, FOV {FovDefault:F0}, 反转Y {InvertYAxis}");
        }

        /// <summary>
        /// 实时应用鼠标灵敏度 (设置面板拖动滑块时调用)。
        /// 同时写入偏好存储, 保证下次进游戏仍然生效。
        /// </summary>
        public void ApplyMouseSensitivity(float sensitivity)
        {
            MouseSensitivity = System.Math.Clamp(sensitivity, 1e-5f, 1f);
            PlayerPrefsStore.Instance.SetFloat(PrefKeys.MouseSensitivity, MouseSensitivity);
            PlayerPrefsStore.Instance.Save();
        }

        /// <summary>
        /// 实时应用视野 FOV (设置面板拖动滑块时调用)。
        /// ADS FOV 按比例跟随, 与 <see cref="LoadFromUserPrefs"/> 同一策略。
        /// </summary>
        public void ApplyFov(float fov)
        {
            fov = System.Math.Clamp(fov, 30f, 150f);
            FovDefault = fov;

            float cfgFov = GameConfig.Current?.Player.Fov ?? FovDefault;
            float cfgAdsFov = GameConfig.Current?.Player.AdsFov ?? FovAds;
            if (cfgFov > 1f && FovDefault > 1f)
            {
                FovAds = System.Math.Clamp(cfgAdsFov * (FovDefault / cfgFov), 10f, FovDefault);
            }

            if (_camera != null) _camera.Fov = CurrentFov;

            PlayerPrefsStore.Instance.SetFloat(PrefKeys.Fov, FovDefault);
            PlayerPrefsStore.Instance.Save();
        }

        /// <summary>绑定相机节点 (可选; 不绑定则本节点只维护朝向数学)。</summary>
        public void AttachCamera(Camera3D cam)
        {
            _camera = cam;
            if (_camera != null) _camera.Fov = FovDefault;
        }

        /// <summary>把身体朝向同步到 intel / 外部 (由 PlayerController 每帧调用)。</summary>
        public void SetYawPitch(float yawDeg, float pitchDeg)
        {
            YawDeg = yawDeg;
            PitchDeg = System.Math.Clamp(pitchDeg, PitchMinDeg, PitchMaxDeg);
        }

        /// <summary>落地沉降: impactSpeed (m/s) 越大沉得越深。</summary>
        public void OnLanded(float impactSpeed)
        {
            // 沉降量与冲击速度线性相关, 上限防止从很高处落地把镜头顶进地板
            _landingDip = System.MathF.Min(0.22f, impactSpeed * 0.018f);
        }

        /// <summary>进入/退出开镜。adsTime 用当前武器的值。</summary>
        public void SetAds(bool ads, float adsTimeSeconds)
        {
            AdsTime = System.MathF.Max(0.01f, adsTimeSeconds);
            _adsTarget = ads ? 1f : 0f;
        }

        private float _adsTarget;

        /// <summary>
        /// 每帧更新。delta 用 _Process 时间步 (相机不在物理步里, 否则高刷会抖)。
        /// </summary>
        public void Update(float delta, float eyeHeight, float moveSpeed01, bool onFloor)
        {
            delta = System.MathF.Min(delta, 0.1f);   // 卡顿保护

            // ---- 后坐力冲拳 ----
            // 【RecoilModel 的轴约定: X = 水平偏航, Y = 垂直俯仰】 (见 NextShotOffsetDeg
            // 返回 `new Vector2(h, v)` 与类注释)。原来这里把 off.X 当俯仰、off.Y 当偏航
            // —— 两轴对调: 垂直后坐力跑去左右晃镜头, 水平后坐力去压枪口 (还带反号)。
            var r = Recoil;
            if (r != null)
            {
                var off = r.CurrentOffsetRad;
                _recoilYaw = Mathf.RadToDeg(off.X);     // 水平 → 偏航
                _recoilPitch = Mathf.RadToDeg(off.Y);   // 垂直 → 俯仰 (正值 = 枪口上抬)
            }
            else
            {
                _recoilPitch = Mathf.MoveToward(_recoilPitch, 0f, 60f * delta);
                _recoilYaw = Mathf.MoveToward(_recoilYaw, 0f, 60f * delta);
            }

            // ---- ADS FOV ----
            float adsSpeed = delta / AdsTime;
            Ads01 = Mathf.MoveToward(Ads01, _adsTarget, adsSpeed);
            CurrentFov = Mathf.Lerp(FovDefault, FovAds, Ads01);
            if (_camera != null) _camera.Fov = CurrentFov;

            // ---- 落地沉降回弹 ----
            _landingDip = Mathf.MoveToward(_landingDip, 0f, 1.4f * delta);

            // ---- 视角摆动 (走路时轻微 8 字) ----
            float targetBob = onFloor ? moveSpeed01 * (1f - Ads01 * 0.7f) : 0f;
            _bobAmount = Mathf.MoveToward(_bobAmount, targetBob, 4f * delta);
            if (_bobAmount > 0.001f)
            {
                _bobPhase += delta * (6f + moveSpeed01 * 6f);
            }
            else
            {
                _bobPhase = 0f;
            }

            float bobX = Mathf.Sin(_bobPhase) * 0.012f * _bobAmount;
            float bobY = Mathf.Abs(Mathf.Cos(_bobPhase * 2f)) * 0.010f * _bobAmount;

            // ---- 应用变换 ----
            //
            // 父节点 = UnitBody (Node3D): 位置跟随 + 只提供 Y 轴旋转 (SyncBodyYaw 写
            // body.GlobalRotation.y = yaw)。这里只写"相机相对身体"的部分:
            //
            //   · 俯仰: 正 = 抬头。原来写的是 −(PitchDeg + recoil): 鼠标上推 → 视角
            //     往下 (默认 InvertY=False 时上下颠倒), 后坐力也往地下压。
            //   · 偏航: 身体已经转了 yaw (契约 §0: 身体局部 +X = forward)。
            //     Godot 相机朝自身 −Z, 所以要再绕 Y 转 −90° 才能让 −Z 对准 +X
            //     (globally: 前方 = (−cos x·sin(yaw−90°), sin x, −cos x·cos(yaw−90°))
            //              = (cos x·cos yaw, sin x, −cos x·sin yaw) ✓ 契约 forward)。
            //     原来直接写 DegToRad(YawDeg + recoilYaw): 在旧结构 (相机顶层) 下
            //     缺 −90°, 比移动/枪口/小地图的 yaw 永远偏 90°; 现在身体已经转了 yaw,
            //     这里**不能再写 YawDeg** (会叠加成 2×yaw)。
            Rotation = new Vector3(
                Mathf.DegToRad(PitchDeg + _recoilPitch),
                Mathf.DegToRad(_recoilYaw - 90f),
                0f);

            // 局部坐标 (父节点=身体): 身体局部 +X = 前向, +Y = 上, +Z = 屏幕右方
            // (相机朝 −Z 经 −90° 偏航后, 相机的右 = 身体 +Z)。所以横摆 bobX 放在 Z 上。
            Position = new Vector3(0f, eyeHeight - _landingDip + bobY, bobX);

            UpdateViewModel(delta, bobX, bobY);
        }

        /// <summary>腰射时视图模型的基准位 (本相机局部坐标: 右 +X, 上 +Y, 前 −Z)。</summary>
        private static readonly Vector3 ViewModelHipPos = new(0.17f, -0.16f, -0.42f);

        /// <summary>开镜时收拢到屏幕正中 (照门/准星大致压在屏幕中心)。</summary>
        private static readonly Vector3 ViewModelAdsPos = new(0f, -0.05f, -0.30f);

        private void UpdateViewModel(float delta, float bobX, float bobY)
        {
            var vm = _viewModel;
            if (vm == null || !GodotObject.IsInstanceValid(vm)) return;

            // 视图模型后坐力: 向后 + 上抬, 然后弹回
            var r = Recoil;
            if (r != null)
            {
                float kick = r.CurrentOffsetDeg.Y * 0.004f;
                _viewmodelRecoilPos = _viewmodelRecoilPos.MoveToward(
                    new Vector3(0f, kick * 0.3f, kick * 0.8f), 3.0f * delta);
            }
            else
            {
                _viewmodelRecoilPos = _viewmodelRecoilPos.MoveToward(Vector3.Zero, 3.0f * delta);
            }

            // 开镜时视图模型向屏幕中心收拢。
            //
            // 【基准深度必须在相机前方 (Z 为负)】Godot 相机朝自身 −Z。
            // 原来写 z = 0.05 + ... → 枪在眼睛**后面** 5cm, 第一人称根本看不见;
            // 再加上 ViewModel 之前根本没挂到相机下 (见 ViewModel 属性说明),
            // 枪模型一直躺在世界原点附近。
            float adsPull = Ads01;
            Vector3 basePos = ViewModelHipPos.Lerp(ViewModelAdsPos, adsPull);
            vm.Position = basePos
                + new Vector3(bobX * 0.5f, bobY * 0.5f, 0f)
                + _viewmodelRecoilPos
                + ViewModelExtra;
        }

        /// <summary>
        /// 瞄准射线: 从相机位置沿"相机朝向 + 后坐力偏移"出发。
        /// 命中判定必须用这个, 不能用身体朝向 —— 否则后坐力期间打不中看到的准星位置。
        /// </summary>
        public Vector3 GetAimRay()
        {
            // Godot 相机朝自身 -Z; 相机的全局基向量已经包含俯仰 + 后坐力冲拳。
            Vector3 dir = _camera != null
                ? -_camera.GlobalTransform.Basis.Z
                : -GlobalTransform.Basis.Z;

            // 零向量保护 (相机还没进场景树时基向量可能全零)
            return dir.LengthSquared() > 1e-8f ? dir.Normalized() : new Vector3(0f, 0f, -1f);
        }

        /// <summary>瞄准射线起点 (眼睛位置)。</summary>
        public Vector3 GetAimOrigin()
        {
            if (_camera != null) return _camera.GlobalPosition;
            return GlobalPosition;
        }

        /// <summary>屏幕中心 (供 HUD 准星/命中标记用)。</summary>
        public Vector2 ScreenCenter()
        {
            var vp = GetViewport();
            if (vp == null) return new Vector2(0.5f, 0.5f);
            var r = vp.GetVisibleRect();
            return new Vector2(r.Size.X * 0.5f, r.Size.Y * 0.5f);
        }

        /// <summary>重置视角状态 (复活/换边时调用)。</summary>
        public void ResetView(float yawDeg = 0f)
        {
            YawDeg = yawDeg;
            PitchDeg = 0f;
            Ads01 = 0f;
            _adsTarget = 0f;
            _landingDip = 0f;
            _bobPhase = 0f;
            _bobAmount = 0f;
            _viewmodelRecoilPos = Vector3.Zero;
            _recoilPitch = 0f;
            _recoilYaw = 0f;
            Recoil?.Reset();
        }

        /// <summary>处理鼠标移动。由 PlayerController._UnhandledInput 转发。</summary>
        public void ApplyMouseMotion(Vector2 relative)
        {
            float pitchScale = InvertYAxis ? 1f : -1f;   // 反转 Y: 鼠标上推 = 视角向下
            YawDeg -= relative.X * Mathf.RadToDeg(MouseSensitivity);
            PitchDeg += relative.Y * Mathf.RadToDeg(MouseSensitivity) * pitchScale;

            // 归一化 yaw 到 [-180, 180), 避免长时间游玩后浮点精度下降
            if (YawDeg >= 180f) YawDeg -= 360f;
            else if (YawDeg < -180f) YawDeg += 360f;

            PitchDeg = System.Math.Clamp(PitchDeg, PitchMinDeg, PitchMaxDeg);
        }
    }
}