# 伤害与死亡链路 —— 兜底/降级路径审查

审查范围（只读，未改动任何源文件）：

- `src/Combat/UnitBody.cs`（含 `DamagePipeline`）
- `src/Combat/HitscanResolver.cs`（含 `Ballistics` / `SurfaceProbe` / `HitscanResolver`）
- `src/Modes/MatchMode.cs`
- 为判断"这条路径当前可达吗"，只读地跟了这些调用方：
  `src/Combat/WeaponInstance.cs`、`src/Modes/TeamDeathmatch.cs`、`src/AI/BotBrain.cs`、
  `src/Game/MatchRunner.cs`、`src/World/DestructibleProp.cs`、`src/Combat/ThrowableProjectile.cs`、
  `src/UI/DamageIndicator.cs`、`src/Audio/AudioBus.cs`、`data/*.yaml`、`scenes/units/unit.tscn`、
  `project.godot`。

没有 build、没有跑 Godot、没有 git 操作、没有改 `project.godot`。

---

## 摘要（按严重度排序）

| # | 一句话 | 类别 | 置信度 |
|---|---|---|---|
| A1 | `DamagePipeline` **从来没有被实例化过**，`Current` 恒为 null —— 爆头倍率、护甲、背刺、穿透保留率四套数值规则全部没跑，全部走"直接扣血"兜底 | 2 / 4 | **确认** |
| A2 | `NoteDamage` **零调用方**，脱战回血因此变成"开局 6 秒后无条件回满"，永远不看有没有在挨打 | 3 / 4 | **确认** |
| A3 | `MatchMode.PublishDamageEvent` 用"离伤害来源最近的活人"反推受害者，注释说"必然贴着受害者"，但传进去的 `SourcePosition` 是**射手**的位置 | 1 / 2 | **确认** |
| A4 | `Apply()` 对已死/出生保护中的目标**照样扣护甲**，返回 0 却已改状态；`ConsumeSpawnProtection` 只有开火一条路 | 2 | **确认** |
| A5 | `Respawn()` 不复位 `_respawnTimer` / `HandleDeath` 的死亡态残留；`RespawnUnit` 也不复位武器 | 3 | 可疑 |
| A6 | `CheckOutOfWorld` 里 `_lastSafePos == Vector3.Zero` 的兜底：`VoidFalls++` 已经加了，然后静默 return | 4 | 不可达 |

---

## A1. `DamagePipeline.Current` 恒为 null —— 整个伤害管线从未存在（确认）

### 代码原文

`src/Combat/UnitBody.cs:73-83`：

```csharp
public override void _EnterTree()
{
    base._EnterTree();
    Current = this;
}
```

`Current = this` 只在 `_EnterTree` 里发生 —— 也就是说**必须有人把一个 `DamagePipeline`
节点挂进场景树**，它才会变成单例。

而全仓库搜 `DamagePipeline`（含 `.cs` / `.tscn` / `.godot` / `.yaml`），命中的文件只有：

```
./docs/DESIGN.md
./docs/PROJECT_MEMORY.md
./src/Combat/HitscanResolver.cs      ← 只是注释
./src/Combat/ThrowableProjectile.cs  ← 只读 Current
./src/Combat/UnitBody.cs             ← 定义
./src/Combat/WeaponInstance.cs       ← 只读 Current
./src/Modes/Demolition.cs            ← 只读 Current
./src/World/DestructibleProp.cs      ← 只读 Current
./tests/NetContractsSmoke/Stubs.cs   ← 只是注释
```

**没有任何 `new DamagePipeline`，没有任何场景文件挂它。**
`scenes/match.tscn` 的全部节点是 `Match` / `WorldRoot` / `UnitRoot` /
`DirectionalLight3D` / `WorldEnvironment` / `HudLayer` / `HudRoot` / `RadarHost` /
`TacticalMapHost`；`project.godot` 的 `[autoload]` 段是**空的**。
`MatchRunner` 里那一串 `AddChild(...)`（HitboxProbe / whProbe / trajProbe / merger /
lag / mode / hud / radar）也没有一个建管线。

所以四个调用点全部走 `else` 兜底分支：

`src/Combat/WeaponInstance.cs:382-384`：

```csharp
var pipeline = DamagePipeline.Current;
if (pipeline != null) pipeline.Apply(in req, target);
else target.ApplyDamage(hit.RawDamage, headshot, OwnerUnitId, req.SourcePosition);
```

同样的 `if (pipeline != null) ... else ...` 形态在
`WeaponInstance.cs:460-462`（近战）、`ThrowableProjectile.cs:242-244`、
`Demolition.cs:1197-1218`（C4）、`DestructibleProp.cs:132/152-154`（油桶）共 5 处。

### 玩家会看到/感觉到什么

1. **爆头几乎没意义。** `data/weapons.yaml` 给每把枪配了 `headshot_mult`
   （步枪 3.4 / 3.2 / 2.8 / 2.6 / 3.0 / 2.9，霰弹 2.0，手枪 1.6）。
   爆头本来应该 3 倍伤害，实际跑的是 `req.Headshot` 只影响**播报里的"◈爆头"字样**和
   `AudioBus` 的那声高频 ding（`AudioBus.cs:443`），**伤害一点没变**。
   打头 = 打胸 = 一样的血，玩家很快会学会"瞄头没有奖励"，
   于是"爆头机制存在"这件事变成纯粹的 UI 撒谎。
   `AntiCheatHooks` 里那套按 `WeaponBaseDamage × HeadshotMult` 推伤害上限的逻辑
   （`AntiCheatHooks.cs:432`）也永远碰不到实际伤害 —— 上限比真实值高 3 倍，等于不设限。

