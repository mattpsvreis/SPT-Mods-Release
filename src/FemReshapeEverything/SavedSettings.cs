using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace FemReshapeEverything
{
    /// <summary>The RESHAPE page's settings as they were at one time: a preset the player saved, or a backup.</summary>
    internal sealed class SavedSettings
    {
        public string Name;
        public DateTime Time;
        // Each setting by "section/key", as BepInEx writes it.
        public Dictionary<string, string> Values = new Dictionary<string, string>();
        // The outfit profiles too (backups only).
        public string Profiles;

        public bool Same(Dictionary<string, string> values, string profiles) =>
            Profiles == profiles && Values.Count == values.Count && Values.All(kv => values.TryGetValue(kv.Key, out var v) && v == kv.Value);

        private const int BackupsKept = 10;
        private static List<SavedSettings> _presets, _backups;

        private static string PresetsPath => Path.Combine(BepInEx.Paths.ConfigPath, Plugin.PluginGuid + ".presets.json");
        private static string BackupsPath => Path.Combine(BepInEx.Paths.ConfigPath, Plugin.PluginGuid + ".backups.json");

        /// <summary>The saved presets, by name.</summary>
        public static List<SavedSettings> Presets => _presets ?? (_presets = Read(PresetsPath, "presets"));

        /// <summary>The backups, newest first.</summary>
        public static List<SavedSettings> Backups => _backups ?? (_backups = Read(BackupsPath, "backups"));

        /// <summary>Saves the settings under a name, over a preset of that name if there is one.</summary>
        public static void SavePreset(string name, Dictionary<string, string> values)
        {
            var presets = Presets;
            presets.RemoveAll(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            presets.Add(new SavedSettings { Name = name, Time = DateTime.Now, Values = values });
            presets.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            Write(PresetsPath, presets, "presets");
        }

        public static bool RenamePreset(SavedSettings preset, string name)
        {
            if (Presets.Any(p => p != preset && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
            preset.Name = name;
            Presets.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            Write(PresetsPath, Presets, "presets");
            return true;
        }

        public static void DeletePreset(SavedSettings preset)
        {
            Presets.Remove(preset);
            Write(PresetsPath, Presets, "presets");
        }

        /// <summary>Keeps the settings as the newest backup, unless they are the same as it; the oldest past ten go.</summary>
        public static bool Backup(Dictionary<string, string> values, string profiles)
        {
            var backups = Backups;
            if (backups.Count > 0 && backups[0].Same(values, profiles))
            {
                return false;
            }
            backups.Insert(0, new SavedSettings { Time = DateTime.Now, Values = values, Profiles = profiles });
            if (backups.Count > BackupsKept)
            {
                backups.RemoveRange(BackupsKept, backups.Count - BackupsKept);
            }
            Write(BackupsPath, backups, "backups");
            return true;
        }

        private static List<SavedSettings> Read(string path, string what)
        {
            try
            {
                if (File.Exists(path))
                {
                    return JsonConvert.DeserializeObject<List<SavedSettings>>(File.ReadAllText(path))?.Where(s => s?.Values != null).ToList()
                           ?? new List<SavedSettings>();
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Could not read the {what} ({path}): {ex.Message}");
                KeepBad(path);
            }
            return new List<SavedSettings>();
        }

        /// <summary>Writes beside the file, then swaps it in, so a crash while saving leaves the old file whole.</summary>
        internal static void WriteWhole(string path, string text)
        {
            string next = path + ".new";
            File.WriteAllText(next, text);
            if (File.Exists(path))
            {
                File.Replace(next, path, null);
            }
            else
            {
                File.Move(next, path);
            }
        }

        /// <summary>A file that could not be read is kept under another name, as the next save would write over it.</summary>
        internal static void KeepBad(string path)
        {
            try
            {
                File.Copy(path, path + ".bad", true);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Could not keep a copy of {path}: {ex.Message}");
            }
        }

        private static void Write(string path, List<SavedSettings> list, string what)
        {
            try
            {
                WriteWhole(path, JsonConvert.SerializeObject(list, Formatting.Indented,
                    new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore }));
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Could not save the {what} ({path}): {ex.Message}");
            }
        }
    }
}
