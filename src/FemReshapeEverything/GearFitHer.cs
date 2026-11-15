using System;
using System.Collections.Generic;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace FemReshapeEverything
{
    /// <summary>
    /// A body Retarged System has retargeted: another character drawn on her own skeleton, the game's gear bound to copies
    /// of its bones that follow hers and placed and scaled for her. Her meshes are the body that gives way to the gear, and
    /// with Fit gear to body the vests, rigs and packs follow her shape: each point keeps the clearance it has off the game's
    /// body as clearance off hers. Both bodies are read as the outline of the torso around the spine, row by row (its convex
    /// hull, so cloth spans a cleavage or the small of the back as it would). A pack moves as one piece, by what its back
    /// panel needs.
    /// </summary>
    internal static partial class GearFit
    {
        // The outlines: rows this far apart, each from the points this far above and below it, read in this many directions.
        private const float FollowRow = 0.01f, FollowBand = 0.015f;
        private const int FollowAround = 128;
        // A row with fewer points than this is not known.
        private const int FollowLeast = 8;
        // How far a point may move to follow her.
        private const float FollowMost = 0.08f;
        // Where her torso is followed: from this far below the pelvis (m), in full past the second, up to these shares of the
        // way from the pelvis to the neck (the shoulders are left to the placement).
        private const float FollowLow = 0.15f, FollowLowFull = 0.08f, FollowTop = 0.85f, FollowTopFull = 0.72f;
        // Points of a piece this near the game's body are what it rests on: a pack (or a rigid part) moves by their mean.
        private const float FollowContact = 0.05f;
        // The moves are evened out this many times, over points of the mesh this near each other (m): what the outlines leave
        // uneven, not the shape itself, which a coarse mesh would carry from the bust down to the hem.
        private const int FollowSmooth = 2;
        private const float FollowSmoothNear = 0.03f;
        // Her limbs and head, by the game's names: what lies under these joints is not her torso.
        private static readonly string[] HerLimbNames =
        {
            "Base HumanHead", "Base HumanLUpperarm", "Base HumanRUpperarm", "Base HumanLThigh1", "Base HumanRThigh1"
        };
        // The gear's bones a point follows her by: the torso's (TorsoBones, written out: the other file's fields may not be set
        // yet). Straps on the collarbones stay where the placement put them.
        private static readonly HashSet<string> FollowBones = new HashSet<string>
        {
            "Base HumanPelvis", "Base HumanSpine1", "Base HumanSpine2", "Base HumanSpine3", "Base HumanRibcage"
        };
        private static readonly int[] TorsoRegions = { Regions.Bust, Regions.Back, Regions.Waist, Regions.Hips, Regions.Shoulders, Regions.Butt, Regions.Belly };

        /// <summary>A torso's outline around its spine: per row and direction, how far out it reaches (infinity where unknown).</summary>
        private sealed class Outline
        {
            public float Bottom;
            public int Rows;
            // The lowest and highest rows read (-1 when none).
            public int First = -1, Last = -1;

            /// <summary>How far above or below the rows read the point is (0 within them).</summary>
            public float Past(Vector3 p)
            {
                if (First < 0)
                {
                    return float.PositiveInfinity;
                }
                float lo = Bottom + (First + 0.5f) * FollowRow, hi = Bottom + (Last + 0.5f) * FollowRow;
                return p.y < lo ? lo - p.y : p.y > hi ? p.y - hi : 0f;
            }

            /// <summary>The point moved up or down to the nearest row read, so it has a reach.</summary>
            public Vector3 Nearest(Vector3 p)
            {
                if (First < 0)
                {
                    return p;
                }
                float lo = Bottom + (First + 0.5f) * FollowRow, hi = Bottom + (Last + 0.5f) * FollowRow;
                return new Vector3(p.x, Mathf.Clamp(p.y, lo, hi), p.z);
            }
            public float[] Radius;
            // From the space it was read in into its torso's frame (up the spine from the pelvis).
            public Matrix4x4 Frame;

            /// <summary>How far out the torso reaches at a point's height and direction, in its frame.</summary>
            public float At(Vector3 p)
            {
                float fr = (p.y - Bottom) / FollowRow - 0.5f;
                float angle = (float)Math.Atan2(p.z, p.x);
                if (angle < 0f)
                {
                    angle += 2f * Mathf.PI;
                }
                float fa = angle / (2f * Mathf.PI) * FollowAround - 0.5f;
                int r0 = (int)Math.Floor(fr), a0 = (int)Math.Floor(fa);
                float tr = fr - r0, ta = fa - a0;
                float sum = 0f, weight = 0f;
                for (int dr = 0; dr < 2; dr++)
                {
                    int row = r0 + dr;
                    if (row < 0 || row >= Rows)
                    {
                        continue;
                    }
                    for (int da = 0; da < 2; da++)
                    {
                        int col = ((a0 + da) % FollowAround + FollowAround) % FollowAround;
                        float v = Radius[row * FollowAround + col];
                        if (float.IsInfinity(v))
                        {
                            continue;
                        }
                        float w = (dr == 0 ? 1f - tr : tr) * (da == 0 ? 1f - ta : ta);
                        sum += v * w;
                        weight += w;
                    }
                }
                return weight < 0.25f ? float.PositiveInfinity : sum / weight;
            }
        }

        private static Outline _vanilla;
        private static FemTemplate _vanillaOf;
        private static int _followLogged;

        private static bool Follows(BodyInfo info) => (info.Retargeted || info.OwnBody) && Plugin.FitGear.Value;

        private static Transform[] HerLimbs(PlayerBody body)
        {
            var limbs = new List<Transform>();
            foreach (string name in HerLimbNames)
            {
                var joint = RetargetCompat.HerBone(body, name);
                if (joint != null)
                {
                    limbs.Add(joint);
                }
            }
            return limbs.ToArray();
        }

        private static Transform[] HerThighs(PlayerBody body)
        {
            var thighs = new List<Transform>();
            foreach (string name in new[] { "Base HumanLThigh1", "Base HumanRThigh1" })
            {
                var joint = RetargetCompat.HerBone(body, name);
                if (joint != null)
                {
                    thighs.Add(joint);
                }
            }
            return thighs.ToArray();
        }

        /// <summary>Her hip joints' mean height in the torso frame, or NaN.</summary>
        private static float HipHeight(Work work, Transform[] thighs)
        {
            if (thighs == null || thighs.Length == 0)
            {
                return float.NaN;
            }
            float y = 0f;
            foreach (var t in thighs)
            {
                y += work.TorsoFrame.MultiplyPoint3x4(t.position).y;
            }
            return y / thighs.Length;
        }

        /// <summary>Which bones are any of these joints or under one.</summary>
        private static bool[] UnderAny(Transform[] bones, Transform[] joints)
        {
            var under = new bool[bones.Length];
            for (int i = 0; i < bones.Length; i++)
            {
                for (var t = bones[i]; t != null && !under[i]; t = t.parent)
                {
                    under[i] = Array.IndexOf(joints, t) >= 0;
                }
            }
            return under;
        }

        /// <summary>
        /// A point of hers that makes her torso's outline, read into the torso frame: on her torso's bones, or on her thighs'
        /// above her hip joints (her hips, which the game's body has on its pelvis).
        /// </summary>
        private static bool OutlinePoint(Work work, Target t, int i, out Vector3 p)
        {
            p = default;
            var w = t.Weights[i];
            bool torso = Share(t.TorsoBone, w) >= 0.5f;
            if (!torso && (t.HipBone == null || float.IsNaN(work.HipY) || Share(t.HipBone, w) < 0.5f))
            {
                return false;
            }
            p = work.TorsoFrame.MultiplyPoint3x4(t.World[i]);
            return torso || p.y >= work.HipY && p.y < work.HipBelow;
        }

        /// <summary>Her bones that are her head or under it (none if the retarget does not name her head).</summary>
        private static bool[] HerHeadBones(Transform[] bones, Transform herHead)
        {
            var head = new bool[bones.Length];
            if (herHead == null)
            {
                return head;
            }
            for (int i = 0; i < bones.Length; i++)
            {
                for (var t = bones[i]; t != null && !head[i]; t = t.parent)
                {
                    head[i] = t == herHead;
                }
            }
            return head;
        }

        private static bool HerTorso(Transform bone, Transform[] limbs)
        {
            for (var t = bone; t != null; t = t.parent)
            {
                if (Array.IndexOf(limbs, t) >= 0)
                {
                    return false;
                }
            }
            return bone != null;
        }

        // Her meshes whose torso/limb split was logged.
        private static readonly HashSet<string> _splitLogged = new HashSet<string>();

        private static void LogSplit(SkinnedMeshRenderer smr, Transform[] bones, bool[] torso)
        {
            if (!_splitLogged.Add(smr.name + "/" + bones.Length))
            {
                return;
            }
            var limb = new List<string>();
            int count = 0;
            for (int i = 0; i < bones.Length; i++)
            {
                if (torso[i])
                {
                    count++;
                }
                else if (bones[i] != null)
                {
                    limb.Add(bones[i].name);
                }
            }
            Plugin.Log.LogInfo($"Her torso split: {smr.name}: {count} of {bones.Length} bone(s) torso; limb or head: "
                + (limb.Count > 0 ? string.Join(", ", limb) : "none"));
        }

        /// <summary>The game's body as made (the field's body template), as an outline; read once, on the main thread.</summary>
        private static Outline VanillaOutline()
        {
            if (!Plugin.Templates.TryGetValue("body", out var t) || t.Region == null
                || !t.RefBindposes.TryGetValue(SoftRig.PelvisBone, out var pelvisBind) || !t.RefBindposes.TryGetValue("Base HumanNeck", out var neckBind))
            {
                return null;
            }
            if (t == _vanillaOf)
            {
                return _vanilla;
            }
            _vanillaOf = t;
            var pelvis = pelvisBind.inverse.MultiplyPoint3x4(Vector3.zero);
            var axis = neckBind.inverse.MultiplyPoint3x4(Vector3.zero) - pelvis;
            float length = axis.magnitude;
            if (length < 0.1f)
            {
                return _vanilla = null;
            }
            var frame = Matrix4x4.TRS(pelvis, Quaternion.FromToRotation(Vector3.up, axis / length), Vector3.one).inverse;
            var points = new List<Vector3>();
            int rc = Regions.Count;
            for (int i = 0; i < t.Pos.Length; i++)
            {
                float share = 0f;
                foreach (int region in TorsoRegions)
                {
                    share += t.Region[i * rc + region];
                }
                if (share >= 0.5f)
                {
                    points.Add(frame.MultiplyPoint3x4(t.Pos[i]));
                }
            }
            _vanilla = BuildOutline(points, length);
            _vanilla.Frame = frame;
            return _vanilla;
        }

        /// <summary>Main thread: a vest's, rig's or pack's piece, and its way into the body template's space.</summary>
        private static void PrepareFollow(Shell shell, GameObject piece)
        {
            if (!TorsoSlots.TryGetValue(piece, out var slot)
                || slot != EquipmentSlot.ArmorVest && slot != EquipmentSlot.TacticalVest && slot != EquipmentSlot.Backpack)
            {
                return;
            }
            shell.Piece = piece;
            shell.Pack = slot == EquipmentSlot.Backpack;
            shell.Name = shell.Renderer.name;
            // Rigid parts move with their piece.
            if (!(shell.Renderer is SkinnedMeshRenderer smr) || shell.Weights == null || _vanillaOf == null)
            {
                return;
            }
            var src = Readable(shell.Base, false);
            var bones = smr.bones;
            if (src == null || bones.Length != src.bindposes.Length)
            {
                return;
            }
            var bindposes = src.bindposes;
            var to = new Matrix4x4[bones.Length];
            var follow = new bool[bones.Length];
            var known = new bool[bones.Length];
            Matrix4x4? any = null;
            for (int i = 0; i < bones.Length; i++)
            {
                string name = EftName(bones[i]);
                if (name != null && _vanillaOf.RefBindposes.TryGetValue(name, out var refBind))
                {
                    to[i] = refBind.inverse * bindposes[i];
                    known[i] = true;
                    any = any ?? to[i];
                    follow[i] = FollowBones.Contains(name);
                }
            }
            if (any == null)
            {
                return;
            }
            for (int i = 0; i < to.Length; i++)
            {
                if (!known[i])
                {
                    to[i] = any.Value; // game gear is made in the body's own space: every bone takes it there alike
                }
            }
            shell.ToTemplate = to;
            shell.FollowBone = follow;
        }

        /// <summary>The game's name of a bone or of the retarget's copy of it ("gear_..._Base HumanSpine3").</summary>
        private static string EftName(Transform bone)
        {
            if (bone == null)
            {
                return null;
            }
            int at = bone.name.IndexOf("Base Human", StringComparison.Ordinal);
            return at < 0 ? null : at == 0 ? bone.name : bone.name.Substring(at);
        }

        // ---- worker thread: plain math only ----

        /// <summary>Moves each vest and pack to follow her shape, into Grown; the layers and the body's give work from there.</summary>
        private static void FollowPass(Work work)
        {
            var vanilla = _vanilla;
            if (vanilla == null)
            {
                return;
            }
            var points = new List<Vector3>();
            // Which meshes wrap her is judged with her hips; then her hips count only below her torso's own lowest row, so
            // where her torso is read already the outline is as it was.
            work.HipBelow = float.PositiveInfinity;
            var cover = work.Her ? Covers(work) : null;
            work.HipBelow = work.Her ? LowestTorsoRow(work, cover) - FollowBand : float.NaN;
            foreach (var t in work.Targets)
            {
                if (cover != null && !cover.Contains(t))
                {
                    continue;
                }
                for (int i = 0; i < t.World.Length; i++)
                {
                    if (OutlinePoint(work, t, i, out var at))
                    {
                        points.Add(at);
                    }
                }
            }
            var her = BuildOutline(points, work.Length);
            var rest = new Dictionary<GameObject, Vector3>();
            var rests = new Dictionary<GameObject, int>();
            foreach (var shell in work.Shells)
            {
                if (shell.Piece == null || shell.Head || shell.Moves || shell.ToTemplate == null)
                {
                    continue;
                }
                shell.TorsoRead = ReadIn(shell, work.TorsoFrame, shell.TorsoRead);
                var moves = FollowMoves(work, shell, vanilla, her, out var contact, out int contacts);
                if (!shell.Far)
                {
                    rest[shell.Piece] = (rest.TryGetValue(shell.Piece, out var sum) ? sum : Vector3.zero) + contact;
                    rests[shell.Piece] = (rests.TryGetValue(shell.Piece, out int n) ? n : 0) + contacts;
                }
                if (!shell.Pack)
                {
                    shell.Grown = moves;
                    Followed(work, shell, MostOf(moves));
                }
            }
            // Packs, and rigid parts of anything, as one piece.
            foreach (var shell in work.Shells)
            {
                if (shell.Piece == null || shell.Head || shell.Moves || !shell.Pack && shell.ToTemplate != null
                    || !rests.TryGetValue(shell.Piece, out int n) || n == 0)
                {
                    continue;
                }
                var move = rest[shell.Piece] / n;
                shell.Grown = new Vector3[shell.Weights != null ? shell.Weights.Length : shell.Points.Length];
                for (int i = 0; i < shell.Grown.Length; i++)
                {
                    shell.Grown[i] = move;
                }
                Followed(work, shell, move.magnitude);
            }
        }

        /// <summary>
        /// Each point's move to sit as far off her torso as it sits off the game's (scaled as its bones scale it), along the
        /// way out from her spine; and the sum and count of the moves of the points it rests on.
        /// </summary>
        private static Vector3[] FollowMoves(Work work, Shell shell, Outline vanilla, Outline her, out Vector3 contact, out int contacts)
        {
            contact = Vector3.zero;
            contacts = 0;
            int n = shell.Points.Length;
            var moves = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                var p = shell.TorsoRead[i];
                float r = (float)Math.Sqrt(p.x * p.x + p.z * p.z);
                if (r < 0.01f)
                {
                    continue;
                }
                var w = shell.Weights[i];
                float fade = HeightFade(p.y, work.Length) * Math.Min(1f, Share(shell.FollowBone, w));
                if (fade <= 0f)
                {
                    continue;
                }
                float herAt = her.At(p);
                if (float.IsInfinity(herAt) && work.Her)
                {
                    // Just past her outline's ends (below her hips, above her shoulders): her nearest row, so the edge of the
                    // vest follows as the rows next to it do and is not left where it was while they come in. Only so far:
                    // the hem of a long coat does not take her hips' move all the way down.
                    float past = her.Past(p);
                    if (past < EndReach + EndFade)
                    {
                        herAt = her.At(her.Nearest(p));
                        fade *= past <= EndReach ? 1f : 1f - (past - EndReach) / EndFade;
                    }
                }
                if (float.IsInfinity(herAt))
                {
                    continue;
                }
                var toTemplate = Blend(shell.ToTemplate, w);
                var q = vanilla.Frame.MultiplyPoint3x4(toTemplate.MultiplyPoint3x4(shell.Points[i]));
                float vanillaAt = vanilla.At(q);
                if (float.IsInfinity(vanillaAt))
                {
                    continue;
                }
                float bindScale = Cbrt(Det3(toTemplate));
                float scale = bindScale > 1e-6f ? Cbrt(Det3(Blend(shell.Mats, w))) / bindScale : 1f;
                float clearance = ((float)Math.Sqrt(q.x * q.x + q.z * q.z) - vanillaAt) * scale;
                float move = Mathf.Clamp(herAt + clearance - r, -FollowMost, FollowMost) * fade;
                moves[i] = work.TorsoBack.MultiplyVector(new Vector3(p.x / r, 0f, p.z / r) * move);
                if (clearance < FollowContact * scale && fade > 0.5f)
                {
                    contact += moves[i];
                    contacts++;
                }
            }
            SmoothMoves(moves, shell);
            return moves;
        }

        // A mesh of hers wraps her torso when, on this many rows (1 cm each) anywhere the gear follows her, its torso points
        // reach this many of the directions around her spine: her top, her skin, the hips of a skirt; not a holster or a strap.
        private const int CoverSectors = 16, CoverReach = 11, CoverRows = 5;

        /// <summary>
        /// Her meshes that wrap her torso (her skin, her top): only they make her outline. A shoulder holster, a gun or a
        /// strap hangs on her torso's bones too, but off to one side, and would widen the outline the gear follows. Null
        /// when none wraps (all are read then).
        /// </summary>
        private static HashSet<Target> Covers(Work work)
        {
            var covers = new HashSet<Target>();
            int rows = Math.Max(1, (int)((FollowTop * work.Length + FollowLow) / FollowRow));
            var seen = new int[rows];
            var notes = new List<string>();
            var kept = new List<string>();
            foreach (var t in work.Targets)
            {
                Array.Clear(seen, 0, rows);
                for (int i = 0; i < t.World.Length; i++)
                {
                    if (!OutlinePoint(work, t, i, out var p))
                    {
                        continue;
                    }
                    int row = (int)((p.y + FollowLow) / FollowRow);
                    if (row < 0 || row >= rows || p.x * p.x + p.z * p.z < 1e-6f)
                    {
                        continue;
                    }
                    float angle = (float)Math.Atan2(p.z, p.x);
                    int sector = ((int)Math.Floor((angle + Mathf.PI) / (2f * Mathf.PI) * CoverSectors) % CoverSectors + CoverSectors) % CoverSectors;
                    seen[row] |= 1 << sector;
                }
                int wrapped = 0;
                foreach (int bits in seen)
                {
                    if (CountBits(bits) >= CoverReach)
                    {
                        wrapped++;
                    }
                }
                if (wrapped >= CoverRows)
                {
                    covers.Add(t);
                    kept.Add($"{t.Name} {wrapped}");
                }
                else if (Array.Exists(seen, b => b != 0))
                {
                    notes.Add($"{t.Name} {wrapped}");
                }
            }
            if (_coverLogged < 6 && notes.Count > 0)
            {
                _coverLogged++;
                Plugin.Log.LogInfo($"Her outline (rows wrapped of {rows}): wrap her torso: {string.Join(", ", kept)}; left out as not wrapping it: {string.Join(", ", notes)}");
            }
            return covers.Count > 0 ? covers : null;
        }

        private static int _coverLogged;

        private static int CountBits(int v)
        {
            int n = 0;
            for (; v != 0; v &= v - 1)
            {
                n++;
            }
            return n;
        }

        // A vest point past her outline's ends follows the nearest row up to this far (m), then less over this much more.
        private const float EndReach = 0.05f, EndFade = 0.05f;

        /// <summary>The lowest 1 cm row in which her wrapping meshes have enough torso-weighted points.</summary>
        private static float LowestTorsoRow(Work work, HashSet<Target> cover)
        {
            var count = new Dictionary<int, int>();
            foreach (var t in work.Targets)
            {
                if (cover != null && !cover.Contains(t))
                {
                    continue;
                }
                for (int i = 0; i < t.World.Length; i++)
                {
                    if (Share(t.TorsoBone, t.Weights[i]) < 0.5f)
                    {
                        continue;
                    }
                    int row = (int)Math.Floor(work.TorsoFrame.MultiplyPoint3x4(t.World[i]).y / FollowRow);
                    count[row] = (count.TryGetValue(row, out int c) ? c : 0) + 1;
                }
            }
            int lowest = int.MaxValue;
            foreach (var kv in count)
            {
                if (kv.Value >= FollowLeast && kv.Key < lowest)
                {
                    lowest = kv.Key;
                }
            }
            return lowest == int.MaxValue ? float.NegativeInfinity : lowest * FollowRow;
        }

        private static void Followed(Work work, Shell shell, float most)
        {
            if (!shell.Far)
            {
                work.FollowNote = (work.FollowNote == null ? "" : work.FollowNote + ", ") + $"{shell.Name} {most * 1000f:0} mm";
            }
        }

        private static float HeightFade(float y, float length)
        {
            float top = FollowTop * length, topFull = FollowTopFull * length;
            if (y <= -FollowLow || y >= top)
            {
                return 0f;
            }
            float low = y < -FollowLowFull ? Smooth((y + FollowLow) / (FollowLow - FollowLowFull)) : 1f;
            float high = y > topFull ? Smooth((top - y) / (top - topFull)) : 1f;
            return low * high;
        }

        /// <summary>Evens the moves out over the mesh, its seams welded, so the gear bends smoothly.</summary>
        private static void SmoothMoves(Vector3[] moves, Shell shell)
        {
            int n = moves.Length;
            var weld = new int[n];
            var first = new Dictionary<long, int>();
            for (int i = 0; i < n; i++)
            {
                var p = shell.Points[i];
                long key = ((long)Mathf.RoundToInt(p.x * 2000f) * 73856093L) ^ ((long)Mathf.RoundToInt(p.y * 2000f) * 19349663L) ^ ((long)Mathf.RoundToInt(p.z * 2000f) * 83492791L);
                if (!first.TryGetValue(key, out weld[i]))
                {
                    first[key] = weld[i] = i;
                }
            }
            var near = new List<int>[n];
            var tris = shell.Triangles;
            for (int k = 0; k + 2 < tris.Length; k += 3)
            {
                int a = weld[tris[k]], b = weld[tris[k + 1]], c = weld[tris[k + 2]];
                Link(near, shell.TorsoRead, a, b);
                Link(near, shell.TorsoRead, b, c);
                Link(near, shell.TorsoRead, c, a);
            }
            var now = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                now[weld[i]] = moves[i];
            }
            var next = new Vector3[n];
            for (int pass = 0; pass < FollowSmooth; pass++)
            {
                for (int i = 0; i < n; i++)
                {
                    if (weld[i] != i)
                    {
                        continue;
                    }
                    var list = near[i];
                    if (list == null)
                    {
                        next[i] = now[i];
                        continue;
                    }
                    var sum = Vector3.zero;
                    foreach (int j in list)
                    {
                        sum += now[j];
                    }
                    next[i] = 0.5f * now[i] + 0.5f * sum / list.Count;
                }
                var swap = now;
                now = next;
                next = swap;
            }
            for (int i = 0; i < n; i++)
            {
                moves[i] = now[weld[i]];
            }
        }

        private static void Link(List<int>[] near, Vector3[] at, int a, int b)
        {
            if (a == b || (at[a] - at[b]).sqrMagnitude > FollowSmoothNear * FollowSmoothNear)
            {
                return;
            }
            (near[a] ?? (near[a] = new List<int>())).Add(b);
            (near[b] ?? (near[b] = new List<int>())).Add(a);
        }

        /// <summary>The outline of points given in a torso's frame: per row, the convex hull of the points around it.</summary>
        private static Outline BuildOutline(List<Vector3> points, float length)
        {
            var o = new Outline { Bottom = -FollowLow - FollowRow };
            o.Rows = (int)Math.Ceiling((FollowTop * length + FollowRow - o.Bottom) / FollowRow);
            o.Radius = Filled(o.Rows * FollowAround);
            var rows = new List<Vector2>[o.Rows];
            foreach (var p in points)
            {
                int from = Math.Max(0, (int)Math.Ceiling((p.y - FollowBand - o.Bottom) / FollowRow - 0.5f));
                int to = Math.Min(o.Rows - 1, (int)Math.Floor((p.y + FollowBand - o.Bottom) / FollowRow - 0.5f));
                for (int row = from; row <= to; row++)
                {
                    (rows[row] ?? (rows[row] = new List<Vector2>())).Add(new Vector2(p.x, p.z));
                }
            }
            for (int row = 0; row < o.Rows; row++)
            {
                if (rows[row] == null || rows[row].Count < FollowLeast)
                {
                    continue;
                }
                var hull = Hull(rows[row]);
                if (hull.Count < 3)
                {
                    continue;
                }
                for (int a = 0; a < FollowAround; a++)
                {
                    float angle = (a + 0.5f) * 2f * Mathf.PI / FollowAround;
                    o.Radius[row * FollowAround + a] = Reach(hull, new Vector2((float)Math.Cos(angle), (float)Math.Sin(angle)));
                }
                if (o.First < 0)
                {
                    o.First = row;
                }
                o.Last = row;
            }
            return o;
        }

        /// <summary>The convex hull of points, counter-clockwise (monotone chain).</summary>
        private static List<Vector2> Hull(List<Vector2> points)
        {
            points.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
            var hull = new List<Vector2>(points.Count + 1);
            for (int pass = 0; pass < 2; pass++)
            {
                int start = hull.Count;
                for (int k = 0; k < points.Count; k++)
                {
                    var p = points[pass == 0 ? k : points.Count - 1 - k];
                    while (hull.Count >= start + 2 && Cross(hull[hull.Count - 1] - hull[hull.Count - 2], p - hull[hull.Count - 2]) <= 0f)
                    {
                        hull.RemoveAt(hull.Count - 1);
                    }
                    hull.Add(p);
                }
                hull.RemoveAt(hull.Count - 1);
            }
            return hull;
        }

        /// <summary>How far out from the middle a hull reaches in a direction (the farthest edge it crosses).</summary>
        private static float Reach(List<Vector2> hull, Vector2 dir)
        {
            float best = float.PositiveInfinity;
            bool found = false;
            for (int k = 0; k < hull.Count; k++)
            {
                var a = hull[k];
                var edge = hull[(k + 1) % hull.Count] - a;
                float den = Cross(dir, edge);
                if (Math.Abs(den) < 1e-9f)
                {
                    continue;
                }
                float t = Cross(a, edge) / den;
                float s = Cross(a, dir) / den;
                if (t > 0f && s >= -1e-4f && s <= 1f + 1e-4f && (!found || t > best))
                {
                    best = t;
                    found = true;
                }
            }
            return found ? best : float.PositiveInfinity;
        }

        private static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

        private static float Det3(Matrix4x4 m) =>
            m.m00 * (m.m11 * m.m22 - m.m12 * m.m21) - m.m01 * (m.m10 * m.m22 - m.m12 * m.m20) + m.m02 * (m.m10 * m.m21 - m.m11 * m.m20);

        private static float Cbrt(float v) => (float)Math.Pow(Math.Abs(v), 1.0 / 3.0);

        private static float MostOf(Vector3[] moves)
        {
            float most = 0f;
            foreach (var m in moves)
            {
                most = Math.Max(most, m.sqrMagnitude);
            }
            return (float)Math.Sqrt(most);
        }

        private static string _lastFollow;

        /// <summary>Main thread, once the fit is on: what following her did, each time it comes out different.</summary>
        private static void LogFollow(Work work)
        {
            if (!work.Follow || work.FollowNote == null || work.FollowNote == _lastFollow || _followLogged >= 200)
            {
                return;
            }
            _lastFollow = work.FollowNote;
            _followLogged++;
            Plugin.Log.LogInfo($"Gear follows her, by up to: {work.FollowNote}");
        }
    }
}
