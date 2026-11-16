using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace RetargetProto
{
    // Her materials take the values of the outfit she stands in for: the conversion's own materials, worn (hidden) under her, carry the
    // character values the material tools give them (specular, defaults, thermal, reflection colour, the reflection cube). Each of her
    // materials takes them from the first outfit material on the same shader; her own textures stay. Her skin sections also get the
    // outfit's lamp layer (SPT Character/Skin Light), drawn on a copy of the skin's triangles, as the outfit's own skin has it.
    static class LookMatch
    {
        const string SkinShader = "SPT Character/MW Skin", LightShader = "SPT Character/Skin Light";

        // values that belong to her own material: its cut-off, tint, which way it faces, its stencil (one renderer for the whole body,
        // where the outfit splits hands from the rest), its map scales, and each material's own layers (detail, glow, reveal, emission,
        // strands, card occlusion), whose switches and values go with maps only that material has
        static readonly HashSet<string> Keep = new HashSet<string>
        {
            "_Cutoff", "_Color", "_Cull", "_UseSourceSpec", "_GlossScale", "_GlossMax", "_SoftEdge", "_SoftPow",
        };
        static readonly string[] KeepPrefix = { "_Stencil", "_MW", "_Detail", "_Flow", "_Reveal", "_Tank", "_Emissi", "_Strand", "_CardOcc" };

        static bool Kept(string p)
        {
            if (Keep.Contains(p)) return true;
            foreach (var k in KeepPrefix) if (p.StartsWith(k)) return true;
            return false;
        }

        // the lamp layer's texture slots, filled from her skin material
        static readonly string[] LightMaps = { "_MainTex", "_BumpMap", "_ScatterMap" };

        // the outfit's materials by shader: the body and head first, the hands and feet after
        public static Dictionary<string, Material> Templates(IEnumerable<Renderer> first, IEnumerable<Renderer> then)
        {
            var t = new Dictionary<string, Material>();
            foreach (var list in new[] { first, then })
                foreach (var r in list)
                {
                    if (r == null) continue;
                    foreach (var m in r.sharedMaterials)
                        if (m != null && m.shader != null && !t.ContainsKey(m.shader.name)) t[m.shader.name] = m;
                }
            return t;
        }

        // ------------------------------------------------ a bundle built on the conversion: her sections are the conversion's own

        // The bundle's export (--conversion) gave her mesh the conversion's sheet UVs and sections, each section named as the conversion
        // material it is. Such a section is drawn with that very material, and the conversion's layers on it (the lamp layer <name>_light,
        // the eye's wet film <name>_wet, the hair's strand highlight <name>_strand) are drawn on a copy of its triangles, as the conversion's
        // renderers have them. Her renderer also takes the light the conversion's renderer it stands for takes: its light and reflection
        // probes, sampled at the same spot, its shadow and motion settings and its property block.
        public class Borrowed
        {
            public SkinnedMeshRenderer Her;
            public Renderer Partner;          // the conversion's renderer most of her sections come from
            public string[] Names;            // per section of hers: the material's name; a layer section's, its layer's name
            public Transform Anchor;          // where her probes are sampled: the conversion renderer's centre, each frame
        }

        static readonly string[] LayerSuffix = { "_light", "_wet", "_strand" };

        const string FpPrefix = "fp_";

        public static string Plain(string n)
        {
            const string inst = " (Instance)";
            while (n.EndsWith(inst)) n = n.Substring(0, n.Length - inst.Length);
            return n;
        }

        // the outfit's materials by name, the renderer each is drawn on, and each material's layers in the order the renderer has them
        class Outfit
        {
            public readonly Dictionary<string, Material> Mat = new Dictionary<string, Material>();
            public readonly Dictionary<string, Renderer> On = new Dictionary<string, Renderer>();
            public readonly Dictionary<string, List<string>> Layers = new Dictionary<string, List<string>>();
            public readonly Dictionary<string, long> Count = new Dictionary<string, long>();   // the section's index count, on that renderer
            // a material drawn on several parts (a conversion's top on its Upper and in its Lower): index count per part, the part's most
            // detailed level only (a part's levels of detail are named <part>_LOD<n>)
            public readonly Dictionary<string, Dictionary<string, long>> PerPart = new Dictionary<string, Dictionary<string, long>>();

            public long Total(string n)
            {
                if (!PerPart.TryGetValue(n, out var d)) return -1;
                long t = 0;
                foreach (var v in d.Values) t += v;
                return t;
            }
        }

        static string PartKey(string n)
        {
            int k = n.LastIndexOf("_LOD", System.StringComparison.OrdinalIgnoreCase);
            return k > 0 && k + 4 < n.Length && char.IsDigit(n[k + 4]) ? n.Substring(0, k) : n;
        }

        // Fem Reshape draws the outfit with copies of its meshes ("<mesh>_fem", then "<mesh>_fem_fit"), and its bust detail splits the
        // triangles over the bust in them (MW4 Minhee 3_1's Upper: 18242 triangles, 22282 in the copy), so a copy's counts are not the
        // conversion's. The counts are read off the mesh the copy was made from, found by name among the loaded meshes; null when a copy's
        // original is not found (its counts are then not checked). Her own meshes (not) are never taken for the original.
        static readonly string[] CopySuffix = { "_fit", "_fem" };
        static readonly Dictionary<string, Mesh> _originals = new Dictionary<string, Mesh>();

        static Mesh Counted(Mesh mesh, HashSet<Mesh> not)
        {
            if (mesh == null) return null;
            string n = mesh.name;
            bool copy = false;
            for (bool cut = true; cut;)
            {
                cut = false;
                foreach (var suf in CopySuffix)
                    if (n.EndsWith(suf, System.StringComparison.Ordinal)) { n = n.Substring(0, n.Length - suf.Length); copy = cut = true; }
            }
            if (!copy) return mesh;
            string key = n + "|" + mesh.subMeshCount;
            // a copy is made from a loaded mesh, so an original not found once is not looked for again; one found and since unloaded is looked for again
            if (_originals.TryGetValue(key, out var m) && (ReferenceEquals(m, null) || (m != null && (not == null || !not.Contains(m))))) return m;
            m = null;
            foreach (var x in Resources.FindObjectsOfTypeAll<Mesh>())
                if (x != null && x.name == n && x.subMeshCount == mesh.subMeshCount && (not == null || !not.Contains(x))) { m = x; break; }
            _originals[key] = m;
            RetargetPlugin.Log.LogInfo(m != null
                ? $"{mesh.name}: a Fem Reshape copy, its triangles counted on {n}"
                : $"{mesh.name}: a Fem Reshape copy whose original {n} is not loaded, its triangles not checked");
            return m;
        }

        static Outfit Read(IEnumerable<Renderer> outfit, HashSet<Mesh> not = null)
        {
            var o = new Outfit();
            foreach (var r in outfit)
            {
                if (r == null) continue;
                var mats = r.sharedMaterials;
                Mesh mesh = r is SkinnedMeshRenderer s ? s.sharedMesh : (r.GetComponent<MeshFilter>() != null ? r.GetComponent<MeshFilter>().sharedMesh : null);
                var names = new string[mats.Length];
                for (int i = 0; i < mats.Length; i++) names[i] = mats[i] != null ? Plain(mats[i].name) : null;
                var counted = Counted(mesh, not);
                var layers = new Dictionary<string, List<string>>();
                var isLayer = new bool[mats.Length];
                for (int j = 0; j < mats.Length; j++)
                {
                    if (names[j] == null) continue;
                    foreach (var suf in LayerSuffix)
                    {
                        if (!names[j].EndsWith(suf)) continue;
                        string b = names[j].Substring(0, names[j].Length - suf.Length);
                        int i = System.Array.IndexOf(names, b);
                        if (i < 0 || i == j) continue;
                        // the layer's section is a copy of its material's section
                        var lm = counted ?? mesh;
                        if (lm != null && j < lm.subMeshCount && i < lm.subMeshCount && lm.GetSubMesh(j).indexCount != lm.GetSubMesh(i).indexCount) continue;
                        if (!layers.TryGetValue(b, out var l)) layers[b] = l = new List<string>();
                        l.Add(names[j]);
                        isLayer[j] = true;
                        break;
                    }
                }
                for (int i = 0; i < mats.Length; i++)
                {
                    if (names[i] == null) continue;
                    if (!o.Mat.ContainsKey(names[i])) o.Mat[names[i]] = mats[i];
                    if (isLayer[i]) continue;
                    if (counted != null && i < counted.subMeshCount)
                    {
                        if (!o.PerPart.TryGetValue(names[i], out var pp)) o.PerPart[names[i]] = pp = new Dictionary<string, long>();
                        string key = PartKey(r.name);
                        long cnt = (long)counted.GetSubMesh(i).indexCount;
                        if (!pp.TryGetValue(key, out var was) || cnt > was) pp[key] = cnt;
                    }
                    // a lower level of detail draws without the layers: the renderer with the most layers on a material is the one taken
                    int had = o.Layers.TryGetValue(names[i], out var h) ? h.Count : -1;
                    var now = layers.TryGetValue(names[i], out var l) ? l : new List<string>();
                    if (now.Count > had)
                    {
                        o.Layers[names[i]] = now;
                        o.On[names[i]] = r;
                        o.Count[names[i]] = counted != null && i < counted.subMeshCount ? (long)counted.GetSubMesh(i).indexCount : -1;
                    }
                }
            }
            return o;
        }

        // her renderers whose sections are all named as the outfit's materials: their meshes become copies with the layer sections added
        // (made keeps them), and they draw with the outfit's materials. Returns them; the others keep the bundle's way (Values, Light).
        public static List<Borrowed> Borrow(List<SkinnedMeshRenderer> own, IEnumerable<Renderer> outfit, List<Object> made, Transform anchors, ICollection<SkinnedMeshRenderer> part = null)
        {
            var hers = new HashSet<Mesh>();
            foreach (var smr in own) if (smr != null && smr.sharedMesh != null) hers.Add(smr.sharedMesh);
            var o = Read(outfit, hers);
            var got = new List<Borrowed>();
            // her triangles per section against the conversion's: a bundle built on another conversion of her (baked again, its sheets laid
            // out anew) would draw her with the wrong parts of the sheets, so it keeps the bundle's stand-ins and says so. First-person arms
            // made out of her body (part) hold some of the same triangles again, and are not counted.
            var mine = new Dictionary<string, long>();
            foreach (var smr in own)
            {
                if (smr == null || smr.sharedMesh == null || (part != null && part.Contains(smr))) continue;
                var ms = smr.sharedMaterials;
                for (int i = 0; i < ms.Length && i < smr.sharedMesh.subMeshCount; i++)
                {
                    if (ms[i] == null) continue;
                    string n = Plain(ms[i].name);
                    if (o.Layers.ContainsKey(n)) mine[n] = (mine.TryGetValue(n, out var c) ? c : 0) + (long)smr.sharedMesh.GetSubMesh(i).indexCount;
                }
            }
            var off = new List<string>();
            var few = new List<string>();
            // hers sum her renderers: the outfit's are taken on the one renderer, or summed over its parts where the material is on several.
            // Her export leaves out the few conversion triangles it finds no triangle of hers for (MW4 Minhee 3_1: 5 of 33110), so hers
            // may come up short of the outfit's by up to 0.1 %; another conversion is far further off.
            foreach (var kv in mine)
            {
                if (!o.Count.TryGetValue(kv.Key, out var c) || c < 0 || c == kv.Value) continue;
                long t = o.Total(kv.Key);
                if (t == kv.Value) continue;
                long near = System.Math.Abs(c - kv.Value) <= System.Math.Abs(t - kv.Value) ? c : t, shortBy = near - kv.Value;
                if (shortBy > 0 && shortBy * 1000 <= near) { few.Add($"{kv.Key} {shortBy / 3} short of {near / 3}"); continue; }
                off.Add($"{kv.Key} {kv.Value / 3} of hers, {c / 3} in the outfit ({t / 3} over its parts)");
            }
            if (few.Count > 0 && off.Count == 0)
                RetargetPlugin.Log.LogInfo($"her bundle leaves out a few of the conversion's triangles ({string.Join("; ", few)} triangles): taken as built on this conversion");
            if (off.Count > 0)
            {
                RetargetPlugin.Log.LogWarning($"her bundle was built on another conversion than the one worn ({string.Join("; ", off)} triangles): " +
                                              "she keeps the bundle's untextured stand-ins; build her bundle again on this conversion");
                foreach (var kv in mine)
                {
                    if (!o.PerPart.TryGetValue(kv.Key, out var pp)) continue;
                    var parts = new List<string>();
                    foreach (var p in pp) parts.Add($"{p.Key} {p.Value / 3}");
                    RetargetPlugin.Log.LogInfo($"  {kv.Key}: hers {kv.Value / 3}, the outfit's by part {string.Join(", ", parts)}, taken on {(o.On.TryGetValue(kv.Key, out var on) && on != null ? on.name : "none")}");
                }
                foreach (var r in outfit)
                {
                    if (r == null) continue;
                    var ms = new List<string>();
                    foreach (var m in r.sharedMaterials) ms.Add(m != null ? Plain(m.name) : "null");
                    Mesh mm = r is SkinnedMeshRenderer rs ? rs.sharedMesh : null;
                    RetargetPlugin.Log.LogInfo($"  outfit renderer {r.name} mesh {(mm != null ? mm.name : "?")}: {string.Join(", ", ms)}");
                }
                return got;
            }
            foreach (var smr in own)
            {
                if (smr == null || smr.sharedMesh == null) continue;
                var mesh = smr.sharedMesh;
                var mats = smr.sharedMaterials;
                int sections = mesh.subMeshCount;
                if (mats.Length != sections) continue;
                var names = new string[sections];
                bool all = sections > 0, isPart = part != null && part.Contains(smr);
                for (int i = 0; i < sections; i++)
                {
                    names[i] = mats[i] != null ? Plain(mats[i].name) : null;
                    // the first-person arms' materials are saved beside the body's under "fp_" names, and a saved material takes its
                    // file's name: in the bundle they are "fp_<the conversion's material>"
                    if (isPart && names[i] != null && !o.Layers.ContainsKey(names[i]) && names[i].StartsWith(FpPrefix)) names[i] = names[i].Substring(FpPrefix.Length);
                    if (names[i] == null || !o.Layers.ContainsKey(names[i])) all = false;
                }
                if (!all)
                {
                    if (isPart) RetargetPlugin.Log.LogWarning($"{smr.name}: her first-person arms keep the bundle's untextured stand-ins, the outfit has no " +
                                                              string.Join(", ", System.Array.FindAll(names, x => x == null || !o.Layers.ContainsKey(x))));
                    continue;
                }
                var layerOf = new List<int>();
                var layerNames = new List<string>();
                var weight = new Dictionary<Renderer, long>();
                for (int i = 0; i < sections; i++)
                {
                    foreach (var l in o.Layers[names[i]]) { layerOf.Add(i); layerNames.Add(l); }
                    var r = o.On[names[i]];
                    weight[r] = (weight.TryGetValue(r, out var w) ? w : 0) + (long)mesh.GetSubMesh(i).indexCount;
                }
                if (layerOf.Count > 0)
                {
                    if (!mesh.isReadable)
                    {
                        RetargetPlugin.Log.LogWarning($"{smr.name}: the conversion's layers left off, her mesh cannot be read");
                        layerOf.Clear(); layerNames.Clear();
                    }
                    else
                    {
                        var copy = Object.Instantiate(mesh);
                        copy.name = mesh.name + "_layers";
                        copy.subMeshCount = sections + layerOf.Count;
                        for (int k = 0; k < layerOf.Count; k++) copy.SetTriangles(mesh.GetTriangles(layerOf[k]), sections + k, false);
                        made.Add(copy);
                        smr.sharedMesh = copy;
                    }
                }
                var b = new Borrowed { Her = smr, Names = new string[sections + layerOf.Count] };
                for (int i = 0; i < sections; i++) b.Names[i] = names[i];
                for (int k = 0; k < layerOf.Count; k++) b.Names[sections + k] = layerNames[k];
                long best = -1;
                foreach (var kv in weight) if (kv.Value > best) { best = kv.Value; b.Partner = kv.Key; }
                var a = new GameObject(smr.name + "_probes").transform;
                a.SetParent(anchors, false);
                made.Add(a.gameObject);
                b.Anchor = a;
                Rebind(b, o);
                got.Add(b);
            }
            return got;
        }

        // the outfit was dressed again: the same names, the outfit's materials now
        public static void Rebind(List<Borrowed> list, IEnumerable<Renderer> outfit)
        {
            var o = Read(outfit);
            foreach (var b in list) Rebind(b, o);
        }

        static void Rebind(Borrowed b, Outfit o)
        {
            if (b.Her == null) return;
            var mats = new Material[b.Names.Length];
            for (int i = 0; i < mats.Length; i++)
                if (!o.Mat.TryGetValue(b.Names[i], out mats[i]))
                {
                    RetargetPlugin.Log.LogWarning($"{b.Her.name}: the outfit has no {b.Names[i]} now, she keeps the materials she had");
                    return;
                }
            if (o.On.TryGetValue(b.Names[0], out var p)) b.Partner = p;
            b.Her.sharedMaterials = mats;
        }

        static MaterialPropertyBlock _block;

        // each frame: her renderer takes the light its conversion renderer takes
        public static void Sync(List<Borrowed> list)
        {
            if (_block == null) _block = new MaterialPropertyBlock();
            foreach (var b in list)
            {
                var h = b.Her;
                var p = b.Partner;
                if (h == null || p == null) continue;
                h.lightProbeUsage = p.lightProbeUsage;
                h.reflectionProbeUsage = p.reflectionProbeUsage;
                h.receiveShadows = p.receiveShadows;
                h.motionVectorGenerationMode = p.motionVectorGenerationMode;
                h.renderingLayerMask = p.renderingLayerMask;
                h.lightProbeProxyVolumeOverride = p.lightProbeProxyVolumeOverride;
                if (p is SkinnedMeshRenderer ps) h.skinnedMotionVectors = ps.skinnedMotionVectors;
                if (p.probeAnchor != null) h.probeAnchor = p.probeAnchor;
                else if (b.Anchor != null) { b.Anchor.position = p.bounds.center; h.probeAnchor = b.Anchor; }
                if (p.HasPropertyBlock()) { p.GetPropertyBlock(_block); h.SetPropertyBlock(_block); }
                else if (h.HasPropertyBlock()) h.SetPropertyBlock(null);
            }
        }

        // her renderers' materials as copies with the outfit's values; made keeps each copy by her bundle material, so a second call
        // (the outfit changed) refreshes the same copies. Returns how many of her materials took values. skip: renderers drawn with the
        // outfit's own materials (Borrow).
        public static int Values(List<SkinnedMeshRenderer> own, Dictionary<string, Material> t, Dictionary<Material, Material> made, HashSet<SkinnedMeshRenderer> skip = null)
        {
            int n = 0;
            foreach (var smr in own)
            {
                if (smr == null || (skip != null && skip.Contains(smr))) continue;
                var mats = smr.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < mats.Length; i++)
                {
                    var m = mats[i];
                    if (m == null || m.shader == null || m.shader.name == LightShader) continue;
                    Material src = m, copy = null;
                    foreach (var kv in made) if (kv.Value == m) { src = kv.Key; copy = m; break; }
                    if (!t.TryGetValue(src.shader.name, out var tpl)) continue;
                    if (copy == null && !made.TryGetValue(src, out copy))
                    {
                        copy = new Material(src) { name = src.name };
                        made[src] = copy;
                    }
                    Copy(tpl, copy);
                    if (mats[i] != copy) { mats[i] = copy; changed = true; }
                    n++;
                }
                if (changed) smr.sharedMaterials = mats;
            }
            return n;
        }

        static void Copy(Material from, Material to)
        {
            var sh = from.shader;
            int count = sh.GetPropertyCount();
            for (int i = 0; i < count; i++)
            {
                string p = sh.GetPropertyName(i);
                if (Kept(p) || !to.HasProperty(p)) continue;
                switch (sh.GetPropertyType(i))
                {
                    case ShaderPropertyType.Float:
                    case ShaderPropertyType.Range: to.SetFloat(p, from.GetFloat(p)); break;
                    case ShaderPropertyType.Color: to.SetColor(p, from.GetColor(p)); break;
                    case ShaderPropertyType.Vector: to.SetVector(p, from.GetVector(p)); break;
                    case ShaderPropertyType.Texture:
                        // the reflection cube only: every other map of the outfit's is laid out on the outfit's own UVs
                        if (p == "_Cube") to.SetTexture(p, from.GetTexture(p));
                        break;
                }
            }
        }

        // her skin sections drawn a second time with the outfit's lamp layer; the mesh becomes a copy with one more section per skin section
        // (made keeps it and the layers, to destroy with the rig). With her own materials back on the skin, the added sections are not drawn.
        // Returns how many sections took the layer.
        public static int Light(List<SkinnedMeshRenderer> own, Dictionary<string, Material> t, List<Object> made, HashSet<SkinnedMeshRenderer> skip = null)
        {
            if (!t.TryGetValue(LightShader, out var tpl)) return 0;
            int n = 0;
            foreach (var smr in own)
            {
                if (smr == null || smr.sharedMesh == null || (skip != null && skip.Contains(smr))) continue;
                var mesh = smr.sharedMesh;
                var mats = smr.sharedMaterials;
                if (mats.Length != mesh.subMeshCount) continue;      // already has a layer, or a material past the sections
                var skin = new List<int>();
                for (int i = 0; i < mats.Length; i++) if (mats[i] != null && mats[i].shader != null && mats[i].shader.name == SkinShader) skin.Add(i);
                if (skin.Count == 0) continue;
                if (!mesh.isReadable)
                {
                    RetargetPlugin.Log.LogWarning($"{smr.name}: no lamp layer, its mesh cannot be read");
                    continue;
                }
                var copy = Object.Instantiate(mesh);
                copy.name = mesh.name + "_light";
                int sections = mesh.subMeshCount;
                copy.subMeshCount = sections + skin.Count;
                for (int k = 0; k < skin.Count; k++) copy.SetTriangles(mesh.GetTriangles(skin[k]), sections + k, false);
                made.Add(copy);
                var all = new Material[sections + skin.Count];
                for (int i = 0; i < sections; i++) all[i] = mats[i];
                for (int k = 0; k < skin.Count; k++)
                {
                    var layer = new Material(tpl) { name = mats[skin[k]].name + "_light" };
                    foreach (var p in LightMaps)
                        if (layer.HasProperty(p)) layer.SetTexture(p, mats[skin[k]].HasProperty(p) ? mats[skin[k]].GetTexture(p) : null);
                    made.Add(layer);
                    all[sections + k] = layer;
                }
                smr.sharedMesh = copy;
                smr.sharedMaterials = all;
                n += skin.Count;
            }
            return n;
        }
    }
}
