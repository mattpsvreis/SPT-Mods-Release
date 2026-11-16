// Physics module of Complicated Characters Core (moved from the Character Physics plugin 0.2.11 in CCC 0.2.0).
// One per skeleton (on the game's Diz.Skinning.Skeleton object): the physics bones of every character piece skinned to
// it, simulated once per frame after the animation.
//
// Built from the prefab's physics object (PhysicsData.FindTree): each "@<skeleton path>" object's children (DB bones with their own capsule
// ends, collider capsule ends) are copied under that skeleton bone, so they sit at their rest place and follow the body
// even when nothing is simulated. Every DB bone gets a "skin" child placed where its EFT bone is at rest: the
// renderer's physics slot (whose bind pose is the EFT bone's) is pointed at it, so the vertex moves with the DB bone.
//
// The simulation itself (PhysicsSim) is shared with the EFT Tools Physics Preview: the editor swings what the game does.
//
// 0.2.2: nothing is ever made under a palm (Base HumanLPalm / RPalm) or its fingers. EFT's HandPoser takes every transform
// under the palm for a finger, so one more than its grips have threw IndexOutOfRange in Player.LateUpdate each frame, which
// skipped the rest of the player's visual pass: the player bobbed and could not climb stairs. A marker on a hand bone gets a
// stand-in under the bone above the wrist, put where that hand bone is every frame; its objects hang from the stand-in.
//
// 0.2.3: when a set is built, each particle's clearance to each capsule is measured in the bind pose, from the renderer's
// bind poses (its bones are the game's skeleton bones then; a physics slot carries its anchor's bind pose): the push cap.
//
// 0.2.5: while the character wears a helmet, hat or hood (HeadGear), the physics bones hanging from the head are held
// towards their rest place (setting "Hair under head gear"), easing in and out over a quarter second.
//
// 0.2.6: those bones are also kept out of the skull (a sphere placed from the head and neck bind poses, Skull), and a
// character counts as near when a camera that draws it is near (the menu preview has a camera of its own).
// 0.2.6b: head gear is checked under every hair setting, and tells the sim to keep the hair above the brim under it.
// 0.2.8: a body Retarged System draws with its own meshes counts as seen when one of them is (RetargetCompat): its outfit's
// renderers are shadows only then, never seen, and the sim rested every frame.
// 0.2.9: a renderer whose bind poses outnumber its bones (Fem Reshape's mesh adds four at the end) still gets the skull and
// the bind clearance from the first ones, and a renderer that can't says so in the log. Each skin slot remembers the body
// bone it stands in for (PhysicsApi.LogicalBone / RestPose, for a mod that samples the skin without the swing).
using System;
using System.Collections.Generic;
using UnityEngine;
using CharacterPhysics;

namespace ComplicatedCharactersCore.Physics
{
    [DefaultExecutionOrder(32000)]
    public class PhysicsRig : MonoBehaviour
    {
        class Set
        {
            public string Key;
            public PhysicsSim Sim;
            public readonly List<GameObject> Made = new List<GameObject>();
            public readonly Dictionary<string, Transform> Skin = new Dictionary<string, Transform>();
            public readonly List<SkinnedMeshRenderer> Renderers = new List<SkinnedMeshRenderer>();
            public readonly List<Transform> Stand = new List<Transform>(), StandFor = new List<Transform>();   // 0.2.2: hand stand-ins
            public readonly List<int> Hair = new List<int>();   // 0.2.5: swinging particles whose chain hangs from the head
            public bool Parked;   // 0.2.11: snapped to rest while unseen or far, not stepped until seen and near again
            public int Errors;    // 0.2.11: exceptions from its step; at 10 it is no longer stepped
        }

        /// <summary>0.2.9: each skin slot alive and the body bone it stands in for (the bone its bind pose is), for PhysicsApi.</summary>
        internal static readonly Dictionary<Transform, Transform> SlotOf = new Dictionary<Transform, Transform>();

        /// <summary>0.2.5: every rig alive, for the settings tab's readout.</summary>
        internal static readonly HashSet<PhysicsRig> All = new HashSet<PhysicsRig>();

        Component _body;
        float _gearCheck, _hold;
        bool _gearOn, _told;

        readonly Dictionary<string, Set> _sets = new Dictionary<string, Set>();
        readonly Dictionary<Component, string> _skins = new Dictionary<Component, string>();
        Vector3 _lastRoot;
        bool _haveRoot, _wasOn = true;
        float _accum;

