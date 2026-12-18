# 审计报告：src/Net 三文件的静默降级路径

审计对象：
- `src/Net/NetContracts.cs`（1153 行）
- `src/Net/SnapshotMerger.cs`（761 行）
- `src/Net/AntiCheatHooks.cs`（791 行）

审计日期：2026-12-18
审计性质：**只读**。未修改任何文件，未 build，未跑 Godot，未 commit/push。

---

## 0. 一句话结论

三个文件里**没有** §AM1 那种"注释与返回值完全相反"的 bug（查法见 §5），
但有 **2 处同类形态**的"注释承诺了代码里没有的东西"，
以及 **6 处静默降级**、**4 处解析失败跳过不计数**、**1 处反作弊在缺数据时放行**。

最严重的两条不属于四类中的任何一类，但比四类都严重：
**`SnapshotMerger._lastDelta` 永远为 0（宿主根本没调 `Tick`）** 和
**`TickOffline` 在每帧无条件刷新 `LastUpdateReal`**（见 A1 / A2）。

---

## A 类：注释/文档承诺了代码里不存在的机制（最高优先级）

### A1. `SnapshotMerger` 没有 `Tick(delta)` 方法，`_lastDelta` 永远是 0，nudge 收敛速率被钉在 1/60

**位置**：`src/Net/SnapshotMerger.cs:111`、`:375-383`

```csharp
private double _lastDelta;                                    // 111 行，从未被赋值

/// <summary>当前帧长。脱离场景树时退回 60Hz 假设。</summary>   // 375 行
private double FrameDelta()
{
    // Godot 4.8 的 SceneTree **没有** ProcessDelta 属性 (已查 GodotSharp.xml)。
    // 节点内没有直接读"上一帧 delta"的公开入口, 因此:
    //   - 宿主每帧调 Tick(delta) 时会更新 _lastDelta
    //   - 没被驱动时退回 60Hz 的假设
    return _lastDelta > 0.0 ? _lastDelta : 1.0 / 60.0;        // 382 行
}
```

**怎么查的**：
- `grep -n "_lastDelta\|public void Tick" src/Net/SnapshotMerger.cs` → 只有 111 / 380 / 382 三处，**没有任何写入点**。
- `grep -rn "partial class SnapshotMerger" src` → 只有 107 行一处声明，**不存在另一个 partial 文件藏着 `Tick`**。
- `grep -rn "void Tick\|public.*Tick(" src/Net/*.cs` → 只有 `TickOffline`，**没有 `Tick(delta)`**。
- `grep -n "_merger" src/Game/MatchRunner.cs` → 只有 713 / 738 / 739 / 1779 四处，**1779 行是 `_merger?.TickOffline(state)`，不是 Tick**。
- `grep -rn "SetLocalPrediction\|SyncLocalUnit\|ResetUnit\|ApplySnapshot\|ApplyEvent\|PruneMissing" src` → **在 `src/Net/` 之外零命中**。

**为什么是缺陷（玩家看到什么）**：

1. `FrameDelta()` 恒返回 `1/60`。于是
   - `SnapshotMerger.cs:290` 的 `t = Math.Clamp(PositionNudgeRate * (float)FrameDelta(), 0f, 1f)` = `12/60 = 0.2`
   - `SnapshotMerger.cs:364` 的 `t` = `8/60 ≈ 0.133`

   这两个 nudge 系数本该**随帧长缩放**（30 FPS 时每帧收敛 40%/27%，144 FPS 时每帧收敛 8.3%/5.6%），
   现在**与真实帧长无关**。后果是插值/调和的手感绑死在 60Hz：
   - 高刷屏上本地玩家位置向权威值的收敛**过冲更快**（每帧走 20% 而不是 8%），远端单位看起来被网络"拽"；
   - 低帧率机上收敛**不足**，位置滞后累积。
   项目有 45 FPS / 最低 30 FPS 的硬指标，这两个路径恰好都在 30 FPS 下表现最差，而**没有任何日志**说"我用的是假设的 1/60"。

2. 注释里"宿主每帧调 `Tick(delta)` 时会更新 `_lastDelta`"描述的接口**不存在**。
   读注释的人会以为帧长已经接好了、这行只是"兜底"，从而**永远不去接**。
   这正是 §AM1 的形态：注释描述的安全网，在代码里没有。

**建议改法（不要动手改）**：
- `Node` 本身有 `_Process(double delta)`，`SnapshotMerger.cs:711` 已经实现了它 ——
  在 `_Process` 开头加 `_lastDelta = delta;` 一行即可修好，不需要宿主配合，也不需要新公开接口。
- 同时把 `FrameDelta()` 的注释改成陈述事实（"由本节点 `_Process` 的 delta 更新；未进场景树时退回 60Hz"），
  或者干脆在**真的**走了 1/60 兜底时打一次告警（按 §AM3 的 1/50/500/5000 门槛）。

**置信度：确认**（`_lastDelta` 无任何写入点，`Tick` 方法不存在，两者都由 grep 穷举验证）

---

### A2. `TickOffline` 每帧刷新 `LastUpdateReal`，注释里写的"不改位置/两件事"与实际后果不符

**位置**：`src/Net/SnapshotMerger.cs:665-682`（尤其 `:675`），调用点 `src/Game/MatchRunner.cs:1779`

