"""
Shared helpers for the BatteriesRecharged Blender scripts (run inside Blender 5.3, headless).

- Mesh primitives built with bmesh, placed in world space (metres, Z up).
- finalize(): applies modifiers (bevel, boolean), smooth shading by angle, and box-mapped UVs in world space,
  so every object gets the same texel density from tiling textures.
- Texture generation with numpy: seamless noise, and PNG maps in the game's specular workflow:
  <name>_albedo.png (RGB), <name>_spec.png (RGB = specular level, A = gloss), <name>_normal.png (OpenGL, +Y up).
- Preview materials (Principled BSDF) built from those maps, for renders in Blender only.
"""
import math
import os
import zlib

import bmesh
import bpy
import numpy as np
from mathutils import Euler, Matrix, Vector

# ----------------------------------------------------------------------------------------------- scene

def reset_scene():
    bpy.ops.wm.read_factory_settings(use_empty=True)


def collection(name, parent=None):
    col = bpy.data.collections.new(name)
    (parent or bpy.context.scene.collection).children.link(col)
    return col


def _link(obj, col):
    (col or bpy.context.scene.collection).objects.link(obj)
    return obj


def _object_from_bm(name, bm, col, location=(0, 0, 0), rotation=(0, 0, 0)):
    mesh = bpy.data.meshes.new(name)
    bm.to_mesh(mesh)
    bm.free()
    obj = bpy.data.objects.new(name, mesh)
    obj.location = location
    obj.rotation_euler = Euler([math.radians(a) for a in rotation])
    return _link(obj, col)


# ----------------------------------------------------------------------------------------------- primitives

def box(name, size, location, col, mat, rotation=(0, 0, 0), bevel=0.0):
    """A box of size (x, y, z) metres, centred on location. rotation in degrees."""
    bm = bmesh.new()
    bmesh.ops.create_cube(bm, size=1.0)
    for v in bm.verts:
        v.co = Vector((v.co.x * size[0], v.co.y * size[1], v.co.z * size[2]))
    obj = _object_from_bm(name, bm, col, location, rotation)
    obj.data.materials.append(mat)
    if bevel > 0:
        add_bevel(obj, bevel)
    return obj


def cylinder(name, radius, depth, location, col, mat, rotation=(0, 0, 0), segments=16, radius2=None,
             caps=True, bevel=0.0, smooth=True):
    """A cylinder (or cone with radius2) along its local Z, centred on location."""
    bm = bmesh.new()
    bmesh.ops.create_cone(bm, cap_ends=caps, cap_tris=False, segments=segments,
                          radius1=radius, radius2=radius if radius2 is None else radius2, depth=depth)
    obj = _object_from_bm(name, bm, col, location, rotation)
    obj.data.materials.append(mat)
    obj["smooth"] = smooth
    if bevel > 0:
        add_bevel(obj, bevel)
    return obj


def sphere(name, radius, location, col, mat, segments=16, rings=8, scale=(1, 1, 1)):
    bm = bmesh.new()
    bmesh.ops.create_uvsphere(bm, u_segments=segments, v_segments=rings, radius=radius)
    for v in bm.verts:
        v.co = Vector((v.co.x * scale[0], v.co.y * scale[1], v.co.z * scale[2]))
    obj = _object_from_bm(name, bm, col, location)
    obj.data.materials.append(mat)
    obj["smooth"] = True
    return obj


def cable(name, points, radius, col, mat, resolution=6):
    """A round cable along a smooth curve through points (world space). Converted to a mesh."""
    curve = bpy.data.curves.new(name, "CURVE")
    curve.dimensions = "3D"
    curve.bevel_depth = radius
    curve.bevel_resolution = 2
    curve.resolution_u = resolution
    curve.use_fill_caps = True
    spline = curve.splines.new("BEZIER")
    spline.bezier_points.add(len(points) - 1)
    for bp, p in zip(spline.bezier_points, points):
        bp.co = Vector(p)
        bp.handle_left_type = bp.handle_right_type = "AUTO"
    tmp = _link(bpy.data.objects.new(name + "_curve", curve), col)
    dg = bpy.context.evaluated_depsgraph_get()
    mesh = bpy.data.meshes.new_from_object(tmp.evaluated_get(dg))
    bpy.data.objects.remove(tmp)
    bpy.data.curves.remove(curve)
    mesh.name = name
    obj = _link(bpy.data.objects.new(name, mesh), col)
    mesh.materials.clear()
    mesh.materials.append(mat)
    obj["smooth"] = True
    return obj


