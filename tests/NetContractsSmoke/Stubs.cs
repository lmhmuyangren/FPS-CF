using Godot;

namespace IronFlow.Combat
{
    /// <summary>
    /// 测试替身。
    ///
    /// 主工程的 `HitBone` 定义在 `src/Combat/UnitBody.cs`, 而那个文件依赖 Godot 场景树
    /// (CharacterBody3D / Node / DamagePipeline)。把整个 UnitBody 拉进这个测试工程会连带
    /// 拖进一串引擎依赖, 成本远高于收益。
    ///
    /// 因此这里以**完全相同的枚举值**重新声明 HitBone, 让网络协议层的自检能独立编译。
    ///
    /// **同步要求**: 修改主工程的 `IronFlow.Combat.HitBone` 时, 必须同步修改本文件。
    /// 两处枚举值不一致会导致量化/反序列化测试失去意义。
    /// </summary>
    public enum HitBone : byte
    {
        Body = 0,
        Head = 1,
        Limb = 2,
        Armor = 3,
        World = 4,
        Prop = 5,
    }
}