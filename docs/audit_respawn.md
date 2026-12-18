# 复活系统收敛核查报告（2026-12-18）

> 核查对象：ISSUES_LOG §BE 遗留项 "MatchMode 与 MatchRunner 两套复活系统并行"。
> 方法：只读代码 + grep 定位。**未修改任何源文件、未编译、未跑 Godot。**
> 行号快照：核查期间 `src/Game/MatchRunner.cs` 从 2199 行漂到 2213 行
> （md5 `9de969ea712312a7bd2306fc171c1db4`，2213 行版本）。本报告行号取自**最后一遍 grep**，
> 但别的智能体正在改文件，用之前请再 grep 一次函数名。

---

## 0. 结论摘要（先说结论）

1. **§BE 的说法不完整，实际是三套并行，不是两套。**
   `BotBrain` 是第三套，也真在跑，也读 `respawn_delay_team`。
2. **§BE 说的"两个配置键"只覆盖了三分之一。**
   `respawn_delay_team` 有**两个**消费方（`MatchRunner` + `BotBrain`），
   `tdm_respawn_delay` 只有一个（`TeamDeathmatch`）。
   所以"改一个键只改半局"其实是 **"改一个键只改 1/3 局"**。
3. **"复活点随帧序漂移"的根因不是帧序，是两套算法给出不同答案。**
   `MatchRunner.PickSafeSpawnFor` 和 `MatchMode.ChooseSpawn` 是两份独立实现，
   语义不同（占用感知 vs 同队错开）。谁先跑谁赢。
4. **`MatchOver` 之后：模式层闸门有效，装配层和 BotBrain 两条链都没闸门。**
   "对局结束后 4 秒内本地玩家仍会被复活站起来" —— **核实成立**，路径可达。
5. **核查中发现一个 §BE 没记的新缺陷**：`BotBrain._respawnTimer`
   **全仓库从来没有被赋成延迟值**（只有两处 `= 0f`），
   所以机器人的"复活等待 3 秒"是**永久失效**的 —— 它们死下一帧就站起来。
   这与 §BD 是同一类 bug（字段声明了、读配置读了、但没人起计时）。
6. **"已重新部署"播报时有时无的根因已定位**：只有模式层那条链发播报，
   而本地玩家**总是**被装配层抢先复活，模式层队列里那条永远轮不到发。

---

## 1. 问题 1：两个配置键的实际数值

两个键**数值相同（都是 3.0），但语义完全不同 —— 不能因为"都是 3"就合并。**

### `player.respawn_delay_team`

`data/config_global.yaml:11`

```yaml
player:
  # --- 生命 / 护甲 ---
  max_health: 100.0
  max_armor: 100.0
  armor_cap_per_hit: 0.5          # 单次命中最多吸收的比例
  respawn_delay_team: 3.0         # 团队竞技复活等待
  respawn_delay_bomb: -1.0        # -1 = 本回合不再复活
```

读入点 `src/Game/GameConfig.cs:120`：

```csharp
RespawnDelayTeam = F(d, "respawn_delay_team", RespawnDelayTeam);
```

字段声明 `src/Game/GameConfig.cs:86`：`public float RespawnDelayTeam = 3f;`

**消费方（grep `RespawnDelayTeam` 全仓库，共 1 个 C# 消费方）：**
`src/Game/MatchRunner.cs:2052` —— 装配层的本地玩家复活计时。

**外加一个绕过 GameConfig 的直读**（这条 grep `RespawnDelayTeam` 抓不到）：
`src/AI/BotBrain.cs:304`，在 `ReadConfig` 里直接按字符串读原始字典：

```csharp
if (player != null)
{
    _speedRun = Num(player, "speed_run", _speedRun);
    _speedWalk = Num(player, "speed_walk", _speedWalk);
    _respawnDelay = Num(player, "respawn_delay_team", _respawnDelay);
}
```

`BotBrain.cs:171`：`private float _respawnDelay = 3.0f;`

> §BE 说 "各只有 1 个消费方" —— **前半句对，后半句漏了一个。**
> 前一轮大概只 grep 了 `RespawnDelayTeam` 这个属性名，
> 而 `BotBrain` 是按**字符串键**直读的（`GameConfig.cs:34-35` 的注释明确说了
> BotBrain 这类下游模块就该这么读）。这是"grep 一个标识符"漏掉"grep 一个字面量"的典型。

### `match.tdm_respawn_delay`

`data/config_global.yaml:77`（在 `match:` 段里）

