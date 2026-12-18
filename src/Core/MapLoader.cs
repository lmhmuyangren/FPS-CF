using Godot;
using System;
using System.Collections.Generic;
using System.IO;

namespace IronFlow.Core
{
    /// <summary>
    /// maps/*.yaml -> <see cref="MapData"/>。
    /// 同时预计算雷达用的实心栅格 (供小地图裁剪敌人图标 / AI 视线判定粗筛)。
    /// </summary>
    public static class MapLoader
    {
        public static MapData LoadFromFile(string path)
        {
            if (!File.Exists(path))
                throw new FileNotFoundException("地图文件不存在: " + path);

            string text = File.ReadAllText(path);
            Variant v = Json.ParseString(YamlToJson(text));
            if (v.VariantType != Variant.Type.Dictionary)
                throw new Exception("地图 YAML 解析失败: " + path);

            var d = (Godot.Collections.Dictionary)v;
            var map = new MapData();
            map.Id = Str(d, "id", Path.GetFileNameWithoutExtension(path));
            map.DisplayName = Str(d, "display_name", map.Id);
            map.DisplayNameEn = Str(d, "display_name_en", "");
            map.Description = Str(d, "description", "");

            map.SupportedModes = StrArray(d, "supported_modes");
            map.RecommendedPlayers = IntArray(d, "recommended_players");

            var b = Dict(d, "bounds");
            map.Bounds = new Rect2((float)Num(b, "x0"), (float)Num(b, "y0"),
                (float)(Num(b, "x1") - Num(b, "x0")), (float)(Num(b, "y1") - Num(b, "y0")));

            var g = Dict(d, "grid");
            map.GridCell = (float)Num(g, "cell", 4.0);

            foreach (var item in Array(d, "floors"))
            {
                if (item.VariantType != Variant.Type.Dictionary) continue;
                var fd = (Godot.Collections.Dictionary)item;
                map.Floors.Add(new MapFloor
                {
                    Id = Str(fd, "id", ""),
                    Material = Str(fd, "mat", "concrete_floor"),
                    Rect = ReadRect(fd, "rect"),
                    Top = (float)Num(fd, "top", 0.0),
                });
            }

            foreach (var item in Array(d, "walls"))
            {
                if (item.VariantType != Variant.Type.Dictionary) continue;
                var wd = (Godot.Collections.Dictionary)item;
                var box = new MapBox
                {
                    Id = Str(wd, "id", ""),
                    Material = Str(wd, "mat", "wall_solid"),
                    Rect = ReadRect(wd, "rect"),
                    Bottom = (float)Num(wd, "bottom", 0.0),
                    Top = (float)Num(wd, "top", 3.0),
                };
                string slope = Str(wd, "slope", "");
                if (slope.Length > 0 && slope != "none")
                {
                    box.IsSlope = true;
                    box.SlopeAxis = slope switch
                    {
                        "east" => SlopeAxis.East,
                        "west" => SlopeAxis.West,
                        "north" => SlopeAxis.North,
                        "south" => SlopeAxis.South,
                        _ => SlopeAxis.None,
                    };
                    box.SlopeLow = box.Bottom;
                    box.SlopeHigh = box.Top;
                    box.Top = Math.Max(box.Bottom, box.SlopeHigh);
                }
                map.Boxes.Add(box);
            }

            foreach (var item in Array(d, "poi"))
            {
                if (item.VariantType != Variant.Type.Dictionary) continue;
                var pd = (Godot.Collections.Dictionary)item;
                Vector2 pos = ReadVec2(pd, "pos");
                map.Poi.Add(new MapPoi
                {
                    Id = Str(pd, "id", ""),
                    Kind = Str(pd, "kind", ""),
                    Label = Str(pd, "label", ""),
                    Pos = pos,
                    Rect = HasKey(pd, "rect") ? ReadRect(pd, "rect") : new Rect2(pos - new Vector2(2, 2), new Vector2(4, 4)),
                });
            }

            var spawns = Dict(d, "spawns");
            ReadSpawnGroup(Dict(spawns, "red"), map.SpawnPointsRed, out map.SafeRectRed);
            ReadSpawnGroup(Dict(spawns, "blue"), map.SpawnPointsBlue, out map.SafeRectBlue);

            foreach (var item in Array(d, "nav"))
            {
                if (item.VariantType != Variant.Type.Dictionary) continue;
                var nd = (Godot.Collections.Dictionary)item;
                var node = new NavNode { Id = Str(nd, "id", ""), Pos = ReadVec2(nd, "pos") };
                foreach (var t in Array(nd, "tag"))
                    node.Tags.Add(t.AsString());
                map.NavNodes.Add(node);
            }

            foreach (var item in Array(d, "preset_routes"))
            {
                if (item.VariantType != Variant.Type.Dictionary) continue;
                var rd = (Godot.Collections.Dictionary)item;
                var route = new PresetRoute { Id = Str(rd, "id", ""), Label = Str(rd, "label", "") };
                foreach (var p in Array(rd, "points"))
                {
                    if (p.VariantType != Variant.Type.Array) continue;
                    var arr = (Godot.Collections.Array)p;
                    if (arr.Count >= 2)
                        route.Points.Add(new Vector2((float)arr[0].AsDouble(), (float)arr[1].AsDouble()));
                }
                map.PresetRoutes.Add(route);
            }

            // 应用材质表中的破坏性/阻挡属性
            BuildSolidGrid(map);
            return map;
        }