        // ------------------------------------------------------------------------------------------ attach / detach

        public void Attach(Component skin, SkinnedMeshRenderer smr, Transform tree, Dictionary<string, Transform> bones)
        {
            var data = PhysicsData.Read(tree);
            if (data == null) { PhysicsPlugin.Log.LogWarning($"{smr.name}: {tree.name} without settings - left at rest"); return; }
            // 0.1.4: the record plus the tree's bones: pieces of one export (LODs, a body and its gear items) share one set; a
            // piece exported apart with fewer physics bones gets its own, so no piece's slots point at bones its set lacks
            string key = (string.IsNullOrEmpty(data.record) ? (data.model ?? smr.name) : data.record) + "|" + Signature(tree);
            // 0.2.10: a skin applied again with another key frees its old set (Release kept it while _skins still named it,
            // so the old set's bones stayed and it was still stepped every frame); the same key keeps its set as before
            if (_skins.TryGetValue(skin, out var had) && had != key) { _skins.Remove(skin); Release(had); }
            bool fresh = !_sets.TryGetValue(key, out var set);
            if (fresh) _sets[key] = set = Build(key, data, tree, bones);
            // CCC 1.0.8: the skin names its set at once, so a throw below no longer leaves a set no skin names (never
            // released, still stepped); and a rig that turned itself off after its throws gets another go
            _skins[skin] = key;
            _errors = 0;
            enabled = true;

            var arr = smr.bones;
            if (set.Hair.Count > 0 && set.Sim.HeadBone == null) Skull(set, arr, smr);
            string bind = "";
            if (fresh && set.Sim.Caps.Count > 0)
            {
                // before the slots are pointed at the DB bones: every entry is a skeleton bone with its own bind pose
                var bp = smr.sharedMesh != null ? smr.sharedMesh.bindposes : null;
                int got = bp != null && bp.Length >= arr.Length ? set.Sim.MeasureBind(BindOf(set, arr, bp), smr.transform.lossyScale.x) : 0;
                bind = $", bind clearance for {got} of {set.Sim.BindPairs} particle/collider pair(s)" +
                       (bp == null || bp.Length < arr.Length ? $" (none measured: {bp?.Length ?? 0} bind pose(s) for {arr.Length} bone(s))" : "");
            }
            int n = 0;
            // CCC 1.0.8: settings with slot indices but no slot bones no longer throw here
            for (int k = 0; data.slotIndex != null && data.slotBone != null && k < data.slotIndex.Length && k < data.slotBone.Length; k++)
            {
                int i = data.slotIndex[k];
                if (i >= 0 && i < arr.Length && data.slotBone[k] != null && set.Skin.TryGetValue(data.slotBone[k], out var t)) { arr[i] = t; n++; }
            }
            smr.bones = arr;
            if (!set.Renderers.Contains(smr)) set.Renderers.Add(smr);
            if (PhysicsPlugin.LogBuild.Value) _probe.Add((smr, Time.unscaledTime + 3f));
            if (PhysicsPlugin.LogBuild.Value)
                PhysicsPlugin.Log.LogInfo($"{smr.name}: {n} physics slot(s) on {set.Sim.Parts.Count} particle(s), {set.Sim.Caps.Count} collider(s), {set.Sim.Ropes.Count} link(s) [{key}; settings: " +
                                           $"{data.bones?.Length ?? 0} bone(s), {data.colliders?.Length ?? 0} collider(s), {data.links?.Length ?? 0} link(s)]{bind}");
        }

        public void Detach(Component skin)
        {
            if (_skins.TryGetValue(skin, out var key)) { _skins.Remove(skin); Release(key); }
        }

        void Release(string key)
        {
            foreach (var v in _skins.Values) if (v == key) return;
            if (!_sets.TryGetValue(key, out var set)) return;
            foreach (var go in set.Made) if (go != null) Destroy(go);
            foreach (var t in set.Skin.Values) SlotOf.Remove(t);
            _sets.Remove(key);
        }

