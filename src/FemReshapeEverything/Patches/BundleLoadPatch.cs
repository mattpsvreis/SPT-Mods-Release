using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using EFT;
using HarmonyLib;

namespace FemReshapeEverything.Patches
{
    /// <summary>
    /// Tells the prewarmer when the game has finished loading bundles: the raid loading screen (bot outfits), menus,
    /// the hideout and bot spawns all load clothing and gear this way.
    /// </summary>
    [HarmonyPatch]
    internal static class BundleLoadPatch
    {
        private static MethodBase Target()
        {
            // The overload that takes the pools themselves; the others end up in it.
            return AccessTools.GetDeclaredMethods(typeof(ObjectsFactory))
                .FirstOrDefault(m => m.Name == "LoadBundlesAndCreatePools" && !m.IsStatic && m.GetParameters().Length > 0
                                     && !m.GetParameters()[0].ParameterType.IsEnum);
        }

        private static bool Prepare()
        {
            if (Target() != null)
            {
                return true;
            }
            Plugin.Log.LogWarning("Bundle loading not found: prewarm only runs when the reshape is switched on");
            return false;
        }

        private static MethodBase TargetMethod()
        {
            return Target();
        }

        private static void Postfix(Task __result)
        {
            if (__result == null)
            {
                Prewarmer.Request("loading");
                return;
            }
            __result.ContinueWith(_ => Prewarmer.Request("loading"), TaskContinuationOptions.ExecuteSynchronously);
        }
    }
}
