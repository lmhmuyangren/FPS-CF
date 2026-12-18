# 核查报告：`audit_damage_death.md` 的 A3 / A5

核查范围：只核查，**没有改任何源文件**，没有 build、没有跑 Godot、没有 git 操作。
本轮唯一新建文件就是本报告。

**核查方法**：全部用 `grep 函数名` 定位（不信报告行号 —— 本轮 `MatchMode.cs` 刚加过脱战闭包，
行号确实漂了：报告写 `MatchMode.cs:240-268`，实际是 `270-298`；报告写 `RespawnUnit` 在 733，
实际在 757）。每条给出"文件:行号 + 代码原文"，并区分
**「读代码觉得会这样」** 与 **「确认这条路径可达」**。

---

## 结论速览

| 条目 | 报告判断 | 我的判断 | 一句话 |
|---|---|---|---|
| **A3** 主结论（射手位置反推受害者） | 确认 | **确认，且可达** | 反推用的是射手眼睛，找的是"离射手最近的非射手活人"，与真受害者无关 |
| A3-(d) 附带（`SyncIntel` 不写 `Intel.Yaw`） | 确认 | **对本地玩家不成立（报告错）** | `PlayerController.SyncIntel` 每帧写 `intel.Yaw`，报告漏了这个同名方法 |
| A3 后果1（红弧根本不亮） | 确认可达 | **确认，但触发条件是报告说的反面** | 反推**偏向队友**；"不亮"发生在身边没队友时，不是"机器人成群"时 |
| A3 附带（受伤音效同漏） | 确认 | **确认** | `AudioBus.OnDamage` 同样按 `e.VictimUnitId` 过滤 |
| A3 附带（爆炸路没事） | 确认 | **确认** | 手雷/C4/油桶传爆心，那条确实贴着受害者 |
| **A5** 机器人复活不走 `RespawnUnit` | 可疑 | **确认（TDM）/ 不可达（爆破）** | 两条复活路径确实并行，`BotBrain.HandleDeath` 自己调 `Body.Respawn` |
| A5 (a) `DiedAt` 不复位 ⇒ 尸体叉 | 确认可达 | **不成立（报告错）** | `TickOffline` 每帧把 `State==Alive` 的 `DiedAt` 抹成 -1；`DrawCorpse` 还前置查 `State` |
| A5 (b) `CarriesBomb` 不复位 | 可疑 | **不可达** | 爆破模式机器人 `delay=-1` 不复活；回合复位走 `RespawnUnit` |
| A5 (c) `Reloading` 不复位 | 可疑 | **不可达（零写入方）** | 机器人的 `intel.Reloading` 全仓库**没有任何写入方**，本来就是默认 false |

**净结论**：A3 主体成立且该修；A5 的**三个具体后果全部不成立**，但"两条复活路径"这个结构问题真实存在。
报告里最危险的一条是 A3-(d) —— 它被写成"A3 修完红弧方向仍然是错的"，
如果照着它去改 `SyncIntel` 写 Yaw，会和本地玩家那条每帧写 Yaw 的代码打架。

---

## A3. `PublishDamageEvent` 用射手位置反推受害者

### (a) `SourcePosition` 真的是射手的眼睛吗 —— **是**

`src/Combat/WeaponInstance.cs:368-384`（`ApplyHit`）：

```csharp
var req = new DamageRequest
{
    AttackerUnitId = OwnerUnitId,
    ...
    SourcePosition = Cam != null ? Cam.GetAimOrigin() : Body != null ? Body.GlobalPosition : Vector3.Zero,
    IsExplosion = false,
    ...
};

var pipeline = DamagePipeline.Current;
if (pipeline != null) pipeline.Apply(in req, target);
else target.ApplyDamage(hit.RawDamage, headshot, OwnerUnitId, req.SourcePosition);
```

`Cam` 是射手自己的 `PlayerCamera`，`src/Player/PlayerCamera.cs:277-281`：

```csharp
public Vector3 GetAimOrigin()
{
    if (_camera != null) return _camera.GlobalPosition;
    return GlobalPosition;
}
```

