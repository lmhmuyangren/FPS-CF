# 核查报告：`audit_net_fallback.md` 的 C1 与 C2

核查日期：2026-12-18
核查性质：**只读**。未修改任何源文件，未 build，未跑 Godot，未 commit/push。
唯一新建文件：本文档。

---

## 0. 先纠正一条指令级偏差

任务书说"要核查的两条（在 `src/Net/SnapshotMerger.cs`）"。
**不在。** C1 与 C2 都在 **`src/Net/NetContracts.cs`**：

- C1 = `NetProtocol.ReadString`（`NetContracts.cs:191-199`）
- C2 = `SnapshotMessage.Unpack` 的单位数截断（`NetContracts.cs:510-512`、`:531`）

`SnapshotMerger.cs` 里只有 C2 的**下游消费者**（`ApplySnapshot:208`、`PruneMissing:765`）。
报告本身写的文件是对的，是转述时串了。

## 0.1 一句话结论

| 条目 | 报告说的 | 核查结论 |
|---|---|---|
| **C2** | 截断后 `return true` → 敌人从地图上凭空消失 | **代码形态确认（3/4 问全中），但"玩家看到敌人凭空消失"这条后果不可达** —— 整条快照管线在 `src/` 里零消费者。另外报告**漏了真正的断点**：`UnitSnapshotBytes = 18` 与实写 19 字节/单位不符 |
| **C1** | `ReadString` 截包返回空串 → HUD 显示"C4 已放置 · （空）" | **前半确认，后半不可达** —— 文案模板字面上拼得出空串，但 `SetBombStatus` **零调用方**，HUD 的 `_bomb` 永远是默认值，那段 `DrawBombStatus` 的 `Planted` 分支**一次都不会进** |

两条都**不能按报告原样去修**。理由见下。

---

## 1. C2 核查

### (a) 截断逻辑真的存在吗？—— 确认

`src/Net/NetContracts.cs:510-512`

```csharp
// 防御: 声明的单位数超出实际可读长度时按可读长度截断, 而不是整包丢弃。
int maxByBytes = (length - NetProtocol.SnapshotHeaderBytes) / NetProtocol.UnitSnapshotBytes;
if (count > maxByBytes) count = (ushort)maxByBytes;
```

存在，行号与报告一致。

### (b) 截断之后真的返回 true 吗？—— 确认

`src/Net/NetContracts.cs:514-537`

```csharp
for (int i = 0; i < count; i++)
{
    Units.Add(new UnitSnapshot { Id = r.ReadInt32(), /* ... 11 字段 ... */ });
}
return true;                      // :531  ← 截断分支没有任何标记, 走的就是这个 return
```

确认。`maxByBytes` 分支之后**没有任何 `out` / 属性 / 返回值**记录"我截过"，
`:531` 是无条件 `return true`。

补充：报告说 `:533-537` 的 `catch (EndOfStreamException)` 分支是对的 —— 也确认：

```csharp
catch (EndOfStreamException)
{
    Units.Clear();
    return false;
}
```

即：**真的读崩了 → 干净返回 false；声明数与实际数不符 → 静默截断返回 true。** 这个不对称是真的。

### (c) 调用方拿到 true 之后会做什么？—— 报告说的对，但那个调用方不存在

`src/Net/SnapshotMerger.cs:227-235`

```csharp
LastMergedUnitCount = 0;
for (int i = 0; i < snap.Units.Count; i++)
{
    ref readonly UnitSnapshot us = ref NetContractsHelper.Get(snap, i);
    MergeUnit(us, snap.Tick, snap.ServerTime, state);
    LastMergedUnitCount++;
}

return true;
```

确认报告读对了：只遍历 `snap.Units.Count`，没有任何一处对比"声明数"。

**但 `ApplySnapshot` 的调用方是零。** 穷举：

```
grep -rn "ApplySnapshot" src tests --include=*.cs
→ src/Net/SnapshotMerger.cs:208            (定义)
→ src/Net/SnapshotMerger.cs:687, :710      (注释)
```

`src/` 内**零调用**。上游同样是断的：