        // ------------------------------------------------------------------

        private static void ReadSpawnGroup(Godot.Collections.Dictionary g,
            List<Vector2> outPoints, out Rect2 safe)
        {
            safe = default;
            if (g == null) return;
            foreach (var p in Array(g, "points"))
            {
                if (p.VariantType != Variant.Type.Array) continue;
                var arr = (Godot.Collections.Array)p;
                if (arr.Count >= 2)
                    outPoints.Add(new Vector2((float)arr[0].AsDouble(), (float)arr[1].AsDouble()));
            }
            if (HasKey(g, "safe_rect")) safe = ReadRect(g, "safe_rect");
        }

        /// <summary>
        /// 用实心墙 (blocks_bullet 且高度足以阻挡视线) 烘一张粗栅格。
        ///
        /// <para><b>public 是因为它必须在材质覆盖之后再跑一次 (§CN)</b>:
        /// 这里 (LoadFromFile 末尾) 调用时, 各 box 的 <c>BlocksSight</c> 还是默认的 true ——
        /// 材质表里的 <c>blocks_sight: false</c> 要到 <see cref="IronFlow.World.MapBuilder"/>
        /// 的 ApplyMaterialOverrides 才被写上去。所以那份覆盖之后还要再 rebuild 一次,
        /// 否则半高掩体/玻璃会被错误地烘成"遮视线"的实心格 (降级视线 MapLosFallback 用这张栅格)。</para>
        /// </summary>
        public static void BuildSolidGrid(MapData map)
        {
            const float cell = 1.0f;
            int w = (int)Math.Ceiling(map.Bounds.Size.X / cell) + 1;
            int h = (int)Math.Ceiling(map.Bounds.Size.Y / cell) + 1;
            map.SolidCellSize = cell;
            map.SolidCellsX = w;
            map.SolidCellsY = h;
            map.SolidCells = new bool[w * h];

            foreach (var box in map.Boxes)
            {
                if (!box.BlocksSight) continue;
                if (box.Top - box.Bottom < 1.2f) continue;      // 半高掩体不遮挡雷达
                if (box.IsSlope) continue;
                int x0 = ClampI((int)System.Math.Floor(box.Rect.Position.X / cell), 0, w - 1);
                int x1 = ClampI((int)System.Math.Ceiling(box.Rect.End.X / cell), 0, w - 1);
                int y0 = ClampI((int)System.Math.Floor(box.Rect.Position.Y / cell), 0, h - 1);
                int y1 = ClampI((int)System.Math.Ceiling(box.Rect.End.Y / cell), 0, h - 1);
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                        map.SolidCells[y * w + x] = true;
            }
        }

        private static int ClampI(int v, int lo, int hi) => v < lo ? lo : (v > hi ? hi : v);

        // ------------------------------------------------------------------
        //  YAML (子集) -> JSON 转换器
        //  支持: 缩进映射/序列、行内映射 {a: 1, b: [1,2]}、行内序列 [1,2]、
        //        引号字符串、注释、多行标量不需要。
        // ------------------------------------------------------------------

