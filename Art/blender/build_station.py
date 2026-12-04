"""
Builds the Charging Station models, textures and preview renders.

Run (headless):
  blender --background --factory-startup --python build_station.py

Design (decided with the user 2026-12-03, see PLAN.md Phase 4c):
- A small worn metal work table, grey-green paint, 1.0 x 0.6 x 0.9 m (W x D x H).
- On every level: a cream power strip with a cable over the back edge to the floor, and an old Soviet desk lamp
  (its "LampLight" marker is where the client puts a real light while the generator runs).
- Level 0 (not built): the table with junk: dead batteries, scrap electronics, tools.
- Level 1: one grey 2-bay retail charger (bays 1-2).
- Level 2: a second grey charger (bays 3-4) and more cables.
- Level 3: three black smart chargers with an LCD per bay (bays 1-6), plus an analog voltmeter.
Markers for the client: "Bay_n" (where a battery in bay n lies, along the marker's local Y), "LED_n" (the bay's LED;
the client colours it red while charging, green when full), "Screen_n" (level 3 LCDs), "LampLight".

Output (next to this script's folder): ../Station/textures/*.png, ../Station/export/Station_L0..L3.fbx,
../Station/Station.blend, ../Station/previews/Station_L0..L3.png.
"""
import math
import os
import sys

import bpy
import numpy as np
from mathutils import Vector

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import brtools as bt  # noqa: E402

OUT = os.path.normpath(os.path.join(HERE, "..", "Station"))
TEX = os.path.join(OUT, "textures")
TOP = 0.90  # table top height (m)

# ============================================================================================ textures

