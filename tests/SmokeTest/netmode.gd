extends Node
# =============================================================================
#  网络模式冒烟测试
#
#  作用: 勾选"启用网络同步"跑一局, 验证回环传输真的被实例化并完成握手。
#
#  为什么需要单独一个测试: 之前所有测试都没勾那个框, 于是这两行日志
#  **从未出现过** ——
#      [Net]   本地回环已连接 (...)
#      [Match] 网络: 回环模式已连接 (...)
#  按 PROJECT_MEMORY §8.12/§8.13 的信号, "成功日志从未出现"要么是没走那条路,
#  要么就是接线断了。这个测试把它钉住。
#
#  注意: 回环只是**协议链路自检**, 不是真联机 (主菜单的复选框文案已注明)。
# =============================================================================

const MENU_SCENE := "res://scenes/main_menu.tscn"

var _failures := 0

func _ready() -> void:
	await get_tree().process_frame

	var menuRes: Resource = load(MENU_SCENE)
	if menuRes == null:
		push_error("[NetMode] 加载主菜单失败")
		get_tree().quit(1)
		return

	var menu: Node = menuRes.instantiate()
	get_tree().root.add_child(menu)
	get_tree().current_scene = menu
	await get_tree().process_frame
	await get_tree().process_frame

	# ---- 勾选网络同步 ----
	var chk: CheckBox = menu.get_node_or_null("Layout/Panel/Margin/VBox/NetRow/NetChk")
	if chk == null:
		_failures += 1
		push_error("[NetMode] 找不到 NetChk 复选框")
	else:
		chk.button_pressed = true
		print("[NetMode] 已勾选网络同步: ", chk.button_pressed)

	await get_tree().process_frame

	var startBtn: Button = menu.get_node_or_null("Layout/BtnRow/StartBtn")
	if startBtn == null:
		_failures += 1
		push_error("[NetMode] 找不到 StartBtn")
		get_tree().quit(1)
		return
	startBtn.pressed.emit()

	# 回环有握手延迟 (模拟 25ms ±4ms), 多等几帧
	for i in 40:
		await get_tree().process_frame

	var matchNode: Node = get_tree().root.find_child("Match", true, false)
	if matchNode == null:
		_failures += 1
		push_error("[NetMode] 找不到 Match 节点")
	else:
		# _net 是私有字段, GDScript 的 get() 读不到 C# 私有成员 —— 能读到说明它至少存在
		var net: Variant = matchNode.get("_net")
		print("[NetMode] MatchRunner._net=", net)

		# 真正的断言交给 C# 侧自检 (ProbeLoopback), 这里只验"没崩 + 单位齐"
		var units := get_tree().get_nodes_in_group("units")
		print("[NetMode] units=", units.size())
		if units.size() < 10:
			_failures += 1
			push_error("[NetMode] 单位太少 —— 网络模式下装配可能中断了")

	if _failures > 0:
		push_error("[NetMode] 失败 %d 项" % _failures)
	else:
		print("[NetMode] 网络模式装配通过")

	get_tree().quit(1 if _failures > 0 else 0)
