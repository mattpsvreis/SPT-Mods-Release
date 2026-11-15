using Fika.Core.Networking.LiteNetLib.Utils;
using UnityEngine;

namespace FemReshapeEverything.Fika
{
    /// <summary>One player's body shape settings. Fika reuses one instance per packet type: copy out what is kept.</summary>
    public class FemShapePacket : INetSerializable
    {
        public string ProfileId;
        public bool Enabled;
        public float Intensity;
        // The region sliders, the bust and butt shape sliders, then the bust under gear (SharedShape.Tuning): only ever
        // added to at the end, so versions still line up (an older one keeps the part it knows).
        public float[] Sliders = new float[Regions.SliderCount + SharedShape.TuningCount];

        internal static FemShapePacket From(string profileId, SharedShape shape)
        {
            var packet = new FemShapePacket { ProfileId = profileId, Enabled = shape.Enabled, Intensity = shape.Intensity };
            shape.Sliders.CopyTo(packet.Sliders, 0);
            shape.Tuning.CopyTo(packet.Sliders, Regions.SliderCount);
            return packet;
        }

        internal SharedShape ToShape()
        {
            var shape = new SharedShape
            {
                Enabled = Enabled,
                Intensity = Mathf.Clamp(Number(Intensity, 0f), 0f, Plugin.MaxIntensity)
            };
            for (int r = 0; r < shape.Sliders.Length; r++)
            {
                shape.Sliders[r] = Mathf.Clamp(Number(Sliders[r], 50f), 0f, 100f);
            }
            for (int k = 0; k < SharedShape.TuningCount; k++)
            {
                float value = Number(Sliders[Regions.SliderCount + k], -1f);
                shape.Tuning[k] = value < 0f ? -1f : Mathf.Clamp(value, 0f, 200f);
            }
            return shape;
        }

        // A value that is not a number (a broken or foreign packet) would pass every clamp: the fallback instead.
        private static float Number(float value, float fallback) => float.IsNaN(value) || float.IsInfinity(value) ? fallback : value;

        public void Serialize(NetDataWriter writer)
        {
            writer.Put(ProfileId ?? "");
            writer.Put(Enabled);
            writer.Put(Intensity);
            writer.Put((byte)Sliders.Length);
            foreach (float slider in Sliders)
            {
                writer.Put(slider);
            }
        }

        public void Deserialize(NetDataReader reader)
        {
            ProfileId = reader.GetString();
            Enabled = reader.GetBool();
            Intensity = reader.GetFloat();
            int count = reader.GetByte();
            for (int r = 0; r < Sliders.Length; r++)
            {
                // A version with other regions: the missing ones stay as made, and the bust under gear is this PC's.
                Sliders[r] = r < Regions.SliderCount ? 50f : -1f;
            }
            for (int r = 0; r < count; r++)
            {
                float value = reader.GetFloat();
                if (r < Sliders.Length)
                {
                    Sliders[r] = value;
                }
            }
            // From a version before a region was split off: it takes the slider of the region it was part of.
            for (int r = count; r < Regions.Count; r++)
            {
                int from = Regions.SplitFrom[r];
                if (from >= 0 && from < count)
                {
                    Sliders[r] = Sliders[from];
                }
            }
        }
    }
}
