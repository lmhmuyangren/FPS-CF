# 核查报告：`audit_mode_scoring.md` 的 D3 / D4 / D5

日期: 2026-12-18
方法: 只读走调用链，逐条给 `文件:行号 + 代码原文`。未修改任何源文件，未 build，未跑 Godot。
判定口径: **确认** = 走通了完整可达路径；**部分成立** = 机制成立但玩家可见后果与报告不符；
**不成立** = 走不出可达场景。

## 结论速览

| 条目 | 报告判定 | 核查判定 | 差异 |
|---|---|---|---|
| D3 两套复活系统并行 | 确认 | **确认** | 子结论 4 的行号引用错，且"结算展示的 4 秒里"玩家看不到比分 —— 见下 |
| D4 结束后比分还在涨 | 确认 | **部分成立** | "还在涨"成立；"结算文案停旧值"**玩家看不到**（快照零 UI 消费方） |
| D5 爆头零加分 | 确认 | **确认（但性质要降级）** | 数值确认 1/1；§BA 修好后爆头已有 3.4 倍伤害，这条不再是"零反馈" |

---

## D3 —— 复活被两套系统并行实现

### (a) 两套计时器真的都在跑吗？→ **是，确认**

**路径 A（模式层，所有单位含本地玩家）** — `src/Modes/TeamDeathmatch.cs:292-305`：

```csharp
protected override void OnDeath(UnitBody u)
{
    base.OnDeath(u);
    if (RespawnDelay <= 0f) { ... }
    _respawnTimers[u.UnitId] = RespawnDelay;   // ← 无 IsLocalController 排除
}
```

`RespawnDelay => Cfg.Match.TdmRespawnDelay`（`TeamDeathmatch.cs:37`），读 `tdm_respawn_delay`。
递减在 `TickRespawns`（`TeamDeathmatch.cs:125-150`），由 `OnTick`（`TeamDeathmatch.cs:97-102`）调。

**路径 B（装配层，只管本地玩家）** — `src/Game/MatchRunner.cs:2024-2053`：

```csharp
private void TickLocalRespawn(Combat.UnitBody body, Player.PlayerController ctrl)
{
    if (body.State == UnitState.Alive) { ... return; }
    if (ModeNode is Modes.Demolition) return;    // 只排除爆破
    if (!_localAwaitingRespawn) {
        _localAwaitingRespawn = true;
        _localRespawnTimer = GameConfig.Current?.Player.RespawnDelayTeam ?? 3f;
    }
    _localRespawnTimer -= _lastDelta;
    if (_localRespawnTimer > 0f) return;
    Vector3 pos = PickSafeSpawnFor(body.Team);
    ...
    ctrl.Respawn(pos, yaw);
}
```

由 `FeedHud`（`MatchRunner.cs:1980`）逐帧调用，`FeedHud` 由 `_Process`（`MatchRunner.cs:1907`）无条件调用。

**"同速递减"也确认**：路径 B 用 `_lastDelta`（`MatchRunner.cs:1869`，原始 `delta`）；
路径 A 用 `m.Tick((float)delta)`（`MatchRunner.cs:1919`）→ `MatchMode.Tick` 里
`float dt = delta > 0.1f ? 0.1f : delta;`（`MatchMode.cs:155`）→ `OnTick(dt)`。
60 FPS 下两者同为 0.0167s；**只有单帧 > 0.1 秒时两者才分叉**（路径 A 被钳、路径 B 不被钳）。
报告把这点归到 D6，此处不重复计。

**两个配置键也确认是两个独立读取点**（不是别名）：
- `data/config_global.yaml:11` `respawn_delay_team: 3.0` → `GameConfig.cs:120` → `MatchRunner.cs:2038`
- `data/config_global.yaml:77` `tdm_respawn_delay: 3.0` → `GameConfig.cs:240` → `TeamDeathmatch.cs:37`

全仓库 `RespawnDelayTeam` 只有 **1 个**读点，`TdmRespawnDelay` 只有 **1 个**读点（grep 确认）。
→ 报告"改一个键只改半局、无报错"**成立**。

### (b) Alive 守卫真的挡住了双重复活吗？→ **是，报告自我更正是对的**

