# 审计报告：导航层与模式层的静默降级

审计范围：`src/AI/BotNavigator.cs`、`src/Modes/Demolition.cs`、`src/Modes/MatchMode.cs`
只读审查，**未修改任何文件**。行号对应审计时的文件内容。
方法：全文读完三个文件 → 对每个可疑分支把调用链走完（BotBrain / MatchRunner / UnitBody）→ 再下结论。

---

## 结论速览

| # | 类别 | 位置 | 判定 |
|---|---|---|---|
| A | 1 注释与行为相反 | `BotNavigator.cs:302-313` + `BotBrain.cs:239-247/392` | **确认** |
| B | 1 注释与行为相反 | `BotNavigator.cs:353` | 确认（死代码） |
| C | 2 静默放弃 | `BotNavigator.cs:847-862` | **确认** |
| D | 4 默认坐标不计数 | `BotNavigator.cs:590-598` | **确认** |
| E | 2 静默放弃 | `Demolition.cs:1268-1273` | 可疑 |
| F | 4 默认坐标不计数 | `MatchMode.cs:610-628` | 确认（低危，已有日志） |
| G | 4 静默降级 | `MatchMode.cs:240-268` | 确认 |

四类里**只有第 3 类（模式规则该触发没触发）在这三个文件里没有发现确认的缺陷**，
排查过程见文末"查过了，没有"一节。

---

## A. `VerifyWithPhysics` 在真实装配顺序下**一次都不会跑** —— 注释在骗人

**优先级最高。这条与 §AM1 的 `MapLosFallback` 是同一类、同一严重度。**

### 注释原文（`src/AI/BotNavigator.cs:302-313`）

```csharp
/// <summary>
/// 用世界几何射线复核已建好的边, 剔掉"栅格说能走但实际有墙"的边。
/// 物理空间未就绪时静默跳过 (栅格结果继续有效)。
/// ...
public void VerifyWithPhysics()
{
    var target = _graphTemplate ?? this;
    if (!target._graphBuilt || target._physicsVerified) return;
    var self = _self;
    if (self == null) return;          // ← 311-313 行
```

### 为什么"静默跳过"是错的

`self == null` 时直接 `return`，**没有把 `_physicsVerified` 置真，也没有任何日志**。
注释把这个分支描述成"物理空间未就绪"这种临时状态，暗示"以后会补做"。
实际上在本项目里它**永远不会被补做** —— 见下面的调用链。

### 调用链（这才是判定依据，不是注释）

`_physicsVerified` 在整个仓库里只有 4 个写入点，全部在 `BotNavigator.cs`：

```
158:  _physicsVerified = false;              // Self setter
233:  _physicsVerified = graph._physicsVerified;   // AttachSharedGraph
298:  _physicsVerified = !verifyWithPhysics; // BuildGraph
317/354: _physicsVerified = true;            // VerifyWithPhysics 内部
```

关键在 `SharedGraphFor`（`BotNavigator.cs:194-205`）：它把模板以
`BuildGraph(false)` 建好 ⇒ **`_physicsVerified = true`**，然后**永久缓存在
`static Dictionary Shared` 里**。

再看机器人侧（`BotBrain.cs`）：

```csharp
// _EnterTree (第 383-398 行)
if (Map != null && Navigator == null) { ... }        // ← Navigator 非 null 就整块跳过
if (Navigator != null && Body != null) Navigator.Self = Body;   // 392 行
Navigator?.VerifyWithPhysics();                      // 398 行
```

`Configure()`（`BotBrain.cs:239-247`）在 `_EnterTree` 之前就把 `Navigator` 建好了
并 `AttachSharedGraph(shared)` ⇒ `_physicsVerified` 被赋值成模板的 `true`（第 233 行）。
于是 `_EnterTree` 里：

1. `if (Map != null && Navigator == null)` —— **不成立**，`Navigator` 已经非 null；
2. 第 392 行 `Navigator.Self = Body` —— setter 把 `_physicsVerified` **重新打回 false**（第 158 行），
   但注释写的是"换了物理空间, 需要重新复核"，而下面**没有任何人会来复核**；
