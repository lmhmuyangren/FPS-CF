# 配置键消费情况盘点（2026-12-18）

> 任务：盘点 `data/config_global.yaml` 与 `data/weapons.yaml` 里**所有配置键的真实消费情况**。
> **只盘点、只报告。未修改任何源文件、未改 `data/*.yaml`、未 build、未跑 Godot、未 git 操作。**
> 唯一创建的文件是本报告。

---

## 0. 结论摘要

盘点了 **104 个配置键**（config_global.yaml 69 + weapons.yaml 35）。

| 判定 | 数量 | 说明 |
|---|---|---|
| **确认死键** | **8** | 配了、且要么零消费方，要么被 `_ = x;` 显式丢弃 |
| **半死键（只影响显示不影响玩法）** | **2** | `max_health` / `max_armor` |
| **确认在用** | 94 | 见 §3 表 |

**8 个确认死键**（按严重度排序，每条给"该删还是该接上"）：

| # | 键 | 判定 | 依据一句话 |
|---|---|---|---|
| 1 | `player.respawn_delay_team` | **该删** | 复活已收敛到模式层，两个消费方都被删干净了 |
| 2 | `player.respawn_delay_bomb` | **该删** | 从来没被 `GameConfig` 读过，连字段都没有 |
| 3 | `weapons.yaml: backstab_mult` | **该接上** | 管线里写死 `*= 2.2f`，而配的是 2.4 / 2.0 —— **值都不一样** |
| 4 | `throwable.throw_up_angle` | **该接上** | 一路传到 `Configure` 然后被 `_ = throwUpAngle;` 丢掉 |
| 5 | `throwable.radius_damage` | **该接上** | 同上，被 `_ = radiusDamage;` 丢掉；实际半径用的是**武器表**的 `radius` |
| 6 | `player.grenade_cooldown` | **该接上** | `WeaponInstance` 写死 `0.95f`，注释还说"由 PlayerController 统一管"——**那句注释是假的** |
| 7 | `player.melee_damage` / `melee_range` / `melee_cooldown`（3 个键） | **该删** | 近战走 `weapons.yaml` 的 `damage`/`range`/`cooldown`，这套是并行的旧参数 |
| 8 | `bot.fov_deg` | **该接上**（但数值恰好相同，所以看不出来） | 整个 `GameConfig.Bot` 类**全仓库零读取** |

**另有 2 个半死键**：`max_health` / `max_armor` 只喂 HUD，**不喂单位本体**（§5）。

---

## 1. 方法：为什么必须 grep 两次

本轮的教训（§BJ 已记，此处按任务要求执行）：

```bash
# ① 标识符消费方
grep -rn "RespawnDelayTeam" src/

# ② 字符串字面量消费方 —— 只搜①会漏
grep -rn '"respawn_delay_team"' src/
```

实际执行时还加了**第三类**，这是本轮的主要发现来源：

```bash
# ③ 字段声明了、也赋值了，但下游被显式丢弃
grep -rn "_ = throwUpAngle\|_ = radiusDamage" src/
```

**"配了参数"不等于"参数生效"有三种形态**，本轮全撞上了：

| 形态 | 例子 | 编译期能发现吗 |
|---|---|---|
| A. 配了、`GameConfig` 读了、零消费方 | `respawn_delay_team` | 否 |
| B. 配了、读进 `[Export]` 字段、下游从不读那个字段 | `melee_damage` | 否 |
| C. **一路正确传递，最后 `_ = x;` 丢掉** | `throw_up_angle` | 否，而且看起来"接上了" |

形态 C 最隐蔽：调用链每一跳都有真实代码，`grep` 键名能命中 4 个文件，
**只有最后那一句 `_ =` 暴露真相**。

---

## 2. 死键逐条判定

### 2.1 `player.respawn_delay_team` —— 确认死键，**该删**

`data/config_global.yaml:11`

```yaml
  respawn_delay_team: 3.0         # 团队竞技复活等待
```

**两类 grep 的结果（收敛前 vs 收敛后）：**

| | 标识符消费方 | 字面量消费方 |
|---|---|---|
| 收敛前（§BJ 记录） | `MatchRunner.cs` `TickLocalRespawn` | `BotBrain.cs` `ReadConfig` |
| **现在** | **0** | **0** |

当前全仓库命中，**只剩注释与 `GameConfig` 自己的读写**：

```
src/Game/GameConfig.cs:86:        public float RespawnDelayTeam = 3f;
src/Game/GameConfig.cs:120:            RespawnDelayTeam = F(d, "respawn_delay_team", RespawnDelayTeam);
src/AI/BotBrain.cs:302:            // respawn_delay_team 不再在这里读 —— 复活延迟的唯一来源是
src/AI/BotBrain.cs:303:            // 模式层的 match.tdm_respawn_delay (复活已收敛到模式层)。
```

`BotBrain.cs` 那个字面量消费方**已经被上一轮删掉了**（`fix_respawn.md` §1 明确写了
"删除死成员：`_respawnDelay` 字段、`ReadConfig` 里 `respawn_delay_team` 直读"），
所以现在是"比收敛前更死"——连注释下面那段 `if (player != null)` 都只剩 `speed_run`/`speed_walk`。

