#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""
武器散布净增益校验 (ISSUES_LOG §AD)

用途: 算出每把枪"连发时散布能不能涨起来", 并把结果打出来。

背景
----
data/weapons.yaml 里有两个**不同量纲**的参数放在一起:

    spread_add_per_shot : 度/发   每打一发加多少
    spread_recovery     : 度/秒   每秒恢复多少

差一个"射速"因子:

    每发恢复量 = spread_recovery / rpm × 60
    每发净增益 = spread_add_per_shot − 每发恢复量

净增益 <= 0 意味着**连发时散布永远贴在 spread_base**, spread_max 达不到 ——
"连发压制被散布惩罚"这个手感机制失效。当前六把枪**全部**如此。

用法
----
    python -I scripts/check_spread.py

改完 weapons.yaml 的散布参数后**必跑这个**, 看净增益是不是正的。
"""
from __future__ import annotations

import io
import os
import re
import sys

PHYS_FPS = 60.0

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
YAML = os.path.join(ROOT, "data", "weapons.yaml")


def parse_weapons(path: str):
    """极简解析: 只取 display_name / rpm / spread_* 这几个字段。

    刻意不复用项目里的 MapLoader —— 那是 C# 的, 而这是个独立的检查脚本。
    YAML 子集足够简单 (两空格缩进的键值对), 用正则就够。
    """
    with io.open(path, encoding="utf-8") as f:
        text = f.read()

    guns = []
    # 按"两个空格 + 非空白 + 冒号结尾"切块
    for block in re.split(r"\n  (?=\S)", text):
        def grab(key: str) -> str | None:
            m = re.search(rf"^\s*{key}:\s*([\w.\-]+)", block, re.M)
            return m.group(1) if m else None

        rpm = grab("rpm")
        add = grab("spread_add_per_shot")
        rec = grab("spread_recovery")
        base = grab("spread_base")
        smax = grab("spread_max")
        slot = grab("slot")

        # 只要"有散布三件套 + 射速"的条目 (近战没有这些)
        if not (rpm and add and rec and base):
            continue

        # display_name 单独取: 它带引号, 而且**在块内缩进 4 格**,
        # 而上面的 grab() 只匹配"行首任意空格 + key:", 对引号值也能匹配 ——
        # 但块本身是按"\n  (两空格) + 非空白"切的, 武器条目的键名行是
        # "  KVR-9 锐隼 / KVR-9:" 这种**带空格的名字**, 切分没问题;
        # 真正的问题是 display_name 出现在键名行之后, 需要确保它在同一个块里。
        nm = grab("display_name")
        name = nm.strip('"') if nm else None
        if not name:
            # 退而求其次: 用键名行的前半段 (斜杠前是中文名)
            head = re.match(r"\s*([^\s:][^:]*)", block)
            name = head.group(1).strip() if head else "?"
            if " / " in name:
                name = name.split(" / ")[0].strip()

        guns.append({
            "name": name,
            "slot": slot or "?",
            "rpm": float(rpm),
            "add": float(add),
            "rec": float(rec),
            "base": float(base),
            "max": float(smax) if smax else None,
        })
    return guns


def analyse(g: dict) -> dict:
    """算每发恢复量与净增益, 并模拟连发稳态。"""
    rpm = g["rpm"]
    if rpm <= 0:
        return {**g, "recPerShot": 0.0, "net": 0.0, "steady": g["base"], "verdict": "射速为 0"}

    # 每发之间隔多少物理帧
    frames_per_shot = PHYS_FPS / (rpm / 60.0)
    rec_per_shot = (g["rec"] / PHYS_FPS) * frames_per_shot
    net = g["add"] - rec_per_shot

    # 模拟: 一直按住左键, 看散布收敛到哪
    cur = g["base"]
    cap = g["max"] if g["max"] is not None else g["base"] * 10
    floor = g["base"] * 0.5
    n = max(1, int(round(frames_per_shot)))
    for _ in range(300):
        cur = min(cap, cur + g["add"])
        for _ in range(n):
            cur = max(floor, cur - g["rec"] / PHYS_FPS)

    if net <= 0:
        verdict = "涨不起来 (恢复 >= 增益) —— 连发无惩罚"
    elif cur >= cap * 0.98:
        verdict = f"会顶到上限 {cap:.1f}° —— 可能太飘"
    else:
        verdict = f"稳态约 {cur:.2f}° (基准 {g['base']:.2f}° 的 {cur / g['base']:.1f} 倍)"

    return {**g, "recPerShot": rec_per_shot, "net": net, "steady": cur, "verdict": verdict}


def main() -> int:
    if not os.path.exists(YAML):
        print(f"找不到 {YAML}", file=sys.stderr)
        return 1

    guns = [analyse(g) for g in parse_weapons(YAML)]
    if not guns:
        print("没解析出任何带散布参数的武器", file=sys.stderr)
        return 1

    print(f"{'武器':<22}{'槽':<11}{'RPM':>5}{'加/发':>7}{'恢复/发':>9}{'净/发':>8}  结论")
    print("-" * 96)

    bad = 0
    for g in guns:
        # 不用非 ASCII 符号: Windows 控制台默认 GBK, 打 ⚠ 会 UnicodeEncodeError
        flag = "" if g["net"] > 0 else "  <-- 问题"
        if g["net"] <= 0:
            bad += 1
        print(f"{g['name'][:20]:<22}{g['slot']:<11}{g['rpm']:>5.0f}"
              f"{g['add']:>7.2f}{g['recPerShot']:>9.3f}{g['net']:>+8.3f}  {g['verdict']}{flag}")

    print("-" * 96)
    print(f"共 {len(guns)} 把, 净增益 <= 0 的有 {bad} 把")

    if bad == len(guns):
        print()
        print("**全部武器的连发散布都涨不起来。**")
        print("这意味着 spread_max 达不到、spread_recovery 实际不起作用,")
        print('"连发压制被散布惩罚"这个手感机制是死的 (ISSUES_LOG §AD)。')
        print()
        print("修法方向 (尚未实施, 需要实测手感):")
        print("  1. 把 spread_recovery 的语义从 度/秒 改成 度/发 —— 根因修复")
        print("  2. 或保留 度/秒, 但让本脚本成为强制校验")
        print("  3. 无论如何都要在配表注释里写清单位 (已做)")
        return 1

    if bad > 0:
        print()
        print(f"有 {bad} 把枪的连发散布涨不起来, 检查是不是漏调了参数。")
        return 1

    print()
    print("全部武器的连发散布都能涨起来。")
    return 0


if __name__ == "__main__":
    sys.exit(main())