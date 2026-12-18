# 爆破模式"结束闸门"审查（2026-12-18）

> 任务：`TeamDeathmatch.OnDeath` 那类"绕过 `MatchOver` 闸门"的同型问题，
> 在 `src/Modes/Demolition.cs` 里有没有；以及"复活/回合推进"这条链上还有没有别的
> 不受闸门管的入口。
> **本报告只审查、只报告：未改任何源文件、未 build、未跑 Godot、未做 git 操作。**
> `src/AI/BotBrain.cs` / `src/Audio/AudioBus.cs` **未做任何修改**，
> 两个文件都读过（只读）—— 它们在这条链上，不读就无法判断入口。
> 涉及它们的结论只用于定位，修复归属由主智能体决定。

---

## 0. 结论摘要

**爆破没有"对局结束后尸体站起来"那种同型 bug —— 结构上就不可能有。**
不是某个判据写对了，而是**爆破根本没有复活链**：全仓库只有三处调
`RespawnUnit`，爆破那一处在 `SpawnAllForRound` 里（回合边界），
由 `TickRoundEnd → BeginRound` 驱动，在 `OnTick` 下游、受闸门管。

爆破真正的闸门也**不在 `MatchOver` 上，而在 `_phase` 上** ——
每个绕过 `MatchOver` 的外部入口都自带阶段判据（`_phase ==` / `bomb.Planted` /
`State != Alive`）。这是它比 TDM 安全的根本原因，也是**不该**机械地往
`Demolition.OnDeath` 里加 `if (MatchOver) return` 的理由（见 1.5）。

`Demolition.OnDeath` 的三件事**逐条确认无害**（第 1 节）。
"回合切换竞态"逐条追完**也没有**（第 3 节）——
`BeginRound` 那七行 Clear 把七个"上一回合残留"一次性清干净了。

审出 **1 个真缺陷**：

| # | 缺陷 | 严重度 |
|---|---|---|
| **F1** | `TickElimination` 在 `RoundEnd` 阶段直接 return → **每一局的决胜回合都丢掉"这回合是怎么赢的"** | 低-中（信息缺失；胜负结果不会错） |

外加 3 处**代码异味**（不是可复现的功能缺陷，但会让下一个人踩坑）：
`BeginRound` 的 `_damageHooks.Clear()` 不退订、`EndRound` 的 `outcome`
参数收了不用、`OnDeath` 的文档注释谎报"检查全歼"。

另有两条**超出本次任务范围**但撞见的事，都值得单独记一笔：

- **`TeamDeathmatch.OnKilled`（`TeamDeathmatch.cs:301`）没有 `MatchOver` 闸门**
  —— 上一轮修了"人不再站起来"（`OnDeath:335`），**没修"比分不再涨"**。
  这正是 §BE 遗留里"`AddScore` 无 MatchOver 闸门"的具体落点。
- **计分板的"击杀/死亡"两列恒为 0** —— `Scoreboard` 根本不订阅 `KillEvent`，
  尽管 `MatchMode.cs:370` 的注释和 ISSUES_LOG §BM 都说它订阅。

---

## 1. `Demolition.OnDeath` 逐条判定

`src/Modes/Demolition.cs:1326`：

```csharp
/// <summary>死亡: 清掉它的目标物进度, 并检查回合是否因全歼而结束。</summary>
protected override void OnDeath(UnitBody u)
{
    base.OnDeath(u);

    CancelObjectiveById(u.UnitId);
    _botStandOnBomb.Remove(u.UnitId);

    // 持包者死亡: C4 掉在原地, 进攻方可以去捡
    if (State.Bomb.CarrierUnitId == u.UnitId && !State.Bomb.Planted)
    {
        SetCarrier(u, dropMarker: true);
        State.Bomb.CarrierUnitId = -1;
        State.Bomb.CarrierTeam = Team.None;
        PublishFeed($"{u.DisplayName} 阵亡, C4 掉落");
    }
}
```

**先纠正那行文档注释**："并检查回合是否因全歼而结束" **是假的**。
全歼判定在 `TickElimination`（:1352），那是 `OnTick` 的下游。
`OnDeath` 里没有任何一行读 `AliveCount`、没有任何一行调 `EndRound`。
它只改 intel / 字典 / C4 归属。

> **异味 #1**：这行注释会把下一个审计的人（和上一个审计的我）直接带偏 ——
> 读注释会以为"全歼判定在这里，所以它受信号驱动、不受闸门管"，
> 从而去找一个**不存在的**风险。
> 这与 §BM 自己记的教训（"过时注释会把下一个审计的人带偏"）同类。

