#!/usr/bin/env python3
"""Generate a Blender-importable glTF 2.0 binary (.glb) for the Micro850 Cross-Stage Writing Machine.

Obeys the Kinematic Node Contract (GLOSSARY.md & ADR-0006):
  - Real metric units: 1.0 m = 1000 mm (glTF right-handed Y-up: +X = writing +X, +Z = writing +Y, +Y = writing +Z)
  - Fixed BaseFrame + rear vertical Z-column
  - Moving cross-stage hierarchy: AxisY -> AxisX -> PaperBed
      * PaperBed local origin (0, 0, 0) lies directly on the paper top surface at writing (0, 0)
      * AxisY translates along glTF Z (-Pos2 * 0.001)
      * AxisX translates along glTF X (-Pos1 * 0.001)
  - Fixed-column vertical pen carriage: AxisZ
      * At rest (Z = Z_Bottom), pen nib tip touches PaperBed (Y = 0.0652 m) at world (0, 0.0652, 0)
      * Moves vertically along glTF +Y (+lift_mm * 0.001)

Outputs:
  - hmi/assets/writing_machine.glb (master asset)
  - hmi/project/WriteMatches/ProjectFiles/web/models/writing_machine.glb (deployed copy)
"""

from __future__ import annotations

import json
import math
import shutil
import struct
from pathlib import Path
from typing import Dict, List, Tuple

MM = 0.001  # 1 mm = 0.001 m
PAPER_TOP_Y = 65.2 * MM


