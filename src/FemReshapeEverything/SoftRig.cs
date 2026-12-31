using System;
using System.Collections.Generic;
using EFT;
using UnityEngine;

namespace FemReshapeEverything
{
    /// <summary>
    /// Where a template's helper bones sit: for each breast and each buttock a pivot inside the body behind it, and the
    /// lever from the pivot to the part's core at full size. Template space; a helper's axes are the template's.
    /// </summary>
    internal sealed class RigLayout
    {
        public readonly Vector3[] Pivot = new Vector3[SoftRig.Helpers];
        public readonly Vector3[] Lever = new Vector3[SoftRig.Helpers];
        // Each helper at rest, in its parent bone's space.
        public readonly Matrix4x4[] RestLocal = new Matrix4x4[SoftRig.Helpers];
        // The parent bones' template bind poses.
        public readonly Matrix4x4[] ParentBind = new Matrix4x4[SoftRig.Helpers];
        // The most the bust (the made shape's bust and the added sculpt) moves any template point, at strength 1.
        public float BustScale;
    }

    /// <summary>
    /// A helper bone's change from rest, in its own space (template axes, origin at its pivot): scaled, then turned,
    /// then moved.
    /// </summary>
    internal struct HelperPose
    {
        public Vector3 Move;
        public Quaternion Turn;
        public Vector3 Scale;

        public static readonly HelperPose Rest = new HelperPose { Turn = Quaternion.identity, Scale = Vector3.one };

        public bool Same(HelperPose other)
        {
            return (Move - other.Move).sqrMagnitude < 1e-10f && Quaternion.Dot(Turn, other.Turn) > 0.9999999f
                && (Scale - other.Scale).sqrMagnitude < 1e-10f;
        }
    }

    /// <summary>
    /// Helper bones for the bust and butt, as the body mods of games made with them work: every reshaped mesh on a
    /// character (skin, clothing, gear) is skinned partly to the same few bones behind each breast and buttock, so moving
    /// those bones shapes the bust and butt and moves them in jiggle, and everything worn over them follows smoothly.
    /// The weights come from how much the reshape moves each point, so meshes made without such bones get them too.
    /// Each helper is a root (the shape sliders and gear press) with a child (the jiggle), which meshes are skinned to.
    /// At rest each helper sits exactly where its parent bone's bind pose puts it, so a mesh looks as before until a
    /// helper moves.
    /// </summary>
    internal static class SoftRig
    {
        public const int Helpers = 4;
        public const int BustL = 0, BustR = 1, ButtL = 2, ButtR = 3;
        public const string ChestBone = "Base HumanSpine3";
        public const string PelvisBone = "Base HumanPelvis";
        public const string NamePrefix = "FemReshape ";
        private static readonly string[] Names = { "FemReshape BustL", "FemReshape BustR", "FemReshape ButtL", "FemReshape ButtR" };

        // A mesh's weight on these bones is what the bust or butt helpers take a share of; arms, neck and legs keep theirs.
        private static readonly string[] BustFamily = { "Base HumanSpine1", "Base HumanSpine2", "Base HumanSpine3", "Base HumanRibcage" };
        private static readonly string[] ButtFamily = { PelvisBone };
        // Hand-made butt weights lie on the lower glute too, which EFT skins mostly to the thighs: half of that goes along.
        private static readonly string[] ThighBones = { "Base HumanLThigh1", "Base HumanRThigh1", "Base HumanLThigh2", "Base HumanRThigh2" };
        private const float ThighShare = 0.5f;

        // How far inside the body each pivot is from the surface it turns.
        private const float BustDepth = 0.03f;
        private const float ButtDepth = 0.05f;
        // Points farther than this from their pivot fade off the helpers over the next span, so gear hanging well in
        // front of the chest or behind the hips keeps to the body bones instead of swinging with a turn.
        private const float BustReach = 0.12f, ButtReach = 0.15f, ReachFade = 0.08f;
        private const int FillPasses = 32, SmoothPasses = 32;
        // Hand-made weights are smooth already: only a few passes, to close seams between the template's triangles.
        private const int HandMadePasses = 12;

        public static string ParentOf(int helper)
        {
            return helper < ButtL ? ChestBone : PelvisBone;
        }

        public static bool IsHelper(Transform t)
        {
            return t != null && t.name.StartsWith(NamePrefix, StringComparison.Ordinal);
        }

