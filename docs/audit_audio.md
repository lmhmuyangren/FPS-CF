# 音频反馈覆盖面审查 (docs/audit_audio.md)

日期: 2026-12-18
范围: `src/Audio/AudioBus.cs`、`src/Audio/AudioSynth.cs`、`data/config_global.yaml`、
`data/weapons.yaml` 的 `sound_set`; 为追链条读了 `src/Game/GameEvents.cs`、
`src/Combat/WeaponInstance.cs`、`src/Combat/ThrowableProjectile.cs`、
`src/Modes/*`、`src/Player/PlayerController.cs`、`src/AI/BotBrain.cs`(只读)、
`src/Game/MatchRunner.cs`(只读)、`src/UI/*`(只读)。
**未修改任何源文件、未 build、未跑 Godot。**

---

## 0. 判据 (按本轮纪律)

§BB/§BH 的规律是"**定义齐全、就是没人接**"。音频侧的对应判据:

1. **三列法**: 合成函数存在 (`AudioSynth.*`) → 有播放入口
   (`AudioBus.Play2D/Play3D/PlayGunshot*`) → **链头有人真的调** (事件有发布方、
   且发布方在可达场景里真的跑)。三列全绿才算"玩家听得到"。
2. 无头环境不播声音, 所以判据落在"**有没有调用到播放入口**", 不是"听起来对不对"。
3. 构造不出可达场景的标**不可达** (§AQ3 纪律: 先问可不可达, 再问对不对)。
4. 每条"确认"都沿链走到播放入口为止 (§AQ 两列法不够的教训)。

**先说一个总前提**: `AudioBus` 的拉起依赖
`MatchRunner.SetupAudio()` (MatchRunner.cs:753) 显式碰一次
`AudioBus.Instance` —— 这条已接上 (SetupAudio 在装配第 0.6 步),
所以"整个游戏无声"的历史问题已修。下面的缺口都是**链中段的断点**, 不是总线缺失。

另: `AudioBus.cs` 头部注释 (42-46 行) 说"WeaponFired/Hit/Kill/Footstep
目前没有任何模块发布" —— **已过时**。现在这四个事件都有发布方
(WeaponInstance.cs:329/345, MatchMode.cs:395, PlayerController.cs:893)。
这条过时注释会误导下一个审计的人, 建议顺手更新 (本轮不改)。

---

## 1. 总表

图例: 代码 = 从触发点到 `AudioBus.Play2D/Play3D` 的调用链是否存在;
订阅方 = `EventBus` 上有没有人接 (音频侧); 听得到 = 可达场景里播放入口真的被调到。

