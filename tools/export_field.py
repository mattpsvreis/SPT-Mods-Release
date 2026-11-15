# Export fem displacement templates (basis positions, deltas, normals, triangles) from the reference .blend.
# Positions are Blender world space; the axis mapping to Unity mesh space is applied by the packer.
import bpy, json, sys

out = sys.argv[sys.argv.index("--") + 1]
spec = {"body": "EFT_Fem_Shapekey_FullBody", "hands": "Hands_BEAR.001",
        "check_pants": "Pants_wild_bomber_LOD0", "check_acu": "Top_usec_ACU_base_lod0"}
res = {}
for key, name in spec.items():
    o = bpy.data.objects[name]
    me = o.data
    mw = o.matrix_world
    m3 = mw.to_3x3()
    me.calc_loop_triangles()
    e = {"name": name, "tris": [list(t.vertices) for t in me.loop_triangles]}
    if me.shape_keys:
        kbs = me.shape_keys.key_blocks
        b, k = kbs[0], kbs[-1]
        e["basis"] = [list(mw @ v.co) for v in b.data]
        e["key"] = [list(mw @ v.co) for v in k.data]
        nb = b.normals_vertex_get()
        nk = k.normals_vertex_get()
        e["nbasis"] = [list((m3 @ __import__("mathutils").Vector(nb[i*3:i*3+3])).normalized()) for i in range(len(b.data))]
        e["nkey"] = [list((m3 @ __import__("mathutils").Vector(nk[i*3:i*3+3])).normalized()) for i in range(len(b.data))]
    else:
        e["basis"] = [list(mw @ v.co) for v in me.vertices]
    if key == "check_acu" and me.shape_keys:
        e["key"] = [list(mw @ v.co) for v in me.shape_keys.key_blocks[-1].data]
    res[key] = e
    print(key, name, len(e["basis"]), "tris", len(e["tris"]))
json.dump(res, open(out, "w"))
print("WROTE", out)
