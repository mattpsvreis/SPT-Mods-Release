using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Unity.IL2CPP;
using BepInEx.Configuration;
using EFT;
using UnityEngine;

namespace FemReshapeEverything
{
    /// <summary>
    /// Retarged System, when installed: it puts another character's own meshes and skeleton over a body and binds the gear
    /// to copies of the body's bones, placed for her. Its API is reached by reflection only. A retargeted body is not
    /// reshaped (her meshes are not the game's); its gear is fitted to her meshes instead (GearFit), and the body is looked
    /// at again whenever the retarget changes it.
    /// </summary>
    internal static class RetargetCompat
    {
        internal const string Guid = "com.trappuss.retargetproto";
        private const string ApiType = "RetargetProto.RetargetApi";
        private const int KnownVersion = 1;

        private static bool _looked;
        private static Func<PlayerBody, bool> _isRetargeted;
        private static Func<PlayerBody, Renderer[]> _bodyRenderers;
        private static Func<PlayerBody, string, Transform> _herBone;
        private static Func<PlayerBody, int> _generation;
        private static Func<PlayerBody, string, Transform> _wornHeadBone;
        private static Func<PlayerBody, string> _gizmoSelected;

        /// <summary>Whether the retarget is installed with an API this version knows.</summary>
        public static bool Installed
        {
            get
            {
                if (CccSupport.Hidden)
                {
                    return false;
                }
                Find();
                return _isRetargeted != null;
            }
        }

