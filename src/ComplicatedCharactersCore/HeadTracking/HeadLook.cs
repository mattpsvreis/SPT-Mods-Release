// One per PlayerBody. Each frame, after the game has animated and turned the head, it picks what the character looks at
// and adds a turn to the chest, neck and head bones. The turn is measured from the game's own head direction, so the
// game's look (aiming, the camera's pitch) stays underneath. At the end of each frame, after drawing, the turn is taken off
// each bone again as a local delta, so a turn never piles up or leaks into the next frame's game pose, even when something
// else moved the bone after it, and when head tracking stops the bones are the game's again.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using EFT;
using UnityEngine;
using Random = UnityEngine.Random;

namespace ComplicatedCharactersCore.HeadTracking
{
    [DefaultExecutionOrder(30800)]
    public sealed class HeadLook : MonoBehaviour
    {
        public HeadLook(System.IntPtr pointer) : base(pointer) { }

        public static readonly List<HeadLook> All = new List<HeadLook>();

        internal PlayerBody Body;
        internal Player Player;
        internal bool Menu;
        internal Transform Chest, Neck, Head;
        readonly Transform[] _t = new Transform[3];
        readonly Quaternion[] _base = new Quaternion[3], _wrote = new Quaternion[3], _delta = new Quaternion[3];
        readonly bool[] _has = new bool[3];

        // The head's and chest's facing and up, in their own local space. Found once and shared: every EFT body has the same
        // skeleton. From a menu character (it faces the menu camera when shown) or a standing player (its facing).
        internal static bool Calibrated;
        internal static Vector3 HeadFwdL, HeadUpL, ChestFwdL, ChestUpL;
        internal static string CalibratedBy = "";
        static Vector3 _sHF, _sHU, _sCF, _sCU;
        static int _sN;

        // shown to EyeLook and the test aid
        internal bool Active;
        internal bool HasEyeTarget;
        internal Vector3 EyeTarget;
        internal float EyeWeight;
        internal float OffYaw, OffPitch, AnimYaw, AnimPitch, WantYaw, WantPitch, Weight;
        internal string Mode = "-";
        internal Camera ViewCam;
        internal UnityEngine.UI.RawImage Picture;   // the picture on screen that shows ViewCam's render (menu characters)
        internal bool PictureNear;                  // Picture is the closest picture among the character's UI parents, not by texture
        internal float NextPicture;
        string _mouseWhy = "";
        int _mouseWhyLogs;
        internal float AppliedYaw, AppliedPitch;
        internal float ChestWorldYaw, HeadWorldYaw;   // before the turn, in the world: for the test aid

        float _yawVel, _pitchVel;
        internal float Yield = 1f;   // 1 = turn as wanted; less while the game itself turns the head far (its own glance)
        float _nextFind, _nextPick, _nextLoot, _nextCam;
        bool _logged;

        void Awake()
        {
            Body = GetComponent<PlayerBody>();
            All.Add(this);
            HookDraws();
        }

        Coroutine _loop;

        void OnEnable() => _loop = StartCoroutine(EndOfFrame());

        // after every camera has drawn: take this frame's turn back off
        IEnumerator EndOfFrame()
        {
            var wait = new WaitForEndOfFrame();
            while (true)
            {
                yield return wait;
                Undo(true);
            }
        }

        // a disabled component keeps its coroutines running, so the loop is stopped here and started again on enable
        void OnDisable()
        {
            if (_loop != null) { StopCoroutine(_loop); _loop = null; }
            Undo();
        }

        void OnDestroy()
        {
            Undo();
            All.Remove(this);
            if (_redoCounted) { _redoCounted = false; _redoBodies--; }   // CCC 1.0.8: no longer walked by the draw hooks
            Unhook();
        }

        float _findGap = 0.5f, _nextParent;
        float _menuSince;   // CCC 1.0.8: since when Menu has held (a body later put under its player is Menu up to 0.5 s)

