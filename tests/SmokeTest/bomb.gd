extends Node
# 临时: 爆破模式**阶段推进**验证。
#
# 坑 (踩过): 这个循环里 await process_frame 会跑几千次/秒, 但 Godot 的
# **物理帧**是固定 60Hz —— 200 次 await 只等于 3 个物理帧, 12 秒的 PreRound
# 根本走不完, 会误报"阶段机卡住"。必须按**真实时间**等, 不是按帧数。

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

	var modeOpt: OptionButton = menu.get_node_or_null("Layout/Panel/Margin/VBox/ModeRow/ModeOpt")
	if modeOpt == null:
		push_error("[Bomb] 找不到 ModeOpt"); get_tree().quit(1); return
	if modeOpt.get_item_count() >= 2:
		modeOpt.select(1)
	await get_tree().process_frame
	menu.get_node_or_null("Layout/Panel/StartBtn").pressed.emit()
	for i in 10:
		await get_tree().process_frame

	var matchNode: Node = get_tree().root.find_child("Match", true, false)
	if matchNode == null:
		push_error("[Bomb] 找不到 Match"); get_tree().quit(1); return

	var demo: Node = null
	for c in matchNode.get_children():
		if c.get("ModeId") == "demolition":
			demo = c; break
	if demo == null:
		push_error("[Bomb] 找不到 Demolition 实例")
		get_tree().quit(1); return

	print("[Bomb] 初始 Phase=", demo.get("Phase"), " 回合=", demo.get("CurrentRound"))
	if demo.get("Phase") != 0:
		_failures += 1; push_error("[Bomb] 初始阶段不是 PreRound(0)")

	# 加速 8 倍: PreRound 12s → 约 1.5s 真实时间
	Engine.time_scale = 8.0
	var seen := {}
	var t0 := Time.get_ticks_msec()
	while Time.get_ticks_msec() - t0 < 6000:      # 最多等 6 秒真实时间
		await get_tree().process_frame
		var p: int = demo.get("Phase")
		if not seen.has(p):
			seen[p] = true
			print("[Bomb] 进入阶段 ", p, " @", Time.get_ticks_msec() - t0, "ms")
		if seen.has(1):
			break
	Engine.time_scale = 1.0

	print("[Bomb] 观察到的阶段: ", seen.keys())
	if not seen.has(1):
		_failures += 1
		push_error("[Bomb] PreRound 没有自动流转到 Live")
	else:
		print("[Bomb] 阶段机推进正常 (PreRound → Live)")

	# ---- C4 状态改由 C# 侧自检报告 (ProbeBombState) ----
	# 不在这里验: RuntimeState 不是 Godot 对象 (sealed class, 不继承 Node),
	# GDScript 的 obj.get("Prop") 只认 Godot 属性系统, 读 C# 自动属性一律 null。
	# 之前在这里写检查, 报出来的 "State 为 null" 是**测试写法的假象**。
	# 正确位置: MatchRunner.ProbeBombState(), 看 [Match][自检] 那行里的 "C4→..."。

	if _failures > 0:
		push_error("[Bomb] 失败 %d 项" % _failures)
	else:
		print("[Bomb] 爆破阶段推进验证通过")
	get_tree().quit(1 if _failures > 0 else 0)
