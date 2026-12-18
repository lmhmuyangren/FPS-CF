# 地图侧可读性审查报告（2026-12-18）

**审查对象**：`src/MapUI/RadarView.cs`、`src/MapUI/TacticalMapView.cs`、`src/MapUI/MapDrawLayers.cs`
（追数据源时读到了 `MapMarkerStore.cs` / `MapTheme.cs` / `TacticalDrawLayers.cs` / `BotPerception.cs` /
`Demolition.cs` / `MatchRunner.cs` / `maps/*.yaml` / `data/materials.yaml`）

> **行号时效**：本报告引用的 `src/MapUI/` 三个文件行号是准确的（审查期间未被改动）。
> 引用 `MatchRunner.cs` / `HudRoot.cs` / `WallHackProbe.cs` 的行号**可能已漂移**
> —— 这三个文件本轮有并行改动（`MatchRunner.cs` 在审查中途被写过一次）。
> 那些引用给的是"约在哪个函数里"，**核对时请 grep 函数名而不是按行号跳**。

**未修改任何源文件**。只读 + grep。没有 build、没有跑 Godot、没有 git 操作。
本轮改过的 `MatchRunner.cs` / `HudRoot.cs` / `WallHackProbe.cs` / `TrajectoryProbe.cs` **只读不写**。

---

## 0. 方法：两列法，但列数要加到三列

`docs/audit_hud_setters.md` §6 定的两列是
`setter 有调用方?` + `它写的字段有读点?`。
地图侧照搬这两列会**漏掉最严重的那一条**，因为那条的"调用方"和"读点"都存在，
缺的是第三个前提。所以本轮用三列：

| 列 | 问的问题 | 判据 |
|---|---|---|
| ① 有没有调用方 | 这个绘制函数/入口有人调吗 | grep 函数名，排除定义处；已排除反射兜底（`.call(` / `has_method` / `Invoke(` 全仓库无命中） |
| ② 数据源喂进来了吗 | 它读的字段有非默认值吗 | 追到写入点，确认写入点在**当前会跑的路径**上 |
| ③ 当前可达吗 | 构造得出场景吗 | 前两条都成立**且**没有更早的门闩 |

§AQ3 推翻四条"确认"的共同前提就是"这条管线已经接线"。第 ③ 列就是那一问。

---

## 1. 主表

置信度列只用三个值：**确认**（构造得出可达场景，且已核对到数据写入点）、
**不可达**（构造不出场景，或路径上有门闩）、**待定**（需要跑起来才能定）。

### 1.1 最严重：整张战术大地图当前打不开

| 函数/分支 | 有无调用方或数据源 | 是否可达 | 玩家看到什么 | 置信度 |
|---|---|---|---|---|
| `TacticalMapView.Open()` / `Close()` / `Toggle()` / `Visible2` / `IsOpen` | **零外部调用方**。全仓库 `.Open()` 只有本文件 `Toggle():207` 和 `Visible2:94` 自调；`Toggle()`/`Visible2` 自身也零调用方 | **不可达** | **按 M 只把雷达藏了，屏幕中央什么都没有** | **确认** |
| `TacticalMapView._Process():180` 首行 `if (!_open) return;` | 门闩在 `_open` 上，而 `_open` 只在 `Open():214` 置 true | **不可达** | 大地图**永不推进共享时钟、永不做拖拽** | **确认** |
| `TacticalMapView._Draw()` 整个函数体（静态层 + 动态层 + Header + 侧栏 + 图例 + 模式条 + 光标读数） | 由 `Visible` 驱动，而 `Visible` 只被 `HudRoot.ApplyMapVisibility:439` 置 true | 控件被画，但 `_open == false` ⇒ `_Process` 早已 return | 一片**没有图例、没有侧栏、没有读数的空白覆盖层**，把雷达藏掉了 | **确认** |
| `MapDrawLayers.DrawPresetRoutes` | 有调用方 `TacticalMapView:533` | **不可达**（同上） | **地图预置冲锋参考线永远不画**（数据源是有的，见 §3.1） | **确认** |
| `MapDrawLayers.DrawPlayerRoutes` / `DrawRoutePreview` | 有调用方 `TacticalMapView:544/547` | **不可达** | 玩家自绘路线**完全不可用** | **确认** |
| `TacticalDrawLayers.DrawHeader/DrawRoutesPanel/DrawLegendPanel/DrawZoomReadout/DrawModeStrip/DrawCursorReadout/DrawCoordinateLabels` | 全部只有 `TacticalMapView._Draw` 一个调用方 | **不可达** | 图例、侧栏路线列表、缩放读数、快捷键提示、坐标读数**整块不存在** | **确认** |
| `TacticalInput.cs` 整个文件（387 行：标点、路线状态机、命名、滚轮缩放、拖拽平移、侧栏点删、V/C/L/R/H/Enter/Esc） | 由 `TacticalMapView._GuiInput:457` / `_UnhandledKeyInput:479` 分派，两者**首行都是 `if (!_open ...) return;`** | **不可达** | 大地图的全部交互 | **确认** |
| `RadarView.PingAt` / `StepZoom` / `ToggleRotation` / `RotateWithPlayer` / `Mode` | **零调用方**（`PingAt` 的 grep 命中全是 `LocalLoopbackTransport._nextPingAtSec`，无关） | **不可达** | 见 §2 | **确认** |

