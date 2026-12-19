extends Node
# §CY 第二局回归 (QA_TODO #2, P0): 事件总线残留订阅
# 复现路径: 第一局结束后 4 秒 ReloadCurrentScene → 第二局;
# 第二局再结束 → 已释放的旧 HudRoot 的 MatchEnd 订阅抛 ObjectDisposedException →
# 新 HudRoot 横幅不显示、OnMatchEnd 被跳过 (不重开) → 卡死在已结束的对局。
# 本测试: 开局 → 立刻重载一次 (等价于第一局自动重开) → 第二局加速打到结束 →
#   断言 ① 结算横幅出现 (MatchResultHeadline 非空) ② 4 秒左右自动重载出下一局。

const MENU_SCENE := "res://scenes/main_menu.tscn"
var _failures := 0

func _ready() -> void:
	await get_tree().process_frame
	var menuRes: Resource = load(MENU_SCENE)
	if menuRes == null:
		push_error("[Rematch] 加载主菜单失败"); get_tree().quit(1); return
	var menu: Node = menuRes.instantiate()
	get_tree().root.add_child(menu)
	get_tree().current_scene = menu
	await get_tree().process_frame
	await get_tree().process_frame
	var startBtn: Button = menu.get_node_or_null("Layout/BtnRow/StartBtn")
	if startBtn == null:
		push_error("[Rematch] 找不到 StartBtn"); get_tree().quit(1); return
	startBtn.pressed.emit()
	for i in 60:
		await get_tree().physics_frame
	var matchA: Node = get_tree().current_scene
	if matchA == null or matchA.name != "Match":
		push_error("[Rematch] 没切到 Match"); get_tree().quit(1); return
	for i in 120:
		if bool(matchA.get("SelfCheckRan")):
			break
		await get_tree().physics_frame
	var idA: int = matchA.get_instance_id()
	var hudA: Variant = matchA.get("HudRoot")
	print("[Rematch] 第一局就绪 SelfCheckRan=", matchA.get("SelfCheckRan"), " HUD=", hudA)

	# 模拟第一局结束后的自动重开 (OnMatchEnd 的 4 秒定时器里调的就是 reload_current_scene)
	get_tree().reload_current_scene()
	for i in 240:
		await get_tree().physics_frame
		var cur: Node = get_tree().current_scene
		if cur != null and cur.get_instance_id() != idA and cur.name == "Match":
			break
	var matchB: Node = get_tree().current_scene
	if matchB == null or matchB.get_instance_id() == idA or matchB.name != "Match":
		push_error("[Rematch] 重载后没有新的 Match 场景"); get_tree().quit(1); return
	var hudAFreed: bool = not is_instance_valid(hudA)
	print("[Rematch] 重载后新 Match 就绪; 旧 HUD 已释放=", hudAFreed)
	if not hudAFreed:
		_failures += 1
		push_error("[Rematch] 旧 HUD 还活着 (场景没重载?)")
	hudA = null
	for i in 120:
		if bool(matchB.get("SelfCheckRan")):
			break
		await get_tree().physics_frame

	# 找第二局的 TeamDeathmatch 模式节点并加速打到结束
	var mode: Node = null
	for c in matchB.get_children():
		if c.get("ModeId") == "team_deathmatch":
			mode = c; break
	if mode == null:
		push_error("[Rematch] 第二局找不到 TeamDeathmatch"); get_tree().quit(1); return
	Engine.time_scale = 12.0
	var t0 := Time.get_ticks_msec()
	while Time.get_ticks_msec() - t0 < 90000 and not bool(mode.get("MatchOver")):
		await get_tree().physics_frame
	var over: bool = bool(mode.get("MatchOver")) if is_instance_valid(mode) else false
	Engine.time_scale = 1.0
	print("[Rematch] 第二局 MatchOver=", over, " 用时=", Time.get_ticks_msec() - t0, "ms")
	if not over:
		push_error("[Rematch] 第二局 90 秒内没结束"); get_tree().quit(1); return

	# 结算横幅: 旧订阅者抛异常时, 本局 HudRoot.ShowMatchResult 根本不会被调到
	for i in 30:
		await get_tree().process_frame
	var hudB: Node = matchB.get("HudRoot")
	var headline := ""
	if hudB != null and is_instance_valid(hudB):
		var v: Variant = hudB.get("MatchResultHeadline")
		if v != null:
			headline = str(v)
	print("[Rematch] 第二局结算横幅标题=", headline)
	if headline == "":
		_failures += 1
		push_error("[Rematch] 第二局结束没有结算横幅 —— 事件总线残留订阅者的异常中断了 Publish (QA #2)")

	# 4 秒后自动重载出第三局 (OnMatchEnd 回调必须被执行到)
	var idB: int = matchB.get_instance_id()
	var t1 := Time.get_ticks_msec()
	var reloaded := false
	while Time.get_ticks_msec() - t1 < 10000:
		await get_tree().process_frame
		var cur2: Node = get_tree().current_scene
		if cur2 != null and cur2.get_instance_id() != idB and cur2.name == "Match":
			reloaded = true; break
	print("[Rematch] 结算后自动重开=", reloaded, " 用时=", Time.get_ticks_msec() - t1, "ms")
	if not reloaded:
		_failures += 1
		push_error("[Rematch] 结算后没有自动重开 (OnMatchEnd 没跑或被跳过)")

	if _failures > 0:
		push_error("[Rematch] 重开回归失败 %d 项" % _failures)
	else:
		print("[Rematch] 第二局结算+自动重开回归通过")
	get_tree().quit(1 if _failures > 0 else 0)