        /// <summary>A short hash of the tree's bone names (markers and everything under them), in tree order.</summary>
        static string Signature(Transform tree)
        {
            uint h = 2166136261;
            void Add(string s) { foreach (char c in s) h = (h ^ c) * 16777619; h = (h ^ '/') * 16777619; }
            void Walk(Transform t) { for (int i = 0; i < t.childCount; i++) { var c = t.GetChild(i); Add(c.name); Walk(c); } }
            for (int m = 0; m < tree.childCount; m++)
            {
                var marker = tree.GetChild(m);
                if (!marker.name.StartsWith("@")) continue;
                Add(marker.name);
                Walk(marker);
            }
            return h.ToString("x8");
        }

        Set Build(string key, PhysicsData data, Transform tree, Dictionary<string, Transform> bones)
        {
            var set = new Set { Key = key, Sim = new PhysicsSim(data, PhysicsPlugin.DefaultCone.Value) };
            // the renderer's slot: placed where the EFT bone is at rest (the chain is at rest right after the copy)
            void Made(Transform db, Transform anchor)
            {
                var skin = new GameObject("skin").transform;
                skin.SetParent(db, false);
                skin.SetPositionAndRotation(anchor.position, anchor.rotation);
                set.Skin[db.name] = skin;
                SlotOf[skin] = anchor;
            }

            for (int m = 0; m < tree.childCount; m++)
            {
                var marker = tree.GetChild(m);
                if (!marker.name.StartsWith("@")) continue;
                if (!bones.TryGetValue(marker.name.Substring(1), out var anchor) || anchor == null)
                {
                    PhysicsPlugin.Log.LogWarning($"[{key}] no skeleton bone {marker.name.Substring(1)} - its physics bones left out");
                    continue;
                }
                var parent = HandSafe(set, anchor, marker);
                for (int c = 0; c < marker.childCount; c++)
                {
                    var src = marker.GetChild(c);
                    var go = Instantiate(src.gameObject, parent, false);
                    go.name = src.name;
                    set.Made.Add(go);
                    if (PhysicsSim.IsDb(src.name)) set.Sim.AddChain(go.transform, anchor, Made);
                    else if (PhysicsSim.IsCollider(src.name)) set.Sim.AddColliderEnd(go.transform);
                }
            }

            set.Sim.Finish(data);
            for (int i = 0; i < set.Sim.Parts.Count; i++)
                if (set.Sim.Parts[i].Sim && HeadGear.OnHead(set.Sim.Parts[i].Anchor)) set.Hair.Add(i);
            int listed = data.colliders?.Length ?? 0;
            if (set.Sim.Caps.Count < listed)
                PhysicsPlugin.Log.LogWarning($"[{key}] {set.Sim.Caps.Count} of {listed} collider(s) built: {set.Sim.CapsulesWithEnds} capsule(s) with ends in the tree " +
                                             $"({string.Join(", ", set.Sim.CapsuleEnds)}), radius entries: {string.Join(", ", set.Sim.RadiusKeys)}");
            return set;
        }

        /// <summary>
        /// 0.2.6: how far the skull's centre is from Base HumanHead along the line from Base HumanNeck to it in the bind pose,
        /// in metres. Measured on the fitted meshes (a sphere through the head's rigid vertices above the eyes): RE4 Ada 9.1 cm
        /// (radius 10.2), RE4 Ashley 9.0 cm (9.8), within 0.5 cm of that line. Every fitted head sits on EFT's head bones.
        /// </summary>
        const float SkullReach = 0.09f;

        /// <summary>
        /// 0.2.6: keep the set's head-hung particles out of the skull, its centre placed from this renderer's bind poses of the
        /// head and neck bones (before its physics slots are pointed at the DB bones). A renderer without both bones leaves it
        /// to the next one.
        /// </summary>
        void Skull(Set set, Transform[] arr, SkinnedMeshRenderer smr)
        {
            var bp = smr.sharedMesh != null ? smr.sharedMesh.bindposes : null;
            if (bp == null || bp.Length < arr.Length)
            {
                if (PhysicsPlugin.LogBuild.Value)
                    PhysicsPlugin.Log.LogInfo($"[{set.Key}] {smr.name}: {bp?.Length ?? 0} bind pose(s) for {arr.Length} bone(s), the skull is left to the next renderer");
                return;
            }
            int h = -1, n = -1;
            for (int i = 0; i < arr.Length; i++)
            {
                if (arr[i] == null) continue;
                if (arr[i].name == "Base HumanHead") h = i;
                else if (arr[i].name == "Base HumanNeck") n = i;
            }
            if (h < 0 || n < 0) return;
            Vector3 hm = bp[h].inverse.GetColumn(3), nm = bp[n].inverse.GetColumn(3);
            Vector3 dir = bp[h].MultiplyVector(hm - nm);
            int k = set.Sim.KeepOutOfHead(arr[h], dir, SkullReach, set.Hair);
            if (PhysicsPlugin.LogBuild.Value)
                PhysicsPlugin.Log.LogInfo($"[{set.Key}] {k} physics point(s) kept out of the skull (centre {SkullReach * 100f:0} cm up the head from {smr.name}'s bind pose, " +
                                          $"closest point {Closest(set):0.0} cm from it)");
        }

