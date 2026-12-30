// Vanilla gear on her body, drawn only: colliders and the game's own bones stay where they are.
// Skinned gear is rebound to a copy of EFT's bones with EFT's rotations and her joint positions, so an item bends as authored and sits where her joints are.
// Rigid gear (helmets, holsters, guns on the back) moves by what its parent bone moved. Modes: 0 the game's bones, 1 her joints, 2 and 3 also the vests and hips scaled to her torso.
// An item with its own push, pull or scale (GearAdjust, by template) gets a copy of the bones of its own, moved and scaled on top of the fit.
// Bones another mod appends after ours (Fem Reshape's helpers) are kept: only our own count of bones is ever written back.
using System;
using System.Collections.Generic;
using EFT;
using EFT.InventoryLogic;
using EFT.Visual;
using UnityEngine;

namespace RetargetProto
{
    public partial class GearFit
    {
        const string E = "Base Human";
        const float RescanSeconds = 0.25f;

        class Proxy
        {
            public Transform Bone, Her, P;
            public Proxy Parent;
            public Quaternion RestChar;     // the bone's rest in the character's frame: which of its axes is across, up and deep
            public Vector3 Ratio = Vector3.one, Scale = Vector3.one, Drawn = Vector3.one;
            public bool Fits;
            public string Item;             // the template whose own adjust this copy carries; null for the shared copy
            public bool Own;                // CCC 0.4.8: a copy for gear built for her own body (OwnGear)
            public Vector3 OwnOff;          // where EFT's bone stood off her joint at rest, in her joint's frame
            public Vector3 Held;            // its slot's placement line, its own or the nearest bone's above it (HeldOff)
            public bool HeldKnown;
        }

        class Bound
        {
            public Transform[] Bones;
            public Transform Root, ProxyRoot;
            public string Slot, Item;
            public bool Own;
        }

        class Rigid
        {
            public Transform T;
            public Proxy Anchor;
            public Vector3 Base, Last, BaseScale;
            public string Slot, Item;
            public Transform[] Stay;        // colliders under it keep the game's place
            public MeshFilter SourceFilter, CopyFilter;   // CCC 1.0.8: the copy draws what the item's own filter holds now
            public Vector3[] StayLocal;
            public Renderer Copy, Source;   // a collider on the renderer itself: a moved copy is drawn in its place
            public LODGroup Group;
        }

        readonly string _name;
        readonly Func<Transform> _anchor;
        readonly Action _changed;
        readonly PlayerBody _body;
        readonly Transform _host;
        readonly Dictionary<Transform, Transform> _her;
        readonly Dictionary<string, Quaternion> _rest;
        readonly Vector3 _torsoRatio, _hipRatio;
        readonly List<Proxy> _order = new List<Proxy>();
        // one copy of the bones per kind: shared plain, shared fitted, and per adjusted item ("p:" or "f:" + template)
        readonly Dictionary<string, Dictionary<Transform, Proxy>> _copies = new Dictionary<string, Dictionary<Transform, Proxy>>();
        int _adjustSeen = -1;
        readonly Dictionary<SkinnedMeshRenderer, Bound> _bound = new Dictionary<SkinnedMeshRenderer, Bound>();
        readonly Dictionary<Transform, Rigid> _rigid = new Dictionary<Transform, Rigid>();
        readonly HashSet<string> _logged = new HashSet<string>();
        float _nextScan;

        public int Mode { get; private set; }
        public float Depth { get; private set; } = 1f;
        // the character's own placement per slot (her placement file, made in Blender): the base every item of that slot is drawn with,
        // an item's own adjust on top. With one, vests are not scaled to her torso and nothing is measured live for a placed slot.
        public Dictionary<string, GearAdjust.Adjust> Place;
        // per placed slot, where each bone's copy is held off her joint (player's axes) so its skinned gear keeps its own shape
        public Dictionary<string, Dictionary<string, Vector3>> PlaceBones;
        bool Placed(string slot) => Place != null && slot != null && Place.ContainsKey(slot);