**判定：该删。** 依据：
- 复活延迟的**唯一**生效来源是 `match.tdm_respawn_delay`
  （`src/Modes/TeamDeathmatch.cs:42` `private float RespawnDelay => MathF.Max(0f, Cfg.Match.TdmRespawnDelay);`）；
- 两个旧消费方是"三套并行复活链"的产物，链已删，键随之无意义；
- 留着的具体危害：yaml 注释写"团队竞技复活等待"，
  调参的人会以为改这里能改复活速度，**改了没反应**，然后去怀疑别的地方。

> 附带一条：`GameConfig.PlayerConfig.RespawnDelayTeam`（`GameConfig.cs:86` / `:120`）
> 也该跟着删，否则就是 §BD 说的"读了没人用的死字段"。

---

### 2.2 `player.respawn_delay_bomb` —— 确认死键，**该删**

`data/config_global.yaml:12`

```yaml
  respawn_delay_bomb: -1.0        # -1 = 本回合不再复活
```

```
$ grep -rn "respawn_delay_bomb\|RespawnDelayBomb" src/ --include=*.cs
（零命中）
```

**这个键比 §BJ 记的还死**：`PlayerConfig` 里**根本没有对应字段** ——
`GameConfig.cs` 的 `Read()` 从没读过它。它不是"读了没人用"，是"压根没读"。

爆破模式"回合内不复活"现在由**模式层不入队**表达
（`fix_respawn.md` §1：不再靠 `ModeId == "demolition"` 硬编码）。

**判定：该删。** 依据：零消费方 + 语义已被"爆破不入队"取代 +
`-1` 这个哨兵值如果哪天真被接上，还得再写一遍"小于 0 就不入队"的分支。

---

### 2.3 `weapons.yaml: backstab_mult` —— 确认死键，**该接上**（这条最该修）

`data/weapons.yaml:260` / `:274`

```yaml
  BR-3 断齿 / BREAKEDGE-3:
    backstab_mult: 2.4
  KG-8 撬棍 / KROWBAR-8:
    backstab_mult: 2.0
```

**读是读了**（`src/Core/WeaponDef.cs:164`）：

```csharp
BackstabMult = (float)MapLoader.NumOf(d, "backstab_mult", 2),
```

**但全仓库对 `WeaponDef.BackstabMult` 零消费方** —— 只有声明处和赋值处两行命中。

真正生效的是 `DamagePipeline.Apply` 里的**硬编码**（`src/Combat/UnitBody.cs:92`）：

```csharp
float dmg = req.BaseDamage;
if (req.Headshot) dmg *= HeadshotMultOf(req.WeaponId);
if (req.Backstab) dmg *= 2.2f;          // ← 写死，且与配置值不符
```

对比 `HeadshotMult`：它**走的是数据表**（`UnitBody.cs:107-111` 的 `HeadshotMultOf`
按 `weaponId` 查 `GameConfig.Current.Weapons`）。
**背刺倍率没有对应的 `BackstabMultOf`。**

**判定：该接上，不是该删。** 依据：
1. 配了两个**不同**的值（2.4 / 2.0），说明设计意图是"轻刀背刺更狠、重刀更平缓"，
   而不是"所有近战一刀切 2.2"；
2. 同一函数里的 `HeadshotMult` 已经是数据表驱动 —— **补 `BackstabMultOf` 有现成范式**；
3. 这不是"功能被别处取代"：没有任何别处定义了背刺倍率，只有那个 2.2 的魔数。

**注意**：这是**数值现在就错**的一类，不是"配了没生效但生效值碰巧一样"。
把 `backstab_mult` 改成 5.0 不会有任何变化。

---

### 2.4 `throwable.throw_up_angle` —— 确认死键（形态 C），**该接上**

`data/config_global.yaml:56`

```yaml
  throw_up_angle: 0.22
```

**传递链每一跳都有真实代码**（这就是它骗过了 grep 的原因）：

```
GameConfig.cs:182      ThrowUpAngle = PlayerConfig.F(d, "throw_up_angle", ThrowUpAngle);
PlayerController.cs:339    ThrowUpAngle = t.ThrowUpAngle;
PlayerController.cs:379    s.ThrowUpAngle = ThrowUpAngle;        // → 槽位
WeaponInstance.cs:571      throwUpAngle: ThrowUpAngle,           // → 投掷物
```

**终点被丢弃**（`src/Combat/ThrowableProjectile.cs:90`）：

```csharp
_ = cookMax;        // 烹饪上限由 WeaponInstance 控制蓄力时长, 这里不重复限制
_ = throwSpeedMin;
_ = throwSpeedMax;
_ = throwUpAngle;
_ = radiusDamage;
```

四行 `_ =` 里 `cookMax` / `throwSpeedMin` / `throwSpeedMax` **是安全的丢弃**
（调用方 `WeaponInstance.cs:562-563` 自己用了它们：`charge = _cookTime / _cookMax`、
`speed = Mathf.Lerp(ThrowSpeedMin, ThrowSpeedMax, charge)`）——
那三个键**是活的**，只是消费点在调用方而不在投掷物里。

但 `throwUpAngle` 与 `radiusDamage` **在调用方也没被用**：
`WeaponInstance` 只是把它们当参数转发进来，转发完就没了。

