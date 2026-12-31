// The physics bones' simulation, shared by the game plugin (spt_mod/CharacterPhysics, compiled from this file) and the
// EFT Tools Physics Preview in the editor, so the preview swings exactly as the game does. Plain UnityEngine only.
//
// A Verlet particle chain (as in the common DynamicBone): a particle per DB bone plus an end particle for a swinging
// bone without DB children. A particle swings when the bone it hangs from swings ("swing" / "spring" in the source;
// "fixed" bones and bones hanging straight off an EFT bone are pinned at rest). Per step: inertia, damping and gravity,
// pull back to rest (elasticity), a maximum distance from rest (stiffness), a cone around the rest direction (the
// source's swing limit), a one-way limit where the source gives one (0.1.6), the body capsules (never pushed further out than at rest), the bone length, and the source's
// links (a rope: never further apart than at rest). Then each swinging bone with one child is turned so the child
// points at its particle.
// 0.2.0: a chain may bring its own settings (PhysBone.sim). Each then scales with its global one (global / default), so
// the config sliders still work on it; a chain without them uses the globals as they are, as before.
// The source's other per-bone numbers (p[0..4], limit_k) are not used.
// 0.2.3: the capsule push is capped at each particle's clearance to that capsule in the bind pose (MeasureBind), not at its
// rest place's distance this frame. A coat hung from the pelvis lost its push whenever a leg moved into the coat's rest
// place (Infiltrator: the thigh 20-35 deg forward put the panels 5-6 cm into the leg). Pairs not measured keep the
// old cap.
// 0.2.4: frames without a step (above 60 fps) show the swinging bones where they were against the body at the last step,
// not where they were in the world: before, they jumped back and forth every frame while walking (Minhee, at
// 120 fps). A call's move is kept until a step uses it, and several steps in one frame follow the body there.
// 0.2.6: particles given a skull (KeepOutOfHead) never come closer to its centre than they are at rest: hair swings out and
// sideways but not into the head (RE4 Ada / Ashley under a beanie). No source has a skull collider.
// 0.2.6b: the hat hold before the skull (it pulled hair back in), the shown (blended) place kept out too, and under head
// gear the hair above the brim stays within 1.2 cm of its rest distance (no swinging out through the hat).
// 0.2.6d: under head gear the hair above the brim stays within 1.2 cm of its rest place (it slid along under the hat
// and poked out of a beanie's sides), and hair hanging below the brim stays below it.
// 0.2.6e: so does the first point below the brim of a strand coming out from under the hat (its segment swept through).
// 0.2.7: body capsules: push and length to the parent solved together (a few rounds), and again after the links; a point
// that has crossed a capsule's axis goes back out the side it came from. Before, the length kept right after the push and
// the links pulled coat points back into the legs (Infiltrator: up to 108 mm inside the thigh).
using System;
using System.Collections.Generic;
using UnityEngine;

namespace CharacterPhysics
{
    public class PhysicsSim
    {
        public const float Rate = 60f;

        public struct Settings
        {
            public float Damping, Elasticity, Stiffness, Inertia, Gravity;
            public bool Colliders;

            /// <summary>The game plugin's config defaults.</summary>
            public static Settings Default => new Settings
            {
                Damping = 0.15f, Elasticity = 0.08f, Stiffness = 0.2f, Inertia = 0.6f, Gravity = 2.0f, Colliders = true,
            };
        }

        public const float DefaultConeDegrees = 25f;

        public class Particle
        {
            public Transform T;            // the DB bone, null for an end particle
            public Transform Owner;        // end particle: the bone it hangs from
            public Vector3 TipLocal;       // end particle: its place in Owner
            public int Parent = -1;        // -1: pinned to its own rest place
            public Vector3 RestPos;
            public Quaternion RestRot;
            public bool Sim, Rotates;
            public int Children;
            public float Cone, Radius, Pull = 1f;
            public bool Hinged;            // the bone it hangs from has a one-way limit
            public Vector3 FreeLocal, FreeW;
            public float FreeMax, BackMax;
            public Vector3 P, PP, Target;
            public float[] Own;            // its chain's own settings (PhysBone.sim), else null
            public float Damp, El, St, Inert, Grav;
            public float[] Bind;           // per capsule: distance from the capsule's axis in the bind pose (NaN: not measured)
            // 0.2.4: rest place at the last step and at this step; where it is shown; the pinned particle its chain hangs from
            // (itself when pinned) and, pinned, its turn at the last step and at this step; swinging, its place against its
            // parent in that pinned particle's turn at the step before the last and at the last step
            public Vector3 Last, Now, D;
            public int Root;
            public Quaternion LastRot = Quaternion.identity, NowRot = Quaternion.identity;
            internal Quaternion TargetRot;
            public Vector3 LPrev, LLast;
            // 0.2.5: the EFT bone its chain hangs from; how much it is held to its rest place against its parent each step
            // (0 = swings freely, 1 = follows the body as without physics), set by the caller (hair under head gear)
            public Transform Anchor;
            public float Hold;
            // 0.2.6: kept at least this far from the skull's centre (its distance there at rest); 0 = not kept out
            public float HeadMin;
        }

