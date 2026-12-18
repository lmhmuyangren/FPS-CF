using Godot;
using System;
using System.Collections.Generic;

namespace IronFlow.Game
{
    /// <summary>
    /// 玩家偏好设置持久化 (鼠标灵敏度 / FOV / 反转 Y / 音量)。
    ///
    /// 存储位置: <c>user://player_prefs.json</c> —— Godot 的用户数据目录
    /// (Windows 上是 %APPDATA%\Godot\app_userdata\&lt;项目名&gt;\)。
    ///
    /// 设计原则:
    ///   - **任何失败都不抛异常**: 文件缺失 / JSON 损坏 / 写入失败一律退回默认值并打日志。
    ///   - 静态单例 <see cref="Instance"/>, 首次访问时自动 <see cref="Load"/> 一次。
    ///   - 修改值后调用 <see cref="Save"/> 落盘; 也可以攒着最后统一保存。
    ///
    /// 用法示例:
    ///   float sens = PlayerPrefsStore.Instance.GetFloat(PrefKeys.MouseSensitivity, 0.0022f);
    ///   PlayerPrefsStore.Instance.SetFloat(PrefKeys.MouseSensitivity, 0.003f);
    ///   PlayerPrefsStore.Instance.Save();
    ///
    /// 契约注意: Godot 4 的容器是 <c>Godot.Collections.Dictionary</c>
    /// (Dictionary&lt;string, Variant&gt;), 判存在用 ContainsKey, 不用 Contains。
    /// </summary>
    public sealed class PlayerPrefsStore
    {
        private const string PrefFilePath = "user://player_prefs.json";

        private static PlayerPrefsStore? _instance;

        /// <summary>
        /// 全局单例。首次访问时创建并自动从磁盘加载一次 (文件缺失/损坏时静默用默认值)。
        /// 永远不会返回 null。
        /// </summary>
        public static PlayerPrefsStore Instance
        {
            get
            {
                _instance ??= CreateAndLoad();
                return _instance;
            }
        }

        /// <summary>
        /// 返回已存在的单例; 从未初始化过时返回 null (null-safe, 不触发加载)。
        /// 供"可能早于单例初始化"的调用方做安全检查。
        /// </summary>
        public static PlayerPrefsStore? InstanceOrNull => _instance;

        private static PlayerPrefsStore CreateAndLoad()
        {
            var s = new PlayerPrefsStore();
            try
            {
                s.Load();
            }
            catch (Exception e)
            {
                // Load 内部已兜底, 这里只是双保险: 单例创建路径绝不允许抛异常。
                GD.PrintErr($"[Prefs] 初始化异常, 使用默认值: {e.Message}");
            }
            return s;
        }

        private readonly Dictionary<string, Variant> _data = new();
        private bool _dirty;

        private PlayerPrefsStore() { }

        /// <summary>
        /// 从磁盘加载偏好设置。文件不存在或损坏时静默使用默认值 (不抛异常)。
        /// 通常在进程启动时由 <see cref="Instance"/> 自动调用一次。
        /// </summary>
        public void Load()
        {
            _data.Clear();

            if (!FileAccess.FileExists(PrefFilePath))
            {
                GD.Print("[Prefs] 偏好文件不存在, 使用默认值: " + PrefFilePath);
                return;
            }

            string text;
            using (var f = FileAccess.Open(PrefFilePath, FileAccess.ModeFlags.Read))
            {
                if (f == null)
                {
                    GD.PrintErr($"[Prefs] 无法打开偏好文件: {PrefFilePath} (错误 {FileAccess.GetOpenError()})");
                    return;
                }
                text = f.GetAsText();
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                GD.Print("[Prefs] 偏好文件为空, 使用默认值");
                return;
            }

            try
            {
                Variant json = Json.ParseString(text);
                if (json.VariantType != Variant.Type.Dictionary)
                {
                    GD.PrintErr("[Prefs] 偏好文件不是 JSON 对象, 使用默认值");
                    return;
                }

                // Godot 4: 显式强转到 Godot.Collections.Dictionary (不要用 .AsString())。
                var dict = (Godot.Collections.Dictionary)json;

                // Godot 4: Godot.Collections.Dictionary.Keys 迭代出的是 **Variant**, 不是 string
                // (它不是泛型 Dictionary<string, Variant>, 键在 C# 侧是 Variant 装箱)。
                // 所以必须先 AsString() 再当字典键用 —— 直接 _data[k] 会 CS1503。
                foreach (Variant kv in dict.Keys)
                {
                    string key = kv.AsString();
                    _data[key] = (Variant)dict[key];
                }

                GD.Print($"[Prefs] 已加载 {_data.Count} 项偏好设置");
            }
            catch (Exception e)
            {
                // 文件损坏 (手写坏 JSON 等) 也走这里: 清库回默认值, 绝不抛。
                GD.PrintErr($"[Prefs] 解析偏好文件失败, 回退默认值: {e.Message}");
                _data.Clear();
            }
        }

        /// <summary>
        /// 把当前内存中的偏好写回磁盘。有变更时才写 (由脏标记控制)。
        /// 写入失败只打日志, 不抛异常。
        /// </summary>
        public void Save()
        {
            if (!_dirty) return;

            var dict = new Godot.Collections.Dictionary();
            foreach (var kv in _data)
            {
                dict[kv.Key] = kv.Value;
            }

            string json = Json.Stringify(dict);
            if (string.IsNullOrEmpty(json))
            {
                GD.PrintErr("[Prefs] JSON 序列化失败, 跳过保存");
                return;
            }

            using (var f = FileAccess.Open(PrefFilePath, FileAccess.ModeFlags.Write))
            {
                if (f == null)
                {
                    GD.PrintErr($"[Prefs] 无法写入偏好文件: {PrefFilePath} (错误 {FileAccess.GetOpenError()})");
                    return;
                }
                f.StoreString(json);
                f.Flush();
            }

            _dirty = false;
            GD.Print($"[Prefs] 已保存 {_data.Count} 项偏好到 {PrefFilePath}");
        }