        // A bone the placement has no line for takes the line of its nearest game bone above that has one: an IOTV's upper arms hold
        // off as its collarbones do, its neck as its Spine3. With none, the slot's push alone left them 138 mm under her joints (the
        // pads hung off her shoulders, the collar sank into her chest), since the placement's lines were made on a vest without them.
        Vector3 HeldOff(Proxy p)
        {
            if (PlaceBones == null || p.Item == null || p.Own) return Vector3.zero;
            if (p.HeldKnown) return p.Held;
            p.HeldKnown = true;
            string slot = p.Item.Substring(0, p.Item.IndexOf('|'));
            if (!PlaceBones.TryGetValue(slot, out var map)) return p.Held = Vector3.zero;
            if (map.TryGetValue(p.Bone.name, out var at)) return p.Held = at;
            for (var up = p.Bone.parent; up != null && UnderHuman(up); up = up.parent)
                if (map.TryGetValue(up.name, out at))
                {
                    Note($"{slot}: {p.Bone.name} has no placement line, holds off as {up.name} ({at.x * 1000f:0} {at.y * 1000f:0} {at.z * 1000f:0} mm)");
                    return p.Held = at;
                }
            Note($"{slot}: {p.Bone.name} has no placement line and no bone above it has one, takes the slot's push alone");
            return p.Held = Vector3.zero;
        }
        bool LiveHead(string slot) => HeadSlots.Contains(slot) && !Placed(slot) && !_ownSlots.Contains(slot);

        // CCC 0.4.8 (OwnGear): the server mod of the clothes she wears, and per EFT bone where it stood off her joint at rest. With
        // both, an item from that mod is carried by her joints as her body moves; the slots worn with such an item now
        public string OwnMod;
        public Dictionary<Transform, Vector3> OwnRest;
        readonly HashSet<string> _ownSlots = new HashSet<string>();
        readonly Dictionary<string, bool> _ownTpl = new Dictionary<string, bool>();
        bool IsOwn(EFT.InventoryLogic.Item worn)
        {
            if (worn == null || OwnMod == null || OwnRest == null) return false;
            string tpl = worn.TemplateId.ToString();
            if (_ownTpl.TryGetValue(tpl, out bool own)) return own;
            string path = null;
            try { path = worn.Template?.Prefab?.path; } catch (Exception) { }
            string mod = path != null ? OwnGear.ModOf(path) : null;
            own = mod != null && string.Equals(mod, OwnMod, StringComparison.OrdinalIgnoreCase);
            _ownTpl[tpl] = own;
            Note($"{worn.TemplateId} ({path ?? "no prefab path"}): {(own ? "built for her (" + mod + "), carried by her joints" : "from " + (mod ?? "the game") + ", fitted to her")}");
            return own;
        }

        // the key an item's own copy of the bones goes by: its slot and template, or null when neither has an adjust
        string KeyOf(string slot, string tpl) => (Placed(slot) && !_ownSlots.Contains(slot)) || GearAdjust.Has(tpl) ? slot + "|" + tpl : null;

        // a slot's placement with the item's own adjust on top
        GearAdjust.Adjust AdjustOf(string key)
        {
            if (key == null) return GearAdjust.None;
            int bar = key.IndexOf('|');
            string slot = key.Substring(0, bar), tpl = key.Substring(bar + 1);
            var a = Placed(slot) && !_ownSlots.Contains(slot) ? Place[slot] : GearAdjust.None;
            var b = GearAdjust.Get(tpl);
            return new GearAdjust.Adjust { Offset = a.Offset + b.Offset, Scale = Vector3.Scale(a.Scale, b.Scale) };
        }
        public int RigidCopied { get; private set; }
        public int ForeignSkins { get; private set; }

        public GearFit(PlayerBody body, string name, Func<Transform> anchor, Transform host, Dictionary<Transform, Transform> her, Dictionary<string, Quaternion> rest,
                       Vector3 torsoRatio, Vector3 hipRatio, Action changed)
        {
            _body = body;
            _name = name;
            _anchor = anchor;
            _changed = changed;
            _host = host;
            _her = her;
            _rest = rest;
            _torsoRatio = torsoRatio;
            _hipRatio = hipRatio;
        }

        // CCC 0.4.9: false while gear reshape (shared with Fem Reshape) is off: vests and hips are then not scaled to her torso
        // either (Gear fit 2 and 3 draw as 1, gear on her joints in its own shape). The conform and the head fit already waited.
        public bool Reshape { get; private set; } = true;

        public void SetShape(bool on)
        {
            if (Reshape == on) return;
            Reshape = on;
            SetMode(Mode);
            Note(on ? "gear reshape on: vests and hips are scaled to her torso again (Gear fit " + Mode + ")" : "gear reshape off: gear keeps its own shape on her joints");
        }

        public void SetMode(int mode)
        {
            // with her own placement the vests are not scaled to her torso: the placement scales them
            if (Place != null && mode > 1) mode = 1;
            bool bindChange = (mode == 0) != (Mode == 0);
            Mode = mode;
            Depth = mode == 3 && Reshape ? 0.85f : 1f;
            foreach (var p in _order) p.Scale = p.Fits && mode >= 2 && Reshape ? ScaleOf(p) : Vector3.one;
            if (bindChange && mode == 0) RestoreAll();
            _nextScan = 0f;
        }

