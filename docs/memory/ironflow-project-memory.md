---
name: ironflow-project-memory
description: 铁流行动 FPS 项目的长期记忆索引入口 —— 规则、依赖路径、网络限制、进度
metadata:
  node_type: memory
  type: project
  originSessionId: 92905410-e821-4ae0-a946-2681964fcb17
  modified: 2026-12-17T14:47:05.582Z
---

铁流行动 / IRONFLOW PROTOCOL（原创类 CF 竞技 FPS 原型，Godot 4.8 + C#）。
**接手这个项目先读 `docs/PROJECT_MEMORY.md`** —— 那里有完整的需求边界、协作规则、
依赖路径、文件所有权和进度清单。

几个不看就会踩的坑：

- **依赖全在项目内**：Godot 4.8 在 `tools/godot/`，.NET SDK 8.0.428 在 `tools/dotnet/dotnet.exe`，
  TypeScript 5.9 在 `tools/node/`。Blender 5.3 是系统已装的例外。
- **网络极差**：GitHub 全线不通；`aka.ms` / `dl.polyhaven.org` 可达但会被截断，
  大文件必须 `curl -C -` 断点续传 + 重试循环，放后台。
- **C# 编译规则**：`Nullable=enable` + `ImplicitUsings=disable` ⇒ 每个 .cs 必须显式写 using。
- **防透视铁律**：`UnitIntel.Known == IntelSource.None` 的敌人绝不上雷达/大地图。
- 贴图全部来自 Poly Haven CC0，清单在 `assets/textures/CREDITS.md`。

相关: [[ironflow-agent-orchestration]]