> **这是本轮唯一一条"整块功能不可用"**，也是 `SetBombStatus` 的同型问题，但更大一号。
> 断链点在 `HudRoot`：`_UnhandledInput`（`HudRoot.cs:422` 附近）认的是**裸 `Key.M`**，
> 只翻 `_mapExpanded` + `ApplyMapVisibility()`（改 `Visible`），
> **从不调 `TacticalMapView.Toggle()`**。
> 于是 `project.godot:145` 里那条 `toggle_map` 输入映射**没有任何消费者**，
> `TacticalMapView` 那套"打开/关闭"开关成了一个只有定义没有入口的 API。
>
> 修法一行：`ApplyMapVisibility()` 里把 `tm.Visible = _mapExpanded`
> 换成调 `tm` 的 `Toggle()`/`Visible2 = _mapExpanded`
> （`Visible2` 这个 setter 存在的意义就是这件事，它零调用方）。
> 注意 `HudRoot.cs` 本轮改过，**不在我的可写范围内**，所以这条只报告不动手。

---

### 1.2 雷达侧：可达，但有几处分支恒不成立

| 函数/分支 | 有无调用方或数据源 | 是否可达 | 玩家看到什么 | 置信度 |
|---|---|---|---|---|
| `RadarView._Draw()` 全链路 | 有（常驻 HUD，`SetProcess(true)`） | **可达** | 正常 | 确认 |
| `DrawNoDataNotice`（`_map == null \|\| _markers == null`） | 有调用方，但 `MatchRunner.SetupHud` 一定喂满三个参数 | **不可达**（正常流程） | "NO MAP" 提示**永远不出现** | **确认** |
| `MapDrawLayers.DrawFloors/DrawWalls/DrawPois/DrawSpawnZones` | 有调用方 + 数据源（`maps/*.yaml` 两张图都有 floors/walls/poi/spawns） | **可达** | 正常 | 确认 |
| `DrawPois(onlyKeySites: true)`（雷达侧） | `key = PoiIsBombSite \|\| PoiIsSafeZone`；`materials.yaml:139-150` 里 `site_a/site_b` 带 `bomb_site: true`，`spawn_red/spawn_blue` 带 `safe_zone: true` | **可达** | 雷达只画 A/B/R/B 四个框，不画 choke/nest/mid | 确认 |
| `DrawSpawnZones` | `map.SafeRectRed/SafeRectBlue` 来自 `maps/*.yaml` 的 `spawns.*.safe_rect`，两张图都配了非零矩形 | **可达** | 正常 | 确认 |
| `MapDrawLayers.DrawUnits` | 有调用方（两个视图） | **可达** | 正常 | 确认 |
| `DrawCorpse`（尸体 X） | `u.DiedAt` 由 `MatchMode.OnUnitDied:283` 用系统时间写入，与 `MapMarkerStore.SystemSeconds()` **同基准**（§8.32 已修过这个坑） | **可达** | 死亡 5 秒内画淡出的 X | 确认 |
| `DrawHeardEnemy` 的方向短线 `if ((u.Known & (Gunshot \| HitTaken)) != 0)` | `HitTaken` 只由 `SnapshotMerger:647` 写（**联机未接线**，§AQ4）；`Gunshot` 由 `BotPerception.PublishIntelCore:421` 写 | **可达（走 Gunshot 那半边）** | 正常。`HitTaken` 半边当前不可达 | 确认 |
| `DrawHeardEnemy` 的 `markers.UncertaintyRadius(...)` | `PositionUncertainty` 由 `BotPerception:425` / `PlayerController:835` 写 | **可达** | 正常 | 确认 |
| `DrawRadioEnemy`（`RadarStyle.Radio`） | 需要 `Known` 里有 `RadioCall \| BombBeep`。`RadioCall` **只由 `RadarView.PingAt:535` 写**（零调用方，见 §2），`BombBeep` **全仓库零写入点** | **不可达** | **脉冲环样式永不出现** | **确认** |
| `DrawBomb` 主体（已下包闪烁 + 倒计时） | `bomb.Planted = true` 在 `Demolition.CompletePlant:1067`；`TimeToExplode` 在 `:1074` 写 `FuseTime` | **可达** | 正常 | 确认 |
| `DrawBomb` 的拆包进度环 `if (bomb.BeingDefused && bomb.DefuseProgress01 > 0f)` | `BeingDefused` 由 `BeginDefuse:796` 置 true；`DefuseProgress01` 由 `AdvanceObjective:1006` 在**拆包**分支写真值（下包分支写死 0） | **可达（拆包时）** | 正常。与 §3.4 同源但**这一侧是对的** | 确认 |
| `MapDrawLayers.DrawSoundPings` | 有调用方；`AddSoundPing` 由 `RadarView.OnFootstep:188` / `OnGunshot:185` 调 | **可达** | 正常 | 确认 |
| `DrawSoundPings` 的 `IntelSource.BombBeep` 配色分支 | `BombBeep` **全仓库零写入点**（只有 enum 定义 + 三个读点） | **不可达** | **C4 蜂鸣的黄色扩散圈永不出现** | **确认** |
| `MapDrawLayers.DrawMarkers`（玩家标点） | 有调用方，两个视图都调 | **可达** | 见 §3.3 | 确认 |
| `MapDrawLayers.DrawLocalPlayer` | 有调用方；`state.Local` 由 `MatchRunner` 写 `LocalUnitId`（`:1613`） | **可达** | 正常 | 确认 |
| `RadarView._Process` 的脏标记 `hasObjective` | 读 `_state.Bomb.DefuseProgress01 > 0f`；拆包时确实 > 0 | **可达** | 正常 | 确认 |
| `RadarView.ZoomMeters` 的 `[Export]` 缩放键 | `radar_zoom_in/out` 在 `project.godot:168/173` 有定义，`RadarView._Process:224/225` 有消费者 | **可达** | `[` / `]` 能缩放 | 确认 |

