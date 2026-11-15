using System;
using System.Collections.Generic;
using System.IO;
using BepInEx.Configuration;
using Newtonsoft.Json;
using UnityEngine;

namespace FemReshapeEverything
{
    /// <summary>One outfit's own bust settings. Unset ones come from a profile lower down or from the main settings.</summary>
    internal sealed class GearProfile
    {
        public string Name;
        // How much of the bust is kept and how much it is pressed (%).
        public int? Kept, Press;
        // The bust shape sliders (0-100, 50 as made).
        public int? Lift, Spacing, Projection;
        // How much of the bust is kept inside the torso sides, how loose the clothing over it is (%).
        public int? Contain, Looseness;
        // How much of the jiggle is kept (%), and gear's room over the bust (%).
        public int? Jiggle, Room;

        public void Clear()
        {
            Kept = Press = Lift = Spacing = Projection = Contain = Looseness = Jiggle = Room = null;
        }

        /// <summary>Takes from another profile what this one has no value for yet.</summary>
        public void Under(GearProfile other)
        {
            Kept = Kept ?? other.Kept;
            Press = Press ?? other.Press;
            Lift = Lift ?? other.Lift;
            Spacing = Spacing ?? other.Spacing;
            Projection = Projection ?? other.Projection;
            Contain = Contain ?? other.Contain;
            Looseness = Looseness ?? other.Looseness;
            Jiggle = Jiggle ?? other.Jiggle;
            Room = Room ?? other.Room;
        }
    }

    /// <summary>
    /// Outfit profiles, by the item worn (body armor, chest rig) or the top's model, kept in a file next to the
    /// settings. Body armor counts first, then the rig, then the top, setting by setting.
    /// </summary>
    internal static class GearProfiles
    {
        internal sealed class Field
        {
            public string Name;
            public string Hint;
            public int Min, Max;
            public Func<GearProfile, int?> Get;
            public Action<GearProfile, int?> Set;
            public Func<Reshaper.Resolved, int> Shown;
        }

        internal static readonly Field[] Fields =
        {
            new Field { Name = "Bust kept (%)", Hint = "How much of the bust is kept, as if pressed flat.", Min = 0, Max = 100,
                        Get = p => p.Kept, Set = (p, v) => p.Kept = v, Shown = r => Mathf.RoundToInt(r.Kept * 100f) },
            new Field { Name = "Bust pressed (%)", Hint = "How much it presses the bust flatter, higher and together.", Min = 0, Max = 100,
                        Get = p => p.Press, Set = (p, v) => p.Press = v, Shown = r => Mathf.RoundToInt(r.Press * 100f) },
            new Field { Name = "Bust lift", Hint = "50 leaves the bust as it is; higher lifts it.", Min = 0, Max = 100,
                        Get = p => p.Lift, Set = (p, v) => p.Lift = v,
                        Shown = r => Mathf.RoundToInt(r.Sliders[Regions.Count + Regions.BustLift]) },
            new Field { Name = "Bust spacing", Hint = "50 leaves the bust as it is; lower brings the breasts together.", Min = 0, Max = 100,
                        Get = p => p.Spacing, Set = (p, v) => p.Spacing = v,
                        Shown = r => Mathf.RoundToInt(r.Sliders[Regions.Count + Regions.BustSpacing]) },
            new Field { Name = "Bust projection", Hint = "50 leaves the bust as it is; higher makes it stand out farther.", Min = 0, Max = 100,
                        Get = p => p.Projection, Set = (p, v) => p.Projection = v,
                        Shown = r => Mathf.RoundToInt(r.Sliders[Regions.Count + Regions.BustProjection]) },
            new Field { Name = "Kept inside the torso sides (%)", Hint = "How much of the bust's outward growth is taken back.", Min = 0, Max = 100,
                        Get = p => p.Contain, Set = (p, v) => p.Contain = v, Shown = r => Mathf.RoundToInt(r.Contain * 100f) },
            new Field { Name = "Clothing looseness (%)", Hint = "0 is skin-tight, 40 a fitted top, 60 a shirt, 100 a loose shirt.", Min = 0, Max = 100,
                        Get = p => p.Looseness, Set = (p, v) => p.Looseness = v, Shown = r => Mathf.RoundToInt(r.Hang * 100f) },
            new Field { Name = "Jiggle kept (%)", Hint = "How much of the bust's jiggle is kept.", Min = 0, Max = 100,
                        Get = p => p.Jiggle, Set = (p, v) => p.Jiggle = v, Shown = r => Mathf.RoundToInt(r.Jiggle * 100f) },
            new Field { Name = "Gear room over the bust (%)", Hint = "How far gear over the chest moves out with the bust.", Min = 50, Max = 200,
                        Get = p => p.Room, Set = (p, v) => p.Room = v, Shown = r => Mathf.RoundToInt(r.Room * 100f) },
        };