        bool Find()
        {
            if (Head != null && Neck != null && Chest != null)
            {
                // a body set up before it was put under its player looks like a menu character at first: check again
                if (Menu && Time.unscaledTime >= _nextParent)
                {
                    _nextParent = Time.unscaledTime + 0.5f;
                    var p = GetComponentInParent<Player>();
                    if (p != null) { Player = p; Menu = false; ViewCam = null; Hook(); }
                }
                return true;
            }
            if (Time.unscaledTime < _nextFind) return false;
            // the game's own bone table first; a name search only if it has none; retries slow down for a body without them
            _nextFind = Time.unscaledTime + _findGap;
            _findGap = Mathf.Min(_findGap * 2f, 8f);
            Player = GetComponentInParent<Player>();
            if (Player == null && !Menu) _menuSince = Time.unscaledTime;   // CCC 1.0.8: when it became a menu body
            Menu = Player == null;
            // CCC 1.0.8: explicit checks: `??` takes a destroyed bone for a real one
            Chest = Bodies.Bone(Body, "Base HumanSpine3");
            if (Chest == null) Chest = Bone("Base HumanSpine3");
            Neck = Bodies.Bone(Body, "Base HumanNeck");
            if (Neck == null) Neck = Bone("Base HumanNeck");
            Head = Bodies.Bone(Body, "Base HumanHead");
            if (Head == null) Head = Bone("Base HumanHead");
            if (Head == null || Neck == null || Chest == null) return false;
            _t[0] = Chest; _t[1] = Neck; _t[2] = Head;
            _findGap = 0.5f;
            Hook();
            return true;
        }

        EyeLook _eyeLook;
        internal EyeLook Eyes => _eyeLook != null ? _eyeLook : (_eyeLook = GetComponent<EyeLook>());
        internal Tier Tier = Tier.Full;

        Transform Bone(string name)
        {
            var q = new Queue<Transform>();
            q.Enqueue(transform);
            while (q.Count > 0)
            {
                var t = q.Dequeue();
                if (t.name == name) return t;
                int childCount = t.childCount;
                for (int i = 0; i < childCount; i++) q.Enqueue(t.GetChild(i));
            }
            return null;
        }

        // ------------------------------------------------------------------ who is tracked

        internal string Who => Menu ? "menu" : Player.IsYourPlayer ? "own" : Player.IsAI ? "bot" : "player";

        bool Wanted()
        {
            if (!HT.On.Value || CccApi.MasterOff || PreviewHold.On) return false;
            if (Menu) return HT.Menu.Value;
            if (Player.HealthController == null || !Player.HealthController.IsAlive) return false;
            if (Player.IsYourPlayer) return HT.Own.Value && CameraAway();
            if (Player.IsAI) return HT.Bots.Value && Near();
            return HT.Others.Value && Near();
        }

        bool Near()
        {
            var cam = Camera.main;
            return cam == null || (cam.transform.position - Head.position).sqrMagnitude < HT.Distance.Value * HT.Distance.Value;
        }

        // the own player only while a camera that draws its head's layer is more than half a metre from the head
        // (third person, photo mode, picture cameras); never in first person, where the camera sits on the head
        static Camera[] _cams = new Camera[8];
        static int _camCount, _camFrame = -1;
        int _layer = -1;
        Camera _awayCam;

        bool CameraAway()
        {
            if (TestControl.ForceAway) return true;
            if (_layer < 0)
            {
                var r = Body != null ? Body.GetComponentInChildren<SkinnedMeshRenderer>() : null;
                _layer = r != null ? r.gameObject.layer : gameObject.layer;
            }
            if (_camFrame != Time.frameCount)
            {
                _camFrame = Time.frameCount;
                if (Camera.allCamerasCount > _cams.Length) _cams = new Camera[Camera.allCamerasCount * 2];
                _camCount = Camera.GetAllCameras(_cams);
            }
            var at = Head.position;
            int mask = 1 << _layer;
            // 0.4.1: a camera beyond the look-around distance does not count (the hideout's overview camera is hundreds of metres
            // from the body the game parks out of sight)
            float far = HT.Distance.Value * HT.Distance.Value;
            // 0.2.3: the camera the player looks through decides. In first person it sits on the head, and then no other camera
            // counts: a camera drawing a picture (a preview, a scope, a reflection) or one of another mod made the own player
            // look around in first person in the hideout, which turned the chest under the first-person view, so the gun and
            // hands swung about in front of the camera instead of following the body
            var main = Camera.main;
            if (main != null && main.isActiveAndEnabled && main.targetTexture == null)
            {
                float d = (main.transform.position - at).sqrMagnitude;
                bool away = (main.cullingMask & mask) != 0 && d > 0.25f && d < far;
                if (away && _awayCam != main) { _awayCam = main; CccPlugin.Log.LogInfo($"Head Tracking: your character is seen from outside through camera '{main.name}' ({Mathf.Sqrt(d):0.0} m from the head): it looks around"); }
                if (!away) Inside(main.name);
                return away;
            }
            // no main camera: a camera drawing to the screen (not into a picture) away from the head
            for (int i = 0; i < _camCount; i++)
            {
                var c = _cams[i];
                float d = c != null ? (c.transform.position - at).sqrMagnitude : 0f;
                if (c != null && c.enabled && c.targetTexture == null && (c.cullingMask & mask) != 0 && d > 0.25f && d < far)
                {
                    if (_awayCam != c) { _awayCam = c; CccPlugin.Log.LogInfo($"Head Tracking: your character is seen from outside through camera '{c.name}' (no main camera): it looks around"); }
                    return true;
                }
            }
            Inside("none");
            return false;
        }

