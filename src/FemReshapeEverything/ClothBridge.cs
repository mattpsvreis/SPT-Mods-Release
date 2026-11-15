using System;
using UnityEngine;

namespace FemReshapeEverything
{
    /// <summary>
    /// How far clothing over the bust stands forward of the skin: fabric stretched over the breasts spans the gap between
    /// them and falls from them instead of following the skin into the cleavage and under the bust. Found from the
    /// template's front surface, as a height map: each row's upper hull is where cloth pulled across it would lie, and each
    /// column's upper hull over that is where cloth falls (from the upper chest onto the bust, and from the bust down the
    /// front, the cleavage line included). Only the hollows the bust makes count; the body's own (the waist, the spine)
    /// stay as they are. Past those, the join is what is left to a loose shirt: cloth joined from breast to breast in
    /// every direction and hanging almost straight down from the bust over the waist, coming back to the body only
    /// near the hem, so the cleavage closes completely and nothing tucks in under the bust.
    /// </summary>
    internal static class ClothBridge
    {
        // Fields, per template vertex: forward distance (template -Y) in metres.
        public const int AcrossMade = 0, AcrossAdded = 1, HangMade = 2, HangAdded = 3, JoinMade = 4, JoinAdded = 5, Fields = 6;

        // Rounds of rows, columns and hanging cloth falling over each other for the join (it settles in a few).
        private const int JoinRounds = 4;
        // A loose shirt hangs from the bust nearly straight down, drawing back this much per metre it falls...
        private const float HangSlope = 0.06f;
        // ...and comes back to the body over this much at the bottom of the map.
        private const float HangFade = 0.1f;

        private const float Cell = 0.005f;
        private const float HalfWidth = 0.25f;
        private const float Above = 0.06f;  // how far above the bust the map reaches
        private const float Below = 0.22f;  // and below it
        // Everything this close behind the front surface moves with it, so the walls of the cleavage and the crease under
        // the bust keep their place against the surface in front; the far side of the body does not move.
        private const float NearStart = 0.05f, NearEnd = 0.09f;
        private const float FacingStart = -0.2f; // a triangle whose normal Y is above this does not face forward
        // The sides of the torso and surfaces facing back stay put: normal pointing away from the middle, and backward.
        private const float OutwardStart = 0.5f, OutwardEnd = 0.8f, BackStart = 0.3f, BackEnd = 0.6f;

