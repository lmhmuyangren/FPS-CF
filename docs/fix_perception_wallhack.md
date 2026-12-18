# 修复报告：感知层永久透视 / 听觉自挡 / 烟雾半径放大

日期：2026-12-18
范围：只改了 `src/AI/BotPerception.cs` 与 `src/MapUI/MapMarkerStore.cs`（另新增本报告）。
未 commit / 未 push；未使用 `git checkout` / `git stash`（备份都在 `/tmp/percfix/`）。

---

## 一、根因核实（修复前代码）

### P0 A —— 敌人被感知一次后整局永久透视（两处叠加）

1. `src/AI/BotPerception.cs` `PublishIntelCore`（原 ~411-421 行）：
   ```csharp
   bool isNew = intel.Known == IntelSource.None;
   bool bySound = source is IntelSource.Footstep or IntelSource.Gunshot;
   if (isNew || (intel.Known & source) == 0)
   {
       intel.LastSeenTime = now;
       if (bySound) intel.LastHeardTime = now;
   }
   intel.Known |= source;
   ```
   `Known` 全仓从不清零 ⇒ 同一敌人第二次及以后的所有视野/枪声/脚步都进不了 `if`，
   `LastSeenTime` / `LastHeardTime` 永远停在第一次的时间。核实：全仓写 `LastSeenTime` /
   `LastHeardTime` 的只有这里、`PlayerController.EmitFootstep`（见第四节）和 `SnapshotMerger`
   （只写 `HitTaken` 位，不写时间）。

2. `src/MapUI/MapMarkerStore.cs` `QueryEnemyVisibility`（原 ~460-464 行）：
   ```csharp
   if (u.LastSeenTime < 0f && u.LastHeardTime < 0f) return null;
   return RadarStyle.Radio;
   ```
   6s / 10s / 4s 三个过期窗口全部失效后，只要历史上写过时间戳就返回 `RadarStyle.Radio`；
   而 `UnitIntel.PosX/PosZ` 由 `UnitBody.SyncIntel` 每帧刷新成真实位置
   ⇒ 被感知过哪怕一次的敌人 6 秒后在雷达/大地图上以 Radio 样式永久实时跟踪。

### P0 B —— 听觉穿墙射线未排除发声者自己

`BotPerception.IsSegmentWalled`（原 ~789-812 行）只排除了观察者自身 `ColliderRidOf(obs)`；
射线掩码 `SoundRayMask = LayerWorld | LayerPlayer | LayerBot | LayerHitbox` 含单位胶囊层，
而 `EvaluateHearing` 传入的 `worldPos` 是枪口（y=1.60，位于 1.75m 胶囊内部）/ 脚点（y≈0）。
于是空地开枪也会命中射手自己胶囊的前壁 ⇒ `throughWall = true` ⇒
`reach = min(34, HearRange) * 0.45 = 15.3m`，20m 处完全听不到。
`HandleIncomingSound` 的 `sourceUnitId` 参数此前在 `EvaluateHearing` 之前没被传下去（只用于发布）。

### P1 C —— 烟雾判定半径放大 √3

`BotPerception.SmokeBlocksSegment`（原 ~582-585 行）：
```csharp
Vector3 smokeScale = n3.Scale.Abs();
Aabb aabb = new Aabb(-smokeScale, smokeScale * 2f);
float radius = MathF.Max(0.5f, aabb.Size.Length() * 0.5f);   // = √3 · s
```
`SmokeVolume`（`src/World/SmokeVolume.cs`）本身是半径 1 的 `SphereMesh` 按 `Scale = CurrentRadius`
缩放，真实半径 = `s`；旧式算成 `|2s|·√3/2 = 1.732s`（4.2m → 7.27m）。
`SmokeVolume` 已经公开 `CurrentRadius`（29-30 行），**无需改它**。

---

## 二、修改内容

### `src/AI/BotPerception.cs`

