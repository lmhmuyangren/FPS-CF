extends Node
# §CY 主菜单入口回归 (QA_TODO #1, P0):
#   · 可见的「开始对局」按钮存在、可见、可点;
#   · 选项面板 Layout/Panel 直属子节点只有 Margin (原来那个空的隐形 StartBtn 是 PanelContainer
#     直属子节点, 被容器铺满整个选项区 → 盖住地图/模式/人数下拉框和说明文字);
#   · 用真实注入的鼠标点「地图」下拉框中心: 不得开局 (旧代码会直接开局), 且命中落在 MapOpt 上;
#   · 选完选项后按「开始对局」才切到 Match。

const MENU_SCENE := "res://scenes/main_menu.tscn"
var _failures := 0

func _stretch() -> float:
	var ws: Vector2 = get_window().size
	if ws.x < 1.0: return 1.0
	return get_viewport().get_visible_rect().size.x / ws.x

func _click_viewport(pos_viewport: Vector2) -> void:
	var s := _stretch()
	var motion := InputEventMouseMotion.new()
	motion.position = pos_viewport / s
	motion.global_position = pos_viewport / s
	Input.parse_input_event(motion)
	await get_tree().process_frame
	for pressed in [true, false]:
		var ev := InputEventMouseButton.new()
		ev.button_index = MOUSE_BUTTON_LEFT
		ev.pressed = pressed
		ev.position = pos_viewport / s
		ev.global_position = pos_viewport / s
		Input.parse_input_event(ev)
		await get_tree().process_frame

func _ready() -> void:
	await get_tree().process_frame
	var menuRes: Resource = load(MENU_SCENE)
	if menuRes == null:
		push_error("[MenuCheck] 加载主菜单失败"); get_tree().quit(1); return
	var menu: Node = menuRes.instantiate()
	get_tree().root.add_child(menu)
	get_tree().current_scene = menu
	await get_tree().process_frame
	await get_tree().process_frame

	# ---- 1. 可见开始按钮 ----
	var startBtn: Button = menu.get_node_or_null("Layout/BtnRow/StartBtn")
	if startBtn == null:
		_failures += 1
		push_error("[MenuCheck] 找不到 Layout/BtnRow/StartBtn (可见的开始对局按钮没接线)")
	else:
		print("[MenuCheck] StartBtn: visible=", startBtn.visible, " disabled=", startBtn.disabled, " text=", startBtn.text)
		if not startBtn.visible or startBtn.disabled:
			_failures += 1
			push_error("[MenuCheck] StartBtn 不可见或被禁用")
		if startBtn.text.find("开始") < 0:
			_failures += 1
			push_error("[MenuCheck] StartBtn 文案不对: ", startBtn.text)

	# ---- 2. 选项面板不得被其它控件盖住 ----
	var panel: Node = menu.get_node_or_null("Layout/Panel")
	if panel == null:
		_failures += 1
		push_error("[MenuCheck] 找不到 Layout/Panel")
	else:
		var kids: Array = []
		for c in panel.get_children():
			kids.append(c.name)
		print("[MenuCheck] Layout/Panel 直属子节点=", kids)
		for c in panel.get_children():
			if c is BaseButton or (c is Control and String(c.name) != "Margin"):
				_failures += 1
				push_error("[MenuCheck] Layout/Panel 里多了一个控件 %s (%s) —— 会盖住选项区" % [c.name, c.get_class()])

	# ---- 3. 真实鼠标点「地图」下拉框: 不得开局, 命中应在 MapOpt ----
	var mapOpt: OptionButton = menu.get_node_or_null("Layout/Panel/Margin/VBox/MapRow/MapOpt")
	if mapOpt == null:
		_failures += 1
		push_error("[MenuCheck] 找不到 MapOpt")
	else:
		var center: Vector2 = mapOpt.get_global_rect().get_center()
		await _click_viewport(center)
		for i in 4:
			await get_tree().process_frame
		var cur: Node = get_tree().current_scene
		var in_match: bool = cur != null and cur.name == "Match"
		var hov: Control = get_viewport().gui_get_hovered_control()
		var popup: PopupMenu = mapOpt.get_popup()
		print("[MenuCheck] 点 MapOpt 中心 ", center, ": 当前场景=", cur.name if cur != null else "<null>",
			"  hovered=", hov.name if hov != null else "<null>", "  popup.visible=", popup.visible)
		if in_match:
			_failures += 1
			push_error("[MenuCheck] 点地图下拉框直接开局了 (隐形按钮盖住选项区的回归)")
		var hit_ok: bool = hov != null and (hov == mapOpt or mapOpt.is_ancestor_of(hov))
		if not hit_ok and not popup.visible:
			_failures += 1
			push_error("[MenuCheck] 点 MapOpt 中心没有命中它 (hovered=%s) —— 仍有控件挡在上面" % (hov.name if hov != null else "<null>"))
		if popup.visible:
			popup.hide()
			await get_tree().process_frame

	# ---- 4. 选图 2 不开局; 按开始按钮才切 Match ----
	if mapOpt != null:
		mapOpt.select(1)
		mapOpt.item_selected.emit(1)
		await get_tree().process_frame
		await get_tree().process_frame
		var cur2: Node = get_tree().current_scene
		if cur2 != null and cur2.name == "Match":
			_failures += 1
			push_error("[MenuCheck] 选地图选项就开局了")
	if startBtn != null:
		startBtn.pressed.emit()
		for i in 12:
			await get_tree().process_frame
		var cur3: Node = get_tree().current_scene
		var ok: bool = cur3 != null and cur3.name == "Match"
		print("[MenuCheck] 按开始对局后当前场景=", cur3.name if cur3 != null else "<null>")
		if not ok:
			_failures += 1
			push_error("[MenuCheck] 按「开始对局」没切到 Match")

	if _failures > 0:
		push_error("[MenuCheck] 主菜单入口验收失败 %d 项" % _failures)
	else:
		print("[MenuCheck] 主菜单入口验收通过")
	get_tree().quit(1 if _failures > 0 else 0)
