# 玩家操作手感审查 —— src/Player/PlayerController.cs

日期: 2026-12-18
审查范围: `src/Player/PlayerController.cs` 全文 (1036 行)
审查视角: 竞技射击 (CF 式快节奏对战) 的"操作跟不跟手"
硬约束遵守情况: **未修改任何源文件**, 未 build, 未跑 Godot, 未 git 操作。
本文档是本次审查唯一新建的文件。

---

## 0. 先说结论

四类里最严重的**不是**输入延迟, 也不是锁存 —— 而是**整个控制器跑在错误的循环里**。
这个事实推翻了本文件里大量的注释与既有文档 (`PROJECT_MEMORY §8.10` 也受影响),
并且单独造成 4 条玩家可感知的缺陷。

**审查方法**: 逐行读 `PlayerController.cs` 全文; 交叉核对
`src/Combat/UnitBody.cs` (`ReportMotion` / `Respawn`)、`src/Combat/WeaponInstance.cs` (状态机)、
`src/Player/PlayerCamera.cs`、`src/Player/InputCapture.cs`、`src/Game/MatchRunner.cs` (装配)、
`src/Modes/Demolition.cs` (目标物)、`project.godot` (输入映射)、`data/weapons.yaml`、
`data/config_global.yaml`、`tools/godot/GodotSharp/Api/Debug/GodotSharp.xml` (API 核对)。
**每条都按 §AQ3 的纪律问过"这条路径当前可达吗"**, 构造不出可达场景的标"可疑"。

---

## 1. 输入延迟

### P1 — 整个控制器跑在 `_Process`, 而 `MoveAndSlide` 明确要求在 `_PhysicsProcess` 【确认】

```
src/Player/PlayerController.cs:451
    public override void _Process(double delta)
```

`grep -n "_PhysicsProcess" src/Player/PlayerController.cs` 的**全部**命中都在注释里
(:177 :181 :189 :591 :812 :846 :855), **没有任何一处是方法定义**。
`grep -rln "class PlayerController" src/` 只返回这一个文件, 所以不存在别处的 partial 补上。

而移动在 :692 调 `body.MoveAndSlide()`。`UnitBody : CharacterBody3D`
(`src/Combat/UnitBody.cs:119`)。GodotSharp.xml 里 `MoveAndSlide` 的官方文档原文:

> This method should be used in `_PhysicsProcess(double)` (or in a method called by
> `_PhysicsProcess(double)`), as it uses the physics step's `delta` value automatically
> in calculations. **Otherwise, the simulation will run at an incorrect speed.**

**玩家会感觉到什么**:

1. **移动速度和帧率挂钩**。`UpdateMovement` 里所有积分都是 `* dt`, 而这个 `dt`
   是**渲染帧**的 delta。项目硬指标是 45 FPS / 最低 30 FPS ——
   也就是 `dt` 常年是 22~33ms, 而 `MoveAndSlide` 内部按物理步 (默认 60Hz, 16.6ms) 推进。
   两者不同拍, 于是**实际移动速度由帧率决定**: 掉到 30 FPS 时角色会漂,
   帧率波动时会有一顿一顿的推进感。竞技射击里这直接毁掉"甩枪后立刻拉回"的肌肉记忆。
2. **跳跃高度不稳定**。:689 `vel.Y -= GetGravity() * dt` 用渲染 delta 积分重力,
   但 `MoveAndSlide` 用物理 delta 消费。同一按空格在不同帧率下跳得不一样高。

**为什么这不是理论问题**: `project.godot` 里 `grep -c "physics_ticks" = 0`,
即没有覆盖默认 60Hz; 而 `PlayerCamera.cs:179` 的注释还明确写着
"相机不在物理步里, 否则高刷会抖" —— 说明作者**知道**渲染帧和物理帧要分开,
只是把控制器整体放错了边。

**建议改法**: 把 `_Process` 拆成两半 ——
`_PhysicsProcess` 里跑 `ReadMovementInput / UpdateCrouch / UpdateMovement / UpdateFootsteps /
HandleWeaponInput / HandleObjective`; `_Process` 里只跑 `UpdateCamera` 和 `SyncIntel`
(相机明确要用渲染 delta)。`HandleWeaponInput` 跟着进物理帧还顺带修好 P2。
**这是本次审查最值得先动的一条**, 但它改动面最大, 建议单独一轮做。