---

### 1.3 零调用方的公开成员（写了没人调）

| 成员 | 有无调用方 | 是否可达 | 玩家看到什么 | 置信度 |
|---|---|---|---|---|
| `RadarView.ShowGrid` `[Export]` | **零读点**。`_Draw` 里 `MapTheme.DrawGrid` 是**无条件调用**的（`:357`），压根没读这个开关 | **不可达** | 编辑器里把它勾掉**没有任何效果** | **确认** |
| `RadarView.StepZoom(int)` | 零调用方（缩放走 `_Process` 的 action，不走这里） | **不可达** | 无影响，死 API | 确认 |
| `RadarView.PingAt(Vector2)` | 零调用方（`project.godot:157` 定义了 `ping_marker` 中键动作，**没有任何消费者**） | **不可达** | **中键报点功能不存在** —— 也是 `RadarStyle.Radio` 不可达的直接原因 | **确认** |
| `RadarView.ToggleRotation()` / `RotateWithPlayer` setter / `Mode` 属性 | 零外部调用方（`project.godot:163` 定义了 `radar_rotate`，无消费者；`Mode` 属性零读点） | **不可达** | **雷达永远是 ROT 旋转模式**，切不到固定北向；`DrawModeBadge:468` 恒显示 `"ROT"` | **确认** |
| `TacticalMapView` 全部公开 API（`Open/Close/Toggle/Visible2/IsOpen/ResetView/CenterOnLocalPlayer/SetCenterTopDown/PanBy/ClampView/ScreenToMap/MapToScreen/PlaceMarkerAt/ClearMarkerNear/ClearAllMarkers/ToggleRouteMode/CancelRoute/FinishRoute/BeginNaming/EndNaming/ToggleTeammateHighlight/FeedRouteNameChar/RouteMode/ShowLegend/ZoomMeters/CenterTopDown/PixelsPerMeter/Markers/State/ShouldFreezeWorld/IsOpen`） | 只有 `TacticalInput` 内部调一部分；**外部宿主零调用方** | **不可达** | 见 §1.1 | **确认** |
| `MapMarkerStore.ClearPingsFrom(int)` / `ClearPings()` | **零调用方** | **不可达** | 单位死亡后**它的声音波纹不撤**，会继续在雷达上扩散（最多 4 秒，见 §3.2） | **确认** |
| `MapMarkerStore.ClearAll()` | **零调用方**（`GameSession:94` 调的是 `Bus.ClearAll()`，是 EventBus 的，不是这个） | **不可达** | **换局时标点/路线不清空**，上一局的标记会留到下一局 | **确认** |
| `MapMarkerStore.RemoveMarker(MapMarker)` / `IsDrawable(DrawnRoute?)` | 零调用方 | **不可达** | 无影响，死 API | 确认 |
| `MapMarkerStore.IsVisibleOnMap(...)` | 零调用方（视图统一用 `QueryEnemyVisibility` 拿样式，这是**对的**） | **不可达** | 无影响；**但它是"绕过样式裁决"的备用入口**，见 §4.1 | 确认 |
| `MapTheme.InvalidateLegendCache()` | 零调用方 | **不可达** | 改 `materials.yaml` 后必须重启才生效（图例缓存在 `_legendCache`） | 确认 |
| `MapTheme.MapProjection.Unproject` / `CanUnproject` | 零调用方（大地图另写 `ScreenToMap`，雷达另写逆变换） | **不可达** | 无影响 | 确认 |
| `TacticalMapView._naming` 字段 | 写 5 处（`:229/417/425/430/435`），**零读点** | **不可达** | 与 §3.1 `SetActiveSlot` **完全同型**：真正的命名态在 `TacticalInput._naming`（有读点）。这是同一语义的第二个没接上的入口 | **确认** |
| `UnitIntel.HasDroppedBombMarker` / `DroppedBombX` / `DroppedBombZ` | **写 6 处**（`Demolition:286/398/404/703/1086`），读点**只在 `Demolition.TryPickupDroppedBomb:691/693`**（玩法逻辑）。`src/MapUI/` 下**零读点** | 字段可达，**地图侧不可达** | `Demolition.cs:397` 注释写"**掉落: 在 intel 上留一个地图标记, 大地图会画出来**" —— **`MapDrawLayers` 里没有任何一行读这三个字段**。C4 掉在地上，地图上看不到 | **确认** |
| `UnitIntel.Reloading` | 写 3 处（`MatchMode:732`、`SnapshotMerger:316`、`PlayerController:1115`），**`src/MapUI/` 零读点** | 地图侧**不可达** | `RuntimeState.cs:147` 注释写"换弹中 (可选雷达提示)" —— 没做。不是缺陷（注释用了"可选"），列出来是为了完整 | **确认** |
| `UnitIntel.HasDroppedBombMarker` 同上 | — | — | 见上 | **确认** |

