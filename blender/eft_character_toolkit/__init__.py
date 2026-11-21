"""EFT Character Toolkit - Blender side.

Tag meshes as clothing or gear by name, check them against EFT's skeleton and export one FBX (+ textures) that the
EFT Character Toolkit Unity tools turn into prefabs, bundles and an SPT mod.

Names (the same rules the Unity tools read):
  clothing  [piece_]<upper|lower|head|hands>[variant][_armor|_vest|_facecover][_lodN]
  gear      <name>_Gear_<Backpack|Rig|Armor|Headwear|FaceCover|Eyewear|Headset>[_lodN]
"""

bl_info = {
    "name": "EFT Character Toolkit",
    "author": "trappuss",
    "version": (1, 2, 0),
    "blender": (4, 2, 0),
    "location": "3D View > Sidebar (N) > EFT",
    "description": "Tag clothing and gear by name suffix and export them for the EFT Character Toolkit Unity tools",
    "category": "Import-Export",
}

import json
import os
import re

import bpy
import numpy as np
from bpy.props import (BoolProperty, CollectionProperty, EnumProperty, FloatProperty, IntProperty, PointerProperty,
                       StringProperty)

from . import eft_build, eft_pose, eft_rig

VERSION = "1.2.1"
TOOL = "EFT Character Toolkit"
MAX_INFLUENCES = 4

# ------------------------------------------------------------------------------------------------ names

PARTS = ("upper", "lower", "head", "hands")
ALIASES = {
    "upper": ("upper", "top", "torso"),
    "lower": ("lower", "bottom", "pants", "legs"),
    "head": ("head",),
    "hands": ("hands", "hand", "arms", "arm"),
}
STATES = {"armor": "armor", "armour": "armor", "ar": "armor", "vest": "vest", "rig": "vest", "cr": "vest",
          "facecover": "facecover", "face_cover": "facecover", "custom": "facecover", "base": "base"}
GEAR_TYPES = ("Backpack", "Rig", "Armor", "Headwear", "FaceCover", "Eyewear", "Headset")
RIGID_TYPES = ("Headwear", "FaceCover", "Eyewear", "Headset")

_DUP = re.compile(r"\.\d{3}$")
_LOD = re.compile(r"[_\-. ]?lod[_\-]?([0-9]{1,6})$", re.I)
_STATE = re.compile(r"[_\-. ](armou?r|ar|vest|rig|cr|facecover|face_cover|custom|base)$", re.I)
_EXPLICIT = re.compile(r"^(?P<base>.+?)__(?P<st>armou?r|vest|rig|facecover|face_cover|base)"
                       r"(?P<lod>[_\-. ]?lod[_\-]?[0-9]{1,6})?$", re.I)
_ALIAS_LIST = sorted(((a, p) for p, al in ALIASES.items() for a in al), key=lambda x: -len(x[0]))
_PART = re.compile(r"^(?:(?P<piece>.*?)[_\-. ]+)?(?P<part>" + "|".join(a for a, _ in _ALIAS_LIST) +
                   r")(?:[_\-]?(?P<var>\d+|[a-z]))?$", re.I)
_GEAR = re.compile(r"^(?P<name>.+?)_Gear_(?P<type>" + "|".join(GEAR_TYPES) + r")(?:_lod(?P<lod>\d+))?$", re.I)


def parse_gear(name):
    """{'name', 'type', 'lod'} or None."""
    m = _GEAR.match(_DUP.sub("", (name or "").strip()))
    if not m:
        return None
    t = next(g for g in GEAR_TYPES if g.lower() == m.group("type").lower())
    return {"name": m.group("name"), "type": t, "lod": int(m.group("lod") or 0)}


def _match_part(n, r):
    m = _PART.match(n)
    if not m:
        return False
    tok = m.group("part").lower()
    r["part"] = next(p for a, p in _ALIAS_LIST if a == tok)
    r["variant"] = (m.group("var") or "").lower()
    r["piece"] = m.group("piece") or ""
    return True


def _parse_name(name, states):
    r = {"part": None, "variant": "", "piece": "", "lod": 0, "state": "base"}
    n = name
    lod_done = state_done = False
    for _ in range(2):
        if not lod_done:
            m = _LOD.search(n)
            if m and m.start() > 0:
                r["lod"], n, lod_done = int(m.group(1)), n[:m.start()], True
        if states and not state_done:
            m = _STATE.search(n)
            if m and m.start() > 0:
                r["state"], n, state_done = STATES[m.group(1).lower()], n[:m.start()], True
    if _match_part(n, r):
        return r
    if state_done:
        r2 = {"part": None, "variant": "", "piece": "", "lod": 0, "state": "base"}
        n2 = name
        m = _LOD.search(n2)
        if m and m.start() > 0:
            r2["lod"], n2 = int(m.group(1)), n2[:m.start()]
        if _match_part(n2, r2):
            return r2
    return None


def parse_clothing(name):
    """{'part', 'variant', 'piece', 'lod', 'state'} or None (gear names are not clothing)."""
    if not name or not name.strip() or parse_gear(name):
        return None
    n = _DUP.sub("", name.strip())
    m = _EXPLICIT.match(n)
    if m:
        r = _parse_name(m.group("base") + (m.group("lod") or ""), False)
        if r:
            r["state"] = STATES[m.group("st").lower()]
        return r
    return _parse_name(n, True)


def clean(s, fallback):
    """Lower-case letters, digits, '-' and '_' (the Unity tools' rule for file and bundle names)."""
    out = re.sub(r"[^a-z0-9\-]+", "_", (s or "").strip().lower()).strip("_")
    return out or fallback


def safe_file(s):
    """File-name form of a material name (the Unity tools look textures up by it)."""
    return re.sub(r"[^A-Za-z0-9_.\-]", "_", s or "material")


def base_name(ob):
    """The object's name without any tag this add-on reads."""
    g = parse_gear(ob.name)
    if g:
        return g["name"]
    c = parse_clothing(ob.name)
    if c:
        return c["piece"]
    n = _DUP.sub("", ob.name.strip())
    m = _LOD.search(n)
    return n[:m.start()] if m and m.start() > 0 else n


def label(ob):
    g = parse_gear(ob.name)
    if g:
        return f"gear: {g['name']} ({g['type']})" + (f" LOD{g['lod']}" if g["lod"] else "")
    c = parse_clothing(ob.name)
    if c:
        s = c["part"] + c["variant"]
        if c["piece"]:
            s += f" - piece '{c['piece']}'"
        if c["state"] != "base":
            s += f" ({c['state']} mesh)"
        if c["lod"]:
            s += f" LOD{c['lod']}"
        return s
    return None


def tagged_objects(objects):
    return [o for o in objects if o.type == "MESH" and (parse_gear(o.name) or parse_clothing(o.name))]


def unique_name(build, ob):
    """build(""), or build("2"), build("3")... when another object has the name (Blender would add .001, which the
    Unity tools ignore, so two pieces would clash)."""
    for i in [""] + [str(n) for n in range(2, 1000)]:
        cand = build(i)
        o = bpy.data.objects.get(cand)
        if o is None or o == ob:
            return cand
    return build("")


# ------------------------------------------------------------------------------------------------ rig / weights

def mesh_armature(ob):
    for m in ob.modifiers:
        if m.type == "ARMATURE" and m.object is not None:
            return m.object
    return ob.parent if ob.parent and ob.parent.type == "ARMATURE" else None


def find_rig(context):
    for ob in context.scene.objects:
        if ob.type == "ARMATURE" and ob.name.startswith(eft_rig.RIG_OBJECT):
            return ob
    for ob in context.scene.objects:
        if ob.type == "ARMATURE" and "Base HumanPelvis" in ob.data.bones:
            return ob
    return None


def weight_stats(ob, bones):
    """(vertices with no weight on a bone, vertices with more than MAX_INFLUENCES bones, groups that are not bones
    but carry weight)."""
    idx = {g.index: g.name for g in ob.vertex_groups}
    none = over = 0
    stray = set()
    for v in ob.data.vertices:
        n = 0
        for g in v.groups:
            if g.weight <= 0:
                continue
            name = idx.get(g.group)
            if name in bones:
                n += 1
            elif name is not None:
                stray.add(name)
        if n == 0:
            none += 1
        elif n > MAX_INFLUENCES:
            over += 1
    return none, over, sorted(stray)


def fix_weights(ob, bones, limit=MAX_INFLUENCES):
    """Keep the `limit` largest bone weights per vertex, normalise them, drop zero weights. Returns vertices changed."""
    groups = {g.index: g for g in ob.vertex_groups if g.name in bones}
    changed = 0
    for v in ob.data.vertices:
        ws = [(g.group, g.weight) for g in v.groups if g.group in groups]
        if not ws:
            continue
        keep = sorted((w for w in ws if w[1] > 0), key=lambda w: -w[1])[:limit]
        total = sum(w for _, w in keep)
        if total <= 0:
            continue
        new = {gi: w / total for gi, w in keep}
        if len(new) == len(ws) and all(abs(new.get(gi, -1) - w) < 1e-6 for gi, w in ws):
            continue
        for gi, _ in ws:
            if gi not in new:
                groups[gi].remove([v.index])
        for gi, w in new.items():
            groups[gi].add([v.index], w, "REPLACE")
        changed += 1
    return changed


