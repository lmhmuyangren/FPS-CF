# 项目记忆 / PROJECT MEMORY — 铁流行动 IRONFLOW PROTOCOL

> 每次接手本项目先读本文件。它记录**长期有效的开发规则**，不记录某一次对话的细节。
> 路径: `C:\Users\lmh12\Desktop\studio\747`

---

## 1. 项目目标（不可动摇的需求边界）

原创第一人称射击游戏原型，体验贴近 CF 经典对抗节奏，但**所有名称/美术/音频/地图/武器必须原创**，
不得使用 CF 的商标、LOGO、角色、武器名、地图名、美术、音频、UI 贴图或任何受版权保护素材。

**硬性约束**
- 引擎: Godot + Blender（Blender 用系统已安装的，其余一切依赖必须在项目文件夹内）
- 语言: **以 TypeScript 为主语言**（见 §6 语言策略）
- 必须同时有「HUD 常驻小地图」和「可展开战术大地图」，二者**数据同源、实时同步**
- 范围严格等于需求本身：**不做**任务系统、剧情系统、开放世界、养成系统
- 地图尺寸适合 5v5 ~ 8v8 / 16v16，单局节奏快

**交付内容**
- 玩法: 团队竞技（红蓝、固定复活、击杀计分）+ 爆破模式（回合制、A/B 包点、下包/拆包）；生化/幽灵为可选扩展
- 武器: ≥4 主武器、≥2 副武器、≥1 近战、≥2 投掷物，全部参数可配置
- 地图: ≥2 张原创紧凑对抗图
- AI: 巡逻、追击、射击、守点、复活后重新行动
- 网络: 房间/队伍/比分/复活/击杀/下包/拆包/回合状态同步原型；单机也要**明确标注并保留网络接口**
- 里程碑: M1 灰盒移动射击 → M2 小地图 → M3 大地图 → M4 团队竞技 → M5 爆破 → M6 AI 与网络

---

## 2. 开发协作模式（**必须遵守**）

### 2.1 角色分工

| 角色 | 职责 |
|---|---|
| **主智能体（我）** | ① 分派任务 ② **负责依赖安装与测试** ③ 随时查看子智能体是否完成/中断，决定**收回任务**还是**继续** ④ 接收子智能体完成后的信息，**做检查与实际测试** ⑤ 只有主智能体能改共享契约文件 |
| **子智能体** | 只执行**具体代码生成**，在自己名下的文件里写实现，不碰别人的文件、不碰契约 |

### 2.2 并发上限

**最多同时运行 3 个子智能体 + 1 个主智能体。**
- 派遣新子智能体前，先确认当前在跑的数量 < 3
- 有子智能体完成或中断 → 腾出名额 → 再派下一个
- 主智能体自己**不做代码生成**，只做分派、依赖、测试、验收

### 2.3 任务生命周期（主智能体每一步都要做）

1. **派遣**: 给出明确边界 —— 目标文件清单、依赖的契约文件、禁止碰的文件、验收方式
2. **监控**: 不轮询、不猜测。等完成通知。若长时间无响应 → 用 `SendMessage` 追问或**收回任务自己做**
3. **中断判定**: 子智能体中途失败/超时/跑偏 → 收回该任务的文件所有权，主智能体自己补完，或重派并附上失败原因
4. **接收**: 拿到报告后**必须核对**：
   - 文件是否真的存在、是否只动了名下的文件
   - 是否遵守契约（using 显式、命名空间、没有硬编码数值）
   - 是否引用了不存在的类型
5. **实测**: 依赖装好后 `dotnet build`；能跑就用 Godot `--headless` 跑冒烟测试；把**真实输出**如实报告，测试失败就说失败
6. **收尾**: 更新本文件的「进度」小节

### 2.4 依赖与测试归主智能体

子智能体**一律不跑** `dotnet build` / Godot 编辑器（并发写作时必然编译不过）。
所有构建、运行、验证由主智能体在全部模块落地后统一执行。

### 2.5 代码组织硬规则

- **任何单文件不得超过 2000 行。** 逼近上限就按职责拆分（材质/绘制层/状态机分支各自成文件）。
- 派任务时必须把这条写进子智能体指令；收报告后主智能体用 `wc -l` 实际核查，超限就打回拆分。

---

## 3. 本地依赖（全部在项目文件夹内）

