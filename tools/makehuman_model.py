# A MakeHuman body (CC0) as a body model for fit_model.py: built from the base mesh and macro targets, subdivided once,
# and posed onto the field's skeleton (arms forward, legs apart) by one transform per limb segment, its torso centred
# front to back on the current fem body at each height. Hands and feet are left out (the game's are gloves and shoes).
#
# usage: python tools/makehuman_model.py <fem_field.bin> <MakeHuman folder> <out model.npz> [options]
#   --girth g      width scale across the body (default: the height ratio, ankle to head)
#   --weight w     MakeHuman weight, 0..1 (0.5 average)        --muscle m   muscle, 0..1
#   --cup c        breast size, 0..1                            --firm f     breast firmness, 0..1
#   --bustcup c    also write a fuller bust (cup c) as the model's Bust key
#   --blender exe  Blender for the subdivision (default: BLENDER, else blender on PATH); --no-subdivide skips it
# The MakeHuman folder holds base.obj and the .target files named in body_weights(), all from the makehuman repository
# (makehuman/data/3dobjs/base.obj, makehuman/data/targets/macrodetails/, .../macrodetails/universal-*,
# .../breast/), side by side.
# needs numpy (for example: uv run --with numpy python tools/makehuman_model.py ...)
import io, os, struct, subprocess, sys, tempfile, numpy as np

RACES = ("african", "asian", "caucasian")


def arg(name, default, cast=float):
    return cast(sys.argv[sys.argv.index(name) + 1]) if name in sys.argv else default


# ---- MakeHuman ----
def load_base(folder):
    V, groups, cur = [], {}, None
    for line in open(os.path.join(folder, "base.obj"), encoding="utf-8"):
        if line.startswith("v "):
            V.append([float(x) for x in line.split()[1:4]])
        elif line.startswith("g "):
            cur = line[2:].strip()
            groups.setdefault(cur, [])
        elif line.startswith("f "):
            groups[cur].append([int(x.split("/")[0]) - 1 for x in line.split()[1:]])
    return np.array(V), groups


def apply_targets(folder, V, weights):
    V = V.copy()
    for name, w in weights.items():
        if not w:
            continue
        idx, d = [], []
        for line in open(os.path.join(folder, name + ".target"), encoding="utf-8"):
            if line.startswith("#") or not line.strip():
                continue
            p = line.split()
            idx.append(int(p[0])); d.append([float(x) for x in p[1:4]])
        V[np.array(idx)] += w * np.array(d)
    return V


def body_weights(folder, weight=0.5, muscle=0.5, cup=0.5, firm=0.5):
    """Macro target weights for a young adult woman of mixed race; each value 0..1, 0.5 average."""
    w = {f"{r}-female-young": 1 / 3 for r in RACES}
    if weight != 0.5:
        w["universal-female-young-averagemuscle-%s" % ("maxweight" if weight > 0.5 else "minweight")] = abs(weight - 0.5) * 2
    if muscle != 0.5:
        w["universal-female-young-%s-averageweight" % ("maxmuscle" if muscle > 0.5 else "minmuscle")] = abs(muscle - 0.5) * 2
    if cup != 0.5 or firm != 0.5:
        c = "averagecup" if cup == 0.5 else ("maxcup" if cup > 0.5 else "mincup")
        f = "averagefirmness" if firm == 0.5 else ("maxfirmness" if firm > 0.5 else "minfirmness")
        name = f"female-young-averagemuscle-averageweight-{c}-{f}"
        if os.path.exists(os.path.join(folder, name + ".target")):
            w[name] = (1.0 if cup == 0.5 else abs(cup - 0.5) * 2) * (1.0 if firm == 0.5 else abs(firm - 0.5) * 2)
    return w


def to_template(X):
    # MakeHuman: decimetres, y up, faces +z. Template: metres, z up, faces -y, the character's left at -x.
    return np.stack([-X[:, 0], -X[:, 2], X[:, 1]], 1) * 0.1


