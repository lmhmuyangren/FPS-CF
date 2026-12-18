# 接上 / 清理三个配置键（grenade_cooldown、radius_damage、melee_*）

> 上游：`docs/audit_config_keys.md`（配置键盘点）+ `docs/ISSUES_LOG.md` §BX。
> 本轮做三件事：A 接上 `grenade_cooldown`；B 判定 `throw_up_angle` / `radius_damage`；
> C 核对并删除 `melee_damage` / `melee_range` / `melee_cooldown`。
> 每个键都做了负控（把 bug 放回去看断言报不报）。

---

## 0. 结论摘要

| 键 | 处置 | 结果 |
|---|---|---|
| `player.grenade_cooldown` | **接上** | 完成，负控可抓（exit 1） |
| `throwable.radius_damage` | **接上**（作为武器表缺值时的兜底） | 完成，但**负控抓不到**（见 §2.3，重要） |
| `throwable.throw_up_angle` | **不实现**，写清方案 | 按"改动必须可验证"暂缓，见 §3 |
| `player.melee_damage/range/cooldown` | **核对后删除** | 已删，武器表那条路已证明在工作 |

顺带修掉一句**假注释**（`WeaponInstance.cs` 原第 512 行）和一处
**"兜底值恰好等于配置值"的掩盖**。

---

## 1. 任务 A —— `grenade_cooldown` 接上

### 1.1 断在哪

原 `src/Combat/WeaponInstance.cs`（改前第 512 行）：

```csharp
_nextFireTime = now + 0.95f;   // grenade_cooldown 由 PlayerController 统一管, 这里兜底
```

**这句注释是假的**，而且是本轮最值得记的一点：

- `GameConfig.cs` 读了 `grenade_cooldown` → `PlayerConfig.GrenadeCooldown`；
- `PlayerController.ApplyGameConfig` 把它灌进自己的 `[Export] public float GrenadeCooldown`；
- **然后就没有然后了** —— `EnsureSlots` 给每个槽位灌了 8 个投掷物理参数
  （`ThrowSpeedMin/Max`、`GravityScale`、`Bounce`、`Friction`、`RadiusDamage`、`Mass`），
  **唯独漏了 `GrenadeCooldown`**。

也就是说注释描述的是"应该的设计"，而代码从来没实现过那一步。
更麻烦的是 `0.95f` 与配置值**恰好相同**，所以连"数字对不上"这个信号都没有。

### 1.2 怎么改的

`WeaponInstance` 新增字段，`PlayerController.EnsureSlots` 补上那一行下发：

```csharp
// WeaponInstance.cs
[Export] public float GrenadeCooldown = 0f;      // 0 = 还没人灌进来
...
float cd = GrenadeCooldown > 0f ? GrenadeCooldown : 0.95f;
_nextFireTime = now + cd;
```

```csharp
// PlayerController.cs, EnsureSlots 的 foreach 里
s.GrenadeCooldown = GrenadeCooldown;
```

**字段默认值故意是 0 而不是 0.95**，这是为了让断言能失败：

- 0 → `TryThrow` 走 0.95 兜底 → **行为与写死时代逐字节一致**（零手感风险）；
- 但 `GrenadeCooldown > 0` 就成了"到底接线了没有"的可靠信号。

如果这里也写 `0.95f`，断言只能写成 `> 0`，而那个判据在"没接线"时同样成立 ——
就是 §BZ 那条"几乎不可能失败的断言"。

---

## 2. 任务 B —— `throw_up_angle` 与 `radius_damage`

### 2.1 `throw_up_angle` —— **不实现**（方案见 §3）

判定：**机制确实压根没实现**，但**不该由我塞进去**。理由见 §3 的取舍依据。
代码里保留 `_ = throwUpAngle;` 但把注释改成事实（原来那行注释什么都没解释）。

### 2.2 `radius_damage` —— 接上，作为三级优先的第二级

原 `ThrowableProjectile.ApplyRadialDamage`：

```csharp
float radius = def.Radius > 0f ? def.Radius : 3.6f;   // 写死兜底
```

那个 `3.6f` **恰好等于** config 的 `radius_damage: 3.6`。
这是 §BS 那个形态的教科书案例：**兜底数字碰巧对，"零消费方"这个信号就被吞掉了。**

改成三级优先，并暴露成可观测属性：

