"""從 BossmodReborn 的障礙圖挑出深層迷宮的部分，打包成插件內嵌的 DeepDungeonLens/Radar/terrain.zip。

用法：python tools/radar_terrain_build.py <BossModReborn repo 路徑>
輸出：maplist.json（區域→條目，順序照來源：執行期取第一個包含本人位置的條目）＋去重複的 1bpp .bmp。
時間戳固定，來源沒變時輸出逐位元組相同（同一版 zlib）。
"""
import json
import re
import struct
import sys
import zipfile
from pathlib import Path

HERE = Path(__file__).resolve().parent.parent
OUT = HERE / "DeepDungeonLens" / "Radar" / "terrain.zip"
DATA_IDS = HERE / "DeepDungeonLens" / "util" / "DataIds.cs"


def territories() -> list[int]:
    src = DATA_IDS.read_text(encoding="utf-8-sig")
    out: list[int] = []
    for name in ("PalaceOfTheDead", "HeavenOnHigh", "EurekaOrthos", "PilgrimsTraverse"):
        body = re.search(name + r"MapIds = new\(\)\s*\{([^}]*)\}", src).group(1)
        out += [int(x) for x in re.findall(r"\d+", body)]
    return out


def main() -> int:
    src = Path(sys.argv[1]) / "BossMod" / "Pathfinding" / "ObstacleMaps"
    by_zone: dict[int, list] = {}
    for key, entries in json.loads((src / "maplist.json").read_text(encoding="utf-8-sig")).items():
        by_zone.setdefault(int(key.split(".")[0]), []).append(entries)

    files: dict[bytes, str] = {}
    listing: dict[str, list] = {}
    missing = []
    for zone in territories():
        groups = by_zone.get(zone, [])
        if not groups:
            missing.append(zone)
            continue
        assert len(groups) == 1, f"區域 {zone} 有多個副本鍵，執行期只用區域查會混在一起"
        rows = listing[str(zone)] = []
        for e in groups[0]:
            data = (src / e["Filename"]).read_bytes()
            name = files.setdefault(data, e["Filename"])
            w, h = struct.unpack("<ii", data[18:26])
            res = struct.unpack("<i", data[38:42])[0]
            print(f"{zone} {name} {w}x{-h} {1024 / res:g}y/px")
            rows.append({
                "File": name,
                "Min": [e["MinBoundsX"], e["MinBoundsY"], e["MinBoundsZ"]],
                "Max": [e["MaxBoundsX"], e["MaxBoundsY"], e["MaxBoundsZ"]],
                "Origin": [e["OriginX"], e["OriginZ"]],
            })

    with zipfile.ZipFile(OUT, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        def add(name: str, data: bytes) -> None:
            info = zipfile.ZipInfo(name, (1980, 1, 1, 0, 0, 0))
            info.compress_type = zipfile.ZIP_DEFLATED
            z.writestr(info, data, compresslevel=9)
        add("maplist.json", json.dumps(listing, separators=(",", ":")).encode())
        for data, name in files.items():
            add(name, data)
    print(f"{OUT.name}：{len(listing)} 個區域、{len(files)} 張圖、{OUT.stat().st_size:,} 位元組；沒有圖的區域：{missing}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