        internal static readonly string[] PartNames = { "Body armor", "Chest rig", "Top" };

        private static Dictionary<string, GearProfile> _profiles = new Dictionary<string, GearProfile>();
        private static string _path;
        private static float _saveAt = -1f;
        private static int _part;

        public static int Count => _profiles.Count;

        public static void Load(string configDir)
        {
            _path = Path.Combine(configDir, Plugin.PluginGuid + ".outfits.json");
            if (!File.Exists(_path))
            {
                return;
            }
            try
            {
                _profiles = JsonConvert.DeserializeObject<Dictionary<string, GearProfile>>(File.ReadAllText(_path))
                            ?? new Dictionary<string, GearProfile>();
                Plugin.Log.LogInfo($"Outfit profiles: {_profiles.Count}");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Could not read the outfit profiles ({_path}): {ex.Message}; a copy is kept as .bad");
                SavedSettings.KeepBad(_path);
            }
        }

        /// <summary>Main thread, each frame: saves changes once they stop coming.</summary>
        public static void Tick()
        {
            if (_saveAt < 0f || Time.realtimeSinceStartup < _saveAt)
            {
                return;
            }
            _saveAt = -1f;
            try
            {
                var text = JsonConvert.SerializeObject(_profiles, Formatting.Indented,
                    new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore });
                SavedSettings.WriteWhole(_path, text);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Could not save the outfit profiles ({_path}): {ex.Message}");
            }
        }

        /// <summary>A character's outfit profile, its body armor's over its rig's over its top's; false if none applies.</summary>
        public static bool Find(BodyInfo info, GearProfile into)
        {
            into.Clear();
            bool any = false;
            any |= Add(info.ArmorKey, into);
            any |= Add(info.RigKey, into);
            any |= Add(info.TopKey, into);
            return any;
        }

        private static bool Add(string key, GearProfile into)
        {
            if (key == null || !_profiles.TryGetValue(key, out var profile) || profile == null)
            {
                return false;
            }
            into.Under(profile);
            return true;
        }

        private static void Changed()
        {
            _saveAt = Time.realtimeSinceStartup + 1f;
            Reshaper.ApplyWeights();
            SharedShapes.NotifyLocalChanged();
        }

        /// <summary>
        /// What your character wears (body armor, chest rig, top): each one's profile key and name, null where nothing
        /// is worn, and the shape shown now. False until your character is loaded.
        /// </summary>
        public static bool Worn(out string[] keys, out string[] names, out Reshaper.Resolved shown)
        {
            shown = Reshaper.MyResolved(out var mine);
            return Worn(mine, out keys, out names);
        }

        /// <summary>The same for any character, such as the page's character in random preview gear.</summary>
        public static bool Worn(BodyInfo mine, out string[] keys, out string[] names)
        {
            if (mine == null)
            {
                keys = new string[3];
                names = new string[3];
                return false;
            }
            if (mine.ArmorItem != null && mine.ArmorName == null)
            {
                mine.ArmorName = GearReader.NameOf(mine.ArmorItem);
            }
            if (mine.RigItem != null && mine.RigName == null)
            {
                mine.RigName = GearReader.NameOf(mine.RigItem);
            }
            keys = new[] { mine.ArmorKey, mine.RigKey, mine.TopKey };
            names = new[] { mine.ArmorName, mine.RigName, mine.TopName };
            return true;
        }

        public static bool Has(string key) => key != null && _profiles.ContainsKey(key);

