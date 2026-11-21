// EFT Character Toolkit - writes a ready-to-run SPT 4.1 server mod (WTT-CommonLib) from the built prefabs:
//   <mods>/<Mod>/<mod>.dll, modinfo.json, bundles.json, bundles/<key>, db/CustomClothing, db/CustomHeads, db/CustomItems
// and ect_mod.json (the ids the mod shipped, so a rebuild keeps them and SPT profiles that own the items stay valid).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace EFTCharacterToolkit
{
    [Serializable]
    public sealed class ECTSettings
    {
        public string modsFolder = "";
        public string modName = "My EFT Characters";
        public string author = "";
        public string version = "1.0.0";
        public string license = "MIT";
        public string url = "";
        public int clothingTrader = Array.IndexOf(ECTModCore.TraderNames, "RAGMAN");
        public int clothingPrice = 15000;
        public int gearTrader = Array.IndexOf(ECTModCore.TraderNames, "PEACEKEEPER");
        public int loyaltyLevel = 1;
        public bool resetMaterialValues;
        public bool forceRebuild;

        const string FilePath = "ProjectSettings/EFTCharacterToolkit.json";

        public static ECTSettings Load()
        {
            try { if (File.Exists(FilePath)) return JsonUtility.FromJson<ECTSettings>(File.ReadAllText(FilePath)) ?? new ECTSettings(); }
            catch (Exception e) { Debug.LogWarning("[EFT Character Toolkit] settings unreadable, using defaults: " + e.Message); }
            return new ECTSettings();
        }

        public void Save() => ECTModCore.WriteTextAtomic(FilePath, JsonUtility.ToJson(this, true));

        public string Guid => ECTModCore.MakeGuid(author, modName);
        public string ModFolder => string.IsNullOrWhiteSpace(modsFolder) ? "" : Path.Combine(modsFolder.Trim(), ECTModCore.SafeFolderName(modName));
    }

    [Serializable]
    sealed class ECTModProject
    {
        [Serializable] public sealed class IdEntry { public string key, id; }
        public string tool = "EFT Character Toolkit";
        public List<IdEntry> ids = new List<IdEntry>();
        public List<string> generatedFiles = new List<string>();

        public string Id(string key, ref int created)
        {
            var e = ids.FirstOrDefault(x => x.key == key);
            if (e != null && ECTModCore.IsMongoId(e.id)) return e.id;
            if (e == null) ids.Add(e = new IdEntry { key = key });
            e.id = ECTModCore.NewMongoId();
            created++;
            return e.id;
        }
    }

    public static class ECTModWriter
    {
        public const string ProjectFile = "ect_mod.json";
        const string DefaultHandsKey = "assets/content/hands/usec/usec_hands_skin.bundle";

        static string Key(string bundleName) => bundleName + ".bundle";

        static string Or(string a, string b) => string.IsNullOrWhiteSpace(a) ? b : a.Trim();

        static string Pretty(string s)
        {
            var words = (s ?? "").Replace('-', ' ').Split(new[] { '_', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            return string.Join(" ", words.Select(w => char.ToUpperInvariant(w[0]) + w.Substring(1)));
        }

        /// <summary>Problems that stop a mod build (nothing is written while there are any).</summary>
        public static List<string> Check(ECTSettings s, IList<ECTSource> sources)
        {
            var e = new List<string>();
            if (string.IsNullOrWhiteSpace(s.modsFolder)) e.Add("Set the SPT mods folder (<SPT>/SPT/user/mods).");
            else if (!Directory.Exists(s.modsFolder)) e.Add("The mods folder does not exist: " + s.modsFolder);
            if (string.IsNullOrWhiteSpace(s.modName)) e.Add("Give the mod a name.");
            if (string.IsNullOrWhiteSpace(s.author)) e.Add("Fill in the author.");
            if (!ECTModCore.IsValidSemVer(s.version.Trim())) e.Add("The version must look like 1.0.0.");
            if (!ECTModCore.SptGuidRule.IsMatch(s.Guid)) e.Add("The mod id '" + s.Guid + "' is not valid: use letters and digits in the author and mod name.");
            if (sources.Count == 0 || sources.All(x => x.Count == 0)) e.Add("Nothing to put in the mod: scan a model first.");
            foreach (var src in sources) e.AddRange(src.AllErrors().Select(x => Path.GetFileName(src.ModelPath) + ": " + x));

            var keys = AllBundles(sources).Select(Key).ToList();
            foreach (var d in keys.GroupBy(k => k).Where(g => g.Count() > 1))
                e.Add($"Bundle '{d.Key}' comes from two models: rename one model file.");

            string mod = s.ModFolder;
            if (mod.Length > 0 && Directory.Exists(s.modsFolder))
            {
                foreach (var dir in Directory.GetDirectories(s.modsFolder))
                {
                    if (Same(dir, mod)) continue;
                    string bj = Path.Combine(dir, "bundles.json");
                    if (!File.Exists(bj)) continue;
                    string text;
                    try { text = File.ReadAllText(bj); } catch { continue; }
                    foreach (var k in keys.Where(k => text.Contains("\"" + k + "\"")))
                        e.Add($"Bundle '{k}' is already used by the mod '{Path.GetFileName(dir)}' (SPT refuses a key twice): rename the model file.");
                }
                if (Directory.Exists(mod))
                {
                    if (!File.Exists(Path.Combine(mod, ProjectFile)) && Directory.EnumerateFileSystemEntries(mod).Any())
                        e.Add($"'{mod}' already has files and was not made by this toolkit: pick another mod name.");
                    else
                    {
                        var ours = ReadProject(mod)?.generatedFiles ?? new List<string>();
                        foreach (var dll in Directory.GetFiles(mod, "*.dll"))
                            if (!ours.Any(o => string.Equals(o, Path.GetFileName(dll), StringComparison.OrdinalIgnoreCase)))
                                e.Add($"'{mod}' holds '{Path.GetFileName(dll)}', which this toolkit did not write: pick another mod name.");
                    }
                }
            }
            return e;
        }

        static bool Same(string a, string b) =>
            string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

        static IEnumerable<string> AllBundles(IList<ECTSource> sources) =>
            sources.SelectMany(s => s.Groups.Where(g => g.Part != BodyPart.Hands || UsedHands(s).Contains(g)).Select(g => g.BundleName)
                                     .Concat(s.Gear.Select(it => it.BundleName)));

        static HashSet<ECTGroup> UsedHands(ECTSource s) =>
            new HashSet<ECTGroup>(s.Groups.Where(g => g.Part == BodyPart.Upper).Select(t => HandsFor(s, t)).Where(h => h != null));

        /// <summary>The hands that go with a top: same variant, else the model's first hands, else none (game default).</summary>
        static ECTGroup HandsFor(ECTSource s, ECTGroup top)
        {
            var hands = s.Groups.Where(g => g.Part == BodyPart.Hands).ToList();
            return hands.FirstOrDefault(h => h.Variant == top.Variant) ?? hands.FirstOrDefault();
        }

        static ECTModProject ReadProject(string mod)
        {
            string f = Path.Combine(mod, ProjectFile);
            if (!File.Exists(f)) return null;
            return JsonUtility.FromJson<ECTModProject>(File.ReadAllText(f));
        }

        static string TemplatePath()
        {
            foreach (var guid in AssetDatabase.FindAssets("ECTModTemplate"))
            {
                string p = AssetDatabase.GUIDToAssetPath(guid);
                if (p.EndsWith("ECTModTemplate.bytes", StringComparison.OrdinalIgnoreCase)) return p;
            }
            return null;
        }

        /// <summary>Builds the bundles and writes the mod folder. True when the mod was written completely.</summary>
        public static bool Write(ECTSettings s, IList<ECTSource> sources, List<string> log)
        {
            var errors = Check(s, sources);
            if (errors.Count > 0) { foreach (var x in errors) log.Add("  ERROR " + x); return false; }
            string template = TemplatePath();
            if (template == null) { log.Add("  ERROR ECTModTemplate.bytes is missing next to the toolkit's scripts: reinstall the Unity tools."); return false; }

            // 1. bundles
            var bundles = AllBundles(sources).Select(Key).Distinct().ToList();
            string buildDir = Path.GetFullPath("Library/EFTCharacterToolkit/Bundles");
            var target = BuildTarget.StandaloneWindows64;
            if (!ECTBundleBuilder.Build(bundles, buildDir, BundleCompression.LZ4, target, s.forceRebuild, log, out var built)) return false;
            var missing = bundles.Except(built).ToList();
            if (missing.Count > 0) { log.Add("  ERROR not built: " + string.Join(", ", missing)); return false; }

            string mod = s.ModFolder;
            Directory.CreateDirectory(mod);
            ECTModProject proj;
            try { proj = ReadProject(mod) ?? new ECTModProject(); }
            catch (Exception e) { log.Add($"  ERROR {ProjectFile} is unreadable ({e.Message}); fix or restore it - the ids SPT profiles know are in it."); return false; }
            // marks the folder as this toolkit's before anything else is written, so a build that stops half way can be run again
            if (!File.Exists(Path.Combine(mod, ProjectFile))) ECTModCore.WriteTextAtomic(Path.Combine(mod, ProjectFile), JsonUtility.ToJson(proj, true));
            int newIds = 0;
            var generated = new List<string>();
            void Text(string rel, string content)
            {
                string full = Path.Combine(mod, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(full));
                ECTModCore.WriteTextAtomic(full, content);
                generated.Add(rel);
            }

            var manifest = new List<KeyValuePair<string, List<string>>>();
            var deps = ECTModCore.KnownDependencyKeys.ToList();
            foreach (var k in bundles)
            {
                string rel = "bundles/" + k;
                string dst = Path.Combine(mod, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                File.Copy(Path.Combine(buildDir, k.Replace('/', Path.DirectorySeparatorChar)), dst, true);
                generated.Add(rel);
                manifest.Add(new KeyValuePair<string, List<string>>(k, deps));
            }
            Text("bundles.json", ECTModCore.BundlesJson(manifest));

            // 2. clothing, heads, gear
            string clothingTrader = ECTModCore.TraderNames[Mathf.Clamp(s.clothingTrader, 0, ECTModCore.TraderNames.Length - 1)];
            string gearTrader = ECTModCore.TraderNames[Mathf.Clamp(s.gearTrader, 0, ECTModCore.TraderNames.Length - 1)];
            var clothing = new List<ECTModCore.ClothingEntry>();
            var heads = new List<ECTModCore.HeadEntry>();
            var items = new List<GearItemEntry>();
            foreach (var src in sources)
            {
                var infos = src.ItemInfos();
                ECTItemInfo Info(string k) => infos.TryGetValue(k, out var i) ? i : null;
                foreach (var g in src.Groups)
                {
                    string key = Key(g.BundleName);
                    string name = Pretty(src.Model) + (string.IsNullOrEmpty(g.Variant) ? "" : " " + Pretty(g.Variant));
                    var info = Info(ECTSource.ItemKey(g));
                    if (g.Part == BodyPart.Upper || g.Part == BodyPart.Lower)
                    {
                        bool top = g.Part == BodyPart.Upper;
                        var hands = top ? HandsFor(src, g) : null;
                        if (top && hands == null) log.Add($"  {g.PrefabName}: no hands in {Path.GetFileName(src.ModelPath)}, the game's default USEC hands are used");
                        clothing.Add(new ECTModCore.ClothingEntry
                        {
                            Kind = top ? ClothingKind.Top : ClothingKind.Bottom,
                            SuiteId = proj.Id(key + ":suite", ref newIds), OutfitId = proj.Id(key + ":outfit", ref newIds),
                            TopId = top ? proj.Id(key + ":top", ref newIds) : null,
                            HandsId = top ? proj.Id(key + ":hands", ref newIds) : null,
                            BottomId = top ? null : proj.Id(key + ":bottom", ref newIds),
                            Name = Or(info?.name, name + (top ? " top" : " pants")), Description = Or(info?.description, name),
                            BundlePath = key, HandsBundlePath = top ? (hands != null ? Key(hands.BundleName) : DefaultHandsKey) : null,
                            Side = null, Trader = clothingTrader, LoyaltyLevel = s.loyaltyLevel, ProfileLevel = 1, Standing = 0,
                            CurrencyTpl = ECTModCore.CurrencyTpls[0], Price = info != null && info.price > 0 ? info.price : s.clothingPrice,
                        });
                    }
                    else if (g.Part == BodyPart.Head)
                        heads.Add(new ECTModCore.HeadEntry
                        {
                            HeadId = proj.Id(key + ":head", ref newIds), Name = Or(info?.name, name), BundlePath = key,
                            Side = new List<string> { "Usec", "Bear" }, AddHeadToPlayer = true,
                        });
                }
                foreach (var it in src.Gear)
                {
                    var d = ECTGearCore.Defaults(it.Type, it.Rigid);
                    string key = Key(it.BundleName);
                    var info = Info(ECTSource.ItemKey(it));
                    string name = Or(info?.name, Pretty(it.Name));
                    int price = info != null && info.price > 0 ? info.price : d.Price;
                    items.Add(new GearItemEntry
                    {
                        ItemId = proj.Id(key + ":item", ref newIds), OfferId = proj.Id(key + ":offer", ref newIds),
                        CloneTpl = d.CloneTpl, ParentId = d.ParentId, HandbookParentId = d.HandbookParentId,
                        BundlePath = key, Name = name, ShortName = name.Length > 12 ? name.Substring(0, 12) : name,
                        Description = Or(info?.description, name + " (" + d.Label.ToLowerInvariant() + ", based on the " + d.CloneName + ")"),
                        FleaPriceRoubles = price, AddToTrader = true, Trader = gearTrader, LoyaltyLevel = s.loyaltyLevel,
                        Currency = "MONEY_ROUBLES", Price = price,
                    });
                }
            }
            string slug = ECTModCore.Slug(s.modName, "mod");
            if (clothing.Count > 0) Text("db/CustomClothing/" + slug + ".json", ECTModCore.ClothingJson(clothing));
            if (heads.Count > 0) Text("db/CustomHeads/" + slug + ".json", ECTModCore.HeadsJson(heads));
            if (items.Count > 0) Text("db/CustomItems/" + slug + ".json", ECTModCore.ItemsJson(items));

            // 3. server DLL + modinfo
            string dll = ECTModCore.SafeFolderName(slug) + ".dll";
            ECTModCore.WriteFileAtomic(Path.Combine(mod, dll), ECTModCore.PatchModDll(File.ReadAllBytes(template), s.Guid));
            generated.Add(dll);
            Text("modinfo.json", ECTModCore.ModInfoJson(s.Guid, s.modName.Trim(), s.author.Trim(), s.version.Trim(),
                                                        "~4.1.0", "~3.0.3", s.license.Trim(), s.url));

            // 4. files an earlier build wrote that are no longer part of the mod
            var now = new HashSet<string>(generated, StringComparer.OrdinalIgnoreCase);
            string modFull = Path.GetFullPath(mod).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            foreach (var old in proj.generatedFiles.Where(o => !now.Contains(o)))
            {
                string f = Path.GetFullPath(Path.Combine(mod, old.Replace('/', Path.DirectorySeparatorChar)));
                if (!f.StartsWith(modFull, StringComparison.OrdinalIgnoreCase)) continue;
                if (File.Exists(f)) { File.Delete(f); log.Add("  removed old " + old); }
                if (old.StartsWith("bundles/") && old.EndsWith(".bundle"))
                    log.Add("  WARNING " + old + " is no longer in the mod: profiles that own it may be refused by SPT. Keep the model in the build to keep the item.");
            }
            proj.generatedFiles = generated;
            ECTModCore.WriteTextAtomic(Path.Combine(mod, ProjectFile), JsonUtility.ToJson(proj, true));

            log.Add($"  Mod written to {mod}: {clothing.Count(c => c.Kind == ClothingKind.Top)} top(s), {clothing.Count(c => c.Kind == ClothingKind.Bottom)} " +
                    $"pants, {heads.Count} head(s), {items.Count} gear item(s), {bundles.Count} bundle(s)" + (newIds > 0 ? $", {newIds} new id(s)" : "") + ".");
            log.Add("  Start the SPT server once to load it. Clothing is sold by " + Pretty(clothingTrader.ToLowerInvariant()) +
                    (items.Count > 0 ? ", gear by " + Pretty(gearTrader.ToLowerInvariant()) : "") + "; heads are in the character menu.");
            return true;
        }
    }
}
