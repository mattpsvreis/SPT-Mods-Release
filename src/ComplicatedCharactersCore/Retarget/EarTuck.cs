// Her hair under a headset's cups. The hat tuck's shell about the item's centre fits a hat, not a headset: its band crosses her crown and
// its cups sit at her sides, so taken as a hat every column round her head would have its rim up at the band. Each cup is read instead as
// seen from her side: in centimetre cells over its outline (up and ahead), how far out its inner face (the pad) is. Hair over a cell that
// is further out than the pad is pulled in across, to just under it; round the cup's edges and under it the pull eases off with the
// distance, as under a hat's rim, so her hair comes out from under the cup.
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace RetargetProto
{
    public partial class GearFit
    {
        // a cup's points lie further than EarSide across from her head joint, its pad at least EarPad out; a cup has at least EarCells cells,
        // and the pull eases off over EarReach from its outline
        const float EarCell = 0.01f, EarSide = 0.03f, EarPad = 0.04f, EarReach = 0.06f;
        const int EarCells = 6;

        // over a triangle's face, a point every centimetre or so (a cap's 1,258 vertices left cells of its back empty on the 0.3.7 bench)
        static void Sample(List<Vector3> into, Vector3 p0, Vector3 p1, Vector3 p2)
        {
            float edge = Mathf.Max((p1 - p0).magnitude, Mathf.Max((p2 - p1).magnitude, (p0 - p2).magnitude));
            int n = Mathf.Min(12, Mathf.CeilToInt(edge / TuckSample));
            if (n < 2) return;
            for (int i = 0; i <= n; i++)
                for (int j = 0; i + j <= n; j++)
                    into.Add(p0 + (p1 - p0) * (i / (float)n) + (p2 - p0) * (j / (float)n));
        }

        internal static void SampleForTest(List<Vector3> into, Vector3 p0, Vector3 p1, Vector3 p2) => Sample(into, p0, p1, p2);

        // the headset's points in her head's frame (x across, y up, z ahead): its cups, or null when neither side has one
        static EarCupPair EarCups(List<Vector3> points)
        {
            var pair = new EarCupPair { Plus = EarCup.Read(points, 1), Minus = EarCup.Read(points, -1) };
            return pair.Plus != null || pair.Minus != null ? pair : null;
        }

        // test only (CCC's test aid "measure"): a headset's cups and her head's vertices beside them, all in one frame (x across, y up,
        // z ahead): per cup its place, and how many of her hair and skin vertices lie over its outer face or inside its shell
        internal static string MeasureCups(List<Vector3> item, Vector3[] head, Mesh mesh, Material[] mats)
        {
            var cups = EarCups(item);
            if (cups == null) return $"no cups in {item.Count} item points";
            var card = mesh != null && mesh.isReadable ? ReadHair(mesh, mats).Card : null;
            var sb = new StringBuilder(cups.ToString());
            foreach (var cup in new[] { cups.Plus, cups.Minus })
            {
                if (cup == null) continue;
                cup.Count(head, card, out int hairOver, out int hairIn, out int skinOver, out int skinIn, out float most);
                sb.Append($"; at {(cup == cups.Plus ? "+x" : "-x")}: hair {hairOver} over its outer face (up to {most * 1000f:0} mm out), {hairIn} inside its shell, skin {skinOver} over, {skinIn} inside");
            }
            if (card == null) sb.Append(" (hair and skin not told apart: her mesh is not readable here, all counted as hair)");
            return sb.ToString();
        }

        sealed class EarCupPair
        {
            public EarCup Plus, Minus;
            // ease: hair eases off round the outline; her own skin is moved only under a cup (her ear under the pad), never beside it
            public Vector3 Pull(Vector3 p, float margin, bool ease = true)
            {
                var cup = p.x >= 0f ? Plus : Minus;
                return cup != null ? cup.Pull(p, margin, ease) : p;
            }
            public override string ToString() => $"cup at +x {(Plus != null ? Plus.ToString() : "none")}, cup at -x {(Minus != null ? Minus.ToString() : "none")}";
        }

        sealed class EarCup
        {
            int _sign, _y0, _z0, _ny, _nz;
            float[] _inner, _outer;
            bool[] _on;
            int[] _list;
            float _least;

            public static EarCup Read(List<Vector3> points, int sign)
            {
                float ylo = float.MaxValue, yhi = float.MinValue, zlo = float.MaxValue, zhi = float.MinValue;
                int any = 0;
                foreach (var p in points)
                {
                    if (p.x * sign <= EarSide) continue;
                    any++;
                    ylo = Mathf.Min(ylo, p.y); yhi = Mathf.Max(yhi, p.y); zlo = Mathf.Min(zlo, p.z); zhi = Mathf.Max(zhi, p.z);
                }
                if (any < 20) return null;
                var c = new EarCup { _sign = sign, _y0 = Mathf.FloorToInt(ylo / EarCell) - 1, _z0 = Mathf.FloorToInt(zlo / EarCell) - 1 };
                c._ny = Mathf.FloorToInt(yhi / EarCell) - c._y0 + 2;
                c._nz = Mathf.FloorToInt(zhi / EarCell) - c._z0 + 2;
                if (c._ny * c._nz > 40000) return null;
                int size = c._ny * c._nz;
                var inner = new float[size];
                var outer = new float[size];
                var count = new int[size];
                for (int i = 0; i < size; i++) { inner[i] = float.MaxValue; outer[i] = float.MinValue; }
                foreach (var p in points)
                {
                    float across = p.x * sign;
                    if (across <= EarSide) continue;
                    int i = c.At(p.y, p.z);
                    if (i < 0) continue;
                    count[i]++;
                    inner[i] = Mathf.Min(inner[i], across);
                    outer[i] = Mathf.Max(outer[i], across);
                }
                var on = new bool[size];
                for (int i = 0; i < size; i++) on[i] = count[i] >= TuckMinPoints;
                // a one-cell hole in the shell is closed from its neighbours; then whatever is under three cells wide is let go (the mic's
                // boom, which reaches in front of her mouth, a cable), so only the cups and the band's sides are left
                var closed = (bool[])on.Clone();
                for (int y = 1; y < c._ny - 1; y++)
                    for (int z = 1; z < c._nz - 1; z++)
                    {
                        int i = y * c._nz + z;
                        if (on[i]) continue;
                        int k = 0;
                        float least = float.MaxValue, most = float.MinValue;
                        for (int dy = -1; dy <= 1; dy++)
                            for (int dz = -1; dz <= 1; dz++)
                            {
                                int j = (y + dy) * c._nz + z + dz;
                                if (j == i || !on[j]) continue;
                                k++;
                                least = Mathf.Min(least, inner[j]);
                                most = Mathf.Max(most, outer[j]);
                            }
                        if (k >= 5) { closed[i] = true; inner[i] = least; outer[i] = most; }
                    }
                var core = new bool[size];
                for (int y = 1; y < c._ny - 1; y++)
                    for (int z = 1; z < c._nz - 1; z++)
                    {
                        bool all = true;
                        for (int dy = -1; dy <= 1 && all; dy++)
                            for (int dz = -1; dz <= 1 && all; dz++) all = closed[(y + dy) * c._nz + z + dz];
                        core[y * c._nz + z] = all;
                    }
                c._on = new bool[size];
                var list = new List<int>();
                c._least = float.MaxValue;
                for (int y = 0; y < c._ny; y++)
                    for (int z = 0; z < c._nz; z++)
                    {
                        int i = y * c._nz + z;
                        if (!closed[i] || inner[i] < EarPad) continue;
                        bool near = false;
                        for (int dy = -1; dy <= 1 && !near; dy++)
                            for (int dz = -1; dz <= 1 && !near; dz++)
                            {
                                int yy = y + dy, zz = z + dz;
                                near = yy >= 0 && yy < c._ny && zz >= 0 && zz < c._nz && core[yy * c._nz + zz];
                            }
                        if (!near) continue;
                        c._on[i] = true;
                        list.Add(i);
                        c._least = Mathf.Min(c._least, inner[i]);
                    }
                if (list.Count < EarCells) return null;
                c._inner = inner;
                c._outer = outer;
                c._list = list.ToArray();
                return c;
            }

            int At(float y, float z)
            {
                int yi = Mathf.FloorToInt(y / EarCell) - _y0, zi = Mathf.FloorToInt(z / EarCell) - _z0;
                return yi < 0 || yi >= _ny || zi < 0 || zi >= _nz ? -1 : yi * _nz + zi;
            }

            // how far across a point at this height and depth may lie: under the pad over the cup, easing off from its outline
            float Limit(Vector3 p, float margin, bool ease)
            {
                int i = At(p.y, p.z);
                if (i >= 0 && _on[i]) return _inner[i] - margin;
                if (!ease) return float.MaxValue;
                float best = float.MaxValue;
                foreach (int k in _list)
                {
                    float y = (_y0 + k / _nz) * EarCell, z = (_z0 + k % _nz) * EarCell;
                    float dy = p.y < y ? y - p.y : p.y > y + EarCell ? p.y - y - EarCell : 0f;
                    float dz = p.z < z ? z - p.z : p.z > z + EarCell ? p.z - z - EarCell : 0f;
                    float d = Mathf.Sqrt(dy * dy + dz * dz);
                    if (d > EarReach) continue;
                    best = Mathf.Min(best, _inner[k] - margin + d * TuckEase);
                }
                return best;
            }

            public Vector3 Pull(Vector3 p, float margin, bool ease)
            {
                float across = p.x * _sign;
                if (across <= _least - margin) return p;
                float limit = Limit(p, margin, ease);
                if (across <= limit) return p;
                return new Vector3(limit * _sign, p.y, p.z);
            }

            public void Count(Vector3[] head, bool[] card, out int hairOver, out int hairIn, out int skinOver, out int skinIn, out float most)
            {
                hairOver = hairIn = skinOver = skinIn = 0;
                most = 0f;
                for (int v = 0; v < head.Length; v++)
                {
                    var p = head[v];
                    float across = p.x * _sign;
                    if (across <= EarSide) continue;
                    int i = At(p.y, p.z);
                    if (i < 0 || !_on[i]) continue;
                    bool hair = card == null || (v < card.Length && card[v]);
                    if (across > _outer[i]) { if (hair) { hairOver++; most = Mathf.Max(most, across - _outer[i]); } else skinOver++; }
                    else if (across > _inner[i] - TuckMargin) { if (hair) hairIn++; else skinIn++; }
                }
            }

            // its place in her head's frame, in mm, for the log: the middle of its outline and shell, its pad's reach, its height and depth
            public override string ToString()
            {
                float ylo = float.MaxValue, yhi = float.MinValue, zlo = float.MaxValue, zhi = float.MinValue, padLo = float.MaxValue, padHi = float.MinValue, sx = 0f;
                foreach (int k in _list)
                {
                    float y = (_y0 + k / _nz) * EarCell, z = (_z0 + k % _nz) * EarCell;
                    ylo = Mathf.Min(ylo, y); yhi = Mathf.Max(yhi, y + EarCell); zlo = Mathf.Min(zlo, z); zhi = Mathf.Max(zhi, z + EarCell);
                    padLo = Mathf.Min(padLo, _inner[k]); padHi = Mathf.Max(padHi, _inner[k]);
                    sx += (_inner[k] + _outer[k]) * 0.5f;
                }
                var sb = new StringBuilder();
                sb.Append($"centre {_sign * sx / _list.Length * 1000f:0} {(ylo + yhi) * 500f:0} {(zlo + zhi) * 500f:0} mm, ");
                sb.Append($"pad {padLo * 1000f:0}-{padHi * 1000f:0} mm out, up {ylo * 1000f:0} to {yhi * 1000f:0}, ahead {zlo * 1000f:0} to {zhi * 1000f:0}, {_list.Length} cells");
                return sb.ToString();
            }
        }
    }
}
