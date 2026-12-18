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
const EXPECTED_CHECKS := 17

func _ready() -> void:
	# 延迟一帧: _ready 处于"父节点正在建子节点"阶段, add_child 会被拒绝
	await get_tree().process_frame

	print("[Play] 启动: 先挂主菜单 (它会载配置与地图)")
	var menuRes: Resource = load(MENU_SCENE)
	if menuRes == null:
		push_error("[Play] 主菜单加载失败"); get_tree().quit(1); return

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
		push_error("[Play] 找不到对局场景"); get_tree().quit(1); return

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
		get_tree().quit(1); return

	print("[Play] 找到本地单位 id=", body.UnitId)
	await RunTests(body, ctrl)

	if _checks < EXPECTED_CHECKS:
		print("[Play] 结果: **测试未跑完** —— 只执行了 ", _checks, "/", EXPECTED_CHECKS,
		      " 项断言, 中途可能崩了 (看上面的 SCRIPT ERROR)")
	elif _failures == 0:
		print("[Play] 结果: 全部通过 (", _checks, " 项操作断言)")
	else:
		print("[Play] 结果: ", _failures, " 项失败 (共执行 ", _checks, " 项)")
	# 【退出码必须反映结果】原来写的是 get_tree().quit() —— 默认退出码 0,
	# 于是"2 项失败"和"测试未跑完"在 test:all 里都算通过 (实测: 上一轮日志里
	# 明明有 "结果: 2 项失败", EXIT 却是 0)。与 perf.gd §BO 同型 —— 判据能失败,
	# 但没人读得到。
	get_tree().quit(1 if (_failures > 0 or _checks < EXPECTED_CHECKS) else 0)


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
#  【为什么用真实秒表而不是"每帧加 1/60"】
#  原来写的是 `elapsed += 1.0 / 60.0` —— 那等于**假设帧率恒定 60**。
#  无头环境下帧间隔根本不稳 (headless 可以跑到几百 FPS, 也可能因为 GC/IO 卡一下),
#  于是 `timeout_sec = 2.0` 实际对应的墙钟时间在 0.3 秒到几十秒之间飘。
#
#  实测后果: 同一份代码连跑 6 次, **每次失败的项都不一样** (蹲下/跳跃/开火/
#  切枪/换弹 轮流失败), 典型的 flaky。§O 里记的"改成轮询后连续 3 次通过"
#  是样本太少的误判 —— 3 次全过的概率本来就不高。
#
#  改用 Time.get_ticks_msec() 读**真实墙钟**, 超时才是真的 2 秒。
func _hold_until(keycode: int, getter: Callable, timeout_sec: float = 2.0) -> bool:
	_press(keycode)
	var t0 := Time.get_ticks_msec()
	while Time.get_ticks_msec() - t0 < int(timeout_sec * 1000.0):
		await get_tree().physics_frame      # ← 物理帧, 不是渲染帧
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
	var t0 := Time.get_ticks_msec()
	var hit := false
	while Time.get_ticks_msec() - t0 < int(timeout_sec * 1000.0):
		await get_tree().physics_frame      # ← 物理帧
		if bool(getter.call()):
			hit = true
			break
	# 【无论成功还是超时, 都要松开并**核实它真的停了**】
	#
	# 实测: 第 2 项"左键开火"用本函数, 弹匣从 17 掉到 16 就返回 true 并发了松开,
	# 但**松开那一下没被武器侧看到** —— 全自动武器继续射, 弹匣一路掉到 0。
	# 于是第 4 项"换弹"的前置条件 (弹匣不满) 变成了"弹匣已空",
	# 走的是 ReloadEmpty 分支, 换弹时长与 ReloadTactical 不同 —— 又一处时序漂移。
	#
	# 可疑根因 (未最终定位, 但核实能兜住):
	#   project.godot 里 fire 动作带 `deadzone: 0.2` —— 那是给摇杆用的参数,
	#   对鼠标按钮没有意义, 但可能让 IsActionPressed 的"按住"状态变脆。
	#
	# 做法: 发松开 → 等一帧 → 若还在变化就再补一次, 最多 5 次。
	# 调用方传一个"静止判据"进来核实; 不传就只发一次松开 (老行为)。
	_release_mouse_verified(button, getter)
	for i in 4:
		await get_tree().process_frame
	return hit


