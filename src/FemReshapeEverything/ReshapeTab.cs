using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using BepInEx.Configuration;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.Settings;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace FemReshapeEverything
{
    /// <summary>
    /// The Reshape tab in the Character screen, after its last tab, in menus and in raid. The character stands on the left
    /// as on the Overall tab (drag off the body to turn it, left or right on a body region to shape that region), with its pose,
    /// pause and gear under it; the body settings are on the
    /// right in sections, made of the game's own settings controls. They are the same settings as in the F12 window and
    /// apply as they move; a double click on a name resets it, and Undo and Redo step through changes. The PER ITEM
    /// section gives what is worn its own values.
    /// </summary>
    internal static class ReshapeTab
    {
        // A key the game does not use, so the screen keeps the tab like its own (it reopens on the tab used last). Other
        // mods add tabs the same way, and one took 50 (Fem's key up to 1.0.0): whichever tab was added last replaced the
        // other in the screen's list. So the key is far from the game's and other mods' small numbers, and if another
        // tab holds it anyway, the next free one is taken.
        private const int KeyBase = 0x46454D;
        internal static EInventoryTab Key = (EInventoryTab)KeyBase;
        private const string Label = "RESHAPE";
        private const float TabStep = 174f;

        private static bool _failed;
        // The tab made for a screen, kept so that a screen whose list was made again without it gets the same tab back.
        private static Tab _made;
        private static InventoryScreen _madeFor;
        // The controller handed to the tab. InventoryScreen.CreateTabController only knows the game's own tabs,
        // and opening the screen on this key throws unless it can return this controller.
        internal static ITabController Controller;

        /// <summary>The Character screen the tab was last added to, while it is open.</summary>
        internal static InventoryScreen OpenScreen => _madeFor != null && _madeFor.isActiveAndEnabled ? _madeFor : null;

        /// <summary>Adds the tab to a Character screen that does not have it yet, after its last tab.</summary>
        internal static void Ensure(InventoryScreen screen)
        {
            if (_failed || screen == null)
            {
                return;
            }
            var tabs = screen._tabDictionary;
            if (tabs == null || !tabs.TryGetValue(EInventoryTab.Customization, out var tasks))
            {
                return;
            }
            bool mine(Tab t) => t != null && t.GetComponent<TabPin>() != null;
            Tab held = null;
            foreach (var kv in tabs)
            {
                if (mine(kv.Value))
                {
                    held = kv.Value;
                    break;
                }
            }
            if (held != null && held.gameObject != null)
            {
                ShowHeld(held);
                JoinGroup(screen);
                return;
            }
            if (_made != null && _made.gameObject == null)
            {
                _made = null;
                _madeFor = null;
            }
            // The first key no other tab holds.
            int key = KeyBase;
            while (tabs.TryGetValue((EInventoryTab)key, out var other) && other != null && !mine(other))
            {
                key++;
            }
            if ((EInventoryTab)key != Key)
            {
                Plugin.Log.LogInfo($"Reshape tab: key {(int)Key} is held by another tab, using {key}");
                Key = (EInventoryTab)key;
            }
            if (_made != null && _madeFor == screen && _made.gameObject != null)
            {
                // The screen's list was made again without the tab (another mod rebuilt it): the same tab goes back in.
                var again = new Dictionary<EInventoryTab, Tab>();
                foreach (var kv in tabs)
                {
                    again[kv.Key] = kv.Value;
                }
                again[Key] = _made;
                screen._tabDictionary = again.ToIl2CppDictionary();
                ShowHeld(_made);
                JoinGroup(screen);
                Plugin.Log.LogInfo("Reshape tab put back in the Character screen's tabs");
                return;
            }
            try
            {
                var row = tasks.transform.parent;
                Plugin.Log.LogInfo("Character screen tabs before: " + RowState(row));
                var tab = CloneTab(tasks, row, Label);
                tab.gameObject.SetActive(true);
                // The game puts its own tabs back where they were made (with nothing else to move them, the copy landed
                // on Tasks, under it): so the tab goes after the last of them, pinned there, and they are not moved.
                var parts = new List<string>();
                foreach (var part in tab.GetComponents<Behaviour>())
                {
                    parts.Add(part.GetType().Name + (part.enabled ? "" : " (off)"));
                    if (part is Animator || part is Animation)
                    {
                        part.enabled = false;
                    }
                }
                Plugin.Log.LogInfo("Reshape tab parts: " + string.Join(", ", parts));
                float step = tabs.TryGetValue(EInventoryTab.Gear, out var gear) && tabs.TryGetValue(EInventoryTab.Overall, out var overall)
                    ? X(gear) - X(overall) : TabStep;
                var pin = tab.gameObject.AddComponent<TabPin>();
                pin.Step = step >= 1f ? step : TabStep;
                pin.Back = screen._backButton != null ? (RectTransform)screen._backButton.transform : null;
                pin.Place();
                _made = tab;
                _madeFor = screen;

                // Last in the screen's list too, as it is on the screen.
                var ordered = new Dictionary<EInventoryTab, Tab>();
                foreach (var kv in tabs)
                {
                    ordered[kv.Key] = kv.Value;
                }
                ordered[Key] = tab;
                var page = new ReshapePage(screen, tasks);
                pin.Page = page;
                Controller = pin.Binding = Il2CppTabController.Bind(page.Show, page.TryHide);
                tab.Init(Controller);
                screen._tabDictionary = ordered.ToIl2CppDictionary();
                ShowHeld(tab);
                JoinGroup(screen);
                Plugin.Log.LogInfo("Reshape tab added to the Character screen");
            }
            catch (Exception ex)
            {
                _failed = true;
                Plugin.Log.LogError($"Could not add the Reshape tab: {ex}");
            }
        }

        /// <summary>Opens the RESHAPE page on the open Character screen, as a click on its tab would. False without one.</summary>
        internal static bool Open()
        {
            var screen = OpenScreen;
            if (screen == null || _made == null || !_made.gameObject.activeInHierarchy)
            {
                return false;
            }
            var events = EventSystem.current;
            ExecuteEvents.Execute(_made.gameObject, new PointerEventData(events) { button = PointerEventData.InputButton.Left },
                ExecuteEvents.pointerClickHandler);
            return true;
        }

        /// <summary>
        /// Out of raid: asks the main menu to show the Character screen, as its CHARACTER button does. False in raid or
        /// when the menu cannot be reached.
        /// </summary>
        internal static bool ShowCharacterScreen()
        {
            try
            {
                if (Comfort.Common.Singleton<AbstractGame>.Instantiated)
                {
                    return false;
                }
                var appType = AccessTools.TypeByName("EFT.TarkovApplication");
                var app = appType != null ? Object.FindObjectOfType(appType.ToIl2Cpp()) : null;
                var menu = app != null ? Il2CppCompat.GetValue(Il2CppCompat.Field(appType, "_menuOperation"), app) : null;
                var show = menu?.GetType().GetMethods(AccessTools.all)
                    .FirstOrDefault(m => m.Name == "ShowScreen" && m.GetParameters().Length == 2 && m.GetParameters()[0].ParameterType.IsEnum);
                if (show == null)
                {
                    return false;
                }
                show.Invoke(menu, new object[] { Enum.Parse(show.GetParameters()[0].ParameterType, "Player"), true });
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Open RESHAPE page: could not show the Character screen (" + ex.Message + ")");
                return false;
            }
        }

        /// <summary>Opens the page once the Character screen shows (up to five seconds).</summary>
        internal static System.Collections.IEnumerator OpenWhenShown()
        {
            float until = Time.realtimeSinceStartup + 5f;
            while (Time.realtimeSinceStartup < until)
            {
                yield return null;
                if (Open())
                {
                    yield break;
                }
            }
            Plugin.Log.LogWarning("Open RESHAPE page: the Character screen did not show");
        }

        /// <summary>A copy of one of the screen's tabs with its own label, not selected.</summary>
        internal static Tab CloneTab(Tab source, Transform parent, string label)
        {
            var go = Object.Instantiate(source.gameObject, parent, false);
            go.name = label;
            foreach (var text in go.GetComponentsInChildren<LocalizedText>(true))
            {
                SetRaw(text, label);
            }
            var tab = go.GetComponent<Tab>();
            tab.SetInteractable(true);
            tab.UpdateVisual(false);
            return tab;
        }

        /// <summary>Shows the text as it is: not looked up in the game's strings, which have some of the same words.</summary>
        internal static void SetRaw(LocalizedText text, string value)
        {
            text.LocalizationKey = "{0}";
            text.SetFormatValues(value);
            foreach (var label in text.GetComponentsInChildren<TMP_Text>(true))
            {
                if (label != null)
                {
                    label.text = value;
                }
            }
        }

        private static float X(Component c) => ((RectTransform)c.transform).anchoredPosition.x;

        /// <summary>The tab row as text: its layout, then each tab's name, whether it shows, and where it is.</summary>
        internal static string RowState(Transform row)
        {
            var parts = new List<string>();
            var layout = row.GetComponent<LayoutGroup>();
            parts.Add($"{row.name} {(row.gameObject.activeInHierarchy ? "on" : "off")}, layout {(layout == null ? "none" : layout.GetType().Name + (layout.enabled ? "" : " (off)"))}, {((RectTransform)row).rect.width:0} px wide");
            for (int i = 0; i < row.childCount; i++)
            {
                var child = row.GetChild(i) as RectTransform;
                if (child == null || child.GetComponent<Tab>() == null)
                {
                    continue;
                }
                var corners = Il2CppCompat.WorldCorners(child);
                parts.Add($"{child.name} {(child.gameObject.activeSelf ? "on" : "off")} at {child.anchoredPosition.x:0} (screen x {corners[0].x:0}-{corners[2].x:0} of {Screen.width})");
            }
            return string.Join("; ", parts);
        }

        /// <summary>
        /// A moment after the screen shows: logs the row once (and again if the tab is hidden or off the screen), and
        /// shows the tab again if something hid it.
        /// </summary>
        internal static System.Collections.IEnumerator CheckLater(InventoryScreen screen)
        {
            for (int i = 0; i < 5; i++)
            {
                yield return null;
            }
            if (screen != null && (screen._tabDictionary == null || !screen._tabDictionary.ContainsKey(Key)))
            {
                Ensure(screen);
                JoinGroup(screen);
            }
            if (screen == null || screen._tabDictionary == null || !screen._tabDictionary.TryGetValue(Key, out var tab) || tab == null
                || !screen._tabDictionary.TryGetValue(EInventoryTab.Customization, out var tasks) || tasks == null)
            {
                Plugin.Log.LogWarning("Reshape tab is still missing after the Character screen opened");
                yield break;
            }
            var corners = Il2CppCompat.WorldCorners((RectTransform)tab.transform);
            var canvas = tab.GetComponentInParent<Canvas>();
            var eventCamera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            Vector2 corner0 = RectTransformUtility.WorldToScreenPoint(eventCamera, corners[0]);
            Vector2 corner2 = RectTransformUtility.WorldToScreenPoint(eventCamera, corners[2]);
            bool onScreen = corner2.x > 0f && corner0.x < Screen.width && corner2.y > 0f && corner0.y < Screen.height;
            if (!_rowLogged || !tab.gameObject.activeInHierarchy || !onScreen)
            {
                _rowLogged = true;
                Plugin.Log.LogInfo("Character screen tabs: " + RowState(tab.transform.parent));
            }
            if (tasks.gameObject.activeInHierarchy && !tab.gameObject.activeSelf)
            {
                Plugin.Log.LogInfo("Reshape tab was hidden: showing it again");
                tab.gameObject.SetActive(true);
            }
            if (!onScreen)
            {
                Plugin.Log.LogInfo("Reshape tab is off the screen");
            }
        }

        /// <summary>
        /// Keeps the tab right after the tabs before it, as far from the last of them as they are from each other, and
        /// never past the BACK button or the screen's edge.
        ///
        /// Other mods' tabs share the row. A tab that a mod puts after the last tab (and so after this one) is left after
        /// it: only the tabs before this one place it, so the two never keep stepping past each other. A mod that spaces
        /// the whole row (to make room) is left to it: the tab stays where it was put, as long as that is still after the
        /// tabs before it. With no room left at all, the tab stays at the right end, drawn over its neighbour, so it can
        /// always be clicked.
        /// </summary>
        internal sealed class TabPin : MonoBehaviour
        {
            public TabPin(System.IntPtr pointer) : base(pointer) { }

            public float Step;
            public RectTransform Back;
            internal ReshapePage Page;
            internal ITabController Binding;

            private void OnDestroy()
            {
                // A screen may be replaced before Unity finishes destroying its old tab.
                if (Binding != null && Controller?.Pointer == Binding.Pointer)
                {
                    Controller = null;
                }
                Il2CppTabController.Release(Binding);
                Page?.Release();
            }

            private bool _placed, _atEnd;
            private float _intended, _lastSet;
            private readonly List<RectTransform> _row = new List<RectTransform>();
            private readonly List<RectTransform> _tabs = new List<RectTransform>();
            private int _tabChildCount = -1;

            private void LateUpdate()
            {
                Place();
            }

            private static float Left(RectTransform t) => t.localPosition.x + t.rect.xMin * t.localScale.x;
            private static float Right(RectTransform t) => t.localPosition.x + t.rect.xMax * t.localScale.x;

            public void Place()
            {
                var me = (RectTransform)transform;
                var bar = me.parent as RectTransform;
                if (bar == null)
                {
                    return;
                }
                float actual = Left(me);
                if (_placed && Mathf.Abs(actual - _lastSet) > 0.5f)
                {
                    // Moved by someone else (a mod spacing the row): from there.
                    _intended = actual;
                }

                // The tabs before this one (all of them the first time). Tab components are cached: GetComponent
                // on every child every LateUpdate is IL2CPP interop, and the Character screen stays open for a while.
                int childCount = bar.childCount;
                if (_tabChildCount != childCount)
                {
                    _tabs.Clear();
                    for (int i = 0; i < childCount; i++)
                    {
                        var child = bar.GetChild(i) as RectTransform;
                        if (child != null && child.GetComponent<Tab>() != null)
                        {
                            _tabs.Add(child);
                        }
                    }
                    _tabChildCount = childCount;
                }
                _row.Clear();
                for (int i = 0; i < _tabs.Count; i++)
                {
                    var t = _tabs[i];
                    if (t == null || t == me || !t.gameObject.activeSelf)
                    {
                        continue;
                    }
                    if (!_placed || Left(t) < _intended + 1f)
                    {
                        _row.Add(t);
                    }
                }
                if (_row.Count == 0)
                {
                    return;
                }
                RectTransform last = null;
                float lastRight = float.NegativeInfinity;
                foreach (var t in _row)
                {
                    float right = Right(t);
                    if (last == null || right > lastRight)
                    {
                        last = t;
                        lastRight = right;
                    }
                }
                float lastLeft = Left(last);
                float previousRight = float.NegativeInfinity;
                foreach (var t in _row)
                {
                    if (t != last && Left(t) < lastLeft)
                    {
                        previousRight = Mathf.Max(previousRight, Right(t));
                    }
                }
                var min = last.anchorMin;
                var max = last.anchorMax;
                var pivot = last.pivot;
                if (me.anchorMin != min || me.anchorMax != max || me.pivot != pivot)
                {
                    me.anchorMin = min;
                    me.anchorMax = max;
                    me.pivot = pivot;
                }
                // The row's own gap (the game's tabs overlap a little at their slanted ends).
                float width = lastRight - lastLeft;
                float gap = float.IsNegativeInfinity(previousRight) ? Step - width : lastLeft - previousRight;
                gap = Mathf.Clamp(gap, -0.5f * width, 40f);
                float want = lastRight + gap;
                _intended = want;

                // Never past BACK or the screen's right edge. Local points, because GetWorldCorners
                // does not fill a managed array on this build and a zero corner clamps the tab off the left.
                float limit = float.MaxValue;
                var canvas = bar.GetComponentInParent<Canvas>();
                var rootCanvas = canvas != null ? canvas.rootCanvas : null;
                if (rootCanvas != null && rootCanvas.transform is RectTransform root)
                {
                    Vector3 right = root.TransformPoint(new Vector3(root.rect.xMax, 0f, 0f));
                    limit = bar.InverseTransformPoint(right).x;
                }
                if (Back != null && Back.gameObject.activeInHierarchy)
                {
                    Vector3 backLeft = Back.TransformPoint(new Vector3(Back.rect.xMin, Back.rect.center.y, 0f));
                    limit = Mathf.Min(limit, bar.InverseTransformPoint(backLeft).x - 8f);
                }
                float myWidth = Right(me) - Left(me);
                bool atEnd = want + myWidth > limit;
                if (atEnd)
                {
                    want = limit - myWidth;
                }
                if (atEnd != _atEnd)
                {
                    _atEnd = atEnd;
                    Plugin.Log.LogInfo(atEnd
                        ? $"Reshape tab: no room after {last.name} before BACK, kept at the right end over it"
                        : $"Reshape tab: after {last.name}");
                }
                if (atEnd && me.GetSiblingIndex() != childCount - 1)
                {
                    // Over the tab it covers, so it shows and takes the click.
                    me.SetAsLastSibling();
                }

                float x = want - me.rect.xMin * me.localScale.x;
                var lp = me.localPosition;
                float y = last.localPosition.y;
                if (Mathf.Abs(lp.x - x) > 0.01f || Mathf.Abs(lp.y - y) > 0.01f)
                {
                    me.localPosition = new Vector3(x, y, lp.z);
                }
                _lastSet = Left(me);
                _placed = true;
            }
        }

        private static bool _rowLogged;

        /// <summary>Puts the Reshape tab into the screen's tab group when the group was built before the tab existed.</summary>
        internal static void JoinGroup(InventoryScreen screen)
        {
            if (screen == null || _made == null || screen._tabs == null)
            {
                return;
            }
            var group = screen._tabs;
            var current = group._tabs;
            int count = current == null ? 0 : current.Length;
            for (int i = 0; i < count; i++)
            {
                if (current[i] != null && current[i].Pointer == _made.Pointer)
                {
                    return;
                }
            }
            var next = new Il2CppReferenceArray<Tab>(count + 1);
            for (int i = 0; i < count; i++)
            {
                next[i] = current[i];
            }
            next[count] = _made;
            group._tabs = next;
            Plugin.Log.LogInfo("Reshape tab joined the Character screen tab group");
        }

        private static float _nextWatch = float.MaxValue;
        private static InventoryScreen _seenScreen;

        /// <summary>The Show patches hand over the screen they ran on, so the watch does not search the scene for it.</summary>
        internal static void NoteScreen(InventoryScreen screen)
        {
            if (screen != null)
            {
                _seenScreen = screen;
                _nextWatch = 0f;
            }
        }

        /// <summary>
        /// Backup for a Show patch that ran before the tab list existed. Show, InitTabs and CheckLater already add
        /// the tab; this does not poll, and it never searches the scene.
        /// </summary>
        internal static void WatchOpenScreen()
        {
            if (_nextWatch == float.MaxValue || Time.realtimeSinceStartup < _nextWatch)
            {
                return;
            }
            _nextWatch = float.MaxValue;
            var screen = FindOpenScreen();
            if (screen == null)
            {
                return;
            }
            bool listed = _made != null && _made.gameObject != null && screen._tabDictionary != null
                          && screen._tabDictionary.ContainsKey(Key);
            if (!listed)
            {
                Ensure(screen);
                JoinGroup(screen);
            }
            if (!_laterStarted && screen.isActiveAndEnabled)
            {
                _laterStarted = true;
                screen.StartCoroutine(CheckLater(screen));
            }
        }

        private static bool _laterStarted;

        static InventoryScreen FindOpenScreen()
        {
            if (_madeFor != null && _madeFor.isActiveAndEnabled)
            {
                return _madeFor;
            }
            if (_seenScreen != null && _seenScreen.isActiveAndEnabled)
            {
                return _seenScreen;
            }
            return null;
        }

        static void ShowHeld(Tab tab)
        {
            if (tab == null || tab.gameObject == null)
            {
                return;
            }
            if (!tab.gameObject.activeSelf)
            {
                tab.gameObject.SetActive(true);
            }
            var pin = tab.GetComponent<TabPin>();
            if (pin != null)
            {
                pin.Place();
            }
        }

        internal static void ForgetUnsafeSavedTab(InventoryScreen screen)
        {
            if (screen == null)
            {
                return;
            }
            try
            {
                var controller = screen.ScreenController;
                if (controller == null)
                {
                    return;
                }
                var last = controller.LastSelectedTab;
                bool listed = screen._tabDictionary != null && screen._tabDictionary.ContainsKey(Key);
                if (last.HasValue && last.Value == Key && (Controller == null || !listed))
                {
                    controller._LastSelectedTab_k__BackingField = new Il2CppSystem.Nullable<EInventoryTab>(false, default);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("Reshape tab: could not clear the saved tab (" + ex.Message + ")");
            }
        }
    }

    internal static class ReshapeTabPatch
    {
        public static void Enable()
        {
            if (TargetMethod() == null) throw new Exception("InventoryScreen.Show with 10 parameters not found");
            new ShowPatch().Enable();
            new ControllerShowPatch().Enable();
            new InitTabsPatch().Enable();
            new ControllerPatch().Enable();
            new ClickPatch().Enable();
        }

        private static MethodBase TargetMethod()
        {
            return AccessTools.GetDeclaredMethods(typeof(InventoryScreen))
                .FirstOrDefault(m => m.Name == nameof(InventoryScreen.Show) && m.GetParameters().Length == 10);
        }

        private sealed class ShowPatch : SPTushonka.Reflection.Patching.ModulePatch
        {
            protected override MethodBase GetTargetMethod() => TargetMethod();

            [SPTushonka.Reflection.Patching.PatchPrefix]
            public static void Prefix(InventoryScreen __instance)
            {
                ReshapeTab.NoteScreen(__instance);
                ReshapeTab.ForgetUnsafeSavedTab(__instance);
                ReshapeTab.Ensure(__instance);
            }

            [SPTushonka.Reflection.Patching.PatchPostfix]
            public static void Postfix(InventoryScreen __instance)
            {
                if (__instance == null)
                {
                    return;
                }
                // Show builds the tab list. The prefix often runs before that list exists.
                ReshapeTab.Ensure(__instance);
                ReshapeTab.JoinGroup(__instance);
                if (__instance.isActiveAndEnabled)
                {
                    __instance.StartCoroutine(ReshapeTab.CheckLater(__instance));
                }
            }
        }

        // The game opens the Character screen through this Show. The 10-argument Show is private and may not be the call that runs.
        private sealed class ControllerShowPatch : SPTushonka.Reflection.Patching.ModulePatch
        {
            protected override MethodBase GetTargetMethod() =>
                AccessTools.DeclaredMethod(typeof(InventoryScreen), nameof(InventoryScreen.Show), new[] { typeof(InventoryScreen.InventoryScreenController) });

            [SPTushonka.Reflection.Patching.PatchPrefix]
            public static void Prefix(InventoryScreen __instance)
            {
                ReshapeTab.NoteScreen(__instance);
                ReshapeTab.ForgetUnsafeSavedTab(__instance);
            }

            [SPTushonka.Reflection.Patching.PatchPostfix]
            public static void Postfix(InventoryScreen __instance)
            {
                if (__instance == null)
                {
                    return;
                }
                ReshapeTab.Ensure(__instance);
                ReshapeTab.JoinGroup(__instance);
            }
        }

        // InitTabs builds the tab list. Adding the Reshape tab after that list exists is what puts it on the screen.
        private sealed class InitTabsPatch : SPTushonka.Reflection.Patching.ModulePatch
        {
            protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(InventoryScreen), "InitTabs");

            [SPTushonka.Reflection.Patching.PatchPostfix]
            public static void Postfix(InventoryScreen __instance)
            {
                if (__instance == null)
                {
                    return;
                }
                ReshapeTab.NoteScreen(__instance);
                ReshapeTab.Ensure(__instance);
                ReshapeTab.JoinGroup(__instance);
            }
        }

        // CreateTabController is a switch over the game's tabs and throws for the Reshape key.
        private sealed class ControllerPatch : SPTushonka.Reflection.Patching.ModulePatch
        {
            protected override MethodBase GetTargetMethod() =>
                AccessTools.Method(typeof(InventoryScreen), "CreateTabController");

            [SPTushonka.Reflection.Patching.PatchPrefix]
            public static bool Prefix(EInventoryTab tab, ref ITabController __result)
            {
                if (tab != ReshapeTab.Key || ReshapeTab.Controller == null)
                {
                    return true;
                }
                __result = ReshapeTab.Controller;
                return false;
            }
        }

        // A tab added after the group was built is not in the group's click list. Show it when it is clicked.
        private sealed class ClickPatch : SPTushonka.Reflection.Patching.ModulePatch
        {
            protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Tab), nameof(Tab.HandlePointerClick));

            [SPTushonka.Reflection.Patching.PatchPostfix]
            public static void Postfix(Tab __instance)
            {
                if (__instance == null || __instance.GetComponent<ReshapeTab.TabPin>() == null)
                {
                    return;
                }
                var screen = ReshapeTab.OpenScreen;
                if (screen != null && screen._tabs != null)
                {
                    screen._tabs.Show(__instance);
                }
            }
        }
    }

    /// <summary>The Reshape page, made the first time it is shown.</summary>
    internal sealed partial class ReshapePage
    {
        private static readonly MemberInfo ProfileField = Il2CppCompat.Field(typeof(InventoryScreen), "_profile");
        private static readonly MemberInfo EquippedSuitesField = Il2CppCompat.Field(typeof(InventoryScreen), "_equippedSuites");
        private static readonly MemberInfo InventoryField = Il2CppCompat.Field(typeof(InventoryScreen), "_inventoryController");

        // Room left of the controls for their labels, which the game's settings controls draw to their left.
        private const float LabelRoom = 320f;
        private const float RowGap = 8f;

        private readonly InventoryScreen _screen;
        private readonly Tab _tabSource;
        private readonly ReshapePreview _preview = new ReshapePreview();
        private readonly List<Action> _refreshers = new List<Action>();
        private readonly List<Section> _sections = new List<Section>();
        private ConfigFile _config;
        private GameObject _root;
        private InventoryPlayerModelWithStatsWindow _window;
        private ScrollRect _scroll, _tabScroll;
        private TabGroup _sectionTabs;
        private List<Tab> _tabs;
        private Section _section;
        private ReshapeSculpt _sculpt;
        private RowFocus _focus;
        private readonly Dictionary<ConfigEntryBase, RectTransform> _rows = new Dictionary<ConfigEntryBase, RectTransform>();
        private readonly Dictionary<ConfigEntryBase, TMP_Text> _labels = new Dictionary<ConfigEntryBase, TMP_Text>();
        private readonly GearProfile _gearProfile = new GearProfile();
        private SettingSelectSlider _pose;
        private DefaultUIButton _pause, _gear, _random, _compare, _undo, _redo, _default, _lock, _paste, _light;
        // The list, made not changeable while the page is locked.
        private CanvasGroup _listGroup;
        private readonly List<ConfigEntryBase> _entries = new List<ConfigEntryBase>();
        // Undo: the page's settings after each change; changes in one frame, and one slider's drag, are one step.
        private readonly List<object[]> _history = new List<object[]>();
        private int _at = -1;
        private object _lastEntry;
        private int _lastFrame;
        private float _lastTime;
        private bool _applying;
        private TMP_Text _labelStyle;
        private float _rowWidth;
        private int _posesShown = -1;
        private bool _shown, _refreshing, _alignLogged, _alignPending, _previewing;
        // The PER ITEM section: which worn part is being given its own values, and what is worn.
        private int _outfitPart;
        private string[] _wornKeys = new string[3], _wornNames = new string[3];
        private Reshaper.Resolved _wornShape;
        // Search: every row by its section, name and tooltip; the box, and which match is shown.
        private readonly List<(Section Section, RectTransform Row, string Name, string Tip)> _searchRows =
            new List<(Section, RectTransform, string, string)>();
        private TMP_InputField _search;
        private TMP_Text _searchLabel;
        private int _searchAt;
        // PRESETS: the name typed, the saved preset and backup chosen, and a Delete waiting for its second click.
        private TMP_InputField _presetName;
        private int _presetAt, _backupAt;
        private float _deleteUntil = -1f;
        private DefaultUIButton _delete;
        // Other plugins' tabs (PageTabs): which were made into the page, and the body they were last told of.
        private readonly List<PageTabs.Entry> _pluginTabs = new List<PageTabs.Entry>();
        private int _pluginTabsGeneration = -1;
        private PlayerBody _toldBody;
        private string _toldDress;
        private SoundSettingsTab _prefabs;
        // The old buttons under the list that the frame's own words stand in for.
        private readonly List<DefaultUIButton> _oldFoot = new List<DefaultUIButton>();

        public ReshapePage(InventoryScreen screen, Tab tabSource)
        {
            _screen = screen;
            _tabSource = tabSource;
        }

        /// <summary>The page last shown; null before any.</summary>
        internal static ReshapePage Current;

        /// <summary>Made again at once if it is shown (a setting changed which pages it lists); else on its next open.</summary>
        internal static void RemakeShown()
        {
            var page = Current;
            if (page == null || !page._shown)
            {
                return;
            }
            page.TryHide();
            page.Show();
        }

        public void Show()
        {
            Current = this;
            try
            {
                if (_root != null && !_shown && _pluginTabsGeneration != PageTabs.Generation)
                {
                    // A plugin added or took away a tab since the page was made: made again, with it.
                    Discard();
                }
                if (_root == null)
                {
                    try
                    {
                        Build();
                    }
                    catch
                    {
                        // Not left half made: the next time the tab opens, it is made again from the start.
                        Discard();
                        throw;
                    }
                }
                _root.SetActive(true);
                if (_sculpt != null)
                {
                    _sculpt.enabled = true;
                }
                var profile = (Profile)Il2CppCompat.GetValue(ProfileField, _screen);
                // As on the Achievements tab: the inventory only in raid (the character then shows what is worn now).
                bool inRaid = _screen.ScreenController != null && _screen.ScreenController.InRaid;
                var inventory = inRaid ? (InventoryController)Il2CppCompat.GetValue(InventoryField, _screen) : null;
                // Shown from here on, so hiding the page undoes all of this even if a later step fails.
                _shown = true;
                _preview.Attach(_window._playerModelView, _window._rotator);
                _config.SettingChanged -= OnSettingChanged;
                _config.SettingChanged += OnSettingChanged;
                _window.Show(profile, _screen._backEndSession, inventory, false, false);
                _preview.NoteFront();
                // The character loads after the page shows: centre the pose bar under it again once it is there.
                _window._playerModelView.LoadingCompletedEvent -= OnModelLoaded;
                _window._playerModelView.LoadingCompletedEvent += OnModelLoaded;
                // The section first, so the list is never left empty when a later step fails.
                ShowSection(_sectionTabs._selectedTab ?? _tabs[0], false);
                Reshaper.SetShowMade(null);
                Try(ApplyLock);
                Try(HideStats);
                Try(() => Record(null));
                // A backup of the settings as the page finds them, so what is changed on this visit can be taken back later.
                Try(() => SavedSettings.Backup(Capture(), GearProfiles.State()));
                Refresh();
                Try(UpdateButtons);
                Canvas.ForceUpdateCanvases();
                Try(Center);
                ShowSection(_sectionTabs._selectedTab ?? _tabs[0]);
                Try(AlignUnder);
                Try(FrameShown);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Reshape page: {ex}");
            }
        }

        /// <summary>Runs one step of showing the page; a failure is logged and the rest still runs.</summary>
        private static void Try(Action step)
        {
            try
            {
                step();
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Reshape page: {ex}");
            }
        }

        /// <summary>Disconnect the page when the inventory screen destroys its tab.</summary>
        internal void Release()
        {
            TryHide();
            if (Current == this)
            {
                Current = null;
            }
            Discard();
        }

        /// <summary>Clear built controls and callbacks so a later open can rebuild them.</summary>
        private void Discard()
        {
            if (PageTabs.Page == this)
            {
                PageTabs.Page = null;
            }
            _pluginRows.Clear();
            foreach (var section in _sections)
            {
                Il2CppTabController.Release(section.Binding);
            }
            if (_root != null)
            {
                Object.Destroy(_root);
            }
            _root = null;
            _window = null;
            _scroll = null;
            _tabScroll = null;
            _sectionTabs = null;
            _tabs = null;
            _section = null;
            _sculpt = null;
            _focus = null;
            _listGroup = null;
            _sections.Clear();
            _refreshers.Clear();
            _rows.Clear();
            _labels.Clear();
            _entries.Clear();
            _searchRows.Clear();
            _search = null;
            _presetName = null;
            _delete = null;
            _pluginTabs.Clear();
            _pluginTabsGeneration = -1;
            _toldBody = null;
            _toldDress = null;
            _oldFoot.Clear();
            FrameDiscard();
        }

        public Task<bool> TryHide()
        {
            try
            {
                if (_shown)
                {
                    _shown = false;
                    _previewing = false;
                    _randomShown = false;
                    _chosenGear = false;
                    if (_config != null)
                    {
                        _config.SettingChanged -= OnSettingChanged;
                    }
                    Try(() => Reshaper.SetShowMade(null));
                    TellPluginTabs(null);
                    foreach (var entry in _pluginTabs)
                    {
                        if (entry.Closed != null)
                        {
                            PageTabs.Call(entry, "closed", entry.Closed);
                        }
                    }
                    Try(_preview.Detach);
                    if (_window != null)
                    {
                        _window._playerModelView.LoadingCompletedEvent -= OnModelLoaded;
                        Try(_window.Close);
                    }
                }
                if (_root != null)
                {
                    _root.SetActive(false);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Reshape page: {ex}");
            }
            return Task.FromResult(true);
        }

        // ---- building ----

        private void Build()
        {
            _config = Plugin.Reshape.ConfigFile;
            var settings = CommonUI.Instance.SettingsScreen;
            var prefabs = settings._soundSettingsScreen;
            _prefabs = prefabs;
            _labelStyle = prefabs._togglePrefab.Text.GetComponent<TMP_Text>();

            var tasksPanel = _screen._tasksScreen.transform;
            _root = Il2CppCompat.UiObject("Reshape Panel");
            _root.SetActive(false);
            var root = (RectTransform)_root.transform;
            root.SetParent(tasksPanel.parent, false);
            Stretch(root);
            root.SetSiblingIndex(tasksPanel.GetSiblingIndex() + 1);

            // Left: the character, as on the Overall and Achievements tabs. Clothing is changed on the Overall tab.
            _window = Object.Instantiate(FindWindow(), root, false);
            _window.name = "Character";
            if (_window._clothingPanel != null)
            {
                Object.Destroy(_window._clothingPanel.gameObject);
                _window._clothingPanel = null;
            }
            BuildPoseControls(prefabs, _screen._backButton);
            BuildTurn();
            // The buttons under the character are centred on it once it is drawn; until then they are tried again.
            _alignPending = true;
            _root.AddComponent<Ticker>().Act = () =>
            {
                if (_shown && _alignPending)
                {
                    Canvas.ForceUpdateCanvases();
                    AlignUnder();
                }
            };

            // Right: the settings, in sections.
            var right = NewRect("Settings", root);
            right.anchorMin = new Vector2(0.352f, 0.13f);
            right.anchorMax = new Vector2(0.987f, 1f);
            right.offsetMin = Vector2.zero;
            right.offsetMax = new Vector2(0f, -48f);
            var tabRow = NewRect("Sections", right);
            tabRow.anchorMin = new Vector2(0f, 1f);
            tabRow.anchorMax = Vector2.one;
            tabRow.pivot = new Vector2(0.5f, 1f);
            tabRow.sizeDelta = new Vector2(0f, 36f);
            var panel = NewRect("Panel", right);
            Stretch(panel);
            // Under the tabs, the search line; then the list.
            panel.offsetMax = new Vector2(0f, -76f);
            var border = AddBackground(panel);
            _scroll = MakeScroll(panel);
            border?.SetAsLastSibling();

            BuildSections(prefabs);
            BuildPluginTabs();
            var tabs = new List<Tab>();
            // As far apart as the game's tabs, always; when more tabs than the row has room for, the row scrolls sideways
            // (wheel or drag) instead of pushing them over each other. The view reaches a little above and below the row
            // so a lit tab's glow is not cut.
            const float step = 174f, reach = 10f;
            var view = NewRect("View", tabRow);
            Stretch(view);
            view.offsetMin = new Vector2(0f, -reach);
            view.offsetMax = new Vector2(0f, reach);
            view.gameObject.AddComponent<RectMask2D>();
            view.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0f);  // takes the wheel between tabs
            var strip = NewRect("Strip", view);
            strip.anchorMin = Vector2.zero;
            strip.anchorMax = new Vector2(0f, 1f);
            strip.pivot = Vector2.zero;
            float tabWidth = 0f;
            for (int i = 0; i < _sections.Count; i++)
            {
                var tab = ReshapeTab.CloneTab(_tabSource, strip, _sections[i].Name);
                var rt = (RectTransform)tab.transform;
                rt.anchorMin = rt.anchorMax = Vector2.zero;
                rt.pivot = Vector2.zero;
                rt.anchoredPosition = new Vector2(i * step, 2f + reach);
                tabWidth = Mathf.Max(tabWidth, rt.rect.width);
                var section = _sections[i];
                section.Binding = Il2CppTabController.Bind(section.Show, section.TryHide);
                tab.Init(section.Binding);
                tabs.Add(tab);
            }
            strip.sizeDelta = new Vector2((_sections.Count - 1) * step + Mathf.Max(tabWidth, step), 0f);
            strip.anchoredPosition = Vector2.zero;
            _tabScroll = view.gameObject.AddComponent<ScrollRect>();
            _tabScroll.viewport = view;
            _tabScroll.content = strip;
            _tabScroll.horizontal = true;
            _tabScroll.vertical = false;
            _tabScroll.movementType = ScrollRect.MovementType.Clamped;
            _tabScroll.scrollSensitivity = 40f;
            _tabScroll.inertia = false;
            Plugin.Log.LogInfo($"Reshape page: {_sections.Count} section tabs, {strip.sizeDelta.x:0} px of tabs in {view.rect.width:0} px");
            _sectionTabs = new TabGroup(tabs.ToArray(), tabs[0]);
            _tabs = tabs;
            BuildSearch(prefabs, right);
            _listGroup = _scroll.content.gameObject.AddComponent<CanvasGroup>();
            _focus = _scroll.gameObject.AddComponent<RowFocus>();
            _focus.Scroll = _scroll;
            _focus.Hold = () => _sculpt != null && _sculpt.Dragging;

            // Under the list, from the right: Default, Settings, then "?", each as wide as its word, the words an even gap
            // apart (the Back button they copy is much wider than a word, so its hover glow ran under the next button).
            float x = float.NaN;
            var sizes = new List<string>();
            foreach (var (text, action) in new (string, Action)[] { ("Default", ResetSection), ("Settings", OpenSettings), ("?", null) })
            {
                var button = Small(text == "?" ? BuildHelp(right) : MakeButton(_screen._backButton, right, text, action));
                if (text == "Settings")
                {
                    IconOnly(button, "settings", "Settings: the game's mod settings window");
                }
                var rt = (RectTransform)button.transform;
                rt.anchorMin = rt.anchorMax = new Vector2(1f, 0f);
                rt.pivot = Vector2.one;
                float wide = rt.rect.width, width = FitWidth(button, text);
                if (float.IsNaN(x))
                {
                    x = -Mathf.Max(0f, wide - width) * 0.5f;  // Default's word stays where it was
                }
                rt.anchoredPosition = new Vector2(x, -12f);
                x -= width + ButtonGap;
                sizes.Add($"{text} {wide:0}->{width:0}");
                if (text == "Default") _default = button;
                else _oldFoot.Add(button);
            }
            // From the left: Undo, Redo, Lock, Light. Light's clicks are all read by LightClicks (left, right, middle).
            x = 0f;
            foreach (var (text, other, action) in new (string, string, Action)[]
                     { ("Undo", null, Undo), ("Redo", null, Redo), ("Lock", "Unlock", ToggleLock), ("Light", null, () => { }) })
            {
                var button = Small(MakeButton(_screen._backButton, right, text, action));
                if (text == "Lock")
                {
                    IconOnly(button, "unlocked", LockTip(false));
                }
                if (text == "Light")
                {
                    IconOnly(button, "light", LightTip());
                    button.gameObject.AddComponent<LightClicks>().Step = StepLight;
                    _light = button;
                }
                var rt = (RectTransform)button.transform;
                rt.anchorMin = rt.anchorMax = Vector2.zero;
                rt.pivot = new Vector2(0f, 1f);
                float wide = rt.rect.width, width = other != null ? FitWidth(button, text, other) : FitWidth(button, text);
                rt.anchoredPosition = new Vector2(x, -12f);
                x += width + ButtonGap;
                sizes.Add($"{text} {wide:0}->{width:0}");
                if (text == "Undo") _undo = button;
                if (text == "Redo") _redo = button;
                if (text == "Lock") _lock = button;
            }
            // Then the quick switches: the body reshape, the gear reshape and all of CCC, each on or off at a click.
            _quick.Clear();
            foreach (var (name, icon, _) in QuickSwitches())
            {
                var button = Small(MakeButton(_screen._backButton, right, name, () => FlipQuick(name)));
                IconOnly(button, icon, name);
                var rt = (RectTransform)button.transform;
                rt.anchorMin = rt.anchorMax = Vector2.zero;
                rt.pivot = new Vector2(0f, 1f);
                float width = FitWidth(button, name);
                rt.anchoredPosition = new Vector2(x, -12f);
                x += width + ButtonGap;
                _quick.Add((button, name));
            }
            UpdateQuick();
            Plugin.Log.LogInfo("Reshape page buttons: " + string.Join(", ", sizes));

            _preview.PosesChanged = UpdatePoses;
            BuildFrame(right, panel, tabRow, (RectTransform)_window.transform.Find("Pose"));
            Plugin.Log.LogInfo($"Reshape page made: {_refreshers.Count} settings, rows {_rowWidth:0}px wide");
        }

        private InventoryPlayerModelWithStatsWindow FindWindow()
        {
            InventoryPlayerModelWithStatsWindow window = null;
            if (_screen._achievementsScreen != null)
            {
                window = _screen._achievementsScreen.GetComponentInChildren<InventoryPlayerModelWithStatsWindow>(true);
            }
            if (window == null)
            {
                window = _screen.GetComponentInChildren<InventoryPlayerModelWithStatsWindow>(true);
            }
            return window ?? throw new InvalidOperationException("no character window in the Character screen");
        }

        /// <summary>Under the character: the pose, then pause, all gear, random gear and the compare button.</summary>
        private void BuildPoseControls(SoundSettingsTab prefabs, DefaultUIButton buttonSource)
        {
            var under = NewRect("Pose", _window.transform);
            under.anchorMin = Vector2.zero;
            under.anchorMax = new Vector2(1f, 0f);
            under.pivot = new Vector2(0.5f, 1f);
            under.sizeDelta = new Vector2(0f, 150f);
            under.anchoredPosition = new Vector2(0f, -10f);

            _pose = MakeChoice(prefabs, under, "Pose", 0f, out float height);
            _pose.Slider.Show(_preview.PoseNames());
            _pose.Slider.Bind(i => _preview.SetPose(i));
            Track(_pose).gameObject.AddComponent<NotchTip>().Names = _preview.PoseNames;


            _pause = MakeButton(buttonSource, under, "Pause", () =>
            {
                _preview.SetPaused(!_preview.Paused);
                UpdateButtons();
            });
            _gear = MakeButton(buttonSource, under, HideWord, ToggleGear);
            // Random gear on the page's character, a new set each click.
            _random = MakeButton(buttonSource, under, RandomWord, ShowRandomGear);
            // Shows the character as made while it is on, to compare (placeholder words until it has its own icons).
            _compare = MakeButton(buttonSource, under, CompareOff, () =>
            {
                Reshaper.SetShowMade(Reshaper.ShowMade == null ? _preview.Body : null);
                UpdateButtons();
            });
            Small(_pause);
            Small(_gear);
            Small(_random);
            Small(_compare);
            IconOnly(_pause, "pause", "Pause the pose");
            IconOnly(_compare, "female", CompareTip(false));
            FitWidth(_pause, "Pause", "Resume");
            FitWidth(_gear, HideWord, ShowWord);
            FitWidth(_random, RandomWord);
            FitWidth(_compare, CompareOff, CompareOn);
            float buttonsY = -height - 10f;
            var pauseRt = (RectTransform)_pause.transform;
            pauseRt.anchorMin = pauseRt.anchorMax = new Vector2(0.5f, 1f);
            pauseRt.pivot = Vector2.one;
            pauseRt.anchoredPosition = new Vector2(-5f, buttonsY);
            var gearRt = (RectTransform)_gear.transform;
            gearRt.anchorMin = gearRt.anchorMax = new Vector2(0.5f, 1f);
            gearRt.pivot = new Vector2(0f, 1f);
            gearRt.anchoredPosition = new Vector2(5f, buttonsY);
            var compareRt = (RectTransform)_compare.transform;
            compareRt.anchorMin = compareRt.anchorMax = new Vector2(0.5f, 1f);
            compareRt.pivot = new Vector2(0f, 1f);
            compareRt.anchoredPosition = new Vector2(15f + gearRt.rect.width, buttonsY);
            var randomRt = (RectTransform)_random.transform;
            randomRt.anchorMin = randomRt.anchorMax = new Vector2(0.5f, 1f);
            randomRt.pivot = new Vector2(0f, 1f);
            randomRt.anchoredPosition = new Vector2(25f + gearRt.rect.width + compareRt.rect.width, buttonsY);
        }

        private readonly List<(DefaultUIButton Button, string Name)> _quick = new List<(DefaultUIButton, string)>();
        private float _quickAt;

        /// <summary>The quick switches by the Undo bar: name, icon and what a click does. CCC's only when CCC offers it.</summary>
        private static IEnumerable<(string Name, string Icon, Action Flip)> QuickSwitches()
        {
            yield return ("Body", "body", () => Plugin.ReshapeBody.Value = !Plugin.ReshapeBody.Value);
            yield return ("Gear", "gear", () => Plugin.ReshapeGear.Value = !Plugin.ReshapeGear.Value);
            if (CccSupport.HasSwitches)
            {
                yield return ("CCC", "ccc", () => CccSupport.SetEnabled("all", !CccSupport.Enabled("all")));
            }
        }

        private void FlipQuick(string name)
        {
            if (Plugin.PageLocked.Value)
            {
                return;
            }
            QuickSwitches().FirstOrDefault(q => q.Name == name).Flip?.Invoke();
            UpdateQuick();
            Plugin.Log.LogInfo($"Reshape page: quick switch {name} {(QuickOn(name) ? "on" : "off")}");
        }

        private static bool QuickOn(string name) =>
            name == "Body" ? Plugin.ReshapeBody.Value : name == "Gear" ? Plugin.ReshapeGear.Value : CccSupport.Enabled("all");

        private static string QuickTip(string name, bool on)
        {
            string what = name == "Body" ? "Body reshape" : name == "Gear" ? "Gear reshape (CCC's gear placing too)"
                : "Complicated Characters Core: physics, retarget, faces, head tracking";
            return $"{what}: {(on ? "on" : "off")}. Click to turn it {(on ? "off" : "on")}";
        }

        /// <summary>Each quick switch's icon full when on, faint when off, and its tip saying which.</summary>
        private void UpdateQuick()
        {
            foreach (var (button, name) in _quick)
            {
                if (button == null)
                {
                    continue;
                }
                bool on = QuickOn(name);
                IconOnly(button, name.ToLowerInvariant(), QuickTip(name, on));
                if (_icons.TryGetValue(button, out var made))
                {
                    made.Icon.color = new Color(1f, 1f, 1f, on ? 1f : 0.3f);
                }
            }
        }

        private const string CompareOff = "Original", CompareOn = "Reshaped";

        private static string CompareTip(bool original) =>
            original ? "Showing the character without the reshape. Click for the reshaped body." : "Showing the reshaped body. Click for the character without the reshape.";

        private static string LightTip() =>
            $"Light: {PreviewLook.Current}. Left click: next, right click: back, middle click: {PreviewLook.Presets[0]}";

        /// <summary>The view's next (1), last (-1) or default (0) lighting preset; the view only, no setting of the body.</summary>
        private void StepLight(int step)
        {
            PreviewLook.Step(step);
            if (_light != null)
            {
                IconOnly(_light, "light", LightTip());
            }
            Toast("Light: " + PreviewLook.Current);
            Plugin.Log.LogInfo("Reshape page: light " + PreviewLook.Current);
        }

        /// <summary>Left click: the next preset; right click: the last; middle click: the default.</summary>
        private sealed class LightClicks : MonoBehaviour, IPointerClickHandler
        {
            public LightClicks(System.IntPtr pointer) : base(pointer) { }

            public Action<int> Step;

            public void OnPointerClick(PointerEventData data)
            {
                int step = data.button == PointerEventData.InputButton.Right ? -1 : data.button == PointerEventData.InputButton.Middle ? 0 : 1;
                Step?.Invoke(step);
            }
        }

        private static string LockTip(bool locked) =>
            locked ? "Locked, nothing on the page can change: click to unlock" : "Unlocked: click to lock the page against changes";

        private const string HideWord = "HIDE GEAR", ShowWord = "SHOW GEAR", RandomWord = "RANDOM GEAR";

        private bool InRaid => _screen != null && _screen.ScreenController != null && _screen.ScreenController.InRaid;

        private void ToggleGear()
        {
            // A dev browser look stays on: the gear only hides or shows on it.
            if ((_lookParts != null && _previewing && !_randomShown) || _chosenGear)
            {
                _preview.SetGearHidden(!_preview.GearHidden);
                UpdateButtons();
                return;
            }
            // Random gear with a look picked: the look again, in the real gear.
            if (_lookParts != null && _randomShown && WearForLook(_lookParts))
            {
                return;
            }
            // In random gear, or hidden, it brings back what is really worn.
            _preview.SetGearHidden(!_previewing && !_preview.GearHidden);
            ShowRealGear();
            UpdateButtons();
        }

        private void ShowRandomGear()
        {
            // Only in the menus: in raid the character shows the live inventory, which is left well alone.
            if (InRaid)
            {
                return;
            }
            PlayerVisualRepresentation look = null;
            try
            {
                look = PreviewGear.Make((Profile)Il2CppCompat.GetValue(ProfileField, _screen));
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Preview gear: {ex}");
            }
            if (look == null)
            {
                Toast("Preview gear could not be made", true);
            }
            else
            {
                if (_lookParts != null && look.Customization != null)
                {
                    // An outfit picked to look at stays on in random gear; only a copy of the customization is changed.
                    var dress = new BodyCustomization(look.Customization);
                    foreach (var part in _lookParts)
                    {
                        dress[part.Key] = part.Value;
                    }
                    look = new PlayerVisualRepresentation(look.Info, dress, look.Equipment);
                }
                _preview.SetGearHide(0);
                _previewing = true;
                _randomShown = true;
                _chosenGear = false;
                ShowCharacter(look, null);
            }
            UpdateButtons();
        }

        // The outfit parts picked to look at in the dev browser, kept through random gear; null when the worn look shows.
        private Dictionary<EBodyModelPart, MongoID> _lookParts;

        // The character shows random gear (with or without a look).
        private bool _randomShown;

        // The character shows gear picked in the dev browser's GEAR list (a look's or the worn outfit).
        private bool _chosenGear;

        /// <summary>True while the character shows gear picked in the dev browser.</summary>
        internal bool ShowingChosenGear => _shown && _previewing && _chosenGear;

        /// <summary>
        /// Shows the character, for a look only, in the given outfit parts (null: what is worn) and with the given gear on a
        /// clone of the equipment. Nothing is written to the profile, the inventory or the gear. False in raid or with no
        /// profile, or if no separate copy of the equipment could be made.
        /// </summary>
        internal bool ShowLookWithGear(IDictionary<EBodyModelPart, MongoID> parts, IDictionary<EquipmentSlot, MongoID> gear)
        {
            if (!_shown || InRaid)
            {
                return false;
            }
            var profile = (Profile)Il2CppCompat.GetValue(ProfileField, _screen);
            PlayerVisualRepresentation look = null;
            try
            {
                look = PreviewGear.MakeWith(profile, gear);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Preview gear: {ex}");
            }
            if (look == null)
            {
                return false;
            }
            if (parts != null && look.Customization != null)
            {
                var dress = new BodyCustomization(look.Customization);
                foreach (var part in parts)
                {
                    dress[part.Key] = part.Value;
                }
                look = new PlayerVisualRepresentation(look.Info, dress, look.Equipment);
            }
            _lookParts = parts != null ? new Dictionary<EBodyModelPart, MongoID>(parts) : null;
            _preview.SetGearHide(0);
            _previewing = true;
            _randomShown = false;
            _chosenGear = true;
            ShowCharacter(look, null);
            Try(UpdateButtons);
            return true;
        }

        /// <summary>The character back in what is really worn, if it was in random gear.</summary>
        private void ShowRealGear()
        {
            _lookParts = null;
            _randomShown = false;
            _chosenGear = false;
            if (_previewing)
            {
                _previewing = false;
                var profile = (Profile)Il2CppCompat.GetValue(ProfileField, _screen);
                ShowCharacter(profile.GetVisualEquipmentState(firstLevelItemsOnly: false), null);
            }
        }

        /// <summary>Loads the character again in these clothes and gear, facing the way it faces now.</summary>
        // Each ShowCharacter's number: a show overtaken by a newer one (quick clicks in the catalogue) does nothing when it ends.
        private int _showVersion;

        private async void ShowCharacter(PlayerVisualRepresentation look, InventoryController inventory)
        {
            int version = ++_showVersion;
            var view = _window._playerModelView;
            var turntable = _window._rotator;
            float yaw = turntable.CurrentYaw;
            Reshaper.SetShowMade(null);
            try
            {
                await view.Show(look, inventory, () =>
                {
                    if (_shown && version == _showVersion && view.ModelPlayerPoser != null)
                    {
                        turntable.Init(view.ModelPlayerPoser.transform);
                        turntable.SetRotation(yaw);
                    }
                }).AsManaged();
            }
            catch (Exception ex)
            {
                if (version != _showVersion)
                {
                    // A newer show took over: it is the one that counts.
                    Plugin.Log.LogInfo($"Reshape page: an earlier look gave way to a newer one ({ex.GetType().Name})");
                    return;
                }
                Plugin.Log.LogError($"Reshape page: character not shown: {ex}");
                if (_shown && _previewing)
                {
                    ShowRealGear();
                    Try(UpdateButtons);
                }
            }
        }

        private static SettingSelectSlider MakeChoice(SoundSettingsTab prefabs, RectTransform under, string label, float top, out float height)
        {
            var choice = Object.Instantiate(prefabs._selectSliderPrefab, under, false);
            choice.gameObject.SetActive(true);
            ReshapeTab.SetRaw(choice.Text, label);
            var rt = (RectTransform)choice.transform;
            height = Mathf.Max(30f, rt.rect.height);
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = Vector2.one;
            rt.pivot = new Vector2(0.5f, 1f);
            rt.offsetMin = new Vector2(90f, top - height);
            rt.offsetMax = new Vector2(-10f, top);
            return choice;
        }

        /// <summary>A choice's slider track (its caption's box is far wider than the caption, so the whole row is not used).</summary>
        private static RectTransform Track(SettingSelectSlider choice) =>
            choice.transform.Find("Slider") as RectTransform ?? (RectTransform)choice.transform;

        /// <summary>Only the character on this page: no name, experience, level, side, prestige or stats.</summary>
        private void HideStats()
        {
            var model = _window._playerModelView != null ? _window._playerModelView.transform : null;
            foreach (Component part in new Component[] { _window._nicknameLabel, _window._experienceLabel })
            {
                // With the icons beside them (the crown, the EXP badge) when they share a holder.
                var holder = part != null ? part.transform.parent : null;
                Hide(holder != null && holder != _window.transform && (model == null || !model.IsChildOf(holder)) ? holder : part?.transform);
            }
            foreach (Component part in new Component[] { _window._specialIcon, _window._playerLevelPanel, _window._shortStatsPanel,
                _window._sideImage, _window._prestigeImage, _window._prestigeHover })
            {
                Hide(part?.transform);
            }
        }

        /// <summary>See-through and not clickable, so the game showing it again changes nothing.</summary>
        private static void Hide(Transform part)
        {
            if (part == null)
            {
                return;
            }
            var group = part.GetComponent<CanvasGroup>() ?? part.gameObject.AddComponent<CanvasGroup>();
            group.alpha = 0f;
            group.interactable = false;
            group.blocksRaycasts = false;
        }

        /// <summary>
        /// The pose bar and its buttons centred under the character, the buttons level with Undo, Redo and Default.
        /// </summary>
        private void AlignUnder()
        {
            try
            {
                Align();
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Reshape page layout: {ex}");
            }
        }

        private void Align()
        {
            if (_undo == null)
            {
                return;
            }
            var under = (RectTransform)_pose.transform.parent;
            float rise = under.InverseTransformVector(new Vector3(0f, _undo.transform.position.y - _pause.transform.position.y, 0f)).y;
            bool found = CharacterMid(under, out float mid);
            foreach (var choice in new[] { _pose })
            {
                float across = found ? under.InverseTransformVector(new Vector3(mid - WorldMid(Track(choice)), 0f, 0f)).x : 0f;
                ((RectTransform)choice.transform).anchoredPosition += new Vector2(across, rise);
            }
            // The words (each at its longer wording, so they stay put when it changes) centred together, a gap apart.
            var buttons = new[] { (_pause, "Pause", "Resume"), (_gear, HideWord, ShowWord), (_random, RandomWord, RandomWord), (_compare, CompareOff, CompareOn) }
                .Where(b => b.Item1.gameObject.activeSelf).ToArray();
            var shifts = new float[buttons.Length];
            if (found)
            {
                float gap = under.TransformVector(new Vector3(30f, 0f, 0f)).x;
                var widths = buttons.Select(b => LabelWidth(b.Item1, b.Item2, b.Item3)).ToArray();
                float left = mid - (widths.Sum() + gap * (buttons.Length - 1)) * 0.5f;
                for (int i = 0; i < buttons.Length; i++)
                {
                    var rt = (RectTransform)buttons[i].Item1.transform;
                    shifts[i] = under.InverseTransformVector(new Vector3(left + widths[i] * 0.5f - WorldMid(rt), 0f, 0f)).x;
                    left += widths[i] + gap;
                }
            }
            if (!_alignLogged || (found && _alignPending))
            {
                _alignLogged = true;
                Plugin.Log.LogInfo($"Reshape page: controls centred under the character {(found ? "" : "(not drawn yet) ")}and {rise:0} up");
            }
            _alignPending = !found;
            for (int i = 0; i < buttons.Length; i++)
            {
                ((RectTransform)buttons[i].Item1.transform).anchoredPosition += new Vector2(shifts[i], rise);
            }
        }

        /// <summary>The wider of a button's two wordings, across the screen.</summary>
        private static float LabelWidth(DefaultUIButton button, string a, string b)
        {
            var label = button._headerLabel;
            if (label == null)
            {
                return 0f;
            }
            if (!label.enabled)
            {
                var rt = (RectTransform)button.transform;
                return rt.TransformVector(new Vector3(rt.rect.width, 0f, 0f)).x;
            }
            float width = Mathf.Max(label.GetPreferredValues(a.ToUpperInvariant()).x, label.GetPreferredValues(b.ToUpperInvariant()).x);
            return label.rectTransform.TransformVector(new Vector3(width, 0f, 0f)).x;
        }

        /// <summary>Where the character stands, across: false until it has been drawn.</summary>
        private bool CharacterMid(RectTransform under, out float mid)
        {
            mid = 0f;
            var canvas = under.GetComponentInParent<Canvas>();
            var camera = canvas != null && canvas.rootCanvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.rootCanvas.worldCamera : null;
            if (_sculpt == null || !_sculpt.CharacterOnScreen(out var point)
                || !RectTransformUtility.ScreenPointToWorldPointInRectangle(under, point, camera, out var world))
            {
                return false;
            }
            mid = world.x;
            return true;
        }

        private void OnModelLoaded()
        {
            if (_shown)
            {
                Canvas.ForceUpdateCanvases();
                AlignUnder();
                _preview.NoteFront();
            }
        }

        private static float WorldMid(RectTransform rect)
        {
            var corners = Il2CppCompat.WorldCorners(rect);
            return (corners[0].x + corners[2].x) * 0.5f;
        }

        private const float ButtonPad = 16f, ButtonGap = 24f, ButtonMin = 48f, BarWords = 0.7f;

        private const float IconSize = 40f;
        private readonly Dictionary<DefaultUIButton, (Image Icon, RowTip Tip)> _icons = new Dictionary<DefaultUIButton, (Image, RowTip)>();

        /// <summary>Shows a button as an icon in place of its word, with what it does named when the mouse rests on it.</summary>
        private void IconOnly(DefaultUIButton button, string icon, string tip)
        {
            var sprite = ButtonIcons.Get(icon);
            if (sprite == null)
            {
                return;
            }
            if (!_icons.TryGetValue(button, out var made))
            {
                var rt = NewRect("Icon", button.transform);
                rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
                rt.sizeDelta = new Vector2(IconSize, IconSize);
                var image = rt.gameObject.AddComponent<Image>();
                image.raycastTarget = false;
                image.preserveAspect = true;
                rt.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
                made = (image, button.GetComponent<RowTip>() ?? button.gameObject.AddComponent<RowTip>());
                _icons[button] = made;
                if (button._headerLabel != null)
                {
                    button._headerLabel.enabled = false;
                }
            }
            made.Icon.sprite = sprite;
            made.Tip.Text = tip;
        }

        /// <summary>A button of the bars under the page in smaller words than the Back button it copies; it keeps that size.</summary>
        private static DefaultUIButton Small(DefaultUIButton button)
        {
            button.SetRawText(button.name, Mathf.RoundToInt(button.HeaderSize * BarWords));
            return button;
        }

        /// <summary>
        /// Makes a copied button as wide as its word plus a margin: the button itself, any layout size it asks for, and
        /// any part of it (the hover glow) that is set wider than that. Returns the width.
        /// </summary>
        private static float FitWidth(DefaultUIButton button, params string[] words)
        {
            var rt = (RectTransform)button.transform;
            var label = button._headerLabel;
            float word = label != null && !label.enabled ? 0f : words.Max(w => label != null ? label.GetPreferredValues(w.ToUpperInvariant()).x : 120f);
            float width = Mathf.Max(ButtonMin, word + 2f * ButtonPad);
            foreach (var fitter in button.GetComponents<ContentSizeFitter>())
            {
                fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            }
            foreach (var element in button.GetComponents<LayoutElement>())
            {
                element.minWidth = element.preferredWidth = width;
                element.flexibleWidth = -1f;
            }
            rt.sizeDelta = new Vector2(width, rt.sizeDelta.y);
            foreach (RectTransform part in rt)
            {
                bool stretched = !Mathf.Approximately(part.anchorMin.x, part.anchorMax.x);
                if (!stretched && part.rect.width > width && (label == null || part != label.rectTransform))
                {
                    part.anchorMin = new Vector2(0.5f, part.anchorMin.y);
                    part.anchorMax = new Vector2(0.5f, part.anchorMax.y);
                    part.anchoredPosition = new Vector2(0f, part.anchoredPosition.y);
                    part.sizeDelta = new Vector2(width, part.sizeDelta.y);
                }
            }
            return width;
        }

        /// <summary>A "?" left of Settings: resting the mouse on it lists what the mouse does on the character.</summary>
        private DefaultUIButton BuildHelp(RectTransform right)
        {
            var help = MakeButton(_screen._backButton, right, "?", () => { });
            var tip = help.gameObject.AddComponent<RowTip>();
            tip.Delay = 0f;
            tip.Text = "On the character:\n" +
                "Drag a body part: shape it (hold Shift for fine steps)\n" +
                "Click a body part: find its slider\n" +
                "Right-drag, or drag off the body: turn\n" +
                "Scroll: zoom\n" +
                "Double-click: reset the view";
            return help;
        }

        /// <summary>
        /// The game turns the character as the mouse drags across it; a double click faces it front again, and dragging
        /// up or down on a body region shapes that region.
        /// </summary>
        private void BuildTurn()
        {
            if (_window._dragTrigger == null)
            {
                return;
            }
            var trigger = _window._dragTrigger.gameObject;
            var sculpt = trigger.AddComponent<ReshapeSculpt>();
            trigger.AddComponent<DoubleClick>().Action = () =>
            {
                if (_window._rotator != null)
                {
                    _window._rotator.SetRotation(_preview.FrontYaw);
                }
                sculpt.ResetView();
            };
            sculpt.Window = _window;
            sculpt.Preview = _preview;
            sculpt.Range = RegionRange;
            sculpt.Picked = ShowRegion;
            // Only on the tab that holds the body sliders: elsewhere a drag that starts on the body only turns it.
            sculpt.Allowed = () => _section != null && _section.Entries.Contains(Plugin.RegionSliders[0]);
            sculpt.Build(_labelStyle);
            _sculpt = sculpt;
            _root.AddComponent<PreviewLook>().Window = _window;
        }

        /// <summary>A region picked on the character: its slider's section is shown, the list brought to it and the row lit.</summary>
        private void ShowRegion(int region)
        {
            var entry = Plugin.RegionSliders[region];
            int index = _sections.FindIndex(s => s.Entries.Contains(entry));
            if (index < 0 || !_rows.TryGetValue(entry, out var row))
            {
                return;
            }
            if (_section != _sections[index])
            {
                ShowSection(_tabs[index]);
            }
            Canvas.ForceUpdateCanvases();
            _focus.Focus(row, LabelRoom);
        }

        /// <summary>Scrolls the tab row, when it scrolls, just far enough that the tab shows whole.</summary>
        private void TabIntoView(Tab tab)
        {
            if (_tabScroll == null || tab == null)
            {
                return;
            }
            var strip = _tabScroll.content;
            float room = _tabScroll.viewport.rect.width;
            if (room <= 0f || strip.rect.width <= room)
            {
                strip.anchoredPosition = Vector2.zero;
                return;
            }
            var rt = (RectTransform)tab.transform;
            float left = rt.anchoredPosition.x, right = left + rt.rect.width;
            float x = -strip.anchoredPosition.x;
            if (left < x)
            {
                x = left;
            }
            else if (right > x + room)
            {
                x = right - room;
            }
            x = Mathf.Clamp(x, 0f, strip.rect.width - room);
            _tabScroll.StopMovement();
            strip.anchoredPosition = new Vector2(-x, 0f);
        }

        /// <summary>
        /// One section shown and its tab lit, every other one hidden and unlit. The game's tab group, asked to show a tab,
        /// shows it without hiding the one shown before, so the sections stacked up in one list.
        /// </summary>
        private void ShowSection(Tab tab, bool log = true)
        {
            _focus?.Stop();
            foreach (var other in _tabs)
            {
                if (other != tab)
                {
                    _ = other.Deselect();
                }
            }
            _sectionTabs.Show(tab);
            TabIntoView(tab);
            // The list measured again now, and shown from its top, so it is never left scrolled past what it holds.
            LayoutRebuilder.ForceRebuildLayoutImmediate(_scroll.content);
            _scroll.velocity = Vector2.zero;
            _scroll.verticalNormalizedPosition = 1f;
            if (log)
            {
                Plugin.Log.LogInfo("Reshape page: " + ListState());
            }
        }

        private bool _blankLogged;

        /// <summary>Which sections are open and where the list stands, for the log.</summary>
        private string ListState()
        {
            var content = _scroll.content;
            var view = _scroll.viewport != null ? _scroll.viewport : (RectTransform)_scroll.transform;
            var open = _sections.Where(s => s.Root.activeSelf).Select(s => s.Name).ToList();
            return $"showing {(_section != null ? _section.Name : "none")}, open: {(open.Count > 0 ? string.Join(", ", open) : "none")}, " +
                   $"list {content.rect.height:0} px tall at {content.anchoredPosition.y:0}, view {view.rect.height:0} px, " +
                   $"page {(_root.activeInHierarchy ? "on" : "off")}";
        }

        /// <summary>
        /// Twice a second: if the list has no section open, more than one, or is scrolled past its rows, it is logged once
        /// and the section shown again.
        /// </summary>
        private void CheckList()
        {
            if (!_shown || _tabs == null || _scroll == null)
            {
                return;
            }
            if (_section == null)
            {
                if (!_blankLogged)
                {
                    _blankLogged = true;
                    Plugin.Log.LogInfo("Reshape page: no section was open, showing the first");
                }
                ShowSection(_tabs[0], false);
                return;
            }
            var content = _scroll.content;
            int open = _sections.Count(s => s.Root.activeSelf);
            float y = content.anchoredPosition.y, room = Mathf.Max(0f, content.rect.height);
            bool wrong = open != 1 || !_section.Root.activeSelf || y < -2f || y > room + 2f;
            if (!wrong)
            {
                _blankLogged = false;
                return;
            }
            if (!_blankLogged)
            {
                _blankLogged = true;
                Plugin.Log.LogInfo("Reshape page: list was wrong (" + ListState() + "), showing the section again");
            }
            ShowSection(_tabs[_sections.IndexOf(_section)], false);
        }

        private static Vector2 RegionRange() => Plugin.Unlocked.Value ? new Vector2(0f, 100f) : new Vector2(Plugin.LockedMin, Plugin.LockedMax);

        private void BuildSections(SoundSettingsTab prefabs)
        {
            Func<Vector2> regionRange = RegionRange;

            if (Plugin.SummaryTab.Value)
            {
                BuildSummary(prefabs, regionRange);
            }

            var body = NewSection("BODY");
            Header(body, "General");
            Toggle(prefabs, body, Plugin.Reshape);
            Toggle(prefabs, body, Plugin.ReshapeBody);
            Slider(prefabs, body, Plugin.Intensity, "0.00");
            Select(prefabs, body, Plugin.BodyPreset, Enum.GetValues(typeof(Plugin.Preset)).Cast<object>().ToArray(),
                Enum.GetNames(typeof(Plugin.Preset)).Select(Words).ToArray());
            if (Plugin.BodyModel != null)
            {
                SelectList(prefabs, body, Plugin.BodyModel);
                SelectList(prefabs, body, Plugin.BodyMix);
                Slider(prefabs, body, Plugin.BodyMixAmount);
            }
            Toggle(prefabs, body, Plugin.Unlocked);
            Toggle(prefabs, body, Plugin.LoadingCoverOn);
            ButtonRow(body, ("Randomize", RandomizeBody));
            Header(body, "Body");
            foreach (int r in Regions.ListOrder)
            {
                if (r == Regions.Bust)
                {
                    continue;
                }
                Slider(prefabs, body, Plugin.RegionSliders[r], regionRange);
                if (r == Regions.Butt)
                {
                    for (int k = Regions.ButtLift; k < Regions.Looks; k++)
                    {
                        Slider(prefabs, body, Plugin.LookSliders[k]);
                    }
                }
            }

            Header(body, "Bust");
            Slider(prefabs, body, Plugin.RegionSliders[Regions.Bust], regionRange);
            for (int k = 0; k < Regions.ButtLift; k++)
            {
                Slider(prefabs, body, Plugin.LookSliders[k]);
            }
            Slider(prefabs, body, Plugin.BustContain);
            Header(body, "Clothing over the bust");
            Slider(prefabs, body, Plugin.ClothLooseness);
            Slider(prefabs, body, Plugin.CleavageBridge);
            Slider(prefabs, body, Plugin.BustHang);

            var gear = NewSection("GEAR");
            Toggle(prefabs, gear, Plugin.ReshapeGear);
            Header(gear, "Worn now");
            var worn = Note(gear);
            // By part of the body, each with its switch first and the same words for the same numbers.
            Header(gear, "Gear on the body");
            Toggle(prefabs, gear, Plugin.FitGear, "Gear follows the body");
            Toggle(prefabs, gear, Plugin.ReshapeModdedGear);
            Slider(prefabs, gear, Plugin.GearFitStrength, "0.00", "How closely it follows");
            Slider(prefabs, gear, Plugin.GearBustRoom, null, "Room over the bust (%)");
            Header(gear, "Shape under armor and rigs");
            Slider(prefabs, gear, Plugin.BustUnderArmor, null, "Bust kept under armor (%)");
            Slider(prefabs, gear, Plugin.BustPressArmor, null, "Bust pressed by armor (%)");
            Slider(prefabs, gear, Plugin.BustUnderRig, null, "Bust kept under a rig (%)");
            Slider(prefabs, gear, Plugin.BustPressRig, null, "Bust pressed by a rig (%)");
            Slider(prefabs, gear, Plugin.HipsUnderRig, null, "Waist, hips under a rig (%)");
            Header(gear, "Body under gear");
            Toggle(prefabs, gear, Plugin.FitBodyToGear, "Body gives way");
            Slider(prefabs, gear, Plugin.FitGap, "0.0", "Body gap (mm)");
            Slider(prefabs, gear, Plugin.FitGive, "0", "Body softness (mm)");
            Slider(prefabs, gear, Plugin.FitMost, "0", "Body furthest in (mm)");
            Header(gear, "Gear under gear");
            Toggle(prefabs, gear, Plugin.FitGearToGear, "Inner gear gives way");
            Slider(prefabs, gear, Plugin.FitLayerGap, "0.0", "Gear gap (mm)");
            Slider(prefabs, gear, Plugin.FitLayerGive, "0", "Gear softness (mm)");
            Slider(prefabs, gear, Plugin.FitLayerMost, "0", "Gear furthest in (mm)");
            Header(gear, "Head under head gear");
            Toggle(prefabs, gear, Plugin.FitHeadToHeadgear, "Under helmets, headsets");
            Toggle(prefabs, gear, Plugin.FitHeadToFaceGear, "Under face covers, glasses");
            Slider(prefabs, gear, Plugin.FitHeadGap, "0.0", "Head gap (mm)");
            Slider(prefabs, gear, Plugin.FitHeadGive, "0", "Head softness (mm)");
            Slider(prefabs, gear, Plugin.FitHeadMost, "0", "Head furthest in (mm)");
            Header(gear, "Head gear over the head");
            Toggle(prefabs, gear, Plugin.FitHeadgearToHead, "Helmets, headsets grow");
            Toggle(prefabs, gear, Plugin.FitFaceGearToHead, "Face covers, glasses grow");
            Slider(prefabs, gear, Plugin.FitHeadFirst, "0", "Head goes under first (mm)");
            Slider(prefabs, gear, Plugin.FitGearMost, "0", "Head gear furthest out (mm)");

            var jiggle = NewSection("JIGGLE");
            Header(jiggle, "Jiggle");
            Toggle(prefabs, jiggle, Plugin.Jiggle);
            Slider(prefabs, jiggle, Plugin.JiggleAmount, "0.00");
            Slider(prefabs, jiggle, Plugin.ButtJiggle);
            Slider(prefabs, jiggle, Plugin.JiggleSpeed, "0.0");
            Slider(prefabs, jiggle, Plugin.JiggleDamping, "0.00");
            Slider(prefabs, jiggle, Plugin.JiggleMax, "0.0");
            Header(jiggle, "By movement");
            Slider(prefabs, jiggle, Plugin.JiggleWalk);
            Slider(prefabs, jiggle, Plugin.JiggleSprint);
            Slider(prefabs, jiggle, Plugin.JiggleJump);
            Header(jiggle, "Body and gear");
            Slider(prefabs, jiggle, Plugin.BustSag);
            Slider(prefabs, jiggle, Plugin.ArmPush);
            Slider(prefabs, jiggle, Plugin.JiggleUnderArmor);
            Slider(prefabs, jiggle, Plugin.JiggleUnderRig);
            Slider(prefabs, jiggle, Plugin.JiggleDistance, "0");

            // What the character on the page wears decides which rows count: the others are dimmed.
            _root.AddComponent<Ticker>().Act = () =>
            {
                worn.text = ShowWorn();
                CheckList();
                // CCC's switches can change in its own tab: the quick switches look again twice a second.
                if (Time.unscaledTime >= _quickAt)
                {
                    _quickAt = Time.unscaledTime + 0.5f;
                    UpdateQuick();
                }
                // The character comes back in other gear (random gear, or the real gear again) after a moment: the outfit
                // rows follow it.
                string[] keys = null;
                if (_previewing)
                {
                    GearProfiles.Worn(Reshaper.InfoOf(_preview.Body), out keys, out _);
                }
                else
                {
                    GearProfiles.Worn(out keys, out _, out _);
                }
                // Compared one by one: the keys may be null, which the span compare does not take.
                if (keys.Length != _wornKeys.Length || keys.Where((k, i) => !string.Equals(k, _wornKeys[i])).Any())
                {
                    Refresh();
                }
            };
            _refreshers.Add(() => worn.text = ShowWorn());

            BuildOutfit(prefabs);
            BuildBots(prefabs);
            // PRESETS before the tabs that only show when another mod is installed (FIKA, then plugin tabs).
            BuildPresets(prefabs);
            if (FikaPlayers.Installed)
            {
                BuildFika(prefabs);
            }
        }

        /// <summary>
        /// The first tab, for a quick start: every on/off of the page (and CCC's, when it is installed) and the simple body
        /// settings. The same settings as on their own tabs, so a change here shows there.
        /// </summary>
        private void BuildSummary(SoundSettingsTab prefabs, Func<Vector2> regionRange)
        {
            var summary = NewSection("SUMMARY");
            Header(summary, "On and off");
            Toggle(prefabs, summary, Plugin.Reshape);
            Toggle(prefabs, summary, Plugin.ReshapeBody);
            Toggle(prefabs, summary, Plugin.ReshapeGear);
            Toggle(prefabs, summary, Plugin.ReshapeModdedGear);
            Toggle(prefabs, summary, Plugin.Jiggle);
            Toggle(prefabs, summary, Plugin.LoadingCoverOn);
            if (CccSupport.HasSwitches)
            {
                Header(summary, "Complicated Characters Core");
                var systems = new[] { "all" }.Concat(CccSupport.Main()).ToArray();
                foreach (var system in systems)
                {
                    var control = Row(prefabs._togglePrefab, summary, system == "all" ? "All of CCC" : CccSupport.Label(system),
                        system == "all" ? "Every main switch of Complicated Characters Core at once." : CccSupport.Help(system), null, null);
                    control.Toggle.Bind(value =>
                    {
                        if (!_refreshing && !Plugin.PageLocked.Value)
                        {
                            CccSupport.SetEnabled(system, value);
                            Refresh();
                        }
                    });
                    _refreshers.Add(() => control.Toggle.UpdateValue(CccSupport.Enabled(system), false));
                }
                summary.Reset = () => CccSupport.SetEnabled("all", true);
            }
            Header(summary, "Body");
            Slider(prefabs, summary, Plugin.Intensity, "0.00");
            Select(prefabs, summary, Plugin.BodyPreset, Enum.GetValues(typeof(Plugin.Preset)).Cast<object>().ToArray(),
                Enum.GetNames(typeof(Plugin.Preset)).Select(Words).ToArray());
            if (Plugin.BodyModel != null)
            {
                SelectList(prefabs, summary, Plugin.BodyModel);
            }
            foreach (int r in new[] { Regions.Bust, Regions.Waist, Regions.Hips, Regions.Butt, Regions.Thighs })
            {
                Slider(prefabs, summary, Plugin.RegionSliders[r], regionRange);
            }
            // What the gear fit did with the character on the page, and why when it did nothing.
            var gearStatus = Note(summary);
            gearStatus.text = GearFit.StatusLine(_preview?.Body);
            _root.AddComponent<Ticker>().Act = () => gearStatus.text = GearFit.StatusLine(_preview?.Body);
            Header(summary, "Reporting a problem");
            ButtonRow(summary, ("Copy log for bug report", CopyBugLog));
            var note = Note(summary);
            note.text = "<alpha=#99>The rest is on the other tabs. This tab can be turned off in the mod's settings (Summary tab).";
        }

        /// <summary>
        /// What is worn, given its own values: moving a slider sets the outfit's own value, a dimmed name takes its value
        /// from what is under it (the rig's or top's profile, then the main settings), and a double click on the name
        /// takes the outfit's own value back. Body armor counts first, then the rig, then the top.
        /// </summary>
        private void BuildOutfit(SoundSettingsTab prefabs)
        {
            var outfit = NewSection("PER ITEM");
            outfit.Reset = () => GearProfiles.Remove(_wornKeys[_outfitPart]);
            Header(outfit, "Outfit profiles");
            Toggle(prefabs, outfit, Plugin.UseProfiles);

            var part = Row(prefabs._dropDownPrefab, outfit, "Profile for",
                "The worn item given its own values. Body armor counts first, then the chest rig, then the top.", null, null);
            var partNames = new string[0];
            part.DropDown.OnValueChanged.Subscribe(index =>
            {
                if (!_refreshing && index >= 0 && index < 3 && index != _outfitPart)
                {
                    _outfitPart = index;
                    Refresh();
                }
            });
            _refreshers.Add(() =>
            {
                GearProfiles.Worn(out _wornKeys, out _wornNames, out _wornShape);
                if (_previewing)
                {
                    // Random gear on the character: the outfit rows set the previewed items' own values.
                    GearProfiles.Worn(Reshaper.InfoOf(_preview.Body), out _wornKeys, out _wornNames);
                }
                var names = new string[3];
                for (int i = 0; i < 3; i++)
                {
                    string name = _wornKeys[i] == null ? "none" : _wornNames[i] ?? "worn";
                    names[i] = GearProfiles.PartNames[i] + ": " + name + (GearProfiles.Has(_wornKeys[i]) ? " *" : "");
                }
                if (!names.SequenceEqual(partNames))
                {
                    partNames = names;
                    part.DropDown.Show(names.ToIl2CppList());
                }
                part.DropDown.UpdateValue(_outfitPart, false);
            });

            // Which worn part sets what: the body armor's values win over the rig's, the rig's over the top's.
            var sets = Note(outfit);
            sets.rectTransform.parent.GetComponent<LayoutElement>().preferredHeight = 130f;
            _refreshers.Add(() => sets.text = WhoSets());
            ButtonRow(outfit, ("Fix this outfit", FixOutfit));

            Header(outfit, "Its own values");
            foreach (var field in GearProfiles.Fields)
            {
                OutfitSlider(prefabs, outfit, field);
            }
        }

        private void OutfitSlider(SoundSettingsTab prefabs, Section section, GearProfiles.Field field)
        {
            var control = Row(prefabs._floatSliderPrefab, section, field.Name,
                field.Hint + " Moving it gives this item its own value. A dimmed name means the value comes from what is worn under it, or from the main setting.",
                () =>
                {
                    GearProfiles.SetValue(_wornKeys[_outfitPart], _wornNames[_outfitPart], field, null);
                    Record(null);
                    Refresh();
                }, "Double-click the name to drop this item's own value.");
            // Changed while this part has its own value; its section's RESET takes it from under it again.
            PageTabs.RowDefault((RectTransform)control.transform, () => GearProfiles.Value(_wornKeys[_outfitPart], field).HasValue,
                () => GearProfiles.SetValue(_wornKeys[_outfitPart], _wornNames[_outfitPart], field, null));
            var label = control.Text.GetComponent<TMP_Text>();
            string shownTag = "";
            var slider = control.Slider;
            slider._slider.wholeNumbers = true;
            slider.Show(field.Min, field.Max, "0");
            slider.Bind(value =>
            {
                if (_refreshing)
                {
                    return;
                }
                // With nothing worn there, the value is not kept and the slider goes back.
                GearProfiles.SetValue(_wornKeys[_outfitPart], _wornNames[_outfitPart], field, Mathf.RoundToInt(value));
                Record(field);
                Refresh();
            });
            _refreshers.Add(() =>
            {
                int? own = GearProfiles.Value(_wornKeys[_outfitPart], field);
                int shown = own ?? (_wornShape != null ? field.Shown(_wornShape) : field.Min);
                slider.UpdateValue(Mathf.Clamp(shown, field.Min, field.Max), false, field.Min, field.Max);
                if (label != null)
                {
                    label.alpha = own.HasValue ? 1f : 0.45f;
                }
                // After the name, where the value used comes from when it is not this part's own.
                int from = Winner(field);
                string tag = from == _outfitPart ? ""
                    : from < 0 ? " <size=70%><alpha=#AA>main"
                    : own.HasValue ? $" <size=70%><color=#E8B04A>{PartShort[from]} wins</color>"
                    : $" <size=70%><alpha=#AA>{PartShort[from]}";
                if (tag != shownTag)
                {
                    shownTag = tag;
                    ReshapeTab.SetRaw(control.Text, field.Name + tag);
                }
            });
        }

        /// <summary>Which bots are reshaped and how: the group switches, their strength, variety and bust range.</summary>
        private void BuildBots(SoundSettingsTab prefabs)
        {
            var bots = NewSection("BOTS");
            Header(bots, "Which bots");
            for (int g = (int)Group.Pmcs; g < Plugin.ReshapeGroups.Length; g++)
            {
                Toggle(prefabs, bots, Plugin.ReshapeGroups[g]);
            }
            Header(bots, "Their shape");
            Slider(prefabs, bots, Plugin.BotIntensity);
            Slider(prefabs, bots, Plugin.ShapeVariation, "0");
            Slider(prefabs, bots, Plugin.BotBustMin);
            Slider(prefabs, bots, Plugin.BotBustMax);
            var note = Note(bots);
            note.text = "Variation gives each character their own shape around yours, the same every time they are seen " +
                        "(it also applies to Fika players who do not share theirs).\n<alpha=#99>The bust range applies after the variation.";
        }

        /// <summary>
        /// Fika only: the other players, each shown or not and with their own shape (SYNC) or one set here. "All players"
        /// sets every listed player at once. With SYNC on, the shape rows are greyed out: the player's own shape is used.
        /// </summary>
        private void BuildFika(SoundSettingsTab prefabs)
        {
            var fika = NewSection("FIKA");
            Header(fika, "Players");
            var players = new List<(string Id, string Name, bool Here)>();
            int chosen = 0;
            // Who is chosen, as the list can change order under the row.
            string chosenId = null;
            // The players the rows act on: one, or every listed one for "All players".
            List<PlayerChoice> Chosen() => (chosen == 0 ? players : players.Skip(chosen - 1).Take(1))
                .Select(p => FikaPlayers.For(p.Id, p.Name)).ToList();
            PlayerChoice First() => Chosen().FirstOrDefault();
            fika.Reset = () => Change(c =>
            {
                c.Off = false;
                c.Sync = true;
                c.Intensity = Plugin.Intensity.Value;
                c.Sliders = Enumerable.Range(0, Regions.SliderCount).Select(i => (float)Plugin.Slider(i)).ToArray();
            }, true);
            void Change(Action<PlayerChoice> set, bool switched)
            {
                if (_refreshing || Plugin.PageLocked.Value)
                {
                    return;
                }
                var list = Chosen();
                list.ForEach(set);
                if (list.Count > 0)
                {
                    FikaPlayers.Changed(switched);
                }
                Refresh();
            }

            var who = Row(prefabs._dropDownPrefab, fika, "Player",
                "The player the rows below set. All players sets every player listed; players met before stay listed.", null, null);
            var names = new string[0];
            who.DropDown.OnValueChanged.Subscribe(index =>
            {
                if (!_refreshing && index != chosen)
                {
                    chosen = index;
                    chosenId = index > 0 && index <= players.Count ? players[index - 1].Id : null;
                    Refresh();
                }
            });
            var on = Row(prefabs._togglePrefab, fika, "Reshape", "Off: this player is shown without any reshape.", null, null);
            on.Toggle.Bind(value => Change(c => c.Off = !value, true));
            var sync = Row(prefabs._togglePrefab, fika, "SYNC",
                "On: the shape the player chose for themselves, when they share it. Off: the shape set below, on this PC only.", null, null);
            sync.Toggle.Bind(value => Change(c => c.Sync = value, false));
            var note = Note(fika);

            Header(fika, "Their shape (SYNC off)");
            var shapeRows = new List<CanvasGroup>();
            var intensity = Row(prefabs._floatSliderPrefab, fika, "Intensity", "How strongly this player is reshaped.", null, null);
            intensity.Slider._slider.wholeNumbers = false;
            intensity.Slider.Show(0f, Plugin.MaxIntensity, "0.00");
            intensity.Slider.Bind(value => Change(c => c.Intensity = value, false));
            shapeRows.Add(intensity.gameObject.AddComponent<CanvasGroup>());
            var sliders = new List<Action<float>>();
            for (int i = 0; i < Regions.SliderCount; i++)
            {
                int index = i;
                var entry = i < Regions.Count ? Plugin.RegionSliders[i] : Plugin.LookSliders[i - Regions.Count];
                var row = Row(prefabs._floatSliderPrefab, fika, entry.Definition.Key, entry.Description?.Description, null, null);
                row.Slider._slider.wholeNumbers = true;
                row.Slider.Show(0f, 100f, "0");
                row.Slider.Bind(value => Change(c => c.Sliders[index] = Mathf.Round(value), false));
                shapeRows.Add(row.gameObject.AddComponent<CanvasGroup>());
                sliders.Add(v => row.Slider.UpdateValue(v, false, 0f, 100f));
            }

            _refreshers.Add(() =>
            {
                var known = FikaPlayers.Known();
                var now = new[] { "All players" }.Concat(known.Select(p => p.Name + (p.Here ? "" : " (not here)"))).ToArray();
                players = known;
                if (!now.SequenceEqual(names))
                {
                    names = now;
                    who.DropDown.Show(names.ToIl2CppList());
                }
                chosen = chosenId == null ? 0 : players.FindIndex(p => p.Id == chosenId) + 1;
                if (chosen == 0)
                {
                    chosenId = null;
                }
                who.DropDown.UpdateValue(chosen, false);
                var first = players.Count > 0 ? First() : null;
                on.Toggle.UpdateValue(!(first != null && first.Off), false);
                sync.Toggle.UpdateValue(first == null || first.Sync, false);
                intensity.Slider.UpdateValue(first?.Intensity ?? Plugin.Intensity.Value, false, 0f, Plugin.MaxIntensity);
                for (int i = 0; i < sliders.Count; i++)
                {
                    sliders[i](first?.Sliders[i] ?? Plugin.Slider(i));
                }
                bool free = first != null && !first.Sync;
                foreach (var group in shapeRows)
                {
                    group.alpha = free ? 1f : 0.35f;
                    group.interactable = group.blocksRaycasts = free;
                }
                note.text = players.Count == 0
                    ? "No other players yet: they are listed once seen in a raid."
                    : chosen == 0
                        ? $"{players.Count} player{(players.Count == 1 ? "" : "s")}; changes here set all of them. The rows show the first one's."
                        : players[chosen - 1].Here ? "In this raid." : "Not in this raid; kept for when they are.";
            });
        }

        private static readonly string[] PartShort = { "armor", "rig", "top" };
        private static readonly string[] FieldShort =
            { "kept", "pressed", "lift", "spacing", "projection", "inside the sides", "looseness", "jiggle", "gear room" };

        /// <summary>Which worn part's value is used for a setting: 0 body armor, 1 rig, 2 top, -1 none (the main settings).</summary>
        private int Winner(GearProfiles.Field field)
        {
            for (int i = 0; i < 3; i++)
            {
                if (GearProfiles.Value(_wornKeys[i], field).HasValue)
                {
                    return i;
                }
            }
            return -1;
        }

        /// <summary>Each worn part, what it sets, and which of its values a part above it overrides.</summary>
        private string WhoSets()
        {
            var lines = new List<string>();
            var fields = GearProfiles.Fields;
            for (int i = 0; i < 3; i++)
            {
                if (_wornKeys[i] == null)
                {
                    lines.Add($"{GearProfiles.PartNames[i]}: none worn.");
                    continue;
                }
                var own = Enumerable.Range(0, fields.Length).Where(f => GearProfiles.Value(_wornKeys[i], fields[f]).HasValue).ToList();
                var used = own.Where(f => Winner(fields[f]) == i).ToList();
                var beaten = own.Except(used).ToList();
                string text = $"{GearProfiles.PartNames[i]} ({_wornNames[i] ?? "worn"}): ";
                text += own.Count == 0 ? "sets nothing" : used.Count == 0 ? "sets nothing that is used" : "sets " + string.Join(", ", used.Select(f => FieldShort[f]));
                if (beaten.Count > 0)
                {
                    text += $"; its {string.Join(", ", beaten.Select(f => FieldShort[f]))} overridden";
                }
                lines.Add(text + ".");
            }
            return string.Join("\n", lines) + "\n<alpha=#99>Body armor wins over the chest rig, the rig over the top; the rest come from the main settings.";
        }

        /// <summary>
        /// Gives the outer gear (the body armor, else the chest rig) a bust kept and a gear room that suit it, by how far the
        /// body still had to be eased in under it: past 8 mm, more room and a little less bust. Press it again after the
        /// fit has been worked out again to go further. One Undo step.
        /// </summary>
        private void FixOutfit()
        {
            if (Plugin.PageLocked.Value)
            {
                return;
            }
            int part = _wornKeys[0] != null ? 0 : _wornKeys[1] != null ? 1 : -1;
            if (part < 0)
            {
                Toast("No body armor or chest rig worn to fix", true);
                return;
            }
            if (!Plugin.ReshapeGear.Value || !Plugin.FitBodyToGear.Value)
            {
                Toast("Turn on Body gives way first: the fix reads how far the body gives way", true);
                return;
            }
            if (_wornShape == null || !GearFit.TorsoDepthOf(_preview.Body, out float depth))
            {
                Toast("The gear fit is not worked out yet: turn on Body gives way, or try again in a moment", true);
                return;
            }
            var kept = GearProfiles.Fields[0];
            var room = GearProfiles.Fields[8];
            int keptNow = kept.Shown(_wornShape), roomNow = room.Shown(_wornShape);
            string name = _wornNames[part] ?? GearProfiles.PartNames[part];
            if (depth <= 8f)
            {
                Plugin.Log.LogInfo($"Reshape page: outfit fix: {name} fits, eased in by {depth:0.#} mm (kept {keptNow}, room {roomNow})");
                Toast($"{name} fits already (the body is eased in by {depth:0} mm at most)");
                return;
            }
            float over = depth - 8f;
            int roomNew = Mathf.Clamp(roomNow + Mathf.RoundToInt(over * 1.5f), room.Min, room.Max);
            int keptNew = Mathf.Clamp(keptNow - Mathf.RoundToInt(over * 0.4f), 50, kept.Max);
            GearProfiles.SetValue(_wornKeys[part], _wornNames[part], room, roomNew);
            GearProfiles.SetValue(_wornKeys[part], _wornNames[part], kept, Mathf.Min(keptNew, keptNow));
            _outfitPart = part;
            Record(null);
            Refresh();
            Plugin.Log.LogInfo($"Reshape page: outfit fix: {name} eased in by {depth:0.#} mm; room {roomNow} -> {roomNew}, kept {keptNow} -> {Mathf.Min(keptNew, keptNow)}");
            Toast($"{name}: gear room {roomNew}%, bust kept {Mathf.Min(keptNew, keptNow)}% (the body was eased in by {depth:0} mm)");
        }

        /// <summary>
        /// Saved presets, the Random button and the backups. A backup is kept each time the page opens and before a preset,
        /// a backup or pasted settings are used, so each of those can be taken back.
        /// </summary>
        private void BuildPresets(SoundSettingsTab prefabs)
        {
            var presets = NewSection("PRESETS");
            Header(presets, "Save");
            _presetName = InputRow(prefabs, presets, "Name", "The name to save the settings under, or to rename the chosen preset to.");
            ButtonRow(presets, ("Save", SavePreset));

            Header(presets, "Saved presets");
            var chosen = Row(prefabs._dropDownPrefab, presets, "Saved preset", "The preset that Load, Rename and Delete act on.", null, null);
            var shown = new string[0];
            chosen.DropDown.OnValueChanged.Subscribe(index =>
            {
                if (!_refreshing)
                {
                    _presetAt = index;
                }
            });
            _refreshers.Add(() =>
            {
                var list = SavedSettings.Presets;
                var names = list.Count > 0 ? list.Select(p => p.Name).ToArray() : new[] { "none saved" };
                if (!names.SequenceEqual(shown))
                {
                    shown = names;
                    chosen.DropDown.Show(names.ToIl2CppList());
                }
                _presetAt = Mathf.Clamp(_presetAt, 0, names.Length - 1);
                chosen.DropDown.UpdateValue(_presetAt, false);
            });
            var buttons = ButtonRow(presets, ("Load", LoadPreset), ("Rename", RenamePreset), ("Delete", DeletePreset));
            _delete = buttons[2];

            Header(presets, "Random");
            Slider(prefabs, presets, Plugin.RandomRange);
            ButtonRow(presets, ("Random shape", RandomShape));
            Header(presets, "What RANDOM GEAR changes");
            Toggle(prefabs, presets, Plugin.RandomSlots[EquipmentSlot.Headwear], "Helmets, hats");
            Toggle(prefabs, presets, Plugin.RandomSlots[EquipmentSlot.FaceCover], "Face covers");
            Toggle(prefabs, presets, Plugin.RandomSlots[EquipmentSlot.Earpiece], "Headsets");
            Toggle(prefabs, presets, Plugin.RandomSlots[EquipmentSlot.Eyewear], "Glasses");
            Toggle(prefabs, presets, Plugin.RandomSlots[EquipmentSlot.TacticalVest], "Rigs");
            Toggle(prefabs, presets, Plugin.RandomSlots[EquipmentSlot.ArmorVest], "Armor");
            Toggle(prefabs, presets, Plugin.RandomSlots[EquipmentSlot.Backpack], "Backpacks");

            Header(presets, "Share");
            _paste = ButtonRow(presets, ("Copy", CopySettings), ("Paste", PasteSettings))[1];
            ButtonRow(presets, ("Copy log for bug report", CopyBugLog));
            IconOnly(_paste, "paste", ButtonTips["Paste"]);
            FitWidth(_paste, "Paste");

            Header(presets, "Backups");
            var note = Note(presets);
            note.text = "A backup is kept each time this page opens, and before a preset, a backup or pasted settings are used. " +
                        "The last ten are kept.\n<alpha=#99>Restoring one brings back the outfit profiles too.";
            var backup = Row(prefabs._dropDownPrefab, presets, "Backup", "The settings as they were at that time.", null, null);
            var times = new string[0];
            backup.DropDown.OnValueChanged.Subscribe(index =>
            {
                if (!_refreshing)
                {
                    _backupAt = index;
                }
            });
            _refreshers.Add(() =>
            {
                var list = SavedSettings.Backups;
                var names = list.Count > 0
                    ? list.Select((b, i) => b.Time.ToString("d MMM HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + (i == 0 ? " (newest)" : "")).ToArray()
                    : new[] { "none yet" };
                if (!names.SequenceEqual(times))
                {
                    times = names;
                    backup.DropDown.Show(names.ToIl2CppList());
                }
                _backupAt = Mathf.Clamp(_backupAt, 0, names.Length - 1);
                backup.DropDown.UpdateValue(_backupAt, false);
            });
            ButtonRow(presets, ("Restore", RestoreBackup));

            // Delete asks for a second click; its word comes back if none comes.
            _root.AddComponent<Ticker>().Act = () =>
            {
                if (_deleteUntil >= 0f && Time.unscaledTime > _deleteUntil)
                {
                    _deleteUntil = -1f;
                    _delete?.SetRawText("Delete", _delete.HeaderSize);
                }
            };
        }

        /// <summary>Whether a registered tab or page is CCC's: in its group, or built by code in CCC's assembly (its FACES and PHYSICS tabs).</summary>
        private static bool FromCcc(PageTabs.Entry entry)
        {
            if (string.Equals(entry.Group, "COMPLICATED CHARACTERS CORE", StringComparison.OrdinalIgnoreCase) || entry.Label == "CCC")
            {
                return true;
            }
            var assembly = entry.Build?.Method?.DeclaringType?.Assembly ?? entry.BodyChanged?.Method?.DeclaringType?.Assembly;
            return assembly != null && assembly.GetName().Name.StartsWith("ComplicatedCharacters", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>A section for each other plugin's tab (PageTabs), after Fem Reshape's own, each filled by its plugin.</summary>
        private void BuildPluginTabs()
        {
            _pluginTabsGeneration = PageTabs.Generation;
            foreach (var entry in PageTabs.Entries.ToList())
            {
                // "Disable CCC (test)": CCC's pages are left out as if CCC were not there.
                if (CccSupport.Hidden && FromCcc(entry))
                {
                    continue;
                }
                // Named by the id, so two plugins' labels can be the same.
                var section = NewSection(entry.Label);
                section.Root.name = "Plugin " + entry.Id;
                section.Owner = entry;
                string id = entry.Id;
                section.Reset = () =>
                {
                    var reset = PageTabs.ResetOf(id);
                    if (reset != null)
                    {
                        PageTabs.Call(entry, "default", reset);
                    }
                };
                section.HasDefault = () => PageTabs.ResetOf(id) != null;
                _pluginTabs.Add(entry);
                PageTabs.Page = this;
                if (entry.Build != null)
                {
                    var area = (RectTransform)section.Root.transform;
                    PageTabs.Call(entry, "build", () => entry.Build(area));
                }
            }
            if (_pluginTabs.Count > 0)
            {
                // The shown body, told to the plugins' tabs whenever it changes.
                _root.AddComponent<Ticker>().Act = () => TellPluginTabs(_shown ? _preview?.Body : null);
            }
        }

        // ---- rows for other plugins' tabs (PageTabs), made with the page's own controls ----

        private Section PluginSection(RectTransform area)
        {
            var section = _sections.FirstOrDefault(s => s.Root.transform == area);
            if (section == null)
            {
                throw new ArgumentException("Not a plugin tab's area on the RESHAPE page", nameof(area));
            }
            return section;
        }

        private static RectTransform Last(Section section) => (RectTransform)section.Root.transform.GetChild(section.Root.transform.childCount - 1);

        /// <summary>A refresher kept with its section (for PageTabs.Refresh) as well as with the page's.</summary>
        private void AddRefresher(Section section, Action refresh)
        {
            section.Refreshers.Add(refresh);
            _refreshers.Add(refresh);
            Refresh(section);
        }

        internal RectTransform PluginHeader(RectTransform area, string text)
        {
            var section = PluginSection(area);
            Header(section, text);
            return Last(section);
        }

        internal RectTransform PluginNote(RectTransform area, Func<string> text)
        {
            var section = PluginSection(area);
            var note = Note(section);
            AddRefresher(section, () => note.text = text?.Invoke() ?? "");
            return Last(section);
        }

        internal RectTransform PluginChoice(RectTransform area, string name, string tip, Func<string[]> options, Func<int> get, Action<int> set)
        {
            var section = PluginSection(area);
            var shown = new string[0];
            void Pick(int index)
            {
                if (!_refreshing && !Plugin.PageLocked.Value)
                {
                    set?.Invoke(index);
                    // The tab's rows read again, as after a button: rows that depend on this choice follow it at once.
                    Refresh(section);
                }
            }
            string[] Words()
            {
                var now = options?.Invoke();
                return now == null || now.Length == 0 ? new[] { "None" } : now;
            }
            // On/off is a check box, as Fem's own on/off rows (ticked is the option that reads "on"); any other word choice
            // is a dropdown.
            if (IsOnOff(Words()))
            {
                var toggle = Row(_prefabs._togglePrefab, section, name, tip, null, null);
                toggle.Toggle.Bind(value =>
                {
                    var now = Words();
                    int onIndex = IsOnWord(now[0]) ? 0 : 1;
                    Pick(value ? onIndex : 1 - onIndex);
                });
                AddRefresher(section, () =>
                {
                    var now = Words();
                    shown = now;
                    int onIndex = IsOnWord(now[0]) ? 0 : 1;
                    toggle.Toggle.UpdateValue(Mathf.Clamp(get?.Invoke() ?? 0, 0, 1) == onIndex, false);
                });
                return (RectTransform)toggle.transform;
            }
            var row = Row(_prefabs._dropDownPrefab, section, name, tip, null, null);
            row.DropDown.OnValueChanged.Subscribe(Pick);
            AddRefresher(section, () =>
            {
                var now = Words();
                if (!now.SequenceEqual(shown))
                {
                    shown = now;
                    row.DropDown.Show(shown.ToIl2CppList());
                }
                row.DropDown.UpdateValue(Mathf.Clamp(get?.Invoke() ?? 0, 0, shown.Length - 1), false);
            });
            return (RectTransform)row.transform;
        }

        private static readonly string[] OnWords = { "on", "off", "yes", "no", "enabled", "disabled", "true", "false" };

        private static readonly string[] YesWords = { "on", "yes", "enabled", "true" };

        private static bool IsOnWord(string word) => YesWords.Contains((word ?? "").Trim().ToLowerInvariant());

        private static bool IsOnOff(string[] words) =>
            words.Length == 2 && words.All(w => OnWords.Contains((w ?? "").Trim().ToLowerInvariant())) && IsOnWord(words[0]) != IsOnWord(words[1]);

        internal RectTransform PluginSlider(RectTransform area, string name, string tip, float min, float max, string format, Func<float> get, Action<float> set)
        {
            var section = PluginSection(area);
            var row = Row(_prefabs._floatSliderPrefab, section, name, tip, null, null);
            row.Slider.Show(min, max, string.IsNullOrEmpty(format) ? "0.00" : format);
            row.Slider.Bind(value =>
            {
                if (!_refreshing && !Plugin.PageLocked.Value)
                {
                    set?.Invoke(value);
                }
            });
            AddRefresher(section, () => row.Slider.UpdateValue(Mathf.Clamp(get?.Invoke() ?? min, min, max), false, min, max));
            return (RectTransform)row.transform;
        }

        internal RectTransform PluginButtons(RectTransform area, string[] labels, Action[] actions)
        {
            var section = PluginSection(area);
            var buttons = new (string, Action)[labels?.Length ?? 0];
            for (int i = 0; i < buttons.Length; i++)
            {
                var action = actions != null && i < actions.Length ? actions[i] : null;
                buttons[i] = (labels[i], () =>
                {
                    if (action != null)
                    {
                        Try(action);
                    }
                    Refresh(section);
                });
            }
            ButtonRow(section, buttons);
            return Last(section);
        }

        /// <summary>
        /// One wide button on its own row, for a list whose words change (the dev outfit browser). The returned setter
        /// changes its word; an empty word hides the row.
        /// </summary>
        internal Action<string> PluginListButton(RectTransform area, Action click)
        {
            var section = PluginSection(area);
            var row = NewRect("Item", section.Root.transform);
            var element = row.gameObject.AddComponent<LayoutElement>();
            element.preferredHeight = 40f;
            element.preferredWidth = 696f;
            var button = MakeButton(_screen._backButton, row, "-", () =>
            {
                Try(click);
                Refresh(section);
            });
            var rt = (RectTransform)button.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 0.5f);
            rt.pivot = new Vector2(0f, 0.5f);
            FitWidth(button, "MMMMMMMMMMMMMMMMMMMMMMMMMMMM");
            if (rt.sizeDelta.x > 690f)
            {
                rt.sizeDelta = new Vector2(690f, rt.sizeDelta.y);
            }
            rt.anchoredPosition = Vector2.zero;
            return text =>
            {
                row.gameObject.SetActive(!string.IsNullOrEmpty(text));
                if (!string.IsNullOrEmpty(text))
                {
                    button.SetRawText(text, button.HeaderSize);
                }
            };
        }

        /// <summary>
        /// Shows the character in other clothes for a look only: the parts given replace the worn ones on a copy of the
        /// profile's customization, with a copy of the worn gear, and nothing is written back. False in raid or with no
        /// profile. The real look comes back with WearReal, the gear buttons, or when the page closes.
        /// </summary>
        internal bool WearForLook(IDictionary<EBodyModelPart, MongoID> parts)
        {
            if (!_shown || InRaid)
            {
                return false;
            }
            var profile = (Profile)Il2CppCompat.GetValue(ProfileField, _screen);
            if (profile == null)
            {
                return false;
            }
            var real = profile.GetVisualEquipmentState(firstLevelItemsOnly: false);
            // GetVisualEquipmentState hands back the profile's own customization: only a copy is changed.
            var dress = new BodyCustomization(profile.Customization);
            foreach (var part in parts)
            {
                dress[part.Key] = part.Value;
            }
            // Gear hidden stays hidden on a new look; random gear gives way to the real gear.
            if (_randomShown)
            {
                _preview.SetGearHide(0);
            }
            _lookParts = new Dictionary<EBodyModelPart, MongoID>(parts);
            _randomShown = false;
            _chosenGear = false;
            _previewing = true;
            ShowCharacter(new PlayerVisualRepresentation(real.Info, dress, real.Equipment), null);
            Try(UpdateButtons);
            return true;
        }

        /// <summary>
        /// Puts an upper and/or lower on the player's own character for real, the way the trader's clothing screen does:
        /// the suite that holds each piece is set on the profile's customization and sent to the server, and the old
        /// customization comes back if the server refuses. Clothing only: the inventory, the stash and the worn gear are
        /// never touched. A head has no suite and the stock server keeps no head choice: it is saved by Fem's own server
        /// part (or Hj's Improved Customization UI's) when this character has it unlocked, the same check made here first;
        /// otherwise it stays a look. Refused in raid and for any character other than the player's own
        /// (a FIKA player's, say). Returns what happened, in words.
        /// </summary>
        // Hj's Improved Customization UI: its server part adds the "head" customization the stock server lacks.
        private const string HeadSaverGuid = "com.hj.improvedcustomizationui";

        /// <summary>
        /// Why clicking this head with Equip on click on would only show it, or null when it would be worn for real (or
        /// that is not known yet). Asked before the click, so the tile and the status line can say so first.
        /// </summary>
        internal string HeadBlock(MongoID head)
        {
            if (FemServer.SavesHeads != true && !BepInEx.Unity.IL2CPP.IL2CPPChainloader.Instance.Plugins.ContainsKey(HeadSaverGuid))
            {
                return FemServer.SavesHeads == null ? null : "saving a head needs Fem's server part, which is not installed";
            }
            var heads = UnlockedHeads();
            return heads == null || heads.Contains(head) ? null : "it is not unlocked for this character";
        }

        private HashSet<MongoID> _unlockedHeads;
        private int _unlockedFrame = -1;

        /// <summary>The heads the player's own character has unlocked for its side, read once a frame; null when not known.</summary>
        private HashSet<MongoID> UnlockedHeads()
        {
            if (_unlockedFrame == Time.frameCount)
            {
                return _unlockedHeads;
            }
            _unlockedFrame = Time.frameCount;
            _unlockedHeads = null;
            if (!Comfort.Common.Singleton<CustomizationSolver>.Instantiated || !TarkovApplication.Exist(out var app))
            {
                return null;
            }
            var profile = app.GetClientBackEndSession()?.Profile;
            if (profile?.Info == null)
            {
                return null;
            }
            _unlockedHeads = new HashSet<MongoID>(Comfort.Common.Singleton<CustomizationSolver>.Instance.GetAvailableHeads(profile.Info.Side)
                .Where(h => h != null).Select(h => (MongoID)h.Id));
            return _unlockedHeads;
        }

        internal async Task<string> WearForReal(IDictionary<EBodyModelPart, MongoID> parts, IDictionary<MongoID, MongoID> handsOf)
        {
            if (!_shown || InRaid)
            {
                return "not worn: only in the menus, out of raid";
            }
            var profile = (Profile)Il2CppCompat.GetValue(ProfileField, _screen);
            if (profile?.Customization == null || !TarkovApplication.Exist(out var app))
            {
                return "not worn: no profile";
            }
            var session = app.GetClientBackEndSession();
            if (session?.Profile == null || !ReferenceEquals(session.Profile, profile))
            {
                return "not worn: only your own character's clothing can be changed";
            }
            if (!Comfort.Common.Singleton<CustomizationSolver>.Instantiated)
            {
                return "not worn: the game's clothing list is not loaded";
            }
            var templates = Comfort.Common.Singleton<CustomizationSolver>.Instance._customizationSuiteTemplates.Values;
            var suites = new List<EFT.Customization.CustomizationSuite>();
            var notes = new List<string>();
            if (parts.TryGetValue(EBodyModelPart.Body, out var body))
            {
                MongoID hands = default;
                bool knowHands = handsOf != null && handsOf.TryGetValue(body, out hands);
                var upper = templates.OfType<EFT.Customization.UpperBodySuit>().Where(s => s.Body == body)
                    .OrderByDescending(s => knowHands && s.Hands == hands).FirstOrDefault();
                if (upper != null)
                {
                    suites.Add(upper);
                }
                else
                {
                    notes.Add("no clothing set holds this upper");
                }
            }
            if (parts.TryGetValue(EBodyModelPart.Feet, out var feet))
            {
                var lower = templates.OfType<EFT.Customization.LowerBodySuit>().FirstOrDefault(s => s.Feet == feet);
                if (lower != null)
                {
                    suites.Add(lower);
                }
                else
                {
                    notes.Add("no clothing set holds this lower");
                }
            }
            MongoID newHead = null;
            if (parts.TryGetValue(EBodyModelPart.Head, out var head)
                && !(profile.Customization.TryGetValue(EBodyModelPart.Head, out var wornHead) && wornHead == head))
            {
                string block = HeadBlock(head);
                if (block != null)
                {
                    notes.Add("the head is a look only (" + block + ")");
                }
                else
                {
                    newHead = head;
                }
            }
            if (suites.Count == 0 && newHead == null)
            {
                if (parts.ContainsKey(EBodyModelPart.Hands) && !parts.ContainsKey(EBodyModelPart.Body))
                {
                    notes.Add("hands come with an upper");
                }
                return "not worn: " + string.Join("; ", notes);
            }

            var before = new BodyCustomization(profile.Customization);
            foreach (var suite in suites)
            {
                suite.SetClothingsToProfile(profile.Customization);
            }
            var send = suites.Select(s => new AvailableCustomization(s.Id, ECustomizationType.Suite)).ToList();
            // Fem's own server part saves the head when it is there; otherwise Hj's server part takes it with the suites.
            bool headByFem = newHead != null && FemServer.SavesHeads == true;
            if (newHead != null && !headByFem)
            {
                profile.Customization[EBodyModelPart.Head] = newHead;
                send.Add(new AvailableCustomization(newHead, ECustomizationType.Head));
            }
            if (send.Count > 0)
            {
                var result = await session.ApplyCustomization(send.ToIl2CppList()).AsManaged();
                if (result == null || result.Failed)
                {
                    foreach (var part in before)
                    {
                        profile.Customization[part.Key] = part.Value;
                    }
                    Plugin.Log.LogWarning($"Catalogue: the server did not take {string.Join(", ", send.Select(s => s.Id.ToString()))}: {result?.Error}");
                    return "not worn: the server refused it, nothing changed";
                }
            }
            if (headByFem)
            {
                string refused = await FemServer.WearHead(newHead);
                if (refused == null)
                {
                    profile.Customization[EBodyModelPart.Head] = newHead;
                }
                else
                {
                    Plugin.Log.LogWarning($"Catalogue: Fem's server part did not take head {newHead}: {refused}");
                    notes.Add("the head is not worn (" + refused + ")");
                    newHead = null;
                    if (suites.Count == 0)
                    {
                        return "not worn: " + string.Join("; ", notes);
                    }
                }
            }
            // The inventory screen re-sends its own pending clothing picks when it closes: ours replace any for the same part.
            if (Il2CppCompat.GetValue(EquippedSuitesField, _screen) is Il2CppSystem.Collections.Generic.Dictionary<EBodyModelPart, EFT.Customization.CustomizationSuite> pending)
            {
                foreach (var suite in suites)
                {
                    var part = suite is EFT.Customization.LowerBodySuit ? EBodyModelPart.Feet : EBodyModelPart.Body;
                    if (pending.ContainsKey(part))
                    {
                        pending[part] = suite;
                    }
                }
            }
            Plugin.Log.LogInfo($"Catalogue: worn for real: {string.Join(", ", suites.Select(s => s.GetType().Name + " " + s.Id))}{(newHead != null ? $", head {newHead}" : "")}");
            var wornParts = suites.Select(s => s is EFT.Customization.LowerBodySuit ? "lower" : "upper").ToList();
            if (newHead != null)
            {
                wornParts.Add("head");
            }
            string worn = string.Join(" and ", wornParts);
            return notes.Count == 0 ? $"{worn} worn" : $"{worn} worn; {string.Join("; ", notes)}";
        }

        /// <summary>The character back in what is really worn.</summary>
        internal void WearReal()
        {
            if (_shown)
            {
                ShowRealGear();
                Try(UpdateButtons);
            }
        }

        /// <summary>True while the page shows a look-only outfit rather than what is worn.</summary>
        internal bool ShowingLook => _shown && _previewing;

        /// <summary>The profile the page shows (read only by callers); null with none.</summary>
        /// <summary>
        /// The player's own profile, when the page shows the player's own character in the menus (not a trader's
        /// preview, not in raid): the only time anything real may change from the page.
        /// </summary>
        internal Profile OwnProfile(out string why)
        {
            why = null;
            if (!_shown || InRaid)
            {
                why = "only in the menus, out of raid";
                return null;
            }
            var profile = ShownProfile();
            var session = TarkovApplication.Exist(out var app) ? app.GetClientBackEndSession() : null;
            if (profile == null || session?.Profile == null || !ReferenceEquals(session.Profile, profile))
            {
                why = "only your own character can be changed";
                return null;
            }
            return profile;
        }

        internal Profile ShownProfile() => _screen != null ? (Profile)Il2CppCompat.GetValue(ProfileField, _screen) : null;

        /// <summary>A copy of the worn customization; null with no profile.</summary>
        internal BodyCustomization WornCustomization()
        {
            var profile = _screen != null ? (Profile)Il2CppCompat.GetValue(ProfileField, _screen) : null;
            return profile?.Customization != null ? new BodyCustomization(profile.Customization) : null;
        }

        /// <summary>
        /// A copy of the worn equipment with every slot emptied, for pictures of clothes alone; null if no separate copy
        /// could be had. Only the copy is emptied: the real equipment is checked to be a different object first.
        /// </summary>
        internal InventoryEquipment BareEquipment()
        {
            var profile = _screen != null ? (Profile)Il2CppCompat.GetValue(ProfileField, _screen) : null;
            if (profile?.Inventory?.Equipment == null)
            {
                return null;
            }
            // true asks for a clone (false hands back the real equipment).
            var equipment = profile.GetVisualEquipmentState(firstLevelItemsOnly: true).Equipment;
            if (equipment == null || ReferenceEquals(equipment, profile.Inventory.Equipment))
            {
                Plugin.Log.LogError("Reshape page: no separate copy of the equipment for pictures, none made");
                return null;
            }
            foreach (EquipmentSlot slot in Enum.GetValues(typeof(EquipmentSlot)))
            {
                var held = equipment.GetSlot(slot);
                if (held?.ContainedItem != null)
                {
                    held.RemoveItemWithoutRestrictions();
                }
            }
            return equipment;
        }

        /// <summary>The page's label text, for plugin rows drawn by hand.</summary>
        internal TMP_Text LabelStyle => _labelStyle;

        /// <summary>An empty row of the given height for a plugin to draw in; wide rows also take the labels' column.</summary>
        internal RectTransform PluginBlock(RectTransform area, string name, float height, bool wide)
        {
            var section = PluginSection(area);
            var rt = NewRect(name, section.Root.transform);
            var element = rt.gameObject.AddComponent<LayoutElement>();
            element.preferredHeight = height;
            element.preferredWidth = 696f;
            var inner = NewRect("Inner", rt);
            Stretch(inner);
            if (wide)
            {
                inner.offsetMin = new Vector2(-LabelRoom + 20f, 0f);
            }
            return inner;
        }

        /// <summary>The width a wide plugin row has to draw in.</summary>
        internal const float WideWidth = 696f + LabelRoom - 20f;

        /// <summary>A text box row with a name in the labels' column.</summary>
        internal TMP_InputField PluginInput(RectTransform area, string name, string tip) => InputRow(_prefabs, PluginSection(area), name, tip);

        /// <summary>Reads every row of one section again from its own values.</summary>
        internal void Refresh(RectTransform area) => Refresh(PluginSection(area));

        private void Refresh(Section section)
        {
            bool was = _refreshing;
            _refreshing = true;
            try
            {
                foreach (var refresh in section.Refreshers)
                {
                    Try(refresh);
                }
            }
            finally
            {
                _refreshing = was;
            }
        }

        private void TellPluginTabs(PlayerBody body)
        {
            // Told again when the body is dressed differently, too.
            string dress = body != null ? string.Join("|", _wornKeys.Select(k => k ?? "")) : null;
            if (body == _toldBody && dress == _toldDress)
            {
                return;
            }
            _toldBody = body;
            _toldDress = dress;
            foreach (var entry in _pluginTabs)
            {
                if (entry.BodyChanged != null)
                {
                    PageTabs.Call(entry, "bodyChanged", () => entry.BodyChanged(body));
                }
            }
        }

        private SavedSettings ChosenPreset() => _presetAt >= 0 && _presetAt < SavedSettings.Presets.Count ? SavedSettings.Presets[_presetAt] : null;

        private string TypedName() => (_presetName != null ? _presetName.text : "").Trim();

        private void SavePreset()
        {
            string name = TypedName();
            if (name.Length == 0)
            {
                int n = 1;
                while (SavedSettings.Presets.Any(p => string.Equals(p.Name, "Preset " + n, StringComparison.OrdinalIgnoreCase)))
                {
                    n++;
                }
                name = "Preset " + n;
            }
            SavedSettings.SavePreset(name, Capture());
            _presetAt = SavedSettings.Presets.FindIndex(p => p.Name == name);
            Refresh();
            Plugin.Log.LogInfo($"Reshape page: preset '{name}' saved ({SavedSettings.Presets.Count} saved)");
            Toast($"Preset \"{name}\" saved");
        }

        private void LoadPreset()
        {
            var preset = ChosenPreset();
            if (preset == null || Plugin.PageLocked.Value)
            {
                Toast("No saved preset to load", true);
                return;
            }
            SavedSettings.Backup(Capture(), GearProfiles.State());
            int applied = Apply(preset.Values);
            Plugin.Log.LogInfo($"Reshape page: preset '{preset.Name}' loaded, {applied} of {preset.Values.Count} settings");
            Toast($"Preset \"{preset.Name}\" loaded");
        }

        private void RenamePreset()
        {
            var preset = ChosenPreset();
            string name = TypedName();
            if (preset == null)
            {
                Toast("No saved preset to rename", true);
                return;
            }
            if (name.Length == 0)
            {
                Toast("Type the new name in Name first", true);
                return;
            }
            string old = preset.Name;
            if (!SavedSettings.RenamePreset(preset, name))
            {
                Toast($"There is already a preset called \"{name}\"", true);
                return;
            }
            _presetAt = SavedSettings.Presets.IndexOf(preset);
            Refresh();
            Toast($"Preset \"{old}\" renamed to \"{name}\"");
        }

        private void DeletePreset()
        {
            var preset = ChosenPreset();
            if (preset == null)
            {
                return;
            }
            if (_deleteUntil < 0f)
            {
                _deleteUntil = Time.unscaledTime + 3f;
                _delete.SetRawText("Sure?", _delete.HeaderSize);
                return;
            }
            _deleteUntil = -1f;
            _delete.SetRawText("Delete", _delete.HeaderSize);
            SavedSettings.DeletePreset(preset);
            Refresh();
            Toast($"Preset \"{preset.Name}\" deleted");
        }

        /// <summary>The body and bust sliders set at random, each within the Random range of 50 (and the locked range); one Undo step.</summary>
        private void RandomShape()
        {
            if (Plugin.PageLocked.Value)
            {
                return;
            }
            int range = Plugin.RandomRange.Value;
            var limits = RegionRange();
            foreach (var slider in Plugin.RegionSliders)
            {
                slider.Value = UnityEngine.Random.Range(Mathf.Max(50 - range, (int)limits.x), Mathf.Min(50 + range, (int)limits.y) + 1);
            }
            foreach (var slider in Plugin.LookSliders)
            {
                slider.Value = UnityEngine.Random.Range(Mathf.Max(50 - range, 0), Mathf.Min(50 + range, 100) + 1);
            }
            Record(null);
            Refresh();
            Toast("Random shape");
        }

        /// <summary>
        /// Every body setting set at random within its slider's range: the body and bust sliders (inside the locked range
        /// unless Unlocked is on), the shape sliders, the bust's room and the clothing over the bust, and the mixed-in body
        /// model with its amount when a model is mixed in (None stays None). Nothing while the page is locked; one Undo step.
        /// </summary>
        private void RandomizeBody()
        {
            if (Plugin.PageLocked.Value)
            {
                Toast("Locked: unlock at the bottom left to change settings", true);
                return;
            }
            int Pick(ConfigEntry<int> entry, Vector2? limits = null)
            {
                var range = entry.Description?.AcceptableValues as AcceptableValueRange<int>;
                int min = range?.MinValue ?? 0, max = range?.MaxValue ?? 100;
                if (limits.HasValue)
                {
                    min = Mathf.Max(min, (int)limits.Value.x);
                    max = Mathf.Min(max, (int)limits.Value.y);
                }
                return UnityEngine.Random.Range(min, max + 1);
            }
            _applying = true;
            try
            {
                var regions = RegionRange();
                foreach (var slider in Plugin.RegionSliders)
                {
                    slider.Value = Pick(slider, regions);
                }
                foreach (var slider in Plugin.LookSliders)
                {
                    slider.Value = Pick(slider);
                }
                Plugin.BustContain.Value = Pick(Plugin.BustContain);
                // Looseness first: it sets the two after it, which then get their own values.
                Plugin.ClothLooseness.Value = Pick(Plugin.ClothLooseness);
                Plugin.CleavageBridge.Value = Pick(Plugin.CleavageBridge);
                Plugin.BustHang.Value = Pick(Plugin.BustHang);
                if (Plugin.BodyMix != null && Plugin.BodyMix.Value != Plugin.NoMix
                    && Plugin.BodyMix.Description?.AcceptableValues is AcceptableValueList<string> mixes)
                {
                    var models = mixes.AcceptableValues.Where(m => m != Plugin.NoMix).ToList();
                    if (models.Count > 1)
                    {
                        models.Remove(Plugin.BodyModel.Value);
                    }
                    if (models.Count > 0)
                    {
                        Plugin.BodyMix.Value = models[UnityEngine.Random.Range(0, models.Count)];
                    }
                    Plugin.BodyMixAmount.Value = Pick(Plugin.BodyMixAmount);
                }
            }
            finally
            {
                _applying = false;
            }
            Record(null);
            Refresh();
            Toast("Body randomized: Undo puts it back");
        }

        /// <summary>Turns Debug logging on, or with it on copies the log's useful part for a bug report.</summary>
        private void CopyBugLog() => Toast(BugLog.Click());

        private void RestoreBackup()
        {
            var list = SavedSettings.Backups;
            if (_backupAt < 0 || _backupAt >= list.Count || Plugin.PageLocked.Value)
            {
                Toast("No backup to restore", true);
                return;
            }
            var backup = list[_backupAt];
            // The settings now become a backup first, so the restore can itself be taken back.
            SavedSettings.Backup(Capture(), GearProfiles.State());
            if (backup.Profiles != null)
            {
                GearProfiles.SetState(backup.Profiles);
            }
            int applied = Apply(backup.Values);
            _backupAt = SavedSettings.Backups.IndexOf(backup);
            Refresh();
            string when = backup.Time.ToString("d MMM HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
            Plugin.Log.LogInfo($"Reshape page: backup of {when} restored, {applied} of {backup.Values.Count} settings");
            Toast($"Backup of {when} restored");
        }

        // ---- search ----

        /// <summary>A search box right of the section tabs: typing jumps to the first row whose name has the words, Enter to the next.</summary>
        private void BuildSearch(SoundSettingsTab prefabs, RectTransform right)
        {
            var box = NewRect("Search", right);
            box.anchorMin = box.anchorMax = Vector2.one;
            box.pivot = Vector2.one;
            box.sizeDelta = new Vector2(300f, 32f);
            box.anchoredPosition = new Vector2(0f, -40f);
            _search = MakeInput(prefabs, box);
            _search.onValueChanged.AddListener(text => Try(() => Search(text, false)));
            _search.onSubmit.AddListener(text => Try(() => Search(text, true)));

            var label = NewRect("Search label", right);
            label.anchorMin = label.anchorMax = Vector2.one;
            label.pivot = Vector2.one;
            label.sizeDelta = new Vector2(160f, 32f);
            label.anchoredPosition = new Vector2(-310f, -40f);
            _searchLabel = label.gameObject.AddComponent<TextMeshProUGUI>();
            _searchLabel.font = _labelStyle.font;
            _searchLabel.fontSize = _labelStyle.fontSize;
            _searchLabel.color = _labelStyle.color;
            _searchLabel.alignment = TextAlignmentOptions.MidlineRight;
            _searchLabel.raycastTarget = false;
            _searchLabel.text = "Search";
        }

        private void Search(string text, bool next)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0)
            {
                _searchLabel.text = "Search";
                return;
            }
            bool Has(string s) => s.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
            // Names first, then rows whose tooltip has the words.
            var matches = _searchRows.Where(r => Has(r.Name)).Concat(_searchRows.Where(r => !Has(r.Name) && Has(r.Tip))).ToList();
            if (matches.Count == 0)
            {
                _searchLabel.text = "No match";
                return;
            }
            _searchAt = next ? (_searchAt + 1) % matches.Count : 0;
            var match = matches[_searchAt];
            if (_section != match.Section)
            {
                ShowSection(_tabs[_sections.IndexOf(match.Section)], false);
            }
            Canvas.ForceUpdateCanvases();
            _focus.Focus(match.Row, LabelRoom);
            _searchLabel.text = matches.Count == 1 ? "1 match" : $"{_searchAt + 1} of {matches.Count}";
        }

        /// <summary>A text box copied from the game's settings number box, emptied for any text.</summary>
        private static TMP_InputField MakeInput(SoundSettingsTab prefabs, RectTransform parent)
        {
            var input = Object.Instantiate(prefabs._floatSliderPrefab.Slider._valueInput, parent, false);
            input.gameObject.SetActive(true);
            input.name = "Input";
            input.onValueChanged.RemoveAllListeners();
            input.onEndEdit.RemoveAllListeners();
            input.onSubmit.RemoveAllListeners();
            input.onSelect.RemoveAllListeners();
            input.onDeselect.RemoveAllListeners();
            input.contentType = TMP_InputField.ContentType.Standard;
            input.lineType = TMP_InputField.LineType.SingleLine;
            input.characterValidation = TMP_InputField.CharacterValidation.None;
            input.inputValidator = null;
            input.onValidateInput = null;
            input.characterLimit = 40;
            input.interactable = true;
            input.text = "";
            if (input.textComponent != null)
            {
                input.textComponent.alignment = TextAlignmentOptions.MidlineLeft;
            }
            Stretch((RectTransform)input.transform);
            return input;
        }

        /// <summary>A row with a name at the labels' column and a text box where the control goes.</summary>
        private TMP_InputField InputRow(SoundSettingsTab prefabs, Section section, string name, string tip)
        {
            var rt = NewRect(name, section.Root.transform);
            var element = rt.gameObject.AddComponent<LayoutElement>();
            element.preferredHeight = 34f;
            element.preferredWidth = 696f;
            var label = NewRect("Label", rt);
            label.anchorMin = Vector2.zero;
            label.anchorMax = new Vector2(0f, 1f);
            label.pivot = new Vector2(1f, 0.5f);
            label.sizeDelta = new Vector2(LabelRoom - 40f, 0f);
            label.anchoredPosition = new Vector2(-20f, 0f);
            var tmp = label.gameObject.AddComponent<TextMeshProUGUI>();
            tmp.font = _labelStyle.font;
            tmp.fontSize = _labelStyle.fontSize;
            tmp.color = _labelStyle.color;
            tmp.alignment = TextAlignmentOptions.MidlineRight;
            tmp.raycastTarget = false;
            tmp.text = name;
            var box = NewRect("Box", rt);
            Stretch(box);
            box.offsetMax = new Vector2(-120f, 0f);
            var input = MakeInput(prefabs, box);
            if (!string.IsNullOrEmpty(tip))
            {
                rt.gameObject.AddComponent<RowTip>().Text = tip;
            }
            _searchRows.Add((section, rt, name, tip ?? ""));
            return input;
        }

        /// <summary>The help the bar under the page shows for each of the page's own buttons, by the button's word.</summary>
        private static readonly Dictionary<string, string> ButtonTips = new Dictionary<string, string>
        {
            ["Randomize"] = "Sets every body setting at random: the body and bust sliders (inside the locked range unless " +
                            "Unlocked is on), the shape sliders, the bust and clothing settings and the mixed-in model. " +
                            "One Undo puts it all back.",
            ["Copy log for bug report"] = "The first click turns on Debug logging. Do what shows the problem, then click again " +
                                          "to copy the useful part of the log, ready to paste into a bug report.",
            ["Fix this outfit"] = "When the body is still pulled in more than 8 mm under the worn body armor (or else the chest " +
                                  "rig), gives that gear more room and a little less bust. Needs Body gives way on. Undo takes it back.",
            ["Save"] = "Saves this page's settings as a preset under the name typed above, or as Preset 1, 2 and so on when " +
                       "it is empty. A preset with the same name is replaced.",
            ["Load"] = "Uses the chosen preset's settings. The settings as they were are kept as a backup first.",
            ["Rename"] = "Gives the chosen preset the name typed in Name.",
            ["Delete"] = "Deletes the chosen preset. Click twice: the first click asks Sure?",
            ["Random shape"] = "Sets the body, bust and shape sliders at random, each no further from 50 than Random range " +
                               "(and inside the locked range). Undo puts them back.",
            ["Copy"] = "Copies this page's settings to the clipboard as one line of text, to keep or to share.",
            ["Paste"] = "Uses settings copied with Copy from the clipboard. The settings as they were are kept as a backup first.",
            ["Restore"] = "Puts back the chosen backup's settings and outfit profiles. The settings as they are now become a " +
                          "backup first, so this can be taken back too.",
        };

        /// <summary>A row of buttons from the left of the controls, each as wide as its word.</summary>
        private List<DefaultUIButton> ButtonRow(Section section, params (string Text, Action Action)[] buttons)
        {
            var row = NewRect("Buttons", section.Root.transform);
            var element = row.gameObject.AddComponent<LayoutElement>();
            element.preferredHeight = 48f;
            element.preferredWidth = 696f;
            var made = new List<DefaultUIButton>();
            float x = 0f;
            foreach (var (text, action) in buttons)
            {
                var button = MakeButton(_screen._backButton, row, text, action);
                var rt = (RectTransform)button.transform;
                rt.anchorMin = rt.anchorMax = new Vector2(0f, 0.5f);
                rt.pivot = new Vector2(0f, 0.5f);
                float width = FitWidth(button, text, text == "Delete" ? "Sure?" : text);
                rt.anchoredPosition = new Vector2(x, 0f);
                x += width + ButtonGap;
                made.Add(button);
                ButtonTips.TryGetValue(text, out string tip);
                if (tip != null && section.Owner == null)
                {
                    button.gameObject.AddComponent<RowTip>().Text = tip;
                }
                _searchRows.Add((section, row, text, section.Owner == null ? tip ?? "" : ""));
            }
            FitButtons(row);
            return made;
        }

        // ---- rows ----

        private Section NewSection(string name)
        {
            var rt = NewRect(name, _scroll.content);
            var layout = rt.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = layout.childForceExpandHeight = false;
            layout.childAlignment = TextAnchor.UpperLeft;
            layout.spacing = RowGap;
            layout.padding = new RectOffset((int)LabelRoom, 0, 0, 0);
            rt.gameObject.SetActive(false);
            var section = new Section(this, name, rt.gameObject, layout);
            _sections.Add(section);
            return section;
        }

        private void Header(Section section, string text)
        {
            var rt = NewRect(text, section.Root.transform);
            var element = rt.gameObject.AddComponent<LayoutElement>();
            element.preferredHeight = 44f;
            element.preferredWidth = 696f;
            section.Headers.Add(element);

            // Starts where the labels do, with a faint line under it.
            var label = NewRect("Label", rt);
            Stretch(label);
            label.offsetMin = new Vector2(-LabelRoom + 20f, 0f);
            var tmp = label.gameObject.AddComponent<TextMeshProUGUI>();
            tmp.font = _labelStyle.font;
            tmp.fontSize = _labelStyle.fontSize + 4f;
            tmp.color = _labelStyle.color;
            tmp.fontStyle = FontStyles.Bold | FontStyles.UpperCase;
            tmp.alignment = TextAlignmentOptions.BottomLeft;
            tmp.text = text;
            tmp.raycastTarget = false;
            var line = NewRect("Line", rt);
            line.anchorMin = Vector2.zero;
            line.anchorMax = new Vector2(1f, 0f);
            line.pivot = new Vector2(0.5f, 1f);
            line.offsetMin = new Vector2(-LabelRoom + 20f, -5f);
            line.offsetMax = new Vector2(0f, -4f);
            var image = line.gameObject.AddComponent<Image>();
            image.color = new Color(1f, 1f, 1f, 0.12f);
            image.raycastTarget = false;
        }

        /// <summary>A line or two of text under a header, at the labels' column.</summary>
        private TMP_Text Note(Section section)
        {
            var rt = NewRect("Note", section.Root.transform);
            var element = rt.gameObject.AddComponent<LayoutElement>();
            element.preferredHeight = 58f;
            element.preferredWidth = 696f;
            var label = NewRect("Label", rt);
            Stretch(label);
            label.offsetMin = new Vector2(-LabelRoom + 20f, 0f);
            var tmp = label.gameObject.AddComponent<TextMeshProUGUI>();
            tmp.font = _labelStyle.font;
            tmp.fontSize = _labelStyle.fontSize;
            tmp.color = _labelStyle.color;
            tmp.alignment = TextAlignmentOptions.MidlineLeft;
            tmp.enableWordWrapping = true;
            tmp.raycastTarget = false;
            return tmp;
        }

        /// <summary>
        /// What the character on the page wears, as the settings see it, with the rows that change nothing on it now
        /// dimmed: the body armor rows without body armor, the chest rig rows without a rig or with body armor, the
        /// waist row without a rig, the gear fit rows with gear fitting off, the give-way rows without that gear, and any
        /// value its outfit profile sets.
        /// </summary>
        private string ShowWorn()
        {
            var info = Reshaper.InfoOf(_preview.Body);
            bool known = info != null;
            bool armor = known && info.Armor, rig = known && info.Rig, fit = Plugin.FitGear.Value;
            bool profiled = known && Plugin.UseProfiles.Value && GearProfiles.Find(info, _gearProfile);
            var p = _gearProfile;
            var set = new List<string>();
            bool Own(int? value, string name)
            {
                if (profiled && value.HasValue)
                {
                    set.Add(name);
                    return true;
                }
                return false;
            }
            bool kept = Own(p.Kept, "bust kept"), press = Own(p.Press, "bust pressed"), room = Own(p.Room, "gear room"),
                 jiggle = Own(p.Jiggle, "jiggle kept"), contain = Own(p.Contain, "kept inside the sides"),
                 loose = Own(p.Looseness, "clothing looseness");
            bool lift = Own(p.Lift, "lift"), spacing = Own(p.Spacing, "spacing"), projection = Own(p.Projection, "projection");

            Dim(Plugin.GearFitStrength, fit);
            Dim(Plugin.GearBustRoom, fit && !room);
            Dim(Plugin.BustUnderArmor, !known || armor && !kept);
            Dim(Plugin.BustPressArmor, !known || armor && !press);
            Dim(Plugin.BustUnderRig, !known || rig && !armor && !kept);
            Dim(Plugin.BustPressRig, !known || rig && !armor && !press);
            Dim(Plugin.HipsUnderRig, !known || rig);
            bool headGear = known && info.HeadGear.Count > 0, faceGear = known && info.FaceGear.Count > 0;
            bool torsoGear = known && info.Gear.Count > 0;
            Dim(Plugin.FitHeadToHeadgear, !known || headGear);
            Dim(Plugin.FitHeadToFaceGear, !known || faceGear);
            Dim(Plugin.FitHeadgearToHead, !known || headGear);
            Dim(Plugin.FitFaceGearToHead, !known || faceGear);
            Dim(Plugin.FitGearMost, !known || Plugin.FitHeadgearToHead.Value && headGear || Plugin.FitFaceGearToHead.Value && faceGear);
            Dim(Plugin.FitHeadFirst, !known || Plugin.FitHeadgearToHead.Value && Plugin.FitHeadToHeadgear.Value && headGear
                                     || Plugin.FitFaceGearToHead.Value && Plugin.FitHeadToFaceGear.Value && faceGear);
            Dim(Plugin.FitBodyToGear, !known || torsoGear);
            bool headGives = !known || Plugin.FitHeadToHeadgear.Value && headGear || Plugin.FitHeadToFaceGear.Value && faceGear;
            bool gives = !known || Plugin.FitBodyToGear.Value && torsoGear;
            Dim(Plugin.FitHeadGap, headGives);
            Dim(Plugin.FitHeadGive, headGives);
            Dim(Plugin.FitHeadMost, headGives);
            Dim(Plugin.FitGap, gives);
            Dim(Plugin.FitGive, gives);
            Dim(Plugin.FitMost, gives);
            // Takes something worn under something else.
            bool layered = !known || info.GearSlots.Values.Where(s => s == EquipmentSlot.ArmorVest || s == EquipmentSlot.TacticalVest || s == EquipmentSlot.Backpack).Distinct().Count() > 1;
            Dim(Plugin.FitGearToGear, layered);
            Dim(Plugin.FitLayerGap, layered && Plugin.FitGearToGear.Value);
            Dim(Plugin.FitLayerGive, layered && Plugin.FitGearToGear.Value);
            Dim(Plugin.FitLayerMost, layered && Plugin.FitGearToGear.Value);
            if (!Plugin.ReshapeGear.Value)
            {
                foreach (var row in GearRows)
                {
                    Dim(row, false);
                }
            }
            Dim(Plugin.JiggleUnderArmor, !known || armor && !jiggle);
            Dim(Plugin.JiggleUnderRig, !known || rig && !armor && !jiggle);
            Dim(Plugin.BustContain, !contain);
            Dim(Plugin.ClothLooseness, !loose);
            Dim(Plugin.CleavageBridge, !loose);
            Dim(Plugin.BustHang, !loose);
            Dim(Plugin.LookSliders[Regions.BustLift], !lift);
            Dim(Plugin.LookSliders[Regions.BustSpacing], !spacing);
            Dim(Plugin.LookSliders[Regions.BustProjection], !projection);

            if (!known)
            {
                return "<alpha=#99>Worn now: not read yet.";
            }
            string what = armor && rig ? info.ArmorItem == null ? "an armored chest rig, which counts as body armor" : "body armor and a chest rig"
                : armor ? "body armor" : rig ? "a chest rig, no body armor" : "no body armor or chest rig";
            string text = "Worn now: " + what + ".";
            text += headGear && faceGear ? " On the head: headgear and a face cover or glasses."
                : headGear ? " On the head: headgear." : faceGear ? " On the head: a face cover or glasses." : " Nothing on the head.";
            if (!fit)
            {
                text += " Gear fitting is off.";
            }
            if (set.Count > 0)
            {
                text += " Its outfit profile sets " + string.Join(", ", set) + " (PER ITEM tab).";
            }
            return text + "\n<alpha=#99>Dimmed rows change nothing on what is worn now.";
        }

        // The GEAR tab's rows under its one switch.
        private static ConfigEntryBase[] GearRows => new ConfigEntryBase[]
        {
            Plugin.FitGear, Plugin.ReshapeModdedGear, Plugin.GearFitStrength, Plugin.GearBustRoom, Plugin.BustUnderArmor, Plugin.BustPressArmor, Plugin.BustUnderRig,
            Plugin.BustPressRig, Plugin.HipsUnderRig, Plugin.FitBodyToGear, Plugin.FitGap, Plugin.FitGive, Plugin.FitMost, Plugin.FitGearToGear,
            Plugin.FitLayerGap, Plugin.FitLayerGive, Plugin.FitLayerMost, Plugin.FitHeadToHeadgear, Plugin.FitHeadToFaceGear, Plugin.FitHeadGap,
            Plugin.FitHeadGive, Plugin.FitHeadMost, Plugin.FitHeadgearToHead, Plugin.FitFaceGearToHead, Plugin.FitHeadFirst, Plugin.FitGearMost
        };

        private void Dim(ConfigEntryBase entry, bool counts)
        {
            if (_labels.TryGetValue(entry, out var label) && label != null)
            {
                label.alpha = counts ? 1f : 0.45f;
            }
        }

        private T Control<T>(T prefab, Section section, ConfigEntryBase entry, string name = null) where T : SettingControl
        {
            // A double click on the name puts the setting back to its default.
            var control = Row(prefab, section, name ?? entry.Definition.Key, entry.Description?.Description,
                () => entry.BoxedValue = entry.DefaultValue, "Double-click the name to reset it.");
            section.Entries.Add(entry);
            // SUMMARY repeats settings from the other tabs: each is kept once, and its row is the one on its own tab
            // (built after SUMMARY), for search and for dimming.
            if (!_entries.Contains(entry))
            {
                _entries.Add(entry);
            }
            _rows[entry] = (RectTransform)control.transform;
            _rowEntry[(RectTransform)control.transform] = entry;
            var label = control.Text != null ? control.Text.GetComponent<TMP_Text>() : null;
            if (label != null)
            {
                _labels[entry] = label;
            }
            return control;
        }

        /// <summary>One of the game's settings controls as a row: its name, tooltip and what a double click on the name does (told in the tooltip).</summary>
        private T Row<T>(T prefab, Section section, string name, string tip, Action doubleClick, string doubleClickText) where T : SettingControl
        {
            var control = Object.Instantiate(prefab, section.Root.transform, false);
            control.gameObject.SetActive(true);
            control.name = name;
            ReshapeTab.SetRaw(control.Text, name);
            var how = new List<string>();
            if (control is SettingFloatSlider)
            {
                how.Add("Click the number to type a value.");
            }
            if (doubleClick != null && doubleClickText != null)
            {
                how.Add(doubleClickText);
            }
            string text = tip ?? "";
            if (how.Count > 0)
            {
                text += (text.Length > 0 ? "\n" : "") + "<alpha=#99>" + string.Join("  ", how);
            }
            if (text.Length > 0)
            {
                // The whole row, its name included, shows the tooltip: a clear backing catches the gaps between the parts.
                var area = NewRect("Hover", control.transform);
                Stretch(area);
                area.offsetMin = new Vector2(-LabelRoom + 20f, 0f);
                area.SetAsFirstSibling();
                area.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
                area.gameObject.AddComponent<Image>().color = Color.clear;
                control.gameObject.AddComponent<RowTip>().Text = text;
            }
            var label = control.Text.GetComponent<TMP_Text>();
            if (label != null && doubleClick != null)
            {
                label.raycastTarget = true;
                label.gameObject.AddComponent<DoubleClick>().Action = () =>
                {
                    if (!Plugin.PageLocked.Value)
                    {
                        doubleClick();
                    }
                };
            }
            // The game's settings lists place their rows at the rows' own size.
            var rt = (RectTransform)control.transform;
            var size = rt.rect.size;
            if (size.x < 1f || size.y < 1f)
            {
                size = new Vector2(696f, 34f);
            }
            var element = control.gameObject.AddComponent<LayoutElement>();
            element.preferredWidth = size.x;
            element.preferredHeight = size.y;
            _rowWidth = Mathf.Max(_rowWidth, size.x);
            _searchRows.Add((section, rt, name, tip ?? ""));
            _controlRows.Add(rt);
            return control;
        }

        private void Toggle(SoundSettingsTab prefabs, Section section, ConfigEntry<bool> entry, string name = null)
        {
            var control = Control(prefabs._togglePrefab, section, entry, name);
            control.Toggle.Bind(value =>
            {
                if (!_refreshing)
                {
                    entry.Value = value;
                }
            });
            _refreshers.Add(() => control.Toggle.UpdateValue(entry.Value, false));
        }

        private void Slider(SoundSettingsTab prefabs, Section section, ConfigEntry<int> entry, Func<Vector2> range = null, string name = null)
        {
            var limits = entry.Description?.AcceptableValues as AcceptableValueRange<int>;
            range = range ?? (() => new Vector2(limits?.MinValue ?? 0, limits?.MaxValue ?? 100));
            var control = Control(prefabs._floatSliderPrefab, section, entry, name);
            // A body region's row lights that region on the character while the mouse is over it.
            int region = Array.IndexOf(Plugin.RegionSliders, entry);
            if (region >= 0)
            {
                control.gameObject.AddComponent<RowHover>().Over = over =>
                {
                    if (_sculpt != null)
                    {
                        _sculpt.RowRegion = over ? region : _sculpt.RowRegion == region ? -1 : _sculpt.RowRegion;
                    }
                };
            }
            var slider = control.Slider;
            slider._slider.wholeNumbers = true;
            slider.Bind(value =>
            {
                if (!_refreshing)
                {
                    entry.Value = Mathf.RoundToInt(value);
                }
            });
            var shown = new Vector2(float.NaN, float.NaN);
            _refreshers.Add(() =>
            {
                var r = range();
                if (r != shown)
                {
                    shown = r;
                    slider.Show(r.x, r.y, "0");
                }
                slider.UpdateValue(entry.Value, false, r.x, r.y);
            });
        }

        private void Slider(SoundSettingsTab prefabs, Section section, ConfigEntry<float> entry, string format, string name = null)
        {
            var limits = entry.Description?.AcceptableValues as AcceptableValueRange<float>;
            float min = limits?.MinValue ?? 0f, max = limits?.MaxValue ?? 1f;
            var control = Control(prefabs._floatSliderPrefab, section, entry, name);
            var slider = control.Slider;
            slider._slider.wholeNumbers = false;
            slider.Show(min, max, format);
            slider.Bind(value =>
            {
                if (!_refreshing)
                {
                    entry.Value = value;
                }
            });
            _refreshers.Add(() => slider.UpdateValue(entry.Value, false, min, max));
        }

        private void SelectList(SoundSettingsTab prefabs, Section section, ConfigEntry<string> entry)
        {
            var values = (entry.Description?.AcceptableValues as AcceptableValueList<string>)?.AcceptableValues ?? new[] { entry.Value };
            Select(prefabs, section, entry, values.Cast<object>().ToArray(), values);
        }

        private void Select(SoundSettingsTab prefabs, Section section, ConfigEntryBase entry, object[] values, string[] names)
        {
            var control = Control(prefabs._dropDownPrefab, section, entry);
            control.DropDown.Show(names.ToIl2CppList());
            control.DropDown.OnValueChanged.Subscribe(index =>
            {
                if (!_refreshing && index >= 0 && index < values.Length && !Equals(entry.BoxedValue, values[index]))
                {
                    entry.BoxedValue = values[index];
                }
            });
            _refreshers.Add(() => control.DropDown.UpdateValue(Mathf.Max(0, Array.IndexOf(values, entry.BoxedValue)), false));
        }

        private DefaultUIButton MakeButton(DefaultUIButton source, Transform parent, string text, Action onClick)
        {
            var button = Object.Instantiate(source, parent, false);
            button.gameObject.SetActive(true);
            button.name = text;
            button.SetIcon(null);
            button.SetRawText(text, button.HeaderSize);
            button.OnClick.AddListener(() =>
            {
                try
                {
                    onClick();
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogError($"Reshape page: {ex}");
                }
            });
            return button;
        }

        // ---- state ----

        private void OnSettingChanged(object sender, SettingChangedEventArgs e)
        {
            if (_root == null)
            {
                // The screen went without the page being hidden first: let go of the settings and the view.
                _config.SettingChanged -= OnSettingChanged;
                _shown = false;
                Try(_preview.Detach);
                return;
            }
            if (_shown)
            {
                // A whole set being applied records and refreshes once, at its end.
                if (!_applying)
                {
                    Record(e.ChangedSetting);
                    Refresh();
                }
            }
        }

        // The settings, then the outfit profiles last.
        // CCC's switches last, so a START FROM card that sets them is one step too.
        private object[] Snapshot() => _entries.Select(e => e.BoxedValue).Append(GearProfiles.State()).Append(CccState()).ToArray();

        /// <summary>Adds the settings as they are now as a step (or into the last step, when it is the same change going on).</summary>
        private void Record(object entry)
        {
            var now = Snapshot();
            if (_at >= 0 && now.SequenceEqual(_history[_at]))
            {
                return;
            }
            bool same = entry != null && entry == _lastEntry && (Input.GetMouseButton(0) || Time.unscaledTime - _lastTime < 0.6f);
            if (_at > 0 && _at == _history.Count - 1 && (Time.frameCount == _lastFrame || same))
            {
                _history[_at] = now;
            }
            else
            {
                _history.RemoveRange(_at + 1, _history.Count - _at - 1);
                _history.Add(now);
                _at = _history.Count - 1;
            }
            _lastEntry = entry;
            _lastFrame = Time.frameCount;
            _lastTime = Time.unscaledTime;
            UpdateUndo();
        }

        private void Undo() => Step(-1);

        private void Redo() => Step(1);

        private void Step(int by)
        {
            int to = _at + by;
            if (to < 0 || to >= _history.Count || Plugin.PageLocked.Value)
            {
                return;
            }
            _at = to;
            _lastEntry = null;
            var values = _history[to];
            _applying = true;
            try
            {
                // Unlocked first (it limits the region sliders), the preset last (it sets the sliders it owns).
                var order = Enumerable.Range(0, _entries.Count)
                    .OrderBy(i => _entries[i] == Plugin.Unlocked ? 0 : _entries[i] == Plugin.BodyPreset ? 2 : 1);
                foreach (int i in order)
                {
                    if (!Equals(_entries[i].BoxedValue, values[i]))
                    {
                        _entries[i].BoxedValue = values[i];
                    }
                }
                GearProfiles.SetState((string)values[_entries.Count]);
                SetCccState((string)values[_entries.Count + 1]);
            }
            finally
            {
                _applying = false;
            }
            Refresh();
            UpdateUndo();
        }

        private void UpdateUndo()
        {
            if (_undo != null)
            {
                bool open = !Plugin.PageLocked.Value;
                _undo.Interactable = open && _at > 0;
                _redo.Interactable = open && _at < _history.Count - 1;
            }
            UpdateFooter();
        }

        // ---- lock, copy and paste, settings ----

        private void ToggleLock()
        {
            Plugin.PageLocked.Value = !Plugin.PageLocked.Value;
            ApplyLock();
            Toast(Plugin.PageLocked.Value ? "Reshape settings locked" : "Reshape settings unlocked");
        }

        /// <summary>Locked: the list, Default, Undo, Redo, Paste and shaping on the character do nothing; turning still works.</summary>
        private void ApplyLock()
        {
            bool locked = Plugin.PageLocked.Value;
            if (_listGroup != null)
            {
                _listGroup.interactable = !locked;
                _listGroup.alpha = locked ? 0.6f : 1f;
            }
            _lock?.SetRawText(locked ? "Unlock" : "Lock", _lock.HeaderSize);
            if (_lock != null)
            {
                IconOnly(_lock, locked ? "locked" : "unlocked", LockTip(locked));
            }
            if (_default != null)
            {
                _default.Interactable = !locked && DefaultDoes(_section);
            }
            if (_paste != null)
            {
                _paste.Interactable = !locked;
            }
            UpdateUndo();
        }

        private const string CopyPrefix = "FemReshape1:";

        /// <summary>The page's settings as one line of text on the clipboard.</summary>
        private void CopySettings()
        {
            var values = new Dictionary<string, string>();
            foreach (var entry in _entries)
            {
                values[EntryKey(entry)] = entry.GetSerializedValue();
            }
            string json = Il2CppCompat.Json(values);
            GUIUtility.systemCopyBuffer = CopyPrefix + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(json));
            Toast("Reshape settings copied to clipboard");
        }

        /// <summary>Settings copied with Copy, from the clipboard; one Undo step. Settings it does not name stay as they are.</summary>
        private void PasteSettings()
        {
            if (Plugin.PageLocked.Value)
            {
                return;
            }
            string text = (GUIUtility.systemCopyBuffer ?? "").Trim();
            Dictionary<string, string> values = null;
            if (text.StartsWith(CopyPrefix, StringComparison.Ordinal))
            {
                try
                {
                    string json = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(text.Substring(CopyPrefix.Length)));
                    values = Il2CppCompat.JsonRead<Dictionary<string, string>>(json);
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning($"Reshape page: the clipboard's settings could not be read: {ex.Message}");
                }
            }
            if (values == null)
            {
                Toast("No reshape settings on the clipboard", true);
                return;
            }
            SavedSettings.Backup(Capture(), GearProfiles.State());
            int applied = Apply(values);
            Plugin.Log.LogInfo($"Reshape page: pasted {applied} of {values.Count} settings");
            Toast("Reshape settings pasted");
        }

        /// <summary>The settings a preset or backup keeps: all of the page's, but not the Random button's range.</summary>
        private Dictionary<string, string> Capture() =>
            _entries.Where(e => e != Plugin.RandomRange).ToDictionary(EntryKey, e => e.GetSerializedValue());

        /// <summary>Settings by "section/key", as one Undo step; ones not named stay as they are. Returns how many were used.</summary>
        private int Apply(Dictionary<string, string> values)
        {
            int applied = 0;
            _applying = true;
            try
            {
                // Unlocked first (it limits the region sliders), then the preset (it sets the sliders it owns), then the rest.
                foreach (var entry in _entries.OrderBy(e => e == Plugin.Unlocked ? 0 : e == Plugin.BodyPreset ? 1 : 2))
                {
                    if (!values.TryGetValue(EntryKey(entry), out string value))
                    {
                        continue;
                    }
                    try
                    {
                        entry.SetSerializedValue(value);
                        applied++;
                    }
                    catch (Exception ex)
                    {
                        Plugin.Log.LogWarning($"Reshape page: value for {entry.Definition.Key} not used: {ex.Message}");
                    }
                }
            }
            finally
            {
                _applying = false;
            }
            Record(null);
            Refresh();
            return applied;
        }

        private static string EntryKey(ConfigEntryBase entry) => entry.Definition.Section + "/" + entry.Definition.Key;

        /// <summary>Opens the settings window (F12) at this mod's settings.</summary>
        private static void OpenSettings()
        {
            if (!BepInEx.Unity.IL2CPP.IL2CPPChainloader.Instance.Plugins.TryGetValue("com.bepis.bepinex.configurationmanager", out var info) || info.Instance == null)
            {
                Toast("The settings window (Configuration Manager) is not installed", true);
                return;
            }
            var manager = info.Instance;
            // Opened first: the window makes its list of settings when it opens, and searching before then fails.
            manager.GetType().GetProperty("DisplayingWindow")?.SetValue(manager, true);
            var search = manager.GetType().GetProperty("SearchString");
            if (search != null && search.CanWrite)
            {
                try
                {
                    // Searching for the mod's name shows only its settings, already open.
                    search.SetValue(manager, Plugin.PluginName);
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogInfo($"Reshape page: the settings window opened without a search ({(ex.InnerException ?? ex).Message})");
                }
            }
        }

        /// <summary>The game's own notification in the corner of the screen.</summary>
        private static void Toast(string text, bool alert = false)
        {
            try
            {
                EFT.Communications.NotificationManager.DisplayMessageNotification(text, EFT.Communications.ENotificationDurationType.Default,
                    alert ? EFT.Communications.ENotificationIconType.Alert : EFT.Communications.ENotificationIconType.Default);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogInfo($"Reshape page: {text} (no notification: {ex.Message})");
            }
        }

        private void Refresh()
        {
            _refreshing = true;
            try
            {
                // One that fails does not stop the rest.
                foreach (var refresh in _refreshers)
                {
                    Try(refresh);
                }
                Try(UpdateQuick);
                Try(UpdateFrame);
            }
            finally
            {
                _refreshing = false;
            }
        }

        private void UpdateButtons()
        {
            _pause.SetRawText(_preview.Paused ? "Resume" : "Pause", _pause.HeaderSize);
            bool look = (_lookParts != null && _previewing && !_randomShown) || _chosenGear;
            _gear.SetRawText((_previewing && !look) || _preview.GearHidden ? ShowWord : HideWord, _gear.HeaderSize);
            _random.gameObject.SetActive(!InRaid);
            _compare.SetRawText(Reshaper.ShowMade != null ? CompareOn : CompareOff, _compare.HeaderSize);
            IconOnly(_pause, _preview.Paused ? "play" : "pause", _preview.Paused ? "Resume the pose" : "Pause the pose");
            IconOnly(_compare, Reshaper.ShowMade != null ? "male" : "female", CompareTip(Reshaper.ShowMade != null));
            UpdateQuick();
            UpdatePoses();
            UpdateDock();
        }

        private void UpdatePoses()
        {
            if (_posesShown != _preview.PosesVersion)
            {
                _posesShown = _preview.PosesVersion;
                _pose.Slider.Show(_preview.PoseNames());
            }
            _pose.Slider.UpdateValue(_preview.Pose, false);
        }

        /// <summary>The rows in the middle of the list, labels included.</summary>
        private void Center()
        {
            float width = _scroll.viewport != null ? _scroll.viewport.rect.width : ((RectTransform)_scroll.transform).rect.width;
            int left = Mathf.RoundToInt(Mathf.Max(LabelRoom, (width - _rowWidth + LabelRoom) * 0.5f));
            foreach (var section in _sections)
            {
                section.Layout.padding.left = left;
                foreach (var header in section.Headers)
                {
                    header.preferredWidth = _rowWidth;
                }
                LayoutRebuilder.MarkLayoutForRebuild((RectTransform)section.Root.transform);
            }
        }

        private static bool DefaultDoes(Section section) =>
            section != null && (section.HasDefault?.Invoke() ?? (section.Entries.Count > 0 || section.Reset != null));

        private void Selected(Section section)
        {
            _section = section;
            if (_default != null)
            {
                _default.Interactable = !Plugin.PageLocked.Value && DefaultDoes(section);
            }
            _scroll.verticalNormalizedPosition = 1f;
            FrameSelected(section);
        }

        /// <summary>The shown section's settings back to their defaults (the preset last, so it sets the sliders it owns).</summary>
        private void ResetSection()
        {
            if (_section == null || Plugin.PageLocked.Value)
            {
                return;
            }
            Plugin.Log.LogInfo($"Reshape page: Default on {_section.Name}");
            _section.Reset?.Invoke();
            foreach (var entry in _section.Entries.OrderBy(e => e == Plugin.BodyPreset ? 1 : 0))
            {
                entry.BoxedValue = entry.DefaultValue;
            }
            Record(null);
            Refresh();
        }

        // ---- pieces ----

        /// <summary>The Achievements tab's list background and border, else a plain dark panel. Returns the border.</summary>
        private Transform AddBackground(RectTransform panel)
        {
            var part = _screen._achievementsScreen != null ? _screen._achievementsScreen.transform.Find("TasksPanel/TasksPart") : null;
            var background = part != null ? part.Find("TasksBackground") : null;
            var border = part != null ? part.Find("Border") : null;
            if (background == null)
            {
                var image = panel.gameObject.AddComponent<Image>();
                image.color = new Color(0f, 0f, 0f, 0.75f);
                return null;
            }
            Stretch((RectTransform)Object.Instantiate(background, panel, false));
            if (border == null)
            {
                return null;
            }
            var copy = Object.Instantiate(border, panel, false);
            Stretch((RectTransform)copy);
            return copy;
        }

        /// <summary>The Overall tab's scroll view (its scrollbar and mask) with a new list in it, else a plain one.</summary>
        private ScrollRect MakeScroll(RectTransform panel)
        {
            ScrollRect scroll = null;
            var source = _screen._overallScreen != null ? _screen._overallScreen.transform.Find("RightSide/Scroll View") : null;
            if (source != null && source.GetComponent<ScrollRect>() != null)
            {
                var copy = Object.Instantiate(source, panel, false);
                // Copied as it is: when the page is made from a click on its tab, the Overall tab's list is hidden.
                copy.gameObject.SetActive(true);
                scroll = copy.GetComponent<ScrollRect>();
                if (scroll.content != null)
                {
                    Object.DestroyImmediate(scroll.content.gameObject);
                }
            }
            else
            {
                var view = NewRect("Scroll View", panel);
                scroll = view.gameObject.AddComponent<ScrollRect>();
                var viewport = NewRect("Viewport", view);
                Stretch(viewport);
                viewport.gameObject.AddComponent<RectMask2D>();
                viewport.gameObject.AddComponent<Image>().color = Color.clear;
                scroll.viewport = viewport;
                scroll.scrollSensitivity = 30f;
            }
            var rt = (RectTransform)scroll.transform;
            Stretch(rt);
            rt.offsetMin = new Vector2(10f, 10f);
            rt.offsetMax = new Vector2(-20f, -10f);

            var content = NewRect("Content", scroll.viewport != null ? scroll.viewport : rt);
            content.anchorMin = new Vector2(0f, 1f);
            content.anchorMax = Vector2.one;
            content.pivot = new Vector2(0.5f, 1f);
            content.sizeDelta = Vector2.zero;
            var layout = content.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
            layout.padding = new RectOffset(0, 0, 4, 20);
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            scroll.content = content;
            for (var t = content.parent; t != null && t != panel; t = t.parent)
            {
                t.gameObject.SetActive(true);
            }
            scroll.horizontal = false;
            scroll.vertical = true;
            return scroll;
        }

        private static RectTransform NewRect(string name, Transform parent)
        {
            var go = Il2CppCompat.UiObject(name);
            go.layer = parent.gameObject.layer;
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            return rt;
        }

        private static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.offsetMin = rt.offsetMax = Vector2.zero;
        }

        /// <summary>"AsMade" -> "As made".</summary>
        private static string Words(string name)
        {
            var sb = new System.Text.StringBuilder();
            foreach (char c in name)
            {
                if (char.IsUpper(c) && sb.Length > 0)
                {
                    sb.Append(' ').Append(char.ToLowerInvariant(c));
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        /// <summary>Calls its action on a double click.</summary>
        private sealed class DoubleClick : MonoBehaviour, IPointerClickHandler
        {
            public DoubleClick(System.IntPtr pointer) : base(pointer) { }

            public Action Action;

            public void OnPointerClick(PointerEventData eventData)
            {
                if (eventData.button == PointerEventData.InputButton.Left && eventData.clickCount == 2)
                {
                    try
                    {
                        Action?.Invoke();
                    }
                    catch (Exception ex)
                    {
                        Plugin.Log.LogError($"Reshape page: {ex}");
                    }
                }
            }
        }

        /// <summary>Calls its action twice a second while it is active.</summary>
        private sealed class Ticker : MonoBehaviour
        {
            public Ticker(System.IntPtr pointer) : base(pointer) { }

            public Action Act;
            private float _next, _nextLog;

            private void Update()
            {
                if (Act == null || Time.unscaledTime < _next)
                {
                    return;
                }
                _next = Time.unscaledTime + 0.5f;
                try
                {
                    Act();
                }
                catch (Exception ex)
                {
                    // Keeps going (it also repairs the list); the error is logged at most once a minute.
                    if (Time.unscaledTime >= _nextLog)
                    {
                        _nextLog = Time.unscaledTime + 60f;
                        Plugin.Log.LogError($"Reshape page: {ex}");
                    }
                }
            }
        }

        /// <summary>
        /// Shows the row's description in the game's tooltip once the mouse rests on the row. Not while a mouse button
        /// is held, the list scrolls or a value is being typed, so it never covers a slider being moved.
        /// </summary>
        internal sealed class RowTip : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
        {
            public RowTip(System.IntPtr pointer) : base(pointer) { }

            private const float MaxWidth = 460f;

            public string Text;
            public float Delay = 0.45f;
            private bool _over, _shown, _toPanel;
            private float _since;

            /// <summary>Asked when the pointer comes onto a row: true when the page shows the row's help in its own panel instead.</summary>
            internal static Func<RowTip, bool> Panel;

            public void OnPointerEnter(PointerEventData eventData)
            {
                _over = true;
                _since = Time.unscaledTime;
                _toPanel = false;
                try
                {
                    _toPanel = Panel != null && Panel(this);
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogError($"Reshape page help: {ex}");
                }
            }

            public void OnPointerExit(PointerEventData eventData)
            {
                _over = false;
                Hide();
            }

            private void Update()
            {
                if (!_over || _toPanel)
                {
                    return;
                }
                var selected = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
                if (Input.GetMouseButton(0) || Input.GetMouseButton(1) || Input.GetMouseButton(2) || Input.mouseScrollDelta.y != 0f
                    || (selected != null && selected.GetComponent<TMP_InputField>() != null))
                {
                    Hide();
                    _since = Time.unscaledTime;
                    return;
                }
                if (!_shown && Time.unscaledTime - _since >= Delay)
                {
                    var tooltip = Tooltip();
                    if (tooltip != null)
                    {
                        tooltip.Show(Text, null, 0f, MaxWidth);
                        _shown = true;
                    }
                }
            }

            private void OnDisable()
            {
                _over = false;
                Hide();
            }

            private void Hide()
            {
                if (_shown)
                {
                    _shown = false;
                    var tooltip = Tooltip();
                    if (tooltip != null)
                    {
                        tooltip.Close();
                    }
                }
            }

            private static SimpleTooltip Tooltip() => ItemUiContext.Instance != null ? ItemUiContext.Instance.Tooltip : null;
        }

        /// <summary>On a choice's slider: the game's tooltip names the choice at the notch under the mouse.</summary>
        private sealed class NotchTip : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
        {
            public NotchTip(System.IntPtr pointer) : base(pointer) { }

            public Func<string[]> Names;
            private bool _over;
            private Camera _camera;
            private int _shown = -1;

            public void OnPointerEnter(PointerEventData eventData)
            {
                _over = true;
                _camera = eventData.enterEventCamera;
            }

            public void OnPointerExit(PointerEventData eventData)
            {
                _over = false;
                Hide();
            }

            private void OnDisable()
            {
                _over = false;
                Hide();
            }

            private void Update()
            {
                if (!_over)
                {
                    return;
                }
                var names = Names?.Invoke();
                var rect = (RectTransform)transform;
                if (names == null || names.Length == 0
                    || !RectTransformUtility.ScreenPointToLocalPointInRectangle(rect, Input.mousePosition, _camera, out var local))
                {
                    Hide();
                    return;
                }
                float t = Mathf.InverseLerp(rect.rect.xMin, rect.rect.xMax, local.x);
                int index = Mathf.RoundToInt(t * (names.Length - 1));
                var tooltip = ItemUiContext.Instance != null ? ItemUiContext.Instance.Tooltip : null;
                if (index == _shown || tooltip == null)
                {
                    return;
                }
                if (_shown >= 0)
                {
                    tooltip.Close();
                }
                tooltip.Show(names[index], null, 0f, 300f);
                _shown = index;
            }

            private void Hide()
            {
                if (_shown >= 0)
                {
                    _shown = -1;
                    var tooltip = ItemUiContext.Instance != null ? ItemUiContext.Instance.Tooltip : null;
                    if (tooltip != null)
                    {
                        tooltip.Close();
                    }
                }
            }
        }

        /// <summary>Tells when the mouse goes over the row and off it again.</summary>
        private sealed class RowHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
        {
            public RowHover(System.IntPtr pointer) : base(pointer) { }

            public Action<bool> Over;

            public void OnPointerEnter(PointerEventData eventData) => Over?.Invoke(true);

            public void OnPointerExit(PointerEventData eventData) => Over?.Invoke(false);

            private void OnDisable() => Over?.Invoke(false);
        }

        /// <summary>Brings a row into view (an eased scroll, only when it is not already in view) and lights it for a moment.</summary>
        private sealed class RowFocus : MonoBehaviour
        {
            public RowFocus(System.IntPtr pointer) : base(pointer) { }

            private const float ScrollTime = 0.3f, HoldTime = 1.2f, FadeTime = 1f, Glow = 0.16f;

            public ScrollRect Scroll;
            // While true (the region is being shaped on the character) the row stays lit.
            public Func<bool> Hold;
            private RectTransform _glow;
            private Image _image;
            private float _from, _to, _scrollStart = -1f, _litUntil;

            /// <summary>Drops a scroll still under way (the list is about to change under it).</summary>
            public void Stop()
            {
                _scrollStart = -1f;
            }

            public void Focus(RectTransform row, float labelRoom)
            {
                if (_glow == null)
                {
                    _glow = NewRect("Focus", row);
                    _glow.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
                    _image = _glow.gameObject.AddComponent<Image>();
                    _image.raycastTarget = false;
                }
                // Behind the row, its label (drawn left of the control) included.
                _glow.SetParent(row, false);
                _glow.SetAsFirstSibling();
                _glow.anchorMin = Vector2.zero;
                _glow.anchorMax = Vector2.one;
                _glow.offsetMin = new Vector2(-labelRoom + 12f, -3f);
                _glow.offsetMax = new Vector2(8f, 3f);
                _glow.gameObject.SetActive(true);
                _litUntil = Time.unscaledTime + HoldTime;

                var content = Scroll.content;
                var viewport = Scroll.viewport != null ? Scroll.viewport : (RectTransform)Scroll.transform;
                float room = content.rect.height - viewport.rect.height;
                if (room <= 1f)
                {
                    return;
                }
                // The row's top and bottom, down from the top of the list.
                float top = -content.InverseTransformPoint(row.TransformPoint(new Vector3(0f, row.rect.yMax))).y;
                float bottom = -content.InverseTransformPoint(row.TransformPoint(new Vector3(0f, row.rect.yMin))).y;
                float shownTop = (1f - Scroll.verticalNormalizedPosition) * room;
                if (top >= shownTop + 8f && bottom <= shownTop + viewport.rect.height - 8f)
                {
                    return;
                }
                float wanted = Mathf.Clamp((top + bottom) * 0.5f - viewport.rect.height * 0.5f, 0f, room);
                Scroll.velocity = Vector2.zero;
                _from = Scroll.verticalNormalizedPosition;
                _to = 1f - wanted / room;
                _scrollStart = Time.unscaledTime;
            }

            private void Update()
            {
                if (_scrollStart >= 0f)
                {
                    float t = Mathf.Clamp01((Time.unscaledTime - _scrollStart) / ScrollTime);
                    Scroll.verticalNormalizedPosition = Mathf.Lerp(_from, _to, t * t * (3f - 2f * t));
                    if (t >= 1f)
                    {
                        _scrollStart = -1f;
                    }
                }
                if (_glow == null || !_glow.gameObject.activeSelf)
                {
                    return;
                }
                if (Hold != null && Hold())
                {
                    _litUntil = Time.unscaledTime + HoldTime;
                }
                float fade = Mathf.Clamp01((_litUntil + FadeTime - Time.unscaledTime) / FadeTime);
                _image.color = new Color(1f, 0.85f, 0.45f, Glow * fade);
                if (fade <= 0f)
                {
                    _glow.gameObject.SetActive(false);
                }
            }
        }

        /// <summary>One section of settings and its tab.</summary>
        private sealed class Section
        {
            public readonly string Name;
            public readonly GameObject Root;
            public readonly VerticalLayoutGroup Layout;
            public ITabController Binding;
            public readonly List<ConfigEntryBase> Entries = new List<ConfigEntryBase>();
            public readonly List<LayoutElement> Headers = new List<LayoutElement>();
            // A plugin tab's own refreshers (PageTabs.Refresh); Fem's sections refresh with the page.
            public readonly List<Action> Refreshers = new List<Action>();
            // What Default does besides putting the section's settings back.
            public Action Reset;
            // Whether Default has anything to do here; null: when the section has settings or a Reset.
            public Func<bool> HasDefault;
            // The plugin whose page this is (PageTabs); null on Fem's own.
            public PageTabs.Entry Owner;
            private readonly ReshapePage _page;

            public Section(ReshapePage page, string name, GameObject root, VerticalLayoutGroup layout)
            {
                _page = page;
                Name = name;
                Root = root;
                Layout = layout;
            }

            public void Show()
            {
                Root.SetActive(true);
                _page.Selected(this);
            }

            public Task<bool> TryHide()
            {
                Root.SetActive(false);
                return Task.FromResult(true);
            }
        }
    }
}