def empty(name, location, col, rotation=(0, 0, 0), size=0.02):
    """A marker for the client code (battery bays, lamp light). Exported to FBX as a node."""
    obj = bpy.data.objects.new(name, None)
    obj.empty_display_type = "ARROWS"
    obj.empty_display_size = size
    obj.location = location
    obj.rotation_euler = Euler([math.radians(a) for a in rotation])
    return _link(obj, col)


# ----------------------------------------------------------------------------------------------- modifiers

def add_bevel(obj, width, segments=2):
    mod = obj.modifiers.new("Bevel", "BEVEL")
    mod.width = width
    mod.segments = segments
    mod.limit_method = "ANGLE"
    mod.angle_limit = math.radians(40)


def cut(obj, cutter, cutter_mat=None):
    """Boolean difference: cutter is removed after finalize(). The cut faces get cutter_mat."""
    if cutter_mat is not None:
        cutter.data.materials.clear()
        cutter.data.materials.append(cutter_mat)
        if cutter_mat.name not in [m.name for m in obj.data.materials]:
            obj.data.materials.append(cutter_mat)
    mod = obj.modifiers.new("Cut", "BOOLEAN")
    mod.operation = "DIFFERENCE"
    mod.solver = "EXACT"
    mod.material_mode = "TRANSFER"
    mod.object = cutter
    cutter.hide_render = True
    cutter.hide_viewport = True
    cutter["cutter"] = True
    # Booleans must run before the bevel, so move this modifier to the top.
    while obj.modifiers.find(mod.name) > 0:
        bpy.context.view_layer.objects.active = obj
        with bpy.context.temp_override(object=obj):
            bpy.ops.object.modifier_move_up(modifier=mod.name)


def finalize(tile_sizes, seed_offset=True):
    """Bakes modifiers, shading and world-space box-mapped UVs into every mesh. Removes boolean cutters.
    tile_sizes: material name -> metres one texture tile covers."""
    dg = bpy.context.evaluated_depsgraph_get()
    objects = [o for o in bpy.data.objects if o.type == "MESH"]
    for obj in objects:
        if obj.get("cutter"):
            continue
        if obj.modifiers:
            dg = bpy.context.evaluated_depsgraph_get()
            mesh = bpy.data.meshes.new_from_object(obj.evaluated_get(dg))
            old = obj.data
            obj.modifiers.clear()
            obj.data = mesh
            mesh.name = old.name
            if old.users == 0:
                bpy.data.meshes.remove(old)
        mesh = obj.data
        for poly in mesh.polygons:
            poly.use_smooth = True
        mesh.set_sharp_from_angle(angle=math.radians(50 if obj.get("smooth") else 30))
        if not obj.get("keep_uv"):  # lathe parts and cards have their own UVs
            _box_uv(obj, tile_sizes, seed_offset)
    for obj in [o for o in bpy.data.objects if o.get("cutter")]:
        bpy.data.objects.remove(obj)


def _box_uv(obj, tile_sizes, seed_offset):
    mesh = obj.data
    bm = bmesh.new()
    bm.from_mesh(mesh)
    uv = bm.loops.layers.uv.verify()
    mw = obj.matrix_world
    rot = mw.to_3x3().normalized()
    rng = np.random.default_rng(zlib.crc32(obj.name.encode()))
    offset = rng.random(2) if seed_offset else np.zeros(2)
    for face in bm.faces:
        mat = mesh.materials[face.material_index] if mesh.materials else None
        tile = tile_sizes.get(mat.name if mat else "", 0.5)
        n = rot @ face.normal
        axis = max(range(3), key=lambda i: abs(n[i]))
        for loop in face.loops:
            p = mw @ loop.vert.co
            if axis == 2:
                u, v = p.x, p.y
            elif axis == 0:
                u, v = p.y, p.z
            else:
                u, v = p.x, p.z
            loop[uv].uv = (u / tile + offset[0], v / tile + offset[1])
    bm.to_mesh(mesh)
    bm.free()


# ----------------------------------------------------------------------------------------------- textures

def noise(size, freq, seed):
    """Seamless (tiling) noise, 0..1: white noise low-passed in the frequency domain. freq = features per tile."""
    rng = np.random.default_rng(seed)
    white = rng.standard_normal((size, size))
    k = np.fft.fftfreq(size) * size
    kk = np.sqrt(k[:, None] ** 2 + k[None, :] ** 2)
    filt = np.exp(-(kk / max(freq, 0.5)) ** 2)
    out = np.real(np.fft.ifft2(np.fft.fft2(white) * filt))
    out -= out.min()
    return out / max(out.max(), 1e-9)