**判定：该接上。** 依据：`Throw(dir, speed)` 只用 `dir`，
抛射物没有任何"上抬"分量 —— 也就是说**这个机制压根没实现**，
不是"实现被别处取代"。要么实现它，要么从 yaml 删。
**不能保持现状**：现状是"配了 0.22 弧度，扔出去是 0 弧度"，
而 yaml 头部注释把它列在"所有数值均可直接改表调参"的承诺里。

---

### 2.5 `throwable.radius_damage` —— 确认死键（形态 C），**该接上，且与 `radius` 打架**

`data/config_global.yaml:60`

```yaml
  radius_damage: 3.6
```

传递链与 2.4 完全同型（`GameConfig.cs:186` → `PlayerController.cs:343/:383`
→ `WeaponInstance.cs:575`），终点同样被 `ThrowableProjectile.cs:91` 的
`_ = radiusDamage;` 丢掉。

**实际生效的是武器表里的 `radius`**（`src/Combat/ThrowableProjectile.cs:225`）：

```csharp
float radius = def.Radius > 0f ? def.Radius : 3.6f;      // def = 武器表那一项
```

注意那个 `: 3.6f` 兜底值 —— **它等于 `radius_damage` 的配置值**。
这正是 §BS 说的"兜底逻辑越好用，越没人去接真正的数据源"：
因为兜底数字碰巧对，"零消费方"这个信号被吞掉了。

**判定：该接上（或明确删掉）。** 依据：
- `weapons.yaml` 的 `radius` 是**每颗手雷各自**的（frag 4.6 / smoke 4.2），
  `config_global.yaml` 的 `radius_damage` 是**全局**的 —— 两者语义层级不同，
  不该二选一，但现状是"全局那个完全无效"；
- **该删的说法不成立**：没有任何别处表达"全局投掷伤害半径默认值"，
  `3.6f` 只是硬编码兜底。

---

### 2.6 `player.grenade_cooldown` —— 确认死键，**该接上**（注释在说谎）

`data/config_global.yaml:43`

```yaml
  grenade_cooldown: 0.95
```

- `GameConfig.cs:109/:143` 读了；
- `PlayerController.cs:328` 灌进 `[Export]` 字段；
- **`PlayerController.cs` 里再没有任何一处读它**（`grep -rn "GrenadeCooldown" src/`
  只有上面 4 行命中，全是声明与赋值）。

真正生效的是 `WeaponInstance` 里的**写死值**（`src/Combat/WeaponInstance.cs:512`）：

```csharp
_nextFireTime = now + 0.95f;   // grenade_cooldown 由 PlayerController 统一管, 这里兜底
```

**这条注释是假的**：`PlayerController` **从来没有**统一管过投掷冷却。
而且 `0.95f` 与配置值恰好相同，所以"改了没反应"之外还多了一层掩盖 ——
连数值对不上都发现不了。

**判定：该接上。** 依据：
1. 注释已经**声明了意图**（"由 PlayerController 统一管"），是断链而不是设计取舍；
2. 这是 §AQ/§AY/§BD/§BJ 的同型缺陷：值算得出、读得到，就是没接到该接的地方。

---

### 2.7 `player.melee_damage` / `melee_range` / `melee_cooldown` —— 3 个确认死键，**该删**

`data/config_global.yaml:40-42`

```yaml
  melee_damage: 55.0
  melee_range: 2.0
  melee_cooldown: 0.62
```

三个键都只走到 `PlayerController.cs:325-327` 的赋值就断了：

```csharp
MeleeDamage = p.MeleeDamage;
MeleeRange = p.MeleeRange;
MeleeCooldown = p.MeleeCooldown;
```

**近战实际走的是 `weapons.yaml` 的 `melee:` 段**：

| config 键 | 实际生效的 weapons.yaml 键 | 消费点 |
|---|---|---|
| `melee_damage: 55.0` | `BR-3 damage: 58` / `KG-8 damage: 72` | `WeaponInstance.cs:462` `best.ApplyDamage(d.Damage, ...)` |
| `melee_range: 2.0` | `BR-3 range: 2.1` / `KG-8 range: 2.3` | `WeaponInstance.cs:431` `if (dist > d.Range) continue;` |
| `melee_cooldown: 0.62` | `BR-3 cooldown: 0.58` / `KG-8 cooldown: 0.80` | `WeaponInstance.cs:408` `_nextFireTime = now + d.Cooldown;` |

**判定：该删（不是该接上）。** 依据：
1. **功能确实被别处取代了** —— 武器表有按武器区分的近战参数，比全局单值更细；
2. 两套值**已经不一致**（55 vs 58/72，2.0 vs 2.1/2.3，0.62 vs 0.58/0.80），
   说明武器表是后加的、config 那套是被淘汰的旧版；
3. 接上反而会**倒退**：全局单值会覆盖掉"撬棍比断齿慢但更痛"这个区分。

> 与 2.3/2.6 的区别就在这里：**判"该删还是该接上"要看有没有更细的实现取代了它。**
> `backstab_mult` 没有取代者（只有一个魔数），所以该接上；
> `melee_*` 有取代者（武器表逐项），所以该删。

---

### 2.8 `bot.fov_deg` —— 确认死键，**该接上（当前数值恰好相同，所以从未暴露）**

`data/config_global.yaml:110`

```yaml
  fov_deg: 130.0
```

**两条链都断：**

① 强类型链：`GameConfig.cs:292` 读了 → `BotConfig.FovDeg` 字段，
但**整个 `GameConfig.Bot` 全仓库零读取**：

