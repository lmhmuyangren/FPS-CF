---
name: ironflow-model-comparison
description: 铁流行动建模对比法 —— 截图后与网上参考逐项对比找不足；项目一定有不完善之处
metadata:
  node_type: memory
  type: feedback
  originSessionId: 92905410-e821-4ae0-a946-2681964fcb17
  modified: 2026-12-18T12:45:08.947Z
---

## 核心认知

> **项目一定是有不足之处的。** 不要假设"这版可以了"。
> 每轮都要主动找出问题和不足 —— 硬性要求。

## 对比法流程

1. **建模**
2. **截图** —— Blender 用 `bpy.ops.render.opengl` 或视口截图；Godot 运行中截图
3. **找参考** —— 网上同类项目的图/模型/视频；参考 Defilade 这类成熟作品的细致度；
   同类型 FPS 的运行逻辑、UI、手感
4. **逐项对比找不足**：
   - 面数与拓扑是否干净
   - UV 是否重叠、利用率是否够
   - PBR 贴图是否到位（BaseColor / Normal / Roughness / Metallic）
   - 烘焙（法线 / AO / 曲率）做了没
   - 尺度与轴向是否正确（1单位=1米，Godot -Z前 +Y上）
   - **角色差异化**（体型 / 性别 / 服装 / 剪影 30m 可辨）
   - LOD / 碰撞体 / 面数控制
5. **列问题清单** → 写进 `docs/ISSUES_LOG.md`
6. **修复 → 再截图 → 再对比**（循环）

## 截图存放

- 建模过程：`assets/reference/screenshots/build/`
- 对比图：`assets/reference/screenshots/compare/`
- **这些截图也要上传 GitHub**，便于追溯

## 两条排查手段（2026-12-18 用户明确要求加入）

1. **遇到问题先截图/截屏看** —— 不要只靠读代码猜。
   画面上看得见的东西（HUD 排版、模型、穿墙、弹道）用截图确认，
   比读 200 行代码可靠。建模与 Godot 运行中都要截。
2. **截图看不出/截不到的问题，自己想方法找出来** ——
   探针、受控实验、无头测试、量物理量（米/秒/毫秒/比值）。
   本项目已证实"编译干净 + 无 ERROR + 测试全绿"是**最弱的证据**，
   真正可靠的判据是自己动手量出来的数字。
3. **但两条都不得改动系统配置** —— 见 [[ironflow-host-safety]]。
   截屏工具、探针、临时脚本一律放项目文件夹内；不改注册表/环境变量/防火墙。

**Why:** 用户原话"项目出现的问题 第一个可以截图截屏查看 第二个自己想方法找出问题
但是不要改动系统配置"。

相关: [[ironflow-host-safety]] [[ironflow-blender-model-workflow]]
[[ironflow-model-comparison]]

## 每轮必须能回答

1. 这一轮找出了几处不足？（**必须 > 0**）
2. 修了几处？
3. 还剩哪些没修？为什么？

**如果某一轮"找不出问题"，说明对比得不够 —— 要去找更多参考再比。**

**Why:** 用户明确要求"要记住项目一定是有不足之处的"，
并指出要通过截图 + 网上对比来发现，而不是凭自己判断。

**How to apply:** 建模迭代结束时必须有对比环节和产出的问题清单；
拿不出问题清单就说明这轮做得不够。

相关: [[ironflow-blender-model-workflow]] [[ironflow-github-large-files]]