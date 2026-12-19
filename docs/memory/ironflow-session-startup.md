---
name: ironflow-session-startup
description: 铁流行动每次会话必须先读的三个文件 —— 避免重复踩已知坑
metadata:
  node_type: memory
  type: feedback
  originSessionId: 92905410-e821-4ae0-a946-2681964fcb17
  modified: 2026-12-18T14:49:29.049Z
---

**接手 `C:\Users\lmh12\Desktop\studio\747` 时，第一件事是按顺序读完这些文件：**

1. `docs/ISSUES_LOG.md` — **全文**。已记录的坑不许再踩
2. `docs/PROJECT_MEMORY.md` — 全文。需求边界、约束、进度、协作规则
3. `docs/BUILD_CONTRACT.md` — 特别是 §6 已知 C# 坑、§7 验收纪律、§8 反复踩的坑
4. `docs/DESIGN.md` — 整体架构
5. 自动记忆 `MEMORY.md` 索引里的全部条目

## 用户明确要求：读 `docs/` 里的全部记忆文件（2026-12-18）

用户原话："要将下面要求添加到项目文件夹的记忆文件中去：
读取 `C:\Users\lmh12\Desktop\studio\747\docs` 文件夹里面的记忆文件。"

**即：`docs/` 目录本身就是项目的记忆库，不是"顺便看看的文档"。**
每次开工要 `ls docs/*.md` 全看一遍清单（当前 31 个文件），
尤其是这几类：

- `audit_*.md`（约 20 个）—— 各专项审计报告。**每一轮新发现的问题都会多一个**，
  里面常有"上一份报告漏了某项"的更正，不读就会重复上一轮的错判。
- `fix_*.md` —— 具体缺陷的修复记录，含改前/改后的实测数字。
- 三大件：`ISSUES_LOG.md` / `PROJECT_MEMORY.md` / `BUILD_CONTRACT.md`。

**为什么这条值得单独记**：`docs/` 里的结论**会被后续实测推翻**。
本轮就有两次：§BV 的"爆头链路已修"要靠按距离分箱才证明得了；
`audit_config_keys.md` 说 `max_health` 会让血条卡在 67%，
而实测根本不是那样（HUD 分母每帧被覆盖）。
所以**引用旧报告之前先确认它有没有被更新过**。

**How to apply:** 每轮开场 `ls docs/`，把清单过一遍再决定这轮做什么；
派给子智能体的任务书里要写明"先读哪几份 docs"。

**Why:** 本项目已因"没读问题记录"重复踩过多次同样的坑，每次代价几十分钟到几小时：
- 批量正则改坏正在被写的文件（错误数 29→564）
- 自己假设仓库名（猜 `ironflow-protocol`，实际是 `FPS-CF`）
- 猜 SHA 算法，还让用户去重建仓库（其实该改本地）
- 编造 Token（拿不到真值时凭空补全）

**How to apply:** 会话开始先读，不要等出问题再回头查。读完再动手。

相关: [[ironflow-issues-log]] [[ironflow-csharp-pitfalls]]