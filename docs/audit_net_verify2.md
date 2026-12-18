# 核查报告：audit_net_fallback.md 的 A2 / A3 / A4

核查日期：2026-12-18
核查性质：**只读**。未修改任何源文件，未 build，未跑 Godot，未 commit/push。
核查对象：`docs/audit_net_fallback.md` 的 A2、A3、A4 三条。
方法：每条自己走一遍完整调用链（写入点 → 消费点 → 可达性），不采信报告结论。

---

## 0. 一句话结论

| 条目 | 报告说 | 核查结论 |
|---|---|---|
| **A2** | 尸体叉 X 永久画在地图上、永不淡出 | **不成立**。报告漏看了"尸体有自己的时间戳"这一层 —— `DiedAt` 优先，`LastUpdateReal` 只是兜底分支，而那个兜底分支在离线语义下**不可达**。玩家看到的是正常的 5 秒淡出。 |
| **A3** | 版本不符零日志，`LastParseRejectReason` 无人读 | **成立**（且比报告说的更严重一点：引擎内唯一实际走的 `TryParseInPlace` **连返回码机制都没有**）。但"玩家会看到连上了却世界不动"当前**不可达**。 |
| **A4** | `EnforcePolicy` 从不被读 + 模块外部零调用 | **成立**（四条"绕过通道"逐一排除后确认）。但报告的**第 3 个子论断（Info 级"进可疑分但不打日志"）说反了** —— Info 级连可疑分都不进。 |

**行号偏移提醒**：报告里 `SnapshotMerger.cs` 的行号整体比当前文件**小 24**（`TickOffline` 里的 `LastUpdateReal` 报告写 675，实际 **699**；`MatchRunner` 调用点报告写 1779，实际 **1794**）。原因是用户刚改过 `SnapshotMerger.cs`。`NetContracts.cs` / `AntiCheatHooks.cs` / `MapDrawLayers.cs` 的行号**准确**。本报告一律用当前实际行号。

---

## A2 —— 不成立（报告漏了 (c) 那一层）

### 逐问答复

#### (a) `TickOffline` 真的每帧刷 `LastUpdateReal` 吗？—— **是**

`src/Net/SnapshotMerger.cs:689-702`：

```csharp
public void TickOffline(RuntimeState state)
{
    if (state == null) return;

    double now = LocalNow;
    foreach (var kv in state.Units)
    {
        var intel = kv.Value;
        // 这里只做两件事: ① 刷新"最后更新时间"让淡出逻辑正常; ② 保证 Intel 条目存在。
        intel.LastUpdateReal = (float)now;                        // :699  ← 无条件
        if (intel.State == UnitState.Alive) intel.DiedAt = -1f;   // :700
    }
```

调用点 `src/Game/MatchRunner.cs:1794`，位于 `MatchRunner._Process`（`:1746`）内，**无条件、每帧**：

```csharp
// 网络层的离线兜底。它做两件无害的事: 刷新"最后更新时间"让雷达淡出逻辑正常,
// 以及保证 Intel 条目存在 —— **不改单位位置** (位置由 UnitBody 自己写)。
// 勾选了回环模式时同样调它: 回环只是自检消息链路, 本地模拟仍是权威。
_merger?.TickOffline(state);
```

`LocalNow`（`SnapshotMerger.cs:198`）= `Time.GetTicksMsec() / 1000.0`。**这一条确认。**

#### (b) `MapDrawLayers` 真的用这个字段决定淡出吗？—— **是，但只是兜底分支**

`src/MapUI/MapDrawLayers.cs:182-194`：

```csharp
private static void DrawCorpse(CanvasItem ci, MapProjection p, UnitIntel u, float now,
    float fadeSeconds)
{
    float diedAt = u.DiedAt >= 0f ? u.DiedAt : u.LastUpdateReal;   // :185
    if (diedAt <= 0f) return;

    float age = now - diedAt;
    if (age < 0f || age > fadeSeconds) return;

    float alpha = 1f - (age / fadeSeconds);
    MapTheme.DrawCorpseX(ci, p.Project(MapTheme.TopDownOf(u)), 4.5f,
        MapTheme.CorpseColor, alpha * 0.8f);
}
```