```yaml
match:
  # 团队竞技
  tdm_score_limit: 50
  tdm_time_limit: 480.0
  tdm_respawn_delay: 3.0
```

读入点 `src/Game/GameConfig.cs:240`：

```csharp
TdmRespawnDelay = PlayerConfig.F(d, "tdm_respawn_delay", TdmRespawnDelay);
```

**唯一消费方**：`src/Modes/TeamDeathmatch.cs:37`

```csharp
/// <summary>复活等待来源: match.tdm_respawn_delay。</summary>
private float RespawnDelay => Cfg.Match.TdmRespawnDelay;
```

### 语义差异（这才是不能合并的理由）

| | `player.respawn_delay_team` | `match.tdm_respawn_delay` |
|---|---|---|
| 挂在哪 | `player:` 段 —— 说的是"一个玩家死了躺多久" | `match:` 段 —— 说的是"团队竞技这个玩法的节奏" |
| 语义 | **单位级**：本地控制器/机器人自己的复活等待 | **模式级**：TDM 规则规定的复活队列延迟 |
| 爆破模式下的期望值 | 应当是 `-1`（配了 `respawn_delay_bomb: -1.0` 表达这个意思） | 无意义（爆破是回合制） |
| 实际读法 | `MatchRunner` 读它；`BotBrain` 用 `ModeId == "demolition"` **硬编码**绕开它 | 只被 TDM 读，爆破模式根本不进这条 |

**注意 `respawn_delay_bomb: -1.0` 是全仓库零消费方的死键**：

```
$ grep -rn "respawn_delay_bomb\|RespawnDelayBomb" --include=*.cs --include=*.yaml . | grep -v docs/
./data/config_global.yaml:12:  respawn_delay_bomb: -1.0        # -1 = 本回合不再复活
./src/AI/BotBrain.cs:456:            // respawn_delay_bomb = -1 表示本回合不再复活 —— ...
```

只有 yaml 和一条**注释**命中，没有代码读它。爆破模式"不复活"是靠
`BotBrain.cs:458` 的 `ModeId == "demolition"` 和 `MatchRunner.cs:2047` 的
`if (ModeNode is Modes.Demolition) return;` 两处**类型硬编码**实现的。
这是 §BE 该记但没记的第三条遗留。

---

## 2. 问题 2：三条链的职责对照表

| 链路 | 管谁 | 读哪个键 | 谁选复活点 | 谁发播报 | MatchOver 闸门 |
|---|---|---|---|---|---|
| **A. 模式层**<br>`TeamDeathmatch.OnDeath` → `_respawnTimers` → `TickRespawns` → `MatchMode.RespawnUnit` | **所有**注册进模式 `Units` 的单位（本地玩家 + 全部机器人） | `match.tdm_respawn_delay`（`TeamDeathmatch.cs:37`） | `MatchMode.ChooseSpawn`（`MatchMode.cs:706`）+ `_lastSpawn` 同队错开 | **是**：`PublishFeed("{名字} 已重新部署")`（`TeamDeathmatch.cs:148`） | **有**：`MatchMode.cs:161` `if (MatchOver) return;` 挡住 `OnTick` |
| **B. 装配层**<br>`MatchRunner.FeedHud` → `TickLocalRespawn` | **只有本地玩家**（`ctrl.Body`） | `player.respawn_delay_team`（`MatchRunner.cs:2052`） | `MatchRunner.PickSafeSpawnFor`（`MatchRunner.cs:2080`）—— **与 A 完全不同的实现** | **否**：只打 `GD.Print("[Match] 本地玩家复生于 ...")`（`MatchRunner.cs:2067`），不进 KillFeed | **无**：`TickLocalRespawn` 里没有任何 MatchOver 判断 |
| **C. 机器人自持**<br>`BotBrain._Process` → `HandleDeath` → `Body.Respawn` | **只有挂了 BotBrain 的机器人** | `player.respawn_delay_team`（`BotBrain.cs:304`，**绕过 GameConfig 直读**） | `BotBrain.PickSafeSpawn`（`BotBrain.cs:479`）—— **第三份实现** | **否**：只有 `DebugLog` 才打（`BotBrain.cs:471`） | **无**：`BotBrain._Process` 里没有任何 MatchOver 判断 |

### 三条链都是活路径（确认，不是"读代码觉得会这样"）

**A 可达**：`MatchRunner.cs:1933` 每帧调 `m.Tick((float)delta)`；
`TeamDeathmatch.cs:100` 的 `OnTick` 调 `TickRespawns(delta)`；
死亡走 `MatchMode.cs:375` `OnDeath(u)` → `TeamDeathmatch.cs:304` 入队。