        // ---------------------------------------------------------------- 类型化读取

        /// <summary>
        /// 读取 float。键不存在 (或类型不符) 时返回 <paramref name="fallback"/>。
        /// </summary>
        public float GetFloat(string key, float fallback)
        {
            if (!_data.TryGetValue(key, out var v)) return fallback;

            return v.VariantType switch
            {
                Variant.Type.Int => v.AsInt32(),
                Variant.Type.Float => (float)v.AsDouble(),
                _ => fallback,
            };
        }

        /// <summary>
        /// 读取 bool。键不存在 (或类型不符) 时返回 <paramref name="fallback"/>。
        /// </summary>
        public bool GetBool(string key, bool fallback)
        {
            if (!_data.TryGetValue(key, out var v)) return fallback;

            return v.VariantType switch
            {
                Variant.Type.Bool => v.AsBool(),
                _ => fallback,
            };
        }

        /// <summary>
        /// 读取 int。键不存在 (或类型不符) 时返回 <paramref name="fallback"/>。
        /// </summary>
        public int GetInt(string key, int fallback)
        {
            if (!_data.TryGetValue(key, out var v)) return fallback;

            return v.VariantType switch
            {
                Variant.Type.Int => v.AsInt32(),
                Variant.Type.Float => (int)v.AsDouble(),
                _ => fallback,
            };
        }

        /// <summary>
        /// 读取 string。键不存在 (或类型不符) 时返回 <paramref name="fallback"/>。
        /// </summary>
        public string GetString(string key, string fallback)
        {
            if (!_data.TryGetValue(key, out var v)) return fallback;

            return v.VariantType switch
            {
                Variant.Type.String => v.AsString(),
                _ => fallback,
            };
        }

        // ---------------------------------------------------------------- 类型化写入 (自动标脏)

        /// <summary>写入 float 并标记需要保存。</summary>
        public void SetFloat(string key, float value)
        {
            _data[key] = value;
            _dirty = true;
        }

        /// <summary>写入 bool 并标记需要保存。</summary>
        public void SetBool(string key, bool value)
        {
            _data[key] = value;
            _dirty = true;
        }

        /// <summary>写入 int 并标记需要保存。</summary>
        public void SetInt(string key, int value)
        {
            _data[key] = value;
            _dirty = true;
        }

        /// <summary>写入 string 并标记需要保存。</summary>
        public void SetString(string key, string value)
        {
            _data[key] = value;
            _dirty = true;
        }

        // ---------------------------------------------------------------- 辅助

        /// <summary>判断某个键是否存在于内存中 (不检查磁盘)。</summary>
        public bool Has(string key) => _data.ContainsKey(key);

        /// <summary>
        /// 键是否已被**用户设置过** (内存里有值)。
        /// 调用方可用它区分"用户显式存过"和"从没碰过", 从而决定是否回退到
        /// 代码默认值。例: PlayerCamera 只在该键存在时才覆盖自己的导出默认。
        /// </summary>
        public bool Exists(string key) => _data.ContainsKey(key);

        /// <summary>删除一个键并标记需要保存。</summary>
        public void Remove(string key)
        {
            if (_data.Remove(key)) _dirty = true;
        }

        /// <summary>清空所有偏好并标记需要保存。</summary>
        public void Clear()
        {
            if (_data.Count == 0) return;
            _data.Clear();
            _dirty = true;
        }
    }

    /// <summary>
    /// 偏好键名常量。集中定义, 避免硬编码字符串散落各处。
    /// 值域约定见 <c>src/UI/SettingsPanel.cs</c>。
    /// </summary>
    public static class PrefKeys
    {
        /// <summary>鼠标灵敏度 (弧度/像素)。默认来自 config_global.yaml 的 player.mouse_sensitivity_default。</summary>
        public const string MouseSensitivity = "mouse_sensitivity";

        /// <summary>视野 FOV (度)。默认来自 config_global.yaml 的 player.fov。</summary>
        public const string Fov = "fov";

        /// <summary>反转 Y 轴。</summary>
        public const string InvertY = "invert_y";

        /// <summary>主音量 0..1。</summary>
        public const string MasterVolume = "master_volume";

        /// <summary>音效音量 0..1。</summary>
        public const string SfxVolume = "sfx_volume";

        /// <summary>
        /// 画质档位: 0=低 1=中 2=高。默认 1 (中)。
        ///
        /// <para><b>为什么这个偏好项必须存在</b>: 需求的硬指标是
        /// "普通笔记本稳定 45 FPS, 最低 30"。而阴影是单一场景里
        /// 最贵的一项 (project.godot 里那盏 DirectionalLight3D 是
        /// <c>shadow_enabled=true</c>, 且阴影分辨率用的引擎默认值)。
        /// 没有这个开关, 卡的就是**玩家自己**——只能眼看着掉帧。</para>
        ///
        /// <para>低档位关掉阴影 + 降 MSAA, 中档降阴影分辨率, 高档保持默认。
        /// 三档都**不改玩法**, 只改画面开销。</para>
        /// </summary>
        public const string QualityLevel = "quality_level";
    }
}