        /// <summary>The four fields, or null when the template has no bust sculpt.</summary>
        public static float[][] Build(FemTemplate t)
        {
            if (t.BustDelta == null || t.BustPoints == null || t.Region == null)
            {
                return null;
            }
            int n = t.Pos.Length;
            const int rc = Regions.Count;
            float top = float.MinValue, bottom = float.MaxValue;
            foreach (var p in t.BustPoints)
            {
                top = Mathf.Max(top, p.z);
                bottom = Mathf.Min(bottom, p.z);
            }
            top += Above;
            bottom -= Below;
            int nx = Mathf.CeilToInt(2f * HalfWidth / Cell), nz = Mathf.CeilToInt((top - bottom) / Cell);

            // The body without its bust, as made, and with the full added bust.
            var noBust = new Vector3[n];
            var made = new Vector3[n];
            var full = new Vector3[n];
            var torso = new bool[n];
            for (int i = 0; i < n; i++)
            {
                float wb = t.Region[i * rc + Regions.Bust];
                noBust[i] = t.Pos[i] + t.Delta[i] * (1f - wb);
                made[i] = t.Pos[i] + t.Delta[i];
                full[i] = made[i] + t.BustDelta[i];
                float arm = t.Region[i * rc + Regions.UpperArms] + t.Region[i * rc + Regions.Forearms] + t.Region[i * rc + Regions.Wrists];
                torso[i] = arm < 0.3f;
            }
            var map = new Map(nx, nz, bottom);
            var depthBase = map.Raster(t.Tris, noBust, torso);
            var depthMade = map.Raster(t.Tris, made, torso);
            var depthFull = map.Raster(t.Tris, full, torso);
            map.Hollows(depthBase, out var rowBase, out var colBase);
            map.Hollows(depthMade, out var rowMade, out var colMade);
            map.Hollows(depthFull, out var rowFull, out var colFull);
            // The columns fall over the rows' hulls, so the middle of the cleavage, which no column over a breast crosses,
            // hangs from the cloth spanning it.
            map.Hollows(Map.Raise(depthBase, rowBase), out _, out colBase);
            map.Hollows(Map.Raise(depthMade, rowMade), out _, out colMade);
            map.Hollows(Map.Raise(depthFull, rowFull), out _, out colFull);
            map.Fill(depthMade, rowMade, colMade, rowBase, colBase, out var acrossMade, out var hangMade);
            map.Fill(depthFull, rowFull, colFull, rowBase, colBase, out var acrossFull, out var hangFull);
            // The join settles over the cloth as across and hang leave it, the body's own hollows under the bust included:
            // a loose shirt does not follow the waist in.
            var joinMade = map.Join(depthMade, map.Envelope(Map.Raise(Map.Raise(depthMade, acrossMade), hangMade)));
            var joinFull = map.Join(depthFull, map.Envelope(Map.Raise(Map.Raise(depthFull, acrossFull), hangFull)));

            var fields = new float[Fields][];
            for (int f = 0; f < Fields; f++)
            {
                fields[f] = new float[n];
            }
            bool any = false;
            for (int i = 0; i < n; i++)
            {
                var normal = t.Normal[i];
                float keep = (1f - Smooth(OutwardStart, OutwardEnd, normal.x * Mathf.Sign(t.Pos[i].x))) *
                             (1f - Smooth(BackStart, BackEnd, normal.y));
                if (keep <= 0f || !torso[i])
                {
                    continue;
                }
                float am = keep * map.Sample(acrossMade, depthMade, made[i]);
                float hm = keep * map.Sample(hangMade, depthMade, made[i]);
                float af = keep * map.Sample(acrossFull, depthFull, full[i]);
                float hf = keep * map.Sample(hangFull, depthFull, full[i]);
                float jm = keep * map.Sample(joinMade, depthMade, made[i]);
                float jf = keep * map.Sample(joinFull, depthFull, full[i]);
                fields[AcrossMade][i] = am;
                fields[AcrossAdded][i] = af - am;
                fields[HangMade][i] = hm;
                fields[HangAdded][i] = hf - hm;
                fields[JoinMade][i] = jm;
                fields[JoinAdded][i] = jf - jm;
                any |= am > 0f || af > 0f || hm > 0f || hf > 0f || jm > 0f || jf > 0f;
            }
            return any ? fields : null;
        }

        private sealed class Map
        {
            private readonly int _nx, _nz;
            private readonly float _bottom;

            public Map(int nx, int nz, float bottom)
            {
                _nx = nx;
                _nz = nz;
                _bottom = bottom;
            }

            private float X(int i) => -HalfWidth + (i + 0.5f) * Cell;
            private float Z(int j) => _bottom + (j + 0.5f) * Cell;

            /// <summary>The forward-most depth (-Y) of the surface's forward-facing torso triangles in each cell; NaN where none.</summary>
            public float[] Raster(int[] tris, Vector3[] v, bool[] torso)
            {
                var depth = new float[_nx * _nz];
                for (int c = 0; c < depth.Length; c++)
                {
                    depth[c] = float.NaN;
                }
                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    int ia = tris[t], ib = tris[t + 1], ic = tris[t + 2];
                    if (!torso[ia] || !torso[ib] || !torso[ic])
                    {
                        continue;
                    }
                    Vector3 a = v[ia], b = v[ib], c = v[ic];
                    Vector3 normal = Vector3.Cross(b - a, c - a);
                    float len = normal.magnitude;
                    if (len < 1e-12f || normal.y > FacingStart * len)
                    {
                        continue;
                    }
                    int i0 = Mathf.Max(0, Mathf.FloorToInt((Mathf.Min(a.x, Mathf.Min(b.x, c.x)) + HalfWidth) / Cell));
                    int i1 = Mathf.Min(_nx - 1, Mathf.FloorToInt((Mathf.Max(a.x, Mathf.Max(b.x, c.x)) + HalfWidth) / Cell));
                    int j0 = Mathf.Max(0, Mathf.FloorToInt((Mathf.Min(a.z, Mathf.Min(b.z, c.z)) - _bottom) / Cell));
                    int j1 = Mathf.Min(_nz - 1, Mathf.FloorToInt((Mathf.Max(a.z, Mathf.Max(b.z, c.z)) - _bottom) / Cell));
                    float det = (b.x - a.x) * (c.z - a.z) - (c.x - a.x) * (b.z - a.z);
                    if (Mathf.Abs(det) < 1e-12f)
                    {
                        continue;
                    }
                    for (int j = j0; j <= j1; j++)
                    for (int i = i0; i <= i1; i++)
                    {
                        float px = X(i) - a.x, pz = Z(j) - a.z;
                        float u = (px * (c.z - a.z) - (c.x - a.x) * pz) / det;
                        float w = ((b.x - a.x) * pz - px * (b.z - a.z)) / det;
                        if (u < -1e-4f || w < -1e-4f || u + w > 1f + 1e-4f)
                        {
                            continue;
                        }
                        float d = -(a.y + u * (b.y - a.y) + w * (c.y - a.y));
                        int cell = j * _nx + i;
                        if (float.IsNaN(depth[cell]) || d > depth[cell])
                        {
                            depth[cell] = d;
                        }
                    }
                }
                return depth;
            }

