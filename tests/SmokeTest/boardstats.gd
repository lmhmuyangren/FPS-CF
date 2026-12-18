extends Node
# §CD 验收: 计分板的击杀/死亡列**到底有没有数据**。
#
# 修之前: Scoreboard 画出了击杀/死亡两列, 但 NoteKill 零调用方、类里没有任何订阅
# —— 两列永远是 0。而文档注释还写着"击杀/死亡从哪里来: EventBus.Kill"。
#
# 【判据必须是量出来的】
# 读 TotalKillsRecorded (标量, GDScript 读得到)。
# 修前恒 0; 修后只要场上发生过击杀, 它必须 > 0。
#
# 【为什么要盯"接线通不通"而不是"画面对不对"】
# 无头环境不渲染, 看不到列。但"列里是 0"和"没接线"在画面上长得一样,
# 只有读累计量才能分开这两种情况。

const MENU_SCENE := "res://scenes/main_menu.tscn"

var _failures := 0

func _ready() -> void:
	await get_tree().process_frame
	var menuRes: Resource = load(MENU_SCENE)
	if menuRes == null:
		get_tree().quit(1); return
	var menu: Node = menuRes.instantiate()
	get_tree().root.add_child(menu)
	get_tree().current_scene = menu
	await get_tree().process_frame
	await get_tree().process_frame
	menu.get_node_or_null("Layout/Panel/StartBtn").pressed.emit()

	for i in 60:
		await get_tree().physics_frame

	var board: Node = get_tree().root.find_child("Scoreboard", true, false)
	if board == null:
		push_error("[BoardStats] 找不到 Scoreboard"); get_tree().quit(1); return

	# 订阅确认: 类里应该已经接上总线
	print("[BoardStats] 初始累计: 击杀 ", SafeI(board, "TotalKillsRecorded"),
	      " 死亡 ", SafeI(board, "TotalDeathsRecorded"))

	# 等场上真的发生击杀 (机器人互杀, 与本地玩家无关)
	var t0 := Time.get_ticks_msec()
	var kills := 0
	while Time.get_ticks_msec() - t0 < 45000:
		await get_tree().physics_frame
		kills = SafeI(board, "TotalKillsRecorded")
		if kills > 0:
			break

	var deaths := SafeI(board, "TotalDeathsRecorded")
	print("[BoardStats] 最终累计: 击杀 ", kills, " 死亡 ", deaths)

	if kills <= 0:
		push_error("[BoardStats] 45 秒内累计击杀仍为 0 —— 击杀/死亡列还是空的 (§CD 未修好)")
		_failures += 1

	# 一致性: 每次击杀必然伴随一次死亡, 两者应当相等。
	# 不相等说明有一侧漏加 (例如只加了凶手没加受害者)。
	elif deaths != kills:
		push_error("[BoardStats] 击杀 ", kills, " 与死亡 ", deaths,
		           " 不相等 —— 有一侧漏加")
		_failures += 1

	else:
		print("[BoardStats] ✓ 接线通, 且击杀/死亡成对 (各 ", kills, " 次)")

	if _failures == 0:
		get_tree().quit(0)
	else:
		get_tree().quit(1)

func SafeI(n: Node, prop: String) -> int:
	if n == null or not is_instance_valid(n) or not n.is_inside_tree():
		return -1
	var v: Variant = n.get(prop)
	return int(v) if v != null else -1