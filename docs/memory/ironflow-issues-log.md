---
name: ironflow-issues-log
description: 铁流行动 —— 每次运行项目必须先读 docs/ISSUES_LOG.md，不重复犯同样的错误
metadata:
  node_type: memory
  type: project
  originSessionId: 92905410-e821-4ae0-a946-2681964fcb17
  modified: 2026-12-17T16:46:07.104Z
---

`C:\Users\lmh12\Desktop\studio\747\docs\ISSUES_LOG.md` 是**问题记忆文件**，
**每次运行本项目时必须先读取全文**，目的是不重复犯同样的错误。

每条记录格式：**现象 → 根因 → 修复 → 预防措施 → 状态**。
状态取值：已修复 / 待修复 / 已规避 / 待观察。

关键纪律：
- **"预防措施"一栏是重点**。它必须转成可执行规则，同步进
  `docs/BUILD_CONTRACT.md` §8（编译坑）或 `docs/PROJECT_MEMORY.md`（工程约束），
  而不是只记在 ISSUES_LOG 里。
- 发现新问题 → **立刻**追加一条，按 A(编译/语言) / B(协作流程) / C(环境依赖) / D(设计实现) 分类。

当前已记录的高代价教训（详见文件）：
- B1 用脚本"猜位置补大括号"，错误数从 29 涨到 564 —— 结构坏了就**整文件重写**。
- B2 子智能体还在写文件时批量正则改写 —— 先查最近写入时间，只改自己名下的文件。
- B3 增量构建缓存让错误数忽高忽低 —— 任何错误数结论必须来自 clean build。
- B4 子智能体报"完成"但 11 个文件不存在 —— 报告不等于落地，必须逐个 `ls` 核对。
- C1 电脑蓝屏（ClawNet.sys / Bugcheck 0x7A）—— 大下载必须串行，见 [[ironflow-host-safety]]。

**Why:** 用户明确要求出问题就记下来、每次运行时读取、不再重复犯错。

**How to apply:** 每次接手项目第一件事是读这个文件；每次发现问题第二件事是写这个文件。

相关: [[ironflow-csharp-pitfalls]] [[ironflow-test-and-performance]]