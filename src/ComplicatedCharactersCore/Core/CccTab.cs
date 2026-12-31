// The CCC tab on Fem Reshape's page: one place for every system in CCC, as sub-pages under one row of page buttons.
// THIS CHARACTER says what each system does to each piece the page's character wears and has the switches for that one
// character; TRACKING (head tracking) and PERFORMANCE hold CCC's own settings; FACES, PHYSICS and RETARGET hold those systems' settings
// (an old standalone plugin still installed runs in place of CCC's own, and the page says so). RETARGET is in CccTabRetarget.cs.
// Fem's Default button resets the shown sub-page (PageTabs.OnDefault, Fem 0.5.7 and later).
// CCC 1.0.3: with Fem's page frame (PageTabs.FrameVersion 1, Fem 0.6.0 and later) the seven sub-pages are pages of their own in
// Fem's sidebar, under COMPLICATED CHARACTERS CORE: each Header a folding section, the advanced rows folded in EVERYDAY, every
// setting's row able to say it differs from its default, and the page's RESET in place of the Defaults buttons. An older Fem
// gets the one CCC tab as before.
// Made with Fem's own rows (PageTabs ApiVersion 1), found by reflection only: without Fem the settings stay in the F12
// config. Every row reads and writes the same config entries as F12, so a change shows at once and is saved the same way.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Unity.IL2CPP;
using BepInEx.Configuration;
using EFT;
using UnityEngine;
using UnityEngine.UI;
using ComplicatedCharactersCore.HeadTracking;

namespace ComplicatedCharactersCore
{
    internal static partial class CccTab
    {
        const string FemGuid = "com.trappuss.femreshapeeverything";
        const string TabId = "ccc";
        const float RowWidth = 696f;
        const float LabelRoom = 300f;   // Fem's rows keep 320 on their left for labels; its notes start 20 into it, as these buttons do

        static Type _api;
        static MethodInfo _header, _note, _choice, _slider, _buttons, _refresh;
        static PropertyInfo _active;
        static MethodInfo _registerPage, _advanced, _offWhen, _rowDefault;
        internal static bool Hooked;
        /// <summary>CCC's pages are pages of Fem's frame (its sidebar), not sub-pages of one CCC tab.</summary>
        internal static bool Framed { get; private set; }
        static ConfigEntry<float> Cycle;

        internal static void Bind(ConfigFile c) =>
            Cycle = c.Bind("Debug", "CCC tab page cycle", 0f, new ConfigDescription("Test aid: seconds each CCC tab sub-page is shown, in turn, from when the tab opens. 0 = off. Leave at 0.", new AcceptableValueRange<float>(0f, 30f)));

        static readonly string[] Pages = { "SUMMARY", "THIS CHARACTER", "TRACKING", "PERFORMANCE", "FACES", "PHYSICS", "RETARGET" };
        static readonly string[] PageIds = { "ccc.summary", "ccc.character", "ccc.tracking", "ccc.performance", "ccc.faces", "ccc.physics", "ccc.retarget" };
        const string Group = "COMPLICATED CHARACTERS CORE";
        // the rows each page folds under "Show N more" in Fem's EVERYDAY view, by the start of their names
        static readonly string[][] Advanced =
        {
            null, null,
            new[] { "Body turn", "Head speed", "Eye speed", "Distance", "Mouse point distance", "Mouse hold", "Calm after combat" },
            new[] { "Full detail", "Reduced detail", "Most characters" },
            new[] { "Average blink gap" },
            new[] { "Hold when damped", "Face covers count", "Damping", "Elasticity", "Stiffness", "Inertia", "Gravity", "Default swing limit", "Distance" },
            new[] { "Gear bends", "Head gear by landmarks", "Spine leans", "Physics and faces from", "Materials as", "In the menus", "Scale across", "Scale up", "Scale deep" },
        };
        // the system each page is for: its sidebar entry says OFF while that system is off (the other pages: while all four are)
        static readonly string[] PageSystem = { null, null, "tracking", null, "faces", "physics", "retarget" };
        static int _page;
        static RectTransform _area;
        static readonly List<GameObject>[] _rows = Pages.Select(_ => new List<GameObject>()).ToArray();
        static readonly List<CanvasGroup> _tabs = new List<CanvasGroup>();

