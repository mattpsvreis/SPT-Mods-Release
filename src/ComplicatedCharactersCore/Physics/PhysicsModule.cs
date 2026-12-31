// Physics: the universal physics bones: swings the dangle bones of characters, worn gear, weapons and their parts.
// The data comes from the prefab: EFT Tools (1.34.0) writes a physics object (Physics_Bones, COD_Physics before 1.58.0) under
// every renderer whose mesh has physics bones (see unity/EFTAutoPrefabber/EFTPhysicsBones.cs). Those bone slots are
// skinned to their EFT bone, so without this module, or with it switched off, the character looks exactly as before.
// A Harmony postfix on Diz.Skinning.Skin.ApplySkin (the game fills the renderer's bones there) builds the bones under
// the skeleton and points the physics slots at them; Skin.Unskin and a destroyed skin let go of them again.
// Objects not skinned to a character (PhysicsHost.cs) are found when the game's pools hand them out.
// Also guards the loading screens against a worn outfit or head the game no longer knows (OutfitGuard.cs).
//
// Moved from the Character Physics plugin (com.sptcharacter.physics) 0.2.8 in CCC 0.2.0:
// - while that plugin is installed this module stays off, so a game never swings the bones twice;
// - on its first start it copies the old plugin's settings once (Migrate); the old cfg file is left alone;
// - Shared/PhysicsSim.cs and Shared/PhysicsData.cs are the one source; the Unity tools' copy is taken from them;
// - the rig still runs at late-update order 32000, after Head Tracking (30800), Faces and Retarget (31000).
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using BepInEx.Configuration;
using CharacterPhysics;
using UnityEngine;

namespace ComplicatedCharactersCore.Physics
{
    /// <summary>The module's settings and the game hooks, under the old plugin's name so the moved files read as before.</summary>
    internal static class PhysicsPlugin
    {
        public const string OldGuid = "com.sptcharacter.physics";
        public const string HarmonyId = "com.trappuss.complicatedcharacterscore.physics";

        internal static readonly PhysicsLog Log = new PhysicsLog();
        internal static ConfigEntry<bool> On, Colliders, LogBuild, TestHost, HairFaceCovers, HairOutOfHead, Migrated;
        internal static ConfigEntry<float> Damping, Elasticity, Stiffness, Inertia, Gravity, DefaultCone, MaxDistance, HairHold;
        internal static ConfigEntry<string> HairMode;
        internal static readonly string[] HairModes = { "Swings", "Damped", "Still" };
        internal static Type SkinType;

        internal const string SSim = "Physics - Simulation", SGear = "Physics - Head gear", SDebug = "Physics - Debug";

        internal static PhysicsSim.Settings CurrentSettings() => new PhysicsSim.Settings
        {
            Damping = Damping.Value, Elasticity = Elasticity.Value, Stiffness = Stiffness.Value, Inertia = Inertia.Value,
            Gravity = Gravity.Value, Colliders = Colliders.Value,
        };

        static MemberInfo _skeleton, _smr, _bonesDict;

