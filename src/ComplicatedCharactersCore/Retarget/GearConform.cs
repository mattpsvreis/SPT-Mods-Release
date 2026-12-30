// Vests, rigs and packs placed and scaled to her torso. By default each item moves as one piece: one rise by her hip and shoulder joints, one
// scale across and one deep about her centre line, fitted to where its vertices near the body want to be, and Fem Reshape fits it from there.
// With "Gear bends to her shape" on, the per-vertex fit below is kept instead.
// Vests, rigs and packs take her shape, not only her joints. A push and a scale of the whole item can't bring a vest made round the game's
// torso onto a narrow waist, a bust and a curved back: on the 0.3.9 random-loadout bench every vest was 9-15 % inside her, all of it at her
// back and left 35-50 mm deep, against 5-6 % and 15-25 mm on the game's body. Here each vertex of the item keeps the clearance it has off the
// game's body where the game puts it: the same vertex, baked on the game's bones and on hers, is measured out from each body's centre line
// against that body's skin in its cell, and moved out or in along her own radius by the difference. The moves are smoothed over the item's
// surface, so a panel bends as one piece, and written into a copy of its mesh in bind space, so they ride with its bones as the tuck does.
// Worked out again when what is worn, its adjust or the fit mode changes; the item's own mesh goes back when it comes off or she does.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace RetargetProto
{
    public partial class GearFit
    {
        // ConformNear: how far off the game's body a vertex may rest to take its own move; ConformRise: the most a vertex is moved up or down
        const float ConformMax = 0.08f, ConformDelay = 0.5f, ConformWeld = 0.0001f, ConformNear = 0.05f, ConformRise = 0.15f, FollowCell = 0.04f;
        const int ConformSmooth = 12;
        static readonly HashSet<string> ConformSlots = new HashSet<string> { "ArmorVest", "TacticalVest", "Backpack" };

        // her gear skin -> (the item's own mesh, the conformed copy)
        readonly Dictionary<SkinnedMeshRenderer, KeyValuePair<Mesh, Mesh>> _conformed = new Dictionary<SkinnedMeshRenderer, KeyValuePair<Mesh, Mesh>>();
        string _conformKey = "", _conformWant = "", _conformWas = "";
        float _conformAt;

        // after Tick: the gear is bound and posed for this frame
        public void ConformGear(IReadOnlyList<SkinnedMeshRenderer> herSkins, bool on)
        {
            string key = "";
            if (on && Mode != 0)
            {
                var ids = new List<int>();
                foreach (var kv in _bound)
                    if (kv.Key != null && !kv.Value.Own && ConformSlots.Contains(kv.Value.Slot) && kv.Key.rootBone == kv.Value.ProxyRoot && kv.Key.gameObject.activeInHierarchy)
                        ids.Add(kv.Key.GetInstanceID());
                ids.Sort();
                if (ids.Count > 0) key = $"{string.Join(",", ids)}|{GearAdjust.Version}|{Mode}|{(RetargetPlugin.SharedConformBend.Value ? "bend" : "piece")}";
            }
            if (key != _conformWant) { _conformWant = key; _conformAt = Time.realtimeSinceStartup + ConformDelay; _conformTries = 0; }
            if (key == _conformKey || Time.realtimeSinceStartup < _conformAt) return;
            if ((_conformKey != "" || _conformWas != "") && !_conformKey.StartsWith("~")) Note($"conform again: {(_conformKey != "" ? _conformKey : "(none since " + _conformWas + ")")} -> {(key != "" ? key : "none")}");
            if (key == "" && _conformKey != "") _conformWas = _conformKey;
            Unconform();
            _conformKey = key;
            if (key == "") return;
            _readUnready = false;
            try { Conform(herSkins); }
            catch (Exception e) { Unconform(); _conformKey = key; RetargetPlugin.Log.LogWarning($"gear {_name}: conform failed: {e}"); }
            if (_readUnready && _conformTries < ReadTries) { _conformKey = "~" + key; _conformAt = Time.realtimeSinceStartup + ReadGap(_conformTries++); }
            else if (_readUnready) Note($"conform: still read wild after {ReadTries} tries, left until the gear changes");
        }
        int _conformTries;

        // the items' own meshes back; worked out again on the next frame that wants it
        public void Unconform()
        {
            foreach (var kv in _conformed) FemMeshes.PutBack(kv.Key, kv.Value.Key, kv.Value.Value);   // CCC 1.0.8: also under Fem's copy of ours
            _conformed.Clear();
            _conformKey = "";
        }

        // CCC 0.4.12: a worn head drawn on her skeleton (RetargetWornHead) is skinned to stand-ins of EFT's bones, not to her joints:
        // its stand-ins answer by the EFT bone they stand for. Before, none of its skin was read as her head: the head marks found
        // too few points on every worn head (Minhee's read 81 to 132), so head gear was never fitted to it and nothing tucked under it.
        public Func<Transform, string> WornEft;

        Func<Transform, string> HerEftNames()
        {
            var herEft = new Dictionary<Transform, string>();
            foreach (var kv in _her) if (kv.Value != null) herEft[kv.Value] = kv.Key.name;
            var worn = WornEft;
            return b =>
            {
                for (; b != null; b = b.parent)
                {
                    if (herEft.TryGetValue(b, out var n)) return n;
                    if (worn != null && (n = worn(b)) != null) return n;
                }
                return null;
            };
        }

        static string GameName(Transform b)
        {
            for (; b != null; b = b.parent) if (b.name.StartsWith(E)) return b.name;
            return null;
        }

        void Conform(IReadOnlyList<SkinnedMeshRenderer> herSkins)
        {
            var anchor = _anchor();
            var frame = anchor.rotation;
            var inv = Quaternion.Inverse(frame);
            Vector3 Local(Vector3 w) => inv * (w - anchor.position);
            var herEft = HerEftNames();
            var bake = new Mesh();
            var items = new List<KeyValuePair<SkinnedMeshRenderer, Bound>>(_bound);
            List<Vector3> hAll = null, gAll = null;
            try
            {
                foreach (var kv in items)
                {
                  // one item failing leaves the others conformed, and says where it failed
                  string stage = "bake";
                  try
                  {
                    var s = kv.Key;
                    var b = kv.Value;
                    if (s == null || b.Own || !ConformSlots.Contains(b.Slot) || s.rootBone != b.ProxyRoot || !s.gameObject.activeInHierarchy || s.name.Contains("SHADOW")) continue;
                    var worn = s.sharedMesh;
                    if (worn == null) continue;
                    // a mesh with no CPU copy is read from its GPU copy (CCC 1.0.1); before, it was left unconformed with only a note
                    var mesh = MeshRead.Readable(worn, $"gear {_name}: conform {s.name}");
                    if (mesh == null) continue;
                    int n = mesh.vertexCount;
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    string pieceNote = "";

                    // the same vertices where they are drawn on her, and where the game puts them on its own bones
                    s.BakeMesh(bake, true);
                    var vh = bake.vertices;
                    var now = s.bones;
                    var game = ComplicatedCharactersCore.Il2CppCompat.Copy(now);
                    for (int i = 0; i < game.Length && i < b.Bones.Length; i++) if (game[i] != null && IsCopy(game[i])) game[i] = b.Bones[i];
                    Vector3[] vg;
                    s.bones = game;
                    s.rootBone = b.Root;
                    try { s.BakeMesh(bake, true); vg = bake.vertices; }
                    finally { s.bones = now; s.rootBone = b.ProxyRoot; }
                    if (vh.Length != n || vg.Length != n) { Note($"conform: {s.name} baked {vh.Length} and {vg.Length} of {n} vertices"); continue; }

                    var m = s.transform.localToWorldMatrix;
                    var ph = new Vector3[n];
                    var pg = new Vector3[n];
                    float hLo = float.MaxValue, hHi = float.MinValue, gLo = float.MaxValue, gHi = float.MinValue;
                    for (int i = 0; i < n; i++)
                    {
                        ph[i] = Local(m.MultiplyPoint3x4(vh[i]));
                        pg[i] = Local(m.MultiplyPoint3x4(vg[i]));
                        hLo = Mathf.Min(hLo, ph[i].y); hHi = Mathf.Max(hHi, ph[i].y);
                        gLo = Mathf.Min(gLo, pg[i].y); gHi = Mathf.Max(gHi, pg[i].y);
                    }
                    // read mid-way through another mod's rebind: 0.5.28's raid failed a bot's rig past an array's end at moves
                    int wild = 0;
                    for (int i = 0; i < n; i++) if (!Sane(ph[i]) || !Sane(pg[i])) wild++;
                    if (wild > 0) { Note($"conform: {s.name}: {wild} of {n} vertices read wild, tried again shortly"); _readUnready = true; continue; }
                    // heights: the same share of the way from hip joints to shoulder joints as on the game's body. Joints, not the bones a
                    // skin hangs on: a source rig's spine joints sit anywhere (0.4.0 bench: every vest ended under her bust, a hand below
                    // where it sits on the game's chest), while hip and shoulder balls are where they are on any body.
                    if (!Landmarks(Local, out float gHip, out float gSh, out float hHip, out float hSh)) { Note("conform: no hip or shoulder joints"); continue; }
                    float k = (hSh - hHip) / (gSh - gHip);
                    var py = new float[n];
                    float tLo = float.MaxValue, tHi = float.MinValue;
                    for (int i = 0; i < n; i++)
                    {
                        py[i] = hHip + (pg[i].y - gHip) * k;
                        tLo = Mathf.Min(tLo, py[i]); tHi = Mathf.Max(tHi, py[i]);
                    }
                    float yLo = Mathf.Min(hLo, tLo), yHi = Mathf.Max(hHi, tHi);
                    double msBake = clock.Elapsed.TotalMilliseconds; stage = "skin";
                    // both bodies read once for all items, each item taking its height band: 0.5.24's bench read them again per item, 9 ms each
                    var none = new List<Vector3>();
                    if (hAll == null)
                    {
                        hAll = new List<Vector3>();
                        gAll = new List<Vector3>();
                        ReadSkin(herSkins, herEft, false, false, Local, float.MinValue, float.MaxValue, hAll, none, true);
                        ReadSkin(GameSkins(), GameName, false, false, Local, float.MinValue, float.MaxValue, gAll, none);
                    }
                    var hBody = hAll.FindAll(p => p.y >= yLo && p.y <= yHi);
                    var gBody = gAll.FindAll(p => p.y >= gLo && p.y <= gHi);
                    double msSkin = clock.Elapsed.TotalMilliseconds; stage = "profiles";
                    if (hBody.Count < 50 || gBody.Count < 50) { Note($"conform: {s.name}: {hBody.Count} of her and {gBody.Count} of the game's skin points at its height"); continue; }
                    var her = new Profile(hBody, none, yLo, yHi);
                    var gp = new Profile(gBody, none, gLo, gHi);
                    var herSurf = Surface(her);
                    var gameSurf = Surface(gp);
                    double msProfile = clock.Elapsed.TotalMilliseconds; stage = "moves";

                    // per vertex near either body: up or down to its height, then out or in along her radius to rest as far off her as it
                    // rests off the game's body. A vertex further off (a pack's outside, a pouch) moves as the nearest near vertex does:
                    // pushed along her radius by itself, a pack's sides went out sideways and the pack came out wide and lumpy (0.4.0 bench).
                    var move = new Vector3[n];
                    var near = new bool[n];
                    int insideBefore = 0, measured = 0, nearCount = 0;
                    // for the one-piece fit: least squares of where the near vertices want to be across and deep, about her centre line
                    double sxN = 0, sxD = 0, szN = 0, szD = 0, riseAll = 0;
                    for (int i = 0; i < n; i++)
                    {
                        int cg = gp.Cell(pg[i], out float rg);
                        float sg = gameSurf[cg];
                        int c0 = her.Cell(ph[i], out float r0);
                        if (herSurf[c0] >= 0f) { measured++; if (r0 < herSurf[c0] - InsideDepth) insideBefore++; }
                        var q = new Vector3(ph[i].x, py[i], ph[i].z);
                        int ch = her.Cell(q, out float rh);
                        float sh = herSurf[ch];
                        if (sg < 0f || sh < 0f) continue;
                        float clear = rg - sg;
                        if (clear > ConformNear) continue;
                        var flat = new Vector3(q.x - her.Cx, 0f, q.z - her.Cz);
                        if (flat.sqrMagnitude < 1e-8f) continue;
                        float dr = Mathf.Clamp(sh + clear - rh, -ConformMax, ConformMax);
                        move[i] = new Vector3(0f, Mathf.Clamp(py[i] - ph[i].y, -ConformRise, ConformRise), 0f) + flat.normalized * dr;
                        near[i] = true;
                        nearCount++;
                        var to = flat + flat.normalized * dr;
                        sxN += to.x * flat.x; sxD += flat.x * flat.x; szN += to.z * flat.z; szD += flat.z * flat.z; riseAll += move[i].y;
                    }
                    if (nearCount < 20 || measured == 0) { Note($"conform: {s.name}: {nearCount} vertices near either body"); continue; }
                    double msMove = clock.Elapsed.TotalMilliseconds; stage = "follow";
                    var bind = mesh.vertices;
                    if (b.Slot == "Backpack")
                    {
                        // a pack moves as one piece by its near vertices' mean move: its outside following the nearest strap or back panel
                        // bent the 0.4.1 bench's day pack where neighbours took different ones
                        var mean = Vector3.zero;
                        for (int i = 0; i < n; i++) if (near[i]) mean += move[i];
                        mean /= nearCount;
                        for (int i = 0; i < n; i++) move[i] = mean;
                    }
                    else if (!RetargetPlugin.SharedConformBend.Value)
                    {
                        // placed and scaled as one piece: one rise and one scale across and one deep about her centre line, so the item keeps
                        // its own shape and Fem Reshape fits it to her body from there (the retarget places and scales, the
                        // reshape fits)
                        float sx = sxD > 0 ? Mathf.Clamp((float)(sxN / sxD), 0.7f, 1.3f) : 1f, sz = szD > 0 ? Mathf.Clamp((float)(szN / szD), 0.7f, 1.3f) : 1f;
                        float up = (float)(riseAll / nearCount);
                        // the mean scale shrank a vest round her waist and her chest came through it (0.6.0 raid: inside 13.9% -> 24.6%), so
                        // it grows back in steps until no more of it is inside her than was before it moved
                        int inside = 0; float sx0 = sx, sz0 = sz;
                        for (int step = 0; step <= 60; step++)
                        {
                            inside = 0;
                            for (int i = 0; i < n; i++)
                            {
                                var p = new Vector3(her.Cx + (ph[i].x - her.Cx) * sx, ph[i].y + up, her.Cz + (ph[i].z - her.Cz) * sz);
                                int ch = her.Cell(p, out float r2);
                                if (herSurf[ch] >= 0f && r2 < herSurf[ch] - InsideDepth) inside++;
                            }
                            if (inside <= insideBefore || (sx >= 1.3f && sz >= 1.3f)) break;
                            sx = Mathf.Min(sx + 0.01f, 1.3f); sz = Mathf.Min(sz + 0.01f, 1.3f);
                        }
                        for (int i = 0; i < n; i++) move[i] = new Vector3((ph[i].x - her.Cx) * (sx - 1f), up, (ph[i].z - her.Cz) * (sz - 1f));
                        pieceNote = $", one piece x{sx:0.00} across x{sz:0.00} deep (mean x{sx0:0.00} x{sz0:0.00})";
                    }
                    else
                    {
                        Follow(pg, move, near);
                        Smooth(bind, mesh.triangles, move);
                    }
                    double msFollow = clock.Elapsed.TotalMilliseconds; stage = "write";

                    // into bind space, through the blend of the bones it is drawn with now
                    var bones = s.bones;
                    var binds = mesh.bindposes;
                    var skin = new Matrix4x4[bones.Length];
                    for (int j = 0; j < bones.Length && j < binds.Length; j++) skin[j] = bones[j] != null ? bones[j].localToWorldMatrix * binds[j] : Matrix4x4.zero;
                    var weights = mesh.boneWeights;
                    int insideAfter = 0, outCount = 0, inCount = 0;
                    float outSum = 0f, inSum = 0f, most = 0f, rise = 0f;
                    int unskinnedFrom = Unskinned;
                    for (int i = 0; i < n && i < weights.Length; i++)
                    {
                        var d = move[i];
                        var p = ph[i] + d;
                        int ch = her.Cell(p, out float r2);
                        if (herSurf[ch] >= 0f && r2 < herSurf[ch] - InsideDepth) insideAfter++;
                        float flatGrow = r2 - new Vector2(ph[i].x - her.Cx, ph[i].z - her.Cz).magnitude;
                        if (flatGrow > 0f) { outCount++; outSum += flatGrow; } else { inCount++; inSum -= flatGrow; }
                        most = Mathf.Max(most, d.magnitude);
                        rise += d.y;
                        var sm = Blend(skin, weights[i]);
                        bind[i] += Unskin(sm, frame * d);
                    }
                    int unskinned = Unskinned - unskinnedFrom;
                    var copy = UnityEngine.Object.Instantiate(mesh);
                    copy.name = mesh.name + "_conformed";
                    copy.vertices = bind;
                    copy.RecalculateBounds();
                    _conformed[s] = new KeyValuePair<Mesh, Mesh>(FemMeshes.BaseOf(worn), copy);   // CCC 1.0.8: the item's own mesh, not Fem's copy of it
                    s.sharedMesh = copy;
                    RetargetPlugin.Log.LogInfo($"gear {_name}: conform {b.Slot} {s.name} ({b.Item}): inside her {100f * insideBefore / measured:0.0}% -> {100f * insideAfter / measured:0.0}%, " +
                        $"up {rise / n * 1000f:0} mm (hips to shoulders x{k:0.000}){pieceNote}, {outCount} out by {(outCount > 0 ? outSum / outCount * 1000f : 0f):0} mm, " +
                        $"{inCount} in by {(inCount > 0 ? inSum / inCount * 1000f : 0f):0} mm, most {most * 1000f:0} mm, {nearCount} of {n} near a body, " +
                        $"{hBody.Count} of her and {gBody.Count} of the game's skin points{(unskinned > 0 ? $", {unskinned} left where their bones can't be undone" : "")}; ms: bake {msBake:0}, skin {msSkin - msBake:0}, profiles {msProfile - msSkin:0}, " +
                        $"moves {msMove - msProfile:0}, follow {msFollow - msMove:0}, write {clock.Elapsed.TotalMilliseconds - msFollow:0}");
                  }
                  catch (Exception e)
                  {
                    if (kv.Key != null && _conformed.TryGetValue(kv.Key, out var had)) { FemMeshes.PutBack(kv.Key, had.Key, had.Value); _conformed.Remove(kv.Key); }
                    RetargetPlugin.Log.LogWarning($"gear {_name}: conform of {(kv.Key != null ? kv.Key.name : "a gone item")} failed at {stage}: {e}");
                  }
                }
            }
            finally { UnityEngine.Object.Destroy(bake); }
        }

        // a profile's skin reach with its empty cells filled from their neighbours, then eased once toward them; -1 where nothing is near
        static float[] Surface(Profile p)
        {
            int slices = p.Slices;
            var a = (float[])p.Reach.Clone();
            float At(float[] f, int s, int k) => s < 0 || s >= slices ? -1f : f[s * Sectors + ((k % Sectors) + Sectors) % Sectors];
            for (int pass = 0; pass < 6; pass++)
            {
                var b = (float[])a.Clone();
                bool any = false;
                for (int s = 0; s < slices; s++)
                    for (int k = 0; k < Sectors; k++)
                    {
                        if (a[s * Sectors + k] >= 0f) continue;
                        float sum = 0f;
                        int c = 0;
                        foreach (var v in new[] { At(a, s, k - 1), At(a, s, k + 1), At(a, s - 1, k), At(a, s + 1, k) }) if (v >= 0f) { sum += v; c++; }
                        if (c > 0) { b[s * Sectors + k] = sum / c; any = true; }
                    }
                a = b;
                if (!any) break;
            }
            var eased = (float[])a.Clone();
            for (int s = 0; s < slices; s++)
                for (int k = 0; k < Sectors; k++)
                {
                    float self = a[s * Sectors + k];
                    if (self < 0f) continue;
                    float sum = 0f;
                    int c = 0;
                    foreach (var v in new[] { At(a, s, k - 1), At(a, s, k + 1), At(a, s - 1, k), At(a, s + 1, k) }) if (v >= 0f) { sum += v; c++; }
                    if (c > 0) eased[s * Sectors + k] = 0.5f * self + 0.5f * sum / c;
                }
            return eased;
        }

        // the heights of the hip and shoulder joints, the mean of left and right, on the game's skeleton and on hers
        bool Landmarks(Func<Vector3, Vector3> local, out float gHip, out float gSh, out float hHip, out float hSh)
        {
            gHip = gSh = hHip = hSh = 0f;
            int hips = 0, shoulders = 0;
            foreach (var kv in _her)
            {
                if (kv.Key == null || kv.Value == null) continue;
                string n = kv.Key.name;
                if (n == E + "LThigh1" || n == E + "RThigh1") { gHip += local(kv.Key.position).y; hHip += local(kv.Value.position).y; hips++; }
                else if (n == E + "LUpperarm" || n == E + "RUpperarm") { gSh += local(kv.Key.position).y; hSh += local(kv.Value.position).y; shoulders++; }
            }
            if (hips == 0 || shoulders == 0) return false;
            gHip /= hips; hHip /= hips; gSh /= shoulders; hSh /= shoulders;
            return gSh - gHip > 0.1f && hSh - hHip > 0.1f;
        }

        // a vertex with no move of its own takes the move of the nearest vertex that has one, found where the game puts the item
        static void Follow(Vector3[] at, Vector3[] move, bool[] own)
        {
            var grid = new Dictionary<Vector3Int, List<int>>();
            Vector3Int Key(Vector3 p) => new Vector3Int(Mathf.FloorToInt(p.x / FollowCell), Mathf.FloorToInt(p.y / FollowCell), Mathf.FloorToInt(p.z / FollowCell));
            var mean = Vector3.zero;
            int count = 0;
            for (int i = 0; i < at.Length; i++)
            {
                if (!own[i]) continue;
                var key = Key(at[i]);
                if (!grid.TryGetValue(key, out var list)) grid[key] = list = new List<int>();
                list.Add(i);
                mean += move[i];
                count++;
            }
            if (count > 0) mean /= count;
            for (int i = 0; i < at.Length; i++)
            {
                if (own[i]) continue;
                var c = Key(at[i]);
                int best = -1;
                float bestD = float.MaxValue;
                for (int ring = 0; ring <= 6 && best < 0; ring++)
                    for (int x = -ring; x <= ring; x++)
                        for (int y = -ring; y <= ring; y++)
                            for (int z = -ring; z <= ring; z++)
                            {
                                if (Mathf.Max(Mathf.Abs(x), Mathf.Max(Mathf.Abs(y), Mathf.Abs(z))) != ring) continue;
                                if (!grid.TryGetValue(new Vector3Int(c.x + x, c.y + y, c.z + z), out var list)) continue;
                                foreach (int j in list)
                                {
                                    float d = (at[j] - at[i]).sqrMagnitude;
                                    if (d < bestD) { bestD = d; best = j; }
                                }
                            }
                move[i] = best >= 0 ? move[best] : mean;
            }
        }

        // the moves averaged over the item's surface: vertices at one place (seams) move as one, each step takes half its neighbours' mean
        static void Smooth(Vector3[] bind, int[] tris, Vector3[] move)
        {
            int n = bind.Length;
            var group = new int[n];
            var at = new Dictionary<Vector3Int, int>();
            for (int i = 0; i < n; i++)
            {
                var q = new Vector3Int(Mathf.RoundToInt(bind[i].x / ConformWeld), Mathf.RoundToInt(bind[i].y / ConformWeld), Mathf.RoundToInt(bind[i].z / ConformWeld));
                if (!at.TryGetValue(q, out group[i])) at[q] = group[i] = at.Count;
            }
            int g = at.Count;
            var val = new Vector3[g];
            var cnt = new int[g];
            for (int i = 0; i < n; i++) { val[group[i]] += move[i]; cnt[group[i]]++; }
            for (int k = 0; k < g; k++) if (cnt[k] > 0) val[k] /= cnt[k];
            var nbr = new List<int>[g];
            for (int k = 0; k < g; k++) nbr[k] = new List<int>(6);
            void Link(int x, int y) { if (x != y && !nbr[x].Contains(y)) { nbr[x].Add(y); nbr[y].Add(x); } }
            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                int a = group[tris[t]], b = group[tris[t + 1]], c = group[tris[t + 2]];
                Link(a, b); Link(b, c); Link(c, a);
            }
            for (int it = 0; it < ConformSmooth; it++)
            {
                var next = (Vector3[])val.Clone();
                for (int k = 0; k < g; k++)
                {
                    if (nbr[k].Count == 0) continue;
                    var sum = Vector3.zero;
                    foreach (int j in nbr[k]) sum += val[j];
                    next[k] = 0.5f * val[k] + 0.5f * sum / nbr[k].Count;
                }
                val = next;
            }
            for (int i = 0; i < n; i++) move[i] = val[group[i]];
        }
    }
}
