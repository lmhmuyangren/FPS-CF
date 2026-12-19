---
name: ironflow-deadcode-rule
description: "铁流行动 —— 死代码要反复检查是不是\"没接入/没用上\"，不要直接删"
metadata:
  node_type: memory
  type: feedback
  originSessionId: 92905410-e821-4ae0-a946-2681964fcb17
  modified: 2026-12-18T15:21:29.061Z
---

## 死代码先当成"漏接线"，不要先当成"该删"

用户原话（2026-12-18）："死代码要反复检查是否是没有接入或者应用使用，反复检查。"

- 看到没人调用的方法 / 没人读的字段 / 没人用的配置键：
  **第一反应是"它本该被接上"**，不是"删掉算了"。
- 要**反复检查**：这个符号是不是在等某个调用方？
  历史上有过太多"实现了但没接线"的例子：
  `AddScore` 没闸门、`NoteKill` 零调用、`SelfCheckProblemCount` 没人读、
  `BackstabMult` 读了没人用、`max_health` 没灌进单位、`Allow()` 零调用……
- **判据顺序**：
  1. 有没有**同类**的活实现？（有 → 可能是被取代的旧路径，才考虑删）
  2. 有没有**本该调用它**的地方漏了接线？（→ 补接线，不是删）
  3. 确认既无人用也无人该用 → 才删，并写明理由。
- 反过来也要防：删之前不查就删，会把功能删掉（
  `melee_damage` 三个键就是**核对过 weapons.yaml 那条路在工作**之后才删的）。

相关: [[ironflow-issues-log]] [[ironflow-model-comparison]]
