using Godot;
using IronFlow.Combat;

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
        // ---- 配置 (由 PlayerController 从 GameConfig 灌入; 这里给的是 config_global.yaml 的当前值兜底) ----
        [Export] public float FovDefault = 78f;
        [Export] public float FovAds = 58f;
        [Export] public float MouseSensitivity = 0.0022f;
        [Export] public float EyeHeightStand = 1.60f;
        [Export] public float EyeHeightCrouch = 1.02f;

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

        /// <summary>视图模型节点 (由 WeaponInstance 挂载), 用于施加后坐力/摆动偏移。</summary>
        public Node3D? ViewModel
        {
            get => _viewModel;
            set => _viewModel = value;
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
            var r = Recoil;
            if (r != null)
            {
                var off = r.CurrentOffsetRad;
                _recoilPitch = off.X * Mathf.RadToDeg;
                _recoilYaw = off.Y * Mathf.RadToDeg;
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
            // 注意: 父节点 (身体) 只提供 Y 轴旋转, 这里叠加俯仰与后坐力
            Rotation = new Vector3(
                Mathf.DegToRad(-(PitchDeg + _recoilPitch)),
                Mathf.DegToRad(YawDeg + _recoilYaw),
                0f);

            Position = new Vector3(bobX, eyeHeight - _landingDip + bobY, 0f);

            UpdateViewModel(delta, bobX, bobY);
        }

        private void UpdateViewModel(float delta, float bobX, float bobY)
        {
            var vm = _viewModel;
            if (vm == null) return;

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

            // 开镜时视图模型向屏幕中心收拢
            float adsPull = Ads01;
            vm.Position = new Vector3(
                0.16f * (1f - adsPull) + bobX * 0.5f,
                -0.14f * (1f - adsPull) + bobY * 0.5f + _viewmodelRecoilPos.Y,
                0.05f + _viewmodelRecoilPos.Z * 0.4f);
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
            YawDeg -= relative.X * MouseSensitivity * Mathf.RadToDeg;
            PitchDeg -= relative.Y * MouseSensitivity * Mathf.RadToDeg;

            // 归一化 yaw 到 [-180, 180), 避免长时间游玩后浮点精度下降
            if (YawDeg >= 180f) YawDeg -= 360f;
            else if (YawDeg < -180f) YawDeg += 360f;

            PitchDeg = System.Math.Clamp(PitchDeg, PitchMinDeg, PitchMaxDeg);
        }
    }
}