两道守卫都读到原文：
- `TeamDeathmatch.cs:141` `if (u == null || u.State == UnitState.Alive) continue;`
- `MatchRunner.cs:2026` `if (body.State == UnitState.Alive) { ...; return; }`

`UnitBody.Respawn` 里 `State = UnitState.Alive`（`UnitBody.cs:354`），
`PlayerController.Respawn`（`PlayerController.cs:1150-1152`）第一行就是 `Body?.Respawn(...)`
—— 所以任一条链复活后，`UnitBody.State` 立刻变 Alive，另一条链下一帧被自己的守卫挡掉。
**"双重复活"确实不成立**，报告已自行更正，这一处它是对的。

### (c) 玩家实际会看到什么？

**报告的 3 条子结论我逐条核**：

1. **选点口径不同 → 确认。**
   路径 A `MatchMode.ChooseSpawn`（`MatchMode.cs:646`）→ `NearestEnemyDistanceTopDown`
   （`MatchMode.cs:693-708`）：`if (i.Team != foe) continue; if (i.State != UnitState.Alive) continue;`
   —— **读全部存活敌方，不看 `Known`**。
   路径 B `PickSafeSpawnFor`（`MatchRunner.cs:2080`）：
   `if (u.Team != team && u.Team != Team.None && u.Known != IntelSource.None) enemies.Add(pos);`
   —— **只读 `Known != None` 的敌方**。
   两套判据确实不同，"复活点随帧序漂移"**成立**。

2. **复活播报有时消失 → 确认。**
   `PublishFeed($"{intel.Name} 已重新部署")` 在 `TeamDeathmatch.cs:148`，位于
   `continue`（:141）**之后**。路径 B 先复活 → 路径 A 的条目被 `continue` 跳过 → 播报不发。
   反向（A 先到）则 `OnDeath` 的条目已 `Remove`，B 只静默复活。
   **成立。**

3. **"对局结束后 4 秒内本地玩家仍会被复活站起来" → 机制成立，但报告给的因果链有一处错，
   且玩家可见性远弱于报告暗示。**

   - **机制部分：确认可达。** `MatchRunner._Process` 全程不查 MatchOver
     （grep `MatchOver|_matchOver|matchEnded` 在 `MatchRunner.cs` **零命中**）；
     `TickLocalRespawn`（`MatchRunner.cs:2033`）**只排除 Demolition，不排除"对局已结束"**。
     所以 MatchOver 之后本地玩家若正躺着，B 链仍会走完 3 秒并调 `ctrl.Respawn`。
     而模式层 `MatchMode.Tick:161` `if (MatchOver) return;` → `OnTick` 不再跑 →
     A 链的 `TickRespawns` **停摆**，`_respawnTimers` 里的条目**永久滞留**。

   - **报告因果链错在哪**：报告写"`FeedHud`/`TickLocalRespawn` 无 MatchOver 闸门，
     而模式层 `MatchOver` 后 `OnTick` 早退" —— 这句话本身对，但它**没有解释为什么玩家会看到
     本地玩家站起来**。真正的关键是 `MatchRunner._Process` 里
     **`FeedHud(state)`（:1907）在 `m.Tick()`（:1919）之前**：B 链的复活**不受**
     `MatchOver` 影响，A 链受影响 —— 这才是"结束后还复活"的成因。报告引对了行号，
     但把成因归给了错的对比对象。

   - **玩家可见性：远弱于报告暗示。** 结算窗口里唯一的视觉变化是
     **场景 4 秒后 `ReloadCurrentScene()`**（`MatchRunner.cs:1084-1086`）。
     全仓库**没有任何结算/结果界面**（`src/UI/` 下无 Result/EndScreen，
     grep `结算|Outcome` 在 `src/UI/` 零命中）。玩家看不到比分变化，只看到
     "我躺着→突然站起来→紧接着整局重载"。
     另外 `LocalRespawnCountdown()`（`TeamDeathmatch.cs:326`）**零调用方**，
     HUD 倒计时走的是 B 链自己的 `_localRespawnTimer`（`MatchRunner.cs:1985`）——
     所以倒计时数字**不会**因为 A 链停摆而卡住。
     → 这是**代码卫生问题（滞留字典 + 双实现）**，不是玩家可感知的缺陷。

