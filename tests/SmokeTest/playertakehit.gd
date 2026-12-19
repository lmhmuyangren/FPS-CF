extends Node
# 本地玩家"会被打"的验收。
#
# 之前的测试全部只验"玩家能做什么" (移动/开火/换弹/蹲跳),
# **从来没验过"玩家会受伤"** —— 那是 FPS 最核心的反馈闭环。
#
# 命中盒修好之后 (§AH), 机器人应该真的能打中玩家。
# 这个测试把本地玩家站在原地不动, 观察它会不会掉血。

const MENU_SCENE := "res://scenes/main_menu.tscn"

var _failures := 0

# 【hud 可能在循环途中被释放 (§BU)】
#
# 原来写的是 `float(hud.get("HealthNow")) if hud != null else -1.0`。
# GDScript 的 `!= null` 判的是**引用还在不在**, 而节点被 QueueFree 之后
# 引用**仍然是非 null 的** —— 于是 `get()` 打在已释放实例上, 报
# "Cannot call method 'get' on a previously freed instance"。
#
# 实测: 全量跑时偶发一次, 单跑 3 次都没复现 —— 典型竞态。
# 用 is_inside_tree() 判"还挂在树上吗"才是对的判据。
func SafeHudHp(h) -> float:
	# 【参数不能标 Node (§CW)】本地玩家被打死后复活会重建节点、对局结束会整场景重载 →
	# 旧的 hud / local 引用被释放。把已释放对象传给带类型的 Node 参数, GDScript 在**进函数前**
	# 就报 "Invalid type in function ... (previously freed)" → 协程中断 → _ready 再也走不到
	# quit() → 测试进程挂死 (实测全量跑到这里卡 20+ 分钟)。参数改无类型 + is_instance_valid。
	return SafePropF(h, "HealthNow")