`Cam` 归属确认过（`src/Player/PlayerController.cs:372` `s.Cam = Camera;`）。
**机器人**那一路也确认是射手的眼睛 —— `src/Game/MatchRunner.cs:1466-1498`
（`BotWeaponAdapter.FireAt`）在 `cam == null` 时临时造一个 `BotAimCamera`，
挂到 `_w.Body` 上，位置取 `BotPerception.EyeHeightOf(body)`
（`src/AI/BotPerception.cs:929-930`：`b.GlobalPosition + Vector3.Up * 1.60f`）。
这正是 §AS 修过的地方。**所以枪击/近战的 `SourcePosition` 都是射手自己。**

近战同理，`src/Combat/WeaponInstance.cs:411`：
```csharp
Vector3 origin = Cam != null ? Cam.GetAimOrigin() : Body.GlobalPosition + Vector3.Up * 1.5f;
```
第 454 行 `SourcePosition = origin`。

爆炸那几条确实是爆心，报告的判断对：
`src/Combat/ThrowableProjectile.cs:236` `SourcePosition = center`、
`src/Modes/Demolition.cs:1208` 同、`src/World/DestructibleProp.cs` 同。

### (b) 反推真的靠"最近距离"吗 —— **是**

`src/Modes/MatchMode.cs:270-298`（报告写 240-268，行号已漂）：

```csharp
private void PublishDamageEvent(float amount, bool headshot, Vector3 fromPos, int attackerId)
{
    var bus = GameSession.Instance?.Bus;
    if (bus == null) return;

    // 本回调只知道攻击者 id, 受害者要从来源位置反推:
    // 受击瞬间"离伤害来源最近的那个不是攻击者的单位"就是被打的人。
    // 这比给 ApplyDamage 再加一个 victimId 参数更省事, 也够准 ——
    // 因为弹道命中时来源点必然贴着受害者。
    UnitBody? victim = null;
    float bestDist = float.MaxValue;
    foreach (var cand in _units)
    {
        if (cand == null || cand.UnitId == attackerId) continue;
        if (cand.State != Core.UnitState.Alive) continue;
        float d = cand.GlobalPosition.DistanceTo(fromPos);
        if (d < bestDist) { bestDist = d; victim = cand; }
    }
    if (victim == null) return;
```

注释里"来源点必然贴着受害者"这句**确实是错的**，与 (a) 的 (a) 结论直接矛盾。
循环只排除 `attackerId` 和非 Alive，**没有排除队友**，也没有任何"是不是被打的人"的判据。

订阅点 `src/Modes/MatchMode.cs:193` `u.Damaged += OnUnitDamagedEvent;`
→ `:257-262` `OnUnitDamagedEvent` → `:261` `PublishDamageEvent(amount, headshot, fromPos, attackerId)`。
**受害者的 id 在这条链上一路都没传进来**，确认。

### (c) 玩家实际会看到什么

`src/UI/DamageIndicator.cs:217-235`：

```csharp
private void OnDamage(DamageEvent e)
{
    if (e.VictimUnitId != _localUnitId) return;
    ...
    float worldYaw = AngleToward(e.SourcePosition, victim);
    float relative = worldYaw - victim.Yaw;
    relative = NormalizeAngle(relative);
    ...
    PushArc(relative, severity, e.Headshot);
}
```

`AngleToward`（同文件 242-248）算的是"从 `e.SourcePosition` 指向受害者 intel 位置"的角。

**这里我要纠正报告的一处方向性错误。** 报告说"红弧根本不亮在机器人成群推进时必然发生，
因为射手身边最近的是另一个敌人"。实际推理是反的：

- `fromPos` = 射手位置，射手是**受害者队伍的敌人**；
- 反推在**全体 `_units`** 里找离射手最近的人，而射手身边最近的人
  **大概率是射手自己的队友**（同队一起推进/架点）——报告自己也提到 §AS 实测
  "两个机器人贴到 4.7m 内持续 25 秒"，那就是**同队**贴在一起；
- 所以错判 id 的最常见取值是**射手的队友**，不是另一个敌人。

后果修正为：

