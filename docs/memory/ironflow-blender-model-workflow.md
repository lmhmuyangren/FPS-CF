---
name: ironflow-blender-model-workflow
description: 铁流行动模型工作流 —— Blender 必须常开、多模型、逐项交付标准（UV/PBR/烘焙/绑定/LOD/导出）
metadata:
  type: project
---

用户对 3D 模型工作的明确要求（studio/747 铁流行动项目）：

## Blender 必须保持开启
**模型要一直在 Blender 里显示，不关闭**，方便用户随时查看。不要跑完脚本就退出 Blender。
用系统已装的 Blender 5.3（`D:\Program Files\Blender Foundation\Blender 5.3`）。

## 模型不止一个
场景里要有**多个**模型。参考 **Defilade**（Steam appId 5592220）的完整细致程度。
**之前建模的产物也要导入 Blender**，累积在同一场景/文件里，不要覆盖丢弃。

## 每个模型的逐项交付标准
- **模型**：低模/合理面数、干净拓扑、正确尺度（1单位=1米）与轴向（Godot: -Z 前, +Y 上）
- **UV**：展开、无重叠、合理排布
- **材质贴图**：PBR（BaseColor / Normal / Roughness / Metallic）
- **烘焙**：法线 / AO / 曲率，按需
- **角色额外**：骨骼绑定、蒙皮权重、动画
- **优化**：LOD、碰撞体、面数控制
- **导出**：命名规范、单位、FBX/GLB
- **引擎测试**：导入 Godot 实际验证

核心 = **模型 + UV + 贴图材质 + 必要绑定动画 + 优化 + 正确导出**。

## 落地位置
- `.blend` 源文件: `assets/blender/`
- 导出产物: `assets/models/<类别>/`（.glb 给 Godot）
- 贴图: `assets/textures/`（已有 CC0 PBR 可复用）
- 脚本: `scripts/blender_*.py`，可重跑

**Why:** 用户要能随时打开 Blender 看到成果，并且模型质量要达到商用参考项目的细致度，
不能只有灰盒占位。

**How to apply:** 每完成一个模型就导入 Blender 场景并保留窗口；导出 .glb 后必须回 Godot
验证；桌面那两个 `.url` 只是 Steam 启动器快捷方式，不是可取的素材源，不要当成参考项目去下载。

相关: [[ironflow-project-memory]] [[ironflow-host-safety]]