```
grep -rn "SnapshotMessage" src tests --include=*.cs | grep -v NetContracts.cs
→ src/Net/SnapshotMerger.cs:208, :776, :779   (类型引用)
→ tests/NetContractsSmoke/Program.cs:16,41,69 (只有测试)

grep -rn "NetPacketKind.Snapshot" src --include=*.cs
→ src/Net/NetContracts.cs:325                (仅是 KindToName 的字符串映射)
```

**没有任何一处按 `NetPacketKind.Snapshot` 分派到 `Unpack`。**
唯一的上抛口 `NetTransport.OnPacket`（`NetTransport.cs:116`）全项目零订阅者：

```
grep -rn "OnPacket" src --include=*.cs
→ NetTransport.cs:116   (event 定义)
→ NetTransport.cs:201   (RaisePacket 内读取)
→ LocalLoopbackTransport.cs:311  RaisePacket(...);   ← 唯一的 Raise 点
→ LocalLoopbackTransport.cs:350  (注释)
```

`LocalLoopbackTransport.Deliver`（`:300-312`）拿到包后只对 `Ping` 做特殊处理，其余一律 `RaisePacket` 上抛 —— 而上面没人接。

### (d) 玩家实际会看到什么？—— **不可达，报告高估了**

报告写"玩家看到：地图上少了 6 个人……敌人凭空消失"。

**这条路径构造不出可达场景。** 单机/回环模式下：

- `MatchRunner.cs:738-739` 只 `new SnapshotMerger` 并 `AddChild`；
- `MatchRunner.cs:1794` 只调 `_merger?.TickOffline(state)`；
- 雷达/大地图读的是 `state.Units`（`src/MapUI/MapDrawLayers.cs:142`），
  而 `state.Units` 由单机本地感知写入，**与快照管线完全无关**。

所以：**即使 C2 的截断逻辑 100% 触发，玩家也看不到任何变化** —— 因为整条
`Unpack → ApplySnapshot → RuntimeState → 雷达` 的链子根本没接上。
"敌人凭空消失"是**接线完成之后**才会有的症状，不是现在的症状。

报告的 C3 其实已经承认了这一点（"整个快照管线目前没有任何消费者"），
**但 C2 仍然把"敌人凭空消失"写成了当前后果，并在 §F 把它排到修复顺序第 2 位** ——
这是自相矛盾的。§F 第 2 位应该是 C3（接线），C2 排在它之后才有意义。

### 报告漏掉的那半截（这才是 C2 真正的 bug）

按 §AN6 的教训（"报告说确认的，也要自己走一遍调用链"），
我核对字节布局时发现了报告**没有**的东西：

`src/Net/NetContracts.cs:68`

```csharp
/// <summary>单个单位在快照里的定长字节数 (供容量估算与截包防御用)。</summary>
public const int UnitSnapshotBytes = 18;
```

而 `Pack` 实际每个单位写（`:473-483`）：

| 字段 | 类型 | 字节 |
|---|---|---|
| `Id` | `int` | 4 |
| `X` `Y` `Z` | `short` ×3 | 6 |
| `Yaw01` `Pitch01` | `ushort` ×2 | 4 |
| `State` `Health01` `Armor01` `Flags` `TeamByte` | `byte` ×5 | 5 |
| **合计** | | **19** |

```
4 + 2 + 2 + 2 + 2 + 2 + 1 + 1 + 1 + 1 + 1 = 19
```

**常量写的是 18，实写是 19。** 同样的错误还出现在两处文档注释里：
`:379`（`"18 字节定长记录"`）、`:445`（`"18 字节/单位"`）。

后果不是"截断"，而是**反了** —— `maxByBytes` 因为除数偏小而**偏大**：

```
真实缓冲 10+18N 字节 (Pack 按 Units.Count 分配的容量, :462 用的也是这个常量)
maxByBytes = (length-10)/18 = N     ← 恰好等于真实单位数
```

有意思的是：**当 `length` 正好等于 `Pack` 的输出长度时，18 这个错值反而算对了**
（因为 `Pack` 自己也用 `18` 分配容量 → 写超了 `MemoryStream` 自动扩容 →
真实长度其实是 `10+19N`）。让我把这点算清楚：

- `Pack` 写 `10 + 19N` 个真实字节 → 数组长度 = `10+19N`
- `maxByBytes = (10+19N - 10) / 18 = N` 当 `19N/18` 取整 ≥ N，即恒成立
- 于是 `count` **不会被截断**，19N 字节全部读得出来 → 正常路径侥幸正确

