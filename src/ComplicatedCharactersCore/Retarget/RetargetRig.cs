// One per retargeted player: the source character's own skeleton and meshes, driven each frame from the matching Base Human bones.
//   bone world rotation = EFT bone now * EFT bone rest^-1 * alignment * source bone rest (rests in the character's frame, +Z forward, +Y up)
// The alignment turns a limb's rest direction and bend plane onto EFT's, so her A-pose follows EFT's arms-forward rest; torso, neck and head
// have none and keep her own posture. Then the root goes where the feet meet the ground and a two-bone solve puts each hand on EFT's:
// her wrist on EFT's palm joint, or (Hands, "Grip by knuckles") her knuckle row on EFT's, and with "Fingers along the game fingers" each finger
// of hers is laid along EFT's by her own lengths. Helper bones the roles name ("follow") turn with their drivers last.
// A character with first-person arms of its own ("<name>_fp" in its bundle) has them as a second skeleton, solved the same way and drawn
// only in the own player's first-person view, in place of the game's hands. Her hand can be scaled to the game's ("Hand size to the game hands").
// Bones of hers the rig does not drive follow the outfit's own physics (DB_<name>) and face (FB_<name>) bones, where the Character Physics and
// COD Faces plugins move them, and her materials take the outfit's values (LookMatch); a bundle built on the conversion draws with the
// conversion's own materials.
// Nothing here writes to an EFT bone: the skeleton and colliders stay the game's. Worn gear is drawn on her by GearFit.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using EFT;
using UnityEngine;
using UnityEngine.Rendering;

namespace RetargetProto
{
    // her physics and face bones follow the outfit's again after Character Physics has swung its own this frame (its LateUpdate runs at 32000)
    [DefaultExecutionOrder(32500)]
    public class RetargetMirrorLate : MonoBehaviour
    {
        public RetargetMirrorLate(System.IntPtr pointer) : base(pointer) { }

        public RetargetRig Rig;
        void LateUpdate() { if (Rig != null) Rig.MirrorLate(); }
    }

    [DefaultExecutionOrder(31000)]
    public partial class RetargetRig : MonoBehaviour
    {
        public RetargetRig(System.IntPtr pointer) : base(pointer) { }

        const string E = "Base Human";

        class Pair
        {
            public Transform S, T;
            public Quaternion Offset;      // EFT bone rest^-1 * alignment * source rest
        }

        // one finger: her three joints and EFT's, root first
        class Finger
        {
            public readonly Transform[] S = new Transform[3], E = new Transform[3];
            public readonly float[] L = new float[3];                 // her segments; L[2] her fingertip past the last joint, 0 when not known
            public readonly Vector3[] ChildLocal = new Vector3[3];    // each joint's segment direction, in that joint's own frame
            public float TipE;                                        // EFT's fingertip past its last joint
            public int Digit;                                         // 0 thumb .. 4 little finger
            public bool Direct;                                       // each joint the one before's own child, so its place can be stretched
            public Vector3 Rest1, Rest2;                              // the second and third joints' own places
            public float Stretch = 1f;                                // the finger's length now, over its own (finger length sizing)
            public float Seg = 1f, Tip = 1f;                          // her segments and fingertip now, over their measured lengths
            public float Live;                                        // its joint spacing to the game's length, as the solve last read it, eased
            public float Start;                                       // where her knuckle lay along the game's finger when last laid, in metres
        }

        class Arm
        {
            public string Side;
            public Transform Upper, Fore, Hand, EPalm;
            public float A, B;
            public Transform[] Twist;
            public Quaternion[] TwistOffset;
            public Quaternion RelRest;     // forearm to hand, as aligned at rest: the hand's roll counts from here
            public Vector3 ForeAxisLocal;
            public bool HasPalm;           // her knuckle row and EFT's are both known
            public Vector3 PalmLocal;      // the middle of her four knuckles, in her hand's frame
            public Transform[] EKnuckles;  // EFT's Digit21, 31, 41, 51
            public readonly List<Finger> Fingers = new List<Finger>();
            public Vector3 PalmAtSolve;    // EFT's palm where the last solve saw it: the first-person camera checks it again
            public float Raw;
            public int Misses;
            public Vector3 HandRest;       // her hand's own scale
            public float HandRatio = 1f;   // the hand scale that makes her index finger as long as the game's, knuckle to fingertip, when she was put on
            public float FingerRatio = 1f; // the same by the index finger's joint spacing alone, her fingertip kept (each finger takes its own)
            public float LiveHand;         // the hand scale as the solve last read it, eased
            public float Size = 1f;        // her hand's scale now, over its own
        }

        class Leg
        {
            public Transform Thigh, Calf, Foot, EFoot, EToe;
            public float A, B;
            public Vector3 HeelLocal, ToeLocal;
        }

        class Follow
        {
            public Transform Bone, Parent, Driver;
            public float Share;
            public Quaternion BoneRest, ParentRest, DriverRest;    // in the character's frame
        }

        // one bone of hers that follows an outfit bone the rig does not drive: a physics bone (rotation) or a face bone (rotation and place)
        class Mirror
        {
            public Transform Her, HerRef, Conv, ConvRef;
            public Quaternion HerRot, ConvRot, HerLocalRot;    // her bone's rest in her ref's frame, the outfit bone's at bind in its anchor's
            public Vector3 HerPos, ConvPos, HerLocalPos;
            public bool Move;
            public bool InPlace;                               // an eyeball: turns about its own place, never moved
            public int Depth;
            public Matrix4x4 HerRest;                          // her bone's rest in her ref's frame, as a matrix
            public Vector3 HerPt, ConvPt;                      // a face bone's own vertices (the middle of them), hers in her bone's frame, the outfit's in its
            public bool HasPt;
        }

        // one skeleton of hers driven from EFT's: the body, or the first-person arms
        class Skel
        {
            public bool Fp;
            public string What => Fp ? "first-person arms" : "body";
            public Transform Root, SkeletonRoot, Pelvis, EPelvis;
            public readonly List<Transform[]> Spine = new List<Transform[]>();   // her bone, her next bone up, the game's two: each segment leans sideways as the game's
            public readonly HashSet<Transform> SpineSet = new HashSet<Transform>();
            public readonly List<Pair> Pairs = new List<Pair>();
            public readonly List<Follow> Follows = new List<Follow>();
            public readonly List<SkinnedMeshRenderer> Own = new List<SkinnedMeshRenderer>();
            public Arm ArmL, ArmR;
            public Leg LegL, LegR;
            public Vector3 PelvisRestS, PelvisRestE;
            public float RootLift;
            public bool LiftSet;
            public float Across, Tall, Hips;
            public readonly Dictionary<Transform, Matrix4x4> Rest = new Dictionary<Transform, Matrix4x4>();     // each bone's rest, in her root's frame
            public readonly Dictionary<string, Transform> Names = new Dictionary<string, Transform>();         // her bones by their own names
            public readonly HashSet<Transform> Driven = new HashSet<Transform>();                              // bones the solve writes
        }

        // EFT's fingertip centres past the last joint, thumb to little finger, measured on its third-person and first-person hands (metres)
        static readonly float[] TipTpL = { 0.0281f, 0.0271f, 0.0266f, 0.0253f, 0.0224f }, TipTpR = { 0.0287f, 0.0276f, 0.0282f, 0.0270f, 0.0221f };
        static readonly float[] TipFpL = { 0.0269f, 0.0245f, 0.0259f, 0.0247f, 0.0212f }, TipFpR = { 0.0263f, 0.0234f, 0.0252f, 0.0234f, 0.0205f };

        public Player Player;             // null for a body with no player: the menu's and the Character screen's
        public PlayerBody Body;
        public bool Ready { get; private set; }
        Camera.CameraCallback _cameraDraw;
        public string Name => Player != null ? Player.name : Body != null ? Body.name : "gone";
        public int Generation { get; private set; }     // goes up whenever gear bones are rebound, for RetargetApi
        public bool Shown { get; private set; } = true;
        public bool LegIk = true;

        PlayerBody _body;
        Skel _tp, _fp;
        Transform _root, _skeletonRoot;
        readonly List<SkinnedMeshRenderer> _own = new List<SkinnedMeshRenderer>();
        readonly List<Renderer> _hide = new List<Renderer>();     // EFT's Head and Body: shadows only, so the game still counts them as visible and keeps animating
        readonly List<Renderer> _feet = new List<Renderer>();
        readonly List<Renderer> _hands = new List<Renderer>();
        readonly List<Mirror> _mirrors = new List<Mirror>();
        int _mirrorSig;
        bool _mirrored;
        public string MirrorWorst = "";
        readonly Dictionary<SkinnedMeshRenderer, Material[]> _herMats = new Dictionary<SkinnedMeshRenderer, Material[]>(), _lookMats = new Dictionary<SkinnedMeshRenderer, Material[]>();
        readonly Dictionary<Material, Material> _lookMade = new Dictionary<Material, Material>();
        readonly List<UnityEngine.Object> _lookObjs = new List<UnityEngine.Object>();
        bool _lookBuilt;
        List<LookMatch.Borrowed> _borrowed = new List<LookMatch.Borrowed>();   // her renderers drawn with the conversion's own materials
        readonly HashSet<SkinnedMeshRenderer> _borrowedSet = new HashSet<SkinnedMeshRenderer>();
        int _syncFrame = -1;

        public readonly Stopwatch Clock = new Stopwatch();
        public double SolveMs;
        public float HandRawL, HandRawR, SoleELow, Lift;
        public Transform ArmHandL => _tp.ArmL.Hand;
        public Transform ArmHandR => _tp.ArmR.Hand;
        public Transform EPalmL => _tp.ArmL.EPalm;
        public Transform EPalmR => _tp.ArmR.EPalm;
        public GearFit Gear { get; private set; }
        public double GearMs;
        public int GearDefault = 3;
        public IReadOnlyList<SkinnedMeshRenderer> OwnRenderers => _own;
        public bool HasFirstPersonArms => _fp != null;

        // the character's prefab this rig was built from
        public GameObject Source { get; private set; }

        // the character whose head is drawn in place of hers (the worn head is another character's), or null
        public GameObject HeadFrom { get; private set; }

        // what the worn head asked for when the rig was built (RetargetPlugin.HeadPlan): a new plan rebuilds the rig
        public object HeadPlan { get; private set; }

        public static RetargetRig Attach(Player player, GameObject prefab) => Attach(player.PlayerBody, player, prefab);

        public static RetargetRig Attach(PlayerBody body, Player player, GameObject prefab)
        {
            var host = new GameObject("RetargetRig_" + (player != null ? player.ProfileId : body.GetInstanceID().ToString()));
            var rig = host.AddComponent<RetargetRig>();
            rig.Player = player;
            rig.Body = body;
            rig.Source = prefab;
            rig._hadPlayer = player != null;
            if (body != null && body.BodySkins != null && body.BodySkins.TryGetValue(EBodyModelPart.Head, out var head))
            {
                rig.HeadPlan = RetargetPlugin.HeadPlan(head, prefab);
                rig.HeadFrom = rig.HeadPlan as GameObject;
                rig._headSkin = head;
            }
            try { rig.Build(prefab); }
            catch (Exception e) { RetargetPlugin.Log.LogError("rig not built: " + e); Destroy(host); return null; }
            return rig;
        }

        bool _hadPlayer;
        float _nextParts;

        /// <summary>CCC 0.4.8 (CccApi.Busy): what this rig still has to do before she is drawn as she stays; null when nothing.</summary>
        public string Pending()
        {
            if (!Ready) return "the retarget is being built";
            if (!Shown || _body == null) return null;
            return Gear?.Pending();
        }

        // where the character stands: the player in a raid or the hideout, the body itself in the menus
        internal Transform Anchor => Player != null ? Player.Transform.Original : Body.transform;
        bool IsOwn => Player != null && (Player.IsYourPlayer || Player is HideoutPlayer);

        // ---------------------------------------------------------------- rest poses

        // the EFT rest of every bone any part is bound to, from the bindposes, in the character's frame
        static Dictionary<string, Matrix4x4> ReadEftRest(PlayerBody body, out float scale)
        {
            var raw = new Dictionary<string, Matrix4x4>();
            foreach (var kv in body.BodySkins)
            {
                if (kv.Value == null) continue;
                foreach (var r in kv.Value.GetRenderers())
                {
                    if (!(r is SkinnedMeshRenderer smr) || smr.sharedMesh == null) continue;
                    var bind = smr.sharedMesh.bindposes;
                    var bones = smr.bones;
                    for (int i = 0; i < bones.Length && i < bind.Length; i++)
                        if (bones[i] != null && bones[i].name.StartsWith(E) && !raw.ContainsKey(bones[i].name))
                            raw[bones[i].name] = bind[i].inverse;
                }
            }
            Vector3 P(string n) => raw[E + n].GetColumn(3);
            Vector3 up = (P("Head") - P("Pelvis")).normalized;
            Vector3 left = (P("LThigh1") - P("RThigh1")).normalized;
            Vector3 fwd = Vector3.Cross(left, up).normalized;
            if (Vector3.Dot(P("LToe") - P("LFoot"), fwd) < 0) fwd = -fwd;
            var frame = Quaternion.Inverse(Quaternion.LookRotation(fwd, up));
            scale = 0.7030f / (P("Head") - P("Pelvis")).magnitude;     // pelvis to head on EFT's skeleton, from the fit file's own armature
            var o = new Dictionary<string, Matrix4x4>();
            foreach (var kv in raw)
            {
                var m = kv.Value;
                var rot = frame * Quaternion.LookRotation(m.GetColumn(2).normalized, m.GetColumn(1).normalized);
                o[kv.Key] = Matrix4x4.TRS(frame * (Vector3)m.GetColumn(3) * scale, rot, Vector3.one);
            }
            return o;
        }

        // the live bones by their plain name; the skeleton's own dictionary has other keys
        public static Dictionary<string, Transform> EftBones(PlayerBody body)
        {
            var o = new Dictionary<string, Transform>();
            var skel = body.SkeletonRootJoint;
            foreach (var t in skel.Bones.Values) if (t != null && t.name.StartsWith(E) && !o.ContainsKey(t.name)) o[t.name] = t;
            foreach (var t in skel.GetComponentsInChildren<Transform>(true)) if (t.name.StartsWith(E) && !o.ContainsKey(t.name)) o[t.name] = t;
            return o;
        }

        static Vector3 Pos(Matrix4x4 m) => m.GetColumn(3);
        static Quaternion Rot(Matrix4x4 m) => Quaternion.LookRotation(m.GetColumn(2), m.GetColumn(1));