### 1.1 `CancelObjectiveById(u.UnitId)` —— **确认无害**

`Demolition.cs:1026`。做四件事：从 `_plantProgress` / `_defuseProgress` /
`_botObjectiving` 里 Remove；把 `_plantHeldBy` / `_defuseHeldBy` 置 -1；
清 intel 的 `PerformingObjective` / `ObjectiveProgress01` / `ObjectiveKind`。

- 全是**幂等清理**：无 AddScore、无 EndRound、无状态跃迁、无复活。
- 唯一副作用是可能发两条播报（"中断了拆包":1050 / "中断了下包":1054）。
  对局结束后尸体上再冒出这两行是**噪音**，不是状态污染。
- 而且 `base.OnDeath(u)`（`MatchMode.OnUnitDied`）在 :362 已经调过
  `ClearObjectiveFlags(intel)` —— intel 那部分是**重复清理**。

### 1.2 `_botStandOnBomb.Remove(u.UnitId)` —— **确认无害**

一个字典 Remove。map 为空也无害。

### 1.3 持包者死亡掉 C4 —— **确认无害**

```csharp
if (State.Bomb.CarrierUnitId == u.UnitId && !State.Bomb.Planted)
```

判据本身先挡掉一大半场景：`Planted=true` 时整段跳过
（C4 已放下，持包者概念已不存在）。剩下"回合已结束但包还在手上"
（全歼 / 时间耗尽时常见）：

- `SetCarrier(u, dropMarker: true)` 写 `bomb.Present` / `CarrierUnitId` /
  `CarrierTeam`，以及 `CarrierUnit` 的 `CarriesBomb=true` + 掉落坐标。
- **这些字段的消费者全是只读视图**（逐个核过）：
  - `RadarView.cs:379` / `TacticalMapView.cs:542` → `MapDrawLayers.DrawBomb`
  - `MapDrawLayers.cs:178` → `CarriesBomb` 画 C4 图标
  - `HudRoot.cs:1131` → 找携包者
- **没有任何消费者拿这些字段改游戏状态。**
- 且 `TickRoundEnd → BeginRound → ResetBombIntel`（:263）会在下一回合
  把所有 `CarriesBomb` / `HasDroppedBombMarker` 清掉。

唯一可说：`PublishFeed("…阵亡, C4 掉落")` 会在结算横幅后面刷一条。噪音级。

### 1.4 与 TDM 的真正差别（为什么爆破不需要那行闸门）

TDM 那处**必须**堵，是因为 `OnDeath` 后面紧跟着"站起来"：

```csharp
// TeamDeathmatch.cs:335
if (MatchOver) return;
if (RespawnDelay <= 0f) { ... RespawnUnit(u, prev); return; }
_respawnTimers[u.UnitId] = RespawnDelay;   // ← 这一行才是"站起来"
```

爆破的 `OnDeath` 后面**没有这条路**。爆破唯一让单位活过来的地方是
`SpawnAllForRound`（:293）里的 `RespawnUnit`，调用链是：

```
MatchMode.Tick → if (MatchOver) return → OnTick
  → case RoundEnd: TickRoundEnd → BeginRound → SpawnAllForRound → RespawnUnit
```

**受闸门管。** 这就是"结构上不可能有同型 bug"的依据。

### 1.5 反面警告：不要"顺手加个保险"

**不要把 `if (MatchOver) return` 机械地加到 `Demolition.OnDeath` 里。**
那不只是无效（它拦不住任何真问题），还会留下一个**误导性的痕迹**：
后来的人看到它会以为"这里曾经有过一个绕过闸门的 bug"，
从而不敢动周围的清理逻辑。

尤其要小心两种"看起来更安全"的改法：

- 判 `_phase == RoundEnd` 来跳过清理 → **会吞掉合法的回合内死亡清理**。
  `EndRound` 把 `_phase` 置成 `RoundEnd` 后 `MatchOver` 仍是 false
  （一局要打 8+ 回合，中间大量时间 `MatchOver=false`），
  但 `RoundEnd` 那 3 秒里死掉的人**仍然需要**清 `_plantProgress` 等状态。
- 在 `base.OnDeath` 之前 return → 会跳过 `PublishKillEvent`，
  击杀播报直接消失。

---