        // ---------------------------------------------------------------- each frame, after her bones are solved

        /// <summary>CCC 0.4.8 (CccApi.Busy): what the gear fit still has to do, null when nothing: a worn item changed and is not yet
        /// bound (the bind is then asked for on the next frame), or the conform, the head gear's fit or the hair tuck waits its turn.</summary>
        public string Pending()
        {
            if (Mode == 0 || _body == null) return null;
            foreach (var view in _body.SlotViews.GetValuesEnumerator())
            {
                if (view == null) continue;
                var worn = view.ContainedItem?.Value;
                string tpl = worn != null ? worn.TemplateId.ToString() : null;
                string slot = view.EquipmentSlot.ToString();
                _items.TryGetValue(slot, out var had);
                if (tpl != had) { _nextScan = 0f; return $"gear: {slot} changed, not yet bound"; }
            }
            if (_marksSoon) return "gear: her head's landmarks are read again shortly";
            if (_conformWant != _conformKey) return "gear: the conform to her body waits its turn";
            if (_headSkinWant != _headSkinKey) return "gear: the head gear's fit waits its turn";
            if (_tuckWant != _tuckKey) return "gear: the hair tuck waits its turn";
            return null;
        }

        public void Tick()
        {
            if (Mode == 0) return;
            if (_adjustSeen != GearAdjust.Version)
            {
                // an item's adjust was made or taken away: everything is bound afresh, so each item lands on the right copy of the bones
                if (_adjustSeen >= 0) RestoreAll();
                _adjustSeen = GearAdjust.Version;
                _nextScan = 0f;
            }
            if (Time.realtimeSinceStartup >= _nextScan)
            {
                _nextScan = Time.realtimeSinceStartup + RescanSeconds;
                Scan();
            }
            var facing = _anchor().rotation;
            for (int i = 0; i < _order.Count; i++)
            {
                var p = _order[i];
                // CCC 1.0.8: a bone of an item destroyed (not pooled) since the last scan; Scan lets its proxies go
                if (p.Bone == null || p.P == null || (p.Parent != null && (p.Parent.Bone == null || p.Parent.P == null))) continue;
                var rot = p.Bone.rotation;
                Vector3 pos;
                if (p.Her != null) pos = p.Own ? p.Her.position + p.Her.rotation * p.OwnOff : p.Her.position;
                else if (p.Parent != null)
                {
                    var from = p.Parent;
                    pos = from.P.position + from.P.rotation * Vector3.Scale(from.Drawn, Quaternion.Inverse(from.Bone.rotation) * (p.Bone.position - from.Bone.position));
                }
                else pos = p.Bone.position;
                p.Drawn = p.Scale;
                if (p.Item != null)
                {
                    var a = AdjustOf(p.Item);
                    // the push is in the character's own axes: x to her right, y up, z forward (the player's own axes); children take it from their parent
                    if (p.Her != null || p.Parent == null) pos += facing * a.Offset;
                    if (p.Her != null) pos += facing * HeldOff(p);
                    p.Drawn = Vector3.Scale(p.Scale, AlongBody(p, a.Scale));
                }
                p.P.SetPositionAndRotation(pos, rot);
                p.P.localScale = Vector3.Scale(p.Drawn, p.Bone.lossyScale);     // EFT's shoulders carry a scale of their own
            }
            var pageHides = PageHide.Slots(_body);
            foreach (var r in _rigid.Values)
            {
                if (r.T == null) continue;
                // the game may turn a visor by this same transform: what it wrote since our last write is the new base
                if ((r.T.localPosition - r.Last).sqrMagnitude > 1e-10f) r.Base = r.T.localPosition;
                var parent = r.T.parent;
                var at = parent.TransformPoint(r.Base);
                var delta = r.Anchor.P.position - r.Anchor.Bone.position;
                var adjust = AdjustOf(r.Item);
                // a head item goes by the head's landmarks (HeadFit), scaled about her head joint, unless her placement places it
                var fitScale = Vector3.one;
                if (LiveHead(r.Slot) && HeadPlace(r, at, out var to, out var headScale)) { delta = to - at; fitScale = headScale; }
                delta += facing * adjust.Offset;
                var scale = Vector3.Scale(fitScale, AlongFacing(r.T.rotation, facing, adjust.Scale));
                if (r.Copy != null)
                {
                    // CCC 1.0.8: another mod may swap the item's mesh (Fem Reshape's gear fit puts its copy on and later frees it): the
                    // copy drew the mesh it was made with for good, and nothing once that was freed, while the item itself stays off
                    if (r.CopyFilter != null && r.SourceFilter != null)
                    {
                        var sm = r.SourceFilter.sharedMesh;
                        if (sm != r.CopyFilter.sharedMesh) { r.CopyFilter.sharedMesh = sm; r.Copy.sharedMaterials = r.Source.sharedMaterials; }
                    }
                    r.Copy.transform.SetPositionAndRotation(at + delta, r.T.rotation);
                    // only a copy can be scaled: the item itself carries its colliders
                    r.Copy.transform.localScale = Vector3.Scale(r.T.lossyScale, scale);
                    // the page hides the slot by its renderers and passes over the source, already off: the copy hides with the slot.
                    // The page shows again what it hid, the source too if it was hidden before the copy was made: the source stays off.
                    r.Copy.enabled = r.Source.enabled && !pageHides.Contains(r.Slot);
                    r.Source.forceRenderingOff = true;
                    r.Copy.shadowCastingMode = r.Source.shadowCastingMode;
                    r.Last = r.T.localPosition;
                    continue;
                }
                r.T.position = at + delta;
                // with no collider under it the item itself can be scaled; one that carries colliders takes the push only
                if (r.Stay.Length == 0) r.T.localScale = Vector3.Scale(r.BaseScale, scale);
                r.Last = r.T.localPosition;
                for (int i = 0; i < r.Stay.Length; i++)
                    if (r.Stay[i] != null) r.Stay[i].position = at + r.T.rotation * r.StayLocal[i];
            }
        }

