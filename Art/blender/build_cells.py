"""
BatteriesRecharged: battery cells and battery packs (blister cards).

Run headless from the Art/blender folder:
  blender --background --factory-startup --python build_cells.py [-- --no-render]

Output (Art/Cells):
  textures/  T_Cell_<Type>, T_CellMetal, T_CellMetalUsed, T_PackCard_<Type>  (_albedo, _spec, _normal)
  export/    Cell_<Type>.fbx (7 new batteries), Pack_<Type>.fbx (5 packs)
  Cells.blend, previews/*.png

Sizes are real sizes in millimetres (MM converts to metres). Cells are built along +Y: the minus end at y = 0,
the plus end at +Y. Packs stand upright: the card in the XZ plane, the front faces -Y, the hang hole at the top.
"""
import math
import os
import sys

import bpy
import numpy as np
from mathutils import Matrix, Vector

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import brtools as br  # noqa: E402

MM = 0.001
ROOT = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "Cells"))
TEX = os.path.join(ROOT, "textures")
EXPORT = os.path.join(ROOT, "export")
PREVIEWS = os.path.join(ROOT, "previews")
RENDER = "--no-render" not in sys.argv

# ----------------------------------------------------------------------------------------------- design data

BRAND = "ВОЛЬТА-М"
SILVER = (0.72, 0.73, 0.74)       # the game AA's silver-white sleeve
GREEN_BAND = (0.05, 0.30, 0.14)
YELLOW = (0.95, 0.80, 0.15)
GOLD = (0.80, 0.62, 0.22)
BLACK = (0.06, 0.06, 0.06)
RED = (0.75, 0.08, 0.06)
INK_BLUE = (0.06, 0.10, 0.24)
CARD_BLUE = (0.08, 0.15, 0.32)
CARD_SILVER = (0.72, 0.74, 0.77)

# d = diameter, L = full length (with the plus nub), nub = (radius, height) of the plus nub. All mm.
CELLS = {
    "CR123A":   dict(d=17.0, L=34.5, nub=(2.6, 0.9), kind="disposable", type="CR123A", volt="3 В", seg=24),
    "AAA":      dict(d=10.5, L=44.5, nub=(1.9, 0.8), kind="disposable", type="AAA", volt="1,5 В", seg=20),
    "AA":       dict(d=14.5, L=50.5, nub=(2.7, 1.1), kind="disposable", type="AA", volt="1,5 В", seg=24,
                     stand_in=True),
    "D":        dict(d=34.0, L=61.5, nub=(4.5, 1.5), kind="disposable", type="D", volt="1,5 В", seg=32,
                     stand_in=True),
    "RCR123A":  dict(d=16.5, L=34.5, nub=(2.4, 0.6), kind="rechargeable", color=(0.20, 0.20, 0.22),
                     text="Li-ion 3.7V 700mAh", used=True, seg=24),
    "NiMH_AA":  dict(d=14.5, L=50.5, nub=(2.7, 1.1), kind="rechargeable", color=(0.10, 0.42, 0.18),
                     text="NiMH 1.2V 2000mAh", seg=24),
    "NiMH_AAA": dict(d=10.5, L=44.5, nub=(1.9, 0.8), kind="rechargeable", color=(0.10, 0.42, 0.18),
                     text="NiMH 1.2V 800mAh", seg=20),
    "Li18650":  dict(d=18.6, L=65.0, nub=(3.6, 0.7), kind="rechargeable", color=(0.08, 0.22, 0.55),
                     text="Li-ion 3.7V 2600mAh", used=True, seg=28),
    "CR2032":   dict(d=20.0, L=3.2, kind="coin", seg=32),
}

