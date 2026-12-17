# 铁流行动 / IRONFLOW PROTOCOL

> 原创第一人称射击原型。体验节奏对齐 CF 类竞技 FPS，**但所有内容均为原创** ——
> 不使用 CrossFire 的商标、LOGO、角色、武器名、地图名、美术、音频或 UI 贴图。
> 第三方素材仅使用 Poly Haven 的 CC0（公有领域）贴图，清单见 [`assets/textures/CREDITS.md`](assets/textures/CREDITS.md)。

---

## 快速开始

### 1. 打开编辑器

```bash
tools/godot/Godot_v4.8-stable_mono_win64.exe --editor --path .
```

首次打开时 Godot 会导入资源并生成 C# 工程缓存。

### 2. 编译

```bash
tools/dotnet10/dotnet.exe build IronFlow.csproj -c Debug
```

> **必须用 .NET 10 SDK。** Godot 4.8 的 `GodotSharp.dll` 引用 `System.Runtime 10.0.0.0`，
> 用 .NET 8 编译会报 `error CS1705`。SDK 已放在项目内 `tools/dotnet10/`。

### 3. 运行

```bash
tools/godot/Godot_v4.8-stable_mono_win64.exe --path .
```

### 4. TypeScript 类型检查

```bash
tools/node/node_modules/.bin/tsc --noEmit -p tools/tscheck/tsconfig.json
```

---

## 操作

| 键 | 功能 |
|---|---|
| `W A S D` | 移动 |
| `空格` | 跳跃 |
| `Ctrl` / `C` | 蹲下 |
| `Shift` | 静步（不产生脚步声，雷达上不暴露） |
| 鼠标左键 | 开火 / 下包 / 拆包 |
| 鼠标右键 | 瞄准（ADS） |
| `R` | 换弹 |
| `V` | 近战 |
| `G` | 投掷物 |
| `E` | 交互（拾取/放置 C4） |
| `1` `2` `3` `4` | 主武器 / 副武器 / 近战 / 投掷物 |
| `Q` | 上一把武器 |
| **`M`** | **战术大地图**（缩放 / 平移 / 标记 / 路线绘制 / 图例） |
| `Tab` | 计分板 |
| 鼠标中键 | 地图标点 |
| 右 `Alt` | 雷达旋转 / 固定北向切换 |

---

## 玩法模式

### 团队竞技 Team Deathmatch
红蓝两队固定复活点，击杀计分。先到 `tdm_score_limit`（默认 50）或 `tdm_time_limit`（默认 480 秒）结束。
脱战 6 秒后按 22 HP/s 回血。

### 爆破模式 Demolition
回合制攻防。进攻方在 A/B 包点按住 3.2 秒下包，防守方按住 5 秒拆包（有钳 2.5 秒）。
下包后 45 秒爆炸。先到 `bomb_rounds_to_win`（默认 8）局者获胜，第 7 回合换边。
回合计时 105 秒，准备阶段 12 秒。

---

## 地图

| ID | 名称 | 结构 |
|---|---|---|
| `railyard_cut` | 断轨货场 RAILYARD CUT | 64×64m 三线对抗。A 路堆场（冲锋）、中路高台（视野控制）、B 路仓库长廊（架狙）。南北双出生。 |
| `saltworks_arcade` | 盐厂回廊 SALTWORKS ARCADE | 52×52m 双层。下层车间狭窄交火，上层回廊控制全局，中央塔楼是唯一高差通道（螺旋坡道）。东西双出生。 |

两张图都支持团队竞技与爆破。地图几何、兴趣点、出生点、导航点、预置路线全部写在
`maps/*.yaml`，**同一份数据同时驱动 3D 世界、HUD 雷达和战术大地图**。

---

## 武器（全部原创命名与原创数值）

| 槽位 | 名称 | 类型 |
|---|---|---|
| 主武器 | KVR-9 锐隼 / RAVEN-9 | 突击步枪 |
| 主武器 | VS-7 裂砧 / ANVIL-7 | 战斗步枪 |
| 主武器 | LMB-45 长喙 / LONGBILL-45 | 栓动狙击枪 |
| 主武器 | SC-2 蜂刺 / STINGER-2 | 冲锋枪 |
| 副武器 | PX-11 短匕 / PISTOL-X11 | 手枪 |
| 副武器 | RVP-6 双牙 / RAPTOR-6 | 左轮 |
| 近战 | BR-3 断齿 / BREAKEDGE-3 | 刃器 |
| 近战 | KG-8 撬棍 / KROWBAR-8 | 钝器 |
| 投掷 | FRAG-M7 碎霜 / FROSTBIT-M7 | 破片手雷 |
| 投掷 | SMK-4 幕障 / VEILSMOKE-4 | 烟雾弹 |

全部参数在 [`data/weapons.yaml`](data/weapons.yaml)：伤害、射速、弹匣、备弹、后坐力、
散布、移动惩罚、换弹时间、穿透力、爆头倍率、距离衰减。**改表即改手感，不用动代码。**

---

## 架构

