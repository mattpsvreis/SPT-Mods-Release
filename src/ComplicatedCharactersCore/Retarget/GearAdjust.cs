// Push, pull and scale of a worn item on her, by item template, on top of the automatic fit.
// Kept in gear_adjust.txt beside the DLL, one item a line: template, offset x y z in metres (x to her right, y up, z forward), scale x y z (across, up, deep).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace RetargetProto
{
    public static class GearAdjust
    {
        public struct Adjust
        {
            public Vector3 Offset, Scale;
            public bool IsNone => Offset == Vector3.zero && Scale == Vector3.one;
        }

        public static readonly Adjust None = new Adjust { Offset = Vector3.zero, Scale = Vector3.one };
        static readonly Dictionary<string, Adjust> _items = new Dictionary<string, Adjust>();
        static string _file;

        // goes up on every change, so each fit can tell it must bind again
        public static int Version { get; private set; }

        public static bool Has(string tpl) => tpl != null && _items.ContainsKey(tpl);
        public static Adjust Get(string tpl) => tpl != null && _items.TryGetValue(tpl, out var a) ? a : None;
        public static IEnumerable<KeyValuePair<string, Adjust>> All => _items;

        // save false: a live change (a gizmo drag), written to the file by Flush when the drag ends
        public static void Set(string tpl, Vector3 offset, Vector3 scale, bool save = true)
        {
            if (string.IsNullOrEmpty(tpl)) return;
            scale = new Vector3(Mathf.Clamp(scale.x, 0.5f, 2f), Mathf.Clamp(scale.y, 0.5f, 2f), Mathf.Clamp(scale.z, 0.5f, 2f));
            offset = Vector3.ClampMagnitude(offset, 0.25f);
            var a = new Adjust { Offset = offset, Scale = scale };
            if (a.IsNone) { Clear(tpl); return; }
            _items[tpl] = a;
            Version++;
            if (save) Save(); else _unsaved = true;
        }

        static bool _unsaved;
        public static void Flush()
        {
            if (!_unsaved) return;
            _unsaved = false;
            Save();
        }

        public static void Clear(string tpl)
        {
            if (tpl == null || !_items.Remove(tpl)) return;
            Version++;
            Save();
        }

        static readonly CultureInfo C = CultureInfo.InvariantCulture;

        public static void Load(string dir)
        {
            _file = Path.Combine(dir, "gear_adjust.txt");
            _items.Clear();
            if (!File.Exists(_file)) return;
            int line = 0;
            foreach (var raw in File.ReadAllLines(_file))
            {
                line++;
                var s = raw.Trim();
                if (s.Length == 0 || s.StartsWith("#")) continue;
                var f = s.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (f.Length != 7) { RetargetPlugin.Log.LogWarning($"gear_adjust.txt line {line}: wants a template and 6 numbers, skipped"); continue; }
                try
                {
                    float N(int i) => float.Parse(f[i], C);
                    _items[f[0]] = new Adjust { Offset = new Vector3(N(1), N(2), N(3)), Scale = new Vector3(N(4), N(5), N(6)) };
                }
                catch (FormatException) { RetargetPlugin.Log.LogWarning($"gear_adjust.txt line {line}: not numbers, skipped"); }
            }
            Version++;
            RetargetPlugin.Log.LogInfo($"gear adjust: {_items.Count} items from {_file}");
        }

        static void Save()
        {
            if (_file == null) return;
            var sb = new StringBuilder("# template  offset x y z (m: left, up, forward)  scale x y z (across, up, deep)\n");
            foreach (var kv in _items)
            {
                var o = kv.Value.Offset;
                var k = kv.Value.Scale;
                sb.Append(kv.Key).Append(' ')
                  .Append(string.Join(" ", new[] { o.x, o.y, o.z, k.x, k.y, k.z }.Select4(C))).Append('\n');
            }
            try { File.WriteAllText(_file + ".tmp", sb.ToString()); if (File.Exists(_file)) File.Delete(_file); File.Move(_file + ".tmp", _file); }
            catch (Exception e) { RetargetPlugin.Log.LogWarning("gear_adjust.txt not saved: " + e.Message); }
        }

        static IEnumerable<string> Select4(this float[] v, CultureInfo c)
        {
            foreach (var x in v) yield return x.ToString("0.####", c);
        }
    }
}
