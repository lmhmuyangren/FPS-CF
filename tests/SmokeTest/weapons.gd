extends Node
# 武器系统验收测试 (DESIGN §8.1 第 9 项)
#
# 验收要求: "4 把主武器 + 2 把副武器 + 2 把近战 + 2 种投掷物可切换使用,
#            参数来自配置表"
#
# 之前的 play.gd 只验了"槽位号会变" (1→2→3→4), **没验每个槽位真的装上了
# 对应类别的武器**, 也没验参数真的来自 weapons.yaml。这个测试补上。

const MENU_SCENE := "res://scenes/main_menu.tscn"

var _failures := 0
var _visited := {}   # 槽号 → 第一次到达时的帧序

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

	# 等装配 + 闸门接上 (0.5 秒退避重试)
	for i in 60:
		await get_tree().process_frame

	var matchNode: Node = get_tree().root.find_child("Match", true, false)
	if matchNode == null:
		_failures += 1; push_error("[Weapons] 找不到 Match"); get_tree().quit(1); return

	# 找本地 PlayerController
	var pc: Node = null
	for u in get_tree().get_nodes_in_group("units"):
		for c in u.get_children():
			if c.name == "PlayerController":
				pc = c; break
		if pc != null: break
	if pc == null:
		_failures += 1; push_error("[Weapons] 找不到 PlayerController")
		get_tree().quit(1); return

	# 【不要读 w.get("Def")】
	#
	# WeaponDef 是纯 C# 类 (不继承 GodotObject), GDScript 的 get() 只认
	# Godot 属性系统 —— 读 C# 自动属性一律返回 null。
	# 第一版就在这里踩了: 四个槽位全报"没有 Def", 而实际上武器是装好的
	# (弹匣 30/120、切枪都正常)。见 PROJECT_MEMORY §8.7。
	#
	# 改成读**Godot 侧真正暴露出来的量**: 弹匣容量、备弹、以及"能不能开火"。
	# 这些值只有 Def 装上了才非零, 所以它们是"参数确实来自配置表"的可靠代理。
	var slots := {
		"槽1 主武器": pc.get("SlotPrimary"),
		"槽2 副武器": pc.get("SlotSecondary"),
		"槽3 近战": pc.get("SlotMelee"),
		"槽4 投掷": pc.get("SlotThrowable"),
	}
	for label in slots:
		var w: Node = slots[label]
		if w == null:
			_failures += 1
			push_error("[Weapons] ", label, " 的 WeaponInstance 是 null")
			continue
		var mag: int = int(w.get("MagSize"))
		var res: int = int(w.get("MaxReserve"))
		print("[Weapons] ", label, "  MagSize=", mag, "  MaxReserve=", res,
		      "  IsThrowable=", w.get("IsThrowable") if w.get("IsThrowable") != null else "?")
		# 【注意: 近战/投掷物的弹匣数值本来就没有意义】
		#
		# 第一版在这里断言"四个槽位的 MagSize 必须不同", 那是错的:
		# WeaponDef 的字段默认值是 Mag=30 / MaxReserve=120, 而 weapons.yaml 的
		# 近战与投掷物段**没有弹匣字段**, 所以两者读出来都是 30/120。
		#
		# 正确做法是 PlayerController 侧用 AmmoApplicable 把这种情况标成 -1
		# (HUD 据此不画弹药), 而不是去改配置表的默认值。
		# 这里只断言"Def 装上了" —— 用"MagSize 与 MaxReserve 不同时为 0"作代理。
		if mag == 0 and res == 0:
			_failures += 1
			push_error("[Weapons] ", label, " 弹匣与备弹都是 0 —— Def 可能没装上")

	# AmmoApplicable: 只有枪械该为 true, 近战/投掷物为 false
	var primary: Node = pc.get("SlotPrimary")
	var melee: Node = pc.get("SlotMelee")
	if primary != null and melee != null:
		# 直接问控制器: 切到近战时 AmmoApplicable 必须是 false
		_press_key(86)   # 'V' → 近战
		for i in 30:
			await get_tree().physics_frame
		var meleeAmmoOK: bool = bool(pc.get("AmmoApplicable"))
		var meleeMag: int = int(pc.get("MagAmmo"))
		print("[Weapons] 持近战时 AmmoApplicable=", meleeAmmoOK, "  MagAmmo=", meleeMag)
		if meleeAmmoOK:
			_failures += 1
			push_error("[Weapons] 持近战时 AmmoApplicable 仍是 true, HUD 会给刀画弹药")
		if meleeMag != -1:
			_failures += 1
			push_error("[Weapons] 持近战时 MagAmmo 不是 -1 (实际 ", meleeMag, ")")
		else:
			print("[Weapons] 近战正确标记为 弹药不适用")

		# 切回枪械必须恢复
		_press_key(49)   # '1' → 主武器
		for i in 30:
			await get_tree().physics_frame
		var gunOK: bool = bool(pc.get("AmmoApplicable"))
		print("[Weapons] 切回主武器 AmmoApplicable=", gunOK, "  弹匣=", int(pc.get("MagAmmo")))
		if not gunOK:
			_failures += 1
			push_error("[Weapons] 切回枪械后 AmmoApplicable 没恢复")

	# 槽位号切换: 1→2→3→4→1 走一圈
	var keys := [49, 50, 86, 71, 49]   # '1','2','V','G','1'
	for k in keys:
		# 【轮询等槽号变化, 不要等固定帧数】
		#
		# 切枪要等 deploy_time (weapons.yaml 里 0.42~0.80 秒不等, 因武器而异)。
		# 试过等 20 帧和 25 帧 —— **两个都会偶发地读到旧槽号**, 表现为
		# "G 键切不过去"的假失败 (实际是读太早)。
		#
		# 和 play.gd §8.10 的教训一致: 状态在物理帧里变, 就要**轮询到它变**,
		# 而不是猜一个帧数。
		var wantSlot: int = _slot_for_key(k)
		_press_key(k)
		var waited := 0
		while waited < 2000:
			await get_tree().physics_frame
			waited += 16
			if int(pc.get("ActiveSlot")) == wantSlot:
				break
		var slotNow: int = int(pc.get("ActiveSlot"))
		if not _visited.has(slotNow):
			_visited[slotNow] = true
		print("[Weapons] 按 keycode ", k, " → 槽 ", slotNow,
		      "  当前=", _cur_id(pc),
		      "  IsReloading=", pc.get("IsReloading"))

	print("[Weapons] 当前武器=", _cur_id(pc))

	# ==================================================================
	# 【配置键真的生效了吗】 —— grenade_cooldown / 近战参数来自 weapons.yaml
	#
	# 这两组断言补的是"配了参数 ≠ 参数生效"这一类缺陷 (§BX / audit_config_keys.md):
	#   · player.grenade_cooldown 曾被 WeaponInstance 写死 0.95f, 注释谎称"由
	#     PlayerController 统一管", 而 PlayerController 从来没管过。
	#   · player.melee_damage/range/cooldown 三个全局单值零消费方, 近战实走
	#     weapons.yaml 的逐项值 (58+72 / 2.1+2.3 / 0.58+0.80)。
	#
	# 【判据必须能失败】(§BZ): 如果断言写成 "槽位的 GrenadeCooldown > 0",
	# 那么字段默认值只要非 0 就永远通过 —— 那正是 §BZ 那条"几乎不可能失败"的判据。
	# 所以 WeaponInstance.GrenadeCooldown 的默认值故意是 **0** (代表"没人灌进来"),
	# 断言必须是 **== 配置值**, 而不是 "> 0"。
	#
	# 【配置那一侧从哪来】不能读 GameConfig.Current / GameSession.Instance ——
	# 它们是 C# **静态**属性; 也不能读 cfg.Player —— 那是**纯 C# 类**, 挂 [Export] 也读不到。
	# GDScript 只能读 float/bool 标量, 所以 PlayerController 把它们摊平成了
	# AppliedGameConfig / AppliedGrenadeCooldown 两个标量 (见那个属性上的说明)。
	# ==================================================================
	if not bool(pc.get("AppliedGameConfig")):
		_failures += 1
		push_error("[Weapons] AppliedGameConfig=false —— GameConfig 没读到, 无法对账")
	else:
		# --- grenade_cooldown: 配置值必须真的落到投掷槽位上 ---
		var cfgCd: float = float(pc.get("AppliedGrenadeCooldown"))
		var throwSlot: Node = pc.get("SlotThrowable")
		var slotCd: float = float(throwSlot.get("GrenadeCooldown")) if throwSlot != null else -1.0
		print("[Weapons] grenade_cooldown  配置=", cfgCd, "  投掷槽位=", slotCd)
		if throwSlot == null:
			_failures += 1
			push_error("[Weapons] SlotThrowable 为 null, 无法核对投掷冷却")
		elif cfgCd <= 0.0:
			_failures += 1
			push_error("[Weapons] config 的 grenade_cooldown 读到 ", cfgCd, " —— 配置没读到")
		elif not is_equal_approx(slotCd, cfgCd):
			_failures += 1
			push_error("[Weapons] 投掷冷却未取配置 (配置 ", cfgCd, " / 槽位 ", slotCd, ")")
		else:
			print("[Weapons] 投掷冷却已接上配置")

		# --- 近战参数必须来自 weapons.yaml, 且与已删除的全局单值 **不同** ---
		# 这里同时做"接上了"和"没退回旧值"两件事:
		#   BR-3 断齿 weapons.yaml: damage 58 / range 2.1 / cooldown 0.58
		#   旧的全局单值(已删):     55    / 2.0   / 0.62
		# 三个数**两两都不同**, 所以任何一项都能区分"走武器表"和"走旧全局值"。
		var meleeSlot: Node = pc.get("SlotMelee")
		if meleeSlot == null:
			_failures += 1
			push_error("[Weapons] SlotMelee 为 null, 无法核对近战参数")
		else:
			var mDmg: float = float(meleeSlot.get("MeleeDamageEffective"))
			var mRng: float = float(meleeSlot.get("MeleeRangeEffective"))
			var mCd: float = float(meleeSlot.get("MeleeCooldownEffective"))
			print("[Weapons] 近战实参  伤害=", mDmg, "  距离=", mRng, "  冷却=", mCd)
			if mDmg <= 0.0 or mRng <= 0.0 or mCd <= 0.0:
				_failures += 1
				push_error("[Weapons] 近战参数没从 weapons.yaml 取到 (", mDmg, "/", mRng, "/", mCd, ")")
			elif is_equal_approx(mDmg, 55.0) or is_equal_approx(mRng, 2.0) or is_equal_approx(mCd, 0.62):
				# 负控分支: 哪天有人把删掉的全局单值接回来, 这里必须报
				_failures += 1
				push_error("[Weapons] 近战参数退回成了已删除的全局单值 (55/2.0/0.62) —— 武器表被绕过了")
			elif not (is_equal_approx(mDmg, 58.0) and is_equal_approx(mRng, 2.1) and is_equal_approx(mCd, 0.58)):
				_failures += 1
				push_error("[Weapons] 近战参数与 weapons.yaml 的 BR-3 不符 —— 期望 58/2.1/0.58, 实得 ",
				           mDmg, "/", mRng, "/", mCd)
			else:
				print("[Weapons] 近战参数确认来自 weapons.yaml (非旧全局单值)")

	# --- 投掷物半径: 真的扔一颗, 核对 BlastRadius 按 "武器表 > config" 解析 ---
	# 这条覆盖 radius_damage 那条链 (原来被 `_ = radiusDamage;` 丢掉,
	# 兜底写死 3.6f —— 而 3.6 **恰好等于**配置值, 所以死键一直没被发现)。
	# frag 在 weapons.yaml 里 radius=4.6, 所以正常情况必须取 **4.6 (表优先)**。
	# 判据必须是 4.6 而不是 3.6: 取到 3.6 就说明走的是硬编码兜底, 表没读到。
	var throwSlot2: Node = pc.get("SlotThrowable")
	if throwSlot2 == null:
		_failures += 1
		push_error("[Weapons] SlotThrowable 为 null, 无法核对投掷半径")
	else:
		_press_key(71)   # 'G' → 切到投掷槽
		var waitedR := 0
		while waitedR < 2000:
			await get_tree().physics_frame
			waitedR += 16
			if int(pc.get("ActiveSlot")) == 4:
				break
		if int(pc.get("ActiveSlot")) != 4:
			_failures += 1
			push_error("[Weapons] 切不到投掷槽 (槽 ", int(pc.get("ActiveSlot")), "), 无法核对投掷半径")
		else:
			# 扔一颗: 按住 fire 捏雷 -> 松手扔出。fire = 鼠标左键 (button_index 1)。
			# 这里必须走 Input.parse_input_event, 和 _press_key 同样的道理。
			#
			# 【先等切枪的 Deploying 结束 (§CJ 修完自动开火后暴露)】
			#
			# 切到投掷槽后武器处于 Deploying, `TryFire` 在 Deploying 期间直接 return false ——
			# 而 `IsActionJustPressed("fire")` 的边沿只在按下那一帧有效, 那一按会被吞掉。
			# 之前这条测试能过, 是因为"不按左键也每帧 TryFire(false)"的自动开火 bug
			# 在 deploy 结束后替它把雷扔了出去。§CJ 修掉自动开火后, 这条路就没了。
			var waitDeploy := 0
			while waitDeploy < 2000 and bool(pc.get("IsDeploying")):
				await get_tree().physics_frame
				waitDeploy += 16

			_inject_mouse(true)
			for i in 10:
				await get_tree().physics_frame
			_inject_mouse(false)
			# 等投掷物真的进场景树 (SpawnProjectile 挂在 CurrentScene 下)
			var proj: Node = null
			for i in 60:
				await get_tree().physics_frame
				var found := get_tree().get_nodes_in_group("throwable")
				if found.size() > 0:
					proj = found[0]
					break
			if proj == null:
				_failures += 1
				push_error("[Weapons] 扔不出去 —— throwable 组里始终没有投掷物, 无法核对半径")
			else:
				var r: float = float(proj.get("BlastRadius"))
				var fragRadius: float = 4.6    # weapons.yaml: FRAG-M7 radius
				print("[Weapons] 投掷半径 BlastRadius=", r, "  (weapons.yaml frag=", fragRadius, ")")
				if not is_equal_approx(r, fragRadius):
					_failures += 1
					push_error("[Weapons] 投掷半径没取武器表 (期望 ", fragRadius, " / 实得 ", r,
					           ") —— 可能是硬编码兜底 3.6 在替代表生效")
				else:
					print("[Weapons] 投掷半径确认取自 weapons.yaml")

	# 总断言: 一圈按下来, 四个槽位号都必须出现过
	if _visited.size() < 4:
		_failures += 1
		push_error("[Weapons] 四个槽位没有全部到过, 只见过 ", _visited.keys())
	else:
		print("[Weapons] 四个槽位全部到过: ", _visited.keys())

	if _failures > 0:
		push_error("[Weapons] 失败 %d 项" % _failures)
	else:
		print("[Weapons] 武器系统验收通过")
	get_tree().quit(1 if _failures > 0 else 0)


