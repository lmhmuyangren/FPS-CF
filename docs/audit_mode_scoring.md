# 审计报告：回合与计分逻辑（团队竞技）

日期: 2026-12-18
审查范围: `src/Modes/TeamDeathmatch.cs`、`src/Modes/MatchMode.cs`（回合/比分部分）、`data/config_global.yaml` 比分/回合配置。
为判可达性, 另外**只读**核对了 `UnitBody.cs`、`WeaponInstance.cs`、`ThrowableProjectile.cs`、
`HitscanResolver.cs`、`MatchRunner.cs`、`HudRoot.cs`、`Scoreboard.cs`、`GameConfig.cs`、`tests/SmokeTest/tdmwin.gd`。
**未修改任何源文件。**

## 0. 配置实际数值（不猜字段名，直接读 yaml 算）

| 键 | 实际值 | 备注 |
|---|---|---|
| `match.tdm_score_limit` | **50** | `>=` 判定 → 第 50 分当场结束, 不是第 51 分 |
| `match.tdm_time_limit` | **480.0** 秒 | |
| `match.tdm_respawn_delay` | **3.0** 秒 | 模式层复活队列用 |
| `player.respawn_delay_team` | **3.0** 秒 | 装配层本地复活用 —— **同一件事配了两个键**（见 D3） |
| `player.health_regen_delay` / `health_regen_rate` | 6.0 / 22.0 | 回血规则实际失效（见 D2） |
| `scoring.kill` / `scoring.headshot_kill` | **1 / 1** | 爆头不加分（见 D5） |

`GameConfig.cs` 的默认值与 yaml 一致（`TdmScoreLimit=50`、`Kill=1`、`HeadshotKill=1`、
`RespawnDelayTeam=3`），所以配置加载成功与否不影响本报告任何结论。

---

## 1. 缺陷清单（按严重度排序）

### D1 【确认】顶部比分**红蓝接反 + 蓝队恒显 0** —— `MatchRunner.ScoreOf` 用枚举值当下标

**文件:行号 + 代码原文**

`src/Game/MatchRunner.cs:2117-2123`（HUD 比分的唯一来源）：

```csharp
/// <summary>按 Team 枚举值取下标读比分 (Scores 是 int[2], Red=1 / Blue=2)。</summary>
private static int ScoreOf(RuntimeState state, Team team)
{
    int idx = (int)team;
    if (idx < 0 || idx >= state.Scores.Length) return 0;
    return state.Scores[idx];
}
```

`src/Game/MatchRunner.cs:1887`（`FeedHud` 每帧调用, `MatchRunner._Process` 无任何 MatchOver 闸门）：

```csharp
_hud.SetScore(ScoreOf(state, Team.Red), ScoreOf(state, Team.Blue));
```

**把实际数值算一遍**：

- `src/Core/RuntimeState.cs:69-70`：`Scores` 约定 **`[0]=红, [1]=蓝`**（注释原文"比分: [Red, Blue]"）。
- `src/Core/RuntimeState.cs:4-9`：`Team` 枚举 **`None=0, Red=1, Blue=2`**。
- `ScoreOf(Team.Red)` → `idx=1` → 返回 `Scores[1]` = **蓝队的分**。
- `ScoreOf(Team.Blue)` → `idx=2` → `2 >= Scores.Length(2)` → **返回 0**。

即每帧执行的是 `SetScore(蓝队分, 0)`。`src/UI/HudRoot.cs:343-349` 存进 `_redScore/_blueScore`，
`HudRoot.cs:708-720` 把 `_redScore` 画在**左侧红队色**、`_blueScore` 画在右侧：

```csharp
string redText  = _redScore.ToString();   // 实际装着蓝队分
string blueText = _blueScore.ToString();  // 实际恒 0
...
HudTokens.TextOutlined(this, redText,  new Vector2(sepX - 30f - rs.X, numY), HudTokens.TeamColor(Team.Red), ...);
HudTokens.TextOutlined(this, blueText, new Vector2(sepX + 30f, numY),        HudTokens.TeamColor(Team.Blue), ...);
```

