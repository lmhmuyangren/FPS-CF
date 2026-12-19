extends Node
# =============================================================================
#  临时冒烟测试脚本 (仅用于无头验证, 验证完由主智能体删除)
#
#  作用: headless 下没人点"开始对局", 而对局装配 (MatchRunner / PlayerController /
#  BotBrain) 只有在切到 match.tscn 之后才会跑。这个脚本自己把主菜单实例化出来,
#  等它就绪后直接切到 match.tscn, 从而在无头环境里验证整条装配链路。
#
#  为什么直接切场景而不是点按钮: 按钮路径要经过 MainMenu.StartMatch, 那里若有
#  提前 return 就会被吞掉, 排查时看不出是"没点到"还是"点到了但没切"。
#  直接切场景能把"场景能否加载 + 装配能否跑完"单独验证出来。
# =============================================================================

const MENU_SCENE := "res://scenes/main_menu.tscn"
const MATCH_SCENE := "res://scenes/match.tscn"

var _failures := 0

func _ready() -> void:
	# 必须延迟一帧: _ready 处于"父节点正在建子节点"的阶段, 此时 add_child 会被
	# Godot 拒绝 ("Parent node is busy setting up children")。
	await get_tree().process_frame

	print("[Smoke] 实例化主菜单")
	var menuRes: Resource = load(MENU_SCENE)
	if menuRes == null:
		push_error("[Smoke] 加载主菜单场景失败")
		get_tree().quit(1)
		return

	var menu: Node = menuRes.instantiate()
	get_tree().root.add_child(menu)
	get_tree().current_scene = menu
	print("[Smoke] 主菜单已挂载: ", menu.name)

	# 让主菜单的 _Ready 跑完 (读配置、填 OptionButton、预载地图)
	for i in 3:
		await get_tree().process_frame

	print("[Smoke] 直接切到 match.tscn")
	var err := get_tree().change_scene_to_file(MATCH_SCENE)
	print("[Smoke] change_scene_to_file 返回 err=", err)

	# 等场景切换 + 对局装配
	await get_tree().create_timer(3.0).timeout

	var cur := get_tree().current_scene
	print("[Smoke] 当前场景: ", cur.name if cur != null else "<null>")

	var units := get_tree().get_nodes_in_group("units")
	print("[Smoke] units 组单位数: ", units.size())

	var controllers := 0
	var bots := 0
	var weapons := 0
	for u in units:
		for c in u.get_children():
			# 用类名 + 脚本路径判定, 不用 has_method:
			# BotBrain.Configure / PlayerController.ApplyHitFlinch 都不是 Godot 导出方法,
			# has_method 探不到 (会误报 0)。
			var cn := c.get_class()
			var sp := ""
			if c.get_script() != null:
				sp = c.get_script().resource_path
			if sp.find("PlayerController") >= 0:
				controllers += 1
			elif sp.find("BotBrain") >= 0:
				bots += 1
			elif sp.find("WeaponInstance") >= 0:
				weapons += 1
			else:
				print("[Smoke]   未识别的子节点: ", cn, " ", sp)
	print("[Smoke] 本地控制器: ", controllers, "  机器人: ", bots, "  武器: ", weapons)

	# ---- 导航图连通性 (§CW) ----
	# 自动栅格补点 + 物理射线复核之后, 导航图必须全图连通 (分量数 = 1)。
	# 断连时 FindPath 的 A* 失败 → 返回空路径 → 机器人退化成直线朝目标撞墙。
	var nav_brains: Array = []
	for u in units:
		for c in u.get_children():
			if c.get_script() != null and c.get_script().resource_path.find("BotBrain") >= 0:
				nav_brains.append(c)
	if nav_brains.is_empty():
		_failures += 1
		push_error("[NavCheck] 一个 BotBrain 都没找到")
	else:
		await _check_nav_graph(nav_brains)

	# ---- HUD 接线检查: 确认每帧喂数据真的生效了 ----
	#
	# 不要按节点名找。装配层 (MatchRunner.EnsureRoots) 发现 match.tscn 里的
	# HudRoot 是个**裸 Control** (没挂 HudRoot.cs), 于是新建一个 UI.HudRoot、
	# 把子节点迁过去、再 QueueFree 掉旧的裸 Control。
	# 也就是说"当前树里叫 HudRoot 的那个节点"是个正在等待释放的占位符,
	# 按名字 find_child 会拿到它而不是真正在工作的 HUD —— 检查就失去意义了
	# (而且它随时可能消失, 下一次就变成"找不到 HudRoot"的假报警)。
	#
	# 正确做法: 从 Match 节点拿 MatchRunner.HudRoot 属性, 那是装配层自己的权威引用。
	var hud: Node = null
	var matchNode: Node = get_tree().root.find_child("Match", true, false)
	if matchNode != null:
		hud = matchNode.get("HudRoot")
		print("[Smoke] MatchRunner.HudRoot 属性 => ", hud)

	if hud == null:
		_failures += 1
		push_error("[Smoke] 拿不到 MatchRunner.HudRoot")
	else:
		print("[Smoke] HudRoot 子节点数=", hud.get_child_count(),
			"  脚本=", hud.get_script())
		# 雷达/大地图应当已经挂进来
		var radar: Node = hud.get_node_or_null("RadarHost/RadarView")
		var tmap: Node = hud.get_node_or_null("TacticalMapHost/TacticalMapView")
		print("[Smoke] 雷达已挂载=", radar != null, "  大地图已挂载=", tmap != null)
		if radar == null:
			_failures += 1
			push_error("[Smoke] 雷达没挂进 HudRoot")
		if tmap == null:
			_failures += 1
			push_error("[Smoke] 大地图没挂进 HudRoot")

	# HUD 数值断言改由 C# 侧 MatchRunner 自己做 (见 VerifyHudFeed) ——
	# GDScript 在 change_scene_to_file 之后 await 会挂住, 走不到这里。

	# ------------------------------------------------------------------
	#  装配自检的结论要**真的判** (§BP)
	#
	#  C# 侧 VerifyAssembly 早就逐项数了"该到位的东西"并打日志,
	#  而注释里写着"无头冒烟测试可以直接读这段输出做断言" ——
	#  **那句承诺做不到**: GDScript 读不到 C# 局部变量, 也读不到日志。
	#  于是自检"打印了结论但没人判它对不对"。
	#
	#  现在结论存成了公开属性 SelfCheckProblems / SelfCheckRan。
	#
	#  注意区分三种状态:
	#    没跑过  -> 未验证 (不能当通过)
	#    跑过且空 -> 通过
	#    跑过且有缺项 -> 失败
	# ------------------------------------------------------------------
	var runner: Node = get_tree().root.find_child("Match", true, false)
	if runner == null:
		_failures += 1
		push_error("[Smoke] 找不到 Match 节点 —— 装配自检无法验证")
	else:
		var ran: bool = bool(runner.get("SelfCheckRan"))

		# 【必须读 Count (int), 不能读 SelfCheckProblems (IReadOnlyList) (§BY)】
		#
		# GodotSharp **不导出任何 Packed*Array 类型**, GDScript 的 obj.get()
		# 也读不到 C# 的集合/接口 (IReadOnlyList<T>) —— 拿到的是 null。
		# (这条已经踩了第四次: §8.7 / §8.31 / §BP。)
		#
		# 后果非常隐蔽且非常严重:
		#   raw 恒为 null  ->  n 恒为 -1  ->  `elif n > 0` **永远不成立**
		#   ->  每次都走 else 打 "✓ 装配自检全部到位"
		# 也就是说这条断言**从接上那天起就没生效过**, 属于"永远不可能失败的自检"
		# (PROJECT_MEMORY §8.33) —— 比没有检查更糟, 它让人以为检查过了。
		#
		# 实测证据 (2026-12-18): 把 player.max_health 的接线临时摘掉后,
		# C# 自检如实报了 "1 项未到位: 单位生命上限未取配置 (配置 150 / 单位 100)",
		# 而本脚本仍然打 "✓ 装配自检全部到位" 并 **exit 0**。
		#
		# C# 侧早就为此单独暴露了 SelfCheckProblemCount (int) —— 标量, GDScript 读得到。
		# 只是这里一直读错了属性。
		var n: int = -1
		var cntVar: Variant = runner.get("SelfCheckProblemCount")
		if cntVar is int:
			n = cntVar as int
		elif cntVar != null:
			# 兜底: 万一类型不是 int, 至少别把"读不到"当成 0
			n = -1
			push_error("[Smoke] SelfCheckProblemCount 读不到 (类型 ",
				typeof(cntVar), ") —— 未验证不等于通过")

		if not ran:
			_failures += 1
			push_error("[Smoke] 装配自检**还没跑** —— 未验证不等于通过")
		elif n < 0:
			# 读不到计数 = 未验证。绝不能当通过 (原来这里会当通过)。
			_failures += 1
			push_error("[Smoke] 自检问题数读不到 —— 未验证不等于通过")
		elif n > 0:
			_failures += 1
			push_error("[Smoke] 装配自检有 %d 项未到位 (详情见 C# 侧日志)" % n)
		else:
			print("[Smoke] ✓ 装配自检全部到位 (问题数 0)")

	# 汇总: 有断言失败就 nonzero 退出, 别把失败吞成"跑完了"
	if _failures > 0:
		push_error("[Smoke] 冒烟失败 %d 项" % _failures)
	else:
		print("[Smoke] 冒烟全部通过")

	get_tree().quit(1 if _failures > 0 else 0)
