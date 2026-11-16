# Make a detailed body template from a fem body model, using the current body template as the map between the two.
#
# The model (from export_model.py) is the fem shape: its own surface is where the reshaped body ends up. Each model
# point is found on the current template's fem-shaped surface along that surface's smooth normals, and the same spot on
# the template's unreshaped surface (the game's body) becomes the new template point. So the new template lies on the
# game's body like the old one, but its fem shape is the model's, with the model's detail.
#
# usage: python tools/fit_model.py <fem_field.bin in> <model.npz> <fem_field.bin out> [max distance in m, default 0.05]
# needs numpy and scipy (for example: uv run --with numpy --with scipy python tools/fit_model.py ...)
import io, struct, sys, numpy as np
from scipy.spatial import cKDTree
from scipy import sparse

FLIP = np.array([-1.0, 1.0, 1.0])  # Blender world -> Unity mesh space


# ---- field file ----
def read_field(path):
    r = io.BytesIO(open(path, "rb").read())
    assert r.read(4) == b"FEMF"
    version, count = struct.unpack("<ii", r.read(8))
    assert version in (2, 3, 4, 5), version
    sets = []
    for _ in range(count):
        def string():
            n = struct.unpack("<i", r.read(4))[0]
            return r.read(n).decode()
        name = string()
        bones = []
        for _ in range(struct.unpack("<i", r.read(4))[0]):
            bones.append((string(), r.read(64)))
        n = struct.unpack("<i", r.read(4))[0]
        vec = lambda: np.frombuffer(r.read(n * 12), "<f4").reshape(-1, 3).astype(np.float64)
        P, D, N = vec(), vec(), vec()
        T = np.frombuffer(r.read(struct.unpack("<i", r.read(4))[0] * 12), "<i4").reshape(-1, 3)
        bust = struct.unpack("<i", r.read(4))[0]
        pair = lambda: (vec(), vec()) if struct.unpack("<i", r.read(4))[0] else (None, None)
        BD, BN = (vec(), vec()) if bust else (None, None)
        # The halfway bust sculpt (Bust slider 75), from version 4; None for a bust that grows in a straight line.
        BM, BMN = pair() if version >= 4 else (None, None)
        # Other body models: (name, D, N, BD, BN, BM, BMN), BD/BN None to keep the first's bust sculpt (and its halfway
        # one); the loaded one is called first.
        shapes = []
        first = None
        if version >= 3:
            first = string()
            for _ in range(struct.unpack("<i", r.read(4))[0]):
                sname, sD, sN = string(), vec(), vec()
                sBD, sBN = pair()
                sBM, sBMN = pair() if version >= 4 else (None, None)
                shapes.append((sname, sD, sN, sBD, sBN, sBM, sBMN))
        # Hand-made helper bone weights (4 per vertex: breasts, buttocks), from version 5; None when none were made.
        H = None
        if version >= 5:
            h = struct.unpack("<i", r.read(4))[0]
            H = np.frombuffer(r.read(h * 16), "<f4").reshape(-1, 4).astype(np.float64) if h else None
        sets.append(dict(name=name, bones=bones, P=P, D=D, N=N, T=T, BD=BD, BN=BN, BM=BM, BMN=BMN, first=first, shapes=shapes,
                         H=H))
    return sets