**玩家具体会看到什么**

你玩红队。你拿的人头**全部记到顶部比分左侧（红队色）**——但那个数字其实是**蓝队**的杀数；
右侧蓝队侧**整局恒为 0**。红队自己得多少分，顶部从头到尾看不到。
结算时 `MatchEndEvent`/`MatchOutcome` 里的 `RedScore=State.Scores[0]` 是**对的**，
于是出现"结算文案说赤焰 50 分胜利、顶部比分却显示 0 : 蓝队真实分"的自相矛盾画面。

**旁证（为什么一直没被发现）**：全仓库还有**第二个** `ScoreOf` ——
`MatchMode.ScoreOf(Team)`（`MatchMode.cs:507`），它走 `ScoreIndex`（Red→0/Blue→1），**是对的**。
`Scoreboard.RedScoreNow/BlueScoreNow`（`Scoreboard.cs:254-266`）直接读 `Scores[0]/Scores[1]`，也是对的。
**唯独喂顶部 HUD 的这一条是反的** —— 三处读比分, 两处对一处错, 错的那处恰好是最显眼的。

**建议改法（不要动手改）**

`MatchRunner.ScoreOf` 改为按角色取下标：`Red → Scores[0]`、`Blue → Scores[1]`
（`int idx = team == Team.Red ? 0 : 1;`），删掉 `(int)team` 的写法与那条错误注释。
**不要**反过来改 `Scores` 的约定 —— `Attach`/`EndMatch`/`Scoreboard`/`TacticalDrawLayers`/`SnapshotMerger`
全都按 `[0]=红` 读写, 改约定要动全仓库。

**置信度：确认。** 枚举值、数组约定、写入点（`AddScore`→`ScoreIndex`）、读取点四方原文都核对过，
不依赖任何"管线可能没接线"的假设。

> **附注（测试为什么也没抓到）**：`tdmwin.gd:40-41` 采样比分用
> `mode.call("ScoreOf", 0)` / `mode.call("ScoreOf", 1)` —— 传的是裸整数当 `Team`：
> `0 → Team.None → 恒返 0`，`1 → Team.Red → 红队分`。
> 所以测试打印的"比分 0/x"实际是"(恒0, 红队分)"，**蓝队分从来没被打印过**。
> 该文件 47 行注释还写着"Team.Red=0, Team.Blue=1"，52 行又写"None=0, Red=1, Blue=2 —— 别搞错"，
> 两处自相矛盾。§AW 那张"比分分布"表采的其实只是红队分 —— 结论方向不受影响，但采样本身也是歪的。

---

### D2 【确认】`NoteDamage` **全仓库零调用方** → "脱战 6 秒回血"变成"受伤立刻回血"

**文件:行号 + 代码原文**

`src/Modes/MatchMode.cs:397-401`（写"最近受伤时刻"的唯一入口）：

```csharp
public void NoteDamage(int unitId, float amount)
{
    if (amount <= 0f) return;
    _lastDamageAt[unitId] = SimTime;
}
```

`src/Modes/MatchMode.cs:411-423`（唯一读它的地方）：

```csharp
protected bool ApplyRegen(UnitBody u, float dt)
{
    if (u == null || u.State != UnitState.Alive) return false;
    if (u.Health >= u.MaxHealth) return false;

    float last = LastDamageAt(u.UnitId);
    if (last < 0f) last = -Cfg.Player.HealthRegenDelay;   // 开局即视为"已脱战"
    if (SimTime - last < Cfg.Player.HealthRegenDelay) return false;

    float before = u.Health;
    u.SetHealth(before + Cfg.Player.HealthRegenRate * dt);
    return u.Health > before;
}
```

**可达性核查**：`grep -rn "NoteDamage" src/ tests/` 只命中**定义 + 两处注释**，零调用点。
受伤回调 `OnUnitDamagedEvent`（`MatchMode.cs:227-232`）函数体里也没调它。
于是 `_lastDamageAt` 恒空 → `LastDamageAt` 恒 `-1` → `last` 恒被置为 `-6` →
`SimTime - last = SimTime + 6 ≥ 6`，**永不** `< 6` → 提前返回永不发生。