1. **红弧不亮**（高频）：错判成射手的某个队友 ⇒ `e.VictimUnitId != _localUnitId` ⇒ 第 219 行 `return`。
   **触发条件比报告说的更宽松**：不需要"身边有别的敌人"，
   只需要"身边有队友"（默认阵型下几乎恒成立），或者身边没有任何非射手活人（那会走 `victim == null` 静默 return）。
2. **红弧亮但方向可能错**：只有当离射手最近的非射手活人**恰好是本地玩家自己**时 id 才对
   （1v1、或敌人彻底分散）。此时 `worldYaw` 是对的（弹道就在那来的）。

顺带，报告提到的**受伤音效同漏**成立：`src/Audio/AudioBus.cs:449-456`

```csharp
private void OnDamage(DamageEvent e)
{
    // 只有 "我被打" 才响。别人挨打与我无关。
    if (!IsLocalUnit(e.VictimUnitId)) return;
```

`IsLocalUnit`（695-704）就是 `unitId == LocalUnitId()`。同一个错 id ⇒ 同一条漏。

**爆炸路不一致**也成立：手雷/C4/油桶传爆心，反推会命中真正被炸的人，
所以"被手雷炸有提示、被子弹打没有"这个不一致确实会出现在玩家面前。

### (d) `SyncIntel()` 不写 `Intel.Yaw` —— **对本地玩家这条不成立**

报告说 `Intel.Yaw` 只在 `UnitBody.Respawn` 和 `MatchMode.RespawnUnit` 里被写，
`UnitBody.SyncIntel()` 不写，所以"玩家复活后转个身，红弧指向整体偏掉他转过的角度"。

`UnitBody.SyncIntel` 确实不写 Yaw（`src/Combat/UnitBody.cs:390-405`，全文核过，
只写 PosX/Y/Z、Health01、Armor01、Team、State）。**但仓库里有第二个同名方法**，
报告漏了它 —— `src/Player/PlayerController.cs:1113-1123`：

```csharp
private void SyncIntel(UnitBody body)
{
    var intel = body.Intel;
    if (intel == null) return;

    var cam = Camera;
    if (cam != null)
    {
        intel.Yaw = Mathf.DegToRad(cam.YawDeg);
        intel.Pitch = Mathf.DegToRad(cam.PitchDeg);
    }
    ...
}
```

它每帧都跑 —— `src/Player/PlayerController.cs:509`（暂停分支）和 `:545`（正常分支），
两处都在 `_Process` 主流程里无条件调用。

所以**本地玩家的 `Intel.Yaw` 是每帧跟相机走的**，"红弧方向整体偏掉"这个后果**构造不出来**。

`grep -rn "\.Yaw = "` 的全部写点（这是判据，不是行号）：

| 位置 | 谁 | 频率 |
|---|---|---|
| `PlayerController.cs:1121` | **本地玩家** | **每帧**（`_Process` 两条分支） |
| `UnitBody.cs:374` | 所有单位 | 只在 `Respawn` |
| `MatchMode.cs:769` | 走 `RespawnUnit` 的 | 只在复活 |
| `SnapshotMerger.cs:297/621`、`NetContracts.cs:561` | 联机路径 | 本机不跑 |

**机器人**才是 Yaw 真正不更新的那一类：`BotBrain` 把朝向写进 `body.ReportMotion(speed01, _yaw, ...)`
（`src/AI/BotBrain.cs:1331`），而 `ReportMotion` 只写 `MoveYawRad`
（`UnitBody.cs:384`），`SyncIntel` 不写 `Intel.Yaw` ⇒
**机器人的 `Intel.Yaw` 只在复活那一刻写一次，之后整局不变。**

这一条影响的是 `MapDrawLayers.DrawSightedUnit` 的朝向箭头
（`src/MapUI/MapDrawLayers.cs:204` `MapTheme.DrawUnitArrow(..., u.Yaw, ...)`），
**不影响受击红弧**（红弧只读本地玩家的 Yaw）。
所以报告把这条挂成"A3 的必修配套项"是挂错了对象 —— 它是**雷达箭头**的独立缺陷。

### A3 可达性

**确认这条路径可达。** 任何一次枪击/近战命中都走 `ApplyHit` → `pipeline.Apply`（§BA 已接上）
→ `victim.ApplyDamage` → `UnitBody.ApplyDamage:334` `Damaged?.Invoke(...)` → `MatchMode:193` 订阅
→ `PublishDamageEvent` → `DamageIndicator.OnDamage`。整条链每一环都在，无一环空转。