def scaled(ob):
    return any(abs(s - 1.0) > 1e-4 for s in ob.scale)


def check(context, objects):
    """(errors, warnings) for exporting these tagged meshes."""
    errors, warnings = [], []
    if not objects:
        errors.append("No object is tagged. Select meshes and use 'Tag as clothing' or 'Tag as gear'.")
        return errors, warnings
    rigs = {mesh_armature(o) for o in objects}
    if None in rigs:
        for o in objects:
            if mesh_armature(o) is None:
                errors.append(f"{o.name}: not bound to the EFT armature (use 'Bind to EFT armature' or 'Make rigid head item').")
        rigs.discard(None)
    if len(rigs) > 1:
        errors.append("The tagged meshes use different armatures: " + ", ".join(sorted(r.name for r in rigs)) + ". Use one.")
    for rig in rigs:
        worst, odd = eft_rig.table_error(rig)
        missing = [x for x in odd if x.startswith("no ")]
        if missing:
            errors.append(f"Armature '{rig.name}' is not EFT's skeleton ({', '.join(missing[:4])}). Use 'Add EFT armature'.")
        elif worst > 0.001 or odd:
            warnings.append(f"Armature '{rig.name}' differs from EFT's skeleton by up to {worst * 1000:.1f} mm: the game "
                            "uses its own skeleton, so check the fit in game.")
        if scaled(rig):
            errors.append(f"Armature '{rig.name}' is scaled: apply its scale (Ctrl+A > Scale).")
    bones = set(eft_rig.BONES)
    seen = {}
    for o in objects:
        if scaled(o):
            errors.append(f"{o.name}: apply its scale (Ctrl+A > Scale).")
        if not o.data.polygons:
            errors.append(f"{o.name}: has no faces.")
        key = _DUP.sub("", o.name)
        if key in seen:
            errors.append(f"{o.name} and {seen[key]} have the same name once Blender's .001 is removed: rename one.")
        seen[key] = o.name
        if mesh_armature(o) is None:
            continue
        none, over, stray = weight_stats(o, bones)
        if none:
            errors.append(f"{o.name}: {none} vertices have no bone weight (weight paint them or use 'Bind to EFT armature').")
        if over:
            warnings.append(f"{o.name}: {over} vertices use more than {MAX_INFLUENCES} bones (fixed on export).")
        if stray:
            warnings.append(f"{o.name}: weight on groups that are not EFT bones is dropped: {', '.join(stray[:5])}.")
        g = parse_gear(o.name)
        if g and g["type"] in RIGID_TYPES:
            groups = {vg.index: vg.name for vg in o.vertex_groups}
            other = {groups.get(x.group) for v in o.data.vertices for x in v.groups if x.weight > 0} - {"Base HumanHead", None}
            if other & bones:
                warnings.append(f"{o.name}: {g['type']} weighted to more than the head is built skinned (like a balaclava); "
                                "use 'Make rigid head item' for a helmet, glasses or a headset.")
        if not o.material_slots or not any(s.material for s in o.material_slots):
            warnings.append(f"{o.name}: has no material.")
    by_part = {}
    for o in objects:
        c = parse_clothing(o.name)
        if c:
            by_part.setdefault((c["part"], c["variant"]), []).append(c)
    for (p, v), rows in by_part.items():
        if not any(r["lod"] == 0 for r in rows):
            errors.append(f"{p}{v}: has no LOD0 mesh.")
        for r in rows:
            if r["state"] in ("armor", "vest") and p != "upper":
                errors.append(f"{p}{v}: {r['state']} meshes exist for tops (upper) only.")
            if r["state"] == "facecover" and p != "head":
                errors.append(f"{p}{v}: face-cover meshes exist for heads only.")
    return errors, warnings


# ------------------------------------------------------------------------------------------------ textures

def _linked_image(sock, depth=0):
    """(image, output socket name) feeding a socket, through normal-map / reroute / colour nodes."""
    if sock is None or not sock.is_linked or depth > 6:
        return None, None
    link = sock.links[0]
    node = link.from_node
    if node.type == "TEX_IMAGE" and node.image:
        return node.image, link.from_socket.name
    if node.type == "NORMAL_MAP":
        return _linked_image(node.inputs.get("Color"), depth + 1)
    if node.type in ("REROUTE", "INVERT", "GAMMA", "BRIGHTCONTRAST", "HUE_SAT", "SEPARATE_COLOR", "SEPRGB", "MIX", "MIX_RGB"):
        for inp in node.inputs:
            if inp.is_linked and inp.type in ("RGBA", "VALUE", "VECTOR"):
                img, s = _linked_image(inp, depth + 1)
                if img:
                    return img, s
    return None, None


def _pixels(img):
    """(h, w, 4) float array of the image, or None."""
    w, h = img.size
    if w == 0 or h == 0:
        return None
    a = np.empty(w * h * 4, dtype=np.float32)
    img.pixels.foreach_get(a)
    return a.reshape(h, w, 4)


def _resize(px, w, h):
    if px.shape[0] == h and px.shape[1] == w:
        return px
    ys = (np.arange(h) * px.shape[0] / h).astype(int)
    xs = (np.arange(w) * px.shape[1] / w).astype(int)
    return px[ys][:, xs]


def _save_png(px, path):
    h, w = px.shape[:2]
    img = bpy.data.images.new("_ect_tmp", w, h, alpha=True)
    try:
        img.pixels.foreach_set(np.ascontiguousarray(px, dtype=np.float32).ravel())
        img.filepath_raw = path
        img.file_format = "PNG"
        img.save()
    finally:
        bpy.data.images.remove(img)


def material_info(mat):
    """{'base', 'alpha', 'alpha_channel', 'normal', 'rough', 'cutout'} from a Principled BSDF material."""
    info = {"base": None, "alpha": None, "alpha_channel": None, "normal": None, "rough": None, "cutout": False}
    if not mat or not mat.use_nodes:
        return info
    bsdf = next((n for n in mat.node_tree.nodes if n.type == "BSDF_PRINCIPLED"), None)
    if bsdf is None:
        return info
    info["base"], _ = _linked_image(bsdf.inputs.get("Base Color"))
    a = bsdf.inputs.get("Alpha")
    if a is not None and (a.is_linked or a.default_value < 0.999):
        info["cutout"] = True
        img, sock = _linked_image(a)
        info["alpha"], info["alpha_channel"] = img, ("A" if sock == "Alpha" else "R")
    info["normal"], _ = _linked_image(bsdf.inputs.get("Normal"))
    info["rough"], _ = _linked_image(bsdf.inputs.get("Roughness"))
    return info


def export_textures(mats, folder, log):
    """<mat>_d.png (alpha = opacity for a cut-out), <mat>_n.png, <mat>_g.png (gloss = 1 - roughness).
    Returns the names of the cut-out materials."""
    cutouts = []
    for mat in mats:
        info = material_info(mat)
        stem = os.path.join(folder, safe_file(mat.name))
        done = []
        base = _pixels(info["base"]) if info["base"] else None
        if base is not None:
            base = base.copy()
            if info["cutout"]:
                if info["alpha"] is not None and info["alpha"] != info["base"]:
                    al = _pixels(info["alpha"])
                    if al is not None:
                        base[..., 3] = _resize(al, base.shape[1], base.shape[0])[..., 3 if info["alpha_channel"] == "A" else 0]
            else:
                base[..., 3] = 1.0
            _save_png(base, stem + "_d.png")
            done.append("_d")
        elif info["base"] is None:
            log.append(f"WARNING material '{mat.name}': no image on Base Color, the Unity material gets no albedo.")
        if info["cutout"]:
            cutouts.append(mat.name)
        if info["normal"]:
            px = _pixels(info["normal"])
            if px is not None:
                px = px.copy()
                px[..., 3] = 1.0
                _save_png(px, stem + "_n.png")
                done.append("_n")
        if info["rough"]:
            px = _pixels(info["rough"])
            if px is not None:
                g = np.empty_like(px)
                g[..., 0] = g[..., 1] = g[..., 2] = 1.0 - px[..., 0]
                g[..., 3] = 1.0
                _save_png(g, stem + "_g.png")
                done.append("_g")
        log.append(f"material '{mat.name}': " + (", ".join(safe_file(mat.name) + d + ".png" for d in done) or "no textures") +
                   (" (cut-out)" if info["cutout"] else ""))
    return cutouts


# ------------------------------------------------------------------------------------------------ properties

class ECTBoneMapItem(bpy.types.PropertyGroup):
    eft: StringProperty()
    src: StringProperty(name="Your bone")