        // 0.2.6: the skull: its centre is HeadReach metres from the head bone along HeadDir (in the head bone's space)
        public Transform HeadBone;
        public Vector3 HeadDir;
        public float HeadReach;
        public bool HeadOn = true;

        /// <summary>
        /// 0.2.6: keep the given swinging particles out of the skull: each at least as far from its centre as it is now (call
        /// right after the chains are built, while they are at rest). The centre is `reach` metres from `head` along `dirLocal`
        /// (in head's space). Returns how many particles are kept out.
        /// </summary>
        public int KeepOutOfHead(Transform head, Vector3 dirLocal, float reach, IEnumerable<int> which)
        {
            if (head == null || dirLocal.sqrMagnitude < 1e-10f) return 0;
            HeadBone = head;
            HeadDir = dirLocal.normalized;
            HeadReach = reach;
            RestPose();   // a later renderer may bring the head: the bones may have swung since they were built
            Vector3 c = HeadCentre();
            int n = 0;
            foreach (int i in which)
            {
                var p = Parts[i];
                if (!p.Sim) continue;
                Vector3 x = p.T != null ? p.T.position : p.Owner.TransformPoint(p.TipLocal);
                p.HeadMin = (x - c).magnitude;
                n++;
            }
            return n;
        }

        public Vector3 HeadCentre() => HeadBone.position + HeadBone.TransformDirection(HeadDir) * HeadReach;

        // 0.2.6b / 0.2.6d: while head gear is worn (set by the rig), the particles whose rest place is above the brim (higher
        // than HatBrim below the skull centre, along the head's up) stay within HatSlack of their rest place: hair under a
        // hat moves a little but not out through it; hair below the brim swings as before, below the brim
        public bool HatOn;
        public float HatSlack = 0.012f, HatBrim = 0.03f;

        /// <summary>
        /// 0.2.6 / 0.2.6b / 0.2.6d: x kept out of the skull (no closer to its centre than at rest); under head gear, hair whose
        /// rest place is above the brim, or whose parent's is, kept within HatSlack of its rest place (it neither swings out
        /// through the hat nor slides along under it), and hair hanging below the brim kept below it (it swings out under the brim, not up
        /// through the hat). Then `len` from its parent again; three times, as the length pulls it back a little.
        /// </summary>
        Vector3 SkullFit(Particle p, Vector3 x, Vector3 parent, float len, Vector3 rest, Vector3 parentRest, Vector3 hc, Vector3 up)
        {
            // 0.2.6e: the first point below the brim of a strand that comes out from under the hat is held too: free, its
            // straight segment turned about the root under the hat and swept out through the hat's side (Ashley, beanie)
            bool shell = HatOn && (Vector3.Dot(rest - hc, up) > -HatBrim || Vector3.Dot(parentRest - hc, up) > -HatBrim);
            for (int it = 0; it < 3; it++)
            {
                Vector3 o = x - hc;
                float r = o.magnitude;
                if (r < 1e-6f) break;
                Vector3 y, d = x - rest;
                float h = Vector3.Dot(o, up);
                if (r < p.HeadMin) y = hc + o * (p.HeadMin / r);
                else if (shell && d.sqrMagnitude > HatSlack * HatSlack) y = rest + d * (HatSlack / d.magnitude);
                else if (HatOn && !shell && h > -HatBrim) y = x - up * (h + HatBrim);
                else break;
                Vector3 dir = y - parent;
                float m = dir.magnitude;
                x = m > 1e-6f ? parent + dir * (len / m) : y;
            }
            return x;
        }