**B 可达**：`MatchRunner.cs:1921` `FeedHud(state)` → `MatchRunner.cs:1994` `TickLocalRespawn(body, ctrl)`。
`FeedHud` 在 `_Process` 主路径上，`_Process` 只有 `if (!_started) return;` 一道闸。

**C 可达**：`BotBrain.cs:423` `HandleDeath((float)delta)`，
在 `BotBrain._Process` 里，条件只是 `body.State != UnitState.Alive` + `IsReady`。
`AttachBot`（`MatchRunner.cs:1321`）给每个机器人 `body.AddChild(brain)`，
而 `body.IsLocalController = isLocal` 只对本地单位为 true（`MatchRunner.cs:1560`）——
**所以 B 和 C 管的单位集合互斥，A 和 B/C 管的单位集合重叠。**
重叠的那部分正是"双重复活"的来源。

### 复活点算法确实是三份，且语义不同

- `MatchMode.ChooseSpawn`（`MatchMode.cs:706`）：按 `nearest * 1f + centerBias`
  **打分**挑最优点；`avoidNear` 时 `if (d < 3f) score -= (3f - d) * 4f;` 做同队错开。
  敌人判据 `NearestEnemyDistanceTopDown`。
- `MatchRunner.PickSafeSpawnFor`（`MatchRunner.cs:2080`）：注释明写"**第三版（当前）：硬淘汰 + 确定性递进**"，
  按"到最近**已占用**位置的距离"排序，`occupied` 收的是**所有存活单位（不分敌友）**。
- `BotBrain.PickSafeSpawn`（`BotBrain.cs:479`）：只读 `Perception.Memory` 里
  `IsFresh(12f)` 的敌方记忆点当威胁，**完全不看占用**。

> **"复活点随帧序漂移"的准确表述**：本地玩家死亡后，
> A 链（模式层，走 `MatchMode.Tick` → `OnTick` → `TickRespawns`）和
> B 链（装配层，走 `_Process` 里更早的 `FeedHud`）各自跑自己的计时器，
> **谁先到 0 谁先 `Respawn()`**，另一下被 `UnitBody.Respawn` 里的
> `State = UnitState.Alive`（`UnitBody.cs:360`）挡掉。
> 而两条链的延迟来源不同（3.0 vs 3.0，但**起始时刻不同**：
> A 在 `OnDeath` 那一帧入队，B 在**下一帧** `FeedHud` 才发现并起计时）、
> 选点算法也不同 —— 所以本地玩家复活在哪个点，取决于这两帧的先后。

### "已重新部署"播报时有时无 —— 根因

`TeamDeathmatch.cs:139-148`：

```csharp
foreach (int id in expired)
{
    _respawnTimers.Remove(id);
    var u = UnitById(id);
    if (u == null || u.State == UnitState.Alive) continue;   // ← 守卫

    _lastSpawn.TryGetValue(ScoreIndex(u.Team), out var prev);
    Vector3 pos = RespawnUnit(u, prev);
    _lastSpawn[ScoreIndex(u.Team)] = pos;

    var intel = State.GetOrCreate(id);
    PublishFeed($"{intel.Name} 已重新部署");
}
```

`PublishFeed`（`MatchMode.cs:627`）→ `Bus.PublishFeed` → `KillFeed.OnFeed`
（`KillFeed.cs:149` `bus.Feed += OnFeed;`，`KillFeed` 由 `MatchRunner.cs:1850` 真的 new 出来）。
**所以播报通道本身是通的。**

问题是：对本地玩家，B 链几乎**总是**先赢 —— B 在 `_Process` 的
`FeedHud`（行 1921）里跑，A 在同一个 `_Process` 更后面的 `m.Tick`（行 1933）里跑。
**同帧内 B 先减计时、B 先归零。** 于是本地玩家被 B 复活 → `State = Alive`
→ A 下一帧那个 `u.State == UnitState.Alive` 的 `continue` 命中
→ **播报那一行被跳过**。

机器人则由 C 链（`BotBrain._Process`，独立节点）复活，同样绕过 A，
而 C 只在 `DebugLog` 下打日志 → **机器人复活从来没有播报**。

**净效果**：TDM 里"已重新部署"这条播报**在正常情况下一次都不会出现**，
只有当模式层某帧恰好抢先时才会冒出来 —— 玩家看到的就是"时有时无"。

---