        void Build(GameObject prefab)
        {
            _body = Body;
            var boneMap = EftBones(_body);
            var eRest = ReadEftRest(_body, out float scale);
            Vector3 ep(string n) => eRest[E + n].GetColumn(3);
            RetargetPlugin.Log.LogInfo($"{Name}: EFT rest of {eRest.Count} bones from the bindposes, position scale {scale:0.0000}; " +
                                       $"LPalm {ep("LPalm")}, LToe {ep("LToe")}, Head {ep("Head")} (fit file, Unity axes: LPalm (-0.386, 1.387, 0.419), LToe (-0.217, 0.020, 0.091), Head (0.001, 1.658, -0.022))");

            _tp = BuildSkel(prefab, false, boneMap, eRest);
            _root = _tp.Root;
            _skeletonRoot = _tp.SkeletonRoot;
            _own.AddRange(_tp.Own);
            // her own first-person arms, for the own player only: nobody else's first-person view is drawn
            var fpPrefab = RetargetPlugin.FpOf(prefab);
            if (fpPrefab != null && IsOwn)
            {
                try { _fp = BuildSkel(fpPrefab, true, boneMap, eRest); }
                catch (Exception e) { RetargetPlugin.Log.LogWarning($"{Name}: first-person arms not built, the game's hands stay: {e.Message}"); _fp = null; }
            }

            ReadParts(_hide, _feet, _hands);
            Remember();
            // her materials as the outfit's, before anything else copies her meshes: the lamp layer gives them more sections
            try { BuildLook(); if (!RetargetPlugin.SharedLook.Value) Look(false); }
            catch (Exception e) { RetargetPlugin.Log.LogWarning($"{Name}: her materials keep the bundle's values: {e.Message}"); }
            var wornHer = new Dictionary<Transform, Transform>();
            foreach (var a in _tp.Pairs) wornHer[a.T] = a.S;
            try { BuildWornHead(wornHer); }
            catch (Exception e) { RetargetPlugin.Log.LogWarning($"{Name}: the worn head not drawn on her: {e.Message}"); }
            // gear: her joint for each EFT bone she has; where two of hers share one EFT bone, the later (upper) one counts
            var her = new Dictionary<Transform, Transform>();
            foreach (var a in _tp.Pairs) her[a.T] = a.S;
            foreach (var kv in her) _herByName[kv.Key.name] = kv.Value;
            var rests = new Dictionary<string, Quaternion>();
            foreach (var kv in eRest) rests[kv.Key] = Rot(kv.Value);
            Gear = new GearFit(_body, Name, () => Anchor, transform, her, rests, new Vector3(_tp.Across, _tp.Tall, 1f), new Vector3(_tp.Hips, 1f, 1f), () => { Generation++; RetargetApi.Raise(_body); });
            RetargetPlugin.Log.LogInfo($"{Name}: her shoulders {_tp.Across:0.000} of EFT's, pelvis to neck {_tp.Tall:0.000}, hips {_tp.Hips:0.000}");
            Gear.Place = RetargetPlugin.PlaceOf(prefab);
            Gear.PlaceBones = RetargetPlugin.PlaceBonesOf(prefab);
            Gear.WornEft = WornEftOf;
            Gear.KnowHerMeshes(_own);
            try { OwnGearRest(prefab, eRest); }
            catch (Exception e) { RetargetPlugin.Log.LogWarning($"{Name}: gear built for her is fitted as any other: {e.Message}"); }
            Gear.SetMode(GearDefault);

            ScanMirrors();
            gameObject.AddComponent<RetargetMirrorLate>().Rig = this;
            _cameraDraw ??= (Camera.CameraCallback)OnAnyCamera;
            Camera.onPreCull += _cameraDraw;
            Ready = true;
            RetargetApi.Raise(_body);
            RetargetPlugin.Log.LogInfo($"{Name}: {_tp.Pairs.Count} bones driven, {_own.Count} renderers; EFT parts: {_hide.Count} head/body, {_feet.Count} feet, {_hands.Count} hands");
        }

        // CCC 0.4.8 (OwnGear): her outfit's server mod, and where each EFT bone stood off her joint for it at rest (both rests in her
        // root's frame: her bundle's pose and the outfit's bind poses). Not used when her pelvis stood more than 12 cm off EFT's:
        // the two rests are then not one frame, and her gear is fitted as any other
        void OwnGearRest(GameObject prefab, Dictionary<string, Matrix4x4> eRest)
        {
            string clothes = RetargetPlugin.ClothesOf(prefab);
            string mod = OwnGear.ModOfClothes(clothes);
            if (mod == null) { RetargetPlugin.Log.LogInfo($"{Name}: her clothes ({clothes}) are in no server mod found: no gear is taken as built for her"); return; }
            var off = new Dictionary<Transform, Vector3>();
            var said = new Dictionary<string, float>();
            float s = _tp.Root.lossyScale.x;
            foreach (var a in _tp.Pairs)
            {
                if (a.S == null || a.T == null || !_tp.Rest.TryGetValue(a.S, out var sr) || !eRest.TryGetValue(a.T.name, out var er)) continue;
                var d = Pos(er) - Pos(sr);
                off[a.T] = Quaternion.Inverse(Rot(sr)) * d * s;
                said[a.T.name.Replace(E, "")] = d.magnitude * 1000f;
            }
            _restOff = off;
            string note = string.Join(", ", System.Linq.Enumerable.Select(System.Linq.Enumerable.Where(new[] { "Pelvis", "Spine3", "Neck", "Head" }, said.ContainsKey), n => $"{n} {said[n]:0} mm"));
            if (!said.TryGetValue("Pelvis", out float pelvis) || pelvis > 120f)
            {
                RetargetPlugin.Log.LogWarning($"{Name}: gear from {mod} is fitted as any other: EFT's bones at rest stand off hers too far to be one frame ({note})");
                return;
            }
            Gear.OwnMod = mod;
            Gear.OwnRest = off;
            RetargetPlugin.Log.LogInfo($"{Name}: gear from {mod} is taken as built for her and carried by her joints; EFT's bones off hers at rest: {note}");
        }

        Skel BuildSkel(GameObject prefab, bool fp, Dictionary<string, Transform> boneMap, Dictionary<string, Matrix4x4> eRest)
        {
            // beside the body, never under it: other mods read the body's own renderers from its children
            var go = Instantiate(prefab, Player != null ? Player.Transform.Original : (Body.transform.parent != null ? Body.transform.parent : Body.transform), false);
            go.name = prefab.name;
            var k = new Skel { Fp = fp };
            // CCC 1.0.8: the head swap and drop inside the try too: one that threw left the copy standing at the body in its bind pose
            try
            {
                if (!fp && HeadFrom != null) SwapHead(go, prefab);
                // a head that is not hers and not put on her skeleton as another character's: the worn head itself is drawn
                if (!fp && HeadPlan != null && HeadFrom == null && _headSkin != null) { _wornSkin = _headSkin; _wornHers = RetargetPlugin.IsHers(_headSkin, prefab); DropHerHead(go, prefab); }
                FillSkel(k, go, boneMap, eRest);
            }
            catch { Destroy(go); throw; }
            return k;
        }

        // the worn head is another character's: her head renderers go, and that character's head renderers are put on her skeleton,
        // bone for bone by name, so the head draws with its own materials (her bundle's head names only the clothes' own head).
        // A bone of that head her skeleton lacks (a face bone, a helper) is added to it under its nearest parent she has, in the
        // other head's own rest pose. Left as she is when the head's root bone, or a bone's every parent, is not on her skeleton.
        void SwapHead(GameObject go, GameObject prefab)
        {
            string mineKey = RetargetPlugin.ClothesOf(prefab), theirKey = RetargetPlugin.ClothesOf(HeadFrom);
            if (mineKey == null || theirKey == null) { HeadFrom = null; return; }
            var donor = Instantiate(HeadFrom, go.transform.parent, false);
            try
            {
                bool IsHead(SkinnedMeshRenderer s, string key)
                {
                    foreach (var m in s.sharedMaterials)
                        if (m != null && LookMatch.Plain(m.name).StartsWith(key + "_head", StringComparison.OrdinalIgnoreCase)) return true;
                    return false;
                }
                var mine = new List<SkinnedMeshRenderer>();
                foreach (var s in go.GetComponentsInChildren<SkinnedMeshRenderer>(true)) if (IsHead(s, mineKey)) mine.Add(s);
                var theirs = new List<SkinnedMeshRenderer>();
                foreach (var s in donor.GetComponentsInChildren<SkinnedMeshRenderer>(true)) if (IsHead(s, theirKey)) theirs.Add(s);
                var names = new Dictionary<string, Transform>();
                foreach (var t in go.GetComponentsInChildren<Transform>(true)) if (!names.ContainsKey(t.name)) names[t.name] = t;
                var missing = new List<Transform>();
                var rootless = new SortedSet<string>();
                foreach (var s in theirs)
                {
                    foreach (var b in s.bones) if (b != null && !names.ContainsKey(b.name) && !missing.Contains(b)) missing.Add(b);
                    if (s.rootBone != null && !names.ContainsKey(s.rootBone.name)) rootless.Add(s.rootBone.name);
                }
                // each missing bone needs a parent on her skeleton somewhere above it (never only the bundle's root)
                var between = new List<Transform>();
                foreach (var b in missing)
                {
                    var up = b.parent;
                    while (up != null && up != donor.transform && !names.ContainsKey(up.name))
                    {
                        if (!missing.Contains(up) && !between.Contains(up)) between.Add(up);
                        up = up.parent;
                    }
                    if (up == null || up == donor.transform) rootless.Add(b.name);
                }
                missing.AddRange(between);
                if (theirs.Count == 0 || rootless.Count > 0)
                {
                    RetargetPlugin.Log.LogWarning($"{Name}: the worn head is {theirKey}'s, but its head is not put on {mineKey}'s skeleton (" +
                        (theirs.Count == 0 ? "no head renderers in its bundle" : $"{rootless.Count} bone(s) with no parent on it: {string.Join(", ", System.Linq.Enumerable.Take(rootless, 12))}") + "); the worn head is drawn as worn instead");
                    HeadFrom = null;
                    return;
                }
                // parents first, each in the other head's rest pose under its own parent
                missing.Sort((a, b) => Depth(a).CompareTo(Depth(b)));
                foreach (var b in missing)
                {
                    if (names.ContainsKey(b.name)) continue;
                    var added = new GameObject(b.name).transform;
                    added.SetParent(names[b.parent.name], false);
                    added.SetLocalPositionAndRotation(b.localPosition, b.localRotation);
                    added.localScale = b.localScale;
                    names[b.name] = added;
                }
                foreach (var s in theirs)
                {
                    var bones = s.bones;
                    for (int i = 0; i < bones.Length; i++) if (bones[i] != null) bones[i] = names[bones[i].name];
                    var parent = s.transform.parent != null && names.TryGetValue(s.transform.parent.name, out var p) ? p : go.transform;
                    s.transform.SetParent(parent, false);
                    s.bones = bones;
                    if (s.rootBone != null) s.rootBone = names[s.rootBone.name];
                }
                foreach (var s in mine)
                {
                    if (s.transform.childCount == 0) DestroyImmediate(s.gameObject);
                    else DestroyImmediate(s);
                }
                RetargetPlugin.Log.LogInfo($"{Name}: the worn head is {theirKey}'s: {theirs.Count} of its head renderers drawn on {mineKey}'s skeleton in place of her {mine.Count}" +
                    (missing.Count > 0 ? $", {missing.Count} of its bone(s) added to the skeleton" : ""));
            }
            finally { DestroyImmediate(donor); }
        }

        static int Depth(Transform t) { int d = 0; for (; t != null; t = t.parent) d++; return d; }

