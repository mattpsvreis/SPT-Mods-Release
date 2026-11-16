// Physics module of Complicated Characters Core (moved from the Character Physics plugin 0.2.11 in CCC 0.2.0).
// Outfit guard (0.1.5): a worn outfit or head the game no longer knows (its mod removed, or rebuilt under a new ID)
// stops the hideout and raid loading screens for good.
// Profile.GetAllPrefabPaths (SPT 4.1 Assembly-CSharp) asks CustomizationSolver.GetBundle for each worn part, which
// returns null for an unknown ID; Pools.ConvertResourceInfo then throws on that null key and the load never ends
// (the Blackwell gear split). The postfix drops null and empty keys and logs the profile's worn parts, so
// the screen loads and the log names the ID to change. The unknown part itself is still missing on the character.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using CharacterPhysics;

namespace ComplicatedCharactersCore.Physics
{
    static class OutfitGuard
    {
        static Type _keyType;
        static FieldInfo _path, _customization;
        static readonly HashSet<string> _logged = new HashSet<string>();

        public static void Patch(HarmonyLib.Harmony h)
        {
            var profile = PhysicsPlugin.AccessType("EFT.Profile") ?? throw new Exception("EFT.Profile not found");
            _keyType = PhysicsPlugin.AccessType("EFT.ResourceKey") ?? throw new Exception("EFT.ResourceKey not found");
            _path = _keyType.GetField("path") ?? throw new Exception("ResourceKey.path not found");
            _customization = profile.GetField("Customization");
            var m = profile.GetMethod("GetAllPrefabPaths", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(bool) }, null)
                    ?? throw new Exception("Profile.GetAllPrefabPaths(bool) not found");
            h.Patch(m, postfix: new HarmonyLib.HarmonyMethod(typeof(OutfitGuard).GetMethod(nameof(Postfix), BindingFlags.Static | BindingFlags.NonPublic)));
        }

        static void Postfix(object __instance, ref object __result)
        {
            try
            {
                if (CccApi.MasterOff || !(__result is IEnumerable all)) return;   // CCC 1.0.9: standing aside
                var kept = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(_keyType));
                int dropped = 0;
                foreach (var k in all)
                {
                    if (k == null || string.IsNullOrEmpty(_path.GetValue(k) as string)) { dropped++; continue; }
                    kept.Add(k);
                }
                __result = kept;
                if (dropped == 0) return;
                var worn = new List<string>();
                if (_customization?.GetValue(__instance) is IEnumerable parts)
                    foreach (var p in parts) worn.Add(p?.ToString());
                string line = string.Join(", ", worn);
                if (_logged.Add(line))
                    PhysicsPlugin.Log.LogWarning($"{dropped} worn outfit/head part(s) have no bundle (an ID no installed mod provides) - left out so loading goes on. " +
                                                 $"Worn parts: {line}. Wear a different outfit or head to clear it.");
            }
            catch (Exception e) { PhysicsPlugin.Log.LogError("outfit guard: " + e); }
        }
    }
}
