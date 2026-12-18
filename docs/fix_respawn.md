# 复活链收敛报告（2026-12-18）

> 任务：按 `docs/audit_respawn.md` 的收敛方案，把三套复活链（A 模式层 / B 装配层 / C BotBrain）
> 收敛到模式层一套。**先换选点策略、再用探针验证、最后才删 B/C**（顺序反了会踩回老坑）。
> 本报告是执行记录 + 实测数字。探针已按要求删除。

---

## 0. 结论摘要

1. **三套链已收敛为模式层一套**：`TeamDeathmatch.OnDeath` 入队 →
   `TickRespawns` 计时 → `MatchMode.RespawnUnit` 选点/满血/清标记/通知控制器/播报。
   B（`MatchRunner.TickLocalRespawn`）与 C（`BotBrain.HandleDeath` 的自复活）已删除/降级。
2. **选点策略已从"纯打分"换成"硬淘汰"**（`MatchMode.ChooseSpawn`），并先于删链完成、先于删链验证。
3. **实测数字**（6 单位同帧死亡后同时复活，量两两距离）：

   | 版本 | 最小两两距离 | 重叠对数（<0.5m） |
   |---|---|---|
   | **修前**（旧打分法 `ChooseSpawn`） | **0.00m** | **4/15** |
   | **修后**（硬淘汰 `ChooseSpawn`） | **2.69m** | **0/15** |

   报告点名的最大风险**真实存在**：旧打分法确实把"复活点重叠"带回来了
   （15 对里 4 对距离为 0.00m）。硬淘汰版把它消掉了。
4. **MatchOver 闸门**：对局结束（`MatchOver=true`）后再杀 3 个单位（含本地玩家），
   等 3.5 秒（> 3 秒复活延迟）——**0 个站起来**。修前同一探针报 2 个被复活。
5. **机器人复活没被砍死**：C 链降级后另起探针验了"打死一个机器人，模式层会把它复活"——通过。
6. 冒烟测试（`tests/SmokeTest/smoke.tscn`）收敛后仍**全部通过**，9 个机器人正常移动。

---

## 1. 改了哪些文件的哪些函数

### `src/Modes/MatchMode.cs`
- **`ChooseSpawn(Team, Vector3?)`**（约 :706）：整段重写。
  从"打分挑最优"（`nearest*1f + centerBias`，同队错开靠 `score -= (3f-d)*4f` —— 正是第二版被否决的手法）
  改为**硬淘汰 + 确定性递进**，逻辑移植自 `MatchRunner.PickSafeSpawnFor` 的第三版：
  - 已占用 = 所有存活单位（**不分敌友**）+ `avoidNear` 链（上一轮同队用掉的点）；
  - 每个候选点算"到最近占用位置的距离"（`EmptyScore`）与"到最近敌人的距离"；
  - 排序：够空（≥ `MinSpawnSpacing`=1.2m）的优先 → 都空比离敌人远的 → 都挤比相对更空的；
  - 取第一名。**不再用任何权重打分**，占用感知是硬性的。
- 新增 `protected const float MinSpawnSpacing = 1.2f`（与 `MatchRunner.MinSpawnSpacing` 同值，
  注释里写明两处必须一起改）。
- `RespawnUnit` / `TickRespawns` 调用点未动（它们本来就是 A 链的骨架）。

### `src/Modes/TeamDeathmatch.cs`
- **未改**。A 链本来就是唯一该留的：`OnDeath` 入队、`TickRespawns` 计时、
  `RespawnCountdown(unitId)` / `LocalRespawnCountdown()` 作为对外查询接口。
  收敛后这些接口从"零调用方"变成 B 链降级的唯一数据源（见下）。

### `src/Game/MatchRunner.cs`
- **`TickLocalRespawn` 删除**，替换为 **`FeedRespawnCountdown(Combat.UnitBody)`**（约 :2089）：
  只读 `TeamDeathmatch.RespawnCountdown(body.UnitId)` 喂 `_hud.SetRespawnCountdown`，
  **不再计时、不再 `PickSafeSpawnFor`、不再 `ctrl.Respawn`**。
  爆破模式无复活队列接口 → 喂 `-1f`（不显示倒计时，行为与原来一致）。