        private static string YamlToJson(string yaml)
        {
            var sb = new System.Text.StringBuilder(yaml.Length * 2);
            var lines = new List<(int indent, string text)>();

            // 保留原始行号: 下面用行号递增来记录每条有效行, 解析失败时能报出
            // "第几行" —— Godot 的 Json.ParseString 只说 "Error at line 0",
            // 不带任何位置信息, 没有这个的话排查 YAML 语法问题几乎无从下手。
            int sourceLine = 0;
            foreach (var raw in yaml.Replace("\r\n", "\n").Replace("\t", "  ").Split('\n'))
            {
                sourceLine++;
                string line = StripComment(raw);
                if (line.Trim().Length == 0) continue;
                int indent = 0;
                while (indent < line.Length && line[indent] == ' ') indent++;

                // text 必须是 **去掉前导缩进** 的内容: 缩进已经单独记在 indent 里了。
                //
                // 这里原先写的是 line.TrimEnd() —— 只去尾部空白, 前导空格留在 text 里。
                // 后果是 ParseBlock 里所有基于文本的判断全部失效:
                //   isSeq   = text.StartsWith("- ")        → 序列行带缩进, 永远 False
                //   IsSeqLine(text) 同上                    → while 循环一次都不进
                //   FindKeyColon("- {dist: 22, mult: 1.0}") → 在 '{' 后面找到冒号,
                //              于是整行被当成 "键: 值", 值又被拆成空片段
                // 最终 - {dist: 22, mult: 1.0} 这类"内联映射的序列项"被解析成 {},
                // 多行拼出 {,,} —— 非法 JSON, 整个 weapons.yaml 加载失败。
                lines.Add((indent, line.Trim()));
            }

            int i = 0;
            ParseBlock(lines, ref i, 0, sb);
            string json = sb.ToString();

            // 自检: 生成的 JSON 必须能被解析。解析不了就**整份写到文件**,
            // 因为 Godot 的报错不带位置, 只能靠肉眼看全文找断裂点。
            Variant probe = Json.ParseString(json);
            if (probe.VariantType == Variant.Type.Nil)
            {
                try
                {
                    string dumpPath = System.IO.Path.Combine(
                        System.IO.Path.Combine(AppContext.BaseDirectory, "..", "..", ".."),
                        "yaml_parse_failed.json");
                    System.IO.File.WriteAllText(dumpPath, json);
                    GD.PrintErr($"[Yaml] 生成的 JSON 无法解析, 全文已写到: {dumpPath} " +
                                $"(共 {json.Length} 字符)");
                }
                catch (System.Exception e)
                {
                    GD.PrintErr($"[Yaml] 生成的 JSON 无法解析, 且转储失败: {e.Message}");
                }
            }

            return json;
        }

