# 复活收敛现状核查（2026-12-18 19:36）

> 任务：**只核查、只报告，不改代码。**
> 未修改任何源文件、未 build、未跑 Godot、未 git 操作。
> 未碰 `HudTokens.cs` / `HudRoot.cs` / `project.godot` / `data/*.yaml`。
> 本轮唯一创建的文件就是本报告。
>
> 行号取自 19:36 那一遍 grep。**行号会漂**，用之前请重新 grep 函数名。

---

## 0. 一句话结论

**做完了，而且比任务书要求的更彻底 —— 但收尾是残缺的，而且缺的正好是最危险的那部分。**

三条链已经真的删到一条了（不是"看起来收敛"），选点策略也**先**换成了硬淘汰
（顺序是对的，没踩回老坑）。但：

1. **没有任何报告** —— `docs/fix_respawn.md` 不存在。
2. **ISSUES_LOG 里也没有条目** —— 最后一节是 §BR（HUD 描边），§BE 那条遗留
   没有被标记为已修。下一个人读日志会以为还是三套并行。
3. **验证探针 `src/ProbeRS/RSProbe.cs` 在本轮核查期间被删了**（19:25 还在，19:35 已消失），
   而 `MatchMode.cs:722` 的注释仍然引用它当"实测依据"。
   → 那个"硬淘汰 2.69m / 打分法 0.00m"的数字**现在无法复现，也无法回归**。
4. **`TeamDeathmatch.OnDeath` 一行都没动**（mtime 02:56，比其它文件早 16 小时）
   → 核查报告第 1 步和第 4 步（反向断言）**都没做**，两个 MatchOver 洞原样留着。
5. **核查报告风险点 5 预言的那个中间态确实出现了**，而且方向反了：
   不是"只修 1/3"，是"全修了但零回归保护 + 零文档"。

---

## 1. 问题 1：`docs/fix_respawn.md` 存在吗

**不存在。**

```
$ ls docs/fix_*
docs/fix_bot_yaw.md          ← 只有这一个

$ find . -iname "*fix_respawn*" -not -path "./.godot/*"
（空）
```

`docs/` 里与复活相关的文档只有核查报告本身：`docs/audit_respawn.md`（17:49）。
`docs/fix_bot_yaw.md` 是别的任务（机器人 Yaw）。

**所以问题 1 的答案是：那个智能体没写报告。**
这不代表它没干活 —— 代码确实改了（见下）—— 只代表**它的结论没有落在纸上**，
而"结论没落纸"在这个项目里是有代价的（§8.32 记的就是过时/缺失注释把下一个审计的人带偏）。

---

## 2. 问题 2：现在还有几套复活链

**答案：计时/复活的权威只剩 1 套。但"选点实现"仍是 2 份，配置键仍是死键。**

逐个核查（全部按函数名 grep，不看行号）：

### 2.1 模式层 `MatchMode.TickRespawns` / `RespawnUnit` —— **保留，唯一权威**

`src/Modes/TeamDeathmatch.cs:125`

```csharp
private void TickRespawns(float delta)
```

调用点 `src/Modes/TeamDeathmatch.cs:100`（在 `OnTick` 里）。
唯一入队点 `src/Modes/TeamDeathmatch.cs:304`：`_respawnTimers[u.UnitId] = RespawnDelay;`
唯一出口 `src/Modes/TeamDeathmatch.cs:144`：`Vector3 pos = RespawnUnit(u, prev);`

`RespawnUnit` 在 `src/Modes/MatchMode.cs:867`，仍然做完整清单
（`ChooseSpawn` → `u.Respawn` → `ClearObjectiveFlags` → `_lastDamageAt.Remove`
→ `TryCallRespawnOnController` → `OnRespawned`）。
爆破模式的回合复位 `src/Modes/Demolition.cs:307` 也还在用它 —— 与核查报告说的一致。

### 2.2 装配层 `MatchRunner.TickLocalRespawn` —— **已删除**

函数名 grep 全仓库，**只剩 3 处、全是注释**：