def make_textures():
    s = 512
    # Dark steel (lamp stem, feet, tool metal).
    st = bt.streaks(s, 40, 11)
    alb = np.array([0.30, 0.30, 0.31]) * (0.8 + 0.4 * st)[..., None]
    bt.save_texture_set(TEX, "T_Steel", alb, 0.5 + 0.1 * st, 0.5 + 0.1 * st, st * 0.3, 1.0)

    def plastic(name, color, spec, gloss, scuff_color=None):
        n = bt.fbm(s, 40, sum(map(ord, name)) % 1000)
        scuffs = bt.smoothstep(0.78, 0.86, bt.streaks(s, 50, sum(map(ord, name)) % 997 + 3))
        alb = np.array(color) * (0.94 + 0.12 * n)[..., None]
        if scuff_color is not None:
            alb = alb * (1 - scuffs[..., None] * 0.6) + np.array(scuff_color) * scuffs[..., None] * 0.6
        bt.save_texture_set(TEX, name, alb, spec + 0.0 * n, gloss - 0.15 * scuffs, n * 0.15 - scuffs * 0.1, 1.5)

    plastic("T_PlasticGrey", (0.52, 0.53, 0.54), 0.25, 0.45, (0.65, 0.65, 0.64))
    plastic("T_PlasticBlack", (0.045, 0.045, 0.05), 0.30, 0.55, (0.12, 0.12, 0.12))
    plastic("T_PlasticRed", (0.55, 0.07, 0.04), 0.30, 0.55, (0.70, 0.30, 0.25))
    # Old grey plastic for the junk device: darker, dirty, scuffed.
    dirt = bt.fbm(s, 5, 25)
    scuffs = bt.smoothstep(0.74, 0.84, bt.streaks(s, 50, 26))
    alb = np.array([0.24, 0.24, 0.23]) * (1 - 0.45 * bt.smoothstep(0.35, 0.9, dirt))[..., None]
    alb = alb * (1 - scuffs[..., None] * 0.5) + np.array([0.45, 0.45, 0.43]) * scuffs[..., None] * 0.5
    bt.save_texture_set(TEX, "T_PlasticOld", alb, 0.18 + 0 * dirt, 0.35 - 0.2 * dirt, dirt * 0.15 - scuffs * 0.1, 1.5)
    # Cardboard (tape core).
    n = bt.fbm(256, 20, 27)
    bt.save_texture_set(TEX, "T_Cardboard", np.array([0.36, 0.27, 0.16]) * (0.85 + 0.3 * n)[..., None],
                        0.08 + 0 * n, 0.2 + 0 * n, n * 0.2, 1.0)
    # Old cream power strip, yellowed and dirty.
    dirt = bt.fbm(s, 4, 21)
    alb = np.array([0.76, 0.71, 0.60]) * (1 - 0.3 * bt.smoothstep(0.4, 0.95, dirt))[..., None]
    bt.save_texture_set(TEX, "T_PlasticCream", alb, 0.2 + 0 * dirt, 0.45 - 0.2 * dirt, dirt * 0.1, 1.0)
    # Rubber cable.
    n = bt.fbm(256, 30, 31)
    bt.save_texture_set(TEX, "T_Rubber", np.array([0.035, 0.035, 0.035]) * (0.9 + 0.2 * n)[..., None],
                        0.1 + 0 * n, 0.3 + 0.05 * n, n * 0.2, 1.0)
    # Dark green enamel (Soviet lamp), small chips.
    chips = bt.smoothstep(0.76, 0.79, bt.fbm(s, 12, 41, octaves=6))
    alb = np.array([0.10, 0.22, 0.15]) * (0.9 + 0.2 * bt.fbm(s, 3, 42))[..., None]
    alb = alb * (1 - chips[..., None]) + np.array([0.45, 0.44, 0.42]) * chips[..., None]
    bt.save_texture_set(TEX, "T_Enamel", alb, 0.35 * (1 - chips) + 0.45 * chips, 0.72 * (1 - chips) + 0.5 * chips,
                        1 - 0.5 * chips, 2.0)
    # Circuit board: green with copper traces and pads.
    rng = np.random.default_rng(51)
    pcb = np.ones((s, s)) * 0.0
    for _ in range(140):
        x, y = rng.integers(0, s, 2)
        if rng.random() < 0.5:
            pcb[y:y + 3, x:x + rng.integers(20, 160)] = 1
        else:
            pcb[y:y + rng.integers(20, 160), x:x + 3] = 1
    for _ in range(90):
        x, y = rng.integers(0, s - 8, 2)
        pcb[y:y + 8, x:x + 8] = 1
    alb = np.array([0.04, 0.24, 0.10]) * (1 - pcb[..., None]) + np.array([0.62, 0.48, 0.22]) * pcb[..., None]
    bt.save_texture_set(TEX, "T_PCB", alb, 0.2 + 0.4 * pcb, 0.5 + 0.2 * pcb, pcb * 0.5, 2.0)
    # Tin can: dull metal with dents and rust.
    rust = bt.smoothstep(0.7, 0.78, bt.fbm(s, 8, 61))
    alb = np.array([0.15, 0.15, 0.14]) * (0.85 + 0.3 * bt.streaks(s, 30, 62))[..., None]
    alb = alb * (1 - rust[..., None]) + np.array([0.35, 0.18, 0.08]) * rust[..., None]
    bt.save_texture_set(TEX, "T_Tin", alb, 0.5 * (1 - rust) + 0.05, 0.5 * (1 - rust) + 0.1, bt.fbm(s, 6, 63), 2.0)
    # Old dead batteries: dull blue-grey sleeve, dirty.
    n = bt.fbm(256, 6, 71)
    alb = np.array([0.20, 0.25, 0.34]) * (1 - 0.4 * bt.smoothstep(0.4, 0.9, n))[..., None]
    bt.save_texture_set(TEX, "T_OldBattery", alb, 0.2 + 0 * n, 0.4 - 0.2 * n, n * 0.1, 1.0)
    # Duct tape: grey cloth weave.
    yy, xx = np.mgrid[0:256, 0:256]
    weave = (np.sin(xx * math.pi / 2) * np.sin(yy * math.pi / 2)) * 0.5 + 0.5
    grime = bt.fbm(256, 4, 81)
    alb = np.array([0.33, 0.33, 0.31]) * (0.9 + 0.1 * weave)[..., None]
    alb = alb * (1 - 0.5 * bt.smoothstep(0.4, 0.85, grime))[..., None]  # dirty, finger marks
    bt.save_texture_set(TEX, "T_Tape", alb, 0.12 + 0 * weave, 0.3 - 0.15 * grime, weave * 0.2, 1.0)