SUBDIVIDE = r'''
import bpy, sys, numpy as np
a = sys.argv[sys.argv.index("--") + 1:]
z = np.load(a[0]); faces = [list(f[:n]) for f, n in zip(z["f"].tolist(), z["n"].tolist())]
out = {}
for key in [k for k in z.files if k.startswith("v")]:
    me = bpy.data.meshes.new(key); me.from_pydata(z[key].tolist(), [], faces); me.update()
    o = bpy.data.objects.new(key, me); bpy.context.scene.collection.objects.link(o)
    m = o.modifiers.new("s", "SUBSURF"); m.levels = 1; m.render_levels = 1; m.quality = 3
    ev = o.evaluated_get(bpy.context.evaluated_depsgraph_get()); em = ev.to_mesh(); em.calc_loop_triangles()
    co = np.empty(len(em.vertices) * 3); em.vertices.foreach_get("co", co)
    t = np.empty(len(em.loop_triangles) * 3, np.int32); em.loop_triangles.foreach_get("vertices", t)
    out[key] = co.reshape(-1, 3); out["t"] = t.reshape(-1, 3)
    ev.to_mesh_clear()
np.savez(a[1], **out)
'''


def build(folder, variants, blender=None):
    """Bodies with one topology (template space), their triangles (template winding) and the first one's joints."""
    V0, groups = load_base(folder)
    faces = groups["body"]
    used = np.unique(np.concatenate([np.array(f) for f in faces]))
    remap = -np.ones(len(V0), int); remap[used] = np.arange(len(used))
    bodies, joints = [], {}
    for k, kw in enumerate(variants):
        V = apply_targets(folder, V0, body_weights(folder, **kw))
        bodies.append(to_template(V[used]))
        if k == 0:
            for g, fs in groups.items():
                if g.startswith("joint-"):
                    joints[g[6:]] = to_template(V[np.unique(np.concatenate([np.array(f) for f in fs]))]).mean(0)
    if blender is None:
        T = np.array([[remap[f[0]], remap[f[i]], remap[f[i + 1]]] for f in faces for i in range(1, len(f) - 1)])
        return bodies, T[:, [0, 2, 1]], joints
    d = tempfile.mkdtemp()
    F = np.zeros((len(faces), 4), int); Nn = np.array([len(f) for f in faces])
    for i, f in enumerate(faces):
        F[i, :len(f)] = remap[f]
    np.savez(os.path.join(d, "in.npz"), f=F, n=Nn, **{"v%d" % k: b for k, b in enumerate(bodies)})
    open(os.path.join(d, "subdivide.py"), "w").write(SUBDIVIDE)
    subprocess.run([blender, "-b", "--factory-startup", "-P", os.path.join(d, "subdivide.py"), "--",
                    os.path.join(d, "in.npz"), os.path.join(d, "out.npz")], capture_output=True, check=True)
    z = np.load(os.path.join(d, "out.npz"))
    # to_template mirrors, so the template's winding is the file's reversed
    return [z["v%d" % k] for k in range(len(variants))], z["t"][:, [0, 2, 1]], joints


# ---- field: bones and the body set's surfaces ----
def read_body(path):
    r = io.BytesIO(open(path, "rb").read())
    assert r.read(4) == b"FEMF"
    version, count = struct.unpack("<ii", r.read(8))
    i32 = lambda: struct.unpack("<i", r.read(4))[0]
    string = lambda: r.read(i32()).decode()
    for _ in range(count):
        name = string()
        bones = [(string(), r.read(64)) for _ in range(i32())]
        n = i32()
        vec = lambda: np.frombuffer(r.read(n * 12), "<f4").reshape(-1, 3).astype(np.float64)
        P, D, N = vec(), vec(), vec()
        T = np.frombuffer(r.read(i32() * 12), "<i4").reshape(-1, 3)
        if name == "body":
            bone = {b.replace("Base Human", ""): np.linalg.inv(np.frombuffer(m, "<f4").reshape(4, 4))[:3, 3] for b, m in bones}
            return P, D, T, bone
        pair = lambda: (vec(), vec()) if i32() else None
        pair()
        if version >= 4:
            pair()
        if version >= 3:
            string()
            for _ in range(i32()):
                string(); vec(); vec(); pair()
                if version >= 4:
                    pair()
        if version >= 5 and i32():
            r.read(n * 16)
    raise SystemExit("no body set")