3. 第 398 行 `VerifyWithPhysics()` —— 走到第 317 行 `target._physicsVerified = true`，
   这里 `target` 是 `_graphTemplate`（模板）。**模板的 `_physicsVerified` 早就是 true**，
   所以第 311 行的门闩 `target._physicsVerified` 为真 ⇒ **当场 return，一条射线都没打**。

即使把顺序调整成先验证再注入 Self，模板也还是那个 `true`。**只要走了共享图这条路，
物理复核就是死代码。**

### 玩家会看到什么

机器人按"栅格走廊检查"认为能走的边去走，而那些边可能有真实世界几何挡着。
表现为：**机器人贴着墙推、卡在掩体角上、或者从看起来是实心的位置穿过去**。
配合 `MaxLinkDistance = 22f` 的长边，一条 20 米的边中间隔着一堵墙，
栅格采样（步长 0.6 米、只看俯视 `SolidAtTopDown`）是有可能放过去的。
而 §AL3 说的"降级你以为一切正常"在这里完全成立 ——
日志里干干净净，因为**这条路径根本没有日志可打**。

### 置信度：**确认**（调用链每一步都读过；`Shared` 缓存 + 门闩方向是唯一判据）

### 建议改法（**不要动手**）

1. 把门闩从"模板级"改成"**是否真的复核过**"，并且让**未复核**这件事可见：
   `VerifyWithPhysics` 在 `self == null` / `space == null` 两个提前 return 上各打一条
   门槛告警（照 `MaybeWarnDegraded` 的 1/50/500/5000 次节奏，避免刷屏）。
2. `SharedGraphFor` 不该用 `BuildGraph(false)` 把门闩设成"已复核"。
   `verifyWithPhysics=false` 的语义是"现在不验，以后验"，可它写的却是
   `_physicsVerified = !verifyWithPhysics = true`。**这是根因：一个"待办"被写成了"已完成"。**
   建议拆成两个标志：`_graphBuilt`（图在不在）与 `_physicsVerified`（验没验），
   前者才是 `BuildGraph` 的门闩。
3. 加一条运行期自检（照 §AM4 的纪律：自检本身也要自检）——
   对局开局打一行 `[BotNavigator] 物理复核: N 条边, 剔除 M 条`。
   **M=0 且 N=0 就说明根本没跑**，这正是当前无法区分的那种假通过。

---

## B. `BotNavigator.cs:353` 的注释指向一个已经失效的意图

```csharp
// 自己这份副本也同步成"已复核", 免得下一个机器人又打一遍
_physicsVerified = true;
```

**为什么是缺陷**：注释说"免得下一个机器人又打一遍"，但"下一个机器人"的判据是
`target._physicsVerified`（第 311 行，`target` = 模板），**不是**这一行的 `_physicsVerified`。
所以这行对"避免重复打射线"没有任何贡献，是死写入。

真正会读实例自己那份 `_physicsVerified` 的只有第 311 行在 `_graphTemplate == null`
（即没走共享图）的情况，以及第 158 行的 `Self` setter 会把它打回 false ——
而打回 false 之后没人再验（见 A）。

**玩家会看到什么**：单独看不产生行为差异，它是 A 的一部分。**置信度：确认**（死代码判定）。

**建议**：删掉这行，或者让它承担真实语义（例如"记录本实例是否已确认过复核"给自检用）。
不要留着——它会让人误以为"复核去重"已经处理过了。

---

## C. `Replan` 找不到路径时清空路径却留下 `HasGoal = true`

### 代码原文（`src/AI/BotNavigator.cs:847-862`）

```csharp
public void Replan(Vector2 from, Vector2 to)
{
    PathTopDown.Clear();
    PathWorld.Clear();
    PathIndex = 0;
    if (!HasGoal) return;

    var td = FindPath(from, to);
    if (td.Count == 0) return;          // ← 855 行：无日志、无计数、不通知
    ...
}
```

