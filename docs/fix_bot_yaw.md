# 修复报告：雷达上机器人的朝向箭头是死的（2026-12-18）

> 缺陷来源：`docs/ISSUES_LOG.md` §BG 遗留项。
> 本轮**先自己核对了四条事实**，再改，再用运行时探针量前后数字。

---

## 0. 结论摘要

**缺陷成立，已修，探针实测确认。**

- 改动文件：**只有 `src/Combat/UnitBody.cs`**（+28 行，含注释）。
- 修前机器人 `Intel.Yaw` 存活期 **1083 帧内变化 0.00000 rad**（写死），
  同一批帧里 `MoveYawRad` 变了 **745 次** —— 箭头确实是死的。
- 修后每个机器人存活期变化 **209~840 次**，单帧最大 **0.31476 rad**（跟得上转身）。
- **本地玩家不受影响**：修前修后本地玩家存活期 `Intel.Yaw` 变化都是 **0.00000**，
  且我加的那行有 `if (!IsLocalController)` 闸门，压根不进。

### 四条事实的核对结果（全部成立）

| 事实 | 核对位置 | 结论 |
|---|---|---|
| `BotBrain` 把朝向传给 `ReportMotion` | `src/AI/BotBrain.cs:1331` `body.ReportMotion(speed01, _yaw, false, inCombat)` | ✅ 成立 |
| `ReportMotion` 只写 `MoveYawRad` | `src/Combat/UnitBody.cs` 修前 381-388 行，四个赋值里没有任何 intel 朝向 | ✅ 成立 |
| `UnitBody.SyncIntel` 不写 `Intel.Yaw` | 修前 390-405 行，写 PosX/Y/Z、Health01、Armor01、Team、State —— **没有 Yaw** | ✅ 成立 |
| `MapDrawLayers` 画箭头读 `Intel.Yaw` | `src/MapUI/MapDrawLayers.cs:204` `MapTheme.DrawUnitArrow(..., u.Yaw, ...)` | ✅ 成立 |

对照参考也核了：`src/Player/PlayerController.cs:1121` 的
`SyncIntel(UnitBody body)` 里确实有 `intel.Yaw = Mathf.DegToRad(cam.YawDeg)` ——
**两个同名 `SyncIntel` 确实各写一半**，任务书这条提示是对的。

---

## 1. 改了什么（文件 + 行号）

### `src/Combat/UnitBody.cs`

**（a）新增属性 `BodyYawRad`**（现 178 行，`MoveYawRad` 下面）

```csharp
public float BodyYawRad { get; private set; }
```

**（b）`ReportMotion` 里一并写它**（现 396 行）

```csharp
MoveYawRad = yawRad;
BodyYawRad = yawRad;      // ← 新增这一行
```

**（c）`SyncIntel` 里转写进 intel，带闸门**（现 429-430 行）

```csharp
if (!IsLocalController)
    i.Yaw = BodyYawRad;
```

### 为什么这样分工，而不是"直接让 SyncIntel 写 Yaw"

任务书让我自己判断方向。我选"新增 `BodyYawRad` 中转字段"而不是"直接读 `GlobalRotation.Y`"，
理由是**本地玩家的朝向来源是相机，机器人的是身体，两者必须分清**：

- `SyncIntel` 是 `UnitBody` 的方法，**本地玩家的单位也会走它**（`ReportMotion` 每帧调）。
- 如果无条件写 `i.Yaw = <身体朝向>`，就会和 `PlayerController` 每帧写的**相机朝向**抢同一个字段。
  两者在玩家甩枪时**差一帧且不相等** —— 谁后跑谁赢，结果是"身体朝向覆盖镜头朝向"，
  雷达的视角锥（`MapDrawLayers:328/330` 读 `local.Yaw`）会和准星方向脱节。
  这正是 §BG 复核报告点名"差点踩中"的那个坑。
- 所以用 `IsLocalController` 把两条路分开：
  - 本地玩家 → 归 `PlayerController.SyncIntel` 写（相机权威），我这里**跳过**；
  - 机器人 → 没有 `PlayerController`，归我这里写（身体权威）。