        internal static void Bind(ConfigFile c)
        {
            PhysicsData.Warn = m => Log.LogWarning(m);
            On = c.Bind(SSim, "Enabled", true, "Hair, cloth and other loose parts with physics swing as the character moves. Off: they hang still and follow the body.");
            Damping = c.Bind(SSim, "Damping", 0.15f, new ConfigDescription("How quickly a swing dies down. 0: never. 1: at once. Parts with values of their own are scaled by the same amount.", new AcceptableValueRange<float>(0f, 1f)));
            Elasticity = c.Bind(SSim, "Elasticity", 0.08f, new ConfigDescription("How strongly each part is pulled back to its rest pose. 0: no pull. Parts with values of their own are scaled by the same amount.", new AcceptableValueRange<float>(0f, 1f)));
            Stiffness = c.Bind(SSim, "Stiffness", 0.2f, new ConfigDescription("How well each part keeps its rest shape. 0: it may be pushed far. 1: it cannot be pushed from its rest pose at all. Parts with values of their own are scaled by the same amount.", new AcceptableValueRange<float>(0f, 1f)));
            Inertia = c.Bind(SSim, "Inertia", 0.6f, new ConfigDescription("How much of the character's own movement the parts simply follow. 1: no lag when walking. 0: they trail behind. Parts with values of their own are scaled by the same amount.", new AcceptableValueRange<float>(0f, 1f)));
            Gravity = c.Bind(SSim, "Gravity", 2.0f, new ConfigDescription("How strongly the parts are pulled down, in metres per second squared. Real gravity is 9.8; the default 2 keeps hair light. Parts with values of their own are scaled by the same amount.", new AcceptableValueRange<float>(0f, 20f)));
            DefaultCone = c.Bind(SSim, "Default swing limit", 25f, new ConfigDescription("How far, in degrees, a part may swing from its rest pose when its model sets no limit. Applies to characters set up after it is changed.", new AcceptableValueRange<float>(0f, 90f)));
            Colliders = c.Bind(SSim, "Body colliders", true, "Swinging parts are kept out of the body's collision shapes (thighs, hips, chest), so hair and cloth do not pass through the body.");
            MaxDistance = c.Bind(SSim, "Distance", 40f, new ConfigDescription("Beyond this many metres from the camera, the parts stop swinging and rest.", new AcceptableValueRange<float>(5f, 300f)));
            HairOutOfHead = c.Bind(SSim, "Keep hair out of the head", true, "Parts hanging from the head, mostly hair, swing out and to the sides but never further into the head than they hang at rest.");
            HairMode = c.Bind(SGear, "Hair under head gear", "Damped", new ConfigDescription(
                "What hair and other parts hanging from the head do while a helmet, hat or hood is worn. Swings: as without gear. " +
                "Damped: held towards their rest place by Hold when damped, so they stay under the gear. " +
                "Still: they follow the head.", new AcceptableValueList<string>(HairModes)));
            HairHold = c.Bind(SGear, "Hold when damped", 0.6f, new ConfigDescription("How firmly the hair is held to its rest place when Hair under head gear is Damped. 0: it swings freely. 1: it stays still.", new AcceptableValueRange<float>(0f, 1f)));
            HairFaceCovers = c.Bind(SGear, "Face covers count", true, "Balaclavas, masks and other face covers count as head gear for Hair under head gear.");
            LogBuild = c.Bind(SDebug, "Log each character", true, "Write a line to the log whenever physics bones are set up for a renderer.");
            TestHost = c.Bind(SDebug, "Test chain on weapons", false, "A test: hang a small cube on a chain under each weapon the game hands out, and log how far it swings.");
            Migrated = c.Bind(SDebug, "Migrated from " + OldGuid, false, "Set once the Character Physics plugin's settings have been copied here. Set it to false to copy them again at the next start.");
        }

        /// <summary>
        /// Copies the old plugin's settings once: its cfg file read as text ([Section] / key = value), each key to the entry of the
        /// same name in the matching section here. The old file is left where it is.
        /// </summary>
        internal static void Migrate(ConfigFile c)
        {
            if (Migrated.Value) return;
            string path = Path.Combine(BepInEx.Paths.ConfigPath, OldGuid + ".cfg");
            int n = 0;
            if (File.Exists(path))
            {
                var map = new Dictionary<string, string> { { "Simulation", SSim }, { "Head gear", SGear }, { "Debug", SDebug } };
                string section = null;
                foreach (var raw in File.ReadAllLines(path))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    if (line.StartsWith("[") && line.EndsWith("]")) { section = line.Substring(1, line.Length - 2).Trim(); continue; }
                    int eq = line.IndexOf('=');
                    if (eq <= 0 || section == null || !map.TryGetValue(section, out var to)) continue;
                    string key = line.Substring(0, eq).Trim(), value = line.Substring(eq + 1).Trim();
                    // CCC 1.0.8: the definition inside the try: an old key with a character BepInEx refuses threw out of the whole copy
                    try
                    {
                        var def = new ConfigDefinition(to, key);
                        if (!c.ContainsKey(def) || def.Key == Migrated.Definition.Key) continue;
                        c[def].SetSerializedValue(value); n++;
                    }
                    catch (Exception e) { Log.LogWarning($"setting {section} / {key} = {value} not copied: {e.Message}"); }
                }
                Log.LogInfo($"{n} setting(s) copied from {OldGuid}.cfg (that file is left as it is)");
            }
            else Log.LogInfo($"no {OldGuid}.cfg to copy settings from: defaults");
            Migrated.Value = true;
        }

