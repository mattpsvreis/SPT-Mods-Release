using Il2CppInterop.Runtime.InteropTypes.Arrays;
using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace FemReshapeEverything
{
    /// <summary>
    /// The RESHAPE page's frame: a sidebar of pages (with a search over every row), a page header with its views and RESET
    /// PAGE, sections that fold and count their changes, a help panel under the list, labelled footer buttons, and one row
    /// of words under the character for the pose, light, gear, compare and pause. It lays out the rows the page already
    /// makes; every setting, its config entry and what it does stay as they were.
    /// </summary>
    internal sealed partial class ReshapePage
    {
        internal readonly Dictionary<IntPtr, PageTabs.RowState> _pluginRows = new Dictionary<IntPtr, PageTabs.RowState>();

        private static readonly Color CLabel = Hex(0xc5c4b3), CHeader = Hex(0xc8d3c4), CBright = Hex(0xe7e5d4), CDim = Hex(0x7d7d72),
            CFaint = Hex(0x4b4c47), CGold = Hex(0xd9bf59), COff = Hex(0x8c5a4f), CSel = Hex(0xcadbe1), CInk = Hex(0x141718);
        private const float SideWidth = 236f, HeadHeight = 92f, HelpOpen = 108f, NavHeight = 38f, SectionHeight = 40f;
        private const string FemGroup = "FEM RESHAPE EVERYTHING", CccGroup = "COMPLICATED CHARACTERS CORE";

        // The advanced rows of each of Fem's pages, by the start of the row's name: in EVERYDAY they fold under "Show N more".
        // A changed row always shows. Other mods' pages add theirs through PageTabs.Advanced.
        private static readonly Dictionary<string, string[]> Advanced = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["BODY"] = new[] { "Mix in body model", "Mix amount", "Unlocked", "Back", "Belly", "Calves", "Upper arms", "Forearms", "Wrists and hands", "Neck",
                "Bust kept inside", "Clothing looseness", "Clothing bridges", "Clothing hangs" },
            ["GEAR"] = new[] { "How closely", "Room over the bust", "Bust pressed by armor", "Bust pressed by a rig", "Waist, hips under", "Body gap", "Body softness",
                "Body furthest", "Gear gap", "Gear softness", "Gear furthest", "Head gap", "Head softness", "Head furthest", "Head goes under", "Head gear furthest" },
            ["JIGGLE"] = new[] { "Bounce speed", "Damping", "Max movement", "Arms push", "Distance" },
            ["PER ITEM"] = new[] { "Bust lift", "Bust spacing", "Bust projection", "Kept inside", "Gear room" },
            ["FIKA"] = new[] { "Back", "Calves", "Upper arms", "Forearms", "Wrists", "Neck", "Shoulders", "Belly", "Bust lift", "Bust spacing", "Bust projection",
                "Butt lift", "Butt projection" },
        };

        private enum View { Everyday, All, Changed }

        private sealed class Fold
        {
            public Section Section;
            public string Title;
            public RectTransform Header;
            public TMP_Text Chevron, Count;
            public FrameButton Reset;
            public readonly List<RectTransform> Rows = new List<RectTransform>();
            public RectTransform More;
            public TMP_Text MoreText;
            public bool Closed, MoreOpen;
        }

        private sealed class NavItem
        {
            public Section Section;
            public RectTransform Rt;
            public Image Back;
            public TMP_Text Label, Badge;
            public Image BadgeBack;
            public bool Hover;
        }

        // Which config entry each row sets (SUMMARY's copies included), so a row knows when it is changed.
        private readonly Dictionary<RectTransform, ConfigEntryBase> _rowEntry = new Dictionary<RectTransform, ConfigEntryBase>();
        // Every row made with one of the game's settings controls (a setting, with or without a config entry).
        private readonly HashSet<RectTransform> _controlRows = new HashSet<RectTransform>();
        private readonly List<Fold> _groups = new List<Fold>();
        private readonly List<NavItem> _nav = new List<NavItem>();
        private View _view = View.Everyday;
        // The view last picked; a page where it does nothing shows another without forgetting it.
        private View _chosen = View.Everyday;
        private RectTransform _menu, _side, _results, _help, _pin, _dock;
        private TMP_Text _crumb, _title, _changedText, _helpTitle, _helpHint, _helpBody, _helpIdle, _pinTitle, _pinCount, _pinChevron;
        private readonly TMP_Text[] _viewWords = new TMP_Text[3];
        private FrameButton _resetPage, _undoWord, _redoWord, _lockWord, _controlsWord;
        private TMP_InputField _find;
        private readonly List<(RectTransform Rt, TMP_Text Name, TMP_Text Path)> _resultRows = new List<(RectTransform, TMP_Text, TMP_Text)>();
        private List<(Section Section, RectTransform Row, string Name, string Tip)> _hits = new List<(Section, RectTransform, string, string)>();
        private int _hit;
        private RectTransform _helpRow;
        private bool _helpPinned;
        private Fold _pinGroup;
        private CanvasGroup _dockGroup;
        private float _dockUntil, _dockWidth;
        private readonly Dictionary<RectTransform, (FrameButton Button, Func<IEnumerable<string>> Words)> _dockWords = new Dictionary<RectTransform, (FrameButton, Func<IEnumerable<string>>)>();
        private TMP_Text _poseWord, _lightWord, _gearWord, _randomWord, _compareWord, _pauseWord;
        private RectTransform _startBlock;
        private readonly List<(Image Back, TMP_Text Label, Func<bool> On)> _startCards = new List<(Image, TMP_Text, Func<bool>)>();

        private static string Spaced(string name) =>
            name.Length == 0 ? name : name[0] + System.Text.RegularExpressions.Regex.Replace(name.Substring(1), "([A-Z])", m => " " + m.Value.ToLowerInvariant());

        private static Color Hex(int rgb, float alpha = 1f) =>
            new Color(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, alpha);

        // ---- making it ----

        /// <summary>
        /// Lays the page out anew once its rows are made: the old tab row, search box, Default, Light and quick switches give
        /// way to the sidebar, page header and footer.
        /// </summary>
        private void BuildFrame(RectTransform right, RectTransform panel, RectTransform tabRow, RectTransform under)
        {
            _menu = right;
            right.anchorMin = new Vector2(0.352f, 82f / 1080f);
            right.anchorMax = new Vector2(0.987f, 1f);
            right.offsetMin = Vector2.zero;
            right.offsetMax = new Vector2(0f, -44f);
            tabRow.gameObject.SetActive(false);
            foreach (Transform child in right)
            {
                if (child.name == "Search" || child.name == "Search label")
                {
                    child.gameObject.SetActive(false);
                }
            }
            panel.offsetMax = Vector2.zero;
            var scrollRt = (RectTransform)_scroll.transform;
            // The list stops above the help panel at its tallest, so no row ever sits under it, on every page.
            scrollRt.offsetMin = new Vector2(SideWidth + 10f, HelpOpen + 2f);
            scrollRt.offsetMax = new Vector2(-20f, -HeadHeight);

            // The old buttons under the list stay (their handlers and states are read), out of sight.
            foreach (var old in new[] { _default, _light, _undo, _redo, _lock }.Concat(_quick.Select(q => q.Button)))
            {
                if (old != null)
                {
                    Conceal(old.gameObject);
                }
            }
            foreach (var old in _oldFoot)
            {
                old.gameObject.SetActive(false);
            }

            BuildSide(panel);
            BuildHead(panel);
            BuildHelpPanel(panel);
            BuildPin(scrollRt);
            BuildFooter(right);
            FillLeft(right);
            BuildDock(under);
            BuildStart();
            foreach (var section in _sections)
            {
                IndexGroups(section);
            }
            RowTip.Panel = OnRowTip;
            _root.AddComponent<FrameTicker>().Act = FrameTick;
            string counts = string.Join(", ", _sections.Where(Folds).Select(s => $"{s.Name} {CountRows(s, true)}/{CountRows(s, false)}"));
            Plugin.Log.LogInfo($"Reshape page frame: {_nav.Count} pages, {_groups.Count} sections; EVERYDAY/ALL: {counts}");
        }

        private TextMeshProUGUI NewText(Transform parent, string name, float size, Color color, TextAlignmentOptions align, FontStyles style = FontStyles.Normal)
        {
            var rt = NewRect(name, parent);
            var tmp = rt.gameObject.AddComponent<TextMeshProUGUI>();
            tmp.font = _labelStyle.font;
            tmp.fontSize = size;
            tmp.color = color;
            tmp.alignment = align;
            tmp.fontStyle = style;
            tmp.enableWordWrapping = false;
            tmp.overflowMode = TextOverflowModes.Ellipsis;
            // Too long for its box: it shrinks (to 70 %) before anything is cut off.
            tmp.enableAutoSizing = true;
            tmp.fontSizeMax = size;
            tmp.fontSizeMin = Mathf.Max(8f, size * 0.7f);
            tmp.raycastTarget = false;
            return tmp;
        }

        /// <summary>Out of sight and out of reach, still laid out (the page measures some of them).</summary>
        private static void Conceal(GameObject go)
        {
            var group = go.GetComponent<CanvasGroup>() ?? go.AddComponent<CanvasGroup>();
            group.alpha = 0f;
            group.blocksRaycasts = false;
            group.interactable = false;
            // A button sets its own group's alpha when it is greyed or not: drawn at no size as well.
            go.transform.localScale = Vector3.zero;
        }

        private static Image Fill(RectTransform rt, Color color, bool raycast = false)
        {
            var image = rt.gameObject.AddComponent<Image>();
            image.color = color;
            image.raycastTarget = raycast;
            return image;
        }

        private static RectTransform Place(RectTransform rt, Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot, Vector2 position, Vector2 size)
        {
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.pivot = pivot;
            rt.anchoredPosition = position;
            rt.sizeDelta = size;
            return rt;
        }

        /// <summary>A plain word button: its word, a faint box, lit while the pointer is on it, greyed when it does nothing.</summary>
        private FrameButton WordButton(Transform parent, string name, string word, Action click, float size = 15.3f)
        {
            var rt = NewRect(name, parent);
            var back = Fill(rt, new Color(1f, 1f, 1f, 0.06f), true);
            var label = NewText(rt, "Label", size, CBright, TextAlignmentOptions.Center);
            Stretch(label.rectTransform);
            var button = rt.gameObject.AddComponent<FrameButton>();
            button.Back = back;
            button.Label = label;
            button.Click = _ => Try(click);
            button.Set(word);
            return button;
        }

        // ---- sidebar ----

        private void BuildSide(RectTransform panel)
        {
            _side = Place(NewRect("Pages", panel), Vector2.zero, new Vector2(0f, 1f), new Vector2(0f, 0.5f), Vector2.zero, new Vector2(SideWidth, 0f));
            var line = Place(NewRect("Line", _side), new Vector2(1f, 0f), Vector2.one, new Vector2(1f, 0.5f), Vector2.zero, new Vector2(1f, 0f));
            Fill(line, new Color(1f, 1f, 1f, 0.08f));

            var box = Place(NewRect("Find", _side), new Vector2(0f, 1f), Vector2.one, new Vector2(0.5f, 1f), new Vector2(0f, -14f), new Vector2(-28f, 36f));
            _find = MakeInput(_prefabs, box);
            var hint = NewText(box, "Hint", 15.3f, CDim, TextAlignmentOptions.MidlineLeft);
            Stretch(hint.rectTransform);
            hint.rectTransform.offsetMin = new Vector2(12f, 0f);
            hint.text = "Search settings";
            _find.placeholder = hint;
            var boxBack = Fill(box, new Color(1f, 1f, 1f, 0.05f));
            boxBack.raycastTarget = false;
            _find.onValueChanged.AddListener(text => Try(() => Find(text)));
            _find.onSubmit.AddListener(_ => Try(() => Pick(_hit)));

            float y = -64f;
            string group = null;
            foreach (var section in _sections)
            {
                string g = GroupOf(section);
                if (g != group)
                {
                    group = g;
                    var head = NewText(_side, "Group " + g, 12f, CDim, TextAlignmentOptions.BottomLeft, FontStyles.Bold | FontStyles.UpperCase);
                    // A long name (COMPLICATED CHARACTERS CORE) is spaced closer, so it fits whole.
                    head.characterSpacing = g.Length > 20 ? 1.5f : 7f;
                    Place(head.rectTransform, new Vector2(0f, 1f), Vector2.one, new Vector2(0f, 1f), new Vector2(20f, y - 6f), new Vector2(-32f, 22f));
                    head.text = g;
                    y -= 34f;
                }
                var item = new NavItem { Section = section };
                item.Rt = Place(NewRect("Page " + section.Name, _side), new Vector2(0f, 1f), Vector2.one, new Vector2(0f, 1f), new Vector2(0f, y), new Vector2(-1f, NavHeight));
                item.Back = Fill(item.Rt, Color.clear, true);
                item.Label = NewText(item.Rt, "Label", 17.3f, CLabel, TextAlignmentOptions.MidlineLeft, FontStyles.UpperCase);
                Stretch(item.Label.rectTransform);
                item.Label.rectTransform.offsetMin = new Vector2(20f, 0f);
                item.Label.rectTransform.offsetMax = new Vector2(-50f, 0f);
                item.Label.text = section.Name;
                var badge = Place(NewRect("Badge", item.Rt), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-14f, 0f), new Vector2(30f, 20f));
                item.BadgeBack = Fill(badge, CGold, true);
                item.Badge = NewText(badge, "Count", 13.3f, Hex(0x17150b), TextAlignmentOptions.Center, FontStyles.Bold);
                Stretch(item.Badge.rectTransform);
                var click = item.Rt.gameObject.AddComponent<FrameButton>();
                click.Click = data => Try(() => OpenPage(section, null));
                click.Hover = on => { item.Hover = on; UpdateNav(); };
                var badgeClick = badge.gameObject.AddComponent<FrameButton>();
                badgeClick.Click = data => Try(() => OpenPage(section, ChangedOn(section) > 0 ? View.Changed : (View?)null));
                _nav.Add(item);
                y -= NavHeight + 2f;
            }
        }

        private string GroupOf(Section section)
        {
            var entry = section.Owner;
            if (entry == null)
            {
                return FemGroup;
            }
            if (entry.Id == OutfitBrowser.TabId)
            {
                return FemGroup;
            }
            if (!string.IsNullOrEmpty(entry.Group))
            {
                return entry.Group.ToUpperInvariant();
            }
            // CCC's one tab from before it had its own pages.
            return entry.Label == "CCC" ? CccGroup : "OTHER MODS";
        }

        /// <summary>Opens a page (and the view asked for), as a click on its sidebar entry.</summary>
        private void OpenPage(Section section, View? view)
        {
            CloseResults();
            if (view != null)
            {
                _view = _chosen = view.Value;
            }
            if (_section != section)
            {
                ShowSection(_tabs[_sections.IndexOf(section)]);
            }
            else
            {
                ApplyView(section);
                UpdateFrame();
            }
        }

        private void UpdateNav()
        {
            foreach (var item in _nav)
            {
                bool on = item.Section == _section;
                item.Back.color = on ? CSel : item.Hover ? new Color(1f, 1f, 1f, 0.05f) : Color.clear;
                item.Label.color = on ? CInk : item.Hover ? Color.white : CLabel;
                item.Label.fontStyle = on ? FontStyles.UpperCase | FontStyles.Bold : FontStyles.UpperCase;
                int changed = ChangedOn(item.Section);
                bool off = changed == 0 && PageOff(item.Section);
                item.BadgeBack.gameObject.SetActive(changed > 0 || off);
                item.Badge.text = changed > 0 ? changed.ToString() : "OFF";
                item.BadgeBack.color = changed > 0 ? CGold : Color.clear;
                item.Badge.color = changed > 0 ? Hex(0x17150b) : on ? Hex(0x5a2c22) : COff;
                item.Badge.fontStyle = changed > 0 ? FontStyles.Bold : FontStyles.Normal;
                var size = ((RectTransform)item.BadgeBack.transform).sizeDelta;
                ((RectTransform)item.BadgeBack.transform).sizeDelta = new Vector2(Mathf.Max(24f, item.Badge.GetPreferredValues(item.Badge.text).x + 12f), size.y);
            }
        }

        /// <summary>A page whose system is off: its sidebar entry says OFF (its settings are kept).</summary>
        private static bool PageOff(Section section)
        {
            if (section.Owner != null)
            {
                return PageTabs.IsOff(section.Owner.Id);
            }
            switch (section.Name)
            {
                case "BODY": return !Plugin.Reshape.Value || !Plugin.ReshapeBody.Value;
                case "GEAR": return !Plugin.Reshape.Value || !Plugin.ReshapeGear.Value;
                case "JIGGLE": return !Plugin.Jiggle.Value;
                default: return false;
            }
        }

        // ---- search ----

        private void Find(string text)
        {
            text = (text ?? "").Trim();
            _hit = 0;
            if (text.Length == 0)
            {
                CloseResults();
                return;
            }
            bool Has(string s) => s.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
            _hits = _searchRows.Where(r => Has(r.Name)).Concat(_searchRows.Where(r => !Has(r.Name) && Has(r.Tip)))
                .GroupBy(r => r.Row).Select(g => g.First()).Take(9).ToList();
            ShowResults(text);
        }

        private void ShowResults(string text)
        {
            if (_results == null)
            {
                _results = Place(NewRect("Results", _menu), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(14f, -54f), new Vector2(600f, 0f));
                Fill(_results, Hex(0x050708, 0.98f), true);
                var edge = _results.gameObject.AddComponent<Outline>();
                edge.effectColor = Hex(0x3d4446);
            }
            _results.gameObject.SetActive(true);
            _results.SetAsLastSibling();
            while (_resultRows.Count < Math.Max(1, _hits.Count))
            {
                int at = _resultRows.Count;
                var rt = Place(NewRect("Result", _results), new Vector2(0f, 1f), Vector2.one, new Vector2(0.5f, 1f), new Vector2(0f, -at * 54f), new Vector2(0f, 54f));
                var back = Fill(rt, Color.clear, true);
                var name = NewText(rt, "Name", 17.3f, CBright, TextAlignmentOptions.TopLeft);
                Place(name.rectTransform, new Vector2(0f, 1f), Vector2.one, new Vector2(0f, 1f), new Vector2(14f, -7f), new Vector2(-28f, 24f));
                var path = NewText(rt, "Path", 13.3f, CDim, TextAlignmentOptions.TopLeft, FontStyles.UpperCase);
                Place(path.rectTransform, new Vector2(0f, 1f), Vector2.one, new Vector2(0f, 1f), new Vector2(14f, -31f), new Vector2(-28f, 18f));
                var click = rt.gameObject.AddComponent<FrameButton>();
                click.Click = _ => Try(() => Pick(at));
                click.Hover = on => { if (on) { _hit = at; MarkHit(); } };
                click.Back = back;
                _resultRows.Add((rt, name, path));
            }
            for (int i = 0; i < _resultRows.Count; i++)
            {
                var row = _resultRows[i];
                bool shown = i < Math.Max(1, _hits.Count);
                row.Rt.gameObject.SetActive(shown);
                if (!shown)
                {
                    continue;
                }
                if (_hits.Count == 0)
                {
                    row.Name.text = "No setting matches \"" + text + "\"";
                    row.Name.color = CDim;
                    row.Path.text = "";
                    continue;
                }
                var hit = _hits[i];
                row.Name.color = CBright;
                row.Name.text = Mark(hit.Name, text);
                row.Path.text = PathOf(hit.Section, hit.Row);
            }
            _results.sizeDelta = new Vector2(600f, Math.Max(1, _hits.Count) * 54f);
            MarkHit();
        }

        private static string Mark(string name, string text)
        {
            int at = name.IndexOf(text, StringComparison.OrdinalIgnoreCase);
            return at < 0 ? name : name.Substring(0, at) + "<color=#d9bf59>" + name.Substring(at, text.Length) + "</color>" + name.Substring(at + text.Length);
        }

        private void MarkHit()
        {
            for (int i = 0; i < _resultRows.Count; i++)
            {
                var back = _resultRows[i].Rt.GetComponent<Image>();
                back.color = i == _hit && _hits.Count > 0 ? new Color(1f, 1f, 1f, 0.07f) : Color.clear;
            }
        }

        private void CloseResults()
        {
            if (_results != null)
            {
                _results.gameObject.SetActive(false);
            }
        }

        /// <summary>Opens a found row's page and section, shows it whatever the view, and flashes it.</summary>
        private void Pick(int index)
        {
            if (index < 0 || index >= _hits.Count)
            {
                return;
            }
            var hit = _hits[index];
            CloseResults();
            // The box empties once a setting is picked, ready for the next search.
            _find.SetTextWithoutNotify("");
            if (_section != hit.Section)
            {
                ShowSection(_tabs[_sections.IndexOf(hit.Section)], false);
            }
            var group = _groups.FirstOrDefault(g => g.Section == hit.Section && g.Rows.Contains(hit.Row));
            if (group != null)
            {
                group.Closed = false;
                if (!RowShown(group, hit.Row))
                {
                    if (_view == View.Changed)
                    {
                        _view = View.All;
                    }
                    group.MoreOpen = true;
                }
            }
            ApplyView(hit.Section);
            UpdateFrame();
            LayoutRebuilder.ForceRebuildLayoutImmediate(_scroll.content);
            Canvas.ForceUpdateCanvases();
            _focus.Focus(hit.Row, LabelRoom);
            Plugin.Log.LogInfo($"Reshape page: search went to {PathOf(hit.Section, hit.Row)} › {hit.Name}");
        }

        private string PathOf(Section section, RectTransform row)
        {
            var group = _groups.FirstOrDefault(g => g.Section == section && g.Rows.Contains(row));
            string page = section.Name;
            return group != null && group.Title != null ? page + "  ›  " + group.Title : page;
        }

        // ---- page header ----

        private void BuildHead(RectTransform panel)
        {
            var head = Place(NewRect("Page header", panel), new Vector2(0f, 1f), Vector2.one, new Vector2(0f, 1f), new Vector2(SideWidth, 0f), new Vector2(-SideWidth, HeadHeight));
            _crumb = NewText(head, "Fold", 12.7f, CDim, TextAlignmentOptions.BottomLeft, FontStyles.Bold | FontStyles.UpperCase);
            _crumb.characterSpacing = 14f;
            Place(_crumb.rectTransform, new Vector2(0f, 1f), new Vector2(0.6f, 1f), new Vector2(0f, 1f), new Vector2(30f, -12f), new Vector2(0f, 16f));
            _title = NewText(head, "Title", 30f, CHeader, TextAlignmentOptions.BottomLeft, FontStyles.Bold | FontStyles.UpperCase);
            Place(_title.rectTransform, new Vector2(0f, 1f), new Vector2(0.6f, 1f), new Vector2(0f, 1f), new Vector2(30f, -28f), new Vector2(0f, 32f));

            _resetPage = WordButton(head, "Reset page", "↺  RESET PAGE", ResetSection);
            Place((RectTransform)_resetPage.transform, Vector2.one, Vector2.one, Vector2.one, new Vector2(-30f, -24f), new Vector2(150f, 34f));
            _changedText = NewText(head, "Changed", 15.3f, CGold, TextAlignmentOptions.MidlineRight);
            Place(_changedText.rectTransform, Vector2.one, Vector2.one, Vector2.one, new Vector2(-196f, -24f), new Vector2(220f, 34f));

            // The views, with what each shows on this page.
            float x = 30f;
            for (int i = 0; i < 3; i++)
            {
                var view = (View)i;
                var word = NewText(head, "View " + view, 14.7f, CLabel, TextAlignmentOptions.MidlineLeft, FontStyles.UpperCase);
                word.raycastTarget = true;
                Place(word.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(x, -62f), new Vector2(150f, 24f));
                var click = word.gameObject.AddComponent<FrameButton>();
                click.Click = _ => Try(() => SetView(view));
                _viewWords[i] = word;
                x += 160f;
            }
            var line = Place(NewRect("Line", head), Vector2.zero, new Vector2(1f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 0f), new Vector2(-60f, 1f));
            Fill(line, new Color(1f, 1f, 1f, 0.08f));
        }

        private void SetView(View view)
        {
            if (_section == null)
            {
                return;
            }
            _chosen = view;
            if (!ViewWorks(_section, view))
            {
                Plugin.Log.LogInfo($"Reshape page: {_section.Name} has nothing for the {view.ToString().ToUpperInvariant()} view; kept for the next page");
                return;
            }
            _view = view;
            ApplyView(_section);
            UpdateFrame();
            LayoutRebuilder.ForceRebuildLayoutImmediate(_scroll.content);
            _scroll.verticalNormalizedPosition = 1f;
            Plugin.Log.LogInfo($"Reshape page: {_section.Name} in the {view.ToString().ToUpperInvariant()} view");
        }

        /// <summary>The view by its number (0 EVERYDAY, 1 ALL, 2 CHANGED), for the page tests.</summary>
        private void ViewByNumber(int view) => SetView((View)view);

        /// <summary>EVERYDAY and ALL only differ on pages with advanced rows; elsewhere they are greyed.</summary>
        private bool ViewWorks(Section section, View view) =>
            !Folds(section) || (view == View.Changed ? ChangedOn(section) > 0 : CountRows(section, true) != CountRows(section, false));

        /// <summary>Called whenever the shown page, its values or the view change: the header, sidebar and section heads.</summary>
        private void UpdateFrame()
        {
            if (_title == null || _section == null)
            {
                return;
            }
            _crumb.text = GroupOf(_section);
            _title.text = _section.Name;
            int changed = ChangedOn(_section);
            _changedText.text = changed > 0 ? (changed == 1 ? "1 changed" : changed + " changed") : "No changes";
            _changedText.color = changed > 0 ? CGold : CDim;
            _resetPage.SetEnabled(!Plugin.PageLocked.Value && DefaultDoes(_section));
            bool folds = Folds(_section);
            int everyday = CountRows(_section, true), all = CountRows(_section, false);
            var names = new[] { $"EVERYDAY {everyday}", $"ALL {all}", $"CHANGED {changed}" };
            for (int i = 0; i < 3; i++)
            {
                var view = (View)i;
                bool works = folds && ViewWorks(_section, view);
                var word = _viewWords[i];
                word.gameObject.SetActive(folds);
                word.text = (_view == view ? "<u>" : "") + names[i] + (_view == view ? "</u>" : "");
                word.color = !works ? CFaint : _view == view ? (view == View.Changed && changed > 0 ? CGold : Color.white) : CLabel;
                word.fontStyle = _view == view ? FontStyles.UpperCase | FontStyles.Bold : FontStyles.UpperCase;
            }
            foreach (var group in _groups.Where(g => g.Section == _section))
            {
                UpdateGroupHead(group);
            }
            UpdateNav();
            UpdateFooter();
            UpdateStart();
        }

        // ---- sections ----

        /// <summary>Whether the frame folds and filters this page's rows: Fem's own pages, and other mods' pages made for the frame.</summary>
        private static bool Folds(Section section) => section.Owner == null || !string.IsNullOrEmpty(section.Owner.Group);

        /// <summary>Splits a page's rows into sections at its headers; each header folds its rows and counts them.</summary>
        private void IndexGroups(Section section)
        {
            if (!Folds(section))
            {
                return;
            }
            var headers = new HashSet<Transform>(section.Headers.Select(h => h.transform));
            Fold group = null;
            foreach (Transform child in section.Root.transform)
            {
                var rt = (RectTransform)child;
                var element = child.GetComponent<LayoutElement>();
                if (element != null && element.ignoreLayout)
                {
                    continue;
                }
                if (headers.Contains(child))
                {
                    group = new Fold { Section = section, Title = child.name, Header = rt };
                    DecorateHeader(group);
                    _groups.Add(group);
                    continue;
                }
                if (group == null)
                {
                    group = new Fold { Section = section };
                    _groups.Add(group);
                }
                group.Rows.Add(rt);
            }
            foreach (var g in _groups.Where(g => g.Section == section))
            {
                PairSwitches(section, g);
            }
            foreach (var g in _groups.Where(g => g.Section == section && g.Rows.Count > 0))
            {
                var more = NewRect("Show more", section.Root.transform);
                var element = more.gameObject.AddComponent<LayoutElement>();
                element.preferredHeight = 30f;
                element.preferredWidth = 696f;
                section.Headers.Add(element);
                more.SetSiblingIndex(TopOf(g.Rows[g.Rows.Count - 1]).GetSiblingIndex() + 1);
                g.More = more;
                g.MoreText = NewText(more, "Label", 14.7f, CBright, TextAlignmentOptions.MidlineLeft, FontStyles.UpperCase);
                g.MoreText.raycastTarget = true;
                Stretch(g.MoreText.rectTransform);
                g.MoreText.rectTransform.offsetMin = new Vector2(-LabelRoom + 20f, 0f);
                var click = g.MoreText.gameObject.AddComponent<FrameButton>();
                var captured = g;
                click.Click = _ => Try(() =>
                {
                    captured.MoreOpen = !captured.MoreOpen;
                    ApplyView(captured.Section);
                    UpdateFrame();
                });
                click.Label = g.MoreText;
            }
            ApplyView(section);
        }

        // Neighbouring switches, two to a line: each pair's line, shown while either switch is.
        private readonly List<RectTransform> _pairs = new List<RectTransform>();

        private static Transform TopOf(RectTransform row) => row.parent != null && row.parent.name == "Switches" ? row.parent : row;

        private bool IsSwitch(RectTransform row) =>
            _prefabs != null && _prefabs._togglePrefab != null && row.GetComponent(_prefabs._togglePrefab.GetType()) != null;

        /// <summary>
        /// Puts a section's neighbouring switches side by side, two to a line in the order they were: the first column from
        /// where the labels start, the second from the middle of the row.
        /// </summary>
        private void PairSwitches(Section section, Fold group)
        {
            // Where each column's boxes end: the first at the labels' column, the second halfway along the row.
            const float First = -LabelRoom + 40f, Second = (696f - LabelRoom + 40f) * 0.5f + 20f;
            bool paired = false;
            for (int i = 0; i < group.Rows.Count; i++)
            {
                var a = group.Rows[i];
                var b = i + 1 < group.Rows.Count ? group.Rows[i + 1] : null;
                bool loose = IsSwitch(a) && a.parent == section.Root.transform;
                bool pair = loose && b != null && IsSwitch(b) && b.parent == section.Root.transform;
                // A switch left over after a pair takes the first column too, so the boxes stay in line.
                if (!pair && !(loose && paired))
                {
                    continue;
                }
                paired = true;
                // The game's switch is a box at a fixed share of its row with the name after it; its own layout element
                // leaves the width unset (-1), so the rows keep the size they were made at.
                float width = a.rect.width > 1f ? a.rect.width : 800f, height = a.rect.height > 1f ? a.rect.height : 34f;
                var box = a.Find("Background") as RectTransform;
                float boxAt = (box != null ? box.anchorMin.x : 0.45f) * width;
                var line = NewRect("Switches", section.Root.transform);
                line.SetSiblingIndex(a.GetSiblingIndex());
                var element = line.gameObject.AddComponent<LayoutElement>();
                element.preferredWidth = 696f;
                element.preferredHeight = height;
                int n = 0;
                foreach (var row in pair ? new[] { a, b } : new[] { a })
                {
                    bool left = n++ == 0;
                    float x = (left ? First : Second) - boxAt;
                    row.SetParent(line, false);
                    row.anchorMin = row.anchorMax = new Vector2(0f, 1f);
                    row.pivot = new Vector2(0f, 1f);
                    row.sizeDelta = new Vector2(width, height);
                    row.anchoredPosition = new Vector2(x, 0f);
                    // Each row keeps its full width, so the second's empty start lies over the first's box: each takes
                    // clicks only on its own side of the line, which ends before the second box (the box sits 10 to 30 before its point).
                    var side = row.gameObject.GetComponent<ColumnClicks>() ?? row.gameObject.AddComponent<ColumnClicks>();
                    float split = Second - 40f - x;
                    side.From = left ? float.NegativeInfinity : split;
                    side.To = left ? split : float.PositiveInfinity;
                }
                _pairs.Add(line);
                if (pair)
                {
                    i++;
                }
            }
        }

        /// <summary>
        /// A row of buttons too long for the page (CCC's FACES "None everywhere") starts at the labels' column instead,
        /// and runs on to a second line if it still does not fit.
        /// </summary>
        private static void FitButtons(RectTransform row)
        {
            // The page shows about this much of a row past the labels' column.
            const float Start = -LabelRoom + 40f, End = 600f;
            var buttons = row.Cast<Transform>().OfType<RectTransform>().Where(b => b.gameObject.activeSelf).ToList();
            if (buttons.Count == 0 || buttons.Max(b => b.anchoredPosition.x + b.sizeDelta.x) <= End)
            {
                return;
            }
            float x = Start, y = 0f, height = Mathf.Max(48f, buttons.Max(b => b.sizeDelta.y) + 8f);
            foreach (var button in buttons)
            {
                float width = button.sizeDelta.x;
                if (x > Start && x + width > End)
                {
                    x = Start;
                    y -= height;
                }
                button.anchoredPosition = new Vector2(x, y);
                x += width + ButtonGap;
            }
            var element = row.GetComponent<LayoutElement>();
            if (element != null && y < 0f)
            {
                // The lines below the first hang down from the row's middle, where the first sits.
                element.preferredHeight = height - y;
                foreach (var button in buttons)
                {
                    button.anchoredPosition += new Vector2(0f, -y * 0.5f);
                }
            }
            Plugin.Log.LogInfo($"Reshape page: {buttons.Count} buttons fitted from the labels' column on {1 - Mathf.RoundToInt(y / height)} line(s)");
        }

        private void DecorateHeader(Fold group)
        {
            var header = group.Header;
            Fill(header, Color.clear, true);
            var label = header.Find("Label") as RectTransform;
            if (label != null)
            {
                label.offsetMin = new Vector2(-LabelRoom + 44f, 0f);
            }
            group.Chevron = NewText(header, "Fold", 16f, Hex(0x9aa19c), TextAlignmentOptions.BottomLeft);
            Place(group.Chevron.rectTransform, Vector2.zero, new Vector2(0f, 1f), Vector2.zero, new Vector2(-LabelRoom + 20f, 2f), new Vector2(20f, 0f));
            group.Count = NewText(header, "Count", 14f, CDim, TextAlignmentOptions.BottomRight);
            Place(group.Count.rectTransform, new Vector2(1f, 0f), Vector2.one, new Vector2(1f, 0f), new Vector2(-84f, 2f), new Vector2(220f, 0f));
            group.Reset = WordButton(header, "Reset", "RESET", () => ResetGroup(group), 14f);
            Place((RectTransform)group.Reset.transform, new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(0f, 0f), new Vector2(72f, 26f));
            var click = header.gameObject.AddComponent<FrameButton>();
            click.Click = _ => Try(() =>
            {
                group.Closed = !group.Closed;
                ApplyView(group.Section);
                UpdateFrame();
            });
        }

        private void UpdateGroupHead(Fold group)
        {
            if (group.Header == null)
            {
                return;
            }
            int changed = group.Rows.Count(r => Changed(r));
            int settings = group.Rows.Count(IsSetting);
            group.Chevron.text = group.Closed ? "▸" : "▾";
            group.Count.text = changed > 0 ? changed + " changed" : settings == 0 ? "" : settings == 1 ? "1 setting" : settings + " settings";
            group.Count.color = changed > 0 ? CGold : CDim;
            group.Reset.gameObject.SetActive(changed > 0);
            group.Reset.SetEnabled(!Plugin.PageLocked.Value);
            if (group.MoreText != null)
            {
                int folded = group.Rows.Count(r => IsAdvanced(group.Section, r) && !Changed(r));
                group.MoreText.text = group.MoreOpen ? "▴  Show fewer" : $"▾  Show {folded} more";
            }
        }

        private bool IsSetting(RectTransform row) =>
            _rowEntry.ContainsKey(row) || _controlRows.Contains(row) || PageTabs.RowStateOf(row) != null;

        private bool Changed(RectTransform row)
        {
            if (_rowEntry.TryGetValue(row, out var entry))
            {
                return !Same(entry.BoxedValue, entry.DefaultValue);
            }
            var state = PageTabs.RowStateOf(row);
            if (state?.Changed == null)
            {
                return false;
            }
            try
            {
                return state.Changed();
            }
            catch
            {
                return false;
            }
        }

        private static bool Same(object a, object b)
        {
            if (a is float fa && b is float fb)
            {
                return Mathf.Abs(fa - fb) < 1e-4f;
            }
            return Equals(a, b);
        }

        private bool IsAdvanced(Section section, RectTransform row)
        {
            if (!IsSetting(row))
            {
                return false;
            }
            string[] list = section.Owner != null ? PageTabs.AdvancedOf(section.Owner.Id) : Advanced.TryGetValue(section.Name, out var own) ? own : null;
            return list != null && list.Any(p => row.name.StartsWith(p, StringComparison.OrdinalIgnoreCase));
        }

        private bool RowShown(Fold group, RectTransform row)
        {
            if (group.Closed)
            {
                return false;
            }
            switch (_view)
            {
                case View.Changed:
                    return Changed(row);
                case View.Everyday:
                    return group.MoreOpen || !IsAdvanced(group.Section, row) || Changed(row);
                default:
                    return true;
            }
        }

        /// <summary>Shows and hides a page's rows for its folded sections and the view.</summary>
        private void ApplyView(Section section)
        {
            if (!Folds(section))
            {
                return;
            }
            foreach (var group in _groups.Where(g => g.Section == section))
            {
                int shown = 0;
                foreach (var row in group.Rows)
                {
                    bool on = RowShown(group, row);
                    if (row.gameObject.activeSelf != on)
                    {
                        row.gameObject.SetActive(on);
                    }
                    shown += on ? 1 : 0;
                }
                foreach (var line in _pairs)
                {
                    if (line != null && line.parent == section.Root.transform)
                    {
                        bool any = false;
                        foreach (Transform row in line)
                        {
                            any |= row.gameObject.activeSelf;
                        }
                        line.gameObject.SetActive(any);
                    }
                }
                if (group.Header != null)
                {
                    // In CHANGED, a section with nothing changed is left out.
                    group.Header.gameObject.SetActive(_view != View.Changed || shown > 0);
                }
                if (group.More != null)
                {
                    bool any = group.Rows.Any(r => IsAdvanced(section, r) && !Changed(r));
                    group.More.gameObject.SetActive(!group.Closed && _view == View.Everyday && any);
                }
                UpdateGroupHead(group);
            }
        }

        /// <summary>The settings a page shows in EVERYDAY (true) or ALL (false), each once.</summary>
        private int CountRows(Section section, bool everyday)
        {
            var seen = new HashSet<object>();
            int count = 0;
            foreach (var group in _groups.Where(g => g.Section == section))
            {
                foreach (var row in group.Rows.Where(IsSetting))
                {
                    if (!seen.Add(_rowEntry.TryGetValue(row, out var entry) ? (object)entry : row))
                    {
                        continue;
                    }
                    if (!everyday || !IsAdvanced(section, row) || Changed(row))
                    {
                        count++;
                    }
                }
            }
            if (!Folds(section))
            {
                return section.Entries.Count;
            }
            return count;
        }

        /// <summary>A page's changed settings, each once.</summary>
        private int ChangedOn(Section section)
        {
            var seen = new HashSet<object>();
            int count = 0;
            foreach (var entry in section.Entries)
            {
                if (seen.Add(entry) && !Same(entry.BoxedValue, entry.DefaultValue))
                {
                    count++;
                }
            }
            // Rows with no config entry that say when they are changed (PER ITEM's, other mods' pages).
            foreach (var group in _groups.Where(g => g.Section == section))
            {
                foreach (var row in group.Rows)
                {
                    if (!_rowEntry.ContainsKey(row) && PageTabs.RowStateOf(row) != null && seen.Add(row) && Changed(row))
                    {
                        count++;
                    }
                }
            }
            return count;
        }

        private void ResetGroup(Fold group)
        {
            if (Plugin.PageLocked.Value)
            {
                return;
            }
            Plugin.Log.LogInfo($"Reshape page: RESET on {group.Section.Name} › {group.Title}");
            var entries = group.Rows.Where(r => _rowEntry.ContainsKey(r)).Select(r => _rowEntry[r]).Distinct()
                .OrderBy(e => e == Plugin.BodyPreset ? 1 : 0).ToList();
            foreach (var entry in entries)
            {
                entry.BoxedValue = entry.DefaultValue;
            }
            foreach (var row in group.Rows)
            {
                var state = PageTabs.RowStateOf(row);
                if (state?.Reset != null && Changed(row))
                {
                    Try(state.Reset);
                }
            }
            Record(null);
            Refresh();
        }

        // ---- the section head that stays at the top of the list ----

        private void BuildPin(RectTransform scrollRt)
        {
            _pin = Place(NewRect("Pinned section", scrollRt), new Vector2(0f, 1f), Vector2.one, new Vector2(0.5f, 1f), Vector2.zero, new Vector2(0f, SectionHeight));
            Fill(_pin, Hex(0x070a0b, 0.98f), true);
            var line = Place(NewRect("Line", _pin), Vector2.zero, new Vector2(1f, 0f), new Vector2(0.5f, 0f), Vector2.zero, new Vector2(0f, 1f));
            Fill(line, new Color(1f, 1f, 1f, 0.2f));
            float left = 20f;
            _pinChevron = NewText(_pin, "Fold", 16f, Hex(0x9aa19c), TextAlignmentOptions.MidlineLeft);
            Place(_pinChevron.rectTransform, Vector2.zero, new Vector2(0f, 1f), Vector2.zero, new Vector2(left, 0f), new Vector2(20f, 0f));
            _pinTitle = NewText(_pin, "Title", _labelStyle.fontSize + 4f, _labelStyle.color, TextAlignmentOptions.MidlineLeft, FontStyles.Bold | FontStyles.UpperCase);
            Place(_pinTitle.rectTransform, Vector2.zero, new Vector2(0.7f, 1f), Vector2.zero, new Vector2(left + 24f, 0f), Vector2.zero);
            _pinCount = NewText(_pin, "Count", 14f, CDim, TextAlignmentOptions.MidlineRight);
            Place(_pinCount.rectTransform, new Vector2(1f, 0f), Vector2.one, new Vector2(1f, 0f), new Vector2(-12f, 0f), new Vector2(240f, 0f));
            var click = _pin.gameObject.AddComponent<FrameButton>();
            click.Click = _ => Try(() =>
            {
                if (_pinGroup == null)
                {
                    return;
                }
                // Folds the section and brings its head back into view.
                _pinGroup.Closed = true;
                var header = _pinGroup.Header;
                ApplyView(_pinGroup.Section);
                UpdateFrame();
                LayoutRebuilder.ForceRebuildLayoutImmediate(_scroll.content);
                _focus.Focus(header, LabelRoom);
            });
            _pin.gameObject.SetActive(false);
        }

        private readonly Il2CppStructArray<Vector3> _corners = new Il2CppStructArray<Vector3>(4);

        private void UpdatePin()
        {
            Fold found = null;
            if (_section != null && Folds(_section))
            {
                var view = _scroll.viewport != null ? _scroll.viewport : (RectTransform)_scroll.transform;
                view.GetWorldCorners(_corners);
                float top = _corners[1].y;
                foreach (var group in _groups)
                {
                    if (group.Section != _section || group.Header == null || !group.Header.gameObject.activeInHierarchy || group.Closed)
                    {
                        continue;
                    }
                    group.Header.GetWorldCorners(_corners);
                    if (_corners[1].y <= top + 0.5f)
                    {
                        continue;
                    }
                    // Its head is above the top of the list: pinned while its last shown row is still in view.
                    var last = group.More != null && group.More.gameObject.activeSelf ? group.More : group.Rows.LastOrDefault(r => r.gameObject.activeSelf);
                    if (last == null)
                    {
                        continue;
                    }
                    last.GetWorldCorners(_corners);
                    if (_corners[0].y < top)
                    {
                        found = group;
                    }
                }
            }
            _pinGroup = found;
            _pin.gameObject.SetActive(found != null);
            if (found != null)
            {
                _pinTitle.text = found.Title;
                _pinChevron.text = "▾";
                _pinCount.text = found.Count.text;
                _pinCount.color = found.Count.color;
            }
        }

        // ---- help panel ----

        private void BuildHelpPanel(RectTransform panel)
        {
            _help = Place(NewRect("Help", panel), Vector2.zero, new Vector2(1f, 0f), Vector2.zero, new Vector2(SideWidth, 0f), new Vector2(-SideWidth, HelpOpen));
            Fill(_help, Hex(0x080b0c, 0.98f));
            var line = Place(NewRect("Line", _help), new Vector2(0f, 1f), Vector2.one, new Vector2(0.5f, 1f), Vector2.zero, new Vector2(0f, 1f));
            Fill(line, new Color(1f, 1f, 1f, 0.1f));
            _helpIdle = NewText(_help, "Idle", 14.7f, CDim, TextAlignmentOptions.MidlineLeft);
            Place(_helpIdle.rectTransform, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(-60f, 0f));
            _helpIdle.text = "<b><color=#7d7d72>HELP</color></b>    Point at any setting to read what it does here. Gold numbers count changed settings; search finds any setting.";
            _helpTitle = NewText(_help, "Title", 15.3f, CHeader, TextAlignmentOptions.TopLeft, FontStyles.Bold | FontStyles.UpperCase);
            _helpTitle.characterSpacing = 6f;
            _helpTitle.enableWordWrapping = false;
            _helpTitle.overflowMode = TextOverflowModes.Ellipsis;
            Place(_helpTitle.rectTransform, new Vector2(0f, 1f), new Vector2(0.55f, 1f), new Vector2(0f, 1f), new Vector2(30f, -11f), new Vector2(-30f, 20f));
            _helpHint = NewText(_help, "Hint", 14.7f, CDim, TextAlignmentOptions.TopRight);
            _helpHint.enableWordWrapping = false;
            _helpHint.overflowMode = TextOverflowModes.Ellipsis;
            Place(_helpHint.rectTransform, new Vector2(0.55f, 1f), Vector2.one, new Vector2(1f, 1f), new Vector2(-30f, -12f), new Vector2(-30f, 20f));
            _helpBody = NewText(_help, "Text", 16.7f, CLabel, TextAlignmentOptions.TopLeft);
            _helpBody.enableWordWrapping = true;
            _helpBody.overflowMode = TextOverflowModes.Ellipsis;
            _helpBody.maxVisibleLines = 3;
            Place(_helpBody.rectTransform, new Vector2(0f, 1f), Vector2.one, new Vector2(0f, 1f), new Vector2(30f, -36f), new Vector2(-60f, 66f));
            ShowHelp(null, null);
        }

        /// <summary>RowTip's question: a row in the list tells its help to the panel instead of a tooltip.</summary>
        private bool OnRowTip(RowTip tip)
        {
            if (!_shown || _scroll == null || tip == null || !tip.transform.IsChildOf(_scroll.content))
            {
                return false;
            }
            var row = (RectTransform)tip.transform;
            if (_helpPinned)
            {
                return true;
            }
            ShowHelp(row, tip.Text);
            return true;
        }

        private void ShowHelp(RectTransform row, string text)
        {
            _helpRow = row;
            bool open = row != null || _helpPinned;
            // One height whatever it shows: the list ends above it, so pointing at a row never covers the rows below.
            _help.sizeDelta = new Vector2(_help.sizeDelta.x, HelpOpen);
            _help.SetAsLastSibling();
            _helpIdle.gameObject.SetActive(!open);
            foreach (var part in new[] { _helpTitle, _helpHint, _helpBody })
            {
                part.gameObject.SetActive(open);
            }
            if (!open)
            {
                return;
            }
            if (_helpPinned)
            {
                _helpTitle.text = TitleWithPath("On the character", "? CONTROLS: click again to close");
                _helpHint.text = "";
                LayTitleLine();
                _helpBody.maxVisibleLines = 4;
                _helpBody.text = "Drag a body part: shape it (Shift: fine steps)    Click a body part: find its slider\n" +
                    "Right-drag, or drag off the body: turn    Scroll: zoom    Double-click: reset the view";
                return;
            }
            _helpBody.maxVisibleLines = 3;
            string body = text ?? "", hint = "";
            int split = body.IndexOf("<alpha=#99>", StringComparison.Ordinal);
            if (split >= 0)
            {
                hint = body.Substring(split + "<alpha=#99>".Length).Trim();
                body = body.Substring(0, split).TrimEnd('\n', ' ');
            }
            var section = _sections.FirstOrDefault(s => row.IsChildOf(s.Root.transform));
            _helpTitle.text = TitleWithPath(row.name, section != null ? PathOf(section, row) : "");
            _helpHint.text = hint;
            LayTitleLine();
            _helpBody.text = body.Length > 0 ? body : "No more to say about this one.";
        }

        /// <summary>
        /// Splits the help's top line between the title (with its place in the menu) and the hint on the right, with a clear
        /// gap between them: the hint takes what it needs up to half the line, the title the rest, cut short with "…".
        /// </summary>
        private void LayTitleLine()
        {
            float inner = _help.rect.width - 60f;
            if (inner <= 100f)
            {
                return;
            }
            float hintWidth = string.IsNullOrEmpty(_helpHint.text) ? 0f
                : Mathf.Min(_helpHint.GetPreferredValues(_helpHint.text, inner, 20f).x + 4f, inner * 0.5f);
            float gap = hintWidth > 0f ? 36f : 0f;
            Place(_helpTitle.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(30f, -11f), new Vector2(inner - hintWidth - gap, 20f));
            Place(_helpHint.rectTransform, Vector2.one, Vector2.one, Vector2.one, new Vector2(-30f, -12f), new Vector2(hintWidth, 20f));
        }

        /// <summary>The help panel's name with its place in the menu after it, smaller and dimmed, on one line.</summary>
        private static string TitleWithPath(string name, string path) =>
            string.IsNullOrEmpty(path) ? name
                : $"{name}<space=1.2em><color=#{ColorUtility.ToHtmlStringRGB(CDim)}><size=88%>{path}</size></color>";

        // ---- footer ----

        private void BuildFooter(RectTransform right)
        {
            // Slim and close under the page, clear of the game's notification badges along the bottom bar.
            float x = 0f;
            FrameButton Add(string name, string word, Action click, float width, bool fromRight)
            {
                var button = WordButton(right, name, word, click);
                var rt = (RectTransform)button.transform;
                var corner = fromRight ? new Vector2(1f, 0f) : Vector2.zero;
                Place(rt, corner, corner, fromRight ? Vector2.one : new Vector2(0f, 1f), new Vector2(fromRight ? -x : x, -2f), new Vector2(width, 26f));
                x += width + 8f;
                return button;
            }
            _undoWord = Add("Undo word", "↶  UNDO", Undo, 110f, false);
            _redoWord = Add("Redo word", "↷  REDO", Redo, 110f, false);
            x += 14f;
            _lockWord = Add("Lock word", "LOCK", ToggleLock, 120f, false);
            x = 0f;
            Add("Settings word", "MOD SETTINGS", OpenSettings, 160f, true);
            _controlsWord = Add("Controls word", "?  CONTROLS", () =>
            {
                _helpPinned = !_helpPinned;
                ShowHelp(null, null);
                UpdateFooter();
            }, 150f, true);
        }

        private void UpdateFooter()
        {
            if (_undoWord == null)
            {
                return;
            }
            bool open = !Plugin.PageLocked.Value;
            _undoWord.SetEnabled(open && _at > 0);
            _redoWord.SetEnabled(open && _at < _history.Count - 1);
            _lockWord.Set(Plugin.PageLocked.Value ? "LOCKED" : "LOCK");
            _lockWord.Lit = Plugin.PageLocked.Value;
            _controlsWord.Lit = _helpPinned;
        }

        /// <summary>
        /// The character fills the whole area left of the sidebar, from the screen's edge, as high as the sidebar: the game's
        /// window keeps its own size and a dark box behind the character otherwise. The view is drawn at the new size
        /// (PreviewLook follows the picture's size on the screen).
        /// </summary>
        private void FillLeft(RectTransform right)
        {
            var window = (RectTransform)_window.transform;
            var layout = _window.GetComponent<VerticalLayoutGroup>();
            if (layout != null)
            {
                layout.enabled = false;
            }
            window.anchorMin = new Vector2(0f, right.anchorMin.y);
            window.anchorMax = new Vector2(right.anchorMin.x, right.anchorMax.y);
            window.pivot = new Vector2(0.5f, 0.5f);
            window.offsetMin = Vector2.zero;
            window.offsetMax = new Vector2(0f, right.offsetMax.y);
            var panel = window.Find("CharacterPanel") as RectTransform;
            if (panel != null)
            {
                Stretch(panel);
                foreach (var name in new[] { "BottomBarTile", "PlayerModelBackground" })
                {
                    var part = panel.Find(name);
                    if (part != null)
                    {
                        part.gameObject.SetActive(false);
                    }
                }
            }
            Plugin.Log.LogInfo($"Reshape page: the character fills the left area ({window.rect.width:0}x{window.rect.height:0})");
        }

        // ---- words under the character ----

        private void BuildDock(RectTransform under)
        {
            // The old controls stay laid out (their places are measured), out of sight and out of reach.
            var hide = under.gameObject.AddComponent<CanvasGroup>();
            hide.alpha = 0f;
            hide.blocksRaycasts = false;
            hide.interactable = false;

            _dock = Place(NewRect("Words", _window.transform), new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 16f), new Vector2(0f, 30f));
            _dockGroup = _dock.gameObject.AddComponent<CanvasGroup>();

            TMP_Text Word(string name, Action<PointerEventData> click, string tip, Func<IEnumerable<string>> words)
            {
                // Each word in its own place, as wide as its longest word, so a longer pose or light never moves the others.
                // Plain text with no box: only the word lights on hover. The clear fill is just where the click lands.
                var box = NewRect(name, _dock);
                Fill(box, Color.clear, true);
                var word = NewText(box, "Label", 14.5f, CLabel, TextAlignmentOptions.Center, FontStyles.UpperCase);
                Stretch(word.rectTransform);
                word.enableAutoSizing = false;
                word.overflowMode = TextOverflowModes.Overflow;
                word.characterSpacing = 4f;
                Shade(word);
                var button = box.gameObject.AddComponent<FrameButton>();
                button.Click = data => Try(() =>
                {
                    click(data);
                    UpdateDock();
                });
                button.Bare = true;
                button.Label = word;
                if (tip != null)
                {
                    box.gameObject.AddComponent<RowTip>().Text = tip;
                }
                _dockWords[box] = (button, words);
                return word;
            }
            _poseWord = Word("Pose", data =>
            {
                var names = _preview.PoseNames();
                if (names.Length > 0)
                {
                    int step = data.button == PointerEventData.InputButton.Right ? -1 : 1;
                    _preview.SetPose((_preview.Pose + step + names.Length) % names.Length);
                }
            }, "Pose: click for the next, right-click for the last", () => _preview.PoseNames().DefaultIfEmpty("Pose"));
            _lightWord = Word("Light", data =>
                StepLight(data.button == PointerEventData.InputButton.Right ? -1 : data.button == PointerEventData.InputButton.Middle ? 0 : 1),
                "Light on the character: click for the next, right-click for the last, middle-click for the default", () => PreviewLook.Presets);
            _gearWord = Word("Gear", _ => ToggleGear(), null, () => new[] { ShowWord, HideWord });
            _randomWord = Word("Random", _ => ShowRandomGear(), "A new set of random gear on the character each click", () => new[] { RandomWord });
            _compareWord = Word("Compare", _ =>
            {
                Reshaper.SetShowMade(Reshaper.ShowMade == null ? _preview.Body : null);
                UpdateButtons();
            }, "Show the character as made, to compare; click again for the reshaped body", () => new[] { "Compare", "As made" });
            _pauseWord = Word("Pause", _ =>
            {
                _preview.SetPaused(!_preview.Paused);
                UpdateButtons();
            }, null, () => new[] { "Pause", "Resume" });
            UpdateDock();
        }

        private void UpdateDock()
        {
            if (_poseWord == null)
            {
                return;
            }
            var names = _preview.PoseNames();
            _poseWord.text = names.Length > 0 && _preview.Pose >= 0 && _preview.Pose < names.Length ? names[_preview.Pose] : "Pose";
            _lightWord.text = PreviewLook.Current;
            bool look = (_lookParts != null && _previewing && !_randomShown) || _chosenGear;
            _gearWord.text = (_previewing && !look) || _preview.GearHidden ? ShowWord : HideWord;
            _randomWord.transform.parent.gameObject.SetActive(!InRaid);
            _randomWord.text = RandomWord;
            DockLit(_compareWord, Reshaper.ShowMade != null);
            _compareWord.text = Reshaper.ShowMade != null ? "As made" : "Compare";
            DockLit(_pauseWord, _preview.Paused);
            _pauseWord.text = _preview.Paused ? "Resume" : "Pause";
            LayoutDock();
        }

        /// <summary>A soft dark shadow under a word, so it still reads over her arms in a low pose (prone).</summary>
        private static void Shade(TMP_Text word)
        {
            try
            {
                var mat = word.fontMaterial;
                mat.EnableKeyword("UNDERLAY_ON");
                mat.SetColor("_UnderlayColor", new Color(0f, 0f, 0f, 0.85f));
                mat.SetFloat("_UnderlayOffsetX", 0.6f);
                mat.SetFloat("_UnderlayOffsetY", -0.6f);
                mat.SetFloat("_UnderlayDilate", 0.4f);
                mat.SetFloat("_UnderlaySoftness", 0.5f);
                word.UpdateMeshPadding();
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Reshape page: no shadow under {word.name}: {ex.Message}");
            }
        }

        private void DockLit(TMP_Text word, bool on)
        {
            var button = word.transform.parent.GetComponent<FrameButton>();
            if (button != null && button.Lit != on)
            {
                button.Lit = on;
            }
        }

        /// <summary>The words centred under the character, each in a box of fixed width; those that do not fit on one line run on to a second.</summary>
        private void LayoutDock()
        {
            if (_dock == null)
            {
                return;
            }
            _dockWidth = _dock.rect.width;
            float room = _dockWidth > 200f ? _dockWidth - 40f : 600f;
            const float gap = 10f, line = 30f, step = 36f;
            var lines = new List<List<(RectTransform Rt, float Width)>>();
            var now = new List<(RectTransform, float)>();
            float used = 0f;
            foreach (Transform child in _dock)
            {
                var rt = child as RectTransform;
                if (rt == null || !child.gameObject.activeSelf || !_dockWords.TryGetValue(rt, out var entry))
                {
                    continue;
                }
                var label = entry.Button.Label;
                float widest = 0f;
                foreach (var w in entry.Words())
                {
                    widest = Mathf.Max(widest, label.GetPreferredValues(w ?? "").x);
                }
                float width = Mathf.Min(room, widest + 28f);
                if (now.Count > 0 && used + gap + width > room)
                {
                    lines.Add(now);
                    now = new List<(RectTransform, float)>();
                    used = 0f;
                }
                used += (now.Count > 0 ? gap : 0f) + width;
                now.Add((rt, width));
            }
            if (now.Count > 0)
            {
                lines.Add(now);
            }
            for (int i = 0; i < lines.Count; i++)
            {
                float total = lines[i].Sum(w => w.Width) + gap * (lines[i].Count - 1);
                float x = -total * 0.5f, y = (lines.Count - 1 - i) * step;
                foreach (var (rt, width) in lines[i])
                {
                    Place(rt, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), Vector2.zero, new Vector2(x, y), new Vector2(width, line));
                    x += width + gap;
                }
            }
            _dock.sizeDelta = new Vector2(0f, Mathf.Max(1, lines.Count) * step - (step - line));
        }

        // ---- START FROM, on SUMMARY ----

        private void BuildStart()
        {
            var summary = _sections.FirstOrDefault(s => s.Name == "SUMMARY" && s.Owner == null);
            if (summary == null)
            {
                return;
            }
            Header(summary, "Start from");
            var head = (RectTransform)summary.Root.transform.GetChild(summary.Root.transform.childCount - 1);
            head.SetAsFirstSibling();
            _startBlock = NewRect("Start cards", summary.Root.transform);
            var element = _startBlock.gameObject.AddComponent<LayoutElement>();
            element.preferredWidth = 696f;
            _startBlock.SetSiblingIndex(1);
            // The cards from where the labels start to the row's right end, however wide the list is.
            var cards = NewRect("Cards", _startBlock);
            Stretch(cards);
            cards.offsetMin = new Vector2(-LabelRoom + 20f, 0f);

            var presets = Enum.GetValues(typeof(Plugin.Preset)).Cast<Plugin.Preset>().Where(p => p.ToString() != "Custom").ToArray();
            var systems = new List<(string Label, string Sub, Action Apply, Func<bool> On, string Tip)>
            {
                ("Vanilla look", "Everything off: the game as it ships.", VanillaLook, VanillaOn,
                    "Turns off Body reshape, Gear reshape, Jiggle" + (CccSupport.HasSwitches ? " and all of CCC" : "") + ". Their settings are kept. One undo step."),
            };
            if (CccSupport.HasSwitches)
            {
                systems.Add(("Performance", "CCC skips bots, Fika players and off-screen characters.", PerformanceLook, PerformanceOn,
                    "CCC's systems run on you and menu characters only, and on nobody the camera can't see. One undo step."));
            }
            float y = 0f;
            var label = NewText(cards, "Body preset", 12f, CDim, TextAlignmentOptions.BottomLeft, FontStyles.Bold | FontStyles.UpperCase);
            Place(label.rectTransform, new Vector2(0f, 1f), Vector2.one, new Vector2(0f, 1f), new Vector2(0f, y - 6f), new Vector2(0f, 18f));
            label.text = "Body preset";
            y -= 28f;
            for (int i = 0; i < presets.Length; i++)
            {
                var preset = presets[i];
                AddCard(cards, i, presets.Length, y, 44f, Spaced(preset.ToString()), null, () => StartPreset(preset),
                    () => Plugin.Reshape.Value && Plugin.ReshapeBody.Value && Plugin.BodyPreset.Value == preset,
                    $"Sets Preset to {Spaced(preset.ToString())}, which sets every body slider at once, and turns Body reshape on. Fine-tune on BODY afterwards; one undo step.");
            }
            y -= 56f;
            label = NewText(cards, "Systems", 12f, CDim, TextAlignmentOptions.BottomLeft, FontStyles.Bold | FontStyles.UpperCase);
            Place(label.rectTransform, new Vector2(0f, 1f), Vector2.one, new Vector2(0f, 1f), new Vector2(0f, y - 6f), new Vector2(0f, 18f));
            label.text = "Systems";
            y -= 28f;
            for (int i = 0; i < systems.Count; i++)
            {
                var s = systems[i];
                AddCard(cards, i, 2, y, 60f, s.Label, s.Sub, s.Apply, s.On, s.Tip);
            }
            y -= 72f;
            element.preferredHeight = -y;
        }

        /// <summary>A card, the index-th of count across the row, height tall at y from the top.</summary>
        private void AddCard(RectTransform cards, int index, int count, float y, float height, string title, string sub, Action apply, Func<bool> on, string tip)
        {
            var rt = NewRect("Card " + title, cards);
            rt.anchorMin = new Vector2((float)index / count, 1f);
            rt.anchorMax = new Vector2((float)(index + 1) / count, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.offsetMin = new Vector2(index == 0 ? 0f : 4f, y - height);
            rt.offsetMax = new Vector2(index == count - 1 ? 0f : -4f, y);
            var back = Fill(rt, new Color(1f, 1f, 1f, 0.04f), true);
            var label = NewText(rt, "Title", 16.7f, CBright, sub == null ? TextAlignmentOptions.Center : TextAlignmentOptions.TopLeft, FontStyles.Bold | FontStyles.UpperCase);
            Stretch(label.rectTransform);
            label.rectTransform.offsetMin = new Vector2(12f, 4f);
            label.rectTransform.offsetMax = new Vector2(-12f, sub == null ? -4f : -8f);
            label.text = title;
            if (sub != null)
            {
                var small = NewText(rt, "Sub", 13.3f, CDim, TextAlignmentOptions.BottomLeft);
                Stretch(small.rectTransform);
                small.rectTransform.offsetMin = new Vector2(12f, 8f);
                small.rectTransform.offsetMax = new Vector2(-12f, -28f);
                small.text = sub;
            }
            var button = rt.gameObject.AddComponent<FrameButton>();
            button.Click = _ => Try(() =>
            {
                if (Plugin.PageLocked.Value)
                {
                    Toast("Locked: unlock at the bottom left to change settings", true);
                    return;
                }
                apply();
                Record(null);
                Refresh();
                Toast("Started from " + title + ": Undo takes it back");
                Plugin.Log.LogInfo($"Reshape page: START FROM {title}");
            });
            rt.gameObject.AddComponent<RowTip>().Text = tip;
            _startCards.Add((back, label, on));
        }

        private void UpdateStart()
        {
            foreach (var (back, label, on) in _startCards)
            {
                bool lit = false;
                try
                {
                    lit = on();
                }
                catch
                {
                }
                back.color = lit ? Hex(0xd9bf59, 0.16f) : new Color(1f, 1f, 1f, 0.04f);
                label.color = lit ? CGold : CBright;
            }
        }

        private static void StartPreset(Plugin.Preset preset)
        {
            Plugin.Reshape.Value = true;
            Plugin.ReshapeBody.Value = true;
            Plugin.BodyPreset.Value = preset;
        }

        private static void VanillaLook()
        {
            Plugin.ReshapeBody.Value = false;
            Plugin.ReshapeGear.Value = false;
            Plugin.Jiggle.Value = false;
            if (CccSupport.HasSwitches)
            {
                CccSupport.SetEnabled("all", false);
            }
        }

        private static bool VanillaOn() =>
            !Plugin.ReshapeBody.Value && !Plugin.ReshapeGear.Value && !Plugin.Jiggle.Value && (!CccSupport.HasSwitches || !CccSupport.Enabled("all"));

        private static void PerformanceLook()
        {
            CccSupport.SetEnabled("bots", false);
            CccSupport.SetEnabled("fika", false);
            CccSupport.SetEnabled("performance.offscreen", true);
        }

        private static bool PerformanceOn() =>
            !CccSupport.Enabled("bots") && !CccSupport.Enabled("fika") && CccSupport.Enabled("performance.offscreen");

        /// <summary>CCC's switches the cards set, for Undo: "id=1;id=0", or "" without CCC.</summary>
        private static string CccState() =>
            CccSupport.HasSwitches ? string.Join(";", CccSupport.Main().Append("performance.offscreen").Select(id => id + "=" + (CccSupport.Enabled(id) ? 1 : 0))) : "";

        private static void SetCccState(string state)
        {
            if (string.IsNullOrEmpty(state) || !CccSupport.HasSwitches)
            {
                return;
            }
            foreach (var pair in state.Split(';'))
            {
                int eq = pair.IndexOf('=');
                if (eq > 0)
                {
                    string id = pair.Substring(0, eq);
                    bool on = pair.Substring(eq + 1) == "1";
                    if (CccSupport.Enabled(id) != on)
                    {
                        CccSupport.SetEnabled(id, on);
                    }
                }
            }
        }

        // ---- every frame ----

        private float _frameAt;

        private void FrameTick()
        {
            if (!_shown)
            {
                return;
            }
            var canvas = _menu.GetComponentInParent<Canvas>();
            var camera = canvas != null && canvas.rootCanvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.rootCanvas.worldCamera : null;
            Vector2 mouse = Input.mousePosition;
            // The help closes back to its line once the pointer leaves the menu.
            if (_helpRow != null && !RectTransformUtility.RectangleContainsScreenPoint(_menu, mouse, camera))
            {
                ShowHelp(null, null);
            }
            // Search: arrows pick, Escape closes.
            if (_results != null && _results.gameObject.activeSelf && _find != null && _find.isFocused && _hits.Count > 0)
            {
                if (Input.GetKeyDown(KeyCode.DownArrow))
                {
                    _hit = (_hit + 1) % _hits.Count;
                    MarkHit();
                }
                else if (Input.GetKeyDown(KeyCode.UpArrow))
                {
                    _hit = (_hit - 1 + _hits.Count) % _hits.Count;
                    MarkHit();
                }
            }
            if (_results != null && _results.gameObject.activeSelf && Input.GetKeyDown(KeyCode.Escape))
            {
                CloseResults();
            }
            if (_results != null && _results.gameObject.activeSelf && Input.GetMouseButtonDown(0)
                && !RectTransformUtility.RectangleContainsScreenPoint(_results, mouse, camera)
                && !RectTransformUtility.RectangleContainsScreenPoint((RectTransform)_find.transform, mouse, camera))
            {
                CloseResults();
            }
            // The words under the character: while the pointer is on the character, and for 3 s each time the page opens.
            var window = (RectTransform)_window.transform;
            bool over = RectTransformUtility.RectangleContainsScreenPoint(window, mouse, camera)
                && !RectTransformUtility.RectangleContainsScreenPoint(_menu, mouse, camera);
            float want = over || Time.unscaledTime < _dockUntil ? 1f : 0f;
            if (Mathf.Abs(_dock.rect.width - _dockWidth) > 1f)
            {
                LayoutDock();
            }
            _dockGroup.alpha = Mathf.MoveTowards(_dockGroup.alpha, want, Time.unscaledDeltaTime * 5f);
            _dockGroup.blocksRaycasts = _dockGroup.alpha > 0.5f;
            UpdatePin();
            // Counts follow values changed outside the page (CCC's own switches, F12) twice a second.
            if (Time.unscaledTime >= _frameAt)
            {
                _frameAt = Time.unscaledTime + 0.5f;
                UpdateFrame();
                UpdateDock();
            }
        }

        /// <summary>The page opened: the words under the character show for a moment, and the frame reads its values.</summary>
        private void FrameShown()
        {
            _dockUntil = Time.unscaledTime + 3f;
            if (_dockGroup != null)
            {
                _dockGroup.alpha = 1f;
            }
            _helpPinned = false;
            if (_help != null)
            {
                ShowHelp(null, null);
            }
            UpdateFrame();
            UpdateDock();
        }

        /// <summary>A page was shown: its rows laid out for the view, and the frame told.</summary>
        private void FrameSelected(Section section)
        {
            if (_title == null)
            {
                return;
            }
            // Each page opens on the view last picked (EVERYDAY at first); where EVERYDAY and ALL hold the same rows either
            // is right, and CHANGED with nothing changed falls back to EVERYDAY.
            _view = ViewWorks(section, _chosen) || _chosen != View.Changed ? _chosen : View.Everyday;
            ApplyView(section);
            if (_helpRow != null && !_helpRow.IsChildOf(section.Root.transform))
            {
                ShowHelp(null, null);
            }
            UpdateFrame();
        }

        /// <summary>The page is thrown away: the frame's parts go with it.</summary>
        private void FrameDiscard()
        {
            _rowEntry.Clear();
            _controlRows.Clear();
            _pairs.Clear();
            _groups.Clear();
            _nav.Clear();
            _resultRows.Clear();
            _hits.Clear();
            _startCards.Clear();
            _menu = _side = _results = _help = _pin = _dock = _startBlock = _helpRow = null;
            _title = null;
            _find = null;
            _undoWord = null;
            _poseWord = null;
            _dockGroup = null;
            _dockWords.Clear();
            _pinGroup = null;
            _helpPinned = false;
            if (RowTip.Panel == (Func<RowTip, bool>)OnRowTip)
            {
                RowTip.Panel = null;
            }
        }

        /// <summary>Calls its action every frame while it is active.</summary>
        private sealed class FrameTicker : MonoBehaviour
        {
            public FrameTicker(System.IntPtr pointer) : base(pointer) { }

            public Action Act;
            private float _nextLog;

            private void LateUpdate()
            {
                try
                {
                    Act?.Invoke();
                }
                catch (Exception ex)
                {
                    if (Time.unscaledTime >= _nextLog)
                    {
                        _nextLog = Time.unscaledTime + 60f;
                        Plugin.Log.LogError($"Reshape page frame: {ex}");
                    }
                }
            }
        }

        /// <summary>A clickable part of the frame: a word, a card, a sidebar entry.</summary>
        /// <summary>A row that takes the pointer only between two points along it (its own column of a pair of switches).</summary>
        internal sealed class ColumnClicks : MonoBehaviour, ICanvasRaycastFilter
        {
            public ColumnClicks(System.IntPtr pointer) : base(pointer) { }

            public float From = float.NegativeInfinity, To = float.PositiveInfinity;

            public bool IsRaycastLocationValid(Vector2 screen, Camera camera)
            {
                var rt = (RectTransform)transform;
                if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rt, screen, camera, out var local))
                {
                    return true;
                }
                float x = local.x + rt.pivot.x * rt.rect.width;
                return x >= From && x <= To;
            }
        }

        internal sealed class FrameButton : MonoBehaviour, IPointerClickHandler, IPointerEnterHandler, IPointerExitHandler
        {

            public FrameButton(System.IntPtr pointer) : base(pointer) { }

            public Action<PointerEventData> Click;
            public Action<bool> Hover;
            public Image Back;
            public TMP_Text Label;
            public bool Plain;
            /// <summary>Text only, no box: the word alone shows hover and lit.</summary>
            public bool Bare;
            private bool _enabled = true, _over, _lit;

            public bool Lit
            {
                get => _lit;
                set
                {
                    _lit = value;
                    Paint();
                }
            }

            public void Set(string word)
            {
                if (Label != null)
                {
                    Label.text = word;
                }
                Paint();
            }

            public void SetEnabled(bool on)
            {
                _enabled = on;
                Paint();
            }

            public void OnPointerClick(PointerEventData data)
            {
                if (_enabled)
                {
                    Click?.Invoke(data);
                }
            }

            public void OnPointerEnter(PointerEventData data)
            {
                _over = true;
                Hover?.Invoke(true);
                Paint();
            }

            public void OnPointerExit(PointerEventData data)
            {
                _over = false;
                Hover?.Invoke(false);
                Paint();
            }

            private void OnDisable()
            {
                _over = false;
            }

            private void Paint()
            {
                if (Back != null && !Plain && !Bare && Label != null)
                {
                    Back.color = !_enabled ? new Color(1f, 1f, 1f, 0.03f) : _lit ? Hex(0xd9bf59, 0.18f) : _over ? new Color(1f, 1f, 1f, 0.13f) : new Color(1f, 1f, 1f, 0.06f);
                }
                if (Label != null && (Back != null || Plain || Bare))
                {
                    if (!Plain)
                    {
                        Label.color = !_enabled ? CFaint : _lit ? CGold : _over ? Color.white : CBright;
                    }
                    else if (_over)
                    {
                        Label.alpha = 1f;
                    }
                }
            }
        }
    }
}
