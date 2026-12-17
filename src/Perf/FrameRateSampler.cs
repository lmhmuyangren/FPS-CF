using Godot;
using System.Collections.Generic;

namespace IronFlow.Perf
{
    /// <summary>
    /// 帧率采样器。
    ///
    /// <para><b>为什么必须有这个</b>: 需求里写死了"普通笔记本稳定 45 FPS, 最低 30",
    /// 但项目里**一行帧率测量代码都没有** —— 也就是说这条硬性验收标准
    /// 之前根本无法验证。没有测量就没有优化, 只能靠猜。</para>
    ///
    /// <para>采样策略: 每帧累加帧数与耗时, 每 <see cref="ReportIntervalSec"/> 秒
    /// 输出一次统计 (平均 / 最低 / 低于阈值的帧占比)。</para>
    ///
    /// <para>为什么不用 <c>Engine.GetFramesPerSecond()</c> 单独一个数就够:
    /// 那个是**瞬时值**, 会掩盖卡顿。"平均 60 但有一帧掉到 12" 对 FPS 来说是致命的,
    /// 而瞬时值可能正好采在好帧上。所以要同时记最低帧和低于阈值的比例。</para>
    /// </summary>
    public sealed partial class FrameRateSampler : Node
    {
        /// <summary>目标平均帧率 (需求: 普通笔记本稳定 45)。</summary>
        public const float TargetFps = 45f;

        /// <summary>可接受最低帧率 (需求: 最低 30)。</summary>
        public const float FloorFps = 30f;

        /// <summary>单次卡顿超过这个毫秒数就算"掉帧" (33ms ≈ 30 FPS)。</summary>
        public const float StallMs = 33f;

        /// <summary>多久输出一次统计 (秒)。</summary>
        public const float ReportIntervalSec = 3f;

        private int _frames;
        private float _elapsed;
        private float _worstFpsInWindow = float.MaxValue;
        private float _maxFrameMs;
        private int _stalledFrames;
        private bool _reportEnabled = true;

        /// <summary>累计统计 (供测试/调试读)。</summary>
        public int TotalFrames => _totalFrames;

        /// <summary>全局最差瞬时帧率。卡顿才是体验杀手, 所以这个比平均值更重要。</summary>
        public float WorstFps => _worstFps;

        /// <summary>全程平均帧率。</summary>
        public float AvgFps => _totalSec > 0f ? _totalFrames / _totalSec : 0f;

        private int _totalFrames;
        private float _totalSec;
        private float _worstFps = float.MaxValue;

        /// <summary>开关统计输出 (正式游玩时可以关掉, 只保留累计值)。</summary>
        public bool ReportEnabled
        {
            get => _reportEnabled;
            set => _reportEnabled = value;
        }

        public override void _Ready()
        {
            // 用 ProcessMode.Always: 暂停时也要继续测, 否则"暂停很流畅"会掩盖真实负载。
            // 注意 Godot 4 的枚举名是 ProcessModeEnum。
            ProcessMode = ProcessModeEnum.Always;
        }

        public override void _Process(double delta)
        {
            // delta == 0 的帧会让 1/delta 变成 inf, 之前就是这么算出"最差 0.0 FPS"的。
            // 直接跳过 —— 它对统计没有意义。
            if (delta <= 0.0) return;

            float ms = (float)delta * 1000f;
            float fps = 1f / (float)delta;

            _totalFrames++;
            _totalSec += (float)delta;

            if (fps < _worstFps) _worstFps = fps;
            if (fps < _worstFpsInWindow) _worstFpsInWindow = fps;

            if (ms > StallMs) _stalledFrames++;
            if (ms > _maxFrameMs) _maxFrameMs = ms;

            _frames++;
            _elapsed += (float)delta;

            if (_elapsed < ReportIntervalSec) return;

            float avg = _frames / _elapsed;
            int stallPct = _frames > 0 ? _stalledFrames * 100 / _frames : 0;
            float winWorst = _worstFpsInWindow == float.MaxValue ? 0f : _worstFpsInWindow;

            string verdict = avg >= TargetFps ? "达标"
                           : avg >= FloorFps ? "偏低 (低于 45 目标)"
                           : "**不达标** (低于 30 底线)";

            GD.Print($"[Perf] {_elapsed:F1}s 内: 平均 {avg:F1} FPS, " +
                     $"本窗最差 {winWorst:F1} FPS, " +
                     $"最长帧 {_maxFrameMs:F1}ms, 掉帧 {_stalledFrames}/{_frames} ({stallPct}%) → {verdict}");

            if (avg < FloorFps)
                GD.PrintErr($"[Perf] 帧率低于底线 {FloorFps} —— 需要优化 (见 PROJECT_MEMORY §17)");

            // 复位窗口
            _frames = 0;
            _elapsed = 0f;
            _worstFpsInWindow = float.MaxValue;
            _maxFrameMs = 0f;
            _stalledFrames = 0;
        }

