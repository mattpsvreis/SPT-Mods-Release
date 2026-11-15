// A head's corrective blend shapes, played with its face clips. RE Engine heads close the jaw, squeeze the eyes and so on
// partly with corrective shapes keyed alongside the bones; without them the face's own clips look stiff and off.
// The weights come from a file per face, FaceShapes/<name>.json in CCC's plugin folder:
//   { format: 1, source: "<the Face_Bones header's source>", shapes: [names],
//     clips: [ { name, frames, rate, data } ] }   data: base64, one byte per frame and shape (frames x shapes), weight = byte/255
// A clip is matched to the Face_Bones clip of the same name and frame count. The mesh carries the shapes under the same names.
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ComplicatedCharactersCore.Faces
{
    [Serializable] public class FaceShapeClipInfo
    {
        public string name, data;
        public int frames;
        public float rate;
    }

    [Serializable] public class FaceShapeFile
    {
        public int format;
        public string source;
        public string[] shapes;
        public FaceShapeClipInfo[] clips;
    }

    public sealed class FaceShapes
    {
        public string[] Names;
        public bool[] Eye;                                    // a shape of the eyes or lids: it follows the lids through a blink window
        public float[] Closed;                                // per shape, the weight (0..1) at the face's closed-eye pose; null when none
        public string File;

        static Dictionary<string, FaceShapes> _bySource;
        static readonly Dictionary<string, FaceShapeFile> Raw = new Dictionary<string, FaceShapeFile>(StringComparer.Ordinal);
        static readonly Dictionary<string, string> RawFile = new Dictionary<string, string>(StringComparer.Ordinal);

        static string Dir => Path.Combine(Path.GetDirectoryName(typeof(FaceShapes).Assembly.Location) ?? BepInEx.Paths.PluginPath, "FaceShapes");

        static void LoadAll()
        {
            if (_bySource != null) return;
            _bySource = new Dictionary<string, FaceShapes>(StringComparer.Ordinal);
            try
            {
                if (!Directory.Exists(Dir)) return;
                foreach (var path in Directory.GetFiles(Dir, "*.json"))
                {
                    try
                    {
                        var f = Newtonsoft.Json.JsonConvert.DeserializeObject<FaceShapeFile>(System.IO.File.ReadAllText(path));
                        if (f == null || f.format != 1 || string.IsNullOrEmpty(f.source) || f.shapes == null || f.shapes.Length == 0 || f.clips == null)
                        { FacesPlugin.Log.LogWarning($"face shapes {Path.GetFileName(path)}: not a format 1 file with a source, shapes and clips"); continue; }
                        Raw[f.source] = f;
                        RawFile[f.source] = Path.GetFileName(path);
                    }
                    catch (Exception e) { FacesPlugin.Log.LogWarning($"face shapes {Path.GetFileName(path)} not read: {e.Message}"); }
                }
            }
            catch (Exception e) { FacesPlugin.Log.LogWarning("face shapes folder not read: " + e.Message); }
        }

        internal static bool Has(string source) { LoadAll(); return !string.IsNullOrEmpty(source) && Raw.ContainsKey(source); }

        /// <summary>Gives each of the face's clips its shape weights, from the file whose source is the header's. Returns
        /// null when no file has this face.</summary>
        internal static FaceShapes Attach(FaceData d)
        {
            LoadAll();
            string source = d.Header?.source ?? "";
            if (source.Length == 0 || !Raw.TryGetValue(source, out var f)) return null;
            var s = new FaceShapes { Names = f.shapes, File = RawFile[source], Eye = new bool[f.shapes.Length] };
            for (int i = 0; i < f.shapes.Length; i++)
            {
                string n = (f.shapes[i] ?? "").ToLowerInvariant();
                s.Eye[i] = n.Contains("eye") || n.Contains("lid") || n.Contains("lash");
            }
            int ns = f.shapes.Length, matched = 0;
            var skipped = new List<string>();
            foreach (var ci in f.clips)
            {
                if (ci == null || string.IsNullOrEmpty(ci.name)) continue;
                var clip = d.Clips.Find(c => c.Info.name == ci.name);
                if (clip == null) { skipped.Add(ci.name + " (no such clip)"); continue; }
                byte[] raw;
                try { raw = Convert.FromBase64String(ci.data ?? ""); }
                catch (Exception) { skipped.Add(ci.name + " (not base64)"); continue; }
                if (ci.frames != clip.Info.frames || raw.Length != ci.frames * ns)
                { skipped.Add($"{ci.name} ({ci.frames} frames, {raw.Length} bytes; the clip has {clip.Info.frames} frames, want {clip.Info.frames * ns} bytes)"); continue; }
                clip.Shapes = raw;
                matched++;
            }
            if (d.BlinkClip != null && d.BlinkClip.Shapes != null && d.BlinkFrame >= 0)
            {
                s.Closed = new float[ns];
                for (int i = 0; i < ns; i++) s.Closed[i] = d.BlinkClip.Shapes[d.BlinkFrame * ns + i] / 255f;
            }
            d.ShapeNote = $"{ns} corrective shape(s) from {s.File} on {matched} of {d.Clips.Count} clip(s)" +
                          (s.Closed != null ? ", closed eyes from " + d.BlinkClip.Info.name : "") +
                          (skipped.Count > 0 ? "; skipped: " + string.Join(", ", skipped) : "");
            return s;
        }

        /// <summary>The clip's shape weights (0..1) at time t, into w. lid: when given (the clip's own blink windows are
        /// played past), the eye shapes go straight from the first to the last frame of the window t falls in.</summary>
        internal void Sample(FaceClip c, float t, float[] w, bool lid)
        {
            Array.Clear(w, 0, w.Length);
            if (c == null || c.Shapes == null) return;
            int ns = Names.Length, nf = c.Info.frames;
            float f = Mathf.Clamp(t * c.Info.rate, 0f, nf - 1);
            int i0 = (int)f, i1 = Mathf.Min(i0 + 1, nf - 1);
            float a = f - i0;
            int win = -1;
            if (lid)
                for (int i = 0; i < c.BlinkFrom.Length; i++)
                    if (f > c.BlinkFrom[i] && f < c.BlinkTo[i]) { win = i; break; }
            int l0 = win >= 0 ? c.BlinkFrom[win] * ns : 0, l1 = win >= 0 ? c.BlinkTo[win] * ns : 0;
            float la = win >= 0 ? (f - c.BlinkFrom[win]) / Mathf.Max(1, c.BlinkTo[win] - c.BlinkFrom[win]) : 0f;
            int o0 = i0 * ns, o1 = i1 * ns;
            const float k = 1f / 255f;
            for (int i = 0; i < ns && i < w.Length; i++)
                w[i] = win >= 0 && Eye[i]
                    ? Mathf.LerpUnclamped(c.Shapes[l0 + i], c.Shapes[l1 + i], la) * k
                    : Mathf.LerpUnclamped(c.Shapes[o0 + i], c.Shapes[o1 + i], a) * k;
        }

        /// <summary>Per renderer, the blend shape index of each shape (-1 when the mesh lacks it); renderers with none are left out.</summary>
        internal List<(SkinnedMeshRenderer smr, int[] index)> Targets(IEnumerable<Renderer> renderers)
        {
            var o = new List<(SkinnedMeshRenderer, int[])>();
            foreach (var r in renderers)
            {
                if (!(r is SkinnedMeshRenderer smr) || smr.sharedMesh == null || smr.sharedMesh.blendShapeCount == 0) continue;
                if (o.Exists(x => x.Item1 == smr)) continue;
                var mesh = smr.sharedMesh;
                var at = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int b = 0; b < mesh.blendShapeCount; b++)
                {
                    string n = mesh.GetBlendShapeName(b);
                    at[n] = b;
                    int dot = n.LastIndexOf('.');
                    if (dot >= 0 && !at.ContainsKey(n.Substring(dot + 1))) at[n.Substring(dot + 1)] = b;
                }
                var idx = new int[Names.Length];
                int found = 0;
                for (int i = 0; i < Names.Length; i++) { idx[i] = at.TryGetValue(Names[i] ?? "", out int b) ? b : -1; if (idx[i] >= 0) found++; }
                if (found > 0) o.Add((smr, idx));
            }
            return o;
        }
    }
}