            /// <summary>The depth raised by a hollow field (NaN stays NaN).</summary>
            public static float[] Raise(float[] depth, float[] by)
            {
                var raised = new float[depth.Length];
                for (int c = 0; c < depth.Length; c++)
                {
                    raised[c] = depth[c] + by[c];
                }
                return raised;
            }

            /// <summary>How far each cell lies behind its row's upper hull and its column's.</summary>
            public void Hollows(float[] depth, out float[] row, out float[] col)
            {
                row = new float[depth.Length];
                col = new float[depth.Length];
                var xs = new float[Math.Max(_nx, _nz)];
                var ds = new float[xs.Length];
                var cells = new int[xs.Length];
                for (int j = 0; j < _nz; j++)
                {
                    int m = 0;
                    for (int i = 0; i < _nx; i++)
                    {
                        int c = j * _nx + i;
                        if (!float.IsNaN(depth[c]))
                        {
                            xs[m] = i;
                            ds[m] = depth[c];
                            cells[m++] = c;
                        }
                    }
                    UnderHull(xs, ds, cells, m, row);
                }
                for (int i = 0; i < _nx; i++)
                {
                    int m = 0;
                    for (int j = 0; j < _nz; j++)
                    {
                        int c = j * _nx + i;
                        if (!float.IsNaN(depth[c]))
                        {
                            xs[m] = j;
                            ds[m] = depth[c];
                            cells[m++] = c;
                        }
                    }
                    UnderHull(xs, ds, cells, m, col);
                }
            }

            private static void UnderHull(float[] xs, float[] ds, int[] cells, int m, float[] output)
            {
                if (m < 3)
                {
                    return;
                }
                // Upper hull (monotone chain), then each point's distance below it.
                var hull = new int[m];
                int h = 0;
                for (int k = 0; k < m; k++)
                {
                    while (h >= 2 && Cross(xs[hull[h - 2]], ds[hull[h - 2]], xs[hull[h - 1]], ds[hull[h - 1]], xs[k], ds[k]) >= 0f)
                    {
                        h--;
                    }
                    hull[h++] = k;
                }
                int s = 0;
                for (int k = 0; k < m; k++)
                {
                    while (s + 1 < h - 1 && xs[hull[s + 1]] <= xs[k])
                    {
                        s++;
                    }
                    int a = hull[s], b = hull[Math.Min(s + 1, h - 1)];
                    float line = a == b ? ds[a] : ds[a] + (ds[b] - ds[a]) * (xs[k] - xs[a]) / (xs[b] - xs[a]);
                    output[cells[k]] = Mathf.Max(0f, line - ds[k]);
                }
            }