        /// <summary>Fem Reshape's PageTabs (ApiVersion 1), or null.</summary>
        static Type Api()
        {
            if (_api != null) return _api;
            if (!IL2CPPChainloader.Instance.Plugins.TryGetValue(FemGuid, out var info) || info.Instance == null) return null;
            var t = info.Instance.GetType().Assembly.GetType("FemReshapeEverything.PageTabs", false);
            var ver = t?.GetField("ApiVersion", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
            if (t == null || !(ver is int v) || v != 1)
            {
                CccPlugin.Log.LogInfo($"Fem Reshape {info.Metadata.Version} has no PageTabs ApiVersion 1 (found {ver ?? "none"}): CCC's settings in the F12 config only");
                return null;
            }
            var R = typeof(RectTransform);
            const BindingFlags f = BindingFlags.Public | BindingFlags.Static;
            _header = t.GetMethod("Header", f, null, new[] { R, typeof(string) }, null);
            _note = t.GetMethod("Note", f, null, new[] { R, typeof(Func<string>) }, null);
            _choice = t.GetMethod("Choice", f, null, new[] { R, typeof(string), typeof(string), typeof(Func<string[]>), typeof(Func<int>), typeof(Action<int>) }, null);
            _slider = t.GetMethod("Slider", f, null, new[] { R, typeof(string), typeof(string), typeof(float), typeof(float), typeof(string), typeof(Func<float>), typeof(Action<float>) }, null);
            _buttons = t.GetMethod("Buttons", f, null, new[] { R, typeof(string[]), typeof(Action[]) }, null);
            _refresh = t.GetMethod("Refresh", f, null, new[] { R }, null);
            _active = t.GetProperty("ActiveBody", f);
            if (t.GetField("FrameVersion", f)?.GetValue(null) is int frame && frame >= 1)
            {
                var S = typeof(string);
                _registerPage = t.GetMethod("RegisterPage", f, null, new[] { S, S, S, typeof(Action<RectTransform>), typeof(Action<PlayerBody>), typeof(Action) }, null);
                _advanced = t.GetMethod("Advanced", f, null, new[] { S, typeof(string[]) }, null);
                _offWhen = t.GetMethod("OffWhen", f, null, new[] { S, typeof(Func<bool>) }, null);
                _rowDefault = t.GetMethod("RowDefault", f, null, new[] { R, typeof(Func<bool>), typeof(Action) }, null);
            }
            if (_header == null || _note == null || _choice == null || _slider == null || _buttons == null || _refresh == null)
            {
                CccPlugin.Log.LogWarning("Fem Reshape's row helpers not as expected: CCC's settings in the F12 config only");
                return null;
            }
            return _api = t;
        }

        /// <summary>Adds the CCC tab to Fem Reshape's page. Called before the modules start, so a module that would add a tab of
        /// its own puts its rows on a CCC sub-page instead.</summary>
        internal static void Hook()
        {
            _started = true;
            if (CccApi.MasterOff) { CccPlugin.Log.LogInfo("CCC stands aside (master switch off): its pages are added when it is on again"); return; }
            try
            {
                var t = Api();
                if (t == null) { CccPlugin.Log.LogInfo("Fem Reshape not loaded: CCC's settings in the F12 config only"); return; }
                var onDefault = t.GetMethod("OnDefault", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string), typeof(Action) }, null);
                if (_registerPage != null && _advanced != null && _offWhen != null && _rowDefault != null && onDefault != null) HookPages(t, onDefault);
                else
                {
                    var reg = t.GetMethods(BindingFlags.Public | BindingFlags.Static).FirstOrDefault(m => m.Name == "Register" && m.GetParameters().Length == 5);
                    if (reg == null) { CccPlugin.Log.LogWarning("PageTabs.Register not as expected: CCC's settings in the F12 config only"); return; }
                    reg.Invoke(null, new object[] { TabId, "CCC", (Action<RectTransform>)Build, (Action<PlayerBody>)BodyChanged, (Action)Closed });
                    // Fem's top-bar Default: the shown sub-page goes back to its defaults (Fem 0.5.7 and later)
                    if (onDefault != null) onDefault.Invoke(null, new object[] { TabId, (Action)(() => ResetPage(_page)) });
                    else CccPlugin.Log.LogInfo("Fem Reshape has no PageTabs.OnDefault: its Default leaves the CCC tab alone; each page keeps its own Defaults button");
                }
                Hooked = true;
                Physics.PhysicsModule.OwnTab = false;
                ComplicatedCharactersCore.Faces.FacesModule.OwnTab = false;
                CccPlugin.Log.LogInfo(Framed ? $"CCC's {Pages.Length} pages added to Fem Reshape {IL2CPPChainloader.Instance.Plugins[FemGuid].Metadata.Version}'s sidebar"
                    : $"CCC tab added to Fem Reshape {IL2CPPChainloader.Instance.Plugins[FemGuid].Metadata.Version}'s page");
            }
            catch (Exception e) { CccPlugin.Log.LogWarning("CCC tab not added to Fem Reshape: " + e); }
        }

        static bool _started;

        /// <summary>CCC 1.0.9: the master switch. Off: CCC's pages leave Fem's page (from the next time it opens, as Fem's
        /// Unregister does), the page's face preview stops. On again: the pages are added as at start.</summary>
        internal static void MasterSwitch(bool off)
        {
            if (!off) { if (_started && !Hooked) Hook(); return; }
            if (!Hooked) return;
            Closed();
            var un = Api()?.GetMethod("Unregister", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null);
            if (un == null) { CccPlugin.Log.LogWarning("CCC master switch: Fem Reshape's PageTabs.Unregister not found, CCC's pages stay"); return; }
            foreach (var id in Framed ? PageIds : new[] { TabId }) un.Invoke(null, new object[] { id });
            // the readers CCC put on Fem's page areas stop now, shown or not
            foreach (var r in Resources.FindObjectsOfTypeAll<Reread>()) if (r != null) UnityEngine.Object.Destroy(r);
            Hooked = false;
            _page = Framed ? -1 : 0;
            foreach (var l in _rows) l.Clear();
            CccPlugin.Log.LogInfo("CCC's pages taken off Fem Reshape's page");
        }