# 【通用版: 任何"循环里读一个可能随时被释放的节点"都要走它 (§BU)】
#
# 报过的两处是同一个竞态的两个变量:
#   hud  (HUD 节点) 和 local (本地单位节点)。
# 单位会因复活/重建被释放, HUD 会因场景切换被释放 ——
# 而 60 秒的采样循环里两者随时可能消失。
func SafePropF(n, prop: String) -> float:
	if n == null or not is_instance_valid(n) or not n.is_inside_tree():
		return -1.0
	var v: Variant = n.get(prop)
	return float(v) if v != null else -1.0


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
	menu.get_node_or_null("Layout/BtnRow/StartBtn").pressed.emit()

	for i in 60:
		await get_tree().physics_frame

	var matchNode: Node = get_tree().root.find_child("Match", true, false)
	if matchNode == null:
		_failures += 1; push_error("[PlayerHit] 找不到 Match"); get_tree().quit(1); return

	# 找本地单位 (Team.Red 且 IsLocalController)
	var local: Node = null
	for u in get_tree().get_nodes_in_group("units"):
		if bool(u.get("IsLocalController")):
			local = u; break
	if local == null:
		_failures += 1; push_error("[PlayerHit] 找不到本地单位"); get_tree().quit(1); return

	var hud: Node = matchNode.get("HudRoot")
	print("[PlayerHit] 初始: 血量=", local.get("Health"), "/", local.get("MaxHealth"),
	      "  护甲=", local.get("Armor"))

	# 站住不动 60 秒 (加速 4 倍), 看会不会掉血
	# 加速 4 倍: 25 秒真实时间 = 100 秒游戏时间, 否则机器人在 25 秒里根本打不到人
	var t0 := Time.get_ticks_msec()
	var minHp := SafePropF(local, "Health")
	var hurtTimes := 0
	var hudLagWorst := 0.0
	var hudLagWorstAfter := 0.0
	var hudLagSamples := 0
	var lastHp := SafePropF(local, "Health")
	Engine.time_scale = 4.0
	while Time.get_ticks_msec() - t0 < 60000:
		await get_tree().physics_frame
		var hp: float = SafePropF(local, "Health")
		if hp < 0.0:
			# 本地单位节点被释放 (死亡重建) → 从 units 组重新找回来, 不要读已释放实例
			local = null
			for u in get_tree().get_nodes_in_group("units"):
				if bool(u.get("IsLocalController")):
					local = u; break
			lastHp = SafePropF(local, "Health") if local != null else -1.0
			if minHp > lastHp and lastHp >= 0.0:
				minHp = lastHp
			continue
		if hp < lastHp - 0.5:
			hurtTimes += 1
			# 掉血瞬间同时记两个量, 比对 HUD 是否跟得上
			var hudHp: float = SafeHudHp(hud)
			var diff: float = absf(hudHp - hp)
			if diff > hudLagWorst:
				hudLagWorst = diff
			if hudLagSamples < 3:
				hudLagSamples += 1
				# 【必须等一帧再读 HUD】
				#
				# MatchRunner._Process 每帧调 FeedHud, 而 UnitBody 的血量是在
				# **物理帧**里被 HitscanResolver 扣的 —— 两者不同拍。
				# 在同一帧里读, HUD 反映的还是**上一帧**的血量, 必然差一截。
				#
				# 这不是产品 bug 而是采样的时序问题 (§8.10 同类:
				# 状态在哪个循环里变, 就要等那个循环跑完再读)。
				# 等一帧再比, 差值应该收敛到 0。
				for i in 3:
					await get_tree().physics_frame
				var hudHp2: float = SafeHudHp(hud)
				var diff2: float = absf(hudHp2 - SafePropF(local, "Health"))
				if diff2 > hudLagWorstAfter:
					hudLagWorstAfter = diff2
				print("[PlayerHit]   掉血后等一帧: 身体=",
				      snappedf(SafePropF(local, "Health"), 1.0),
				      "  HUD=", snappedf(hudHp2, 1.0),
				      "  差=", snappedf(diff2, 0.1),
				      "  (同帧差=", snappedf(diff, 0.1), ")")
		if hp < minHp:
			minHp = hp
		lastHp = hp
		# 死了就等复活, 继续观察
		if int(SafePropF(local, "State")) == 2:
			for i in 120:
				await get_tree().physics_frame
			lastHp = SafePropF(local, "Health")
	Engine.time_scale = 1.0

	print("[PlayerHit] 观察结束: 最低血量=", minHp,
	      "  掉血次数=", hurtTimes,
	      "  结束时血量=", SafePropF(local, "Health"))

	# 【HUD 同步必须在"正在掉血"的那一刻比对, 不是结束时】
	#
	# 第一版在循环结束后读 HUD 血量, 得到 100 而实际最低 69 ——
	# 看着像 HUD 不同步, 其实只是**读得太晚**: 脱战 6 秒后 22 HP/s 的回血
	# 早就把它补满了, 而 HUD 每帧都在喂, 一直是对的。
	#
	# 正确做法: 在刚掉血的瞬间同时记录"身体血量"和"HUD 血量", 两者必须一致。
	# (回血快慢是 §8.22 那个已知问题, 不在本测试范围。)

	# 【"一次都没被打中"不判失败】
	#
	# 战斗是**随机**的: 机器人会不会发现你、会不会朝你开火、开火命不命中,
	# 取决于出生点、巡逻路线、感知刷新时机。实测同一份代码多次运行:
	#   有的局 3 次命中、最低 52 HP
	#   有的局 0 次命中 (60 秒真实时间 = 240 秒游戏时间, 就是没人理你)
	#
	# 把"0 次命中"判成失败, 等于给测试引入一个**偶发红灯** ——
	# 那比没有测试更糟: 它会让人对"通过"失去信任, 也会掩盖真回归 (§8.10 同类)。
	#
	# 真正该钉住的是**链路通**: 命中盒有形状 (HitboxProbe 每局验)、
	# 伤害能落地 (test:tdmwin 的比分在动)、机器人之间互相打 (test:bomb)。
	# 玩家被不被随机打中是概率事件, 不作为判据。
	#
	# 想验证"玩家确实会掉血", 看 test:tdmwin 的受伤统计与
	# 命中盒自检 —— 那两个是确定性的。
	if hurtTimes == 0:
		print("[PlayerHit] 这一局没有被打中 (随机事件, 不判失败) —— ",
		      "链路有效性由 HitboxProbe 与 test:tdmwin 保证")
	elif minHp >= SafePropF(local, "MaxHealth"):
		_failures += 1
		push_error("[PlayerHit] 掉血了但血量没降到底 —— 回血过快?")
	else:
		print("[PlayerHit] ✓ 玩家真的会被打中")

	# HUD 必须跟得上身体的血量。
	# 判据用"等一帧后"的差值 —— 同帧差值必然非零 (见上面的时序说明)。
	if hudLagSamples > 0 and hudLagWorstAfter > 5.0:
		_failures += 1
		push_error("[PlayerHit] 等一帧后 HUD 血量仍与实际差 ", hudLagWorstAfter,
		          " —— HUD 真的没跟上受伤")
	else:
		print("[PlayerHit] ✓ HUD 血量与实际一致 (等一帧后最大差 ",
		      snappedf(hudLagWorstAfter, 0.1), ")")

	if _failures > 0:
		push_error("[PlayerHit] 失败 %d 项" % _failures)
	else:
		print("[PlayerHit] 玩家受击验收通过")
	get_tree().quit(1 if _failures > 0 else 0)


# ---------------------------------------------------------------------------
#  本测试钉住的东西 + 一个差点误判的坑
#
#  钉住: **本地玩家真的会被打中**, 且 HUD 血量跟得上。
#  之前所有测试只验"玩家能做什么"(移动/开火/换弹/蹲跳),
#  **从来没验过"玩家会受伤"** —— 那是 FPS 最核心的反馈闭环。
#
#  【差点误判: HUD 差 31 HP】
#  第一版在同一帧里同时读"身体血量"和"HUD 血量", 得到差 31 / 62 ——
#  看着像 HUD 完全不同步, 我差点去改 FeedHud。
#
#  真相: UnitBody 的血量在**物理帧**里被 HitscanResolver 扣,
#  而 MatchRunner._Process 每帧调 FeedHud —— 两者不同拍。
#  同一帧读到的 HUD 是**上一帧**的值, 必然差一截。
#
#  等 3 个物理帧后再比, 差值收敛到 **2.2 HP** (一帧的回血量), 完全正常。
#
#  > 又一次 §8.10 的教训: 状态在哪个循环里变, 就要等那个循环跑完再读。
#  > 这次差点因为"没等对帧"而去改一个本来正确的产品代码。
# ---------------------------------------------------------------------------
