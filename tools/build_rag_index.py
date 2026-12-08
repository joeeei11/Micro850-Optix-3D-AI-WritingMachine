#!/usr/bin/env python3
"""Build offline Lightweight Multimodal RAG index (rag_index.json) and deploy visual media assets
into hmi/project/WriteMatches/ProjectFiles/web/rag_media/ for Optix 1.4.0.938 (ADR-0008).

Indexes:
  - GLOSSARY.md
  - docs/adr/0001..0008
  - docs/guides/*.md
  - docs/references/optix-1.4-gotchas.md, docs/env/rockwell-toolchain.md
  - plc/vars/Optix_GlobalVars.csv
  - plc/st/Draw_HNUST.st (section-level logic & interlocks)
  - 8 Multimodal Engineering Diagrams & 3D Renders with rich metadata & retrieval tags
"""

from __future__ import annotations

import json
import re
import shutil
from pathlib import Path
from typing import Dict, List

MEDIA_CATALOG = [
    {
        "id": "media_blender_3d",
        "src": "hmi/assets/previews/writing_machine_blender_render.png",
        "filename": "writing_machine_blender_render.png",
        "title": "Micro850 十字滑台写字机 3D 机械装配渲染图",
        "caption": "Blender 5.3 构建的高精度十字滑台写字机模型：BaseFrame 底座、2020/4040 铝型材立柱、AxisY 下层十字滑台、AxisX 上层工作台与 PaperBed、AxisZ 立柱笔架、SC8UU 滑块、T8 丝杆与 NEMA17 步进电机。",
        "tags": ["3d", "blender", "glb", "十字滑台", "机械结构", "模型", "axisx", "axisy", "axisz", "paperbed", "数字孪生", "步进电机", "丝杆", "导轨"],
    },
    {
        "id": "media_z_leadscrew",
        "src": "hmi/assets/z_leadscrew_backdrop.svg",
        "filename": "z_leadscrew_backdrop.svg",
        "title": "Z 轴丝杆极性与三层示教标定原理图",
        "caption": "展示 Z 轴（Axis3）物理极性（+Z 向上往顶层，-Z 向下往纸面底层，默认 Z_DOWN=-20.0），以及 DI-24/25 点动、DI-26 两点记录、DI-27 自动计算中层 Z_Mid 并归中的原理。",
        "tags": ["z轴", "示教", "标定", "di-24", "di-25", "di-26", "di-27", "z_bottom", "z_mid", "z_top", "z_down", "抬笔", "落笔", "对刀", "丝杆", "极性"],
    },
    {
        "id": "media_xy_grid",
        "src": "hmi/assets/xy_grid_backdrop.svg",
        "filename": "xy_grid_backdrop.svg",
        "title": "XY 书写坐标系与 HNUST 25 节点轨迹底图",
        "caption": "以 DI-19 原地置零点 (0,0,0) 为原点，+X 向右（0..80mm）、+Y 向下（0..60mm）的书写坐标系，含 HNUST 8 笔 25 节点工程折线字形布局。",
        "tags": ["xy", "坐标系", "hnust", "轨迹", "di-23", "di-19", "置零", "原点", "斜线", "画幅", "pos1", "pos2"],
    },
    {
        "id": "media_screen01",
        "src": "hmi/assets/previews/01_main_light.png",
        "filename": "01_main_light.png",
        "title": "HMI 01 主监控与作业画面预览",
        "caption": "Optix 画面 01：XY 实时轨迹监控、HNUST 与“中”字双作业触发、上电置零（DI-19）与故障复位（DI-20）以及顶部急停 E-STOP（DI-21）。",
        "tags": ["screen01", "主监控", "作业", "急停", "estop", "di-21", "di-20", "di-22", "中字", "canstart", "互锁", "do-18"],
    },
    {
        "id": "media_screen02",
        "src": "hmi/assets/previews/02_z_cal_light.png",
        "filename": "02_z_cal_light.png",
        "title": "HMI 02 Z 轴示教标定与手动调试画面",
        "caption": "Optix 画面 02：Z 轴四键示教标定界面（点动上下、记录两点、自动归中 Z_Mid、标定步长与 ZCurPos 实时显示）。",
        "tags": ["screen02", "z轴", "示教", "标定", "点动", "jog", "calrecord", "calgomid", "zcalready"],
    },
    {
        "id": "media_screen03",
        "src": "hmi/assets/previews/03_params_io_light.png",
        "filename": "03_params_io_light.png",
        "title": "HMI 03 工艺参数与硬件 I/O 诊断画面",
        "caption": "Optix 画面 03：在线调参（OriginX/Y、CharW/H/Gap、T_XY/T_Z/T_Gap 延时）与 DI-19~27 / DO-18 / 三轴 Status/Done 硬件诊断表。",
        "tags": ["screen03", "工艺参数", "io", "诊断", "di-19", "di-27", "do-18", "status", "done", "延时", "cip", "标签", "变量"],
    },
    {
        "id": "media_screen04",
        "src": "hmi/assets/previews/04_digital_twin_light.png",
        "filename": "04_digital_twin_light.png",
        "title": "HMI 04 3D 数字孪生实时仿真画面",
        "caption": "Optix 画面 04：嵌入 WebBrowser 的本地离线 Three.js 3D 写字机视图（127.0.0.1:8765）、视角预设、离线演示与右侧原生快捷控制及热重载按钮。",
        "tags": ["screen04", "数字孪生", "3d", "webbrowser", "three.js", "8765", "热重载", "墨迹", "离线演示"],
    },
    {
        "id": "media_screen05",
        "src": "hmi/assets/previews/05_ai_writer_light.png",
        "filename": "05_ai_writer_light.png",
        "title": "HMI 05 AI 智能书写与两阶段安全下发画面",
        "caption": "Optix 画面 05：Codex 极简流式对话规划 + 3,755 常用汉字离线标准笔顺库 + 2D/3D 虚拟试写预览 + 右侧 Optix 原生确认下发至 100 节点动态通道。",
        "tags": ["screen05", "ai", "智能书写", "llm", "流式", "笔顺", "动态轨迹", "两阶段", "hmi_dyn", "codex"],
    },
]