```
src/AI/BotBrain.cs:460        // MatchRunner.TickLocalRespawn), 各有一份**不同的**选点算法,
src/Game/MatchRunner.cs:2021  // 原来这里是 TickLocalRespawn: 自己起计时 → ...
src/Game/MatchRunner.cs:2190  // FaceTowardMapCenter 已删除: 它唯一的调用方是 TickLocalRespawn ...
```

替代函数在 `src/Game/MatchRunner.cs:2071`：

```csharp
private void FeedRespawnCountdown(Combat.UnitBody body)
{
    if (_hud == null) return;

    if (body.State == UnitState.Alive)
    {
        _hud.SetRespawnCountdown(-1f);
        return;
    }

    if (ModeNode is Modes.Demolition) { _hud.SetRespawnCountdown(-1f); return; }

    if (ModeNode is Modes.TeamDeathmatch tdm)
        _hud.SetRespawnCountdown(Math.Max(0f, tdm.RespawnCountdown(body.UnitId)));
    else
        _hud.SetRespawnCountdown(-1f);   // 没有复活队列概念的模式: 不显示
}
```

**确认它不再计时/选点/Respawn** —— 函数体里没有 `-= dt`、没有 `Respawn`、没有 `PickSafeSpawnFor`。
两个装配层字段也真删了，`src/Game/MatchRunner.cs:65` 留了墓碑注释：

```csharp
// _localRespawnTimer / _localAwaitingRespawn 已删除:
// 复活收敛到模式层后装配层不再计时 (倒计时数据源 =
// TeamDeathmatch.RespawnCountdown, 见 FeedRespawnCountdown)。
```

grep `_localRespawnTimer\|_localAwaitingRespawn` 全仓库 → 只有这条注释命中。

**核查报告点名的风险点 2（HUD 倒计时静默失效）已避开** —— 数据源确实换成了
`tdm.RespawnCountdown(body.UnitId)`，而且 `TeamDeathmatch.cs:322` 那个原本
零调用方的接口现在有了真实调用方。

### 2.3 `BotBrain.HandleDeath` —— **已掏空**

`src/AI/BotBrain.cs:446`，函数体现在只剩状态清理，**没有任何复活逻辑**：

```csharp
private void HandleDeath(float dt)
{
    if (CurrentState != BotState.Dead) SetState(BotState.Dead);

    Target = null;
    _planting = false;
    ClearObjectiveTravel();
    Navigator?.ClearGoal();

    // 【复活已收敛到模式层, 机器人不再自己复活】
    // ...（约 18 行注释，说明原来那条链去哪了）
}
```

配套删除（grep 确认全仓库零命中）：

| 被删的东西 | 验证 |
|---|---|
| `_respawnTimer` 字段 | `grep "private float _respawn" src/AI/BotBrain.cs` → 空 |
| `_respawnDelay` 字段 | 同上，空 |
| `ReadConfig` 里按字符串直读 `respawn_delay_team` | `src/AI/BotBrain.cs:302-304` 只剩注释："不再在这里读" |
| `BotBrain.PickSafeSpawn` | grep `PickSafeSpawn` 在 `src/AI/` 下只命中一条注释 |
| `ModeId == "demolition"` 硬编码的复活判断 | `HandleDeath` 里已无 |

`ModeId` 属性本身保留（`AssignRole` 还在用，那是正当用途）。

### 2.4 但"收敛"没到底的三处

**（a）选点实现仍是 2 份，是复制不是共享。**

- `src/Modes/MatchMode.cs:726` `protected Vector3 ChooseSpawn(Team team, Vector3? avoidNear = null)`
- `src/Game/MatchRunner.cs:2113` `private Vector3 PickSafeSpawnFor(Team team)`

两者算法几乎逐行相同（同一个"空/挤"二分 + 同值阈值 + 同一个排序比较器），
但 `MatchRunner.PickSafeSpawnFor` 读的是 `GameSession.Instance.State.Units` 快照，
`MatchMode.ChooseSpawn` 读的是 `Units` 里的活 `UnitBody`。

而且 `MinSpawnSpacing` **声明了两遍**，靠注释约定同步：