        internal static void Patch()
        {
            var skin = AccessType("Diz.Skinning.Skin") ?? throw new Exception("Diz.Skinning.Skin not found");
            var skel = AccessType("Diz.Skinning.Skeleton") ?? throw new Exception("Diz.Skinning.Skeleton not found");
            const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            _skeleton = Il2CppCompat.FieldOrProperty(skin, "_skeleton", F) ?? throw new Exception("Skin._skeleton not found");
            _smr = Il2CppCompat.FieldOrProperty(skin, "_skinnedMeshRenderer", F) ?? throw new Exception("Skin._skinnedMeshRenderer not found");
            _bonesDict = Il2CppCompat.FieldOrProperty(skel, "Bones", F) ?? throw new Exception("Skeleton.Bones not found");
            var apply = skin.GetMethod("ApplySkin", F, null, Type.EmptyTypes, null) ?? throw new Exception("Skin.ApplySkin() not found");
            var unskin = skin.GetMethod("Unskin", F, null, Type.EmptyTypes, null);
            CccPatches.Postfix(apply, ApplyPostfix);
            if (unskin != null) CccPatches.Prefix(unskin, UnskinPrefix);
            SkinType = skin;
            try { PatchPools(); }
            catch (Exception e) { Log.LogWarning("weapons and rigid gear not active: " + e.Message); }
            try { OutfitGuard.Patch(); }
            catch (Exception e) { Log.LogWarning("outfit guard not active: " + e.Message); }
        }

        static void PatchPools()
        {
            var pool = AccessType("EFT.AssetsManager.AssetPoolObject") ?? throw new Exception("AssetPoolObject not found");
            const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var got = pool.GetMethod("OnGetFromPool", F, null, Type.EmptyTypes, null) ?? throw new Exception("OnGetFromPool() not found");
            var ret = pool.GetMethod("ReturnToPool", F, null, Type.EmptyTypes, null) ?? throw new Exception("ReturnToPool() not found");
            CccPatches.Postfix(got, GotPostfix);
            CccPatches.Prefix(ret, ReturnPrefix);
        }

        static readonly CccApi.Missed _missedSkins = new CccApi.Missed(), _missedPools = new CccApi.Missed();

        /// <summary>CCC 1.0.9: the master switch. Off: rigs and hosts rest by their own off path; on again: skins and pool objects
        /// handed out meanwhile get their physics.</summary>
        internal static void MasterSwitch(bool off)
        {
            if (off) return;
            _missedSkins.Replay(ApplyPostfix, "physics skin(s)");
            _missedPools.Replay(o => { if (o is Component pool && pool != null && pool.gameObject.activeInHierarchy) PhysicsHost.Got(pool); }, "physics pool object(s)");
        }

        static void GotPostfix(object __instance)
        {
            try
            {
                if (!(__instance is Component pool) || pool == null) return;
                if (CccApi.MasterOff) { _missedPools.Add(pool); return; }   // CCC 1.0.9: standing aside
                HostTest.Pool(pool);
                PhysicsHost.Got(pool);
            }
            catch (Exception e) { Log.LogError("pool object: " + e); }
        }

        static void ReturnPrefix(object __instance)
        {
            try { if (__instance is Component pool && pool != null) { _missedPools.Remove(pool); PhysicsHost.Returned(pool); } }
            catch (Exception e) { Log.LogError("pool object back: " + e); }
        }

