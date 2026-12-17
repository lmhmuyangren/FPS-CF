using Godot;
using System;

namespace IronFlow.World
{
    /// <summary>
    /// 烟雾弹体积: 生成后先膨胀到目标半径, 维持一段时间, 再淡出并自我释放。
    ///
    /// 与感知系统的契约 (见 <c>src/AI/BotPerception.cs</c>):
    /// - 节点加入场景组 <c>"smoke_volumes"</c>, 感知系统用 <c>GetNodesInGroup</c> 查询;
    /// - 暴露 <see cref="BlocksSight"/> 属性 (并实现 <c>IBotSightBlocker</c> 语义), 感知系统据此判断是否遮挡;
    /// - 感知系统用节点的 <c>GetAabb()</c> 做"线段 vs 包围盒"粗判, 因此**必须让 AABB 真实反映当前半径** ——
    ///   这就是为什么这里用缩放驱动的球体网格, 而不是固定尺寸的静态网格。
    ///
    /// 之所以是 Area3D 而不是纯 VisualInstance3D: 烟雾未来要支持"烟里开枪暴露位置""毒气扣血"等扩展,
    /// Area3D 给了现成的进出回调挂点, 现在先不用 (Monitoring 关闭, 零物理开销)。
    /// </summary>
    public partial class SmokeVolume : Area3D
    {
        /// <summary>感知系统查询用的场景组名 (与 BotPerception.SmokeGroup 一致)。</summary>
        public const string GroupName = "smoke_volumes";

        /// <summary>true = 该体积会挡住视线。烟雾恒为 true, 保留属性是为了让感知系统能统一处理多种遮挡物。</summary>
        public bool BlocksSight => true;

        /// <summary>目标半径 (米), 膨胀完成后的半径。</summary>
        public float Radius { get; private set; } = 4f;

        /// <summary>当前实际半径 (随时间从 0 膨胀到 <see cref="Radius"/>, 淡出时不再收缩)。</summary>
        public float CurrentRadius { get; private set; }

        /// <summary>是否已进入淡出阶段。</summary>
        public bool Fading { get; private set; }

        /// <summary>剩余存活时间 (秒), 仅供调试/HUD 显示。</summary>
        public float TimeLeft { get; private set; }

        private float _growTime = 1.6f;
        private float _duration = 17f;
        private float _fadeTime = 2.6f;
        private float _age;
        private bool _done;

        private MeshInstance3D? _puff;
        private StandardMaterial3D? _mat;

        // ------------------------------------------------------------------
        //  生成
        // ------------------------------------------------------------------

        /// <summary>
        /// 在指定位置生成一个烟雾体积。返回的节点已入树并加入 <c>"smoke_volumes"</c> 组。
        ///
        /// 之所以返回可空: <paramref name="parent"/> 为 null 或已失效时无法挂节点,
        /// 此时返回 null 让调用方 (投掷物) 静默降级 —— 烟雾弹至少还要有伤害, 不能因为没视觉就崩。
        /// </summary>
        /// <param name="parent">挂载点 (通常是场景根或世界根)。</param>
        /// <param name="worldPos">世界坐标中心。</param>
        /// <param name="radius">目标半径 (米)。</param>
        /// <param name="growTime">膨胀耗时 (秒)。</param>
        /// <param name="duration">满半径维持时间 (秒), 不含膨胀与淡出。</param>
        /// <param name="fadeTime">淡出耗时 (秒)。</param>
        public static SmokeVolume? Spawn(Node? parent, Vector3 worldPos,
            float radius, float growTime, float duration, float fadeTime)
        {
            if (parent == null || !GodotObject.IsInstanceValid(parent))
            {
                GD.PrintErr("[World] SmokeVolume.Spawn: parent 无效, 烟雾未生成");
                return null;
            }

            var vol = new SmokeVolume();
            try
            {
                vol.Configure(radius, growTime, duration, fadeTime);
                parent.AddChild(vol);
                vol.GlobalPosition = worldPos;
                vol.AddToGroup(GroupName);
                return vol;
            }
            catch (Exception e)
            {
                // 生成失败不能让投掷物跟着崩; 清掉半成品再返回 null。
                GD.PrintErr($"[World] SmokeVolume 生成失败: {e.Message}");
                if (GodotObject.IsInstanceValid(vol)) vol.QueueFree();
                return null;
            }
        }

        // ------------------------------------------------------------------
        //  配置
        // ------------------------------------------------------------------

        /// <summary>
        /// 设置生命参数并构建视觉。必须在 <c>AddChild</c> 之后、第一帧之前调用
        /// (由 <see cref="Spawn"/> 自动完成; 手工 new 的场景需自行调用)。
        /// </summary>
        public void Configure(float radius, float growTime, float duration, float fadeTime)
        {
            Radius = System.MathF.Max(radius, 0.5f);
            _growTime = System.MathF.Max(growTime, 0.05f);
            _duration = System.MathF.Max(duration, 0.1f);
            _fadeTime = System.MathF.Max(fadeTime, 0.05f);
            CurrentRadius = 0f;
            _age = 0f;
            _done = false;
            Fading = false;
            TimeLeft = _growTime + _duration + _fadeTime;

            Name = "SmokeVolume";

            // Area3D 只做视觉与分组查询: 关掉监控与碰撞层, 避免和角色胶囊产生意外交互。
            Monitoring = false;
            Monitorable = false;
            CollisionLayer = 0u;
            CollisionMask = 0u;
            // 烟雾不参与物理暂停以外的任何模拟; 用 Always 保证暂停时也不会突然消失。
            ProcessMode = ProcessModeEnum.Always;

            BuildVisual();
            ApplyRadiusAndAlpha();
        }