        // ---------------------------------------------------------------- what is worn now

        void Scan()
        {
            _rebound = false;
            PruneGone();
            var seenRigid = new List<KeyValuePair<Transform, string>>();
            var slotBones = new Dictionary<Transform, Transform>();
            _items.Clear();
            _ownSlots.Clear();
            foreach (var view in _body.SlotViews.GetValuesEnumerator())
            {
                if (view == null) continue;
                string slot = view.EquipmentSlot.ToString();
                var worn = view.ContainedItem?.Value;
                bool own = IsOwn(worn);
                if (own) _ownSlots.Add(slot);
                bool fits = !own && (view.EquipmentSlot == EquipmentSlot.ArmorVest || view.EquipmentSlot == EquipmentSlot.TacticalVest);
                string tpl = worn != null ? worn.TemplateId.ToString() : null;
                if (tpl != null) _items[slot] = tpl;
                string item = KeyOf(slot, tpl);
                if (view.Dresses != null)
                    foreach (var d in view.Dresses)
                    {
                        if (d == null || !d.gameObject.activeInHierarchy) continue;
                        foreach (var smr in d.GetComponentsInChildren<SkinnedMeshRenderer>(true)) if (UnderBody(smr)) Bind(smr, slot, fits, item, own);
                        foreach (var mr in d.GetComponentsInChildren<MeshRenderer>(true)) if (UnderBody(mr)) seenRigid.Add(new KeyValuePair<Transform, string>(mr.transform, slot));
                    }
                if (view.Model != null)
                {
                    // a slot's model (a gun on the back, the scabbard) moves whole, from its slot bone
                    var model = view.Model.transform;
                    bool dressed = view.Dresses != null && view.Dresses.Length > 0;     // a helmet's model carries its collider: its renderers move, as above
                    bool near = (model.position - _anchor().position).sqrMagnitude < 25f;
                    int drawn = 0;
                    foreach (var r in view.Model.GetComponentsInChildren<Renderer>(false)) if (r.enabled) drawn++;
                    Note($"{slot} model {model.name}: {(near ? "near" : "far")}, parent {(model.parent != null ? model.parent.name : "none")}, active {model.gameObject.activeInHierarchy}, {drawn} renderers drawn, slot bone {(view._bone != null ? view._bone.name : "none")}");
                    if (!dressed && near)
                    {
                        // a collider on a root with no renderer of its own (a holster container): each renderer under it moves instead
                        if (model.GetComponent<Collider>() != null && model.GetComponent<Renderer>() == null)
                            foreach (var mr in view.Model.GetComponentsInChildren<MeshRenderer>(true))
                            {
                                seenRigid.Add(new KeyValuePair<Transform, string>(mr.transform, slot));
                                slotBones[mr.transform] = view._bone;
                            }
                        else
                        {
                            seenRigid.Add(new KeyValuePair<Transform, string>(model, slot));
                            slotBones[model] = view._bone;
                        }
                    }
                    foreach (var smr in view.Model.GetComponentsInChildren<SkinnedMeshRenderer>(true)) if (UnderBody(smr)) Bind(smr, slot, false, item, own);
                }
            }
            foreach (var kv in seenRigid) AddRigid(kv.Key, kv.Value, seenRigid, slotBones);
            // gone from the slot, destroyed or back in a pool
            var dead = new List<Transform>();
            foreach (var kv in _rigid) if (kv.Key == null || !Worn(kv.Key, seenRigid)) dead.Add(kv.Key);
            foreach (var t in dead) { Put(_rigid[t]); _rigid.Remove(t); }
            var gone = new List<SkinnedMeshRenderer>();
            foreach (var kv in _bound) if (kv.Key == null) gone.Add(kv.Key);
            foreach (var s in gone) _bound.Remove(s);
            if (_rebound || gone.Count > 0) _changed?.Invoke();
        }