```csharp
// SnapshotMerger.cs:661-664 的文档注释：
// **单机模式入口。** 零网络流量时调这个: 它把本地 UnitBody 的状态传播进 RuntimeState,
// 让雷达/战术大地图照常工作 —— 这正是"只做单机原型但雷达不能瞎"的保证。

// SnapshotMerger.cs:670-677：
foreach (var kv in state.Units)
{
    var intel = kv.Value;
    // 单机下 RuntimeState 的位置本来就该由 UnitBody.ReportMotion/SyncIntel 写好了;
    // 这里只做两件事: ① 刷新"最后更新时间"让淡出逻辑正常; ② 保证 Intel 条目存在。
    intel.LastUpdateReal = (float)now;                      // 675 行
    if (intel.State == UnitState.Alive) intel.DiedAt = -1f;
}
```

**为什么是缺陷**：

它给**所有**单位（含死人和从未见过的敌人）无条件盖上"刚刚更新过"的时间戳。
消费方 `src/MapUI/MapDrawLayers.cs:185` 把 `LastUpdateReal` 当**尸体的最后已知位置**用：

```csharp
float diedAt = u.DiedAt >= 0f ? u.DiedAt : u.LastUpdateReal;   // MapDrawLayers.cs:185
```

于是：一个**已经死透、没有任何快照来源**的单位（联机下 `DiedAt < 0` 且 `LastUpdateReal` 只由本机感知写入），
它的 `LastUpdateReal` 会被 `TickOffline` 每帧推到"现在"，导致
`age = now - diedAt ≈ 0` 永远成立 → **尸体叉 X 以 alpha 0.8 永久画在地图上，永不淡出**。

同时 `:673` 那句"这里只做两件事"漏掉了第三件后果：`if (intel.State == UnitState.Alive) intel.DiedAt = -1f;`
这一行会**清掉**任何非 Dead 状态单位身上的 `DiedAt`。这在单机语义下没问题，
但在联机语义下它是**用本地陈旧状态覆盖服务器权威死亡时间**——
而 `MatchRunner.cs:1779` 是**无条件**调 `TickOffline` 的（勾选了回环模式也调），
`MatchRunner.cs:1777-1778` 的注释"它做两件无害的事"同样漏掉了这一点。

另外注释说的第二件事"**保证 Intel 条目存在**"**在代码里根本没做** ——
循环体只有上面两行，没有 `state.GetOrCreate(...)`（对比 `SyncLocalUnit` 的 `:691` 是真的调了 `GetOrCreate`）。
文档承诺了一个不存在的动作，读代码的人会以为 Intel 缺失已经被兜住了。

**建议改法（不要动手改）**：
- `TickOffline` 只该在"这个单位确实有活的本地数据源"时才刷 `LastUpdateReal`；
  或者新增一个 `LastRealUpdate` 语义分离（`Alive` 用"最后见到"，`Dead` 用"死亡时刻"），
  让 `LastUpdateReal` **不要**兼任尸体时间戳。
- `MatchRunner.cs:1779` 的无条件调用应加条件（例如 `if (_merger != null && LastSnapshotLocalTime == double.NegativeInfinity)`），
  否则联机路径每帧都在用本地状态覆盖权威状态。
- 注释里"两件事"改成三件，并删掉"保证 Intel 条目存在"或补上 `GetOrCreate`。

**置信度：确认**（`LastUpdateReal` 的写入点和消费点已 grep 穷举：写 = `SnapshotMerger.cs:304/675/699` + `BotPerception.cs:430`，读 = `MapDrawLayers.cs:185`；`MatchRunner.cs:1779` 无条件调用已核对上下文）

---

### A3. `NetContracts.cs:37` 承诺"版本不符会打印一次警告"，实际全项目零日志

**位置**：`src/Net/NetContracts.cs:36-37`，实现 `:278-290`

```csharp
//     - 升版后: ① 本常量 +1; ② 同步修改所有 Pack/Unpack; ③ NetPacket.TryParse 遇到版本不符
//       会直接丢包并打印一次警告 (绝不静默错读);      ← 36-37 行
```

**怎么查的**：
- `grep -n "GD.Print" src/Net/NetContracts.cs` → 3 处命中**全在注释里**（225 / 226 / 282 行），**没有一条可执行日志**。
- `grep -rn "LastParseRejectReason" .` 全仓库 → 只有 3 处：定义（`:247`）、赋值（`:288`）、`docs/ISSUES_LOG.md:835`。**没有任何读取方**。
- `grep -rn "NetPacket.TryParse\|TryParseInPlace" src` → 唯一调用方是 `LocalLoopbackTransport.cs:302`，它 `if (...)` 里只管 Ping，**不看 `LastParseRejectReason`**。

**为什么是缺陷**：`:280` 的注释写"绝不猜"、"绝不静默错读"，:37 写"打印一次警告"。
实际行为是：设一个**没人读**的静态属性，然后返回 `false`。
版本不符的包被丢掉，玩家什么都看不到，开发者也什么都看不到 —— **恰好是它自己声明要杜绝的"静默"**。
一旦真上联机、对端协议版本不一致，症状会是"连上了但世界完全不动"，而日志干净如新。

**建议改法（不要动手改）**：在 `LocalLoopbackTransport.Deliver`（或将来真正的传输层）里，
`TryParseInPlace` 返回 false 时按 §AM3 的门槛打一条 `[Net][降级] 包解析失败: 原因=... 累计 N 次`。
`TryParseInPlace` 目前**完全不设置** `LastParseRejectReason`（只有 `TryParse` 设），
所以要么两边都设，要么把这个属性删掉别留假希望。

