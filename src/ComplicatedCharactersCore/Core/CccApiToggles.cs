// CccApi for other mods' menus (Fem Reshape's quick toggles, its summary of switches and its "Pause the pose"). Plain types only,
// so a mod can call it by reflection without referencing CCC:
//   string[] ToggleIds()                       every on/off setting of CCC, the main ones (one per system) first
//   string ToggleLabel(id), ToggleHelp(id), TogglePage(id); bool ToggleMain(id)   what to show for it; Main: a system's own switch
//   bool GetToggle(id); void SetToggle(id, on) read and set it (saved in CCC's config as when set on the CCC tab or in F12)
//   event Action TogglesChanged                fires when any of them changes, whoever changed it
//   bool Enabled(system); void SetEnabled(system, on); event Action EnabledChanged
//                                              a whole system: "retarget", "head" (or "tracking"), "faces", "physics", or "all"
//   bool Paused; void SetPaused(on)            while on, head tracking, faces and physics hold characters as they are
//   bool GearReshape; void SetGearReshape(on)  off: the retarget does not shape gear to her
// Fem Reshape's own FemApi is read as well: its PosePaused pauses CCC, and its GearReshape off turns CCC's gear shaping off.
using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Unity.IL2CPP;
using BepInEx.Configuration;
using UnityEngine;

namespace ComplicatedCharactersCore
{
    public static partial class CccApi
    {
        sealed class Toggle
        {
            public string Id, Page, Label;
            public bool Main;
            public ConfigEntry<bool> Entry;
        }

        static List<Toggle> _toggles;
        static readonly Dictionary<string, Toggle> ById = new Dictionary<string, Toggle>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Fires on the main thread when any CCC on/off setting changes.</summary>
        public static event Action TogglesChanged;

        /// <summary>Fires with TogglesChanged: a system's own switch may have changed.</summary>
        public static event Action EnabledChanged;

        static void Fire()
        {
            try { TogglesChanged?.Invoke(); }
            catch (Exception ex) { CccPlugin.Log?.LogWarning("CccApi.TogglesChanged listener: " + ex.Message); }
            try { EnabledChanged?.Invoke(); }
            catch (Exception ex) { CccPlugin.Log?.LogWarning("CccApi.EnabledChanged listener: " + ex.Message); }
        }

