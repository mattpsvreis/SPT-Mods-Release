// Her hair under a worn pack. Long hair made for a bare back runs through any pack: on the 0.5.13 torso bench her hair hid a sling bag
// whole from behind, where the game's body shows it. A pack's back panel traps hair against the back, so each hair point behind the panel
// is brought forward into the gap between her back and the panel, never inside her skin; below the pack's bottom edge the pull eases off
// with the drop, so the hair comes out from under it. Looked at from behind, in her facing's frame (x across, y up, z ahead), in PackCell
// columns: per column, the pack's inner face is its point furthest forward that is still behind her middle. The move is added to the hat's
// tuck in HairTuck, into the same copy of her mesh.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace RetargetProto
{
    public partial class GearFit
    {
        // PackGap: how far in front of the panel hair is brought; SkinGap: how far off her skin it stays; PackEase: the pull's easing per metre below the bottom
        const float PackCell = 0.02f, PackGap = 0.006f, SkinGap = 0.004f, PackEase = 0.8f, PackSqueeze = 0.1f;
        const int PackPad = 10;
        // the last pack read's ms: the pack's mesh / her skin / the columns and field
        string PackMs = "";
        // the cells already swept in the forward pass, x and y with their distance in cells; the backward pass takes them mirrored
        static readonly Vector3[] Chamfer =
        {
            new Vector3(-1, 0, 1f), new Vector3(-1, -1, 1.41421f), new Vector3(0, -1, 1f), new Vector3(1, -1, 1.41421f),
            new Vector3(-2, -1, 2.23607f), new Vector3(2, -1, 2.23607f), new Vector3(-1, -2, 2.23607f), new Vector3(1, -2, 2.23607f),
        };

        // a skinned mesh's points through its bones and bindposes, into w by local; false when the mesh has no readable weights or a point stays wild
        static bool SkinnedHere(SkinnedMeshRenderer s, Vector3[] w, Func<Vector3, Vector3> local)
        {
            var mesh = s.sharedMesh;
            if (mesh == null) return false;
            var v = MeshRead.Positions(mesh);
            if (v == null) { MeshRead.Unread(mesh, "pack tuck", "its points are not skinned from its bones"); return false; }
            var weights = mesh.boneWeights;
            var bones = s.bones;
            var binds = mesh.bindposes;
            if (v.Length != w.Length || weights.Length != v.Length) return false;
            var skin = new Matrix4x4[bones.Length];
            for (int j = 0; j < bones.Length && j < binds.Length; j++) skin[j] = bones[j] != null ? bones[j].localToWorldMatrix * binds[j] : Matrix4x4.zero;
            for (int i = 0; i < v.Length; i++)
            {
                w[i] = local(Blend(skin, weights[i]).MultiplyPoint3x4(v[i]));
                if (!Sane(w[i])) return false;
            }
            return true;
        }

        // the pull for hair under the worn pack, in world space; null with no readable pack
        Func<Vector3, Vector3> PackTuck(IReadOnlyList<SkinnedMeshRenderer> herSkins, List<string> names)
        {
            var anchor = _anchor();
            var frame = anchor.rotation;
            var inv = Quaternion.Inverse(frame);
            var origin = anchor.position;
            Vector3 Local(Vector3 w) => inv * (w - origin);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            PackMs = "";

            var pts = new List<Vector3>();
            var bake = new Mesh();
            try {
            foreach (var kv in Worn())
            {
                if (kv.Key != "Backpack" || kv.Value.name.Contains("SHADOW")) continue;
                var r = kv.Value;
                if (!Drawn(r)) continue;
                Mesh source = null;
                Matrix4x4 m = DrawnAt(r);
                if (r is SkinnedMeshRenderer s) { s.BakeMesh(bake, true); source = bake; m = s.transform.localToWorldMatrix; }
                else
                {
                    var f = r.GetComponent<MeshFilter>();
                    if (_rigid.TryGetValue(r.transform, out var rigid) && rigid.Copy != null) f = rigid.Copy.GetComponent<MeshFilter>();
                    if (f != null && f.sharedMesh != null) source = f.sharedMesh;
                }
                if (source == null) continue;
                var v = MeshRead.Positions(source);
                if (v == null) { Note($"hair tuck: {r.name}'s mesh not read"); continue; }
                var w = new Vector3[v.Length];
                int bad = 0;
                for (int i = 0; i < v.Length; i++) { w[i] = Local(m.MultiplyPoint3x4(v[i])); if (!Sane(w[i])) bad++; }
                // the bake can stay wild while the pack draws fine (0.5.32 quick raid, older Fem Reshape: every point, every try, for the
                // whole raid): then its points are skinned here from its bones, blend shapes left out
                if (bad > 0 && r is SkinnedMeshRenderer sk && SkinnedHere(sk, w, Local)) { bad = 0; Note($"hair tuck: {r.name} baked wild, skinned from its bones instead"); }
                // a pack read while another mod rebinds its mesh comes out NaN or 1e25 m away (0.5.27 and 0.5.28 raids, right after
                // the conform): that piece is left out and the tuck is tried again shortly
                if (bad > 0)
                {
                    string why = r is SkinnedMeshRenderer ws && ws.sharedMesh != null
                        ? $" (mesh {ws.sharedMesh.name}, readable {ws.sharedMesh.isReadable}, {ws.bones.Length} bones, {ws.sharedMesh.bindposes.Length} bindposes, {ws.sharedMesh.blendShapeCount} shapes)" : "";
                    Note($"hair tuck: {bad} of {r.name}'s {v.Length} points read wild{why}, tried again shortly"); _readUnready = true; continue;
                }
                pts.AddRange(w);
                // over its faces too, so a panel's big triangles leave no empty columns
                var tris = MeshRead.Triangles(source) ?? new int[0];
                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    Vector3 p0 = w[tris[t]], p1 = w[tris[t + 1]], p2 = w[tris[t + 2]];
                    float edge = Mathf.Max((p1 - p0).magnitude, Mathf.Max((p2 - p1).magnitude, (p0 - p2).magnitude));
                    int n = Mathf.Min(12, Mathf.CeilToInt(edge / TuckSample));
                    if (n < 2) continue;
                    for (int i = 0; i <= n; i++)
                        for (int j = 0; i + j <= n; j++)
                            pts.Add(p0 + (p1 - p0) * (i / (float)n) + (p2 - p0) * (j / (float)n));
                }
                if (!names.Contains(r.name)) names.Add(r.name);
            }
            } finally { UnityEngine.Object.Destroy(bake); }
            if (pts.Count < 20) { Note("hair tuck: no readable pack mesh"); return null; }

            double msRead = clock.Elapsed.TotalMilliseconds;
            Vector3 lo = Vector3.positiveInfinity, hi = Vector3.negativeInfinity;
            foreach (var p in pts) { lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
            // her skin over the pack's height, head included (a tall pack stands behind her head); her middle is its mean depth
            var skin = new List<Vector3>();
            var none = new List<Vector3>();
            var herEft = HerEftNames();
            ReadSkin(herSkins, herEft, false, false, Local, lo.y - PackCell, hi.y + PackCell, skin, none, true);
            ReadSkin(herSkins, herEft, true, false, Local, lo.y - PackCell, hi.y + PackCell, skin, none, true);
            if (skin.Count < 50)
            {
                var all = new List<Vector3>();
                ReadSkin(herSkins, herEft, false, false, Local, float.MinValue, float.MaxValue, all, none, true);
                Bounds(all, out var sLo, out var sHi);
                Note($"hair tuck: {skin.Count} of her skin points at the pack's height ({lo.y:0.00} to {hi.y:0.00} m, {pts.Count} pack points); " +
                     $"her {herSkins.Count} skins give {all.Count} body points, {sLo.y:0.00} to {sHi.y:0.00} m");
                return null;
            }
            double msSkin = clock.Elapsed.TotalMilliseconds;
            float mid = 0f;
            foreach (var p in skin) mid += p.z;
            mid /= skin.Count;

            int nx = Mathf.CeilToInt((hi.x - lo.x) / PackCell) + 1, ny = Mathf.CeilToInt((hi.y - lo.y) / PackCell) + 1;
            if (nx < 1 || ny < 1 || (long)nx * ny > 1000000) { Note($"hair tuck: the pack spans {hi - lo} m, too big a grid"); return null; }
            int Cx(float x) => Mathf.FloorToInt((x - lo.x) / PackCell);
            int Cy(float y) => Mathf.FloorToInt((y - lo.y) / PackCell);
            var inner = new float[nx * ny];
            var count = new int[nx * ny];
            for (int i = 0; i < inner.Length; i++) inner[i] = float.MinValue;
            foreach (var p in pts)
            {
                if (p.z >= mid) continue;
                int i = Cy(p.y) * nx + Cx(p.x);
                count[i]++;
                if (p.z > inner[i]) inner[i] = p.z;
            }
            // per column: its top and bottom covered rows; the gaps between take the cell above
            var top = new int[nx];
            var bottom = new int[nx];
            for (int x = 0; x < nx; x++)
            {
                top[x] = bottom[x] = -1;
                for (int y = ny - 1; y >= 0; y--) if (count[y * nx + x] >= TuckMinPoints) { if (top[x] < 0) top[x] = y; bottom[x] = y; }
                if (top[x] < 0) continue;
                float last = inner[top[x] * nx + x];
                for (int y = top[x]; y >= bottom[x]; y--)
                {
                    int i = y * nx + x;
                    if (count[i] >= TuckMinPoints) last = inner[i]; else inner[i] = last;
                }
            }
            // her back per cell, the furthest back skin; a cell with none takes the nearest one in its row, then the nearest row
            var back = new float[nx * ny];
            for (int i = 0; i < back.Length; i++) back[i] = float.MaxValue;
            foreach (var p in skin)
            {
                int x = Cx(p.x), y = Cy(p.y);
                if (x < 0 || x >= nx || y < 0 || y >= ny) continue;
                int i = y * nx + x;
                if (p.z < back[i]) back[i] = p.z;
            }
            var rowHas = new bool[ny];
            for (int y = 0; y < ny; y++)
            {
                var row = new float[nx];
                for (int x = 0; x < nx; x++)
                {
                    row[x] = back[y * nx + x];
                    if (row[x] < float.MaxValue) rowHas[y] = true;
                }
                if (!rowHas[y]) continue;
                for (int x = 0; x < nx; x++)
                {
                    if (row[x] < float.MaxValue) continue;
                    for (int d = 1; d < nx; d++)
                    {
                        if (x - d >= 0 && row[x - d] < float.MaxValue) { back[y * nx + x] = row[x - d]; break; }
                        if (x + d < nx && row[x + d] < float.MaxValue) { back[y * nx + x] = row[x + d]; break; }
                    }
                }
            }
            for (int y = 0; y < ny; y++)
            {
                if (rowHas[y]) continue;
                for (int d = 1; d < ny; d++)
                {
                    int from = y - d >= 0 && rowHas[y - d] ? y - d : y + d < ny && rowHas[y + d] ? y + d : -1;
                    if (from < 0) continue;
                    for (int x = 0; x < nx; x++) back[y * nx + x] = back[from * nx + x];
                    break;
                }
            }

            // how far forward of the panel a hair point must be in a covered cell: just in front of it, but never inside her
            var covered = new List<int>();
            var limitAt = new float[nx * ny];
            for (int x = 0; x < nx; x++)
                for (int y = bottom[x]; y >= 0 && y <= top[x]; y++)
                {
                    int i = y * nx + x;
                    float at = inner[i] + PackGap;
                    limitAt[i] = back[i] < float.MaxValue ? Mathf.Min(at, back[i] - SkinGap) : at;
                    covered.Add(i);
                }
            // past the pack's edges, on every side, the limit eases back by PackEase a metre: 0.5.14 cut it at each column's edge, and the
            // bench's hair tore there, a card's points in the pack's columns brought up to 10 cm forward and its next ones not at all.
            // Laid on a grid PackPad cells wider each way, each cell the most any covered cell asks of it, read between cell centres.
            // Swept twice over the grid (5x5 chamfer, distances within 2 % of straight): 0.5.23's every-cell-against-every-covered-cell
            // took about 100 ms of each tuck on the bench, for an ease that only needs to be smooth.
            int pad = PackPad, gx = nx + 2 * pad, gy = ny + 2 * pad;
            var field = new float[gx * gy];
            for (int i = 0; i < field.Length; i++) field[i] = float.MinValue;
            foreach (int i in covered) field[(i / nx + pad) * gx + i % nx + pad] = limitAt[i];
            for (int pass = 0; pass < 2; pass++)
            {
                int sign = pass == 0 ? 1 : -1;
                for (int s = 0; s < gx * gy; s++)
                {
                    int c = pass == 0 ? s : gx * gy - 1 - s;
                    int cx = c % gx, cy = c / gx;
                    float best = field[c];
                    foreach (var o in Chamfer)
                    {
                        int x = cx + sign * (int)o.x, y = cy + sign * (int)o.y;
                        if (x < 0 || x >= gx || y < 0 || y >= gy) continue;
                        float v = field[y * gx + x];
                        if (v == float.MinValue) continue;
                        v -= o.z * PackCell * PackEase;
                        if (v > best) best = v;
                    }
                    field[c] = best;
                }
            }
            PackMs = $"{msRead:0}/{msSkin - msRead:0}/{clock.Elapsed.TotalMilliseconds - msSkin:0}";
            float Field(float x, float y)
            {
                float fx = (x - lo.x) / PackCell - 0.5f + pad, fy = (y - lo.y) / PackCell - 0.5f + pad;
                int x0 = Mathf.FloorToInt(fx), y0 = Mathf.FloorToInt(fy);
                if (x0 < 0 || y0 < 0 || x0 + 1 >= gx || y0 + 1 >= gy) return float.MinValue;
                float tx = fx - x0, ty = fy - y0;
                float a = Mathf.Lerp(field[y0 * gx + x0], field[y0 * gx + x0 + 1], tx);
                float b = Mathf.Lerp(field[(y0 + 1) * gx + x0], field[(y0 + 1) * gx + x0 + 1], tx);
                return Mathf.Lerp(a, b, ty);
            }
            return w =>
            {
                var p = Local(w);
                if (p.z >= mid) return w;
                float limit = Field(p.x, p.y);
                if (p.z >= limit) return w;
                // squeezed, not flattened: 0.5.15 laid every pulled point on the limit, and the cards lying on one another flickered dark
                // beside the sling bag; a PackSqueeze share of each point's depth past it stays, inside the pack, so the layers keep their order
                p.z = limit - (limit - p.z) * PackSqueeze;
                return origin + frame * p;
            };
        }
    }
}
