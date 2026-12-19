extends Node
# [临时探针] 机器人脚步声验证。验证完由本智能体删除。
#
# 量的是**真实到达 AudioBus.OnFootstep 的事件数** (C# 侧 _probeFootstep 计数),
# 不是"代码写了"。四个场景:
#   A. 站着不动 60 秒   -> 期望 ≈ 0 (本地玩家不动)
#   B. 按住 W 移动 60 秒 -> 期望 > 0
#   C. 节流上限         -> 60 秒内不超过 12 次/秒 * 60 = 720
#   D. 纯等待 30 秒      -> 机器人自己在动, 期望 > 0 (敌人脚步声的直接证据)
#
# 注意: A/B 数的是"本地玩家 + 机器人"的**全部**脚步事件。本地玩家站着不动时
# 只数到机器人的; 所以 A 场景若 > 2 说明"静止也发声"或"机器人在动"。
# 为了把两者分开, D 场景单独量"纯等待"的机器人脚步。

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
	menu.get_node_or_null("Layout/BtnRow/StartBtn").pressed.emit()

	for i in 60:
		await get_tree().physics_frame

	var matchNode: Node = get_tree().root.find_child("Match", true, false)
	if matchNode == null:
		_failures += 1; push_error("[Footsteps] 找不到 Match"); get_tree().quit(1); return

	# 找 AudioBus (挂在 GameSession 下, 名字 "AudioBus")
	var ab: Node = null
	var gs: Node = get_tree().root.get_node_or_null("Game")
	if gs != null:
		for c in gs.get_children():
			if c.get_script() != null and str(c.get_script().resource_path).find("AudioBus") >= 0:
				ab = c; break
	if ab == null:
		ab = get_tree().root.find_child("AudioBus", true, false)
	if ab == null:
		_failures += 1; push_error("[Footsteps] 找不到 AudioBus —— 无法计数")
		get_tree().quit(1); return
	print("[Footsteps] AudioBus 已找到, 开始计数")
	var pc: Node = null
	for u in get_tree().get_nodes_in_group("units"):
		for c in u.get_children():
			if c.get_script() != null and str(c.get_script().resource_path).find("PlayerController") >= 0:
				pc = c; break
		if pc != null: break
	if pc == null:
		_failures += 1; push_error("[Footsteps] 找不到 PlayerController")
		get_tree().quit(1); return

	# ---- 场景 A: 站着不动 60 秒 ----
	var idleCount := await _measure(ab, 60.0)
	# 【必须在 _measure 刚返回时立刻取值】
	# _measure 开头会 Reset 计数, 下一个场景会把它们覆盖掉。
	# 第一版把取值写在末尾的断言里, 拿到的其实是 B 场景的值 (实测报 12 次) ——
	# 读数要在"这个场景刚跑完"的那一刻抓。
	var idleLocal := int(ab.get("ProbeFootstepLocal"))
	var idleBot := int(ab.get("ProbeFootstepBot"))
	print("[Footsteps] A. 站着不动 60s: 脚步事件 = ", idleCount,
	      "  (本地玩家 ", idleLocal, " / 机器人 ", idleBot, ")")

	# ---- 场景 B: 移动 60 秒 (按住 W) ----
	_press_key(87, true)   # W
	var moveCount := await _measure(ab, 60.0)
	_press_key(87, false)
	var moveLocal := int(ab.get("ProbeFootstepLocal"))
	var moveBot := int(ab.get("ProbeFootstepBot"))
	print("[Footsteps] B. 按住 W 移动 60s: 脚步事件 = ", moveCount,
	      "  (本地玩家 ", moveLocal, " / 机器人 ", moveBot, ")")

	# ---- 场景 D: 纯等待 90 秒 (机器人自己在动, 玩家不动) ----
	#
	# 【为什么是 90 秒而不是 30 秒 (§CE)】
	# 机器人的脚步门槛是"每走 2.2 米一步", 上面还叠了 12 次/秒的全局节流
	# (9 个机器人共享)。30 秒的窗口里经常一次都不到 —— 实测 30s = 0 次,
	# 而同一局里 60s 段能测到 19~49 次。
	# 也就是说 30 秒这条断言测的是"抽样窗口太短", 不是"接线断了"。
	# 窗口拉长到 90 秒后才有判定力。
	var robotCount := await _measure(ab, 90.0)
	var dBot := int(ab.get("ProbeFootstepBot"))
	print("[Footsteps] D. 纯等待 90s (机器人自己在动): 脚步事件 = ", robotCount,
	      "  (机器人 ", dBot, ")")

	# ---- 判定 ----
	# 【A/B 的判据必须只看"本地玩家"那一路 (§CF)】
	#
	# 原来判的是**总数**: `if idleCount > 2: 报"静止不该发声"`。
	# 而这个总数里混着 9 个机器人的脚步 —— 它们在场上巡逻、交火, 本来就该发声。
	# 实测 (按 UnitId 分流后): 玩家站着不动那 60 秒,
	#     总数 25~57 次, 其中 **本地玩家 0 次 / 机器人 33 次**。
	# 也就是说"玩家静止时不发声"这个功能**一直是好的**,
	# 报出来的失败全部来自判据把机器人的脚步算到了玩家头上。
	#
	# 分流读数靠 AudioBus 侧按 IsLocalUnit(e.UnitId) 分开的两个标量
	# (ProbeFootstepLocal / ProbeFootstepBot) —— 标量 GDScript 读得到 (§8.7)。
	if idleLocal > 2:
		_failures += 1
		push_error("[Footsteps] 玩家站着不动却发了 ", idleLocal, " 次脚步 —— 静止不该发声")
	else:
		print("[Footsteps] ✓ 玩家静止时不发声 (本地 ", idleLocal,
		      " 次; 同期机器人 ", idleBot, " 次属正常)")

	# B: 移动必须 > 0 —— 同样只看本地玩家那一路。
	# 用总数的话, 就算玩家自己不发声, 只要机器人在动也会"通过", 那就失去判定力了。
	if moveLocal <= 0:
		_failures += 1
		push_error("[Footsteps] 玩家移动 60s 却没有脚步声 —— 移动必须发声 (本地 ",
		           moveLocal, " 次)")
	else:
		print("[Footsteps] ✓ 玩家移动有脚步 (本地 ", moveLocal, " 次)")

	# C: 节流上限 12 次/秒 * 60 = 720。移动 60s 不可能超过。
	if moveCount > 720:
		_failures += 1
		push_error("[Footsteps] 60s 内 ", moveCount, " 次, 超过节流上限 720")
	else:
		print("[Footsteps] ✓ 未超节流上限 (", moveCount, " <= 720)")

	# D: 机器人应该会发出脚步。
	#
	# 【必须把三个场景的机器人脚步**加起来**判, 不能只看 D 这一格 (§CG)】
	# 实测 (test:all 那一轮): A 里机器人发了 40 次, 可 B 和 D 两格都是 0。
	# 原因不是"机器人不发声", 而是下面这条**原有设计**:
	#     bool silent = body.IsWalking || CurrentState == BotState.Engage;
	# 机器人一旦进入 Engage (交火) 就被算作"静步", 不发声。
	# 90 秒里如果 9 个机器人都在交战, D 这一格就必然是 0 —— 这是**状态随机**,
	# 不是接线断了。只看 D 一格 → 这条断言间歇性失败 (test:all 里刚好踩到)。
	#
	# 改成"三个场景加起来 > 0": 样本窗口从 90s 拉长到 210s,
	# 只要机器人有不交战的时候就会发声 —— 这才是"接线通不通"的判据。
	var botTotal := idleBot + moveBot + dBot
	if botTotal <= 0:
		_failures += 1
		push_error("[Footsteps] 210s 内没有任何机器人脚步 —— 机器人脚步声没接上")
	else:
		print("[Footsteps] ✓ 机器人有脚步 (三段合计 ", botTotal,
		      " 次: A ", idleBot, " / B ", moveBot, " / D ", dBot, ")")

	if _failures > 0:
		push_error("[Footsteps] 失败 %d 项" % _failures)
	else:
		print("[Footsteps] 脚步声探针全部通过")
	get_tree().quit(1 if _failures > 0 else 0)