**玩家具体会看到什么**

中弹后**不用脱离战斗、不用等 6 秒**，血量立刻以 22/秒往上爬 —— 子弹还在飞也能回。
"脱战 6 秒"这条规则**实际不存在**；`health_regen_delay: 6.0` 是死字段。
战斗节奏被破坏：挨一枪站桩 5 秒就回满（100 血 ÷ 22/秒 ≈ 4.5 秒），鼓励"中弹立刻站桩"。
`TeamDeathmatch.TickRegen`（`TeamDeathmatch.cs:156-165`）对**所有存活单位**每帧调 `ApplyRegen`，
机器人同样受益 —— 这就是 §AS 里"机器人对射却总打不完"的放大器之一（不是根因，但让交火更难出击杀）。

**建议改法（不要动手改）**

在**伤害结算处**（`UnitBody.ApplyDamage` 或 `DamagePipeline.Apply`，它们同时握着 attacker/victim）
调 `mode.NoteDamage(victim.UnitId, amount)`。`MatchMode.cs:223` 的注释
"归属由伤害管线在结算时通过 NoteDamage 显式给出"描述的正是这个意图 —— **注释写了, 线没接**。
（`OnUnitDamagedEvent` 那条路走不通：它拿不到 victim id，只能靠 `fromPos` 反推，不如结算处直接。）

**置信度：确认。** 零调用方是硬证据；`TickRegen → ApplyRegen` 每帧可达（`Rate=22>0`）。

---

### D3 【确认】复活被**两套系统并行实现**：两个配置键、两套选点逻辑竞速

**配置里同一件事配了两遍**：
- `data/config_global.yaml:11` `player.respawn_delay_team: 3.0` → 装配层用
- `data/config_global.yaml:77` `match.tdm_respawn_delay: 3.0` → 模式层用

**路径 A（模式层，所有单位含本地玩家）** — `src/Modes/TeamDeathmatch.cs:292-305`：

```csharp
protected override void OnDeath(UnitBody u)
{
    base.OnDeath(u);
    if (RespawnDelay <= 0f) { ... }
    _respawnTimers[u.UnitId] = RespawnDelay;   // ← 本地玩家也进队, 无 IsLocal 排除
}
```

**路径 B（装配层，只管本地玩家）** — `src/Game/MatchRunner.cs:1971-2001`：