对比 `FindPath` 自己的文档注释（`BotNavigator.cs:601-603`）：

```csharp
/// 找不到路径时返回空表 (调用方应改成直线靠近或直接换目标)。
```

`Replan` 是 `FindPath` 的**唯一生产调用方**（另一个是 `SetGoal`→`Replan`），
而它**没有**"改成直线靠近"，也**没有**"换目标"，**也没有日志**。

### 后果链（走完调用链才敢下这个结论）

`td.Count == 0` ⇒ 路径为空 ⇒ `PathIndex = 0` ⇒
`PathDirection`（第 965-988 行）里 `PathIndex < PathTopDown.Count` 不成立 ⇒
掉到第 982 行的"路径走完/不存在 → 直接指向最终目标" ⇒
机器人**朝目标点走直线**。

**这一步本身是合理的兜底**（注释里说的"直线靠近"确实生效了，走的是另一条分支）。
真正的问题是**它不计数、不告警**：

- `IsPathFinished`（第 1034-1042 行）判据是"离目标 < 1.2 米"，走直线永远到不了 ⇒ 恒为 false；
- `UpdateStuckDetection` 若机器人被墙挡住 ⇒ 2.5 秒后返回 true，宿主换目标 —— 这条路是通的；
- 但如果**机器人卡在"直线走不动但锚点还在缓慢移动"**（比如贴着墙滑），
  位移一直 ≥ 0.35 米 ⇒ 卡住检测**永不成立** ⇒ 机器人**永远贴着同一面墙磨**，
  日志里一个字都没有。

**玩家会看到什么**：机器人对着墙走，或者在两堵墙之间反复蹭，看起来"很蠢但像活的"。
这正是最难被发现的那类降级 —— 它不像"站着不动"那么显眼，
所以真机测试时容易被当成"AI 走位差"而不是"寻路失败"。

### 置信度：**确认**（`FindPath` 返回空表的路径已逐条核对：`_nodes.Count < 2`、
`start/goal < 0`、`AStar` 失败、回溯失败共 4 条，全部静默）

### 建议改法（**不要动手**）

1. `Replan` 里 `td.Count == 0` 时打一条门槛告警（1/50/500/5000 次节奏），
   带上 `from`/`to` 的俯视坐标与 `_nodes.Count` —— 后者能区分
   "地图没节点"和"图上有节点但不连通"这两种完全不同的病因。
2. 加一个 `public int RepathFailures { get; private set; }` 计数，
   给自检用（开局后 N 秒报一次 `寻路失败 N 次`）。
3. 更要紧的：`FindPath` 文档承诺的"调用方应改成直线靠近**或直接换目标**"
   在 `Replan` 里只实现了前一半。应当让 `Replan` 返回 bool（成功与否），
   让宿主（BotBrain）有机会在连续失败 N 次后换目标 —— 现在的行为是把决策权悄悄吞掉了。

---

## D. `NodePos` / `NodeWorldPos` 对越界下标返回原点，不计数

### 代码原文（`src/AI/BotNavigator.cs:590-598`）

```csharp
/// <summary>取节点下标对应的俯视坐标。</summary>
public Vector2 NodePos(int index)
    => index >= 0 && index < _nodeWorld.Count ? _nodeWorld[index] : Vector2.Zero;

/// <summary>取节点下标对应的世界坐标 (含地面高度)。</summary>
public Vector3 NodeWorldPos(int index)
{
    Vector2 td = NodePos(index);
    return ToWorld(td, GroundHeightAt(td));
}
```

### 为什么是缺陷

越界返回 `Vector2.Zero` —— **一个看起来完全合法的地图坐标**。
调用方（`BotBrain.NodeWorldOf`，第 1468-1476 行）拿到的是一个正常 `Vector3`，
**没有任何办法区分"这是 0 号节点"和"这是越界兜底出来的原点"**：