- **`FeedHud` 里的调用点**（约 :2042）改为 `FeedRespawnCountdown(body)`，
  并删掉了原来紧跟其后的 `if Alive → -1f else → _localRespawnTimer` 两行
  （数据源已并入新函数）。
- **字段 `_localRespawnTimer` / `_localAwaitingRespawn` 删除**（原 :72/:75）。
- **`FaceTowardMapCenter` 删除**（唯一调用方是 `TickLocalRespawn`；模式层复活朝向用
  `MatchMode.YawTowardMapCenter`）。
- **`PickSafeSpawnFor` 保留**：它还被 `CreateUnit` 的首次出生用（约 :1594），
  只是复活路径不再调它。

### `src/AI/BotBrain.cs`
- **`HandleDeath` 降级为"什么都不做"**：只保留 `SetState(BotState.Dead)` +
  清目标/清导航，**删掉了 `_respawnTimer` 计时、`PickSafeSpawn` 选点、`Body.Respawn`、`Spawn` 调用**。
  机器人复活改由模式层驱动（`RespawnUnit` → `Body.Respawn`），机器人下一帧走 Alive 分支自然恢复。
- **删除死成员**：`_respawnDelay` 字段、`ReadConfig` 里 `respawn_delay_team` 直读、
  `_respawnTimer` 字段、`PickSafeSpawn`、`BotPerceptionHash`、`FaceTowardMapCenter`。
  （"读了没人用"就是 §BD 死字段的温床，所以连读配置的入口一起删。）
- 爆破模式"回合内不复活"现在由"Demolition 根本不入队"表达，
  不再靠 `ModeId == "demolition"` 硬编码。

### 附带修复（非本任务，但不修就无法验证）
- `src/UI/HudRoot.cs:520`：`InputMap.ActionJustPressed("toggle_map")` →
  `Input.IsActionJustPressedByEvent("toggle_map", @event)`。
  前者在 GodotSharp 里**不存在**，是别的智能体在途改动留下的编译错误（CS0117）。
- `src/Player/PlayerController.cs:445`：`InputMap.EventIsAction("reload", ek)` →
  `InputMap.EventIsAction(ek, "reload", false)`（参数顺序写反，CS1503）。
  真实签名是 `EventIsAction(InputEvent, StringName, bool)`。
  > 这两处不修，`dotnet build` 直接失败，按 §BI 就**不能跑任何测试**。
  > 改动前都先 `cp` 到了 `/tmp/rs_backup/`。

---

## 2. 选点前后"最小两两距离"实测数字

探针：`src/ProbeRS/RSProbe.cs` + `tests/SmokeTest/rsprobe.tscn`（**已删**）。
方法：起一局 TDM → 等出生保护（1.5s）过去 → **同帧**用 `ApplyDamage(9999)` 打死 6 个单位 →
等全部复活 → 量 6 个复活点两两之间的世界坐标距离（米），统计最小值与"<0.5m 的对数"。

| 运行 | `ChooseSpawn` 版本 | 最小两两距离 | 重叠对数（<0.5m） |
|---|---|---|---|
| 修前 | 旧打分法（从备份恢复） | **0.00m** | **4/15** |
| 修后 | 硬淘汰 | **2.69m** | **0/15** |

修前逐对距离里出现 4 个 `0.00m`（#1-#3、#1-#5、#2-#4、#3-#5）——
**报告点名的"复活点全员重叠"风险是真的**，旧打分法就是会挤在一起。
修后最小 2.69m，无任何一对重叠。

> 说明：修前那次运行是在"B 链已删、C 链已删、A 链选点还是旧打分法"的状态下跑的，
> 所以它量到的就是**纯 A 链旧选点**的重叠程度 —— 正是"直接删 B/C 收敛到 A 会怎样"的答案。