**D3 判定：确认（两套系统并行 + 配置键漂移 + 播报漂移，三条都可达）**，
但**严重度应从"玩家可见缺陷"下调为"架构债"**：唯一声称的玩家可见后果（结束后复活）
在无结算界面的前提下几乎不可感知。

---

## D4 —— 对局结束后比分还在涨

### (a) `EndMatch` 之后真的还在计分吗？→ **是，确认**

`AddScore`（`MatchMode.cs:546-553`）：

```csharp
public int AddScore(Team t, int points)
{
    int i = ScoreIndex(t);
    if (i < 0 || points == 0) return 0;
    State.Scores[i] += points;
    return State.Scores[i];
}
```

只查下标与 `points`，**不查 MatchOver**。`ScoreKill`（`TeamDeathmatch.cs:227-250`）同样不查。

计分链是**事件驱动**的，不走 `MatchMode.Tick`，所以 `MatchMode.cs:161` 的
`if (MatchOver) return;` **拦不住它**：
`UnitBody.ApplyDamage`（`UnitBody.cs:324`）→ `Kill`（:340）→ `Died?.Invoke`（:352）
→ `MatchMode.OnUnitDied`（:301，注册于 `RegisterUnit` 的 `u.Died += OnUnitDied`，:194）
→ `OnKilled`（:320）→ `TeamDeathmatch.OnKilled`（:277）→ `ScoreKill`（:287）→ `AddScore`（:243）。

**可达性额外确认两点**（避免"读代码觉得会这样"）：
- 战斗没停：`UnitBody.ApplyDamage:326` 只要求 `State == Alive`，**不查对局状态**；
  武器路径 `WeaponInstance.cs:382-384` / `ThrowableProjectile.cs:242-244` 同理。
- 机器人还在打：`BotBrain` 里 grep `MatchOver|_over|Enabled` **零命中** ——
  机器人完全不知道对局已结束。

→ **"MatchOver 后再击杀一次，`State.Scores` 继续涨"确认可达。**

顺带确认 D4 里那句"分满那一刻"也成立：`TickScoreLimit`（`TeamDeathmatch.cs:176-186`）
用 `>=`，而 `EndMatch`（`MatchMode.cs:609`）`if (MatchOver) return;` 幂等 ——
所以结束后再涨的分**不会**触发第二次结束，只会静静把 `Scores` 推高。

### (b) 结算快照真的当场冻结吗？→ **冻结本身确认，但它没有任何消费者**

`EndMatch`（`MatchMode.cs:607-631`）当场构造快照并广播：

```csharp
var outcome = new MatchOutcome(winner, reason,
    State.Scores[0], State.Scores[1], RoundsPlayed, ModeId);   // :615 冻结此刻
...
Bus.Publish(new MatchEndEvent { ..., RedScore = State.Scores[0], BlueScore = State.Scores[1] });  // :621
```

`MatchOutcome` 是 `readonly struct`（`MatchOutcome.cs:37`），字段全只读 —— 冻结确认。

**但这是 D4 的关键破口**：这两个快照**都没有任何 UI 消费方**。
- `MatchOutcome`：唯一流向 `mode.OnMatchEnd += outcome => { GD.Print(...); CreateTimer(4.0) ... }`
  （`MatchRunner.cs:1081-1087`）—— **只打了一行日志，然后等场景重载**。
  `outcome.ToString()`（含比分的"结算文案"，`MatchOutcome.cs:78`）只进 `GD.Print`（`MatchMode.cs:629`）。
- `MatchEndEvent`：grep 全仓库，`EventBus.MatchEnd` 事件的**订阅方为零**
  （`GameEvents.cs:155` 声明、:171 发布）。
  唯一沾到 "MatchEnd" 的另两处都不是它：`NetContracts.cs:594,773,893` 与
  `SnapshotMerger.cs:581` 走的是**网络枚举** `GameEventKind.MatchEnd`（另一套东西），
  `tests/NetContractsSmoke/Program.cs:105,226` 只测该枚举的序列化往返。
  → **`Bus.Publish(new MatchEndEvent{...})` 发出去没有任何人收。**

