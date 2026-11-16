using System;

namespace FemReshapeEverything
{
    /// <summary>
    /// What other mods may read or set of Fem Reshape, for Complicated Characters Core above all (it reads this by
    /// reflection, so neither mod needs the other). The gear switches are one setting for both mods: when Fem leaves an
    /// item's shape alone, CCC does too. Events are raised on the main thread.
    /// </summary>
    public static class FemApi
    {
        public const int ApiVersion = 1;

        /// <summary>Fem's master gear switch (GEAR tab, "Reshape gear").</summary>
        public static bool GearReshape
        {
            get => Plugin.ReshapeGear?.Value ?? true;
            set { if (Plugin.ReshapeGear != null) Plugin.ReshapeGear.Value = value; }
        }

        /// <summary>"Gear reshape modded gear": off, gear from mods keeps its own shape.</summary>
        public static bool ModdedGear
        {
            get => Plugin.ReshapeModdedGear?.Value ?? true;
            set { if (Plugin.ReshapeModdedGear != null) Plugin.ReshapeModdedGear.Value = value; }
        }

        /// <summary>Whether a worn item comes from a mod: a prefab path, a bundle file name or an object name.</summary>
        public static bool IsModded(string key) => ModBundles.IsModdedKey(key);

        /// <summary>Whether gear by this key may be shaped at all, by Fem or by CCC.</summary>
        public static bool ShapesGear(string key) => GearReshape && (ModdedGear || !IsModded(key));

        /// <summary>The reshape page's Pause button: while true, everything moving on the page's character holds still.</summary>
        public static bool PosePaused { get; private set; }

        public static event Action<bool> PauseChanged;

        /// <summary>Either gear switch changed.</summary>
        public static event Action SettingsChanged;

        internal static void SetPaused(bool paused)
        {
            if (paused == PosePaused)
            {
                return;
            }
            PosePaused = paused;
            Plugin.Log.LogInfo($"FemApi: pose {(paused ? "paused" : "resumed")} ({PauseChanged?.GetInvocationList().Length ?? 0} listening)");
            CccSupport.SetPaused(paused);
            try
            {
                PauseChanged?.Invoke(paused);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("FemApi.PauseChanged listener: " + ex.Message);
            }
        }

        internal static void RaiseSettingsChanged()
        {
            try
            {
                SettingsChanged?.Invoke();
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("FemApi.SettingsChanged listener: " + ex.Message);
            }
        }
    }
}
