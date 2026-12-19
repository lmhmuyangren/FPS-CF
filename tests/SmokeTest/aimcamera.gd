extends Node
# 相机 / 朝向 / 雷达旋转 验收 (用户 2026-12-19 实测反馈的五连缺陷):
#
#   1. 相机没挂在身体上 —— PlayerController 是普通 Node, PlayerCamera 挂在它下面
#      被 Godot 当成顶层节点: GlobalTransform == LocalTransform, 不继承 UnitBody
#      的位置/朝向。实测 body 在 (24,·,−3) 时 cam.GlobalPosition 恒为 (0,1.6,0) ——
#      镜头永远停在地图角落, 玩家走多远画面都不动 ("角色在地图外面")。
#   2. 相机朝向与契约 yaw 差 90° (Godot 相机朝 −Z, 契约 forward=(cos,0,−sin))。
#   3. 俯仰符号反了 (鼠标上推 = 低头), 后坐力两轴对调 (RecoilModel X=水平, Y=垂直)。
#   4. 复活朝向 YawTowardMapCenter 符号反 → 出生时背对地图中心 (看灰色虚空)。
#   5. RadarView 角度 wrap 写错 (误差 0 时 diff = −TAU → 每帧甩一整圈 = "一直在转"),
#      目标角少 +PI/2 (整张图固定偏 90°)。
#
# 判据全部是**可失败的量**:
#   · 相机父节点必须是角色身体 (CharacterBody3D), 且 GlobalPosition 跟身体走;
#   · GetAimRay() 必须逐项等于契约前向 (含俯仰): (cosY·cosP, sinP, −sinY·cosP);
#   · 注入真实 InputEventMouseMotion: 右移 → YawDeg 按灵敏度减小; 下移 → PitchDeg 减小;
#   · 出生 yaw 必须指向 railyard_cut 的中心 (32,−32) (俯视中心 = 世界 (32, −32));
#   · 雷达 SmoothedYawRad 必须收敛到 wrap(PI/2 − yaw) 并停住 (30 帧内不再变);
#     跨 ±PI 时必须走最短路径 (不绕 340° 远路)。

const MENU_SCENE := "res://scenes/main_menu.tscn"
# railyard_cut: bounds 俯视 [0,0]-[64,64] → 中心俯视 (32,32) → 世界 (32, ·, −32)
const MAP_CENTER_XZ := Vector2(32.0, -32.0)

var _failures := 0
var _pc: Node
var _body: Node
var _cam: Node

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

	# 等装配 (PlayerController + Camera 就绪)
	for i in 120:
		await get_tree().physics_frame
		if _find_local(): break
	if not _find_local():
		push_error("[AimCam] 对局里找不到本地 PlayerController/Camera"); get_tree().quit(1); return

	# 找到控制器 ≠ 开局装配完成: 还要等模式层把本地单位复活一次
	# (RespawnUnit → ResetView 写入出生朝向) 且 PlayerController 至少跑过一帧 _Process
	# (UpdateCamera 才会设相机 Rotation/位置)。就绪信号: YawDeg ≠ 0 (红/蓝出生区朝中心
	# 的 yaw 都在 ±(50°~130°), 不可能是 0)。
	for i in 300:
		await get_tree().physics_frame
		if _cam.get_parent() == _body and abs(float(_cam.get("YawDeg"))) > 0.01:
			break
	await get_tree().process_frame
	await get_tree().process_frame

	print("[AimCam] window.size=", get_window().size, " visible_rect=", get_viewport().get_visible_rect().size)

	_check_camera_attached()
	_check_spawn_yaw()
	_check_viewmodel()
	_check_ray("出生")
	await _check_mouse_yaw()
	await _check_mouse_pitch()
	await _check_radar()

	if _failures > 0:
		push_error("[AimCam] 失败 %d 项" % _failures)
	else:
		print("[AimCam] 相机挂载/朝向/俯仰/出生朝向/雷达旋转 全部通过")
	get_tree().quit(1 if _failures > 0 else 0)

# ------------------------------------------------------------------ 取节点

