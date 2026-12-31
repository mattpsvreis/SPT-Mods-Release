using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;

namespace FemReshapeEverything
{
    /// <summary>
    /// Splits the triangles over the bust into smaller ones before a mesh is reshaped, so a bigger bust comes out round
    /// instead of showing the mesh's own few vertices. New vertices sit on the original surface (the mesh looks the
    /// same unreshaped) and take the blend of their two parents' attributes; the reshape then puts them on the round
    /// shape. Edges are split by where they are, not by triangle, so triangles sharing an edge always agree and no crack
    /// opens, also across UV seams.
    /// </summary>
    internal static class BustDetail
    {
        // Edges over the bust longer than this are split in two, in up to Passes rounds.
        private const float TargetEdge = 0.02f;
        private const int Passes = 2;
        // How far from the part of the template the bust sculpt moves a vertex still counts as over the bust (layers of
        // gear sit a few centimetres off the skin).
        private const float Reach = 0.07f;
        private const int MaxAdded = 30000;
        // New vertices are rounded out toward the curve through their parents (Phong tessellation, this much of it)
        // where the surface bends gently, and not at all across hard edges.
        private const float Rounding = 0.75f;
        private const float RoundFadeStart = 0.766f; // cos 40
        private const float RoundFadeEnd = 0.5f;     // cos 60