"红弧不亮"在默认阵型下是**高频**而非偶发；"红弧方向对"只在 id 恰好蒙对时出现。

**报告的修法建议我认同**（把 `u` 闭包进 `OnUnitDamagedEvent`，删掉整个反推循环）——
`MatchMode.cs:193` 的订阅确实是在具体 `UnitBody` 上做的，
而同文件 `:212-216` 本轮 §BD 已经用**同样的闭包手法**给 `NoteDamage` 修过一次，
证明这个手法在本仓库行得通：

```csharp
int uid = u.UnitId;
Action<float, bool, Vector3, int> regenNote =
    (amount, headshot, fromPos, attackerId) => NoteDamage(uid, amount);
u.Damaged += regenNote;
_regenNotes[u.UnitId] = regenNote;
```

**但报告"A3 修完红弧方向仍然是错的"那句要撤回** —— 方向本来就对，
`Intel.Yaw` 对本地玩家是每帧准的。修完 A3 之后红弧应该直接正确。

---

## A5. 复活链路上的状态残留

### (a) 机器人复活真的不走 `RespawnUnit` 吗 —— **TDM 走，但不止一条；爆破不走**

两条路径都确认存在：

**路径 1（模式层）** `src/Modes/MatchMode.cs:757-779`：
```csharp
protected Vector3 RespawnUnit(UnitBody u, Vector3? avoidNear = null)
{
    ...
    u.Respawn(pos, yaw);
    var intel = State.GetOrCreate(u.UnitId);
    ClearObjectiveFlags(intel);
    intel.DiedAt = -1f;
    intel.Reloading = false;
    intel.Yaw = yaw;
    _lastDamageAt.Remove(u.UnitId);
```
TDM 的入队点在 `src/Modes/TeamDeathmatch.cs:304`（`OnDeath` 里 `_respawnTimers[u.UnitId] = RespawnDelay;`），
消费点在 `:137-149`（`TickRespawns` → `:144` `RespawnUnit(u, prev)`），
而 `TickRespawns` 由 `OnTick`（`:97`）每帧调，`OnTick` 由 `MatchMode.Tick:162` 调，
`Tick` 由 `MatchRunner._Process:1919` 调。**对机器人同样生效** —— `OnDeath` 里没有单位类型过滤。

**路径 2（AI 层）** `src/AI/BotBrain.cs:447-472`：
```csharp
private void HandleDeath(float dt)
{
    ...
    float delay = ModeId == "demolition" ? -1f : _respawnDelay;
    if (delay < 0f) return;

    _respawnTimer -= dt;
    if (_respawnTimer > 0f) return;

    Vector3 pos = PickSafeSpawn();
    float yaw = FaceTowardMapCenter(pos);
    Body!.Respawn(pos, yaw);

    _respawnTimer = 0f;
    Spawn(Role, pos);
```
由 `BotBrain._Process:421-425` 驱动。**确实不碰 `intel`** ——
`grep -c "Intel\.\|intel\." src/AI/BotBrain.cs` = **0**，整个 AI 目录零 intel 写入。

**所以两条路径在 TDM 下同时武装**：
- `BotBrain._respawnDelay` 默认 3.0（`BotBrain.cs:171`），配置 `respawn_delay_team: 3.0`（`config_global.yaml:11`）；
- `Cfg.Match.TdmRespawnDelay` = `tdm_respawn_delay: 3.0`（`config_global.yaml:77`）。

**两边都是 3 秒**。谁先跑取决于 `_Process` 的树序（`BotBrain` 与 `MatchRunner` 的相对顺序），
我没有实测，所以**"哪条实际赢"标记为未确认**。但**两条路径都存在且都能到达**是确认的
—— 这正是 §BE 遗留里记的"`MatchMode` 与 `MatchRunner` 两套复活系统并行"的第三个实例。

爆破模式下 `BotBrain.cs:458` 的 `delay = -1f` 让 `HandleDeath` 直接 return，
机器人不由 AI 层复活；回合复位走 `src/Modes/Demolition.cs:307` `prev = RespawnUnit(u, prev)`。

