using BepInEx.Configuration;
using BepInEx.Logging;

namespace FemReshapeEverything
{
    /// <summary>
    /// The mod's log. Warnings and errors always go to the BepInEx log; info and debug lines (timings, probes, the RESHAPE
    /// page's view tracking) only while "Debug logging" is on.
    /// </summary>
    internal sealed class FemLog
    {
        private readonly ManualLogSource _source;

        /// <summary>Set once the config is bound; until then only warnings and errors are written.</summary>
        internal static ConfigEntry<bool> Debug;

        internal FemLog(ManualLogSource source)
        {
            _source = source;
        }

        internal static bool On => Debug != null && Debug.Value;

        internal void LogInfo(object data)
        {
            if (On)
            {
                _source.LogInfo(data);
            }
        }

        internal void LogDebug(object data)
        {
            if (On)
            {
                _source.LogDebug(data);
            }
        }

        internal void LogWarning(object data) => _source.LogWarning(data);

        internal void LogError(object data) => _source.LogError(data);
    }
}
