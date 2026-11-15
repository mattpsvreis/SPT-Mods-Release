// A head that is neither hers nor another retarget character's (an EFT head, a COD or RE head on a retarget outfit): drawn as it
// is worn, with its own mesh, materials, face and physics, on her skeleton in place of her head. Her head renderers go; each of
// the worn head's renderers gets a copy whose bones are stand-ins: an EFT bone she has a joint for stands at her joint, turned as
// the EFT bone is (the head's own bind poses are EFT's), and every other bone (face, eyes, hair) hangs from those as on EFT's
// skeleton, taking its pose from the game's bone each frame, so face clips, eye turns and physics play on the copy.
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Rendering;

namespace RetargetProto
{
    public partial class RetargetRig
    {
        sealed class WornPart
        {
            public SkinnedMeshRenderer Orig, Copy;
            public Mesh From;      // the head's mesh the copy last took
            public Transform[] Seen;
            public bool Said;
        }

        sealed class WornHead
        {
            public Transform Root;
            public Dictionary<Transform, Transform> Her;
            public readonly List<WornPart> Parts = new List<WornPart>();
            public readonly Dictionary<Transform, Transform> Proxy = new Dictionary<Transform, Transform>();
            public readonly List<(Transform eft, Transform her, Transform p)> Paired = new List<(Transform, Transform, Transform)>();
            public readonly List<(Transform eft, Transform p)> Free = new List<(Transform, Transform)>();
            public readonly List<(Transform eft, Transform p)> Loose = new List<(Transform, Transform)>();
            public float NextCheck;
            public float Born = Time.unscaledTime;
        }

        Component _headSkin, _wornSkin;
        bool _wornHers;
        Dictionary<Transform, Vector3> _restOff;
        WornHead _worn;
        int _wornFrame = -1;
        // each stand-in of an EFT bone she has a joint for -> that EFT bone's name (GearFit.WornEft)
        readonly Dictionary<Transform, string> _wornEft = new Dictionary<Transform, string>();
        internal string WornEftOf(Transform t) => t != null && _wornEft.TryGetValue(t, out var n) ? n : null;

        internal Renderer[] WornHeadCopies()
        {
            var o = new List<Renderer>();
            if (_worn != null) foreach (var p in _worn.Parts) if (p.Copy != null) o.Add(p.Copy);
            return o.ToArray();
        }

        internal Transform WornHeadBone(string eftBone)
        {
            foreach (var kv in _wornEft) if (kv.Key != null && kv.Value == eftBone) return kv.Key;
            return null;
        }

        static readonly Regex Lod = new Regex(@"lod(\d)", RegexOptions.IgnoreCase);

        /// <summary>Her own head renderers (by the clothes' head material names) taken off her copy before it is read.</summary>
        void DropHerHead(GameObject go, GameObject prefab)
        {
            string key = RetargetPlugin.ClothesOf(prefab);
            if (key == null) return;
            int n = 0;
            foreach (var s in go.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                bool head = false;
                foreach (var m in s.sharedMaterials)
                    if (m != null && LookMatch.Plain(m.name).StartsWith(key + "_head", System.StringComparison.OrdinalIgnoreCase)) head = true;
                if (!head) continue;
                if (s.transform.childCount == 0) DestroyImmediate(s.gameObject);
                else DestroyImmediate(s);
                n++;
            }
            string how = "by material name";
            if (n == 0)
            {
                // her head's materials are named otherwise (Bunny's face, hair and eyes): her head renderers are those skinned
                // mostly to her head joint and the bones under it
                n = DropHeadBySkin(go, prefab);
                how = "skinned to her head";
            }
            RetargetPlugin.Log.LogInfo($"{Name}: the worn head ({_wornSkin.name}) is drawn as worn: her {n} head renderer(s) taken off ({how})");
        }