**闸门判据为什么可靠**：`IsLocalController` 与 `Intel.IsLocal` **同源** ——
`src/Modes/MatchMode.cs:190` 就是 `intel.IsLocal = u.IsLocalController;`，
`src/Game/MatchRunner.cs:1573` 建 intel 时也是同一个 `isLocal` 变量。
所以两者不可能不一致，不存在"闸门放过了机器人"的缝隙。

### 没有碰的文件

`PlayerController.cs` / `MatchRunner.cs` / `HudRoot.cs` / `MatchMode.cs` / `BotBrain.cs`
**一行都没改**。修法不需要碰它们 —— 本地玩家那条正确路径原样保留。

---

## 2. 探针实测数字（修前 / 修后）

探针：`src/ProbeY/YawProbe.cs` + `tests/SmokeTest/yprobe.tscn`，**验完已删除**（见 §4）。

判据设计（这是本轮最关键的一步，见 §3）：
- 挂在 **`_PhysicsProcess`**（机器人和玩家的状态都在物理循环里改，同帧读必得旧值）；
- **死亡/观战帧完全不采样**，把"复活重设 Yaw"的跳变彻底排除在判据之外；
- 量的是 **`Intel.Yaw` 的数值变化量**，不是"有没有被调用"。

场景：`yprobe.tscn` 走主菜单 → `match.tscn`，断轨货场，10 个单位（1 本地 + 9 机器人），
观察 18 秒 ≈ 1083 个物理帧。

### 修前（缺陷基线，全新 DLL 实测）

```
[YawProbe] 单位=10 机器人=9 本地=1 物理帧=1083
[YawProbe]   本地   IntelYaw存活期maxΔ=0.00000 变动次数=0   | 同帧 MoveYaw 变动=0
[YawProbe]   机器人 IntelYaw存活期maxΔ=0.00000 变动次数=0   | 同帧 MoveYaw 变动=745
[YawProbe]   机器人 IntelYaw存活期maxΔ=0.00000 变动次数=0   | 同帧 MoveYaw 变动=813
[YawProbe]   机器人 IntelYaw存活期maxΔ=0.00000 变动次数=0   | 同帧 MoveYaw 变动=338
[YawProbe]   机器人 IntelYaw存活期maxΔ=0.00000 变动次数=0   | 同帧 MoveYaw 变动=480
... (9 个机器人全部 0.00000 / 0 次)
```

**读法**：同一批物理帧里，机器人的 `MoveYawRad`（它真实的身体朝向）变了 **745 次**，
而雷达箭头读的 `Intel.Yaw` **一次都没动过**。箭头是死的 —— 缺陷成立。

> 唯一一次变化来自复活：`复活跳变=1 (最大 1.8076)` —— 与 §BG 说的
> "只在复活那一刻变一次，之后整局不动"完全对上。

### 修后

```
[YawProbe] 单位=10 机器人=9 本地=1 物理帧=1084
[YawProbe]   本地   IntelYaw存活期maxΔ=0.00000 变动次数=0   | 同帧 MoveYaw 变动=0
[YawProbe]   机器人 IntelYaw存活期maxΔ=0.12500 变动次数=3   | 同帧 MoveYaw 变动=3
[YawProbe]   机器人 IntelYaw存活期maxΔ=0.16395 变动次数=26  | 同帧 MoveYaw 变动=26
[YawProbe]   机器人 IntelYaw存活期maxΔ=0.31476 变动次数=276 | 同帧 MoveYaw 变动=276
[YawProbe]   机器人 IntelYaw存活期maxΔ=0.23541 变动次数=533 | 同帧 MoveYaw 变动=533
[YawProbe]   机器人 IntelYaw存活期maxΔ=0.24547 变动次数=596 | 同帧 MoveYaw 变动=596
[YawProbe]   机器人 IntelYaw存活期maxΔ=0.18283 变动次数=840 | 同帧 MoveYaw 变动=840
[YawProbe]   机器人 IntelYaw存活期maxΔ=0.18876 变动次数=209 | 同帧 MoveYaw 变动=209
[YawProbe]   机器人 IntelYaw存活期maxΔ=0.22797 变动次数=782 | 同帧 MoveYaw 变动=782
[YawProbe]   机器人 IntelYaw存活期maxΔ=0.21029 变动次数=466 | 同帧 MoveYaw 变动=466
```