TILES = {  # metres one texture tile covers (keeps texel density even)
    "T_Steel": 0.3, "T_PlasticGrey": 0.15, "T_PlasticBlack": 0.15, "T_PlasticRed": 0.1,
    "T_PlasticCream": 0.2, "T_Rubber": 0.1, "T_Enamel": 0.3, "T_PCB": 0.08, "T_Tin": 0.15,
    "T_OldBattery": 0.06, "T_Tape": 0.05, "T_PlasticOld": 0.15, "T_Cardboard": 0.05,
}

# ============================================================================================ helpers

def rod(name, a, b, radius, col, mat, segments=12):
    a, b = Vector(a), Vector(b)
    d = b - a
    obj = bt.cylinder(name, radius, d.length, (a + b) / 2, col, mat, segments=segments)
    obj.rotation_euler = Vector((0, 0, 1)).rotation_difference(d.normalized()).to_euler()
    return obj


SOCKETS = [0.08, 0.14, 0.20, 0.26, 0.32]  # x of the power strip's sockets
STRIP_Y = 0.22


def plug(name, socket, col, M):
    """A plug in power strip socket number `socket`; returns the point its cable leaves from."""
    x = SOCKETS[socket]
    bt.box(name, (0.022, 0.022, 0.026), (x, STRIP_Y, TOP + 0.04 + 0.013), col, M["T_PlasticBlack"], bevel=0.003)
    return (x, STRIP_Y, TOP + 0.066)


def charger(prefix, cx, cy, bays, col, M, smart=False):
    """A 2-bay charger on the table. bays: the two bay numbers. smart: black, with an LCD per bay."""
    w, d, h = (0.08, 0.14, 0.035) if smart else (0.075, 0.13, 0.032)
    body_mat = M["T_PlasticBlack"] if smart else M["T_PlasticGrey"]
    body = bt.box(f"{prefix}_Body", (w, d, h), (cx, cy, TOP + h / 2), col, body_mat, bevel=0.005)
    slot_y = cy + (0.022 if smart else 0.012)
    slot_len = 0.085
    for i, bay in enumerate(bays):
        sx = cx + (-0.0185 if i == 0 else 0.0185)
        cutter = bt.box(f"{prefix}_SlotCut{i}", (0.023, slot_len, 0.03), (sx, slot_y, TOP + h), col, body_mat)
        bt.cut(body, cutter, M["T_PlasticBlack"] if not smart else M["T_Rubber"])
        for end in (-1, 1):  # spring contacts at both ends of the slot
            bt.box(f"{prefix}_Contact{i}{'AB'[end > 0]}", (0.01, 0.003, 0.009),
                   (sx, slot_y + end * (slot_len / 2 - 0.002), TOP + h - 0.011), col, M["Contact"])
        # Where a battery lies (the client puts the battery here, along this marker's local Y).
        bt.empty(f"{prefix}_Bay_{bay}", (sx, slot_y, TOP + h - 0.015 + 0.0075), col)
        if smart:
            bt.box(f"{prefix}_Screen_{bay}", (0.027, 0.02, 0.0015), (sx, cy - 0.045, TOP + h + 0.0005), col, M["Screen"])
            bt.box(f"{prefix}_LED_{bay}", (0.005, 0.003, 0.0025), (sx, cy - d / 2 - 0.0005, TOP + h - 0.007), col, M["LED"])
        else:
            bt.box(f"{prefix}_LED_{bay}", (0.006, 0.003, 0.003), (sx, cy - d / 2 - 0.0005, TOP + h - 0.008), col, M["LED"])
    return (cx, cy + d / 2, TOP + 0.01)  # where its power cable leaves the back


