// Faces menu (0.2.0; 0.3.0 laid out as one question at a time): pick a moment (Relaxed, Aiming, ... Talking), then the
// expression this character makes in it and how strongly. The shown body plays the moment being edited, so every change
// shows at once. Choices are per character (face); strengths and the on / off switch are for every character.
// With Fem Reshape (0.5.2+, PageTabs ApiVersion 1) it is a FACES tab on the Reshape page, found by reflection only (no
// reference to Fem's DLL) and showing the page's body. Without it, the "Faces menu" key opens its own window, which shows
// the own player's and the menus' faces of the face picked in it.
// One row list (FaceMenu.Rows) is drawn by both: uGUI rows in Fem's tab, IMGUI in the window.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Unity.IL2CPP;
using EFT;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ComplicatedCharactersCore.Faces
{
    internal static class FaceMenu
    {
        public static readonly string[] States = { "idle", "aim", "fire", "reload", "run", "pain", "death", "talk" };
        const string FemGuid = "com.trappuss.femreshapeeverything";

        internal enum Kind { Note, Choice, Step, Buttons }

        internal sealed class Row
        {
            public Kind Kind;
            public string Name;
            public string Tip = "";
            public string Header;                     // a heading drawn above this row
            public bool Wide;                         // a choice of many: drawn without a notch per option
            public Func<string> Text;                 // Note
            public Func<string[]> Options;            // Choice
            public Func<int> Get;
            public Action<int> Set;
            public Func<float> GetF;                  // Step
            public Action<float> SetF;
            public float Min, Max, StepBy;
            public string Format = "0.00";            // Step, the value as shown (0.4.0)
            public string[] Labels;                   // Buttons
            public Action[] Actions;
            public BepInEx.Configuration.ConfigEntryBase Entry;  // the setting the row sets, if it is one (CCC 1.0.3: changed / reset in Fem's frame)
        }

        // ---- words the player reads ----

        /// <summary>What each state is called in the menu: the moment in a raid it is for.</summary>
        public static readonly string[] MomentNames = { "Relaxed", "Aiming", "Shooting", "Reloading", "Sprinting", "Hurt", "Dead", "Talking" };

        /// <summary>A character's name from its face's source ("cha100_10 (Ashley), RE Engine Head" -> "Ashley").</summary>
        public static string CharacterName(string face)
        {
            if (string.IsNullOrEmpty(face)) return "-";
            int o = face.IndexOf('('), c = o >= 0 ? face.IndexOf(')', o) : -1;
            if (c > o + 1) return face.Substring(o + 1, c - o - 1).Trim();
            int sp = face.IndexOfAny(new[] { ' ', ',' });
            var word = sp > 0 ? face.Substring(0, sp) : face;
            // CCC 0.4.8: a file name ("head_mp_valeria_iw9_sanjudas_LOD0.cast") as words ("Valeria Sanjudas")
            int dot = word.LastIndexOf('.');
            if (dot > 0) word = word.Substring(0, dot);
            var named = Words(word, "head", "lod0", "lod1", "lod2");
            return named.Length > 0 ? named : word;
        }

        /// <summary>The words of a source name, with the games' own codes left out (iw9, t10, mp, sp, facial, loop...):
        /// "iw9_mp_facial_fire_ads_1" -> "Fire ads 1". Empty when nothing is left.</summary>
        static string Words(string name, params string[] drop)
        {
            var kept = new List<string>();
            foreach (var w in name.Split(new[] { '_', ' ', '-' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string l = w.ToLowerInvariant();
                if (l == "mp" || l == "sp" || l == "facial" || l == "face" || l == "loop" || drop.Contains(l)) continue;
                if (l.Length >= 2 && l.Length <= 5 && char.IsLetter(l[0]) && l.Skip(l.TakeWhile(char.IsLetter).Count()).All(char.IsDigit)
                    && l.Any(char.IsDigit) && l.TakeWhile(char.IsLetter).Count() <= 3) continue;   // iw9, t10, s4, cod25, cha100
                kept.Add(l);
            }
            if (kept.Count == 0) return "";
            var t = string.Join(" ", kept);
            return char.ToUpperInvariant(t[0]) + t.Substring(1);
        }

        /// <summary>A clip's name as words: the face's own prefix, "_facial" and "_loop" dropped, underscores to spaces.</summary>
        public static string Pretty(string clip, FaceData d)
        {
            if (clip == null) return "-";
            string s = clip;
            string src = d?.Header?.source;
            int sp = src != null ? src.IndexOf(' ') : -1;
            string id = sp > 0 ? src.Substring(0, sp) : src;
            if (!string.IsNullOrEmpty(id) && s.StartsWith(id + "_", StringComparison.OrdinalIgnoreCase)) s = s.Substring(id.Length + 1);
            s = Words(s);
            if (s.Length == 0) return clip;
            return s.Length > 36 ? s.Substring(0, 33) + "..." : s;
        }

        /// <summary>What "Default" plays for a moment on this face, in words.</summary>
        const string NoneText = "None (own face, blinks only)";

        static string DefaultText(FaceRig r, string state)
        {
            var d = r.Data;
            var own = FaceChoices.Default(d, state);   // CCC 1.0.6
            if (own != null) return "Default (" + Pretty(own.Info.name, d) + ")";
            if (d.ByState.TryGetValue(state, out var l) && l.Count > 0)
                return l.Count == 1 ? "Default (" + Pretty(l[0].Info.name, d) + ")" : $"Default (mix of {l.Count})";
            return state == "idle" ? "Default (none)" : "Default (as Relaxed)";
        }

        // ---- what the menu edits ----

        /// <summary>The moment being edited, and shown on the body while the menu is open.</summary>
        public static string Editing = "idle";

        static void Edit(string state) { Editing = state; FacePreview.Set(state); }

        /// <summary>The faces the menu shows now: on the Reshape page's body, or the own window's face.</summary>
        static IEnumerable<FaceRig> Shown() => FaceRig.All.Where(r => r != null && r.Data != null && FacePreview.Shows(r));

        internal static FaceRig First() => Shown().FirstOrDefault();

        // for the expression tiles: tile 0 Default, 1 None, then the clips (as the Expression row's options)
        internal static int ChosenIndex(FaceRig r)
        {
            var name = r != null ? FaceChoices.Get(r.Face, Editing) : null;
            if (name == null) return 0;
            if (name == FaceChoices.None) return 1;
            int at = r.Data.Clips.FindIndex(c => c.Info.name == name);
            return at < 0 ? 0 : at + 2;
        }

        internal static void Choose(int i)
        {
            var r = First();
            if (r == null) return;
            FaceChoices.Set(r.Face, Editing, i == 1 ? FaceChoices.None : i < 2 || i - 2 >= r.Data.Clips.Count ? null : r.Data.Clips[i - 2].Info.name);
            FacePreview.Set(Editing);
        }

        internal static string DefaultLabel(FaceRig r) => DefaultText(r, Editing);

        /// <summary>The clip Default plays first in the moment being edited (idle's when the moment has none of its own).</summary>
        internal static FaceClip DefaultClip(FaceRig r)
        {
            var d = r.Data;
            var own = FaceChoices.Default(d, Editing);   // CCC 1.0.6
            if (own != null) return own;
            if (d.ByState.TryGetValue(Editing, out var l) && l.Count > 0) return l[0];
            if (Editing != "idle" && (FaceChoices.Default(d, "idle") ?? (d.ByState.TryGetValue("idle", out var i) && i.Count > 0 ? i[0] : null)) is FaceClip idle) return idle;
            return null;
        }

        /// <summary>The faces the own window can pick from: every face loaded now (own, menus, others).</summary>
        static string[] Faces() => FaceRig.All.Where(r => r != null && r.Data != null).Select(r => r.Face).Distinct().OrderBy(f => f).ToArray();

        // The menu, top to bottom: which character (own window only), what it is, the moment to edit, that moment's
        // expression and strength, two resets; then the switches for every character.
        public static List<Row> Rows(bool ownWindow)
        {
            var rows = new List<Row>();
            if (ownWindow)
                rows.Add(new Row
                {
                    Kind = Kind.Choice, Name = "Character", Header = "Character",
                    Tip = "Whose face to edit: any character with face animation loaded now.",
                    Options = () => { var f = Faces(); return f.Length > 0 ? f.Select(CharacterName).ToArray() : new[] { "None loaded" }; },
                    Get = () => Math.Max(0, Array.IndexOf(Faces(), FacePreview.Face)),
                    Set = i => { var f = Faces(); if (i >= 0 && i < f.Length) { FacePreview.Face = f[i]; FacePreview.Set(Editing); } },
                });
            rows.Add(new Row
            {
                Kind = Kind.Note, Name = "note", Header = ownWindow ? null : "This character",
                Text = () =>
                {
                    var r = First();
                    if (r == null) return ownWindow ? "This character is not on screen now." : "This character has no face animation.";
                    return ownWindow ? $"{CharacterName(r.Face)}: {r.Data.Clips.Count} expressions. Pick a moment, then the expression the face makes in it. The character shows it as you change it."
                                     : $"{CharacterName(r.Face)}: {r.Data.Clips.Count} expressions. Pick a moment, then click the face it makes in it.";
                },
            });
            rows.Add(new Row
            {
                Kind = Kind.Choice, Name = "Moment",
                Tip = "The moment to edit: Relaxed, Aiming, Shooting, Reloading, Sprinting, Hurt, Dead or Talking. While this page is open the character at left plays it.",
                Options = () => MomentNames,
                Get = () => Math.Max(0, Array.IndexOf(States, Editing)),
                Set = i => Edit(States[Mathf.Clamp(i, 0, States.Length - 1)]),
            });
            rows.Add(new Row
            {
                Kind = Kind.Choice, Name = "Expression", Wide = true,
                Tip = "The expression this character makes in this moment. Default: the one made for it. None: the model's own still face, blinks only. Saved for this character.",
                Options = () =>
                {
                    var r = First();
                    if (r == null) return new[] { "-" };
                    return new[] { DefaultText(r, Editing), NoneText }.Concat(r.Data.Clips.Select(c => Pretty(c.Info.name, r.Data))).ToArray();
                },
                Get = () => ChosenIndex(First()),
                Set = Choose,
            });
            rows.Add(new Row
            {
                Kind = Kind.Step, Name = "Moment strength", Min = 0f, Max = 1f, StepBy = 0.05f,
                Tip = "How strongly every character's face shows this moment's expression. 1: as animated. 0: no expression. Sprinting starts at 0.6.",
                GetF = () => FacesPlugin.StateStrength(Editing),
                // CCC 1.0.8: the strength is read every frame, so a step no longer restarts the preview's clip
                SetF = v => FacesPlugin.SetStateStrength(Editing, v),
            });
            rows.Add(new Row
            {
                Kind = Kind.Buttons, Name = "actions",
                Labels = new[] { "Reset moment", "Reset all", "None everywhere" },
                Actions = new Action[]
                {
                    () => { var r = First(); if (r != null) FaceChoices.Set(r.Face, Editing, null); FacePreview.Set(Editing); },
                    () => { var r = First(); if (r != null) FaceChoices.Clear(r.Face); FacePreview.Set(Editing); },
                    () => { var r = First(); if (r != null) foreach (var s in States) FaceChoices.Set(r.Face, s, FaceChoices.None); FacePreview.Set(Editing); },
                },
            });
            // its own row: a fourth button in the row above ran off the page
            rows.Add(new Row { Kind = Kind.Buttons, Name = "previews", Labels = new[] { "Reset previews" }, Actions = new Action[] { FaceTiles.ResetPictures } });
            rows.Add(new Row
            {
                Kind = Kind.Choice, Name = "Face animation", Header = "Every character",
                Tip = FacesPlugin.On.Description.Description,
                Options = () => new[] { "On", "Off" },
                Get = () => FacesPlugin.On.Value ? 0 : 1,
                Set = i => FacesPlugin.On.Value = i == 0,
                Entry = FacesPlugin.On,
            });
            rows.Add(new Row
            {
                Kind = Kind.Step, Name = "Overall strength", Min = 0f, Max = 1f, StepBy = 0.05f,
                Tip = FacesPlugin.Strength.Description.Description,
                GetF = () => FacesPlugin.Strength.Value, SetF = v => FacesPlugin.Strength.Value = v,
                Entry = FacesPlugin.Strength,
            });
            rows.Add(new Row
            {
                Kind = Kind.Choice, Name = "Calm under gear",
                Tip = FacesPlugin.CalmUnderEyewear.Description.Description,
                Options = () => new[] { "On", "Off" },
                Get = () => FacesPlugin.CalmUnderEyewear.Value ? 0 : 1,
                Set = i => FacesPlugin.CalmUnderEyewear.Value = i == 0,
                Entry = FacesPlugin.CalmUnderEyewear,
            });
            rows.Add(new Row
            {
                Kind = Kind.Choice, Name = "Blinking",
                Tip = FacesPlugin.Blinking.Description.Description,
                Options = () => FacesPlugin.BlinkModes,
                Get = () => Math.Max(0, Array.IndexOf(FacesPlugin.BlinkModes, FacesPlugin.Blinking.Value)),
                Set = i => FacesPlugin.Blinking.Value = FacesPlugin.BlinkModes[Mathf.Clamp(i, 0, FacesPlugin.BlinkModes.Length - 1)],
                Entry = FacesPlugin.Blinking,
            });
            rows.Add(new Row
            {
                Kind = Kind.Step, Name = "Average blink gap", Min = 1.5f, Max = 12f, StepBy = 0.5f, Format = "0.0",
                Tip = FacesPlugin.BlinkEvery.Description.Description,
                GetF = () => FacesPlugin.BlinkEvery.Value, SetF = v => FacesPlugin.BlinkEvery.Value = v,
                Entry = FacesPlugin.BlinkEvery,
            });
            return rows;
        }

        /// <summary>Fem's Default on the FACES page: the shown character's own expressions in every moment, and the settings for
        /// every character back to their defaults.</summary>
        internal static void ResetAll()
        {
            var r = First();
            if (r != null) FaceChoices.Clear(r.Face);
            FacesPlugin.ResetStateStrengths();
            FacesPlugin.On.Value = (bool)FacesPlugin.On.DefaultValue;
            FacesPlugin.Strength.Value = (float)FacesPlugin.Strength.DefaultValue;
            FacesPlugin.Blinking.Value = (string)FacesPlugin.Blinking.DefaultValue;
            FacesPlugin.BlinkEvery.Value = (float)FacesPlugin.BlinkEvery.DefaultValue;
            FacesPlugin.CalmUnderEyewear.Value = (bool)FacesPlugin.CalmUnderEyewear.DefaultValue;
            FacePreview.Set(Editing);
        }

        // ---- Fem Reshape's tab (soft dependency) ----

        public static void HookFem()
        {
            try
            {
                if (!IL2CPPChainloader.Instance.Plugins.TryGetValue(FemGuid, out var info) || info.Instance == null) { FacesPlugin.Log.LogInfo("Faces menu: Fem Reshape not loaded, own window (" + FacesPlugin.MenuKey.Value + ")"); return; }
                var t = info.Instance.GetType().Assembly.GetType("FemReshapeEverything.PageTabs", false);
                var ver = t?.GetField("ApiVersion", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
                if (t == null || !(ver is int v) || v != 1) { FacesPlugin.Log.LogInfo($"Faces menu: Fem Reshape {info.Metadata.Version} has no PageTabs ApiVersion 1 (found {ver ?? "none"}), own window"); return; }
                var reg = t.GetMethod("Register", new[] { typeof(string), typeof(string), typeof(Action<RectTransform>), typeof(Action<PlayerBody>), typeof(Action) });
                if (reg == null) { FacesPlugin.Log.LogWarning("Faces menu: PageTabs.Register not as expected, own window"); return; }
                reg.Invoke(null, new object[] { "codfaces", "FACES", (Action<RectTransform>)BuildTab, (Action<PlayerBody>)BodyChanged, (Action)Closed });
                InFem = true;
                _api = t;
                FacesPlugin.Log.LogInfo($"Faces menu: FACES tab added to Fem Reshape {info.Metadata.Version}'s page");
            }
            catch (Exception e) { FacesPlugin.Log.LogWarning("Faces menu: Fem Reshape tab not added, own window: " + e); }
        }

        public static bool InFem;

        internal static void BodyChanged(PlayerBody body)
        {
            if (body == null) { FacePreview.Stop(); return; }
            FacePreview.Root = body.transform;
            FacePreview.Set(Editing);   // the page's body plays the moment being edited while the tab is open
        }

        internal static void Closed() => FacePreview.Stop();

        /// <summary>The FACES page of the CCC tab: the same rows, made with Fem's row helpers (PageTabs type given by CCC).</summary>
        internal static void BuildSection(RectTransform area, Type pageTabs)
        {
            _api = pageTabs;
            InFem = true;
            if (!FemRows(area)) FacesPlugin.Log.LogWarning("Faces menu: Fem's row helpers not as expected, FACES page empty");
        }

        static Type _api;

        static void BuildTab(RectTransform area)
        {
            try { if (FemRows(area)) return; }
            catch (Exception e) { FacesPlugin.Log.LogWarning("Faces menu: Fem's row helpers failed, own rows: " + (e.InnerException ?? e).Message); for (int i = area.childCount - 1; i >= 0; i--) UnityEngine.Object.Destroy(area.GetChild(i).gameObject); }
            var font = FindFont(area);
            var view = area.gameObject.AddComponent<RowView>();
            foreach (var row in Rows(false))
            {
                if (row.Header != null)
                {
                    var hr = Box(area, "faces header " + row.Header, 36f);
                    var hle = hr.GetComponent<LayoutElement>(); hle.minWidth = hle.preferredWidth = 696f;
                    var ht = Label(hr, font, row.Header.ToUpperInvariant(), 0f, TextAlignmentOptions.BottomLeft);
                    var hrt = (RectTransform)ht.transform; hrt.anchorMin = Vector2.zero; hrt.anchorMax = Vector2.one; hrt.offsetMin = new Vector2(10, 0); hrt.offsetMax = Vector2.zero;
                    ht.fontStyle = FontStyles.Bold;
                }
                view.Add(UiRow(area, row, font), row);
            }
            FacesPlugin.Log.LogInfo("Faces menu: FACES tab built with its own rows");
        }

        /// <summary>The tab made of Fem's own row helpers (PageTabs Header / Note / Choice / Slider / Buttons / Refresh,
        /// Fem 0.5.2), so it looks like Fem's sections. False if this Fem has no helpers.</summary>
        static bool FemRows(RectTransform area)
        {
            if (_api == null) return false;
            var R = typeof(RectTransform);
            MethodInfo M(string name, params Type[] p) => _api.GetMethod(name, BindingFlags.Public | BindingFlags.Static, null, p, null);
            var header = M("Header", R, typeof(string));
            var note = M("Note", R, typeof(Func<string>));
            var choice = M("Choice", R, typeof(string), typeof(string), typeof(Func<string[]>), typeof(Func<int>), typeof(Action<int>));
            var slider = M("Slider", R, typeof(string), typeof(string), typeof(float), typeof(float), typeof(string), typeof(Func<float>), typeof(Action<float>));
            var buttons = M("Buttons", R, typeof(string[]), typeof(Action[]));
            var refresh = M("Refresh", R);
            if (header == null || note == null || choice == null || slider == null || buttons == null || refresh == null) return false;
            var wide = new List<RectTransform>();
            foreach (var row in Rows(false))
            {
                if (row.Header != null) header.Invoke(null, new object[] { area, row.Header });
                // CCC 0.4.8: the expressions are picked on their tiles (the face's own pictures); the list stays only when the
                // tiles cannot be made
                if (row.Name == "Expression")
                {
                    try { FaceTiles.Build(area, FindFont(area)); continue; }
                    catch (Exception e) { FacesPlugin.Log.LogWarning("Faces menu: expression tiles not made, list shown: " + e.Message); }
                }
                object made;
                switch (row.Kind)
                {
                    case Kind.Note: made = note.Invoke(null, new object[] { area, row.Text }); break;
                    case Kind.Buttons: made = buttons.Invoke(null, new object[] { area, row.Labels, row.Actions }); break;
                    case Kind.Choice: made = choice.Invoke(null, new object[] { area, row.Name, row.Tip, row.Options, row.Get, row.Set }); break;
                    default: made = slider.Invoke(null, new object[] { area, row.Name, row.Tip, row.Min, row.Max, row.Format, row.GetF, row.SetF }); break;
                }
                CccTab.Mark(made, row.Entry);
                if (made is RectTransform rt)
                {
                    rt.name = "faces row " + row.Name;
                    if (row.Wide) wide.Add(rt);
                }
            }
            // the shown clip and a newly shown body's expressions change by themselves: read the rows again while the tab
            // is shown. A choice of many (the expressions) keeps its bar plain: EFT's select row draws a notch per option.
            var view = area.gameObject.AddComponent<RowView>();
            view.Add(() => { refresh.Invoke(null, new object[] { area }); foreach (var w in wide) HideNotches(w); return null; }, null);
            view.Every = 0.5f;
            FacesPlugin.Log.LogInfo("Faces menu: FACES tab built with Fem's rows");
            return true;
        }

        static MemberInfo _notches;

        /// <summary>Hides the notches of EFT's select row (EFT.UI.SelectSlider._notches) on one of
        /// our rows; the bar stays.</summary>
        static void HideNotches(RectTransform row)
        {
            if (row == null) return;
            foreach (var c in row.GetComponentsInChildren<Component>(true))
            {
                if (c == null || c.GetType().Name != "SelectSlider") continue;
                if (_notches == null) _notches = Il2CppCompat.FieldOrProperty(c.GetType(), "_notches");
                if (!(Il2CppCompat.GetValue(_notches, c) is System.Collections.IEnumerable list)) continue;
                foreach (var item in list)
                {
                    var go = item is GameObject g ? g : (item as Component)?.gameObject;
                    if (go != null && go.activeSelf) go.SetActive(false);
                }
            }
        }

        static TMP_FontAsset FindFont(Transform near)
        {
            var canvas = near.GetComponentInParent<Canvas>();
            var t = canvas != null ? canvas.GetComponentsInChildren<TextMeshProUGUI>(true).FirstOrDefault(x => x.font != null) : null;
            return t != null ? t.font : TMP_Settings.defaultFontAsset;
        }

        // ---- uGUI rows (Fem's tab) ----

        static readonly Color Back = new Color(0f, 0f, 0f, 0.35f), ButtonBack = new Color(0.22f, 0.22f, 0.2f, 0.95f), Ink = new Color(0.9f, 0.89f, 0.84f, 1f);

        static RectTransform Box(Transform parent, string name, float height)
        {
            var go = Il2CppCompat.UiObject(name);
            go.transform.SetParent(parent, false);
            var le = go.AddComponent<LayoutElement>();
            le.minHeight = height; le.preferredHeight = height;
            return (RectTransform)go.transform;
        }

        static TextMeshProUGUI Label(Transform parent, TMP_FontAsset font, string text, float width, TextAlignmentOptions align)
        {
            var rt = Box(parent, "text", 30f);
            var le = rt.GetComponent<LayoutElement>();
            if (width > 0) { le.minWidth = width; le.preferredWidth = width; } else le.flexibleWidth = 1f;
            var t = rt.gameObject.AddComponent<TextMeshProUGUI>();
            if (font != null) t.font = font;
            t.fontSize = 18f; t.color = Ink; t.alignment = align; t.enableWordWrapping = false; t.overflowMode = TextOverflowModes.Ellipsis;
            t.text = text;
            return t;
        }

        static void Button(Transform parent, TMP_FontAsset font, string text, float width, Action act)
        {
            var rt = Box(parent, "button", 30f);
            var le = rt.GetComponent<LayoutElement>();
            if (width > 0) { le.minWidth = width; le.preferredWidth = width; } else le.flexibleWidth = 1f;
            var img = rt.gameObject.AddComponent<Image>();
            img.color = ButtonBack;
            var b = rt.gameObject.AddComponent<UnityEngine.UI.Button>();
            b.targetGraphic = img;
            b.onClick.AddListener(() => { try { act(); } catch (Exception e) { FacesPlugin.Log.LogWarning("Faces menu: " + e.Message); } });
            var t = Label(rt, font, text, 0f, TextAlignmentOptions.Center);
            var trt = (RectTransform)t.transform;
            trt.anchorMin = Vector2.zero; trt.anchorMax = Vector2.one; trt.offsetMin = trt.offsetMax = Vector2.zero;
            t.raycastTarget = false;
        }

        static Func<string> UiRow(RectTransform area, Row row, TMP_FontAsset font)
        {
            var rt = Box(area, "faces row " + row.Name, 34f);
            var rle = rt.GetComponent<LayoutElement>();
            rle.minWidth = rle.preferredWidth = 696f;   // as Fem's rows: the tab's layout lays a row without a width out zero wide
            rt.gameObject.AddComponent<Image>().color = Back;
            var h = rt.gameObject.AddComponent<HorizontalLayoutGroup>();
            h.childControlWidth = h.childControlHeight = true; h.childForceExpandWidth = h.childForceExpandHeight = false;
            h.spacing = 6f; h.padding = new RectOffset(10, 10, 2, 2); h.childAlignment = TextAnchor.MiddleLeft;
            switch (row.Kind)
            {
                case Kind.Note:
                {
                    var t = Label(rt, font, "", 0f, TextAlignmentOptions.MidlineLeft);
                    return () => t.text = row.Text();
                }
                case Kind.Buttons:
                    for (int i = 0; i < row.Labels.Length; i++) Button(rt, font, row.Labels[i], 0f, row.Actions[i]);
                    return null;
                case Kind.Choice:
                {
                    Label(rt, font, row.Name, 200f, TextAlignmentOptions.MidlineLeft);
                    Button(rt, font, "<", 34f, () => { var o = row.Options(); if (o.Length > 0) row.Set((row.Get() - 1 + o.Length) % o.Length); });
                    var v = Label(rt, font, "", 0f, TextAlignmentOptions.Center);
                    Button(rt, font, ">", 34f, () => { var o = row.Options(); if (o.Length > 0) row.Set((row.Get() + 1) % o.Length); });
                    return () => { var o = row.Options(); int i = row.Get(); return v.text = i >= 0 && i < o.Length ? o[i] : "-"; };
                }
                default:
                {
                    Label(rt, font, row.Name, 200f, TextAlignmentOptions.MidlineLeft);
                    Button(rt, font, "-", 34f, () => row.SetF(Mathf.Clamp(Mathf.Round((row.GetF() - row.StepBy) * 100f) / 100f, row.Min, row.Max)));
                    var v = Label(rt, font, "", 0f, TextAlignmentOptions.Center);
                    Button(rt, font, "+", 34f, () => row.SetF(Mathf.Clamp(Mathf.Round((row.GetF() + row.StepBy) * 100f) / 100f, row.Min, row.Max)));
                    return () => v.text = row.GetF().ToString(row.Format);
                }
            }
        }

        /// <summary>Keeps the tab's texts current (the shown state, clip lists of a newly shown body) while it is open.</summary>
        internal sealed class RowView : MonoBehaviour
        {
            public RowView(System.IntPtr pointer) : base(pointer) { }

            readonly List<Func<string>> _refresh = new List<Func<string>>();
            float _next;
            public float Every = 0.2f;
            public void Add(Func<string> refresh, Row row) { if (refresh != null) _refresh.Add(refresh); }

            void Update()
            {
                if (Time.unscaledTime < _next) return;
                _next = Time.unscaledTime + Every;
                foreach (var f in _refresh) { try { f(); } catch (Exception e) { FacesPlugin.Log.LogWarning("Faces menu row: " + e.Message); _next += 5f; } }
            }
        }

        // ---- own window (IMGUI), without Fem or by the key ----

        static bool _open;
        static Rect _win = new Rect(80, 80, 600, 330);
        static Vector2 _scroll;
        static List<Row> _rows;

        internal static bool IsOpen => _open;

        public static void Toggle()
        {
            _open = !_open;
            FacePreview.WindowOpen = _open;
            if (_open)
            {
                _rows = Rows(true);
                FacePreview.Root = null;
                if (FacePreview.Face == null) FacePreview.Face = Faces().FirstOrDefault();
                FacePreview.Set(Editing);
            }
            else FacePreview.Stop();
        }

        public static void OnGUI()
        {
            if (!_open || _rows == null) return;
            _win = GUILayout.Window(0x5ace, _win, (GUI.WindowFunction)Draw, "CCC Faces " + FacesPlugin.Version + " (" + FacesPlugin.MenuKey.Value + " closes)");
        }

        static void Draw(int id)
        {
            _scroll = GUILayout.BeginScrollView(_scroll);
            foreach (var row in _rows)
            {
                if (row.Header != null) { GUILayout.Space(6); GUILayout.Label("<b>" + row.Header.ToUpperInvariant() + "</b>"); }
                GUILayout.BeginHorizontal();
                switch (row.Kind)
                {
                    case Kind.Note: GUILayout.Label(row.Text()); break;
                    case Kind.Buttons:
                        for (int i = 0; i < row.Labels.Length; i++) if (GUILayout.Button(row.Labels[i])) row.Actions[i]();
                        break;
                    case Kind.Choice:
                    {
                        GUILayout.Label(row.Name, GUILayout.Width(130));
                        var o = row.Options(); int cur = row.Get();
                        if (GUILayout.Button("<", GUILayout.Width(28)) && o.Length > 0) row.Set((cur - 1 + o.Length) % o.Length);
                        GUILayout.Label(cur >= 0 && cur < o.Length ? o[cur] : "-", GUILayout.ExpandWidth(true));
                        if (GUILayout.Button(">", GUILayout.Width(28)) && o.Length > 0) row.Set((cur + 1) % o.Length);
                        break;
                    }
                    default:
                    {
                        GUILayout.Label(row.Name, GUILayout.Width(130));
                        float v = row.GetF();
                        float nv = GUILayout.HorizontalSlider(v, row.Min, row.Max, GUILayout.ExpandWidth(true));
                        GUILayout.Label(nv.ToString(row.Format), GUILayout.Width(40));
                        if (Mathf.Abs(nv - v) > 0.004f) row.SetF(Mathf.Round(nv * 100f) / 100f);
                        break;
                    }
                }
                GUILayout.EndHorizontal();
            }
            GUILayout.EndScrollView();
            GUI.DragWindow(new Rect(0, 0, 10000, 22));
        }
    }
}