```
$ grep -rn "\.Bot\b\|cfg\.Bot" src/ --include=*.cs
src/Game/GameConfig.cs:61:            cfg.Bot.Read(MapLoader.ChildDict(root, "bot"));
（只有写入，没有读取）
```

`BotConfig` 那 14 个字段（`TickThink` / `ReactionMin` / ... / `HeadshotChance`）
**全部零消费方** —— 但**这不构成死键**，因为下面第②条。

② 字面量链（`GameConfig.cs:34-36` 的注释明确说了下游该这么读）：
`src/Game/MatchRunner.cs:1413` 把 `BotRaw` 交给 `BotBrain`，
`BotBrain.ReadConfig`（`src/AI/BotBrain.cs:270-295`）按字面量逐个读：

```csharp
_tickThink       = Num(bot, "tick_think", _tickThink);
_reactionMin     = Num(bot, "reaction_time_min", _reactionMin);
...
_headshotChance  = Num(bot, "headshot_chance", _headshotChance);
```

**`fov_deg` 不在这个列表里。** `BotBrain` 用的是自己的字段默认值
（`src/AI/BotBrain.cs:163`）：

```csharp
private float _fovRad = Godot.Mathf.DegToRad(130.0f);
```

全仓库对 `_fovRad` **只有这一处赋值**（声明），
它被喂给感知层（`BotBrain.cs:253` `Perception.FovDeg = DegToRad...` 的反向），
但**从来没有从配置读过**。

**判定：该接上。** 依据：
- `bot:` 段其余 13 个键**都**在 `ReadConfig` 里按字面量读了，
  `fov_deg` 是**唯一漏掉的那个** —— 这是遗漏，不是设计；
- `BotPerception.cs:114` 的注释写着"config: bot.fov_deg"，
  **意图明确，只是没接线**；
- 数值恰好都是 130，所以"改配置没反应"这件事从未被发现。

> **顺带一条更严重的观察**：`GameConfig.Bot`（整个 `BotConfig` 类，14 个字段）
> 是**纯冗余**的 —— 它读了配置、但没有任何人读它，机器人走的是 `BotRaw` 字面量链。
> 这不是配置键死键（键通过 `BotRaw` 活着），但**代码层是一份死副本**。
> 建议下一轮单独处理：要么删 `BotConfig` 类，要么让 `BotBrain` 改走强类型。

---

## 3. 全键消费表

图例：`在用` = 有真实消费方；`死键` = 确认无消费方；`多消费方` = ≥2 处；
`默认值兜底` = 只在主路径缺值时才用到；`半死` = 只影响显示，不影响玩法。

### 3.1 `data/config_global.yaml` — `player:` 段

| 配置键 | yaml 行 | 标识符消费方 | 字面量消费方 | 判定 |
|---|---|---|---|---|
| `max_health` | 8 | `src/UI/HudRoot.cs:151` | — | **半死**（见 §5） |
| `max_armor` | 9 | `src/UI/HudRoot.cs:152` | — | **半死**（见 §5） |
| `armor_cap_per_hit` | 10 | `src/Game/MatchRunner.cs:1060` → `DamagePipeline.ArmorCapPerHit` → `UnitBody.cs:97` | — | 在用 |
| `respawn_delay_team` | 11 | `GameConfig.cs:86/:120`（只读写，无下游） | **无**（`BotBrain` 那处已删） | **死键** |
| `respawn_delay_bomb` | 12 | **无**（连字段都没有） | **无** | **死键** |
| `speed_run` | 15 | `PlayerController.cs:306` | `BotBrain.cs:300` | 多消费方 |
| `speed_walk` | 16 | `PlayerController.cs:307` | `BotBrain.cs:301` | 多消费方 |
| `speed_crouch` | 17 | `PlayerController.cs:308` → `:692` | — | 在用 |
| `speed_air_control` | 18 | `PlayerController.cs:309` → `:787` | — | 在用 |
| `accel_ground` | 19 | `PlayerController.cs:310` → `:732/:759` | — | 在用 |
| `accel_air` | 20 | `PlayerController.cs:311` → `:789` | — | 在用 |
| `friction` | 21 | `PlayerController.cs:312` → `:721` | — | 在用 |
| `hit_flinch_multiplier` | 22 | `PlayerController.cs:313` → `:1158` → `:688` | — | 在用（§AZ 已修） |
| `hit_flinch_time` | 23 | `PlayerController.cs:314` → `:1157` | — | 在用（§AZ 已修） |
| `jump_velocity` | 24 | `PlayerController.cs:315` | — | 在用 |
| `crouch_height` | 25 | `PlayerController.cs:316` → `:639/:668/:672` | — | 在用 |
| `stand_height` | 26 | `PlayerController.cs:317` → `:352/:355/:639/:672` | — | 多消费方 |
| `eye_height` | 27 | `PlayerController.cs:318` → `:1114` → `PlayerCamera.cs:27` | — | 在用 |
| `eye_height_crouch` | 28 | `PlayerController.cs:319` → `:1114` | — | 在用 |
| `step_speed_threshold` | 29 | `PlayerController.cs:320` → `:848` | — | 在用（**机器人侧未接**，见 §4.2） |
| `radius` | 32 | `PlayerController.cs:321` → `:352` | — | 在用 |
| `fov` | 35 | `PlayerCamera.cs:103/:135`、`RadarView.cs:272`、`TacticalMapView.cs:197`、`SettingsPanel.cs:66` | — | 多消费方 |
| `ads_fov` | 36 | `PlayerCamera.cs:104/:136` | — | 在用 |
| `mouse_sensitivity_default` | 37 | `PlayerController.cs:324` → `PlayerCamera.cs:98`、`SettingsPanel.cs:62` | — | 多消费方 |
| `melee_damage` | 40 | `PlayerController.cs:325`（**终点**） | — | **死键** |
| `melee_range` | 41 | `PlayerController.cs:326`（**终点**） | — | **死键** |
| `melee_cooldown` | 42 | `PlayerController.cs:327`（**终点**） | — | **死键** |
| `grenade_cooldown` | 43 | `PlayerController.cs:328`（**终点**） | — | **死键** |
| `switch_time_default` | 44 | `PlayerController.cs:329` → `:941` | — | 在用 |
| `health_regen_delay` | 47 | `MatchMode.cs:505/:506` | — | 在用（§BD 已修） |
| `health_regen_rate` | 48 | `MatchMode.cs:509`、`TeamDeathmatch.cs:158` | — | 多消费方 |