```
src/Game/MatchRunner.cs:2094   private const float MinSpawnSpacing = 1.2f;
src/Modes/MatchMode.cs:700-702 /// <para>...与 MatchRunner.MinSpawnSpacing 同值,
                                两处必须一起改 ——</para>
                               protected const float MinSpawnSpacing = 1.2f;
```

**读代码判断**：这正是核查报告想消灭的"两份独立实现"，只是从"语义不同"变成了
"语义相同但物理隔离"。改一处忘另一处不会编译报错，只会静默分叉。
（`PickSafeSpawnFor` 现在只服务首次出生 —— `src/Game/MatchRunner.cs:1629`，
复活路径确实不再调它，这一点与核查报告的建议一致。）

**（b）`player.respawn_delay_team` 现在是纯死键。**

```
src/Game/GameConfig.cs:86   public float RespawnDelayTeam = 3f;        ← 声明
src/Game/GameConfig.cs:120  RespawnDelayTeam = F(d, "respawn_delay_team", RespawnDelayTeam);  ← 读入
```

grep 全仓库 `RespawnDelayTeam` 只有这 2 处，**零消费方**。
这是 §BD 那类"读了没人用"的死字段 —— 而且 `BotBrain` 原来那个消费方刚被删掉，
所以现在比收敛前更"死"。`data/config_global.yaml:11` 的注释仍然写着
"团队竞技复活等待"，会误导人。

**（c）`player.respawn_delay_bomb: -1.0` 仍然是死键**（`data/config_global.yaml:12`），
全仓库零代码消费。核查报告第 3 步（配置键收敛）**没做**。
爆破模式"不自动复活"现在靠 `Demolition` 不覆写 `OnDeath` 去入队 + TDM 的
`_respawnTimers` 只在 TDM 里 —— 这条比原来两处 `ModeId` 硬编码干净，但配置键还挂着。

---

## 3. 问题 3：`MatchMode.ChooseSpawn` 是纯打分还是硬淘汰

**已经是硬淘汰了 —— 而且是真代码，不是注释。**

这是本轮最该确认的一条，因为它决定有没有踩回"复活点全员重叠"的老坑。

`src/Modes/MatchMode.cs:726` 的函数体（19:36 快照）关键段：

```csharp
// ---- 已占用位置: 所有存活单位, 不分敌友 ----
var occupied = new List<Vector3>();
foreach (var u in Units)
{
    if (u == null || u.State != UnitState.Alive) continue;
    occupied.Add(u.GlobalPosition);
}
// 同队错开链: 上一轮同队用掉的点也算占用 (硬淘汰版的 avoidNear)
if (avoidNear.HasValue) occupied.Add(avoidNear.Value);
```

```csharp
// 排序: 先按"够空" (达到最小间距的都算够空, 它们之间再比离敌人远近),
//       不够空的排后面。这样既保证不重叠, 又尽量远离敌人。
cands.Sort((a, b) =>
{
    bool aFree = a.EmptyScore >= MinSpawnSpacing;
    bool bFree = b.EmptyScore >= MinSpawnSpacing;

    if (aFree != bFree) return aFree ? -1 : 1;      // 空的优先

    if (aFree && bFree)
        return b.EnemyDist.CompareTo(a.EnemyDist);   // 都空 → 离敌人远的优先

    return b.EmptyScore.CompareTo(a.EmptyScore);     // 都挤 → 相对更空的优先
});

return GroundToWorld(cands[0].TopDown);
```

**判定**：

- 旧的打分痕迹（`nearest * 1f + centerBias`、`score -= (3f - d) * 4f`、
  `0.01` 权重）**全部消失**。grep `centerBias` 在 `ChooseSpawn` 里零命中。
- 判据是**阈值二分**（`>= MinSpawnSpacing` 1.2 米）而不是加权求和
  —— 这正是核查报告说的"第三版手法"。
- `avoidNear` 的语义从"打分扣减"变成了"直接加入 occupied 集合"
  —— 硬淘汰版的正确做法。