### (c) 玩家看到的两处数字真的会不一致吗？→ **看不到"结算文案"，但能看到"HUD 与计分板分叉"**

报告说"玩家看到结算说 48:49、顶部分跳成 50:49" —— **这个具体画面不成立**：
结算文案只存在于控制台日志，玩家屏幕上没有它。

**但报告想表达的"同一局里两处比分不一致"仍然成立，只是错在另一对读点上**：

| 读点 | 数据来源 | MatchOver 后 |
|---|---|---|
| HUD 顶部分（`MatchRunner.cs:1940` → `ScoreOf`，:2188 已是修好的显式 switch） | 实时 `state.Scores[]` | **继续涨** |
| 计分板（`Scoreboard.cs:254-266` `RedScoreNow`/`BlueScoreNow`） | 实时 `st.Scores[0]/[1]` | **继续涨** |
| 冻结快照（`MatchOutcome.cs:46,49`） | `EndMatch` 当场拷贝 | **停在旧值** |
| 控制台 `[结算]` 行（`MatchOutcome.cs:78`） | 冻结快照 | **停在旧值** |

按 Tab 看计分板 / 看顶部 HUD 的玩家，会看到比分在"对局已结束"的播报之后继续跳动 4 秒，
而控制台里的终局数字与屏幕上的不一样。→ **分叉确认存在，只是玩家面对的是
"实时 vs 日志"，不是报告写的"实时 vs 结算界面"。**

**D4 判定：部分成立。**
- "结束后还在计分"：**确认可达**（战斗不停 + 机器人不停 + `AddScore` 无闸门，三条都读了原文）。
- "顶部比分跳变"：**确认**（`FeedHud` 每帧喂实时 `Scores`，`HudRoot.SetScore` 有变化就 `QueueRedraw`，
  `HudRoot.cs:343-349`）。
- "结算文案停旧值"：**机制成立但玩家不可见** —— 快照零 UI 消费方，只在 `GD.Print`。
- 修法建议（`AddScore` 开头 `if (MatchOver) return 0;`）**依然正确且够用**，
  因为它同时消除"屏幕数字继续涨"和"屏幕 vs 日志分叉"。

---

## D5 —— `headshot_kill` 与 `kill` 都是 1

### 数值确认（直接读 yaml，不猜字段名）

`data/config_global.yaml:90-92`：

```yaml
scoring:
  kill: 1
  headshot_kill: 1
```

`GameConfig` 默认值一致：`GameConfig.cs:313` `public int HeadshotKill = 1;`，
`GameConfig.cs:324` `HeadshotKill = MatchConfigGlobal.I(d, "headshot_kill", HeadshotKill);`
→ **配置加载失败也不改变结论**，报告这一句核对无误。

### 代码确实按这两个键分别加分 —— 确认

`TeamDeathmatch.cs:39-43`：`KillScore => Cfg.Scoring.Kill`、`HeadshotKillScore => Cfg.Scoring.HeadshotKill`。
`TeamDeathmatch.cs:239-242`：

```csharp
int points = headshot ? HeadshotKillScore : KillScore;
if (points <= 0) points = KillScore;      // 表里配了 0 就回退到基础分
if (points <= 0) return 0;
```

`headshot` 一路从 `UnitBody.Kill(byUnitId, headshot)`（`UnitBody.cs:340,352`）
经 `OnUnitDied`（`MatchMode.cs:301`）传到 `TeamDeathmatch.OnKilled`（:277）再到 `ScoreKill`。
→ **"爆头与打身体各 +1"确认。**

### §BA 之后这条还算缺陷吗？→ **算，但严重度必须下调；报告现在的措辞已经不准确**

§BA 把爆头伤害从 1.00 倍修到 **3.40 倍**（`ISSUES_LOG.md:4883`，
`data/config_global.yaml:146` `headshot_mult: 3.4`；实现见 `DamagePipeline.Apply`
（该类就定义在 `src/Combat/UnitBody.cs:63`，倍率在 `UnitBody.cs:91`
`if (req.Headshot) dmg *= HeadshotMultOf(req.WeaponId);`，倍率查表在 `UnitBody.cs:107`）。
这把 D5 的**性质改了**：