---

### P2 — 换弹/切枪/开火/跳跃全部读渲染帧, 比物理慢半拍 【确认】

:683 (跳跃)、:824-825 (开火/瞄准)、:838 (半自动扳机)、:857 (换弹)、:919 (E 键)
全部在 `_Process` 里读 `Input.IsAction*`。

**玩家会感觉到什么**: 单独看不出来 —— 因为 Godot 的 `IsAction*` 在渲染帧读是**及时**的。
真正的延迟不在这里, 而在 P1 的下游 (`MoveAndSlide` 慢半拍消费)。
所以这一条我**不单独算一条缺陷**, 记在这里是为了说明:
如果按 P1 的建议搬进 `_PhysicsProcess`, 这些行的读取时机会一起变正确, 不需要单独改。

---

### P3 — 鼠标视角与身体朝向不同拍, 转身有 1 帧的"拖" 【确认】

:402 在 `_UnhandledInput` 里更新 `Camera.YawDeg` (渲染节奏);
:968 在 `_Process` 里才把 `YawDeg` 写进 `body.GlobalRotation.Y`;
:638 `UpdateMovement` 读的又是 `body.GlobalRotation.Y`。

于是本帧的鼠标移动, 要等到**同一帧更靠后的** :968 才被身体看见 —— 而 :505 的
`UpdateMovement` 排在 :509 的 `UpdateCamera` **前面**, 所以实际顺序是:

```
_UpdateMovement  (用上一帧的 yaw 算 wish 方向)
_UpdateCamera    (才把这一帧的 yaw 写进 body)
```

**玩家会感觉到什么**: 鼠标甩动时, 移动方向比视线**慢一帧**。
高灵敏度 + 快速甩枪后拉 = 角色往"上一帧看的方向"跑一下再纠正。
在 CF 式快节奏对枪里, 这表现为"我已经看到人了但角色还在往老方向走"。

**建议改法**: 把 :968 (`body.GlobalRotation = ...`) 提到 `_Process` 的最前面,
在 `ReadMovementInput` 之前执行。一行顺序调整, 风险极低。

---

## 2. 锁存 / 边沿丢失

### P4 — `LatchSlotKeys` 用"任意字段匹配", V 键和 G 键会被锁存两次 【确认】

```
src/Player/PlayerController.cs:432-449
    private void LatchSlotKeys(InputEventKey ek)
    {
        foreach (string action in SlotActions)
        {
            ...
            if ((k.Keycode != Key.None && k.Keycode == ek.Keycode)
                || (k.PhysicalKeycode != Key.None && k.PhysicalKeycode == ek.PhysicalKeycode))
            {
                _slotQueued.Add(action);
                break;          // ← break 只跳出内层 (事件列表) 循环
            }
        }
    }
```

`project.godot` 的输入映射实测:

| action | 绑定键 |
|---|---|
| `slot_melee` | **V** (physical 86) 和 3 (51) |
| `slot_throw` | **G** (physical 71) 和 4 (52) |
| `melee` | **V** (physical 86) |
| `throw_grenade` | **G** (physical 71) |

`SlotActions` 只含 5 个 `slot_*` / `last_weapon`(:211-214), 所以 `melee` / `throw_grenade`
这两个 action 本身不参与 —— **但它们的键和 `slot_melee` / `slot_throw` 完全重叠**。

内层 `break` 只跳出 `ActionGetEvents` 那个循环, **外层 `SlotActions` 循环继续**。
按 V: `slot_melee` 命中并锁存。这本身是对的。
按 G: `slot_throw` 命中并锁存。也是对的。

所以"锁存两次"不成立 —— **我原以为这是 bug, 自己核完发现不是**, 记在这里是因为
它长得像 bug。真正的缺陷是下面这条:

### P5 — `melee` (V) 和 `throw_grenade` (G) 这两个 action **全仓库零消费者** 【确认】

