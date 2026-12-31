// What other mods may ask of the retarget, by reflection, with no reference to this DLL: find the type "RetargetProto.RetargetApi"
// once BepInEx.Unity.IL2CPP.IL2CPPChainloader.Instance.Plugins holds "com.trappuss.retargetproto", and refuse an ApiVersion you don't know.
// Every call takes the PlayerBody (bodies with no player too: the menu's, the Character screen's). Gear bones are written by the retarget
// first; Changed(body) fires after, and a mod that appends bones of its own (Fem Reshape's helpers) does so then. Only the retarget's
// own count of bones is ever written back.
using System;
using System.Collections.Generic;
using EFT;
using UnityEngine;

namespace RetargetProto
{
    public static class RetargetApi
    {
        public const int ApiVersion = 1;

        // a body was taken over or let go, its body parts changed, or its gear was bound afresh
        public static event Action<PlayerBody> Changed;

        internal static void Raise(PlayerBody body)
        {
            if (body == null || Changed == null) return;
            foreach (Action<PlayerBody> h in Changed.GetInvocationList())
            {
                try { h(body); }
                catch (Exception e) { RetargetPlugin.Log.LogWarning($"RetargetApi.Changed handler failed: {e.Message}"); }
            }
        }

        static RetargetRig Rig(PlayerBody body)
        {
            if (body == null) return null;
            foreach (var r in RetargetPlugin.Rigs) if (r != null && r.Ready && r.Body == body) return r;
            return null;
        }

        public static bool IsRetargeted(PlayerBody body) => Rig(body) != null;
        public static bool IsRetargeted(Player player) => player != null && Rig(player.PlayerBody) != null;

        // goes up whenever the body's gear bones or parts change; for a mod that would rather look than listen
        public static int Generation(PlayerBody body) => Rig(body)?.Generation ?? -1;

        // her meshes, drawn in place of the body's own
        public static Renderer[] BodyRenderers(PlayerBody body)
        {
            var rig = Rig(body);
            if (rig == null) return new Renderer[0];
            var o = new List<Renderer>();
            foreach (var r in rig.OwnRenderers) if (r != null) o.Add(r);
            return o.ToArray();
        }

        // her joint standing in for an EFT bone ("Base HumanSpine3"); null where she has none
        public static Transform HerBone(PlayerBody body, string eftBone) => eftBone == null ? null : Rig(body)?.HerBone(eftBone);   // CCC 1.0.8: null name

        // CCC 0.4.12: a head worn on a retarget outfit (an EFT, COD or RE head) is drawn by copies of its renderers on her skeleton, also among
        // BodyRenderers. Their bones are stand-ins for EFT's bones, not her joints. The copies draw the worn head's own mesh: a mesh put on the
        // worn head's renderer is drawn by its copy within half a second; one put on a copy is put back.
        public static Renderer[] WornHeadRenderers(PlayerBody body) => Rig(body)?.WornHeadCopies() ?? new Renderer[0];

        // the stand-in for an EFT bone ("Base HumanHead") that the worn head's copies are skinned to; null without a worn head
        public static Transform WornHeadBone(PlayerBody body, string eftBone) => eftBone == null ? null : Rig(body)?.WornHeadBone(eftBone);   // CCC 1.0.8: null name

        // the bones a gear skin is bound to now, when the retarget bound it; null if it is on the game's bones
        public static Transform[] GearBones(PlayerBody body, SkinnedMeshRenderer smr)
        {
            var rig = Rig(body);
            return rig != null && rig.Gear.IsBound(smr) ? smr.bones : null;
        }

        // whether a worn slot is drawn on her now. A rigid item Retarged scales is drawn by a copy of it and its own renderers are off, so
        // they read as not shown; this counts the copy. False when the body is not retargeted or the slot is not worn.
        public static bool SlotShown(PlayerBody body, string slot)
        {
            var rig = Rig(body);
            return rig != null && slot != null && rig.Gear.Items.ContainsKey(slot) && rig.Gear.AnyDrawn(slot);
        }

        // CCC 0.4.9: what is drawn for a worn slot on her now: its skins on the retarget's bones and its rigid parts (the copy
        // where one draws in place of the item); empty when the body is not retargeted
        public static Renderer[] SlotRenderers(PlayerBody body, string slot)
        {
            var rig = Rig(body);
            return rig != null && slot != null ? rig.Gear.SlotRenderers(slot).ToArray() : new Renderer[0];
        }

        // what is worn, as "Slot:template"
        public static string[] WornGear(PlayerBody body)
        {
            var rig = Rig(body);
            if (rig == null) return new string[0];
            var o = new List<string>();
            foreach (var kv in rig.Gear.Items) o.Add(kv.Key + ":" + kv.Value);
            return o.ToArray();
        }

