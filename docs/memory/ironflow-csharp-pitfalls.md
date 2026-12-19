---
name: ironflow-csharp-pitfalls
description: "铁流行动 Godot C# 项目的 10 个反复踩过的编译坑与验收纪律"
metadata:
  node_type: memory
  type: feedback
  originSessionId: 92905410-e821-4ae0-a946-2681964fcb17
  modified: 2026-12-18T14:35:58.986Z
---

在 `C:\Users\lmh12\Desktop\studio\747`（Godot 4.8 C# FPS 原型）踩过的坑，下次直接避开：

1. **`readonly struct` 字段加 `readonly` 是方向搞反了**。需要被赋值的结构就写成普通
   `struct`/`class`，字段不加 `readonly`。误加会产生大量 `CS0191`。
2. **`MathF.Clamp` 不存在** → 用 `Math.Clamp`。
3. **`Godot.Collections.Dictionary` 用 `ContainsKey(k)`**，没有 `Contains(k)`（它是
   `Dictionary<string, Variant>`）。
4. **`in T x = ...;` 是语法错误**；`in` 只能用于方法参数，取引用用 `ref readonly T x = ref H(...)`。
5. **目标框架必须 `net10.0`** —— Godot 4.8 的 `GodotSharp.dll` 引用 `System.Runtime 10.0.0.0`，
   写 `net8.0` 报 `CS1705`。
6. **`ImplicitUsings=disable`** ⇒ 每个 .cs 自己写全 using，跨命名空间要显式加。
7. **不要用脚本猜位置补大括号** —— 越补越乱（错误数曾从 29 涨到 564）。
   结构坏了就整文件重写。
8. **子智能体还在写文件时，主智能体不要对同批文件跑批量正则替换**。先
   `find src -newermt "-3 minutes"` 确认它写完了没有；只改自己名下的文件。
9. **判断真实编译状态前先 `rm -rf .build obj`**，否则陈旧缓存会让错误数忽高忽低。
10. 嵌套类型名不要和同类型的方法同名（`CS0102`/`CS0111`）。

## .NET 10 运行时：已彻底修好（2026-12-18 22:20）

**现在不需要再设 `DOTNET_ROOT` 了。** 经用户同意，把 `tools\dotnet10` 用管理员权限
合并复制到 `C:\Program Files\dotnet`（robocopy /E，保留原有 8.0.31，
也没删 `tools\dotnet10`）。实测不设该变量时 SDK 10.0.405 可用、
8.0.31 与 10.0.16 运行时共存、Godot 启动 exit 0 且无弹窗。

历史坑（记录成因，避免再犯）：
- Godot 弹 "Failed to load .NET runtime" 时，去的是 `C:\Program Files\dotnet`，
  那里原来只有 .NET 8.0.31 —— 于是报找不到 10.0。
- **环境变量只对"之后新启动的进程"生效**。已经开着的 Windows Terminal /
  Claude Code 会话拿的是旧环境块，里面没有 `DOTNET_ROOT`，
  从它们起跑的后台测试循环就会弹窗 —— 即使加了 `--headless`，
  Windows 原生对话框照样出现在桌面上。
- 现已在 `package.json` 的每个 `test:*` 里前置显式
  `DOTNET_ROOT="C:/Users/lmh12/Desktop/studio/747/tools/dotnet10"`。
  系统目录已含 .NET 10，所以这些前缀现在是**冗余但无害**的保险
  （显式优于隐式；换机器/重装时仍然管用）。

**How to apply:** 跑 build/测试时照旧 `export DOTNET_ROOT=...` 即可，
但**不要再为了"编辑器打不开"去改系统设置** —— 那条路已经走完并修好了。

## 新坑：MSBuild 写不了 %TEMP%（2026-12-18）

`dotnet build` 报 `MSBUILD : error MSB1025 内部错误` +
`System.UnauthorizedAccessException: Access to the path
'...AppData\Local\Temp\MSBuildTempXXXX.ame' is denied`，退出码 127。

**危险之处**：此时 `.godot/mono/temp/bin/Debug/IronFlow.dll` 是**旧的**，
而 Godot 照样会跑它（§BI）。于是"代码改了、build 报了错、测试却按旧逻辑跑"。
判据：跑测试前先比对 DLL 的 mtime 与当前时间，差几分钟以上就是旧 DLL。

绕法：给 MSBuild 换一个可写的临时目录（`TMP`/`TEMP` 指到项目内），
不要去改系统权限。

**Why:** 这些错误占了绝大多数编译失败，且第 7、8 条曾让问题严重恶化，浪费大量时间。

**How to apply:** 派任务时把 1–6、10 写进子智能体指令；收到报告后 `wc -l` 查行数
（单文件 <2000 行）、`grep` 查 using，然后**真跑一次 build** 并如实报告结果。
完整表格见项目内 `docs/BUILD_CONTRACT.md` §8。

相关: [[ironflow-agent-orchestration]]