- `MatchMode.cs:722-724` 留了实测数字：
  ```
  /// 打分法 (旧版) 最小两两距离 0.00m、15 对里 4 对重叠;
  /// 硬淘汰 (本版) 最小两两距离 2.69m、0 对重叠。
  ```

**顺序是对的** —— 核查报告风险点 1 明确要求"先把 `ChooseSpawn` 换成硬淘汰，
再删装配层那条链"。文件 mtime 支持这个顺序：
`MatchMode.cs` 18:45 改，`MatchRunner.cs` 18:49 改，`BotBrain.cs` 18:23 改。
**但这条我无法确认**（mtime 只能给先后，不能给因果）。可以确认的是：
**最终状态里两条链都删了、选点也换了**，所以不管顺序如何，没有留下"纯打分 + 已删旧链"
那个最坏组合。

**唯一的保留意见**：那个 2.69m / 0 重叠的实测数字来自探针 `rsprobe`，
而探针**已经不在仓库里了**（见 §5）。数字本身可信度未知 —— 我**没有跑起来验证过**。

---

## 4. 问题 4：`BotBrain._respawnTimer` 的赋值现在对吗

**这个问题已经不存在了 —— 字段被整个删掉，不是被修好。**

§BJ 说的"死 23ms 就站起来"那条链，修法是**删除而不是补赋值**：

- `grep "private float _respawn" src/AI/BotBrain.cs` → **空**（字段不存在）
- `HandleDeath`（`src/AI/BotBrain.cs:446`）里没有任何 `_respawnTimer -= dt`
- `ReadConfig`（`src/AI/BotBrain.cs:302`）里那一行按字面量直读 `respawn_delay_team` 的
  代码被换成了注释

所以 §BJ 里讨论的"要不要加 `if (_respawnTimer <= 0f) _respawnTimer = delay;`"
这个修法**没有被采用** —— 因为机器人不再自己计时了。

**新的唯一计时器在 `TeamDeathmatch.cs:304`**，写法是正确的：

```csharp
_respawnTimers[u.UnitId] = RespawnDelay;
```

一次性入队，`TickRespawns` 每帧减，`_respawnTimers.Remove(id)` 之后才 `RespawnUnit`。
**没有 §BJ 警告的"每帧无条件重置"风险** —— 它是字典插入，不是每帧赋值。
`RespawnDelay` 来自 `src/Modes/TeamDeathmatch.cs:37` 的 `Cfg.Match.TdmRespawnDelay`
（= `match.tdm_respawn_delay` = 3.0）。

**"修后实测 3011ms"这个结论现在无法在当前代码上复现验证** —— 那条路径整个没了。
我**没有跑测试**（按硬约束），所以标注为"读代码确认写法正确，未运行验证"。

---

## 5. 问题 5：有没有"看起来已收敛其实是中间态"的迹象

**有，而且不少。这一节是本次核查最重要的产出。**

### 5.1 【已确认】`TeamDeathmatch.cs` 一行都没动 —— 核查报告的第 1 步和第 4 步没做

```
src/AI/BotBrain.cs        18:23:35   ← 改了
src/Modes/MatchMode.cs    18:45:37   ← 改了
src/Game/MatchRunner.cs   18:49:28   ← 改了
src/Modes/TeamDeathmatch.cs 02:56:42 ← **16 小时前，本轮没碰**
```

这直接导致核查报告点名的两个洞**原样留着**：

**洞 A：`RespawnDelay <= 0f` 立即复活分支（核查报告风险点 4）。**
`src/Modes/TeamDeathmatch.cs:292`：

```csharp
protected override void OnDeath(UnitBody u)
{
    base.OnDeath(u);

    if (RespawnDelay <= 0f)
    {
        // 配置成 0 表示立即复活
        _lastSpawn.TryGetValue(ScoreIndex(u.Team), out var prev);
        _lastSpawn[ScoreIndex(u.Team)] = RespawnUnit(u, prev);
        return;
    }

    _respawnTimers[u.UnitId] = RespawnDelay;
}
```

核查报告说得很清楚：这条分支**在 `OnDeath` 里直接 `RespawnUnit`，不经过 `OnTick`，
所以 `MatchMode.Tick` 的 MatchOver 闸门挡不住它**。