2. **护甲条永远是满的。** 单位一出生 `Armor = MaxArmor = 100`
   （`UnitBody.cs:132/171-172`），唯一扣护甲的代码在 `DamagePipeline.Apply` 里
   （`UnitBody.cs:95-101`）。管线不跑 ⇒ 护甲一次都不掉 ⇒
   HUD 那根蓝条（`HudRoot.cs:564-569`，"护甲 100"）**从头到尾一动不动**，
   玩家会以为它是个装饰或者坏了。
   `data/config_global.yaml:10` 的 `armor_cap_per_hit: 0.5`、
   `GameConfig.ArmorCapPerHit`（`GameConfig.cs:85/119`）全部读进内存但没人用。

3. **近战背刺不存在。** `WeaponInstance.TryMelee` 老老实实算了
   `IsBackstab`，塞进 `req.Backstab`，然后 `DamagePipeline` 里那句
   `if (req.Backstab) dmg *= 2.2f;`（`UnitBody.cs:92`）永远不执行。
   从背后偷袭和正面砍一刀伤害完全一样。

4. **穿透不掉伤害。** `HitscanResolver.PenetrationRetention()`（`HitscanResolver.cs:53`）
   **全仓库零调用方** —— `Ballistics` 的类注释第 4 条写着
   "能则扣伤害后继续射线（最多 3 次）"，但 `Resolve` 的穿透循环里
   只有 `remaining -= ...` 和 `penetrations++`，
   **没有任何一处按穿透次数打折伤害**（`HitscanResolver.cs:300-317`）。
   穿两层木箱打到人 = 完全没穿透，伤害与直接命中一模一样。
   数据表里的 `penetration`（42/55/88/22/18/40/0/0）只用来判"能不能穿"，
   "穿过去掉多少"这套设计整体没接线。

5. **`docs/DESIGN.md:465-467` 写的"伤害结算（唯一入口）"根本不存在。**
   这是 `UnitBody` 文件头注释里反复承诺的
   "玩家与机器人共用同一条结算路径，保证数值规则完全一致" ——
   它现在恰好一致：因为两边都绕过管线。

### 建议改法（未动手）

- 最小改动：在 `MatchRunner` 装配阶段（`SetupHud` 附近，或其它 `_EnterTree` 已确定跑过的地方）
  加一行把管线挂进树，例如
  `AddChild(new Combat.DamagePipeline { Name = "DamagePipeline" });`，
  并让它读 `Cfg`（`ArmorCapPerHit` ← `config_global.yaml` 的 `armor_cap_per_hit`，
  `ArmorAbsorbRatio` 目前**没有任何配置项**，要么补一个 yaml key 要么明确写死）。
- 同时补一条 `VerifyAssembly` 级断言：**开局第一枪之后必须能观测到
  `unit.Armor < MaxArmor` 或 `Health` 掉得比 `hit.RawDamage` 多**。
  §8.33 的教训就是"自检要自检" —— 这条断言要能区分
  "管线没接上" 和 "管线接上了但这局没人挨打"，
  所以判据应该是**探针级**的（临时对哨兵单位打一发，量 `Armor01` 有没有降），
  而不是"整场有没有人掉护甲"。
- 修完 A1 之后 `PenetrationRetention` 要不要真接进 `Resolve` 是个独立决定 ——
  接了会让"穿木箱偷人"变弱，属于手感改动，建议单独一轮，不要和 A1 混在一起。

### 可达性

**确认可达，而且是 100% 可达**：这不是"某条边缘分支"，
而是**每一次伤害结算**都走的默认路径。任何一次开火、任何一次油桶爆炸都会命中它。
构造场景不需要任何条件：进游戏，打自己人一发，看护甲条 —— 不会动。

---

## A2. `NoteDamage` 零调用方 —— 脱战回血变成"无条件回满"（确认）

### 代码原文

`src/Modes/MatchMode.cs:397-401`：

```csharp
public void NoteDamage(int unitId, float amount)
{
    if (amount <= 0f) return;
    _lastDamageAt[unitId] = SimTime;
}
```

全仓库搜 `NoteDamage`，命中 3 处，**全部在 `MatchMode.cs` 内部，全是注释或定义本身**：

```
src/Modes/MatchMode.cs:223   /// <see cref="NoteDamage"/> ...
src/Modes/MatchMode.cs:225   /// ... 计时存储走 <see cref="NoteDamage"/>
src/Modes/MatchMode.cs:397   public void NoteDamage(...)   ← 定义
```

`MatchMode.cs:221-225` 的注释把这个断链写得很清楚：

```csharp
/// <para><c>UnitBody.Damaged</c> 的签名是 (amount, headshot) —— **不带 sender**,
/// 所以无法从回调本身知道是谁在挨打。归属由伤害管线在结算时通过
/// <see cref="NoteDamage"/> 显式给出 (它同时握着 attacker 与 victim)。</para>
```

但 `OnUnitDamagedEvent`（`MatchMode.cs:227-232`）—— 真正挂在
`u.Damaged +=` 上的那个回调（`MatchMode.cs:193`）—— **没调 `NoteDamage`**：