class MeshBuilder:
    """Collects triangle primitives grouped by material index."""

    def __init__(self) -> None:
        self.by_mat: Dict[int, Tuple[List[float], List[float], List[int]]] = {}

    def _bucket(self, mat_idx: int) -> Tuple[List[float], List[float], List[int]]:
        if mat_idx not in self.by_mat:
            self.by_mat[mat_idx] = ([], [], [])
        return self.by_mat[mat_idx]

    def add_box(
        self,
        cx: float,
        cy: float,
        cz: float,
        sx: float,
        sy: float,
        sz: float,
        mat_idx: int,
    ) -> None:
        """Add an axis-aligned box centered at (cx, cy, cz) with size (sx, sy, sz) in mm."""
        pos, norm, idx = self._bucket(mat_idx)
        hx, hy, hz = sx * 0.5 * MM, sy * 0.5 * MM, sz * 0.5 * MM
        ox, oy, oz = cx * MM, cy * MM, cz * MM

        faces = [
            # +X
            ((1, 0, 0), [(hx, -hy, hz), (hx, -hy, -hz), (hx, hy, -hz), (hx, hy, hz)]),
            # -X
            ((-1, 0, 0), [(-hx, -hy, -hz), (-hx, -hy, hz), (-hx, hy, hz), (-hx, hy, -hz)]),
            # +Y
            ((0, 1, 0), [(-hx, hy, hz), (hx, hy, hz), (hx, hy, -hz), (-hx, hy, -hz)]),
            # -Y
            ((0, -1, 0), [(-hx, -hy, -hz), (hx, -hy, -hz), (hx, -hy, hz), (-hx, -hy, hz)]),
            # +Z
            ((0, 0, 1), [(-hx, -hy, hz), (hx, -hy, hz), (hx, hy, hz), (-hx, hy, hz)]),
            # -Z
            ((0, 0, -1), [(hx, -hy, -hz), (-hx, -hy, -hz), (-hx, hy, -hz), (hx, hy, -hz)]),
        ]
        for (nx, ny, nz), verts in faces:
            base = len(pos) // 3
            for vx, vy, vz in verts:
                pos.extend((ox + vx, oy + vy, oz + vz))
                norm.extend((float(nx), float(ny), float(nz)))
            idx.extend((base, base + 1, base + 2, base, base + 2, base + 3))

    def add_cylinder_y(
        self,
        cx: float,
        y0: float,
        y1: float,
        cz: float,
        r_bottom: float,
        r_top: float,
        mat_idx: int,
        segments: int = 24,
    ) -> None:
        """Add a vertical cylinder or frustum/cone along Y from y0 to y1 (all in mm)."""
        pos, norm, idx = self._bucket(mat_idx)
        ox, oz = cx * MM, cz * MM
        ya, yb = y0 * MM, y1 * MM
        rb, rt = r_bottom * MM, r_top * MM
        dy = yb - ya
        dr = rb - rt
        slope_len = math.hypot(dy, dr) or 1.0
        ny_side = dr / slope_len
        nr_side = dy / slope_len

        # Side quads
        for i in range(segments):
            a0 = 2.0 * math.pi * i / segments
            a1 = 2.0 * math.pi * (i + 1) / segments
            c0, s0 = math.cos(a0), math.sin(a0)
            c1, s1 = math.cos(a1), math.sin(a1)

            base = len(pos) // 3
            pts = [
                (ox + rb * c0, ya, oz + rb * s0, c0 * nr_side, ny_side, s0 * nr_side),
                (ox + rb * c1, ya, oz + rb * s1, c1 * nr_side, ny_side, s1 * nr_side),
                (ox + rt * c1, yb, oz + rt * s1, c1 * nr_side, ny_side, s1 * nr_side),
                (ox + rt * c0, yb, oz + rt * s0, c0 * nr_side, ny_side, s0 * nr_side),
            ]
            for px, py, pz, nx, ny, nz in pts:
                pos.extend((px, py, pz))
                norm.extend((nx, ny, nz))
            # Outward winding for Y-up right-handed coordinates
            idx.extend((base, base + 2, base + 1, base, base + 3, base + 2))

        # Bottom cap
        if rb > 1e-6:
            center_idx = len(pos) // 3
            pos.extend((ox, ya, oz))
            norm.extend((0.0, -1.0, 0.0))
            for i in range(segments):
                a = 2.0 * math.pi * i / segments
                pos.extend((ox + rb * math.cos(a), ya, oz + rb * math.sin(a)))
                norm.extend((0.0, -1.0, 0.0))
            for i in range(segments):
                nxt = (i + 1) % segments
                idx.extend((center_idx, center_idx + 1 + i, center_idx + 1 + nxt))

        # Top cap
        if rt > 1e-6:
            center_idx = len(pos) // 3
            pos.extend((ox, yb, oz))
            norm.extend((0.0, 1.0, 0.0))
            for i in range(segments):
                a = 2.0 * math.pi * i / segments
                pos.extend((ox + rt * math.cos(a), yb, oz + rt * math.sin(a)))
                norm.extend((0.0, 1.0, 0.0))
            for i in range(segments):
                nxt = (i + 1) % segments
                idx.extend((center_idx, center_idx + 1 + nxt, center_idx + 1 + i))

    def add_cylinder_x(
        self,
        x0: float,
        x1: float,
        cy: float,
        cz: float,
        radius: float,
        mat_idx: int,
        segments: int = 16,
    ) -> None:
        """Add a horizontal rod/rail along X from x0 to x1 (mm)."""
        pos, norm, idx = self._bucket(mat_idx)
        xa, xb = x0 * MM, x1 * MM
        oy, oz = cy * MM, cz * MM
        r = radius * MM
        for i in range(segments):
            a0 = 2.0 * math.pi * i / segments
            a1 = 2.0 * math.pi * (i + 1) / segments
            c0, s0 = math.cos(a0), math.sin(a0)
            c1, s1 = math.cos(a1), math.sin(a1)
            base = len(pos) // 3
            pts = [
                (xa, oy + r * c0, oz + r * s0, 0.0, c0, s0),
                (xb, oy + r * c0, oz + r * s0, 0.0, c0, s0),
                (xb, oy + r * c1, oz + r * s1, 0.0, c1, s1),
                (xa, oy + r * c1, oz + r * s1, 0.0, c1, s1),
            ]
            for px, py, pz, nx, ny, nz in pts:
                pos.extend((px, py, pz))
                norm.extend((nx, ny, nz))
            idx.extend((base, base + 1, base + 2, base, base + 2, base + 3))

    def add_cylinder_z(
        self,
        cx: float,
        cy: float,
        z0: float,
        z1: float,
        radius: float,
        mat_idx: int,
        segments: int = 16,
    ) -> None:
        """Add a horizontal rod/rail along Z from z0 to z1 (mm)."""
        pos, norm, idx = self._bucket(mat_idx)
        ox, oy = cx * MM, cy * MM
        za, zb = z0 * MM, z1 * MM
        r = radius * MM
        for i in range(segments):
            a0 = 2.0 * math.pi * i / segments
            a1 = 2.0 * math.pi * (i + 1) / segments
            c0, s0 = math.cos(a0), math.sin(a0)
            c1, s1 = math.cos(a1), math.sin(a1)
            base = len(pos) // 3
            pts = [
                (ox + r * c0, oy + r * s0, za, c0, s0, 0.0),
                (ox + r * c1, oy + r * s1, za, c1, s1, 0.0),
                (ox + r * c1, oy + r * s1, zb, c1, s1, 0.0),
                (ox + r * c0, oy + r * s0, zb, c0, s0, 0.0),
            ]
            for px, py, pz, nx, ny, nz in pts:
                pos.extend((px, py, pz))
                norm.extend((nx, ny, nz))
            idx.extend((base, base + 2, base + 1, base, base + 3, base + 2))