class ECTCompareItem(bpy.types.PropertyGroup):
    eft: StringProperty()
    src: StringProperty()
    dist: FloatProperty()
    angle: FloatProperty()


def _poll_src(self, ob):
    return ob.type == "ARMATURE" and "Base HumanPelvis" not in ob.data.bones


class ECTItemInfo(bpy.types.PropertyGroup):
    key: StringProperty()
    name: StringProperty(name="Name", description="Shown in game (empty = the default name)")
    description: StringProperty(name="Description", description="Shown when inspecting the item (empty = the default)")
    price: IntProperty(name="Price", min=0, description="Roubles (0 = the default price)")


class ECTProps(bpy.types.PropertyGroup):
    part: EnumProperty(name="Part", items=[("upper", "Upper (top)", ""), ("lower", "Lower (pants)", ""),
                                           ("head", "Head", ""), ("hands", "Hands", "")], default="upper")
    variant: StringProperty(name="Variant", description="Empty, digits or one letter: another prefab of the same part")
    state: EnumProperty(name="Mesh", items=[
        ("base", "Normal", "The mesh worn normally"),
        ("armor", "With body armour", "Top only: the mesh the game swaps in while body armour is worn"),
        ("vest", "With a rig", "Top only: the mesh the game swaps in while a vest-like rig is worn"),
        ("facecover", "With a face cover", "Head only: the mesh the game swaps in while a face cover is worn")], default="base")
    lod: IntProperty(name="LOD", min=0, max=5, default=0, description="0 = the full model, 1+ = lower detail versions")
    gear_type: EnumProperty(name="Type", items=[(t, t, "") for t in GEAR_TYPES], default="Backpack")
    gear_name: StringProperty(name="Name", description="Item name (empty = the object's name)")
    export_dir: StringProperty(name="Export folder", subtype="DIR_PATH",
                               description="A folder inside your Unity project's Assets folder")
    model_name: StringProperty(name="Model name", description="Names the FBX, prefabs and bundles (empty = the .blend's name)")
    selected_only: BoolProperty(name="Selected only", default=False, description="Export only the selected tagged meshes")
    show_list: BoolProperty(name="Tagged objects", default=True)
    src_armature: PointerProperty(name="Your armature", type=bpy.types.Object, poll=_poll_src,
                                  description="The armature your model came with. You pose it to match EFT's skeleton")
    bone_map: CollectionProperty(type=ECTBoneMapItem)
    show_map: BoolProperty(name="Bone map", default=False)
    show_fingers: BoolProperty(name="Fingers", default=False)
    compare_rows: CollectionProperty(type=ECTCompareItem)
    compare_note: StringProperty()
    items: CollectionProperty(type=ECTItemInfo)
    show_descriptions: BoolProperty(name="Descriptions", default=False)
    mod_name: StringProperty(name="Mod name", default="My EFT Characters",
                             description="The mod's folder name in SPT/user/mods and its name in modinfo.json")
    mod_version: StringProperty(name="Mod version", default="1.0.0")
    mod_license: StringProperty(name="License", default="MIT")
    clothing_trader: EnumProperty(name="Clothing trader", items=[(t, t.title(), "") for t in eft_build.TRADERS],
                                  default="RAGMAN")
    clothing_price: IntProperty(name="Clothing price", min=0, default=15000, description="Roubles, for every top and pants")
    gear_trader: EnumProperty(name="Gear trader", items=[(t, t.title(), "") for t in eft_build.TRADERS], default="RAGMAN")
    loyalty_level: IntProperty(name="Loyalty level", min=1, max=4, default=1)
    check_done: BoolProperty(default=False)
    check_errors: IntProperty()
    check_warnings: IntProperty()
    check_lines: StringProperty()
    build_ok: IntProperty(default=-2)          # -2 never, -1 running, 0 failed, 1 ok
    build_lines: StringProperty()
    mod_folder_built: StringProperty()
    show_build_log: BoolProperty(name="Last build log", default=False)


def props(context):
    return context.scene.eft_character_toolkit


def model_name(context):
    p = props(context)
    n = p.model_name or (os.path.splitext(os.path.basename(bpy.data.filepath))[0] if bpy.data.filepath else "")
    return clean(n, "character")


# ------------------------------------------------------------------------------------------------ operators

def _selected_meshes(context):
    return [o for o in context.selected_objects if o.type == "MESH"]


class ECT_OT_add_armature(bpy.types.Operator):
    bl_idname = "eft_character_toolkit.add_armature"
    bl_label = "Add EFT armature"
    bl_description = "Add EFT's character skeleton (the game's bind pose) to the scene"
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        if context.object and context.object.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        ob = eft_rig.build_armature(collection=context.collection)
        ob.show_in_front = True
        self.report({"INFO"}, f"Added '{ob.name}' ({len(eft_rig.BONES)} bones)")
        return {"FINISHED"}


class ECT_OT_tag_clothing(bpy.types.Operator):
    bl_idname = "eft_character_toolkit.tag_clothing"
    bl_label = "Tag as clothing"
    bl_description = "Rename the selected meshes to <piece>_<part>[variant][_state][_lodN]"
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        p = props(context)
        v = p.variant.strip().lower()
        if not re.fullmatch(r"(\d+|[a-z])?", v):
            self.report({"ERROR"}, "Variant must be empty, digits or one letter")
            return {"CANCELLED"}
        if p.state in ("armor", "vest") and p.part != "upper" or p.state == "facecover" and p.part != "head":
            self.report({"ERROR"}, "Armour / rig meshes are for tops, face-cover meshes for heads")
            return {"CANCELLED"}
        obs = _selected_meshes(context)
        if not obs:
            self.report({"ERROR"}, "Select one or more meshes")
            return {"CANCELLED"}
        for ob in obs:
            piece = re.sub(r"[^A-Za-z0-9\-]+", "_", base_name(ob)).strip("_")
            tail = p.part + v + ("_" + p.state if p.state != "base" else "") + (f"_lod{p.lod}" if p.lod else "")
            ob.name = unique_name(lambda i: ((piece + i + "_") if piece or i else "") + tail, ob)
        self.report({"INFO"}, f"Tagged {len(obs)} mesh(es) as {p.part}{v}")
        return {"FINISHED"}


class ECT_OT_tag_gear(bpy.types.Operator):
    bl_idname = "eft_character_toolkit.tag_gear"
    bl_label = "Tag as gear"
    bl_description = ("Rename the selected meshes to <name>_Gear_<Type>. Several selected meshes become the item's "
                      "LODs, most detailed first")
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        p = props(context)
        obs = _selected_meshes(context)
        if not obs:
            self.report({"ERROR"}, "Select one or more meshes")
            return {"CANCELLED"}
        name = re.sub(r"[^A-Za-z0-9\-]+", "_", (p.gear_name or base_name(obs[0]))).strip("_") or "gear"
        name = re.sub(r"_Gear$", "", name, flags=re.I)
        obs.sort(key=lambda o: -len(o.data.polygons))
        for i, ob in enumerate(obs):
            lod = i if len(obs) > 1 else p.lod
            ob.name = unique_name(lambda i: f"{name}{i}_Gear_{p.gear_type}" + (f"_lod{lod}" if lod else ""), ob)
        self.report({"INFO"}, f"Tagged '{name}' as {p.gear_type}" + (f" with {len(obs)} LODs" if len(obs) > 1 else ""))
        return {"FINISHED"}


class ECT_OT_bind(bpy.types.Operator):
    bl_idname = "eft_character_toolkit.bind"
    bl_label = "Bind to EFT armature"
    bl_description = "Parent the selected meshes to the EFT armature with automatic weights"
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        rig = find_rig(context)
        obs = _selected_meshes(context)
        if rig is None or not obs:
            self.report({"ERROR"}, "Needs the EFT armature in the scene and selected meshes")
            return {"CANCELLED"}
        if context.object and context.object.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        bpy.ops.object.select_all(action="DESELECT")
        for o in obs:
            o.select_set(True)
        rig.select_set(True)
        context.view_layer.objects.active = rig
        bpy.ops.object.parent_set(type="ARMATURE_AUTO")
        bones = set(eft_rig.BONES)
        fixed = sum(fix_weights(o, bones) for o in obs)
        self.report({"INFO"}, f"Bound {len(obs)} mesh(es); {fixed} vertices limited to {MAX_INFLUENCES} bones")
        return {"FINISHED"}