### (b) 那几个字段真的没复位吗 —— **字段确实没复位，但后果全部不成立**

字段层面报告说对了：`BotBrain.HandleDeath` 不写 `intel`，
`UnitBody.Respawn`（`src/Combat/UnitBody.cs:355-378`）只写
`State/Health01/Armor01/PosX/Y/Z/Yaw`，**不写 `DiedAt` / `CarriesBomb` / `Reloading`**。
`Intel.DiedAt` 在死时被写两处：`UnitBody.cs:349` 和 `MatchMode.cs:313-314`。

**但报告推出的"尸体叉继续画"不成立，有两道独立的闸：**

**闸 1 —— `DrawCorpse` 的前置条件是 `State == Dead`，不是只看 `DiedAt`。**
`src/MapUI/MapDrawLayers.cs:149-154`：

```csharp
// --- 已阵亡: 画淡出的 X。尸体不是情报优势, 不做敌情裁决 ---
if (u.State == UnitState.Dead || u.State == UnitState.Spectating)
{
    DrawCorpse(ci, p, u, now, corpseFadeSeconds);
    continue;
}
```

`DrawCorpse`（`:182-194`）**只从这个分支被调用**（`:152` 是唯一调用点，`grep DrawCorpse` 核过）。
单位一复活，`UnitBody.Respawn:360` 就写 `State = UnitState.Alive`、`:368` 写 `Intel.State = Alive`、
`:377` 调 `SyncIntel()` → `i.State = State`（`:402`）。
雷达每帧读的是 `intel.State`，所以复活后**根本走不进 `DrawCorpse`**。

报告说"`DrawCorpse` 只看 `DiedAt`，不看 `State`（`MapDrawLayers.cs:183-188`）"——
**这句错**：`:185` 的 `DiedAt` 只是**取时间戳**，`State` 的判断在**调用方** `:150`，
而报告只读了被调用方那几行。这正是任务书里 §AQ 提醒过的"`LastUpdateReal` 只是兜底分支"的同一处代码。

**闸 2 —— 就算能走到，`DiedAt` 也早被抹成 -1 了。**
`src/Net/SnapshotMerger.cs:689-702`：

```csharp
public void TickOffline(RuntimeState state)
{
    if (state == null) return;

    double now = LocalNow;
    foreach (var kv in state.Units)
    {
        var intel = kv.Value;
        intel.LastUpdateReal = (float)now;
        if (intel.State == UnitState.Alive) intel.DiedAt = -1f;
    }
```

由 `src/Game/MatchRunner.cs:1912` `_merger?.TickOffline(state);` **每帧无条件调用**，
而 `_merger` 是"总是建"（`MatchRunner.cs:799`，注释明说"总是建: SnapshotMerger / LagCompensation / AntiCheatHooks"）。
且它在 `:1912` 的位置**早于** `:1919` 的模式 Tick。

单位复活的那一帧 `intel.State` 已经是 `Alive`（`UnitBody.Respawn` 在同一帧内就写了），
所以这一行会把 `DiedAt` 抹成 -1。即使某帧次序让 `BotBrain` 抢先复活，
下一帧 `TickOffline` 也会抹掉。**"复活后头顶继续画尸体叉"构造不出来。**

**`CarriesBomb` 残留：不可达。**
爆破模式下机器人不由 AI 层复活（`BotBrain.cs:458` `delay = -1f` 直接 return），
回合复位走 `RespawnUnit` → `ClearObjectiveFlags` → `MatchMode.cs:413` `intel.CarriesBomb = false;`。
报告自己也标了"可达性存疑"，**这里给出确定答案：不可达**。

**`Reloading` 残留：不可达，而且原因比报告想的更彻底。**
`grep -rn "Reloading" src/` 的全部写点：

| 位置 | 覆盖谁 |
|---|---|
| `PlayerController.cs:1126` `intel.Reloading = cur.IsReloading;` | **只有本地玩家**，每帧 |
| `SnapshotMerger.cs:316` | 联机路径 |
| `MatchMode.cs:768` `intel.Reloading = false;` | 走 `RespawnUnit` 的 |