def fbm(size, freq, seed, octaves=5, gain=0.5):
    total = np.zeros((size, size))
    amp, norm = 1.0, 0.0
    for i in range(octaves):
        total += amp * noise(size, freq * (2 ** i), seed + i * 101)
        norm += amp
        amp *= gain
    return total / norm


def streaks(size, freq, seed, axis=0):
    """Long thin scratches or streaks along one axis."""
    rng = np.random.default_rng(seed)
    white = rng.standard_normal((size, size))
    k = np.fft.fftfreq(size) * size
    ky, kx = (k[:, None], k[None, :])
    along, across = (kx, ky) if axis == 0 else (ky, kx)
    filt = np.exp(-(along / 1.5) ** 2) * np.exp(-(across / freq) ** 2)
    out = np.real(np.fft.ifft2(np.fft.fft2(white) * filt))
    out -= out.min()
    return out / max(out.max(), 1e-9)


def smoothstep(a, b, x):
    t = np.clip((x - a) / (b - a), 0, 1)
    return t * t * (3 - 2 * t)


def lerp(a, b, t):
    t = t[..., None] if np.ndim(t) == 2 and np.ndim(a) == 3 or np.ndim(b) == 3 else t
    return a + (b - a) * t


def rgb(color, size):
    return np.ones((size, size, 3)) * np.array(color)


def normal_from_height(height, strength):
    dx = (np.roll(height, -1, axis=1) - np.roll(height, 1, axis=1)) * strength
    dy = (np.roll(height, -1, axis=0) - np.roll(height, 1, axis=0)) * strength
    n = np.stack([-dx, -dy, np.ones_like(height)], axis=-1)
    n /= np.linalg.norm(n, axis=-1, keepdims=True)
    return n * 0.5 + 0.5


def save_png(path, data):
    """data: HxWx3 or HxWx4 floats 0..1. Row 0 is the bottom (Blender's pixel order)."""
    h, w = data.shape[:2]
    if data.shape[2] == 3:
        data = np.concatenate([data, np.ones((h, w, 1))], axis=-1)
    name = os.path.splitext(os.path.basename(path))[0]
    img = bpy.data.images.new(name, w, h, alpha=True)
    img.pixels.foreach_set(np.clip(data, 0, 1).astype(np.float32).ravel())
    img.filepath_raw = path
    img.file_format = "PNG"
    img.save()
    bpy.data.images.remove(img)


def save_texture_set(folder, name, albedo, spec_level, gloss, height, normal_strength=2.0):
    """Writes the three maps. spec_level and gloss: HxW arrays 0..1."""
    os.makedirs(folder, exist_ok=True)
    save_png(os.path.join(folder, f"{name}_albedo.png"), albedo)
    spec = np.concatenate([np.repeat(spec_level[..., None], 3, axis=-1), gloss[..., None]], axis=-1)
    save_png(os.path.join(folder, f"{name}_spec.png"), spec)
    save_png(os.path.join(folder, f"{name}_normal.png"), normal_from_height(height, normal_strength))


# ----------------------------------------------------------------------------------------------- materials

def preview_material(name, folder, emission=None):
    """A Principled BSDF that shows the texture set in Blender renders (gloss -> roughness)."""
    mat = bpy.data.materials.new(name)
    tree = mat.node_tree
    nodes, links = tree.nodes, tree.links
    bsdf = nodes.get("Principled BSDF")

    def tex(suffix, non_color):
        path = os.path.join(folder, f"{name}_{suffix}.png")
        node = nodes.new("ShaderNodeTexImage")
        node.image = bpy.data.images.load(path, check_existing=True)
        if non_color:
            node.image.colorspace_settings.name = "Non-Color"
        return node

    albedo, spec, normal = tex("albedo", False), tex("spec", True), tex("normal", True)
    links.new(albedo.outputs["Color"], bsdf.inputs["Base Color"])
    invert = nodes.new("ShaderNodeMath")
    invert.operation = "SUBTRACT"
    invert.inputs[0].default_value = 1.0
    links.new(spec.outputs["Alpha"], invert.inputs[1])
    links.new(invert.outputs[0], bsdf.inputs["Roughness"])
    links.new(spec.outputs["Color"], bsdf.inputs["Specular IOR Level"])
    nmap = nodes.new("ShaderNodeNormalMap")
    links.new(normal.outputs["Color"], nmap.inputs["Color"])
    links.new(nmap.outputs["Normal"], bsdf.inputs["Normal"])
    if emission is not None:
        bsdf.inputs["Emission Color"].default_value = (*emission[:3], 1)
        bsdf.inputs["Emission Strength"].default_value = emission[3]
    return mat