**读法**：9 个机器人全部开始跟，`Intel.Yaw` 变动次数与 `MoveYawRad` **逐条相等**
（3=3 / 26=26 / 276=276 / … / 466=466）—— 这就是"箭头跟着转身"的量化证据。

### 怎么确认没影响本地玩家

三条独立证据：

1. **探针数字**：本地玩家修前 `0.00000 / 0 次`，修后 `0.00000 / 0 次`，**完全一致**。
   （headless 下没人按鼠标，相机不动，所以 0 是正确值 —— 不是探针没测到：
   同一时刻机器人的数在动，说明采样管线是活的，见 §3 的诊断行。）
2. **闸门静态核对**：`if (!IsLocalController)` 让本地玩家**根本不执行**那行赋值，
   它的 `Intel.Yaw` 仍由 `PlayerController.cs:1121` 独占写入。
3. **回归测试**：`play.tscn` 17 项操作断言全过，其中
   "受击减速 45.0%"、"ESC 暂停"、"Tab 计分板" 都依赖 `PlayerController` 这条链。

### 回归测试结果（修后全跑）

| 测试 | 结果 |
|---|---|
| `smoke.tscn` | ✅ 冒烟全部通过（本地控制器 1 / 机器人 9 / 武器 9）|
| `map2.tscn` | ✅ 第二张图装配通过 |
| `mode2.tscn` | ✅ 第二模式（爆破）装配通过 |
| `play.tscn` | ✅ 全部通过（17 项操作断言）|
| `tdmwin.tscn` | ✅ 团队竞技完整对局验收通过；弹道起点 9/9 最大偏差 0.0m |

`dotnet build`：**0 个错误**。

---

## 3. 这一轮踩的坑（都记下来，别再来一遍）

### 坑 1：探针第一版把"复活跳变"算成了"箭头是活的"

第一版探针报 `机器人 Intel.Yaw 单步最大变化 = 1.81578 rad, 变化过的机器人数 = 6/9`
—— **看着像缺陷根本不成立**。

真相：那 1.8 rad 是**复活**那一刻 `MatchMode.RespawnUnit` 重设的。
`docs/audit_respawn.md` 刚查出 `BotBrain._respawnTimer` 全仓库从没被赋成延迟值，
机器人**死下一帧就站起来** —— 我的 0.10 秒采样根本采不到"死亡"这个中间态，
于是复活跳变被当成了"存活期连续更新"。

这是 §AX 坑4 的同一种形态：**量错了时刻，报出来的还是真实数字**，
看起来完全像抓到了反例。修法：采样挂在物理帧上，**死亡/观战帧直接跳过不采样**。
改成物理帧判据后，修前基线干净地落到 `0.00000 / 0 次`，缺陷立刻显形。

> **验"某字段会不会连续更新"时，必须先把"一次性重置"排除在判据之外。**
> 否则一次重置就能让"死字段"看起来是活的。

### 坑 2：`Node.Get("Intel")` 拿不到普通 C# 类

`UnitIntel` 是普通 C# 类，装不进 `Variant`。探针第一版用 `n.Get("Intel")`，
10 个单位全被跳过，报 `机器人=10 本地=0`（把 UnitBody 之外的节点也算进去了），
且所有字段读成 0 —— **和"缺陷成立"的输出长得一模一样**。

这正是 §8.33 说的"自检手段本身也要自检"：
如果我不去查"为什么本地玩家也是 0"（而 `PlayerController` 明明每帧在写），
就会拿着一个假通过 / 假失败去改代码。

修法：全程走反射（`GetProperty("Intel")` + `FieldInfo.GetValue`），
并加一行诊断打出 `条目=10, Intel类型=UnitIntel, 身体类型=UnitBody`，
确认探针**真的接上了**再信它的数字。

> 任务书说"不要碰 GodotSharp 的包装类型"这条帮了大忙 ——
> 我连读 `GlobalRotation.Y` 都改成反射 `PropertyInfo("Y")`，全程零包装类型。

### 坑 3：另一个智能体的半成品文件把整个仓库的构建堵死了

跑到一半 `dotnet build` 突然报
`src/ProbeRP/RPProbe.cs(43,34): error CS0103: 当前上下文中不存在名称"UnitState"`
（它缺 `using IronFlow.Core;`）。

