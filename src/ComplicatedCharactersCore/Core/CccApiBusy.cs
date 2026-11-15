// Whether CCC still has work to do on a character, for other mods' loading covers (Fem Reshape's "Loading cover on characters"):
// the retarget has not yet looked at the clothes and head now worn, is being built or taken off, or its gear fit (the bind of what
// is worn, the conform to her body, the head gear's fit, the hair tuck) is still waiting for its turn. Asking also has the retarget
// look at the character on the next frame instead of at its once-a-second look, so its work is done while the cover is up.
// Faces and physics set up as the game skins each part, before the character is first drawn: they never keep a character busy.
using System;
using EFT;
using UnityEngine;

namespace ComplicatedCharactersCore
{
    public static partial class CccApi
    {
        static bool _busyFailed;

        /// <summary>True while CCC still changes how this character looks (its PlayerBody's object, or one above or under it).</summary>
        public static bool Busy(GameObject character) => BusyWhy(character).Length > 0;

        /// <summary>What CCC is still doing on this character, in a few words; "" when nothing.</summary>
        public static string BusyWhy(GameObject character)
        {
            try
            {
                if (character == null) return "";
                var body = character.GetComponent<PlayerBody>() ?? character.GetComponentInChildren<PlayerBody>(true) ?? character.GetComponentInParent<PlayerBody>();
                if (body == null) return "";
                return RetargetProto.RetargetPlugin.Busy(body) ?? "";
            }
            catch (Exception e)
            {
                if (!_busyFailed) { _busyFailed = true; CccPlugin.Log?.LogWarning("CccApi.Busy: " + e); }
                return "";
            }
        }
    }
}