def build_materials() -> List[dict]:
    """Low-saturation industrial PBR materials matching 04_digital_twin_light.png."""
    def mat(name: str, rgba: Tuple[float, float, float, float], metallic: float, roughness: float) -> dict:
        return {
            "name": name,
            "pbrMetallicRoughness": {
                "baseColorFactor": list(rgba),
                "metallicFactor": metallic,
                "roughnessFactor": roughness,
            },
        }

    return [
        mat("AluminumBase",     (0.75, 0.79, 0.84, 1.0), 0.35, 0.45),  # 0: light anodized base
        mat("AluminumColumn",   (0.68, 0.73, 0.79, 1.0), 0.45, 0.40),  # 1: Z extrusion column
        mat("SteelRail",        (0.55, 0.60, 0.66, 1.0), 0.82, 0.25),  # 2: hardened linear rail / leadscrew
        mat("StepperDark",      (0.20, 0.25, 0.32, 1.0), 0.30, 0.55),  # 3: NEMA 17 stepper motor body
        mat("AxisYBlue",        (0.32, 0.51, 0.72, 1.0), 0.35, 0.42),  # 4: AxisY lower cross-stage anodized blue
        mat("AxisXPlate",       (0.84, 0.88, 0.92, 1.0), 0.25, 0.48),  # 5: AxisX upper table plate
        mat("PaperWhite",       (0.98, 0.985, 0.99, 1.0), 0.00, 0.88), # 6: crisp writing paper
        mat("PenCarriageBlue",  (0.23, 0.43, 0.61, 1.0), 0.35, 0.40),  # 7: AxisZ cantilever & carriage (#3B6E9C)
        mat("PenGripTeal",      (0.14, 0.51, 0.40, 1.0), 0.10, 0.50),  # 8: pen grip accent (#248266)
        mat("RubberFoot",       (0.16, 0.19, 0.23, 1.0), 0.05, 0.85),  # 9: dark rubber feet / nib tip
        mat("ClampBrass",       (0.42, 0.48, 0.56, 1.0), 0.65, 0.35),  # 10: clamping pins / fasteners
    ]