| 依赖 | 版本 | 位置 |
|---|---|---|
| Godot 4.8 stable (mono) | 4.8.stable | `tools/godot/Godot_v4.8-stable_mono_win64.exe` |
| Godot 4.8 (无 C#，跑 headless 冒烟测试用) | 4.8.stable | `tools/godot/Godot_v4.8-stable_win64.exe` |
| GodotSharp 程序集 | 4.8 | `tools/godot/GodotSharp/` |
| .NET SDK | 8.0.428（构建工具）/ **10.x（目标框架，Godot 4.8 要求）** | `tools/dotnet/dotnet.exe`、`tools/dotnet10/` |
| TypeScript 编译器 | 5.9.3 | `tools/node/node_modules/.bin/tsc` |
| Blender | 5.3（系统已装，例外） | `D:\Program Files\Blender Foundation\Blender 5.3` |

**网络环境警告**: 本机到部分境外源（GitHub 全部域名）被墙；`dotnet.microsoft.com` / `aka.ms` /
`dl.polyhaven.org` / `registry.npmmirror.com` 可达但**极慢且会被截断**。
下载大文件必须用 `curl -C -` 断点续传 + 重试循环，放后台跑。

---

## 4. 技术契约摘要

细节见 `docs/BUILD_CONTRACT.md`。要点：

- **单文件代码量上限 2000 行**。超过就必须按职责拆分文件（例如按材质/按绘制层/按状态拆）。
  派任务时要把这一点写进子智能体的指令里；主智能体收到报告后要 `wc -l` 实际核查。
- 程序集 `IronFlow.csproj`，**`net10.0`**（Godot 4.8 的 GodotSharp.dll 引用 System.Runtime 10.0，用 net8.0 会报 CS1705），
  **`Nullable=enable` + `ImplicitUsings=disable` ⇒ 每个 .cs 必须自己写 using**
- 命名空间根 `IronFlow.*`
- 坐标系: Godot 右手系 Y 向上；地图俯视 (x,y) → 世界 `(x, h, -y)`，用 `MapData.TopDownToWorld`
- `Yaw=0` = 朝世界 +X
- YAML 用项目自制子集解析器 `src/Core/MapLoader.cs`，**不要引入第二个 YAML 实现**
- 数据表: `data/config_global.yaml`、`data/weapons.yaml`、`data/materials.yaml`
- 地图: `maps/railyard_cut.yaml`（断轨货场）、`maps/saltworks_arcade.yaml`（盐厂回廊）

### 共享内核（只有主智能体能改）
- `src/Core/RuntimeState.cs` — 小地图/大地图**唯一数据源**
- `src/Core/MapData.cs`、`src/Core/MapLoader.cs`、`src/Core/WeaponDef.cs`
- `src/Combat/UnitBody.cs` — 单位契约 + DamagePipeline

### 防透视铁律
敌人只有被以下来源感知过才会上地图：视野 / 脚步声 / 枪声 / 被打中 / 队友报点 / C4 蜂鸣。
`UnitIntel.Known == IntelSource.None` 的敌人**绝不绘制**，任何模块不得绕过。

---

## 5. 文件所有权（子智能体互不重叠）

| 任务 | 独占文件 |
|---|---|
| A 世界/地图 | `src/World/*` |
| B 玩家/战斗 | `src/Player/*`, `src/Combat/*`（除 `UnitBody.cs` 契约外） |
| C 雷达/大地图 | `src/MapUI/*` |
| D 模式/HUD | `src/Modes/*`, `src/UI/*`（HudRoot/KillFeed/DamageIndicator/Scoreboard） |
| E AI 机器人 | `src/AI/*` |
| F 网络原型 | `src/Net/*` |
| G 装配/场景 | `src/Game/*`, `scenes/*`, `src/UI/MainMenu.cs` ← **主智能体自己负责** |

---

## 6. 语言策略（TypeScript）

需求要求「项目整体主要用 TypeScript」。Godot 4.8 的 C# 是官方 .NET 路径，TS 在 Godot 里没有
一等公民支持，因此采用**双层结构**，两者都在项目内：

1. **运行时（C#）** — Godot 场景树、物理、渲染、输入。这是唯一能真正跑起来的部分。
2. **TypeScript 层** — 承载**可被 tsc 校验的确定性逻辑与数据契约**：
   - `ts/` 下的数据表类型定义、模式规则纯函数、地图标记系统、快照协议
   - `tools/tscheck/` 提供 tsconfig，`npm run ts:check` 必须通过
   - TS 是**配置的权威来源之一**，与 YAML 数据表保持字段对齐

> 若后续接入 Godot 的 JS/TS 桥接或改用 Web 端 Godot 导出，`ts/` 层可直接复用。
> 当前阶段：TS 层负责「可静态检查的逻辑」，C# 层负责「引擎运行时」。这一点必须在 README 里如实写明，不能含糊。

---

## 7. 素材来源（全部开源可商用）

- 贴图: **Poly Haven, CC0 公有领域**，脚本 `scripts/fetch_textures.py`，清单 `assets/textures/CREDITS.md`
- 3D 模型/音效: 优先程序化生成（灰盒 BoxMesh/CylinderMesh + Blender 脚本），避免许可纠纷
- **绝不**从任何 CF 相关来源取素材

---

## 8. 进度（主智能体每次更新）

### 已完成
- [x] Godot 4.8 + .NET SDK 8.0.428 + TypeScript 5.9 落地到 `tools/`
- [x] CC0 贴图 9 套下载到 `assets/textures/raw/`
- [x] 数据表: `data/config_global.yaml` / `weapons.yaml` / `materials.yaml`
- [x] 地图: `maps/railyard_cut.yaml` / `maps/saltworks_arcade.yaml`
- [x] 共享内核: `src/Core/{RuntimeState,MapData,MapLoader,WeaponDef}.cs`、`src/Combat/UnitBody.cs`
- [x] 工程骨架: `project.godot`（输入映射/物理层/autoload）、`IronFlow.csproj`
- [x] 协作契约: `docs/BUILD_CONTRACT.md`、本文件

### 进行中（子智能体）
- [x] A 世界/地图构建器 — `MapBuilder` `MapMaterialLibrary` `DestructibleProp` `SmokeVolume`
- [x] B 玩家控制 + 战斗 — `PlayerController` `PlayerCamera` `WeaponInstance` `HitscanResolver`
      `RecoilModel` `ThrowableProjectile` `ViewModelFactory`
- [x] C 雷达/大地图 — `MapTheme` (+ `RadarView` `TacticalMapView` `MapMarkerStore` 在写)
- [x] D 模式/HUD — 待确认 `Modes/*` `UI/HudRoot` 等
- [ ] E AI 机器人 — **仍在写**（BotBrain / BotNavigator / BotPerception）
- [x] F 网络原型 — `NetContracts` `NetTransport` `LocalLoopbackTransport`
      `SnapshotMerger` `LagCompensation` `AntiCheatHooks`

### 编译状态（主智能体实测）

`tools/dotnet10/dotnet.exe build IronFlow.csproj -c Debug`

- **全量编译通过：0 error**（2026-12-18 第三轮）。
- 决定性检查是 **DLL 是否产出**，不是错误数：
  `ls -l .godot/mono/temp/bin/Debug/IronFlow.dll`。
- TypeScript 层 `tsc --noEmit` **通过**。

### 运行状态（2026-12-18 第四轮，**HUD 与事件链路已实测打通**）

第一轮 loop 让项目"能跑起来"，第四轮解决"跑起来了但功能是空的"。
现在 `MatchRunner.VerifyAssembly()` 会在装配后自动逐项清点并打印：

```
[Match][自检] 全部通过: 单位 14 / 机器人 13 / 控制器已建 / HUD 已喂 (血 100 甲 100 弹匣 30)
[Match][自检] 事件链路通: 枪声探针 → 雷达波纹 +1
```
弹匣 30 = `KVR-9 锐隼` 的弹匣容量 —— 证明"武器表 → WeaponInstance → HUD"整条链路通了。

**本轮补上的断链**：
- `HudRoot` 节点是裸 Control（没挂脚本）→ 整个 HUD 不存在 → 装配层改建
- HUD 的 16 个喂数据接口只被用到 1 个 → 现在血量/护甲/弹药/换弹/散布/武器槽/
  比分/回合时间/复活倒计时全部每帧喂
- `ShowHitmarker` / `ApplyHitFlinch` / `SetRespawnCountdown` 接线
- 本地玩家死亡后不会复活（只有机器人会）→ 补上，含"挑离已知敌人最远的出生点"
- `DiedAt` 混了三种时间基准 → 统一为系统时间
- 玩家脚步对机器人不存在（静步只约束机器人）→ 改调 `BotPerception.ReportFootstep`
- 6 个"零发布"事件补了 4 个：`WeaponFired` / `Hit` / `Gunshot` / `Footstep`

**方法论收获**：这些问题**全部编译通过、全部不报错**。
靠"看代码"和"编译"发现不了，只有**装配自检 + 事件探针**能抓到。
详见 `docs/ISSUES_LOG.md` §N。

### 主智能体已踩的坑（勿重复）
见 `docs/BUILD_CONTRACT.md` §7：**子智能体还在写文件时不要对同一批文件跑批量正则替换**。
曾因"快速清错"批量改 10+ 文件，把正在写的文件改破，错误数从 29 涨到 564。

**运行时的坑见 `docs/ISSUES_LOG.md` §M（14 条）、§N（12 条）与 §U（第九轮，3 条）**，
全部是"编译全绿但运行必失效"。§U 更狠一层：**连 ERROR 日志都不产生**。

### 待办（主智能体）
- [x] G 装配层 + `scenes/*.tscn`
- [x] `dotnet build` 全量编译 + 修错
- [x] Godot headless 冒烟测试（`tests/SmokeTest/smoke.gd`）
- [x] **真实操作模拟测试**（`tests/SmokeTest/play.gd`，14 项断言）
      稳定性 **22/24**（第十三轮），残留 2/24 是切枪输入竞态，见 §8.10 / §Y
- [x] **爆破模式 C4 发不出去**（三层装配时序 bug，模式根本没法玩）—— 见 §8.6 / §W1
- [x] 新增 `tests/SmokeTest/bomb.gd`（爆破阶段推进 + C4 状态验证）
- [x] 新增 `MatchRunner.ProbeBombState()` 自检探针（第 8 项，只在爆破模式下加）
- [x] 装配自检 `VerifyAssembly` + 事件链路探针 `ProbeEventChain`（**7 项探针全通过**）
- [x] **坡道网格为空**（3 个坡道全部不可见）—— GodotSharp 无 `Packed*Array`，
      改走 `SurfaceTool`，见 §8.2 / ISSUES_LOG §U1
- [x] **`data/materials.yaml` 解析失败** —— `dict[key]` 缺键抛异常，见 §8.2 / §U2
- [x] **冒烟测试查的是等待释放的占位符** + 退出码恒为 0，见 §8.2 / §U3
- [x] **模型资产加载路径已就位**（`src/World/ModelLibrary.cs` + `assets/models/README.md`
      导出规范）—— 把 `.glb` 丢进目录即自动生效，C# 一行不改
- [x] **选图被静默丢掉**（`session.Map ?? LoadMap(req.MapId)` 短路）—— 见 §8.4 / §V1
- [x] **第二张图 (saltworks_arcade) 实测装配通过** —— 地面 7 / 墙体 30 (坡道 4) / 掩体 8
- [x] **爆破模式 (demolition) 实测装配通过** —— 见 §V3
- [x] **爆破模式机器人会下包了**（三处接线断裂，已修）—— 见 §8.19 / §AE
- [x] **防守方机器人会拆包了**（两个独立 bug：PlantZ 坐标系 + 没人推进进度）—— 见 §8.21 / §AG
- [x] **子弹打不中人**（命中盒无碰撞形状，28 个全无）—— 见 §8.25 / §AH。**已修 + 常驻自检**
- [x] **团队竞技队伍不均**（蓝队凭空多 4 人）+ **机器人打空后永不换弹**（契约不符）—— 见 §8.26 / §AI
- [x] 爆破模式阶段机 / C4 发放 / 包点选择 / 回合计数 —— 已实测正常
- [x] 接线: PlayerController / BotBrain / 雷达 / 大地图 / 标点仓库 / HUD 全套
- [x] 事件发布: WeaponFired / Hit / Gunshot / Footstep / Kill
- [x] 蹲下 bug（只有胶囊变形，IsCrouching 闭环断裂）
- [x] V/G 键位错配（slot_melee 绑数字键 3、slot_throw 绑 4）
- [ ] 接线剩余: `BotBrain.AssignRole` / `BotNavigator.FindPathWorld`
- [x] 帧率实测（`src/Perf/FrameRateSampler.cs` + `tests/SmokeTest/perf.gd`）
      headless 实测 143.9 FPS 稳定零掉帧；逻辑侧仅 ~0.024 ms/帧
- [x] 雷达绘制耗时打点（动态层 0.324 / 静态层 0.152 ms/帧）
- [x] **§K2"静态层缓存"方案已证伪** —— 投影中心跟玩家走，每帧都变，无可缓存（见 §P6）
- [x] **暂停闸门从未接上**（`Root.GetChildren(true)` 不递归，玩家暂停后仍能操作）—— 见 §8.12 / §Z
- [ ] **非 headless 真机帧率** —— **需要用户参与**（必须弹窗，会占用屏幕，
      我不擅自发起）。逻辑侧已排除瓶颈（~0.024 ms/帧），瓶颈必在渲染。
      用户自行运行:
      ```
      cd C:\Users\lmh12\Desktop\studio\747
      set DOTNET_ROOT=C:\Users\lmh12\Desktop\studio\747\tools\dotnet10
      tools\dotnet10\dotnet.exe build IronFlow.csproj -c Debug
      tools\godot\Godot_v4.8-stable_mono_win64.exe --path .
      ```
      `[Perf]` 每 3 秒打一行帧率。若真机不足，优先降**绘制调用数量**，不是加缓存。
- [ ] 若真机帧率不足：降**绘制调用数量**（合并同色矩形、减少 DrawString），不是加缓存
- [x] 命中/击杀的**音效与曳光** —— 曳光与命中标记的代码路径已确认存在且被触发
- [ ] **连发散布永远涨不起来**（六把枪净增益全负）—— 见 §8.18 / §AD。**高优先级待办**
- [ ] TypeScript 层 `ts/` + `npm run ts:check`
- [ ] 交付文档 8 段式（需求理解/架构/数据结构/大小地图方案/状态机/伪代码/里程碑/验收清单）
- [ ] `README.md` + 操作说明
- [ ] Blender 模型：仍是灰盒，需按 §12/§14/§24 做（保持 Blender 常开、多模型、
      角色差异化、UV/PBR/绑定/LOD、截图对比网上参考找不足）

### 8.1 真实操作模拟测试（**每轮改动操作相关代码后必跑**）

`tests/SmokeTest/play.gd` 用 `Input.parse_input_event` 注入真实输入，逐项断言：

| # | 操作 | 断言 |
|---|---|---|
| 1 | W | 位移 > 0.3m |
| 2 | 左键 | 弹匣减少 |
| 3 | 2 | 槽位改变 |
| 4 | R | IsReloading（**先确保弹匣不满**）|
| 5-6 | Ctrl 按住/松开 | IsCrouching true/false |
| 7 | 空格 | 离地 |
| 8 | Shift | IsWalking |
| 9 | V | 切到近战槽 3 |
| 10 | G | 切到投掷槽 4 |
| 11 | Q | 回到枪械槽 |
| 12-13 | ESC 按/再按 | IsPaused true/false |

**用法**：把 `project.godot` 的 `run/main_scene` 临时指向
`res://tests/SmokeTest/play.tscn`，跑完**必须改回** `res://scenes/main_menu.tscn`。

#### 写这个测试踩到的坑（务必遵守）

1. **必须统计"跑了多少条断言"**，不能只看"有没有失败"。
   `_failures` 只在失败时递增 —— 脚本崩在中途时它保持 0，于是**误报"全部通过"**。
   实测吃过这个亏：输出在第 4 项就断了，却报告全部通过。
   现在有 `EXPECTED_CHECKS` 常量，跑完不足就报"**测试未跑完**"。

2. **边沿类断言必须用轮询**（键盘 `_hold_until` / 鼠标 `_hold_until_mouse`）。
   `IsActionJustPressed` 靠 Godot 内部的"上一帧状态"判边沿，
   无头环境帧率不稳 → 同样的键一次 True 一次 False。
   改成轮询 + 放宽超时后，一度看起来稳了 —— 但"连续 3 次通过"**样本太少**，
   后来实测 6 次仍失败 3 次。真正的修法是第十二轮的 §8.9：
   **一律观测真正关心的量，不要盲等固定时长**；最终稳定性 **22/24**，见 §8.10。

3. **换弹前必须先打掉几发** —— `TryReload` 满弹返回 false 是**正确行为**。

4. **GDScript 注释里不要用全角引号 `"`** —— 会被当成字符串开头，
   报 `Parse Error: Expected statement, found "/"`，而指向的那行看起来完全正常。

5. **找节点直接从整棵树找**，不要"先定位父节点再往下找" ——
   装配层新建的节点层级可能和 `.tscn` 里的不一样。

6. **keycode 一定核对**：Tab = 4194306，ESC = 4194305。
   曾用 ESC 的码去测 Tab，那两项"通过"是假通过。

**当前 15 项断言**（全部观测式 + 物理帧轮询，**实测 12/12**，见 §8.10 / §AC）：
W 位移 / 左键开火 / 按2切枪 / R 换弹 / Ctrl 蹲下 / Ctrl 起身 / 空格跳跃 /
Shift 静步 / V 近战 / G 投掷 / Q 回枪 / ESC 暂停 / Tab 计分板显示 / Tab 隐藏

它抓到过多个**编译全绿、装配也"成功"但玩家直接感知不到**的真缺陷
（蹲下无效、V/G 无反应、出生点重叠导致"玩家动不了"、游戏完全无声、
受击方向指示/击杀播报/计分板不存在），见 §O §Q §R §S。

### 8.2 三个"编译通过但运行时是坏的"bug（第九轮 loop，见 ISSUES_LOG §U）

这一轮全部靠 **Godot 真跑 + 运行时探针** 才抓到，静态阅读一条都得不出来。
共同点：**三个 bug 全都不产生 ERROR 日志**。

| # | bug | 为什么一直没发现 |
|---|---|---|
| U1 | **坡道网格从来是空的** —— 3 个坡道全部不可见 | `AddSurfaceFromArrays` 失败后返回 0 surface 的空 ArrayMesh，节点在树里、碰撞也在、计数也加 |
| U2 | **`data/materials.yaml` 解析失败** —— 小地图/大地图配色全降级成灰 | `dict[key]` 缺键**抛 `KeyNotFoundException`**，被 catch 吞成"整张表失败" |
| U3 | **冒烟测试在查一个等待释放的占位符** | `EnsureRoots` 会 `QueueFree` 掉裸 Control，按名字找拿到的是它 |

#### U1 的根因（重要，会影响以后所有手工建网格的代码）

**Godot 4.8 的 GodotSharp 绑定没有导出任何 `Packed*Array` 类型。**
反射遍历程序集，`Packed*` 开头的公开类型只有 `PackedDataContainer` /
`PackedDataContainerRef` / `PackedScene`。而 `ArrayMesh.AddSurfaceFromArrays`
要求顶点数组是 `PackedVector3Array` —— **C# 侧根本无法构造，那条路是死的。**

已用运行时探针逐一排除的错误假设：槽位数、`NilVariant` 的构造方式
（`Variant.From<GodotObject>((GodotObject?)null)` / `default(Variant)` /
`new Variant()` **三者等价，都是 Nil**）、数组元素类型（四种写法全败）。

**唯一可用的路径是 `SurfaceTool`**：
```csharp
var tool = new SurfaceTool();
tool.Begin(Mesh.PrimitiveType.Triangles);
tool.SetNormal(n); tool.SetUV(uv); tool.AddVertex(v);   // 逐顶点
tool.Commit(mesh);                                       // Commit(ArrayMesh, uint) 存在且可用
```
**不要调 `GenerateNormals`** —— 它会把平坦法线平滑成圆角，棱就没了。

> 旧注释说"不用 Commit，因为会因绑定版本不同而编译失败"是**错的**，
> 而且它让坡道坏了一整轮。**注释里的"因为编译不过所以不用"必须能复现。**

**防复发**：`MapBuilder.Build` 现在单独统计坡道数并校验 `GetSurfaceCount() > 0`：
`[World] 地图几何构建完成: railyard_cut — 地面 3, 墙体 30 (含坡道 3), 可破坏掩体 6`

#### U2 的根因（第三次踩同一个坑）

> **凡是 `dict[key]` 直接下标，都要先问"键不存在会怎样"。**
> `Godot.Collections.Dictionary` **不是** C# 的 `Dictionary`（后者返回 null），
> 它是**抛异常**。一律走 `MapLoader` 的 `StrOf` / `NumOf` / `ValueOf`。

`MapLoader` 新增 `ValueOf(dict, key)`：缺键返回 `Variant` 的 Nil，**不抛**。
另外 YAML 的 `safe_zone: true` 是**标量布尔不是数组**，
`ArrayOf` 拿不到 —— 安全区/包点标记会静默失效。

#### 运行时探针的用法（本轮最有效的手段）

临时写一个 `src/XxxProbe.cs`（**必须 `partial`、必须继承 `Node`、文件名必须匹配类名**），
`_Ready` 里跑实验并 `GD.Print`，把 `run/main_scene` 指过去，跑完**删掉**。
本轮四个关键结论全是这么来的。用完即删，不要留在仓库里。

> ⚠️ `Cannot instantiate C# script ... class could not be found` 的第一嫌疑
> **永远是"你刚才那次 build 到底成功了没有"**。本轮为此浪费了三轮：
> 三次都是构建失败（`GD0001` 缺 partial、`CS0103`、`CS0246`），
> DLL 里根本没有那个类。看到这句先 `grep '错误' <build 输出>`。

---

---

### 8.3 手性/朝向类代码的铁律（第九轮踩的，见 ISSUES_LOG §U5）

> **涉及手性、朝向、正负号的代码，必须拿一个"已知正确的面"做参照实测。**
> 不能靠"因为是左手系所以……"这类推理下结论 ——
> 那种推理**永远能自洽**，无论代码本来是对是错。

实例：`MapBuilder.SlopeNormal` 用 `(b-a)×(c-a)`，我以为"左手系所以符号反了"，
改成 `(a-c)×(d-a)`。实测原代码四个坡向**全部 Y>0（正确）**，
我的改法让四个**全部 Y<0（错误）**。

真相：点序与叉积的手性是**成对设计**的 ——
底面 `AddQuad(baseSW, baseSE, baseNE, baseNW)` 配显式法线 `(0,-1,0)`，
而 `(b-a)×(c-a)` 在它身上给 `(0,+1,0)`，正好差一个负号。
调用方排点序时已经按"外法线 = -(右手叉积)"排过了。

**这是本项目第二次因为"注释里的推断没验证"出问题**
（第一次是 U1：注释说 `SurfaceTool.Commit` 编译不过，实际它可用，害坡道坏了一整轮）。

> **凡是注释里写着"因为编译不过/因为某某原理所以不用 X"，都要能复现。**
> 这类断言看起来最像深思熟虑，实际上最没人验。

---

---

### 8.4 `a ?? b` 陷阱：选图被静默丢掉（第十轮，见 ISSUES_LOG §V）

`MatchRunner` 原来写的是：

```csharp
Map = session.Map ?? session.LoadMap(req.MapId);   // ← 错
```

主菜单的 `UpdateDesc()` 会预载**下拉框选中项**的地图做描述，
于是 `session.Map` 几乎永远非 null，`??` 直接短路 ——
**玩家选的图被无声丢掉，永远玩第一张。**

> **`a ?? b` 里的 `a` 如果是"上一次的结果"，那 `b` 就是死代码。**
> 任何"复用缓存/避免重复加载"的写法，先问
> "缓存里那份和这次要的是不是同一个东西"。
> 这不是性能问题，是**功能被静默替换**。

正确写法：
```csharp
bool sameMap = session.Map != null
    && string.Equals(session.Map.Id, req.MapId, StringComparison.Ordinal);
Map = sameMap ? session.Map : session.LoadMap(req.MapId);
```

**验证方法**（重要）：写个测试选下拉框**第 2 项**走完整按钮路径。
之前所有测试都只跑第一张图，所以这个 bug 藏了很久。
`tests/SmokeTest/map2.gd` / `mode2.gd` 就是干这个的。

### 8.5 跑 Godot 前设 `DOTNET_ROOT`（绝对路径，历史要求）

> **2026-12-18 更新**：.NET 10 已合并安装到系统默认目录 `C:\Program Files\dotnet`（保留 8.0.31），
> 现在**不设 `DOTNET_ROOT` 也能正常运行/打开 Godot**，详见 §8.34。
> 下面的 `export` 仍保留用于兼容旧脚本和项目内 `tools/dotnet10`。

```bash
export DOTNET_ROOT="C:/Users/lmh12/Desktop/studio/747/tools/dotnet10"
```

当时系统只有 .NET 8.0.31，忘了设 → Godot 静默降级找系统 .NET，报：
```
hostfxr_initialize_for_runtime_config failed with code: -2147450730
```
**这条报错和业务代码毫无关系**，exit code 是 124（timeout）不是 1，
极易误读成"某个模式有 bug"。看到它就先查 `DOTNET_ROOT`。
用 `$PWD` 相对路径在某些调用链里会丢，**用绝对路径**。

---

---

### 8.6 装配顺序：`Attach` → `AddChild` → 建单位 → `Start`（第十一轮，见 ISSUES_LOG §W）

`SetupMode` 原来写成：

```csharp
AddChild(mode);                              // ← 立刻触发 _Ready → OnStart()
ModeNode = mode;
mode.Attach(session.State, Map!, cfg);       // ← 太晚
mode.Start();                                // ← 更早: 单位还没建
```

**三层坑叠在一起**，后果是**爆破模式根本没法玩**（C4 永远发不出去，
阶段机永远到不了 Planted），而装配日志一切正常：

1. `AddChild` 会派发 `_Ready`，所以 `Attach` 必须在它**之前**
2. `Start()` 必须等到**单位建好之后**（爆破的 `OnStart` 会立刻发 C4）
3. `MatchMode.ReconcileUnits` 是 **0.25 秒一次**的低频重扫，
   赶不上 `Start()` —— 必须**显式** `foreach (var u in Units) mode.RegisterUnit(u);`

正确顺序：
```
地图 → 世界几何 → SetupMode (Attach → AddChild)
     → SpawnUnits → StartModeAfterUnits (登记单位 → Start)
     → HUD → 暂停菜单
```

> **"装配完成"日志只证明每一层各自跑完了，不证明层与层之间的顺序对。**
> 装配层有 6 个步骤，任何一步的副作用依赖后续步骤都是隐藏的时序 bug。

### 8.7 `RuntimeState` 的断言只能写在 C# 侧

`RuntimeState` 是 `sealed class`，**不继承 Node**。
GDScript 的 `obj.get("Prop")` 只认 Godot 属性系统，读 C# 自动属性一律返回 null。

所以在 `bomb.gd` 里写 `gs.get("State")` 会报 `State 为 null` ——
**那是测试写法的假象，不是产品 bug**（踩过，差点误判成严重问题）。

**规则**：
- GDScript 测试只能验 **Godot 对象**（节点、Godot 属性、场景组）
- `RuntimeState` / `UnitIntel` / `BombIntel` 这类纯 C# 数据，
  断言写在 `MatchRunner` 的自检探针里（`ProbeBombState` 是范例）

### 8.8 `play.gd` 的 14 项断言不稳定（**待修，优先级高**）

实测 6 次（改动前后各 3 次），每次失败的项都不一样：

| | run 1 | run 2 | run 3 |
|---|---|---|---|
| 改动前 | 全通过 | **3 项失败** | 全通过 |
| 改动后 | **2 项失败** | **3 项失败** | 全通过 |

§O 里写的"改成轮询后连续 3 次全部通过"是**样本太少的误判**。

**不稳定的测试等于没有测试** —— 它让人对"通过"失去信任，也会掩盖真回归。
下一步优先修这个。可疑方向：
- `Input.parse_input_event` 注入与 `_hold_until` 轮询之间的竞态
- headless 帧间隔不稳，轮询超时太短
- `InputCapture` 抢鼠标可能吃掉注入的事件

---

---

### 8.9 `play.gd` 的修法（第十二轮，见 ISSUES_LOG §X；最终结论看 §8.10）

§8.8 记的不稳定问题**已解决**。修法与结论：

**产品侧修了一个真 bug** —— `PlayerController` 的换弹只靠
`Input.IsActionJustPressed("reload")`，那是边沿检测且跑在 `_PhysicsProcess` 里，
玩家短按会被**静默丢掉**（"按了没反应"）。
现在改成**边沿 + 锁存**双路：`_UnhandledInput` 置位 `_reloadQueued`，物理帧消费。

**测试侧的统一原则**：

> **不要用固定时长，一律观测真正关心的量。**

三处盲等全部换掉：
| 原来 | 现在 |
|---|---|
| 切枪后 `create_timer(0.5)` | 轮询等 `ActiveSlot == 1` |
| `_click(1, 0.25)` 打掉几发 | 按下 → 等一帧 → 立刻松手 |
| "连续 10 帧弹匣不变" | **连续 20 帧**不变，且 `process_frame` 驱动（与物理同节拍）|
| 跳跃直接按空格 | 先**等到真正落地**再按（半空按空格不会跳）|

`_hold_until_mouse` 的 `elapsed += 1.0/60.0` 也换成了 `Time.get_ticks_msec()`
真实墙钟 —— 原来那等于**假设帧率恒定 60**。

**稳定性**：3/6 → 4/5 → 7/8 → 12/12（**假象**，见 §8.10）→ **22/24**

**排除法记录**：写了 `FireProbe` 探针实测 `Input.parse_input_event`，
按下/松开完全可靠（松开后第一帧 `IsActionPressed` 就归 False）。
所以怀疑过的 `fire` 动作 `deadzone: 0.2` **不是原因**。
探针结论是"这条线干净"同样有价值 —— 省下瞎改的时间。

---

---

### 8.10 flaky 测试：**不要靠加等待修**（第十三轮，见 ISSUES_LOG §Y）

§8.9 报的"12/12"是**样本太少的假象**。跑到 24 次才看清：

| 配置 | 通过 / 总数 |
|---|---|
| 起点 | 3 / 6 |
| "12/12"（假象）| 12 / 12 |
| 给全部动作加输入锁存 | **14 / 20 ← 更差** |
| 只给切枪加锁存 | 17 / 20 |
| **改成等物理帧轮询** | **22 / 24** |

**唯一确定有效的改动**：

```gdscript
await get_tree().physics_frame      # ← 不是 process_frame
```

`PlayerController` 的移动/武器/蹲下**全在 `_PhysicsProcess` 里**，
测试注入事件后若 await 渲染帧，读到的是**上一帧的旧状态**。

> **flaky 测试不能靠"加等待"修。**
> 每加一个等待就把后面的步骤推晚一点，撞上更多状态机窗口。
> 本轮三次"加等待"的尝试（全量锁存 / 等部署完成 / 鼠标锁存）**全部让结果变差**。
> 正确方向是**让采样与产生变化的那个循环同节拍**。

> **一个改动"听起来对"不算数。**
> 三次推理严密的改动，实测两次更差、一次自造 bug
> （锁存只处理了 `InputEventKey`，而 `fire` 绑的是鼠标左键）。
> **20 次样本才能看出 3 次的差别 —— 12 次以内的"通过"不足以说明任何事。**

**已知残留**：还有 2/24 是"按 2 切枪"的输入边沿竞态，**未完全消除**。
`TapProbe` 已证明注入本身可靠（边沿只在第一帧有效，符合 Godot 设计）。

---

---

### 8.11 加"锁存/队列"类状态时，必须同时想清楚它何时被丢弃

第十三轮加换弹/切枪锁存时，我加了两个**只进不出**的字段，
直到去读 `if (!alive) return` 才意识到它们会在**死亡期间堆积**：

玩家死了乱按几下 → 复活瞬间**自动切枪 / 自动换弹**。
"我明明没按键却动了"，而且发生在刚复活最没防备的时刻。

修法（`PlayerController._Process`）：
```csharp
if (!InputEnabled) { ...; _reloadQueued = false; _slotQueued.Clear(); }
if (!alive)        { _reloadQueued = false; _slotQueued.Clear(); }
```

> **加锁存/队列/累积状态时，先问"它什么时候该被丢弃"。**
> 暂停清理那段注释原本就写明"必须先清掉所有按住状态"——
> **前人已经想到这一层，我加新状态时没去对齐它。**

---

---

### 8.12 "成功日志一次都没出现" 是最强的 bug 信号（第十四轮，见 ISSUES_LOG §Z）

`MatchRunner.TryAttachController` 负责把 `PlayerController` 接到暂停闸门，
成功时打印 `[Match] 已把 PlayerController 接到暂停闸门`。

**这行日志在所有运行里一次都没出现过。**

后果：`RequestPause` 里的 `if (Controller != null) InputEnabled = false` 永不执行 →
**暂停只弹菜单，玩家照样能移动/开火/切枪**。
`InputCapture` 里那条"暂停将不阻断玩家移动"的警告也从来没打出来过 ——
因为警告要等 `AttachController` **被调用**才打，而它从没被调用。**静默失效的双重保险。**

根因：`GetTree().Root.GetChildren(true)` **只返回 3 个节点**，
递归没下探到单位层，所以扫描每 0.5 秒白跑一次。
而 `PlayerController` 就在 `units[0]` 的子节点里。

修法：走自己维护的 `units` 组，不做全树递归。

> **每个"接线成功"都要有一行日志，并且要确认它真的出现过。**
> 排查时先 `grep` 那行成功日志 —— 没有就是 bug，比读代码快得多。
> `ProbeXxx` 自检探针是同一思路的制度化版本。

**测试坑**：`TryAttachController` 是 **0.5 秒退避重试**，
刚切进场景时 `HasController` 还是 false。
直接断言会报假失败 —— **凡依赖退避重试的接线，测试必须先等它接上。**
新增 `tests/SmokeTest/pausegate.gd` 验证"接上 + 暂停阻断 + 恢复放开"三件事。

---

---

### 8.13 常规检查：扫"从未出现的成功日志"（第十四轮，§Z7）

写脚本扫 `src/**/*.cs` 里所有成功路径日志
（含"已把/已接/就绪/完成/接上/已连接/已装配"等词），
再拿运行日志逐一比对。**21 条里只有 2 条从未出现**，
且那 2 条只在勾选"启用网络同步"时才走（补了 `netmode.gd` 验证，回环正常）。

> **每次改完接线相关代码都扫一遍。**
> 它比读代码快，而且能抓到"代码看着对但根本没被执行" ——
> 那正是编译器和静态检查都管不到的盲区。

新增测试：`tests/SmokeTest/netmode.gd`（勾选网络同步跑一局，验回环握手）。

---

---

### 8.14 【待办·高优先级】爆破模式机器人不会下包（第十五轮，见 ISSUES_LOG §AA）

实测 40 秒（time_scale=6）：

```
[Match][诊断] 爆破采样: 阶段=Live 剩余=102.1s 包点=A 已下包=False 持包=1
   ... (一直到剩余 32.0s, 全程 已下包=False)
```

**根因**：`BotRole.Attacker` 被 `AssignRole()` 正确分配了，
但全文件搜 `Attacker` **只有 3 处** —— 枚举定义、`[Export]` 默认值、赋值语句。
**没有任何 `if (Role == BotRole.Attacker)` 的行为分支。**

`Role` 实际只用在：
- `BuildPatrolRoute()` 的 `switch` —— 只有 `Defender` / `PushMid` 两个 case，
  `Attacker` 走 default
- 一处 `if (Role == BotRole.Defender && InOwnSite(body))`

**"进攻方推包点"只写在枚举注释里，代码里没有。**
防守方"去拆包"同样缺失（`TickBotAutoDefuse` 上方的注释自己承认了）。

**本轮没有实现**，因为那是一个完整功能模块（推点路线 + 到点判断 +
被干扰放弃 + 防守方拆包），硬塞进一轮会让改动无法验证 ——
本项目已经吃过"改了没验证"的亏（§U1、§Z1）。**如实记为待办。**

> **"装配通过"离"能玩"还差一整层。**
> 爆破模式的装配、阶段机、C4 发放全对了，但机器人不会玩 ——
> 只有真跑一局看日志才知道。

---

---

### 8.15 "弹药不适用"是一个显式的值，不是 0（第十七轮，见 ISSUES_LOG §AC）

`WeaponDef` 的字段默认值是 `Mag = 30` / `MaxReserve = 120`，
而 `weapons.yaml` 的 `melee:` / `throwable:` 段**没有弹匣字段**
（近战靠 swing_time，投掷物靠 count）。
于是刀读出来也是 `MagSize=30 / MaxReserve=120`。

**后果**：拿着一把刀，HUD 右下角显示"30 / 120"，带弹药比例条，
弹匣为 0 时还会喊"按 R 装填"。

**修法**：让"不适用"成为显式的 `-1`。
```csharp
public bool AmmoApplicable => Current?.Def == null || Current.Def.IsGun;
public int MagAmmo     => AmmoApplicable ? (Current?.MagAmmo ?? 0) : -1;
public int ReserveAmmo => AmmoApplicable ? (Current?.ReserveAmmo ?? 0) : -1;
public int MagSize     => AmmoApplicable ? (Current?.MagSize ?? 0) : -1;
```
`HudRoot` 在 `ammoNA` 时不画数字/比例条/装填提示；
`SetAmmo` 里 `-1` 不参与 `_magSize` 推断。
`MatchRunner` 自检改成 `if (MagAmmoNow < -1 || MagAmmoNow == 0)`。

> **不去改 weapons.yaml 的默认值**：那会让 `Mag` 变 0，
> 而一堆地方按"弹匣 > 0"判断，改动面远大于引入显式 `-1`。
> **显式的"不适用"比"悄悄变成 0"安全。**

**教训**：
> 两个不同类别的数值**一模一样**，往往是"都没读到配置、都吃了字段默认值"的指纹。
> 排查数值问题时，先看"这些值是不是来自同一处默认"。

### 8.16 断言计数必须"无论成败都计一次"（第十七轮，§AC5）

`play.gd` 原来写 `if not backSlot: _check(false, ...)` ——
**通过时不计数、失败时计数**，断言总数在 14/15 之间跳，
`EXPECTED_CHECKS` 的"测试有没有跑完"检查因此失效。

`EXPECTED_CHECKS` 已修正为 **15**（原来漏计一项）。

> 新增断言时先问：**它通过的时候会计数吗？**
> 只在失败分支里调 `_check` 的写法一律是错的。

---

---

### 8.18 【待办·高】连发散布永远涨不起来（第十八轮，见 ISSUES_LOG §AD）

`data/weapons.yaml` 里两个**不同量纲**的参数放在一起：

```
spread_add_per_shot : 度/发   每发加多少
spread_recovery     : 度/秒   每秒恢复多少

每发恢复量 = spread_recovery / rpm × 60
每发净增益 = spread_add_per_shot − 每发恢复量
```

**六把枪的净增益全部为负**（−0.33 ~ −2.19），于是连发时散布
永远贴在 `spread_base`，`spread_max: 4.2` 达不到，
**"连发压制被散布惩罚"这个手感机制是死的**。
高射速武器恢复得反而更多（880 RPM 每发恢复 0.648 度，而每发只加 0.17 度）。

**数值没改** —— 手感的正确值必须实测，headless 看不到准星张开。
在只有配置文件、没有玩家反馈时拍数，就是又一次"没验证的改动"（§U1/§Z1/§AA）。

**已落地的可验证部分**：
- `weapons.yaml` 头部写清量纲陷阱 + 六把枪的实测净增益对照表
- 新增 `scripts/check_spread.py`（`npm run check:spread`），
  净增益 <= 0 就**退出码 1**，可当校验用

> **不能自动决定"该改成多少"，但能自动决定"现在这个数肯定不对"。**
> 把"发现问题"自动化，把"定手感"留给人。

**踩到的坑**：脚本里用了 `⚠`，Windows 默认 GBK 直接 `UnicodeEncodeError`。
**给 Windows 写的脚本不要用非 ASCII 符号做标记。**

---

---

### 8.19 【已修】爆破模式现在能跑完整局（第十九轮，见 ISSUES_LOG §AE）

**先纠正 §8.14 的错误结论**：那里我写"`BotRole.Attacker` 没有行为分支，
是完整功能模块"。**错的。** 重新走调用链才发现三处接线断了：

| # | 位置 | 问题 | 修法 |
|---|---|---|---|
| ① | `MatchRunner.AttachBot` | `ShouldPlant` 默认 false，**全仓库无人赋值** → `TickPlantIntent` 从不执行 | `ShouldPlant = ModeNode is Modes.Demolition` |
| ② | `Demolition.AssignBombCarrier` | 取"id 最小"，而**玩家永远是 id=1** → 机器人永远拿不到包 | 优先给机器人 |
| ③ | `BotBrain.TickPlantIntent` | 人不在包点就 `return`，**"走到包点"没人负责** | 持包且非交火时把导航目标设为包点 |

修复后实测：
```
[Demo] C4 放置于 A (16.3, -11.7), 引信 45s
[Demo] C4 起爆于 (48, -12.1), 半径 9m, 命中 1 人
[Demo] 回合 4 结束: C4 起爆 (4:0)
```
**走到包点 → 下包 → 引信 → 起爆 → 计分 → 换回合，全通。**

> **搜标识符 ≠ 搜行为。**
> 上一轮我搜 `Attacker` 只出现 3 次就断定"没实现"，
> 实际行为藏在 `BuildPatrolRoute` 的 `default:` 分支里。
>
> **"功能缺失"和"接线断了"的修法差一个数量级** ——
> 前者是写模块，后者是加一行。先分清再动手。

**仍缺（下一个洞）**：**防守方机器人不会拆包**，
所以现在进攻方单方面碾压（实测 4:0）。
防守方的 `TickBotAutoDefuse` 有代码但没有"去 C4 旁边"的移动意图。

**踩到的小坑**：`MapPoi` **没有** `Center` 属性（那是 `MapBox` 的），
它直接带 `Pos` 字段。

---

---

### 8.20 临时诊断打印的正确用法（第十九轮）

本轮三次加临时诊断，每次都直接把范围缩小一半：

1. **导航点标签统计** —— 确认 `site_a=3 site_b=3 mid=3` 都存在，
   排除了"地图没标包点"这个可能
2. **持包者的位置 + 机器人状态** —— 看到 `ShouldPlant=True Role=Attacker`
   但人在 x≈38 打转而包点在 x=3..13.5，**直接指出缺"走过去"**
3. **下包进度周期采样** —— 修复后确认 `已下包=True`

写法要点：
- 挂在 `CreateTimer(N).Timeout` 上**自我重挂**，实现周期采样
- **用完即删** —— 本轮三次都在提交前删干净了（`grep` 确认残留为 0）
- 报**有状态的量**（位置、枚举、布尔），不要只报"跑到了这里"

> 诊断打印比读代码快得多，尤其是"某一环到底有没有执行"这类问题。
> 但它是**一次性工具**，留在仓库里会变成噪声。

---

---

### 8.21 【已修】防守方会拆包了 —— 而我的诊断只说对了一半（第二十一轮，见 ISSUES_LOG §AG）

§AE6 我写"距离在缩短但从没进过 3 米以内"，方向对，**根因判错了 —— 是两个独立 bug**：

**Bug 1：`PlantZ` 的坐标系我用错了**

`Demolition.CompletePlant` 存的是**世界坐标**（`bomb.PlantZ = u.GlobalPosition.Z`），
而我的 `TickDefuseIntent` 把它当俯视坐标又取了一次负 → 导航目标是 C4 的**镜像点**。

> **同一个字段有两种解读时，去找"另一个消费者怎么用的"。**
> 判据：`WithinDefuseReachFrom`(1246 行) 与 `Detonate`(1404 行) 都按**世界 Z** 用，
> 只有我那一处按俯视 y —— 两个消费者打架，必有一处错。
> 不要只看自己刚写的那一行，它看着最顺。

**Bug 2：没人推进机器人的拆包进度**

`TickBotAutoDefuse` → `BeginObjective` 置了 `BeingDefused = true` **然后就没了** ——
`TickObjectiveActors` 只推进 `_plantHeldBy`/`_defuseHeldBy` 两个**单值槽位**，
而那两个槽位**只由玩家路径写**。机器人与它们零交集。
所以"12 米处 `BeingDefused=True`"跟距离无关：进度恒为 0.00，5 秒永远走不完。

> **"置了标志"不等于"事情在做"。** 找那个标志被谁**推进**、被谁**清除**。

新增 `TickBotObjectives()`。**注意先复制到 List 再遍历** ——
`AdvanceObjective` → `CancelObjectiveById` 会在枚举过程中改 `_botObjectiving`。

### 8.22 【待办·高】团队竞技 480 秒一个人都没死（第二十一轮，§AG3）

新增 `tests/SmokeTest/tdmwin.gd` 验收 §8.1 第 4 项。
对局**确实会收尾**（480 秒 → `MatchOver=true`），但：

```
[Match][诊断] 战斗: 单位 14  受伤 1  死亡 0  血量合计 1389  比分 1:0
   ... (480 秒全程: 死亡恒为 0, 血量始终 ~1400 满值, 比分只有 1:1)
```

按数值算伤害**应该**压过回血（理论 DPS ≈ 80 HP/秒 vs 回血 22 HP/秒），
所以**问题不在数值，在命中率**。

可疑方向（未查）：
- `AimPoint` 用 `CenterPosition`（`GlobalPosition + Up*1.05`），
  与命中盒 `BodyHitbox` 的位置/尺寸是否对得上
- `ApplyAimError` 的 2.4 度抖动在 12m 交火距离上的实际散布
- `preferred_range: 12.0` + `fov_deg: 130` 的组合是否让机器人总是侧身

**这条属于"深挖单一 bug"，按 §8.23 的分工由主智能体做。**

### 8.23 子智能体的分工边界（第二十一轮实测）

**子智能体这轮真的帮上忙了**：防守方拆包的两个 bug 是它查出来的，
而且**我独立复核了它的证据**（自己复跑三次，确认防守方赢回合）才采信。

**边界**：
- 交给子智能体：**读一片代码、算一批数值、核对一份文档**、
  以及"文件所有权清晰、能自行验证"的修复任务
- 主智能体自己留：**需要反复加诊断打印、跑十几次测试才定位**的问题
  （本轮所有硬 bug 都是这样抓到的）

**子智能体的报告要核查，不要直接采信。** 本轮核查了：
`PlantZ` 语义（grep 确认 `Demolition` 两处都按世界 Z 用）、
新增方法的集合修改风险（确认它做了复制）、
以及自己复跑三次测试确认结论成立。

---

---

### 8.24 新增测试入口 `npm run test:tdmwin`（第二十一轮）

`tests/SmokeTest/tdmwin.gd` 验收 §8.1 第 4 项
（"团队竞技可完整跑通一局：比分到上限或时间结束，有胜负"）。

用 `Engine.time_scale = 12.0` 加速，观察 90 秒真实时间（= 1080 秒游戏时间）。
断言 `MatchOver` 必须变 true。

**踩到的坑**：`MatchMode` **没有** `ScoreRed`/`ScoreBlue` 属性 ——
真正的数据源是 `RuntimeState.Scores[0..1]`，对外走 `ScoreOf(Team)` 方法。
GDScript 里要用 `mode.call("ScoreOf", 0)`，直接 `get("ScoreRed")` 会拿到 null。
（和 §8.7 同类：C# 侧的东西要用 C# 侧暴露的入口读。）

**当前结果**：对局正常收尾，但**零死亡、比分只有 1:1** —— 见 §8.22。
测试本身只断言"会收尾"，不断言比分（那是 §8.22 的问题）。

---

---

### 8.25 【已修·本轮最大】命中盒没有碰撞形状 —— 子弹根本打不中人（第二十二轮，见 ISSUES_LOG §AH）

`MatchRunner.CreateUnit` 里这两个 `Area3D` **没有 `CollisionShape3D` 子节点**：

```csharp
body.AddChild(new Area3D { Name = "BodyHitbox", CollisionLayer = 8u, CollisionMask = 0u });
body.AddChild(new Area3D { Name = "HeadHitbox", ... });
```

Godot 的物理查询对"没有形状的 Area"**直接跳过** ——
射线穿过去什么都不碰，**任何人都打不死，包括本地玩家自己**。
`scenes/units/unit.tscn` 里同样没有。

实测探针：**28 个命中盒，有形状的 0 个。**

**为什么能藏这么久 —— 它不产生任何 ERROR**：

| 看起来正常的 | 实际 |
|---|---|
| 机器人在开火 | ✓ 弹匣在消耗 |
| 弹道发出去了 | ✓ `HitscanResolver` 在查 |
| 装配日志"完成" | ✓ |
| 伤害数值正确 | ✓ |
| 命中盒节点存在 | ✓ 在场景树里 |
| **命中盒有形状** | ✗ **没有** |

前五项全对，第六项断了 —— 而前五项都会打日志/被读到，
**第六项只在物理查询生效时才暴露**。

**§AG3 我把它误判成"命中率低"** —— 实际是命中率为零。
方向对了一半，结论错了。

**修法**：两条路径（C# 构造 + `.tscn`）都补上 `BoxShape3D`。
尺寸要和 `BotBrain.AimPoint` 的 `CenterPosition`(y=1.05) /
`HeadPosition`(y=1.55) 对得上。

**已做成常驻自检** `src/Game/HitboxProbe.cs`，每局都跑：
```
[Match][自检] 命中盒: 27 个全部有形状 (单位 14 个)
```

> **凡是"只有物理查询生效时才暴露"的东西，都要有正面断言。**
> 这是 §8.2（§U1 坡道空网格）的同类问题，同一教训的第二次出现。

**修复后**：团队竞技比分立刻活了（480 秒零死亡 → 30 秒就 0:7）。

**遗留（未修）**：队伍严重不均（蓝队 7:0 全胜）。
可能是红队机器人少一个、或本地玩家 headless 下不动不还手。
**在打不死人的前提下测均衡是白测** —— 洞堵上之后才值得测。

---

---

### 8.26 【已修】蓝队凭空多 4 个人 + 机器人打空弹匣后永不换弹（第二十三轮，见 ISSUES_LOG §AI）

**Bug 1：一个多算的加数**（§AH7 我猜成"出生点分布"，猜错了）

```csharp
for (int i = 0; i < req.BotPerTeam; i++)                       // 红队: 4 个
for (int i = 0; i < req.PlayersPerTeam + req.BotPerTeam; i++)   // 蓝队: 5+4 = 9 个
```

红队 = 1 玩家 + 4 机器人 = 5 人；蓝队 = 9 人。**凭空多 4 个。**
那行注释写"与主菜单选的人数一致"—— **注释是错的**，代码才是事实。

修法：蓝队改成 `req.PlayersPerTeam` 个。

**中间踩了一次**：第一版写成 `BotPerTeam`，测试断言**立刻报"红=5 蓝=4"** ——
蓝队没有本地玩家，它的全部 PerTeam 个成员都是机器人，
而红队那边本地玩家**替掉了一个机器人的位置**。

> **给测试加断言的价值现场兑现**：没有"两队人数必须相等"那条断言，
> 我会交一个 5v4 的"修复"。

顺带：**`Team` 枚举是 `None=0, Red=1, Blue=2`，不是 0/1。**

**Bug 2：契约不符 —— `CanFireNow` 没检查弹药**

```csharp
// 接口注释: "true = 此刻可以开火 (弹匣非空、不在换弹、冷却结束)"
// 实现:
public bool CanFireNow => State == WeaponState.Idle || State == WeaponState.Firing;
```

**实现完全没看弹药。** 机器人打空弹匣后 `CanFireNow` 仍返回 true，
于是 `if (!wpn.CanFireNow) { wpn.Reload(); }` **永远走不到** ——
打空一梭子后就再也不开枪也不换弹。

修法：`&& (Def == null || MagAmmo > 0)`。

> **接口注释写的是契约，实现是事实 —— 两者不一致时，以注释为准去修实现。**
> 那条注释明确写了"弹匣非空"，说明原作者知道该有这一条，只是实现漏了。
> **这种 bug 光读实现看不出来，要读注释才发现少了什么。**

**两个 bug 互相掩盖**：
- 人数不均 + 不换弹 → 蓝队靠**人多**赢（0:7）
- 只修人数 → 双方都打空后停火，比分 0:0，看起来像"打不死人了"

> **两个 bug 互相掩盖时，修一个会看到另一个 —— 不要以为前一个修坏了。**

**修复后**：`红=5 蓝=5`、`受伤单位 4/10`（原 0/10）、`弹匣 13 → 132`（换弹生效）。

---

---

### 8.27 排查"数据不同步"的先决顺序（第二十四轮，见 ISSUES_LOG §AJ2）

新增"玩家会受伤"验收时，同一帧读到**身体 69 / HUD 100，差 31**，
看着像 HUD 完全不同步，**我差点去改 `FeedHud`**。

**正确的排查顺序**（反了就会去改错的地方）：

1. **喂的是同一个对象吗？** `ctrl.Body` vs 我量的单位 → 排除"喂错身体"
2. **读写的是同一个字段吗？** `SetHealth` 写 `_health`，`HealthNow` 读 `_health` → 排除"属性对不上"
3. **真的每帧都在喂吗？** `FeedHud` 在 `_Process` 里无条件调用 → 排除"没喂"

**三条都排除了，才轮到"采样时机"**：
`UnitBody` 血量在**物理帧**里被扣，`FeedHud` 在 `_Process` 每帧调 ——
两者不同拍，同帧读到的是**上一帧**的值。

改成等 3 个物理帧再比，差值收敛到 **2.2 HP**（一帧回血量）。完全正常。

> **状态在哪个循环里变，就要等那个循环跑完再读**（§8.10 的第三次出现）。
> 这次差点因为"没等对帧"而去改一个**本来正确**的产品代码。

### 8.28 新增测试入口 `npm run test:playerhit`（第二十四轮）

`tests/SmokeTest/playertakehit.gd` 补上了一个**测试盲区**：
之前 11 个入口全部在验"玩家能做什么"，
**没有一个验过"玩家会掉血"** —— 那是 FPS 最核心的反馈闭环。

本地玩家站住不动，加速 4 倍观察 60 秒：
```
[PlayerHit] 观察结束: 最低血量=51.95  掉血次数=3
[PlayerHit] ✓ 玩家真的会被打中
[PlayerHit] ✓ HUD 血量与实际一致 (等一帧后最大差 2.2)
```

**顺带发现**：去掉 `Engine.time_scale = 4` 后，25 秒真实时间内**一次都没被打中**。
> "观察不到战斗"不一定是战斗坏了，**可能只是时间不够**。

---

---

### 8.29 不要把随机事件当判据（第二十五轮，见 ISSUES_LOG §AK4）

我上一轮（§AJ）写的 `test:playerhit` 把"站 60 秒没被打中"判成失败。
全套回归时它**红了**：

```
[PlayerHit] 站 60 秒一次都没被打中 —— 玩家免疫?
```

**那是测试本身有问题** —— 战斗是随机的，实测 6 次运行的命中次数：
**6 / 0 / 0 / 0 / 1 / 2**。

> **把随机事件判成失败 = 给测试引入偶发红灯。**
> 那**比没有测试更糟**：它会让人对"通过"失去信任，也会掩盖真回归。

断言应该钉**确定性的东西**：结构、链路、不变量。
"这一局碰巧发生的事"不是判据。

改法：`test:playerhit` 的"0 次命中"不判失败，改成打印说明。
真正该钉住链路的是那三个确定性的检查：
命中盒有形状（`HitboxProbe` 每局验）、伤害能落地（`test:tdmwin` 比分在动）、
机器人互相打（`test:bomb`）。

改完连跑 6 次全过，日志如实显示命中数波动（0~6）。

### 8.30 `GetTree().Root.GetChildren(true)` 不递归 —— 第二次踩（§AK3）

§Z1 的暂停闸门就是栽在它身上（只返回 3 个节点，找不到 `PlayerController`）。
这轮做地图自检时又用它找 `RadarView` / `TacticalMapView`，
**同样失败**，报"雷达=无 大地图=无"。

> **这个 API 不要再用了。** 需要找节点时优先：
> 1. **让装配层注入引用**（它手上本来就有）—— 最可靠
> 2. 场景组（`GetNodesInGroup`）—— 装配层自己维护的权威列表
> 3. 从已知节点往下找（`GetParent()` / 具体子节点）

### 8.31 `RuntimeState` 相关的断言只能写在 C#（§8.7 第二次）

这轮想写成 GDScript 测试，连续踩：
`gs.get("State")` → null，`u.get("Intel")` → 0。

`UnitIntel` / `RuntimeState` 是纯 C# 类，`MapMarkerStore` **甚至不是 Node**。

> GDScript 只能验 **Godot 对象**（节点、Godot 属性、场景组）。
> 纯 C# 数据的断言写在 `MatchRunner` 的自检探针里
> （`HitboxProbe` / `WallHackProbe` 是范例）。

---

## 9. 常用命令

> **铁律（2026-12-18 实测，见 ISSUES_LOG §M1）**：
> **Godot 从不自己构建 C# 程序集**（缺 `GodotSharpTools`，NuGet 被墙）。
> 每次改完 C# **必须先手动 `dotnet build`**，Godot 才会去加载
> `.godot/mono/temp/bin/Debug/IronFlow.dll`。
> 不构建就直接跑，看到的是"类找不到 / autoload 不继承 Node"这类**误导性报错**。

```bash
# 1. 编译 (每次改完 C# 都要做, 这一步不可跳过)
tools/dotnet10/dotnet.exe build IronFlow.csproj -c Debug

#    验证 DLL 真的产出了 (决定性检查, 别只看"0 错误")
ls -l .godot/mono/temp/bin/Debug/IronFlow.dll
ls -l .godot/mono/temp/bin/Debug/GodotSharp.dll   # 缺了它所有 C# 类型都解析不了

# 2. headless 冒烟测试 (无头跑, 验证端到端装配)
export DOTNET_ROOT="C:/Users/lmh12/Desktop/studio/747/tools/dotnet10"
GODOT=tools/godot/Godot_v4.8-stable_mono_win64.exe

$GODOT --headless --path .                                        # 主菜单 + 装配自检
$GODOT --headless --path . --scene tests/SmokeTest/smoke.tscn     # 进对局链路
$GODOT --headless --path . --scene tests/SmokeTest/play.tscn      # 14 项真实操作断言
$GODOT --headless --path . --scene tests/SmokeTest/map2.tscn      # 第二张图
$GODOT --headless --path . --scene tests/SmokeTest/mode2.tscn     # 爆破模式
$GODOT --headless --path . --scene tests/SmokeTest/bomb.tscn      # 爆破阶段推进 + C4
$GODOT --headless --path . --scene tests/SmokeTest/pausegate.tscn # 暂停闸门
$GODOT --headless --path . --scene tests/SmokeTest/netmode.tscn   # 网络回环
$GODOT --headless --path . --scene tests/SmokeTest/perf.tscn      # 帧率采样

# 【不要再改 project.godot 了】--scene 会覆盖 run/main_scene, 实测生效。
# 以前"改配置跑测试再改回来"的流程整条取消 —— 配置文件被改坏过太多次
# (radar_zoom_out 的双大括号、main_scene 忘还原), 这些风险一次性没了。
# 也可以用 npm run smoke / npm run test:play 等 (见 package.json)。

# 3. 打开编辑器 (注意: 无头环境下 --editor 会段错误, 只在有显示器时用)
tools/godot/Godot_v4.8-stable_mono_win64.exe --editor --path .

# 4. TypeScript 检查
tools/node/node_modules/.bin/tsc --noEmit -p tools/tscheck/tsconfig.json

# 5. 重新拉贴图
python -I scripts/fetch_textures.py
```

### 9.1 运行 Godot 必须带的环境变量

系统只装了 .NET 8，本项目的 .NET 10 SDK 在 `tools/dotnet10/`。
mono 版 Godot 找不到运行时会直接报
`You must install or update .NET ... Framework: 'Microsoft.NETCore.App', version '10.0.0'`。

**解决**：`export DOTNET_ROOT="C:/Users/lmh12/Desktop/studio/747/tools/dotnet10"`
（**只在这个命令里设，不改系统环境变量**）。

> **用绝对路径，不要用 `$PWD`** —— 相对路径在某些调用链（`npm run`、
> 子 shell、后台任务）里会丢，表现就是 Godot 静默降级去找系统 .NET 8。
> 报 `hostfxr_initialize_for_runtime_config failed` 时先查这个（见 §8.5）。

> **必须用 `_mono_` 那个二进制。** `Godot_v4.8-stable_win64.exe`（非 mono）
> 加载不了 C#，报的是
> `Failed to instantiate an autoload ... does not inherit from Node` ——
> 看起来像代码 bug，其实是**用错了可执行文件**（见 ISSUES_LOG §AB1）。

## 10. 操作键位（`project.godot` 已定义）

WASD 移动 / 空格跳 / Ctrl 或 C 蹲 / Shift 静步 / 左键开火 / 右键瞄准 / R 换弹 /
V 近战 / G 投掷 / E 下包拆包 / 1-4 切枪 / Q 上一把 / **M 大地图** / Tab 计分板 /
鼠标中键 标点 / 右Alt 雷达旋转 / **`[` 雷达缩小 / `]` 雷达放大** / ESC 暂停

> **2026-12-18 补**：`radar_zoom_in` / `radar_zoom_out` 这两个 action
> 之前**只被代码引用、project.godot 里没定义**，运行时每次按缩放键都报
> `The InputMap action "radar_zoom_in" doesn't exist` —— 玩家根本没法缩放雷达。
> **教训**：加完 action 引用必须回头核对 project.godot 是否真的定义了。
> 核对方法：
> ```bash
> grep -rhoE 'IsAction(JustPressed|JustReleased|Pressed)?\("[a-z_]+"\)' src/ \
>   | grep -oE '"[a-z_]+"' | tr -d '"' | sort -u
> grep -oE '^[a-z_]+=\{' project.godot | tr -d '={' | sort -u
> # 两者做差集; 注意常量形式的 action 名 (如 RadarView 的 ZoomInAction) 抓不到, 要单独看
> ```
---

## 11. 电脑影响与安全边界

### 11.1 磁盘占用上限 —— 硬性

**项目文件夹 `C:\Users\lmh12\Desktop\studio\747` 总大小不得超过 50 GB。**
电脑存储本来就不大，超出会影响电脑运行。

- **每运行一轮都要实测项目大小**：`du -sh .`（必要时 `du -sh tools assets` 看分项）。
- 接近上限时**先清理再干活**，不要等撑爆。
- 清理优先级（从最安全到最激进）：
  1. 已解压完的 `.zip` 安装包（纯冗余，直接删）
  2. 已不再使用的旧版本 SDK（如项目已切到 net10，.NET 8 就是冗余）
  3. 构建中间产物 `.build/` `obj/`（可随时重建）
  4. 用完即删的参考素材（图片/视频，见 §14.4 —— 删前必须登记外链）
  5. Godot 导入缓存 `.godot/`（可重建，但会拖慢首次打开）
- **每次删除前先验证替代品可用**（如删 .NET 8 前确认 net10 能独立构建）。

实测记录（每次更新）：

| 时间 | 项目大小 | 说明 |
|---|---|---|
| 2026-12-18 | 2.9 GB | 首次实测 |
| 2026-12-18 | **1.2 GB** | 删掉 933MB 已解压安装包 + 727MB 冗余 .NET 8 SDK 后，构建验证通过 |

### 11.2 蓝屏事件（背景）

2026-12-17 23:39 电脑蓝屏。查证 Windows 事件日志：`Kernel-Power` ID 41，
Bugcheck `0x0000007A`（KERNEL_DATA_INPAGE_ERROR，磁盘分页读取失败），
Windows 错误报告指认责任模块 **`ClawNet.sys`**（第三方内核驱动，疑似安全客户端 / VPN /
上网行为管理类）。转储在 `C:\Windows\Minidump\121726-17015-01.dmp`。

**结论：与本项目代码无关** —— 项目只往文件夹内写文件、跑 Godot/dotnet/node，
不具备加载内核驱动的能力。但**项目的大量下载是触发因素**：本机被这个有 bug 的网络过滤驱动
反复掐断连接，下载压力大时它崩了。

### 11.3 不要影响电脑的其他应用

运行任务时**不能干扰用户正在用的其它软件**：

- 不去抢占 / 暂停 / 关闭用户的进程。
- 不做全屏独占模式（Godot 用窗口化或无边框，不要独占全屏）。
- 不把 CPU 长时间跑满 —— 编译 / 资源导入这类重活**分批**做。
- 不修改系统级设置（代理、hosts、防火墙、环境变量、注册表、电源计划）。
- **特别小心代理**：用户可能有自己的代理 / VPN（很可能就是 `ClawNet.sys` 所属软件）。
  **不要改动它的配置**；只在本项目的命令行里临时指定，用完即弃，不写进任何配置文件。

### 11.4 下载策略（不要在下件事上浪费时间）

用户明确要求：**用国内源 / 可访问的镜像；多并发探测最快的源；不要在下问题上耗时间。**

**执行方式：**

1. **候选源优先顺序**（国内优先）：
   - npm / Node 生态 → `registry.npmmirror.com`
   - .NET SDK → `aka.ms/dotnet/<ver>/...`（实测可达，但会被截断，必须断点续传）
   - Godot → `downloads.godotengine.org`（官方跳转）
   - 贴图 / 素材 → Poly Haven（CC0）
   - 通用大文件 → 找可达镜像。**本机 `github.com` / `api.github.com` /
     `raw.githubusercontent.com` 全部不通**，不要死磕。
2. **多并发探测**：对同一资源并发试多个候选源，比**首字节 + 前 1MB 的速度**，
   选最快的继续下。用 `curl -w "%{speed_download}"` 或 `--max-time` 限时采样。
3. **断点续传 + 重试循环**：一律 `curl -C -` 配重试循环放后台跑。
   本机实测会被截断在 23MB / 125MB / 171MB 等处，**不要指望一次下完**。
4. **时间盒**：单个依赖连续失败就换源或改用替代方案。
   例：NuGet 拉不到 GodotSharp，就改成直接引用引擎自带 DLL，几分钟解决 —— 不要一直重试。
5. **先想清楚是否真的需要**：能用项目内已有程序集 / 自带工具解决的，就不要下载新东西。

> **与 §11.2 的取舍（重要）**：蓝屏根因是那个网络过滤驱动，理论上"少下、串行下"更安全；
> 但用户明确要求"多并发找最快的源、不要浪费时间"。折中办法：
> **并发只用于探测速度**（每个连接只取几百 KB 采样后立刻断开），
> **真正的大文件传输保持单连接**。既快，又不会同时开多条大流量连接去压那个驱动。

### 11.5 其它边界

- 不改注册表、不装系统服务、不改环境变量、不碰 `C:\Windows`、不装内核驱动、
  不改防火墙 / hosts、不停用户进程。
- 一切依赖留在项目文件夹内（`tools/`、`.build/`）。唯一例外是用户已装的 Blender 5.3。
- Godot 不做无人看管的长时间运行；冒烟测试用 `--headless --quit`，跑完就退。
- 不启动任何开机自启、计划任务、常驻后台进程。
- 发现系统异常（风扇狂转、卡死、蓝屏前兆）→ **立即停手**，先保系统。
---
## 12. 模型 / Blender 工作流要求

### 12.1 Blender 必须保持开启
**模型要一直在 Blender 里显示出来，不关闭**，方便用户随时查看。
不要"跑完脚本就退出 Blender"。Blender 用系统已装的 5.3。

### 12.2 模型不止一个
场景里要有**多个**模型，不只有一个。参考 **Defilade** 的完整细致程度。
**之前建模的产物也要导入 Blender**，累积在同一个场景 / 文件里，不要覆盖丢弃。

> 桌面那两个 `Defilade Demo.url` / `Sword & Banner Demo.url` 只是 **Steam 启动快捷方式**
> （指向 appId 5592220 / 5533850），**不是可下载的素材源**。要参考其具体做法，
> 需要用户提供安装路径或截图，不要当成资源库去下载。

### 12.3 每个模型的交付标准（逐项都要做到）

| 项 | 要求 |
|---|---|
| **模型** | 低模 / 合理面数、干净拓扑（四边面为主、无 N-gon 泛滥、无重叠面）、正确尺度（1 单位 = 1 米）与轴向（Godot: -Z 前, +Y 上） |
| **UV** | 必须展开；无重叠；合理排布（利用率足够，不要碎成几十个岛） |
| **材质贴图** | **PBR**：BaseColor、Normal、Roughness、Metallic |
| **烘焙** | 法线 / AO / 曲率等，按需烘焙并连进贴图 |
| **角色额外** | 骨骼绑定（Armature）、蒙皮权重（自动权重 + 手工修）、动画（至少 Idle / 走 / 跑 / 持枪） |
| **优化项** | LOD（至少 LOD0/LOD1）、碰撞体（简化凸包或 Box）、面数控制 |
| **导出规范** | 命名规范（`SM_<类别>_<名称>_LOD0`）、单位（米）、格式 FBX / GLB |
| **引擎测试** | **导入 Godot 实际验证效果**，不能只在 Blender 里看着对 |

**核心 = 模型 + UV + 贴图材质 + 必要绑定动画 + 优化 + 正确导出。**

细化真实感与角色差异化要求见 §14。

### 12.4 落地位置
- Blender 源文件: `assets/blender/*.blend`
- 导出产物: `assets/models/<类别>/`（.glb 给 Godot 用）
- 贴图: `assets/textures/`（已有 CC0 PBR 贴图，可复用 / 烘焙）
- Blender 脚本: `scripts/blender_*.py`，可重跑
- 外链登记: `assets/EXTERNAL_ASSETS.md`（见 §14.4）

---

## 13. 平台边界

**只做 Windows 桌面端。** 不需要在其它平台运行。

| 项 | 结论 |
|---|---|
| 导出目标 | 仅 Windows Desktop |
| 不做 | Android / iOS / Web(WASM) / Linux / macOS 导出 |
| 因此不必做 | 触屏适配、虚拟摇杆、移动端性能降级档、WASM/SharedArrayBuffer 特殊处理 |
| 依赖 | 只取 win64（已满足：Godot win64、.NET win-x64 SDK） |

---

## 14. 模型质量

### 14.1 真实感与丰富度
模型要**精细化、有真实感**，不是灰盒占位。场景**道具种类要丰富**：
掩体箱、油桶、路障、集装箱、管道、货盘、电线杆、招牌、栏杆、通风口、沙袋、轮胎等。

### 14.2 角色差异化（硬性）
**服装、身材、性别都要有明显区别，不能千篇一律。**

| 维度 | 要求 |
|---|---|
| 体型 | 高/矮、壮/瘦、宽肩/窄肩 |
| 性别 | 明确的男/女体型与服装轮廓 |
| 服装 | 阵营配色差异 + 款式差异（头盔/面罩/战术背心/护膝/背包/靴） |
| 验收 | 30m 外只靠**剪影**就能分辨是哪个角色 |

### 14.3 每轮迭代必须找出可优化点 —— **重点，不许省**

> **每次运行一定还有没完善的地方。必须主动找出来。**
> **不要凭自己想当然。**

固定流程：

1. **自查** —— 对照 §12.3 逐项标准（模型/UV/贴图/烘焙/绑定/LOD/导出）逐条核对，列出缺项。
2. **自查不出来就上网找** —— 网上有参考**图片**和**视频**，也有**道具模型**可下载直接用。
3. **学操作与运行逻辑** —— 参考同类 FPS 的移动手感、开火反馈、HUD 信息层级，据此改进项目。
4. **大文件用完即删** —— 见 §14.4。

### 14.4 大文件处理与外链登记

**原则：参考完就删，但必须留下下载链接。**

| 资源类型 | 处理方式 |
|---|---|
| 图片 / 视频 | 不要下载太大的。**太大的先看/参考，做出成品后删除原文件** |
| 模型 | 放进项目 → 如果太大，**删除模型文件**，但**必须在新建的文件里登记下载链接**，方便需要时再下 |

**登记文件：`assets/EXTERNAL_ASSETS.md`**，每条包含：
资源名 / 类型 / 原始来源 URL / 许可 / 大小 / 是否已入库 / 备注。
已删除的大文件也要登记，注明"已删除，需要时按此链接重新下载"。

---

## 15. 问题记忆文件

**`docs/ISSUES_LOG.md` —— 每次运行项目时必须先读取。**

- 记录所有出过的问题、做得不好的地方，以及对应的**根因与预防规则**。
- 每条格式：**现象 → 根因 → 修复 → 预防措施 → 状态**。
- "预防措施"是重点：要转成可执行规则，同步进 `docs/BUILD_CONTRACT.md` §8（编译坑）
  或本文件（工程约束），而不只是记在 ISSUES_LOG 里。
- 目的：**不重复犯同样的错误**。

---

## 16. 测试方式

**必须在 Godot 里真实模拟玩家操作来测试**，不是只看代码、不是只跑编译。

1. 把项目在 Godot 里跑起来。
2. **模拟真实键鼠输入**：移动 / 跳 / 蹲 / 静步 / 开火 / 换弹 / 切枪 / 近战 / 投掷 /
   下包 / 拆包 / 开大地图 / 标点 / 计分板。
3. 实测中**找出问题**，修改，优化。
4. **找不出问题时**：对比网上视频 —— 看同类游戏怎么做的，我们哪些地方有问题、哪些不够好。
5. 每轮测试结论写进 `docs/ISSUES_LOG.md`。

### 16.1 可以打开 Godot 实际运行 + 实际截图（2026-12-18 用户明确要求）

> 用户原话："游戏实际操作测试的时候可以打开 godot 运行，进行实际操作，
> 并且实际进行截图优化项目。"

- **不限于 `--headless`。** 实际测试时可以**打开 Godot 跑真窗口**
  （`Godot_v4.8-stable_mono_win64.exe --path .` / `--editor`），
  真的用键鼠操作，然后**截图**看效果、对比、找出该优化的地方。
- 截图放到 `assets/reference/screenshots/` 对应目录，并**上传 GitHub**（便于追溯）。
- 仍然遵守 §11 的安全边界：**不全屏独占**、不长时间跑满 CPU、不关用户的其它进程。
  （真窗口测试是用户明确许可的，但别挂着不管。）
- 现在 `.NET 10` 已装到系统目录 `C:\Program Files\dotnet`，
  **不设 `DOTNET_ROOT` 也能直接启动**（详见 §8.34）。

---

## 17. 性能目标

**必须优化代码，让普通笔记本也能完整完美运行。**

| 指标 | 目标 |
|---|---|
| 稳定帧率 | **约 45 FPS** |
| 最低帧率 | **不低于 30 FPS** |
| 目标硬件 | 普通笔记本（集成显卡级别，Intel UHD / Iris Xe 一类） |

规则：
- 每轮迭代**实测帧率**并记录到 `docs/ISSUES_LOG.md`。
- **低于 30 FPS 即未达标**，必须继续优化，不许"先这样"。
- 常用手段：面数控制、LOD、合批/实例化、阴影预算、粒子数量、绘制调用数、
  物理频率、雷达/大地图绘制开销、纹理压缩与分辨率。
- **不能为了帧率牺牲核心玩法与信息呈现的完整性。**

---

## 18. 审查分工 —— 主智能体不做审查（**重点**）

### 18.1 规则

**审查类工作一律交给子智能体做，不由主智能体亲自审。**

主智能体的职责变成**监督与核实**，而不是亲自产出审查结论：

1. **授权**：把子智能体做审查所需的资源都给它 ——
   项目代码路径、需求文档（`docs/PROJECT_MEMORY.md`、`docs/DESIGN.md`、
   `docs/BUILD_CONTRACT.md`）、问题记录（`docs/ISSUES_LOG.md`）、相关文件清单。
2. **子智能体执行**：自己去读代码、读需求、读问题记录，**整理出审查结论**。
3. **主智能体核查**（这是重点，不能省）：
   - 查看子智能体的**记忆**（它引用了哪些文件、哪些行）
   - 查看它的**思维链**（推理过程是否成立、有没有跳步、有没有想当然）
   - **核实真实性**：它说"某文件第 N 行有问题"，就亲自去看那一行是否真是那样；
     它说"违反某条需求"，就亲自去核对那条需求原文
   - **核实方式**：抽查引用、比对原文、必要时亲自跑命令验证（`grep` / `wc -l` / `build`）
4. **确认无误后**才据此修改代码；有问题的结论打回重做或自己纠正。

### 18.2 为什么这样做

| 好处 | 说明 |
|---|---|
| **真实性** | 子智能体独立读代码，不受主智能体既有假设污染；主智能体再交叉核实，双重把关 |
| **效率** | 主智能体不用陷进细节，可以并行推进其它任务 |
| **可追溯** | 思维链留痕，出问题能定位到是哪一步推理错了 |

### 18.3 核查的具体动作（照做，不要偷懒）

对子智能体给出的每一条结论：

- [ ] 它引用的文件**存在吗**？`ls` 一下
- [ ] 它引用的行号/代码**对得上吗**？读那一行
- [ ] 它说的"违反了 X 要求"，**X 的原文**真是那样写的吗？
- [ ] 它给的修复建议**会不会引入新问题**？
- [ ] 涉及编译/性能的结论，**跑一次实测**再采信（clean build，见 §8 第 9 条坑）

**任何一条没核实，就不许直接改代码。**

### 18.4 主智能体仍然亲自做的事

不是所有事都下放。以下仍由主智能体负责：

- 分派任务、给子智能体划定文件所有权边界
- **依赖安装与磁盘清理**（§11.1）
- **实际测试与验收**：`dotnet build`、Godot 运行、帧率实测（§16、§17）
- **共享契约文件的修改**：`src/Core/*`、`src/Game/*`、`src/Combat/UnitBody.cs`
- 接收子智能体完成报告后的**文件落地核对**（`ls` + `wc -l`，见 `ISSUES_LOG.md` B4）
- 维护 `docs/PROJECT_MEMORY.md` 与 `docs/ISSUES_LOG.md`
---

## 19. GitHub 上传与维护规则

### 19.1 上传方式（硬约束）

| 规则 | 说明 |
|---|---|
| **只用 git 协议** | `git push`，**不用** GitHub REST API 逐文件上传 |
| **每 2 小时推一次** | 代码有修改就必须推，不能攒着 |
| **大阶段结束推一次** | 一个里程碑/模块完成立即推 |
| **推送后必须校验** | 见 §19.3 |

### 19.2 大体积参考素材：可以上传

**从网上下载的较大的图片 / 视频 / 网页素材，作为参考用的，现在可以上传到 GitHub。**

- 目的：以后**需要时直接 `git pull` 拉下来**，不用重新下载
  （本机网络对境外源极不友好，重下成本高）。
- 这类文件放在 `assets/reference/` 下，与项目产物分开。
- 仍然遵守 §11.1 的 50GB 磁盘上限；接近上限时先删、并在
  `assets/EXTERNAL_ASSETS.md` 登记外链。
- 注意：GitHub 单文件上限 100MB，单仓建议 < 1GB。视频先压小再传。

### 19.3 推送后的校验（不许只看回显）

推送成功与否**必须**由独立手段复核，至少做两项：

1. `git ls-remote --heads origin` 的远端 HEAD == 本地 HEAD
2. `git ls-tree -r --name-only origin/main` 与本地文件列表 diff，**零差异**

历史教训见 `docs/ISSUES_LOG.md` E4：管道退出码取自 `tail` 导致把失败报成成功。

### 19.4 网络与协议（已踩过的坑）

- **必须走系统代理** `127.0.0.1:10808`：
  `git -c http.proxy=http://127.0.0.1:10808 -c https.proxy=http://127.0.0.1:10808 push ...`
- **绝不修改系统代理设置**，只在单条 git 命令里临时指定。
- 仓库 `FPS-CF` 使用 **SHA-256** 对象格式，本地必须
  `git init --object-format=sha256`，否则报 `mismatched algorithms`。
- 凭证用**系统级凭证管理器**（`credential.https://github.com.helper=manager`），
  Git 天然按 host+username 隔离多账号，不需要额外的隔离目录。

---

## 20. 子智能体使用规则（**重点，之前效率太低**）

### 20.1 任务要"细"而不是"长"

**问题**：之前有子智能体跑了 1.5 小时还没完，速度慢、效率低。

**根因**：任务给得太粗、太大，一个子智能体要自己读一堆文件、想一堆决策、写一堆代码。

**正确做法**：

| 维度 | 要求 |
|---|---|
| **粒度** | 一个子智能体只做**一个明确的小目标**，能在 10-20 分钟内完成 |
| **输入** | 把**它需要的文件路径直接列给它**，不让它自己翻目录找 |
| **契约** | 把接口签名、字段名、命名规范**写死在指令里**，不让它自己设计 |
| **产出** | 明确到"创建这 N 个文件，每个包含 X/Y/Z" |
| **禁止** | 不要求它"顺便优化""顺便重构""顺便检查" |

**一句话**：**任务内容要细、要求要明确完整，而不是让它跑很长时间。**

### 20.2 时间盒

- 单个子智能体目标 **≤ 20 分钟**。
- 预计超过 30 分钟的，**必须拆成多个子任务并行**。
- 发现某个子智能体超时，先判断是"任务太大"还是"卡住了"：
  - 任务太大 → 收回，拆小重派
  - 卡住了 → 收回自己做

### 20.3 上下文自动压缩

**每完成一个大阶段，必须自动压缩一次上下文。**

压缩时机：
- 一个里程碑（M1-M6）完成
- 一个模块（World/Combat/MapUI/Modes/AI/Net）全部文件落地
- 一次大的编译修复完成
- 连续 3-4 个子智能体返回结果后

压缩做法：
- 把结论写进 `docs/PROJECT_MEMORY.md` 的「进度」小节
- 把新踩的坑写进 `docs/ISSUES_LOG.md`
- 把接口契约写进 `docs/BUILD_CONTRACT.md`
- **然后靠文件恢复上下文，不靠对话记忆** —— 这也是为什么这些文件必须持续维护

### 20.4 派单模板（照抄，别自由发挥）

```
目标：<一句话，一个可验证的产物>

必读文件（只读这些，不要去翻别的目录）：
  - <路径1>
  - <路径2>

你要创建的文件（且仅这些）：
  - <路径A>：<包含哪些类/函数，签名是什么>
  - <路径B>：<...>

硬性约束：
  - <具体规则，如命名、单位、API 版本>
  - <禁止事项>

不要做：
  - <明确排除的范围>

交付：文件清单 + 每个文件的公开 API 摘要
```

---

## 21. 子智能体运营循环（**重点，之前只会"开"或"收"，不会"换"**）

### 21.1 核心原则

**要善用子智能体，多开几个并行；主智能体负责监督；
验收通过一个就立刻关掉它、马上补开一个新的 —— 池子保持常满。**

**反面做法（明确禁止）**：
- ❌ 只开不开（任务堆着不派）
- ❌ 开了、收过了、关了就关了，**不再补开新的**（产能白白流失）

### 21.2 主智能体的监督循环

对**每一个**完成的子智能体，按顺序执行：

```
┌─ 1. 读取它的详细信息
│     · 产出文件清单
│     · 它声称做了什么
│
├─ 2. 读取它的思维链 / 思考过程
│     · 推理是否成立
│     · 有没有跳步、想当然、编造
│
├─ 3. 读取历史记录
│     · 它实际执行了哪些操作
│     · 有没有绕过约束、改不该改的文件
│
├─ 4. 核查修改与优化是否正确
│     · 文件是否真的存在（ls）
│     · 行数是否合规（wc -l, <2000）
│     · 是否只动了名下文件
│     · 引用的类型/API 是否真实存在
│
├─ 5. 真实性测试
│     · dotnet build 实测
│     · 能跑就跑起来验证
│     · **不信它的自述，只信实测输出**
│
└─ 6. 判定
      ├─ 正确 → 关闭该代理 → **立刻补开一个新代理**（填回池子）
      └─ 有问题 → 打回重做 / 收回自己做 → 同样补开新代理
```

### 21.3 池子管理

- **同时在线的子智能体数量保持在 3 个**（受用户此前约束：最多 3 个子智能体 + 1 主智能体）。
- 任何一个完成或被收回 → **立即派下一个**，不让名额空着。
- 派单内容按 §20.4 模板，粒度小（≤20 分钟）。

### 21.4 为什么必须"验收后补开"

子智能体的产能是**并行**的。收工后不补开，等于把并行度降回 1，
主智能体就得串行做完剩下的活 —— 这正是之前效率低的直接原因之一。

### 21.5 与审查分工的关系

§18 规定"审查类工作交给子智能体，主智能体只核查其真实性"。
本节的监督循环是它的**执行机制**：
主智能体不亲自审，但**必须逐条核实**子智能体的产出、思维链、历史操作与实测结果。

---

## 22. 会话启动必读（**每次会话第一件事**）

**接手本项目时，必须按顺序读取以下文件，缺一不可：**

| 顺序 | 文件 | 读什么 |
|---|---|---|
| 1 | `docs/ISSUES_LOG.md` | **全部读完**。已记录的坑不许再踩 |
| 2 | `docs/PROJECT_MEMORY.md` | 全部读完。需求边界、约束、进度 |
| 3 | `docs/BUILD_CONTRACT.md` | §6 已知 C# 坑、§7 验收纪律、§8 反复踩的坑 |
| 4 | `docs/DESIGN.md` | 8 段式交付文档，了解整体架构 |

**为什么必须这样**：本项目已经因为"没读问题记录"重复踩过多次同样的坑
（批量正则改坏文件、猜仓库名、猜 SHA 算法、编造 Token）。
这些教训的代价都是几十分钟到几小时。

**同时读自动记忆**：`MEMORY.md` 索引里的全部条目。

---

## 23. 本地存不下的文件 → 上传 GitHub

### 23.1 认知纠正

**GitHub 不是"存不了超过 100MB 的文件"。** 真实规则：

| 限制 | 实际行为 |
|---|---|
| 单文件 > 100MB | **可以推送**，但网页端**无法查看/预览** |
| 单文件 > 50MB | 推送时会收到警告，但仍然成功 |
| 单仓 > 1GB | 会收到警告，建议清理 |
| Git LFS | 单文件可达 2GB（免费额度 1GB/月带宽） |

**所以**：大的参考视频、大图、模型文件，**即使超过 100MB 也能上传**，
只是不能在网页上点开看。**这完全不妨碍"存下来 + 以后 pull 下来用"这个目的。**

### 23.2 执行规则

**本地存不下 / 不想占本地磁盘的文件，一律上传到 GitHub。**

- 大体积参考素材（视频/图片/模型）→ 放 `assets/reference/`，**照常提交推送**
- 即使 >100MB 也推 —— 网页看不了不影响使用，`git pull` 下来即可
- 如果单个文件实在过大（>1GB）或仓库总量过大，才考虑 Git LFS
- 仍然记录在 `assets/EXTERNAL_ASSETS.md`（来源 URL / 许可 / 大小 / 用途）

### 23.3 与磁盘上限的关系

§11.1 的 50GB 上限针对**本地磁盘**。上传 GitHub 后：
- **可以从本地删除**，需要时 `git pull` 拉回
- 这是"本地存储 + 云端归档"的正常配合，不矛盾

---

## 24. 建模质量对比法（**项目一定有不完善之处，必须找出来**）

### 24.1 核心认知

> **项目一定是有不足之处的。** 不要假设"这版可以了"。
> 每轮都要主动找出问题和不足 —— 这是硬性要求（也见 §14.3）。

### 24.2 对比法流程

**构建模型时，截图 → 与网上参考对比 → 找出不足。**

```
1. 建模
     ↓
2. 在 Blender / Godot 里截图
   (Blender: bpy.ops.render.opengl 或视口截图; Godot: 运行中截图)
     ↓
3. 找参考
   · 网上同类项目的图 / 模型 / 视频
   · 参考 Defilade 这类成熟作品的细致度
   · 同类型 FPS 的运行逻辑、UI、手感
     ↓
4. 逐项对比, 找不足
   · 面数与拓扑是否干净
   · UV 是否有重叠、利用率是否够
   · PBR 贴图是否到位 (BaseColor/Normal/Roughness/Metallic)
   · 烘焙 (法线/AO/曲率) 是否做了
   · 尺度与轴向是否正确
   · 角色是否有差异化 (体型/性别/服装/剪影)
   · LOD / 碰撞体 / 面数控制
     ↓
5. 列出问题清单 → 写进 docs/ISSUES_LOG.md
     ↓
6. 修复 → 再截图 → 再对比 (循环)
```

### 24.3 截图存放

- 建模过程截图: `assets/reference/screenshots/build/`
- 与参考的对比图: `assets/reference/screenshots/compare/`
- 这些截图**也要上传 GitHub**（见 §23），便于以后追溯

### 24.4 大素材的处理

按 §23.2：大视频/大图**照常上传 GitHub**，本地存不下就删，
需要时 pull 回来。参考完不要舍不得删 —— 云端有备份。

### 24.5 每轮必须产出的东西

每轮建模迭代结束时，必须能回答：
1. 这一轮**找出了几处不足**？（必须 >0）
2. 修了几处？
3. 还剩哪些没修？为什么？

**如果某一轮"找不出问题"，说明对比得不够 —— 要去找更多参考再比。**

**测试清单（新增两项）**：
| 脚本 | 验什么 |
|---|---|
| `tests/SmokeTest/pausegate.gd` | 暂停闸门接上 + 暂停阻断输入 + 恢复放开 |
| `tests/SmokeTest/netmode.gd` | 勾选网络同步后回环握手真的发生 |

用法同其他测试：临时把 `run/main_scene` 指过去，跑完**改回** `res://scenes/main_menu.tscn`。

### 9.2 跑测试**不要**再改 `project.godot`（第十六轮，见 ISSUES_LOG §AB）

Godot 支持 `--scene <path>` 覆盖 `run/main_scene`，**实测生效**：

```bash
$GODOT --headless --path . --scene tests/SmokeTest/map2.tscn
# [Map2] 地图: 盐厂回廊 (saltworks_arcade) — 本次按请求载入
# 而 project.godot 里写的仍是 main_menu.tscn, 一个字节都没改
```

以前"改配置跑测试再改回来"的流程**整条取消**。
配置文件被改坏过太多次（`radar_zoom_out` 的双大括号、`main_scene` 忘还原），
这些风险一次性没了。

`package.json` 已补齐全部入口：
`npm run smoke` / `test:play` / `test:map2` / `test:mode2` /
`test:bomb` / `test:pausegate` / `test:netmode` / `test:perf`
（仍需先 `export DOTNET_ROOT=...`）。

> **"文档里写的命令"必须真跑一次。**
> `package.json` 里的脚本从项目建立起没人执行过，三个全是坏的
> （裸 `dotnet` 命令、非 mono 的 Godot、不存在的场景文件）；
> 而 §9 记的命令是手工敲的，一直是对的。
> **两套命令并存时，坏的那套不会自己暴露**，直到有人照着它做。
>
> `--help` 值得多读一遍：`--scene` 一直在那里，
> 我们却手工改配置文件改了好多轮。

### 9.3 `npm run` 在 Windows 上要 `.npmrc`（第十六轮，见 ISSUES_LOG §AB6）

`npm run` 在 Windows 上**默认走 cmd.exe**，它既跑不了 `./tools/...`，
也把 `--path .` 里的 `.` 当成命令名：

```
'.' 不是内部或外部命令，也不是可运行的程序
```

**解法**：项目内新增 `.npmrc`（**不碰任何系统/用户级 npm 配置**）：
```
script-shell=bash
```

试过的三条路：
| 尝试 | 结果 |
|---|---|
| 路径加 `./` | ✗ cmd 仍认不出 `--path .` 的 `.` |
| 全改绝对路径 | ✓ 但写死本机路径，换机器就废 |
| **`.npmrc` 写 `script-shell=bash`** | ✓ 两条都没问题且可移植 |

> **批量改配置后用正则时要整份读一遍。**
> 我替换 `package.json` 时把可执行文件名写重了两遍，
> 只看 diff 的一行没看出来。

### 8.17 新增测试入口 `npm run test:weapons`（第十七轮）

`tests/SmokeTest/weapons.gd` 验验收清单 §8.1 第 9 项
（"4 主 + 2 副 + 2 近战 + 2 投掷可切换，参数来自配置表"）：

- 四个槽位的 WeaponInstance 都装上了（用 MagSize/MaxReserve 非全零作代理 ——
  **不能读 `w.get("Def")`**，WeaponDef 是纯 C# 类，GDScript 读不到，见 §8.7）
- 持近战时 `AmmoApplicable == false` 且 `MagAmmo == -1`（§8.15）
- 切回枪械后恢复
- 1→2→3→4→1 走一圈，**四个槽号都必须出现过**

实测通过，并抓到了 §AC 那个"刀显示 30/120"的 bug。

### 8.32 注释里的"保守"必须回到代码核对返回值方向（§AM1）

`BotPerception.MapLosFallback` 里有一行：

```csharp
if (map == null) return true;   // 没有任何几何信息时保守判为不通视
```

返回 `true` 在 `HasLineOfSight` 的语义里是 **通视**，即"看得穿一切" ——
与注释说的完全相反。已改成 `return false`。

**为什么会写反**：同一个"保守"在两类 bool 函数里含义相反 ——
`CanFire()` 返回 true = 放行，`IsBlocked()` 返回 true = 拦下。
写的人心里想的是"拦住"，读的的人以为函数名是前者。

**纪律**：
1. 看到注释里有"保守 / 安全 / 兜底"这类词，**去看返回值**，不要信词。
2. 判断方向只看函数名与调用方，不看注释。
3. 更根本的：兜底分支的正确取值应当由"**降级时哪种行为对玩家更公平**"决定。
   视线判定的降级答案永远是"不通视"（机器人停下来等），
   绝不能是"通视"（机器人隔墙开枪）。

### 8.33 自检手段本身也要自检（§AM4）

给"降级计数"加了一条运行期日志 `0 次降级 => 全部走物理射线`。
但这条日志**分不清两种情况**：

- 真的没降级（好）
- 探针根本没接上、读的是空集合（坏）

两者输出**一字不差**。这正是 §AL3 的"静默降级"，只不过降级的对象
从"游戏逻辑"变成了"我的验证手段"。

**做法**：在装配完成后主动逼每个单位走一次兜底路径，
确认探针那条路真的能读到非零总量；把这部分基线增量单独记下来
（`SelfTestBaseline`），运行期判定减掉它。

**这次真的抓到了东西**：自测第一版写在 `AttachBot` 里，
而装配顺序是 `SpawnUnits`（建机器人）→ `SetupHud`（建探针），
所以那时 `_whProbe` 还是 null，`if` 直接短路，**自测一次都没跑成**。
是 `VerifyAssembly` 的新断言报 `0/9 成功` 才暴露的，不是读代码看出来的。

**纪律**：每写一条"某某检查通过"的日志，先问一句 ——
**它能不能在检查根本没接上时也打出同样的话？** 能，就是假通过。

### 8.34 Godot **编辑器**找不到 .NET 10 —— 已彻底修复（系统级合并安装 .NET 10，2026-12-18）

用户反馈：双击打开 Godot 编辑器弹
"Failed to load .NET runtime … Please install the .NET SDK 10.0 or later"。

**根因**：
- 系统 `C:\Program Files\dotnet` 只有 **8.0.31** 运行时、**没有 SDK**；
- .NET 10 全在项目内的 `tools/dotnet10`（SDK 10.0.405 / 运行时 10.0.16）；
- 命令行能跑是因为**每次显式设了 `DOTNET_ROOT`**（§8.5）；
- 双击启动的编辑器**没有这个变量**，于是按标准位置找，找不到。

**修法**（用户已同意，2026-12-18 执行）：

```
setx DOTNET_ROOT "C:\Users\lmh12\Desktop\studio\747\tools\dotnet10"
```

- 影响范围：**仅当前 Windows 用户**（`HKCU\Environment`），不动系统级、不需管理员权限；
- 撤销：`setx DOTNET_ROOT ""`；
- **改之前确认过原本没有这个变量**（是新增不是覆盖）；
- **改之后要重开 Godot 编辑器**才生效（进程启动时读一次）。

验证：`dotnet --list-runtimes` 用该变量能列出 `Microsoft.NETCore.App 10.0.16`。

> **命令行能跑 ≠ 编辑器能跑。** 两者的环境变量来源不同：
> 命令行继承当前 shell（本项目每个命令都显式 `export DOTNET_ROOT`），
> 而双击启动的进程读的是**注册表里的用户/系统环境**。
> "我这儿一直是好的"这类结论只对**同一种启动方式**成立。

**2026-12-18 22:20 彻底修复（系统级合并安装）**：
- 设了用户级 `DOTNET_ROOT` 后用户仍偶尔看到弹窗。排查发现 Explorer 环境里已有该变量、
  双击正常；弹窗来自 **00:19 启动的旧 Windows Terminal / Claude Code 会话** ——
  进程环境里没有 `DOTNET_ROOT`，其后台测试循环漏了显式 `export`，
  导致无头 Godot 每次启动都弹原生 ".NET runtime" 对话框（`--headless` 也拦不住弹窗）。
- 经用户同意，用管理员权限把 `tools\dotnet10` **合并复制**到 `C:\Program Files\dotnet`
  （robocopy /E，保留原有 8.0.31；不删 `tools\dotnet10`）。
- 验证（不设 `DOTNET_ROOT`）：
  - `C:\Program Files\dotnet\dotnet.exe --list-sdks` → `10.0.405`
  - `--list-runtimes` → `Microsoft.NETCore.App 8.0.31` 与 `10.0.16` 共存
  - 最小 C# 项目跑 `Godot_v4.8-stable_mono_win64.exe --headless --path <tmp> --quit`
    → exit 0，无弹窗。
- 现在任何旧/新进程都会从系统默认位置找到 .NET 10，**无需关闭 Claude Code**，
  也不依赖 `DOTNET_ROOT`（用户级变量仍保留，无副作用；文档与测试命令里的显式 export 仍兼容）。

---

## 25. 死代码规则（2026-12-18 用户要求）

> 用户原话："死代码要反复检查是否是没有接入或者应用使用，反复检查。"

**看到没人调用的方法 / 没人读的字段 / 没人用的配置键：
第一反应是"它本该被接上"，不是"删掉算了"。**

历史上这个项目的缺陷绝大多数都是"实现了但没接线"而不是"多余的代码"：

- `NoteKill(int,int)` 零调用 → 计分板击杀列永远是 0（补了订阅才好）
- `SelfCheckProblemCount` 没人读 → 断言永远通过
- `BackstabMult` 读了没人用 → 背刺倍率写死
- `max_health` 配置没灌进 `UnitBody` → 改配置无效
- `AudioBus.Allow()` 零调用 → 12/秒限流没人用
- `AddScore` 没有闸门、`Scoreboard` 没订阅 `Bus.Kill`……

**核查顺序**：
1. 有没有**同类的活实现**？（有 → 可能是被取代的旧路径，才考虑删）
2. 有没有**本该调用它的地方**漏了接线？（→ 补接线，不是删）
3. 确认既无人用也无人该用 → 才删，并**写明理由**。

删之前不查就删会把功能删掉（`melee_damage` 三个键是**核对过 weapons.yaml 那条路
真的生效** 之后才删的）。

---

## 26. 相机与朝向不变量（2026-12-19，§CR 实测五连之后）

- `PlayerCamera` 必须挂在 `UnitBody`(Node3D) 下 —— `PlayerController` 是普通 Node，
  Node3D 的直接父节点若是普通 Node 会被 Godot 当作**顶层节点**
  （GlobalTransform==LocalTransform，不继承身体位置/朝向；实测 cam 恒在 (0,1.6,0)）。
  判定：`cam.get_parent() == body`；`cam.GlobalPosition ≈ body.GlobalPosition + (0,1.6,0)`。
- 身体 `GlobalRotation.y = yaw`（局部 +X = 契约 forward）。相机局部 rotation =
  `(PitchDeg + recoilPitch, recoilYaw − 90°, 0)`；`PitchDeg>0 = 抬头`（鼠标上移）。
  相机局部 position = `(0, eye + bobY, bobX)`（bobX 在 Z 上 = 屏幕右方）。
- `RecoilModel.CurrentOffsetDeg`: X=水平偏航, Y=垂直俯仰（正=抬枪）。
- 出生朝向：`CreateUnit` 写 `body.GlobalRotation.y = atan2(to.Y, to.X)`
  （俯视 to = 中心−自身），`PlayerController._Ready → Camera.ResetView(rad_to_deg(body.GlobalRotation.Y))`。
- 雷达（随玩家旋转）：`_smoothYaw → WrapPi(π/2 − local.Yaw)`，
  `WrapPi(a) = a − Tau·Floor((a+π)/Tau)`；`target=π/2−yaw` 已含"俯视→画布"的 Y 翻转。
- 视图模型：`PlayerCamera.ViewModel` setter 负责 Reparent 到相机并只显示活动槽；
  基准位腰射 (0.17,−0.16,−0.42) / 开镜 (0,−0.05,−0.30)；武器状态动作只写 `Cam.ViewModelExtra`。
- 回归：`tests/SmokeTest/aimcamera.tscn`（相机挂载/位置/射线=契约前向/鼠标 yaw+pitch 符号/
  出生朝向/雷达收敛+最短路径）。

---

## 27. 导航图与高度图不变量（2026-12-19，§CW 之后）

- **高度图只有一份**: `MapData.GroundHeightAt(map, topDown)`（floors top 与 boxes top / 坡道插值取最高）。
  AI 建图 (`BotNavigator.GroundHeightAt` 委托它)、复活 (`MatchMode.FloorHeightAt`)、
  初始出生 (`MatchRunner.PickSafeSpawnFor` / `AttachController`: `GroundHeightAt + 0.1`) 全部走它。
  不要再写死 `y = 0.1` 或只看 `Floors`。
- **上/下层用 2.5D 表示**: 俯视同 (x,y) 只能有一层地面。所以地图里"能走上去的台面"必须是
  `walls` 里的 `platform` 盒体 (bottom 0, top = 台面高)，不能是 `floors` 薄板（薄板下方空间导航看不见，
  出生/复活高度还会打架）。盐厂 `p_up_n/p_up_e/p_up_s` 就是按这条重做的。
- **`platform` 材质 = blocks_sight:false → 不写 SolidCells；其他带 blocks_sight 且高 ≥1.2 的盒体
  无论埋在台体里还是架在台上，都会按俯视投影把整格标实心** (w_shop_4 曾因此把北回廊拦腰截断)。
- **`BotNavigator` 自动栅格**: 建图时按 `LatticeSpacing = 1.0` 整数格点补点（手写节点在前、无标签）。
  三条不变量：`LatticeMinNodeDistance < LatticeSpacing`（否则退化棋盘格）；门洞净空靠整数格点
  恰好落在 2 格门洞的中线；栅格点过滤用 9 偏移 SolidCells + 非 platform 盒体顶 + 邻域高差 ≤ MaxStepHeight。
  连边上限：手写-手写 22 m，含栅格点 2.1 m。
- **`GroundHeightAlong` 返回 max|h − h0|**（不是终点−起点），`Simplify` 与建图共用 →
  非坡道段不得中途踩上掩体/台面。
- **`NearestNodeIndex` 优先主连通分量**（`ComputeComponents` 缓存）。孤点（物理复核剔光边 / 手写错位点）
  不得成为 A* 起终点。
- **共享模板复核**: 实例 attach 时是深拷贝；模板复核后其他实例调 `VerifyWithPhysics` 会
  `AdoptVerifiedGraphFrom(template)` 换成剔过边的图。
- **验收**: `smoke` (货场) 与 `map2` (盐厂) 都断言 `[NavCheck]`：全部机器人 `NavVerified`、
  `NavComponentCount == 1`、`NavMainComponentSize == NavNodeCount ≥ 100`、
  `NavProbePathPoints(红出生, 蓝出生) ≥ 2`（盐厂蓝方在东回廊 3.2 m 台面，必须经塔楼登台）。
  当前：货场 2693 节点 / 20662 边；盐厂 1656 节点 / 12546 边 (复核后)。
- **手写 nav 节点放置**: 别贴在掩体/台体的棱线 (整数边界) 上，别落在贴边实心格里，别放在箱顶
  （贴棱射线会被物理复核削光 → 孤点）。新点放好后跑一次看 `[Nav][健康度]` 是否仍然"全图连通 ✓"。