`grep -rn 'IsActionPressed("melee")\|IsActionJustPressed("melee")\|"throw_grenade"' src/ --include=*.cs`
的结果: `melee` 只出现在 `WeaponDef.cs:79` (是 `Slot == "melee"` 的字符串比较)、
`WeaponDef.cs:106/120` (数据表分区名)、`KillFeed.cs:345` (击杀图标 switch)。
`throw_grenade` **一次都没出现**。

**玩家会感觉到什么**: 按 V 会切到近战 (因为 `slot_melee` 也绑了 V),
按 G 会切到手雷 (因为 `slot_throw` 也绑了 G)。所以**玩家看不出异常**。

但 `data/weapons.yaml` 给近战配了 `cooldown: 0.58` / `0.80`, 给投掷物配了
`fuse` / `smoke_duration` —— 这些数值只能通过"先按 V/G 切过去, 再按左键"来触发。
也就是说**近战和投掷物各占一个键位, 却要按两次键才能用**。
CF 里近战是 V 一键挥刀, 这里做不到。

**可达性**: 可达。`MatchRunner.cs:1239-1242` 确实装了近战和投掷物到槽 3/4,
`WeaponInstance.TryMelee` (:397) 和 `TryThrow` (:498) 都实现完整。
所以玩家**切过去之后**这两个功能是活的, 只是"一键挥刀"那条路不存在。

**建议改法**: 在 `HandleWeaponInput` 里给 `melee` / `throw_grenade` 加边沿处理 ——
若当前已在对应槽位则直接 `TryFire` 触发挥击/投掷, 否则先切过去。
**优先级中等**: 不是 bug, 是"少一个功能", 但竞技射击里一键近战是刚需。

---

### P6 — `_reloadQueued` 有一条"设了但消费方提前 return"的漏路径 【确认】

```
src/Player/PlayerController.cs:857
    if (Input.IsActionJustPressed("reload") || _reloadQueued)
    {
        _reloadQueued = false;
        if (!cur.TryReload()) { ... }
    }
```

`_reloadQueued` 只在 :859 这一处被清除 (除了 :479 / :499 的暂停/死亡清理)。
但 :800 `HandleWeaponInput` 开头是 `if (!alive) return`, 而且**更前面**有:

```
src/Player/PlayerController.cs:821-822
    var cur = Current;
    if (cur == null) return;
```

**如果 `Current` 为 null, 整个换弹块被跳过, `_reloadQueued` 保留**。
`Current` = `SlotFor(ActiveSlot)`, 而 `EnsureSlots` (:342-345) 用 `??=` 保证四个槽
**永不为 null**, `SlotFor` 的 `_ => null` 分支只在 `ActiveSlot` 越界时命中。
`SwitchTo` (:896) 只在 `SlotFor(slot) != null` 时才改 `ActiveSlot`, 所以越界也构造不出来。

**结论: 这条路径当前不可达。** `EnsureSlots` 在 `_Ready` 无条件跑,
四个槽一定是活的 `WeaponInstance`。

但 :806-810 的切枪块**在 `cur == null` 检查之前**, 所以如果哪天 `EnsureSlots` 被改成
条件装配, 这条就会活。记下来, **不作为当前缺陷**。

**真正活着的那条**在下一节 (P7)。

---

### P7 — 切枪锁存在"切枪被拒"时被**静默丢弃**, 且 `ConsumeSlot` 已经清了它 【确认】

```
src/Player/PlayerController.cs:219-223
    private bool ConsumeSlot(string action)
    {
        if (Input.IsActionJustPressed(action)) { _slotQueued.Remove(action); return true; }
        return _slotQueued.Remove(action);
    }
```

```
src/Player/PlayerController.cs:896-905
    private void SwitchTo(int slot)
    {
        if (slot == ActiveSlot) return;        // ← 已经在该槽, 静默返回
        var w = SlotFor(slot);
        if (w == null) return;
        ...
    }
```

`ConsumeSlot` 返回 true 就**无条件清锁存**, 然后 `SwitchTo` 可能因为
`slot == ActiveSlot` 而什么都不做。

