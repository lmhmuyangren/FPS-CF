using Godot;

namespace IronFlow.Combat
{
    /// <summary>
    /// 程序化灰盒视图模型 (viewmodel)。全部用 BoxMesh / CylinderMesh 原语拼出来,
    /// 按武器 class 区分布局: assault_rifle / battle_rifle / sniper / smg /
    /// pistol / revolver / blade / blunt / frag / smoke。
    ///
    /// 为什么程序化: 项目要求零外部素材、零 CF  likeness, 灰盒体块既满足"能看清枪"
    /// 又不会引入任何版权风险; 同时改武器表不需要重新建模。
    /// 局部坐标系约定: 枪口朝 -Z, 枪身沿 Z 轴延伸, 上方向 +Y, 右方 +X。
    /// </summary>
    public static class ViewModelFactory
    {
        // 灰盒配色: 金属深灰 / 聚合物中灰 / 木质暖灰 / 刀刃亮灰 / 投掷物军绿
        private static readonly Color MetalDark = new(0.22f, 0.23f, 0.25f);
        private static readonly Color Polymer = new(0.32f, 0.33f, 0.35f);
        private static readonly Color Wood = new(0.42f, 0.34f, 0.26f);
        private static readonly Color Blade = new(0.62f, 0.64f, 0.66f);
        private static readonly Color Olive = new(0.30f, 0.34f, 0.24f);
        private static readonly Color Smoke = new(0.55f, 0.57f, 0.60f);

        /// <summary>
        /// 枪口在视图模型局部坐标里的位置 (与 <see cref="Build"/> 的各布局对应)。
        /// 枪口闪光挂在这里, 而不是根节点 (根节点在机匣/握把处)。
        /// </summary>
        public static Vector3 MuzzleLocal(string classId) => classId switch
        {
            "assault_rifle" => new Vector3(0f, 0.02f, -0.70f),
            "battle_rifle" => new Vector3(0f, 0.02f, -0.79f),
            "sniper" => new Vector3(0f, 0.02f, -0.96f),
            "smg" => new Vector3(0f, 0.02f, -0.50f),
            "pistol" => new Vector3(0f, 0.03f, -0.29f),
            "revolver" => new Vector3(0f, 0.04f, -0.41f),
            "frag" => new Vector3(0f, 0.06f, -0.10f),
            "smoke" => new Vector3(0f, 0.06f, -0.10f),
            _ => new Vector3(0f, 0.02f, -0.45f),
        };

        /// <summary>建一个视图模型根节点 (Node3D), 内部按 class 填充体块。</summary>
        public static Node3D Build(string classId)
        {
            var root = new Node3D { Name = "ViewModel" };

            switch (classId)
            {
                case "assault_rifle": BuildRifle(root, 0.62f, 0.055f, false); break;
                case "battle_rifle": BuildRifle(root, 0.70f, 0.060f, true); break;
                case "sniper": BuildRifle(root, 0.86f, 0.050f, true, true); break;
                case "smg": BuildRifle(root, 0.44f, 0.050f, false); break;
                case "pistol": BuildPistol(root); break;
                case "revolver": BuildRevolver(root); break;
                case "blade": BuildBlade(root); break;
                case "blunt": BuildCrowbar(root); break;
                case "frag": BuildThrowable(root, true); break;
                case "smoke": BuildThrowable(root, false); break;
                default: BuildRifle(root, 0.55f, 0.055f, false); break;
            }
            return root;
        }

        // ------------------------------------------------------------------ 枪械

