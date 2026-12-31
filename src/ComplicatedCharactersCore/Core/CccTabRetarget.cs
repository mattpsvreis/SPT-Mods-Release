// The CCC tab's RETARGET page: the retarget's shared settings and each worn item's push and scale before its automatic fit,
// the same values Fem Reshape's RETARGET section sets (saved by the retarget for every character wearing the item).
using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Unity.IL2CPP;
using BepInEx.Configuration;
using EFT;
using UnityEngine;
using RetargetProto;

namespace ComplicatedCharactersCore
{
    internal static partial class CccTab
    {
        const string RetargetGuid = "com.trappuss.retargetproto";

        // whether the retarget that runs is CCC's own (an old RetargedSystem.dll left installed can take its place)
        static bool OwnRetarget() =>
            RetargetPlugin.Instance != null && IL2CPPChainloader.Instance.Plugins.TryGetValue(RetargetGuid, out var info)
            && info.Instance != null && info.Instance.GetType().Assembly == typeof(CccTab).Assembly;

        static readonly string[] Axes = { "Push left", "Push up", "Push forward", "Scale across", "Scale up", "Scale deep", "Scale all" };
        static readonly string[] AxisTips =
        {
            "Moves the item to her left before it is fitted, in centimetres. Below 0 moves it to her right.",
            "Moves the item up before it is fitted, in centimetres. Below 0 moves it down.",
            "Moves the item forward before it is fitted, in centimetres. Below 0 moves it back.",
            "Scales the item's width before it is fitted, in percent: 100 keeps its size. Greyed out for items that can only be pushed.",
            "Scales the item's height before it is fitted, in percent: 100 keeps its size. Greyed out for items that can only be pushed.",
            "Scales the item's depth, front to back, before it is fitted, in percent: 100 keeps its size. Greyed out for items that can only be pushed.",
            "Scales the item the same way across, up and deep, in percent: 100 keeps its size. Items that carry hit areas of their own can only be pushed, so their scale rows are greyed out.",
        };
        static readonly float[] _rtValues = new float[7];
        static string[] _rtGear = new string[0];
        static int _rtChosen;
        static string _rtPending, _rtScaleTpl;
        static PlayerBody _rtScaleBody;
        static bool _rtTakesScale = true;
        static float _rtChangedAt;
        static readonly List<CanvasGroup> _rtGroups = new List<CanvasGroup>();

        static string RtTpl() => _rtChosen < _rtGear.Length ? _rtGear[_rtChosen].Substring(_rtGear[_rtChosen].IndexOf(':') + 1) : null;