## 3. 问题 3：MatchOver 之后两条链还在跑吗

### 模式层（A）：**停了，闸门有效**

`src/Modes/MatchMode.cs:157-163`：

```csharp
public void Tick(float delta)
{
    if (delta < 0f || float.IsNaN(delta)) return;
    float dt = delta > 0.1f ? 0.1f : delta;

    SimTime += dt;
    ReconcileUnits(dt);

    if (MatchOver) return;      // ← 闸门
    OnTick(dt);
}
```

`OnTick` 不被调 → `TickRespawns` 不跑 → **不会再有模式层复活，也不会再有播报**。
`EndMatch`（`MatchMode.cs:661`）本身幂等：`if (MatchOver) return; MatchOver = true;`。

### 装配层（B）：**没停，还在跑**

`TickLocalRespawn`（`MatchRunner.cs:2038`）全文里唯一的模式判断是爆破：

```csharp
if (ModeNode is Modes.Demolition) return;    // 回合制: 不自动复活   ← 行 2047
```

**没有任何 MatchOver 判断。** 而且它上游的 `FeedHud` 也没有：
`FeedHud` 的早退条件只有 `if (_hud == null) return;`、`if (ctrl == null) return;`、
`if (body == null) return;`（`MatchRunner.cs` `FeedHud` 开头）。
`_Process` 的早退只有 `if (!_started) return;`，而 `_started` 只在装配完成时
置 true（`MatchRunner.cs:231`），**从没有任何地方置回 false**。

**所以："对局结束后 4 秒内本地玩家仍会被复活站起来" —— 核实成立。**

可达性论证（这条路径确认可达，不是"读代码觉得会这样"）：

1. `EndMatch` 触发 `OnMatchEnd`（`MatchMode.cs:682`）；
2. `MatchRunner.cs:1081-1088` 的处理器只做两件事 —— 打日志 + 4 秒后重载场景：
   ```csharp
   mode.OnMatchEnd += outcome =>
   {
       GD.Print($"[Match] 对局结束: {outcome}");
       GetTree().CreateTimer(4.0).Timeout += () =>
       {
           GetTree().ReloadCurrentScene();
       };
   };
   ```
3. 这 4 秒里 `MatchRunner._Process` **照常每帧跑**，`FeedHud` 照常调 `TickLocalRespawn`；
4. 玩家若在这 4 秒里死掉（结算画面弹出来了但战斗还在跑，这在对局结束瞬间很常见 ——
   最后一杀往往是自己死了/被杀的同时比分达标），`_localAwaitingRespawn` 起计时；
5. 3 秒后 → `ctrl.Respawn(pos, yaw)` → 玩家**在结算画面上站起来**，
   HUD 还会再显示一次复活倒计时。

### 机器人层（C）：**也没停，还在跑**

`BotBrain._Process`（`BotBrain.cs:414`）没有任何 MatchOver / 场景重载判断。
唯一的闸是 `IsReady` 和 `GodotObject.IsInstanceValid(body)`。
所以 MatchOver 之后机器人照样死、照样站起来 —— 结算画面上还在打仗。

### 顺带：`AddScore` 无 MatchOver 闸门（§BE 另一条遗留）与复活无关，本轮未展开。

---

## 4. 核查中发现的新缺陷（§BE 没记）

### 4.1 `BotBrain._respawnTimer` 从来没有被赋成延迟值 —— 机器人复活等待永久失效

`grep -n "_respawnTimer *=" src/AI/BotBrain.cs` 全仓库只有 **2 处**赋值：

```
335:            _respawnTimer = 0f;      // 在 Spawn() 里
469:            _respawnTimer = 0f;      // 在 HandleDeath 复活完成之后
```

字段声明（`BotBrain.cs:183`）：`private float _respawnTimer;` —— **默认 0**。

而消费处（`BotBrain.cs:458-462`）：

```csharp
float delay = ModeId == "demolition" ? -1f : _respawnDelay;
if (delay < 0f) return;

_respawnTimer -= dt;
if (_respawnTimer > 0f) return;      // ← 0 - dt 永远是负数，这行永远不 return
```

**结论**：`_respawnDelay` 被老老实实从配置读进来了（`BotBrain.cs:304`），
`delay` 算出来也是对的（3.0），但**计时器起点永远是 0**，
`_respawnTimer -= dt` 之后恒为负 → `if (_respawnTimer > 0f) return;` **永远不成立**
→ 机器人**死下一帧就原地站起来**。