```csharp
protected virtual void OnUnitDamagedEvent(float amount, bool headshot, Vector3 fromPos, int attackerId)
{
    _ = amount; _ = headshot; _ = fromPos; _ = attackerId;
    PublishDamageEvent(amount, headshot, fromPos, attackerId);
}
```

四个参数全部丢弃（`_ = `），一个都没存。
而注释点名的那个"该负责调 `NoteDamage` 的人"就是 A1 里那个从没被实例化的 `DamagePipeline`。
**两个 bug 是同一个根因的两半**：管线不存在 ⇒ 没人知道受害者是谁 ⇒
没人调 `NoteDamage` ⇒ `_lastDamageAt` 永远是空字典。

### 玩家会看到/感觉到什么

`ApplyRegen`（`MatchMode.cs:411-423`）：

```csharp
float last = LastDamageAt(u.UnitId);
if (last < 0f) last = -Cfg.Player.HealthRegenDelay;   // 开局即视为"已脱战"
if (SimTime - last < Cfg.Player.HealthRegenDelay) return false;
```

`LastDamageAt` 恒返回 `-1`（字典从没被写过），所以 `last` 恒被设成
`-HealthRegenDelay` = `-6.0`，于是 `SimTime - last` = `SimTime + 6` **恒大于 6.0**。

结果：`data/config_global.yaml:47-48` 配的
`health_regen_delay: 6.0` / `health_regen_rate: 22.0`
**退化成了"没有任何条件、每秒 22 点、永远在回"**。

具体到玩家：被两个机器人压着打，掉到 20 血，
本来应该"躲开 6 秒才开始回"，实际是**站在原地持续被 22/s 地回**
（步枪伤害约 30/发，机器人射速远高于 0.75 发/秒），
于是变成"打不死也秒不掉"的橡皮泥对枪 —— 玩家会觉得
"我明明被打得很惨但血一直往上爬，对面也是"，
交火时长被拉长成消耗战，**快节奏对抗的设计目标（§UnitBody 那段出生保护注释里写的）被抵消**。
`TeamDeathmatch.TickRegen`（`TeamDeathmatch.cs:155-166`）每帧对**所有**活单位调它，
所以 14 个单位全都在偷偷回血。

### 建议改法（未动手）

- 根因在 A1。管线接上后，`DamagePipeline.Apply` 里（它同时握着 `req.AttackerUnitId`
  与 `victim`）调 `NoteDamage(victim.UnitId, dmg)`；
  但 `DamagePipeline` 拿不到 `MatchMode` 实例，需要在管线里存一个
  `MatchMode` 引用，或者让 `MatchMode` 订阅 `UnitBody.Damaged` 时
  **从 `PublishDamageEvent` 里已经反推出来的那个 `victim`** 调 `NoteDamage(victim.UnitId, amount)`
  —— 后者不用改管线，改动更小，且和 A3 一起修最自然。
- 无论怎么修，**给 `_lastDamageAt` 加一个"从未被写入过"的运行期告警**：
  开局 30 秒后如果这个字典还是空的，打一条 `GD.PrintErr`。
  这是 §8.33 的纪律 —— 否则修完之后"没人受伤"和"还是没人调 NoteDamage"
  在日志里长得一模一样。

### 可达性

**确认可达**。`TeamDeathmatch.TickRegen` 在 `OnTick` 里每帧无条件跑
（`TeamDeathmatch.cs:101`），只要 `Cfg.Player.HealthRegenRate > 0`（配置里是 22.0）就生效。
不需要任何特殊场景。

---

## A3. `PublishDamageEvent` 用射手位置反推受害者 —— 受击方向指示器指向错人（确认）

### 代码原文

`src/Modes/MatchMode.cs:240-268`，注释是：