而且它现在是**整个复活系统唯一一条绕过闸门的路径** —— 因为原来那两条无闸门的链
（装配层、BotBrain）已经删了。收敛之后这个洞反而更突出。
**读代码确认路径可达**：`UnitBody.Died` → `MatchMode.OnUnitDied`（`MatchMode.cs:375` 调 `OnDeath(u)`）
→ `TeamDeathmatch.OnDeath`。**注意**这条分支需要配置成 0 才触发，当前配置是 3.0，
所以**默认不触发**；但它是"改个配置就能在对局结束后站起来"的洞，且零测试覆盖。

**洞 B：核查报告第 4 步的反向断言没加。**
`MatchRunner.VerifyAssembly` 里关于复活倒计时**仍然只有一条**：

```csharp
if (_hud.RespawnCountdownNow >= 0f)
    problems.Add($"HUD 复活倒计时异常 ({_hud.RespawnCountdownNow})");
```

grep `VerifyRespawn|RespawnQueue|复活队列` 在 `MatchRunner.cs` 里零命中
（只有两条注释提到"复活倒计时"）。

**按 §8.33 的纪律这条是"假通过"**：`RespawnCountdownNow >= 0` 报异常，
但**复活队列整个没跑**的表现恰好是 `RespawnCountdownNow == -1`（活着）或
`0`（`FeedRespawnCountdown` 里 `Math.Max(0f, tdm.RespawnCountdown(...))` 的钳位结果）
—— 而 0 是**合法值**，自检不会报。
核查报告原文预言的就是这个：

> 应补一条**反向断言**：TDM 模式下若本地玩家处于 Dead 而
> `TeamDeathmatch.LocalRespawnCountdown() <= 0f`，说明复活队列没接上 → 报错。
> 否则收敛后"队列根本没跑"会表现为"倒计时恒 0"，和"复活正常工作"在 HUD 上看不出来。

**这一条没做，所以"复活彻底坏了"和"复活正常"在自检输出里区分不出来。**

顺带：`TeamDeathmatch` 的另两个查询接口仍然零调用方 ——
`LocalRespawnCountdown()`（`:326`）和 `UsesRespawnQueue`（`:333`）。
只有 `RespawnCountdown(int)`（`:322`）被 `FeedRespawnCountdown` 用上了。

### 5.2 【已确认】验证探针被删了，而注释还在引用它

核查期间观察到（**这条有直接时间戳证据**）：

```
19:25  ls src/ProbeRS/        →  RSProbe.cs (9456 字节, mtime 18:40)
19:25  find -iname "*rsprobe*" → ./src/ProbeRS/RSProbe.cs
                                ./tests/SmokeTest/rsprobe.tscn
19:35  ls src/ProbeRS/        →  No such file or directory
19:35  wc tests/SmokeTest/rsprobe.tscn → No such file or directory
```

`src/ProbeRS/` 整个目录和 `tests/SmokeTest/rsprobe.tscn` 在**我核查的这 10 分钟里消失了**。

那个探针做的正是收敛最需要的两件事（我读过它的源码）：
- **阶段 1**：同帧打死 6 个单位 → 量复活后"两两最小距离"与"重叠对数（<0.5m）"
- **阶段 2**：`AddScore` 冲线触发 `EndMatch` → 再杀 3 个（含本地玩家 + 机器人）
  → 等 3.5 秒 → 检查是否**仍然躺着**（验 MatchOver 闸门）

**这两件事就是核查报告点名的最高风险点 1 和风险点 4 的唯一自动化验证手段。**

后果：

1. `src/Modes/MatchMode.cs:722` 的注释
   `/// <para><b>实测依据</b> (探针 rsprobe, 6 单位同帧死亡后同时复活):`
   指向一个**不存在的探针**。下一个人想复核 2.69m 这个数字，无从下手。
   （§8.32 说的"过时注释把下一个审计的人带偏"，这就是实例。）