        // logs the end of a look from outside once
        void Inside(string cam)
        {
            if (_awayCam == null) return;
            _awayCam = null;
            CccPlugin.Log.LogInfo($"Head Tracking: your character is no longer seen from outside (camera '{cam}'): left alone");
        }

        // ------------------------------------------------------------------ busy: aiming, shooting, reloading, sprinting, combat

        static readonly EventInfo HitEvent = typeof(Player).GetEvent("BeingHitAction");
        static Func<Action, Delegate> _makeHit;
        Delegate _onHit;
        Player _hooked;
        float _lastHit = -999f;

        void Hook()
        {
            if (Player == null || _hooked == Player || HitEvent == null) return;
            Unhook();
            try
            {
                if (_makeHit == null)
                {
                    // built once for every body: a handler of the event's own type that calls the given action
                    var inv = HitEvent.EventHandlerType.GetMethod("Invoke");
                    var ps = inv.GetParameters().Select(p => Expression.Parameter(p.ParameterType)).ToArray();
                    var a = Expression.Parameter(typeof(Action));
                    _makeHit = Expression.Lambda<Func<Action, Delegate>>(Expression.Lambda(HitEvent.EventHandlerType, Expression.Invoke(a), ps), a).Compile();
                }
                _onHit = _makeHit(() => _lastHit = Time.time);
                HitEvent.AddEventHandler(Player, _onHit);
                _hooked = Player;
            }
            catch (Exception e) { CccPlugin.Log.LogWarning("Head Tracking: hits not followed: " + e.Message); }
        }

        void Unhook()
        {
            if (_hooked != null && _onHit != null) { try { HitEvent.RemoveEventHandler(_hooked, _onHit); } catch (Exception) { } }
            _hooked = null; _onHit = null;
        }

        internal string BusyWhy = "";

        bool Busy()
        {
            BusyWhy = "";
            if (Menu)
            {
                var page = FemPage.HoldFor(Body);
                if (page == "sculpting") BusyWhy = "Reshape page: sculpting";
                else if (page == "turning") BusyWhy = "Reshape page: turning";
                return BusyWhy.Length > 0;
            }
            var hc = Player.HandsController;
            var fc = hc as Player.FirearmController;
            if (hc != null && hc.IsAiming) BusyWhy = "aiming";
            else if (fc != null && fc.IsInReloadOperation()) BusyWhy = "reloading";
            else if (Player.IsSprintEnabled) BusyWhy = "sprinting";
            else if (Time.time - Interest.LastShotBy(Player) < HT.Calm.Value) BusyWhy = "shot";
            else if (Time.time - _lastHit < HT.Calm.Value) BusyWhy = "hit";
            return BusyWhy.Length > 0;
        }

        // ------------------------------------------------------------------ what to look at

        sealed class Pick
        {
            public string Kind;
            public int Key;
            public Player Who;
            public Ev Ev;
            public Vector3 Point;
            public float Score, Since;
        }

        Pick _pick;
        float _dwell, _awayUntil;
        readonly Dictionary<int, float> _bored = new Dictionary<int, float>();
        readonly List<int> _keys = new List<int>();
        bool _lootFound;
        Vector3 _loot;
        int _lootId;

