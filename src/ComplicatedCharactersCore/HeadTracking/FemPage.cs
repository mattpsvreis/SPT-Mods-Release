// Fem Reshape's page state, read by reflection so CCC runs with or without Fem: while the player sculpts or turns the page's
// character, Head Tracking lets that character's head go back to the game's pose.
using System;
using System.Reflection;
using EFT;
using UnityEngine;

namespace ComplicatedCharactersCore.HeadTracking
{
    internal static class FemPage
    {
        static PropertyInfo _state, _body;
        static bool _looked;
        static float _nextLook;

        static bool Find()
        {
            if (_state != null) return true;
            if (_looked && Time.unscaledTime < _nextLook) return false;
            _looked = true;
            _nextLook = Time.unscaledTime + 10f;
            try
            {
                Type t = null;
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (a.GetName().Name != "FemReshapeEverything") continue;
                    t = a.GetType("FemReshapeEverything.ReshapePreview", false);
                    break;
                }
                if (t == null) return false;
                const BindingFlags f = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
                _state = t.GetProperty("PageState", f);
                _body = t.GetProperty("PageBody", f);
                if (_state != null) CccPlugin.Log.LogInfo("Head Tracking: Fem Reshape's page state found, the head is left alone while sculpting or turning there");
            }
            catch (Exception ex) { CccPlugin.Log.LogWarning("Head Tracking: Fem Reshape's page state not readable: " + ex.Message); }
            return _state != null;
        }

        // "sculpting" or "turning" for this body, else ""
        internal static string HoldFor(PlayerBody body)
        {
            if (!Find()) return "";
            try
            {
                var s = _state.GetValue(null) as string;
                if (s != "sculpting" && s != "turning") return "";
                var pb = _body != null ? _body.GetValue(null) as PlayerBody : null;
                return pb == null || pb == body ? s : "";
            }
            catch { return ""; }
        }
    }
}