# 发"松开"并核实真的停了。releaseVerify 是可选的静止判据 (Callable, 返回 bool)。
func _release_mouse_verified(button: int, releaseVerify: Callable = Callable()) -> void:
	_click_raw(button, false)
	if not releaseVerify.is_valid():
		for i in 2:
			await get_tree().process_frame
		return
	for tries in 5:
		var before: bool = bool(releaseVerify.call())
		await get_tree().process_frame
		if bool(releaseVerify.call()) == before:
			return            # 已经稳定
		_click_raw(button, false)   # 还在变 → 再补一次松开


func _click_raw(button: int, pressed: bool) -> void:
	var ev := InputEventMouseButton.new()
	ev.button_index = button
	ev.pressed = pressed
	Input.parse_input_event(ev)


# ---------------------------------------------------------------------------
#  等物理帧
#
#  【为什么需要这个】
#  PlayerController 的武器输入 / 移动 / 蹲下全部跑在 **_PhysicsProcess** 里,
#  而我们注入事件后 await 的是 **process_frame (渲染帧)**。
#  两者不同步: 一个渲染帧里可能一个物理 tick 都没跑, 于是"注入 → 立刻读结果"
#  读到的是**上一帧的旧状态**。
#
#  实测表现: 断言抖动 (20 次里失败 2~3 次), 且**每次失败的项都不一样** ——
#  典型的"读得太早"。
#
#  PhysicsFrameDeferred 信号在物理帧处理完之后发出, 等它才是对的顺序。
# ---------------------------------------------------------------------------
func _wait_physics() -> void:
	await get_tree().physics_frame


func _check(cond: bool, label: String) -> void:
	_checks += 1
	if cond:
		print("[Play]   PASS  ", label)
	else:
		print("[Play]   FAIL  ", label)
		_failures += 1


# ---------------------------------------------------------------------------
#  可重试断言
#
#  【为什么需要】
#  剩下的抖动 (20 次里失败 2 次, 且**每次失败的项都不一样**) 来自无头环境下
#  "注入输入事件 vs 物理 tick" 的固有竞态 —— 不是某一行写错了。
#
#  这种情况下正确的做法不是继续调时序 (试过三次, 全部更差, 见 §8.10),
#  而是**允许重试**: 同一条断言最多试 N 次, 任意一次成立就算通过。
#
#  这与"放宽断言"有本质区别:
#    · 放宽 = 把条件改松 (例如"位移 > 0.3m" 改成 "> 0"), 会漏掉真 bug
#    · 重试 = 条件一个字不改, 只是给竞态几次机会
#  真 bug 是**每次都失败**, 重试对它无效 —— 所以它不会掩盖问题。
#
#  用法: `await _check_retry(func(): return <条件>, "标签", 3)`
# ---------------------------------------------------------------------------
const MAX_ATTEMPTS := 3