def charger_cable(name, start, end, col, M, sag=0.0):
    sx, sy, sz = start
    ex, ey, ez = end
    pts = [start, (sx, sy + 0.03, TOP + 0.006), ((sx + ex) / 2, (sy + ey) / 2 + sag, TOP + 0.005),
           (ex, ey - 0.03, TOP + 0.03), end]
    return bt.cable(name, pts, 0.0028, col, M["T_Rubber"])

# ============================================================================================ parts

def build_table(col, M):
    P = M["TablePaint"]  # placeholder: the table gets its own baked worn paint (bake_table)
    bt.box("Table_Top", (1.0, 0.6, 0.03), (0, 0, TOP - 0.015), col, P, bevel=0.004)
    for y in (-0.29, 0.29):
        bt.box(f"Table_Skirt{'FB'[y > 0]}", (0.98, 0.02, 0.07), (0, y, TOP - 0.065), col, P, bevel=0.003)
    for x in (-0.49, 0.49):
        bt.box(f"Table_Skirt{'LR'[x > 0]}", (0.02, 0.56, 0.07), (x, 0, TOP - 0.065), col, P, bevel=0.003)
    for x in (-0.47, 0.47):
        for y in (-0.27, 0.27):
            tag = f"{'LR'[x > 0]}{'FB'[y > 0]}"
            bt.box(f"Table_Leg{tag}", (0.04, 0.04, TOP - 0.04), (x, y, (TOP - 0.04) / 2 + 0.01), col, P, bevel=0.003)
            bt.box(f"Table_Foot{tag}", (0.055, 0.055, 0.01), (x, y, 0.005), col, M["T_Steel"], bevel=0.002)
    bt.box("Table_Shelf", (0.94, 0.54, 0.015), (0, 0, 0.2), col, P, bevel=0.003)


def build_strip_and_lamp(col, M):
    strip = bt.box("Strip_Body", (0.32, 0.06, 0.04), (0.2, STRIP_Y, TOP + 0.02), col, M["T_PlasticCream"], bevel=0.006)
    for i, x in enumerate(SOCKETS):
        cutter = bt.cylinder(f"Strip_SocketCut{i}", 0.017, 0.012, (x, STRIP_Y, TOP + 0.04), col, M["T_PlasticCream"],
                             segments=20)
        bt.cut(strip, cutter, M["T_PlasticBlack"])
    bt.box("Strip_Switch", (0.018, 0.028, 0.012), (0.035 + 0.003, STRIP_Y, TOP + 0.042), col, M["T_PlasticRed"],
           bevel=0.002)
    # Main cable: out of the strip's right end, over the back edge, down behind the leg, across the floor.
    bt.cable("Strip_Cable", [(0.36, STRIP_Y, TOP + 0.015), (0.42, 0.26, TOP + 0.006), (0.465, 0.305, TOP - 0.005),
                             (0.47, 0.31, TOP - 0.1), (0.47, 0.312, 0.4), (0.465, 0.33, 0.03),
                             (0.55, 0.45, 0.006), (0.75, 0.62, 0.006), (1.0, 0.7, 0.006)], 0.004, col, M["T_Rubber"])

    # Old Soviet desk lamp at the back left: heavy round base, stem, joint, arm, round shade.
    E = M["T_Enamel"]
    bx, by = -0.36, 0.17
    bt.cylinder("Lamp_Base", 0.075, 0.025, (bx, by, TOP + 0.0125), col, E, segments=32, bevel=0.004)
    bt.cylinder("Lamp_BaseCap", 0.045, 0.02, (bx, by, TOP + 0.035), col, E, segments=24, radius2=0.02)
    joint_low = Vector((bx, by, TOP + 0.045))
    joint = Vector((bx, by, TOP + 0.30))
    rod("Lamp_Stem", joint_low, joint, 0.009, col, M["T_Steel"])
    bt.sphere("Lamp_Joint", 0.016, joint, col, E)
    arm_dir = Vector((0.6, -0.55, -0.05)).normalized()
    arm_end = joint + arm_dir * 0.17
    rod("Lamp_Arm", joint, arm_end, 0.008, col, M["T_Steel"])
    bt.sphere("Lamp_Joint2", 0.013, arm_end, col, E)
    aim = Vector((0.12, -0.15, -1)).normalized()  # where the shade points (down at the chargers)
    shade_c = arm_end + aim * 0.05
    shade = bt.cylinder("Lamp_Shade", 0.085, 0.10, shade_c, col, E, segments=32, radius2=0.03, caps=False)
    shade.rotation_euler = Vector((0, 0, 1)).rotation_difference(-aim).to_euler()
    solid = shade.modifiers.new("Thickness", "SOLIDIFY")
    solid.thickness = 0.002
    top = bt.cylinder("Lamp_ShadeTop", 0.03, 0.006, arm_end + aim * 0.0, col, E, segments=24)
    top.rotation_euler = shade.rotation_euler
    bulb_pos = arm_end + aim * 0.045
    bt.sphere("Lamp_Bulb", 0.022, bulb_pos, col, M["Bulb"], scale=(1, 1, 1.3))
    light = bt.empty("LampLight", bulb_pos, col)
    light.rotation_euler = Vector((0, 0, -1)).rotation_difference(aim).to_euler()  # marker's -Z = light direction
    # Lamp cord to socket 0.
    end = plug("Lamp_Plug", 0, col, M)
    bt.cable("Lamp_Cord", [(bx + 0.05, by + 0.05, TOP + 0.008), (-0.2, 0.27, TOP + 0.005), (0.0, 0.27, TOP + 0.005),
                           (end[0], STRIP_Y + 0.03, TOP + 0.05), end], 0.0025, col, M["T_Rubber"])