        static float Closest(Set set)
        {
            float m = float.MaxValue;
            foreach (int i in set.Hair) if (set.Sim.Parts[i].HeadMin > 0f) m = Mathf.Min(m, set.Sim.Parts[i].HeadMin);
            return m == float.MaxValue ? 0f : m * 100f;
        }

        /// <summary>
        /// A transform's matrix in the renderer's mesh space at bind: a skeleton bone of the renderer from its bind pose, a
        /// hand stand-in as its hand bone, a copied physics object (still at rest right after Build) from its parent. Null
        /// for anything else (a skeleton bone the mesh is not skinned to).
        /// </summary>
        static Func<Transform, Matrix4x4?> BindOf(Set set, Transform[] bones, Matrix4x4[] bindposes)
        {
            var map = new Dictionary<Transform, Matrix4x4>();
            for (int i = 0; i < bones.Length; i++)
                if (bones[i] != null && !map.ContainsKey(bones[i])) map[bones[i]] = bindposes[i].inverse;
            Matrix4x4? Of(Transform t)
            {
                if (t == null) return null;
                if (map.TryGetValue(t, out var m)) return m;
                int s = set.Stand.IndexOf(t);
                if (s >= 0) return Of(set.StandFor[s]);
                string n = t.name;
                if (!PhysicsSim.IsDb(n) && !PhysicsSim.IsCollider(n) && !PhysicsSim.IsShape(n)) return null;
                var up = Of(t.parent);
                return up == null ? (Matrix4x4?)null : up.Value * Matrix4x4.TRS(t.localPosition, t.localRotation, t.localScale);
            }
            return Of;
        }

        // ------------------------------------------------------------------------------------------ hands (0.2.2)

        static bool IsPalm(Transform t) => t.name == "Base HumanLPalm" || t.name == "Base HumanRPalm";

        /// <summary>The palm `t` is or hangs under, else null.</summary>
        internal static Transform PalmOf(Transform t)
        {
            for (; t != null; t = t.parent) if (IsPalm(t)) return t;
            return null;
        }

        /// <summary>
        /// Where a marker's objects go: the anchor itself, or for a hand bone a stand-in under the bone above the wrist that
        /// follows the hand bone (moved every frame in LateUpdate), so nothing new lands under the palm.
        /// </summary>
        static Transform HandSafe(Set set, Transform anchor, Transform marker)
        {
            var palm = PalmOf(anchor);
            if (palm == null || palm.parent == null) return anchor;
            var home = palm.parent;
            var stand = new GameObject("Physics_Hand " + anchor.name).transform;
            stand.SetParent(home, false);
            Follow(stand, anchor);
            set.Made.Add(stand.gameObject);
            set.Stand.Add(stand);
            set.StandFor.Add(anchor);
            var names = new List<string>();
            for (int c = 0; c < marker.childCount; c++) names.Add(marker.GetChild(c).name);
            PhysicsPlugin.Log.LogWarning($"[{set.Key}] {names.Count} physics object(s) on hand bone {anchor.name} hung under {home.name} instead, following the hand " +
                                         $"(EFT's hand poser takes everything under the palm for a finger): {string.Join(", ", names)}");
            return stand;
        }

        /// <summary>The stand-in at the hand bone's place, turn and size.</summary>
        static void Follow(Transform stand, Transform bone)
        {
            stand.SetPositionAndRotation(bone.position, bone.rotation);
            var s = bone.lossyScale;
            var p = stand.parent != null ? stand.parent.lossyScale : Vector3.one;
            stand.localScale = new Vector3(p.x != 0f ? s.x / p.x : 1f, p.y != 0f ? s.y / p.y : 1f, p.z != 0f ? s.z / p.z : 1f);
        }