func _press_key(kc: int) -> void:
	var ev := InputEventKey.new()
	ev.keycode = kc
	ev.physical_keycode = kc
	ev.pressed = true
	Input.parse_input_event(ev)
	await get_tree().physics_frame
	var up := InputEventKey.new()
	up.keycode = kc
	up.physical_keycode = kc
	up.pressed = false
	Input.parse_input_event(up)


# fire 动作绑的是**鼠标左键** (project.godot: InputEventMouseButton button_index=1),
# 而 _press_key 只能注入键盘。投掷走的是 BeginCook/ReleaseCook, 必须靠 fire 的
# 按住/松开, 所以这里单独注入鼠标事件。
func _inject_mouse(down: bool) -> void:
	var ev := InputEventMouseButton.new()
	ev.button_index = MOUSE_BUTTON_LEFT
	ev.pressed = down
	Input.parse_input_event(ev)


# 同理不读 Def: 用弹匣数当"当前是哪把枪"的代理
func _cur_id(pc: Node) -> String:
	var w: Node = pc.get("Current")
	if w == null: return "<null>"
	return "弹匣 " + str(int(w.get("MagAmmo"))) + "/" + str(int(w.get("MagSize")))


# keycode → 期望的槽号。'1'=49 '2'=50 'V'=86 'G'=71
func _slot_for_key(k: int) -> int:
	match k:
		49: return 1
		50: return 2
		86: return 3
		71: return 4
		_: return -1