2. `docs/audit_test_coverage.md:46` 当时记的是：
   > `tests/SmokeTest/rsprobe.tscn` + `src/ProbeRS/RSProbe.cs` | 量复活链
   > （最小间距、对局结束后不许复活），**`package.json` 里没有对应脚本**
   > —— §BJ 的修复因此**无回归保护**

   现在探针**连文件都没了**，回归保护从"有脚本入口缺"变成"零"。

> **注意**：这可能是"验完即删"（探针自己的注释写着"验完即删"），
> 那是合理的收尾。**问题是删了之后没在 ISSUES_LOG 留任何条目** ——
> 见 5.3。所以无法区分"验完删了"和"没验完就删了"。

### 5.3 【已确认】ISSUES_LOG 没有这一轮的条目 —— §BE 不会被标为已修

`docs/ISSUES_LOG.md` 最后一节是 **§BR（HUD 描边黑字，:5476）**，
文件末尾 5510 行。**没有任何 §BS / §BT 记录复活收敛。**

而 §BE（:4877）那条遗留原文仍然在：

```
- `MatchMode` 与 `MatchRunner` **两套复活系统并行**（各一个 3 秒计时器、
  两个配置键）。Alive 守卫挡住了双重复活，但复活点会随帧序漂移、
```

**净效果**：一个按纪律"每次会话先读 ISSUES_LOG"的智能体，
读到的是"两套复活系统并行"（而且这个数字已经过时 —— 实际是三条，现在是一条）。
**这正是核查报告风险点 5 警告的失效模式，只是形式相反**：

> 报告原文担心的是"看起来已经收敛了，而 §BE 那条遗留会被误标为已修"。
> 实际发生的是**反过来**：真的收敛了，但 §BE 看起来还没修。
> 后果同样糟 —— 下一个人会"再修一遍"，而这次他手上没有那三份选点算法的踩坑记录。

### 5.4 【读代码确认，未运行验证】复活后的机器人可能卡在 `BotState.Dead`

这是本轮核查发现的**唯一一条疑似功能回归**，需要实测确认。

`src/AI/BotBrain.cs` 里 `BotBrain.Spawn(...)`（唯一会把状态置回 `Patrol` 的入口，
`src/AI/BotBrain.cs:348` `SetState(BotState.Patrol)`）在全仓库**只有一个调用方**：

```
src/Game/MatchRunner.cs:1447   brain.Spawn(brain.Role, body.GlobalPosition);
```

而这行在 `AttachBot` 里，注释写得很明白 —— **它只管首次出生**：

```csharp
// ---- 首次出生: 必须调 Spawn ----
```

模式层复活走的是 `MatchMode.RespawnUnit`（`src/Modes/MatchMode.cs:867`），
它只调 `u.Respawn(pos, yaw)` + `OnRespawned(u, pos)`，
**完全不知道 `BotBrain` 的存在**（`TeamDeathmatch.OnRespawned` 只打一行 `GD.Print`）。
grep `OnRespawned` 全仓库：`MatchMode.cs:887/929`（定义与调用）
+ `TeamDeathmatch.cs:311`（覆写，只打日志）。**没有任何一处通知 BotBrain。**

于是复活后的状态链是：

1. `UnitBody.Respawn`（`src/Combat/UnitBody.cs:372`）设 `State = UnitState.Alive`
2. `BotBrain._Process` 下一帧走 Alive 分支，调 `Think()`
3. `Think()`（`src/AI/BotBrain.cs:610`）的守卫 `if (body.State != UnitState.Alive)` 通过
   —— **身体活着，这里不返回**
4. `UpdateTarget()` 看到敌人 → `SetState(BotState.Alert)`（`:811`）→ 状态离开 Dead
5. **看不到敌人** → `CurrentState` 仍是 `Dead` →
   `switch (CurrentState) { case BotState.Dead: break; }`（`:634`）
   → **什么都不做**

第 5 步的后果：`HandleDeath` 复活前干过 `Navigator?.ClearGoal()`（`:453`），
而 `Think()` 里没有任何路径会重设导航目标（`TickPatrol` 是唯一设目标的地方，
但 `case Dead: break` 让它跑不到）。
**所以复活的机器人会站在复活点上，不巡逻、不动。**