**危险点**：Godot 加载的是**上一次成功构建的 DLL**。
构建失败时它照跑旧 DLL 不误，于是那一轮我拿到的
"机器人 Yaw 在动"是**陈旧二进制**的结果 —— 差点据此判"缺陷不成立"。

处理：确认没有 Godot/dotnet 进程在跑（该文件已 3.5 分钟无改动），
把它 `mv` 到 `/tmp` 隔离 → 构建通过 → 跑完探针 → **原样 `cp` 回去**。
没有编辑它一个字符。

> **构建失败后跑出来的 Godot 结果，默认当作无效。**
> 它不会报错，只会静默用旧 DLL。跑之前先看一眼 build 是不是 `已成功生成`。

---

## 4. 临时文件清理确认

已删除（`ls` 确认不存在）：
- `src/ProbeY/YawProbe.cs`
- `tests/SmokeTest/yprobe.gd`
- `tests/SmokeTest/yprobe.tscn`

`src/ProbeRP/RPProbe.cs` 已原样恢复（另一个智能体的文件，我没改它）。

**仓库里留下的改动只有一个文件**：`src/Combat/UnitBody.cs`（`git status --short` 确认）。
大括号配平 `52 / 52`，行数 440（< 2000 上限）。

### ⚠ 需要主智能体裁决：探针文件被别人的提交扫进去了

我这轮**中途**创建的探针文件，被另一个智能体的提交
`53e90b9`（"对局结束加结算横幅"，17:49:49）**一起提交进了 HEAD** ——
不是我提交的，也不是我有意的：

```
$ git show --stat HEAD
 src/ProbeY/YawProbe.cs      | 155 +++...
 tests/SmokeTest/yprobe.gd   |  34 +++
 tests/SmokeTest/yprobe.tscn |   6 +++
```

我按任务书要求把它们**删了**（工作区已确认不存在），所以现在
`git status` 显示三条 `D`（已删除）。**磁盘上是对的，HEAD 里留着垃圾。**

**要做的**：提交时确认这三条删除**一起进去**，别被下一次
`git add .` 之外的操作 resurrect。若想彻底干净，可以
`git rm --cached src/ProbeY/YawProbe.cs tests/SmokeTest/yprobe.gd tests/SmokeTest/yprobe.tscn`
或下次提交直接带上这三条删除。

> 又一轮 §7 的形态：**多个智能体共享同一工作区时，"我提交我的"这个前提不成立。**
> 临时文件存在的任何时刻都可能被别人扫走。
> 探针这类东西尽量**活在一个提交窗口之外**，或者干脆写在仓库外。

### 另：本轮工作区还有别人的并发改动（我没碰）

`git status` 里的 `src/AI/BotBrain.cs`（+22 行，修 `_respawnTimer` 复活等待）**不是我的**，
`src/ProbeRP/` 与 `tests/SmokeTest/rpprobe.tscn` 也不是。
我只改了 `src/Combat/UnitBody.cs` 一个文件。
在当前工作区（含这些并发改动）上重跑 `dotnet build` = **0 错误**，
`smoke.tscn` = **冒烟全部通过**。

---

## 5. 已知未完成 / 需主智能体裁决

1. **手感未真机确认**：机器人转身现在会让雷达箭头连续转动。
   `aim_turn_speed: 7.5 rad/s` 下单帧最大 0.31 rad（约 18°）——
   箭头转得比子弹轨迹更"诚实"，但**是否太灵敏只能真机看**。本轮只改了数据通路，
   没碰任何速率参数。

2. **`SnapshotMerger` 的联网路径本轮没验**。
   `src/Net/SnapshotMerger.cs:297` 也写 `intel.Yaw = pyaw`（快照权威），
   而 §AQ4 记录"快照管线整段未接线、`transport.OnPacket` 零订阅者"，
   所以当前版本不可达 —— 按 §AQ3 的纪律，**不可达的 bug 不值得现在动**。
   等接线时需要注意：我的 `SyncIntel` 会和它写同一个字段，
   届时应当同样用 `IsLocalController` / 网络权威标志分清。

3. **本轮没碰的 §BG 遗留项**（记录在案，不属于本缺陷）：
   `MatchEndEvent` 零订阅方；`UnitBody.Respawn` 漏写 `DiedAt / CarriesBomb / Reloading`。