```csharp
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

**"来源点必然贴着受害者"这句是错的。** `fromPos` 一路来自
`req.SourcePosition`，而 `req.SourcePosition` 是**射手**的位置：

`src/Combat/WeaponInstance.cs:376`：

```csharp
SourcePosition = Cam != null ? Cam.GetAimOrigin() : Body != null ? Body.GlobalPosition : Vector3.Zero,
```

`Cam.GetAimOrigin()` 是射手的眼睛（§AS 修完之后确实是射手的，不是目标的）。
`ThrowableProjectile` / `Demolition` / `DestructibleProp` 传的是爆炸中心，那几种确实贴着受害者。
**枪击这一条（占伤害的绝大多数）传的是开枪的人。**

于是这个循环找的是"**离射手最近的、不是射手的、还活着的单位**" ——
也就是**射手身边的友军或者最近的敌人**，跟真正挨打的那个人没有任何关系。

### 玩家会看到/感觉到什么

`DamageIndicator.OnDamage`（`src/UI/DamageIndicator.cs:217-238`）拿到这个错 id 之后：

```csharp
if (e.VictimUnitId != _localUnitId) return;
...
float worldYaw = AngleToward(e.SourcePosition, victim);
float relative = worldYaw - victim.Yaw;
```

两种可见后果，都是**确认可达**的：

1. **本地玩家被打，红弧根本不亮。**
   如果射手身边最近的是另一个敌人（很常见 —— 机器人是成群推进的，
   §AS 的探针实测"贴到 4.7m 内持续 25 秒"就是多个机器人挤在一起），
   那个 id 不是 `_localUnitId`，第 219 行直接 `return`。
   玩家**被打了但屏幕上什么方向提示都没有** ——
   只能靠听声辨位。而"受击方向指示器"这个功能的注释
   （`MatchMode.cs:236-238`）明确说它是为了避免"受击指示器永远不会亮"才加的桥 ——
   现在它在多数情况下**又不会亮了**，只是原因从"没人搭桥"变成了"搭的桥接错了人"。

2. **本地玩家被打，红弧亮在错误的方向。**
   如果射手的最近的非射手活单位恰好是本地玩家自己（比如 1v1，
   或者两个敌人拉开距离），那 id 对了，但：
   `AngleToward(e.SourcePosition, victim)` 算的是"从射手指向玩家"的角 ——
   这个方向**恰好是对的**（弹道就是从那来的）。
   然而 `victim.Yaw` 用的是 `UnitIntel.Yaw`，而 `Intel.Yaw` 只在
   `Respawn` 里被写（`UnitBody.cs:374`）和 `RespawnUnit` 里被写（`MatchMode.cs:733`），
   **`SyncIntel()` 根本不写 Yaw**（`UnitBody.cs:390-405` 里没有 Yaw）。
   所以相对角 = `正确弹道角 - 复活那一刻的朝向`。
   玩家复活后转个身，红弧指向就**整体偏掉他转过的角度** ——
   从背后被打，红弧显示在正面。

   顺带：`AudioBus.OnDamage`（`AudioBus.cs:449-456`）也用
   `e.VictimUnitId` 做 `IsLocalUnit` 过滤，所以**同理会漏掉"我被机器人打"的受伤音效**，
   只在对面的机器人互相离得远、身边没人时才响。

3. **爆炸/油桶那几条路没事**（`SourcePosition` 是爆心），
   所以现象会是"被手雷炸有方向提示，被子弹打没有" ——
   这种**不一致**是最容易被玩家当成 bug 上报、最难被测试发现的形态。

### 建议改法（未动手）

- 首选：**不要再反推**。`OnUnitDamagedEvent` 是挂在具体那个 `UnitBody` 上的
  （`MatchMode.cs:193` `u.Damaged += OnUnitDamagedEvent`），
  只要给 `OnUnitDamagedEvent` 换成一个捕获了 `u` 的 lambda（或者在
  `RegisterUnit` 里存 `Dictionary<UnitBody, int>`），受害者就是已知的，
  整个 249-257 的反推循环可以删掉。
  `MatchMode.cs:221` 那句注释里"`UnitBody.Damaged` 不带 sender"的顾虑
  在 C# 里不成立 —— 订阅时把 sender 闭包进去就够了。
- 次选（改动更小）：`req` 里已经有 `AttackerUnitId`，
  在 `UnitBody.ApplyDamage` 广播时把 `this.UnitId` 一起带上
  （改 `Damaged` 签名，或加一个 `Died`/`Damaged` 的扩展签名）。
- 附带必须修的：`SyncIntel()`（`UnitBody.cs:390-405`）不写 `i.Yaw`，
  但 `DamageIndicator` 靠 `victim.Yaw` 算相对角。
  要么在 `SyncIntel` 里写 Yaw（需要 `UnitBody` 知道朝向 ——
  `ReportMotion` 的 `yawRad` 参数目前只写进 `MoveYawRad`，`UnitBody.cs:386`），
  要么 `DamageIndicator` 改用 `MoveYawRad` / 相机朝向。
  **这一条不修，A3 修完红弧方向仍然是错的。**

### 可达性

**确认可达**。任何一次枪击命中都走这条路。
"红弧完全不亮"在机器人成群推进时（`_units` 里射手附近有其他敌人）必然发生。
"红弧方向错"在本地玩家是射手最近的非射手单位时发生（1v1、或敌人分散时）。

---

## A4. `Apply()` 对"打不中的目标"照样扣护甲，且静默（确认）

### 代码原文

`src/Combat/UnitBody.cs:86-105`：

```csharp
public float Apply(in DamageRequest req, UnitBody victim)
{
    if (victim == null || victim.State != UnitState.Alive) return 0f;
    ...
    if (victim.Armor > 0f)
    {
        float cap = dmg * ArmorCapPerHit;
        float absorbed = MathF.Min(victim.Armor, cap);
        victim.SetArmor(victim.Armor - absorbed);
        dmg -= absorbed * ArmorAbsorbRatio;
    }

    victim.ApplyDamage(dmg, req.Headshot, req.AttackerUnitId, req.SourcePosition);
    return dmg;
}
```

这里有两个**顺序问题**，注意 `ApplyDamage` 里
（`UnitBody.cs:324-339`）：

```csharp
public virtual void ApplyDamage(float amount, bool headshot, int attackerId, Vector3 fromPos)
{
    if (State != UnitState.Alive) return;
    // 出生保护期内免伤。注意: 这里只免伤, 不改变任何其它状态。
    if (IsSpawnProtected) return;
    ...
}
```

`ApplyDamage` 在出生保护期内**直接 return**，护甲不受影响、血不受影响、
`Damaged` 事件不发。但 `Apply` **已经在这之前把护甲扣掉了**，
而且 `Apply` 的返回值是 `dmg`（扣血**之前**就算好的数），
不是"实际扣掉的血"，尽管方法注释写的是
**"返回实际扣除的生命值"**（`UnitBody.cs:85`）。

### 玩家会看到/感觉到什么

**这一条目前被 A1 完全掩盖了** —— 管线不跑，这段代码一次都没执行过。
所以它的当前价值是"接上 A1 之后必须一起处理"，而不是"现在有个 bug"。

一旦 A1 修好，玩家会看到：

1. **对着出生保护中的敌人开枪，他的护甲会掉，血不掉。**
   `Respawn` 会 `GrantSpawnProtection()`（`UnitBody.cs:364`），
   1.5 秒无敌（`SpawnProtectionDuration = 1.5f`）。
   这段时间里压制/扫射一个刚复活的敌人：HUD 上他的护甲条在掉、
   血条一动不动、**没有任何受击反馈**（`Damaged` 不发 ⇒ 受击方向、
   受伤音效、命中标记全没有）。玩家会判定"我这枪打空了/延迟高"，
   而实际上打中了 —— 只是被无敌吃了。
   更糟的是护甲**白扣了**：无敌结束后他护甲是残的，
   而玩家自己都不知道这件事（没有任何提示说"刚才那几发被无敌吸收了"）。

2. **`Apply` 的返回值不可信。** 任何按"实际扣血"用它的调用方
   （比如伤害数字飘字、伤害统计、`AntiCheatHooks` 的伤害上限核对）
   在出生保护期间会拿到一个**完全虚高的数** ——
   护甲被扣了，`dmg` 也减了，但血一点没掉，返回的还是那个减过的 `dmg`。

3. **"护甲吸收"本身还有个方向问题**（同一处，一并记）：
   `absorbed` 是**从护甲里扣掉的量**，
   `dmg -= absorbed * ArmorAbsorbRatio` 是**从伤害里减掉的量**。
   两者系数不同（`ArmorAbsorbRatio = 0.6`），
   意味着 100 点伤害打在满护甲上：`cap = 50`，`absorbed = 50`，
   护甲 100→50，伤害 100→**70**。
   一次命中吃掉一半护甲，只减免 30% 伤害 ——
   护甲消耗速度快得离谱（满护甲 2 枪就没了），
   而 A1 里发现护甲根本没配过平衡（`config_global.yaml` 里
   只有 `armor_cap_per_hit`，**没有任何护甲吸收率/护甲量的配置项**）。
   接线之前需要先决定护甲到底该怎么算。

### 建议改法（未动手）

- 把 `IsSpawnProtected` 的检查**提到 `Apply` 开头**，和 `State` 检查并列：
  `if (victim == null || victim.State != UnitState.Alive || victim.IsSpawnProtected) return 0f;`
  这样"打不中"就在扣护甲之前判掉，护甲不会被白扣。
- 返回值改成**真实掉血**：把 `victim.Health` 前后差值作为返回值
  （`float before = victim.Health; ... return before - victim.Health;`），
  让方法注释里那句"返回实际扣除的生命值"变成真的。
- `ApplyDamage` 里那句 `// 注意: 这里只免伤, 不改变任何其它状态。`
  在 `Apply` 的存在下已经不成立（护甲状态被改了）。
  这句注释要么删，要么改成"本方法不改护甲；护甲由 `DamagePipeline` 负责"。