**机器人的 `intel.Reloading` 全仓库没有任何写入方** —— 它从创建到销毁恒为默认值 `false`
（`src/Core/RuntimeState.cs:148` `public bool Reloading;`）。
所以"机器人死在换弹中、复活后仍显示正在换弹"这个场景**连"死在换弹中"都记录不下来**。
报告标"可疑"，实际是**不可达**。

### A5 可达性小结

- **"机器人复活不走 `RespawnUnit`"**：TDM 下**确认**两条路径并行（谁赢未实测）；爆破下机器人确实只走 `RespawnUnit`。
- **"三个字段不复位"**：**确认**（`BotBrain` 零 intel 写入）。
- **"复活的机器人头顶继续画尸体叉"**：**不成立** —— `State == Dead` 前置闸门 + `TickOffline` 每帧抹 `DiedAt`，两道闸独立。
- **"携包标记残留"**：**不可达**。
- **"换弹残留"**：**不可达**（机器人侧零写入方）。

A5 剩下的真实价值是**结构性的**，不是症状级的：`UnitBody.Respawn` 已经把
`Intel.State/Health01/Armor01/PosX/Y/Z/Yaw` 写了，却漏了 `DiedAt/CarriesBomb/Reloading/PerformingObjective`，
于是"intel 清理"的责任散在 `RespawnUnit`（模式层）和 `TickOffline`（网络层）两处，
而 AI 层的复活路径谁都不覆盖。目前**恰好**被两道兜底闸掩盖，
一旦哪天道具/回合逻辑让 `CarriesBomb` 在 AI 复活路径上也变得可达，就会立刻显形。
这值得修，但**不该按"玩家看得见尸体叉"来排优先级**。

---

## 给主智能体的三条判断

1. **A3 该修，而且修法有先例。** `MatchMode.cs:212-216` 本轮 §BD 刚用闭包给 `NoteDamage`
   做过同一件事，照抄即可；反推循环（`MatchMode.cs:279-288`）可以整段删掉。
2. **报告里 A3-(d) 那条"A3 修完红弧仍然是错的"必须撤回**，否则会诱导去改
   `UnitBody.SyncIntel` 写 Yaw —— 那会和 `PlayerController.cs:1121` 的每帧写打架，
   把本地玩家的 Yaw 变成两个写入方抢同一个字段。
   顺带发现一个**报告没提到的真缺陷**：机器人的 `Intel.Yaw` 整局不更新
   （`BotBrain.cs:1331` 只写 `MoveYawRad`），雷达朝向箭头对机器人是**死箭头**。
3. **A5 从"可见但不致命的 bug"降级为"结构性隐患"。** 三个具体症状一个都不成立，
   报告把 `DrawCorpse` 的调用方闸门漏看了（只读了被调用方 `:182-194`）。
   这是 §AQ 那类"读了半个函数就下结论"的形态，值得记进 ISSUES_LOG。

## 核查过程中被推翻的报告原文（逐条留痕）

| 报告原文 | 实际 | 判据 |
|---|---|---|
| "`SyncIntel()` 根本不写 Yaw …… 红弧指向整体偏掉他转过的角度" | 本地玩家每帧写；偏不掉 | `PlayerController.cs:1121` + `:509/:545` 每帧调用 |
| "红弧根本不亮……机器人成群推进时必然发生（射手身边最近的是另一个敌人）" | 不亮的条件更宽；错判 id 偏向**队友** | `MatchMode.cs:281-287` 循环不排除同队 |
| "`DrawCorpse` 只看 `DiedAt`，不看 `State`" | 调用方前置查 `State == Dead` | `MapDrawLayers.cs:150` 是唯一调用点 `:152` |
| "复活后 `DiedAt` 仍是被杀那一刻的时间戳" | 复活下一帧被抹成 -1 | `SnapshotMerger.cs:700` + `MatchRunner.cs:1912` 每帧 |
| "携包残留：可疑" | 不可达 | `BotBrain.cs:458` delay=-1；`Demolition.cs:307` 走 `RespawnUnit` |
| "换弹残留：可疑" | 不可达 | 机器人 `intel.Reloading` 零写入方 |