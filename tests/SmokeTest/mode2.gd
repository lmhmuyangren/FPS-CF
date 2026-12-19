extends Node
# 临时: 验证第二个模式 (爆破/拆弹) 能装配 —— 之前所有测试都只跑团队竞技。
# 同时验证"选第二张图"这条接线 (上一轮刚修的 bug)。

const MENU_SCENE := "res://scenes/main_menu.tscn"
var _failures := 0

func _ready() -> void:
	await get_tree().process_frame
	var menuRes: Resource = load(MENU_SCENE)
	if menuRes == null:
		get_tree().quit(1)
		return
	var menu: Node = menuRes.instantiate()
	get_tree().root.add_child(menu)
	get_tree().current_scene = menu
	await get_tree().process_frame
	await get_tree().process_frame

	var modeOpt: OptionButton = menu.get_node_or_null("Layout/Panel/Margin/VBox/ModeRow/ModeOpt")
	if modeOpt == null:
		push_error("[Mode2] 找不到 ModeOpt")
		get_tree().quit(1)
		return
	print("[Mode2] 模式项数=", modeOpt.get_item_count())
	for i in modeOpt.get_item_count():
		print("   [", i, "] ", modeOpt.get_item_text(i))
	if modeOpt.get_item_count() < 2:
		_failures += 1
		push_error("[Mode2] 模式不足 2 个")
	else:
		modeOpt.select(1)
		print("[Mode2] 已选模式: ", modeOpt.get_item_text(1))

	await get_tree().process_frame
	var startBtn: Button = menu.get_node_or_null("Layout/BtnRow/StartBtn")
	if startBtn == null:
		push_error("[Mode2] 找不到 StartBtn")
		get_tree().quit(1)
		return
	startBtn.pressed.emit()
	for i in 10:
		await get_tree().process_frame

	var cur: Node = get_tree().current_scene
	if cur == null or cur.name != "Match":
		_failures += 1
		push_error("[Mode2] 没切到 Match")
	var units := get_tree().get_nodes_in_group("units")
	print("[Mode2] units=", units.size())
	if units.size() < 10:
		_failures += 1
		push_error("[Mode2] 单位太少")

	if _failures > 0:
		push_error("[Mode2] 失败 %d 项" % _failures)
	else:
		print("[Mode2] 第二模式装配通过")
	get_tree().quit(1 if _failures > 0 else 0)