### 3.2 `data/config_global.yaml` — `throwable:` 段

| 配置键 | yaml 行 | 标识符消费方 | 字面量消费方 | 判定 |
|---|---|---|---|---|
| `fuse` | 52 | `PlayerController.cs:335`（**死字段**，`ThrowableFuse` 无下游）；真实路径 `WeaponInstance.cs:567` 传的是**武器表** `d.Fuse` | — | **默认值兜底**（`ThrowableProjectile.cs:74` 的 `def.Fuse > 0f ? def.Fuse : fuse`；武器表恒有值 ⇒ 实际走不到） |
| `cook_max` | 53 | `PlayerController.cs:336` → `:986` → `WeaponInstance.cs:529/:562` | — | 在用 |
| `throw_speed_min` | 54 | `PlayerController.cs:337` → `:377` → `WeaponInstance.cs:563` | — | 在用 |
| `throw_speed_max` | 55 | `PlayerController.cs:338` → `:378` → `WeaponInstance.cs:563` | — | 在用 |
| `throw_up_angle` | 56 | `PlayerController.cs:339/:379` → `WeaponInstance.cs:571` → `ThrowableProjectile.cs:90` **`_ =` 丢弃** | — | **死键** |
| `gravity_scale` | 57 | `PlayerController.cs:340/:380` → `WeaponInstance.cs:572` → `ThrowableProjectile.cs:78`（Godot `RigidBody3D.GravityScale`，引擎自己用） | — | 在用 |
| `bounce_damping` | 58 | `→ WeaponInstance.cs:573` → `ThrowableProjectile.cs:83` `PhysicsMaterialOverride.Bounce` | — | 在用 |
| `friction` | 59 | `→ WeaponInstance.cs:574` → `ThrowableProjectile.cs:84` | — | 在用 |
| `radius_damage` | 60 | `PlayerController.cs:343/:383` → `WeaponInstance.cs:575` → `ThrowableProjectile.cs:91` **`_ =` 丢弃** | — | **死键** |
| `body_physics_mass` | 61 | `→ WeaponInstance.cs:576` → `ThrowableProjectile.cs:79` `Mass` | — | 在用 |

### 3.3 `data/config_global.yaml` — `bomb:` / `match:` / `teams:` / `scoring:` 段

**这 24 个键全部在用**，无死键。消费点集中在 `src/Modes/Demolition.cs` 与 `src/Modes/TeamDeathmatch.cs`
的只读属性（一行一个，格式统一）：

| 键 | 消费点 |
|---|---|
| `bomb.plant_hold_time` | `Demolition.cs:77` `PlantHold` |
| `bomb.defuse_hold_time` | `Demolition.cs:71` `DefuseHold` |
| `bomb.defuse_hold_time_kit` | `Demolition.cs:74` `DefuseHoldKit` |
| `bomb.plant_interrupt_damage` | `Demolition.cs:80` `PlantInterrupt` |
| `bomb.defuse_interrupt_damage` | `Demolition.cs:83` `DefuseInterrupt` |
| `bomb.explosion_radius` | `Demolition.cs:86` `BlastRadius` |
| `bomb.explosion_damage_max` | `Demolition.cs:89` `BlastDamage` |
| `bomb.explosion_delay_after_plant` | `Demolition.cs:66-67` `FuseTime` |
| `match.tdm_score_limit` | `TeamDeathmatch.cs:31` |
| `match.tdm_time_limit` | `TeamDeathmatch.cs:34` |
| `match.tdm_respawn_delay` | `TeamDeathmatch.cs:42`（**复活延迟的唯一来源**） |
| `match.bomb_round_time` | `Demolition.cs:60` |
| `match.bomb_defuse_time` | `Demolition.cs:63` |
| `match.bomb_round_prep` | `Demolition.cs:54` |
| `match.bomb_rounds_to_win` | `Demolition.cs:92` → `:514/:521` |
| `match.bomb_sideswap_round` | `Demolition.cs:95` → `:209` |
| `match.bomb_freeze_time` | `Demolition.cs:57` |
| `teams.red` / `teams.blue` | `MatchMode.cs:946` `TeamLabel` |
| `scoring.kill` / `headshot_kill` | `TeamDeathmatch.cs:40/:43` |
| `scoring.plant` / `defuse` | `Demolition.cs:1095/:1130` |
| `scoring.round_win_elimination` | `Demolition.cs:1143/:1369/:1375`（多消费方） |
| `scoring.round_win_bomb` | `Demolition.cs:1172` |
| `scoring.round_win_time` | `Demolition.cs:472` |

