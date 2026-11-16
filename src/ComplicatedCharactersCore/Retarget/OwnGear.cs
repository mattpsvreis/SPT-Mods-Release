// CCC 0.4.8: gear made for the character's own body. A port's gear is built in Blender around the port's own outfit as converted
// for EFT (her body posed on EFT's skeleton), so it fits her as she is drawn without the retarget. Under the retarget her joints
// stand where hers do, not where EFT's do, and gear moved onto them bends: Minhee's Tracker straps lost their shape and the
// Hourglass mask stood off her face, with gear reshape off too. Gear whose bundle comes from the same server mod as the clothes
// she wears is taken as built for her: each of its bones is carried by her joint at the place EFT's bone held on her at rest, so
// the gear moves as her body does. It is not scaled to her torso, placed by her placement file, fitted to her head's landmarks or
// conformed: it already has her shape. An item's own adjust still applies.
using System;
using System.Collections.Generic;
using System.IO;

namespace RetargetProto
{
    internal static class OwnGear
    {
        static Dictionary<string, string> _modOf;   // bundle stem -> the server mod folder it is in (the first found)

        static void Load()
        {
            if (_modOf != null) return;
            _modOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string game = BepInEx.Paths.GameRootPath;
            foreach (var root in new[] { Path.Combine(game, "SPT_Runtime", "user", "mods"), Path.Combine(game, "SPT", "user", "mods"), Path.Combine(game, "user", "mods") })
            {
                if (!Directory.Exists(root)) continue;
                string[] mods;
                try { mods = Directory.GetDirectories(root); } catch (Exception) { continue; }
                foreach (var mod in mods)
                {
                    string name = Path.GetFileName(mod);
                    string[] files;
                    try { files = Directory.GetFiles(mod, "*.bundle", SearchOption.AllDirectories); } catch (Exception) { continue; }
                    foreach (var f in files)
                    {
                        string stem = ComplicatedCharactersCore.CccApi.Stem(f);
                        if (stem.Length > 0 && !_modOf.ContainsKey(stem)) _modOf[stem] = name;
                    }
                }
            }
        }

        /// <summary>The server mod a bundle (a prefab path or stem) is in, or null.</summary>
        internal static string ModOf(string bundle)
        {
            try
            {
                Load();
                string stem = ComplicatedCharactersCore.CccApi.Stem(bundle);
                return stem.Length > 0 && _modOf.TryGetValue(stem, out var m) ? m : null;
            }
            catch (Exception) { return null; }
        }

        /// <summary>The server mod holding a character's clothes (the bundles named with its clothes name), or null.</summary>
        internal static string ModOfClothes(string clothes)
        {
            if (string.IsNullOrEmpty(clothes)) return null;
            try
            {
                Load();
                foreach (var kv in _modOf) if (kv.Key.StartsWith(clothes, StringComparison.OrdinalIgnoreCase)) return kv.Value;
            }
            catch (Exception) { }
            return null;
        }
    }
}
