using System;
using System.Collections.Generic;
using UnityEngine;

namespace FemReshapeEverything
{
    /// <summary>
    /// Body regions with their own size slider. Every template vertex gets a weight per region (the weights add up
    /// to one), from how close it is to the bone segments of each region, so neighbouring regions blend smoothly.
    /// Template space: up is +Z, the character faces -Y, its left is -X.
    /// </summary>
    internal static class Regions
    {
        public const int Bust = 0;
        public const int Back = 1;
        public const int Waist = 2;
        public const int Hips = 3;
        public const int Thighs = 4;
        public const int Calves = 5;
        public const int UpperArms = 6;
        public const int Forearms = 7;
        public const int Wrists = 8;
        public const int Neck = 9;
        // Split off later from back, hips and waist; added at the end so older Fika players' shapes still line up.
        public const int Shoulders = 10;
        public const int Butt = 11;
        public const int Belly = 12;
        public const int Count = 13;

        public static readonly string[] Names =
        {
            "Bust", "Back", "Waist", "Hips", "Thighs", "Calves", "Upper arms", "Forearms", "Wrists and hands", "Neck",
            "Shoulders", "Butt", "Belly"
        };

        // Blend shape names.
        public static readonly string[] Keys =
        {
            "Bust", "Back", "Waist", "Hips", "Thighs", "Calves", "UpperArms", "Forearms", "Wrists", "Neck",
            "Shoulders", "Butt", "Belly"
        };

        // The region each split-off one was part of, -1 for the others: an older player's shape gives it that slider.
        public static readonly int[] SplitFrom = { -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, Back, Hips, Waist };

        // The order the sliders are listed in.
        public static readonly int[] ListOrder =
        {
            Bust, Back, Shoulders, Waist, Belly, Hips, Butt, Thighs, Calves, UpperArms, Forearms, Wrists, Neck
        };

        // Shape sliders, kept with the region sliders (shared with Fika players after them): 50 is the part as made, each
        // end moves it one way. They pose the bust and butt helper bones (SoftRig). The butt's came later, so they are last.
        public const int BustLift = 0;
        public const int BustSpacing = 1;
        public const int BustProjection = 2;
        public const int ButtLift = 3;
        public const int ButtProjection = 4;
        public const int Looks = 5;
        public const int SliderCount = Count + Looks;

        public static readonly string[] LookNames = { "Bust lift", "Bust spacing", "Bust projection", "Butt lift", "Butt projection" };

        public static readonly string[] LookDescriptions =
        {
            "50 leaves the bust as it is. Lower lets it hang lower, higher lifts it (firmer, perkier).",
            "50 leaves the bust as it is. Lower brings the breasts together (more cleavage), higher sets them farther apart.",
            "50 leaves the bust as it is. Lower makes it wider and flatter, higher makes it stand out farther and narrower.",
            "50 leaves the butt as it is. Lower lets it sit lower, higher lifts it.",
            "50 leaves the butt as it is. Lower makes it flatter and wider, higher rounder and farther out."
        };

        // How sharply a vertex prefers its nearest region: regions up to about this much farther still share it.
        private const float Blend = 0.03f;

        // Rough thickness of the body around each region's bones. Distances are measured to this surface, so the
        // chest belongs to the torso and not to the arms held in front of it.
        // Butt and belly have no bones of their own: they are the back of the hips and the front of the waist.
        private static readonly float[] Radius = { 0.11f, 0.06f, 0.11f, 0.10f, 0.075f, 0.05f, 0.05f, 0.04f, 0.025f, 0.05f, 0.06f, 0f, 0f };

        // How far behind (butt) or in front of (belly) the bones a point must be to belong to the split-off region.
        private const float SplitStart = 0.03f;
        private const float SplitEnd = 0.09f;
        // The bust ends below the collarbones (the chest segment reaches up to the neck): over this height band below
        // them the front of the chest goes from the bust to the back region, so bust sliders leave the neck alone.
        private const float BustTopStart = 0.07f;
        private const float BustTopEnd = 0.01f;