## 2. F1：决胜回合丢掉"怎么赢的"（确认有害）

### 现象

`TickElimination` 开头：

```csharp
// Demolition.cs:1352
private void TickElimination()
{
    if (_phase == DemolitionPhase.RoundEnd || _phase == DemolitionPhase.PreRound) return;
    if (State.Bomb.Planted) return;
    ...
}
```

而 `TickRoundEnd` 的收尾顺序：

```csharp
// Demolition.cs:506
private void TickRoundEnd(float delta)
{
    _roundEndTimer -= delta;
    ...
    if (_roundEndTimer > 0f) return;
    if (RoundWinsRed >= RoundsToWin || RoundWinsBlue >= RoundsToWin)
    { FinishMatchByRounds(); return; }        // ← 先判胜负
    int total = RoundWinsRed + RoundWinsBlue;
    if (RoundsToWin > 0 && total >= RoundsToWin * 2) { FinishMatchByRounds(); return; }
    BeginRound();
}
```

`EndRound` 是**先**置 `_phase = RoundEnd`（:567）、**再**加回合分（:571-572）。
于是**决胜回合**（某一队在这回合达成 `RoundsToWin`）的时间线：

```
Tick N:   TickElimination() → 全歼成立 → EndRound(进攻方)
                             → _phase=RoundEnd, RoundWinsRed=8
Tick N+1: TickRoundEnd()    → 倒计时 (RoundEndPause = freeze 3.0 秒)
Tick N+1: TickElimination() → _phase==RoundEnd → 直接 return   ★ 全歼判定被跳过
...
Tick N+k: TickRoundEnd()    → 计时到 → FinishMatchByRounds() → EndMatch
```

### 后果（要说清楚它**不**是什么）

**不是崩溃、不是状态污染、胜负也不会判错** ——
`FinishMatchByRounds` 比的是回合数，那个判定本身是对的。
丢的是**结算过程的可读性**：

- 播报里不会出现"防守方被全歼"/"进攻方被全歼"那句 `PublishFeed`；
- `AudioBus.OnRoundEnd`（`AudioBus.cs:520`）收不到这回合的 `RoundEndEvent`
  …… **更正：收得到**。`EndRound:582` 在 return 之前就已经
  `Bus.Publish(new RoundEndEvent{...})` 了，音效正常。
  真正丢的只有 `PublishFeed` 那句文案；
- `EndRound` 的 `outcome` 参数（`OutcomeReason.Elimination` / `.Detonation`
  等）在决胜回合**没人读**。

### 两处互相矛盾的设计意图（这是 F1 的根）

- `EndRound:565` 有 `if (_phase == DemolitionPhase.RoundEnd) return;`
  的**幂等守卫** —— 说明作者**预期过 EndRound 被重复调**；
- `TickElimination:1354` 的 `RoundEnd → return` 把这个预期**掐死了**。

那个幂等守卫的存在，恰好证明"让 `TickElimination` 在 RoundEnd 期间也跑"
是安全的（`EndRound` 自己会挡住重复结算）。

### 修法方向（不改，只记）

最小改法是去掉 `TickElimination` 里的 `_phase == RoundEnd` 判据，
只留 `_phase == PreRound` 与 `State.Bomb.Planted` 两道 ——
让 :565 的幂等守卫去防重复。
但要先确认一件事：**RoundEnd 期间 `AliveCount` 是脏的**
（没人死也没人复活，但上一回合的尸体还躺着）。
"上一回合被全歼的队"在 RoundEnd 期间 `AliveCount` 仍然是 0，
所以判定结果与上一帧相同 → 幂等守卫会挡住 → **安全**。

> 这一条是**读代码推出来的**，没有探针实测。
> 按 §BJ 的教训（"没测到"和"真的没发生"会被混在一起），
> 真要改之前应该先加探针确认"决胜回合的 `PublishFeed` 里确实没有全歼那句"。

---

## 3. 任务第三问：回合切换的竞态 —— 逐条追完，没有

任务问"上一回合的回调打到下一回合的新状态上"。**逐条追完：没有。**

### 3.1 逐条表