```
src/
├─ Core/      RuntimeState(地图数据唯一源) / MapData / MapLoader / WeaponDef
├─ Game/      GameSession / GameConfig / GameEvents / MatchRunner
├─ World/     MapBuilder / MapMaterialLibrary / DestructibleProp / SmokeVolume
├─ Player/    PlayerController / PlayerCamera
├─ Combat/    UnitBody / WeaponInstance / HitscanResolver / RecoilModel /
│             ThrowableProjectile / ViewModelFactory
├─ MapUI/     RadarView / TacticalMapView / MapMarkerStore / MapTheme
├─ Modes/     MatchMode / TeamDeathmatch / Demolition / MatchOutcome
├─ UI/        HudRoot / KillFeed / DamageIndicator / Scoreboard / MainMenu
├─ AI/        BotPerception / BotNavigator / BotBrain
└─ Net/       NetContracts / NetTransport / LocalLoopbackTransport /
              SnapshotMerger / LagCompensation / AntiCheatHooks
```

模块之间不互相引用具体类型，只依赖三样东西：`RuntimeState`、`MapData`、`EventBus`。
装配顺序集中在 `MatchRunner._Ready()`。

详细设计见 [`docs/DESIGN.md`](docs/DESIGN.md)（8 段式交付文档），
协作与工程约定见 [`docs/PROJECT_MEMORY.md`](docs/PROJECT_MEMORY.md) 与 [`docs/BUILD_CONTRACT.md`](docs/BUILD_CONTRACT.md)。

---

## 小地图 / 大地图

两个视图读**同一个** `RuntimeState` 实例，用**同一套** `MapTheme` 绘制原语，
所以"位置、朝向、状态完全同步"是结构性保证，不是靠两边小心维护。

**防透视**：敌人只有被以下来源感知过才会上地图 ——
视野 / 脚步声 / 枪声 / 我方被打 / 队友报点 / C4 蜂鸣。
`UnitIntel.Known == IntelSource.None` 的敌人**任何 UI 代码都不允许绘制**。
视野情报画成实心箭头，声音情报画成带不确定圈的模糊点 —— "听见了但不知道在哪"是可表达的。

大地图默认**不暂停**世界（`ShouldFreezeWorld = false`），网络对战下不破坏公平性。

---

## 网络

**当前为单机 + 回环网络原型，这一点明确标注。**

- `LocalLoopbackTransport` 是**真实可跑**的路径：带可配置的模拟延迟 / 抖动 / 丢包，
  真正走 tick / ack / 快照插值 / 本地预测回滚的时序，不是假的。
- UDP / ENet 传输是完整可编译的实现（`NetTransport` 抽象基类），但**默认不接入主场景**。
- `LagCompensation` 保存 1 秒 × 64Hz 的单位历史，按客户端时间回卷重放射线，回卷上限 250ms。
- `AntiCheatHooks` 预留了射速校验、弹匣一致性、位移上限、视角 snap、穿墙射击等检查点，
  每项返回 verdict + 原因枚举，违反计数并上报。

---

## 语言说明（如实说明，不含糊）

需求要求"项目整体主要用 TypeScript"。Godot 4.8 的 .NET 支持是 C#，
TypeScript 在 Godot 中没有一等公民地位，因此采用**双层结构**，两者都在项目内：

1. **运行时（C#，`src/`）** —— Godot 场景树、物理、渲染、输入。这是唯一能真正跑起来的部分。
2. **TypeScript（`ts/`）** —— 可被 `tsc` 静态校验的**数据契约**与**确定性玩法规则**：
   - `ts/contracts/gameTypes.ts` —— `data/*.yaml` 的类型化镜像，编译期锁死字段名与类型
   - `ts/logic/combatRules.ts` —— 伤害结算、散布、后坐力、距离衰减、爆炸衰减、
     雷达可见性判定的**纯函数实现**（无副作用、可单测）

TS 层的价值在于：规则在这里有**可执行定义**而不是只写在文档里；
C# 侧若与 TS 结果不一致，说明有一边写错了。
`npm run ts:check` 必须通过。

若后续接入 Web 端 Godot 导出或 JS 桥接，`ts/` 层可直接复用。

---

## 依赖（全部在项目文件夹内）

| 依赖 | 版本 | 位置 |
|---|---|---|
| Godot 4.8 stable (mono) | 4.8.stable | `tools/godot/` |
| .NET SDK | 10.x | `tools/dotnet10/` |
| GodotSharp 程序集 | 4.8 | `tools/godot/GodotSharp/` |
| TypeScript | 5.9.3 | `tools/node/` |
| Blender | 5.3（系统已装，唯一例外） | 系统路径 |

---

## 素材来源

| 类型 | 来源 | 许可 |
|---|---|---|
| 贴图 | [Poly Haven](https://polyhaven.com) | CC0 公有领域 |
| 3D 模型 | 程序化生成（BoxMesh / CylinderMesh / Blender 脚本） | 原创 |
| UI | 程序化绘制（`_Draw` + 原创配色） | 原创 |
| 音频 | 待接入（占位） | — |

清单与逐文件对应关系见 [`assets/textures/CREDITS.md`](assets/textures/CREDITS.md)。

**绝不**从任何 CrossFire 相关来源取素材。