def slice_points(V, T, z, keep):
    tri = T[keep[T].all(1)]
    a, b = V[tri], np.roll(V[tri], -1, axis=1)
    za, zb = a[..., 2] - z, b[..., 2] - z
    cross = (za * zb) < 0
    t = za[cross] / (za[cross] - zb[cross])
    return (a[cross] + (b[cross] - a[cross]) * t[:, None])[:, :2]


# ---- posing ----
def rot_between(a, b):
    a = a / np.linalg.norm(a); b = b / np.linalg.norm(b)
    v = np.cross(a, b); c = a @ b
    if np.linalg.norm(v) < 1e-9:
        return np.eye(3)
    k = np.array([[0, -v[2], v[1]], [v[2], 0, -v[0]], [-v[1], v[0], 0]])
    return np.eye(3) + k + k @ k * (1 / (1 + c))


def seg_dist(P, a, b):
    ab = b - a
    t = np.clip(((P - a) @ ab) / (ab @ ab), 0, 1)
    return np.linalg.norm(P - (a + t[:, None] * ab), axis=1)


def segment_map(ma, mb, ea, eb, girth):
    """MakeHuman segment ma->mb onto the game's ea->eb: turned onto it, stretched along it, girth across it."""
    u = (mb - ma) / np.linalg.norm(mb - ma)
    s = np.linalg.norm(eb - ea) / np.linalg.norm(mb - ma)
    A = rot_between(mb - ma, eb - ea) @ (girth * np.eye(3) + (s - girth) * np.outer(u, u))
    return A, ea - A @ ma


