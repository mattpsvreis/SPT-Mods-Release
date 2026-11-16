// Faces: plays a head's own facial clips in the game, by what its wearer does (idle, aim, fire, reload, sprint, hit, death,
// talk). Only heads whose prefab carries Face_Bones data (EFT Tools 1.64.0, COD2EFT 2.50.0 "Face bones") are touched; every
// other head, bot and FIKA player is left alone. Off, or without the module, a face rests exactly as exported.
// A Harmony postfix on Diz.Skinning.Skin.ApplySkin (the game fills the renderer's bones there) builds the face bones under
// the head bone and points the face slots at them; Skin.Unskin and a destroyed skin give the slots back.
// FxAttach.cs: a part's fx_ effects (EFT Tools 1.78.0 prefab lights / heat haze) follow the wearer's bones.
// FaceMenu.cs / FaceChoices.cs: per face, the clip each state plays, strengths and blinking, with a live preview on the body;
// the CCC tab's FACES page, or its own window on the "Faces menu" key without Fem Reshape.
// Blinking (FaceData.FindBlinks, FaceRig.Blink): the clips' own blinks found once per face; Natural plays the eyelids and
// upper lashes past them and blinks at a chosen rate to the face's own closed pose.
//
// Moved from the COD Faces plugin (com.sptcharacter.codfaces) 0.4.1 in CCC 0.4.0:
// - while that plugin is installed this module stays off, so a game never plays the faces twice;
// - on its first start it copies the old plugin's settings once (Migrate), all but the blink gap; the old cfg is left alone;
// - the clip choices stay in com.sptcharacter.codfaces.clips.json in the config folder, read and written as before;
// - FaceRig still runs at late-update order 31000, after Head Tracking's head (30800), before its eyes (31100).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using UnityEngine;

namespace ComplicatedCharactersCore.Faces
{
    /// <summary>The module's settings and the game hooks, under the old plugin's name so the moved files read as before.</summary>
    internal static class FacesPlugin
    {
        public const string OldGuid = "com.sptcharacter.codfaces";
        public const string Guid = OldGuid;   // the clip choices file keeps its name
        public const string HarmonyId = "com.trappuss.complicatedcharacterscore.faces";
        public const string PluginName = "CCC Faces";
        public const string Version = CccPlugin.Version;

        internal static readonly FacesLog Log = new FacesLog();
        internal static ConfigEntry<bool> On, LogBuild, LogTiming, Pictures, PictureAll, LogStates, FxOn, Migrated, StrengthMoved, CalmUnderEyewear, RestBlend;
        internal static ConfigEntry<float> Fade, Strength, MaxDistance, RunIn, RunOut;
        internal static ConfigEntry<KeyboardShortcut> MenuKey;
        internal const string BlinkNatural = "Natural", BlinkClips = "As in the clips", BlinkOff = "Off";
        internal static readonly string[] BlinkModes = { BlinkNatural, BlinkClips, BlinkOff };
        internal static ConfigEntry<string> Blinking;
        internal static ConfigEntry<float> BlinkEvery;
        static readonly string[] States = { "idle", "aim", "fire", "reload", "run", "pain", "death", "talk" };
        static readonly Dictionary<string, ConfigEntry<float>> PerState = new Dictionary<string, ConfigEntry<float>>();

        internal const string SFaces = "Faces - Playing", SState = "Faces - Strength per state", SFx = "Faces - Effects", SMenu = "Faces - Menu", SDebug = "Faces - Debug";

        internal static float StateStrength(string state) =>
            state != null && PerState.TryGetValue(state, out var e) ? Mathf.Clamp01(e.Value) : 1f;

        internal static void SetStateStrength(string state, float v)
        {
            if (state != null && PerState.TryGetValue(state, out var e)) e.Value = Mathf.Clamp01(v);
        }

        internal static void ResetStateStrengths()
        {
            foreach (var e in PerState.Values) e.BoxedValue = e.DefaultValue;
        }

        static FieldInfo _smr;

