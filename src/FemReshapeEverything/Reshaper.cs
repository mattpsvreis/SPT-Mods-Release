using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.Reflection;
using Comfort.Common;
using EFT;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FemReshapeEverything
{
    /// <summary>
    /// Keeps the clothing (and the gear worn over it) of every PlayerBody swapped for reshaped copies while the reshape
    /// is on. Bodies are picked up when they are created or change clothes or gear, and checked every quarter second.
    /// Only vertex positions and normals change: renderers, materials and textures stay the vanilla ones. Each body
    /// region is its own blend shape, so the sliders, and squeezing the bust under armor, are only weights. The bust's
    /// and butt's shape and jiggle are helper bones on each skeleton (SoftRig) that every reshaped mesh is skinned to.
    /// </summary>
    internal static class Reshaper
    {
        internal sealed class MeshSlot
        {
            public object Owner;
            public MemberInfo Field;
            public int Index = -1;
            // A Mesh field of the struct held in Field (a rig's or backpack's with- and without-armor meshes).
            public MemberInfo Inner;

            public Mesh Get()
            {
                if (Inner != null)
                {
                    var data = Il2CppCompat.GetValue(Field, Owner);
                    return data != null ? (Mesh)Il2CppCompat.GetValue(Inner, data) : null;
                }
                if (Index < 0)
                {
                    return (Mesh)Il2CppCompat.GetValue(Field, Owner);
                }
                return Il2CppCompat.MeshArrayGet(Il2CppCompat.GetValue(Field, Owner), Index);
            }

            public void Set(Mesh mesh)
            {
                if (Inner != null)
                {
                    var data = Il2CppCompat.GetValue(Field, Owner); // a boxed copy: change it, then write it back
                    if (data != null)
                    {
                        Il2CppCompat.SetValue(Inner, data, mesh);
                        Il2CppCompat.SetValue(Field, Owner, data);
                    }
                }
                else if (Index < 0)
                {
                    Il2CppCompat.SetValue(Field, Owner, mesh);
                }
                else
                {
                    Il2CppCompat.MeshArraySet(Il2CppCompat.GetValue(Field, Owner), Index, mesh);
                }
            }
        }

        private sealed class SkinState
        {
            public PlayerBody Body;
            public bool Gear;
            public SkinnedMeshRenderer[] Renderers;
            public List<MeshSlot> Slots;
            public bool Complete;
            public int Attempts;
            public float NextTry;
        }

        private sealed class Tracked
        {
            public FemMesh Fem;
            public SkinState Skin;
            // The renderer's own bones, without the helper bones.
            public Transform[] Bones;
            // What the bones were last bound for, so they are only set again when something changed.
            public Mesh BoundMesh;
            public PlayerBody BoundBody;
            public SoftRig.Rig Rig;
            public float NextBoneCheck;
            // The shape last written to this renderer, so a scan that changed nothing does not read the weights again.
            public int WeightStamp;
        }

        private sealed class WatchState
        {
            public Vector3 OrigPos;
            public Vector3 OrigScale;
            public Vector3 WrittenPos;
            public Vector3 WrittenScale;
            public bool Written;
        }

        /// <summary>
        /// One character's shape as shown, from the sliders (or the shape a Fika player shared), their variation, the
        /// outfit profiles and the gear worn. Worked out at most once a frame per character.
        /// </summary>
        internal sealed class Resolved
        {
            public float Intensity;
            // Regions.SliderCount, 0-100.
            public readonly float[] Sliders = new float[Regions.SliderCount];
            // How much of the bust is kept, pressed, kept inside the torso sides, bridged and hung by cloth, how much of
            // the jiggle is kept, and gear's room over the bust: 0-1 (room 0.5-2).
            public float Kept, Press, Contain, Bridge, Hang, Jiggle, Room;
            public bool Armor, Rig;
            public int Frame = -1;
            public int Version;

            public float Look(int look)
            {
                return (Sliders[Regions.Count + look] - 50f) / 50f;
            }
        }

        private enum BuildResult { Ready, Skip, Retry, Pending }

        private const float ScanInterval = 0.25f;
        private const float BodySearchInterval = 5f;
        private const int MaxAttempts = 20;
        private const float WatchReach = 0.04f;
        private const float JiggleFadeTime = 0.3f;
        private const float JiggleOffScreenGrace = 0.5f;
        // How often a rigged renderer's bones are read back, in case the game bound it to another skeleton.
        private const float BoneCheckInterval = 2f;
        // How far the bust hangs toward the ground per unit of tilt, at full bust and all of the gravity setting.
        private const float SagReach = 0.025f;

        private static readonly HashSet<PlayerBody> Bodies = new HashSet<PlayerBody>();
        // Bodies whose clothes or gear just changed: read again on the next scan, even inside the scan interval.
        private static readonly HashSet<PlayerBody> _dirty = new HashSet<PlayerBody>();
        // The bodies of the scan pass in progress, and where the last frame's time ran out: the next frame goes on from
        // there instead of reading every earlier body again.
        private static readonly List<PlayerBody> ScanOrder = new List<PlayerBody>();
        private static int _scanAt;
        private static readonly Dictionary<Component, SkinState> Skins = new Dictionary<Component, SkinState>();
        private static readonly Dictionary<SkinnedMeshRenderer, Tracked> Swapped = new Dictionary<SkinnedMeshRenderer, Tracked>();
        private static readonly Dictionary<Mesh, FemMesh> FemByOriginal = new Dictionary<Mesh, FemMesh>();
        private static readonly Dictionary<Mesh, FemMesh> FemByMesh = new Dictionary<Mesh, FemMesh>();
        private static readonly HashSet<Mesh> Skipped = new HashSet<Mesh>();
        private static readonly HashSet<Mesh> WarnedRetry = new HashSet<Mesh>();
        private static readonly HashSet<Mesh> PrewarmFailed = new HashSet<Mesh>();
        // Meshes whose reshaped copy was freed after nobody wore it for a while: the disk cache has them, so the
        // prewarm leaves them alone; wearing one again builds it from the cache.
        private static readonly HashSet<Mesh> Rested = new HashSet<Mesh>();
        // How long a reshaped copy of a mesh the game still has loaded is kept with nobody wearing it.
        private const float IdleFreeSeconds = 300f;
        private static readonly Func<Mesh, bool> Known = m => FemByOriginal.ContainsKey(m) || Skipped.Contains(m) || Rested.Contains(m)
                                                              || PrewarmFailed.Contains(m) || BuildQueue.IsPending(m)
                                                              || Plugin.IsExcluded(m.name) || GearFit.IsClone(m);
        private static readonly Dictionary<PlayerBody, BodyInfo> Infos = new Dictionary<PlayerBody, BodyInfo>();
        private static readonly float[] Factors = new float[MeshBuilder.ShapeCount];
        private static readonly Dictionary<Type, MemberInfo[]> MeshFieldsByType = new Dictionary<Type, MemberInfo[]>();
        private static readonly Dictionary<Type, MemberInfo[]> StructMeshFieldsByType = new Dictionary<Type, MemberInfo[]>();
        private static readonly Dictionary<Transform, WatchState> Watches = new Dictionary<Transform, WatchState>();
        private static readonly MemberInfo WatchesField = Il2CppCompat.Field(typeof(PlayerBody), "_watches");
        private static readonly List<Tracked> BodyTracked = new List<Tracked>();
        private static readonly List<Transform> WatchTransforms = new List<Transform>();
        // Each body's watches, read through reflection once a second rather than every frame.
        private static readonly Dictionary<PlayerBody, List<Transform>> WatchLists = new Dictionary<PlayerBody, List<Transform>>();
        private static float _nextWatchRead;
        // Made once: a method group passed as a delegate allocates a new one on every call.
        private static readonly Action<BuildJob, FemMesh, string> OnBuiltCall = OnBuilt;
        private static readonly List<KeyValuePair<SkinnedMeshRenderer, Tracked>> EnforceList = new List<KeyValuePair<SkinnedMeshRenderer, Tracked>>();
        // Each skeleton's helper bones, by its pelvis.
        private static readonly Dictionary<Transform, SoftRig.Rig> Rigs = new Dictionary<Transform, SoftRig.Rig>();
        // Renderers whose skeleton cannot take the helper bones: left as made.
        private static readonly HashSet<SkinnedMeshRenderer> Unriggable = new HashSet<SkinnedMeshRenderer>();
        private static readonly Dictionary<PlayerBody, Resolved> ResolvedBy = new Dictionary<PlayerBody, Resolved>();
        private static readonly Resolved NoBody = new Resolved();
        private static readonly GearProfile Profile = new GearProfile();
        private static readonly SoftRig.ShapeInput ShapeIn = new SoftRig.ShapeInput();
        private static readonly SoftRig.JiggleInput JiggleIn = new SoftRig.JiggleInput();

        private static float _nextScan;
        private static float _nextBodySearch;
        private static bool _slowSearchLogged;
        private static float _rebuildAt = -1f;
        private static float _nextHolderSweep;
        private static bool _rebuildClearsCache;
        private static bool _rebuildWipesDisk;
        private static bool _wasActive;
        private static bool _touched;
        private static bool _gearFailLogged;
        private static int _prewarmed;
        private static float _nextJiggleLog;
        private static int _jiggleLogsSkipped;
        private static int _resolveVersion;
        private static string _myGearKey;

        private static bool Active => Plugin.Reshape.Value && Plugin.Templates.Count > 0;

        // When the last look at the bodies ran, and when one last found work left (a mesh to build or swap).
        internal static float LastPassAt = -1f, BusyAt = -1f;

        /// <summary>Whether the reshape still has work on what is shown (false when it is off).</summary>
        internal static bool IsActive => Active;

        public static void Register(PlayerBody body)
        {
            if (body != null && Bodies.Add(body))
            {
                _nextScan = 0f;
            }
        }

        /// <summary>Called when a body changes clothes: look at it on the next frame instead of the next scan.</summary>
        public static void Touch(PlayerBody body)
        {
            Register(body);
            if (body != null)
            {
                _dirty.Add(body);
            }
            _nextScan = 0f;
            _touched = true;
        }

        // ---- per frame ----

        private static float _nextFitLog;

        public static void Update()
        {
            float now = Time.realtimeSinceStartup;
            bool active = Active;
            if (active != _wasActive)
            {
                _wasActive = active;
                if (!active)
                {
                    BuildQueue.Cancel(false);
                    Prewarmer.Reset(); // what was dropped from the queue is looked for again when it is back on
                    RestoreAll();
                }
                _nextScan = 0f;
                _nextBodySearch = 0f;
            }

            if (_rebuildAt >= 0f && now >= _rebuildAt)
            {
                _rebuildAt = -1f;
                BuildQueue.Cancel(_rebuildClearsCache);
                Prewarmer.Reset(); // what was dropped from the queue is looked for again
                RestoreAll();
                if (_rebuildClearsCache)
                {
                    ClearCache();
                }
                if (_rebuildWipesDisk)
                {
                    int deleted = FemCache.DeleteAll(out long freed);
                    Plugin.CacheStatus = $"Deleted {deleted} cached results ({freed / (1024f * 1024f):0.#} MB), rebuilding";
                    Plugin.Log.LogInfo(Plugin.CacheStatus);
                    Prewarmer.Request("clearing the cache");
                }
                _rebuildClearsCache = false;
                _rebuildWipesDisk = false;
                Rescan();
            }

            if (!active)
            {
                // Off, the reshaped copies are still let go once idle (with the same check that nothing shows them), not
                // kept for every outfit seen until the game closes.
                if (now >= _nextBodySearch)
                {
                    Prune();
                    _nextBodySearch = now + BodySearchInterval;
                }
                return;
            }

            if (now >= _nextBodySearch)
            {
                // Bodies are told about as they are set up; this only catches any missed. In raid the game's own list
                // of players is read; a search of the scene costs a long frame there, so it is left to the menus and
                // waits longer the longer it takes.
                var sw = Stopwatch.StartNew();
                var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
                if (world != null && world.AllAlivePlayersList != null)
                {
                    foreach (var player in world.AllAlivePlayersList)
                    {
                        if (player != null)
                        {
                            Register(player.PlayerBody);
                        }
                    }
                }
                else
                {
                    foreach (var body in Object.FindObjectsOfType<PlayerBody>())
                    {
                        Register(body);
                    }
                }
                Prune();
                float ms = (float)sw.Elapsed.TotalMilliseconds;
                _nextBodySearch = now + Mathf.Max(BodySearchInterval, ms * 0.25f);
                if (ms > 20f && !_slowSearchLogged)
                {
                    _slowSearchLogged = true;
                    Plugin.Log.LogInfo($"Body search took {ms:0} ms; next in {_nextBodySearch - now:0} s");
                }
            }

            if (now >= _nextScan)
            {
                _touched = false;
                bool more = Scan();
                Enforce();
                // For the loading cover: when a whole pass last found nothing left to do.
                LastPassAt = now;
                if (more || BuildQueue.WornWaiting)
                {
                    BusyAt = now;
                }
                // Keep going every frame while there is work, otherwise check back in a quarter second.
                _nextScan = more ? 0f : now + ScanInterval;
            }

            try
            {
                GearFit.Update(Infos, now);
            }
            catch (Exception ex)
            {
                // The fit under gear never holds up the reshape itself.
                if (now >= _nextFitLog)
                {
                    _nextFitLog = now + 60f;
                    Plugin.Log.LogError($"Gear fit: {ex}");
                }
            }

            Prewarmer.Tick(Known);
            BuildQueue.Pump(Plugin.BuildBudgetMs.Value, OnBuiltCall);
        }

        private static void OnBuilt(BuildJob job, FemMesh fem, string reason)
        {
            if (fem != null)
            {
                fem.LastUsed = Time.realtimeSinceStartup;
                FemByOriginal[job.Original] = fem;
                FemByMesh[fem.Mesh] = fem;
                Rested.Remove(job.Original);
                _nextScan = 0f; // swap it in now
            }
            else if (reason != null && job.CreateMesh)
            {
                Plugin.Log.LogWarning($"{job.Name}: {reason}, skipped");
                Skipped.Add(job.Original);
                _nextScan = 0f;
            }
            else if (reason != null)
            {
                // Prewarm only: the mesh gets another chance when someone wears it.
                PrewarmFailed.Add(job.Original);
                Plugin.Log.LogDebug($"Prewarm {job.Name}: {reason}");
            }
            else if (++_prewarmed % 25 == 0 || BuildQueue.Waiting == 0)
            {
                Plugin.Log.LogInfo($"Prewarm: {_prewarmed} meshes cached so far");
            }
        }

        public static void LateUpdate()
        {
            if (!Active)
            {
                return;
            }
            // Gear the game put on after this frame's Update (its loading finishes in between) is swapped before the
            // frame is drawn, so it is never seen as made for a frame.
            if (_touched)
            {
                _touched = false;
                if (Scan())
                {
                    _nextScan = 0f;
                }
                Enforce();
            }
            try
            {
                GearFit.PutKnown(Infos, Time.realtimeSinceStartup);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Gear fit: {ex}");
            }
            UpdateWatches();
            UpdateRigs();
        }

        /// <summary>Puts everything back and reshapes it again shortly; wipeDisk also deletes the disk cache.</summary>
        public static void ScheduleRebuild(bool clearCache, bool wipeDisk = false)
        {
            _rebuildAt = Time.realtimeSinceStartup + 0.6f;
            _rebuildClearsCache |= clearCache || wipeDisk;
            _rebuildWipesDisk |= wipeDisk;
            GearReader.InvalidateReads();
        }

        private static bool HasTrackedMesh(SkinnedMeshRenderer renderer, Tracked tracked)
        {
            if (renderer == null)
            {
                return false;
            }
            var mesh = renderer.sharedMesh;
            return mesh != null && GearFit.BaseOf(mesh) == tracked.Fem.Mesh;
        }

        /// <summary>Sets every reshaped renderer's shape weights from the current settings.</summary>
        public static void ApplyWeights()
        {
            _resolveVersion++;
            foreach (var kv in Swapped)
            {
                if (HasTrackedMesh(kv.Key, kv.Value))
                {
                    SetWeights(kv.Key, kv.Value.Fem, kv.Value.Skin);
                    kv.Value.WeightStamp = WeightStamp(kv.Value, kv.Key);
                }
            }
        }

        /// <summary>One character's shape as shown this frame (see Resolved); a body that is not known gets your settings.</summary>
        internal static Resolved Resolve(PlayerBody body)
        {
            Resolved r = NoBody;
            if (body != null && !ResolvedBy.TryGetValue(body, out r))
            {
                ResolvedBy[body] = r = new Resolved();
            }
            if (r.Frame == Time.frameCount && r.Version == _resolveVersion)
            {
                return r;
            }
            r.Frame = Time.frameCount;
            r.Version = _resolveVersion;
            BodyInfo info = null;
            if (body != null)
            {
                Infos.TryGetValue(body, out info);
            }
            ResolveInto(info, r);
            if (body != null && body == ShowMade)
            {
                r.Intensity = 0f;
            }
            return r;
        }

        /// <summary>A body shown as made (the RESHAPE page's compare button), or null.</summary>
        internal static PlayerBody ShowMade { get; private set; }

        public static void SetShowMade(PlayerBody body)
        {
            if (ShowMade != body)
            {
                ShowMade = body;
                ApplyWeights();
            }
        }

        /// <summary>Your own character's shape as shown (the one in raid, else in the menus), for sharing and the profile editor.</summary>
        internal static Resolved MyResolved(out BodyInfo mine)
        {
            mine = null;
            PlayerBody me = null;
            int best = -1;
            foreach (var kv in Infos)
            {
                if (kv.Key == null || kv.Value.Group != Group.Me)
                {
                    continue;
                }
                // The menus show several copies of your character: the one in raid first, then one with its outfit
                // read, then one on screen.
                var info = kv.Value;
                int score = (info.Player != null ? 4 : 0) +
                            (info.TopKey != null || info.ArmorKey != null || info.RigKey != null ? 2 : 0) +
                            (kv.Key.gameObject.activeInHierarchy ? 1 : 0);
                if (score > best)
                {
                    best = score;
                    me = kv.Key;
                    mine = info;
                }
            }
            return Resolve(me);
        }

        /// <summary>What is known of a body (who it is, what it wears), or null before it has been read.</summary>
        internal static BodyInfo InfoOf(PlayerBody body)
        {
            return body != null && Infos.TryGetValue(body, out var info) ? info : null;
        }

        /// <summary>The other Fika players whose bodies are here: profile id and name.</summary>
        internal static List<(string Id, string Name)> PlayersHere()
        {
            return Infos.Values.Where(i => i.Group == Group.Players && i.ProfileId != null)
                        .Select(i => (i.ProfileId, i.Player?.Profile?.Nickname ?? i.ProfileId))
                        .GroupBy(p => p.ProfileId).Select(g => g.First()).ToList();
        }

        private static void ResolveInto(BodyInfo info, Resolved r)
        {
            // Another player in a Fika raid who shared their own shape is shown with it (Sync), or with the shape set for
            // them on this PC's FIKA tab.
            SharedShape shared = null;
            PlayerChoice chosen = null;
            if (info != null && info.Group == Group.Players)
            {
                chosen = FikaPlayers.Get(info.ProfileId);
                if (chosen != null && (chosen.Sync || chosen.Sliders == null))
                {
                    chosen = null;
                }
                if (chosen == null)
                {
                    SharedShapes.TryGet(info.ProfileId, out shared);
                }
            }
            // Outfit profiles: theirs for a Fika player who shared a shape, this PC's for everyone else.
            bool profiled = shared == null && info != null && Plugin.UseProfiles.Value && GearProfiles.Find(info, Profile);
            r.Intensity = shared != null ? shared.Intensity
                        : chosen != null ? Mathf.Clamp(chosen.Intensity, 0f, Plugin.MaxIntensity)
                        : Mathf.Clamp(Plugin.Intensity.Value, 0f, Plugin.MaxIntensity);
            // Other characters each get their own offset on every slider, the same every time they are seen.
            float spread = info != null && info.Group != Group.Me && shared == null && chosen == null ? Plugin.ShapeVariation.Value / 100f * 50f : 0f;
            for (int i = 0; i < Regions.SliderCount; i++)
            {
                float set = shared != null ? shared.Sliders[i] : chosen != null ? chosen.Sliders[i] : Plugin.Slider(i);
                if (profiled)
                {
                    int? own = i == Regions.Count + Regions.BustLift ? Profile.Lift
                             : i == Regions.Count + Regions.BustSpacing ? Profile.Spacing
                             : i == Regions.Count + Regions.BustProjection ? Profile.Projection : null;
                    if (own.HasValue)
                    {
                        set = own.Value;
                    }
                }
                float offset = info != null ? spread * info.Variation[i] : 0f;
                r.Sliders[i] = Mathf.Clamp(set + offset, 0f, 100f);
            }
            // Bots: their own strength, and their bust kept within the bot range.
            if (info != null && info.Group >= Group.Pmcs)
            {
                r.Intensity = Mathf.Min(r.Intensity * Plugin.BotIntensity.Value / 100f, Plugin.MaxIntensity);
                int low = Mathf.Min(Plugin.BotBustMin.Value, Plugin.BotBustMax.Value), high = Mathf.Max(Plugin.BotBustMin.Value, Plugin.BotBustMax.Value);
                r.Sliders[Regions.Bust] = Mathf.Clamp(r.Sliders[Regions.Bust], low, high);
            }

            bool armor = info != null && info.Armor, rig = info != null && info.Rig;
            r.Armor = armor;
            r.Rig = rig;
            // Gear reshaping off: worn gear shapes nothing, whatever an outfit profile says.
            bool shaping = Plugin.ReshapeGear.Value;
            r.Kept = (shaping && armor ? Plugin.BustUnderArmor.Value : shaping && rig ? Plugin.BustUnderRig.Value : 100) / 100f;
            r.Press = (shaping && armor ? Plugin.BustPressArmor.Value : shaping && rig ? Plugin.BustPressRig.Value : 0) / 100f;
            r.Contain = Plugin.BustContain.Value / 100f;
            r.Bridge = Plugin.CleavageBridge.Value / 100f;
            r.Hang = Plugin.BustHang.Value / 100f;
            r.Jiggle = (armor ? Plugin.JiggleUnderArmor.Value : rig ? Plugin.JiggleUnderRig.Value : 100) / 100f;
            r.Room = Plugin.GearBustRoom.Value / 100f;
            if (shared != null)
            {
                // What they see on themselves; settings an older version does not send stay this PC's.
                var t = shared.Tuning;
                r.Kept = Pick(t[SharedShape.Kept], r.Kept);
                r.Press = Pick(t[SharedShape.Press], r.Press);
                r.Contain = Pick(t[SharedShape.Contain], r.Contain);
                r.Bridge = Pick(t[SharedShape.Bridge], r.Bridge);
                r.Hang = Pick(t[SharedShape.Hang], r.Hang);
                r.Jiggle = Pick(t[SharedShape.Jiggle], r.Jiggle);
                r.Room = Pick(t[SharedShape.Room], r.Room);
            }
            else if (profiled)
            {
                if (shaping && Profile.Kept.HasValue) r.Kept = Profile.Kept.Value / 100f;
                if (shaping && Profile.Press.HasValue) r.Press = Profile.Press.Value / 100f;
                if (Profile.Contain.HasValue) r.Contain = Profile.Contain.Value / 100f;
                if (Profile.Looseness.HasValue)
                {
                    r.Bridge = Plugin.BridgeForLooseness(Profile.Looseness.Value) / 100f;
                    r.Hang = Profile.Looseness.Value / 100f;
                }
                if (Profile.Jiggle.HasValue) r.Jiggle = Profile.Jiggle.Value / 100f;
                if (Profile.Room.HasValue) r.Room = Profile.Room.Value / 100f;
            }
        }

        private static float Pick(float shared, float own)
        {
            return shared >= 0f ? shared / 100f : own;
        }

        /// <summary>
        /// How strongly each shape is applied on this body: intensity times the region's slider. The bust slider scales
        /// the made shape's bust up to 50 and grows the added bust above that; under armor or a rig it is squeezed.
        /// The bust looks go with however much bust there is.
        /// </summary>
        private static void FillFactors(PlayerBody body, bool gear, float[] f)
        {
            Fill(Resolve(body), gear, f);
        }

        private static void Fill(Resolved r, bool gear, float[] f)
        {
            for (int i = 0; i < Regions.Count; i++)
            {
                f[i] = r.Intensity * r.Sliders[i] / 50f;
            }
            float bust = r.Sliders[Regions.Bust];
            f[Regions.Bust] = r.Intensity * Mathf.Min(bust, 50f) / 50f * r.Kept;
            f[MeshBuilder.BustShape] = r.Intensity * Mathf.Max(0f, bust - 50f) / 50f * r.Kept;
            if (r.Rig && Plugin.ReshapeGear.Value)
            {
                float cinch = Plugin.HipsUnderRig.Value / 100f;
                f[Regions.Waist] *= cinch;
                f[Regions.Belly] *= cinch;
                f[Regions.Hips] *= cinch;
                f[Regions.Butt] *= cinch;
            }
            if (gear)
            {
                for (int i = 0; i < MeshBuilder.FirstLookShape; i++)
                {
                    f[i] *= Plugin.GearFitStrength.Value;
                }
                // Gear over the bust (plates, straps, rig fronts) is pushed out a little farther than the body grows.
                f[Regions.Bust] *= r.Room;
                f[MeshBuilder.BustShape] *= r.Room;
            }

            // Each look on the made bust and on the added one, as far as each is there (squeezed, and for gear with its
            // room), so gear over the bust takes the same shape as the bust under it.
            for (int look = 0; look < MeshBuilder.Looks; look++)
            {
                // The bridge past 100% joins the cloth: the across shape stays full, the hang comes up to full and the join comes in.
                float amount = look == MeshBuilder.LookContain ? r.Contain
                    : look == MeshBuilder.LookBridge ? Mathf.Min(1f, r.Bridge)
                    : look == MeshBuilder.LookHang ? Mathf.Max(r.Hang, Mathf.Min(1f, r.Bridge - 1f)) : r.Bridge - 1f;
                amount = Mathf.Max(0f, amount);
                f[MeshBuilder.LookShape(look, false)] = amount * f[Regions.Bust];
                f[MeshBuilder.LookShape(look, true)] = amount * f[MeshBuilder.BustShape];
            }
        }

        private static void SetWeights(SkinnedMeshRenderer smr, FemMesh fem, SkinState skin)
        {
            FillFactors(skin.Body, skin.Gear, Factors);
            if (IsBareSkin(smr, fem))
            {
                // Skin follows itself into the cleavage and under the bust; only cloth spans them.
                for (int part = 0; part < 2; part++)
                {
                    Factors[MeshBuilder.LookShape(MeshBuilder.LookBridge, part == 1)] = 0f;
                    Factors[MeshBuilder.LookShape(MeshBuilder.LookHang, part == 1)] = 0f;
                    Factors[MeshBuilder.LookShape(MeshBuilder.LookJoin, part == 1)] = 0f;
                }
            }
            for (int s = 0; s < MeshBuilder.ShapeCount; s++)
            {
                int index = fem.ShapeIndex[s];
                if (index < 0)
                {
                    continue;
                }
                float weight = Mathf.Clamp(100f * Factors[s] / MeshBuilder.MaxScale, 0f, 100f);
                if (Mathf.Abs(smr.GetBlendShapeWeight(index) - weight) > 0.01f)
                {
                    smr.SetBlendShapeWeight(index, weight);
                }
            }
        }

        /// <summary>What SetWeights would write for this renderer. Same stamp: the weights already match.</summary>
        private static int WeightStamp(Tracked t, SkinnedMeshRenderer smr)
        {
            var skin = t.Skin;
            var r = Resolve(skin != null ? skin.Body : null);
            unchecked
            {
                int h = _resolveVersion;
                h = h * 31 + (skin != null && skin.Gear ? 1 : 0);
                h = h * 31 + (int)(r.Intensity * 1000f);
                h = h * 31 + (int)(r.Kept * 1000f);
                h = h * 31 + (int)(r.Press * 1000f);
                h = h * 31 + (int)(r.Contain * 1000f);
                h = h * 31 + (int)(r.Bridge * 1000f);
                h = h * 31 + (int)(r.Hang * 1000f);
                h = h * 31 + (int)(r.Room * 1000f);
                for (int i = 0; i < r.Sliders.Length; i++)
                {
                    h = h * 31 + (int)(r.Sliders[i] * 10f);
                }
                h = h * 31 + Plugin.BareSkinVersion;
                if (t.Fem != null && smr != null)
                {
                    h = h * 31 + (IsBareSkin(smr, t.Fem) ? 1 : 0);
                }
                return h == 0 ? 1 : h;
            }
        }

        private static bool IsBareSkin(SkinnedMeshRenderer smr, FemMesh fem)
        {
            if (fem.BareSkinVersion != Plugin.BareSkinVersion)
            {
                fem.BareSkinVersion = Plugin.BareSkinVersion;
                bool bare = false;
                if (!fem.Gear)
                {
                    bare = Plugin.IsBareSkin(smr.name) || fem.Original != null && Plugin.IsBareSkin(fem.Original.name);
                    foreach (var material in smr.sharedMaterials)
                    {
                        bare |= material != null && Plugin.IsBareSkin(material.name);
                    }
                }
                fem.BareSkin = bare;
            }
            return fem.BareSkin;
        }

        private static bool ShouldReshape(BodyInfo info)
        {
            if (!Plugin.ReshapeGroups[(int)info.Group].Value)
            {
                return false;
            }
            // A Fika player switched off on this PC's FIKA tab, or who switched the reshape off for themselves, is shown as made.
            if (info.Group == Group.Players && FikaPlayers.Get(info.ProfileId) is PlayerChoice choice)
            {
                if (choice.Off)
                {
                    return false;
                }
                // SYNC off: the shape set on this PC, whatever they chose for themselves.
                if (!choice.Sync)
                {
                    return true;
                }
            }
            return info.Group != Group.Players || !SharedShapes.TryGet(info.ProfileId, out var shared) || shared.Enabled;
        }

        /// <summary>Looks at every body again on the next frame.</summary>
        public static void Rescan()
        {
            foreach (var body in Bodies)
            {
                if (body != null)
                {
                    _dirty.Add(body);
                }
            }
            _nextScan = 0f;
        }

        private static BodyInfo ReadInfo(PlayerBody body, float now)
        {
            if (!Infos.TryGetValue(body, out var info))
            {
                Infos[body] = info = new BodyInfo();
            }
            bool dirty = _dirty.Remove(body);
            if (!dirty && info.ReadAt > 0f && now < info.ReadAt + ScanInterval)
            {
                return info;
            }
            info.ReadAt = now;
            try
            {
                GearReader.Read(body, info);
            }
            catch (Exception ex)
            {
                if (!_gearFailLogged)
                {
                    _gearFailLogged = true;
                    Plugin.Log.LogWarning($"Could not read worn gear: {ex}");
                }
            }
            if (ResolvedBy.TryGetValue(body, out var resolved))
            {
                resolved.Frame = -1;
            }
            if (info.Group == Group.Me && info.Player != null)
            {
                // Fika players see your shape with your gear's profiles: send it again when the gear changes.
                string key = $"{info.Armor}|{info.Rig}|{info.ArmorKey}|{info.RigKey}|{info.TopKey}";
                if (key != _myGearKey)
                {
                    _myGearKey = key;
                    SharedShapes.NotifyLocalChanged();
                }
            }
            return info;
        }

        // ---- finding and swapping meshes ----

        /// <summary>Works through the bodies' skins and gear; returns true if work is left for the next frame.</summary>
        private static bool Scan()
        {
            var sw = Stopwatch.StartNew();
            float budget = Plugin.BuildBudgetMs.Value;
            float now = Time.realtimeSinceStartup;

            if (_scanAt <= 0 || _scanAt >= ScanOrder.Count)
            {
                _scanAt = 0;
                ScanOrder.Clear();
                ScanOrder.AddRange(Bodies);
            }
            for (; _scanAt < ScanOrder.Count; _scanAt++)
            {
                var body = ScanOrder[_scanAt];
                if (body == null || body.BodySkins == null)
                {
                    continue;
                }
                var info = ReadInfo(body, now);
                // A retargeted body wears another character's meshes and bones: not reshaped, its gear fitted to her instead.
                bool reshape = ShouldReshape(info);
                bool her = RetargetCompat.IsRetargeted(body);
                info.Retargeted = reshape && her;
                // A body the retarget is about to take is left alone too, so it never meets the reshape's copies (FR-1).
                bool coming = reshape && !her && RetargetCompat.WillTake(body);
                // With the body left as made (a character's own meshes, say), gear made for the field's shape would not sit on
                // it: the gear is fitted to the body that is shown instead, as on a retargeted one.
                bool own = reshape && !her && !Plugin.ReshapeBody.Value && Plugin.ReshapeGear.Value && Plugin.FitGear.Value;
                info.OwnBody = own;
                if (!reshape || her || own || coming)
                {
                    if (info.Reshaped)
                    {
                        // Found out to be someone who is left alone (the profile came after the clothes).
                        RestoreBody(body);
                        info.Reshaped = false;
                    }
                    // Pooled clothes and gear move between bodies: some may arrive here still reshaped.
                    RestoreArrivals(body, info);
                    continue;
                }
                info.Reshaped = true;
                if (Plugin.ReshapeBody.Value)
                {
                    foreach (var kv in body.BodySkins)
                    {
                        var skin = kv.Value as Component;
                        if (skin == null || (!Plugin.ReshapeHeads.Value && kv.Key == EBodyModelPart.Head))
                        {
                            continue;
                        }
                        if (!Visit(body, skin, false, now, sw, budget))
                        {
                            return true;
                        }
                    }
                }
                if (Plugin.ReshapeGear.Value && Plugin.FitGear.Value)
                {
                    foreach (var dress in info.Gear)
                    {
                        if (!Visit(body, dress, true, now, sw, budget))
                        {
                            return true;
                        }
                    }
                }
            }
            _scanAt = 0;
            ScanOrder.Clear();
            return false;
        }

        /// <summary>Swaps what it can on one skin or piece of gear; false when the frame's time is used up.</summary>
        private static bool Visit(PlayerBody body, Component skin, bool gear, float now, Stopwatch sw, float budget)
        {
            if (skin == null || Plugin.IsExcluded(skin.name))
            {
                return true;
            }
            if (!Skins.TryGetValue(skin, out var state))
            {
                if (sw.Elapsed.TotalMilliseconds >= budget)
                {
                    return false;
                }
                Skins[skin] = state = Collect(body, skin);
            }
            state.Body = body; // pooled skins and gear move between bodies
            state.Gear = gear;
            if (state.Complete || now < state.NextTry)
            {
                return true;
            }
            if (sw.Elapsed.TotalMilliseconds >= budget)
            {
                return false;
            }

            state.Complete = Process(state, out bool retry);
            if (!state.Complete)
            {
                if (retry && ++state.Attempts >= MaxAttempts)
                {
                    state.Complete = true; // bones never showed up; leave the rest of this skin alone
                    Plugin.Log.LogInfo($"{skin.name}: bones never bound after {MaxAttempts} tries, left as made");
                }
                else if (retry)
                {
                    state.NextTry = now + 1f;
                }
            }
            // One skin can take longer than the budget: stop here and go on next frame.
            return sw.Elapsed.TotalMilliseconds < budget;
        }

        private static SkinState Collect(PlayerBody body, Component skin)
        {
            var state = new SkinState
            {
                Body = body,
                Renderers = skin.GetComponentsInChildren<SkinnedMeshRenderer>(true),
                Slots = new List<MeshSlot>()
            };

            // Meshes held by skin components (a top's plain / chest-rig / armor variants) are swapped too,
            // so the game switching variants later still picks a reshaped one.
            foreach (var mb in skin.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb != null)
                {
                    AddMeshSlots(mb, state.Slots, true);
                }
            }
            return state;
        }

        /// <summary>
        /// Every mesh an object holds in its Mesh and Mesh[] fields, in the Mesh fields of its structs (a rig's and a
        /// backpack's meshes for with and without armor) and, one level down, in the plain objects of its arrays (an
        /// armband's meshes for each body type).
        /// </summary>
        internal static void AddMeshSlots(object owner, List<MeshSlot> into, bool nested)
        {
            foreach (var field in MeshFields(owner.GetType()))
            {
                var ft = Il2CppCompat.MemberType(field);
                if (ft == typeof(Mesh))
                {
                    into.Add(new MeshSlot { Owner = owner, Field = field });
                }
                else if (Il2CppCompat.IsMeshArray(ft))
                {
                    int n = Il2CppCompat.MeshArrayLength(Il2CppCompat.GetValue(field, owner));
                    for (int i = 0; i < n; i++)
                    {
                        into.Add(new MeshSlot { Owner = owner, Field = field, Index = i });
                    }
                }
                else if (ft.IsValueType)
                {
                    foreach (var inner in StructMeshFields(ft))
                    {
                        into.Add(new MeshSlot { Owner = owner, Field = field, Inner = inner });
                    }
                }
                else if (nested && Il2CppCompat.ObjectArray(Il2CppCompat.GetValue(field, owner)) is object[] items)
                {
                    foreach (var item in items)
                    {
                        if (item != null)
                        {
                            AddMeshSlots(item, into, false);
                        }
                    }
                }
                else if (nested && ft.IsClass && ft != typeof(string) && !typeof(Object).IsAssignableFrom(ft)
                         && Il2CppCompat.GetValue(field, owner) is object held && held != null)
                {
                    AddMeshSlots(held, into, false);
                }
            }
        }

        /// <summary>Mesh and Mesh[] fields, structs with Mesh fields, and arrays of plain objects that have such fields.</summary>
        private static MemberInfo[] MeshFields(Type type)
        {
            if (MeshFieldsByType.TryGetValue(type, out var fields))
            {
                return fields;
            }
            MeshFieldsByType[type] = Array.Empty<MemberInfo>(); // a type holding arrays of itself stops here
            var list = new List<MemberInfo>();
            const BindingFlags Declared = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            for (var t = type; t != null && t != typeof(MonoBehaviour) && t != typeof(object); t = t.BaseType)
            {
                foreach (var member in Members(t, Declared))
                {
                    var ft = Il2CppCompat.MemberType(member);
                    if (ft == null) continue;
                    if (ft == typeof(Mesh) || Il2CppCompat.IsMeshArray(ft) || StructMeshFields(ft).Length > 0)
                    {
                        list.Add(member);
                    }
                    else if (Il2CppCompat.ArrayElement(ft) is Type et && et.IsClass && et != typeof(string)
                             && !typeof(Object).IsAssignableFrom(et) && MeshFields(et).Length > 0)
                    {
                        list.Add(member);
                    }
                    else if (ft.IsClass && ft != typeof(string) && !typeof(Object).IsAssignableFrom(ft)
                             && MeshFields(ft).Length > 0)
                    {
                        list.Add(member);
                    }
                }
            }
            return MeshFieldsByType[type] = list.ToArray();
        }

        static IEnumerable<MemberInfo> Members(Type type, BindingFlags flags)
        {
            foreach (var field in type.GetFields(flags)) yield return field;
            foreach (var property in type.GetProperties(flags))
            {
                if (property.CanRead && property.GetIndexParameters().Length == 0) yield return property;
            }
        }

        /// <summary>The Mesh fields of a struct type; none for anything else.</summary>
        private static MemberInfo[] StructMeshFields(Type type)
        {
            if (StructMeshFieldsByType.TryGetValue(type, out var fields))
            {
                return fields;
            }
            fields = Array.Empty<MemberInfo>();
            if (type.IsValueType && !type.IsPrimitive && !type.IsEnum)
            {
                var list = new List<MemberInfo>();
                const BindingFlags All = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                foreach (var member in Members(type, All))
                    if (Il2CppCompat.MemberType(member) == typeof(Mesh)) list.Add(member);
                fields = list.ToArray();
            }
            return StructMeshFieldsByType[type] = fields;
        }

        /// <summary>Swaps what can be swapped; returns true when nothing is left to do for this skin.</summary>
        private static bool Process(SkinState state, out bool retry)
        {
            retry = false;
            bool done = true;
            foreach (var smr in state.Renderers)
            {
                if (smr == null || smr.sharedMesh == null)
                {
                    continue;
                }
                // A copy fitted under gear (GearFit) counts as the mesh it was made from.
                var mesh = GearFit.BaseOf(smr.sharedMesh);
                if (FemByMesh.TryGetValue(mesh, out var fem))
                {
                    Track(smr, fem, state);
                    continue;
                }
                if (Plugin.IsExcluded(mesh.name) || Unriggable.Contains(smr) || MadeHere(mesh))
                {
                    continue;
                }
                // A made mesh back on a renderer that had the helper bones: its own bones only.
                var bones = smr.bones;
                var own = TrimHelpers(bones);
                // Some of the game's own tops (Killa's) carry one bone more than their mesh has bind poses: the skin
                // only ever uses the first ones, so the reshape is made for those and the spare one is dropped.
                int poses = mesh.bindposes.Length;
                if (poses > 0 && own.Length > poses)
                {
                    Array.Resize(ref own, poses);
                }
                if (own.Length != bones.Length)
                {
                    smr.bones = own;
                }
                switch (GetOrBuild(mesh, own, state.Gear, out fem))
                {
                    case BuildResult.Ready:
                        smr.sharedMesh = fem.Mesh;
                        Track(smr, fem, state);
                        break;
                    case BuildResult.Retry:
                        retry = true;
                        done = false;
                        break;
                    case BuildResult.Pending:
                        done = false;
                        break;
                }
            }

            foreach (var slot in state.Slots)
            {
                var mesh = slot.Get();
                if (mesh == null || FemByMesh.ContainsKey(mesh) || Skipped.Contains(mesh) || Plugin.IsExcluded(mesh.name) || MadeHere(mesh))
                {
                    continue;
                }
                var bones = BonesFor(mesh, state.Renderers);
                if (bones == null)
                {
                    continue; // not a mesh any renderer of this skin can show
                }
                switch (GetOrBuild(mesh, bones, state.Gear, out var fem))
                {
                    case BuildResult.Ready:
                        slot.Set(fem.Mesh);
                        break;
                    case BuildResult.Retry:
                        retry = true;
                        done = false;
                        break;
                    case BuildResult.Pending:
                        done = false;
                        break;
                }
            }
            return done;
        }

        /// <summary>A reshaped copy from before the cache was cleared: never reshaped again.</summary>
        private static bool MadeHere(Mesh mesh) => mesh.name.EndsWith("_fem", StringComparison.Ordinal);

        /// <summary>Bones for a mesh held in a field: those of a renderer of the same skin with as many bones.</summary>
        private static Transform[] BonesFor(Mesh mesh, SkinnedMeshRenderer[] renderers)
        {
            int count = mesh.bindposes.Length;
            if (count == 0)
            {
                return null;
            }
            foreach (var smr in renderers)
            {
                if (smr == null || smr.sharedMesh == null)
                {
                    continue;
                }
                // A reshaped mesh counts as the bones it had before the helpers were added.
                int own = FemByMesh.TryGetValue(GearFit.BaseOf(smr.sharedMesh), out var fem) && fem.Rigged ? fem.BoneCount : smr.sharedMesh.bindposes.Length;
                if (own == count)
                {
                    return TrimHelpers(smr.bones);
                }
            }
            return null;
        }

        private static bool CarriesShapes(Mesh mesh)
        {
            int shapeCount = mesh.blendShapeCount;
            for (int s = 0; s < shapeCount; s++)
            {
                if (mesh.GetBlendShapeName(s).StartsWith(MeshBuilder.ShapeName + "_", StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        private static BuildResult GetOrBuild(Mesh original, Transform[] bones, bool gear, out FemMesh fem)
        {
            if (FemByOriginal.TryGetValue(original, out fem))
            {
                return BuildResult.Ready;
            }
            if (Skipped.Contains(original))
            {
                return BuildResult.Skip;
            }
            if (BuildQueue.IsPending(original))
            {
                BuildQueue.Request(original, null, null, true, gear); // make sure it is built as a mesh, not just cached
                return BuildResult.Pending;
            }
            // Another mod's copy of a reshaped mesh (the retarget's conformed gear) already carries the shapes: leave it.
            if (CarriesShapes(original))
            {
                Skipped.Add(original);
                Plugin.Log.LogInfo($"{original.name}: already carries the reshape, left as it is");
                return BuildResult.Skip;
            }

            // Bones are bound a little after the skin appears (seen on Killa): try again shortly.
            int boneCount = original.bindposes.Length;
            if (boneCount == 0)
            {
                Skipped.Add(original);
                return BuildResult.Skip;
            }
            if (bones == null || bones.Length != boneCount || Array.TrueForAll(bones, b => b == null))
            {
                if (WarnedRetry.Add(original))
                {
                    int nulls = bones == null ? -1 : Array.FindAll(bones, b => b == null).Length;
                    Plugin.Log.LogInfo($"{original.name}: bones not bound yet, will retry ({(bones == null ? "no bones" : bones.Length + " bones, " + nulls + " empty")}, mesh made for {boneCount})");
                }
                return BuildResult.Retry;
            }

            var names = new string[bones.Length];
            for (int i = 0; i < bones.Length; i++)
            {
                names[i] = bones[i] != null ? bones[i].name : null;
            }
            BuildQueue.Request(original, names, MeshBuilder.HeadBones(bones), true, gear);
            return BuildResult.Pending;
        }

        private static void Track(SkinnedMeshRenderer smr, FemMesh fem, SkinState state)
        {
            var t = new Tracked { Fem = fem, Skin = state };
            Swapped[smr] = t;
            if (BindBones(smr, t, true))
            {
                SetWeights(smr, fem, state);
                t.WeightStamp = WeightStamp(t, smr);
            }
        }

        // ---- helper bones ----

        /// <summary>A renderer's bones without the helper bones at their end.</summary>
        private static Transform[] TrimHelpers(Transform[] bones)
        {
            int n = bones.Length;
            while (n > 0 && SoftRig.IsHelper(bones[n - 1]))
            {
                n--;
            }
            if (n == bones.Length)
            {
                return bones;
            }
            var own = new Transform[n];
            Array.Copy(bones, own, n);
            return own;
        }

        /// <summary>
        /// Gives a reshaped mesh's renderer its own bones and, for a mesh with helper bones, its skeleton's helpers after
        /// them. Reads the bones back only when the mesh or body changed, now and then, or when asked (check). False when
        /// the skeleton cannot take the helpers: the made mesh is put back and the renderer left alone.
        /// </summary>
        private static bool BindBones(SkinnedMeshRenderer smr, Tracked t, bool check)
        {
            var fem = t.Fem;
            float now = Time.realtimeSinceStartup;
            if (!check && t.BoundMesh == fem.Mesh && t.BoundBody == t.Skin.Body && (t.Rig == null || t.Rig.Alive)
                && now < t.NextBoneCheck)
            {
                return true;
            }
            t.NextBoneCheck = now + BoneCheckInterval;
            t.BoundMesh = fem.Mesh;
            t.BoundBody = t.Skin.Body;
            var bones = smr.bones;
            var own = TrimHelpers(bones);
            if (own.Length > fem.BoneCount && fem.BoneCount > 0)
            {
                Array.Resize(ref own, fem.BoneCount); // a spare bone past the mesh's own (Killa's top)
            }
            t.Bones = own;
            if (!fem.Rigged)
            {
                t.Rig = null;
                if (own.Length != bones.Length)
                {
                    smr.bones = own;
                }
                return true;
            }
            if (own.Length != fem.BoneCount)
            {
                t.BoundMesh = null; // not bound: looked at again on the next pass, not after the usual wait
                return true; // not the bones this mesh was made for (yet): looked at again on the next check
            }
            var rig = RigFor(own, fem.Template.Rig);
            if (rig == null)
            {
                // Gear back in the game's pool has no bones until it is worn again, and is looked at afresh then.
                if (Array.Exists(own, b => b != null))
                {
                    Plugin.Log.LogWarning($"{smr.name}: no chest bone under its pelvis for the helper bones, left as made");
                    Unriggable.Add(smr);
                }
                Swapped.Remove(smr);
                PutBack(smr, fem);
                t.Skin.Complete = false;
                t.Skin.Attempts = 0;
                return false;
            }
            t.Rig = rig;
            int n = own.Length;
            bool bound = bones.Length == n + SoftRig.Helpers;
            for (int h = 0; bound && h < SoftRig.Helpers; h++)
            {
                bound = bones[n + h] == rig.Bones[h];
            }
            if (!bound)
            {
                var all = new Transform[n + SoftRig.Helpers];
                Array.Copy(own, all, n);
                Array.Copy(rig.Bones, 0, all, n, SoftRig.Helpers);
                smr.bones = all;
            }
            return true;
        }

        /// <summary>The helper bones of the skeleton some bones belong to, made if needed; null if it has no pelvis and chest.</summary>
        private static SoftRig.Rig RigFor(Transform[] bones, RigLayout layout)
        {
            if (layout == null)
            {
                return null;
            }
            Transform pelvis = null;
            foreach (var bone in bones)
            {
                if ((pelvis = SoftRig.PelvisOf(bone)) != null)
                {
                    break;
                }
            }
            if (pelvis == null)
            {
                return null;
            }
            if (Rigs.TryGetValue(pelvis, out var rig) && rig.Alive)
            {
                // The body model changed. A mesh still made for the old one (waiting for its rebuild) does not take the
                // rig back, or the two would swap it to and fro, restarting the jiggle each time.
                if (rig.Layout != layout && (IsCurrent(layout) || !IsCurrent(rig.Layout)))
                {
                    rig.SetLayout(layout);
                }
                return rig;
            }
            rig = SoftRig.Rig.Create(pelvis, layout);
            if (rig != null)
            {
                Rigs[pelvis] = rig;
            }
            return rig;
        }

        /// <summary>Whether the layout belongs to a body model in use now.</summary>
        private static bool IsCurrent(RigLayout layout)
        {
            foreach (var template in Plugin.Templates.Values)
            {
                if (template.Rig == layout)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>Puts a renderer's made mesh back, with its own bones.</summary>
        private static void PutBack(SkinnedMeshRenderer smr, FemMesh fem)
        {
            if (fem.Rigged)
            {
                var bones = smr.bones;
                var own = TrimHelpers(bones);
                smr.sharedMesh = fem.Original;
                if (own.Length != bones.Length)
                {
                    smr.bones = own;
                }
                return;
            }
            smr.sharedMesh = fem.Original;
        }

        /// <summary>Puts reshaped meshes back where the game switched a renderer's mesh, and keeps the weights set.</summary>
        private static void Enforce()
        {
            List<SkinnedMeshRenderer> gone = null;
            // BindBones can let go of a renderer: go through a copy.
            EnforceList.Clear();
            EnforceList.AddRange(Swapped);
            foreach (var kv in EnforceList)
            {
                var smr = kv.Key;
                var t = kv.Value;
                if (smr == null)
                {
                    (gone = gone ?? new List<SkinnedMeshRenderer>()).Add(smr);
                    continue;
                }
                if (smr.sharedMesh == null)
                {
                    // The game took its mesh away: nothing to keep in shape (and a freed copy would compare equal to none).
                    continue;
                }
                var mesh = GearFit.BaseOf(smr.sharedMesh);
                if (mesh != t.Fem.Mesh)
                {
                    if (mesh != null && FemByMesh.TryGetValue(mesh, out var other))
                    {
                        t.Fem = other;
                    }
                    else if (mesh != null && FemByOriginal.TryGetValue(mesh, out other))
                    {
                        smr.sharedMesh = other.Mesh;
                        t.Fem = other;
                    }
                    else
                    {
                        // A mesh not seen yet: let the skin be looked at again, with its own bones.
                        if (t.Rig != null)
                        {
                            var bones = smr.bones;
                            var own = TrimHelpers(bones);
                            if (own.Length != bones.Length)
                            {
                                smr.bones = own;
                            }
                            t.Rig = null;
                        }
                        t.BoundMesh = null;
                        t.WeightStamp = 0;
                        t.Skin.Complete = false;
                        t.Skin.Attempts = 0;
                        continue;
                    }
                }
                if (!BindBones(smr, t, false))
                {
                    continue;
                }
                int stamp = WeightStamp(t, smr);
                if (stamp != t.WeightStamp)
                {
                    SetWeights(smr, t.Fem, t.Skin);
                    t.WeightStamp = stamp;
                }
            }
            if (gone != null)
            {
                foreach (var smr in gone)
                {
                    Swapped.Remove(smr);
                }
            }
        }

        private static void Prune()
        {
            Bodies.RemoveWhere(b => b == null);
            _dirty.RemoveWhere(b => b == null);
            var deadBodies = new List<PlayerBody>();
            foreach (var body in Infos.Keys)
            {
                if (body == null)
                {
                    deadBodies.Add(body);
                }
            }
            foreach (var body in deadBodies)
            {
                Infos.Remove(body);
            }
            var deadResolved = new List<PlayerBody>();
            foreach (var body in ResolvedBy.Keys)
            {
                if (body == null)
                {
                    deadResolved.Add(body);
                }
            }
            foreach (var body in deadResolved)
            {
                ResolvedBy.Remove(body);
            }
            var deadRigs = new List<Transform>();
            foreach (var kv in Rigs)
            {
                if (kv.Key == null || !kv.Value.Alive)
                {
                    deadRigs.Add(kv.Key);
                }
            }
            foreach (var pelvis in deadRigs)
            {
                Rigs.Remove(pelvis);
            }
            Unriggable.RemoveWhere(smr => smr == null);
            var deadSkins = new List<Component>();
            foreach (var kv in Skins)
            {
                if (kv.Key == null)
                {
                    deadSkins.Add(kv.Key);
                }
            }
            foreach (var key in deadSkins)
            {
                Skins.Remove(key);
            }
            var deadWatches = new List<Transform>();
            foreach (var kv in Watches)
            {
                if (kv.Key == null)
                {
                    deadWatches.Add(kv.Key);
                }
            }
            foreach (var key in deadWatches)
            {
                Watches.Remove(key);
            }
            CheckEmptyRenderers();
            PruneMeshes();
        }

        /// <summary>
        /// Frees the reshaped copies of meshes the game has unloaded (bundles are unloaded between raids), unless
        /// something still shows them. Without this every raid would add its bots' outfits to memory again.
        /// </summary>
        private static void PruneMeshes()
        {
            Skipped.RemoveWhere(m => m == null);
            WarnedRetry.RemoveWhere(m => m == null);
            PrewarmFailed.RemoveWhere(m => m == null);
            Rested.RemoveWhere(m => m == null);

            var inUse = new HashSet<Mesh>();
            foreach (var smr in Swapped.Keys)
            {
                if (smr != null && smr.sharedMesh != null)
                {
                    inUse.Add(smr.sharedMesh);
                    inUse.Add(GearFit.BaseOf(smr.sharedMesh));
                }
            }
            foreach (var state in Skins.Values)
            {
                foreach (var slot in state.Slots)
                {
                    if (!(slot.Owner is Object owner) || owner != null)
                    {
                        var mesh = slot.Get();
                        if (mesh != null)
                        {
                            inUse.Add(mesh);
                        }
                    }
                }
            }

            // Unloaded meshes, and meshes still loaded that no tracked renderer has shown for IdleFreeSeconds (every
            // outfit seen in a raid would otherwise stay reshaped in memory: 25-80 MB for a large one).
            float clock = Time.realtimeSinceStartup;
            List<Mesh> unloaded = null;
            foreach (var kv in FemByOriginal)
            {
                var fem = kv.Value;
                if (kv.Key != null)
                {
                    if (fem.Mesh != null && inUse.Contains(fem.Mesh))
                    {
                        fem.LastUsed = clock;
                        continue;
                    }
                    if (clock - fem.LastUsed < IdleFreeSeconds || BuildQueue.IsPending(kv.Key))
                    {
                        continue;
                    }
                }
                (unloaded = unloaded ?? new List<Mesh>()).Add(kv.Key);
            }
            if (unloaded == null)
            {
                return;
            }

            // Gear in the game's pool is not tracked but can still hold a reshaped mesh, and shows nothing once it is
            // freed: look through the whole scene before freeing anything (at most every half minute).
            bool untracked = unloaded.Exists(m => FemByOriginal[m].Mesh != null && !inUse.Contains(FemByOriginal[m].Mesh));
            if (untracked)
            {
                float now = Time.realtimeSinceStartup;
                if (now < _nextHolderSweep)
                {
                    return;
                }
                _nextHolderSweep = now + 30f;
                var held = new List<SkinnedMeshRenderer>();
                var heldSlots = new List<MeshSlot>();
                FindHolders(held, heldSlots);
                foreach (var smr in held)
                {
                    inUse.Add(smr.sharedMesh);
                    inUse.Add(GearFit.BaseOf(smr.sharedMesh)); // a fitted copy still needs the mesh it was made from
                }
                foreach (var slot in heldSlots)
                {
                    inUse.Add(slot.Get());
                }
            }

            int freed = 0, idle = 0;
            var names = new List<string>();
            foreach (var original in unloaded)
            {
                var fem = FemByOriginal[original];
                if (fem.Mesh != null && inUse.Contains(fem.Mesh))
                {
                    fem.LastUsed = clock; // an untracked holder still shows it
                    continue;
                }
                if (fem.Mesh != null && names.Count < 16)
                {
                    names.Add(fem.Mesh.name + (original != null ? " (idle)" : ""));
                }
                if (original != null)
                {
                    Rested.Add(original);
                    idle++;
                }
                FemByOriginal.Remove(original);
                FemByMesh.Remove(fem.Mesh);
                if (fem.Mesh != null)
                {
                    Object.Destroy(fem.Mesh);
                }
                freed++;
            }
            if (freed > 0)
            {
                Plugin.Log.LogInfo($"Freed {freed} reshaped meshes: {freed - idle} the game has unloaded, {idle} nobody wore for {IdleFreeSeconds / 60f:0} minutes ({string.Join(", ", names)})");
                _emptyCheckAt = Time.realtimeSinceStartup + 1f;
            }
        }

        private static float _emptyCheckAt = -1f;

        /// <summary>A second after a free: any shown renderer left with no mesh is named, with what it belongs to.</summary>
        private static void CheckEmptyRenderers()
        {
            if (_emptyCheckAt < 0f || Time.realtimeSinceStartup < _emptyCheckAt)
            {
                return;
            }
            _emptyCheckAt = -1f;
            var empty = new List<string>();
            foreach (var smr in Object.FindObjectsOfType<SkinnedMeshRenderer>())
            {
                if (smr != null && smr.enabled && smr.sharedMesh == null && empty.Count < 24)
                {
                    var t = smr.transform;
                    string path = t.name;
                    for (int i = 0; i < 4 && t.parent != null; i++)
                    {
                        t = t.parent;
                        path = t.name + "/" + path;
                    }
                    empty.Add(path + (Swapped.ContainsKey(smr) ? " [tracked]" : ""));
                }
            }
            Plugin.Log.LogInfo(empty.Count == 0
                ? "After the free: no shown renderer is left without a mesh"
                : $"After the free: {empty.Count} shown renderer(s) left without a mesh: {string.Join("; ", empty)}");
        }

        /// <summary>Puts one body's original meshes back and forgets its skins.</summary>
        /// <summary>
        /// Puts the body's original meshes back at once, fit copies first: called just before the retarget is attached
        /// to it, so the retarget never reads the reshaped copies (the scan would only put them back a moment later).
        /// </summary>
        internal static void ReleaseNow(PlayerBody body)
        {
            if (body == null)
            {
                return;
            }
            try
            {
                int swapped = 0;
                foreach (var kv in Swapped)
                {
                    if (kv.Value.Skin.Body == body)
                    {
                        swapped++;
                    }
                }
                if (swapped > 0)
                {
                    Plugin.Log.LogInfo($"Retarget: {swapped} reshaped meshes put back before it is attached");
                }
                GearFit.ReleaseBodyNow(body);
                RestoreBody(body);
                if (Infos.TryGetValue(body, out var info))
                {
                    info.Reshaped = false;
                    RestoreArrivals(body, info);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Putting the originals back before the retarget: {ex.Message}");
            }
        }

        private static void RestoreBody(PlayerBody body)
        {
            var renderers = new List<SkinnedMeshRenderer>();
            foreach (var kv in Swapped)
            {
                if (kv.Value.Skin.Body == body)
                {
                    renderers.Add(kv.Key);
                }
            }
            foreach (var smr in renderers)
            {
                if (smr != null && smr.sharedMesh != null && FemByMesh.TryGetValue(GearFit.BaseOf(smr.sharedMesh), out var fem))
                {
                    PutBack(smr, fem);
                }
                Swapped.Remove(smr);
            }
            var skins = new List<Component>();
            foreach (var kv in Skins)
            {
                if (kv.Value.Body != body)
                {
                    continue;
                }
                skins.Add(kv.Key);
                foreach (var slot in kv.Value.Slots)
                {
                    if (slot.Owner is Object owner && owner == null)
                    {
                        continue;
                    }
                    var mesh = slot.Get();
                    if (mesh != null && FemByMesh.TryGetValue(mesh, out var fem))
                    {
                        slot.Set(fem.Original);
                    }
                }
            }
            foreach (var skin in skins)
            {
                Skins.Remove(skin);
            }
        }

        /// <summary>Puts back the original meshes of a body's current skins and gear that were reshaped elsewhere.</summary>
        private static void RestoreArrivals(PlayerBody body, BodyInfo info)
        {
            foreach (var kv in body.BodySkins)
            {
                if (kv.Value is Component skin && skin != null && Skins.TryGetValue(skin, out var state))
                {
                    RestoreSkin(skin, state);
                }
            }
            foreach (var dress in info.Gear)
            {
                if (dress != null && Skins.TryGetValue(dress, out var state))
                {
                    RestoreSkin(dress, state);
                }
            }
        }

        private static void RestoreSkin(Component skin, SkinState state)
        {
            foreach (var smr in state.Renderers)
            {
                if (smr == null)
                {
                    continue;
                }
                if (smr.sharedMesh != null && FemByMesh.TryGetValue(GearFit.BaseOf(smr.sharedMesh), out var fem))
                {
                    PutBack(smr, fem);
                }
                Swapped.Remove(smr);
            }
            foreach (var slot in state.Slots)
            {
                if (slot.Owner is Object owner && owner == null)
                {
                    continue;
                }
                var mesh = slot.Get();
                if (mesh != null && FemByMesh.TryGetValue(mesh, out var fem))
                {
                    slot.Set(fem.Original);
                }
            }
            Skins.Remove(skin);
        }

        /// <summary>Runs one step of putting things back; a failure is logged and the rest still runs.</summary>
        private static void Guard(string what, Action step)
        {
            try
            {
                step();
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Putting back {what} failed: {ex}");
            }
        }

        private static void RestoreAll()
        {
            // Each part on its own: one that fails still leaves the rest put back and everything forgotten after.
            int restored = 0;
            Guard("gear fit", GearFit.ReleaseAll);
            foreach (var kv in Swapped)
            {
                Guard("a worn mesh", () =>
                {
                    if (kv.Key != null && kv.Key.sharedMesh != null && FemByMesh.TryGetValue(GearFit.BaseOf(kv.Key.sharedMesh), out var fem))
                    {
                        PutBack(kv.Key, fem);
                        restored++;
                    }
                });
            }
            foreach (var state in Skins.Values)
            {
                foreach (var slot in state.Slots)
                {
                    Guard("a mesh slot", () =>
                    {
                        if (slot.Owner is Object owner && owner == null)
                        {
                            return;
                        }
                        var mesh = slot.Get();
                        if (mesh != null && FemByMesh.TryGetValue(mesh, out var fem))
                        {
                            slot.Set(fem.Original);
                        }
                    });
                }
            }
            // Gear in the game's pool (and copies the game made of reshaped gear) can hold reshaped meshes untracked; left
            // so, it shows nothing once the cache is cleared.
            var strays = new List<SkinnedMeshRenderer>();
            var straySlots = new List<MeshSlot>();
            Guard("finding meshes", () => FindHolders(strays, straySlots));
            foreach (var smr in strays)
            {
                Guard("a held mesh", () =>
                {
                    if (FemByMesh.TryGetValue(GearFit.BaseOf(smr.sharedMesh), out var fem))
                    {
                        PutBack(smr, fem);
                        restored++;
                    }
                });
            }
            foreach (var slot in straySlots)
            {
                Guard("a held slot", () =>
                {
                    var mesh = slot.Get();
                    if (mesh != null && FemByMesh.TryGetValue(mesh, out var fem))
                    {
                        slot.Set(fem.Original);
                    }
                });
            }
            foreach (var kv in Watches)
            {
                Guard("a bone", () =>
                {
                    if (kv.Key != null && kv.Value.Written && kv.Key.localPosition == kv.Value.WrittenPos)
                    {
                        kv.Key.localPosition = kv.Value.OrigPos;
                        kv.Key.localScale = kv.Value.OrigScale;
                    }
                });
            }
            foreach (var rig in Rigs.Values)
            {
                Guard("a jiggle rig", rig.Destroy);
            }
            Swapped.Clear();
            Skins.Clear();
            Watches.Clear();
            Rigs.Clear();
            Unriggable.Clear();
            ResolvedBy.Clear();
            if (restored > 0)
            {
                Plugin.Log.LogInfo($"Restored {restored} meshes");
            }
        }

        /// <summary>
        /// Every renderer and gear component in the scene, tracked or not, that holds one of the reshaped meshes now
        /// made: gear back in the game's pool, and copies the game made of reshaped gear, are not tracked.
        /// </summary>
        private static void FindHolders(List<SkinnedMeshRenderer> renderers, List<MeshSlot> slots)
        {
            if (FemByMesh.Count == 0)
            {
                return;
            }
            foreach (var smr in Resources.FindObjectsOfTypeAll<SkinnedMeshRenderer>())
            {
                if (smr != null && smr.gameObject.scene.IsValid() && smr.sharedMesh != null && FemByMesh.ContainsKey(GearFit.BaseOf(smr.sharedMesh)))
                {
                    renderers.Add(smr);
                }
            }
            // The gear component types seen so far that hold meshes (a top's or backpack's variants).
            var types = new List<Type>();
            foreach (var kv in MeshFieldsByType)
            {
                if (kv.Value.Length > 0 && typeof(Component).IsAssignableFrom(kv.Key))
                {
                    types.Add(kv.Key);
                }
            }
            var found = new List<MeshSlot>();
            var seen = new HashSet<Object>();
            foreach (var type in types)
            {
                foreach (var o in Resources.FindObjectsOfTypeAll(type.ToIl2Cpp()))
                {
                    if (!(o is Component c) || c == null || !c.gameObject.scene.IsValid() || !seen.Add(c))
                    {
                        continue;
                    }
                    found.Clear();
                    AddMeshSlots(c, found, true);
                    foreach (var slot in found)
                    {
                        var mesh = slot.Get();
                        if (mesh != null && FemByMesh.ContainsKey(mesh))
                        {
                            slots.Add(slot);
                        }
                    }
                }
            }
        }

        private static void ClearCache()
        {
            foreach (var fem in FemByOriginal.Values)
            {
                Object.Destroy(fem.Mesh);
            }
            FemByOriginal.Clear();
            Rested.Clear();
            FemByMesh.Clear();
            Skipped.Clear();
            WarnedRetry.Clear();
            PrewarmFailed.Clear();
            Prewarmer.Reset();
        }

        // ---- watches ----

        /// <summary>
        /// The watch hands are separate objects on a pluggable bone at the wrist. The dial they sit on is part of
        /// the reshaped sleeve, so move them along with it: the dial's rigid part if there is one, else the field.
        /// </summary>
        private static void UpdateWatches()
        {
            if (WatchesField == null)
            {
                return;
            }
            float now = Time.realtimeSinceStartup;
            bool read = now >= _nextWatchRead;
            if (read)
            {
                _nextWatchRead = now + 1f;
                WatchLists.Clear();
            }
            foreach (var body in Bodies)
            {
                if (body == null)
                {
                    continue;
                }
                if (!WatchLists.TryGetValue(body, out var watches))
                {
                    if (!read)
                    {
                        continue; // a body new since the last read gets its watches at the next one
                    }
                    watches = new List<Transform>();
                    CollectTransforms(Il2CppCompat.GetValue(WatchesField, body), watches);
                    WatchLists[body] = watches;
                }
                WatchTransforms.Clear();
                foreach (var watch in watches)
                {
                    if (watch != null)
                    {
                        WatchTransforms.Add(watch);
                    }
                }
                if (WatchTransforms.Count == 0)
                {
                    continue;
                }

                BodyTracked.Clear();
                foreach (var kv in Swapped)
                {
                    if (kv.Value.Skin.Body == body && !kv.Value.Skin.Gear && kv.Key != null && kv.Key.enabled
                        && kv.Key.gameObject.activeInHierarchy && HasTrackedMesh(kv.Key, kv.Value))
                    {
                        BodyTracked.Add(kv.Value);
                    }
                }

                // A body that is not reshaped has nothing tracked, so its watch goes back to (and stays at) its own place.
                FillFactors(body, false, Factors);
                foreach (var watch in WatchTransforms)
                {
                    MoveWatch(watch, Factors);
                }
            }
        }

        private static void CollectTransforms(object value, List<Transform> into)
        {
            if (value is Component c)
            {
                if (c != null)
                {
                    into.Add(c.transform);
                }
            }
            else if (value is IEnumerable list && !(value is string))
            {
                foreach (var item in list)
                {
                    if (item is Component ic && ic != null)
                    {
                        into.Add(ic.transform);
                    }
                }
            }
        }

        private static void MoveWatch(Transform watch, float[] factors)
        {
            if (!Watches.TryGetValue(watch, out var ws))
            {
                Watches[watch] = ws = new WatchState { OrigPos = watch.localPosition, OrigScale = watch.localScale };
            }
            else if (ws.Written && (watch.localPosition != ws.WrittenPos || watch.localScale != ws.WrittenScale))
            {
                // The game moved it since (plugged onto another bone): that is the new rest place.
                ws.OrigPos = watch.localPosition;
                ws.OrigScale = watch.localScale;
            }

            var parent = watch.parent;
            Vector3 p = parent != null ? parent.TransformPoint(ws.OrigPos) : ws.OrigPos;
            Vector3 target = p;
            float scale = 1f;

            if (!TryRigidTarget(p, factors, true, ref target, ref scale) && !TryRigidTarget(p, factors, false, ref target, ref scale))
            {
                TryFieldTarget(watch, p, factors[Regions.Wrists], ref target);
            }

            Vector3 local = parent != null ? parent.InverseTransformPoint(target) : target;
            Vector3 localScale = ws.OrigScale * scale;
            watch.localPosition = local;
            watch.localScale = localScale;
            ws.WrittenPos = watch.localPosition;
            ws.WrittenScale = watch.localScale;
            ws.Written = true;
        }

        /// <summary>Nearest rigid part (first-person hands first) within reach of p: move p with it.</summary>
        private static bool TryRigidTarget(Vector3 p, float[] factors, bool hands, ref Vector3 target, ref float scale)
        {
            float best = WatchReach * WatchReach;
            Tracked bestT = null;
            RigidPart bestPart = null;
            Vector3 bestM = Vector3.zero;
            foreach (var t in BodyTracked)
            {
                if (t.Fem.Hands != hands)
                {
                    continue;
                }
                foreach (var part in t.Fem.RigidParts)
                {
                    var bone = part.Bone < t.Bones.Length ? t.Bones[part.Bone] : null;
                    if (bone == null)
                    {
                        continue;
                    }
                    Vector3 m = part.BindInverse.MultiplyPoint3x4(bone.InverseTransformPoint(p));
                    float d = part.Bounds.SqrDistance(m);
                    if (d <= best)
                    {
                        best = d;
                        bestT = t;
                        bestPart = part;
                        bestM = m;
                    }
                }
            }
            if (bestPart == null)
            {
                return false;
            }
            float intensity = factors[bestPart.Region];
            Vector3 moved = bestM + intensity * (bestPart.Apply(bestM) - bestM);
            target = bestT.Bones[bestPart.Bone].TransformPoint(bestPart.Bind.MultiplyPoint3x4(moved));
            scale = 1f + intensity * (bestPart.Scale - 1f);
            return true;
        }

        /// <summary>No rigid dial nearby: move p the way the reshape moves the sleeve surface under it.</summary>
        private static void TryFieldTarget(Transform watch, Vector3 p, float intensity, ref Vector3 target)
        {
            for (int pass = 0; pass < 2; pass++)
            {
                foreach (var t in BodyTracked)
                {
                    if (t.Fem.Hands != (pass == 0))
                    {
                        continue;
                    }
                    for (var a = watch.parent; a != null; a = a.parent)
                    {
                        int b = Array.IndexOf(t.Bones, a);
                        if (b < 0 || b >= t.Fem.Bindposes.Length)
                        {
                            continue;
                        }
                        var bind = t.Fem.Bindposes[b];
                        Vector3 m = bind.inverse.MultiplyPoint3x4(a.InverseTransformPoint(p));
                        if (t.Fem.SampleDelta(m, out var delta))
                        {
                            target = a.TransformPoint(bind.MultiplyPoint3x4(m + intensity * delta));
                        }
                        return;
                    }
                }
            }
        }

        // ---- helper bone poses and jiggle ----

        /// <summary>
        /// Poses every skeleton's helper bones from its character's settings, and moves them in jiggle while the character
        /// is nearby and visible. A skeleton's helpers move every reshaped mesh skinned to them, so the skin, the clothing
        /// and the gear over the bust and butt move together.
        /// </summary>
        private static void UpdateRigs()
        {
            foreach (var rig in Rigs.Values)
            {
                rig.Renderers.Clear();
                rig.Body = null;
            }
            foreach (var kv in Swapped)
            {
                var t = kv.Value;
                var rig = t.Rig;
                if (rig == null || !HasTrackedMesh(kv.Key, t))
                {
                    continue;
                }
                rig.Renderers.Add(kv.Key);
                // The body the skin belongs to, rather than gear that may be on its way to another.
                if (rig.Body == null || !t.Skin.Gear)
                {
                    rig.Body = t.Skin.Body;
                }
            }

            bool on = Plugin.Jiggle.Value;
            // The game's own camera in raid (read without making one), the tagged main camera elsewhere.
            var manager = EFT.CameraControl.CameraManager.Instance;
            var camera = manager != null && manager.Camera != null && manager.Camera.isActiveAndEnabled ? manager.Camera : Camera.main;
            float now = Time.realtimeSinceStartup;
            foreach (var rig in Rigs.Values)
            {
                if (rig.Alive)
                {
                    UpdateRig(rig, on, camera, now);
                }
            }
        }

        /// <summary>
        /// One skeleton: the shape pose, then the jiggle. Starting and stopping the jiggle (going off screen, out of
        /// range, the setting turned off) fade in and out instead of switching, and a moment off screen is not a stop.
        /// </summary>
        private static void UpdateRig(SoftRig.Rig rig, bool on, Camera camera, float now)
        {
            if (rig.Renderers.Count == 0)
            {
                // Nothing reshaped on it now: at rest, as made.
                for (int h = 0; h < SoftRig.Helpers; h++)
                {
                    rig.Shape[h] = HelperPose.Rest;
                }
                rig.ApplyShape();
                rig.StillJiggle();
                rig.Fade = 0f;
                rig.Moving = false;
                return;
            }
            var body = rig.Body;
            var r = Resolve(body);
            Fill(r, false, Factors);
            // The shape poses turn and scale as far as there is a bust (squeezed or not) and move as far as it is shown.
            float bust = r.Sliders[Regions.Bust];
            ShapeIn.Lift = r.Look(Regions.BustLift);
            ShapeIn.Spacing = r.Look(Regions.BustSpacing);
            ShapeIn.Projection = r.Look(Regions.BustProjection);
            ShapeIn.Press = r.Press;
            ShapeIn.BustTurn = Mathf.Clamp01(r.Intensity * bust / 50f);
            ShapeIn.BustMove = Factors[Regions.Bust] + 0.5f * Factors[MeshBuilder.BustShape];
            ShapeIn.ButtLift = r.Look(Regions.ButtLift);
            ShapeIn.ButtProjection = r.Look(Regions.ButtProjection);
            ShapeIn.ButtTurn = Mathf.Clamp01(Factors[Regions.Butt]);
            SoftRig.Shape(ShapeIn, rig.Shape);
            rig.ApplyShape();

            string rest = null;
            float size = ShapeIn.BustMove;
            if (!on)
            {
                rest = "turned off";
            }
            else
            {
                foreach (var smr in rig.Renderers)
                {
                    if (smr.isVisible)
                    {
                        rig.LastSeen = now;
                        break;
                    }
                }
                float distance = Plugin.JiggleDistance.Value;
                if (now - rig.LastSeen > JiggleOffScreenGrace)
                {
                    rest = "off screen";
                }
                else if (camera != null && (camera.transform.position - rig.Chest.position).sqrMagnitude > distance * distance)
                {
                    rest = "far from the camera";
                }
                else
                {
                    // A bigger bust moves more; none at all on a body shown as made. Armor and rigs hold it still.
                    float move = MoveScale(rig, body, now);
                    JiggleIn.BustAmount = Plugin.JiggleAmount.Value * size * r.Jiggle * move;
                    JiggleIn.ButtAmount = Plugin.JiggleAmount.Value * Plugin.ButtJiggle.Value / 100f * Mathf.Min(Factors[Regions.Butt], 1.5f) * move;
                    if (JiggleIn.BustAmount <= 0.001f && JiggleIn.ButtAmount <= 0.001f)
                    {
                        rest = "no bust or butt shape";
                    }
                }
            }

            rig.Fade = Mathf.MoveTowards(rig.Fade, rest == null ? 1f : 0f, Time.unscaledDeltaTime / JiggleFadeTime);
            if (rig.Fade <= 0f)
            {
                if (rig.Moving)
                {
                    rig.Moving = false;
                    rig.StillJiggle();
                    LogJiggle(body, now, "resting (" + rest + ")");
                }
                return;
            }
            if (!rig.Moving)
            {
                rig.Moving = true;
                LogJiggle(body, now, "moving");
            }
            JiggleIn.BustSize = size;
            JiggleIn.Speed = Plugin.JiggleSpeed.Value;
            JiggleIn.Damping = Plugin.JiggleDamping.Value;
            JiggleIn.Max = Plugin.JiggleMax.Value / 100f;
            JiggleIn.Sag = SagReach * Plugin.BustSag.Value / 100f * Mathf.Min(size, 1.5f) * r.Jiggle;
            JiggleIn.ArmPush = Plugin.ArmPush.Value / 100f;
            JiggleIn.Restarted = null;
            rig.Jiggle(JiggleIn, Time.deltaTime);
            if (JiggleIn.Restarted != null)
            {
                LogJiggle(body, now, "spring restarted (" + JiggleIn.Restarted + ")");
            }
        }

        /// <summary>
        /// How much of the jiggle the body gets for what it is doing: in the air or just landed, sprinting, walking, or
        /// standing (all of it). Eased over a quarter second, so a change never jolts the bust.
        /// </summary>
        private static float MoveScale(SoftRig.Rig rig, PlayerBody body, float now)
        {
            var player = Infos.TryGetValue(body, out var info) ? info.Player : null;
            float dt = Time.deltaTime;
            Vector3 pelvis = rig.Pelvis.position;
            float speed = dt > 0f ? new Vector2(pelvis.x - rig.LastPelvis.x, pelvis.z - rig.LastPelvis.z).magnitude / dt : 0f;
            rig.LastPelvis = pelvis;
            string state = "standing";
            float want = 1f;
            if (player != null)
            {
                var movement = player.MovementContext;
                bool grounded = movement == null || movement.IsGrounded;
                if (grounded && !rig.WasGrounded)
                {
                    rig.LandUntil = now + 0.5f;
                }
                rig.WasGrounded = grounded;
                if (!grounded || now < rig.LandUntil)
                {
                    state = grounded ? "landing" : "in the air";
                    want = Plugin.JiggleJump.Value / 100f;
                }
                else if (player.IsSprintEnabled)
                {
                    state = "sprinting";
                    want = Plugin.JiggleSprint.Value / 100f;
                }
                else if (speed > 0.4f && speed < 20f)
                {
                    state = "walking";
                    want = Plugin.JiggleWalk.Value / 100f;
                }
            }
            rig.MoveScale = Mathf.MoveTowards(rig.MoveScale, want, dt * 4f);
            if (state != rig.MoveState)
            {
                rig.MoveState = state;
                LogJiggle(body, now, $"{state} ({want * 100f:0}%)");
            }
            return rig.MoveScale;
        }

        /// <summary>Changes of your own character's jiggle, at most one line a second, for finding out why it stops.</summary>
        private static void LogJiggle(PlayerBody body, float now, string what)
        {
            if (body == null || !Infos.TryGetValue(body, out var info) || info.Group != Group.Me)
            {
                return;
            }
            if (now < _nextJiggleLog)
            {
                _jiggleLogsSkipped++;
                return;
            }
            _nextJiggleLog = now + 1f;
            Plugin.Log.LogInfo($"Jiggle (you): {what}" + (_jiggleLogsSkipped > 0 ? $" ({_jiggleLogsSkipped} more changes in the last second)" : ""));
            _jiggleLogsSkipped = 0;
        }
    }
}