        private struct Segment
        {
            public int Region;
            public Vector3 A;
            public Vector3 B;
            public bool SplitFrontBack; // chest: front goes to Bust, back to Back
        }

        /// <summary>Region weights for each template vertex, Count per vertex.</summary>
        public static float[] Compute(FemTemplate template)
        {
            var segments = Segments(template, out float pelvisZ, out float collarZ);
            int n = template.Pos.Length;
            var weights = new float[n * Count];
            if (segments.Count == 0)
            {
                for (int i = 0; i < n; i++)
                {
                    weights[i * Count + Bust] = 1f;
                }
                return weights;
            }

            var best = new float[Count];
            var w = new float[Count];
            for (int i = 0; i < n; i++)
            {
                Vector3 p = template.Pos[i];
                for (int r = 0; r < Count; r++)
                {
                    best[r] = float.MaxValue;
                    w[r] = 0f;
                }
                float nearest = float.MaxValue;
                float front = 0f;
                float hipsAhead = 0f, waistAhead = 0f; // how far in front of its region's nearest bone the point is
                foreach (var seg in segments)
                {
                    Vector3 q = Closest(p, seg.A, seg.B);
                    float d = (p - q).magnitude - Radius[seg.Region];
                    if (seg.Region == Hips && d < best[Hips])
                    {
                        hipsAhead = q.y - p.y;
                    }
                    else if (seg.Region == Waist && d < best[Waist])
                    {
                        waistAhead = q.y - p.y;
                    }
                    if (seg.SplitFrontBack)
                    {
                        // In front of the spine means smaller Y.
                        if (d < best[Bust])
                        {
                            front = Smooth(0f, 0.05f, q.y - p.y);
                        }
                        best[Bust] = Math.Min(best[Bust], d);
                    }
                    else
                    {
                        best[seg.Region] = Math.Min(best[seg.Region], d);
                    }
                    nearest = Math.Min(nearest, d);
                }
                // Each region by its nearest segment; the chest is shared between bust (front) and back.
                float chest = 0f;
                float sum = 0f;
                for (int r = 0; r < Count; r++)
                {
                    if (best[r] == float.MaxValue)
                    {
                        continue;
                    }
                    float extra = best[r] - nearest;
                    float wr = Mathf.Exp(-(extra * extra) / (Blend * Blend));
                    if (wr < 1e-3f)
                    {
                        continue;
                    }
                    if (r == Bust)
                    {
                        chest = wr;
                    }
                    else
                    {
                        w[r] = wr;
                    }
                }
                float top = Smooth(collarZ - BustTopStart, collarZ - BustTopEnd, p.z);
                w[Bust] = chest * front * (1f - top);
                w[Back] = Math.Max(w[Back], chest * (1f - front * (1f - top)));

                // The butt is the back of the hips below the small of the back; the belly is the front of the waist and
                // of the hips above the groin. The sides stay with hips and waist, so those sliders set the width.
                float height = p.z - pelvisZ;
                float butt = Smooth(SplitStart, SplitEnd, -hipsAhead) * (1f - Smooth(0.08f, 0.16f, height));
                float lowBelly = Smooth(SplitStart, SplitEnd, hipsAhead) * Smooth(-0.04f, 0.02f, height);
                float belly = Smooth(SplitStart, SplitEnd, waistAhead);
                w[Butt] = w[Hips] * butt;
                w[Belly] = w[Waist] * belly + w[Hips] * lowBelly;
                w[Hips] *= 1f - butt - lowBelly;
                w[Waist] *= 1f - belly;
                for (int r = 0; r < Count; r++)
                {
                    sum += w[r];
                }
                for (int r = 0; r < Count; r++)
                {
                    weights[i * Count + r] = sum > 0f ? w[r] / sum : 0f;
                }
            }
            return weights;
        }