def build_junk(col, M):
    """Level 0: dead batteries, scrap electronics and tools."""
    rng = np.random.default_rng(7)
    B = M["T_OldBattery"]
    # Tin can with dead batteries sticking out.
    cx, cy = 0.22, -0.03
    bt.cylinder("Junk_Tin", 0.04, 0.085, (cx, cy, TOP + 0.0425), col, M["T_Tin"], segments=28, caps=True)
    for i in range(4):
        a = i * 1.6
        tilt = (rng.uniform(-14, 14), rng.uniform(-14, 14), 0)
        bt.cylinder(f"Junk_TinBattery{i}", 0.0072, 0.05, (cx + 0.017 * math.cos(a), cy + 0.017 * math.sin(a),
                    TOP + 0.085 + 0.008), col, B, rotation=tilt, segments=12)
    # Loose dead batteries lying on the table.
    for i, (x, y) in enumerate([(0.06, -0.17), (0.09, -0.14), (0.13, -0.18), (0.30, -0.16)]):
        bt.cylinder(f"Junk_Battery{i}", 0.0072, 0.05, (x, y, TOP + 0.0072), col, B,
                    rotation=(90, 0, rng.uniform(0, 180)), segments=12)
    # An opened device: hollow case with a circuit board inside, its lid lying beside it.
    G = M["T_PlasticOld"]
    dx, dy = -0.17, -0.06
    case = bt.box("Junk_DeviceCase", (0.13, 0.09, 0.03), (dx, dy, TOP + 0.015), col, G, bevel=0.003)
    inner = bt.box("Junk_DeviceCut", (0.12, 0.08, 0.03), (dx, dy, TOP + 0.02 + 0.015), col, G)
    bt.cut(case, inner, G)
    bt.box("Junk_DevicePCB", (0.11, 0.07, 0.0016), (dx, dy, TOP + 0.0068), col, M["T_PCB"])
    for i in range(6):
        bt.box(f"Junk_Chip{i}", (rng.uniform(0.006, 0.016), rng.uniform(0.006, 0.012), 0.003),
               (dx + rng.uniform(-0.045, 0.045), dy + rng.uniform(-0.028, 0.028), TOP + 0.009), col,
               M["T_PlasticBlack"])
    bt.box("Junk_DeviceLid", (0.13, 0.09, 0.008), (-0.33, -0.15, TOP + 0.004), col, G, rotation=(0, 0, 25), bevel=0.002)
    # Loose wires out of the device.
    bt.cable("Junk_WireRed", [(dx + 0.04, dy, TOP + 0.01), (dx + 0.09, dy - 0.03, TOP + 0.004),
                              (dx + 0.12, dy - 0.09, TOP + 0.003), (dx + 0.07, dy - 0.15, TOP + 0.003)],
             0.0015, col, M["T_PlasticRed"])
    bt.cable("Junk_WireBlack", [(dx + 0.04, dy + 0.01, TOP + 0.01), (dx + 0.1, dy + 0.02, TOP + 0.003),
                                (dx + 0.16, dy + 0.06, TOP + 0.003)], 0.0015, col, M["T_Rubber"])
    # Pliers.
    px, py = 0.33, 0.06
    bt.box("Junk_PliersJaw", (0.05, 0.012, 0.006), (px - 0.05, py, TOP + 0.003), col, M["T_Steel"], bevel=0.002)
    for i, ang in enumerate((-10, 10)):
        bt.box(f"Junk_PliersHandle{i}", (0.10, 0.012, 0.008), (px + 0.025, py + (0.012 if ang > 0 else -0.012),
               TOP + 0.004), col, M["T_PlasticRed"], rotation=(0, 0, ang), bevel=0.003)
    # Screwdriver.
    bt.cylinder("Junk_ScrewdriverHandle", 0.012, 0.09, (0.04, 0.10, TOP + 0.012), col, M["T_PlasticRed"],
                rotation=(0, 90, 10), segments=10, bevel=0.003)
    bt.cylinder("Junk_ScrewdriverShaft", 0.0028, 0.10, (0.04 + 0.094 * math.cos(math.radians(10)),
                0.10 + 0.094 * math.sin(math.radians(10)), TOP + 0.012), col, M["T_Steel"], rotation=(0, 90, 10))
    # Roll of tape.
    tape = bt.cylinder("Junk_Tape", 0.045, 0.045, (0.40, -0.17, TOP + 0.0225), col, M["T_Tape"], segments=32)
    bt.cut(tape, bt.cylinder("Junk_TapeCut", 0.033, 0.06, (0.40, -0.17, TOP + 0.0225), col, M["T_Tape"], segments=32),
           M["T_Cardboard"])


