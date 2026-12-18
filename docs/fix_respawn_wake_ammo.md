# 复活唤醒 / 武器补弹 / 爆破进度双推 修复报告（2026-12-18）

> 三个 P0（来自审计）：
> 1. 复活 / 爆破新回合没有唤醒 BotBrain（阵亡过的机器人复活后卡在 `BotState.Dead`）
> 2. 机器人弹药永不补充（150 发打完整局永久空枪）
> 3. 爆破下包 / 拆包进度被双重推进（2 倍速）
>
> 改动文件只有 4 个源码文件 + 本报告（另用过一个临时探针，验完已删）：
> `src/AI/BotBrain.cs`、`src/Modes/Demolition.cs`、`src/Modes/MatchMode.cs`、
> `src/Combat/WeaponInstance.cs`。未 commit / push，未碰其它文件。

---

## 0. 结论摘要（正 / 负控实测）

| 判据 | 修前（负控，恢复备份后 build 再跑） | 修后 |
|---|---|---|
| TDM 机器人被打死 → 3s 后复活，`BotBrain.CurrentState` | **Dead**（FAIL） | **Patrol**（PASS） |
| TDM 复活后 1.8s 移动距离 | **0.12m**（FAIL） | **3.90m / 8.02m**（两次跑，PASS） |
| TDM 机器人 0/0 弹药复活后 | **0/0**（FAIL） | **30/120**（PASS） |
| TDM 本地玩家 0/0 弹药复活后 | **0/0**（FAIL） | **30/120**（PASS） |
| 爆破第 2 回合开局非 Dead 机器人 | **4/9**（5 个卡 Dead，含第 1 回合阵亡的 id=3）（FAIL） | **9/9，全部 Patrol**（PASS） |
| 爆破第 2 回合 1.2s 内移动过的机器人 | 6/9（FAIL） | **9/9**（PASS） |
| 机器人下包耗时（模式时钟） | **1.57s**（FAIL） | **3.15s / 3.23s**（配置 3.2s，PASS） |

**负控退出码**：TDM 探针 exit=1（5 项 FAIL），爆破探针 exit=1（4 项 FAIL）。
**正控退出码**：TDM 探针 exit=0（全 PASS），爆破探针 exit=0（全 PASS）。

**一条与任务书描述不符的实测发现（见 §4）**：拆包 2.5s **不是**双重推进 ——
修前修后都是 2.53s。真因是 `Demolition.HasKit()` 恒为 true（配置 kit 2.5 < 无 kit 5.0），
与双推无关；未擅自改（会改平衡），如实记录。

---

## 1. P0-1：复活后机器人卡 `BotState.Dead` —— 只改"统一复活出口"一处

### 1.1 核实（修前）

- `BotBrain.HandleDeath`（`src/AI/BotBrain.cs`）把状态置 `BotState.Dead`、`Navigator?.ClearGoal()`；
  `Think()` 的 `switch` 里 `case BotState.Dead: break;` 没有任何出口
  （只有 `UpdateTarget()` 看见敌人时才会 `SetState(Alert)`）。
- 全仓 `BotBrain.Spawn(...)` 只有 `MatchRunner.AttachBot` 首次出生调过；
  `MatchMode.RespawnUnit`（`src/Modes/MatchMode.cs`）只做 `u.Respawn(pos, yaw)`、
  清 intel、`TryCallRespawnOnController`（仅本地玩家），**从不通知 BotBrain**。
- `RespawnUnit` 的调用点：`TeamDeathmatch.TickRespawns`（TDM 复活）与
  `Demolition.SpawnAllForRound`（爆破每回合复位）—— 两处都漏。

### 1.2 修法

**`src/Modes/MatchMode.cs` — `RespawnUnit`（唯一复活出口）**

```csharp
if (u.IsLocalController)
    TryCallRespawnOnController(u, pos, yaw);
else
    TryResetBotOnRespawn(u, pos, yaw);
```

