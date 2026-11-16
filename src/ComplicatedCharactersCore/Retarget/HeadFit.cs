// Head gear lined up by landmarks. Every EFT hat, helmet, headset, face cover and pair of glasses was made on the same head and hangs on the
// same bone, so that head's crown, brow, bridge of the nose, nose tip, chin, back and sides are where each item expects them. The same points
// are found on her head the same way, and each head slot gets the move and the scale along each axis that best carries the game head's points
// onto hers, counting the points that slot rests on: glasses the bridge and the sides, a face cover the bridge, nose and chin, a helmet the
// crown, brow, back and sides. Before (0.4.x) an item only went from the game's head joint to hers, whatever her head's size and wherever her
// face sits off the joint. Points are read off both heads' skin (hair and lash cards left out) in the head's upright frame, from its joint.
// head_landmarks.txt beside the DLL, written from Blender empties by landmarks_review.py, replaces any of them.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace RetargetProto
{
    public partial class GearFit
    {
        const int Crown = 0, Brow = 1, Bridge = 2, Nose = 3, Chin = 4, Back = 5, Left = 6, Right = 7;
        static readonly string[] MarkNames = { "Crown", "Brow", "Bridge", "Nose", "Chin", "Back", "Left", "Right" };
        // 0.85 at first: her head is 0.85 of the game's across and 0.78 deep, and a balaclava held at 0.85 stood off the back of her head
        const float HeadScaleLow = 0.7f, HeadScaleHigh = 1.3f, MarksRetry = 2f;
        // a skinned item's vertex within HeadNear of the game's skin keeps its gap off her nearest skin, fully up to half of that, none at HeadNear;
        // her nearest skin is looked for within HeadReach, and a skin point's outward side is away from the skin's middle within SkinSide
        const float HeadNear = 0.03f, HeadReach = 0.05f, SkinSide = 0.03f;
        const int Sampled = 8;
        static readonly HashSet<string> HeadSlots = new HashSet<string> { "Headwear", "Earpiece", "FaceCover", "Eyewear" };

        // per slot, how much each point counts across, up and deep. An axis with no spread of points takes the mean scale of the others.
        static readonly Dictionary<string, Vector3[]> MarkWeights = new Dictionary<string, Vector3[]>
        {
            //                              Crown                 Brow                  Bridge                   Nose                  Chin                Back                    Left                     Right
            ["Headwear"]  = new[] { new Vector3(1, 1, 1), new Vector3(0, 1, 1), new Vector3(0, .5f, 0), Vector3.zero,           Vector3.zero,       new Vector3(0, 1, 1),   new Vector3(1, 1, .5f),  new Vector3(1, 1, .5f) },
            ["FaceCover"] = new[] { new Vector3(0, .5f, 0), new Vector3(0, 1, 1), new Vector3(1, 1, 1), new Vector3(0, 1, 1),   new Vector3(1, 1, 1), new Vector3(0, 0, .5f), new Vector3(1, .5f, .5f), new Vector3(1, .5f, .5f) },
            ["Eyewear"]   = new[] { Vector3.zero,           new Vector3(0, 1, 0), new Vector3(1, 2, 2), new Vector3(0, 1, 0),   Vector3.zero,       Vector3.zero,           new Vector3(1, 0, 0),    new Vector3(1, 0, 0) },
            ["Earpiece"]  = new[] { new Vector3(0, 1, 0), new Vector3(0, 0, 1), new Vector3(0, 1, 0),   Vector3.zero,           Vector3.zero,       new Vector3(0, 0, 1),   new Vector3(1, 1, 1),    new Vector3(1, 1, 1) },
        };

        Proxy _headProxy;
        Vector3[] _gameMarks, _herMarks;
        SkinGrid _gameSkin, _herSkin;       // each head's skin points in the upright frame, for nearest-skin look-ups
        int _gameHeadId, _failedId, _failedTries;
        float _marksAt;
        const int MarksTries = 3, UnposedTries = 8;
        const float UnposedRetry = 0.2f, UnposedTall = 0.6f;
        bool _herUnposed, _marksSoon;   // _marksSoon: her head is read again within UnposedRetry (Pending says so)
        int _unposedTries;
        const float MarksSame = 0.004f, MarksLopsided = 0.02f;
        // her points, read once: later reads would see her own head pulled in under headwear ("Head under headwear"), and her head doesn't change
        List<Vector3> _herPoints;
        Vector3[] _herFound;
        static bool _dumped;
        bool _headOn;
        // slot -> (scale, offset) in the head's upright frame: a point q off the game's head joint goes to scale * q + offset off hers
        readonly Dictionary<string, KeyValuePair<Vector3, Vector3>> _headFit = new Dictionary<string, KeyValuePair<Vector3, Vector3>>();
        readonly Dictionary<SkinnedMeshRenderer, KeyValuePair<Mesh, Mesh>> _headSkinned = new Dictionary<SkinnedMeshRenderer, KeyValuePair<Mesh, Mesh>>();
        string _headSkinKey = "", _headSkinWant = "";
        float _headSkinAt;

        // changes whenever the head fit does: the hair tuck works itself out again from the headwear's new place
        public int HeadFitVersion { get; private set; }

        // the head's upright frame: x across, y up, z ahead, whatever the head bone's own axes
        Quaternion HeadUpright() => _headProxy.Bone.rotation * Quaternion.Inverse(_headProxy.RestChar);

        // where a rigid head item goes this frame, from where the game puts it; false leaves it to the joint's move
        bool HeadPlace(Rigid r, Vector3 at, out Vector3 to, out Vector3 scale)
        {
            to = at; scale = Vector3.one;
            if (!_headOn || !_headFit.TryGetValue(r.Slot, out var fit)) return false;
            var up = HeadUpright();
            var q = Quaternion.Inverse(up) * (at - _headProxy.Bone.position);
            to = _headProxy.P.position + up * (Vector3.Scale(fit.Key, q) + fit.Value);
            scale = AlongFacing(r.T.rotation, up, fit.Key);
            return true;
        }

        // after Tick, with her skins: finds the points once per game head, and reshapes skinned head items (balaclavas) to them
        public void HeadGear(IReadOnlyList<SkinnedMeshRenderer> herSkins, bool on)
        {
            bool want = on && Mode != 0;
            float now = Time.realtimeSinceStartup;
            if (!want) _marksSoon = false;
            if (want && _headProxy == null)
                foreach (var kv in _her) if (kv.Key != null && kv.Key.name == E + "Head") { _headProxy = Get(kv.Key, false, null); break; }
            if (want && _headProxy != null && now >= _marksAt)
            {
                _marksAt = now + MarksRetry;
                int id = GameHeadId(out string heads);
                if (_gameHeadId != 0 && id != _gameHeadId) Note($"head marks: the game's head is new: {_gameHeads} -> {heads}");
                _gameHeads = heads;
                // a head whose points weren't found is tried MarksTries times, further apart each time, then left until the head changes:
                // the 0.5.19 raid measured a head that had none every 2 s, 40-60 ms each, for the whole raid
                if (id != _failedId) _failedTries = 0;
                bool again = id != _gameHeadId || _gameMarks == null || _herMarks == null;
                if (again && _failedTries < MarksTries)
                {
                    _herUnposed = false;
                    Measure(herSkins, id);
                    // CCC 1.0.2: her head read far taller than a head is not posed yet (a worn head's stand-ins on its first frame): read
                    // again shortly, not counted as a failed try
                    _marksSoon = _herUnposed && _unposedTries < UnposedTries;
                    if (_marksSoon) { _unposedTries++; _marksAt = now + UnposedRetry; }
                    else if (_gameMarks == null || _herMarks == null) { _failedId = id; _failedTries++; _marksAt = now + MarksRetry * (1 << (2 * _failedTries)); }
                }
            }
            bool use = want && _gameMarks != null && _herMarks != null;
            if (use != _headOn) { _headOn = use; HeadFitVersion++; }

            string key = "";
            if (use)
            {
                var ids = new List<int>();
                foreach (var kv in _bound)
                    if (kv.Key != null && LiveHead(kv.Value.Slot) && kv.Key.rootBone == kv.Value.ProxyRoot && kv.Key.gameObject.activeInHierarchy)
                        ids.Add(kv.Key.GetInstanceID());
                ids.Sort();
                if (ids.Count > 0) key = $"{string.Join(",", ids)}|{HeadFitVersion}|{GearAdjust.Version}|{Mode}";
            }
            if (key != _headSkinWant) { _headSkinWant = key; _headSkinAt = now + ConformDelay; }
            if (key == _headSkinKey || now < _headSkinAt) return;
            HeadUnfit();
            _headSkinKey = key;
            if (key == "") return;
            try { FitHeadSkins(); }
            catch (Exception e) { HeadUnfit(); _headSkinKey = key; RetargetPlugin.Log.LogWarning($"gear {_name}: head fit failed: {e}"); }
        }

        public void HeadUnfit()
        {
            foreach (var kv in _headSkinned) FemMeshes.PutBack(kv.Key, kv.Value.Key, kv.Value.Value);   // CCC 1.0.8: also under Fem's copy of ours
            _headSkinned.Clear();
            _headSkinKey = "";
        }

        // the game's head by its skins' names and sizes, the ones on its head bone only: in the 0.5.19 raid each new mesh copy of a bot's body
        // (another mod reshaping it) measured the head again, and each measure worked out the hair tuck again (about 140 ms)
        int GameHeadId(out string heads)
        {
            int h = 17;
            var names = new StringBuilder();
            foreach (var s in GameSkins())
            {
                if (s == null || s.sharedMesh == null) continue;
                bool onHead = false;
                foreach (var b in s.bones) if (b != null && GameName(b) == E + "Head") { onHead = true; break; }
                if (!onHead) continue;
                // by the renderer's name, not the mesh's: Fem Reshape swaps in copies named _fem, _fem_fit, which read as a new head (0.5.30 raid)
                h = h * 31 + (s.name.GetHashCode() ^ s.sharedMesh.vertexCount);
                names.Append(names.Length > 0 ? ", " : "").Append(s.name).Append(' ').Append(s.sharedMesh.vertexCount);
            }
            heads = names.ToString();
            return h;
        }
        string _gameHeads = "";

        // each of the game's skins on its head bone: vertices, how many are cards, and its sections' shaders, for the log
        string GameHeadSkins()
        {
            var sb = new StringBuilder();
            foreach (var s in GameSkins())
            {
                if (s == null || s.sharedMesh == null) continue;
                bool onHead = false;
                foreach (var t in s.bones) if (t != null && GameName(t) == E + "Head") { onHead = true; break; }
                if (!onHead) continue;
                var shape = Shape(s, false);
                int cards = 0, skin = 0;
                foreach (bool c in shape.Card) if (c) cards++;
                foreach (bool c in shape.Skin) if (c) skin++;
                var shaders = new List<string>();
                foreach (var m in s.sharedMaterials) shaders.Add(m == null ? "none" : $"{m.shader?.name} q{m.renderQueue}");
                var mesh = s.sharedMesh;
                var tris = new List<string>();
                for (int k = 0; k < mesh.subMeshCount; k++)
                    tris.Add($"{mesh.GetSubMesh(k).indexCount / 3}/{(mesh.isReadable ? mesh.GetTriangles(k).Length / 3 : -1)}");
                sb.Append(sb.Length > 0 ? "; " : "").Append($"{s.name} ({mesh.name}) {mesh.vertexCount} verts, {cards} cards, {skin} skin, " +
                    $"{(mesh.isReadable ? "readable" : "not readable")}, {mesh.boneWeights.Length} weights, triangles by section (drawn/CPU) {string.Join(" ", tris)}, " +
                    $"{mesh.subMeshCount} sections [{string.Join(", ", shaders)}], {(s.enabled && s.gameObject.activeInHierarchy ? "on" : "off")}");
            }
            return sb.ToString();
        }

        void Measure(IReadOnlyList<SkinnedMeshRenderer> herSkins, int id)
        {
            var up = HeadUpright();
            var inv = Quaternion.Inverse(up);
            var gameAt = _headProxy.Bone.position;
            // her joint itself: the proxy is placed only by the next Tick, and the first measure (0.5.0 bench) took her points 1.6 m up
            var herAt = _headProxy.Her != null ? _headProxy.Her.position : _headProxy.P.position;
            var game = new List<Vector3>();
            var none = new List<Vector3>();
            ReadSkin(GameSkins(), GameName, true, false, w => inv * (w - gameAt), float.MinValue, float.MaxValue, game, none);
            bool herNew = _herPoints == null;
            if (herNew)
            {
                _herPoints = new List<Vector3>();
                ReadSkin(herSkins, HerEftNames(), true, false, w => inv * (w - herAt), float.MinValue, float.MaxValue, _herPoints, none, true);
                float yLo = float.MaxValue, yHi = float.MinValue;
                foreach (var p in _herPoints) { yLo = Mathf.Min(yLo, p.y); yHi = Mathf.Max(yHi, p.y); }
                if (_herPoints.Count > 0 && yHi - yLo > UnposedTall)
                {
                    Note($"head marks: her head ({_herPoints.Count} points) reads {(yHi - yLo) * 1000f:0} mm tall, not posed yet; read again shortly");
                    _herPoints = null;
                    _herUnposed = true;
                    return;
                }
            }
            var her = _herPoints;
            var oldGame = _gameMarks;
            var oldHer = _herMarks;
            var oldFit = new Dictionary<string, KeyValuePair<Vector3, Vector3>>(_headFit);
            _gameHeadId = id;
            _gameMarks = _herMarks = null;
            _headFit.Clear();
            var facing = _anchor().rotation;
            string tilt = $"upright frame off her facing by {Vector3.Angle(up * Vector3.up, facing * Vector3.up):0} deg up, {Vector3.Angle(up * Vector3.forward, facing * Vector3.forward):0} deg ahead";
            // a measure that fails or comes out lopsided keeps the last good points: in 0.5.27's raid a bot's head read once with its sides
            // 40 mm apart and its crown 49 mm low (helmet scaled 1.3), and a failed read switched the fit off and on, each a hair tuck again
            bool Keep(string what)
            {
                if (oldGame == null || oldHer == null) { Note($"head marks: the game's head ({game.Count} points): {what}; {tilt}; skins {GameHeadSkins()}"); return false; }
                _gameMarks = oldGame; _herMarks = oldHer;
                foreach (var kv in oldFit) _headFit[kv.Key] = kv.Value;
                Note($"head marks: the game's head ({game.Count} points): {what}; kept the last points");
                return true;
            }
            if (!FindMarks(game, out var gm, out string why)) { Keep(why); return; }
            string odd = Lopsided(gm);
            if (odd != null) { Keep($"{odd} ({Marks(gm)})"); return; }
            Vector3[] hm = _herFound;
            if (hm == null && !FindMarks(her, out hm, out why)) { _herPoints = null; Note($"head marks: her head ({her.Count} points): {why}; {tilt}"); return; }
            if (_herFound == null) { _herFound = (Vector3[])hm.Clone(); _herSkin = new SkinGrid(her); }
            hm = (Vector3[])_herFound.Clone();
            int replaced = Override(gm, hm);
            _gameMarks = gm;
            _herMarks = hm;
            _gameSkin = new SkinGrid(game);
            // the same head measured again (a new mesh copy, a new look): its fit and everything worked out from it stay
            // by the mean, so a jaw a few mm open (a bot's chin read -55 then -63 mm in 0.5.27's raid) isn't a new head
            bool same = oldGame != null;
            if (same)
            {
                float off = 0f;
                for (int i = 0; i < gm.Length; i++) off += (gm[i] - oldGame[i]).magnitude;
                same = off / gm.Length < MarksSame;
            }
            if (same)
            {
                _gameMarks = oldGame;
                foreach (var kv in MarkWeights) { FitSlot(kv.Value, oldGame, hm, out var s0, out var t0); _headFit[kv.Key] = new KeyValuePair<Vector3, Vector3>(s0, t0); }
                return;
            }
            RetargetPlugin.Log.LogInfo($"gear {_name}: head marks from {game.Count} of the game's and {her.Count} of her skin points, {tilt}{(replaced > 0 ? $", {replaced} from head_landmarks.txt" : "")}");
            RetargetPlugin.Log.LogInfo($"gear {_name}: head marks game {Marks(gm)}");
            RetargetPlugin.Log.LogInfo($"gear {_name}: head marks game skins {GameHeadSkins()}");
            RetargetPlugin.Log.LogInfo($"gear {_name}: head marks her  {Marks(hm)}");
            foreach (var kv in MarkWeights)
            {
                FitSlot(kv.Value, gm, hm, out var s, out var t);
                _headFit[kv.Key] = new KeyValuePair<Vector3, Vector3>(s, t);
                RetargetPlugin.Log.LogInfo($"gear {_name}: head fit {kv.Key}: scale {s.x:0.000} {s.y:0.000} {s.z:0.000}, move {t.x * 1000f:0} {t.y * 1000f:0} {t.z * 1000f:0} mm, " +
                    $"its points off hers {Miss(kv.Value, gm, hm, Vector3.one, Vector3.zero) * 1000f:0.0} mm by the joint, {Miss(kv.Value, gm, hm, s, t) * 1000f:0.0} mm fitted");
            }
            HeadFitVersion++;
            // the first measure in the game is written for landmarks_review.py; each is about 1 MB
            if (!_dumped)
            {
                _dumped = true;
                try { Dump(game, her); } catch (Exception e) { Note($"head marks: dump not written: {e.Message}"); }
            }
        }

        // a head is near enough mirror-even in its upright frame: the middle points on its middle, the sides level and as far out
        static string Lopsided(Vector3[] m)
        {
            foreach (int i in new[] { Crown, Brow, Bridge, Nose, Chin, Back })
                if (Mathf.Abs(m[i].x) > MarksLopsided) return $"{MarkNames[i]} {m[i].x * 1000f:0} mm off the middle";
            if (Mathf.Abs(m[Left].x + m[Right].x) > MarksLopsided || Mathf.Abs(m[Left].y - m[Right].y) > MarksLopsided) return "its sides uneven";
            return null;
        }

        static string Marks(Vector3[] m)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < m.Length; i++) sb.Append($"{MarkNames[i]} {m[i].x * 1000f:0} {m[i].y * 1000f:0} {m[i].z * 1000f:0}{(i + 1 < m.Length ? ", " : " mm")}");
            return sb.ToString();
        }

        // the points on one head, from its skin in its upright frame. Each is a mean of the skin near the extreme, so one stray vertex can't carry it.
        static bool FindMarks(List<Vector3> pts, out Vector3[] marks, out string why)
        {
            var m = marks = new Vector3[MarkNames.Length];
            why = "";
            if (pts.Count < 300) { why = "too few skin points"; return false; }
            float top = float.MinValue, xLo = float.MaxValue, xHi = float.MinValue;
            foreach (var p in pts) { top = Mathf.Max(top, p.y); xLo = Mathf.Min(xLo, p.x); xHi = Mathf.Max(xHi, p.x); }
            float x0 = (xLo + xHi) * 0.5f;
            var mid = pts.FindAll(p => Mathf.Abs(p.x - x0) < 0.012f);
            if (mid.Count < 50) { why = $"{mid.Count} points down the middle"; return false; }
            m[Crown] = Mean(pts, p => p.y > top - 0.004f);

            // the nose tip: the furthest ahead down the middle, below the forehead
            float noseZ = float.MinValue;
            foreach (var p in mid) if (p.y < top - 0.06f) noseZ = Mathf.Max(noseZ, p.z);
            if (noseZ == float.MinValue) { why = "no face below the forehead"; return false; }
            m[Nose] = Mean(mid, p => p.y < top - 0.06f && p.z > noseZ - 0.003f);
            // the chin: down the face's middle line from under the nose to where it drops back under the jaw (1.5 cm in one row), the
            // point furthest out 40 degrees below ahead. Furthest out 45 degrees down over the whole head took the bottom of the neck on
            // both heads (0.5.0's dump, in Blender); her chin sits 2 cm behind her lips, the game's 1 cm.
            const float bin = 0.004f;
            float last = float.NaN, best = float.MinValue, chinY = float.NaN, chinZ = 0f;
            float ahead = Mathf.Cos(40f * Mathf.Deg2Rad), down = Mathf.Sin(40f * Mathf.Deg2Rad);
            for (float y = m[Nose].y - 0.02f; y > m[Nose].y - 0.16f; y -= bin)
            {
                float z = float.MinValue;
                foreach (var p in mid) if (p.y >= y - bin && p.y < y) z = Mathf.Max(z, p.z);
                if (z == float.MinValue) continue;
                if (!float.IsNaN(last) && z < last - 0.015f) break;
                last = z;
                float yc = y - bin * 0.5f, score = z * ahead - yc * down;
                if (score > best) { best = score; chinY = yc; chinZ = z; }
            }
            if (float.IsNaN(chinY)) { why = "nothing below the nose"; return false; }
            m[Chin] = new Vector3(x0, chinY, chinZ);
            // the bridge, between the eyes: the deepest point of the face's middle line between the nose tip and the brow
            float bestZ = float.MaxValue, bestY = 0f;
            int bins = 0;
            for (float y = m[Nose].y + 0.01f; y < m[Nose].y + 0.07f; y += bin)
            {
                float z = float.MinValue;
                foreach (var p in mid) if (p.y >= y && p.y < y + bin) z = Mathf.Max(z, p.z);
                if (z == float.MinValue) continue;
                bins++;
                if (z < bestZ) { bestZ = z; bestY = y + bin * 0.5f; }
            }
            if (bins < 5) { why = $"{bins} rows between the nose and the brow"; return false; }
            m[Bridge] = new Vector3(x0, bestY, bestZ);
            float browZ = float.MinValue;
            foreach (var p in mid) if (p.y > bestY + 0.005f && p.y < bestY + 0.04f) browZ = Mathf.Max(browZ, p.z);
            if (browZ == float.MinValue) { why = "no brow above the bridge"; return false; }
            m[Brow] = Mean(mid, p => p.y > bestY + 0.005f && p.y < bestY + 0.04f && p.z > browZ - 0.003f);
            // the sides and back at the temples, above the ears, where a helmet rests: 0 to 3 cm over the bridge took the ears' tips
            var band = pts.FindAll(p => p.y > bestY + 0.03f && p.y < bestY + 0.06f);
            if (band.Count < 30) { why = "no temples"; return false; }
            float bx = float.MinValue, sx = float.MaxValue, bz = float.MaxValue;
            foreach (var p in band) { bx = Mathf.Max(bx, p.x); sx = Mathf.Min(sx, p.x); bz = Mathf.Min(bz, p.z); }
            m[Left] = Mean(band, p => p.x > bx - 0.003f);
            m[Right] = Mean(band, p => p.x < sx + 0.003f);
            m[Back] = Mean(band, p => p.z < bz + 0.003f);

            float tall = m[Crown].y - m[Chin].y, wide = m[Left].x - m[Right].x, deep = m[Brow].z - m[Back].z;
            if (tall < 0.14f || tall > 0.32f || wide < 0.09f || wide > 0.24f || deep < 0.12f || deep > 0.28f || m[Nose].z <= m[Bridge].z)
            {
                why = $"not a head's shape: {tall * 1000f:0} tall, {wide * 1000f:0} wide, {deep * 1000f:0} deep, nose {(m[Nose].z - m[Bridge].z) * 1000f:0} mm ahead of the bridge";
                return false;
            }
            return true;
        }

        // A head's skin points in centimetre cells. 0.5.1 kept the gap to the skin's furthest radius in each direction from the skull's middle,
        // and under the chin that radius was the neck's: the buffalo mask went from 6 vertices inside her to 152. The nearest skin point does not.
        sealed class SkinGrid
        {
            const float Size = 0.01f;
            readonly List<Vector3> _pts;
            readonly Dictionary<long, List<int>> _cells = new Dictionary<long, List<int>>();
            readonly Dictionary<int, Vector3> _out = new Dictionary<int, Vector3>();

            public SkinGrid(List<Vector3> pts)
            {
                _pts = pts;
                for (int i = 0; i < pts.Count; i++)
                {
                    long k = Key(Cell(pts[i].x), Cell(pts[i].y), Cell(pts[i].z));
                    if (!_cells.TryGetValue(k, out var list)) _cells[k] = list = new List<int>();
                    list.Add(i);
                }
            }

            static int Cell(float a) => Mathf.FloorToInt(a / Size);
            static long Key(int x, int y, int z) => ((long)(x & 0x1FFFFF) << 42) | ((long)(y & 0x1FFFFF) << 21) | (long)(z & 0x1FFFFF);

            // the nearest skin point within reach and its outward side: away from the middle of the skin around it. Looked for in shells of
            // cells outward from p's own, stopping once no further shell can hold a nearer point: the 0.5.19 bench took 1.3-2.5 s per
            // balaclava with every cell within reach read for each of its vertices
            public bool Nearest(Vector3 p, float within, out Vector3 at, out Vector3 outward)
            {
                at = outward = Vector3.zero;
                int best = -1;
                float bd = within * within;
                int cx = Cell(p.x), cy = Cell(p.y), cz = Cell(p.z);
                int reach = Mathf.CeilToInt(within / Size);
                for (int r = 0; r <= reach; r++)
                {
                    // every point in shell r or beyond is at least (r - 1) cells away
                    if (best >= 0 && (r - 1) * Size * ((r - 1) * Size) >= bd) break;
                    for (int x = cx - r; x <= cx + r; x++)
                        for (int y = cy - r; y <= cy + r; y++)
                            for (int z = cz - r; z <= cz + r; z++)
                            {
                                if (Math.Abs(x - cx) != r && Math.Abs(y - cy) != r && Math.Abs(z - cz) != r) continue;
                                if (!_cells.TryGetValue(Key(x, y, z), out var list)) continue;
                                for (int j = 0; j < list.Count; j++)
                                {
                                    float d = (_pts[list[j]] - p).sqrMagnitude;
                                    if (d < bd) { bd = d; best = list[j]; }
                                }
                            }
                }
                if (best < 0) return false;
                at = _pts[best];
                if (!_out.TryGetValue(best, out outward))
                {
                    var sum = Vector3.zero;
                    int n = 0;
                    int s = Mathf.CeilToInt(SkinSide / Size), ax = Cell(at.x), ay = Cell(at.y), az = Cell(at.z);
                    for (int x = ax - s; x <= ax + s; x++)
                        for (int y = ay - s; y <= ay + s; y++)
                            for (int z = az - s; z <= az + s; z++)
                            {
                                if (!_cells.TryGetValue(Key(x, y, z), out var list)) continue;
                                for (int j = 0; j < list.Count; j++)
                                    if ((_pts[list[j]] - at).sqrMagnitude < SkinSide * SkinSide) { sum += _pts[list[j]]; n++; }
                            }
                    outward = n > 0 ? (at - sum / n).normalized : Vector3.zero;
                    _out[best] = outward;
                }
                return outward != Vector3.zero;
            }

            // how far a point is out of the skin (below 0 inside it), the skin point and the outward way through the point; false where no
            // skin is within reach. The way is the line to the nearest point, which is the skin's normal there; the middle only gives its sign.
            public bool Gap(Vector3 p, float within, out float gap, out Vector3 skin, out Vector3 outward)
            {
                gap = 0f;
                if (!Nearest(p, within, out skin, out var side)) { outward = Vector3.zero; return false; }
                var d = p - skin;
                float r = d.magnitude;
                outward = r > 0.001f ? d / r * Mathf.Sign(Vector3.Dot(d, side)) : side;
                gap = r > 0.001f ? Vector3.Dot(d, outward) : 0f;
                return true;
            }
        }

        static Vector3 Mean(List<Vector3> pts, Predicate<Vector3> keep)
        {
            var sum = Vector3.zero;
            int n = 0;
            foreach (var p in pts) if (keep(p)) { sum += p; n++; }
            return n > 0 ? sum / n : Vector3.zero;
        }

        // per axis, the weighted least-squares scale and offset from the game's points to hers
        static void FitSlot(Vector3[] w, Vector3[] g, Vector3[] h, out Vector3 s, out Vector3 t)
        {
            s = Vector3.one;
            t = Vector3.zero;
            var known = new bool[3];
            float sum = 0f;
            int count = 0;
            for (int a = 0; a < 3; a++)
            {
                float sw = 0f, mg = 0f, mh = 0f;
                for (int i = 0; i < w.Length; i++) { float k = w[i][a]; if (k <= 0f) continue; sw += k; mg += k * g[i][a]; mh += k * h[i][a]; }
                if (sw <= 0f) continue;
                mg /= sw; mh /= sw;
                float var = 0f, cov = 0f;
                for (int i = 0; i < w.Length; i++) { float k = w[i][a]; if (k <= 0f) continue; var += k * (g[i][a] - mg) * (g[i][a] - mg); cov += k * (g[i][a] - mg) * (h[i][a] - mh); }
                // points less than a centimetre apart give no scale
                if (var > sw * 0.0001f) { s[a] = Mathf.Clamp(cov / var, HeadScaleLow, HeadScaleHigh); known[a] = true; sum += s[a]; count++; }
                t[a] = mh - s[a] * mg;
            }
            if (count == 0 || count == 3) return;
            float mean = sum / count;
            for (int a = 0; a < 3; a++)
            {
                if (known[a]) continue;
                // the same mean place with the other axes' scale
                float sw = 0f, mg = 0f, mh = 0f;
                for (int i = 0; i < w.Length; i++) { float k = w[i][a]; if (k <= 0f) continue; sw += k; mg += k * g[i][a]; mh += k * h[i][a]; }
                s[a] = mean;
                if (sw > 0f) t[a] = mh / sw - mean * mg / sw;
            }
        }

        // the weighted mean distance from the game's points, carried, to hers
        static float Miss(Vector3[] w, Vector3[] g, Vector3[] h, Vector3 s, Vector3 t)
        {
            float sum = 0f, sw = 0f;
            for (int i = 0; i < w.Length; i++)
                for (int a = 0; a < 3; a++)
                {
                    float k = w[i][a];
                    if (k <= 0f) continue;
                    float d = s[a] * g[i][a] + t[a] - h[i][a];
                    sum += k * d * d;
                    sw += k;
                }
            return sw > 0f ? Mathf.Sqrt(sum / sw) : 0f;
        }

        // "game Crown x y z" or "her Chin x y z", metres in the head's upright frame off its joint
        static int Override(Vector3[] game, Vector3[] her)
        {
            string path = Path.Combine(RetargetPlugin.Dir, "head_landmarks.txt");
            if (!File.Exists(path)) return 0;
            int n = 0;
            foreach (var raw in File.ReadAllLines(path))
            {
                var parts = raw.Trim().Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 5 || parts[0].StartsWith("#")) continue;
                int i = Array.IndexOf(MarkNames, parts[1]);
                var to = parts[0] == "game" ? game : parts[0] == "her" ? her : null;
                if (i < 0 || to == null) continue;
                if (!float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) ||
                    !float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float y) ||
                    !float.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float z)) continue;
                to[i] = new Vector3(x, y, z);
                n++;
            }
            return n;
        }

        // both heads' points and marks, for landmarks_review.py to build the Blender file from
        void Dump(List<Vector3> game, List<Vector3> her)
        {
            var sb = new StringBuilder();
            string V(Vector3 v) => string.Format(CultureInfo.InvariantCulture, "[{0:0.#####},{1:0.#####},{2:0.#####}]", v.x, v.y, v.z);
            void Head(string name, List<Vector3> pts, Vector3[] marks, bool last)
            {
                sb.Append($"\"{name}\":{{\"marks\":{{");
                for (int i = 0; i < marks.Length; i++) sb.Append($"\"{MarkNames[i]}\":{V(marks[i])}{(i + 1 < marks.Length ? "," : "")}");
                sb.Append("},\"points\":[");
                int step = Math.Max(1, pts.Count / 8000);
                for (int i = 0; i < pts.Count; i += step) sb.Append(i > 0 ? "," : "").Append(V(pts[i]));
                sb.Append("]}").Append(last ? "" : ",");
            }
            sb.Append("{\"frame\":\"the head's upright frame, metres off its joint: x across, y up, z ahead (Unity)\",");
            Head("game", game, _gameMarks, false);
            Head("her", her, _herMarks, false);
            sb.Append("\"fit\":{");
            int k = 0;
            foreach (var kv in _headFit)
                sb.Append(k++ > 0 ? "," : "").Append($"\"{kv.Key}\":{{\"scale\":{V(kv.Value.Key)},\"move\":{V(kv.Value.Value)}}}");
            sb.Append("}}");
            File.WriteAllText(Path.Combine(RetargetPlugin.Dir, "head_landmarks_dump.json"), sb.ToString());
        }

        // a balaclava or other skinned head item: each vertex on the head bone goes where the slot's fit takes it, written in bind space as the conform does
        void FitHeadSkins()
        {
            var up = HeadUpright();
            var inv = Quaternion.Inverse(up);
            var herAt = _headProxy.P.position;
            var bake = new Mesh();
            try
            {
                foreach (var kv in new List<KeyValuePair<SkinnedMeshRenderer, Bound>>(_bound))
                {
                    var s = kv.Key;
                    var b = kv.Value;
                    if (s == null || !LiveHead(b.Slot) || s.rootBone != b.ProxyRoot || !s.gameObject.activeInHierarchy || s.name.Contains("SHADOW")) continue;
                    if (!_headFit.TryGetValue(b.Slot, out var fit)) continue;
                    var worn = s.sharedMesh;
                    if (worn == null) continue;
                    // a mesh with no CPU copy is read from its GPU copy (CCC 1.0.1); before, it was left at the joint with only a note
                    var mesh = MeshRead.Readable(worn, $"gear {_name}: head fit {s.name}");
                    if (mesh == null) continue;
                    s.BakeMesh(bake, true);
                    var v = bake.vertices;
                    int n = mesh.vertexCount;
                    if (v.Length != n) continue;
                    var t0 = DateTime.UtcNow;
                    var onHead = new bool[b.Bones.Length];
                    for (int j = 0; j < onHead.Length; j++) onHead[j] = b.Bones[j] != null && GameName(b.Bones[j]) == E + "Head";
                    var bones = s.bones;
                    var binds = mesh.bindposes;
                    var skin = new Matrix4x4[bones.Length];
                    for (int j = 0; j < bones.Length && j < binds.Length; j++) skin[j] = bones[j] != null ? bones[j].localToWorldMatrix * binds[j] : Matrix4x4.zero;
                    var weights = mesh.boneWeights;
                    var bind = mesh.vertices;
                    var m = s.transform.localToWorldMatrix;
                    int moved = 0, kept = 0, insideGame = 0, insideFit = 0, insideKept = 0;
                    float most = 0f;
                    float Share(int bi, float wt) => bi >= 0 && bi < onHead.Length && onHead[bi] ? wt : 0f;
                    bool Inside(Vector3 p) => _herSkin.Gap(p, HeadReach, out float g, out _, out _) && g < -InsideDepth;
                    var move = new Vector3[n];
                    for (int i = 0; i < n && i < weights.Length; i++)
                    {
                        var w = weights[i];
                        float k = Share(w.boneIndex0, w.weight0) + Share(w.boneIndex1, w.weight1) + Share(w.boneIndex2, w.weight2) + Share(w.boneIndex3, w.weight3);
                        if (k <= 0f) continue;
                        // drawn now on the head copy, which sits at her joint as the game's head bone sits at its own: the game's place
                        var q = inv * (m.MultiplyPoint3x4(v[i]) - herAt);
                        var p = Vector3.Scale(fit.Key, q) + fit.Value;
                        // one scale can't take a face cover onto her face and her skull at once (0.5.0 bench: her face through the
                        // balaclava's front, its back off her head): a vertex near the game's skin keeps its gap off it on hers
                        // the counts for the log, on one vertex in Sampled: each is two more look-ups
                        bool count = i % Sampled == 0;
                        if (count && _gameSkin.Gap(q, HeadReach, out float gq, out _, out _) && gq < -InsideDepth) insideGame++;
                        if (count && Inside(p)) insideFit++;
                        if (_gameSkin.Gap(q, HeadNear, out float clear, out var gs, out _) && _herSkin.Gap(p, HeadReach, out _, out var hs, out var dir))
                        {
                            // fully kept up to half of HeadNear, fading out by HeadNear, so the fitted rest of the item joins without a step
                            float f = Mathf.Clamp01(((q - gs).magnitude - HeadNear) / (-0.5f * HeadNear));
                            p = Vector3.Lerp(p, hs + dir * clear, f);
                            kept++;
                        }
                        if (count && Inside(p)) insideKept++;
                        move[i] = (p - q) * k;
                        moved++;
                    }
                    if (moved == 0) continue;
                    Smooth(bind, mesh.triangles, move);
                    for (int i = 0; i < n && i < weights.Length; i++)
                    {
                        if (move[i] == Vector3.zero) continue;
                        bind[i] += Unskin(Blend(skin, weights[i]), up * move[i]);
                        most = Mathf.Max(most, move[i].magnitude);
                    }
                    var copy = UnityEngine.Object.Instantiate(mesh);
                    copy.name = mesh.name + "_headfit";
                    copy.vertices = bind;
                    copy.RecalculateBounds();
                    _headSkinned[s] = new KeyValuePair<Mesh, Mesh>(FemMeshes.BaseOf(worn), copy);   // CCC 1.0.8: the item's own mesh, not Fem's copy of it
                    s.sharedMesh = copy;
                    RetargetPlugin.Log.LogInfo($"gear {_name}: head fit {b.Slot} skin {s.name} ({b.Item}): {moved} of {n} vertices on the head, {kept} keep their gap off the skin, " +
                        $"of one in {Sampled}: inside the game's head {insideGame}, inside her {insideFit} by the landmarks alone -> {insideKept}; most {most * 1000f:0} mm, {(DateTime.UtcNow - t0).TotalMilliseconds:0} ms");
                }
            }
            finally { UnityEngine.Object.Destroy(bake); }
        }
    }
}