**玩家会感觉到什么**: 手持主武器时连按两次 `1` —— 第二次按下去, 锁存被设、被消费、
被清除, `SwitchTo(1)` 因为 `1 == ActiveSlot` 直接 return。**没有任何反馈**。
这在"重复按同一个键想确认自己在哪把枪上"时表现为"完全没反应"。

这个行为本身**可以辩护** (已经在那把枪上了, 本来就不该切), 所以它不算 bug。
真正的问题是下面 P8。

---

### P8 — `if / else if` 链让"一帧内按了多个切枪键"时只有第一个生效 【确认】

```
src/Player/PlayerController.cs:806-810
    if (ConsumeSlot("slot_primary")) SwitchTo(1);
    else if (ConsumeSlot("slot_secondary")) SwitchTo(2);
    else if (ConsumeSlot("slot_melee")) SwitchTo(3);
    else if (ConsumeSlot("slot_throw")) SwitchTo(4);
    else if (ConsumeSlot("last_weapon")) SwitchToLastGun();
```

因为 `LatchSlotKeys` 会把**一个物理键**锁存进**一个 action**, 而 5 个 action 绑 6 个不同的键
(1/2/V/3/G/4/Q), 所以一帧内理论上能同时锁存多个 (玩家快速连按 V 和 3)。

**玩家会感觉到什么**: 快速连按 `V` 然后 `3` (都是切近战) → 只有 V 生效, 结果一样, 无感。
快速连按 `3` 然后 `G` → 只有 3 生效, G 的锁存**留在集合里**, 下一帧才被消费 →
角色**先切近战、再切手雷**, 中间多一次 0.30s + 0.32s 的 deploy。
玩家会感觉"我按了两个键, 怎么切了两把枪"。

**可达性**: 可达, 但需要玩家在 ~16ms 内按两个不同的切枪键。
真实玩家会这么干 (紧急换枪时连点), 但概率不高。

**建议改法**: 把链改成"先扫一遍收集所有命中的 action, 取**最后按下的那个**"。
需要 `LatchSlotKeys` 记录锁存的**顺序** (改用 `List<string>` 而非 `HashSet<string>`)。
**这条与 `PROJECT_MEMORY §8.10` 记的"2/24 切枪边沿竞态未消除"很可能是同一个根因** ——
那条残留可能就是这里的"锁存留到下一帧才被消费"。

---

## 3. 状态机窗口 (按了没反应且没提示)

### P9 — 换弹/切枪/开火被状态机拒绝时**完全静默**, 只有默认关闭的 Verbose 才打印 【确认】

```
src/Player/PlayerController.cs:862-868
    if (!cur.TryReload())
    {
        // TryReload 返回 false 是**正常情况** (弹匣满 / 无备弹 /
        // 正在切枪或换弹)。不报错、不刷屏 —— 玩家看到的就是"没反应",
        // 与真实手感一致。留一行 Verbose 便于排查。
        if (VerboseWeaponInput)
            GD.Print($"[Player] 换弹被拒: 弹匣 {cur.MagAmmo}/{cur.MagSize} " +
                     $"备弹 {cur.ReserveAmmo} 状态 {cur.State}");
    }
```

`public static bool VerboseWeaponInput { get; set; }` (:226) **默认 false**,
且 `grep -rn "VerboseWeaponInput" src/` 除声明和这一处读取外**零写入者** ——
所以它在生产环境永远是 false。

被拒的真实场景 (来自 `WeaponInstance.TryReload` :596):
`State == Reloading || State == Deploying` 时返回 false。

**玩家会感觉到什么**: 这是任务书里点名的"最致命"那一类。

1. **切枪后 0.30~0.80s 内按 R** → 完全没反应。`data/weapons.yaml` 实测各枪
   `deploy_time`: 主武器 0.55/0.60/0.80, 副武器 0.42, 半自动 0.32/0.36,
   近战 0.30/0.34。切完枪立刻按 R (很常见的"先切枪再换弹"习惯) 会**吃字**。
2. **弹匣满时按 R** → 没反应 (这条是对的, 不该有提示)。
3. **开火在 Deploying 中被拒** (`TryFire` :232) → 切完枪立刻点左键, **少打一枪**,
   而且没有"正在切枪"的提示。竞技对枪里这一下就是输掉的那一下。