        internal static void Bind(ConfigFile c)
        {
            string s = SFaces;
            On = c.Bind(s, "Enabled", true, "Faces play their animation: an expression for each moment, and blinks. Off: every face keeps still.");
            Fade = c.Bind(s, "Cross-fade", 0.2f, new ConfigDescription("Seconds from one face clip to the next.", new AcceptableValueRange<float>(0f, 1f)));
            Strength = c.Bind(s, "Strength", 1f, new ConfigDescription("How strongly every face moves, in every moment, on top of each moment's own strength. 1: as animated. Below 1 the blinks get smaller too: at 0.5 the eyelids close only halfway.", new AcceptableValueRange<float>(0f, 1f)));
            RunIn = c.Bind(s, "Sprint start hold", 0.15f, new ConfigDescription("Seconds a sprint must last before the face shows the run clip (EFT's sprint flag drops for a few frames on jumps, slopes and for bots).", new AcceptableValueRange<float>(0f, 1f)));
            RunOut = c.Bind(s, "Sprint end hold", 0.3f, new ConfigDescription("Seconds without sprint before the face leaves the run clip.", new AcceptableValueRange<float>(0f, 1f)));
            Blinking = c.Bind(s, "Blinking", BlinkNatural, new ConfigDescription(
                "Natural: faces blink on their own, about every Average blink gap seconds, and the animation's own blinks are left out. " +
                "As in the clips: only the blinks the animation has. Off: no blinks.",
                new AcceptableValueList<string>(BlinkModes)));
            BlinkEvery = c.Bind(s, "Average blink gap", 3.5f, new ConfigDescription("For Natural blinking: the average number of seconds between blinks. Each gap varies, and now and then a blink comes twice.", new AcceptableValueRange<float>(1.5f, 12f)));
            CalmUnderEyewear = c.Bind(s, "Calm cheeks under eyewear", true, "Under glasses and goggles the cheeks and lower eyelids move only 15 % as far. Under a mask or gaiter, what it covers is held still. This keeps a grimace from pushing the skin through the gear.");
            MaxDistance = c.Bind(s, "Distance", 30f, new ConfigDescription("Metres from the camera beyond which faces stop moving.", new AcceptableValueRange<float>(2f, 200f)));
            foreach (var st in States)
                PerState[st] = c.Bind(SState, st, st == "run" ? 0.6f : 1f, new ConfigDescription(
                    "How much of this state's clip the face shows, from rest (1 = as the source holds it). " +
                    (st == "run" ? "Run defaults to 0.6: at 1 the 4-weight export folds the skin beside the nose; the clip itself is right." : "A knob, not a value from the source."),
                    new AcceptableValueRange<float>(0f, 1f)));
            FxOn = c.Bind(SFx, "Attach effects to bones", true, "Lights, heat haze and other effects on a worn part follow the wearer's bones. Off: they stay where the part first placed them. Takes effect when a part is next put on.");
            MenuKey = c.Bind(SMenu, "Faces menu", new KeyboardShortcut(KeyCode.Keypad5, KeyCode.LeftControl), "Opens and closes the Faces menu's own window (each face's clip per state, strength, a live preview). With Fem Reshape the same menu is the FACES page of the CCC tab on its Reshape page.");
            LogBuild = c.Bind(SDebug, "Log each head", true, "Write a line to the log whenever a head's face is set up.");
            LogTiming = c.Bind(SDebug, "Log timing", false, "Every 30 s, write the mean time the faces took per frame.");
            RestBlend = c.Bind(SDebug, "Blend about bone rest points", true, "Blends between face poses (blink, expression changes, strength, calm) move each face bone about the point it moves, taken from the head's mesh. Off: the blend before 1.0.7 (turn and position apart, which lifts the eyelids off the eye mid-blink), for comparison. Takes effect when a head is next set up.");
            LogStates = c.Bind(SDebug, "Log state changes", false, "Write a line to the log at each face state change (to see a sprint or aim flag switching on and off).");
            Pictures = c.Bind(SDebug, "Picture each state", false, "Test aid: the first time the player's own face shows each state, a picture of it from the front goes to BepInEx/CODFaces_pictures (once per state and game start).");
            PictureAll = c.Bind(SDebug, "Picture every clip", false, "Test aid: once per head and game start, the player's own face holds each of its clips, then the blink half and fully closed, for a picture of each from the front (BepInEx/CODFaces_pictures).");
            Migrated = c.Bind(SDebug, "Migrated from " + OldGuid, false, "Set once the COD Faces plugin's settings have been copied here. Set it to false to copy them again at the next start.");
            StrengthMoved = c.Bind(SDebug, "Strength default 1", false, "Set once a Strength still at the old default of 0.5 has been moved to the new default of 1. Any other value is left as it is.");
        }

