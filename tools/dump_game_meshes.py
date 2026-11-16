# Dump meshes (positions, normals, bindposes, bone hashes) and Skin bone names from EFT bundles to JSON.
import sys, json, os, UnityPy
from UnityPy.helpers.MeshHelper import MeshHandler

out = sys.argv[1]
result = {}
for path in sys.argv[2:]:
    env = UnityPy.load(path)
    b = {"meshes": {}, "skins": []}
    for o in env.objects:
        tn = o.type.name
        if tn == "Mesh":
            m = o.read()
            h = MeshHandler(m)
            h.process()
            tt = o.read_typetree()
            bp = [[[r["e%d%d" % (i, j)] for j in range(4)] for i in range(4)] for r in tt["m_BindPose"]]
            b["meshes"][m.m_Name] = {"pos": [list(v) for v in h.m_Vertices], "nrm": [list(v) for v in (h.m_Normals or [])],
                                     "bindposes": bp, "bone_hashes": tt.get("m_BoneNameHashes", []),
                                     "root_hash": tt.get("m_RootBoneNameHash")}
        elif tn == "MonoBehaviour":
            try:
                tt = o.read_typetree()
            except Exception as e:
                continue
            keys = list(tt.keys())
            strs = {k: v for k, v in tt.items() if isinstance(v, list) and v and isinstance(v[0], str)}
            if strs or "_bones" in tt or "_boneNames" in tt:
                b["skins"].append({"keys": keys, "string_lists": strs})
            elif "Skin" in str(keys) or any("bone" in k.lower() for k in keys):
                b["skins"].append({"keys": keys})
        elif tn == "SkinnedMeshRenderer":
            tt = o.read_typetree()
            b.setdefault("smr", []).append({"bones": len(tt["m_Bones"]), "root": tt["m_RootBone"], "mesh": tt["m_Mesh"]})
    result[os.path.basename(path)] = b
    print(os.path.basename(path), {k: len(v["pos"]) for k, v in b["meshes"].items()}, "skins:", [s["keys"][:12] for s in b["skins"]][:4])
json.dump(result, open(out, "w"))