        /// <summary>
        /// 构建视觉: 一个低多边形球 + 半透明灰蓝材质。
        ///
        /// 为什么用球而不是若干 billboard 面片: billboard 需要每帧朝向相机, 在多烟雾同场的情况下
        /// 开销与排序伪影都更麻烦; 低面数球的开销恒定, 配合 alpha 混合已经足够表达"一团烟"。
        /// 灰蓝色 (而非纯灰) 是为了在灰盒地图里一眼可辨, 且不与任何现有产品的美术撞色。
        /// </summary>
        private void BuildVisual()
        {
            if (_puff != null) return;

            _mat = new StandardMaterial3D { ResourceName = "mat_smoke" };
            _mat.AlbedoColor = new Color(0.62f, 0.68f, 0.76f, 0.0f);   // alpha 由代码按阶段驱动
            _mat.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
            _mat.BlendMode = BaseMaterial3D.BlendModeEnum.Mix;
            _mat.CullMode = BaseMaterial3D.CullModeEnum.Disabled;       // 双面, 从烟内部看也有雾感
            _mat.ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded; // 烟不该被场景光打亮成实心球
            _mat.Roughness = 1f;
            _mat.Metallic = 0f;
            _mat.BillboardMode = BaseMaterial3D.BillboardModeEnum.Disabled;
            _mat.VertexColorUseAsAlbedo = false;

            _puff = new MeshInstance3D
            {
                Mesh = new SphereMesh
                {
                    Radius = 1f,          // 单位球, 实际尺寸由节点 Scale 驱动
                    Height = 2f,
                    RadialSegments = 12,
                    Rings = 8,
                },
                MaterialOverride = _mat,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                // 透明度倍率保持 0: 材质的 Transparency=Alpha 已经把它送进半透明管线,
                // 这里再设 >0 只会多一层混合并引入排序伪影。
            };
            AddChild(_puff);
        }

        // ------------------------------------------------------------------
        //  每帧推进
        // ------------------------------------------------------------------

        /// <summary>
        /// 生命周期: 膨胀 (_growTime) → 维持 (_duration) → 淡出 (_fadeTime) → 释放。
        /// 用 <c>_Process</c> 而不是 Tween: 三个阶段共享同一个计时器, 手写状态机比分段 Tween 更容易
        /// 保证"AABB 始终等于当前半径"这一条感知系统依赖的不变量。
        /// </summary>
        public override void _Process(double delta)
        {
            base._Process(delta);
            if (_done) return;

            float dt = (float)delta;
            _age += dt;
            TimeLeft = System.MathF.Max(0f, TimeLeft - dt);

            float tGrowEnd = _growTime;
            float tHoldEnd = _growTime + _duration;
            float tFadeEnd = _growTime + _duration + _fadeTime;

            if (_age < tGrowEnd)
            {
                // 膨胀: 用 smoothstep 让前段快后段慢, 看起来像气体扩散而不是匀速充气。
                float t = _age / tGrowEnd;
                CurrentRadius = Radius * SmoothStep(t);
            }
            else if (_age < tHoldEnd)
            {
                CurrentRadius = Radius;
            }
            else if (_age < tFadeEnd)
            {
                CurrentRadius = Radius;
                Fading = true;
            }
            else
            {
                Finish();
                return;
            }

            ApplyRadiusAndAlpha();
        }

        /// <summary>把当前半径与透明度写到节点上 (AABB 依赖 Scale, 所以必须每帧同步)。</summary>
        private void ApplyRadiusAndAlpha()
        {
            float r = System.MathF.Max(CurrentRadius, 0.001f);
            Scale = new Vector3(r, r, r);

            var mat = _mat;
            if (mat == null) return;

            // 透明度曲线: 膨胀期淡入到峰值, 维持期满浓度, 淡出期线性降为 0。
            float alpha;
            if (_age < _growTime)
                alpha = 0.72f * SmoothStep(_age / _growTime);
            else if (_age < _growTime + _duration)
                alpha = 0.72f;
            else
            {
                float t = System.Math.Clamp((_age - _growTime - _duration) / _fadeTime, 0f, 1f);
                alpha = 0.72f * (1f - t);
            }

            var c = mat.AlbedoColor;
            mat.AlbedoColor = new Color(c.R, c.G, c.B, alpha);
        }

        /// <summary>结束: 停止处理并释放自身。重复调用安全。</summary>
        private void Finish()
        {
            if (_done) return;
            _done = true;
            SetProcess(false);
            if (GodotObject.IsInstanceValid(this)) QueueFree();
        }

        /// <summary>平滑插值 (3t²-2t³), 用于膨胀曲线。</summary>
        private static float SmoothStep(float t)
        {
            float x = System.Math.Clamp(t, 0f, 1f);
            return x * x * (3f - 2f * x);
        }

        // ------------------------------------------------------------------
        //  清理
        // ------------------------------------------------------------------

        public override void _ExitTree()
        {
            base._ExitTree();
            SetProcess(false);
        }
    }
}