```csharp
internal static float ResolveRadius(WeaponDef? def, float configRadius)
{
    if (def != null && def.Radius > 0f) return def.Radius;   // ① 武器表（逐项）
    if (configRadius > 0f) return configRadius;              // ② config 全局（本轮接上）
    return DefaultRadiusFallback;                             // ③ 3.6，仅当②也没灌进来
}
```

新增 `public float BlastRadius { get; private set; }`（Godot 可读的 float），
`ApplyRadialDamage` 改用 `BlastRadius`，不再自己重算。

**这不是"全局覆盖逐项"**：`weapons.yaml` 里 frag 是 4.6、smoke 是 4.2，
全局那个只表达"表里没填时用多少"。语义层级不同，所以是**兜底**而不是**取代**。

### 2.3 ⚠️ 这条的负控**抓不到** —— 必须记下来

按硬要求做了负控：把 `if (configRadius > 0f) return configRadius;` 整行摘掉，
重跑 `weapons.tscn` —— **exit=0，断言照样判"通畅"**。

原因：`weapons.yaml` 里 frag 和 smoke **都填了 `radius`**，
所以第②级在**当前数据下永远走不到**。断言只证明了"表优先"，没证明"config 兜底"。

**这是一个真的缺口，不是断言写错了。** 三个选项：

| 选项 | 代价 |
|---|---|
| a. 在 `weapons.yaml` 里故意删掉某个 throwable 的 `radius` | **改数据表，超出授权** |
| b. 加一个能直接调 `ResolveRadius` 的单测 | `src/Probe*/` 被 csproj 排除（§CA 实测确认），探针编不进去 |
| c. 如实记录"此分支无覆盖" | 零风险，但缺口留着 |

**本轮选 c**，并把缺口写进 §5 的遗留。
理由：a 会改变真实数据，b 需要先解决"探针无法参与编译"这个前置问题（那是另一轮的活）。
**但必须说清楚：`radius_damage` 这条链我只证明了"不会编译错、不会崩、表优先对"，
没证明"表缺值时真的会用到 config 的值"。**

> 讽刺的是：这个键之所以能死这么久，正是因为它的兜底值恰好等于配置值。
> 现在修好了，但**新的验证盲区是同一形态**——因为 frag 的表值也一直在。

---

## 3. `throw_up_angle` 的方案与取舍（**未实现**）

### 3.1 为什么不做

要让它生效，只能在 `ThrowableProjectile.Throw()` 里把方向上抬：

```csharp
// 假想实现（未采纳）
float pitch = dir.Pitched();
dir = dir.Rotated(Vector3.Right, -Mathf.DegToRad(0.22f * Mathf.Radtod));  // 语义还得再定
LinearVelocity = dir * speed;
```

三个问题：

1. **直接改所有投掷物手感**。0.22 弧度 ≈ 12.6°，在 8~19 m/s 的初速下
   落点会明显偏移，而这是**全部**投掷物一起变。
2. **headless 冒烟测试验不了"手感对不对"**。能验的只有"初速度向量变了"，
   那证明的是代码执行了，不是这个值是对的。
3. **语义本身没定**：是"在相机俯仰之上再抬"（跟枪口走），还是"恒定抬 12.6°"（绝对）？
   两种做法手感差别很大。

按本项目铁律"改动必须可验证"，塞一个无法验证的手感机制**比留个死键更糟**——
死键至少行为是已知的，改了手感机制却没人能证明它改对了。

### 3.2 建议方案（交回给人定）

1. **先定语义**：推荐"恒定上抬"（与相机俯仰解耦），因为它可复现、可写进单测；
   "跟枪口走"会让"抬多少"依赖玩家当时的视角，难以断言。
2. **做成可观测**：在 `ThrowableProjectile` 上暴露 `ThrowDirectionPitchDeg`（float），
   这样 `weapons.tscn` 能直接断言"配置 0.22 → 实际抬了 12.6°"，
   而不需要验手感。
3. **由人上手感测试定值**：0.22 是拍出来的还是调出来的，只有人扔几次才知道。
4. **在此之前**：`throw_up_angle` 保持在 yaml 里但标注"未生效"，
   或者干脆先删掉键、等方案定了再加回来 —— **两者都比现在这种
   "配了、传到了、最后 `_ =` 丢掉"的状态诚实**。

**本轮做了什么**：只把那句无解释的 `_ = throwUpAngle;` 改成了说明
"为什么故意不实现 + 下一步该谁做什么"。代码行为零变化。

---

