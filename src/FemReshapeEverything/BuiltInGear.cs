using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;

namespace FemReshapeEverything
{
    /// <summary>
    /// Some heads have gear modeled into them, a helmet or goggles in the same mesh as the face. A list next to the config
    /// says which materials of which head are such gear: head mesh name to parts of material names. Listed parts keep their
    /// shape instead of giving way to gear, and are put away while a helmet or hat is worn. A head not listed is not touched.
    /// </summary>
    internal static class BuiltInGear
    {
        private static Dictionary<string, string[]> _parts;
        private static readonly HashSet<string> Logged = new HashSet<string>();

        private static string FilePath => Path.Combine(BepInEx.Paths.ConfigPath, Plugin.PluginGuid + ".builtingear.json");

        private static Dictionary<string, string[]> Parts => _parts ?? (_parts = Read());

        /// <summary>Which points of a head mesh are listed as gear; null if none are.</summary>
        internal static bool[] PointsOf(SkinnedMeshRenderer smr, string name, Mesh mesh)
        {
            var materials = smr.sharedMaterials;
            if (Logged.Add(name))
            {
                // Says what can go in the list.
                var names = new string[materials.Length];
                for (int m = 0; m < materials.Length; m++)
                {
                    names[m] = materials[m] != null ? materials[m].name : "none";
                }
                Plugin.Log.LogInfo($"Head {name} materials: {string.Join(", ", names)}");
            }
            if (!Parts.TryGetValue(name, out var listed) || listed == null)
            {
                return null;
            }
            bool[] points = null;
            for (int s = 0; s < mesh.subMeshCount && s < materials.Length; s++)
            {
                if (materials[s] == null || !Listed(materials[s].name, listed))
                {
                    continue;
                }
                points = points ?? new bool[mesh.vertexCount];
                foreach (int index in mesh.GetTriangles(s))
                {
                    points[index] = true;
                }
            }
            return points;
        }

        private static bool Listed(string material, string[] listed)
        {
            foreach (string part in listed)
            {
                if (!string.IsNullOrEmpty(part) && material.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static Dictionary<string, string[]> Read()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    return JsonConvert.DeserializeObject<Dictionary<string, string[]>>(File.ReadAllText(FilePath))
                           ?? new Dictionary<string, string[]>();
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Could not read the built-in gear list: {ex.Message}");
            }
            return new Dictionary<string, string[]>();
        }
    }
}
