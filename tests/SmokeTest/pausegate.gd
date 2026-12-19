extends Node
# 临时: 验证暂停闸门真的接上了, 且暂停期间输入被阻断。
#
# 背景: TryAttachController 原来用 Root.GetChildren(true) 找 PlayerController,
# 实测只返回 3 个节点、一个都匹配不上 —— 暂停闸门**从未接上**,
# 玩家暂停后还能移动/开火。已改成遍历 "units" 组。
# 这个测试确认修复有效。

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
	for i in 10:
		await get_tree().process_frame

	var matchNode: Node = get_tree().root.find_child("Match", true, false)
	if matchNode == null:
		push_error("[PauseGate] 找不到 Match"); get_tree().quit(1); return

	# 【必须等闸门接上】TryAttachController 是 0.5 秒一次的退避重试,
	# 刚切进场景时 HasController 还是 false —— 直接断言会假失败。
	# 轮询等它, 最多 4 秒。
	var waitMs := 0
	while waitMs < 4000:
		var c0: Node = matchNode.get("Input")
		if c0 != null and bool(c0.get("HasController")):
			break
		await get_tree().process_frame
		waitMs += 16
	print("[PauseGate] 等待闸门接上耗时 ", waitMs, "ms")

	# 1. InputCapture.HasController 必须为 true
	var cap: Node = matchNode.get("Input")
	if cap == null:
		_failures += 1; push_error("[PauseGate] 拿不到 MatchRunner.Input")
	else:
		print("[PauseGate] InputCapture.HasController=", cap.get("HasController"))
		if not bool(cap.get("HasController")):
			_failures += 1
			push_error("[PauseGate] 暂停闸门**没接上** —— 玩家暂停后仍能操作")
		else:
			print("[PauseGate] ✓ 闸门已接上")

	# 2. 找到本地 PlayerController, 确认 InputEnabled
	var pc: Node = null
	for u in get_tree().get_nodes_in_group("units"):
		for c in u.get_children():
			if c.get_class() == "Node" and c.name == "PlayerController":
				pc = c; break
		if pc != null: break
	if pc == null:
		_failures += 1; push_error("[PauseGate] 找不到 PlayerController")
	else:
		print("[PauseGate] PlayerController.InputEnabled=", pc.get("InputEnabled"))
		if pc.get("InputEnabled") == null:
			_failures += 1; push_error("[PauseGate] InputEnabled 读不到")

	# 3. 暂停后 InputEnabled 必须变 false
	var runner = matchNode
	if runner.has_method("set"):
		pass
	# 用 InputCapture.RequestPause (公开方法, 参数是 PauseReason 枚举)
	# PauseReason 的取值: None=0 / Esc=1 / LostFocus=2 (按 project.godot 与源码)
	if cap != null and cap.has_method("RequestPause"):
		cap.call("RequestPause", 1)
		for i in 6:
			await get_tree().process_frame
		var after = pc.get("InputEnabled") if pc != null else null
		print("[PauseGate] 暂停后 IsPaused=", cap.get("IsPaused"),
		      " InputEnabled=", after)
		if after != false:
			_failures += 1
			push_error("[PauseGate] 暂停后 InputEnabled 不是 false —— 玩家仍能操作")
		else:
			print("[PauseGate] ✓ 暂停正确阻断输入")

		cap.call("RequestResume")
		for i in 6:
			await get_tree().process_frame
		var back = pc.get("InputEnabled") if pc != null else null
		print("[PauseGate] 恢复后 InputEnabled=", back)
		if back != true:
			_failures += 1
			push_error("[PauseGate] 恢复后 InputEnabled 不是 true —— 玩家会一直卡着")
		else:
			print("[PauseGate] ✓ 恢复正确放开输入")

	if _failures > 0:
		push_error("[PauseGate] 失败 %d 项" % _failures)
	else:
		print("[PauseGate] 暂停闸门验证通过")
	get_tree().quit(1 if _failures > 0 else 0)