---

## 2. 三条 `SetBombStatus` 同型缺陷（"字段有、门闩在、值恒不成立"）

### 2.1 `RadarStyle.Radio` —— 样式枚举的三个成员，一个是死的

`MapMarkerStore.QueryEnemyVisibility` 能返回三种样式，`MapDrawLayers.DrawUnits:164` 的三个 `case` 都有分支。
但 `RadarStyle.Radio` 的两条产生路径**都断了**：

```
MapMarkerStore.cs:450   radioFresh = ((known & (RadioCall | BombBeep)) != 0) && IsFresh(...)
                          ↑ RadioCall 只由 RadarView.PingAt:535 写 → PingAt 零调用方
                          ↑ BombBeep  全仓库零写入点（只有 enum 定义）
MapMarkerStore.cs:464   return RadarStyle.Radio;   ← 兜底出口，要求 LastSeenTime/LastHeardTime 至少一个有效
```

第 464 行的兜底出口**确实可达**（单位有过 Sight/Footstep/Gunshot 情报、
`Known != None`、但三个 `*Fresh` 全过期时走这里）。
所以准确说法是：**`RadarStyle.Radio` 可达，但只在"情报过期兜底"这条路上可达；
真正的"队友报点"语义（`RadioCall`）不可达** —— 因为报点功能（`PingAt`）没接线。

