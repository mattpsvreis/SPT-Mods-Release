// Physics module of Complicated Characters Core (moved from the Character Physics plugin 0.2.11 in CCC 0.2.0).
// 0.2.8: Retarged System (com.trappuss.retargetproto) draws its own meshes on a retargeted body and sets the outfit's own
// renderers to shadows only, so none of them is ever seen by a camera and the rig rested its sim every frame (MW4 Minhee's
// physics stopped once retarget was on in the Reshape menu). The body now also counts as seen when one
// of Retarged's body renderers is.
// By reflection, no reference to its DLL: RetargetProto.RetargetApi, ApiVersion 1, BodyRenderers(PlayerBody) (empty when
// not retargeted), Generation(PlayerBody) (-1 when not), event Changed(PlayerBody).
// 0.2.9: SlotShown(PlayerBody, slot) when Retarged has it (0.10.26): a rigid helmet Retarged scales is drawn by a copy and
// its own renderers are off, so HeadGear asks Retarged whether the slot is drawn.
// In CCC: a RetargetApi class in CCC itself (once Retarget is a module here) is used first, with the same members and
// ApiVersion 1; else the Retarged System plugin's.
using System;
using System.Reflection;
using BepInEx.Unity.IL2CPP;
using UnityEngine;
using CharacterPhysics;

namespace ComplicatedCharactersCore.Physics
{
    static class RetargetCompat
    {
        const string Guid = "com.trappuss.retargetproto";
        static bool _looked;
        static MethodInfo _renderers, _generation, _slotShown;
        static bool _ownLooked;
        static Type _own;

        /// <summary>A RetargetApi class in this assembly (Retarget as a CCC module), or null; looked for once.</summary>
        static Type Own()
        {
            if (_ownLooked) return _own;
            _ownLooked = true;
            Type[] all;
            try { all = typeof(RetargetCompat).Assembly.GetTypes(); }
            catch (ReflectionTypeLoadException e) { all = e.Types; }
            foreach (var t in all)
                if (t != null && t.Name == "RetargetApi" && t.GetField("ApiVersion", BindingFlags.Public | BindingFlags.Static) != null) return _own = t;
            return null;
        }

        /// <summary>Goes up on every Changed event from Retarged: a rig refreshes its renderers when it moves.</summary>
        internal static int Stamp;

        internal static bool Ready()
        {
            if (_looked) return _renderers != null;
            var own = Own();
            BepInEx.PluginInfo info = null;
            if (own == null && (!IL2CPPChainloader.Instance.Plugins.TryGetValue(Guid, out info) || info.Instance == null)) return false;   // asked again later
            _looked = true;
            try
            {
                var api = own ?? info.Instance.GetType().Assembly.GetType("RetargetProto.RetargetApi");
                var ver = api?.GetField("ApiVersion", BindingFlags.Public | BindingFlags.Static);
                if (api == null || ver == null || (int)ver.GetValue(null) != 1)
                {
                    PhysicsPlugin.Log.LogWarning("Retarget found, but not its RetargetApi version 1: a retargeted body may rest its physics");
                    return false;
                }
                _renderers = api.GetMethod("BodyRenderers", BindingFlags.Public | BindingFlags.Static);
                _generation = api.GetMethod("Generation", BindingFlags.Public | BindingFlags.Static);
                _slotShown = api.GetMethod("SlotShown", BindingFlags.Public | BindingFlags.Static);
                var ev = api.GetEvent("Changed", BindingFlags.Public | BindingFlags.Static);
                if (ev != null)
                    ev.AddEventHandler(null, Delegate.CreateDelegate(ev.EventHandlerType, typeof(RetargetCompat).GetMethod(nameof(OnChanged), BindingFlags.NonPublic | BindingFlags.Static)));
                PhysicsPlugin.Log.LogInfo($"Retarget found{(own != null ? " in CCC" : "")}: its body meshes count as seen ({(_renderers != null ? "renderers" : "no renderers")}, {(ev != null ? "Changed" : "no Changed")}, " +
                                            $"{(_slotShown != null ? "SlotShown" : "no SlotShown: a helmet it draws by a copy reads as not worn")})");
            }
            catch (Exception e)
            {
                _renderers = null;
                PhysicsPlugin.Log.LogWarning($"Retarget API not usable: {e.Message}");
            }
            return _renderers != null;
        }

        static void OnChanged(object body) => Stamp++;

        /// <summary>The body's generation under Retarged, -1 when not retargeted or Retarged is not loaded.</summary>
        internal static int Generation(Component body)
        {
            if (body == null || !Ready() || _generation == null) return -1;
            try { return (int)_generation.Invoke(null, new object[] { body }); } catch { return -1; }
        }

        /// <summary>
        /// Whether Retarged draws a worn slot ("Headwear") on this body, its copy of a rigid item counted; null when the body
        /// is not retargeted or Retarged can't say.
        /// </summary>
        internal static bool? SlotShown(Component body, string slot)
        {
            if (body == null || slot == null || !Ready() || _slotShown == null || Generation(body) < 0) return null;
            try { return (bool)_slotShown.Invoke(null, new object[] { body, slot }); } catch { return null; }
        }

        /// <summary>Retarged's renderers drawn in place of the body's own, or null.</summary>
        internal static Renderer[] BodyRenderers(Component body)
        {
            if (body == null || !Ready()) return null;
            try { var r = _renderers.Invoke(null, new object[] { body }) as Renderer[]; return r != null && r.Length > 0 ? r : null; }
            catch { return null; }
        }
    }
}