```csharp
int idx = nav.NodeIndexOf(n);
if (idx < 0) return MapData.TopDownToWorld(n.Pos.X, n.Pos.Y, 0f);   // 这条有判据
return nav.NodeWorldPos(idx);                                        // 这条 idx 已保证 >= 0
```

调用方确实先查了 `NodeIndexOf`，所以**当前**不会越界。
但 `NodeWorldPos` 是 `public`，且它的兜底值与原点是同一个值 ——
**只要将来有人直接拿一个 `NavEdge.ToIndex` 传进来，就会静默拿到地图原点**。

真正的隐患在 `GroundHeightAt(Vector2.Zero)`：原点上可能没有任何 floor/box ⇒
第 440 行 `return float.IsNegativeInfinity(best) ? 0f : best;` ⇒ 返回高度 0。
于是得到一个**贴着世界原点、高度 0 的目标点**。

**玩家会看到什么**：如果哪天被触发，机器人会全体朝地图原点（多半在墙里/地图外）集合。
现在触发不了，但**它是一个已经上膛的枪**：`Vector2.Zero` 作为兜底值和合法值同形，
属于"降级不可见"的最纯形态。

### 置信度：**确认**（代码行为确认；**当前不可达** —— 这点必须说清楚，不要当成活 bug 报上去）

### 建议改法（**不要动手**）

不要返回 `Vector2.Zero`。要么 `throw new ArgumentOutOfRangeException`（越界是编程错误，
该炸就炸），要么返回 `bool TryNodePos(int index, out Vector2 p)` 把失败显式交给调用方。
如果为了性能不想抛，至少加一个 `public int InvalidNodeAccess { get; private set; }`
计数 + 一条告警。

---

## E. `TickBotAutoDefuse` 里 `BeginObjective` 返回 false 时静默放弃（可疑）

### 代码原文（`src/Modes/Demolition.cs:1264-1274`）

```csharp
// 0.6 秒站立阈值: 无配置键, 取"确认自己真的站在这儿而不是路过"的短暂停顿
if (held < 0.6f) continue;

IronFlow.AI.IObjectiveHandler handler = this;
if (handler.BeginObjective(u))
{
    _botStandOnBomb.Remove(u.UnitId);
    var intel = State.GetOrCreate(u.UnitId);
    PublishFeed($"{intel.Name} 开始拆除 C4");
}
```

### 为什么可疑

`BeginObjective` 返回 false 时**什么都不做**，而且 `_botStandOnBomb[u.UnitId]`
**还留着那个 ≥ 0.6 的值**，于是下一帧 `held` 继续累加、继续调 `BeginObjective`、
继续返回 false —— **每帧一次，无限重试，一条日志都没有**。

关键在于 `BeginObjective` 的 false 有两种完全不同的含义，这里分不开：

```csharp
// 拆包分支 (Demolition.cs:834-835)
if (_phase == DemolitionPhase.Planted && State.Bomb.Planted &&
    actor.Team != _attackTeam && WithinDefuseReach(actor))
```

调用方 `TickBotAutoDefuse` 在调它之前**已经检查过**
`_phase == Planted && Bomb.Planted`（第 1240 行）、
`u.Team != _attackTeam`（第 1251 行）、
`WithinDefuseReachFrom(u, bombPos)`（第 1255 行）。
条件几乎完全重合，所以理论上不该 false。

**但两处判据不是同一个**：调用方用的是
`WithinDefuseReachFrom(u, bombPos)`，其中 `bombPos = new(PlantX, 0f, PlantZ)`（第 1246 行，Y 写死 0）；
`BeginObjective` 用的是 `WithinDefuseReach(actor)`，它走
`WithinDefuseReachFrom(u, new(PlantX, u.GlobalPosition.Y, PlantZ))`（第 1404 行）。
两者水平距离判据相同（第 1409-1413 行只用 X/Z），**所以目前等价** ——
这是我把这条标成"可疑"而不是"确认"的原因。