| 位置（修复后行号） | 修改 |
|---|---|
| 424-427 | `PublishIntelCore`：**每次成功感知都刷新对应时间戳**，不再用 `isNew \|\| (Known & source) == 0` 锁死。按位判断：`Sight \| RadioCall \| BombBeep` → `LastSeenTime = now`；`Footstep \| Gunshot \| HitTaken` → `LastHeardTime = now`；`Known \|= source` 不变。 |
| 277-280 | `HandleIncomingSound` 把 `sourceUnitId` 传进 `EvaluateHearing`。 |
| 768-801 | `EvaluateHearing` 新增可选参数 `int sourceUnitId = -1`：优先用调用方给的 id，没有就按位置归因；把 `attributedId` 传给 `IsSegmentWalled`，并作为 `cue.SourceUnitId`（使带 id 的 `ReportGunshot/ReportFootstep` 归因更准）。已检查全部调用方：仓库里只有 `HandleIncomingSound` 一处调用，加尾参兼容。 |
| 834-877 | `IsSegmentWalled(from, to, int sourceUnitId = -1, Team sourceTeam = Team.None)`：在 `exclude` 里加入**发声者自己的 `ColliderRidOf(source)`**。id 未知时按位置归因（有 `sourceTeam` 只认同队，旧 2 参数签名用不限队伍的 `AttributeNearestUnit`，3m 内最近存活单位），所以不改调用点的旧 2 参数签名也能修好。 |
| 879-918 | 新增 `FindPeerUnit(unitId)`（先查 `PeerUnits`，再退到场景组 `"units"`，`MatchRunner` 给每个单位加了这个组）和 `AttributeNearestUnit(worldPos)`。 |
| 582-600, 636-654 | `SmokeBlocksSegment`：改用节点 `GlobalPosition` 为球心，半径走 `TryReadSightRadius(n3, out r)`（反射缓存读 `CurrentRadius`，float 且 >0 时使用，避免 AI 模块编译期依赖 `IronFlow.World`）；读不到属性或尚未开始膨胀（`CurrentRadius == 0` 的首帧）时，按节点缩放最大轴退化（是单位球半径，不再乘 √3）。下限仍 `MathF.Max(0.5f, ...)`。缓存字段 `SightRadiusPropCache` 在 169 行。 |

### `src/MapUI/MapMarkerStore.cs`

| 位置（修复后行号） | 修改 |
|---|---|
| 462-470 | `QueryEnemyVisibility`：删掉"时间戳非负就兜底 `RadarStyle.Radio`"的分支，三个 `*Fresh` 都不成立时直接 `return null`（绝对不画）。同步更新了该方法的 XML 文档（418-422 行）和注释。 |

---

## 三、验证

所有命令都在 `C:/Users/lmh12/Desktop/studio/747` 下执行，先
`export DOTNET_ROOT="C:/Users/lmh12/Desktop/studio/747/tools/dotnet10"`。

### 1. 构建（显式检查退出码，§BI）

```
TMP=.../ .build/tmp TEMP=.../ .build/tmp ./tools/dotnet10/dotnet.exe build -c Debug --nologo -v q
```
- 修复后最终构建：**exit 0**，`0 个错误`（18 个 warning 均为存量可空警告）。
- 说明：期间遇到一次**其他智能体并发修改** `src/AI/BotBrain.cs`（给 `IObjectiveHandler` 加
  `IsObjectiveActive(UnitBody)`）与 `src/Modes/Demolition.cs` 不同步导致的临时编译失败
  （`CS0535` / `CS0103 FindBotBrain`）。我没有碰这些文件，按 §BI 判定那次运行无效，
  轮询 3 次后对方改完、构建 exit 0，**下面所有结果都来自 exit 0 的构建**。
- 我自己的临时探针放在 `src/AI/TmpPerceptionProbe.cs`、`src/AI/TmpNegProbe.cs`
  （`tests/**/*.cs` 与 `src/Probe*/` 被 csproj 排除，只能临时放 `src/AI/`），
  **验证后已全部删除**（含 `tests/SmokeTest/tmpprobe.tscn`、`tmpneg.tscn`），删除后重新构建 exit 0。

### 2. 冒烟 / 团队竞技完整局