        /// <param name="barrelLen">枪管长度 (决定整体比例)。</param>
        /// <param name="receiverThick">机匣厚度。</param>
        /// <param name="heavy">true = 更厚实的机匣 + 木质护木 (战斗步枪/狙击枪)。</param>
        /// <param name="scope">true = 加瞄准镜 (狙击枪)。</param>
        private static void BuildRifle(Node3D root, float barrelLen, float receiverThick, bool heavy, bool scope = false)
        {
            float thick = heavy ? receiverThick * 1.15f : receiverThick;

            // 机匣
            AddBox(root, "Receiver", new Vector3(thick, thick * 1.35f, barrelLen * 0.55f),
                   new Vector3(0f, 0f, -barrelLen * 0.18f), heavy ? Wood : Polymer);

            // 枪管
            AddCylinder(root, "Barrel", thick * 0.34f, barrelLen,
                        new Vector3(0f, thick * 0.18f, -barrelLen * 0.62f), MetalDark, true);

            // 护木
            AddBox(root, "Handguard", new Vector3(thick * 0.92f, thick * 1.05f, barrelLen * 0.42f),
                   new Vector3(0f, thick * 0.10f, -barrelLen * 0.46f), heavy ? Wood : Polymer);

            // 握把 (向后下方倾斜)
            AddBox(root, "Grip", new Vector3(thick * 0.72f, thick * 1.9f, thick * 0.85f),
                   new Vector3(0f, -thick * 1.25f, 0.02f), Polymer, new Vector3(-18f, 0f, 0f));

            // 弹匣 (自动步枪弯匣 / 狙击直匣)
            AddBox(root, "Magazine", new Vector3(thick * 0.62f, thick * 2.1f, thick * 1.05f),
                   new Vector3(0f, -thick * 1.35f, -barrelLen * 0.24f), MetalDark,
                   heavy ? Vector3.Zero : new Vector3(-8f, 0f, 0f));

            // 枪托
            AddBox(root, "Stock", new Vector3(thick * 0.68f, thick * 1.05f, barrelLen * 0.34f),
                   new Vector3(0f, -thick * 0.10f, barrelLen * 0.30f), heavy ? Wood : Polymer);

            // 准星 / 照门
            AddBox(root, "FrontSight", new Vector3(thick * 0.16f, thick * 0.55f, thick * 0.16f),
                   new Vector3(0f, thick * 0.85f, -barrelLen * 0.92f), MetalDark);
            AddBox(root, "RearSight", new Vector3(thick * 0.55f, thick * 0.34f, thick * 0.16f),
                   new Vector3(0f, thick * 0.80f, -barrelLen * 0.30f), MetalDark);

            if (scope)
            {
                AddCylinder(root, "Scope", thick * 0.42f, barrelLen * 0.34f,
                            new Vector3(0f, thick * 1.28f, -barrelLen * 0.30f), MetalDark, true);
                AddBox(root, "ScopeMount", new Vector3(thick * 0.30f, thick * 0.42f, thick * 0.9f),
                       new Vector3(0f, thick * 0.95f, -barrelLen * 0.30f), MetalDark);
            }
        }

        private static void BuildPistol(Node3D root)
        {
            const float t = 0.055f;

            AddBox(root, "Slide", new Vector3(t, t * 1.15f, 0.24f), new Vector3(0f, t * 0.55f, -0.10f), MetalDark);
            AddBox(root, "Frame", new Vector3(t * 0.95f, t * 0.85f, 0.20f), new Vector3(0f, -t * 0.10f, -0.08f), Polymer);
            AddBox(root, "Grip", new Vector3(t * 0.85f, t * 2.0f, t * 1.1f), new Vector3(0f, -t * 1.05f, 0.02f), Polymer,
                  new Vector3(-14f, 0f, 0f));
            AddBox(root, "Magazine", new Vector3(t * 0.7f, t * 1.5f, t * 0.9f), new Vector3(0f, -t * 1.35f, 0.02f), MetalDark,
                  new Vector3(-14f, 0f, 0f));
            AddCylinder(root, "Barrel", t * 0.28f, 0.06f, new Vector3(0f, t * 0.55f, -0.25f), MetalDark, true);
            AddBox(root, "FrontSight", new Vector3(t * 0.14f, t * 0.30f, t * 0.14f), new Vector3(0f, t * 1.20f, -0.20f), MetalDark);
            AddBox(root, "RearSight", new Vector3(t * 0.5f, t * 0.22f, t * 0.12f), new Vector3(0f, t * 1.16f, -0.02f), MetalDark);
        }

        private static void BuildRevolver(Node3D root)
        {
            const float t = 0.060f;

            AddCylinder(root, "Cylinder", t * 0.95f, t * 1.5f, new Vector3(0f, t * 0.45f, -0.10f), MetalDark, true);
            AddBox(root, "Frame", new Vector3(t * 1.05f, t * 1.0f, 0.16f), new Vector3(0f, t * 0.40f, 0.02f), MetalDark);
            AddCylinder(root, "Barrel", t * 0.30f, 0.28f, new Vector3(0f, t * 0.62f, -0.26f), MetalDark, true);
            AddBox(root, "Grip", new Vector3(t * 0.9f, t * 2.1f, t * 1.15f), new Vector3(0f, -t * 0.95f, 0.10f), Wood,
                  new Vector3(-22f, 0f, 0f));
            AddBox(root, "FrontSight", new Vector3(t * 0.14f, t * 0.34f, t * 0.14f), new Vector3(0f, t * 0.95f, -0.38f), MetalDark);
            AddBox(root, "Hammer", new Vector3(t * 0.3f, t * 0.5f, t * 0.3f), new Vector3(0f, t * 0.95f, 0.10f), MetalDark);
        }