        /// <summary>How much of a point goes with its breast's helper, from how much the bust moves it (as a share of the most).</summary>
        public static float BustWeight(float share)
        {
            float t = Mathf.Clamp01((share - 0.03f) / 0.5f);
            return t * t * (3f - 2f * t);
        }

        /// <summary>How much of a point goes with its buttock's helper, from its butt region weight.</summary>
        public static float ButtWeight(float region)
        {
            float t = Mathf.Clamp01((region - 0.2f) / 0.6f);
            return t * t * (3f - 2f * t);
        }

        // ---- template ----

        /// <summary>The helpers' places on a built template (regions and sides known); null without chest and pelvis bones.</summary>
        public static RigLayout Layout(FemTemplate t)
        {
            if (!t.RefBindposes.TryGetValue(ChestBone, out var chestBind) || !t.RefBindposes.TryGetValue(PelvisBone, out var pelvisBind))
            {
                return null;
            }
            const int rc = Regions.Count;
            int n = t.Pos.Length;
            var layout = new RigLayout();
            var amount = new float[n];
            for (int i = 0; i < n; i++)
            {
                amount[i] = BustAmount(t, i);
                layout.BustScale = Mathf.Max(layout.BustScale, amount[i]);
            }

            var sumW = new float[Helpers];
            var sumPos = new Vector3[Helpers];
            var sumTip = new Vector3[Helpers];
            for (int i = 0; i < n; i++)
            {
                float right = t.RightShare(t.Pos[i]);
                float bust = layout.BustScale > 1e-5f ? BustWeight(amount[i] / layout.BustScale) : 0f;
                float butt = ButtWeight(t.Region[i * rc + Regions.Butt]);
                Vector3 bustTip = t.Pos[i] + t.Delta[i] * t.Region[i * rc + Regions.Bust] + (t.BustDelta != null ? t.BustDelta[i] : Vector3.zero);
                Vector3 buttTip = t.Pos[i] + t.Delta[i] * t.Region[i * rc + Regions.Butt];
                if (t.Helper != null)
                {
                    // Hand-made weights place the helpers where they were made for.
                    for (int h = 0; h < Helpers; h++)
                    {
                        Add(h, t.Helper[i * Helpers + h], t.Pos[i], h < ButtL ? bustTip : buttTip);
                    }
                    continue;
                }
                Add(BustL, bust * (1f - right), t.Pos[i], bustTip);
                Add(BustR, bust * right, t.Pos[i], bustTip);
                Add(ButtL, butt * (1f - right), t.Pos[i], buttTip);
                Add(ButtR, butt * right, t.Pos[i], buttTip);
            }

            void Add(int h, float w, Vector3 pos, Vector3 tip)
            {
                // Squared, so the core counts most and the wide edges do not pull the pivot toward the middle.
                w *= w;
                sumW[h] += w;
                sumPos[h] += pos * w;
                sumTip[h] += tip * w;
            }

            // Without a bust or butt the helpers sit at their parent bone and nothing is skinned to them.
            Vector3 chest = Inverse(chestBind).MultiplyPoint3x4(Vector3.zero);
            Vector3 pelvis = Inverse(pelvisBind).MultiplyPoint3x4(Vector3.zero);
            for (int h = 0; h < Helpers; h++)
            {
                bool bust = h < ButtL;
                if (sumW[h] > 1e-8f)
                {
                    Vector3 surface = sumPos[h] / sumW[h];
                    // The body faces -y: the bust's pivot is behind its surface, the butt's in front of its own.
                    layout.Pivot[h] = surface + new Vector3(0f, bust ? BustDepth : -ButtDepth, 0f);
                    layout.Lever[h] = sumTip[h] / sumW[h] - layout.Pivot[h];
                }
                else
                {
                    layout.Pivot[h] = bust ? chest : pelvis;
                    layout.Lever[h] = new Vector3(0f, bust ? -0.1f : 0.1f, 0f);
                }
                layout.ParentBind[h] = bust ? chestBind : pelvisBind;
                layout.RestLocal[h] = layout.ParentBind[h] * Matrix4x4.Translate(layout.Pivot[h]);
            }
            return layout;
        }

