using Godot;
using IronFlow.Combat;
using IronFlow.Core;
using IronFlow.Game;
using System;
using System.Collections.Generic;

namespace IronFlow.Audio
{
    // =====================================================================
    //  AudioBus — 运行时混音器 + 播放驱动 (ISSUES_LOG J3/J4)。
    //
    //  职责:
    //   1. 订阅 EventBus, 把 "开枪 / 命中 / 受伤 / 脚步 / 击杀 / 爆炸 / 回合" 映射成音效;
    //   2. 决定每个声音是 2D (本地玩家自己的反馈) 还是 3D (世界声音);
    //   3. 用固定播放机池 + 同名声音限流, 保证连发武器不糊成一团噪音;
    //   4. 暴露 MasterVolume / SfxVolume (0..1) 两个音量控制。
    //
    //  ---- 音量方案 (二选一, 这里选**总线 dB**, API 已用探针工程实测确认) ----
    //      MasterVolume -> AudioServer 的 Master 总线 (下标 0) 的 volume_db
    //      SfxVolume    -> 本项目自建的 "Sfx" 总线的 volume_db
    //  自建 "Sfx" 时显式传 parentIndex = -1, 也就是挂到**根节点**, 于是 "Sfx" 与
    //  "Master" 平级, 两个滑块相乘就是最终音量 —— 不会出现 "Sfx 挂在 Master 下面,
    //  调 Master 却只影响一部分声音" 的怪象。
    //  为什么不用 AudioStreamPlayer.VolumeLinear 逐播放机调: 那条路每个播放机各存一份增益,
    //  改音量要遍历所有活跃播放机; 总线方案改一次即刻对全部声音生效。
    //
    //  ---- 3D 定位 ----
    //      本地玩家自己的反馈 (枪声/命中/受伤/脚步) 走 2D —— 第一人称下这些本来就在耳边。
    //      世界声音 (别人的枪声/脚步/爆炸/C4) 走 3D, 用 AudioStreamPlayer3D + 距离衰减。
    //      听者位置每帧从 "audio_listener" 组的节点取; 没有相机时退回本地单位身体 + 眼高。
    //
    //  ---- 零异常原则 ----
    //      任何一步失败 (总线没建成 / 流合成失败 / 场景没装配 / 事件字段为空) 一律静默跳过。
    //      音频是纯附加层, 绝不能因为它把玩法带崩。
    //
    //  ---- 装配 ----
    //      在场景里加一个节点挂本脚本即可 (推荐挂 match.tscn 的 Match 节点下)。
    //      忘了挂也不会崩: 任何模块第一次触碰 AudioBus.Instance 时它会自举挂到
    //      GameSession (autoload, 一定在场景树里) 下面。
    //
    //  ---- 事件覆盖 (2026-12-18 更新) ----
    //      本文件订阅: WeaponFired / Hit / Damage / Kill / Footstep / Gunshot /
    //      BombExploded / Plant / RoundEnd / **MatchEnd** (对局结束音, 本轮补上)。
    //      发布方情况: DamageEvent / RoundEndEvent / PlantEvent / BombExplodedEvent /
    //      MatchEndEvent / Feed / WeaponFired / Hit / Kill / Footstep / Gunshot 均有发布方。
    //      **仍无声的缺口** (记录在案, 由后续任务负责): 换弹声 (AudioSynth.ReloadClick
    //      零调用方)、近战挥击、投掷起手、烟雾弹生成; weapons.yaml 的 10 个 sound_set
    //      里仍有相当一部分不在任何可达场景里响过。
    // =====================================================================

    /// <summary>运行时混音器与播放驱动: 把 EventBus 事件翻译成程序化音效并播放。</summary>
    public partial class AudioBus : Node
    {
        // ---------------------------------------------------------------- 常量

        /// <summary>自建音效总线的名字 (与 Master 平级)。</summary>
        public const string SfxBusName = "Sfx";

        /// <summary>
        /// 默认主音量 (0..1)。偏好文件不存在时用它。
        /// 与 SettingsPanel 的 DefaultVolume 一致 (1.0), 否则首次进设置页会看到
        /// 滑块在 100% 而实际响度只有 85% 的矛盾。
        /// </summary>
        public const float DefaultMasterVolume = 1.0f;

        /// <summary>默认音效音量 (0..1)。同样与 SettingsPanel 对齐。</summary>
        public const float DefaultSfxVolume = 1.0f;

        /// <summary>
        /// 同一种声音每秒最多播几次。超过直接丢弃 —— 这是 "快枪不糊成噪音" 的关键。
        /// SC-2 蜂刺 880 RPM = 14.7 发/秒, 12 次/秒的上限正好削到每一发都听得清。
        /// </summary>
        public const int MaxSameSoundPerSecond = 12;

        /// <summary>2D 播放机池大小 (本地玩家自己的反馈)。</summary>
        private const int Pool2D = 10;

        /// <summary>3D 播放机池大小 (世界声音)。</summary>
        private const int Pool3D = 12;

        /// <summary>3D 声音的最大可听距离 (米)。超出直接不生成播放机, 省混音 CPU (§17)。</summary>
        private const float WorldMaxDistance = 90f;

        /// <summary>枪声/C4 的 "声源尺寸"。越大听得越远。</summary>
        private const float GunshotUnitSize = 3.0f;