        static List<Toggle> Toggles()
        {
            if (_toggles != null) return _toggles;
            var l = new List<Toggle>();
            void Add(string id, string page, string label, ConfigEntry<bool> e, bool main = false)
            {
                if (e == null) return;
                var t = new Toggle { Id = id, Page = page, Label = label, Entry = e, Main = main };
                l.Add(t);
                ById[id] = t;
                e.SettingChanged += (_, __) => Fire();
            }
            const string R = "RETARGET", T = "TRACKING", F = "FACES", P = "PHYSICS", D = "PERFORMANCE";
            Add("retarget", R, "Retarget", RetargetProto.RetargetPlugin.SharedOn, true);
            Add("tracking", T, "Head tracking", HeadTracking.HT.On, true);
            Add("faces", F, "Faces", Faces.FacesPlugin.On, true);
            Add("physics", P, "Physics", Physics.PhysicsPlugin.On, true);
            Add("bots", D, "On bots", Detail.Bots, true);
            Add("fika", D, "On Fika players", Detail.Fika, true);

            Add("retarget.menus", R, "In the menus", RetargetProto.RetargetPlugin.SharedMenus);
            Add("retarget.feet", R, "Feet on the ground", RetargetProto.RetargetPlugin.SharedLegIk);
            Add("retarget.hairtuck", R, "Hair under headwear", RetargetProto.RetargetPlugin.SharedHairTuck);
            Add("retarget.hairpack", R, "Hair under packs", RetargetProto.RetargetPlugin.SharedHairPack);
            Add("retarget.headtuck", R, "Head under headwear", RetargetProto.RetargetPlugin.SharedHeadTuck);
            Add("retarget.conform", R, "Gear takes her shape", RetargetProto.RetargetPlugin.SharedConform);
            Add("retarget.bend", R, "Gear bends to her shape", RetargetProto.RetargetPlugin.SharedConformBend);
            Add("retarget.headfit", R, "Head gear by landmarks", RetargetProto.RetargetPlugin.SharedHeadFit);
            Add("retarget.mirror", R, "Physics and faces from the game", RetargetProto.RetargetPlugin.SharedMirror);
            Add("retarget.look", R, "Materials as the conversion", RetargetProto.RetargetPlugin.SharedLook);
            Add("retarget.spine", R, "Spine leans as the game's", RetargetProto.RetargetPlugin.SpineSide);
            Add("retarget.arms", R, "Own arms in first person", RetargetProto.RetargetPlugin.HandArms);
            Add("retarget.fingers", R, "Fingers along the game's", RetargetProto.RetargetPlugin.HandFingers);
            Add("retarget.gizmo", R, "Gear gizmo on previews", RetargetProto.RetargetPlugin.GearGizmoOn);

            Add("tracking.eyes", T, "Eyes lead the head", HeadTracking.HT.Eyes);
            Add("tracking.own", T, "Your character", HeadTracking.HT.Own);
            Add("tracking.menu", T, "Menu characters", HeadTracking.HT.Menu);
            Add("tracking.others", T, "Other players", HeadTracking.HT.Others);
            Add("tracking.bots", T, "Bots", HeadTracking.HT.Bots);
            Add("tracking.drift", T, "Look around when idle", HeadTracking.HT.Drift);
            Add("tracking.people", T, "People nearby", HeadTracking.HT.People);
            Add("tracking.loot", T, "Loot nearby", HeadTracking.HT.Loot);
            Add("tracking.sounds", T, "Sounds", HeadTracking.HT.Sounds);
            Add("tracking.mouse", T, "Mouse in menus", HeadTracking.HT.Mouse);

            Add("faces.fx", F, "Effects follow the bones", Faces.FacesPlugin.FxOn);
            Add("faces.eyewear", F, "Calm cheeks under eyewear", Faces.FacesPlugin.CalmUnderEyewear);

            Add("physics.colliders", P, "Body colliders", Physics.PhysicsPlugin.Colliders);
            Add("physics.hairhead", P, "Keep hair out of the head", Physics.PhysicsPlugin.HairOutOfHead);
            Add("physics.covers", P, "Face covers count as head gear", Physics.PhysicsPlugin.HairFaceCovers);

            Add("performance.offscreen", D, "Skip characters off screen", Detail.OffScreen);
            _toggles = l;
            return l;
        }

        public static string[] ToggleIds()
        {
            try { return Toggles().ConvertAll(t => t.Id).ToArray(); }
            catch (Exception e) { CccPlugin.Log?.LogWarning("CccApi.ToggleIds: " + e.Message); return Array.Empty<string>(); }
        }

        internal static ConfigEntryBase[] MainEntries() => Toggles().FindAll(t => t.Main).ConvertAll(t => (ConfigEntryBase)t.Entry).ToArray();

        static Toggle Find(string id) { Toggles(); return id != null && ById.TryGetValue(id, out var t) ? t : null; }

        public static string ToggleLabel(string id) => Find(id)?.Label ?? "";
        public static string TogglePage(string id) => Find(id)?.Page ?? "";
        public static string ToggleHelp(string id) => (Find(id)?.Entry.Description?.Description ?? "");
        public static bool ToggleMain(string id) => Find(id)?.Main ?? false;
        public static bool GetToggle(string id) => Find(id)?.Entry.Value ?? false;
        internal static ConfigEntryBase ToggleEntry(string id) => Find(id)?.Entry;

        public static void SetToggle(string id, bool on)
        {
            var t = Find(id);
            if (t == null) { CccPlugin.Log?.LogWarning($"CccApi.SetToggle: no setting '{id}'"); return; }
            if (t.Entry.Value != on) t.Entry.Value = on;
        }

        // ------------------------------------------------------------------------------------------ whole systems

        static readonly string[] Systems = { "retarget", "tracking", "faces", "physics" };

        static string SystemId(string system)
        {
            string s = (system ?? "").Trim().ToLowerInvariant();
            return s == "head" || s == "headtracking" || s == "head tracking" ? "tracking" : s;
        }

        /// <summary>A system's own switch: "retarget", "head" (or "tracking"), "faces", "physics"; "all": every one of them on.</summary>
        public static bool Enabled(string system)
        {
            if (_masterOff) return false;   // CCC 1.0.9: standing aside, no system is on
            string s = SystemId(system);
            if (s != "all") return GetToggle(s);
            foreach (var id in Systems) if (!GetToggle(id)) return false;
            return true;
        }

