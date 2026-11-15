# Export a fem body model for fit_model.py: world-space positions and triangles of the evaluated mesh (modifiers such
# as Subdivision Surface applied), and of its "Bust" shape key if it has one (a fuller bust, for the Bust slider above 50).
# blender -b --factory-startup <model.blend> --python tools/export_model.py -- <object> <out.npz>
import bpy, sys, numpy as np

args = sys.argv[sys.argv.index("--") + 1:]
name, out = args[0], args[1]
o = bpy.data.objects[name]
deps = bpy.context.evaluated_depsgraph_get()


def grab():
    ev = o.evaluated_get(deps)
    me = ev.to_mesh()
    me.calc_loop_triangles()
    mw = np.array(ev.matrix_world)
    co = np.empty(len(me.vertices) * 3, np.float64)
    me.vertices.foreach_get("co", co)
    co = co.reshape(-1, 3) @ mw[:3, :3].T + mw[:3, 3]
    tris = np.empty(len(me.loop_triangles) * 3, np.int32)
    me.loop_triangles.foreach_get("vertices", tris)
    ev.to_mesh_clear()
    return co, tris.reshape(-1, 3)


keys = o.data.shape_keys.key_blocks if o.data.shape_keys else None
bust = keys.get("Bust") if keys else None
if bust is not None:
    for k in keys:
        k.value = 0.0
    o.show_only_shape_key = False
v, t = grab()
res = {"v": v, "t": t}
if bust is not None:
    bust.value = 1.0
    deps.update()
    vb, tb = grab()
    assert len(vb) == len(v) and (tb == t).all(), "the Bust key changed the mesh's topology"
    res["bust"] = vb
np.savez(out, **res)
print("model", name, len(v), "verts", len(t), "tris", "with Bust key" if bust is not None else "no Bust key", "-> WROTE", out)
