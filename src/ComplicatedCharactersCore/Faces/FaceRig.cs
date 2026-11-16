// One per head renderer that carries face data (on the Skin's own object). After the game skinned it (ApplySkin), every
// FB slot points at the head bone; the rig gives each face bone a child of that head bone and points the slot at it.
// Each frame (after the animation) it picks a state from the wearer, cross-fades between clips and sets the children's
// local rotation and position. At rest (identity) the head looks exactly as without the plugin.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using EFT;
using UnityEngine;
using UnityEngine.Rendering;

namespace ComplicatedCharactersCore.Faces
{
    [DefaultExecutionOrder(31000)]
    public class FaceRig : MonoBehaviour
    {
        public static readonly HashSet<FaceRig> All = new HashSet<FaceRig>();
        internal static long Ticks;
        internal static int Samples;

        FaceData _data;
        SkinnedMeshRenderer _smr;
        Transform[] _made;               // per face bone (FaceData.Bones), the child under the head bone
        Transform[] _orig;               // per slot, what the game had put there
        int[] _slot, _slotBone;
        Quaternion[] _rot;
        Vector3[] _pos;

        Player _player;
        Player.FirearmController _fc;
        bool _dead;
        float _painUntil, _fireUntil;

        FaceClip _cur;
        string _curState;
        float _curT, _fade = 1f;
        int _pick;
        // 0.1.6: a cross-fade starts from the pose last shown (a snapshot), not from the old clip played on: a state change
        // during a fade (a sprint switching on and off within 0.2 s) jumped back to the old clip alone and popped
        Quaternion[] _fromRot;
        Vector3[] _fromPos;
        bool _shown;
        // 0.1.6: sprint is followed with a hold (EFT clears Physical.Sprinting on jumps, slopes, stamina, bots' movers)
        bool _run;
        float _sprintEdge = -1f;
        internal int Switches, SprintFlips;
        bool _lastRaw;

        // 0.2.0 Faces menu
        public string Face => _data?.Header?.source ?? name;

        internal SkinnedMeshRenderer Smr => _smr;
        internal static FaceClip NoneClipShared => NoneClip;

        /// <summary>The head bone the face bones hang from.</summary>
        internal Transform HeadBone
        {
            get
            {
                if (_made != null) foreach (var t in _made) if (t != null) return t.parent;
                return null;
            }
        }
        public FaceData Data => _data;
        public string ShownState => _curState;
        public string ShownClip => _cur?.Info.name;
        public bool OwnOrMenu => _player == null || _player.IsYourPlayer;
        int _choiceGen = -1, _previewGen = -1;

        public void Attach(SkinnedMeshRenderer smr, FaceData data)
        {
            Release();
            // CCC 1.0.8: a set-up that fails part way is undone whole, so no half-built rig is left for LateUpdate
            try { Build(smr, data); }
            catch (Exception)
            {
                try { Release(); } catch (Exception e2) { FacesPlugin.Log.LogWarning($"{name}: face set-up not undone: {e2.Message}"); }
                throw;
            }
        }

        void Build(SkinnedMeshRenderer smr, FaceData data)
        {
            _data = data;
            _smr = smr;
            var arr = smr.bones;
            var made = new Dictionary<string, Transform>();
            var at = new Dictionary<string, int>();
            for (int k = 0; k < data.Bones.Length; k++) if (data.Bones[k] != null) at[data.Bones[k]] = k;   // CCC 1.0.8: no bone without a name
            _made = new Transform[data.Bones.Length];
            // CCC 0.4.7: the bones that push the skin up into glasses and goggles, and those of the mouth, jaw and nose that push it
            // through a mask or gaiter
            _calm = new bool[data.Bones.Length];
            _mouth = new bool[data.Bones.Length];
            _lid = new bool[data.Bones.Length];
            for (int k = 0; k < data.Bones.Length; k++)
            {
                string lb = (data.Bones[k] ?? "").ToLowerInvariant();   // CCC 1.0.8: a bone without a name
                _calm[k] = lb.Contains("cheek") || lb.Contains("squint") || lb.Contains("periorbital") || lb.Contains("nasolabial")
                           || lb.Contains("levator") || lb.Contains("lid_bot") || lb.Contains("lash_bot") || lb.Contains("lidbot") || lb.Contains("lowerlid");
                _lid[k] = lb.Contains("lid") || lb.Contains("lash");
                _mouth[k] = !_calm[k] && (lb.Contains("lip") || lb.Contains("mouth") || lb.Contains("jaw") || lb.Contains("chin")
                                          || lb.Contains("nose") || lb.Contains("nostril") || lb.Contains("sneer"));
            }
            var h = data.Header;
            var slots = new List<int>();
            var sb = new List<int>();
            // CCC 1.0.8: a header without slot bones, or a slot without a bone name, sets up no slot instead of throwing
            for (int k = 0; h.slotBone != null && k < h.slotIndex.Length && k < h.slotBone.Length; k++)
            {
                int i = h.slotIndex[k];
                if (i < 0 || i >= arr.Length || arr[i] == null || h.slotBone[k] == null || !at.TryGetValue(h.slotBone[k], out int b)) continue;
                if (_made[b] == null)
                {
                    var go = new GameObject(h.slotBone[k]);
                    go.transform.SetParent(arr[i], false);
                    _made[b] = go.transform;
                }
                slots.Add(i);
                sb.Add(b);
            }
            _slot = slots.ToArray();
            _slotBone = sb.ToArray();
            _orig = new Transform[_slot.Length];
            for (int k = 0; k < _slot.Length; k++)
            {
                _orig[k] = arr[_slot[k]];
                arr[_slot[k]] = _made[_slotBone[k]];
            }
            smr.bones = arr;
            int n = data.Bones.Length;
            _restOn = FacesPlugin.RestBlend.Value;   // CCC 1.0.8: kept, so a mesh swapped in later is read the same way
            _restMesh = smr.sharedMesh;
            if (_restOn) _restP = RestPoints(smr.sharedMesh, data, out _restNote);
            else { _restP = null; _restNote = "blends about the head's origin (the old blend, set in Faces - Debug)"; }
            _rot = new Quaternion[n];
            _pos = new Vector3[n];
            _fromRot = new Quaternion[n]; _fromPos = new Vector3[n];
            _player = GetComponentInParent<Player>();
            Hook();
            _cur = null; _curState = null; _fade = 1f; _shown = false; _run = false; _sprintEdge = -1f;
            if (data.Shapes != null)
            {
                _sw = new float[data.Shapes.Names.Length];
                _fromSw = new float[_sw.Length];
                _shapeTargets = null;
            }
            else _sw = _fromSw = null;
            All.Add(this);
            if (FacesPlugin.LogBuild.Value)
                FacesPlugin.Log.LogInfo($"{name}: {_slot.Length} face slot(s), {n} face bone(s), {data.Clips.Count} clip(s), {data.HasPivot?.Count(x => x) ?? 0} eyeball(s) kept on their centre{(data.PivotNote.Length > 0 ? " (" + data.PivotNote.Trim().TrimEnd(';') + ")" : "")}, " +
                                        $"wearer {(_player != null ? _player.ProfileId ?? _player.name : "none (idle only)")}; {data.BlinkNote}" +
                                        (data.ShapeNote.Length > 0 ? "; " + data.ShapeNote : "") + "; " + _restNote);
        }

        // ---- CCC 1.0.7: blends about each face bone's own rest point ----
        // A clip's position holds the bone's whole move, its turn about the head's origin included, so blending turn and position
        // apart cut across the arc: mid-blink the eyelids stood up to 16 mm off the eye (Calisto's talk clip, measured offline).
        // Each bone is now blended about the point it moves, the weighted centre of its own vertices in the mesh (the same space
        // as the clips' positions): its turn is blended as before and that point travels straight between the two poses.
        Vector3[] _restP;
        string _restNote = "";
        bool _restOn;                    // CCC 1.0.8: the rest-point blend as set when the head was set up
        Mesh _restMesh;                  // CCC 1.0.8: the head mesh _restP was read from
        static readonly Dictionary<(Mesh, FaceData), Vector3[]> RestCache = new Dictionary<(Mesh, FaceData), Vector3[]>();