        // an item's own push and scale on her, on top of the fit: offset in metres (x to her right, y up, z forward), scale across, up, deep
        public static bool GetAdjust(string templateId, out Vector3 offset, out Vector3 scale)
        {
            var a = GearAdjust.Get(templateId);
            offset = a.Offset;
            scale = a.Scale;
            return GearAdjust.Has(templateId);
        }

        public static void SetAdjust(string templateId, Vector3 offset, Vector3 scale) { if (!string.IsNullOrEmpty(templateId)) GearAdjust.Set(templateId, offset, scale); }   // CCC 1.0.8: no id
        public static void ClearAdjust(string templateId) { if (!string.IsNullOrEmpty(templateId)) GearAdjust.Clear(templateId); }

        // the gear gizmo on a body, whatever the "Gear gizmo on previews" setting says (on), or back to the setting (off)
        public static void SetGizmo(PlayerBody body, bool on)
        {
            if (body == null) return;
            if (on) GearGizmo.Asked.Add(body.GetInstanceID()); else GearGizmo.Asked.Remove(body.GetInstanceID());
        }

        // the template the gizmo has taken on this body, or null
        public static string GizmoSelected(PlayerBody body) => GearGizmo.Selected(body);

        // the gizmo takes a worn item on this body (a page's list), or lets go with null; false when it is not worn here
        public static bool GizmoSelect(PlayerBody body, string templateId)
        {
            var rig = Rig(body);
            if (rig == null) return false;
            if (templateId == null) { GearGizmo.Select(null, null); return true; }
            foreach (var kv in rig.Gear.Items) if (kv.Value == templateId) { GearGizmo.Select(rig, kv.Key); return true; }
            return false;
        }

        // whether a scale does anything for a worn item on her: false when a part of it carries colliders under its own model (it takes the push only)
        public static bool TakesScale(PlayerBody body, string templateId) => Rig(body)?.Gear.TakesScale(templateId) ?? true;

        // works out and saves a push and scale for a worn item on her, on top of its adjust now, so a second call refines; false when it can't
        // (not worn, no readable mesh, none of her skin at its height, or already placed by "Gear takes her shape" or "Head gear by landmarks").
        // Height is never changed. Takes a few hundred milliseconds.
        public static bool AutoFit(PlayerBody body, string templateId)
        {
            var rig = Rig(body);
            if (rig == null) return false;
            bool ok = rig.Gear.AutoFit(templateId, rig.OwnRenderers, out var note);
            rig.Gear.AutoFitNote = note;
            if (!ok) RetargetPlugin.Log.LogInfo($"auto fit {templateId}: {note}");
            return ok;
        }

        // what the last AutoFit on this body did, or why it did nothing, in words a page can show; "" before any
        public static string AutoFitNote(PlayerBody body)
        {
            var rig = Rig(body);
            return rig != null ? rig.Gear.AutoFitNote ?? "" : "";
        }

        // asks for the retarget on any body, the menu's included (a preview): the body follows the clothes rule from now on, once a
        // second, so the character whose clothes it wears is on and none while it wears no character's (an outfit changed on the page
        // takes her off or puts the right one on). True if a character is on it now. A body with a player is looked at by clothes anyway.
        public static bool Attach(PlayerBody body)
        {
            if (body == null || RetargetPlugin.Prefab == null) return false;
            RetargetPlugin.LetGo.Remove(body.GetInstanceID());
            if (!RetargetPlugin.Watched.Contains(body)) RetargetPlugin.Watched.Add(body);
            RetargetPlugin.LookBody(body, true);
            return IsRetargeted(body);
        }

        // the test only: the first character on this body, whatever it wears, and not watched
        internal static bool AttachForced(PlayerBody body)
        {
            if (body == null || RetargetPlugin.Prefab == null) return false;
            if (IsRetargeted(body)) return true;
            Player player = null;
            foreach (var p in UnityEngine.Object.FindObjectsOfType<Player>()) if (p.PlayerBody == body) { player = p; break; }
            var rig = RetargetRig.Attach(body, player, RetargetPlugin.Prefab);
            if (rig == null) return false;
            RetargetPlugin.Rigs.Add(rig);
            RetargetPlugin.ApplyShared(rig);
            return true;
        }

        // takes her off again: gear on the game's bones, the body as the game drew it
        public static bool Detach(PlayerBody body)
        {
            RetargetPlugin.Unwatch(body);
            if (body != null) RetargetPlugin.LetGo.Add(body.GetInstanceID());
            var rig = Rig(body);
            if (rig == null) return false;
            // CCC 1.0.8: out of the list now, not at the frame's end: Rig(), IsRetargeted and an Attach in the same frame found the dying
            // rig, and that Attach built nothing and still returned true
            RetargetPlugin.Rigs.Remove(rig);
            UnityEngine.Object.Destroy(rig.gameObject);
            return true;
        }
    }
}