def flat_material(name, color, roughness=0.5, emission=None, alpha=1.0):
    """A plain colour material (LEDs, bulb, glass). The client sets the in-game colour of LEDs."""
    mat = bpy.data.materials.new(name)
    bsdf = mat.node_tree.nodes.get("Principled BSDF")
    bsdf.inputs["Base Color"].default_value = (*color, 1)
    bsdf.inputs["Roughness"].default_value = roughness
    bsdf.inputs["Alpha"].default_value = alpha
    if emission is not None:
        bsdf.inputs["Emission Color"].default_value = (*emission[:3], 1)
        bsdf.inputs["Emission Strength"].default_value = emission[3]
    return mat


# ----------------------------------------------------------------------------------------------- baked edge wear

class _Nodes:
    """Small helper to build shader node math with less noise."""

    def __init__(self, tree):
        self.nodes, self.links = tree.nodes, tree.links

    def new(self, kind, **props):
        node = self.nodes.new(kind)
        for key, value in props.items():
            setattr(node, key, value)
        return node

    def link(self, out, node, socket):
        self.links.new(out, node.inputs[socket])

    def math(self, op, a, b=None, clamp=False):
        node = self.new("ShaderNodeMath", operation=op, use_clamp=clamp)
        for i, value in enumerate((a, b)):
            if value is None:
                continue
            if isinstance(value, (int, float)):
                node.inputs[i].default_value = value
            else:
                self.links.new(value, node.inputs[i])
        return node.outputs[0]

    def step(self, value, lo, hi):
        """Smoothstep of value from lo to hi (0..1)."""
        node = self.new("ShaderNodeMapRange", interpolation_type="SMOOTHSTEP", clamp=True)
        self.links.new(value, node.inputs["Value"])
        node.inputs["From Min"].default_value = lo
        node.inputs["From Max"].default_value = hi
        return node.outputs["Result"]

    def noise(self, scale, detail=6.0, roughness=0.55, position=None):
        node = self.new("ShaderNodeTexNoise")
        node.inputs["Scale"].default_value = scale
        node.inputs["Detail"].default_value = detail
        node.inputs["Roughness"].default_value = roughness
        if position is not None:
            self.links.new(position, node.inputs["Vector"])
        return node.outputs["Fac"]

    def mix_rgb(self, factor, a, b):
        node = self.new("ShaderNodeMix", data_type="RGBA", clamp_factor=True)
        self.links.new(factor, node.inputs["Factor"])
        for socket, value in ((6, a), (7, b)):  # A and B colour inputs of the Mix node
            if isinstance(value, tuple):
                node.inputs[socket].default_value = (*value, 1)
            else:
                self.links.new(value, node.inputs[socket])
        return node.outputs[2]

    def mix_value(self, factor, a, b):
        return self.math("ADD", self.math("MULTIPLY", self.math("SUBTRACT", 1.0, factor), a),
                         self.math("MULTIPLY", factor, b))


def join(objects, name):
    bpy.ops.object.select_all(action="DESELECT")
    for obj in objects:
        obj.select_set(True)
    bpy.context.view_layer.objects.active = objects[0]
    bpy.ops.object.join()
    obj = bpy.context.view_layer.objects.active
    obj.name = obj.data.name = name
    return obj