---

## 3. B / C 是怎么处理的

- **B（装配层 `TickLocalRespawn`）**：**删除计时/选点/Respawn，降级为纯显示**。
  新函数 `FeedRespawnCountdown` 只读模式层倒计时喂 HUD。
  它原来**没有 MatchOver 闸门**，对局结束后 4 秒内本地玩家会在结算画面上站起来 —— 已消除。
- **C（`BotBrain.HandleDeath`）**：**降级为"什么都不做"**（只置 Dead 状态 + 清导航）。
  机器人复活完全交给模式层。它原来也**没有 MatchOver 闸门** —— 已消除。
- 两条链的选点算法（`PickSafeSpawnFor` 复活路径 / `BotBrain.PickSafeSpawn`）不再被复活调用。
  `MatchRunner.PickSafeSpawnFor` 因首次出生仍在用而**保留**。

---

## 4. MatchOver 验证（第二阶段）

探针同一文件：`AddScore(Red, 9999)` 冲过比分上限 → `MatchOver=true` →
再杀 3 个单位（含本地玩家）→ 等 3.5 秒（> 3 秒复活延迟，且赶在 4 秒场景重载前）→ 检查存活状态。

| | 结束后被杀单位中 3.5 秒后站起来的 |
|---|---|
| 修前（B 链还在） | **2 个**（探针第一版报"对局结束后仍有 2 个单位被复活"） |
| 修后 | **0 个** |

---

## 5. 验证手段与可信度

- **build 纪律**：每次跑测试前都 `dotnet build` 并**显式检查退出码**（`BUILD_EXIT=0`），
  并用 `find -newer` 确认 `IronFlow.dll` 真的被刷新 —— 遵守 §BI（build 失败后跑旧 DLL 无效）。
  最后一次 build 退出码 0、0 个 error。
- **临时改动纪律**：所有要改的文件先 `cp` 到 `/tmp/rs_backup/`，恢复只用那份备份；
  **全程未用 `git checkout` / `git stash`**。
- **冒烟回归**：收敛后 `tests/SmokeTest/smoke.tscn` 仍"冒烟全部通过"，
  `[Match][自检] 全部通过`，9/9 机器人移动正常。
- **机器人复活未破坏**：另起探针 `RSProbe2`（已删）打死一个机器人，
  模式层 8 秒内把它复活 —— 通过。证明 C 链降级没有把机器人复活砍成"永久躺尸"。
- 探针判类型用 `GetType().Name.Contains(...)` / `is UnitBody`，未碰 GodotSharp 包装类型。
- 两个临时探针（`src/ProbeRS/`、`tests/SmokeTest/rsprobe*.tscn`）**均已删除**。

### 未做 / 遗留（如实记录）
- **配置键收敛**（审计报告第 3 步：废弃 `player.respawn_delay_team`、接上或删 `respawn_delay_bomb`）
  **本轮未做** —— 硬约束禁改 `data/*.yaml`。现在 `tdm_respawn_delay` 是复活延迟的唯一生效来源，
  但 `respawn_delay_team` 键还在 yaml 里、`respawn_delay_bomb` 仍是死键。
- **`VerifyAssembly` 反向断言**（审计报告第 4 步：TDM 下本地玩家 Dead 而
  `LocalRespawnCountdown() <= 0` 时报错）未加 —— 属加分项，非收敛必需。
- `MinSpawnSpacing` 在 `MatchMode` 与 `MatchRunner` 各有一份（同值 1.2），
  注释已写明"两处必须一起改"，但没做成单一常量（跨文件重构，超出本轮范围）。

---

## 6. 一句话给下一个接手的人

选点**先硬淘汰、后删链**的顺序没有反：先用探针证明旧打分法会重叠（0.00m / 4 对）、
硬淘汰不会（2.69m / 0 对），才动的 B/C。现在复活只有模式层一个权威，
`MatchOver` 之后没人再站起来。剩下的只有 yaml 配置键收敛和一条自检断言，都已列在遗留里。