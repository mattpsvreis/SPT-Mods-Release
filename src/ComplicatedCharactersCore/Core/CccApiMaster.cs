// CccApi master off, for another mod's test switch (Fem Reshape's "Disable CCC (test)"): CCC stands aside as if it were not
// installed, and comes back without a restart. Plain types, by reflection:
//   bool MasterOff; void SetMasterOff(bool off)   EnabledChanged and TogglesChanged fire when it changes
// Not saved: the caller holds the setting and calls SetMasterOff at its start and on each change. CCC's own switches keep
// their values. While off:
//   - the retarget takes every character off (the game's body and gear as the game draws them) and takes none on;
//     its clothes rule answers "not a character's", so other mods treat every body as a game body
//   - faces, physics and head tracking put their bones back to rest and stop; skins put on meanwhile get no rigs
//     (they get them when CCC is on again), effects on bones go back on their parts
//   - CCC's pages leave Fem Reshape's page (PageTabs.Unregister) and come back when on again
//   - CCC stops reading Fem Reshape's FemApi; Tags answers "" and Enabled answers false
// Helper bones a face or physics set-up added at skin time stay, at rest, until that item is put on again.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace ComplicatedCharactersCore
{
    public static partial class CccApi
    {
        static bool _masterOff;

        /// <summary>CCC stands aside (SetMasterOff). Not saved.</summary>
        public static bool MasterOff => _masterOff;

        public static void SetMasterOff(bool off)
        {
            if (_masterOff == off) return;
            _masterOff = off;
            CccPlugin.Log?.LogAlways(off ? "CCC master switch off: every system stands aside, CCC's pages are taken off Fem Reshape's page"
                                         : "CCC master switch on again: the systems follow their own switches");
            Step("retarget", () => RetargetProto.RetargetPlugin.MasterSwitch(off));
            Step("faces", () => Faces.FacesPlugin.MasterSwitch(off));
            Step("physics", () => Physics.PhysicsPlugin.MasterSwitch(off));
            // head tracking needs no step: each head and its eyes go back by their own off path (HeadLook.Wanted)
            Step("pages", () => CccTab.MasterSwitch(off));
            if (!off) _femNext = 0f;
            Fire();
        }

        static void Step(string what, Action a)
        {
            try { a(); }
            catch (Exception e) { CccPlugin.Log?.LogWarning($"CCC master switch: {what}: {e.Message}"); }
        }

        /// <summary>Skins and pool objects a system passed over while CCC stood aside, taken on when it is on again.</summary>
        internal sealed class Missed
        {
            readonly HashSet<UnityEngine.Object> _set = new HashSet<UnityEngine.Object>();
            public void Add(UnityEngine.Object o) { if (o != null) _set.Add(o); }
            public void Remove(UnityEngine.Object o) { if (o != null) _set.Remove(o); }
            public void Replay(Action<object> take, string what)
            {
                var all = new List<UnityEngine.Object>(_set);
                _set.Clear();
                int n = 0;
                foreach (var o in all)
                {
                    if (o == null) continue;
                    try { take(o); n++; }
                    catch (Exception e) { CccPlugin.Log?.LogWarning($"CCC master switch: {what}: {e.Message}"); }
                }
                if (n > 0) CccPlugin.Log?.LogInfo($"CCC master switch: {n} {what} put on while CCC stood aside taken on now");
            }
        }
    }
}
