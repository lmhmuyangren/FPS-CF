extends Node
# 团队竞技"能跑完整局"验收 (DESIGN §8.1 第 4 项)
#
# 验收要求: "团队竞技可完整跑通一局 (比分到上限或时间结束, 有胜负)"
#
# 之前只验了"装配通过", **没验它真的会结束并给出胜负**。
# 480 秒太久, 用 time_scale 加速。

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

	# 默认就是团队竞技 (第 0 项), 不用改下拉框
	menu.get_node_or_null("Layout/Panel/StartBtn").pressed.emit()

	for i in 60:
		await get_tree().physics_frame

	var matchNode: Node = get_tree().root.find_child("Match", true, false)
	if matchNode == null:
		_failures += 1; push_error("[TDMWin] 找不到 Match"); get_tree().quit(1); return

	var mode: Node = null
	for c in matchNode.get_children():
		if c.get("ModeId") == "team_deathmatch":
			mode = c; break
	if mode == null:
		_failures += 1; push_error("[TDMWin] 找不到 TeamDeathmatch 实例")
		get_tree().quit(1); return

	# 比分走 ScoreOf(Team) —— MatchMode 没有 ScoreRed/ScoreBlue 属性,
	# 真正的数据源是 RuntimeState.Scores[0..1] (Team.Red=0, Team.Blue=1)。
	print("[TDMWin] 初始: MatchOver=", mode.get("MatchOver"),
	      " 比分=", mode.call("ScoreOf", 0), "/", mode.call("ScoreOf", 1))

	# 加速跑, 观察 90 秒真实时间
	Engine.time_scale = 12.0
	var t0 := Time.get_ticks_msec()
	var over := false
	var nextSample := 0
	var gs: Node = get_tree().root.get_node_or_null("Game")
	while Time.get_ticks_msec() - t0 < 90000:
		await get_tree().process_frame
		if bool(mode.get("MatchOver")):
			over = true
			break
		# 每 10 秒真实时间采一次: 比分与剩余时间到底动不动
		var el := Time.get_ticks_msec() - t0
		if el >= nextSample:
			nextSample = el + 10000
			var remain: Variant = null
			if gs != null and gs.get("State") != null:
				remain = gs.get("State").get("MatchTimeRemaining")
			var hpSum := 0.0
			var lowest := 999.0
			var hurt := 0
			var magTotal := 0
			for u in get_tree().get_nodes_in_group("units"):
				var hp: float = float(u.get("Health"))
				hpSum += hp
				if hp < lowest: lowest = hp
				if hp < 100.0: hurt += 1
				# 机器人武器的弹匣: 找子节点里的 WeaponInstance
				for c in u.get_children():
					if c.get("OwnerUnitId") != null and c.get("MagAmmo") != null:
						magTotal += int(c.get("MagAmmo"))
			print("[TDMWin]   ", el / 1000, "s: 比分 ",
				mode.call("ScoreOf", 0), "/", mode.call("ScoreOf", 1),
				"  血量合计=", snappedf(hpSum, 1.0),
				"  最低血量=", snappedf(lowest, 1.0),
				"  受伤单位=", hurt, "/", get_tree().get_nodes_in_group("units").size(),
				"  弹匣总剩余=", magTotal)
	Engine.time_scale = 1.0

	var elapsed := (Time.get_ticks_msec() - t0) / 1000.0
	print("[TDMWin] 观察 ", elapsed, "s 后: MatchOver=", over,
	      " 比分=", mode.call("ScoreOf", 0), "/", mode.call("ScoreOf", 1))

	if not over:
		# 90 秒真实时间 @12x = 1080 秒游戏时间, 远超 480 秒上限 —— 还没结束就是 bug
		_failures += 1
		push_error("[TDMWin] 加速 12 倍跑了 90 秒 (= 1080 秒游戏时间) 仍未结束 —— 对局不会收尾")
	else:
		print("[TDMWin] 对局正常收尾")

	if _failures > 0:
		push_error("[TDMWin] 失败 %d 项" % _failures)
	else:
		print("[TDMWin] 团队竞技完整对局验收通过")
	get_tree().quit(1 if _failures > 0 else 0)
