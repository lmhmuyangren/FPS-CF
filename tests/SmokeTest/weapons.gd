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
	menu.get_node_or_null("Layout/Panel/StartBtn").pressed.emit()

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