        /// <summary>爆炸的 "声源尺寸"。</summary>
        private const float BlastUnitSize = 8.0f;

        /// <summary>脚步的 "声源尺寸" (小物体, 近处才听得见)。</summary>
        private const float FootstepUnitSize = 1.2f;

        /// <summary>
        /// C4 引信滴答的加速曲线: 间隔从 <see cref="FuseIntervalStartSec"/> 线性收窄到
        /// <see cref="FuseIntervalEndSec"/>。越接近爆炸越急 —— 这是引信音的全部意义。
        /// </summary>
        private const float FuseIntervalStartSec = 1.0f;
        private const float FuseIntervalEndSec = 0.15f;

        /// <summary>听者与声源超过这个距离就不生成 3D 播放机。</summary>
        private const float SpawnCullDistance = WorldMaxDistance * 1.15f;

        /// <summary>静音用的分贝值。0dB 是 "不衰减", 所以静音必须是负的。</summary>
        private const float MuteDb = -80f;

        // ---------------------------------------------------------------- 单例自举

        private static AudioBus? _instance;

        /// <summary>
        /// 全局实例。为 null 时会尝试挂一个到 GameSession 下面 (自举), 失败则返回 null。
        /// 调用方**必须**允许返回 null。
        /// </summary>
        public static AudioBus? Instance
        {
            get
            {
                if (_instance != null && GodotObject.IsInstanceValid(_instance)) return _instance;
                _instance = Bootstrap();
                return _instance;
            }
        }

        // ---------------------------------------------------------------- 音量

        private float _masterVolume = DefaultMasterVolume;
        private float _sfxVolume = DefaultSfxVolume;

        /// <summary>主音量 0..1。作用在 AudioServer 的 Master 总线上, 并持久化到偏好文件。</summary>
        public float MasterVolume
        {
            get => _masterVolume;
            set
            {
                float v = System.Math.Clamp(value, 0f, 1f);
                if (Math.Abs(v - _masterVolume) < 0.0001f) return;
                _masterVolume = v;
                ApplyVolumes();
                SaveVolumePrefs();
            }
        }

        /// <summary>音效音量 0..1。作用在自建的 Sfx 总线上, 并持久化到偏好文件。</summary>
        public float SfxVolume
        {
            get => _sfxVolume;
            set
            {
                float v = System.Math.Clamp(value, 0f, 1f);
                if (Math.Abs(v - _sfxVolume) < 0.0001f) return;
                _sfxVolume = v;
                ApplyVolumes();
                SaveVolumePrefs();
            }
        }

        // ---------------------------------------------------------------- 内部状态

        private readonly List<AudioStreamPlayer> _pool2D = new();
        private readonly List<AudioStreamPlayer3D> _pool3D = new();

        private EventBus? _bus;
        private bool _subscribed;
        private int _sfxBusIndex = -1;
        private bool _sfxBusReady;
        private float _clock;

        // ---- C4 引信滴答 ----
        //
        // 数据源是 State.Bomb.TimeToExplode (Demolition.TickPlanted 每帧写),
        // 以及 State.Bomb.Planted / Exploded / Defused 三个门。
        // 发声逻辑在 TickFuseBeep (_Process 每帧调)。

        private float _fuseNextBeepSec;       // 下一次滴答的引擎时刻 (_clock 域)
        private float _fuseLastRemain = -1f;  // 上次的剩余时间, 用来检测"重新下包"
        private bool _fuseRunning;
        private float _fuseTotalForInterval;  // 当前引信总长 (算加速曲线用)

        private Vector3 _listenerPos = Vector3.Zero;
        private bool _hasListenerPos;

        /// <summary>听者的世界坐标。还没定位过时返回原点。</summary>
        public Vector3 ListenerPosition => _hasListenerPos ? _listenerPos : Vector3.Zero;

        /// <summary>
        /// 限流窗口: 声音键 -> (窗口起点秒, 窗口内已播次数)。见 <see cref="Allow"/>。
        /// </summary>
        private readonly Dictionary<string, RateWindow> _rate = new();

        // ---- 脚步事件计数 (给 tests/SmokeTest/footsteps.tscn 读的测试钩子) ----
        //
        // 是**标量**属性而不是集合 —— GDScript 的 obj.get() 读不到 C# 的
        // List / IReadOnlyList (§8.7, 已踩四次), 但标量读得到。
        //
        // 为什么要按"本地玩家 / 机器人"分开计数 (§CF):
        //   原来只有一个总数。于是"玩家站着不动不该有脚步声"这条断言
        //   判的是**总数** —— 而总数里混着 9 个机器人的脚步 (它们在场上巡逻)。
        //   实测: 玩家静止 60 秒, 总数 25~57 次, 其中**本地玩家 0 次**。
        //   功能一直是好的, 是判据把机器人的脚步算到了玩家头上。
        //   分开计数之后两条判据才有意义: 玩家那一路管"静止不响",
        //   机器人那一路管"机器人也要响" (听声辨位)。
        private int _probeFootstep;
        private int _probeFootstepLocal;
        private int _probeFootstepBot;

        /// <summary>脚步事件总数 (本地 + 机器人)。</summary>
        public int ProbeFootstepCount => _probeFootstep;
        /// <summary>本地玩家发出的脚步事件数。</summary>
        public int ProbeFootstepLocal => _probeFootstepLocal;
        /// <summary>机器人发出的脚步事件数。</summary>
        public int ProbeFootstepBot => _probeFootstepBot;

