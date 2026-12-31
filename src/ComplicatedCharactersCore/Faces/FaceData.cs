// The Face_Bones data EFT Tools (1.64.0, EFTFaceBones.cs) writes under a head renderer object:
//   Face_Bones
//     {json}        header: bones, slots, clips (state, rate, frames, bone indices, position scale)
//     <base64> ...  one per clip: int16 per frame, per clip bone: rotation x y z (w >= 0 rebuilt), position x y z
// Each FB slot's bone is a child of the head bone; a clip sets its local rotation and position (rest = identity).
// Decoded once per header text and shared by every head of that kind.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ComplicatedCharactersCore.Faces
{
    [Serializable] public class FaceClipInfo
    {
        public string name, state;
        public bool loop;
        public float rate, tscale;
        public int frames;
        public int[] bones;
    }

    [Serializable] public class FaceHeader
    {
        public int format;
        public string source;
        public int[] slotIndex;
        public string[] slotBone;
        public string[] bones;
        public FaceClipInfo[] clips;
        public float fitScale, fitRms, fitMax;
    }

    public sealed class FaceClip
    {
        public FaceClipInfo Info;
        public int[] Bones;              // index into FaceData.Bones, per clip column
        public Quaternion[] Rot;         // [frame * Bones.Length + column]
        public Vector3[] Pos;
        public float Length => Info.frames > 1 ? (Info.frames - 1) / Mathf.Max(Info.rate, 1f) : 0f;
        // 0.4.0: the clip's own blinks, as frame windows (first, last); Blinking "Natural" / "Off" plays the eyelid bones
        // straight from the first to the last frame of each window instead
        public int[] BlinkFrom = Array.Empty<int>(), BlinkTo = Array.Empty<int>();
        public float[] BlinkSize = Array.Empty<float>();
        public byte[] Shapes;            // CCC 0.4.6: corrective shape weights, frames x FaceShapes.Names (byte/255); null when none
    }

    public sealed class FaceData
    {
        public const string TreeName = "Face_Bones";
        public FaceHeader Header;
        public string[] Bones;
        public readonly List<FaceClip> Clips = new List<FaceClip>();
        public readonly Dictionary<string, List<FaceClip>> ByState = new Dictionary<string, List<FaceClip>>();

        static readonly Dictionary<string, FaceData> Cache = new Dictionary<string, FaceData>();
        public static string LastWhy = "";   // 0.1.2: why the last decode gave nothing, for the log

        public static Transform FindTree(Transform skin)
        {
            if (skin == null) return null;
            int childCount = skin.childCount;
            for (int i = 0; i < childCount; i++)
            {
                var c = skin.GetChild(i);
                if (c.name == TreeName && c.childCount > 1) return c;
            }
            return null;
        }

        public static FaceData Get(Transform tree) => Get(tree, out _, out _);

        // CCC 1.0.8: why each unreadable header gave nothing, kept with it, so a head is not reported with another head's reason
        static readonly Dictionary<string, string> FailedWhy = new Dictionary<string, string>();

        /// <summary>The face data of this tree. why: for an unreadable header, the reason it gave nothing. fresh: true only
        /// the first time this header is decoded, so a failure is reported once per header, not at every spawn.</summary>
        public static FaceData Get(Transform tree, out string why, out bool fresh)
        {
            string json = tree.GetChild(0).name;
            if (Cache.TryGetValue(json, out var d))
            {
                fresh = false;
                why = d == null && FailedWhy.TryGetValue(json, out var w) ? w : "";
                return d;
            }
            fresh = true;
            LastWhy = "";
            d = Decode(tree, json);
            Cache[json] = d;
            why = d == null ? LastWhy : "";
            if (d == null) FailedWhy[json] = why;
            return d;
        }

        static FaceData Decode(Transform tree, string json)
        {
            FaceHeader h;
            // 0.1.2: Newtonsoft (shipped with the game); in the game JsonUtility left the clips array null
            try { h = Il2CppCompat.JsonRead<FaceHeader>(json); }
            catch (Exception e) { LastWhy = $"header ({json.Length} chars) not JSON: {e.Message}"; return null; }
            if (h == null || h.format != 1 || h.bones == null || h.clips == null || h.slotIndex == null)
            { LastWhy = $"header ({json.Length} chars): format {h?.format}, bones {h?.bones?.Length}, clips {h?.clips?.Length}, slots {h?.slotIndex?.Length}"; return null; }
            var why = new System.Text.StringBuilder();
            var bad = new List<string>();   // CCC 1.0.8: clips left out for bone indices or frame counts the sampling cannot use
            var d = new FaceData { Header = h, Bones = h.bones };
            for (int c = 0; c < h.clips.Length && c + 1 < tree.childCount; c++)
            {
                var info = h.clips[c];
                // CCC 1.0.8: a clip whose bones are not all among the header's, or with fewer than two frames, is left out, so
                // sampling it never reads past the face's bones or its own frames
                if (info == null) { bad.Add($"clip {c} (empty)"); continue; }
                if (info.frames < 2) { bad.Add($"{info.name} ({info.frames} frame(s))"); continue; }
                if (info.bones != null && info.bones.Any(b => b < 0 || b >= h.bones.Length)) { bad.Add($"{info.name} (bone index outside the {h.bones.Length} bones)"); continue; }
                byte[] raw;
                string text = tree.GetChild(c + 1).name;
                try { raw = Convert.FromBase64String(text); }
                catch (Exception e) { why.Append($" {info.name}: {text.Length} chars not base64 ({e.GetType().Name});"); continue; }
                int nb = info.bones?.Length ?? 0;
                int n = info.frames * nb;
                if (nb == 0 || raw.Length != n * 12) { why.Append($" {info.name}: {raw.Length} bytes from {text.Length} chars, want {n * 12};"); continue; }
                var s = new short[n * 6];
                Buffer.BlockCopy(raw, 0, s, 0, raw.Length);
                var clip = new FaceClip { Info = info, Bones = info.bones, Rot = new Quaternion[n], Pos = new Vector3[n] };
                const float k = 1f / 32767f;
                for (int i = 0; i < n; i++)
                {
                    float x = s[i * 6] * k, y = s[i * 6 + 1] * k, z = s[i * 6 + 2] * k;
                    float w = Mathf.Sqrt(Mathf.Max(0f, 1f - x * x - y * y - z * z));
                    clip.Rot[i] = new Quaternion(x, y, z, w);
                    clip.Pos[i] = new Vector3(s[i * 6 + 3], s[i * 6 + 4], s[i * 6 + 5]) * info.tscale;
                }
                d.Clips.Add(clip);
                if (!d.ByState.TryGetValue(info.state ?? "", out var list)) d.ByState[info.state ?? ""] = list = new List<FaceClip>();
                list.Add(clip);
            }
            // CCC 1.0.8: one line per head (decoded once per header) for the clips left out above
            if (bad.Count > 0) FacesPlugin.Log.LogWarning($"{h.source ?? "a head"}: {bad.Count} clip(s) left out: {string.Join(", ", bad)}");
            if (bad.Count > 0) why.Append($" left out: {string.Join(", ", bad)};");
            if (d.Clips.Count == 0) LastWhy = $"no clip read of {h.clips.Length} ({tree.childCount - 1} clip objects):" + why;
            if (d.Clips.Count == 0) return null;
            CalmerDefaults(d);
            try { FindPivots(d); }
            catch (Exception) { d.Pivot = null; }
            try { FindBlinks(d); }
            catch (Exception e) { d.BlinkNote = "blinks not read: " + e.Message; }
            try { d.Shapes = FaceShapes.Attach(d); }
            catch (Exception e) { d.Shapes = null; d.ShapeNote = "corrective shapes not read: " + e.Message; }
            return d;
        }

        // ---- 0.4.0 blinks ----
        // MW4's idle clips (3.3 s loops) hold three blinks each: a COD face blinked about every 1.1 s while idle. RE faces
        // blink in some fire / run / pain clips, which start again with each shot or hit. The clips' blinks are found once
        // here; FaceRig can play the eyelids past them and blink by itself at a chosen rate, to the face's own closed pose.

        public Vector3[] Pivot;                      // per face bone: the centre an eyeball turns about (its clips only turn it); null when none
        public bool[] HasPivot;
        public string PivotNote = "";                // CCC 0.4.7: the eyes whose centre was found without some clips, and those clips
        public bool[] LidBone;                       // per face bone: an eyelid bone (upper, lower, crease, bulge) or, 0.4.1, an eyelash bone
        public Quaternion[] BlinkRot;                // per face bone: the eyelids' closed pose (only LidBone ones are used)
        public Vector3[] BlinkPos;
        public bool HasBlink;
        public string BlinkNote = "";
        public FaceClip BlinkClip;                   // the clip and frame the closed pose was taken from
        public int BlinkFrame = -1;
        public FaceShapes Shapes;                    // CCC 0.4.6: the face's corrective blend shapes, null when it has none
        public string ShapeNote = "";

        static readonly HashSet<string> LiveStates = new HashSet<string> { "idle", "aim", "fire", "reload", "run", "pain", "talk" };

        // 0.4.1: MW4 / MWIII heads close the eye mostly with their eyelash bones (j_eyelash_top_*, up to 60 degrees a blink);
        // 0.4.0 left them out, so those faces went on blinking with the clips whatever the setting
        static bool IsEyelid(string lower) => lower.Contains("eyelid") || lower.Contains("eye_lid");
        static bool IsLid(string lower) => IsEyelid(lower) || lower.Contains("lash");
        // the blinks are found from the upper eyelids only (lashes left out: a squint opening at a clip's end read as a blink)
        static bool IsUpperLid(string lower) => IsEyelid(lower) && !lower.Contains("furrow") && (lower.Contains("_u_") || lower.Contains("top"));

        /// <summary>A blink is a spike of the upper eyelids' move (position, plus 5 cm per radian of turn, from the clip's
        /// median) that rises within 0.25 s and falls back by 60 % within 0.4 s. Found first at 4 mm; the face's blink size
        /// A is the largest among its idle clips' spikes, else a clip named blink's, else the other live states'; spikes of
        /// at least 0.4 A count. The closed pose is the peak of the largest counted blink in idle, else in a live state,
        /// else in the blink clip (Ada's own closed lids, not Ashley's she borrows with the blink clip).</summary>
        // RE4 Ada's head (cha800_10) has no calm clips of her own: her fire and run clips are fight grimaces with the eyes shut. Her
        // pack carries calm loops borrowed from Ashley (the same face rig), and those are her defaults for firing, aiming and running.
        // A clip chosen in the menu still wins. CCC 0.4.6: a head that comes with corrective shapes is the rebuilt pack, whose
        // states are already calm, and keeps its own.
        static readonly (string face, string state, string clip)[] Calmer =
        {
            ("cha800_10", "fire", "axiety_loop"),
            ("cha800_10", "aim", "axiety_loop"),
            ("cha800_10", "run", "chap3_general_loop"),
        };

        static void CalmerDefaults(FaceData d)
        {
            string source = d.Header?.source ?? "";
            if (FaceShapes.Has(source)) return;
            foreach (var (face, state, clip) in Calmer)
            {
                if (source.IndexOf(face, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var c = d.Clips.FirstOrDefault(x => x.Info.name.IndexOf(clip, StringComparison.OrdinalIgnoreCase) >= 0);
                if (c != null) d.ByState[state] = new List<FaceClip> { c };
            }
        }

        // the eyeballs: every frame of every clip puts the bone at (I - q) c for one centre c, so blending the turn (strength, fades)
        // must move the bone with it, or the eye leaves its socket. c is the least-squares centre over all frames; kept only when the
        // frames fit it within half a millimetre. CCC 0.4.7: when they do not, the clip that fits worst is left out and the centre
        // found again, while at least half the frames remain: MW4's pain clips slide the right eye 1.7 mm sideways in every frame,
        // so Minhee's right eye was not kept on its centre and its iris rose through the upper lid. The eye is then held on the
        // centre in every clip, those left out too.
        static void FindPivots(FaceData d)
        {
            int n = d.Bones.Length;
            d.HasPivot = new bool[n];
            d.Pivot = new Vector3[n];
            for (int b = 0; b < n; b++)
            {
                string nm = d.Bones[b].ToLowerInvariant();
                if (nm.Contains("lid") || nm.Contains("lash") || nm.Contains("brow") || nm.Contains("socket")) continue;
                if (!(nm.EndsWith("eye") || nm.Contains("eyeball") || nm.Contains("eyeiris") || nm.Contains("eye_iris") || nm.EndsWith("iris"))) continue;
                var rows = new List<(Matrix4x4 A, Vector3 p, int clip)>();
                for (int ci = 0; ci < d.Clips.Count; ci++)
                {
                    var c = d.Clips[ci];
                    int col = Array.IndexOf(c.Bones, b);
                    if (col < 0) continue;
                    int nb = c.Bones.Length;
                    for (int f = 0; f < c.Info.frames; f++)
                    {
                        var r = Matrix4x4.Rotate(c.Rot[f * nb + col]);
                        var a = Matrix4x4.identity;
                        for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) a[i, j] = (i == j ? 1f : 0f) - r[i, j];
                        rows.Add((a, c.Pos[f * nb + col], ci));
                    }
                }
                int all = rows.Count;
                var outClips = new HashSet<int>();
                while (rows.Count >= 3 && rows.Count * 2 >= all)
                {
                    var m = new double[3, 3];
                    var v = new double[3];
                    foreach (var (a, p, _) in rows)
                        for (int i = 0; i < 3; i++)
                        {
                            for (int j = 0; j < 3; j++) { double s = 0; for (int l = 0; l < 3; l++) s += a[l, i] * a[l, j]; m[i, j] += s; }
                            double t = 0; for (int l = 0; l < 3; l++) t += a[l, i] * p[l]; v[i] += t;
                        }
                    if (!Solve3(m, v, out var x)) break;
                    var centre = new Vector3((float)x[0], (float)x[1], (float)x[2]);
                    if (centre.magnitude > 0.3f) break;
                    double err = 0;
                    var perClip = new Dictionary<int, (double sum, int n)>();
                    foreach (var (a, p, ci) in rows)
                    {
                        double e = (a.MultiplyVector(centre) - p).sqrMagnitude;
                        err += e;
                        perClip.TryGetValue(ci, out var pc);
                        perClip[ci] = (pc.sum + e, pc.n + 1);
                    }
                    if (Math.Sqrt(err / rows.Count) <= 0.0005)
                    {
                        d.Pivot[b] = centre;
                        d.HasPivot[b] = true;
                        if (outClips.Count > 0) d.PivotNote += $" {d.Bones[b]} without {string.Join(", ", outClips.Select(ci => d.Clips[ci].Info.name))};";
                        break;
                    }
                    int worst = -1;
                    double worstRms = 0;
                    foreach (var kv in perClip)
                    {
                        double rms = kv.Value.sum / kv.Value.n;
                        if (rms > worstRms) { worstRms = rms; worst = kv.Key; }
                    }
                    if (worst < 0 || perClip.Count < 2) break;
                    outClips.Add(worst);
                    rows.RemoveAll(rw => rw.clip == worst);
                }
            }
        }

        static bool Solve3(double[,] m, double[] b, out double[] x)
        {
            x = new double[3];
            double det = m[0, 0] * (m[1, 1] * m[2, 2] - m[1, 2] * m[2, 1]) - m[0, 1] * (m[1, 0] * m[2, 2] - m[1, 2] * m[2, 0]) + m[0, 2] * (m[1, 0] * m[2, 1] - m[1, 1] * m[2, 0]);
            double scale = Math.Abs(m[0, 0]) + Math.Abs(m[1, 1]) + Math.Abs(m[2, 2]);
            if (scale <= 0 || Math.Abs(det) < 1e-9 * scale * scale * scale) return false;
            for (int c = 0; c < 3; c++)
            {
                var k = (double[,])m.Clone();
                for (int r = 0; r < 3; r++) k[r, c] = b[r];
                x[c] = (k[0, 0] * (k[1, 1] * k[2, 2] - k[1, 2] * k[2, 1]) - k[0, 1] * (k[1, 0] * k[2, 2] - k[1, 2] * k[2, 0]) + k[0, 2] * (k[1, 0] * k[2, 1] - k[1, 1] * k[2, 0])) / det;
            }
            return true;
        }

        static void FindBlinks(FaceData d)
        {
            int n = d.Bones.Length;
            d.LidBone = new bool[n];
            var upper = new bool[n];
            int nUpper = 0, nLash = 0;
            for (int k = 0; k < n; k++)
            {
                var b = (d.Bones[k] ?? "").ToLowerInvariant();
                d.LidBone[k] = IsLid(b);
                if (upper[k] = IsUpperLid(b)) nUpper++;
                if (b.Contains("lash")) nLash++;
            }
            if (nUpper == 0) { d.BlinkNote = "no upper eyelid bones"; return; }
            var found = new Dictionary<FaceClip, List<Spike>>();
            foreach (var c in d.Clips)
            {
                var s = LidSignal(c, upper);
                if (s != null) found[c] = Spikes(s, Mathf.Max(c.Info.rate, 1f), 0.004f);
            }
            IEnumerable<KeyValuePair<FaceClip, List<Spike>>> Group(Func<FaceClip, bool> f) => found.Where(kv => kv.Value.Count > 0 && f(kv.Key));
            bool IsBlinkClip(FaceClip c) => (c.Info.name ?? "").ToLowerInvariant().Contains("blink");
            bool IsIdle(FaceClip c) => c.Info.state == "idle";
            bool IsLive(FaceClip c) => c.Info.state != null && LiveStates.Contains(c.Info.state);
            var groups = new[] { Group(IsIdle).ToList(), Group(IsBlinkClip).ToList(), Group(IsLive).ToList() };
            // CCC 0.4.4: RE Engine heads carry a blink clip of their own (cha100_10_blink_loop) while their idle and live clips
            // are fight and damage clips, whose biggest lid move is a wince: there the blink clip sets the size and the closed pose
            bool re = (d.Header?.source ?? "").IndexOf("RE Engine", StringComparison.OrdinalIgnoreCase) >= 0 && groups[1].Count > 0;
            var refGroup = re ? groups[1] : groups.FirstOrDefault(g => g.Count > 0);
            if (refGroup == null) { d.BlinkNote = "no blinks in the clips"; return; }
            float A = refGroup.SelectMany(kv => kv.Value).Max(sp => sp.Rise);
            int windows = 0, clips = 0;
            foreach (var kv in found)
            {
                var keep = kv.Value.Where(sp => sp.Rise >= 0.4f * A).ToList();
                kv.Key.BlinkFrom = keep.Select(sp => sp.From).ToArray();
                kv.Key.BlinkTo = keep.Select(sp => sp.To).ToArray();
                kv.Key.BlinkSize = keep.Select(sp => sp.Rise).ToArray();
            }
            // 0.4.1: the upper lashes' own closings (a turn from rest rising by 15 degrees or more and back) join the windows:
            // some MWIII clips close the lashes while the lids barely move (reload, fire)
            var lashTop = new bool[n];
            bool anyLash = false;
            for (int k = 0; k < n; k++)
            {
                var b = (d.Bones[k] ?? "").ToLowerInvariant();
                if (lashTop[k] = b.Contains("lash") && (b.Contains("top") || b.Contains("_u_"))) anyLash = true;
            }
            int lashOnly = 0;
            if (anyLash)
                foreach (var c in d.Clips)
                {
                    var s = LashSignal(c, lashTop);
                    if (s != null) lashOnly += Merge(c, Spikes(s, Mathf.Max(c.Info.rate, 1f), 15f), A);
                }
            foreach (var c in d.Clips)
            {
                windows += c.BlinkFrom.Length;
                if (c.BlinkFrom.Length > 0) clips++;
            }
            // the closed pose: idle, else a live state, else the blink clip
            FaceClip pc = null; int pf = -1; float best = -1f;
            foreach (var g in re ? new[] { groups[1] } : new[] { groups[0], groups[2], groups[1] })
            {
                foreach (var kv in g)
                    foreach (var sp in kv.Value)
                        if (sp.Rise >= 0.4f * A && sp.Rise > best) { best = sp.Rise; pc = kv.Key; pf = sp.Peak; }
                if (pc != null) break;
            }
            if (pc == null) { d.BlinkNote = "no blinks in the clips"; return; }
            d.BlinkRot = new Quaternion[n];
            d.BlinkPos = new Vector3[n];
            for (int k = 0; k < n; k++) d.BlinkRot[k] = Quaternion.identity;
            int nb = pc.Bones.Length;
            for (int j = 0; j < nb; j++)
            {
                int b = pc.Bones[j];
                if (!d.LidBone[b]) continue;
                d.BlinkRot[b] = pc.Rot[pf * nb + j];
                d.BlinkPos[b] = pc.Pos[pf * nb + j];
            }
            d.HasBlink = true;
            d.BlinkClip = pc;
            d.BlinkFrame = pf;
            d.BlinkNote = $"blink size {A * 1000f:0.0} mm, {d.LidBone.Count(x => x)} lid bone(s) of which {nLash} lash, closed pose from {pc.Info.name} at {pf / Mathf.Max(pc.Info.rate, 1f):0.00}s; " +
                          $"{windows} blink(s) in {clips} clip(s) ({lashOnly} from the lashes alone): " +
                          string.Join(", ", d.Clips.Where(c => c.BlinkFrom.Length > 0).Select(c => $"{c.Info.name} {c.BlinkFrom.Length}"));
        }

        struct Spike { public int From, Peak, To; public float Rise; }

        /// <summary>0.4.1: per frame, the mean over the clip's upper lash bones of their turn from rest, in degrees. Null if the
        /// clip keys no upper lash.</summary>
        static float[] LashSignal(FaceClip c, bool[] lashTop)
        {
            int nb = c.Bones.Length, nf = c.Info.frames;
            if (nf < 6) return null;
            var cols = new List<int>();
            for (int j = 0; j < nb; j++) if (lashTop[c.Bones[j]]) cols.Add(j);
            if (cols.Count == 0) return null;
            var s = new float[nf];
            for (int f = 0; f < nf; f++)
            {
                float sum = 0f;
                foreach (int j in cols) sum += 2f * Mathf.Acos(Mathf.Min(1f, Mathf.Abs(c.Rot[f * nb + j].w))) * Mathf.Rad2Deg;
                s[f] = sum / cols.Count;
            }
            return s;
        }

        /// <summary>0.4.1: adds windows to a clip's blink windows, joining any that overlap. Returns how many added windows
        /// overlapped none already there.</summary>
        static int Merge(FaceClip c, List<Spike> add, float size)
        {
            if (add.Count == 0) return 0;
            var all = new List<(int from, int to, float size, bool added)>();
            for (int i = 0; i < c.BlinkFrom.Length; i++) all.Add((c.BlinkFrom[i], c.BlinkTo[i], c.BlinkSize[i], false));
            int alone = 0;
            foreach (var sp in add)
            {
                bool hit = false;
                for (int i = 0; i < c.BlinkFrom.Length; i++) if (sp.From <= c.BlinkTo[i] && sp.To >= c.BlinkFrom[i]) hit = true;
                if (!hit) alone++;
                all.Add((sp.From, sp.To, size, true));
            }
            all.Sort((a, b) => a.from.CompareTo(b.from));
            var m = new List<(int from, int to, float size)>();
            foreach (var w in all)
            {
                if (m.Count > 0 && w.from <= m[m.Count - 1].to)
                {
                    var l = m[m.Count - 1];
                    m[m.Count - 1] = (l.from, Math.Max(l.to, w.to), Math.Max(l.size, w.size));
                }
                else m.Add((w.from, w.to, w.size));
            }
            c.BlinkFrom = m.Select(w => w.from).ToArray();
            c.BlinkTo = m.Select(w => w.to).ToArray();
            c.BlinkSize = m.Select(w => w.size).ToArray();
            return alone;
        }

        /// <summary>Per frame, the mean over the clip's upper eyelid bones of their position's distance from the clip's
        /// median position plus 5 cm per radian of turn from the middle frame's. Null if the clip keys no upper eyelid.</summary>
        static float[] LidSignal(FaceClip c, bool[] upper)
        {
            int nb = c.Bones.Length, nf = c.Info.frames;
            if (nf < 6) return null;
            var cols = new List<int>();
            for (int j = 0; j < nb; j++) if (upper[c.Bones[j]]) cols.Add(j);
            if (cols.Count == 0) return null;
            var s = new float[nf];
            var tmp = new float[nf];
            int mid = nf / 2;
            foreach (int j in cols)
            {
                var med = Vector3.zero;
                for (int axis = 0; axis < 3; axis++)
                {
                    for (int f = 0; f < nf; f++) tmp[f] = c.Pos[f * nb + j][axis];
                    Array.Sort(tmp);
                    med[axis] = tmp[nf / 2];
                }
                var qm = c.Rot[mid * nb + j];
                for (int f = 0; f < nf; f++)
                {
                    float dot = Mathf.Min(1f, Mathf.Abs(Quaternion.Dot(c.Rot[f * nb + j], qm)));
                    s[f] += (c.Pos[f * nb + j] - med).magnitude + 0.05f * 2f * Mathf.Acos(dot);
                }
            }
            for (int f = 0; f < nf; f++) s[f] /= cols.Count;
            return s;
        }

        static List<Spike> Spikes(float[] s, float rate, float T)
        {
            var o = new List<Spike>();
            int n = s.Length, up = Mathf.Max(2, (int)(0.25f * rate)), down = Mathf.Max(3, (int)(0.4f * rate));
            int i = 1;
            while (i < n)
            {
                int lo = Mathf.Max(0, i - up), a0 = lo;
                for (int k = lo + 1; k <= i; k++) if (s[k] < s[a0]) a0 = k;
                if (s[i] - s[a0] >= T)
                {
                    int pk = i;
                    while (pk + 1 < n && s[pk + 1] >= s[pk]) pk++;
                    float rise = s[pk] - s[a0];
                    int b = pk; bool ok = false;
                    while (b + 1 < n && b - pk < down)
                    {
                        b++;
                        if (s[b] <= s[pk] - 0.6f * rise) { ok = true; break; }
                    }
                    if (ok)
                    {
                        while (b + 1 < n && s[b + 1] < s[b] && b - pk < down) b++;
                        o.Add(new Spike { From = a0, Peak = pk, To = b, Rise = rise });
                        i = b + 1;
                        continue;
                    }
                    i = pk + 1;
                    continue;
                }
                i++;
            }
            return o;
        }
    }
}