**这与 §BD 是同一类 bug**：字段声明了、配置也读了、代码也写了，
但"谁负责把起点设成 delay"这一步没人做。§BD 是 `NoteDamage` 零调用方，
这里是"把 `_respawnTimer` 设成 `_respawnDelay`"这句话**全仓库不存在**。

**证据强度**：这是"确认路径可达 + 确认无其他赋值点"，
不是猜测 —— grep 已覆盖全仓库。但我**没有跑起来实测**，
所以标注为"读代码确认成立，未运行验证"。
验证方法：在 `HandleDeath` 的 `delay` 那行后面加一句
`GD.Print($"[Bot] {_respawnDelay} / timer={_respawnTimer}")`，
跑 TDM 打死一个机器人，看第二帧的 timer 是不是还是 0 就直接复活了。

> 附带影响：这也解释了为什么"机器人复活点漂移"看起来比预期严重 ——
> 它们的复活延迟是 0，会在同一帧内密集触发，而 `PickSafeSpawn` 不看占用
> （`BotBrain.cs:479` 只收集 `Perception.Memory` 的威胁点），
> 于是多个机器人容易挤到同一个空出来的出生点上。
> `MatchRunner.cs:1400-1410` 那段注释里说的"14 个角色重叠、玩家动不了"，
> 这条是其中一个未被记名的贡献因素。

### 4.2 `respawn_delay_bomb: -1.0` 是死键

见 §1 末尾。爆破模式不复活靠两处 `ModeId` / 类型硬编码，不靠配置。
把 `respawn_delay_bomb` 改成 `-2` 或 `0` 都不会有任何效果。

### 4.3 `HudRoot` 复活倒计时被两条链共写

`MatchRunner.cs:1994-1999`：

```csharp
TickLocalRespawn(body, ctrl);

if (body.State == UnitState.Alive)
    _hud.SetRespawnCountdown(-1f);
else
    _hud.SetRespawnCountdown(Math.Max(0f, _localRespawnTimer));
```

HUD 只有**一个**倒计时槽（`HudRoot.cs:127` `_respawnCountdown = -1f`），
喂它的只有装配层这一处。`TeamDeathmatch` 那两个公开查询接口
（`TeamDeathmatch.cs:323` `RespawnCountdown(int)`、`:326` `LocalRespawnCountdown()`、
`:333` `UsesRespawnQueue`）**全仓库零调用方** —— grep 确认，只有定义处命中。

> 所以：即使把复活收敛到模式层，**HUD 那条读法也必须一起改**，
> 否则倒计时会继续读装配层的 `_localRespawnTimer`（收敛后它会恒为 0
> → HUD 显示"0"而不是"3"）。这是收敛方案里最容易漏的一环。

---

## 5. 收敛方案（一个推荐 + 理由）

### 推荐方案：**统一到模式层，装配层降级为纯显示**

一句话：**复活这件事只有一个权威 —— `MatchMode.RespawnUnit`；
`MatchRunner` 和 `BotBrain` 都不再自己计时、不再自己选点，只负责读倒计时喂 HUD。**

#### 为什么是这一个，而不是"统一到装配层"

| 候选 | 问题 |
|---|---|
| 统一到装配层（`MatchRunner` 管所有人） | 模式层要退化成纯规则机（比分/胜负），而 `Demolition` 的 `SpawnAllForRound` 已经在用 `RespawnUnit` 做回合复位（`Demolition.cs:307`）—— 那条必须留在模式层。结果是**模式层还是要留一份选点逻辑**，等于没收敛。 |
| 统一到模式层（推荐） | `RespawnUnit` 已经是唯一同时会做「选点 + 满血 + 清目标物标记 + 清受伤记录 + 通知 PlayerController + 触发 `OnRespawned`」的地方（`MatchMode.cs:817-839`）。装配层和 BotBrain 各自那两份都**只做了一半**：`TickLocalRespawn` 漏了 `ClearObjectiveFlags` / `_lastDamageAt.Remove` / `OnRespawned`；`HandleDeath` 只调 `Body.Respawn` + `Spawn`，**连 intel 都不清**。 |
| 只删重复的配置键 | 治不了本。三个计时器还在，帧序漂移还在。 |

**决定性理由**：`MatchMode.RespawnUnit` 是唯一"复活该做的事"的**完整清单**。
另外两条链是它的**残缺副本**。收敛方向应该是"留完整的、删残缺的"，
而不是反过来。

#### 目标形态