**置信度：确认**

---

### A4. `AntiCheatHooks` 的 `Report` 从不读 `EnforcePolicy`，`Kick` 级违规既不拦也不打日志

**位置**：`src/Net/AntiCheatHooks.cs:665-697`（尤其 `:689`）、开关声明 `:322`

```csharp
public static bool EnforcePolicy { get; set; } = false;      // 322 行

// Report 内部（665-697）：累加分 → 构造 report → 打日志 → OnViolation → return verdict
// 全文没有任何一处读 EnforcePolicy
if (LogViolations && verdict.Severity >= ViolationSeverity.Suspicious)   // 689 行
    GD.Print($"[AntiCheat] #{unitId} {verdict.Severity} {verdict.Reason} " + ...);
```

**怎么查的**：`grep -n "EnforcePolicy" src/Net/AntiCheatHooks.cs` → 5 处命中，
20 / 21 / 22 / 290 行是注释，322 行是属性声明本身。**零处读取**。

**为什么是缺陷（两层，第二层是玩家可见的）**：

1. `EnforcePolicy` 是**死开关**。设成 `true` 什么都不会变。
   文件头 `:21` 写"`EnforcePolicy = true` 时调用方**应当**按返回的 verdict 执行"——
   这句本身没错（执行责任在调用方），但配合下面第 2 点，**调用方根本不存在**。

2. `grep -rn "ValidateShot\|ValidateMovement\|ValidateDamage\|ShouldKick\|CollectKickCandidates" src tests` （排除定义文件本身）
   → **零命中**。整个 `src/` 和 `tests/` 里没有任何一处调用反作弊，
   `grep -rn "AntiCheat" tests src/Game` 只在 `MatchRunner.cs:728/745` 命中**注释**。

   于是 `ValidateShot` 的文档注释 `:361` 写的"这是服务器的**必经路径**: 每收到一发客户端开火申报都要过一遍"
   是**假的** —— 它一次都没被调过。而 `MatchRunner.cs:747` 的注释
   "单机原型下保持默认: 不强制 (EnforcePolicy=false), 但记录 (LogViolations=true)"
   会让读者以为"至少在记录"，而实际上因为没人调用，**一条记录都不会有**。

3. 即使将来接上了，`:689` 的门槛 `>= ViolationSeverity.Suspicious` 也会
   **静默吞掉所有 `Info` 级违规**，其中包括 `ViolationReason.RangeExceeded`（`:500-506`，
   `suspicion: 0.2f`，severity `Info`）。声称 500m 命中的可疑申报会**进可疑分但不出现在日志里** ——
   玩家/开发者在日志里看不到任何痕迹，只有一个正在缓慢上涨的可疑分。

**建议改法（不要动手改）**：
- `Report` 里显式读一次 `EnforcePolicy`：至少在 `Severity >= Kick` 且 `!EnforcePolicy` 时，
  把日志改成 `[AntiCheat][未执行] ... EnforcePolicy=false, 本次 Kick 未生效`，
  避免"以为在拦其实没拦"。
- `:689` 的门槛降到 `>= ViolationSeverity.Info`，或者给 `Info` 级单独走一条节流日志（§AM3 的门槛计数）。
- 在 `MatchRunner` 里真的接一条最小链路（哪怕只对 `Shot` 事件调 `ValidateShot`），
  否则这个模块的"日志可见性"是零。

**置信度：确认**（`EnforcePolicy` 无读取点、外部零调用，均由穷举 grep 验证）

---

## B 类：降级时静默返回默认值 / 放行，无任何日志

### B1. `EvaluateAt` 冻结分支：注释说"冻结在最后一个已知位置"，代码返回 `ch.LastX`（上一次**提交的**位置，不是最后一个**样本**的位置）

**位置**：`src/Net/SnapshotMerger.cs:493-499`

```csharp
if (ch.ExtrapolatedFor > MaxExtrapolationSec)
{
    // 超出最大外推时长: 冻结在最后一个已知位置。
    // 宁可让单位看起来僵住, 也不要让它按错误速度飞出去。
    ch.ExtrapolatedFor += beyond;
    return true;
}
```

**分析**：注释说的"最后一个已知位置"直觉上指 `ch.At(n-1)`（缓冲里最新的样本）。
但 `x/y/z` 在方法开头 `:448` 初始化成 `ch.LastX/LastY/LastZ`，而这个分支**不覆盖它们**。
`ch.LastX` 由 `MergeUnit:345` 写成"上一轮**提交**的位置"，
它可能落后于最新样本（本轮刚 Push 进去的样本还没被提交过），也可能落后很多轮。

**为什么是缺陷（玩家看到什么）**：断流超过 `MaxExtrapolationSec`(0.30s) 后，
远端敌人**不是**僵在"服务器最后一次说它在的地方"，而是僵在"我上一次把它画出来的地方"。
两者之间可能差好几个快照（30Hz 下 0.3s ≈ 9 个快照 ≈ 最多 9 帧的位置差）。
玩家看到的现象：**敌人卡在某个略微偏移的位置不动**，而重新连通后突然跳回正确位置 ——
这正是 §8.2 那条"雷达与大地图数据同源"想避免的漂移。