def build_level(level, col, M):
    if level == 0:
        build_junk(col, M)
        return
    if level == 1:
        back = charger("L1_ChargerA", -0.12, -0.04, (1, 2), col, M)
        charger_cable("L1_ChargerA_Cable", back, plug("L1_PlugA", 1, col, M), col, M, sag=0.02)
    elif level == 2:
        back = charger("L2_ChargerA", -0.17, -0.04, (1, 2), col, M)
        charger_cable("L2_ChargerA_Cable", back, plug("L2_PlugA", 1, col, M), col, M, sag=0.03)
        back = charger("L2_ChargerB", -0.07, -0.04, (3, 4), col, M)
        charger_cable("L2_ChargerB_Cable", back, plug("L2_PlugB", 2, col, M), col, M, sag=-0.01)
        # "More cables": a spare extension lead from socket 4, over the back edge, coiled on the floor.
        end = plug("L2_PlugSpare", 4, col, M)
        bt.cable("L2_SpareCable", [end, (0.33, 0.27, TOP + 0.02), (0.30, 0.31, TOP - 0.02), (0.28, 0.32, 0.5),
                                   (0.2, 0.36, 0.02), (0.05, 0.45, 0.006), (-0.1, 0.40, 0.006), (-0.05, 0.33, 0.006),
                                   (0.08, 0.36, 0.006)], 0.0035, col, M["T_Rubber"])
    elif level == 3:
        for i, (x, bays) in enumerate([(-0.215, (1, 2)), (-0.115, (3, 4)), (-0.015, (5, 6))]):
            back = charger(f"L3_Smart{i + 1}", x, -0.05, bays, col, M, smart=True)
            charger_cable(f"L3_Smart{i + 1}_Cable", back, plug(f"L3_Plug{i + 1}", i + 1, col, M), col, M,
                          sag=0.02 - 0.015 * i)
        # Analog voltmeter with probe leads.
        vx, vy = 0.24, -0.09
        bt.box("L3_Voltmeter", (0.11, 0.07, 0.085), (vx, vy, TOP + 0.0425), col, M["T_PlasticBlack"], bevel=0.005)
        bt.box("L3_VoltmeterDial", (0.08, 0.002, 0.045), (vx, vy - 0.0355, TOP + 0.055), col, M["Dial"])
        bt.box("L3_VoltmeterNeedle", (0.0012, 0.0012, 0.035), (vx - 0.005, vy - 0.0375, TOP + 0.05), col,
               M["T_PlasticBlack"], rotation=(0, 25, 0))
        for i, (x, mat) in enumerate([(vx - 0.03, M["T_PlasticRed"]), (vx + 0.03, M["T_PlasticBlack"])]):
            bt.cylinder(f"L3_VoltmeterTerminal{i}", 0.006, 0.014, (x, vy - 0.025, TOP + 0.085 + 0.007), col, mat,
                        segments=12)
            bt.cable(f"L3_VoltmeterLead{i}", [(x, vy - 0.025, TOP + 0.098), (x + 0.01, vy - 0.06, TOP + 0.07),
                     (x + 0.03 * (1 if i else -1), vy - 0.12, TOP + 0.004), (x + 0.07 * (1 if i else -0.3), vy - 0.16,
                     TOP + 0.004)], 0.0018, col, mat)