**真正会出问题的地方**：`maxByBytes` 高估了一个"半单位"的余量。
构造 `length = 10 + 18N + 1`（多 1 个字节）时，`maxByBytes = N`，
循环读 N 个单位共 19N 字节 —— 但缓冲里只有 `18N+1` 字节，
第 N 个单位读到一半 → `EndOfStreamException` → 走 `:533` 的 `return false`。
这条路是**安全的**（会抛、会清、会返回 false）。

所以诚实的结论是：

> **`UnitSnapshotBytes = 18` 与实写 19 字节/单位不符 —— 这是一个确认的常量错误，
> 但我在只读核查里没能构造出它导致实际数据损坏的可达场景**
> （`Pack` 自己用同一个错常量分配容量，错误自我抵消）。
> 标 **可疑**，不标确认。它会在两种情况下变成真 bug：
> ① 有人把 `UnitSnapshotBytes` 改对成 19（那 `Pack` 的容量估算才对）；
> ② 真联机下对端按 19 字节发、本端按 18 字节算容量。

**这是比 C2 原文更值得记的一条**：C2 说的"截断后 return true"在真实 `Pack` 输出上
**根本不会触发**（因为 `maxByBytes` 恰好够），报告构造的"服务器声明 10 个单位，
包只带得下 4 个"场景需要一个**人为构造的 `length`**，而现实里 `length` 来自
`NetPacket` 的包长，与 `Pack` 的输出是一致的。

---

## 2. C1 核查

### (a) `ReadString` 截包返回空串 —— 确认

`src/Net/NetContracts.cs:191-199`

```csharp
/// <summary>读取长度前缀字符串。包被截断时返回空串而不是抛异常。</summary>
public static string ReadString(BinaryReader r)
{
    ushort len = r.ReadUInt16();
    if (len == 0) return "";
    byte[] bytes = r.ReadBytes(len);
    if (bytes.Length != len) return "";     // 截包: 返回空串
    return Encoding.UTF8.GetString(bytes);
}
```

确认，行号与报告一致。

报告的第 2 点（"读指针已停在末尾 → 后续字段全废"）也确认：
`BinaryReader.ReadBytes` 读不满时返回短数组并把流推到 EOF，
后续 `Read*` 全部抛 `EndOfStreamException`。
对 `EventMessage.Unpack` 而言这意味着**整个包 `return false`**
（`:910-913` 的 catch），而不是"字段变空"—— 也就是说
**对 Event 来说 `ReadString` 的"返回空串"实际上几乎不产生空串**，
它几乎总是紧接着 EOF 把整包判死。报告说"后面所有字段一起变成空/0"，
**这一点不准确**：对 `EventMessage` 是整包 `false`，不是字段变空。

### (b) 截断之后真的返回 true 吗 —— 需要分开说

`EventMessage.Unpack`（`:795-914`）**有** `catch (EndOfStreamException) { return false; }`。
所以 `SiteId` 读到空串之后，同一分支里的 `r.ReadSingle()`（`:851`）会立刻抛 →
整个 Unpack `return false`。**"return true" 这条对 SiteId 不成立。**

报告在 C1 里唯一说"`return true` 仍然返回"的是**握手**（`:1042-1058`）——
那里我要更正报告：报告说握手"`没有 catch (EndOfStreamException)`，会抛未捕获异常"。

```csharp
// NetContracts.cs:1056
catch (EndOfStreamException) { return false; }     // ← 有 catch
```

**握手是有 catch 的**（`:1056`）。报告说"握手截包的表现是一个未捕获异常"——
**这条是错的**。实际表现是干净返回 `false`。
报告基于这个错误前提推出的"`HandshakeMinBytes` 名不副实"也随之失效
（门槛小了只会导致 `Unpack` 早返回 false，不会炸）。

### (c) 调用方拿到空 SiteId 会做什么 —— 确认这一段

`src/Net/SnapshotMerger.cs:546-556`

```csharp
case GameEventKind.Plant:
    state.Bomb.Present = true;
    state.Bomb.Planted = true;
    ...
    state.Bomb.SiteId = ev.SiteId;        // :553  ← 空串会被原样写进 RuntimeState
```

确认：`ApplyEvent` 会把空 `SiteId` 写进 `state.Bomb.SiteId`，无任何校验、无日志。

