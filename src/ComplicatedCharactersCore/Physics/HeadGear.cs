// Physics module of Complicated Characters Core (moved from the Character Physics plugin 0.2.11 in CCC 0.2.0).
// 0.2.5: whether a character wears something over the hair (a helmet, hat or hood; with the setting, a face cover too),
// read from the game's PlayerBody above the skeleton, by reflection like the rest of the plugin (no Assembly-CSharp
// reference): PlayerBody.SlotViews (EFT's DictionaryListHydra: Count + GetByIndex, not an IEnumerable), each view's
// EquipmentSlot and ContainedItem.Value.
// The physics bones hanging from the head are then held towards their rest place (PhysicsRig), so swinging hair stays
// under the gear Fem Reshape tucks it under (RE4 Ada).
// 0.2.6: gear Fem Reshape's HIDE GEAR hides (its renderers forced off) no longer counts as worn.
// 0.2.9: on a body Retarged System draws, a slot whose own renderers are all off counts as worn when Retarged says it
// draws it (a rigid helmet it scales is drawn by a copy; its own renderer is forced off).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using CharacterPhysics;

namespace ComplicatedCharactersCore.Physics
{
    static class HeadGear
    {
        static Type _body;
        static bool _looked;
        static readonly Dictionary<(Type, string), MemberInfo> _members = new Dictionary<(Type, string), MemberInfo>();