def bake_table(col):
    """Joins the painted table parts into one mesh and bakes its worn paint (chips and rust on real edges)."""
    parts = [o for o in col.objects if o.name.startswith("Table_") and not o.name.startswith("Table_Foot")]
    table = bt.join(parts, "Table")
    bt.bake_worn_paint(table, TEX, "T_TablePaint", 2048, paint=(0.22, 0.26, 0.21))
    print(f"Baked T_TablePaint for {len(parts)} table parts")

# ============================================================================================ main

def main():
    bt.reset_scene()
    make_textures()
    M = {name: bt.preview_material(name, TEX) for name in TILES}
    M["TablePaint"] = bt.flat_material("TablePaint", (0.16, 0.19, 0.15), 0.6)
    M["Contact"] = bt.flat_material("Contact", (0.75, 0.62, 0.35), 0.3)
    M["LED"] = bt.flat_material("LED", (0.9, 0.9, 0.9), 0.3, emission=(1.0, 0.15, 0.1, 3.0))
    M["Screen"] = bt.flat_material("Screen", (0.05, 0.09, 0.07), 0.2, emission=(0.25, 0.6, 0.45, 0.6))
    M["Bulb"] = bt.flat_material("Bulb", (1.0, 0.92, 0.75), 0.2, emission=(1.0, 0.85, 0.6, 4.0))
    M["Dial"] = bt.flat_material("Dial", (0.88, 0.86, 0.78), 0.5)

    common = bt.collection("Common")
    levels = [bt.collection(f"Level{n}") for n in range(4)]
    build_table(common, M)
    build_strip_and_lamp(common, M)
    for n, col in enumerate(levels):
        build_level(n, col, M)
    bt.finalize(TILES)
    bake_table(common)

    os.makedirs(os.path.join(OUT, "export"), exist_ok=True)
    for n, col in enumerate(levels):
        objs = list(common.objects) + list(col.objects)
        bt.export_fbx(os.path.join(OUT, "export", f"Station_L{n}.fbx"), objs)
        print(f"Exported Station_L{n}.fbx: {len(objs)} objects, "
              f"{sum(len(o.data.polygons) for o in objs if o.type == 'MESH')} faces")

    bpy.ops.wm.save_as_mainfile(filepath=os.path.join(OUT, "Station.blend"))

    if "--no-render" not in sys.argv:
        bt.setup_preview((-0.9, -1.25, 1.55), (0.0, 0.0, TOP + 0.03), lens=38)
        os.makedirs(os.path.join(OUT, "previews"), exist_ok=True)
        for n in range(4):
            for m, col in enumerate(levels):
                col.hide_render = m != n
            bt.render(os.path.join(OUT, "previews", f"Station_L{n}.png"))


main()