        /// <summary>Each sub-page as a page of Fem's frame, in the sidebar order, with its RESET, advanced rows and OFF state.</summary>
        static void HookPages(Type t, MethodInfo onDefault)
        {
            for (int i = 0; i < Pages.Length; i++)
            {
                int p = i;
                // Fem tells every page of the frame the page's character: told to the first page only, one call is enough for all
                _registerPage.Invoke(null, new object[] { PageIds[p], Group, Pages[p], (Action<RectTransform>)(area => BuildPage(p, area)),
                    p == 0 ? (Action<PlayerBody>)BodyChanged : null, p == 0 ? (Action)Closed : null });
                onDefault.Invoke(null, new object[] { PageIds[p], (Action)(() => ResetPage(p)) });
                if (Advanced[p] != null) _advanced.Invoke(null, new object[] { PageIds[p], Advanced[p] });
                _offWhen.Invoke(null, new object[] { PageIds[p], (Func<bool>)(() => PageOff(p)) });
            }
            // a CCC tab an earlier load added (none from this one): not listed twice
            t.GetMethod("Unregister", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null)?.Invoke(null, new object[] { TabId });
            Framed = true;
            _page = -1;
        }

        static bool PageOff(int page)
        {
            if (PageSystem[page] != null) return !CccApi.GetToggle(PageSystem[page]);
            foreach (var s in PageSystem) if (s != null && CccApi.GetToggle(s)) return false;
            return true;
        }

        // ------------------------------------------------------------------------------------------ rows

        static RectTransform Header(string text) => (RectTransform)_header.Invoke(null, new object[] { _area, text });
        static RectTransform Note(Func<string> text) => (RectTransform)_note.Invoke(null, new object[] { _area, text });
        static RectTransform Choice(string name, string tip, string[] options, Func<int> get, Action<int> set) =>
            (RectTransform)_choice.Invoke(null, new object[] { _area, name, tip, (Func<string[]>)(() => options), get, set });
        static RectTransform Buttons(string[] labels, Action[] actions) => (RectTransform)_buttons.Invoke(null, new object[] { _area, labels, actions });
        static void OnOff(ConfigEntry<bool> e) => Mark(Choice(e.Definition.Key, e.Description.Description, new[] { "On", "Off" }, () => e.Value ? 0 : 1, i => e.Value = i == 0), e);

        static void Slide(ConfigEntry<float> e, string format)
        {
            float min = 0f, max = 1f;
            if (e.Description.AcceptableValues is AcceptableValueRange<float> r) { min = r.MinValue; max = r.MaxValue; }
            Mark(_slider.Invoke(null, new object[] { _area, e.Definition.Key, e.Description.Description, min, max, format, (Func<float>)(() => e.Value), (Action<float>)(x => e.Value = x) }), e);
        }

        static void Slide(ConfigEntry<int> e)
        {
            int min = 0, max = 100;
            if (e.Description.AcceptableValues is AcceptableValueRange<int> r) { min = r.MinValue; max = r.MaxValue; }
            Mark(_slider.Invoke(null, new object[] { _area, e.Definition.Key, e.Description.Description, (float)min, (float)max, "0", (Func<float>)(() => e.Value), (Action<float>)(x => e.Value = Mathf.RoundToInt(x)) }), e);
        }

        /// <summary>In Fem's frame: the row of a setting says when it differs from its default, and its section's RESET puts it back.</summary>
        internal static void Mark(object row, ConfigEntryBase e)
        {
            if (e != null) Mark(row, () => Differs(e.BoxedValue, e.DefaultValue), () => e.BoxedValue = e.DefaultValue);
        }

        internal static void Mark(object row, Func<bool> changed, Action reset)
        {
            if (!Framed || !(row is RectTransform rt)) return;
            try { _rowDefault.Invoke(null, new object[] { rt, changed, reset }); }
            catch (Exception e) { CccPlugin.Log.LogWarning("CCC page: a row's default not given to Fem: " + (e.InnerException ?? e).Message); }
        }

        // a float a hair off its default (written back through a slider) is still the default
        static bool Differs(object value, object def) =>
            value is float a && def is float b ? Mathf.Abs(a - b) > 1e-4f * Mathf.Max(1f, Mathf.Abs(b)) : !Equals(value, def);

        static void Defaults(params ConfigEntryBase[] entries)
        {
            Action reset = () => { foreach (var e in entries) e.BoxedValue = e.DefaultValue; };
            _reset[_building] = reset;
            // in Fem's frame the page's RESET does it
            if (!Framed) Buttons(new[] { "Defaults" }, new Action[] { reset });
        }

        // what Fem's Default (the frame's RESET PAGE) does on each sub-page, set while the page is built
        static readonly Action[] _reset = new Action[Pages.Length];
        static int _building;

        static void ResetPage(int page)
        {
            if (page < 0 || page >= Pages.Length || _reset[page] == null) return;
            try { _reset[page](); CccPlugin.Log.LogInfo($"CCC tab: Default put back {Pages[page]}'s defaults"); }
            catch (Exception e) { CccPlugin.Log.LogWarning($"CCC tab, {Pages[page]}: Default: " + (e.InnerException ?? e)); }
        }

        /// <summary>The rows made by build, kept as one sub-page.</summary>
        static int _pageStart, _switchesAt = int.MaxValue;
        static RectTransform _rtRow, _lookRow;