### 3.4 `data/config_global.yaml` — `bot:` 段

**14 个键全部"在用"，但用的是字面量链（`BotRaw` → `BotBrain.ReadConfig`），
不是强类型链（`GameConfig.Bot`）。** `GameConfig.Bot` 的 14 个字段零消费方（§2.8）。

| 键 | 字面量消费方（`BotBrain.cs`） | 强类型消费方 |
|---|---|---|
| `tick_think` | `:270` → `_thinkTimer` | 无 |
| `reaction_time_min` / `_max` | `:271` / `:272` → `TickAlert:854` | 无 |
| `aim_turn_speed` | `:273` → `TickMovement:1252` | 无 |
| `aim_error_deg` | `:274` → `ApplyAimError:1352` | 无 |
| `burst_pause_min` / `_max` | `:275` / `:276` → `TickCombat:1336` | 无 |
| `preferred_range` | `:277` → `TickEngage:917` 等 | 无 |
| `hear_range` | `:278` → `Perception.HearRange`（`:254`） | 无 |
| `sight_range` | `:279` → `Perception.SightRange`（`:252`） | 无 |
| `fov_deg` | **不在 `ReadConfig` 里** → 用 `_fovRad` 硬编码 130°（`:163`） | 无 |
| `strafe_change_interval` | `:283-295`（数组单独解析） → `TickMovement:1222` | 无 |
| `headshot_chance` | `:280` → `AimPoint:1347` | 无 |

### 3.5 `data/weapons.yaml`

**35 个键里 34 个在用，1 个死键。** 消费点几乎全在 `src/Combat/WeaponInstance.cs`。

| 键 | 消费点（文件:行） | 判定 |
|---|---|---|
| `slot` / `display_name` / `class` | `WeaponDef.cs:133-135`；`Slot` 用于 `IsGun`/`IsMelee`/`IsThrowable` 判定，`class` 用于 `FirstOfClass` | 在用 |
| `damage` | `WeaponInstance.cs:462`、`HitscanResolver.cs:268/:302` | 在用 |
| `rpm` | 只经 `WeaponDef.Interval`（`:64` `60f/Rpm`）→ `WeaponInstance.cs:255` | 在用（间接） |
| `mag` / `reserve` / `max_reserve` | `WeaponInstance.cs:136-143`、`MagSize`(`:55`)、`MaxReserve`(`:54`) | 在用 |
| `penetration` | `HitscanResolver.cs:318` | 在用 |
| `headshot_mult` | `UnitBody.cs:111` `HeadshotMultOf` | 在用 |
| **`backstab_mult`** | **零消费方** —— 管线用 `UnitBody.cs:92` 写死的 `2.2f` | **死键** |
| `recoil_v` / `recoil_h` / `recoil_recovery` | `RecoilModel.cs:70/:72/:112`（+ `:87` 限幅） | 在用 |
| `spread_base` / `spread_move` / `spread_add_per_shot` / `spread_max` / `spread_recovery` / `move_penalty` | `WeaponInstance.cs:638-664`、`:151/:827` | 在用 |
| `reload_tactical` / `reload_empty` | `WeaponInstance.cs:600/:794` | 在用 |
| `ads_time` | `PlayerController.cs:941` | 在用 |
| `deploy_time` | `WeaponInstance.cs:148` → `_deployEndTime`(`:149/:178`) | 在用（§AY 已修） |
| `fire_mode` / `bolt_time` | `WeaponInstance.cs:223/:291/:294`、`PlayerController.cs:945` | 在用 |
| `tracer_every` / `muzzle_flash_scale` | `WeaponInstance.cs:287` / `:711` | 在用 |
| `falloff` | `WeaponDef.DamageAt`(`:66-76`) ← `HitscanResolver.cs:268/:302/:351`；`WeaponInstance.cs:391` 另用于最大射程 | 在用 |
| `sound_set` | `AudioBus.cs:729`、`AudioSynth.cs:216` | 在用 |
| `range`（近战） | `WeaponInstance.cs:431/:470` | 在用 |
| `swing_time` | `WeaponInstance.cs:407/:511/:803` | 在用 |
| `cooldown`（近战） | `WeaponInstance.cs:408` | 在用 |
| `damage_max` / `damage_min`（投掷） | `ThrowableProjectile.cs:226/:227` | 在用 |
| `radius`（投掷） | `ThrowableProjectile.cs:225/:272` | 在用 |
| `fuse`（投掷） | `ThrowableProjectile.cs:74`（主路径） | 在用 |
| `grenades_per_round` | `WeaponInstance.cs:145` `_throwCount` | 在用 |
| `throw_speed`（投掷武器系数） | `WeaponInstance.cs:561` | 在用 |
| `penalty_teammate` | `ThrowableProjectile.cs:246` | 在用 |
| `smoke_duration` / `smoke_grow_time` / `smoke_fade_time` | `ThrowableProjectile.cs:274/:273/:275` | 在用 |

