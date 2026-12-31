using Il2CppInterop.Runtime.InteropTypes.Arrays;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using Comfort.Common;
using EFT;
using EFT.Customization;
using EFT.InventoryLogic;
using EFT.UI.DragAndDrop;
using EFT.UI.Settings;
using Newtonsoft.Json.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace FemReshapeEverything
{
    /// <summary>
    /// The CATALOGUE tab on the RESHAPE page: every outfit, head, upper, hands and lower the game knows, as a grid of pictures
    /// with search, sort and a mod filter. Clicking a tile shows the character in it for a look only, on top of what the
    /// look already shows, and the tiles of everything shown are lit, in every list. The page's look-only path changes a
    /// copy of the customization and never the profile, the stash or what is worn; the pictures are made from copies too.
    /// The tiles sit in one scrolling list with a divider per mod, and only the tiles near the view are drawn. "Wear on
    /// click" (off by default) also puts a clicked upper or lower on the player's own character for real, through the
    /// game's own clothing call: clothing only, never the inventory or the gear. "Restore original clothes" puts back,
    /// the same way, what was worn before the first such click. GEAR lists every helmet, headset, face cover, glasses,
    /// rig, armour and backpack by mod, with what matches the shown outfit's name first; a clicked piece goes on a clone of
    /// the equipment for a look only, never on the real gear or into any inventory.
    /// </summary>
    internal static class OutfitBrowser
    {
        internal const string TabId = "fem.dev.outfits";
        private const string Vanilla = "Vanilla", Matching = "Matching";
        private const float Gap = 8f, TextRoom = 62f, MinTile = 112f, FilterHeight = 116f, DividerHeight = 38f, ShownRows = 3.2f, ActionHeight = 36f;

        private static readonly string[] Kinds = { "OUTFITS", "HEADS", "UPPERS", "HANDS", "LOWERS", "GEAR" };

        private static readonly string[] KindTips =
        {
            "Full outfits from clothing mods: a head, upper and lower that share a name, shown or worn together.",
            "Every head, by mod. A head this character has not unlocked is a look only.",
            "Every upper body (tops and jackets), by mod.",
            "Every pair of hands, by mod.",
            "Every lower body (trousers and skirts), by mod.",
            "Every piece of gear, by slot and mod. With Equip on click off, clicked gear goes on a copy and nothing worn changes.",
        };
        private const int GearKind = 5;
        private static readonly string[] Sorts = { "Name A-Z", "Name Z-A", "File name", "Recently installed" };

        private sealed class Piece
        {
            public MongoID Id;
            public string Name, Mod, File, Bundle;
            public EBodyModelPart Part;
            // When its bundle was installed (the file's time); MinValue for the game's own.
            public DateTime Time;
        }

        /// <summary>One tile: a piece, or a set whose head, upper and lower belong together.</summary>
        private sealed class Entry
        {
            public string Name, Mod, File;
            public Dictionary<EBodyModelPart, MongoID> Parts = new Dictionary<EBodyModelPart, MongoID>();
            public LookIcons.Framing Framing;
            public MongoID Hands;
            public DateTime Time;
            // A piece of gear: its slot and template (Parts stays empty).
            public EquipmentSlot Slot;
            public MongoID Gear;
            // Its words, for matching against an outfit's name.
            public HashSet<string> Words;
            // Gear: its bundle path. Support: what CCC supports for it (CccSupport letters), null until asked.
            public string Bundle, Support;
            public int SupportAsked;
        }

        /// <summary>What CCC supports for a tile: asked once, by its pieces' template ids and bundle paths.</summary>
        private static string SupportOf(Entry e)
        {
            if (e.Support != null && e.SupportAsked == CccSupport.Generation)
            {
                return e.Support;
            }
            // Each piece by its template id, its bundle path and its bundle's file name; CCC matches on what it knows.
            var keys = new List<string>();
            void Add(string id, string bundle)
            {
                keys.Add(id);
                keys.Add(bundle?.Replace('\\', '/'));
                keys.Add(string.IsNullOrEmpty(bundle) ? null : Path.GetFileNameWithoutExtension(bundle));
            }
            foreach (var id in e.Parts.Values)
            {
                Add(id.ToString(), PieceById.TryGetValue(id, out var piece) ? piece.Bundle : null);
            }
            if (e.Gear != null)
            {
                Add(e.Gear.ToString(), e.Bundle);
            }
            string kind = e.Gear != null ? "gear" : e.Parts.Count == 1 && e.Parts.ContainsKey(EBodyModelPart.Head) ? "head" : "outfit";
            e.SupportAsked = CccSupport.Generation;
            return e.Support = CccSupport.Of(kind, keys);
        }

        private static string[] SupportOptions() =>
            new[] { "All", "Any CCC support", "Full CCC" }.Concat(CccSupport.Offered.Select(l => "With " + l.Name.ToLowerInvariant()))
                .Concat(new[] { "No CCC support" }).ToArray();

        private static bool PassesSupport(Entry e)
        {
            if (_support == 0 || !CccSupport.Installed)
            {
                return true;
            }
            string letters = SupportOf(e);
            var options = SupportOptions();
            if (_support >= options.Length)
            {
                return true;
            }
            string option = options[_support];
            if (_support == 1) return letters.Length > 0;
            if (_support == 2) return CccSupport.IsFull(letters);
            if (_support == options.Length - 1) return letters.Length == 0;
            var letter = CccSupport.Offered.FirstOrDefault(l => option == "With " + l.Name.ToLowerInvariant());
            return letters.IndexOf(letter.Letter) >= 0;
        }

        // The gear list, made once the GEAR tab is first opened; the gear picked to look at, by slot.
        private static List<Entry> _gear;
        private static int _slot, _support;
        private static readonly Dictionary<EquipmentSlot, MongoID> Chosen = new Dictionary<EquipmentSlot, MongoID>();
        private static readonly Dictionary<MongoID, Item> GearItems = new Dictionary<MongoID, Item>();
        // Each mod's bundle files (path under its bundles folder) with their times: which mod an item came from.
        private static readonly Dictionary<string, (string Mod, DateTime Time)> BundleMods = new Dictionary<string, (string, DateTime)>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<MongoID, Piece> PieceById = new Dictionary<MongoID, Piece>();

        private static List<Piece> _pieces = new List<Piece>();
        private static List<Entry> _outfits = new List<Entry>();
        private static List<string> _mods = new List<string>();
        private static readonly Dictionary<MongoID, MongoID> HandsOf = new Dictionary<MongoID, MongoID>();
        private static string _scanNote = "";

        private static int _kind, _filter, _sort;
        // Off each time the game starts: on, a clicked upper or lower is put on the player's own character for real.
        private static bool _wear, _toTop = true, _wearing;
        // Off each time the game starts too: on, Equip on click with gear swaps at once, without the YES/NO question.
        private static bool _noAsk;
        private static string _wearNote = "";
        // What the character really wore before the first "Equip on click" since the game started: upper, lower, hands, head.
        private static Dictionary<EBodyModelPart, MongoID> _original;
        private static Image _wearBox, _noAskBox;
        private static readonly Color Words = new Color(0.77f, 0.75f, 0.68f, 1f), Lit = new Color(0.93f, 0.85f, 0.55f, 1f);
        private static string _query = "";
        private static string _shown = "Worn outfit";
        private static Dictionary<EBodyModelPart, MongoID> _look;
        private static BodyCustomization _iconBase;
        private static InventoryEquipment _bare;
        private static List<Entry> _list = new List<Entry>();
        private static readonly List<Tile> Tiles = new List<Tile>();
        private static readonly List<(RectTransform Root, TMP_Text Name, TMP_Text Count)> Dividers = new List<(RectTransform, TMP_Text, TMP_Text)>();
        private static readonly List<Line> Lines = new List<Line>();
        private static ScrollRect _scroll;
        private static RectTransform _content;
        private static TMP_Text _style;
        private static float _tile;
        // Tiles to a line and the width the page shows (the frame's list is narrower than the rows' full width): set by Fit.
        private static int _cols = 7;
        private static float _room = -1f;
        private static RectTransform _gridInner, _kindsRow, _filtersRow;
        private static LayoutElement _gridElement;
        private static readonly List<(RectTransform Control, TMP_Text Label, bool Wide)> FilterCells = new List<(RectTransform, TMP_Text, bool)>();

        /// <summary>One line of the scrolling list: a mod's divider, or a row of tiles from Start.</summary>
        private sealed class Line
        {
            public bool Divider;
            public string Mod;
            public int Start, Count;
            public float Y, Height;
        }
        private static readonly List<(Image Back, TMP_Text Text)> KindTabs = new List<(Image, TMP_Text)>();
        private static RectTransform _area;
        private static TMP_InputField _search;
        private static bool _heardTags, _heardServer;
        private static RectTransform _readAgain;
        private const float ReadAgainSize = 34f;

        /// <summary>
        /// Default on CATALOGUE: the list as it first opens (outfits, every mod, name order, no search) and Equip on click
        /// off. What is worn stays as it is; Restore original clothes is what puts clothes back.
        /// </summary>
        private static void Defaults()
        {
            _kind = 0;
            _filter = 0;
            _slot = 0;
            _sort = 0;
            _support = 0;
            _query = "";
            if (_search != null)
            {
                _search.SetTextWithoutNotify("");
            }
            _wear = false;
            _noAsk = false;
            if (_wearBox != null)
            {
                _wearBox.enabled = false;
            }
            if (_noAskBox != null)
            {
                _noAskBox.enabled = true;
            }
            _toTop = true;
            Redraw();
        }

        internal static void Apply(bool on)
        {
            if (on)
            {
                PageTabs.Register(TabId, "CATALOGUE", Build, null, Closed);
                PageTabs.OnDefault(TabId, Defaults);
            }
            else
            {
                PageTabs.Unregister(TabId);
            }
        }

        private static void Closed()
        {
            _shown = "Worn outfit";
            _look = null;
            _bare = null;
            _iconBase = null;
            LookIcons.Release();
        }

        // ---- the tab ----

        private static void Build(RectTransform area)
        {
            _area = area;
            Scan();
            Tiles.Clear();
            Dividers.Clear();
            KindTabs.Clear();
            _toTop = true;
            var page = PageTabs.Page;
            _style = page.LabelStyle;
            PageTabs.Header(area, "CATALOGUE");
            BuildActions(page.PluginBlock(area, "Actions", ActionHeight + 4f, true), page.LabelStyle);
            _kindsRow = page.PluginBlock(area, "Kinds", 40f, true);
            BuildKinds(_kindsRow, page.LabelStyle);
            // Search and the dropdowns in one compact block: search across the top, the dropdowns side by side under it.
            _filtersRow = page.PluginBlock(area, "Filters", FilterHeight, true);
            FilterCells.Clear();
            const string searchTip = "Shows only the pieces with these words in their name, file name or mod.";
            var search = page.PluginInput(area, "Search", searchTip);
            _search = search;
            search.onValueChanged.AddListener(text =>
            {
                _query = (text ?? "").Trim();
                _toTop = true;
                Redraw();
            });
            Cell(Ancestor(search.transform, "Box"), "Search", searchTip, true);
            BuildReadAgain(_filtersRow, page.LabelStyle);
            FemServer.Ask();
            if (!_heardServer)
            {
                _heardServer = true;
                FemServer.Answered += Redraw;
            }
            void Choice(string name, string tip, Func<string[]> options, Func<int> get, Action<int> set)
            {
                var row = PageTabs.Choice(area, name, tip, options, get, i =>
                {
                    set(i);
                    _toTop = true;
                    Redraw();
                });
                var drop = row.GetComponent<SettingDropDown>()?.DropDown;
                if (drop != null)
                {
                    Cell((RectTransform)drop.transform, name, tip, false);
                }
            }
            Choice("Show", "Every piece, only pieces from mods, only the game's own, or one mod's (newest mod first).", FilterOptions, () => _filter, i => _filter = i);
            Choice("Gear slot", "For GEAR: every slot, or only one.", SlotOptions, () => _slot, i => _slot = i);
            Choice("Sort", "The order inside each mod. Mods run newest first and the game's own pieces last; Recently installed puts the newest bundle first.", () => Sorts, () => _sort, i => _sort = i);
            if (CccSupport.Installed)
            {
                if (!_heardTags)
                {
                    _heardTags = true;
                    // CCC learned more (a head loaded, say): the shown tiles' tags are read again.
                    CccSupport.Changed += () =>
                    {
                        if (_area != null && _area.gameObject.activeInHierarchy)
                        {
                            Redraw();
                        }
                    };
                }
                Choice("CCC support", "What Complicated Characters Core supports for it, as the tile's tag shows: " +
                    string.Join(", ", CccSupport.Offered.Select(l => $"{l.Letter} {l.Name.ToLowerInvariant()}")) + "; CCC means all of them.",
                    SupportOptions, () => _support, i => _support = i);
            }
            // The note's refresher also redraws the grid, so any refresh of the tab brings the tiles up to date.
            PageTabs.Note(area, () =>
            {
                UpdateGrid();
                string count = _list.Count == 0 ? (_kind == 0 ? "no outfits: an outfit is a clothing mod's set whose head, upper and lower share a name" : "nothing to list here") : $"{_list.Count} {Kinds[_kind].ToLowerInvariant()}";
                string what = _kind == GearKind
                    ? (_wear ? "Equip on click is ON: a clicked tile replaces what that slot holds and DELETES it with everything inside, " + (_noAsk ? "WITHOUT ASKING (Ask first is off)" : "after you say yes")
                             : "A look only: clicked gear goes on a copy, nothing worn or owned changes. Click again to take it off")
                    : _wear ? WearWords() : "A look only: nothing worn or owned changes. Click a tile to show it";
                if (_wearBox != null)
                {
                    _wearBox.enabled = _wear;
                }
                PaintRestore();
                if (_noAskBox != null)
                {
                    _noAskBox.enabled = !_noAsk;
                }
                string last = _wearNote.Length > 0 ? $" Last: {_wearNote}." : "";
                string lit = _wear && _kind == GearKind ? "lit tiles are what you have equipped" : "lit tiles are what the look shows";
                return $"Showing: {_shown}. {what}; {lit}. {count}.{last} {_scanNote}";
            });
            _room = -1f;
            _cols = 7;
            _tile = (ReshapePage.WideWidth - (_cols - 1) * Gap - 14f) / _cols;
            var grid = page.PluginBlock(area, "Grid", ShownRows * (_tile + TextRoom + Gap), true);
            _gridInner = grid;
            _gridElement = grid.parent.GetComponent<LayoutElement>();
            BuildScroll(grid);
            grid.gameObject.AddComponent<RoomWatch>();
            LayoutFilters();
            PageTabs.Refresh(area);
        }

        /// <summary>The grid's own scrolling list. Tiles and dividers are a small pool placed on the lines in view.</summary>
        private static void BuildScroll(RectTransform grid)
        {
            var view = NewRect("Scroll", grid);
            Stretch(view);
            _scroll = view.gameObject.AddComponent<ScrollRect>();
            _scroll.horizontal = false;
            _scroll.vertical = true;
            _scroll.movementType = ScrollRect.MovementType.Clamped;
            _scroll.scrollSensitivity = 60f;
            var viewport = NewRect("Viewport", view);
            Stretch(viewport);
            viewport.offsetMax = new Vector2(-14f, 0f);
            viewport.gameObject.AddComponent<RectMask2D>();
            viewport.gameObject.AddComponent<Image>().color = Color.clear;
            _scroll.viewport = viewport;
            _content = NewRect("Content", viewport);
            _content.anchorMin = new Vector2(0f, 1f);
            _content.anchorMax = Vector2.one;
            _content.pivot = new Vector2(0.5f, 1f);
            _content.sizeDelta = Vector2.zero;
            _scroll.content = _content;

            var bar = NewRect("Bar", view);
            bar.anchorMin = new Vector2(1f, 0f);
            bar.anchorMax = Vector2.one;
            bar.pivot = new Vector2(1f, 0.5f);
            bar.sizeDelta = new Vector2(6f, 0f);
            bar.gameObject.AddComponent<Image>().color = new Color(1f, 1f, 1f, 0.08f);
            var slide = NewRect("Area", bar);
            Stretch(slide);
            var handle = NewRect("Handle", slide);
            Stretch(handle);
            var handleImage = handle.gameObject.AddComponent<Image>();
            handleImage.color = new Color(0.77f, 0.75f, 0.68f, 0.7f);
            var scrollbar = bar.gameObject.AddComponent<Scrollbar>();
            scrollbar.transition = Selectable.Transition.None;
            scrollbar.direction = Scrollbar.Direction.BottomToTop;
            scrollbar.handleRect = handle;
            scrollbar.targetGraphic = handleImage;
            _scroll.verticalScrollbar = scrollbar;
            _scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.Permanent;
            _scroll.onValueChanged.AddListener(_ => Place());
        }

        // ---- fitting the page's width ----

        /// <summary>A text that shrinks, down to a share of its size, before it is cut off.</summary>
        private static void ShrinkToFit(TMP_Text text, float least)
        {
            text.enableAutoSizing = true;
            text.fontSizeMax = text.fontSize;
            text.fontSizeMin = Mathf.Max(8f, text.fontSize * least);
        }

        private static RectTransform Ancestor(Transform from, string name)
        {
            for (var at = from; at != null; at = at.parent)
            {
                if (at.name == name)
                {
                    return (RectTransform)at;
                }
            }
            return (RectTransform)from;
        }

        /// <summary>
        /// Moves a row's control into the filter block under a small name of its own; the row it came from stays (search and
        /// the refreshers still know it) but takes no room and is out of sight.
        /// </summary>
        private static void Cell(RectTransform control, string name, string tip, bool wide)
        {
            // The help bar's title is the object's name.
            control.name = name;
            // The row is the control's ancestor that sits in the same list as the filter block.
            var list = _filtersRow.parent.parent;
            Transform row = control;
            while (row != null && row.parent != list)
            {
                row = row.parent;
            }
            control.SetParent(_filtersRow, false);
            control.anchorMin = control.anchorMax = new Vector2(0f, 1f);
            control.pivot = new Vector2(0f, 1f);
            if (row != null && row != control)
            {
                var element = row.GetComponent<LayoutElement>() ?? row.gameObject.AddComponent<LayoutElement>();
                element.ignoreLayout = true;
                var group = row.GetComponent<CanvasGroup>() ?? row.gameObject.AddComponent<CanvasGroup>();
                group.alpha = 0f;
                group.blocksRaycasts = false;
                row.localScale = Vector3.zero;
                // Off as well: a plugin page has no view that turns rows back on.
                row.gameObject.SetActive(false);
                LayoutRebuilder.MarkLayoutForRebuild((RectTransform)list);
            }
            if (tip != null)
            {
                control.gameObject.AddComponent<ReshapePage.RowTip>().Text = tip;
            }
            var label = Text(NewRect(name + " name", _filtersRow), _style, Mathf.Max(12f, _style.fontSize - 5f), name.ToUpperInvariant(), TextAlignmentOptions.BottomLeft);
            Stretch((RectTransform)label.transform);
            label.color = new Color(0.62f, 0.62f, 0.6f, 1f);
            label.enableWordWrapping = false;
            ShrinkToFit(label, 0.7f);
            FilterCells.Add((control, label, wide));
        }

        /// <summary>Search across the block's top; the dropdowns share the line under it, each with its name above it.</summary>
        private static void LayoutFilters()
        {
            if (_filtersRow == null)
            {
                return;
            }
            float room = _room > 0f ? _room : ReshapePage.WideWidth;
            const float name = 20f, box = 34f, gap = 12f;
            var narrow = FilterCells.Where(c => !c.Wide).ToList();
            float width = narrow.Count == 0 ? room : (room - (narrow.Count - 1) * gap) / narrow.Count;
            int at = 0;
            foreach (var (control, label, wide) in FilterCells)
            {
                float x = wide ? 0f : at * (width + gap);
                float y = wide ? 0f : -(name + box + 10f);
                float w = wide ? room - (_readAgain != null ? ReadAgainSize + 8f : 0f) : width;
                var labelRt = (RectTransform)label.transform.parent;
                labelRt.anchorMin = labelRt.anchorMax = labelRt.pivot = new Vector2(0f, 1f);
                labelRt.anchoredPosition = new Vector2(x + 2f, y);
                labelRt.sizeDelta = new Vector2(w - 4f, name);
                control.anchoredPosition = new Vector2(x, y - name);
                control.sizeDelta = new Vector2(w, box);
                if (!wide)
                {
                    at++;
                }
            }
            if (_readAgain != null)
            {
                _readAgain.anchorMin = _readAgain.anchorMax = _readAgain.pivot = new Vector2(0f, 1f);
                _readAgain.anchoredPosition = new Vector2(room - ReadAgainSize, -name);
                _readAgain.sizeDelta = new Vector2(ReadAgainSize, box);
            }
        }

        /// <summary>Read again, as a small refresh icon at the search's right end.</summary>
        private static void BuildReadAgain(RectTransform block, TMP_Text style)
        {
            _readAgain = NewRect("Read again", block);
            var text = Text(_readAgain, style, style.fontSize, "↺", TextAlignmentOptions.Center);
            Stretch((RectTransform)text.transform);
            AddButton(_readAgain, text, () =>
            {
                Scan();
                _toTop = true;
                _wearNote = "the list was read again";
            });
            _readAgain.gameObject.AddComponent<ReshapePage.RowTip>().Text = ReadTip;
        }

        /// <summary>What a click does with Equip on click on, for outfits, uppers, lowers and heads: said before the click.</summary>
        private static string WearWords()
        {
            if (_kind != 0 && _kind != 1)
            {
                return "Click a tile to wear it for real";
            }
            string block = PageTabs.Page?.HeadBlock(default);
            if (block != null && block.StartsWith("saving"))
            {
                return _kind == 1
                    ? "Equip on click is ON, but heads are a LOOK ONLY: " + block
                    : "Click a tile to wear its clothes for real; its head is a LOOK ONLY: " + block;
            }
            return "Click a tile to wear it for real; a tile marked LOOK ONLY has a head this character has not unlocked, which is only shown";
        }

        private static void LayoutKinds()
        {
            float room = _room > 0f ? _room : ReshapePage.WideWidth;
            float width = (room - (KindTabs.Count - 1) * Gap) / Mathf.Max(1, KindTabs.Count);
            for (int i = 0; i < KindTabs.Count; i++)
            {
                var rt = KindTabs[i].Back.rectTransform;
                rt.sizeDelta = new Vector2(width, 36f);
                rt.anchoredPosition = new Vector2(i * (width + Gap), 0f);
            }
        }

        /// <summary>How wide the page shows the catalogue's rows, from their left end; 0 while it is not laid out yet.</summary>
        private static float VisibleRoom()
        {
            if (_gridInner == null)
            {
                return 0f;
            }
            var page = _gridInner.parent != null ? _gridInner.parent.GetComponentInParent<ScrollRect>() : null;
            if (page == null)
            {
                return ReshapePage.WideWidth;
            }
            var view = page.viewport != null ? page.viewport : (RectTransform)page.transform;
            if (view.rect.width < 200f)
            {
                return 0f;
            }
            var corners = new Il2CppStructArray<Vector3>(4);
            view.GetWorldCorners(corners);
            // The page may already give the rows less than their full width: the rows' own width counts as well.
            float right = Mathf.Min(_gridInner.InverseTransformPoint(corners[2]).x, _gridInner.rect.xMax) - _gridInner.rect.xMin - 10f;
            return Mathf.Clamp(right, 360f, ReshapePage.WideWidth);
        }

        /// <summary>The tabs, filters and tiles fitted to the width the page shows: whole tiles only, as many to a line as fit.</summary>
        private static void Fit(float room)
        {
            _room = room;
            _cols = Mathf.Clamp(Mathf.FloorToInt((room - 14f + Gap) / (MinTile + Gap)), 3, 7);
            _tile = (room - 14f - (_cols - 1) * Gap) / _cols;
            LayoutKinds();
            LayoutFilters();
            LayoutActions();
            if (_gridElement != null)
            {
                _gridElement.preferredHeight = ShownRows * (_tile + TextRoom + Gap);
            }
            foreach (var tile in Tiles)
            {
                if (tile != null)
                {
                    UnityEngine.Object.Destroy(tile.gameObject);
                }
            }
            Tiles.Clear();
            BuildLines();
            Place();
            Plugin.Log.LogInfo($"Catalogue: fitted to {room:0} wide (rows {_gridInner.rect.width:0}), {_cols} tiles of {_tile:0} to a line");
        }

        /// <summary>Fits the catalogue again whenever the width the page shows changes (first layout, a resized window).</summary>
        private sealed class RoomWatch : MonoBehaviour
        {
            public RoomWatch(System.IntPtr pointer) : base(pointer) { }

            private void LateUpdate()
            {
                try
                {
                    float room = VisibleRoom();
                    if (room > 0f && Mathf.Abs(room - _room) > 1f)
                    {
                        Fit(room);
                    }
                }
                catch (Exception ex)
                {
                    enabled = false;
                    Plugin.Log.LogError($"Catalogue: fitting the page's width failed: {ex}");
                }
            }
        }

        private static void Redraw()
        {
            if (_area != null)
            {
                PageTabs.Refresh(_area);
            }
        }

        // The actions row's controls side by side, as one strip scaled down when the page shows less than its width.
        private static RectTransform _actionStrip;
        private static float _actionWidth;
        private static TMP_Text _restoreText;

        private const string WearTip = "Goes back to what the character really wears: drops the look shown here and every piece of gear picked here. Nothing worn or owned changes.";
        private const string ClearTip = "Takes every piece of gear picked here off the shown look. Nothing worn or owned changes.";
        private const string RestoreTip = "Wears again, for real, the upper, lower, hands and head worn before the first Equip on click since the game started.";
        private const string EquipTip = "On: a clicked outfit, upper, lower or head is worn for real, and clicked gear is equipped for real (it replaces and DELETES what that slot holds). Off: clicks only show a look.";
        private const string AskTip = "On: with Equip on click, gear asks first and lists everything that will be deleted. Off: gear swaps at once, without asking.";
        private const string ReadTip = "Reads the game's clothing, heads and gear again, with any pieces from mods loaded since the list was made.";

        /// <summary>
        /// The actions, then the options, in one strip: WEAR OUTFIT, CLEAR GEAR and RESTORE ORIGINAL (dim while there is
        /// nothing to restore), then the Equip on click and Ask first boxes. Each tells its help in the page's help bar.
        /// Read again is the refresh icon next to the search.
        /// </summary>
        private static void BuildActions(RectTransform row, TMP_Text style)
        {
            _actionStrip = NewRect("Strip", row);
            _actionStrip.anchorMin = _actionStrip.anchorMax = _actionStrip.pivot = new Vector2(0f, 0.5f);
            float x = 0f;
            Group(_actionStrip, style, "ACTIONS", ref x);
            foreach (var (name, label, tip, click) in new (string, string, string, Action)[]
            {
                ("Wear outfit", "WEAR OUTFIT", WearTip, WearWorn),
                ("Clear gear", "CLEAR GEAR", ClearTip, ClearGear),
                ("Restore original", RestoreText, RestoreTip, Restore),
            })
            {
                var rt = NewRect(name, _actionStrip);
                rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0f, 0.5f);
                var text = Text(rt, style, style.fontSize - 3f, label, TextAlignmentOptions.Center);
                Stretch((RectTransform)text.transform);
                float width = TextWidth(text, label) + 28f;
                rt.sizeDelta = new Vector2(width, ActionHeight);
                rt.anchoredPosition = new Vector2(x, 0f);
                x += width + Gap;
                AddButton(rt, text, click);
                rt.gameObject.AddComponent<ReshapePage.RowTip>().Text = tip;
                if (label == RestoreText)
                {
                    _restoreButton = rt;
                    _restoreText = text;
                }
            }
            x += 18f;
            Group(_actionStrip, style, "OPTIONS", ref x);
            _wearBox = Box(_actionStrip, style, "Equip on click", "EQUIP ON CLICK", EquipTip, ref x, () => _wear, () =>
            {
                _wear = !_wear;
                _wearNote = "";
            });
            _noAskBox = Box(_actionStrip, style, "Ask first", "ASK FIRST", AskTip, ref x, () => !_noAsk, () =>
            {
                _noAsk = !_noAsk;
                Plugin.Log.LogInfo($"Catalogue: ask first {(_noAsk ? "off" : "on")}");
            });
            _actionWidth = x - Gap;
            _actionStrip.sizeDelta = new Vector2(_actionWidth, ActionHeight);
            PaintRestore();
            LayoutActions();
        }

        /// <summary>A group's small dim name at the strip's left of its controls.</summary>
        private static void Group(RectTransform strip, TMP_Text style, string name, ref float x)
        {
            var rt = NewRect(name + " name", strip);
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0f, 0.5f);
            var text = Text(rt, style, Mathf.Max(11f, style.fontSize - 7f), name, TextAlignmentOptions.MidlineLeft);
            Stretch((RectTransform)text.transform);
            text.color = new Color(0.62f, 0.62f, 0.6f, 0.8f);
            text.enableWordWrapping = false;
            float width = TextWidth(text, name) + 4f;
            rt.sizeDelta = new Vector2(width, ActionHeight);
            rt.anchoredPosition = new Vector2(x, 0f);
            x += width + 6f;
        }

        /// <summary>The strip at its own size, or scaled down to the width the page shows: nothing is cut off at the right.</summary>
        private static void LayoutActions()
        {
            if (_actionStrip == null || _actionWidth <= 0f)
            {
                return;
            }
            float room = _room > 0f ? _room : ReshapePage.WideWidth;
            float scale = Mathf.Clamp(room / _actionWidth, 0.55f, 1f);
            _actionStrip.localScale = new Vector3(scale, scale, 1f);
            _actionStrip.anchoredPosition = Vector2.zero;
        }

        /// <summary>RESTORE ORIGINAL stays in its place; it is dim while Equip on click has changed nothing to put back.</summary>
        private static void PaintRestore()
        {
            if (_restoreText != null)
            {
                _restoreText.alpha = _original != null ? 1f : 0.35f;
            }
        }

        private const string RestoreText = "RESTORE ORIGINAL";
        private static RectTransform _restoreButton;

        /// <summary>A ticked square and its words, the whole of it clickable; returns the tick.</summary>
        private static Image Box(RectTransform row, TMP_Text style, string name, string label, string tip, ref float x, Func<bool> on, Action flip)
        {
            var wear = NewRect(name, row);
            wear.gameObject.AddComponent<ReshapePage.RowTip>().Text = tip;
            wear.anchorMin = wear.anchorMax = new Vector2(0f, 0.5f);
            wear.pivot = new Vector2(0f, 0.5f);
            wear.anchoredPosition = new Vector2(x, 0f);
            var box = NewRect("Box", wear);
            box.anchorMin = box.anchorMax = new Vector2(0f, 0.5f);
            box.pivot = new Vector2(0f, 0.5f);
            box.sizeDelta = new Vector2(22f, 22f);
            var boxImage = box.gameObject.AddComponent<Image>();
            boxImage.color = new Color(0.77f, 0.75f, 0.68f, 0.9f);
            boxImage.raycastTarget = false;
            var hole = NewRect("Hole", box);
            Stretch(hole);
            hole.offsetMin = new Vector2(2f, 2f);
            hole.offsetMax = new Vector2(-2f, -2f);
            var holeImage = hole.gameObject.AddComponent<Image>();
            holeImage.color = new Color(0.06f, 0.07f, 0.07f, 1f);
            holeImage.raycastTarget = false;
            var tickRt = NewRect("Tick", box);
            Stretch(tickRt);
            tickRt.offsetMin = new Vector2(5f, 5f);
            tickRt.offsetMax = new Vector2(-5f, -5f);
            var tick = tickRt.gameObject.AddComponent<Image>();
            tick.color = new Color(0.85f, 0.77f, 0.45f, 1f);
            tick.raycastTarget = false;
            tick.enabled = on();
            var words = Text(wear, style, style.fontSize - 3f, label, TextAlignmentOptions.Left);
            words.color = Words;
            var wordsRt = (RectTransform)words.transform;
            wordsRt.anchorMin = Vector2.zero;
            wordsRt.anchorMax = new Vector2(0f, 1f);
            wordsRt.pivot = new Vector2(0f, 0.5f);
            float wordsWidth = TextWidth(words, label);
            wordsRt.sizeDelta = new Vector2(wordsWidth + 4f, 0f);
            wordsRt.anchoredPosition = new Vector2(32f, 0f);
            wear.sizeDelta = new Vector2(32f + wordsWidth + 8f, ActionHeight);
            x += wear.sizeDelta.x + Gap;
            var back = wear.gameObject.AddComponent<Image>();
            back.color = Color.clear;
            var button = wear.gameObject.AddComponent<Button>();
            button.transition = Selectable.Transition.None;
            button.onClick.AddListener(() =>
            {
                if (Plugin.PageLocked.Value)
                {
                    return;
                }
                flip();
                tick.enabled = on();
                Redraw();
            });
            var hover = wear.gameObject.AddComponent<Hover>();
            hover.Enter = () => words.color = Lit;
            hover.Exit = () => words.color = Words;
            return tick;
        }

        /// <summary>
        /// How wide the words are drawn: measured from the font (a new text's own width is still 0 before its first layout),
        /// and never less than a rough width from the letter count.
        /// </summary>
        private static float TextWidth(TMP_Text text, string words)
        {
            float measured = 0f;
            try
            {
                measured = text.GetPreferredValues(words).x;
            }
            catch
            {
            }
            return Mathf.Max(measured, words.Length * text.fontSize * 0.58f);
        }

        /// <summary>A flat button in the kind tabs' colours, lit while pointed at.</summary>
        private static void AddButton(RectTransform rt, TMP_Text text, Action click)
        {
            var back = rt.gameObject.AddComponent<Image>();
            back.color = new Color(1f, 1f, 1f, 0.07f);
            text.color = Words;
            var button = rt.gameObject.AddComponent<Button>();
            button.transition = Selectable.Transition.None;
            button.onClick.AddListener(() =>
            {
                try
                {
                    click();
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogError($"Catalogue: {rt.name} failed: {ex}");
                }
                Redraw();
            });
            var hover = rt.gameObject.AddComponent<Hover>();
            hover.Enter = () =>
            {
                back.color = new Color(1f, 1f, 1f, 0.18f);
                text.color = Lit;
            };
            hover.Exit = () =>
            {
                back.color = new Color(1f, 1f, 1f, 0.07f);
                text.color = Words;
            };
        }

        private sealed class Hover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
        {

            public Hover(System.IntPtr pointer) : base(pointer) { }

            public Action Enter, Exit;
            public void OnPointerEnter(PointerEventData eventData) => Enter?.Invoke();
            public void OnPointerExit(PointerEventData eventData) => Exit?.Invoke();
        }

        private static void BuildKinds(RectTransform row, TMP_Text style)
        {
            float width = (ReshapePage.WideWidth - (Kinds.Length - 1) * Gap) / Kinds.Length;
            for (int i = 0; i < Kinds.Length; i++)
            {
                int kind = i;
                var rt = NewRect(Kinds[i], row);
                rt.anchorMin = rt.anchorMax = new Vector2(0f, 0.5f);
                rt.pivot = new Vector2(0f, 0.5f);
                rt.sizeDelta = new Vector2(width, 36f);
                rt.anchoredPosition = new Vector2(i * (width + Gap), 0f);
                var back = rt.gameObject.AddComponent<Image>();
                var button = rt.gameObject.AddComponent<Button>();
                button.transition = Selectable.Transition.None;
                rt.gameObject.AddComponent<ReshapePage.RowTip>().Text = KindTips[i];
                button.onClick.AddListener(() =>
                {
                    _kind = kind;
                    _toTop = true;
                    Redraw();
                });
                var text = Text(rt, style, style.fontSize, Kinds[i], TextAlignmentOptions.Center);
                Stretch((RectTransform)text.transform);
                ShrinkToFit(text, 0.6f);
                KindTabs.Add((back, text));
            }
        }

        private static string[] SlotOptions() => new[] { "All" }.Concat(PreviewGear.GearSlots.Select(SlotName)).ToArray();

        private static string SlotName(EquipmentSlot slot)
        {
            switch (slot)
            {
                case EquipmentSlot.Headwear: return "Helmets, hats";
                case EquipmentSlot.FaceCover: return "Face covers";
                case EquipmentSlot.Earpiece: return "Headsets";
                case EquipmentSlot.Eyewear: return "Glasses";
                case EquipmentSlot.TacticalVest: return "Rigs";
                case EquipmentSlot.ArmorVest: return "Armour";
                case EquipmentSlot.Backpack: return "Backpacks";
                default: return slot.ToString();
            }
        }

        private static string[] FilterOptions() => new[] { "All", "Mods only", "Vanilla only" }.Concat(_mods.Where(m => m != Vanilla)).ToArray();

        private static bool Passes(string mod)
        {
            switch (_filter)
            {
                case 0: return true;
                case 1: return mod != Vanilla;
                case 2: return mod == Vanilla;
                default:
                    var mods = _mods.Where(m => m != Vanilla).ToList();
                    int at = _filter - 3;
                    return at >= mods.Count || mods[at] == mod;
            }
        }

        private static int ModRank(string mod)
        {
            if (mod == Matching)
            {
                return -1;
            }
            int i = _mods.IndexOf(mod);
            return i < 0 ? int.MaxValue : i;
        }

        private static List<Entry> Listed()
        {
            IEnumerable<Entry> all;
            switch (_kind)
            {
                case 1: all = Pieces(EBodyModelPart.Head, LookIcons.Framing.Head); break;
                case 2: all = Pieces(EBodyModelPart.Body, LookIcons.Framing.Upper); break;
                case 3: all = Pieces(EBodyModelPart.Hands, LookIcons.Framing.Full); break;
                case 4: all = Pieces(EBodyModelPart.Feet, LookIcons.Framing.Lower); break;
                case GearKind: all = GearList(); break;
                default: all = _outfits; break;
            }
            var slots = PreviewGear.GearSlots;
            if (_kind == GearKind && _slot > 0 && _slot <= slots.Length)
            {
                all = all.Where(e => e.Slot == slots[_slot - 1]);
            }
            // Gear that shares a word with the shown outfit's modded pieces (minhee_backpack for minhee_head), at the top.
            var matching = Enumerable.Empty<Entry>();
            if (_kind == GearKind)
            {
                var keys = MatchKeys();
                if (keys.Count > 0)
                {
                    matching = all.Where(e => e.Words != null && e.Words.Overlaps(keys)).Select(e => new Entry
                    {
                        Name = e.Name, Mod = Matching, File = e.File, Slot = e.Slot, Gear = e.Gear, Words = e.Words, Time = e.Time, Bundle = e.Bundle,
                    }).ToList();
                }
            }
            all = all.Where(e => Passes(e.Mod)).Concat(matching).Where(PassesSupport);
            if (_query.Length > 0)
            {
                var words = _query.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                all = all.Where(e => words.All(w => Has(e.Name, w) || Has(e.File, w) || Has(e.Mod, w)));
            }
            // Grouped by mod, newest mod first and the game's own last, so each mod sits under its own divider.
            var byMod = all.OrderBy(e => ModRank(e.Mod));
            switch (_sort)
            {
                case 1: return byMod.ThenByDescending(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
                case 2: return byMod.ThenBy(e => e.File, StringComparer.OrdinalIgnoreCase).ToList();
                case 3: return byMod.ThenByDescending(e => e.Time).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
                default: return byMod.ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }

        /// <summary>The first name word of each modded piece the look shows (minhee for minhee_head).</summary>
        private static HashSet<string> MatchKeys()
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var now = Now();
            if (now == null)
            {
                return keys;
            }
            foreach (var id in now.Values)
            {
                if (PieceById.TryGetValue(id, out var piece) && piece.Mod != Vanilla)
                {
                    var first = WordsOf(piece.File).FirstOrDefault();
                    if (first != null)
                    {
                        keys.Add(first);
                    }
                }
            }
            return keys;
        }

        /// <summary>The words of a name that say what it is (not which part, not a number), in order, lower case.</summary>
        private static List<string> WordsOf(string text) =>
            (text ?? "").Split(new[] { '_', ' ', '-', '.' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(w => w.ToLowerInvariant())
                .Where(w => w.Length >= 3 && !PartWords.Contains(w) && !w.All(char.IsDigit))
                .ToList();

        /// <summary>Every piece of gear the game has, by slot, once; which mod's bundle holds each.</summary>
        private static List<Entry> GearList()
        {
            if (_gear != null)
            {
                return _gear;
            }
            var profile = PageTabs.Page?.ShownProfile();
            if (profile == null)
            {
                return new List<Entry>();
            }
            _gear = new List<Entry>();
            var seen = new HashSet<MongoID>();
            foreach (var kv in PreviewGear.AllGear(profile))
            {
                var t = kv.Value;
                if (!seen.Add(t._id))
                {
                    continue;
                }
                string path = t.Prefab.path.Replace('\\', '/');
                string file = Path.GetFileNameWithoutExtension(path);
                string mod = Vanilla;
                var time = DateTime.MinValue;
                if (BundleMods.TryGetValue(path, out var found))
                {
                    mod = found.Mod;
                    time = found.Time;
                }
                var words = new HashSet<string>(WordsOf(file).Concat(WordsOf(t._name)), StringComparer.OrdinalIgnoreCase);
                _gear.Add(new Entry { Name = NameOf(t._id, t._name, file), Mod = mod, File = file, Slot = kv.Key, Gear = t._id, Time = time, Words = words, Bundle = path });
            }
            // Mods that only add gear join the Show list too, before the game's own.
            foreach (var mod in _gear.Select(e => e.Mod).Where(m => m != Vanilla && !_mods.Contains(m)).Distinct().ToList())
            {
                _mods.Insert(Math.Max(0, _mods.Count - 1), mod);
            }
            Plugin.Log.LogInfo($"Catalogue: {_gear.Count} pieces of gear, {_gear.Count(e => e.Mod != Vanilla)} from mods");
            return _gear;
        }

        private static bool Has(string text, string word) => text != null && text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0;

        private static IEnumerable<Entry> Pieces(EBodyModelPart part, LookIcons.Framing framing) =>
            _pieces.Where(p => p.Part == part).Select(p => new Entry
            {
                Name = p.Name,
                Mod = p.Mod,
                File = p.File,
                Framing = framing,
                Parts = { [p.Part] = p.Id },
                Hands = p.Part == EBodyModelPart.Hands ? p.Id : null,
                Time = p.Time,
            });

        private static Dictionary<EBodyModelPart, MongoID> PartsOf(BodyCustomization customization)
        {
            if (customization == null) return null;
            var parts = new Dictionary<EBodyModelPart, MongoID>();
            foreach (var kv in customization) parts[kv.Key] = kv.Value;
            return parts;
        }

        /// <summary>The look the page shows now: the look-only one, or what is worn.</summary>
        private static Dictionary<EBodyModelPart, MongoID> Now()
        {
            var page = PageTabs.Page;
            if (page == null)
            {
                return null;
            }
            if (!page.ShowingLook)
            {
                _look = null;
                _shown = "Worn outfit";
            }
            if (!page.ShowingChosenGear)
            {
                Chosen.Clear();
            }
            return _look ?? PartsOf(page.WornCustomization());
        }

        private static void UpdateGrid()
        {
            _list = Listed();
            for (int i = 0; i < KindTabs.Count; i++)
            {
                bool on = i == _kind;
                KindTabs[i].Back.color = on ? new Color(0.77f, 0.75f, 0.68f, 0.95f) : new Color(1f, 1f, 1f, 0.07f);
                KindTabs[i].Text.color = on ? new Color(0.08f, 0.08f, 0.08f, 1f) : new Color(0.77f, 0.75f, 0.68f, 1f);
            }
            var page = PageTabs.Page;
            if (_iconBase == null && page != null)
            {
                _iconBase = page.WornCustomization();
            }
            if (_bare == null && page != null)
            {
                _bare = page.BareEquipment();
            }
            BuildLines();
            if (_toTop && _content != null)
            {
                _toTop = false;
                _scroll.StopMovement();
                _content.anchoredPosition = Vector2.zero;
            }
            Place();
        }

        /// <summary>The list as lines: a divider where the mod changes, then that mod's tiles in rows.</summary>
        private static void BuildLines()
        {
            Lines.Clear();
            float y = 0f, row = _tile + TextRoom + Gap;
            int i = 0;
            while (i < _list.Count)
            {
                string mod = _list[i].Mod;
                int end = i;
                while (end < _list.Count && _list[end].Mod == mod)
                {
                    end++;
                }
                Lines.Add(new Line { Divider = true, Mod = mod, Count = end - i, Y = y, Height = DividerHeight });
                y += DividerHeight;
                for (int at = i; at < end; at += _cols)
                {
                    Lines.Add(new Line { Start = at, Count = Math.Min(_cols, end - at), Y = y, Height = row });
                    y += row;
                }
                i = end;
            }
            if (_content != null)
            {
                _content.sizeDelta = new Vector2(0f, y + Gap);
            }
        }

        /// <summary>
        /// Puts tiles and dividers on the lines in view (and one row past each edge); the rest of the pool is hidden, so a
        /// picture is only asked for once its tile comes near the view.
        /// </summary>
        /// <summary>The template in each of the player's own equipment slots now; null when no profile is to hand.</summary>
        private static Dictionary<EquipmentSlot, MongoID> RealGear()
        {
            try
            {
                var profile = PageTabs.Page?.OwnProfile(out _);
                var equipment = profile?.Inventory?.Equipment;
                if (equipment == null)
                {
                    return null;
                }
                var real = new Dictionary<EquipmentSlot, MongoID>();
                foreach (EquipmentSlot slot in Enum.GetValues(typeof(EquipmentSlot)))
                {
                    try
                    {
                        var item = equipment.GetSlot(slot)?.ContainedItem;
                        if (item != null)
                        {
                            real[slot] = item.TemplateId;
                        }
                    }
                    catch
                    {
                        // a slot this equipment does not have
                    }
                }
                return real;
            }
            catch
            {
                return null;
            }
        }

        private static void Place()
        {
            if (_content == null || _scroll == null || _scroll.viewport == null)
            {
                return;
            }
            float top = _content.anchoredPosition.y, height = _scroll.viewport.rect.height, margin = _tile + TextRoom;
            var now = Now();
            // With Equip on click, gear tiles light up for what the character really has equipped.
            var equipped = _wear && _kind == GearKind ? RealGear() : null;
            int tiles = 0, dividers = 0;
            foreach (var line in Lines)
            {
                if (line.Y + line.Height < top - margin || line.Y > top + height + margin)
                {
                    continue;
                }
                if (line.Divider)
                {
                    var d = DividerAt(dividers++);
                    d.Root.gameObject.SetActive(true);
                    d.Root.anchoredPosition = new Vector2(0f, -line.Y);
                    d.Name.text = line.Mod == Vanilla ? "THE GAME'S OWN" : line.Mod.ToUpperInvariant();
                    d.Count.text = $"{line.Count} {Kinds[_kind].ToLowerInvariant()}";
                    var countRt = (RectTransform)d.Count.transform;
                    countRt.anchoredPosition = new Vector2(d.Name.preferredWidth + 16f, 0f);
                    continue;
                }
                for (int c = 0; c < line.Count; c++)
                {
                    var entry = _list[line.Start + c];
                    var tile = TileAt(tiles++);
                    ((RectTransform)tile.transform).anchoredPosition = new Vector2(c * (_tile + Gap), -line.Y);
                    bool worn = entry.Gear != null
                        ? equipped != null ? equipped.TryGetValue(entry.Slot, out var realId) && realId == entry.Gear
                                           : Chosen.TryGetValue(entry.Slot, out var gearId) && gearId == entry.Gear
                        : now != null && entry.Parts.All(p => now.TryGetValue(p.Key, out var id) && id == p.Value);
                    tile.Show(entry, worn);
                }
            }
            for (int i = tiles; i < Tiles.Count; i++)
            {
                Tiles[i].Show(null, false);
            }
            for (int i = dividers; i < Dividers.Count; i++)
            {
                Dividers[i].Root.gameObject.SetActive(false);
            }
        }

        private static Tile TileAt(int i)
        {
            while (Tiles.Count <= i)
            {
                var tile = Tile.Make(_content, _tile, _style, Click);
                var rt = (RectTransform)tile.transform;
                rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
                rt.pivot = new Vector2(0f, 1f);
                rt.sizeDelta = new Vector2(_tile, _tile + TextRoom);
                Tiles.Add(tile);
            }
            return Tiles[i];
        }

        /// <summary>A mod's name over its tiles, its count beside it, and a faint rule across the rest of the line.</summary>
        private static (RectTransform Root, TMP_Text Name, TMP_Text Count) DividerAt(int i)
        {
            while (Dividers.Count <= i)
            {
                var root = NewRect("Divider", _content);
                root.anchorMin = new Vector2(0f, 1f);
                root.anchorMax = Vector2.one;
                root.pivot = new Vector2(0.5f, 1f);
                root.sizeDelta = new Vector2(0f, DividerHeight);
                var rule = NewRect("Rule", root);
                rule.anchorMin = new Vector2(0f, 0f);
                rule.anchorMax = new Vector2(1f, 0f);
                rule.pivot = new Vector2(0.5f, 0f);
                rule.sizeDelta = new Vector2(0f, 2f);
                rule.anchoredPosition = new Vector2(0f, 6f);
                var ruleImage = rule.gameObject.AddComponent<Image>();
                ruleImage.color = new Color(1f, 1f, 1f, 0.14f);
                ruleImage.raycastTarget = false;
                var name = Text(root, _style, _style.fontSize, "", TextAlignmentOptions.BottomLeft);
                var nameRt = (RectTransform)name.transform;
                nameRt.anchorMin = Vector2.zero;
                nameRt.anchorMax = new Vector2(0f, 1f);
                nameRt.pivot = new Vector2(0f, 0.5f);
                nameRt.sizeDelta = new Vector2(700f, -12f);
                nameRt.anchoredPosition = new Vector2(2f, 4f);
                name.fontStyle = FontStyles.Bold;
                name.color = new Color(0.81f, 0.8f, 0.75f, 1f);
                name.enableWordWrapping = false;
                var count = Text(root, _style, _style.fontSize - 5f, "", TextAlignmentOptions.BottomLeft);
                var countRt = (RectTransform)count.transform;
                countRt.anchorMin = Vector2.zero;
                countRt.anchorMax = new Vector2(0f, 1f);
                countRt.pivot = new Vector2(0f, 0.5f);
                countRt.sizeDelta = new Vector2(300f, -14f);
                count.color = new Color(1f, 1f, 1f, 0.45f);
                count.enableWordWrapping = false;
                Dividers.Add((root, name, count));
            }
            return Dividers[i];
        }

        private static void Click(Entry entry)
        {
            if (entry == null)
            {
                return;
            }
            var now = Now();
            if (now == null)
            {
                return;
            }
            if (entry.Gear != null)
            {
                ClickGear(entry);
                return;
            }
            var look = new Dictionary<EBodyModelPart, MongoID>(now);
            foreach (var part in entry.Parts)
            {
                look[part.Key] = part.Value;
            }
            // An upper brings its first-person hands, as its suite does.
            if (entry.Parts.TryGetValue(EBodyModelPart.Body, out var body) && HandsOf.TryGetValue(body, out var hands))
            {
                look[EBodyModelPart.Hands] = hands;
            }
            bool shown = false;
            try
            {
                // Gear picked in GEAR stays on through a new outfit.
                shown = Chosen.Count > 0 ? PageTabs.Page.ShowLookWithGear(look, Chosen) : PageTabs.Page.WearForLook(look);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Catalogue: {entry.Name} not shown: {ex}");
            }
            if (shown)
            {
                _look = look;
                _shown = entry.Name;
            }
            else
            {
                _shown = "nothing new (only in the menus, out of raid)";
            }
            Plugin.Log.LogInfo($"Catalogue: {(shown ? "showing" : "not showing")} {entry.Name} ({string.Join(", ", entry.Parts.Select(p => p.Key + " " + p.Value))})");
            if (shown && _wear)
            {
                Wear(entry);
            }
            Redraw();
        }

        /// <summary>A piece of gear on (or, clicked again, off) the shown look, on a clone of the equipment.</summary>
        private static void ClickGear(Entry entry)
        {
            bool off = Chosen.TryGetValue(entry.Slot, out var id) && id == entry.Gear;
            if (_wear && !off)
            {
                AskEquip(entry);
                Redraw();
                return;
            }
            if (off)
            {
                Chosen.Remove(entry.Slot);
            }
            else
            {
                Chosen[entry.Slot] = entry.Gear;
            }
            bool shown = false;
            try
            {
                if (Chosen.Count > 0)
                {
                    shown = PageTabs.Page.ShowLookWithGear(_look, Chosen);
                }
                else if (_look != null)
                {
                    shown = PageTabs.Page.WearForLook(_look);
                }
                else
                {
                    PageTabs.Page.WearReal();
                    shown = true;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Catalogue: {entry.Name} not shown: {ex}");
            }
            if (!shown)
            {
                Chosen.Clear();
                _shown = "nothing new (only in the menus, out of raid)";
            }
            Plugin.Log.LogInfo($"Catalogue: gear {(off ? "off" : "on")} {entry.Name} ({entry.Slot} {entry.Gear}); chosen {string.Join(", ", Chosen.Select(c => c.Key + " " + c.Value))}");
            Redraw();
        }

        /// <summary>
        /// Equip on click with gear: asks first, listing everything that will be deleted (the item in the slot and all
        /// inside it), and only on Yes asks Fem's server part to swap it. The game then applies the server's answer to
        /// the inventory as it does after a trade.
        /// </summary>
        private static void AskEquip(Entry entry)
        {
            if (_wearing)
            {
                _wearNote = "still busy with the last click, try again";
                return;
            }
            string why = null;
            var profile = PageTabs.Page?.OwnProfile(out why);
            if (profile == null)
            {
                _wearNote = $"{entry.Name}: not equipped, {why ?? "no character shown"}";
                return;
            }
            var ui = EFT.UI.ItemUiContext.Instance;
            if (ui == null)
            {
                _wearNote = $"{entry.Name}: not equipped, the game's windows are not ready";
                return;
            }
            Item old = null;
            try
            {
                old = profile.Inventory.Equipment.GetSlot(entry.Slot).ContainedItem;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Catalogue: slot {entry.Slot} not read: {ex.Message}");
            }
            var lines = new List<string>();
            int count = 0;
            if (old != null)
            {
                foreach (var item in old.GetAllItems())
                {
                    count++;
                    if (lines.Count < 30)
                    {
                        string name;
                        try
                        {
                            name = item.LocalizedName();
                        }
                        catch
                        {
                            name = item.TemplateId.ToString();
                        }
                        lines.Add((ReferenceEquals(item, old) ? "" : "   ") + name + (item.StackObjectsCount > 1 ? $" x{item.StackObjectsCount}" : ""));
                    }
                }
                if (count > lines.Count)
                {
                    lines.Add($"... and {count - lines.Count} more");
                }
            }
            string text = old == null
                ? $"Equip {entry.Name} to {entry.Slot}? The slot is empty, nothing will be deleted."
                : $"Items will be deleted and gear replaced, are you sure?\n\n{entry.Name} goes to {entry.Slot}. These {count} item(s) will be deleted for good:\n\n" + string.Join("\n", lines);
            if (_noAsk)
            {
                Plugin.Log.LogInfo($"Catalogue: equip without asking (don't ask again) {entry.Name} ({entry.Slot} {entry.Gear}), {count} item(s) to delete");
                Equip(entry, profile, count);
                return;
            }
            text += "\n\nTo stop this question until the game restarts, tick DON'T ASK AGAIN beside EQUIP ON CLICK.";
            Plugin.Log.LogInfo($"Catalogue: equip asked {entry.Name} ({entry.Slot} {entry.Gear}), {count} item(s) would be deleted");
            _wearNote = $"{entry.Name}: waiting for your answer";
            ui.ShowScrolledMessageWindow(text, () => Equip(entry, profile, count), () =>
            {
                _wearNote = $"{entry.Name}: not equipped, you said no";
                Plugin.Log.LogInfo($"Catalogue: equip declined {entry.Name}");
                Redraw();
            }, "EQUIP ON CLICK");
        }

        private static async void Equip(Entry entry, Profile profile, int expected)
        {
            if (_wearing)
            {
                _wearNote = "still busy with the last click, try again";
                return;
            }
            _wearing = true;
            try
            {
                string body = new JObject { ["Slot"] = entry.Slot.ToString(), ["Template"] = entry.Gear.ToString() }.ToString(Newtonsoft.Json.Formatting.None);
                string answer = await SPTushonka.Common.Http.RequestHandler.PostJsonAsync("/fem/equip", body);
                JObject root = null;
                try
                {
                    root = string.IsNullOrEmpty(answer) ? null : JObject.Parse(answer);
                }
                catch
                {
                }
                if (root == null)
                {
                    _wearNote = $"{entry.Name}: not equipped, Fem's server part did not answer (is it installed?)";
                }
                else if (!root.Value<bool>("ok"))
                {
                    _wearNote = $"{entry.Name}: not equipped, {root.Value<string>("error") ?? "the server said no"}";
                }
                else
                {
                    var changes = root["profileChanges"]?[profile.Id]?.ToString(Newtonsoft.Json.Formatting.None).ParseJsonTo<ProfileChanges>();
                    var session = TarkovApplication.Exist(out var app) ? (object)app.GetClientBackEndSession() as ClientBackendSession : null;
                    if (changes != null && session != null && session._profileUpdaters.TryGetValue(profile.Id, out var updater))
                    {
                        updater.UpdateProfile(changes);
                        Chosen.Remove(entry.Slot);
                        PageTabs.Page?.WearReal();
                        _wearNote = $"{entry.Name}: equipped, {root.Value<int>("deleted")} item(s) deleted";
                    }
                    else
                    {
                        _wearNote = $"{entry.Name}: equipped on the server; the menu shows it after the game reloads the profile";
                    }
                }
            }
            catch (Exception ex)
            {
                _wearNote = $"{entry.Name}: not equipped, see the log";
                Plugin.Log.LogError($"Catalogue: {entry.Name} not equipped: {ex}");
            }
            finally
            {
                _wearing = false;
            }
            Plugin.Log.LogInfo($"Catalogue: equip {_wearNote} (asked about {expected})");
            Redraw();
        }

        /// <summary>Wear what I click: the clicked piece's upper and lower go on the player's own character for real.</summary>
        private static async void Wear(Entry entry)
        {
            if (_wearing)
            {
                _wearNote = "still wearing the last click, try again";
                return;
            }
            _wearing = true;
            try
            {
                KeepOriginal();
                _wearNote = $"{entry.Name}: " + await PageTabs.Page.WearForReal(entry.Parts, HandsOf);
            }
            catch (Exception ex)
            {
                _wearNote = $"{entry.Name}: not worn, see the log";
                Plugin.Log.LogError($"Catalogue: {entry.Name} not worn: {ex}");
            }
            finally
            {
                _wearing = false;
            }
            Plugin.Log.LogInfo($"Catalogue: wear {_wearNote}");
            Redraw();
        }

        /// <summary>The real upper, lower and hands, kept before the first Equip on click so Restore can put them back.</summary>
        private static void KeepOriginal()
        {
            if (_original != null)
            {
                return;
            }
            var worn = PageTabs.Page.WornCustomization();
            if (worn == null)
            {
                return;
            }
            _original = new Dictionary<EBodyModelPart, MongoID>();
            foreach (var part in new[] { EBodyModelPart.Body, EBodyModelPart.Feet, EBodyModelPart.Hands, EBodyModelPart.Head })
            {
                if (worn.TryGetValue(part, out var id))
                {
                    _original[part] = id;
                }
            }
            Plugin.Log.LogInfo($"Catalogue: original clothes kept ({string.Join(", ", _original.Select(p => p.Key + " " + p.Value))})");
        }

        /// <summary>The upper, lower, hands and head worn before the first Equip on click, put back for real.</summary>
        private static async void Restore()
        {
            if (_original == null)
            {
                _wearNote = "nothing to restore: no clothes were worn from here since the game started";
                return;
            }
            if (_wearing)
            {
                _wearNote = "still wearing the last click, try again";
                return;
            }
            _wearing = true;
            try
            {
                var parts = _original.Where(p => p.Key != EBodyModelPart.Hands).ToDictionary(p => p.Key, p => p.Value);
                var hands = new Dictionary<MongoID, MongoID>();
                if (_original.TryGetValue(EBodyModelPart.Body, out var body) && _original.TryGetValue(EBodyModelPart.Hands, out var h))
                {
                    hands[body] = h;
                }
                string done = await PageTabs.Page.WearForReal(parts, hands);
                _wearNote = "original clothes: " + done;
                if (!done.StartsWith("not worn"))
                {
                    _original = null;
                }
            }
            catch (Exception ex)
            {
                _wearNote = "original clothes: not worn, see the log";
                Plugin.Log.LogError($"Catalogue: original clothes not worn: {ex}");
            }
            finally
            {
                _wearing = false;
            }
            Plugin.Log.LogInfo($"Catalogue: restore {_wearNote}");
            WearWorn();
            Redraw();
        }

        /// <summary>Takes every piece of gear picked here off the shown look (a look only: nothing worn or owned changes).</summary>
        private static void ClearGear()
        {
            if (Chosen.Count == 0)
            {
                _wearNote = "no gear picked here to clear";
                Redraw();
                return;
            }
            Chosen.Clear();
            try
            {
                if (_look != null)
                {
                    PageTabs.Page.WearForLook(_look);
                }
                else
                {
                    PageTabs.Page.WearReal();
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Catalogue: gear not cleared: {ex}");
            }
            _wearNote = "gear cleared";
            Plugin.Log.LogInfo("Catalogue: gear cleared");
            Redraw();
        }

        private static void WearWorn()
        {
            PageTabs.Page?.WearReal();
            _look = null;
            Chosen.Clear();
            _shown = "Worn outfit";
        }

        /// <summary>The picture a tile asks for: its look on the worn outfit, or the hands mesh.</summary>
        private static object IconFor(Entry entry)
        {
            if (entry.Gear != null)
            {
                if (!GearItems.TryGetValue(entry.Gear, out var item))
                {
                    item = PreviewGear.NewItem(entry.Gear);
                    GearItems[entry.Gear] = item;
                }
                return item != null ? ItemViewFactory.LoadItemIcon(item) : null;
            }
            if (entry.Hands != null)
            {
                return LookIcons.Hands(entry.Hands);
            }
            if (_iconBase == null || _bare == null)
            {
                return null;
            }
            var look = new BodyCustomization(_iconBase);
            foreach (var part in entry.Parts)
            {
                look[part.Key] = part.Value;
            }
            if (entry.Parts.TryGetValue(EBodyModelPart.Body, out var body) && HandsOf.TryGetValue(body, out var hands))
            {
                look[EBodyModelPart.Hands] = hands;
            }
            return LookIcons.Look(entry.Framing, look, _bare, entry.Mod == Vanilla);
        }

        // ---- tiles ----

        private sealed class Tile : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
        {

            public Tile(System.IntPtr pointer) : base(pointer) { }

            private Image _frame, _pic;
            private TMP_Text _name, _file, _wait, _tag;
            private Image _tagBack;
            private ReshapePage.RowTip _tagTip;
            private Entry _entry;
            private object _icon;
            private bool _worn, _hover, _asked;
            private Action<Entry> _click;

            internal static Tile Make(RectTransform parent, float size, TMP_Text style, Action<Entry> click)
            {
                var rt = NewRect("Tile", parent);
                var tile = rt.gameObject.AddComponent<Tile>();
                tile._click = click;
                tile._frame = rt.gameObject.AddComponent<Image>();
                var button = rt.gameObject.AddComponent<Button>();
                button.transition = Selectable.Transition.None;
                button.onClick.AddListener(() => tile._click?.Invoke(tile._entry));

                var inner = NewRect("Back", rt);
                Stretch(inner);
                inner.offsetMin = new Vector2(2f, 2f);
                inner.offsetMax = new Vector2(-2f, -2f);
                var back = inner.gameObject.AddComponent<Image>();
                back.color = new Color(0.06f, 0.07f, 0.07f, 0.92f);
                back.raycastTarget = false;

                var view = NewRect("View", inner);
                view.anchorMin = new Vector2(0f, 1f);
                view.anchorMax = new Vector2(1f, 1f);
                view.pivot = new Vector2(0.5f, 1f);
                view.sizeDelta = new Vector2(0f, size - 4f);
                view.anchoredPosition = Vector2.zero;
                view.gameObject.AddComponent<RectMask2D>();
                var pic = NewRect("Picture", view);
                Stretch(pic);
                tile._pic = pic.gameObject.AddComponent<Image>();
                tile._pic.preserveAspect = true;
                tile._pic.raycastTarget = false;
                tile._pic.enabled = false;
                tile._wait = Text(view, style, style.fontSize - 2f, "...", TextAlignmentOptions.Center);
                Stretch((RectTransform)tile._wait.transform);
                tile._wait.color = new Color(1f, 1f, 1f, 0.3f);

                // CCC's tag: small letters in the top right corner of the picture, on a dark strip that fits them.
                var tagBack = NewRect("CCC tag", view);
                tagBack.anchorMin = tagBack.anchorMax = tagBack.pivot = Vector2.one;
                tagBack.anchoredPosition = new Vector2(-3f, -3f);
                tile._tagBack = tagBack.gameObject.AddComponent<Image>();
                tile._tagBack.color = new Color(0f, 0f, 0f, 0.62f);
                // Raycast so the mouse over the tag shows what its letters mean; clicks still reach the tile.
                tile._tagBack.raycastTarget = true;
                tile._tagTip = tagBack.gameObject.AddComponent<ReshapePage.RowTip>();
                var fit = tagBack.gameObject.AddComponent<HorizontalLayoutGroup>();
                fit.padding = new RectOffset(4, 4, 0, 0);
                fit.childControlWidth = fit.childControlHeight = true;
                var fitter = tagBack.gameObject.AddComponent<ContentSizeFitter>();
                fitter.horizontalFit = fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
                tile._tag = Text(tagBack, style, Mathf.Max(11f, style.fontSize - 9f), "", TextAlignmentOptions.Center);
                tile._tag.fontStyle = FontStyles.Bold;
                tile._tag.richText = true;
                tile._tag.enableWordWrapping = false;
                tile._tag.raycastTarget = false;
                tile._tagBack.gameObject.SetActive(false);

                var nameClip = NewRect("NameClip", inner);
                nameClip.anchorMin = Vector2.zero;
                nameClip.anchorMax = new Vector2(1f, 0f);
                nameClip.pivot = new Vector2(0.5f, 0f);
                nameClip.sizeDelta = new Vector2(-10f, 34f);
                nameClip.anchoredPosition = new Vector2(0f, 26f);
                nameClip.gameObject.AddComponent<RectMask2D>();
                tile._name = Text(nameClip, style, style.fontSize - 3f, "", TextAlignmentOptions.TopLeft);
                Stretch((RectTransform)tile._name.transform);
                tile._name.enableWordWrapping = true;
                tile._name.overflowMode = TextOverflowModes.Ellipsis;
                tile._name.maxVisibleLines = 2;
                tile._name.lineSpacing = -12f;
                ShrinkToFit(tile._name, 0.7f);

                var fileClip = NewRect("FileClip", inner);
                fileClip.anchorMin = Vector2.zero;
                fileClip.anchorMax = new Vector2(1f, 0f);
                fileClip.pivot = new Vector2(0.5f, 0f);
                fileClip.sizeDelta = new Vector2(-10f, 24f);
                fileClip.anchoredPosition = new Vector2(0f, 2f);
                fileClip.gameObject.AddComponent<RectMask2D>();
                tile._file = Text(fileClip, style, style.fontSize - 6f, "", TextAlignmentOptions.BottomLeft);
                Stretch((RectTransform)tile._file.transform);
                tile._file.color = new Color(1f, 1f, 1f, 0.45f);
                tile._file.enableWordWrapping = true;
                tile._file.overflowMode = TextOverflowModes.Ellipsis;
                tile._file.maxVisibleLines = 2;
                tile._file.lineSpacing = -14f;
                tile._file.alignment = TextAlignmentOptions.TopLeft;
                ShrinkToFit(tile._file, 0.75f);
                return tile;
            }

            internal void Show(Entry entry, bool worn)
            {
                gameObject.SetActive(entry != null);
                if (entry != _entry)
                {
                    _entry = entry;
                    _icon = null;
                    _asked = false;
                    _pic.enabled = false;
                    _pic.sprite = null;
                }
                _worn = worn;
                if (entry != null)
                {
                    string letters = CccSupport.Installed ? SupportOf(entry) : "";
                    string tag = CccSupport.Tag(letters);
                    _tag.text = tag;
                    _tagTip.Text = CccSupport.Explain(letters);
                    _tagBack.gameObject.SetActive(tag.Length > 0);
                    string file = entry.Mod == Vanilla ? entry.File : $"{entry.File}  ·  {entry.Mod}";
                    // Said on the tile before the click: with Equip on click on, a head that cannot be saved is only shown.
                    if (_wear && entry.Parts.TryGetValue(EBodyModelPart.Head, out var head) && PageTabs.Page?.HeadBlock(head) != null)
                    {
                        file = (entry.Parts.Count == 1 ? "<color=#d9a34a>LOOK ONLY</color>  ·  " : "<color=#d9a34a>HEAD LOOK ONLY</color>  ·  ") + file;
                    }
                    if (_name.text != entry.Name || _file.text != file)
                    {
                        _name.text = entry.Name;
                        _file.text = file;
                    }
                }
                Paint();
            }

            private void Paint()
            {
                _frame.color = _worn ? new Color(0.85f, 0.77f, 0.45f, 1f) : _hover ? new Color(1f, 1f, 1f, 0.35f) : new Color(1f, 1f, 1f, 0.1f);
                _name.color = _worn ? new Color(0.93f, 0.85f, 0.55f, 1f) : new Color(0.9f, 0.9f, 0.88f, 1f);
            }

            public void OnPointerEnter(PointerEventData eventData)
            {
                _hover = true;
                Paint();
            }

            public void OnPointerExit(PointerEventData eventData)
            {
                _hover = false;
                Paint();
            }

            private void Update()
            {
                if (_entry == null)
                {
                    return;
                }
                // Asked for only once the tile is on screen, and again each frame until the maker takes the request.
                if (!_asked)
                {
                    _icon = IconFor(_entry);
                    _asked = _icon != null;
                }
                var sprite = _icon is ItemIcon look ? look.Sprite : _icon is ClothingIcon hands ? hands.Sprite : null;
                if (sprite != null && _pic.sprite != sprite)
                {
                    _pic.sprite = sprite;
                    _pic.enabled = true;
                }
                _wait.enabled = !_pic.enabled;
            }
        }

        private static TMP_Text Text(Transform parent, TMP_Text style, float size, string text, TextAlignmentOptions align)
        {
            var rt = NewRect("Text", parent);
            var tmp = rt.gameObject.AddComponent<TextMeshProUGUI>();
            tmp.font = style.font;
            tmp.fontSize = size;
            tmp.color = style.color;
            tmp.alignment = align;
            tmp.raycastTarget = false;
            tmp.text = text;
            return tmp;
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
            rt.offsetMin = rt.offsetMax = Vector2.zero;
        }

        // ---- what the game knows, and which mod each piece came from ----

        private static void Scan()
        {
            var pieces = new List<Piece>();
            var byId = new Dictionary<MongoID, Piece>();
            HandsOf.Clear();
            PieceById.Clear();
            BundleMods.Clear();
            _gear = null;
            if (!Singleton<CustomizationSolver>.Instantiated)
            {
                _pieces = pieces;
                _outfits = new List<Entry>();
                _mods = new List<string>();
                _scanNote = "The game's clothing list is not loaded yet.";
                return;
            }
            var solver = Singleton<CustomizationSolver>.Instance;
            foreach (var kv in solver._customizationClothingTemplates.ToManagedDictionary().Concat(solver._headTemplates.ToManagedDictionary().Select(h => new KeyValuePair<MongoID, CustomizationClothing>(h.Key, h.Value))))
            {
                // Pieces with no model (placeholders such as "BodyParts") cannot be shown, nor can the game's category
                // nodes ("Head", the parent of every head), which point at a model file that does not exist.
                var c = kv.Value;
                if (c == null || c.Category == ECustomizationItemCategory.Node || byId.ContainsKey(kv.Key) || string.IsNullOrEmpty(c.Prefab?.path) ||
                    (c.BodyPart != EBodyModelPart.Head && c.BodyPart != EBodyModelPart.Body && c.BodyPart != EBodyModelPart.Feet && c.BodyPart != EBodyModelPart.Hands))
                {
                    continue;
                }
                string fileName = Path.GetFileNameWithoutExtension(c.Prefab.path);
                var piece = new Piece { Id = kv.Key, Part = c.BodyPart, Mod = Vanilla, Name = NameOf(kv.Key, c.Name, fileName), File = fileName, Bundle = c.Prefab.path };
                byId[kv.Key] = piece;
                pieces.Add(piece);
                PieceById[kv.Key] = piece;
            }
            foreach (var suite in solver._customizationSuiteTemplates.Values.OfType<UpperBodySuit>())
            {
                if (!HandsOf.ContainsKey(suite.Body) && solver._customizationClothingTemplates.ContainsKey(suite.Hands))
                {
                    HandsOf[suite.Body] = suite.Hands;
                }
            }

            var times = new Dictionary<string, DateTime>();
            int read = 0, unreadable = 0;
            string mods = FindModsDir();
            if (mods != null)
            {
                var ids = byId.ToDictionary(p => p.Key.ToString(), p => p.Value, StringComparer.OrdinalIgnoreCase);
                foreach (var dir in Directory.GetDirectories(mods))
                {
                    string mod = Path.GetFileName(dir);
                    ReadBundles(dir, mod);
                    foreach (var file in JsonFiles(Path.Combine(dir, "db", "CustomClothing")))
                    {
                        try
                        {
                            var root = JToken.Parse(System.IO.File.ReadAllText(file));
                            foreach (var e in Entries(root))
                            {
                                var upper = Claim(ids, (string)e["topId"], mod);
                                Claim(ids, (string)e["bottomId"], mod);
                                var hands = Claim(ids, (string)e["handsId"], mod);
                                if (upper != null && hands != null && !HandsOf.ContainsKey(upper.Id))
                                {
                                    HandsOf[upper.Id] = hands.Id;
                                }
                            }
                            read++;
                        }
                        catch (Exception ex)
                        {
                            unreadable++;
                            Plugin.Log.LogWarning($"Catalogue: {mod}: {Path.GetFileName(file)} not read: {ex.Message}");
                        }
                    }
                    foreach (var file in JsonFiles(Path.Combine(dir, "db", "CustomHeads")))
                    {
                        try
                        {
                            if (JToken.Parse(System.IO.File.ReadAllText(file)) is JObject heads)
                            {
                                foreach (var head in heads.Properties())
                                {
                                    Claim(ids, head.Name, mod);
                                }
                            }
                            read++;
                        }
                        catch (Exception ex)
                        {
                            unreadable++;
                            Plugin.Log.LogWarning($"Catalogue: {mod}: {Path.GetFileName(file)} not read: {ex.Message}");
                        }
                    }
                    if (pieces.Any(p => p.Mod == mod))
                    {
                        times[mod] = NewestFile(dir);
                        foreach (var p in pieces.Where(p => p.Mod == mod))
                        {
                            p.Time = BundleTime(dir, p.Bundle, times[mod]);
                        }
                    }
                }
            }
            _mods = times.OrderByDescending(t => t.Value).Select(t => t.Key).ToList();
            _mods.Add(Vanilla);
            _pieces = pieces;
            _outfits = Sets(pieces);
            _filter = Mathf.Clamp(_filter, 0, FilterOptions().Length - 1);
            _scanNote = mods == null ? "No server mods folder found, so every piece shows as Vanilla." : unreadable > 0 ? $"{unreadable} mod file(s) could not be read." : "";
            Plugin.Log.LogInfo($"Catalogue: {pieces.Count} pieces, {_outfits.Count} full sets, {_mods.Count - 1} clothing mods ({read} files read, {unreadable} not)");
        }

        private static readonly HashSet<string> PartWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "eft", "head", "heads", "upper", "lower", "top", "bottom", "hands", "hand", "arms", "pants", "legs", "body", "torso", "feet",
        };

        /// <summary>A name or file name without the words that only say which part it is.</summary>
        private static string Stem(string text, char split) =>
            string.Join(split.ToString(), (text ?? "").Split(new[] { split, ' ', '_' }, StringSplitOptions.RemoveEmptyEntries).Where(w => !PartWords.Contains(w)));

        /// <summary>A mod's head, upper and lower that share one name once the part words are left out, as one outfit.</summary>
        private static List<Entry> Sets(List<Piece> pieces)
        {
            var sets = new List<Entry>();
            foreach (var group in pieces.Where(p => p.Mod != Vanilla && p.Part != EBodyModelPart.Hands).GroupBy(p => (p.Mod, Stem(p.File, '_').ToLowerInvariant())))
            {
                var head = group.FirstOrDefault(p => p.Part == EBodyModelPart.Head);
                var upper = group.FirstOrDefault(p => p.Part == EBodyModelPart.Body);
                var lower = group.FirstOrDefault(p => p.Part == EBodyModelPart.Feet);
                if (head == null || upper == null || lower == null || group.Key.Item2.Length == 0)
                {
                    continue;
                }
                var set = new Entry { Mod = group.Key.Mod, Name = Stem(head.Name, ' '), File = Stem(head.File, '_'), Framing = LookIcons.Framing.Full };
                if (set.Name.Length == 0)
                {
                    set.Name = head.Name;
                }
                set.Parts[EBodyModelPart.Head] = head.Id;
                set.Parts[EBodyModelPart.Body] = upper.Id;
                set.Parts[EBodyModelPart.Feet] = lower.Id;
                set.Time = new[] { head.Time, upper.Time, lower.Time }.Max();
                sets.Add(set);
            }
            return sets;
        }

        private static Piece Claim(Dictionary<string, Piece> ids, string id, string mod)
        {
            if (id == null || !ids.TryGetValue(id, out var piece))
            {
                return null;
            }
            piece.Mod = mod;
            return piece;
        }

        private static IEnumerable<JToken> Entries(JToken root) =>
            root is JArray a ? a.Children() : root is JObject o ? o.Properties().Select(p => p.Value) : Enumerable.Empty<JToken>();

        private static string NameOf(MongoID id, string fallback, string file)
        {
            string found = NameOf(id, fallback);
            // A mod without a name for its piece leaves the id (or "<id>_name"): the file's name says more.
            return !string.IsNullOrEmpty(file) && found.IndexOf(id.ToString(), StringComparison.OrdinalIgnoreCase) >= 0 ? file : found;
        }

        private static string NameOf(MongoID id, string fallback)
        {
            string key = id + " Name";
            string name = null;
            try
            {
                name = key.Localized();
            }
            catch
            {
            }
            return string.IsNullOrWhiteSpace(name) || name == key ? (string.IsNullOrWhiteSpace(fallback) ? id.ToString() : fallback) : name;
        }

        private static string FindModsDir()
        {
            foreach (var server in new[] { "SPT_Runtime", "SPT", "" })
            {
                var dir = Path.Combine(BepInEx.Paths.GameRootPath, server, "user", "mods");
                if (Directory.Exists(dir))
                {
                    return dir;
                }
            }
            return null;
        }

        private static IEnumerable<string> JsonFiles(string dir) =>
            Directory.Exists(dir) ? Directory.GetFiles(dir, "*.json", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase) : Enumerable.Empty<string>();

        /// <summary>When a piece's bundle was installed: its file in the mod's bundles folder, else the mod's newest file.</summary>
        private static DateTime BundleTime(string dir, string bundle, DateTime fallback)
        {
            try
            {
                if (!string.IsNullOrEmpty(bundle))
                {
                    var file = Path.Combine(dir, "bundles", bundle.Replace('/', Path.DirectorySeparatorChar));
                    if (System.IO.File.Exists(file))
                    {
                        return System.IO.File.GetLastWriteTime(file);
                    }
                }
            }
            catch
            {
            }
            return fallback;
        }

        /// <summary>Notes each bundle file the mod holds, so gear can be told apart by the mod whose bundle it uses.</summary>
        private static void ReadBundles(string dir, string mod)
        {
            var bundles = Path.Combine(dir, "bundles");
            if (!Directory.Exists(bundles))
            {
                return;
            }
            try
            {
                foreach (var f in Directory.EnumerateFiles(bundles, "*.bundle", SearchOption.AllDirectories))
                {
                    string key = f.Substring(bundles.Length + 1).Replace('\\', '/');
                    if (!BundleMods.ContainsKey(key))
                    {
                        BundleMods[key] = (mod, System.IO.File.GetLastWriteTime(f));
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"Catalogue: {mod}: bundles not read: {ex.Message}");
            }
        }

        /// <summary>When the mod was last built or installed: its newest file in db and bundles.</summary>
        private static DateTime NewestFile(string dir)
        {
            var t = Directory.GetLastWriteTime(dir);
            foreach (var sub in new[] { "db", "bundles" })
            {
                var d = Path.Combine(dir, sub);
                if (!Directory.Exists(d))
                {
                    continue;
                }
                try
                {
                    foreach (var f in Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
                    {
                        var ft = System.IO.File.GetLastWriteTime(f);
                        if (ft > t)
                        {
                            t = ft;
                        }
                    }
                }
                catch
                {
                }
            }
            return t;
        }
    }
}