func _find_local() -> bool:
	for u in get_tree().get_nodes_in_group("units"):
		if bool(u.get("IsLocalController")):
			for c in u.get_children():
				if c.name == "PlayerController":
					_pc = c; _body = u
					_cam = _pc.get("Camera")
					return _cam != null
	return false

func _fail(msg: String) -> void:
	_failures += 1
	push_error("[AimCam] FAIL: " + msg)

# ------------------------------------------------------------------ 1. 相机挂载/位置

func _check_camera_attached() -> void:
	var parent: Node = _cam.get_parent()
	print("[AimCam] body=", _body.global_position, " cam=", _cam.global_position,
	      " cam.parent=", parent.name, " (", parent.get_class(), ")")
	if parent != _body:
		_fail("相机父节点不是角色身体 (实际: %s %s) —— 顶层 Node3D 不继承身体位置/朝向" % [parent.name, parent.get_class()])
		return
	var off: Vector3 = _cam.global_position - _body.global_position
	var hx := Vector2(off.x, off.z).length()
	if hx > 0.15 or off.y < 1.0 or off.y > 1.9:
		_fail("相机没跟着身体走: 相对偏移 = %s (应约 (0, 1.6, 0))" % str(off))
	else:
		print("[AimCam] 相机挂在身体下 ✓  相对偏移 = ", off)

# ------------------------------------------------------------------ 2. 出生朝向 → 地图中心

func _check_spawn_yaw() -> void:
	var bp: Vector3 = _body.global_position
	var to_c := Vector2(MAP_CENTER_XZ.x - bp.x, MAP_CENTER_XZ.y - bp.z)
	var expect := rad_to_deg(atan2(-to_c.y, to_c.x))   # 契约: yaw = atan2(−dz, dx)
	var yaw_deg: float = float(_cam.get("YawDeg"))
	var d := wrap_deg(yaw_deg - expect)
	print("[AimCam] 出生 pos=", bp, " YawDeg=", yaw_deg, " 期望(朝中心)=", expect, " 差=", d)
	if abs(d) > 3.0:
		_fail("出生朝向不是指向地图中心 (差 %.1f°) —— YawTowardMapCenter 符号/公式错" % d)

# ------------------------------------------------------------------ 2b. 视图模型挂在相机下 (第一人称能看到枪)

func _check_viewmodel() -> void:
	var vm: Node = _cam.get("ViewModel")
	var cur: Node = _pc.get("Current")
	if vm == null:
		_fail("相机上没有视图模型 (Camera.ViewModel == null) —— 第一人称看不到枪")
		return
	var parent: Node = vm.get_parent()
	var vis: bool = bool(vm.get("visible"))
	var pos: Vector3 = vm.position
	print("[AimCam] 视图模型: parent=", parent.name if parent != null else "null",
	      " visible=", vis, " local_pos=", pos, " 当前槽位模型一致=", cur != null and cur.get("ViewModelNode") == vm)
	if parent != _cam:
		_fail("视图模型没挂在相机下 (父节点: %s) —— 枪会留在世界原点" % (parent.name if parent != null else "null"))
	elif not vis:
		_fail("视图模型不可见")
	elif cur != null and cur.get("ViewModelNode") != vm:
		_fail("相机上的视图模型不是当前槽位 (槽 %s) 的 —— 开局的枪显示错了" % str(_pc.get("ActiveSlot")))
	elif pos.z > -0.05:
		_fail("视图模型在相机身后 (local z=%.2f) —— Godot 相机朝 −Z" % pos.z)

# ------------------------------------------------------------------ 3. 瞄准射线 == 契约前向

func _check_ray(tag: String) -> void:
	var ray: Vector3 = _cam.call("GetAimRay")
	var y := deg_to_rad(float(_cam.get("YawDeg")))
	var p := deg_to_rad(float(_cam.get("PitchDeg")))
	var expect := Vector3(cos(y) * cos(p), sin(p), -sin(y) * cos(p))
	var dot := ray.dot(expect)
	print("[AimCam] [%s] ray=%s 契约=%s dot=%.6f (YawDeg=%.2f PitchDeg=%.2f)" % [
		tag, str(ray), str(expect), dot, float(_cam.get("YawDeg")), float(_cam.get("PitchDeg"))])
	if dot < 0.999:
		_fail("[%s] GetAimRay 与契约前向不一致 (dot=%.4f)" % [tag, dot])