        /// <summary>
        /// Whether she is drawn on this body now. With the retarget's "Retarget on" off it keeps its rig on the body but hides
        /// her and puts the gear back on the game's bones: the body shown is the game's (the outfit's own), so it is not
        /// retargeted here.
        /// </summary>
        public static bool IsRetargeted(PlayerBody body)
        {
            if (body == null || !Installed || !On())
            {
                return false;
            }
            try
            {
                return _isRetargeted(body);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Her meshes, drawn in place of the body's own (beside the body, not under it); empty when not retargeted.</summary>
        public static Renderer[] BodyRenderers(PlayerBody body) => body != null && Installed ? Safe(() => _bodyRenderers(body), null) ?? NoRenderers : NoRenderers;

        private static readonly Renderer[] NoRenderers = new Renderer[0];

        // A call into the retarget that throws (another version, a rig half taken down) answers as if it were not there,
        // so one character's trouble there does not stop the fit of every character after it.
        private static T Safe<T>(Func<T> call, T otherwise)
        {
            try
            {
                return call();
            }
            catch (Exception)
            {
                return otherwise;
            }
        }

        /// <summary>Her joint that stands in for an EFT bone, such as "Base HumanSpine3"; null where she has none.</summary>
        public static Transform HerBone(PlayerBody body, string eftBone) => body != null && Installed ? Safe(() => _herBone(body, eftBone), null) : null;

        /// <summary>
        /// The stand-in a worn head copy on her is skinned to for an EFT bone ("Base HumanHead"); null with no worn head, or
        /// with a retarget too old to say (then the stand-ins are known by their names).
        /// </summary>
        public static Transform WornHeadBone(PlayerBody body, string eftBone)
        {
            if (body == null || !Installed || _wornHeadBone == null)
            {
                return null;
            }
            try
            {
                return _wornHeadBone(body, eftBone);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Whether the retarget's gear gizmo holds a worn item on this body (the player is moving or scaling it): false with
        /// no gizmo, nothing taken, or a retarget too old to say.
        /// </summary>
        public static bool GizmoActive(PlayerBody body)
        {
            if (body == null || !Installed || _gizmoSelected == null)
            {
                return false;
            }
            try
            {
                return _gizmoSelected(body) != null;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Goes up whenever the retarget binds the body's gear afresh or changes its parts; -1 when not retargeted.</summary>
        public static int Generation(PlayerBody body) => body != null && Installed ? Safe(() => _generation(body), -1) : -1;

        /// <summary>The retarget's own settings in its "Shared" section.</summary>
        public static List<ConfigEntryBase> Shared()
        {
            if (!Installed || !IL2CPPChainloader.Instance.Plugins.TryGetValue(Guid, out var info) || info.Instance == null)
            {
                return new List<ConfigEntryBase>();
            }
            var config = (info.Instance as BepInEx.Unity.IL2CPP.BasePlugin)?.Config;
            if (config == null) return new List<ConfigEntryBase>();
            return config.Keys.Where(k => k.Section == "Shared").Select(k => config[k]).ToList();
        }


        private static MethodInfo _dressed;
        private static bool _dressedLooked;
        private static ConfigEntry<bool> _inMenus, _on;
        private static bool _inMenusLooked;
        private static readonly Dictionary<int, KeyValuePair<long, bool>> Takes = new Dictionary<int, KeyValuePair<long, bool>>();

        /// <summary>
        /// The retarget will put a character on this body: it wears a character's top and bottoms, and the retarget takes
        /// such bodies here (while its "Retarget on" is on: always in a raid, in the menus while its "In the menus" is on). Such a body is not reshaped,
        /// so the retarget never meets the reshape's copies when it attaches. Asked through the retarget's own clothes rule;
        /// false when that cannot be reached. Remembered per body until its clothes change.
        /// </summary>
        public static bool WillTake(PlayerBody body)
        {
            if (body == null || body.BodySkins == null || !Installed)
            {
                return false;
            }
            body.BodySkins.TryGetValue(EBodyModelPart.Body, out var topSkin);
            body.BodySkins.TryGetValue(EBodyModelPart.Feet, out var bottomSkin);
            var top = topSkin as Component;
            var bottom = bottomSkin as Component;
            long key = ((long)(top != null ? top.GetInstanceID() : 0) << 32) ^ (uint)(bottom != null ? bottom.GetInstanceID() : 0);
            int id = body.GetInstanceID();
            bool dressed;
            if (Takes.TryGetValue(id, out var seen) && seen.Key == key)
            {
                dressed = seen.Value;
            }
            else
            {
                dressed = Dressed(top, bottom);
                if (Takes.Count > 256)
                {
                    Takes.Clear();
                }
                Takes[id] = new KeyValuePair<long, bool>(key, dressed);
            }
            if (!dressed)
            {
                return false;
            }
            bool inRaid = Comfort.Common.Singleton<GameWorld>.Instantiated;
            if (!On())
            {
                return false;
            }
            return inRaid || _inMenus == null || _inMenus.Value;
        }

        /// <summary>The retarget's "Retarget on" (true when it has no such setting or is not installed).</summary>
        public static bool IsOn => !Installed || On();

        /// <summary>The retarget's "Retarget on" (true when it has no such setting).</summary>
        private static bool On()
        {
            if (!_inMenusLooked)
            {
                // Looked for once: a retarget without the settings is not searched again for every body.
                _inMenusLooked = true;
                var shared = Shared();
                _inMenus = shared.FirstOrDefault(e => e.Definition.Key == "In the menus") as ConfigEntry<bool>;
                _on = shared.FirstOrDefault(e => e.Definition.Key == "Retarget on") as ConfigEntry<bool>;
                if (_on != null)
                {
                    // Switched off, the retarget takes no one and shows no one: bodies in a character's clothes are reshaped
                    // like any other, and their gear is fitted to the body shown.
                    _on.SettingChanged += (s, e) => Reshaper.Rescan();
                }
                if (_inMenus != null)
                {
                    // "In the menus" decides whether the menu's characters are left to the retarget too.
                    _inMenus.SettingChanged += (s, e) => Reshaper.Rescan();
                }
            }
            return _on == null || _on.Value;
        }

        private static bool Dressed(Component top, Component bottom)
        {
            if (!_dressedLooked)
            {
                _dressedLooked = true;
                var plugin = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("RetargetProto.RetargetPlugin", false)).FirstOrDefault(t => t != null);
                _dressed = plugin?.GetMethod("Dressed", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static, null,
                    new[] { typeof(Component), typeof(Component), typeof(string).MakeByRefType(), typeof(string).MakeByRefType() }, null);
                Plugin.Log.LogInfo(_dressed != null
                    ? "Retarget: bodies in a character's clothes are left to it, not reshaped first"
                    : "Retarget: its clothes rule was not found; bodies it takes may be reshaped for a moment first");
            }
            if (_dressed == null)
            {
                return false;
            }
            try
            {
                return _dressed.Invoke(null, new object[] { top, bottom, null, null }) != null;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void Find()
        {
            if (_looked)
            {
                return;
            }
            _looked = true;
            if (!IL2CPPChainloader.Instance.Plugins.ContainsKey(Guid))
            {
                return;
            }
            try
            {
                var api = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(ApiType, false)).FirstOrDefault(t => t != null);
                if (api == null)
                {
                    Plugin.Log.LogWarning("Retarget is running without its API: retargeted bodies are reshaped as the game's");
                    return;
                }
                int version = (int)api.GetField("ApiVersion").GetValue(null);
                if (version != KnownVersion)
                {
                    Plugin.Log.LogWarning($"Retarget API version {version}, this version knows {KnownVersion}: retargeted bodies are reshaped as the game's");
                    return;
                }
                const BindingFlags flags = BindingFlags.Public | BindingFlags.Static;
                MethodInfo ForBody(string name) => api.GetMethod(name, flags, null, new[] { typeof(PlayerBody) }, null);
                _bodyRenderers = (Func<PlayerBody, Renderer[]>)Delegate.CreateDelegate(typeof(Func<PlayerBody, Renderer[]>), ForBody("BodyRenderers"));
                _generation = (Func<PlayerBody, int>)Delegate.CreateDelegate(typeof(Func<PlayerBody, int>), ForBody("Generation"));
                MethodInfo ForItem(string name) => api.GetMethod(name, flags, null, new[] { typeof(PlayerBody), typeof(string) }, null);
                _herBone = (Func<PlayerBody, string, Transform>)Delegate.CreateDelegate(typeof(Func<PlayerBody, string, Transform>), ForItem("HerBone"));
                // Newer retargets only: a missing call leaves it null.
                var worn = ForItem("WornHeadBone");
                if (worn != null && worn.ReturnType == typeof(Transform))
                {
                    _wornHeadBone = (Func<PlayerBody, string, Transform>)Delegate.CreateDelegate(typeof(Func<PlayerBody, string, Transform>), worn);
                }
                var gizmo = ForBody("GizmoSelected");
                if (gizmo != null && gizmo.ReturnType == typeof(string))
                {
                    _gizmoSelected = (Func<PlayerBody, string>)Delegate.CreateDelegate(typeof(Func<PlayerBody, string>), gizmo);
                }
                // Whatever the retarget changes on a body (she comes or goes, gear is bound afresh), look at the bodies again.
                var changed = api.GetEvent("Changed", flags);
                changed.AddEventHandler(null, new Action<PlayerBody>(_ => Reshaper.Rescan()));
                _isRetargeted = (Func<PlayerBody, bool>)Delegate.CreateDelegate(typeof(Func<PlayerBody, bool>), ForBody("IsRetargeted"));
                Plugin.Log.LogInfo("Retarget found: gear on retargeted bodies is fitted to her meshes");
            }
            catch (Exception ex)
            {
                _isRetargeted = null;
                Plugin.Log.LogError($"Could not hook into Retarget (a different version?): {ex}");
            }
        }
    }
}