def write_field(path, sets):
    with open(path, "wb") as f:
        v5 = any(s.get("H") is not None for s in sets)
        v4 = v5 or any(s.get("BM") is not None or any(x[5] is not None for x in s.get("shapes") or []) for s in sets)
        v3 = v4 or any(s.get("shapes") for s in sets)
        f.write(b"FEMF"); f.write(struct.pack("<ii", 5 if v5 else 4 if v4 else 3 if v3 else 2, len(sets)))
        def pair(A, B):
            if A is None:
                f.write(struct.pack("<i", 0))
            else:
                f.write(struct.pack("<i", len(A))); f.write(A.astype("<f4").tobytes()); f.write(B.astype("<f4").tobytes())
        for s in sets:
            nb = s["name"].encode(); f.write(struct.pack("<i", len(nb))); f.write(nb)
            f.write(struct.pack("<i", len(s["bones"])))
            for bone, matrix in s["bones"]:
                b = bone.encode(); f.write(struct.pack("<i", len(b))); f.write(b); f.write(matrix)
            f.write(struct.pack("<i", len(s["P"])))
            for key in ("P", "D", "N"):
                f.write(s[key].astype("<f4").tobytes())
            f.write(struct.pack("<i", len(s["T"]))); f.write(s["T"].astype("<i4").tobytes())
            pair(s["BD"], s["BN"])
            if v4:
                pair(s.get("BM"), s.get("BMN"))
            if v3:
                b = (s.get("first") or "").encode(); f.write(struct.pack("<i", len(b))); f.write(b)
                f.write(struct.pack("<i", len(s.get("shapes") or [])))
                for name, D, N, BD, BN, BM, BMN in s.get("shapes") or []:
                    b = name.encode(); f.write(struct.pack("<i", len(b))); f.write(b)
                    f.write(D.astype("<f4").tobytes()); f.write(N.astype("<f4").tobytes())
                    pair(BD, BN)
                    if v4:
                        pair(BM, BMN)
            if v5:
                H = s.get("H")
                f.write(struct.pack("<i", 0 if H is None else len(H)))
                if H is not None:
                    f.write(H.astype("<f4").tobytes())


# ---- geometry ----
def vertex_normals(V, T):
    f = np.cross(V[T[:, 1]] - V[T[:, 0]], V[T[:, 2]] - V[T[:, 0]])
    N = np.zeros_like(V)
    for k in range(3):
        np.add.at(N, T[:, k], f)
    return N / np.maximum(np.linalg.norm(N, axis=1, keepdims=True), 1e-12)


def closest_bary(p, a, b, c):
    """Closest point on each triangle (Ericson), as barycentric weights; all arrays (M, 3)."""
    ab, ac, ap = b - a, c - a, p - a
    d1, d2 = (ab * ap).sum(1), (ac * ap).sum(1)
    bp = p - b; d3, d4 = (ab * bp).sum(1), (ac * bp).sum(1)
    cp = p - c; d5, d6 = (ab * cp).sum(1), (ac * cp).sum(1)
    vc = d1 * d4 - d3 * d2; vb = d5 * d2 - d1 * d6; va = d3 * d6 - d5 * d4
    den = 1.0 / np.where(np.abs(va + vb + vc) < 1e-30, 1e-30, va + vb + vc)
    v, w = vb * den, vc * den
    out = np.stack([1 - v - w, v, w], 1)
    def put(mask, val):
        out[mask] = val[mask] if val.ndim == 2 else val
    with np.errstate(divide="ignore", invalid="ignore"):
        t = (d4 - d3) / ((d4 - d3) + (d5 - d6)); put((va <= 0) & (d4 - d3 >= 0) & (d5 - d6 >= 0), np.stack([0 * t, 1 - t, t], 1))
        t = d2 / (d2 - d6); put((vb <= 0) & (d2 >= 0) & (d6 <= 0), np.stack([1 - t, 0 * t, t], 1))
        t = d1 / (d1 - d3); put((vc <= 0) & (d1 >= 0) & (d3 <= 0), np.stack([1 - t, t, 0 * t], 1))
    put((d6 >= 0) & (d5 <= d6), np.array([0.0, 0, 1]))
    put((d3 >= 0) & (d4 <= d3), np.array([0.0, 1, 0]))
    put((d1 <= 0) & (d2 <= 0), np.array([1.0, 0, 0]))
    return out