- `TryResetBotOnRespawn(UnitBody u, Vector3 pos, float yaw)`：
  1. `FindBotBrain(u)`（新增 `protected static`，用现有 `FindNodeByPartialName(u, "BotBrain")`
     按名查找 —— `MatchRunner.AttachBot` 把 `BotBrain_{UnitId}` 挂在 `UnitBody` 子节点下）；
     只有 `"bots"` 组内单位找不到才 `GD.PrintErr`（避免测试手工注册的无 AI 单位刷假警告）。
  2. `brain.ResetForRespawn(pos, yaw)`。
  3. `FindNodeByPartialName(u, "BotWeapon") as WeaponInstance` → `ResetForRespawn()`（见 §2）。
- 放在 `RespawnUnit` 而不是各派生类：TDM 的 `TickRespawns` 与爆破的
  `SpawnAllForRound` 都走 `RespawnUnit`，**一处接上两处自动覆盖**。

**`src/AI/BotBrain.cs` — 新增公开 `ResetForRespawn(Vector3 spawnWorldPos, float yaw)`**

```csharp
public void ResetForRespawn(Vector3 spawnWorldPos, float yaw)
{
    var body = Body;
    if (body != null && GodotObject.IsInstanceValid(body))
    {
        if (_planting) Objective?.CancelObjective(body);   // 撤掉未完成的目标物
        body.GlobalRotation = new Vector3(0f, yaw, 0f);     // UnitBody.Respawn 不改旋转,
    }                                                        // Spawn 从 GlobalRotation.Y 读 _yaw
    _pitch = 0f;
    AssignRole();                                          // 角色重算 (持包者 → Attacker)
    Spawn(Role, spawnWorldPos);                            // 清目标/计时/赶路锁存, 重建巡逻路线, SetState(Patrol)
}
```

- 复用了现有 `Spawn`（它本来就做：Target=null、`_planting=false`、`ClearObjectiveTravel()`、
  `_objectiveProgress=0`、各计时器清零、`BuildPatrolRoute()`、`SetState(Patrol)`、
  `Navigator.SetGoal(首巡逻点)`）。
- 补了 `Spawn` 没做的两件：`_pitch = 0`；先写 `body.GlobalRotation = (0,yaw,0)`
  （`UnitBody.Respawn` 只写 `Intel.Yaw` 不写节点旋转，否则 `Spawn` 读到的还是死前朝向）。
- `_planting` 残留时先 `Objective?.CancelObjective(body)`。

**`src/Modes/Demolition.cs` — `SpawnAllForRound`**

- 第一遍 `RespawnUnit` 已经唤醒并重置了每个 bot（角色/状态/巡逻路线/赶路锁存/武器）。
- 但那一遍跑在 `AssignBombCarrier()` **之前**，`AssignRole` 看不出谁是持包者
  （`State.Bomb.CarrierUnitId` 还是 -1）。所以在 `AssignBombCarrier()` 之后对每个非本地单位
  再 `FindBotBrain(u)?.ResetForRespawn(u.GlobalPosition, u.GlobalRotation.Y)` 一次：
  持包者按 `AssignRole` 的既有规则变成 `Attacker`、巡逻路线按新身份重建；
  位置/朝向保持刚挑好的出生点不变（传当前 pos/yaw）。第 1 回合行为也一致。

---

## 2. P0-2：弹药永不补充 —— 补弹收进 `ResetForRespawn`，两条复活路径共用

### 2.1 核实（修前）

- `WeaponInstance.RefillAmmo()` 存在但**全仓零调用**；`ResetForRespawn()` 也不补弹。
- `PlayerController.Respawn`（`src/Player/PlayerController.cs:1240`，硬约束禁改）对 4 个槽位
  只调 `s?.ResetForRespawn()`；机器人 `WeaponInstance` 连 `ResetForRespawn` 都没人调。

### 2.2 修法（`src/Combat/WeaponInstance.cs`）

