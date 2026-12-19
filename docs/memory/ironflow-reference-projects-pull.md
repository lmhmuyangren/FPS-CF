---
name: ironflow-reference-projects-pull
description: 提到参考其他项目时，自动把参考项目最新版源码拉到项目文件夹并读代码、学其优点用于本项目
metadata:
  type: feedback
---

# 参考项目 = 自动拉最新源码进项目文件夹再读

**用户原话（2026-12-19）**：
> 只要提到参考其他的项目的时候就要自动将参考项目的最新版本的源代码拉取到项目文件夹中，
> 并读取相应的代码，学习其优秀的地方用于本项目。

## 触发条件

任何时刻（对话、记忆、文档、对比、排障）**提到/想到"参考某某项目"**（成熟 FPS、开源 Godot 项目、
Defilade 之类同类作品、某开源库、CS/Valve 衍生资料等）—— 立即执行下面流程，不要只凭印象"我记得它大概怎么做的"。

## 必须执行的流程

1. **拉取最新版源码到项目文件夹内**（只放项目文件夹，不放系统其他位置）：
   - 位置建议：`references/<项目名>/`（第三方源码，加 `.gitignore`，不要提交/推到本项目 GitHub）。
   - 走代理、不改系统设置：
     `git -c http.proxy=http://127.0.0.1:10808 -c https.proxy=http://127.0.0.1:10808 clone --depth 1 <url> references/<名>`
   - 已有目录更新到最新：`git -c http.proxy=... -c https.proxy=... pull --ff-only`（必要时 `fetch --depth 1 origin` 后 `reset --hard origin/HEAD`）。
   - 大仓库/大文件**串行**下载、别塞爆磁盘（项目文件夹 ≤ 50GB，见 [[ironflow-github-large-files]]）。
2. **读相应代码**：用 Read/Grep 打开目标模块（不是只看 README 摘要）。
3. **提炼优秀之处**：把值得学的做法（架构、参数、算法、手感、HUD、AI、性能技巧）写成要点。
4. **落到本项目**：改本项目对应代码/配置；在 `docs/ISSUES_LOG.md` 记下来源（项目名 + commit/版本 + 文件路径）。
   学思路与设计，注意许可证，不整段照抄不兼容许可的代码。
5. 若当时没法联网拉取：如实说明"未能拉取"，下一次能联网时补上，不要假装读过。

**Why:** 用户要求参考项目时"自动拉、读、学"三步到位；只凭记忆/二手描述会让"参考对比"
流于表面，也容易写过时或记错的做法。

**How to apply:** 见上面 5 步。与"截图→对比参考→找不足"的对比法（[[ironflow-model-comparison]]）配套：
对比前先把参考源码拉到 `references/` 并读过再下结论。相关: [[ironflow-github-workflow]]
[[ironflow-host-safety]] [[ironflow-project-memory]]