def build_meshes() -> Dict[str, MeshBuilder]:
    # --- 1. Fixed BaseFrame + rear Z-column ---
    base = MeshBuilder()
    # 4 rubber feet
    for fx in (-112.0, 112.0):
        for fz in (-110.0, 98.0):
            base.add_cylinder_y(fx, 0.0, 4.0, fz, 10.0, 10.0, mat_idx=9, segments=16)
    # Main aluminum base plate (260 x 18 x 240, Y=4..22)
    base.add_box(0.0, 13.0, -6.0, 260.0, 18.0, 240.0, mat_idx=0)
    # Base recessed bevel trim
    base.add_box(0.0, 22.5, -6.0, 248.0, 1.0, 228.0, mat_idx=1)

    # Lower Y linear rails (x = +-54 mm, z = -76..+96 mm, y = 27 mm)
    for rx in (-54.0, 54.0):
        base.add_cylinder_z(rx, 27.0, -76.0, 96.0, 4.0, mat_idx=2)
        # End rail supports
        base.add_box(rx, 26.5, -76.0, 16.0, 9.0, 10.0, mat_idx=3)
        base.add_box(rx, 26.5, 96.0, 16.0, 9.0, 10.0, mat_idx=3)
    # Y center leadscrew
    base.add_cylinder_z(0.0, 27.0, -76.0, 98.0, 3.2, mat_idx=2)
    # Y NEMA 17 stepper motor (front-center at z = +116 mm, or offset to left-front)
    base.add_box(0.0, 28.0, 116.0, 42.0, 42.0, 34.0, mat_idx=3)
    base.add_cylinder_z(0.0, 27.0, 96.0, 100.0, 8.0, mat_idx=2)

    # Rear vertical Z-column (centered at x=0, z=-100, width=42, depth=36, Y=22..214)
    base.add_box(0.0, 118.0, -100.0, 42.0, 192.0, 36.0, mat_idx=1)
    # Column mounting gussets
    base.add_box(-26.0, 38.0, -96.0, 10.0, 32.0, 28.0, mat_idx=3)
    base.add_box(26.0, 38.0, -96.0, 10.0, 32.0, 28.0, mat_idx=3)
    # Vertical Z linear rails on front face of column (z = -80, x = +-14, Y=30..208)
    for zx in (-14.0, 14.0):
        base.add_cylinder_y(zx, 30.0, 208.0, -80.0, 3.5, 3.5, mat_idx=2, segments=14)
    # Vertical Z leadscrew (x = 0, z = -80, Y=30..216)
    base.add_cylinder_y(0.0, 30.0, 216.0, -80.0, 3.0, 3.0, mat_idx=2, segments=14)
    # Top Z NEMA 17 stepper motor (Y=214..252)
    base.add_box(0.0, 233.0, -96.0, 42.0, 38.0, 42.0, mat_idx=3)

    # --- 2. AxisY (Lower cross-stage, moves along Z = -Pos2) ---
    axis_y = MeshBuilder()
    # Linear bearing blocks riding on Y rails
    for rx in (-54.0, 54.0):
        for bz in (-4.0, 64.0):
            axis_y.add_box(rx, 28.0, bz, 18.0, 14.0, 22.0, mat_idx=3)
    # Main anodized blue Y carriage plate (204 x 12 x 110, centered at x=0, z=30, Y=32..44)
    axis_y.add_box(0.0, 38.0, 30.0, 204.0, 12.0, 110.0, mat_idx=4)
    # Upper X linear rails mounted on AxisY (z = 30 +- 38 = -8, +68, x = -94..+94, Y=49)
    for rz in (-8.0, 68.0):
        axis_y.add_cylinder_x(-94.0, 94.0, 49.0, rz, 3.5, mat_idx=2)
        axis_y.add_box(-94.0, 48.0, rz, 8.0, 8.0, 12.0, mat_idx=3)
        axis_y.add_box(94.0, 48.0, rz, 8.0, 8.0, 12.0, mat_idx=3)
    # X center leadscrew
    axis_y.add_cylinder_x(-94.0, 98.0, 49.0, 30.0, 3.0, mat_idx=2)
    # X NEMA 17 stepper motor mounted on right side of AxisY
    axis_y.add_box(114.0, 46.0, 30.0, 32.0, 36.0, 36.0, mat_idx=3)

    # --- 3. AxisX (Upper cross-stage, child of AxisY, moves along X = -Pos1) ---
    axis_x = MeshBuilder()
    # Linear bearing blocks riding on X rails (centered around paper center x=40, z=30)
    for bx in (4.0, 76.0):
        for rz in (-8.0, 68.0):
            axis_x.add_box(bx, 50.0, rz, 20.0, 10.0, 14.0, mat_idx=3)
    # Upper aluminum worktable plate (132 x 10 x 96, centered at (40, 30), Y=54..64)
    axis_x.add_box(40.0, 59.0, 30.0, 132.0, 10.0, 96.0, mat_idx=5)
    # 4 corner paper-clamp knobs on table corners
    for cx in (-18.0, 98.0):
        for cz in (-12.0, 72.0):
            axis_x.add_cylinder_y(cx, 64.0, 67.5, cz, 3.2, 3.2, mat_idx=10, segments=12)

    # --- 4. PaperBed (Child of AxisX, node translation = [0, PAPER_TOP_Y, 0]) ---
    # Local Y=0 is the exact paper top surface! Writing area is x=0..80, z=0..60.
    paper = MeshBuilder()
    # Paper sheet (110 x 1.2 x 80, centered at (40, 30), local Y = -1.2..0.0)
    paper.add_box(40.0, -0.6, 30.0, 110.0, 1.2, 80.0, mat_idx=6)
    # Subtle origin reference dot at writing (0, 0) on paper surface
    paper.add_cylinder_y(0.0, 0.0, 0.15, 0.0, 1.2, 1.2, mat_idx=7, segments=12)

    # --- 5. AxisZ (Vertical pen carriage, node translation = [0, PAPER_TOP_Y, 0]) ---
    # Local (0, 0, 0) is the pen nib tip touching the paper at Z_Bottom!
    axis_z = MeshBuilder()
    # Tapered nib cone (tip at Y=0, widening to r=4.2 at Y=13)
    axis_z.add_cylinder_y(0.0, 0.0, 13.0, 0.0, 0.6, 4.2, mat_idx=9, segments=20)
    # Lower pen grip (teal)
    axis_z.add_cylinder_y(0.0, 13.0, 34.0, 0.0, 5.2, 5.4, mat_idx=8, segments=20)
    # Upper pen barrel (white/light)
    axis_z.add_cylinder_y(0.0, 34.0, 96.0, 0.0, 5.4, 5.4, mat_idx=6, segments=20)
    # Top cap (teal)
    axis_z.add_cylinder_y(0.0, 96.0, 106.0, 0.0, 5.4, 4.6, mat_idx=8, segments=20)
    # Pen clamp collar (blue)
    axis_z.add_box(0.0, 62.0, 0.0, 20.0, 22.0, 20.0, mat_idx=7)
    # Cantilever arm extending back to column carriage (z = 0..-74, Y = 54..70)
    axis_z.add_box(0.0, 62.0, -39.0, 16.0, 16.0, 74.0, mat_idx=7)
    # Vertical carriage block riding on Z rails (z = -78, Y = 44..80)
    axis_z.add_box(0.0, 62.0, -78.0, 46.0, 36.0, 22.0, mat_idx=7)

    return {
        "BaseFrame": base,
        "AxisY": axis_y,
        "AxisX": axis_x,
        "PaperBed": paper,
        "AxisZ": axis_z,
    }