| # | 应有反馈 | 有没有代码 | 有没有订阅方 | 玩家听得到吗 | 置信度 |
|---|----------|-----------|-------------|--------------|--------|
| 1 | 本地玩家枪声 (rifle_light/pistol) | 有: `WeaponInstance.PublishFireEvents`→`WeaponFired`→`OnWeaponFired`→`PlayGunshot2D` | 有 (AudioBus) | **听得到** | 高 |
| 2 | 机器人/敌人枪声 (3D) | 有: 同上→`PlayGunshot3D`; 机器人武器 `Body`/`OwnerUnitId` 已设 (MatchRunner.cs:1370-1371) | 有 | **听得到** | 高 |
| 3 | 命中确认闷响 (躯干) | 有: `Hit`→`OnHit`→`HitFlesh` | 有 | **听得到** | 高 |
| 4 | 爆头标记音 | 有: `Hit(headshot)`→`HeadshotDing` (仅枪械路径发 `HitEvent`) | 有 | **听得到** (枪) | 高 |
| 5 | 击杀确认音 | 有: `Kill`→`OnKill`→`KillConfirm` | 有 | **听得到** | 高 |
| 6 | 自己死亡提示 | 有: `Kill(victim=本地)`→`DeathStinger` | 有 | **听得到** | 高 |
| 7 | 挨打提示 | 有: `Damage`→`OnDamage`→`Hurt` (§BG 闭包链已通) | 有 | **听得到** | 高 |
| 8 | 自己脚步声 | 有: `PlayerController.EmitFootstep`→`Footstep`→`OnFootstep` 2D | 有 | **听得到** | 高 |
| 9 | **敌人脚步声** | **无发布方**: `BotBrain.cs:1380` 只调 `BotPerception.ReportFootstep`, 全 `src/AI` 无任何 `FootstepEvent` 发布 | 有 (AudioBus 等着) | **听不到** | 高 (§BH 形态) |
| 10 | `OnGunshot` 兜底枪声通路 | 代码在, 但 `GunshotEvent` **唯一发布方是装配自检探针** (MatchRunner.cs:454, `WeaponId="probe"`→`SoundSetOf` 返回空→提前 return)。注释声称"与 WeaponFired 成对出现"**不成立** | 有 | **听不到** (真实对局永不触发) | **不可达** |
| 11 | **近战挥击声** (melee_blade) | **无代码**: `TryMelee` (WeaponInstance.cs:397) 不发布任何事件、不碰任何播放入口; `melee_blade` 音色定义了, BR-3 也真的被装备 (槽位 3) | 无 | **听不到** | 高 |
| 12 | 近战挥击声 (melee_blunt) | 同上无代码; 且 KG-8 从未被任何装备路径选中 | 无 | **听不到** | **不可达** (双重) |
| 13 | **投掷起手声** (grenade_frag/smoke) | **无代码**: `TryThrow`/`SpawnProjectile` 不发布、不播放; 两个 sound_set 是死配置 | 无 | **听不到** | 高 |
| 14 | **手雷爆炸声** | **无代码**: `ThrowableProjectile.Detonate` 只发 C# 事件 `Exploded` (**全仓库零订阅方**, 注释写着"给模式/音效/AI 感知用"), 不发布 `BombExplodedEvent`, 不播放 `Explosion` | 无 (C4 的 `BombExploded` 订阅方只接 C4) | **听不到** (只有受害者自己听到 #7 的 Hurt) | 高 (§BH 形态 + 第 4 类不一致) |
| 15 | 烟雾弹起烟声 | 无任何代码 | 无 | **听不到** | 高 |
| 16 | 下包 C4 确认音 | 有: `Plant`→`OnPlant`→`C4Beep` 一次性 | 有 | **听得到** (爆破模式) | 高 |
| 17 | **C4 引信倒计时循环蜂鸣** | **全仓库没有**。`OnPlant` 注释说"循环蜂鸣属于模式模块(任务D)", 而 `Demolition.TickPlanted` 没有任何蜂鸣逻辑; `IntelSource.BombBeep` 零写入方 (§BE 已记) | 无 | **听不到** —— 下包后 40 秒引信全程死寂 | 高 |
| 18 | 拆包完成音 | 发布方在 (`Demolition.cs:1132` 发 `DefuseEvent`), 但 **AudioBus 不订阅 `Defuse`**; 仅靠随后 `RoundEnd` 的和弦间接有声 | 无 (音频侧) | **无专门音** (只有回合和弦兜底) | 高 |
| 19 | 回合结束和弦 (爆破) | 有: `RoundEnd`→`OnRoundEnd`→RoundWin/RoundLose | 有 | **听得到** (爆破模式; TDM 无回合, 属设计) | 高 |
| 20 | **对局结束音** | 发布方在 (`MatchMode.EndMatch` 发 `MatchEndEvent`), §BH 修复后**只有 HUD 订阅**; AudioBus 不订阅 `MatchEnd` | 无 (音频侧) | **听不到** —— 终局 4 秒重载全程静默 | 高 (§BH 的音频侧翻版) |
| 21 | **换弹声** | `AudioSynth.ReloadClick` 合成函数写好了, **零调用方**; `WeaponInstance.ReloadChanged` 事件在 WeaponInstance 之外零订阅 | 无 | **听不到** —— 换弹全程静默 | 高 (AudioSynth 内部的"定义了没人接") |
| 22 | 子弹打墙/金属命中声 | `AudioSynth.HitMetal` **零调用方** | 无 | **听不到** | 高 |
| 23 | UI 音 (菜单/按钮/标点) | `UiBeep` 只被 `C4Beep` 用; 主菜单/暂停菜单/设置/命中标记全部无音 | 无 | **听不到** | 高 |
| 24 | 音量滑块实时反馈 | `SettingsPanel.OnMasterChanged/OnSfxChanged` **只写偏好文件**, 不碰 `AudioBus.Instance.MasterVolume/SfxVolume` (注释自己承认是"将来要做"); AudioBus 只在 `_EnterTree` 读一次偏好 | 不适用 | **本局内拖滑块无声学效果**, 下一局才生效 | 高 |
| 25 | 同名声音限流 (12 次/秒) | `AudioBus.Allow()` 实现完整, **零调用方** —— `Play2D/Play3D` 都不经过它。"SC-2 不糊成噪音"的承诺**没有执行**, 只剩 10 个播放机槽位抢占兜底 | 不适用 | 有声, 但限流机制死了 | 高 |
| 26 | `Play2DAudioStream`/`Play3DAudioStream` 公共 API | 零调用方 (死 API) | 不适用 | 无影响 | 高 |
| 27 | `FallbackTone` 兜底音色 | 代码在 (`GunshotForSoundSet` 查不到→rifle_light 参数+一次日志); 但**当前 10 个 sound_set 名全部在 `SoundSetTable` 里**, 触发不了 | 不适用 | 现版本**不可达** | 不可达 (低风险; 若触发有一条日志, 半可见) |
| 28 | `IntelEvent` | 零发布方、零订阅方 —— 完全死事件 (与音频无关, 同型盘点顺带记录) | 无 | 无 | 高 |