```csharp
private void TickLocalRespawn(Combat.UnitBody body, Player.PlayerController ctrl)
{
    if (body.State == UnitState.Alive) { _localAwaitingRespawn = false; _localRespawnTimer = 0f; return; }
    if (ModeNode is Modes.Demolition) return;    // 只排除爆破, 不排除"对局已结束"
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

**先说清楚"不是双重复活"**：两条链各有一道 Alive 守卫 ——
`TeamDeathmatch.cs:141` `if (u == null || u.State == UnitState.Alive) continue;` 和
`MatchRunner.cs:1973` 的 Alive 早退。**谁先到期谁复活，另一方下一帧被守卫跳过**，
不会复活两次。初稿曾误判为"双重复活"，此处更正。

**真正的问题（玩家会看到什么）**：

1. **复活点选点逻辑不确定**：路径 A 用 `MatchMode.ChooseSpawn`（读全部敌方 intel），
   路径 B 用 `MatchRunner.PickSafeSpawnFor`（只读 `Known != None` 的敌方 intel，防透视口径不同）。
   两条链**每帧同速递减**（同一 delta），谁先到期取决于死亡在哪一帧被处理 ——
   本地玩家有时从"A 口径的点"复活、有时从"B 口径的点"复活，**行为随帧序漂移**。
2. **复活播报可能消失**：路径 B 先复活时，路径 A 的到期条目被 `continue` 跳过 ——
   `PublishFeed("XX 已重新部署")`（`TeamDeathmatch.cs:148`）不执行。本地玩家阵亡后
   **有时看得到、有时看不到**自己的复活播报。
3. **配置键漂移**：谁把 `tdm_respawn_delay` 改成 5 → **只有机器人等 5 秒**，
   本地玩家仍按 `respawn_delay_team` 的 3 秒复活（反之亦然）。两个键各管一半单位，
   改任何一个都只改"半局"，而且**没有任何报错**。
4. **对局结束后本地玩家仍会复活**：`FeedHud`/`TickLocalRespawn` 无 MatchOver 闸门
   （`MatchRunner._Process` 全程不查 MatchOver），而模式层 `MatchOver` 后 `OnTick` 早退。
   时间到/分满那一刻本地玩家若正躺着，**结算展示的 4 秒里**他会被路径 B 复活并站起来。

**建议改法（不要动手改）**

**只留一条复活路径**：本地玩家与机器人统一走模式层 `_respawnTimers`，
把 `TickLocalRespawn` 降级为"只喂 HUD 倒计时、不自己 Respawn"；
或者模式层跳过 `IsLocalController`、由装配层独家负责。
同时把两个配置键**合并成一个**（保留 `match.tdm_respawn_delay`，删 `player.respawn_delay_team`
或让它做别名），消灭"改一个键只改半局"的漂移面。

**置信度：确认**（两条链的触发点、守卫、帧序都读了原文；"不会双重复活"也一并核实）。

---

### D4 【确认】对局结束后**比分还在涨**：`AddScore`/`OnKilled` 无 MatchOver 闸门，结算快照与顶部比分分叉

**文件:行号 + 代码原文**

计分链全程不查 MatchOver：
- `src/Modes/MatchMode.cs:510-516` `AddScore`：只查下标与 points，**不查 MatchOver**；
- `src/Modes/TeamDeathmatch.cs:227-250` `ScoreKill`：同上；
- `src/Modes/MatchMode.cs:271-300` `OnUnitDied` → `OnKilled`：死亡事件照常进计分链。

而 `MatchRunner._Process`（1811-1868）**没有任何 MatchOver 判断**：
单位继续挨打、`FeedHud` 每帧继续喂比分（1887）、`OnMatchEnd` 之后 4 秒才重载场景
（`MatchRunner.cs:1028-1035` `CreateTimer(4.0)`）。

结算快照在 `EndMatch` 当场冻结（`MatchMode.cs:579-591`）：

```csharp
var outcome = new MatchOutcome(winner, reason,
    State.Scores[0], State.Scores[1], RoundsPlayed, ModeId);   // ← 冻结此刻