        public struct Capsule { public Transform A, B; public float R; }
        public struct Rope { public int A, B; public float Len; }

        public readonly List<Particle> Parts = new List<Particle>();
        public readonly List<Capsule> Caps = new List<Capsule>();
        public readonly List<Rope> Ropes = new List<Rope>();
        public readonly Dictionary<string, int> Index = new Dictionary<string, int>();
        public bool Settled;
        Vector3 _pending;   // 0.2.4: the root's move since the last step

        // 1.82.6: each capsule's ends read once per Step (they don't move within one: the sim writes DB bones only after its
        // steps, in Turn), with a bounding sphere (centre, half length + radius) for a quick miss; before, every particle
        // read both ends of every capsule in every collision round
        Vector3[] _ca, _cb, _cm;
        float[] _cReach;
        bool[] _cOk;
        // 1.82.6: each pinned particle's turn read once per Show
        Quaternion[] _rootRot;
        int[] _rootSeen;
        int _showStamp;

        void ReadCaps()
        {
            int n = Caps.Count;
            if (_ca == null || _ca.Length != n) { _ca = new Vector3[n]; _cb = new Vector3[n]; _cm = new Vector3[n]; _cReach = new float[n]; _cOk = new bool[n]; }
            for (int i = 0; i < n; i++)
            {
                var c = Caps[i];
                _cOk[i] = c.A != null && c.B != null;
                if (!_cOk[i]) continue;
                Vector3 a = c.A.position, b = c.B.position;
                _ca[i] = a; _cb[i] = b; _cm[i] = (a + b) * 0.5f;
                _cReach[i] = (b - a).magnitude * 0.5f + c.R;
            }
        }

        readonly Dictionary<string, PhysBone> _byName = new Dictionary<string, PhysBone>();
        readonly Dictionary<string, float> _radius = new Dictionary<string, float>();
        readonly Dictionary<string, Transform[]> _ends = new Dictionary<string, Transform[]>();
        readonly float _defaultCone;

        public IEnumerable<string> CapsuleEnds => _ends.Keys;
        public IEnumerable<string> RadiusKeys => _radius.Keys;
        public int CapsulesWithEnds => _ends.Count;

        // "_end": a leaf an FBX exporter may add; EFT Tools leaves them out of the game's tree too
        public static bool IsDb(string n) => n.StartsWith("DB_", StringComparison.Ordinal) && !n.EndsWith("_end", StringComparison.OrdinalIgnoreCase);
        public static bool IsCollider(string n) => n.StartsWith("DBC_", StringComparison.Ordinal);
        public static bool IsShape(string n) => n.StartsWith("DBS_", StringComparison.Ordinal);
        static string CapsuleName(string end) => end.EndsWith("_a") || end.EndsWith("_b") ? end.Substring(0, end.Length - 2) : end;

        /// <param name="defaultConeDegrees">swing limit for bones whose source gives none</param>
        public PhysicsSim(PhysicsData data, float defaultConeDegrees)
        {
            _defaultCone = defaultConeDegrees;
            if (data.bones != null) foreach (var b in data.bones) if (b?.name != null) _byName[b.name] = b;
            if (data.colliders != null) foreach (var c in data.colliders) if (c?.name != null) _radius[c.name] = c.radius;
            if (data.shapes != null) foreach (var c in data.shapes) if (c?.name != null) _radius[c.name] = c.radius;
        }

        // ------------------------------------------------------------------------------------------ building

        /// <summary>
        /// A top DB bone (hanging straight off EFT bone `anchor`) and the DB bones under it, at their rest place now.
        /// `made` is called for every DB bone before its children are read (the game plugin adds its renderer slot there).
        /// </summary>
        public void AddChain(Transform db, Transform anchor, Action<Transform, Transform> made = null) => Register(db, -1, anchor, made);