# (cell, count, card width, card height, price, type text, voltage). Card sizes in mm, with the hang tab.
PACKS = [
    ("CR123A", 2, 75, 115, "95 коп.", "CR123A", "3 В"),
    ("CR2032", 2, 60, 100, "40 коп.", "CR2032", "3 В"),
    ("AAA", 4, 70, 120, "60 коп.", "AAA", "1,5 В"),
    ("AA", 4, 85, 130, "80 коп.", "AA", "1,5 В"),
    ("D", 2, 95, 150, "1 р. 10 коп.", "D", "1,5 В"),
]
STANDARD = "ТУ 16-729.312-87"
CARD_T = 0.5            # card thickness, mm
BUBBLE_BOTTOM = 20.0    # the bubble area on the card: from this height ...
BUBBLE_TOP_GAP = 38.0   # ... to this far below the top edge


# ----------------------------------------------------------------------------------------------- textures

def finish_print(name, albedo, background, gloss_base, used=False, seed=1, size=None):
    """Spec, gloss and normal for a printed surface (sleeve, card): the print is a little less glossy.
    used: light scuffs and scratches (rechargeables)."""
    rgb = albedo[..., :3].astype(np.float64)
    size = rgb.shape[0]
    h, w = rgb.shape[:2]
    printed = np.clip(np.abs(rgb - np.array(background)).sum(axis=-1) * 3, 0, 1)
    grain = br.fbm(max(h, w), 24, seed)[:h, :w]
    height = grain * 0.15
    gloss = gloss_base - printed * 0.08 - grain * 0.05
    if used:
        scratches = br.smoothstep(0.72, 0.9, br.streaks(max(h, w), 40, seed + 7, axis=1)[:h, :w])
        scuffs = br.smoothstep(0.62, 0.8, br.fbm(max(h, w), 10, seed + 3)[:h, :w])
        wear = np.clip(scratches * 0.7 + scuffs * 0.5, 0, 1)
        rgb = br.lerp(rgb, np.clip(rgb * 1.2 + 0.05, 0, 1), wear * 0.35)
        gloss = gloss - wear * 0.25
        height = height - wear * 0.4
    spec = np.full((h, w), 0.22)
    br.save_texture_set(TEX, name, rgb, spec, np.clip(gloss, 0, 1), height, 1.5)


def metal_textures():
    size = 256
    for name, used in (("T_CellMetal", False), ("T_CellMetalUsed", True)):
        seed = 11 if not used else 23
        brushed = br.streaks(size, 60, seed, axis=0)
        mottle = br.fbm(size, 6, seed + 1)
        tone = 0.92 + 0.08 * brushed + 0.06 * (mottle - 0.5)
        albedo = br.rgb((0.60, 0.60, 0.62), size) * tone[..., None]
        gloss = 0.72 + 0.08 * brushed - 0.1 * mottle
        height = brushed * 0.2
        if used:
            # Spot welds: pairs of small dark burn marks with a lighter ring; plus scuffs.
            rng = np.random.default_rng(seed)
            yy, xx = np.mgrid[0:size, 0:size]
            for _ in range(10):
                cx, cy = rng.integers(0, size, 2)
                for dx in (-9, 9):
                    px, py = (cx + dx) % size, cy
                    dist = np.hypot((xx - px + size / 2) % size - size / 2, (yy - py + size / 2) % size - size / 2)
                    spot = br.smoothstep(5.0, 2.5, dist)
                    ring = br.smoothstep(7.5, 5.5, dist) - spot
                    albedo = br.lerp(albedo, br.rgb((0.26, 0.22, 0.18), size), spot * 0.85)
                    albedo = br.lerp(albedo, br.rgb((0.55, 0.47, 0.35), size), np.clip(ring, 0, 1) * 0.5)
                    height = height - spot * 0.6
                    gloss = gloss - spot * 0.4
            scuffs = br.smoothstep(0.6, 0.85, br.fbm(size, 12, seed + 5))
            albedo = br.lerp(albedo, albedo * 0.8, scuffs * 0.5)
            gloss = gloss - scuffs * 0.25
        br.save_texture_set(TEX, name, albedo, np.full((size, size), 0.75), np.clip(gloss, 0, 1), height, 1.5)


