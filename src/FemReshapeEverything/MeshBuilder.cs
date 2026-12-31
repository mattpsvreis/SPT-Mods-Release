using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FemReshapeEverything
{
    /// <summary>
    /// A small part bound to a single bone (watch, buckle, patch). It is moved and scaled as a whole instead of
    /// being bent, so it keeps its shape. Positions are in the mesh's bind space; at intensity 1 a point v of the
    /// part goes to TargetCenter + Scale * (v - Center).
    /// </summary>
    internal sealed class RigidPart
    {
        public int Bone;
        public Matrix4x4 Bind;
        public Matrix4x4 BindInverse;
        public Vector3 Center;
        public Vector3 TargetCenter;
        public float Scale;
        public Bounds Bounds;
        public int Region; // the body region whose slider moves it

        public Vector3 Apply(Vector3 v)
        {
            return TargetCenter + Scale * (v - Center);
        }
    }

    internal sealed class FemMesh
    {
        public Mesh Original;
        public Mesh Mesh;
        public float LastUsed; // realtimeSinceStartup when a tracked renderer last showed it (Reshaper.PruneMeshes)
        public int[] ShapeIndex; // per MeshBuilder shape (each body region, the added bust, the bust looks); -1 if the mesh has none
        // Skinned to the bust and butt helper bones (SoftRig), which come after the mesh's own bones.
        public bool Rigged;
        public int BoneCount; // the mesh's own bones, without the helpers
        public bool Hands;
        public bool Gear;
        // Whether the mesh is bare skin by its names (Plugin.IsBareSkin), as of Plugin.BareSkinVersion.
        public bool BareSkin;
        public int BareSkinVersion = -1;
        public Matrix4x4[] Bindposes;
        public List<RigidPart> RigidParts = new List<RigidPart>();

        // Kept to reshape points that are not part of the mesh (the watch hands).
        public FemTemplate Template;
        public Matrix4x4 ToTemplate;
        public Matrix4x4 FromTemplate;
        public float FadeStart;
        public float FadeEnd;

        /// <summary>Displacement of a point in this mesh's bind space at intensity 1, as the mesh itself gets it.</summary>
        public bool SampleDelta(Vector3 m, out Vector3 delta)
        {
            delta = Vector3.zero;
            if (!Template.Sample(ToTemplate.MultiplyPoint3x4(m), FadeEnd, out var d, out _, out float distance))
            {
                return false;
            }
            float t = Mathf.Clamp01((distance - FadeStart) / (FadeEnd - FadeStart));
            delta = FromTemplate.MultiplyVector(d) * (1f - t * t * (3f - 2f * t));
            return true;
        }
    }

    /// <summary>
    /// One mesh to reshape. The main thread fills the request and prepares the input (Unity calls), a worker computes
    /// the displacements (plain math, or a disk cache hit), and the main thread finishes the mesh.
    /// </summary>
    internal sealed class BuildJob
    {
        // Progress, for the log: the step the background thread is in and since when (Stopwatch ms).
        public volatile string Stage = "waiting";
        public long StageAt;
        public readonly Stopwatch Clock = Stopwatch.StartNew();
        // Step is called between the build's stages, so a cancelled build stops at the next one; Mark never stops it.
        public void Step(string stage) { if (Cancelled) throw new OperationCanceledException(); Mark(stage); }
        public void Mark(string stage) { Stage = stage; StageAt = Clock.ElapsedMilliseconds; }
        // Set when the build's result is no longer wanted (a rebuild with new settings): the worker stops early.
        public volatile bool Cancelled;
        public string Progress => $"{Stage} for {(Clock.ElapsedMilliseconds - StageAt) / 1000f:0.0} s, {Clock.ElapsedMilliseconds / 1000f:0.0} s since requested";

        // Request
        public Mesh Original;
        public string Name;
        public string[] BoneNames;
        public bool[] HeadBone;
        public volatile bool CreateMesh; // false: only fill the disk cache (prewarm)
        public bool CaughtUp; // the stages a prewarm skipped were run on a worker after it was wanted for a mesh
        public bool Gear; // armor, rigs, backpacks: worn over the clothing
        public bool Started;
        public int Generation;

        // Prepared on the main thread
        public Mesh Source;
        public Vector3[] Vertices;
        public Vector3[] Normals;
        public Vector4[] Tangents;
        public int[] Triangles;
        public BoneWeight[] Weights;
        public Matrix4x4[] Bindposes;
        public Matrix4x4[] BindInverses;
        // Per bone: mesh space -> template space through that bone. Null when every shared bone agrees (vanilla).
        public Matrix4x4[] BoneToTemplate;
        public bool Hands;
        public string TemplateName;
        public FemTemplate Template;
        public Matrix4x4 ToTemplate;
        public Matrix4x4 FromTemplate;
        public float FadeStart;
        public float FadeEnd;
        public float RigidSize;
        // Each region's blend shape frame (deltas, normals, tangents), made on the build thread for a mesh being worn;
        // null where the region moves nothing.
        public Vector3[][] Frames, FrameNormals, FrameTangents;
        public string CachePath;
        // Per submesh, for splitting the bust's triangles; null when they are not split.
        public int[][] SubMeshTriangles;

        // Computed by the worker
        public Vector3[] Deltas;
        public Vector3[] NormalDeltas;
        public Vector3[] TangentDeltas; // null when the mesh has no tangents
        public byte[] Regions; // Regions.Count weights per vertex, 0-255
        public Vector3[] BustDeltas;
        public Vector3[] BustNormals;
        public Vector3[] BustTangents;
        // The halfway bust sculpt, null when the template has none.
        public Vector3[] BustMidDeltas;
        public Vector3[] BustMidNormals;
        public Vector3[] BustMidTangents;
        // The part of the reshape that stops at the made shape (FemTemplate.Detail); null when the template has none.
        public Vector3[] DetailDeltas;
        public Vector3[] DetailNormals;
        public Vector3[] DetailTangents;
        // Each region's frame past the made shape, where only the smooth rest of the reshape keeps growing; null where
        // there is no detail.
        public Vector3[][] FarFrames, FarNormals, FarTangents;
        // The bust looks (MeshBuilder.LookShape order), made after the rest; null when the mesh has nothing on the bust,
        // an entry null when that look moves nothing.
        public Vector3[][] LookDeltas;
        public Vector3[][] LookNormals;
        public Vector3[][] LookTangents;
        public bool LooksMade;
        // The skin weights and bind poses with the helper bones added (SoftRig.Skin); null when the mesh gets none.
        public BoneWeight[] RigWeights;
        public Matrix4x4[] RigBindposes;
        public Vector2Int RigCounts; // vertices on the bust and on the butt helpers
        // Where each vertex landed on the template (triangle, -1 for none, and its weights there) and how much of the
        // reshape it takes, so fields can be read again for cached results.
        public int[] SampleTri;
        public Vector3[] SampleBary;
        public float[] SampleFade;
        public List<RigidPart> Parts;
        // When the bust's triangles were split: the vertex count before, and the two vertices each added one sits between.
        public int SplitFrom;
        // Per vertex, how far the split rounds it out at full reshape (zero for the mesh's own vertices).
        public Vector3[] SplitRound;
        public int[] SplitParentA;
        public int[] SplitParentB;
        public bool FromCache;
        public long Ms;
        public Exception Error;

        // Finishing on the main thread (MeshBuilder.FinishStep), a few frames at a time.
        public List<ShapeUpload> Uploads; // made on the worker, in the order they are added
        public int UploadNext;
        public Mesh Made;
        public int[] ShapeIndex;
        public double FinishMs;
        public int FinishFrames;
        public float DeltaMean, DeltaMax;
    }

    /// <summary>One blend shape frame waiting to be added to the new mesh, and which shape slot it fills.</summary>
    /// <summary>One sampling thread's own working memory.</summary>
    internal sealed class SampleLocal
    {
        public FemTemplate.Scratch Scratch;
        public float[] Rw;
    }

    internal sealed class ShapeUpload
    {
        public readonly string Name;
        public readonly float Weight;
        public readonly Vector3[] Vertices, Normals, Tangents;
        public readonly int Slot;

        public ShapeUpload(string name, float weight, Vector3[] vertices, Vector3[] normals, Vector3[] tangents, int slot)
        {
            Name = name;
            Weight = weight;
            Vertices = vertices;
            Normals = normals;
            Tangents = tangents;
            Slot = slot;
        }
    }

    /// <summary>Builds the reshaped copy of a clothing mesh, with the reshape stored as one blend shape.</summary>
    internal static class MeshBuilder
    {
        public const string ShapeName = "FemReshapeEverything";

        // One blend shape per body region, then one for the bust sculpt, then the bust looks.
        public const int BustShape = Regions.Count;

        // Bust looks: blend shapes that change the bust's shape instead of its size, for keeping the bust inside the
        // torso's sides (contain), cloth spanning the cleavage (bridge), falling from the bust (hang) and closing over it like a
        // loose shirt (join). Each is made
        // twice, from the made shape's bust (Bust slider up to 50) and from the added bust, so it can follow both parts of
        // the bust slider exactly. Lift, spacing, projection and the press under gear are helper bone poses (SoftRig).
        public const int LookContain = 0, LookBridge = 1, LookHang = 2, LookJoin = 3, Looks = 4;
        private static readonly string[] LookKeys = { "Contain", "Bridge", "Hang", "Join" };
        public const int FirstLookShape = Regions.Count + 1;
        public const int ShapeCount = FirstLookShape + 2 * Looks;

        public static int LookShape(int look, bool added)
        {
            return FirstLookShape + look * 2 + (added ? 1 : 0);
        }

        // Blend shapes hold the shape at this strength (intensity times slider); weights 0-100 map onto it.
        public const float MaxScale = 3f;

        // Gear sits farther from the body than clothing, so it fades out farther away.
        private const float GearFalloffScale = 1.5f;

        // Region weights below this are dropped, so each vertex is only in a few region shapes.
        private const float MinRegionWeight = 0.03f;

        // How far inside the body surface a point still moves as a layer on it (clothing pressed into the skin).
        private const float MaxInside = 0.03f;
        // Points this far off the body (and more) have their move evened out with their neighbours', over this many
        // passes: their closest body point jumps across hollows, so a panel over the cleavage would be pulled apart.
        private const float OffBodyStart = 0.01f, OffBodyEnd = 0.04f;
        private const int OffBodyPasses = 24;
        private const float TurnFadeStart = 0.866f; // cos 30
        private const float TurnFadeEnd = 0.5f;     // cos 60
        // Over the bust, how far around each vertex the surface's turn is averaged.
        private const float TurnSmoothRadius = 0.025f;
        // Only surface facing within about 45 degrees is averaged together: the inside and outside of cloth, and the
        // sides of a pouch or strap, keep their own turn.
        private const float TurnSmoothFacing = 0.7f;

        private static readonly string[] BodyBoneHints = { "Pelvis", "Spine", "Ribcage", "Neck", "Head", "Thigh", "Calf" };

        /// <summary>Head bones from live transforms: the bone or one of its parents is the head.</summary>
        public static bool[] HeadBones(Transform[] bones)
        {
            var head = new bool[bones.Length];
            for (int i = 0; i < bones.Length; i++)
            {
                for (var t = bones[i]; t != null && !head[i]; t = t.parent)
                {
                    head[i] = t.name == "Base HumanHead";
                }
            }
            return head;
        }

        /// <summary>Main thread: reads everything the worker needs. Returns false with a reason if the mesh can't be done.</summary>
        public static bool Prepare(BuildJob job, out string reason)
        {
            reason = null;
            var original = job.Original;
            job.Source = original;
            if (!original.isReadable)
            {
                // Bundles built without Read/Write (common for modded clothing): copy the mesh back from the GPU.
                job.Source = GpuMeshCopy.ReadableCopy(original, out reason);
                if (job.Source == null)
                {
                    return false;
                }
            }

            // First-person hands meshes have their own bind pose and template; everything else uses the body one.
            job.Hands = true;
            foreach (var name in job.BoneNames)
            {
                if (name != null && Array.Exists(BodyBoneHints, h => name.Contains(h)))
                {
                    job.Hands = false;
                    break;
                }
            }
            job.TemplateName = job.Hands ? "hands" : "body";
            if (!Plugin.Templates.TryGetValue(job.TemplateName, out job.Template))
            {
                reason = $"no '{job.TemplateName}' template";
                Discard(job);
                return false;
            }

            // Mesh space -> template space, through the first bone both bind poses share.
            var bindposes = job.Source.bindposes;
            bool found = false;
            for (int i = 0; i < job.BoneNames.Length && i < bindposes.Length && !found; i++)
            {
                if (job.BoneNames[i] != null && job.Template.RefBindposes.TryGetValue(job.BoneNames[i], out var refBind))
                {
                    job.ToTemplate = refBind.inverse * bindposes[i];
                    found = true;
                }
            }
            if (!found)
            {
                reason = $"shares no bone with the '{job.TemplateName}' template";
                Discard(job);
                return false;
            }
            job.FromTemplate = job.ToTemplate.inverse;
            job.Bindposes = bindposes;
            job.BindInverses = new Matrix4x4[bindposes.Length];
            for (int i = 0; i < bindposes.Length; i++)
            {
                job.BindInverses[i] = bindposes[i].inverse;
            }

            // Clothing bound in another rest pose (some modded outfits) lines up bone by bone instead of through one bone.
            job.BoneToTemplate = null;
            var perBone = new Matrix4x4[bindposes.Length];
            for (int i = 0; i < bindposes.Length; i++)
            {
                perBone[i] = job.ToTemplate;
                if (i < job.BoneNames.Length && job.BoneNames[i] != null
                    && job.Template.RefBindposes.TryGetValue(job.BoneNames[i], out var refBind))
                {
                    perBone[i] = refBind.inverse * bindposes[i];
                    if (job.BoneToTemplate == null && !Close(perBone[i], job.ToTemplate))
                    {
                        job.BoneToTemplate = perBone;
                    }
                }
            }

            job.Vertices = job.Source.vertices;
            job.Normals = job.Source.normals;
            job.Tangents = job.Source.tangents;
            job.Weights = job.Source.boneWeights;
            job.Triangles = job.Source.triangles;
            job.SubMeshTriangles = null;
            if (Plugin.BustDetail.Value && job.Template.BustPoints != null)
            {
                var subMeshes = new int[job.Source.subMeshCount][];
                bool triangles = true;
                for (int s = 0; s < subMeshes.Length && triangles; s++)
                {
                    triangles = job.Source.GetTopology(s) == MeshTopology.Triangles;
                    subMeshes[s] = triangles ? job.Source.GetTriangles(s) : null;
                }
                job.SubMeshTriangles = triangles ? subMeshes : null;
            }
            float fadeScale = job.Gear ? GearFalloffScale : 1f;
            job.FadeStart = Plugin.FalloffStart.Value * fadeScale;
            job.FadeEnd = Mathf.Max(Plugin.FalloffEnd.Value * fadeScale, job.FadeStart + 0.001f);
            job.RigidSize = job.Gear ? 0f : Plugin.RigidPartSize.Value;
            job.CachePath = FemCache.PathFor(job.Name, original.vertexCount, bindposes.Length, job.Gear);
            return true;
        }

        /// <summary>Any thread: the displacements, from the disk cache when it has them.</summary>
        public static void Compute(BuildJob job)
        {
            var sw = Stopwatch.StartNew();
            job.Step("bust detail");
            BustDetail.Apply(job);
            job.Step("cache check");
            ulong contentHash = FemCache.ContentHash(job.Vertices, job.Triangles.Length, job.BoneNames);
            if (job.CachePath != null && FemCache.TryLoad(job.CachePath, contentHash, job.Vertices.Length, job.BindInverses, job))
            {
                job.FromCache = true;
                job.Step("looks");
                MakeLooks(job);
                job.Step("soft rig");
                Rig(job);
                job.Ms = sw.ElapsedMilliseconds;
                return;
            }

            var vertices = job.Vertices;
            var weights = job.Weights;
            var headBone = job.HeadBone;
            var template = job.Template;
            int n = vertices.Length;
            bool hasWeights = weights != null && weights.Length == n;
            float fadeStart = job.FadeStart, fadeEnd = job.FadeEnd;
            bool bust = template.BustDelta != null;
            bool mid = bust && template.BustMidDelta != null;
            const int rc = Regions.Count;

            var deltas = new Vector3[n];
            var sampleTri = new int[n];
            var sampleBary = new Vector3[n];
            var sampleFade = new float[n];
            var offBody = new float[n];
            for (int i = 0; i < n; i++)
            {
                sampleTri[i] = -1;
            }
            var regions = new float[n * rc];
            var bustDeltas = new Vector3[n];
            var midDeltas = mid ? new Vector3[n] : null;
            var detailDeltas = template.Detail != null ? new Vector3[n] : null;
            bool perBone = job.BoneToTemplate != null && hasWeights;
            bool layers = !job.Hands;
            job.Step($"sampling {n} verts");
            // Each vertex is sampled on its own, so the vertices are shared out over threads (each with its own
            // scratch), no more than "Background threads" of them in all, shared between the builds running at once: the game
            // itself is short of CPU.
            var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Mathf.Clamp(Plugin.BackgroundThreads.Value, 1, 8) / BuildQueue.Running) };
            Parallel.For(0, n, options, () => new SampleLocal { Scratch = template.NewScratch(), Rw = new float[rc] }, (i, loop, local) =>
            {
                if ((i & 1023) == 0 && job.Cancelled)
                {
                    loop.Stop(); // the longest stage: a new rebuild should not wait for it
                    return local;
                }
                // Vertices skinned to the head (faces, hoods) stay put; a head's bust below the neck follows the body.
                float mask = 1f;
                if (hasWeights)
                {
                    var w = weights[i];
                    mask -= HeadWeight(headBone, w.boneIndex0, w.weight0) + HeadWeight(headBone, w.boneIndex1, w.weight1)
                          + HeadWeight(headBone, w.boneIndex2, w.weight2) + HeadWeight(headBone, w.boneIndex3, w.weight3);
                }
                if (mask <= 0.001f)
                {
                    return local;
                }
                var toTemplate = perBone ? BlendBones(job.BoneToTemplate, job.ToTemplate, weights[i]) : job.ToTemplate;
                var fromTemplate = perBone ? InverseLinear(toTemplate) : job.FromTemplate;
                Vector3 p = toTemplate.MultiplyPoint3x4(vertices[i]);
                if (!template.Sample(local.Scratch, p, fadeEnd, out var delta, out var normalDelta, out float distance, local.Rw,
                                     out var point, out var normal))
                {
                    return local;
                }
                // A point off the body moves like a layer on it: the surface's move plus the turn of its normal times
                // the distance, so padding, armor and layers keep their thickness where the body grows. (Checked against
                // the hand-made reshapes: it halves the error on body clothing, but not on the first-person hands.)
                float h = layers ? Mathf.Clamp(Vector3.Dot(p - point, normal), -MaxInside, fadeEnd) : 0f;
                // Parts far from the body (loose coats, hoods) fade out instead of being dragged along.
                float k = mask * (1f - Smooth(fadeStart, fadeEnd, distance));
                offBody[i] = layers ? Smooth(OffBodyStart, OffBodyEnd, h) : 0f;
                deltas[i] = fromTemplate.MultiplyVector(delta + h * normalDelta) * k;
                sampleTri[i] = local.Scratch.Tri;
                sampleBary[i] = local.Scratch.Bary;
                sampleFade[i] = k;
                if (detailDeltas != null)
                {
                    detailDeltas[i] = fromTemplate.MultiplyVector(template.SampleDetail(local.Scratch)) * k;
                }
                if (job.SplitRound != null)
                {
                    // Added vertices round out with the reshape, so the unreshaped mesh looks as it was made.
                    deltas[i] += job.SplitRound[i] * k;
                }

                // Small region weights fade out instead of being cut off, so no step shows when sliders differ.
                float sum = 0f;
                for (int r = 0; r < rc; r++)
                {
                    float wr = Mathf.Max(0f, local.Rw[r] - MinRegionWeight);
                    regions[i * rc + r] = wr;
                    sum += wr;
                }
                for (int r = 0; r < rc && sum > 0f; r++)
                {
                    regions[i * rc + r] /= sum;
                }

                if (bust && template.SampleBust(local.Scratch, out var bustDelta, out var bustNormal))
                {
                    bustDeltas[i] = fromTemplate.MultiplyVector(bustDelta + h * bustNormal) * k;
                }
                if (mid && template.SampleBustMid(local.Scratch, out var midDelta, out var midNormal))
                {
                    midDeltas[i] = fromTemplate.MultiplyVector(midDelta + h * midNormal) * k;
                }
                return local;
            }, _ => { });
            if (job.Cancelled)
            {
                throw new OperationCanceledException();
            }

            job.Step("weld");
            var weld = Weld(vertices);
            job.Step("even off body");
            EvenOffBody(job.Triangles, weld, offBody, deltas, bustDeltas, midDeltas, detailDeltas);
            var parts = new List<RigidPart>();
            if (hasWeights)
            {
                job.Step("rigid parts");
                MakeRigidParts(vertices, job.Triangles, weld, weights, job.Bindposes, job.BindInverses, job.BoneNames, job.RigidSize,
                               deltas, regions, bustDeltas, midDeltas, parts);
            }

            // Normals and tangents follow the reshaped surface itself.
            bool tangents = job.Tangents != null && job.Tangents.Length == n;
            var normalDeltas = new Vector3[n];
            var bustNormals = new Vector3[n];
            var tangentDeltas = tangents ? new Vector3[n] : null;
            var bustTangents = tangents ? new Vector3[n] : null;
            job.Step("weld facing");
            var facing = WeldFacing(vertices, job.Normals);
            job.Step("surface turn");
            var smooth = new float[n];
            for (int i = 0; i < n; i++)
            {
                smooth[i] = Smooth(0f, 0.5f, regions[i * rc + Regions.Bust]);
            }
            SurfaceTurn(vertices, job.Triangles, facing, job.Normals, job.Tangents, deltas, normalDeltas, tangentDeltas, smooth);
            if (bust)
            {
                SurfaceTurn(vertices, job.Triangles, facing, job.Normals, job.Tangents, bustDeltas, bustNormals, bustTangents, smooth);
            }
            var midNormals = mid ? new Vector3[n] : null;
            var midTangents = mid && tangents ? new Vector3[n] : null;
            if (mid)
            {
                SurfaceTurn(vertices, job.Triangles, facing, job.Normals, job.Tangents, midDeltas, midNormals, midTangents, smooth);
            }

            var detailNormals = detailDeltas != null ? new Vector3[n] : null;
            var detailTangents = detailDeltas != null && tangents ? new Vector3[n] : null;
            if (detailDeltas != null)
            {
                SurfaceTurn(vertices, job.Triangles, facing, job.Normals, job.Tangents, detailDeltas, detailNormals, detailTangents, smooth);
            }

            var regionBytes = new byte[n * rc];
            for (int i = 0; i < n; i++)
            {
                if (detailDeltas != null)
                {
                    detailDeltas[i] *= MaxScale;
                    detailNormals[i] *= MaxScale;
                    if (tangents)
                    {
                        detailTangents[i] *= MaxScale;
                    }
                }
                deltas[i] *= MaxScale;
                normalDeltas[i] *= MaxScale;
                bustDeltas[i] *= MaxScale;
                bustNormals[i] *= MaxScale;
                if (tangents)
                {
                    tangentDeltas[i] *= MaxScale;
                    bustTangents[i] *= MaxScale;
                }
                if (mid)
                {
                    midDeltas[i] *= MaxScale;
                    midNormals[i] *= MaxScale;
                    if (tangents)
                    {
                        midTangents[i] *= MaxScale;
                    }
                }
                for (int r = 0; r < rc; r++)
                {
                    regionBytes[i * rc + r] = (byte)Mathf.RoundToInt(regions[i * rc + r] * 255f);
                }
            }

            job.Deltas = deltas;
            job.NormalDeltas = normalDeltas;
            job.TangentDeltas = tangentDeltas;
            job.Regions = regionBytes;
            job.BustDeltas = bustDeltas;
            job.BustNormals = bustNormals;
            job.BustTangents = bustTangents;
            job.BustMidDeltas = midDeltas;
            job.BustMidNormals = midNormals;
            job.BustMidTangents = midTangents;
            job.DetailDeltas = detailDeltas;
            job.DetailNormals = detailNormals;
            job.DetailTangents = detailTangents;
            job.Parts = parts;
            job.SampleTri = sampleTri;
            job.SampleBary = sampleBary;
            job.SampleFade = sampleFade;
            if (job.CachePath != null)
            {
                job.Step("cache save");
                FemCache.Save(job.CachePath, contentHash, job);
            }
            job.Step("looks");
            MakeLooks(job);
            job.Step("soft rig");
            Rig(job);
            job.Ms = sw.ElapsedMilliseconds;
        }

        /// <summary>Main thread: the reshaped mesh, or null for a prewarm job (whose result is only on disk).</summary>
        /// <summary>
        /// Main thread, one piece per call: makes the mesh, then adds its blend shape frames within the time budget
        /// (at least one per call), then the helper bones. The mesh is on no renderer until it is done, so spreading
        /// the frames over several frames changes nothing anyone sees, it only takes the 200-500 ms upload of a large
        /// mesh off a single frame. True when done: result is the mesh, or null for a prewarm.
        /// </summary>
        public static bool FinishStep(BuildJob job, float budgetMs, out FemMesh result)
        {
            try
            {
                bool done = FinishStepInner(job, budgetMs, out result);
                if (done && result != null && job.Source == job.Made)
                {
                    job.Source = null; // the copy is the result's mesh now: not the job's to throw away
                }
                if (done)
                {
                    job.Made = null;
                }
                return done;
            }
            catch
            {
                Drop(job);
                throw;
            }
        }

        /// <summary>Main thread: throws away a job that is part way through FinishStep, and its half-made mesh.</summary>
        public static void Drop(BuildJob job)
        {
            var made = job.Made;
            job.Made = null;
            job.Uploads = null;
            if (made != null && made != job.Source && made != job.Original)
            {
                Object.Destroy(made);
            }
            Discard(job);
        }

        private static bool FinishStepInner(BuildJob job, float budgetMs, out FemMesh result)
        {
            result = null;
            if (!job.CreateMesh)
            {
                Discard(job);
                return true;
            }
            var sw = Stopwatch.StartNew();
            var original = job.Original;
            bool gpuCopy = job.Source != original;
            if (job.Made == null)
            {
                if (job.Uploads == null)
                {
                    // Normally made on a worker; here only if a stage was somehow skipped there.
                    CatchUp(job);
                }
                Mesh fem;
                if (job.SplitParentA != null)
                {
                    fem = BustDetail.BuildMesh(job, job.Source);
                    Discard(job);
                }
                else
                {
                    fem = gpuCopy ? job.Source : Object.Instantiate(original);
                }
                job.Made = fem;
                fem.name = original.name + "_fem";
                job.ShapeIndex = new int[ShapeCount];
                for (int r = 0; r < ShapeCount; r++)
                {
                    job.ShapeIndex[r] = -1;
                }
                job.UploadNext = 0;
                job.FinishMs = 0;
                job.FinishFrames = 0;
            }

            var mesh = job.Made;
            var uploads = job.Uploads;
            bool first = true;
            while (job.UploadNext < uploads.Count && (first || sw.Elapsed.TotalMilliseconds < budgetMs))
            {
                first = false;
                var u = uploads[job.UploadNext];
                uploads[job.UploadNext++] = null; // its arrays can go once added
                mesh.AddBlendShapeFrame(u.Name, u.Weight, u.Vertices, u.Normals, u.Tangents);
                if (u.Slot >= 0 && job.ShapeIndex[u.Slot] < 0)
                {
                    job.ShapeIndex[u.Slot] = mesh.GetBlendShapeIndex(u.Name);
                }
            }
            job.FinishFrames++;
            if (job.UploadNext < uploads.Count)
            {
                job.FinishMs += sw.Elapsed.TotalMilliseconds;
                return false;
            }
            job.Uploads = null;

            // The helper bones after the mesh's own, and each vertex's share of them.
            int n = job.Deltas.Length;
            bool rigged = job.RigWeights != null && job.RigWeights.Length == n;
            if (rigged)
            {
                mesh.bindposes = job.RigBindposes;
                mesh.boneWeights = job.RigWeights;
            }
            var rigCounts = job.RigCounts;
            job.RigWeights = null;
            job.RigBindposes = null;
            int shapes = 0;
            foreach (int index in job.ShapeIndex)
            {
                if (index >= 0)
                {
                    shapes++;
                }
            }

            result = new FemMesh
            {
                Original = original, Mesh = mesh, ShapeIndex = job.ShapeIndex, Rigged = rigged, BoneCount = job.Bindposes.Length,
                Hands = job.Hands, Gear = job.Gear,
                Bindposes = job.Bindposes, RigidParts = job.Parts, Template = job.Template, ToTemplate = job.ToTemplate,
                FromTemplate = job.FromTemplate, FadeStart = job.FadeStart, FadeEnd = job.FadeEnd
            };
            job.FinishMs += sw.Elapsed.TotalMilliseconds;

            Plugin.Log.LogInfo($"{original.name}: {job.TemplateName}{(job.Gear ? " gear" : "")}{(gpuCopy ? " (GPU copy)" : "")}, {n} verts" +
                               (job.SplitParentA != null ? $" ({job.SplitParentA.Length} added over the bust), " : ", ") +
                               $"mean {1000 * job.DeltaMean:F1} mm, max {1000 * job.DeltaMax:F1} mm, {shapes} shapes, " +
                               (rigged ? $"{rigCounts.x} verts on the bust bones, {rigCounts.y} on the butt bones, " : "") +
                               $"{job.Parts.Count} rigid parts, " +
                               (job.FromCache ? $"from cache in {job.Ms} ms" : $"{job.Ms} ms in background") +
                               $", {job.FinishMs:0.0} ms to finish over {job.FinishFrames} frame{(job.FinishFrames == 1 ? "" : "s")}");
            return true;
        }

        /// <summary>
        /// Any thread, after the frames and the looks: every blend shape frame the mesh gets, in the order they are added,
        /// with the scaled copies already made, so the main thread only hands them to the mesh.
        /// </summary>
        public static void MakeUploads(BuildJob job)
        {
            int n = job.Deltas.Length;
            double total = 0;
            float max = 0;
            for (int i = 0; i < n; i++)
            {
                float len = job.Deltas[i].magnitude / MaxScale;
                total += len;
                max = Mathf.Max(max, len);
            }
            job.DeltaMean = (float)(total / Math.Max(1, n));
            job.DeltaMax = max;

            var list = new List<ShapeUpload>();
            // One shape per body region holding that region's share of the reshape, so each slider is one weight.
            for (int r = 0; r < FirstLookShape; r++)
            {
                var frame = job.Frames[r];
                if (frame == null)
                {
                    continue;
                }
                string name = ShapeName + "_" + (r == BustShape ? "BustSize" : Regions.Keys[r]);
                var normals = job.FrameNormals[r];
                var tangents = job.FrameTangents?[r];
                if (r == BustShape && job.BustMidDeltas != null)
                {
                    // The bust changes shape as it grows: the halfway sculpt at half strength, the full sculpt at full
                    // strength, and on in a straight line to MaxScale (the engine blends the frames in between).
                    const float toOne = 1f / MaxScale;
                    var midTangents = tangents == null ? null : job.BustMidTangents ?? new Vector3[n];
                    list.Add(new ShapeUpload(name, 100f * FemTemplate.BustMidStrength / MaxScale, Scaled(job.BustMidDeltas, toOne),
                                             Scaled(job.BustMidNormals, toOne), Scaled(midTangents, toOne), r));
                    list.Add(new ShapeUpload(name, 100f / MaxScale, Scaled(frame, toOne), Scaled(normals, toOne), Scaled(tangents, toOne), r));
                    list.Add(new ShapeUpload(name, 100f, frame, normals, tangents, r));
                }
                else if (job.FarFrames?[r] != null)
                {
                    // Straight to the made shape at its own strength, then on with only the smooth rest.
                    const float scale = 1f / MaxScale;
                    list.Add(new ShapeUpload(name, 100f / MaxScale, Scaled(frame, scale), Scaled(normals, scale), Scaled(tangents, scale), r));
                    list.Add(new ShapeUpload(name, 100f, job.FarFrames[r], job.FarNormals[r], job.FarTangents?[r], r));
                }
                else
                {
                    list.Add(new ShapeUpload(name, 100f, frame, normals, tangents, r));
                }
            }
            job.Frames = job.FrameNormals = job.FrameTangents = null;
            job.FarFrames = job.FarNormals = job.FarTangents = null;

            for (int k = 0; job.LookDeltas != null && k < 2 * Looks; k++)
            {
                if (job.LookDeltas[k] == null)
                {
                    continue;
                }
                string name = ShapeName + "_Bust" + LookKeys[k / 2] + (k % 2 == 0 ? "Made" : "Added");
                list.Add(new ShapeUpload(name, 100f, job.LookDeltas[k], job.LookNormals[k], job.LookTangents?[k], FirstLookShape + k));
            }
            job.LookDeltas = job.LookNormals = job.LookTangents = null;
            job.Uploads = list;
        }

        private static Vector3[] Scaled(Vector3[] values, float scale)
        {
            if (values == null)
            {
                return null;
            }
            var result = new Vector3[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                result[i] = values[i] * scale;
            }
            return result;
        }

        /// <summary>
        /// Any thread: one blend shape frame per body region holding that region's share of the reshape (so each slider
        /// is one weight), and the bust's own; null for a region that moves nothing.
        /// </summary>
        public static void MakeFrames(BuildJob job)
        {
            int n = job.Deltas.Length;
            const int rc = Regions.Count;
            bool tangents = job.TangentDeltas != null;
            var frames = new Vector3[FirstLookShape][];
            var normals = new Vector3[FirstLookShape][];
            var tangentFrames = tangents ? new Vector3[FirstLookShape][] : null;
            // Past the made shape (weight 100 is MaxScale times it) the detail stays as it is there.
            bool detail = job.DetailDeltas != null && job.DetailDeltas.Length == n;
            const float keep = (MaxScale - 1f) / MaxScale;
            var far = detail ? new Vector3[FirstLookShape][] : null;
            var farNormals = detail ? new Vector3[FirstLookShape][] : null;
            var farTangents = detail && tangents && job.DetailTangents != null ? new Vector3[FirstLookShape][] : null;
            var weightSum = new float[n];
            for (int i = 0; i < n; i++)
            {
                for (int r = 0; r < rc; r++)
                {
                    weightSum[i] += job.Regions[i * rc + r];
                }
            }
            for (int r = 0; r < FirstLookShape; r++)
            {
                Vector3[] frame, frameNormals, frameTangents = null;
                if (r == BustShape)
                {
                    frame = job.BustDeltas;
                    frameNormals = job.BustNormals;
                    frameTangents = tangents ? job.BustTangents : null;
                }
                else
                {
                    frame = new Vector3[n];
                    frameNormals = new Vector3[n];
                    frameTangents = tangents ? new Vector3[n] : null;
                    for (int i = 0; i < n; i++)
                    {
                        float w = weightSum[i] > 0f ? job.Regions[i * rc + r] / weightSum[i] : 0f;
                        frame[i] = job.Deltas[i] * w;
                        frameNormals[i] = job.NormalDeltas[i] * w;
                        if (tangents)
                        {
                            frameTangents[i] = job.TangentDeltas[i] * w;
                        }
                    }
                }
                bool any = false;
                for (int i = 0; i < n && !any; i++)
                {
                    any = frame[i].sqrMagnitude > 1e-12f;
                }
                if (!any)
                {
                    continue;
                }
                frames[r] = frame;
                normals[r] = frameNormals;
                if (tangents)
                {
                    tangentFrames[r] = frameTangents;
                }
                if (detail && r != BustShape)
                {
                    var f = new Vector3[n];
                    var fn = new Vector3[n];
                    var ft = farTangents != null ? new Vector3[n] : null;
                    for (int i = 0; i < n; i++)
                    {
                        float w = weightSum[i] > 0f ? job.Regions[i * rc + r] / weightSum[i] : 0f;
                        f[i] = frame[i] - job.DetailDeltas[i] * (keep * w);
                        fn[i] = frameNormals[i] - job.DetailNormals[i] * (keep * w);
                        if (ft != null)
                        {
                            ft[i] = frameTangents[i] - job.DetailTangents[i] * (keep * w);
                        }
                    }
                    far[r] = f;
                    farNormals[r] = fn;
                    if (farTangents != null)
                    {
                        farTangents[r] = ft;
                    }
                }
            }
            job.FrameNormals = normals;
            job.FrameTangents = tangentFrames;
            job.Frames = frames;
            job.FarFrames = far;
            job.FarNormals = farNormals;
            job.FarTangents = farTangents;
        }

        /// <summary>
        /// How the contain look moves a point that the bust moves by d (template space), on the side inward points to (+1
        /// on the left breast, -1 on the right, between them across the middle): what the bust grows outward is taken
        /// back, some of it forward. It moves only what the bust moves and scales with the bust.
        /// </summary>
        internal static Vector3 ContainMove(Vector3 d, float inward)
        {
            float outward = Mathf.Max(0f, -inward * d.x);
            return new Vector3(inward * outward, -0.3f * outward, 0f);
        }

        /// <summary>A prewarm that was wanted for a mesh after its build began still lacks the shapes a mesh needs.</summary>
        public static bool NeedsCatchUp(BuildJob job) => job.CreateMesh && job.Error == null && job.Uploads == null;

        /// <summary>Any thread: those stages, in Finish's order, so Finish has only the upload left for the main thread.</summary>
        public static void CatchUp(BuildJob job)
        {
            if (job.Frames == null)
            {
                MakeFrames(job);
            }
            if (!job.LooksMade)
            {
                MakeLooks(job);
                Rig(job);
            }
            MakeUploads(job);
        }

        /// <summary>Any thread: the helper bone weights and bind poses, for meshes that are shown.</summary>
        private static void Rig(BuildJob job)
        {
            if (job.CreateMesh)
            {
                SoftRig.Skin(job);
            }
        }

        /// <summary>
        /// Any thread: the bust look shapes, from the region and bust displacements already computed or cached (they are
        /// quick to make, so the cache does not hold them). Only for meshes that are shown.
        /// </summary>
        private static void MakeLooks(BuildJob job)
        {
            job.LookDeltas = job.LookNormals = job.LookTangents = null;
            job.LooksMade = job.CreateMesh;
            int n = job.Deltas.Length;
            if (!job.CreateMesh || job.Vertices == null || job.Vertices.Length != n)
            {
                return;
            }
            const int rc = Regions.Count;
            var template = job.Template;
            bool perBone = job.BoneToTemplate != null && job.Weights != null && job.Weights.Length == n;
            var moved = new List<int>();
            var made = new List<Vector3>();
            var added = new List<Vector3>();
            var inward = new List<float>();
            var back = perBone ? new List<Matrix4x4>() : null;
            for (int i = 0; i < n; i++)
            {
                float sum = 0f;
                for (int r = 0; r < rc; r++)
                {
                    sum += job.Regions[i * rc + r];
                }
                Vector3 a = sum > 0f ? job.Deltas[i] * (job.Regions[i * rc + Regions.Bust] / sum) : Vector3.zero;
                Vector3 b = job.BustDeltas[i];
                if (a.sqrMagnitude < 1e-12f && b.sqrMagnitude < 1e-12f)
                {
                    continue;
                }
                var toTemplate = perBone ? BlendBones(job.BoneToTemplate, job.ToTemplate, job.Weights[i]) : job.ToTemplate;
                moved.Add(i);
                made.Add(toTemplate.MultiplyVector(a));
                added.Add(toTemplate.MultiplyVector(b));
                inward.Add(1f - 2f * template.RightShare(toTemplate.MultiplyPoint3x4(job.Vertices[i])));
                back?.Add(InverseLinear(toTemplate));
            }
            bool bridge = template.Bridge != null && job.SampleTri != null && job.SampleTri.Length == n;
            if (moved.Count == 0 && !bridge)
            {
                return;
            }

            bool tangents = job.Tangents != null && job.Tangents.Length == n;
            var facing = WeldFacing(job.Vertices, job.Normals);
            job.LookDeltas = new Vector3[2 * Looks][];
            job.LookNormals = new Vector3[2 * Looks][];
            job.LookTangents = new Vector3[2 * Looks][];
            for (int look = 0; look < Looks; look++)
            for (int part = 0; part < 2; part++)
            {
                var frame = new Vector3[n];
                bool any = false;
                if (look >= LookBridge)
                {
                    // Cloth over the bust: straight forward in the template, by the template's field where the vertex lies.
                    int field = (look == LookBridge ? ClothBridge.AcrossMade : look == LookHang ? ClothBridge.HangMade : ClothBridge.JoinMade) + part;
                    for (int i = 0; bridge && i < n; i++)
                    {
                        int tri = job.SampleTri[i];
                        float forward = tri >= 0 ? template.BridgeAt(field, tri, job.SampleBary[i]) * job.SampleFade[i] * MaxScale : 0f;
                        if (Mathf.Abs(forward) < 1e-6f)
                        {
                            continue;
                        }
                        var move = new Vector3(0f, -forward, 0f);
                        frame[i] = perBone
                            ? InverseLinear(BlendBones(job.BoneToTemplate, job.ToTemplate, job.Weights[i])).MultiplyVector(move)
                            : job.FromTemplate.MultiplyVector(move);
                        any = true;
                    }
                }
                for (int k = 0; look < LookBridge && k < moved.Count; k++)
                {
                    Vector3 d = part == 0 ? made[k] : added[k];
                    if (d.sqrMagnitude < 1e-12f)
                    {
                        continue;
                    }
                    Vector3 move = ContainMove(d, inward[k]);
                    frame[moved[k]] = back != null ? back[k].MultiplyVector(move) : job.FromTemplate.MultiplyVector(move);
                    any = true;
                }
                if (!any)
                {
                    continue;
                }
                // The surface's own turn, not averaged over the bust: the looks are small next to the bust itself.
                var normals = new Vector3[n];
                var tangentDeltas = tangents ? new Vector3[n] : null;
                SurfaceTurn(job.Vertices, job.Triangles, facing, job.Normals, job.Tangents, frame, normals, tangentDeltas, null);
                job.LookDeltas[look * 2 + part] = frame;
                job.LookNormals[look * 2 + part] = normals;
                job.LookTangents[look * 2 + part] = tangentDeltas;
            }
        }

        private static float HeadWeight(bool[] headBone, int bone, float weight)
        {
            return bone >= 0 && bone < headBone.Length && headBone[bone] ? weight : 0f;
        }

        private static bool Close(Matrix4x4 a, Matrix4x4 b)
        {
            for (int i = 0; i < 16; i++)
            {
                if (Mathf.Abs(a[i] - b[i]) > 1e-4f)
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>A vertex's mesh -> template transform: its bones' transforms blended by its skin weights.</summary>
        internal static Matrix4x4 BlendBones(Matrix4x4[] perBone, Matrix4x4 fallback, BoneWeight w)
        {
            var m = new Matrix4x4();
            float total = 0f;
            AddBone(ref m, ref total, perBone, w.boneIndex0, w.weight0);
            AddBone(ref m, ref total, perBone, w.boneIndex1, w.weight1);
            AddBone(ref m, ref total, perBone, w.boneIndex2, w.weight2);
            AddBone(ref m, ref total, perBone, w.boneIndex3, w.weight3);
            if (total <= 1e-6f)
            {
                return fallback;
            }
            for (int i = 0; i < 16; i++)
            {
                m[i] /= total;
            }
            return m;
        }

        private static void AddBone(ref Matrix4x4 m, ref float total, Matrix4x4[] perBone, int bone, float weight)
        {
            if (weight <= 0f || bone < 0 || bone >= perBone.Length)
            {
                return;
            }
            for (int i = 0; i < 16; i++)
            {
                m[i] += perBone[bone][i] * weight;
            }
            total += weight;
        }

        /// <summary>Inverse of the rotation/scale part, for turning template-space vectors back into mesh space.</summary>
        private static Matrix4x4 InverseLinear(Matrix4x4 m)
        {
            float a = m.m00, b = m.m01, c = m.m02, d = m.m10, e = m.m11, f = m.m12, g = m.m20, h = m.m21, k = m.m22;
            float co0 = e * k - f * h, co1 = f * g - d * k, co2 = d * h - e * g;
            float det = a * co0 + b * co1 + c * co2;
            if (Mathf.Abs(det) < 1e-12f)
            {
                return Matrix4x4.identity;
            }
            float s = 1f / det;
            var r = Matrix4x4.identity;
            r.m00 = co0 * s; r.m01 = (c * h - b * k) * s; r.m02 = (b * f - c * e) * s;
            r.m10 = co1 * s; r.m11 = (a * k - c * g) * s; r.m12 = (c * d - a * f) * s;
            r.m20 = co2 * s; r.m21 = (b * g - a * h) * s; r.m22 = (a * e - b * d) * s;
            return r;
        }

        /// <summary>
        /// Normal and tangent changes from the reshaped surface itself: the authored normal and tangent of each vertex
        /// are turned the way the surface around it turns, so custom normals and normal maps stay correct. Where smooth (if given)
        /// is above 0 (the bust), the turn is averaged over the surface around the vertex.
        /// </summary>
        private static void SurfaceTurn(Vector3[] v, int[] tris, int[] weld, Vector3[] normals, Vector4[] tangents,
                                        Vector3[] deltas, Vector3[] normalDeltas, Vector3[] tangentDeltas, float[] smooth)
        {
            int n = v.Length;
            var before = new Vector3[n];
            var after = new Vector3[n];
            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                int i0 = tris[t], i1 = tris[t + 1], i2 = tris[t + 2];
                Vector3 a0 = v[i0], b0 = v[i1], c0 = v[i2];
                Vector3 a1 = a0 + deltas[i0], b1 = b0 + deltas[i1], c1 = c0 + deltas[i2];
                Vector3 f0 = Vector3.Cross(b0 - a0, c0 - a0), f1 = Vector3.Cross(b1 - a1, c1 - a1);
                before[weld[i0]] += f0; before[weld[i1]] += f0; before[weld[i2]] += f0;
                after[weld[i0]] += f1; after[weld[i1]] += f1; after[weld[i2]] += f1;
            }
            if (smooth != null)
            {
                SmoothTurns(v, weld, before, after, smooth);
            }
            bool hasNormals = normals != null && normals.Length == n;
            for (int i = 0; i < n; i++)
            {
                normalDeltas[i] = Vector3.zero;
                if (tangentDeltas != null)
                {
                    tangentDeltas[i] = Vector3.zero;
                }
                if (!hasNormals || deltas[i] == Vector3.zero && after[weld[i]] == before[weld[i]])
                {
                    continue;
                }
                float l0 = before[weld[i]].magnitude, l1 = after[weld[i]].magnitude;
                if (l0 < 1e-12f || l1 < 1e-12f)
                {
                    continue;
                }
                Vector3 g0 = before[weld[i]] / l0, g1 = after[weld[i]] / l1;
                // A surface that turns past 30 degrees is mostly a small fold, not a real bend: fade the turn out by 60.
                float w = Mathf.Clamp01((Vector3.Dot(g0, g1) - TurnFadeEnd) / (TurnFadeStart - TurnFadeEnd));
                if (w <= 0f)
                {
                    continue;
                }
                normalDeltas[i] = (Turn(g0, g1, normals[i]) - normals[i]) * w;
                if (tangentDeltas != null)
                {
                    var t3 = new Vector3(tangents[i].x, tangents[i].y, tangents[i].z);
                    tangentDeltas[i] = (Turn(g0, g1, t3) - t3) * w;
                }
            }
        }

        /// <summary>
        /// Averages each smoothed vertex's surface direction before and after the reshape over the surface within
        /// TurnSmoothRadius, the same way for both, so on a low-poly mesh the turn follows the overall shape instead of
        /// each face.
        /// </summary>
        private static void SmoothTurns(Vector3[] v, int[] weld, Vector3[] before, Vector3[] after, float[] smooth)
        {
            int n = v.Length;
            var grid = new Dictionary<long, List<int>>(MixedLong.Instance);
            var dirBefore = new Vector3[n];
            var dirAfter = new Vector3[n];
            bool any = false;
            for (int i = 0; i < n; i++)
            {
                float l0 = before[i].magnitude, l1 = after[i].magnitude;
                if (weld[i] != i || l0 < 1e-12f || l1 < 1e-12f)
                {
                    continue;
                }
                dirBefore[i] = before[i] / l0;
                dirAfter[i] = after[i] / l1;
                any |= smooth[i] > 0f;
                long key = CellKey(v[i], TurnSmoothRadius, 0, 0, 0);
                if (!grid.TryGetValue(key, out var list))
                {
                    grid[key] = list = new List<int>();
                }
                list.Add(i);
            }
            if (!any)
            {
                return;
            }
            var newBefore = new Vector3[n];
            var newAfter = new Vector3[n];
            const float r2 = TurnSmoothRadius * TurnSmoothRadius;
            for (int i = 0; i < n; i++)
            {
                float s = smooth[i];
                if (s <= 0f || dirBefore[i] == Vector3.zero)
                {
                    continue;
                }
                Vector3 sumBefore = Vector3.zero, sumAfter = Vector3.zero;
                for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                for (int z = -1; z <= 1; z++)
                {
                    if (!grid.TryGetValue(CellKey(v[i], TurnSmoothRadius, x, y, z), out var list))
                    {
                        continue;
                    }
                    foreach (int j in list)
                    {
                        float d2 = (v[j] - v[i]).sqrMagnitude;
                        if (d2 >= r2 || Vector3.Dot(dirBefore[j], dirBefore[i]) <= TurnSmoothFacing)
                        {
                            continue;
                        }
                        float k = 1f - d2 / r2;
                        k *= k;
                        sumBefore += dirBefore[j] * k;
                        sumAfter += dirAfter[j] * k;
                    }
                }
                newBefore[i] = Vector3.Lerp(dirBefore[i], sumBefore.normalized, s) * before[i].magnitude;
                newAfter[i] = Vector3.Lerp(dirAfter[i], sumAfter.normalized, s) * after[i].magnitude;
            }
            for (int i = 0; i < n; i++)
            {
                if (newBefore[i] != Vector3.zero)
                {
                    before[i] = newBefore[i];
                    after[i] = newAfter[i];
                }
            }
        }

        private static long CellKey(Vector3 p, float cell, int dx, int dy, int dz)
        {
            return ((long)((Mathf.FloorToInt(p.x / cell) + dx) & 0x1FFFFF) << 42)
                 | ((long)((Mathf.FloorToInt(p.y / cell) + dy) & 0x1FFFFF) << 21)
                 | (long)((Mathf.FloorToInt(p.z / cell) + dz) & 0x1FFFFF);
        }

        /// <summary>x turned by the rotation that takes unit vector a onto unit vector b (Rodrigues).</summary>
        private static Vector3 Turn(Vector3 a, Vector3 b, Vector3 x)
        {
            Vector3 axis = Vector3.Cross(a, b);
            float c = Vector3.Dot(a, b);
            if (c <= -0.999f)
            {
                return x;
            }
            return x * c + Vector3.Cross(axis, x) + axis * (Vector3.Dot(axis, x) / (1f + c));
        }

        /// <summary>
        /// Evens out the moves of points off the body over the mesh's own edges, more the farther off they are, so gear and
        /// loose layers move as one piece where the body under them curves sharply. Points on the skin keep their move.
        /// The same passes run on every set of moves, so the bust stages stay in step with the fem shape.
        /// </summary>
        private static void EvenOffBody(int[] tris, int[] weld, float[] offBody, params Vector3[][] sets)
        {
            int n = offBody.Length;
            bool any = false;
            for (int i = 0; i < n && !any; i++)
            {
                any = offBody[i] > 0f;
            }
            if (!any)
            {
                return;
            }
            var sum = new Vector3[n];
            var count = new int[n];
            foreach (var d in sets)
            {
                if (d == null)
                {
                    continue;
                }
                for (int pass = 0; pass < OffBodyPasses; pass++)
                {
                    Array.Clear(sum, 0, n);
                    Array.Clear(count, 0, n);
                    for (int t = 0; t + 2 < tris.Length; t += 3)
                    {
                        int a = tris[t], b = tris[t + 1], c = tris[t + 2];
                        if (a >= n || b >= n || c >= n)
                        {
                            continue;
                        }
                        a = weld[a]; b = weld[b]; c = weld[c];
                        sum[a] += d[b] + d[c]; count[a] += 2;
                        sum[b] += d[a] + d[c]; count[b] += 2;
                        sum[c] += d[a] + d[b]; count[c] += 2;
                    }
                    for (int i = 0; i < n; i++)
                    {
                        if (weld[i] == i && count[i] > 0 && offBody[i] > 0f)
                        {
                            d[i] = Vector3.LerpUnclamped(d[i], sum[i] / count[i], 0.5f * offBody[i]);
                        }
                    }
                    for (int i = 0; i < n; i++)
                    {
                        d[i] = d[weld[i]];
                    }
                }
            }
        }

        /// <summary>Vertices at the same position (UV and hard-edge splits) share one index, 0.1 mm apart at most.</summary>
        internal static int[] Weld(ReadOnlySpan<Vector3> v)
        {
            int n = v.Length;
            var weld = new int[n];
            var byPos = new Dictionary<long, int>(n, MixedLong.Instance);
            for (int i = 0; i < n; i++)
            {
                long key = PositionKey(v[i]);
                if (!byPos.TryGetValue(key, out weld[i]))
                {
                    byPos[key] = weld[i] = i;
                }
            }
            return weld;
        }

        /// <summary>
        /// As Weld, but only vertices facing the same way share an index, so the two sides of double-sided cloth
        /// (same positions, opposite normals) keep their own surface normals instead of cancelling out.
        /// </summary>
        private static int[] WeldFacing(Vector3[] v, Vector3[] normals)
        {
            int n = v.Length;
            if (normals == null || normals.Length != n)
            {
                return Weld(v);
            }
            var weld = new int[n];
            // Keep representatives in insertion order. A seam can match more than one facing.
            var byPos = new Dictionary<long, int>(n, MixedLong.Instance);
            var next = new int[n];
            for (int i = 0; i < n; i++)
            {
                long key = PositionKey(v[i]);
                weld[i] = i;
                if (!byPos.TryGetValue(key, out int r))
                {
                    byPos.Add(key, i);
                    continue;
                }
                while (true)
                {
                    if (Vector3.Dot(normals[r], normals[i]) > 0f)
                    {
                        weld[i] = r;
                        break;
                    }
                    // Zero ends the chain since a later representative always has a positive index.
                    if (next[r] == 0)
                    {
                        next[r] = i;
                        break;
                    }
                    r = next[r];
                }
            }
            return weld;
        }

        private static long PositionKey(Vector3 p)
        {
            return ((long)(Mathf.RoundToInt(p.x * 10000f) & 0x1FFFFF) << 42)
                 | ((long)(Mathf.RoundToInt(p.y * 10000f) & 0x1FFFFF) << 21)
                 | (long)(Mathf.RoundToInt(p.z * 10000f) & 0x1FFFFF);
        }

        private static float Smooth(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / (edge1 - edge0));
            return t * t * (3f - 2f * t);
        }

        /// <summary>Drops a job's GPU copy, if it made one.</summary>
        public static void Discard(BuildJob job)
        {
            if (job.Source != null && job.Source != job.Original)
            {
                Object.Destroy(job.Source);
            }
            job.Source = null;
        }

        /// <summary>
        /// Finds the mesh's separate pieces (welding split UV seams by position). Small pieces bound entirely to
        /// one bone get one move-and-scale fitted to their displacements instead of per-vertex bending.
        /// </summary>
        private static void MakeRigidParts(Vector3[] v, int[] tris, int[] weld, BoneWeight[] w, Matrix4x4[] bindposes,
                                           Matrix4x4[] bindInverses, string[] boneNames, float maxSize, Vector3[] deltas,
                                           float[] regions, Vector3[] bustDeltas, Vector3[] midDeltas, List<RigidPart> parts)
        {
            int n = v.Length;
            if (maxSize <= 0f)
            {
                return;
            }

            // Only on the forearms and hands (watches, bracelets): pockets and patches on the torso bend with the cloth.
            var wristBone = new bool[boneNames.Length];
            bool any = false;
            for (int i = 0; i < boneNames.Length; i++)
            {
                string name = boneNames[i];
                wristBone[i] = name != null && (name.Contains("Forearm") || name.Contains("Palm") || name.Contains("Digit"));
                any |= wristBone[i];
            }
            if (!any)
            {
                return;
            }

            // Union the triangles over the welded vertices.
            var parent = new int[n];
            for (int i = 0; i < n; i++)
            {
                parent[i] = i;
            }
            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                Union(parent, weld[tris[t]], weld[tris[t + 1]]);
                Union(parent, weld[tris[t]], weld[tris[t + 2]]);
            }

            var groups = new Dictionary<int, List<int>>();
            for (int i = 0; i < n; i++)
            {
                int root = Find(parent, weld[i]);
                if (!groups.TryGetValue(root, out var list))
                {
                    groups[root] = list = new List<int>();
                }
                list.Add(i);
            }

            // Rigid pieces: at least 4 vertices, all fully on one wrist bone, small.
            var islands = new List<List<int>>();
            var islandBone = new List<int>();
            var islandBounds = new List<Bounds>();
            foreach (var list in groups.Values)
            {
                if (list.Count < 4)
                {
                    continue;
                }
                int bone = w[list[0]].boneIndex0;
                if (bone < 0 || bone >= wristBone.Length || !wristBone[bone])
                {
                    continue;
                }
                var bounds = new Bounds(v[list[0]], Vector3.zero);
                bool rigid = true;
                foreach (int i in list)
                {
                    if (w[i].boneIndex0 != bone || w[i].weight0 < 0.98f)
                    {
                        rigid = false;
                        break;
                    }
                    bounds.Encapsulate(v[i]);
                }
                if (rigid && bounds.size.magnitude <= maxSize)
                {
                    islands.Add(list);
                    islandBone.Add(bone);
                    islandBounds.Add(bounds);
                }
            }

            // Pieces that touch on the same bone (a watch's strap, case and glass) move together, or they split apart.
            int k = islands.Count;
            var cluster = new int[k];
            for (int i = 0; i < k; i++)
            {
                cluster[i] = i;
            }
            for (int i = 0; i < k; i++)
            {
                var grown = islandBounds[i];
                grown.Expand(0.006f);
                for (int j = i + 1; j < k; j++)
                {
                    if (islandBone[i] == islandBone[j] && grown.Intersects(islandBounds[j]))
                    {
                        Union(cluster, i, j);
                    }
                }
            }
            var clusters = new Dictionary<int, List<int>>();
            for (int i = 0; i < k; i++)
            {
                int root = Find(cluster, i);
                if (!clusters.TryGetValue(root, out var members))
                {
                    clusters[root] = members = new List<int>();
                }
                members.Add(i);
            }

            foreach (var members in clusters.Values)
            {
                var bounds = islandBounds[members[0]];
                foreach (int i in members)
                {
                    bounds.Encapsulate(islandBounds[i]);
                }
                if (bounds.size.magnitude <= maxSize)
                {
                    var verts = new List<int>();
                    foreach (int i in members)
                    {
                        verts.AddRange(islands[i]);
                    }
                    parts.Add(FitPart(verts, islandBone[members[0]], bounds, v, bindposes, bindInverses, deltas, regions,
                                      bustDeltas, midDeltas));
                }
                else
                {
                    // Too big to be one rigid thing (a whole sleeve cuff and more): keep each piece rigid on its own.
                    foreach (int i in members)
                    {
                        parts.Add(FitPart(islands[i], islandBone[i], islandBounds[i], v, bindposes, bindInverses, deltas, regions,
                                          bustDeltas, midDeltas));
                    }
                }
            }
        }

        /// <summary>
        /// Least-squares move + uniform scale from a piece's rest shape to its reshaped one, applied to it. The whole
        /// piece goes into the region most of it is in, so one slider moves it and it stays in one piece.
        /// </summary>
        private static RigidPart FitPart(List<int> list, int bone, Bounds bounds, Vector3[] v, Matrix4x4[] bindposes,
                                         Matrix4x4[] bindInverses, Vector3[] deltas, float[] regions, Vector3[] bustDeltas,
                                         Vector3[] midDeltas)
        {
            const int rc = Regions.Count;
            var share = new float[rc];
            foreach (int i in list)
            {
                for (int r = 0; r < rc; r++)
                {
                    share[r] += regions[i * rc + r];
                }
            }
            int region = Regions.Wrists;
            for (int r = 0; r < rc; r++)
            {
                if (share[r] > share[region])
                {
                    region = r;
                }
            }

            Vector3 cs = Vector3.zero, cd = Vector3.zero;
            foreach (int i in list)
            {
                cs += v[i];
                cd += v[i] + deltas[i];
            }
            cs /= list.Count;
            cd /= list.Count;
            double num = 0, den = 0;
            foreach (int i in list)
            {
                Vector3 a = v[i] - cs, b = v[i] + deltas[i] - cd;
                num += Vector3.Dot(a, b);
                den += a.sqrMagnitude;
            }
            float scale = den > 1e-12 ? Mathf.Clamp((float)(num / den), 0.85f, 1.05f) : 1f;

            bool valid = bone >= 0 && bone < bindposes.Length;
            var part = new RigidPart
            {
                Bone = bone, Bind = valid ? bindposes[bone] : Matrix4x4.identity,
                BindInverse = valid ? bindInverses[bone] : Matrix4x4.identity, Center = cs, TargetCenter = cd, Scale = scale, Bounds = bounds,
                Region = region
            };
            foreach (int i in list)
            {
                deltas[i] = part.Apply(v[i]) - v[i];
                bustDeltas[i] = Vector3.zero;
                if (midDeltas != null)
                {
                    midDeltas[i] = Vector3.zero;
                }
                for (int r = 0; r < rc; r++)
                {
                    regions[i * rc + r] = r == region ? 1f : 0f;
                }
            }
            return part;
        }

        private static int Find(int[] parent, int i)
        {
            while (parent[i] != i)
            {
                parent[i] = parent[parent[i]];
                i = parent[i];
            }
            return i;
        }

        private static void Union(int[] parent, int a, int b)
        {
            a = Find(parent, a);
            b = Find(parent, b);
            if (a != b)
            {
                parent[b] = a;
            }
        }
    }
}
