# 修复：BotNavigator.VerifyWithPhysics 物理复核失效 + 日志谎报 + 射线高度写死

- 日期：2026-12-18
- 改动文件：**仅** `src/AI/BotNavigator.cs`（其余文件未动）
- 备份：/tmp/BotNavigator.orig.cs（修前原版）；未使用 `git checkout` / `git stash`

---

## 1. 缺陷确认（读代码 + 运行时探针，均属实）

审计描述与修前代码逐条对应（修前行号，基于备份 `/tmp/BotNavigator.orig.cs`）：

| 审计要点 | 修前代码 | 结论 |
|---|---|---|
| `AttachSharedGraph` 深拷贝模板邻接表，并记 `_graphTemplate = template` | `BotNavigator.cs:218-242` | 属实 |
| `var target = _graphTemplate ?? this;` → 机器人实例的 target 是共享模板 | `:386` | 属实 |
| 剔除循环改的是 **`target._adjacency`**（模板），`this._adjacency` 纹丝未动 | `:392-421`（`:394`, `:416-418`） | 属实 |
| `SyncVerifiedToTemplate(target)` 把 **`this._adjacency`（未剔除的原版）** 清空覆盖写回 `target`，并置 `target._physicsVerified = true` | `:425`, `:446-459` | 属实 |
| `before` / `after` 都在 `this` 上量 → 差值恒为 0 → 日志谎报 `未剔边 (栅格与几何一致)` | `:387`, `:427-428`, `:432-436` | 属实 |
| Bot #2..#9 看到模板 `_physicsVerified == true` 直接跳过 | `:335-339` | 属实 |
| 射线高度写死世界 `y = 1.0f`（不是 `GroundHeightAt(node) + 1.0f`） | `:390`, `:398-399` | 属实 |

探针实测（修前，`railyard_cut`，9 机器人）：第 1 个机器人复核后
`this` 度数与模板度数都仍是 30，而独立射线算出应剔 12 个有向边（6 条无向边），
日志却打 `未剔边 (栅格与几何一致, 度数 30)`。**物理复核 100% 失效 + 谎报成立。**

---

## 2. 修复内容（`src/AI/BotNavigator.cs`）

1. **在 `this._adjacency` 上剔除，而不是在共享模板上**
   - 循环、反向边删除全部改回 `_adjacency[...]` / `_nodeWorld[...]`（修后 `:410-439`）。
   - `before = TotalDegree(this)` → 剔除 → `after = TotalDegree(this)` → `culled = before - after`
     现在量的是真正被剔掉的数量（`:403`, `:445-446`）。
   - `SyncVerifiedToTemplate(target)` 放在剔除之后（`:443`），此时 `this._adjacency`
     已是剔好的版本，整体拷回模板并置 `target._physicsVerified = true`，
     后续 attach 模板的机器人都拿到剔过的图；去重逻辑不变（每张地图一条日志）。
   - 日志如实输出：`物理射线剔掉 {culled} 条栅格边 ... 度数 {before} → {after}`（`:450-454`）。
2. **射线高度改为相对地面**
   - `Vector3 a/b = ToWorld(nodeWorld, GroundHeightAt(nodeWorld) + VerifyRayClearance)`（`:420-421`）。
   - 新增 `private const float VerifyRayClearance = 0.9f`（`:71`）。
     用 0.9 而非 1.0：1.0m 高的路障 / 护栏（`cover_barrier` top=1.0、盐厂上层护栏
     `g_up_*_inner` bottom=3.2 top=4.2）顶面正好在 1.0 处，贴顶射线会浮点擦边；
     压低 0.1m 让这些矮掩体稳定命中。地面本身仍不会被挡（余量 0.9m）。
3. 顺带把每射线重复构造的 `exclude`（自身 Rid）提到循环外（`:405-408`）。
4. 更正 `VerifyWithPhysics` 的过时 XML 注释（原写"门闩读的是实例"，与实际去重逻辑不符）。

---

## 3. 差别证据（临时探针，验完已删）