def bake_worn_paint(obj, folder, name, size, paint, steel=(0.24, 0.24, 0.235), rust=(0.30, 0.14, 0.06), debug=False):
    """Gives obj its own UVs and bakes worn paint into <name>_albedo/_spec/_normal.png: chips and rust where the
    real edges and corners are (Cycles Bevel node), dirt in the corners (ambient occlusion), plus some random wear.
    Then puts a preview material with those maps on obj (all faces)."""
    scene = bpy.context.scene
    scene.render.engine = "CYCLES"
    scene.cycles.device = "CPU"
    scene.cycles.samples = 24

    # Own UVs: Smart UV Project packs the whole object into one texture.
    bpy.ops.object.select_all(action="DESELECT")
    obj.select_set(True)
    bpy.context.view_layer.objects.active = obj
    bpy.ops.object.mode_set(mode="EDIT")
    bpy.ops.mesh.select_all(action="SELECT")
    bpy.ops.uv.smart_project(angle_limit=math.radians(66), island_margin=0.004)
    bpy.ops.object.mode_set(mode="OBJECT")

    mat = bpy.data.materials.new(name + "_bake")
    tree = mat.node_tree
    n = _Nodes(tree)
    tree.nodes.remove(tree.nodes.get("Principled BSDF"))
    out = tree.nodes.get("Material Output")
    pos = n.new("ShaderNodeNewGeometry").outputs["Position"]
    geo_normal = n.new("ShaderNodeNewGeometry").outputs["Normal"]

    def edge_mask(radius, lo, hi):
        bevel = n.new("ShaderNodeBevel", samples=8)
        bevel.inputs["Radius"].default_value = radius
        dot = n.new("ShaderNodeVectorMath", operation="DOT_PRODUCT")
        n.link(bevel.outputs["Normal"], dot, 0)
        n.link(geo_normal, dot, 1)
        return n.step(n.math("SUBTRACT", 1.0, dot.outputs["Value"]), lo, hi)

    edge = edge_mask(0.004, 0.01, 0.06)        # sharp edges and corners
    edge_wide = edge_mask(0.02, 0.002, 0.05)   # wider band, for rust creeping in from the edges
    ao = n.new("ShaderNodeAmbientOcclusion", samples=16, only_local=True)
    ao.inputs["Distance"].default_value = 0.08
    cavity = n.math("SUBTRACT", 1.0, ao.outputs["AO"])

    chip_noise = n.noise(60, 8, 0.6, pos)
    # On an edge (edge = 1) about a third of it is chipped, where the noise is high; flat areas almost never.
    chips = n.step(n.math("ADD", n.math("MULTIPLY", edge, 0.5), n.math("MULTIPLY", chip_noise, 0.6)), 0.85, 0.88)
    spots = n.step(n.noise(140, 4, 0.5, pos), 0.77, 0.79)  # a few small chips on flat areas
    bare = n.math("MAXIMUM", chips, n.math("MULTIPLY", spots, 0.8))
    rust_noise = n.noise(14, 6, 0.6, pos)
    rusty = n.step(n.math("ADD", n.math("MULTIPLY", edge_wide, 0.45), n.math("MULTIPLY", rust_noise, 0.6)), 0.78, 0.84)
    grime = n.math("MAXIMUM", n.step(cavity, 0.15, 0.7), n.math("MULTIPLY", n.step(n.noise(3, 3, 0.5, pos),
                                                                                    0.45, 0.85), 0.6))
    variation = n.noise(8, 4, 0.5, pos)

    paint_col = n.mix_rgb(variation, tuple(c * 0.9 for c in paint), tuple(c * 1.1 for c in paint))
    dirty = n.mix_rgb(n.math("MULTIPLY", grime, 0.55), paint_col, (0.06, 0.06, 0.05))
    albedo = n.mix_rgb(bare, dirty, steel)
    albedo = n.mix_rgb(rusty, albedo, rust)
    spec = n.mix_value(rusty, n.mix_value(bare, 0.16, 0.45), 0.05)
    gloss = n.mix_value(rusty, n.mix_value(bare, n.math("SUBTRACT", 0.40, n.math("MULTIPLY", grime, 0.2)), 0.55), 0.12)
    height = n.math("ADD", n.math("SUBTRACT", 1.0, n.math("MULTIPLY", bare, 0.5)),
                    n.math("MULTIPLY", rusty, n.math("MULTIPLY", rust_noise, 0.3)))

    emit = n.new("ShaderNodeEmission")
    n.link(emit.outputs["Emission"], out, "Surface")
    target = n.new("ShaderNodeTexImage")
    tree.nodes.active = target
    obj.data.materials.clear()
    obj.data.materials.append(mat)

    def bake(socket, color_space):
        img = bpy.data.images.new(f"{name}_tmp", size, size, alpha=False, float_buffer=True)
        img.colorspace_settings.name = color_space
        target.image = img
        for link in list(emit.inputs["Color"].links):
            tree.links.remove(link)
        tree.links.new(socket, emit.inputs["Color"])
        bpy.ops.object.bake(type="EMIT", margin=8, use_clear=True)
        data = np.array(img.pixels[:], dtype=np.float32).reshape(size, size, 4)[..., :3]
        bpy.data.images.remove(img)
        return data

    if debug:  # the masks on their own, to tune the wear
        for label, socket in (("edge", edge), ("bare", bare), ("rust", rusty), ("grime", grime)):
            m = bake(socket, "Non-Color")
            save_png(os.path.join(folder, f"{name}_debug_{label}.png"), m)
    alb = bake(albedo, "Linear Rec.709")
    # No colour conversion: like the numpy textures, the colours given here are the values stored in the PNG.
    spec_level = bake(spec, "Non-Color")[..., 0]
    gloss_map = bake(gloss, "Non-Color")[..., 0]
    height_map = bake(height, "Non-Color")[..., 0]
    save_texture_set(folder, name, alb, spec_level, gloss_map, height_map, 4.0)

    obj.data.materials.clear()
    obj.data.materials.append(preview_material(name, folder))
    bpy.data.materials.remove(mat)
    return obj