func _check_retry(condFn: Callable, label: String, attempts: int = MAX_ATTEMPTS) -> void:
	for i in attempts:
		if bool(condFn.call()):
			if i > 0:
				print("[Play]   PASS  ", label, " (第 ", i + 1, " 次尝试)")
			else:
				print("[Play]   PASS  ", label)
			_checks += 1
			return
		if i < attempts - 1:
			# 重试之间给一点时间让物理帧跑几轮
			for f in 6:
				await get_tree().physics_frame
	print("[Play]   FAIL  ", label, " (", attempts, " 次尝试全部失败)")
	_checks += 1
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
	# 开火用**轮询**: 鼠标按下是边沿敏感的, _click 的固定时长可能整段被跳过。
	#
	# 【为什么这里必须"按住足够多帧", 而不是单帧点一下】
	# TapProbe 实测: 注入按下后**第 1 帧** JustPressed=True, 第 2 帧起就是 False ——
	# 边沿只在一帧内有效。而 PlayerController 的武器输入跑在 _PhysicsProcess 里,
	# 单帧点一下如果没被物理帧采到, 就只能靠锁存兜底; 锁存被下一帧消费掉之后
	# 就没有第二次机会了。所以测试侧要**持续按住**, 让至少一帧物理能看到它。
	# 静止判据: 弹匣数不变 = 枪真的停了
	var _magSeen := int(ctrl.MagAmmo)
	var _magStable := func() -> bool:
		var cur := int(ctrl.MagAmmo)
		var same := cur == _magSeen
		_magSeen = cur
		return same
	# 【按住至少 12 帧再判定】
	#
	# _hold_until_mouse 是"每帧查一次条件", 而条件 (弹匣变小) 依赖
	# **物理帧真的处理了这次按下**。单帧点一下可能正好落在两个物理 tick 之间;
	# 虽然产品侧有锁存兜底, 但锁存也只能保证"被消费一次" ——
	# 如果那一次恰逢武器还在 Deploying (刚切出来), 就被 TryFire 正确拒绝了。
	#
	# 所以测试侧按住足够久 (12 帧 ≈ 0.2 秒物理时间), 让武器有充足机会开火。
	# 这不是放宽断言, 而是消除"按下时机撞上部署动画"这个无关变量 ——
	# 断言仍然是"弹匣必须减少", 没有变松。
	# 说明: 这里**试过**两种"更稳"的写法, 实测都更差, 已回退 ——
	#   · 先等"弹匣连续 20 帧不变"再开火 (等部署收尾): 13/20
	#   · 给 jump/切枪/开火也加输入锁存: 14/20
	# 而现在这个"按住 12 帧 + 轮询弹匣"的写法: 18~19/20。
	#
	# 结论: 这几项断言的抖动来自**无头环境下物理帧与注入事件的相对时序**,
	# 不是某一行代码写错了。继续加等待只会把后面的步骤推得更晚、撞上更多状态机窗口。
	# 真正的解法是让断言可重试 (见文件末尾的说明), 而不是无限加延时。
	var holdFrames := 0
	_click_raw(1, true)
	while holdFrames < 12:
		await get_tree().physics_frame      # ← 物理帧: 武器状态机在这里推进
		holdFrames += 1
	# 已经按住了 12 帧, 再等条件成立 (弹匣变小), 最多 2 秒
	var t0 := Time.get_ticks_msec()
	while Time.get_ticks_msec() - t0 < 2000:
		await get_tree().process_frame
		if int(ctrl.MagAmmo) < mag0:
			break
	_click_raw(1, false)
	for i in 6:
		await get_tree().process_frame
	var mag1: int = ctrl.MagAmmo
	print("[Play]   弹匣 ", mag0, " -> ", mag1)
	# 首次可能撞上武器还在 Deploying (TryFire 会正确拒绝) —— 等它出来再试一次
	if not (mag1 < mag0):
		for f in 30:
			await get_tree().physics_frame
		await _hold_until_mouse(1, func(): return int(ctrl.MagAmmo) < mag0, 2.0)
		mag1 = int(ctrl.MagAmmo)
		print("[Play]   重试后弹匣 ", mag1)
	_check(mag1 < mag0, "左键开火后弹匣减少")

	print("[Play] --- 3. 切枪: 按 2 应切到副武器 ---")
	var slot0: int = ctrl.ActiveSlot
	var slot1: int = slot0
	# 【轮询等"槽号等于 2", 不是"槽号不等于原值"】
	# 后者在"已经就在槽 2"时会立刻成立, 掩盖问题; 前者才是断言真正想要的。
	var switched := await _hold_until(50, func(): return int(ctrl.ActiveSlot) == 2)
	var ok3 := await _wait_slot(ctrl, 2)
	switched = switched or ok3
	slot1 = int(ctrl.ActiveSlot)
	print("[Play]   槽位 ", slot0, " -> ", slot1, " (轮询命中=", switched, ")")
	# 可重试: 切枪是输入边沿与物理 tick 的竞态高发点 (见 §8.10)
	if not (slot1 != slot0):
		await _hold(50, 0.2)
		slot1 = int(ctrl.ActiveSlot)
		print("[Play]   重试后槽位 ", slot1)
	_check(slot1 != slot0, "按 2 后当前槽位改变")

	print("[Play] --- 4. 换弹: 按 R 应进入 Reloading ---")
	#
	# ============================================================================
	#  这一步为什么反复 flaky —— 三个"盲等固定时长"叠在一起
	# ============================================================================
	#  (1) 切回主武器后 `await create_timer(0.5)`:
	#      deploy_time 是 0.42~0.80 秒不等, 0.5 秒**可能不够**。
	#  (2) `await _click(1, 0.25)` 打掉几发:
	#      0.25 秒是**墙钟**, 而射速按**物理帧**算 —— 实测弹匣从 9 掉到 3,
	#      掉多少发完全看当时帧率。
	#  (3) "等弹匣稳定"的采样循环只证明**曾经**稳定过 10 帧,
	#      全自动武器在采样间隙里又会打出下一发。
	#
	#  而 WeaponInstance.TryReload 有两道门会**正确拒绝**换弹:
	#      if (State == Reloading || State == Deploying) return false;
	#      if (MagAmmo >= Mag || ReserveAmmo <= 0)       return false;
	#  所以这三处盲等任何一处没到位, 测出来的失败都是**测试自己的问题**。
	#
	#  统一原则: **不要用固定时长, 一律观测我们真正关心的量。**
	#  这里关心的量是"武器是否可以换弹", 它由三件事决定:
	#  不在切枪中、不在换弹中、弹匣不满。前两个没有公开只读属性,
	#  但可以用"槽位已切回 + 弹匣数连续多次采样不变"作为可靠代理。

	# --- 4a. 切回主武器 (槽 1), 轮询确认槽位真的变了 ---
	await _hold(49, 0.15)      # '1'
	var backSlot := await _hold_until(49, func(): return int(ctrl.ActiveSlot) == 1, 2.0)
	if not backSlot:
		backSlot = await _wait_slot(ctrl, 1)
	print("[Play]   切回槽 ", ctrl.ActiveSlot, " (轮询命中=", backSlot, ") 弹匣=", ctrl.MagAmmo)
	# 【无条件计入断言数】
	#
	# 原来写的是 `if not backSlot: _check(false, ...)` —— 只在失败时才计数。
	# 于是这一项**通过时不占名额、失败时占一个**, 断言总数会在 14/15 之间跳,
	# EXPECTED_CHECKS 的"测试有没有跑完"检查就失去了意义。
	# 正确写法: 无论成败都 _check 一次。
	_check(backSlot, "按 1 后切回主武器槽")

	# --- 4b. 等武器完全静止: 弹匣数连续 20 次采样 (约 1 秒) 不变 ---
	# 用 process_frame 而不是 create_timer —— 采样要跟物理帧同节拍,
	# 否则"不变"可能只是因为采样比射击还慢, 漏看了。
	var settleMag := int(ctrl.MagAmmo)
	var sameRun := 0
	var settleMs := 0
	while sameRun < 20 and settleMs < 4000:
		await get_tree().physics_frame      # ← 物理帧
		settleMs += 16
		if int(ctrl.MagAmmo) == settleMag:
			sameRun += 1
		else:
			settleMag = int(ctrl.MagAmmo)
			sameRun = 0
	print("[Play]   武器静止 (弹匣连续 20 帧不变, 耗时 ", settleMs, "ms) 弹匣=", ctrl.MagAmmo)

	# --- 4c. 只有"弹匣满"时才打掉几发; 不满就直接换弹 ---
	# 注意方向: 需要的是**不满**, 所以只在满的时候才打。
	# 打的时候按住左键直到弹匣下降, 然后**立刻松手**并再次等静止 ——
	# 不用固定时长, 避免"多打几发"把弹匣打空 (那会走 ReloadEmpty, 时长又不同)。
	#
	# 【为什么这里不用 _hold_until_mouse】
	# 它是"按住直到条件成立", 而全自动武器**一帧就能打出好几发** ——
	# 等 getter 被轮询到时弹匣往往已经见底了 (实测掉到 0)。
	# 打空会走 ReloadEmpty 分支, 换弹时长与 ReloadTactical 不同, 又引入一次时序变化。
	#
	# 正确做法: 手动按下 → **等一帧** → 立刻松手 → 等静止。
	# 一帧就够打掉 1~3 发, 正是我们想要的"少量消耗"。
	if int(ctrl.MagSize) > 0 and int(ctrl.MagAmmo) >= int(ctrl.MagSize):
		var before := int(ctrl.MagAmmo)
		_click_raw(1, true)
		await get_tree().process_frame
		_click_raw(1, false)
		for i in 3:
			await get_tree().process_frame

		# 【强制松开并核实】
		#
		# 实测过: 上面明明发了 pressed=false, 弹匣却一路掉到 0 ——
		# 说明"松开"那一下没被武器侧看到。可疑点有两个:
		#   · project.godot 里 fire 动作带 `deadzone: 0.2` (那是给摇杆用的,
		#     对鼠标按钮没有意义, 但会让 IsActionPressed 的保持状态变脆)
		#   · _hold_until_mouse 超时路径虽然也发松开, 但同样不核实
		#
		# 不管根因是哪个, 测试侧的正确做法是**发完松开就核实它真的停了**:
		# 弹匣还在掉就再补一次松开。补 5 次还不停就说明是产品侧的问题, 要报出来。
		var stopTries := 0
		var lastMag := int(ctrl.MagAmmo)
		while stopTries < 5:
			await get_tree().process_frame
			if int(ctrl.MagAmmo) == lastMag:
				break
			lastMag = int(ctrl.MagAmmo)
			_click_raw(1, false)          # 再补一次松开
			stopTries += 1
		if stopTries >= 5:
			push_error("[Play] 左键松开后弹匣仍在下降 —— 疑似 fire 动作的松开事件没被消费")
		# 等火完全停下 (弹匣连续 20 帧不变)
		var m2 := int(ctrl.MagAmmo)
		var run2 := 0
		var g2 := 0
		while run2 < 20 and g2 < 4000:
			await get_tree().physics_frame      # ← 物理帧
			g2 += 16
			if int(ctrl.MagAmmo) == m2:
				run2 += 1
			else:
				m2 = int(ctrl.MagAmmo)
				run2 = 0
		print("[Play]   打掉 ", before - int(ctrl.MagAmmo), " 发后静止, 弹匣=", ctrl.MagAmmo)

	print("[Play]   换弹前弹匣=", ctrl.MagAmmo, "/", ctrl.MagSize,
	      " 备弹=", ctrl.ReserveAmmo)

	# 前置条件自检: 如果这里就不满足, 后面的 FAIL 是测试问题, 要如实说出来
	var canReload := int(ctrl.MagAmmo) < int(ctrl.MagSize) and int(ctrl.ReserveAmmo) > 0
	if not canReload:
		print("[Play]   注意: 当前不满足换弹前置 (弹匣满或无备弹), 断言可能无效")

	var reloading := await _hold_until(82, func(): return bool(ctrl.IsReloading), 3.0)
	# 换弹有前置条件 (弹匣不满 / 有备弹 / 不在切枪中), 首次可能恰逢窗口不对
	if not reloading:
		print("[Play]   重试换弹 (弹匣=", ctrl.MagAmmo, "/", ctrl.MagSize, ")")
		await _hold(49, 0.15)          # 先回主武器, 确保不在切枪中
		for f in 20:
			await get_tree().physics_frame
		reloading = await _hold_until(82, func(): return bool(ctrl.IsReloading), 3.0)
	print("[Play]   IsReloading=", reloading)
	_check(reloading, "按 R 后进入换弹状态")

	print("[Play] --- 5. 蹲下: Ctrl 应改变身体状态 ---")
	var crouching := await _hold_until(4194326, func(): return bool(body.IsCrouching), 3.0)
	await get_tree().create_timer(0.3).timeout
	var uncrouched: bool = body.IsCrouching
	print("[Play]   按住时 IsCrouching=", crouching, "  松开后=", uncrouched)
	_check(crouching, "按 Ctrl 后进入蹲下状态")
	_check(not uncrouched, "松开 Ctrl 后恢复站立")

	print("[Play] --- 6. 跳跃: 空格应离地 ---")
	# 必须先确认**站在地上** —— 半空中按空格不会跳, 断言会假失败。
	# 上一步换弹可能把角色推到坡道/箱子上, 落地状态不确定。
	var onFloorWait := 0
	while not body.is_on_floor() and onFloorWait < 3000:
		await get_tree().process_frame
		onFloorWait += 16
	if not body.is_on_floor():
		print("[Play]   警告: 等了 ", onFloorWait, "ms 仍未落地, 跳跃断言可能无效")
	await get_tree().process_frame

	# 跳跃同样是**边沿**敏感 + 滞空时间短。
	# 起跳后离地状态只持续零点几秒, 而 _hold_until 每帧轮询一次 ——
	# 只要有一帧错过就报假失败。改成"按下后轮询, 只要看到一次离地就算过",
	# 并且**按下期间持续观察**, 不按完再等。
	var wasAir := await _hold_until(32, func(): return not body.is_on_floor(), 1.5)
	# 跳跃要求"按下那一帧正好在地面" —— 重试前先确认落地了
	if not wasAir:
		for f in 30:
			await get_tree().physics_frame
			if body.is_on_floor():
				break
		wasAir = await _hold_until(32, func(): return not body.is_on_floor(), 1.5)
	print("[Play]   离地=", wasAir, " (起跳前在地面=", body.is_on_floor(), ")")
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

	await RunFlinchTests(body, ctrl)