        Vector3[] RestPoints(Mesh mesh, FaceData data, out string note)
        {
            note = "blends about the head's origin (no mesh)";
            if (mesh == null) return null;
            if (RestCache.TryGetValue((mesh, data), out var have))
            {
                note = have != null ? "blends about each bone's rest point" : "blends about the head's origin";
                return have;
            }
            if (RestCache.Count >= 64)   // reshaped copies of a head come and go: forget those gone
                foreach (var key in RestCache.Keys.ToList()) if (key.Item1 == null) RestCache.Remove(key);
            Vector3[] r = null;
            try
            {
                var m = RetargetProto.MeshRead.Readable(mesh, "Faces " + name);
                if (m == null) note = "blends about the head's origin (mesh not readable)";
                else
                {
                    var bind = m.bindposes;
                    var verts = m.vertices;
                    var per = m.GetBonesPerVertex();
                    var bw = m.GetAllBoneWeights();
                    int n = data.Bones.Length;
                    var slotBone = new Dictionary<int, int>();
                    for (int k = 0; k < _slot.Length; k++) slotBone[_slot[k]] = _slotBone[k];
                    var sum = new Vector3[n];
                    var wsum = new float[n];
                    for (int v = 0, at = 0; v < verts.Length && v < per.Length; v++)
                    {
                        int c = per[v];
                        for (int i = 0; i < c && at + i < bw.Length; i++)
                        {
                            var w = bw[at + i];
                            if (w.weight <= 0f || w.boneIndex >= bind.Length || !slotBone.TryGetValue(w.boneIndex, out int b)) continue;
                            sum[b] += w.weight * bind[w.boneIndex].MultiplyPoint3x4(verts[v]);
                            wsum[b] += w.weight;
                        }
                        at += c;
                    }
                    r = new Vector3[n];
                    int found = 0;
                    for (int b = 0; b < n; b++) if (wsum[b] > 1e-4f) { r[b] = sum[b] / wsum[b]; found++; }
                    note = $"blends about each bone's rest point ({found} of {n} from the mesh, the rest about the head's origin)";
                    if (found == 0) r = null;
                }
            }
            catch (Exception e) { r = null; note = "blends about the head's origin (rest points not read: " + e.Message + ")"; }
            RestCache[(mesh, data)] = r;
            return r;
        }

        /// <summary>A pose blended toward another by t: the turn as before (Nlerp), the bone's rest point straight between.</summary>
        static void BlendAbout(Vector3 r, ref Quaternion q, ref Vector3 p, Quaternion qb, Vector3 pb, float t)
        {
            if (Quaternion.Dot(q, qb) < 0) qb = new Quaternion(-qb.x, -qb.y, -qb.z, -qb.w);
            var q2 = Nlerp(q, qb, t);
            p = Vector3.LerpUnclamped(q * r + p, qb * r + pb, t) - q2 * r;
            q = q2;
        }

        /// <summary>A pose scaled from rest by t (strength, calm): the turn slerped from rest, the rest point straight from where it rests.</summary>
        static void FromRest(Vector3 r, ref Quaternion q, ref Vector3 p, float t)
        {
            var q2 = Quaternion.Slerp(Quaternion.identity, q, t);
            p = Vector3.LerpUnclamped(r, q * r + p, t) - q2 * r;
            q = q2;
        }

        // the hit and death events by reflection: their argument types are the game's own (renamed between versions)
        static readonly EventInfo HitEvent = typeof(Player).GetEvent("BeingHitAction");
        static readonly EventInfo DeadEvent = typeof(Player).GetEvent("OnPlayerDead");
        Delegate _onHit, _onDead;

        static Delegate Bind(EventInfo ev, Action act)
        {
            var inv = ev.EventHandlerType.GetMethod("Invoke");
            var ps = inv.GetParameters().Select(p => Expression.Parameter(p.ParameterType)).ToArray();
            return Expression.Lambda(ev.EventHandlerType, Expression.Invoke(Expression.Constant(act)), ps).Compile();
        }

        void Hook()
        {
            if (_player == null) return;
            try
            {
                if (HitEvent != null) HitEvent.AddEventHandler(_player, _onHit = Bind(HitEvent, OnHit));
                if (DeadEvent != null) DeadEvent.AddEventHandler(_player, _onDead = Bind(DeadEvent, OnDead));
            }
            catch (Exception e) { FacesPlugin.Log.LogWarning("hit / death events not followed: " + e.Message); }
        }

        void Unhook()
        {
            if (_fc != null) { _fc.OnShot -= OnShot; _fc = null; }
            if (_player == null) return;
            if (_onHit != null) HitEvent.RemoveEventHandler(_player, _onHit);
            if (_onDead != null) DeadEvent.RemoveEventHandler(_player, _onDead);
            _onHit = _onDead = null;
        }

        void OnHit() => _painUntil = Time.time + Duration("pain");
        void OnDead() => _dead = true;
        bool _shot;
        void OnShot() { _shot = true; if (Time.time > _fireUntil - Duration("fire") * 0.5f) _fireUntil = Time.time + Duration("fire"); }

        float Duration(string state) =>
            _data != null && _data.ByState.TryGetValue(state, out var l) && l.Count > 0 ? Mathf.Max(l[0].Length, 0.3f) : 0.5f;

        public void Release()
        {
            Unhook();
            All.Remove(this);
            ShapesToRest();
            _shapeTargets = null; _shapeMeshes = null; _shapeLast = null; _sw = _fromSw = null;   // CCC 1.0.8: with their meshes and last weights
            // CCC 1.0.8: a set-up stopped part way may have slots without their bones or originals yet
            if (_smr != null && _slot != null && _slotBone != null && _orig != null && _made != null)
            {
                var arr = _smr.bones;
                for (int k = 0; k < _slot.Length && k < _orig.Length; k++)
                    if (_slot[k] < arr.Length && arr[_slot[k]] == _made[_slotBone[k]]) arr[_slot[k]] = _orig[k];
                _smr.bones = arr;
            }
            if (_made != null)
                foreach (var t in _made) if (t != null) Destroy(t.gameObject);
            _made = null; _slot = null; _restP = null; _data = null; _smr = null; _player = null;
            // CCC 1.0.8: the pose arrays go too, so LateUpdate never runs on arrays of another set-up
            _slotBone = null; _orig = null; _rot = null; _pos = null; _fromRot = null; _fromPos = null; _restMesh = null;
            // CCC 1.0.8: what was known of the last wearer (death, a hit, a shot, the head bone, the body, its renderers, the gear
            // measured over the face) is not carried to the next one
            _dead = false; _painUntil = 0f; _fireUntil = 0f; _shot = false;
            _headBone = null; _retBody = null; _bodyRenderers = null; _nextBodyLook = 0f;
            _ret = null; _retStamp = -1; _retCheck = 0f;
            _cover.Clear(); _coverRs.Clear(); _calmBits = 0; _calmNext = 0f;
        }

        void OnDestroy() => Release();

        string PickState()
        {
            if (_player == null) return "idle";
            bool run = Sprinting();   // every frame, so its hold times count even while another state shows
            if (_dead || (_player.HealthController != null && !_player.HealthController.IsAlive)) return "death";
            if (Time.time < _painUntil) return "pain";
            var hc = _player.HandsController;
            var fc = hc as Player.FirearmController;
            if (fc != _fc)
            {
                if (_fc != null) _fc.OnShot -= OnShot;
                _fc = fc;
                if (_fc != null) _fc.OnShot += OnShot;
            }
            if (Time.time < _fireUntil) return "fire";
            if (_player.Speaker != null && _player.Speaker.Speaking) return "talk";
            if (fc != null && fc.IsInReloadOperation()) return "reload";
            if (hc != null && hc.IsAiming) return "aim";
            if (run) return "run";
            return "idle";
        }

