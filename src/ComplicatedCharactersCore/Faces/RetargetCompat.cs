// 0.4.0: Retarged System (com.trappuss.retargetproto) draws its own meshes on a
// retargeted body and sets the outfit's own renderers, the head's included, to shadows only. In menus its rig sits beside
// PlayerBody, so a face whose own head is shadows only found nothing seen under the body (only visible gear) and kept still
// on the Reshape page with gear hidden. Retarged's body renderers now count as seen, as in Character Physics 0.2.8.
// By reflection, no reference to its DLL: RetargetProto.RetargetApi, ApiVersion 1, BodyRenderers(PlayerBody) (empty when
// not retargeted), Generation(PlayerBody) (-1 when not), event Changed(PlayerBody).
using System;
using System.Reflection;
using BepInEx.Unity.IL2CPP;
using UnityEngine;

namespace ComplicatedCharactersCore.Faces
{
    static class RetargetCompat
    {
        const string Guid = "com.trappuss.retargetproto";
        static bool _looked;
        static MethodInfo _renderers, _generation;

        /// <summary>Goes up on every Changed event from Retarged: a rig refreshes its renderers when it moves.</summary>
        internal static int Stamp;

        internal static bool Ready()
        {
            if (_looked) return _renderers != null;
            if (!IL2CPPChainloader.Instance.Plugins.TryGetValue(Guid, out var info) || info.Instance == null) return false;   // asked again later
            _looked = true;
            try
            {
                var api = info.Instance.GetType().Assembly.GetType("RetargetProto.RetargetApi");
                var ver = api?.GetField("ApiVersion", BindingFlags.Public | BindingFlags.Static);
                if (api == null || ver == null || (int)ver.GetValue(null) != 1)
                {
                    FacesPlugin.Log.LogWarning("Retarget found, but not its RetargetApi version 1: a retargeted face may keep still in menus");
                    return false;
                }
                _renderers = api.GetMethod("BodyRenderers", BindingFlags.Public | BindingFlags.Static);
                _generation = api.GetMethod("Generation", BindingFlags.Public | BindingFlags.Static);
                var ev = api.GetEvent("Changed", BindingFlags.Public | BindingFlags.Static);
                if (ev != null)
                    ev.AddEventHandler(null, Delegate.CreateDelegate(ev.EventHandlerType, typeof(RetargetCompat).GetMethod(nameof(OnChanged), BindingFlags.NonPublic | BindingFlags.Static)));
                FacesPlugin.Log.LogInfo($"Retarget found: its body meshes count as seen for faces ({(_renderers != null ? "renderers" : "no renderers")}, {(ev != null ? "Changed" : "no Changed")})");
            }
            catch (Exception e)
            {
                _renderers = null;
                FacesPlugin.Log.LogWarning($"Retarget API not usable: {e.Message}");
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

        /// <summary>Retarged's renderers drawn in place of the body's own, or null.</summary>
        internal static Renderer[] BodyRenderers(Component body)
        {
            if (body == null || !Ready()) return null;
            try { var r = _renderers.Invoke(null, new object[] { body }) as Renderer[]; return r != null && r.Length > 0 ? r : null; }
            catch { return null; }
        }
    }
}