但 `ApplyEvent` **同样是零调用方**：

```
grep -rn "ApplyEvent" src tests --include=*.cs
→ src/Net/SnapshotMerger.cs:540   (定义)
→ src/Net/SnapshotMerger.cs:687   (注释)
```

### (d) HUD 真的拼得出"C4 已放置 · （空）"吗 —— **确认拼得出，但进不去**

任务书特别要求查这一问。分两层答。

**第一层：文案模板确实拼得出空串。** `src/UI/HudRoot.cs:743-748`

```csharp
else if (b.Planted)
{
    line = b.TimeToExplode > 0f
        ? $"C4 已放置 · {b.SiteId} · 引信 {HudTokens.FormatShortClock(b.TimeToExplode)}"
        : $"C4 已放置 · {b.SiteId}";
```

`SiteId` 为空时，字面输出就是 `"C4 已放置 · "`（尾随一个间隔号）。
**报告写的"C4 已放置 · （空）"里的"（空）"是报告自己加的注解，不是代码里的字面量** ——
报告用括号标了它，这点没误导，但直接搜字符串搜不到。HUD 侧对 `SiteId` **没有任何空值兜底**
（对比 `CarrierLabel()` 在 `:883-891` 是有兜底的），所以第一层成立。

**第二层：这段代码一次都不会执行。** 报告漏了真正的断点。

HUD 的 C4 数据**只**通过 `SetBombStatus` 注入：

```
grep -rn "SetBombStatus" . --include=*.cs --include=*.tscn --include=*.gd
→ ./src/UI/HudRoot.cs:371      ← 只有定义, 零调用方
```

`_bomb` 字段的全部出现点（`grep -n "_bomb" src/UI/HudRoot.cs`）：

```
124:   private BombStatusView _bomb;      声明, 默认值 (Present=Planted=Defused=Exploded=false, SiteId=null→"")
373:   _bomb = status;                    在 SetBombStatus 内 ← 该方法零调用
727:   var b = _bomb;                     读取
```

`HudRoot` **不读 `RuntimeState.Bomb`**（`grep -n "state\.Bomb\|RuntimeState" src/UI/HudRoot.cs`
→ 只有 `:2` 的 using 和 `:888` 的一句注释）。

于是 `DrawBombStatus` 的门闩：

```csharp
// HudRoot.cs:727-730
var b = _bomb;
bool showBanner = b.Present || b.Planted || b.Defused || b.Exploded;
bool showProgress = b.Progress01 > 0.001f && b.Progress01 < 0.999f;
if (!showBanner && !showProgress) return;      // ← 恒 return
```

`_bomb` 永远是 `default(BombStatusView)` → 四个 bool 全 false、`Progress01 = 0` →
**`DrawBombStatus` 在 `:730` 无条件提前返回**。
`Planted` 分支（`:743`）**不可达**。

旁证：`MatchRunner` 给 HUD 喂了一堆 `Set*`（`:1822-1851`：
`SetScore`/`SetTimer`/`SetPhaseText`/`SetHealth`/`SetArmor`/`SetAmmo`/…），
**唯独没有 `SetBombStatus`**。HUD 的 C4 徽标整块是**未接线状态**。

**所以 C1 的"玩家看到 HUD 显示 C4 已放置 · （空）"不可达。**
真实症状（如果非要现在描述）：单机爆破模式下放了 C4，
**HUD 中央什么都不显示** —— 比"显示一个空包点"更严重，而且报告完全没提到。

单机实际的 C4 提示走的是**另一条路**（不经过 HUD 的 `BombStatusView`）：
`src/Modes/Demolition.cs:1105` 的 `PublishFeed($"C4 已在包点 {_targetSiteId} 放置 · 引信 {FuseTime:0} 秒")`
和 `:1106` 的 `GD.Print`。这条是**单机击杀播报**，包点是从 `_targetSiteId` 直接取的，
与网络层 `SiteId` 无关 —— 所以单机下包点信息是**正常显示**的。

---

## 3. 修正后的结论表

