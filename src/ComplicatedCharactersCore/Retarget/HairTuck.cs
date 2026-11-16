// Her hair under a worn hat or helmet, or a face cover that reaches her crown. A source character's hair is made for a bare head and comes through any EFT headwear (the 0.3.x benches:
// through the crown, the back or the front, whatever the hat's size). While headwear is worn, each hair and lash card vertex that would show
// through it is pulled in toward the head, to just under the item's inner surface; under the item's rim the pull eases off with the drop, so the
// hair comes out from under the rim. The pull is written once into a copy of her mesh, in its own bind space, so it rides with her head and hair
// bones as before; it is worked out again when the headwear or its adjust changes, and the bundle's mesh is put back when it comes off.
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
        const int TuckAround = 36, TuckUp = 18;          // cells: 10 degrees around, 10 degrees up, about the item's centre
        const float TuckMargin = 0.004f, TuckEase = 0.8f, TuckDelay = 0.5f;
        const float HairFloor = 0.003f, HairFloorReach = 0.25f, HairUnder = 0.0015f;   // CCC 1.0.2: tucked hair stays this far over her scalp (see Floor in Tuck)
        const int TuckMinPoints = 2;
        const int RimBelow = 3;                          // CCC 1.0.3: cells under a rim checked for more of the item (a strap under an opening)
        const float TuckSample = 0.01f;
        // a face cover is a hood when part of it lies within HoodReach of her crown. Within FaceZone of her nose's bridge, a tucked point shows when its
        // way out (ShowLook long) passes through none of the items' triangles, kept by TriCell cells; a card wholly that near whose ShowShare shows
        // stays (lashes, brows), and hair that shows is lifted in LiftStep steps, up to LiftMost, until it doesn't
        const float HoodReach = 0.03f, FaceZone = 0.08f, ShowLook = 0.03f, TriCell = 0.01f, ShowShare = 0.8f, LiftStep = 0.005f, LiftMost = 0.08f;

        // her own head under the item ("Head under headwear"): a vertex on her head's bones that isn't hair, inside a covered cell over the rim and
        // further than FaceZone from her nose's bridge, is pulled in SkinMargin under the item's inner surface (pointed ears, a costume head piece
        // through a hood on the 0.5.12 bench). Covered cells only, not the gaps filled from below, so an eye hole leaves her face as it is.
        const float SkinMargin = 0.006f, SkinShowZone = FaceZone + LiftMost - ShowLook - TriCell;
        bool _skinTuck;
        static readonly HashSet<string> _tuckDumped = new HashSet<string>();

        readonly Dictionary<SkinnedMeshRenderer, Mesh> _tucked = new Dictionary<SkinnedMeshRenderer, Mesh>();   // her skin -> the bundle's mesh
        string _tuckKey = "", _tuckWant = "";
        float _tuckAt;

        // after Tick and ConformGear: the headwear and the pack have their places for this frame
        public void TuckHair(IReadOnlyList<SkinnedMeshRenderer> herSkins, bool on, bool packs, bool skin)
        {
            // an item counts only while it is drawn: Fem Reshape's page hides worn gear (its Hide slider, the bare view) and the hair
            // stayed pulled in under a helmet nobody saw, her parting and crown bare
            // CCC 0.4.10: an item built for her (her outfit's own mod, carried by her joints) was shaped around her hair already: it tucks
            // nothing. The Hourglass mask's cables took her bangs and side strands in under them, where the port shows them through
            string hat = on && _items.TryGetValue("Headwear", out var t) && SlotShown("Headwear") && !_ownSlots.Contains("Headwear") ? t : null;
            string cover = on && _items.TryGetValue("FaceCover", out var f) && SlotShown("FaceCover") && !_ownSlots.Contains("FaceCover") ? f : null;
            string pack = packs && _items.TryGetValue("Backpack", out var b) && SlotShown("Backpack") && !_ownSlots.Contains("Backpack") ? b : null;
            // CCC 1.0.1: a headset's cups. Fem Reshape leaves all head gear on a retargeted body to the retarget, and the tuck took only hats
            // and face covers: RE4 Ashley's hair hung over the lower half of the Comtac's cups, where with the retarget off Fem Reshape eases it in
            string ear = on && !EarTuckHeld && _items.TryGetValue("Earpiece", out var ep) && SlotShown("Earpiece") && !_ownSlots.Contains("Earpiece") ? ep : null;
            _skinTuck = skin;
            string tpl = Mode != 0 && (hat != null || cover != null || pack != null || ear != null) ? $"{hat}+{cover}+{pack}+{skin}+{ear}" : null;
            // the head fit's reshape of a balaclava lands after its own delay, and a pack's conform after its own: the tuck reads them again then
            string key = tpl == null ? "" : $"{tpl}|{GearAdjust.Version}|{_rigid.Count}|{_bound.Count}|{HeadFitVersion}|{_headSkinKey}|{(pack != null ? _conformKey : "")}";
            if (key != _tuckWant) { _tuckWant = key; _tuckAt = Time.realtimeSinceStartup + TuckDelay; _tuckTries = 0; }
            if (key == _tuckKey || Time.realtimeSinceStartup < _tuckAt) return;
            if (_tuckKey != "" && key != "" && !_tuckKey.StartsWith("~")) Note($"hair tuck again: {_tuckKey} -> {key}");
            _tuckKey = key;
            Untuck(true);
            if (tpl == null) return;
            _readUnready = false;
            try { Tuck(herSkins, hat != null || cover != null, pack != null, ear != null); }
            catch (Exception e) { Untuck(); RetargetPlugin.Log.LogWarning($"gear {_name}: hair tuck failed: {e}"); }
            if (_readUnready && _tuckTries < ReadTries) { _tuckKey = "~" + key; _tuckAt = Time.realtimeSinceStartup + ReadGap(_tuckTries++); }
            else if (_readUnready) Note($"hair tuck: still read wild after {ReadTries} tries, left until the gear changes");
        }
        int _tuckTries;

        // test only (CCC's test aid "eartuck"): the headset's cups left out of the tuck, for a picture of what they did without it
        internal static bool EarTuckHeld;

        // her own mesh back on each skin; with keep, the tucked copies are kept for the next tuck to write into instead of copying her mesh again.
        // Her mesh goes back over whatever the skin shows: another mod may have put its own copy of the tucked one on it since (Fem Reshape's
        // gear fit does, and frees its older copy). 0.7.2 took the mesh on the skin as hers and the skin as showing the tuck's copy: with Fem
        // Reshape's copy on her face before the first tuck, the next tuck put that copy back after it was freed, and her face had no mesh.
        public void Untuck(bool keep = false)
        {
            foreach (var kv in _tucked)
                if (kv.Key != null && kv.Value != null && kv.Key.sharedMesh != kv.Value) SetMesh(kv.Key, kv.Value);
            _tucked.Clear();
            if (keep) return;
            foreach (var copy in _tuckCopies.Values) if (copy != null) UnityEngine.Object.Destroy(copy);
            _tuckCopies.Clear();
            _tuckFrom.Clear();
        }
        readonly Dictionary<SkinnedMeshRenderer, Mesh> _tuckCopies = new Dictionary<SkinnedMeshRenderer, Mesh>();   // her skin -> the tuck's own copy
        readonly Dictionary<SkinnedMeshRenderer, Mesh> _tuckFrom = new Dictionary<SkinnedMeshRenderer, Mesh>();     // her skin -> the mesh that copy was made from

        // test only: how many tucked copies are on their skins now, and how many skins show another mesh since
        internal string TuckedNote()
        {
            int on = 0, lost = 0;
            foreach (var kv in _tuckCopies)
            {
                if (kv.Key == null || kv.Value == null || !_tucked.ContainsKey(kv.Key)) continue;
                if (kv.Key.sharedMesh == kv.Value) on++; else lost++;
            }
            return $"{on} shown, {lost} replaced";
        }

        // her skins' meshes as the bundle has them, taken when she is put on, before any mod copies them
        readonly Dictionary<SkinnedMeshRenderer, Mesh> _herMesh = new Dictionary<SkinnedMeshRenderer, Mesh>();
        public void KnowHerMeshes(IReadOnlyList<SkinnedMeshRenderer> skins)
        {
            foreach (var s in skins) if (s != null && s.sharedMesh != null) _herMesh[s] = s.sharedMesh;
        }
        // her skin now draws another mod's mesh in place of the bundle's (the worn head copy follows Fem Reshape's reshaped head): the tuck
        // starts from that one, and puts that one back when it lets go
        public void HerMeshIs(SkinnedMeshRenderer smr, Mesh mesh)
        {
            if (smr == null || mesh == null) return;
            _herMesh[smr] = mesh;
            if (_tucked.ContainsKey(smr)) _tucked[smr] = mesh;
            _tuckKey = "";
        }
        Mesh HerMesh(SkinnedMeshRenderer smr)
        {
            if (_herMesh.TryGetValue(smr, out var m) && m != null) return m;
            if (_tucked.TryGetValue(smr, out m) && m != null) return m;
            // CCC 1.0.8: never one of the tuck's own copies (her mesh entries gone while she was tucked): the tuck would read the copy it
            // then frees, and keep it as her mesh to put back
            var now = smr.sharedMesh;
            return now != null && _tuckCopies.TryGetValue(smr, out var mine) && mine == now ? null : now;
        }

        // a new mesh on a skin keeps the skin's blend shape weights
        static void SetMesh(SkinnedMeshRenderer smr, Mesh mesh)
        {
            int n = smr.sharedMesh != null ? Mathf.Min(mesh.blendShapeCount, smr.sharedMesh.blendShapeCount) : 0;
            var w = new float[n];
            for (int i = 0; i < n; i++) w[i] = smr.GetBlendShapeWeight(i);
            smr.sharedMesh = mesh;
            for (int i = 0; i < n; i++) smr.SetBlendShapeWeight(i, w[i]);
        }

        // what the tuck needs from her mesh that never changes: hair-card vertices, each card's island, weights, bind points
        class HairMesh { public bool Any; public bool[] Card; public int[] Island; public BoneWeight[] Weights; public Vector3[] Verts; }
        static readonly Dictionary<Mesh, HairMesh> _hairMeshes = new Dictionary<Mesh, HairMesh>();

        static HairMesh ReadHair(Mesh mesh, Material[] mats)
        {
            if (_hairMeshes.TryGetValue(mesh, out var h)) return h;
            h = new HairMesh { Card = new bool[mesh.vertexCount], Island = new int[mesh.vertexCount] };
            // each card is one island of triangles; a lash is judged by its whole card, so a fringe strand hanging past the brow is still hair
            var island = h.Island;
            for (int i = 0; i < island.Length; i++) island[i] = i;
            int Root(int i) { while (island[i] != i) i = island[i] = island[island[i]]; return i; }
            for (int s = 0; s < mesh.subMeshCount && s < mats.Length; s++)
            {
                if (!IsCard(mats[s])) continue;
                h.Any = true;
                var tris = mesh.GetTriangles(s);
                for (int t = 0; t < tris.Length; t++) h.Card[tris[t]] = true;
                for (int t = 0; t + 2 < tris.Length; t += 3) { island[Root(tris[t + 1])] = Root(tris[t]); island[Root(tris[t + 2])] = Root(tris[t]); }
            }
            for (int i = 0; i < island.Length; i++) island[i] = Root(i);
            if (mesh.isReadable) { h.Weights = mesh.boneWeights; h.Verts = mesh.vertices; }
            // meshes since freed are dropped, so copies made and let go over a raid do not pile up
            if (_hairMeshes.Count >= 16)
            {
                var gone = new List<Mesh>();
                foreach (var k in _hairMeshes.Keys) if (k == null) gone.Add(k);
                foreach (var k in gone) _hairMeshes.Remove(k);
            }
            _hairMeshes[mesh] = h;
            return h;
        }

        void Tuck(IReadOnlyList<SkinnedMeshRenderer> herSkins, bool heads, bool packs, bool ears)
        {
            Transform head = null;
            foreach (var kv in _her) if (kv.Key.name == E + "Head") head = kv.Value;
            if (head == null) return;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            double msCells = 0, msShows = 0;
            // up and ahead are her facing's: a source head bone's own axes are anything (Bip001-Head has x up), and 0.3.6 took its y for up
            var frame = _anchor().rotation;
            var toHead = Matrix4x4.TRS(head.position, frame, Vector3.one).inverse;

            // A face cover that reaches her crown (a balaclava, a hood) covers her hair as a hat does: on the 0.5.2 bench her hair hid the
            // whole closed balaclava from the sides and back, where on the game's head it covers the skull. One that stops lower (a half mask)
            // doesn't. Her crown and the bridge of her nose from the head landmarks, or 12 cm over her head joint without them.
            float crownY = 0.12f;
            Vector3? eyes = null, crown = null;
            if (_headOn && _herMarks != null && _headProxy?.Her != null)
            {
                var up = HeadUpright();
                crown = toHead.MultiplyPoint3x4(_headProxy.Her.position + up * _herMarks[Crown]);
                crownY = crown.Value.y - HoodReach;
                eyes = toHead.MultiplyPoint3x4(_headProxy.Her.position + up * _herMarks[Bridge]);
            }
            bool hood = false;

            // the headwear as drawn now, in her head's frame: every vertex, not a sample, so the crown's small cells are filled
            var item = new List<Vector3>();
            var names = new List<string>();
            // the items' triangles near her face, three corners each, for telling what shows through a hood's openings
            var faceTris = new List<Vector3>();
            // the headset's points apart: its cups sit at her sides, not over her crown (see EarCups)
            var ear = new List<Vector3>();
            var earNames = new List<string>();
            var bake = new Mesh();
            try {
            foreach (var kv in Worn())
            {
                bool isEar = ears && kv.Key == "Earpiece";
                if (!isEar && (!heads || (kv.Key != "Headwear" && kv.Key != "FaceCover"))) continue;
                if (kv.Value.name.Contains("SHADOW")) continue;
                var r = kv.Value;
                if (!Drawn(r)) continue;
                Mesh source = null;
                Matrix4x4 m = DrawnAt(r);
                if (r is SkinnedMeshRenderer s) { s.BakeMesh(bake, true); source = bake; m = s.transform.localToWorldMatrix; }
                else
                {
                    var f = r.GetComponent<MeshFilter>();
                    if (_rigid.TryGetValue(r.transform, out var rigid) && rigid.Copy != null) f = rigid.Copy.GetComponent<MeshFilter>();
                    if (f != null && f.sharedMesh != null) source = f.sharedMesh;
                }
                if (source == null) continue;
                // over its faces, a point every centimetre or so: a cap's 1,258 vertices left cells of its back empty (0.3.7 bench), and hair came through there
                var v = MeshRead.Positions(source);
                if (v == null) { Note($"hair tuck: {r.name}'s mesh not read"); continue; }
                var w = new Vector3[v.Length];
                float top = float.MinValue;
                for (int i = 0; i < v.Length; i++) { w[i] = toHead.MultiplyPoint3x4(m.MultiplyPoint3x4(v[i])); top = Mathf.Max(top, w[i].y); }
                if (isEar)
                {
                    if (!earNames.Contains(r.name)) earNames.Add(r.name);
                    ear.AddRange(w);
                    var et = MeshRead.Triangles(source) ?? new int[0];
                    for (int t = 0; t + 2 < et.Length; t += 3) Sample(ear, w[et[t]], w[et[t + 1]], w[et[t + 2]]);
                    continue;
                }
                if (kv.Key == "FaceCover")
                {
                    // a hood covers her crown: 0.5.3-0.5.12 took any cover whose top reached the crown's height, and the redflame mask, which
                    // wraps her face and neck and leaves the skull bare on the game's head, pulled her hair in with nothing over it
                    if (top < crownY) continue;
                    if (crown.HasValue)
                    {
                        float nearest = float.MaxValue;
                        foreach (var q in w) nearest = Mathf.Min(nearest, (q - crown.Value).sqrMagnitude);
                        if (nearest > HoodReach * HoodReach) continue;
                    }
                    hood = true;
                }
                else if (eyes.HasValue && !hood)
                {
                    // CCC 0.4.8: headwear that comes down beside her face (Minhee's Patience ghillie hood) frames the face as a hood does, so
                    // what shows in its opening is judged the same way: her lashes and brows stay, her fringe is lifted behind the fabric.
                    // Taken as a hat, the cells over her face were filled from the sides, and her lashes were pulled into shards over her eyes.
                    foreach (var q in w)
                        if (q.y < eyes.Value.y && (q - eyes.Value).sqrMagnitude < FaceZone * FaceZone) { hood = true; break; }
                }
                if (!names.Contains(r.name)) names.Add(r.name);
                item.AddRange(w);
                var tris = MeshRead.Triangles(source) ?? new int[0];
                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    Vector3 p0 = w[tris[t]], p1 = w[tris[t + 1]], p2 = w[tris[t + 2]];
                    if (eyes.HasValue && ((p0 + p1 + p2) / 3f - eyes.Value).sqrMagnitude < (FaceZone + LiftMost) * (FaceZone + LiftMost))
                    {
                        faceTris.Add(p0); faceTris.Add(p1); faceTris.Add(p2);
                    }
                    Sample(item, p0, p1, p2);
                }
            }
            } finally { UnityEngine.Object.Destroy(bake); }
            double msItem = clock.Elapsed.TotalMilliseconds;
            bool headOk = item.Count >= 20;
            if (!headOk && heads && _items.ContainsKey("Headwear")) Note("hair tuck: no readable headwear mesh");
            var cups = ears ? EarCups(ear) : null;
            bool earOk = cups != null;
            if (ears && !earOk) Note($"hair tuck: no headset cups found on {string.Join(", ", earNames)} ({ear.Count} points)");
            var packNames = new List<string>();
            var packTuck = packs ? PackTuck(herSkins, packNames) : null;
            double msPack = clock.Elapsed.TotalMilliseconds;
            if (!headOk && !earOk && packTuck == null) return;

            // its centre, and per cell the innermost radius of the item
            Vector3 lo = Vector3.positiveInfinity, hi = Vector3.negativeInfinity;
            foreach (var p in item) { lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
            var c = headOk ? new Vector3((lo.x + hi.x) * 0.5f, lo.y + (hi.y - lo.y) * 0.35f, (lo.z + hi.z) * 0.5f) : Vector3.zero;
            var inner = new float[TuckAround * TuckUp];
            var count = new int[inner.Length];
            for (int i = 0; i < inner.Length; i++) inner[i] = float.MaxValue;
            void Polar(Vector3 p, out int around, out int up, out float r)
            {
                var d = p - c;
                r = d.magnitude;
                around = (int)((Mathf.Atan2(d.z, d.x) + Mathf.PI) / (2f * Mathf.PI) * TuckAround) % TuckAround;
                up = Mathf.Clamp((int)((Mathf.Asin(Mathf.Clamp(d.y / Mathf.Max(r, 1e-5f), -1f, 1f)) + Mathf.PI * 0.5f) / Mathf.PI * TuckUp), 0, TuckUp - 1);
            }
            foreach (var p in item)
            {
                Polar(p, out int a, out int u, out float r);
                int i = u * TuckAround + a;
                count[i]++;
                if (r < inner[i]) inner[i] = r;
            }
            // per column around: from the item's top cell down, every cell covered until two empty ones in a row; the lowest is the rim.
            // A stray vertex low down (0.3.6: a column's rim at -80 degrees) no longer takes the column down and half her long hair with it.
            // Gaps and the crown take the nearest covered cell below.
            var rimUp = new int[TuckAround];
            for (int a = 0; a < TuckAround; a++)
            {
                rimUp[a] = -1;
                int top = -1;
                for (int u = TuckUp - 1; u >= 0; u--) if (count[u * TuckAround + a] >= TuckMinPoints) { top = u; break; }
                if (top < 0) continue;
                int empty = 0;
                for (int u = top; u >= 0; u--)
                {
                    if (count[u * TuckAround + a] >= TuckMinPoints) { rimUp[a] = u; empty = 0; }
                    else if (++empty >= 2) break;
                }
                float last = inner[rimUp[a] * TuckAround + a];
                for (int u = rimUp[a] + 1; u < TuckUp; u++)
                {
                    int i = u * TuckAround + a;
                    if (count[i] >= TuckMinPoints) last = inner[i]; else inner[i] = last;
                }
            }
            // CCC 1.0.3: per column the item's own lowest point in its rim cell (as an angle up from level), not the cell's foot 10 degrees
            // lower: hair in that strip under a cap's edge was pulled in as if covered and showed as a stepped dark band under the rim
            // Not where the item goes on below its rim cell after a gap (a cap's back strap under its opening): hair in the opening was then
            // under the rim, stood out past the strap and showed through the opening
            var rimLow = new float[TuckAround];
            var rimOwn = new bool[TuckAround];
            for (int a = 0; a < TuckAround; a++)
            {
                if (rimUp[a] < 0) continue;
                rimLow[a] = RimAngle(rimUp[a] + 1);
                rimOwn[a] = true;
                for (int u = Mathf.Max(0, rimUp[a] - RimBelow); u < rimUp[a]; u++) if (count[u * TuckAround + a] > 0) rimOwn[a] = false;
                if (!rimOwn[a]) rimLow[a] = RimAngle(rimUp[a]);
            }
            foreach (var p in item)
            {
                Polar(p, out int a, out int u, out float r);
                if (u != rimUp[a] || !rimOwn[a] || r < 1e-5f) continue;
                float up = Mathf.Asin(Mathf.Clamp((p.y - c.y) / r, -1f, 1f));
                if (up < rimLow[a]) rimLow[a] = up;
            }
            // a point is covered when it is in or over its column's rim cell and not under the item's lowest point there
            bool Covered(Vector3 p, int a, int u, float r) =>
                rimUp[a] >= 0 && (u > rimUp[a] || u == rimUp[a] && Mathf.Asin(Mathf.Clamp((p.y - c.y) / Mathf.Max(r, 1e-5f), -1f, 1f)) >= rimLow[a]);

            int moved = 0, cards = 0, lashes = 0, lifted = 0, underPack = 0;
            // a point pulled in under the item: inside its innermost radius over the rim, across only below it
            Vector3 Tuck(Vector3 p)
            {
                if (!headOk) return p;
                Polar(p, out int a, out int u, out float r);
                if (rimUp[a] < 0) return p;
                if (Covered(p, a, u, r))
                {
                    float limit = inner[u * TuckAround + a] - TuckMargin;
                    return r > limit ? c + (p - c) * (limit / r) : p;
                }
                // under the rim: across only, the limit growing with the drop below the rim's lowest point
                float rim = inner[rimUp[a] * TuckAround + a];
                float drop = Mathf.Max(0f, c.y + rim * Mathf.Sin(rimLow[a]) - p.y);
                float limit2 = rim * Mathf.Cos(rimLow[a]) - TuckMargin + drop * TuckEase;
                var flat = new Vector2(p.x - c.x, p.z - c.z);
                float across = flat.magnitude;
                if (across <= limit2 || across < 1e-5f) return p;
                flat *= limit2 / across;
                return new Vector3(c.x + flat.x, p.y, c.z + flat.y);
            }
            bool skinOn = _skinTuck && (headOk || earOk) && eyes.HasValue;
            // CCC 1.0.2: her scalp, per cell the outermost point of her head's own skin (not cards), as it stands now. A tucked hair point
            // stays HairFloor over it, never further out than it was: the pull went to the item's inner surface whatever lay under it, and
            // under most helmets RE4 Ada's hair went into her skull, so her bald scalp showed more than her hair
            var floor = new float[TuckAround * TuckUp];
            int floorPoints = 0, floored = 0;
            double floorFrom = clock.Elapsed.TotalMilliseconds;
            if (headOk || earOk)
                foreach (var smr in herSkins)
                {
                    if (smr == null || smr.sharedMesh == null || !smr.gameObject.activeInHierarchy) continue;
                    var own = HerMesh(smr);
                    var mesh = own != null ? MeshRead.Readable(own, $"gear {_name}: hair tuck") : null;
                    if (mesh == null) continue;
                    var hair = ReadHair(mesh, smr.sharedMaterials);
                    if (hair.Verts == null || hair.Weights == null) continue;
                    var bones = smr.bones;
                    var binds = mesh.bindposes;
                    var skin = new Matrix4x4[bones.Length];
                    var onHead = new bool[bones.Length];
                    for (int b = 0; b < bones.Length && b < binds.Length; b++)
                    {
                        skin[b] = bones[b] != null ? bones[b].localToWorldMatrix * binds[b] : Matrix4x4.zero;
                        onHead[b] = bones[b] != null && bones[b].IsChildOf(head);
                    }
                    // a mesh that carries hair cards is a head (a worn head's bones are stand-ins, not under her head joint); on any other
                    // skin only what hangs on her head's bones
                    int n = Mathf.Min(hair.Verts.Length, hair.Weights.Length);
                    for (int i = 0; i < n; i++)
                    {
                        if (hair.Card[i]) continue;
                        var w = hair.Weights[i];
                        if (!hair.Any && (w.boneIndex0 < 0 || w.boneIndex0 >= onHead.Length || !onHead[w.boneIndex0])) continue;
                        var p = toHead.MultiplyPoint3x4(Blend(skin, w).MultiplyPoint3x4(hair.Verts[i]));
                        if ((p - c).sqrMagnitude > HairFloorReach * HairFloorReach) continue;
                        Polar(p, out int a, out int u, out float r);
                        int k = u * TuckAround + a;
                        if (r > floor[k]) floor[k] = r;
                        floorPoints++;
                    }
                }
            double msFloor = clock.Elapsed.TotalMilliseconds - floorFrom;
            // a point moved in by the tuck stays over her scalp: out along its way from the centre to HairFloor over it, not past where it was.
            // Where the item covers her, never out past its inner surface: a cap sits tighter than her scalp in places, and hair held over her
            // scalp there came through the cap
            Vector3 Floor(Vector3 was, Vector3 q)
            {
                if ((q - was).sqrMagnitude < 1e-10f) return q;
                Polar(q, out int a, out int u, out float r);
                int k = u * TuckAround + a;
                float f = floor[k];
                if (f <= 0f || r >= f + HairFloor || r < 1e-5f) return q;
                float to = Mathf.Min(f + HairFloor, (was - c).magnitude);
                bool over = headOk && Covered(q, a, u, r);
                if (over)
                {
                    // CCC 1.0.3: a gap in the item over the rim (a cap's back strap opening, filled from the cell below) keeps the plain tuck:
                    // held over her scalp there, the hair showed through the opening in shards
                    if (count[k] < TuckMinPoints) return q;
                    to = Mathf.Min(to, inner[k] - HairUnder);
                }
                if (to <= r) return q;
                floored++;
                if (over) return c + (q - c) * (to / r);
                // CCC 1.0.3: under the rim out across only, as the tuck moves it there: out along the way from the centre the strands just
                // under a cap's rim were drawn up or down against their roots and showed as dark shards
                var d = q - c;
                float across = Mathf.Sqrt(d.x * d.x + d.z * d.z);
                if (across < 1e-5f || to <= Mathf.Abs(d.y)) return q;
                float s = Mathf.Sqrt(to * to - d.y * d.y) / across;
                return new Vector3(c.x + d.x * s, q.y, c.z + d.z * s);
            }
            // under the hat (held over her scalp), then in under the headset's cups
            int earMoved = 0;
            float earMost = 0f;
            Vector3 Pull(Vector3 p) { var q = Floor(p, Tuck(p)); return earOk ? cups.Pull(q, TuckMargin) : q; }
            int skinMoved = 0;
            Vector3 SkinTuck(Vector3 p)
            {
                if ((p - eyes.Value).sqrMagnitude < FaceZone * FaceZone) return p;
                Polar(p, out int a, out int u, out float r);
                if (!Covered(p, a, u, r) || count[u * TuckAround + a] < TuckMinPoints) return p;
                float limit = inner[u * TuckAround + a] - SkinMargin;
                return r > limit ? c + (p - c) * (limit / r) : p;
            }
            // the items' triangles near her face, by TriCell cells (each in every cell its box touches); a point shows when its way out meets
            // none of them. 0.5.9-0.5.10 counted any item point within 7 mm of the way as cover, and hair just under an opening's edge passed
            bool face = hood && eyes.HasValue;
            // written once per hood in the game
            var dump = face && _tuckDumped.Add(names.Count > 0 ? names[0] : "") ? new StringBuilder() : null;
            int dumpN = 0;
            string D(float f) => f.ToString("0.#####", CultureInfo.InvariantCulture);
            var grid = new Dictionary<long, List<int>>();
            long Key(int x, int y, int z) => ((long)(x + 100000) << 40) | ((long)(y + 100000) << 20) | (long)(z + 100000);
            int Cell(float f) => Mathf.FloorToInt(f / TriCell);
            if (face)
                for (int t = 0; t + 2 < faceTris.Count; t += 3)
                {
                    var lo3 = Vector3.Min(faceTris[t], Vector3.Min(faceTris[t + 1], faceTris[t + 2]));
                    var hi3 = Vector3.Max(faceTris[t], Vector3.Max(faceTris[t + 1], faceTris[t + 2]));
                    for (int x = Cell(lo3.x); x <= Cell(hi3.x); x++)
                        for (int y = Cell(lo3.y); y <= Cell(hi3.y); y++)
                            for (int z = Cell(lo3.z); z <= Cell(hi3.z); z++)
                            {
                                long key = Key(x, y, z);
                                if (!grid.TryGetValue(key, out var l)) grid[key] = l = new List<int>();
                                l.Add(t);
                            }
                }
            var tried = new int[faceTris.Count / 3 + 1];
            int stamp = 0;
            msCells = clock.Elapsed.TotalMilliseconds;
            // seen level from outside or from straight ahead: 0.5.9 looked out from the item's centre, which sits low in a hood, and from hair
            // over her brows that way ran up into the fabric over the opening
            bool Shows(Vector3 p)
            {
                var level = new Vector3(p.x - c.x, 0f, p.z - c.z);
                return Clear(p, level.sqrMagnitude > 1e-8f ? level.normalized : Vector3.forward) || Clear(p, Vector3.forward);
            }
            bool Clear(Vector3 p, Vector3 dir)
            {
                stamp++;
                for (float s = 0f; s <= ShowLook + TriCell; s += TriCell * 0.25f)
                {
                    var q = p + dir * s;
                    if (!grid.TryGetValue(Key(Cell(q.x), Cell(q.y), Cell(q.z)), out var l)) continue;
                    foreach (int t in l)
                    {
                        if (tried[t / 3] == stamp) continue;
                        tried[t / 3] = stamp;
                        if (Hits(p, dir, faceTris[t], faceTris[t + 1], faceTris[t + 2])) return false;
                    }
                }
                return true;
            }
            // CCC 0.4.8: under a hood, her own skin near her face that shows (no fabric in front of it) is her face in the opening and stays.
            // The covered cells are the item's points wherever they are, and a ghillie hood's strands hanging in front of her chin covered the
            // cells over her mouth: her lips were pulled into a shard. Only near her face, where the hood's triangles are kept for the look out.
            bool FaceShows(Vector3 p) => face && (p - eyes.Value).sqrMagnitude < SkinShowZone * SkinShowZone && Shows(p);
            foreach (var smr in herSkins)
            {
                if (smr == null || smr.sharedMesh == null) continue;
                // always from her own mesh: the one on the skin may be another mod's copy, which that mod can free at any time
                var own = HerMesh(smr);
                if (own == null) continue;
                // CCC 1.0.1: a mesh with no CPU copy (RE4 Ada's and Ashley's heads) is read from its GPU copy; 1.0.0 and before skipped
                // it without a word, and her hair came through the bandana and headset under retarget
                var mesh = MeshRead.Readable(own, $"gear {_name}: hair tuck");
                if (mesh == null) continue;
                var hair = ReadHair(mesh, smr.sharedMaterials);
                var card = hair.Card;
                int Root(int i) => hair.Island[i];
                if (!hair.Any && !skinOn) continue;
                if (hair.Verts == null || hair.Weights == null) { MeshRead.Unread(own, $"gear {_name}: hair tuck", "her hair stays where it is"); continue; }

                var bones = smr.bones;
                var binds = mesh.bindposes;
                var skin = new Matrix4x4[bones.Length];
                for (int b = 0; b < bones.Length && b < binds.Length; b++) skin[b] = bones[b] != null ? bones[b].localToWorldMatrix * binds[b] : Matrix4x4.zero;
                // her head's bones, for the skin: the head joint and everything under it (ears, a head piece's own bones)
                var onHead = new bool[bones.Length];
                for (int b = 0; b < bones.Length; b++) onHead[b] = bones[b] != null && bones[b].IsChildOf(head);
                var weights = hair.Weights;
                var verts = (Vector3[])hair.Verts.Clone();
                int n = Mathf.Min(verts.Length, weights.Length);
                var mats4 = new Matrix4x4[n];
                var at = new Vector3[n];
                var tucked = new Vector3[n];
                var headSkin = new bool[n];
                for (int i = 0; i < n; i++)
                {
                    if (!card[i])
                    {
                        if (!skinOn) continue;
                        var w = weights[i];
                        if (w.boneIndex0 < 0 || w.boneIndex0 >= onHead.Length || !onHead[w.boneIndex0]) continue;
                        headSkin[i] = true;
                    }
                    mats4[i] = Blend(skin, weights[i]);
                    at[i] = toHead.MultiplyPoint3x4(mats4[i].MultiplyPoint3x4(verts[i]));
                    if (card[i])
                    {
                        var hat = Floor(at[i], Tuck(at[i]));
                        tucked[i] = earOk ? cups.Pull(hat, TuckMargin) : hat;
                        float d = (tucked[i] - hat).magnitude;
                        if (d > 1e-5f) { earMoved++; earMost = Mathf.Max(earMost, d); }
                    }
                    else
                    {
                        tucked[i] = FaceShows(at[i]) ? at[i] : SkinTuck(at[i]);
                        // her ear under a cup's pad, never her face
                        if (earOk && (at[i] - eyes.Value).sqrMagnitude >= FaceZone * FaceZone) tucked[i] = cups.Pull(tucked[i], SkinMargin, false);
                    }
                }
                // Under a hood, near her face: a tucked point that still shows is in an eye hole or the face opening. A card wholly near her
                // face that mostly shows is her face's (lashes, brows) and stays as it was; hair that shows is lifted until it is behind the
                // fabric. 0.5.3-0.5.6 went by distance and her brow landmark, and her fringe showed in the openings (tucked to the hood's
                // radius, which in an opening is still in front of her face; the Nomex's opening reaches above her brows). 0.5.7-0.5.8 looked
                // for the openings in the 10-degree cells, which the holes' edges fill.
                var all = new Dictionary<int, int>();
                var near = new Dictionary<int, int>();
                var seen = new Dictionary<int, int>();
                var shows = new bool[n];
                double showsFrom = clock.Elapsed.TotalMilliseconds;
                if (face)
                    for (int i = 0; i < n; i++)
                    {
                        if (!card[i]) continue;
                        int root = Root(i);
                        all[root] = all.TryGetValue(root, out int k) ? k + 1 : 1;
                        if ((at[i] - eyes.Value).sqrMagnitude >= FaceZone * FaceZone) continue;
                        near[root] = near.TryGetValue(root, out k) ? k + 1 : 1;
                        if (!Shows(tucked[i])) continue;
                        shows[i] = true;
                        seen[root] = seen.TryGetValue(root, out k) ? k + 1 : 1;
                    }
                msShows += clock.Elapsed.TotalMilliseconds - showsFrom;
                bool changed = false;
                for (int i = 0; i < n; i++)
                {
                    if (headSkin[i])
                    {
                        var dw = frame * (tucked[i] - at[i]);
                        if (dw.sqrMagnitude < 1e-10f) continue;
                        verts[i] += Unskin(mats4[i], dw);
                        skinMoved++;
                        changed = true;
                        continue;
                    }
                    if (!card[i]) continue;
                    cards++;
                    var sm = mats4[i];
                    var p0 = at[i];
                    var to = tucked[i];
                    int flag = shows[i] ? 1 : 0;
                    if (shows[i])
                    {
                        int root = Root(i);
                        if (near[root] == all[root] && seen[root] >= ShowShare * all[root]) { lashes++; flag |= 2; to = p0; }
                        else
                        {
                            for (float lift = LiftStep; lift <= LiftMost && Shows(to); lift += LiftStep) to = Pull(p0 + Vector3.up * lift);
                            lifted++;
                            flag |= 4;
                        }
                    }
                    if (dump != null && (p0 - eyes.Value).sqrMagnitude < FaceZone * FaceZone)
                        dump.Append(dumpN++ > 0 ? "," : "").Append($"[{D(p0.x)},{D(p0.y)},{D(p0.z)},{D(to.x)},{D(to.y)},{D(to.z)},{Root(i)},{flag},{(Shows(to) ? 1 : 0)}]");
                    var deltaWorld = frame * (to - p0);
                    if (packTuck != null)
                    {
                        // then under the pack, from where the hat left it
                        var w1 = sm.MultiplyPoint3x4(verts[i]) + deltaWorld;
                        var w2 = packTuck(w1);
                        if ((w2 - w1).sqrMagnitude > 1e-10f) { deltaWorld += w2 - w1; underPack++; }
                    }
                    if (deltaWorld.sqrMagnitude < 1e-10f) continue;
                    verts[i] += Unskin(sm, deltaWorld);
                    moved++;
                    changed = true;
                }
                if (!changed) continue;
                // CCC 1.0.8: a kept copy is written into again only when it was made from this same mesh of hers. Before, a copy of an
                // earlier mesh with the same name and vertex count (Fem Reshape's rebuilt head) was reused, its normals and shapes old
                if (!_tuckCopies.TryGetValue(smr, out var copy) || copy == null || copy.vertexCount != mesh.vertexCount || !_tuckFrom.TryGetValue(smr, out var from) || from != own)
                {
                    if (copy != null) UnityEngine.Object.Destroy(copy);
                    copy = UnityEngine.Object.Instantiate(mesh);
                    copy.name = mesh.name + "_tucked";
                    _tuckCopies[smr] = copy;
                    _tuckFrom[smr] = own;
                }
                copy.vertices = verts;
                copy.RecalculateBounds();
                _tucked[smr] = own;
                SetMesh(smr, copy);
            }
            if (dump != null)
            {
                // for looking at offline: the hood's points and her card points near her face, before and after, with their flags
                var sb = new StringBuilder("{\"frame\":\"her head, x across, y up, z ahead\",");
                sb.Append($"\"items\":\"{string.Join(", ", names)}\",\"c\":[{D(c.x)},{D(c.y)},{D(c.z)}],\"eyes\":[{D(eyes.Value.x)},{D(eyes.Value.y)},{D(eyes.Value.z)}],\"item\":[");
                int k = 0;
                foreach (var o in faceTris) sb.Append(k++ > 0 ? "," : "").Append($"[{D(o.x)},{D(o.y)},{D(o.z)}]");
                sb.Append("],\"cards\":\"x y z of each point, x y z where it went, card, 1 showed after the tuck + 2 kept as her face's + 4 lifted, shows at the end\",\"points\":[");
                sb.Append(dump).Append("]}");
                File.WriteAllText(Path.Combine(RetargetPlugin.Dir, $"hair_tuck_dump_{_name}_{names[0]}.json"), sb.ToString());
            }
            string under = headOk ? $"{string.Join(", ", names)}{(hood ? " (a hood)" : "")}" : "";
            if (packTuck != null) under += (under.Length > 0 ? " and " : "") + string.Join(", ", packNames);
            if (earOk) under += (under.Length > 0 ? " and " : "") + string.Join(", ", earNames) + $" ({earMoved} card vertices in under its cups, by up to {earMost * 1000f:0} mm; {cups})";
            RetargetPlugin.Log.LogInfo($"gear {_name}: hair tuck under {under}: {moved} of {cards} card vertices pulled in{(hood ? $", {lashes} kept as her face's, {lifted} lifted out of its openings" : "")}" +
                (packTuck != null ? $", {underPack} under the pack" : "") + (skinOn ? $", {skinMoved} of her head's own vertices pulled in" : "") +
                $", {floored} held over her scalp ({floorPoints} scalp points, {msFloor:0} ms)" +
                $"; ms: item {msItem:0}, pack {msPack - msItem:0}{(packTuck != null ? $" ({PackMs})" : "")}, cells {msCells - msPack:0}, openings {msShows:0}, the rest {clock.Elapsed.TotalMilliseconds - msCells - msShows:0}" + (headOk ? $", {item.Count} item points, rim from {Rims(rimUp)}" : ""));
        }

        // whether the way from p along dir, up to ShowLook, passes through the triangle (Moller-Trumbore, either side)
        static bool Hits(Vector3 p, Vector3 dir, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 e1 = b - a, e2 = c - a, h = Vector3.Cross(dir, e2);
            float det = Vector3.Dot(e1, h);
            if (Mathf.Abs(det) < 1e-12f) return false;
            float f = 1f / det;
            var s = p - a;
            float u = f * Vector3.Dot(s, h);
            if (u < 0f || u > 1f) return false;
            var q = Vector3.Cross(s, e1);
            float v = f * Vector3.Dot(dir, q);
            if (v < 0f || u + v > 1f) return false;
            float t = f * Vector3.Dot(e2, q);
            return t > 0f && t <= ShowLook;
        }

        // a rim row's lower edge, as an angle up from level about the item's centre, and as a height
        static float RimAngle(int row) => row / (float)TuckUp * Mathf.PI - Mathf.PI * 0.5f;

        // each column's rim in degrees, from straight ahead round to her left, back and right ("-" uncovered)
        static string Rims(int[] rimUp)
        {
            var parts = new List<string>();
            // the column at 90 degrees (Atan2 of z over x, plus 180) is straight ahead (+z); start there
            for (int k = 0; k < TuckAround; k++)
            {
                int a = (TuckAround * 3 / 4 + k) % TuckAround;
                parts.Add(rimUp[a] < 0 ? "-" : (rimUp[a] * 180 / TuckUp - 90).ToString());
            }
            return string.Join(" ", parts);
        }

        static Matrix4x4 Blend(Matrix4x4[] skin, BoneWeight w)
        {
            var m = new Matrix4x4();
            void Add(int b, float k)
            {
                if (k <= 0f || b < 0 || b >= skin.Length) return;
                for (int i = 0; i < 16; i++) m[i] += skin[b][i] * k;
            }
            Add(w.boneIndex0, w.weight0); Add(w.boneIndex1, w.weight1); Add(w.boneIndex2, w.weight2); Add(w.boneIndex3, w.weight3);
            return m;
        }

        // a world move into bind space through a vertex's bone blend. One that can't be undone (no weight left, a bone at zero scale)
        // gives no move and is counted: 0.5.27's raid had a pack vertex come out NaN, which broke the hair tuck's grid that frame
        public static int Unskinned;
        static Vector3 Unskin(Matrix4x4 blend, Vector3 world)
        {
            var v = blend.inverse.MultiplyVector(world);
            if (Finite(v) && v.sqrMagnitude < 1e4f) return v;
            Unskinned++;
            return Vector3.zero;
        }

        // a point off her anchor that a body or its gear can have: finite and within 3 m
        static bool Sane(Vector3 local) => Finite(local) && local.sqrMagnitude < 9f;

        // a read that came out wild (another mod mid-way through a mesh) asks for the step again, up to ReadTries times 1, 2, 4 ... s apart:
        // in the 0.5.30 raid an older Fem Reshape kept the pack wild past three tries a second apart
        const int ReadTries = 6;
        static float ReadGap(int tries) => 1 << tries;
        bool _readUnready;

        static bool Finite(Vector3 v) => !float.IsNaN(v.x) && !float.IsNaN(v.y) && !float.IsNaN(v.z) &&
                                          !float.IsInfinity(v.x) && !float.IsInfinity(v.y) && !float.IsInfinity(v.z);
    }
}
