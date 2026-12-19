# 铁流行动 / IRONFLOW PROTOCOL

> 原创第一人称射击原型。体验节奏对齐 CF 类竞技 FPS，**但所有内容均为原创** ——
> 不使用 CrossFire 的商标、LOGO、角色、武器名、地图名、美术、音频或 UI 贴图。
> 第三方素材仅使用 Poly Haven 的 CC0（公有领域）贴图，清单见 [`assets/textures/CREDITS.md`](assets/textures/CREDITS.md)。

---

## 快速开始

> **两条铁律，先记住能省很多时间：**
> 1. **Godot 从不自己构建 C#**（缺 `GodotSharpTools`）。改完 C# **必须先手动编译**，
>    否则看到的是"类找不到 / autoload 不继承 Node"这类**误导性报错**。
> 2. **必须用 `_mono_` 版 Godot**。用错二进制的报错和业务无关。

### 0. .NET 10 环境

> 2026-12-18 起，项目内的 .NET 10（SDK 10.0.405 / 运行时 10.0.16）已合并安装到
> 系统默认目录 `C:\Program Files\dotnet`（保留原有 .NET 8.0.31），
> 因此**不再需要设置 `DOTNET_ROOT`**，双击或任意终端都能直接启动 Godot。

旧文档里的命令仍可兼容使用（显式指向项目内 SDK，绝对路径）：

```bash
export DOTNET_ROOT="C:/Users/lmh12/Desktop/studio/747/tools/dotnet10"
```