# 导航图健康度断言 (§CW): 等物理复核完成, 然后逐机器人检查 "全图连通"。
func _check_nav_graph(brains: Array) -> void:
	var verified: Node = null
	for i in 240:
		for b in brains:
			if bool(b.get("NavVerified")):
				verified = b
				break
		if verified != null:
			break
		await get_tree().physics_frame
	if verified == null:
		_failures += 1
		push_error("[NavCheck] 导航图一直没通过物理复核 (NavVerified=false, 机器人数 %d)" % brains.size())
		return
	var bad := 0
	var total := 0
	var main_sz := 0
	var comps := 0
	for b in brains:
		if not bool(b.get("NavVerified")):
			bad += 1
			continue
		total = int(b.get("NavNodeCount"))
		main_sz = int(b.get("NavMainComponentSize"))
		comps = int(b.get("NavComponentCount"))
		if comps != 1 or main_sz != total:
			bad += 1
	print("[NavCheck] 节点=", total, " 主分量=", main_sz, " 分量数=", comps, " 异常机器人=", bad)
	# 端到端可达性探针: 货场 红方出生 (32,5) → 蓝方出生 (32,59)
	var pts: int = int(verified.call("NavProbePathPoints", Vector3(32, 0.1, -5), Vector3(32, 0.1, -59)))
	print("[NavCheck] 红出生→蓝出生 路径点数=", pts)
	if pts < 2:
		_failures += 1
		push_error("[NavCheck] 货场 红出生→蓝出生 无路径 (FindPath 返回空)")
	if total < 100:
		_failures += 1
		push_error("[NavCheck] 导航节点太少 (%d) —— 自动栅格补点没生效?" % total)
	if bad > 0:
		_failures += 1
		push_error("[NavCheck] 导航图不连通或有机器人未复核 (异常 %d 个; 详见 [Nav][健康度] 日志)" % bad)
	else:
		print("[NavCheck] ✓ 导航图全图连通, 全部机器人的图都已物理复核")