| 可能的竞态 | 结论 | 依据 |
|---|---|---|
| 上一回合的 `_plantHeldBy` / `_defuseHeldBy` | **无害** | `BeginRound:220-221` 清；且 `TickObjectiveActors` 只在 Live/Planted 被调，PreRound 期间无人推进 |
| 上一回合的 `_botObjectiving` / `_plantProgress` / `_defuseProgress` | **无害** | `BeginRound:222-224` 清 |
| 上一回合的 `_botStandOnBomb` | **无害** | `BeginRound:226` 清；`TickBotAutoDefuse` 另有 `_phase != Planted → Clear` 兜底（:1240-1243） |
| 上一回合的 C4 掉落标记 / `CarriesBomb` | **无害** | `ResetBombIntel:281-289` 逐个清 |
| `EndRound` 被同帧重复调（双方同时全歼） | **无害** | `EndRound:565` 幂等守卫 |
| `CompletePlant` / `CompleteDefuse` / `Detonate` 在 RoundEnd 期间被调 | **不可达** | 调用方全在 `TickLive`/`TickPlanted`/`TickObjectiveActors` 下游；`BeginObjective` 两个分支还各带 `_phase ==` 判据（:820/:834） |
| 换边时 C4 还在旧进攻方手上 | **无害** | `BeginRound` 顺序对：先换边（:209-213）→ `ResetBombIntel`（:229）→ `SpawnAllForRound` → `AssignBombCarrier`（:230） |
| 冻结时间被上一回合残留 | **无害** | `BeginRound:217` `_phaseRemaining = PrepTime` 重置；"冻结"只是 `UpdatePhaseText:612` 的显示判据，**无独立状态** |
| 玩家按住 E 跨过回合边界 | **无害** | `PlayerController.HandleObjective` 每帧重判 `CanPlant()`；`BeginPlant` 首行 `_phase != Live → return`（:747）；松手/切阶段都走 `CancelObjective` |
| `_damageHooks` | **代码异味（低）** | 见 3.2 |

**`BeginRound` 那七行 Clear（:220-226）是一处写得对的地方** ——
它把回合制最容易漏的七个"上一回合残留"一次性清干净了。

> 我一开始怀疑 `_plantProgress` 的**条件赋值**
> （`if (!ContainsKey) = 0f`，:824）会让旧进度跨回合延续 ——
> 那个怀疑很自然，因为条件赋值看起来"为幂等而写、顺带放过了脏数据"。
> 追完发现被那七行 Clear 堵死了。
> **记下来是因为下一个人也会怀疑同一处**，而答案在 `BeginRound` 不在 `BeginObjective`。

### 3.2 唯一的异味：`_damageHooks.Clear()` 不退订

```csharp
// BeginRound:225
_damageHooks.Clear();       // ← 只清字典, 没有 u.Damaged -= hook
```

`_damageHooks` 是 `UnitBody.Damaged` 的**退订凭据**。:1281 的注释专门声明了这条纪律：

```csharp
/// <para>回调必须用**具名委托实例**挂/摘: 匿名 lambda 每次都是新实例,
/// <c>-=</c> 摘不掉, 会在单位反复注册/注销时泄漏并重复触发打断。</para>
```

**装配顺序决定了这个 Clear 一定会 orphan 掉所有 hook**：
`MatchRunner.StartModeAfterUnits`（:1254-1264）**先**
`foreach (var u in Units) mode.RegisterUnit(u)`，**之后**才
`mode.Start()` → `OnStart` → `BeginRound`。
所以 `BeginRound` 跑的时候字典里**已经装满了每个单位的 hook**，
`Clear()` 把它们全部变成"挂在节点上、但字典里查不到"的孤儿。

后果链：`OnUnitUnregistered`（:1299）拿不到凭据 → **永远摘不掉**。

**为什么只判"低"**：孤儿 hook 挂在 `UnitBody` 节点上，
节点被释放时委托随节点消失；`CreateUnit` 每次都是新实例、不复用 `UnitBody`。
所以**当前没有可复现的功能缺陷**。

**但它是真隐患**：一旦有人让 `UnitBody` 跨回合复用（比如省实例化开销），
同一节点上就会积累多个 hook → 一次受伤触发多次 `CancelObjectiveById`。

**建议的最小改法**（不改，只记）：**直接删掉 `BeginRound` 里这一行**。
退订本来就该只发生在 `OnUnitUnregistered`；
回合切换不涉及单位增删，清这个字典是多余的。
（"遍历逐个退订再清"也能修，但那是为了修一个多余的动作而增加代码。）