def export_glb(output_path: Path) -> None:
    materials = build_materials()
    mesh_builders = build_meshes()

    bin_chunks = bytearray()
    buffer_views: List[dict] = []
    accessors: List[dict] = []
    meshes: List[dict] = []

    def append_bytes(data: bytes, target: int) -> int:
        # 4-byte alignment per glTF 2.0 spec
        while len(bin_chunks) % 4 != 0:
            bin_chunks.append(0)
        offset = len(bin_chunks)
        bin_chunks.extend(data)
        bv_idx = len(buffer_views)
        buffer_views.append({
            "buffer": 0,
            "byteOffset": offset,
            "byteLength": len(data),
            "target": target,
        })
        return bv_idx

    mesh_index_by_name: Dict[str, int] = {}
    for name, builder in mesh_builders.items():
        primitives = []
        for mat_idx, (positions, normals, indices) in sorted(builder.by_mat.items()):
            vert_count = len(positions) // 3
            xs = positions[0::3]
            ys = positions[1::3]
            zs = positions[2::3]
            pos_min = [min(xs), min(ys), min(zs)]
            pos_max = [max(xs), max(ys), max(zs)]

            pos_bytes = struct.pack(f"<{len(positions)}f", *positions)
            norm_bytes = struct.pack(f"<{len(normals)}f", *normals)
            idx_bytes = struct.pack(f"<{len(indices)}I", *indices)

            bv_pos = append_bytes(pos_bytes, 34962)   # ARRAY_BUFFER
            bv_norm = append_bytes(norm_bytes, 34962) # ARRAY_BUFFER
            bv_idx = append_bytes(idx_bytes, 34963)   # ELEMENT_ARRAY_BUFFER

            acc_pos = len(accessors)
            accessors.append({
                "bufferView": bv_pos,
                "componentType": 5126,  # FLOAT
                "count": vert_count,
                "type": "VEC3",
                "min": pos_min,
                "max": pos_max,
            })
            acc_norm = len(accessors)
            accessors.append({
                "bufferView": bv_norm,
                "componentType": 5126,  # FLOAT
                "count": vert_count,
                "type": "VEC3",
            })
            acc_idx = len(accessors)
            accessors.append({
                "bufferView": bv_idx,
                "componentType": 5125,  # UNSIGNED_INT
                "count": len(indices),
                "type": "SCALAR",
            })

            primitives.append({
                "attributes": {
                    "POSITION": acc_pos,
                    "NORMAL": acc_norm,
                },
                "indices": acc_idx,
                "material": mat_idx,
            })

        mesh_index_by_name[name] = len(meshes)
        meshes.append({"name": name, "primitives": primitives})

    # Scene graph obeying Kinematic Node Contract:
    # 0: WritingMachineRoot
    #   1: BaseFrame
    #   2: AxisY
    #     3: AxisX
    #       4: PaperBed (translation = [0, PAPER_TOP_Y, 0])
    #   5: AxisZ (translation = [0, PAPER_TOP_Y, 0])
    nodes = [
        {"name": "WritingMachineRoot", "children": [1, 2, 5]},
        {"name": "BaseFrame", "mesh": mesh_index_by_name["BaseFrame"]},
        {"name": "AxisY", "mesh": mesh_index_by_name["AxisY"], "children": [3]},
        {"name": "AxisX", "mesh": mesh_index_by_name["AxisX"], "children": [4]},
        {
            "name": "PaperBed",
            "mesh": mesh_index_by_name["PaperBed"],
            "translation": [0.0, PAPER_TOP_Y, 0.0],
        },
        {
            "name": "AxisZ",
            "mesh": mesh_index_by_name["AxisZ"],
            "translation": [0.0, PAPER_TOP_Y, 0.0],
        },
    ]

    gltf = {
        "asset": {
            "version": "2.0",
            "generator": "Micro850 Writing Machine GLB Builder (1m = 1000mm)",
        },
        "scene": 0,
        "scenes": [{"name": "WritingMachineScene", "nodes": [0]}],
        "nodes": nodes,
        "meshes": meshes,
        "materials": materials,
        "accessors": accessors,
        "bufferViews": buffer_views,
        "buffers": [{"byteLength": len(bin_chunks)}],
    }

    json_bytes = json.dumps(gltf, separators=(",", ":")).encode("utf-8")
    while len(json_bytes) % 4 != 0:
        json_bytes += b" "
    while len(bin_chunks) % 4 != 0:
        bin_chunks.append(0)

    total_length = 12 + 8 + len(json_bytes) + 8 + len(bin_chunks)
    header = struct.pack("<4sII", b"glTF", 2, total_length)
    json_header = struct.pack("<II", len(json_bytes), 0x4E4F534A)  # JSON
    bin_header = struct.pack("<II", len(bin_chunks), 0x004E4942)   # BIN

    output_path.parent.mkdir(parents=True, exist_ok=True)
    with output_path.open("wb") as f:
        f.write(header)
        f.write(json_header)
        f.write(json_bytes)
        f.write(bin_header)
        f.write(bin_chunks)


def main() -> None:
    repo_root = Path(__file__).resolve().parent.parent
    master_glb = repo_root / "hmi" / "assets" / "writing_machine.glb"
    web_glb = repo_root / "hmi" / "project" / "WriteMatches" / "ProjectFiles" / "web" / "models" / "writing_machine.glb"

    export_glb(master_glb)
    web_glb.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(master_glb, web_glb)
    print(f"Generated {master_glb} ({master_glb.stat().st_size} bytes)")
    print(f"Deployed  {web_glb} ({web_glb.stat().st_size} bytes)")


if __name__ == "__main__":
    main()