- **修 §BA 之前**：爆头 = 播报多两个字 + 一声 ding，**伤害和加分都一样** → 爆头**真的**零正反馈，
  报告"正反馈断在最后一环"的措辞是准的。
- **修 §BA 之后**：爆头有 **3.4 倍伤害**这一条**强得多的**正反馈 ——
  实测量到躯干 21.7 / 爆头 73.8（`ISSUES_LOG.md:4881`）。玩家爆头能明显感到"这枪更狠、
  杀人更快"。此时"比分只多 1 分"不再是"零加分"，而是**"比分维度的奖励缺位"**。

**我的判断**：

1. **这条仍然是缺陷，但不是"零反馈"级缺陷。** 应重新定性为
   **"计分维度未体现爆头技巧"** —— 伤害已经奖励爆头，比分没有。属于**数值调优**，
   不是 bug。建议严重度从"确认缺陷"降到"配置调优建议"。
2. **报告里"听得到爆头音、比分却毫无区别"这句话现在半错了** —— "毫无区别"不成立，
   伤害上有 3.4 倍区别。
3. **"一行可修"这个结论我同意**：把 `headshot_kill` 调到 2 即可，无需改代码。
   代码侧 `points<=0 回退`（`TeamDeathmatch.cs:240`）只防"配 0"，
   防不了"配成一样"，报告这点核对无误。
4. **顺带核出一个报告没提的相关点**：`docs/DESIGN.md:359` 写的是
   `击杀 → 比分+1`，即**设计文档本身就没有给爆头额外比分**。
   所以严格说这不是"设计意图没落地"，而是**"设计文档与配置项 `headshot_kill` 自相矛盾"**
   —— 配置里有这个键、代码支持它、文档说 +1。要改的话得先定哪边是权威。
   这一点比"改个数字"更值得先决定。

---

## 附：与 §BE 遗留清单的对照

`ISSUES_LOG.md:4890-4892` 已把 D3、D4 记为"本轮未修的遗留"，与本次核查结论一致：

- "两套复活系统并行（各一个 3 秒计时器、两个配置键）。Alive 守卫挡住了双重复活，
  但复活点会随帧序漂移、改配置只改半局" —— **三条全部核实成立**。
- "`AddScore` 无 MatchOver 闸门 —— 对局结束后比分还在涨" —— **核实成立**。

本轮新查出、§BE 与 `audit_mode_scoring.md` **都没记**的两条：

1. **`MatchEndEvent` 全仓库零订阅方**（`GameEvents.cs:155`）。
   这是 §BB 那类"第三列断裂"的同一形态：事件定义了、发布了、字段填对了，
   **但没有任何人听**。`MatchOutcome.RedScore/BlueScore` 因此同样无 UI 出口。
   → 任何"结算界面"相关的验收项，当前都**无界面可验**。
2. **`TeamDeathmatch.LocalRespawnCountdown()`（:326）零调用方**，
   `RespawnCountdown(int)`（:322）也**只有它自己调**。
   HUD 复活倒计时走的是 `MatchRunner._localRespawnTimer`（:1985）——
   模式层的复活队列对 HUD **完全不可见**。这条正好说明 D3 里
   "路径 A 停摆会不会卡住倒计时"的答案是**不会**（因为 HUD 从来不读 A）。

---

## 核查方法与边界

- 全部结论基于 `grep` 定位 + `sed` 读原文，未依赖行号记忆
  （`MatchMode.cs` 本轮改过，所有引用都用函数名重新定位）。
- **只读**：未修改任何源文件、未 build、未跑 Godot、未做 git 操作。
  按要求未触碰 `MatchRunner.cs` / `UnitBody.cs` / `PlayerController.cs` / `HudRoot.cs`
  的写权限（仅读）。
- **未能验证的部分**：本轮不允许跑游戏，所以"4 秒内再出一次击杀"是
  **按代码路径判定可达**（战斗与 AI 均无 MatchOver 闸门），
  **不是探针实测**。若要坐实，需要跑一局 `tdmwin` 并把时限调到 5 秒、
  在结束时保持交火，同时打印 `State.Scores` 与 `MatchOutcome` 两份快照。