        /// <summary>
        /// 打一份累计摘要 (对局结束时调)。
        /// 用 <c>WorstFps</c> 而不是平均帧来看"最坏情况"—— 卡顿才是体验杀手。
        /// </summary>
        public void PrintSummary()
        {
            if (_totalSec <= 0f) { GD.Print("[Perf] 无采样数据"); return; }

            float avg = _totalFrames / _totalSec;
            GD.Print($"[Perf] 累计: {_totalFrames} 帧 / {_totalSec:F1}s = 平均 {avg:F1} FPS, " +
                     $"全局最差 {_worstFps:F1} FPS");

            // 顺带打分项报告。为什么在这里而不是装配自检里:
            // 自检是装配后 0.6 秒跑的, 那时雷达一次都还没画过, 打出来永远"无分项数据"。
            PrintPerfReport();
        }

        /// <summary>
        /// 打印分项平均耗时。静态方法, 方便 GDScript 侧的测试场景直接调
        /// (GDScript 调不到静态类的静态方法, 所以包一层实例方法给 PrintSummary 用)。
        /// </summary>
        public static void PrintPerfReport() => PerfTimer.PrintReport();
    }

    /// <summary>
    /// 分项耗时打点。用来定位"到底哪一慢"。
    ///
    /// <para>用法:
    /// <code>
    /// using var t = PerfTimer.Begin("Radar");
    /// ... 画雷达 ...
    /// </code>
    /// 每次 Begin 会在 Dispose 时累加到对应名字上。</para>
    ///
    /// <para>为什么需要: 帧率低的时候只知道"慢", 不知道"哪慢"。
    /// 有了分项数据才能判断该优化雷达、大地图还是 AI。</para>
    /// </summary>
    public static class PerfTimer
    {
        private static readonly Dictionary<string, double> Totals = new();
        private static readonly Dictionary<string, int> Counts = new();
        private static bool _enabled = true;

        /// <summary>开关打点 (正式游玩时开销虽小但仍有, 可关)。</summary>
        public static bool Enabled
        {
            get => _enabled;
            set => _enabled = value;
        }

        public readonly struct Scope : System.IDisposable
        {
            private readonly string _name;
            private readonly long _start;

            internal Scope(string name)
            {
                _name = name;
                _start = _enabled ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
            }

            public void Dispose()
            {
                if (!_enabled) return;

                double ms = System.Diagnostics.Stopwatch.GetElapsedTime(_start).TotalMilliseconds;

                lock (Totals)
                {
                    Totals.TryGetValue(_name, out double t);
                    Totals[_name] = t + ms;

                    Counts.TryGetValue(_name, out int c);
                    Counts[_name] = c + 1;
                }
            }
        }

        public static Scope Begin(string name) => new(name);

        /// <summary>打印各分项的平均耗时 (毫秒/次)。按耗时降序。</summary>
        public static void PrintReport()
        {
            List<(string Name, double AvgMs, int Count)> rows = new();
            lock (Totals)
            {
                foreach (var kv in Totals)
                {
                    int c = Counts.TryGetValue(kv.Key, out int n) ? n : 1;
                    rows.Add((kv.Key, kv.Value / c, c));
                }
            }

            if (rows.Count == 0) { GD.Print("[Perf] 无分项数据"); return; }

            rows.Sort((a, b) => b.AvgMs.CompareTo(a.AvgMs));

            GD.Print("[Perf] 分项平均耗时 (ms/次):");
            foreach (var r in rows)
                GD.Print($"    {r.Name,-16} {r.AvgMs,7:F3} ms  ×{r.Count}");
        }

        public static void Reset()
        {
            lock (Totals) { Totals.Clear(); Counts.Clear(); }
        }
    }
}