        void FillSkel(Skel k, GameObject go, Dictionary<string, Transform> boneMap, Dictionary<string, Matrix4x4> eRest)
        {
            bool fp = k.Fp;
            k.Root = go.transform;
            k.Root.localPosition = Vector3.zero;
            k.Root.localRotation = Quaternion.identity;
            foreach (var t in go.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = _body.gameObject.layer;
            foreach (var smr in go.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                k.Own.Add(smr);
                smr.updateWhenOffscreen = true;
                smr.allowOcclusionWhenDynamic = false;
                // the arms are seen in the first-person view only; her body casts the shadow
                if (fp) { smr.shadowCastingMode = ShadowCastingMode.Off; smr.forceRenderingOff = true; }
            }
            k.SkeletonRoot = k.Root.Find("skeleton") ?? k.Root;
            var rootInv = k.Root.worldToLocalMatrix;
            foreach (var t in go.GetComponentsInChildren<Transform>(true))
            {
                k.Rest[t] = rootInv * t.localToWorldMatrix;
                if (!k.Names.ContainsKey(t.name)) k.Names[t.name] = t;
            }

            var source = new Dictionary<string, Transform>();
            foreach (var t in k.SkeletonRoot.GetComponentsInChildren<Transform>(true)) if (!source.ContainsKey(t.name)) source[t.name] = t;
            // a skeleton named otherwise: each role (a Bip001 name) is her bone the roles name, so the pairing below reads it unchanged
            var roles = RetargetPlugin.RolesOf(Source, fp);
            if (roles != null)
            {
                var missing = new List<string>();
                foreach (var kv in roles)
                {
                    if (source.TryGetValue(kv.Value, out var t)) source[kv.Key] = t;
                    else missing.Add(kv.Value);
                }
                RetargetPlugin.Log.LogInfo($"{Name} {k.What}: {roles.Count - missing.Count} of {roles.Count} bone roles found" + (missing.Count > 0 ? "; not in this skeleton: " + string.Join(", ", missing) : ""));
            }
            var inv = k.Root.worldToLocalMatrix;
            Matrix4x4 SRest(string n) => inv * source[n].localToWorldMatrix;
            Vector3 SP(string n) => Pos(SRest(n));
            Quaternion SRt(Transform t) => Quaternion.Inverse(k.Root.rotation) * t.rotation;
            Quaternion SR(string n) => SRt(source[n]);
            Vector3 EP(string n) => Pos(eRest[E + n]);
            Quaternion ER(string n) => Rot(eRest[E + n]);

            void Add(string s, string e, Quaternion align)
            {
                if (!source.TryGetValue(s, out var st)) { RetargetPlugin.Log.LogWarning($"{k.What}: no source bone {s}"); return; }
                if (!eRest.ContainsKey(E + e) || !boneMap.TryGetValue(E + e, out var et)) { RetargetPlugin.Log.LogWarning("no EFT bone " + e); return; }
                k.Pairs.Add(new Pair { S = st, T = et, Offset = Quaternion.Inverse(ER(e)) * align * SR(s) });
            }
            // a frame from a direction and a hint at right angles to it
            Quaternion Frame(Vector3 dir, Vector3 hint) => Quaternion.LookRotation(dir.normalized, Vector3.ProjectOnPlane(hint, dir).normalized);
            Quaternion Align(Vector3 sDir, Vector3 sHint, Vector3 eDir, Vector3 eHint) => Frame(eDir, eHint) * Quaternion.Inverse(Frame(sDir, sHint));
            Quaternion YawOnly(Vector3 sDir, Vector3 eDir) => Quaternion.FromToRotation(Vector3.ProjectOnPlane(sDir, Vector3.up), Vector3.ProjectOnPlane(eDir, Vector3.up));

            // torso: her own posture, bent forward and back as her own rest is; sideways each segment leans as the game's does at rest
            // (a turn about the forward axis only). With her own sideways lean (through 0.10.12) her chest stood 21 mm right of the
            // game's in the menu idle while her neck and shoulders were centred, and gear on her chest read off-centre
            bool leanSide = RetargetPlugin.SpineSide.Value;
            var leans = new List<string>();
            Quaternion Side(string s, string sNext, string e, string eNext)
            {
                if (!leanSide || !source.ContainsKey(s) || !source.ContainsKey(sNext) || !eRest.ContainsKey(E + e) || !eRest.ContainsKey(E + eNext)) return Quaternion.identity;
                Vector3 sd = Vector3.ProjectOnPlane(SP(sNext) - SP(s), Vector3.forward), ed = Vector3.ProjectOnPlane(EP(eNext) - EP(e), Vector3.forward);
                if (sd.sqrMagnitude < 1e-8f || ed.sqrMagnitude < 1e-8f) return Quaternion.identity;
                float hs = Mathf.Atan2(sd.x, sd.y) * Mathf.Rad2Deg, he = Mathf.Atan2(ed.x, ed.y) * Mathf.Rad2Deg;
                leans.Add($"{s.Replace("Bip001-", "")} {hs:0.0}/{he:0.0}");
                return Quaternion.identity;
            }
            Add("Bip001-Pelvis", "Pelvis", Side("Bip001-Pelvis", "Bip001-Spine", "Pelvis", "Spine1"));
            Add("Bip001-Spine", "Spine1", Side("Bip001-Spine", "Bip001-Spine1", "Spine1", "Spine2"));
            Add("Bip001-Spine1", "Spine1", Side("Bip001-Spine1", "Bip001-Spine2", "Spine1", "Spine2"));
            Add("Bip001-Spine2", "Spine2", Side("Bip001-Spine2", "Bip001-Spine3", "Spine2", "Spine3"));
            Add("Bip001-Spine3", "Spine3", Side("Bip001-Spine3", "Bip001-Neck", "Spine3", "Neck"));
            Add("Bip001-Neck", "Neck", Side("Bip001-Neck", "Bip001-Head", "Neck", "Head"));
            Add("Bip001-Head", "Head", Quaternion.identity);
            if (!fp) RetargetPlugin.Log.LogInfo($"{Name} {k.What}: torso sideways lean at rest, hers/the game's, deg (right +): {(leanSide ? string.Join(", ", leans) : "off, her own")}");

            var tips = RetargetPlugin.TipsOf(Source, fp);
            int laid = 0;
            foreach (string side in new[] { "L", "R" })
            {
                string b = "Bip001-" + side + "-";
                string e = side;

                // leg: the same side hint on both rigs fixes its roll; the foot keeps its heel's pitch and takes only EFT's yaw. The arms have none.
                if (!fp)
                {
                    Vector3 sThigh = SP(b + "Calf") - SP(b + "Thigh"), eThigh = EP(e + "Calf") - EP(e + "Thigh1");
                    Vector3 sCalf = SP(b + "Foot") - SP(b + "Calf"), eCalf = EP(e + "Foot") - EP(e + "Calf");
                    Add(b + "Thigh", e + "Thigh1", Align(sThigh, Vector3.right, eThigh, Vector3.right));
                    Add(b + "Calf", e + "Calf", Align(sCalf, Vector3.right, eCalf, Vector3.right));
                    var yaw = YawOnly(SP(b + "Toe0") - SP(b + "Foot"), EP(e + "Toe") - EP(e + "Foot"));
                    Add(b + "Foot", e + "Foot", yaw);
                    Add(b + "Toe0", e + "Toe", yaw);
                    var leg = new Leg
                    {
                        Thigh = source[b + "Thigh"], Calf = source[b + "Calf"], Foot = source[b + "Foot"],
                        EFoot = boneMap[E + e + "Foot"], EToe = boneMap[E + e + "Toe"],
                        A = sThigh.magnitude, B = sCalf.magnitude,
                        HeelLocal = SRest(b + "Foot").inverse.MultiplyPoint3x4(RetargetPlugin.Heel(Source, side)),
                        ToeLocal = SRest(b + "Foot").inverse.MultiplyPoint3x4(RetargetPlugin.Toe(Source, side)),
                    };
                    if (side == "L") k.LegL = leg; else k.LegR = leg;
                }

                // arm: direction and elbow plane, then the hand by its own knuckles and fingers by their direction
                Vector3 sUp = SP(b + "Forearm") - SP(b + "UpperArm"), sFo = SP(b + "Hand") - SP(b + "Forearm");
                Vector3 eUp = EP(e + "Forearm1") - EP(e + "Upperarm"), eFo = EP(e + "Palm") - EP(e + "Forearm1");
                Vector3 sBend = Vector3.Cross(sUp, sFo), eBend = Vector3.Cross(eUp, eFo);
                Add(b + "Clavicle", e + "Collarbone", Quaternion.identity);
                Add(b + "UpperArm", e + "Upperarm", Align(sUp, sBend, eUp, eBend));
                var foreAlign = Align(sFo, sBend, eFo, eBend);
                Add(b + "Forearm", e + "Forearm1", foreAlign);

                Vector3 sKnuckle = SP(b + "Finger2") - SP(b + "Hand"), eKnuckle = EP(e + "Digit31") - EP(e + "Palm");
                Vector3 sAcross = SP(b + "Finger1") - SP(b + "Finger4"), eAcross = EP(e + "Digit21") - EP(e + "Digit51");
                Vector3 sPalmUp = Vector3.Cross(sAcross, sKnuckle), ePalmUp = Vector3.Cross(eAcross, eKnuckle);
                var handAlign = Align(sKnuckle, sPalmUp, eKnuckle, ePalmUp);
                Add(b + "Hand", e + "Palm", handAlign);

                string tw = $"Bn_Twist_Bip001_{side}_Forearm";
                var twist = new List<Transform>();
                foreach (var n in new[] { tw, tw + "1", tw + "2", tw + "3" }) if (source.TryGetValue(n, out var t)) twist.Add(t);
                var arm = new Arm
                {
                    Side = side,
                    Upper = source[b + "UpperArm"], Fore = source[b + "Forearm"], Hand = source[b + "Hand"], EPalm = boneMap[E + e + "Palm"],
                    A = sUp.magnitude, B = sFo.magnitude, Twist = twist.ToArray(),
                    RelRest = Quaternion.Inverse(foreAlign * SR(b + "Forearm")) * (handAlign * SR(b + "Hand")),
                    ForeAxisLocal = Quaternion.Inverse(SR(b + "Forearm")) * sFo.normalized,
                };
                arm.TwistOffset = new Quaternion[arm.Twist.Length];
                for (int i = 0; i < arm.Twist.Length; i++) arm.TwistOffset[i] = Quaternion.Inverse(arm.Fore.rotation) * arm.Twist[i].rotation;

                // the knuckle row: the middle of her four finger roots, and EFT's
                var knuckles = new Transform[4];
                bool row = true;
                Vector3 mid = Vector3.zero;
                for (int f = 1; f <= 4; f++)
                {
                    if (source.TryGetValue($"{b}Finger{f}", out var st)) mid += st.position / 4f; else row = false;
                    if (!boneMap.TryGetValue($"{E}{e}Digit{f + 1}1", out knuckles[f - 1])) row = false;
                }
                arm.HasPalm = row;
                arm.EKnuckles = knuckles;
                if (row) arm.PalmLocal = arm.Hand.InverseTransformPoint(mid);

                // finger k = source Finger<k>, <k>1, <k>2; EFT Digit<k+1>1, 2, 3
                for (int f = 0; f < 5; f++)
                {
                    string[] sn = { $"{b}Finger{f}", $"{b}Finger{f}1", $"{b}Finger{f}2" };
                    string[] en = { $"{e}Digit{f + 1}1", $"{e}Digit{f + 1}2", $"{e}Digit{f + 1}3" };
                    for (int j = 0; j < 3; j++)
                    {
                        if (!source.ContainsKey(sn[j]) || !eRest.ContainsKey(E + en[j])) continue;
                        Vector3 sd = j < 2 ? SP(sn[j + 1]) - SP(sn[j]) : SP(sn[j]) - SP(sn[j - 1]);
                        Vector3 ed = j < 2 ? EP(en[j + 1]) - EP(en[j]) : EP(en[j]) - EP(en[j - 1]);
                        Add(sn[j], en[j], Align(sd, sPalmUp, ed, ePalmUp));
                    }
                    var fin = new Finger { Digit = f, TipE = (fp ? (side == "L" ? TipFpL : TipFpR) : (side == "L" ? TipTpL : TipTpR))[f] };
                    bool ok = true;
                    for (int j = 0; j < 3; j++)
                    {
                        if (!source.TryGetValue(sn[j], out fin.S[j]) || !boneMap.TryGetValue(E + en[j], out fin.E[j])) ok = false;
                    }
                    // each joint must carry the next, so turning one moves the rest of the finger
                    if (ok && !(fin.S[1].IsChildOf(fin.S[0]) && fin.S[2].IsChildOf(fin.S[1])))
                    {
                        RetargetPlugin.Log.LogWarning($"{Name} {k.What}: {sn[0]}'s joints are not one chain, that finger keeps the game's angles");
                        ok = false;
                    }
                    if (!ok) continue;
                    for (int j = 0; j < 2; j++)
                    {
                        var d = fin.S[j + 1].position - fin.S[j].position;
                        fin.L[j] = d.magnitude;
                        fin.ChildLocal[j] = fin.S[j].InverseTransformDirection(d).normalized;
                    }
                    fin.ChildLocal[2] = fin.S[2].InverseTransformDirection(fin.S[2].position - fin.S[1].position).normalized;
                    if (tips != null && (tips.TryGetValue(fin.S[2].name, out float tip) || tips.TryGetValue(sn[2], out tip))) fin.L[2] = tip;
                    fin.Direct = fin.S[1].parent == fin.S[0] && fin.S[2].parent == fin.S[1];
                    fin.Rest1 = fin.S[1].localPosition;
                    fin.Rest2 = fin.S[2].localPosition;
                    arm.Fingers.Add(fin);
                    laid++;
                }
                // her reach against the game's: the index finger, knuckle to fingertip, both measured as they stand in the world.
                // With her knuckles on the game's, only the finger's length moves the fingertip (the palm's does not), so the palm is left out.
                // A fingertip of hers not known: knuckle to last joint on both.
                // This is the reach as the game stands now; the solve measures it again each frame, as the game's animations move its finger joints.
                arm.HandRest = arm.Hand.localScale;
                if (!Reach(arm, out arm.HandRatio, out arm.FingerRatio)) { arm.HandRatio = 1f; arm.FingerRatio = 1f; }
                if (side == "L") k.ArmL = arm; else k.ArmR = arm;
            }

            // the spine's segments above the pelvis, hers against the game's, where both ends are known and the game's two joints differ
            if (!fp)
            {
                var chainS = new[] { "Bip001-Spine", "Bip001-Spine1", "Bip001-Spine2", "Bip001-Spine3", "Bip001-Neck", "Bip001-Head" };
                var chainE = new[] { "Spine1", "Spine1", "Spine2", "Spine3", "Neck", "Head" };
                var have = new List<int>();
                for (int i = 0; i < chainS.Length; i++) if (source.ContainsKey(chainS[i]) && boneMap.ContainsKey(E + chainE[i])) have.Add(i);
                for (int h = 0; h + 1 < have.Count; h++)
                {
                    int i = have[h], j = have[h + 1];
                    if (chainE[i] == chainE[j]) continue;
                    k.Spine.Add(new[] { source[chainS[i]], source[chainS[j]], boneMap[E + chainE[i]], boneMap[E + chainE[j]] });
                    k.SpineSet.Add(source[chainS[i]]);
                }
                RetargetPlugin.Log.LogInfo($"{Name} {k.What}: {k.Spine.Count} spine segments lean sideways as the game's ({string.Join(", ", k.Spine.ConvertAll(s => s[0].name + "/" + s[2].name))})");
            }
            k.Pelvis = source["Bip001-Pelvis"];
            k.EPelvis = boneMap[E + "Pelvis"];
            k.PelvisRestS = SP("Bip001-Pelvis");
            k.PelvisRestE = EP("Pelvis");

            // helpers: each turns with its driver by its share, after the rest of the solve, in the roles' order
            var follows = RetargetPlugin.FollowsOf(Source, fp);
            if (follows != null)
            {
                var missing = new List<string>();
                foreach (var fl in follows)
                {
                    if (!source.TryGetValue(fl.Bone, out var bone) || bone.parent == null) { missing.Add(fl.Bone); continue; }
                    if (!source.TryGetValue(fl.Driver, out var drv)) { missing.Add(fl.Driver); continue; }
                    k.Follows.Add(new Follow { Bone = bone, Parent = bone.parent, Driver = drv, Share = fl.Share, BoneRest = SRt(bone), ParentRest = SRt(bone.parent), DriverRest = SRt(drv) });
                }
                if (missing.Count > 0) RetargetPlugin.Log.LogInfo($"{Name} {k.What}: followers left out, not in this skeleton: {string.Join(", ", missing)}");
            }

            if (!fp)
            {
                k.Across = (SP("Bip001-L-UpperArm") - SP("Bip001-R-UpperArm")).magnitude / (EP("LUpperarm") - EP("RUpperarm")).magnitude;
                k.Tall = (SP("Bip001-Neck") - SP("Bip001-Pelvis")).magnitude / (EP("Neck") - EP("Pelvis")).magnitude;
                k.Hips = (SP("Bip001-L-Thigh") - SP("Bip001-R-Thigh")).magnitude / (EP("LThigh1") - EP("RThigh1")).magnitude;
            }
            foreach (var a in k.Pairs) k.Driven.Add(a.S);
            foreach (var f in k.Follows) k.Driven.Add(f.Bone);
            foreach (var a in new[] { k.ArmL, k.ArmR }) { k.Driven.Add(a.Upper); k.Driven.Add(a.Fore); k.Driven.Add(a.Hand); foreach (var t in a.Twist) k.Driven.Add(t); }
            k.Driven.Add(k.Pelvis);
            int tipped = 0;
            foreach (var f in k.ArmL.Fingers) if (f.L[2] > 0f) tipped++;
            foreach (var f in k.ArmR.Fingers) if (f.L[2] > 0f) tipped++;
            RetargetPlugin.Log.LogInfo($"{Name} {k.What}: {k.Pairs.Count} bones driven, {k.Own.Count} renderers, {k.Follows.Count} followers, " +
                                       $"{laid} of 10 fingers can be laid ({tipped} with a fingertip), knuckle row L {k.ArmL.HasPalm} R {k.ArmR.HasPalm}, " +
                                       $"twist bones L {k.ArmL.Twist.Length} R {k.ArmR.Twist.Length}, the game's reach over hers by hand scale L {k.ArmL.HandRatio:0.000} R {k.ArmR.HandRatio:0.000}, by finger length L {k.ArmL.FingerRatio:0.000} R {k.ArmR.FingerRatio:0.000}");
        }

        // ---------------------------------------------------------------- each frame, after the game's IK

        int _fpFrame = -1;

        void LateUpdate()
        {
            if (!Ready) return;
            if ((_hadPlayer && Player == null) || _body == null) { Destroy(gameObject); return; }
            if (Time.realtimeSinceStartup >= _nextParts)
            {
                _nextParts = Time.realtimeSinceStartup + 0.5f;
                // CCC 1.0.8: outside the frame's guard before, so one that threw did so every half second for good
                try { RefreshParts(); }
                catch (Exception e) { Failed("parts check", e); }
            }
            if (RetargetPlugin.DiagTest) Diag();
            if (!Shown) return;
            try { Frame(); _fails = 0; }
            catch (Exception e)
            {
                // a bone or item destroyed under her: logged once, and after five frames in a row she is taken off
                if (++_fails == 1) RetargetPlugin.Log.LogWarning($"{Name}: frame failed: {e}");
                if (_fails >= 5) { RetargetPlugin.Log.LogWarning($"{Name}: five frames failed in a row, taken off"); Destroy(gameObject); }
            }
        }

        int _fails;

        // CCC 1.0.8: a check outside Frame that throws (the parts check, a camera's draw, the mirrors) is logged once and counted with the
        // frames: five frames in a row with one failing and she is taken off, as when Frame fails
        int _failFrame = -1, _failRun;
        void Failed(string what, Exception e)
        {
            if (_failFrame == Time.frameCount) return;
            _failRun = _failFrame == Time.frameCount - 1 ? _failRun + 1 : 1;
            _failFrame = Time.frameCount;
            if (_failRun == 1 && _failWarned.Add(what)) RetargetPlugin.Log.LogWarning($"{Name}: {what} failed: {e}");
            if (_failRun >= 5) { RetargetPlugin.Log.LogWarning($"{Name}: {what} failed five frames in a row, taken off"); Destroy(gameObject); }
        }
        readonly HashSet<string> _failWarned = new HashSet<string>();

        void Frame()
        {
            Clock.Restart();
            SolveSkel(_tp);
            Clock.Stop();
            SolveMs = Clock.Elapsed.TotalMilliseconds;
            HandRawL = _tp.ArmL.Raw;
            HandRawR = _tp.ArmR.Raw;
            if (FpWanted) { SolveSkel(_fp); _fpFrame = Time.frameCount; }
            // CCC 1.0.2: a worn head's stand-ins are posed before the gear reads them, and again before each camera draws (after the face
            // clips and physics). They were posed only before drawing, so on a new body the head marks read them where they were made,
            // 1.6 m tall, failed, and were tried again 8 s later: RE4 Ada's glasses and face covers hung off her head until then
            if (_worn != null) { WornHeadPose(); _wornFrame = -1; }
            Clock.Restart();
            Gear.Tick();
            double tick = Clock.Elapsed.TotalMilliseconds;
            bool shape = ComplicatedCharactersCore.CccApi.GearReshape;   // off while Fem Reshape's gear reshape is off (shared setting)
            Gear.SetShape(shape);
            Gear.ConformGear(_own, shape && RetargetPlugin.SharedConform.Value && Gear.Place == null);
            double conform = Clock.Elapsed.TotalMilliseconds;
            Gear.HeadGear(_own, shape && RetargetPlugin.SharedHeadFit.Value);
            double head = Clock.Elapsed.TotalMilliseconds;
            Gear.TuckHair(_own, RetargetPlugin.SharedHairTuck.Value, RetargetPlugin.SharedHairPack.Value, RetargetPlugin.SharedHeadTuck.Value);
            Clock.Stop();
            GearMs = Clock.Elapsed.TotalMilliseconds;
            // the rebuilds (conform, landmarks, tucks) run on the frame something worn changes: each one that costs a frame is logged
            if (GearMs >= SpikeMs)
            {
                Spikes++;
                SpikeMax = Math.Max(SpikeMax, GearMs);
                RetargetPlugin.Log.LogInfo($"{Name}: gear spike {GearMs:0.0} ms (tick {tick:0.0}, conform {conform - tick:0.0}, head {head - conform:0.0}, tuck {GearMs - head:0.0}), solve {SolveMs:0.00} ms");
            }
            if (Player == null) SettleLog();
            GripLog();
        }

        // CCC 1.0.2: on a menu body, how long the gear took to settle after she was built or her gear changed, and what it waited on last
        float _settleFrom = -2f;
        string _settleWhy;
        void SettleLog()
        {
            float now = Time.realtimeSinceStartup;
            if (_settleFrom < -1f) { _settleFrom = now; _settleWhy = "built"; }
            string why = Gear.Pending();
            if (why != null) { if (_settleFrom < 0f) _settleFrom = now; _settleWhy = why; return; }
            if (_settleFrom < 0f) return;
            RetargetPlugin.Log.LogInfo($"{Name}: gear settled {now - _settleFrom:0.00} s after it changed (last wait: {_settleWhy})");
            _settleFrom = -1f;
        }

        // test only (diag_test.txt beside the DLL): every 2 s, how the outfit's hidden parts and its physics bones stand
        float _diagAt, _diagSwing;
        void Diag()
        {
            foreach (var m in _mirrors)
            {
                if (m.Move || m.Conv == null || m.ConvRef == null) continue;
                float d = Quaternion.Angle(Quaternion.Inverse(m.ConvRef.rotation) * m.Conv.rotation, m.ConvRot);
                if (d > _diagSwing) _diagSwing = d;
            }
            if (Time.realtimeSinceStartup < _diagAt) return;
            _diagAt = Time.realtimeSinceStartup + 2f;
            int parts = 0, vis = 0, off = 0, her = 0, herVis = 0, phys = 0, lights = 0;
            var modes = new HashSet<string>();
            foreach (var r in _hide)
            {
                if (r == null) continue;
                parts++;
                if (r.isVisible) vis++;
                if (r.forceRenderingOff || !r.enabled) off++;
                modes.Add(r.shadowCastingMode.ToString());
            }
            foreach (var r in _own) { if (r == null) continue; her++; if (r.isVisible) herVis++; }
            foreach (var m in _mirrors) if (!m.Move) phys++;
            foreach (var l in FindObjectsOfType<Light>()) if (l.isActiveAndEnabled && l.shadows != LightShadows.None) lights++;
            RetargetPlugin.Log.LogInfo($"{Name}: diag shown {Shown}, outfit parts {parts} ({vis} seen by a camera, {off} off, {string.Join("/", modes)}), hers {her} ({herVis} seen), " +
                                       $"{phys} physics bones followed, largest swing off their bind {_diagSwing:0.0} deg in 2 s, lights with shadows {lights}, hair tuck {Gear.TuckedNote()}");
            _diagSwing = 0f;
        }

        // test only (the gaze test): how far EFT's head and hers have turned from where they were at the first call, against her body,
        // and how far the conversion's eyeballs and hers stand off their rest
        Quaternion _gazeE, _gazeS;
        bool _gazeSet;
        public string GazeNote()
        {
            if (_tp == null) return "no body skeleton";
            Pair head = null;
            foreach (var a in _tp.Pairs) if (a.T != null && a.T.name.EndsWith("HumanHead", System.StringComparison.Ordinal)) { head = a; break; }
            if (head == null || head.S == null) return "no head pair";
            var inv = Quaternion.Inverse(Anchor.rotation);
            Quaternion e = inv * head.T.rotation, h = inv * head.S.rotation;
            if (!_gazeSet) { _gazeE = e; _gazeS = h; _gazeSet = true; }
            // signed turn about her up: + to her right
            float Yaw(Quaternion now, Quaternion was) { var f = now * Quaternion.Inverse(was) * Vector3.forward; return Mathf.Atan2(-f.x, f.z) * -Mathf.Rad2Deg; }
            int eyes = 0;
            float conv = 0f, hers = 0f;
            foreach (var m in _mirrors)
            {
                if (m.Conv == null || m.Her == null || m.Conv.name.IndexOf("eyeball", System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                eyes++;
                if (m.ConvRef != null) conv = Mathf.Max(conv, Quaternion.Angle(Quaternion.Inverse(m.ConvRef.rotation) * m.Conv.rotation, m.ConvRot));
                if (m.HerRef != null) hers = Mathf.Max(hers, Quaternion.Angle(Quaternion.Inverse(m.HerRef.rotation) * m.Her.rotation, m.HerRot));
            }
            return $"head {head.T.name}: EFT's turned {Yaw(e, _gazeE):0.0} deg, hers {Yaw(h, _gazeS):0.0} deg ({Quaternion.Angle(e, _gazeE):0.0} / {Quaternion.Angle(h, _gazeS):0.0} deg in all); " +
                   $"{eyes} eyeballs followed, the conversion's up to {conv:0.0} deg off rest, hers up to {hers:0.0} deg";
        }

        public const double SpikeMs = 4.0;
        public int Spikes;
        public double SpikeMax;

        // the arms are solved only while they can be drawn: the own player in first person, or the test's first-person pictures
        bool FpWanted => _fp != null && RetargetPlugin.HandArms.Value && Player != null && (Player.FirstPersonPointOfView || RetargetPlugin.PictureFp);

        void SolveSkel(Skel k)
        {
            k.Root.SetPositionAndRotation(Anchor.position, Anchor.rotation);
            // the body: her pelvis over the ground is the game's in proportion to her legs (at rest, her own pelvis height), and the soles
            // correct it slowly. The arms: on EFT's pelvis.
            if (k.Fp) k.Pelvis.position = k.EPelvis.position;
            else
            {
                float legs = k.PelvisRestE.y > 0.3f ? Mathf.Clamp(k.PelvisRestS.y / k.PelvisRestE.y, 0.6f, 1.6f) : 1f;
                k.Pelvis.position = k.EPelvis.position + Vector3.up * ((k.EPelvis.position.y - Anchor.position.y) * (legs - 1f) + k.RootLift);
            }
            for (int i = 0; i < k.Pairs.Count; i++)
            {
                var a = k.Pairs[i];
                a.S.rotation = a.T.rotation * a.Offset;
            }
            if (!k.Fp && k.Spine.Count > 0 && RetargetPlugin.SpineSide.Value) LeanSpine(k);

            if (!k.Fp)
            {
                // the root: her lowest sole point toward EFT's lowest, over about a third of a second. Matched each frame (0.10.4 and
                // earlier) it lifted her up to 9 cm from one frame to the next while running, as the lowest point went from heel to toe
                // and foot to foot on her and on the game's estimate: she bobbed 75-80 mm more than the game's body sprinting.
                float eLow = Mathf.Min(EftSole(k.LegL), EftSole(k.LegR));
                float want = eLow - Mathf.Min(Lowest(k.LegL), Lowest(k.LegR));
                if (k.LiftSet) want *= 1f - Mathf.Exp(-Time.deltaTime / LiftSeconds);
                k.LiftSet = true;
                k.RootLift += want;
                k.Pelvis.position += Vector3.up * want;
                Lift = k.RootLift;
                SoleELow = eLow - Anchor.position.y;
                if (LegIk)
                {
                    SolveLeg(k.LegL);
                    SolveLeg(k.LegR);
                }
            }
            float grip = RetargetPlugin.Grip;
            bool fingers = RetargetPlugin.Fingers;
            float size = RetargetPlugin.HandSize;
            SolveArm(k.ArmL, grip, fingers, size);
            SolveArm(k.ArmR, grip, fingers, size);

            var rr = k.Root.rotation;
            for (int i = 0; i < k.Follows.Count; i++)
            {
                var f = k.Follows[i];
                var pd = f.Parent.rotation * Quaternion.Inverse(rr * f.ParentRest);
                var dd = f.Driver.rotation * Quaternion.Inverse(rr * f.DriverRest);
                f.Bone.rotation = Quaternion.Slerp(pd, dd, f.Share) * rr * f.BoneRest;
            }
            if (!k.Fp && _mirrors.Count > 0 && RetargetPlugin.SharedMirror.Value) ApplyMirrors();
        }

        // each of her spine segments, from the bottom up, turned about the body's forward axis until it leans sideways as the game's segment
        // does now; then every other bone the rig drives takes its own turn again (they hang below these and were carried along). Her turn
        // copied off her own rest kept her own sideways bend: in the menu idle her segments leaned 0, 1.9, 0.1, -2.4 degrees against the
        // game's -1.7, -3.3, -2.2, 4.3, and her chest stood 23 mm right of the game's with her neck centred
        public float SpineLeanMax;
        void LeanSpine(Skel k)
        {
            var fwd = Anchor.forward;
            float most = 0f;
            for (int i = 0; i < k.Spine.Count; i++)
            {
                var s = k.Spine[i];
                var hd = Vector3.ProjectOnPlane(s[1].position - s[0].position, fwd);
                var gd = Vector3.ProjectOnPlane(s[3].position - s[2].position, fwd);
                if (hd.sqrMagnitude < 1e-8f || gd.sqrMagnitude < 1e-8f) continue;
                var q = Quaternion.FromToRotation(hd, gd);
                most = Mathf.Max(most, Quaternion.Angle(Quaternion.identity, q));
                s[0].rotation = q * s[0].rotation;
            }
            SpineLeanMax = most;
            for (int i = 0; i < k.Pairs.Count; i++)
            {
                var a = k.Pairs[i];
                if (!k.SpineSet.Contains(a.S)) a.S.rotation = a.T.rotation * a.Offset;
            }
        }

        const float LiftSeconds = 0.3f;

        static float Lowest(Leg l) => Mathf.Min(l.Foot.TransformPoint(l.HeelLocal).y, l.Foot.TransformPoint(l.ToeLocal).y);
        // EFT's bones sit 63 mm (ankle) and 20 mm (toe) over its rest sole
        static float EftSole(Leg l) => Mathf.Min(l.EFoot.position.y - 0.063f, l.EToe.position.y - 0.020f);

        public float SoleOf(bool left) => Lowest(left ? _tp.LegL : _tp.LegR) - Anchor.position.y;
        public float EftSoleOf(bool left) => EftSole(left ? _tp.LegL : _tp.LegR) - Anchor.position.y;

        // each foot to EFT's foot's height over the ground; where it is across the ground stays her own stride
        static void SolveLeg(Leg l)
        {
            var target = l.Foot.position + Vector3.up * (EftSole(l) - Lowest(l));
            var footRot = l.Foot.rotation;
            TwoBone(l.Thigh, l.Calf, l.Foot, l.A, l.B, target);
            l.Foot.rotation = footRot;
        }

        static Vector3 KnuckleMid(Arm a) => (a.EKnuckles[0].position + a.EKnuckles[1].position + a.EKnuckles[2].position + a.EKnuckles[3].position) / 4f;

        static void SolveArm(Arm a, float grip, bool fingers, float size)
        {
            // her hand at its own size, or scaled toward the game's: the palm, knuckle row and fingers scale with it
            // or (finger length) her four fingers' joints spaced out toward the game's length, the hand, the knuckles and her fingertips kept
            // the reach is read from the game's finger joints as they stand this frame: its animations move them, in first person most
            bool byFingers = RetargetPlugin.HandByFingers;
            float hr = 1f;
            if (size > 0f && !byFingers && Reach(a, out float wNow, out _)) hr = a.LiveHand = Ease(a.LiveHand, wNow);
            float s = byFingers ? 1f : Mathf.Lerp(1f, hr, size);
            if (!Mathf.Approximately(s, a.Size)) { a.Hand.localScale = a.HandRest * s; a.Size = s; }
            for (int i = 0; i < a.Fingers.Count; i++)
            {
                var f = a.Fingers[i];
                float st = 1f;
                if (byFingers && size > 0f && f.Digit >= 1 && f.Direct && FingerReach(f, out _, out float sNow))
                    st = Mathf.Lerp(1f, f.Live = Ease(f.Live, sNow), size);
                if (st != 1f || f.Stretch != 1f) { f.S[1].localPosition = f.Rest1 * st; f.S[2].localPosition = f.Rest2 * st; f.Stretch = st; }
                f.Seg = a.Size * st;
                f.Tip = a.Size;
            }
            var handRot = a.Hand.rotation;
            a.Raw = (a.Hand.position - a.EPalm.position).magnitude;
            // her wrist on EFT's palm joint, or (grip 1) wherever her wrist must be for her knuckle row to sit on EFT's, the hand turned as copied
            var target = a.EPalm.position;
            if (a.HasPalm && grip > 0f) target = Vector3.Lerp(target, KnuckleMid(a) - (a.Hand.TransformPoint(a.PalmLocal) - a.Hand.position), grip);
            TwoBone(a.Upper, a.Fore, a.Hand, a.A, a.B, target);
            a.Hand.rotation = handRot;
            // the forearm's twist bones share the hand's roll about the forearm; a single one at the wrist takes all of it
            var fore = a.Fore.rotation;
            var d = Quaternion.Inverse(fore) * handRot * Quaternion.Inverse(a.RelRest);
            float along = Vector3.Dot(new Vector3(d.x, d.y, d.z), a.ForeAxisLocal);
            float roll = Mathf.Clamp(Mathf.DeltaAngle(0f, 2f * Mathf.Atan2(along, d.w) * Mathf.Rad2Deg), -120f, 120f);
            int n = a.Twist.Length;
            for (int i = 0; i < n; i++)
                a.Twist[i].rotation = fore * Quaternion.AngleAxis(roll * (n == 1 ? 1f : i / (n - 1f)), a.ForeAxisLocal) * a.TwistOffset[i];
            a.PalmAtSolve = a.EPalm.position;
            a.Misses = 0;
            if (fingers) for (int i = 0; i < a.Fingers.Count; i++) a.Misses += LayFinger(a.Fingers[i]);
        }

        // ---------------------------------------------------------------- fingers along EFT's

        static readonly Vector3[] _line = new Vector3[4];

        // EFT's finger as a line: its three joints and its fingertip past the last one
        static void FingerLine(Finger f, Vector3[] q)
        {
            q[0] = f.E[0].position;
            q[1] = f.E[1].position;
            q[2] = f.E[2].position;
            q[3] = q[2] + (q[2] - q[1]).normalized * f.TipE;
        }

        // from where her finger root sits along EFT's line, each joint of hers is turned so the joint after it lands on the line, one of her
        // segment lengths further on: her joints sit where EFT's finger lies, and a finger shorter than EFT's ends earlier along it.
        // The line's last segment goes on past the game's fingertip, so a finger longer than the game's carries on in its tip's direction.
        // The count of segments that found no point on the line (those keep the game's angle) comes back.
        static int LayFinger(Finger f)
        {
            FingerLine(f, _line);
            float t = Project(_line, f.S[0].position, out _);
            f.Start = Arc(_line, t);
            int miss = 0;
            for (int j = 0; j < 3; j++)
            {
                if (f.L[j] <= 0f) break;
                var c = f.S[j].position;
                if (!March(_line, ref t, c, f.L[j] * (j < 2 ? f.Seg : f.Tip), out var x)) { miss++; continue; }
                var dir = f.S[j].rotation * f.ChildLocal[j];
                f.S[j].rotation = Quaternion.FromToRotation(dir, x - c) * f.S[j].rotation;
            }
            return miss;
        }

        // where along the line (segment index + fraction) a point is nearest, and how far it is from it; the last segment runs on past the tip
        static float Project(Vector3[] q, Vector3 p, out float dist)
        {
            float best = float.MaxValue, at = 0f;
            for (int i = 0; i < 3; i++)
            {
                var d = q[i + 1] - q[i];
                float dd = d.sqrMagnitude;
                float u = dd > 1e-10f ? Mathf.Clamp(Vector3.Dot(p - q[i], d) / dd, 0f, i == 2 ? float.MaxValue : 1f) : 0f;
                float s = (q[i] + u * d - p).sqrMagnitude;
                if (s < best) { best = s; at = i + u; }
            }
            dist = Mathf.Sqrt(best);
            return at;
        }

        // the first point on the line from t on that lies len from c (the last segment runs on past the tip)
        static bool March(Vector3[] q, ref float t, Vector3 c, float len, out Vector3 x)
        {
            int i0 = Mathf.Min((int)t, 2);
            for (int i = i0; i < 3; i++)
            {
                float u0 = i == i0 ? t - i0 : 0f;
                var a = q[i];
                var d = q[i + 1] - a;
                var f = a - c;
                float A = d.sqrMagnitude;
                if (A < 1e-10f) continue;
                float B = 2f * Vector3.Dot(f, d), C = f.sqrMagnitude - len * len;
                float disc = B * B - 4f * A * C;
                if (disc < 0f) continue;
                float r = Mathf.Sqrt(disc);
                float u1 = (-B - r) / (2f * A), u2 = (-B + r) / (2f * A);
                float hi = i == 2 ? float.MaxValue : 1f;
                float u = u1 >= u0 && u1 <= hi ? u1 : u2 >= u0 && u2 <= hi ? u2 : -1f;
                if (u < 0f) continue;
                x = a + u * d;
                t = i + u;
                return true;
            }
            x = default;
            return false;
        }

        // the worst of her finger joints (and fingertips) off EFT's finger lines, in metres
        static float FingerOff(Arm a)
        {
            float worst = 0f;
            foreach (var f in a.Fingers)
            {
                FingerLine(f, _line);
                Project(_line, f.S[1].position, out float d1);
                Project(_line, f.S[2].position, out float d2);
                worst = Mathf.Max(worst, Mathf.Max(d1, d2));
                if (f.L[2] > 0f)
                {
                    Project(_line, f.S[2].position + f.S[2].rotation * f.ChildLocal[2] * f.L[2] * f.Tip, out float d3);
                    worst = Mathf.Max(worst, d3);
                }
            }
            return worst;
        }

        // the trigger finger's reach: her index fingertip from the game's (her last joint from the game's last joint, with no tip of hers known), in metres;
        // -1 with no index finger laid
        static float IndexTipGap(Arm a)
        {
            foreach (var f in a.Fingers)
            {
                if (f.Digit != 1) continue;
                FingerLine(f, _line);
                // no fingertip of hers known: her last joint against the game's last joint, not its fingertip
                if (f.L[2] <= 0f) return (f.S[2].position - _line[2]).magnitude;
                var tip = f.S[2].position + f.S[2].rotation * f.ChildLocal[2] * f.L[2] * f.Tip;
                return (tip - _line[3]).magnitude;
            }
            return -1f;
        }

        // the same point's place along the game's index finger against the game's own (fingertip, or last joint with no tip of hers known),
        // in metres: below 0 hers stops short, above 0 it runs past; NaN with no index finger laid
        static float IndexAlong(Arm a)
        {
            foreach (var f in a.Fingers)
            {
                if (f.Digit != 1) continue;
                FingerLine(f, _line);
                bool tipKnown = f.L[2] > 0f;
                var p = tipKnown ? f.S[2].position + f.S[2].rotation * f.ChildLocal[2] * f.L[2] * f.Tip : f.S[2].position;
                return Arc(_line, Project(_line, p, out _)) - Arc(_line, tipKnown ? 3f : 2f);
            }
            return float.NaN;
        }

        // the length along the line up to a place on it (segment index + fraction; the last segment runs on past the tip)
        static float Arc(Vector3[] q, float t)
        {
            float s = 0f;
            for (int i = 0; i < 3; i++)
            {
                float len = (q[i + 1] - q[i]).magnitude;
                if (t >= i + 1 && i < 2) { s += len; continue; }
                return s + (t - i) * len;
            }
            return s;
        }

        // her reach against the game's, as both stand now (see Build); false with neither index nor middle finger laid
        // The whole hand is sized on the trigger finger (the middle finger when there is no index); finger length sizes each finger on its own.
        static bool Reach(Arm a, out float whole, out float segs)
        {
            whole = 1f; segs = 1f;
            Finger pick = null;
            foreach (var fin in a.Fingers)
            {
                if (fin.Digit == 1) { pick = fin; break; }
                if (fin.Digit == 2 && pick == null) pick = fin;
            }
            return pick != null && FingerReach(pick, out whole, out segs);
        }

        // one finger's reach: the hand scale that makes it as long as the game's, knuckle to fingertip, and the joint spacing that does
        // (her fingertip kept); with no fingertip of hers known, knuckle to last joint on both
        static bool FingerReach(Finger fin, out float whole, out float segs)
        {
            whole = 1f; segs = 1f;
            // the game's finger is counted from where her knuckle lies along it (the last laying's), not from the game's knuckle: only the
            // middle of her knuckle row sits on the game's, so each knuckle of hers can stand a few mm along its finger or back from it
            float game = (fin.E[1].position - fin.E[0].position).magnitude + (fin.E[2].position - fin.E[1].position).magnitude - fin.Start;
            float hers = fin.L[0] + fin.L[1];
            if (hers < 1e-4f) return false;
            if (fin.L[2] > 0f) { whole = (game + fin.TipE) / (hers + fin.L[2]); segs = (game + fin.TipE - fin.L[2]) / hers; }
            else { whole = game / hers; segs = whole; }
            whole = Mathf.Clamp(whole, 0.6f, 1.8f);
            segs = Mathf.Clamp(segs, 0.6f, 1.8f);
            return true;
        }

        // a jump (a change of view) is taken at once; small changes are eased, so the hand does not flicker in size
        static float Ease(float was, float now) => was <= 0f || Mathf.Abs(now - was) > 0.1f ? now : Mathf.Lerp(was, now, 0.2f);

        // the game's index finger, knuckle to last joint, as it stands now, in metres; -1 with none
        static float GameIndex(Arm a)
        {
            foreach (var f in a.Fingers)
                if (f.Digit == 1) return (f.E[1].position - f.E[0].position).magnitude + (f.E[2].position - f.E[1].position).magnitude;
            return -1f;
        }

        // where her index knuckle lay along the game's index finger when last laid, in metres; 0 with none laid
        static float KnuckleAlong(Arm a)
        {
            foreach (var f in a.Fingers) if (f.Digit == 1) return f.Start;
            return 0f;
        }

        // the index finger's length now over its own (finger length sizing); 1 with none laid
        static float FingerStretch(Arm a)
        {
            foreach (var f in a.Fingers) if (f.Digit == 1) return f.Stretch;
            return 1f;
        }

        float _nextGripLog;

        // once a second for the own player (Hands, "Grip log"): how far her knuckles and finger joints are from EFT's
        void GripLog()
        {
            if (!(RetargetPlugin.HandLog.Value || RetargetPlugin.TestGripLog) || !IsOwn || Time.realtimeSinceStartup < _nextGripLog) return;
            _nextGripLog = Time.realtimeSinceStartup + 1f;
            foreach (var row in GripRows())
                RetargetPlugin.Log.LogInfo($"{Name} grip {row[0]} {row[1]}: knuckles {row[2]} mm off the game's, finger joints worst {row[3]} mm off its lines, " +
                                           $"{row[4]} segments with no point on them, wrist {row[5]} mm from its palm before the solve, index fingertip {row[6]} mm from the game's, hand x{row[7]}, fingers x{row[8]} (grip {RetargetPlugin.Grip:0.00}, fingers {RetargetPlugin.Fingers}, hand size {RetargetPlugin.HandSize:0.00} by {(RetargetPlugin.HandByFingers ? "finger length" : "whole hand")})");
        }

        // per skeleton solved this frame and arm: what, side, knuckle row off EFT's (mm, "-" with none), worst finger joint off EFT's lines (mm),
        // segments with no point on the line, wrist from EFT's palm before the solve (mm)
        public List<string[]> GripRows()
        {
            var rows = new List<string[]>();
            foreach (var k in new[] { _tp, _fp })
            {
                if (k == null || (k.Fp && _fpFrame != Time.frameCount)) continue;
                foreach (var a in new[] { k.ArmL, k.ArmR })
                    rows.Add(new[] { k.Fp ? "fp" : "tp", a.Side, a.HasPalm ? $"{(a.Hand.TransformPoint(a.PalmLocal) - KnuckleMid(a)).magnitude * 1000f:0.0}" : "-",
                                     $"{FingerOff(a) * 1000f:0.0}", a.Misses.ToString(), $"{a.Raw * 1000f:0.0}",
                                     IndexTipGap(a) < 0f ? "-" : $"{IndexTipGap(a) * 1000f:0.0}", $"{a.Size:0.000}", $"{FingerStretch(a):0.000}",
                                     GameIndex(a) < 0f ? "-" : $"{GameIndex(a) * 1000f:0.0}",
                                     float.IsNaN(IndexAlong(a)) ? "-" : $"{IndexAlong(a) * 1000f:0.0}",
                                     $"{KnuckleAlong(a) * 1000f:0.0}", "", "" });
                foreach (var row in rows) if (row[row.Length - 1] == "" && row[row.Length - 2] == "") { var sk = SkinRow(row[0] == "fp", row[1] == "L"); row[row.Length - 2] = sk[0]; row[row.Length - 1] = sk[1]; }
            }
            return rows;
        }

        // the skin each hand and finger bone carries (60 % of a vertex's weight or more), in that bone's frame as bound: her hand's skin against
        // the game's, as both stand now. Her joints can sit on the game's while her skin does not, where her joints sit otherwise in her hand
        readonly Dictionary<Transform, Vector3> _skinMid = new Dictionary<Transform, Vector3>();
        readonly HashSet<Mesh> _skinRead = new HashSet<Mesh>();

        void ReadSkin(IEnumerable<SkinnedMeshRenderer> smrs, HashSet<Transform> want)
        {
            var sum = new Dictionary<Transform, Vector3>();
            var n = new Dictionary<Transform, int>();
            foreach (var s in smrs)
            {
                if (s == null || s.sharedMesh == null || _skinRead.Contains(s.sharedMesh)) continue;
                var bones = s.bones;
                var bind = s.sharedMesh.bindposes;
                bool any = false;
                foreach (var b in bones) if (b != null && want.Contains(b)) { any = true; break; }
                if (!any) continue;
                _skinRead.Add(s.sharedMesh);
                var w = s.sharedMesh.boneWeights;
                var v = MeshRead.Positions(s.sharedMesh);
                if (w == null || v == null || v.Length != w.Length) continue;
                for (int i = 0; i < v.Length; i++)
                {
                    int bi = w[i].boneIndex0;
                    if (w[i].weight0 < 0.6f || bi < 0 || bi >= bones.Length || bi >= bind.Length || bones[bi] == null) continue;
                    var t = bones[bi];
                    sum[t] = (sum.TryGetValue(t, out var a) ? a : Vector3.zero) + bind[bi].MultiplyPoint3x4(v[i]);
                    n[t] = (n.TryGetValue(t, out var c) ? c : 0) + 1;
                }
            }
            foreach (var kv in n) if (kv.Value >= 6) _skinMid[kv.Key] = sum[kv.Key] / kv.Value;
        }

        // her palm's skin off the game's (across, up, along in the game's palm frame, mm) and the worst fingertip segment's skin off the game's (mm)
        public string[] SkinRow(bool fp, bool left)
        {
            var k = fp ? _fp : _tp;
            if (k == null) return new[] { "-", "-" };
            var a = left ? k.ArmL : k.ArmR;
            var want = new HashSet<Transform> { a.Hand, a.EPalm };
            foreach (var f in a.Fingers) for (int j = 0; j < 3; j++) { if (f.S[j] != null) want.Add(f.S[j]); if (f.E[j] != null) want.Add(f.E[j]); }
            bool missing = false;
            foreach (var t in want) if (!_skinMid.ContainsKey(t)) { missing = true; break; }
            if (missing)
            {
                ReadSkin(k.Own, want);
                var game = new List<SkinnedMeshRenderer>();
                foreach (var r in _hands) if (r is SkinnedMeshRenderer s) game.Add(s);
                foreach (var r in _hide) if (r is SkinnedMeshRenderer s) game.Add(s);
                ReadSkin(game, want);
            }
            string palm = "-";
            if (_skinMid.TryGetValue(a.Hand, out var hp) && _skinMid.TryGetValue(a.EPalm, out var ep))
            {
                var d = Quaternion.Inverse(a.EPalm.rotation) * (a.Hand.TransformPoint(hp) - a.EPalm.TransformPoint(ep)) * 1000f;
                palm = $"{d.x:0.0},{d.y:0.0},{d.z:0.0}";
            }
            float worst = -1f;
            string name = "";
            foreach (var f in a.Fingers)
                for (int j = 0; j < 3; j++)
                {
                    if (f.S[j] == null || f.E[j] == null || !_skinMid.TryGetValue(f.S[j], out var sp) || !_skinMid.TryGetValue(f.E[j], out var gp)) continue;
                    float e = (f.S[j].TransformPoint(sp) - f.E[j].TransformPoint(gp)).magnitude * 1000f;
                    if (e > worst) { worst = e; name = $"digit{f.Digit} joint{j + 1}"; }
                }
            return new[] { palm, worst < 0f ? "-" : $"{worst:0.0} {name}" };
        }

        public Transform HandOf(bool left, bool fp) => fp && _fp != null ? (left ? _fp.ArmL.Hand : _fp.ArmR.Hand) : (left ? _tp.ArmL.Hand : _tp.ArmR.Hand);

        // upper and lower keep the plane they have from the animation; the end lands on the target when it can be reached
        static void TwoBone(Transform upper, Transform lower, Transform end, float a, float b, Vector3 target)
        {
            if (!(a > 1e-4f) || !(b > 1e-4f)) return;   // CCC 1.0.8: a zero-length limb (two roles on one bone) turned it by NaN each frame
            Vector3 root = upper.position;
            Vector3 toTarget = target - root;
            float c = Mathf.Clamp(toTarget.magnitude, Mathf.Abs(a - b) + 0.001f, a + b - 0.001f);
            Vector3 bendDir = Vector3.Cross(lower.position - root, end.position - lower.position);
            if (bendDir.sqrMagnitude < 1e-8f) bendDir = upper.right;
            Vector3 bendAxis = bendDir.normalized;
            float cosInner = Mathf.Clamp((a * a + b * b - c * c) / (2f * a * b), -1f, 1f);
            float wanted = 180f - Mathf.Acos(cosInner) * Mathf.Rad2Deg;
            float have = Vector3.SignedAngle(lower.position - root, end.position - lower.position, bendAxis);
            lower.rotation = Quaternion.AngleAxis(wanted - have, bendAxis) * lower.rotation;
            upper.rotation = Quaternion.FromToRotation(end.position - root, toTarget) * upper.rotation;
        }

        // ---------------------------------------------------------------- what each camera draws

        int _driftN;
        float _driftMax, _nextDriftLog;

        void OnAnyCamera(Camera cam)
        {
            if (!Ready || _body == null || (_hadPlayer && Player == null)) return;
            // CCC 1.0.8: guarded. Camera.onPreCull is one delegate for every rig and mod: a throw here skipped all that came after it
            try { DrawFor(cam); }
            catch (Exception e) { Failed("camera draw", e); }
        }

        void DrawFor(Camera cam)
        {
            if (_worn != null) WornHeadPose();
            // the player's own first-person view, scopes included, is the game's own parts (or her own arms); only the test's picture camera
            // looks in from outside, and through the first-person view when the test asks for it
            bool fp = Player != null && Player.FirstPersonPointOfView;
            bool own = IsOwn;
            bool pic = cam == RetargetPlugin.PictureCam;
            bool fpView = own && (pic ? RetargetPlugin.PictureFp : fp);
            bool game = !Shown || fpView;
            bool arms = Shown && fpView && FpWanted;
            bool tp = !fp;
            for (int i = 0; i < _own.Count; i++) if (_own[i] != null) _own[i].forceRenderingOff = game;
            if (_syncFrame != Time.frameCount && _borrowed.Count > 0) { _syncFrame = Time.frameCount; LookMatch.Sync(_borrowed); }
            var bodyMode = (!Shown && tp) ? ShadowCastingMode.On : ShadowCastingMode.ShadowsOnly;
            for (int i = 0; i < _hide.Count; i++) if (_hide[i] != null) _hide[i].shadowCastingMode = bodyMode;
            for (int i = 0; i < _feet.Count; i++) if (_feet[i] != null) _feet[i].shadowCastingMode = game ? ShadowCastingMode.On : ShadowCastingMode.ShadowsOnly;
            for (int i = 0; i < _hands.Count; i++) if (_hands[i] != null) _hands[i].forceRenderingOff = !game || arms;
            if (_fp == null) return;
            for (int i = 0; i < _fp.Own.Count; i++) if (_fp.Own[i] != null) _fp.Own[i].forceRenderingOff = !arms;
            if (arms) FpCheck();
        }

        // the game may move its first-person hands after this rig's LateUpdate: just before the view is drawn, EFT's palms are looked at again
        // and the arms solved again where they moved more than a millimetre. Logged once a second while it happens.
        void FpCheck()
        {
            if (_fpFrame != Time.frameCount) { SolveSkel(_fp); _fpFrame = Time.frameCount; }
            float drift = Mathf.Max((_fp.ArmL.EPalm.position - _fp.ArmL.PalmAtSolve).magnitude, (_fp.ArmR.EPalm.position - _fp.ArmR.PalmAtSolve).magnitude);
            if (drift > 0.001f)
            {
                SolveSkel(_fp);
                _driftN++;
                _driftMax = Mathf.Max(_driftMax, drift);
            }
            if (_driftN > 0 && Time.realtimeSinceStartup >= _nextDriftLog)
            {
                RetargetPlugin.Log.LogInfo($"{Name}: the game's palms moved after the solve on {_driftN} first-person draws in the last second (worst {_driftMax * 1000f:0.0} mm), her arms solved again there");
                _driftN = 0;
                _driftMax = 0f;
                _nextDriftLog = Time.realtimeSinceStartup + 1f;
            }
        }

        readonly Dictionary<string, Transform> _herByName = new Dictionary<string, Transform>();

        // her joint that stands in for an EFT bone, by the EFT bone's name; null where she has none
        public Transform HerBone(string eftBone) => _herByName.TryGetValue(eftBone, out var t) ? t : null;

        void ReadParts(List<Renderer> hide, List<Renderer> feet, List<Renderer> hands)
        {
            foreach (var kv in _body.BodySkins)
            {
                if (kv.Value == null) continue;
                foreach (var r in kv.Value.GetRenderers())
                    if (kv.Key == EBodyModelPart.Hands) hands.Add(r);
                    else if (kv.Key == EBodyModelPart.Feet) feet.Add(r);
                    else hide.Add(r);
            }
        }

        // the body can be dressed again under her (a new outfit, a try-on): the old parts get the game's look back, the new ones are hidden
        void RefreshParts()
        {
            // CCC 1.0.8: her copy took the body's layer once, when built. A view that moves the body to another layer later (a preview
            // camera's own) culled her while the game's parts stayed shadows only, and nothing was drawn
            int layer = _body.gameObject.layer;
            if (_root != null && _root.gameObject.layer != layer) Relayer(_root, layer);
            if (_fp != null && _fp.Root != null && _fp.Root.gameObject.layer != layer) Relayer(_fp.Root, layer);
            var hide = new List<Renderer>();
            var feet = new List<Renderer>();
            var hands = new List<Renderer>();
            ReadParts(hide, feet, hands);
            if (Same(hide, _hide) && Same(feet, _feet) && Same(hands, _hands)) { ScanMirrors(); return; }
            PartsBack();
            _hide.Clear(); _hide.AddRange(hide);
            _feet.Clear(); _feet.AddRange(feet);
            _hands.Clear(); _hands.AddRange(hands);
            Remember();
            ScanMirrors();
            if (_borrowed.Count > 0)
            {
                LookMatch.Rebind(_borrowed, OutfitRenderers());
                foreach (var b in _borrowed) if (b.Her != null) _lookMats[b.Her] = b.Her.sharedMaterials;
                if (!RetargetPlugin.SharedLook.Value) Look(false);
            }
            if (_lookBuilt && RetargetPlugin.SharedLook.Value) LookMatch.Values(AllOwn(), OutfitMaterials(), _lookMade, _borrowedSet);
            RetargetPlugin.Log.LogInfo($"{Name}: body dressed again, EFT parts now {_hide.Count} head/body, {_feet.Count} feet, {_hands.Count} hands");
            Generation++;
            RetargetApi.Raise(_body);
        }

        void Relayer(Transform root, int layer)
        {
            RetargetPlugin.Log.LogInfo($"{Name}: the body moved to layer {layer}, {root.name} moved with it");
            foreach (var t in root.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = layer;
        }

        static bool Same(List<Renderer> a, List<Renderer> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++) if (a[i] != b[i]) return false;
            return true;
        }

        // what each part had when she took it over: the game's first-person head is shadows only of its own
        readonly Dictionary<Renderer, ShadowCastingMode> _gameShadow = new Dictionary<Renderer, ShadowCastingMode>();
        readonly Dictionary<Renderer, bool> _gameOff = new Dictionary<Renderer, bool>();

        void Remember()
        {
            foreach (var r in _hide) if (r != null && !_gameShadow.ContainsKey(r)) _gameShadow[r] = r.shadowCastingMode;
            foreach (var r in _feet) if (r != null && !_gameShadow.ContainsKey(r)) _gameShadow[r] = r.shadowCastingMode;
            foreach (var r in _hands) if (r != null && !_gameOff.ContainsKey(r)) _gameOff[r] = r.forceRenderingOff;
        }

        void PartsBack()
        {
            foreach (var kv in _gameShadow) if (kv.Key != null) kv.Key.shadowCastingMode = kv.Value;
            foreach (var kv in _gameOff) if (kv.Key != null) kv.Key.forceRenderingOff = kv.Value;
            _gameShadow.Clear();
            _gameOff.Clear();
        }

        // her body bone that follows the game's bone of that name (any skeleton's naming); the pelvis is the solve's own
        public Transform HerOf(string eftName)
        {
            if (_tp == null) return null;
            if (_tp.EPelvis != null && _tp.EPelvis.name == eftName) return _tp.Pelvis;
            foreach (var a in _tp.Pairs) if (a.T != null && a.T.name == eftName) return a.S;
            return null;
        }

        public Transform SourceBone(string name)
        {
            foreach (var c in _skeletonRoot.GetComponentsInChildren<Transform>(true)) if (c.name == name) return c;
            return null;
        }

        int _gearBefore;

        // off is the game's whole fit, gear included
        public void SetShown(bool on)
        {
            if (on == Shown) return;
            Shown = on;
            if (!on) { _gearBefore = Gear.Mode; Gear.SetMode(0); }
            else Gear.SetMode(_gearBefore);
        }

        // taken off (RetargetApi.Detach, a body gone): gear on the game's bones again and the body as the game drew it
        void OnDestroy()
        {
            if (_cameraDraw != null) Camera.onPreCull -= _cameraDraw;
            RetargetPlugin.Rigs.Remove(this);
            if (Ready)
            {
                // each step on its own, the body's parts always last: one that throws must not leave the game's body hidden
                void Step(string what, Action a) { try { a(); } catch (Exception e) { RetargetPlugin.Log.LogWarning($"{Name}: {what} not put back: {e.Message}"); } }
                Step("gear", () => Gear.SetMode(0));
                Step("conform", Gear.Unconform);
                Step("head fit", Gear.HeadUnfit);
                Step("tuck", () => Gear.Untuck());
                Step("parts", PartsBack);
                if (_body != null) RetargetApi.Raise(_body);
            }
            if (_root != null) Destroy(_root.gameObject);
            if (_fp != null && _fp.Root != null) Destroy(_fp.Root.gameObject);
            foreach (var m in _lookMade.Values) if (m != null) Destroy(m);
            foreach (var o in _lookObjs) if (o != null) Destroy(o);
        }

        // ---------------------------------------------------------------- the outfit's physics and face bones

        static bool Mirrored(string n) => n.StartsWith("DB_") || n.StartsWith("FB_");

        // the physics or face bone a renderer slot stands for: a face bone sits in the slot itself; Character Physics points the slot at
        // a "skin" child of its DB bone, placed at the slot's rest, so the slot turns with the DB bone
        static string MirrorName(Transform b)
        {
            if (b == null) return null;
            if (Mirrored(b.name)) return b.name;
            if (b.name == "skin" && b.parent != null && b.parent.name.StartsWith("DB_")) return b.parent.name;
            return null;
        }

        static bool MirrorPart(Transform t) => Mirrored(t.name) || (t.name == "skin" && t.parent != null && t.parent.name.StartsWith("DB_"));

        // the outfit's physics and face bones, looked at every half second: they are made after the outfit is put on, by their own plugins.
        // Each one's anchor is the nearest bone above it the outfit is bound to that is the game's own; her bone of the same name (prefix
        // left off) follows it, unless the solve already drives that bone.
        void ScanMirrors()
        {
            if (!RetargetPlugin.SharedMirror.Value)
            {
                if (_mirrors.Count > 0) { MirrorsOff(); _mirrors.Clear(); }
                _mirrorSig = 0;
                return;
            }
            var smrs = new List<SkinnedMeshRenderer>();
            int sig = 17;
            foreach (var list in new[] { _hide, _feet, _hands })
                foreach (var r in list)
                {
                    if (!(r is SkinnedMeshRenderer s) || s == null || s.sharedMesh == null) continue;
                    smrs.Add(s);
                    int named = 0;
                    foreach (var b in s.bones) if (MirrorName(b) != null) named++;
                    sig = ((sig * 31 + s.GetInstanceID()) * 31 + s.sharedMesh.GetInstanceID()) * 31 + named;
                }
            if (sig == _mirrorSig) return;
            _mirrorSig = sig;
            MirrorsOff();
            _mirrors.Clear();
            var seen = new HashSet<Transform>();
            var herTaken = new HashSet<Transform>();
            int found = 0, physics = 0, face = 0;
            var notHers = new List<string>();
            var driven = new List<string>();
            var noAnchor = new List<string>();
            var twice = new List<string>();
            var takenBy = new Dictionary<Transform, string>();
            foreach (var smr in smrs)
            {
                var bones = smr.bones;
                var bind = smr.sharedMesh.bindposes;
                var index = new Dictionary<Transform, int>();
                for (int i = 0; i < bones.Length && i < bind.Length; i++) if (bones[i] != null && !index.ContainsKey(bones[i])) index[bones[i]] = i;
                for (int i = 0; i < bones.Length && i < bind.Length; i++)
                {
                    var c = bones[i];
                    string cn = MirrorName(c);
                    if (cn == null || !seen.Add(c)) continue;
                    found++;
                    bool move = cn.StartsWith("FB_");
                    // a face bone is made at rest under the bone whose slot it takes, with that bone's bind: its parent is its anchor, at
                    // no offset (the parent may no longer be in the outfit's bones once its slot is taken)
                    var a = c.parent;
                    if (!move || a == null || MirrorPart(a))
                        while (a != null && (!index.ContainsKey(a) || MirrorPart(a))) a = a.parent;
                    if (a == null) { noAnchor.Add(cn); continue; }
                    string hn = cn.Substring(3);
                    if (!_tp.Names.TryGetValue(hn, out var her)) { notHers.Add(hn); continue; }
                    if (_tp.Driven.Contains(her)) { driven.Add(hn); continue; }
                    if (!herTaken.Add(her))                // another piece of the outfit carries the same bone
                    {
                        if (takenBy.TryGetValue(her, out var first) && first != cn) twice.Add($"{cn} (her {hn} follows {first})");
                        continue;
                    }
                    takenBy[her] = cn;
                    var rel = move && a == c.parent ? Matrix4x4.identity : bind[index[a]] * bind[i].inverse;
                    _mirrors.Add(new Mirror { Her = her, Conv = c, ConvRef = a, ConvRot = Rot(rel), ConvPos = Pos(rel), Move = move, InPlace = move && Eyeball(her.name) && Eyeball(c.name) });
                    if (move) face++; else physics++;
                }
            }
            var hers = new HashSet<Transform>();
            foreach (var m in _mirrors) hers.Add(m.Her);
            foreach (var m in _mirrors)
            {
                var r = m.Her.parent;
                while (r != null && hers.Contains(r)) r = r.parent;
                m.HerRef = r != null ? r : _tp.Root;
                var rest = RestOf(m.HerRef).inverse * RestOf(m.Her);
                m.HerRest = rest;
                m.HerRot = Rot(rest);
                m.HerPos = Pos(rest);
                m.HerLocalRot = m.Her.localRotation;
                m.HerLocalPos = m.Her.localPosition;
                if (m.Her.parent != null)
                {
                    var local = RestOf(m.Her.parent).inverse * RestOf(m.Her);
                    m.HerLocalRot = Rot(local);
                    m.HerLocalPos = Pos(local);
                }
                for (var t = m.Her; t != null; t = t.parent) m.Depth++;
            }
            _mirrors.Sort((x, y) => x.Depth.CompareTo(y.Depth));
            FitFace(smrs);
            if (FaceFitNote != "") RetargetPlugin.Log.LogInfo($"{Name}: {FaceFitNote}");
            int inPlace = 0;
            foreach (var m in _mirrors) if (m.InPlace) inPlace++;
            if (found > 0 || _mirrors.Count > 0)
                RetargetPlugin.Log.LogInfo($"{Name}: the outfit has {found} physics and face bones; hers follow {physics} physics and {face} face bones" +
                                           (inPlace > 0 ? $" ({inPlace} eyeball(s) turn in place)" : "") +
                                           (notHers.Count > 0 ? $"; {notHers.Count} not in her skeleton ({string.Join(", ", notHers.GetRange(0, Math.Min(8, notHers.Count)))})" : "") +
                                           (driven.Count > 0 ? $"; {driven.Count} driven by the rig ({string.Join(", ", driven.GetRange(0, Math.Min(8, driven.Count)))})" : "") +
                                           (noAnchor.Count > 0 ? $"; {noAnchor.Count} with no anchor ({string.Join(", ", noAnchor.GetRange(0, Math.Min(8, noAnchor.Count)))})" : "") +
                                           (twice.Count > 0 ? $"; {twice.Count} whose bone of hers another already follows ({string.Join(", ", twice.GetRange(0, Math.Min(8, twice.Count)))})" : ""));
        }

        internal void MirrorLate()
        {
            if (!Ready || _mirrors.Count == 0 || !RetargetPlugin.SharedMirror.Value) return;
            try { ApplyMirrors(); }   // CCC 1.0.8: guarded like the frame
            catch (Exception e) { Failed("mirrors", e); }
        }

        public int MirrorCount(bool face) { int n = 0; foreach (var m in _mirrors) if (m.Move == face) n++; return n; }

        // the outfit's bones off their rest, hers off theirs, and the two turns apart, in degrees (worst of each), physics or face bones;
        // and the face bones' worst place apart, in millimetres
        public void MirrorSample(bool face, out float conv, out float her, out float apart, out float moved) => MirrorSample(face, out conv, out her, out apart, out moved, out _);

        // moved: the worst of her face bones' move off its rest place on her head, in millimetres (FaceWorst names it); old: the same
        // under the 0.10.2 rule, which turned the gap between the two heads too
        public string FaceWorst = "";
        public void MirrorSample(bool face, out float conv, out float her, out float apart, out float moved, out float old)
        {
            conv = her = apart = moved = old = 0f;
            foreach (var m in _mirrors)
            {
                if (m.Move != face || m.Conv == null || m.ConvRef == null || m.Her == null) continue;
                var dc = m.Conv.rotation * Quaternion.Inverse(m.ConvRef.rotation * m.ConvRot);
                var dh = m.Her.rotation * Quaternion.Inverse(m.HerRef.rotation * m.HerRot);
                conv = Mathf.Max(conv, Quaternion.Angle(Quaternion.identity, dc));
                her = Mathf.Max(her, Quaternion.Angle(Quaternion.identity, dh));
                float ap = Quaternion.Angle(dc, dh);
                if (ap > apart && !face)
                    MirrorWorst = $"{m.Conv.parent?.name}/{m.Conv.name} on {m.ConvRef.name} {Quaternion.Angle(Quaternion.identity, dc):0} deg, her {m.Her.name} on {m.HerRef.name} {Quaternion.Angle(Quaternion.identity, dh):0} deg";
                apart = Mathf.Max(apart, ap);
                if (face)
                {
                    var rest = m.HerRef.TransformPoint(m.HerPos);
                    float mv = (m.Her.position - rest).magnitude * 1000f;
                    if (mv > moved) { moved = mv; FaceWorst = $"{m.Her.name} {mv:0.0} mm, {Quaternion.Angle(Quaternion.identity, dc):0} deg"; }
                    var was = m.Conv.position + dc * (rest - m.ConvRef.TransformPoint(m.ConvPos));
                    old = Mathf.Max(old, (was - rest).magnitude * 1000f);
                }
            }
        }

        public bool LookBuilt => _lookBuilt;

        Matrix4x4 RestOf(Transform t) => _tp.Rest.TryGetValue(t, out var m) ? m : Matrix4x4.identity;

        // where her face bone goes: the outfit's face bone moves each point of its head by its own move and turn (a vertex v of the head goes
        // to q v + d, in the head's frame), and her bone's place goes where the matching point of the outfit's head goes. The matching
        // point comes from the face fit: her face against the outfit's, by the vertices each face bone carries. Through 0.10.7 the turn was
        // about her own head joint, as if it stood where the outfit's does on the face: RE4 Ada's sits 24 mm off it (her eyes 87 mm in
        // front of her head joint, the outfit's 108 mm in front of its own), and her firing face, which turns her eyes 24 degrees, moved
        // her eyes and lids about 10 mm off their places. Without a fit (fewer than 3 face bones carry vertices on both heads) it is so still.
        // CCC 0.4.8: her face bone from the outfit's, in the two heads' own frames. The face fit gives her face as the outfit's
        // turned, scaled and moved (x = s R y + b, head frame to head frame, from the bound vertex middles, so it holds however
        // the heads stand); the outfit's bone turns and moves its points about its rest, and her bone goes where its own rest
        // point goes. Through 0.4.7 the fit only moved and scaled her face in the world: on RE4 Ada and Ashley, whose head joints
        // stand turned against the outfit's, every face bone came out 20 mm off on average and her expressions and blinks broke.
        // (CCC 1.0.8: FaceRigid is beside ApplyMirrors, with the heads' places read once per call)

        Quaternion _faceR = Quaternion.identity;   // the outfit's head frame turned into hers (the fit's turn)
        Vector3 _faceB;                            // where the outfit's head joint stands in her head's frame, after the fit's turn and scale
        bool _faceRigid;
        public float FaceRigidDeg, FaceRigidMm;

        /// <summary>The turn that best lays the outfit's points on hers about their middles (Horn's quaternion: the top eigenvector of
        /// the 4x4 matrix from the cross-covariance, by power iteration).</summary>
        static Quaternion BestTurn(List<Vector3> her, List<Vector3> conv, Vector3 hm, Vector3 cm)
        {
            double sxx = 0, sxy = 0, sxz = 0, syx = 0, syy = 0, syz = 0, szx = 0, szy = 0, szz = 0;
            for (int i = 0; i < her.Count; i++)
            {
                Vector3 a = conv[i] - cm, b = her[i] - hm;
                sxx += a.x * b.x; sxy += a.x * b.y; sxz += a.x * b.z;
                syx += a.y * b.x; syy += a.y * b.y; syz += a.y * b.z;
                szx += a.z * b.x; szy += a.z * b.y; szz += a.z * b.z;
            }
            var n = new double[4, 4]
            {
                { sxx + syy + szz, syz - szy, szx - sxz, sxy - syx },
                { syz - szy, sxx - syy - szz, sxy + syx, szx + sxz },
                { szx - sxz, sxy + syx, -sxx + syy - szz, syz + szy },
                { sxy - syx, szx + sxz, syz + szy, -sxx - syy + szz },
            };
            double shift = 0;
            for (int i = 0; i < 4; i++) for (int j = 0; j < 4; j++) shift += Math.Abs(n[i, j]);
            for (int i = 0; i < 4; i++) n[i, i] += shift;
            var v = new double[] { 1, 0.01, 0.01, 0.01 };
            for (int it = 0; it < 200; it++)
            {
                var w = new double[4];
                for (int i = 0; i < 4; i++) for (int j = 0; j < 4; j++) w[i] += n[i, j] * v[j];
                double len = Math.Sqrt(w[0] * w[0] + w[1] * w[1] + w[2] * w[2] + w[3] * w[3]);
                if (len < 1e-20) return Quaternion.identity;
                for (int i = 0; i < 4; i++) v[i] = w[i] / len;
            }
            return new Quaternion((float)v[1], (float)v[2], (float)v[3], (float)v[0]).normalized;
        }

        Vector3 FaceAt(Mirror m, Quaternion dw)
        {
            if (!_faceFit || m.HerRef != _faceRef || m.ConvRef != _faceConvRef) return FaceAtHead(m, dw);
            var herRest = m.HerRef.TransformPoint(m.HerPos);
            var convRest = m.ConvRef.TransformPoint(m.ConvPos);
            var off = herRest - (_faceRef.TransformPoint(_faceAnchor) + _faceScale * (convRest - m.ConvRef.position));
            return herRest + _faceScale * (m.Conv.position - convRest) + (dw * off - off);
        }

        // an eyeball's clips only turn it about its centre, and her eye bone stands at her eye's centre: turned where it stands, it
        // cannot leave the socket. Moved as the other face bones are, it went where the face fit puts the outfit's eye centre, and on
        // RE4 Ada, whose face fit is loose, her eyes stood out of the head while her face turned them.
        static bool Eyeball(string name)
        {
            string n = name.ToLowerInvariant();
            if (n.Contains("lid") || n.Contains("lash") || n.Contains("brow") || n.Contains("socket")) return false;
            return n.EndsWith("eye") || n.Contains("eyeball") || n.Contains("eyeiris") || n.Contains("eye_iris") || n.EndsWith("iris");
        }

        // the 0.10.4-0.10.7 rule: turned about her head joint
        static Vector3 FaceAtHead(Mirror m, Quaternion dw)
        {
            var herRest = m.HerRef.TransformPoint(m.HerPos);
            var convRest = m.ConvRef.TransformPoint(m.ConvPos);
            var off = (herRest - m.HerRef.position) - (convRest - m.ConvRef.position);
            return herRest + (m.Conv.position - convRest) + (dw * off - off);
        }

        // ---------------------------------------------------------------- her face against the outfit's

        Transform _faceRef, _faceConvRef;
        Vector3 _faceAnchor;        // her point that stands where the outfit's head joint stands on the face, in her head's frame
        float _faceScale = 1f;      // her face's size to the outfit's
        bool _faceFit;
        public string FaceFitNote = "";
        readonly List<Vector3> _faceHer = new List<Vector3>(), _faceConv = new List<Vector3>();   // the fit's places, each in its own head's frame
        Quaternion _faceTurn = Quaternion.identity;   // the outfit's head in hers when the anchor was last taken
        public int FaceRefits;                        // times the anchor was taken again in play
        public float FaceRefitDeg, FaceRefitMm;       // the largest turn between the heads it was taken again for, and the places apart after the last
        public string FaceRefitNote => _faceFit ? $"fit taken again {FaceRefits} times in play (heads turned up to {FaceRefitDeg:0.0} deg off), places apart {FaceRefitMm:0.0} mm" : "no fit";

        // the anchor again, with her face's scale as taken, for the two heads as they stand now (the scale does not hang on the turn)
        void FaceRefit()
        {
            int n = _faceHer.Count;
            if (n == 0) return;
            float deg = Quaternion.Angle(_faceTurn, Quaternion.Inverse(_faceRef.rotation) * _faceConvRef.rotation);
            if (deg <= 0.5f) return;
            Vector3 xm = Vector3.zero, wm = Vector3.zero;
            for (int i = 0; i < n; i++) { xm += _faceRef.TransformPoint(_faceHer[i]); wm += _faceConvRef.TransformPoint(_faceConv[i]); }
            xm /= n; wm /= n;
            var head = _faceConvRef.position;
            var a = xm - _faceScale * (wm - head);
            _faceAnchor = _faceRef.InverseTransformPoint(a);
            _faceTurn = Quaternion.Inverse(_faceRef.rotation) * _faceConvRef.rotation;
            float sum = 0f;
            for (int i = 0; i < n; i++) sum += (_faceRef.TransformPoint(_faceHer[i]) - (a + _faceScale * (_faceConvRef.TransformPoint(_faceConv[i]) - head))).magnitude * 1000f;
            FaceRefits++;
            FaceRefitDeg = Mathf.Max(FaceRefitDeg, deg);
            FaceRefitMm = sum / n;
        }

        // the middle of the vertices each face bone carries alone (95 % of the weight or more), hers and the outfit's, from the meshes as bound
        // (each bone's bind), so the fit does not hang on the pose, face shapes or skinning of the moment it is taken; their
        // rest places give the fit: her face as the outfit's moved and scaled, the scale from the spread of those places about their middle
        void FitFace(List<SkinnedMeshRenderer> conv)
        {
            _faceFit = false;
            _faceRigid = false;
            FaceFitNote = "";
            var face = _mirrors.FindAll(m => m.Move);
            if (face.Count == 0) return;
            try
            {
                var herRef = new Dictionary<Mirror, Vector3>();
                var convRef = new Dictionary<Mirror, Vector3>();
                var herBy = new HashSet<string>();
                var convBy = new HashSet<string>();
                var herFrames = new Dictionary<Transform, Matrix4x4>();
                var convFrames = new Dictionary<Transform, Matrix4x4>();
                var herPts = BonePoints(_own, face, true, herRef, herBy, herFrames);
                var convPts = BonePoints(conv, face, false, convRef, convBy, convFrames);
                var pairs = new List<Mirror>();
                foreach (var m in face)
                {
                    m.HasPt = false;
                    if (!herPts.TryGetValue(m, out var hp) || !convPts.TryGetValue(m, out var cp)) continue;
                    m.HerPt = hp;
                    m.ConvPt = cp;
                    m.HasPt = true;
                    pairs.Add(m);
                }
                _faceRef = Most(pairs, m => m.HerRef);
                _faceConvRef = Most(pairs, m => m.ConvRef);
                var use = pairs.FindAll(m => m.HerRef == _faceRef && m.ConvRef == _faceConvRef);
                if (use.Count < 3)
                {
                    FaceFitNote = $"face fit: {use.Count} face bones carry vertices on both heads ({herPts.Count} on hers, {convPts.Count} on the outfit's), turned about her head joint";
                    return;
                }
                var xs = new List<Vector3>();
                var ws = new List<Vector3>();
                Vector3 xm = Vector3.zero, wm = Vector3.zero;
                // both heads' points through their meshes' own binds where every pair has them; else through the bones' rests
                // each head on its own: the outfit's bones' places in its anchor are taken at bind already (ConvPos, ConvRot), hers are rests
                bool herBind = use.TrueForAll(m => herRef.ContainsKey(m)), convBind = use.TrueForAll(m => convRef.ContainsKey(m));
                foreach (var m in use)
                {
                    var x = herBind ? m.HerRef.TransformPoint(herRef[m]) : m.HerRef.TransformPoint(m.HerRest.MultiplyPoint3x4(m.HerPt));
                    var w = convBind ? m.ConvRef.TransformPoint(convRef[m]) : m.ConvRef.TransformPoint(m.ConvPos + m.ConvRot * m.ConvPt);
                    xs.Add(x); ws.Add(w); xm += x; wm += w;
                }
                xm /= use.Count; wm /= use.Count;
                double sx = 0, sw = 0;
                for (int i = 0; i < use.Count; i++) { sx += (xs[i] - xm).sqrMagnitude; sw += (ws[i] - wm).sqrMagnitude; }
                float raw = sw > 1e-12 ? (float)Math.Sqrt(sx / sw) : 1f;
                _faceScale = Mathf.Clamp(raw, 0.6f, 1.6f);
                var head = _faceConvRef.position;
                var a = xm - _faceScale * (wm - head);
                _faceAnchor = _faceRef.InverseTransformPoint(a);
                float worst = 0f, sum = 0f;
                string worstName = "";
                for (int i = 0; i < use.Count; i++)
                {
                    float r = (xs[i] - (a + _faceScale * (ws[i] - head))).magnitude * 1000f;
                    sum += r;
                    if (r > worst) { worst = r; worstName = use[i].Her.name; }
                }
                // the fit is taken before the retarget has turned her head for the first time, so the two heads need not stand turned as they
                // will in play (the same RE4 Ada raid came out 0.4 mm once and 20.4 the next run): each place is kept in its own head's frame
                // and the anchor taken again whenever the two heads stand turned otherwise than when it was last taken (FaceRefit)
                _faceHer.Clear(); _faceConv.Clear();
                for (int i = 0; i < use.Count; i++) { _faceHer.Add(_faceRef.InverseTransformPoint(xs[i])); _faceConv.Add(_faceConvRef.InverseTransformPoint(ws[i])); }
                _faceTurn = Quaternion.Inverse(_faceRef.rotation) * _faceConvRef.rotation;
                FaceRefits = 0; FaceRefitDeg = 0f; FaceRefitMm = sum / use.Count;
                // CCC 0.4.8: the fit with a turn, head frame to head frame (FaceRigid), kept when it lays the places closer
                {
                    Vector3 hm = Vector3.zero, cm = Vector3.zero;
                    for (int i = 0; i < use.Count; i++) { hm += _faceHer[i]; cm += _faceConv[i]; }
                    hm /= use.Count; cm /= use.Count;
                    double sh = 0, sc = 0;
                    for (int i = 0; i < use.Count; i++) { sh += (_faceHer[i] - hm).sqrMagnitude; sc += (_faceConv[i] - cm).sqrMagnitude; }
                    float sr = Mathf.Clamp(sc > 1e-12 ? (float)Math.Sqrt(sh / sc) : 1f, 0.6f, 1.6f);
                    var turn = BestTurn(_faceHer, _faceConv, hm, cm);
                    var b0 = hm - sr * (turn * cm);
                    float rs = 0f;
                    for (int i = 0; i < use.Count; i++) rs += (_faceHer[i] - (sr * (turn * _faceConv[i]) + b0)).magnitude * 1000f;
                    rs /= use.Count;
                    FaceRigidDeg = Quaternion.Angle(Quaternion.identity, turn);
                    FaceRigidMm = rs;
                    _faceRigid = rs < sum / use.Count || rs < 2f;
                    if (_faceRigid) { _faceR = turn; _faceB = b0; _faceScale = sr; }
                }
                string space = $"in the world as the heads stand at set-up ({sum / use.Count:0.0} mm), taken again in play as they turn";
                var gap = Quaternion.Inverse(Anchor.rotation) * (a - _faceRef.position) * 1000f;
                // each pair, in its own head's frame, mm: hers / the outfit's (to tell which side moves between scenes)
                var pts = new List<string>();
                for (int i = 0; i < use.Count; i++)
                {
                    var hx = _faceRef.InverseTransformPoint(xs[i]) * 1000f;
                    var cw = _faceConvRef.InverseTransformPoint(ws[i]) * 1000f;
                    pts.Add($"{use[i].Her.name} ({hx.x:0},{hx.y:0},{hx.z:0})/({cw.x:0},{cw.y:0},{cw.z:0})");
                }
                _faceFit = true;
                FaceFitNote = $"face fit: {use.Count} face bones carry vertices on both heads; her face is {raw:0.000} of the outfit's (used {_faceScale:0.000}); " +
                              $"the outfit's head joint stands at ({gap.x:0.0}, {gap.y:0.0}, {gap.z:0.0}) mm off hers on her face (across, up, forward); " +
                              $"places apart after the fit {sum / use.Count:0.0} mm on average, worst {worst:0.0} ({worstName}), taken {space}; " +
                              $"with a turn of {FaceRigidDeg:0.0} deg between the heads' frames {FaceRigidMm:0.0} mm ({(_faceRigid ? "used: her face bones follow in her head's frame" : "not used")}); " +
                              $"hers through {(herBind ? $"her {_faceRef.name}'s bind" : $"her bones' rests ({herRef.Count} of {herPts.Count} by her {_faceRef.name})")} [{string.Join(", ", herBy)}], " +
                              $"the outfit's through {(convBind ? $"its {_faceConvRef.name}'s bind" : $"its bones' binds in {_faceConvRef.name} ({convRef.Count} of {convPts.Count} by it)")} [{string.Join(", ", convBy)}]; " +
                              $"points hers/the outfit's in each head, mm: {string.Join(" ", pts)}";
            }
            catch (Exception e) { _faceFit = false; FaceFitNote = "face fit failed, turned about her head joint: " + e.Message; }
        }

        static Transform Most(List<Mirror> ms, Func<Mirror, Transform> f)
        {
            var n = new Dictionary<Transform, int>();
            Transform best = null;
            int top = 0;
            foreach (var m in ms)
            {
                var t = f(m);
                if (t == null) continue;
                n[t] = (n.TryGetValue(t, out var c) ? c : 0) + 1;
                if (n[t] > top) { top = n[t]; best = t; }
            }
            return best;
        }

        // for each face bone, the middle of the vertices it carries alone, in that bone's own frame through its bind (at least 8 of them).
        // Through 0.10.8 the meshes were baked at the set-up and the middles taken in the world: in the hideout that fit came out 20 mm apart
        // on average where the raid's was 0.4 mm, for the same character and bundle.
        // inRef: the same middles in the frame of the bone's ref (her head, the outfit's head) at its bind, from that mesh's own binds, where
        // the ref or a bone above it is among the mesh's bones: no face bone's rest place comes in. through: the bones those frames came by. RE4 Ada's bundle has face bones whose rest is not their bind, and through
        // the bones' rests that fit came out 20 mm apart (the outfit's head joint 65 mm forward of hers).
        static Dictionary<Mirror, Vector3> BonePoints(List<SkinnedMeshRenderer> smrs, List<Mirror> face, bool her, Dictionary<Mirror, Vector3> inRef = null,
                                                      HashSet<string> through = null, Dictionary<Transform, Matrix4x4> refFrames = null)
        {
            var rsum = new Dictionary<Mirror, Vector3>();
            var rcount = new Dictionary<Mirror, int>();
            var byBone = new Dictionary<Transform, Mirror>();
            foreach (var m in face)
            {
                var t = her ? m.Her : m.Conv;
                if (t != null && !byBone.ContainsKey(t)) byBone[t] = m;
            }
            var sum = new Dictionary<Mirror, Vector3>();
            var count = new Dictionary<Mirror, int>();
            // each ref's frame from mesh space, by the first mesh that carries the ref or a bone above it; a mesh carrying neither
            // (a lid or lash mesh bound to face bones only) takes it from there: one character's meshes share one mesh space at bind.
            // spread: how far the ref's place in mesh space differs between the meshes that carry it, mm (that sharing, checked)
            var shared = new Dictionary<Transform, Matrix4x4>();
            var placeOf = new Dictionary<Transform, Vector3>();
            float spread = 0f;
            int borrowed = 0;
            var refs = new HashSet<Transform>();
            if (inRef != null) foreach (var m in face) { var rf = her ? m.HerRef : m.ConvRef; if (rf != null) refs.Add(rf); }
            Dictionary<Transform, Matrix4x4> FramesOf(SkinnedMeshRenderer s)
            {
                var f = new Dictionary<Transform, Matrix4x4>();
                var bs = s.bones;
                var bp = s.sharedMesh.bindposes;
                var ix = new Dictionary<Transform, int>();
                for (int i = 0; i < bs.Length && i < bp.Length; i++) if (bs[i] != null && !ix.ContainsKey(bs[i])) ix[bs[i]] = i;
                foreach (var rf in refs)
                {
                    int ai = -1;
                    for (var t = rf; t != null && ai < 0; t = t.parent) if (ix.TryGetValue(t, out var ti)) ai = ti;
                    if (ai < 0) continue;
                    f[rf] = bs[ai] == rf ? bp[ai] : rf.worldToLocalMatrix * bs[ai].localToWorldMatrix * bp[ai];
                    if (through != null) through.Add(bs[ai] == rf ? rf.name : $"{rf.name} by {bs[ai].name}");
                }
                return f;
            }
            foreach (var s in smrs)
            {
                if (s == null || s.sharedMesh == null || refs.Count == 0) continue;
                foreach (var kv in FramesOf(s))
                {
                    var place = kv.Value.inverse.MultiplyPoint3x4(Vector3.zero);
                    if (!shared.ContainsKey(kv.Key)) { shared[kv.Key] = kv.Value; placeOf[kv.Key] = place; }
                    else spread = Mathf.Max(spread, (place - placeOf[kv.Key]).magnitude * 1000f);
                }
            }
            foreach (var s in smrs)
            {
                if (s == null || s.sharedMesh == null) continue;
                var bones = s.bones;
                var bind = s.sharedMesh.bindposes;
                var at = new Mirror[bones.Length];
                bool any = false;
                for (int i = 0; i < bones.Length && i < bind.Length; i++)
                    if (bones[i] != null && byBone.TryGetValue(bones[i], out var m)) { at[i] = m; any = true; }
                if (!any) continue;
                var w = s.sharedMesh.boneWeights;
                if (w == null || w.Length == 0) continue;
                // the conversion's head ships with no CPU copy of its positions (its weights are kept): read them from the GPU
                var v = MeshRead.Positions(s.sharedMesh);
                if (v == null || v.Length != w.Length) continue;
                var frames = inRef != null ? FramesOf(s) : null;
                bool lent = false;
                for (int k = 0; k < v.Length; k++)
                {
                    var bw = w[k];
                    if (bw.weight0 < 0.95f || bw.boneIndex0 < 0 || bw.boneIndex0 >= at.Length || bw.boneIndex0 >= bind.Length) continue;
                    var mm = at[bw.boneIndex0];
                    if (mm == null) continue;
                    sum[mm] = (sum.TryGetValue(mm, out var acc) ? acc : Vector3.zero) + bind[bw.boneIndex0].MultiplyPoint3x4(v[k]);
                    count[mm] = (count.TryGetValue(mm, out var c) ? c : 0) + 1;
                    var rf = her ? mm.HerRef : mm.ConvRef;
                    if (inRef != null && rf != null)
                    {
                        // the ref itself where the mesh has it; else the nearest bone above it that the mesh has (RE4 Ada's face bones hang
                        // from FacialDef_Face, which no mesh is bound to): the mesh as bound, carried by that bone, then read in the ref's frame;
                        // else the frame another of the character's meshes gives
                        Matrix4x4 fr;
                        bool has = frames.TryGetValue(rf, out fr);
                        if (!has && shared.TryGetValue(rf, out fr)) { has = true; lent = true; }
                        if (has)
                        {
                            rsum[mm] = (rsum.TryGetValue(mm, out var racc) ? racc : Vector3.zero) + fr.MultiplyPoint3x4(v[k]);
                            rcount[mm] = (rcount.TryGetValue(mm, out var rc) ? rc : 0) + 1;
                        }
                    }
                }
                if (lent) borrowed++;
                if (through != null) through.Add($"mesh {s.name} {v.Length} vertices {(s.sharedMesh.isReadable ? "cpu" : "gpu")}");
            }
            if (refFrames != null) foreach (var kv in shared) refFrames[kv.Key] = kv.Value;
            if (through != null && inRef != null && (borrowed > 0 || spread > 0f)) through.Add($"{borrowed} mesh(es) by another's frame; meshes apart up to {spread:0.0} mm");
            var res = new Dictionary<Mirror, Vector3>();
            foreach (var kv in count) if (kv.Value >= 8) res[kv.Key] = sum[kv.Key] / kv.Value;
            // a bone's middle in its ref's frame only where every one of its vertices was taken that way
            if (inRef != null) foreach (var kv in rcount) if (res.ContainsKey(kv.Key) && kv.Value == count[kv.Key]) inRef[kv.Key] = rsum[kv.Key] / kv.Value;
            return res;
        }

        // her face against the outfit's, now, in millimetres (worst face bone): the middle of each face bone's own vertices on her against
        // where the outfit's moved vertices land on her through the fit; before: the same with the bone placed by the 0.10.4-0.10.7 rule
        public string FaceErrWorst = "";
        public bool FaceFitted => _faceFit;
        public void FaceError(out float now, out float before, out float turned)
        {
            now = before = turned = 0f;
            if (!_faceFit) return;
            var a = _faceRef.TransformPoint(_faceAnchor);
            foreach (var m in _mirrors)
            {
                if (!m.Move || !m.HasPt || m.HerRef != _faceRef || m.ConvRef != _faceConvRef || m.Conv == null || m.Her == null) continue;
                var target = a + _faceScale * (m.Conv.TransformPoint(m.ConvPt) - m.ConvRef.position);
                var mine = m.Her.TransformPoint(m.HerPt);
                var dw = m.Conv.rotation * Quaternion.Inverse(m.ConvRef.rotation * m.ConvRot);
                float deg = Quaternion.Angle(Quaternion.identity, dw);
                float e = (mine - target).magnitude * 1000f;
                float b = (FaceAtHead(m, dw) + (mine - m.Her.position) - target).magnitude * 1000f;
                if (e > now) now = e;
                if (b > before) { before = b; FaceErrWorst = $"{m.Her.name} {b:0.0} mm by the head joint, {e:0.0} mm now, turned {deg:0} deg"; }
                turned = Mathf.Max(turned, deg);
            }
        }

        // each of her bones turned (and, for the face, moved) off its rest as the outfit's is off its own, in the world
        // CCC 1.0.8: the anchors' places, read once per call. No anchor is a mirrored bone (HerRef skips them, ConvRef is the outfit's),
        // so none moves while the mirrors are set. Each mirror read its two anchors' world turn and place again (221 on RE4 Ada, 0.40
        // ms a frame), and set its bone's turn and place one after the other (each one dirtying the bone's children)
        struct RefPose { public Transform T; public Quaternion R; public Vector3 P; public Matrix4x4 M; }
        RefPose[] _refs = new RefPose[8];
        int _refN;

        int RefOf(Transform t)
        {
            for (int i = 0; i < _refN; i++) if (ReferenceEquals(_refs[i].T, t)) return i;
            if (_refN == _refs.Length) Array.Resize(ref _refs, _refN * 2);
            t.GetPositionAndRotation(out var p, out var r);
            _refs[_refN] = new RefPose { T = t, R = r, P = p, M = t.localToWorldMatrix };
            return _refN++;
        }

        void ApplyMirrors()
        {
            bool rigid = _faceFit && _faceRigid && _faceRef != null && _faceConvRef != null;
            if (_faceFit && !rigid && _faceRef != null && _faceConvRef != null) FaceRefit();
            _refN = 0;
            int faceH = -1, faceC = -1;
            Matrix4x4 faceCInv = Matrix4x4.identity;
            Vector3 anchorW = Vector3.zero;
            if (_faceRef != null && _faceConvRef != null)
            {
                faceH = RefOf(_faceRef); faceC = RefOf(_faceConvRef);
                faceCInv = _refs[faceC].M.inverse;
                anchorW = _refs[faceH].M.MultiplyPoint3x4(_faceAnchor);
            }
            for (int i = 0; i < _mirrors.Count; i++)
            {
                var m = _mirrors[i];
                if (m.Conv == null || m.ConvRef == null || m.Her == null) continue;
                if (rigid && m.Move && m.HerRef == _faceRef && m.ConvRef == _faceConvRef) { FaceRigid(m, _refs[faceH], _refs[faceC], faceCInv); continue; }
                // the index first: RefOf may grow _refs, and _refs[RefOf(..)] reads the array before the index
                int hi = RefOf(m.HerRef), ci = RefOf(m.ConvRef);
                var h = _refs[hi];
                var c = _refs[ci];
                m.Conv.GetPositionAndRotation(out var convP, out var convR);
                var dw = convR * Quaternion.Inverse(c.R * m.ConvRot);
                var rot = dw * (h.R * m.HerRot);
                if (!m.Move) { m.Her.rotation = rot; continue; }
                var herRest = h.M.MultiplyPoint3x4(m.HerPos);
                Vector3 pos;
                if (m.InPlace) pos = herRest;
                else
                {
                    var convRest = c.M.MultiplyPoint3x4(m.ConvPos);
                    if (_faceFit && m.HerRef == _faceRef && m.ConvRef == _faceConvRef)
                    {
                        var off = herRest - (anchorW + _faceScale * (convRest - c.P));
                        pos = herRest + _faceScale * (convP - convRest) + (dw * off - off);
                    }
                    else
                    {
                        var off = (herRest - h.P) - (convRest - c.P);
                        pos = herRest + (convP - convRest) + (dw * off - off);
                    }
                }
                m.Her.SetPositionAndRotation(pos, rot);
            }
            _mirrored = true;
        }

        // FaceRigid with the two heads' places as read for this call (the same sums)
        void FaceRigid(Mirror m, RefPose h, RefPose c, Matrix4x4 cInv)
        {
            var hc = c.R;
            var qd = Quaternion.Inverse(hc) * (m.Conv.rotation * Quaternion.Inverse(hc * m.ConvRot)) * hc;
            var qh = _faceR * qd * Quaternion.Inverse(_faceR);
            var rot = h.R * qh * m.HerRot;
            if (m.InPlace) { m.Her.SetPositionAndRotation(h.M.MultiplyPoint3x4(m.HerPos), rot); return; }
            var y = Quaternion.Inverse(_faceR) * (m.HerPos - _faceB) / _faceScale;
            var now = cInv.MultiplyPoint3x4(m.Conv.position);
            var y2 = qd * (y - m.ConvPos) + now;
            m.Her.SetPositionAndRotation(h.M.MultiplyPoint3x4(_faceScale * (_faceR * y2) + _faceB), rot);
        }

        void MirrorsOff()
        {
            if (!_mirrored) return;
            foreach (var m in _mirrors)
                if (m.Her != null) { m.Her.localRotation = m.HerLocalRot; if (m.Move) m.Her.localPosition = m.HerLocalPos; }
            _mirrored = false;
        }

        // ---------------------------------------------------------------- her materials as the outfit's

        List<SkinnedMeshRenderer> AllOwn()
        {
            var l = new List<SkinnedMeshRenderer>(_own);
            if (_fp != null) l.AddRange(_fp.Own);
            return l;
        }

        List<Renderer> OutfitRenderers()
        {
            var l = new List<Renderer>(_hide);
            l.AddRange(_feet);
            l.AddRange(_hands);
            return l;
        }

        Dictionary<string, Material> OutfitMaterials()
        {
            var then = new List<Renderer>(_hands);
            then.AddRange(_feet);
            return LookMatch.Templates(_hide, then);
        }

        void BuildLook()
        {
            var own = AllOwn();
            foreach (var s in own) if (s != null) _herMats[s] = s.sharedMaterials;
            // a bundle built on the conversion: those renderers draw with the conversion's own materials and layers
            _borrowed = LookMatch.Borrow(own, OutfitRenderers(), _lookObjs, _root, _fp != null ? _fp.Own : null);
            _borrowedSet.Clear();
            foreach (var b in _borrowed) _borrowedSet.Add(b.Her);
            if (_borrowed.Count > 0)
            {
                int sections = 0;
                foreach (var b in _borrowed) sections += b.Names.Length;
                var names = new SortedSet<string>();
                foreach (var b in _borrowed) foreach (var n in b.Names) names.Add(n);
                RetargetPlugin.Log.LogInfo($"{Name}: {_borrowed.Count} of her renderers draw with the conversion's own materials, {sections} sections ({string.Join(", ", names)})");
            }
            var t = OutfitMaterials();
            if (t.Count == 0) { RetargetPlugin.Log.LogInfo($"{Name}: the outfit has no materials to match, hers keep the bundle's values"); return; }
            int v = LookMatch.Values(own, t, _lookMade, _borrowedSet);
            int l = LookMatch.Light(own, t, _lookObjs, _borrowedSet);
            foreach (var s in own) if (s != null) _lookMats[s] = s.sharedMaterials;
            _lookBuilt = true;
            RetargetPlugin.Log.LogInfo($"{Name}: {v} of her materials took the outfit's values (from its {string.Join(", ", t.Keys)}), {l} skin sections took its lamp layer");
        }

        // her materials as the outfit's (on), or as her bundle has them (off)
        public void Look(bool on)
        {
            if (!_lookBuilt) return;
            foreach (var kv in on ? _lookMats : _herMats) if (kv.Key != null) kv.Key.sharedMaterials = kv.Value;
            if (on) LookMatch.Values(AllOwn(), OutfitMaterials(), _lookMade, _borrowedSet);
        }
    }
}