- `ResetForRespawn()` 末尾加 `RefillAmmo()`，并把 `_nextFireTime = 0f`（清掉残留射速/投掷冷却）。
- `RefillAmmo()` 保留原名（现有 API），注释改为"补满弹匣+备弹；复活时由 ResetForRespawn 调用"。
- 效果：
  - 本地玩家：`PlayerController.Respawn → s.ResetForRespawn() → RefillAmmo()` —— **不用改 PlayerController**。
  - 机器人：`MatchMode.RespawnUnit → TryResetBotOnRespawn → wpn.ResetForRespawn() → RefillAmmo()`。
- 未动投掷物 `_throwCount`（不在 P0-2 范围，不擅自改平衡）。
- 主智能体本轮在 `TryFire` 里加的 `if (!triggerHeld) return false;`（§CJ）原样保留（已核对）。

---

## 3. P0-3：下包进度双重推进 —— 保留**模式层每帧**推进，删掉 BotBrain 侧推进

### 3.1 核实（修前）

- 路径 A（模式侧）：`Demolition.OnTick → TickLive/TickPlanted → TickObjectiveActors(delta)
  → TickBotObjectives(delta) → AdvanceObjective(id, delta, plant)`（每帧、全体 `_botObjectiving`）。
- 路径 B（BotBrain 侧）：`Think()（每 0.12s）→ TickPlantIntent → Objective.TickObjective(body, _tickThink)
  → AdvanceObjective(id, _tickThink, plant)`。
- 两条路同时推进同一个 `_plantProgress[id]` ⇒ 下包 2 倍速。负控实测 **1.57s**（配置 3.2s）。

### 3.2 选择与理由：只留**模式层 `TickBotObjectives(delta)`**

1. **机器人拆包只能由模式侧驱动**：拆包是 `Demolition.TickBotAutoDefuse` 0.6s 站立后调
   `handler.BeginObjective(u)` 登记的；`BotBrain.TickDefuseIntent` 只负责赶路，从不调
   `TickObjective`。若删模式侧、留 BotBrain 侧，机器人拆包就没人推进了（`TickBotObjectives`
   的注释写明它本来就是为补这个洞而加的）。
2. 模式侧是**每帧 delta**（与玩家路径 `_plantHeldBy/_defuseHeldBy` 同一个节拍），
   不依赖 BotBrain 的 0.12s 思考频率；`TickBotObjectives` 的文档注释本来就写着
   "这里统一由模式侧推进之后, 两条路径都不再依赖对方的调用节奏"。
3. 从签名上消灭第二处推进：`IObjectiveHandler.TickObjective(actor, dt)` 删除，换成只读查询
   `IsObjectiveActive(actor)`。

### 3.3 具体改动

**`src/AI/BotBrain.cs`**

- `IObjectiveHandler`：`bool TickObjective(UnitBody, float)` → `bool IsObjectiveActive(UnitBody)`。
- `TickPlantIntent` 结尾：不再调 `TickObjective`；改为
  - `_planting` 时：`if (Objective == null || !Objective.IsObjectiveActive(body)) { _planting = false; _objectiveProgress = 0f; }`
    —— 完成或被打断（受击/出范围）都能清锁存（顺带修掉原来"受击打断后 `_planting` 永久为 true
    导致 bot 定身"的隐患）；
  - `!_planting` 时：`IsCarrier` → `BeginObjective` → `_planting = true`（不变）。

**`src/Modes/Demolition.cs`**

- 删 `public bool TickObjective(UnitBody actor, float deltaTime)`；
- 加 `public bool IsObjectiveActive(UnitBody actor) => actor != null && _botObjectiving.Contains(actor.UnitId);`
- `TickBotObjectives` / 类头注释更新为"唯一推进点"。

---

## 4. 实测发现：拆包 2.5s 与"双推"无关（`HasKit` 恒为 true）

任务书写"下包 ~1.6s（配置 3.2s）、拆包 ~2.5s（配置 5.0s）"都归因于双推。实测不是：

