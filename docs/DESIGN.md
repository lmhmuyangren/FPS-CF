# 铁流行动 / IRONFLOW PROTOCOL — 交付文档

> 原创竞技 FPS 原型。所有名称、美术、音频、地图布局、武器数值均为原创，
> 不使用 CrossFire 的商标、LOGO、角色、武器名、地图名、美术、音频或 UI 贴图。
> 贴图素材来源为 Poly Haven（CC0 公有领域），清单见 `assets/textures/CREDITS.md`。

按需求要求的顺序组织：

1. [需求理解与范围边界](#1-需求理解与范围边界)
2. [系统架构与模块划分](#2-系统架构与模块划分)
3. [数据结构与配置表字段](#3-数据结构与配置表字段)
4. [小地图 / 大地图实现方案](#4-小地图--大地图实现方案)
5. [核心玩法流程与状态机](#5-核心玩法流程与状态机)
6. [关键代码结构](#6-关键代码结构)
7. [里程碑计划](#7-里程碑计划)
8. [验收清单](#8-验收清单)

---

## 1. 需求理解与范围边界

### 1.1 要做什么

一款**快节奏、强对抗、信息反馈清晰**的第一人称射击原型，体验节奏对齐 CF 类竞技 FPS，
但所有内容原创。核心可交付：

| 维度 | 交付内容 |
|---|---|
| 玩法模式 | 团队竞技（红蓝、固定复活、击杀计分）+ 爆破模式（回合制、A/B 包点、下包/拆包） |
| 地图 | 2 张原创紧凑对抗图（断轨货场 / 盐厂回廊），支持 5v5 ~ 16v16 |
| 武器 | 4 主武器 + 2 副武器 + 2 近战 + 2 投掷物，全部参数走配置表 |
| 地图 UI | HUD 常驻小地图 + M 键展开战术大地图，**数据同源** |
| UI/HUD | 准星、生命/护甲、弹药、武器栏、击杀信息、比分、回合时间、C4 状态、受击方向 |
| AI | 机器人巡逻 / 追击 / 射击 / 守点 / 复活后重新行动 |
| 网络 | 房间/队伍/比分/复活/击杀/下包/拆包/回合状态同步原型 + 延迟补偿 + 防作弊接口 |

### 1.2 明确不做（范围边界）

需求写明"设计范围严格等于本提示词需求"，因此**不做**：

- ❌ 任务系统、剧情系统、对话系统
- ❌ 开放世界、大地图探索、无缝加载
- ❌ 养成、天赋树、皮肤经济、赛季通行证
- ❌ 排位匹配、账号系统、反作弊服务端
- ❌ 生化/幽灵模式**只在架构上留扩展位**，不投入实现（需求标注为"可选，且不得影响前两种模式完成度"）

### 1.3 关键约束的理解

**"不得无条件全图透视"** —— 这条被实现为一条硬规则而非软约定：
敌人只有被 6 种来源之一感知过（视野 / 脚步声 / 枪声 / 我方被打 / 队友报点 / C4 蜂鸣），
才会在小地图与大地图上留下标记。数据层面用 `UnitIntel.Known`（`IntelSource` 位标志）表达，
`Known == IntelSource.None` 的敌人**任何 UI 代码都不允许绘制**。见 §4.4。

**"打开大地图不得破坏公平性"** —— 大地图默认**不暂停**世界（`ShouldFreezeWorld = false`）。
单机练习模式下可以人为开启暂停，但那是单机便利开关，不是网络对战行为。

**"如只做单机原型，必须明确标注并保留网络接口"** —— 本项目**默认走单机 + 回环网络**：
`LocalLoopbackTransport` 是真实可跑的路径（带模拟延迟/抖动/丢包，真正走 tick/ack/回滚时序），
UDP/ENet 传输是完整可编译的实现但默认不接入主场景。README 中明确标注。

---

## 2. 系统架构与模块划分

### 2.1 分层

```
┌─────────────────────────────────────────────────────────┐
│  表现层  src/UI/  src/MapUI/                            │
│  HUD / 击杀播报 / 受击方向 / 计分板 / 雷达 / 战术大地图   │
└───────────────────────┬─────────────────────────────────┘
                        │ 只读 RuntimeState + MapData
┌───────────────────────▼─────────────────────────────────┐
│  规则层  src/Modes/                                     │
│  团队竞技 / 爆破 / 回合状态机 / 比分 / 复活调度           │
└───────────────────────┬─────────────────────────────────┘
                        │ 读写 UnitBody + RuntimeState
┌───────────────────────▼─────────────────────────────────┐
│  模拟层  src/Player/ src/Combat/ src/AI/ src/World/     │
│  移动 / 武器 / 命中判定 / 后坐力 / 投掷物 / 机器人 / 地图 │
└───────────────────────┬─────────────────────────────────┘
                        │
┌───────────────────────▼─────────────────────────────────┐
│  同步层  src/Net/                                       │
│  传输 / 快照合并 / 插值 / 延迟补偿 / 防作弊钩子           │
└───────────────────────┬─────────────────────────────────┘
                        │
┌───────────────────────▼─────────────────────────────────┐
│  内核    src/Core/  src/Game/                           │
│  RuntimeState(地图数据唯一源) / MapData / 配置表 / 事件总线│
└─────────────────────────────────────────────────────────┘
```

### 2.2 模块与文件归属

| 模块 | 目录 | 职责 | 关键文件 |
|---|---|---|---|
| 内核 | `src/Core/` | 地图数据、运行时状态、武器数据、YAML 解析 | `RuntimeState.cs` `MapData.cs` `MapLoader.cs` `WeaponDef.cs` |
| 装配 | `src/Game/` | autoload 会话、配置载入、事件总线、对局装配 | `GameSession.cs` `GameConfig.cs` `GameEvents.cs` `MatchRunner.cs` |
| 世界 | `src/World/` | 地图几何生成、材质库、可破坏掩体、烟雾体积 | `MapBuilder.cs` `MapMaterialLibrary.cs` `DestructibleProp.cs` `SmokeVolume.cs` |
| 玩家 | `src/Player/` | 移动状态机、镜头、输入 | `PlayerController.cs` `PlayerCamera.cs` |
| 战斗 | `src/Combat/` | 单位契约、武器实例、命中判定、后坐力、投掷物 | `UnitBody.cs` `WeaponInstance.cs` `HitscanResolver.cs` `RecoilModel.cs` `ThrowableProjectile.cs` |
| 地图 UI | `src/MapUI/` | 雷达、战术大地图、标记存储、共享绘制原语 | `RadarView.cs` `TacticalMapView.cs` `MapMarkerStore.cs` `MapTheme.cs` |
| 模式 | `src/Modes/` | 规则、回合状态机、胜负判定 | `MatchMode.cs` `TeamDeathmatch.cs` `Demolition.cs` `MatchOutcome.cs` |
| UI | `src/UI/` | HUD、击杀播报、受击方向、计分板、主菜单 | `HudRoot.cs` `KillFeed.cs` `DamageIndicator.cs` `Scoreboard.cs` `MainMenu.cs` |
| AI | `src/AI/` | 机器人感知、导航、决策 | `BotPerception.cs` `BotNavigator.cs` `BotBrain.cs` |
| 网络 | `src/Net/` | 传输、协议、快照合并、延迟补偿、防作弊 | `NetContracts.cs` `NetTransport.cs` `LocalLoopbackTransport.cs` `SnapshotMerger.cs` `LagCompensation.cs` `AntiCheatHooks.cs` |

### 2.3 解耦手段

模块之间**不互相引用具体类型**，只依赖三样东西：

1. `RuntimeState` —— 地图/UI 的唯一数据源
2. `MapData` —— 只读地图几何
3. `EventBus`（`src/Game/GameEvents.cs`）—— 单向广播

装配顺序集中在 `MatchRunner._Ready()`：地图几何 → 模式规则 → 单位 → 网络 → HUD。
这样替换任何一个模块都不需要改动其它模块。

---

## 3. 数据结构与配置表字段

### 3.1 配置表清单

| 文件 | 内容 |
|---|---|
| `data/config_global.yaml` | 玩家移动/生命/视角、投掷物物理、C4 计时、比赛计时、AI 参数、计分权重、队伍名 |
| `data/weapons.yaml` | 全部武器的完整参数 |
| `data/materials.yaml` | 灰盒材质（同时驱动 3D 外观**与**雷达配色）+ POI 种类样式 |
| `maps/*.yaml` | 每张地图的几何、POI、出生点、导航点、预置路线 |

### 3.2 武器字段（`data/weapons.yaml`）

```yaml
KVR-9 锐隼 / RAVEN-9:
  slot: primary            # primary / secondary / melee / throwable
  display_name: "KVR-9 锐隼"
  class: assault_rifle     # 用于按职业挑选默认枪
  damage: 31               # 命中躯干基础伤害
  rpm: 640                 # 每分钟射速
  mag: 30                  # 弹匣
  reserve: 120             # 备弹
  max_reserve: 180
  penetration: 42          # 穿透力 0-100
  headshot_mult: 3.4       # 爆头倍率
  fire_mode: auto          # auto / semi / bolt
  bolt_time: 0             # 栓动枪拉栓时间
  recoil_v: 1.05           # 单发垂直后坐力(度)
  recoil_h: 0.42           # 单发水平后坐力(度)
  recoil_recovery: 6.5     # 后坐力恢复速度
  spread_base: 0.42        # 静止基础散布(度)
  spread_move: 2.35        # 移动散布(度)
  spread_add_per_shot: 0.28# 每发累加散布
  spread_max: 4.2          # 散布上限
  spread_recovery: 7.0     # 每秒散布恢复
  move_penalty: 1.0        # 移动惩罚系数
  reload_tactical: 2.05    # 战术换弹(秒)
  reload_empty: 2.55       # 空仓换弹(秒)
  ads_time: 0.16           # 开镜时间
  deploy_time: 0.55        # 切出时间
  tracer_every: 2          # 每几发出曳光
  muzzle_flash_scale: 1.0
  falloff:                 # 距离衰减(按距离升序)
    - {dist: 22, mult: 1.0}
    - {dist: 45, mult: 0.82}
    - {dist: 70, mult: 0.66}
  sound_set: rifle_light
```

近战额外字段：`range` `swing_time` `cooldown` `backstab_mult`。
投掷物额外字段：`damage_min` `damage_max` `radius` `fuse` `grenades_per_round`
`throw_speed` `penalty_teammate`，烟雾另有 `smoke_duration` `smoke_grow_time` `smoke_fade_time`。

### 3.3 运行时核心结构（`src/Core/RuntimeState.cs`）

```csharp
RuntimeState                    // 小地图/大地图/HUD/模式共用的唯一数据源
├─ MapId                        // 当前地图
├─ Units: Dictionary<int, UnitIntel>
├─ LocalUnitId
├─ Bomb: BombIntel              // C4 状态
├─ Scores: int[2]               // [红, 蓝]
├─ ModeId / MatchTimeRemaining / MatchPhaseText

UnitIntel                       // 单个单位在"地图层面"的全部信息
├─ Id, Name, Team, IsLocal, IsBot, SlotNumber
├─ PosX/PosY/PosZ, Yaw, Pitch   // 位置朝向
├─ State: UnitState             // Alive / Downed / Dead / Spectating
├─ Health01, Armor01
├─ Known: IntelSource           // ★ 防透视门闩: None = 绝不上图
├─ LastSeenTime, LastHeardTime, PositionUncertainty
├─ CarriesBomb, HasDroppedBombMarker, DroppedBombX/Z
├─ PerformingObjective, ObjectiveProgress01, ObjectiveKind
└─ Reloading, DiedAt, LastShotYaw

IntelSource  [Flags]  Sight | Footstep | Gunshot | HitTaken | RadioCall | BombBeep
```

### 3.4 地图数据结构（`maps/*.yaml`）

```yaml
id / display_name / description / supported_modes / recommended_players
bounds: {x0, y0, x1, y1}        # 俯视边界
grid:   {cell}                  # 雷达栅格
floors: [{id, mat, rect:[x0,y0,x1,y1], top}]
walls:  [{id, mat, rect, bottom, top, slope?}]
poi:    [{id, kind, label, pos, rect}]
spawns: {red: {safe_rect, points}, blue: {...}}
nav:    [{id, pos, tag: [...]}]
preset_routes: [{id, label, points}]
```

坐标系：**俯视 (x, y) → Godot 世界 `(x, height, -y)`**，转换只用
`MapData.TopDownToWorld` / `WorldToTopDown`，不允许各模块自己算。

### 3.5 材质表 —— 3D 与雷达同源（`data/materials.yaml`）

```yaml
wall_solid:
  label: "承重墙(不可穿透)"
  kind: wall
  color: [0.34, 0.36, 0.42, 1.0]      # ← 雷达/大地图俯视填充色
  color_edge: [0.55, 0.58, 0.66, 1.0] # ← 轮廓色
  albedo: [0.42, 0.43, 0.48, 1.0]     # ← 3D 世界基础色
  height: 3.4
  blocks_bullet: true
  blocks_sight: true
```

**同一份材质数据同时决定 3D 外观与雷达配色**，因此"地图数据同源"在材质层面也成立 ——
不可能出现"3D 里是墙、雷达上是空地"的情况。

---

## 4. 小地图 / 大地图实现方案

### 4.1 数据同源的设计

```
                 MapData (静态几何)          RuntimeState (动态单位/C4/比分)
                        │                              │
        ┌───────────────┴────────────┐    ┌────────────┴─────────────┐
        │                            │    │                          │
   MapTheme (共享绘制原语)      MapMarkerStore (声音/标记/路线)
        │                            │    │                          │
   ┌────▼────┐                  ┌────▼────┴────┐
   │RadarView│                  │TacticalMapView│
   │ HUD 常驻 │                  │  M 键全屏     │
   └─────────┘                  └──────────────┘
```

两个视图：
- 读**同一个** `RuntimeState` 实例（不是各自的副本）
- 用**同一套** `MapTheme` 绘制原语画墙、POI 框、单位箭头、C4 标记
- 用**同一个** `MapMarkerStore` 读声音 ping、玩家标记、绘制的路线
- 区别只在**相机**：雷达有自己的缩放/旋转/裁剪，大地图有缩放/平移

因此"位置、朝向、状态完全同步"是结构性保证，不是靠两边小心维护。

### 4.2 小地图（`src/MapUI/RadarView.cs`）

| 需求 | 实现 |
|---|---|
| 自身朝向 | 中心箭头 + 视野扇形（`fov_deg` 宽度） |
| 队友位置 | 箭头 + **编号** + 血量环 |
| 已发现敌人 | 按情报来源分样式绘制（见 §4.4） |
| 声音提示 | `MapMarkerStore` 的声音 ping，随时间淡出 |
| A/B 包点 | POI 框 + 字母，颜色来自 `materials.yaml` 的 `poi_kinds` |
| 出生点方向 | 出生区 POI 框 + 队伍色 |
| 地图边界 | `MapData.Bounds` 描边 |
| 关键通道 | `choke` 类型 POI |
| 旋转/固定北向 | `radar_rotate` 键切换两种模式 |
| 可配置缩放 | 缩放档位（米/屏宽） |
| 死亡状态 | 暗色 X，若干秒后淡出 |
| C4 携带/掉落 | 携带者图标 / 已放置闪烁标记 + 倒计时 |

### 4.3 大地图（`src/MapUI/TacticalMapView.cs`）

| 需求 | 实现 |
|---|---|
| 打开/关闭 | `toggle_map`（M 键） |
| 不破坏公平 | `ShouldFreezeWorld` 默认 `false`，世界继续运行 |
| 整图俯视 | 全部 floors + walls 按材质色绘制 |
| 坐标网格 | 带坐标标注的网格 |
| 图例 | 从 `poi_kinds` + 材质表 + 队伍色**自动生成**，不可能与所画内容脱节 |
| A/B 包点、出生点 | 同雷达，尺寸更大、带标签 |
| 队友位置与朝向 | 箭头 + 编号 |
| 已发现敌人/声音标记 | 同雷达同一套逻辑 |
| C4 状态 | 携带/已放置/倒计时/拆包进度环 |
| 比分、回合时间 | 顶部读数，来自 `RuntimeState` |
| 缩放 | 滚轮，带边界钳制 |
| 平移 | 右键/中键拖拽 |
| 标记点 | 左键落标记，可清除单个/全部 |
| 路线绘制/取消 | 路线模式，点击追加折线点，可命名、单条清除 |
| 队友高亮 | 图例面板开关 |

### 4.4 防透视的具体实现

敌人上不上图，**只由 `UnitIntel.Known` 决定**：

| 情报来源 | 触发条件 | 地图表现 |
|---|---|---|
| `Sight` | 视野锥内 + 射线未被遮挡 + 不在烟雾中 | 实心箭头，带朝向 |
| `Footstep` | 非静步脚步声在听觉半径内 | 模糊点 + 不确定度圆 |
| `Gunshot` | 枪声在听觉半径内 | 模糊点（朝向弱） |
| `HitTaken` | 我方被击中，知道大致方向 | 方向性弧 + 点 |
| `RadioCall` | 队友按 ping 键报点 | 脉冲环 |
| `BombBeep` | C4 已放置 | 闪烁标记 |

`Known == IntelSource.None` ⇒ **不绘制**。`PositionUncertainty` 决定不确定圈半径 ——
视野情报圈小、声音情报圈大，所以"听见了但不知道具体在哪"在视觉上是可表达的。

写入方是 `BotPerception`（机器人感知）与玩家侧的感知发布，
**只给"感知到的那一队"写情报**，不给另一队写。

---

## 5. 核心玩法流程与状态机

### 5.1 对局装配流程

```
主菜单 (scenes/main_menu.tscn)
  ├─ 选地图 / 模式 / 人数
  └─ 写入 GameSession.PendingRequest → 切换 scenes/match.tscn
        │
MatchRunner._Ready()
  ├─ 1. GameSession.LoadMap(mapId)        → MapData
  ├─ 2. MapMaterialLibrary.Load() + MapBuilder.Build()  → 世界几何
  ├─ 3. new TeamDeathmatch() / new Demolition() + Attach + Start
  ├─ 4. 生成单位: 本地玩家 + 红队机器人 + 蓝队全员
  │       └─ 每个单位写入 RuntimeState.Units[id] (敌人 Known=None)
  └─ 5. HUD / RadarView / TacticalMapView 接入
        │
MatchRunner._Process(delta)
  └─ 每帧同步单位位置/朝向/血量到 Intel + Mode.Tick(delta)
```

### 5.2 单位状态机

```
       Respawn()                    
  ┌──────────────────────────┐      
  │                          ▼      
[Alive] ──Health<=0──> [Dead] ──respawn_delay──> [Alive]
   │                                      
   ├─ 受击 → flinch 减速 (hit_flinch_multiplier/time)
   └─ 状态变化 → UnitIntel.State 同步 → 雷达显示变化
```

### 5.3 团队竞技状态机

```
[PreRound] ──tdm_freeze 结束──> [Live]
                                   │
             ┌─────────────────────┼─────────────────────┐
             ▼                     ▼                     ▼
      击杀 → 比分+1          时间耗尽               分数达上限
             │                     │                     │
             └─────────────────────┴─────────────────────┘
                                   ▼
                             [MatchEnd]
                    胜者 = 分数高者 / 同分 = 平局
                                   │
                            4 秒后重载场景
```

脱战 `health_regen_delay` 秒后按 `health_regen_rate` 回血。

### 5.4 爆破模式状态机

```
[PreRound: bomb_round_prep 秒]
   │  进攻方领 C4, 双方冻结
   ▼
[Live: bomb_round_time 秒]
   │
   ├── 进攻方在 A/B 包点按住 plant_hold_time ──> [Planted]
   │         (进度写入 UnitIntel.ObjectiveProgress01 → 地图显示进度环)
   │         受击打断 (plant_interrupt_damage)
   │
   ├── 全员阵亡(进攻方) ──────────────────────> [RoundEnd] 防守方胜
   ├── 全员阵亡(防守方) 且未下包 ─────────────> [RoundEnd] 进攻方胜
   └── 时间耗尽且未下包 ─────────────────────> [RoundEnd] 防守方胜
   │
[Planted: bomb_defuse_time 秒倒计时]
   │
   ├── 防守方按住 defuse_hold_time (有钳 2.5s) ──> [RoundEnd] 防守方胜
   ├── 倒计时归零 ──> 爆炸 ──> [RoundEnd] 进攻方胜
   └── 防守方全员阵亡 ──> 爆炸 ──> [RoundEnd] 进攻方胜
   │
[RoundEnd] ── 比分更新 ──> 第 bomb_sideswap_round 回合换边
                          ──> 先到 bomb_rounds_to_win 局者赢下整场
```

### 5.5 机器人 AI 状态机

```
[Patrol] ──感知到敌人──> [Alert] ──确认目标──> [Engage]
    ▲                        │                    │
    │                        └──失去目标──> [Reposition]
    │                                           │
    ├──复活后── [Patrol] <──重新行动──────────────┘
    │
    ├──血量过低──> [Retreat] ──脱战──> [Patrol]
    │
    └──守点角色──> [GuardSite] ──敌人进点──> [Engage]
```

决策按 `bot.tick_think` 间隔运行（不是每帧），反应延迟在
`reaction_time_min..max` 之间随机，瞄准受 `aim_turn_speed` 限制并叠加
`aim_error_deg` 抖动，点射间隔 `burst_pause_min..max`，
`headshot_chance` 概率尝试打头。

---

## 6. 关键代码结构

### 6.1 目录结构

```
747/
├─ project.godot              Godot 工程 (输入映射/物理层/autoload)
├─ IronFlow.csproj            C# 程序集 (直接引用项目内 GodotSharp)
├─ package.json               构建/运行脚本
├─ icon.svg                   原创图标
│
├─ src/
│  ├─ Core/                   RuntimeState / MapData / MapLoader / WeaponDef
│  ├─ Game/                   GameSession / GameConfig / GameEvents / MatchRunner
│  ├─ World/                  MapBuilder / MapMaterialLibrary / DestructibleProp / SmokeVolume
│  ├─ Player/                 PlayerController / PlayerCamera
│  ├─ Combat/                 UnitBody / WeaponInstance / HitscanResolver / RecoilModel / ThrowableProjectile
│  ├─ MapUI/                  RadarView / TacticalMapView / MapMarkerStore / MapTheme
│  ├─ Modes/                  MatchMode / TeamDeathmatch / Demolition / MatchOutcome
│  ├─ UI/                     HudRoot / KillFeed / DamageIndicator / Scoreboard / MainMenu
│  ├─ AI/                     BotPerception / BotNavigator / BotBrain
│  └─ Net/                    NetContracts / NetTransport / LocalLoopbackTransport /
│                             SnapshotMerger / LagCompensation / AntiCheatHooks
│
├─ scenes/                    main_menu.tscn / match.tscn / units/unit.tscn
├─ data/                      config_global.yaml / weapons.yaml / materials.yaml
├─ maps/                      railyard_cut.yaml / saltworks_arcade.yaml
├─ assets/textures/           raw/ (CC0 原图) + game/ + CREDITS.md
├─ scripts/                   fetch_textures.py / import_textures.py
├─ tools/                     godot/ godot 引擎 / dotnet/ .NET SDK / node/ TypeScript
├─ ts/                        TypeScript 层 (数据契约与确定性逻辑)
└─ docs/                      本文件 / PROJECT_MEMORY.md / BUILD_CONTRACT.md
```

### 6.2 关键接口

```csharp
// ---- 命中判定 (玩家与机器人共用同一条路径) ----
public static HitResult HitscanResolver.Resolve(
    Vector3 origin, Vector3 direction, float range,
    float spreadDeg, WeaponDef w, int attackerId, Team attackerTeam, Node? context);

// 流程: 散布圆锥采样 → 射线查询(命中盒层+世界层)
//      → 命中盒按节点名 head/body/limb/armor 归到 HitBone
//      → 命中世界按材质穿透分档判断能否穿透(最多 3 次)
//      → 距离衰减 WeaponDef.DamageAt()

// ---- 伤害结算 (唯一入口) ----
float DamagePipeline.Apply(in DamageRequest req, UnitBody victim);
// 爆头倍率 → 护甲吸收(单次上限 armor_cap_per_hit) → 扣血 → 死亡处理

// ---- 目标交互 (玩家 -> 模式) ----
public interface IObjectiveHandler {
    bool CanPlant();  bool CanDefuse();
    void BeginPlant(); void BeginDefuse(); void CancelObjective();
}

// ---- 模式基类 ----
public abstract partial class MatchMode : Node {
    string ModeId, DisplayName;
    void Attach(RuntimeState state, MapData map, GameConfig cfg);
    void Start();  void Tick(float delta);
    void RegisterUnit(UnitBody u);  void UnregisterUnit(UnitBody u);
    bool MatchOver { get; }
    event Action<MatchOutcome> OnMatchEnd;
}

// ---- 机器人武器 (AI 与战斗模块的窄接口) ----
public interface IBotWeapon {
    bool CanFireNow { get; }
    void FireAt(Vector3 worldTargetPoint, Vector3 aimDirection);
    void Reload();
}
```

### 6.3 网络协议要点

```
SnapshotMessage  tick / serverTime / ackedTick
                 + 每单位: id, xyz(1/100m 量化 int16),
                           yaw/pitch(2π 量化 uint16), state,
                           health01(uint8), flags(位掩码)

EventMessage     Shot / Hit / Kill / Plant / Defuse /
                 RoundStart / RoundEnd / MatchEnd / Spawn / Respawn

InputMessage     seq / ackedSeq / wishDirection / yaw / pitch / buttons / weaponSlot

延迟补偿: LagCompensation 保存 1 秒 × 64Hz 的单位历史,
          按 clientTime 回卷重放射线, 回卷上限 250ms 防滥用。

防作弊钩子: 射速 vs rpm / 弹匣一致性 / 单 tick 最大位移 /
            视角_snap 角上限 / 不可能伤害 / 穿墙射击。
            每项返回 verdict + 原因枚举, 违反计数并上报。
```

---

## 7. 里程碑计划

| 里程碑 | 内容 | 状态 |
|---|---|---|
| **M1** | 灰盒移动射击：地图生成、第一人称移动/跳/蹲/静步、开火/换弹/切枪、命中判定 | 代码已落地，待集成编译 |
| **M2** | 小地图：常驻雷达、自身朝向、队友、包点、情报来源分级显示 | 代码已落地，待集成编译 |
| **M3** | 大地图：M 键全屏、缩放/平移/图例/标记/路线绘制，与雷达同源 | 代码已落地，待集成编译 |
| **M4** | 团队竞技：红蓝固定复活、击杀计分、比分与时间上限、HUD 与计分板 | 代码已落地，待集成编译 |
| **M5** | 爆破模式：回合制、A/B 包点、下包/拆包进度、爆炸、换边与回合比分 | 代码已落地，待集成编译 |
| **M6** | AI 与网络：机器人感知/导航/决策、回环网络、延迟补偿、防作弊钩子 | 代码已落地，待集成编译 |

> 状态说明：各模块源码已由并行任务产出，**集成编译与实机验证仍在进行中**。
> 在 `dotnet build` 全绿并跑通 headless 冒烟测试之前，不宣称任何里程碑"完成"。
> 实际进度以 `docs/PROJECT_MEMORY.md` 的「进度」小节为准。

---

## 8. 验收清单

### 8.1 功能验收

- [ ] 可启动并进入地图；第一人称移动、跳跃、蹲、静步、射击、换弹、切枪正常
- [ ] HUD 小地图实时显示队友（含编号）、包点 A/B、自身朝向、已发现情报
- [ ] 按 M 打开战术大地图，支持缩放、平移、图例、标记、路线绘制，且与雷达数据一致
- [ ] 团队竞技可完整跑通一局（比分到上限或时间结束，有胜负）
- [ ] 爆破模式可完整跑通一局（下包/拆包/爆炸/回合比分）
- [ ] 2 张原创地图（断轨货场 / 盐厂回廊）均可进入
- [ ] 4 把主武器 + 2 把副武器 + 2 把近战 + 2 种投掷物可切换使用，参数来自配置表
- [ ] 机器人可巡逻、追击、射击、守点、死亡后复活重新行动
- [ ] 战斗反馈齐全：准星、命中标记、爆头、护甲、穿透、后坐力、散布、曳光、击杀提示、受击方向

### 8.2 数据同源验收

- [ ] 雷达与大地图的单位位置/朝向/状态逐帧一致（同一 `RuntimeState` 实例）
- [ ] 同一敌人同时出现在两个地图上时，位置不偏移
- [ ] `Known == IntelSource.None` 的敌人**不出现在任何地图上**（防透视）
- [ ] 图例内容与实绘符号一一对应（图例由数据表生成）

### 8.3 工程验收

- [ ] `tools/dotnet/dotnet.exe build IronFlow.csproj` 全绿
- [ ] Godot headless 冒烟测试通过
- [ ] `tools/node/node_modules/.bin/tsc --noEmit` 通过
- [ ] 所有依赖位于项目文件夹内（`tools/godot/`、`tools/dotnet/`、`tools/node/`）
- [ ] 无任何单文件超过 2000 行
- [ ] 模块边界清晰：无跨模块的具体类型互相引用（只依赖 RuntimeState / MapData / EventBus）

### 8.4 原创性验收

- [ ] 无任何 CrossFire 商标、LOGO、角色、武器名、地图名
- [ ] 无 CF 美术、音频、UI 贴图、受版权保护素材
- [ ] 武器名/地图名/队伍名为原创（KVR-9 锐隼、断轨货场、赤焰/苍流 等）
- [ ] 所有第三方素材为 CC0/开源，且已在 `assets/textures/CREDITS.md` 列出来源
---

## 9. 验收清单的验证状态（2026-12-18 更新）

§8 的清单原先只是"待办"。这一轮把**能用运行时证明的**都证明了。

### 9.1 已用运行时自检钉住的

| 验收项 | 验证方式 | 实测输出 |
|---|---|---|
| 防透视（`Known == None` 不上图）| `WallHackProbe` 每局调 `QueryEnemyVisibility` 断言返回 null | `防透视: 3 个未察觉敌人全部正确屏蔽` |
| 数据同源（两张图同一 `RuntimeState`）| `WallHackProbe` 比对引用 | `数据同源: 雷达与大地图读的是同一个 RuntimeState 实例` |
| 命中判定链路通 | `HitboxProbe` 每局数命中盒形状 | `命中盒: 19 个全部有形状` |
| 团队竞技能跑完整局 | `npm run test:tdmwin` | `验收通过` + 两队人数相等 |
| 爆破模式能跑完整局 | `npm run test:bomb` | 下包 → 起爆 → 计分 → 换回合，双方机器人都会 |
| 两张地图均可进入 | `npm run test:map2` | `装配通过` |
| 玩家会受伤 | `npm run test:playerhit` | 命中数随机（0~6），链路有效性由前两项保证 |

### 9.2 仍未验证 / 已知不达标的

| 项 | 状态 |
|---|---|
| 图例与实绘符号一一对应 | 未验（需要逐个比对图例文案与绘制分支）|
| 真机帧率 ≥ 45 FPS | **未测** —— headless 143.9 FPS，渲染需用户开窗口 |
| 连发散布惩罚生效 | **不达标** —— 六把枪净增益全负（`npm run check:spread`）|
| 爆破模式数值平衡 | **不达标** —— 拆包 5.0s vs 引信 45s，防守方总来得及 |
| 模型精细化 | **不达标** —— 全部程序化灰盒，无 `.glb` 资产 |

> **"静态读代码确认写法正确"不等于"验收通过"。**
> 防透视门的代码写得很干净（唯一入口、无旁路），但**只有运行时问它一次**
> 才能证明它真的拦得住。这是本轮做这件事的全部理由。
