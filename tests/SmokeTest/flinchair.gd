extends Node
# §CA 验收: 受击减速在**空中**到底有没有生效。
#
# 【为什么要单测这一条】
# §AZ 修好了"地面受击不减速" (原来只压低上限, addSpeed 变负数就进不去分支)。
# 但修完只覆盖了**地面加速分支**。读代码可见:
#   · 地面 + 有输入  -> 有 flinch 削减 (PlayerController.cs:752)
#   · 地面 + 松键    -> 走摩擦分支, 没有 flinch (无害, 摩擦本来就在减速)
#   · **空中**        -> 完全没有 flinch
#
# 空中没有受击减速是**竞技硬伤**: 玩家中弹时跳一下就能完全免减速,
# 于是"跳跃"变成一个严格占优的操作 —— 这不是手感偏好问题, 是机制漏洞。
#
# 【判据必须是量出来的】
# 本项目已反复证明"代码写了"不等于"生效" (§AY/§AZ/§BJ/§BD/§BX/§BZ)。
# 所以这里直接量 m/s:
#   对照组: 地面被击中 -> 速度应该明显下降
#   实验组: 空中被击中 -> 速度**也应该**下降
# 两组用同一个注入函数, 唯一变量是"脚在不在地上"。
#
# 【注意】GDScript 读不到 C# 集合, 但 CurrentSpeedMps 是标量, 读得到 (§8.7)。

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

	var ctrl: Node = FindCtrl()
	if ctrl == null:
		push_error("[FlinchAir] 找不到 PlayerController"); get_tree().quit(1); return

	# 出生保护 20 秒: 跑动途中被机器人打中会给基准速度乘上 0.45 (2.43 m/s),
	# 两组试验的"受击前"基线就都不可信了。本测试的受击用 ApplyHitFlinch 直接调用,
	# 不经过 ApplyDamage, 不受保护期影响。
	for u in get_tree().get_nodes_in_group("units"):
		if bool(u.get("IsLocalController")):
			u.call("GrantSpawnProtection", 20.0)
			break

	# ---- 对照组: 地面 ----
	await RunTrial(ctrl, false)
	# ---- 实验组: 空中 ----
	await RunTrial(ctrl, true)

	if _failures == 0:
		print("[FlinchAir] ✓ 两组都按预期")
		get_tree().quit(0)
	else:
		push_error("[FlinchAir] ", _failures, " 项未通过")
		get_tree().quit(1)

# ======================================================================

func FindCtrl() -> Node:
	# 注意: **不能**用 find_children("*", "PlayerController", ...) ——
	# GDScript 的类名过滤对 C# 类型不成立 (C# 类型注册进 Godot 的方式与
	# GDScript 不同), 实测恒返回空, 表现为"找不到 PlayerController"。
	# weapons.gd 用的是"遍历 units 组按**节点名**找", 那条路是验证过能work的。
	for u in get_tree().get_nodes_in_group("units"):
		for c in u.get_children():
			if c.name == "PlayerController":
				return c
	return null