        /// <summary>
        /// Copies the old plugin's settings once: its cfg file read as text ([Section] / key = value), each key to the entry of the
        /// same name in the matching section here. The blink gap is not copied: it starts at its default. The old file is left as it is.
        /// </summary>
        internal static void Migrate(ConfigFile c)
        {
            if (Migrated.Value) return;
            string path = Path.Combine(BepInEx.Paths.ConfigPath, OldGuid + ".cfg");
            int n = 0;
            if (File.Exists(path))
            {
                var map = new Dictionary<string, string> { { "Faces", SFaces }, { "Strength per state", SState }, { "Effects", SFx }, { "Menu", SMenu }, { "Debug", SDebug } };
                string section = null;
                foreach (var raw in File.ReadAllLines(path))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    if (line.StartsWith("[") && line.EndsWith("]")) { section = line.Substring(1, line.Length - 2).Trim(); continue; }
                    int eq = line.IndexOf('=');
                    if (eq <= 0 || section == null || !map.TryGetValue(section, out var to)) continue;
                    string key = line.Substring(0, eq).Trim(), value = line.Substring(eq + 1).Trim();
                    if (key == BlinkEvery.Definition.Key || key == "Blink every") continue;
                    // CCC 1.0.8: the definition is made inside the try: an old key with a character BepInEx refuses skips that key
                    // instead of stopping the whole module's start
                    try
                    {
                        var def = new ConfigDefinition(to, key);
                        if (!c.ContainsKey(def) || def.Key == Migrated.Definition.Key) continue;
                        c[def].SetSerializedValue(value); n++;
                    }
                    catch (Exception e) { Log.LogWarning($"setting {section} / {key} = {value} not copied: {e.Message}"); }
                }
                Log.LogInfo($"{n} setting(s) copied from {OldGuid}.cfg (that file is left as it is; the blink gap starts at its default)");
            }
            else Log.LogInfo($"no {OldGuid}.cfg to copy settings from: defaults");
            Migrated.Value = true;
        }

        /// <summary>CCC 1.0.4: Strength's default went from 0.5 to 1 (at 0.5 a blink closed the lids only halfway). Once, a Strength
        /// still at 0.5 moves to 1. The cfg file can't tell a 0.5 left at the old default from one set by hand, so both move.</summary>
        internal static void MoveStrengthDefault()
        {
            if (StrengthMoved.Value) return;
            if (Mathf.Abs(Strength.Value - 0.5f) < 0.001f)
            {
                Strength.Value = 1f;
                Log.LogInfo("Strength was at the old default of 0.5: now 1, the new default");
            }
            StrengthMoved.Value = true;
        }

        internal static void Patch()
        {
            var skin = AccessType("Diz.Skinning.Skin") ?? throw new Exception("Diz.Skinning.Skin not found");
            const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            _smr = skin.GetField("_skinnedMeshRenderer", F) ?? throw new Exception("Skin._skinnedMeshRenderer not found");
            var apply = skin.GetMethod("ApplySkin", F, null, Type.EmptyTypes, null) ?? throw new Exception("Skin.ApplySkin() not found");
            var unskin = skin.GetMethod("Unskin", F, null, Type.EmptyTypes, null);
            var h = new HarmonyLib.Harmony(HarmonyId);
            h.Patch(apply, postfix: new HarmonyLib.HarmonyMethod(typeof(FacesPlugin).GetMethod(nameof(ApplyPostfix), BindingFlags.Static | BindingFlags.NonPublic)));
            if (unskin != null)
                h.Patch(unskin, prefix: new HarmonyLib.HarmonyMethod(typeof(FacesPlugin).GetMethod(nameof(UnskinPrefix), BindingFlags.Static | BindingFlags.NonPublic)));
        }

