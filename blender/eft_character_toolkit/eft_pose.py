"""Helpers for posing your own model to EFT's skeleton. You pose it; these tools measure, line up the bones you pick,
bake the pose and move the weights over.

Workflow: pick your armature, map its bones to EFT's (Guess fills what it can, you check it), Fit size, then pose with
Compare and Align selected bones as helpers, Apply pose as rest pose, and Move weights to EFT armature.
"""
import json
import re

import bpy
from mathutils import Matrix, Vector

from . import eft_rig

H = "Base Human"

# (EFT bone, label, the EFT joint its direction points at (None = no direction), finger?)
KEYS = [
    ("Pelvis", "Pelvis", "Spine1", False),
    ("Spine1", "Spine (lower)", "Spine2", False),
    ("Spine2", "Spine (middle)", "Spine3", False),
    ("Spine3", "Chest", "Neck", False),
    ("Neck", "Neck", "Head", False),
    ("Head", "Head", None, False),
]
for _s, _side in (("L", "Left"), ("R", "Right")):
    KEYS += [
        (_s + "Collarbone", _side + " collarbone", _s + "Upperarm", False),
        (_s + "Upperarm", _side + " upper arm", _s + "Forearm1", False),
        (_s + "Forearm1", _side + " forearm", _s + "Palm", False),
        (_s + "Palm", _side + " hand", _s + "Digit31", False),
        (_s + "Thigh1", _side + " thigh", _s + "Calf", False),
        (_s + "Calf", _side + " shin", _s + "Foot", False),
        (_s + "Foot", _side + " foot", _s + "Toe", False),
        (_s + "Toe", _side + " toe", None, False),
    ]
    for _d, _f in enumerate(("thumb", "index", "middle", "ring", "pinky"), 1):
        for _j in (1, 2, 3):
            KEYS.append((f"{_s}Digit{_d}{_j}", f"{_side} {_f} {_j}", f"{_s}Digit{_d}{_j + 1}" if _j < 3 else None, True))
KEY_INFO = {H + k: (lab, H + a if a else None, f) for k, lab, a, f in KEYS}


def eft_head(rig, eft_bone):
    """World position of an EFT joint, from the rig in the scene (or the built-in table)."""
    if rig is not None and eft_bone in rig.data.bones:
        return rig.matrix_world @ rig.data.bones[eft_bone].head_local
    return Vector(eft_rig.BONES[eft_bone][1])


def eft_dir(rig, eft_bone):
    aim = KEY_INFO[eft_bone][1]
    if aim is None:
        return None
    d = eft_head(rig, aim) - eft_head(rig, eft_bone)
    return d.normalized() if d.length > 1e-6 else None


def bone_map(props):
    return {it.eft: it.src for it in props.bone_map if it.src}


def src_head(src, name):
    return src.matrix_world @ src.pose.bones[name].head


def src_dir(src, name, eft_bone, m):
    """World direction of one of your bones: towards the bone mapped to EFT's aim joint, else head -> tail."""
    pb = src.pose.bones[name]
    aim = KEY_INFO[eft_bone][1]
    a = m.get(aim) if aim else None
    if a and a in src.pose.bones:
        d = src_head(src, a) - src_head(src, name)
    else:
        d = src.matrix_world.to_3x3() @ (pb.tail - pb.head)
    return d.normalized() if d.length > 1e-6 else None


def ensure_map(props):
    have = {it.eft for it in props.bone_map}
    for k, *_ in KEYS:
        if H + k not in have:
            it = props.bone_map.add()
            it.eft = H + k


# ------------------------------------------------------------------------------------------------ guessing

_SKIP = re.compile(r"twist|roll|ik|pole|target|end|nub|tip|helper|corr|bulge|jiggle|mch|org|ctrl|ctl|null|share|adjust",
                   re.I)


def _tokens(name):
    n = name.split(":")[-1].split("|")[-1]
    n = re.sub(r"^(def|drv|bip0?1|b|bn|jnt|j|c)[_\-. ]", "", n, flags=re.I)
    n = re.sub(r"(?<=[a-z])(?=[A-Z])|(?<=[A-Za-z])(?=\d)|(?<=\d)(?=[A-Za-z])", " ", n)
    return [t for t in re.split(r"[\s_\-.]+", n.lower()) if t]


def _side(tokens):
    if any(t in ("l", "left", "lf", "lft") for t in tokens):
        return "L", [t for t in tokens if t not in ("l", "left", "lf", "lft")]
    if any(t in ("r", "right", "rt", "rgt") for t in tokens):
        return "R", [t for t in tokens if t not in ("r", "right", "rt", "rgt")]
    return "", tokens