        /// <summary>
        /// After Finish: each swinging particle's distance from each capsule's axis in the bind pose, which then caps the
        /// push instead of the rest place's distance this frame. `bindOf` gives a transform's matrix in the bind pose (null
        /// when it can't tell), in a space `scale` times world size; a capsule whose two ends share a parent measures its
        /// own scale. A pair already measured is kept. Returns how many pairs were measured.
        /// </summary>
        public int MeasureBind(Func<Transform, Matrix4x4?> bindOf, float scale)
        {
            int n = 0;
            for (int ci = 0; ci < Caps.Count; ci++)
            {
                var c = Caps[ci];
                var ma = bindOf(c.A);
                var mb = bindOf(c.B);
                if (ma == null || mb == null) continue;
                Vector3 a = ma.Value.GetColumn(3), b = mb.Value.GetColumn(3);
                float s = scale, bl = (b - a).magnitude;
                if (c.A.parent == c.B.parent && bl > 1e-3f) s = (c.B.position - c.A.position).magnitude / bl;
                foreach (var p in Parts)
                {
                    if (!p.Sim || (p.Bind != null && !float.IsNaN(p.Bind[ci]))) continue;
                    var m = bindOf(p.T != null ? p.T : p.Owner);
                    if (m == null) continue;
                    Vector3 x = p.T != null ? (Vector3)m.Value.GetColumn(3) : m.Value.MultiplyPoint3x4(p.TipLocal);
                    if (p.Bind == null) { p.Bind = new float[Caps.Count]; for (int k = 0; k < p.Bind.Length; k++) p.Bind[k] = float.NaN; }
                    p.Bind[ci] = (x - Closest(x, a, b)).magnitude * s;
                    n++;
                }
            }
            return n;
        }

        /// <summary>Swinging particles x capsules: the pairs MeasureBind could measure.</summary>
        public int BindPairs
        {
            get { int n = 0; foreach (var p in Parts) if (p.Sim) n++; return n * Caps.Count; }
        }

        static Vector3 Closest(Vector3 x, Vector3 a, Vector3 b)
        {
            Vector3 ab = b - a;
            float t = ab.sqrMagnitude > 1e-10f ? Mathf.Clamp01(Vector3.Dot(x - a, ab) / ab.sqrMagnitude) : 0f;
            return a + ab * t;
        }

        /// <summary>A collider capsule end (DBC_..._a / _b).</summary>
        public void AddColliderEnd(Transform t)
        {
            string k = CapsuleName(t.name);
            if (!_ends.TryGetValue(k, out var e)) _ends[k] = e = new Transform[2];
            e[t.name.EndsWith("_b") ? 1 : 0] = t;
        }

        /// <summary>After every chain and collider end: the capsules, the links and the child counts.</summary>
        public void Finish(PhysicsData data)
        {
            foreach (var kv in _ends)
                if (kv.Value[0] != null && kv.Value[1] != null && _radius.TryGetValue(kv.Key, out var r))
                    Caps.Add(new Capsule { A = kv.Value[0], B = kv.Value[1], R = r });
            if (data.links != null)
                foreach (var l in data.links)
                    if (l != null && l.a != null && l.b != null && Index.TryGetValue(l.a, out var a) && Index.TryGetValue(l.b, out var b))
                        Ropes.Add(new Rope { A = a, B = b, Len = (Parts[a].T.position - Parts[b].T.position).magnitude });
            foreach (var p in Parts) if (p.Parent >= 0) Parts[p.Parent].Children++;
            for (int i = 0; i < Parts.Count; i++) Parts[i].Root = Parts[i].Sim ? Parts[Parts[i].Parent].Root : i;   // parents come first
        }

        void Register(Transform t, int parent, Transform anchor, Action<Transform, Transform> made)
        {
            _byName.TryGetValue(t.name, out var bone);
            var par = parent >= 0 ? Parts[parent] : null;
            var p = new Particle
            {
                T = t, Parent = parent, RestPos = t.localPosition, RestRot = t.localRotation, Anchor = anchor,
                Rotates = bone == null || bone.mode != "fixed",
                Pull = bone != null && bone.mode == "spring" ? 3f : 1f,
                Own = OwnSettings(bone),
            };
            p.Sim = par != null && par.Rotates;
            if (par != null) p.Cone = par.Cone;   // replaced below by the swing limit of the bone it hangs from
            int idx = Parts.Count;
            Parts.Add(p);
            Index[t.name] = idx;
            made?.Invoke(t, anchor);

            int childCount = t.childCount;
            var kids = new List<Transform>(childCount);
            for (int i = 0; i < childCount; i++) kids.Add(t.GetChild(i));
            float own = 0f;
            Transform farEnd = null;
            foreach (var k in kids)
                if (IsShape(k.name) && _radius.TryGetValue(CapsuleName(k.name), out var r))
                {
                    own = Mathf.Max(own, r);
                    if (k.name.EndsWith("_b")) farEnd = k;
                }
            p.Radius = own;

            float cone = ConeOf(bone);
            bool hasDbChild = false;
            foreach (var k in kids)
                if (IsDb(k.name))
                {
                    hasDbChild = true;
                    int ci = Parts.Count;
                    Register(k, idx, anchor, made);
                    SetLimit(Parts[ci], cone, bone);
                }

            if (!hasDbChild && p.Rotates)
            {
                // an end particle, so a swinging last bone can turn: at its own capsule's far end, else a few cm
                // further along the line from the bone it hangs from
                Vector3 tip;
                if (farEnd != null && farEnd.localPosition.magnitude > 0.01f) tip = farEnd.localPosition;
                else
                {
                    var from = t.parent != null ? t.parent.position : t.position - t.up;
                    var dir = t.position - from;
                    float len = Mathf.Max(dir.magnitude * 0.5f, 0.04f);
                    tip = t.InverseTransformDirection(dir.sqrMagnitude > 1e-8f ? dir.normalized : -Vector3.up) * len;
                }
                var end = new Particle { Owner = t, TipLocal = tip, Parent = idx, Sim = true, Radius = own, Pull = p.Pull, Own = p.Own, Anchor = anchor };
                SetLimit(end, cone, bone);
                Parts.Add(end);
            }
        }