        // test aid: clicks a switch the way a mouse click does (the row's toggle flips and tells its listeners)
        static void Click(RectTransform row, string name)
        {
            var t = row != null ? row.GetComponentInChildren<Toggle>(true) : null;
            if (t == null) { CccPlugin.Log.LogInfo("CCC tab: test aid found no switch " + name); return; }
            t.isOn = !t.isOn;
            var body = ActiveBody();
            CccPlugin.Log.LogInfo($"CCC tab: test aid clicked {name}: ticked {t.isOn}; retarget here {IsRetargeted(body)}, tracking here {HeadTrackingModule.LooksHere(body)}");
        }

        static void Page(int page, Action build)
        {
            int from = _pageStart = _area.childCount;
            _building = page;
            _reset[page] = null;
            try { build(); }
            catch (Exception e) { CccPlugin.Log.LogWarning($"CCC tab, {Pages[page]}: " + (e.InnerException ?? e)); }
            for (int i = from; i < _area.childCount; i++) _rows[page].Add(_area.GetChild(i).gameObject);
        }

        // ------------------------------------------------------------------------------------------ the tab

        static void Build(RectTransform area)
        {
            if (Api() == null) return;
            _area = area;
            foreach (var l in _rows) l.Clear();
            _tabs.Clear();

            Header("CCC");
            PageButtons();

            Page(SummaryPage, Summary);
            Page(CharacterPage, ThisCharacter);
            Page(CharacterPage + 1, LookAround);
            Page(CharacterPage + 2, Performance);
            Page(FacesPage, Faces);
            Page(PhysicsPageAt, PhysicsPage);
            Page(RetargetPageAt, Retarget);
            Show();

            // the readouts follow the page's character: read the rows again while the tab is shown
            if (area.gameObject.GetComponent<Reread>() == null) area.gameObject.AddComponent<Reread>();
            CccPlugin.Log.LogInfo("CCC tab built with Fem's rows");
        }

        static readonly Action[] Builders = { Summary, ThisCharacter, LookAround, Performance, Faces, PhysicsPage, Retarget };

        /// <summary>One page of Fem's frame, in the area it gives that page.</summary>
        static void BuildPage(int page, RectTransform area)
        {
            if (Api() == null) return;
            _area = area;
            _rows[page].Clear();
            Page(page, Builders[page]);
            // CCC 1.0.8: one reader per area: a page built again in the same area added another each time
            var reread = area.gameObject.GetComponent<Reread>();
            if (reread == null) reread = area.gameObject.AddComponent<Reread>();
            reread.At = page;
            CccPlugin.Log.LogInfo($"CCC page {Pages[page]} built in Fem's frame");
        }

        static void BodyChanged(PlayerBody body)
        {
            _worn = null;
            FacesPreview(body);
        }

        static void Closed() => FacesPreview(null);

        // the page's character plays the face moment being edited only while the FACES page is shown
        static void FacesPreview(PlayerBody body)
        {
            if (!ComplicatedCharactersCore.Faces.FacesModule.Active) return;
            try
            {
                if (body != null && _page == FacesPage) ComplicatedCharactersCore.Faces.FaceMenu.BodyChanged(body);
                else ComplicatedCharactersCore.Faces.FaceMenu.Closed();
            }
            catch (Exception e) { CccPlugin.Log.LogWarning("CCC tab: face preview: " + e.Message); }
        }

        const int SummaryPage = 0, CharacterPage = 1, FacesPage = 4, PhysicsPageAt = 5, RetargetPageAt = 6;

        /// <summary>The row of page buttons across the whole width, wrapped onto a second line when the seven do not fit; the
        /// shown page's button bright, the others dimmed.</summary>
        static void PageButtons()
        {
            var actions = new Action[Pages.Length];
            for (int i = 0; i < Pages.Length; i++) { int p = i; actions[i] = () => { _page = p; Show(); }; }
            var row = Buttons(Pages, actions);
            if (row == null) return;
            const float gap = 8f;
            var all = new List<RectTransform>();
            float total = 0f;
            foreach (Transform t in row) if (t is RectTransform r) { all.Add(r); total += Width(r) + gap; }
            // all on one line when they fit, else split evenly over the fewest lines that fit
            int lines = Mathf.Max(1, Mathf.CeilToInt(total / (RowWidth + LabelRoom)));
            int perLine = Mathf.CeilToInt(all.Count / (float)lines);
            float x = -LabelRoom, y = 0f;
            for (int i = 0; i < all.Count; i++)
            {
                var b = all[i];
                float w = Width(b);
                if (i > 0 && (i % perLine == 0 || x + w > RowWidth)) { x = -LabelRoom; y -= 52f; }
                b.anchorMin = b.anchorMax = new Vector2(0f, 1f);
                b.pivot = new Vector2(0f, 1f);
                b.anchoredPosition = new Vector2(x, y - 2f);
                x += w + gap;

                _tabs.Add(b.gameObject.GetComponent<CanvasGroup>() ?? b.gameObject.AddComponent<CanvasGroup>());
            }
            var element = row.GetComponent<LayoutElement>();
            if (element != null) element.preferredHeight = 52f - y;
        }

        static float Width(RectTransform b) => b.rect.width > 1f ? b.rect.width : b.sizeDelta.x;