| 测试 | 结果 |
|---|---|
| `Godot_v4.8-stable_mono_win64.exe --headless --path . --scene tests/SmokeTest/smoke.tscn` | **exit 0**；`[Smoke] 冒烟全部通过`；`[Match][自检] 防透视: 3 个未察觉敌人全部正确屏蔽`；`视线降级: 9 个机器人全部走物理射线 (0 次降级; 装配期自测基线 9)` |
| `... --scene tests/SmokeTest/tdmwin.tscn` | **exit 0**；`[TDMWin] 团队竞技完整对局验收通过`；`防透视: 2 个未察觉敌人全部正确屏蔽`；`视线降级 0 次`；比分 46:30 正常收尾 |

（exit 码都是命令后立刻 `echo $?` 取到的，不是看日志猜的。）

### 3. 判据实测（临时探针，参数/输出实录）

探针在真实物理空间里建了 3 个 `UnitBody`（观察者 Blue id=1 在原点，敌人 Red id=2 在 (10,0,0)，
射手 Red id=3 在 (20,0,0)，均为 `LayerBot` + 1.75m 胶囊），`RuntimeState.Local` = id 1 (Blue)。

**修复后（构建 exit 0 → 探针 exit 0）**：

| 判据 | 实测 |
|---|---|
| 第一次 `CanSee(enemy)` | true，`LastSeenTime=0.601`，`Known=Sight` |
| 等 0.35s 后**第二次** `CanSee(enemy)` | true，`LastSeenTime=0.814`（**delta=+0.213s，已刷新**） |
| 同一敌人，`QueryEnemyVisibility(now=LastSeen+1s)` | `Sight` |
| `QueryEnemyVisibility(now=LastSeen+7s)`（仅 Sight，无声音位） | **`null`** |
| `QueryEnemyVisibility(now=LastSeen+100s)` | **`null`** |
| 空地开枪：`IsSegmentWalled(observerPos, muzzle(20,1.60,0), shooterId=3, Red)` | **false** |
| 同上不带 id（2 参数旧签名） | **false** |
| `EvaluateHearing(muzzle@20m, 34, Red, Gunshot, 9, -1, shooterId)` | IsValid=true, ThroughWall=false（修复前 20m > 15.3m 不可闻） |
| 同上不带 id（旧 5 参数调用） | IsValid=true, ThroughWall=false |
| `ReportGunshot(muzzle@20m, 34, Red, 3)` | SoundHeard 触发，ThroughWall=false，`LastHeardTime -1 -> 0.857`，`Known` 含 Gunshot |
| 0.35s 后第二次 `ReportGunshot`（位置 +2m 避开去重） | `LastHeardTime 0.857 -> 1.194`（**声音时间戳也刷新**） |
| 正对照：射线真穿过 `StaticBody3D` 墙（LayerWorld，1×6×6 @ (10,1.5,40)） | `IsSegmentWalled == true` |
| 烟雾正对照：`SmokeVolume.Spawn(radius=4.2)` 0.3s 后 `CurrentRadius=4.200`, `Scale=(4.2,4.2,4.2)` | 最近点距 3.0m → 挡=true；4.5m → **false**；5.0m → **false** |

**负控（把两处修复 cp 回原始版本，构建 exit 0 → 同一份旧 API 探针 exit 1，6 项 FAIL）**：

```
[NegProbe] FAIL  A LastSeenTime refreshed on 2nd sight (1.056 -> 1.056)        ← 第二次不刷新
[NegProbe] FAIL  A expired(100s) QueryEnemyVisibility == null (got Radio)      ← 永久 Radio 追踪
[NegProbe] FAIL  B open-field IsSegmentWalled == false (got True)              ← 空地开枪判穿墙
[NegProbe] FAIL  B EvaluateHearing @20m valid & not walled (IsValid=False, ThroughWall=False)  ← 20m 听不到
[NegProbe] FAIL  B LastHeardTime published & refreshed (-1.000 -> 1.271 -> 1.271)             ← 第二次不刷新
[NegProbe] FAIL  C smoke does NOT block at 5.0m (got True)                     ← 半径被放大 √3 (7.27m)
[NegProbe] PASS  C smoke blocks at 3.0m (got True)
[NegProbe] DONE fails=6
```

对照非常干净：修复后同一组判据全 PASS（exit 0），放回旧实现后 6 个 FAIL（exit 1），
且"真墙必须判穿墙 / 3m 内必须挡烟"的正对照在两边都 PASS，说明探针不是恒真/恒假。