        static float[] OwnSettings(PhysBone b) => b?.sim != null && b.sim.Length >= 5 ? b.sim : null;

        /// <summary>A chain's own value scaled by how far the global one is from its default; the global one when it has none.</summary>
        static float Effective(float[] own, int i, float global, float def)
        {
            if (own == null || own[i] < 0f) return global;
            return own[i] * (def > 0f ? global / def : 1f);
        }

        void SetEffective(Settings s)
        {
            var d = Settings.Default;
            foreach (var p in Parts)
            {
                p.Damp = Mathf.Clamp01(Effective(p.Own, 0, s.Damping, d.Damping));
                p.El = Mathf.Clamp01(Effective(p.Own, 1, s.Elasticity, d.Elasticity));
                p.St = Mathf.Clamp01(Effective(p.Own, 2, s.Stiffness, d.Stiffness));
                p.Inert = Mathf.Clamp01(Effective(p.Own, 3, s.Inertia, d.Inertia));
                p.Grav = Effective(p.Own, 4, s.Gravity, d.Gravity);
            }
        }

        static void SetLimit(Particle c, float cone, PhysBone b)
        {
            c.Cone = cone;
            if (b?.hinge == null || b.hinge.Length < 5) return;
            c.Hinged = true;
            c.FreeLocal = new Vector3(b.hinge[0], b.hinge[1], b.hinge[2]);
            c.FreeMax = b.hinge[3];
            c.BackMax = b.hinge[4];
        }

        float ConeOf(PhysBone b)
        {
            float lim = 0f;
            if (b?.limit != null) foreach (var v in b.limit) lim = Mathf.Max(lim, Mathf.Abs(v));
            return lim > 1e-4f ? lim : _defaultCone * Mathf.Deg2Rad;
        }

        // ------------------------------------------------------------------------------------------ simulation

        /// <summary>Every DB bone back at its rest place.</summary>
        public void Rest()
        {
            RestPose();
            Settled = false;
        }

        // CCC 1.0.8: asked for by Reseat, done by the next Step; the alpha the bones were last shown with
        bool _reseat;
        float _shownAlpha = 1f;

        /// <summary>
        /// CCC 1.0.8: after a pause (calls with no steps and no move while the body may have moved or turned), the next Step
        /// first starts the sim again from where the bones are shown then, standing still, so nothing visibly changes and the
        /// chains don't whip from their old places.
        /// </summary>
        public void Reseat() => _reseat = true;

        // the bones at rest without forgetting the swing (Step's first move; before 0.1.3 it was Rest, which cleared
        // Settled, so every other frame snapped back to rest and nothing visibly swung)
        void RestPose()
        {
            foreach (var p in Parts)
                if (p.T != null) { p.T.localPosition = p.RestPos; p.T.localRotation = p.RestRot; }
        }

