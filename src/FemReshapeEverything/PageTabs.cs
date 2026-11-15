using System;
using System.Collections.Generic;
using System.Linq;
using EFT;
using UnityEngine;

namespace FemReshapeEverything
{
    /// <summary>
    /// Lets another plugin add its own section tab to the RESHAPE page, after Fem Reshape's own. Made to be reached by
    /// reflection from a soft dependency: every member is public and static, and takes only Unity, EFT and System types.
    /// A tab registered after the page was made shows the next time the page opens.
    /// </summary>
    public static class PageTabs
    {
        /// <summary>Goes up only if a member here changes in a way that breaks callers.</summary>
        public const int ApiVersion = 1;

        /// <summary>
        /// The page's frame (sidebar of pages in groups, EVERYDAY / ALL / CHANGED views, folding sections, a help panel):
        /// 1 from Fem Reshape 0.6.0. RegisterPage, Advanced, OffWhen and RowDefault are there from 1 on.
        /// </summary>
        public const int FrameVersion = 1;

        internal sealed class Entry
        {
            public string Id, Label, Group;
            public Action<RectTransform> Build;
            public Action<PlayerBody> BodyChanged;
            public Action Closed;
            public Action Reset;
        }

        internal static readonly List<Entry> Entries = new List<Entry>();

        /// <summary>Goes up whenever a tab is added or removed; the page is made again when it opens with a new one.</summary>
        internal static int Generation { get; private set; }

        /// <summary>The page is made again the next time it opens (its tabs are the same but which show changed).</summary>
        internal static void Touch() => Generation++;

        /// <summary>
        /// Adds a tab, or replaces the one with the same id. build is given the section's empty list area once, when the page
        /// is made: fill it with the row helpers below, or lay rows out in it from the top yourself (it has a vertical
        /// layout with Fem's label room on its left, as Fem's own sections do; a row of your own needs a LayoutElement with
        /// a preferredWidth, 696 as Fem's rows, or it is laid out zero wide). bodyChanged is
        /// called with the body the page shows whenever that body changes or is dressed differently, and with null when it
        /// is gone. closed is called
        /// when the page is hidden. Any of the three may be null; an exception from one is logged and the page goes on.
        /// </summary>
        public static void Register(string id, string label, Action<RectTransform> build, Action<PlayerBody> bodyChanged, Action closed) =>
            RegisterPage(id, null, label, build, bodyChanged, closed);

        /// <summary>
        /// As Register, for a page of the frame: group is the sidebar heading it is listed under (one per mod, as
        /// "COMPLICATED CHARACTERS CORE"; pages with the same group are listed together, in the order registered), label
        /// its name there and its title. Unlike a tab from Register, a page's rows are laid out by the frame: each Header
        /// starts a section that folds and counts its rows, the rows named in Advanced fold under "Show N more" in the
        /// EVERYDAY view, and rows given a RowDefault count as changed and reset with their section's RESET. A page with no
        /// group is shown as a tab from Register is.
        /// </summary>
        public static void RegisterPage(string id, string group, string label, Action<RectTransform> build, Action<PlayerBody> bodyChanged, Action closed)
        {
            if (string.IsNullOrEmpty(id))
            {
                throw new ArgumentException("A tab needs an id", nameof(id));
            }
            var old = Entries.FirstOrDefault(e => e.Id == id);
            Entries.RemoveAll(e => e.Id == id);
            if (!Seen.Contains(id))
            {
                Seen.Add(id);
            }
            // A page registered again (after Unregister) goes back to where it was first listed.
            int rank = Seen.IndexOf(id);
            int at = Entries.Count(e => Seen.IndexOf(e.Id) < rank);
            Entries.Insert(at, new Entry
            {
                Id = id,
                Label = string.IsNullOrEmpty(label) ? id : label,
                Build = build,
                BodyChanged = bodyChanged,
                Closed = closed,
                Reset = old?.Reset,
                Group = string.IsNullOrEmpty(group) ? null : group,
            });
            Generation++;
            Plugin.Log.LogInfo($"Reshape page: tab \"{id}\" registered");
        }

        // Every id ever registered, in first-registered order.
        private static readonly List<string> Seen = new List<string>();

        /// <summary>
        /// What the page's Default button does while the tab is shown: put the tab's own values back to their defaults.
        /// Without one, Default is greyed out on the tab. May be called before or after Register; the page's rows are read
        /// again after it.
        /// </summary>
        public static void OnDefault(string id, Action reset)
        {
            var entry = Entries.FirstOrDefault(e => e.Id == id);
            if (entry != null)
            {
                entry.Reset = reset;
            }
            else
            {
                PendingResets[id] = reset;
            }
        }

        private static readonly Dictionary<string, Action> PendingResets = new Dictionary<string, Action>();