        static void Show()
        {
            for (int p = 0; p < _rows.Length; p++)
                foreach (var go in _rows[p])
                    if (go != null && go.activeSelf != (p == _page)) go.SetActive(p == _page);
            for (int i = 0; i < _tabs.Count; i++)
                if (_tabs[i] != null) _tabs[i].alpha = i == _page ? 1f : 0.5f;
            _worn = null;
            FacesPreview(ActiveBody());
        }

        // the RETARGET page is the one shown and the tab is on the screen (its rows are drawn)
        internal static bool RetargetPageOpen
        {
            get
            {
                if (_page != RetargetPageAt) return false;
                foreach (var go in _rows[RetargetPageAt]) if (go != null && go.activeInHierarchy) return true;
                return false;
            }
        }

        static PlayerBody ActiveBody()
        {
            try { return _active?.GetValue(null) as PlayerBody; }
            catch { return null; }
        }

        // ------------------------------------------------------------------------------------------ SUMMARY

        /// <summary>Each system's own switch, one row each (the same settings as on their pages and in F12).</summary>
        static void Summary()
        {
            Note(() => "CCC's systems at a glance: each switch turns a whole system on or off for everyone, and the last two say whether head tracking runs on bots and on Fika players. The finer settings are on the other pages.");
            Header("Systems");
            foreach (var id in CccApi.ToggleIds())
            {
                if (!CccApi.ToggleMain(id)) continue;
                string k = id;
                Mark(Choice(CccApi.ToggleLabel(k), CccApi.ToggleHelp(k), new[] { "On", "Off" }, () => CccApi.GetToggle(k) ? 0 : 1, i => CccApi.SetToggle(k, i == 0)), CccApi.ToggleEntry(k));
            }
            Defaults(CccApi.MainEntries());
        }

        // ------------------------------------------------------------------------------------------ THIS CHARACTER

        const string Yes = "#b4cf8a", No = "#7a7a7a";
        static string On(string word) => $"<color={Yes}>{word}</color>";
        static string Off(string word = "none") => $"<color={No}>{word}</color>";

        sealed class Worn
        {
            public PlayerBody Body;
            public float Until;
            public string Outfit = "";
            public readonly string[] Lines = new string[4];
        }

        static Worn _worn;
        static readonly EBodyModelPart[] Parts = { EBodyModelPart.Head, EBodyModelPart.Body, EBodyModelPart.Hands, EBodyModelPart.Feet };
        static readonly string[] PartNames = { "HEAD", "UPPER", "HANDS", "LOWER" };
        const string Cols = "<pos=13%>{0}<pos=46%>{1}<pos=58%>{2}<pos=70%>{3}<pos=82%>{4}";

        static void ThisCharacter()
        {
            Note(() => "What CCC does to the character at left, piece by piece. An outfit is a set of matching clothes; clothes are the upper, hands and lower; the head is the head.");
            Header("Worn now");
            Note(() => WornNow()?.Outfit ?? "No character shown.");
            Note(() => "<b>PIECE" + string.Format(Cols, "ITEM", "RETARGET", "FACES", "PHYSICS", "TRACKING") + "</b>");
            for (int i = 0; i < 4; i++) { int k = i; Note(() => WornNow()?.Lines[k] ?? ""); }

            _switchesAt = _area.childCount - _pageStart;
            Header("On this character");
            Note(() => "Only for the character at left. The settings for everyone are on the other pages.");
            _rtRow = _lookRow = null;
            if (RetargetFound())
                _rtRow = Choice("Retarget here", "Puts the outfit's own model on the character at left, moved by the game's skeleton, or takes it off again. Not saved: a character shown again is retargeted again.",
                    new[] { "On", "Off" }, () => IsRetargeted(ActiveBody()) ? 0 : 1, _ => SetRetarget(ActiveBody(), !IsRetargeted(ActiveBody())));
            _lookRow = Choice("Tracking here", "Whether the character at left looks around on its own. Not saved: a character shown again looks around again.",
                new[] { "On", "Off" }, () => HeadTrackingModule.LooksHere(ActiveBody()) ? 0 : 1, _ => HeadTrackingModule.SetHere(ActiveBody(), !HeadTrackingModule.LooksHere(ActiveBody())));
            Note(() => "Face animation and physics are set for every character on the FACES and PHYSICS pages.");
            _reset[CharacterPage] = () =>
            {
                var body = ActiveBody();
                if (body == null) return;
                if (RetargetFound() && !IsRetargeted(body)) SetRetarget(body, true);
                if (!HeadTrackingModule.LooksHere(body)) HeadTrackingModule.SetHere(body, true);
            };
        }

        static Worn WornNow()
        {
            var body = ActiveBody();
            if (body == null) return null;
            float now = Time.unscaledTime;
            if (_worn != null && _worn.Body == body && now < _worn.Until) return _worn;
            var w = new Worn { Body = body, Until = now + 1f };
            try { FillWorn(body, w); }
            catch (Exception e) { w.Outfit = "Not readable: " + e.Message; }
            return _worn = w;
        }