### 可达性

**当前不可达**（被 A1 掩盖，`Apply` 从未被调用过）。
标"确认"的是"A1 修好之后这段代码的两个缺陷必然生效"，
不是"现在玩家能看到"。按硬要求，这条**标不可达**，
但它是 A1 的**必修配套项**，不能只修 A1 不管这里。

---

## A5. 复活链路上的状态残留（可疑）

### 代码原文

`src/Combat/UnitBody.cs:355-378`，`Respawn` 复位了
`GlobalPosition` / `Health` / `Armor` / `State` / `Velocity` / 出生保护 / Intel，
**但没复位这些**：

- `_spawnProtectUntil` 之外的 `_lastSafePos`（`UnitBody.cs:258`）——
  复活传送后 `_lastSafePos` 还指着死之前的位置。
  `MarkSafePosition` 要求 `IsOnFloor()`（`UnitBody.cs:266`），
  而 `Respawn` 用的位置带 `SpawnHover = 0.12f` 的离地余量
  （`MatchMode.cs:684/688`），要等落地才会被 `MarkSafePosition` 刷新。
- `Respawn` 不发任何事件 —— 只有 `Died`，**没有 `Respawned`**。
  模式层的 `OnRespawned` 钩子（`MatchMode.cs:783`）只在
  `MatchMode.RespawnUnit` 里调（`MatchMode.cs:741`），
  而 `BotBrain` 走的是**另一条复活路径**。

`src/AI/BotBrain.cs:465-472`：

```csharp
Vector3 pos = PickSafeSpawn();
float yaw = FaceTowardMapCenter(pos);
Body!.Respawn(pos, yaw);

_respawnTimer = 0f;
Spawn(Role, pos);
```

机器人复活**不经过 `MatchMode.RespawnUnit`**，所以：

1. `ClearObjectiveFlags(intel)`（`MatchMode.cs:730`）**不跑** ——
   机器人死的时候背着 C4（爆破模式），复活后 `intel.CarriesBomb` 还是 true。