不设也不会再报 `hostfxr_initialize_for_runtime_config failed`；
系统目录已同时有 .NET 8 和 .NET 10 运行时。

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
npm run ts:check
```

### 5. 跑测试（headless，不开窗口）

```bash
npm run smoke          # 端到端装配 + 7 项自检探针
npm run test:play      # 15 项真实操作断言（移动/开火/切枪/换弹/蹲/跳/静步/暂停…）
npm run test:map2      # 第二张图
npm run test:mode2     # 爆破模式装配
npm run test:bomb      # 爆破阶段推进 + C4 发放 + 机器人下包
npm run test:pausegate # 暂停闸门
npm run test:netmode   # 网络回环握手
npm run test:weapons   # 四个武器槽位
npm run test:feedback  # 战斗反馈链路
npm run check:spread   # 武器散布净增益校验（净增益 ≤ 0 就退出码 1）
```

> **跑测试不要改 `project.godot`。** Godot 支持 `--scene <path>` 覆盖主场景，
> `npm run` 的脚本已经用上了。以前"改配置跑测试再改回来"的流程整条取消。
>
> `npm run` 在 Windows 上默认走 cmd.exe，跑不了 `./tools/...`；
> 项目内有 `.npmrc` 写着 `script-shell=bash` 解决这件事。

---

## 操作

| 键 | 功能 |
|---|---|
| `W A S D` | 移动 |
| `空格` | 跳跃 |
| `Ctrl` | 蹲下（按住）|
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
| `[` `]` | 雷达缩放 |
| `ESC` | 暂停菜单（释放鼠标 + 弹出菜单）|

> **键位以 `project.godot` 的输入映射为准**（上表是摘要）。
> 改键在编辑器的"项目设置 → 输入映射"里做，代码不写死键码。
>
> 两处值得知道的事实：
> - **`ESC` 没有对应的 input action** —— 暂停是 `InputCapture.HandleCancelKey`
>   直接读键实现的（它要区分 ESC 与失焦，还要做每帧去重），不在映射表里。
> - **近战有两个键**：`V` 是"切到近战槽"，`melee` 动作也绑 `V`；
>   数字键 `3` 是 `slot_melee` 的第二绑定。

---

## 玩法模式

### 团队竞技 Team Deathmatch
红蓝两队固定复活点，击杀计分。先到 `tdm_score_limit`（默认 50）或 `tdm_time_limit`（默认 480 秒）结束。
脱战 6 秒后按 22 HP/s 回血。

### 爆破模式 Demolition
回合制攻防。进攻方在 A/B 包点按住 3.2 秒下包，防守方按住 5 秒拆包（有钳 2.5 秒）。
下包后 45 秒爆炸。先到 `bomb_rounds_to_win`（默认 8）局者获胜，第 7 回合换边。
回合计时 105 秒，准备阶段 12 秒。

**机器人行为现状**：
- 进攻方机器人**会**走到包点、下包、引爆、计分 —— 完整跑通
- 防守方机器人**不会**拆包（见[已知限制](#已知限制如实列出不粉饰)第 2 条）
- C4 优先发给**机器人**持有，这样无人操作时爆破模式也能自己跑完
  （原来"取 id 最小"会把包永远给本地玩家，导致机器人永远拿不到包）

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

## 已知限制（如实列出，不粉饰）

这个项目**能跑、能玩、测试全绿**，但离"完整产品"还有明确距离。下面每条都是
实测确认的，不是猜测。

### 1. 所有可见物都是程序化灰盒

**没有任何 `.glb` / `.gltf` / `.fbx` 模型文件。** 角色是 `BoxMesh` 盒子，
武器是 `BoxMesh`/`CylinderMesh` 拼的，地图是灰盒几何。

**但模型替换路径已经就位**：把 `.glb` 丢进对应目录即自动生效，**C# 一行都不用改**：

| 类别 | 目录 | 命名 |
|---|---|---|
| 角色 | `assets/models/characters/` | `character_{id}.glb` |
| 道具 | `assets/models/props/` | `prop_{id}.glb` |
| 武器 | `assets/models/weapons/` | `weapon_{id}.glb` |

导出规范（尺度/轴向/UV/PBR/骨骼/面数预算）见
[`assets/models/README.md`](assets/models/README.md)。
五个角色外观 id：`light` / `medium` / `heavy` / `slim` / `stocky`，
按 `UnitId % 5` **确定性分配**（同一个单位每局长得一样，便于对着模型调优）。

游戏内自检会如实报告这一点：
```
[Match][自检] ... 模型→**仍是灰盒** (assets/models/ 下没有任何 .glb/.gltf/.fbx)
```

### 2. 防守方机器人不会拆包

爆破模式**进攻方**能跑完整局（走到包点 → 下包 → 引信 45 秒 → 起爆 → 计分 → 换回合）。
但**防守方机器人不会去拆包**，所以实测是进攻方单方面碾压（**4:0**）。

已补了"防守方走过去"这一步（`BotBrain.ShouldDefuse` + `TickDefuseIntent`），
实测距离确实在缩短（27m → 12m），但**从没进过 3 米以内**，未修完。

### 3. 连发散布永远涨不起来

六把枪的"每发净增益"**全部为负**：

| 武器 | RPM | 加/发 | 恢复/发 | 净/发 |
|---|---|---|---|---|
| KVR-9 锐隼 | 640 | 0.28 | 0.656 | −0.376 |
| VS-7 裂砧 | 520 | 0.36 | 0.692 | −0.332 |
| LMB-45 长喙 | 46 | 1.20 | 3.391 | −2.191 |
| SC-2 蜂鸣 | 880 | 0.17 | 0.648 | −0.478 |
| PX-11 短把 | 380 | 0.42 | 1.421 | −1.001 |
| RVP-6 双持 | 165 | 0.90 | 2.000 | −1.100 |

根因是两个参数**量纲不一致**：`spread_add_per_shot` 是**度/发**，
`spread_recovery` 是**度/秒**，差一个射速因子 —— 于是高射速武器恢复得反而更多。

后果：连发时散布永远贴在 `spread_base`，`spread_max: 4.2` 达不到，
**"连发压制被散布惩罚"这个手感机制是死的**。

用 `npm run check:spread` 可以复现（净增益 ≤ 0 就退出码 1）。
**数值尚未修改** —— 手感的正确值必须实测，headless 看不到准星张开，
在只有配置文件时拍数等于没验证的改动。

### 4. 真机帧率未验证

headless 实测 **143.9 FPS** 稳定零掉帧，逻辑侧仅 ~0.024 ms/帧。
但 headless 不渲染，**真实帧率需要你开窗口测**：

```bash
npm run play
```

`[Perf]` 每 3 秒打一行帧率。若真机不足 45 FPS，
优先降**绘制调用数量**（合并同色矩形、减少 `DrawString`），**不是加缓存** ——
"静态层缓存"这个方案已被证伪（投影中心跟玩家走，每帧都变，无可缓存）。

### 5. TypeScript 层很薄

只有 `ts/contracts/gameTypes.ts` 与 `ts/logic/combatRules.ts` 两个文件。
`npm run ts:check` 通过，但它**不驱动游戏运行时** ——
所有游戏逻辑都在 C# 侧。TS 层的定位是"契约与规则的单一来源草案"，尚未接通。

### 6. 音频是程序合成

没有音频文件，全部由 `AudioSynth` 实时合成（10 种音色）。
音效总线与 9 处订阅已接通，但**是否真的好听需要人耳判断**。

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
---

## 版本 0.2.1（2026-12-19）

**修复 QA 真实试玩报告的两条 P0（见 [`docs/QA_TODO.md`](docs/QA_TODO.md)）：**

- **#1 主菜单入口（§CY）**：`main_menu.tscn` 里 `Layout/Panel` 直属的空 `StartBtn` 是 PanelContainer
  的子节点 → 被容器铺满整个选项区，盖住地图/模式/人数下拉框和说明文字（点可见的「开始对局」没反应，
  点下拉框反而直接开局）。已删除隐形节点，可见按钮改名 `Layout/BtnRow/StartBtn` 并接 `StartMatch`；
  同步更新全部测试/截图脚本路径；新增 `test:menu`（结构断言 + 真实注入鼠标点下拉框不开局/命中 MapOpt + 按开始才进 Match）。
- **#2 第二局结束必崩（§CY）**：事件总线清理 `GameSession.ResetForNewMatch()` 从未被调用 →
  场景重载后上一局 HudRoot 等订阅者（已释放的 C# 包装）仍挂在进程级 `EventBus` 上 →
  第二局 `MatchEnd` 发布时抛 `ObjectDisposedException`，本局结算横幅与 4 秒自动重开全被跳过。
  现在 `MatchRunner._Ready` 开头调用 `ResetForNewMatch()`（`Bus.ClearAll()` + `State.Clear()`），
  并让常驻的 `AudioBus` 在总线清空后自动重挂订阅（`ResubscribeAfterBusReset`，否则下一局整局静音）；
  `HudRoot.MatchResultHeadline` 暴露给测试读；新增 `test:rematch`（首局 → 重载 → 第二局打到结束 →
  断言结算横幅出现 + 自动重开）。
- 测试入口增至 18 个：`npm run test:menu`、`npm run test:rematch`（都已实跑通过）。

---

## 版本 0.2.0（2026-12-19）

**里程碑：真实窗口试玩反馈落地 + 导航图重建 + 独立 QA 报告入库。**

- **真人试玩五连修复（§CR）**：相机挂到角色身体上（不再卡在世界原点灰屏）、朝向/俯仰符号按契约 §0 修正、
  雷达随视角旋转走最短路径、出生朝向地图中心、视图模型只显示当前槽位。
- **导航图全图连通（§CW）**：`BotNavigator` 建图时 1 m 整数栅格自动补点（四道筛选）+ 物理射线复核结果
  采纳到所有机器人；`GroundHeightAlong` 改沿途最大高差；`NearestNodeIndex` 优先主连通分量。
  复核后：货场 2693 节点 / 20662 边、盐厂 1656 节点 / 12546 边，**全图连通 ✓**。
- **盐厂回廊几何重做（§CW）**：上层回廊由 floors 薄板改为实心台体（`p_up_n/e/s`）并与物理一致；
  塔楼坡道方向/错位修正、护栏开通道口、新增南回廊坡道 `r_up_s`；出生/复活/寻路统一用
  `MapData.GroundHeightAt` 同一张高度图（蓝方 5/5 出生在东回廊 3.2 m 台面）。
- **机器人行为（§CT/§CU/§CX）**：爆破赶路超时锁存、拆包只给防守方、停止距离 2.0；巡逻掉头不重复端点；
  状态机「切入即换目标」（Alert/Reposition/Flank/Retreat）、Reposition 不再站桩、空路径不再死锁。
- **测试固化**：`smoke`/`map2` 新增 `[NavCheck]`（全连通 + 红→蓝出生点可达 + 盐厂出生高度断言）；
  修复 `playertakehit` 已释放节点导致协程中断卡死；全量 `test:all` 16 项通过（EXIT=0）。
- **QA 真实试玩报告入库**：27 条问题整理为 [`docs/QA_TODO.md`](docs/QA_TODO.md)（P0/P1/P2/环境/未测项/实测正常清单）。
  **尚未修复的 P0**：主菜单「开始对局」可见按钮无接线（被 Panel 直属的隐形 StartBtn 盖住）、
  同进程第二局结束事件总线残留 `ObjectDisposedException`、投掷物无碰撞体/模型、C4 永远发给机器人（玩家无法下包）。
- **记忆文件入库**：[`docs/memory/`](docs/memory/) 为本项目长期记忆（规则、坑、工作流）的备份。

---

## 变更记录（2026-12-18 这一轮）

按严重度排序，全部实测确认：

| # | 问题 | 后果 | 状态 |
|---|---|---|---|
| 1 | **命中盒没有碰撞形状** | 子弹打不中任何人，包括自己；团队竞技 480 秒零死亡 | 已修 + 常驻自检 |
| 2 | **防守方机器人不会拆包** | 爆破模式进攻方 4:0 单方面碾压 | 已修（两个独立 bug）|
| 3 | **爆破模式 C4 永远发不出去** | 爆破模式根本没法玩 | 已修（三层装配时序）|
| 4 | **玩家选的地图被丢掉** | 永远玩第一张图 | 已修 |
| 5 | **暂停闸门从未接上** | 暂停后仍能移动/开火/切枪 | 已修 |
| 6 | **坡道网格是空的** | 3 个坡道全部不可见 | 已修 |
| 7 | **拿刀时 HUD 显示"30/120"弹药** | 纯噪声，还会喊"按 R 装填" | 已修 |
| 8 | **按 R 换弹被静默丢掉** | 短按无反应 | 已修 |
| 9 | **蓝队凭空多 4 个人** | 团队竞技 0:7 单方面碾压 | 已修 |
| 10 | **机器人打空弹匣后永不换弹** | 打光一梭子就停火 | 已修（`CanFireNow` 契约不符）|

完整分析见 [`docs/ISSUES_LOG.md`](docs/ISSUES_LOG.md)，
长期规则见 [`docs/PROJECT_MEMORY.md`](docs/PROJECT_MEMORY.md)。

### 现在能完整跑通的

- 团队竞技：一局打到时间结束，有胜负
- 爆破模式：进攻方走到包点 → 下包 → 引信 → 起爆 → 计分 → 换回合；
  **防守方也会来拆包了**（所以现在防守方经常赢，数值待调）
- 两张地图均可进入，机器人会巡逻/交火/下包/拆包

**新增测试入口**（共 12 个，全部实跑通过）：

```
npm run smoke          端到端装配 + 自检探针
npm run test:play      15 项真实操作断言
npm run test:map2      第二张地图
npm run test:mode2     爆破模式装配
npm run test:bomb      爆破阶段推进 + C4 + 机器人下包/拆包
npm run test:tdmwin    团队竞技完整对局 + 两队人数相等
npm run test:playerhit 玩家会受伤 + HUD 血量同步   ← 本轮新增
npm run test:pausegate 暂停闸门
npm run test:netmode   网络回环握手
npm run test:weapons   四个武器槽位
npm run test:feedback  战斗反馈链路
npm run check:spread   散布净增益校验
```
