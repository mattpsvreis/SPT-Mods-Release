// 0.2.0 Faces menu, the data side: which clip each face plays for each state (chosen per face, saved), and the menu's
// preview (a state forced on the faces the menu is showing, so a change shows at once on the body).
// A face is known by its Face_Bones header's source text (e.g. "cha100_10 (Ashley), RE Engine Head"); every head built
// from the same clips file shares its choices.
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ComplicatedCharactersCore.Faces
{
    internal static class FaceChoices
    {
        // face -> state -> clip name; a state not listed plays its own clips, as before 0.2.0
        static Dictionary<string, Dictionary<string, string>> _map;
        public static int Generation;   // goes up on every change: faces pick their clip again
        /// <summary>CCC 0.4.4: the choice "None": no expression clip, the model's own face (blinks still play on it).</summary>
        public const string None = "<none>";

        static string FilePath => Path.Combine(BepInEx.Paths.ConfigPath, FacesPlugin.Guid + ".clips.json");

        static Dictionary<string, Dictionary<string, string>> Map
        {
            get
            {
                if (_map != null) return _map;
                _map = new Dictionary<string, Dictionary<string, string>>();
                try
                {
                    if (File.Exists(FilePath))
                        _map = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(File.ReadAllText(FilePath))
                               ?? new Dictionary<string, Dictionary<string, string>>();
                }
                catch (Exception e) { FacesPlugin.Log.LogWarning($"clip choices not read ({FilePath}): {e.Message}; starting empty"); }
                return _map;
            }
        }

        // CCC 1.0.6: a face's own default for a state, played while nothing is chosen for it in the menu (its "Default").
        // A face here is matched by the start of its source text; the clip only if the face holds it.
        static readonly (string face, string state, string clip)[] Defaults =
        {
            ("cha800_10 (Ada", "idle", "cha100_10_neutral_loop_facial"),   // RE4 Ada: neutral, not the relax clip
        };

        /// <summary>The face's own default clip for this state, or null when it has none (it then plays the state's clips).</summary>
        public static FaceClip Default(FaceData d, string state)
        {
            var src = d?.Header?.source;
            if (src == null || state == null) return null;
            foreach (var (face, st, clip) in Defaults)
                if (st == state && src.StartsWith(face, StringComparison.OrdinalIgnoreCase))
                    foreach (var c in d.Clips) if (c.Info.name == clip) return c;
            return null;
        }

        public static string Get(string face, string state) =>
            face != null && state != null && Map.TryGetValue(face, out var m) && m.TryGetValue(state, out var c) ? c : null;

        public static void Set(string face, string state, string clip)
        {
            if (face == null || state == null) return;
            if (!Map.TryGetValue(face, out var m)) Map[face] = m = new Dictionary<string, string>();
            if (string.IsNullOrEmpty(clip)) m.Remove(state); else m[state] = clip;
            if (m.Count == 0) Map.Remove(face);
            Generation++;
            Save();
        }

        public static void Clear(string face)
        {
            if (face == null || !Map.Remove(face)) return;
            Generation++;
            Save();
        }

        static void Save()
        {
            try
            {
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, System.Text.Json.JsonSerializer.Serialize(Map, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                if (File.Exists(FilePath)) File.Delete(FilePath);
                File.Move(tmp, FilePath);
            }
            catch (Exception e) { FacesPlugin.Log.LogWarning("clip choices not saved: " + e.Message); }
        }
    }

    /// <summary>The menu's preview: a state forced on the faces it shows (the Reshape page's body, or with no page the own
    /// player's and the menus' faces of the chosen face). Null state = the game picks, as without the menu.</summary>
    internal static class FacePreview
    {
        public static string State;          // null: live
        public static Transform Root;        // the body shown on the Reshape page; null = by Face (own window)
        public static string Face;           // the face the own window edits
        public static int Generation;        // goes up on every change: shown faces start their clip again
        public static bool WindowOpen;       // the own window is open (it shows Face)
        public static FaceClip Snap;         // a face the menu shows holds this clip at SnapT for one frame (expression tiles' pictures)
        public static float SnapT;

        public static void Set(string state) { State = state; Generation++; }
        public static void Restart() => Generation++;

        public static void Stop()
        {
            if (State == null && Root == null) return;
            State = null; Root = null; Generation++;
        }

        /// <summary>Whether the menu is looking at this face now.</summary>
        public static bool Shows(FaceRig rig)
        {
            if (rig == null) return false;
            if (Root != null) return rig.transform.IsChildOf(Root);
            return WindowOpen && Face != null && Face == rig.Face && rig.OwnOrMenu;
        }
    }
}
