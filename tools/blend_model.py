# Pull the body template's fem shape toward a body model's proportions, keeping the template's own vertices.
#
# The model field comes from fit_model.py (its fem surface is the model's). Each template fem point is cast along its
# normal onto that surface (with a few millimetres of room for the game's clothing), and the offsets are kept to the
# broad shape: smoothed along the mesh and in space (layers that touch, like a shirt hem over a waistband, move
# together), capped, held off the neck and shoulder tops (heads and collars join there), the hands and the boots, and
# eased wherever a triangle would turn over. The bust sculpt stays the template's; part of it can move into the shape
# itself. The template's own fem shape is kept as a second body model unless --single.
#
# usage: python tools/blend_model.py <fem_field.bin> <model field from fit_model.py> <fem_field.bin out> [options]
#   --cap mm (25)  --smooth n (20)  --sigma mm (25)  --room mm (6)  --bustbase a (0)
#   --first name (Natural)  --second name (Classic)  --single
# needs numpy and scipy (for example: uv run --with numpy --with scipy python tools/blend_model.py ...)
import os, sys, numpy as np
from scipy.spatial import cKDTree
from scipy import sparse

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from fit_model import read_field, write_field, vertex_normals, closest_bary


def arg(name, default, cast=float):
    return cast(sys.argv[sys.argv.index(name) + 1]) if name in sys.argv else default


def smooth(e0, e1, x):
    t = np.clip((x - e0) / (e1 - e0), 0, 1)
    return t * t * (3 - 2 * t)