`u.LastUpdateReal` 只出现在 `? :` 的**后半段**。报告在 A2 正文里引用的正是这一行，但**结论只算了后半段**。

#### (c) 淡出逻辑读的是同一个字段，还是另有尸体自己的时间戳？—— **另有，而且优先**

**这是 A2 不成立的根因。** 尸体有自己的时间戳 `UnitIntel.DiedAt`（`src/Core/RuntimeState.cs:151`，默认 `-1f`），并且在 `:185` **优先于** `LastUpdateReal`。

要让"永久画 X"成立，必须同时满足 **`State == Dead`（或 `Spectating`）** 且 **`DiedAt < 0`**。穷举全仓库所有把状态置成 Dead 的写入点，**每一个都同时写了 `DiedAt`**：

| 写入点 | 代码 | DiedAt 是否同时写 |
|---|---|---|
| `src/Combat/UnitBody.cs:341-354` `Kill()` | `State = UnitState.Dead;` → `if (Intel != null) { Intel.State = Dead; ...; Intel.DiedAt = Time.GetTicksMsec()/1000f; }` | **是**（`:349`） |
| `src/Modes/MatchMode.cs:271-284` `OnUnitDied`（订阅 `u.Died`，`:194`） | `if (intel.DiedAt < 0f) intel.DiedAt = (float)Time.GetTicksMsec()/1000f;` | **是**（`:284`） |
| `src/Net/SnapshotMerger.cs:630-637` `ApplyEvent` 的 Kill 分支 | `v.State = UnitState.Dead; ... if (v.DiedAt < 0f) v.DiedAt = (float)LocalNow;` | **是**（`:636`） |
| `src/Net/SnapshotMerger.cs:334-338` `MergeUnit` | `if (s.State == Dead && intel.DiedAt < 0f) intel.DiedAt = LocalNow;` | **是**（`:336`） |

`grep -rn "State = UnitState" src/` 的**全部**命中（8 处）：`UnitBody.cs:343/347/360/368`、`RuntimeState.cs:120`（字段默认值）、`MatchRunner.cs:1458`（建单位时的初始 Alive）、`SnapshotMerger.cs:622/634`。**没有任何一处能把 `State` 置成 Dead 而不写 `DiedAt`。**

而 `UnitBody.Intel` 在死亡时是否可能为 null？不可能：
- `MatchRunner.cs:1464` `body.Intel = intel;`（`CreateUnit` 里建），`:1494` `GameSession.Instance!.State.Units[id] = intel;` —— **`Intel` 和 `State.Units[id]` 是同一个对象**；
- `MatchMode.cs:191` `if (u.Intel == null) u.Intel = intel;` 是兜底；
- `MatchRunner.cs:1115` / `:1639` 也各自绑定过一次。

`UnitState.Spectating`（`RuntimeState.cs:32`）全仓库**只有枚举声明和 `MapDrawLayers.cs:150` 的读取**，**零处写入** —— 不可达。

**结论：离线语义下 `State == Dead ⟹ DiedAt >= 0`，所以 `:185` 永远走前半段 `u.DiedAt`，`TickOffline` 刷的 `LastUpdateReal` 根本进不了减法式。**

#### (d) 玩家实际会看到什么？—— **正常淡出，没有 bug**

一个单位死后：`UnitBody.Kill` 写 `DiedAt = T`（`:349`）→ 之后每帧 `TickOffline` 把 `LastUpdateReal` 推到 now，但 `DrawCorpse` 读的是 `DiedAt = T` → `age = now - T` 线性增长 → 5 秒后 `age > fadeSeconds` 直接 `return`，X 消失。`fadeSeconds` 默认 5f（`MapDrawLayers.cs:137`，两个调用方 `RadarView.cs:376` / `TacticalMapView.cs:540` 都用默认值）。