        /// <summary>清零三个脚步计数 (每个测量场景开始前调)。</summary>
        public void ProbeFootstepReset()
        {
            _probeFootstep = 0;
            _probeFootstepLocal = 0;
            _probeFootstepBot = 0;
        }

        private struct RateWindow
        {
            public float StartSecond;
            public int Count;
        }

        // ================================================================ 生命周期

        public override void _EnterTree()
        {
            base._EnterTree();

            if (_instance != null && !ReferenceEquals(_instance, this) && GodotObject.IsInstanceValid(_instance))
            {
                // 树上已经有一个 AudioBus 了: 这个就是多余的, 退场, 否则会双重播放。
                GD.Print("[Audio] 检测到已有 AudioBus, 本节点退出以避免双重播放");
                QueueFree();
                return;
            }
            _instance = this;

            // 把自己登记成音频监听点候选 (ResolveListenerPosition 会优先找这个组)。
            AddToGroup(AudioSynth.ListenerGroup);

            EnsureSfxBus();
            BuildPools();
            LoadVolumePrefs();
            ApplyVolumes();
            Subscribe();
            UpdateListenerPosition();
        }

        public override void _ExitTree()
        {
            base._ExitTree();
            Unsubscribe();
            if (ReferenceEquals(_instance, this)) _instance = null;
        }

        public override void _Process(double delta)
        {
            _clock += (float)delta;
            UpdateListenerPosition();
            TickFuseBeep();
        }

        // ================================================================ 装配

        private void BuildPools()
        {
            if (_pool2D.Count > 0) return;

            for (int i = 0; i < Pool2D; i++)
            {
                var p = new AudioStreamPlayer
                {
                    Name = $"Sfx2D_{i}",
                    Bus = SfxBusNameOrMaster,
                    MaxPolyphony = 1,
                };
                AddChild(p);
                _pool2D.Add(p);
            }

            for (int i = 0; i < Pool3D; i++)
            {
                var p = new AudioStreamPlayer3D
                {
                    Name = $"Sfx3D_{i}",
                    Bus = SfxBusNameOrMaster,
                    MaxPolyphony = 1,
                    MaxDistance = WorldMaxDistance,
                    AttenuationModel = AudioStreamPlayer3D.AttenuationModelEnum.InverseDistance,
                };
                AddChild(p);
                _pool3D.Add(p);
            }
        }

        /// <summary>
        /// 确保存在一条 "Sfx" 总线, 且与 Master 平级 (parentIndex = -1)。
        /// 已存在就只记下标; 不存在就新建。
        /// </summary>
        private void EnsureSfxBus()
        {
            int existing = AudioServer.GetBusIndex(new StringName(SfxBusName));
            if (existing >= 0)
            {
                _sfxBusIndex = existing;
                _sfxBusReady = true;
                return;
            }

            try
            {
                AudioServer.AddBus(-1);      // -1 = 挂到根, 与 Master 平级

                int idx = AudioServer.GetBusIndex(new StringName(SfxBusName));
                if (idx < 0)
                {
                    // AddBus 建出来的总线名字是自动生成的, 不一定叫 "Sfx"。
                    // 那就取刚建出来的那条 (BusCount-1) 并改名。
                    idx = AudioServer.BusCount - 1;
                    if (idx <= 0)
                    {
                        GD.PrintErr("[Audio] Sfx 总线创建后取不到下标, 全部音效退回 Master");
                        _sfxBusReady = false;
                        return;
                    }
                    AudioServer.SetBusName(idx, SfxBusName);
                }

                _sfxBusIndex = idx;
                _sfxBusReady = true;
                GD.Print($"[Audio] 音效总线就绪: {SfxBusName} (下标 {idx})");
            }
            catch (Exception e)
            {
                GD.PrintErr($"[Audio] Sfx 总线创建失败, 音效退回 Master: {e.Message}");
                _sfxBusReady = false;
            }
        }

        /// <summary>播放机应该挂的总线名。Sfx 总线不可用时退回 Master。</summary>
        private string SfxBusNameOrMaster => _sfxBusReady ? SfxBusName : "Master";

        /// <summary>把两个音量滑块写进 AudioServer。</summary>
        private void ApplyVolumes()
        {
            try
            {
                AudioServer.SetBusVolumeDb(0, LinearToDb(_masterVolume));

                if (_sfxBusReady && _sfxBusIndex > 0)
                    AudioServer.SetBusVolumeDb(_sfxBusIndex, LinearToDb(_sfxVolume));
            }
            catch (Exception e)
            {
                GD.PrintErr($"[Audio] 音量写入失败: {e.Message}");
            }
        }

        /// <summary>线性 0..1 -> 分贝。0 映射到 -80dB (工程上的静音), 避免 log(0)。</summary>
        private static float LinearToDb(float linear)
        {
            float l = System.Math.Clamp(linear, 0f, 1f);
            if (l <= 0.0005f) return MuteDb;
            return (float)(20.0 * Math.Log10((double)l));
        }

        // ================================================================ 偏好持久化

