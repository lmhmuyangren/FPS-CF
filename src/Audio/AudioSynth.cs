using Godot;
using System;
using System.Collections.Generic;

namespace IronFlow.Audio
{
    // =====================================================================
    //  AudioSynth — 程序化波形合成 (纯 C#, 不依赖任何音频文件)。
    //
    //  为什么全部程序化生成:
    //   - PROJECT_MEMORY §1 要求"素材原创"; §7 要求"音效优先程序化生成";
    //   - 项目自包含、不下载任何音频文件;
    //   - 程序化音效可以**按参数**变形, 所以 10 种 sound_set 能真正发出不同的声音,
    //     而采样文件只能靠变调/裁剪硬凑, 反而更容易听出重复。
    //
    //  合成模型 (每个声音都是这几层的组合):
    //   1. 噪声层  —— 白噪声/带限噪声, 用来做"炸开"的瞬态 (枪口爆风、爆炸、脚步)
    //   2. 音高层  —— 正弦/三角波及其谐波, 用来做"身体"(低频撞击) 与"铃"(高频标记)
    //   3. 包络    —— 指数衰减 exp(-t/tau), 这是所有打击类声音的骨架
    //   4. 单极点低通 —— y += (x - y) * k, k 由截止频率决定。用来把噪声"闷"下去,
    //                   是区分"步枪干脆"与"狙击厚重"的关键旋钮。
    //
    //  缓存: 所有流按参数键缓存进 <see cref="Dictionary{TKey,TValue}"/>。
    //  一把枪打一千发也只生成一次波形 —— 这一点对 45 FPS 的目标 (§17) 很重要,
    //  因为连发武器每秒要请求十几次声音, 重新生成会直接吃掉帧时间。
    //
    //  零异常: 任何一步失败都返回 null (调用方静默跳过), 绝不抛异常。
    //  音频是附加层, 不能因为它把玩法带崩。
    // =====================================================================

    /// <summary>一个声音的合成参数。同时充当缓存键 (字段全部参与 <see cref="object.Equals"/>)。</summary>
    public readonly struct GunshotTone : IEquatable<GunshotTone>
    {
        /// <summary>低频"身体"的基频 (Hz)。越小越厚重。</summary>
        public readonly float BodyHz;

        /// <summary>噪声脉冲的衰减时间常数 (毫秒)。越小越干脆。</summary>
        public readonly float NoiseDecayMs;

        /// <summary>低频撞击的衰减时间常数 (毫秒)。</summary>
        public readonly float BodyDecayMs;

        /// <summary>噪声占比 0..1。高 = 更"炸", 低 = 更" tonal / 金属"。</summary>
        public readonly float NoiseRatio;

        /// <summary>低通截止频率 (Hz)。越低越闷。</summary>
        public readonly float LowpassHz;

        /// <summary>低频层占比 0..1。高 = 胸腔感更强。</summary>
        public readonly float ThumpRatio;

        /// <summary>总时长 (毫秒)。</summary>
        public readonly float LengthMs;

        /// <summary>峰值幅度 0..1。</summary>
        public readonly float Peak;

        public GunshotTone(float bodyHz, float noiseDecayMs, float bodyDecayMs,
                           float noiseRatio, float lowpassHz, float thumpRatio,
                           float lengthMs, float peak)
        {
            BodyHz = bodyHz;
            NoiseDecayMs = noiseDecayMs;
            BodyDecayMs = bodyDecayMs;
            NoiseRatio = noiseRatio;
            LowpassHz = lowpassHz;
            ThumpRatio = thumpRatio;
            LengthMs = lengthMs;
            Peak = peak;
        }

        public bool Equals(GunshotTone other)
            => BodyHz.Equals(other.BodyHz)
            && NoiseDecayMs.Equals(other.NoiseDecayMs)
            && BodyDecayMs.Equals(other.BodyDecayMs)
            && NoiseRatio.Equals(other.NoiseRatio)
            && LowpassHz.Equals(other.LowpassHz)
            && ThumpRatio.Equals(other.ThumpRatio)
            && LengthMs.Equals(other.LengthMs)
            && Peak.Equals(other.Peak);

        public override bool Equals(object? obj) => obj is GunshotTone o && Equals(o);

        public override int GetHashCode()
            => HashCode.Combine(BodyHz, NoiseDecayMs, BodyDecayMs, NoiseRatio,
                                LowpassHz, ThumpRatio, LengthMs, Peak);
    }

    /// <summary>程序化音效合成器。所有方法都是静态的, 返回可直接播放的 <see cref="AudioStreamWav"/>。</summary>
    public static class AudioSynth
    {
        // ---------------------------------------------------------------- 常量