---

## 4. 两条"不是死键，但值得记一笔"的观察

### 4.1 `GameConfig.Bot`（整个 `BotConfig` 类）是纯冗余副本

`src/Game/GameConfig.cs:262-308` 定义了 14 个字段并在 `:61` 读满，
但 `grep -rn "\.Bot\b\|cfg\.Bot" src/` **只有写入没有读取**。
机器人走的是 `GameConfig.BotRaw`（`GameConfig.cs:43/:66`）
→ `MatchRunner.cs:1413` → `BotBrain.Configure` → `ReadConfig` 按字面量逐个读。

`GameConfig.cs:34-36` 的注释已经把这个设计说清楚了（"BotBrain 这类下游模块想自己按 key 读取"），
所以这是**有意的双轨**，不是 bug。但双轨的代价就是 `fov_deg` 那个漏读
（§2.8）—— **一条轨漏一个键，没人会发现**，因为另一条轨看起来是满的。

### 4.2 `player.step_speed_threshold` 对机器人无效

键本身是活的（`PlayerController.cs:848`）。但机器人侧
`BotBrain.cs:213` 用的是硬编码：

```csharp
private float _stepSpeedThreshold = 2.2f;   // config: player.step_speed_threshold
```

`ReadConfig` 的 `if (player != null)` 分支（`BotBrain.cs:298-305`）只读了
`speed_run` / `speed_walk` 两个键。注释写着 config 来源，**实际没有接线**。
与 §2.8 同型，严重度低（数值恰好相同）。

---

## 5. 两个半死键：`max_health` / `max_armor` 只喂 HUD，不喂单位

**这不是"死键"，是"分裂键"—— 比死键更危险，因为改配置会产生不一致而不是无变化。**

`data/config_global.yaml:8-9`：

```yaml
  max_health: 100.0
  max_armor: 100.0
```

**消费方只有 HUD 一个**（`src/UI/HudRoot.cs:151-153`）：

```csharp
_maxHealth = cfg.Player.MaxHealth > 0f ? cfg.Player.MaxHealth : 100f;
_maxArmor  = cfg.Player.MaxArmor  > 0f ? cfg.Player.MaxArmor  : 100f;
_health = _maxHealth;
_armor  = _maxArmor;
```

**单位本体的上限走的是另一条路**（`src/Combat/UnitBody.cs:128-129`）：

```csharp
[Export] public float MaxHealth = 100f;
[Export] public float MaxArmor = 100f;
```

```
$ grep -rn "MaxHealth *=" src/ --include=*.cs
src/Combat/UnitBody.cs:128:        [Export] public float MaxHealth = 100f;    ← [Export] 默认值
src/Game/GameConfig.cs:83:        public float MaxHealth = 100f;              ← config 字段
src/Game/GameConfig.cs:117:            MaxHealth = F(d, "max_health", MaxHealth);
```

**没有任何一处把 `cfg.Player.MaxHealth` 赋给 `UnitBody.MaxHealth`**
（`scenes/` 与 `tests/` 里也没有）。`UnitBody.ApplyDamage` / `SetHealth` / `Intel` 全用 `[Export]` 那个。

**后果**：把 `max_health` 从 100 改成 150 ——
- HUD 血条上限变成 150，初始显示 `150/150`；
- 单位的真实血量**还是 100**，`ApplyRegen` 里 `u.Health >= u.MaxHealth` 立刻成立；
- 于是 HUD 永远显示 `100/150`，血条**永久停在 67%**，且**永远不回血**（判定"已满"用的是 100）。

**判定：该接上。** 依据：这是**断链**而不是"被取代"——
`UnitBody` 的上限本来就该由配置驱动（它是唯一的血量真源，
`MatchRunner.cs:2028` 喂 HUD 用的正是 `body.MaxHealth`，
所以 `FeedHud` 那条路已经是**正确**的数据源，
只有 `HudRoot._Ready` 那次初始化走了 config —— **同一个值有两个来源**）。

> 这与 §BS（`SetMagSize` 零调用方 + 靠推断兜底）是同一形态：
> **"看起来一直有值"掩盖了"两个来源不一致"。**
> 修法方向应该是"删掉 `HudRoot` 那次 config 读，只保留 `body.MaxHealth`"
> （即让 `FeedHud` 成为唯一来源），而不是给 `UnitBody` 补赋值 ——
> 因为 `UnitBody.MaxHealth` 才是玩法真源。
> **但本轮禁改，仅记录。**

---

## 6. 判定汇总表

### 6.1 该删的（功能已被别处取代）

| 键 | 取代者 | 依据 |
|---|---|---|
| `player.respawn_delay_team` | `match.tdm_respawn_delay` | 复活已收敛到模式层，两个旧消费方都已删 |
| `player.respawn_delay_bomb` | "爆破不入队"（模式层） | 零消费方，连 `GameConfig` 字段都没有 |
| `player.melee_damage` | `weapons.yaml: melee.damage` | 武器表逐项（58/72）比全局单值（55）更细 |
| `player.melee_range` | `weapons.yaml: melee.range` | 同上（2.1/2.3） |
| `player.melee_cooldown` | `weapons.yaml: melee.cooldown` | 同上（0.58/0.80） |