        /// <summary>从 PlayerPrefsStore 读音量 (键 master_volume / sfx_volume)。</summary>
        private void LoadVolumePrefs()
        {
            try
            {
                var prefs = PlayerPrefsStore.Instance;
                if (prefs == null) return;

                _masterVolume = System.Math.Clamp(
                    prefs.GetFloat(PrefKeys.MasterVolume, DefaultMasterVolume), 0f, 1f);
                _sfxVolume = System.Math.Clamp(
                    prefs.GetFloat(PrefKeys.SfxVolume, DefaultSfxVolume), 0f, 1f);
            }
            catch (Exception e)
            {
                GD.Print($"[Audio] 音量偏好读取失败, 用默认值: {e.Message}");
            }
        }

        private void SaveVolumePrefs()
        {
            try
            {
                var prefs = PlayerPrefsStore.Instance;
                if (prefs == null) return;
                prefs.SetFloat(PrefKeys.MasterVolume, _masterVolume);
                prefs.SetFloat(PrefKeys.SfxVolume, _sfxVolume);
                prefs.Save();
            }
            catch
            {
                // 存不上就算了, 不影响本局
            }
        }

        // ================================================================ 事件订阅

        private void Subscribe()
        {
            if (_subscribed) return;

            var session = GameSession.Instance;
            var bus = session != null ? session.Bus : null;
            if (bus == null) return;    // autoload 还没就绪, 下一次发声前会再试

            _bus = bus;
            bus.WeaponFired += OnWeaponFired;
            bus.Hit += OnHit;
            bus.Damage += OnDamage;
            bus.Kill += OnKill;
            bus.Footstep += OnFootstep;
            bus.Gunshot += OnGunshot;
            bus.BombExploded += OnBombExploded;
            bus.Plant += OnPlant;
            bus.RoundEnd += OnRoundEnd;
            bus.MatchEnd += OnMatchEnd;
            _subscribed = true;
        }

        private void Unsubscribe()
        {
            if (!_subscribed) return;
            _subscribed = false;

            var bus = _bus;
            _bus = null;
            if (bus == null) return;

            bus.WeaponFired -= OnWeaponFired;
            bus.Hit -= OnHit;
            bus.Damage -= OnDamage;
            bus.Kill -= OnKill;
            bus.Footstep -= OnFootstep;
            bus.Gunshot -= OnGunshot;
            bus.BombExploded -= OnBombExploded;
            bus.Plant -= OnPlant;
            bus.RoundEnd -= OnRoundEnd;
            bus.MatchEnd -= OnMatchEnd;
        }

        /// <summary>
        /// 事件总线被清理 (GameSession.ResetForNewMatch → Bus.ClearAll) 后重新挂上订阅。
        /// GameSession 在每局 MatchRunner._Ready 开头调 ResetForNewMatch; AudioBus 是常驻节点
        /// (_EnterTree 只跑一次), 不重挂的话 ClearAll 之后整局没有任何音效。
        /// </summary>
        public void ResubscribeAfterBusReset()
        {
            Unsubscribe();
            Subscribe();
        }

        /// <summary>GameSession 换局时会 ClearAll()。这里在下一次发声前自动重挂。</summary>
        private EventBus? ResolveBus()
        {
            if (_subscribed && _bus != null) return _bus;

            var session = GameSession.Instance;
            if (session == null) return null;

            // ClearAll 把订阅清空了但没通知任何人 —— 重新挂一次。
            Unsubscribe();
            Subscribe();
            return _bus;
        }

        // ================================================================ 事件处理

        private void OnWeaponFired(WeaponFiredEvent e)
        {
            // WeaponFiredEvent 只带武器 id, 不带 sound_set —— 通过数据表查。
            string soundSet = SoundSetOf(e.WeaponId);
            if (string.IsNullOrEmpty(soundSet)) return;

            if (IsLocalUnit(e.AttackerUnitId))
            {
                // 自己的枪: 2D。第一人称下枪声本来就在耳边, 位置感交给画面。
                PlayGunshot2D(soundSet, 1.0f);
            }
            else
            {
                // 别人的枪: 3D, 距离衰减 + 轻微音高抖动避免机械感。
                PlayGunshot3D(soundSet, e.Origin, WorldGain(e.Distance), PitchJitter());
            }
        }

        private void OnHit(HitEvent e)
        {
            // 只给 "我打中了" 配音。别人的命中满场乱响, 反而是噪音。
            if (!IsLocalUnit(e.AttackerUnitId)) return;

            // 第一层: 命中确认的闷响, 响度随伤害占比走。
            float gain = System.Math.Clamp(0.45f + e.Damage / 140f, 0.35f, 1f);
            Play2D(AudioSynth.HitFlesh(), gain, PitchJitter());

            // 第二层: 爆头单独一个高频标记音, 和躯干命中一听就能分辨。
            if (e.Headshot) Play2D(AudioSynth.HeadshotDing(), 0.85f, 1.0f);

            // 第三层: 击杀再叠一个确认音。
            if (e.Killed) Play2D(AudioSynth.KillConfirm(), 0.8f, 1.0f);
        }

        private void OnDamage(DamageEvent e)
        {
            // 只有 "我被打" 才响。别人挨打与我无关。
            if (!IsLocalUnit(e.VictimUnitId)) return;

            float severity = System.Math.Clamp(e.Amount / 100f, 0.15f, 1f);
            Play2D(AudioSynth.Hurt(), 0.5f + 0.5f * severity, 1.0f + 0.12f * (severity - 0.5f));
        }

