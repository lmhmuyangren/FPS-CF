extends Node
# 临时探针场景: 量"机器人转身后 Intel.Yaw 跟不跟得上" (验完即删)。

const MENU_SCENE := "res://scenes/main_menu.tscn"
const MATCH_SCENE := "res://scenes/match.tscn"

func _ready() -> void:
	await get_tree().process_frame

	var menuRes: Resource = load(MENU_SCENE)
	if menuRes == null:
		push_error("[YProbe] 加载主菜单失败"); get_tree().quit(1); return
	var menu: Node = menuRes.instantiate()
	get_tree().root.add_child(menu)
	get_tree().current_scene = menu
	for i in 3:
		await get_tree().process_frame

	var err := get_tree().change_scene_to_file(MATCH_SCENE)
	print("[YProbe] change_scene err=", err)
	await get_tree().create_timer(3.0).timeout

	var probe := load("res://src/ProbeY/YawProbe.cs")
	if probe == null:
		push_error("[YProbe] 探针脚本加载失败"); get_tree().quit(1); return
	var p: Node = Node.new()
	p.set_script(probe)
	get_tree().root.add_child(p)
	print("[YProbe] 探针节点已加入")

	# 观察 25 秒真实时间。机器人要转起身位才会明显改变朝向。
	await get_tree().create_timer(25.0).timeout
	print("[YProbe] 超时未出报告, 强制退出")
	get_tree().quit(2)