---

## 四、边界 / 遗留（未越界修改，供主智能体安排）

1. **附加：`PlayerController.cs:936` 自写 `IntelSource.Footstep`** —— 按要求未动。
   检查时发现主智能体已在并发修改中把它删掉了（当前 `EmitFootstep` 里只剩注释 `§CL`，
   `intel.Known |= IntelSource.Footstep` 已被移除），此项看起来已经解决，请主智能体复核。

2. **`WallHackProbe` 测不到这种泄漏（建议加强方式）** —— 按要求未改 `WallHackProbe.cs`。
   它现在只断言 `Known == IntelSource.None ⇒ null`（`CheckAntiWallHack` 147 行）。
   这类泄漏是"`Known != None` 但所有时间戳都已过期 ⇒ 旧代码返回 Radio"。建议在
   `CheckAntiWallHack` 的循环里对**所有** `Known != None` 的敌人增加"合成过期"判据（不改真实数据）：
   ```csharp
   // 13. 对每个 Known != None 的敌人: 用一个远超所有窗口的 now 问一次
   //     (Sight 6s / Radio 10s / Sound 4s; 取 max(LastSeen,LastHeard) + 60s)
   //     必须返回 null。返回非 null 说明过期后仍在画 (永久透视/兜底泄漏)。
   //     注意: 队友/本地玩家豁免, 与 QueryEnemyVisibility 规则一致。
   float expiredAt = MathF.Max(intel.LastSeenTime, intel.LastHeardTime) + 60f;
   // 还需要把 Known 里没有任何时间戳的位也覆盖: 例如 Known=Footstep 且 LastHeardTime=-1
   // 旧代码会因 LastSeenTime(若被首次声音写过)>=0 返回 Radio —— 所以再测一次
   // now=SystemSeconds()+60 对每个 Known != None 的敌人也必须 null。
   var expiredStyle = Markers!.QueryEnemyVisibility(intel, observer, expiredAt);
   if (expiredStyle != null) { leaked++; GD.PrintErr(...); }
   ```
   更完整的做法是再加一条**正面刷新**断言：对机器人 `BotPerception` 的 `PublishIntelCore`
   用同一个 `UnitIntel` 连续发布两次相隔 >0.1s 的同一来源，断言第二次后 `LastSeenTime`
   严格变大（本修复的探针就是这么测的，见第三节）。只测 `Known==None` 永远抓不到
   `Known` 一旦置位就永不清零的另一半问题。

3. **`SnapshotMerger.cs:647`（联机路径）**：`HitConfirm` 只写
   `h.Known |= IntelSource.HitTaken;`，**没有写 `LastHeardTime`**。修复后这类情报如果
   没有别的来源时间戳，`QueryEnemyVisibility` 会返回 null（修复前会落入永久 Radio 泄漏）。
   建议由该文件所有者补 `h.LastHeardTime = (float)LocalNow;`（在 `CheckAntiWallHack` 里
   也会被上面第 2 条判据覆盖）。单机路径不受影响。

4. **C 的实现方式**：`SmokeVolume` 已有 `CurrentRadius`（无需改它），
   `BotPerception` 用反射缓存读取（`SightRadiusPropCache`，按 `Type` 缓存 `PropertyInfo`），
   避免 AI 与 World 的编译期耦合。若以后允许跨模块改接口，可让 `SmokeVolume` 实现
   `IBotSightBlocker` 旁边的一个 `float SightRadius { get; }` 强类型接口，去掉反射；
   当前反射路径对 `SmokeVolume` 每帧开销为一次属性 get，可忽略。

5. **并发写入提醒**：验证期间 `src/AI/BotBrain.cs`、`src/AI/BotNavigator.cs`、`src/Game/MatchRunner.cs`、
   `src/Modes/Demolition.cs` 等被其他智能体修改；我没有碰它们，负控也只 cp 了本任务自己的两个文件并已恢复。
   最终 `src/AI/BotPerception.cs` / `src/MapUI/MapMarkerStore.cs` 为修复版；
   所有临时探针文件已删除，最终构建 exit 0 + smoke/tdmwin exit 0 都是在这个状态上跑出来的。