> **异味 #2**：`EndRound` 的 `outcome` 参数
> ```csharp
> // Demolition.cs:597
> _ = outcome;
> ```
> 签名收了 `OutcomeReason outcome`（:563），文档注释写
> "整场原因枚举 (回合结束时只用于播报, 不直接结束整场)"，
> 而**实现里把它丢了**。四个调用方各传了一个不同的值
> （`TimeUp` / `Elimination` / `Defused` / `Detonation`），全部作废。
> 这与 §BD/§AY 记的"读了没人用"是镜像形态：**传了没人读**。
> 后果就是 F1 里说的"决胜回合丢原因"。

---

## 4. 第 2 问：其余"信号驱动入口"清单

**判据**：`MatchMode.Tick` 的闸门只有一道（`MatchMode.cs:161`）。
凡是不经过 `OnTick` 的执行路径，都要单独问"它受谁管"。
下面是全仓库的完整清单（`grep "\.Died +=\|\.Damaged +=" src/` + Bus 订阅全查）。

### 4.1 `UnitBody.Died` 的订阅方（2 个）

| 位置 | 挂在哪 | 受闸门管？ | 判定 |
|---|---|---|---|
| `MatchMode.cs:194` `u.Died += OnUnitDied` | 每个登记单位 | **否** | 见下 |
| `MatchRunner.cs:1392` `body.Died += OnLocalDied` | 仅本地玩家 | **否** | **无害** |

**`OnUnitDied`（`MatchMode.cs:347`）** 是整条死亡链的入口，做 5 件事：

1. `intel.DiedAt = 系统时间`（:360）—— 幂等（`if (DiedAt < 0f)`）。**无害**。
2. `ClearObjectiveFlags(intel)`（:362）—— 幂等清理。**无害**。
3. `OnKilled(u, ...)`（:366）—— **派生类计分。爆破不覆写它**，
   走基类空实现（`MatchMode.cs:447`）。**爆破无害**。
4. `PublishKillEvent`（:373）—— 发 Bus 事件。**无害**（见 4.3）。
5. `OnDeath(u)` —— 见第 1 节。**无害**。

> **TDM 在这条链上有一个没堵的口子（超出本次任务范围，但撞见了）**：
> `TeamDeathmatch.OnKilled`（`TeamDeathmatch.cs:301`）**没有 MatchOver 闸门**，
> 而紧挨着它的 `OnDeath`（:335）**有**。
> 顺序是 `OnKilled` 在前、`OnDeath` 在后（`MatchMode.cs:366` vs `:375`），
> 所以**对局结束后再死一个人，比分照样涨**，只是人不复活了。
> 玩家会看到：结算横幅弹出、比分数字还在跳。
> 这是 §BE 遗留"`AddScore` 无 MatchOver 闸门"的**具体落点** ——
> 上一轮修的是"人不再站起来"，没修"比分不再涨"。
> 爆破不受影响（它不覆写 `OnKilled`），但建议下一轮补上。

### 4.2 `UnitBody.Damaged` 的订阅方（5 个）

| 位置 | 干什么 | 受闸门管？ | 判定 |
|---|---|---|---|
| `MatchMode.cs:193` `OnUnitDamagedEvent` | 基类空实现（§BG 后不广播） | 否 | **无害** |
| `MatchMode.cs:215` `regenNote` → `NoteDamage` | 记 `_lastDamageAt[id]=SimTime` | 否 | **无害** |
| `MatchMode.cs:226` `damageNote` → `PublishDamageEvent` | 发 Bus `DamageEvent` | 否 | **无害** |
| `Demolition.cs:1296` `hook` → `OnObjectiveInterrupt` | 打断下包/拆包 | 否 | **确认无害** |
| `MatchRunner.cs:1386` `OnLocalDamaged` → `ApplyHitFlinch` | 本地受击减速 | 否 | **无害** |

**`OnObjectiveInterrupt`（`Demolition.cs:1314`）为什么无害**：
它只在 `_plantProgress` / `_defuseProgress` **有该 id 的记录**时才动作，
而这两个字典在 `BeginRound` / `EndRound` 都被 Clear 过。
对局结束后它们恒为空 → 整个函数是 no-op。

**`NoteDamage` 为什么无害**：只写一个时间戳字典。
读它的 `ApplyRegen`（`MatchMode.cs:499`）在 `OnTick` 下游、受闸门管。

### 4.3 Bus 事件订阅方（全部只读）