        internal static Action ResetOf(string id)
        {
            var entry = Entries.FirstOrDefault(e => e.Id == id);
            if (entry?.Reset != null)
            {
                return entry.Reset;
            }
            return PendingResets.TryGetValue(id, out var reset) ? reset : null;
        }

        private static readonly Dictionary<string, string[]> AdvancedRows = new Dictionary<string, string[]>();
        private static readonly Dictionary<string, Func<bool>> OffChecks = new Dictionary<string, Func<bool>>();

        /// <summary>
        /// The page's advanced rows, by the start of their names (as the name given to Slider, Choice and the rest): in the
        /// EVERYDAY view they fold under "Show N more" at the end of their section unless changed. Replaces the page's list;
        /// null or empty: every row shows. May be called before or after RegisterPage.
        /// </summary>
        public static void Advanced(string id, string[] namePrefixes)
        {
            if (namePrefixes == null || namePrefixes.Length == 0)
            {
                AdvancedRows.Remove(id);
            }
            else
            {
                AdvancedRows[id] = namePrefixes.ToArray();
            }
        }

        internal static string[] AdvancedOf(string id) => id != null && AdvancedRows.TryGetValue(id, out var list) ? list : null;

        /// <summary>When the page's system is off: its sidebar entry then says OFF (its settings are kept). Read twice a second while the page shows; null: never off.</summary>
        public static void OffWhen(string id, Func<bool> off)
        {
            if (off == null)
            {
                OffChecks.Remove(id);
            }
            else
            {
                OffChecks[id] = off;
            }
        }

        internal static bool IsOff(string id)
        {
            if (id == null || !OffChecks.TryGetValue(id, out var off))
            {
                return false;
            }
            try
            {
                return off();
            }
            catch
            {
                return false;
            }
        }

        internal sealed class RowState
        {
            public Func<bool> Changed;
            public Action Reset;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RectTransform, RowState> RowStates =
            new System.Runtime.CompilerServices.ConditionalWeakTable<RectTransform, RowState>();

        /// <summary>
        /// For a row a helper above returned: changed says whether its value differs from its default (the row then
        /// counts in the page's and its section's "N changed", shows in CHANGED, and never folds away), and reset puts it
        /// back (its section's RESET). Rows without one count as settings that never change.
        /// </summary>
        public static void RowDefault(RectTransform row, Func<bool> changed, Action reset)
        {
            if (row == null)
            {
                return;
            }
            RowStates.Remove(row);
            RowStates.Add(row, new RowState { Changed = changed, Reset = reset });
        }

        internal static RowState RowStateOf(RectTransform row) => row != null && RowStates.TryGetValue(row, out var state) ? state : null;

        /// <summary>
        /// Takes a tab off the page from the next time it opens (an open page keeps it until then); false if no tab had that
        /// id. Registered again with the same id, it comes back in its first place.
        /// </summary>
        public static bool Unregister(string id)
        {
            bool had = Entries.RemoveAll(e => e.Id == id) > 0;
            if (had)
            {
                Generation++;
            }
            return had;
        }

        /// <summary>The body the RESHAPE page shows now, live; null while the page is closed.</summary>
        public static PlayerBody ActiveBody => ReshapePreview.ActiveBody;

        // Rows made with the page's own controls, laid out as Fem's sections are (labels on the left). Each takes the area
        // a tab's build was given and returns the row. get, options and text are read again on Refresh, and whenever the
        // page refreshes itself; set is not called while the page is locked. Presets, Undo and Default leave these values
        // alone: they belong to the plugin that made the tab.

        internal static ReshapePage Page;

        private static ReshapePage PageOf(RectTransform area) =>
            Page ?? throw new InvalidOperationException("The RESHAPE page is not made yet: make rows from a tab's build");

        public static RectTransform Header(RectTransform area, string text) => PageOf(area).PluginHeader(area, text);

        public static RectTransform Note(RectTransform area, Func<string> text) => PageOf(area).PluginNote(area, text);

        public static RectTransform Choice(RectTransform area, string name, string tip, Func<string[]> options, Func<int> get, Action<int> set) =>
            PageOf(area).PluginChoice(area, name, tip, options, get, set);

        public static RectTransform Slider(RectTransform area, string name, string tip, float min, float max, string format, Func<float> get, Action<float> set) =>
            PageOf(area).PluginSlider(area, name, tip, min, max, format, get, set);

        /// <summary>A row of buttons; after each one's action the tab's rows are read again.</summary>
        public static RectTransform Buttons(RectTransform area, string[] labels, Action[] actions) => PageOf(area).PluginButtons(area, labels, actions);

        /// <summary>Reads every row of the tab again, for when the plugin's own values changed.</summary>
        public static void Refresh(RectTransform area) => PageOf(area).Refresh(area);

        internal static void Call(Entry entry, string what, Action call)
        {
            try
            {
                call();
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Reshape page: tab \"{entry.Id}\" failed in {what}: {ex}");
            }
        }
    }
}