class ECT_OT_make_rigid(bpy.types.Operator):
    bl_idname = "eft_character_toolkit.make_rigid"
    bl_label = "Make rigid head item"
    bl_description = ("Weight the selected meshes 100% to the head bone (helmets, hats, glasses, headsets, masks): "
                      "the game hangs them from the head")
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        rig = find_rig(context)
        obs = _selected_meshes(context)
        if rig is None or not obs:
            self.report({"ERROR"}, "Needs the EFT armature in the scene and selected meshes")
            return {"CANCELLED"}
        for o in obs:
            mw = o.matrix_world.copy()
            o.vertex_groups.clear()
            vg = o.vertex_groups.new(name="Base HumanHead")
            vg.add(range(len(o.data.vertices)), 1.0, "REPLACE")
            mod = next((m for m in o.modifiers if m.type == "ARMATURE"), None) or o.modifiers.new("Armature", "ARMATURE")
            mod.object = rig
            o.parent = rig
            o.parent_type = "OBJECT"
            o.matrix_parent_inverse = rig.matrix_world.inverted()
            o.matrix_world = mw
        self.report({"INFO"}, f"{len(obs)} mesh(es) weighted to Base HumanHead")
        return {"FINISHED"}


class ECT_OT_fix_weights(bpy.types.Operator):
    bl_idname = "eft_character_toolkit.fix_weights"
    bl_label = "Fix weights"
    bl_description = f"Limit the selected meshes to {MAX_INFLUENCES} bones per vertex and normalise the weights"
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        obs = _selected_meshes(context)
        if context.object and context.object.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        n = sum(fix_weights(o, set(eft_rig.BONES)) for o in obs)
        self.report({"INFO"}, f"{n} vertices changed in {len(obs)} mesh(es)")
        return {"FINISHED"}


# ------------------------------------------------------------------------------------------------ posing your model

def _pose_ctx(op, context, need_map=True):
    p = props(context)
    rig, src = find_rig(context), p.src_armature
    if rig is None or src is None:
        op.report({"ERROR"}, "Needs the EFT armature (Add EFT armature) and your armature picked in the panel")
        return None
    eft_pose.ensure_map(p)
    m = {k: v for k, v in eft_pose.bone_map(p).items() if v in src.data.bones}
    if need_map and not m:
        op.report({"ERROR"}, "Map your bones first (Guess bone map, then check the Bone map list)")
        return None
    return p, rig, src, m


class ECT_OT_guess_map(bpy.types.Operator):
    bl_idname = "eft_character_toolkit.guess_map"
    bl_label = "Guess bone map"
    bl_description = "Fill the empty rows of the bone map from common bone names. Check every row afterwards"
    bl_options = {"REGISTER", "UNDO"}
    overwrite: BoolProperty(name="Replace filled rows", default=False)

    def execute(self, context):
        c = _pose_ctx(self, context, need_map=False)
        if c is None:
            return {"CANCELLED"}
        p, rig, src, _ = c
        g = eft_pose.guess_map(src)
        n = 0
        for it in p.bone_map:
            if it.eft in g and (self.overwrite or not it.src):
                it.src = g[it.eft]
                n += 1
        p.show_map = True
        empty = sum(1 for i in p.bone_map if not i.src)
        self.report({"INFO"}, f"Guessed {n} bone(s), {empty} row(s) empty: check the Bone map list")
        return {"FINISHED"}


class ECT_OT_clear_map(bpy.types.Operator):
    bl_idname = "eft_character_toolkit.clear_map"
    bl_label = "Clear bone map"
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        for it in props(context).bone_map:
            it.src = ""
        return {"FINISHED"}


class ECT_OT_save_map(bpy.types.Operator):
    bl_idname = "eft_character_toolkit.save_map"
    bl_label = "Save bone map"
    bl_description = "Save the bone map to a .json file, to reuse it for other models with the same skeleton"
    filepath: StringProperty(subtype="FILE_PATH")
    filter_glob: StringProperty(default="*.json", options={"HIDDEN"})

    def invoke(self, context, event):
        self.filepath = "bone_map.json"
        context.window_manager.fileselect_add(self)
        return {"RUNNING_MODAL"}

    def execute(self, context):
        m = eft_pose.bone_map(props(context))
        with open(self.filepath, "w", encoding="utf-8") as f:
            json.dump({"tool": TOOL, "map": m}, f, indent=1)
        self.report({"INFO"}, f"Saved {len(m)} row(s)")
        return {"FINISHED"}


class ECT_OT_load_map(bpy.types.Operator):
    bl_idname = "eft_character_toolkit.load_map"
    bl_label = "Load bone map"
    bl_options = {"REGISTER", "UNDO"}
    filepath: StringProperty(subtype="FILE_PATH")
    filter_glob: StringProperty(default="*.json", options={"HIDDEN"})

    def invoke(self, context, event):
        context.window_manager.fileselect_add(self)
        return {"RUNNING_MODAL"}

    def execute(self, context):
        p = props(context)
        eft_pose.ensure_map(p)
        try:
            with open(self.filepath, encoding="utf-8") as f:
                m = json.load(f).get("map", {})
        except (OSError, ValueError, AttributeError) as e:
            self.report({"ERROR"}, f"Not a bone map: {e}")
            return {"CANCELLED"}
        n = 0
        for it in p.bone_map:
            if it.eft in m:
                it.src = m[it.eft]
                n += 1
        self.report({"INFO"}, f"Loaded {n} row(s)")
        return {"FINISHED"}


class ECT_OT_fit_size(bpy.types.Operator):
    bl_idname = "eft_character_toolkit.fit_size"
    bl_label = "Fit size and place"
    bl_description = ("Scale your armature (and the meshes on it) so pelvis-to-head matches EFT's, move its pelvis onto "
                      "EFT's, and apply the transforms")
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        c = _pose_ctx(self, context)
        if c is None:
            return {"CANCELLED"}
        p, rig, src, m = c
        if context.object and context.object.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        try:
            k = eft_pose.fit_size(rig, src, m)
        except ValueError as e:
            self.report({"ERROR"}, str(e))
            return {"CANCELLED"}
        bpy.ops.object.select_all(action="DESELECT")
        for o in [src] + [o for o in src.children_recursive if o.type == "MESH"]:
            o.select_set(True)
        context.view_layer.objects.active = src
        bpy.ops.object.transform_apply(location=True, rotation=True, scale=True)
        note = eft_pose.facing_note(rig, src, m)
        self.report({"WARNING"} if note else {"INFO"}, f"Scaled x{k:.4g} and moved onto EFT's pelvis" + ("; " + note if note else ""))
        return {"FINISHED"}


class ECT_OT_compare(bpy.types.Operator):
    bl_idname = "eft_character_toolkit.compare"
    bl_label = "Compare"
    bl_description = "Measure how far each mapped bone is from EFT's (direction and joint distance), worst first"

    def execute(self, context):
        c = _pose_ctx(self, context)
        if c is None:
            return {"CANCELLED"}
        p, rig, src, m = c
        p.compare_rows.clear()
        rows = eft_pose.compare(rig, src, m)
        for eft, name, dist, ang in rows:
            r = p.compare_rows.add()
            r.eft, r.src, r.dist, r.angle = eft, name, dist, ang
        p.compare_note = eft_pose.facing_note(rig, src, m)
        good = sum(1 for r in rows if 0 <= r[3] < 5)
        self.report({"INFO"}, f"{len(rows)} bone(s), {good} within 5 deg" + (f"; worst {rows[0][1]} {rows[0][3]:.0f} deg" if rows else ""))
        return {"FINISHED"}


class ECT_OT_select_bone(bpy.types.Operator):
    bl_idname = "eft_character_toolkit.select_bone"
    bl_label = "Select bone"
    bl_description = "Select this bone of your armature in Pose Mode"
    bone: StringProperty()

    def execute(self, context):
        src = props(context).src_armature
        if src is None or self.bone not in src.data.bones:
            return {"CANCELLED"}
        if context.object and context.object.mode != "OBJECT" and context.object != src:
            bpy.ops.object.mode_set(mode="OBJECT")
        src.hide_set(False)
        src.select_set(True)
        context.view_layer.objects.active = src
        bpy.ops.object.mode_set(mode="POSE")
        for b in src.data.bones:
            b.select = b.select_head = b.select_tail = False
        b = src.data.bones[self.bone]
        b.select = True
        src.data.bones.active = b
        return {"FINISHED"}


class ECT_OT_show_both(bpy.types.Operator):
    bl_idname = "eft_character_toolkit.show_both"
    bl_label = "Overlay"
    bl_description = "Show both armatures in front of the meshes, EFT's as thin sticks, so you can see where they differ"

    def execute(self, context):
        c = _pose_ctx(self, context, need_map=False)
        if c is None:
            return {"CANCELLED"}
        _, rig, src, _ = c
        rig.hide_set(False)
        rig.show_in_front = src.show_in_front = True
        rig.data.display_type = "STICK"
        return {"FINISHED"}


