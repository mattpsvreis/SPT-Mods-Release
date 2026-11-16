using System.Collections.Generic;

namespace FemReshapeEverything
{
    /// <summary>
    /// Hashing for dictionaries keyed by two packed indices or a packed position. The default hash of a long is its two
    /// halves xor'd, so a pair of nearby vertex indices (i, i + 1) lands in one of a handful of buckets and every lookup
    /// walks a long chain; this mixes all 64 bits first. Equality is unchanged.
    /// </summary>
    internal sealed class MixedLong : IEqualityComparer<long>
    {
        public static readonly MixedLong Instance = new MixedLong();

        public bool Equals(long a, long b) => a == b;

        public int GetHashCode(long key)
        {
            ulong z = (ulong)key + 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            z ^= z >> 31;
            return (int)z ^ (int)(z >> 32);
        }
    }
}