# ------------------------------------------------------------------ 4. 鼠标 → yaw

func _mouse(rel_viewport_px: Vector2) -> void:
	# 无头下窗口只有 64×36, 而 viewport 是 1600×900 (canvas_items 拉伸) ——
	# Input.parse_input_event 的 relative 会乘上这个拉伸系数。按实际系数换算,
	# 保证"注入的 relative 就是 viewport 像素"。
	var s := _stretch()
	var ev := InputEventMouseMotion.new()
	ev.relative = rel_viewport_px / s
	ev.position = Vector2(400, 300) / s
	Input.parse_input_event(ev)

func _stretch() -> float:
	var ws: Vector2 = get_window().size
	if ws.x < 1.0: return 1.0
	return get_viewport().get_visible_rect().size.x / ws.x

func _wait_until_changed(prop: String, before: float, timeout_frames: int = 90) -> float:
	for i in timeout_frames:
		await get_tree().physics_frame
		var v: float = float(_cam.get(prop))
		if abs(v - before) > 0.001: return v
	return float(_cam.get(prop))

func _check_mouse_yaw() -> void:
	var sens: float = float(_cam.get("MouseSensitivity"))
	var rel_px := 100.0
	var before: float = float(_cam.get("YawDeg"))
	_mouse(Vector2(rel_px, 0))
	var after: float = await _wait_until_changed("YawDeg", before)
	var expect_delta := -rel_px * rad_to_deg(sens)    # 右移 → 右转 → yaw 减小
	var got := wrap_deg(after - before)
	print("[AimCam] 鼠标右移 %.0fpx: YawDeg %.2f → %.2f (Δ=%.2f°, 期望 %.2f°)" % [rel_px, before, after, got, expect_delta])
	if abs(got) < 0.5:
		_fail("鼠标右移没有改变 YawDeg (输入没到相机)")
	elif abs(got - expect_delta) > 0.6:
		_fail("鼠标右移的 yaw 变化 %.2f° ≠ 期望 %.2f° (灵敏度/符号)" % [got, expect_delta])
	await get_tree().process_frame
	await get_tree().physics_frame
	_check_ray("鼠标右移后")

# ------------------------------------------------------------------ 5. 鼠标 → pitch

func _check_mouse_pitch() -> void:
	var sens: float = float(_cam.get("MouseSensitivity"))
	var rel_px := 40.0
	var before: float = float(_cam.get("PitchDeg"))
	_mouse(Vector2(0, rel_px))            # 鼠标下移
	var after: float = await _wait_until_changed("PitchDeg", before)
	var got := after - before
	var expect_delta := -rel_px * rad_to_deg(sens)   # 下移 → 低头 → PitchDeg 减小
	print("[AimCam] 鼠标下移 %.0fpx: PitchDeg %.2f → %.2f (Δ=%.2f°, 期望 %.2f°)" % [rel_px, before, after, got, expect_delta])
	if abs(got) < 0.3:
		_fail("鼠标下移没有改变 PitchDeg")
	elif abs(got - expect_delta) > 0.6:
		_fail("鼠标下移后 PitchDeg 变化 %.2f° ≠ 期望 %.2f° (俯仰符号反了?)" % [got, expect_delta])
	await get_tree().process_frame
	await get_tree().physics_frame
	_check_ray("低头后")
	var ray_down: Vector3 = _cam.call("GetAimRay")
	if ray_down.y > -0.02:
		_fail("鼠标下移后准星没有朝下 (ray.y=%.3f)" % ray_down.y)
	# 反向: 鼠标上移 (幅度更大 → 应回到抬头)
	before = float(_cam.get("PitchDeg"))
	_mouse(Vector2(0, -rel_px * 3.0))
	after = await _wait_until_changed("PitchDeg", before)
	print("[AimCam] 鼠标上移 %.0fpx: PitchDeg %.2f → %.2f" % [rel_px * 3.0, before, after])
	if after <= before:
		_fail("鼠标上移没有让 PitchDeg 增大 (俯仰符号反了? %.2f → %.2f)" % [before, after])
	await get_tree().process_frame
	await get_tree().physics_frame
	_check_ray("抬头后")
	var ray_up: Vector3 = _cam.call("GetAimRay")
	if ray_up.y < 0.02:
		_fail("鼠标上移后准星没有朝上 (ray.y=%.3f)" % ray_up.y)