class ECT_OT_align(bpy.types.Operator):
    bl_idname = "eft_character_toolkit.align"
    bl_label = "Align selected bones"
    bl_description = ("Pose Mode: turn the selected mapped bones so they point the way EFT's do (rotation only, your "
                      "bone lengths stay). Use it limb by limb, then adjust by hand")
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        c = _pose_ctx(self, context)
        if c is None:
            return {"CANCELLED"}
        p, rig, src, m = c
        if context.object != src or src.mode != "POSE":
            self.report({"ERROR"}, "Select bones of your armature in Pose Mode first")
            return {"CANCELLED"}
        names = [pb.name for pb in context.selected_pose_bones or []]
        n = eft_pose.align_bones(rig, src, m, names)
        skipped = sum(1 for x in names if x not in m.values())
        self.report({"INFO"}, f"Turned {n} bone(s)" + (f"; {skipped} selected bone(s) are not in the map" if skipped else ""))
        return {"FINISHED"}


class ECT_OT_pose_store(bpy.types.Operator):
    bl_idname = "eft_character_toolkit.pose_store"
    bl_label = "Pose"
    bl_description = "Save: remember your armature's pose (in the .blend). Restore: go back to it. Reset: the rest pose"
    bl_options = {"REGISTER", "UNDO"}
    mode: EnumProperty(items=[("store", "Save", ""), ("restore", "Restore", ""), ("reset", "Reset", "")])

    def execute(self, context):
        src = props(context).src_armature
        if src is None:
            self.report({"ERROR"}, "Pick your armature first")
            return {"CANCELLED"}
        if self.mode == "store":
            eft_pose.store_pose(src)
            self.report({"INFO"}, "Pose saved")
        elif self.mode == "restore":
            self.report({"INFO"}, f"Restored {eft_pose.restore_pose(src)} bone(s)")
        else:
            eft_pose.reset_pose(src)
            self.report({"INFO"}, "Back to the rest pose")
        return {"FINISHED"}


class ECT_OT_apply_pose(bpy.types.Operator):
    bl_idname = "eft_character_toolkit.apply_pose"
    bl_label = "Apply pose as rest pose"
    bl_description = ("Bake your armature's current pose into the meshes it deforms (shape keys included) and make it "
                      "the new rest pose")
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        src = props(context).src_armature
        if src is None:
            self.report({"ERROR"}, "Pick your armature first")
            return {"CANCELLED"}
        try:
            n = eft_pose.apply_pose_as_rest(src)
        except ValueError as e:
            self.report({"ERROR"}, str(e))
            return {"CANCELLED"}
        self.report({"INFO"}, f"Pose baked into {n} mesh(es) and set as the rest pose")
        return {"FINISHED"}


class ECT_OT_move_weights(bpy.types.Operator):
    bl_idname = "eft_character_toolkit.move_weights"
    bl_label = "Move weights to EFT armature"
    bl_description = ("For the selected meshes (or every mesh on your armature): merge your bones' weights into EFT's "
                      "bones by the map and deform them with the EFT armature")
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        c = _pose_ctx(self, context)
        if c is None:
            return {"CANCELLED"}
        p, rig, src, m = c
        if not eft_pose.is_rest(src):
            self.report({"ERROR"}, "Your armature is still posed: press Apply pose as rest pose first")
            return {"CANCELLED"}
        if context.object and context.object.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        obs = [o for o in _selected_meshes(context) if mesh_armature(o) == src] or eft_pose.deformed_meshes(src)
        if not obs:
            self.report({"ERROR"}, "No mesh is deformed by your armature")
            return {"CANCELLED"}
        lost, moved = set(), 0
        bones = set(eft_rig.BONES)
        for o in obs:
            g, missing = eft_pose.move_weights(o, src, rig, m)
            moved += g
            lost.update(missing)
            fix_weights(o, bones)
        msg = f"{len(obs)} mesh(es) now on '{rig.name}' ({moved} groups merged)"
        if lost:
            msg += f"; {len(lost)} bone(s) have no mapped parent, their weights were left: {', '.join(sorted(lost)[:5])}"
        self.report({"WARNING"} if lost else {"INFO"}, msg + ". Your armature can be deleted now.")
        return {"FINISHED"}


def _export_set(context):
    p = props(context)
    src = context.selected_objects if p.selected_only else context.scene.objects
    return tagged_objects(src)


class ECT_OT_check(bpy.types.Operator):
    bl_idname = "eft_character_toolkit.check"
    bl_label = "Check"
    bl_description = "List what would stop the export or look wrong in game"

    def execute(self, context):
        errors, warnings = check(context, _export_set(context))
        _store_check(props(context), errors, warnings)
        for w in warnings:
            self.report({"WARNING"}, w)
        for e in errors:
            self.report({"ERROR"}, e)
        if not errors and not warnings:
            self.report({"INFO"}, "All good")
        return {"FINISHED"}


class ECT_OT_export(bpy.types.Operator):
    bl_idname = "eft_character_toolkit.export"
    bl_label = "Export to Unity"
    bl_description = "Write <model>/<model>.fbx, its textures and <model>.ect.json into the export folder"

    def execute(self, context):
        p = props(context)
        if not p.export_dir:
            self.report({"ERROR"}, "Set the export folder (inside your Unity project's Assets folder)")
            return {"CANCELLED"}
        if context.object and context.object.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        obs = _export_set(context)
        errors, warnings = check(context, obs)
        _store_check(p, errors, warnings)
        if errors:
            for e in errors:
                self.report({"ERROR"}, e)
            return {"CANCELLED"}
        log = export(context, obs, bpy.path.abspath(p.export_dir), model_name(context))
        for w in warnings + [x for x in log if x.startswith("WARNING")]:
            self.report({"WARNING"}, w)
        self.report({"INFO"}, log[-1])
        return {"FINISHED"}


def export(context, obs, export_dir, model):
    """Writes the FBX, textures and sidecar. Returns log lines (last = summary)."""
    log = []
    folder = os.path.join(export_dir, model)
    os.makedirs(folder, exist_ok=True)
    if "assets" not in os.path.normpath(folder).lower().split(os.sep):
        log.append("WARNING the export folder is not inside a Unity project's Assets folder: copy it there.")
    bones = set(eft_rig.BONES)
    for o in obs:
        if mesh_armature(o) is not None:
            fix_weights(o, bones)
    rig = mesh_armature(obs[0])
    export_obs = obs + [rig]

    hidden = []
    for o in export_obs:
        if o.hide_get() or o.hide_viewport:
            hidden.append((o, o.hide_get(), o.hide_viewport))
            o.hide_set(False)
            o.hide_viewport = False
    prev_sel = list(context.selected_objects)
    prev_active = context.view_layer.objects.active
    try:
        bpy.ops.object.select_all(action="DESELECT")
        for o in export_obs:
            if not o.visible_get():
                raise RuntimeError(f"'{o.name}' is in a hidden or excluded collection: show it and export again")
            o.select_set(True)
        context.view_layer.objects.active = rig
        fbx = os.path.join(folder, model + ".fbx")
        bpy.ops.export_scene.fbx(
            filepath=fbx, use_selection=True, object_types={"ARMATURE", "MESH"}, global_scale=1.0,
            apply_unit_scale=True, apply_scale_options="FBX_SCALE_UNITS", axis_forward="-Z", axis_up="Y",
            use_space_transform=True, bake_space_transform=False, use_mesh_modifiers=True, mesh_smooth_type="OFF",
            use_triangles=False, use_tspace=False, use_custom_props=False, colors_type="SRGB", add_leaf_bones=True,
            primary_bone_axis="Y", secondary_bone_axis="X", use_armature_deform_only=False, armature_nodetype="NULL",
            bake_anim=False, path_mode="AUTO", embed_textures=False)
    finally:
        for o, h, hv in hidden:
            o.hide_set(h)
            o.hide_viewport = hv
        bpy.ops.object.select_all(action="DESELECT")
        for o in prev_sel:
            if o.name in context.view_layer.objects:
                o.select_set(True)
        context.view_layer.objects.active = prev_active

    mats = []
    for o in obs:
        for s in o.material_slots:
            if s.material and s.material not in mats:
                mats.append(s.material)
    cutouts = export_textures(mats, folder, log)
    with open(os.path.join(folder, model + ".ect.json"), "w", encoding="utf-8") as f:
        json.dump({"tool": TOOL, "version": VERSION, "cutoutMaterials": cutouts,
                   "items": sidecar_items(context, obs)}, f, indent=2)
    n_gear = len({parse_gear(o.name)["name"] for o in obs if parse_gear(o.name)})
    n_parts = len({(c["part"], c["variant"]) for c in (parse_clothing(o.name) for o in obs) if c})
    log.append(f"Exported {model}.fbx: {n_parts} clothing part(s), {n_gear} gear item(s), {len(mats)} material(s) -> {folder}")
    return log


# ------------------------------------------------------------------------------------------------ names & prices

GEAR_PRICES = {"Backpack": 40000, "Rig": 25000, "Armor": 60000, "Headwear": 30000, "FaceCover": 10000, "Eyewear": 8000,
               "Headset": 20000}


def pretty(s):
    """The Unity tools' default display name for a model or item name."""
    words = [w for w in re.split(r"[_ ]+", (s or "").replace("-", " ")) if w]
    return " ".join(w[0].upper() + w[1:] for w in words)