        private static string StripComment(string s)
        {
            // 只在引号外的 # 处截断
            bool inS = false, inD = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\'' && !inD) inS = !inS;
                else if (c == '"' && !inS) inD = !inD;
                else if (c == '#' && !inS && !inD) return s.Substring(0, i);
            }
            return s;
        }

        private static void ParseBlock(List<(int indent, string text)> lines, ref int i, int indent,
            System.Text.StringBuilder sb)
        {
            if (i >= lines.Count) return;
            bool isSeq = lines[i].text.StartsWith("- ", StringComparison.Ordinal)
                         || lines[i].text == "-";


            if (isSeq)
            {
                sb.Append('[');
                bool first = true;
                while (i < lines.Count && lines[i].indent >= indent && IsSeqLine(lines[i].text))
                {
                    if (!first) sb.Append(',');
                    first = false;
                    string rest = lines[i].text.Length > 1 ? lines[i].text.Substring(2).Trim() : "";
                    int childIndent = lines[i].indent + 2;
                    i++;
                    if (rest.Length == 0)
                    {
                        ParseBlock(lines, ref i, childIndent, sb);
                    }
                    else if (rest.StartsWith("- ", StringComparison.Ordinal) || rest == "-")
                    {
                        // 行内序列起始, 后续同缩进行也属于该序列 (e.g. spawns.points)
                        sb.Append('[').Append(rest);
                        while (i < lines.Count && lines[i].indent >= childIndent && IsSeqLine(lines[i].text))
                        {
                            sb.Append(',').Append(lines[i].text.Substring(2).Trim());
                            i++;
                        }
                        sb.Append(']');
                    }
                    else
                    {
                        sb.Append(InlineToRest(rest, lines, ref i, childIndent));
                    }
                }
                sb.Append(']');
            }
            else
            {
                sb.Append('{');
                bool first = true;
                while (i < lines.Count && lines[i].indent == indent && !IsSeqLine(lines[i].text))
                {
                    if (!first) sb.Append(',');
                    first = false;

                    string line = lines[i].text;
                    int colon = FindKeyColon(line);
                    if (colon < 0) { i++; continue; }

                    string key = Unquote(line.Substring(0, colon).Trim());
                    string rest = line.Substring(colon + 1).Trim();
                    i++;

                    sb.Append('"').Append(Escape(key)).Append("\":");
                    if (rest.Length > 0)
                    {
                        sb.Append(InlineToRest(rest, lines, ref i, indent + 2));
                    }
                    else if (i < lines.Count && lines[i].indent > indent)
                    {
                        ParseBlock(lines, ref i, lines[i].indent, sb);
                    }
                    else
                    {
                        sb.Append("null");
                    }
                }
                sb.Append('}');
            }
        }

        private static string InlineToRest(string rest, List<(int indent, string text)> lines,
            ref int i, int childIndent)
        {
            // 行内序列可能跨多行:  [1,2] 换行  - [3,4]
            if (rest.StartsWith("[") && !rest.TrimEnd().EndsWith("]"))
            {
                var sb = new System.Text.StringBuilder(rest);
                while (i < lines.Count && lines[i].indent >= childIndent && !IsSeqLine(lines[i].text)
                       && !IsMapLine(lines[i].text))
                {
                    sb.Append(' ').Append(lines[i].text);
                    i++;
                }
                return NormalizeArray(sb.ToString());
            }
            if (rest.StartsWith("{") && !rest.TrimEnd().EndsWith("}"))
            {
                var sb = new System.Text.StringBuilder(rest);
                while (i < lines.Count && lines[i].indent >= childIndent && !IsMapLine(lines[i].text))
                {
                    sb.Append(' ').Append(lines[i].text);
                    i++;
                }
                return InlineToRest(sb.ToString(), lines, ref i, childIndent);
            }
            return InlineToValue(rest);
        }

        private static bool IsSeqLine(string t) => t.StartsWith("- ", StringComparison.Ordinal) || t == "-";
        private static bool IsMapLine(string t) => FindKeyColon(t) >= 0 && !IsSeqLine(t);

        private static int FindKeyColon(string line)
        {
            bool inS = false, inD = false, inBr = false;
            int depth = 0;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '\'' && !inD) inS = !inS;
                else if (c == '"' && !inS) inD = !inD;
                else if ((c == '[' || c == '{') && !inS && !inD) { inBr = true; depth++; }
                else if ((c == ']' || c == '}') && !inS && !inD) { depth--; if (depth <= 0) inBr = false; }
                else if (c == ':' && !inS && !inD && !inBr && depth == 0) return i;
            }
            return -1;
        }

        private static string NormalizeArray(string s)
        {
            // 把 "- [a,b]" / "[a, b]" 这类行内数组变成合法 JSON。
            //
            // 关键: **每一项都要过一遍 InlineToValue**, 不能只做引号归一化。
            // 原先只把单引号换成双引号、压掉多余空格, 于是裸词原样进 JSON:
            //   supported_modes: [team_deathmatch, demolition]
            //   → [team_deathmatch, demolition]   ← 非法, Godot 报
            //     "Expected 'true', 'false', or 'null', got 'team'"
            // 逐项规范化后才会变成 ["team_deathmatch","demolition"]。
            s = s.Replace('\n', ' ').Trim();
            if (!s.StartsWith("[")) return s;

            // 去掉最外层的 [ ]
            string inner = s.Substring(1, s.Length - 2);

            var parts = SplitTopLevel(inner);
            var sb = new System.Text.StringBuilder("[");
            bool first = true;
            foreach (var p in parts)
            {
                string item = p.Trim();
                if (item.Length == 0) continue;      // 尾随逗号 / 空项
                if (!first) sb.Append(',');
                first = false;
                sb.Append(InlineToValue(item));
            }
            sb.Append(']');
            return sb.ToString();
        }

        private static string InlineToValue(string s)
        {
            s = s.Trim();
            if (s.Length == 0) return "null";
            if (s == "null" || s == "~") return "null";
            if (s == "true" || s == "false") return s;

            if (s.StartsWith("[")) return NormalizeArray(s);
            if (s.StartsWith("{")) return ConvertInlineMap(s);
            if (s.StartsWith("'") || s.StartsWith("\"")) return "\"" + Escape(Unquote(s)) + "\"";

            // 无引号字符串 (含中文) -> 加引号
            if (double.TryParse(s, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out _))
                return s;

            return "\"" + Escape(s) + "\"";
        }

        /// <summary>转换 {a: 1, b: [1,2], c: {d: x}} 形式的行内映射。</summary>
        private static string ConvertInlineMap(string s)
        {
            s = s.Trim();
            if (!s.StartsWith("{")) return InlineToValue(s);
            if (!s.EndsWith("}")) s += "}";     // 容错
            string inner = s.Substring(1, s.Length - 2);

            var parts = SplitTopLevel(inner);


            var sb = new System.Text.StringBuilder("{");
            bool first = true;
            foreach (var p in parts)
            {
                if (p.Trim().Length == 0) continue;
                int colon = FindKeyColon(p);
                if (!first) sb.Append(',');
                first = false;
                if (colon < 0)
                {
                    sb.Append('"').Append(Escape(p.Trim())).Append("\":null");
                    continue;
                }
                string key = Unquote(p.Substring(0, colon).Trim());
                string val = p.Substring(colon + 1).Trim();
                sb.Append('"').Append(Escape(key)).Append("\":").Append(InlineToValue(val));
            }
            sb.Append('}');
            return sb.ToString();
        }

        private static List<string> SplitTopLevel(string s)
        {
            var res = new List<string>();
            int depth = 0;
            bool inS = false, inD = false;
            int start = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\'' && !inD) inS = !inS;
                else if (c == '"' && !inS) inD = !inD;
                else if (!inS && !inD)
                {
                    if (c == '[' || c == '{') depth++;
                    else if (c == ']' || c == '}') depth--;
                    else if (c == ',' && depth == 0)
                    {
                        res.Add(s.Substring(start, i - start));
                        start = i + 1;
                    }
                }
            }
            res.Add(s.Substring(start));
            return res;
        }

        private static string Escape(string s)
        {
            var sb = new System.Text.StringBuilder(s.Length + 8);
            foreach (char c in s)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ') { } else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        private static string Unquote(string s)
        {
            s = s.Trim();
            if (s.Length >= 2 && ((s[0] == '"' && s[^1] == '"') || (s[0] == '\'' && s[^1] == '\'')))
                return s.Substring(1, s.Length - 2);
            return s;
        }

        // ------------------------------------------------------------------
        //  Godot Collections 取值辅助
        // ------------------------------------------------------------------

        private static Godot.Collections.Dictionary Dict(Variant v)
            => v.VariantType == Variant.Type.Dictionary ? (Godot.Collections.Dictionary)v : null;

        private static Godot.Collections.Array Array(Variant v)
            => v.VariantType == Variant.Type.Array ? (Godot.Collections.Array)v : null;

        // 两参重载: 取父字典下的子容器。
        // 命名刻意与 ChildDict/ChildArray 保持一致的风格, 但供本类内部使用。
        private static Godot.Collections.Dictionary Dict(Godot.Collections.Dictionary parent, string k)
            => parent != null && parent.ContainsKey(k)
                ? (parent[k].VariantType == Variant.Type.Dictionary ? (Godot.Collections.Dictionary)parent[k] : null)
                : null;

        private static Godot.Collections.Array Array(Godot.Collections.Dictionary parent, string k)
            => parent != null && parent.ContainsKey(k)
                ? (parent[k].VariantType == Variant.Type.Array ? (Godot.Collections.Array)parent[k] : null)
                : null;

        private static bool HasKey(Godot.Collections.Dictionary d, string k)
            => d != null && d.ContainsKey(k);

        private static string Str(Godot.Collections.Dictionary d, string k, string def)
        {
            if (d == null || !d.ContainsKey(k)) return def;
            var v = (Variant)d[k];
            return v.VariantType == Variant.Type.String ? v.AsString() : def;
        }

        private static double Num(Godot.Collections.Dictionary d, string k, double def = 0)
        {
            if (d == null || !d.ContainsKey(k)) return def;
            var v = (Variant)d[k];
            return v.VariantType switch
            {
                Variant.Type.Int => v.AsInt32(),
                Variant.Type.Float => v.AsDouble(),
                _ => def,
            };
        }

        private static string[] StrArray(Godot.Collections.Dictionary d, string k)
        {
            var a = Array(d, k);
            if (a == null) return System.Array.Empty<string>();
            var list = new List<string>(a.Count);
            foreach (var v in a) list.Add(v.AsString());
            return list.ToArray();
        }

        private static int[] IntArray(Godot.Collections.Dictionary d, string k)
        {
            var a = Array(d, k);
            if (a == null) return System.Array.Empty<int>();
            var list = new List<int>(a.Count);
            foreach (var v in a) list.Add((int)v.AsDouble());
            return list.ToArray();
        }

        private static Rect2 ReadRect(Godot.Collections.Dictionary d, string k)
        {
            var a = Array(d, k);
            if (a == null || a.Count < 4) return new Rect2(0, 0, 1, 1);
            float x0 = (float)a[0].AsDouble(), y0 = (float)a[1].AsDouble();
            float x1 = (float)a[2].AsDouble(), y1 = (float)a[3].AsDouble();
            return new Rect2(new Vector2(Math.Min(x0, x1), Math.Min(y0, y1)),
                             new Vector2(Math.Abs(x1 - x0), Math.Abs(y1 - y0)));
        }

        private static Vector2 ReadVec2(Godot.Collections.Dictionary d, string k)
        {
            var a = Array(d, k);
            if (a == null || a.Count < 2) return Vector2.Zero;
            return new Vector2((float)a[0].AsDouble(), (float)a[1].AsDouble());
        }
        // ------------------------------------------------------------------
        //  供其它模块 (WeaponTable 等) 复用的公共入口
        // ------------------------------------------------------------------

        /// <summary>把项目 YAML 子集转成 JSON 字符串, 供 Json.ParseString 使用。</summary>
        internal static string YamlToJsonPublic(string yaml) => YamlToJson(yaml);

        internal static Godot.Collections.Dictionary? DictOf(Variant v) => Dict(v);
        internal static Godot.Collections.Array? ArrayOf(Variant v) => Array(v);

        // 命名刻意与单参重载不同: Godot.Collections.Dictionary 可以从 string 隐式转换,
        // 若两个重载同名, 调用 DictOf(root, "player") 会绑定到错误的那个并报 CS0030。
        /// <summary>取父字典下的某个子字典; 不存在或类型不对时返回 null。</summary>
        internal static Godot.Collections.Dictionary? ChildDict(Godot.Collections.Dictionary parent, string key)
            => parent != null && parent.ContainsKey(key) ? Dict((Variant)parent[key]) : null;

        /// <summary>取父字典下的某个子数组; 不存在或类型不对时返回 null。</summary>
        internal static Godot.Collections.Array? ChildArray(Godot.Collections.Dictionary parent, string key)
            => parent != null && parent.ContainsKey(key) ? Array((Variant)parent[key]) : null;
        internal static string StrOf(Godot.Collections.Dictionary d, string k, string def) => Str(d, k, def);
        internal static double NumOf(Godot.Collections.Dictionary d, string k, double def = 0) => Num(d, k, def);

        /// <summary>
        /// 取父字典下某个键的原始 Variant; 键不存在或父字典为 null 时返回 Nil。
        ///
        /// <para><b>为什么需要这个</b>: <c>Godot.Collections.Dictionary</c> 的索引器在
        /// 键缺失时**抛 KeyNotFoundException**, 不是返回 null。所以
        /// <c>ArrayOf(d["color"])</c> 这种写法在表里少写一个字段时就会抛异常,
        /// 而调用方的 catch 往往把它上报成"整个文件解析失败", 于是绝大部分好数据
        /// 被一份缺字段的表连坐作废 (实测踩过: data/materials.yaml 的 poi_kinds
        /// 里 choke/sniper_nest/mid/route 没有 safe_zone 键, 整张材质表降级成默认灰)。</para>
        ///
        /// <para>正确姿势是 <c>ArrayOf(ValueOf(d, "color"))</c> —— 缺键得到 Nil,
        /// <c>Array()</c> 对 Nil 返回 null, 调用方于是走自己的默认值分支。</para>
        /// </summary>
        internal static Variant ValueOf(Godot.Collections.Dictionary d, string k)
            => d != null && d.ContainsKey(k) ? (Variant)d[k] : default(Variant);

        internal static int IntOf(Godot.Collections.Dictionary d, string k, int def = 0)
        {
            if (d == null || !d.ContainsKey(k)) return def;
            var v = (Variant)d[k];
            return v.VariantType switch
            {
                Variant.Type.Int => v.AsInt32(),
                Variant.Type.Float => (int)v.AsDouble(),
                _ => def,
            };
        }
    }
}
