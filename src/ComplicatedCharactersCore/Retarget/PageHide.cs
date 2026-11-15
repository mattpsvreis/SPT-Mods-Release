// Fem Reshape's page hides a slot's gear by turning its renderers off, and passes over a renderer that is off already.
// The item under a moved copy (a collider on the renderer itself) is one: it is turned off here so the copy draws in its place.
// The page's choice is read here, so a copy hides with the rest of its slot. With no page, or a page this cannot read, nothing hides.
using System;
using System.Collections.Generic;
using System.Reflection;
using EFT;
using EFT.InventoryLogic;

namespace RetargetProto
{
    static class PageHide
    {
        static bool _looked, _ok;
        static PropertyInfo _activeBody, _gearHide;
        static FieldInfo _active, _slots;
        static readonly HashSet<string> Empty = new HashSet<string>();
        static readonly Dictionary<int, HashSet<string>> Sets = new Dictionary<int, HashSet<string>>();

        static void Look()
        {
            _looked = true;
            try
            {
                Type t = null;
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (a.GetName().Name != "FemReshapeEverything") continue;
                    t = a.GetType("FemReshapeEverything.ReshapePreview");
                    break;
                }
                if (t == null) return;
                const BindingFlags S = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                _activeBody = t.GetProperty("ActiveBody", S);
                _active = t.GetField("_active", S);
                _slots = t.GetField("GearSlots", S);
                _gearHide = t.GetProperty("GearHide", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                _ok = _activeBody != null && _active != null && _slots != null && _gearHide != null;
                RetargetPlugin.Log.LogInfo(_ok ? "page hide: Fem Reshape's page found" : "page hide: Fem Reshape is in, but its page's gear choice could not be read; moved copies don't hide with it");
            }
            catch (Exception e) { _ok = false; RetargetPlugin.Log.LogWarning("page hide: " + e.Message); }
        }

        // the slots the page hides on this body now, by name
        public static HashSet<string> Slots(PlayerBody body)
        {
            if (!_looked) Look();
            if (!_ok || body == null) return Empty;
            try
            {
                if (!ReferenceEquals(_activeBody.GetValue(null), body)) return Empty;
                var preview = _active.GetValue(null);
                if (preview == null) return Empty;
                int choice = (int)_gearHide.GetValue(preview);
                if (choice <= 0) return Empty;
                if (Sets.TryGetValue(choice, out var set)) return set;
                set = new HashSet<string>();
                if (_slots.GetValue(null) is EquipmentSlot[][] all && choice < all.Length)
                    foreach (var s in all[choice]) set.Add(s.ToString());
                Sets[choice] = set;
                return set;
            }
            catch (Exception e)
            {
                _ok = false;
                RetargetPlugin.Log.LogWarning("page hide: " + e.Message);
                return Empty;
            }
        }
    }
}