def item_list(context, obs=None):
    """[(key, kind, default name, default price)] for the items the tagged meshes make (hands are not sold)."""
    p = props(context)
    obs = tagged_objects(context.scene.objects) if obs is None else obs
    model = model_name(context)
    out, seen = [], set()
    for o in sorted(obs, key=lambda x: x.name.lower()):
        c = parse_clothing(o.name)
        if c and c["part"] != "hands":
            key = c["part"] + c["variant"]
            if key in seen:
                continue
            seen.add(key)
            base = pretty(model) + (" " + pretty(c["variant"]) if c["variant"] else "")
            kind = {"upper": "Top", "lower": "Pants", "head": "Head"}[c["part"]]
            name = base + {"upper": " top", "lower": " pants", "head": ""}[c["part"]]
            out.append((key, kind, name, p.clothing_price if c["part"] != "head" else 0))
            continue
        g = parse_gear(o.name)
        if g:
            key = "gear:" + g["name"].lower()
            if key in seen:
                continue
            seen.add(key)
            out.append((key, g["type"], pretty(g["name"]), GEAR_PRICES.get(g["type"], 20000)))
    return out


def item_info(p, key):
    return next((i for i in p.items if i.key == key), None)


def sidecar_items(context, obs):
    p = props(context)
    out = []
    for key, *_ in item_list(context, obs):
        i = item_info(p, key)
        if i and (i.name.strip() or i.description.strip() or i.price > 0):
            out.append({"key": key, "name": i.name.strip(), "description": i.description.strip(), "price": i.price})
    return out


class ECT_OT_edit_items(bpy.types.Operator):
    bl_idname = "eft_character_toolkit.edit_items"
    bl_label = "Edit names and prices"
    bl_description = "Add a row for each item, to give it its own name, description and price"
    bl_options = {"REGISTER", "UNDO"}

    def execute(self, context):
        p = props(context)
        for key, *_ in item_list(context):
            if item_info(p, key) is None:
                p.items.add().key = key
        return {"FINISHED"}


# ------------------------------------------------------------------------------------------------ test poses

class ECT_OT_test_pose(bpy.types.Operator):
    bl_idname = "eft_character_toolkit.test_pose"
    bl_label = "Test pose"
    bl_description = "Pose the EFT armature to see how your meshes bend. Reset puts it back"
    bl_options = {"REGISTER", "UNDO"}
    mode: EnumProperty(items=[("arms_up", "Arms up", ""), ("crouch", "Crouch", ""), ("walk", "Walk", ""),
                              ("aim", "Aim", ""), ("reset", "Reset", "")])

    def execute(self, context):
        rig = find_rig(context)
        if rig is None:
            self.report({"ERROR"}, "Add the EFT armature first")
            return {"CANCELLED"}
        eft_pose.test_pose(rig, self.mode)
        return {"FINISHED"}


# ------------------------------------------------------------------------------------------------ build without Unity

class ECTPrefs(bpy.types.AddonPreferences):
    bl_idname = __package__ or __name__
    unity_exe: StringProperty(name="Unity.exe", subtype="FILE_PATH",
                              description="Unity 2022.3 editor (Unity Hub installs it in Program Files\\Unity\\Hub\\Editor)")
    project_dir: StringProperty(name="WTT-SDK project", subtype="DIR_PATH", description="Your WTT-SDK Unity project folder")
    mods_folder: StringProperty(name="SPT mods folder", subtype="DIR_PATH", description="<SPT>\\SPT\\user\\mods")
    author: StringProperty(name="Author", description="Your name, shown in the mod's modinfo.json")

    def draw(self, context):
        draw_setup(self.layout, context)


def prefs(context):
    a = context.preferences.addons.get(ECTPrefs.bl_idname)
    return a.preferences if a else None


def unity_path(pr):
    exe = bpy.path.abspath(pr.unity_exe) if pr and pr.unity_exe else ""
    return exe if exe and os.path.isfile(exe) else eft_build.find_unity()


def build_problems(context):
    """What stops 'Build mod', as short lines."""
    pr = prefs(context)
    out = []
    if pr is None:
        return ["Enable the add-on in Preferences > Add-ons"]
    if not unity_path(pr):
        out.append("Unity 2022.3 not found: set Unity.exe")
    proj = bpy.path.abspath(pr.project_dir).rstrip("\\/") if pr.project_dir else ""
    pp = eft_build.project_problem(proj)
    if pp:
        out.append(pp)
    mods = bpy.path.abspath(pr.mods_folder).rstrip("\\/") if pr.mods_folder else ""
    if not mods:
        out.append("Set your SPT mods folder (<SPT>\\SPT\\user\\mods)")
    elif not os.path.isdir(mods):
        out.append("The SPT mods folder does not exist")
    if not pr.author.strip():
        out.append("Fill in the author")
    p = props(context)
    if not p.mod_name.strip():
        out.append("Give the mod a name (5 Mod settings)")
    if not re.fullmatch(r"\d+\.\d+\.\d+", p.mod_version.strip()):
        out.append("The mod version must look like 1.0.0 (5 Mod settings)")
    return out


_BUILD = {"job": None}


def _redraw():
    for w in bpy.context.window_manager.windows:
        for a in w.screen.areas:
            if a.type == "VIEW_3D":
                a.tag_redraw()


def start_build(context, report):
    """Checks, exports into the WTT project, installs the Unity tools and starts Unity in batch mode.
    Returns the Build job, or None (`report(kind, text)` says why)."""
    if _BUILD["job"] is not None and _BUILD["job"].running():
        report("ERROR", "A build is already running")
        return None
    p, pr = props(context), prefs(context)
    probs = build_problems(context)
    if probs:
        for x in probs:
            report("ERROR", x)
        return None
    proj = bpy.path.abspath(pr.project_dir).rstrip("\\/")
    if context.object and context.object.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")
    obs = _export_set(context)
    errors, warnings = check(context, obs)
    _store_check(p, errors, warnings)
    if errors:
        for e in errors:
            report("ERROR", e)
        return None
    model = model_name(context)
    try:
        log = export(context, obs, eft_build.export_dir(proj), model)
        log.append(eft_build.install_tools(proj))
    except (RuntimeError, OSError) as e:
        report("ERROR", str(e))
        return None
    if eft_build.project_open(proj):
        p.build_ok = 0
        p.build_lines = ("Exported to Assets/ECT Exports/" + model + ".\nYour WTT project is open in Unity, so it "
                         "can't be built in the background. In Unity, open Tools > EFT Character Toolkit, select the "
                         "export, press Scan selection and Build Everything - or close Unity and press Build mod again.")
        report("WARNING", "The project is open in Unity: build there, or close Unity and build again")
        return None
    settings = {
        "modsFolder": bpy.path.abspath(pr.mods_folder).rstrip("\\/"),
        "modName": p.mod_name.strip() or "My EFT Characters", "author": pr.author.strip(),
        "version": p.mod_version.strip() or "1.0.0", "license": p.mod_license.strip() or "MIT", "url": "",
        "clothingTrader": eft_build.TRADERS.index(p.clothing_trader), "clothingPrice": p.clothing_price,
        "gearTrader": eft_build.TRADERS.index(p.gear_trader), "loyaltyLevel": p.loyalty_level,
        "resetMaterialValues": False, "forceRebuild": False,
    }
    try:
        job = eft_build.Build(unity_path(pr), proj, model, settings)
    except OSError as e:
        report("ERROR", f"Could not start Unity: {e}")
        return None
    _BUILD["job"], _BUILD["pre"] = job, log
    p.build_ok = -1
    p.build_lines = "\n".join(log)
    return job


def finish_build(context, job):
    """Stores the result of a finished Unity run in the panel. Returns True when the mod was built."""
    if job.ok is None:
        job.finish()
    p, pr = props(context), prefs(context)
    p.build_ok = 1 if job.ok else 0
    name = re.sub(r'[<>:"/\\|?*\x00-\x1f]', "", p.mod_name).strip().rstrip(".") or "NewMod"   # = SafeFolderName
    p.mod_folder_built = os.path.join(bpy.path.abspath(pr.mods_folder).rstrip("\\/"), name) if job.ok else ""
    p.build_lines = "\n".join(_BUILD.get("pre", []) + job.lines)
    return job.ok


class ECT_OT_build(bpy.types.Operator):
    bl_idname = "eft_character_toolkit.build"
    bl_label = "Build mod"
    bl_description = ("Check, export, then build the prefabs, bundles and SPT mod with Unity in the background (no "
                      "Unity window). Takes one to a few minutes")
    _timer = None

    def execute(self, context):
        if start_build(context, lambda kind, text: self.report({kind}, text)) is None:
            return {"FINISHED"} if props(context).build_ok == 0 else {"CANCELLED"}
        self._timer = context.window_manager.event_timer_add(1.0, window=context.window)
        context.window_manager.modal_handler_add(self)
        self.report({"INFO"}, "Building in Unity (in the background)...")
        return {"RUNNING_MODAL"}

    def modal(self, context, event):
        if event.type != "TIMER":
            return {"PASS_THROUGH"}
        job = _BUILD["job"]
        _redraw()
        if job is not None and job.running():
            return {"PASS_THROUGH"}
        context.window_manager.event_timer_remove(self._timer)
        ok = job is not None and finish_build(context, job)
        self.report({"INFO"} if ok else {"ERROR"},
                    "Mod built - start the SPT server to load it" if ok else "Build failed: see the panel")
        return {"FINISHED"}