        /// <summary>
        /// Worker thread. Splits the job's mesh in place (vertices, normals, tangents, weights, triangles) and records
        /// each new vertex's parents for Finish. Does nothing when the template has no bust or nothing needs splitting.
        /// </summary>
        public static void Apply(BuildJob job)
        {
            var points = job.Template.BustPoints;
            var subMeshes = job.SubMeshTriangles;
            if (points == null || subMeshes == null)
            {
                return;
            }
            var v = new List<Vector3>(job.Vertices);
            int original = v.Count;
            bool hasNormals = job.Normals != null && job.Normals.Length == original;
            bool hasTangents = job.Tangents != null && job.Tangents.Length == original;
            bool hasWeights = job.Weights != null && job.Weights.Length == original;
            bool perBone = job.BoneToTemplate != null && hasWeights;
            var normals = hasNormals ? new List<Vector3>(job.Normals) : null;
            var tangents = hasTangents ? new List<Vector4>(job.Tangents) : null;
            var weights = hasWeights ? new List<BoneWeight>(job.Weights) : null;
            var parentA = new List<int>();
            var parentB = new List<int>();
            // The surface's own direction at each vertex, shared by vertices at the same place so seams round alike, and
            // how far each new vertex is rounded out.
            var surface = new List<Vector3>(SurfaceNormals(job.Vertices, job.Triangles));
            var round = new List<Vector3>(new Vector3[original]);
            var near = new List<bool>(original);
            var tris = new int[subMeshes.Length][];
            Array.Copy(subMeshes, tris, subMeshes.Length);

            float reach2 = Reach * Reach, target2 = TargetEdge * TargetEdge;
            var mid = new Dictionary<long, int>(MixedLong.Instance);
            var split = new Dictionary<long, bool>(MixedLong.Instance);
            for (int pass = 0; pass < Passes; pass++)
            {
                // Which vertices are over the bust (template space).
                for (int i = near.Count; i < v.Count; i++)
                {
                    var toTemplate = perBone ? MeshBuilder.BlendBones(job.BoneToTemplate, job.ToTemplate, weights[i]) : job.ToTemplate;
                    Vector3 p = toTemplate.MultiplyPoint3x4(v[i]);
                    bool close = false;
                    foreach (var q in points)
                    {
                        if ((q - p).sqrMagnitude < reach2)
                        {
                            close = true;
                            break;
                        }
                    }
                    near.Add(close);
                }

                // Decide each edge once, by its two positions, so both sides of a UV seam split alike.
                var weld = MeshBuilder.Weld(CollectionsMarshal.AsSpan(v));
                split.Clear();
                mid.Clear();
                bool any = false;
                int added = v.Count - original;
                var next = new int[tris.Length][];
                for (int s = 0; s < tris.Length; s++)
                {
                    var t = tris[s];
                    var output = new List<int>(t.Length * 2);
                    for (int k = 0; k + 2 < t.Length; k += 3)
                    {
                        int a = t[k], b = t[k + 1], c = t[k + 2];
                        int ab = Mid(a, b), bc = Mid(b, c), ca = Mid(c, a);
                        int count = (ab >= 0 ? 1 : 0) + (bc >= 0 ? 1 : 0) + (ca >= 0 ? 1 : 0);
                        if (count == 0)
                        {
                            output.Add(a); output.Add(b); output.Add(c);
                            continue;
                        }
                        any = true;
                        if (count == 3)
                        {
                            Tri(output, a, ab, ca); Tri(output, ab, b, bc); Tri(output, ca, bc, c); Tri(output, ab, bc, ca);
                        }
                        else if (count == 1)
                        {
                            // Turned so the split edge is a-b.
                            if (bc >= 0) { Rotate(ref a, ref b, ref c); ab = bc; }
                            else if (ca >= 0) { Rotate(ref a, ref b, ref c); Rotate(ref a, ref b, ref c); ab = ca; }
                            Tri(output, a, ab, c); Tri(output, ab, b, c);
                        }
                        else
                        {
                            // Turned so the unsplit edge is c-a: split a-b and b-c, then the quad a, ab, bc, c along its shorter diagonal.
                            if (ab < 0) { Rotate(ref a, ref b, ref c); int x = bc; bc = ca; ab = x; }
                            else if (bc < 0) { Rotate(ref a, ref b, ref c); Rotate(ref a, ref b, ref c); int x = ab; ab = ca; bc = x; }
                            Tri(output, ab, b, bc);
                            if ((v[a] - v[bc]).sqrMagnitude <= (v[ab] - v[c]).sqrMagnitude)
                            {
                                Tri(output, a, ab, bc); Tri(output, a, bc, c);
                            }
                            else
                            {
                                Tri(output, a, ab, c); Tri(output, ab, bc, c);
                            }
                        }
                    }
                    next[s] = output.ToArray();
                }
                tris = next;
                if (!any || v.Count - original >= MaxAdded)
                {
                    break;
                }

                // The new vertex in the middle of edge i-j (one per pair of vertex indices, so each side of a seam keeps
                // its own UVs), or -1 when the edge stays whole.
                int Mid(int i, int j)
                {
                    long edge = weld[i] < weld[j] ? ((long)weld[i] << 32) | (uint)weld[j] : ((long)weld[j] << 32) | (uint)weld[i];
                    if (!split.TryGetValue(edge, out bool cut))
                    {
                        cut = (near[i] || near[j]) && (v[i] - v[j]).sqrMagnitude > target2 && added < MaxAdded;
                        split[edge] = cut;
                    }
                    if (!cut)
                    {
                        return -1;
                    }
                    long pair = i < j ? ((long)i << 32) | (uint)j : ((long)j << 32) | (uint)i;
                    if (mid.TryGetValue(pair, out int m))
                    {
                        return m;
                    }
                    int lo = Math.Min(i, j), hi = Math.Max(i, j);
                    m = v.Count;
                    v.Add((v[lo] + v[hi]) * 0.5f);
                    Vector3 sa = surface[lo], sb = surface[hi];
                    Vector3 ss = sa + sb;
                    surface.Add(ss.sqrMagnitude > 1e-12f ? ss.normalized : sa);
                    round.Add((round[lo] + round[hi]) * 0.5f + RoundOut(v[lo] + round[lo], v[hi] + round[hi], sa, sb));
                    if (hasNormals)
                    {
                        Vector3 nn = normals[lo] + normals[hi];
                        normals.Add(nn.sqrMagnitude > 1e-12f ? nn.normalized : normals[lo]);
                    }
                    if (hasTangents)
                    {
                        Vector3 tt = (Vector3)tangents[lo] + (Vector3)tangents[hi];
                        tt = tt.sqrMagnitude > 1e-12f ? tt.normalized : (Vector3)tangents[lo];
                        tangents.Add(new Vector4(tt.x, tt.y, tt.z, tangents[lo].w));
                    }
                    if (hasWeights)
                    {
                        weights.Add(Blend(weights[lo], weights[hi]));
                    }
                    parentA.Add(lo);
                    parentB.Add(hi);
                    added++;
                    mid[pair] = m;
                    return m;
                }
            }
            if (parentA.Count == 0)
            {
                return;
            }

            job.Vertices = v.ToArray();
            job.Normals = hasNormals ? normals.ToArray() : job.Normals;
            job.Tangents = hasTangents ? tangents.ToArray() : job.Tangents;
            job.Weights = hasWeights ? weights.ToArray() : job.Weights;
            job.SubMeshTriangles = tris;
            int total = 0;
            foreach (var t in tris)
            {
                total += t.Length;
            }
            job.Triangles = new int[total];
            total = 0;
            foreach (var t in tris)
            {
                Array.Copy(t, 0, job.Triangles, total, t.Length);
                total += t.Length;
            }
            job.SplitRound = round.ToArray();
            job.SplitFrom = original;
            job.SplitParentA = parentA.ToArray();
            job.SplitParentB = parentB.ToArray();
        }

