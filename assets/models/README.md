# 模型资产规范 / Model Asset Spec

> **状态：目录已就位，模型尚未产出（全部仍是程序化灰盒）。**
> 游戏内自检会如实报告这一点：
> `[Match][自检] ... 模型→**仍是灰盒** (assets/models/ 下没有任何 .glb/.gltf/.fbx)`

---

## 1. 自动加载机制（已实现，无需改代码）

`src/World/ModelLibrary.cs` 会在运行时扫描下列目录，**找到就用，找不到就退回灰盒**：

| 类别 | 目录 | 命名 |
|---|---|---|
| 角色 | `assets/models/characters/` | `character_{id}.glb` |
| 道具 | `assets/models/props/` | `prop_{id}.glb` |
| 武器 | `assets/models/weapons/` | `weapon_{id}.glb` |

支持的扩展名：`.glb` → `.gltf` → `.fbx`（按此顺序尝试）。

**关键**：把文件丢进目录就自动生效，**C# 代码一行都不用改**。
所以现在建好目录的意义是：Blender 那边随时可以开始导出，不用等代码。

---

## 2. 角色外观 id（已定，Blender 照这张表做）

`MatchRunner.UnitVisualIds` 按 `UnitId % 5` **确定性分配**（同一个单位每局长得一样）：

| id | 文件名 | 体型要求 |
|---|---|---|
| `light` | `character_light.glb` | 轻装/侦察兵型，偏瘦，肩窄 |
| `medium` | `character_medium.glb` | 中装/突击兵型，标准身材 |
| `heavy` | `character_heavy.glb` | 重装型，宽厚，含护甲板 |
| `slim` | `character_slim.glb` | 轻捷型，女性体型倾向 |
| `stocky` | `character_stocky.glb` | 敦实型，矮壮 |

**为什么用取模而不是随机**：随机会导致每次重开对局同一个人换样子，
没法对着模型调优；确定性分配才能"改完模型立刻看到效果"。

需求明确要求"角色服装身材性别都要有明显的区别，不要千篇一律" ——
**30 米外靠剪影就能分辨**是验收标准。

---

## 3. 每个模型的交付标准

来自 `docs/PROJECT_MEMORY.md` §12，逐项都要过：

- [ ] **模型**：低模/合理面数、干净拓扑（无 N-gon 泛滥、无重叠面）
- [ ] **尺度与轴向**：1 单位 = 1 米；Godot 约定 **-Z 前、+Y 上**
      （Blender 导出时勾 Forward = `-Z`、Up = `Y`）
- [ ] **UV**：展开、无重叠、利用率合理（不留大片空白）
- [ ] **PBR 贴图**：BaseColor / Normal / Roughness / Metallic
- [ ] **烘焙**：法线 / AO / 曲率（按需）
- [ ] **角色额外**：Armature 骨骼绑定、蒙皮权重、动画（至少 idle / run / fire）
- [ ] **优化**：LOD、碰撞体、面数控制
- [ ] **导出**：命名符合上表、单位正确、`.glb` 优先
- [ ] **引擎验证**：**导入 Godot 实际看一眼**，不是导出不报错就算完

---

## 4. 面数预算（普通笔记本 45 FPS 目标）

| 类别 | 单模型面数上限 | 同屏数量 | 预算说明 |
|---|---|---|---|
| 角色 | 3000 三角 | 16 | 16v16 满员时约 48k 三角 |
| 武器（视图模型） | 2000 三角 | 1 | 只有本地玩家的那一把可见 |
| 道具 | 800 三角 | ~40 | 场景里大量重复 |

超过预算就减面或加 LOD，**不要靠"反正看不出来"蒙过去**。

---

## 5. 当前灰盒的样子（对照用）

- 角色：`BoxMesh` 0.6 × 1.7 × 0.4 的盒子 + 一个 `Node3D` 头部占位
- 视图模型：`ViewModelFactory` 用 `BoxMesh`/`CylinderMesh` 拼的枪
- 地图：`MapBuilder` 生成的灰盒几何（墙 36、地面 3、兴趣点 9）

碰撞胶囊（半径 0.36 / 高 1.75）与命中区域（`BodyHitbox` / `HeadHitbox`，layer 8）
**与视觉无关**，所以换模型不会影响物理与命中判定。

---

## 6. 验证方法

跑无头冒烟，自检第 7 条会报告模型状态：

```bash
cd C:\Users\lmh12\Desktop\studio\747
set DOTNET_ROOT=C:\Users\lmh12\Desktop\studio\747\tools\dotnet10
tools\dotnet10\dotnet.exe build IronFlow.csproj -c Debug
# 把 project.godot 的 run/main_scene 临时指向 res://tests/SmokeTest/smoke.tscn
tools\godot\Godot_v4.8-stable_mono_win64.exe --headless
# 看完改回 res://scenes/main_menu.tscn
```

看到 `模型→已加载 N 个 (角色 5 / ...)` 就说明真模型接上了。

**Blender MCP 当前不可用**（`CONNECTION_CLOSED`），所以建模需要用户在
Blender 里手工做，或等 MCP 恢复。