# 跑一次试验: 先让玩家往前跑稳定, 然后施加受击, 量速度掉多少。
# jump=true 时在施加受击前先跳起来。
func RunTrial(ctrl: Node, jump: bool) -> void:
	var label := "空中" if jump else "地面"
	var cam: Node = ctrl.get("Camera")

	# 1. 按住前进, 跑到稳定速度。
	# 【先找一个能跑满速的方向 —— 原来默认朝出生朝向直跑】
	#
	# 初始朝向改为"面向地图中心"后 (ISSUES_LOG §CR), 从出生点直跑 40 帧就会
	# 撞上中央高台/掩体: 空中组基线速度掉到 2.96 m/s (实测), 触发
	# "基线速度只有 2.96 (应接近 5.4) —— 这一格无效" 的失败。
	# 做法: 跑不满速 (>= 4.5) 就松手转 90° 再试 (最多 4 个方向)。
	var before := 0.0
	for attempt in 4:
		Input.action_press("move_forward")
		for i in 40:
			await get_tree().physics_frame
		before = SafeF(ctrl, "CurrentSpeedMps")
		if before >= 4.5:
			break
		Input.action_release("move_forward")
		for i in 8:
			await get_tree().physics_frame
		if cam != null:
			cam.call("SetYawPitch", float(cam.get("YawDeg")) + 90.0, 0.0)
			for i in 4:
				await get_tree().physics_frame

	if before <= 0.1:
		push_error("[FlinchAir] ", label, " 组: 跑不起来 (速度 ", before, ") —— 试验无效")
		_failures += 1
		Input.action_release("move_forward")
		return

	# 2. 需要的话跳起来 —— **必须确认真的离地了**
	#
	# 【第一版这里是竞态, 实测翻过车】
	# 原来只是 action_press("jump") + 等一帧就往下走。于是:
	#   · 有时还在地上 (跳跃还没生效) —— 那测的其实是地面组
	#   · 有时已经落地 (受击窗口 0.28s, 跳跃滞空过去了) —— 同样测的是地面
	# 实测证据: 空中组某次跑出 "受击前 **2.43** m/s" (地面组是 5.40),
	# 说明那时人已经落地了 —— 于是断言报"空中没减速", 而**真实原因是试验没测到空中**。
	#
	# 判据不能是"我按了跳", 必须是"脚确实不在地上"。
	if jump:
		Input.action_press("jump")
		await get_tree().physics_frame
		Input.action_release("jump")

		var body: Node = null
		for u in get_tree().get_nodes_in_group("units"):
			if bool(u.get("IsLocalController")):
				body = u; break

		var airborne := false
		if body != null:
			# 等它真的离地 (最多 20 帧), 并且起跳后速度已经稳定下来
			for i in 20:
				if not bool(body.is_on_floor()):
					airborne = true
					break
				await get_tree().physics_frame

		if not airborne:
			push_error("[FlinchAir] 空中组: 玩家没离地 —— 试验无效 (不能当成'空中不减速')")
			_failures += 1
			Input.action_release("move_forward")
			return

	# 3. 施加受击
	ctrl.ApplyHitFlinch()

	# 4. 立刻读速度 (受击窗口 0.28s, 要在这期间读)
	await get_tree().physics_frame
	await get_tree().physics_frame
	var after := SafeF(ctrl, "CurrentSpeedMps")

	var ratio: float = 0.0
	if before > 0.0:
		ratio = after / before
	print("[FlinchAir] ", label, " 组: 受击前 ", snapped(before, 0.01),
	      " m/s -> 受击后 ", snapped(after, 0.01),
	      " m/s  (比值 ", snapped(ratio, 0.01), ")")

	# 起跳后基线速度应该仍然接近 speed_run (5.4)。
	# 明显偏低 (例如 2.4) 说明测的时候人已经落地或在减速, 这一格不可信 ——
	# 上面那条"没减速"的断言就会是**试验假象**而不是产品缺陷。
	if jump and before < 4.0:
		push_error("[FlinchAir] 空中组: 基线速度只有 ", snapped(before, 0.01),
		           " m/s (应接近 5.4) —— 这一格无效, 别把它当成'空中不减速'的证据")
		_failures += 1
		Input.action_release("move_forward")
		return

	if ratio > 0.95:
		push_error("[FlinchAir] ", label, " 组: 受击几乎没减速 (", snapped(ratio, 0.01),
		           ") —— hit_flinch_multiplier 没生效")
		_failures += 1

	Input.action_release("move_forward")
	for i in 30:
		await get_tree().physics_frame

func SafeF(n: Node, prop: String) -> float:
	if n == null or not is_instance_valid(n) or not n.is_inside_tree():
		return -1.0
	var v: Variant = n.get(prop)
	return float(v) if v != null else -1.0