而 `HandleDeath` 的注释声称不会这样：

```csharp
// 机器人只需要保持 Dead 状态, 等模式层把 Body.Respawn 调了,
// 下一帧 _Process 走 Alive 分支时 Think 会把状态切回巡逻。
```

**"Think 会把状态切回巡逻"这句话，只在"复活后 0.25 秒内能看见敌人"时成立。**
看不见敌人的情况没有任何机制把 `Dead` 换掉。

**这条是"读代码觉得会这样"，不是"确认路径可达"** ——
因为触发条件是"复活点附近没有可见敌人"，取决于地图与出生点，我没有跑起来验证。
**验证方法**：TDM 里打死一个机器人，等它复活，看它会不会自己走开；
或 `DebugLog` 打开，看复活后有没有 `-> Patrol` 那条日志（`:602` 只在变化时打）。

> 这与核查报告"复活点重叠、玩家动不了"是**同一类玩家体验**（角色不动），
> 但根因完全不同 —— 那个是物理挤压，这个是**状态机没有出口**。
> 而且它只在"复活点周围没人"时出现，所以测试里容易漏（打架打得热闹时 everybody 都看得见人）。

### 5.5 【低危】三处删除留下的注释残骸

不影响行为，但会把下一个读代码的人带偏（§8.32 同型）：

```csharp
// src/Game/MatchRunner.cs:2027-2028  —— 嵌套了两层 <summary>
        /// <summary>
        /// <summary>
        /// 把权威的 <see cref="Core.BombIntel"/> 翻成 HUD 的 <see cref="UI.BombStatusView"/>。

// src/Game/MatchRunner.cs:2089-2094  —— 孤儿 <summary>（描述已被删的旧选点法）+ 第二个 <summary>
        /// <summary>
        /// 挑一个离"已知敌人"最远的出生点。
        /// 已知敌人 = 我方 intel 里 <c>Known != IntelSource.None</c> 的敌方单位 —— 防透视。
        /// </summary>
        /// <summary>两个单位的最小间距 (米)。小于这个距离就算"挤在一起"。</summary>
        private const float MinSpawnSpacing = 1.2f;

// src/Game/MatchRunner.cs:2193  —— 孤儿 <summary>（描述已被删的 FaceTowardMapCenter）
        /// <summary>朝地图中心看 (复活后默认面向战场)。</summary>
```

第一处那个嵌套 `<summary>` 会让 C# 文档工具把内层当正文，
而且它在 `FeedBombStatus` 头上 —— **和复活无关**，说明是编辑时误伤。

---

## 6. 阶段判定

| 核查报告的收敛方案 | 状态 |
|---|---|
| 第 1 步：给裸奔的链加 MatchOver 闸门（`MatchRunner.TickLocalRespawn`） | **绕过了** —— 那条链整个删了，洞随之消失。这是比加闸门更好的做法 |
| 第 1 步：`TeamDeathmatch.OnDeath` 入队前判 MatchOver | **没做** —— 文件未改动（§5.1 洞 A） |
| 第 2 步：模式层接管全部复活（删装配层链） | **做完**（§2.2） |
| 第 2 步：`BotBrain` 停止自己复活 | **做完**（§2.3），比方案更彻底 —— 连字段和配置读取都删了 |
| 第 2 步：爆破模式改由"模式层不入队"表达 | **做完了** —— `Demolition` 不覆写 `OnDeath` 入队，两处 `ModeId` 硬编码都消失 |
| 第 3 步：配置键收敛 | **没做**（§2.4 b/c）—— `respawn_delay_team` 变纯死键，`respawn_delay_bomb` 原样 |
| 第 4 步：自检补反向断言 | **没做**（§5.1 洞 B）—— §8.33 的"假通过"照旧 |
| 收敛前先把 `ChooseSpawn` 换成硬淘汰 | **做完，且是真代码**（§3）—— 顺序正确，没踩回老坑 |

**综合判定：第 2 步（收敛主体）做完了，而且做得比方案干净。
第 1、3、4 步基本没做。文档与回归保护是零。**

