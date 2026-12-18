using Godot;
using System.Collections.Generic;
using System.IO;

namespace IronFlow.World
{
    /// <summary>
    /// 角色/道具模型资产加载器。
    ///
    /// <para><b>为什么需要这个</b>: 项目现在所有可见的东西都是程序化灰盒
    /// (BoxMesh 拼的盒子、CylinderMesh 拼的枪)。Blender 那边的真模型还没产出,
    /// 但**替换路径必须先就位** —— 否则模型做好那天还要改一遍加载代码。
    /// 有了这层, 把 .glb 丢进 assets/models/ 就自动生效, 代码一行不改。</para>
    ///
    /// <para>设计约束 (与 <see cref="MapMaterialLibrary"/> 保持一致):</para>
    /// <list type="bullet">
    /// <item>一律走 <c>ResourceLoader.Exists</c> 守卫 —— 文件缺失就退回灰盒, **绝不抛异常**。</item>
    /// <item>找不到就返回 null, 由调用方决定怎么退 (通常是继续用程序化灰盒)。</item>
    /// <item>同一资源只加载一次 (缓存), 14 个单位不该各读一遍文件。</item>
    /// </list>
    ///
    /// <para>约定目录: <c>res://assets/models/characters/</c> (角色)、
    /// <c>res://assets/models/props/</c> (道具)、<c>res://assets/models/weapons/</c> (武器)。
    /// 命名: <c>{类别}_{id}.glb</c>, 例如 <c>character_operator.glb</c>。</para>
    /// </summary>
    public static class ModelLibrary
    {
        private static readonly string[] CharacterDirs =
        {
            "res://assets/models/characters/",
            "res://assets/models/",
        };

        private static readonly string[] PropDirs =
        {
            "res://assets/models/props/",
            "res://assets/models/",
        };

        private static readonly string[] WeaponDirs =
        {
            "res://assets/models/weapons/",
            "res://assets/models/",
        };

        /// <summary>已加载的场景缓存 (key = res:// 路径)。</summary>
        private static readonly Dictionary<string, PackedScene> SceneCache = new();

        /// <summary>尝试过的路径缓存 (key = 逻辑 id, value = 找到的 res:// 路径或空串)。</summary>
        private static readonly Dictionary<string, string> ResolvedCache = new();

        /// <summary>是否输出解析日志。默认关 —— 14 个单位刷屏很难看。</summary>
        public static bool Verbose { get; set; }

        /// <summary>成功加载过的模型数 (调试/自检用)。</summary>
        public static int LoadedCount => SceneCache.Count;

        /// <summary>解析失败过的逻辑 id 数 (自检用: 大于 0 说明有模型缺失)。</summary>
        public static int MissingCount { get; private set; }

        /// <summary>
        /// 缺过模型的逻辑 id 列表 (格式 <c>category:id</c>)。
        ///
        /// <para><c>MissingCount</c> 只说"缺了几个", 不说**缺的是哪几个** ——
        /// 而"缺 5 个"这个数字对修模型的人毫无用处。明细原先藏在
        /// <see cref="Verbose"/> 后面 (默认关), 于是自检报出来的永远只是个计数。</para>
        /// </summary>
        public static IReadOnlyList<string> MissingIds => _missingIds;

        private static readonly List<string> _missingIds = new();

        // ------------------------------------------------------------------
        //  角色
        // ------------------------------------------------------------------

        /// <summary>
        /// 加载角色模型。找不到返回 null (调用方应退回程序化灰盒)。
        /// </summary>
        /// <param name="characterId">逻辑 id, 例如 "operator"。会拼成 character_{id}.glb 去试。</param>
        public static Node3D? InstantiateCharacter(string? characterId)
            => Instantiate("character", characterId, CharacterDirs);

        /// <summary>加载道具模型。</summary>
        public static Node3D? InstantiateProp(string? propId)
            => Instantiate("prop", propId, PropDirs);