        // 0.1.6: run starts once the sprint has lasted RunIn seconds and ends once it has been off RunOut seconds, so a
        // sprint that drops for a few frames neither restarts the run clip nor flicks the face to idle and back
        bool Sprinting()
        {
            bool raw = _player.IsSprintEnabled;
            if (raw != _lastRaw) { SprintFlips++; _lastRaw = raw; }
            if (raw == _run) { _sprintEdge = -1f; return _run; }
            if (_sprintEdge < 0f) _sprintEdge = Time.time;
            float hold = _run ? FacesPlugin.RunOut.Value : FacesPlugin.RunIn.Value;
            if (Time.time - _sprintEdge >= hold) { _run = raw; _sprintEdge = -1f; }
            return _run;
        }

        // CCC 0.4.4: "None": a looping clip with no bones, so every face bone rests at the model's own pose and blinks still play
        static readonly FaceClip NoneClip = new FaceClip
        {
            Info = new FaceClipInfo { name = FaceChoices.None, state = "idle", loop = true, rate = 30f, tscale = 1f, frames = 31, bones = Array.Empty<int>() },
            Bones = Array.Empty<int>(), Rot = Array.Empty<Quaternion>(), Pos = Array.Empty<Vector3>(),
        };

        FaceClip Clip(string state)
        {
            // 0.2.0: the clip chosen for this state in the Faces menu, by name (any of the face's clips)
            var chosen = FaceChoices.Get(Face, state);
            if (chosen == FaceChoices.None) return NoneClip;   // CCC 0.4.4
            if (chosen != null)
                foreach (var c in _data.Clips) if (c.Info.name == chosen) return c;
            var own = FaceChoices.Default(_data, state);   // CCC 1.0.6
            if (own != null) return own;
            // 0.3.0: a state with no clips of its own plays what Relaxed (idle) plays, the idle chosen in the menu included
            if (!_data.ByState.TryGetValue(state, out var l) || l.Count == 0) return state != "idle" ? Clip("idle") : null;
            return l[(_pick++ & 0x7fffffff) % l.Count];
        }

        /// <summary>The clip's pose at time t. lid (0.4.0): when given, the eyelid bones play past the clip's own blinks,
        /// straight from the first to the last frame of the blink window t falls in.</summary>
        static void Sample(FaceClip c, float t, Quaternion[] rot, Vector3[] pos, bool[] lid = null)
        {
            for (int k = 0; k < rot.Length; k++) { rot[k] = Quaternion.identity; pos[k] = Vector3.zero; }
            if (c == null) return;
            int nb = c.Bones.Length, nf = c.Info.frames;
            float f = Mathf.Clamp(t * c.Info.rate, 0f, nf - 1);
            int i0 = (int)f, i1 = Mathf.Min(i0 + 1, nf - 1);
            float a = f - i0;
            int o0 = i0 * nb, o1 = i1 * nb;
            int w = -1;
            if (lid != null)
                for (int i = 0; i < c.BlinkFrom.Length; i++)
                    if (f > c.BlinkFrom[i] && f < c.BlinkTo[i]) { w = i; break; }
            int l0 = w >= 0 ? c.BlinkFrom[w] * nb : 0, l1 = w >= 0 ? c.BlinkTo[w] * nb : 0;
            float la = w >= 0 ? (f - c.BlinkFrom[w]) / Mathf.Max(1, c.BlinkTo[w] - c.BlinkFrom[w]) : 0f;
            for (int j = 0; j < nb; j++)
            {
                if (w >= 0 && lid[c.Bones[j]])
                {
                    Quaternion p0 = c.Rot[l0 + j], p1 = c.Rot[l1 + j];
                    if (Quaternion.Dot(p0, p1) < 0) p1 = new Quaternion(-p1.x, -p1.y, -p1.z, -p1.w);
                    rot[c.Bones[j]] = Nlerp(p0, p1, la);
                    pos[c.Bones[j]] = Vector3.LerpUnclamped(c.Pos[l0 + j], c.Pos[l1 + j], la);
                    continue;
                }
                Quaternion q0 = c.Rot[o0 + j], q1 = c.Rot[o1 + j];
                if (Quaternion.Dot(q0, q1) < 0) q1 = new Quaternion(-q1.x, -q1.y, -q1.z, -q1.w);
                int b = c.Bones[j];
                rot[b] = Nlerp(q0, q1, a);
                pos[b] = Vector3.LerpUnclamped(c.Pos[o0 + j], c.Pos[o1 + j], a);
            }
        }

        static Quaternion Nlerp(Quaternion a, Quaternion b, float t)
        {
            var q = new Quaternion(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t, a.w + (b.w - a.w) * t);
            float m = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
            return m > 1e-6f ? new Quaternion(q.x / m, q.y / m, q.z / m, q.w / m) : Quaternion.identity;
        }

        void Rest()
        {
            if (_made == null) return;
            foreach (var t in _made)
                if (t != null) { t.localRotation = Quaternion.identity; t.localPosition = Vector3.zero; }
            ShapesToRest();
            _cur = null; _curState = null; _shown = false;
        }

        // 0.1.6: the pose shown last frame (before the global Strength) becomes the start of a cross-fade
        void Snapshot()
        {
            if (_shown) { Array.Copy(_rot, _fromRot, _rot.Length); Array.Copy(_pos, _fromPos, _pos.Length); if (_sw != null) Array.Copy(_sw, _fromSw, _sw.Length); _fade = 0f; }
            else _fade = 1f;
        }

        bool _wasOn = true;
        float _nextLook;

        Renderer[] _bodyRenderers;
        float _nextBodyLook;

        /// <summary>0.3.0: whether this face is on screen. A head drawn for shadows only, or switched off, while another
        /// mesh is drawn in its place (a retarget drawing the character's own mesh on its own skeleton) counts as seen
        /// when any renderer of the same body is. 0.3.1: the own player's head too, but only while a camera is away
        /// from it (third person, photo and picture cameras): in first person its head is shadows-only by design and
        /// nobody sees its face.</summary>
        bool Seen()
        {
            // CCC 1.0.8: a head drawn for shadows only is "visible" whenever its shadow is drawn: that alone is not seen, it goes
            // on to the checks below (the own head in first person stays not seen there)
            if (_smr.isVisible && _smr.shadowCastingMode != ShadowCastingMode.ShadowsOnly) return true;
            bool stood = _smr.enabled && _smr.shadowCastingMode != ShadowCastingMode.ShadowsOnly;
            if (stood || (_player != null && _player.IsYourPlayer && !CameraAway())) return false;
            if (_bodyRenderers == null || Time.unscaledTime >= _nextBodyLook)
            {
                _nextBodyLook = Time.unscaledTime + 2f;
                // 0.3.1: the whole player (a retarget's own mesh may sit beside PlayerBody), else the body, else the parent
                var body = _player == null ? GetComponentInParent<PlayerBody>() : null;
                var root = _player != null ? ((Component)_player).transform : body != null ? body.transform : (transform.parent != null ? transform.parent : transform);
                _bodyRenderers = root.GetComponentsInChildren<Renderer>(false);
            }
            foreach (var r in _bodyRenderers)
                if (r != null && r != _smr && r.enabled && r.isVisible && r.shadowCastingMode != ShadowCastingMode.ShadowsOnly) return true;
            return RetargetSeen();
        }

        PlayerBody _retBody;
        bool[] _calm, _mouth, _lid;
        int _calmBits;                   // 1: cheeks calmed, 2: mouth, jaw and nose calmed, 4: cheeks under a piece that lies on them
        float _calmNext;
        readonly List<Renderer> _coverRs = new List<Renderer>();
        readonly Dictionary<Renderer, int> _cover = new Dictionary<Renderer, int>();

