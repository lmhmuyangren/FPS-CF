extends Node
# 真实窗口截图工具 (§CH)
#
# 用法: ./tools/godot/Godot_v4.8-stable_mono_win64.exe --path . --scene scripts/shot.tscn
# 产物: assets/reference/screenshots/live/*.png
#
# 为什么放 scripts/ 而不是 tests/SmokeTest/:
#   test:all 是按 tests/SmokeTest/*.tscn 的 glob 生成的,
#   而这个场景**必须真窗口**才能渲染 (--headless 是 dummy 渲染, 截出来是黑屏)。
#   放这里就不会被卷进无头批量测试。
#
# 依据: 用户 2026-12-18 要求"游戏实际操作测试的时候可以打开 godot 运行,
# 进行实际操作, 并且实际进行截图优化项目"。本场景就是那条要求的最小实现 ——
# 真的开窗口、真的按开始、真的开火, 然后把画面存下来给人看。

const MENU_SCENE := "res://scenes/main_menu.tscn"
const OUT_DIR := "res://assets/reference/screenshots/live/"

var _shots := 0

func _ready() -> void:
	DirAccess.make_dir_recursive_absolute(ProjectSettings.globalize_path(OUT_DIR))

	await get_tree().process_frame
	var menuRes: Resource = load(MENU_SCENE)
	if menuRes == null:
		push_error("[Shot] 加载主菜单失败"); get_tree().quit(1); return
	var menu: Node = menuRes.instantiate()
	get_tree().root.add_child(menu)
	get_tree().current_scene = menu
	await get_tree().process_frame
	await get_tree().process_frame
	await _shot("01_main_menu.png")

	var btn: Node = menu.get_node_or_null("Layout/BtnRow/StartBtn")
	if btn == null:
		push_error("[Shot] 找不到开始按钮"); get_tree().quit(1); return
	btn.pressed.emit()

	# 等开局 (机器人落位 / 武器就绪)
	for i in 120:
		await get_tree().physics_frame
	# [诊断] 为什么 HUD 挤在左上角、3D 是灰的?
	print("[Shot] window.size=", get_window().size,
	      " viewport.size=", get_viewport().size,
	      " visible_rect=", get_viewport().get_visible_rect(),
	      " cam=", get_viewport().get_camera_3d())
	_dump(get_tree().current_scene, 0)
	var hl: Node = get_tree().root.find_child("HudLayer", true, false)
	if hl != null and hl.get_child_count() > 0:
		var h0: Node = hl.get_child(0)
		if h0 is Control:
			var c := h0 as Control
			print("[Shot] HudRoot 节点名=", c.name, " size=", c.size,
			      " anchors=", c.anchor_left, ",", c.anchor_top, ",", c.anchor_right, ",", c.anchor_bottom,
			      " offsets=", c.offset_left, ",", c.offset_top, ",", c.offset_right, ",", c.offset_bottom,
			      " layout_mode=", c.get("layout_mode") if c.get("layout_mode") != null else "?")
	var hud: Node = get_tree().root.find_child("HudRoot", true, false)
	if hud != null:
		print("[Shot] HudRoot size=", hud.size, " pos=", hud.position,
		      " anchors=", hud.anchor_right, ",", hud.anchor_bottom,
		      " global_scale=", hud.get_global_transform().get_scale())
		for c in hud.get_children():
			print("[Shot]   子 ", c.name, " ", c.get_class(), " size=", c.size if c is Control else "?")
	await _shot("02_match_start.png")

	# 真的开一梭子
	_press_mouse(true)
	for i in 25:
		await get_tree().physics_frame
	_press_mouse(false)
	await _shot("03_firing.png")

	# 转向 + 前进: 验证"看到的朝向 = 移动方向" (§CR: 相机在身体上 + 契约 yaw 一致)
	var pc: Node = get_tree().root.find_child("PlayerController", true, false)
	var body: Node = null
	for u in get_tree().get_nodes_in_group("units"):
		if bool(u.get("IsLocalController")): body = u
	if pc != null and body != null:
		var cam: Node = pc.get("Camera")
		var pos0: Vector3 = body.global_position
		var yaw0: float = float(cam.get("YawDeg"))
		# 鼠标右移 300 像素 (无头/真窗口都按拉伸系数换算成 viewport 像素)
		var s: float = get_viewport().get_visible_rect().size.x / float(max(1, get_window().size.x))
		var mm := InputEventMouseMotion.new()
		mm.relative = Vector2(300.0 / s, 0.0)
		mm.position = Vector2(800.0, 450.0) / s
		Input.parse_input_event(mm)
		for i in 10:
			await get_tree().physics_frame
		_press_key(87, true)          # W = move_forward
		for i in 45:
			await get_tree().physics_frame
		_press_key(87, false)
		var pos1: Vector3 = body.global_position
		var yaw1: float = float(cam.get("YawDeg"))
		var moved := Vector3(pos1.x - pos0.x, 0, pos1.z - pos0.z)
		var yawr: float = deg_to_rad(yaw1)
		var fwd := Vector3(cos(yawr), 0, -sin(yawr))
		var dot := moved.normalized().dot(fwd) if moved.length() > 0.05 else 0.0
		print("[Shot] 转向+前进: yaw ", yaw0, " → ", yaw1, "  位移=", moved.length(),
		      "m  方向·契约前向 dot=", dot)
		await _shot("06_walk_after_turn.png")

	# 计分板 (按住 Tab)
	# 【必须发真的 InputEventKey, 不能 Input.action_press】
	# HudRoot / Scoreboard 的处理都在 _UnhandledInput(InputEvent) 里,
	# action_press 只改动作状态、**不会产生事件** —— 处理器根本不会被调用。
	# 第一次跑时 scoreboard 只是"碰巧"被别的输入事件带开的。
	_press_key(4194306, true)      # Tab (project.godot: scoreboard)
	for i in 5:
		await get_tree().physics_frame
	await _shot("04_scoreboard.png")
	_press_key(4194306, false)
	for i in 5:
		await get_tree().physics_frame

	# 大地图 (按 M)
	_press_key(77, true)           # M (project.godot: toggle_map)
	for i in 5:
		await get_tree().physics_frame
	await _shot("05_tactical_map.png")
	_press_key(77, false)
	for i in 5:
		await get_tree().physics_frame

	print("[Shot] 共截 ", _shots, " 张 -> ", OUT_DIR)
	get_tree().quit(0)