        /// <summary>合成采样率。44100 是 Godot 混音的常见值, 足够覆盖枪声的高频成分。</summary>
        public const int SampleRate = 44100;

        /// <summary>单个流的采样数上限。防止某个参数把内存吃穿 (44.1kHz 下约 4.5 秒)。</summary>
        private const int MaxSamples = 200000;

        /// <summary>场景组名: 参与 3D 音频监听点选举的节点。AudioBus 会把它加到自己身上。</summary>
        public const string GroupAudioListener = "audio_listener";

        // ---------------------------------------------------------------- 缓存

        /// <summary>枪声缓存 (键 = 合成参数)。</summary>
        private static readonly Dictionary<GunshotTone, AudioStreamWav?> GunshotCache = new();

        /// <summary>通用流缓存 (键 = 字符串标签)。</summary>
        private static readonly Dictionary<string, AudioStreamWav?> StreamCache = new();

        /// <summary>声音集合 -> 合成参数。weapons.yaml 的 sound_set 字段直接查这张表。</summary>
        private static readonly Dictionary<string, GunshotTone> SoundSetTable = new()
        {
            // ---- 步枪 ----
            // 锐隼 KVR-9: 中等口径突击步枪。中频为主, 衰减快, 干脆但不薄。
            ["rifle_light"] = new GunshotTone(
                bodyHz: 150f, noiseDecayMs: 42f, bodyDecayMs: 70f,
                noiseRatio: 0.62f, lowpassHz: 5200f, thumpRatio: 0.55f,
                lengthMs: 200f, peak: 0.82f),

            // 裂砧 VS-7: 战斗步枪, 更大口径。更低沉、更长、更重。
            ["rifle_heavy"] = new GunshotTone(
                bodyHz: 108f, noiseDecayMs: 62f, bodyDecayMs: 118f,
                noiseRatio: 0.66f, lowpassHz: 3600f, thumpRatio: 0.78f,
                lengthMs: 320f, peak: 0.92f),

            // ---- 狙击 ----
            // 长喙 LMB-45: .50 级。极重低频 + 长尾 + 明显的"推空气"感。
            // 与 rifle_heavy 的区别: 低频更低、尾巴长三倍、噪声更集中在起音。
            ["sniper_bolt"] = new GunshotTone(
                bodyHz: 62f, noiseDecayMs: 95f, bodyDecayMs: 260f,
                noiseRatio: 0.52f, lowpassHz: 2200f, thumpRatio: 1.0f,
                lengthMs: 620f, peak: 1.0f),

            // ---- 冲锋枪 ----
            // 蜂刺 SC-2: 小口径高射速。短、紧、亮 —— 880 RPM 下必须极短才不糊。
            ["smg"] = new GunshotTone(
                bodyHz: 205f, noiseDecayMs: 24f, bodyDecayMs: 40f,
                noiseRatio: 0.58f, lowpassHz: 7400f, thumpRatio: 0.34f,
                lengthMs: 110f, peak: 0.62f),

            // ---- 手枪 ----
            // 短匕 PX-11: 紧凑、脆、中高频突出。
            ["pistol"] = new GunshotTone(
                bodyHz: 190f, noiseDecayMs: 34f, bodyDecayMs: 58f,
                noiseRatio: 0.60f, lowpassHz: 6000f, thumpRatio: 0.44f,
                lengthMs: 165f, peak: 0.70f),

            // ---- 左轮 ----
            // 双牙 RVP-6: 大口径手枪。低频重、尾音长、带一点"金属余振"。
            ["revolver"] = new GunshotTone(
                bodyHz: 96f, noiseDecayMs: 55f, bodyDecayMs: 130f,
                noiseRatio: 0.55f, lowpassHz: 3000f, thumpRatio: 0.85f,
                lengthMs: 340f, peak: 0.88f),

            // ---- 近战 ----
            // 断齿 BR-3 (刀): 不是枪。破空声 + 高频金属摩擦, 没有低频爆风。
            ["melee_blade"] = new GunshotTone(
                bodyHz: 340f, noiseDecayMs: 16f, bodyDecayMs: 26f,
                noiseRatio: 0.94f, lowpassHz: 9000f, thumpRatio: 0.06f,
                lengthMs: 90f, peak: 0.5f),

            // 撬棍 KG-8 (钝器): 沉重的"铛"。低频厚 + 金属环响, 几乎没有噪声炸开。
            ["melee_blunt"] = new GunshotTone(
                bodyHz: 74f, noiseDecayMs: 30f, bodyDecayMs: 150f,
                noiseRatio: 0.30f, lowpassHz: 2600f, thumpRatio: 0.95f,
                lengthMs: 280f, peak: 0.8f),

            // ---- 投掷物 ----
            // 碎霜 FRAG-M7: 起手是小"啵"的投掷声, 真正的爆炸走 Explosion()。
            ["grenade_frag"] = new GunshotTone(
                bodyHz: 240f, noiseDecayMs: 20f, bodyDecayMs: 36f,
                noiseRatio: 0.72f, lowpassHz: 5000f, thumpRatio: 0.28f,
                lengthMs: 100f, peak: 0.45f),

            // 幕障 SMK-4: 更轻的"嗤"—— 拉环 + 起手。
            ["grenade_smoke"] = new GunshotTone(
                bodyHz: 300f, noiseDecayMs: 18f, bodyDecayMs: 30f,
                noiseRatio: 0.86f, lowpassHz: 8000f, thumpRatio: 0.12f,
                lengthMs: 110f, peak: 0.38f),
        };