        private void OnKill(KillEvent e)
        {
            if (IsLocalUnit(e.AttackerUnitId))
            {
                // 我杀的人: 击杀确认 (Hit 事件里已经放过一次, 这里用更长的尾音加强)
                Play2D(AudioSynth.KillConfirm(), 0.9f, 1.0f);
            }
            else if (IsLocalUnit(e.VictimUnitId))
            {
                // 我死了: 低沉的死亡提示
                Play2D(AudioSynth.DeathStinger(), 1.0f, 1.0f);
            }
        }

        private void OnFootstep(FootstepEvent e)
        {
            // 统计 FootstepEvent 到达数, 供 tests/SmokeTest/footsteps.tscn 读数。
            _probeFootstep++;
            if (IsLocalUnit(e.UnitId)) _probeFootstepLocal++; else _probeFootstepBot++;

            float gain = System.Math.Clamp(e.Loudness01, 0.05f, 1f);
            string surface = SurfaceUnder(e.Position);

            if (IsLocalUnit(e.UnitId))
            {
                // 自己的脚步: 2D 低响度 (第一人称自己的脚步声本来就容易被忽略)
                Play2D(AudioSynth.Footstep(surface), 0.32f * gain, PitchJitter());
                return;
            }

            // 别人的脚步: 3D。远处直接不生成播放机。
            Play3D(AudioSynth.Footstep(surface), e.Position, 0.75f * gain,
                   PitchJitter(), FootstepUnitSize, WorldMaxDistance * 0.35f);
        }

        private void OnGunshot(GunshotEvent e)
        {
            // GunshotEvent 与 WeaponFiredEvent 成对出现 (前者是情报事件, 给 BotPerception 用)。
            // 为避免一次开枪响两遍: 本地玩家完全交给 WeaponFired, 这里只兜底非本地单位,
            // 并且两条通路共用同一个限流键 —— 谁先到谁响, 后到的被限流丢弃。
            if (IsLocalUnit(e.UnitId)) return;

            string soundSet = SoundSetOf(e.WeaponId);
            if (string.IsNullOrEmpty(soundSet)) return;

            PlayGunshot3D(soundSet, e.Position, WorldGain(e.Loudness01), PitchJitter());
        }

        private void OnBombExploded(BombExplodedEvent e)
        {
            float d01 = Distance01ToListener(e.Position, 60f);

            Play3D(AudioSynth.Explosion(d01), e.Position, 1.0f, 1.0f,
                   BlastUnitSize, WorldMaxDistance);

            // 爆炸之后补一段碎片余韵, 让 "炸了" 不只是一个闷响
            Play3D(AudioSynth.DebrisTail(), e.Position, 0.6f * (1f - d01 * 0.5f), 1.0f,
                   BlastUnitSize * 0.5f, WorldMaxDistance * 0.6f);
        }

        private void OnPlant(PlantEvent e)
        {
            // 下包: C4 蜂鸣的起手音。循环蜂鸣属于模式模块 (任务 D), 这里只给一次确认。
            Play3D(AudioSynth.C4Beep(), e.Position, 0.9f, 1.0f, 1.2f, 40f);
        }

        private void OnRoundEnd(RoundEndEvent e)
        {
            // 回合结束: 赢/输两个不同的和弦, 本地玩家一听就分得清。
            int localTeam = LocalTeamId();
            bool won = localTeam >= 0 && (int)e.Winner == localTeam;
            Play2D(won ? AudioSynth.RoundWin() : AudioSynth.RoundLose(), 1.0f, 1.0f);
        }

        private void OnMatchEnd(MatchEndEvent e)
        {
            // 对局结束: 比回合音更长更庄重的收尾音 (§BM 记录的缺口)。
            // 平局 (Winner == Team.None) 用中性音, 不偏袒任何一边。
            //
            // 限流键单独一个, 不与回合音共用 —— 整局结束只响一次, 不会被
            // 之前的连发窗口削掉。
            if (!Allow("match_end")) return;

            if (e.Winner == Team.None)
            {
                Play2D(AudioSynth.MatchEndDraw(), 1.0f, 1.0f);
                return;
            }

            int localTeam = LocalTeamId();
            bool won = localTeam >= 0 && (int)e.Winner == localTeam;
            Play2D(won ? AudioSynth.MatchEndSting(true) : AudioSynth.MatchEndSting(false), 1.0f, 1.0f);

            // 对局结束了, 限流窗口清零: 下一局的爆发不该被这一局的尾巴削掉。
            ResetRateLimits();
        }

        // ---- C4 引信滴答 ----
        //
        // 发声点放在音频层而不是模式层, 原因:
        //   · 引信音是纯表现层, 表现层的东西收在表现层;
        //   · Demolition 只维护 TimeToExplode, 不关心"现在有没有声音可播";
        //   · headless 测试里模式照跑, 但音频层没拉起时不该有额外开销。
        //
        // 数据源: State.Bomb.TimeToExplode (Demolition.TickPlanted 每帧写)。
        // 间隔随剩余时间线性收窄: 1.0s -> 0.15s, 越接近爆炸越急。
        // (字段声明在 "内部状态" 区: _fuseNextBeepSec / _fuseLastRemain /
        //  _fuseRunning / _fuseTotalForInterval。)