        bool _rebound;
        readonly Dictionary<string, string> _items = new Dictionary<string, string>();

        // what is worn, by slot: template ids, for RetargetApi.WornGear
        public IReadOnlyDictionary<string, string> Items => _items;

        // the bones a skin of the gear is bound to now, if this fit bound it
        public bool IsBound(SkinnedMeshRenderer smr) => smr != null && _bound.TryGetValue(smr, out var b) && smr.rootBone == b.ProxyRoot;

        // the Drop and shadow meshes of an item wait a thousand kilometres away; only what is near the player is worn
        bool UnderBody(Renderer r)
        {
            // a skin's own transform says nothing about where it draws; its root bone does
            var at = r is SkinnedMeshRenderer s ? s.rootBone : r.transform;
            return at != null && (at.position - _anchor().position).sqrMagnitude < 25f;
        }

        // where a worn rigid item is really drawn, for the measure
        public Matrix4x4 DrawnAt(Renderer r) =>
            _rigid.TryGetValue(r.transform, out var item) && item.Copy != null && item.Copy.GetComponent<MeshFilter>() != null
                ? item.Copy.transform.localToWorldMatrix : r.transform.localToWorldMatrix;

        // whether a worn slot shows any of its renderers: one hidden by someone else (forceRenderingOff, off, inactive) doesn't count.
        // A rigid item drawn by our copy counts as shown while the copy draws (its source is hidden by us); a slot with nothing known counts as shown
        public bool SlotShown(string slot)
        {
            bool known = false;
            foreach (var kv in _bound)
            {
                if (kv.Key == null || kv.Value.Slot != slot) continue;
                known = true;
                if (Shown(kv.Key)) return true;
            }
            foreach (var r in _rigid.Values)
            {
                if (r.T == null || r.Slot != slot) continue;
                if (r.Copy != null)
                {
                    if (r.Copy.GetComponent<MeshFilter>() == null) continue;   // a far LOD's empty stand-in
                    known = true;
                    if (Shown(r.Copy)) return true;
                    continue;
                }
                var rr = r.T.GetComponent<Renderer>();
                if (rr == null) continue;
                known = true;
                if (Shown(rr)) return true;
            }
            return !known;
        }

        static bool Shown(Renderer r) => r.enabled && !r.forceRenderingOff && r.gameObject.activeInHierarchy;

        // whether a worn renderer is drawn where it stands: a far LOD with a collider is hidden while the near LOD's moved copy stands in,
        // and still sits at the game's place (0.3.5 and earlier counted it in an auto fit, at the game's head or chest)
        public bool Drawn(Renderer r)
        {
            if (_rigid.TryGetValue(r.transform, out var item) && item.Copy != null) return item.Copy.GetComponent<MeshFilter>() != null;
            return !r.forceRenderingOff;
        }

        // back where the game had it
        static void Put(Rigid r)
        {
            if (r.Copy != null)
            {
                UnityEngine.Object.Destroy(r.Copy.gameObject);
                if (r.Source != null) r.Source.forceRenderingOff = false;
                if (r.Group != null) r.Group.ForceLOD(-1);
                return;
            }
            if (r.T == null) return;
            r.T.localPosition = r.Base;
            r.T.localScale = r.BaseScale;
            for (int i = 0; i < r.Stay.Length; i++)
                if (r.Stay[i] != null) r.Stay[i].position = r.T.position + r.T.rotation * r.StayLocal[i];
        }

        static bool Worn(Transform t, List<KeyValuePair<Transform, string>> list)
        {
            for (int i = 0; i < list.Count; i++) if (list[i].Key == t) return true;
            return false;
        }

        static bool UnderHuman(Transform t)
        {
            for (; t != null; t = t.parent) if (t.name.StartsWith(E)) return true;
            return false;
        }

        // the game's own skeleton bones; helpers another mod hangs under them (Fem Reshape's) are not, and are left where they are
        HashSet<Transform> _gameBones;
        bool GameBone(Transform t)
        {
            if (t.name.StartsWith(E)) return true;
            if (_gameBones == null)
            {
                _gameBones = new HashSet<Transform>();
                foreach (var b in _body.SkeletonRootJoint.Bones.Values) if (b != null) _gameBones.Add(b);
            }
            return _gameBones.Contains(t) && UnderHuman(t);
        }