**关键缺口**: HUD 侧完全没有"切枪进行中"的视觉反馈。
`grep -rn "ActiveSlot\|WeaponSwitch\|Deploying" src/UI/*.cs` 只返回
`HudRoot.cs:355 public void SetActiveSlot(int slot)` —— 一个高亮槽位条的方法,
**没有任何地方区分"已切好"和"正在切"**。`WeaponInstance.IsDeploying` (:60) 存在
但 `src/UI/` 里零读取。

**建议改法** (不改 `src/UI/*`, 只列方向):
- `PlayerController` 侧: 给换弹被拒分两类 —— "弹匣满"(正常, 静默) 和
  "正在切枪/换弹中"(异常, 应该有反馈)。后者发一个 `ObjectiveBusy` 之类的事件。
- HUD 侧: 槽位条在 `IsDeploying` 期间画一个进度弧。
`IsDeploying` 已经有, 只是没人读。

---

### P10 — 蹲下时头顶无空间 → 无限"想站却站不起来", 玩家以为键坏了 【确认】

```
src/Player/PlayerController.cs:563-569
    bool wantCrouch = _crouchHeld && alive;

    // 站起前检查头顶是否有空间
    if (wantCrouch == false && Body.IsCrouching)
    {
        if (!HasHeadroom()) wantCrouch = true;
    }
```

松蹲键但头顶有障碍 → `wantCrouch` 被强行改回 true。
胶囊高度停在 `CrouchHeight`, 玩家**松开了 Ctrl 但角色还是蹲的**。

**玩家会感觉到什么**: 在门框下/低矮通道里蹲一下, 松开 Ctrl **角色不站起来**,
玩家会以为 Ctrl 键失灵了, 反复按。这是"按了没反应且没提示"的典型。

**HasHeadroom 的射线范围本身是对的** (:606-611):
从 `CrouchHeight * 0.5f` 向上打 `StandHeight - CrouchHeight + 0.1f` = 0.70m,
覆盖 0.575m → 1.275m, 恰好是蹲姿头顶到站姿头顶的区间。
`CollisionMask = LayerWorld` (:611) 也避开了其他单位 (玩家 body 的 `CollisionLayer`
在 `UnitBody` 里没设, 用 `CharacterBody3D` 默认的 1 —— **见 P12**)。

**建议改法**: 松键后如果头顶没空间, 应该有**一次性**的视觉/音频提示
("此处无法站立"), 而不是无限静默保持蹲姿。
最低成本的做法: 记录"从有空间变成没空间"的那一帧, 发一次事件。

---

### P11 — 死亡期间按 R / 数字键 → 复活瞬间**不会**补发, 这条修得对 【确认: 无缺陷】

```
src/Player/PlayerController.cs:497-501
    if (!alive)
    {
        _reloadQueued = false;
        _slotQueued.Clear();
    }
```

`§8.11` 记的这个坑**确实已经堵上了**。死亡期间 `InputEnabled` 仍为 true
(`InputCapture` 只在暂停时改它, `src/Player/InputCapture.cs:131/168/187`),
所以键会进锁存, 但 `_Process` 每帧清掉。

**可达性验证**: `_UnhandledInput` (:413-425) 的条件是 `Body.IsLocalController`,
`_Ready` (:270) 置 true, 之后没有任何地方改它 —— 所以死亡时锁存确实会收到键,
然后被 :499-500 清掉。**行为正确。**

记在这里是为了说明:**我查过这条, 它没有问题。**

---

## 4. 手感参数

### P12 — 空中控制用的是"移动向量插值", 不是 Quake 式的投影加速 【确认】

```
src/Player/PlayerController.cs:675-680
    else if (wishLen > 0.01f && wish.LengthSquared() > 1e-6f)
    {
        // 空中控制: 只能小幅修正方向 (speed_air_control)
        Vector3 desired = wish.Normalized() * (speed * wishLen * AirControl);
        flat = flat.MoveToward(desired, AccelAir * dt * speed);
    }
```

`MoveToward` 是**向量朝目标点插值**, 会把当前速度往 `desired` 拉 ——
包括**降低**已有的高速。地面分支 (:664-672) 用的是 Quake 式投影加速
(只允许 `addSpeed > 0`, 不会减速), 两个分支的模型不一致。