时间基准也是自洽的：`DiedAt` 用 `Time.GetTicksMsec()/1000f`，`MapMarkerStore.NowSeconds`（`:118`）由 `Tick(SystemSeconds())` 喂（`RadarView.cs:210`、`TacticalMapView.cs:183`），`MapMarkerStore.SystemSeconds()`（`:133`）同样是 `Time.GetTicksMsec()/1000f`。`MatchMode.cs:275-282` 的注释明确记录了这个统一。

### 报告里**确实成立**的两个小点（不影响 A2 结论，但值得留给主智能体）

1. **注释承诺的"② 保证 Intel 条目存在"确实不存在。** `TickOffline` 的循环体只有 `:699` / `:700` 两行，没有 `GetOrCreate`（对比 `SyncLocalUnit` 的 `:715` 是真调了 `state.GetOrCreate(body.UnitId)`）。不过**无害**：`TickOffline` 只遍历已有条目，本来就不可能新建；而所有单位在装配期就已进表（`MatchRunner.cs:1494`）。属于**注释过度承诺**，不是功能缺失。

2. **`:699` 这一行在当前代码里实际是纯空操作。** 报告没说到这一层，但它比"尸体不淡出"更接近真相：
   - `LastUpdateReal` 全仓库**只有一个读者** —— `MapDrawLayers.cs:185`（`grep -rn "LastUpdateReal" . --include=*.cs --include=*.gd` 穷举：写 = `BotPerception.cs:430` / `SnapshotMerger.cs:304/699/723`，读 = 仅 `MapDrawLayers.cs:185`）。
   - 那个唯一的读者只在 `DiedAt < 0` 时才用它，而上文已证明该分支不可达。
   - 所以 `:699` 的注释"刷新'最后更新时间'让淡出逻辑正常"**描述的目的当前不可能达成** —— 不是"刷新过头了"，而是"刷了也没人用"。这是一个**写-only 字段**，属于 A 类"注释承诺了代码里没有的东西"的形态，但严重度远低于报告说的"玩家可见 bug"。

3. **报告说 `:700` 会"用本地陈旧状态覆盖服务器权威死亡时间"—— 不对。** `:700` 的条件是 `if (intel.State == UnitState.Alive)`，它**只碰活人**，一个 Dead 单位的 `DiedAt` 它动不到。而且就算真到联机，覆盖路径也不成立（见下条）。

4. **报告说的"联机路径每帧都在用本地状态覆盖权威状态"当前不可达**：`ApplySnapshot` / `ApplyEvent` 全仓库**零调用方**（`grep -rn "ApplySnapshot\|ApplyEvent" src/ tests/` 只命中 `SnapshotMerger.cs` 内的定义与自引用注释），`NetTransport.OnPacket`（`NetTransport.cs:116`）也**零订阅者**。所以联机语义下的冲突是假想的。（这一层与报告的 C3 重合，C3 是对的。）

**A2 置信度：不成立。** 代码路径我确认走通了；但"构造得出玩家可见后果"这一步**我构造不出来**，因为前置条件 `Dead ∧ DiedAt < 0` 被穷举否掉了。按核查纪律，这里写"不成立"，不写"可疑"。

---

## A3 —— 成立（且比报告说的更严重一点）

### 1. `:36-37` 的注释承诺 —— 确认存在

`src/Net/NetContracts.cs:36-37`：

```
//     - 升版后: ① 本常量 +1; ② 同步修改所有 Pack/Unpack; ③ NetPacket.TryParse 遇到版本不符
//       会直接丢包并打印一次警告 (绝不静默错读);
```

### 2. 全项目零可执行日志 —— 确认

`grep -n "GD.Print\|PrintErr\|Print(" src/Net/NetContracts.cs` → **3 处命中，全在注释里**：

