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

	# StartBtn 在 Layout/Panel 直属 (不在 BtnRow) —— 见 main_menu.tscn:124
	var startBtn: Button = menu.get_node_or_null("Layout/Panel/StartBtn")
	if startBtn == null:
		push_error("[Map2] 找不到 Layout/Panel/StartBtn")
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

	if _failures > 0:
		push_error("[Map2] 失败 %d 项" % _failures)
	else:
		print("[Map2] 第二张图装配通过")
	get_tree().quit(1 if _failures > 0 else 0)