**玩家看到什么**：永远看不到"队友报的点位"这种脉冲环。
报点这个玩法在当前版本**不存在**，不是画错，是没接。
置信度：**确认**（`PingAt` 零调用方已 grep 确认，反射兜底已排除）。

### 2.2 `IntelSource.BombBeep` 的配色分支

`DrawSoundPings:385` 有个三元：

```csharp
Color c = ping.Source == IntelSource.Gunshot ? HostileColor
         : (ping.Source == IntelSource.BombBeep ? BombColor      // ← 这一支
            : SoundPingColor);
```

`BombBeep` 作为 `ping.Source` **永远不会出现** —— `AddSoundPing` 全仓库只有两个调用点
（`RadarView:196` 传 `Footstep`、`RadarView:535` 传 `RadioCall`），
而 `OnGunshot:185` 传的是 `Gunshot`。
`BombBeep` 在 `RuntimeState.cs:47` 有定义、在 `DefaultHearRadius:217` 有半径、
在 `QueryEnemyVisibility:450` 和 `UncertaintyRadius:523` 有读点，**唯独没有写入点**。

**玩家看到什么**：C4 放下后开始倒数，雷达上**没有任何蜂鸣波纹**。
`DefaultHearRadius(BombBeep) = 26f` 这个值和 `MapTheme` 里给它的配色都是白写的。
置信度：**确认**。这是本轮**最典型的"配了色但画不出来"**。

### 2.3 `DrawNoDataNotice` —— 门闩在，但正常流程进不去

`RadarView._Draw:339` 的 `if (_map == null || _markers == null)` 是**防御性门**，不是缺陷。
`SetupHud` 一定喂满。列出来是为了说明"它不是缺陷，是备用路径"——
避免下一轮有人把它当 bug 修。置信度：**不可达**（正常流程）/ 判据明确。

---

## 3. 兜底灰 / 配色不来自数据表（§AL3 那一类）

### 3.1 结论：**这一类在地图侧基本干净**，但有两条要记

逐条核对了 `MapDrawLayers` 用到的全部颜色，它们**都来自 `MapTheme` 的具名常量**，
没有一处硬编码 `Colors.Gray` / 字面量灰：

| 颜色常量 | 值 | 来自数据表? |
|---|---|---|
| `HostileColor` | (1.00, 0.36, 0.22) | 否，具名常量（**不是兜底灰**） |
| `RadioColor` | (1.00, 0.55, 0.85) | 否，具名常量 |
| `BombColor` | (0.62, 0.95, 0.45) | 否，具名常量 |
| `CorpseColor` | (0.72, 0.42, 0.42) | 否，具名常量 |
| `TeamRed` / `TeamBlue` | (0.90,0.28,0.26) / (0.28,0.55,0.95) | 否，具名常量 |
| 地面/掩体填充色 | — | **是**，`data/materials.yaml` 的 `color` 字段 |
| POI 框颜色 | — | **是**，`materials.yaml` 的 `poi_kinds.*.color` |

`PoiColor:438` / `PoiShort:454` / `PoiLabel:447` 的兜底值
（`new Color(0.70, 0.72, 0.78)` / `""` / `kind` 原串）**只在 `materials.yaml` 读失败时命中**。
`materials.yaml:126-172` 的 `poi_kinds` 段**8 个 kind 全配齐**，
两张图的 POI 用的 kind（`spawn_red/spawn_blue/site_a/site_b/mid/sniper_nest/choke`）全在表里。
所以**当前不降级**。

**但这里有一个 §8.33 型的自检漏洞**（不是配色缺陷，是"验不出降级"的缺陷）：

`WallHackProbe.CheckLegendCoverage` 判降级的依据是
`fallbackFill = new Color(0.35f, 0.36f, 0.40f, 1f)`（`WallHackProbe.cs:237`）。
而 `MapTheme.SeedFallbackMaterials:354-364` 里那 11 个兜底材质
**没有一个用这个颜色**（最接近的是 `wall_solid` 的 `(0.34,0.36,0.42)`，不相等）。

⇒ **材质表整个读失败时，那条自检会打出"配色全部来自数据表（无兜底灰）"** ——
这正是 §8.33 说的"检查根本没接上也能打出同样的话"。
兜底种子表的颜色被改过一次，探针里的 `fallbackFill` 没跟着改。
置信度：**确认**（两侧数值已逐字对比；`0.34≠0.35`，`IsEqualApprox` 不会通过）。
**这条在 `WallHackProbe.cs` 里，本轮不改它**，只报告。