def split_markdown_sections(text: str, source_name: str, category: str) -> List[Dict]:
    lines = text.splitlines()
    chunks: List[Dict] = []
    cur_heading = source_name
    cur_buf: List[str] = []

    def flush() -> None:
        body = "\n".join(cur_buf).strip()
        if len(body) < 25:
            return
        if len(body) <= 750:
            chunks.append({
                "source": source_name,
                "category": category,
                "title": cur_heading,
                "content": body,
            })
        else:
            start = 0
            part = 1
            while start < len(body):
                end = min(len(body), start + 680)
                if end < len(body):
                    nl = body.rfind("\n", start + 350, end)
                    if nl > start:
                        end = nl
                seg = body[start:end].strip()
                if len(seg) >= 25:
                    chunks.append({
                        "source": source_name,
                        "category": category,
                        "title": f"{cur_heading} ({part})",
                        "content": seg,
                    })
                    part += 1
                if end >= len(body):
                    break
                start = max(start + 1, end - 90)

    for line in lines:
        m = re.match(r"^(#{1,3})\s+(.+)$", line.strip())
        if m:
            flush()
            cur_heading = m.group(2).strip()
            cur_buf = []
        else:
            cur_buf.append(line)
    flush()
    return chunks


def extract_st_chunks(st_path: Path) -> List[Dict]:
    text = st_path.read_text(encoding="utf-8")
    sections = re.split(r"\(\*\s*={4,}\s*([^*]+?)\s*={4,}\s*\*\)", text)
    chunks: List[Dict] = []
    for i in range(1, len(sections), 2):
        title = sections[i].strip()
        body = sections[i + 1].strip() if i + 1 < len(sections) else ""
        if not body:
            continue
        compact = body[:740] + ("\n..." if len(body) > 740 else "")
        chunks.append({
            "source": "plc/st/Draw_HNUST.st",
            "category": "PLC_ST",
            "title": f"Draw_HNUST.st · {title}",
            "content": compact,
        })
    return chunks


