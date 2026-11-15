using System;
using System.Collections.Generic;
using UnityEngine;

namespace FemReshapeEverything
{
    /// <summary>One player's own body shape settings, as they share them with the others in a Fika raid.</summary>
    internal sealed class SharedShape
    {
        // False: that player has the reshape off for themselves and wants to be seen as made.
        public bool Enabled;
        public float Intensity;
        // The region sliders, then the bust and butt shape sliders (Regions.SliderCount), as shown with their gear.
        public readonly float[] Sliders = new float[Regions.SliderCount];

        // Their bust under their gear, as shown (%): kept, pressed, kept inside the torso sides, bridged and hung by
        // cloth, jiggle kept, gear room. -1 where an older version did not send it.
        public const int Kept = 0, Press = 1, Contain = 2, Bridge = 3, Hang = 4, Jiggle = 5, Room = 6, TuningCount = 7;
        public readonly float[] Tuning = { -1f, -1f, -1f, -1f, -1f, -1f, -1f };

        public bool SameAs(SharedShape other)
        {
            if (other == null || other.Enabled != Enabled || other.Intensity != Intensity)
            {
                return false;
            }
            for (int r = 0; r < Sliders.Length; r++)
            {
                if (other.Sliders[r] != Sliders[r])
                {
                    return false;
                }
            }
            for (int k = 0; k < TuningCount; k++)
            {
                if (other.Tuning[k] != Tuning[k])
                {
                    return false;
                }
            }
            return true;
        }
    }

    /// <summary>
    /// Shapes other players chose for themselves, by profile id. Filled by the Fika add-on; without it this stays
    /// empty and other players get this PC's own sliders.
    /// </summary>
    internal static class SharedShapes
    {
        private static readonly Dictionary<string, SharedShape> ByProfile = new Dictionary<string, SharedShape>();

        /// <summary>Main thread: something others see of this player's own shape changed.</summary>
        public static event Action LocalChanged;

        public static bool Has(string profileId)
        {
            return profileId != null && ByProfile.ContainsKey(profileId);
        }

        /// <summary>The shape to use for a player, if they shared one and this PC uses shared shapes.</summary>
        public static bool TryGet(string profileId, out SharedShape shape)
        {
            shape = null;
            return profileId != null && Plugin.UseSharedShapes.Value && ByProfile.TryGetValue(profileId, out shape);
        }

        /// <summary>Main thread.</summary>
        public static void Set(string profileId, SharedShape shape)
        {
            if (string.IsNullOrEmpty(profileId) || shape == null)
            {
                return;
            }
            // Received from another PC: nothing out of range or not a number reaches the reshape.
            shape.Intensity = float.IsNaN(shape.Intensity) ? 0f : Mathf.Clamp(shape.Intensity, 0f, Plugin.MaxIntensity);
            for (int i = 0; i < shape.Sliders.Length; i++)
            {
                if (float.IsNaN(shape.Sliders[i]) || float.IsInfinity(shape.Sliders[i]))
                {
                    shape.Sliders[i] = 0f;
                }
            }
            for (int i = 0; i < shape.Tuning.Length; i++)
            {
                if (float.IsNaN(shape.Tuning[i]) || float.IsInfinity(shape.Tuning[i]))
                {
                    shape.Tuning[i] = -1f;
                }
            }
            bool wasEnabled = ByProfile.TryGetValue(profileId, out var old) && old.Enabled;
            if (old != null && old.SameAs(shape))
            {
                return;
            }
            ByProfile[profileId] = shape;
            if (old == null)
            {
                Plugin.Log.LogInfo($"Shape received for player {profileId}{(shape.Enabled ? "" : " (reshape off for them)")}");
            }
            Reshaper.ApplyWeights();
            if (old == null || wasEnabled != shape.Enabled)
            {
                Reshaper.Rescan();
            }
        }

        /// <summary>Every shape received, for passing on to a player who joins later.</summary>
        public static IEnumerable<KeyValuePair<string, SharedShape>> All()
        {
            return ByProfile;
        }

        /// <summary>Main thread: the raid is over.</summary>
        public static void Clear()
        {
            if (ByProfile.Count == 0)
            {
                return;
            }
            ByProfile.Clear();
            Reshaper.ApplyWeights();
            Reshaper.Rescan();
        }

        /// <summary>This player's own shape as they see it, with their gear and its outfit profiles, as it is sent to the others.</summary>
        public static SharedShape Local()
        {
            var shown = Reshaper.MyResolved(out _);
            var shape = new SharedShape
            {
                Enabled = Plugin.Reshape.Value && Plugin.ReshapeGroups[(int)Group.Me].Value,
                Intensity = shown.Intensity
            };
            for (int r = 0; r < Regions.SliderCount; r++)
            {
                shape.Sliders[r] = Mathf.Round(shown.Sliders[r]);
            }
            shape.Tuning[SharedShape.Kept] = Percent(shown.Kept);
            shape.Tuning[SharedShape.Press] = Percent(shown.Press);
            shape.Tuning[SharedShape.Contain] = Percent(shown.Contain);
            shape.Tuning[SharedShape.Bridge] = Percent(shown.Bridge);
            shape.Tuning[SharedShape.Hang] = Percent(shown.Hang);
            shape.Tuning[SharedShape.Jiggle] = Percent(shown.Jiggle);
            shape.Tuning[SharedShape.Room] = Percent(shown.Room);
            return shape;
        }

        private static float Percent(float share)
        {
            return Mathf.Round(Mathf.Clamp(share, 0f, 2f) * 100f);
        }

        internal static void NotifyLocalChanged()
        {
            LocalChanged?.Invoke();
        }
    }
}
