using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using EFT.Communications;
using HarmonyLib;
using UnityEngine;

// The Fika add-on reads and fills the shared shapes.
[assembly: InternalsVisibleTo("FemReshapeEverything.Fika")]

namespace FemReshapeEverything
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    [BepInDependency("com.sptushonka.core", ">=5.0.0")]
    // Soft, so that Fika (when present) is loaded first and the Fika add-on can be loaded from Load.
    [BepInDependency(FikaAddon.FikaGuid, BepInDependency.DependencyFlags.SoftDependency)]
    public class Plugin : BasePlugin
    {
        internal static Plugin Instance => _instance;
        internal static FemHost Host;
        internal GameObject HostObject => Host != null ? Host.gameObject : null;

        public const string PluginGuid = "com.trappuss.femreshapeeverything";
        public const string PluginName = "TRAPPUSS-FemReshapeEverything"; // Forge rule: "Username-ModName"
        public const string PluginVersion = "3.0.0";

        // The intensity slider's top end.
        internal const float MaxIntensity = 1.5f;

        // Region sliders stay in this range unless unlocked.
        internal const int LockedMin = 30;
        internal const int LockedMax = 70;

        internal enum Preset
        {
            Custom,
            AsMade,
            Subtle,
            Stronger,
            Curvy,
            Slim
        }

        // Slider values per preset, in Regions order: bust, back, waist, hips, thighs, calves, upper arms, forearms,
        // wrists, neck, shoulders, butt, belly. All inside the locked range. The bust and butt shape sliders are not in presets.
        private static readonly Dictionary<Preset, int[]> PresetValues = new Dictionary<Preset, int[]>
        {
            [Preset.AsMade] = new[] { 50, 50, 50, 50, 50, 50, 50, 50, 50, 50, 50, 50, 50 },
            [Preset.Subtle] = new[] { 35, 35, 35, 35, 35, 35, 35, 35, 35, 35, 35, 35, 35 },
            [Preset.Stronger] = new[] { 70, 70, 70, 70, 70, 70, 70, 70, 70, 70, 70, 70, 70 },
            [Preset.Curvy] = new[] { 65, 50, 60, 70, 65, 55, 50, 50, 50, 50, 50, 70, 60 },
            [Preset.Slim] = new[] { 45, 60, 65, 45, 45, 45, 65, 60, 55, 50, 60, 45, 65 }
        };

        // What each region slider covers, where its name alone does not say.
        private static readonly Dictionary<int, string> RegionHints = new Dictionary<int, string>
        {
            [Regions.Back] = "The upper back; the shoulders have their own slider.",
            [Regions.Waist] = "The waist's width; the belly has its own slider.",
            [Regions.Hips] = "The hips' width; the butt has its own slider.",
            [Regions.Shoulders] = "The tops of the shoulders.",
            [Regions.Butt] = "The butt: its size and shape.",
            [Regions.Belly] = "The front of the waist and the lower belly."
        };

        internal const string NoMix = "None";

        private static readonly string[] GroupNames =
        {
            "Me", "Other players (Fika)", "PMC bots", "Scavs", "Bosses and followers", "Raiders and rogues", "Other NPCs"
        };

        private static readonly string[] GroupDescriptions =
        {
            "Your own character, in raid (PMC or scav), in first person, in menus and in the clothing preview.",
            "Other people's characters in a Fika raid. With Fem Reshape Everything on their PC too, each is shown with the shape they chose.",
            "USEC and BEAR bots.",
            "Scav bots, including cursed and event scavs.",
            "Bosses and their followers (Killa, Tagilla, Reshala and the rest).",
            "Raiders, rogues and arena fighters.",
            "Every other bot: cultists, infected, event and seasonal bots."
        };

        // A new install starts here; the sliders' defaults are its values.
        private const Preset DefaultPreset = Preset.AsMade;

        private static bool _applyingPreset;

        internal new static FemLog Log;
        internal static Dictionary<string, FemTemplate> Templates = new Dictionary<string, FemTemplate>();

        internal static ConfigEntry<bool> Reshape;
        internal static ConfigEntry<KeyboardShortcut> ToggleHotkey;
        internal static ConfigEntry<KeyboardShortcut> OpenPageHotkey;
        internal static ConfigEntry<float> Intensity;
        internal static ConfigEntry<bool> ReshapeBody;
        internal static ConfigEntry<bool> ReshapeHeads;
        internal static ConfigEntry<bool>[] ReshapeGroups;
        internal static ConfigEntry<bool> UseSharedShapes;
        internal static ConfigEntry<bool> ShareMyShape;
        internal static ConfigEntry<string> ExcludedOutfits;
        internal static ConfigEntry<bool> Unlocked;
        internal static ConfigEntry<string> BodyModel;
        internal static ConfigEntry<Preset> BodyPreset;
        internal static ConfigEntry<float> ShapeVariation;
        internal static ConfigEntry<int> BotIntensity, BotBustMin, BotBustMax;
        internal static ConfigEntry<int>[] RegionSliders;
        internal static ConfigEntry<int>[] LookSliders;
        internal static ConfigEntry<string> BodyMix;
        internal static ConfigEntry<int> BodyMixAmount;
        internal static ConfigEntry<bool> ReshapeGear;
        internal static ConfigEntry<bool> FitGear;
        internal static ConfigEntry<bool> ReshapeModdedGear;
        internal static ConfigEntry<float> GearFitStrength;
        internal static ConfigEntry<int> BustUnderArmor;
        internal static ConfigEntry<int> BustUnderRig;
        internal static ConfigEntry<int> GearBustRoom;
        internal static ConfigEntry<int> BustPressArmor;
        internal static ConfigEntry<int> BustPressRig;
        internal static ConfigEntry<int> BustContain;
        internal static ConfigEntry<int> ClothLooseness;
        internal static ConfigEntry<int> CleavageBridge;
        internal static ConfigEntry<int> BustHang;
        internal static ConfigEntry<string> BareSkinOutfits;
        internal static ConfigEntry<int> HipsUnderRig;
        internal static ConfigEntry<bool> FitHeadToHeadgear;
        internal static ConfigEntry<bool> FitHeadToFaceGear;
        internal static ConfigEntry<bool> FitBodyToGear;
        internal static ConfigEntry<bool> FitHeadgearToHead;
        internal static ConfigEntry<bool> FitFaceGearToHead;
        internal static ConfigEntry<float> FitGearMost, FitHeadFirst;
        // Which slots the RANDOM GEAR button changes.
        internal static readonly Dictionary<EFT.InventoryLogic.EquipmentSlot, ConfigEntry<bool>> RandomSlots = new Dictionary<EFT.InventoryLogic.EquipmentSlot, ConfigEntry<bool>>();
        internal static ConfigEntry<float> FitGap;
        internal static ConfigEntry<float> FitGive;
        internal static ConfigEntry<float> FitMost;
        internal static ConfigEntry<float> FitHeadGap, FitHeadGive, FitHeadMost;
        internal static ConfigEntry<bool> FitGearToGear;
        internal static ConfigEntry<float> FitLayerGap, FitLayerGive, FitLayerMost;
        internal static ConfigEntry<bool> Jiggle;
        internal static ConfigEntry<bool> JiggleDefaultMoved;
        internal static ConfigEntry<float> JiggleAmount;
        internal static ConfigEntry<float> JiggleSpeed;
        internal static ConfigEntry<float> JiggleDamping;
        internal static ConfigEntry<float> JiggleMax;
        internal static ConfigEntry<int> JiggleWalk, JiggleSprint, JiggleJump;
        internal static ConfigEntry<int> JiggleUnderArmor;
        internal static ConfigEntry<int> JiggleUnderRig;
        internal static ConfigEntry<float> JiggleDistance;
        internal static ConfigEntry<int> ButtJiggle;
        internal static ConfigEntry<int> BustSag;
        internal static ConfigEntry<int> ArmPush;
        internal static ConfigEntry<bool> UseProfiles;
        internal static ConfigEntry<bool> ProfileEditor;
        internal static ConfigEntry<bool> PageLocked;
        internal static ConfigEntry<string> PreviewLighting;
        internal static ConfigEntry<bool> LoadingCoverOn;
        internal static ConfigEntry<bool> ResetEverything;
        private static ConfigFile _config;
        private static float _resetAskedAt = -100f;
        internal static ConfigEntry<bool> OutfitBrowserTab;
        internal static ConfigEntry<bool> SummaryTab;
        internal static ConfigEntry<bool> DisableCcc;
        internal static ConfigEntry<int> RandomRange;
        internal static ConfigEntry<int> CacheDays;
        internal static ConfigEntry<int> CacheMaxMb;
        internal static ConfigEntry<bool> ClearCacheButton;
        internal static string CacheStatus;
        internal static ConfigEntry<float> FalloffStart;
        internal static ConfigEntry<float> FalloffEnd;
        internal static ConfigEntry<float> RigidPartSize;
        internal static ConfigEntry<bool> BustDetail;
        internal static ConfigEntry<float> BuildBudgetMs;
        internal static ConfigEntry<bool> Prewarm;
        internal static ConfigEntry<int> BackgroundThreads;

        private static string[] _excluded = new string[0];
        private static string[] _bareSkin = new string[0];
        // Goes up each time the bare-skin names change, so meshes check their names again.
        internal static int BareSkinVersion;
        private static string _appliedModelKey;
        private static float _applyModelAt = -1f;

        // After every plugin's Awake, so CCC is loaded: it gets Fem's gear switch (it does not keep its own).
        private void StartModules()
        {
            CccSupport.SendGearReshape();
            if (CccSupport.Hidden)
            {
                CccSupport.SendMasterOff();
            }
            // CCC's retarget and its gear fit happen behind the loading cover too.
            LoadingCover.RegisterBusy("Complicated Characters Core", body => CccSupport.Busy(body.gameObject));
        }

        private static Plugin _instance;
        private bool _started;

        public override void Load()
        {
            _instance = this;
            Log = new FemLog(base.Log);
            _config = Config;
            BindConfig();
            GearProfiles.Load(Path.GetDirectoryName(Config.ConfigFilePath));

            string pluginDir = Path.GetDirectoryName(typeof(Plugin).Assembly.Location);
            string fieldPath = Path.Combine(pluginDir, "assets", "fem_field.bin");
            try
            {
                Templates = FemField.Load(fieldPath);
                foreach (var t in Templates.Values)
                {
                    Log.LogInfo($"Template '{t.Name}': {t.Pos.Length} verts, {t.Tris.Length / 3} tris, {t.RefBindposes.Count} bones"
                                + (t.Helper != null ? ", hand-made helper weights" : ""));
                }
                if (Templates.TryGetValue("body", out var body))
                {
                    BodyModels.AddFrom(Path.Combine(pluginDir, BodyModels.FolderName), body, FirstModel);
                }
                BindBodyModel();
            }
            catch (Exception ex)
            {
                Log.LogError($"Could not load {fieldPath}: {ex.Message}");
            }

            // Reshape results are kept next to the plugin, so removing the plugin folder removes them too.
            try
            {
                FemCache.Directory = Path.Combine(pluginDir, "cache");
                Directory.CreateDirectory(FemCache.Directory);
                int stale = FemCache.DeleteStale();
                if (stale > 0)
                {
                    Log.LogInfo($"Deleted {stale} cached results made with other settings");
                }
                int unused = FemCache.DeleteUnused(CacheDays.Value, CacheMaxMb.Value, out long freed, out long kept);
                Log.LogInfo($"Disk cache: {kept / (1024f * 1024f):0.0} MB" +
                            (unused > 0 ? $", deleted {unused} results not used lately ({freed / (1024f * 1024f):0.0} MB)" : ""));
            }
            catch (Exception ex)
            {
                FemCache.Directory = null;
                Log.LogWarning($"No disk cache: {ex.Message}");
            }

            try { Il2CppInjection.RegisterAll(typeof(Plugin).Assembly, base.Log); }
            catch (Exception ex) { Log.LogError($"IL2CPP types not registered: {ex}"); }
            Host = AddComponent<FemHost>();
            EnablePatches();
            Log.LogInfo($"{PluginName} {PluginVersion} loaded");
            FikaAddon.TryLoad(Host.gameObject);
        }

        private static void EnablePatches()
        {
            void Try(string name, Action enable)
            {
                try { enable(); }
                catch (Exception ex) { Log.LogError($"Patch {name} left out: {ex.InnerException?.Message ?? ex.Message}"); }
            }
            Try("PlayerBody", Patches.PlayerBodyPatch.Enable);
            Try("BundleLoad", Patches.BundleLoadPatch.Enable);
            Try("LoadingCover", LoadingCoverPatch.Enable);
            Try("ReshapeTab", ReshapeTabPatch.Enable);
            Try("SculptTurn", SculptTurnPatch.Enable);
            Try("Turntable", TurntablePatch.Enable);
            Try("MenuPoser", MenuPoserPatch.Enable);
        }

        internal void Tick()
        {
            if (!_started)
            {
                _started = true;
                StartModules();
            }
            try
            {
                if (_applyModelAt >= 0f && Time.realtimeSinceStartup >= _applyModelAt)
                {
                    _applyModelAt = -1f;
                    ApplyBodyModel();
                    Reshaper.ScheduleRebuild(true);
                }
                if (OpenPageHotkey.Value.IsDown())
                {
                    OpenReshapePage();
                }
                else if (ToggleHotkey.Value.IsDown())
                {
                    Reshape.Value = !Reshape.Value;
                    Notify(Reshape.Value ? "Fem Reshape Everything on" : "Fem Reshape Everything off");
                }
                Reshaper.Update();
                LoadingCover.Update();
                GearProfiles.Tick();
                ReshapeTab.WatchOpenScreen();
            }
            catch (Exception ex)
            {
                Log.LogError(ex);
            }
        }

        internal void LateTick()
        {
            try
            {
                // The Reshape page poses its character first, so the soft body follows that pose.
                ReshapePreview.LateUpdateActive();
                Reshaper.LateUpdate();
            }
            catch (Exception ex)
            {
                Log.LogError(ex);
            }
        }

        /// <summary>A region's slider (0-100, 50 = the shape as made), kept to the locked range unless unlocked.</summary>
        internal static int RegionSlider(int region)
        {
            int value = RegionSliders[region].Value;
            return Unlocked.Value ? Mathf.Clamp(value, 0, 100) : Mathf.Clamp(value, LockedMin, LockedMax);
        }

        /// <summary>Any slider in Regions.SliderCount order: the regions', then the bust and butt shape sliders (always 0-100).</summary>
        internal static int Slider(int index)
        {
            return index < Regions.Count ? RegionSlider(index) : Mathf.Clamp(LookSliders[index - Regions.Count].Value, 0, 100);
        }

        /// <summary>True if a skin or mesh name contains one of the excluded outfit names.</summary>
        internal static bool IsExcluded(string name) => Matches(_excluded, name);

        /// <summary>True if an outfit, mesh or material name contains one of the bare-skin names.</summary>
        internal static bool IsBareSkin(string name) => Matches(_bareSkin, name);

        private static bool Matches(string[] parts, string name)
        {
            if (parts.Length == 0 || string.IsNullOrEmpty(name))
            {
                return false;
            }
            foreach (var part in parts)
            {
                if (name.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static void ParseExcluded()
        {
            _excluded = ParseNames(ExcludedOutfits.Value);
        }

        private static void ParseBareSkin()
        {
            _bareSkin = ParseNames(BareSkinOutfits.Value);
            BareSkinVersion++;
        }

        private static string[] ParseNames(string value)
        {
            var list = new List<string>();
            foreach (var part in (value ?? "").Split(','))
            {
                string trimmed = part.Trim();
                if (trimmed.Length > 0)
                {
                    list.Add(trimmed);
                }
            }
            return list.ToArray();
        }

        /// <summary>Sets both cloth settings from the looseness: bridging is full from 40 up, the hang follows it.</summary>
        private static void ApplyLooseness()
        {
            int loose = Mathf.Clamp(ClothLooseness.Value, 0, 100);
            CleavageBridge.Value = BridgeForLooseness(loose);
            BustHang.Value = loose;
        }

        /// <summary>The cleavage bridge for a looseness: spanned at 40, joined at 100 (a loose shirt).</summary>
        internal static int BridgeForLooseness(int loose)
        {
            loose = Mathf.Clamp(loose, 0, 100);
            return loose <= 40 ? Mathf.RoundToInt(loose * 2.5f) : 100 + Mathf.RoundToInt((loose - 40) * 100f / 60f);
        }

        /// <summary>
        /// The body model the templates are made from, with the one mixed in and how much, when it is not the field's
        /// first model alone; null otherwise. As applied, which can be a moment behind the settings.
        /// </summary>
        internal static string BodyModelKey => _appliedModelKey;

        private const string FirstModel = "Classic";

        /// <summary>A saved body model name that is no longer listed but is listed with an " F" added (renamed add-on bodies).</summary>
        private static string Renamed(string saved, string[] listed)
        {
            if (saved != null && Array.IndexOf(listed, saved) < 0 && Array.IndexOf(listed, saved + " F") >= 0)
            {
                return saved + " F";
            }
            return saved;
        }

        /// <summary>A setting's value as saved before it is bound (or under a key no longer used), taken out of the file's leftovers.</summary>
        private string TakeOld(string section, string key)
        {
            var left = AccessTools.Property(typeof(ConfigFile), "OrphanedEntries")?.GetValue(Config) as Dictionary<ConfigDefinition, string>;
            var definition = new ConfigDefinition(section, key);
            if (left == null || !left.TryGetValue(definition, out string value))
            {
                return null;
            }
            left.Remove(definition);
            return value;
        }

        /// <summary>The "Body model" setting, only when the field offers more than one; it swaps the templates' fem shape.</summary>
        private void BindBodyModel()
        {
            string[] names = null;
            foreach (var t in Templates.Values)
            {
                if (t.ShapeNames != null)
                {
                    names = t.ShapeNames;
                    break;
                }
            }
            if (names == null)
            {
                return;
            }
            string savedModel = TakeOld("3. Body shape", "Body model");
            string savedMix = TakeOld("3. Body shape", "Mix in body model");
            // The list's order only: the file's first model is still shape 0, whose results are cached without a name.
            var listed = names.OrderBy(n => n == FirstModel ? 0 : 1).ToArray();
            savedModel = Renamed(savedModel, listed);
            savedMix = Renamed(savedMix, listed);
            BodyModel = Config.Bind("3. Body shape", "Body model", listed[0],
                new ConfigDescription("The body the shape is made from. The sliders below apply on top of it.",
                    new AcceptableValueList<string>(listed), new ConfigurationManagerAttributes { Order = 120 }));
            if (savedModel != null && Array.IndexOf(listed, savedModel) >= 0)
            {
                BodyModel.Value = savedModel;
            }
            var mixNames = new string[listed.Length + 1];
            mixNames[0] = NoMix;
            listed.CopyTo(mixNames, 1);
            BodyMix = Config.Bind("3. Body shape", "Mix in body model", NoMix,
                new ConfigDescription("A second body model blended into the first, by the amount below.",
                    new AcceptableValueList<string>(mixNames), new ConfigurationManagerAttributes { Order = 119 }));
            if (savedMix != null && Array.IndexOf(mixNames, savedMix) >= 0)
            {
                BodyMix.Value = savedMix;
            }
            BodyMixAmount = Config.Bind("3. Body shape", "Mix amount (%)", 50,
                new ConfigDescription("How much of the mixed-in body model is used: 0 is the first alone, 100 the second alone.",
                    new AcceptableValueRange<int>(0, 100), new ConfigurationManagerAttributes { Order = 118 }));
            ApplyBodyModel();
            // Applied once the settings stop changing (dragging the amount), then outfits are computed again.
            BodyModel.SettingChanged += (s, e) => _applyModelAt = Time.realtimeSinceStartup + 0.5f;
            BodyMix.SettingChanged += (s, e) => _applyModelAt = Time.realtimeSinceStartup + 0.5f;
            BodyMixAmount.SettingChanged += (s, e) => _applyModelAt = Time.realtimeSinceStartup + 0.5f;
        }

        private static void ApplyBodyModel()
        {
            var swapped = new Dictionary<string, FemTemplate>();
            string key = null;
            foreach (var kv in Templates)
            {
                var t = kv.Value;
                int shape = t.ShapeNames == null ? -1 : Array.IndexOf(t.ShapeNames, BodyModel.Value);
                int mix = t.ShapeNames == null ? -1 : Array.IndexOf(t.ShapeNames, BodyMix.Value);
                float amount = mix < 0 || mix == shape ? 0f : Mathf.Clamp(BodyMixAmount.Value, 0, 100) / 100f;
                if (shape < 0)
                {
                    swapped[kv.Key] = t;
                    continue;
                }
                swapped[kv.Key] = t.WithMix(shape, mix, amount);
                if (shape != 0 || amount > 0f)
                {
                    string model = BodyModels.CacheName(BodyModel.Value);
                    key = amount > 0f ? $"{model}+{BodyModels.CacheName(BodyMix.Value)}@{Mathf.RoundToInt(amount * 100f)}" : model;
                }
            }
            Templates = swapped;
            _appliedModelKey = key;
            Log.LogInfo($"Body model: {key ?? BodyModel.Value}");
        }

        private static void ApplyPreset()
        {
            if (!PresetValues.TryGetValue(BodyPreset.Value, out var values))
            {
                return;
            }
            _applyingPreset = true;
            try
            {
                for (int r = 0; r < RegionSliders.Length && r < values.Length; r++)
                {
                    RegionSliders[r].Value = values[r];
                }
            }
            finally
            {
                _applyingPreset = false;
            }
            Reshaper.ApplyWeights();
        }

        /// <summary>Locked: moves sliders outside the range back into it, so the slider shows what is used.</summary>
        private static void ClampSliders()
        {
            if (Unlocked.Value)
            {
                return;
            }
            foreach (var slider in RegionSliders)
            {
                int clamped = Mathf.Clamp(slider.Value, LockedMin, LockedMax);
                if (slider.Value != clamped)
                {
                    slider.Value = clamped;
                }
            }
        }

        /// <summary>The shape sliders from one to before another, listed after the slider bound last.</summary>
        private void BindLooks(string section, int from, int to, ref int order)
        {
            for (int k = from; k < to; k++)
            {
                LookSliders[k] = Config.Bind(section, Regions.LookNames[k], 50,
                    new ConfigDescription(Regions.LookDescriptions[k], new AcceptableValueRange<int>(0, 100),
                        new ConfigurationManagerAttributes { Order = order-- }));
            }
        }

        /// <summary>A value the config file still holds under a setting that no longer exists, taken out of it; null if none.</summary>
        private string TakeOrphan(string section, string key)
        {
            var orphans = AccessTools.Property(typeof(ConfigFile), "OrphanedEntries")?.GetValue(Config) as Dictionary<ConfigDefinition, string>;
            var definition = new ConfigDefinition(section, key);
            if (orphans == null || !orphans.TryGetValue(definition, out var value))
            {
                return null;
            }
            orphans.Remove(definition);
            return value;
        }

        private static void DrawClearCache(ConfigEntryBase entry)
        {
            GUILayout.BeginVertical();
            if (GUILayout.Button("Clear cache now", GUILayout.ExpandWidth(true)))
            {
                CacheStatus = "Clearing...";
                Reshaper.ScheduleRebuild(true, true);
            }
            if (!string.IsNullOrEmpty(CacheStatus))
            {
                GUILayout.Label(CacheStatus);
            }
            GUILayout.EndVertical();
        }

        internal static void Notify(string message)
        {
            Log.LogInfo(message);
            try
            {
                NotificationManager.DisplayMessageNotification(message);
            }
            catch (Exception ex)
            {
                Log.LogWarning($"Notification failed (UI not ready?): {ex.Message}");
            }
        }

        /// <summary>The settings window's "Open RESHAPE page" button.</summary>
        private static void DrawOpenPage(ConfigEntryBase entry)
        {
            if (GUILayout.Button("Open RESHAPE page", GUILayout.ExpandWidth(true)))
            {
                OpenReshapePage();
            }
        }

        /// <summary>The hotkey's and the settings button's action: the RESHAPE page, opening the Character screen first in menus.</summary>
        private static void OpenReshapePage()
        {
            if (ReshapeTab.Open())
            {
                return;
            }
            if (_instance != null && ReshapeTab.ShowCharacterScreen())
            {
                Host.StartCoroutine(ReshapeTab.OpenWhenShown());
                return;
            }
            Notify("Open the Character screen (or the inventory in raid) first, then the RESHAPE page opens");
        }

        /// <summary>The settings window's "Reset everything" button: a second click within five seconds resets.</summary>
        private static void DrawResetEverything(ConfigEntryBase entry)
        {
            bool asking = Time.realtimeSinceStartup - _resetAskedAt < 5f;
            if (!GUILayout.Button(asking ? "Click again to reset everything" : "Reset everything to default", GUILayout.ExpandWidth(true)))
            {
                return;
            }
            if (!asking)
            {
                _resetAskedAt = Time.realtimeSinceStartup;
                return;
            }
            _resetAskedAt = -100f;
            ResetAllSettings();
        }

        /// <summary>
        /// Every setting back to its default (the preset after Unlocked and before the sliders it owns), after a backup.
        /// Saved presets and outfit profiles stay.
        /// </summary>
        internal static void ResetAllSettings()
        {
            if (_config == null)
            {
                return;
            }
            var entries = _config.Select(p => p.Value).Where(e => e != ResetEverything && e != JiggleDefaultMoved).ToList();
            try
            {
                SavedSettings.Backup(entries.ToDictionary(e => e.Definition.Section + "/" + e.Definition.Key, e => e.GetSerializedValue()),
                    GearProfiles.State());
            }
            catch (Exception ex)
            {
                Log.LogWarning($"Reset everything: no backup made ({ex.Message})");
            }
            int reset = 0;
            foreach (var entry in entries.OrderBy(e => e == Unlocked ? 0 : e == BodyPreset ? 1 : 2))
            {
                if (!Equals(entry.BoxedValue, entry.DefaultValue))
                {
                    entry.BoxedValue = entry.DefaultValue;
                    reset++;
                }
            }
            Log.LogInfo($"Reset everything: {reset} of {entries.Count} settings put back to their defaults");
        }

        private void BindConfig()
        {
            const string general = "1. General";
            Reshape = Config.Bind(general, "Reshape", true,
                new ConfigDescription("Reshapes the clothing of every character. The Toggle hotkey (F7 by default) turns this on and off.", null,
                    new ConfigurationManagerAttributes { Order = 100 }));
            ReshapeBody = Config.Bind(general, "Reshape body", true,
                new ConfigDescription("Reshapes bodies and the clothes on them. Off: bodies and clothes keep their own shape, and " +
                                      "worn gear is still fitted to characters with a female body model.", null,
                    new ConfigurationManagerAttributes { Order = 95 }));
            ToggleHotkey = Config.Bind(general, "Toggle hotkey", new KeyboardShortcut(KeyCode.F7),
                new ConfigDescription("Turns the reshape on or off.", null, new ConfigurationManagerAttributes { Order = 90 }));
            OpenPageHotkey = Config.Bind(general, "Open RESHAPE page hotkey", KeyboardShortcut.Empty,
                new ConfigDescription("On the Character screen, opens the RESHAPE page, even when other mods' tabs leave its tab hard to reach. No key by default.",
                    null, new ConfigurationManagerAttributes { Order = 89 }));
            Config.Bind(general, "Open RESHAPE page", false,
                new ConfigDescription("Opens the RESHAPE page with one click (the Character screen first, if it is not open). " +
                                      "In raid, open the inventory first.", null,
                    new ConfigurationManagerAttributes { Order = 88, HideDefaultButton = true, CustomDrawer = DrawOpenPage }));
            Intensity = Config.Bind(general, "Intensity", 1f,
                new ConfigDescription("How strongly the shape is applied, on top of the body shape sliders.",
                    new AcceptableValueRange<float>(0f, MaxIntensity), new ConfigurationManagerAttributes { Order = 80 }));
            ReshapeHeads = Config.Bind(general, "Reshape heads", true,
                new ConfigDescription("Also reshape the part of head models below the neck (busts that reach into the top). " +
                                      "Faces and anything else on the head bone stay as they are.", null,
                    new ConfigurationManagerAttributes { Order = 70 }));
            ExcludedOutfits = Config.Bind(general, "Excluded outfits", "",
                new ConfigDescription("Comma-separated parts of outfit or mesh names that are never reshaped, for outfits " +
                                      "that are already female (for example: valeria, zimo). Not case-sensitive.", null,
                    new ConfigurationManagerAttributes { Order = 50 }));

            LoadingCoverOn = Config.Bind(general, "Loading cover on characters", true,
                new ConfigDescription("A character in the menus (character screen, RESHAPE page) shows a loading spinner in its " +
                                      "place until it has finished loading: its reshape, gear fit and anything other mods ask to " +
                                      "be waited for (faces, physics). Off: it shows at once and changes as it loads.", null,
                    new ConfigurationManagerAttributes { Order = 60 }));
            LoadingCoverOn.SettingChanged += (_, __) =>
            {
                if (!LoadingCoverOn.Value)
                {
                    LoadingCover.ShowAll();
                }
            };
            PageLocked = Config.Bind(general, "RESHAPE page locked", false,
                new ConfigDescription("The RESHAPE page's settings are locked against changes (its Lock button).", null,
                    new ConfigurationManagerAttributes { Browsable = false }));
            PreviewLighting = Config.Bind(general, "RESHAPE view lighting", PreviewLook.Presets[0],
                new ConfigDescription("The lighting preset of the RESHAPE page's 3D view (its light button). The view only.",
                    new AcceptableValueList<string>(PreviewLook.Presets), new ConfigurationManagerAttributes { Browsable = false }));
            ResetEverything = Config.Bind(general, "Reset everything to default", false,
                new ConfigDescription("Puts every setting of this mod back to its default. Saved presets and outfit profiles " +
                                      "are kept, and the settings as they were are saved as a backup first (RESHAPE > PRESETS).", null,
                    new ConfigurationManagerAttributes { Order = -100, HideDefaultButton = true, CustomDrawer = DrawResetEverything }));
            RandomRange = Config.Bind(general, "Random range", 20,
                new ConfigDescription("How far from 50 the Random shape button (RESHAPE > PRESETS) may set each body slider. The locked range still applies.",
                    new AcceptableValueRange<int>(5, 50), new ConfigurationManagerAttributes { Order = 40 }));

            const string who = "2. Who is reshaped";
            var groups = (Group[])Enum.GetValues(typeof(Group));
            ReshapeGroups = new ConfigEntry<bool>[groups.Length];
            // Bots are left as they are by default (1.0.1): reshaping every bot costs frame time in raids. A settings file
            // from before has every bot group saved as on (the old default, which the file always holds): then they are
            // switched off once. A file where any bot group was switched off by hand keeps its choices.
            const string botsChecked = "Bot groups checked (1.0.1)";
            var saved = AccessTools.Property(typeof(ConfigFile), "OrphanedEntries")?.GetValue(Config) as Dictionary<ConfigDefinition, string>;
            bool oldFile = saved != null && !saved.ContainsKey(new ConfigDefinition(who, botsChecked))
                           && groups.Any(g => g >= Group.Pmcs && saved.ContainsKey(new ConfigDefinition(who, GroupNames[(int)g])));
            bool oldDefaults = oldFile && groups.Where(g => g >= Group.Pmcs).All(g =>
                !saved.TryGetValue(new ConfigDefinition(who, GroupNames[(int)g]), out var v) || string.Equals(v?.Trim(), "true", StringComparison.OrdinalIgnoreCase));
            foreach (var group in groups)
            {
                ReshapeGroups[(int)group] = Config.Bind(who, GroupNames[(int)group], group < Group.Pmcs,
                    new ConfigDescription(GroupDescriptions[(int)group] + (group >= Group.Pmcs ? " Off by default: reshaping bots costs frame time in raids." : ""), null,
                        new ConfigurationManagerAttributes { Order = 100 - (int)group }));
            }
            var checkedOnce = Config.Bind(who, botsChecked, false,
                new ConfigDescription("Whether the bot groups were checked once for the new default (off).", null,
                    new ConfigurationManagerAttributes { Browsable = false }));
            if (!checkedOnce.Value)
            {
                if (oldDefaults)
                {
                    foreach (var group in groups.Where(g => g >= Group.Pmcs))
                    {
                        ReshapeGroups[(int)group].Value = false;
                    }
                    Log.LogInfo("Bot groups: the settings file had every bot group on (the old default); switched off once, as the new default");
                }
                checkedOnce.Value = true;
            }
            UseSharedShapes = Config.Bind(who, "Show Fika players with their own shape", true,
                new ConfigDescription("In a Fika raid, show each other player with the body shape they chose in their own " +
                                      "Fem Reshape Everything settings (needs the mod and its Fika add-on on their PC too). Off: everyone " +
                                      "gets your sliders.", null, new ConfigurationManagerAttributes { Order = 50 }));
            ShareMyShape = Config.Bind(who, "Share my shape with Fika players", true,
                new ConfigDescription("Send your own body shape settings to the other players in a Fika raid, so they see " +
                                      "your character as you do.", null, new ConfigurationManagerAttributes { Order = 40 }));

            BotIntensity = Config.Bind(who, "Bot shape strength (%)", 100,
                new ConfigDescription("How strongly bots are reshaped, as a share of the Intensity setting.",
                    new AcceptableValueRange<int>(0, 150), new ConfigurationManagerAttributes { Order = 35 }));
            BotBustMin = Config.Bind(who, "Bot bust smallest", 0,
                new ConfigDescription("Bots' bust slider is kept at least this high, after their variation.",
                    new AcceptableValueRange<int>(0, 100), new ConfigurationManagerAttributes { Order = 34 }));
            BotBustMax = Config.Bind(who, "Bot bust largest", 100,
                new ConfigDescription("Bots' bust slider is kept at most this high, after their variation.",
                    new AcceptableValueRange<int>(0, 100), new ConfigurationManagerAttributes { Order = 33 }));

            const string body = "3. Body shape";
            BodyPreset = Config.Bind(body, "Preset", DefaultPreset,
                new ConfigDescription("Sets all sliders at once. Moving a slider afterwards switches this back to Custom.", null,
                    new ConfigurationManagerAttributes { Order = 110 }));
            Unlocked = Config.Bind(body, "Unlocked", false,
                new ConfigDescription($"Off: the region sliders stay between {LockedMin} and {LockedMax}. On: the full 0-100. " +
                                      "The bust and butt shape sliders (lift, spacing, projection) always have the full range.", null,
                    new ConfigurationManagerAttributes { Order = 100 }));
            ShapeVariation = Config.Bind(body, "Variation between characters (%)", 0f,
                new ConfigDescription("Gives every other character their own shape around yours: each slider moves up or down " +
                                      "by up to this share of its range, the same for that character every time. Your own " +
                                      "character always uses the sliders as set.",
                    new AcceptableValueRange<float>(0f, 50f), new ConfigurationManagerAttributes { Order = 95 }));
            RegionSliders = new ConfigEntry<int>[Regions.Count];
            LookSliders = new ConfigEntry<int>[Regions.Looks];
            int order = 90;
            foreach (int r in Regions.ListOrder)
            {
                string description = r == Regions.Bust
                    ? "50 is the mod's full bust (the As made preset), 0 flattens it, above 50 makes it fuller (100 is the fullest)."
                    : "50 is the mod's full shape (the As made preset), 0 leaves this part as the model has it, 100 doubles the change.";
                if (RegionHints.TryGetValue(r, out var hint))
                {
                    description = hint + " " + description;
                }
                RegionSliders[r] = Config.Bind(body, Regions.Names[r], PresetValues[DefaultPreset][r],
                    new ConfigDescription(description, new AcceptableValueRange<int>(0, 100),
                        new ConfigurationManagerAttributes { Order = order-- }));
                if (r == Regions.Butt)
                {
                    BindLooks(body, Regions.ButtLift, Regions.Looks, ref order);
                }
                if (r != Regions.Bust)
                {
                    continue;
                }
                BindLooks(body, 0, Regions.ButtLift, ref order);
                BustContain = Config.Bind(body, "Bust kept inside the torso sides (%)", 50,
                    new ConfigDescription("How much of the bust's outward growth is taken back so it does not spill past " +
                                          "the sides of the torso, some of it going forward instead. 0 lets it widen freely.",
                        new AcceptableValueRange<int>(0, 100), new ConfigurationManagerAttributes { Order = order-- }));
                // The clothing worn over the bust, which is always there whatever gear is worn.
                ClothLooseness = Config.Bind(body, "Clothing looseness over the bust (%)", 60,
                    new ConfigDescription("Sets the two settings below at once: 0 is skin-tight (very thin or wet clothing), " +
                                          "about 40 a fitted top, 60 a shirt, 100 a loose shirt. They can still be set apart " +
                                          "afterwards.",
                        new AcceptableValueRange<int>(0, 100), new ConfigurationManagerAttributes { Order = order-- }));
                CleavageBridge = Config.Bind(body, "Clothing bridges the cleavage (%)", 100,
                    new ConfigDescription("How much clothing and gear span the gap between the breasts instead of following the skin into it. " +
                                          "0 follows the skin (thin or wet clothing), 100 spans it, 200 is a loose shirt falling almost " +
                                          "straight from the bust to near the hem. Not on bare-skin outfits.",
                        new AcceptableValueRange<int>(0, 200), new ConfigurationManagerAttributes { Order = order-- }));
                BustHang = Config.Bind(body, "Clothing hangs from the bust (%)", 60,
                    new ConfigDescription("How much clothing and gear fall from the bust instead of tucking in under it and " +
                                          "into the dip above it. 100 hangs straight like a loose shirt; lower is tighter.",
                        new AcceptableValueRange<int>(0, 100), new ConfigurationManagerAttributes { Order = order-- }));
                BareSkinOutfits = Config.Bind(body, "Bare-skin outfits", "naked,nude,topless",
                    new ConfigDescription("Comma-separated parts of outfit, mesh or material names that are bare skin, such as " +
                                          "nude tops from other mods. Clothing does not bridge the cleavage or hang from the " +
                                          "bust on them. Not case-sensitive.", null,
                        new ConfigurationManagerAttributes { Order = order-- }));
            }
            // 0.5.0 and older had one slider for back and shoulders and one for hips and butt: both halves start where it
            // was, and the belly where the waist was, so an older shape looks the same.
            string oldBack = TakeOrphan(body, "Back and shoulders");
            string oldHips = TakeOrphan(body, "Hips and butt");
            if (oldBack != null || oldHips != null)
            {
                if (int.TryParse(oldBack, out int back))
                {
                    RegionSliders[Regions.Back].Value = back;
                    RegionSliders[Regions.Shoulders].Value = back;
                }
                if (int.TryParse(oldHips, out int hips))
                {
                    RegionSliders[Regions.Hips].Value = hips;
                    RegionSliders[Regions.Butt].Value = hips;
                }
                RegionSliders[Regions.Belly].Value = RegionSliders[Regions.Waist].Value;
                Config.Save();
                Log.LogInfo("Moved the old back and shoulders, hips and butt sliders onto their new halves");
            }

            const string gear = "4. Gear";
            ReshapeGear = Config.Bind(gear, "Reshape gear", true,
                new ConfigDescription("Everything on the GEAR tab at once. Off, gear stays as made and nothing gives way to it: " +
                                      "no gear following the body, no bust or waist shaped by armor and rigs, no head or body " +
                                      "fitting under gear.", null, new ConfigurationManagerAttributes { Order = 110 }));
            ReshapeModdedGear = Config.Bind(gear, "Gear reshape modded gear", true,
                new ConfigDescription("Off, gear from mods (its model in a server mod's bundles) stays as made: only the game's " +
                                      "own gear follows the body.", null, new ConfigurationManagerAttributes { Order = 105 }));
            FitGear = Config.Bind(gear, "Fit gear to body", true,
                new ConfigDescription("Reshapes body armor, rigs, backpacks, armbands and holsters with the body, so the body " +
                                      "does not poke through them.", null, new ConfigurationManagerAttributes { Order = 100 }));
            GearFitStrength = Config.Bind(gear, "Gear fit strength", 1f,
                new ConfigDescription("How closely gear follows the body's shape. Raise it if the body still pokes through.",
                    new AcceptableValueRange<float>(0f, 1.5f), new ConfigurationManagerAttributes { Order = 90 }));
            BustUnderArmor = Config.Bind(gear, "Bust under body armor (%)", 85,
                new ConfigDescription("How much of the bust is kept while body armor is worn, as if pressed flat by it.",
                    new AcceptableValueRange<int>(0, 100), new ConfigurationManagerAttributes { Order = 80 }));
            BustUnderRig = Config.Bind(gear, "Bust under chest rig (%)", 90,
                new ConfigDescription("How much of the bust is kept while a chest rig is worn (without body armor).",
                    new AcceptableValueRange<int>(0, 100), new ConfigurationManagerAttributes { Order = 70 }));
            GearBustRoom = Config.Bind(gear, "Gear room over the bust (%)", 110,
                new ConfigDescription("How far gear over the chest (plates, straps, rig fronts) moves out with the bust. " +
                                      "100 follows the body exactly; more leaves room so the bust does not poke through. " +
                                      "The bust itself is not changed.",
                    new AcceptableValueRange<int>(50, 200), new ConfigurationManagerAttributes { Order = 65 }));
            BustPressArmor = Config.Bind(gear, "Bust pressed by body armor (%)", 50,
                new ConfigDescription("How much body armor presses the bust flatter, higher and together, on top of how " +
                                      "much of it is kept. Outfit profiles can set this per outfit.",
                    new AcceptableValueRange<int>(0, 100), new ConfigurationManagerAttributes { Order = 75 }));
            BustPressRig = Config.Bind(gear, "Bust pressed by chest rig (%)", 25,
                new ConfigDescription("How much a chest rig (without body armor) presses the bust flatter, higher and together. Outfit profiles can set this per outfit.",
                    new AcceptableValueRange<int>(0, 100), new ConfigurationManagerAttributes { Order = 68 }));
            HipsUnderRig = Config.Bind(gear, "Waist and hips under rigs (%)", 95,
                new ConfigDescription("How much of the waist and hip shape is kept while a chest rig or belt rig is worn, " +
                                      "as if cinched by it.",
                    new AcceptableValueRange<int>(0, 100), new ConfigurationManagerAttributes { Order = 60 }));
            FitHeadToHeadgear = Config.Bind(gear, "Head fits helmets and headsets", true,
                new ConfigDescription("The other way round from fitting gear: the head and hair give way to helmets, hats " +
                                      "and headsets, eased in under them wherever they would show through. The gear keeps " +
                                      "its own shape.", null, new ConfigurationManagerAttributes { Order = 58 }));
            FitHeadToFaceGear = Config.Bind(gear, "Head fits face covers and glasses", true,
                new ConfigDescription("The head and face give way to masks, balaclavas and face shields. Glasses rest on the nose, so the " +
                                      "face keeps its shape under them and the glasses move out smoothly over it instead.", null,
                    new ConfigurationManagerAttributes { Order = 57 }));
            // Both grow switches were on by default under older names; they start off now, and what the old names held is dropped.
            TakeOrphan(gear, "Helmets and headsets fit the head");
            TakeOrphan(gear, "Face covers and glasses fit the head");
            FitHeadgearToHead = Config.Bind(gear, "Helmets and headsets grow over the head", false,
                new ConfigDescription("The other way again: helmets, hats and headsets grow out smoothly over what would show " +
                                      "through, keeping their own shape, up to the most set below. With the head fitting them " +
                                      "too, the head only gives way for what is left.", null,
                    new ConfigurationManagerAttributes { Order = 58 }));
            FitFaceGearToHead = Config.Bind(gear, "Face covers and glasses grow over the head", false,
                new ConfigDescription("Masks, balaclavas, face shields and glasses grow out smoothly over what would show through, up to the most set below.", null,
                    new ConfigurationManagerAttributes { Order = 57 }));
            FitGearMost = Config.Bind(gear, "Most gear grows (mm)", 12f,
                new ConfigDescription("The furthest head gear moves out to fit the head.",
                    new AcceptableValueRange<float>(0f, 40f), new ConfigurationManagerAttributes { Order = 57 }));
            FitHeadFirst = Config.Bind(gear, "Head goes under first (mm)", 25f,
                new ConfigDescription("When the head fits under gear that may also grow: how far the head goes under it before the gear starts " +
                                      "to grow (sooner past edges and in openings). At 0 the gear grows first; at the highest value it " +
                                      "hardly ever grows. Each switch still turns its own side off.",
                    new AcceptableValueRange<float>(0f, 100f), new ConfigurationManagerAttributes { Order = 57 }));
            foreach (var slot in new[]
                     {
                         EFT.InventoryLogic.EquipmentSlot.Headwear, EFT.InventoryLogic.EquipmentSlot.FaceCover, EFT.InventoryLogic.EquipmentSlot.Earpiece,
                         EFT.InventoryLogic.EquipmentSlot.Eyewear, EFT.InventoryLogic.EquipmentSlot.TacticalVest, EFT.InventoryLogic.EquipmentSlot.ArmorVest,
                         EFT.InventoryLogic.EquipmentSlot.Backpack
                     })
            {
                RandomSlots[slot] = Config.Bind(gear, $"Random gear: {slot}", true,
                    new ConfigDescription("On: the RANDOM GEAR button changes this slot. Off keeps what the character really wears there. " +
                                          "It only ever changes a copy shown on the page, never the real gear.", null,
                        new ConfigurationManagerAttributes { Order = 40 }));
            }
            // These were one set for the head and the body: what was saved goes to both.
            string oldGap = TakeOld(gear, "Gap under gear (mm)"), oldGive = TakeOld(gear, "Give under gear (mm)"), oldMost = TakeOld(gear, "Most it pulls in (mm)");
            FitHeadGap = Config.Bind(gear, "Head gap under head gear (mm)", 2f,
                new ConfigDescription("How far under the inside of head gear the head and hair are kept.",
                    new AcceptableValueRange<float>(0f, 10f), new ConfigurationManagerAttributes { Order = 57 }));
            FitHeadGive = Config.Bind(gear, "Head give under head gear (mm)", 10f,
                new ConfigDescription("How gently the head and hair give way. Higher starts easing in further below the gear and " +
                                      "spreads the dent further past its edges, which looks softer; lower moves only what pokes " +
                                      "through.", new AcceptableValueRange<float>(2f, 40f), new ConfigurationManagerAttributes { Order = 57 }));
            FitHeadMost = Config.Bind(gear, "Most the head pulls in (mm)", 40f,
                new ConfigDescription("The furthest anything of the head that still shows is pulled in: past a gear's edges and " +
                                      "around thin straps. What the gear covers all round cannot be seen and goes as deep as it " +
                                      "has to. Parts of the gear deeper inside the head than this are left out.",
                    new AcceptableValueRange<float>(5f, 100f), new ConfigurationManagerAttributes { Order = 57 }));
            FitBodyToGear = Config.Bind(gear, "Body fits gear", true,
                new ConfigDescription("The torso and bust give way to body armor, rigs and backpacks wherever they would " +
                                      "still show through. Works with or without gear following the body: with both, gear " +
                                      "follows the body first and the body gives way for what is left; without it, only " +
                                      "the body changes.", null, new ConfigurationManagerAttributes { Order = 56 }));
            FitGap = Config.Bind(gear, "Body gap under gear (mm)", 2f,
                new ConfigDescription("How far under the inside of armor, rigs and backpacks the body is kept.",
                    new AcceptableValueRange<float>(0f, 10f), new ConfigurationManagerAttributes { Order = 55 }));
            FitGive = Config.Bind(gear, "Body give under gear (mm)", 10f,
                new ConfigDescription("How gently the body gives way. Higher starts easing in further below the gear and spreads " +
                                      "the dent further past its edges, which looks softer; lower moves only what pokes " +
                                      "through.", new AcceptableValueRange<float>(2f, 40f), new ConfigurationManagerAttributes { Order = 54 }));
            FitMost = Config.Bind(gear, "Most the body pulls in (mm)", 40f,
                new ConfigDescription("The furthest anything of the body that still shows is pulled in: past a gear's edges and " +
                                      "around thin straps. Parts of the gear deeper inside the body than this (straps or pads " +
                                      "inside the model) are left out.",
                    new AcceptableValueRange<float>(5f, 100f), new ConfigurationManagerAttributes { Order = 53 }));
            FitGearToGear = Config.Bind(gear, "Gear fits gear", true,
                new ConfigDescription("Gear worn under other gear gives way to it wherever it would show through: body armor " +
                                      "under a rig or backpack, a rig under a backpack.",
                    null, new ConfigurationManagerAttributes { Order = 52 }));
            FitLayerGap = Config.Bind(gear, "Gear gap under gear (mm)", 1f,
                new ConfigDescription("How far under the inside of the gear over it a piece of gear is kept.",
                    new AcceptableValueRange<float>(0f, 10f), new ConfigurationManagerAttributes { Order = 51 }));
            FitLayerGive = Config.Bind(gear, "Gear give under gear (mm)", 10f,
                new ConfigDescription("How gently gear gives way to the gear over it. Higher looks softer; lower moves only " +
                                      "what pokes through.", new AcceptableValueRange<float>(2f, 40f), new ConfigurationManagerAttributes { Order = 50 }));
            FitLayerMost = Config.Bind(gear, "Most gear pulls in (mm)", 30f,
                new ConfigDescription("The furthest gear is pulled in under the gear over it. Anything poking out much further " +
                                      "than this is taken to be in front of that gear, not under it, and is left alone.",
                    new AcceptableValueRange<float>(5f, 100f), new ConfigurationManagerAttributes { Order = 49 }));
            if (oldGap != null)
            {
                FitGap.SetSerializedValue(oldGap);
                FitHeadGap.SetSerializedValue(oldGap);
            }
            if (oldGive != null)
            {
                FitGive.SetSerializedValue(oldGive);
                FitHeadGive.SetSerializedValue(oldGive);
            }
            if (oldMost != null)
            {
                FitMost.SetSerializedValue(oldMost);
                FitHeadMost.SetSerializedValue(oldMost);
            }

            const string jiggle = "5. Jiggle";
            Jiggle = Config.Bind(jiggle, "Jiggle", false,
                new ConfigDescription("Lets the bust and butt move with the body: steps, landing, turning and stopping. " +
                                      "Only on reshaped characters, and more on a bigger bust. Clothing and gear move with them.", null,
                    new ConfigurationManagerAttributes { Order = 100 }));
            // 0.6.3: Jiggle's default went from on to off. Once, a Jiggle still on (the old default) is turned off, and a flag
            // is kept so it is never touched again. The cfg file can't tell an on left at the old default from one set by hand.
            JiggleDefaultMoved = Config.Bind(general, "Jiggle default off", false,
                new ConfigDescription("Set once a Jiggle still on from the old default has been turned off. It is never turned off again.", null,
                    new ConfigurationManagerAttributes { Browsable = false }));
            if (!JiggleDefaultMoved.Value)
            {
                if (Jiggle.Value)
                {
                    Jiggle.Value = false;
                    Log.LogInfo("Jiggle was on from the old default: now off, the new default");
                }
                JiggleDefaultMoved.Value = true;
            }
            JiggleAmount = Config.Bind(jiggle, "Amount", 0.5f,
                new ConfigDescription("How far the bust moves for the same body movement.",
                    new AcceptableValueRange<float>(0f, 3f), new ConfigurationManagerAttributes { Order = 90 }));
            JiggleSpeed = Config.Bind(jiggle, "Bounce speed (per second)", 3f,
                new ConfigDescription("Bounces per second. Lower is softer and moves more, higher is firmer.",
                    new AcceptableValueRange<float>(1f, 8f), new ConfigurationManagerAttributes { Order = 80 }));
            JiggleDamping = Config.Bind(jiggle, "Damping", 1f,
                new ConfigDescription("How quickly a bounce dies down. Low keeps bouncing a while, 1 settles at once.",
                    new AcceptableValueRange<float>(0.05f, 1f), new ConfigurationManagerAttributes { Order = 70 }));
            JiggleMax = Config.Bind(jiggle, "Max movement (cm)", 3f,
                new ConfigDescription("The farthest the bust moves from its place, however hard the body moves.",
                    new AcceptableValueRange<float>(0.5f, 10f), new ConfigurationManagerAttributes { Order = 60 }));
            JiggleUnderArmor = Config.Bind(jiggle, "Under body armor (%)", 15,
                new ConfigDescription("How much of the jiggle is kept while body armor is worn.",
                    new AcceptableValueRange<int>(0, 100), new ConfigurationManagerAttributes { Order = 50 }));
            JiggleUnderRig = Config.Bind(jiggle, "Under chest rig (%)", 50,
                new ConfigDescription("How much of the jiggle is kept while a chest rig (and no body armor) is worn.",
                    new AcceptableValueRange<int>(0, 100), new ConfigurationManagerAttributes { Order = 40 }));
            JiggleWalk = Config.Bind(jiggle, "While walking (%)", 100,
                new ConfigDescription("How much of the jiggle there is while walking, compared with standing still.",
                    new AcceptableValueRange<int>(0, 300), new ConfigurationManagerAttributes { Order = 36 }));
            JiggleSprint = Config.Bind(jiggle, "While sprinting (%)", 100,
                new ConfigDescription("How much of the jiggle there is while sprinting, compared with standing still.",
                    new AcceptableValueRange<int>(0, 300), new ConfigurationManagerAttributes { Order = 35 }));
            JiggleJump = Config.Bind(jiggle, "Jumping and landing (%)", 100,
                new ConfigDescription("How much of the jiggle there is in the air and for half a second after landing, compared with standing still.",
                    new AcceptableValueRange<int>(0, 300), new ConfigurationManagerAttributes { Order = 34 }));
            JiggleDistance = Config.Bind(jiggle, "Distance (m)", 40f,
                new ConfigDescription("Characters farther from the camera than this do not jiggle.",
                    new AcceptableValueRange<float>(5f, 200f), new ConfigurationManagerAttributes { Order = 30 }));
            ButtJiggle = Config.Bind(jiggle, "Butt jiggle (%)", 60,
                new ConfigDescription("How much the butt moves, compared with the bust. 0 keeps it still.",
                    new AcceptableValueRange<int>(0, 200), new ConfigurationManagerAttributes { Order = 85 }));
            BustSag = Config.Bind(jiggle, "Bust sags with gravity (%)", 100,
                new ConfigDescription("How much the bust hangs toward the ground when the body leans, crouches over or " +
                                      "lies down. Nothing while standing upright.",
                    new AcceptableValueRange<int>(0, 200), new ConfigurationManagerAttributes { Order = 55 }));
            // The default went from 100 to 10: under a new name, so what was saved at the old default does not stay.
            TakeOld(jiggle, "Arms push the bust (%)");
            ArmPush = Config.Bind(jiggle, "Arms push bust (%)", 10,
                new ConfigDescription("How much the arms push the bust aside where they meet it (aiming, holding a weapon " +
                                      "close). 0 lets the arms pass through.",
                    new AcceptableValueRange<int>(0, 100), new ConfigurationManagerAttributes { Order = 54 }));

            const string outfits = "7. Outfit profiles";
            UseProfiles = Config.Bind(outfits, "Use outfit profiles", true,
                new ConfigDescription("Each body armor, chest rig or top can have its own bust settings (how much it presses " +
                                      "and keeps the bust, lift, looseness, jiggle and more), used on everyone wearing it. " +
                                      "Body armor counts first, then the rig, then the top; anything a profile leaves unset " +
                                      "comes from the settings above.", null,
                    new ConfigurationManagerAttributes { Order = 100 }));
            ProfileEditor = Config.Bind(outfits, "Profile of what you wear", false,
                new ConfigDescription("Makes and changes the profiles of the gear and top your character wears now. Changes " +
                                      "show at once and are saved by themselves.", null,
                    new ConfigurationManagerAttributes { Order = 90, HideDefaultButton = true, CustomDrawer = GearProfiles.DrawEditor }));

            const string advanced = "6. Advanced";
            FalloffStart = Config.Bind(advanced, "Falloff start (m)", 0.06f,
                new ConfigDescription("Vertices farther than this from the body start to fade out of the reshape.",
                    new AcceptableValueRange<float>(0f, 0.3f), new ConfigurationManagerAttributes { Order = 60 }));
            FalloffEnd = Config.Bind(advanced, "Falloff end (m)", 0.15f,
                new ConfigDescription("Vertices farther than this from the body are not moved.",
                    new AcceptableValueRange<float>(0.01f, 0.5f), new ConfigurationManagerAttributes { Order = 50 }));
            RigidPartSize = Config.Bind(advanced, "Rigid part max size (m)", 0.15f,
                new ConfigDescription("Separate pieces on the forearms and hands up to this size that hang on one bone (watches, bracelets) are " +
                                      "moved as a whole instead of bent. 0 turns this off.",
                    new AcceptableValueRange<float>(0f, 0.3f), new ConfigurationManagerAttributes { Order = 40 }));
            // A new key (the old "Outfit browser tab (dev)" was off by default): the tab is on for everyone now.
            OutfitBrowserTab = Config.Bind(advanced, "Catalogue tab", true,
                new ConfigDescription("Adds a CATALOGUE tab to the RESHAPE page: every head, upper and lower by mod, newest mod first, " +
                                      "and the full outfits clothing mods list. Clicking one shows the character in it, or wears it for real with Equip on click. " +
                                      "A change shows the next time the page opens.", null,
                    new ConfigurationManagerAttributes { Order = 36 }));
            SummaryTab = Config.Bind(advanced, "Summary tab", true,
                new ConfigDescription("Adds a SUMMARY tab first on the RESHAPE page: every on/off and the simple body settings in one " +
                                      "place. A change shows the next time the page opens.", null,
                    new ConfigurationManagerAttributes { Order = 37 }));
            OutfitBrowser.Apply(OutfitBrowserTab.Value);
            OutfitBrowserTab.SettingChanged += (_, __) => OutfitBrowser.Apply(OutfitBrowserTab.Value);
            BustDetail = Config.Bind(advanced, "Bust detail", true,
                new ConfigDescription("Splits the triangles over the bust into smaller ones, so a bigger bust comes out round " +
                                      "instead of low-poly. Adds a few hundred to a few thousand vertices per outfit.", null,
                    new ConfigurationManagerAttributes { Order = 35 }));
            BuildBudgetMs = Config.Bind(advanced, "Main thread time per frame (ms)", 5f,
                new ConfigDescription("Time per frame for the parts of reshaping that must run on the game's thread " +
                                      "(reading and creating meshes). The heavy part runs in the background.",
                    new AcceptableValueRange<float>(1f, 50f), new ConfigurationManagerAttributes { Order = 30 }));
            BackgroundThreads = Config.Bind(advanced, "Background threads", 2,
                new ConfigDescription("Threads that reshape meshes. With more than one, one is always kept free for " +
                                      "outfits someone is wearing.",
                    new AcceptableValueRange<int>(1, 8), new ConfigurationManagerAttributes { Order = 20 }));
            Prewarm = Config.Bind(advanced, "Prewarm loaded outfits", true,
                new ConfigDescription("Reshape outfits the game has loaded but nobody wears yet, so they are ready in the " +
                                      "disk cache when they appear. It checks only after the game loads something in the menus, " +
                                      "and stays off while a raid is loading or playing.", null,
                    new ConfigurationManagerAttributes { Order = 10 }));
            CacheDays = Config.Bind(advanced, "Delete cache unused for (days)", 30,
                new ConfigDescription("On game start, delete cached results no outfit has used for this many days. 0 keeps them.",
                    new AcceptableValueRange<int>(0, 365), new ConfigurationManagerAttributes { Order = 5 }));
            CacheMaxMb = Config.Bind(advanced, "Cache size limit (MB)", 1000,
                new ConfigDescription("On game start, delete the longest-unused cached results until the cache is under this " +
                                      "size. 0 means no limit.",
                    new AcceptableValueRange<int>(0, 20000), new ConfigurationManagerAttributes { Order = 4 }));
            FemLog.Debug = Config.Bind(advanced, "Debug logging", false,
                new ConfigDescription("Writes Fem Reshape's progress, timings and checks to the BepInEx log, for reporting a " +
                                      "problem. Warnings and errors are written either way.", null,
                    new ConfigurationManagerAttributes { Order = 1 }));
            DisableCcc = Config.Bind(advanced, "Disable CCC (test)", false,
                new ConfigDescription("For testing: Fem Reshape acts as though Complicated Characters Core is not installed. It " +
                                      "makes no calls to it, and the RESHAPE page shows no CCC pages or switches. CCC 1.0.9 or later " +
                                      "also switches itself off. Does nothing without CCC.", null,
                    new ConfigurationManagerAttributes { Order = 0 }));
            DisableCcc.SettingChanged += (s, e) =>
            {
                CccSupport.SendMasterOff();
                if (!CccSupport.Hidden)
                {
                    CccSupport.SendGearReshape();
                }
                PageTabs.Touch();
                Reshaper.Rescan();
                GearFit.SettingsChanged();
                // An open RESHAPE page is made again now, with or without CCC's pages.
                ReshapePage.RemakeShown();
            };
            ClearCacheButton = Config.Bind(advanced, "Clear cache", false,
                new ConfigDescription("Deletes every cached result and reshapes everything again from scratch. " +
                                      "Outfits show unreshaped for a moment while they are rebuilt.", null,
                    new ConfigurationManagerAttributes { Order = 3, HideDefaultButton = true, CustomDrawer = DrawClearCache }));

            Intensity.SettingChanged += (s, e) => Reshaper.ApplyWeights();
            ReshapeHeads.SettingChanged += (s, e) => Reshaper.ScheduleRebuild(false);
            foreach (var group in ReshapeGroups)
            {
                group.SettingChanged += (s, e) => Reshaper.ScheduleRebuild(false);
            }
            BodyPreset.SettingChanged += (s, e) => ApplyPreset();
            ShapeVariation.SettingChanged += (s, e) => Reshaper.ApplyWeights();
            BotIntensity.SettingChanged += (s, e) => Reshaper.ApplyWeights();
            BotBustMin.SettingChanged += (s, e) => Reshaper.ApplyWeights();
            BotBustMax.SettingChanged += (s, e) => Reshaper.ApplyWeights();
            ExcludedOutfits.SettingChanged += (s, e) =>
            {
                ParseExcluded();
                Reshaper.ScheduleRebuild(false);
            };
            Unlocked.SettingChanged += (s, e) =>
            {
                ClampSliders();
                Reshaper.ApplyWeights();
            };
            foreach (var slider in RegionSliders)
            {
                slider.SettingChanged += (s, e) =>
                {
                    if (!_applyingPreset && BodyPreset.Value != Preset.Custom)
                    {
                        BodyPreset.Value = Preset.Custom;
                    }
                    ClampSliders();
                    Reshaper.ApplyWeights();
                };
            }
            foreach (var slider in LookSliders)
            {
                slider.SettingChanged += (s, e) => Reshaper.ApplyWeights();
            }
            ReshapeBody.SettingChanged += (s, e) =>
            {
                Reshaper.ScheduleRebuild(false);
                Prewarmer.Request("a settings change");
                GearFit.SettingsChanged();
            };
            ReshapeGear.SettingChanged += (s, e) =>
            {
                CccSupport.SendGearReshape();
                Reshaper.ScheduleRebuild(false);
                Prewarmer.Request("a settings change");
                GearFit.SettingsChanged();
                FemApi.RaiseSettingsChanged();
            };
            ReshapeModdedGear.SettingChanged += (s, e) =>
            {
                Reshaper.ScheduleRebuild(false);
                Prewarmer.Request("a settings change");
                GearFit.SettingsChanged();
                FemApi.RaiseSettingsChanged();
            };
            FitGear.SettingChanged += (s, e) =>
            {
                Reshaper.ScheduleRebuild(false);
                Prewarmer.Request("a settings change");
            };
            Prewarm.SettingChanged += (s, e) => Prewarmer.Request("a settings change");
            GearFitStrength.SettingChanged += (s, e) => Reshaper.ApplyWeights();
            BustUnderArmor.SettingChanged += (s, e) => Reshaper.ApplyWeights();
            BustUnderRig.SettingChanged += (s, e) => Reshaper.ApplyWeights();
            GearBustRoom.SettingChanged += (s, e) => Reshaper.ApplyWeights();
            HipsUnderRig.SettingChanged += (s, e) => Reshaper.ApplyWeights();
            FitHeadToHeadgear.SettingChanged += (s, e) => GearFit.SettingsChanged();
            FitHeadToFaceGear.SettingChanged += (s, e) => GearFit.SettingsChanged();
            FitBodyToGear.SettingChanged += (s, e) => GearFit.SettingsChanged();
            FitHeadgearToHead.SettingChanged += (s, e) => GearFit.SettingsChanged();
            FitFaceGearToHead.SettingChanged += (s, e) => GearFit.SettingsChanged();
            FitGearMost.SettingChanged += (s, e) => GearFit.SettingsChanged();
            FitHeadFirst.SettingChanged += (s, e) => GearFit.SettingsChanged();
            FitGap.SettingChanged += (s, e) => GearFit.SettingsChanged();
            FitGive.SettingChanged += (s, e) => GearFit.SettingsChanged();
            FitMost.SettingChanged += (s, e) => GearFit.SettingsChanged();
            FitHeadGap.SettingChanged += (s, e) => GearFit.SettingsChanged();
            FitHeadGive.SettingChanged += (s, e) => GearFit.SettingsChanged();
            FitHeadMost.SettingChanged += (s, e) => GearFit.SettingsChanged();
            FitGearToGear.SettingChanged += (s, e) => GearFit.SettingsChanged();
            FitLayerGap.SettingChanged += (s, e) => GearFit.SettingsChanged();
            FitLayerGive.SettingChanged += (s, e) => GearFit.SettingsChanged();
            FitLayerMost.SettingChanged += (s, e) => GearFit.SettingsChanged();
            BustPressArmor.SettingChanged += (s, e) => Reshaper.ApplyWeights();
            BustPressRig.SettingChanged += (s, e) => Reshaper.ApplyWeights();
            BustContain.SettingChanged += (s, e) => Reshaper.ApplyWeights();
            ClothLooseness.SettingChanged += (s, e) => ApplyLooseness();
            CleavageBridge.SettingChanged += (s, e) => Reshaper.ApplyWeights();
            BustHang.SettingChanged += (s, e) => Reshaper.ApplyWeights();
            JiggleUnderArmor.SettingChanged += (s, e) => Reshaper.ApplyWeights();
            JiggleUnderRig.SettingChanged += (s, e) => Reshaper.ApplyWeights();
            UseProfiles.SettingChanged += (s, e) => Reshaper.ApplyWeights();
            BareSkinOutfits.SettingChanged += (s, e) =>
            {
                ParseBareSkin();
                Reshaper.ApplyWeights();
            };
            UseSharedShapes.SettingChanged += (s, e) =>
            {
                Reshaper.ApplyWeights();
                Reshaper.Rescan();
            };
            // The Fika add-on sends your shape again when any of it changes.
            Config.SettingChanged += (s, e) => SharedShapes.NotifyLocalChanged();
            ParseExcluded();
            ParseBareSkin();
            ClampSliders();
            FalloffStart.SettingChanged += (s, e) => Reshaper.ScheduleRebuild(true);
            FalloffEnd.SettingChanged += (s, e) => Reshaper.ScheduleRebuild(true);
            RigidPartSize.SettingChanged += (s, e) => Reshaper.ScheduleRebuild(true);
            BustDetail.SettingChanged += (s, e) => Reshaper.ScheduleRebuild(true);
        }
    }
}