```
225:        /// <para>为什么用返回码而不是直接 GD.Print:
226:        /// GD.Print 需要 Godot 引擎运行时。脱离引擎跑纯单元测试时调用它会段错误,
282:                // 这里**不能无条件调 GD.Print**: 它需要 Godot 引擎运行时,
```

整个 `NetContracts.cs` **没有一条可执行的日志语句**。确认。

### 3. `LastParseRejectReason` 无人读 —— 确认（全 `src/` + `tests/` grep）

`grep -rn "LastParseRejectReason" src/ tests/`：

```
src/Net/NetContracts.cs:247:  public static RejectReason LastParseRejectReason { get; private set; } = RejectReason.None;   ← 定义
src/Net/NetContracts.cs:288:      LastParseRejectReason = RejectReason.ProtocolVersionMismatch;                              ← 唯一赋值
```

**共 2 处，零读取点。** 报告说 3 处是把它算上了 `docs/ISSUES_LOG.md:835`（那是文档，不是代码）。加上审计报告自身和我这份报告，仓库里 `LastParseRejectReason` 的文本命中共 8 处，**代码命中 2 处，全是"定义 + 赋值"，无读**。确认。

### 4. **报告没说到的更强一层：引擎内唯一实际走的解析函数根本没有返回码机制**

报告说"唯一调用方是 `LocalLoopbackTransport.cs:302`，它不看 `LastParseRejectReason`"。这没错，但更关键的是：

`grep -rn "TryParseInPlace\|NetPacket.TryParse" src/ tests/`：

```
src/Net/LocalLoopbackTransport.cs:302   ← 引擎内唯一调用方，用的是 TryParseInPlace
src/Net/NetContracts.cs:304             ← TryParseInPlace 定义
tests/NetContractsSmoke/Program.cs:38/65/88/113/120/165   ← 6 处，全用 TryParse
```

而 `src/Net/NetContracts.cs:304-317` 的 `TryParseInPlace`：

```csharp
ushort version = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(2, 2));
if (version != NetProtocol.ProtocolVersion) return false;    // :313  ← 光秃秃的 return false
```

它**完全不设置** `LastParseRejectReason`。于是 `:282-287` 注释里承诺的设计（"把日志挪出纯函数路径: 用返回码告诉调用方, 由调用方在引擎内决定要不要打日志"）在**唯一真正跑在引擎里的那条路径上根本没实现** —— 引擎走的是没有返回码的那一个变体。只有单元测试会走 `TryParse`，而单元测试恰恰不需要日志。

`LocalLoopbackTransport.cs:302-311` 的调用形态确认无任何日志：

```csharp
if (NetPacket.TryParseInPlace(qp.Data, qp.Length, out var kind, out int off, out int len))
{
    if (kind == NetPacketKind.Ping) { RespondPong(qp.Data, off, len); return; }
}
RaisePacket(qp.TargetPeer, qp.Data, qp.Length);   // 解析失败也照样上抛
```

（顺带：解析失败时它**连 `return` 都不做**，直接 `RaisePacket` 把坏包原样丢给上层 —— 这是比"零日志"更实际的静默点，但不在本次三条核查范围内。）

### 5. 一个报告没提的细微矛盾

文件里有**两段互相矛盾**的注释：
- `:36-37`（文件头升级流程）说 `TryParse` "会直接丢包并**打印一次警告**"；
- `:282-287`（实现处）说 "这里**不能无条件调 GD.Print**……唯一安全的做法是把日志挪出纯函数路径"。

后者是**有意识的工程决策**（脱离引擎跑测试会 0xC0000005），前者是**该决策之前的遗留陈述**。所以这不算"作者忘了打日志"，而是"文件头注释没跟着实现更新"。真正的缺口是**调用方那一半没接**（第 4 点）。修复顺序应当是：先在 `LocalLoopbackTransport.Deliver` 里按 §AM3 门槛打日志 + 让 `TryParseInPlace` 也设 `LastParseRejectReason`，再把 `:36-37` 的措辞改准。

