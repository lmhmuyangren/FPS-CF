# HudRoot `Set*` 审查报告（2026-12-18）

**审查对象**：`src/UI/HudRoot.cs` 全部 16 个对外喂数据接口（15 个 `Set*` + `AttachMapViews`）。
**未修改任何源文件**。只读 + grep。

---

## 0. 先纠正一条前提

任务背景说 `SetBombStatus` 是"本轮刚发现的全仓库唯一零调用方"。
**这条已经过时了 —— 它已经接上了。**

```
src/Game/MatchRunner.cs:1905:  _hud.SetBombStatus(new UI.BombStatusView(
src/Game/MatchRunner.cs:1868:  FeedBombStatus(state, body);
src/Game/MatchRunner.cs:1812:  FeedHud(state);
```

`§AQ2` 的修法（`FeedBombStatus` 把 `Core.BombIntel` 翻成 `UI.BombStatusView`）
已在 `MatchRunner.cs:1893-1915` 落地。所以本报告**不是**在复核那一处，
而是在它旁边找同类。结论：**又找到 3 处，其中 2 处比 `SetBombStatus` 更隐蔽。**

---

## 1. 查法（可复现）

```bash
# 第一步: 列出所有对外接口
grep -nE "^\s*public " src/UI/HudRoot.cs

# 第二步: 逐个查非定义处调用 (定义处排除)
for m in SetSpread ShowHitmarker SetAmmo SetMagSize SetReloading SetHealth SetArmor \
         SetScore SetTimer SetPhaseText SetWeaponSlots SetActiveSlot \
         SetRespawnCountdown SetBombStatus SetModeLabel AttachMapViews; do
  grep -rn "$m" src/ tests/ | grep -v "^src/UI/HudRoot.cs:"
done

# 第三步: 对有调用方的, 追字段读点是否被门闩挡死
grep -rn "_activeSlot" --include=*.cs --include=*.gd . | grep -v /obj/
grep -rn "_slots\b" src/
grep -rn "_magSize" src/
```

另外确认没有反射调用兜底（`Call(` / `has_method`）：
全仓库只有 `tests/SmokeTest/pausegate.gd:70` 一处 `has_method("set")`，与 `Set*` 无关。
**所以"零调用方"这个判断是可靠的。**

---

## 2. 主表

| 方法名 | 有无调用方 | 字段读点 | 是否被门闩挡死 | 玩家看到什么 | 置信度 |
|---|---|---|---|---|---|
| `SetSpread` | 有 `MatchRunner:1876` | `DrawCrosshair:432` 散布→像素 | 否 | 正常，准星随散布张开 | 高 |
| `ShowHitmarker` | 有 `MatchRunner:1196/1218` | `DrawHitmarker:455` | 否（`timer<=0` 是正常衰减门） | 正常，命中/爆头/击杀三态 | 高 |
| `SetAmmo` | 有 `MatchRunner:1874` | `DrawAmmo:546` | 否 | 正常 | 高 |
| **`SetMagSize`** | **无（全仓库 0 处）** | `DrawAmmo:567,586,588` | 否，但值靠猜 | 换枪后低弹药条比例错（见 §3.1） | **高** |
| `SetReloading` | 有 `MatchRunner:1875` | `DrawAmmo:563-596` | 否 | 正常 | 高 |
| `SetHealth` | 有 `MatchRunner:1870` | `DrawHealthArmor:512` | 否 | 正常 | 高 |
| `SetArmor` | 有 `MatchRunner:1871` | `DrawHealthArmor:532` | 门是 `_maxArmor>0`，合法 | 正常 | 高 |
| `SetScore` | 有 `MatchRunner:1845` | `DrawTopScore:676` | 否 | 正常 | 高 |
| `SetTimer` | 有 `MatchRunner:1846` | `DrawTopScore:695` | 门是 `>=0`，合法 | 正常 | 高 |
| `SetPhaseText` | 有 `MatchRunner:1848` | `DrawTopScore:707` | 门是"非空"，合法 | 正常 | 高 |
| **`SetWeaponSlots`** | **无（全仓库 0 处）** | `DrawWeaponSlots:613` | **是** | **武器槽位条整条不画**（见 §3.2） | **高** |
| **`SetActiveSlot`** | 有 `MatchRunner:1877` | **字段从不被读** | 不适用 | **写了没人看**（见 §3.3） | **高** |
| `SetRespawnCountdown` | 有 `MatchRunner:1885/1887` | `DrawRespawnOverlay:799` + `DrawCrosshair:428` | 门是 `<0`，合法 | 正常 | 高 |
| `SetBombStatus` | 有 `MatchRunner:1905`（本轮已修） | `DrawBombStatus:727` | 徽标：否<br>**进度条：是** | 徽标正常；**"下包中"进度条永远不出现**（见 §3.4） | **高** |
| **`SetModeLabel`** | **无（0 处）** | `DrawTopScore:715` | 否（`_Ready` 兜了底） | 左上角恒显示占位串"对局"（见 §3.5） | **高** |
| `AttachMapViews` | 有 `MatchRunner:1712` | `ApplyMapVisibility:413` / `DrawHints:783` | 否 | 正常，M 键能切大地图 | 高 |

