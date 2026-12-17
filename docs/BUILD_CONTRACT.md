# 构建契约 / BUILD CONTRACT

所有子任务必须遵守本文件。违反契约会导致编译失败或模块互相踩脚。

## 0. 项目基本事实

- 引擎: **Godot 4.8 stable (mono / C#)**，可执行文件在 `tools/godot/Godot_v4.8-stable_mono_win64.exe`
- .NET SDK: **10.x**（目标框架），在 `tools/dotnet10/dotnet.exe`。
  Godot 4.8 的 `GodotSharp.dll` 引用 `System.Runtime 10.0.0.0`，目标框架必须 `net10.0`，
  否则报 `error CS1705`。
- 程序集: `IronFlow.csproj`，`TargetFramework=net10.0`，`Nullable=enable`，`ImplicitUsings=disable`
  - ⇒ **每个 .cs 文件必须自己写 using**，没有隐式 using
- 命名空间根: `IronFlow.*`
- 数据表: `data/*.yaml`（自制 YAML 子集解析器，见 `src/Core/MapLoader.cs`）
- 地图: `maps/*.yaml`
- 坐标系: **Godot 右手系，Y 向上**。地图俯视图 (x, y) → 世界 `(x, y_height, -y)`。
  转换函数已在 `MapData.TopDownToWorld` / `WorldToTopDown`，**不要自己重写**。
- 角度: 内部用弧度；`Yaw=0` 表示朝世界 **+X** 方向。

## 1. 已存在、不要改写的文件（共享内核）

| 文件 | 内容 |
|---|---|
| `src/Core/RuntimeState.cs` | `Team`, `TeamUtil`, `UnitState`, `IntelSource`, `RuntimeState`, `UnitIntel`, `ObjectiveKind`, `BombIntel` |
| `src/Core/MapData.cs` | `MapData`, `MapFloor`, `MapBox`, `SlopeAxis`, `MapPoi`, `NavNode`, `PresetRoute` |
| `src/Core/MapLoader.cs` | YAML→MapData 解析（含 public 辅助: `YamlToJsonPublic`, `DictOf`, `StrOf`, `NumOf`, `IntOf`, `ArrayOf`）|
| `src/Core/WeaponDef.cs` | `WeaponDef`, `WeaponTable` |

> **注意**: `MapLoader` 目前把 YAML 解析辅助方法声明为 `private`。
> `WeaponDef.cs` 里调用了 `MapLoader.YamlToJsonPublic / DictOf / StrOf / NumOf / IntOf / ArrayOf`。
> **任务 A 的负责人**必须在 `MapLoader.cs` 末尾补上这些 `internal static` 包装（不改已有 private 方法体）：
>
> ```csharp
> internal static string YamlToJsonPublic(string yaml) => YamlToJson(yaml);
> internal static Godot.Collections.Dictionary? DictOf(Variant v) => Dict(v);
> internal static Godot.Collections.Array? ArrayOf(Variant v) => Array(v);
> internal static string StrOf(Godot.Collections.Dictionary d, string k, string def) => Str(d, k, def);
> internal static double NumOf(Godot.Collections.Dictionary d, string k, double def = 0) => Num(d, k, def);
> internal static int IntOf(Godot.Collections.Dictionary d, string k, int def = 0)
>     => d != null && d.Contains(k) ? (int)(Variant)d[k].AsDouble() : def;
> ```
> 并把 `WeaponDef.cs` 中的 `MapLoader.DictOf(...)` 返回类型判空处理对齐（可能返回 null）。

## 2. 文件所有权（谁写哪些文件，互不重叠）

| 任务 | 独占文件 |
|---|---|
| **A 世界/地图** | `src/World/MapBuilder.cs`, `src/World/MapMaterialLibrary.cs`, `src/World/DestructibleProp.cs`, `src/World/SmokeVolume.cs` |
| **B 玩家/战斗** | `src/Player/PlayerController.cs`, `src/Player/PlayerCamera.cs`, `src/Combat/WeaponInstance.cs`, `src/Combat/HitscanResolver.cs`, `src/Combat/RecoilModel.cs`, `src/Combat/ThrowableProjectile.cs` |
| **C 雷达/大地图** | `src/MapUI/RadarView.cs`, `src/MapUI/TacticalMapView.cs`, `src/MapUI/MapMarkerStore.cs`, `src/MapUI/MapTheme.cs` |
| **D 模式/HUD** | `src/Modes/MatchMode.cs`, `src/Modes/TeamDeathmatch.cs`, `src/Modes/Demolition.cs`, `src/Modes/MatchOutcome.cs`, `src/UI/HudRoot.cs`, `src/UI/KillFeed.cs`, `src/UI/DamageIndicator.cs`, `src/UI/Scoreboard.cs` |
| **E AI 机器人** | `src/AI/BotBrain.cs`, `src/AI/BotNavigator.cs`, `src/AI/BotPerception.cs` |
| **F 网络原型** | `src/Net/NetTransport.cs`, `src/Net/LocalLoopbackTransport.cs`, `src/Net/SnapshotMerger.cs`, `src/Net/LagCompensation.cs`, `src/Net/AntiCheatHooks.cs`, `src/Net/NetContracts.cs` |
| **G 装配/场景/引导** | `src/Game/GameSession.cs`, `src/Game/GameBootstrap.cs`, `src/Game/MatchConfig.cs`, `scenes/*.tscn`, `src/UI/MainMenu.cs` |

**任何人不得修改别人名下的文件。** 需要别人提供东西时，写在最终报告的"接口请求"里。

## 3. 公共约定

### 3.1 事件总线
`src/Game/GameSession.cs`（任务 G）提供单例事件总线。为避免循环依赖，**事件定义放在 `src/Game/GameEvents.cs`（任务 G 负责创建）**，其他任务只订阅/发布：

```csharp
namespace IronFlow.Game;

public readonly struct KillEvent {
    public int AttackerId; public int VictimId;
    public IronFlow.Core.Team AttackerTeam; public IronFlow.Core.Team VictimTeam;
    public bool Headshot; public string WeaponId; public float Distance;
}
// 其余: DamageEvent, HitEvent, FootstepEvent, GunshotEvent, PlantEvent,
//       DefuseEvent, RoundEndEvent, MatchEndEvent, WeaponFiredEvent, IntelEvent
```

在契约敲定前，**各任务先用 `IronFlow.Core.RuntimeState` 直接读写状态**，事件总线由 G 最后接线。

### 3.2 单位实体
所有单位（玩家与机器人）都是 `Node3D`，路径: `res://scenes/units/unit.tscn`（任务 G 建）。
统一脚本 `src/Player/UnitBody.cs`（任务 B 负责）暴露：

```csharp
public class UnitBody : CharacterBody3D {
    public int UnitId { get; set; }
    public Core.Team Team { get; set; }
    public float Health, Armor;
    public Core.UnitState State { get; }
    public bool IsLocalController { get; set; }
    public Core.UnitIntel Intel { get; }        // 指向 RuntimeState.Units[id]
    public event Action<Core.UnitIntel>? IntelChanged;
    public void ApplyDamage(float amount, bool headshot, int attackerId, Vector3 fromPos);
    public void Respawn(Vector3 worldPos, float yaw);
    public float Speed01 { get; }               // 当前速度 / 奔跑速度, 给脚步声/散布用
    public bool IsCrouching, IsWalking, IsAirborne { get; }
}
```

### 3.3 雷达 / 大地图数据同源铁律
- **唯一数据源** = `Core.RuntimeState`。
- 雷达 (`RadarView`) 与大地图 (`TacticalMapView`) **都只读 RuntimeState + MapData**，
  各自持有自己的相机/缩放/旋转，但**单位位置、朝向、状态、C4、比分必须逐帧一致**。
- 敌人可见性由 `UnitIntel.Known`（`IntelSource` 位标志）决定；
  `Known == IntelSource.None` 的敌人**绝不绘制**。这条不许绕过。
- 共享绘制原语放 `src/MapUI/MapTheme.cs`（任务 C）：颜色、图标、朝向箭头、包点框。

### 3.4 配置读取
`data/config_global.yaml` 的读取由任务 G 的 `GameSession.LoadConfig()` 统一做一次，
结果存进 `src/Game/GameConfig.cs`（G 负责），其他任务通过
`IronFlow.Game.GameConfig.Current.Player.SpeedRun` 之类访问。
**在 G 完成前，各任务先用带默认值的 `static` 常量占位，并在报告里注明需要接线的字段。**

## 4. 代码风格

- **单个文件不得超过 2000 行。** 逼近上限时按职责拆分文件，不要继续往上堆。
- 中文注释解释"为什么"，英文标识符。
- 不写空方法骗编译；接口没定就先写完整可用实现。
- 每个公开类型写一行 `<summary>`。
- 不使用 `Godot.GD.Print` 之外的日志；调试输出用 `GD.Print($"[模块] ...")`。
- 禁止 `using static`、禁止全局变量（除 `GameConfig.Current` / `GameSession`）。

## 5. 验收方式

任务 G 负责最终 `dotnet build`。各任务完成后在自己的报告里写：
1. 新建/修改了哪些文件
2. 依赖了契约里的哪些类型
3. "接口请求"（需要别人补的东西）
4. 已知未完成项
## 6. 已知的反复踩坑点（新增任务必须写进指令）

1. **`readonly struct` 的实例字段必须显式加 `readonly`**，否则 `error CS8340`。
   写 `public readonly struct Foo { public int Bar; }` 是错的，要写 `public readonly int Bar;`。
2. **不能用 `in` 声明局部变量**（`in T x = ...;` 是语法错误 `CS1513`）。
   要取引用写 `ref readonly T x = ref Helper(...);`；`in` 只能用在**方法参数**上。
3. **目标框架是 `net10.0`**，不是 net8.0（见 §0）。
4. **`ImplicitUsings=disable`** ⇒ 每个 .cs 顶部必须自己写全 using。
5. 单文件不超过 2000 行。

## 7. 主智能体的验收纪律（踩过的坑，务必遵守）

**子智能体仍在写文件时，主智能体不要对同一批文件做批量正则改写。**

真实教训：为了"快速清零编译错误"，对 10+ 个 .cs 文件跑了 `readonly struct 字段补 readonly`、
`Dictionary.Contains → ContainsKey` 之类的批量替换。结果：

- 子智能体正在写的文件被改到半路，产生**语法层面的破碎**（多余/缺失的 `}`），
  而且这些破碎又让后续文件报出**成百上千个级联错误**，完全掩盖了真实问题。
- 错误数从 29 涨到 564，反而更慢。

正确做法：

1. **只改自己名下的文件**（`src/Core/*`、`src/Game/*`、`src/Combat/UnitBody.cs`）。
2. 别人的文件有错，先看该文件是否仍在被写入（`find src -newermt "-3 minutes"`）。
   还在写 → 等；写完了 → 单点修复，一次一个文件，改完立刻 `build` 验证。
3. 批量替换前先 `cp` 备份，替换后**必须**逐文件核对大括号配平：
   `python -c "s=open(f).read(); print(s.count('{'), s.count('}'))"`
4. 不要用"猜位置补大括号"的脚本。结构错了就整文件重写，比重复打补丁快且可控。

## 8. 反复踩过的坑（下次开工前必读，别再犯）

| # | 坑 | 症状 | 正确做法 |
|---|---|---|---|
| 1 | 给 `readonly struct` 的字段加 `readonly` | `CS0191` 无法分配到只读字段 | **方向搞反了**。需要被赋值/修改的结构就声明成普通 `struct` 或 `class`，字段不加 `readonly`。只有"构造后永不改变"的结构才用 `readonly struct` + `readonly` 字段 + 显式构造函数 |
| 2 | `MathF.Clamp` 不存在 | `CS0117` | 用 `Math.Clamp`，或自己写。`MathF` 只有 `Sin/Cos/Sqrt/Min/Max/PI/Tau(无)` 等 |
| 3 | `Godot.Collections.Dictionary.Contains(k)` 不存在 | `CS1061` / `CS1929` | 它是 `Dictionary<string, Variant>`，用 **`ContainsKey(k)`** |
| 4 | `in T x = ...;` 声明局部变量 | `CS1513` 语法错误 | `in` 只能用于**方法参数**。取引用写 `ref readonly T x = ref Helper(...);` |
| 5 | 目标框架写成 `net8.0` | `CS1705` 版本高于所引用程序集 | Godot 4.8 的 `GodotSharp.dll` 引用 `System.Runtime 10.0.0.0` ⇒ 必须 **`net10.0`** |
| 6 | 忘了 `ImplicitUsings=disable` 的代价 | `CS0246` 找不到类型 | 每个 .cs 顶部**自己写全 using**；跨命名空间要显式加（如 `using IronFlow.Combat;`） |
| 7 | 用脚本"猜位置补大括号" | 越补越乱，错误数 29→564 | **不要用正则/脚本修补语法结构**。结构坏了就**整文件重写**，比重复打补丁快且可控 |
| 8 | 子智能体还在写文件时，主智能体批量正则改写 | 半路文件被改破，级联错误淹没真问题 | 先 `find src -newermt "-3 minutes"` 看是否还在写。**只改自己名下的文件**；别人的等它写完再单点修 |
| 9 | 构建结果受陈旧缓存干扰 | 错误数忽高忽低 | 判断真实状态前先 `rm -rf .build obj` 再 `build` |
| 10 | 同名类型/方法冲突 | `CS0102` / `CS0111` | 嵌套类型名不要和方法同名；一个类里 `ToWorld` 只能有一个签名 |

**验收铁律**：
- 收到子智能体报告后，主智能体必须 `wc -l` 核查行数（<2000）、`grep` 核查 using、
  然后**真的跑一次 `dotnet build`**，把真实输出如实报告。测试失败就说失败。