        void Bind(SkinnedMeshRenderer smr, string slot, bool fits, string item, bool own = false)
        {
            if (_bound.TryGetValue(smr, out var was) && smr.rootBone == was.ProxyRoot && was.ProxyRoot != null) return;
            var bones = smr.bones;
            var fresh = new Transform[bones.Length];
            int mapped = 0, hung = 0;
            for (int i = 0; i < bones.Length; i++)
            {
                fresh[i] = bones[i];
                if (bones[i] == null) continue;
                if (!GameBone(bones[i]))
                {
                    if (!Hangs(bones[i])) continue;
                    hung++;
                }
                fresh[i] = Get(bones[i], fits, item, own).P;
                mapped++;
            }
            if (mapped == 0)
            {
                ForeignSkins++;
                Note($"{slot} skin {smr.name}: {bones.Length} bones, none under Base Human, not moved");
                return;
            }
            var root = smr.rootBone;
            var proxyRoot = root != null && UnderHuman(root) ? Get(root, fits, item, own).P : fresh[0];
            _bound[smr] = new Bound { Bones = bones, Root = root, ProxyRoot = proxyRoot, Slot = slot, Item = item, Own = own };
            smr.bones = fresh;
            smr.rootBone = proxyRoot;
            smr.updateWhenOffscreen = true;
            _rebound = true;
            Note($"{slot} skin {smr.name}: {mapped} of {bones.Length} bones rebound{(hung > 0 ? $" ({hung} of the item's own, hung from their parent)" : "")}, {(own ? "built for her" : fits ? "fits her torso" : "plain")}{(item != null ? ", own adjust " + item : "")}");
        }

        // CCC 0.4.8: an item's own bones under the skeleton (a hood's or a cape's physics strands) hang from the copy of their parent, as
        // they hang from the parent itself, so they move with the rest of the item. Left behind, they stayed on EFT's bones while the
        // item moved onto hers, and the Patience hood's strands stood off her head and over her eyes. Fem Reshape's helpers stay out.
        static bool Hangs(Transform t)
        {
            for (; t != null; t = t.parent)
            {
                if (t.name.StartsWith("FemReshape")) return false;
                if (t.name.StartsWith(E)) return true;
            }
            return false;
        }

        // slot bones of guns and holsters hang outside the Base Human chain: the nearest bone of hers stands in for a parent
        Proxy NearestAnchor(Vector3 at)
        {
            Transform best = null;
            float low = float.MaxValue;
            foreach (var kv in _her)
            {
                string n = kv.Key.name;
                if (n.Contains("Digit") || n.Contains("Palm") || n.Contains("Forearm") || n.Contains("Upperarm") || n.Contains("Toe") || n.Contains("Foot")) continue;
                float d = (kv.Key.position - at).sqrMagnitude;
                if (d < low) { low = d; best = kv.Key; }
            }
            return best != null ? Get(best, false, null) : null;
        }

        // CCC 1.0.8: proxies of bones that are gone (an item destroyed rather than pooled) leave the list and their copy maps; before,
        // the list only grew, and a gone bone threw in Tick every frame until the rig was taken off
        void PruneGone()
        {
            bool Gone(Proxy p) => p == null || p.Bone == null || p.P == null;
            if (_order.RemoveAll(p => Gone(p)) == 0) return;
            foreach (var map in _copies.Values)
            {
                List<Transform> drop = null;
                foreach (var kv in map) if (kv.Key == null || Gone(kv.Value)) (drop ??= new List<Transform>()).Add(kv.Key);
                if (drop == null) continue;
                foreach (var k in drop)
                {
                    var p = map[k];
                    if (p != null && p.P != null) UnityEngine.Object.Destroy(p.P.gameObject);
                    map.Remove(k);
                }
            }
        }

        void AddRigid(Transform t, string slot, List<KeyValuePair<Transform, string>> all, Dictionary<Transform, Transform> slotBones)
        {
            if (_rigid.ContainsKey(t)) return;
            // only the topmost renderer of a stack moves; its children come along
            Proxy anchor = null;
            for (var a = t.parent; a != null; a = a.parent)
            {
                if (Worn(a, all)) return;
                if (anchor == null && a.name.StartsWith(E)) { anchor = Get(a, false, null, _ownSlots.Contains(slot)); break; }
            }
            if (anchor == null && slotBones.TryGetValue(t, out var slotBone) && slotBone != null) anchor = NearestAnchor(slotBone.position);
            if (anchor == null)
            {
                Note($"{slot} rigid {t.name}: no bone to follow, parent {(t.parent != null ? t.parent.name : "none")}, not moved");
                return;
            }
            var item = new Rigid { T = t, Anchor = anchor, Base = t.localPosition, Last = t.localPosition, BaseScale = t.localScale, Slot = slot, Item = KeyOf(slot, _items.TryGetValue(slot, out var tpl) ? tpl : null) };
            if (t.GetComponent<Collider>() != null)
            {
                // the collider cannot leave the renderer's transform, and the game's LOD group would not switch a copy: the near LOD is drawn always, the rest not at all
                var source = t.GetComponent<MeshRenderer>();
                if (source == null)
                {
                    Note($"{slot} rigid {t.name}: collider on a model with no renderer of its own, not moved");
                    return;
                }
                var filter = t.GetComponent<MeshFilter>();
                var group = t.GetComponentInParent<LODGroup>();
                source.forceRenderingOff = true;
                item.Source = source;
                // with a far LOD hidden the group must not switch to it, or the item is gone at range
                item.Group = group;
                if (group != null) group.ForceLOD(0);
                bool near = group == null || IsNearest(group, source);
                var go = new GameObject("gearcopy_" + t.name);
                go.transform.SetParent(_host, false);
                var copy = go.AddComponent<MeshRenderer>();
                item.Copy = copy;
                if (near && filter != null)
                {
                    go.layer = t.gameObject.layer;
                    go.transform.localScale = t.lossyScale;
                    item.CopyFilter = go.AddComponent<MeshFilter>();
                    item.CopyFilter.sharedMesh = filter.sharedMesh;
                    item.SourceFilter = filter;
                    copy.sharedMaterials = source.sharedMaterials;
                }
                RigidCopied++;
                Note($"{slot} rigid {t.name}: collider on it, {(near ? "drawn by a moved copy" : "hidden, the near LOD stands in")}, follows {anchor.Bone.name}");
            }
            else
            {
                var colliders = t.GetComponentsInChildren<Collider>(true);
                item.Stay = new Transform[colliders.Length];
                item.StayLocal = new Vector3[colliders.Length];
                for (int i = 0; i < colliders.Length; i++)
                {
                    item.Stay[i] = colliders[i].transform;
                    item.StayLocal[i] = Quaternion.Inverse(t.rotation) * (colliders[i].transform.position - t.position);
                }
                Note($"{slot} rigid {t.name}: follows {anchor.Bone.name}, {colliders.Length} colliders kept in place");
            }
            _rigid[t] = item;
        }

        static bool IsNearest(LODGroup group, Renderer r)
        {
            var lods = group.GetLODs();
            if (lods.Length == 0) return true;
            foreach (var x in lods[0].renderers) if (x == r) return true;
            foreach (var l in lods) foreach (var x in l.renderers) if (x == r) return false;
            return true;
        }

        bool IsCopy(Transform t) => _host != null && t.IsChildOf(_host);

        void RestoreAll()
        {
            // conform moves are in bind space for her bones: on the game's they would be wrong
            Unconform();
            HeadUnfit();
            foreach (var kv in _bound)
            {
                if (kv.Key == null) continue;
                // the game may have reskinned it since: then its bones are the game's already
                if (kv.Key.rootBone != kv.Value.ProxyRoot) continue;
                // only the places that still hold one of our copies get the game's bone back: bones another mod appended or
                // trimmed since stay as that mod left them
                var now = kv.Key.bones;
                var back = ComplicatedCharactersCore.Il2CppCompat.Copy(now);
                for (int i = 0; i < back.Length && i < kv.Value.Bones.Length; i++)
                    if (back[i] != null && back[i] != kv.Value.Bones[i] && IsCopy(back[i])) back[i] = kv.Value.Bones[i];
                kv.Key.bones = back;
                kv.Key.rootBone = kv.Value.Root;
            }
            bool any = _bound.Count > 0;
            _bound.Clear();
            foreach (var r in _rigid.Values) Put(r);
            _rigid.Clear();
            if (any) _changed?.Invoke();
        }

        // ---------------------------------------------------------------- the copy of EFT's bones

        Proxy Get(Transform bone, bool fits, string item, bool own = false)
        {
            own = own && OwnRest != null;
            if (own) fits = false;
            string key = (own ? "o:" : fits ? "f:" : "p:") + item;
            if (!_copies.TryGetValue(key, out var map)) _copies[key] = map = new Dictionary<Transform, Proxy>();
            if (map.TryGetValue(bone, out var p)) return p;
            p = new Proxy { Bone = bone, Fits = fits, Item = item, Own = own };
            _her.TryGetValue(bone, out p.Her);
            if (own && p.Her != null && !OwnRest.TryGetValue(bone, out p.OwnOff)) p.Her = null;   // no rest offset known: it hangs from its parent
            if (p.Her == null && bone.parent != null && UnderHuman(bone.parent)) p.Parent = Get(bone.parent, fits, item, own);
            p.RestChar = _rest.TryGetValue(bone.name, out var rest) ? rest
                : p.Parent != null ? p.Parent.RestChar * (Quaternion.Inverse(p.Parent.Bone.rotation) * bone.rotation)
                : Quaternion.identity;
            if (fits)
            {
                string n = bone.name;
                if (n == E + "Pelvis") p.Ratio = _hipRatio;
                else if (n.StartsWith(E + "Spine") || n.StartsWith(E + "Ribcage")) p.Ratio = _torsoRatio;
                else if (p.Her == null && p.Parent != null) p.Ratio = p.Parent.Ratio;
                if (Mode >= 2 && Reshape) p.Scale = ScaleOf(p);
            }
            var go = new GameObject((own ? "own" : "") + (item != null ? "gear_" + item + "_" : "gear_") + bone.name);
            go.transform.SetParent(_host, false);
            p.P = go.transform;
            float big = Mathf.Abs(bone.lossyScale.x - 1f);
            if (big > 0.02f) Note($"{bone.name}: its world scale is {bone.lossyScale}, the copy has none");
            map[bone] = p;
            _order.Add(p);
            return p;
        }

        // each of the bone's own axes takes the ratio of the body axes it lies along
        Vector3 ScaleOf(Proxy p) => AlongBody(p, new Vector3(p.Ratio.x, p.Ratio.y, p.Ratio.z * Depth));

        // a scale in the body's axes (across, up, deep) as a scale in the bone's own axes
        static Vector3 AlongBody(Proxy p, Vector3 r)
        {
            float Axis(Vector3 local)
            {
                var d = p.RestChar * local;
                return d.x * d.x * r.x + d.y * d.y * r.y + d.z * d.z * r.z;
            }
            return new Vector3(Axis(Vector3.right), Axis(Vector3.up), Axis(Vector3.forward));
        }

        // the same for a rigid item: its own axes against the character's facing
        static Vector3 AlongFacing(Quaternion rot, Quaternion facing, Vector3 r)
        {
            var inv = Quaternion.Inverse(facing) * rot;
            float Axis(Vector3 local)
            {
                var d = inv * local;
                return d.x * d.x * r.x + d.y * d.y * r.y + d.z * d.z * r.z;
            }
            return new Vector3(Axis(Vector3.right), Axis(Vector3.up), Axis(Vector3.forward));
        }

        // whether every drawn part of a worn item can take a scale; an item that carries colliders under its own model takes the push only
        public bool TakesScale(string tpl)
        {
            foreach (var r in _rigid.Values)
                if (r.Item != null && r.Item.EndsWith("|" + tpl) && r.Copy == null && r.Stay != null && r.Stay.Length > 0) return false;
            return true;
        }

        void Note(string line)
        {
            if (_logged.Add(line)) RetargetPlugin.Log.LogInfo($"gear {_name}: {line}");
        }

        // ---------------------------------------------------------------- for the test's measure

        // the colliders of worn gear, held weapons left out
        public IEnumerable<Collider> WornColliders()
        {
            foreach (var view in _body.SlotViews.GetValuesEnumerator())
            {
                if (view.Dresses != null)
                    foreach (var d in view.Dresses)
                        if (d != null)
                            foreach (var c in d.GetComponentsInChildren<Collider>(true)) yield return c;
                if (view.Model != null)
                    foreach (var c in view.Model.GetComponentsInChildren<Collider>(true)) yield return c;
            }
        }

        public IEnumerable<KeyValuePair<string, Renderer>> Worn()
        {
            foreach (var view in _body.SlotViews.GetValuesEnumerator())
            {
                string slot = view.EquipmentSlot.ToString();
                if (view.Dresses != null)
                    foreach (var d in view.Dresses)
                    {
                        if (d == null || !d.gameObject.activeInHierarchy) continue;
                        foreach (var r in d.GetComponentsInChildren<Renderer>(true))
                            if ((r is SkinnedMeshRenderer || r is MeshRenderer) && UnderBody(r)) yield return new KeyValuePair<string, Renderer>(slot, r);
                    }
                if (view.Model != null)
                    foreach (var r in view.Model.GetComponentsInChildren<Renderer>(true))
                        if ((r is SkinnedMeshRenderer || r is MeshRenderer) && UnderBody(r)) yield return new KeyValuePair<string, Renderer>(slot, r);
            }
        }
    }
}