        /// <summary>数据表里没配的 sound_set 用的兜底参数 (与 rifle_light 一致)。</summary>
        private static readonly GunshotTone FallbackTone = new(
            bodyHz: 150f, noiseDecayMs: 42f, bodyDecayMs: 70f,
            noiseRatio: 0.62f, lowpassHz: 5200f, thumpRatio: 0.55f,
            lengthMs: 200f, peak: 0.82f);

        /// <summary>weapons.yaml 里出现过的全部 sound_set。用于自检与调试输出。</summary>
        public static IEnumerable<string> KnownSoundSets => SoundSetTable.Keys;

        // ================================================================ 公开 API

        /// <summary>按 sound_set 取枪声流 (带缓存)。查不到用 rifle_light 兜底。</summary>
        public static AudioStreamWav? GunshotForSoundSet(string? soundSet)
        {
            if (string.IsNullOrEmpty(soundSet)) return Gunshot(FallbackTone);
            if (!SoundSetTable.TryGetValue(soundSet!, out GunshotTone tone))
            {
                // 数据表配了一个代码不认识的 sound_set: 不报错, 用兜底参数, 但打一次日志
                // 让配置错误能被看见 (GD.Print 是 BUILD_CONTRACT §4 允许的日志方式)。
                GD.Print($"[Audio] 未知的 sound_set '{soundSet}', 已用 rifle_light 参数兜底");
                tone = FallbackTone;
            }
            return Gunshot(tone);
        }

        /// <summary>按武器 id 取枪声流。走 GameConfig 查 sound_set。</summary>
        public static AudioStreamWav? GunshotForWeapon(string? weaponId)
        {
            if (string.IsNullOrEmpty(weaponId)) return null;

            var cfg = IronFlow.Game.GameConfig.Current;
            var wt = cfg != null ? cfg.Weapons : null;
            var def = wt != null ? wt.Get(weaponId!) : null;
            return GunshotForSoundSet(def != null ? def.SoundSet : null);
        }