**玩家会感觉到什么**: 跳出平台后往前推摇杆, 角色会**先被拽向低速**再慢慢加速。
具体算一下 (`speed=5.4, AirControl=0.30, AccelAir=2.0`):
`desired` 长度 = 5.4 × 1.0 × 0.30 = **1.62 m/s**;
每帧步进 = 2.0 × 0.0166 × 5.4 = **0.179 m/s** (60Hz)。
如果跳出时速度是 5.4 m/s 且与 desired 反向, `MoveToward` 会**主动把你减速到 1.62**。

竞技射击里这是硬伤: **从高处跳下、或者起跳后越过高台边缘, 会莫名掉速**。
CS 的空中控制是"保持动量, 只允许小幅转向", 不是"把你拉到某个低速"。

**顺带一条**: `desired` 这个局部变量在地面分支 (:665) **声明了但从未使用** ——
`float desired = wish.Normalized() * (speed * wishLen);` 后面用的是
`currentSpeed` / `addSpeed`。死变量, 编译器可能警告。

**建议改法**: 空中分支改成与地面同构的投影加速:
只允许 `addSpeed > 0` 时加速, 上限设为 `speed * wishLen * AirControl`。
这样保留动量, 只限制"能加速到多少"。

**优先级高**: 这是四类里最影响手感的参数问题。

---

### P13 — 摩擦模型让"松手到停"耗时随速度变化, 高速刹车过慢 【确认】

```
src/Player/PlayerController.cs:656-661
    if (wishLen < 0.01f)
    {
        float cur = flat.Length();
        float drop = Friction * dt * SpeedRun;
        flat = cur <= drop ? Vector3.Zero : flat.Normalized() * (cur - drop);
    }
```

`drop = 9.0 × 0.0166 × 5.4 = 0.806 m/s` 每帧, 与当前速度无关。
从 5.4 m/s 刹到 0 需要 **5.4 / 0.806 ≈ 6.7 帧 ≈ 0.11s** (60Hz)。

**玩家会感觉到什么**: 松手后角色**继续滑 ~0.1 秒**。
这在"急停开枪"时很要命 —— CF/CS 里松开方向键应该是**近乎瞬间**停住
(它们用的是 `StopSpeed` 参数, 高速时刹车远快于低速)。

数值上 0.11s 不算离谱, 但对竞技射击偏慢。**可疑**还是**确认**?
我标**确认** —— 因为这不是"数值需要调"的判断题, 而是"模型形状不对":
真实的 FPS 刹车应该是 `drop` 与当前速度成正比 (指数衰减) 或高速时更大 (线性外加分量)。
当前是**恒定斜率**, 意味着低速时刹得反而慢 (从 0.5 m/s 刹停要 0.6 帧, 但感觉上黏脚)。

**建议改法**: 加一个 `StopSpeed` 参数 (CS 风格): 若当前速度 < StopSpeed 用大摩擦瞬间停,
否则用较小的摩擦。或者把 `drop` 改成 `Friction * dt * cur + StopSpeed * dt`。

---

### P14 — 蹲下切换 0.18s 是**匀速**而不是平滑, 且蹲下速度惩罚过狠 【可疑】

```
src/Player/PlayerController.cs:580-586
    // 平滑过渡 (蹲下/起身约 0.18 秒)
    float newHeight = Mathf.MoveToward(current, targetHeight, dt * 4.0f);
```

`MoveToward` 步长 `dt * 4.0f` = 0.0664 m/帧 (60Hz)。
高度差 = `StandHeight - CrouchHeight` = 1.75 - 1.15 = 0.60m。
0.60 / 0.0664 ≈ **9 帧 ≈ 0.15s**。注释说 0.18s, 量级对得上。

**为什么标可疑而不是确认**: `MoveToward` 是**线性**的, 起止速度都是常数 ——
所以视觉上会有"突然启动、突然停止"的生硬感。
但这属于审美判断, 不是数值错误。而且 0.15s 对 CF 式快节奏来说
**已经偏慢** (CF 蹲下几乎是瞬时的)。