            private static float Cross(float ax, float ay, float bx, float by, float cx, float cy)
            {
                return (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
            }

            /// <summary>
            /// The hollows the bust adds: across (cloth pulled from breast to breast) and hanging (cloth falling over that,
            /// onto and from the bust), softened over a few cells.
            /// </summary>
            public void Fill(float[] depth, float[] row, float[] col, float[] rowBase, float[] colBase,
                             out float[] across, out float[] hang)
            {
                across = new float[depth.Length];
                hang = new float[depth.Length];
                for (int c = 0; c < depth.Length; c++)
                {
                    if (float.IsNaN(depth[c]))
                    {
                        continue;
                    }
                    float a = Mathf.Max(0f, row[c] - rowBase[c]);
                    across[c] = a;
                    hang[c] = Mathf.Max(0f, col[c] - colBase[c]);
                }
                across = Soften(across, depth);
                hang = Soften(hang, depth);
            }

            /// <summary>How far each cell lies behind the surface once rows, columns and hanging cloth have fallen over each other until settled.</summary>
            public float[] Envelope(float[] depth)
            {
                var d = depth;
                for (int round = 0; round < JoinRounds; round++)
                {
                    Hollows(d, out var row, out var col);
                    var hang = Hanging(d);
                    for (int c = 0; c < row.Length; c++)
                    {
                        row[c] = Mathf.Max(row[c], Mathf.Max(col[c], hang[c]));
                    }
                    d = Raise(d, row);
                }
                var hollow = new float[depth.Length];
                for (int c = 0; c < depth.Length; c++)
                {
                    hollow[c] = float.IsNaN(depth[c]) ? 0f : d[c] - depth[c];
                }
                return hollow;
            }

            /// <summary>How far each cell lies behind cloth hanging down its column from everything above it.</summary>
            private float[] Hanging(float[] depth)
            {
                var hollow = new float[depth.Length];
                float drop = HangSlope * Cell;
                for (int i = 0; i < _nx; i++)
                {
                    float cloth = float.MinValue;
                    for (int j = _nz - 1; j >= 0; j--)
                    {
                        int c = j * _nx + i;
                        cloth -= drop;
                        if (float.IsNaN(depth[c]))
                        {
                            continue;
                        }
                        cloth = Mathf.Max(cloth, depth[c]);
                        hollow[c] = cloth - depth[c];
                    }
                }
                return hollow;
            }

            /// <summary>The envelope over the cloth across and hang make, coming back to the body near the bottom of the map, softened.</summary>
            public float[] Join(float[] depth, float[] envelope)
            {
                var join = new float[depth.Length];
                for (int j = 0; j < _nz; j++)
                {
                    float fade = Smooth(0f, HangFade, j * Cell);
                    for (int i = 0; i < _nx; i++)
                    {
                        int c = j * _nx + i;
                        if (!float.IsNaN(depth[c]))
                        {
                            join[c] = fade * envelope[c];
                        }
                    }
                }
                return Soften(join, depth);
            }

            private float[] Soften(float[] f, float[] depth)
            {
                for (int pass = 0; pass < 2; pass++)
                {
                    var g = new float[f.Length];
                    for (int j = 0; j < _nz; j++)
                    for (int i = 0; i < _nx; i++)
                    {
                        int c = j * _nx + i;
                        if (float.IsNaN(depth[c]))
                        {
                            continue;
                        }
                        float sum = 0f;
                        int count = 0;
                        for (int dj = -1; dj <= 1; dj++)
                        for (int di = -1; di <= 1; di++)
                        {
                            int ii = i + di, jj = j + dj;
                            if (ii < 0 || jj < 0 || ii >= _nx || jj >= _nz || float.IsNaN(depth[jj * _nx + ii]))
                            {
                                continue;
                            }
                            sum += f[jj * _nx + ii];
                            count++;
                        }
                        g[c] = sum / count;
                    }
                    f = g;
                }
                return f;
            }

            /// <summary>The field at a point (bilinear over the cells), fading out with the point's depth behind the front surface.</summary>
            public float Sample(float[] field, float[] depth, Vector3 p)
            {
                float fx = (p.x + HalfWidth) / Cell - 0.5f, fz = (p.z - _bottom) / Cell - 0.5f;
                int i = Mathf.FloorToInt(fx), j = Mathf.FloorToInt(fz);
                if (i < 0 || j < 0 || i + 1 >= _nx || j + 1 >= _nz)
                {
                    return 0f;
                }
                float tx = fx - i, tz = fz - j;
                float sum = 0f, weight = 0f, front = float.MinValue;
                for (int dj = 0; dj <= 1; dj++)
                for (int di = 0; di <= 1; di++)
                {
                    int c = (j + dj) * _nx + i + di;
                    if (float.IsNaN(depth[c]))
                    {
                        continue;
                    }
                    float w = (di == 0 ? 1f - tx : tx) * (dj == 0 ? 1f - tz : tz);
                    sum += field[c] * w;
                    weight += w;
                    front = Mathf.Max(front, depth[c]);
                }
                if (weight <= 0f)
                {
                    return 0f;
                }
                return sum / weight * (1f - Smooth(NearStart, NearEnd, front + p.y));
            }
        }

        private static float Smooth(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / (edge1 - edge0));
            return t * t * (3f - 2f * t);
        }
    }
}