        internal static Type AccessType(string name)
        {
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                var t = a.GetType(name, false);
                if (t != null) return t;
            }
            return null;
        }

        static void ApplyPostfix(object __instance)
        {
            try
            {
                var skin = __instance as Component;
                if (skin == null) return;
                if (CccApi.MasterOff) { _missedSkins.Add(skin); return; }   // CCC 1.0.9: standing aside, taken on when on again
                var tree = PhysicsData.FindTree(skin.transform);
                if (tree == null) return;
                var skeleton = Il2CppCompat.GetValue(_skeleton, __instance) as Component;
                var smr = Il2CppCompat.GetValue(_smr, __instance) as SkinnedMeshRenderer;
                var bones = CopyBones(Il2CppCompat.GetValue(_bonesDict, skeleton));
                if (skeleton == null || smr == null || bones == null) return;
                var rig = skeleton.GetComponent<PhysicsRig>() ?? skeleton.gameObject.AddComponent<PhysicsRig>();
                rig.Attach(skin, smr, tree, bones);
                CccApi.Learn(skin.transform, 'P');
            }
            catch (Exception e) { Log.LogError("ApplySkin: " + e); }
        }

        static void UnskinPrefix(object __instance)
        {
            try
            {
                var skin = __instance as Component;
                _missedSkins.Remove(skin);
                if (skin == null || PhysicsData.FindTree(skin.transform) == null) return;
                var skeleton = Il2CppCompat.GetValue(_skeleton, __instance) as Component;
                var rig = skeleton != null ? skeleton.GetComponent<PhysicsRig>() : null;
                if (rig != null) rig.Detach(skin);
            }
            catch (Exception e) { Log.LogError("Unskin: " + e); }
        }

        static Dictionary<string, Transform> CopyBones(object source)
        {
            if (source is Dictionary<string, Transform> managed) return managed;
            if (source is Il2CppSystem.Collections.Generic.Dictionary<string, Transform> il2cpp)
            {
                var copy = new Dictionary<string, Transform>();
                foreach (var pair in il2cpp) copy[pair.Key] = pair.Value;
                return copy;
            }
            return null;
        }
    }

    /// <summary>CCC's log, each line starting "Physics: ".</summary>
    internal sealed class PhysicsLog
    {
        public void LogInfo(object m) => CccPlugin.Log?.LogInfo("Physics: " + m);
        public void LogWarning(object m) => CccPlugin.Log?.LogWarning("Physics: " + m);
        public void LogError(object m) => CccPlugin.Log?.LogError("Physics: " + m);
    }

    public sealed class PhysicsModule : CccModule
    {
        public override string Id => "physics";
        public override string Title => "Physics";

        /// <summary>True until the CCC tab builds the Physics section itself (PhysicsTab.BuildSection); then set false before Start.</summary>
        internal static bool OwnTab = true;

        /// <summary>False while the old Character Physics plugin is installed: then that plugin swings the bones, not this module.</summary>
        internal static bool Active { get; private set; }

        ConfigFile _cfg;

        public override void Bind(ConfigFile cfg)
        {
            _cfg = cfg;
            PhysicsPlugin.Bind(cfg);
        }

        public override void Start(MonoBehaviour host)
        {
            // every plugin's Awake has run by now, so the old plugin is in PluginInfos if it is installed, and its Awake has patched
            // the game unless it failed (then neither copy would run)
            if (IL2CPPChainloader.Instance.Plugins.ContainsKey(PhysicsPlugin.OldGuid))
            {
                if (HarmonyLib.Harmony.HasAnyPatches(PhysicsPlugin.OldGuid))
                {
                    PhysicsPlugin.Log.LogInfo("the Character Physics plugin is installed, CCC's Physics module is off");
                    return;
                }
                PhysicsPlugin.Log.LogWarning("the Character Physics plugin is installed but did not start (no patches of its own): CCC's Physics module runs instead");
            }
            PhysicsPlugin.Migrate(_cfg);
            PhysicsPlugin.Patch();
            Active = true;
            if (OwnTab) PhysicsTab.Hook();
            PhysicsPlugin.Log.LogInfo("on");
        }
    }
}