def extract_csv_chunk(csv_path: Path, title: str) -> List[Dict]:
    lines = [ln.strip() for ln in csv_path.read_text(encoding="utf-8").splitlines() if ln.strip()]
    header = lines[0] if lines else ""
    rows = lines[1:]
    chunks: List[Dict] = []
    batch_size = 15
    for idx in range(0, len(rows), batch_size):
        seg = "\n".join([header] + rows[idx:idx + batch_size])
        chunks.append({
            "source": f"plc/vars/{csv_path.name}",
            "category": "PLC_TAGS",
            "title": f"{title} ({idx + 1}~{min(len(rows), idx + batch_size)})",
            "content": seg,
        })
    return chunks


def match_media_ids(title: str, content: str) -> List[str]:
    blob = (title + " " + content).lower()
    hits = []
    for m in MEDIA_CATALOG:
        score = sum(1 for t in m["tags"] if t in blob)
        if score >= 2:
            hits.append((score, m["id"]))
    hits.sort(reverse=True)
    return [h[1] for h in hits[:2]]


def main() -> None:
    repo_root = Path(__file__).resolve().parent.parent
    web_root = repo_root / "hmi" / "project" / "WriteMatches" / "ProjectFiles" / "web"
    media_dir = web_root / "rag_media"
    media_dir.mkdir(parents=True, exist_ok=True)
    out_path = web_root / "data" / "rag_index.json"
    out_path.parent.mkdir(parents=True, exist_ok=True)

    media_entries = []
    for item in MEDIA_CATALOG:
        src = repo_root / item["src"]
        if src.exists():
            dst = media_dir / item["filename"]
            shutil.copy2(src, dst)
            media_entries.append({
                "id": item["id"],
                "url": f"./rag_media/{item['filename']}",
                "title": item["title"],
                "caption": item["caption"],
                "tags": item["tags"],
            })

    raw_chunks: List[Dict] = []
    md_sources = [
        (repo_root / "GLOSSARY.md", "GLOSSARY.md", "GLOSSARY"),
        (repo_root / "docs" / "env" / "rockwell-toolchain.md", "docs/env/rockwell-toolchain.md", "ENV"),
        (repo_root / "docs" / "references" / "optix-1.4-gotchas.md", "docs/references/optix-1.4-gotchas.md", "REFERENCE"),
    ]
    for p in sorted((repo_root / "docs" / "adr").glob("*.md")):
        md_sources.append((p, f"docs/adr/{p.name}", "ADR"))
    for p in sorted((repo_root / "docs" / "guides").glob("*.md")):
        md_sources.append((p, f"docs/guides/{p.name}", "GUIDE"))

    for path, rel, cat in md_sources:
        if path.exists():
            raw_chunks.extend(split_markdown_sections(path.read_text(encoding="utf-8"), rel, cat))

    st_path = repo_root / "plc" / "st" / "Draw_HNUST.st"
    if st_path.exists():
        raw_chunks.extend(extract_st_chunks(st_path))

    optix_csv = repo_root / "plc" / "vars" / "Optix_GlobalVars.csv"
    if optix_csv.exists():
        raw_chunks.extend(extract_csv_chunk(optix_csv, "Micro850 Optix HMI_* 全局变量表"))

    for m in media_entries:
        raw_chunks.append({
            "source": m["url"],
            "category": "MEDIA",
            "title": m["title"],
            "content": m["caption"] + "\n关键词：" + "、".join(m["tags"]),
            "mediaIds": [m["id"]],
        })

    indexed_chunks = []
    for i, ch in enumerate(raw_chunks, start=1):
        mids = ch.get("mediaIds") or match_media_ids(ch["title"], ch["content"])
        indexed_chunks.append({
            "id": f"doc_{i:03d}",
            "source": ch["source"],
            "category": ch["category"],
            "title": ch["title"],
            "content": ch["content"],
            "mediaIds": mids,
            "isCustom": False,
        })

    payload = {
        "meta": {
            "version": "1.0",
            "chunkCount": len(indexed_chunks),
            "mediaCount": len(media_entries),
            "docSources": sorted(set(c["source"] for c in indexed_chunks)),
        },
        "media": media_entries,
        "chunks": indexed_chunks,
    }
    out_path.write_text(json.dumps(payload, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
    print(f"Built RAG index: {out_path} ({len(indexed_chunks)} chunks, {len(media_entries)} media cards, {out_path.stat().st_size / 1024:.1f} KB)")


if __name__ == "__main__":
    main()