### 6. 可达性：**当前不可达**

`NetProtocol.ProtocolVersion` 是本进程内的常量，`Create`（`:253`）打包时写的和 `TryParse` 校验时读的是同一个常量。回环传输是**单进程**自发自收。所以"版本不符"在当前构建里**构造不出来**。

报告说的"症状会是连上了但世界完全不动，而日志干净如新"—— 这是**将来真上联机、对端协议版本不一致**时的推演，不是当前可复现的现象。按核查纪律，这一句应标注为"推演/不可达"，报告没这么标。

**A3 置信度：确认（注释与实现的缺口）**；**推演部分（联机版本不符的玩家可见后果）：当前不可达**。

---

## A4 —— 成立（但报告的第 3 个子论断说反了）

### 子论断 1：`EnforcePolicy` 从不被读 —— **确认**

`grep -rn "EnforcePolicy" src/ tests/`（**全仓库 6 处，全部列出**）：

```
src/Game/MatchRunner.cs:746:  // 它的开关是静态属性 (EnforcePolicy / LogViolations), 由需要时直接设。   ← 注释
src/Game/MatchRunner.cs:747:  // 单机原型下保持默认: 不强制 (EnforcePolicy=false), 但记录 (LogViolations=true)。← 注释
src/Net/AntiCheatHooks.cs:20: //   EnforcePolicy = false (默认) 时只统计 + GD.Print + 触发事件, 不改变游戏状态;  ← 注释
src/Net/AntiCheatHooks.cs:21: //   EnforcePolicy = true 时调用方**应当**按返回的 verdict 执行 (拒绝该发子弹/踢出)。 ← 注释
src/Net/AntiCheatHooks.cs:22: //   真服务器把 EnforcePolicy 打开即可。                                ← 注释
src/Net/AntiCheatHooks.cs:322: public static bool EnforcePolicy { get; set; } = false;   ← 声明本身
```

**5 处注释 + 1 处声明，零处读取。** 报告说 5 处（漏了 `MatchRunner.cs:746-747` 那两条），结论不变。确认。

`Report`（`:665-697`）全文我逐行读过，**没有任何一处引用 `EnforcePolicy`**。确认。

### 子论断 2：模块外部零调用 —— **确认（四条绕过通道逐一排除）**

按任务要求，"零调用"最容易误判。我把四条可能的绕过通道全查了，**搜索方式写在这里**：

**通道 A —— 直接调用**：
```
grep -rn "ValidateShot\|ValidateMovement\|ValidateDamage\|ShouldKick\|CollectKickCandidates" src/ tests/
```
命中 **15 处，全部在 `src/Net/AntiCheatHooks.cs` 内部**（定义 `:374/:521/:527/:586/:593/:641/:705`、内部互相引用 `:737`、文档注释 `:284/:524/:590/:653/:663/:675/:710`）。外部零命中。

**通道 B —— 事件订阅**：
```
grep -rn "OnViolation" src/ tests/
```
命中 4 处，全在 `AntiCheatHooks.cs` 内：声明 `:336`、`Report` 里的触发 `:695`、注释 `:648/:654/:657`。**没有任何一处 `OnViolation +=`**。事件声明了但零订阅者。确认。

**通道 C —— 反射**：
```
grep -rn "BindingFlags\|InvokeMember\|GetMethod(\|Activator.CreateInstance\|Type.GetType(" src/
```
命中 4 处：`BotPerception.cs:613`（找 `BlocksSight`）、`ThrowableProjectile.cs:265`（找 `Spawn`）、`PauseMenu.cs:416`（找 `ShowPanel`）、`DestructibleProp.cs:187/223`（`DamageRequest`）。**没有一处涉及 AntiCheatHooks**。确认。