注意这个分支**也没有任何日志**。`:713` 的注释自己写着"外推过多 = 快照流不够密, 该报警"，
但 `_Process:711-718` 只是统计 `ExtrapolatingUnitCount`，**没有任何一处报警**。

**建议改法（不要动手改）**：
- 把冻结位置改成显式取最新样本（`var last = ch.At(n-1); x = last.X; ...`），
  让代码与注释一致；
- 在**首次**跨过 `MaxExtrapolationSec` 时按 §AM3 门槛打一条 `[Net][降级] 单位 #id 快照流中断 >0.30s, 已冻结`。

**置信度：确认**（"注释与代码不一致"这一条是确认；"实际偏移量有多大"取决于 `LastX` 与最新样本的差距，属于可疑范围内的量化问题）

---

### B2. `WriteBack` 找不到匹配单位时静默不写

**位置**：`src/Net/SnapshotMerger.cs:391-403`（尤其 `:397`）

```csharp
for (int i = 0; i < Units.Count; i++)
{
    var u = Units[i];
    if (u == null || u.UnitId != id) continue;          // 397 行
    u.GlobalPosition = new Vector3(x, y, z);
    u.ReportMotion(ch.Speed01, yaw, ch.IsCrouching, ch.IsWalking);
    break;
}
```

**为什么是缺陷（玩家看到什么）**：快照里有一个单位 id 在本地 `Units` 表里找不到时，
**位置回写整个跳过、零日志**。玩家看到：某个远端角色**站在原地不动**（或者停在上一次写回的位置），
但雷达上它在正常移动 —— 于是"3D 世界"和"雷达"两个视图对不上，
恰好是 `SnapshotMerger` 文件头 `:12-16` 声明要根除的那种不一致。
更糟的是这种情况**永远不会被发现**，因为没有任何输出。

同样的形态在 `:411` 的 `GetOrCreate` 里：新 id 直接建条目，没有"服务器冒出一个我从没见过的 id"这类告警。

**建议改法（不要动手改）**：循环走完后若没有 `break` 命中，按 §AM3 门槛打
`[Net][降级] 快照单位 #id 在本地 Units 表中不存在, 位置未回写 (累计 N 次)`。

**置信度：确认**（代码行为确认；"这个分支在生产中会不会真的命中"取决于装配时序，属于可疑）

---

### B3. `AntiCheatHooks`：所有"缺数据"一律返回 `Ok()`，而 `Ok()` 的语义是"无违规"

**位置**：
- `src/Net/AntiCheatHooks.cs:531`（`ValidateMovement`）
- `src/Net/AntiCheatHooks.cs:380`（`ValidateShot` 的射速检查前置条件）
- `src/Net/AntiCheatHooks.cs:454`（`ValidateShot` 的移速检查前置条件）

```csharp
if (req.DeltaSec <= 0f) return ValidationVerdict.Ok();     // 531 行
```

**为什么是缺陷（玩家看到什么）**：`ValidationVerdict.Ok()` 的 `Severity = None`，
而 `Valid => Severity <= ViolationSeverity.Info`（`:85`）——
也就是说 **"我拿不到数据、判不了"和"我查过了、干净"在返回值上完全一样**。
调用方（将来的服务器）看到 `Ok()` 就放行，日志里什么都没有。

具体后果：
- `DeltaSec <= 0` 意味着**这一整个移动包完全没有被检查**。
  攻击者只要持续构造 `TickDeltaSec = 0` 的移动申报，`ValidateMovement` 就变成空函数 ——
  这是**四类里的第 4 类：判定不了时放行**。
- `ValidateShot` 的移速检查 `:454` 前置条件是 `req.MoveDistanceThisTick > 0f && req.TickDeltaSec > 0f`。
  把 `MoveDistanceThisTick` 报成 `0`（客户端自报字段）就**跳过整个权威移速检查**，
  而且 `Report` 都不会被调到，**连可疑分都不加**。
  同理 `WeaponRpm <= 0`（`:380`，武器表查不到时）跳过射速检查。

**建议改法（不要动手改）**：区分"检查通过"和"无法检查"。
给 `ViolationSeverity` 加一个 `UnableToJudge`（或者 `ValidateShot/ValidateMovement` 返回一个带
`bool CouldEvaluate` 的结构），并在无法判定时按 §AM3 门槛打日志。
权威检查（移速）在缺数据时应当**加可疑分**而不是静默 Ok。

**置信度：确认**（代码路径确认；"这是否算设计意图"存疑 —— 文件头把 `EnforcePolicy=false` 说成默认只观察，
但那是"查到了不拦"，不是"没查到也当没查到"）

---

### B4. `AntiCheatHooks.ShouldKick`：文档说"纯启发式违规**永远不踢**"，代码只拦"≥10 且 <30"这一段

**位置**：`src/Net/AntiCheatHooks.cs:699-730`（尤其 `:711` 和 `:718-722`）

```csharp
/// 是否该踢。规则 (刻意保守):
///   - 判据必须是**权威的** (服务器自己知道真相), 或
///   - 累计可疑分超过 <see cref="SuspicionThreshold"/> **且**权威判据至少出现过一次。
/// 纯启发式违规**永远不踢** —— 误踢真实玩家的代价远高于漏掉一个外挂。
public static bool ShouldKick(int unitId, out string reason)
{
    ...
    if (s.Total >= 100f)                    // 711 行 —— 不看 HasAuthoritativeViolation
    { ...; return true; }

    if (s.Total >= SuspicionThreshold && !s.HasAuthoritativeViolation)
    {
        reason = "";                        // 720 行 —— 明明算出了原因, 却清空
        return false;
    }

    if (s.Total >= SuspicionThreshold * 3f && s.HasAuthoritativeViolation) { ...; return true; }
    return false;
}
```