        public static void SetEnabled(string system, bool on)
        {
            string s = SystemId(system);
            if (s != "all") { SetToggle(s, on); return; }
            foreach (var id in Systems) SetToggle(id, on);
        }

        // ------------------------------------------------------------------------------------------ pause, gear reshape

        static bool _paused, _femPaused, _gear = true, _femGear = true;

        /// <summary>While on, head tracking, faces and physics hold each character as it is (SetPaused, or Fem Reshape's
        /// "Pause the pose").</summary>
        public static bool Paused => _paused || _femPaused;

        public static void SetPaused(bool on)
        {
            if (_paused == on) return;
            bool was = Paused;
            _paused = on;
            PauseNote(was);
        }

        static void PauseNote(bool was)
        {
            if (Paused != was) CccPlugin.Log?.LogInfo("CCC " + (Paused ? "paused: characters are held as they are" : "goes on again"));
        }

        /// <summary>Off: the retarget does not shape gear to her body or head (SetGearReshape, or Fem Reshape's gear reshape
        /// off: one shared setting). Not saved here.</summary>
        public static bool GearReshape => _gear && _femGear;

        public static void SetGearReshape(bool on)
        {
            if (_gear == on) return;
            bool was = GearReshape;
            _gear = on;
            GearNote(was);
        }

        static void GearNote(bool was)
        {
            if (GearReshape == was) return;
            CccPlugin.Log?.LogInfo("CCC: the retarget's gear shaping " + (GearReshape ? "follows its own settings again" : "is off, as gear reshape is off"));
            Fire();
        }

        // ------------------------------------------------------------------------------------------ Fem Reshape's FemApi

        static bool _femLooked;
        static PropertyInfo _femGearProp, _femPausedProp;
        static float _femNext;

        /// <summary>Each frame from CccApi.Tick: Fem Reshape's pause and gear reshape, read four times a second.</summary>
        static void FemLink()
        {
            if (_masterOff || Time.unscaledTime < _femNext) return;   // CCC 1.0.9: standing aside, CCC asks Fem Reshape nothing
            _femNext = Time.unscaledTime + 0.25f;
            if (!_femLooked)
            {
                _femLooked = true;
                try
                {
                    if (IL2CPPChainloader.Instance.Plugins.TryGetValue("com.trappuss.femreshapeeverything", out var info) && info.Instance != null)
                    {
                        var t = info.Instance.GetType().Assembly.GetType("FemReshapeEverything.FemApi", false);
                        const BindingFlags f = BindingFlags.Public | BindingFlags.Static;
                        _femGearProp = t?.GetProperty("GearReshape", f);
                        _femPausedProp = t?.GetProperty("PosePaused", f);
                        CccPlugin.Log?.LogInfo(t != null ? "CCC follows Fem Reshape's FemApi: its pause and its gear reshape" : "Fem Reshape has no FemApi: CCC's pause and gear shaping are its own");
                    }
                }
                catch (Exception e) { CccPlugin.Log?.LogWarning("CCC: reading Fem Reshape's FemApi: " + e.Message); }
            }
            try
            {
                if (_femPausedProp != null && _femPausedProp.GetValue(null) is bool p && p != _femPaused) { bool was = Paused; _femPaused = p; PauseNote(was); }
                if (_femGearProp != null && _femGearProp.GetValue(null) is bool g && g != _femGear) { bool was = GearReshape; _femGear = g; GearNote(was); }
            }
            catch (Exception e)
            {
                _femGearProp = _femPausedProp = null;
                CccPlugin.Log?.LogWarning("CCC: Fem Reshape's FemApi stopped answering: " + e.Message);
                // CCC 1.0.8: its last answer let go too: a pause Fem held when it stopped answering held every character for good
                bool wasPaused = Paused, wasGear = GearReshape;
                _femPaused = false; _femGear = true;
                if (wasPaused != Paused) PauseNote(wasPaused);
                if (wasGear != GearReshape) GearNote(wasGear);
            }
        }

        /// <summary>The shared gear setting as Fem Reshape holds it, or null without FemApi.</summary>
        internal static bool? FemGear() => _femGearProp != null ? _femGear : (bool?)null;

        internal static void SetFemGear(bool on)
        {
            try { _femGearProp?.SetValue(null, on); } catch (Exception e) { CccPlugin.Log?.LogWarning("CCC: setting Fem Reshape's gear reshape: " + e.Message); }
            _femNext = 0f;
            FemLink();
        }
    }
}