        /// <summary>枪声: 噪声爆风 + 低频撞击。参数不同 => 听感不同。</summary>
        public static AudioStreamWav? Gunshot(GunshotTone tone)
        {
            if (GunshotCache.TryGetValue(tone, out AudioStreamWav? cached)) return cached;

            AudioStreamWav? built = null;
            try
            {
                int samples = ClampedSamples(tone.LengthMs);
                if (samples <= 0) return null;

                float[] buf = new float[samples];
                int sr = SampleRate;

                float noiseTau = Math.Max(1f, tone.NoiseDecayMs) * 0.001f * sr;
                float bodyTau = Math.Max(1f, tone.BodyDecayMs) * 0.001f * sr;
                float noiseAmp = System.Math.Clamp(tone.NoiseRatio, 0f, 1f);
                float bodyAmp = System.Math.Clamp(tone.ThumpRatio, 0f, 1f);
                float peak = System.Math.Clamp(tone.Peak, 0.05f, 1f);

                // 单极点低通系数: k = 1 - exp(-2*pi*fc/sr)。
                // fc 越高 k 越接近 1 (几乎不滤波), 越低 k 越小 (越闷)。
                float fc = System.Math.Clamp(tone.LowpassHz, 60f, sr * 0.45f);
                float lpK = 1f - MathF.Exp((float)(-2.0 * Math.PI * fc / sr));

                // 起音: 前 0.4ms 线性淡入, 消除直流台阶造成的"咔"声。
                int attack = Math.Max(1, (int)(0.0004f * sr));

                // 确定性噪声: 用固定种子的 LCG, 不用 GD.RandRange。
                // 原因: 缓存命中后同一发枪声必须**每次都一样**, 否则同一把枪的
                // 连发会出现随机的音色跳变, 听起来像破音。
                uint rng = 0x5EED1234u ^ (uint)tone.GetHashCode();

                float lp = 0f;
                float phase = 0f;
                float bodyOmega = 2f * MathF.PI * tone.BodyHz / sr;

                for (int i = 0; i < samples; i++)
                {
                    float t = i / (float)sr;

                    // --- 噪声层 (爆风) ---
                    float n = NextNoise(ref rng) * 2f - 1f;      // 0..1 -> -1..1
                    n *= MathF.Exp(-i / noiseTau);

                    // --- 低通 (把噪声闷下去) ---
                    lp += (n - lp) * lpK;

                    // --- 音高层: 基频正弦, 频率快速下扫 (模拟枪管共振松弛) ---
                    // 下扫让枪声有"啪"的落点而不是一声纯音。
                    float sweep = MathF.Exp(-i / (bodyTau * 0.5f));
                    phase += bodyOmega * (0.55f + 0.45f * sweep);
                    if (phase > 2f * MathF.PI) phase -= 2f * MathF.PI;
                    float body = MathF.Sin(phase);

                    // 二次谐波: 给一点"金属感", 让声音不至于只是一团低频
                    float harmonic = 0.28f * MathF.Sin(2f * phase);

                    float v = lp * noiseAmp + (body + harmonic) * bodyAmp * 0.6f;

                    // --- 起音淡入 ---
                    if (i < attack) v *= i / (float)attack;

                    // --- 尾部淡出 ---
                    // 窗口长度取自**低频包络的衰减常数**而不是固定百分比:
                    // 长尾音 (狙击 bodyDecay 260ms / 左轮 130ms) 若只淡出最后 8%,
                    // 波形在缓冲结束时仍停在显著幅度上, 播出来就是一声"咔"的截断爆音。
                    // 用 bodyTau 决定窗口, 能保证任何衰减时长的声音都真正收敛到 0。
                    float fadeSamples = bodyTau * 1.6f;
                    float fadeStart = samples - fadeSamples;
                    if (i > fadeStart)
                    {
                        float f = 1f - (i - fadeStart) / fadeSamples;
                        v *= System.Math.Clamp(f, 0f, 1f);
                    }

                    buf[i] = v;
                }

                built = BuildStream(buf, peak);
            }
            catch (Exception e)
            {
                GD.PrintErr($"[Audio] 枪声合成失败: {e.Message}");
                built = null;
            }

            GunshotCache[tone] = built;
            return built;
        }

        /// <summary>命中肉体的短促闷响 ("嗒")。低通噪声 + 一点低频。</summary>
        public static AudioStreamWav? HitFlesh() => Cached("hit_flesh", () =>
        {
            int samples = ClampedSamples(90f);
            float[] buf = new float[samples];
            uint rng = 0xA1CE5EEDu;
            float tau = 0.012f * SampleRate;
            float lp = 0f;

            for (int i = 0; i < samples; i++)
            {
                float n = NextNoise(ref rng) * 2f - 1f;
                lp += (n - lp) * 0.18f;                       // 很闷: 只留低频团块
                float env = MathF.Exp(-i / tau);
                float thump = MathF.Sin(i * 2f * MathF.PI * 120f / SampleRate) * MathF.Exp(-i / (tau * 0.7f));
                buf[i] = (lp * 0.75f + thump * 0.4f) * env;
            }
            return BuildStream(buf, 0.7f);
        });

        /// <summary>命中金属的清脆"叮"。两个高频正弦 + 快衰减。</summary>
        public static AudioStreamWav? HitMetal() => Cached("hit_metal", () =>
        {
            int samples = ClampedSamples(180f);
            float[] buf = new float[samples];
            float f1 = 2400f, f2 = 3620f;
            float tau = 0.045f * SampleRate;

            for (int i = 0; i < samples; i++)
            {
                float t = i / (float)SampleRate;
                float env = MathF.Exp(-i / tau);
                float s = MathF.Sin(2f * MathF.PI * f1 * t) * 0.6f
                        + MathF.Sin(2f * MathF.PI * f2 * t) * 0.4f;
                buf[i] = s * env;
            }
            return BuildStream(buf, 0.55f);
        });