def cell_label(name, c):
    """The sleeve print of one cylindrical cell, unrolled: x = around (circumference), y = along (minus end at 0)."""
    C, L = math.pi * c["d"], c["L"]
    if c["kind"] == "disposable":
        els = [
            {"rect": (0, 0, 0.30 * C, L), "color": GREEN_BAND},
            {"rect": (0, 0, C, 0.12 * L), "color": BLACK},
            {"rect": (0, 0.12 * L, C, 0.12 * L + 0.8), "color": RED},
            {"rect": (0, 0.86 * L, C, L), "color": GOLD},
            {"text": c["volt"], "at": (0.15 * C, 0.49 * L), "size": 0.13 * C, "color": YELLOW, "rot": 90,
             "fit": 0.6 * L},
            {"text": BRAND, "at": (0.60 * C, 0.49 * L), "size": 0.13 * C, "color": INK_BLUE, "rot": 90,
             "squeeze": 0.85, "fit": 0.68 * L},
            {"text": f"{c['type']}   {c['volt']}", "at": (0.82 * C, 0.49 * L), "size": 0.055 * C,
             "color": (0.18, 0.18, 0.2), "font": "arial.ttf", "rot": 90, "fit": 0.6 * L},
            {"text": "+", "at": (0.60 * C, 0.93 * L), "size": 0.10 * L, "color": BLACK, "rot": 90},
            {"text": "−", "at": (0.60 * C, 0.06 * L), "size": 0.10 * L, "color": SILVER, "rot": 90},
        ]
        background = SILVER
    else:
        ink = (0.88, 0.88, 0.88)
        els = [
            {"rect": (0.3 * C, 0.02 * L, 0.7 * C, 0.02 * L + 0.4), "color": ink},
            {"text": c["text"], "at": (0.5 * C, 0.52 * L), "size": 0.09 * C, "color": ink, "rot": 90,
             "fit": 0.62 * L},
            {"text": "♻", "at": (0.5 * C, 0.13 * L), "size": 0.15 * C, "color": ink, "font": "seguisym.ttf",
             "rot": 90},
            {"text": "+", "at": (0.5 * C, 0.91 * L), "size": 0.10 * L, "color": ink, "rot": 90},
            {"text": "Rechargeable", "at": (0.12 * C, 0.5 * L), "size": 0.045 * C, "color": ink,
             "font": "arial.ttf", "rot": 90, "fit": 0.5 * L},
        ]
        background = c["color"]
    tex = f"T_Cell_{name}"
    albedo = br.label_texture(os.path.join(TEX, f"{tex}_albedo.png"), (512, 512), (C, L), background, els)
    finish_print(tex, albedo, background, 0.62, used=c.get("used", False), seed=sum(map(ord, name)))


def coin_label():
    r = 9.4
    ink = (0.14, 0.14, 0.16)
    bg = (0.60, 0.60, 0.62)
    els = [
        {"text": BRAND, "at": (r, r + 5.0), "size": 2.0, "color": ink, "squeeze": 0.85, "fit": 12},
        {"text": "CR2032", "at": (r, r + 1.2), "size": 3.4, "color": ink, "fit": 14},
        {"text": "3V", "at": (r, r - 2.6), "size": 2.6, "color": ink},
        {"text": "+", "at": (r, r - 6.2), "size": 3.0, "color": ink},
    ]
    albedo = br.label_texture(os.path.join(TEX, "T_Cell_CR2032_albedo.png"), (256, 256), (2 * r, 2 * r), bg, els)
    rgb = albedo[..., :3].astype(np.float64)
    brushed = br.streaks(256, 60, 5, axis=0)
    rgb = rgb * (0.94 + 0.08 * brushed)[..., None]
    printed = np.clip(np.abs(albedo[..., :3] - np.array(bg)).sum(axis=-1) * 3, 0, 1)
    br.save_texture_set(TEX, "T_Cell_CR2032", rgb, 0.75 - printed * 0.5, np.clip(0.75 - printed * 0.4, 0, 1),
                        brushed * 0.2, 1.5)