## 4. 任务 C —— `melee_*` 三个键的清理

### 4.1 先核对，再删（没有盲删）

报告说近战实走 `weapons.yaml`。我按"有消费方 + 数值真的生效"两条逐一核对：

| config 键（已删） | weapons.yaml 的替代 | 消费点（改前核对） |
|---|---|---|
| `melee_damage: 55.0` | BR-3 `damage: 58` / KG-8 `damage: 72` | `WeaponInstance.TryMelee` → `req.BaseDamage = d.Damage` |
| `melee_range: 2.0` | BR-3 `range: 2.1` / KG-8 `range: 2.3` | `WeaponInstance.TryMelee` → `if (dist > d.Range) continue;` |
| `melee_cooldown: 0.62` | BR-3 `cooldown: 0.58` / KG-8 `cooldown: 0.80` | `WeaponInstance.TryMelee` → `_nextFireTime = now + d.Cooldown;` |

`WeaponDef.FromDef` 确实从 weapons.yaml 读这三项（`damage`/`range`/`cooldown`），
**这条路是真的在工作** —— 而且不止"读得到"，下面有运行时证据。

### 4.2 运行时证据（不是读代码看出来的）

新增三个只读观测点，让"近战参数来自武器表"可断言：

```csharp
public float MeleeDamageEffective   => Def != null && Def.IsMelee ? Def.Damage   : 0f;
public float MeleeRangeEffective    => Def != null && Def.IsMelee ? Def.Range    : 0f;
public float MeleeCooldownEffective => Def != null && Def.IsMelee ? Def.Cooldown : 0f;
```

`weapons.tscn` 实测输出：

```
[Weapons] 近战实参  伤害=58.0  距离=2.09999990463257  冷却=0.5799999833107
[Weapons] 近战参数确认来自 weapons.yaml (非旧全局单值)
```

**58 / 2.1 / 0.58 是 BR-3 的武器表值**，不是被删掉的 55 / 2.0 / 0.62。
三个数**两两都不同**，所以任何一项都能区分"走武器表"和"走旧全局值"。

### 4.3 删了什么

| 文件 | 删除内容 |
|---|---|
| `data/config_global.yaml` | `melee_damage` / `melee_range` / `melee_cooldown` 三行（换成说明注释） |
| `src/Game/GameConfig.cs` | `PlayerConfig` 的 3 个字段 + `Read()` 里 3 行读取 |
| `src/Player/PlayerController.cs` | 3 个 `[Export]` 字段 + `ApplyGameConfig` 里 3 行赋值 |

`diff` 确认 yaml 只动了这三行，**`player` 段其它键逐字节未变**。

---

## 5. 验证记录

### 5.1 build（显式查退出码，§BI）

```
export DOTNET_ROOT="C:/Users/lmh12/Desktop/studio/747/tools/dotnet10"
./tools/dotnet10/dotnet.exe build -c Debug --nologo -v q
```

- 基线（改之前）：`EXIT=0`
- 最终（改完之后）：`BUILD_EXIT=0`，0 错误

**过程中撞到两次 build 失败，都如实拦下了**：

1. `CS0426: GameConfig 中不存在类型名 PlayerConfig` —— 我把 `PlayerConfig` 当成嵌套类写了。
2. `CS0117: MathF 未包含 Lerp` —— **不是我改的文件**，是另一个智能体正在写 `AudioBus.cs`
   的半成品（§BL 同型）。等它自己改好后重跑，`md5sum` 确认那个文件已稳定。
   **我没有去动别人的文件。**

### 5.2 §CA 实测确认：探针确实不参与编译

写了个 `src/ProbeRadius/ProbeRadius.cs` 想单测 `ResolveRadius`，
`BUILD_EXIT=0` 但 `grep -a ProbeRadius IronFlow.dll` → **0 命中**。
csproj 的 `<Compile Remove="src/Probe*/**/*.cs" />` 真的生效了。
**"build 成功" ≠ "我的代码被编进去了"**，这条纪律再次成立。探针已删除。

### 5.3 两个测试都 exit=0

| 测试 | 退出码 | 关键输出 |
|---|---|---|
| `tests/SmokeTest/weapons.tscn` | **0** | 见下 |
| `tests/SmokeTest/smoke.tscn` | **0** | `[Match][自检] 全部通过` |

退出码用 `$?` 直接取（不用 grep 的退出码）。

`weapons.tscn` 新增输出：