```
死亡 → MatchMode.OnDeath → 模式层的复活队列（唯一计时器）
     → 到点 → MatchMode.RespawnUnit（唯一选点 + 唯一副作用清单）
     → PublishFeed（唯一播报）
装配层 → 只读 RespawnCountdown(localUnitId) 喂 HUD，不计时、不选点、不 Respawn
BotBrain → 只把"我死了"告诉模式（已经通过 UnitBody.Died 事件做了），自己不复活
```

### 要改哪些文件的哪些函数

> ⚠️ **`src/AI/BotBrain.cs` 与 `src/Combat/UnitBody.cs` 本轮禁改**（别的智能体在改）。
> 下面的改动清单里 `BotBrain` 那一项标了 **[阻塞]** ——
> 必须等那两位收工后才能动，否则文件所有权冲突。

**第 1 步（本轮可做，不碰禁改文件）—— 给两条裸奔的链加 MatchOver 闸门**

- `src/Game/MatchRunner.cs` / `TickLocalRespawn`（当前 `:2038`）
  在 `if (ModeNode is Modes.Demolition) return;` 之后补一行模式层结束判断：
  读 `ModeNode as Modes.MatchMode` 的 `MatchOver`（该属性是 `public`，`MatchMode.cs:62`），
  为 true 就 `return`，且**把 `_localAwaitingRespawn` 复位**，避免闸门解除后瞬间站起来。
- `src/Modes/TeamDeathmatch.cs` / `OnDeath`（当前 `:292`）
  入队前判 `MatchOver`，为 true 就不入队（现在靠 `MatchMode.Tick:161` 间接挡住，
  但显式判更清楚，也顺带挡住 `RespawnDelay <= 0f` 那条立即复活分支 `:296-301`
  —— 那条分支**在 `OnDeath` 里直接 `RespawnUnit`，不经过 `OnTick`，
  所以 `MatchMode.Tick` 的闸门**挡不住它 **。这是个当前就存在的洞）。

**第 2 步（收敛主体）—— 模式层接管全部复活**

- `src/Modes/TeamDeathmatch.cs`
  - `OnDeath`（`:292`）：保持入队，但**去掉 `RespawnDelay <= 0f` 的立即复活分支**，
    改成"入队 0 秒"，让所有复活都从 `TickRespawns` 这一个出口走（少一条路径 = 少一个漂移点）。
  - `TickRespawns`（`:125`）：保留，这是唯一出口。
  - `RespawnCountdown` / `LocalRespawnCountdown` / `UsesRespawnQueue`（`:322-333`）：
    从"零调用方"变成给装配层用的**唯一读接口**。
- `src/Game/MatchRunner.cs`
  - `TickLocalRespawn`（`:2038`）：**删掉计时、删掉 `PickSafeSpawnFor` 调用、
    删掉 `ctrl.Respawn`**，整体替换为"读模式层倒计时喂 HUD"。
    函数可以保留（改名 `FeedRespawnCountdown` 更准确），避免动 `FeedHud` 的调用点。
  - `PickSafeSpawnFor`（`:2080`）：**不要删** —— 它还被 `CreateUnit` 的首次出生用
    （`MatchRunner.cs:1601`）和 `MatchRunner.cs:1400-1418` 注释里说的
    "Spawn 的第二个参数传单位当前已在的位置"依赖。只是**复活路径不再调它**。
  - `FeedHud`（`:1934` 附近的行 1994-1999）：`SetRespawnCountdown` 的数据源
    从 `_localRespawnTimer` 换成 `TeamDeathmatch.LocalRespawnCountdown()`。
    爆破模式下拿不到这个接口 → 保持 `-1f`（不显示倒计时），行为与现在一致。
  - 字段 `_localRespawnTimer`（`:72`）/ `_localAwaitingRespawn`（`:75`）：删除。
- `src/AI/BotBrain.cs` **[阻塞：等禁改解除]**
  - `HandleDeath`（`:447`）：删掉 `_respawnTimer` 计时 + `PickSafeSpawn` + `Body.Respawn`，
    只保留"通知模式层我死了"（其实 `UnitBody.Died` 事件已经在通知了，
    所以这里可能只剩 `SetState(BotState.Dead)` 和清理）。
    **爆破模式仍不能复活** —— 现在是 `ModeId == "demolition"` 硬编码，
    收敛后应由"爆破模式不入队"来表达（模式层决定，而不是机器人自己判断）。
  - `_respawnDelay`（`:171`）+ `ReadConfig` 里那一行（`:304`）：删除
    （否则又变成一个"读了没人用"的死字段，正是 §BD 的教训）。
  - `PickSafeSpawn`（`:479`）：确认无其他调用方后再决定删留。