        /// <summary>
        /// The game's PlayerBody that `t` is part of, or null: one above it, else the nearest one under the closest of its
        /// parents that holds one (the player's skeleton object is not under its PlayerBody).
        /// </summary>
        public static Component BodyOf(Transform t)
        {
            if (!_looked)
            {
                _looked = true;
                _body = HarmonyLib.AccessTools.TypeByName("EFT.PlayerBody");
                if (_body == null) PhysicsPlugin.Log.LogWarning("EFT.PlayerBody not found: hair is never held under head gear");
            }
            if (_body == null || t == null) return null;
            var up = t.GetComponentInParent(_body);
            if (up != null) return up;
            for (var a = t.parent; a != null; a = a.parent)
            {
                var found = a.GetComponentInChildren(_body, true);
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>The body's slot views, or null when it has none (yet).</summary>
        static List<object> Views(Component body)
        {
            var all = body == null ? null : Get(body, "SlotViews");
            if (all == null) return null;
            var l = new List<object>();
            if (all is IEnumerable e)
            {
                foreach (var v in e) l.Add(v);
                return l;
            }
            var t = all.GetType();
            var count = t.GetProperty("Count");
            var at = t.GetMethod("GetByIndex", new[] { typeof(int) });
            if (count == null || at == null) return null;
            try
            {
                int n = (int)count.GetValue(all);
                for (int i = 0; i < n; i++) l.Add(at.Invoke(all, new object[] { i }));
            }
            catch { return null; }
            return l;
        }

        /// <summary>For the log: the body's slots and whether each holds an item.</summary>
        public static string Slots(Component body)
        {
            if (body == null) return "no PlayerBody found";
            var views = Views(body);
            if (views == null) return body.name + ": no SlotViews";
            var l = new List<string>();
            foreach (var v in views)
            {
                if (v == null) continue;
                var held = Get(v, "ContainedItem");
                l.Add(Get(v, "EquipmentSlot") + (held != null && Get(held, "Value") != null ? "+" : ""));
            }
            return body.name + ": " + string.Join(" ", l);
        }

        /// <summary>Whether the body wears something in its Headwear slot (or, with faceCovers, its FaceCover slot).</summary>
        public static bool Worn(Component body, bool faceCovers)
        {
            var views = Views(body);
            if (views == null) return false;
            foreach (var v in views)
            {
                if (v == null) continue;
                string slot = Get(v, "EquipmentSlot")?.ToString();
                if (slot != "Headwear" && !(faceCovers && slot == "FaceCover")) continue;
                var held = Get(v, "ContainedItem");
                if (held != null && Get(held, "Value") != null && (Shown(v) || RetargetCompat.SlotShown(body, slot) == true)) return true;
            }
            return false;
        }

        /// <summary>CCC 0.4.7: whether the body wears a drawn item in that slot ("Eyewear", for the face's calm cheeks).</summary>
        public static bool WornIn(Component body, string slot)
        {
            var views = Views(body);
            if (views == null) return false;
            foreach (var v in views)
            {
                if (v == null || Get(v, "EquipmentSlot")?.ToString() != slot) continue;
                var held = Get(v, "ContainedItem");
                if (held != null && Get(held, "Value") != null && (Shown(v) || RetargetCompat.SlotShown(body, slot) == true)) return true;
            }
            return false;
        }

        /// <summary>CCC 0.4.7: the drawn renderers of the worn Headwear and FaceCover pieces (masks, gaiters, helmets), into
        /// `into`; Faces measures which of them lie over the face.</summary>
        public static void CoverRenderers(Component body, List<Renderer> into) => SlotRenderers(body, into, false, "Headwear", "FaceCover");

        /// <summary>CCC 0.4.9: the renderers of the worn items in those slots, into `into` (drawn ones only unless `all`).</summary>
        public static void SlotRenderers(Component body, List<Renderer> into, bool all, params string[] slots)
        {
            into.Clear();
            var views = Views(body);
            if (views == null) return;
            foreach (var v in views)
            {
                if (v == null) continue;
                string slot = Get(v, "EquipmentSlot")?.ToString();
                if (Array.IndexOf(slots, slot) < 0) continue;
                var held = Get(v, "ContainedItem");
                if (held == null || Get(held, "Value") == null || (!all && !Shown(v))) continue;
                if (Get(v, "Renderers") is Renderer[] own)
                    foreach (var r in own) if (r != null && !into.Contains(r)) into.Add(r);
                var model = Get(v, "Model");
                var go = model is Component c ? c.gameObject : model as GameObject;
                if (go != null)
                    foreach (var r in go.GetComponentsInChildren<Renderer>(true)) if (r != null && !into.Contains(r)) into.Add(r);
            }
        }

        /// <summary>
        /// 0.2.6: whether a slot view's item is drawn: Fem Reshape's HIDE GEAR turns its renderers off (forceRenderingOff)
        /// on the page's character, and hidden gear holds no hair. A view whose renderers can't be read counts as drawn.
        /// </summary>
        static bool Shown(object view)
        {
            bool any = false;
            bool Look(Renderer r)
            {
                if (r == null) return false;
                any = true;
                return !r.forceRenderingOff && r.enabled;
            }
            if (Get(view, "Renderers") is Renderer[] rs)
                foreach (var r in rs) if (Look(r)) return true;
            var model = Get(view, "Model");
            var go = model is Component c ? c.gameObject : model as GameObject;
            if (go != null)
                foreach (var r in go.GetComponentsInChildren<Renderer>(true)) if (Look(r)) return true;
            return !any;
        }

        /// <summary>Whether the bone a chain hangs from is the head or under it.</summary>
        public static bool OnHead(Transform anchor)
        {
            for (int i = 0; anchor != null && i < 8; anchor = anchor.parent, i++)
            {
                if (anchor.name == "Base HumanHead") return true;
                if (anchor.name == "Base HumanNeck" || anchor.name == "Base HumanSpine3") return false;
            }
            return false;
        }

        static object Get(object o, string name)
        {
            var t = o.GetType();
            if (!_members.TryGetValue((t, name), out var m))
            {
                // declared-only, nearest class first, skipping a property without a getter: BindableState<T>.Value is
                // set-only and hides BaseBindable<T>.Value, which reads
                const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                for (var k = t; k != null && m == null; k = k.BaseType)
                {
                    var p = k.GetProperty(name, F);
                    m = p != null && p.CanRead ? p : (MemberInfo)k.GetField(name, F);
                }
                _members[(t, name)] = m;
            }
            try
            {
                return m is PropertyInfo p ? p.GetValue(o) : m is FieldInfo f ? f.GetValue(o) : null;
            }
            catch { return null; }
        }
    }
}
