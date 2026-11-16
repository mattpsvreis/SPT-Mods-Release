# Export the bust sculpt (a shape key on the body template with the fem shape already applied) from its .blend.
# Positions and normals are Blender world space; the packer maps them to Unity mesh space.
import bpy, json, sys
from mathutils import Vector

out = sys.argv[sys.argv.index("--") + 1]
o = bpy.data.objects["EFT_Fem_Shapekey_FullBody_AppliedFem_Breast Sculpt"]
mw = o.matrix_world
m3 = mw.to_3x3()
kbs = o.data.shape_keys.key_blocks
basis, sculpt = kbs[0], kbs["Breast sculpt"]
n = len(basis.data)

def normals(kb):
    flat = kb.normals_vertex_get()
    return [list((m3 @ Vector(flat[i * 3:i * 3 + 3])).normalized()) for i in range(n)]

res = {
    "name": o.name,
    "basis": [list(mw @ v.co) for v in basis.data],
    "sculpt": [list(mw @ v.co) for v in sculpt.data],
    "nbasis": normals(basis),
    "nsculpt": normals(sculpt),
}
json.dump(res, open(out, "w"))
print("bust", o.name, n, "verts, WROTE", out)