---

## 3. 四处真问题（按隐蔽程度排序）

### 3.1 `SetActiveSlot` —— 喂了，但字段全仓库没有任何读点

这是本轮**最隐蔽**的一条，因为它长得和"已接线"一模一样。

```bash
$ grep -rn "_activeSlot" --include=*.cs --include=*.gd . | grep -v /obj/
./src/UI/HudRoot.cs:114:        private int _activeSlot = 1;   # 声明
./src/UI/HudRoot.cs:357:            if (slot == _activeSlot) return;   # 自比较短路
./src/UI/HudRoot.cs:358:            _activeSlot = slot;                # 赋值
```

**三处命中，零处读取。** 没有任何 `Draw*` 读过它。

高亮走的是另一条路 —— `DrawWeaponSlots` 读的是每个
`WeaponSlotView.Active`（`:624` 背景色、`:629` 队伍色高亮条）。
也就是说这个字段的**语义被 `WeaponSlotView.Active` 完全覆盖了**，
`SetActiveSlot` 是同一件事的第二个（没接上的）入口。

**为什么它比 `SetBombStatus` 更隐蔽**：`SetBombStatus` 至少是零调用方，
grep 方法名一眼就能看出来。`SetActiveSlot` **有调用方**，
自检、代码走读、"每个 Set 都喂了吗"这类清单**全都会判它通过**。

> 判据不是"setter 有没有被调"，而是"**它写的那个字段有没有被读**"。
> 中间断一环，结果一样是"少一块界面"，但前者的 grep 会显示"已接线"。

### 3.2 `SetWeaponSlots` —— 零调用方，整条槽位条不画

与 §AQ2 的 `SetBombStatus` **完全同型**。

```
src/UI/HudRoot.cs:346   public void SetWeaponSlots(params WeaponSlotView[] slots)   # 定义
                        ↑ 全仓库无其他命中 (src/ tests/ 均已查)
```

字段读点被门闩挡死：

```csharp
private void DrawWeaponSlots()
{
    if (_slots.Count == 0) return;     // ← :613, _slots 恒空
```

`WeaponSlotView` 这个 `struct` **也只在自己文件里出现**（4 处命中全在
`HudRoot.cs`）。装配层从没构造过它。

**玩家看到什么**：右下角弹药数字的上方本该有一排 4 格武器条
（1 主 / 2 副 / 3 近战 / 4 投掷，带枪名、激活高亮、换弹小圆点），
`HudRoot` 类注释的"信息层级"里明确列了它。实际**整条不画**。

**数据源是现成的**，缺的只是一次翻译：
`PlayerController.SlotPrimary / SlotSecondary / SlotMelee / SlotThrowable`
（`PlayerController.cs:54-57`）+ `ActiveSlot`（`:109`）+
`WeaponInstance.Def.DisplayName`，正好凑满 `WeaponSlotView(slot, label, active, reloading, ammo)`。
`WeaponDef.DisplayName` 在 `MatchMode.cs:340` 已有同样用法。

### 3.3 `SetMagSize` —— 零调用方，容量靠"见过的最大值"猜

```
src/UI/HudRoot.cs:285   public void SetMagSize(int magSize)   # 定义, 零调用
```

注释写着"装配层知道武器表, 由它给准确值" —— **没有装配层调它**。

于是容量走 `SetAmmo` 里的推断（`:278-280`）：

```csharp
// 弹匣容量: 没被显式设置过时用"本次见过的最大值"推断, 避免依赖武器表。
if (mag > _magSize) _magSize = mag;
```

"取历史最大值"在换枪时是**单向棘轮**，永远不会降回来：

- 拿步枪 30 发 → `_magSize = 30`
- 切手枪 13 发 → `13 > 30` 为假 → `_magSize` 仍是 30
- 低弹药条画成 `13/30 = 43%`，`AmmoColorFor` 判 `p > 0.35` → **仍是正常色**
- 要打到 10 发以下才会变黄

注释里那句"避免依赖武器表"是**为这个洞辩护**，
而它的实际代价是"换枪后低弹药提示晚出现 60% 的弹匣量"。
`SetMagSize` 就是为这件事准备的正确入口，只是没接。