```
[Weapons] grenade_cooldown  配置=0.94999998807907  投掷槽位=0.94999998807907
[Weapons] 投掷冷却已接上配置
[Weapons] 近战实参  伤害=58.0  距离=2.09999990463257  冷却=0.5799999833107
[Weapons] 近战参数确认来自 weapons.yaml (非旧全局单值)
[Weapons] 投掷半径 BlastRadius=4.59999990463257  (weapons.yaml frag=4.6)
[Weapons] 投掷半径确认取自 weapons.yaml
[Weapons] 武器系统验收通过
```

### 5.4 负控（三条，两条抓到、一条没抓到）

| # | 破坏方式 | 期望 | 实测 |
|---|---|---|---|
| A | 注释掉 `s.GrenadeCooldown = GrenadeCooldown;` | 报"未取配置" | **exit=1** ✅ `槽位=0.0` |
| B | `MeleeDamageEffective => 55f`（假装走旧全局值） | 报"退回全局单值" | **exit=1** ✅ |
| C | 删掉 `ResolveRadius` 里的 config 兜底行 | 报"半径不对" | **exit=0** ❌ **抓不到** |

**C 没抓到，如实记录**，原因与后续见 §2.3。

负控用的临时文件都从 `/tmp` 备份 `cp` 回来（**没用 `git checkout` / `git stash`**），
恢复后 `grep -c NEGCTRL` 全部为 0。

### 5.5 §8.7 又踩一次：GDScript 读不到 C# 的类和静态属性

第一版断言想读配置那一侧的值，连踩两个坑：

1. `IronFlow.GameSession.Instance` —— C# **静态**属性，GDScript 读不到；
2. 改成 `PlayerController` 上挂 `[Export] public Game.PlayerConfig? AppliedPlayerConfig`
   —— `PlayerConfig` 是**纯 C# 类**（不继承 GodotObject），挂 `[Export]` 也读不到，
   实测 `AppliedPlayerConfig 为 null` → 断言报错 exit=1。

**只有 float/bool 标量能被 `obj.get()` 读到。** 最终改成摊平成：

```csharp
[Export] public bool   AppliedGameConfig     { get; private set; }
[Export] public float  AppliedGrenadeCooldown { get; private set; }
```

> 这次是**运气好**：错误路径恰好让断言报了 exit=1，所以我发现了。
> 如果 `PlayerConfig` 恰好是个 GodotObject，这条断言就会**静默通过**——
> 又是一个 §BZ 形态。

---

## 6. 改了什么文件

| 文件 | 改动 |
|---|---|
| `src/Combat/WeaponInstance.cs` | 新增 `GrenadeCooldown` 字段 + `TryThrow` 用它；新增 3 个 `Melee*Effective` 观测点；**删掉那句假注释** |
| `src/Player/PlayerController.cs` | `EnsureSlots` 补 `s.GrenadeCooldown = ...`；删 3 个 melee 死字段；新增 2 个对账用标量 |
| `src/Combat/ThrowableProjectile.cs` | 新增 `BlastRadius` + `ResolveRadius` 三级优先；`throw_up_angle` 注释改成事实 |
| `src/Game/GameConfig.cs` | 删 `MeleeDamage/Range/Cooldown` 字段与读取行 |
| `data/config_global.yaml` | 删 `melee_damage/range/cooldown` 三行（`player` 段其它键未动） |
| `tests/SmokeTest/weapons.gd` | 新增 3 组断言 + `_inject_mouse` 辅助（投掷要鼠标左键，`_press_key` 只能注键盘） |

**未碰**：`MatchRunner.cs` / `UnitBody.cs` / `TeamDeathmatch.cs` / `smoke.gd` /
`IronFlow.csproj` / `unit.tscn`（按硬约束）。未 commit、未 push。

---

## 7. 遗留（交给下一轮）

1. **`radius_damage` 的 config 兜底分支无运行时覆盖**（§2.3）——
   需要能直接调 `ResolveRadius` 的单测，而这被"探针不参与编译"卡着（§5.2）。
   **建议下一轮先解决"怎么给纯 C# 静态方法写可运行的断言"**，那是多个遗留的共同前置。
2. **`throw_up_angle` 需要人上手感测试**（§3.2）。在定案前，
   yaml 里那个键应当标注"未生效"或直接删掉，不要留着让人以为改它有反应。
3. 盘点报告 §6.3 提的 `GameConfig.Bot`（14 字段零读取）本轮未处理。