探针临时插在 `VerifyWithPhysics` 内（**只改 BotNavigator.cs 临时日志，验完已删，最终文件里
无任何 Probe/TEMP 残留**）。它做两件事：

- **独立预期剔除数**：不改动任何状态，直接对 `this._adjacency` 的每条有向边重新打射线：
  - `expectedGroundCullDirs`：端点 `GroundHeightAt(node) + 0.9f`；
  - `legacyY1HitDirs`：旧写法固定世界 `y = 1.0f`。
- **判据**（能失败）：复核结束后要求
  `TotalDegree(this) == before - expectedGroundCullDirs` 且
  `TotalDegree(模板) == 同一期望值`；否则打印 `MISMATCH_BUG` 到 stderr。

### 3.1 修前 vs 修后（最终构建，探针数据来自同代码 + 探针）

| 地图 | 阶段 | this 度数 | 模板度数 | 预期剔除(有向) | 日志 |
|---|---|---|---|---|---|
| railyard_cut | 修前 | 30 → **30** | 30 → **30** | 12 | `未剔边 (栅格与几何一致, 度数 30)`（谎报） |
| railyard_cut | 修后 | 30 → **18** | 30 → **18** | 12 | `物理射线剔掉 12 条栅格边 ... 度数 30 → 18` |
| saltworks_arcade | 修前 | 36 → **36** | 36 → **36** | 10 | `未剔边 (栅格与几何一致, 度数 36)`（谎报） |
| saltworks_arcade | 修后 | 36 → **26** | 36 → **26** | 10 | `物理射线剔掉 10 条栅格边 ... 度数 36 → 26` |

修后探针判定两图均为 `thisOk=True tplOk=True verdict=SYNC_OK`。

### 3.2 剔边明细（修后地面相对高度射线）

- **railyard_cut**（6 条无向边 / 12 有向）：全部是直线穿过 1.1m 高 `cover_crate`
  （顶视栅格 `BuildSolidGrid` 跳过 height<1.2 的矮掩体，物理射线才抓得到——这正是复核的用途）：
  `n_s_a–n_a_in`(c_a_crate_2/3)、`n_s_b–n_b_in`(c_b_crate_2)、`n_a_in–n_guard_a1`(c_a_crate_3)、
  `n_a_in–n_guard_a2`(c_a_crate_3)、`n_guard_a1–n_guard_a2`(c_a_crate_2)、`n_guard_b1–n_guard_b2`(c_b_crate_2)。
- **saltworks_arcade**（5 条无向边 / 10 有向）：`n_w_out–n_guard_a2`、`n_w_s–n_guard_a2`（下层），
  `n_b_in–n_b_silo`、`n_b_silo–n_up_ne`、`n_b_silo–n_guard_b2`（上层，均横穿 1.0m 高的上层护栏
  `g_up_n_inner`/护栏边界——真实碰撞阻挡，不是楼板误判）。

### 3.3 写死 y=1.0 的危害（同一次探针的 `legacyY1HitDirs`）

| 地图 | 地面相对射线命中(有向) | 旧 y=1.0 命中(有向) | 旧写法额外/误命中 |
|---|---|---|---|
| railyard_cut | 12 | 14 | `n_choke_a–n_mid_w`：n_mid_w 在坡道高端 gh=0.58，y=1.0 射线从坡道楔形体内部穿过 → 合法高台/坡道边被误删 |
| saltworks_arcade | 10 | 17（**奇数**，方向不对称） | 7 条上层边被误判：`n_b_in–n_guard_b1/b2`、`n_up_ne–n_guard_b1/b2`、`n_up_s–n_guard_a1`、`n_guard_b1–n_guard_b2`（全部 gh=3.2，射线 y=1.0 掉在上层楼板下方打到下层墙）；且有一对边仅单向命中，说明贴边/穿体处于浮点退化区 |

结论：旧高度在 `railyard_cut` 会误删 1 条坡道边，在 `saltworks_arcade` 会误删 6 条以上合法上层边；
修后两图命中数均为合法的 12 / 10 个有向边。