# 量 secs 秒内 AudioBus.ProbeFootstepCount 的增量。先调 Reset 清零, 再逐物理帧累加读数。
func _measure(ab: Node, secs: float) -> int:
	# 【只读一次末尾值 —— 不能每帧累加 (§CE)】
	#
	# ProbeFootstepCount 是**累计计数器** (AudioBus 侧 `_probeFootstep++`, 只增不减),
	# 不是"本帧新增量"。原来这里写的是:
	#     while ...:  total += int(ab.get("ProbeFootstepCount"))
	# 也就是每物理帧都把"开局到现在的总数"再加一遍 —— 等于把同一个数字
	# 累加了几千次。实测"站着不动 60 秒"报 **57199** 次,
	# 而"按住 W 移动 60 秒"反而报 10671 次 —— 数字比真实值大了两三个数量级,
	# 而且大小关系是反的 (不动比移动多), 这本身就是"判据坏了"的信号。
	#
	# 后果不只是数字难看: 那条"站着不动应 ≈ 0"的断言因此**必然失败**,
	# 而失败原因在测试里, 不在游戏里。
	# 上一个智能体就在这上面空转了 42 分钟 —— 它一直以为是自己写的
	# 脚步声发射逻辑"每帧都在发", 于是反复去查根因, 却始终没怀疑量具。
	#
	# 正确做法: 读初值, 等够时间, 再读末值, **相减**。
	ab.call("ProbeFootstepReset")
	await get_tree().physics_frame
	var t0 := Time.get_ticks_msec()
	while Time.get_ticks_msec() - t0 < int(secs * 1000.0):
		await get_tree().physics_frame
	return int(ab.get("ProbeFootstepCount"))


func _press_key(kc: int, pressed: bool) -> void:
	var ev := InputEventKey.new()
	ev.keycode = kc
	ev.physical_keycode = kc
	ev.pressed = pressed
	Input.parse_input_event(ev)