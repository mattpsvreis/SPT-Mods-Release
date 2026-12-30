using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using Diz.Resources;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.Utilities;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace FemReshapeEverything
{
    /// <summary>
    /// The character on the Reshape page: its pose (the menu's idle or one of its stances, walking, sprinting, crouched
    /// or prone as in raid, or arms out), pause, and gear shown or hidden. Only the page's own
    /// character is touched.
    /// </summary>
    internal sealed class ReshapePreview
    {
        private static readonly MemberInfo WeaponAnimatorField = Il2CppCompat.Field(typeof(MenuPlayerPoser), "_weaponAnimator");
        private static ReshapePreview _active;
        private static bool _weaponSpeedMissing;

        // Raid poses: the label, then the player animator's clips to try, in order.
        private static readonly string[][] Motions =
        {
            new[] { "Walk", "walk_aim_0", "run_aim_0" },
            new[] { "Sprint", "sprint_0", "sprint_slow_0" },
            new[] { "Crouch", "idle_aim_low", "crouch_aim_0", "crouch_slow_aim_0" },
            new[] { "Prone", "Prone_Idle_Aim" },
        };

        // These clips carry the character forward in the pelvis; on the page they play on the spot.
        private static readonly HashSet<string> Travelling = new HashSet<string> { "Walk", "Sprint" };

        // Where the idle pose keeps the pelvis, front to back, from the character's feet.
        private const float PelvisDepth = -0.03f;

        private PlayerModelView _view;
        private MenuPlayerPoser _poser;
        private int _stances;

        // The menu animator's stances, by the state each one plays on its GUI layer. Left to the animator a stance only
        // starts when an idle loop ends, plays once and goes back to idle, so the page starts it at once and again each
        // time it ends.
        private const int GuiLayer = 11;
        private static readonly string[] StanceStates = { "LookOut", "LookOut_Subtle", "LookOut_Alert", "WeaponCheck_Melee" };
        private static readonly string[] StanceNames = { "Look around", "Look around, calm", "Look around, alert", "Knife check" };
        private bool Stance => _pose >= 1 && _pose <= _stances;
        private readonly List<string> _names = new List<string>();
        private readonly List<AnimationClip> _clips = new List<AnimationClip>();
        private readonly List<string> _clipNames = new List<string>();
        private int _pose;
        private float _nextClipLook;
        private readonly BindPose _bind = new BindPose();
        private readonly List<Renderer> _hidden = new List<Renderer>();
        private PlayerBody _bareBody;
        private float _nextGearScan;
        private PlayableGraph _graph;
        private AnimationClipPlayable _playing;
        private Animator _graphAnimator;
        private bool _rootMotion;
        private PlayerBody _pelvisBody;
        private Transform _pelvis;
        private XCoordRotation _turntable;
        private readonly Dictionary<Transform, Vector3> _home = new Dictionary<Transform, Vector3>();
        // What the pose was last put on: when any of it changes the pose is put on again.
        private Animator _poseAnimator;
        private RuntimeAnimatorController _poseController;
        private PlayerBody _poseBody;
        private bool _poseLive;

        public bool Paused { get; private set; }

        /// <summary>The way the game faced the character when it showed it, as its turntable's yaw.</summary>
        public float FrontYaw { get; private set; } = 180f;

        /// <summary>What the gear choice can hide: nothing, one piece, or all of it (the last).</summary>
        public static readonly string[] GearChoices = { "Nothing", "Head gear", "Body armor", "Rig", "Backpack", "All gear" };

        private static readonly EquipmentSlot[][] GearSlots =
        {
            new EquipmentSlot[0],
            new[] { EquipmentSlot.Headwear, EquipmentSlot.Earpiece, EquipmentSlot.FaceCover, EquipmentSlot.Eyewear },
            new[] { EquipmentSlot.ArmorVest },
            new[] { EquipmentSlot.TacticalVest },
            new[] { EquipmentSlot.Backpack },
            (EquipmentSlot[])Enum.GetValues(typeof(EquipmentSlot)),
        };

        /// <summary>Which of <see cref="GearChoices"/> is hidden.</summary>
        public int GearHide { get; private set; }
        public bool GearHidden => GearHide == GearChoices.Length - 1;

        /// <summary>Goes up when the poses on offer change (the character or the raid animations finished loading).</summary>
        public int PosesVersion { get; private set; }

        /// <summary>Called when <see cref="PosesVersion"/> goes up.</summary>
        public Action PosesChanged;

        public ReshapePreview()
        {
            Rebuild();
        }

        /// <summary>Idle, the menu animator's stances, the raid poses found, then arms out.</summary>
        public string[] PoseNames() => _names.ToArray();

        public int Pose => _pose;

        /// <summary>The character on the page, once it has loaded.</summary>
        public PlayerBody Body => _view != null ? _view.PlayerBody : null;

        /// <summary>The character the page is showing now, if any.</summary>
        internal static PlayerBody ActiveBody => _active?.Body;
        private int FirstMotion => _stances + 1;
        private bool ArmsOut => _pose == _names.Count - 1;
        private AnimationClip Motion => _pose >= FirstMotion && _pose < FirstMotion + _clips.Count ? _clips[_pose - FirstMotion] : null;

        /// <summary>Before the window shows the character, so the turntable's start is seen.</summary>
        public void Attach(PlayerModelView view, XCoordRotation turntable)
        {
            _view = view;
            _turntable = turntable;
            _poser = null;
            _active = this;
        }

        /// <summary>The game set up a turntable facing its character the game's way.</summary>
        internal static void TurntableSet(XCoordRotation turntable)
        {
            var preview = _active;
            if (preview != null && turntable != null && turntable == preview._turntable)
            {
                preview.FrontYaw = turntable.CurrentYaw;
            }
        }

        internal void NoteFront()
        {
            if (_turntable != null)
            {
                FrontYaw = _turntable.CurrentYaw;
            }
        }

        internal static bool HoldsTurn(XCoordRotation turntable)
        {
            return _active != null && turntable != null && turntable == _active._turntable;
        }

        public void Detach()
        {
            SetPaused(false);
            SetGearHidden(false);
            _bind.Stop();
            StopMotion();
            Apply(_poser, 1f);
            _poser = null;
            _poseAnimator = null;
            _poseController = null;
            _poseBody = null;
            _poseLive = false;
            _view = null;
            _turntable = null;
            if (_active == this)
            {
                _active = null;
            }
        }

        public void SetPose(int pose)
        {
            _pose = Mathf.Clamp(pose, 0, _names.Count - 1);
            if (!ArmsOut)
            {
                _bind.Stop();
            }
            var animator = _poser != null ? _poser.PlayerAnimatorController : null;
            if (animator == null)
            {
                return;
            }
            var motion = Motion;
            if (motion != null)
            {
                PlayMotion(animator, motion);
            }
            else
            {
                StopMotion();
            }
            if (!ArmsOut && motion == null)
            {
                animator.SetInteger(PlayerAnimator.UI_RANDOM_TRANSITION, 0);
                PlayStance(animator, 0.2f);
            }
        }

        /// <summary>The chosen stance (or idle) started now on the GUI layer; false if the animator has no such state.</summary>
        private bool PlayStance(Animator animator, float fade)
        {
            string state = _pose == 0 ? "GUI_IDLE" : Stance && _pose <= StanceStates.Length ? StanceStates[_pose - 1] : null;
            if (state == null || animator == null || animator.layerCount <= GuiLayer)
            {
                return false;
            }
            int hash = Animator.StringToHash("GUI." + state);
            if (!animator.HasState(GuiLayer, hash))
            {
                return false;
            }
            animator.CrossFadeInFixedTime(hash, fade, GuiLayer);
            return true;
        }

        /// <summary>A stance played again as soon as the animator goes back to idle, so it shows without a wait.</summary>
        private void KeepStance(Animator animator)
        {
            if (!Stance || Paused || animator == null || !animator.isActiveAndEnabled || animator.layerCount <= GuiLayer || animator.IsInTransition(GuiLayer))
            {
                return;
            }
            if (animator.GetCurrentAnimatorStateInfo(GuiLayer).IsName("GUI.GUI_IDLE"))
            {
                PlayStance(animator, 0.15f);
            }
        }

        public void SetPaused(bool paused)
        {
            Paused = paused;
            FemApi.SetPaused(paused);
        }

        public void SetGearHidden(bool hidden) => SetGearHide(hidden ? GearChoices.Length - 1 : 0);

        public void SetGearHide(int choice)
        {
            choice = Mathf.Clamp(choice, 0, GearChoices.Length - 1);
            if (choice != GearHide)
            {
                // Everything shown again first; the new choice is hidden at the next look.
                foreach (var r in _hidden)
                {
                    if (r != null)
                    {
                        r.forceRenderingOff = false;
                    }
                }
                _hidden.Clear();
                if ((object)_bareBody != null)
                {
                    GearReader.Bare.Remove(_bareBody);
                    _bareBody = null;
                    Reshaper.Rescan();
                }
            }
            GearHide = choice;
            _nextGearScan = 0f;
        }

        /// <summary>The menu picks a new animation now and then; on the page it keeps the chosen pose instead.</summary>
        internal static bool HoldsPose(MenuPlayerPoser poser)
        {
            var preview = _active;
            if (preview == null || poser == null || poser != preview._poser || poser.PlayerAnimatorController == null)
            {
                return false;
            }
            // The page starts its stances itself (KeepStance); the animator's own random pick stays off.
            poser.PlayerAnimatorController.SetInteger(PlayerAnimator.UI_RANDOM_TRANSITION, 0);
            return true;
        }

        /// <summary>
        /// For other mods, read only: what the RESHAPE page is doing, so a mod that moves the character (head tracking and
        /// the like) can hold still. "" closed, "open", "sculpting" while a body part is dragged, "turning" while the
        /// character is being turned. <see cref="PageBody"/> is the page's character.
        /// </summary>
        public static string PageState { get; private set; } = "";

        /// <summary>The character on the RESHAPE page, or null when it is closed.</summary>
        public static PlayerBody PageBody => _active?.Body;

        private static float _lastYaw = float.NaN, _turnedAt = -1f;

        /// <summary>Each frame, after the game's animation and hand placement and before the soft body.</summary>
        internal static void LateUpdateActive()
        {
            _active?.LateUpdate();
            try
            {
                PageState = State();
            }
            catch
            {
                PageState = _active != null ? "open" : "";
            }
        }

        private static string State()
        {
            if (_active == null || _active._view == null)
            {
                _lastYaw = float.NaN;
                return "";
            }
            if (ReshapeSculpt.Sculpting != null)
            {
                return "sculpting";
            }
            // Turning: the turntable moved this frame with a mouse button held (kept a moment so it does not flicker).
            float now = Time.unscaledTime;
            var turntable = _active._turntable;
            if (turntable != null)
            {
                float yaw = turntable.CurrentYaw;
                if (!float.IsNaN(_lastYaw) && Mathf.Abs(Mathf.DeltaAngle(yaw, _lastYaw)) > 0.01f &&
                    (Input.GetMouseButton(0) || Input.GetMouseButton(1) || Input.GetMouseButton(2)))
                {
                    _turnedAt = now;
                }
                _lastYaw = yaw;
            }
            return now - _turnedAt < 0.2f ? "turning" : "open";
        }

        private void LateUpdate()
        {
            if (_view == null)
            {
                // The window went without being hidden first (the screen was destroyed): stop its clip,
                // and show its gear again, as gear goes back to the game's pool.
                StopMotion();
                foreach (var r in _hidden)
                {
                    if (r != null)
                    {
                        r.forceRenderingOff = false;
                    }
                }
                _hidden.Clear();
                return;
            }
            if (_clips.Count == 0 && Time.unscaledTime >= _nextClipLook)
            {
                // The raid animations load in the background after the menu opens.
                _nextClipLook = Time.unscaledTime + 1f;
                if (FindClips())
                {
                    Rebuild();
                }
            }
            var poser = _view.ModelPlayerPoser;
            if (poser != _poser)
            {
                // A new character (loaded or loaded again): read its stances and hold the pose on it.
                _bind.Stop();
                StopMotion();
                _poser = poser;
                if (poser != null)
                {
                    NoteHome(poser);
                }
                if (poser != null && poser.PlayerAnimatorController != null)
                {
                    int stances = Mathf.Max(0, poser.PlayerAnimatorController.GetInteger(PlayerAnimator.UI_RANDOM_ANIMATIONS_COUNT));
                    if (stances != _stances)
                    {
                        _stances = stances;
                        Rebuild();
                    }
                    SetPose(_pose);
                }
                _nextGearScan = 0f;
            }
            if (poser == null)
            {
                return;
            }
            var animator = poser.PlayerAnimatorController;
            bool live = animator != null && animator.isActiveAndEnabled;
            var controller = animator != null ? animator.runtimeAnimatorController : null;
            if (animator != _poseAnimator || live != _poseLive || controller != _poseController || _view.PlayerBody != _poseBody)
            {
                // The character was shown again or its animator set up again (coming back to the page): the animator
                // starts over, so the chosen pose is put on it again.
                _poseAnimator = animator;
                _poseLive = live;
                _poseController = controller;
                _poseBody = _view.PlayerBody;
                if (live)
                {
                    _bind.Stop();
                    StopMotion();
                    SetPose(_pose);
                }
            }
            float speed = Paused ? 0f : 1f;
            Apply(poser, speed);
            if (live && !_graph.IsValid())
            {
                KeepStance(animator);
            }
            if (_graph.IsValid())
            {
                _playing.SetSpeed(speed);
                var clip = _playing.GetAnimationClip();
                if (clip != null && clip.length > 0f && _playing.GetTime() > clip.length)
                {
                    _playing.SetTime(_playing.GetTime() % clip.length);
                }
            }

            var body = _view.PlayerBody;
            if (_graph.IsValid())
            {
                HoldHome(poser, animator, body);
            }
            if (body != null && _graph.IsValid() && Travelling.Contains(_names[_pose]))
            {
                HoldInPlace(body);
            }
            if (ArmsOut && body != null)
            {
                if (!_bind.On)
                {
                    _bind.Start(body);
                }
                _bind.Apply(body.transform);
            }
            if (GearHide != 0 && body != null && Time.unscaledTime >= _nextGearScan)
            {
                // Gear can finish loading after the character shows, so look again now and then.
                _nextGearScan = Time.unscaledTime + 0.5f;
                HideGear(body, poser);
            }
        }

        /// <summary>
        /// A clip's travel must not carry the character itself away, however it gets there: nothing that holds the character
        /// moves from where it stood when it was shown, and the animator is kept from moving it.
        /// </summary>
        private void HoldHome(MenuPlayerPoser poser, Animator animator, PlayerBody body)
        {
            if (animator != null && animator.applyRootMotion)
            {
                animator.applyRootMotion = false;
            }
            foreach (var part in new[] { poser.transform, animator != null ? animator.transform : null, body != null ? body.transform : null })
            {
                if (part != null && _home.TryGetValue(part, out var at) && part.localPosition != at)
                {
                    part.localPosition = at;
                }
            }
        }

        /// <summary>Where the character stands, while no clip has had the chance to move it.</summary>
        private void NoteHome(MenuPlayerPoser poser)
        {
            _home.Clear();
            var animator = poser.PlayerAnimatorController;
            var body = _view != null ? _view.PlayerBody : null;
            foreach (var part in new[] { poser.transform, animator != null ? animator.transform : null, body != null ? body.transform : null })
            {
                if (part != null)
                {
                    _home[part] = part.localPosition;
                }
            }
        }

        /// <summary>Takes the clip's forward travel back out of the pelvis, so the character walks or runs on the spot.</summary>
        private void HoldInPlace(PlayerBody body)
        {
            if (_pelvisBody != body || _pelvis == null)
            {
                _pelvisBody = body;
                _pelvis = BindPose.Find(body.transform, "Base HumanPelvis");
                // Not under the body's own transform on some characters: the animator's holds all the bones.
                if (_pelvis == null && _graphAnimator != null)
                {
                    _pelvis = BindPose.Find(_graphAnimator.transform, "Base HumanPelvis");
                }
            }
            if (_pelvis == null)
            {
                return;
            }
            var root = body.transform;
            float depth = root.InverseTransformPoint(_pelvis.position).z;
            _pelvis.position += root.TransformVector(new Vector3(0f, 0f, PelvisDepth - depth));
        }

        /// <summary>The pose names for the stances and clips there are; the chosen pose is kept by name.</summary>
        private void Rebuild()
        {
            string current = _pose < _names.Count ? _names[_pose] : null;
            _names.Clear();
            _names.Add("Idle");
            for (int i = 1; i <= _stances; i++)
            {
                _names.Add(i <= StanceNames.Length ? StanceNames[i - 1] : "Stance " + i);
            }
            for (int i = 0; i < _clips.Count; i++)
            {
                _names.Add(_clipNames[i]);
            }
            _names.Add("Arms out");
            int index = current != null ? _names.IndexOf(current) : -1;
            _pose = index >= 0 ? index : 0;
            PosesVersion++;
            PosesChanged?.Invoke();
            if (_poser != null)
            {
                SetPose(_pose);
            }
        }

        /// <summary>The raid poses' clips from the player animator, once its bundle is loaded.</summary>
        private bool FindClips()
        {
            var assets = Singleton<IEasyAssets>.Instance;
            var key = InGameBundles.PLAYER_ANIMATOR_CONTROLLER;
            if (assets == null || key == null || !assets.IsAssetLoaded(key.path))
            {
                return false;
            }
            var controller = assets.GetAsset<RuntimeAnimatorController>(key);
            if (controller == null)
            {
                return false;
            }
            var byName = new Dictionary<string, AnimationClip>();
            foreach (var clip in controller.animationClips)
            {
                if (clip != null && !byName.ContainsKey(clip.name))
                {
                    byName[clip.name] = clip;
                }
            }
            foreach (var motion in Motions)
            {
                var clip = motion.Skip(1).Select(n => byName.TryGetValue(n, out var c) ? c : null).FirstOrDefault(c => c != null);
                if (clip != null)
                {
                    _clips.Add(clip);
                    _clipNames.Add(motion[0]);
                }
            }
            Plugin.Log.LogInfo($"Reshape page: {_clips.Count} of {Motions.Length} raid poses found");
            return _clips.Count > 0;
        }

        /// <summary>Plays a clip on the character over its menu animations, in place.</summary>
        private void PlayMotion(Animator animator, AnimationClip clip)
        {
            if (_graph.IsValid() && _graphAnimator == animator && _playing.GetAnimationClip() == clip)
            {
                return;
            }
            bool fromRest = !_graph.IsValid();
            StopMotion();
            if (fromRest && _poser != null && _poser.PlayerAnimatorController == animator)
            {
                // Where the character stands now, not where it first showed: the game can move it after it shows (the
                // hideout places it), and holding it at an old place puts it out of view.
                NoteHome(_poser);
            }
            _graph = PlayableGraph.Create("Reshape pose");
            _graph.SetTimeUpdateMode(DirectorUpdateMode.GameTime);
            var output = AnimationPlayableOutput.Create(_graph, "Pose", animator);
            _playing = AnimationClipPlayable.Create(_graph, clip);
            _playing.SetApplyFootIK(false);
            output.SetSourcePlayable(_playing);
            _graphAnimator = animator;
            _rootMotion = animator.applyRootMotion;
            animator.applyRootMotion = false;
            _graph.Play();
        }

        private void StopMotion()
        {
            if (_graph.IsValid())
            {
                _graph.Destroy();
            }
            if (_graphAnimator != null)
            {
                _graphAnimator.applyRootMotion = _rootMotion;
            }
            _graphAnimator = null;
        }

        private static void Apply(MenuPlayerPoser poser, float speed)
        {
            if (poser == null)
            {
                return;
            }
            if (poser.PlayerAnimatorController != null)
            {
                poser.PlayerAnimatorController.speed = speed;
            }
            var weapon = Il2CppCompat.GetValue(WeaponAnimatorField, poser);
            if (weapon == null || _weaponSpeedMissing)
            {
                return;
            }
            var property = AccessTools.Property(weapon.GetType(), "speed") ?? AccessTools.Property(weapon.GetType(), "Speed");
            if (property == null || !property.CanWrite)
            {
                _weaponSpeedMissing = true;
                Plugin.Log.LogWarning($"Reshape page: {weapon.GetType().Name} has no speed, the weapon is not paused");
                return;
            }
            property.SetValue(weapon, speed, null);
        }

        /// <summary>
        /// The chosen piece's slots hidden, or everything but the body's own skins (and the floor shadow); the body is read
        /// as not wearing what is hidden.
        /// </summary>
        private void HideGear(PlayerBody body, MenuPlayerPoser poser)
        {
            if (!GearHidden)
            {
                var slots = GearSlots[GearHide];
                var views = body.SlotViews;
                if (views != null)
                {
                    foreach (var view in views.Where(v => v != null && slots.Contains(v.EquipmentSlot)))
                    {
                        var model = view.Model;
                        foreach (var r in (view.Renderers ?? new Renderer[0])
                                 .Concat(model != null ? model.GetComponentsInChildren<Renderer>(true) : new Renderer[0]))
                        {
                            if (r != null && !r.forceRenderingOff)
                            {
                                r.forceRenderingOff = true;
                                _hidden.Add(r);
                            }
                        }
                    }
                }
                MarkBare(body, slots);
                return;
            }
            if (!_view.LoadingComplete || body.BodySkins == null || body.BodySkins.Count == 0)
            {
                // Still loading: the body's own skins may not be listed yet, and hidden now they would stay hidden.
                return;
            }
            var keep = new HashSet<Transform>();
            foreach (var skin in body.BodySkins.Values)
            {
                if (skin != null)
                {
                    keep.Add(skin.transform);
                }
            }
            if (poser.BottomShadow != null)
            {
                keep.Add(poser.BottomShadow.transform);
            }
            foreach (var r in _view.GetComponentsInChildren<Renderer>(true))
            {
                if (r.forceRenderingOff || Kept(r.transform, keep))
                {
                    continue;
                }
                r.forceRenderingOff = true;
                _hidden.Add(r);
            }
            MarkBare(body, GearSlots[GearHide]);
        }

        /// <summary>The body read as not wearing what is in these slots, once per body.</summary>
        private void MarkBare(PlayerBody body, EquipmentSlot[] slots)
        {
            if (_bareBody != body)
            {
                if ((object)_bareBody != null)
                {
                    GearReader.Bare.Remove(_bareBody);
                }
                _bareBody = body;
                GearReader.Bare[body] = new HashSet<EquipmentSlot>(slots);
                Reshaper.Rescan();
            }
        }

        private static bool Kept(Transform t, HashSet<Transform> keep)
        {
            for (; t != null; t = t.parent)
            {
                if (keep.Contains(t))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Holds the skeleton in the pose its meshes were made in: each bone where the body's skin says it was, from the
        /// skin's bind poses, set after the game's animation each frame. The meshes were made lying down, so the pose is
        /// stood up on the character's feet, facing the way the game has it face, and the arms are swung out to the sides
        /// so the body's sides show. Bones go back when it stops.
        /// </summary>
        private sealed class BindPose
        {
            private struct Bone
            {
                public Transform T;
                public Transform Mesh;
                public Matrix4x4 InverseBind;
            }

            private readonly List<Bone> _bones = new List<Bone>();
            private readonly Dictionary<Transform, KeyValuePair<Vector3, Quaternion>> _saved = new Dictionary<Transform, KeyValuePair<Vector3, Quaternion>>();
            private Matrix4x4[] _targets = new Matrix4x4[0];
            private int _pelvis, _head, _leftArm, _rightArm, _leftFoot, _rightFoot, _leftHand, _rightHand;
            private bool[] _underLeft = new bool[0], _underRight = new bool[0];

            // How high the foot bones sit off the floor when standing.
            private const float FootHeight = 0.06f;
            // How far below level the arms are held out, in degrees.
            private const float ArmDrop = 45f;

            public bool On { get; private set; }

            internal static Transform Find(Transform t, string name)
            {
                if (t.name == name)
                {
                    return t;
                }
                foreach (Transform child in t)
                {
                    var found = Find(child, name);
                    if (found != null)
                    {
                        return found;
                    }
                }
                return null;
            }

            public void Start(PlayerBody body)
            {
                Stop();
                var seen = new HashSet<Transform>();
                // The mesh with the most bones (the body) decides where meshes disagree.
                var skins = body.BodySkins.Values.Where(s => s != null).SelectMany(s => s.GetRenderers())
                    .OfType<SkinnedMeshRenderer>().Where(r => r.sharedMesh != null).OrderByDescending(r => r.bones.Length);
                foreach (var skin in skins)
                {
                    var bones = skin.bones;
                    var binds = skin.sharedMesh.bindposes;
                    for (int i = 0; i < bones.Length && i < binds.Length; i++)
                    {
                        if (bones[i] != null && seen.Add(bones[i]))
                        {
                            _bones.Add(new Bone { T = bones[i], Mesh = skin.transform, InverseBind = binds[i].inverse });
                        }
                    }
                }
                // Parents first, so setting a child does not undo its parent.
                _bones.Sort((a, b) => Depth(a.T).CompareTo(Depth(b.T)));
                foreach (var b in _bones)
                {
                    _saved[b.T] = new KeyValuePair<Vector3, Quaternion>(b.T.localPosition, b.T.localRotation);
                }
                _targets = new Matrix4x4[_bones.Count];
                _pelvis = _bones.FindIndex(b => b.T.name == "Base HumanPelvis");
                _head = _bones.FindIndex(b => b.T.name == "Base HumanHead");
                _leftArm = _bones.FindIndex(b => b.T.name == "Base HumanLUpperarm");
                _rightArm = _bones.FindIndex(b => b.T.name == "Base HumanRUpperarm");
                _leftFoot = _bones.FindIndex(b => b.T.name == "Base HumanLFoot");
                _rightFoot = _bones.FindIndex(b => b.T.name == "Base HumanRFoot");
                _leftHand = Hand("L");
                _rightHand = Hand("R");
                _underLeft = Under(_leftArm);
                _underRight = Under(_rightArm);
                On = _bones.Count > 0;
            }

            /// <summary>The bone furthest down the arm that the skins have: the palm, else the forearm.</summary>
            private int Hand(string side)
            {
                foreach (var part in new[] { "Palm", "Forearm3", "Forearm2", "Forearm1" })
                {
                    int i = _bones.FindIndex(b => b.T.name == "Base Human" + side + part);
                    if (i >= 0)
                    {
                        return i;
                    }
                }
                return -1;
            }

            /// <summary>Which bones are the arm or under it.</summary>
            private bool[] Under(int arm)
            {
                var under = new bool[_bones.Count];
                for (int i = 0; arm >= 0 && i < _bones.Count; i++)
                {
                    under[i] = _bones[i].T.IsChildOf(_bones[arm].T);
                }
                return under;
            }

            public void Apply(Transform root)
            {
                // Every target first: a mesh can sit under a bone that is about to move.
                for (int i = 0; i < _bones.Count; i++)
                {
                    var b = _bones[i];
                    _targets[i] = b.T != null && b.Mesh != null ? b.Mesh.localToWorldMatrix * b.InverseBind : Matrix4x4.zero;
                }
                StandUp(root);
                SwingArms(root);
                for (int i = 0; i < _bones.Count; i++)
                {
                    var t = _bones[i].T;
                    if (t != null && _targets[i] != Matrix4x4.zero)
                    {
                        t.SetPositionAndRotation(_targets[i].GetColumn(3), _targets[i].rotation);
                    }
                }
            }

            /// <summary>Turns the targets upright, the shoulders across as the game's animation has them, the feet on the floor.</summary>
            private void StandUp(Transform root)
            {
                if (root == null || _pelvis < 0 || _head < 0 || _leftArm < 0 || _rightArm < 0
                    || _targets[_pelvis] == Matrix4x4.zero || _targets[_head] == Matrix4x4.zero
                    || _targets[_leftArm] == Matrix4x4.zero || _targets[_rightArm] == Matrix4x4.zero)
                {
                    return;
                }
                Vector3 pelvis = _targets[_pelvis].GetColumn(3);
                Vector3 up = ((Vector3)_targets[_head].GetColumn(3) - pelvis).normalized;
                Vector3 across = Vector3.ProjectOnPlane((Vector3)_targets[_leftArm].GetColumn(3) - (Vector3)_targets[_rightArm].GetColumn(3), up);
                // The bones still hold the game's animation here.
                Vector3 wantAcross = Vector3.ProjectOnPlane(_bones[_leftArm].T.position - _bones[_rightArm].T.position, root.up);
                if (up == Vector3.zero || across.sqrMagnitude < 1e-6f)
                {
                    return;
                }
                if (wantAcross.sqrMagnitude < 1e-6f)
                {
                    wantAcross = root.right;
                }
                var turn = Quaternion.LookRotation(Vector3.Cross(wantAcross, root.up), root.up)
                           * Quaternion.Inverse(Quaternion.LookRotation(Vector3.Cross(across, up), up));
                float height = 0f;
                foreach (int foot in new[] { _leftFoot, _rightFoot })
                {
                    if (foot >= 0 && _targets[foot] != Matrix4x4.zero)
                    {
                        height = Mathf.Max(height, Vector3.Dot(pelvis - (Vector3)_targets[foot].GetColumn(3), up));
                    }
                }
                if (height <= 0f)
                {
                    height = 0.86f;
                }
                var place = Matrix4x4.TRS(root.TransformPoint(new Vector3(0f, height + FootHeight, PelvisDepth)), turn, Vector3.one)
                            * Matrix4x4.Translate(-pelvis);
                for (int i = 0; i < _targets.Length; i++)
                {
                    if (_targets[i] != Matrix4x4.zero)
                    {
                        _targets[i] = place * _targets[i];
                    }
                }
            }

            /// <summary>Swings each arm from the shoulder out to its side and down a little.</summary>
            private void SwingArms(Transform root)
            {
                if (root == null || _leftArm < 0 || _rightArm < 0 || _targets[_leftArm] == Matrix4x4.zero || _targets[_rightArm] == Matrix4x4.zero)
                {
                    return;
                }
                Vector3 across = Vector3.ProjectOnPlane((Vector3)_targets[_leftArm].GetColumn(3) - (Vector3)_targets[_rightArm].GetColumn(3), root.up).normalized;
                if (across == Vector3.zero)
                {
                    return;
                }
                float drop = ArmDrop * Mathf.Deg2Rad;
                Swing(_leftArm, _leftHand, _underLeft, across * Mathf.Cos(drop) - root.up * Mathf.Sin(drop));
                Swing(_rightArm, _rightHand, _underRight, -across * Mathf.Cos(drop) - root.up * Mathf.Sin(drop));
            }

            private void Swing(int arm, int hand, bool[] under, Vector3 want)
            {
                if (hand < 0 || _targets[hand] == Matrix4x4.zero)
                {
                    return;
                }
                Vector3 shoulder = _targets[arm].GetColumn(3);
                Vector3 now = (Vector3)_targets[hand].GetColumn(3) - shoulder;
                if (now.sqrMagnitude < 1e-6f)
                {
                    return;
                }
                var swing = Matrix4x4.Translate(shoulder) * Matrix4x4.Rotate(Quaternion.FromToRotation(now, want)) * Matrix4x4.Translate(-shoulder);
                for (int i = 0; i < _targets.Length; i++)
                {
                    if (under[i] && _targets[i] != Matrix4x4.zero)
                    {
                        _targets[i] = swing * _targets[i];
                    }
                }
            }

            public void Stop()
            {
                foreach (var kv in _saved)
                {
                    if (kv.Key != null)
                    {
                        kv.Key.localPosition = kv.Value.Key;
                        kv.Key.localRotation = kv.Value.Value;
                    }
                }
                _saved.Clear();
                _bones.Clear();
                On = false;
            }

            private static int Depth(Transform t)
            {
                int depth = 0;
                for (; t != null; t = t.parent)
                {
                    depth++;
                }
                return depth;
            }
        }
    }

    internal static class TurntablePatch
    {
        // XCoordRotation.Init is inlined on SPT 5.0, so the page reads the turntable's yaw after Show instead.
        public static void Enable() { }
    }

    internal static class MenuPoserPatch
    {
        public static void Enable() => new RandomizePatch().Enable();

        private sealed class RandomizePatch : SPTushonka.Reflection.Patching.ModulePatch
        {
            protected override MethodBase GetTargetMethod() =>
                AccessTools.Method(typeof(MenuPlayerPoser), nameof(MenuPlayerPoser.OnRandomizeAnimation));

            [SPTushonka.Reflection.Patching.PatchPrefix]
            public static bool Prefix(MenuPlayerPoser __instance)
            {
                try
                {
                    return !ReshapePreview.HoldsPose(__instance);
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogError(ex);
                    return true;
                }
            }
        }
    }
}
