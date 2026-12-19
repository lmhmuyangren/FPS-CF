---
name: ironflow-github-large-files
description: 铁流行动大文件上云 —— >100MB 也能推送（只是网页看不了），本地存不下就传 GitHub 再删
metadata:
  node_type: memory
  type: project
  originSessionId: 92905410-e821-4ae0-a946-2681964fcb17
  modified: 2026-12-17T18:03:33.488Z
---

## 认知纠正：GitHub 不是"存不了超过 100MB"

| 限制 | 实际行为 |
|---|---|
| 单文件 > 100MB | **可以推送**，网页端**无法查看/预览** |
| 单文件 > 50MB | 推送时警告，但仍成功 |
| 单仓 > 1GB | 警告，建议清理 |
| Git LFS | 单文件可达 2GB（免费 1GB/月带宽） |

**大参考视频/大图/模型即使 >100MB 也能上传** —— 网页看不了，
但完全不妨碍"存下来 + 以后 pull 下来用"这个目的。

## 执行规则

**本地存不下 / 不想占本地磁盘的文件，一律上传 GitHub。**

- 大体积参考素材（视频/图片/模型）→ 放 `assets/reference/`，**照常提交推送**
- >100MB 也推；只有单文件 >1GB 或仓库总量过大才考虑 Git LFS
- 仍记录在 `assets/EXTERNAL_ASSETS.md`（来源 URL / 许可 / 大小 / 用途）

## 与磁盘上限的配合

50GB 上限（`docs/PROJECT_MEMORY.md` §11.1）针对**本地磁盘**。
上传 GitHub 后**可以从本地删除**，需要时 `git pull` 拉回。
这是"本地存储 + 云端归档"的正常配合。

**Why:** 本机对境外源极不友好（GitHub 时通时断、大文件反复截断），
重下成本极高；云端归档后再删本地，既省磁盘又保安全。

**How to apply:** 不要因为"文件大"就放弃上传或不敢删本地；
推送后按四步校验（见 [[ironflow-github-workflow]]）。

相关: [[ironflow-host-safety]] [[ironflow-model-comparison]]