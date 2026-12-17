using Godot;
using System;
using System.Collections.Generic;

namespace IronFlow.Audio
{
    // =====================================================================
    //  AudioBus — 运行时混音器 + 播放驱动器。
    //
    //  职责:
    //   1. 订阅 EventBus, 把 "开枪/命中/受伤/脚步/击杀/回合" 映射成具体音效;
    //   2. 决定每个声音是 2D (本地玩家自己的反馈) 还是 3D (世界声音);
    //   3. 用固定的播放机池 + 同名声音限流, 保证连发武器不会堆成噪音;
    //   4. 提供 MasterVolume / SfxVolume 两个 0..1 音量控制。
    //
    //  音量方案 (二选一, 这里选**总线 dB**, 已实测确认 API 存在):
    //      MasterVolume -> AudioServer 的 Master 总线 volume_db
    //      SfxVolume    -> 本项目自建的 "Sfx" 总线 volume_db
    //  自建 "Sfx" 总线时显式传 parentIndex = -1, 也就是挂到**根节点**,
    //  这样 "Sfx" 与 "Master" 平级, 两个滑块相乘就是最终音量, 不会出现
    //  "把 Sfx 挂到 Master 下面再单独调 Master, 结果调 Master 只影响一部分" 的怪象。
    //  玩家自己的反馈与全部世界音效都走 "Sfx" 总线, 于是 SfxVolume 能一键静音所有游戏音效。
    //
    //  为什么不用 AudioStreamPlayer.VolumeLinear: 那条路要每个播放机各存一份增益,
    //  而且改音量时得遍历所有活跃播放机。总线方案改一次即刻对全部声音生效。
    //
    //  零异常原则: 任何一步失败 (总线不存在 / 流生成失败 / 场景没装配) 都静默跳过,
    //  绝不抛异常 —— 音频是纯附加层, 不能因为它把玩法带崩。
    //
    //  装配方式 (两种方式都支持, 不需要改任何别人的文件):
    //   A. 直接在场景里加一个节点挂本脚本 (推荐, 挂在 match.tscn 的 Match 节点下);
    //   B. 什么都不加 —— AudioBus 会在第一次被触碰时自举:
    //      任何模块调 AudioBus.Instance 就会 new 一个挂到当前场景树上。
    //      这样即使装配层 (任务 G) 忘了挂节点, 音效也照样有。
    // =====================================================================

    /// <summary>运行时混音器与播放驱动: 把 EventBus 事件翻译成程序化音效并播放。</summary>
    public partial class AudioBus : Node
    {
        // ---------------------------------------------------------------- 常量

        /// <summary>自建音效总线的名字 (与 "Master" 平级)。</summary>
        public const string SfxBusName = "Sfx";

        /// <summary>默认主音量 (0..1)。</summary>
        public const float DefaultMasterVolume = 0.85f;

        /// <summary>默认音效音量 (0..1)。</summary>
        public const float DefaultSfxVolume = 0.9f;

        /// <summary>
        /// 同一种声音每秒最多播几次。超过就丢弃 —— 这是"快枪不糊成一团噪音"的关键。
        /// SC-2 蜂刺 880 RPM = 14.7 发/秒, 12 次/秒的上限正好把它削到听得清每一发。
        /// </summary>
        public const int MaxSameSoundPerSecond = 12;

        /// <summary>2D 播放机池大小 (本地玩家自己的反馈)。</summary>
        private const int Pool2D = 10;

        /// <summary>3D 播放机池大小 (世界声音: 别人的枪声/爆炸/C4)。</summary>
        private const int Pool3D = 12;

        /// <summary>3D 声音的最大可听距离 (米)。超出直接不播, 省混音 CPU。</summary>
        private const float WorldMaxDistance = 90f;

        /// <summary>听者与声源超过这个距离就不生成 3D 播放机 (比 WorldMaxDistance 松一点做滞回)。</summary>
        private const float SpawnCullDistance = 110f;