        /// <summary>All profiles as text, for the page's Undo.</summary>
        public static string State()
        {
            return JsonConvert.SerializeObject(_profiles, new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore });
        }

        /// <summary>Puts back profiles taken with State.</summary>
        public static void SetState(string state)
        {
            if (state == null || state == State())
            {
                return;
            }
            _profiles = JsonConvert.DeserializeObject<Dictionary<string, GearProfile>>(state) ?? new Dictionary<string, GearProfile>();
            Changed();
        }

        /// <summary>The outfit's own value for a setting, null when it has none.</summary>
        public static int? Value(string key, Field field)
        {
            return key != null && _profiles.TryGetValue(key, out var profile) && profile != null ? field.Get(profile) : null;
        }

        /// <summary>Gives the outfit its own value (null takes it back); a profile left with no values is removed.</summary>
        public static void SetValue(string key, string name, Field field, int? value)
        {
            if (key == null)
            {
                return;
            }
            if (!_profiles.TryGetValue(key, out var profile) || profile == null)
            {
                if (value == null)
                {
                    return;
                }
                profile = _profiles[key] = new GearProfile { Name = name };
            }
            field.Set(profile, value.HasValue ? Mathf.Clamp(value.Value, field.Min, field.Max) : (int?)null);
            if (Array.TrueForAll(Fields, f => f.Get(profile) == null))
            {
                _profiles.Remove(key);
            }
            Changed();
        }

        /// <summary>Removes the outfit's profile.</summary>
        public static void Remove(string key)
        {
            if (key != null && _profiles.Remove(key))
            {
                Changed();
            }
        }

        // ---- editor ----

        /// <summary>The settings window's editor for the profiles of what your character wears.</summary>
        public static void DrawEditor(ConfigEntryBase entry)
        {
            GUILayout.BeginVertical();
            try
            {
                Draw();
            }
            catch (Exception ex)
            {
                GUILayout.Label("Could not show the profiles: " + ex.Message);
            }
            GUILayout.Label($"{_profiles.Count} outfit profiles saved.");
            GUILayout.EndVertical();
        }

        private static void Draw()
        {
            if (!Worn(out var keys, out var names, out var shown))
            {
                GUILayout.Label("Your character is not loaded yet: open the character screen or start a raid.");
                return;
            }
            var labels = new string[3];
            for (int i = 0; i < 3; i++)
            {
                labels[i] = keys[i] == null ? PartNames[i] + ": none" : PartNames[i] + (_profiles.ContainsKey(keys[i]) ? " *" : "");
            }
            _part = GUILayout.Toolbar(_part, labels);
            string key = keys[_part];
            if (key == null)
            {
                GUILayout.Label($"No {PartNames[_part].ToLowerInvariant()} worn.");
                return;
            }
            GUILayout.Label(names[_part] ?? key);
            if (!_profiles.TryGetValue(key, out var profile) || profile == null)
            {
                if (GUILayout.Button("Make a profile for it"))
                {
                    _profiles[key] = new GearProfile { Name = names[_part] };
                    Changed();
                }
                return;
            }

            // A setting turned on starts at what is shown now, so nothing jumps.
            GUILayout.Label("Tick a setting to give this outfit its own value; the others come from what is under it.");
            foreach (var field in Fields)
            {
                int? value = field.Get(profile);
                GUILayout.BeginHorizontal();
                bool on = GUILayout.Toggle(value.HasValue, new GUIContent(field.Name, field.Hint), GUILayout.Width(230f));
                if (on != value.HasValue)
                {
                    value = on ? Mathf.Clamp(field.Shown(shown), field.Min, field.Max) : (int?)null;
                    field.Set(profile, value);
                    if (Array.TrueForAll(Fields, f => f.Get(profile) == null))
                    {
                        // Nothing of its own left: no profile, as when the page's sliders empty one.
                        _profiles.Remove(key);
                        Changed();
                        GUILayout.EndHorizontal();
                        return;
                    }
                    Changed();
                }
                if (value.HasValue)
                {
                    int set = Mathf.RoundToInt(GUILayout.HorizontalSlider(value.Value, field.Min, field.Max, GUILayout.ExpandWidth(true)));
                    GUILayout.Label(set.ToString(), GUILayout.Width(36f));
                    if (set != value.Value)
                    {
                        field.Set(profile, set);
                        Changed();
                    }
                }
                else
                {
                    GUILayout.Label(field.Shown(shown).ToString(), GUILayout.Width(36f));
                }
                GUILayout.EndHorizontal();
            }
            if (GUILayout.Button("Delete this profile"))
            {
                _profiles.Remove(key);
                Changed();
            }
        }
    }
}