        /// <summary>
        /// `steps` steps of 1/Rate s. `move`: how far the character's root moved since the last call (its share
        /// `Inertia` is simply carried along). `reset`: snap to rest (first frame, teleport).
        /// 0.2.4: the bones are shown against the body, `alpha` (the part of the next step the clock is into, 0..1) of
        /// the way from the step before the last to the last step, so a call with no step (a frame shorter than 1/Rate s)
        /// still moves them smoothly. Before, such a call left them where they were in the world while the body moved on,
        /// so above 60 fps they jumped back and forth every frame while walking. A call's move is kept for the next step,
        /// and the steps of one call follow the body from where it was at the last step to where it is now.
        /// </summary>
        public void Step(int steps, Vector3 move, bool reset, Settings s, float alpha = 1f)
        {
            var parts = Parts;
            // rest pose first: the animated body gives every particle's rest place this frame
            RestPose();
            foreach (var p in parts)
            {
                p.Target = p.T != null ? p.T.position : p.Owner.TransformPoint(p.TipLocal);
                if (p.Hinged) p.FreeW = parts[p.Parent].T.TransformDirection(p.FreeLocal);
            }
            // CCC 1.0.8: a move of more than 2 m kept from calls without a step is a teleport too, as one in a single call is
            if (!reset && (_pending + move).sqrMagnitude > 4f) reset = true;
            if (reset)
            {
                foreach (var p in parts)
                {
                    p.P = p.PP = p.Last = p.Now = p.D = p.Target;
                    if (!p.Sim) p.LastRot = p.NowRot = p.T.rotation;
                }
                Keep();
                foreach (var p in parts) p.LPrev = p.LLast;
                _pending = Vector3.zero;
                _reseat = false;
                Settled = true;
                return;
            }
            if (_reseat)
            {
                // CCC 1.0.8: each swinging particle where it is shown now (the same blend as last shown), standing still;
                // pinned ones at their rest place now
                _reseat = false;
                Place(_shownAlpha);
                foreach (var p in parts)
                {
                    p.Last = p.Now = p.Target;
                    if (!p.Sim) { p.P = p.PP = p.Target; p.LastRot = p.NowRot = p.T.rotation; }
                    else p.P = p.PP = p.D;
                }
                Keep();
                foreach (var p in parts) p.LPrev = p.LLast;
                _pending = Vector3.zero;
            }

            _pending += move;
            if (steps <= 0) { Show(alpha); return; }

            SetEffective(s);
            bool cols = s.Colliders;
            bool skull = HeadOn && HeadBone != null;
            Vector3 stepMove = _pending / steps;
            _pending = Vector3.zero;
            if (cols && Caps.Count > 0) ReadCaps();

            // 0.2.6: the skull centre this frame (the head bone is where the animation put it)
            Vector3 hc = skull ? HeadCentre() : Vector3.zero;
            Vector3 up = skull ? HeadBone.TransformDirection(HeadDir).normalized : Vector3.up;
            // Only Show writes the bones. All substeps interpolate toward the same animated rotation.
            foreach (var p in parts)
                if (!p.Sim) p.TargetRot = p.T.rotation;
            for (int k = 0; k < steps; k++)
            {
                float f = (k + 1f) / steps;
                foreach (var p in parts)
                {
                    p.Now = steps == 1 ? p.Target : Vector3.Lerp(p.Last, p.Target, f);
                    if (!p.Sim) p.NowRot = steps == 1 ? p.TargetRot : Quaternion.Slerp(p.LastRot, p.TargetRot, f);
                }
                foreach (var p in parts)
                {
                    if (!p.Sim) { p.P = p.PP = p.Now; continue; }
                    Vector3 carry = stepMove * p.Inert;
                    Vector3 v = p.P - p.PP;
                    p.PP = p.P + carry;
                    p.P += v * (1f - p.Damp) + Vector3.down * (p.Grav / (Rate * Rate)) + carry;
                }
                foreach (var p in parts)
                {
                    if (!p.Sim) continue;
                    var par = parts[p.Parent];
                    Vector3 restVec = p.Now - par.Now;
                    float len = restVec.magnitude;
                    if (len < 1e-5f) { p.P = par.P; continue; }
                    Vector3 restPos = par.P + restVec;
                    p.P += (restPos - p.P) * Mathf.Clamp01(p.El * p.Pull);
                    float maxD = len * (1f - p.St) * 2f;
                    Vector3 d = p.P - restPos;
                    if (d.sqrMagnitude > maxD * maxD) p.P = restPos + d.normalized * maxD;

                    Vector3 dir = p.P - par.P;
                    if (Vector3.Angle(restVec, dir) * Mathf.Deg2Rad > p.Cone)
                        dir = Vector3.RotateTowards(restVec, dir, p.Cone, 0f);
                    if (p.Hinged) dir = OneWay(dir, restVec, p);
                    p.P = par.P + dir;
                    p.P = Collide(p, p.P, par.P, len, restPos, cols);
                    if (p.Hold > 0f)
                    {
                        // 0.2.5: held towards its rest place against its parent, and its swing taken out by as much
                        // (0.2.6b: before the skull, which the hold could pull it back into)
                        float h = Mathf.Clamp01(p.Hold);
                        p.P = Vector3.Lerp(p.P, par.P + restVec, h);
                        p.PP = Vector3.Lerp(p.PP, p.P, h);
                    }
                    // 0.2.6: out of the skull (never closer to its centre than at rest); 0.2.6b: not out through a hat
                    if (skull && p.HeadMin > 0f) p.P = SkullFit(p, p.P, par.P, len, p.Now, par.Now, hc, up);
                }
                foreach (var r in Ropes)
                {
                    var a = parts[r.A];
                    var b = parts[r.B];
                    Vector3 d = b.P - a.P;
                    float m = d.magnitude;
                    if (m <= r.Len || m < 1e-6f || (!a.Sim && !b.Sim)) continue;
                    Vector3 fix = d * ((m - r.Len) / m);
                    if (a.Sim && b.Sim) { a.P += fix * 0.5f; b.P -= fix * 0.5f; }
                    else if (a.Sim) a.P += fix;
                    else b.P -= fix;
                }
                // 0.2.7: the links moved points back into the body: out again, at the length from the parent (parents first)
                if (cols && Caps.Count > 0 && Ropes.Count > 0)
                    foreach (var p in parts)
                    {
                        if (!p.Sim) continue;
                        var par = parts[p.Parent];
                        float len = (p.Now - par.Now).magnitude;
                        if (len < 1e-5f) continue;
                        p.P = Collide(p, p.P, par.P, len, par.P + (p.Now - par.Now), true);
                        if (skull && p.HeadMin > 0f) p.P = SkullFit(p, p.P, par.P, len, p.Now, par.Now, hc, up);
                    }
                foreach (var p in parts) p.LPrev = p.LLast;
                Keep();
            }

            foreach (var p in parts)
            {
                p.Last = p.Target;
                if (!p.Sim) p.LastRot = p.TargetRot;
            }
            Show(alpha);
        }