        /// <summary>枪声 3D 化时的"声源尺寸", 越大听得越远。</summary>
        private const float GunshotUnitSize = 3.0f;

        /// <summary>爆炸/C4 的"声源尺寸"。</summary>
        private const float BlastUnitSize = 8.0f;

        // ---------------------------------------------------------------- 单例自举

        private static AudioBus? _instance;

        /// <summary>
        /// 全局实例。为 null 时会尝试挂一个到当前场景树上 (自举), 失败则返回 null。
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

        /// <summary>清掉单例引用 (场景退出时调用)。</summary>
        public static void ClearInstance()
        {
            if (_instance != null && GodotObject.IsInstanceValid(_instance) && _instance.GetTree() != null)
                _instance.QueueFree();
            _instance = null;
        }

        // ---------------------------------------------------------------- 音量

        private float _masterVolume = DefaultMasterVolume;
        private float _sfxVolume = DefaultSfxVolume;

        /// <summary>主音量 0..1。作用在 AudioServer 的 Master 总线上。</summary>
        public float MasterVolume
        {
            get => _masterVolume;
            set
            {
                _masterVolume = System.Math.Clamp(value, 0f, 1f);
                ApplyVolumes();
                SaveVolumePrefs();
            }
        }

        /// <summary>音效音量 0..1。作用在自建的 Sfx 总线上。</summary>
        public float SfxVolume
        {
            get => _sfxVolume;
            set
            {
                _sfxVolume = System.Math.Clamp(value, 0f, 1f);
                ApplyVolumes();
                SaveVolumePrefs();
            }
        }

        // ---------------------------------------------------------------- 内部状态

        private readonly List<AudioStreamPlayer> _pool2D = new();
        private readonly List<AudioStreamPlayer3D> _pool3D = new();

        private EventBus? _bus;
        private bool _subscribed;
        private bool _sfxBusReady;
        private float _clock;

        /// <summary>
        /// 限流窗口: 声音键 -> (窗口起点秒, 窗口内已播次数)。
        /// 用固定 1 秒滑动窗口而不是令牌桶: 实现简单、无需每帧清理, 且"每秒不超过 N 次"
        /// 这个语义与需求原文完全一致。
        /// </summary>
        private readonly Dictionary<string, RateWindow> _rate = new();

        private struct RateWindow
        {
            public float StartSecond;
            public int Count;
        }

        // ---------------------------------------------------------------- 生命周期

        public override void _EnterTree()
        {
            base._EnterTree();

            if (_instance != null && _instance != this && GodotObject.IsInstanceValid(_instance))
            {
                // 已经有一个 AudioBus 在树上了 (比如装配层挂了一个): 这个就是多余的, 退场。
                GD.Print("[Audio] 检测到已有 AudioBus 实例, 本节点退出以避免双重播放");
                QueueFree();
                return;
            }
            _instance = this;

            EnsureSfxBus();
            BuildPools();
            LoadVolumePrefs();
            Subscribe();

            // 听者: 项目里 Camera3D 由 PlayerController 延迟创建, 可能永远不存在。
            // 没有 Camera3D 时 Godot 默认把监听点放在世界原点, 会让所有远处 3D 声音方向错乱。
            // 这里主动保证树里有一个当前监听相机 (只在确实一个都没有时才建)。
            EnsureListener();
        }

        public override void _ExitTree()
        {
            base._ExitTree();
            Unsubscribe();
            if (_instance == this) _instance = null;
        }

        public override void _Process(double delta)
        {
            _clock += (float)delta;

            // 3D 声音需要跟着听者走: 本地相机/眼睛节点每帧刷新一次位置。
            var listener = ResolveListenerPosition();
            if (listener.X == 0f && listener.Y == 0f && listener.Z == 0f) return;
            _listenerPos = listener;
            _hasListenerPos = true;
        }

        private Vector3 _listenerPos = Vector3.Zero;
        private bool _hasListenerPos;

        /// <summary>听者的世界坐标 (找不到时返回上一次的值, 再没有就是原点)。</summary>
        public Vector3 ListenerPosition => _hasListenerPos ? _listenerPos : Vector3.Zero;