### 6.2 该接上的（功能本该生效但断链了）

| 键 | 断在哪 | 优先级 |
|---|---|---|
| `weapons.yaml: backstab_mult` | `UnitBody.cs:92` 写死 `2.2f`，**且与配置值不符** | **高** —— 数值现在就错，有 `HeadshotMultOf` 现成范式 |
| `player.grenade_cooldown` | `WeaponInstance.cs:512` 写死 `0.95f`，注释谎称"由 PlayerController 统一管" | **高** —— 注释已声明意图，是明确断链 |
| `max_health` / `max_armor` | 只喂 `HudRoot._Ready`，不喂 `UnitBody` | **高** —— 改配置会产生 HUD/玩法不一致，不是"无变化" |
| `throwable.throw_up_angle` | `ThrowableProjectile.cs:90` `_ =` 丢弃，机制未实现 | 中 —— 要么实现，要么删 |
| `throwable.radius_damage` | `ThrowableProjectile.cs:91` `_ =` 丢弃；实际用武器表 `radius` | 中 —— 语义层级与 `radius` 不同，需先定设计 |
| `bot.fov_deg` | `BotBrain` `_fovRad` 硬编码，漏在 `ReadConfig` 之外 | 低 —— 数值恰好相同，从未暴露 |
| `player.step_speed_threshold`（机器人侧） | `BotBrain.cs:213` 硬编码 | 低 —— 同上 |

### 6.3 建议下一轮单独处理（不是配置键问题，是代码冗余）

- **`GameConfig.Bot`（`BotConfig` 类，14 字段）零读取** —— 双轨设计的代价。
  `fov_deg` 漏读就是这条轨漏的。建议二选一：删 `BotConfig` 类，或让 `BotBrain` 改走强类型。
- **`GameConfig.PlayerConfig.RespawnDelayTeam`**（`:86` / `:120`）随 §6.1 一起删。

---

## 7. 核查方法与可信度声明

| 结论 | 强度 |
|---|---|
| 8 个确认死键（零消费方 / `_ =` 丢弃） | **已确认** —— 每个键都 grep 了标识符、字面量、字段名三种形式，且 `grep -rn "<字段名>" src/` 的命中全部逐行看过（不是只数个数） |
| `backstab_mult` 与 `headshot_mult` 处理方式不同 | **已确认** —— 两条都在 `DamagePipeline.Apply` 同一函数里，一个查表一个写死，代码原文可直接对照 |
| `max_health`/`max_armor` 只喂 HUD 不喂单位 | **已确认** —— `grep -rn "MaxHealth *=" src/` 全仓库只有 3 处命中，全部列出 |
| `throwable.fuse` 是"默认值兜底"而非在用 | **读代码确认** —— `ThrowableProjectile.cs:74` 的三元式；因 `weapons.yaml` 里 `fuse` 恒有值，config 那条分支走不到。**未运行验证** |
| `bot:` 段 14 键都通过 `BotRaw` 字面量链活着 | **已确认** —— `ReadConfig` 逐行核对，`fov_deg` 是唯一不在列表里的 |
| `GameConfig.Bot` 零读取 | **已确认** —— grep 覆盖 `src/` 全部 58 个 .cs |
| `weapons.yaml` 34/35 键在用 | **已确认** —— 逐字段 `grep "\.<字段名>"`，命中的都是真实读取（不是声明） |

### 可能还有消费方我没找到

以下三处标注为"未穷尽"，下一轮若要动手请先复核：

1. **`tests/` 与 `tools/` 目录**：主 grep 都限定在 `src/`。
   `tests/SmokeTest/playertakehit.gd:68/:155` 读了 `local.get("MaxHealth")`，
   但那是读**节点属性**（`UnitBody.MaxHealth`），不是读 `config_global.yaml`。
   **不影响任何判定。**
2. **`.tscn` 场景文件里的 `[Export]` 覆盖**：`MaxHealth` / `MaxArmor` 是 `[Export]`，
   理论上能在场景里被赋值。`grep -rn "MaxHealth\|MaxArmor" scenes/` 零命中，
   但 `scenes/*.tscn` 我没逐个打开读。**若某场景里赋了值，§5 的"分裂"会变成
   "三个来源"而不是两个** —— 判定方向不变（该统一），只是修法多一步。
3. **`scripts/*.py`**：`weapons.yaml` 头部注释提到 `scripts/check_spread.py`，
   那是校验脚本不是运行时消费方，未纳入统计。

### 没有做的事（按硬约束）

未修改任何源文件、未改 `data/*.yaml`、未 build、未跑 Godot、未 git 操作、
未碰 `src/UI/Scoreboard.cs` / `src/UI/HudRoot.cs` / `src/UI/HudTokens.cs`（只读不写）。
**本轮唯一创建的文件是本报告。**

### 行号漂移警告

核查期间未改任何文件，但别的智能体正在改 `HudRoot.cs` / `Scoreboard.cs` / `HudTokens.cs`
（本报告引用了 `HudRoot.cs:148-153`）。**用之前请重新 grep**：

```bash
grep -rn "MeleeDamage\|GrenadeCooldown\|respawn_delay\|backstab_mult\|throwUpAngle\|radiusDamage\|_fovRad\|MaxHealth *=" src/
grep -rn '_ = ' src/Combat/ThrowableProjectile.cs
```