# ----------------------------------------------------------------------------------------------- export and preview

def export_fbx(path, objects):
    bpy.ops.object.select_all(action="DESELECT")
    for obj in objects:
        obj.hide_set(False)
        obj.select_set(True)
    bpy.context.view_layer.objects.active = objects[0]
    bpy.ops.export_scene.fbx(
        filepath=path, use_selection=True, object_types={"MESH", "EMPTY"},
        apply_unit_scale=True, apply_scale_options="FBX_SCALE_ALL", bake_space_transform=True,
        axis_forward="-Z", axis_up="Y", mesh_smooth_type="FACE", use_mesh_modifiers=True,
        add_leaf_bones=False, path_mode="STRIP")


def setup_preview(camera_location, target, lens=40):
    scene = bpy.context.scene
    scene.render.engine = "CYCLES"
    scene.cycles.device = "CPU"
    scene.cycles.samples = 48
    scene.cycles.use_denoising = True
    scene.render.resolution_x, scene.render.resolution_y = 1280, 960
    world = bpy.data.worlds.new("World")
    world.node_tree.nodes["Background"].inputs["Color"].default_value = (0.05, 0.05, 0.055, 1)
    world.node_tree.nodes["Background"].inputs["Strength"].default_value = 1.0
    scene.world = world
    cam = bpy.data.objects.new("PreviewCamera", bpy.data.cameras.new("PreviewCamera"))
    cam.data.lens = lens
    scene.collection.objects.link(cam)
    cam.location = camera_location
    direction = Vector(target) - Vector(camera_location)
    cam.rotation_euler = direction.to_track_quat("-Z", "Y").to_euler()
    scene.camera = cam
    key = bpy.data.objects.new("Key", bpy.data.lights.new("Key", "AREA"))
    key.data.energy = 250
    key.data.size = 1.5
    key.location = (camera_location[0] * 0.5 - 1.0, camera_location[1] * 0.6, 2.6)
    key.rotation_euler = (Vector(target) - key.location).to_track_quat("-Z", "Y").to_euler()
    scene.collection.objects.link(key)
    fill = bpy.data.objects.new("Fill", bpy.data.lights.new("Fill", "AREA"))
    fill.data.energy = 60
    fill.data.size = 2.0
    fill.location = (1.8, -1.2, 1.6)
    fill.rotation_euler = (Vector(target) - fill.location).to_track_quat("-Z", "Y").to_euler()
    scene.collection.objects.link(fill)
    floor_mat = flat_material("PreviewFloor", (0.12, 0.115, 0.11), 0.8)
    floor = box("PreviewFloor", (6, 6, 0.02), (0, 0, -0.01), None, floor_mat)
    floor["preview_only"] = True
    return cam


def render(path):
    bpy.context.scene.render.filepath = path
    bpy.ops.render.render(write_still=True)


# ----------------------------------------------------------------------------------------------- lathe parts (cells)

