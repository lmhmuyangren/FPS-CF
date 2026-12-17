extends Node
# =============================================================================
#  真实操作模拟测试 (无头)
#
#  目的: 用 Input.ParseInputEvent 注入**真实的输入事件**, 验证玩家操作链路
#  真的通了 —— 而不是只看"装配完成"。要验证的具体内容:
#    1. 按 W 之后角色**真的往前动** (位置变化)
#    2. 按左键**真的开火** (弹药减少)
#    3. 按 1/2/3/4 **真的切枪** (ActiveSlot 变化)
#    4. 按 R **真的换弹** (IsReloading)
#    5. 蹲下 (Ctrl) **真的改变高度**
#
#  为什么必须这样测: 之前 PlayerController 零实例化, 玩家完全不能操作,
#  而这件事**编译全绿、装配也"成功"** —— 只有真的按键才知道。
#
#  用法: 把 project.godot 的 run/main_scene 临时指向 res://tests/SmokeTest/play.tscn
#  跑完必须改回 res://scenes/main_menu.tscn
# =============================================================================

const MENU_SCENE := "res://scenes/main_menu.tscn"
const MATCH_SCENE := "res://scenes/match.tscn"

var _failures := 0
var _checks := 0

# 期望的断言总数。跑完若少于这个数, 说明中途崩了 —— 
# 之前吃过这个亏: 脚本在第 4 项因属性不存在而崩, 后面全没跑, 
# 但 _failures 仍是 0, 于是误报"全部通过"。
const EXPECTED_CHECKS := 14

func _ready() -> void:
	# 延迟一帧: _ready 处于"父节点正在建子节点"阶段, add_child 会被拒绝
	await get_tree().process_frame

	print("[Play] 启动: 先挂主菜单 (它会载配置与地图)")
	var menuRes: Resource = load(MENU_SCENE)
	if menuRes == null:
		push_error("[Play] 主菜单加载失败"); get_tree().quit(); return

	var menu: Node = menuRes.instantiate()
	get_tree().root.add_child(menu)
	get_tree().current_scene = menu

	await get_tree().create_timer(0.8).timeout

	print("[Play] 切到 match.tscn")
	get_tree().change_scene_to_file(MATCH_SCENE)

	# 等对局装配 + 自检跑完
	await get_tree().create_timer(1.5).timeout

	var runner: Node = get_tree().current_scene
	if runner == null:
		push_error("[Play] 找不到对局场景"); get_tree().quit(); return

	# 找本地单位与控制器
	var units := get_tree().get_nodes_in_group("units")
	print("[Play] 单位数=", units.size())

	var body: Node = null
	var ctrl: Node = null
	for u in units:
		for c in u.get_children():
			if c.get_script() != null and c.get_script().resource_path.find("PlayerController") >= 0:
				body = u
				ctrl = c
				break
		if body != null: break

	if body == null or ctrl == null:
		push_error("[Play] 找不到本地玩家/控制器")
		get_tree().quit(); return

	print("[Play] 找到本地单位 id=", body.UnitId)
	await RunTests(body, ctrl)

	if _checks < EXPECTED_CHECKS:
		print("[Play] 结果: **测试未跑完** —— 只执行了 ", _checks, "/", EXPECTED_CHECKS,
		      " 项断言, 中途可能崩了 (看上面的 SCRIPT ERROR)")
	elif _failures == 0:
		print("[Play] 结果: 全部通过 (", _checks, " 项操作断言)")
	else:
		print("[Play] 结果: ", _failures, " 项失败 (共执行 ", _checks, " 项)")
	get_tree().quit()


# ---------------------------------------------------------------------------
#  输入注入
# ---------------------------------------------------------------------------

func _press(keycode: int) -> void:
	var ev := InputEventKey.new()
	# **两个都要设**: physical_keycode 是物理键位, keycode 是逻辑键位。
	# InputMap 里的动作两种都可能出现, 只设一个会导致部分动作匹配不上
	# (实测: 只设 physical_keycode 时 "crouch" 读不到, 而 "jump" 能读到 ——
	#  因为不同动作当初是用不同字段录进 InputMap 的)。
	ev.keycode = keycode
	ev.physical_keycode = keycode
	ev.pressed = true
	Input.parse_input_event(ev)