        Vector3 PointOf(Pick p)
        {
            // CCC 1.0.8: a picked player that was destroyed (Unity's null) is looked at where it was last seen, and never
            // asked for its head (which threw); it counts as gone at the next choice
            if ((object)p.Who != null)
            {
                if (p.Who != null) p.Point = Interest.HeadOf(p.Who);
                return p.Point;
            }
            return p.Ev != null ? p.Ev.Where : p.Point;
        }

        void Choose(Vector3 eyes, Vector3 fwd)
        {
            if (Time.time < _nextPick) return;
            _nextPick = Time.time + 0.2f;
            _keys.Clear();
            _keys.AddRange(_bored.Keys);
            foreach (var k in _keys)
            {
                float v = _bored[k] * 0.96f;
                if (_pick != null && _pick.Key == k) v = _bored[k];
                if (v < 0.05f) _bored.Remove(k); else _bored[k] = v;
            }
            Pick best = null;
            void Offer(string kind, int key, Player who, Ev ev, Vector3 point, float score, bool urgent)
            {
                if (score <= 0f) return;
                if (_bored.TryGetValue(key, out var b)) score /= 1f + b / 3f;
                if (!urgent && Time.time < _awayUntil) return;
                if (best == null || score > best.Score) best = new Pick { Kind = kind, Key = key, Who = who, Ev = ev, Point = point, Score = score, Since = Time.time };
            }
            float speed = Player.Velocity.magnitude;
            if (HT.Sounds.Value)
                foreach (var e in Interest.Events)
                {
                    if (e.Who == Player) continue;
                    float d = Vector3.Distance(e.Where, eyes), age = Time.time - e.Time;
                    switch (e.Kind)
                    {
                        case EvKind.Shot: if (d < 60f && age < 2.5f) Offer("gunshot", 1000000 + e.Id, null, e, e.Pos, 3f * (1f - d / 60f) + 0.5f, true); break;
                        case EvKind.Grenade: if (d < 30f && e.Follow != null) Offer("grenade", 1000000 + e.Id, null, e, e.Pos, 4f, true); break;
                        case EvKind.Voice: if (d < 15f && age < 3f) Offer("voice", e.Who != null ? e.Who.GetInstanceID() : e.Id, e.Who, null, e.Pos, 2f * (1f - d / 15f) + 0.5f, true); break;
                    }
                }
            foreach (var p in Interest.Players)
            {
                if (p == Player || p == null) continue;
                var at = Interest.HeadOf(p);
                var to = at - eyes;
                float d = to.magnitude;
                if (d > 10f || d < 0.2f) continue;
                bool front = Vector3.Angle(fwd, new Vector3(to.x, 0f, to.z)) < 100f;
                float moving = p.Velocity.magnitude;
                if (HT.Sounds.Value && moving > 1.5f && d < 6f) Offer("footsteps", p.GetInstanceID(), p, null, at, 0.8f * (1f - d / 6f) + 0.2f, !front);
                if (HT.People.Value) Offer("person", p.GetInstanceID(), p, null, at, (1f - d / 10f) * (front ? 1f : 0.3f) + (moving > 0.5f ? 0.2f : 0f), false);
            }
            if (HT.Loot.Value && speed < 0.3f)
            {
                if (Time.time >= _nextLoot) { _nextLoot = Time.time + 1f; _lootFound = Interest.NearestLoot(eyes, 2.5f, out _loot, out _lootId); }
                if (_lootFound) Offer("loot", 2000000 + _lootId, null, null, _loot, 0.5f * (1f - Vector3.Distance(_loot, eyes) / 2.5f) + 0.1f, false);
            }
            if (best != null && best.Score < 0.15f) best = null;
            if (_pick != null)
            {
                // CCC 1.0.8: a destroyed player counts as gone (Unity's null made `Who != null` false, so it was kept)
                bool gone = ((object)_pick.Who != null && (_pick.Who == null || _pick.Who.HealthController == null || !_pick.Who.HealthController.IsAlive)) ||
                            (_pick.Ev != null && (Time.time - _pick.Ev.Time > 3f || (_pick.Ev.Kind == EvKind.Grenade && _pick.Ev.Follow == null)));
                bool tired = Time.time - _pick.Since > _dwell && (best == null || best.Key == _pick.Key || best.Score < _pick.Score * 1.5f);
                if (gone || tired)
                {
                    if (tired) _awayUntil = Time.time + Random.Range(1.5f, 4f);
                    _pick = null;
                    if (tired) return;
                }
                else
                {
                    _bored[_pick.Key] = (_bored.TryGetValue(_pick.Key, out var b) ? b : 0f) + 0.2f;
                    if (best == null || best.Key == _pick.Key || best.Score < _pick.Score * 1.4f + 0.2f) return;
                }
            }
            if (best != null)
            {
                _pick = best;
                _dwell = best.Ev != null ? 2.5f : Random.Range(2.5f, 6f);
            }
        }