**第 3 步 —— 配置键收敛**

- 保留 `match.tdm_respawn_delay` 作为**唯一**复活延迟键（它是模式级语义，正确的位置）。
- `player.respawn_delay_team`：改成"模式层也读得到"或直接废弃。
  废弃的话要把 `data/config_global.yaml:11` 的注释指向新键
  —— **但本轮禁改 `data/*.yaml`**，所以这一步单独排。
- `player.respawn_delay_bomb`：要么真的接上（爆破模式复活延迟），
  要么从 yaml 删掉。**现状是死键 + 两处硬编码，必须选一个方向。**

**第 4 步 —— 自检补一条断言**

按 §8.33 的纪律（"每写一条检查通过，先问它能不能在没接上时也打出同样的话"）：
`MatchRunner.VerifyAssembly`（`:340-360` 附近）现在只有
`if (_hud.RespawnCountdownNow >= 0f) problems.Add(...)` 这一条。
应补一条**反向断言**：TDM 模式下若本地玩家处于 Dead 而
`TeamDeathmatch.LocalRespawnCountdown() <= 0f`，说明复活队列没接上 → 报错。
否则收敛后"队列根本没跑"会表现为"倒计时恒 0"，和"复活正常工作"在 HUD 上看不出来。

### 有没有玩家可见的行为变化

| 变化 | 方向 | 说明 |
|---|---|---|
| 复活延迟从"实际约 0~3 秒不等"变成"稳定 3 秒" | **变好** | 现在本地玩家实际等待时间取决于两条链谁先跑；收敛后确定 |
| **"已重新部署"播报真的会出现** | **变好** | 现在正常情况下一次都不出（见 §2），收敛后每次复活都有 |
| 机器人死 3 秒才站起来（现在是立刻） | **变化，可能觉得变慢** | 这是修正 §4.1 那个 bug 的必然结果。**但如果 4.1 那条实测发现"立刻站起来"其实是手感上想要的**，可以反过来把延迟配成 0 —— 要先问设计想要哪个 |
| 对局结束后 4 秒内不再原地复活 | **变好** | 结算画面上不再"死人站起来" |
| 复活点分布变化 | **需要实测确认** | 从 `PickSafeSpawnFor`（占用感知，不分敌友）换成 `ChooseSpawn`（同队错开 + 中心偏好）。`PickSafeSpawnFor` 的注释明说它存在的理由是"第一版/第二版都挤在一起、玩家动不了"（`MatchRunner.cs:2060-2078`）—— **`ChooseSpawn` 没有占用感知**，可能把这个问题带回来。**这是本方案最大的风险点，见下。** |

### 风险点（改错了会怎样）

1. **【最高】复活点重叠回归。**
   `MatchRunner.PickSafeSpawnFor` 的注释是一段**踩坑记录**：
   第一版只避敌人 → 14 个角色重叠；第二版打分但权重 0.01 太轻 → 仍重叠；
   第三版才是硬淘汰 + 确定性递进。
   而 `MatchMode.ChooseSpawn`（`:706`）是**纯打分**（`nearest * 1f + centerBias`），
   同队错开靠 `if (d < 3f) score -= (3f - d) * 4f;` —— **这个手法正是第二版被否决的那种**。
   收敛到 `ChooseSpawn` 很可能把"复活点全员重叠、玩家动不了"带回来。
   **缓解**：收敛前先把 `ChooseSpawn` 的选点策略换成 `PickSafeSpawnFor` 的硬淘汰逻辑
   （把它提到 `MatchMode` 或一个共享的地方），**再**删装配层那条链。
   顺序反了就会踩回老坑。

2. **HUD 倒计时静默失效。**
   若只删装配层计时、忘了改 `FeedHud` 的数据源，
   `SetRespawnCountdown` 会一直读到被删字段（编译不过）或恒 0（编译过了）。
   恒 0 的表现是"死了之后 HUD 显示倒计时 0 但人躺着不动"——
   **和"复活坏了"现象一样，但根因在显示层**，会误导排查方向。
   这正是 §BF 说的"哨兵值和真实值不匹配"的变体。

3. **爆破模式被误伤。**
   现在"爆破不自动复活"靠**两处独立的类型判断**
   （`MatchRunner.cs:2047` + `BotBrain.cs:458`）。收敛到模式层后变成一处
   （"爆破不入队"）。**如果只改了一处**，另一处的判断会因为"没人再调"而留着，
   看起来无害 —— 但如果删了 `MatchRunner` 那处而没在模式层补上
   "爆破不入队"，爆破模式会变成**回合中死人自动复活**，直接破坏回合制。