        /// <summary>0.2.4: after a step, each swinging particle's place against its parent, in its pinned particle's turn.</summary>
        void Keep()
        {
            foreach (var p in Parts)
                if (p.Sim) p.LLast = Quaternion.Inverse(Parts[p.Root].NowRot) * (p.P - Parts[p.Parent].P);
        }

        /// <summary>
        /// 0.2.4: every swinging particle shown against its parent, turned with the pinned bone its chain hangs from, `alpha`
        /// of the way from its place at the step before the last to the last step; then the bones are turned to them.
        /// </summary>
        void Show(float alpha)
        {
            Place(alpha);
            Turn();
        }

        // CCC 1.0.8: Show's shown places without the bones turned to them (Step's reseat needs them alone)
        void Place(float alpha)
        {
            alpha = Mathf.Clamp01(alpha);
            _shownAlpha = alpha;
            bool skull = HeadOn && HeadBone != null;
            Vector3 hc = skull ? HeadCentre() : Vector3.zero;
            Vector3 up = skull ? HeadBone.TransformDirection(HeadDir).normalized : Vector3.up;
            if (_rootRot == null || _rootRot.Length != Parts.Count) { _rootRot = new Quaternion[Parts.Count]; _rootSeen = new int[Parts.Count]; }
            if (++_showStamp == 0) _showStamp = 1;
            foreach (var p in Parts)
            {
                if (!p.Sim) { p.D = p.Target; continue; }
                int ri = p.Root;
                if (_rootSeen[ri] != _showStamp) { _rootRot[ri] = Parts[ri].T.rotation; _rootSeen[ri] = _showStamp; }
                Vector3 off = _rootRot[ri] * Vector3.Lerp(p.LPrev, p.LLast, alpha);
                p.D = Parts[p.Parent].D + off;
                // 0.2.6b: the shown place too, where the head is now (the blend between two steps could cut through the
                // skull when the head turns fast), at the same length from its parent
                if (skull && p.HeadMin > 0f)
                    p.D = SkullFit(p, p.D, Parts[p.Parent].D, off.magnitude, p.Target, Parts[p.Parent].Target, hc, up);
            }
        }