        /// <summary>
        /// How far the middle of edge a-b moves out onto the curve that meets the surface's direction at both ends
        /// (Phong tessellation), faded out where those directions differ much (a hard edge, a fold).
        /// </summary>
        private static Vector3 RoundOut(Vector3 a, Vector3 b, Vector3 na, Vector3 nb)
        {
            float bend = Vector3.Dot(na, nb);
            float w = Mathf.Clamp01((bend - RoundFadeEnd) / (RoundFadeStart - RoundFadeEnd));
            if (w <= 0f)
            {
                return Vector3.zero;
            }
            Vector3 m = (a + b) * 0.5f;
            Vector3 onA = m - na * Vector3.Dot(m - a, na);
            Vector3 onB = m - nb * Vector3.Dot(m - b, nb);
            return ((onA + onB) * 0.5f - m) * (Rounding * w);
        }

        /// <summary>Area-weighted face directions around each vertex, summed over every vertex at the same place.</summary>
        private static Vector3[] SurfaceNormals(Vector3[] v, int[] tris)
        {
            var weld = MeshBuilder.Weld(v);
            var sum = new Vector3[v.Length];
            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                int a = tris[t], b = tris[t + 1], c = tris[t + 2];
                Vector3 f = Vector3.Cross(v[b] - v[a], v[c] - v[a]);
                sum[weld[a]] += f;
                sum[weld[b]] += f;
                sum[weld[c]] += f;
            }
            var result = new Vector3[v.Length];
            for (int i = 0; i < v.Length; i++)
            {
                result[i] = sum[weld[i]].normalized;
            }
            return result;
        }

        private static void Tri(List<int> output, int a, int b, int c)
        {
            output.Add(a); output.Add(b); output.Add(c);
        }

        private static void Rotate(ref int a, ref int b, ref int c)
        {
            int x = a; a = b; b = c; c = x;
        }

        /// <summary>Half of each, the four strongest bones kept.</summary>
        private static BoneWeight Blend(BoneWeight x, BoneWeight y)
        {
            var bones = new int[8];
            var amounts = new float[8];
            int n = 0;
            void Add(int bone, float w)
            {
                if (w <= 0f)
                {
                    return;
                }
                for (int i = 0; i < n; i++)
                {
                    if (bones[i] == bone)
                    {
                        amounts[i] += w;
                        return;
                    }
                }
                bones[n] = bone;
                amounts[n++] = w;
            }
            Add(x.boneIndex0, x.weight0 * 0.5f); Add(x.boneIndex1, x.weight1 * 0.5f); Add(x.boneIndex2, x.weight2 * 0.5f); Add(x.boneIndex3, x.weight3 * 0.5f);
            Add(y.boneIndex0, y.weight0 * 0.5f); Add(y.boneIndex1, y.weight1 * 0.5f); Add(y.boneIndex2, y.weight2 * 0.5f); Add(y.boneIndex3, y.weight3 * 0.5f);
            Array.Sort(amounts, bones, 0, n);
            Array.Reverse(amounts, 0, n);
            Array.Reverse(bones, 0, n);
            int keep = Math.Min(4, n);
            float sum = 0f;
            for (int i = 0; i < keep; i++)
            {
                sum += amounts[i];
            }
            var r = new BoneWeight();
            if (sum <= 0f)
            {
                return x;
            }
            if (keep > 0) { r.boneIndex0 = bones[0]; r.weight0 = amounts[0] / sum; }
            if (keep > 1) { r.boneIndex1 = bones[1]; r.weight1 = amounts[1] / sum; }
            if (keep > 2) { r.boneIndex2 = bones[2]; r.weight2 = amounts[2] / sum; }
            if (keep > 3) { r.boneIndex3 = bones[3]; r.weight3 = amounts[3] / sum; }
            return r;
        }

        /// <summary>
        /// Main thread: the split mesh, built from the source mesh's own attributes (every UV channel, colors, blend
        /// shapes) with the new vertices blended from their parents, and the job's split vertices and triangles.
        /// </summary>
        public static Mesh BuildMesh(BuildJob job, Mesh src)
        {
            if (src.vertexCount != job.SplitFrom)
            {
                // The source changed under the build: its attributes would not line up with the split vertices.
                throw new InvalidOperationException($"{src.name} has {src.vertexCount} vertices, the split was made from {job.SplitFrom}");
            }
            int n = job.Vertices.Length;
            var mesh = new Mesh
            {
                name = src.name,
                indexFormat = n > 65535 ? IndexFormat.UInt32 : src.indexFormat
            };
            try
            {
                Fill(job, src, mesh, n);
            }
            catch
            {
                // A half-made mesh would stay in memory with nothing pointing at it.
                UnityEngine.Object.Destroy(mesh);
                throw;
            }
            return mesh;
        }