func _release(keycode: int) -> void:
	var ev := InputEventKey.new()
	ev.keycode = keycode
	ev.physical_keycode = keycode
	ev.pressed = false
	Input.parse_input_event(ev)


func _hold(keycode: int, seconds: float) -> void:
	# **按住足够多的帧**, 而不是短按。
	#
	# IsActionJustPressed 是边沿检测, 靠 Godot 内部的"上一帧状态"判断。
	# 无头环境下帧率不稳, 短按 (哪怕 0.1 秒) 可能整段落在同一帧内被跳过,
	# 表现为 justPressed=False —— 实测过: 同样的按键有时 True 有时 False,
	# 改一下间隔失败项就换一批, 这类测试本质上不可靠。
	#
	# 按住 N 帧 (N >= 8) 就能保证至少有一帧处于"按下且上一帧未按下"或
	# "持续按下"状态, 边沿一定被采到。
	_press(keycode)
	for i in 2:
		await get_tree().process_frame          # 让"按下"先被看到一次
	var frames := int(seconds * 60.0)
	if frames < 8:
		frames = 8
	for i in frames:
		await get_tree().process_frame
	_release(keycode)
	for i in 8:
		await get_tree().process_frame          # 松手也要等够, 否则下一个按键丢边沿


func _click(button: int, seconds: float = 0.08) -> void:
	var ev := InputEventMouseButton.new()
	ev.button_index = button
	ev.pressed = true
	Input.parse_input_event(ev)
	await get_tree().create_timer(seconds).timeout
	var ev2 := InputEventMouseButton.new()
	ev2.button_index = button
	ev2.pressed = false
	Input.parse_input_event(ev2)
	await get_tree().create_timer(0.15).timeout


# ---------------------------------------------------------------------------
#  确定性等待: 按住某键直到某个条件成立 (或超时)
#
#  为什么不用"按住 N 帧": 无头环境下帧率不稳, 固定帧数对应的墙钟时间在变,
#  而 PlayerController 的 _PhysicsProcess 有自己节流 (BotBrain 的 tick_think 等),
#  两者不同步 → 固定帧数有时够有时不够。实测: 同样代码连跑三次, 失败项
#  每次都不一样 (0 / 6 / 3 项), 是典型的 flaky。
#
#  轮询"条件成立"才是确定性的: 条件不成立就一直等, 成立就立刻继续。
# ---------------------------------------------------------------------------
func _hold_until(keycode: int, getter: Callable, timeout_sec: float = 2.0) -> bool:
	_press(keycode)
	var elapsed := 0.0
	var step := 1.0 / 60.0
	while elapsed < timeout_sec:
		await get_tree().process_frame
		elapsed += step
		if bool(getter.call()):
			_release(keycode)
			for i in 4:
				await get_tree().process_frame
			return true
	_release(keycode)
	for i in 4:
		await get_tree().process_frame
	return false


# 鼠标版 _hold_until: 按住某键直到条件成立 (与 _hold_until 同理, 边沿敏感)
func _hold_until_mouse(button: int, getter: Callable, timeout_sec: float = 2.0) -> bool:
	_click_raw(button, true)
	var elapsed := 0.0
	var step := 1.0 / 60.0
	while elapsed < timeout_sec:
		await get_tree().process_frame
		elapsed += step
		if bool(getter.call()):
			_click_raw(button, false)
			for i in 4:
				await get_tree().process_frame
			return true
	_click_raw(button, false)
	for i in 4:
		await get_tree().process_frame
	return false


func _click_raw(button: int, pressed: bool) -> void:
	var ev := InputEventMouseButton.new()
	ev.button_index = button
	ev.pressed = pressed
	Input.parse_input_event(ev)


func _check(cond: bool, label: String) -> void:
	_checks += 1
	if cond:
		print("[Play]   PASS  ", label)
	else:
		print("[Play]   FAIL  ", label)
		_failures += 1


# ---------------------------------------------------------------------------
#  测试项
# ---------------------------------------------------------------------------