        // ------------------------------------------------------------------------------------------ simulation

        // 0.2.11: a throw (a destroyed anchor or capsule end) no longer repeats every frame: a set that
        // throws 10 times is no longer stepped, a rig whose own frame work throws 10 times turns itself off, each with one line
        int _errors;
        float _lastError;   // CCC 1.0.8: when the last throw was
        bool _wasPaused;    // CCC 1.0.8
        EFT.Player _owner;  // CCC 1.0.14: who wears the rig, looked up every 2 s until found
        float _ownerLook;

        bool BotOff()
        {
            if ((object)_owner != null && _owner == null) _owner = null;
            if (_owner == null && Time.unscaledTime >= _ownerLook) { _ownerLook = Time.unscaledTime + 2f; _owner = GetComponentInParent<EFT.Player>(); }
            return _owner != null && !Detail.BotAllowed(_owner);
        }

        void LateUpdate()
        {
            try { Tick(); }
            catch (Exception e)
            {
                // CCC 1.0.8: the count starts again after 30 s without a throw, so a few throws over a long session no longer
                // turn the rig off for good
                if (_errors > 0 && Time.unscaledTime - _lastError > 30f) _errors = 0;
                _lastError = Time.unscaledTime;
                if (++_errors == 1) PhysicsPlugin.Log.LogWarning($"{name}: physics frame failed: {e.GetType().Name}: {e.Message}");
                if (_errors >= 10)
                {
                    PhysicsPlugin.Log.LogWarning($"{name}: physics frame failed 10 times, this rig is off");
                    // CCC 1.0.8: its bones left at rest, not bent where the last frame left them
                    foreach (var set in _sets.Values) { try { set.Sim.Rest(); } catch (Exception) { } }
                    enabled = false;
                }
            }
        }

        static bool Gone(SkinnedMeshRenderer r) => r == null;   // CCC 1.0.8

        // CCC 0.4.7: a few seconds after a piece is set up, one log line on whether it is drawn and where its bones are
        readonly List<(SkinnedMeshRenderer smr, float at)> _probe = new List<(SkinnedMeshRenderer, float)>();

        void Probe()
        {
            for (int i = _probe.Count - 1; i >= 0; i--)
            {
                var (smr, at) = _probe[i];
                if (smr != null && Time.unscaledTime < at) continue;
                _probe.RemoveAt(i);
                if (smr == null) continue;
                var bs = smr.bones;
                int nan = 0, none = 0;
                foreach (var b in bs)
                {
                    if (b == null) { none++; continue; }
                    var p = b.position;
                    if (float.IsNaN(p.x) || float.IsNaN(p.y) || float.IsNaN(p.z) || float.IsInfinity(p.x)) nan++;
                }
                var root = smr.rootBone;
                var first = bs.Length > 0 ? bs[0] : null;
                PhysicsPlugin.Log.LogInfo($"{smr.name}: 3 s after set-up: active {smr.gameObject.activeInHierarchy}, enabled {smr.enabled}, forced off {smr.forceRenderingOff}, " +
                                           $"visible {smr.isVisible}, shadows {smr.shadowCastingMode}, bounds {smr.bounds.center} size {smr.bounds.size}, " +
                                           $"root {(root != null ? root.name + " " + root.position : "none")}, first bone {(first != null ? first.name + " " + first.position : "none")}, " +
                                           $"{nan} of {bs.Length} bone(s) NaN, {none} missing, body at {transform.position}");
            }
        }