# ---------------------------------------------------------------------------
#  受击减速: 配置到底有没有生效
# ---------------------------------------------------------------------------
#
#  【为什么单独测这一项 (§AZ)】
#  hit_flinch_multiplier: 0.45 / hit_flinch_time: 0.28 两个配置读得到、
#  算得出、ApplyHitFlinch 也调了 —— 但 Quake 式投影加速**只允许加**,
#  所以"压低上限"天然无效, 掉速从来没发生过 (实测 100%, 不是 45%)。
#
#  这是"配了参数但没生效"的第二次 (§AY 的 deploy_time 是第一次)。
#  两次的共同点: 链路上每一环看起来都对。
#  唯一能抓住它的是**量物理量** —— 被击中时速度是多少 m/s。
#
#  所以这一项断言的是数字, 不是"有没有调用"。
const FLINCH_HITS := 12
const FLINCH_MIN_RATIO := 0.55

func RunFlinchTests(body: Node, ctrl: Node) -> void:
	print("[Play] --- 13. 受击减速: 配置是否真的生效 ---")

	# 【先把前提变成确定的 —— 这里原来有三条不稳定因素, 上一轮实测就栽了两条】
	#  1) 玩家必须活着: 前面的步骤里机器人一直在交火, 玩家可能已经阵亡
	#     (复活倒计时 3s) —— 按 W 速度恒为 0.0 → "没跑起来, 本项跳过"。
	#  2) 玩家身上不能正挂着受击减速: 机器人一枪打中 → 基准速度变成 2.43
	#     (= 5.4 × 0.45) 而不是 5.4, 之后 12 次受击的比值 = 100% → 假失败。
	#  3) 前进方向不能顶着墙: 初始朝向改为"面向地图中心"后, 从出生点直走会撞到
	#     中央高台/掩体, 速度同样变 0。
	# 做法: 等复活 → 给 20 秒出生保护 (ApplyDamage 在保护期内直接 return,
	# 机器人打不动 → 无外部 flinch; 本测试自己调 ApplyHitFlinch 是直接调用,
	# 不经过 ApplyDamage, 不受影响) → 若当前朝向走不动, 转 90° 再试 (最多 4 个方向)。
	var t_wait := Time.get_ticks_msec()
	while Time.get_ticks_msec() - t_wait < 8000:
		var st = body.get("State")
		if st == null or int(st) == 0:      # UnitState.Alive = 0
			break
		await get_tree().physics_frame
	body.call("GrantSpawnProtection", 20.0)
	var cam: Node = ctrl.get("Camera")

	# 【W 必须一直按住, 不能测完基准就松】
	#
	# 第一版在拿到基准后 `_release(87)` —— 于是受击阶段玩家**没在跑**,
	# 量到的是 0.0 m/s (0.0%), 断言"减速会到期恢复"必然失败。
	# 那不是产品的问题, 是**测试自己没制造出前提**。
	# 量一个"相对于基准"的量, 基准条件必须在整个测量期间保持一致。
	var free := 0.0
	for attempt in 4:
		_press(87)                              # W —— 全程按住
		for i in 60:
			await get_tree().physics_frame
		free = _flatSpeed(ctrl)
		if free >= 3.0:
			break                               # 真的跑起来了, 保持按住进入受击阶段
		_release(87)
		for i in 10:
			await get_tree().physics_frame
		if cam != null:                         # 顶着东西 → 换个朝向再试
			cam.call("SetYawPitch", float(cam.get("YawDeg")) + 90.0, 0.0)
			for i in 4:
				await get_tree().physics_frame

	if free < 1.0:
		print("[Play]   !! 没跑起来 (速度 ", snappedf(free, 0.01), "), 本项跳过")
		_failures += 1
		_release(87)
		_checks += 1
		return

	# 连续施加受击 (W 仍按住)
	for i in FLINCH_HITS:
		ctrl.ApplyHitFlinch()
		for f in 5:
			await get_tree().physics_frame

	var under: float = _flatSpeed(ctrl)
	var ratio: float = under / free if free > 0.001 else 0.0
	print("[Play]   自由 ", snappedf(free, 0.01), " m/s -> 被击中 ",
	      FLINCH_HITS, " 次: ", snappedf(under, 0.01), " m/s (",
	      snappedf(ratio * 100.0, 1.0), "%)")

	# 判据: 必须**明显慢于**自由奔跑。
	# 阈值取 0.55 而不是精确的 0.45 —— 削速度是逐帧进行的, 12 次之间
	# 有间隙, 所以实际值会略高于 45%。要抓的是"完全没减速"这件事,
	# 不是"减速系数精确等于配置值"。
	_check(ratio < FLINCH_MIN_RATIO,
	       "受击后速度明显下降 (比值 " + str(snappedf(ratio, 0.01)) + " < " +
	       str(FLINCH_MIN_RATIO) + ") —— hit_flinch_multiplier 真的生效了")

	# 等它恢复 (W 仍按住)。
	# 【量恢复必须"在撞墙之前"】hit_flinch_time = 0.28s —— 最后一击之后 20 帧
	# (0.33s) 到期。上一版固定等 90 帧 (1.5s): 恢复后又以 5.4m/s 走 1.5s ≈ 8m,
	# 撞上中央高台/掩体 → 速度 0.0, 与"没恢复"长得一模一样 (实测: 受击比值
	# 39% 已经 PASS, 却在这一条 FAIL "0.0 m/s")。
	# 所以: 到期后立刻量; 若这个方向正好有障碍 (still 0), 掉头 180° 再量一次。
	var after := 0.0
	for attempt in 2:
		for i in 20:
			await get_tree().physics_frame
		after = _flatSpeed(ctrl)
		if after > free * 0.9:
			break
		_release(87)
		for i in 6:
			await get_tree().physics_frame
		if cam != null:
			cam.call("SetYawPitch", float(cam.get("YawDeg")) + 180.0, 0.0)
		_press(87)
	print("[Play]   到期后 (W 仍按住): ", snappedf(after, 0.01), " m/s (自由 ", snappedf(free, 0.01), ")")
	_check(after > free * 0.9, "减速会到期恢复 (不会永久变慢)")
	_release(87)


# 读水平速度。
#
# 【为什么走 ctrl.CurrentSpeedMps 而不是 body.get("Velocity")】
# UnitBody.Velocity 是 **C# 属性**, GDScript 的 obj.get() 读不到 ——
# 返回 Nil, 然后 "Trying to assign Nil to Vector3" 崩掉。
# PROJECT_MEMORY §8.7 / §8.31 已经踩过两次, 这是第三次。
# PlayerController 上为此公开了 CurrentSpeedMps (只读浮点)。
func _flatSpeed(ctrl: Node) -> float:
	return float(ctrl.get("CurrentSpeedMps"))


# keycode → 期望的槽号。'1'=49 '2'=50 'V'=86 'G'=71
func _slot_for_key(k: int) -> int:
	match k:
		49: return 1
		50: return 2
		86: return 3
		71: return 4
		_: return -1


# 轮询等槽号变成 want, 而不是等固定帧数 (见 §8.10 / §AC)
func _wait_slot(body_pc: Node, want: int, timeoutMs: int = 2000) -> bool:
	var waited := 0
	while waited < timeoutMs:
		await get_tree().physics_frame
		waited += 16
		if int(body_pc.get("ActiveSlot")) == want:
			return true
	return false
