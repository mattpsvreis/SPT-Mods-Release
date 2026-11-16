# Make the template .blend body model makers start from, out of the field file.
# One mesh, with the points split at UV seams welded so a sculpt cannot tear them: keys Basis (the game's body), Classic
# and Natural to look at, Body (what is sculpted, starts as Classic) and Bust (relative to Body).
# blender -b --factory-startup --python tools/make_bodymodel_template.py -- <fem_field.bin> <bodymodel_export.py> <out.blend>
import bpy, hashlib, struct, sys
import numpy as np

field, script, out = sys.argv[sys.argv.index("--") + 1:][:3]
FLIP = np.array([-1.0, 1.0, 1.0])
HOME = "Classic"


def read_body(path):
    data = open(path, "rb").read()
    pos = [4]
    def take(size):
        pos[0] += size
        return data[pos[0] - size:pos[0]]
    def i32():
        return struct.unpack("<i", take(4))[0]
    def string():
        return take(i32()).decode()
    version = i32()
    assert version >= 3, "the field has no body models"
    i32()
    assert string() == "body", "the body must be the field's first set"
    for _ in range(i32()):
        string()
        take(64)
    n = i32()
    vec = lambda: np.frombuffer(take(n * 12), "<f4").reshape(-1, 3)
    P_bytes = data[pos[0]:pos[0] + n * 12]
    P, D = vec(), vec()
    vec()
    t = i32()
    T_bytes = data[pos[0]:pos[0] + t * 12]
    T = np.frombuffer(take(t * 12), "<i4").reshape(-1, 3)
    def pair():
        if not i32():
            return None
        a = vec()
        vec()
        return a
    B = pair()
    if version >= 4:
        pair()
    shapes = {string(): (D, B)}
    for _ in range(i32()):
        name, d = string(), vec()
        vec()
        b = pair()
        if version >= 4:
            pair()
        shapes[name] = (d, b if b is not None else B)
    return P, T, shapes, hashlib.sha256(P_bytes + T_bytes).digest()[:8].hex()


P, T, shapes, template_id = read_body(field)
assert HOME in shapes, f"the field has no {HOME} model"

# Weld what is one point on the game's body and on every model.
keys = np.round(np.hstack([P] + [P + d for d, _ in shapes.values()]) * 1e4).astype(np.int64)
_, first, to_blend = np.unique(keys, axis=0, return_index=True, return_inverse=True)
to_blend = to_blend.ravel()
tris = to_blend[T][:, [0, 2, 1]]  # mirroring X flips the winding
tris = tris[(tris[:, 0] != tris[:, 1]) & (tris[:, 1] != tris[:, 2]) & (tris[:, 2] != tris[:, 0])]
_, unique = np.unique(np.sort(tris, 1), axis=0, return_index=True)
tris = tris[np.sort(unique)]
welded = lambda shape: (shape[first] * FLIP).astype(np.float32).ravel()

for o in list(bpy.data.objects):
    bpy.data.objects.remove(o)
mesh = bpy.data.meshes.new("FemBody")
mesh.from_pydata((P[first] * FLIP).tolist(), [], tris.tolist())
mesh.update()
for polygon in mesh.polygons:
    polygon.use_smooth = True
o = bpy.data.objects.new("FemBody", mesh)
bpy.context.scene.collection.objects.link(o)
bpy.context.view_layer.objects.active = o
o.select_set(True)


def add_key(name, points, relative=None, value=0.0, lock=False):
    key = o.shape_key_add(name=name, from_mix=False)
    if points is not None:
        key.data.foreach_set("co", points)
    if relative is not None:
        key.relative_key = relative
    key.value = value
    key.lock_shape = lock
    return key


add_key("Basis", None)
for name, (d, _) in sorted(shapes.items(), key=lambda kv: kv[0] != HOME):
    add_key(f"{name} (reference)", welded(P + d), lock=True)
home_d, home_b = shapes[HOME]
body = add_key("Body", welded(P + home_d), value=1.0)
if home_b is not None:
    add_key("Bust", welded(P + home_d + home_b), relative=body)
o.active_shape_key_index = list(o.data.shape_keys.key_blocks).index(body)

o["fem_template_id"] = template_id
o["fem_field_to_blend"] = to_blend.tolist()
o["fem_blend_points"] = len(first)

text = bpy.data.texts.new("Export body model.py")
text.write(open(script, encoding="utf-8").read())
text.use_module = True  # runs when the file opens, once Blender is allowed to run its scripts
text.use_fake_user = True

bpy.context.preferences.filepaths.save_version = 0
bpy.ops.wm.save_as_mainfile(filepath=out, compress=True)
print("template", template_id, len(P), "points,", len(first), "welded,", len(tris), "tris -> WROTE", out)