| 条目 | 报告的置信度 | 核查后的置信度 | 差别 |
|---|---|---|---|
| C2 (a) 截断逻辑存在 | 确认 | **确认** | 一致 |
| C2 (b) 截断后 return true | 确认 | **确认** | 一致 |
| C2 (c) 调用方不对比声明数 | 确认 | **确认**（但调用方零个） | 报告未强调 |
| C2 (d) 敌人凭空消失 | 确认 | **不可达** | **降级**。快照管线 `src/` 内零消费者 |
| C2 新发现 | — | **可疑**：`UnitSnapshotBytes=18` vs 实写 19 | 报告漏了 |
| C2 场景可构造性 | 隐含"可构造" | **可疑**：真实 `Pack` 输出上 `maxByBytes` 恰好够用，不触发截断 | 报告高估 |
| C1 (a) ReadString 返回空串 | 确认 | **确认** | 一致 |
| C1 (a2) "后续字段全变空/0" | 确认 | **不准确**：对 `EventMessage` 是整包 `false`，不是字段变空 | 报告错误 |
| C1 握手"未捕获异常" | 确认 | **错误**：`:1056` 有 `catch` → 干净返回 false | 报告错误 |
| C1 `HandshakeMinBytes` 名不副实 | 确认 | **不成立**（依赖上一条错误前提） | 报告错误 |
| C1 (c) 空 SiteId 写进 RuntimeState | 确认 | **确认**（但 `ApplyEvent` 零调用方） | 报告未强调 |
| C1 (d) HUD 显示空包点 | 确认 | **不可达**：`SetBombStatus` 零调用方，`DrawBombStatus` 恒提前返回 | **降级** |

## 4. 对修复顺序的影响（只建议，不动手）

报告 §F 把 C2 排第 2、C1 排第 6。核查后我的意见：

1. **两条都不该按当前优先级修。** 它们的前提都是"快照/事件管线已接线"，而这条线是断的。
   真正的第一名是报告自己的 **C3**（把 `OnPacket → Unpack → ApplySnapshot` 接上），
   以及我这次新查到的 **`HudRoot.SetBombStatus` 未接线**。
2. **新发现的一条独立于以上所有**：`UnitSnapshotBytes = 18` 与实写 19 字节/单位不符
   （`NetContracts.cs:68`，另见 `:379`、`:445` 两处同样的错误注释）。
   目前自我抵消所以未致害，但它和 `InputMessageBytes`（`:74`，我核对是**对的**，21 字节）
   不一样 —— 那个是对的，这个是错的，值得单独记一笔。
3. 报告 C1 里关于握手的两小段（未捕获异常、`HandshakeMinBytes` 名不副实）
   **是错的**，不要照着改。

## 5. 我没查的

- `NetContracts.cs` 除 `Snapshot`/`Event`/`Handshake`/`ReadString`/`Input` 之外的消息类型（`Ping`/`Pong`/`ConsoleCommand`）的字节布局。
- `AntiCheatHooks.cs` 的任何条目（不在本次核查范围）。
- `SnapshotMerger.cs` 的 `FrameDelta`/`_lastDelta`（按指令跳过，主智能体已改）。
- 没有跑任何测试、没有 build。所有结论来自静态读码 + grep 穷举。
- `UnitSnapshotBytes=18` 那条我**没能构造出可达的致害场景**，按要求标"可疑"而非"确认"。

## 6. 核查用过的命令（可复现）

```
grep -rn "ApplySnapshot" src tests --include=*.cs
grep -rn "ApplyEvent" src tests --include=*.cs
grep -rn "PruneMissing" src tests tools --include=*.cs
grep -rn "LastMergedUnitCount" src tests --include=*.cs
grep -rn "SnapshotMessage" src tests tools --include=*.cs
grep -rn "NetPacketKind.Snapshot" src tests --include=*.cs
grep -rn "OnPacket" src --include=*.cs
grep -rn "RaisePacket" src --include=*.cs
grep -rn "NetPacket.TryParse" src tests --include=*.cs
grep -rn "ReadString" src --include=*.cs
grep -rn "SetBombStatus" . --include=*.cs --include=*.tscn --include=*.gd
grep -n "_bomb" src/UI/HudRoot.cs
grep -n "UnitSnapshotBytes\|SnapshotHeaderBytes" src/Net/NetContracts.cs tests/
grep -rn "_merger" src --include=*.cs
```

字节数用 `Pack()`（`NetContracts.cs:473-483`）逐字段累加得出 19，与常量 18 比对。