        // ------------------------------------------------------------------ idle drift and glances

        float _glanceYaw, _glancePitch, _nextGlance, _seed;

        void Drift(out float yaw, out float pitch)
        {
            if (_seed == 0f) _seed = Random.Range(1f, 100f);
            if (Time.time >= _nextGlance)
            {
                _nextGlance = Time.time + Random.Range(1.5f, 5f);
                if (Random.value < 0.35f) { _glanceYaw = 0f; _glancePitch = 0f; }
                else { _glanceYaw = Random.Range(-30f, 30f); _glancePitch = Random.Range(-12f, 6f); }
            }
            float t = Time.time * 0.15f;
            yaw = _glanceYaw + (Mathf.PerlinNoise(t, _seed) * 2f - 1f) * 3f;
            pitch = _glancePitch + (Mathf.PerlinNoise(_seed, t) * 2f - 1f) * 2f;
        }

        // ------------------------------------------------------------------ each frame

        float _thinkDt;
        internal bool OwnLook;   // the game's own look is playing out (the turn has eased off)

        /// <summary>What the character is doing, for the log and the test aid (built only when asked).</summary>
        internal string ModeText => Mode == "busy" ? "busy: " + BusyWhy : OwnLook ? Mode + " (game's own look)" : Mode;

        void LateUpdate()
        {
            Active = false;
            if (Body == null) { Destroy(this); return; }
            if (!Find()) return;
            Restore();
            bool wanted = Wanted();
            Tier = Menu || Player.IsYourPlayer ? Tier.Full : Detail.Of(Body);
            // a menu body no camera draws (the game keeps spare bodies in the menu scene) is not shown: leave it alone
            if (wanted && Menu && (ViewCam == null || !ViewCam.isActiveAndEnabled) && Time.unscaledTime >= _nextCam)
            {
                _nextCam = Time.unscaledTime + 1f;
                ViewCam = MenuPointer.CameraFor(this);
            }
            bool unseen = Menu && (ViewCam == null || !ViewCam.isActiveAndEnabled);
            if (!wanted || unseen || Tier == Tier.Off || TestControl.Mode == "rest")
            {
                Weight = 0f; OffYaw = OffPitch = 0f; _yawVel = _pitchVel = 0f; AppliedYaw = AppliedPitch = 0f;
                HasEyeTarget = false; EyeWeight = 0f; OwnLook = false; _thinkDt = 0f;
                Mode = !wanted ? "-" : unseen ? "not shown" : Tier == Tier.Off ? "far or off screen" : "rest (test)";
                return;
            }

            // the chest's facing, level, is the frame every angle is measured in
            if (!Calibrated) { Calibrate(); return; }
            var fwd = Chest.TransformDirection(ChestFwdL);
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 0.01f) fwd = Player != null ? ((Component)Player).transform.forward : transform.forward;
            fwd.Normalize();
            var right = Vector3.Cross(Vector3.up, fwd);
            var hd = Head.TransformDirection(HeadFwdL);
            ChestWorldYaw = Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg;
            HeadWorldYaw = Mathf.Atan2(hd.x, hd.z) * Mathf.Rad2Deg;
            AnimYaw = Mathf.Atan2(Vector3.Dot(hd, right), Vector3.Dot(hd, fwd)) * Mathf.Rad2Deg;
            AnimPitch = Mathf.Asin(Mathf.Clamp(hd.y, -1f, 1f)) * Mathf.Rad2Deg;

