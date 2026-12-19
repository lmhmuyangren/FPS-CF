---
name: ironflow-agent-orchestration
description: 铁流行动 FPS 项目的智能体分工规则 —— 主智能体管分派/依赖/测试，最多 3 个子智能体并行写代码
metadata:
  node_type: memory
  type: feedback
  originSessionId: 92905410-e821-4ae0-a946-2681964fcb17
  modified: 2026-12-17T14:47:05.290Z
---

在 `C:\Users\lmh12\Desktop\studio\747`（铁流行动 / IRONFLOW PROTOCOL，Godot 4.8 C# 原创 FPS 原型）中，
用户要求固定采用以下协作模式：

- **主智能体**只负责：分派任务、**依赖安装**、**实际测试与验收**、监控子智能体状态。
  子智能体长时间无响应或中途失败时，主智能体要判断是**收回任务自己做**还是**继续等待**，
  并在收到完成报告后**核对文件是否真的落地、是否遵守契约**，然后跑真实构建/测试。
- **子智能体**只执行具体代码生成，只写自己名下的文件。
- **并发上限：最多 3 个子智能体 + 1 个主智能体**。派新的之前先确认在跑数量。
- 并发写作期间子智能体**不跑** `dotnet build` / Godot（必然编译不过），构建统一由主智能体做。

**Why:** 用户希望主智能体始终保持对全局的可见性和控制权，避免子智能体各自跑偏或静默失败后无人收拾。

**How to apply:** 每次要并行开工时，先数一下在跑的 agent 数；每次收到完成通知，先查文件再信报告；
所有构建、运行、验证命令由主智能体执行。完整规则见项目内 `docs/PROJECT_MEMORY.md`。

相关: [[ironflow-project-memory]]