真正会让它 false 的只剩一个缝隙：**调用方第 1252-1253 行已经排除了
`_defuseProgress` / `_botObjectiving` 里有的单位**，但 `BeginObjective` 的
下包分支（第 820-822 行）判的是 `CarrierUnitId == actor.UnitId`——
进攻方持包者不在调用方范围内（第 1251 行已按队伍排除），所以也不会串。

### 玩家会看到什么

**当前推演不出可达路径**，所以我不断言它有 bug。风险在于：
一旦两处判据将来漂移（例如给 `WithinDefuseReach` 加上高度检查，
而 `TickBotAutoDefuse` 的 bombPos 仍然 Y=0），
就会出现"机器人站在 C4 上、进度条不动、日志里一个字都没有"——
而 §AE6 那次"12 米处 BeingDefused=True"就是这类判据漂移的产物。

### 置信度：**可疑**（我没能构造出可达路径；列出是因为**失败分支无日志**这点本身成立）

### 建议改法（**不要动手**）

给 `else` 加一条门槛告警：`BeginObjective` 返回 false 时打
`[Demo] 机器人 {name} 站在 C4 上但 BeginObjective 拒绝 (phase={_phase}, planted={...}, team=...)`，
并把 `_botStandOnBomb.Remove(u.UnitId)` 也执行掉（避免每帧重试刷屏 + 空转）。
**这条改动本身很小，且能让"判据漂移"从不可见变成一条日志。**

---

## F. `ChooseSpawn` 的兜底链有两级，只有一级有日志

### 代码原文（`src/Modes/MatchMode.cs:610-628`）

```csharp
protected Vector3 ChooseSpawn(Team team, Vector3? avoidNear = null)
{
    var map = Map;
    var fallback = new Vector3(0f, 0f, 0f);
    if (map == null) return fallback;              // ← 614 行：无日志

    List<Vector2> points = map.SpawnPoints(team);
    if (points == null || points.Count == 0)
    {
        Rect2 safe = map.SafeZone(team);
        if (safe.Size.LengthSquared() > 1e-4f)
        {
            Vector2 c = safe.GetCenter();
            return GroundToWorld(c);               // ← 624 行：无日志
        }
        GD.PrintErr($"[Mode] 地图 {map.Id} 没有 {team} 队出生点, 复活点回退到原点");
        return fallback;
    }
```

### 为什么是缺陷

三级降级，**只有最后一级有日志**：

| 降级级别 | 有没有日志 |
|---|---|
| `map == null` → 返回原点 (0,0,0) | **无** |
| 无出生点但安全区有效 → 返回安全区中心 | **无** |
| 两者都没有 → 返回原点，打 `PrintErr` | 有 |

中间那级（第 624 行）最危险：它**静默**把全队复活在安全区中心。
安全区中心通常是开阔地 ⇒ **全队出生即被架**，而日志里干干净净。
方法注释写的是"退到安全区中心"，语气像是设计意图，
但它同样会让"地图出生点没配对"这个真实问题永远不被发现。

**玩家会看到什么**：地图出生点配置漏了某队 ⇒ 该队每回合都从同一个开阔点出生 ⇒
玩家会觉得"对面机器人枪法特别好"，而不是"地图配置有问题"。

### 置信度：**确认**（行为确认；触发条件是地图配置缺失）

### 建议改法（**不要动手**）

前两级各补一条 `GD.PrintErr`（或门槛告警）。
另外 `map == null` 那条尤其该打——它意味着整个对局在没有地图的情况下开跑，
而 `SpawnAllForRound`（`Demolition.cs:295-299`）在这种情况**是**有日志的
（`"[Demo] 地图缺失, 无法布防回合"`），两处不一致。

---

## G. `PublishDamageEvent` 靠"最近距离"反推受害者 —— 会归错人，且无告警

### 代码原文（`src/Modes/MatchMode.cs:240-268`）