...
Bus.Publish(new MatchEndEvent { ..., RedScore = State.Scores[0], BlueScore = State.Scores[1] });
```

**玩家具体会看到什么**

时间到（或分满）后 4 秒结算窗口里，场上战斗**没停**：再击杀一个，
`State.Scores` 继续涨、顶部比分继续跳 —— 但结算文案（`MatchEndEvent` 里冻结的那份）
**停在旧值**。玩家看到"结算说 48:49 赤焰胜，顶部分却跳成 50:49"。
配合 D1，这两串数字还各自错着，错上叠错。

**建议改法（不要动手改）**

二选一并写进注释：
1. `MatchOver` 后拒绝计分：`AddScore`/`ScoreKill` 开头 `if (MatchOver) return 0;`
   （最干净，结算即终态）；
2. 或结算窗口内停止战斗（给单位上无敌/停火），让"结束后 4 秒"名副其实。
当前"战斗继续 + 快照冻结"是三者里最差的组合 —— 两边都想要，哪边都没落着。

**置信度：确认**（机制三方都读了原文；"4 秒内再出一次击杀"在真实对局里完全可达 ——
时间到那一刻双方交火正酣是常态）。

---

### D5 【确认】`headshot_kill` 与 `kill` 都是 1 —— 爆头零加分，配置形同虚设

**文件:行号 + 代码原文**

`data/config_global.yaml:91-92`：`kill: 1`、`headshot_kill: 1`。
`src/Modes/TeamDeathmatch.cs:239-241`：

```csharp
int points = headshot ? HeadshotKillScore : KillScore;
if (points <= 0) points = KillScore;      // 表里配了 0 就回退到基础分
if (points <= 0) return 0;
```

**玩家具体会看到什么**

爆头击杀与打身体**加分完全一样（各 +1）**。`headshot_kill` 这个配置项存在，
但数值与 `kill` 相同 → "爆头更值"的设计意图没落地。玩家爆头后看击杀播报有"◈爆头"标记、
听得到爆头音，**比分上却毫无区别** —— 正反馈断在最后一环。

**建议改法（不要动手改）**

这是**配置数值**问题，不是代码 bug：把 `headshot_kill` 调到 > `kill`（如 2）即可。
代码侧 `points<=0 回退` 只防"配 0"，防不了"配成一样" —— 后者只能靠配置者注意。
若想让代码兜底，可在 `OnStart` 校验 `HeadshotKill >= Kill` 并打警告。

**置信度：确认**（数值直接读自 yaml，行为由代码确定）。

---

### D6 【可疑】`MatchMode.Tick` 把单帧 delta 钳到 0.1 秒 —— `time_scale` 加速下**对局时长随帧率变**

**文件:行号 + 代码原文**

`src/Modes/MatchMode.cs:152-163`：

```csharp
public void Tick(float delta)
{
    if (delta < 0f || float.IsNaN(delta)) return;
    // 单帧上限 0.1s: 掉帧/切后台时不要一次推进好几秒, 否则倒计时会跳过阶段。
    float dt = delta > 0.1f ? 0.1f : delta;
    ...
}
```

`src/Game/MatchRunner.cs:1866` 传入的是 `_Process` 的 **scaled delta**（受 `Engine.time_scale` 影响）。

**把数值算一遍（并更正初稿的错误）**：
- `time_scale=12` 时 scaled delta = `12/fps`。fps > 120 → delta < 0.1，**不触发钳制**，
  480 秒对局 ≈ 40 真实秒。§AS 日志"`观察 39.931s 后: MatchOver=true`"恰好 = 480/12 ——
  证明 headless 环境帧率 >120，没被钳。**初稿"960 秒"的推算是错的，此处更正。**
- fps ≤ 120 → delta ≥ 0.1 → **触发钳制**：60fps 时每帧只推进 0.1 模式秒，
  对局实际要 `480 / (0.1×60) = 80` 真实秒；30fps 则要 160 秒。
- 也就是说：**同一份 time_scale，对局时长随帧率变化**，钳制把"加速"偷偷改成了"按帧率定速"。
- 普通玩家（time_scale=1）只有 fps<10 才会碰到钳制 —— 那正是注释想防的场景，**对玩家无害**。

**玩家/测试具体会看到什么**

对最终玩家不可见；对**所有调高 time_scale 的自动化测试**可见：
`tdmwin`/`bomb` 等测试里"480 秒对局"的真实时长取决于跑测试那台机器的帧率，
**时间边界类断言（时间到、最后一秒击杀）在这些测试里全部失真**。

**建议改法（不要动手改）**

钳制本意是防"掉帧/切后台一次推进好几秒"，但它误伤了合法的 time_scale。
更稳的做法：钳"真实增量"而非 scaled 值，或给钳制上限乘上一个允许的时间缩放系数；
**至少**在注释里写明"此钳制会改变 time_scale 较高时的对局时长"，
否则下一个调 time_scale 的人还会把失真数据当真实行为。

**置信度：可疑**（代码形态确认、数值可复算，但玩家不可见，只影响测试可信度）。

---

### D7 【可疑·当前不可达】`ScoreLimit <= 0` 时**静默放弃**分数上限判定

**文件:行号 + 代码原文** — `src/Modes/TeamDeathmatch.cs:176`：

```csharp
if (ScoreLimit <= 0) return;          // 配 0 就完全不判上限, 无任何提示
```

**可达性核查**：当前配置 `tdm_score_limit: 50`，**不触发**。只有被改成 0/负数才可达。

**玩家具体会看到什么**（若被配成 0）："打到 50 分"目标**静默消失**，
对局只能等 480 秒时间到，没有任何警告。

**建议改法（不要动手改）**：`OnStart` 里校验上限为正，否则打警告或拒绝开局。

**置信度：可疑**（形态确认，当前配置下**不可达**，属防御性建议 —— 按 §AQ3 纪律如实标注）。

---

### D8 【可疑】两条"平局"路径的 `OutcomeReason` 表达不统一

**文件:行号 + 代码原文**

分数上限同分冲线（`TeamDeathmatch.cs:178-183`）传 `ScoreLimit + Team.None`：

```csharp
if (red >= ScoreLimit && blue >= ScoreLimit)
{
    // 同一帧双方都冲线: 分高者胜, 同分平局
    FinishByScore(red == blue ? Team.None : (red > blue ? Team.Red : Team.Blue),
        OutcomeReason.ScoreLimit);
}
```

时间到同分（`TeamDeathmatch.cs:189-194`）传 `Draw`：

```csharp
FinishByScore(winner, red == blue ? OutcomeReason.Draw : OutcomeReason.TimeUp);
```

而 `MatchMode.EndMatch:577` 的归一化**只认 `Draw`**：

```csharp
if (reason == OutcomeReason.Draw) winner = Team.None;
```

"同分冲线"那行的 `Team.None` 是调用方**自己传进来的**，没走归一化。当前两边都显示平局、
行为一致；但将来谁收紧 `EndMatch`（比如"非 Draw 一律不许 None"），会先炸到前者。

**建议改法（不要动手改）**：同分一律传 `OutcomeReason.Draw`，让 `EndMatch` 成为唯一归一化出口。

**置信度：可疑**（当前行为正确，属语义一致性隐患，非可见缺陷）。

---

### D9 【可疑】复活**不补弹药**：血/甲回满，弹匣与备弹原样保留

**文件:行号 + 代码原文**

`src/Combat/WeaponInstance.cs:822-832`（复活时武器只重置这些）：

```csharp
public void ResetForRespawn()
{
    CancelReload();
    State = WeaponState.Idle;
    Recoil.Reset();
    CurrentSpreadDeg = Def != null ? Def.SpreadBase : 0f;
    _triggerHeld = false;
    _triggerHeldPrev = false;
    _cooking = false;
    _cookTime = 0f;
}
```

`src/Player/PlayerController.cs:1150-1160` 的 `Respawn` 对每个槽位只调它 ——
**没有任何弹药回满**。（两条复活路径最终都走这里，见 D3。）
对照：`UnitBody.Respawn`（`UnitBody.cs:355-378`）把 `Health = MaxHealth; Armor = MaxArmor` **全回满**。

**玩家具体会看到什么**

带着空弹匣阵亡 → 复活后**弹匣仍是空的**；备弹也是死时的剩余。
若死时 0 弹且备弹 0（步枪打空是常事），**落地后一秒钟都打不了**，
只能切刀摸回去 —— 而血条护甲却是满的，玩家会困惑"为什么满血却开不了枪"。
设计意图不明（也可能就是"弹药不补"的硬核设定），所以标可疑；
但"血甲全回满、弹药一动不动"的**不对称**本身值得产品侧拍板。

**建议改法（不要动手改）**

若意图是"复活补满"：`ResetForRespawn` 里补 `Load(Def, true)` 式的弹药回满
（注意 §AY 的教训：`Load` 第二参传 `true` 才是补满，`false` 是切枪不补）。
若意图是"不补"：在复活注释里写明，并考虑给复活者一把满弹副武器兜底。
**改动归属在 `PlayerController`/`WeaponInstance` 负责人名下**，本条只登记接口请求。

**置信度：可疑**（代码行为确认；是否算缺陷取决于未写明的设计意图）。

---

## 2. 明确"不是缺陷"的几条（防止下一轮白改）

按 §AQ3 纪律，以下各条初查可疑、复核后**确认无害**：

1. **`ScoreKill` 友军伤害加分方向**（`TeamDeathmatch.cs:234-237`）：注释"友军伤害给对手队加分"
   与代码 `teamKill || attacker.Team == victim.Team → Opposite(attacker.Team)` **一致**，
   方向也对。不是"注释与代码相反"。
2. **自杀/环境死亡不计分**（`TeamDeathmatch.cs:281` `if (byUnitId < 0) return;`）：有意为之，
   注释写明。"同归于尽"不会给对面乱加分，行为正确。
3. **`TickScoreLimit` 的比分快照去重**（`TeamDeathmatch.cs:173`）：只省每帧扫描，
   比分变化当帧必进判定，**不漏判**。
4. **时间到 vs 分满同帧的优先级**：`OnTick` 顺序是 `TickTimer → TickRespawns → TickRegen →
   TickScoreLimit`（`TeamDeathmatch.cs:99-102`），时间到先 `EndMatch`（置 MatchOver），
   随后 `TickScoreLimit` 即便也调 `FinishByScore` 也会被 `EndMatch:573` 的幂等挡掉。
   **优先级明确：时间到 > 分满**，不是未定义行为。（代价是同帧双达成时播报"时间耗尽"
   而非"达到比分上限" —— 可接受，但值得知道。）
5. **`>=` vs `>` 的胜负边界**：`red >= 50` 在第 50 分**当场**结束（不是第 51 分），
   符合"先到 50 分"的直觉；`FinishByTime` 用 `>` 配 `==` 平局分支，也自洽。
   唯一要记的是 D1 —— 边界判得对，但**显示**是反的。
6. **`Attach` 里比分归零**（`MatchMode.cs:112-113`）与 `OnStart` 快照
   （`TeamDeathmatch.cs:82-83`）顺序正确（装配层 `Attach → AddChild → Start`），
   不会把上一局比分带进来。

---

## 3. 汇总

| # | 缺陷 | 类别 | 玩家可见 | 置信度 |
|---|---|---|---|---|
| D1 | 顶部比分红蓝接反 + 蓝队恒显 0 | 该显示没显示/显示错 | **是** | **确认** |
| D2 | `NoteDamage` 零调用 → 回血无冷却 | 该等没等 | **是** | **确认** |
| D3 | 双复活系统竞速：两配置键/两套选点/播报漂移/结束后仍复活 | 状态复位 | **是** | **确认** |
| D4 | 对局结束后比分继续涨，与结算快照分叉 | 该清没清 | **是** | **确认** |
| D5 | `headshot_kill==kill`，爆头不加分 | 该加没加够 | **是** | **确认** |
| D6 | 0.1s 钳制使 time_scale 下对局时长随帧率变 | 时间边界 | 否（测试可见） | 可疑 |
| D7 | `ScoreLimit<=0` 静默放弃上限判定 | 胜负边界 | 否（当前不可达） | 可疑 |
| D8 | 两条平局路径 Reason 表达不统一 | 语义一致性 | 否 | 可疑 |
| D9 | 复活不补弹药（血甲回满、弹药不动） | 状态没复位 | **是**（若意图为补） | 可疑 |

**修复顺序建议**：D1（一眼可见的比分错乱）→ D4（结算分叉）→ D3（复活竞速）→ D2（回血规则）
→ D5（一行配置）。D6/D7/D8/D9 是隐患或待拍板项，可排后。

**可达性自检**（对应 §AQ3 教训）：D1/D2/D3/D4/D5 均构造出可达场景
（正常开一局、中弹一次、阵亡一次、时间到后补一枪、爆头一次），
**不依赖"某管线已接线"的假设**；D6 仅 time_scale 调高时可见；D7 当前配置下不可达。
初稿中"本地玩家被双重复活"与"960 秒对局"两条推算经复核**有误，已在本版更正**
（前者被 Alive 守卫挡住，后者被 §AS 日志的 39.9s 实测数据证伪）。