        /// <summary>How far the bust moves a template point at strength 1: the made shape's bust share plus the added sculpt.</summary>
        private static float BustAmount(FemTemplate t, int i)
        {
            float made = t.Delta[i].magnitude * t.Region[i * Regions.Count + Regions.Bust];
            return made + (t.BustDelta != null ? t.BustDelta[i].magnitude : 0f);
        }

        // ---- meshes ----

        /// <summary>
        /// Any thread: the mesh's skin weights with the helpers' shares added, and its bind poses with the helpers' after
        /// its own (null when the mesh gets no helpers: first-person hands, no skin weights, or a template without them).
        /// Every other mesh gets all four helpers, even with nothing on them, so its variants all take the same bones.
        /// </summary>
        public static void Skin(BuildJob job)
        {
            job.RigWeights = null;
            job.RigBindposes = null;
            var layout = job.Template.Rig;
            int n = job.Vertices.Length;
            if (layout == null || job.Hands || job.Weights == null || job.Weights.Length != n || job.BoneNames == null
                || job.Deltas == null || job.Deltas.Length != n)
            {
                return;
            }
            int bones = job.Bindposes.Length;
            var bustFamily = new float[bones];
            var buttFamily = new float[bones];
            var template = job.Template;
            bool handMade = template.Helper != null && job.SampleTri != null && job.SampleTri.Length == n
                            && job.SampleBary != null && job.SampleBary.Length == n;
            int chest = -1, pelvis = -1;
            for (int b = 0; b < bones && b < job.BoneNames.Length; b++)
            {
                string name = job.BoneNames[b];
                if (name == null)
                {
                    continue;
                }
                bustFamily[b] = Array.IndexOf(BustFamily, name) >= 0 ? 1f : 0f;
                buttFamily[b] = Array.IndexOf(ButtFamily, name) >= 0 ? 1f : handMade && Array.IndexOf(ThighBones, name) >= 0 ? ThighShare : 0f;
                if (chest < 0 && name == ChestBone)
                {
                    chest = b;
                }
                if (pelvis < 0 && name == PelvisBone)
                {
                    pelvis = b;
                }
            }

            var bindposes = new Matrix4x4[bones + Helpers];
            Array.Copy(job.Bindposes, bindposes, bones);
            for (int h = 0; h < Helpers; h++)
            {
                int parent = h < ButtL ? chest : pelvis;
                // The mesh's own bind pose of the parent bone when it has one, so the helper matches that bone exactly.
                var parentBind = parent >= 0 ? job.Bindposes[parent] : layout.ParentBind[h] * job.ToTemplate;
                bindposes[bones + h] = Inverse(layout.RestLocal[h]) * parentBind;
            }

            // Each vertex's share for the bust and butt helpers, then smoothed over the mesh as skin weights are, so a
            // point the reshape happens to miss does not tear away from its neighbours.
            const int rc = Regions.Count;
            float toShare = layout.BustScale > 1e-6f ? 1f / (MeshBuilder.MaxScale * layout.BustScale) : 0f;
            var bustShare = new float[n];
            var buttShare = new float[n];
            var rightShare = new float[n];
            var buttRight = new float[n];
            var nearBust = new float[n];
            var nearButt = new float[n];
            bool perBone = job.BoneToTemplate != null;
            for (int i = 0; i < n; i++)
            {
                float sum = 0f;
                for (int r = 0; r < rc; r++)
                {
                    sum += job.Regions[i * rc + r];
                }
                if (sum <= 0f)
                {
                    continue; // not on the body
                }
                float made = job.Deltas[i].magnitude * (job.Regions[i * rc + Regions.Bust] / sum);
                float added = job.BustDeltas != null ? job.BustDeltas[i].magnitude : 0f;
                float bust = BustWeight((made + added) * toShare);
                float fade = job.SampleFade != null && job.SampleFade.Length == n ? job.SampleFade[i] : 1f;
                float butt = ButtWeight(job.Regions[i * rc + Regions.Butt] / sum) * fade;
                var toTemplate = perBone ? MeshBuilder.BlendBones(job.BoneToTemplate, job.ToTemplate, job.Weights[i]) : job.ToTemplate;
                Vector3 p = toTemplate.MultiplyPoint3x4(job.Vertices[i]);
                float right = template.RightShare(p);
                rightShare[i] = buttRight[i] = right;
                if (handMade)
                {
                    // The field's weights where the vertex landed on the template, faded as the reshape is.
                    int tri = job.SampleTri[i];
                    Vector3 bary = job.SampleBary[i];
                    float bl = template.HelperAt(BustL, tri, bary), br = template.HelperAt(BustR, tri, bary);
                    float gl = template.HelperAt(ButtL, tri, bary), gr = template.HelperAt(ButtR, tri, bary);
                    bust = Mathf.Clamp01(bl + br) * fade;
                    butt = Mathf.Clamp01(gl + gr) * fade;
                    if (bl + br > 1e-4f)
                    {
                        rightShare[i] = br / (bl + br);
                    }
                    if (gl + gr > 1e-4f)
                    {
                        buttRight[i] = gr / (gl + gr);
                    }
                }
                nearBust[i] = Near(p, layout.Pivot[BustL], layout.Pivot[BustR], right, BustReach);
                nearButt[i] = Near(p, layout.Pivot[ButtL], layout.Pivot[ButtR], right, ButtReach);
                bustShare[i] = bust * nearBust[i];
                buttShare[i] = butt * nearButt[i];
            }
            if (job.Triangles != null)
            {
                var weld = MeshBuilder.Weld(job.Vertices);
                if (!handMade)
                {
                    Smooth(bustShare, job.Triangles, weld, FillPasses, true);
                    Smooth(buttShare, job.Triangles, weld, FillPasses, true);
                }
                Smooth(bustShare, job.Triangles, weld, handMade ? HandMadePasses : SmoothPasses, false);
                Smooth(buttShare, job.Triangles, weld, handMade ? HandMadePasses : SmoothPasses, false);
                // Smoothing spreads the shares, so they are held to the helpers' reach again (and off what is not body).
                for (int i = 0; i < n; i++)
                {
                    bustShare[i] *= nearBust[i];
                    buttShare[i] *= nearButt[i];
                }
            }

            var weights = (BoneWeight[])job.Weights.Clone();
            var index = new int[6];
            var weight = new float[6];
            int onBust = 0, onButt = 0;
            for (int i = 0; i < n; i++)
            {
                float bust = bustShare[i], butt = buttShare[i];
                if (bust < 1e-3f && butt < 1e-3f)
                {
                    continue;
                }
                var w = weights[i];
                if (bust >= 1e-3f && AddHelper(ref w, bustFamily, bones + BustL, bones + BustR, bust, rightShare[i], index, weight))
                {
                    onBust++;
                }
                if (butt >= 1e-3f && AddHelper(ref w, buttFamily, bones + ButtL, bones + ButtR, butt, buttRight[i], index, weight))
                {
                    onButt++;
                }
                weights[i] = w;
            }
            job.RigWeights = weights;
            job.RigBindposes = bindposes;
            job.RigCounts = new Vector2Int(onBust, onButt);
        }