| 订阅方 | 事件 | 判定 |
|---|---|---|
| `KillFeed.cs:148-149` | `Kill` + `Feed` | **无害**，纯 UI。`_ExitTree` 有退订（:87） |
| `DamageIndicator.cs:200` | `Damage` | **无害**，纯 UI。`_ExitTree` 有退订（:92） |
| `AudioBus.cs:369-375` | `Damage`/`Kill`/`BombExploded`/`RoundEnd` | **无害**，纯音效 |
| `MatchRunner.cs:2011` | `MatchEnd` | **无害**，喂结算横幅 |

**没有一个 Bus 订阅方会改游戏状态。** 这是"信号入口整体安全"的根本原因 ——
事件总线在这个项目里是**单向的**（模式 → UI/音频），没有反向写回。

> **唯一的反向路径要记一笔**：`ThrowableProjectile.Detonate`（:226）会
> `session.Bus.Publish(new BombExplodedEvent{...})`（:240）。
> 那是**反向**的（战斗层 → 总线 → AudioBus），但 `OnBombExploded`
> （`AudioBus.cs:502`）只用 `Position`，不改状态。仍然无害。
> 而手雷本身是 `RigidBody3D` 的 `_PhysicsProcess` 驱动（:169），
> **完全不受模式闸门管** —— 对局结束后引信走完照样炸、照样发事件。
> 判定：**无害**（`ApplyExplosion` 是模式的方法，手雷不走它，炸的是空气）。

### 4.4 非信号、但同样绕过闸门的入口

| 入口 | 受闸门管？ | 判定与依据 |
|---|---|---|
| `PlayerController.HandleObjective`（:1053）→ `BeginPlant`/`BeginDefuse` | 否，只受 `alive` 管 | **无害**：`BeginPlant:747` / `BeginDefuse:776` 首行就是 `_phase !=` 判据 |
| `Demolition.CanPlant` / `CanDefuse`（:715 / :729） | 否 | **无害**：各自首行 `_phase !=` 判据 |
| `BotBrain.TickPlantIntent`（:1094）→ `BeginObjective`/`TickObjective` | 否 | **无害**：`BeginObjective` 两个分支都带 `_phase ==` 判据（:820 / :834） |
| `BotBrain.TickDefuseIntent`（:658） | 否 | **无害**：`if (!bomb.Planted) return`（:665） |
| `BotBrain.HandleDeath`（:444） | 否 | **无害**：已降级为"只置 Dead + 清导航"，不再 Respawn |
| `DamagePipeline.Apply`（`UnitBody.cs:86`） | 否 | **无害**：`if (victim.State != Alive) return 0f`（:88） |
| `MatchRunner.FeedRespawnCountdown`（:2255） | 否 | **无害**：只读倒计时喂 HUD；爆破显式喂 -1 |
| `MatchRunner` 结算后 `ReloadCurrentScene`（:1224） | 否 | **无害**：收尾动作，不改状态 |
| `MatchMode.ReconcileUnits`（:523） | **否（在闸门之前）** | **无害且必须在闸门前**：只 `RegisterUnit`；若挪到闸门后，对局结束瞬间加入的单位会进不来 |

**共同点**：所有绕过闸门的入口都自带一个**阶段/存活判据**。
爆破模式的闸门实际上分布在 `_phase` 与 `bomb.Planted` 上，
而这两个只被 `OnTick` 下游的代码改 —— 于是闸门自动传导到了所有入口。

---

## 5. 附带发现：计分板的击杀/死亡两列恒为 0

`MatchMode.cs:370-371` 的注释写：

```
//   Scoreboard  → 击杀/死亡统计 (它自己累计, 全靠这个事件)
```

ISSUES_LOG §BM 的表格也写"`Scoreboard` → 击杀/死亡统计 (它自己累计, 全靠这个事件)"。

**核过代码：不成立。**

- `src/UI/Scoreboard.cs` 全文**没有任何 `Bus.` 引用**。
  `_Ready()`（:97）只设 `MouseFilter` / `SetAnchorsPreset` / 读 `LocalUnitId`，
  **不订阅任何事件**，也没有 `_ExitTree`。
- 唯一的写入口是 `NoteKill(attackerId, victimId)`（:196），
  注释写"给单元测试/回放用" —— **全仓库零调用方**
  （`grep -rn "NoteKill" src/ tests/` 只命中定义本身）。
- 而它**画得出来**：`r.Kills.ToString()`（:546）、
  `r.Kills > 0 ? HealthColor : TextDim`（:547）。

后果：**TAB 计分板的"击杀/死亡"两列永远是 0**，
且颜色判据（`Kills > 0`）永远走 `TextDim` 分支。