        /// <summary>Her renderers with at least 80 % of their skin on her head joint and below it (bone weights where the mesh
        /// can be read, else the share of its bones), taken off her copy. Her head joint is her skeleton's Bip001-Head role.</summary>
        int DropHeadBySkin(GameObject go, GameObject prefab)
        {
            var roles = RetargetPlugin.RolesOf(prefab);
            string headName = roles != null && roles.TryGetValue("Bip001-Head", out var hn) ? hn : "Bip001-Head";
            Transform head = null;
            foreach (var t in go.GetComponentsInChildren<Transform>(true)) if (t.name == headName) { head = t; break; }
            if (head == null) { RetargetPlugin.Log.LogWarning($"{Name}: her head joint ({headName}) not found: her own head stays under the worn one"); return 0; }
            int n = 0;
            foreach (var s in go.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (s == null || s.sharedMesh == null) continue;
                var bones = s.bones;
                var under = new bool[bones.Length];
                for (int i = 0; i < bones.Length; i++) under[i] = bones[i] != null && (bones[i] == head || bones[i].IsChildOf(head));
                double on = 0, all = 0;
                var mesh = s.sharedMesh;
                if (mesh.isReadable)
                {
                    var per = mesh.GetBonesPerVertex();
                    var ws = mesh.GetAllBoneWeights();
                    for (int i = 0; i < ws.Length; i++)
                    {
                        var w = ws[i];
                        all += w.weight;
                        if (w.boneIndex >= 0 && w.boneIndex < under.Length && under[w.boneIndex]) on += w.weight;
                    }
                }
                else
                {
                    // no CPU copy: its four heaviest weights are still kept (the skinning needs them)
                    foreach (var w in mesh.boneWeights)
                    {
                        void Add(int b, float wt) { all += wt; if (b >= 0 && b < under.Length && under[b]) on += wt; }
                        Add(w.boneIndex0, w.weight0); Add(w.boneIndex1, w.weight1); Add(w.boneIndex2, w.weight2); Add(w.boneIndex3, w.weight3);
                    }
                }
                if (all <= 0)
                {
                    on = 0; all = bones.Length;
                    foreach (var u in under) if (u) on++;
                }
                if (all <= 0 || on / all < 0.8) continue;
                if (s.transform.childCount == 0) DestroyImmediate(s.gameObject);
                else DestroyImmediate(s);
                n++;
            }
            return n;
        }

        /// <summary>The worn head's copies on her skeleton; her: her joint for each EFT bone she has one for.</summary>
        void BuildWornHead(Dictionary<Transform, Transform> her)
        {
            if (_wornSkin == null) return;
            var all = new List<SkinnedMeshRenderer>(_wornSkin.GetComponentsInChildren<SkinnedMeshRenderer>(true));
            // the most detailed of the head's levels of detail only
            int best = int.MaxValue;
            foreach (var r in all) { var m = Lod.Match(r.name); if (m.Success) best = Mathf.Min(best, int.Parse(m.Groups[1].Value)); }
            all.RemoveAll(r => r.sharedMesh == null || (best != int.MaxValue && Lod.Match(r.name) is var m && m.Success && int.Parse(m.Groups[1].Value) != best));
            if (all.Count == 0) { RetargetPlugin.Log.LogWarning($"{Name}: the worn head ({_wornSkin.name}) has no skinned renderer to draw"); return; }
            var w = new WornHead { Her = her };
            int layer = _body.gameObject.layer;
            w.Root = new GameObject("worn head").transform;
            w.Root.gameObject.layer = layer;
            w.Root.SetParent(_root, false);
            foreach (var r in all)
            {
                var go = new GameObject(r.name + " (worn)");
                go.layer = layer;
                go.transform.SetParent(w.Root, false);
                var c = go.AddComponent<SkinnedMeshRenderer>();
                c.sharedMesh = r.sharedMesh;
                c.sharedMaterials = r.sharedMaterials;
                c.quality = r.quality;
                c.updateWhenOffscreen = true;
                c.allowOcclusionWhenDynamic = false;
                c.shadowCastingMode = ShadowCastingMode.On;
                c.receiveShadows = r.receiveShadows;
                for (int b = 0; b < r.sharedMesh.blendShapeCount; b++) c.SetBlendShapeWeight(b, r.GetBlendShapeWeight(b));
                var part = new WornPart { Orig = r, Copy = c, From = r.sharedMesh };
                w.Parts.Add(part);
                Rebind(w, part);
                _own.Add(c);
            }
            _worn = w;
            RetargetPlugin.Log.LogInfo($"{Name}: the worn head drawn on her skeleton: {w.Parts.Count} renderer(s), {w.Paired.Count} bone(s) at her joints, " +
                                       $"{w.Free.Count} hanging from them, {w.Loose.Count} loose");
        }

        void Rebind(WornHead w, WornPart p)
        {
            var src = p.Orig.bones;
            var dst = new Transform[src.Length];
            for (int i = 0; i < src.Length; i++) dst[i] = src[i] != null ? ProxyOf(w, src[i], 0) : null;
            p.Copy.bones = dst;
            p.Copy.rootBone = p.Orig.rootBone != null ? ProxyOf(w, p.Orig.rootBone, 0) : (dst.Length > 0 ? dst[0] : null);
            p.Seen = src;
        }