class ECT_OT_build_cancel(bpy.types.Operator):
    bl_idname = "eft_character_toolkit.build_cancel"
    bl_label = "Cancel build"

    def execute(self, context):
        if _BUILD["job"] is not None:
            _BUILD["job"].cancel()
        return {"FINISHED"}


class ECT_OT_open_folder(bpy.types.Operator):
    bl_idname = "eft_character_toolkit.open_folder"
    bl_label = "Open folder"
    path: StringProperty()

    def execute(self, context):
        if not os.path.isdir(self.path):
            self.report({"ERROR"}, "Folder not found: " + self.path)
            return {"CANCELLED"}
        if hasattr(os, "startfile"):
            os.startfile(self.path)
        return {"FINISHED"}


class ECT_OT_find_unity(bpy.types.Operator):
    bl_idname = "eft_character_toolkit.find_unity"
    bl_label = "Find Unity"
    bl_description = "Look for Unity 2022.3 where Unity Hub installs it"

    def execute(self, context):
        exe = eft_build.find_unity(refresh=True)
        if not exe:
            self.report({"ERROR"}, "Unity 2022.3 not found in Program Files\\Unity\\Hub\\Editor: install 2022.3.43f1 with Unity Hub")
            return {"CANCELLED"}
        prefs(context).unity_exe = exe
        self.report({"INFO"}, exe)
        return {"FINISHED"}


def _store_check(p, errors, warnings):
    p.check_done = True
    p.check_errors = len(errors)
    p.check_warnings = len(warnings)
    p.check_lines = "\n".join(["E " + e for e in errors] + ["W " + w for w in warnings])


# ------------------------------------------------------------------------------------------------ panel

def _lines(col, text, icon="NONE", limit=12, width=60):
    """Wrapped lines of `text` in a column."""
    import textwrap
    n = 0
    for para in text.split("\n"):
        for j, ln in enumerate(textwrap.wrap(para, width) or [""]):
            if n >= limit:
                col.label(text="...")
                return
            col.label(text=ln, icon=icon if j == 0 else "BLANK1")
            n += 1


def status(context):
    """[(ok, text)] and the next step."""
    p = props(context)
    rig = find_rig(context)
    obs = tagged_objects(context.scene.objects)
    unbound = [o for o in obs if mesh_armature(o) is None]
    probs = build_problems(context)
    rows = [
        (rig is not None, "EFT armature" if rig else "No EFT armature yet"),
        (bool(obs), f"{len(obs)} mesh(es) tagged, {len(item_list(context, obs))} item(s)" if obs else "Nothing tagged yet"),
        (not unbound if obs else None, f"{len(unbound)} tagged mesh(es) not bound" if unbound else "All tagged meshes bound"),
        (None if not p.check_done else p.check_errors == 0,
         "Not checked yet" if not p.check_done else f"Check: {p.check_errors} problem(s), {p.check_warnings} warning(s)"),
        (not probs, "Ready to build without Unity" if not probs else "Build setup: " + probs[0]),
    ]
    if rig is None:
        nxt = "Press Add EFT armature (1)"
    elif not obs:
        nxt = "Select meshes and tag them as clothing or gear (2)"
    elif unbound:
        nxt = "Bind the tagged meshes, or make head items rigid (3)"
    elif not p.check_done or p.check_errors:
        nxt = "Press Check and fix what it lists (6)" if p.check_done else "Press Check (6)"
    elif probs:
        nxt = "Set up Unity and your folders (6), or Export and build in Unity"
    else:
        nxt = "Press Build mod"
    return rows, nxt


class ECT_PT_panel(bpy.types.Panel):
    bl_label = f"EFT Character Toolkit {VERSION}"
    bl_idname = "ECT_PT_panel"
    bl_space_type = "VIEW_3D"
    bl_region_type = "UI"
    bl_category = "EFT"

    def draw(self, context):
        p = props(context)
        lay = self.layout
        rows, nxt = status(context)
        col = lay.column(align=True)
        for ok, text in rows:
            col.label(text=text, icon="CHECKMARK" if ok else ("ERROR" if ok is False else "RADIOBUT_OFF"))
        box = lay.box()
        box.label(text="Next: " + nxt, icon="FORWARD")
        if p.check_done and p.check_lines:
            sub = lay.column(align=True)
            for ln in p.check_lines.split("\n")[:4]:
                sub.label(text=ln[2:], icon="ERROR" if ln.startswith("E") else "INFO")
        job = _BUILD["job"]
        row = lay.row()
        row.scale_y = 1.6
        if job is not None and job.running():
            row.label(text=f"Building in Unity... {int(job.elapsed)} s", icon="SORTTIME")
            lay.operator(ECT_OT_build_cancel.bl_idname, icon="CANCEL")
        else:
            row.operator(ECT_OT_build.bl_idname, icon="PLAY")
        if p.build_ok >= 0 and p.build_lines:
            box = lay.box()
            box.label(text="Build done" if p.build_ok == 1 else "Build stopped", icon="CHECKMARK" if p.build_ok == 1 else "ERROR")
            lines = p.build_lines.split("\n")
            if p.build_ok == 1:
                lines = [l for l in lines if "Mod written" in l or "Start the SPT" in l or "WARNING" in l] or lines[-2:]
            else:
                lines = [l for l in lines if re.search(r"error|fail|missing|stopp|unity|cancel", l, re.I)] or lines[-6:]
            _lines(box.column(align=True), "\n".join(l.strip() for l in lines), limit=10)
            if p.build_ok == 1 and p.mod_folder_built:
                box.operator(ECT_OT_open_folder.bl_idname, text="Open mod folder", icon="FILE_FOLDER").path = p.mod_folder_built


class _Sub:
    bl_space_type = "VIEW_3D"
    bl_region_type = "UI"
    bl_category = "EFT"
    bl_parent_id = "ECT_PT_panel"


class ECT_PT_skeleton(_Sub, bpy.types.Panel):
    bl_label = "1  Skeleton and your model"
    bl_idname = "ECT_PT_skeleton"

    def draw(self, context):
        p = props(context)
        lay = self.layout
        rig = find_rig(context)
        if rig is None:
            lay.operator(ECT_OT_add_armature.bl_idname, icon="ADD")
        else:
            lay.label(text=f"Using '{rig.name}'", icon="ARMATURE_DATA")
        box = lay.box()
        box.label(text="Model has its own armature? Pose it to EFT's:", icon="POSE_HLT")
        box.prop(p, "src_armature", text="")
        src = p.src_armature
        if src is None:
            return
        row = box.row(align=True)
        row.operator(ECT_OT_guess_map.bl_idname, icon="VIEWZOOM")
        row.operator(ECT_OT_load_map.bl_idname, text="", icon="FILE_FOLDER")
        row.operator(ECT_OT_save_map.bl_idname, text="", icon="FILE_TICK")
        row.operator(ECT_OT_clear_map.bl_idname, text="", icon="X")
        mapped = sum(1 for it in p.bone_map if it.src)
        box.prop(p, "show_map", text=f"Bone map ({mapped} mapped)", icon="TRIA_DOWN" if p.show_map else "TRIA_RIGHT",
                 emboss=False)
        if p.show_map:
            box.prop(p, "show_fingers")
            col = box.column(align=True)
            for it in p.bone_map:
                info = eft_pose.KEY_INFO.get(it.eft)
                if info is None or info[2] and not p.show_fingers:
                    continue
                col.prop_search(it, "src", src.data, "bones", text=info[0])
            if not len(p.bone_map):
                col.label(text="Press Guess bone map to fill it")
        col = box.column(align=True)
        col.operator(ECT_OT_fit_size.bl_idname, icon="FULLSCREEN_ENTER")
        row = col.row(align=True)
        row.operator(ECT_OT_show_both.bl_idname, icon="XRAY")
        row.operator(ECT_OT_compare.bl_idname, icon="DRIVER_DISTANCE")
        col.operator(ECT_OT_align.bl_idname, icon="CON_ROTLIKE")
        row = col.row(align=True)
        row.operator(ECT_OT_pose_store.bl_idname, text="Save pose").mode = "store"
        row.operator(ECT_OT_pose_store.bl_idname, text="Restore").mode = "restore"
        row.operator(ECT_OT_pose_store.bl_idname, text="Reset").mode = "reset"
        col.operator(ECT_OT_apply_pose.bl_idname, icon="ARMATURE_DATA")
        col.operator(ECT_OT_move_weights.bl_idname, icon="MOD_VERTEX_WEIGHT")
        if p.compare_note:
            box.label(text=p.compare_note, icon="ERROR")
        if len(p.compare_rows):
            sub = box.column(align=True)
            sub.label(text="Worst bones (direction, joint distance):")
            for r in list(p.compare_rows)[:8]:
                ang = "-" if r.angle < 0 else f"{r.angle:.0f} deg"
                sub.operator(ECT_OT_select_bone.bl_idname, text=f"{r.src}: {ang}, {r.dist * 100:.1f} cm",
                             icon="ERROR" if r.angle >= 10 else "CHECKMARK", emboss=False).bone = r.src