def card_label(pack):
    cell, n, W, H, price, typ, volt = pack
    tex = f"T_PackCard_{cell}"
    top = H - BUBBLE_TOP_GAP
    front = [
        {"rect": (2.5, 2.5, W - 2.5, H - 16), "color": CARD_BLUE},
        {"text": BRAND, "at": (W / 2, H - 24), "size": min(0.16 * W, 9.0), "color": CARD_SILVER,
         "squeeze": 0.85, "fit": W - 12},
        {"text": "ЭЛЕМЕНТЫ ПИТАНИЯ", "at": (W / 2, H - 31.5), "size": 3.2, "color": CARD_SILVER, "fit": W - 12},
        {"rect": (0.18 * W, top + 1.5, 0.82 * W, top + 2.0), "color": CARD_SILVER},
        {"rect": (0.18 * W, BUBBLE_BOTTOM - 1.5, 0.82 * W, BUBBLE_BOTTOM - 1.0), "color": CARD_SILVER},
        {"text": f"тип {typ} · {volt} · {n} ШТ.", "at": (W / 2, 14.0), "size": 3.4, "color": CARD_SILVER,
         "fit": W - 10},
        {"text": f"Цена {price}", "at": (W / 2, 8.8), "size": 3.0, "color": YELLOW, "fit": W - 10},
        {"text": STANDARD, "at": (W / 2, 4.8), "size": 2.0, "color": (0.55, 0.58, 0.64), "font": "arial.ttf",
         "fit": W - 10},
    ]
    lines = [f"Тип {typ}    {volt}", f"Количество: {n} шт.", "",
             "Не бросать в огонь.", "Не заряжать.", "Не разбирать.", "Не замыкать накоротко.",
             "Хранить в сухом месте."]
    step = min(5.0, (H - 62) / len(lines))
    back = [
        {"rect": (W + 2.5, 2.5, 2 * W - 2.5, 3.0), "color": CARD_BLUE},
        {"rect": (W + 2.5, H - 16.5, 2 * W - 2.5, H - 16), "color": CARD_BLUE},
        {"text": BRAND, "at": (W + W / 2, H - 24), "size": 6.0, "color": CARD_BLUE, "squeeze": 0.85, "fit": W - 12},
        {"text": "ЭЛЕМЕНТЫ ПИТАНИЯ", "at": (W + W / 2, H - 30.5), "size": 2.6, "color": CARD_BLUE, "fit": W - 12},
    ]
    for i, line in enumerate(lines):
        if line:
            back.append({"text": line, "at": (W + 5, H - 39 - i * step), "size": min(2.6, step * 0.62),
                         "color": CARD_BLUE, "font": "arial.ttf", "align": "LEFT", "fit": W - 10})
    for y, line in ((16.0, "Завод «Вольта», г. Тарков"), (11.5, STANDARD), (7.0, "Дата выпуска 03.87   ОТК 4")):
        back.append({"text": line, "at": (W + 5, y), "size": 2.4, "color": CARD_BLUE, "font": "arial.ttf",
                     "align": "LEFT", "fit": W - 10})
    albedo = br.label_texture(os.path.join(TEX, f"{tex}_albedo.png"), (1024, 512), (2 * W, H), CARD_SILVER,
                              front + back)
    finish_print(tex, albedo, CARD_SILVER, 0.45, seed=sum(map(ord, cell)))


# ----------------------------------------------------------------------------------------------- models