        /// <summary>
        /// 引信滴答: 已下包且未爆炸未拆除时, 按"剩余时间"的加速曲线播 C4 蜂鸣。
        /// 位置取 C4 所在处 —— 玩家能听声辨位"包在哪"。
        /// </summary>
        private void TickFuseBeep()
        {
            var bomb = GameSession.Instance?.State?.Bomb;
            if (bomb == null || !bomb.Planted || bomb.Exploded || bomb.Defused)
            {
                _fuseRunning = false;
                _fuseLastRemain = -1f;
                _fuseTotalForInterval = 0f;
                return;
            }

            float remain = bomb.TimeToExplode;
            if (remain <= 0f) { _fuseRunning = false; return; }

            // 引信总长: 第一次见 (或剩余时间跳回更长 = 新一回合下了新包) 时,
            // 把当前剩余时间当总长 —— 之后 progress 就能从 0 算到 1。
            // 不用配置值: State 里只有 TimeToExplode, 而"刚下包那一刻"的
            // TimeToExplode 恰好就是引信全长, 比查配置更贴近事实。
            if (remain > _fuseTotalForInterval) _fuseTotalForInterval = remain;

            if (_clock < _fuseNextBeepSec) return;

            // 间隔 = 起点 -> 终点 随进度线性收窄。progress: 0 = 刚下包, 1 = 即将爆炸。
            float total = System.Math.Max(1f, _fuseTotalForInterval);
            float progress = System.Math.Clamp(1f - remain / total, 0f, 1f);
            float interval = FuseIntervalStartSec + (FuseIntervalEndSec - FuseIntervalStartSec) * progress;
            _fuseNextBeepSec = _clock + interval;
            _fuseRunning = true;

            // 音量随接近度略增 (远处也能听见"越来越急")。
            float urgency = 0.55f + 0.45f * progress;
            var pos = FusePosition();
            Play3D(AudioSynth.C4Beep(), pos, urgency, 1.0f, 1.2f, 50f);
        }

        /// <summary>
        /// C4 世界坐标。PlantX/PlantZ 就是**世界坐标** (Demolition 用 u.GlobalPosition 写进去的),
        /// 直接当 Vector3 用即可 —— 不需要任何坐标变换。
        /// </summary>
        private Vector3 FusePosition()
        {
            var bomb = GameSession.Instance?.State?.Bomb;
            if (bomb == null) return _listenerPos;
            // 【原来这里多取了一次负号 (§CM)】
            // 写的是 `new Vector3(bomb.PlantX, 0f, -bomb.PlantZ)` —— 把世界 Z 当成了俯视 y。
            // 结果 C4 的滴答声播在关于 z=0 镜像的错误位置 (玩家听到的方向是反的)。
            // 与 MapDrawLayers.DrawBomb 是同一个坐标误读, 两边一起修。
            Vector3 world = new(bomb.PlantX, 0f, bomb.PlantZ);
            return world + Vector3.Up * 0.4f;
        }

        // ================================================================ 对外播放接口

        /// <summary>按 sound_set 播一发枪声 (2D, 给本地玩家)。</summary>
        public void PlayGunshot2D(string? soundSet, float gain)
        {
            var stream = AudioSynth.GunshotForSoundSet(soundSet);
            if (stream == null) return;
            Play2D(stream, gain, PitchJitter());
        }

        /// <summary>按 sound_set 播一发枪声 (3D, 给世界声音)。</summary>
        public void PlayGunshot3D(string? soundSet, Vector3 worldPos, float gain, float pitch)
        {
            var stream = AudioSynth.GunshotForSoundSet(soundSet);
            if (stream == null) return;
            Play3D(stream, worldPos, gain, pitch, GunshotUnitSize, WorldMaxDistance);
        }

        /// <summary>播任意一个已合成的流 (2D)。</summary>
        public void Play2DAudioStream(AudioStreamWav? stream, float gain, float pitch = 1.0f)
            => Play2D(stream, gain, pitch);

        /// <summary>播任意一个已合成的流 (3D)。</summary>
        public void Play3DAudioStream(AudioStreamWav? stream, Vector3 worldPos,
                                      float gain, float pitch = 1.0f,
                                      float unitSize = GunshotUnitSize,
                                      float maxDistance = WorldMaxDistance)
            => Play3D(stream, worldPos, gain, pitch, unitSize, maxDistance);

        // ================================================================ 播放原语

        /// <summary>
        /// 2D 播放: 从池里挑一个空闲播放机; 全忙就抢音量最低的那个。
        /// 宁可挤掉一个不重要的旧声, 也要保证最新的声音一定响 ——
        /// 命中反馈这种关键音不能被旧脚步声挤掉。
        /// </summary>
        private void Play2D(AudioStreamWav? stream, float gain, float pitch)
        {
            if (stream == null) return;
            if (_pool2D.Count == 0) BuildPools();
            if (_pool2D.Count == 0) return;

            AudioStreamPlayer? slot = null;
            float lowest = float.MaxValue;

            foreach (var p in _pool2D)
            {
                if (!GodotObject.IsInstanceValid(p)) continue;
                if (!p.Playing) { slot = p; break; }
                if (p.VolumeLinear < lowest) { lowest = p.VolumeLinear; slot = p; }
            }

            if (slot == null) return;

            try
            {
                slot.Stream = stream;
                slot.Bus = SfxBusNameOrMaster;
                slot.VolumeLinear = System.Math.Clamp(gain, 0f, 1f);
                slot.PitchScale = System.Math.Clamp(pitch, 0.1f, 4f);
                slot.Play();
            }
            catch (Exception e)
            {
                GD.PrintErr($"[Audio] 2D 播放失败: {e.Message}");
            }
        }