### 3.2 一条真正会让玩家误读的地方：声音波纹不分敌我

`DrawSoundPings:383` 把**所有非枪声**波纹都画成同一个 `SoundPingColor`（淡蓝白）：

```csharp
Color c = ping.Source == IntelSource.Gunshot ? HostileColor
         : (ping.Source == IntelSource.BombBeep ? BombColor : SoundPingColor);
```

`SoundPingColor = (0.80, 0.86, 0.95)` —— 这是个**中性色**，既不是队伍色也不是敌意色。
于是**敌人的脚步和自己队友的脚步在雷达上长得一模一样**（都是同一圈淡色扩散）。

这不是 bug（`AddSoundPing` 压根不记录"是谁的脚步"以外的归属，
`RadarView.OnFootstep:188` 传的是 `e.Position`，**丢弃了单位归属**），
但它违反了图例的承诺：`BuildLegend:1000` 只写了
`"标点 / 声音情报扩散圈 / SoundPingColor"`，**没说这一圈不区分敌我**。
玩家会自然假设"雷达上的波纹都是威胁"。
置信度：**确认**（代码路径已核到 `OnFootstep`）。
严重性：**中** —— 不是"画错"，是"信息缺失被当成信息"。

### 3.3 `DrawCorpse` 的尸体不分敌我

`DrawUnits:150-154` 对 `Dead || Spectating` 无条件调 `DrawCorpse`，**在可见性闸门之前**：

```csharp
// --- 已阵亡: 画淡出的 X。尸体不是情报优势, 不做敌情裁决 ---
if (u.State == UnitState.Dead || u.State == UnitState.Spectating)
{ DrawCorpse(...); continue; }
// ================= 唯一的可见性闸门 =================
```

注释里的理由是"尸体不是情报优势"。这个理由**站不住**：
玩家能看到"地图某个位置 5 秒前死了个人"，就等于知道那边刚发生过交火 ——
**这是实打实的情报**，而且是隔着墙拿到的。
CS 系的做法是尸体标记只在"你看见过他倒下的地方"才显示。

同时 `CorpseColor = (0.72, 0.42, 0.42)` 是个偏红的中性色，
图例 `BuildLegend:989` 写的是**"已阵亡队友残影"** ——
但代码对**敌人尸体一样画**。图例与实绘**不一致**。

置信度：**确认**（分支在闸门前，已核对代码顺序）。
严重性：**中**（既是防透视的口子，也是图例与实绘脱节）。
这一条同时回答了任务里的第 4 问，见 §4.2。

---

## 4. 敌我识别：有没有可能把敌人画成队友，或反过来

### 4.1 结论：**闸门本身是对的，没有"敌人被画成队友"的路径**

`DrawUnits:157` 的 `QueryEnemyVisibility` 是全项目唯一裁决点，已核对三条硬门槛：

```
MapMarkerStore.cs:432   if (observerTeam == Team.None) return null;      // 无队伍 ⇒ 一律不画
MapMarkerStore.cs:435   if (u.IsLocal) return RadarStyle.Sight;
MapMarkerStore.cs:438   if (TeamUtil.Same(u.Team, observerTeam)) return RadarStyle.Sight;
MapMarkerStore.cs:444   if (known == IntelSource.None) return null;       // 唯一的"不画"出口
```

`TeamUtil.Same(a,b) => a != Team.None && a == b`（`RuntimeState.cs:20`）——
**两侧都排除 None**，所以 `u.Team == Team.None` 的脏数据**不会**被判成队友。
`DrawSightedUnit:200` 的着色 `isLocal || teammate ? TeamColor(u.Team) : HostileColor`
与 `teammate` 的定义（`:162` `!isLocal && TeamUtil.Same(...)`）**互相印证，没有分岔**。

反向（队友被画成敌人）也不可达：`observerTeam` 来自 `LocalTeam()`
（`RadarView:254` / `TacticalMapView:581`），两个视图**同一个函数形态**，
且 `MatchRunner` 把本地玩家固定建成 `Team.Red`（`:1141`）。

`WallHackProbe.CheckAntiWallHack:147` 已经在验这一条（`Known == None` 却被判可见 ⇒ 报错）。
置信度：**确认**（无缺陷）。