def main():
    src, model_path, out = sys.argv[1:4]
    cap, iters, sigma = arg("--cap", 25.0) / 1000, arg("--smooth", 20, int), arg("--sigma", 25.0) / 1000
    room, bust_base = arg("--room", 6.0) / 1000, arg("--bustbase", 0.0)

    sets = read_field(src)
    body = next(s for s in sets if s["name"] == "body")
    model = next(s for s in read_field(model_path) if s["name"] == "body")
    P, T = body["P"], body["T"]
    F = P + body["D"]
    NF = vertex_normals(F, T)
    MT = model["T"]
    M = model["P"] + model["D"]
    M = M + vertex_normals(M, MT) * room
    bone = {name.replace("Base Human", ""): np.linalg.inv(np.frombuffer(m, "<f4").reshape(4, 4))[:3, 3]
            for name, m in body["bones"]}
    n = len(P)

    # ---- cast along the fem normals onto the model (nearest hit either way) ----
    A_, B_, C_ = M[MT[:, 0]], M[MT[:, 1]], M[MT[:, 2]]
    tree = cKDTree((A_ + B_ + C_) / 3)
    reach = 0.12
    hit_tri = np.full(n, -1)
    hit_bary = np.zeros((n, 3))
    for i, c in enumerate(tree.query_ball_point(F, reach)):
        c = np.array(c, int)
        if not len(c):
            continue
        d = NF[i]
        e1, e2 = B_[c] - A_[c], C_[c] - A_[c]
        pv = np.cross(d, e2)
        det = (e1 * pv).sum(1)
        ok = np.abs(det) > 1e-12
        inv = np.where(ok, 1 / np.where(ok, det, 1), 0)
        tv = F[i] - A_[c]
        u = (tv * pv).sum(1) * inv
        qv = np.cross(tv, e1)
        v = (qv @ d) * inv
        t = (qv * e2).sum(1) * inv
        good = ok & (u >= -1e-6) & (v >= -1e-6) & (u + v <= 1 + 1e-6) & (np.abs(t) < reach)
        if good.any():
            k = np.where(good)[0][np.argmin(np.abs(t[good]))]
            hit_tri[i], hit_bary[i] = c[k], (1 - u[k] - v[k], u[k], v[k])
    miss = hit_tri < 0  # outside the model (hands, feet): held below
    if miss.any():
        _, near = tree.query(F[miss], 8)
        q, c = np.repeat(np.where(miss)[0], 8), near.ravel()
        bary = closest_bary(F[q], A_[c], B_[c], C_[c])
        pt = (bary[:, :, None] * np.stack([A_[c], B_[c], C_[c]], 1)).sum(1)
        k = np.linalg.norm(F[q] - pt, axis=1).reshape(-1, 8).argmin(1)
        rows = np.arange(miss.sum())
        hit_tri[miss], hit_bary[miss] = near[rows, k], bary.reshape(-1, 8, 3)[rows, k]
    off = (hit_bary[:, :, None] * M[MT[hit_tri]]).sum(1) - F

    # ---- neighbours along the mesh and in space ----
    E = np.r_[T[:, [0, 1]], T[:, [1, 2]], T[:, [2, 0]]]
    adj = sparse.coo_matrix((np.ones(len(E) * 2), (np.r_[E[:, 0], E[:, 1]], np.r_[E[:, 1], E[:, 0]])), shape=(n, n)).tocsr()
    adj.data[:] = 1.0
    deg = np.maximum(np.asarray(adj.sum(1)).ravel(), 1)

    def taubin(X, k, lam=0.5, mu=-0.53):
        for _ in range(k):
            for f in (lam, mu):
                X = X + f * ((adj @ X) / deg[:, None] - X)
        return X

    ptree = cKDTree(P)
    pairs = ptree.query_pairs(2.5 * sigma, output_type="ndarray")
    w = np.exp(-(np.linalg.norm(P[pairs[:, 0]] - P[pairs[:, 1]], axis=1) / sigma) ** 2)
    G = sparse.coo_matrix((np.r_[w, w], (np.r_[pairs[:, 0], pairs[:, 1]], np.r_[pairs[:, 1], pairs[:, 0]])), shape=(n, n)).tocsr()
    G = G + sparse.identity(n, format="csr")
    gs = np.asarray(G.sum(1)).ravel()

    def spatial(X, k=2):
        for _ in range(k):
            X = (G @ X) / gs[:, None]
        return X

    same = ptree.query_pairs(0.002, output_type="ndarray")  # split seams: points at one place
    S = sparse.coo_matrix((np.ones(2 * len(same)), (np.r_[same[:, 0], same[:, 1]], np.r_[same[:, 1], same[:, 0]])),
                          shape=(n, n)).tocsr() + sparse.identity(n, format="csr")
    weld = lambda X: (S @ X) / np.asarray(S.sum(1)).ravel()[:, None]

    # ---- holds ----
    z = P[:, 2]
    collar = 0.5 * (bone["LCollarbone"][2] + bone["RCollarbone"][2])
    hold = (1 - smooth(collar - 0.10, collar - 0.01, z)) * smooth(bone["LFoot"][2] + 0.12, bone["LFoot"][2] + 0.30, z)
    for side in "LR":
        a, b = bone[side + "Forearm2"], bone[side + "Palm"]
        ab = b - a
        t = ((P - a) @ ab) / (ab @ ab)
        near = np.linalg.norm(P - (a + np.clip(t, 0, 1)[:, None] * ab), axis=1) < 0.25
        hold = np.where(near, np.minimum(hold, 1 - smooth(-0.3, 0.6, t)), hold)
    hold = np.where(miss, 0.0, hold)
    hold = np.clip(spatial(taubin(hold[:, None], 6))[:, 0], 0, 1)

    # ---- broad shape only, capped, no turned triangles ----
    off = weld(spatial(taubin(off * hold[:, None], iters)))
    m = np.linalg.norm(off, axis=1, keepdims=True)
    off = off * np.where(m > 1e-9, cap * np.tanh(m / cap) / np.maximum(m, 1e-9), 1)
    face = lambda X: np.cross(X[T[:, 1]] - X[T[:, 0]], X[T[:, 2]] - X[T[:, 0]])
    ref = face(F)
    for _ in range(30):
        bad = (face(F + off) * ref).sum(1) <= 0
        if not bad.any():
            break
        mark = np.zeros(n, bool); mark[T[bad].ravel()] = True
        off[mark | (adj @ mark.astype(float) > 0)] *= 0.6
    off = weld(off)

    D = body["D"] + off
    BD = body["BD"]
    if bust_base and BD is not None:
        D = D + bust_base * BD
    NP = vertex_normals(P, T)
    N = vertex_normals(P + D, T) - NP
    BN = vertex_normals(P + D + BD, T) - vertex_normals(P + D, T) if BD is not None else None
    second = (arg("--second", "Classic", str), body["D"], body["N"], body["BD"], body["BN"], body.get("BM"), body.get("BMN"))
    body.update(D=D, N=N, BN=BN)
    if "--single" not in sys.argv:
        body["first"] = arg("--first", "Natural", str)
        body["shapes"] = [second] + list(body.get("shapes") or [])
    write_field(out, sets)
    d = np.linalg.norm(off, axis=1) * 1000
    turned = int(((face(P + D) * face(P)).sum(1) <= 0).sum())
    print("offset to the model: mean %.1f mm, p95 %.1f, max %.1f (cap %.0f); %d points outside the model, held; "
          "fem shape max move %.1f mm; %d triangles turned" % (d.mean(), np.percentile(d, 95), d.max(), cap * 1000,
                                                              miss.sum(), np.linalg.norm(D, axis=1).max() * 1000, turned))
    print("WROTE", out)


if __name__ == "__main__":
    main()