**为什么是缺陷**：
1. **711 行的门槛与"权威"无关**。纯启发式违规也能把 `Total` 堆到 100：
   甩枪 `1.5` + 穿墙 `2.0` + 序号回退 `3.0` + 地面垂直位移 `2.0` = 每次开火 `8.5` 分，
   半衰期 30 秒下持续几十秒就能过 100 → **`ShouldKick` 返回 true，纯启发式玩家被踢**，
   与 `:703` 的"永远不踢"直接冲突。
   （缓解因素：`SuspicionHalfLifeSec = 30f` 的衰减会让稳态分数被压住，
   所以实际能不能真堆到 100 取决于开火频率 —— 这一层我标可疑。）

2. **`:718-722` 算出了 `reason` 字符串却赋空串**。这是一条明确的
   "我知道这里发生了什么，但我不说"：启发式攒够阈值、需要人工复核的状态被
   **静默丢弃**。宿主巡检 `CollectKickCandidates()`（`:733-739`）用 `out _` 丢掉原因，
   所以连日志都不会有 —— 与文件头 `:39` "可疑: 累积可疑分, 单次不处理"的意图相反，
   这里连"标记为需要人工"都没落地。

**建议改法（不要动手改）**：
- `:711` 的 Kick 门槛加 `&& s.HasAuthoritativeViolation`（或者把 `AmmoInconsistent` 那种"权威 + 100 分"
  的路径改成走一个显式的 `KickNow` 标志，而不是靠分数阈值隐式表达）；
- `:720` 把已经算好的 `reason` 填进去，并在 `Suspicious` 状态**首次**进入时打一条日志。

**置信度：可疑**（分支行为确认；"启发式能否真堆到 100 分"依赖衰减半衰期与开火频率的实际组合，未实测）

---

## C 类：解析失败时跳过该条而不计数

### C1. `ReadString` 截包返回空串，且**消耗了错误的字节数**

**位置**：`src/Net/NetContracts.cs:191-199`

```csharp
/// <summary>读取长度前缀字符串。包被截断时返回空串而不是抛异常。</summary>
public static string ReadString(BinaryReader r)
{
    ushort len = r.ReadUInt16();
    if (len == 0) return "";
    byte[] bytes = r.ReadBytes(len);
    if (bytes.Length != len) return "";     // 截包: 返回空串      ← 197 行
    return Encoding.UTF8.GetString(bytes);
}
```

**为什么是缺陷（玩家看到什么）**：`:197` 的注释把它说成"温和降级"，
但它同时做了两件坏事：
1. **零日志**，调用方无从知晓；
2. **读指针已经停在数组末尾**（`ReadBytes` 读不满就返回短数组并停在 EOF），
   而 `Unpack` 的后续字段全部从那里读 → **后面所有字段一起变成空/0**。

最要命的是 `NetHandshakeMessage.Unpack`（`:1042-1059`）：
```csharp
PlayerName = NetProtocol.ReadString(r);       // 1053 行
RequestedTeam = (Team)r.ReadByte();           // 1054 行 —— 截包时这里 EOF
Headless = r.ReadByte() != 0;                 // 1055 行
return true;                                  // 1056 行 —— 仍然返回 true！
```
`NetHandshakeMessage.Unpack` **没有 `catch (EndOfStreamException)`**，
所以 `:1054` 会抛出去（不是返回 false）—— 也就是说握手截包的表现是**一个未捕获异常**，
而不是"静默降级"。这反而是好事，但与 `:1046` 的 `HandshakeMinBytes` 门槛（只查 8 字节）配合起来，
意味着**一个 8~30 字节的握手包能过长度门槛，然后在读名字时炸掉**。
`HandshakeMinBytes` 的注释 `:82` 写 "2+2+2(len)+1+1 = 8"，
但它**没有算进 `playerName` 实际可变的长度**，这个门槛名不副实。

`EventMessage` 里同类问题的玩家可见后果：
- `WeaponId = ReadString(r)`（`:818`、`:841`）→ 击杀提示里**武器名空白**；
- `SiteId = ReadString(r)`（`:850`、`:858`）→ HUD 的 `HudRoot.cs:746`
  显示 "C4 已放置 · **（空）** · 引信 ..."，**玩家不知道炸弹在 A 还是 B**；
- `MatchPhaseText = ReadString(r)`（`:866/875/883/904`）→ 阶段文本空白。

**建议改法（不要动手改）**：让 `ReadString` 返回 `bool`（或让 `Unpack` 在读串失败时整体返回 false），
把"截包"从"得到一个空串"变成"这个包不要了"，并按 §AM3 门槛计数打日志。
`HandshakeMinBytes` 的注释应说明它是**不含玩家名的下限**，或者干脆让 `Unpack` 先算出名字长度再校验总长。

**置信度：确认**（代码路径确认；`NetHandshakeMessage.Unpack` 无 catch 是确认的）

---

### C2. `SnapshotMessage.Unpack` 的截断防御：声明单位数超出可读长度时**静默截断**，`return true`

**位置**：`src/Net/NetContracts.cs:510-512`、`:531`