def lathe(name, profile, col, mat, segments=24, v_values=None, smooth=True):
    """A round part made by turning a profile around the local Y axis. profile: [(radius, y), ...] in metres.
    A point with radius 0 closes the end with a fan. UVs: u goes around (0..1), v follows the profile
    (v_values per point, or the length along the profile, 0..1). Such a part keeps its UVs in finalize()."""
    if v_values is None:
        lengths = [0.0]
        for (r0, y0), (r1, y1) in zip(profile, profile[1:]):
            lengths.append(lengths[-1] + math.hypot(r1 - r0, y1 - y0))
        v_values = [l / lengths[-1] for l in lengths]
    bm = bmesh.new()
    uv = bm.loops.layers.uv.verify()
    rings = []
    for r, y in profile:
        if r < 1e-9:
            rings.append([bm.verts.new((0, y, 0))])
        else:
            rings.append([bm.verts.new((r * math.sin(2 * math.pi * i / segments), y,
                                        r * math.cos(2 * math.pi * i / segments))) for i in range(segments)])
    for k in range(len(rings) - 1):
        a, b = rings[k], rings[k + 1]
        va, vb = v_values[k], v_values[k + 1]
        for i in range(segments):
            j = (i + 1) % segments
            u0, u1 = i / segments, (i + 1) / segments
            if len(a) == 1:
                verts, uvs = [a[0], b[i], b[j]], [((u0 + u1) / 2, va), (u0, vb), (u1, vb)]
            elif len(b) == 1:
                verts, uvs = [a[i], b[0], a[j]], [(u0, va), ((u0 + u1) / 2, vb), (u1, va)]
            else:
                verts, uvs = [a[i], b[i], b[j], a[j]], [(u0, va), (u0, vb), (u1, vb), (u1, va)]
            face = bm.faces.new(verts)
            for loop, value in zip(face.loops, uvs):
                loop[uv].uv = value
    bm.normal_update()
    # The profile direction decides which way the faces point: make them point outwards.
    centre = Vector((0, sum(p[1] for p in profile) / len(profile), 0))
    outward = sum((f.normal.dot(f.calc_center_median() - centre) for f in bm.faces))
    if outward < 0:
        bmesh.ops.reverse_faces(bm, faces=bm.faces[:], flip_multires=False)
    obj = _object_from_bm(name, bm, col)
    obj.data.materials.append(mat)
    obj["smooth"] = smooth
    obj["keep_uv"] = True
    return obj


def planar_uv(obj, half_size, axes=(0, 2), flip_u=False):
    """UVs from a flat projection of the local coordinates: -half_size..+half_size maps to 0..1."""
    mesh = obj.data
    uv = mesh.uv_layers.active or mesh.uv_layers.new()
    for loop in mesh.loops:
        co = mesh.vertices[loop.vertex_index].co
        u = co[axes[0]] / (2 * half_size) + 0.5
        uv.data[loop.index].uv = (1 - u if flip_u else u, co[axes[1]] / (2 * half_size) + 0.5)
    obj["keep_uv"] = True


# ----------------------------------------------------------------------------------------------- printed labels

FONTS = "C:/Windows/Fonts/"


def srgb_to_linear(c):
    return tuple(x / 12.92 if x <= 0.04045 else ((x + 0.055) / 1.055) ** 2.4 for x in c)


def load_png(path):
    """The stored pixel values of a PNG as an HxWx4 array (row 0 at the bottom), as save_png() writes them."""
    img = bpy.data.images.load(path)
    w, h = img.size
    data = np.array(img.pixels[:], dtype=np.float32).reshape(h, w, 4)
    bpy.data.images.remove(img)
    return data