| | 修前（负控） | 修后 |
|---|---|---|
| 下包 | **1.57s** | **3.15s / 3.23s** |
| 拆包 | **2.53s** | **2.53s** |

- 拆包进度路径只有 `TickBotObjectives` 一条（`BotBrain.TickPlantIntent` 对防守方在
  `!Objective.IsCarrier(body)` 就 return，走不到 `TickObjective`），所以修前也没有双推。
- 2.5s 的来源是 `Demolition.HasKit(UnitBody)`：
  `return DefuseHoldKit > 0f && DefuseHoldKit < DefuseHold;` → 当前配置
  `defuse_hold_time: 5.0` / `defuse_hold_time_kit: 2.5` ⇒ **对所有单位恒为 true**，
  一律用 2.5s。其注释说这是有意设计（"原型里没有拆弹器道具实体…改表就能开关 kit"）。
- **未改 HasKit**：它不属于"双重推进"，改它会把所有人拆包从 2.5s 变 5.0s（平衡改动），
  超出这 3 个 P0 的范围。留作待决：若设计预期是"无 kit 5.0s"，需要明确规则
  （例如按单位/阵营判定，或把 kit 时长配成与 hold 相等来关掉）。

---

## 5. 验证细节

### 5.1 build（§BI：显式检查退出码）

```
export DOTNET_ROOT=.../tools/dotnet10; TMP/TEMP=.../.build/tmp
./tools/dotnet10/dotnet.exe build -c Debug --nologo -v q
```
- 每次 build 都打印 `BUILD_EXIT=$?` 并核对 `0 个错误` 与 `IronFlow.dll` 的 mtime/大小。
- 探针确认真的进了 DLL（`grep ZzRespawnProbe IronFlow.dll` 命中）后才跑（§CA）；
  探针删掉后重建，DLL 里 `ZzRespawnProbe` 计数为 0。

### 5.2 临时探针（`src/ZzRespawnProbe.cs` + `tests/SmokeTest/zzprobe.tscn`，已删）

- 位置故意不用 `src/Probe*/`（被 csproj 排除编译）。
- 用法 `-- tdm` / `-- demo` 两个进程分开跑（避免手动换场景残留旧节点的干扰）。
- TDM 段：主菜单默认模式开局 → 等 2.2s → 选一个有 BotBrain 的机器人 → 反射把
  `MagAmmo/ReserveAmmo` 置 0 → `ConsumeSpawnProtection` + `ApplyDamage(99999)` →
  等 `Body.State == Alive`（实测 2744~2762ms ≈ 配置 3.0s）→
  读 `BotBrain.CurrentState`、弹药、1.8s 位移；再对本地玩家做同样的事（读
  `PlayerController.SlotPrimary` 弹药）。
- 爆破段（`Engine.TimeScale = 6`，时间用反射读 `MatchMode.SimTime` 模式时钟）：
  进入 Live 时打死一个第一回合进攻方机器人（非持包者）；把持包者放到目标包点中心并
  `GrantSpawnProtection(120)`；记录 `PerformingObjective(Planting)` 首次为真 → `Bomb.Planted`
  的 `SimTime` 差 = 下包耗时；下包后把防守方机器人每帧钉在 C4 旁并给无敌（只测进度速率），
  记录 `PerformingObjective(Defusing)` → `Bomb.Defused` = 拆包耗时；等 `CurrentRound == 2`，
  检查全部机器人 `CurrentState` 与 1.2s 内位移。
- 探针源码和 .tscn 验完已删除，最终 DLL 为删除后重建。

### 5.3 正控（修后）关键日志

