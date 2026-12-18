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

# 失败计数。原来这个脚本**一条断言都没有**且 quit() 不带参数 ——
# 于是无论帧率多烂都退出 0 (§BO)。
var _failures := 0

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

	# ------------------------------------------------------------------
	#  断言: 帧率必须达标 (§BO)
	#
	#  【为什么这里原来一条断言都没有】
	#  这个脚本从头到尾只有 print, `quit()` 不带参数 => **永远退出 0**。
	#  于是"普通笔记本稳定 45 FPS, 最低 30"这条**硬需求**
	#  在测试层面完全没有保护: 帧率掉到 5 也是绿的。
	#  它能发现的问题类型是"人肉去读那串数字" —— 而那正是最容易漏的。
	#
	#  【阈值为什么这么定 —— 不要照抄数字, 要看环境】
	#  无头环境不渲染, 帧率反映的是**CPU 侧逻辑开销**, 不是真实画面帧率。
	#  实测无头能跑到 140+, 所以这里断言的是"逻辑开销没有爆炸",
	#  **不是**"真机达标"。真机验收要人开窗口看 `[Perf]` 输出。
	#  阈值取 30 (需求的底线) 而不是 45: 无头与真机的量级不同,
	#  拿真机的 45 来卡无头会得到一条必失败的假断言。
	# ------------------------------------------------------------------
	if sampler == null:
		_failures += 1
		push_error("[Perf] 找不到采样器 —— 帧率未被测量, 本项判失败")
	else:
		var avg: float = sampler.AvgFps
		var worst: float = sampler.WorstFps
		var frames: int = sampler.TotalFrames

		# 样本太少 = 没测到, 不能当成"达标"
		if frames < 60:
			_failures += 1
			push_error("[Perf] 采样帧数太少 (", frames, ") —— 帧率未被有效测量")
		elif avg < 30.0:
			_failures += 1
			push_error("[Perf] **平均帧率 ", snappedf(avg, 0.1),
			           " 低于底线 30** —— 逻辑开销过大 (真机只会更差)")
		else:
			print("[Perf] ✓ 平均帧率达标: ", snappedf(avg, 0.1), " FPS")

		# 最低帧只**警告不失败**: 单帧卡顿受 GC/IO 影响, 无头环境下抖动大。
		# 判失败会得到一条 flaky 断言 (§AW 的教训)。
		if worst > 0.0 and worst < 15.0:
			push_warning("[Perf] 存在单帧 ", snappedf(worst, 0.1),
			             " FPS 的极端卡顿 —— 无头环境下可能只是 GC, 真机需复测")

	print("[Perf] 结果: ", _failures, " 项失败")
	get_tree().quit(1 if _failures > 0 else 0)