        /// <summary>爆头确认的高频标记音。清亮的"叮", 与躯干命中一听就分得开。</summary>
        public static AudioStreamWav? HeadshotDing() => Cached("headshot_ding", () =>
        {
            int samples = ClampedSamples(240f);
            float[] buf = new float[samples];
            float f = 1760f;                                  // A6
            float tau = 0.09f * SampleRate;

            for (int i = 0; i < samples; i++)
            {
                float t = i / (float)SampleRate;
                float env = MathF.Exp(-i / tau);
                // 基频 + 五度泛音, 听起来像小铃而不是纯 beep
                float s = MathF.Sin(2f * MathF.PI * f * t)
                        + 0.45f * MathF.Sin(2f * MathF.PI * f * 1.5f * t);
                buf[i] = s * 0.5f * env;
            }
            return BuildStream(buf, 0.6f);
        });

        /// <summary>换弹的机械"咔"。极短的高通噪声 + 一个中频 click。</summary>
        public static AudioStreamWav? ReloadClick(float pitch = 1.0f)
        {
            // pitch 参与缓存键, 所以不同音高的 click 各缓存一份, 不会重复生成。
            float p = System.Math.Clamp(pitch, 0.5f, 2f);
            string key = "reload_click_" + p.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
            return Cached(key, () =>
            {
                int samples = ClampedSamples(55f);
                float[] buf = new float[samples];
                uint rng = 0xC11C0000u ^ (uint)(p * 1000f);
                float tau = 0.004f * SampleRate;
                float lp = 0f;
                float fClick = 1500f * p;

                for (int i = 0; i < samples; i++)
                {
                    float t = i / (float)SampleRate;
                    float n = NextNoise(ref rng) * 2f - 1f;
                    lp += (n - lp) * 0.5f;                    // 半开低通: 保留"咔"的高频
                    float env = MathF.Exp(-i / tau);
                    float click = MathF.Sin(2f * MathF.PI * fClick * t) * MathF.Exp(-i / (tau * 1.6f));
                    buf[i] = (lp * 0.55f + click * 0.5f) * env;
                }
                return BuildStream(buf, 0.5f);
            });
        }

        /// <summary>脚步声。surface 决定频谱: 金属/木板/沙石/混凝土各有不同。</summary>
        public static AudioStreamWav? Footstep(string? surface)
        {
            string s = NormalizeSurface(surface);
            return Cached("footstep_" + s, () =>
            {
                int samples = ClampedSamples(120f);
                float[] buf = new float[samples];
                uint rng = 0xF0055EEDu ^ (uint)s.GetHashCode();
                float tau = 0.018f * SampleRate;
                float lp = 0f;

                // 每种地面: 低通系数 + 是否有"ring"(木板/金属的余振)
                float k, ringHz, ringAmp;
                switch (s)
                {
                    case "metal":
                        k = 0.30f; ringHz = 900f; ringAmp = 0.5f; break;
                    case "wood":
                        k = 0.22f; ringHz = 420f; ringAmp = 0.42f; break;
                    case "dirt":
                        k = 0.10f; ringHz = 0f; ringAmp = 0f; break;
                    case "grass":
                        k = 0.13f; ringHz = 0f; ringAmp = 0f; break;
                    case "glass":
                        k = 0.42f; ringHz = 1600f; ringAmp = 0.55f; break;
                    default:                       // concrete / stone / 未知
                        k = 0.16f; ringHz = 0f; ringAmp = 0f; break;
                }

                for (int i = 0; i < samples; i++)
                {
                    float t = i / (float)SampleRate;
                    float n = NextNoise(ref rng) * 2f - 1f;
                    lp += (n - lp) * k;
                    float env = MathF.Exp(-i / tau);
                    float v = lp * 0.8f * env;

                    if (ringAmp > 0f)
                        v += MathF.Sin(2f * MathF.PI * ringHz * t) * ringAmp * MathF.Exp(-i / (tau * 1.8f));

                    buf[i] = v;
                }
                return BuildStream(buf, 0.55f);
            });
        }

        /// <summary>UI 提示音 (菜单/标点反馈)。纯音, 带轻微淡入淡出。</summary>
        public static AudioStreamWav? UiBeep(float freq, float ms)
        {
            float f = System.Math.Clamp(freq, 40f, 12000f);
            float m = System.Math.Clamp(ms, 10f, 2000f);
            string key = "ui_beep_" + f.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)
                       + "_" + m.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
            return Cached(key, () =>
            {
                int samples = ClampedSamples(m);
                float[] buf = new float[samples];
                for (int i = 0; i < samples; i++)
                {
                    float t = i / (float)SampleRate;
                    // 首尾各 8% 做淡入淡出, 避免按键音"啵"一下的爆音
                    float win = System.Math.Clamp(
                        System.Math.Min(i / (samples * 0.08f), (samples - i) / (samples * 0.08f)), 0f, 1f);
                    buf[i] = MathF.Sin(2f * MathF.PI * f * t) * 0.5f * win;
                }
                return BuildStream(buf, 0.45f);
            });
        }