func _shot(name: String) -> void:
	await RenderingServer.frame_post_draw
	var img: Image = get_viewport().get_texture().get_image()
	if img == null:
		push_error("[Shot] viewport 取图失败: " + name); return
	var path := OUT_DIR + name
	var err := img.save_png(path)
	if err != OK:
		push_error("[Shot] 存图失败 (err=" + str(err) + "): " + path)
		return
	_shots += 1
	print("[Shot] ", name, "  ", img.get_width(), "x", img.get_height())

func _dump(n: Node, depth: int) -> void:
	if n == null or depth > 3: return
	var extra := ""
	if n is Control:
		extra = " size=" + str((n as Control).size) + " pos=" + str((n as Control).position)
	print("[Shot] tree ", "  ".repeat(depth), n.name, " (", n.get_class(), ")", extra)
	for c in n.get_children():
		_dump(c, depth + 1)

func _press_mouse(pressed: bool) -> void:
	var ev := InputEventMouseButton.new()
	ev.button_index = MOUSE_BUTTON_LEFT
	ev.pressed = pressed
	Input.parse_input_event(ev)

func _press_key(kc: int, pressed: bool) -> void:
	var ev := InputEventKey.new()
	ev.keycode = kc
	ev.physical_keycode = kc
	ev.pressed = pressed
	Input.parse_input_event(ev)