        // ------------------------------------------------------------------ 近战

        private static void BuildBlade(Node3D root)
        {
            const float t = 0.05f;

            // 刀柄
            AddCylinder(root, "Handle", t * 0.55f, 0.16f, new Vector3(0f, -t * 0.6f, 0.05f), Polymer, true);
            // 护手
            AddBox(root, "Guard", new Vector3(t * 3.2f, t * 0.5f, t * 0.9f), new Vector3(0f, -t * 0.15f, -0.04f), MetalDark);
            // 刀身 (细长, 略向前倾)
            AddBox(root, "Blade", new Vector3(t * 0.55f, t * 1.5f, 0.42f), new Vector3(0f, t * 0.35f, -0.28f), Blade,
                  new Vector3(6f, 0f, 0f));
            // 刀尖
            AddBox(root, "Tip", new Vector3(t * 0.4f, t * 0.9f, t * 0.9f), new Vector3(0f, t * 0.55f, -0.52f), Blade,
                  new Vector3(38f, 0f, 0f));
        }

        private static void BuildCrowbar(Node3D root)
        {
            const float t = 0.045f;

            // 主杆
            AddBox(root, "Shaft", new Vector3(t * 0.9f, t * 0.9f, 0.56f), new Vector3(0f, 0f, -0.18f), MetalDark);
            // 弯钩端
            AddBox(root, "Hook", new Vector3(t * 0.9f, t * 2.2f, t * 1.1f), new Vector3(0f, t * 0.9f, -0.50f), MetalDark,
                  new Vector3(30f, 0f, 0f));
            // 握把缠带
            AddBox(root, "GripTape", new Vector3(t * 1.2f, t * 1.2f, 0.16f), new Vector3(0f, 0f, 0.10f), Polymer);
            // 配重端
            AddBox(root, "EndCap", new Vector3(t * 1.3f, t * 1.3f, t * 0.8f), new Vector3(0f, 0f, 0.20f), MetalDark);
        }

        // ------------------------------------------------------------------ 投掷物

        private static void BuildThrowable(Node3D root, bool frag)
        {
            const float r = 0.055f;

            // 弹体
            AddCylinder(root, "Body", r, r * 2.6f, new Vector3(0f, -r * 0.4f, -0.10f), frag ? Olive : Smoke, true);
            // 顶部引信
            AddCylinder(root, "Fuse", r * 0.35f, r * 0.9f, new Vector3(0f, r * 1.15f, -0.10f), MetalDark, true);
            // 握片
            AddBox(root, "Lever", new Vector3(r * 0.35f, r * 0.35f, r * 2.2f), new Vector3(r * 0.85f, r * 1.0f, -0.10f), MetalDark);

            if (!frag)
            {
                // 烟雾弹用色带区分
                AddCylinder(root, "Band", r * 1.06f, r * 0.5f, new Vector3(0f, -r * 0.4f, -0.10f), new Color(0.85f, 0.85f, 0.88f), true);
            }
        }

        // ------------------------------------------------------------------ 原语

        private static void AddBox(Node3D parent, string name, Vector3 size, Vector3 pos, Color color, Vector3 rotDeg = default)
        {
            var mi = new MeshInstance3D { Name = name, Mesh = new BoxMesh { Size = size } };
            mi.MaterialOverride = Mat(color);
            mi.Position = pos;
            if (rotDeg != Vector3.Zero) mi.RotationDegrees = rotDeg;
            mi.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
            parent.AddChild(mi);
        }

        private static void AddCylinder(Node3D parent, string name, float radius, float height, Vector3 pos, Color color, bool alongZ)
        {
            var mesh = new CylinderMesh { TopRadius = radius, BottomRadius = radius, Height = height, RadialSegments = 10 };
            var mi = new MeshInstance3D { Name = name, Mesh = mesh };
            mi.MaterialOverride = Mat(color);
            mi.Position = pos;
            // CylinderMesh 默认沿 Y 轴; 枪管类要沿 Z 轴
            if (alongZ) mi.RotationDegrees = new Vector3(90f, 0f, 0f);
            mi.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
            parent.AddChild(mi);
        }

        /// <summary>
        /// 建材质。每个体块单独一份 StandardMaterial3D —— 数量很少 (每把枪 6~10 个),
        /// 换来的是"改色不用改代码", 且避免共享材质被某个体块的透明度设置污染。
        /// </summary>
        private static Material Mat(Color c)
            => new StandardMaterial3D
            {
                AlbedoColor = c,
                Roughness = 0.75f,
                Metallic = 0.15f,
            };
    }
}