```csharp
var bus = GameSession.Instance?.Bus;
if (bus == null) return;                                  // ← 243 行：无日志

// 本回调只知道攻击者 id, 受害者要从来源位置反推:
// 受击瞬间"离伤害来源最近的那个不是攻击者的单位"就是被打的人。
UnitBody? victim = null;
float bestDist = float.MaxValue;
foreach (var cand in _units)
{
    if (cand == null || cand.UnitId == attackerId) continue;
    if (cand.State != Core.UnitState.Alive) continue;
    float d = cand.GlobalPosition.DistanceTo(fromPos);
    if (d < bestDist) { bestDist = d; victim = cand; }
}
if (victim == null) return;                               // ← 258 行：无日志
```

### 为什么是缺陷

注释承认这是"够准"的启发式（"也够准 —— 因为弹道命中时来源点必然贴着受害者"），
但**没有任何东西保证这个假设**：

- **爆炸/燃烧瓶/AOE**：`fromPos` 是爆炸中心，离它最近的可能不是受害者。
  `ApplyExplosion`（`Demolition.cs:1218`）调的是 `u.ApplyDamage(dmg, false, -1, center)` ——
  `attackerId = -1`，而循环里 `cand.UnitId == attackerId` 永远不成立（没有单位 id 是 -1），
  所以**受害者是"离爆炸中心最近的那个活人"，通常就是死者本人**，这条侥幸是对的；
  但如果一次爆炸同时波及 3 人，三次 `Damaged` 事件的 `fromPos` **都是同一个 center**，
  三次反推出的受害者**全都是同一个人**（最近的那个）。
  ⇒ 伤害指示器指向错误方向，另外两人的受击指示器不亮。
- 团队竞技里两人贴在一起时同样会归错。

而且 `Bus == null` 时（第 243 行）静默 return —— 与 `Attach` 里
第 104-105 行那条 `"[Mode] GameSession 缺失"` 的告警**不是同一次**：
`Attach` 打过一次，之后 `Bus` 又被换成 `GameSession.Instance?.Bus`，
如果 `GameSession` 中途失效，这里就静默失效了。

**玩家会看到什么**：被 AOE 波及的两人里，只有一个人出现受击方向指示器，
另一个人被打却没有方向反馈 —— 玩家会以为"我没被那发榴弹打到"。

### 置信度：**确认**（代码行为确认；影响限于 UI 反馈，不影响结算）

### 建议改法（**不要动手**）

`UnitBody.Damaged` 的签名（`UnitBody.cs:334`）已经带了 `fromPos` 和 `attackerId`，
但**没有受害者 id**。根治办法是在 `Damaged` 上加一个 `victimId`
（`ApplyDamage` 的 `this` 就是受害者，加一个参数即可），
然后这里直接 `UnitById(victimId)`。
退一步的办法：给这个启发式加一个距离上限（例如 3 米外就判定"不确定"，
不发事件或发一个标记为"低置信"的事件），并把"反推失败"计数打出来。

---

## 查过了，没有

### 第 3 类：模式规则里该触发却没触发的分支 —— **在这三个文件里没有发现确认的缺陷**

这一类是上一轮踩坑最狠的地方（"爆破模式没有进攻方行为分支"那次误报），
所以我是**先把调用链走完再下结论**的，排查过程：

1. **先查了最像目标的地方**：`Demolition.cs:1231-1237` 的类注释断言
   "机器人不会主动去拆包 —— BotBrain 只在 ShouldPlant 为真且自己持包时调 IObjectiveHandler"。
   顺着这句去搜 `ShouldDefuse`，发现 **`BotBrain.cs:718` 有 `if (ShouldDefuse) TickDefuseIntent(body);`**，
   并且 `MatchRunner.cs:1262` 明确写了 `ShouldDefuse = ModeNode is Modes.Demolition`。
   ⇒ **那段注释已经过期了**（它描述的是补 `TickDefuseIntent` 之前的状态），
   但**功能是在的**，不是缺陷。这正是"搜标识符 ≠ 搜行为"的反向教训：
   这里差点因为一句注释而误报。