```csharp
// 防御: 声明的单位数超出实际可读长度时按可读长度截断, 而不是整包丢弃。
int maxByBytes = (length - NetProtocol.SnapshotHeaderBytes) / NetProtocol.UnitSnapshotBytes;
if (count > maxByBytes) count = (ushort)maxByBytes;      // 512 行
...
return true;                                              // 531 行
```

**为什么是缺陷（玩家看到什么）**：这是**四类里的第 3 类**的教科书案例 ——
"网络包里少一个字段/一半的单位"时**跳过而不计数**，而且 `return true` 告诉调用方"包是好的"。

具体场景：服务器声明 10 个单位，包因为分片/截断只带得下 4 个 →
`count` 被夹到 4，`Units` 里只有 4 条，函数返回 `true`。
`SnapshotMerger.ApplySnapshot`（`:228-233`）于是只合并 4 个单位，
**`LastMergedUnitCount` = 4，没有任何地方对比"应该有 10 个"**。
玩家看到：**地图上少了 6 个人**，而且因为 `PruneMissing`（`SnapshotMerger.cs:741`）
会把不在本次快照里的单位从插值缓冲里删掉，
**那 6 个人的雷达/大地图条目会被逐渐清掉 —— 敌人凭空消失**。

这是本次审计里**玩家可见后果最直接**的一条。

**建议改法（不要动手改）**：
- `Unpack` 增加一个 `out int DeclaredCount` 或 `out bool Truncated`，
  让 `ApplySnapshot` 能发现"声明数 ≠ 实际数"并按 §AM3 门槛打
  `[Net][降级] 快照声明 10 个单位, 实际只解出 4 个 (截断), 本帧丢弃`；
- 截断时**整包丢弃**（`Units.Clear(); return false;`）比"截断后当好的用"安全得多 ——
  与 `:533-537` 的 `catch (EndOfStreamException) { Units.Clear(); return false; }` 保持一致
  （注意 `:535` 那条分支本身是对的，但它也**不打日志**）。

**置信度：确认**

---

### C3. `ApplySnapshot` 的文档说"调用方可选择丢弃并计数"，但全项目没有任何调用方

**位置**：`src/Net/SnapshotMerger.cs:204-207`

```csharp
/// <summary>
/// 消费一个服务器快照。这是联机路径的主入口。
/// 返回 false 表示包不完整 (调用方可选择丢弃并计数)。      ← 206 行
/// </summary>
public bool ApplySnapshot(SnapshotMessage snap, RuntimeState state)
```

**为什么是缺陷**：`:210` 的 `if (snap == null || state == null) return false;` 与
`SnapshotMessage.Unpack` 返回 false 的情况，都指望调用方"丢弃并计数"。
但 `grep -rn "ApplySnapshot" src` 在 `src/Net/` 之外**零命中**（同 A1 的 grep）。

也就是说：**整个快照管线目前没有任何消费者**。
`MatchRunner` 只建了 `SnapshotMerger`（`:738-739`）、只调 `TickOffline`（`:1779`），
`transport.OnPacket`（`src/Net/NetTransport.cs:116`）**没有任何订阅者**
（`grep -rn "OnPacket" src` 只有定义处）。

后果：勾选"回环模式"时，`MatchRunner.cs:769` 会打印
`"[Match] 网络: 回环模式已连接 ... 这是协议链路自检, **不是真联机**"` ——
这条日志本身是诚实的，但它**没有说清"链路自检"其实只自检了传输层、快照/事件/反作弊三段全是断的**。
读者会以为回环模式打通了整条管线。

**建议改法（不要动手改）**：
- 在 `MatchRunner` 里补一条最小接线：`transport.OnPacket += (data, len) => { ... Unpack ... ApplySnapshot ... }`，
  并按 §AM3 门槛打印"收到 N 个快照 / 丢弃 M 个坏包"；
- 或者把 `MatchRunner.cs:769` 那条日志改准，明说"只自检传输层，快照合并与反作弊尚未接线"。

**置信度：确认**（`OnPacket` 与 `ApplySnapshot` 均无订阅/调用方，穷举 grep 验证）

---

### C4. `AntiCheatHooks` 有两个"权威"违规原因**从未被任何检查使用**

**位置**：`src/Net/AntiCheatHooks.cs:63-64`（`IdentityMismatch`）、`:77-78`（`ClockAnomaly`）

**怎么查的**：对 12 个 `ViolationReason` 逐个 `grep -c "ViolationReason\.<名>"`：

```
IdentityMismatch: 0      ← 声明了但零使用
ClockAnomaly:     0      ← 声明了但零使用
其余 10 个:        1~5   （均至少被使用一次）
```

**为什么是缺陷**：`:63` 把 `IdentityMismatch` 标为 **[权威]**
（"自报的单位 id 不属于该连接"），`:77` 把 `ClockAnomaly` 标为 **[启发式]**。
文件头 `:26` 的判据说明里点名了"例: 弹匣弹药 (服务器记账)..."这类权威检查，
但这两项是**只写在枚举里的空承诺**。

`IdentityMismatch` 尤其重要：`ShotValidationRequest.AttackerId`（`:126`）的注释写着
"**[权威] 由连接身份决定, 不是客户端随便填的**" ——
但**没有任何一处代码去验证这个前提**。
`ValidateShot` 直接信任 `req.AttackerId`，攻击者可以冒充任意单位 id，
而 `Report` 会把可疑分记到**被冒充的那个受害者**头上（`:669` `GetOrCreateSuspicion(unitId)`）——
也就是说**伪造 id 可以同时嫁祸别人**。