def label_texture(path, px, mm, background, elements):
    """Renders flat print (a battery sleeve, a card) to a PNG, seen straight from the front.
    px: (width, height) pixels. mm: (width, height) of the printed area in millimetres; all element positions
    are millimetres from the bottom-left corner. Colours are the values stored in the PNG (like save_png).
    Elements (dicts):
      {"rect": (x0, y0, x1, y1), "color": c}
      {"circle": (x, y, r), "color": c}
      {"text": s, "at": (x, y), "size": mm, "color": c, "font": "arialbd.ttf", "rot": deg, "squeeze": 0.85,
       "fit": max width mm, "align": "CENTER"|"LEFT"|"RIGHT"}
    Clears the scene objects before and after."""
    scene = bpy.context.scene
    _clear_objects()
    root = bpy.data.objects.new("LabelRoot", None)
    scene.collection.objects.link(root)
    root.scale = (1 / mm[0], 1 / mm[1], 1)
    mats = {}

    def material(color):
        key = tuple(round(c, 4) for c in color)
        if key not in mats:
            mat = bpy.data.materials.new("Print")
            tree = mat.node_tree
            tree.nodes.remove(tree.nodes.get("Principled BSDF"))
            emit = tree.nodes.new("ShaderNodeEmission")
            emit.inputs["Color"].default_value = (*srgb_to_linear(color), 1)
            tree.links.new(emit.outputs[0], tree.nodes.get("Material Output").inputs["Surface"])
            mats[key] = mat
        return mats[key]

    def place(obj, z):
        scene.collection.objects.link(obj)
        obj.location.z = z
        obj.parent = root

    def flat(name, bm, color, z):
        mesh = bpy.data.meshes.new(name)
        bm.to_mesh(mesh)
        bm.free()
        mesh.materials.append(material(color))
        obj = bpy.data.objects.new(name, mesh)
        place(obj, z)
        return obj

    bm = bmesh.new()
    for x, y in ((0, 0), (mm[0], 0), (mm[0], mm[1]), (0, mm[1])):
        bm.verts.new((x - mm[0] * 0.01 if x == 0 else x * 1.01, y - mm[1] * 0.01 if y == 0 else y * 1.01, 0))
    bm.faces.new(bm.verts)
    flat("Background", bm, background, 0.0)

    for k, el in enumerate(elements):
        z = 0.01 * (k + 1)
        if "rect" in el:
            x0, y0, x1, y1 = el["rect"]
            bm = bmesh.new()
            for x, y in ((x0, y0), (x1, y0), (x1, y1), (x0, y1)):
                bm.verts.new((x, y, 0))
            bm.faces.new(bm.verts)
            flat(f"Rect{k}", bm, el["color"], z)
        elif "circle" in el:
            x, y, r = el["circle"]
            bm = bmesh.new()
            bmesh.ops.create_circle(bm, cap_ends=True, segments=48, radius=r)
            bmesh.ops.translate(bm, verts=bm.verts, vec=(x, y, 0))
            flat(f"Circle{k}", bm, el["color"], z)
        else:
            curve = bpy.data.curves.new(f"Text{k}", "FONT")
            curve.body = el["text"]
            curve.font = bpy.data.fonts.load(FONTS + el.get("font", "arialbd.ttf"), check_existing=True)
            curve.size = el["size"]
            curve.align_x = el.get("align", "CENTER")
            curve.align_y = "CENTER"
            curve.materials.append(material(el["color"]))
            obj = bpy.data.objects.new(f"Text{k}", curve)
            scene.collection.objects.link(obj)
            squeeze = el.get("squeeze", 1.0)
            obj.scale = (squeeze, 1, 1)
            if "fit" in el:
                bpy.context.view_layer.update()
                width = obj.dimensions.x
                if width > el["fit"]:
                    obj.scale = (squeeze * el["fit"] / width, el["fit"] / width, 1)
            scene.collection.objects.unlink(obj)
            place(obj, z)
            obj.location.x, obj.location.y = el["at"]
            obj.rotation_euler.z = math.radians(el.get("rot", 0))

    cam = bpy.data.objects.new("LabelCam", bpy.data.cameras.new("LabelCam"))
    cam.data.type = "ORTHO"
    cam.data.ortho_scale = 1.0
    cam.data.clip_end = 100
    cam.location = (0.5, 0.5, 10)
    scene.collection.objects.link(cam)
    scene.camera = cam
    w, h = px
    # Ortho scale covers the wider side: stretch the camera so the 0..1 square fills a w x h image.
    scene.render.resolution_x, scene.render.resolution_y = w, h
    scene.render.pixel_aspect_x = 1.0
    scene.render.pixel_aspect_y = 1.0
    if w != h:
        scene.render.pixel_aspect_x = 1.0
        root.scale = (1 / mm[0] * (1 if w >= h else w / h), 1 / mm[1] * (h / w if w >= h else 1), 1)
        root.location = (0, 0.5 - 0.5 * (h / w), 0) if w > h else (0.5 - 0.5 * (w / h), 0, 0)
    scene.render.resolution_percentage = 100
    scene.render.engine = "CYCLES"
    scene.cycles.device = "CPU"
    scene.cycles.samples = 16
    scene.cycles.use_denoising = False
    scene.cycles.max_bounces = 0
    scene.render.film_transparent = False
    scene.view_settings.view_transform = "Standard"
    scene.view_settings.look = "None"
    scene.render.image_settings.file_format = "PNG"
    scene.render.image_settings.color_mode = "RGB"
    scene.render.image_settings.color_depth = "8"
    world = scene.world or bpy.data.worlds.new("LabelWorld")
    scene.world = world
    world.node_tree.nodes["Background"].inputs["Color"].default_value = (0, 0, 0, 1)
    os.makedirs(os.path.dirname(path), exist_ok=True)
    scene.render.filepath = path
    bpy.ops.render.render(write_still=True)
    _clear_objects()  # also purges the print materials
    return load_png(path)


def _clear_objects():
    for obj in list(bpy.data.objects):
        bpy.data.objects.remove(obj)
    bpy.data.orphans_purge(do_recursive=True)
