using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EFT;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace FemReshapeEverything.Patches
{
    /// <summary>Tells the reshaper about a body as soon as it is set up or changes clothes or gear.</summary>
    internal static class PlayerBodyPatch
    {
        public static void Enable()
        {
            foreach (var method in AccessTools.GetDeclaredMethods(typeof(PlayerBody))
                         .Where(m => !m.IsStatic && (m.Name == "Init" || m.Name == "SetSkin" || m.Name == "SetWatches" || m.Name == "OnSlotViewChanged")))
            {
                new BodyMethodPatch(method).Enable();
            }
        }

        private sealed class BodyMethodPatch : ModulePatch
        {
            private readonly MethodBase _method;
            public BodyMethodPatch(MethodBase method) { _method = method; }
            protected override MethodBase GetTargetMethod() => _method;

            [PatchPostfix]
            public static void Postfix(PlayerBody __instance)
            {
                Reshaper.Touch(__instance);
            }
        }
    }
}