        /// <summary>爆炸低频轰鸣。distance01: 0 = 在耳边, 1 = 很远。</summary>
        public static AudioStreamWav? Explosion(float distance01)
        {
            // 距离量化到 4 档: 既让近/中/远听感不同, 又把缓存条目数控制住。
            float d = System.Math.Clamp(distance01, 0f, 1f);
            int band = (int)(d * 3.99f);
            return Cached("explosion_" + band.ToString(), () =>
            {
                // 越远: 越长、越闷、越轻 (高频被空气吸收)
                float lenMs = 700f + band * 350f;
                float lowpass = 900f - band * 180f;
                float peak = 1.0f - band * 0.18f;

                int samples = ClampedSamples(lenMs);
                float[] buf = new float[samples];
                uint rng = 0xB00B0000u + (uint)band;
                float sr = SampleRate;

                float fc = System.Math.Clamp(lowpass, 60f, sr * 0.45f);
                float lpK = 1f - MathF.Exp((float)(-2.0 * Math.PI * fc / sr));

                // 起爆瞬态很快, 主体轰鸣衰减慢 —— 两条不同 tau 的包络叠加
                float crackTau = 0.006f * sr;
                float boomTau = (0.16f + band * 0.09f) * sr;
                float subOmega = 2f * MathF.PI * (52f - band * 6f) / sr;

                float lp = 0f;
                float subPhase = 0f;

                for (int i = 0; i < samples; i++)
                {
                    float n = NextNoise(ref rng) * 2f - 1f;
                    lp += (n - lp) * lpK;

                    float crack = lp * MathF.Exp(-i / crackTau) * 0.9f;
                    float boom = lp * MathF.Exp(-i / boomTau);

                    // 次低频下扫: 爆炸"推到胸腔"的感觉来自频率快速下降
                    subPhase += subOmega * (0.7f + 0.5f * MathF.Exp(-i / (boomTau * 0.4f)));
                    if (subPhase > 2f * MathF.PI) subPhase -= 2f * MathF.PI;
                    float sub = MathF.Sin(subPhase) * MathF.Exp(-i / (boomTau * 0.8f)) * 0.85f;

                    float v = crack + boom * 0.55f + sub;

                    // 尾部淡出: 窗口取 boomTau 的 1.6 倍, 保证轰鸣真正衰减到 0 再停,
                    // 否则远处的长爆炸会在缓冲末尾被硬切出一声"咔"。
                    float fadeSamples = boomTau * 1.6f;
                    float fadeStart = samples - fadeSamples;
                    if (i > fadeStart)
                        v *= System.Math.Clamp(1f - (i - fadeStart) / fadeSamples, 0f, 1f);

                    buf[i] = v;
                }
                return BuildStream(buf, peak);
            });
        }

        /// <summary>受伤提示 (被击中时的闷哼/警示)。低频+噪声, 短。</summary>
        public static AudioStreamWav? Hurt() => Cached("hurt", () =>
        {
            int samples = ClampedSamples(220f);
            float[] buf = new float[samples];
            uint rng = 0xFF700001u;
            float tau = 0.05f * SampleRate;
            float lp = 0f;

            for (int i = 0; i < samples; i++)
            {
                float t = i / (float)SampleRate;
                float n = NextNoise(ref rng) * 2f - 1f;
                lp += (n - lp) * 0.09f;                       // 很闷
                float env = MathF.Exp(-i / tau);
                // 一个下扫的低频, 像"被闷了一拳"
                float thump = MathF.Sin(2f * MathF.PI * 90f * t * (1f - 0.4f * i / samples)) * 0.7f;
                buf[i] = (lp * 0.7f + thump) * env;
            }
            return BuildStream(buf, 0.75f);
        });

        /// <summary>击杀确认音。两个上行音, 干脆。</summary>
        public static AudioStreamWav? KillConfirm() => Cached("kill_confirm", () =>
        {
            // 两段短音拼在一起: 880 -> 1320 Hz
            int half = ClampedSamples(70f) / 2;
            int samples = half * 2;
            float[] buf = new float[samples];

            for (int i = 0; i < samples; i++)
            {
                float t = i / (float)SampleRate;
                bool first = i < half;
                float f = first ? 880f : 1320f;
                int local = first ? i : i - half;
                float env = MathF.Exp(-local / (0.028f * SampleRate));
                buf[i] = MathF.Sin(2f * MathF.PI * f * t) * 0.45f * env;
            }
            return BuildStream(buf, 0.6f);
        });