4. **`RespawnDelay <= 0f` 立即复活分支（`TeamDeathmatch.cs:296-301`）是当前的 MatchOver 漏洞。**
   它在 `OnDeath` 里**直接**调 `RespawnUnit`，不经过 `OnTick`，
   所以 `MatchMode.Tick:161` 的闸门挡不住。
   若把配置改成 0（"立即复活"）用于测试，**对局结束后死人仍会立刻站起来**，
   而且这条路径现在**没有任何测试覆盖**。收敛时把这条分支并进 `TickRespawns`
   就能顺带修掉 —— 但要知道自己在修什么，否则会以为是"顺手清理"。

5. **禁改文件的时序依赖。**
   `BotBrain.cs` 那一步是收敛的**必要环节**（机器人是最大的复活来源）。
   在禁改解除前做第 1~3 步，会得到一个**只修了 1/3 的中间态**：
   本地玩家和模式层统一了，机器人还是自己复活。
   **这个中间态比现状更危险** —— 因为看起来"已经收敛了"，
   而 §BE 那条遗留会被误标为已修。建议第 1 步做完就停，等禁改解除再做第 2 步。

6. **`_respawnTimer` 那个 bug 修不修，是设计问题不是技术问题。**
   §4.1 说明机器人现在"死了立刻站起来"。这在代码里是 bug，
   但如果玩家已经习惯了"机器人很快回来、场上一直很热闹"，
   把它修成 3 秒会让对局**明显变空**。
   **建议**：先实测 4.1 是否成立，再问设计（`docs/DESIGN.md`）TDM 期望的复活节奏，
   不要默默"修"成配置值。

---

## 6. 核查方法与可信度声明

| 结论 | 强度 |
|---|---|
| 两个配置键的实际数值（3.0 / 3.0） | **已确认**（直接读 yaml） |
| `respawn_delay_team` 有 2 个消费方、`tdm_respawn_delay` 有 1 个 | **已确认**（grep 标识符 + grep 字面量，两条都查） |
| 三条链都可达 | **已确认**（调用链逐跳 grep 到入口，`_Process` / `AddChild` / 事件订阅都对上） |
| MatchOver 后 B、C 两条链仍跑 | **已确认**（`_started` 无复位点、两条链无 MatchOver 判断、`OnMatchEnd` 只等 4 秒重载） |
| 模式层 A 的 MatchOver 闸门有效 | **已确认**（`MatchMode.cs:161`） |
| A 的闸门挡不住 `RespawnDelay<=0` 立即复活分支 | **读代码确认**（`:296-301` 不经过 `OnTick`），**未运行验证** |
| "已重新部署"播报正常情况下不出现 | **读代码确认 + 帧序论证**，**未运行验证**。反证方法：跑一局 TDM，grep 日志里 KillFeed 相关输出 |
| `BotBrain._respawnTimer` 恒 0 → 机器人立刻复活 | **读代码确认**（全仓库只有 2 处赋值，都是 `= 0f`），**未运行验证**。验证方法见 §4.1 |
| `respawn_delay_bomb` 是死键 | **已确认**（grep 全仓库，只有 yaml + 一条注释） |
| `TeamDeathmatch` 的 3 个公开复活查询接口零调用方 | **已确认**（grep 覆盖 src/tests/tools） |
| 收敛到 `ChooseSpawn` 会带回复活点重叠 | **推断**，依据是 `PickSafeSpawnFor` 注释里的踩坑记录与 `ChooseSpawn` 的打分手法对比。**必须实测** |

**没有做的事**（按硬约束）：未修改任何源文件、未 build、未跑 Godot、
未 git 操作、未碰 `BotBrain.cs` / `UnitBody.cs` / `project.godot` / `data/*.yaml`、未下载东西。
本轮唯一创建的文件是本报告。

**行号漂移警告**：核查期间 `MatchRunner.cs` 已从 2199 行变为 2213 行。
本报告所有行号是"最后一遍 grep 时的值"，**用之前请重新 grep 函数名**：
`TickLocalRespawn` / `FeedHud` / `PickSafeSpawnFor` / `VerifyAssembly` / `AttachBot` /
`TickRespawns` / `OnDeath` / `HandleDeath` / `ReadConfig` / `ChooseSpawn` / `RespawnUnit`。