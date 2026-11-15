# Pack exported templates into fem_field.bin (Unity mesh space) and check the algorithm on the game's ACU top.
import json, struct, sys, numpy as np

raw = json.load(open(sys.argv[1]))
game = json.load(open(sys.argv[2]))
out = sys.argv[3]
bust = json.load(open(sys.argv[4])) if len(sys.argv) > 4 else None  # from export_bust.py
FLIP = np.array([-1.0, 1.0, 1.0])  # Blender world -> Unity mesh space

def ref_bones(bundle, mesh):
    names = [p.split("/")[-1] for p in game[bundle]["skins"][0]["string_lists"]["_bonePaths"]]
    return list(zip(names, game[bundle]["meshes"][mesh]["bindposes"]))

sets = {
    "body": (raw["body"], ref_bones("top_bear_voin.bundle", "Tshirt_bear_Voin_lod0") + [
        b for b in ref_bones("pants_wild_bomber.bundle", "Pants_wild_bomber_LOD0") if b[0] in ("Base HumanLCalf", "Base HumanRCalf", "Base HumanLFoot", "Base HumanRFoot")]),
    "hands": (raw["hands"], ref_bones("bear_hands_skin.bundle", "Hands_BEAR")),
}

def tri_flip(t):
    # mirroring X flips winding; winding does not matter for nearest-point queries, but keep it consistent
    return [t[0], t[2], t[1]]

packed = {}
with open(out, "wb") as f:
    f.write(b"FEMF"); f.write(struct.pack("<ii", 2, len(sets)))
    for name, (e, bones) in sets.items():
        P = np.array(e["basis"]) * FLIP
        D = (np.array(e["key"]) - np.array(e["basis"])) * FLIP
        N = (np.array(e["nkey"]) - np.array(e["nbasis"])) * FLIP
        T = np.array([tri_flip(t) for t in e["tris"]], dtype=np.int32)
        nb = name.encode(); f.write(struct.pack("<i", len(nb))); f.write(nb)
        f.write(struct.pack("<i", len(bones)))
        for bn, m in bones:
            b = bn.encode(); f.write(struct.pack("<i", len(b))); f.write(b)
            f.write(struct.pack("<16f", *[m[r][c] for r in range(4) for c in range(4)]))  # row-major
        f.write(struct.pack("<i", len(P)))
        f.write(P.astype("<f4").tobytes()); f.write(D.astype("<f4").tobytes()); f.write(N.astype("<f4").tobytes())
        f.write(struct.pack("<i", len(T))); f.write(T.astype("<i4").tobytes())
        # The bust sculpt, per template vertex: how far it moves the fem-shaped body, and how it turns the normals.
        if name == "body" and bust is not None:
            SB = np.array(bust["basis"]) * FLIP
            assert len(SB) == len(P) and np.abs(SB - (P + D)).max() < 1e-4, "bust sculpt is not on the fem-shaped body template"
            BD = (np.array(bust["sculpt"]) - np.array(bust["basis"])) * FLIP
            BN = (np.array(bust["nsculpt"]) - np.array(bust["nbasis"])) * FLIP
            f.write(struct.pack("<i", len(BD))); f.write(BD.astype("<f4").tobytes()); f.write(BN.astype("<f4").tobytes())
            print(name, "bust sculpt: %d verts moved, max %.1f mm" % ((np.linalg.norm(BD, axis=1) > 1e-5).sum(), 1000 * np.linalg.norm(BD, axis=1).max()))
        else:
            f.write(struct.pack("<i", 0))
        packed[name] = (P, D, N, T)
        print(name, "verts", len(P), "tris", len(T), "bones", len(bones), "max delta mm %.1f" % (1000 * np.linalg.norm(D, axis=1).max()))

# ---- offline check: same algorithm the plugin uses ----
def closest_on_tri(p, a, b, c):
    ab, ac, ap = b - a, c - a, p - a
    d1, d2 = ab @ ap, ac @ ap
    if d1 <= 0 and d2 <= 0: return np.array([1, 0, 0.])
    bp = p - b; d3, d4 = ab @ bp, ac @ bp
    if d3 >= 0 and d4 <= d3: return np.array([0, 1, 0.])
    vc = d1 * d4 - d3 * d2
    if vc <= 0 and d1 >= 0 and d3 <= 0: v = d1 / (d1 - d3); return np.array([1 - v, v, 0])
    cp = p - c; d5, d6 = ab @ cp, ac @ cp
    if d6 >= 0 and d5 <= d6: return np.array([0, 0, 1.])
    vb = d5 * d2 - d1 * d6
    if vb <= 0 and d2 >= 0 and d6 <= 0: w = d2 / (d2 - d6); return np.array([1 - w, 0, w])
    va = d3 * d6 - d5 * d4
    if va <= 0 and (d4 - d3) >= 0 and (d5 - d6) >= 0: w = (d4 - d3) / ((d4 - d3) + (d5 - d6)); return np.array([0, 1 - w, w])
    den = 1 / (va + vb + vc); v, w = vb * den, vc * den
    return np.array([1 - v - w, v, w])

def sample(name, Q, K=8):
    P, D, N, T = packed[name]
    vt = [[] for _ in range(len(P))]
    for ti, t in enumerate(T):
        for v in t: vt[v].append(ti)
    out = np.zeros_like(Q)
    for i in range(0, len(Q), 256):
        dist = ((Q[i:i+256, None, :] - P[None]) ** 2).sum(-1)
        knn = np.argpartition(dist, K, axis=1)[:, :K]
        for j, row in enumerate(knn):
            q = Q[i + j]; best = (1e9, None)
            for ti in {t for v in row for t in vt[v]}:
                a, b, c = T[ti]
                bc = closest_on_tri(q, P[a], P[b], P[c])
                cpt = bc[0] * P[a] + bc[1] * P[b] + bc[2] * P[c]
                dd = ((q - cpt) ** 2).sum()
                if dd < best[0]: best = (dd, (bc, a, b, c))
            bc, a, b, c = best[1]
            out[i + j] = bc[0] * D[a] + bc[1] * D[b] + bc[2] * D[c]
    return out

gq = np.array(game["top_usec_acu.bundle"]["meshes"]["Top_usec_ACU_base_lod0"]["pos"])
pred = sample("body", gq)
bl = np.array(raw["check_acu"]["basis"]) * FLIP
blk_idx = [((bl - q) ** 2).sum(1).argmin() for q in gq]
actual = ((np.array(raw["check_acu"]["key"]) - np.array(raw["check_acu"]["basis"])) * FLIP)[blk_idx]
err = np.linalg.norm(pred - actual, axis=1)
print("ACU vs your hand-made Key 1: mean err %.2f mm, p95 %.2f mm, max %.1f mm" % (1000 * err.mean(), 1000 * np.percentile(err, 95), 1000 * err.max()))
print("ACU game mesh: predicted delta mean %.2f mm, max %.2f mm" % (1000 * np.linalg.norm(pred, axis=1).mean(), 1000 * np.linalg.norm(pred, axis=1).max()))