def build_cell(name, c, col, mats):
    """One cell as one mesh at the origin (minus end at y = 0)."""
    seg = c["seg"]
    metal = mats["T_CellMetalUsed" if c.get("used") else "T_CellMetal"]
    label = mats[f"T_Cell_{name}"]
    if c["kind"] == "coin":
        prof = [(0, 0), (8.0, 0), (8.3, 0.3), (9.6, 0.45), (10.0, 0.9), (10.0, 2.9), (9.85, 3.2), (9.4, 3.2)]
        body = br.lathe(name + "_Body", [(r * MM, y * MM) for r, y in prof], col, metal, seg)
        top = br.lathe(name + "_Top", [(9.4 * MM, 3.2 * MM), (0, 3.2 * MM)], col, label, seg)
        # A flat disc has no "outward" side for lathe() to find: point it to +Y, or the game does not draw it.
        if top.data.polygons[0].normal.y < 0:
            top.data.flip_normals()
        br.planar_uv(top, 9.4 * MM, axes=(0, 2), flip_u=True)
        return br.join([top, body], f"Cell_{name}")
    R, L = c["d"] / 2, c["L"]
    nr, nh = c["nub"]
    Lb = L - nh
    sleeve = [(R - 1.3, 0.35), (R - 0.5, 0.3), (R - 0.1, 0.55), (R, 1.2), (R, Lb - 1.2), (R - 0.1, Lb - 0.55),
              (R - 0.5, Lb - 0.3), (R - 1.3, Lb - 0.35)]
    v = [0.0, 0.002, 0.006, 0.012, 0.988, 0.994, 0.998, 1.0]
    parts = [
        br.lathe(name + "_Sleeve", [(r * MM, y * MM) for r, y in sleeve], col, label, seg, v),
        br.lathe(name + "_Minus", [(0, 0.2 * MM), ((R - 1.2) * MM, 0.2 * MM), ((R - 1.2) * MM, 1.0 * MM)],
                 col, metal, seg),
        br.lathe(name + "_Plus", [((R - 1.2) * MM, (Lb - 1.0) * MM), ((R - 1.2) * MM, (Lb - 0.25) * MM),
                                  (nr * MM, (Lb - 0.25) * MM), (nr * MM, (L - 0.3) * MM),
                                  ((nr - 0.3) * MM, L * MM), (0, L * MM)], col, metal, seg),
    ]
    return br.join(parts, f"Cell_{name}")


def copy_object(obj, col):
    new = obj.copy()
    new.data = obj.data.copy()
    col.objects.link(new)
    return new


def build_pack(pack, cells, mats, blister):
    cell, n, W, H, price, typ, volt = pack
    col = br.collection(f"Pack_{cell}")
    card_mat = mats[f"T_PackCard_{cell}"]
    card = br.box(f"Pack_{cell}_Card", (W * MM, CARD_T * MM, H * MM), (0, 0, 0), col, card_mat)
    card["keep_uv"] = True
    hole_z = (H / 2 - 6) * MM
    for cutter in (br.box("HoleMid", (14 * MM, 10 * MM, 6 * MM), (0, 0, hole_z), col, card_mat),
                   br.cylinder("HoleL", 3 * MM, 10 * MM, (-7 * MM, 0, hole_z), col, card_mat, (90, 0, 0), 16),
                   br.cylinder("HoleR", 3 * MM, 10 * MM, (7 * MM, 0, hole_z), col, card_mat, (90, 0, 0), 16)):
        br.cut(card, cutter, card_mat)

    c = CELLS[cell]
    coin = c["kind"] == "coin"
    d = c["d"]
    depth = c["L"] if coin else d
    length = d if coin else c["L"]
    pitch = d + (3 if coin else 4)
    zc = (BUBBLE_BOTTOM - BUBBLE_TOP_GAP) / 2           # centre of the bubble area, card centre = 0
    front = -CARD_T / 2
    bubbles, copies = [], []
    for i in range(n):
        x = (i - (n - 1) / 2) * pitch
        b = br.box(f"Bubble{i}", ((d + 3) * MM, (depth + 1.2) * MM, (length + 4) * MM),
                   (x * MM, (front - (depth + 1.2) / 2) * MM, zc * MM), col, blister)
        _remove_back_face(b)
        br.add_bevel(b, min(2.5, depth * 0.3) * MM, 3)
        b.modifiers["Bevel"].limit_method = "NONE"
        bubbles.append(b)
        cp = copy_object(cells[cell], col)
        if coin:
            cp.rotation_euler = (0, 0, math.pi)
            cp.location = (x * MM, (front - 0.4) * MM, zc * MM)
        else:
            cp.rotation_euler = (math.radians(90), 0, math.pi)  # brand side to the front
            cp.location = (x * MM, (front - 0.4 - d / 2) * MM, (zc - c["L"] / 2) * MM)
        copies.append(cp)
    span = n * pitch + 4
    fw = min(span, W - 8)
    flange = br.box("Flange", (fw * MM, 0.05 * MM, (H - BUBBLE_TOP_GAP - BUBBLE_BOTTOM + 2) * MM),
                    (0, (front - 0.06) * MM, zc * MM), col, blister)
    _remove_back_face(flange)
    return dict(card=card, bubbles=bubbles + [flange], cells=copies, col=col, W=W, H=H)