        private static List<Segment> Segments(FemTemplate t, out float pelvisZ, out float collarZ)
        {
            var list = new List<Segment>();
            var bone = new Dictionary<string, Vector3>();
            foreach (var kv in t.RefBindposes)
            {
                bone[kv.Key.Replace("Base Human", "")] = SoftRig.Inverse(kv.Value).MultiplyPoint3x4(Vector3.zero);
            }
            pelvisZ = bone.TryGetValue("Pelvis", out var pelvis) ? pelvis.z : 0f;
            collarZ = bone.TryGetValue("LCollarbone", out var lc) && bone.TryGetValue("RCollarbone", out var rc)
                ? 0.5f * (lc.z + rc.z)
                : bone.TryGetValue("Ribcage", out var rib) ? rib.z : 100f;

            void Add(int region, string a, string b, bool split = false)
            {
                if (bone.TryGetValue(a, out var pa) && bone.TryGetValue(b, out var pb))
                {
                    list.Add(new Segment { Region = region, A = pa, B = pb, SplitFrontBack = split });
                }
            }

            void AddPoint(int region, string a, Vector3 b)
            {
                if (bone.TryGetValue(a, out var pa))
                {
                    list.Add(new Segment { Region = region, A = pa, B = b });
                }
            }

            Add(Hips, "Pelvis", "Spine1");
            Add(Waist, "Spine1", "Spine2");
            // The chest starts halfway up between Spine2 and Spine3, so the whole bust is in it, under-bust included.
            if (bone.TryGetValue("Spine2", out var spine2) && bone.TryGetValue("Spine3", out var spine3)
                && bone.TryGetValue("Ribcage", out var ribcage))
            {
                Vector3 chest = Vector3.Lerp(spine2, spine3, 0.5f);
                list.Add(new Segment { Region = Waist, A = spine2, B = chest });
                list.Add(new Segment { Region = Bust, A = chest, B = ribcage, SplitFrontBack = true });
            }
            Add(Neck, "Neck", "Head");
            if (bone.TryGetValue("Head", out var head))
            {
                AddPoint(Neck, "Head", head + new Vector3(0f, 0f, 0.15f));
            }

            foreach (var side in new[] { "L", "R" })
            {
                Add(Back, "Ribcage", side + "Collarbone");
                Add(Shoulders, side + "Collarbone", side + "Upperarm");
                Add(UpperArms, side + "Upperarm", side + "Forearm1");
                Add(Forearms, side + "Forearm1", side + "Forearm2");
                Add(Forearms, side + "Forearm2", side + "Forearm3");
                Add(Wrists, side + "Forearm3", side + "Palm");
                for (int d = 1; d <= 5; d++)
                {
                    Add(Wrists, side + "Palm", side + "Digit" + d + "1");
                }

                // The top of the thigh belongs to the hips (the butt sits there).
                Add(Hips, "Pelvis", side + "Thigh1");
                if (bone.TryGetValue(side + "Thigh1", out var thigh) && bone.TryGetValue(side + "Calf", out var calf))
                {
                    Vector3 split = Vector3.Lerp(thigh, calf, 0.3f);
                    list.Add(new Segment { Region = Hips, A = thigh, B = split });
                    list.Add(new Segment { Region = Thighs, A = split, B = calf });
                }
                Add(Calves, side + "Calf", side + "Foot");
                if (bone.TryGetValue(side + "Foot", out var foot))
                {
                    AddPoint(Calves, side + "Foot", foot + new Vector3(0f, -0.12f, -0.04f));
                }
            }
            return list;
        }

        private static Vector3 Closest(Vector3 p, Vector3 a, Vector3 b)
        {
            Vector3 ab = b - a;
            float len2 = ab.sqrMagnitude;
            if (len2 < 1e-10f)
            {
                return a;
            }
            return a + ab * Mathf.Clamp01(Vector3.Dot(p - a, ab) / len2);
        }

        private static float Smooth(float edge0, float edge1, float x)
        {
            float t = Mathf.Clamp01((x - edge0) / (edge1 - edge0));
            return t * t * (3f - 2f * t);
        }
    }
}