        void Tick()
        {
            if (_probe.Count > 0) Probe();
            List<Component> dead = null;
            foreach (var s in _skins.Keys) if (s == null) (dead ??= new List<Component>()).Add(s);
            if (dead != null)
            {
                foreach (var s in dead) { string k = _skins[s]; _skins.Remove(s); Release(k); }
                // CCC 1.0.8: destroyed renderers leave the sets that are kept (they were looked at every frame for good)
                foreach (var set in _sets.Values) set.Renderers.RemoveAll(Gone);
            }
            if (_sets.Count == 0) return;
            foreach (var set in _sets.Values)
                for (int i = 0; i < set.Stand.Count; i++)
                    if (set.Stand[i] != null && set.StandFor[i] != null) Follow(set.Stand[i], set.StandFor[i]);

            bool on = PhysicsPlugin.On.Value && !CccApi.MasterOff && !PreviewHold.On && !BotOff();   // CCC 1.0.14: bots rest while Bots is off   // CCC 1.0.9: master switch   // 0.4.12: at rest while face previews are made
            if (!on)
            {
                if (_wasOn) foreach (var set in _sets.Values) { set.Sim.Rest(); set.Parked = false; }
                _wasOn = false;
                return;
            }
            _wasOn = true;

            Vector3 root = transform.position;
            // CCC 1.0.8: paused, no move is handed on (it piled up and whipped the chains on going on); the first frame after
            // a pause starts each set again from where its bones are shown, standing still
            bool paused = CccApi.Paused;
            Vector3 move = _haveRoot && !paused ? root - _lastRoot : Vector3.zero;
            bool jump = move.sqrMagnitude > 4f;
            _lastRoot = root;
            _haveRoot = true;
            if (_wasPaused && !paused) foreach (var set in _sets.Values) set.Sim.Reseat();
            _wasPaused = paused;

            float dt = paused ? 0f : Mathf.Min(Time.deltaTime, 0.1f);   // paused: the chains hold where they are
            _accum += dt * PhysicsSim.Rate;
            int steps = Mathf.Clamp((int)_accum, 0, 3);
            _accum = Mathf.Min(_accum - steps, 1f);

            Hair(dt);
            var settings = PhysicsPlugin.CurrentSettings();
            if (Time.unscaledTime >= _camCheck)
            {
                _camCheck = Time.unscaledTime + 0.5f;
                _near = Near(root, PhysicsPlugin.MaxDistance.Value);
            }
            bool skull = PhysicsPlugin.HairOutOfHead.Value;
            bool herSeen = false;
            if (RetargetCompat.Ready())
            {
                if (Time.unscaledTime >= _retCheck || _retStamp != RetargetCompat.Stamp)
                {
                    _retCheck = Time.unscaledTime + 0.5f;
                    _retStamp = RetargetCompat.Stamp;
                    var b = Body;
                    int g = RetargetCompat.Generation(b);
                    if (g != _retGen || (g >= 0 && _ret == null) || _retStamp != _retSeenStamp)
                    {
                        _retGen = g;
                        _retSeenStamp = _retStamp;
                        _ret = g >= 0 ? RetargetCompat.BodyRenderers(b) : null;
                    }
                }
                if (_ret != null) foreach (var r in _ret) if (r != null && r.isVisible) { herSeen = true; break; }
            }
            foreach (var set in _sets.Values)
            {
                bool seen = herSeen;
                if (!seen) foreach (var r in set.Renderers) if (r != null && r.isVisible) { seen = true; break; }
                set.Sim.HeadOn = skull;
                if (set.Errors >= 10) continue;
                // 0.2.11: unseen or far, a set is snapped to rest once and then left: its bones are at rest under their body
                // bones and follow them; before, the snap ran every frame. Seen and near again,
                // its first step snaps once more, so it starts from the pose it is shown in.
                bool away = !seen || !_near;
                if (away && set.Parked) continue;
                try
                {
                    set.Sim.Step(steps, move, jump || away || set.Parked || !set.Sim.Settled, settings, _accum);
                    set.Parked = away;
                }
                catch (Exception e)
                {
                    if (++set.Errors == 1) PhysicsPlugin.Log.LogWarning($"{name}: physics set {set.Key} failed: {e.GetType().Name}: {e.Message}");
                    if (set.Errors == 10)
                    {
                        PhysicsPlugin.Log.LogWarning($"{name}: physics set {set.Key} failed 10 times, no longer stepped");
                        try { set.Sim.Rest(); } catch (Exception) { }   // CCC 1.0.8: its bones left at rest, not bent
                    }
                }
            }
        }

        float _camCheck;
        bool _near = true;
        static Camera[] _cams = new Camera[8];
        // 0.2.8: Retarged's renderers on this body, refreshed on its Changed event, a generation change, or every half second
        Renderer[] _ret;
        int _retGen = int.MinValue, _retStamp = -1, _retSeenStamp = -1;
        float _retCheck;