**真正值得改的是速度惩罚**: `SpeedCrouch = 1.7` 对 `SpeedRun = 5.4` 是 **31%**。
CS 的蹲行是 ~40%, CF 更慢。1.7 m/s 意味着蹲下后**比走路 (3.1) 还慢一半**,
玩家蹲下躲枪线时几乎无法平移调整位置。

**可达性**: 可达, 参数直接来自 `data/config_global.yaml`
(`speed_crouch: 1.7`, `speed_walk: 3.1`), 而 `ApplyGameConfig` (:285-308)
无条件覆盖 `[Export]` 默认值 —— 所以 yaml 的值就是生效值。

**建议改法**: 蹲行速度提到 2.2~2.6 m/s (比静步 3.1 慢但不至于跑不动);
高度过渡用 `SmoothStep` 或至少加个加速/减速包络。
**改配置比改代码安全** (只动 `data/config_global.yaml`)。

---

### P15 — `HitFlinchMultiplier = 0.45` 会**持续**减速, 且受击瞬间就生效 【确认】

```
src/Player/PlayerController.cs:1012-1016
    public void ApplyHitFlinch()
    {
        _flinchUntil = (float)Time.GetTicksMsec() / 1000f + HitFlinchTime;
        _flinchScale = HitFlinchMultiplier;
    }
```

```
src/Player/PlayerController.cs:626-632
    float flinch = now < _flinchUntil ? _flinchScale : 1f;
    float speed = SpeedRun;
    ...
    speed *= flinch;
```

接线确认: `src/Game/MatchRunner.cs:1189 _playerCtrl?.ApplyHitFlinch();`
(订阅 `body.Damaged`)。**可达。**

**玩家会感觉到什么**: 中弹后 0.28s 内移速直接变成 **45%** (5.4 → 2.43 m/s)。
连中 3 枪 = 0.84s 几乎跑不动。竞技射击里这会让"中弹还能拉枪反打"
这个核心操作变得不可能 —— 被压制方无法通过走位脱身。

而且这是**目标速度**的乘法, 不是加速度的折减 —— 所以减速是**立刻**的
(通过 `AddSpeed` 上限间接体现, 因为 `speed` 变小了)。
玩家会感觉"中了一枪就被按了暂停键"。

**建议改法**: 0.45 太狠。建议 0.65~0.75, 并考虑对连中做递减保护
(连续受击时不再叠加)。同样, 改 `data/config_global.yaml` 的
`hit_flinch_multiplier` 最安全。

---

## 5. 我查过但**没找到**问题的地方

按任务书要求, "查过了没有就写没有, 并说明怎么查的":

1. **"在 `process_frame` 里读、在 `physics_frame` 里消费"这种跨循环丢输入** ——
   **本文件不存在这种结构**。`grep -n "_PhysicsProcess" src/Player/PlayerController.cs`
   的 7 处命中**全是注释**, 没有方法定义; `grep -rln "class PlayerController" src/`
   只有一个文件, 没有别的 partial。所以不存在"两个循环"——
   只有**一个** (`_Process`), 而这恰恰是 P1 的问题。

   > **注意这条与项目既有文档冲突**: `PROJECT_MEMORY §8.10` 写着
   > "`PlayerController` 的移动/武器/蹲下**全在 `_PhysicsProcess` 里`",
   > 并据此得出"测试要 `await get_tree().physics_frame`"。
   > **这个前提是错的** —— 那 2/24 的残留竞态很可能就是按错前提调出来的。
   > 建议下一轮修正 §8.10。

2. **`_reloadQueued` 设了没消费** —— 唯一路径是 `cur == null` (:822), 但
   `EnsureSlots` (:342-345) 用 `??=` 保证四槽永不为 null, `SlotFor` 的越界分支
   在 `SwitchTo` 的 null 检查保护下也构造不出来。**当前不可达**, 已在 P6 说明。

3. **`_slotQueued` 消费了没清** —— `ConsumeSlot` (:219-223) 两条分支都调
   `HashSet.Remove`, 无论边沿命中还是锁存命中都会清除。暂停 (:480) 和死亡 (:500)
   各有 `Clear()`。**没有泄漏路径。**