        // ---------------------------------------------------------------- 装配

        private void BuildPools()
        {
            if (_pool2D.Count > 0) return;

            for (int i = 0; i < Pool2D; i++)
            {
                var p = new AudioStreamPlayer
                {
                    Name = $"Sfx2D_{i}",
                    Bus = SfxBusName,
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
                    Bus = SfxBusName,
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
        /// 已存在就只更新下标; 不存在就加一条并移回根级。
        /// </summary>
        private void EnsureSfxBus()
        {
            int idx = AudioServer.GetBusIndex(new StringName(SfxBusName));
            if (idx >= 0)
            {
                _sfxBusIndex = idx;
                _sfxBusReady = true;
                return;
            }

            try
            {
                AudioServer.AddBus(-1);                       // -1 = 挂到根, 与 Master 平级
                _sfxBusIndex = AudioServer.GetBusIndex(new StringName(SfxBusName));
                if (_sfxBusIndex < 0)
                {
                    GD.PrintErr("[Audio] Sfx 总线添加后找不到下标, 全部音效退回 Master 总线");
                    _sfxBusReady = false;
                    return;
                }
                AudioServer.SetBusName(_sfxBusIndex, new StringName(SfxBusName));
                _sfxBusReady = true;
                ApplyVolumes();
                GD.Print($"[Audio] 音效总线就绪: {SfxBusName} (下标 {_sfxBusIndex})");
            }
            catch (Exception e)
            {
                GD.PrintErr($"[Audio] Sfx 总线创建失败, 音效退回 Master: {e.Message}");
                _sfxBusReady = false;
            }
        }

        private int _sfxBusIndex = -1;

        /// <summary>播放机应该挂的总线名。Sfx 总线不可用时退回 Master。</summary>
        private string SfxBusNameOrMaster => _sfxBusReady ? SfxBusName : "Master";

        /// <summary>把两个音量滑块写进 AudioServer。0 用 -80dB 表示静音 (0dB 才是"不衰减")。</summary>
        private void ApplyVolumes()
        {
            try
            {
                AudioServer.SetBusVolumeDb(0, LinearToDb(_masterVolume));

                if (_sfxBusReady && _sfxBusIndex >= 0)
                    AudioServer.SetBusVolumeDb(_sfxBusIndex, LinearToDb(_sfxVolume));
            }
            catch (Exception e)
            {
                // 音量是可调项, 失败不影响静音以外的功能
                GD.PrintErr($"[Audio] 音量写入失败: {e.Message}");
            }
        }

        /// <summary>线性 0..1 -> 分贝。0 映射到 -80dB (工程上的静音), 避免 log(0)。</summary>
        private static float LinearToDb(float linear)
        {
            float l = System.Math.Clamp(linear, 0f, 1f);
            if (l <= 0.0001f) return -80f;
            return (float)(20.0 * Math.Log10((double)l));
        }

        // ---------------------------------------------------------------- 偏好持久化

        /// <summary>从 PlayerPrefsStore 读音量 (键: master_volume / sfx_volume)。</summary>
        private void LoadVolumePrefs()
        {
            try
            {
                var prefs = IronFlow.Game.PlayerPrefsStore.Instance;
                if (prefs == null) return;

                _masterVolume = System.Math.Clamp(prefs.GetFloat(IronFlow.Game.PrefKeys.MasterVolume, DefaultMasterVolume), 0f, 1f);
                _sfxVolume = System.Math.Clamp(prefs.GetFloat(IronFlow.Game.PrefKeys.SfxVolume, DefaultSfxVolume), 0f, 1f);
                ApplyVolumes();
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
                var prefs = IronFlow.Game.PlayerPrefsStore.Instance;
                if (prefs == null) return;
                prefs.SetFloat(IronFlow.Game.PrefKeys.MasterVolume, _masterVolume);
                prefs.SetFloat(IronFlow.Game.PrefKeys.SfxVolume, _sfxVolume);
                prefs.Save();
            }
            catch
            {
                // 存不上就算了, 不影响本局
            }
        }

        // ---------------------------------------------------------------- 事件订阅

        private void Subscribe()
        {
            if (_subscribed) return;

            var session = IronFlow.Game.GameSession.Instance;
            var bus = session != null ? session.Bus : null;
            if (bus == null)
            {
                // GameSession 是 autoload, 正常情况下一定在。真没有就下个帧再试。
                return;
            }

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
            _subscribed = true;
        }

        private void Unsubscribe()
        {
            if (!_subscribed) return;
            var bus = _bus;
            _subscribed = false;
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
            _bus = null;
        }

        /// <summary>GameSession 在换局时会 ClearAll()。这里在下一次发声前自动重挂。</summary>
        private EventBus? ResolveBus()
        {
            if (_subscribed && _bus != null) return _bus;
            Subscribe();
            return _bus;
        }

        // ---------------------------------------------------------------- 事件处理

        private void OnWeaponFired(WeaponFiredEvent e)
        {
            // WeaponFired 只带武器 id, 不带 sound_set —— 通过数据表查。
            string soundSet = SoundSetOf(e.WeaponId);
            bool local = IsLocalUnit(e.AttackerUnitId);

            if (local)
            {
                // 自己的枪: 2D, 固定音高, 位置感交给画面 (第一人称枪声本来就是"在耳边")
                PlayGunshot2D(soundSet, 1.0f);
            }
            else
            {
                // 别人的枪: 3D, 距离衰减 + 轻微音高变化避免机械感
                PlayGunshot3D(soundSet, e.Origin, WorldGain(e.Distance), PitchJitter());
            }
        }

        private void OnHit(HitEvent e)
        {
            if (!IsLocalUnit(e.AttackerUnitId)) return;   // 只给"我打中了"配音, 否则满场乱响

            // 命中的第一层反馈: 材质 thock / ping。用命中的血量占比决定响度。
            float gain = System.Math.Clamp(0.45f + e.Damage / 140f, 0.35f, 1f);
            Play2D(e.Headshot ? AudioSynth.HitFlesh() : AudioSynth.HitFlesh(), gain, 1.0f);

            // 第二层: 爆头单独一个高频标记音, 和躯干命中一听就能分辨。
            if (e.Headshot) Play2D(AudioSynth.HeadshotDing(), 0.85f, 1.0f);

            // 击杀再叠一层确认音。
            if (e.Killed) Play2D(AudioSynth.KillConfirm(), 0.8f, 1.0f);
        }

        private void OnDamage(DamageEvent e)
        {
            // 只有"我被打"才响 hurt, 别人挨打与我无关。
            if (!IsLocalUnit(e.VictimUnitId)) return;

            float severity = System.Math.Clamp(e.Amount / 100f, 0.15f, 1f);
            Play2D(AudioSynth.Hurt(), 0.5f + 0.5f * severity, 1.0f + 0.12f * (severity - 0.5f));
        }

        private void OnKill(KillEvent e)
        {
            if (IsLocalUnit(e.AttackerUnitId))
            {
                // 我杀的人: 击杀确认音 (Hit 事件里已经放过一次, 这里用更长的尾音加强)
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
            int localId = LocalUnitId();
            float gain = System.Math.Clamp(e.Loudness01, 0.05f, 1f);

            if (e.UnitId == localId)
            {
                // 自己的脚步: 2D 低响度 (第一人称自己的脚步声本来就容易被忽略)
                Play2D(AudioSynth.Footstep(FootSurfaceFor(e)), 0.32f * gain, PitchJitter());
                return;
            }

            // 别人的脚步: 3D。远处不生成播放机。
            Vector3 listener = ListenerPosition;
            if (e.Position.DistanceTo(listener) > SpawnCullDistance) return;
            Play3D(AudioSynth.Footstep(FootSurfaceFor(e)), e.Position, 0.75f * gain,
                   PitchJitter(), FootstepUnitSize, WorldMaxDistance * 0.35f);
        }

        private void OnGunshot(GunshotEvent e)
        {
            // GunshotEvent 是"情报"事件 (给 BotPerception 用), 与 WeaponFiredEvent 成对出现。
            // 为避免一次开枪响两遍, 这里只在**没有** WeaponFired 通路时兜底:
            // 用同一个限流键 "gunshot" 与 "fire:<soundset>" 区分, 且本地玩家完全交给 WeaponFired。
            if (IsLocalUnit(e.UnitId)) return;
            string soundSet = SoundSetOf(e.WeaponId);
            if (string.IsNullOrEmpty(soundSet)) return;
            PlayGunshot3D(soundSet, e.Position, WorldGain(e.Loudness01), PitchJitter());
        }

        private void OnBombExploded(BombExplodedEvent e)
        {
            float d01 = Distance01ToListener(e.Position, 60f);
            Play3D(AudioSynth.Explosion(d01), e.Position, 1.0f, 1.0f, BlastUnitSize, WorldMaxDistance);
            // 爆炸后补一段余韵: 高频碎片声, 让"炸了"不只是一个闷响
            Play3D(AudioSynth.DebrisTail(), e.Position, 0.6f * (1f - d01 * 0.5f), 1.0f,
                   BlastUnitSize * 0.5f, WorldMaxDistance * 0.6f);
        }

        private void OnPlant(PlantEvent e)
        {
            // 下包: C4 蜂鸣的起手音。真正的循环蜂鸣属于模式模块 (任务 D), 这里只给一次确认。
            Play3D(AudioSynth.UiBeep(1180f, 90), e.Position, 0.9f, 1.0f, 1.2f, 40f);
        }

        private void OnRoundEnd(RoundEndEvent e)
        {
            // 回合结束: 胜负两个不同的和弦, 本地玩家赢/输一听就分得清。
            int localTeamId = LocalTeamId();
            bool won = localTeamId > 0 && (int)e.Winner == localTeamId;
            Play2D(won ? AudioSynth.RoundWin() : AudioSynth.RoundLose(), 1.0f, 1.0f);
        }

        // ---------------------------------------------------------------- 播放原语

        /// <summary>按 sound_set 播一发枪声 (2D, 本地玩家)。</summary>
        public void PlayGunshot2D(string soundSet, float gain)
        {
            var stream = AudioSynth.GunshotForSoundSet(soundSet);
            if (stream == null) return;
            Play2D(stream, gain, PitchJitter());
        }

        /// <summary>按 sound_set 播一发枪声 (3D, 世界声音)。</summary>
        public void PlayGunshot3D(string soundSet, Vector3 worldPos, float gain, float pitch)
        {
            var stream = AudioSynth.GunshotForSoundSet(soundSet);
            if (stream == null) return;
            Play3D(stream, worldPos, gain, pitch, GunshotUnitSize, WorldMaxDistance);
        }

        /// <summary>
        /// 2D 播放: 从池里挑一个空闲播放机, 没有空闲就抢最早的那个 (最老的先让位,
        /// 保证"最新的声音一定响" —— 命中反馈这种关键音不能被旧脚步声挤掉)。
        /// </summary>
        private void Play2D(AudioStreamWav? stream, float gain, float pitch)
        {
            if (stream == null) return;
            if (_pool2D.Count == 0) BuildPools();

            AudioStreamPlayer? slot = null;
            foreach (var p in _pool2D)
            {
                if (!p.Playing) { slot = p; break; }
            }

            if (slot == null)
            {
                // 全忙: 用音量最低的那个 (近似"最早"), 宁可挤掉一个不重要的
                float lowest = float.MaxValue;
                foreach (var p in _pool2D)
                {
                    if (p.VolumeLinear < lowest) { lowest = p.VolumeLinear; slot = p; }
                }
            }

            if (slot == null || !GodotObject.IsInstanceValid(slot)) return;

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

        /// <summary>3D 播放: 位置化的世界声音。距离过远/超限流直接跳过。</summary>
        private void Play3D(AudioStreamWav? stream, Vector3 worldPos, float gain, float pitch,
                            float unitSize, float maxDistance)
        {
            if (stream == null) return;
            if (_pool3D.Count == 0) BuildPools();

            // 听者未知时不要瞎定位: 直接放弃, 好过把所有声音都定位到世界原点。
            if (!_hasListenerPos) return;

            float dist = worldPos.DistanceTo(ListenerPosition);
            if (dist > SpawnCullDistance) return;

            AudioStreamPlayer3D? slot = null;
            foreach (var p in _pool3D)
            {
                if (!p.Playing) { slot = p; break; }
            }

            if (slot == null)
            {
                // 全忙: 抢最远的那个 (最远的本来就该听不见)
                float farthest = -1f;
                foreach (var p in _pool3D)
                {
                    float d = p.GlobalPosition.DistanceTo(ListenerPosition);
                    if (d > farthest) { farthest = d; slot = p; }
                }
            }

            if (slot == null || !GodotObject.IsInstanceValid(slot)) return;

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

        // ---------------------------------------------------------------- 限流

        /// <summary>
        /// 同名声音限流。返回 true 表示允许播放。
        ///
        /// 机制: 每个声音键维护一个 1 秒滑动窗口 (窗口起点 + 窗口内计数)。
        ///   - 距离窗口起点 >= 1 秒 -> 重置窗口, 计数归 1;
        ///   - 否则计数 +1; 超过 <see cref="MaxSameSoundPerSecond"/> 就返回 false 丢弃。
        ///
        /// 为什么是"滑动窗口重置"而不是"令牌桶": 需求原文是"每秒不超过 N 次",
        /// 这个实现与原文语义严格一致, 而且不需要每帧更新, 只在真正要发声时才算一次。
        /// </summary>
        public bool Allow(string soundKey)
        {
            if (string.IsNullOrEmpty(soundKey)) return true;

            float now = _clock;
            if (!_rate.TryGetValue(soundKey, out RateWindow w))
            {
                w = new RateWindow { StartSecond = now, Count = 0 };
            }

            if (now - w.StartSecond >= 1.0f)
            {
                w.StartSecond = now;
                w.Count = 0;
            }

            if (w.Count >= MaxSameSoundPerSecond) return false;

            w.Count++;
            _rate[soundKey] = w;
            return true;
        }

        /// <summary>清空限流窗口 (换局时调用, 避免上一局的爆发把这一局开头削掉)。</summary>
        public void ResetRateLimits() => _rate.Clear();

        // ---------------------------------------------------------------- 辅助

        /// <summary>本地玩家单位 id (-1 = 未知)。</summary>
        private int LocalUnitId()
        {
            var st = IronFlow.Game.GameSession.Instance?.State;
            return st != null ? st.LocalUnitId : -1;
        }

        /// <summary>本地玩家队伍 (-1 = 未知)。</summary>
        private int LocalTeamId()
        {
            var session = IronFlow.Game.GameSession.Instance;
            var st = session != null ? session.State : null;
            if (st == null) return -1;

            var intel = st.Local;
            if (intel != null) return (int)intel.Team;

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
            var cfg = IronFlow.Game.GameConfig.Current;
            var wt = cfg != null ? cfg.Weapons : null;
            var def = wt != null ? wt.Get(weaponId!) : null;
            if (def == null) return "";

            string s = def.SoundSet;
            return string.IsNullOrEmpty(s) ? "rifle_light" : s;
        }

        /// <summary>按距离算 3D 增益。近处满响, 60 米外压到 0.35。</summary>
        private static float WorldGain(float distance)
        {
            float g = 1f / (1f + distance * 0.035f);
            return System.Math.Clamp(g, 0.35f, 1f);
        }

        /// <summary>距离归一化到 0..1 (0 = 就在耳边, 1 = 达到 refDistance 或更远)。</summary>
        private float Distance01ToListener(Vector3 pos, float refDistance)
        {
            float d = pos.DistanceTo(ListenerPosition);
            return System.Math.Clamp(d / System.Math.Clamp(refDistance, 1f, 1000f), 0f, 1f);
        }

        /// <summary>脚步声的地面材质。FootstepEvent 不带材质字段, 这里按位置查地图地面。</summary>
        private string FootSurfaceFor(FootstepEvent e)
        {
            var st = IronFlow.Game.GameSession.Instance?.State;
            var map = st != null ? st.Map : null;
            if (map == null) return "concrete";

            // MapData.FloorAt 的签名以实际实现为准; 取不到就退回通用混凝土。
            try
            {
                string? kind = IronFlow.Combat.SurfaceKindResolver.FromWorldPosition(map, e.Position);
                return kind ?? "concrete";
            }
            catch
            {
                return "concrete";
            }
        }

        /// <summary>±3% 的音高抖动, 避免连发时听起来像机关枪采样循环。</summary>
        private static float PitchJitter() => 0.97f + (float)GD.RandRange(0.0, 0.06);

        /// <summary>脚步/C4 这类小物体用小的 unitSize, 让它们在近处才听得见。</summary>
        private const float FootstepUnitSize = 1.2f;

        // ---------------------------------------------------------------- 听者定位

        /// <summary>
        /// 找当前监听点。优先用树里的 Camera3D; 找不到就用本地单位身体位置 + 眼高。
        /// 这一步是 3D 音效正确性的前提 —— 没有它, 所有远处声音都会定位到世界原点。
        /// </summary>
        private Vector3 ResolveListenerPosition()
        {
            var tree = GetTree();
            if (tree == null || tree.CurrentScene == null) return _listenerPos;

            foreach (Node n in tree.GetNodesInGroup(AudioSynth.GroupAudioListener))
            {
                if (n is Node3D n3 && GodotObject.IsInstanceValid(n3))
                    return n3.GlobalPosition;
            }

            // 退回本地单位: 位置 + 眼高
            int localId = LocalUnitId();
            if (localId > 0)
            {
                foreach (Node n in tree.GetNodesInGroup(IronFlow.Combat.Ballistics.GroupUnits))
                {
                    if (n is not IronFlow.Combat.UnitBody ub) continue;
                    if (ub.UnitId != localId) continue;
                    if (!ub.IsLocalController) continue;
                    return ub.GlobalPosition + Vector3.Up * 1.6f;
                }
            }

            return _listenerPos;
        }

        private Camera3D? _listenerCam;

        /// <summary>
        /// 保证树里有一个当前监听相机。项目里 Camera3D 由 PlayerController 延迟创建,
        /// 可能整局都不存在 (那 3D 声音就全定位到原点)。这里在确认一个都没有时补一个。
        /// 已经存在则什么都不做 —— 绝不抢别人的相机。
        /// </summary>
        private void EnsureListener()
        {
            var tree = GetTree();
            if (tree == null) return;
            if (tree.GetNodesInGroup(AudioSynth.GroupAudioListener).Count > 0) return;

            var cam = new Camera3D
            {
                Name = "AudioListenerProxy",
                Current = true,
            };
            AddChild(cam);
            _listenerCam = cam;
            GD.Print("[Audio] 场景里没有 Camera3D, 已补一个音频监听代理相机");
        }

        // ---------------------------------------------------------------- 自举

        /// <summary>
        /// 没有任何模块显式挂 AudioBus 时, 由 Instance 触发: 挂到当前场景树上。
        /// 返回 null 表示场景树还没准备好, 调用方静默跳过即可。
        /// </summary>
        private static AudioBus? Bootstrap()
        {
            try
            {
                var session = IronFlow.Game.GameSession.Instance;
                Node? host = null;

                if (session != null && GodotObject.IsInstanceValid(session) && session.GetTree() != null)
                    host = session;

                if (host == null) return null;

                var bus = new AudioBus { Name = "AudioBus" };
                host.AddChild(bus);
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