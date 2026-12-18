using Godot;

namespace IronFlow.Game
{
    /// <summary>
    /// 命中盒自检节点 (常驻测试用)。
    ///
    /// <para><b>它抓到的 bug</b>: <c>BodyHitbox</c> / <c>HeadHitbox</c> 两个
    /// <c>Area3D</c> 原来**没有 CollisionShape3D 子节点** ——
    /// Godot 的物理查询对"没有形状的 Area"直接跳过, 于是
    /// **任何子弹都打不中任何人, 包括本地玩家自己**。</para>
    ///
    /// <para>表现极隐蔽: 机器人确实在开火 (弹匣在消耗), 弹道也确实发出去了,
    /// 只是射线穿过去什么都不碰。团队竞技 480 秒实测**零死亡、比分 1:1** ——
    /// 当时按"命中率低"去查, 方向就错了 (ISSUES_LOG §AH)。</para>
    ///
    /// <para>为什么值得做成常驻自检: 这类缺陷**不产生任何 ERROR 日志**。
    /// 射击手感坏掉了, 而代码、装配、日志全都"正常"。
    /// 只有**正面断言"命中盒真的有形状"**才能钉住它。</para>
    /// </summary>
    public partial class HitboxProbe : Node
    {
        private int _frames;
        private bool _done;

        /// <summary>自检结果。-1 = 还没跑。</summary>
        public int HitboxesWithShape { get; private set; } = -1;
        public int HitboxesWithoutShape { get; private set; } = -1;
        public int UnitsSeen { get; private set; }

        public override void _Process(double delta)
        {
            if (_done) return;
            _frames++;
            if (_frames < 180) return;       // 等装配跑完 (0.5 秒退避重试等)
            _done = true;

            foreach (Node n in GetTree().GetNodesInGroup("units"))
            {
                UnitsSeen++;
                foreach (Node c in n.GetChildren())
                {
                    if (c is not Area3D area) continue;
                    bool hasShape = false;
                    foreach (Node cc in area.GetChildren())
                        if (cc is CollisionShape3D cs && cs.Shape != null) { hasShape = true; break; }
                    if (hasShape) HitboxesWithShape++;
                    else HitboxesWithoutShape++;
                }
            }

            if (HitboxesWithoutShape > 0)
                GD.PrintErr($"[Match][自检] 命中盒缺形状: {HitboxesWithoutShape} 个 Area3D 没有 " +
                           $"CollisionShape3D —— **子弹打不中任何人**");
            else
                GD.Print($"[Match][自检] 命中盒: {HitboxesWithShape} 个全部有形状 " +
                         $"(单位 {UnitsSeen} 个)");
        }
    }
}