        private static void Fill(BuildJob job, Mesh src, Mesh mesh, int n)
        {
            mesh.vertices = job.Vertices;
            if (job.Normals != null && job.Normals.Length == n)
            {
                mesh.normals = job.Normals;
            }
            if (job.Tangents != null && job.Tangents.Length == n)
            {
                mesh.tangents = job.Tangents;
            }
            if (src.HasVertexAttribute(VertexAttribute.Color))
            {
                var colors = new List<Color>(n);
                var colorBuf = new Il2CppSystem.Collections.Generic.List<Color>();
                src.GetColors(colorBuf);
                colors.AddRange(colorBuf.ToManagedList());
                Extend(job, colors, (a, b) => Color.Lerp(a, b, 0.5f));
                mesh.SetColors(colors.ToIl2CppList());
            }
            for (int ch = 0; ch < 8; ch++)
            {
                var attribute = VertexAttribute.TexCoord0 + ch;
                if (!src.HasVertexAttribute(attribute))
                {
                    continue;
                }
                var uvs = new List<Vector4>(n);
                var uvBuf = new Il2CppSystem.Collections.Generic.List<Vector4>();
                src.GetUVs(ch, uvBuf);
                uvs.AddRange(uvBuf.ToManagedList());
                Extend(job, uvs, (a, b) => (a + b) * 0.5f);
                int dim = src.GetVertexAttributeDimension(attribute);
                if (dim <= 2)
                {
                    mesh.SetUVs(ch, uvs.ConvertAll(u => (Vector2)u).ToIl2CppList());
                }
                else if (dim == 3)
                {
                    mesh.SetUVs(ch, uvs.ConvertAll(u => (Vector3)u).ToIl2CppList());
                }
                else
                {
                    mesh.SetUVs(ch, uvs.ToIl2CppList());
                }
            }
            if (job.Weights != null && job.Weights.Length == n)
            {
                mesh.boneWeights = job.Weights;
            }
            mesh.bindposes = src.bindposes;
            mesh.subMeshCount = job.SubMeshTriangles.Length;
            for (int s = 0; s < job.SubMeshTriangles.Length; s++)
            {
                mesh.SetTriangles(job.SubMeshTriangles[s], s, false);
            }
            mesh.bounds = src.bounds;

            // The mesh's own blend shapes, in the same order so their weights still match.
            int shapeCount = src.blendShapeCount;
            if (shapeCount == 0)
            {
                return;
            }
            int from = src.vertexCount;
            var dv = new Il2CppStructArray<Vector3>(from);
            var dn = new Il2CppStructArray<Vector3>(from);
            var dt = new Il2CppStructArray<Vector3>(from);
            for (int shape = 0; shape < shapeCount; shape++)
            {
                string name = src.GetBlendShapeName(shape);
                int frameCount = src.GetBlendShapeFrameCount(shape);
                for (int f = 0; f < frameCount; f++)
                {
                    src.GetBlendShapeFrameVertices(shape, f, dv, dn, dt);
                    mesh.AddBlendShapeFrame(name, src.GetBlendShapeFrameWeight(shape, f), Extended(job, dv.AsSpan()), Extended(job, dn.AsSpan()), Extended(job, dt.AsSpan()));
                }
            }
        }

        private static void Extend<T>(BuildJob job, List<T> values, Func<T, T, T> blend)
        {
            if (values.Count != job.SplitFrom)
            {
                return;
            }
            for (int k = 0; k < job.SplitParentA.Length; k++)
            {
                values.Add(blend(values[job.SplitParentA[k]], values[job.SplitParentB[k]]));
            }
        }

        private static Vector3[] Extended(BuildJob job, ReadOnlySpan<Vector3> values)
        {
            if (values.Length != job.SplitFrom)
            {
                return values.ToArray();
            }
            var result = new Vector3[values.Length + job.SplitParentA.Length];
            values.CopyTo(result);
            // Later splits may use vertices created by earlier splits.
            for (int k = 0; k < job.SplitParentA.Length; k++)
            {
                result[values.Length + k] = (result[job.SplitParentA[k]] + result[job.SplitParentB[k]]) * 0.5f;
            }
            return result;
        }
    }
}