        static void Retarget()
        {
            Header("Retarget");
            if (!OwnRetarget())
            {
                Note(() => IL2CPPChainloader.Instance.Plugins.TryGetValue(RetargetGuid, out var info) && info.Instance != null
                    ? $"The old Retarged System plugin ({info.Metadata.Version}) runs in place of CCC's own retarget. Take RetargedSystem.dll out of BepInEx/plugins/RetargedSystem; keep the folder's other files."
                    : "The retarget has not started. The log says why.");
                return;
            }
            Note(() => IsRetargeted(ActiveBody())
                ? "The character at left is retargeted. Switch it on THIS CHARACTER."
                : "The character at left is not retargeted. Switch it on THIS CHARACTER to set its gear below.");

            Header("Shared settings");
            if (ComplicatedCharactersCore.CccApi.FemGear() != null)
                Mark(Choice("Gear reshape (shared with Fem)", "The same switch as Fem Reshape's gear reshape. Off: gear keeps its own shape and is only placed on her; Gear takes her shape, Gear bends to her shape and Head gear by landmarks wait until it is on again.",
                    new[] { "On", "Off" }, () => ComplicatedCharactersCore.CccApi.FemGear() == true ? 0 : 1, i => ComplicatedCharactersCore.CccApi.SetFemGear(i == 0)),
                    () => ComplicatedCharactersCore.CccApi.FemGear() == false, () => ComplicatedCharactersCore.CccApi.SetFemGear(true));
            var cfg = RetargetPlugin.Instance.Config;
            // Fem's Default: the shared settings and the worn item's push and scale (as Plain fit)
            _reset[RetargetPageAt] = () =>
            {
                foreach (var key in cfg.Keys.Where(k => k.Section == "Shared").ToList()) cfg[key].BoxedValue = cfg[key].DefaultValue;
                string tpl = RtTpl();
                if (tpl == null) return;
                _rtPending = null;
                RetargetApi.ClearAdjust(tpl);
                _rtNote = "";
                RtRead();
            };
            foreach (var key in cfg.Keys.Where(k => k.Section == "Shared").ToList())
            {
                var e = cfg[key];
                if (e is ConfigEntry<bool> b) OnOff(b);
                else if (e is ConfigEntry<int> n && n.Description.AcceptableValues is AcceptableValueRange<int>) Slide(n);
                else if (e is ConfigEntry<float> f && f.Description.AcceptableValues is AcceptableValueRange<float>) Slide(f, "0.00");
            }

            Header("Worn item");
            _choice.Invoke(null, new object[] { _area, "Item", "Which worn item the rows below move and scale. Taking an item with the gear gizmo picks it here too.",
                (Func<string[]>)(() => { RtRead(); return _rtGear.Length == 0 ? new[] { "None" } : _rtGear.Select(g => g.Substring(0, g.IndexOf(':'))).ToArray(); }),
                (Func<int>)(() => _rtChosen),
                (Action<int>)(i => { RtSend(); _rtChosen = i; RtRead(); RtGizmoToChoice(); }) });
            _rtGroups.Clear();
            for (int i = 0; i < Axes.Length; i++)
            {
                int index = i;
                bool push = i < 3;
                string tip = AxisTips[i];
                var row = (RectTransform)_slider.Invoke(null, new object[] { _area, Axes[i], tip, push ? -25f : 50f, push ? 25f : 200f, "0",
                    (Func<float>)(() => _rtValues[index]), (Action<float>)(v => RtSet(index, v)) });
                _rtGroups.Add(row.gameObject.GetComponent<CanvasGroup>() ?? row.gameObject.AddComponent<CanvasGroup>());
                float plain = push ? 0f : 100f;
                Mark(row, () => RtTpl() != null && _rtValues[index] != plain, () => RtSet(index, plain));
            }
            Buttons(new[] { "Auto fit", "Plain fit" }, new Action[]
            {
                () =>
                {
                    string tpl = RtTpl(); var body = ActiveBody();
                    if (tpl == null || body == null) return;
                    RtSend();
                    _rtNote = RetargetApi.AutoFit(body, tpl) ? "" : RetargetApi.AutoFitNote(body);
                    RtRead();
                },
                () =>
                {
                    string tpl = RtTpl();
                    if (tpl == null) return;
                    _rtPending = null;
                    RetargetApi.ClearAdjust(tpl);
                    _rtNote = "";
                    RtRead();
                },
            });
            Note(() =>
            {
                var body = ActiveBody();
                if (!IsRetargeted(body)) return "The retarget is not on this character: switch it on THIS CHARACTER to set its gear.";
                if (RtTpl() == null) return "Nothing worn that the retarget fits.";
                return (string.IsNullOrEmpty(_rtNote) ? "" : _rtNote + "\n")
                    + "Saved by the retarget for every character wearing this item. Plain fit takes it back to the automatic fit.";
            });
            RtRead();
        }

        static string _rtNote = "";

        static void RtSet(int index, float value)
        {
            string tpl = RtTpl();
            value = Mathf.Round(value);
            if (tpl == null || value == _rtValues[index]) return;
            _rtValues[index] = value;
            if (index == 6) for (int s = 3; s < 6; s++) _rtValues[s] = value;
            else if (index >= 3) _rtValues[6] = Mathf.Round((_rtValues[3] + _rtValues[4] + _rtValues[5]) / 3f);
            _rtPending = tpl;
            _rtChangedAt = Time.unscaledTime;
        }