# ------------------------------------------------------------------ 6. 雷达旋转

func _radar() -> Node:
	return get_tree().root.find_child("RadarView", true, false)

func _wrap_pi(a: float) -> float:
	return a - TAU * floor((a + PI) / TAU)

func _wrap_deg(a: float) -> float:
	return _wrap_pi(deg_to_rad(a)) * 180.0 / PI

# 等雷达收敛到 wrap(PI/2 − yaw); 返回 (是否收敛, 平滑角)
func _wait_radar_settle(radar: Node, yaw_deg: float, max_frames: int = 240) -> Array:
	var target := _wrap_pi(PI * 0.5 - deg_to_rad(yaw_deg))
	for i in max_frames:
		await get_tree().physics_frame
		if not is_instance_valid(radar): return [false, 0.0]
		var cur: float = float(radar.get("SmoothedYawRad"))
		if abs(_wrap_pi(cur - target)) < 0.001:
			return [true, cur]
	return [false, float(radar.get("SmoothedYawRad"))]

func _check_radar() -> void:
	var radar: Node = _radar()
	if radar == null:
		_fail("找不到 RadarView 节点"); return

	# --- A: 目标角 = PI/2 − yaw, 且收敛后不再动 (旧 wrap bug: 每帧甩 −TAU) ---
	_cam.call("SetYawPitch", 0.0, 0.0)
	var r: Array = await _wait_radar_settle(radar, 0.0)
	var cur: float = float(r[1])
	print("[AimCam] 雷达 yaw=0°: 收敛=", r[0], " 平滑角=", rad_to_deg(cur), "° (目标 90°)")
	if not r[0]:
		_fail("雷达 240 帧内没有收敛到 PI/2 (yaw=0) —— 还在转? 实际 %.1f°" % rad_to_deg(cur))
	else:
		var before: float = cur
		for i in 30:
			await get_tree().physics_frame
		var after: float = float(radar.get("SmoothedYawRad"))
		if abs(_wrap_pi(after - before)) > 0.001:
			_fail("雷达收敛后仍在转: 30 帧里 %.3f° → %.3f°" % [rad_to_deg(before), rad_to_deg(after)])
		else:
			print("[AimCam] 雷达收敛后静止 ✓ (30 帧漂移 %.3f°)" % rad_to_deg(abs(_wrap_pi(after - before))))

	# --- B: 跨 ±PI 走最短路径 (不能绕远路) ---
	_cam.call("SetYawPitch", 170.0, 0.0)
	r = await _wait_radar_settle(radar, 170.0)
	print("[AimCam] 雷达 yaw=170°: 收敛=", r[0], " 平滑角=", rad_to_deg(float(r[1])), "° (目标 -80°)")
	if not r[0]:
		_fail("雷达 240 帧内没有收敛到 -80° (yaw=170)")
	# 170° → −170°: 目标从 −80° 到 −100° (最短 -20°), 不是绕 +340°
	_cam.call("SetYawPitch", -170.0, 0.0)
	var mid_ok := false
	for i in 60:
		await get_tree().physics_frame
		var s: float = rad_to_deg(float(radar.get("SmoothedYawRad")))
		if s < -80.05 and s > -100.5:
			mid_ok = true
			break
		if s > -79.9 or s < -101.0:
			break   # 已经往远路走了
	var settled: Array = await _wait_radar_settle(radar, -170.0)
	print("[AimCam] 雷达跨 ±PI: 走最短路径=", mid_ok, " 收敛=", settled[0],
	      " 平滑角=", rad_to_deg(float(settled[1])), "° (目标 -100°)")
	if not mid_ok:
		_fail("雷达从 yaw=170° 转到 yaw=-170° 没走最短路径 (可能绕了 340°)")
	if not settled[0]:
		_fail("雷达跨 ±PI 后没有收敛到 -100°")

func wrap_deg(a: float) -> float:
	return _wrap_deg(a)