```
[ZZPROBE] PASS: TDM 机器人在 2744ms 后复活 (State=Alive)
[ZZPROBE] PASS: TDM 复活后 CurrentState=Patrol (期望 != Dead=7)
[ZZPROBE] PASS: TDM 复活后弹药=30/120 (期望 30/120)
[ZZPROBE] PASS: TDM 复活后 1.8s 移动距离=3.90m (期望 >0.3)
[ZZPROBE] PASS: TDM 本地玩家复活后主武器弹药=30/120 (State=Alive)
...
[ZZPROBE] 下包耗时(模式时钟)=3.15s (配置 3.2s)  → PASS
[ZZPROBE] 拆除成功=True, 拆包耗时(模式时钟)=2.53s (kit=2.5)
[ZZPROBE] PASS: 第 1 回合阵亡机器人 id=3 第 2 回合 CurrentState=Patrol (期望 != Dead=7)
[ZZPROBE] PASS: 第 2 回合开局全部机器人非 Dead: 9/9
[ZZPROBE] 第 2 回合开局 Brain 状态: 2:Patrol, 3:Patrol, ..., 10:Patrol
[ZZPROBE] PASS: 第 2 回合 1.2s 内移动过的机器人=9/9
[ZZPROBE] ===== 结果: 全部通过 =====
```

### 5.4 负控（把 4 个文件恢复成 /tmp/fix3_bak 备份 → build exit=0 → 重跑同一探针）

```
TDM_NEG_EXIT=1
FAIL: TDM 复活后 CurrentState=Dead (期望 != Dead=7)
FAIL: TDM 复活后弹药=0/0 (期望 30/120)
FAIL: TDM 复活后 1.8s 移动距离=0.12m (期望 >0.3)
FAIL: TDM 复活 1.8s 后 CurrentState=Dead
FAIL: TDM 本地玩家复活后主武器弹药=0/0 (State=Alive)
===== 结果: 5 项失败 =====

DEMO_NEG_EXIT=1
[ZZPROBE] 下包耗时(模式时钟)=1.57s (配置 3.2s) → FAIL
FAIL: 第 1 回合阵亡机器人 id=3 第 2 回合 CurrentState=Dead
FAIL: 第 2 回合开局全部机器人非 Dead: 4/9
  状态: 2:Dead, 3:Dead, 4:Dead, 5:Dead, 6:Dead, 7:GuardSite, 8:Patrol, 9:Reposition, 10:Patrol
FAIL: 第 2 回合 1.2s 内移动过的机器人=6/9
===== 结果: 4 项失败 =====
```

负控后已从 `/tmp/fix3_fixed/` 还原并 `cmp` 逐字节核对与修后一致，再 build（exit=0）。

### 5.5 回归测试（最终 build 后，exit 码直接取 `$?`）

| 测试 | exit | 关键输出 |
|---|---|---|
| `smoke.tscn` | **0** | `[Smoke] 冒烟全部通过` / `[Match][自检] 全部通过` |
| `tdmwin.tscn` | **0** | `[TDMWin] 团队竞技完整对局验收通过`（48:50 正常结束） |
| `bomb.tscn` | **0** | `[Bomb] ✓ 机器人会下包`、`✓ 回合已推进到第 4 回合`、`爆破阶段推进验证通过` |
| `mode2.tscn` | **0** | `[Mode2] 第二模式装配通过` |

---

## 6. 备注 / 遗留

- **纪律**：未用 `git checkout` / `git stash`；临时改动全部用 `cp` 到 `/tmp/fix3_bak`（原始）
  与 `/tmp/fix3_fixed`（修后）恢复。未 commit / push；未改 `project.godot`、系统设置、
  `src/Player/*`、`src/Game/MatchRunner.cs` 等禁碰文件。
- 爆破段探针为了确定性把持包者/防守者传送到包点并钉住（测的是 3.2s 配置进度速率），
  不是真实寻路耗时；真实整局仍有 `bomb.tscn`（exit 0）覆盖。
- `TeamDeathmatch.OnDeath` 的 `RespawnDelay<=0` 分支绕过 MatchOver 闸门的洞（`audit_respawn_state.md` §5.1）
  在本任务硬约束范围外（禁改 TeamDeathmatch.cs），未动。
- `Demolition.HasKit()` 恒 true（§4）留待产品/主智能体决策。
