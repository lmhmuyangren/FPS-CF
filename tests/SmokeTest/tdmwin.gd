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
	menu.get_node_or_null("Layout/BtnRow/StartBtn").pressed.emit()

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

	# 队伍人数必须相等 (红队 = 1 玩家 + 4 机器人 = 5, 蓝队 = 5 机器人)
	# 原来蓝队写的是 PlayersPerTeam + BotPerTeam = 9, 凭空多 4 个人 (§AH 遗留)
	var redN := 0
	var blueN := 0
	for u in get_tree().get_nodes_in_group("units"):
		# Team 枚举: None=0, Red=1, Blue=2  —— **不是 0/1**, 别搞错
		var t: int = int(u.get("Team"))
		if t == 1: redN += 1
		elif t == 2: blueN += 1
	print("[TDMWin] 队伍人数: 红=", redN, " 蓝=", blueN)
	if redN != blueN:
		_failures += 1
		push_error("[TDMWin] 两队人数不等: 红=", redN, " 蓝=", blueN)
	else:
		print("[TDMWin] ✓ 两队人数相等")

	# 加速跑, 观察 90 秒真实时间
	Engine.time_scale = 12.0
	var t0 := Time.get_ticks_msec()
	var over := false
	var nextSample := 0
	var gs: Node = get_tree().root.get_node_or_null("Game")
	# 交火强度的累计量 —— 用来抓"一整场没人开枪" (§AS)。
	var everHurt := 0
	var maxHurtAtOnce := 0
	var killsSeen := 0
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
			# 累计: 整场**有没有**出现过交火
			everHurt = maxi(everHurt, hurt)
			maxHurtAtOnce = maxi(maxHurtAtOnce, hurt)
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

	# ------------------------------------------------------------------
	#  3. **这一场必须真的在打仗** (§AS 加的)
	#
	#  【为什么需要这条】本测试原来只断言"两队人数相等"和"对局会收尾"。
	#  而这两条在"机器人根本不互相开火"的情况下**都是绿的** ——
	#  实测过: 10 个单位打了 40 秒, 日志里一直打着 "比分 0/0 受伤单位=0/10",
	#  而测试判它通过。根因是机器人弹道起点被放在了**敌人身上** (§AS),
	#  修完击杀从 1 涨到 9。
	#
	#  【这条为什么最终只是"信息", 不是断言 —— 14 次实测的结论】
	#
	#  弹道正常时, 全场比分合计的分布 (14 次采样):
	#      0 / 1 / 2 / 2 / 2 / 3 / 3 / 4 / 4 / 5 / 5 / 6 / 6 / (2 次未采到)
	#  弹道起点错时 (把修复回退) 的分布 (6 次):
	#      0 / 0 / 0 / 1 / 1 / 2
	#
	#  **两个分布完全重叠** —— 好代码能出 0, 坏代码能出 2。
	#  所以任何阈值都做不到既不误报又不漏报:
	#    · 阈值 2 当失败 → 好代码约 1/7 误报 (实测抓到了, 见下方注释)
	#    · 阈值 0 当失败 → 好代码照样能出 0, 仍然误报
	#
	#  这不是"阈值没调好", 是**量本身选错了**:
	#  单局比分是随机量, 而"弹道对不对"是个确定性事实。
	#  用随机量去判确定性事实, 调多久都调不出来。
	#
	#  真正能判它的是**确定性的探针**: 直接量"开火时弹道起点在哪"
	#  (§AS 就是这么抓到的 —— 起点在敌人身上)。那个量与运气无关。
	#
	#  所以这里只**报数**, 不判失败:
	#    · 报出来是为了让人看见"这一场打起来了没有";
	#    · 判失败交给确定性探针, 不交给这条。
	var scoreTotal: int = int(mode.call("ScoreOf", 0)) + int(mode.call("ScoreOf", 1))
	print("[TDMWin] 交火统计: 比分合计 ", scoreTotal,
	      " (受伤峰值 ", maxHurtAtOnce, "/10) " +
	      "—— 单局比分是随机量 (正常分布 0~6), 不作为判据; " +
	      "弹道正确性由探针直接量弹道起点 (§AS)")

	# ------------------------------------------------------------------
	#  4. **弹道起点必须在射手身上** (§AX: 这条才是真判据)
	#
	#  上一条用比分, 抓获率不行 (好 0~6 / 坏 0~2, 分布重叠)。
	#  这一条改用 TrajectoryProbe 的**几何量**: 每个机器人真实开火的
	#  射线起点, 与它开火那一刻的眼睛位置比。
	#
	#  实测抓获率: 坏代码 2/2 全抓 (9/9 个机器人, 最坏偏差 52.8m / 53.7m);
	#  好代码 3/3 全过 (偏差 0.00m)。
	#  这达到了 §AW 定的标准 (好 >=10 次全过、坏 >=5 次全抓) 的量级 ——
	#  因为它是**确定性量**, 不需要靠采样次数堆置信度。
	#
	#  判据: 探针报的 BotsWithBadOrigin 必须为 0。
	#  注意"没量到"不算通过 —— 那要单独报 (TrajectoryProbe 内部已处理:
	#  measured == 0 时打"未验证", 且不会打 0 偏差)。
	# ------------------------------------------------------------------
	var trajHost: Node = get_tree().root.find_child("Match", true, false)
	var traj: Node = null
	if trajHost != null:
		traj = trajHost.get_node_or_null("TrajectoryProbe")
	if traj == null:
		_failures += 1
		push_error("[TDMWin] 找不到 TrajectoryProbe —— 弹道自检没接上")
	else:
		var bad: int = int(traj.get("BotsWithBadOrigin"))
		var checkedN: int = int(traj.get("BotsChecked"))
		if bad < 0:
			# -1 = 探针还没跑完。不是通过, 是"没数据"。
			push_error("[TDMWin] TrajectoryProbe 还没跑出结果 —— 弹道未验证")
			_failures += 1
		elif bad > 0:
			_failures += 1
			push_error("[TDMWin] **弹道起点不在射手身上**: " + str(bad) + "/" + str(checkedN) +
			           " 个机器人偏差超限 (最坏 " + str(snappedf(float(traj.get("WorstOriginOffsetM")), 0.1)) +
			           "m) —— 子弹从敌人身上出发, 打不中人 (§AS)")
		else:
			print("[TDMWin] ✓ 弹道起点正确: ", checkedN, " 个机器人全部在自身 (最大偏差 ",
			      snappedf(float(traj.get("WorstOriginOffsetM")), 0.01), "m)")

	if _failures > 0:
		push_error("[TDMWin] 失败 %d 项" % _failures)
	else:
		print("[TDMWin] 团队竞技完整对局验收通过")
	get_tree().quit(1 if _failures > 0 else 0)


# ---------------------------------------------------------------------------
#  本测试钉住的两条不变量
#
#  1. **两队人数必须相等** (§AI1)
#     原来蓝队写的是 PlayersPerTeam + BotPerTeam = 9, 红队只有 5,
#     比分 0:7 单方面碾压。这条断言当场抓住了我自己的 off-by-one
#     (第一版修复写成 BotPerTeam, 变成 5v4)。
#
#  2. **对局必须会收尾** (MatchOver 变 true)
#     加速 12 倍跑 90 秒真实时间 = 1080 秒游戏时间, 远超 480 秒上限。
#
#  不断言比分 —— 比分受命中率/走位/随机性影响, 每局都不同。
#  要验"战斗真的在发生", 看 test:feedback 与 C# 侧的战斗采样。
# ---------------------------------------------------------------------------
