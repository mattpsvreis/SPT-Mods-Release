// EFT Character Toolkit - SPT mod writing (pure C#, no UnityEngine types).
//
// What the generated mod follows (SPT 4.1 + WTT-CommonLib 3.0.x):
//  * SPT BundleLoader reads <mod>/bundles.json = { "manifest": [ { "key", "dependencyKeys" } ] } and loads
//    <mod>/bundles/<key>. Keys are global across mods: a key another mod already added logs "Unable to add bundle".
//  * WTT CustomClothingService loads every JSON array in <mod>/db/CustomClothing. A "top" needs suiteId, outfitId,
//    topId, handsId, topBundlePath, handsBundlePath; a "bottom" needs suiteId, outfitId, bottomId, bottomBundlePath.
//    Every id must be new (24 hex chars) and each top needs its own handsId.
//  * WTT CustomHeadService loads { "<headId>": { path, addHeadToPlayer, side, locales } } from <mod>/db/CustomHeads.
//  * WTT CustomItemServiceExtended loads gear items from <mod>/db/CustomItems.
//  * SPT loads every mod DLL into one AssemblyLoadContext and de-duplicates [Injectable] types by "Namespace.Name",
//    so each generated mod DLL gets its own assembly name, namespace and MVID (PatchModDll).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace EFTCharacterToolkit
{
    public enum ClothingKind { Top, Bottom }

    public static class ECTModCore
    {
        // ------------------------------------------------------------------ constants

        public static readonly string[] TraderNames =
            { "RAGMAN", "PRAPOR", "THERAPIST", "SKIER", "PEACEKEEPER", "MECHANIC", "JAEGER", "FENCE", "REF", "BADGER" };

        public static readonly string[] CurrencyNames = { "Roubles", "Dollars", "Euros", "GP coins" };
        public static readonly string[] CurrencyTpls =
            { "5449016a4bdc2d6f028b456f", "5696686a4bdc2da3298b456a", "569668774bdc2da2298b4568", "5d235b4d86f7742e017bc88a" };

        public const string DefaultDependencyKeys = "shaders, cubemaps, assets/commonassets/physics/physicsmaterials.bundle";
        public static readonly string[] KnownDependencyKeys =
            { "shaders", "cubemaps", "assets/commonassets/physics/physicsmaterials.bundle" };

        // ------------------------------------------------------------------ ids

        static int _counter = new Random().Next(0, 0xFFFFFF);
        static readonly RandomNumberGenerator Rng = RandomNumberGenerator.Create();

        /// <summary>24 lowercase hex chars, ObjectId layout (4-byte time, 5 random, 3 counter).</summary>
        public static string NewMongoId()
        {
            var b = new byte[12];
            uint t = (uint)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds;
            b[0] = (byte)(t >> 24); b[1] = (byte)(t >> 16); b[2] = (byte)(t >> 8); b[3] = (byte)t;
            var r = new byte[5]; Rng.GetBytes(r); Array.Copy(r, 0, b, 4, 5);
            int c = System.Threading.Interlocked.Increment(ref _counter) & 0xFFFFFF;
            b[9] = (byte)(c >> 16); b[10] = (byte)(c >> 8); b[11] = (byte)c;
            return ToHex(b);
        }

        public static bool IsMongoId(string s) =>
            s != null && s.Length == 24 && s.All(ch => (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f') || (ch >= 'A' && ch <= 'F'));

        public static string ToHex(byte[] b)
        {
            var sb = new StringBuilder(b.Length * 2);
            foreach (var x in b) sb.Append(x.ToString("x2"));
            return sb.ToString();
        }

        /// <summary>SPT ModValidator accepts only ^[a-zA-Z0-9-]+(\.[a-zA-Z0-9-]+)*$ (no underscores), and one bad
        /// GUID makes SPT load NO mods at all ("Errors were found with mods, NO MODS WILL BE LOADED").</summary>
        public static readonly Regex SptGuidRule = new Regex(@"^[a-zA-Z0-9-]+(\.[a-zA-Z0-9-]+)*$", RegexOptions.CultureInvariant);

        public static string MakeGuid(string author, string modName)
        {
            string a = Slug(author, "author", '-'), n = Slug(modName, "mod", '-');
            return "com." + a + "." + n;
        }

        public static string Slug(string s, string fallback, char sep = '_')
        {
            var sb = new StringBuilder();
            foreach (char c in (s ?? "").ToLowerInvariant())
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')) sb.Append(c);
                else if (sb.Length > 0 && sb[sb.Length - 1] != sep) sb.Append(sep);
            string r = sb.ToString().Trim(new[] { sep });
            return r.Length == 0 ? fallback : r;
        }

        public static string SafeFolderName(string s)
        {
            var bad = Path.GetInvalidFileNameChars();
            var r = new string((s ?? "").Where(c => !bad.Contains(c)).ToArray()).Trim().TrimEnd(new[] { '.' });
            return r.Length == 0 ? "NewMod" : r;
        }

        /// <summary>
        /// Writes a file through a temporary file next to it, so a crash or a full disk never leaves half a file
        /// (the id file holds every id the mod has shipped). False when the file already holds exactly these bytes:
        /// it is left untouched (keeps its time, and a DLL a running server holds is not rewritten).
        /// </summary>
        public static bool WriteFileAtomic(string path, byte[] bytes)
        {
            if (File.Exists(path) && new FileInfo(path).Length == bytes.Length)
            {
                var old = File.ReadAllBytes(path);
                bool same = old.Length == bytes.Length;
                for (int i = 0; same && i < old.Length; i++) same = old[i] == bytes[i];
                if (same) return false;
            }
            string tmp = path + ".tmp";
            File.WriteAllBytes(tmp, bytes);
            try
            {
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            catch (Exception e) when (e is IOException || e is PlatformNotSupportedException || e is UnauthorizedAccessException)
            {
                // File.Replace needs NTFS-like support: fall back to an overwrite (the temp file is complete by now)
                File.Copy(tmp, path, true);
                File.Delete(tmp);
            }
            return true;
        }

        /// <summary>As WriteFileAtomic, UTF-8 without a BOM.</summary>
        public static bool WriteTextAtomic(string path, string text) => WriteFileAtomic(path, new UTF8Encoding(false).GetBytes(text));

        // ------------------------------------------------------------------ mod DLL

        public const string DllPlaceholder = "EFTAutoMod_ZZZZZZZZZZZZZZZZZZZZZZZZ";
        // MVID of the shipped ECTModTemplate.bytes (built from server_template/ECTModTemplate.cs)
        public static readonly byte[] TemplateMvid =
        {
            0x6C, 0x17, 0x23, 0xF1, 0x96, 0xAF, 0x5C, 0x48, 0xB6, 0x2D, 0xF7, 0xB9, 0xBA, 0x4D, 0xE7, 0x2A
        };

        public static string DllIdentity(string modGuid)
        {
            using (var md5 = MD5.Create())
                return "EFTAutoMod_" + ToHex(md5.ComputeHash(Encoding.UTF8.GetBytes((modGuid ?? "").ToLowerInvariant()))).Substring(0, 24);
        }

        /// <summary>
        /// Gives the template DLL a per-mod assembly name + namespace (same-length replacement of the placeholder in the
        /// metadata string heap, the attribute blob and the version resource) and a per-mod MVID.
        /// Verified: two patched copies load side by side in one AssemblyLoadContext with distinct DI keys.
        /// </summary>
        public static byte[] PatchModDll(byte[] template, string modGuid)
        {
            string ident = DllIdentity(modGuid);
            var outB = (byte[])template.Clone();
            int a = ReplaceAll(outB, Encoding.ASCII.GetBytes(DllPlaceholder), Encoding.ASCII.GetBytes(ident));
            int u = ReplaceAll(outB, Encoding.Unicode.GetBytes(DllPlaceholder), Encoding.Unicode.GetBytes(ident));
            byte[] mvid;
            using (var md5 = MD5.Create()) mvid = md5.ComputeHash(Encoding.UTF8.GetBytes("mvid:" + (modGuid ?? "").ToLowerInvariant()));
            int m = ReplaceAll(outB, TemplateMvid, mvid);
            if (a != 3 || u != 2 || m != 1)
                throw new InvalidDataException($"Template DLL did not match the expected layout (names {a}/3, resource {u}/2, mvid {m}/1).");
            return outB;
        }

        static int ReplaceAll(byte[] h, byte[] n, byte[] r)
        {
            int c = 0;
            for (int i = 0; i <= h.Length - n.Length; i++)
            {
                int j = 0;
                while (j < n.Length && h[i + j] == n[j]) j++;
                if (j == n.Length) { Buffer.BlockCopy(r, 0, h, i, r.Length); c++; i += n.Length - 1; }
            }
            return c;
        }

        // ------------------------------------------------------------------ JSON writing

        public static string Q(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in s ?? "")
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }

        static string Num(double d) => d.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);

        public sealed class ClothingEntry
        {
            public ClothingKind Kind;           // Top or Bottom
            public string SuiteId, OutfitId, TopId, HandsId, BottomId;
            public string Name, Description;
            public string BundlePath;           // top or bottom bundle key
            public string HandsBundlePath;      // tops only
            public List<string> Side;           // null = WTT default
            public string Trader;
            public int LoyaltyLevel, ProfileLevel;
            public double Standing;
            public string CurrencyTpl;
            public int Price;
        }

        public sealed class HeadEntry
        {
            public string HeadId, Name, BundlePath;
            public List<string> Side;
            public bool AddHeadToPlayer = true;
        }

        public static string ClothingJson(IList<ClothingEntry> items)
        {
            var sb = new StringBuilder("[\n");
            for (int i = 0; i < items.Count; i++)
            {
                var c = items[i];
                var f = new List<string>();
                bool top = c.Kind == ClothingKind.Top;
                f.Add("\"type\": " + Q(top ? "top" : "bottom"));
                f.Add("\"suiteId\": " + Q(c.SuiteId));
                f.Add("\"outfitId\": " + Q(c.OutfitId));
                if (top) { f.Add("\"topId\": " + Q(c.TopId)); f.Add("\"handsId\": " + Q(c.HandsId)); }
                else f.Add("\"bottomId\": " + Q(c.BottomId));
                if (c.Side != null) f.Add("\"side\": [" + string.Join(", ", c.Side.Select(Q)) + "]");
                f.Add("\"locales\": {\n      \"en\": {\n        \"name\": " + Q(c.Name) + ",\n        \"description\": " + Q(c.Description) + "\n      }\n    }");
                if (top) { f.Add("\"topBundlePath\": " + Q(c.BundlePath)); f.Add("\"handsBundlePath\": " + Q(c.HandsBundlePath)); }
                else f.Add("\"bottomBundlePath\": " + Q(c.BundlePath));
                f.Add("\"traderId\": " + Q(c.Trader));
                f.Add("\"loyaltyLevel\": " + c.LoyaltyLevel);
                f.Add("\"profileLevel\": " + c.ProfileLevel);
                f.Add("\"standing\": " + Num(c.Standing));
                f.Add("\"currencyId\": " + Q(c.CurrencyTpl));
                f.Add("\"price\": " + c.Price);
                sb.Append("  {\n    ").Append(string.Join(",\n    ", f)).Append("\n  }").Append(i < items.Count - 1 ? ",\n" : "\n");
            }
            return sb.Append("]\n").ToString();
        }

        /// <summary>
        /// db/CustomItems/Items.json for WTT-CommonLib's CustomItemServiceExtended.CreateCustomItems: one entry per item,
        /// keyed by its new id (WTT-ServerCommonLib's CustomItemConfig format).
        /// </summary>
        public static string ItemsJson(IList<GearItemEntry> items)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var sb = new StringBuilder("{\n");
            for (int i = 0; i < items.Count; i++)
            {
                var e = items[i];
                sb.Append("  ").Append(Q(e.ItemId)).Append(": {\n")
                  .Append("    \"itemTplToClone\": ").Append(Q(e.CloneTpl)).Append(",\n")
                  .Append("    \"parentId\": ").Append(Q(e.ParentId)).Append(",\n")
                  .Append("    \"handbookParentId\": ").Append(Q(e.HandbookParentId)).Append(",\n")
                  .Append("    \"overrideProperties\": {\n");
                sb.Append("      \"Prefab\": { \"path\": ").Append(Q(e.BundlePath)).Append(", \"rcid\": \"\" },\n");
                sb.Append("      \"Name\": ").Append(Q(e.Name)).Append(",\n")
                  .Append("      \"ShortName\": ").Append(Q(e.ShortName)).Append(",\n")
                  .Append("      \"Description\": ").Append(Q(e.Description));
                sb.Append("\n")
                  .Append("    },\n")
                  .Append("    \"locales\": {\n      \"en\": {\n")
                  .Append("        \"name\": ").Append(Q(e.Name)).Append(",\n")
                  .Append("        \"shortName\": ").Append(Q(e.ShortName)).Append(",\n")
                  .Append("        \"description\": ").Append(Q(e.Description)).Append("\n")
                  .Append("      }\n    },\n")
                  .Append("    \"fleaPriceRoubles\": ").Append(e.FleaPriceRoubles.ToString(inv)).Append(",\n")
                  .Append("    \"handbookPriceRoubles\": ").Append(e.FleaPriceRoubles.ToString(inv)).Append(",\n");
                sb.Append("    \"addtoInventorySlots\": [],\n")
                  .Append("    \"addtoModSlots\": false,\n")
                  .Append("    \"modSlot\": [],\n")
                  .Append("    \"addtoBots\": false,\n")
                  .Append("    \"addtoStaticLootContainers\": false,\n")
                  .Append("    \"staticLootContainers\": [],\n")
                  .Append("    \"addtoTraders\": ").Append(e.AddToTrader ? "true" : "false");
                if (e.AddToTrader)
                {
                    sb.Append(",\n    \"traders\": {\n")
                      .Append("      ").Append(Q(e.Trader)).Append(": {\n")
                      .Append("        ").Append(Q(e.OfferId)).Append(": {\n")
                      .Append("          \"barterSettings\": { \"loyalLevel\": ").Append(e.LoyaltyLevel.ToString(inv))
                      .Append(", \"unlimitedCount\": ").Append(e.UnlimitedCount ? "true" : "false")
                      .Append(", \"stackObjectsCount\": ").Append(e.StackObjectsCount.ToString(inv));
                    sb.Append(" },\n");
                    var barters = e.Barters != null && e.Barters.Count > 0 ? e.Barters
                        : new List<KeyValuePair<string, int>> { new KeyValuePair<string, int>(e.Currency, e.Price) };
                    sb.Append("          \"barters\": [ ")
                      .Append(string.Join(", ", barters.Select(b => "{ \"count\": " + b.Value.ToString(inv) + ", \"_tpl\": " + Q(b.Key) + " }")))
                      .Append(" ]\n")
                      .Append("        }\n      }\n    }\n");
                }
                else sb.Append("\n");
                sb.Append("  }").Append(i < items.Count - 1 ? ",\n" : "\n");
            }
            return sb.Append("}\n").ToString();
        }

        public static string HeadsJson(IList<HeadEntry> items)
        {
            var sb = new StringBuilder("{\n");
            for (int i = 0; i < items.Count; i++)
            {
                var h = items[i];
                sb.Append("  ").Append(Q(h.HeadId)).Append(": {\n")
                  .Append("    \"path\": ").Append(Q(h.BundlePath)).Append(",\n")
                  .Append("    \"addHeadToPlayer\": ").Append(h.AddHeadToPlayer ? "true" : "false").Append(",\n")
                  .Append("    \"side\": [").Append(string.Join(", ", (h.Side ?? new List<string>()).Select(Q))).Append("],\n")
                  .Append("    \"locales\": {\n      \"en\": ").Append(Q(h.Name)).Append("\n    }\n")
                  .Append("  }").Append(i < items.Count - 1 ? ",\n" : "\n");
            }
            return sb.Append("}\n").ToString();
        }

        public static string BundlesJson(IList<KeyValuePair<string, List<string>>> entries)
        {
            var sb = new StringBuilder("{\n  \"manifest\": [\n");
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                sb.Append("    {\n      \"key\": ").Append(Q(e.Key)).Append(",\n      \"dependencyKeys\": [");
                if (e.Value.Count > 0)
                    sb.Append("\n        ").Append(string.Join(",\n        ", e.Value.Select(Q))).Append("\n      ");
                sb.Append("]\n    }").Append(i < entries.Count - 1 ? ",\n" : "\n");
            }
            return sb.Append("  ]\n}\n").ToString();
        }

        public static string ModInfoJson(string guid, string name, string author, string version, string sptVersion,
                                         string wttVersion, string license, string url)
        {
            var f = new List<string>
            {
                "\"guid\": " + Q(guid), "\"name\": " + Q(name), "\"author\": " + Q(author), "\"version\": " + Q(version),
                "\"sptVersion\": " + Q(sptVersion), "\"wttVersion\": " + Q(wttVersion), "\"license\": " + Q(license),
            };
            if (!string.IsNullOrWhiteSpace(url)) f.Add("\"url\": " + Q(url));
            return "{\n  " + string.Join(",\n  ", f) + "\n}\n";
        }

        public static bool IsValidSemVer(string v) =>
            Regex.IsMatch(v ?? "", @"^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?(\+[0-9A-Za-z.-]+)?$");
    }
}