### 4.2 但有两个"敌人信息泄漏"的口子，都不在闸门里

| 口子 | 位置 | 是否可达 | 玩家看到什么 | 置信度 |
|---|---|---|---|---|
| **尸体 X 不做敌情裁决** | `DrawUnits:150`，在 `:157` 闸门**之前** | **可达** | **隔着墙知道"这里刚死人"** | **确认** |
| **携包者标记不做敌情裁决** | `DrawUnits:178` `if (u.CarriesBomb) DrawBombMarker(...)` —— 在 `switch` 之后、但在闸门之后，所以**只有过了闸门的才画** | 不可达 | 无泄漏。**这一条是对的**（注释 `:177` 说的"任何样式下都要标出来"指的是 Sight/Sound/Radio 三种，不是"无情报也画"） | **确认** |

### 4.3 一个会让玩家把敌人当成"过期情报"误读的地方

`QueryEnemyVisibility:448-458` 的三档新鲜度窗口是
`Sight 6s` / `Radio 10s` / `Sound 4s`。
`UncertaintyGrowthPerSecond = 1.2f`，`UncertaintyMaxMeters = 18f`。

⇒ 一个只有脚步情报的敌人，4 秒后情报过期 ⇒ **从雷达上完全消失**，
但 `SoundPingLifetime = 4.0f` 意味着**声音波纹还留着最后 0 帧**。
这两个 4.0 是同一个常量的两个用途（`SoundPingFadeEnd = SoundPingLifetime`，`:94`），
所以边界上"波纹还在但人不画了"是**同步的**，不构成缺陷。
置信度：**确认**（判据落在常量关系上，不靠画面）。

---

## 5. 明确查过、**不是**缺陷的（避免下一轮白改）

- **`DrawObjectiveRing`（下包/拆包进度环）**：`u.PerformingObjective && u.ObjectiveProgress01 > 0f`
  两条都由 `Demolition.WriteObjectiveIntel:1017-1022` 同时写真值，**plant 和 defuse 都覆盖**。
  这与 §3.4（HUD 那条被 `AdvanceObjective:1005` 的 `if (plant) ... = 0f` 挡死）
  **是两个不同的字段**：HUD 读 `BombIntel.DefuseProgress01`，地图读 `UnitIntel.ObjectiveProgress01`。
  **地图这一侧是对的。** 置信度：确认。
- **`DrawObjectiveRing` 的配色**：`ObjectiveKind.Defusing ? RadioColor : BombColor`
  两支都可达（`Demolition:764` 写 Planting、`:794` 写 Defusing）。置信度：确认。
- **`MapProjection.DirectionOnCanvas`**：用"投影两点相减"而不是直接翻 Y
  （`MapTheme.cs:48-54`），所以旋转模式下的朝向箭头不会和大地图对不上。置信度：确认。
- **`RadarView` 与 `TacticalMapView` 的投影同构**：两者各自 `BuildProjection`，
  但旋转/翻转/缩放全写在闭包里，`MapDrawLayers` 只认投影。
  `WallHackProbe.CheckSameState:190` 在验"`State` 是同一个实例"。
  契约 §3.3 的"逐帧一致"在**数据层**成立。置信度：确认。
- **`RadarView.ResolveFovDeg`**：取 `PlayerConfig.Fov`（默认 78°）而不是 `BotConfig.FovDeg`（130°），
  两个视图**同源**（`RadarView:272` / `TacticalMapView:197` 字面相同）。置信度：确认。
- **`MapMarkerStore.Tick` 被两个视图各调一次**：`:143` 的实现是幂等的
  （只写 `_now` + 按时间差删过期项），重复调用无副作用。置信度：确认。
- **`_Process` 打点而不是 `_Draw` 打点**（`RadarView:204-207` 注释）：
  headless 下 dummy 渲染器丢弃 `_Draw`，这个判断是对的。置信度：确认。
- **反射兜底**：全仓库 `.call(` / `has_method` / `HasMethod` 与 `MapUI` 无关
  （命中的都是 `event?.Invoke(...)` 和 `SpawnUtil` 的 `spawn.Invoke`）。
  **所以本报告所有"零调用方"判断是可靠的。**

---

## 6. 建议的修法（本轮未动代码）

按"改动量 / 收益"排序。**注意所有权**：`HudRoot.cs` / `MatchRunner.cs` / `WallHackProbe.cs`
本轮改过，下面第 1、5 条要碰它们，**应由主智能体安排，不由地图侧动**。