_PART_RX = [
    ("Collarbone", r"clavicle|collar(bone)?|shoulder"),
    ("Upperarm", r"(upper)?arm|uparm"),
    ("Forearm1", r"(fore|lower|low)arm|elbow"),
    ("Palm", r"hand|wrist|palm"),
    ("Thigh1", r"thigh|(up(per)?)leg"),
    ("Calf", r"calf|shin|knee|(low(er)?)?leg"),
    ("Foot", r"foot|ankle"),
    ("Toe", r"toes?(base)?|ball"),
]
_FINGERS = [(1, r"thumb"), (2, r"index|pointer"), (3, r"middle|mid"), (4, r"ring"), (5, r"pinky|little|small")]


def guess_map(src):
    """{EFT bone: your bone} from common bone names (Mixamo, Unreal, Rigify DEF, 3ds Max Biped and similar).
    Only a starting point: check every row."""
    bones = list(src.data.bones)
    depth = {b.name: len(b.parent_recursive) for b in bones}
    info = []
    for b in bones:
        if _SKIP.search(b.name):
            continue
        side, toks = _side(_tokens(b.name))
        info.append((b, side, toks, "".join(t for t in toks if not t.isdigit()), [int(t) for t in toks if t.isdigit()]))
    out = {}

    def first(pred):
        hits = sorted((i for i in info if pred(i)), key=lambda i: depth[i[0].name])
        return hits

    # torso
    p = first(lambda i: not i[1] and re.fullmatch(r"pelvis|hips?|root(pelvis)?|cog", i[3]))
    if p:
        out[H + "Pelvis"] = p[0][0].name
    spine = first(lambda i: not i[1] and re.fullmatch(r"spine|chest|upperchest|torso|back|abdomen", i[3]))
    if spine:
        names = [i[0].name for i in spine]
        out[H + "Spine1"] = names[0]
        out[H + "Spine3"] = names[-1]
        if len(names) >= 3:
            out[H + "Spine2"] = names[len(names) // 2]
        elif len(names) == 2:
            out[H + "Spine2"] = names[0]
    n = first(lambda i: not i[1] and i[3].startswith("neck"))
    if n:
        out[H + "Neck"] = n[0][0].name
    h = first(lambda i: not i[1] and i[3] == "head")
    if h:
        out[H + "Head"] = h[0][0].name
    # limbs: the shallowest bone per pattern, an exact word match before a partial one
    for s in ("L", "R"):
        used = set()
        for part, rx in _PART_RX:
            hits = first(lambda i: i[1] == s and i[0].name not in used and re.fullmatch(rx, i[3]) and
                         not any(re.search(f, i[3]) for _, f in _FINGERS))
            if part == "Upperarm":   # "shoulder" may be the upper arm on rigs with no collarbone word
                hits = [x for x in hits if x[0].name != out.get(H + s + "Collarbone")]
            if hits:
                out[H + s + part] = hits[0][0].name
                used.add(hits[0][0].name)
        for d, rx in _FINGERS:
            hits = first(lambda i: i[1] == s and re.search(rx, i[3]))
            for j, hit in enumerate(hits[:3], 1):
                out[f"{H}{s}Digit{d}{j}"] = hit[0].name
    return out


# ------------------------------------------------------------------------------------------------ measuring

def compare(rig, src, m):
    """[(EFT bone, your bone, joint distance m, direction difference deg)], worst angle first."""
    rows = []
    for eft, name in m.items():
        if name not in src.pose.bones or eft not in KEY_INFO:
            continue
        dist = (src_head(src, name) - eft_head(rig, eft)).length
        a, b = src_dir(src, name, eft, m), eft_dir(rig, eft)
        ang = a.angle(b) * 57.29578 if a is not None and b is not None else -1.0
        rows.append((eft, name, dist, ang))
    rows.sort(key=lambda r: (-r[3], -r[2]))
    return rows


def facing_note(rig, src, m):
    """A warning when your model faces another way than EFT's (-Y, Blender's front view)."""
    for a, b in (("LUpperarm", "RUpperarm"), ("LThigh1", "RThigh1"), ("LCollarbone", "RCollarbone")):
        la, ra = m.get(H + a), m.get(H + b)
        if la in src.pose.bones and ra in src.pose.bones:
            mine = (src_head(src, la) - src_head(src, ra))
            eft = eft_head(rig, H + a) - eft_head(rig, H + b)
            mine.z = eft.z = 0
            if mine.length > 1e-6 and eft.length > 1e-6:
                ang = mine.angle(eft) * 57.29578
                if ang > 45:
                    return f"Your model is turned {ang:.0f} deg from EFT's: face it to -Y (Blender's front view)"
            return ""
    return ""


def fit_size(rig, src, m):
    """Scale and move your armature object so pelvis-to-head height and the pelvis match EFT's. Returns the scale."""
    p, h = m.get(H + "Pelvis"), m.get(H + "Head")
    if p not in src.pose.bones or h not in src.pose.bones:
        raise ValueError("Map the pelvis and the head first")
    mine = (src_head(src, h) - src_head(src, p)).length
    eft = (eft_head(rig, H + "Head") - eft_head(rig, H + "Pelvis")).length
    if mine < 1e-6:
        raise ValueError("Your pelvis and head bones are at the same place")
    k = eft / mine
    src.scale = src.scale * k
    bpy.context.view_layer.update()
    src.location += eft_head(rig, H + "Pelvis") - src_head(src, p)
    bpy.context.view_layer.update()
    return k


# ------------------------------------------------------------------------------------------------ posing

def align_bones(rig, src, m, names):
    """Turn each named pose bone so it points the way its EFT bone does (rotation only: your bone lengths stay).
    Parents first, so a chain lines up in one go. Returns the bones turned."""
    inv = {v: k for k, v in m.items()}
    todo = sorted((n for n in names if n in inv and n in src.pose.bones),
                  key=lambda n: len(src.pose.bones[n].parent_recursive))
    to_arm = src.matrix_world.inverted().to_3x3()
    done = 0
    for n in todo:
        eft = inv[n]
        want = eft_dir(rig, eft)
        have = src_dir(src, n, eft, m)
        if want is None or have is None:
            continue
        pb = src.pose.bones[n]
        w, h = (to_arm @ want).normalized(), (to_arm @ have).normalized()
        if w.angle(h) < 1e-4:
            continue
        rot = h.rotation_difference(w).to_matrix().to_4x4()
        head = pb.matrix.translation.copy()
        pb.matrix = Matrix.Translation(head) @ rot @ Matrix.Translation(-head) @ pb.matrix
        bpy.context.view_layer.update()
        done += 1
    return done


def is_rest(src, tol=1e-5):
    I = Matrix.Identity(4)
    return all(all(abs(a - b) < tol for ra, rb in zip(pb.matrix_basis, I) for a, b in zip(ra, rb)) for pb in src.pose.bones)


def deformed_meshes(src):
    return [o for o in bpy.context.scene.objects if o.type == "MESH" and
            any(md.type == "ARMATURE" and md.object == src for md in o.modifiers)]


def _armature_only_coords(ob, src, key_index=None):
    """Vertex positions after only the armature modifier(s) of `src` (and, with key_index, only that shape key)."""
    saved = [(md, md.show_viewport) for md in ob.modifiers]
    for md, _ in saved:
        md.show_viewport = md.type == "ARMATURE" and md.object == src
    sk = (ob.show_only_shape_key, ob.active_shape_key_index)
    if key_index is not None:
        ob.show_only_shape_key, ob.active_shape_key_index = True, key_index
    try:
        dg = bpy.context.evaluated_depsgraph_get()
        dg.update()
        ev = ob.evaluated_get(dg)
        me = ev.to_mesh()
        try:
            if len(me.vertices) != len(ob.data.vertices):
                raise ValueError(f"'{ob.name}': a modifier before the armature changes the vertex count")
            co = [0.0] * (len(me.vertices) * 3)
            me.vertices.foreach_get("co", co)
        finally:
            ev.to_mesh_clear()
    finally:
        for md, v in saved:
            md.show_viewport = v
        ob.show_only_shape_key, ob.active_shape_key_index = sk
    return co


def apply_pose_as_rest(src):
    """Bake your armature's current pose into its meshes (shape keys included) and make it the rest pose."""
    obs = deformed_meshes(src)
    baked = []
    for ob in obs:
        keys = ob.data.shape_keys.key_blocks if ob.data.shape_keys else []
        baked.append((ob, _armature_only_coords(ob, src) if not keys else None,
                      [_armature_only_coords(ob, src, i) for i in range(len(keys))]))
    prev = bpy.context.view_layer.objects.active
    if bpy.context.object and bpy.context.object.mode != "OBJECT":
        bpy.ops.object.mode_set(mode="OBJECT")
    bpy.context.view_layer.objects.active = src
    bpy.ops.object.mode_set(mode="POSE")
    try:
        bpy.ops.pose.armature_apply(selected=False)
    finally:
        bpy.ops.object.mode_set(mode="OBJECT")
        bpy.context.view_layer.objects.active = prev
    for ob, co, keys in baked:
        if co is not None:
            ob.data.vertices.foreach_set("co", co)
        for kb, kco in zip(ob.data.shape_keys.key_blocks if keys else [], keys):
            kb.data.foreach_set("co", kco)
        if keys:
            ob.data.vertices.foreach_set("co", keys[0])
        ob.data.update()
    return len(obs)


def store_pose(src):
    src["ect_saved_pose"] = json.dumps({pb.name: [list(r) for r in pb.matrix_basis] for pb in src.pose.bones})


def restore_pose(src):
    d = json.loads(src.get("ect_saved_pose", "{}"))
    for name, mat in d.items():
        if name in src.pose.bones:
            src.pose.bones[name].matrix_basis = Matrix(mat)
    return len(d)


def reset_pose(src):
    for pb in src.pose.bones:
        pb.matrix_basis = Matrix.Identity(4)


# ------------------------------------------------------------------------------------------------ weights

def move_weights(ob, src, rig, m):
    """Merge your bones' vertex groups into EFT's bones by the map (an unmapped bone goes to its nearest mapped
    parent), then deform the mesh with the EFT armature. Returns (groups moved, bones with no mapped parent)."""
    to_eft = {}
    lost = []
    for b in src.data.bones:
        p = b
        while p is not None and p.name not in m.values():
            p = p.parent
        if p is None:
            lost.append(b.name)
            continue
        to_eft[b.name] = next(k for k, v in m.items() if v == p.name)
    groups = {g.index: g.name for g in ob.vertex_groups if g.name in to_eft}
    acc = {}
    for v in ob.data.vertices:
        for g in v.groups:
            if g.group in groups and g.weight > 0:
                e = to_eft[groups[g.group]]
                d = acc.setdefault(e, {})
                d[v.index] = d.get(v.index, 0.0) + g.weight
    for gi in sorted(groups, reverse=True):
        ob.vertex_groups.remove(ob.vertex_groups[groups[gi]])
    for e, ws in acc.items():
        vg = ob.vertex_groups.get(e) or ob.vertex_groups.new(name=e)
        for vi, w in ws.items():
            vg.add([vi], min(w, 1.0), "ADD")
    mw = ob.matrix_world.copy()
    for md in ob.modifiers:
        if md.type == "ARMATURE" and md.object == src:
            md.object = rig
    if not any(md.type == "ARMATURE" and md.object == rig for md in ob.modifiers):
        ob.modifiers.new("Armature", "ARMATURE").object = rig
    ob.parent = rig
    ob.parent_type = "OBJECT"
    ob.matrix_parent_inverse = rig.matrix_world.inverted()
    ob.matrix_world = mw
    return len(groups), [n for n in lost if any(g.name == n for g in ob.vertex_groups)]


# ------------------------------------------------------------------------------------------------ test poses

# (EFT bone, world axis, degrees), parents first. EFT faces -Y, +X is the character's left, +Z up.
TEST_POSES = {
    "arms_up": [("LUpperarm", "Y", -75), ("RUpperarm", "Y", 75), ("LForearm1", "Y", -20), ("RForearm1", "Y", 20)],
    "crouch": [("Spine1", "X", 20), ("LThigh1", "X", -95), ("RThigh1", "X", -95), ("LCalf", "X", 110), ("RCalf", "X", 110),
               ("LFoot", "X", -15), ("RFoot", "X", -15)],
    "walk": [("LThigh1", "X", -30), ("RThigh1", "X", 20), ("LCalf", "X", 20), ("RCalf", "X", 45),
             ("LUpperarm", "X", 25), ("RUpperarm", "X", -25), ("Spine2", "Z", 8)],
    "aim": [("Spine2", "Z", 25), ("Neck", "Z", -15), ("LUpperarm", "X", -60), ("RUpperarm", "X", -70), ("RUpperarm", "Z", 30),
            ("LForearm1", "X", -40), ("RForearm1", "X", -50), ("LPalm", "Y", 30)],
}
_AXES = {"X": Vector((1, 0, 0)), "Y": Vector((0, 1, 0)), "Z": Vector((0, 0, 1))}


def test_pose(rig, mode):
    """Pose the EFT armature to see how your meshes deform. 'reset' = back to the bind pose."""
    for pb in rig.pose.bones:
        pb.matrix_basis = Matrix.Identity(4)
    bpy.context.view_layer.update()
    if mode == "reset":
        return
    to_arm = rig.matrix_world.inverted().to_3x3()
    for bone, axis, deg in TEST_POSES[mode]:
        pb = rig.pose.bones.get(H + bone)
        if pb is None:
            continue
        rot = Matrix.Rotation(deg / 57.29578, 4, (to_arm @ _AXES[axis]).normalized())
        head = pb.matrix.translation.copy()
        pb.matrix = Matrix.Translation(head) @ rot @ Matrix.Translation(-head) @ pb.matrix
        bpy.context.view_layer.update()