        /// <summary>
        /// CCC 0.4.7: which face groups a worn piece lies over (1 cheeks, 2 mouth, jaw and nose), measured once per piece. The
        /// face's two eye centres place test points inside the face: one under each eye for the cheeks, one under their middle
        /// for the mouth. A group is covered when a line straight out of the face from its points meets the piece, as drawn
        /// now, within 12 cm: a mask, gaiter or visor lies in front of the face, a helmet's shell or a hood goes round it.
        /// </summary>
        int Covers(Renderer r)
        {
            if (_cover.TryGetValue(r, out int got)) return got;
            if (!FacePoints(out var cheekL, out var cheekR, out var mouth, out var fwd)) return 0;   // no eye centres: not measured
            Vector3[] v = null;
            int[] tris = null;
            Matrix4x4 m = r.transform.localToWorldMatrix;
            try
            {
                if (r is SkinnedMeshRenderer s)
                {
                    var bs = s.bones;
                    if (s.sharedMesh == null || s.rootBone == null || bs.Length == 0 || bs[0] == null) return 0;   // not skinned yet: ask again
                    var baked = new Mesh();
                    s.BakeMesh(baked, false);
                    v = baked.vertices;
                    tris = baked.triangles;
                    Destroy(baked);
                    m = Matrix4x4.TRS(s.transform.position, s.transform.rotation, Vector3.one);
                }
                else if (r.TryGetComponent<MeshFilter>(out var mf) && mf.sharedMesh != null)
                {
                    // read from the GPU when it has no CPU copy
                    v = RetargetProto.MeshRead.Positions(mf.sharedMesh);
                    tris = RetargetProto.MeshRead.Triangles(mf.sharedMesh);
                    if (v == null || tris == null) FacesPlugin.Log.LogWarning($"{name}: {r.name}'s mesh could not be read, not measured");
                }
            }
            catch (Exception e) { if (FacesPlugin.LogBuild.Value) FacesPlugin.Log.LogWarning($"{name}: {r.name} not measured: {e.Message}"); }
            int bits = 0;
            string said = "no mesh read";
            if (v != null && v.Length > 0 && tris != null && tris.Length >= 3)
            {
                for (int i = 0; i < v.Length; i++) v[i] = m.MultiplyPoint3x4(v[i]);
                float dl = Meets(v, tris, cheekL, fwd), dr = Meets(v, tris, cheekR, fwd), dm = Meets(v, tris, mouth, fwd);
                if (dl >= 0f && dr >= 0f) bits |= 1;
                if (dm >= 0f) bits |= 2;
                string D(float d) => d >= 0f ? $"{d * 100f:0.0} cm" : "none";
                said = $"{tris.Length / 3} triangles; in front of the cheeks {D(dl)} / {D(dr)}, of the mouth {D(dm)}";
            }
            if (FacesPlugin.LogBuild.Value) FacesPlugin.Log.LogInfo($"{name}: {r.name} measured over the face: {said}");
            _cover[r] = bits;
            return bits;
        }

        /// <summary>The cheek and mouth test points and the face's forward direction, in the world, from the two eyeball
        /// centres farthest apart (FaceData.Pivot, in the head bone's space). False when the face has fewer than two.</summary>
        bool FacePoints(out Vector3 cheekL, out Vector3 cheekR, out Vector3 mouth, out Vector3 fwd)
        {
            cheekL = cheekR = mouth = fwd = Vector3.zero;
            var piv = _data.Pivot;
            var has = _data.HasPivot;
            if (piv == null || has == null) return false;
            int e1 = -1, e2 = -1;
            float far = 0f;
            for (int i = 0; i < has.Length; i++)
                for (int j = i + 1; j < has.Length; j++)
                    if (has[i] && has[j] && _made[i] != null && _made[j] != null && (piv[i] - piv[j]).sqrMagnitude > far) { far = (piv[i] - piv[j]).sqrMagnitude; e1 = i; e2 = j; }
            if (e1 < 0 || far < 0.02f * 0.02f) return false;
            Transform head = _made[e1].parent, head2 = _made[e2] != null ? _made[e2].parent : null;
            if (head == null || head2 == null) return false;
            Vector3 a = head.TransformPoint(piv[e1]), b = head2.TransformPoint(piv[e2]);
            var lat = a - b;
            float gap = lat.magnitude;
            lat /= gap;
            var up = Vector3.up - Vector3.Dot(Vector3.up, lat) * lat;
            if (up.sqrMagnitude < 1e-4f) return false;
            up.Normalize();
            var mid = (a + b) * 0.5f;
            fwd = mid - head.position;
            fwd -= Vector3.Dot(fwd, up) * up + Vector3.Dot(fwd, lat) * lat;
            if (fwd.sqrMagnitude < 1e-6f) return false;
            fwd.Normalize();
            cheekL = a - up * (0.55f * gap);
            cheekR = b - up * (0.55f * gap);
            mouth = mid - up * (1.15f * gap);
            return true;
        }

        /// <summary>How far along `fwd` from `o` the line first meets the mesh, within 12 cm; -1 when it does not.</summary>
        static float Meets(Vector3[] w, int[] tris, Vector3 o, Vector3 fwd)
        {
            float best = 0.12f;
            bool hit = false;
            for (int i = 0; i + 2 < tris.Length; i += 3)
                if (Ray(o, fwd, w[tris[i]], w[tris[i + 1]], w[tris[i + 2]], out float t) && t < best) { best = t; hit = true; }
            return hit ? best : -1f;
        }

        /// <summary>Where the line from o along d meets triangle abc (either face), at distance t >= 0.</summary>
        static bool Ray(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c, out float t)
        {
            t = 0f;
            Vector3 e1 = b - a, e2 = c - a, pv = Vector3.Cross(d, e2);
            float det = Vector3.Dot(e1, pv);
            if (det > -1e-9f && det < 1e-9f) return false;
            float inv = 1f / det;
            Vector3 tv = o - a;
            float u = Vector3.Dot(tv, pv) * inv;
            if (u < 0f || u > 1f) return false;
            Vector3 qv = Vector3.Cross(tv, e1);
            float v = Vector3.Dot(d, qv) * inv;
            if (v < 0f || u + v > 1f) return false;
            t = Vector3.Dot(e2, qv) * inv;
            return t >= 0f;
        }
        Renderer[] _ret;
        int _retStamp = -1;
        float _retCheck;

        /// <summary>0.4.0 (RF-1): whether a mesh Retarged System draws in place of this body is seen. In menus its rig sits
        /// beside PlayerBody, outside what the body search above finds.</summary>
        bool RetargetSeen()
        {
            if (!RetargetCompat.Ready()) return false;
            if (Time.unscaledTime >= _retCheck || _retStamp != RetargetCompat.Stamp)
            {
                _retCheck = Time.unscaledTime + 0.5f;
                _retStamp = RetargetCompat.Stamp;
                if (_retBody == null) _retBody = GetComponentInParent<PlayerBody>();
                int g = RetargetCompat.Generation(_retBody);
                _ret = g >= 0 ? RetargetCompat.BodyRenderers(_retBody) : null;
            }
            if (_ret != null)
                foreach (var r in _ret) if (r != null && r.enabled && r.isVisible) return true;
            return false;
        }

        // 0.3.1: the cameras drawing this frame, read once per frame for every face
        static Camera[] _cams = new Camera[8];
        static int _camCount, _camFrame = -1;
        Transform _headBone;

        /// <summary>0.3.1: whether a camera draws from more than half a metre from this head (the first-person camera and
        /// a scope's camera sit closer than that).</summary>
        bool CameraAway()
        {
            if (_headBone == null && _made != null)
                foreach (var t in _made) if (t != null) { _headBone = t.parent; break; }
            if (_headBone == null) return false;
            if (_camFrame != Time.frameCount)
            {
                _camFrame = Time.frameCount;
                if (Camera.allCamerasCount > _cams.Length) _cams = new Camera[Camera.allCamerasCount * 2];
                _camCount = Camera.GetAllCameras(_cams);
            }
            var at = _headBone.position;
            int layer = 1 << _smr.gameObject.layer;
            for (int i = 0; i < _camCount; i++)
            {
                var c = _cams[i];
                if (c != null && c.enabled && (c.cullingMask & layer) != 0 && (c.transform.position - at).sqrMagnitude > 0.25f) return true;
            }
            return false;
        }

        /// <summary>0.3.1 test aid: the cameras that count as away from this head now, by name.</summary>
        public string AwayCameras()
        {
            var away = new List<string>();
            if (_smr == null || !CameraAway()) return "";
            int layer = 1 << _smr.gameObject.layer;
            for (int i = 0; i < _camCount; i++)
            {
                var c = _cams[i];
                if (c != null && c.enabled && (c.cullingMask & layer) != 0 && (c.transform.position - _headBone.position).sqrMagnitude > 0.25f) away.Add(c.name);
            }
            return string.Join(",", away);
        }