所以**不是"看起来已收敛其实是中间态"** —— 代码层面的收敛是**真的**。
**危险在代码之外**：

1. **零文档**（无 `fix_respawn.md`、ISSUES_LOG 无条目）→ 下一个人会重复劳动，
   且 §BE 那条过时的"两套并行"会继续误导。
2. **零回归保护**（探针已删，`MatchMode.cs:722` 的实测数字无法复现）→
   硬淘汰逻辑将来被谁改回打分法，没有任何东西会报。
3. **一个已知的 MatchOver 洞**（`RespawnDelay<=0` 分支）现在是唯一绕过闸门的路径。
4. **一条疑似功能回归**（§5.4 机器人复活后卡 Dead）—— 这条如果成立，
   玩家看到的是"复活了但机器人像雕塑"，比原来的 bug 更刺眼。

---

## 7. 可信度声明

| 结论 | 强度 |
|---|---|
| `docs/fix_respawn.md` 不存在 | **已确认**（`ls` + `find`） |
| 装配层 `TickLocalRespawn` 已删、`FeedRespawnCountdown` 已接管 | **已确认**（grep 函数名，旧名只剩注释） |
| `BotBrain.HandleDeath` 已掏空、`_respawnTimer`/`_respawnDelay`/`PickSafeSpawn` 字段与方法已删 | **已确认**（grep 全仓库零命中） |
| `ChooseSpawn` 是硬淘汰而非纯打分 | **已确认**（读函数体，旧打分痕迹零残留） |
| `TeamDeathmatch.cs` 本轮未改动 | **已确认**（mtime 02:56 vs 其它 18:2x~18:49）。但 mtime 只证"没改这个文件"，不证"改动不需要它" |
| 自检缺反向断言 | **已确认**（grep `VerifyAssembly` 区域，只有那一条倒计时检查） |
| 探针被删、注释仍引用它 | **已确认**（19:25 与 19:35 两次 `ls` 对比） |
| ISSUES_LOG 无本轮条目、§BE 仍标"两套并行" | **已确认**（grep 章节标题，最后一节 §BR） |
| `RespawnDelay<=0` 分支绕过 MatchOver 闸门 | **读代码确认 + 调用链逐跳核对**，**未运行验证**。默认配置 3.0 不触发 |
| 复活后机器人可能卡在 `BotState.Dead` | **读代码推断，路径可达性取决于复活点周围有没有可见敌人**。**未运行验证**。验证方法见 §5.4 |
| 硬淘汰实测 2.69m / 0 重叠 | **无法核实** —— 探针已删，我没有跑起来。这个数字来自被删掉的探针 |
| 选点策略"先换再删"的**顺序**正确 | **推断**（依据 mtime 先后 + 最终状态自洽）。**不能确认因果** |

**没有做的事**（按硬约束）：未修改任何源文件、未 build、未跑 Godot、未 git 操作、
未碰 `HudTokens.cs` / `HudRoot.cs` / `project.godot` / `data/*.yaml`、未下载东西。
本轮唯一创建的文件是 `docs/audit_respawn_state.md`。

**给下一步的建议顺序**（不在本轮执行范围内，仅供排期）：

1. 先验 §5.4（机器人复活后是否卡 Dead）—— 这是唯一可能的**功能回归**，优先级最高。
2. 补 §5.1 洞 B 的反向断言 —— 按 §8.33，"检查通过"必须在"没接上"时也能打出同样的话，
   否则这次收敛**没有验收依据**。
3. 把 `ChooseSpawn` / `PickSafeSpawnFor` 合并成一份，消掉 `MinSpawnSpacing` 双声明。
4. `TeamDeathmatch.OnDeath` 加 MatchOver 判断 + 把 `RespawnDelay<=0` 并进队列（§5.1 洞 A）。
5. 配置键收敛（`respawn_delay_team` 死键 + `respawn_delay_bomb`）。
6. 补 `docs/fix_respawn.md` + ISSUES_LOG 条目，把 §BE 标为已修、
   并修掉 `MatchMode.cs:722` 指向已删探针的注释。