        /// <summary>死亡提示音。下行两个音, 低沉。</summary>
        public static AudioStreamWav? DeathStinger() => Cached("death_stinger", () =>
        {
            int samples = ClampedSamples(600f);
            float[] buf = new float[samples];
            int half = samples / 2;

            for (int i = 0; i < samples; i++)
            {
                float t = i / (float)SampleRate;
                bool first = i < half;
                float f = first ? 330f : 196f;
                int local = first ? i : i - half;
                float env = MathF.Exp(-local / (0.16f * SampleRate));
                buf[i] = (MathF.Sin(2f * MathF.PI * f * t) * 0.5f
                        + MathF.Sin(2f * MathF.PI * f * 0.5f * t) * 0.3f) * env;
            }
            return BuildStream(buf, 0.7f);
        });

        /// <summary>回合胜利音。上行三音和弦。</summary>
        public static AudioStreamWav? RoundWin() => Cached("round_win", () => Chord(new float[] { 523f, 659f, 784f }, 260f, 0.55f));

        /// <summary>回合失败音。下行两音, 略闷。</summary>
        public static AudioStreamWav? RoundLose() => Cached("round_lose", () => Chord(new float[] { 392f, 262f }, 340f, 0.5f));

        /// <summary>
        /// 对局结束音 (MatchEndEvent)。比回合音更庄重: 三音、更长、带尾。
        /// win=true 上行大三和弦, false 下行小调, 平局用中间的中性音。
        /// </summary>
        public static AudioStreamWav? MatchEndSting(bool win)
        {
            string key = win ? "match_end_win" : "match_end_lose";
            float[] freqs = win
                ? new float[] { 523f, 659f, 784f, 1047f }
                : new float[] { 523f, 415f, 349f, 262f };
            return Cached(key, () => Chord(freqs, 900f, 0.6f));
        }

        /// <summary>平局音: 两个相同的中性音叠在一起, 没有方向感。</summary>
        public static AudioStreamWav? MatchEndDraw() =>
            Cached("match_end_draw", () => Chord(new float[] { 440f, 440f }, 700f, 0.45f));

        /// <summary>爆炸后的碎片余韵。高频噪声, 短。</summary>
        public static AudioStreamWav? DebrisTail() => Cached("debris_tail", () =>
        {
            int samples = ClampedSamples(400f);
            float[] buf = new float[samples];
            uint rng = 0xDEE15000u;
            float tau = 0.13f * SampleRate;
            float lp = 0f;

            for (int i = 0; i < samples; i++)
            {
                float n = NextNoise(ref rng) * 2f - 1f;
                lp += (n - lp) * 0.55f;                       // 保留高频碎片感
                // 前段强后段弱: 碎片是陆续落地的
                float ramp = 1f - i / (float)samples;
                buf[i] = lp * 0.5f * MathF.Exp(-i / tau) * (0.35f + 0.65f * ramp);
            }
            return BuildStream(buf, 0.5f);
        });

        /// <summary>C4 蜂鸣 (下包/拆除的提示)。</summary>
        public static AudioStreamWav? C4Beep() => UiBeep(1180f, 90f);

        /// <summary>清掉全部缓存 (换局/回到菜单时调用, 释放内存)。</summary>
        public static void ClearCache()
        {
            GunshotCache.Clear();
            StreamCache.Clear();
        }

        // ================================================================ 内部工具