2. `intel.DiedAt = -1f`（`MatchMode.cs:731`）**不跑** ——
   `UnitBody.Kill` 写过 `Intel.DiedAt`（`UnitBody.cs:349`），
   而 `MatchMode.OnUnitDied`（`MatchMode.cs:283-284`）也写过一次。
   机器人复活后 `DiedAt` 仍是被杀那一刻的时间戳，
   于是 `MapDrawLayers.DrawCorpse`（`src/MapUI/MapDrawLayers.cs:182-195`）
   会继续在雷达/大地图上**给一个已经活过来的单位画尸体叉**，
   直到 `fadeSeconds` 走完。
   `Respawn` 里虽然写了 `Intel.State = Alive`，但 `DrawCorpse` 只看 `DiedAt`，
   不看 `State`（`MapDrawLayers.cs:183-188`）。
3. `intel.Reloading = false`（`MatchMode.cs:732`）**不跑** ——
   机器人死在换弹中，复活后 intel 上仍显示"正在换弹"。
4. `_lastDamageAt.Remove(u.UnitId)`（`MatchMode.cs:734`）**不跑** ——
   不过这条被 A2 掩盖了（字典本来就是空的），A2 修好之后会浮现。

另外 `BotBrain` 的 `_respawnTimer` 是**私有**的，
`Respawn` 也没有把它清零的公开接口 —— 目前 `HandleDeath` 里
`_respawnTimer = 0f;` 写在 `Respawn` 之后（`BotBrain.cs:470`），
顺序是对的，但这个"对的顺序"只靠读代码保证，没有任何机制防止它被改动。

### 玩家会看到/感觉到什么

- **雷达/大地图上，刚复活的机器人还顶着尸体叉**，持续若干秒
  （`fadeSeconds`）。玩家会以为"这人怎么死了又活了"，
  或者按尸体叉去判断"这个方向没人了"，结果撞上满血复活的敌人。
- **爆破模式里，背着包死掉的机器人复活后仍显示"携包"**
  （`MapTheme.DrawBombMarker`，`MapDrawLayers.cs:178`），
  玩家会去追一个其实已经不带包的敌人 —— 追到了发现没法卡包点。
  这条**可达性存疑**：爆破模式下 `BotBrain` 的 `delay = -1f`
  （`BotBrain.cs:458`），机器人这一回合不再复活，
  所以"机器人带包死 → 机器人复活"这个组合可能进不去。
  需要确认爆破模式下有没有别的机器人复活路径。
- 换弹状态残留（第 3 条）在 HUD 上表现为"敌人复活了但还显示在换弹"，
  影响玩家压上的时机判断。

### 建议改法（未动手）

- 根因是**两条复活路径**（`MatchMode.RespawnUnit` 和 `BotBrain.HandleDeath`）。
  建议把"复活后的 intel 清理"下沉到 `UnitBody.Respawn` 自己里做
  —— 它已经在那里改 `Intel.State/Health01/Armor01/PosX/Y/Z` 了
  （`UnitBody.cs:366-375`），`DiedAt = -1f` / `CarriesBomb = false` /
  `PerformingObjective = false` / `ObjectiveProgress01 = 0f` 理应写在一起。
  这样两条路径自动一致，`RespawnUnit` 里那几行变成冗余但无害。
- 验证手段（§AX 的做法）：写探针**量复活那一刻的 `intel.DiedAt` 和 `intel.CarriesBomb`**，
  不要靠读代码判断"应该清了"。判据是"机器人复活后 1 秒内
  `DiedAt` 必须为 -1 或 `State != Dead`"，这是确定性的，不受运气影响。

### 可达性

- `DiedAt` 残留（第 2 条）+ 尸体叉多画几秒：**确认可达**（团队竞技，机器人死了必复活）。
- 携包残留：**可疑** —— 爆破模式下机器人可能根本不复活，构造不出场景。
- 换弹残留：**可疑** —— 需要"死在换弹中"这个时机，可达但没有实测。

---

## A6. `CheckOutOfWorld` 的 `VoidFalls++` 在静默 return 之前（不可达）

### 代码原文

`src/Combat/UnitBody.cs:243-252`：

```csharp
if (!outOfWorld) return;

VoidFalls++;
Vector3 target = safeSpawn ?? _lastSafePos;
if (target == Vector3.Zero) return;      // ← 计数已经加了, 这里静默返回

GlobalPosition = target;
Velocity = Vector3.Zero;
if (DebugLogVoid) GD.Print($"[Unit] {UnitId} 掉出地图, 已拉回 {target}");
```

`VoidFalls` 加了、日志一条没打（`DebugLogVoid` 默认 false，`UnitBody.cs:255`）。
`VoidFalls` 有一个读取者，但只在**开局一次性自检**里：
`MatchRunner.cs:401-405`

```csharp
// 掉图统计: 有保护时这个数应该很小且每个单位都被拉回来了
int falls = 0;
foreach (var u in Units) falls += u.VoidFalls;
GD.Print($"[Match][自检] 掉图次数累计: {falls} " +
         $"(有保护 → 已自动拉回出生点, 不判死不扣分)");
```

这条自检读的是"累计次数"，而"拉不回来"的表现是**次数飞涨** ——
判据方向恰好是反的（自检文案说"这个数应该很小"，
但它只打印一次，没有任何阈值判断，飞涨到 9999 也照样打同一行）。
所以"掉出地图但拉不回来"这个状态**在运行期对外界完全不可见**：
玩家会一直往下掉，`VoidFalls` 每帧 +1（每帧都满足 `outOfWorld`），
没有运行期日志、没有 UI、没有事件、没有阈值告警。