def along_normals(m, a, b, c, na, nb, nc, iterations=8):
    """Solve m = surface(u, v) + s * normal(u, v) on each triangle (linear position and normal across it) by Newton's
    method; returns barycentric weights and s."""
    e1, e2, n1, n2 = b - a, c - a, nb - na, nc - na
    u = np.full(len(m), 1 / 3); v = np.full(len(m), 1 / 3); s = np.zeros(len(m))
    for _ in range(iterations):
        n = na + u[:, None] * n1 + v[:, None] * n2
        r = a + u[:, None] * e1 + v[:, None] * e2 + s[:, None] * n - m
        J = np.stack([e1 + s[:, None] * n1, e2 + s[:, None] * n2, n], 2)  # columns: d/du, d/dv, d/ds
        with np.errstate(all="ignore"):
            step = np.linalg.solve(J + np.eye(3) * 1e-12, -r[:, :, None])[:, :, 0]
        step = np.nan_to_num(step)
        u += step[:, 0]; v += step[:, 1]; s += step[:, 2]
    return np.stack([1 - u - v, u, v], 1), s


def taubin(X, T, iterations, lam=0.5, mu=-0.53):
    n = len(X)
    E = np.r_[T[:, [0, 1]], T[:, [1, 2]], T[:, [2, 0]]]
    A = sparse.coo_matrix((np.ones(len(E) * 2), (np.r_[E[:, 0], E[:, 1]], np.r_[E[:, 1], E[:, 0]])), shape=(n, n)).tocsr()
    A.data[:] = 1.0
    deg = np.asarray(A.sum(1)).ravel()
    deg[deg == 0] = 1
    for _ in range(iterations):
        for f in (lam, mu):
            X = X + f * (A @ X / deg[:, None] - X)
    return X


# Bust stages for grow_bust: growth at that stage (0.5 = half again as big along each axis), downward settling as a
# share of the forward growth, growth upward and downward relative to forward, and how far below the base's middle the
# centre sits (as a share of the base's height).
BUST_MID = dict(grow=0.27, sag=0.15, up=0.65, down=0.7, low=0.3, tear=0.5)
BUST_FULL = dict(grow=0.5, sag=0.7, up=0.35, down=0.5, low=0.5, tear=0.7)


