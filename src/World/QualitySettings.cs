using Godot;

namespace IronFlow.World
{
    /// <summary>
    /// 画质档位 —— 把玩家偏好翻成引擎渲染参数。
    ///
    /// <para><b>为什么需要这个模块</b>: 需求的硬指标是
    /// "普通笔记本稳定 45 FPS, 最低 30"。项目里最贵的单项渲染开销是
    /// <c>scenes/match.tscn</c> 那盏 <c>DirectionalLight3D</c>
    /// (<c>shadow_enabled=true</c>) 加上 <c>project.godot</c> 里的
    /// <c>msaa_3d=2</c>。而设置面板原本只有灵敏度/FOV/音量 ——
    /// **卡了只能眼看着掉帧**。</para>
    ///
    /// <para><b>三档都只改画面开销, 不改玩法</b>:
    /// 没有任何一档会改变命中判定、视野、移动速度或机器人行为。
    /// 这一点很重要 —— 画质开关一旦影响 gameplay 就变成"花钱买胜利",
    /// 在竞技射击里不可接受。</para>
    ///
    /// <para><b>只用 GodotSharp 真有的 API</b>。查证过程:
    /// 在 <c>tools/godot/GodotSharp/Api/Debug/GodotSharp.xml</c> 里
    /// grep 属性/方法名。<c>DirectionalLight3D.ShadowEnabled</c> (继承自 Light3D)、
    /// <c>DirectionalShadowMaxDistance</c>、<c>Viewport.Msaa3D</c> 都在;
    /// 而我最初写的 <c>RenderingServer.set_directional_shadow_quality</c> /
    /// <c>viewport_set_msaa_3d</c> 这种字符串调用**在 XML 里查不到对应的
    /// 单参重载</b> (只有带 Rid 参数的 viewport 版本), 已改用公开属性。</para>
    /// </summary>
    public static class QualitySettings
    {
        /// <summary>档位数量。</summary>
        public const int LevelCount = 3;

        /// <summary>默认档位 (中)。低配机器由玩家自己往下调。</summary>
        public const int DefaultLevel = 1;

        /// <summary>把偏好里的档位读出来并夹到合法区间。</summary>
        public static int CurrentLevel =>
            System.Math.Clamp(
                Game.PlayerPrefsStore.Instance.GetInt(Game.PrefKeys.QualityLevel, DefaultLevel),
                0, LevelCount - 1);

        /// <summary>档位的中文短名 (给 UI 显示)。</summary>
        public static string LabelOf(int level) => level switch
        {
            0 => "低",
            1 => "中",
            _ => "高",
        };

        /// <summary>档位的一句话说明 (告诉玩家这个档位省了什么)。</summary>
        public static string DescribeOf(int level) => level switch
        {
            0 => "关阴影 · 关抗锯齿 —— 最省, 画面最糙",
            1 => "阴影距离减半 · 关抗锯齿 —— 推荐普通笔记本",
            _ => "全阴影 · 2x 抗锯齿 —— 好机器",
        };

        /// <summary>
        /// 把画质档位应用到场景里的光源与视口。
        ///
        /// <para>作用范围: <paramref name="root"/> 子树内所有 <c>Light3D</c>。
        /// 用 <c>FindChildren</c> 而不是遍历 <c>Root</c> ——
        /// <c>GetTree().Root.GetChildren(true)</c> **不递归** (PROJECT_MEMORY §8.30 踩过,
        /// 暂停闸门就是这么没接上的)。</para>
        /// </summary>
        /// <param name="root">要对它子树生效的节点; null 则对整棵场景树。</param>
        /// <param name="level">0=低 1=中 2=高。</param>
        /// <returns>实际改了几个光源。0 = 场景里没找到灯, 调用方**应该打日志** ——
        /// 那种情况下玩家以为改了画质, 其实什么都没变 (§AL3 静默降级)。</returns>
        public static int Apply(Node? root, int level)
        {
            level = System.Math.Clamp(level, 0, LevelCount - 1);

            Node sceneRoot = root;
            if (sceneRoot == null && Engine.GetMainLoop() is SceneTree st) sceneRoot = st.Root;
            if (sceneRoot == null) return 0;

            int touched = 0;
            foreach (var n in sceneRoot.FindChildren("*", "Light3D", true, true))
            {
                if (n is not Light3D l) continue;
                ApplyToLight(l, level);
                touched++;
            }

            if (sceneRoot is Viewport vp) ApplyViewport(vp, level);
            return touched;
        }

        // ------------------------------------------------------------------
        //  逐档参数
        // ------------------------------------------------------------------

        private static void ApplyToLight(Light3D l, int level)
        {
            switch (level)
            {
                case 0:   // 低: 完全关阴影。单项收益最大的一项。
                    l.ShadowEnabled = false;
                    break;

                case 1:   // 中: 开阴影, 但把**阴影最大距离**减半 ——
                          // 方向光阴影的成本主要来自它要覆盖多远的场景。
                    l.ShadowEnabled = true;
                    if (l is DirectionalLight3D dl) dl.DirectionalShadowMaxDistance = 60f;
                    break;

                default:  // 高: 全距离阴影 (引擎默认)。
                    l.ShadowEnabled = true;
                    if (l is DirectionalLight3D dl2) dl2.DirectionalShadowMaxDistance = 120f;
                    break;
            }
        }

        private static void ApplyViewport(Viewport vp, int level)
        {
            // project.godot 默认 msaa_3d=2。抗锯齿在低端机上很贵,
            // 所以只有最高档才开。
            vp.Msaa3D = level >= 2
                ? Viewport.Msaa.Msaa2X
                : Viewport.Msaa.Disabled;
        }
    }
}