        /// <summary>
        /// Evens out per-vertex values over the mesh's edges: each pass moves every vertex halfway to the mean of its
        /// neighbours, or with fill only raises it, which closes dips without lowering peaks. Vertices at the same place
        /// (split at seams) count as one, so seams stay closed.
        /// </summary>
        private static void Smooth(float[] values, int[] tris, int[] weld, int passes, bool fill)
        {
            int n = values.Length;
            var sum = new float[n];
            var count = new int[n];
            for (int pass = 0; pass < passes; pass++)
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
                    float va = values[a], vb = values[b], vc = values[c];
                    sum[a] += vb + vc; count[a] += 2;
                    sum[b] += va + vc; count[b] += 2;
                    sum[c] += va + vb; count[c] += 2;
                }
                for (int i = 0; i < n; i++)
                {
                    int k = weld[i];
                    if (k == i && count[i] > 0)
                    {
                        float mean = sum[i] / count[i];
                        values[i] = fill ? Mathf.Max(values[i], mean) : 0.5f * values[i] + 0.5f * mean;
                    }
                }
                for (int i = 0; i < n; i++)
                {
                    values[i] = values[weld[i]];
                }
            }
        }

        /// <summary>1 within reach of the pivot on the point's side, fading to 0 over ReachFade beyond it.</summary>
        private static float Near(Vector3 p, Vector3 left, Vector3 right, float rightShare, float reach)
        {
            float d = Mathf.Lerp((p - left).magnitude, (p - right).magnitude, rightShare);
            float t = Mathf.Clamp01((d - reach) / ReachFade);
            return 1f - t * t * (3f - 2f * t);
        }

        /// <summary>
        /// Moves share h of a vertex's weight on the family bones (times each bone's part in the family) onto a pair of
        /// helpers (split by side), then keeps the four biggest weights. Returns false when the vertex has no weight on
        /// the family.
        /// </summary>
        private static bool AddHelper(ref BoneWeight w, float[] family, int left, int right, float h, float rightShare,
                                      int[] index, float[] weight)
        {
            index[0] = w.boneIndex0; weight[0] = w.weight0;
            index[1] = w.boneIndex1; weight[1] = w.weight1;
            index[2] = w.boneIndex2; weight[2] = w.weight2;
            index[3] = w.boneIndex3; weight[3] = w.weight3;
            float moved = 0f;
            for (int k = 0; k < 4; k++)
            {
                if (weight[k] > 0f && index[k] >= 0 && index[k] < family.Length && family[index[k]] > 0f)
                {
                    float share = h * family[index[k]];
                    moved += weight[k] * share;
                    weight[k] *= 1f - share;
                }
            }
            if (moved <= 1e-4f)
            {
                return false;
            }
            index[4] = left; weight[4] = moved * (1f - rightShare);
            index[5] = right; weight[5] = moved * rightShare;
            // Biggest first (six entries: a plain insertion sort).
            for (int a = 1; a < 6; a++)
            {
                for (int b = a; b > 0 && weight[b] > weight[b - 1]; b--)
                {
                    (weight[b], weight[b - 1]) = (weight[b - 1], weight[b]);
                    (index[b], index[b - 1]) = (index[b - 1], index[b]);
                }
            }
            float total = weight[0] + weight[1] + weight[2] + weight[3];
            if (total <= 0f)
            {
                return false;
            }
            float s = 1f / total;
            w = new BoneWeight
            {
                boneIndex0 = weight[0] > 0f ? index[0] : 0, weight0 = weight[0] * s,
                boneIndex1 = weight[1] > 0f ? index[1] : 0, weight1 = weight[1] * s,
                boneIndex2 = weight[2] > 0f ? index[2] : 0, weight2 = weight[2] * s,
                boneIndex3 = weight[3] > 0f ? index[3] : 0, weight3 = weight[3] * s
            };
            return true;
        }

        /// <summary>An affine matrix inverted, in plain math (usable off the main thread and outside the game).</summary>
        public static Matrix4x4 Inverse(Matrix4x4 m)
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
            r.m03 = -(r.m00 * m.m03 + r.m01 * m.m13 + r.m02 * m.m23);
            r.m13 = -(r.m10 * m.m03 + r.m11 * m.m13 + r.m12 * m.m23);
            r.m23 = -(r.m20 * m.m03 + r.m21 * m.m13 + r.m22 * m.m23);
            return r;
        }

        // ---- shape ----

        /// <summary>The settings that pose the helpers, for one character.</summary>
        internal sealed class ShapeInput
        {
            public float Lift, Spacing, Projection; // -1 to 1, 0 as made
            public float Press;                     // 0 to 1
            public float BustTurn;                  // how much of the turning and scaling applies (0 flat chest, 1 a bust)
            public float BustMove;                  // how far the bust is moved, with its size
            public float ButtLift, ButtProjection;  // -1 to 1
            public float ButtTurn;
        }

        // At the ends of the sliders.
        private const float LiftAngle = 11f, LiftRaise = 0.006f;
        private const float SpacingAngle = 9f, SpacingMove = 0.012f;
        private const float ProjectDepth = 0.3f, ProjectWidth = 0.1f;
        private const float PressDepth = 0.35f, PressRaise = 0.012f, PressInward = 0.008f;
        private const float ButtLiftAngle = 10f, ButtLiftRaise = 0.006f;
        private const float ButtProjectDepth = 0.25f, ButtProjectWidth = 0.08f;

        /// <summary>The helpers' shape poses for one character's settings.</summary>
        public static void Shape(ShapeInput s, HelperPose[] into)
        {
            for (int side = 0; side < 2; side++)
            {
                // Toward the middle is +x on the left breast, -x on the right.
                float inward = side == 0 ? 1f : -1f;
                float turn = s.BustTurn, move = s.BustMove;
                // Lift turns the breast up around its pivot: the lever points forward (-y), so a turn about x by a
                // negative angle raises it.
                var lift = Quaternion.AngleAxis(-LiftAngle * s.Lift * turn, Vector3.right);
                // Spacing turns it outward (apart) or inward and moves it the same way.
                var yaw = Quaternion.AngleAxis(-inward * SpacingAngle * s.Spacing * turn, Vector3.forward);
                float project = s.Projection * turn;
                float press = s.Press * turn;
                var scale = new Vector3(1f - ProjectWidth * project, (1f + ProjectDepth * project) * (1f - PressDepth * press),
                                        1f - ProjectWidth * project);
                var offset = new Vector3(-inward * SpacingMove * s.Spacing * move + inward * PressInward * s.Press * move, 0f,
                                         LiftRaise * s.Lift * move + PressRaise * s.Press * move);
                into[BustL + side] = new HelperPose { Move = offset, Turn = yaw * lift, Scale = scale };

                float buttTurn = s.ButtTurn;
                // The butt's lever points back (+y): a positive turn about x raises it.
                var buttLift = Quaternion.AngleAxis(ButtLiftAngle * s.ButtLift * buttTurn, Vector3.right);
                float buttProject = s.ButtProjection * buttTurn;
                into[ButtL + side] = new HelperPose
                {
                    Move = new Vector3(0f, 0f, ButtLiftRaise * s.ButtLift * buttTurn),
                    Turn = buttLift,
                    Scale = new Vector3(1f - ButtProjectWidth * buttProject, 1f + ButtProjectDepth * buttProject,
                                        1f - ButtProjectWidth * buttProject)
                };
            }
        }

        // ---- characters ----

        /// <summary>One skeleton's helper bones, their shape poses and their jiggle.</summary>
        internal sealed class Rig
        {
            public Transform Pelvis;
            public Transform Chest;
            public RigLayout Layout;
            public readonly Transform[] Roots = new Transform[Helpers];
            // The jiggle children, which meshes are skinned to.
            public readonly Transform[] Bones = new Transform[Helpers];
            public readonly Vector3[] RestPos = new Vector3[Helpers];
            public readonly Quaternion[] RestRot = new Quaternion[Helpers];
            public readonly HelperPose[] Shape = new HelperPose[Helpers];
            public readonly HelperPose[] Applied = new HelperPose[Helpers];
            public bool HasApplied;
            // Upper arm and forearm, left then right.
            public readonly Transform[] Arms = new Transform[4];
            public readonly BustSpring[] Springs = { new BustSpring(), new BustSpring(), new BustSpring(), new BustSpring() };
            public readonly Vector3[] Push = new Vector3[2];
            public readonly List<SkinnedMeshRenderer> Renderers = new List<SkinnedMeshRenderer>();
            public PlayerBody Body;
            public float Fade;
            public float LastSeen = -100f;
            public bool Moving;
            public bool JiggleWritten;
            // Jiggle by movement: the share in use now, eased toward what the body is doing, and what that is.
            public float MoveScale = 1f, LandUntil;
            public bool WasGrounded = true;
            public string MoveState;
            public Vector3 LastPelvis;

            public bool Alive
            {
                get
                {
                    if (Pelvis == null || Chest == null)
                    {
                        return false;
                    }
                    for (int h = 0; h < Helpers; h++)
                    {
                        if (Roots[h] == null || Bones[h] == null)
                        {
                            return false;
                        }
                    }
                    return true;
                }
            }

            /// <summary>Main thread: the helper bones under a skeleton's pelvis and chest; null if it has no chest.</summary>
            public static Rig Create(Transform pelvis, RigLayout layout)
            {
                var chest = Find(pelvis, ChestBone);
                if (chest == null)
                {
                    return null;
                }
                var rig = new Rig { Pelvis = pelvis, Chest = chest };
                for (int h = 0; h < Helpers; h++)
                {
                    var parent = h < ButtL ? chest : pelvis;
                    // A helper left on the skeleton from before (the reshape turned off and on) is used again.
                    var root = parent.Find(Names[h]);
                    if (root == null)
                    {
                        root = new GameObject(Names[h]).transform;
                        root.SetParent(parent, false);
                    }
                    var bone = root.Find(Names[h] + " Jiggle");
                    if (bone == null)
                    {
                        bone = new GameObject(Names[h] + " Jiggle").transform;
                        bone.SetParent(root, false);
                    }
                    rig.Roots[h] = root;
                    rig.Bones[h] = bone;
                }
                rig.SetLayout(layout);
                rig.Arms[0] = Find(chest, "Base HumanLUpperarm");
                rig.Arms[1] = Find(chest, "Base HumanLForearm1");
                rig.Arms[2] = Find(chest, "Base HumanRUpperarm");
                rig.Arms[3] = Find(chest, "Base HumanRForearm1");
                return rig;
            }

            public void SetLayout(RigLayout layout)
            {
                Layout = layout;
                for (int h = 0; h < Helpers; h++)
                {
                    var m = layout.RestLocal[h];
                    RestPos[h] = m.GetColumn(3);
                    RestRot[h] = Quaternion.LookRotation(m.GetColumn(2), m.GetColumn(1));
                    Roots[h].localScale = Vector3.one;
                    Shape[h] = HelperPose.Rest;
                    Bones[h].localPosition = Vector3.zero;
                    Bones[h].localRotation = Quaternion.identity;
                    Bones[h].localScale = Vector3.one;
                }
                HasApplied = false;
                ApplyShape();
                JiggleWritten = false;
                // The levers moved: the springs start again at the new tips rather than bouncing over to them.
                for (int s = 0; s < Springs.Length; s++)
                {
                    Springs[s].Reset();
                }
            }

            /// <summary>Writes the shape poses to the roots, where they changed.</summary>
            public void ApplyShape()
            {
                for (int h = 0; h < Helpers; h++)
                {
                    if (HasApplied && Applied[h].Same(Shape[h]))
                    {
                        continue;
                    }
                    var p = Shape[h];
                    Roots[h].localPosition = RestPos[h] + RestRot[h] * p.Move;
                    Roots[h].localRotation = RestRot[h] * p.Turn;
                    Roots[h].localScale = p.Scale;
                    Applied[h] = p;
                }
                HasApplied = true;
            }

            /// <summary>Puts the jiggle bones back at rest.</summary>
            public void StillJiggle()
            {
                if (!JiggleWritten)
                {
                    return;
                }
                for (int h = 0; h < Helpers; h++)
                {
                    if (Bones[h] != null)
                    {
                        Bones[h].localPosition = Vector3.zero;
                        Bones[h].localRotation = Quaternion.identity;
                    }
                }
                for (int s = 0; s < Springs.Length; s++)
                {
                    Springs[s].Reset();
                }
                Push[0] = Push[1] = Vector3.zero;
                JiggleWritten = false;
            }

            /// <summary>Removes the helper bones (the reshape turned off; no mesh is skinned to them any more).</summary>
            public void Destroy()
            {
                for (int h = 0; h < Helpers; h++)
                {
                    if (Roots[h] != null)
                    {
                        // Renamed first: it is only gone at the end of the frame, and a new rig must not find it.
                        Roots[h].name = "FemReshape (removed)";
                        UnityEngine.Object.Destroy(Roots[h].gameObject);
                    }
                }
            }

            /// <summary>
            /// Steps the springs and poses the jiggle bones. Each spring follows its part's core; where the spring is off
            /// it turns the jiggle bone around the pivot (so the tip swings and the base stays) and moves it a little
            /// along the lever. Gravity lets the bust hang toward the ground as the chest tilts, and the arms push it
            /// aside where they meet it. Moving back into the body is mostly held off.
            /// </summary>
            public void Jiggle(JiggleInput j, float dt)
            {
                for (int side = 0; side < 2; side++)
                {
                    // Arms in the way of the breast push it aside, softly so it never snaps.
                    Vector3 pushTarget = j.ArmPush > 0f ? ArmPush(BustL + side, j) : Vector3.zero;
                    Push[side] = Vector3.Lerp(Push[side], pushTarget, 1f - Mathf.Exp(-dt * 20f));
                }
                for (int h = 0; h < Helpers; h++)
                {
                    bool bust = h < ButtL;
                    float amount = bust ? j.BustAmount : j.ButtAmount;
                    var root = Roots[h];
                    Vector3 lever = Layout.Lever[h];
                    Vector3 tip = root.TransformPoint(lever);
                    Vector3 offset = Springs[h].Update(tip, dt, j.Speed, j.Damping);
                    if (Springs[h].Restarted != null)
                    {
                        j.Restarted = Springs[h].Restarted;
                        Springs[h].Restarted = null;
                    }
                    Vector3 local = root.InverseTransformVector(offset) * amount;
                    if (bust)
                    {
                        // Hangs toward the ground as the chest leans or lies down (nothing while upright).
                        Vector3 down = root.InverseTransformDirection(Vector3.down);
                        local += (down - new Vector3(0f, 0f, -1f)) * j.Sag;
                        local += root.InverseTransformVector(Push[h - BustL]) * j.ArmPush;
                    }
                    float length = local.magnitude;
                    if (length > 1e-6f)
                    {
                        local *= j.Max * (float)Math.Tanh(length / j.Max) / length;
                    }
                    // Into the body (+y behind the bust, -y in front of the butt): mostly held off.
                    float inside = bust ? local.y : -local.y;
                    if (inside > 0f)
                    {
                        local.y -= (bust ? 1f : -1f) * inside * 0.7f;
                    }
                    local *= Fade;
                    Pose(h, local);
                }
                JiggleWritten = true;
            }

            /// <summary>The jiggle bone placed so the part's tip is moved by local (helper space).</summary>
            private void Pose(int h, Vector3 local)
            {
                Vector3 lever = Layout.Lever[h];
                float reach = lever.magnitude;
                if (reach < 1e-4f)
                {
                    return;
                }
                Vector3 u = lever / reach;
                float radial = Vector3.Dot(local, u);
                Vector3 across = local - u * radial;
                float swing = across.magnitude;
                var turn = Quaternion.identity;
                if (swing > 1e-6f)
                {
                    turn = Quaternion.AngleAxis(swing / reach * Mathf.Rad2Deg, Vector3.Cross(u, across / swing));
                }
                Bones[h].localRotation = turn;
                Bones[h].localPosition = u * (radial * 0.7f);
            }

            /// <summary>How far the arms push a breast's core aside (world space), at most 3 cm.</summary>
            private Vector3 ArmPush(int h, JiggleInput j)
            {
                var root = Roots[h];
                Vector3 core = root.TransformPoint(Layout.Lever[h] * 0.6f);
                float radius = 0.035f + 0.02f * Mathf.Min(j.BustSize, 1.5f);
                Vector3 push = Vector3.zero;
                for (int arm = 0; arm < 2; arm++)
                {
                    var upper = Arms[arm * 2];
                    var fore = Arms[arm * 2 + 1];
                    if (upper == null || fore == null)
                    {
                        continue;
                    }
                    Vector3 a = upper.position, b = fore.position;
                    Vector3 ab = b - a;
                    float t = Mathf.Clamp01(Vector3.Dot(core - a, ab) / Mathf.Max(ab.sqrMagnitude, 1e-6f));
                    Vector3 away = core - (a + ab * t);
                    float d = away.magnitude;
                    float reach = radius + ArmRadius;
                    if (d < reach && d > 1e-4f)
                    {
                        push += away / d * (reach - d);
                    }
                }
                return Vector3.ClampMagnitude(push, 0.03f);
            }

            private const float ArmRadius = 0.045f;
        }

        /// <summary>One character's jiggle settings for a frame.</summary>
        internal sealed class JiggleInput
        {
            public float BustAmount, ButtAmount, BustSize;
            public float Speed, Damping, Max;
            public float Sag;     // m per unit of tilt
            public float ArmPush; // 0 to 1
            public string Restarted;
        }

        /// <summary>A bone by name anywhere under root (root included).</summary>
        public static Transform Find(Transform root, string name)
        {
            if (root == null)
            {
                return null;
            }
            if (root.name == name)
            {
                return root;
            }
            int childCount = root.childCount;
            for (int i = 0; i < childCount; i++)
            {
                var found = Find(root.GetChild(i), name);
                if (found != null)
                {
                    return found;
                }
            }
            return null;
        }

        /// <summary>The pelvis of the skeleton a bone belongs to: the bone or a parent of it; null if none.</summary>
        public static Transform PelvisOf(Transform bone)
        {
            for (var t = bone; t != null; t = t.parent)
            {
                if (t.name == PelvisBone)
                {
                    return t;
                }
            }
            return null;
        }
    }
}
