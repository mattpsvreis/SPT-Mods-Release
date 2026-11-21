// EFT Character Toolkit - one model file (FBX) and what its object names say it holds.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace EFTCharacterToolkit
{
    /// <summary>One skinned mesh of the model.</summary>
    public sealed class ECTRow
    {
        public SkinnedMeshRenderer Smr;
        public string MeshName;
        public NameParseResult P;
        public GearNameResult G;
        public string[] RelPaths;
        public string RootRel;
        public List<string> Errors = new List<string>();
        public List<string> Warnings = new List<string>();
    }

    /// <summary>The meshes of one clothing part that end up in one prefab: same part + variant.</summary>
    public sealed class ECTGroup
    {
        public BodyPart Part;
        public string Variant;
        public string PrefabName, BundleName, PrefabPath;
        public List<ECTSlot> Slots = new List<ECTSlot>();
        public List<string> Errors = new List<string>();
        public bool HolsterLeft;
        public string Label => ECTNames.PartWord(Part) + Variant;
    }

    /// <summary>One piece at one LOD: the base mesh and its armour / vest / face-cover alternatives.</summary>
    public sealed class ECTSlot
    {
        public string Piece;
        public int Lod;
        public ECTRow Base;
        public Dictionary<MeshState, ECTRow> States = new Dictionary<MeshState, ECTRow>();
    }

    public sealed class ECTGearItem
    {
        public string Name;
        public GearType Type;
        public bool Rigid;
        public List<ECTRow> Rows = new List<ECTRow>();   // by LOD
        public string PrefabName, BundleName, PrefabPath;
        public List<string> Errors = new List<string>();
        public string Label => Name + " (" + Type + ", " + (Rigid ? "rigid" : "skinned") + ")";
    }

    [Serializable]
    sealed class ExportSidecar
    {
        public string tool;
        public string version;
        public string[] cutoutMaterials;
        public ECTItemInfo[] items;
    }

    /// <summary>A name, description and price the Blender add-on set for one item. key: "upper", "upper2", "lower",
    /// "head" (part + variant) or "gear:helmet" (gear name, lower case). Empty / 0 = the toolkit's default.</summary>
    [Serializable]
    public sealed class ECTItemInfo
    {
        public string key;
        public string name;
        public string description;
        public int price;
    }

    public sealed class ECTSource
    {
        public string ModelPath, Folder, Model;
        public GameObject Asset;
        public List<ECTRow> Rows = new List<ECTRow>();
        public List<string> Unrecognised = new List<string>();
        public List<ECTGroup> Groups = new List<ECTGroup>();
        public List<ECTGearItem> Gear = new List<ECTGearItem>();
        public List<string> Errors = new List<string>();

        public string PrefabFolder => Folder + "/Prefabs";
        public bool Ok => Errors.Count == 0 && Groups.All(g => g.Errors.Count == 0) && Gear.All(g => g.Errors.Count == 0);
        public int Count => Groups.Count + Gear.Count;

        public static ECTSource Load(string modelPath)
        {
            var s = new ECTSource
            {
                ModelPath = modelPath.Replace('\\', '/'),
                Folder = Path.GetDirectoryName(modelPath).Replace('\\', '/'),
                Model = ECTNames.Clean(Path.GetFileNameWithoutExtension(modelPath), "model"),
            };
            s.Reload();
            return s;
        }

        public void Reload()
        {
            Rows.Clear(); Unrecognised.Clear(); Groups.Clear(); Gear.Clear(); Errors.Clear();
            Asset = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
            if (Asset == null) { Errors.Add("cannot load " + ModelPath); return; }

            foreach (var smr in Asset.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (smr.sharedMesh == null) continue;
                var r = new ECTRow { Smr = smr, MeshName = smr.gameObject.name, P = ECTNames.Parse(smr.gameObject.name), G = ECTGearCore.Parse(smr.gameObject.name) };
                if (r.P.Part == BodyPart.Ignore && !r.G.IsGear) { Unrecognised.Add(r.MeshName); continue; }
                ECTNames.MapBones(smr.bones.Select(b => b != null ? b.name : null).ToList(), smr.rootBone != null ? smr.rootBone.name : null,
                                  out r.RelPaths, out r.RootRel, r.Errors, r.Warnings);
                if (r.P.Part != BodyPart.Ignore && !ECTNames.StateAllowed(r.P.Part, r.P.State))
                    r.Errors.Add($"a {r.P.State} mesh only exists for " + (r.P.State == MeshState.FaceCover ? "heads" : "tops"));
                Rows.Add(r);
            }
            foreach (var mr in Asset.GetComponentsInChildren<MeshRenderer>(true))
            {
                string n = mr.gameObject.name;
                if (ECTNames.Parse(n).Part != BodyPart.Ignore || ECTGearCore.IsGearName(n))
                    Errors.Add($"'{n}' is not skinned: in Blender give it an Armature modifier on the EFT armature (use 'Make Rigid Head Item' for helmets and glasses)");
            }
            BuildGroups();
            BuildGear();
            if (Rows.Count == 0 && Errors.Count == 0)
                Errors.Add("no object is named as clothing or gear (e.g. jacket_upper, pants_lower, myhead_head, gloves_hands, vest_Gear_Rig)");
        }

        void BuildGroups()
        {
            foreach (var g in Rows.Where(r => r.P.Part != BodyPart.Ignore).GroupBy(r => (r.P.Part, r.P.Variant)).OrderBy(g => g.Key.Part).ThenBy(g => g.Key.Variant))
            {
                var grp = new ECTGroup
                {
                    Part = g.Key.Part, Variant = g.Key.Variant,
                    PrefabName = ECTNames.PrefabName(Model, g.Key.Part, g.Key.Variant),
                    BundleName = ECTNames.BundleName(Model, g.Key.Part, g.Key.Variant),
                };
                grp.PrefabPath = PrefabFolder + "/" + grp.PrefabName + ".prefab";
                foreach (var r in g) grp.Errors.AddRange(r.Errors.Select(e => r.MeshName + ": " + e));
                foreach (var s in g.GroupBy(r => (r.P.Piece.ToLowerInvariant(), r.P.Lod)).OrderBy(s => s.Key.Item2).ThenBy(s => s.Key.Item1))
                {
                    var slot = new ECTSlot { Piece = s.Key.Item1, Lod = s.Key.Item2 };
                    foreach (var r in s)
                    {
                        if (r.P.State == MeshState.Base)
                        {
                            if (slot.Base != null) grp.Errors.Add($"'{slot.Base.MeshName}' and '{r.MeshName}' are the same piece: rename one (another piece name or a variant)");
                            else slot.Base = r;
                        }
                        else if (slot.States.ContainsKey(r.P.State)) grp.Errors.Add($"two {r.P.State} meshes for piece '{s.Key.Item1}' LOD{s.Key.Item2}");
                        else slot.States[r.P.State] = r;
                    }
                    if (slot.Base == null)
                    {
                        grp.Errors.Add($"'{string.Join("', '", slot.States.Values.Select(x => x.MeshName))}' has no base mesh (the same name without the state word)");
                        continue;
                    }
                    grp.Slots.Add(slot);
                }
                var lods = grp.Slots.Select(s => s.Lod).Distinct().OrderBy(x => x).ToList();
                if (lods.Count > 0 && lods[0] != 0) grp.Errors.Add("has no LOD0 (an object without _lod is LOD0)");
                Groups.Add(grp);
            }
        }

        void BuildGear()
        {
            foreach (var g in Rows.Where(r => r.G.IsGear).GroupBy(r => (r.G.Name.ToLowerInvariant(), r.G.Type)))
            {
                var it = new ECTGearItem { Name = g.First().G.Name, Type = g.Key.Type };
                it.Rows = g.OrderBy(r => r.G.Lod).ToList();
                foreach (var r in it.Rows) it.Errors.AddRange(r.Errors.Select(e => r.MeshName + ": " + e));
                if (it.Rows.GroupBy(r => r.G.Lod).Any(x => x.Count() > 1)) it.Errors.Add("two meshes with the same LOD (join them in Blender)");
                if (it.Rows[0].G.Lod != 0) it.Errors.Add("has no LOD0");
                // "helmet_Gear_Headwear" in helmet.fbx -> helmet_gear_headwear; in kit.fbx -> kit_helmet_gear_headwear
                string stem = ECTNames.Clean(it.Name, "gear") == Model ? it.Name : Model + "_" + it.Name;
                it.PrefabName = ECTGearCore.PrefabName(stem, it.Type);
                it.BundleName = ECTGearCore.BundleName(stem, it.Type);
                it.PrefabPath = PrefabFolder + "/" + it.PrefabName + ".prefab";
                // rigid = everything on the head bone (as glasses, helmets and masks are in EFT); else skinned
                it.Rigid = ECTGearCore.CanBeRigid(it.Type) && it.Errors.Count == 0 && it.Rows.All(OnlyHead);
                if (it.Errors.Count == 0) CheckGear(it);
                Gear.Add(it);
            }
        }

        static bool OnlyHead(ECTRow r)
        {
            var bones = r.Smr.bones;
            int head = Array.FindIndex(bones, b => b != null && b.name.Trim() == ECTGearCore.HeadBone);
            if (head < 0) return false;
            var w = r.Smr.sharedMesh.GetAllBoneWeights();
            for (int i = 0; i < w.Length; i++) if (w[i].weight > 0.001f && w[i].boneIndex != head) return false;
            return true;
        }

        void CheckGear(ECTGearItem it)
        {
            foreach (var r in it.Rows)
            {
                var bind = ECTUtil.BindByBone(r);
                foreach (var kv in bind)
                    if (ECTGearCore.AxisScales(kv.Value).Any(sc => Math.Abs(sc - 1f) > 0.01f))
                    {
                        it.Errors.Add($"{r.MeshName}: the bind pose is scaled (apply scale on the armature and mesh in Blender and export again)");
                        return;
                    }
                if (it.Rigid && !bind.ContainsKey(ECTGearCore.HeadBone)) it.Errors.Add($"{r.MeshName}: not bound to {ECTGearCore.HeadBone}");
                if (!it.Rigid && ECTGearCore.LootTransform(bind, out _) == null) it.Errors.Add($"{r.MeshName}: bound to no torso bone, so its ground model cannot be placed");
            }
        }

        /// <summary>Material name -> the parts using it (Ignore = gear).</summary>
        public Dictionary<string, HashSet<BodyPart>> MaterialUsage()
        {
            var d = new Dictionary<string, HashSet<BodyPart>>();
            foreach (var r in Rows)
                foreach (var m in r.Smr.sharedMaterials)
                {
                    if (m == null) continue;
                    if (!d.TryGetValue(m.name, out var set)) d[m.name] = set = new HashSet<BodyPart>();
                    set.Add(r.G.IsGear ? BodyPart.Ignore : r.P.Part);
                }
            return d;
        }

        ExportSidecar Sidecar()
        {
            string p = Folder + "/" + Path.GetFileNameWithoutExtension(ModelPath) + ".ect.json";
            if (!File.Exists(p)) return null;
            try { return JsonUtility.FromJson<ExportSidecar>(File.ReadAllText(p)); }
            catch (Exception e) { Debug.LogWarning("[EFT Character Toolkit] could not read " + p + ": " + e.Message); return null; }
        }

        /// <summary>Materials the Blender add-on marked as cut-out (&lt;model&gt;.ect.json beside the model).</summary>
        public HashSet<string> CutoutMaterials() => new HashSet<string>(Sidecar()?.cutoutMaterials ?? new string[0]);

        /// <summary>Names, descriptions and prices set in the Blender add-on, by key (see ECTItemInfo).</summary>
        public Dictionary<string, ECTItemInfo> ItemInfos()
        {
            var d = new Dictionary<string, ECTItemInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var i in Sidecar()?.items ?? new ECTItemInfo[0])
                if (i != null && !string.IsNullOrEmpty(i.key)) d[i.key] = i;
            return d;
        }

        public static string ItemKey(ECTGroup g) => g.Part.ToString().ToLowerInvariant() + g.Variant;
        public static string ItemKey(ECTGearItem it) => "gear:" + it.Name.ToLowerInvariant();

        public IEnumerable<string> AllErrors() =>
            Errors.Concat(Groups.SelectMany(g => g.Errors.Select(e => g.PrefabName + ": " + e)))
                  .Concat(Gear.SelectMany(g => g.Errors.Select(e => g.PrefabName + ": " + e)));

        public IEnumerable<string> AllWarnings() => Rows.SelectMany(r => r.Warnings.Select(w => r.MeshName + ": " + w));

        // ---------------------------------------------------------------- finding models

        /// <summary>Model files among the selected assets (a selected folder is searched).</summary>
        public static List<string> ModelsIn(IEnumerable<string> assetPaths)
        {
            var result = new List<string>();
            foreach (var p in assetPaths)
            {
                if (AssetDatabase.IsValidFolder(p))
                    result.AddRange(AssetDatabase.FindAssets("t:Model", new[] { p }).Select(AssetDatabase.GUIDToAssetPath)
                                    .Where(x => x.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)));
                else if (p.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)) result.Add(p);
            }
            return result.Distinct().ToList();
        }
    }
}