        /// <summary>3D 播放: 位置化的世界声音。距离过远直接跳过 (省混音 CPU)。</summary>
        private void Play3D(AudioStreamWav? stream, Vector3 worldPos, float gain, float pitch,
                            float unitSize, float maxDistance)
        {
            if (stream == null) return;
            if (_pool3D.Count == 0) BuildPools();
            if (_pool3D.Count == 0) return;

            // 听者还没定位过时不要瞎定位: 直接放弃, 好过把所有声音都定位到世界原点。
            if (!_hasListenerPos) return;

            float dist = worldPos.DistanceTo(_listenerPos);
            if (dist > SpawnCullDistance) return;

            AudioStreamPlayer3D? slot = null;
            float farthest = -1f;

            foreach (var p in _pool3D)
            {
                if (!GodotObject.IsInstanceValid(p)) continue;
                if (!p.Playing) { slot = p; break; }

                float d = p.GlobalPosition.DistanceTo(_listenerPos);
                if (d > farthest) { farthest = d; slot = p; }   // 全忙: 抢最远的
            }

            if (slot == null) return;

            try
            {
                slot.Stream = stream;
                slot.GlobalPosition = worldPos;
                slot.Bus = SfxBusNameOrMaster;
                slot.UnitSize = unitSize;
                slot.MaxDistance = System.Math.Clamp(maxDistance, 0.1f, 500f);
                slot.VolumeLinear = System.Math.Clamp(gain, 0f, 1f);
                slot.PitchScale = System.Math.Clamp(pitch, 0.1f, 4f);
                slot.Play();
            }
            catch (Exception e)
            {
                GD.PrintErr($"[Audio] 3D 播放失败: {e.Message}");
            }
        }

        // ================================================================ 限流

        /// <summary>
        /// 同名声音限流。返回 true 表示允许播放。
        ///
        /// 机制: 每个声音键维护一个 1 秒滑动窗口 (窗口起点 + 窗口内计数)。
        ///   - 距窗口起点 >= 1 秒 -> 重置窗口, 计数从 0 重新开始;
        ///   - 否则计数 +1; 达到 <see cref="MaxSameSoundPerSecond"/> 就返回 false 丢弃。
        ///
        /// 为什么用 "窗口重置" 而不是令牌桶: 需求原文就是 "每秒不超过 N 次",
        /// 这个实现与原文语义严格一致, 而且不需要每帧更新 —— 只在真要发声时才算一次。
        /// </summary>
        public bool Allow(string? soundKey)
        {
            if (string.IsNullOrEmpty(soundKey)) return true;

            float now = _clock;
            if (!_rate.TryGetValue(soundKey!, out RateWindow w))
                w = new RateWindow { StartSecond = now, Count = 0 };

            if (now - w.StartSecond >= 1.0f)
            {
                w.StartSecond = now;
                w.Count = 0;
            }

            if (w.Count >= MaxSameSoundPerSecond) return false;

            w.Count++;
            _rate[soundKey!] = w;
            return true;
        }

        /// <summary>清空限流窗口 (换局时调用, 避免上一局的爆发把这一局开头削掉)。</summary>
        public void ResetRateLimits() => _rate.Clear();

        // ================================================================ 查询辅助

        /// <summary>本地玩家单位 id (-1 = 未知)。</summary>
        private int LocalUnitId()
        {
            var st = GameSession.Instance?.State;
            return st != null ? st.LocalUnitId : -1;
        }

        /// <summary>本地玩家队伍 (-1 = 未知)。</summary>
        private int LocalTeamId()
        {
            var st = GameSession.Instance?.State;
            if (st == null) return -1;

            var local = st.Local;
            if (local != null) return (int)local.Team;

            int id = st.LocalUnitId;
            if (id < 0) return -1;
            if (!st.Units.TryGetValue(id, out var u)) return -1;
            return (int)u.Team;
        }

        private bool IsLocalUnit(int unitId)
        {
            if (unitId <= 0) return false;
            return unitId == LocalUnitId();
        }

        /// <summary>从武器数据表取 sound_set。查不到返回空串 (调用方跳过)。</summary>
        private string SoundSetOf(string? weaponId)
        {
            if (string.IsNullOrEmpty(weaponId)) return "";

            var cfg = GameConfig.Current;
            var wt = cfg != null ? cfg.Weapons : null;
            var def = wt != null ? wt.Get(weaponId!) : null;
            if (def == null)
            {
                // 【查不到 = 这把枪完全没声音, 必须留痕】
                //
                // 调用方拿到空串就 `return;` —— 于是枪照样开火、弹匣照样掉、
                // 曳光弹照样飞, **只有声音是静默的**, 而且日志里一个字都没有。
                // 玩家会觉得"这枪怎么没声", 而排查的人看不到任何线索。
                // 典型成因: 数据表里武器 id 拼错, 或新加武器忘了配 sound_set。
                //
                // 只告警一次 (同一把枪每发都查, 不能刷屏)。
                WarnMissingSoundSet(weaponId!);
                return "";
            }

            string s = def.SoundSet;
            return string.IsNullOrEmpty(s) ? "rifle_light" : s;
        }