4. **死亡期间锁存堆积 (§8.11)** —— 已修好, 见 P11。

5. **`_wheelAccum` 泄漏** —— :407-408 累积, :813-818 消费并清零, :467 暂停时清零。
   死亡期间不清零, 但 :813 的消费在 `if (!alive) return` (:802) **之后** ——
   所以**死后滚滚轮会攒着, 复活瞬间CycleSlot 跑一次**。
   滚轮是鼠标事件, 死亡时玩家一般不会滚, 而且 `CycleSlot` 只切一次槽。
   **影响可忽略**, 但为了对称性建议和 `_reloadQueued` 一起在 :497-501 清掉。
   (这条我标**可疑**, 构造不出"玩家死后滚滚轮还抱怨"的真实场景。)

6. **`SwitchTimeDefault = 0.55f`** (:92) —— 只在 :829 用作 `Camera.SetAds` 的兜底
   (`cur.Def == null` 时)。`grep -rn "SwitchTime"` 确认它**不参与切枪计时** ——
   切枪的 deploy 时长走的是 `WeaponDef.DeployTime` (`WeaponInstance.Load` :151)。
   所以这个字段名字有误导性, 但**不是缺陷**。

7. **鼠标视角在 UI 吃掉输入时不转** —— :400 走 `_UnhandledInput`, 符合设计。
   查了 `src/MapUI/TacticalMapView.cs:477` 的 `_UnhandledKeyInput`:
   它只在 `_open` 时处理, 且 `SetInputAsHandled` 会阻止后续 Unhandled ——
   **但战术大地图打开时游戏不暂停** (`InputEnabled` 不受它影响),
   所以按 M 开图期间移动/开火照跑。这是**另一个话题**, 不属于本文件, 未展开。

---

## 6. 优先级建议 (不动手, 只排序)

| # | 问题 | 玩家感受 | 优先级 | 改动风险 |
|---|---|---|---|---|
| P1 | 整个控制器在 `_Process` 而非 `_PhysicsProcess` | 移速/跳跃随帧率漂移 | **最高** | 高 (改动面大) |
| P12 | 空中控制用向量插值, 会主动掉速 | 跳下高台莫名减速 | **高** | 低 (只改一个分支) |
| P9 | 切枪/换弹被状态机拒绝时零反馈 | 切枪后按 R 吃字、点左键少一枪 | **高** | 中 (需要 HUD 配合) |
| P3 | 视线比移动方向快一帧 | 甩枪后角色往老方向跑一下 | 中 | **极低** (调一行顺序) |
| P15 | 受击减速 45% 过狠 | 中一枪像被按暂停 | 中 | **极低** (改 yaml) |
| P13 | 摩擦是恒定斜率, 松手滑 0.1s | 急停不够干净 | 中 | 低 |
| P14 | 蹲行 1.7 m/s 过慢 | 蹲下跑不动 | 低 | **极低** (改 yaml) |
| P5 | `melee`/`throw_grenade` 键零消费者 | 近战/手雷要按两次键 | 低 | 低 |
| P8 | 一帧多键切枪只第一个生效 | 连按两个切枪键会切两次 | 低 | 低 |
| P10 | 头顶无空间时无限静默蹲着 | 以为 Ctrl 失灵 | 低 | 低 |

**如果只做三件事**: P3 (一行顺序)、P15 (改 yaml)、P12 (改一个分支)。
P1 收益最大但需要单独一轮 + 重跑 flaky 测试基线。

---

## 7. 需要主智能体裁决的一处文档冲突

`PROJECT_MEMORY §8.10` 的核心前提 ——
"`PlayerController` 的移动/武器/蹲下**全在 `_PhysicsProcess` 里`"
—— **与代码不符** (本文件无任何 `_PhysicsProcess` 方法)。

这影响两件事:
1. "测试要 `await get_tree().physics_frame`" 这个结论的**理由**是错的。
   (结论本身可能仍然有效 —— 因为 `MoveAndSlide` 内部确实在物理步跑。)
2. "2/24 切枪边沿竞态未消除"这条残留, 排查方向可能一直是错的。

我**没有**改任何文档, 只是记录。