> 这是"实现了但没接线"的第四次形态，也是**第一次断在消费者那一头**：
> 事件发得出来（`MatchMode.PublishKillEvent`）、
> UI 画得出来（`RebuildRows` / 绘制）、**中间那根线没人接**。
> 前三次（deploy_time / hit_flinch / health_regen_delay）断的是配置侧。
>
> **判据**：数"谁订阅了 X"时必须 grep `Bus.` 的**实际引用**，
> 不能信注释 —— §BM 自己刚写过这条教训
> （"`AudioBus.cs` 头部注释已过时，会把下一个审计的人带偏"），
> 同一轮里又踩了一次，这次是被注释带偏的人是我。

---

## 6. 入口总表

"是否受闸门管"= 该入口的执行路径上有没有 `if (MatchOver) return`。

| 入口 | 文件:行号 | 是否受闸门管 | 判定 | 依据 |
|---|---|---|---|---|
| `Demolition.OnDeath` | `Demolition.cs:1326` | **否** | **确认无害** | 三件事全是幂等清理/只读 intel 写入；无 AddScore、无 EndRound、无复活 |
| ├ `CancelObjectiveById` | `Demolition.cs:1026` | 否 | 无害 | 纯 Remove + 清 intel；`base.OnDeath` 已清过一遍 |
| ├ `_botStandOnBomb.Remove` | `Demolition.cs:1331` | 否 | 无害 | 字典 Remove |
| └ 持包者掉 C4 | `Demolition.cs:1334-1340` | 否 | 无害 | `Planted` 时整段跳过；字段消费者全是只读视图；下回合 `ResetBombIntel` 清 |
| `MatchMode.OnUnitDied`（Died 信号总入口） | `MatchMode.cs:347` | **否** | **无害**（爆破） | DiedAt 幂等、清标记幂等、`OnKilled` 爆破不覆写、事件只读 |
| **`TeamDeathmatch.OnKilled`** | `TeamDeathmatch.cs:301` | **否** | **确认有害（TDM，超范围）** | 无闸门 → 结束后比分照涨；紧邻的 `OnDeath:335` 有闸门，两者不一致 |
| `MatchMode.OnUnitDied → ClearObjectiveFlags` | `MatchMode.cs:362` | 否 | 无害 | 幂等 |
| `MatchMode.PublishKillEvent` | `MatchMode.cs:389` | 否 | 无害 | 只发事件；4 个订阅方全只读 |
| `MatchMode.NoteDamage`（regenNote） | `MatchMode.cs:485` | 否 | 无害 | 只记时间戳；读它的 `ApplyRegen` 在 `OnTick` 下游 |
| `MatchMode.PublishDamageEvent` | `MatchMode.cs:297` | 否 | 无害 | 只发事件 |
| `Demolition.OnObjectiveInterrupt`（Damaged hook） | `Demolition.cs:1314` | **否** | **确认无害** | 两个 progress 字典在 BeginRound/EndRound 都 Clear → 结束后恒 no-op |
| `MatchRunner.OnLocalDamaged` → `ApplyHitFlinch` | `MatchRunner.cs:1396` | 否 | 无害 | 只设减速计时 |
| `MatchRunner.OnLocalDied` → `ShowHitmarker` | `MatchRunner.cs:1402` | 否 | 无害 | 只喂 HUD 命中标记 |
| `PlayerController.HandleObjective` → `BeginPlant`/`BeginDefuse` | `PlayerController.cs:1053` | **否**（只受 `alive` 管） | **确认无害** | `BeginPlant:747` / `BeginDefuse:776` 首行 `_phase !=` 判据 |
| `Demolition.CanPlant` / `CanDefuse` | `Demolition.cs:715` / `:729` | 否 | 无害 | 各自首行 `_phase !=` 判据 |
| `Demolition.TickBombHandling`（捡/放 C4） | `Demolition.cs:640` | **是** | 无害 | `OnTick:430` 调用 → 受闸门管 |
| `BotBrain.TickPlantIntent` → `BeginObjective`/`TickObjective` | `BotBrain.cs:1094` | **否** | **确认无害** | `BeginObjective:820/:834` 两个分支都带 `_phase ==` 判据 |
| `BotBrain.TickDefuseIntent` | `BotBrain.cs:658` | 否 | 无害 | `if (!bomb.Planted) return`（:665） |
| `BotBrain.HandleDeath` | `BotBrain.cs:444` | 否 | 无害 | 已降级为"只置 Dead + 清导航"，不再 Respawn |
| **`Demolition.TickElimination`** | `Demolition.cs:1352` | 是（`OnTick` 下游） | **确认有害（F1）** | `RoundEnd` 期间直接 return → **决胜回合丢掉"怎么赢的"** |
| `Demolition.BeginRound` → `SpawnAllForRound` → `RespawnUnit` | `Demolition.cs:293` | **是** | **确认无害** | 爆破唯一"让人活过来"的路径，在 `OnTick` 下游 |
| `Demolition.CompletePlant` / `CompleteDefuse` / `Detonate` | `Demolition.cs:1064` / `:1113` / `:1150` | 是 | 无害 | 调用方全在 `TickLive`/`TickPlanted`/`TickObjectiveActors` 下游 |
| `MatchMode.RespawnUnit` | `MatchMode.cs:872` | **否**（基类明确不带，:868 有注释） | 无害（爆破） | 爆破只在 `SpawnAllForRound` 调它，那条在闸门内 |
| `TeamDeathmatch.OnDeath` | `TeamDeathmatch.cs:335` | **是**（本轮刚修） | 已修 | `if (MatchOver) return;` |
| `MatchRunner.FeedRespawnCountdown` | `MatchRunner.cs:2255` | 否 | 无害 | 只读倒计时喂 HUD；爆破显式喂 -1 |
| `MatchMode.ReconcileUnits` | `MatchMode.cs:523` | **否（在闸门之前）** | 无害 | 只 `RegisterUnit`；且必须在闸门前跑 |
| `ThrowableProjectile._PhysicsProcess → Detonate` | `ThrowableProjectile.cs:169` | **否** | 无害 | 只发 `BombExplodedEvent`；唯一订阅方只用 `Position` |
| `MatchRunner` 结算后 `ReloadCurrentScene`（4 秒） | `MatchRunner.cs:1224` | 否 | 无害 | 收尾动作 |
| `DamagePipeline.Apply` | `UnitBody.cs:86` | 否 | 无害 | `if (victim.State != Alive) return 0f`（:88） |
| `BeginRound` 的 `_damageHooks.Clear()` | `Demolition.cs:225` | 是 | **代码异味（低）** | 只清字典不退订，破坏 :1281 声明的纪律；建议直接删这一行 |
| `EndRound` 的 `outcome` 参数 | `Demolition.cs:563` / `:597` | — | **代码异味** | `_ = outcome;` —— 四个调用方传的原因全部作废 |
| `OnDeath` 的文档注释 | `Demolition.cs:1325` | — | **代码异味** | 谎报"并检查回合是否因全歼而结束" |

