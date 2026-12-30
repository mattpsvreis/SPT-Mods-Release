// Works out a push and scale for one worn item on her and saves it as that item's adjust, on top of what it has now, so a second call refines.
// A body's surface is a profile around its centre line: per 2 cm of height and per sector, how far out its skin reaches. Arms are left out, and so is
// everything under the head unless the item is worn on the head; hair and lash cards are never skin, but a head item rests on them.
// The same item on the game's own body, as the game places it, is the baseline: how much of it sits inside that body and how far off it rests.
// Her fit aims for that: an item that goes round her (a vest, a helmet) is centred across and gets the across and deep scale, with a push deep,
// that best weighs keeping no more of it inside her than the game's body has, resting as far off her as it does there, and changing it least; one that hangs on one side (a backpack)
// is only pushed toward or away from her. Height is never changed.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace RetargetProto
{
    public partial class GearFit
    {
        // InsideDepth: how far under the outermost skin in a cell a vertex must sit to count as inside (the profile takes the furthest skin of a
        // 2 cm slice, so a vertex just under it often isn't in the body). ChangeCost: when no placement gets under the inside limit, how much inside
        // share one unit of scale change, or of deep push in metres, must buy (0.3 = 3 % per 10 % of scale): the 0.3.0 search took the lowest share at
        // any size, and a PACA under a rig went to 130 %, then 166 % on a second call. RestWeight: cost per metre the rest gap is off
        // the game body's (1 cm is worth 5 % inside). InsideLimit: the least inside share that counts as outside, whatever the game's body has.
        const float Slice = 0.02f, InsideLimit = 0.02f, InsideDepth = 0.008f, ChangeCost = 0.3f, RestWeight = 5f, OverVanilla = 0.01f;
        const int Sectors = 48, MaxItemVerts = 1500;

        // A hair, lash or brow card: alpha-tested (Cutout Specular, MW Hair, MW Hair Cards, the game's cut-out shaders) or named as hair
        static bool IsCard(Material m)
        {
            if (m == null || m.shader == null) return false;
            string s = m.shader.name;
            // the skin's lamp layer is her skin's own triangles drawn again (LookMatch); 0.9.0-0.9.8 took it for cards, her face dropped
            // out of the head marks (no brow found, head gear unfitted) and her skin was pulled in with the hair
            if (s == "SPT Character/Skin Light") return false;
            return m.renderQueue >= 2450 && m.renderQueue < 3000 || s.Contains("Cutout") || s.Contains("Hair") || m.IsKeywordEnabled("_ALPHATEST_ON");
        }

        static bool OnHead(string slot) => slot == "Headwear" || slot == "FaceCover" || slot == "Earpiece" || slot == "Eyewear";

        // a body's skin round its centre line, in one height band
        class Profile
        {
            public float Cx, Cz, YLow;
            public int Slices, SkinPoints, CoverPoints;
            public float[] Reach, Outer, Nearest;
            public readonly int[] Sides = new int[4];   // front, back, left, right of the centre: where the inside vertices are, how high (0 the band's bottom, 1 its top) and how deep
            public readonly float[] SideHeight = new float[4], SideDepth = new float[4];
            float _yHigh;

            public Profile(List<Vector3> skin, List<Vector3> cover, float yLow, float yHigh)
            {
                YLow = yLow; _yHigh = yHigh;
                Slices = Mathf.Clamp(Mathf.CeilToInt((yHigh - yLow) / Slice) + 1, 1, 200);
                SkinPoints = skin.Count; CoverPoints = cover.Count;
                foreach (var p in skin) { Cx += p.x; Cz += p.z; }
                if (skin.Count > 0) { Cx /= skin.Count; Cz /= skin.Count; }
                Reach = new float[Slices * Sectors];
                for (int i = 0; i < Reach.Length; i++) Reach[i] = -1f;
                foreach (var p in skin) { int c = Cell(p, out float r); if (r > Reach[c]) Reach[c] = r; }
                // the surface an item rests on: the skin, and for a head item the hair over it. 0.3.4 fitted a cap to her scalp alone and took
                // it to 88 % across and 73 % deep, sunk in her hair; 0.3.3 counted the hair as skin and took it to 130 % to get every strand inside.
                Outer = (float[])Reach.Clone();
                foreach (var p in cover) { int c = Cell(p, out float r); if (r > Outer[c]) Outer[c] = r; }
                Nearest = new float[Reach.Length];
            }

            public int Cell(Vector3 p, out float radius)
            {
                float dx = p.x - Cx, dz = p.z - Cz;
                radius = Mathf.Sqrt(dx * dx + dz * dz);
                int s = Mathf.Clamp((int)((p.y - YLow) / Slice), 0, Slices - 1);
                int a = (int)((Mathf.Atan2(dz, dx) + Mathf.PI) / (2f * Mathf.PI) * Sectors) % Sectors;
                return s * Sectors + a;
            }

            // how a placement sits: share of its vertices inside the skin, and the mean gap of its innermost vertex per cell to the surface it rests on
            public float Score(List<Vector3> item, Vector3 scale, Vector3 centre, Vector3 move, out float inside, bool where = false)
            {
                for (int i = 0; i < Nearest.Length; i++) Nearest[i] = float.MaxValue;
                if (where) for (int i = 0; i < 4; i++) { Sides[i] = 0; SideHeight[i] = 0f; SideDepth[i] = 0f; }
                int counted = 0, under = 0;
                foreach (var v in item)
                {
                    var p = centre + Vector3.Scale(scale, v - centre) + move;
                    int c = Cell(p, out float r);
                    if (Outer[c] < 0f) continue;
                    float rest = r - Outer[c];
                    if (rest < Nearest[c]) Nearest[c] = rest;
                    if (Reach[c] < 0f) continue;
                    counted++;
                    float gap = r - Reach[c];
                    if (gap >= -InsideDepth) continue;
                    under++;
                    if (!where) continue;
                    float ox = p.x - Cx, oz = p.z - Cz;
                    int side = Mathf.Abs(oz) >= Mathf.Abs(ox) ? (oz > 0f ? 0 : 1) : (ox < 0f ? 2 : 3);
                    Sides[side]++;
                    SideHeight[side] += (p.y - YLow) / Mathf.Max(0.01f, _yHigh - YLow);
                    SideDepth[side] += -gap;
                }
                inside = counted > 0 ? (float)under / counted : 1f;
                float sum = 0f;
                int cells = 0;
                for (int i = 0; i < Nearest.Length; i++) if (Nearest[i] < float.MaxValue) { sum += Mathf.Abs(Nearest[i]); cells++; }
                return cells > 0 ? sum / cells : float.MaxValue;
            }

            public string Where()
            {
                string Side(string n, int i) => Sides[i] == 0 ? $"{n} 0" : $"{n} {Sides[i]} at {SideHeight[i] / Sides[i]:0.00} up, {SideDepth[i] / Sides[i] * 1000f:0} mm in";
                return $"{Side("front", 0)}; {Side("back", 1)}; {Side("left", 2)}; {Side("right", 3)}";
            }
        }

        // the item's vertices in the anchor's frame: as drawn on her now, or (asGame) where the game puts it on its own bones
        List<Vector3> ReadItem(string slot, bool asGame, Func<Vector3, Vector3> local, out Vector3 pivot, out bool havePivot)
        {
            var item = new List<Vector3>();
            pivot = Vector3.zero;
            havePivot = false;
            var bake = new Mesh();
            try
            {
                foreach (var kv in Worn())
                {
                    if (kv.Key != slot || kv.Value.name.Contains("SHADOW") || !Drawn(kv.Value)) continue;
                    var r = kv.Value;
                    Vector3[] v = null;
                    Matrix4x4 m = DrawnAt(r);
                    if (r is SkinnedMeshRenderer s)
                    {
                        if (asGame && _bound.TryGetValue(s, out var b) && s.rootBone == b.ProxyRoot)
                        {
                            // its own bones back for one bake, within this frame; bones another mod appended stay
                            var now = s.bones;
                            var game = ComplicatedCharactersCore.Il2CppCompat.Copy(now);
                            for (int i = 0; i < game.Length && i < b.Bones.Length; i++) if (game[i] != null && IsCopy(game[i])) game[i] = b.Bones[i];
                            s.bones = game;
                            s.rootBone = b.Root;
                            try { s.BakeMesh(bake, true); }
                            finally { s.bones = now; s.rootBone = b.ProxyRoot; }
                        }
                        else s.BakeMesh(bake, true);
                        v = bake.vertices;
                        m = s.transform.localToWorldMatrix;
                        var root = asGame && _bound.TryGetValue(s, out var b2) ? b2.Root : s.rootBone;
                        if (!havePivot && root != null) { pivot = local(root.position); havePivot = true; }
                    }
                    else
                    {
                        var f = r.GetComponent<MeshFilter>();
                        if (_rigid.TryGetValue(r.transform, out var rigid))
                        {
                            if (rigid.Copy != null) { if (asGame) m = r.transform.localToWorldMatrix; f = rigid.Copy.GetComponent<MeshFilter>(); }
                            else if (asGame) m = Matrix4x4.TRS(r.transform.parent.TransformPoint(rigid.Base), r.transform.rotation, Vector3.Scale(r.transform.parent.lossyScale, rigid.BaseScale));
                        }
                        if (f != null && f.sharedMesh != null) v = MeshRead.Positions(f.sharedMesh);
                        if (!havePivot && v != null) { pivot = local(m.MultiplyPoint3x4(Vector3.zero)); havePivot = true; }
                    }
                    if (v == null) continue;
                    int step = Math.Max(1, v.Length / MaxItemVerts);
                    for (int i = 0; i < v.Length; i += step) item.Add(local(m.MultiplyPoint3x4(v[i])));
                }
            }
            finally { UnityEngine.Object.Destroy(bake); }
            return item;
        }

        // a body's skin in a height band: arms out, the head's parts only for head items; hair and lash cards go to cover, for head items only
        static void ReadSkin(IEnumerable<SkinnedMeshRenderer> skins, Func<Transform, string> eftOf, bool onHead, bool cards, Func<Vector3, Vector3> local,
                             float yLow, float yHigh, List<Vector3> body, List<Vector3> cover, bool hers = false)
        {
            bool Keep(string eft)
            {
                if (eft == null) return false;
                // EFT's arm chain: Upperarm, Forearm1-3, Palm, Digit. The collarbone stays: vest straps sit on it.
                if (eft.Contains("arm") || eft.Contains("Palm") || eft.Contains("Digit")) return false;
                bool head = eft.EndsWith("Head") || eft.Contains("Neck");
                return onHead ? head : !head || eft.Contains("Neck");
            }
            foreach (var smr in skins)
            {
                if (smr == null || smr.sharedMesh == null) continue;
                var smrBones = smr.bones;
                var keepBone = new bool[smrBones.Length];
                for (int i = 0; i < keepBone.Length; i++) keepBone[i] = Keep(eftOf(smrBones[i]));
                var shape = Shape(smr, hers);
                var v = Posed(smr, hers);
                var m = smr.transform.localToWorldMatrix;
                for (int i = 0; i < v.Length && i < shape.Bone.Length; i++)
                {
                    int b = shape.Bone[i];
                    bool card = shape.Card[i];
                    if (!card && !shape.Skin[i]) continue;
                    if ((card && !cards) || b < 0 || b >= keepBone.Length || !keepBone[b]) continue;
                    var p = local(m.MultiplyPoint3x4(v[i]));
                    if (p.y >= yLow && p.y <= yHigh) (card ? cover : body).Add(p);
                }
            }
        }

        // What ReadSkin needs from a mesh that never changes, read once per mesh. 0.5.22's raid-free bench spent 205 ms of each hair tuck
        // in the pack's skin read, which built these and baked her whole body twice; conform and head fit read the same skins again.
        class MeshShape { public int[] Bone; public bool[] Card, Skin; }
        static readonly Dictionary<Mesh, MeshShape> _shapes = new Dictionary<Mesh, MeshShape>();

        // Only her skins are kept (hers): the game's bodies are rewritten in place by other mods, and the 0.5.25 raid with Fem Reshape on
        // read a game body by a stale bone map, found none of its skin at a rig's height and failed past the end of the array.
        static MeshShape Shape(SkinnedMeshRenderer smr, bool keep)
        {
            var mesh = smr.sharedMesh;
            if (keep && _shapes.TryGetValue(mesh, out var shape) && shape.Card.Length == mesh.vertexCount) return shape;
            // copies of her mesh made by the tuck come and go; the ones gone are dropped
            if (_shapes.Count > 64)
                foreach (var gone in new List<Mesh>(_shapes.Keys)) if (gone == null) _shapes.Remove(gone);
            var weights = mesh.boneWeights;
            shape = new MeshShape { Bone = new int[weights.Length], Card = new bool[mesh.vertexCount], Skin = new bool[mesh.vertexCount] };
            for (int i = 0; i < weights.Length; i++)
            {
                var w = weights[i];   // the heaviest bone: weights set from a script are not sorted
                int b = w.boneIndex0;
                float top = w.weight0;
                if (w.weight1 > top) { b = w.boneIndex1; top = w.weight1; }
                if (w.weight2 > top) { b = w.boneIndex2; top = w.weight2; }
                if (w.weight3 > top) b = w.boneIndex3;
                shape.Bone[i] = b;
            }
            // Hair and lash cards (cut-out materials) are not skin. 0.3.3 counted them as skin for a hat, and the bench's cap went to
            // 120 % across and 130 % deep and slid over her eyes, with her hair still through its crown. For a head item they are its rest surface.
            var mats = smr.sharedMaterials;
            for (int s = 0; s < mesh.subMeshCount && s < mats.Length; s++)
                if (IsCard(mats[s]))
                    foreach (int t in MeshRead.Section(mesh, s)) if (t >= 0 && t < shape.Card.Length) shape.Card[t] = true;
            // skin is what a drawn section other than cards uses. A vertex no such triangle uses is not read as skin: on RE4 Ada's
            // conversion the game's head read 0 card vertices beside its hair cards section (0.10.4 raid), its hair was read as head and
            // widened it from 79 to 103 mm a side: her glasses were fitted to 0.77 across. Its sections gave no triangles from the CPU
            // copy (0.10.6 raid: no skin either), so they are read from the GPU's when the CPU's give none.
            for (int s = 0; s < mesh.subMeshCount && s < mats.Length; s++)
                if (!IsCard(mats[s]))
                    foreach (int t in MeshRead.Section(mesh, s)) if (t >= 0 && t < shape.Skin.Length) shape.Skin[t] = true;
            // no section gave a triangle at all: every vertex is skin, as before 0.10.5, rather than none
            bool anyTri = false;
            for (int i = 0; i < shape.Skin.Length && !anyTri; i++) anyTri = shape.Skin[i] || shape.Card[i];
            if (!anyTri) for (int i = 0; i < shape.Skin.Length; i++) shape.Skin[i] = true;
            if (keep) _shapes[mesh] = shape;
            return shape;
        }

        // a skin's posed points, baked once a frame: within one frame every reader sees the same pose
        class PosedAt { public int Frame; public Mesh Mesh; public Vector3[] Points; }
        static readonly Dictionary<SkinnedMeshRenderer, PosedAt> _posed = new Dictionary<SkinnedMeshRenderer, PosedAt>();
        static Mesh _bake;

        static Vector3[] Posed(SkinnedMeshRenderer smr, bool keep)
        {
            if (keep && _posed.TryGetValue(smr, out var had) && had.Frame == Time.frameCount && had.Mesh == smr.sharedMesh && had.Points.Length == smr.sharedMesh.vertexCount) return had.Points;
            if (_posed.Count > 64)
                foreach (var gone in new List<SkinnedMeshRenderer>(_posed.Keys)) if (gone == null) _posed.Remove(gone);
            if (_bake == null) _bake = new Mesh();
            smr.BakeMesh(_bake, true);
            var v = _bake.vertices;
            if (keep) _posed[smr] = new PosedAt { Frame = Time.frameCount, Mesh = smr.sharedMesh, Points = v };
            return v;
        }

        static void Bounds(List<Vector3> pts, out Vector3 min, out Vector3 max)
        {
            min = Vector3.positiveInfinity; max = Vector3.negativeInfinity;
            foreach (var p in pts) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
        }

        // the game's own body skins, hidden under her but still posed
        IEnumerable<SkinnedMeshRenderer> GameSkins()
        {
            foreach (var kv in _body.BodySkins)
            {
                if (kv.Value == null) continue;
                foreach (var r in kv.Value.GetRenderers()) if (r is SkinnedMeshRenderer s) yield return s;
            }
        }

        public string AutoFitNote;

        public bool AutoFit(string tpl, IReadOnlyList<SkinnedMeshRenderer> herSkins, out string note)
        {
            note = "";
            string slot = null;
            foreach (var kv in _items) if (kv.Value == tpl) { slot = kv.Key; break; }
            if (slot == null) { note = "not worn"; return false; }
            // an item the conform or the landmarks already place is left alone: on the 0.5.16 bench the fit pushed packs 12 cm off her back,
            // squeezed a vest to 75 % across and widened a beanie to 117 %, each further from vanilla than the conform or landmarks alone
            if (_headOn && HeadSlots.Contains(slot) && _headFit.ContainsKey(slot)) { note = $"{slot} is placed by head gear by landmarks"; return false; }
            foreach (var kv in _conformed)
                if (kv.Key != null && _bound.TryGetValue(kv.Key, out var b) && b.Slot == slot) { note = $"{slot} takes her shape already"; return false; }
            // her hair as made, not as tucked under the hat: the tuck follows the fit, never the other way round
            Untuck();
            _tuckKey = "";
            // and the item as fitted, not as conformed: the conform follows the fit, and is worked out again from it
            Unconform();
            bool onHead = OnHead(slot);
            // a head item rests on her hair, unless the hair is tucked under it: then on her scalp, like the game's bald head
            bool onHair = onHead && !(slot == "Headwear" && RetargetPlugin.SharedHairTuck.Value);
            var anchor = _anchor();
            var inv = Quaternion.Inverse(anchor.rotation);
            Vector3 Local(Vector3 w) => inv * (w - anchor.position);

            List<Vector3> item;
            Vector3 pivot;
            bool havePivot;
            try { item = ReadItem(slot, false, Local, out pivot, out havePivot); }
            catch (Exception e) { note = "item not read: " + e.Message; return false; }
            if (item.Count < 20 || !havePivot) { note = "no readable mesh"; return false; }
            Bounds(item, out var itemMin, out var itemMax);

            var EftOf = HerEftNames();
            var body = new List<Vector3>();
            var cover = new List<Vector3>();
            ReadSkin(herSkins, EftOf, onHead, onHair, Local, itemMin.y, itemMax.y, body, cover, true);
            if (body.Count < 50) { note = "none of her skin at its height"; return false; }
            var her = new Profile(body, cover, itemMin.y, itemMax.y);

            // the baseline: the same item where the game puts it, on the game's body
            float vanInside = -1f, vanGap = 0f;
            string vanNote = "game's body not read";
            try
            {
                var gameItem = ReadItem(slot, true, Local, out _, out _);
                if (gameItem.Count >= 20)
                {
                    Bounds(gameItem, out var gMin, out var gMax);
                    var gBody = new List<Vector3>();
                    var gCover = new List<Vector3>();
                    ReadSkin(GameSkins(), GameName, onHead, onHair, Local, gMin.y, gMax.y, gBody, gCover);
                    if (gBody.Count >= 50)
                    {
                        var game = new Profile(gBody, gCover, gMin.y, gMax.y);
                        var gCentre = (gMin + gMax) * 0.5f;
                        vanGap = game.Score(gameItem, Vector3.one, gCentre, Vector3.zero, out vanInside, true);
                        vanNote = $"on the game's body {vanInside * 100f:0.0}% ({game.Where()}), gap {vanGap * 1000f:0} mm, {gBody.Count} skin points";
                    }
                }
            }
            catch (Exception e) { vanNote = "game's body not read: " + e.Message; }
            float limit = Mathf.Max(InsideLimit, vanInside + OverVanilla);

            var itemCentre = (itemMin + itemMax) * 0.5f;
            // a backpack's straps reach round her front, but the pack is on one side (0.3.2 shrank it to 80 % as if it went round her)
            bool wraps = slot != "Backpack" && itemMin.x < her.Cx && itemMax.x > her.Cx && itemMin.z < her.Cz && itemMax.z > her.Cz;
            Vector3 bestScale = Vector3.one, bestMove = Vector3.zero;
            float bestGap = float.MaxValue, bestInside = 1f, bestCost = float.MaxValue;
            // one cost for every placement: the inside share over the limit, the change, and how far the rest gap is from the game body's.
            // 0.3.7 took any placement under the limit over any above it, and a PACA under a rig went to 125 % across and 120 % deep to get
            // from 13 % to the game body's 5 %: now 10 % of scale must buy 3 % less inside, as before the baseline.
            void Try(Vector3 scale, Vector3 move)
            {
                float g = her.Score(item, scale, itemCentre, move, out float inside);
                float change = Mathf.Abs(scale.x - 1f) + Mathf.Abs(scale.z - 1f) + Mathf.Abs(move.z);
                float cost = Mathf.Max(0f, inside - limit) + ChangeCost * change + RestWeight * Mathf.Abs(g - vanGap);
                if (cost < bestCost - 1e-5f) { bestGap = g; bestInside = inside; bestCost = cost; bestScale = scale; bestMove = move; }
            }
            her.Score(item, Vector3.one, itemCentre, Vector3.zero, out float insideBefore, true);
            string herWhere = her.Where();
            Try(Vector3.one, Vector3.zero);   // as it sits now: kept when nothing else is clearly better
            if (wraps)
            {
                float dx = her.Cx - itemCentre.x;
                for (float fx = 0.7f; fx <= 1.301f; fx += 0.025f)
                    for (float fz = 0.7f; fz <= 1.301f; fz += 0.025f)
                        for (float dz = -0.06f; dz <= 0.0601f; dz += 0.01f)
                            Try(new Vector3(fx, 1f, fz), new Vector3(dx, 0f, dz));
            }
            else
            {
                var away = new Vector3(itemCentre.x - her.Cx, 0f, itemCentre.z - her.Cz).normalized;
                for (float t = -0.12f; t <= 0.1201f; t += 0.005f) Try(Vector3.one, away * t);
            }

            // the same placement as the fit applies it: scaled about the item's own pivot, then pushed
            var a = GearAdjust.Get(tpl);
            var push = itemCentre + bestMove - pivot - Vector3.Scale(bestScale, itemCentre - pivot);
            push.y = 0f;
            GearAdjust.Set(tpl, a.Offset + push, Vector3.Scale(a.Scale, bestScale));
            note = $"{slot} {(wraps ? "round her" : "on one side")}: inside {insideBefore * 100f:0.0}% ({herWhere}) -> {bestInside * 100f:0.0}% (limit {limit * 100f:0.0}%), " +
                   $"gap {bestGap * 1000f:0} mm, scale across {bestScale.x:0.000} deep {bestScale.z:0.000}, push ({push.x * 1000f:0}, {push.z * 1000f:0}) mm, " +
                   $"{item.Count} item, {her.SkinPoints} skin and {her.CoverPoints} hair points; {vanNote}";
            RetargetPlugin.Log.LogInfo($"gear {_name}: auto fit {tpl}: {note}");
            return true;
        }
    }
}
