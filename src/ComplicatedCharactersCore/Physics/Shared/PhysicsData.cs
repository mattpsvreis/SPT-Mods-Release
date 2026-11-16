// The settings EFT Tools writes as the name of the physics object's first child (JSON, same fields as EFTPhysicsBones.Data).
// Values from the source game are kept as they are; which of them the simulation uses, and how, is in PhysicsRig.
// 0.1.1: read with a small JSON reader of our own. In game, JsonUtility filled the number and text arrays but left the
// arrays of objects (bones, colliders) empty, so no body collider and no source swing limit was ever used.
// Shared by the game plugin and the EFT Tools Physics Preview (same file, compiled into both).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace CharacterPhysics
{
    public class PhysBone
    {
        public string name, parent, anchor, mode;
        public bool weighted;
        public float length, dist, limit_k;
        public float[] p, limit;
        public float[] hinge;      // 0.1.6: free side in the bone's own frame (x, y, z), radians free, radians back; else null or empty
        public float[] sim;        // 0.2.0: its chain's own damping, elasticity, stiffness, inertia, gravity (below 0: none given); else null or empty
    }

    public class PhysCapsule { public string name, bone; public int type; public float radius; }

    public class PhysLink { public string a, b; public float[] f; }

    public class PhysicsData
    {
        public const string TreeName = "Physics_Bones";
        public const string OldTreeName = "COD_Physics";   // what builds before EFT Tools 1.58.0 wrote; read for good

        public static bool IsTreeName(string n) => n == TreeName || n == OldTreeName;

        /// <summary>The physics object directly under a transform, under either name, or null.</summary>
        public static Transform FindTree(Transform parent) =>
            parent == null ? null : parent.Find(TreeName) ?? parent.Find(OldTreeName);

        public int format;
        public string record, model;
        public PhysBone[] bones;
        public PhysCapsule[] colliders, shapes;
        public PhysLink[] links;
        public int[] slotIndex;
        public string[] slotBone;

        /// <summary>Where warnings go (the plugin's log, the editor's console).</summary>
        public static Action<string> Warn;

        /// <summary>The settings under a physics object, or null.</summary>
        public static PhysicsData Read(Transform tree)
        {
            for (int i = 0; i < tree.childCount; i++)
            {
                string n = tree.GetChild(i).name;
                if (n.Length == 0 || n[0] != '{') continue;
                var d = Parse(n);
                if (d != null) return d;
            }
            return null;
        }

        /// <summary>Settings from their JSON text, or null.</summary>
        public static PhysicsData Parse(string json)
        {
            try
            {
                var d = From(new Json(json).Value() as Dictionary<string, object>);
                return d != null && d.format == 1 ? d : null;
            }
            catch (Exception e) { Warn?.Invoke("physics settings unreadable: " + e.Message); return null; }
        }

        static PhysicsData From(Dictionary<string, object> o)
        {
            if (o == null) return null;
            return new PhysicsData
            {
                format = (int)Num(o, "format"),
                record = Str(o, "record"),
                model = Str(o, "model"),
                bones = Arr(o, "bones", b => new PhysBone
                {
                    name = Str(b, "name"), parent = Str(b, "parent"), anchor = Str(b, "anchor"), mode = Str(b, "mode"),
                    weighted = b.TryGetValue("weighted", out var w) && w is bool wb && wb,
                    length = Num(b, "length"), dist = Num(b, "dist"), limit_k = Num(b, "limit_k"),
                    p = Floats(b, "p"), limit = Floats(b, "limit"), hinge = Floats(b, "hinge"), sim = Floats(b, "sim"),
                }),
                colliders = Arr(o, "colliders", Capsule),
                shapes = Arr(o, "shapes", Capsule),
                links = Arr(o, "links", l => new PhysLink { a = Str(l, "a"), b = Str(l, "b"), f = Floats(l, "f") }),
                slotIndex = List(o, "slotIndex")?.ConvertAll(v => (int)(double)v).ToArray(),
                slotBone = List(o, "slotBone")?.ConvertAll(v => v as string).ToArray(),
            };
        }

        static PhysCapsule Capsule(Dictionary<string, object> c) =>
            new PhysCapsule { name = Str(c, "name"), bone = Str(c, "bone"), type = (int)Num(c, "type"), radius = Num(c, "radius") };

        static string Str(Dictionary<string, object> o, string k) => o.TryGetValue(k, out var v) ? v as string : null;
        static float Num(Dictionary<string, object> o, string k) => o.TryGetValue(k, out var v) && v is double d ? (float)d : 0f;
        static List<object> List(Dictionary<string, object> o, string k) => o.TryGetValue(k, out var v) ? v as List<object> : null;
        static float[] Floats(Dictionary<string, object> o, string k) =>
            List(o, k)?.ConvertAll(v => v is double d ? (float)d : 0f).ToArray();

        static T[] Arr<T>(Dictionary<string, object> o, string k, Func<Dictionary<string, object>, T> make)
        {
            var l = List(o, k);
            if (l == null) return null;
            var r = new List<T>();
            foreach (var v in l) if (v is Dictionary<string, object> e) r.Add(make(e));
            return r.ToArray();
        }

        /// <summary>JSON to Dictionary / List / string / double / bool / null (what JsonUtility.ToJson writes).</summary>
        sealed class Json
        {
            readonly string _s;
            int _i;
            public Json(string s) { _s = s; }

            public object Value()
            {
                Skip();
                char c = _s[_i];
                if (c == '{')
                {
                    var o = new Dictionary<string, object>();
                    _i++; Skip();
                    if (_s[_i] == '}') { _i++; return o; }
                    while (true)
                    {
                        Skip();
                        string k = Text();
                        Skip(); Expect(':');
                        o[k] = Value();
                        Skip();
                        if (_s[_i] == ',') { _i++; continue; }
                        Expect('}');
                        return o;
                    }
                }
                if (c == '[')
                {
                    var l = new List<object>();
                    _i++; Skip();
                    if (_s[_i] == ']') { _i++; return l; }
                    while (true)
                    {
                        l.Add(Value());
                        Skip();
                        if (_s[_i] == ',') { _i++; continue; }
                        Expect(']');
                        return l;
                    }
                }
                if (c == '"') return Text();
                if (_s.Length - _i >= 4 && string.CompareOrdinal(_s, _i, "true", 0, 4) == 0) { _i += 4; return true; }
                if (_s.Length - _i >= 5 && string.CompareOrdinal(_s, _i, "false", 0, 5) == 0) { _i += 5; return false; }
                if (_s.Length - _i >= 4 && string.CompareOrdinal(_s, _i, "null", 0, 4) == 0) { _i += 4; return null; }
                int st = _i;
                while (_i < _s.Length && "+-0123456789.eE".IndexOf(_s[_i]) >= 0) _i++;
                if (_i == st) throw new FormatException($"unexpected '{c}' at {st}");
                return double.Parse(_s.Substring(st, _i - st), NumberStyles.Float, CultureInfo.InvariantCulture);
            }

            string Text()
            {
                Expect('"');
                var sb = new StringBuilder();
                while (_s[_i] != '"')
                {
                    char c = _s[_i++];
                    if (c != '\\') { sb.Append(c); continue; }
                    char e = _s[_i++];
                    switch (e)
                    {
                        case 'n': sb.Append('\n'); break;
                        case 't': sb.Append('\t'); break;
                        case 'r': sb.Append('\r'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'u': sb.Append((char)Convert.ToInt32(_s.Substring(_i, 4), 16)); _i += 4; break;
                        default: sb.Append(e); break;
                    }
                }
                _i++;
                return sb.ToString();
            }

            void Skip() { while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++; }

            void Expect(char c)
            {
                if (_i >= _s.Length || _s[_i] != c) throw new FormatException($"expected '{c}' at {_i}");
                _i++;
            }
        }
    }
}