def grow_bust(M, MT, stage):
    """A fuller bust on the fem body M: each breast grows as a volume, scaled around a centre inside the chest behind its
    tip, with a smooth weight that reaches past its base (so the base widens instead of the tip pushing out), less
    growth upward than downward and sideways than forward, some settling, a teardrop profile (the upper slope runs
    nearly straight down to the tip instead of bulging like a ball) and a rounded valley between them. Returns the
    move and the change of the smoothed normals."""
    # Grow on the welded surface: a model split along a seam or a hairline slit down the sternum would otherwise grow
    # each side on its own, and the halves would meet at an angle. Open edges facing each other across the midline are
    # closed too.
    _, first, inv = np.unique(np.round(M * 1e4).astype(np.int64), axis=0, return_index=True, return_inverse=True)
    inv = inv.ravel()
    Es = np.sort(inv[np.r_[MT[:, [0, 1]], MT[:, [1, 2]], MT[:, [2, 0]]]], 1)
    u, cnt = np.unique(Es, axis=0, return_counts=True)
    open_v = np.unique(u[cnt == 1].ravel())
    Mw = M[first]
    open_v = open_v[(np.abs(Mw[open_v, 0]) < 0.01) & (Mw[open_v, 2] > 1.15) & (Mw[open_v, 2] < 1.5)]
    root = np.arange(len(first))
    for i, j in cKDTree(Mw[open_v]).query_pairs(0.006):
        a, b = open_v[i], open_v[j]
        if Mw[a, 0] * Mw[b, 0] < 0 or min(abs(Mw[a, 0]), abs(Mw[b, 0])) < 1e-4:
            ra, rb = root[a], root[b]
            while root[ra] != ra: ra = root[ra]
            while root[rb] != rb: rb = root[rb]
            root[max(ra, rb)] = min(ra, rb)
    for k in range(len(root)):
        while root[root[k]] != root[k]: root[k] = root[root[k]]
    _, merged = np.unique(root, return_inverse=True)
    if merged.max() + 1 < len(first):
        centre = np.zeros((merged.max() + 1, 3)); np.add.at(centre, merged, Mw)
        centre /= np.bincount(merged)[:, None]
        first, inv = None, merged[inv]
        Mw = centre
    if first is None or len(first) < len(M):
        WT = inv[MT]
        WT = WT[(WT[:, 0] != WT[:, 1]) & (WT[:, 1] != WT[:, 2]) & (WT[:, 2] != WT[:, 0])]
        BD, BN = grow_bust(Mw, WT, stage)
        return BD[inv], BN[inv]
    E2 = np.unique(np.sort(np.r_[MT[:, [0, 1]], MT[:, [1, 2]], MT[:, [2, 0]]], 1), axis=0)
    A2 = sparse.coo_matrix((np.ones(len(E2)), (E2[:, 0], E2[:, 1])), shape=(len(M), len(M))).tocsr(); A2 = A2 + A2.T
    deg2 = np.maximum(np.asarray(A2.sum(1)).ravel(), 1)
    h2 = np.mean(np.sum((M[E2[:, 0]] - M[E2[:, 1]]) ** 2, 1))
    def diffuse(X, sigma):
        for _ in range(int(np.ceil(sigma ** 2 / (0.5 * h2)))):
            X = 0.5 * X + 0.5 * (A2 @ X) / deg2[:, None]
        return X
    smoothstep = lambda t: np.clip(t, 0, 1) ** 2 * (3 - 2 * np.clip(t, 0, 1))
    GROW, SAG, UP, DOWN, LOW = stage["grow"], stage["sag"], stage["up"], stage["down"], stage["low"]
    TEAR = stage.get("tear", 0.0)
    DEPTH, REACH, LAT = 0.075, 1.7, 0.85
    OVERLAP, CLEAVE_WIDTH, CLEAVE_KEEP = 0.02, 0.03, 0.4
    fem_n = vertex_normals(M, MT)
    height = ((M - diffuse(M, 0.05)) * fem_n).sum(1)
    BD = np.zeros_like(M)
    for side in (1, -1):
        chest = (M[:, 0] * side > 0.02) & (M[:, 0] * side < 0.20) & (M[:, 2] > 1.22) & (M[:, 2] < 1.46) & (M[:, 1] < 0)
        tip = M[np.where(chest)[0][M[chest, 1].argmin()]]
        # The breast's footprint: where it stands out of the chest around the tip.
        br = chest & (height > 0.002) & (np.linalg.norm((M - tip)[:, [0, 2]], axis=1) < 0.11)
        cx, cz = np.average(M[br][:, [0, 2]], axis=0, weights=height[br])
        rx = max(0.5 * np.ptp(M[br, 0]), 0.05); rz = max(0.5 * np.ptp(M[br, 2]), 0.05)
        c = np.array([tip[0], tip[1] + DEPTH, cz - LOW * rz])
        r = np.sqrt(((M[:, 0] - cx) / rx) ** 2 + ((M[:, 2] - cz) / rz) ** 2)
        w = smoothstep((REACH - r) / REACH)
        w *= smoothstep((c[1] - M[:, 1]) / 0.03) * smoothstep((0.2 - fem_n[:, 1]) / 0.4)  # in front of the centre, facing forward
        w *= smoothstep((M[:, 0] * side + OVERLAP) / (2 * OVERLAP + 0.01))  # both breasts carry the midline a little
        w = diffuse(w[:, None], 0.01)[:, 0]
        v = M - c
        v[:, 2] *= np.where(v[:, 2] > 0, UP, DOWN)
        v[:, 0] *= LAT
        d = GROW * w[:, None] * v
        d[:, 2] -= SAG * GROW * DEPTH * w * np.clip((c[1] - M[:, 1]) / DEPTH, 0, 1.5)
        d[:, 0] *= smoothstep(np.abs(M[:, 0]) / 0.03)  # no sideways move at the midline, where mirrored points meet
        if TEAR > 0:
            # Teardrop: in each vertical strip, the grown surface above the tip is drawn back toward the straight line
            # from the tip to the top of the growth. Only the growth itself is taken back, never the model's own shape.
            X = M + BD + d
            col = np.round(M[:, 0] / 0.008).astype(int)
            sel = (w > 0.02) & (fem_n[:, 1] < -0.3)
            pull = np.zeros(len(M))
            for cc in np.unique(col[sel]):
                m = np.where(sel & (col == cc))[0]
                if len(m) < 4:
                    continue
                k = m[X[m, 1].argmin()]
                above = m[X[m, 2] > X[k, 2] + 1e-4]
                if len(above) < 2:
                    continue
                a = above[X[above, 2].argmax()]
                s = (X[above, 2] - X[k, 2]) / (X[a, 2] - X[k, 2])
                line = X[k, 1] + s * (X[a, 1] - X[k, 1])
                pull[above] = TEAR * np.maximum(line - X[above, 1], 0)
            pull = np.minimum(diffuse(pull[:, None], 0.02)[:, 0], np.maximum(-d[:, 1], 0))
            pull *= smoothstep((np.abs(M[:, 0]) - CLEAVE_WIDTH) / CLEAVE_WIDTH)  # the cleavage gets its own curve afterwards
            d[:, 1] += pull
        BD += d
    # The cleavage is a rounded valley between the breasts, not a crease where the two halves meet at an angle. At each
    # height the front surface between the breasts becomes a smooth curve: flat across the midline, keeping part of the
    # valley's depth there, and meeting each breast's inner slope without a kink. It only ever comes forward.
    X = M + BD
    front = fem_n[:, 1] < -0.5
    rows = np.arange(1.15, 1.50, 0.005)
    def row_front(x0, half):
        """The front surface's forward position along the rows, around |x| = x0 on both sides."""
        sel = front & (np.abs(np.abs(M[:, 0]) - x0) < half)
        ys = np.full(len(rows), np.nan)
        for i, z in enumerate(rows):
            m = sel & (np.abs(X[:, 2] - z) < 0.006)
            if m.any():
                ys[i] = X[m, 1].min()
        ok = np.isfinite(ys)
        return np.interp(X[:, 2], rows[ok], ys[ok]) if ok.sum() > 1 else np.full(len(M), np.nan)
    y_out = row_front(CLEAVE_WIDTH, 0.004)
    slope = (row_front(CLEAVE_WIDTH + 0.006, 0.003) - row_front(CLEAVE_WIDTH - 0.006, 0.003)) / 0.012
    y_mid = row_front(0.0, 0.004)
    t = np.clip(np.abs(M[:, 0]) / CLEAVE_WIDTH, 0, 1)
    y0 = y_out + CLEAVE_KEEP * np.maximum(y_mid - y_out, 0)
    curve = (2 * t ** 3 - 3 * t ** 2 + 1) * y0 + (3 * t ** 2 - 2 * t ** 3) * y_out + (t ** 3 - t ** 2) * CLEAVE_WIDTH * slope
    mid = (t < 1) & front & np.isfinite(curve)
    mid = mid * smoothstep(np.linalg.norm(diffuse(BD, 0.02), axis=1) / 0.004)  # only where the bust grows
    target = np.where(mid > 0, np.minimum(X[:, 1], np.nan_to_num(curve, nan=0.0)), X[:, 1])
    BD[:, 1] += mid * (target - X[:, 1])
    def smooth_n(X):
        m = diffuse(vertex_normals(X, MT), 0.03)
        return m / np.maximum(np.linalg.norm(m, axis=1, keepdims=True), 1e-12)
    return BD, smooth_n(M + BD) - smooth_n(M)


