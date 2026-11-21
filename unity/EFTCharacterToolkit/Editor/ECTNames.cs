// EFT Character Toolkit - object-name rules (pure C#, no UnityEngine types).
//
// Clothing:  [piece_]<part>[variant][_state][_lodN]
//   part     upper | lower | head | hands (also: top, torso, pants, legs, bottom, hand, arms, arm)
//   variant  digits or one letter right after the part word ("upper2", "upper_b"): a separate prefab
//   piece    anything before the part word ("jacket_upper", "vest_upper"): pieces of one part + variant share a prefab
//   state    _armor (_armour, _ar), _vest (_rig, _cr), _facecover (_face_cover, _custom), _base: an alternative mesh
//            of the same piece that the game swaps in when body armour / a rig / a face cover is worn
//   lod      _lod0, _lod1 ...
//   An explicit state after a double underscore is also read ("jacket_upper__vest"), and Blender's ".001" is ignored.
// Gear:      <name>_Gear_<Backpack|Rig|Armor|Headwear|FaceCover|Eyewear|Headset>[_lodN]
//
// Game facts these rules feed (SPT 4.1 game files):
//  * Diz.Skinning.Skin.ApplySkin looks every _bonePaths entry up in the player's skeleton and throws
//    "no bone with name ... found" when one is missing, so every bone must be one of EFT's.
//  * PlayerBody.SetSkin: hands use paths relative to Root_Joint ("Base HumanPelvis/..."), body, feet and head use
//    "Root_Joint/Base HumanPelvis/...".
//  * Vanilla clothing prefabs: root LoddedSkin (+ LODGroup, not on hands); one child per mesh with
//    SkinnedMeshRenderer + Skin + HotObject (+ RainCondensator on hands); SMR bones / rootBone ship empty.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace EFTCharacterToolkit
{
    public enum BodyPart { Ignore, Upper, Lower, Head, Hands }

    public enum MeshState { Base, Armor, Vest, FaceCover }

    public sealed class NameParseResult
    {
        public BodyPart Part = BodyPart.Ignore;
        public string Variant = "";
        public string Piece = "";
        public int Lod;
        public MeshState State = MeshState.Base;
    }

    public static class ECTNames
    {
        public static readonly Dictionary<BodyPart, string[]> Aliases = new Dictionary<BodyPart, string[]>
        {
            { BodyPart.Upper, new[] { "upper", "top", "torso" } },
            { BodyPart.Lower, new[] { "lower", "bottom", "pants", "legs" } },
            { BodyPart.Head,  new[] { "head" } },
            { BodyPart.Hands, new[] { "hands", "hand", "arms", "arm" } },
        };

        static readonly Regex BlenderDup = new Regex(@"\.\d{3}$", RegexOptions.CultureInvariant);
        static readonly Regex LodSuffix = new Regex(@"[_\-\. ]?lod[_\-]?([0-9]{1,6})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex StateSuffix = new Regex(@"[_\-\. ](armou?r|ar|vest|rig|cr|facecover|face_cover|custom|base)$",
                                                      RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex ExplicitState = new Regex(@"^(?<base>.+?)__(?<st>armou?r|vest|rig|facecover|face_cover|base)(?<lod>[_\-\. ]?lod[_\-]?[0-9]{1,6})?$",
                                                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static Regex _partRegex;
        static List<KeyValuePair<string, BodyPart>> _aliasList;

        public static MeshState StateFromWord(string w)
        {
            switch ((w ?? "").ToLowerInvariant())
            {
                case "armor": case "armour": case "ar": return MeshState.Armor;
                case "vest": case "rig": case "cr": return MeshState.Vest;
                case "facecover": case "face_cover": case "custom": return MeshState.FaceCover;
                default: return MeshState.Base;
            }
        }

        /// <summary>Armour / vest meshes exist for tops only (TorsoSkin), face-cover meshes for heads only (HeadSkin).</summary>
        public static bool StateAllowed(BodyPart part, MeshState st) =>
            st == MeshState.Base ||
            (part == BodyPart.Upper && (st == MeshState.Armor || st == MeshState.Vest)) ||
            (part == BodyPart.Head && st == MeshState.FaceCover);

        public static NameParseResult Parse(string objectName)
        {
            if (string.IsNullOrWhiteSpace(objectName) || ECTGearCore.IsGearName(objectName)) return new NameParseResult();
            string n = BlenderDup.Replace(objectName.Trim(), "");
            var es = ExplicitState.Match(n);
            if (es.Success)
            {
                var r = ParseName(es.Groups["base"].Value + es.Groups["lod"].Value, false);
                if (r.Part != BodyPart.Ignore) r.State = StateFromWord(es.Groups["st"].Value);
                return r;
            }
            return ParseName(n, true);
        }

        static NameParseResult ParseName(string name, bool states)
        {
            var r = new NameParseResult();
            string n = name;
            bool lodDone = false, stateDone = false;
            for (int pass = 0; pass < 2; pass++)
            {
                if (!lodDone)
                {
                    var lm = LodSuffix.Match(n);
                    if (lm.Success && lm.Index > 0)
                    {
                        r.Lod = int.Parse(lm.Groups[1].Value, CultureInfo.InvariantCulture);
                        n = n.Substring(0, lm.Index);
                        lodDone = true;
                    }
                }
                if (states && !stateDone)
                {
                    var sm = StateSuffix.Match(n);
                    if (sm.Success && sm.Index > 0)
                    {
                        r.State = StateFromWord(sm.Groups[1].Value);
                        n = n.Substring(0, sm.Index);
                        stateDone = true;
                    }
                }
            }
            if (MatchPart(n, r)) return r;
            if (stateDone)
            {
                // a trailing word such as "base" / "custom" belonged to the name: try again without reading a state
                var r2 = new NameParseResult();
                string n2 = name;
                var lm = LodSuffix.Match(n2);
                if (lm.Success && lm.Index > 0) { r2.Lod = int.Parse(lm.Groups[1].Value, CultureInfo.InvariantCulture); n2 = n2.Substring(0, lm.Index); }
                if (MatchPart(n2, r2)) return r2;
            }
            return new NameParseResult();
        }

        static bool MatchPart(string n, NameParseResult r)
        {
            if (_partRegex == null)
            {
                _aliasList = Aliases.SelectMany(kv => kv.Value.Select(a => new KeyValuePair<string, BodyPart>(a, kv.Key)))
                                    .OrderByDescending(kv => kv.Key.Length).ToList();   // "arms" before "arm"
                string alt = string.Join("|", _aliasList.Select(a => Regex.Escape(a.Key)));
                _partRegex = new Regex(@"^(?:(?<piece>.*?)[_\-\. ]+)?(?<part>" + alt + @")(?:[_\-]?(?<var>\d+|[a-z]))?$",
                                       RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
            var m = _partRegex.Match(n);
            if (!m.Success) return false;
            string tok = m.Groups["part"].Value.ToLowerInvariant();
            r.Part = _aliasList.First(a => a.Key == tok).Value;
            r.Variant = m.Groups["var"].Success ? m.Groups["var"].Value.ToLowerInvariant() : "";
            r.Piece = m.Groups["piece"].Success ? m.Groups["piece"].Value : "";
            return true;
        }

        public static string PartWord(BodyPart p)
        {
            switch (p)
            {
                case BodyPart.Upper: return "upper";
                case BodyPart.Lower: return "lower";
                case BodyPart.Head: return "head";
                case BodyPart.Hands: return "hands";
                default: return "";
            }
        }

        // ---------------------------------------------------------------- naming

        /// <summary>Lower-case name safe for bundle keys and file names: letters, digits, '-' and '_'.</summary>
        public static string Clean(string s, string fallback)
        {
            var sb = new StringBuilder();
            foreach (char c in (s ?? "").Trim().ToLowerInvariant())
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-') sb.Append(c);
                else if (sb.Length > 0 && sb[sb.Length - 1] != '_') sb.Append('_');
            string r = sb.ToString().Trim(new[] { '_' });
            return r.Length == 0 ? fallback : r;
        }

        public static string PrefabName(string model, BodyPart p, string variant) => Clean(model, "model") + "_" + PartWord(p) + (variant ?? "");

        /// <summary>Bundle name without the ".bundle" variant (Unity adds it): clothing/x_top, clothing/x_bottom,
        /// clothing/x_hands, heads/x_head.</summary>
        public static string BundleName(string model, BodyPart p, string variant)
        {
            string m = Clean(model, "model"), v = variant ?? "";
            switch (p)
            {
                case BodyPart.Upper: return "clothing/" + m + "_top" + v;
                case BodyPart.Lower: return "clothing/" + m + "_bottom" + v;
                case BodyPart.Hands: return "clothing/" + m + "_hands" + v;
                case BodyPart.Head: return "heads/" + m + "_head" + v;
                default: return "";
            }
        }

        // ---------------------------------------------------------------- bones

        static Dictionary<string, string> _byName;

        /// <summary>Leaf bone name -> path relative to Root_Joint (from the game's own skeleton).</summary>
        public static Dictionary<string, string> BoneMap
        {
            get
            {
                if (_byName == null)
                {
                    _byName = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var p in ECTSkeletonData.RootJointRelativePaths)
                    {
                        int i = p.LastIndexOf('/');
                        _byName[i >= 0 ? p.Substring(i + 1) : p] = p;
                    }
                }
                return _byName;
            }
        }

        public static string SkeletonPrefix(BodyPart part) => part == BodyPart.Hands ? "" : "Root_Joint/";

        /// <summary>Maps a mesh's bone list (SMR order) to game skeleton paths relative to Root_Joint, by bone name.</summary>
        public static bool MapBones(IList<string> boneNames, string rootBoneName, out string[] relPaths, out string rootRel,
                                    List<string> errors, List<string> warnings)
        {
            relPaths = null; rootRel = null;
            if (boneNames == null || boneNames.Count == 0) { errors.Add("not skinned to an armature (no bones)"); return false; }
            var map = BoneMap;
            var result = new string[boneNames.Count];
            var empty = new List<int>();
            var unknown = new List<string>();
            for (int i = 0; i < boneNames.Count; i++)
            {
                string b = boneNames[i];
                if (b == null) { empty.Add(i); continue; }
                if (!map.TryGetValue(b.Trim(), out var rel)) { unknown.Add(b); continue; }
                result[i] = rel;
            }
            if (empty.Count > 0) errors.Add("bone slot(s) " + string.Join(", ", empty) + " are empty");
            if (unknown.Count > 0)
                errors.Add("weighted to bones that are not in EFT's skeleton: " + string.Join(", ", unknown.Distinct().Select(u => "'" + u + "'")) +
                           " (the game cannot load an outfit with these; remove or rename the vertex groups in Blender)");
            if (string.IsNullOrEmpty(rootBoneName)) { if (result.Length > 0 && result[0] != null) rootRel = result[0]; }
            else if (!map.TryGetValue(rootBoneName.Trim(), out rootRel))
            {
                rootRel = result.FirstOrDefault(r => r != null);
                warnings.Add("root bone '" + rootBoneName + "' is not an EFT bone; using " + rootRel);
            }
            if (errors.Count > 0) return false;
            relPaths = result;
            return true;
        }

        // ---------------------------------------------------------------- LODs / heat

        /// <summary>Vanilla: LOD0 0.6, last LOD 0.015 (heads 0.035), geometric steps; one LOD uses the last value.</summary>
        public static float[] LodHeights(int count, bool isHead)
        {
            float last = isHead ? 0.035f : 0.015f;
            if (count <= 0) return new float[0];
            if (count == 1) return new[] { last };
            var h = new float[count];
            const float first = 0.6f;
            for (int i = 0; i < count; i++) h[i] = (float)(first * Math.Pow(last / first, (double)i / (count - 1)));
            h[count - 1] = last;
            return h;
        }

        /// <summary>Most common HotObject.Temperature (min, max, factor) per part in vanilla bundles.</summary>
        public static float[] DefaultTemperature(BodyPart p)
        {
            switch (p)
            {
                case BodyPart.Upper: return new[] { 0.6f, 1f, 3.2f };
                case BodyPart.Hands: return new[] { 0.81f, 1f, 4.5f };
                default: return new[] { 0.1f, 1f, 3.5f };
            }
        }
    }
}