---

## 7. 给下一个接手的人

1. **爆破模式不需要往 `OnDeath` 里加 `if (MatchOver) return`。**
   它没有复活链，加了是无效保险，还会留下"这里曾有过 bug"的误导痕迹。
   爆破真正的闸门是 `_phase` 与 `bomb.Planted` ——
   每个外部入口（`CanPlant` / `BeginObjective` / `TickDefuseIntent`）都自带判据。
   **建议把这一句写进 PROJECT_MEMORY**，否则下一个人还会问同一个问题。
2. **真正该修的是 `TickElimination` 的 `RoundEnd → return`**（F1）。
   `EndRound:565` 已经有幂等守卫，说明作者预期过重复调用 ——
   把那个守卫用上，而不是用 `RoundEnd` 把判定掐死。
   **改之前先加探针**：确认决胜回合的 `PublishFeed` 里确实没有全歼那句
   （§BJ 的教训：粒度不够/没造出故障场景 = 等于没测）。
3. **TDM 的 `OnKilled`（`TeamDeathmatch.cs:301`）是这条链上最后一个没堵的口子。**
   上一轮修了"人不再站起来"，没修"比分不再涨"。
4. **三行删除就能清的异味**：`BeginRound:225` 的 `_damageHooks.Clear()`、
   `EndRound:597` 的 `_ = outcome;`（改成真用上）、
   `Demolition.cs:1325` 的谎报注释。
5. **计分板击杀/死亡恒 0** —— `Scoreboard` 不订阅 `KillEvent`，
   `NoteKill`（`Scoreboard.cs:196`）零调用方，
   尽管 `MatchMode.cs:370` 的注释和 ISSUES_LOG §BM 都说它订阅。
   数"谁订阅了 X"时必须 grep `Bus.` 的**实际引用**，不能信注释。