        void LateUpdate()
        {
            if (_data == null || _made == null || _rot == null) return;   // CCC 1.0.8: _rot too, for a set-up that did not finish
            if (!FacesPlugin.On.Value || CccApi.MasterOff) { if (_wasOn) Rest(); _wasOn = false; return; }   // CCC 1.0.9: master switch too
            _wasOn = true;
            // 0.1.3: the wearer is looked up again until found (a head can be skinned before it is put under its player)
            if (_player == null && Time.time >= _nextLook)
            {
                _nextLook = Time.time + 0.5f;
                _player = GetComponentInParent<Player>();
                if (_player != null) { Hook(); if (FacesPlugin.LogBuild.Value) FacesPlugin.Log.LogInfo($"{name}: wearer {_player.ProfileId ?? _player.name} (found after the set-up)"); }
            }
            // CCC 1.0.14: a bot's face stays at rest (as its head was made, no clips, no blinks) while Bots is off
            if (_player != null && !Detail.BotAllowed(_player)) { if (_shown) Rest(); return; }
            // the own head in first person is drawn for shadows only and can count as not visible; with pictures on it still plays
            bool shown = FacePreview.Shows(this);   // 0.2.0: a face the Faces menu shows plays whatever the camera
            if (_smr == null || (!shown && !Seen() && !FacesPlugin.Pictures.Value && !FacesPlugin.PictureAll.Value)) return;
            if (FacesPlugin.PictureAll.Value && _player != null && _player.IsYourPlayer && AllShot.Add(name)) StartCoroutine(PictureAll());
            var cam = Camera.main;
            if (!shown && cam != null && (cam.transform.position - _smr.transform.position).sqrMagnitude >
                FacesPlugin.MaxDistance.Value * FacesPlugin.MaxDistance.Value) return;

            long t0 = Stopwatch.GetTimestamp();
            // CCC 1.0.8: another mod swapped the head's mesh: its rest points are read again (cached per mesh)
            if (!ReferenceEquals(_smr.sharedMesh, _restMesh))
            {
                _restMesh = _smr.sharedMesh;
                if (_restOn)
                {
                    _restP = RestPoints(_restMesh, _data, out _restNote);
                    if (FacesPlugin.LogBuild.Value) FacesPlugin.Log.LogInfo($"{name}: the head's mesh was swapped ({(_restMesh != null ? _restMesh.name : "none")}): {_restNote}");
                }
            }
            // paused (Fem Reshape's "Pause the pose"): time stands still, the face holds its clip, frame, fade and blink
            bool paused = CccApi.Paused;
            float dt = paused ? 0f : Time.deltaTime;
            string st = paused && _cur != null ? _curState : shown && FacePreview.State != null ? FacePreview.State : PickState();
            // 0.2.0: a new clip choice, or the menu asking for a restart, picks the clip again
            bool again = !paused && (_choiceGen != FaceChoices.Generation || (shown && _previewGen != FacePreview.Generation));
            _choiceGen = FaceChoices.Generation;
            if (shown) _previewGen = FacePreview.Generation;
            if (st != _curState || _cur == null || again)
            {
                if (_curState != null && st != _curState)
                {
                    Switches++;
                    if (FacesPlugin.LogStates.Value)
                        FacesPlugin.Log.LogInfo($"{name}: {_curState} -> {st} at {Time.time:0.00}s (last cross-fade {_fade:0.00} done; sprint flag {(_player != null && _player.IsSprintEnabled)})");
                }
                Snapshot();
                _cur = Clip(st); _curT = 0f;
                _curState = st;
                if (FacesPlugin.Pictures.Value && (_player == null || _player.IsYourPlayer) && st != null && Shot.Add(st)) StartCoroutine(Picture(st));
            }
            else
            {
                _curT += dt;
                // 0.1.4: a shot while the fire clip is past a quarter of its length starts it again with a cross-fade, and a
                // fire state held past the clip's end loops it (it stood on the last frame for as long as shots came)
                if (st == "fire" && ((_shot && _curT > _cur.Length * 0.25f) || _curT > _cur.Length))
                {
                    Snapshot(); _cur = Clip(st); _curT = 0f;
                }
                // 0.2.0: a state forced by the menu (death, a shot) plays again after a short hold, so it can be looked at
                else if (shown && FacePreview.State != null && !_cur.Info.loop && _curT > _cur.Length + 0.6f)
                {
                    Snapshot(); _cur = Clip(st); _curT = 0f;
                }
                else if (_cur.Info.loop && _curT > _cur.Length)
                {
                    // the next clip of the same state (idle / talk variants) with a cross-fade; the same clip runs on
                    // (0.1.6: keeps the time past the end, was set to 0; frame 0 and the last frame are the same pose)
                    var next = Clip(st);
                    if (next != _cur) { Snapshot(); _cur = next; _curT = 0f; }
                    else _curT = _cur.Length > 0f ? _curT % _cur.Length : 0f;
                }
            }
            _shot = false;
            float ft = Mathf.Max(FacesPlugin.Fade.Value, 0.001f);
            _fade = Mathf.Min(1f, _fade + dt / ft);

            bool ownBlinks = FacesPlugin.Blinking.Value != FacesPlugin.BlinkClips;   // 0.4.0
            // the menu's expression tiles: the clip asked for, whole, no fade and no blink, for this one frame (or the
            // Picture every clip test aid's clip, with its blink)
            // CCC 1.0.8: a tile's clip is held only by the face it was taken from (or the shared None clip): another face shown at
            // the same time plays on as without a tile (its bones and shapes do not match that clip's)
            var tileClip = FacePreview.Snap;
            bool tile = shown && tileClip != null && (tileClip == NoneClip || _data.Clips.Contains(tileClip));
            FaceClip snapClip = tile ? FacePreview.Snap : _aidClip;
            float snapT = tile ? FacePreview.SnapT : _aidT;
            bool snap = snapClip != null;
            if (snap) Sample(snapClip, snapT, _rot, _pos);
            else Sample(_cur, _curT, _rot, _pos, ownBlinks ? _data.LidBone : null);
            float ss = snap ? 1f : FacesPlugin.StateStrength(_curState);   // 0.1.6: per state, from rest, inside the fade
            if (ss < 0.999f)
                for (int k = 0; k < _rot.Length; k++) FromRest(_restP != null ? _restP[k] : Vector3.zero, ref _rot[k], ref _pos[k], ss);
            if (_fade < 1f && !snap)
            {
                for (int k = 0; k < _rot.Length; k++)
                {
                    Quaternion q = _fromRot[k];
                    Vector3 p = _fromPos[k];
                    BlendAbout(_restP != null ? _restP[k] : Vector3.zero, ref q, ref p, _rot[k], _pos[k], _fade);
                    _rot[k] = q; _pos[k] = p;
                }
            }
            _shown = true;
            float s = FacesPlugin.Strength.Value;
            float bw = !snap && ownBlinks && FacesPlugin.Blinking.Value == FacesPlugin.BlinkNatural && _data.HasBlink ? Blink(dt, st)
                     : !tile && _aidClip != null && _data.HasBlink ? _aidBlink : 0f;
            // CCC 0.4.7: under glasses or goggles, or a mask or gaiter that lies in front of the face (read twice a second), the
            // cheeks, squint, lip raisers and lower lids move 15 % as far, and the mouth, jaw and nose too when the piece covers
            // them: the gear sits close over them, and a grimace pushed the face through (Minhee's 1_1 goggles, Hourglass mask
            // and gaiter)
            if (Time.unscaledTime >= _calmNext)
            {
                _calmNext = Time.unscaledTime + 0.5f;
                int was = _calmBits;
                _calmBits = 0;
                string why = null;
                if (FacesPlugin.CalmUnderEyewear.Value && _calm != null)
                {
                    var body = ComplicatedCharactersCore.Physics.HeadGear.BodyOf(transform);
                    if (ComplicatedCharactersCore.Physics.HeadGear.WornIn(body, "Eyewear")) { _calmBits |= 1; why = "eyewear"; }
                    ComplicatedCharactersCore.Physics.HeadGear.CoverRenderers(body, _coverRs);
                    foreach (var r in _coverRs)
                    {
                        int bits = Covers(r);
                        if ((bits & 1) != 0) bits |= 4;
                        if ((bits & ~_calmBits) != 0) why = (why != null ? why + " and " : "") + r.name;
                        _calmBits |= bits;
                    }
                }
                if (_calmBits != was && FacesPlugin.LogBuild.Value)
                    FacesPlugin.Log.LogInfo($"{name}: " + (_calmBits == 0 ? "nothing over the face: it moves fully"
                        : $"{why} over the face: {((_calmBits & 1) != 0 ? "cheeks" : "")}{((_calmBits & 3) == 3 ? " and " : "")}{((_calmBits & 2) != 0 ? "mouth, jaw and nose" : "")} {((_calmBits & 6) != 0 ? "held (lower lids calmed)" : "calmed")}"));
            }
            // under a mask or gaiter the face below it is hidden, so what it covers is held still: at 15 % the cheeks and jaw
            // still pushed through the Hourglass gaiter; the lower lids, seen above it, keep 15 %
            float calm = !tile ? 0.15f : 1f;
            bool calmCheeks = (_calmBits & 1) != 0 && calm < 1f, calmMouth = (_calmBits & 2) != 0 && calm < 1f;
            float cheekCalm = (_calmBits & 4) != 0 && calm < 1f ? 0f : calm, mouthCalm = calmMouth ? 0f : calm;
            for (int k = 0; k < _made.Length; k++)
            {
                var t = _made[k];
                if (t == null) continue;
                Quaternion q = _rot[k];
                Vector3 p = _pos[k];
                var rp = _restP != null ? _restP[k] : Vector3.zero;   // CCC 1.0.7
                if (bw > 0f && _data.LidBone[k])
                    // 0.4.0: towards the face's own closed eyelids (a pose, not added on top: a squint closes, never past shut)
                    BlendAbout(rp, ref q, ref p, _data.BlinkRot[k], _data.BlinkPos[k], bw);
                if (s < 0.999f) FromRest(rp, ref q, ref p, s);   // 0.1.1: slerp from rest
                if ((calmCheeks && _calm[k]) || (calmMouth && _mouth[k]))
                    FromRest(rp, ref q, ref p, _mouth[k] ? mouthCalm : _lid[k] ? calm : cheekCalm);
                // an eyeball stays on its centre whatever the blend (strength, fades) did to its turn
                if (_data.HasPivot != null && _data.HasPivot[k]) p = _data.Pivot[k] - q * _data.Pivot[k];
                t.SetLocalPositionAndRotation(p, q);
            }
            if (_sw != null) PlayShapes(snapClip, snapT, ss, s, bw, ownBlinks);
            Ticks += Stopwatch.GetTimestamp() - t0;
            Samples++;
        }