        static void FillWorn(PlayerBody body, Worn w)
        {
            var skins = new Component[4];
            var names = new string[4];
            if (body.BodySkins != null)
                for (int i = 0; i < 4; i++)
                    if (body.BodySkins.TryGetValue(Parts[i], out var s) && s is Component c && c != null) { skins[i] = c; names[i] = c.name.Replace("(Clone)", "").Trim(); }

            w.Outfit = OutfitLine(names);
            bool retargeted = IsRetargeted(body);
            var look = body.GetComponent<HeadLook>();
            bool looks = HT.On.Value && look != null && look.isActiveAndEnabled;
            bool eyes = looks && look.Eyes != null && look.Eyes.isActiveAndEnabled && look.Eyes.EyesAlive > 0;
            for (int i = 0; i < 4; i++)
            {
                if (skins[i] == null) { w.Lines[i] = $"<b>{PartNames[i]}</b><pos=13%>{Off("nothing worn")}"; continue; }
                string rt = !RetargetFound() ? Off("not installed") : retargeted ? On("on") : Off("off");
                string face = i == 0 ? (HasFace(skins[i]) ? On("face clips") : Off()) : Off();
                string phys = Swings(skins[i]) ? On(i == 0 ? "hair" : "swings") : Off();
                string lk = i == 0 ? (looks ? On(eyes ? "head + eyes" : "head") : Off(HT.On.Value ? "off here" : "off"))
                    : i == 1 ? (looks && HT.BodyTilt.Value > 0.01f ? On("upper body") : Off()) : Off();
                w.Lines[i] = $"<b>{PartNames[i]}</b>" + string.Format(Cols, Short(names[i], 30), rt, face, phys, lk);
            }
        }

        static string Short(string s, int n) => string.IsNullOrEmpty(s) ? "-" : s.Length <= n ? s : s.Substring(0, n - 1) + "…";

        /// <summary>"outfit: name (all pieces match)" when the pieces share a name, else the pieces are mixed.</summary>
        static string OutfitLine(string[] names)
        {
            var worn = names.Where(n => !string.IsNullOrEmpty(n)).ToList();
            if (worn.Count == 0) return "Nothing worn.";
            string common = worn[0];
            foreach (var n in worn.Skip(1))
            {
                int k = 0;
                while (k < common.Length && k < n.Length && char.ToLowerInvariant(common[k]) == char.ToLowerInvariant(n[k])) k++;
                common = common.Substring(0, k);
            }
            common = common.TrimEnd('_', '-', ' ', '.');
            return common.Length >= 4 ? $"outfit: {common} (all {worn.Count} pieces match)" : "mixed clothes: the pieces come from different outfits";
        }

        // ---- what the other systems do to a piece, read by type name so it works whether a system is its own plugin or in CCC

        static readonly Dictionary<string, List<FieldInfo>> _allOf = new Dictionary<string, List<FieldInfo>>();
        static float _nextTypes;