**建议改法（不要动手改）**：
- `ShotValidationRequest` 增加一个 `AuthenticatedId`（由连接身份注入的、客户端改不了的 id），
  `ValidateShot` 开头比对 `req.AttackerId != AuthenticatedId` → `Fail(Kick/Reject, IdentityMismatch)`；
- 若本原型确实不打算做，就在枚举注释上明确标 `[未实现]`，别让读者以为它生效了。

**置信度：确认**（零使用是 grep 穷举确认；"是否属于漏实现还是刻意留白"存疑 → 建议部分已按两种情况给）

---

## D 类：查过了，没有 / 不存在

按"不要凑数"的要求，以下四类我认真找了，结论如下：

### D1. 第 1 类"注释与返回值/行为完全相反"（§AM1 那种）——**在这三个文件里不存在**

**查法**：
1. `grep -nE "return true|return false|return null|return 0|return Array\.Empty|continue;|catch|兜底|降级|保守|默认|放行|忽略|跳过"` 扫三个文件，拿到全部 60+ 个候选返回点；
2. 对每一个 `bool` 返回函数，**回到函数名与调用方**核对方向（不看注释），
   重点函数：`NetPacket.TryParse`、`TryParseInPlace`、`SnapshotMessage.Unpack`、
   `EventMessage.Unpack`、`InputMessage.Unpack`、`NetHandshakeMessage.Unpack`、
   `ClockSyncMessage.Unpack`、`SnapshotMerger.ApplySnapshot`、`EvaluateAt`、
   `AntiCheatHooks.ValidateShot/ValidateMovement/ValidateDamage`、`ShouldKick`、
   `ValidationVerdict.Valid`；
3. 额外用 `grep -n "打印\|警告\|日志\|计数\|告警"` 扫注释里**承诺了日志/计数**的地方
   （命中 `NetContracts.cs:37/229/245/286/287`、`SnapshotMerger.cs:206`）——
   承诺了但没做的，已归入 A3 / C3，不是"方向反了"。

**为什么这三个文件里没有这种 bug**：这三个文件的 bool 返回全是
"**解析成功/失败**"（`TryParse*` / `Unpack*` / `ApplySnapshot`）和
"**是否违规**"（`Valid`）两种语义，**没有 `IsBlocked` / `CanFire` 那种"true=安全 / true=放行"的方向陷阱**。
唯一接近方向陷阱的是 `ValidationVerdict.Valid`（`:85`，`Severity <= Info`），
它的方向是对的（`Valid=true` 表示干净），但它的**语义歧义**已在 B3 报出
（"判不了"和"判过了没问题"共用同一个 true）。

### D2. `AntiCheatHooks` 里"启发式违规直接 Kick"的路径 ——**没有**

**查法**：读遍 `ValidateShot`(`:374-518`)、`ValidateMovement`(`:527-583`)、`ValidateDamage`(`:593-638`)
的全部 `Fail(...)` 调用，逐个核对 `ViolationSeverity`：

- `Severity = Kick` 只有 **1 处**：`:398-402` 的 `AmmoInconsistent`，且 `authoritative: true`。✅ 符合文件头 `:43` 的"只有权威服务器的确定证据才允许到这一级"。
- 其余全部是 `Reject`（权威）或 `Suspicious`（启发式，`authoritative: false`）。
- 所有 `authoritative: false` 的调用**没有任何一处**给 `Kick`。✅

**所以**："反作弊钩子在判定时直接升级成踢人"这种 bug 不存在。
真实存在的问题是 **B4**（`ShouldKick` 的 100 分门槛不看权威标记）和 **C4**（两个权威原因未实现）。

### D3. `SnapshotMerger` 里的 `GD.Print` ——**零处**

**查法**：`for f in NetContracts SnapshotMerger AntiCheatHooks; do grep -c "GD.Print" src/Net/$f.cs; done`

```
NetContracts:   3   ← 全部在注释里（225/226/282），无可执行日志
SnapshotMerger: 0   ← 整个文件没有任何日志
AntiCheatHooks: 3   ← 691 行是唯一可执行的一条
```

`SnapshotMerger` 是这三个文件里**唯一零日志**的，
而它恰好是"降级最多"的那个（外推、冻结、回写失败、快照流中断、截断），
`:713` 的注释自己写着"外推过多 = 快照流不够密, **该报警**"却没有报警。
这是 §AM3/§AL3 那条纪律在这三个文件里最大的缺口。

### D4. `InputMessage.Unpack` / `ClockSyncMessage.Unpack` 的 `length = -1` 默认值处理 ——**有 bug，但与另外两个 `Unpack` 不一致，已归入 C1 的同类**

**位置**：`src/Net/NetContracts.cs:985`、`:1091`

```csharp
public bool Unpack(byte[] data, int length = -1)   // 982 行
{
    if (data == null) return false;
    if (length < NetProtocol.InputMessageBytes) return false;   // 985 行 —— 没有 length<0 的补全
```

对比 `SnapshotMessage.Unpack`(`:496`)、`EventMessage.Unpack`(`:800`)、`NetHandshakeMessage.Unpack`(`:1045`)
**都有** `if (length < 0) length = data.Length;`，
而 `InputMessage.Unpack`(`:985`) 和 `ClockSyncMessage.Unpack`(`:1091`) **没有**。