        /// <summary>
        /// 0.2.6: whether a camera that draws this character's layers is within `maxD`. The Character screen's and Fem
        /// Reshape's preview character stands under the menu's UI, far from the scene's main camera, and is drawn by a camera
        /// of its own: measured from the main camera alone, it was always too far and its bones never swung. A character no
        /// enabled camera draws (one rendered by hand) counts as near; with no camera at all, near as before.
        /// </summary>
        bool Near(Vector3 root, float maxD)
        {
            int layers = 0;
            foreach (var set in _sets.Values)
                foreach (var r in set.Renderers) if (r != null) layers |= 1 << r.gameObject.layer;
            if (_ret != null) foreach (var r in _ret) if (r != null) layers |= 1 << r.gameObject.layer;   // 0.2.8
            float d2 = maxD * maxD;
            bool drawn = false;
            int nc = Camera.allCamerasCount;   // 0.2.11: into a buffer, not a new array each time
            if (_cams.Length < nc) _cams = new Camera[nc + 4];
            nc = Camera.GetAllCameras(_cams);
            for (int ci = 0; ci < nc; ci++)
            {
                var c = _cams[ci];
                if (c == null || (c.cullingMask & layers) == 0) continue;
                drawn = true;
                if ((c.transform.position - root).sqrMagnitude < d2) return true;
            }
            if (drawn) return false;
            var main = Camera.main;
            return layers != 0 || main == null || (main.transform.position - root).sqrMagnitude < d2;
        }

        /// <summary>0.2.5: how much the head's physics bones are held now, eased towards what the setting and the gear want.</summary>
        void Hair(float dt)
        {
            bool any = false;
            foreach (var set in _sets.Values) if (set.Hair.Count > 0) { any = true; break; }
            if (!any) return;
            string mode = PhysicsPlugin.HairMode.Value;
            if (Time.unscaledTime >= _gearCheck)   // 0.2.6b: under Swings too, for the hat shell
            {
                _gearCheck = Time.unscaledTime + 0.25f;
                if (_body == null) FindBody();
                bool was = _gearOn;
                _gearOn = HeadGear.Worn(_body, PhysicsPlugin.HairFaceCovers.Value);
                if (!_told || was != _gearOn)
                {
                    _told = true;
                    if (PhysicsPlugin.LogBuild.Value)
                        PhysicsPlugin.Log.LogInfo($"{name}: head gear {(_gearOn ? "worn" : "none")} ({HeadGear.Slots(_body)}); hair {mode}");
                }
            }
            float want = mode == "Swings" || !_gearOn ? 0f : mode == "Still" ? 1f : PhysicsPlugin.HairHold.Value;
            _hold = Mathf.MoveTowards(_hold, want, dt * 4f);
            foreach (var set in _sets.Values)
            {
                set.Sim.HatOn = _gearOn;   // 0.2.6b: hair above the brim doesn't swing out through the gear
                foreach (int i in set.Hair) set.Sim.Parts[i].Hold = _hold;
            }
        }

        /// <summary>0.2.5: the game's PlayerBody this rig's skeleton belongs to, or null.</summary>
        internal Component Body => _body != null ? _body : FindBody();

        // 0.2.11: while no PlayerBody is found it is looked for again after 3 s, not on every ask
        float _bodyRetry;
        Component FindBody()
        {
            if (Time.unscaledTime < _bodyRetry) return null;
            _body = HeadGear.BodyOf(transform);
            if (_body == null) _bodyRetry = Time.unscaledTime + 3f;
            return _body;
        }

        /// <summary>0.2.5: one line on what this rig swings, for the settings tab.</summary>
        internal string Status()
        {
            int bones = 0, hair = 0;
            foreach (var set in _sets.Values)
            {
                foreach (var p in set.Sim.Parts) if (p.Sim) bones++;
                hair += set.Hair.Count;
            }
            string head = hair == 0 ? "none hang from the head"
                : $"{hair} hang from the head; head gear {(_gearOn ? "worn" : "none")}, held {_hold * 100f:0}%";
            return $"{bones} physics point(s) in {_sets.Count} set(s), {head}";
        }

        void OnEnable() => All.Add(this);

        void OnDisable() => All.Remove(this);

        void OnDestroy()
        {
            foreach (var set in _sets.Values)
            {
                foreach (var go in set.Made) if (go != null) Destroy(go);
                foreach (var t in set.Skin.Values) SlotOf.Remove(t);
            }
            _sets.Clear();
            _skins.Clear();
        }
    }
}