def _remove_back_face(obj):
    import bmesh
    bm = bmesh.new()
    bm.from_mesh(obj.data)
    bmesh.ops.delete(bm, geom=[f for f in bm.faces if f.normal.y > 0.9], context="FACES")
    bm.to_mesh(obj.data)
    bm.free()


def card_uv(card, W, H):
    """Front (faces -Y): left half of the texture. Back (+Y): right half, mirrored so it reads from behind.
    Edges and the hang hole walls: like the front, so they show the silver border."""
    mesh = card.data
    uv = mesh.uv_layers.active or mesh.uv_layers.new()
    w, h = W * MM, H * MM
    for poly in mesh.polygons:
        back = poly.normal.y > 0.5
        for li in poly.loop_indices:
            co = mesh.vertices[mesh.loops[li].vertex_index].co
            xn, zn = co.x / w + 0.5, co.z / h + 0.5
            uv.data[li].uv = (0.5 + (1 - xn) * 0.5 if back else xn * 0.5, zn)


def blister_material():
    """Clear blister plastic, for the Blender previews: mostly see-through, with glossy reflections at an angle.
    (In the game this becomes a transparent shader.)"""
    mat = bpy.data.materials.new("Blister")
    tree = mat.node_tree
    tree.nodes.remove(tree.nodes.get("Principled BSDF"))
    out = tree.nodes.get("Material Output")
    clear = tree.nodes.new("ShaderNodeBsdfTransparent")
    gloss = tree.nodes.new("ShaderNodeBsdfGlossy")
    gloss.inputs["Roughness"].default_value = 0.04
    weight = tree.nodes.new("ShaderNodeLayerWeight")
    weight.inputs["Blend"].default_value = 0.25
    ramp = tree.nodes.new("ShaderNodeMath")
    ramp.operation = "MULTIPLY_ADD"
    ramp.inputs[1].default_value = 0.8
    ramp.inputs[2].default_value = 0.06
    tree.links.new(weight.outputs["Facing"], ramp.inputs[0])
    mix = tree.nodes.new("ShaderNodeMixShader")
    tree.links.new(ramp.outputs[0], mix.inputs["Fac"])
    tree.links.new(clear.outputs[0], mix.inputs[1])
    tree.links.new(gloss.outputs[0], mix.inputs[2])
    tree.links.new(mix.outputs[0], out.inputs["Surface"])
    return mat


def aim(cam, location, target, lens):
    from mathutils import Vector
    cam.location = location
    cam.rotation_euler = (Vector(target) - Vector(location)).to_track_quat("-Z", "Y").to_euler()
    cam.data.lens = lens


# ----------------------------------------------------------------------------------------------- main