# ---- fit ----
def main():
    src, model_path, out = sys.argv[1], sys.argv[2], sys.argv[3]
    max_dist = float(sys.argv[4]) if len(sys.argv) > 4 else 0.05
    sets = read_field(src)
    body = next(s for s in sets if s["name"] == "body")
    P, D, T = body["P"], body["D"], body["T"]
    F = P + D  # the current template's fem-shaped surface
    NP, NF = vertex_normals(P, T), vertex_normals(F, T)

    model = np.load(model_path)
    M = model["v"] * FLIP
    MT = model["t"][:, [0, 2, 1]]  # mirroring X flips the winding
    MB = model["bust"] * FLIP if "bust" in model.files else None

    # Candidate triangles of the current template around each model point: those of its nearest vertices.
    vert_tris = [[] for _ in range(len(F))]
    for ti, t in enumerate(T):
        for v in t:
            vert_tris[v].append(ti)
    width = max(len(x) for x in vert_tris)
    VT = np.array([x + [x[0]] * (width - len(x)) for x in vert_tris])
    K = 6
    _, near = cKDTree(F).query(M, K)

    MN = vertex_normals(M, MT)  # the model's own surface directions
    # Keep each point's best few candidates, then pick among them so neighbours agree (below).
    C = 8
    cand_tri = np.zeros((len(M), C), int); cand_bary = np.zeros((len(M), C, 3)); cand_off = np.zeros((len(M), C)); cand_score = np.zeros((len(M), C))
    chunk = 4000
    for start in range(0, len(M), chunk):
        m = M[start:start + chunk]
        cand = VT[near[start:start + chunk]].reshape(len(m), -1)  # (q, K * width)
        q = np.repeat(np.arange(len(m)), cand.shape[1]); c = cand.ravel()
        a, b, cc = T[c, 0], T[c, 1], T[c, 2]
        bary, s = along_normals(m[q], F[a], F[b], F[cc], NF[a], NF[b], NF[cc])
        inside = (bary >= -1e-4).all(1) & np.isfinite(s)
        # Points no triangle takes along the normals (rare: past a sharp corner) fall back to the nearest point.
        nb_ = closest_bary(m[q], F[a], F[b], F[cc])
        near_pt = (nb_[:, :, None] * np.stack([F[a], F[b], F[cc]], 1)).sum(1)
        nd = np.linalg.norm(m[q] - near_pt, axis=1)
        # A normal that reaches a surface much farther than the nearest one went across a gap (arm to hip): not that one.
        nearest = nd.reshape(len(m), -1).min(1)[q]
        inside &= np.abs(s) <= 1.5 * nearest + 0.002
        # Only surface facing the same way as the model's: not the underside of a hem or the far side of a fold.
        fb_ = np.where(inside[:, None], bary, nb_)
        facing = ((fb_[:, :, None] * np.stack([NF[a], NF[b], NF[cc]], 1)).sum(1) * MN[start:start + len(m)][q]).sum(1)
        score = np.where(inside, np.abs(s), nd + 1.0) + 0.02 * (1 - facing) + np.where(facing < 0.2, 1.0, 0.0)
        score = score.reshape(len(m), -1)
        pick = np.argsort(score, 1)[:, :C]
        rows = (np.arange(len(m)) * cand.shape[1])[:, None] + pick
        use_normal = inside[rows]
        sl = slice(start, start + len(m))
        cand_tri[sl] = c[rows]
        cand_bary[sl] = np.where(use_normal[:, :, None], bary[rows], nb_[rows])
        cand_off[sl] = np.where(use_normal, np.abs(s[rows]), nd[rows])
        cand_score[sl] = score[np.arange(len(m))[:, None], pick]

    # Where the game body has two layers close together (a shirt hem over the trousers), neighbouring points can land on
    # different layers and tear the new template apart. Pick each point's candidate so its spot on the game body stays
    # close to its neighbours' spots.
    cand_basis = (cand_bary[:, :, :, None] * P[T[cand_tri]]).sum(2)  # (n, C, 3)
    E = np.r_[MT[:, [0, 1]], MT[:, [1, 2]], MT[:, [2, 0]]]
    A = sparse.coo_matrix((np.ones(len(E) * 2), (np.r_[E[:, 0], E[:, 1]], np.r_[E[:, 1], E[:, 0]])), shape=(len(M), len(M))).tocsr()
    A.data[:] = 1.0
    deg = np.maximum(np.asarray(A.sum(1)).ravel(), 1)
    choice = np.zeros(len(M), int)
    for _ in range(6):
        basis = cand_basis[np.arange(len(M)), choice]
        around = A @ basis / deg[:, None]
        cost = cand_score + 2.0 * np.linalg.norm(cand_basis - around[:, None, :], axis=2)
        changed = (cost.argmin(1) != choice).sum()
        choice = cost.argmin(1)
        if changed == 0:
            break
    rows = np.arange(len(M))
    tri_of, bary_of, off_of = cand_tri[rows, choice], cand_bary[rows, choice], cand_off[rows, choice]

    keep = off_of <= max_dist
    # Keep triangles with all three corners mapped, and the vertices they use.
    tkeep = keep[MT].all(1)
    MT = MT[tkeep]
    used = np.zeros(len(M), bool); used[MT.ravel()] = True
    remap = np.full(len(M), -1); remap[used] = np.arange(used.sum())
    MT = remap[MT]
    M, tri_of, bary_of, off_of = M[used], tri_of[used], bary_of[used], off_of[used]
    if MB is not None:
        MB = MB[used]

    corners = T[tri_of]
    lerp = lambda X: (bary_of[:, :, None] * X[corners]).sum(1)
    NewP = lerp(P)
    NewD = M - NewP
    basis_n = lerp(NP); basis_n /= np.maximum(np.linalg.norm(basis_n, axis=1, keepdims=True), 1e-12)
    fem_n = vertex_normals(M, MT)
    NewN = fem_n - basis_n

    NewBM = NewBMN = None
    if MB is not None:
        NewBD = MB - M
        NewBN = vertex_normals(MB, MT) - fem_n
    elif body["BD"] is not None:
        # No Bust key: the model's own bust grown as a volume, in two stages so it changes shape as it grows: halfway it is
        # mostly fuller and rounder, and at full size it is also wider and settles more.
        NewBM, NewBMN = grow_bust(M, MT, BUST_MID)
        NewBD, NewBN = grow_bust(M, MT, BUST_FULL)
    else:
        NewBD = NewBN = None

    # Folds: new template triangles turned against the game's body under them.
    fn = np.cross(NewP[MT[:, 1]] - NewP[MT[:, 0]], NewP[MT[:, 2]] - NewP[MT[:, 0]])
    under = basis_n[MT].mean(1)
    area = np.linalg.norm(fn, axis=1)
    flipped = ((fn * under).sum(1) < 0) & (area > 1e-12)
    degenerate = area <= 1e-10

    old_bust = 1000 * np.linalg.norm(body["BD"], axis=1).max() if body["BD"] is not None else 0.0
    body.update(P=NewP, D=NewD, N=NewN, T=MT.astype(np.int32), BD=NewBD, BN=NewBN, BM=NewBM, BMN=NewBMN, first=None, shapes=[])  # other body models do not fit the new template
    write_field(out, sets)
    print("model: %d verts, %d tris kept (%d verts too far from the current fem shape dropped)" % (len(M), len(MT), (~keep).sum()))
    print("distance to the current fem shape: mean %.1f mm, p95 %.1f mm, max %.1f mm" % (1000 * off_of.mean(), 1000 * np.percentile(off_of, 95), 1000 * off_of.max()))
    print("fem shape: max move %.1f mm (current template %.1f mm)" % (1000 * np.linalg.norm(NewD, axis=1).max(), 1000 * np.linalg.norm(D, axis=1).max()))
    if NewBD is not None:
        print("bust sculpt: %s, max %.1f mm (current %.1f mm)" % ("from the model's Bust key" if MB is not None else "grown from the model's bust",
              1000 * np.linalg.norm(NewBD, axis=1).max(), old_bust))
    if NewBM is not None:
        print("halfway bust sculpt: max %.1f mm" % (1000 * np.linalg.norm(NewBM, axis=1).max()))
    print("folded template triangles: %d, degenerate: %d of %d" % (flipped.sum(), degenerate.sum(), len(MT)))
    print("WROTE", out)


if __name__ == "__main__":
    main()