        internal static Type AccessType(string name)
        {
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                var t = a.GetType(name, false);
                if (t != null) return t;
            }
            return null;
        }

        static readonly CccApi.Missed _missed = new CccApi.Missed();

        /// <summary>CCC 1.0.9: the master switch. Off: effects go back on their parts, the menu closes (faces rest by their own
        /// off path); on again: skins put on meanwhile get their faces, and the effects go on their bones again.</summary>
        internal static void MasterSwitch(bool off)
        {
            if (off)
            {
                foreach (var fa in UnityEngine.Object.FindObjectsOfType<FxAttach>()) fa.Release();
                if (FaceMenu.IsOpen) FaceMenu.Toggle();
                FaceMenu.Closed();
                return;
            }
            if (FxOn.Value) foreach (var fa in UnityEngine.Object.FindObjectsOfType<FxAttach>()) fa.Reattach();
            _missed.Replay(ApplyPostfix, "face skin(s)");
        }

        static void ApplyPostfix(object __instance)
        {
            try
            {
                var skin = __instance as Component;
                if (skin == null) return;
                if (CccApi.MasterOff) { _missed.Add(skin); return; }   // CCC 1.0.9: standing aside, taken on when on again
                var smr = _smr.GetValue(__instance) as SkinnedMeshRenderer;
                if (smr == null) return;
                if (FxOn.Value) FxAttach.OnApplySkin(skin, smr);
                var tree = FaceData.FindTree(skin.transform);
                if (tree == null) return;
                // CCC 1.0.8: an unreadable head is reported once per header, with its own reason (not the last decoded head's)
                var data = FaceData.Get(tree, out string why, out bool fresh);
                if (data == null) { if (fresh && LogBuild.Value) Log.LogWarning($"{skin.name}: face data not readable - left at rest (heads with the same data are not reported again): " + why); return; }
                var rig = skin.GetComponent<FaceRig>() ?? skin.gameObject.AddComponent<FaceRig>();
                rig.Attach(smr, data);
                CccApi.Learn(skin.transform, 'F');
            }
            catch (Exception e) { Log.LogError("ApplySkin: " + e); }
        }

        static void UnskinPrefix(object __instance)
        {
            try
            {
                var skin = __instance as Component;
                _missed.Remove(skin);
                FxAttach.OnUnskin(skin);
                var rig = skin != null ? skin.GetComponent<FaceRig>() : null;
                if (rig != null) rig.Release();
            }
            catch (Exception e) { Log.LogError("Unskin: " + e); }
        }
    }

    /// <summary>CCC's log, each line starting "Faces: ".</summary>
    internal sealed class FacesLog
    {
        public void LogInfo(object m) => CccPlugin.Log?.LogInfo("Faces: " + m);
        public void LogWarning(object m) => CccPlugin.Log?.LogWarning("Faces: " + m);
        public void LogError(object m) => CccPlugin.Log?.LogError("Faces: " + m);
    }

    public sealed class FacesModule : CccModule
    {
        public override string Id => "faces";
        public override string Title => "Faces";

        /// <summary>True until the CCC tab builds the FACES page itself (FaceMenu.BuildSection); then set false before Start.</summary>
        internal static bool OwnTab = true;

        /// <summary>False while the old COD Faces plugin is installed: then that plugin plays the faces, not this module.</summary>
        internal static bool Active { get; private set; }

        ConfigFile _cfg;
        float _nextReport;
        int _lastFrame;

        public override void Bind(ConfigFile cfg)
        {
            _cfg = cfg;
            FacesPlugin.Bind(cfg);
        }

        public override void Start(MonoBehaviour host)
        {
            if (Chainloader.PluginInfos.ContainsKey(FacesPlugin.OldGuid))
            {
                if (HarmonyLib.Harmony.HasAnyPatches(FacesPlugin.OldGuid))
                {
                    FacesPlugin.Log.LogInfo("the COD Faces plugin is installed, CCC's Faces module is off");
                    return;
                }
                FacesPlugin.Log.LogWarning("the COD Faces plugin is installed but did not start (no patches of its own): CCC's Faces module runs instead");
            }
            // CCC 1.0.8: settings that cannot be copied from the old plugin never stop the module from starting
            try { FacesPlugin.Migrate(_cfg); }
            catch (Exception e) { FacesPlugin.Log.LogWarning("old settings not copied: " + e.Message); }
            FacesPlugin.MoveStrengthDefault();
            FacesPlugin.Patch();
            Active = true;
            if (OwnTab) FaceMenu.HookFem();
            FacesPlugin.Log.LogInfo("on");
        }

        public override void OnGUI()
        {
            if (Active && !CccApi.MasterOff) FaceMenu.OnGUI();
        }

        public override void Update()
        {
            if (!Active || CccApi.MasterOff) return;
            try { if (FacesPlugin.MenuKey.Value.IsDown()) FaceMenu.Toggle(); } catch (Exception e) { FacesPlugin.Log.LogWarning("Faces menu: " + e.Message); }
            if (!FacesPlugin.LogTiming.Value || Time.unscaledTime < _nextReport) return;
            _nextReport = Time.unscaledTime + 30f;
            int frames = Time.frameCount - _lastFrame;
            _lastFrame = Time.frameCount;
            if (frames <= 0) return;
            double ms = FaceRig.Ticks * 1000.0 / Stopwatch.Frequency;
            FacesPlugin.Log.LogInfo($"timing: {FaceRig.All.Count} face(s), {FaceRig.Samples} face update(s) in {frames} frame(s), " +
                        $"{ms / frames * 1000.0:0.0} us per frame, {(FaceRig.Samples > 0 ? ms / FaceRig.Samples * 1000.0 : 0):0.0} us per face update");
            foreach (var r in FaceRig.All) FacesPlugin.Log.LogInfo("  " + r.Describe());
            FaceRig.Ticks = 0;
            FaceRig.Samples = 0;
        }
    }
}