func RunTests(body: Node, ctrl: Node) -> void:
	print("[Play] --- 1. 移动: 按 W 应向前 ---")
	var p0: Vector3 = body.global_position
	# W 的 physical_keycode = 87
	await _hold(87, 0.6)
	var p1: Vector3 = body.global_position
	var moved: float = p0.distance_to(p1)
	print("[Play]   位移=", snappedf(moved, 0.01))
	_check(moved > 0.3, "按 W 后角色发生位移 (>0.3m)")

	print("[Play] --- 2. 开火: 左键应消耗弹药 ---")
	var mag0: int = ctrl.MagAmmo
	# 开火也用**轮询**: 鼠标按下同样是边沿敏感的, _click 的固定 0.12 秒
	# 在无头不稳帧率下可能整段被跳过 (实测过: 偶发弹匣不减)。
	# 按住左键直到弹匣真的变小。
	await _hold_until_mouse(1, func(): return int(ctrl.MagAmmo) < mag0, 2.0)
	var mag1: int = ctrl.MagAmmo
	print("[Play]   弹匣 ", mag0, " -> ", mag1)
	_check(mag1 < mag0, "左键开火后弹匣减少")

	print("[Play] --- 3. 切枪: 按 2 应切到副武器 ---")
	var slot0: int = ctrl.ActiveSlot
	var slot1: int = slot0
	var switched := await _hold_until(50, func(): return int(ctrl.ActiveSlot) != slot0)
	slot1 = int(ctrl.ActiveSlot)
	print("[Play]   槽位 ", slot0, " -> ", slot1, " (轮询命中=", switched, ")")
	_check(slot1 != slot0, "按 2 后当前槽位改变")

	print("[Play] --- 4. 换弹: 按 R 应进入 Reloading ---")
	# 先切回主武器 (槽 1): 上一步切到了副武器, 而副武器可能已经打空/正在切枪动画中,
	# 那样 TryReload 会直接返回 false, 测出来的失败是**测试自己的问题**而不是 bug。
	# 用**轮询等待**而不是固定延时: 切枪要等 deploy_time 动画走完,
	# 固定 0.6 秒在不同帧率下不可靠 (实测过: 有时停在槽 2 没切回去,
	# 于是后面的换弹/蹲下/跳跃全部连带失败, 看起来像 bug 其实是测试时序问题)。
	await _hold(49, 0.15)      # '1' —— 帧驱动, 保证边沿被采到
	await get_tree().create_timer(0.5).timeout    # 等切枪动画 (deploy_time) 收尾
	print("[Play]   切回槽 ", ctrl.ActiveSlot, " 弹匣=", ctrl.MagAmmo)

	# 换弹前**必须确保弹匣不满**: TryReload 在满弹时返回 false 是**正确行为**,
	# 直接断言会偶发失败 (切回主武器时如果没开火就是满弹)。
	# 先开几发把弹匣打掉。
	if int(ctrl.MagAmmo) >= int(ctrl.MagSize) and int(ctrl.MagSize) > 0:
		await _click(1, 0.25)          # 左键开几发
		await get_tree().create_timer(0.3).timeout
	print("[Play]   换弹前弹匣=", ctrl.MagAmmo, "/", ctrl.MagSize,
	      " 备弹=", ctrl.ReserveAmmo)

	var reloading := await _hold_until(82, func(): return bool(ctrl.IsReloading), 3.0)
	print("[Play]   IsReloading=", reloading)
	_check(reloading, "按 R 后进入换弹状态")

	await get_tree().create_timer(0.8).timeout

	print("[Play] --- 5. 蹲下: Ctrl 应改变身体状态 ---")
	var crouching := await _hold_until(4194326, func(): return bool(body.IsCrouching), 3.0)
	await get_tree().create_timer(0.3).timeout
	var uncrouched: bool = body.IsCrouching
	print("[Play]   按住时 IsCrouching=", crouching, "  松开后=", uncrouched)
	_check(crouching, "按 Ctrl 后进入蹲下状态")
	_check(not uncrouched, "松开 Ctrl 后恢复站立")

	print("[Play] --- 6. 跳跃: 空格应离地 ---")
	await get_tree().create_timer(0.3).timeout
	var wasAir := await _hold_until(32, func(): return not body.is_on_floor())
	print("[Play]   离地=", wasAir)
	_check(wasAir, "按空格后角色离地")

	await get_tree().create_timer(0.8).timeout

	print("[Play] --- 7. 静步: Shift 应让 IsWalking 为真 ---")
	var walking := await _hold_until(4194325, func(): return bool(body.IsWalking))
	await get_tree().create_timer(0.2).timeout
	print("[Play]   IsWalking=", walking)
	_check(walking, "按 Shift 后进入静步状态")

	print("[Play] --- 8. 近战: 按 V 应切到近战槽 ---")
	await _hold_until(86, func(): return int(ctrl.ActiveSlot) == 3)
	print("[Play]   槽位=", ctrl.ActiveSlot)
	_check(int(ctrl.ActiveSlot) == 3, "按 V 后切到近战槽 (3)")

	print("[Play] --- 9. 投掷: 按 G 应切到投掷槽 ---")
	await _hold_until(71, func(): return int(ctrl.ActiveSlot) == 4)
	print("[Play]   槽位=", ctrl.ActiveSlot)
	_check(int(ctrl.ActiveSlot) == 4, "按 G 后切到投掷槽 (4)")

	print("[Play] --- 10. 上一把枪: 按 Q 应回到枪械 ---")
	await _hold_until(81, func(): return int(ctrl.ActiveSlot) == 1 or int(ctrl.ActiveSlot) == 2)
	print("[Play]   槽位=", ctrl.ActiveSlot)
	_check(int(ctrl.ActiveSlot) == 1 or int(ctrl.ActiveSlot) == 2, "按 Q 后回到枪械槽 (1 或 2)")

	print("[Play] --- 11. 暂停: ESC 应触发暂停闸门 ---")
	var runner2: Node = get_tree().current_scene
	var capture: Node = null
	if runner2 != null:
		for c in runner2.get_children():
			if c.get_script() != null and c.get_script().resource_path.find("InputCapture") >= 0:
				capture = c
				break

	if capture == null:
		print("[Play]   !! 找不到 InputCapture (暂停闸门未装配)")
		_failures += 1
	else:
		var wasPaused: bool = capture.IsPaused
		_press(4194305)         # ESC
		await get_tree().create_timer(0.3).timeout
		var nowPaused: bool = capture.IsPaused
		_release(4194305)
		await get_tree().create_timer(0.3).timeout
		print("[Play]   暂停 ", wasPaused, " -> ", nowPaused)
		_check(not wasPaused and nowPaused, "按 ESC 后进入暂停")

		# 恢复: 暂停菜单的"继续"或再按一次 ESC
		_press(4194305)
		await get_tree().create_timer(0.3).timeout
		_release(4194305)
		await get_tree().create_timer(0.3).timeout
		print("[Play]   再按 ESC 后 IsPaused=", capture.IsPaused)

	print("[Play] --- 12. 计分板: 按住 Tab 应显示 ---")
	# 直接从整棵树找, 不要先找 HudRoot 再往下 ——
	# HudRoot 是装配层新建的节点, 层级可能和 match.tscn 里的不一样,
	# 先定位它反而容易找不到 (实测过: 这样写一直报"找不到 Scoreboard")。
	var board: Node = get_tree().root.find_child("Scoreboard", true, false)
	if board == null:
		print("[Play]   !! 找不到 Scoreboard")
		_failures += 1
	else:
		var wasVisible: bool = board.visible
		# 按住 Tab (帧驱动, 见 _hold_until 的说明)
		_press(4194306)
		for i in 6:
			await get_tree().process_frame
		var shown: bool = board.visible
		_release(4194306)
		for i in 6:
			await get_tree().process_frame
		var hidden: bool = board.visible
		print("[Play]   可见 ", wasVisible, " -> 按住时 ", shown, " -> 松开后 ", hidden)
		_check(shown, "按住 Tab 时计分板显示")
		_check(not hidden, "松开 Tab 后计分板隐藏")