        // ---- CCC 0.4.6 corrective blend shapes ----
        float[] _sw, _fromSw;                                     // per FaceShapes name: the weight (0..1) shown, and at a cross-fade's start
        List<(SkinnedMeshRenderer smr, int[] index)> _shapeTargets;
        Mesh[] _shapeMeshes;             // CCC 1.0.8: per target, the mesh its shape indices were read from
        float[][] _shapeLast;            // CCC 1.0.8: per target and shape, the weight last written (NaN: not written yet)
        int _shapeStamp = -1;
        float _shapeLook;

        /// <summary>CCC 1.0.8: whether a target's mesh was swapped since its shape indices were read.</summary>
        bool ShapeMeshSwapped()
        {
            if (_shapeTargets == null || _shapeMeshes == null) return true;
            for (int k = 0; k < _shapeTargets.Count && k < _shapeMeshes.Length; k++)
            {
                var smr = _shapeTargets[k].smr;
                if (smr != null && !ReferenceEquals(smr.sharedMesh, _shapeMeshes[k])) return true;
            }
            return false;
        }

        /// <summary>The renderers that draw this face: its own, and the meshes a retarget draws in its place.</summary>
        void FindShapeTargets()
        {
            // CCC 1.0.8: also found again at once when a target's mesh was swapped (its shape indices belong to the old mesh)
            if (_shapeTargets != null && _shapeStamp == RetargetCompat.Stamp && Time.unscaledTime < _shapeLook && !ShapeMeshSwapped()) return;
            _shapeStamp = RetargetCompat.Stamp;
            _shapeLook = Time.unscaledTime + 2f;
            var rs = new List<Renderer> { _smr };
            if (_retBody == null) _retBody = GetComponentInParent<PlayerBody>();
            var ret = RetargetCompat.BodyRenderers(_retBody);
            if (ret != null) rs.AddRange(ret);
            int had = _shapeTargets?.Count ?? -1;
            _shapeTargets = _data.Shapes.Targets(rs);
            // CCC 1.0.8: each target's mesh, and its last written weights unknown, so every weight is written once again
            _shapeMeshes = new Mesh[_shapeTargets.Count];
            _shapeLast = new float[_shapeTargets.Count][];
            for (int k = 0; k < _shapeTargets.Count; k++)
            {
                _shapeMeshes[k] = _shapeTargets[k].smr != null ? _shapeTargets[k].smr.sharedMesh : null;
                _shapeLast[k] = new float[_shapeTargets[k].index.Length];
                for (int i = 0; i < _shapeLast[k].Length; i++) _shapeLast[k][i] = float.NaN;
            }
            if (had != _shapeTargets.Count && FacesPlugin.LogBuild.Value)
                FacesPlugin.Log.LogInfo($"{name}: corrective shapes drawn on {_shapeTargets.Count} mesh(es)" +
                                        (_shapeTargets.Count > 0 ? ": " + string.Join(", ", _shapeTargets.Select(x => $"{x.smr.name} ({x.index.Count(i => i >= 0)} of {x.index.Length})")) : ""));
        }

        /// <summary>The shapes as the bones: the clip's weights at its time, the state strength, the cross-fade, the own blink
        /// (to the closed pose's weights, never below the clip's) and the global strength.</summary>
        void PlayShapes(FaceClip snapClip, float snapT, float ss, float s, float bw, bool ownBlinks)
        {
            var sh = _data.Shapes;
            bool snap = snapClip != null;
            if (snap) sh.Sample(snapClip, snapT, _sw, false);
            else sh.Sample(_cur, _curT, _sw, ownBlinks);
            for (int i = 0; i < _sw.Length; i++)
            {
                float w = _sw[i] * ss;
                if (_fade < 1f && !snap) w = Mathf.LerpUnclamped(_fromSw[i], w, _fade);
                _sw[i] = w;
            }
            FindShapeTargets();
            for (int k = 0; k < _shapeTargets.Count; k++)
            {
                var (smr, index) = _shapeTargets[k];
                if (smr == null) continue;
                var last = _shapeLast[k];   // CCC 1.0.8
                for (int i = 0; i < index.Length && i < _sw.Length; i++)
                {
                    if (index[i] < 0) continue;
                    float w = _sw[i];
                    if (bw > 0f && sh.Closed != null && sh.Eye[i]) w = Mathf.Max(w, sh.Closed[i] * bw);
                    float v = w * s * 100f;
                    // CCC 1.0.8: written only when it changed (NaN, not written yet, never equals)
                    if (last[i] == v) continue;
                    smr.SetBlendShapeWeight(index[i], v);
                    last[i] = v;
                }
            }
        }

        void ShapesToRest()
        {
            if (_sw != null) Array.Clear(_sw, 0, _sw.Length);
            if (_shapeTargets == null) return;
            for (int k = 0; k < _shapeTargets.Count; k++)
            {
                var (smr, index) = _shapeTargets[k];
                if (smr == null) continue;
                var last = _shapeLast != null && k < _shapeLast.Length ? _shapeLast[k] : null;   // CCC 1.0.8: rest is the last written weight
                for (int i = 0; i < index.Length; i++)
                    if (index[i] >= 0) { smr.SetBlendShapeWeight(index[i], 0f); if (last != null && i < last.Length) last[i] = 0f; }
            }
        }

