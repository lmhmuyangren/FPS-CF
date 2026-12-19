extends Node
# 临时: 强制用第二张图跑一遍完整装配, 验证 saltworks_arcade 没有专属问题。
# 走真实按钮路径 (MainMenu.StartMatch), 不是直接切场景 —— 这样能连带验证
# "下拉框选中项 → MatchRequest" 这一段接线。

const MENU_SCENE := "res://scenes/main_menu.tscn"

var _failures := 0

func _ready() -> void:
	await get_tree().process_frame

	var menuRes: Resource = load(MENU_SCENE)
	if menuRes == null:
		push_error("[Map2] 加载主菜单失败")
		get_tree().quit(1)
		return

	var menu: Node = menuRes.instantiate()
	get_tree().root.add_child(menu)
	get_tree().current_scene = menu
	await get_tree().process_frame
	await get_tree().process_frame

	var opt: OptionButton = menu.get_node_or_null("Layout/Panel/Margin/VBox/MapRow/MapOpt")
	if opt == null:
		push_error("[Map2] 找不到地图下拉框 MapOpt")
		get_tree().quit(1)
		return
	print("[Map2] 下拉框项数=", opt.get_item_count())
	for i in opt.get_item_count():
		print("   [", i, "] ", opt.get_item_text(i))

	if opt.get_item_count() < 2:
		_failures += 1
		push_error("[Map2] 地图不足 2 张")
	else:
		opt.select(1)
		print("[Map2] 已选第 2 张: ", opt.get_item_text(1))

	await get_tree().process_frame

	# StartBtn 在 Layout/BtnRow (§CY: 删掉了盖住选项区的隐形 Layout/Panel/StartBtn)
	var startBtn: Button = menu.get_node_or_null("Layout/BtnRow/StartBtn")
	if startBtn == null:
		push_error("[Map2] 找不到 Layout/BtnRow/StartBtn")
		get_tree().quit(1)
		return
	startBtn.pressed.emit()

	for i in 10:
		await get_tree().process_frame

	var cur: Node = get_tree().current_scene
	print("[Map2] 当前场景: ", cur.name if cur != null else "<null>")
	if cur == null or cur.name != "Match":
		_failures += 1
		push_error("[Map2] 没切到 Match 场景")

	var units := get_tree().get_nodes_in_group("units")
	print("[Map2] units=", units.size())
	if units.size() < 10:
		_failures += 1
		push_error("[Map2] 单位太少")

	# ---- 出生高度 (§CW): 盐厂东回廊是 3.2 m 实心台体 (box), 蓝方出生区在台面上 ----
	# 初始出生 (PickSafeSpawnFor) 与复活 (MatchMode.FloorHeightAt) 共用 MapData.GroundHeightAt;
	# 原来初始出生写死 y=0.1 (落在台体里)、FloorHeightAt 只看 floors (台面高度 0)。
	for i in 20:
		await get_tree().physics_frame
	var blue_n := 0
	var blue_ok := 0
	var red_n := 0
	var red_ok := 0
	for u in units:
		var pos: Vector3 = u.global_position
		if pos.x >= 44.0:
			blue_n += 1
			if pos.y > 3.0 and pos.y < 3.6:
				blue_ok += 1
		elif pos.x <= 8.0:
			red_n += 1
			if pos.y > 0.0 and pos.y < 0.5:
				red_ok += 1
	print("[Map2] 蓝方(东回廊台面 3.2) 出生高度正确 ", blue_ok, "/", blue_n,
		"  红方(下层 0) 出生高度正确 ", red_ok, "/", red_n)
	if blue_n == 0 or blue_ok != blue_n:
		_failures += 1
		push_error("[Map2] 蓝方出生高度不对 (应在 3.0~3.6, 共 %d 个, 正确 %d)" % [blue_n, blue_ok])
	if red_n == 0 or red_ok != red_n:
		_failures += 1
		push_error("[Map2] 红方出生高度不对 (应在 0.0~0.5, 共 %d 个, 正确 %d)" % [red_n, red_ok])

	# ---- 导航图连通性 (§CW) —— 盐厂回廊: 塔楼坡道/回廊护栏/台体修好后应全图连通 ----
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

	if _failures > 0:
		push_error("[Map2] 失败 %d 项" % _failures)
	else:
		print("[Map2] 第二张图装配通过")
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
	# 端到端可达性探针: 盐厂 红方出生 (4.5,24.5 下层) → 蓝方出生 (47.5,26.5 东回廊台面 3.2),
	# 必须经中央塔楼螺旋坡道 r_tower_1/3/4 登台 + 北回廊 → 东回廊才能到
	var pts: int = int(verified.call("NavProbePathPoints", Vector3(4.5, 0.1, -24.5), Vector3(47.5, 3.3, -26.5)))
	print("[NavCheck] 红出生→蓝出生 路径点数=", pts)
	if pts < 2:
		_failures += 1
		push_error("[NavCheck] 盐厂 红出生→蓝出生(经塔楼登台) 无路径 (FindPath 返回空)")
	if total < 100:
		_failures += 1
		push_error("[NavCheck] 导航节点太少 (%d) —— 自动栅格补点没生效?" % total)
	if bad > 0:
		_failures += 1
		push_error("[NavCheck] 导航图不连通或有机器人未复核 (异常 %d 个; 详见 [Nav][健康度] 日志)" % bad)
	else:
		print("[NavCheck] ✓ 导航图全图连通, 全部机器人的图都已物理复核")
