// Complicated Characters Core (CCC): one client plugin for the systems that bring ported characters to life.
// Each system is a module with its own settings section: Head Tracking, Physics (0.2.0) and Faces (0.4.0); Retarget (0.3.0)
// keeps its own plugin class in this DLL (Retarget/Plugin.cs) so other mods find it as before. Every module layers on top of the others: it adds to the pose that is there, and puts
// back what it changed when it stops.
using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using UnityEngine;

namespace ComplicatedCharactersCore
{
    [BepInPlugin(Guid, PluginName, Version)]   // no '_' in the GUID: an '_' in any SPT mod GUID stops all mods loading
    [BepInDependency("com.sptushonka.core", ">=5.0.0")]
    public class CccPlugin : BasePlugin
    {
        public const string Guid = "com.trappuss.complicatedcharacterscore";
        public const string PluginName = "TRAPPUSS-ComplicatedCharactersCore"; // Forge rule: "Username-ModName"
        public const string Version = "3.0.0";

        internal static CccPlugin Instance;
        internal static CccHost Host;

        internal static CccHost EnsureHost(BasePlugin plugin)
        {
            if (Host != null) return Host;
            Host = plugin.AddComponent<CccHost>();
            return Host;
        }
        internal new static CccLog Log;
        internal static ConfigFile Cfg;
        internal static readonly List<CccModule> Modules = new List<CccModule>();

        public override void Load()
        {
            Instance = this;
            Log = new CccLog(base.Log);
            Cfg = Config;
            try { CccLog.Bind(Config); }
            catch (Exception e) { Log.LogError("debug logging setting not bound: " + e); }
            try { CccTab.Bind(Config); }
            catch (Exception e) { Log.LogError("tab settings not bound: " + e); }
            try { Detail.Bind(Config); }
            catch (Exception e) { Log.LogError("performance settings not bound: " + e); }
            Modules.Add(new HeadTracking.HeadTrackingModule());
            Modules.Add(new Physics.PhysicsModule());
            Modules.Add(new Faces.FacesModule());
            foreach (var m in Modules)
            {
                try { m.Bind(Config); }
                catch (Exception e) { Log.LogError($"{m.Title}: settings not bound, module off: {e}"); m.Broken = true; }
            }
            Log.LogAlways($"{PluginName} v{Version} loaded: {string.Join(", ", Modules.ConvertAll(m => m.Title + (m.Broken ? " (off)" : "")))}");
            try { Il2CppInjection.RegisterAll(typeof(CccPlugin).Assembly, base.Log); }
            catch (Exception e) { Log.LogError("IL2CPP types not registered: " + e); }
            Host = EnsureHost(this);
        }

        readonly Dictionary<string, int> _tickErrors = new Dictionary<string, int>();   // CCC 1.0.8: each shared tick counts its own
        readonly HashSet<string> _tickBroken = new HashSet<string>();

        void StartModules()
        {
            try { Bodies.Start(); }
            catch (Exception e) { Log.LogError("bodies not followed: " + e); }
            try { BundleScan.Start(); }
            catch (Exception e) { Log.LogError("bundle scan not started: " + e); }
            // the CCC tab first, so a module that would add a tab of its own puts its rows on a CCC sub-page instead
            try { CccTab.Hook(); }
            catch (Exception e) { Log.LogError("CCC tab not added: " + e); }
            foreach (var m in Modules)
            {
                if (m.Broken) continue;
                try { m.Start(Host); }
                catch (Exception e) { Log.LogError($"{m.Title}: not started: {e}"); m.Broken = true; }
            }
        }

        internal void DrawGui()
        {
            foreach (var m in Modules)
            {
                if (m.Broken) continue;
                try { m.OnGUI(); }
                catch (Exception e) { Log.LogError($"{m.Title} menu: {e}"); m.Errors++; if (m.Errors > 20) { m.Broken = true; Log.LogError($"{m.Title}: switched off after 20 errors"); } }
            }
        }

        void SharedTick(string what, Action tick)
        {
            if (_tickBroken.Contains(what)) return;
            try { tick(); }
            catch (Exception e)
            {
                Log.LogError($"{what}: {e}");
                _tickErrors.TryGetValue(what, out int n);
                _tickErrors[what] = ++n;
                if (n > 20) { _tickBroken.Add(what); Log.LogError($"{what}: stopped after 20 errors"); }
            }
        }

        bool _started;

        internal void Tick()
        {
            if (!_started)
            {
                _started = true;
                StartModules();
            }
            // CCC 1.0.8: each on its own, and each stops on its own after 20 errors: one that threw skipped the others behind it each frame
            SharedTick("bodies", Bodies.Tick);
            SharedTick("detail", Detail.Tick);
            SharedTick("api", CccApi.Tick);
            foreach (var m in Modules)
            {
                if (m.Broken) continue;
                try { m.Update(); }
                catch (Exception e) { Log.LogError($"{m.Title}: {e}"); m.Errors++; if (m.Errors > 20) { m.Broken = true; Log.LogError($"{m.Title}: switched off after 20 errors"); } }
            }
        }
    }

    /// <summary>One system inside CCC: its own settings section, started once, ticked each frame.</summary>
    public abstract class CccModule
    {
        public abstract string Id { get; }
        public abstract string Title { get; }
        public bool Broken;
        public int Errors;
        public abstract void Bind(ConfigFile cfg);
        public virtual void Start(MonoBehaviour host) { }
        public virtual void Update() { }
        public virtual void OnGUI() { }
    }
}