2. **逐一核对了爆破的每个回合出口**，确认都有触发路径：
   - 时间耗尽 → `TickLive` 第 471 行 `EndRound`，有 feed；
   - 全歼 → `TickElimination` 第 1360/1366/1372 行三个分支，各有 feed；
   - 起爆 → `TickPlanted` 第 494 行 `Detonate`，有 feed；
   - 拆包成功 → `CompleteDefuse` 第 1143 行 `EndRound`，有 feed；
   - 回合数打满 → `TickRoundEnd` 第 514/521 行，两个条件都通向 `FinishMatchByRounds`。
   **没有"该结束回合但静默继续"的分支。**

3. **核对了"该下包却没下"的可能缝隙**：`BeginObjective` 的下包分支
   （`Demolition.cs:820-831`）判据是 `Live && !Planted && 进攻方 && 持包 && 在目标包点`，
   与 `CanPlant`（第 715-726 行）逐条对齐；
   进度推进由 `TickBotObjectives`（第 959-982 行）完成，
   它在 `TickObjectiveActors`（第 926 行）里被无条件调用，
   而后者在 `TickLive`（第 464 行）和 `TickPlanted`（第 489 行）里都调了。
   ⇒ **链路是通的**，`_plantProgress` 有人推。
   （§AM 之前的那个"防守方不拆包"的真因已经被 `TickBotObjectives` 补掉了。）

4. **核对了 `TickObjectiveActors` 的取消分支**（第 900/915 行）：
   单位死亡或离开范围时调 `CancelObjectiveById`，
   而后者第 1046-1056 行**会发 feed**（"中断了拆包"/"中断了下包"）。
   ⇒ 中断是**可见的**，不属于静默降级。

### 第 4 类的一部分：`BotNavigator` 里没有"返回 null 而不计数"的查询

逐个查过所有返回 `null` 的 public 查询：
`NearestNode`(506)、`PickNodeByTag`(526/536)、`NodeIndexOf`(238)、`RampAt`(482)、
`NearestIndexOf`(573)、`NearestNodeIndex`(757)。
它们的 null/-1 语义都在文档注释里写明了（"找不到返回 -1"、"没有则 null"），
且调用方（`BotBrain.NodeWorldOf` 等）**都做了判空**。
**唯一的问题是 D 那条 `Vector2.Zero` 兜底** —— 它是"默认坐标"而不是"null"，
所以恰好躲过了调用方的判空。

### `MatchMode` 里没有静默吞异常/吞错误

`TryCallRespawnOnController`（第 749-765 行）是**正面教材**：
找不到控制器、方法不存在，两种情况各打一条 `GD.PrintErr`，
注释还明写"打警告而不是静默失败 —— 这属于装配缺失, 必须能被发现"。
`ReconcileUnits`（第 435-453 行）的两个提前 return 是纯性能路径，不是降级。
`Tick` 第 154-156 行对 NaN/负 delta 的钳制也不产生行为差异。
**这三处查过了，都没有问题。**

---

## 给主智能体的优先级建议

1. **A** 必须先修 —— 它意味着"物理射线复核"这个功能在当前装配顺序下**从未生效过**，
   而所有下游（机器人走位质量）都建立在"它生效了"的假设上。
   修完之后**必须加一条"N 条边剔除 M 条"的运行期日志**，否则又是一个无法自证的功能。
2. **C** 次之 —— 寻路失败不计数，等于把"AI 走位差"和"寻路失败"混为一谈，
   而 §AE4/§AE6 那两轮排查很可能就被这个混淆误导过。
3. **G** 影响手感但不影响结算，可以排在后面。
4. **D** 现在不可达，属于"上膛的枪"，修它成本极低（改个返回值），建议顺手。
5. **E** 可疑，**建议只加告警不改逻辑** —— 我没能构造出可达路径，
   不要在没有运行时证据的情况下动它的判断条件。