        // ---- 0.4.0 own blinks ----
        float _blinkT = -1f, _nextBlink = -1f;
        const float DoubleChance = 0.12f;
        bool _second;
        internal int Blinks;

        /// <summary>The own blink's weight now (0 open, 1 the closed pose): shut in 0.07 s, held 0.04 s, open in 0.18 s, on
        /// average every Average blink gap seconds with the double blinks counted (0.4.1; each gap 0.6 to 1.4 times its share,
        /// at random; one blink in about eight followed by a second 0.38 s later). None while dead.</summary>
        float Blink(float dt, string state)
        {
            // 0.4.1: a cycle is one blink, or two with chance DoubleChance, so the mean gap is (every + 0.38 p) / (1 + p): the
            // gap's scale is set so that this mean is the setting
            float every = Mathf.Max(0.5f, FacesPlugin.BlinkEvery.Value * (1f + DoubleChance) - 0.38f * DoubleChance);
            float now = Time.time;
            if (_nextBlink < 0f || _nextBlink > now + every * 1.5f) _nextBlink = now + UnityEngine.Random.Range(0.2f, 1f) * every;
            if (_blinkT < 0f)
            {
                if (state == "death" || now < _nextBlink) return 0f;
                _blinkT = 0f;
                Blinks++;
                _second = !_second && UnityEngine.Random.value < DoubleChance;
                _nextBlink = _second ? now + 0.38f : now + every * UnityEngine.Random.Range(0.6f, 1.4f);
            }
            else _blinkT += dt;
            float u = _blinkT;
            float w;
            if (u < 0.07f) w = Smooth(u / 0.07f);
            else if (u < 0.11f) w = 1f;
            else if (u < 0.29f) w = 1f - Smooth((u - 0.11f) / 0.18f);
            else { _blinkT = -1f; return 0f; }
            return w;
        }

        static float Smooth(float x) { x = Mathf.Clamp01(x); return x * x * (3f - 2f * x); }

        // 0.1.1 test aid (Debug / Picture each state): the player's own face from the front, once per state. In first person
        // the game draws the own head for shadows only; it is drawn for the picture and set back.
        static readonly HashSet<string> Shot = new HashSet<string>();

        System.Collections.IEnumerator Picture(string state)
        {
            yield return new WaitForSeconds(Mathf.Min(0.6f, Duration(state) * 0.5f));   // into the clip, past the cross-fade
            var drawn = Hidden(out _);   // drawn (so skinned) two frames before the shot, as in PictureAll
            // CCC 1.0.8: the shadows-only drawing is set back however the picture ends (a throw, the rig stopped)
            try
            {
                foreach (var r in drawn) r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                yield return null; yield return null;
                yield return new WaitForEndOfFrame();
                Shoot(state, $"{_cur?.Info.name} at {_curT:0.00}s");
            }
            finally
            {
                foreach (var r in drawn) if (r != null) r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
            }
        }

        // CCC 0.4.6 test aid (Debug / Picture every clip): each clip held at its middle (a one-shot at 45 %, as the menu's
        // tiles), then the rest clip with the blink half and fully closed
        static readonly HashSet<string> AllShot = new HashSet<string>();
        FaceClip _aidClip;
        float _aidT, _aidBlink;
        float _shootSide;

        /// <summary>CCC 1.0.8: the rig was released (unskinned, set up again) while a test aid waited.</summary>
        bool Gone => _made == null || _data == null || _rot == null;

        System.Collections.IEnumerator PictureAll()
        {
            // the camera at the head (first person) for 2 s: the hideout's overview parks the player far away and still, and a
            // still body is not skinned again (every picture showed one pose); then the head settles and the retarget is built
            float near = 0f, waited = 0f;
            while (near < 2f && waited < 180f)
            {
                yield return null;
                waited += Time.unscaledDeltaTime;
                if (Gone) yield break;   // CCC 1.0.8: the rig was released while waiting
                Transform hb = null;
                foreach (var t in _made) if (t != null) { hb = t.parent; break; }
                var main = Camera.main;
                near = hb != null && main != null && (main.transform.position - hb.position).sqrMagnitude < 1f ? near + Time.unscaledDeltaTime : 0f;
            }
            if (near < 2f) { FacesPlugin.Log.LogInfo($"{name}: picture every clip: the camera never came to the head (first person): no pictures"); yield break; }
            // drawn for the whole sequence (each shot waits two frames): a renderer no camera draws is not skinned again, so
            // switching it on for one render only showed the pose of the last frame it was drawn in
            var drawn = Hidden(out _);
            foreach (var r in drawn) r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            try
            {
            var clips = new List<FaceClip>(_data.Clips);
            FacesPlugin.Log.LogInfo($"{name}: picture every clip: {clips.Count} clip(s), blink {(_data.HasBlink ? "yes" : "none")}, shapes {(_data.Shapes != null ? _data.Shapes.Names.Length.ToString() : "none")}");
            int n = 0;
            foreach (var c in clips)
            {
                _aidClip = c;
                _aidT = c.Info.loop ? c.Length * 0.5f : c.Length * 0.45f;
                _aidBlink = 0f;
                yield return null; yield return null;
                yield return new WaitForEndOfFrame();
                if (Gone) yield break;   // CCC 1.0.8
                Shoot($"{++n:00}_{c.Info.state}", $"{c.Info.name} held at {_aidT:0.00}s");
            }
            if (_data.HasBlink)
            {
                FaceClip rest = null;
                foreach (var c in clips) if (c.Info.state == "idle") { rest = c; break; }
                _aidClip = rest ?? NoneClip;
                _aidT = _aidClip.Length * 0.5f;
                foreach (float b in new[] { 0.5f, 1f })
                {
                    _aidBlink = b;
                    yield return null; yield return null;
                    yield return new WaitForEndOfFrame();
                    if (Gone) yield break;   // CCC 1.0.8
                    Shoot(b < 1f ? "blink_half" : "blink_closed", $"{_aidClip.Info.name} with the blink at {b:0.0}, strength {FacesPlugin.Strength.Value:0.00}; {LidGap()}");
                }
                // CCC 1.0.7: the clip whose eyelids rest farthest from the closed ones (a wide-eyed talk clip), half blinked, from
                // the front and from the side: there a blend cutting across the arc stood the lids off the eye
                FaceClip far = null;
                float farAng = -1f;
                var fr = new Quaternion[_rot.Length];
                var fp = new Vector3[_pos.Length];
                foreach (var c in clips)
                {
                    Sample(c, c.Info.loop ? c.Length * 0.5f : c.Length * 0.45f, fr, fp);
                    float a = 0f;
                    for (int k = 0; k < fr.Length; k++) if (_data.LidBone[k]) a = Mathf.Max(a, Quaternion.Angle(fr[k], _data.BlinkRot[k]));
                    if (a > farAng) { farAng = a; far = c; }
                }
                if (far != null)
                {
                    _aidClip = far;
                    _aidT = far.Info.loop ? far.Length * 0.5f : far.Length * 0.45f;
                    _aidBlink = 0.5f;
                    foreach (float side in new[] { 0f, 70f })
                    {
                        _shootSide = side;
                        yield return null; yield return null;
                        yield return new WaitForEndOfFrame();
                        if (Gone) yield break;   // CCC 1.0.8
                        Shoot(side == 0f ? "blink_half_far" : "blink_half_far_side", $"{far.Info.name} (lids {farAng:0.0} degrees from closed) with the blink at 0.5, {_restNote}; {LidGap()}");
                    }
                    _shootSide = 0f;
                }
            }
            }
            finally
            {
                foreach (var r in drawn) if (r != null) r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
                _aidClip = null; _aidBlink = 0f; _shootSide = 0f;
            }
            FacesPlugin.Log.LogInfo($"{name}: picture every clip done");
        }