### 玩家会看到/感觉到什么

如果能触发：**角色无限下落，画面一直翻，操作全失效，只能等对局结束**。
`UnitBody.cs:216-218` 的注释正好说了这个风险：
"对照实验实测到机器人在 3 秒内位移 294.6 米" —— 那次实验就是掉图没人管。
所以这不是假想的失效模式，是这个函数被写出来要解决的问题；
问题在于它的兜底分支（拉不回来时）恰好**又回到了"没人管"**。

### 可达性

**不可达**。`_lastSafePos` 在装配时就被显式写过：
`MatchRunner.cs:1555` `body.MarkSafePositionAt(spawn);`，
而 `spawn` 来自地图出生点，不可能是 `Vector3.Zero`
（`maps/railyard_cut.yaml:103-115` 的出生点是 `[24,3]`…`[39,5.5]` 一类）。
要构造出 `target == Vector3.Zero` 需要：出生点正好是原点 **且**
`Map == null`（`MatchRunner.cs:1077` 在 `Map == null` 时直接 return，单位根本不生成）。
构造不出来。

### 建议改法（未动手）

即便当前不可达，仍建议：把 `VoidFalls++` 挪到成功传送之后；
或者在 `target == Vector3.Zero` 时打一条 `GD.PrintErr`
（这是装配缺失，和 `TryCallRespawnOnController` 里
`MatchMode.cs:755` 那条 `GD.PrintErr` 同级 —— 那里就是"找不到就报"，
这里却静默，两处标准不一致）。
另外 `MatchRunner.cs:401-405` 那条开局自检**只打印不设阈值** ——
按 §8.33 的纪律，"打了但没人判"和"没打"效果相同；
要让它真能抓住掉图，判据应该是"每个单位 `VoidFalls` 都 ≤ 某个小常数"，
而不是"累计次数看起来小不小"。

---

## 查过、没有发现问题的地方（以及怎么查的）

为了不让"没找到"被当成"没查"，逐条记录：

### 第 1 类（注释与返回值/行为相反）

用 §8.32 的纪律逐句核对：搜出所有含"保守 / 安全 / 兜底 / 默认 / 保证"的注释，
回到返回值判断方向。

- `Ballistics.ClassifyMaterial`（`HitscanResolver.cs:73-91`）注释说
  "匹配不到时按'未知固体'处理, 取保守中等档"，返回 `SurfaceKind.Concrete`（阈值 60）。
  对照 `SurfaceThreshold` 表：Concrete=60 在 11 档里排第 8 高（共 0~84），
  **确实是偏保守的中等档**。方向正确。
- `SurfaceProbe.Probe`（`HitscanResolver.cs:149-165`）里 `bool blocks = true;`
  —— 探不到元数据时默认"挡子弹"。这是保守方向（挡住 = 玩家不能穿，
  比"误判为可穿"更不容易给玩家不公平的优势）。正确。
- `SpaceFor`（`HitscanResolver.cs:354-364`）注释说
  "与其猜一个视口, 不如让调用方拿到 null 后自行处理 (Resolve 已有判空路径)"。
  核对 `CastRay`（`HitscanResolver.cs:386`）：`if (space == null || maxDist <= 0f) return Cast.Empty;`
  ⇒ `Resolve` 拿到 `CastKind.None` ⇒ 返回 `Miss(...)`，`Hit = false`。
  **注释和代码一致**，降级成"打不中"而不是"抛异常"，方向正确。
- `Resolve` 里 `w != null ? w.DamageAt(c.Distance) : 0f`（`HitscanResolver.cs:260/294`）
  —— 武器为 null 时伤害 0，不是 999。保守方向正确。

**结论：第 1 类在 `HitscanResolver.cs` 里没有发现方向写反的分支。**
唯一发现的"注释与行为相反"是 A1（`docs/DESIGN.md:465` 和
`UnitBody.cs:20-21/42-43/115-117` 三处注释承诺的管线不存在）
和 A4（`UnitBody.cs:328` 那句"不改变任何其它状态"）。

### 第 3 类里"复活计时没起"的部分

专门查了"该起计时却没起"：

- `TeamDeathmatch.OnDeath`（`TeamDeathmatch.cs:293-305`）：
  `RespawnDelay <= 0` 立即复活，否则 `_respawnTimers[u.UnitId] = RespawnDelay;`。
  `TickRespawns`（`TeamDeathmatch.cs:124-150`）正常消费队列。
  **计时起了，也消费了** —— 这一条是好的。
- `MatchRunner.TickLocalRespawn`（`MatchRunner.cs:1971-1999`）：
  `_localAwaitingRespawn` / `_localRespawnTimer` 的置位与清零都齐，
  `RespawnDelayTeam` 取不到时回退 3f。这一条也是好的。
- `BotBrain.HandleDeath` 的 `_respawnTimer` 递减与清零（`BotBrain.cs:461-470`）正常。

**没找到"复活计时没起"的分支。** 找到的是"复活了但状态没复位"（A5）。

### 第 4 类里另外几处 null 兜底

逐个查了"null 就吞掉"的地方：

