extends Node
# =============================================================================
#  性能测量测试 (无头, 跑够长时间)
#
#  目的: 拿到**真实的帧率数据**。需求写死"普通笔记本稳定 45 FPS, 最低 30",
#  而项目里之前一行帧率测量代码都没有 —— 这条硬性验收标准无法验证。
#
#  注意: headless 下的帧率**不代表真机** (没有渲染负载), 但它能:
#    1. 验证采样器本身工作正常
#    2. 暴露 CPU 侧的逻辑开销数量级 (AI/物理/绘制调用)
#    3. 给出分项耗时占比 —— "该优化哪一块"有数字依据
#
#  用法: 把 project.godot 的 run/main_scene 指向 res://tests/SmokeTest/perf.tscn
#  跑完必须改回 res://scenes/main_menu.tscn
# =============================================================================

const MENU_SCENE := "res://scenes/main_menu.tscn"
const MATCH_SCENE := "res://scenes/match.tscn"

func _ready() -> void:
	await get_tree().process_frame

	print("[Perf] 启动: 挂主菜单 → 进对局 → 跑 20 秒采样")

	var menuRes: Resource = load(MENU_SCENE)
	if menuRes == null:
		push_error("[Perf] 主菜单加载失败"); get_tree().quit(); return

	var menu: Node = menuRes.instantiate()
	get_tree().root.add_child(menu)
	get_tree().current_scene = menu

	await get_tree().create_timer(0.8).timeout
	get_tree().change_scene_to_file(MATCH_SCENE)

	# 等装配 + 自检 (自检在装配后 0.6 秒, 会打印分项耗时)
	await get_tree().create_timer(2.0).timeout

	var runner: Node = get_tree().current_scene
	if runner == null:
		push_error("[Perf] 找不到对局场景"); get_tree().quit(); return

	print("[Perf] 对局已装配, 开始 20 秒帧率采样 ...")

	# 跑 20 秒: 采样器每 3 秒输出一次, 应该能看到 6 组数据
	await get_tree().create_timer(20.0).timeout

	print("[Perf] 采样结束")

	# 读累计统计
	var sampler: Node = null
	for c in runner.get_children():
		if c.get_script() != null and c.get_script().resource_path.find("FrameRateSampler") >= 0:
			sampler = c
			break

	if sampler == null:
		print("[Perf] !! 找不到采样器")
	else:
		print("[Perf] 累计: 总帧数=", sampler.TotalFrames,
		      "  平均=", snappedf(sampler.AvgFps, 0.1), " FPS",
		      "  全局最差=", snappedf(sampler.WorstFps, 0.1), " FPS")

	# 让采样器自己打最后一份累计摘要
	if sampler != null and sampler.has_method("PrintSummary"):
		sampler.PrintSummary()

	# 分项耗时报告由 FrameRateSampler.PrintSummary 顺带打出 ——
	# PerfTimer 是静态类, GDScript 直接调不到。
	get_tree().quit()