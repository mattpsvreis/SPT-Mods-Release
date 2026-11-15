using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace FemReshapeEverything
{
    /// <summary>
    /// One reshape template: the template surface (rest positions + triangles) and, per vertex, how far the
    /// fem shape key moves it. Any clothing vertex is reshaped by projecting it onto the nearest point of this
    /// surface and taking the displacement there.
    /// Positions are in the template's mesh space; RefBindposes let other meshes be brought into that space.
    /// </summary>
    internal sealed class FemTemplate
    {
        public string Name;
        public Dictionary<string, Matrix4x4> RefBindposes = new Dictionary<string, Matrix4x4>();
        public Vector3[] Pos;
        public Vector3[] Delta;
        public Vector3[] NormalDelta;
        // The bust sculpt on top of the fem shape (Bust slider above 50), per vertex; null when the template has none.
        public Vector3[] BustDelta;
        public Vector3[] BustNormalDelta;
        // The bust sculpt halfway (Bust slider 75), so the bust can change shape as it grows instead of only scaling;
        // null when it grows in a straight line from nothing to the full sculpt.
        public Vector3[] BustMidDelta;
        public Vector3[] BustMidNormalDelta;
        public const float BustMidStrength = 0.5f;
        public int[] Tris;
        public Vector3[] Normal;
        // The part of Delta that stops at the made shape: the game body's own fine detail that the body model smooths
        // away (Delta minus Delta smoothed over the surface). A slider past the made shape adds only the smooth rest, so
        // that detail does not come back inside out as creases. Null without a Delta.
        public Vector3[] Detail;
        // Regions.Count weights per vertex: how much of each body region the vertex belongs to.
        public float[] Region;

        // Where the helper bones for the bust and butt sit (SoftRig); null when the template has no chest or pelvis bone.
        public RigLayout Rig;
        // Hand-made helper bone weights per vertex (SoftRig.Helpers each: left and right breast, left and right buttock),
        // from a field that carries them; null when the helper weights are worked out from the reshape instead.
        public float[] Helper;
        private Vector3 _sideOrigin;
        private Vector3 _sideAxis = Vector3.right;

        // Smooth interpolation over the bust, where the template is too coarse for straight lines between its vertices:
        // per vertex, how much of it applies (0 elsewhere), a tangent frame, and each field's slope along that frame
        // (two per vertex). Null when the template has no bust sculpt.
        private float[] _smooth;
        private Vector3[] _tangent1, _tangent2;
        private Vector3[] _deltaSlope, _normalDeltaSlope, _bustDeltaSlope, _bustNormalDeltaSlope, _bustMidDeltaSlope, _bustMidNormalDeltaSlope;

        // The template points the bust sculpt moves, for finding what lies over the bust; null without a bust sculpt.
        public Vector3[] BustPoints;

        // How far clothing over the bust stands forward of the skin (ClothBridge fields); null without a bust sculpt.
        public float[][] Bridge;

        // The body models the field offers (the first is the one in Delta when loaded), each with its own fem shape.
        // Null when the field has only one.
        public string[] ShapeNames;
        public Vector3[][] ShapeDeltas;
        public Vector3[][] ShapeNormalDeltas;
        public Vector3[][] ShapeBustDeltas;
        public Vector3[][] ShapeBustNormalDeltas;
        public Vector3[][] ShapeBustMidDeltas;
        public Vector3[][] ShapeBustMidNormalDeltas;

        // Candidate template vertices whose triangles are tested for each query.
        private const int Nearest = 10;
        private float _cell;
        private Dictionary<long, List<int>> _grid;
        private List<int>[] _vertTris;
        private Scratch _mainScratch;

        /// <summary>Working buffers for queries. The template itself is read-only, so each thread brings its own.</summary>
        internal sealed class Scratch
        {
            public readonly List<int> Candidates = new List<int>(256);
            public float[] Dist = new float[256];
            public int[] Idx = new int[256];
            public int[] TriStamp;
            public int Stamp;
            // Where the last query landed, for SampleBust.
            public int Tri = -1;
            public Vector3 Bary;
        }

        /// <summary>A built copy of this template with another of its body models; it shares the arrays that stay the same.</summary>
        public FemTemplate WithShape(int shape)
        {
            var t = new FemTemplate
            {
                Name = Name, RefBindposes = RefBindposes, Pos = Pos, Tris = Tris,
                Delta = ShapeDeltas[shape], NormalDelta = ShapeNormalDeltas[shape],
                BustDelta = ShapeBustDeltas[shape], BustNormalDelta = ShapeBustNormalDeltas[shape],
                BustMidDelta = ShapeBustMidDeltas[shape], BustMidNormalDelta = ShapeBustMidNormalDeltas[shape],
                ShapeNames = ShapeNames, ShapeDeltas = ShapeDeltas, ShapeNormalDeltas = ShapeNormalDeltas,
                ShapeBustDeltas = ShapeBustDeltas, ShapeBustNormalDeltas = ShapeBustNormalDeltas,
                ShapeBustMidDeltas = ShapeBustMidDeltas, ShapeBustMidNormalDeltas = ShapeBustMidNormalDeltas,
                Helper = Helper
            };
            t.Build();
            return t;
        }

        /// <summary>
        /// A built copy with body model b mixed into body model a by amount (0 is a alone, 1 is b alone). A body model
        /// whose bust grows in a straight line counts as halfway at half its sculpt.
        /// </summary>
        public FemTemplate WithMix(int a, int b, float amount)
        {
            if (b < 0 || b == a || amount <= 0f)
            {
                return Delta == ShapeDeltas[a] ? this : WithShape(a);
            }
            if (amount >= 1f)
            {
                return Delta == ShapeDeltas[b] ? this : WithShape(b);
            }
            var t = new FemTemplate
            {
                Name = Name, RefBindposes = RefBindposes, Pos = Pos, Tris = Tris,
                Delta = Mix(ShapeDeltas[a], ShapeDeltas[b], amount),
                NormalDelta = Mix(ShapeNormalDeltas[a], ShapeNormalDeltas[b], amount),
                BustDelta = Mix(ShapeBustDeltas[a], ShapeBustDeltas[b], amount),
                BustNormalDelta = Mix(ShapeBustNormalDeltas[a], ShapeBustNormalDeltas[b], amount),
                ShapeNames = ShapeNames, ShapeDeltas = ShapeDeltas, ShapeNormalDeltas = ShapeNormalDeltas,
                ShapeBustDeltas = ShapeBustDeltas, ShapeBustNormalDeltas = ShapeBustNormalDeltas,
                ShapeBustMidDeltas = ShapeBustMidDeltas, ShapeBustMidNormalDeltas = ShapeBustMidNormalDeltas,
                Helper = Helper
            };
            if (t.BustDelta != null && (ShapeBustMidDeltas[a] != null || ShapeBustMidDeltas[b] != null))
            {
                t.BustMidDelta = Mix(MidOf(ShapeBustMidDeltas[a], ShapeBustDeltas[a]), MidOf(ShapeBustMidDeltas[b], ShapeBustDeltas[b]), amount);
                t.BustMidNormalDelta = Mix(MidOf(ShapeBustMidNormalDeltas[a], ShapeBustNormalDeltas[a]),
                                           MidOf(ShapeBustMidNormalDeltas[b], ShapeBustNormalDeltas[b]), amount);
            }
            t.Build();
            return t;
        }

        private static Vector3[] Mix(Vector3[] a, Vector3[] b, float amount)
        {
            if (a == null && b == null)
            {
                return null;
            }
            var mixed = new Vector3[(a ?? b).Length];
            for (int i = 0; i < mixed.Length; i++)
            {
                mixed[i] = (a != null ? a[i] * (1f - amount) : Vector3.zero) + (b != null ? b[i] * amount : Vector3.zero);
            }
            return mixed;
        }

        private static Vector3[] MidOf(Vector3[] mid, Vector3[] full)
        {
            if (mid != null || full == null)
            {
                return mid;
            }
            var half = new Vector3[full.Length];
            for (int i = 0; i < half.Length; i++)
            {
                half[i] = full[i] * BustMidStrength;
            }
            return half;
        }

        public Scratch NewScratch()
        {
            return new Scratch { TriStamp = new int[Tris.Length / 3] };
        }

        /// <summary>Query from the main thread.</summary>
        public bool Sample(Vector3 p, float maxDistance, out Vector3 delta, out Vector3 normalDelta, out float distance)
        {
            return Sample(_mainScratch ?? (_mainScratch = NewScratch()), p, maxDistance, out delta, out normalDelta, out distance);
        }

        public void Build()
        {
            // Grid cells about two edges wide: dense templates (hands) get small cells, so a query sees few vertices.
            double edges = 0;
            int triCount = Tris.Length / 3;
            for (int t = 0; t < triCount; t++)
            {
                edges += (Pos[Tris[t * 3]] - Pos[Tris[t * 3 + 1]]).magnitude;
            }
            _cell = Mathf.Clamp(2f * (float)(edges / Math.Max(1, triCount)), 0.006f, 0.04f);
            Detail = BuildDetail((float)(edges / Math.Max(1, triCount)));

            _grid = new Dictionary<long, List<int>>();
            for (int i = 0; i < Pos.Length; i++)
            {
                long key = Key(CellOf(Pos[i]));
                if (!_grid.TryGetValue(key, out var list))
                {
                    _grid[key] = list = new List<int>();
                }
                list.Add(i);
            }

            _vertTris = new List<int>[Pos.Length];
            for (int i = 0; i < Pos.Length; i++)
            {
                _vertTris[i] = new List<int>(6);
            }
            for (int t = 0; t < Tris.Length / 3; t++)
            {
                _vertTris[Tris[t * 3]].Add(t);
                _vertTris[Tris[t * 3 + 1]].Add(t);
                _vertTris[Tris[t * 3 + 2]].Add(t);
            }

            Normal = new Vector3[Pos.Length];
            for (int t = 0; t < triCount; t++)
            {
                int a = Tris[t * 3], b = Tris[t * 3 + 1], c = Tris[t * 3 + 2];
                Vector3 n = Vector3.Cross(Pos[b] - Pos[a], Pos[c] - Pos[a]); // area weighted
                Normal[a] += n;
                Normal[b] += n;
                Normal[c] += n;
            }
            for (int i = 0; i < Pos.Length; i++)
            {
                Normal[i] = Normal[i].normalized;
            }
            Region = Regions.Compute(this);
            BuildSmooth();
            Bridge = ClothBridge.Build(this);
            BuildSides();
            Rig = SoftRig.Layout(this);
        }

        // How far over the surface the smoothing for Detail reaches, about this far either way.
        private const float DetailReach = 0.08f;

        private Vector3[] BuildDetail(float edge)
        {
            int n = Pos.Length;
            if (Delta == null || Delta.Length != n || edge <= 0f)
            {
                return null;
            }
            // Points split at one spot (UV seams) are one point: the same place on the game body and on the made shape.
            var group = new int[n];
            var seen = new Dictionary<(long, long), int>();
            int groups = 0;
            for (int i = 0; i < n; i++)
            {
                var key = (Key(Tenth(Pos[i])), Key(Tenth(Pos[i] + Delta[i])));
                if (!seen.TryGetValue(key, out int g))
                {
                    seen[key] = g = groups++;
                }
                group[i] = g;
            }
            var near = new List<int>[groups];
            for (int g = 0; g < groups; g++)
            {
                near[g] = new List<int>(6);
            }
            var uses = new Dictionary<long, int>();
            for (int t = 0; t + 2 < Tris.Length; t += 3)
            {
                for (int e = 0; e < 3; e++)
                {
                    int a = group[Tris[t + e]], b = group[Tris[t + (e + 1) % 3]];
                    if (a == b)
                    {
                        continue;
                    }
                    long edgeKey = a < b ? (long)a * groups + b : (long)b * groups + a;
                    uses.TryGetValue(edgeKey, out int c);
                    uses[edgeKey] = c + 1;
                    if (!near[a].Contains(b))
                    {
                        near[a].Add(b);
                        near[b].Add(a);
                    }
                }
            }
            // Open edges (neck, wrists, ankles, where the head and hands join) keep their whole move.
            var held = new bool[groups];
            foreach (var kv in uses)
            {
                if (kv.Value == 1)
                {
                    held[kv.Key / groups] = true;
                    held[kv.Key % groups] = true;
                }
            }
            var smooth = new Vector3[groups];
            var count = new int[groups];
            for (int i = 0; i < n; i++)
            {
                smooth[group[i]] += Delta[i];
                count[group[i]]++;
            }
            for (int g = 0; g < groups; g++)
            {
                smooth[g] /= count[g];
            }
            int steps = Mathf.Clamp(Mathf.RoundToInt(2f * (DetailReach / edge) * (DetailReach / edge)), 4, 400);
            var next = new Vector3[groups];
            for (int s = 0; s < steps; s++)
            {
                for (int g = 0; g < groups; g++)
                {
                    var list = near[g];
                    if (held[g] || list.Count == 0)
                    {
                        next[g] = smooth[g];
                        continue;
                    }
                    Vector3 sum = Vector3.zero;
                    for (int k = 0; k < list.Count; k++)
                    {
                        sum += smooth[list[k]];
                    }
                    next[g] = 0.5f * smooth[g] + 0.5f * sum / list.Count;
                }
                var swap = smooth;
                smooth = next;
                next = swap;
            }
            var detail = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                detail[i] = Delta[i] - smooth[group[i]];
            }
            return detail;
        }

        private static Vector3Int Tenth(Vector3 p)
        {
            return new Vector3Int(Mathf.RoundToInt(p.x * 10000f), Mathf.RoundToInt(p.y * 10000f), Mathf.RoundToInt(p.z * 10000f));
        }

        /// <summary>Detail at the point the last Sample with this scratch found (zero without it).</summary>
        public Vector3 SampleDetail(Scratch scratch)
        {
            if (Detail == null || scratch.Tri < 0)
            {
                return Vector3.zero;
            }
            int t = scratch.Tri;
            return Detail[Tris[t * 3]] * scratch.Bary.x + Detail[Tris[t * 3 + 1]] * scratch.Bary.y + Detail[Tris[t * 3 + 2]] * scratch.Bary.z;
        }

        /// <summary>A ClothBridge field where a query landed (a template triangle and the point's weights in it).</summary>
        /// <summary>Helper bone h's hand-made weight at a point on triangle tri (0 without them).</summary>
        public float HelperAt(int h, int tri, Vector3 bary)
        {
            if (Helper == null || tri < 0 || tri * 3 + 2 >= Tris.Length)
            {
                return 0f; // also a triangle from a cached result that does not fit this template
            }
            const int k = SoftRig.Helpers;
            return Helper[Tris[tri * 3] * k + h] * bary.x + Helper[Tris[tri * 3 + 1] * k + h] * bary.y
                 + Helper[Tris[tri * 3 + 2] * k + h] * bary.z;
        }

        public float BridgeAt(int field, int tri, Vector3 bary)
        {
            var f = Bridge[field];
            if (tri < 0 || tri * 3 + 2 >= Tris.Length)
            {
                return 0f;
            }
            return f[Tris[tri * 3]] * bary.x + f[Tris[tri * 3 + 1]] * bary.y + f[Tris[tri * 3 + 2]] * bary.z;
        }

        /// <summary>
        /// Slopes of the fields at each bust vertex, fitted to its neighbours, for Interpolate. Half bust or more is
        /// fully smooth; it fades out from there to the body around it.
        /// </summary>
        private void BuildSmooth()
        {
            _smooth = null;
            BustPoints = null;
            if (BustDelta == null)
            {
                return;
            }
            int n = Pos.Length;
            float most = 0f;
            foreach (var d in BustDelta)
            {
                most = Mathf.Max(most, d.magnitude);
            }
            var points = new List<Vector3>();
            for (int i = 0; i < n && most > 1e-5f; i++)
            {
                if (BustDelta[i].magnitude > 0.03f * most)
                {
                    points.Add(Pos[i]);
                }
            }
            BustPoints = points.Count > 0 ? points.ToArray() : null;
            var smooth = new float[n];
            _tangent1 = new Vector3[n];
            _tangent2 = new Vector3[n];
            var fields = BustMidDelta != null
                ? new[] { Delta, NormalDelta, BustDelta, BustNormalDelta, BustMidDelta, BustMidNormalDelta }
                : new[] { Delta, NormalDelta, BustDelta, BustNormalDelta };
            var slopes = new Vector3[fields.Length][];
            for (int f = 0; f < fields.Length; f++)
            {
                slopes[f] = new Vector3[n * 2];
            }
            var ring = new List<int>(12);
            var along1 = new Vector3[fields.Length];
            var along2 = new Vector3[fields.Length];
            bool any = false;
            for (int i = 0; i < n; i++)
            {
                float s = Mathf.Clamp01(Region[i * Regions.Count + Regions.Bust] / 0.5f);
                s = s * s * (3f - 2f * s);
                if (s <= 0f)
                {
                    continue;
                }
                Vector3 normal = Normal[i];
                Vector3 t1 = Vector3.Cross(normal, Mathf.Abs(normal.x) < 0.9f ? Vector3.right : Vector3.up).normalized;
                Vector3 t2 = Vector3.Cross(normal, t1);
                ring.Clear();
                foreach (int t in _vertTris[i])
                {
                    for (int k = 0; k < 3; k++)
                    {
                        int j = Tris[t * 3 + k];
                        if (j != i && !ring.Contains(j))
                        {
                            ring.Add(j);
                        }
                    }
                }
                // Least squares: the slope that best explains the change to each neighbour.
                float aa = 0f, ab = 0f, bb = 0f;
                for (int f = 0; f < fields.Length; f++)
                {
                    along1[f] = along2[f] = Vector3.zero;
                }
                foreach (int j in ring)
                {
                    Vector3 e = Pos[j] - Pos[i];
                    float a = Vector3.Dot(e, t1), b = Vector3.Dot(e, t2);
                    aa += a * a;
                    ab += a * b;
                    bb += b * b;
                    for (int f = 0; f < fields.Length; f++)
                    {
                        Vector3 change = fields[f][j] - fields[f][i];
                        along1[f] += change * a;
                        along2[f] += change * b;
                    }
                }
                float det = aa * bb - ab * ab;
                if (ring.Count < 3 || det <= 1e-6f * (aa + bb) * (aa + bb))
                {
                    continue;
                }
                for (int f = 0; f < fields.Length; f++)
                {
                    slopes[f][i * 2] = (along1[f] * bb - along2[f] * ab) / det;
                    slopes[f][i * 2 + 1] = (along2[f] * aa - along1[f] * ab) / det;
                }
                _tangent1[i] = t1;
                _tangent2[i] = t2;
                smooth[i] = s;
                any = true;
            }
            if (!any)
            {
                return;
            }
            _smooth = smooth;
            _deltaSlope = slopes[0];
            _normalDeltaSlope = slopes[1];
            _bustDeltaSlope = slopes[2];
            _bustNormalDeltaSlope = slopes[3];
            _bustMidDeltaSlope = fields.Length > 4 ? slopes[4] : null;
            _bustMidNormalDeltaSlope = fields.Length > 4 ? slopes[5] : null;
        }

        /// <summary>
        /// A field at a point of a triangle. Over the bust it follows a cubic patch through the corners' values and
        /// slopes instead of a flat blend, so a mesh much finer than the template comes out round instead of showing the
        /// template's triangles. Along an edge the patch depends on that edge's two corners only, so neighbouring
        /// triangles meet without a seam, and it is the flat blend wherever no corner is smoothed.
        /// </summary>
        private Vector3 Interpolate(Vector3[] f, Vector3[] slope, int tri, Vector3 bary)
        {
            int i0 = Tris[tri * 3], i1 = Tris[tri * 3 + 1], i2 = Tris[tri * 3 + 2];
            if (_smooth == null || _smooth[i0] + _smooth[i1] + _smooth[i2] <= 0f)
            {
                return f[i0] * bary.x + f[i1] * bary.y + f[i2] * bary.z;
            }
            // Cubic Bezier triangle: the corners, two points on each edge, and the middle (as in PN triangles).
            Vector3 e01 = EdgePoint(f, slope, i0, i1), e10 = EdgePoint(f, slope, i1, i0);
            Vector3 e12 = EdgePoint(f, slope, i1, i2), e21 = EdgePoint(f, slope, i2, i1);
            Vector3 e20 = EdgePoint(f, slope, i2, i0), e02 = EdgePoint(f, slope, i0, i2);
            Vector3 edges = (e01 + e10 + e12 + e21 + e20 + e02) / 6f;
            Vector3 middle = edges + (edges - (f[i0] + f[i1] + f[i2]) / 3f) * 0.5f;
            float u = bary.x, v = bary.y, w = bary.z;
            return f[i0] * (u * u * u) + f[i1] * (v * v * v) + f[i2] * (w * w * w)
                 + (e01 * (u * u * v) + e10 * (u * v * v) + e12 * (v * v * w) + e21 * (v * w * w) + e20 * (w * w * u) + e02 * (w * u * u)) * 3f
                 + middle * (6f * u * v * w);
        }

        /// <summary>
        /// The patch's point a third of the way along the edge from corner a to b: on the straight line, turned toward
        /// the field's slope at a as far as a is smoothed.
        /// </summary>
        private Vector3 EdgePoint(Vector3[] f, Vector3[] slope, int a, int b)
        {
            Vector3 straight = f[b] - f[a];
            float s = _smooth[a];
            if (s <= 0f)
            {
                return f[a] + straight / 3f;
            }
            Vector3 e = Pos[b] - Pos[a];
            Vector3 sloped = slope[a * 2] * Vector3.Dot(e, _tangent1[a]) + slope[a * 2 + 1] * Vector3.Dot(e, _tangent2[a]);
            return f[a] + Vector3.LerpUnclamped(straight, sloped, s) / 3f;
        }

        /// <summary>
        /// How much of a point goes with the right breast (the side of the right collarbone), the rest going with the
        /// left. Blended across the middle, so anything spanning it (a rig's front) bends instead of tearing apart.
        /// </summary>
        public float RightShare(Vector3 p)
        {
            float t = Mathf.Clamp01((Vector3.Dot(p - _sideOrigin, _sideAxis) + 0.03f) / 0.06f);
            return t * t * (3f - 2f * t);
        }

        /// <summary>The template's middle and its left-to-right axis, from the collarbones.</summary>
        private void BuildSides()
        {
            if (RefBindposes.TryGetValue("Base HumanLCollarbone", out var leftBind) && RefBindposes.TryGetValue("Base HumanRCollarbone", out var rightBind))
            {
                Vector3 l = SoftRig.Inverse(leftBind).MultiplyPoint3x4(Vector3.zero), r = SoftRig.Inverse(rightBind).MultiplyPoint3x4(Vector3.zero);
                _sideOrigin = (l + r) * 0.5f;
                _sideAxis = (r - l).normalized;
            }
        }

        /// <summary>Displacement and normal change at the template surface point nearest to p.</summary>
        public bool Sample(Scratch scratch, Vector3 p, float maxDistance, out Vector3 delta, out Vector3 normalDelta, out float distance)
        {
            return Sample(scratch, p, maxDistance, out delta, out normalDelta, out distance, null, out _, out _);
        }

        /// <summary>
        /// As above, and fills regions (Regions.Count long, if given) with the body region weights there, and gives the
        /// nearest surface point and its normal.
        /// </summary>
        public bool Sample(Scratch scratch, Vector3 p, float maxDistance, out Vector3 delta, out Vector3 normalDelta, out float distance,
                           float[] regions, out Vector3 point, out Vector3 normal)
        {
            delta = normalDelta = point = normal = Vector3.zero;
            distance = float.MaxValue;
            scratch.Tri = -1;

            // Gather template vertices from growing shells of grid cells until there are enough candidates.
            Vector3Int c = CellOf(p);
            int maxRing = Mathf.CeilToInt(maxDistance / _cell) + 1;
            var candidates = scratch.Candidates;
            candidates.Clear();
            // Always include the first shell around the cell, so a closer surface just across a cell border is seen.
            for (int ring = 0; ring <= maxRing && (candidates.Count < Nearest || ring < 2); ring++)
            {
                // Only the cells on the shell's surface: the inside was gathered by the smaller rings.
                for (int x = -ring; x <= ring; x++)
                for (int y = -ring; y <= ring; y++)
                {
                    bool side = x == -ring || x == ring || y == -ring || y == ring;
                    for (int z = -ring; z <= ring; z += side || ring == 0 ? 1 : 2 * ring)
                    {
                        if (_grid.TryGetValue(Key(new Vector3Int(c.x + x, c.y + y, c.z + z)), out var list))
                        {
                            candidates.AddRange(list);
                        }
                    }
                }
            }
            int n = candidates.Count;
            if (n == 0)
            {
                return false;
            }

            // Keep only the nearest few vertices; their triangles contain the nearest surface point.
            if (scratch.Dist.Length < n)
            {
                scratch.Dist = new float[n * 2];
                scratch.Idx = new int[n * 2];
            }
            var candDist = scratch.Dist;
            var candIdx = scratch.Idx;
            for (int i = 0; i < n; i++)
            {
                candIdx[i] = candidates[i];
                candDist[i] = (Pos[candidates[i]] - p).sqrMagnitude;
            }
            if (n > Nearest)
            {
                Array.Sort(candDist, candIdx, 0, n);
                n = Nearest;
            }

            int stamp = ++scratch.Stamp;
            var triStamp = scratch.TriStamp;
            float best = float.MaxValue;
            int bestTri = -1;
            Vector3 bestBary = Vector3.zero;
            for (int k = 0; k < n; k++)
            {
                foreach (int t in _vertTris[candIdx[k]])
                {
                    if (triStamp[t] == stamp)
                    {
                        continue;
                    }
                    triStamp[t] = stamp;
                    Vector3 a = Pos[Tris[t * 3]], b = Pos[Tris[t * 3 + 1]], cc = Pos[Tris[t * 3 + 2]];
                    Vector3 bary = ClosestBary(p, a, b, cc);
                    Vector3 q = a * bary.x + b * bary.y + cc * bary.z;
                    float d = (p - q).sqrMagnitude;
                    if (d < best)
                    {
                        best = d;
                        bestTri = t;
                        bestBary = bary;
                    }
                }
            }
            if (bestTri < 0)
            {
                return false;
            }

            scratch.Tri = bestTri;
            scratch.Bary = bestBary;
            int i0 = Tris[bestTri * 3], i1 = Tris[bestTri * 3 + 1], i2 = Tris[bestTri * 3 + 2];
            delta = Interpolate(Delta, _deltaSlope, bestTri, bestBary);
            normalDelta = Interpolate(NormalDelta, _normalDeltaSlope, bestTri, bestBary);
            distance = Mathf.Sqrt(best);
            point = Pos[i0] * bestBary.x + Pos[i1] * bestBary.y + Pos[i2] * bestBary.z;
            normal = (Normal[i0] * bestBary.x + Normal[i1] * bestBary.y + Normal[i2] * bestBary.z).normalized;
            if (regions != null)
            {
                for (int r = 0; r < Regions.Count; r++)
                {
                    regions[r] = Region[i0 * Regions.Count + r] * bestBary.x + Region[i1 * Regions.Count + r] * bestBary.y
                               + Region[i2 * Regions.Count + r] * bestBary.z;
                }
            }
            return true;
        }

        /// <summary>The bust sculpt's displacement and normal change at the point the last Sample with this scratch found.</summary>
        public bool SampleBust(Scratch scratch, out Vector3 delta, out Vector3 normalDelta)
        {
            delta = normalDelta = Vector3.zero;
            if (BustDelta == null || scratch.Tri < 0)
            {
                return false;
            }
            delta = Interpolate(BustDelta, _bustDeltaSlope, scratch.Tri, scratch.Bary);
            normalDelta = Interpolate(BustNormalDelta, _bustNormalDeltaSlope, scratch.Tri, scratch.Bary);
            return true;
        }

        /// <summary>The same for the halfway bust sculpt; false when the template has none.</summary>
        public bool SampleBustMid(Scratch scratch, out Vector3 delta, out Vector3 normalDelta)
        {
            delta = normalDelta = Vector3.zero;
            if (BustMidDelta == null || scratch.Tri < 0)
            {
                return false;
            }
            delta = Interpolate(BustMidDelta, _bustMidDeltaSlope, scratch.Tri, scratch.Bary);
            normalDelta = Interpolate(BustMidNormalDelta, _bustMidNormalDeltaSlope, scratch.Tri, scratch.Bary);
            return true;
        }

        // Real-Time Collision Detection (Ericson), closest point on triangle, returned as barycentric weights.
        private static Vector3 ClosestBary(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 ab = b - a, ac = c - a, ap = p - a;
            float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0f && d2 <= 0f) return new Vector3(1, 0, 0);
            Vector3 bp = p - b;
            float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0f && d4 <= d3) return new Vector3(0, 1, 0);
            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0f && d1 >= 0f && d3 <= 0f) { float v = d1 / (d1 - d3); return new Vector3(1 - v, v, 0); }
            Vector3 cp = p - c;
            float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0f && d5 <= d6) return new Vector3(0, 0, 1);
            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0f && d2 >= 0f && d6 <= 0f) { float w = d2 / (d2 - d6); return new Vector3(1 - w, 0, w); }
            float va = d3 * d6 - d5 * d4;
            if (va <= 0f && (d4 - d3) >= 0f && (d5 - d6) >= 0f) { float w = (d4 - d3) / ((d4 - d3) + (d5 - d6)); return new Vector3(0, 1 - w, w); }
            float den = 1f / (va + vb + vc);
            float vv = vb * den, ww = vc * den;
            return new Vector3(1 - vv - ww, vv, ww);
        }

        private Vector3Int CellOf(Vector3 p)
        {
            return new Vector3Int(Mathf.FloorToInt(p.x / _cell), Mathf.FloorToInt(p.y / _cell), Mathf.FloorToInt(p.z / _cell));
        }

        private static long Key(Vector3Int c)
        {
            return ((long)(c.x & 0x1FFFFF) << 42) | ((long)(c.y & 0x1FFFFF) << 21) | (long)(c.z & 0x1FFFFF);
        }
    }

    /// <summary>Reads assets/fem_field.bin (written by tools/pack_field.py).</summary>
    internal static class FemField
    {
        /// <summary>Hash of the loaded field file; reshape results cached on disk are only valid for the same field.</summary>
        public static ulong FileHash;

        public static Dictionary<string, FemTemplate> Load(string path)
        {
            var result = new Dictionary<string, FemTemplate>();
            var bytes = File.ReadAllBytes(path);
            FileHash = FemCache.Hash(bytes);
            using (var r = new BinaryReader(new MemoryStream(bytes)))
            {
                if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "FEMF")
                {
                    throw new InvalidDataException("not a fem field file");
                }
                int version = r.ReadInt32();
                if (version < 2 || version > 5)
                {
                    throw new InvalidDataException($"unsupported fem field version {version}");
                }
                int sets = r.ReadInt32();
                for (int s = 0; s < sets; s++)
                {
                    var t = new FemTemplate { Name = ReadString(r) };
                    int bones = r.ReadInt32();
                    for (int b = 0; b < bones; b++)
                    {
                        string name = ReadString(r);
                        var m = new Matrix4x4();
                        for (int row = 0; row < 4; row++)
                        for (int col = 0; col < 4; col++)
                        {
                            m[row, col] = r.ReadSingle();
                        }
                        t.RefBindposes[name] = m;
                    }
                    int n = r.ReadInt32();
                    if (n < 0)
                    {
                        throw new InvalidDataException($"{t.Name} has {n} vertices");
                    }
                    t.Pos = ReadVectors(r, n);
                    t.Delta = ReadVectors(r, n);
                    t.NormalDelta = ReadVectors(r, n);
                    int tris = r.ReadInt32();
                    if (tris < 0)
                    {
                        throw new InvalidDataException($"{t.Name} has {tris} triangles");
                    }
                    t.Tris = new int[tris * 3];
                    for (int i = 0; i < t.Tris.Length; i++)
                    {
                        int index = r.ReadInt32();
                        if (index < 0 || index >= n)
                        {
                            throw new InvalidDataException($"a triangle of {t.Name} names vertex {index} of {n}");
                        }
                        t.Tris[i] = index;
                    }
                    int bust = r.ReadInt32();
                    if (bust == n)
                    {
                        t.BustDelta = ReadVectors(r, n);
                        t.BustNormalDelta = ReadVectors(r, n);
                    }
                    else if (bust != 0)
                    {
                        throw new InvalidDataException($"bust sculpt of {t.Name} has {bust} vertices, the template {n}");
                    }
                    if (version >= 4)
                    {
                        ReadBustMid(r, n, t.Name, t.BustDelta, out t.BustMidDelta, out t.BustMidNormalDelta);
                    }
                    if (version >= 3)
                    {
                        // The loaded shape's name, then the other body models.
                        string first = ReadString(r);
                        int shapes = r.ReadInt32();
                        if (shapes > 0)
                        {
                            t.ShapeNames = new string[shapes + 1];
                            t.ShapeDeltas = new Vector3[shapes + 1][];
                            t.ShapeNormalDeltas = new Vector3[shapes + 1][];
                            t.ShapeBustDeltas = new Vector3[shapes + 1][];
                            t.ShapeBustNormalDeltas = new Vector3[shapes + 1][];
                            t.ShapeBustMidDeltas = new Vector3[shapes + 1][];
                            t.ShapeBustMidNormalDeltas = new Vector3[shapes + 1][];
                            t.ShapeNames[0] = first;
                            t.ShapeDeltas[0] = t.Delta;
                            t.ShapeNormalDeltas[0] = t.NormalDelta;
                            t.ShapeBustDeltas[0] = t.BustDelta;
                            t.ShapeBustNormalDeltas[0] = t.BustNormalDelta;
                            t.ShapeBustMidDeltas[0] = t.BustMidDelta;
                            t.ShapeBustMidNormalDeltas[0] = t.BustMidNormalDelta;
                            for (int k = 1; k <= shapes; k++)
                            {
                                t.ShapeNames[k] = ReadString(r);
                                t.ShapeDeltas[k] = ReadVectors(r, n);
                                t.ShapeNormalDeltas[k] = ReadVectors(r, n);
                                // A body model's own bust sculpt, or none to keep the first one's.
                                int shapeBust = r.ReadInt32();
                                if (shapeBust == n)
                                {
                                    t.ShapeBustDeltas[k] = ReadVectors(r, n);
                                    t.ShapeBustNormalDeltas[k] = ReadVectors(r, n);
                                }
                                else if (shapeBust != 0)
                                {
                                    throw new InvalidDataException($"bust sculpt of body model {t.ShapeNames[k]} has {shapeBust} vertices, the template {n}");
                                }
                                else
                                {
                                    t.ShapeBustDeltas[k] = t.BustDelta;
                                    t.ShapeBustNormalDeltas[k] = t.BustNormalDelta;
                                }
                                // A halfway sculpt goes with the bust sculpt it was made for: the first one's goes with
                                // the first one's bust, and an own bust without its own halfway sculpt grows straight.
                                t.ShapeBustMidDeltas[k] = shapeBust == n ? null : t.BustMidDelta;
                                t.ShapeBustMidNormalDeltas[k] = shapeBust == n ? null : t.BustMidNormalDelta;
                                if (version >= 4)
                                {
                                    ReadBustMid(r, n, t.ShapeNames[k], t.ShapeBustDeltas[k], out var mid, out var midNormal);
                                    if (mid != null)
                                    {
                                        t.ShapeBustMidDeltas[k] = mid;
                                        t.ShapeBustMidNormalDeltas[k] = midNormal;
                                    }
                                }
                            }
                        }
                    }
                    if (version >= 5)
                    {
                        // Hand-made helper bone weights, or none (0 vertices).
                        int helpers = r.ReadInt32();
                        if (helpers == n)
                        {
                            t.Helper = new float[n * SoftRig.Helpers];
                            for (int i = 0; i < t.Helper.Length; i++)
                            {
                                float w = r.ReadSingle();
                                t.Helper[i] = float.IsNaN(w) ? 0f : Mathf.Clamp01(w);
                            }
                        }
                        else if (helpers != 0)
                        {
                            throw new InvalidDataException($"helper weights of {t.Name} have {helpers} vertices, the template {n}");
                        }
                    }
                    t.Build();
                    result[t.Name] = t;
                }
            }
            return result;
        }

        /// <summary>A halfway bust sculpt (0 vertices for none). Without a full bust sculpt it is not used.</summary>
        private static void ReadBustMid(BinaryReader r, int n, string name, Vector3[] bust, out Vector3[] mid, out Vector3[] midNormal)
        {
            mid = midNormal = null;
            int count = r.ReadInt32();
            if (count == n)
            {
                mid = ReadVectors(r, n);
                midNormal = ReadVectors(r, n);
            }
            else if (count != 0)
            {
                throw new InvalidDataException($"halfway bust sculpt of {name} has {count} vertices, the template {n}");
            }
            if (bust == null)
            {
                mid = midNormal = null;
            }
        }

        private static string ReadString(BinaryReader r)
        {
            return Encoding.UTF8.GetString(r.ReadBytes(r.ReadInt32()));
        }

        private static Vector3[] ReadVectors(BinaryReader r, int n)
        {
            var v = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                v[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            }
            return v;
        }
    }
}