（顺带确认一件事**没有**坏：近战传 `-1` 时 `-1 > _magSize` 为假，
不会污染成负数 —— 注释里那句承诺是对的。）

### 3.4 `SetBombStatus` 的进度条仍被挡死 —— 数据源在"下包"时被硬置零

徽标那一半修好了，**进度条那一半没有**。

`FeedBombStatus` 喂的是（`MatchRunner.cs:1912`）：

```csharp
progress01: b.DefuseProgress01,
defusing:   b.BeingDefused,
```

而 `Demolition.AdvanceObjective` 是玩家/机器人**共用**的推进函数
（`Demolition.cs:1005-1006`）：

```csharp
if (plant) State.Bomb.DefuseProgress01 = 0f;      // ← 下包时写死 0
else State.Bomb.DefuseProgress01 = p01;           // ← 只有拆包才写真值
```

根因在数据结构：**`BombIntel` 里根本没有"下包进度"字段**
（`RuntimeState.cs:167-181` 全部字段已列，只有 `DefuseProgress01` / `BeingDefused`
两个，都只描述拆包）。

后果链：

```
玩家按住 E 下包
  → AdvanceObjective(plant: true)
  → State.Bomb.DefuseProgress01 = 0f
  → FeedBombStatus: progress01 = 0
  → DrawBombStatus: showProgress = (0 > 0.001) = false
  → "下包中 XX%" 进度条不画
```

同时 `BeingDefused` 只在 `BeginDefuse` / `BeginObjective` 的**拆包**分支置 true
（`:796`、`:839`），下包路径从不置它。
所以 `BombStatusView.Defusing` 也恒 false ⇒ 进度条配色分支
`b.Defusing ? DefuseProgress : PlantProgress`（`:766`）里的
`HudTokens.PlantProgress` **是死配色**。

**玩家看到什么**：爆破模式按住 E 下包的那 5 秒里，屏幕中央**没有任何进度反馈**。
只有杀完进度触发 `CompletePlant` 之后，徽标才突然从"你持有 C4"跳到"C4 已放置"。
这正是 CS 系爆破最关键的 5 秒手感（"我还差多少"、"被打断要重来"）。

**正确的数据源已经存在，且是零调用方**：

```
src/Modes/Demolition.cs:1439   public float LocalObjectiveProgress01()   # 零调用
src/Modes/Demolition.cs:1455   public bool LocalPerformingObjective()    # 零调用
```

（已 grep 确认：`src/` `tests/` 里除自身定义外无命中。
`LocalObjectiveProgress01` 同时覆盖 plant 和 defuse 两条路，
用 `_plantProgress` / `_defuseProgress` 分别除以 `PlantHold` / `DefuseHold`。）

另一条更省事的路：`UnitIntel.ObjectiveProgress01` 对**两种**操作都写对了
（`Demolition.cs:1022` `WriteObjectiveIntel`），
而 `MapDrawLayers.cs:228/288` 已经在读它画进度环。
**大地图有下包进度环，HUD 没有** —— 同一个数值，两个消费者只接了一个。

> 这条是 §AQ2 的**下半截**。
> "补上零调用方的 setter"只修了它写进去的那一半；
> **喂进去的值本身对不对，是另一个问题。**
> §AQ2 的探针只断言了 `_bomb.Present = True`（徽标条件），
> 没断言 `Progress01 > 0`（进度条条件）——
> 所以它"验过了"，但只验了这条接口的一半。
> 这正是 §8.33 说的"自检手段本身也要自检"。

### 3.5 `SetModeLabel` —— 零调用方，但有兜底，所以只是占位符

```
src/UI/HudRoot.cs:378   public void SetModeLabel(string label)   # 零调用
```

不像 §3.2/§3.4，这个**不是"什么都不显示"** —— `_Ready` 会兜底：

```csharp
_modeLabel = ModeLabel(cfg);        // :155
private static string ModeLabel(GameConfig cfg) { return "对局"; }   // :197-201
```

所以左上角**恒显示"对局"**，不管跑的是爆破还是团队竞技。
注释还写着"这里用模式 id 的中文映射"，实际是一个**返回常量的桩**。

真名字现成的：`MatchMode.DisplayName`（`MatchMode.cs:36`）
⇒ `"爆破模式"`（`Demolition.cs:114`）/ `"团队竞技"`（`TeamDeathmatch.cs:72`），
且 `MatchRunner.cs:1056` 已经在日志里打它了。

**同型第二处**：`Scoreboard.SetModeLabel`（`Scoreboard.cs:139`）也是零调用方，
于是 Tab 计分板标题走 `string.IsNullOrEmpty(_modeLabel) ? "战绩" : _modeLabel`
（`Scoreboard.cs:301`）⇒ 恒显示"战绩"。

