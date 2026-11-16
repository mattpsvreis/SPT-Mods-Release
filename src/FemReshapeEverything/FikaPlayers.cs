using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;

namespace FemReshapeEverything
{
    /// <summary>What this PC does with one Fika player: reshape them or not, and with their own shape (Sync) or one set here.</summary>
    internal sealed class PlayerChoice
    {
        public string Name;
        public bool Off;
        // On: the shape they chose for themselves, when they share it. Off: Intensity and Sliders below.
        public bool Sync = true;
        public float Intensity = 1f;
        public float[] Sliders;
    }

    /// <summary>The choices for Fika players, by profile id, kept in a file next to the settings.</summary>
    internal static class FikaPlayers
    {
        private static Dictionary<string, PlayerChoice> _choices;

        private static string FilePath => Path.Combine(BepInEx.Paths.ConfigPath, Plugin.PluginGuid + ".players.json");

        private static Dictionary<string, PlayerChoice> Choices => _choices ?? (_choices = Read());

        /// <summary>Whether Fika is installed, so the RESHAPE page shows its FIKA tab.</summary>
        public static bool Installed => BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey(FikaAddon.FikaGuid);

        /// <summary>The choice made for a player, or null when none was (they are then treated as before).</summary>
        public static PlayerChoice Get(string profileId) =>
            profileId != null && Choices.TryGetValue(profileId, out var choice) ? Mended(choice) : null;

        /// <summary>The choice for a player, made on first use with this PC's own shape as the start of theirs.</summary>
        public static PlayerChoice For(string profileId, string name)
        {
            if (!Choices.TryGetValue(profileId, out var choice))
            {
                choice = Choices[profileId] = new PlayerChoice { Name = name, Intensity = Plugin.Intensity.Value };
            }
            if (name != null)
            {
                choice.Name = name;
            }
            return Mended(choice);
        }

        // A file from another version or edited by hand: what does not fit starts again from this PC's own shape.
        private static PlayerChoice Mended(PlayerChoice choice)
        {
            if (choice.Sliders == null || choice.Sliders.Length != Regions.SliderCount || choice.Sliders.Any(v => float.IsNaN(v) || float.IsInfinity(v)))
            {
                choice.Sliders = Enumerable.Range(0, Regions.SliderCount).Select(i => (float)Plugin.Slider(i)).ToArray();
            }
            if (float.IsNaN(choice.Intensity))
            {
                choice.Intensity = Plugin.Intensity.Value;
            }
            choice.Intensity = Mathf.Clamp(choice.Intensity, 0f, Plugin.MaxIntensity);
            return choice;
        }

        /// <summary>Every player known: those in this raid first, then the ones a choice was kept for.</summary>
        public static List<(string Id, string Name, bool Here)> Known()
        {
            var list = Reshaper.PlayersHere().Select(p => (p.Id, p.Name, true)).ToList();
            foreach (var kv in Choices)
            {
                if (list.All(p => p.Id != kv.Key))
                {
                    list.Add((kv.Key, kv.Value.Name ?? kv.Key, false));
                }
            }
            return list;
        }

        /// <summary>Saves the choices and shows them; a player switched on or off is looked at again.</summary>
        public static void Changed(bool switched)
        {
            try
            {
                SavedSettings.WriteWhole(FilePath, JsonConvert.SerializeObject(Choices, Formatting.Indented));
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Could not save the Fika player choices ({FilePath}): {ex.Message}");
            }
            if (switched)
            {
                Reshaper.ScheduleRebuild(false);
            }
            Reshaper.ApplyWeights();
        }

        private static Dictionary<string, PlayerChoice> Read()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var read = JsonConvert.DeserializeObject<Dictionary<string, PlayerChoice>>(File.ReadAllText(FilePath))
                               ?? new Dictionary<string, PlayerChoice>();
                    foreach (var id in read.Keys.Where(id => read[id] == null).ToList())
                    {
                        read.Remove(id);
                    }
                    return read;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Could not read the Fika player choices ({FilePath}): {ex.Message}");
                SavedSettings.KeepBad(FilePath);
            }
            return new Dictionary<string, PlayerChoice>();
        }
    }
}