            // the choices are worked out every frame at full detail, every few frames at reduced detail; the turn itself is
            // put on every frame, so the head moves smoothly either way
            // paused (Fem Reshape's "Pause the pose"): no new choices, the head keeps the turn it has
            if (!CccApi.Paused)
            {
                _thinkDt += Time.deltaTime;
                if (Detail.Due(Tier, GetInstanceID())) Think(fwd, right, _thinkDt);
            }
            float s = HT.Strength.Value * Weight * Yield;
            EyeWeight = Tier == Tier.Full ? HT.Strength.Value * Weight : 0f;
            AppliedYaw = OffYaw * s;
            AppliedPitch = OffPitch * s;
            if (Mathf.Abs(AppliedYaw) < 0.01f && Mathf.Abs(AppliedPitch) < 0.01f) return;

            // the turn, shared: the chest by the body-turn setting, then the neck, the head the rest
            float cy = HT.BodyTilt.Value * 0.3f, cp = HT.BodyTilt.Value * 0.1f;
            float ny = (1f - cy) * 0.4f, np = (1f - cp) * 0.4f;
            float yawSoFar = 0f;
            Turn(0, AppliedYaw * cy, AppliedPitch * cp, fwd, ref yawSoFar);
            Turn(1, AppliedYaw * ny, AppliedPitch * np, fwd, ref yawSoFar);
            Turn(2, AppliedYaw * (1f - cy - ny), AppliedPitch * (1f - cp - np), fwd, ref yawSoFar);
            Active = true;
            if (!_logged && CccLog.On)
            {
                _logged = true;
                CccPlugin.Log.LogInfo($"Head Tracking: {Describe()}");
            }
        }

        void Think(Vector3 fwd, Vector3 right, float dt)
        {
            _thinkDt = 0f;
            var eyes = Head.position + Head.TransformDirection(HeadUpL) * 0.07f;
            bool busy = Busy();
            Weight = Mathf.MoveTowards(Weight, busy ? 0f : 1f, dt / 0.35f);

            // the target: a point in the world, or a drift angle
            bool hasPoint = false;
            Vector3 point = default;
            float smooth = 0.45f;
            if (Menu && !busy)
            {
                if (TestControl.Mode != "drift" && HT.Mouse.Value)
                {
                    if (MenuPointer.Point(this, eyes, out point)) { hasPoint = true; Mode = "mouse"; smooth = 0.3f; }
                    // 0.2.3: why a moving mouse is not followed goes to the log, once per reason and character (at most 8 lines)
                    var why = MenuPointer.Why;
                    if (why != _mouseWhy)
                    {
                        _mouseWhy = why;
                        if (why.Length > 0 && _mouseWhyLogs++ < 8)
                            CccPlugin.Log.LogWarning($"Head Tracking: '{(Body != null ? Body.name : "-")}' does not follow the mouse: {why} (cursor {Cursor.lockState}, {(Cursor.visible ? "shown" : "hidden")}, screen {Screen.width}x{Screen.height})");
                        else if (why.Length == 0 && hasPoint && _mouseWhyLogs > 0)
                            CccPlugin.Log.LogInfo($"Head Tracking: '{(Body != null ? Body.name : "-")}' follows the mouse again (picture '{(Picture != null ? Picture.name : "screen")}'{(PictureNear ? ", found among its parents" : "")})");
                    }
                }
            }
            else if (!busy)
            {
                Choose(eyes, fwd);
                if (_pick != null) { hasPoint = true; point = PointOf(_pick); Mode = _pick.Kind; if (_pick.Ev != null) smooth = 0.3f; }
            }
            else _pick = null;

            if (hasPoint)
            {
                var d = point - eyes;
                float ty = Mathf.Atan2(Vector3.Dot(d, right), Vector3.Dot(d, fwd)) * Mathf.Rad2Deg;
                float tp = Mathf.Atan2(d.y, new Vector2(Vector3.Dot(d, right), Vector3.Dot(d, fwd)).magnitude) * Mathf.Rad2Deg;
                float max = HT.MaxTurn.Value;
                WantYaw = Mathf.Clamp(ty, -max, max) - AnimYaw;
                WantPitch = Mathf.Clamp(tp, -30f, 35f) - AnimPitch;
                EyeTarget = point;
            }
            else if (HT.Drift.Value && !busy)
            {
                Drift(out WantYaw, out WantPitch);
                Mode = Menu ? "look around (menu)" : "look around";
                var dir = Quaternion.AngleAxis(AnimYaw + WantYaw, Vector3.up) * fwd;
                var r2 = Vector3.Cross(Vector3.up, dir);
                dir = Quaternion.AngleAxis(-(AnimPitch + WantPitch), r2) * dir;
                EyeTarget = eyes + dir * 3f;
            }
            else
            {
                WantYaw = WantPitch = 0f;
                Mode = busy ? "busy" : "still";
            }
            HasEyeTarget = HT.Eyes.Value && Tier == Tier.Full && (hasPoint || (HT.Drift.Value && !busy));

            float st = smooth / HT.Speed.Value;
            OffYaw = Mathf.SmoothDamp(OffYaw, WantYaw, ref _yawVel, st, 240f, dt);
            OffPitch = Mathf.SmoothDamp(OffPitch, WantPitch, ref _pitchVel, st, 160f, dt);
            // the game's own glance (an idle look over the shoulder, a bot looking about) plays out instead of being fought
            float yieldTo = Mathf.InverseLerp(40f, 15f, Mathf.Abs(AnimYaw));
            Yield = Mathf.MoveTowards(Yield, yieldTo, dt / 0.3f);
            OwnLook = Yield < 0.5f;
        }

