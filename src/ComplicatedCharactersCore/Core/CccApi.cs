// What CCC does for a worn item, for other mods' item lists (Fem Reshape's Catalogue tags its tiles with it).
// Letters: P physics, R retarget, F faces, H head tracking (the eyes follow the look); "CCC" when all four apply.
// R comes from the retarget's characters list, for clothes and heads (not gear: the retarget only places gear). P, F and H come
// from a read of the mod bundles on disk (BundleScan, no loading), and are also learnt when a system first takes an item on and
// kept in a file. TagsChanged fires when the bundle read is done and when a new letter is learnt.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace ComplicatedCharactersCore
{
    public static partial class CccApi
    {
        public const int ApiVersion = 1;
        public const string AllLetters = "PRFH";

        /// <summary>Fires on the main thread when a letter is learnt for some item; callers drop their cached answers.</summary>
        public static event Action TagsChanged;

        /// <summary>
        /// The letters for one key of an item: "P", "RF", "CCC" when all apply, "" when none or the key is not known.
        /// kind: "head", "gear" or "outfit" (also single uppers, hands and lowers); gear never gets R.
        /// key: a prefab path ("assets/.../name.bundle"), a bundle file name with or without extension, or an object name.
        /// A template id is not known to CCC and gives "".
        /// </summary>
        public static string Tags(string kind, string key)
        {
            try
            {
                if (_masterOff) return "";   // CCC 1.0.9: standing aside, CCC does nothing for any item
                string stem = Stem(key);
                if (stem.Length == 0) return "";
                Load();
                var set = new HashSet<char>();
                bool gear = string.Equals(kind, "gear", StringComparison.OrdinalIgnoreCase);
                if (!gear && RetargetProto.RetargetPlugin.WearsCharacter(stem)) set.Add('R');
                if (_learnt.TryGetValue(stem, out var got)) foreach (char c in got) set.Add(c);
                foreach (char c in BundleScan.Letters(stem)) set.Add(c);
                if (gear) set.Remove('R');
                if (set.Count == 0) return "";
                if (set.Count == AllLetters.Length) return "CCC";
                return new string(AllLetters.Where(set.Contains).ToArray());
            }
            catch (Exception e) { CccPlugin.Log?.LogWarning("CccApi.Tags: " + e.Message); return ""; }
        }

        // ------------------------------------------------------------------------------------------ learning

        static readonly Dictionary<string, string> _learnt = new Dictionary<string, string>(StringComparer.Ordinal);
        static bool _loaded, _dirty;
        static float _saveAt;

        /// <summary>A system took this item on: the names of the object and the parents it came in with get the letter.</summary>
        internal static void Learn(Transform item, char letter)
        {
            if (item == null) return;
            Load();
            bool added = false;
            var t = item;
            for (int up = 0; t != null && up < 3; up++, t = t.parent)
            {
                if (t.GetComponent<EFT.Player>() != null || t.GetComponent<EFT.PlayerBody>() != null) break;
                string stem = Stem(t.name);
                if (stem.Length == 0 || Generic.Contains(stem)) continue;
                _learnt.TryGetValue(stem, out var had);
                had = had ?? "";
                if (had.IndexOf(letter) >= 0) continue;
                _learnt[stem] = had + letter;
                added = true;
            }
            if (!added) return;
            _dirty = true;
            _saveAt = Time.unscaledTime + 5f;
            Changed();
        }

        internal static void Changed()
        {
            try { TagsChanged?.Invoke(); }
            catch (Exception e) { CccPlugin.Log?.LogWarning("CccApi.TagsChanged listener: " + e.Message); }
        }

        // object names inside many items (an item's mesh holder, its skeleton root): never an item of their own
        static readonly HashSet<string> Generic = new HashSet<string>
            { "mesh", "meshes", "model", "root", "root_joint", "armature", "skin", "lod0", "lod1", "lod2", "base humanoid" };

        /// <summary>Called each frame: writes learnt letters a few seconds after the last one, not on every one.</summary>
        internal static void Tick()
        {
            if (_dirty && Time.unscaledTime >= _saveAt) Save();
            BundleScan.Tick();
            FemLink();
        }

        internal static void Save()
        {
            if (!_dirty) return;
            _dirty = false;
            try
            {
                var lines = new List<string> { "# What CCC has taken on per item, learnt in game: <item name> = <letters>. Safe to delete." };
                lines.AddRange(_learnt.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + " = " + k.Value));
                File.WriteAllLines(FilePath, lines);
            }
            catch (Exception e) { CccPlugin.Log?.LogWarning("CccApi: learnt tags not saved: " + e.Message); }
        }

        static string FilePath => Path.Combine(BepInEx.Paths.ConfigPath, "com.trappuss.complicatedcharacterscore.tags.txt");

        static void Load()
        {
            if (_loaded) return;
            _loaded = true;
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (var raw in File.ReadAllLines(FilePath))
                {
                    if (raw.StartsWith("#")) continue;
                    int eq = raw.IndexOf('=');
                    if (eq < 1) continue;
                    string k = raw.Substring(0, eq).Trim(), v = new string(raw.Substring(eq + 1).Where(c => AllLetters.IndexOf(c) >= 0).Distinct().ToArray());
                    if (k.Length > 0 && v.Length > 0) _learnt[k] = v;
                }
            }
            catch (Exception e) { CccPlugin.Log?.LogWarning("CccApi: learnt tags not read: " + e.Message); }
        }

        /// <summary>"assets/x/Name.bundle", "Name.bundle", "Name(Clone)" and "name" all give "name".</summary>
        internal static string Stem(string key)
        {
            if (string.IsNullOrEmpty(key)) return "";
            string s = key.Trim().Replace('\\', '/');
            int slash = s.LastIndexOf('/');
            if (slash >= 0) s = s.Substring(slash + 1);
            if (s.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 7);
            else if (s.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 7);
            int clone = s.IndexOf("(Clone)", StringComparison.OrdinalIgnoreCase);
            if (clone >= 0) s = s.Substring(0, clone);
            return s.Trim().ToLowerInvariant();
        }
    }
}
