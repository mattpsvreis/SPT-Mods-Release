// Test Box: see TestBox.cs. One class in several files.
using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;

namespace TestBox
{
    public partial class TestBox
    {
        // Saved looks (0.7.0): five slots in the settings file, each "name|entry=value;entry=value;...".
        private const int Slots = 5;
        private readonly ConfigEntry<string>[] _slots = new ConfigEntry<string>[Slots];
        private readonly string[] _slotName = new string[Slots];
        private ConfigEntryBase[] _lookEntries;

        private void BindLooks()
        {
            // what a look holds, in the order it is set again: the setup first, then the sliders it would write
            _lookEntries = new ConfigEntryBase[] { _setup, _sun, _sunPitch, _sunYaw, _fill, _ambient, _warmth, _shadows, _white, _grey, _custom, _size, _height, _ceiling, _grid, _flatBox, _effects, _mode };
            for (int i = 0; i < Slots; i++)
            {
                int slot = i;
                _slots[i] = Config.Bind("Looks", "Slot " + (i + 1), "", new ConfigDescription("A saved look: colour, size and light under a name. Save keeps the look as it is now; Load sets it again. Type a name before Save.",
                    null, new ConfigurationManagerAttributes { Order = 100 - i, HideDefaultButton = true, CustomDrawer = delegate { DrawSlot(slot); } }));
            }
        }

        private static string SlotName(string value, int i) { int bar = value.IndexOf('|'); return bar > 0 ? value.Substring(0, bar) : "Look " + (i + 1); }

        // drawn by the F12 menu in place of a text box: the name, Save, Load, Clear
        private void DrawSlot(int i)
        {
            string value = _slots[i].Value ?? "";
            bool has = value.IndexOf('|') >= 0;
            if (_slotName[i] == null) _slotName[i] = SlotName(value, i);
            _slotName[i] = GUILayout.TextField(_slotName[i], 40, GUILayout.ExpandWidth(true));
            if (GUILayout.Button("Save", GUILayout.Width(50f))) SaveLook(i);
            GUI.enabled = has;
            if (GUILayout.Button("Load", GUILayout.Width(50f))) LoadLook(i);
            if (GUILayout.Button("Clear", GUILayout.Width(50f))) { _slots[i].Value = ""; _slotName[i] = null; Logger.LogInfo("TestBox: looks: slot " + (i + 1) + " cleared"); }
            GUI.enabled = true;
        }

        private void SaveLook(int i)
        {
            string name = (_slotName[i] ?? "").Replace("|", " ").Replace(";", " ").Trim();
            if (name.Length == 0) name = "Look " + (i + 1);
            var parts = new List<string>();
            foreach (ConfigEntryBase e in _lookEntries)
            {
                if (e == _mode && _mode.Value == RoomMode.Off) continue;        // Off is not a look: the colour is kept only when the box is on
                parts.Add(e.Definition.Key + "=" + e.GetSerializedValue());
            }
            _slots[i].Value = name + "|" + string.Join(";", parts.ToArray());
            _slotName[i] = name;
            Logger.LogInfo("TestBox: looks: slot " + (i + 1) + " '" + name + "' saved (" + parts.Count + " entries" + (_mode.Value == RoomMode.Off ? ", without the colour: the box is off" : "") + ")");
        }

        // A look saved by an earlier version may name entries that are gone (Props, Light turntable, Source,
        // Strength, Floor): they are passed over.
        private void LoadLook(int i)
        {
            string value = _slots[i].Value ?? "";
            int bar = value.IndexOf('|');
            if (bar < 0) return;
            string name = value.Substring(0, bar);
            var saved = new Dictionary<string, string>();
            foreach (string part in value.Substring(bar + 1).Split(';')) { int eq = part.IndexOf('='); if (eq > 0) saved[part.Substring(0, eq)] = part.Substring(eq + 1); }
            int n = 0; string colourLeft = null;
            bool was = _applying; _applying = true;
            try
            {
                foreach (ConfigEntryBase e in _lookEntries)
                {
                    string v;
                    if (!saved.TryGetValue(e.Definition.Key, out v)) continue;
                    // a look does not switch the box on: while it is Off the colour is left for when you switch it on yourself
                    if (e == _mode && _mode.Value == RoomMode.Off) { colourLeft = v; continue; }
                    try { e.SetSerializedValue(v); n++; } catch (Exception x) { Logger.LogInfo("TestBox: looks: '" + e.Definition.Key + "' = '" + v + "' not set: " + x.Message); }
                }
            }
            finally { _applying = was; }
            _rebuild = true;
            Logger.LogInfo("TestBox: looks: slot " + (i + 1) + " '" + name + "' loaded (" + n + " of " + saved.Count + " entries" + (colourLeft != null ? "; the colour was not set, the box is off" : "") + ")");
            if (colourLeft != null) Notice("Test Box: look '" + name + "' loaded without its colour (" + colourLeft + "): the box is off.");
        }
    }
}