1. **§1.1 大地图打不开**（收益最大，一行）
   `HudRoot.ApplyMapVisibility` 里把 `tm.Visible = _mapExpanded` 改成走
   `TacticalMapView.Visible2 = _mapExpanded`（那个 setter 就是为这件事写的，零调用方）。
   改完 §1.1 表里**下面 11 行全部自动复活**：预置路线、玩家路线、图例、侧栏、
   标点、路线模式、全部快捷键。
   ⚠️ 顺序陷阱：`Visible2` 的 setter 在 `value == _open` 时直接 return，
   所以**必须先 `Attach` 再切 `Visible2`**，否则第一次 M 会被吃掉。

2. **§2.2 `BombBeep` 写入点**（收益中等，改动小）
   `Demolition.CompletePlant` 之后按 `TickPlanted` 的蜂鸣节奏
   `AddSoundPing(TopDownOf(plantPos), now, IntelSource.BombBeep, ...)`。
   数据源和配色都已经写好，缺的只是这一次调用。
   ⚠️ 别忘 `sourceUnitId` 传 `-1`（C4 不是单位）。

3. **§3.3 尸体 X 加敌情裁决**（防透视，改动小）
   把 `DrawUnits:150` 那个分支挪到闸门**之后**，或者要求
   `Known != None` 才画。同时把图例 `BuildLegend:989` 的
   "已阵亡队友残影"改成"已阵亡单位残影"（现在写着"队友"但敌人也画）。
   **二选一，别两个都留**（§3.1 的教训）。

4. **§1.3 补 `MapMarkerStore.ClearAll()` 的调用方**
   `MatchRunner` 换局/重开时调一次，否则上一局的标点会留到下一局。
   零调用方，grep 方法名一眼可见。

5. **§3.1 自检的兜底灰阈值过期**（§8.33 同型，`WallHackProbe.cs`）
   `fallbackFill` 应从 `MapTheme` 的兜底表里**现算**，不要写死一个数字。
   现在写死的 `(0.35,0.36,0.40)` 在 `SeedFallbackMaterials` 的 11 个色里**一个都不匹配**
   ⇒ 材质表读失败时自检会**假通过**。

6. **§1.3 零调用方清理**（最低优先，纯卫生）
   `RadarView.StepZoom` / `MapMarkerStore.RemoveMarker` / `IsDrawable` /
   `IsVisibleOnMap`（这个是"绕过样式裁决"的备用入口，**建议删**，
   留着就是下一个 §AQ2）/ `MapProjection.Unproject` /
   `TacticalMapView._naming` 字段 / `RadarView.ShowGrid` 开关。
   **`ShowGrid` 要么接上（`_Draw` 里加 `if (ShowGrid)`），要么删掉** ——
   留着一个不生效的导出开关，比没有这个开关更糟。

---

## 7. 一条纪律（建议进 ISSUES_LOG）

> **审绘制代码，"函数被调了吗"是第一列，不是最后一列。**
>
> 本轮最大的发现（§1.1）里，`TacticalMapView` 的每一个绘制函数、
> 每一个输入入口、每一个公开 API **都"有调用方"** ——
> `TacticalInput` 调视图、视图调 `TacticalDrawLayers`、`HudRoot` 调 `Visible`。
> 两列法逐列数过去，**每一列都会显示"已接线"**。
> 断的是第三个前提：**这条链的最上游有没有人按下那个键**。
>
> 所以清单应当是三列：
> `绘制函数有调用方?` + `它读的字段有非默认值吗?` + **`最上游的触发点有人按吗?`**
>
> 第三列的 grep 对象不是函数名，是 **`project.godot` 里那条输入映射的名字**：
> `toggle_map` / `ping_marker` / `radar_rotate` 三条**都定义了、都没有消费者**。
> 一条输入映射有没有消费者，grep 它的**字符串**就能查 ——
> 这是比 grep 函数名**更便宜**的检查，而且它查的正是最容易被漏掉的那一环。
>
> 补一条自检建议：`WallHackProbe` 现在验了防透视、数据同源、图例覆盖，
> **没有验"大地图能不能打开"**。
> 加断言时应当按"玩家能不能走到这个功能"挑，而不是按"这个函数好不好验"挑 ——
> 后者正是 §8.33 说的"挑最容易验的那几个"。