def main():
    os.makedirs(EXPORT, exist_ok=True)
    os.makedirs(PREVIEWS, exist_ok=True)

    # 1. Textures (labels are rendered in an empty scene).
    br.reset_scene()
    metal_textures()
    for name, c in CELLS.items():
        if c["kind"] == "coin":
            coin_label()
        else:
            cell_label(name, c)
    for pack in PACKS:
        card_label(pack)
    print("BUILD textures done")

    # 2. Models.
    br.reset_scene()
    mats = {name: br.preview_material(name, TEX) for name in
            ["T_CellMetal", "T_CellMetalUsed"] + [f"T_Cell_{n}" for n in CELLS] +
            [f"T_PackCard_{p[0]}" for p in PACKS]}
    blister = blister_material()
    cell_col = br.collection("Cells")
    cells = {name: build_cell(name, c, cell_col, mats) for name, c in CELLS.items()}
    packs = [build_pack(p, cells, mats, blister) for p in PACKS]
    br.finalize({})
    for p in packs:
        card_uv(p["card"], p["W"], p["H"])
        name = p["card"].name.replace("_Card", "")
        p["blister"] = br.join(p["bubbles"], name + "_Blister")
        p["cells_obj"] = br.join(p["cells"], name + "_Cells")
        for obj in (p["blister"], p["cells_obj"]):  # origin at the pack origin, like the card
            obj.data.transform(obj.matrix_world)
            obj.matrix_world = Matrix.Identity(4)

    # 3. Export (every item at the origin).
    for name, obj in cells.items():
        faces = len(obj.data.polygons)
        if CELLS[name].get("stand_in"):
            print(f"BUILD {obj.name}: {faces} faces (pack stand-in, not exported)")
            continue
        br.export_fbx(os.path.join(EXPORT, f"{obj.name}.fbx"), [obj])
        print(f"BUILD {obj.name}.fbx: {faces} faces")
    for p in packs:
        objs = [p["card"], p["blister"], p["cells_obj"]]
        faces = sum(len(o.data.polygons) for o in objs)
        name = p["card"].name.replace("_Card", "")
        br.export_fbx(os.path.join(EXPORT, f"{name}.fbx"), objs)
        print(f"BUILD {name}.fbx: {faces} faces")

    # 4. Lay out for the previews: cells in a row standing up, packs in a row behind them.
    x = 0.0
    order = ["CR2032", "AAA", "NiMH_AAA", "CR123A", "RCR123A", "AA", "NiMH_AA", "Li18650", "D"]
    widths = [CELLS[n]["d"] for n in order]
    x = -(sum(widths) + 12 * (len(order) - 1)) / 2
    for name, w in zip(order, widths):
        obj = cells[name]
        if CELLS[name]["kind"] == "coin":
            obj.rotation_euler = (0, 0, math.pi)
            obj.location = ((x + w / 2) * MM, 0, 10 * MM)
        else:
            obj.rotation_euler = (math.radians(90), 0, 0)
            obj.location = ((x + w / 2) * MM, 0, 0)
        x += w + 12
    total = sum(p["W"] for p in packs) + 20 * (len(packs) - 1)
    x = -total / 2
    for p in packs:
        for obj in (p["card"], p["blister"], p["cells_obj"]):
            obj.location = ((x + p["W"] / 2) * MM, 0.4, (p["H"] / 2) * MM)
        p["x"] = (x + p["W"] / 2) * MM
        x += p["W"] + 20

    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(ROOT, "Cells.blend"))
    if not RENDER:
        return

    cam = br.setup_preview((0, -0.5, 0.14), (0, 0, 0.03), 60)
    for p in packs:
        p["col"].hide_render = True
    aim(cam, (0, -0.42, 0.12), (0, 0, 0.028), 60)
    br.render(os.path.join(PREVIEWS, "cells_lineup.png"))
    for p in packs:
        p["col"].hide_render = False
    aim(cam, (0, 0.4 - 0.95, 0.26), (0, 0.4, 0.07), 50)
    br.render(os.path.join(PREVIEWS, "packs_lineup.png"))
    aa = next(p for p in packs if p["card"].name == "Pack_AA_Card")
    aim(cam, (aa["x"] - 0.04, 0.4 - 0.32, 0.12), (aa["x"], 0.4, 0.065), 60)
    br.render(os.path.join(PREVIEWS, "pack_AA_front.png"))
    back_light = bpy.data.objects.new("Back", bpy.data.lights.new("Back", "AREA"))
    back_light.data.energy = 50
    back_light.data.size = 1.0
    bpy.context.scene.collection.objects.link(back_light)
    back_light.location = (aa["x"] + 0.6, 1.6, 1.4)
    back_light.rotation_euler = (Vector((aa["x"], 0.4, 0.06)) - back_light.location).to_track_quat("-Z", "Y").to_euler()
    aim(cam, (aa["x"] + 0.04, 0.4 + 0.32, 0.12), (aa["x"], 0.4, 0.065), 60)
    br.render(os.path.join(PREVIEWS, "pack_AA_back.png"))
    print("BUILD previews done")


main()
