using System.Linq;
using System.Reflection;
using EFT;
using HarmonyLib;
using SPTushonka.Reflection.Il2Cpp;
using SPTushonka.Reflection.Patching;

namespace FemReshapeEverything.Patches
{
    /// <summary>
    /// Tells the prewarmer when the game has finished loading bundles: the raid loading screen (bot outfits), menus,
    /// the hideout and bot spawns all load clothing and gear this way.
    /// </summary>
    internal static class BundleLoadPatch
    {
        public static void Enable()
        {
            if (Target() == null)
            {
                Plugin.Log.LogWarning("Bundle loading not found: prewarm only runs when the reshape is switched on");
                return;
            }
            new LoadPatch().Enable();
        }

        private static MethodBase Target()
        {
            // The overload that takes the pools themselves; the others end up in it.
            return AccessTools.GetDeclaredMethods(typeof(ObjectsFactory))
                .FirstOrDefault(m => m.Name == "LoadBundlesAndCreatePools" && !m.IsStatic && m.GetParameters().Length > 0
                                     && !m.GetParameters()[0].ParameterType.IsEnum);
        }

        private sealed class LoadPatch : ModulePatch
        {
            protected override MethodBase GetTargetMethod() => Target();

            [PatchPostfix]
            public static void Postfix(Il2CppSystem.Threading.Tasks.Task __result)
            {
                if (__result == null)
                {
                    Prewarmer.Request("loading");
                    return;
                }
                WaitThenPrewarm(__result);
            }

            private static async void WaitThenPrewarm(Il2CppSystem.Threading.Tasks.Task task)
            {
                try { await task.AsManaged(); }
                catch { }
                Prewarmer.Request("loading");
            }
        }
    }
}