后果：用默认参数调 `msg.Unpack(buf)` 时 `length` 是 `-1`，
`-1 < 21` 恒成立 → **永远返回 false，且零日志**。
调用方（`LocalLoopbackTransport.cs:323` 的 `if (!msg.Unpack(body, bodyLen)) return;`）
会静默丢弃。这是一条"数据解析失败时跳过该条而不计数"，形态与 C1/C2 相同。

**当前影响为零**，因为 `grep -rn "InputMessage\b" src`（排除定义文件）**零命中** ——
没有任何地方调用 `InputMessage.Unpack`。但这是一个**等着被踩的坑**：
将来接线的人用默认参数一调，症状是"输入永远不生效"且日志干净。

**建议改法（不要动手改）**：给 `:985` 和 `:1091` 补上与另外三个一致的 `if (length < 0) length = data.Length;`。

**置信度：确认**（缺行是确认的；"当前无人调用所以无实际影响"也是确认的）

---

## E. 汇总表

| # | 文件:行 | 类别 | 一句话 | 置信度 |
|---|---|---|---|---|
| A1 | SnapshotMerger.cs:111,382 | 注释承诺不存在的接口 | `Tick(delta)` 不存在，`_lastDelta` 恒 0，nudge 速率钉死 1/60 | 确认 |
| A2 | SnapshotMerger.cs:675 | 注释与行为不符 | `TickOffline` 每帧刷新 `LastUpdateReal` → 尸体叉永不淡出 | 确认 |
| A3 | NetContracts.cs:37 | 注释承诺日志 | "打印一次警告"——全项目零日志，`LastParseRejectReason` 无人读 | 确认 |
| A4 | AntiCheatHooks.cs:689 | 死开关 + Info 级静默 | `EnforcePolicy` 从不被读；模块外部零调用；Info 级违规不打日志 | 确认 |
| B1 | SnapshotMerger.cs:493-498 | 降级静默 | 冻结用 `ch.LastX` 而非最新样本；无日志 | 确认 |
| B2 | SnapshotMerger.cs:397 | 降级静默 | 单位找不到就整个跳过回写，零日志 → 雷达与 3D 视图漂移 | 确认 |
| B3 | AntiCheatHooks.cs:531,454,380 | 判定不了时放行 | `DeltaSec<=0` / 自报字段为 0 直接 `Ok()`，连可疑分都不加 | 确认 |
| B4 | AntiCheatHooks.cs:711,720 | 注释与代码不符 | "纯启发式永远不踢"被 100 分门槛绕过；`reason` 算出来又清空 | 可疑 |
| C1 | NetContracts.cs:197 | 解析失败静默 | `ReadString` 截包返回空串，后续字段全废；SiteId 空 → HUD 不知道炸弹在哪 | 确认 |
| C2 | NetContracts.cs:512 | 跳过不计数 | 快照单位数截断后 `return true` → 敌人从地图上凭空消失 | 确认 |
| C3 | SnapshotMerger.cs:206 | 文档承诺计数 | `ApplySnapshot`/`OnPacket` 无任何调用方/订阅者，快照管线整段未接 | 确认 |
| C4 | AntiCheatHooks.cs:63,77 | 空承诺 | `IdentityMismatch`/`ClockAnomaly` 声明为权威/启发式但零使用 | 确认 |
| D4 | NetContracts.cs:985,1091 | 解析失败静默 | 两个 `Unpack` 缺 `length<0` 补全，默认参数调用恒 false（当前无人调用） | 确认 |

**未编造声明**：本表 13 条全部有 grep 或行号级证据。
D1~D3 三项是"查过了、没有"，各自的查法写在对应小节里。

---

## F. 建议的修复顺序（给主智能体参考，我不动手）

1. **A1** —— 一行修复（`_Process` 里加 `_lastDelta = delta;`），影响所有联机手感。
2. **C2** —— 玩家可见后果最直接（敌人凭空消失），且修法简单（截断即整包丢弃 + 门槛日志）。
3. **A2** —— 尸体叉永不淡出，是地图侧可见 bug；注意 `MatchRunner.cs` 我刚改过，接线那一半要留给主智能体。
4. **A4 + D3** —— 反作弊的可见性：先降 `:689` 的日志门槛到 `Info`，再考虑接一条最小链路。
5. **B3 / B4 / C4** —— 反作弊的正确性，依赖第 4 步接完线才有意义。
6. **C1 / D4** —— 等真要上联机再修，但 D4 是一行补全，可以顺手。

## G. 我没查的（避免误以为我背书）

- `src/Net/LagCompensation.cs`、`src/Net/NetTransport.cs`、`src/Net/LocalLoopbackTransport.cs`
  —— **不在本次审计范围**。我只在验证 `LocalLoopbackTransport.cs:302/323` 的调用形态时读过片段。
- 字节布局的正确性（`Pack`/`Unpack` 是否逐字段对称）—— 我只核对了 `EventMessage` 的 switch 分支
  （`Pack:693-790` vs `Unpack:813-909`，**分支对称，无遗漏，无 default 静默通过**），
  其余消息类型没做逐字段比对。
- `tests/NetContractsSmoke/Program.cs` 的覆盖质量 —— 只 grep 了它是否覆盖 `ReadString`/`Handshake`，没读全。