---

## 2. 按四类归纳

### 第 1 类: 定义了 sound_set 但没有任何代码播放 (死配置)

`data/weapons.yaml` 共 10 个 sound_set, 逐个核对:

| sound_set | 装备路径可达? | 播放代码存在? | 结论 |
|---|---|---|---|
| rifle_light | 是 (玩家主武器+所有机器人) | 是 | 活 |
| rifle_heavy | **否** — `EquipSlots`/`AttachBot` 只取 `Primaries[0]`, VS-7 永远不上场 | 是 | **死配置** (装备层造成, 非音频层) |
| sniper_bolt | 否 (LMB-45 同上) | 是 | **死配置** |
| smg | 否 (SC-2 同上) | 是 | **死配置** |
| pistol | 是 (玩家副武器槽) | 是 | 活 |
| revolver | 否 (RVP-6 同上) | 是 | **死配置** |
| melee_blade | 是 (玩家近战槽) | **否** — `TryMelee` 不发声 | **死配置** (音频层) |
| melee_blunt | 否 | 否 | **死配置** (双重) |
| grenade_frag | 是 (玩家投掷槽) | **否** — `TryThrow` 不发声 | **死配置** (音频层) |
| grenade_smoke | 是 | **否** | **死配置** (音频层) |

**10 个里只有 2 个 (rifle_light / pistol) 在可达场景里真的响过。**
注意 rifle_heavy/sniper_bolt/smg/revolver 的断点在**装备层** (没有任何换枪路径),
不在音频层 —— 修法不同 (要么给换枪, 要么接受这 4 个音色是死库存)。

### 第 2 类: 该出声的事件没有订阅方 (§BH 形态)

`EventBus` 12 个事件 + Feed, 音频侧缺口:

| 事件 | 发布方 | 音频订阅 | 后果 |
|---|---|---|---|
| `MatchEnd` | MatchMode.EndMatch (字段填对) | **无** | 终局静默 (§BH 音频侧) |
| `Defuse` | Demolition.CompleteDefuse | **无** | 拆包无专门音 |
| `Gunshot` | 仅自检探针 | 有但永不发声 | 死通路 |
| `Intel` | **零发布方** | 无 | 完全死事件 |
| (C# 事件) `ThrowableProjectile.Exploded` | Detonate 真的调 | **零订阅方** | 手雷爆炸无声 |

### 第 3 类: 兜底音色静默替换

- `SoundSetOf` 查不到武器 → `WarnMissingSoundSet` **有告警** (一次), 可见。✓
- `GunshotForSoundSet` 未知 sound_set → 一条 `GD.Print` 后兜底。半可见, 当前不可达。
- `SurfaceUnder` 查不到地面 → 静默退回 "concrete"; `NormalizeSurface` 未知材质→concrete。
  轻微, 不影响"有没有声"。
- **真正的静默替换不在这两个文件里, 而在第 1/2 类**: "枪照样开火、曳光照常飞、
  只是静默"的形态已经被 `WarnMissingSoundSet` 治过, 但**近战/投掷物/手雷爆炸/换弹**
  是另一种静默 —— 连"查不到"的告警都没有, 因为根本没有调用播放入口的代码。

### 第 4 类: 同一类动作声音不一致

1. **爆炸**: C4 有 `Explosion`+`DebrisTail` 双层次; 手雷爆炸**完全无声**。
2. **脚步**: 自己有声 (2D); 机器人脚步**无声** —— 玩家听见敌人枪声却永远听不见敌人脚步,
   "听声辨位"只对枪成立。
3. **目标物**: 下包有 `C4Beep`; 拆包无声; 引信倒计时 40 秒全程无声。
4. **近战 vs 枪**: 枪有开火声+命中声; 刀砍中人了 (受害者听到 Hurt),
   **挥击方什么也听不到**, 且刀永远不发 `HitEvent` → 刀爆头也没有 ding。
5. **爆头**: 枪爆头有 `HeadshotDing`; 但 `HitEvent.Killed` 恒为 `false`
   (WeaponInstance.cs:352 写死), `OnHit` 第三层 `KillConfirm` 是死代码 ——
   击杀确认实际靠 `Kill` 事件补上, 玩家 audible 层面勉强一致, 代码层面有一条死支路。
6. **终局**: 爆破回合结束有和弦; 整场结束 (`MatchEnd`) 两个模式都无声。

---

## 3. 优先级建议 (只列, 不动手)

按"玩家可感知程度 × 修复成本":

1. **手雷爆炸声** (#14): `ThrowableProjectile.Detonate` 里补发 `BombExplodedEvent`
   (或订阅 `Exploded` 后直接播) —— 现成的 `OnBombExploded` 订阅方零改动即生效。
   这是与 §BH 最同型、玩家感知最强的一条。
2. **MatchEnd 音** (#20): AudioBus 订阅 `MatchEnd`, 播胜利/失败 stinger。
   `DeathStinger`/`RoundWin`/`RoundLose` 都是现成的。
3. **C4 引信蜂鸣** (#17): `TickPlanted` 里按剩余时间节流播 `C4Beep`
   (或新建循环音)。`IntelSource.BombBeep` 顺带有了写入方 (§BE 遗留)。
4. **敌人脚步** (#9): `BotBrain` 移动时补发 `FootstepEvent` (与 `ReportFootstep` 并列)。
5. **换弹声** (#21): `WeaponInstance.TryReload`/`FinishReload` 处调
   `AudioBus.Instance.Play2DAudioStream(AudioSynth.ReloadClick(...))` ——
   `ReloadClick` 已经写好且带缓存键, 只差调用。
6. **近战挥击声** (#11): `TryMelee` 里按 `d.SoundSet` 播 `PlayGunshot2D/3D`
   (melee_blade/melee_blunt 音色本来就是按"不是枪"设计的)。
7. **限流接线** (#25): `Play2D/Play3D` 入口补 `Allow(soundKey)` —— 机制现成, 零调用方。
8. 低优先: 拆包音 (#18)、打墙声 (#22)、UI 音 (#23)、音量实时生效 (#24)、
   投掷起手声 (#13)、死 sound_set 的装备路径 (#第1类)。

---

## 4. 置信度说明

- **高**: 静态链逐环核过 (发布点行号、订阅点行号、播放入口行号都在上表/正文),
  且可达场景明确 (本地开火、机器人交火、爆破下包都是正常游玩必发生的事)。
  无头环境不播声音, 所以"听得到"一律指"**播放入口在可达场景里会被调到**"。
- **不可达**: #10 (`OnGunshot` 真实通路, 只有探针发)、#12 (melee_blunt)、
  #27 (`FallbackTone`)、第 1 类中 4 个未装备武器的音色。
  按 §AQ3 纪律: 不可达的缺陷修起来风险大于收益, 列出来是为了**别误判成已修好**。
- 本轮**没有**任何一条结论建立在"听起来对不对"上 —— 全部落在调用链可达性。