---

## 4. 负控（把 bug 放回去，判据能报）

在修好的代码上仅把循环对象改回 `target`（`target._adjacency` / `target._nodeWorld` / `target._adjacency[j]`，
其余不变），重新 build 成功（`BUILD_EXIT=0`）后跑 `smoke.tscn`：

```
[NavProbe] BEFORE thisDeg=30 (edges=15) tplDeg=30 expectedGroundCullDirs=12 legacyY1HitDirs=14
[NavProbe] AFTER thisDeg=30 (expect 18) tplDeg=30 thisOk=False tplOk=False verdict=MISMATCH_BUG
[NavProbe] 判据失败(MISMATCH_BUG): 物理复核未把剔边结果落到实例/模板 (before=30, expectedCullDirs=12, thisAfter=30, tplAfter=30)
[Nav][复核] 物理射线复核完成, 未剔边 (栅格与几何一致, 度数 30)
[Smoke] 冒烟全部通过          ← SMOKE_EXIT=0
```

- 判据明确报 `MISMATCH_BUG`（stderr）。
- 同时注意 **smoke 本身仍 exit 0** —— 说明只靠现有游戏测试抓不到这个缺陷，
  必须靠"独立量出应剔多少条 + 对比复核后度数"这类能失败的判据（§8.33）。
- 负控后已从 `/tmp/BotNavigator.fixed_withprobe.cs` 恢复修好版本并剥离探针。

---

## 5. 最终构建与验收（全部显式取退出码）

环境：`export DOTNET_ROOT=.../tools/dotnet10`，
`TMP=TEMP=.../.build/tmp`，`./tools/dotnet10/dotnet.exe build -c Debug --nologo -v q`。

| 步骤 | 退出码 | 关键输出 |
|---|---|---|
| `dotnet build`（最终代码，无探针） | **0**（0 errors / 18 warnings，均非 BotNavigator） | 已成功生成 |
| `Godot --headless --path . --scene tests/SmokeTest/smoke.tscn` | **0** | `[Nav][复核] 物理射线剔掉 12 条栅格边 ... 度数 30 → 18`；`[Smoke] 冒烟全部通过` |
| `Godot --headless --path . --scene tests/SmokeTest/tdmwin.tscn` | **0** | 同一条复核日志（9 机器人只打 1 次，去重正常）；`对局正常收尾`；`团队竞技完整对局验收通过` |
| （附加）`map2.tscn`（盐厂回廊） | **0** | `[Nav][复核] 物理射线剔掉 10 条栅格边 ... 度数 36 → 26`；`第二张图装配通过` |

### §BI 相关说明

验证过程中遇到一次**并发写入者导致的瞬时构建失败**：
`src/Modes/Demolition.cs` 报 `CS0535 (IObjectiveHandler.IsObjectiveActive)` / `CS0103 (FindBotBrain)`
（其他智能体正在改 BotBrain/Demolition；本任务未触碰这些文件）。按 §BI 该次失败后的 Godot 运行结果
判为无效并丢弃；之后重试到 `BUILD_EXIT=0` 才重新跑测试并采纳上面的数据。
负控时也同样确认了 `BUILD_EXIT=0` 才运行。

---

## 6. 备注 / 观察（未改，仅供后续参考）

- `GroundHeightAt` 取覆盖该点的**最高**地面/盒体顶面。盐厂回廊存在上下层叠压
  （如 `n_b_in`/`n_b_silo` 位于上层 3.2m，`n_a_in` 因上层护栏盒体算得 4.2、`n_mid_c`
  因中央塔柱算得 3.4）。这些异常高度节点在当前栅格图中度数均为 0，不参与射线；
  且建图本身用的就是同一套 `GroundHeightAt`，所以射线高度与建图口径一致。
- 未改动的既有限制：`GroundHeightAlong` 只比较首尾高度差（非坡道边不检查中途下陷），
  以及 `MapBox.BlocksSight` 从未按材质赋值（全部默认 true）。均不在本次任务范围。
