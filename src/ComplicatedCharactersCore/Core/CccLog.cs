// CCC's log: warnings and errors always; the info lines (what was set up, found, built or measured) only with Debug logging on.
using BepInEx.Configuration;
using BepInEx.Logging;

namespace ComplicatedCharactersCore
{
    public sealed class CccLog
    {
        static ConfigEntry<bool> _debug;

        /// <summary>Debug logging is on: the info lines are written. Off (the default) until CCC's config is read.</summary>
        public static bool On => _debug != null && _debug.Value;

        internal static void Bind(ConfigFile c) =>
            _debug = c.Bind("Debug", "Debug logging", false, "Write CCC's info lines to the log: each character, head, rig and page as it is set up, and the test aids' measurements. Warnings and errors are always written. Off by default.");

        readonly ManualLogSource _src;
        public CccLog(ManualLogSource src) { _src = src; }

        public void LogInfo(object m) { if (On) _src.LogInfo(m); }
        public void LogWarning(object m) => _src.LogWarning(m);
        public void LogError(object m) => _src.LogError(m);
        /// <summary>An info line written whatever Debug logging says (the one line saying CCC loaded).</summary>
        public void LogAlways(object m) => _src.LogInfo(m);
    }
}