        void Turn(int i, float yaw, float pitch, Vector3 fwd, ref float yawSoFar)
        {
            var t = _t[i];
            yawSoFar += yaw;
            // the nod goes about the axis across the face as it will face after this yaw, the game's own head turn included,
            // so a big turn does not tip the head over sideways
            var qy = Quaternion.AngleAxis(yaw, Vector3.up);
            var face = qy * Head.TransformDirection(HeadFwdL);
            face.y = 0f;
            if (face.sqrMagnitude < 0.01f) face = Quaternion.AngleAxis(yawSoFar, Vector3.up) * fwd;
            var right = Vector3.Cross(Vector3.up, face.normalized);
            var q = qy * Quaternion.AngleAxis(-pitch, right);
            var p = t.parent != null ? t.parent.rotation : Quaternion.identity;
            var d = Quaternion.Inverse(p) * q * p;
            t.localRotation = d * t.localRotation;
            _delta[i] = d;
            _wrote[i] = t.localRotation;
            _has[i] = true;
        }

        // the turn is normally taken off at the end of the frame; if that did not run, a bone still holding last frame's turn
        // exactly was not animated since, so it gets the game's pose back
        void Restore()
        {
            Redo(false);
            for (int i = 0; i < 3; i++) _redo[i] = false;
            for (int i = 0; i < 3; i++)
            {
                var t = _t[i];
                if (t == null) continue;
                if (_has[i] && Same(t.localRotation, _wrote[i])) t.localRotation = _base[i];
                _base[i] = t.localRotation;
                _has[i] = false;
            }
            CountRedo();   // CCC 1.0.8
        }

        // takes the turn off as a local delta: what another system added after it stays, and nothing of the turn is left
        void Undo(bool keepForDraws = false)
        {
            for (int i = 0; i < 3; i++)
            {
                _redo[i] = false;
                if (_t[i] == null || !_has[i]) continue;
                var drawn = _t[i].localRotation;
                _t[i].localRotation = Same(drawn, _wrote[i]) ? _base[i] : Quaternion.Inverse(_delta[i]) * drawn;
                _has[i] = false;
                if (keepForDraws) { _redo[i] = true; _redoFrom[i] = _t[i].localRotation; _redoTo[i] = drawn; }
            }
            CountRedo();   // CCC 1.0.8
        }

        // CCC 0.4.11: between the end of a frame and the next late update the turn is off the bones, but the skinned meshes keep
        // the skinning they were drawn with (turned). A camera drawn in that time (the character screen's own camera is one, as are
        // preview and icon cameras rendered by hand) drew the skinned face turned and anything fixed to the head bone, as a
        // full-face helmet, not: the face came through the helmet. While such a camera draws, the bones get last frame's turn back.
        readonly bool[] _redo = new bool[3], _redone = new bool[3];
        readonly Quaternion[] _redoFrom = new Quaternion[3], _redoTo = new Quaternion[3];
        static bool _drawHooked;

        // CCC 1.0.8: how many bodies have a turn to put back for a draw or to take off after it; while none has, a camera's
        // draw returns at once instead of walking every body
        static int _redoBodies;
        bool _redoCounted;

        void CountRedo()
        {
            bool any = _redo[0] || _redo[1] || _redo[2] || _redone[0] || _redone[1] || _redone[2];
            if (any == _redoCounted) return;
            _redoCounted = any;
            _redoBodies += any ? 1 : -1;
        }