- `MatchMode.PublishKillEvent` 的 `WeaponId = attacker != null ? WeaponLabelOf(attacker) : ""`
  （`MatchMode.cs:327`）—— 拿不到枪名就留空，UI 退化。
  `WeaponLabelOf`（`MatchMode.cs:334-346`）在子树里找两层 `WeaponInstance`。
  **这一条是"静默但无害"**：枪名只影响播报图标，且 `TeamDeathmatch` 走的是
  另一条 `FeedLine` 路径，那里的 `KillWeaponLabel`（`TeamDeathmatch.cs:253-261`）
  **无条件返回 "枪械"**，连武器表都不查（`_ = table; _ = intel;`）。
  所以击杀播报里的武器名永远是"枪械"，
  而 `MatchMode.PublishKillEvent` 辛苦算出来的真枪名给了 `KillEvent.WeaponId`。
  两个 UI 消费方（`KillFeed` 走 `Bus.Feed` 的文本、`KillEvent` 走另一路）
  显示的东西不一致 —— **这一条是可疑级观察，不是确认 bug**：
  需要确认 `KillFeed` 到底吃 `Feed` 文本还是 `KillEvent`，
  本轮没往下追（超出预算）。
- `MatchMode.IntelById` / `UnitById` 返回 null，调用方都判了空。没发现裸解引用。
- `PublishDamageEvent` 里 `if (victim == null) return;`（`MatchMode.cs:258`）
  —— 静默 return，但这个 return 就是 A3 的一部分（它掩盖了"反推失败"）。
- `HitscanResolver.Cache` 的 `IsInstanceValid` 兜底（`HitscanResolver.cs:441`）：
  `return GodotObject.IsInstanceValid(cached) ? cached : null;`
  —— 缓存里的节点被释放了就当没命中。
  **这一条值得提一句**：失效缓存**没有被从 Cache 里移除**，
  所以每颗子弹都会重走一次这条判断，而且那个 key 永远留在字典里占位。
  缓存上限 32（`HitscanResolver.cs:191`），满了才 `Clear()`。
  在"单位反复销毁重建"的场景下缓存会被死条目占满 ——
  但当前单位是复用的（`HitscanResolver.cs:430` 的注释这么说），
  **构造不出可达场景**，标**不可达**。
  另外 `ResetCache()`（`HitscanResolver.cs:347`）**全仓库零调用方**，
  和它的文档注释"换图 / 重开关卡时调用"矛盾 ——
  换图时缓存不会被清。同样因为单位复用而当前无害，标**不可达**。

### 护甲相关

按任务要求专门查了"护甲为 0 时"：
`Apply` 里 `if (victim.Armor > 0f)`（`UnitBody.cs:95`）—— 护甲为 0 就跳过整个吸收块，
不扣、不记日志、不发事件。这是**正确的降级**（护甲 0 本来就没东西可吸收），
而且 `SetArmor` 用 `Math.Clamp` 保证不会变负（`UnitBody.cs:183`）。
**护甲为 0 这一条没问题。** 问题是护甲**从不到 0**（A1 + A4）。

### 找不到攻击者时

`Kill` / `OnUnitDied` / `OnKilled` 一路都用 `byUnitId = -1` 表示环境死亡，
`IsTeamKill`（`MatchMode.cs:351-357`）和 `ScoreKill`（`TeamDeathmatch.cs:282`）
都显式判了 `byUnitId < 0`。`PublishKillEvent` 的
`AttackerTeam = attacker != null ? attacker.Team : Team.None`（`MatchMode.cs:323`）
是静默降级，但 `Team.None` 在下游是明确表达的（`EndMatch` 里
`reason == OutcomeReason.Draw` 也统一成 `Team.None`，`MatchMode.cs:576-577`）。
**这一条查过了，设计是自洽的。**

---

## 优先级建议

1. **A1**（`DamagePipeline` 未实例化）—— 影响每一次伤害结算，
   爆头/护甲/背刺三套数值规则整体缺失。**必须先修这个**，
   否则 A2 / A4 的修法无从验证。
2. **A3**（受害者反推错人）—— 受击方向指示器和受伤音效在多数情况下不工作，
   且"被手雷炸有提示、被子弹打没有"这种不一致最容易被当成 bug 上报。
   顺带必须修 `SyncIntel` 不写 `Yaw`。
3. **A2**（`NoteDamage` 零调用）—— 脱战回血变成无条件回满，
   直接破坏对枪节奏。依赖 A1 或改用 A3 的修法。
4. **A4**（`Apply` 的护甲/返回值顺序）—— 当前被 A1 掩盖，
   但**必须和 A1 同一轮处理**，否则接上管线会立刻引入"白扣护甲"的新 bug。
5. **A5**（复活状态残留）—— 雷达尸体叉、携包标记残留，可见但不致命。
6. **A6**、缓存相关两条 —— 当前不可达，记账即可。

## 一条给下一轮的判据建议

A1 是"整条链路看起来齐全、实际从未存在"的第 N 次出现
（§AY 的 `deploy_time`、§AS 的枪口、以及 `TeamDeathmatch.ScoreKill` 的"实现了没接线"）。
按 §AX 的做法，这类问题的判据应该是**确定性的量**，不是"有没有人受伤"：

> 开局后对哨兵单位打一发已知的枪，量：
> `Armor01` 有没有降、`Health` 掉得等不等于 `RawDamage`、
> 爆头那一发是不是躯干的 3.4 倍。

三个量都是确定性的，一次就能定性，不依赖运气、不依赖机器人走位。
现在的测试（`tests/` 下只有 `NetContractsSmoke` 和 `SmokeTest`，
都不碰伤害结算）一条都拦不住 A1。