        // turn the bones to the shown places: parents come before their children in the list
        void Turn()
        {
            var parts = Parts;
            for (int i = 0; i < parts.Count; i++)
            {
                var p = parts[i];
                if (p.Parent < 0) continue;
                var par = parts[p.Parent];
                if (par.T != null && par.Rotates && par.Children == 1)
                {
                    Vector3 now = (p.T != null ? p.T.position : p.Owner.TransformPoint(p.TipLocal)) - par.T.position;
                    Vector3 want = p.D - par.D;
                    if (now.sqrMagnitude > 1e-10f && want.sqrMagnitude > 1e-10f)
                        par.T.rotation = Quaternion.FromToRotation(now, want) * par.T.rotation;
                }
                if (p.T != null && p.Sim) p.T.position = p.D;
            }
        }

        /// <summary>
        /// The source's one-sided limit: the turn towards the free side, seen in the plane of the rest direction and the
        /// free side, stays within -BackMax .. FreeMax of rest. Sideways swing is left to the cone. Measured from the rest
        /// direction, not added up along the chain.
        /// </summary>
        static Vector3 OneWay(Vector3 dir, Vector3 rest, Particle p)
        {
            Vector3 r = rest.normalized;
            Vector3 f = p.FreeW - r * Vector3.Dot(p.FreeW, r);
            if (f.sqrMagnitude < 1e-6f) return dir;
            f.Normalize();
            float x = Vector3.Dot(dir, r), y = Vector3.Dot(dir, f);
            float a = Mathf.Atan2(y, x), c = Mathf.Clamp(a, -p.BackMax, p.FreeMax);
            if (c == a) return dir;
            float m = Mathf.Sqrt(x * x + y * y);
            return dir + r * (m * Mathf.Cos(c) - x) + f * (m * Mathf.Sin(c) - y);
        }

        /// <summary>
        /// 0.2.7: x out of every body capsule and `len` from its parent, a few rounds of both (the length alone pulled a
        /// pushed point back in); `from` (where it was at the last step) picks the side for a point that crossed an axis.
        /// </summary>
        Vector3 Collide(Particle p, Vector3 x, Vector3 parent, float len, Vector3 restPos, bool cols)
        {
            for (int it = 0; it < 4; it++)
            {
                bool moved = false;
                if (cols)
                    for (int ci = 0; ci < Caps.Count; ci++)
                        moved |= Push(ref x, ci, p.Radius, p.Now, p.Bind != null ? p.Bind[ci] : float.NaN, p.PP);
                Vector3 dir = x - parent;
                float m = dir.magnitude;
                x = m > 1e-6f ? parent + dir * (len / m) : restPos;
                if (!moved) break;
            }
            return x;
        }

        /// <summary>
        /// Push p out of the capsule, but never further out than it is in the bind pose (`bind`): many dangle bones sit
        /// inside a body capsule at rest (backpack, thigh pouches), and a full push held them off their rest for good
        /// (Reece: 115 mm, measured in the Blender port of this code). Without a bind clearance (NaN), as before 0.2.3:
        /// never further out than its rest place is this frame.
        /// </summary>
        bool Push(ref Vector3 p, int ci, float pr, Vector3 rest, float bind, Vector3 from)
        {
            if (!_cOk[ci]) return false;
            // 1.82.6: further from the centre than half the length plus both radii: further than R + pr from the axis
            float reach = _cReach[ci] + pr;
            if ((p - _cm[ci]).sqrMagnitude > reach * reach) return false;
            Vector3 a = _ca[ci], b = _cb[ci];
            Vector3 q = Closest(p, a, b), d = p - q;
            float cap = float.IsNaN(bind) ? (rest - Closest(rest, a, b)).magnitude : bind;
            float r = Mathf.Min(Caps[ci].R + pr, cap), m = d.magnitude;
            if (m >= r) return false;
            // 0.2.7: inside, and on the other side of the axis from where it was: out the side it came in from
            Vector3 f = from - Closest(from, a, b);
            if (f.sqrMagnitude > 1e-10f && Vector3.Dot(f, d) < 0f) { d = f; m = f.magnitude; }
            if (m <= 1e-6f) return false;
            p = q + d * (r / m);
            return true;
        }
    }
}
