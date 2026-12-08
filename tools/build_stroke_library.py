#!/usr/bin/env python3
"""Build compact offline canonical Chinese stroke-order dataset (strokes_zh.json)
from MakeMeAHanzi open-source medians data (filtered to GB2312 Level-1 common 3,755 chars).

Output format:
  {
    "meta": { "source": "MakeMeAHanzi medians (GB2312 Level-1)", "grid": 100, "count": N },
    "chars": {
      "科": [ [[x0,y0],[x1,y1],...], ... ],
      ...
    }
  }
Coordinates are normalized integers in [0..100] with +X right and +Y down
(aligned directly with the Micro850 Writing Coordinate System).
"""

from __future__ import annotations

import json
import math
import urllib.request
from pathlib import Path
from typing import List, Set, Tuple

URLS = [
    "https://cdn.jsdelivr.net/gh/skishore/makemeahanzi@master/graphics.txt",
    "https://raw.githubusercontent.com/skishore/makemeahanzi/master/graphics.txt",
]


def gb2312_level1_chars() -> Set[str]:
    """Return the standard 3,755 GB2312 Level-1 common Simplified Chinese characters."""
    chars: Set[str] = set()
    for hi in range(0xB0, 0xD8):
        for lo in range(0xA1, 0xFF):
            if hi == 0xD7 and lo > 0xF9:
                break
            try:
                ch = bytes([hi, lo]).decode("gb2312")
                chars.add(ch)
            except UnicodeDecodeError:
                pass
    # Ensure essential characters like 〇 / 科大 / 湖南科技大学 / 福 / 龙 / 中 are always included
    chars.update("湖南科技大学中福龙工控智造自动化写字机零一二三四五六七八九十")
    return chars


def dp_simplify(pts: List[Tuple[float, float]], eps: float) -> List[Tuple[float, float]]:
    if len(pts) <= 2:
        return pts
    ax, ay = pts[0]
    bx, by = pts[-1]
    dx, dy = bx - ax, by - ay
    seg_len = math.hypot(dx, dy)
    max_d = -1.0
    max_i = 0
    for i in range(1, len(pts) - 1):
        px, py = pts[i]
        if seg_len < 1e-6:
            d = math.hypot(px - ax, py - ay)
        else:
            d = abs(dy * px - dx * py + bx * ay - by * ax) / seg_len
        if d > max_d:
            max_d = d
            max_i = i
    if max_d > eps:
        left = dp_simplify(pts[: max_i + 1], eps)
        right = dp_simplify(pts[max_i:], eps)
        return left[:-1] + right
    return [pts[0], pts[-1]]


def download_graphics() -> str:
    last_err = None
    for url in URLS:
        try:
            print(f"Fetching {url} ...")
            req = urllib.request.Request(url, headers={"User-Agent": "Micro850-StrokeBuilder/1.0"})
            with urllib.request.urlopen(req, timeout=45) as resp:
                data = resp.read().decode("utf-8")
                print(f"Downloaded {len(data)} bytes from {url}")
                return data
        except Exception as exc:
            print(f"Failed {url}: {exc}")
            last_err = exc
    raise RuntimeError(f"Could not download MakeMeAHanzi graphics.txt: {last_err}")


def main() -> None:
    repo_root = Path(__file__).resolve().parent.parent
    out_path = repo_root / "hmi" / "project" / "WriteMatches" / "ProjectFiles" / "web" / "data" / "strokes_zh.json"
    out_path.parent.mkdir(parents=True, exist_ok=True)

    target_set = gb2312_level1_chars()
    raw_lines = download_graphics().splitlines()

    chars_map = {}
    for line in raw_lines:
        line = line.strip()
        if not line:
            continue
        item = json.loads(line)
        ch = item.get("character")
        if ch not in target_set:
            continue
        medians = item.get("medians") or []
        if not medians:
            continue

        # MakeMeAHanzi coordinates: X in [0..1024], Y in [-124..900] with +Y UP.
        # Convert to writing coords: X in [0..100] right, Y in [0..100] down.
        norm_strokes = []
        all_pts = []
        for stroke in medians:
            if len(stroke) < 2:
                continue
            pts = [(float(p[0]), 900.0 - float(p[1])) for p in stroke]
            all_pts.extend(pts)
            norm_strokes.append(pts)

        if not all_pts:
            continue

        # Normalize per-character box while preserving aspect ratio (fit inside [6..94] x [6..94])
        min_x = min(p[0] for p in all_pts)
        max_x = max(p[0] for p in all_pts)
        min_y = min(p[1] for p in all_pts)
        max_y = max(p[1] for p in all_pts)
        span = max(max_x - min_x, max_y - min_y, 200.0)
        scale = 88.0 / span
        ox = 50.0 - ((min_x + max_x) * 0.5) * scale
        oy = 50.0 - ((min_y + max_y) * 0.5) * scale

        compact_strokes = []
        for pts in norm_strokes:
            scaled = [(x * scale + ox, y * scale + oy) for (x, y) in pts]
            simp = dp_simplify(scaled, eps=2.6)
            int_pts = [[max(0, min(100, int(round(x)))), max(0, min(100, int(round(y))))] for (x, y) in simp]
            # Deduplicate consecutive identical points
            dedup = [int_pts[0]]
            for pt in int_pts[1:]:
                if pt != dedup[-1]:
                    dedup.append(pt)
            if len(dedup) >= 2:
                compact_strokes.append(dedup)

        if compact_strokes:
            chars_map[ch] = compact_strokes

    payload = {
        "meta": {
            "source": "MakeMeAHanzi canonical medians (GB2312 Level-1)",
            "grid": 100,
            "count": len(chars_map),
        },
        "chars": chars_map,
    }
    out_text = json.dumps(payload, ensure_ascii=False, separators=(",", ":"))
    out_path.write_text(out_text, encoding="utf-8")
    print(f"Wrote {out_path} ({len(chars_map)} chars, {out_path.stat().st_size / 1024:.1f} KB)")
    for sample in ["科", "大", "中", "福", "湖", "南"]:
        s = chars_map.get(sample)
        print(f"  Sample '{sample}': {len(s) if s else 0} strokes")


if __name__ == "__main__":
    main()