        /// <summary>The renderers drawn for shadows only that a picture of the face shows: the head and its gear, or the
        /// retarget's meshes on a retargeted body.</summary>
        List<Renderer> Hidden(out bool retargeted)
        {
            if (_retBody == null) _retBody = GetComponentInParent<PlayerBody>();
            var retRs = RetargetCompat.BodyRenderers(_retBody);
            retargeted = retRs != null;
            var drawn = new List<Renderer>(retargeted ? (IEnumerable<Renderer>)retRs : _retBody != null ? _retBody.GetComponentsInChildren<Renderer>(true) : new Renderer[0]);
            if (!retargeted && _smr != null && !drawn.Contains(_smr)) drawn.Add(_smr);
            drawn.RemoveAll(r => r == null || r.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly);
            return drawn;
        }

        void Shoot(string label, string what)
        {
            if (_smr == null) return;
            // in first person the head, its gear and the retarget's meshes are shadows only: drawn for the picture and set
            // back (a retargeted body draws the face with its own meshes: the hidden game head stays hidden)
            var drawn = Hidden(out bool retargeted);
            var go = new GameObject("CODFaces picture");
            var rt = new RenderTexture(768, 768, 24);
            // the retarget draws its meshes for no camera in first person but its own picture camera: this one stands in as that
            var retPic = RetargetProto.RetargetPlugin.PictureCam;
            Texture2D tex = null;   // CCC 1.0.8: freed in the finally, a failed write included
            try
            {
                // the face bones carry no landmark places (each rests on the head bone; clips hold only deltas), so the picture
                // is aimed along the main camera's level forward: in first person that is where the face looks
                Transform headBone = null;
                foreach (var t in _made) if (t != null) { headBone = t.parent; break; }
                var main = Camera.main;
                if (headBone == null || main == null) return;
                // CCC 0.4.6: along the camera's whole forward, pitch included (the first-person camera rides the head, so this
                // faces the face head-on; level, a head looking down was pictured from above)
                var fwd = main.transform.forward;
                var up = main.transform.up;
                // 0.1.5: aimed 6 cm lower (+0.01 m over the head bone, was +0.07) with a wider view (24 degrees, was 20): the
                // 0.1.4 pictures ended at the nose in the talk and pain clips, now they reach the chin
                // CCC 0.4.7: on a retargeted body the face is drawn at her head joint, not at the game's head bone
                var aimAt = headBone.position;
                if (retargeted && _retBody != null)
                {
                    var her = RetargetProto.RetargetApi.HerBone(_retBody, "Base HumanHead");
                    if (her != null) aimAt = her.position;
                }
                var face = aimAt + up * 0.01f + fwd * 0.06f;
                // CCC 1.0.5: face-on at eye height, from the head's own eyes and neck: along the first-person camera the head was
                // pictured from above whenever it looked down, so the lids could not be judged (not on a retargeted body, whose
                // face is drawn at her head joint)
                if (!retargeted && FaceOn(headBone, out var eyeMid, out var eyeFwd, out var eyeUp)) { face = eyeMid; fwd = eyeFwd; up = eyeUp; }
                if (_shootSide != 0f) fwd = Quaternion.AngleAxis(_shootSide, up) * fwd;   // CCC 1.0.7: from the side, to see a lid stand off the eye
                var cam = go.AddComponent<Camera>();
                cam.fieldOfView = 24f;
                cam.nearClipPlane = 0.05f;
                cam.transform.position = face + fwd * 0.75f;
                cam.transform.LookAt(face, up);
                cam.targetTexture = rt;
                foreach (var r in drawn) r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                RetargetProto.RetargetPlugin.PictureCam = cam;
                cam.Render();
                RenderTexture.active = rt;
                tex = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
                tex.Apply();
                string dir = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "CODFaces_pictures");
                System.IO.Directory.CreateDirectory(dir);
                string file = System.IO.Path.Combine(dir, $"{System.DateTime.Now:HHmmss}_{name}_{label}{(retargeted ? "_retarget" : "")}.png");
                System.IO.File.WriteAllBytes(file, ImageConversion.EncodeToPNG(tex));
                FacesPlugin.Log.LogInfo($"picture: {label} ({what}) -> {file}");
            }
            catch (Exception e) { FacesPlugin.Log.LogWarning("picture: " + e.Message); }
            finally
            {
                foreach (var r in drawn) if (r != null) r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly;
                RetargetProto.RetargetPlugin.PictureCam = retPic;
                RenderTexture.active = null;
                if (tex != null) Destroy(tex);
                rt.Release();
                Destroy(rt);
                Destroy(go);
            }
        }

        /// <summary>The face's front from its eyeball centres: across from the two farthest apart, up from the neck to the head
        /// bone, forward square to both and on the eyes' side of the head bone.</summary>
        bool FaceOn(Transform headBone, out Vector3 mid, out Vector3 fwd, out Vector3 up)
        {
            mid = fwd = up = Vector3.zero;
            if (_data.HasPivot == null || headBone.parent == null) return false;
            var cs = new List<Vector3>();
            for (int k = 0; k < _made.Length; k++)
                if (_made[k] != null && _data.HasPivot[k]) cs.Add(_made[k].parent.TransformPoint(_data.Pivot[k]));
            if (cs.Count < 2) return false;
            Vector3 a = cs[0], b = cs[1];
            foreach (var x in cs) foreach (var y in cs) if ((x - y).sqrMagnitude > (a - b).sqrMagnitude) { a = x; b = y; }
            foreach (var x in cs) mid += x;
            mid /= cs.Count;
            var across = (a - b).normalized;
            up = Vector3.ProjectOnPlane(headBone.position - headBone.parent.position, across).normalized;
            fwd = Vector3.Cross(up, across).normalized;
            if (Vector3.Dot(fwd, mid - headBone.position) < 0f) fwd = -fwd;
            return across.sqrMagnitude > 0.5f && up.sqrMagnitude > 0.5f;
        }

        /// <summary>Test aid: how far the lid bones as drawn are from the face's closed pose (mm, degrees), largest of each.</summary>
        string LidGap()
        {
            float dp = 0f, da = 0f;
            for (int k = 0; k < _made.Length; k++)
            {
                if (_made[k] == null || !_data.LidBone[k]) continue;
                dp = Mathf.Max(dp, (_made[k].localPosition - _data.BlinkPos[k]).magnitude);
                da = Mathf.Max(da, Quaternion.Angle(_made[k].localRotation, _data.BlinkRot[k]));
            }
            // CCC 1.0.7: mid-blink, how far the old blend (turn and position apart) would have put each lid bone's rest point
            // from where the blend about that point puts it
            float arc = 0f;
            if (_restP != null && _aidBlink > 0f && _aidBlink < 1f)
                for (int k = 0; k < _made.Length; k++)
                {
                    if (_made[k] == null || !_data.LidBone[k]) continue;
                    Quaternion q = _rot[k]; Vector3 p = _pos[k];
                    Vector3 old = Vector3.LerpUnclamped(p, _data.BlinkPos[k], _aidBlink);
                    BlendAbout(_restP[k], ref q, ref p, _data.BlinkRot[k], _data.BlinkPos[k], _aidBlink);
                    arc = Mathf.Max(arc, (old - p).magnitude);
                }
            return $"lid bones off the closed pose by at most {dp * 1000f:0.00} mm and {da:0.00} degrees" +
                   (arc > 0f ? $"; the old blend would put a lid bone's rest point up to {arc * 1000f:0.00} mm off" : "");
        }

        public string Describe() => $"{name}: state {_curState ?? "-"}, clip {_cur?.Info.name ?? "-"} at {_curT:0.00}s, fade {_fade:0.00}, {Switches} state change(s), {SprintFlips} sprint flag change(s) so far; " +
                                    $"{Blinks} own blink(s), wearer {(_player != null ? (_player.IsYourPlayer ? "own player" : _player.ProfileId) : "none")}, visible {(_smr != null && _smr.isVisible)}, " +
                                    $"shadows {(_smr != null ? _smr.shadowCastingMode.ToString() : "-")}, path {Path()}";

        string Path()
        {
            var sb = new System.Text.StringBuilder(); var t = transform;
            for (int i = 0; i < 5 && t != null; i++, t = t.parent) sb.Insert(0, "/" + t.name);
            return sb.ToString();
        }
    }
}
