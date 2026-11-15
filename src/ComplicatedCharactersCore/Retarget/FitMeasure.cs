// How worn gear sits on her surface, right now, in millimetres: every gear vertex against her nearest vertex and its normal. Nearest-vertex, so inside is an estimate. Test only.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace RetargetProto
{
    public static class FitMeasure
    {
        const float Cell = 0.06f;
        const int MaxGearVerts = 6000;

        static long Key(Vector3 p) => ((long)Mathf.FloorToInt(p.x / Cell) + 100000) * 400000L * 400000L + ((long)Mathf.FloorToInt(p.y / Cell) + 100000) * 400000L + (Mathf.FloorToInt(p.z / Cell) + 100000);

        public static void Write(RetargetRig rig, string path, string tag)
        {
            bool first = !File.Exists(path);
            var sb = new StringBuilder();
            if (first) sb.Append("tag\tmode\tslot\titem\tverts\tinside_pct\tgap_median_mm\tgap_p90_mm\tover_60mm_pct\tcentre_x_mm\tcentre_y_mm\tcentre_z_mm\n");
            var bake = new Mesh();
            var cells = new Dictionary<long, List<int>>();
            var hv = new List<Vector3>();
            var hn = new List<Vector3>();
            int herVerts = 0;
            foreach (var smr in rig.OwnRenderers)
            {
                if (smr == null || smr.name.StartsWith("Brown")) continue;
                try
                {
                    smr.BakeMesh(bake, true);
                    var v = bake.vertices;
                    var n = bake.normals;
                    var m = smr.transform.localToWorldMatrix;
                    for (int i = 0; i < v.Length; i++)
                    {
                        var p = m.MultiplyPoint3x4(v[i]);
                        int at = hv.Count;
                        hv.Add(p);
                        hn.Add(m.MultiplyVector(n[i]).normalized);
                        var k = Key(p);
                        if (!cells.TryGetValue(k, out var l)) cells[k] = l = new List<int>();
                        l.Add(at);
                    }
                    herVerts += v.Length;
                }
                catch (Exception e) { RetargetPlugin.Log.LogWarning($"fit: {smr.name} not baked: {e.Message}"); }
            }
            var inv = Quaternion.Inverse(rig.Player.Transform.rotation);
            var seen = new HashSet<Renderer>();
            foreach (var kv in rig.Gear.Worn())
            {
                var r = kv.Value;
                if (!seen.Add(r) || r.name.Contains("SHADOW")) continue;
                Vector3[] v = null;
                Matrix4x4 m = rig.Gear.DrawnAt(r);
                string note = "";
                try
                {
                    if (r is SkinnedMeshRenderer s) { s.BakeMesh(bake, true); v = bake.vertices; }
                    else
                    {
                        var f = r.GetComponent<MeshFilter>();
                        if (f == null || f.sharedMesh == null) note = "no mesh";
                        else if ((v = MeshRead.Positions(f.sharedMesh)) == null) note = "mesh not read";
                    }
                }
                catch (Exception e) { note = e.Message; }
                sb.Append($"{tag}\t{rig.Gear.Mode}\t{kv.Key}\t{r.name}");
                if (v == null || v.Length == 0)
                {
                    var c0 = inv * (r.bounds.center - rig.Player.Transform.position) * 1000f;
                    sb.Append($"\t0\t\t\t\t\t{c0.x:0}\t{c0.y:0}\t{c0.z:0}\t{note}\n");
                    continue;
                }
                int step = Math.Max(1, v.Length / MaxGearVerts), inside = 0, far = 0, n2 = 0;
                var gaps = new List<float>();
                Vector3 sum = Vector3.zero;
                for (int i = 0; i < v.Length; i += step)
                {
                    var p = m.MultiplyPoint3x4(v[i]);
                    sum += p;
                    n2++;
                    float best = float.MaxValue;
                    int bestAt = -1;
                    var c = new Vector3Int(Mathf.FloorToInt(p.x / Cell), Mathf.FloorToInt(p.y / Cell), Mathf.FloorToInt(p.z / Cell));
                    for (int x = -1; x <= 1; x++) for (int y = -1; y <= 1; y++) for (int z = -1; z <= 1; z++)
                    {
                        if (!cells.TryGetValue(Key(new Vector3((c.x + x + .5f) * Cell, (c.y + y + .5f) * Cell, (c.z + z + .5f) * Cell)), out var l)) continue;
                        for (int j = 0; j < l.Count; j++)
                        {
                            float d = (hv[l[j]] - p).sqrMagnitude;
                            if (d < best) { best = d; bestAt = l[j]; }
                        }
                    }
                    if (bestAt < 0 || best > Cell * Cell) { far++; continue; }
                    gaps.Add(Mathf.Sqrt(best));
                    if (Vector3.Dot(p - hv[bestAt], hn[bestAt]) < 0f) inside++;
                }
                gaps.Sort();
                float med = gaps.Count > 0 ? gaps[gaps.Count / 2] : 0f, p90 = gaps.Count > 0 ? gaps[gaps.Count * 9 / 10] : 0f;
                var centre = inv * (sum / n2 - rig.Player.Transform.position) * 1000f;
                sb.Append($"\t{n2}\t{100.0 * inside / n2:0.0}\t{med * 1000f:0.0}\t{p90 * 1000f:0.0}\t{100.0 * far / n2:0.0}\t{centre.x:0}\t{centre.y:0}\t{centre.z:0}\n");
            }
            UnityEngine.Object.Destroy(bake);
            File.AppendAllText(path, sb.ToString());
            RetargetPlugin.Log.LogInfo($"fit measured: {tag} mode {rig.Gear.Mode}, her vertices {herVerts}");
        }

        static readonly string[] HeadSlots = { "Headwear", "Earpiece", "FaceCover", "Eyewear" };

        // each worn item across the body, now: the middle of its vertices' span across, and their mean, against the body's middle line
        // (her head for head gear, her upper chest for the rest; the game's with the retarget off), in millimetres to the body's right;
        // and her middle line against the game's. One "centre" line each, for the bench (centre_test.txt beside the DLL). Test only.
        public static string Centres(RetargetRig rig)
        {
            var sb = new StringBuilder();
            var eb = RetargetRig.EftBones(rig.Body);
            bool on = rig.Shown;
            Transform G(string n) => eb.TryGetValue(n, out var t) ? t : null;
            Transform M(string n) => on ? (rig.HerOf(n) ?? G(n)) : G(n);
            var right = rig.Anchor.right.normalized;
            Transform head = M("Base HumanHead"), chest = M("Base HumanSpine3"), gHead = G("Base HumanHead"), gChest = G("Base HumanSpine3");
            string Off(Transform a, Transform b) => a != null && b != null ? $"{Vector3.Dot(a.position - b.position, right) * 1000f:0.0}" : "-";
            sb.Append($"centre\t{rig.Name}\t{(on ? "on" : "off")}\tbody\ther middle off the game's\thead {Off(head, gHead)}\tchest {Off(chest, gChest)}\tmode {rig.Gear.Mode}\n");
            if (on)
            {
                // her torso joints against the game's: across (mm to the body's right) / up (mm)
                var parts = new List<string>();
                foreach (var n in new[] { "Pelvis", "Spine1", "Spine2", "Spine3", "Neck", "Head", "LCollarbone", "RCollarbone", "LUpperarm", "RUpperarm" })
                {
                    var h = rig.HerOf("Base Human" + n);
                    var g = G("Base Human" + n);
                    if (h == null || g == null) { parts.Add($"{n} -"); continue; }
                    var d = h.position - g.position;
                    parts.Add($"{n} {Vector3.Dot(d, right) * 1000f:0.0}/{Vector3.Dot(d, rig.Anchor.up) * 1000f:0}");
                }
                sb.Append($"centre\t{rig.Name}\ton\tjoints\ther joint off the game's, across/up mm\t{string.Join("\t", parts)}\n");
                // each skeleton's own sideways bow: Spine2 and Spine3 off its own pelvis-to-neck line, across mm (hers, the game's)
                string Bow(Func<string, Transform> f)
                {
                    Transform p = f("Base HumanPelvis"), k = f("Base HumanNeck");
                    if (p == null || k == null) return "-";
                    var line = (k.position - p.position).normalized;
                    var o = new List<string>();
                    foreach (var n in new[] { "Spine1", "Spine2", "Spine3" })
                    {
                        var t = f("Base Human" + n);
                        if (t == null) { o.Add($"{n} -"); continue; }
                        var d = t.position - p.position;
                        d -= Vector3.Dot(d, line) * line;
                        o.Add($"{n} {Vector3.Dot(d, right) * 1000f:0.0}");
                    }
                    return string.Join(" ", o);
                }
                sb.Append($"centre\t{rig.Name}\ton\tbow\toff the own pelvis-to-neck line, across mm\ther {Bow(rig.HerOf)}\tgame {Bow(G)}\n");
                // each skeleton's sideways lean, segment by segment, in degrees to the body's right (hers, the game's): the gear's bones take the game's turns
                string Lean(Func<string, Transform> f)
                {
                    var o = new List<string>();
                    string[] c = { "Pelvis", "Spine1", "Spine2", "Spine3", "Neck", "Head" };
                    for (int i = 0; i + 1 < c.Length; i++)
                    {
                        Transform a = f("Base Human" + c[i]), z = f("Base Human" + c[i + 1]);
                        if (a == null || z == null) { o.Add($"{c[i + 1]} -"); continue; }
                        var d = z.position - a.position;
                        o.Add($"{c[i + 1]} {Mathf.Atan2(Vector3.Dot(d, right), Vector3.Dot(d, rig.Anchor.up)) * Mathf.Rad2Deg:0.0}");
                    }
                    return string.Join(" ", o);
                }
                sb.Append($"centre\t{rig.Name}\ton\tlean\teach segment's lean to the right, degrees\ther {Lean(rig.HerOf)}\tgame {Lean(G)}\n");
            }
            // the body's middle line at each height: through the shown skeleton's pelvis, spine, neck and head joints (hers on, the game's off)
            var mids = new List<Vector2>();
            foreach (var n in new[] { "Pelvis", "Spine1", "Spine2", "Spine3", "Neck", "Head" })
            {
                var t = M("Base Human" + n);
                if (t != null) mids.Add(new Vector2(Vector3.Dot(t.position - rig.Anchor.position, right), Vector3.Dot(t.position - rig.Anchor.position, rig.Anchor.up)));
            }
            float MidAt(float up)
            {
                if (mids.Count == 0) return 0f;
                if (up <= mids[0].y) return mids[0].x;
                for (int i = 0; i + 1 < mids.Count; i++)
                    if (up <= mids[i + 1].y) return Mathf.Lerp(mids[i].x, mids[i + 1].x, Mathf.InverseLerp(mids[i].y, mids[i + 1].y, up));
                return mids[mids.Count - 1].x;
            }
            var bake = new Mesh();
            var seen = new HashSet<Renderer>();
            foreach (var kv in rig.Gear.Worn())
            {
                var r = kv.Value;
                if (r == null || !seen.Add(r) || r.name.Contains("SHADOW") || !r.gameObject.activeInHierarchy) continue;
                var mid = Array.IndexOf(HeadSlots, kv.Key) >= 0 ? head : chest;
                if (mid == null) continue;
                Vector3[] v = null;
                Matrix4x4 m = on ? rig.Gear.DrawnAt(r) : r.transform.localToWorldMatrix;
                try
                {
                    if (r is SkinnedMeshRenderer s) { s.BakeMesh(bake); v = bake.vertices; }
                    else { var f = r.GetComponent<MeshFilter>(); if (f != null && f.sharedMesh != null) v = MeshRead.Positions(f.sharedMesh); }
                }
                catch { v = null; }
                if (v == null || v.Length == 0) { sb.Append($"centre\t{rig.Name}\t{(on ? "on" : "off")}\t{kv.Key}\t{r.name}\t-\t-\t-\t-\n"); continue; }
                float lo = float.MaxValue, hi = float.MinValue;
                double sum = 0, byHeight = 0;
                int step = Math.Max(1, v.Length / 20000), n = 0;
                for (int i = 0; i < v.Length; i += step)
                {
                    var w = m.MultiplyPoint3x4(v[i]);
                    float x = Vector3.Dot(w - mid.position, right);
                    lo = Mathf.Min(lo, x); hi = Mathf.Max(hi, x); sum += x; n++;
                    var a = w - rig.Anchor.position;
                    byHeight += Vector3.Dot(a, right) - MidAt(Vector3.Dot(a, rig.Anchor.up));
                }
                // span middle and mean against the head or chest joint, span, and the mean against the middle line at each vertex's height, all mm
                sb.Append($"centre\t{rig.Name}\t{(on ? "on" : "off")}\t{kv.Key}\t{r.name}\t{(lo + hi) * 500f:0.0}\t{sum / n * 1000.0:0.0}\t{(hi - lo) * 1000f:0}\tby height {byHeight / n * 1000.0:0.0}\n");
            }
            UnityEngine.Object.Destroy(bake);
            return sb.ToString().TrimEnd('\n');
        }
    }
}