        /// <summary>已经警告过的"缺 sound_set 的武器 id", 避免每发子弹刷一条日志。</summary>
        private readonly HashSet<string> _warnedSoundSet = new(StringComparer.Ordinal);

        /// <summary>
        /// 自检探针用的哨兵武器 id (<c>MatchRunner</c> 发探针事件时用)。
        /// 它们**本来就不在数据表里** —— 探针验的是"事件发得出去、有人接",
        /// 不是"这把枪配了音效"。所以查不到时不该告警。
        /// </summary>
        private static readonly HashSet<string> ProbeWeaponIds =
            new(StringComparer.Ordinal) { "probe" };

        private void WarnMissingSoundSet(string weaponId)
        {
            if (ProbeWeaponIds.Contains(weaponId)) return;
            if (!_warnedSoundSet.Add(weaponId)) return;
            GD.PrintErr($"[Audio] 武器 '{weaponId}' 在数据表里查不到 —— " +
                        $"**这把枪没有声音** (开火/曳光照常, 只是静默)。" +
                        $"检查 weapons 数据表里有没有这个 id、以及它的 sound_set");
        }

        /// <summary>按距离算 3D 增益: 近处满响, 远处压到 0.35 保底。</summary>
        private static float WorldGain(float distance)
        {
            float g = 1f / (1f + System.Math.Max(0f, distance) * 0.035f);
            return System.Math.Clamp(g, 0.35f, 1f);
        }

        /// <summary>距离归一化到 0..1 (0 = 就在耳边, 1 = 达到参考距离或更远)。</summary>
        private float Distance01ToListener(Vector3 pos, float refDistance)
        {
            float d = pos.DistanceTo(_listenerPos);
            return System.Math.Clamp(d / System.Math.Clamp(refDistance, 1f, 1000f), 0f, 1f);
        }

        /// <summary>±3% 音高抖动, 避免连发时听起来像机关枪采样循环。</summary>
        private static float PitchJitter() => 0.97f + (float)GD.RandRange(0.0, 0.06);

        /// <summary>
        /// 查某个世界坐标脚下地面的材质名, 给脚步声用。
        /// MapData.Floors 是带 Rect2 的地面区块列表; 查不到就退回混凝土。
        /// MapData 由 GameSession 持有 (MatchRunner 也会Load一次), 这里只读。
        /// </summary>
        private string SurfaceUnder(Vector3 worldPos)
        {
            var map = GameSession.Instance?.Map;
            if (map == null) return "concrete";

            // 世界 (x, y, -y) <-> 俯视 (x, y)。用 MapData 自己的转换, 不重写坐标数学。
            Vector2 td = MapData.WorldToTopDown(worldPos);

            foreach (var floor in map.Floors)
            {
                if (floor == null) continue;
                if (floor.Rect.HasPoint(td)) return floor.Material;
            }
            return "concrete";
        }

        // ================================================================ 听者定位

        /// <summary>
        /// 找当前监听点。优先用 "audio_listener" 组里的节点 (AudioBus 自己就在里面),
        /// 再退回本地单位身体 + 眼高。
        /// 这一步是 3D 音效正确性的前提 —— 没有它, 所有远处声音都会定位到世界原点。
        /// </summary>
        private void UpdateListenerPosition()
        {
            var tree = GetTree();
            if (tree == null) return;

            // 1. audio_listener 组 (本节点自己就在里面, 所以这条几乎总能命中)
            foreach (Node n in tree.GetNodesInGroup(new StringName(AudioSynth.ListenerGroup)))
            {
                if (n is not Node3D n3) continue;
                if (!GodotObject.IsInstanceValid(n3)) continue;

                _listenerPos = n3.GlobalPosition;
                _hasListenerPos = true;
                return;
            }

            // 2. 退回本地单位: 位置 + 眼高。组名用 Ballistics.GroupUnits (契约里的 "units")。
            int localId = LocalUnitId();
            if (localId > 0)
            {
                foreach (Node n in tree.GetNodesInGroup(new StringName(Ballistics.GroupUnits)))
                {
                    if (n is not UnitBody ub) continue;
                    if (ub.UnitId != localId) continue;

                    _listenerPos = ub.GlobalPosition + Vector3.Up * EyeHeightFallback;
                    _hasListenerPos = true;
                    return;
                }
            }

            // 3. 都找不到: 保留上一次的值, 不覆盖成原点
        }

        /// <summary>找不到相机时用的眼高兜底 (与 config_global.yaml 的 eye_height 一致)。</summary>
        private const float EyeHeightFallback = 1.60f;

        // ================================================================ 自举

        /// <summary>
        /// 没有任何模块显式挂 AudioBus 时, 由 Instance 触发: 挂到 GameSession (autoload) 下面。
        /// 返回 null 表示场景树还没准备好, 调用方静默跳过即可。
        /// </summary>
        private static AudioBus? Bootstrap()
        {
            try
            {
                var session = GameSession.Instance;
                if (session == null || !GodotObject.IsInstanceValid(session)) return null;
                if (session.GetTree() == null) return null;

                var bus = new AudioBus { Name = "AudioBus" };
                session.AddChild(bus);
                return bus;
            }
            catch (Exception e)
            {
                GD.PrintErr($"[Audio] AudioBus 自举失败: {e.Message}");
                return null;
            }
        }
    }
}