class ECT_PT_tag(_Sub, bpy.types.Panel):
    bl_label = "2  Tag clothing and gear"
    bl_idname = "ECT_PT_tag"

    def draw(self, context):
        p = props(context)
        lay = self.layout
        box = lay.box()
        box.label(text="Clothing (selected meshes)", icon="MATCLOTH")
        box.prop(p, "part")
        row = box.row()
        row.prop(p, "variant")
        row.prop(p, "lod")
        box.prop(p, "state")
        box.operator(ECT_OT_tag_clothing.bl_idname, icon="SORTALPHA")
        box = lay.box()
        box.label(text="Gear (selected meshes)", icon="MOD_CLOTH")
        row = box.row()
        row.prop(p, "gear_type", text="")
        row.prop(p, "gear_name", text="")
        box.operator(ECT_OT_tag_gear.bl_idname, icon="SORTALPHA")
        obs = tagged_objects(context.scene.objects)
        box = lay.box()
        box.prop(p, "show_list", text=f"Tagged meshes ({len(obs)})", icon="TRIA_DOWN" if p.show_list else "TRIA_RIGHT",
                 emboss=False)
        if p.show_list:
            col = box.column(align=True)
            for o in sorted(obs, key=lambda x: x.name.lower()):
                r = col.row()
                r.label(text=o.name, icon="MESH_DATA")
                r.label(text=label(o))
            if not obs:
                col.label(text="Nothing tagged yet")


class ECT_PT_weights(_Sub, bpy.types.Panel):
    bl_label = "3  Weights and test poses"
    bl_idname = "ECT_PT_weights"

    def draw(self, context):
        lay = self.layout
        col = lay.column(align=True)
        col.label(text="Selected meshes:")
        col.operator(ECT_OT_bind.bl_idname, icon="CON_ARMATURE")
        col.operator(ECT_OT_make_rigid.bl_idname, icon="USER")
        col.operator(ECT_OT_fix_weights.bl_idname, icon="BRUSH_DATA")
        lay.label(text="See how it bends:")
        grid = lay.grid_flow(columns=2, align=True)
        for mode, text in (("arms_up", "Arms up"), ("crouch", "Crouch"), ("walk", "Walk"), ("aim", "Aim")):
            grid.operator(ECT_OT_test_pose.bl_idname, text=text).mode = mode
        lay.operator(ECT_OT_test_pose.bl_idname, text="Reset pose", icon="LOOP_BACK").mode = "reset"


class ECT_PT_items(_Sub, bpy.types.Panel):
    bl_label = "4  Names and prices"
    bl_idname = "ECT_PT_items"
    bl_options = {"DEFAULT_CLOSED"}

    def draw(self, context):
        p = props(context)
        lay = self.layout
        items = item_list(context)
        if not items:
            lay.label(text="Tag something first")
            return
        if any(item_info(p, k) is None for k, *_ in items):
            lay.operator(ECT_OT_edit_items.bl_idname, icon="GREASEPENCIL")
        lay.prop(p, "show_descriptions")
        for key, kind, name, price in items:
            box = lay.box()
            i = item_info(p, key)
            box.label(text=f"{kind}: {name}" + (f", {price:,} RUB" if price else ""))
            if i is None:
                continue
            row = box.row(align=True)
            row.prop(i, "name", text="")
            row.prop(i, "price", text="RUB")
            if p.show_descriptions:
                box.prop(i, "description", text="")
        lay.label(text="Empty name = the default name, price 0 = the default price.", icon="INFO")


class ECT_PT_mod(_Sub, bpy.types.Panel):
    bl_label = "5  Mod settings"
    bl_idname = "ECT_PT_mod"
    bl_options = {"DEFAULT_CLOSED"}

    def draw(self, context):
        p = props(context)
        pr = prefs(context)
        lay = self.layout
        lay.prop(p, "mod_name")
        if pr:
            lay.prop(pr, "author")
        row = lay.row()
        row.prop(p, "mod_version", text="Version")
        row.prop(p, "mod_license", text="License")
        lay.prop(p, "clothing_trader")
        lay.prop(p, "clothing_price")
        lay.prop(p, "gear_trader")
        lay.prop(p, "loyalty_level")


def draw_setup(lay, context):
    pr = prefs(context)
    if pr is None:
        lay.label(text="Enable the add-on in Preferences > Add-ons", icon="ERROR")
        return
    row = lay.row(align=True)
    row.prop(pr, "unity_exe")
    row.operator(ECT_OT_find_unity.bl_idname, text="", icon="VIEWZOOM")
    found = eft_build.find_unity()
    if not pr.unity_exe and found:
        lay.label(text="Found: " + found, icon="CHECKMARK")
    lay.prop(pr, "project_dir")
    lay.prop(pr, "mods_folder")
    proj = bpy.path.abspath(pr.project_dir).rstrip("\\/") if pr.project_dir else ""
    if proj and not eft_build.project_problem(proj):
        inst, bund = eft_build.tools_status(proj)
        if inst and inst == bund:
            lay.label(text=f"Unity tools v{inst} in the project", icon="CHECKMARK")
        elif bund:
            lay.label(text=f"Build mod installs the Unity tools v{bund}" + (f" (now v{inst})" if inst else ""), icon="INFO")
        elif inst:
            lay.label(text=f"Unity tools v{inst} in the project", icon="CHECKMARK")
        else:
            lay.label(text="Run INSTALL_UNITY_TOOLS.bat once", icon="ERROR")
    for x in build_problems(context):
        lay.label(text=x, icon="ERROR")


class ECT_PT_export(_Sub, bpy.types.Panel):
    bl_label = "6  Check, export and build"
    bl_idname = "ECT_PT_export"

    def draw(self, context):
        p = props(context)
        lay = self.layout
        lay.prop(p, "model_name", text="Model")
        lay.prop(p, "selected_only")
        row = lay.row(align=True)
        row.operator(ECT_OT_check.bl_idname, icon="CHECKMARK")
        row.operator(ECT_OT_build.bl_idname, icon="PLAY")
        box = lay.box()
        box.label(text="Build without opening Unity: set these once", icon="SETTINGS")
        draw_setup(box, context)
        box = lay.box()
        box.label(text="Or export and build in Unity yourself:", icon="EXPORT")
        box.prop(p, "export_dir")
        box.label(text=f"Writes {model_name(context)}/{model_name(context)}.fbx")
        box.operator(ECT_OT_export.bl_idname, icon="EXPORT")
        if p.build_lines:
            box = lay.box()
            box.prop(p, "show_build_log", text="Last build log", icon="TRIA_DOWN" if p.show_build_log else "TRIA_RIGHT",
                     emboss=False)
            if p.show_build_log:
                _lines(box.column(align=True), p.build_lines, limit=60, width=70)


classes = (ECTBoneMapItem, ECTCompareItem, ECTItemInfo, ECTProps, ECTPrefs, ECT_OT_add_armature, ECT_OT_tag_clothing,
           ECT_OT_tag_gear, ECT_OT_bind, ECT_OT_make_rigid, ECT_OT_fix_weights, ECT_OT_guess_map, ECT_OT_clear_map,
           ECT_OT_save_map, ECT_OT_load_map, ECT_OT_fit_size, ECT_OT_compare, ECT_OT_select_bone, ECT_OT_show_both,
           ECT_OT_align, ECT_OT_pose_store, ECT_OT_apply_pose, ECT_OT_move_weights, ECT_OT_edit_items, ECT_OT_test_pose,
           ECT_OT_build, ECT_OT_build_cancel, ECT_OT_open_folder, ECT_OT_find_unity, ECT_OT_check, ECT_OT_export,
           ECT_PT_panel, ECT_PT_skeleton, ECT_PT_tag, ECT_PT_weights, ECT_PT_items, ECT_PT_mod, ECT_PT_export)


def register():
    for c in classes:
        bpy.utils.register_class(c)
    bpy.types.Scene.eft_character_toolkit = PointerProperty(type=ECTProps)


def unregister():
    job = _BUILD.get("job")
    if job is not None and job.running():
        job.cancel()
    del bpy.types.Scene.eft_character_toolkit
    for c in reversed(classes):
        bpy.utils.unregister_class(c)
