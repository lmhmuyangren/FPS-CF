---
name: ironflow-github-workflow
description: 铁流行动 GitHub 上传规则 —— 只用 git 协议、每 2 小时推一次、大素材可上传、推送后四步校验
metadata:
  node_type: memory
  type: project
  originSessionId: 92905410-e821-4ae0-a946-2681964fcb17
  modified: 2026-12-17T17:58:27.427Z
---

## 上传方式（硬约束）

- **只用 git 协议** `git push`，**不用** GitHub REST API 逐文件上传。
- **每 2 小时**有代码修改就推一次，不攒着。
- **每个大阶段结束**（里程碑/模块完成）立即推一次。

## 大体积参考素材：可以上传

从网上下载的较大的**图片/视频/网页素材**（作参考用的）**现在可以上传到 GitHub**，
以后需要时直接 `git pull` 拉下来，不用重下（本机对境外源极不友好，重下成本高）。

- 放 `assets/reference/`，与项目产物分开
- 仍守 50GB 磁盘上限；接近上限先删并在 `assets/EXTERNAL_ASSETS.md` 登记外链
- GitHub 单文件上限 100MB，单仓建议 < 1GB；视频先压小

## 推送后必须四步校验（不许只看回显）

1. `git ls-remote --heads origin` 远端 HEAD == 本地 HEAD
2. GitHub API `GET /contents/` 根目录条目齐全
3. `git ls-tree -r --name-only origin/main` 文件数 == 本地
4. 两侧文件列表 `diff` 零差异

## 网络与协议（已踩过的坑）

- **必须走系统代理** `127.0.0.1:10808`：
  `git -c http.proxy=http://127.0.0.1:10808 -c https.proxy=http://127.0.0.1:10808 push ...`
- **绝不修改系统代理设置**，只在单条 git 命令临时指定。
- 仓库 `FPS-CF` 是 **SHA-256** 对象格式，本地必须
  `git init --object-format=sha256`，否则报 `mismatched algorithms`。
- 凭证用**系统级凭证管理器**；Git 天然按 host+username 隔离多账号，
  不需要额外的隔离目录（我此前自建 `.git/ironflow-cred/` 是自己制造的问题）。

**Why:** 用户要求代码持续上云且不丢失；本机网络差，素材重下代价高。

**How to apply:** 每 2 小时或每个大阶段推一次；推送后跑四步校验；
遇到算法不匹配**改本地不要让用户重建远端**。

相关: [[ironflow-subagent-discipline]] [[ironflow-host-safety]]