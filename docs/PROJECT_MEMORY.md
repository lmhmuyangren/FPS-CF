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

- **除 AI 模块外全部编译通过**（0 error）
- AI 模块 88 个错误：主要是 `using IronFlow.Combat;` 缺失 + `readonly struct` 字段
  未加 `readonly`。等子智能体写完再单点修。
- TypeScript 层 `tsc --noEmit` **通过**。

### 主智能体已踩的坑（勿重复）
见 `docs/BUILD_CONTRACT.md` §7：**子智能体还在写文件时不要对同一批文件跑批量正则替换**。
曾因"快速清错"批量改 10+ 文件，把正在写的文件改破，错误数从 29 涨到 564。

### 待办（主智能体）
- [ ] G 装配层: `src/Game/{GameSession,GameConfig,GameBootstrap,GameEvents}.cs` + `scenes/*.tscn`
- [ ] `dotnet build` 全量编译 + 修错
- [ ] Godot headless 冒烟测试
- [ ] TypeScript 层 `ts/` + `npm run ts:check`
- [ ] 交付文档 8 段式（需求理解/架构/数据结构/大小地图方案/状态机/伪代码/里程碑/验收清单）
- [ ] `README.md` + 操作说明

---

## 9. 常用命令

```bash
# 编译
tools/dotnet/dotnet.exe build IronFlow.csproj -c Debug

# 打开编辑器
tools/godot/Godot_v4.8-stable_mono_win64.exe --editor --path .

# 运行
tools/godot/Godot_v4.8-stable_mono_win64.exe --path .

# headless 冒烟测试
tools/godot/Godot_v4.8-stable_win64.exe --headless --path . --quit

# TypeScript 检查
tools/node/node_modules/.bin/tsc --noEmit -p tools/tscheck/tsconfig.json

# 重新拉贴图
python -I scripts/fetch_textures.py
```

## 10. 操作键位（`project.godot` 已定义）

WASD 移动 / 空格跳 / Ctrl 或 C 蹲 / Shift 静步 / 左键开火 / 右键瞄准 / R 换弹 /
V 近战 / G 投掷 / E 下包拆包 / 1-4 切枪 / Q 上一把 / **M 大地图** / Tab 计分板 /
鼠标中键 标点 / 右Alt 雷达旋转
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

---## 12. 模型 / Blender 工作流要求（用户明确要求）

### 12.1 Blender 必须保持开启
**模型要一直在 Blender 里显示出来，不关闭**，方便用户随时查看。
不要"跑完脚本就退出 Blender"。Blender 用系统已装的 5.3（`D:\Program Files\Blender Foundation\Blender 5.3`）。

### 12.2 模型不止一个
场景里要有**多个**模型，不只有一个。参考 **Defilade**（Steam appId 5592220）的完整细致程度。
**之前建模的产物也要导入 Blender**，累积在同一个场景/文件里，不要覆盖丢弃。

### 12.3 每个模型的交付标准（逐项都要做到）

| 项 | 要求 |
|---|---|
| **模型** | 低模 / 合理面数、干净拓扑（四边面为主、无 N-gon 泛滥、无重叠面）、正确尺度（1 单位 = 1 米）与轴向（Godot: -Z 前, +Y 上） |
| **UV** | 必须展开；无重叠；合理排布（利用率足够，不要碎成几十个岛） |
| **材质贴图** | **PBR**：BaseColor、Normal、Roughness、Metallic（Godot 4 用 Metallic+Roughness 或 Specular+Roughness，本项目用 Metallic/Roughness） |
| **烘焙** | 法线 / AO / 曲率等，按需烘焙并连进贴图 |
| **角色额外** | 骨骼绑定（Armature）、蒙皮权重（自动权重 + 手工修）、动画（至少 Idle / 走 / 跑 / 持枪） |
| **优化项** | LOD（至少 LOD0/LOD1）、碰撞体（简化凸包或 Box）、面数控制 |
| **导出规范** | 命名规范（`SM_<类别>_<名称>_LOD0`）、单位（米）、格式 FBX / GLB |
| **引擎测试** | **导入 Godot 实际验证效果**，不能只在 Blender 里看着对 |

**核心 = 模型 + UV + 贴图材质 + 必要绑定动画 + 优化 + 正确导出。**

### 12.4 落地位置
- Blender 源文件: `assets/blender/*.blend`（每个模型一个 .blend，或分组的场景文件）
- 导出产物: `assets/models/<类别>/`（.glb 给 Godot 用）
- 贴图: `assets/textures/`（已有 CC0 PBR 贴图，可复用/烘焙）
- Blender 脚本: `scripts/blender_*.py`，可重跑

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

---## 13. 平台边界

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