        /// <summary>The static "All" sets of every loaded MonoBehaviour type with this name (each plugin's own copy).</summary>
        static List<FieldInfo> AllOf(string typeName)
        {
            if (_allOf.TryGetValue(typeName, out var list) && (list.Count > 0 || Time.unscaledTime < _nextTypes)) return list;
            _nextTypes = Time.unscaledTime + 10f;
            list = new List<FieldInfo>();
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                var n = a.GetName().Name;
                if (n != "CODFaces" && n != "CharacterPhysics" && n != typeof(CccTab).Assembly.GetName().Name) continue;
                Type[] types;
                try { types = a.GetTypes(); } catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }
                foreach (var t in types)
                {
                    if (t.Name != typeName || !typeof(MonoBehaviour).IsAssignableFrom(t)) continue;
                    var f = t.GetField("All", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                    if (f != null) list.Add(f);
                }
            }
            return _allOf[typeName] = list;
        }

        static IEnumerable<MonoBehaviour> Alive(string typeName)
        {
            foreach (var f in AllOf(typeName))
                if (f.GetValue(null) is IEnumerable set)
                    foreach (var o in set)
                        if (o is MonoBehaviour m && m != null) yield return m;
        }

        static bool HasFace(Component headSkin)
        {
            foreach (var r in Alive("FaceRig"))
                if (r.transform == headSkin.transform || r.transform.IsChildOf(headSkin.transform)) return true;
            return false;
        }

        static bool Swings(Component skin)
        {
            foreach (var r in Alive("PhysicsRig"))
            {
                var f = r.GetType().GetField("_skins", BindingFlags.NonPublic | BindingFlags.Instance);
                if (f?.GetValue(r) is IDictionary d && d.Contains(skin)) return true;
            }
            return false;
        }

        // ---- Retarged System's public API (RetargetProto.RetargetApi, ApiVersion 1)

        static Type _rt;
        static MethodInfo _isRt, _attach, _detach;
        static float _nextRt;

        static bool RetargetFound()
        {
            if (_rt != null) return true;
            if (Time.unscaledTime < _nextRt) return false;
            _nextRt = Time.unscaledTime + 10f;
            // the retarget that runs first: CCC's own, or an old RetargedSystem.dll still installed in its place
            var running = IL2CPPChainloader.Instance.Plugins.TryGetValue(RetargetGuid, out var info) && info.Instance != null ? info.Instance.GetType().Assembly : null;
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies().OrderBy(x => x == running ? 0 : 1))
            {
                var t = a.GetType("RetargetProto.RetargetApi", false);
                if (t == null || !(t.GetField("ApiVersion", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is int v) || v != 1) continue;
                var arg = new[] { typeof(PlayerBody) };
                _isRt = t.GetMethod("IsRetargeted", BindingFlags.Public | BindingFlags.Static, null, arg, null);
                _attach = t.GetMethod("Attach", BindingFlags.Public | BindingFlags.Static, null, arg, null);
                _detach = t.GetMethod("Detach", BindingFlags.Public | BindingFlags.Static, null, arg, null);
                if (_isRt != null && _attach != null && _detach != null) { _rt = t; return true; }
            }
            return false;
        }

        static bool IsRetargeted(PlayerBody body)
        {
            if (body == null || !RetargetFound()) return false;
            try { return (bool)_isRt.Invoke(null, new object[] { body }); }
            catch { return false; }
        }

        // Fem's page puts the retarget back on its character unless its own "Retarget here" is off, so CCC's switch sets that
        // same switch's state, and before putting it on lets Fem's reshape go of the body as Fem's switch does
        static void FemHere(PlayerBody body, bool on)
        {
            try
            {
                const BindingFlags S = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                var page = _api?.GetField("Page", S)?.GetValue(null);
                // CCC 1.0.8: a Fem Reshape whose page has no such state (0.6.0 and later) still has its reshape let go before she is put
                // on; before, CCC stopped there, and a reshaped body was retargeted under Fem's copies
                var flag = page?.GetType().GetField("_retargetHereOff", BindingFlags.Instance | BindingFlags.NonPublic);
                if (flag != null) flag.SetValue(page, !on);
                if (!on) return;
                var asm = _api.Assembly;
                var willTake = asm.GetType("FemReshapeEverything.RetargetCompat", false)?.GetMethod("WillTake", S, null, new[] { typeof(PlayerBody) }, null);
                var release = asm.GetType("FemReshapeEverything.Reshaper", false)?.GetMethod("ReleaseNow", S, null, new[] { typeof(PlayerBody) }, null);
                if (willTake != null && release != null && (bool)willTake.Invoke(null, new object[] { body })) release.Invoke(null, new object[] { body });
            }
            catch (Exception e) { CccPlugin.Log.LogWarning("CCC tab: Fem's Retarget here state not set: " + (e.InnerException ?? e).Message); }
        }

        static void SetRetarget(PlayerBody body, bool on)
        {
            // a click always means "the other way": the tick box can be out of step with the character, and attaching a
            // character that is already attached loses it, so a switch to the state it already has does nothing
            if (body == null || !RetargetFound()) return;
            FemHere(body, on);
            if (IsRetargeted(body) == on) return;
            try { (on ? _attach : _detach).Invoke(null, new object[] { body }); }
            catch (Exception e) { CccPlugin.Log.LogWarning("CCC tab: retarget " + (on ? "on" : "off") + " failed: " + (e.InnerException ?? e).Message); }
            _worn = null;
        }

        // ------------------------------------------------------------------------------------------ TRACKING

        static void LookAround()
        {
            Header("Head tracking");
            Note(() =>
            {
                var b = ActiveBody();
                var h = b != null ? b.GetComponent<HeadLook>() : null;
                if (!HT.On.Value) return "Head tracking is off for everyone.";
                if (h == null || !h.isActiveAndEnabled) return "The character at left does not look around now.";
                return $"The character at left: {h.ModeText}.";
            });
            OnOff(HT.On);
            Slide(HT.Strength, "0.00");
            Slide(HT.MaxTurn, "0");
            Slide(HT.BodyTilt, "0.00");
            Slide(HT.Speed, "0.0");
            OnOff(HT.Eyes);
            Slide(HT.EyeSpeed, "0.0");
            Slide(HT.Distance, "0");

            Header("Who looks around");
            OnOff(HT.Own);
            OnOff(HT.Menu);
            OnOff(HT.Others);
            OnOff(HT.Bots);

            Header("What they look at");
            Note(() => "Turn off anything that should not catch their eye.");
            OnOff(HT.Drift);
            OnOff(HT.People);
            OnOff(HT.Loot);
            OnOff(HT.Sounds);
            OnOff(HT.Mouse);
            Slide(HT.MouseDepth, "0.0");
            Slide(HT.MouseHold, "0");
            Slide(HT.Calm, "0");
            Defaults(HT.On, HT.Strength, HT.MaxTurn, HT.BodyTilt, HT.Speed, HT.Eyes, HT.EyeSpeed, HT.Distance, HT.Own, HT.Menu, HT.Others, HT.Bots,
                HT.Drift, HT.People, HT.Loot, HT.Sounds, HT.Mouse, HT.MouseDepth, HT.MouseHold, HT.Calm);
        }

        // ------------------------------------------------------------------------------------------ PERFORMANCE

        static void Performance()
        {
            Header("Performance");
            Note(() => "These settings are for head tracking. Your own character and menu characters always get full detail.");
            Note(() => Bodies.InRaid
                ? $"Now: {Detail.CountFull} character(s) at full detail, {Detail.CountReduced} reduced, {Detail.CountOff} with no work."
                : $"Now: {Bodies.All.Count} character(s) known, all at full detail in the menus.");
            OnOff(Detail.Bots);
            OnOff(Detail.Fika);
            OnOff(Detail.OffScreen);
            Header("Detail by distance");
            Slide(Detail.FullDistance, "0");
            Slide(Detail.ReducedDistance, "0");
            Slide(Detail.MaxFull);
            Slide(Detail.ReducedEvery);
            Defaults(Detail.Bots, Detail.Fika, Detail.OffScreen, Detail.FullDistance, Detail.ReducedDistance, Detail.MaxFull, Detail.ReducedEvery);
        }

        // ------------------------------------------------------------------------------------------ FACES, PHYSICS, RETARGET

        static bool Running<T>() where T : CccModule => CccPlugin.Modules.Any(m => m is T && !m.Broken);

        static string OwnPlugin(string guid, string name, string where) =>
            IL2CPPChainloader.Instance.Plugins.TryGetValue(guid, out var info)
                ? $"The old {name} plugin ({info.Metadata.Version}) is still installed and runs in place of CCC's own: its settings are {where}. Take it out to use CCC's."
                : $"CCC's {name} has not started. The log says why.";

        static void Faces()
        {
            // the settings come here only while CCC's own Faces runs; with the old plugin installed that plugin has them
            if (Running<ComplicatedCharactersCore.Faces.FacesModule>() && ComplicatedCharactersCore.Faces.FacesModule.Active) { ComplicatedCharactersCore.Faces.FaceMenu.BuildSection(_area, _api); _reset[FacesPage] = ComplicatedCharactersCore.Faces.FaceMenu.ResetAll; return; }
            Header("Face animation");
            Note(() => OwnPlugin("com.sptcharacter.codfaces", "COD Faces", "on its FACES tab"));
        }

        static void PhysicsPage()
        {
            // the settings come here only while CCC's own Physics runs; with the old plugin installed that plugin has them
            if (Running<Physics.PhysicsModule>() && Physics.PhysicsModule.Active) { Physics.PhysicsTab.BuildSection(_area); _reset[PhysicsPageAt] = Physics.PhysicsTab.Defaults; return; }
            Header("Physics");
            Note(() => OwnPlugin("com.sptcharacter.physics", "Character Physics", "on its PHYSICS tab"));
        }

        /// <summary>Reads the rows again twice a second while the tab is shown.</summary>
        sealed class Reread : MonoBehaviour
        {
            public Reread(System.IntPtr pointer) : base(pointer) { }

            float _next, _shown;
            int _errors, _step = -1;
            bool _down;
            /// <summary>The page this area is in Fem's frame; -1: the one CCC tab of an older Fem.</summary>
            internal int At = -1;

            // in Fem's frame a page's area is active only while that page is shown
            void OnEnable()
            {
                _shown = Time.unscaledTime;
                if (At < 0) return;
                _page = At;
                _worn = null;
                FacesPreview(ActiveBody());
            }

            void OnDisable()
            {
                if (At < 0 || _page != At) return;
                _page = -1;
                FacesPreview(ActiveBody());
            }

            // the test aid: the page's own scroll (the one holding the tab, not the face tiles' inside it) to its top (1) or end (0)
            void Scroll(float at)
            {
                var s = transform.parent != null ? transform.parent.GetComponentInParent<UnityEngine.UI.ScrollRect>() : null;
                if (s == null) return;
                s.verticalNormalizedPosition = at;
                if (at < 0.5f) CccPlugin.Log.LogInfo($"CCC tab: test aid scrolls {Pages[_page]} to its end ({s.content.rect.height:0} tall, {s.viewport.rect.height:0} shown)");
            }

            void Update()
            {
                float c = At < 0 && Cycle != null ? Cycle.Value : 0f;
                if (c > 0f)
                {
                    // the pages in turn, then THIS CHARACTER's switches alone: shown, Tracking here clicked off, Retarget here
                    // clicked off, both clicked back on
                    int step = Mathf.FloorToInt((Time.unscaledTime - _shown) / c) % (Pages.Length + 4);
                    if (step != _step)
                    {
                        _step = step;
                        _page = step < Pages.Length ? step : CharacterPage;
                        Show();
                        // the last steps hide THIS CHARACTER's rows above its switches, so a picture shows the switches
                        if (step >= Pages.Length) for (int i = 0; i < Mathf.Min(_switchesAt, _rows[CharacterPage].Count); i++) if (_rows[CharacterPage][i] != null) _rows[CharacterPage][i].SetActive(false);
                        CccPlugin.Log.LogInfo("CCC tab: test aid shows " + Pages[_page] + (step >= Pages.Length ? ", its switches only" : ""));
                        if (step == Pages.Length + 1) Click(_lookRow, "Tracking here");
                        if (step == Pages.Length + 2) Click(_rtRow, "Retarget here");
                        if (step == Pages.Length + 3) { Click(_lookRow, "Tracking here"); Click(_rtRow, "Retarget here"); }
                        Scroll(1f);
                        _down = false;
                    }
                    // the second half of each step shows the page scrolled to its end, so a picture shows the rows under the fold
                    if (!_down && (Time.unscaledTime - _shown) % c > c * 0.5f) { _down = true; Scroll(0f); }
                }
                RtTick();
                if (Time.unscaledTime < _next || _api == null) return;
                _next = Time.unscaledTime + 0.5f;
                try { _refresh.Invoke(null, new object[] { (RectTransform)transform }); }
                catch (Exception e) { CccPlugin.Log.LogWarning("CCC tab: " + (e.InnerException ?? e).Message); if (++_errors > 5) enabled = false; }
            }
        }
    }
}