这两条**严重性最低**（有东西显示，只是不够准确），列出来是为了完整，
**不该和 §3.1-§3.4 混在一起修**。

---

## 4. 明确查过、确认没问题的

- **`AttachMapViews`**：有调用方（`MatchRunner.cs:1712`）。
  `_radarView` / `_tacticalMapView` / `_mapExpanded` 三个字段读点齐全
  （`ApplyMapVisibility:417-418`、`DrawHints:783/789`、公开属性 `MapExpanded:411`）。
  `RadarView` / `TacticalMapView` 都继承 `Control`，
  所以 `is CanvasItem` 的安全转换**一定成功**，不会被静默跳过。
- **`SetHealth` / `SetArmor` 的不对称**：`SetHealth` 有 `if (maxHealth > 0f)` 守卫，
  `SetArmor` 是无条件 `_maxArmor = maxArmor`（`:313`）。
  当前调用方 `MatchRunner:1871` 传的是 `body.MaxArmor`，不会为 0 ⇒ **当前不可达**。
  记下来，不当缺陷报。
- **`DrawAmmo` 的 `ammoNA = _magAmmo < 0`**：依赖 `PlayerController.AmmoApplicable`
  喂 -1（`PlayerController.cs:115-116` 确认存在）。链路是通的。
- **`DrawTopScore` 计时门 `_timerSeconds >= 0f`**、
  **`DrawHealthArmor` 护甲门 `_maxArmor > 0f`**、
  **`DrawRespawnOverlay` 的 `< 0f` 门**：都是**语义门**，不是缺陷门闩。
- **反射兜底**：已排除。

---

## 5. 建议的修法（本轮未动代码）

按"改动量 / 收益"排序，每条都可独立落地：

1. **§3.4 下包进度条**（收益最大，改动最小）
   `FeedBombStatus` 里把 `progress01` 改成取
   `ModeNode as Modes.Demolition` 的 `LocalObjectiveProgress01()`，
   `defusing` 取 `LocalPerformingObjective() && ObjectiveKind == Defusing`。
   或者给 `BombIntel` 加 `PlantProgress01` / `Planting` 两个字段
   （更彻底，但要同步 `SnapshotMerger` / `NetContracts`，工程更大）。
   **前者只碰 `MatchRunner`，是本轮预算内的选择。**

2. **§3.2 武器槽位条**
   `FeedHud` 里从 `_playerCtrl.SlotPrimary/Secondary/Melee/Throwable` 组装
   `WeaponSlotView[4]`，喂 `SetWeaponSlots`。
   注意 `Ammo` 字段对近战/投掷传 `-1`，与 `SetAmmo` 的约定一致。
   **这条顺手也解决了 §3.3 的一半**（组装时就能拿到每把枪的 `Def.Mag`）。

3. **§3.3 `SetMagSize`**
   切枪时（`ActiveSlot` 变化那一帧）调一次
   `SetMagSize(Current?.Def?.Mag ?? 0)`。

4. **§3.1 `SetActiveSlot`**
   二选一，**不要两个都留**：
   (a) 删字段 + 删 setter，承认高亮由 `WeaponSlotView.Active` 独家负责；
   (b) 保留 setter，让 `DrawWeaponSlots` 在 `_slots` 为空时
       退化用 `_activeSlot` 画一条最小占位。
   推荐 (a) —— 同一个语义留两个入口，就是下一个 §AQ2。

5. **§3.5 模式标签**（最低优先）
   `FeedHud` 里喂 `SetModeLabel(ModeNode?.DisplayName ?? "")`，
   顺手把 `Scoreboard.SetModeLabel` 也喂上。

---

## 6. 一条纪律（建议进 ISSUES_LOG）

> **审 setter 不能只数调用方，要数到"字段被读"为止。**
>
> `SetBombStatus`（零调用方，本轮已修）和 `SetActiveSlot`（**有**调用方，
> 字段全仓库零读点）是同一个洞的两种形态。
> 前者 grep 方法名就能发现；后者 grep 方法名会**显示已接线**，
> 只有 grep **字段名**才能看出"写了没人看"。
>
> 所以清单应当是两列而不是一列：
> `setter 有调用方?` + `它写的字段有读点?`
>
> 补一条自检：**`VerifyAssembly` 现在只数
> `HealthNow` / `ArmorNow` / `MagAmmoNow` / `RespawnCountdownNow` 四个只读快照**。
> 这四个人为挑出来的字段恰好都接上了 ——
> 于是 §3.1/§3.2/§3.3/§3.4 四处**全都不在自检覆盖范围内**。
> 加断言时应当按"`Draw*` 的每个入口有没有非默认数据"来挑，
> 而不是挑"最容易验的那几个"。