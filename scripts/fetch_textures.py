"""
从 Poly Haven (CC0, 公有领域) 拉取灰盒材质贴图到本项目 assets/textures/。
只使用开源可商用素材；所有名称/地图/数值仍为原创。
用法: python -I scripts/fetch_textures.py
"""
import json, os, sys, urllib.request, hashlib

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
RAW = os.path.join(ROOT, "assets", "textures", "raw")
GAME = os.path.join(ROOT, "assets", "textures", "game")
CREDITS = os.path.join(ROOT, "assets", "textures", "CREDITS.md")
SIZE = "1k"

# 贴图用途 -> (polyhaven 素材名, 平铺米数)
TEXTURES = {
    "tex_concrete_floor":  ("concrete_floor_painted", 4.0),
    "tex_asphalt":         ("asphalt_02", 5.0),
    "tex_wall_concrete":   ("concrete_block_wall_02", 3.0),
    "tex_wall_plaster":    ("worn_plaster_wall", 3.0),
    "tex_metal_rust":      ("rusty_corrugated_iron", 3.0),
    "tex_crate_wood":      ("brown_planks_04", 2.0),
    "tex_metal_plate":     ("metal_plate_02", 2.0),
    "tex_floor_tiles":     ("blue_floor_tiles_01", 3.0),
    "tex_grate":           ("metal_grate_rusty", 2.0),
}

LICENSE = """# 贴图素材来源 / Texture Credits

全部贴图为 **CC0 公有领域**，来源 Poly Haven (https://polyhaven.com)。
CC0 允许商用、修改、再分发，无需署名（此处仍列出来源以便审计）。

| 项目内文件 | Poly Haven 素材 | 许可 | 用途 |
|---|---|---|---|
"""

def fetch(url, dest):
    if os.path.exists(dest) and os.path.getsize(dest) > 1000:
        return "cached"
    req = urllib.request.Request(url, headers={"User-Agent": "IronFlowProto/1.0"})
    with urllib.request.urlopen(req, timeout=60) as r:
        data = r.read()
    with open(dest, "wb") as f:
        f.write(data)
    return f"{len(data)//1024}KB"

def main():
    os.makedirs(RAW, exist_ok=True)
    os.makedirs(GAME, exist_ok=True)
    rows = []
    for out_name, (asset, tile) in TEXTURES.items():
        try:
            with urllib.request.urlopen(
                urllib.request.Request(f"https://api.polyhaven.com/files/{asset}",
                                       headers={"User-Agent": "IronFlowProto/1.0"}),
                timeout=60) as r:
                manifest = json.load(r)
        except Exception as e:
            print(f"[skip] {asset}: manifest failed {e}")
            continue
        dnode = manifest.get("Diffuse", {}).get(SIZE, {}).get("jpg")
        nnode = manifest.get("nor_gl", {}).get(SIZE, {}).get("jpg")
        rnode = manifest.get("Rough", {}).get(SIZE, {}).get("jpg")
        if not dnode:
            print(f"[skip] {asset}: no diffuse")
            continue
        try:
            s1 = fetch(dnode["url"], os.path.join(RAW, f"{out_name}_diff.jpg"))
            s2 = fetch(nnode["url"], os.path.join(RAW, f"{out_name}_nor.jpg")) if nnode else "n/a"
            s3 = fetch(rnode["url"], os.path.join(RAW, f"{out_name}_rough.jpg")) if rnode else "n/a"
        except Exception as e:
            print(f"[skip] {asset}: download failed {e}")
            continue
        rows.append((out_name, asset, tile, s1, s2, s3))
        print(f"[ok] {out_name} <- {asset}  diff={s1} nor={s2} rough={s3}")

    with open(CREDITS, "w", encoding="utf-8") as f:
        f.write(LICENSE)
        f.write("|---|---|---|---|---|---|---|\n")
        for out_name, asset, tile, s1, s2, s3 in rows:
            f.write(f"| `{out_name}_*.jpg` | [{asset}](https://polyhaven.com/a/{asset}) | CC0 | 平铺 {tile}m | {s1}/{s2}/{s3} |\n")
        f.write("\n说明：`raw/` 为原始下载；`game/` 为经 `scripts/import_textures.py` 处理后的\n"
                "游戏用贴图（压缩为 VRAM 压缩格式 / 调整导入参数），由 Godot 直接引用。\n")
    print(f"\nwrote {CREDITS}")

if __name__ == "__main__":
    main()
