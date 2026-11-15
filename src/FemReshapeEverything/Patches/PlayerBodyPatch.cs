using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EFT;
using HarmonyLib;

namespace FemReshapeEverything.Patches
{
    /// <summary>Tells the reshaper about a body as soon as it is set up or changes clothes or gear.</summary>
    [HarmonyPatch]
    internal static class PlayerBodyPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            return AccessTools.GetDeclaredMethods(typeof(PlayerBody))
                .Where(m => !m.IsStatic && (m.Name == "Init" || m.Name == "SetSkin" || m.Name == "SetWatches" || m.Name == "OnSlotViewChanged"))
                .Cast<MethodBase>();
        }

        private static void Postfix(PlayerBody __instance)
        {
            Reshaper.Touch(__instance);
        }
    }
}