        // a slider's change is sent once it has been still for a moment: each send rebinds the body's gear and saves
        static void RtSend()
        {
            if (_rtPending == null) return;
            RetargetApi.SetAdjust(_rtPending, new Vector3(_rtValues[0], _rtValues[1], _rtValues[2]) / 100f,
                new Vector3(_rtValues[3], _rtValues[4], _rtValues[5]) / 100f);
            _rtPending = null;
        }

        /// <summary>Called each frame while the tab is shown: sends a slider change once it is still.</summary>
        static void RtTick()
        {
            if (_rtPending != null && Time.unscaledTime - _rtChangedAt >= 0.4f) RtSend();
            RtFollowGizmo();
        }

        // an item taken with the gizmo on her becomes the page's worn item, so its rows show what the gizmo edits.
        // Only when the gizmo takes another item: a choice made in the list afterwards stays.
        static string _rtGizmoSeen;

        // test only: the gizmo takes the item worn in that slot on the tab's body, as a click on it would (TestControl's "gizmo" ask).
        // The RETARGET page is opened first: the gizmo lets an item go on any other page.
        internal static string TestGizmo(string slot)
        {
            var body = ActiveBody();
            if (body == null) return "no body";
            if (_page != RetargetPageAt) { _page = RetargetPageAt; Show(); }
            string hit = RetargetApi.WornGear(body).FirstOrDefault(g => g.StartsWith(slot + ":"));
            if (hit == null) return "nothing worn in " + slot;
            return RetargetApi.GizmoSelect(body, hit.Substring(hit.IndexOf(':') + 1)) ? "taken " + hit : "not taken";
        }

        // and the other way: an item chosen in the list moves the gizmo to it, when the gizmo holds an item on her
        static void RtGizmoToChoice()
        {
            var body = ActiveBody();
            string tpl = RtTpl();
            if (body == null || tpl == null || RetargetApi.GizmoSelected(body) == null) return;
            if (RetargetApi.GizmoSelect(body, tpl)) _rtGizmoSeen = tpl;
        }
        static void RtFollowGizmo()
        {
            if (!OwnRetarget()) return;
            var body = ActiveBody();
            string taken = body != null ? RetargetApi.GizmoSelected(body) : null;
            if (taken == _rtGizmoSeen) return;
            _rtGizmoSeen = taken;
            if (taken == null) return;
            RtSend();
            var gear = RetargetApi.WornGear(body);
            int i = Array.FindIndex(gear, g => g.Substring(g.IndexOf(':') + 1) == taken);
            if (i < 0 || i == _rtChosen && RtTpl() == taken) return;
            _rtChosen = i;
            RtRead();
            CccPlugin.Log.LogInfo($"CCC tab: worn item follows the gizmo: {gear[i]}");
        }

        // reads the worn items and the chosen one's values; left alone while a slider's change waits to be sent
        static void RtRead()
        {
            if (_rtPending != null || !OwnRetarget()) return;
            var body = ActiveBody();
            _rtGear = RetargetApi.WornGear(body);
            _rtChosen = Mathf.Clamp(_rtChosen, 0, Mathf.Max(0, _rtGear.Length - 1));
            string tpl = RtTpl();
            RetargetApi.GetAdjust(tpl ?? "", out var offset, out var scale);
            var shown = new[] { offset.x * 100f, offset.y * 100f, offset.z * 100f, scale.x * 100f, scale.y * 100f, scale.z * 100f, (scale.x + scale.y + scale.z) / 3f * 100f };
            for (int i = 0; i < 7; i++) _rtValues[i] = Mathf.Round(shown[i]);
            // asked once per item: an item whose parts carry colliders takes the push only
            if (tpl != _rtScaleTpl || body != _rtScaleBody) { _rtScaleTpl = tpl; _rtScaleBody = body; _rtTakesScale = tpl == null || RetargetApi.TakesScale(body, tpl); }
            for (int i = 0; i < _rtGroups.Count; i++)
            {
                if (_rtGroups[i] == null) continue;
                bool usable = tpl != null && (i < 3 || _rtTakesScale);
                _rtGroups[i].alpha = usable ? 1f : 0.35f;
                _rtGroups[i].interactable = _rtGroups[i].blocksRaycasts = usable;
            }
        }
    }
}