        /// <summary>加载武器模型 (第一人称视图模型优先用它)。</summary>
        public static Node3D? InstantiateWeapon(string? weaponId)
            => Instantiate("weapon", weaponId, WeaponDirs);

        // ------------------------------------------------------------------
        //  内部
        // ------------------------------------------------------------------

        private static Node3D? Instantiate(string category, string? id, string[] dirs)
        {
            if (string.IsNullOrEmpty(id)) return null;

            string logicalKey = category + ":" + id;

            // 已经查过且没找到 → 不再重复扫目录 (14 个单位会各查一次)
            if (ResolvedCache.TryGetValue(logicalKey, out string? cached))
            {
                if (cached.Length == 0) return null;
                return Instance(cached);
            }

            string? found = Resolve(category, id, dirs);

            ResolvedCache[logicalKey] = found ?? "";
            if (found == null)
            {
                MissingCount++;
                // 同一 id 只记一次 (14 个单位可能各查一次同一个键 ——
                // 虽然上面有缓存, 但 ClearCache 之后会重来)。
                if (!_missingIds.Contains(logicalKey)) _missingIds.Add(logicalKey);
                if (Verbose)
                    GD.Print($"[Model] 缺模型: {logicalKey} (已扫 {dirs.Length} 个目录, 退回灰盒)");
                return null;
            }

            if (Verbose) GD.Print($"[Model] 加载 {logicalKey} ← {found}");
            return Instance(found);
        }

        /// <summary>在候选目录里找出第一个存在的文件路径。</summary>
        private static string? Resolve(string category, string id, string[] dirs)
        {
            // 命名约定: {category}_{id}.glb, 再试 .gltf / .fbx
            string[] extensions = { ".glb", ".gltf", ".fbx" };
            string stem = $"{category}_{id}";

            foreach (string dir in dirs)
            {
                foreach (string ext in extensions)
                {
                    string candidate = dir + stem + ext;
                    if (ResourceLoader.Exists(candidate)) return candidate;
                }
                // 也试一下不带类别前缀的写法 (有些导出工具会这么命名)
                foreach (string ext in extensions)
                {
                    string candidate = dir + id + ext;
                    if (ResourceLoader.Exists(candidate)) return candidate;
                }
            }

            return null;
        }

        private static Node3D? Instance(string resPath)
        {
            if (!SceneCache.TryGetValue(resPath, out PackedScene? scene))
            {
                var res = ResourceLoader.Load(resPath);
                if (res is not PackedScene ps)
                {
                    if (Verbose) GD.PrintErr($"[Model] {resPath} 不是 PackedScene, 忽略");
                    return null;
                }
                scene = ps;
                SceneCache[resPath] = scene;
            }

            var node = scene.Instantiate();
            return node as Node3D;
        }

        /// <summary>
        /// 列出某类别下**实际存在**的模型 id (供自检与调试)。
        /// 没有 models 目录时返回空表 —— 不报错。
        /// </summary>
        public static List<string> ListAvailable(string category)
        {
            var result = new List<string>();
            string[] dirs = category switch
            {
                "character" => CharacterDirs,
                "prop" => PropDirs,
                "weapon" => WeaponDirs,
                _ => CharacterDirs,
            };

            foreach (string dir in dirs)
            {
                if (!ResourceLoader.Exists(dir) && !Directory.Exists(
                        ProjectSettings.GlobalizePath(dir)))
                    continue;

                string abs = ProjectSettings.GlobalizePath(dir);
                if (!Directory.Exists(abs)) continue;

                foreach (string f in Directory.GetFiles(abs, "*.*"))
                {
                    string name = Path.GetFileNameWithoutExtension(f);
                    if (name.StartsWith(category + "_"))
                        name = name.Substring(category.Length + 1);
                    if (!result.Contains(name)) result.Add(name);
                }
            }

            return result;
        }

        /// <summary>清缓存 (切图/重开对局时调, 避免持有已释放资源)。</summary>
        public static void ClearCache()
        {
            SceneCache.Clear();
            ResolvedCache.Clear();
            MissingCount = 0;
            _missingIds.Clear();
        }
    }
}