**通道 D —— 测试场景 / .gd 脚本 / .tscn**：
```
grep -rln "AntiCheat" . --include=*.cs --include=*.gd --include=*.tscn --include=*.csproj
```
命中 4 个文件：`src/Game/MatchRunner.cs`、`src/Net/AntiCheatHooks.cs`、`src/Net/LagCompensation.cs`、`src/Net/NetContracts.cs` —— **后两个和 MatchRunner 那三处全是注释**（`MatchRunner.cs:728`"总是建…AntiCheatHooks"、`:745`"静态工具类"；`LagCompensation.cs:270`、`NetContracts.cs:44`）。
`grep -rn "AntiCheat\|Validate\|ShouldKick" tests/` → **零命中**。`tests/NetContractsSmoke/Program.cs` 只测 `NetPacket`，完全不碰反作弊。`tests/SmokeTest/*.gd` 零命中。确认。

**`Report` 的外部调用方**：`grep -rn "AntiCheatHooks.Report\|\.Report(" src/ tests/` → **零命中**。确认。

### 子论断 3：Info 级"进可疑分但不出现在日志里"—— **说反了**

报告 A4 第 3 点写：":689 的门槛 `>= Suspicious` 会静默吞掉所有 Info 级违规……声称 500m 命中的可疑申报会**进可疑分但不出现在日志里**"。

**前半句对，后半句错。** 实际机制是：

`src/Net/AntiCheatHooks.cs:665-667`：

```csharp
public static ValidationVerdict Report(int unitId, ValidationVerdict verdict)
{
    if (verdict.Valid) return verdict;      // :667  ← 早退，下面的代码一行都不执行
```

`src/Net/AntiCheatHooks.cs:85`：

```csharp
public bool Valid => Severity <= ViolationSeverity.Info;    // Info = 1 ⇒ Info 级判定为 "Valid"
```

所以一个 `Severity = Info` 的 verdict 在 `:667` **当场返回**，`s.Total += ...`（`:669`）、`OnViolation?.Invoke`（`:695`）、日志（`:689`）**全部不执行**。

`:689` 那个 `>= ViolationSeverity.Suspicious` 的门槛对 Info 级**永远不可达** —— Info 根本走不到第 689 行。

而 `grep -n "ViolationSeverity.Info" src/Net/AntiCheatHooks.cs` 只有 2 处命中：`:85`（`Valid` 定义）和 **`:503`**（唯一的 Info 级 `Fail`）：

```csharp
if (req.ClaimedDistance > 300f)
{
    return Report(req.AttackerId, ValidationVerdict.Fail(
        ViolationSeverity.Info, ViolationReason.RangeExceeded,
        $"声称命中距离 {req.ClaimedDistance:F1}m 超出常规交战距离 (仅记录)",
        authoritative: false, suspicion: 0.2f));      // :505
}
```

**所以真实缺陷比报告说的更彻底**：`RangeExceeded` 那 0.2 分的 `suspicion` **既不进可疑分，也不进日志，也不触发事件** —— 它是**完全死的一次调用**。而它自己的 message 文本写着"(仅记录)"，`ViolationReason.RangeExceeded` 的枚举注释（`:71`）写"命中距离超出武器有效射程"，`:37-38` 的 `Info` 定义写"信息级: 仅记录, 不做任何处理"—— **三处都承诺"记录"，代码一行都没记**。

这是 A 类"注释承诺了代码里没有的东西"的教科书形态，但**当前不可达**（子论断 2 已证零调用方）。

### 关于"零调用"是否算 bug 的定性

需要给主智能体一个判断：`AntiCheatHooks` 是一个**明示为未来服务器准备的静态钩子库**。文件头 `:20-22` 写得很清楚："`EnforcePolicy = true` 时调用方**应当**按返回的 verdict 执行……真服务器把 `EnforcePolicy` 打开即可"。所以"模块没接线"是**设计状态**，不是"功能坏掉"。

真正**说错了**的是 `MatchRunner.cs:747` 那句：