        Transform ProxyOf(WornHead w, Transform b, int depth)
        {
            if (w.Proxy.TryGetValue(b, out var p)) return p;
            p = new GameObject(b.name).transform;
            p.gameObject.layer = w.Root.gameObject.layer;
            w.Proxy[b] = p;
            if (w.Her.TryGetValue(b, out var s)) { p.SetParent(w.Root, false); w.Paired.Add((b, s, p)); _wornEft[p] = b.name; }
            else if (b.parent == null || b.parent == _body.transform || b.parent == Anchor || depth > 64) { p.SetParent(w.Root, false); w.Loose.Add((b, p)); }
            else { p.SetParent(ProxyOf(w, b.parent, depth + 1), false); w.Free.Add((b, p)); }
            return p;
        }

        /// <summary>Once a frame before it is drawn: the stand-ins take the game's bones' pose (face clips, eyes, physics included).</summary>
        void WornHeadPose()
        {
            var w = _worn;
            if (w == null || _wornFrame == Time.frameCount) return;
            _wornFrame = Time.frameCount;
            if (Time.unscaledTime >= w.NextCheck)
            {
                // the face rig points the head's face slots at bones of its own, once the head is skinned: follow its bone list
                w.NextCheck = Time.unscaledTime + 0.5f;
                foreach (var part in w.Parts)
                {
                    if (part.Orig == null || part.Copy == null) continue;
                    // CCC 0.4.10: another mod may draw the head with a mesh of its own (Fem Reshape's reshaped copy): the copy draws that
                    // mesh too, with its shapes, or its bones no longer match the mesh it keeps and Unity draws nothing
                    // CCC 1.0.1: only when the head's own mesh changes. 1.0.0 put it back whenever the copy drew another mesh, and so took the
                    // hair tuck's copy off the worn head within half a second; the tuck now starts again from the new mesh instead
                    if (part.Orig.sharedMesh != null && part.Orig.sharedMesh != part.From)
                    {
                        var m = part.Orig.sharedMesh;
                        part.From = m;
                        Gear?.HerMeshIs(part.Copy, m);
                        part.Copy.sharedMesh = m;
                        part.Copy.sharedMaterials = part.Orig.sharedMaterials;
                        for (int b = 0; b < m.blendShapeCount; b++) part.Copy.SetBlendShapeWeight(b, part.Orig.GetBlendShapeWeight(b));
                        part.Seen = null;
                    }
                    if (!part.Said && Time.unscaledTime >= w.Born + 3f)
                    {
                        part.Said = true;
                        var c = part.Copy;
                        RetargetPlugin.Log.LogInfo($"{Name}: worn head copy {c.name}: mesh {c.sharedMesh?.name}, {c.sharedMesh?.vertexCount} vertices, {c.bones.Length} bones " +
                                                   $"({System.Linq.Enumerable.Count(c.bones, x => x == null)} missing)");
                    }
                    var now = part.Orig.bones;
                    if (part.Seen == null) { Rebind(w, part); continue; }
                    bool same = now.Length == part.Seen.Length;
                    for (int i = 0; same && i < now.Length; i++) same = now[i] == part.Seen[i];
                    if (!same) Rebind(w, part);
                }
            }
            var rs = w.Root.lossyScale;
            // CCC 0.4.9: with her outfit's rest known (OwnGear), the worn head stands as EFT's bones stood off her joints at rest, as her
            // own gear does: an EFT head and gear built for her were made on the same EFT skeleton, and the Hourglass mask sat low on
            // a worn Lara head while the head stood at her joints and the mask at that offset
            // her own head drawn as worn (her bundle's face is another mesh): it was made on her outfit's EFT skeleton, so it stands as
            // EFT's bones stood off her joints at rest even where her other gear is fitted as any other; at her joints its neck shows
            // through her collar
            var rest = Gear?.OwnRest ?? (_wornHers ? _restOff : null);
            foreach (var (eft, her, p) in w.Paired)
            {
                if (eft == null || her == null) continue;
                var at = her.position;
                if (rest != null && rest.TryGetValue(eft, out var off)) at += her.rotation * off;
                p.SetPositionAndRotation(at, eft.rotation);
                var es = eft.lossyScale;
                p.localScale = new Vector3(es.x / rs.x, es.y / rs.y, es.z / rs.z);
            }
            foreach (var (eft, p) in w.Free)
            {
                if (eft == null) continue;
                p.SetLocalPositionAndRotation(eft.localPosition, eft.localRotation);
                p.localScale = eft.localScale;
            }
            foreach (var (eft, p) in w.Loose)
                if (eft != null) p.SetPositionAndRotation(eft.position, eft.rotation);
        }
    }
}
