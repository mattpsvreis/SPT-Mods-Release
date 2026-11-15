using System;
using System.Collections.Generic;
using System.IO;

namespace FemReshapeEverything
{
    /// <summary>
    /// The bundle files the server's mods hold, read once, so worn gear can be told apart as a mod's or the game's own by
    /// the bundle its model comes from.
    /// </summary>
    internal static class ModBundles
    {
        // Each bundle path, and each bundle's file name, with the mod folder that holds it.
        private static Dictionary<string, string> _paths;
        private static Dictionary<string, string> _files;
        private static Dictionary<string, string> _stems;

        /// <summary>The mod folder whose bundle a key (as for IsModdedKey) names, or null for the game's own.</summary>
        public static string ModOfKey(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return null;
            }
            if (Paths().TryGetValue(key.Replace('\\', '/'), out var mod))
            {
                return mod;
            }
            return Stems().TryGetValue(Stem(key), out mod) ? mod : null;
        }

        /// <summary>
        /// The mod of a model by the start of its name: its name less trailing "_part"s, down to two parts, that one mod's
        /// bundle names begin with (mp_minhee_5_1_Upper -> mp_minhee_5_1, the start of mp_minhee_5_1_eft_top). Null if none
        /// or more than one mod has such bundles.
        /// </summary>
        public static string ModOfPrefix(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return null;
            }
            if (PrefixFound.TryGetValue(name, out var known))
            {
                return known;
            }
            return PrefixFound[name] = FindByPrefix(Stem(name));
        }

        private static readonly Dictionary<string, string> PrefixFound = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private static string FindByPrefix(string stem)
        {
            var parts = stem.Split('_');
            for (int n = parts.Length - 1; n >= 2; n--)
            {
                string prefix = string.Join("_", parts, 0, n) + "_";
                if (prefix.Length < 8)
                {
                    break;
                }
                string found = null;
                bool many = false;
                foreach (var kv in Stems())
                {
                    if (kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        if (found != null && !string.Equals(found, kv.Value, StringComparison.OrdinalIgnoreCase))
                        {
                            many = true;
                            break;
                        }
                        found = kv.Value;
                    }
                }
                if (many)
                {
                    return null;
                }
                if (found != null)
                {
                    return found;
                }
            }
            return null;
        }

        private static Dictionary<string, string> Stems()
        {
            if (_stems == null)
            {
                _stems = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in Paths())
                {
                    string stem = Stem(kv.Key);
                    if (!_stems.ContainsKey(stem))
                    {
                        _stems[stem] = kv.Value;
                    }
                }
            }
            return _stems;
        }

        /// <summary>
        /// The same for any key of an item: a prefab path, a bundle file name with or without its extension, or an object
        /// name ("Name(Clone)" too), matched on the bundle's file name.
        /// </summary>
        public static bool IsModdedKey(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return false;
            }
            if (IsModded(key))
            {
                return true;
            }
            return Stems().ContainsKey(Stem(key));
        }

        private static string Stem(string key)
        {
            string name = Path.GetFileName(key.Replace('\\', '/'));
            if (name.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase))
            {
                name = name.Substring(0, name.Length - 7);
            }
            int clone = name.IndexOf("(Clone)", StringComparison.Ordinal);
            return (clone >= 0 ? name.Substring(0, clone) : name).Trim();
        }

        /// <summary>Whether the bundle path (an item template's Prefab.path) is one of a server mod's bundles.</summary>
        public static bool IsModded(string prefabPath)
        {
            if (string.IsNullOrEmpty(prefabPath))
            {
                return false;
            }
            return Paths().ContainsKey(prefabPath.Replace('\\', '/'));
        }

        /// <summary>The file on disk of a mod's bundle, by the prefab path the game asks for; null for the game's own.</summary>
        public static string FileOf(string prefabPath)
        {
            if (string.IsNullOrEmpty(prefabPath))
            {
                return null;
            }
            Paths();
            return _files.TryGetValue(prefabPath.Replace('\\', '/'), out var file) ? file : null;
        }

        private static Dictionary<string, string> Paths()
        {
            if (_paths != null)
            {
                return _paths;
            }
            _paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            _files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string mods = null;
                foreach (var server in new[] { "SPT_Runtime", "SPT", "" })
                {
                    var dir = Path.Combine(BepInEx.Paths.GameRootPath, server, "user", "mods");
                    if (Directory.Exists(dir))
                    {
                        mods = dir;
                        break;
                    }
                }
                if (mods == null)
                {
                    return _paths;
                }
                foreach (var mod in Directory.GetDirectories(mods))
                {
                    var bundles = Path.Combine(mod, "bundles");
                    if (!Directory.Exists(bundles))
                    {
                        continue;
                    }
                    foreach (var f in Directory.EnumerateFiles(bundles, "*.bundle", SearchOption.AllDirectories))
                    {
                        string key = f.Substring(bundles.Length + 1).Replace('\\', '/');
                        if (!_paths.ContainsKey(key))
                        {
                            _paths[key] = Path.GetFileName(mod);
                            _files[key] = f;
                        }
                    }
                }
                Plugin.Log.LogInfo($"Mod bundles: {_paths.Count} found");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Mod bundles not read: {ex.Message}");
            }
            return _paths;
        }
    }
}