```csharp
// 单机原型下保持默认: 不强制 (EnforcePolicy=false), 但记录 (LogViolations=true)。
```

"但记录"这三个字会让读者以为**至少在记**。实际上因为零调用，**一条记录都不会有**。这一句才是 A4 里唯一名副其实的"注释与事实不符"。

**A4 置信度：确认（子论断 1、2，含四条绕过通道排除）；子论断 3 需按本报告修正（Info 级连分都不进，不是"进分不日志"）；整条的玩家可见后果当前不可达。**

---

## 汇总

| 条目 | 原报告 | 核查后 | 玩家可见？ |
|---|---|---|---|
| A2 | 确认：尸体叉永不淡出 | **不成立**。`DiedAt` 优先且 `Dead ⟹ DiedAt >= 0`（4 个写入点穷举验证）；报告漏了 (c) 那一层。附带发现：`:699` 的 `LastUpdateReal` 是写-only 字段（唯一读者走不到）；`:673` 注释的"保证 Intel 条目存在"确实不存在但无害 | **否** |
| A3 | 确认：零日志，属性无人读 | **成立**，且更严重：引擎内唯一实走的 `TryParseInPlace`（`:304-317`）**连 `LastParseRejectReason` 都不设**，注释承诺的"返回码"机制在这条路上没实现。另：文件头 `:36-37` 与实现处 `:282-287` 两段注释互相矛盾 | **当前不可达**（单进程回环，版本恒等） |
| A4 | 确认：死开关 + 零调用 + Info 级静默 | 子论断 1、2 **确认**（反射/事件/测试/.gd 四条绕过通道逐一排除）；子论断 3 **说反了** —— Info 级在 `:667` 早退，**可疑分也不加**，`RangeExceeded` 的 0.2 分是完全死的 | **当前不可达**（模块零调用方） |

### 如果主智能体要动手，优先级应当这样排

1. **A3 是唯一一条值得现在就修的**（一行日志 + `TryParseInPlace` 补一行赋值 + 改准 `:36-37` 的措辞）。A2 / A4 的可见后果都不可达，改动风险大于收益。
2. **A2 千万不要按报告的建议改**。报告建议"新增 `LastRealUpdate` 语义分离""让 `LastUpdateReal` 不要兼任尸体时间戳"—— 这是在给一个**不存在的 bug** 做重构。真按它改，反而可能把现在正确的淡出逻辑改坏。
3. **A4 只需改 `MatchRunner.cs:747` 那一句注释**（"但记录"→"（当前无调用方，不会有任何记录）"），以及把 `Info` 级"仅记录"的三处措辞与 `:667` 的早退对齐。
4. **报告 B3 / C4 / D4 依赖的"零调用"前提，被我 A4 的 grep 独立验证过一遍，是可信的** —— 那几条不是被 A4 这一条的误判牵连出来的。

### 我没查的（避免误以为我背书）

- 报告 B1 / B2 / C1 / C2 / C3 / C4 / D1-D4 **一条都没核查**，只核查了 A2 / A3 / A4。
- A2 的结论依赖"`State.Units` 里的 `UnitIntel` 与 `UnitBody.Intel` 是同一对象"。这一点我在 `MatchRunner.cs:1451-1494`（`CreateUnit`）和 `MatchMode.cs:186-191`（`RegisterUnit`）两处都核对了赋值链，但**没有跑运行时探针**。若存在第三条我没找到的单位装配路径，`Intel` 与 `State.Units[id]` 可能不是同一对象 —— 那样 `UnitBody.Kill` 写的 `DiedAt` 就落不到 `TickOffline` 遍历的那个 intel 上，A2 会**部分复活**。这是本次核查唯一的残留不确定性，我把它写在这里而不是标成"确认"。
- 字节布局正确性、`LocalLoopbackTransport` 的完整投递语义、`NetContracts.cs` 除版本检查以外的所有路径 —— 均不在本次范围。