def pose(field, bodies, T, J, girth=None):
    P, D, Tf, E = read_body(field)
    V = bodies[0]
    s_t = (E["Neck"][2] - E["Pelvis"][2]) / (J["neck"][2] - J["pelvis"][2])
    g = girth or (E["Head"][2] - E["LFoot"][2]) / (J["head"][2] - J["l-ankle"][2])
    A_t = np.diag([g, g, s_t])
    maps, segs = [("torso", A_t, E["Pelvis"] - A_t @ J["pelvis"])], [("torso", J["pelvis"], J["neck"], 0.11)]
    for side, S in (("l", "L"), ("r", "R")):
        for ma, mb, ea, eb, rad in ((f"{side}-upper-leg", f"{side}-knee", f"{S}Thigh1", f"{S}Calf", 0.075),
                                    (f"{side}-knee", f"{side}-ankle", f"{S}Calf", f"{S}Foot", 0.045),
                                    (f"{side}-shoulder", f"{side}-elbow", f"{S}Upperarm", f"{S}Forearm1", 0.04),
                                    (f"{side}-elbow", f"{side}-hand", f"{S}Forearm1", f"{S}Palm", 0.03)):
            A, t = segment_map(J[ma], J[mb], E[ea], E[eb], g)
            maps.append((ma, A, t)); segs.append((ma, J[ma], J[mb], rad))
        # foot and hand turn with the shin and forearm, anchored at the ankle and wrist
        for prev, joint, tip, rad in ((f"{side}-knee", f"{side}-ankle", f"{side}-foot-2", 0.03),
                                      (f"{side}-elbow", f"{side}-hand", f"{side}-hand-3" if f"{side}-hand-3" in J else f"{side}-hand", 0.025)):
            A_prev, t_prev = next((A, t) for nm, A, t in maps if nm == prev)
            U, _, Vt = np.linalg.svd(A_prev)
            A = g * (U @ Vt)
            anchor = A_prev @ J[joint] + t_prev
            maps.append((joint, A, anchor - A @ J[joint])); segs.append((joint, J[joint], J[tip] + (J[tip] - J[joint]) * 0.5, rad))
    # weights: distance to each segment less its radius, blended over a few cm; each side's limbs on its own side
    d = np.stack([seg_dist(V, a, b) - r for _, a, b, r in segs], 1)
    for k, (nm, *_rest) in enumerate(segs):
        if nm[:2] == "l-":
            d[V[:, 0] > 0.02, k] = np.inf
        elif nm[:2] == "r-":
            d[V[:, 0] < -0.02, k] = np.inf
    w = np.exp(-((d - d.min(1, keepdims=True)) / 0.025) ** 2)
    w /= w.sum(1, keepdims=True)

    def skin(X):
        o = np.zeros_like(X)
        for k, (_, A, t) in enumerate(maps):
            o += w[:, k:k + 1] * (X @ A.T + t)
        return o
    out = skin(V)
    # torso front to back: each height's slice centred on the current fem body's (spines curve differently)
    fem, Wt = P + D, w[:, 0]
    zs = np.arange(E["Pelvis"][2] - 0.05, E["Neck"][2] + 0.02, 0.01)
    shift = []
    for z in zs:
        a = slice_points(out, T, z, Wt > 0.9)
        b = slice_points(fem, Tf, z, np.ones(len(fem), bool))
        a = a[np.abs(a[:, 0]) < 0.12] if len(a) else a
        b = b[np.abs(b[:, 0]) < 0.12] if len(b) else b
        shift.append(0.5 * (b[:, 1].min() + b[:, 1].max() - a[:, 1].min() - a[:, 1].max()) if len(a) > 3 and len(b) > 3 else np.nan)
    shift = np.array(shift)
    ok = np.isfinite(shift)
    shift = np.interp(zs, zs[ok], shift[ok])
    shift = np.array([np.median(shift[max(0, i - 4):i + 5]) for i in range(len(shift))])  # one odd slice must not ripple
    shift = np.convolve(np.pad(shift, 4, mode="edge"), np.ones(9) / 9, mode="valid")
    dy = np.interp(out[:, 2], zs, shift, left=shift[2], right=shift[-3]) * Wt
    posed = [out] + [skin(X) for X in bodies[1:]]
    for X in posed:
        X[:, 1] += dy
    ends = [k for k, (nm, _, _) in enumerate(maps) if nm in ("l-hand", "r-hand", "l-ankle", "r-ankle")]
    return posed, w[:, ends].sum(1) > 0.5, g, s_t


if __name__ == "__main__":
    field, folder, out_path = sys.argv[1:4]
    kw = dict(weight=arg("--weight", 0.5), muscle=arg("--muscle", 0.5), cup=arg("--cup", 0.5), firm=arg("--firm", 0.5))
    variants = [kw]
    if "--bustcup" in sys.argv:
        variants.append(dict(kw, cup=arg("--bustcup", 1.0)))
    blender = None if "--no-subdivide" in sys.argv else arg("--blender", os.environ.get("BLENDER", "blender"), str)
    bodies, T, J = build(folder, variants, blender)
    posed, cut, g, s_t = pose(field, bodies, T, J, arg("--girth", None))
    tk = ~cut[T].any(1)
    keep = np.zeros(len(cut), bool); keep[T[tk].ravel()] = True
    remap = np.full(len(cut), -1); remap[keep] = np.arange(keep.sum())
    FLIP = np.array([-1.0, 1, 1])  # template -> Blender world, as export_model.py writes it
    res = {"v": posed[0][keep] * FLIP, "t": remap[T[tk]]}  # fit_model mirrors x back and turns the winding with it
    if len(posed) > 1:
        res["bust"] = posed[1][keep] * FLIP
    np.savez(out_path, **res)
    print("posed: %d verts, %d tris, girth %.3f, torso height x%.3f" % (keep.sum(), tk.sum(), g, s_t))