        static void HookDraws()
        {
            if (_drawHooked) return;
            _drawHooked = true;
            Camera.onPreCull += (Camera.CameraCallback)(_ => { if (_redoBodies <= 0) return; foreach (var h in All) if (h != null) h.Redo(true); });
            Camera.onPostRender += (Camera.CameraCallback)(_ => { if (_redoBodies <= 0) return; foreach (var h in All) if (h != null) h.Redo(false); });
        }

        void Redo(bool on)
        {
            for (int i = 0; i < 3; i++)
            {
                var t = _t[i];
                if (t == null) { _redone[i] = false; continue; }
                if (on && _redo[i] && !_redone[i] && Same(t.localRotation, _redoFrom[i])) { t.localRotation = _redoTo[i]; _redone[i] = true; }
                else if (!on && _redone[i]) { if (Same(t.localRotation, _redoTo[i])) t.localRotation = _redoFrom[i]; _redone[i] = false; }
            }
            CountRedo();   // CCC 1.0.8
        }

        internal static bool Same(Quaternion a, Quaternion b) => Mathf.Abs(Quaternion.Dot(a, b)) > 0.9999999f;

        internal bool Kept()
        {
            for (int i = 0; i < 3; i++) if (_has[i] && !Same(_t[i].localRotation, _wrote[i])) return false;
            return true;
        }

        void Calibrate()
        {
            Vector3 refFwd;
            string by;
            if (Menu)
            {
                if (ViewCam == null) return;
                // CCC 1.0.8: no sample while the Reshape page sculpts or turns the body, nor before the body has been a menu
                // body for a second (one set up before it is put under its player is a menu body for up to half a second)
                if (Busy() || Time.unscaledTime - _menuSince < 1f) return;
                refFwd = ViewCam.transform.position - Head.position;
                by = $"menu character facing camera '{ViewCam.name}'";
            }
            else
            {
                if (Busy() || Mathf.Abs(Player.Pitch) > 5f || Player.Velocity.magnitude > 0.2f) return;
                refFwd = ((Component)Player).transform.forward;
                by = $"{Who} standing still";
            }
            refFwd.y = 0f;
            if (refFwd.sqrMagnitude < 1e-4f) return;
            refFwd.Normalize();
            _sHF += Head.InverseTransformDirection(refFwd);
            _sHU += Head.InverseTransformDirection(Vector3.up);
            _sCF += Chest.InverseTransformDirection(refFwd);
            _sCU += Chest.InverseTransformDirection(Vector3.up);
            if (++_sN < 30) return;
            Ortho(_sHF, _sHU, out HeadFwdL, out HeadUpL);
            Ortho(_sCF, _sCU, out ChestFwdL, out ChestUpL);
            Calibrated = true;
            CalibratedBy = by;
            float bodyVsCam = Menu ? Vector3.Angle(Flat(transform.forward), refFwd) : 0f;
            CccPlugin.Log.LogInfo($"Head Tracking: head axes found from the {by}: head forward {HeadFwdL:F3}, up {HeadUpL:F3}; chest forward {ChestFwdL:F3}, up {ChestUpL:F3}" +
                                  (Menu ? $"; body root forward vs camera {bodyVsCam:0} deg" : ""));
        }

        static Vector3 Flat(Vector3 v) { v.y = 0f; return v.sqrMagnitude > 1e-6f ? v.normalized : Vector3.forward; }

        static void Ortho(Vector3 f, Vector3 u, out Vector3 fo, out Vector3 uo)
        {
            fo = f.normalized;
            uo = (u - Vector3.Dot(u, fo) * fo).normalized;
        }

        internal string Describe() =>
            $"{Who} body '{(Body != null ? Body.name : "-")}' under '{(transform.parent != null ? transform.parent.name : "-")}': mode {ModeText}, detail {Tier}, weight {Weight:0.00}, " +
            $"game head {AnimYaw:0.0}/{AnimPitch:0.0} deg, wanted turn {WantYaw:0.0}/{WantPitch:0.0}, shown {AppliedYaw:0.0}/{AppliedPitch:0.0}" +
            (ViewCam != null ? $", camera '{ViewCam.name}'" : "");
    }
}