        /// <summary>
        /// 确定性伪随机 (xorshift32)。返回 0..1。
        /// 刻意不用 GD.RandRange: 缓存要求"同一发枪声每次听起来一样",
        /// 全局随机源会让同一把枪的连发音色抖动。
        /// </summary>
        private static uint NextNoise(ref uint state)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return state;
        }

        /// <summary>0..1 的确定性噪声浮点。</summary>
        private static float NextNoiseF(ref uint state) => NextNoise(ref state) / 4294967295f;

        /// <summary>把时长 (毫秒) 换算成采样数并夹到上限。</summary>
        private static int ClampedSamples(float ms)
        {
            int n = (int)(SampleRate * System.Math.Clamp(ms, 1f, 20000f) * 0.001f);
            return System.Math.Clamp(n, 1, MaxSamples);
        }

        /// <summary>地面材质字符串归一化 (未知一律当混凝土)。</summary>
        private static string NormalizeSurface(string? surface)
        {
            if (string.IsNullOrEmpty(surface)) return "concrete";
            string s = surface!.ToLowerInvariant();
            if (s.Contains("metal") || s.Contains("steel") || s.Contains("grate")) return "metal";
            if (s.Contains("wood") || s.Contains("crate") || s.Contains("plywood")) return "wood";
            if (s.Contains("glass")) return "glass";
            if (s.Contains("dirt") || s.Contains("sand") || s.Contains("gravel") || s.Contains("stone")) return "dirt";
            if (s.Contains("grass") || s.Contains("bush") || s.Contains("foliage") || s.Contains("plant")) return "grass";
            return "concrete";
        }

        /// <summary>多音和弦 (胜利/失败音用)。各音错开 40% 时长叠加。</summary>
        private static AudioStreamWav? Chord(float[] freqs, float lengthMs, float peak)
        {
            int samples = ClampedSamples(lengthMs);
            float[] buf = new float[samples];
            float per = freqs.Length > 0 ? samples / (freqs.Length * 2.2f) : samples;

            for (int i = 0; i < samples; i++)
            {
                float t = i / (float)SampleRate;
                float v = 0f;
                for (int k = 0; k < freqs.Length; k++)
                {
                    float start = k * per;
                    if (i < start) continue;
                    float env = MathF.Exp(-(i - start) / (0.2f * SampleRate));
                    v += MathF.Sin(2f * MathF.PI * freqs[k] * (t - start / SampleRate)) * env;
                }
                float tail = System.Math.Clamp(1f - i / (samples * 0.92f), 0f, 1f);
                buf[i] = v / System.Math.Max(1f, freqs.Length) * tail;
            }
            return BuildStream(buf, peak);
        }

        /// <summary>
        /// 带缓存地取一个流。工厂抛异常时返回 null 并记日志 —— 绝不把异常抛给调用方。
        /// </summary>
        private static AudioStreamWav? Cached(string key, Func<AudioStreamWav?> factory)
        {
            if (StreamCache.TryGetValue(key, out AudioStreamWav? cached)) return cached;

            AudioStreamWav? built = null;
            try
            {
                built = factory();
            }
            catch (Exception e)
            {
                GD.PrintErr($"[Audio] 音效 '{key}' 合成失败: {e.Message}");
                built = null;
            }

            StreamCache[key] = built;
            return built;
        }

        /// <summary>
        /// float 单声道缓冲 -> 16-bit PCM 的 <see cref="AudioStreamWav"/>。
        ///
        /// 关于 AudioStreamWav 的属性 (已用独立探针工程对 Godot 4.8 的 GodotSharp.dll 实测确认):
        ///   - 类型名是 <c>AudioStreamWav</c> (**不是** AudioStreamWAV —— Godot 文档里
        ///     的 GDScript 类名带大写, C# 绑定是帕斯卡命名的 Wav);
        ///   - <c>Format</c> / <c>MixRate</c> / <c>Stereo</c> / <c>Data</c> / <c>LoopMode</c> 均可读写;
        ///   - <c>Data</c> 是 <c>byte[]</c>, 16-bit 格式下为**有符号小端** PCM。
        /// 任何一步失败都返回 null, 由调用方静默跳过。
        /// </summary>
        private static AudioStreamWav? BuildStream(float[] samples, float peak)
        {
            if (samples == null || samples.Length == 0) return null;

            int n = samples.Length;
            byte[] pcm = new byte[n * 2];

            // 归一化: 以峰值为准缩放到接近满刻度, 但留出 2% 余量防止削顶。
            float maxAbs = 0f;
            for (int i = 0; i < n; i++)
            {
                float a = MathF.Abs(samples[i]);
                if (a > maxAbs) maxAbs = a;
            }

            float scale = maxAbs > 1e-6f ? (0.98f * System.Math.Clamp(peak, 0.05f, 1f)) / maxAbs : 0f;

            for (int i = 0; i < n; i++)
            {
                float v = samples[i] * scale;
                // 硬削顶而不是让它回绕: 回绕会产生刺耳的爆音
                if (v > 1f) v = 1f;
                else if (v < -1f) v = -1f;

                short s16 = (short)(v * 32767f);
                int o = i * 2;
                pcm[o] = (byte)(s16 & 0xFF);          // 小端: 低字节在前
                pcm[o + 1] = (byte)((s16 >> 8) & 0xFF);
            }

            var wav = new AudioStreamWav
            {
                Format = AudioStreamWav.FormatEnum.Format16Bits,
                MixRate = SampleRate,
                Stereo = false,
                LoopMode = AudioStreamWav.LoopModeEnum.Disabled,
                Data = pcm,
            };

            return wav;
        }

        /// <summary>
        /// 供 AudioBus 使用的监听点组名常量 (与 <see cref="GroupAudioListener"/> 同值)。
        /// 单独暴露一个名字是为了让 AudioBus 里的引用读起来更明确。
        /// </summary>
        public const string ListenerGroup = GroupAudioListener;
    }
}