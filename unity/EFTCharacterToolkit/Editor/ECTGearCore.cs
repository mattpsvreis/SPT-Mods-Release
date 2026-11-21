// EFT Character Toolkit - gear items: names, per-type values and the maths that places the ground model (pure C#).
//
// Evidence (EFT 0.16.9 Assembly-CSharp and the SPT 4.1 game's equipment bundles):
//  * Two kinds of gear prefab; PlayerBody picks by whether the root has a DressItem.
//    Skinned (backpacks, rigs, armour, balaclava): root DressItem {LootPrefab, DressPrefab} + PreviewPivot; child
//    "Loot" (LODGroup, BoxCollider, MeshFilter + MeshRenderer children: the model on the ground); child "Skin",
//    inactive (LODGroup + EFT.Visual.SkinDress {DecalTextureType, Renderers, _lods}) with SkinnedMeshRenderer +
//    Diz.Skinning.Skin children (bone paths "Root_Joint/...", like clothing).
//    Rigid (helmets, hats, glasses, headsets, masks): root LODGroup + PreviewPivot + EFT.Visual.Dress
//    {DecalTextureType, Renderers}; MeshFilter + MeshRenderer children, a BoxCollider on one of them. The game parents
//    the root to Base HumanHead with localPosition 0 and localRotation HeadQ.
//  * Vanilla loot meshes of skinned gear are the worn mesh in the mesh space 174 of 182 vanilla gear skins share
//    (Z up, facing -Y): VanillaBind holds the median bind poses of the torso bones there (spread <= 0.0002).
//  * Per-type values (clone tpl, parents, decal type, preview) from SPT 4.1's items.json / handbook.json and one
//    vanilla prefab per type.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace EFTCharacterToolkit
{
    public enum GearType { Backpack, Rig, Armor, Headwear, FaceCover, Eyewear, Headset }

    public sealed class GearNameResult
    {
        public bool IsGear;
        public string Name = "";
        public GearType Type;
        public int Lod;
    }

    /// <summary>What a gear type is in EFT: how it is worn, what it clones, how its icon is framed.</summary>
    public sealed class GearDefaults
    {
        public string Label;
        public bool Rigid;
        public int DecalTextureType;            // EDecalTextureType: 0 Fabric, 1 Metal, 2 Blood (as vanilla has it)
        public string CloneTpl, CloneName;
        public string ParentId, HandbookParentId;
        public int Price;                       // roubles, a starting value
        public float[] PivotRotation;           // PreviewPivot.pivotRotation (x, y, z, w)
        public float[] IconRotation;            // PreviewPivot.Icon.rotation
        public float BoundsScale, Scale;
        public string PreviewFrom;              // the vanilla prefab the preview values come from
    }

    public sealed class GearItemEntry
    {
        public string ItemId, OfferId;
        public string CloneTpl, ParentId, HandbookParentId;
        public string BundlePath;
        public string Name, ShortName, Description;
        public int FleaPriceRoubles;
        public bool AddToTrader = true;
        public string Trader;                   // WTT trader name ("PEACEKEEPER") or a trader id
        public int LoyaltyLevel = 1;
        public string Currency = "MONEY_ROUBLES";
        public int Price;
        public List<KeyValuePair<string, int>> Barters;    // (item tpl or WTT name, count); null = Price in Currency
        public bool UnlimitedCount = true;
        public int StackObjectsCount = 99;
    }

    public static class ECTGearCore
    {
        // ---------------------------------------------------------------- names

        static readonly Regex BlenderDup = new Regex(@"\.\d{3}$", RegexOptions.CultureInvariant);
        // objects are named "<name>_Gear_<Type>" (LODs "<name>_Gear_<Type>_lod1"); prefabs are "<name>_gear_<type>"
        static readonly Regex GearName = new Regex(
            @"^(?<name>.+?)_Gear_(?<type>Backpack|Rig|Armor|Headwear|FaceCover|Eyewear|Headset)(?:_lod(?<lod>\d+))?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static GearNameResult Parse(string objectName)
        {
            var r = new GearNameResult();
            if (string.IsNullOrWhiteSpace(objectName)) return r;
            var m = GearName.Match(BlenderDup.Replace(objectName.Trim(), ""));
            if (!m.Success) return r;
            r.IsGear = true;
            r.Name = m.Groups["name"].Value;
            r.Type = (GearType)Enum.Parse(typeof(GearType), m.Groups["type"].Value, true);
            r.Lod = m.Groups["lod"].Success ? int.Parse(m.Groups["lod"].Value, CultureInfo.InvariantCulture) : 0;
            return r;
        }

        public static bool IsGearName(string objectName) => Parse(objectName).IsGear;

        /// <summary>Lower-case file / bundle stem "name_type" from a gear name (letters, digits, '-', '_').</summary>
        public static string Stem(string name, GearType t)
        {
            string s = Regex.Replace((name ?? "").Trim().ToLowerInvariant(), @"[^a-z0-9\-]+", "_").Trim(new[] { '_' });
            return (s.Length == 0 ? "gear" : s) + "_" + t.ToString().ToLowerInvariant();
        }

        public static string PrefabName(string name, GearType t)
        {
            string s = Stem(name, t);
            int i = s.LastIndexOf('_');
            return s.Substring(0, i) + "_gear_" + s.Substring(i + 1);
        }

        public static string BundleName(string name, GearType t) => "gear/" + Stem(name, t);

        // ---------------------------------------------------------------- per-type values

        static float[] Q(float x, float y, float z, float w) => new[] { x, y, z, w };

        static readonly Dictionary<GearType, GearDefaults> Table = new Dictionary<GearType, GearDefaults>
        {
            { GearType.Backpack, new GearDefaults {
                Label = "Backpack", Rigid = false, DecalTextureType = 0,
                CloneTpl = "59e763f286f7742ee57895da", CloneName = "Pilgrim tourist backpack",
                ParentId = "5448e53e4bdc2d60728b4567", HandbookParentId = "5b5f6f6c86f774093f2ecf0b", Price = 40000,
                // armor_6b23 turned 180 deg about Z: vanilla backpack loot meshes are separate "Drop" meshes lying flat,
                // so no vanilla backpack value fits a worn-pose loot mesh (not yet checked in game)
                PivotRotation = Q(-0.8434f, 0f, 0f, 0.5373f), IconRotation = Q(-0.6815f, -0.1665f, 0.1636f, -0.6935f),
                BoundsScale = 0.944f, Scale = 0.667f, PreviewFrom = "armor_6b23, turned 180 deg (unchecked)" } },
            { GearType.Rig, new GearDefaults {
                Label = "Tactical rig", Rigid = false, DecalTextureType = 0,
                CloneTpl = "5e4abc1f86f774069619fbaa", CloneName = "Bank Robber chest rig",
                ParentId = "5448e5284bdc2dcb718b4567", HandbookParentId = "5b5f6f8786f77447ed563642", Price = 25000,
                PivotRotation = Q(0f, -0.7826f, -0.6225f, 0f), IconRotation = Q(0.1711f, -0.6861f, -0.6861f, -0.1711f),
                BoundsScale = 0.975f, Scale = 0.667f, PreviewFrom = "rig_alpha" } },
            { GearType.Armor, new GearDefaults {
                Label = "Body armour", Rigid = false, DecalTextureType = 0,
                CloneTpl = "5c0e5bab86f77461f55ed1f3", CloneName = "6B23-1 body armor",
                ParentId = "5448e54d4bdc2dcc718b4568", HandbookParentId = "5b5f701386f774093f2ecf0f", Price = 60000,
                PivotRotation = Q(0f, 0.8434f, 0.5373f, 0f), IconRotation = Q(-0.1665f, 0.6815f, 0.6935f, 0.1636f),
                BoundsScale = 0.944f, Scale = 0.667f, PreviewFrom = "armor_6b23" } },
            { GearType.Headwear, new GearDefaults {
                Label = "Headwear", Rigid = true, DecalTextureType = 1,
                CloneTpl = "5d5e7d28a4b936645d161203", CloneName = "MICH 2001 helmet",
                ParentId = "5a341c4086f77401f2541505", HandbookParentId = "5b47574386f77428ca22b330", Price = 30000,
                PivotRotation = Q(0f, 1f, 0f, 0f), IconRotation = Q(0f, 0.9537f, 0f, -0.3007f),
                BoundsScale = 1.154f, Scale = 1f, PreviewFrom = "helmet_mich2001" } },
            { GearType.FaceCover, new GearDefaults {
                Label = "Face cover", Rigid = true, DecalTextureType = 1,
                CloneTpl = "5b432b6c5acfc4001a599bf0", CloneName = "Skull mask",
                ParentId = "5a341c4686f77469e155819e", HandbookParentId = "5b47574386f77428ca22b32f", Price = 10000,
                PivotRotation = Q(0f, 1f, 0f, 0f), IconRotation = Q(-0.0038f, -0.9761f, -0.0170f, 0.2164f),
                BoundsScale = 0.996f, Scale = 1f, PreviewFrom = "facecover_skullmask" } },
            { GearType.Eyewear, new GearDefaults {
                Label = "Eyewear", Rigid = true, DecalTextureType = 1,
                CloneTpl = "62a61c988ec41a51b34758d5", CloneName = "Oakley SI Gascan glasses",
                ParentId = "5448e5724bdc2ddf718b4568", HandbookParentId = "5b47574386f77428ca22b331", Price = 8000,
                PivotRotation = Q(0f, 0.9986f, -0.0523f, 0f), IconRotation = Q(0.0018f, 0.9980f, -0.0523f, 0.0349f),
                BoundsScale = 0.894f, Scale = 0.8f, PreviewFrom = "glasses_oakley" } },
            { GearType.Headset, new GearDefaults {
                Label = "Headset", Rigid = true, DecalTextureType = 1,
                CloneTpl = "5645bcc04bdc2d363b8b4572", CloneName = "Peltor ComTac 2 headset",
                ParentId = "5645bcb74bdc2ded0b8b4578", HandbookParentId = "5b5f6f3c86f774094242ef87", Price = 20000,
                PivotRotation = Q(0f, 0.9659f, -0.2588f, 0f), IconRotation = Q(0f, -0.9272f, 0f, 0.3746f),
                BoundsScale = 1.343f, Scale = 0.8f, PreviewFrom = "headset_comtacii" } },
        };

        // a face cover weighted below the head is built skinned, like the vanilla balaclava
        static readonly GearDefaults SkinnedFaceCover = new GearDefaults
        {
            Label = "Face cover (skinned)", Rigid = false, DecalTextureType = 2,
            CloneTpl = "572b7f1624597762ae139822", CloneName = "Balaclava",
            ParentId = "5a341c4686f77469e155819e", HandbookParentId = "5b47574386f77428ca22b32f", Price = 6000,
            PivotRotation = Q(0f, -0.7071f, -0.7071f, 0f), IconRotation = Q(-0.1830f, 0.6830f, 0.6830f, 0.1830f),
            BoundsScale = 0.9f, Scale = 0.667f, PreviewFrom = "facecover_balaclava",
        };

        public static GearDefaults Defaults(GearType t) => Table[t];

        /// <summary>The values for a type as built: rigid or skinned (only face covers and head gear can be either).</summary>
        public static GearDefaults Defaults(GearType t, bool rigid)
        {
            var d = Table[t];
            if (d.Rigid == rigid) return d;
            if (!rigid) return t == GearType.FaceCover ? SkinnedFaceCover : SkinnedHead(t);
            return d;                                        // a rigid torso item is refused by the builder
        }

        // headwear, eyewear or a headset weighted beyond the head, or carrying physics / face bones, is built skinned
        // like the balaclava (the game skins it to the player's own bones), but stays in its own slot with its own clone;
        // the preview framing is the balaclava's, as the ground model of a skinned item is in body space
        static readonly Dictionary<GearType, GearDefaults> SkinnedHeads = new Dictionary<GearType, GearDefaults>();
        static GearDefaults SkinnedHead(GearType t)
        {
            if (SkinnedHeads.TryGetValue(t, out var got)) return got;
            var d = Table[t];
            var f = SkinnedFaceCover;
            got = new GearDefaults
            {
                Label = d.Label + " (skinned)", Rigid = false, DecalTextureType = f.DecalTextureType,
                CloneTpl = d.CloneTpl, CloneName = d.CloneName, ParentId = d.ParentId, HandbookParentId = d.HandbookParentId, Price = d.Price,
                PivotRotation = f.PivotRotation, IconRotation = f.IconRotation, BoundsScale = f.BoundsScale, Scale = f.Scale, PreviewFrom = f.PreviewFrom,
            };
            SkinnedHeads[t] = got;
            return got;
        }

        public static bool CanBeRigid(GearType t) => Table[t].Rigid;

        /// <summary>Other vanilla items worth cloning for a type: (label, tpl). The first one is the default.</summary>
        public static List<KeyValuePair<string, string>> ClonePresets(GearType t)
        {
            var d = Table[t];
            var l = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(d.CloneName, d.CloneTpl) };
            if (t == GearType.Headwear) l.Add(new KeyValuePair<string, string>("Knitted cap (no armour)", "572b7fa124597762b472f9d2"));
            if (t == GearType.FaceCover) l.Add(new KeyValuePair<string, string>(SkinnedFaceCover.CloneName, SkinnedFaceCover.CloneTpl));
            return l;
        }

        // helmet_mich2001's mod mount points (localPosition, localRotation x y z w), so attachments the cloned helmet
        // accepts have somewhere to go (they sit where the MICH has them, not fitted to the new model)
        public sealed class Mount { public string Name; public float[] Pos, Rot; }

        public static readonly Mount[] HelmetMounts =
        {
            new Mount { Name = "mod_equipment_002", Pos = new[] { 0f, 0.196f, 0.085f }, Rot = Q(-0.735f, 0f, 0f, 0.678f) },
            new Mount { Name = "mod_mount", Pos = new[] { -0.111f, 0.121f, -0.001f }, Rot = Q(-0.514f, -0.486f, 0.486f, 0.514f) },
            new Mount { Name = "mod_nvg", Pos = new[] { 0f, 0.130f, 0.150f }, Rot = Q(-0.830f, 0f, 0f, 0.558f) },
        };

        /// <summary>Base HumanHead -> rigid head item root, as the game sets it (localRotation; localPosition 0).</summary>
        public static readonly float[] HeadQ = Q(0.5f, -0.5f, -0.5f, -0.5f);

        public static readonly string HeadBone = "Base HumanHead";

        // ---------------------------------------------------------------- vanilla mesh space

        /// <summary>Bones whose vanilla bind pose is used to move a skinned item's loot mesh into vanilla mesh space,
        /// best first (torso bones; the first one the mesh is bound to is used).</summary>
        public static readonly string[] LootFrameBones =
        {
            "Base HumanSpine3", "Base HumanSpine2", "Base HumanSpine1", "Base HumanRibcage", "Base HumanPelvis",
            "Base HumanBackpack", "Base HumanNeck", "Base HumanHead", "Base HumanGear1", "Base HumanGear2", "Base HumanGear3",
            "Base HumanGear4", "Base HumanGear4_1", "Base HumanGear5", "Base HumanLCollarbone", "Base HumanRCollarbone",
            "Base HumanLUpperarm", "Base HumanRUpperarm", "Base HumanLThigh1", "Base HumanRThigh1",
        };

        /// <summary>Median bind pose (row-major 4 x 4) of each torso bone in the vanilla gear mesh space.</summary>
        public static readonly Dictionary<string, float[]> VanillaBind = new Dictionary<string, float[]>
        {
            { "Base HumanSpine3", new[] { 0.006837f, 0.157505f, -0.987494f, 1.31276f, 0.01246f, -0.987453f, -0.157412f, 0.299341f, -0.999899f, -0.011228f, -0.008714f, 0.014819f, 0f, 0f, 0f, 1f } },
            { "Base HumanSpine2", new[] { -0.011339f, -0.214403f, -0.976678f, 1.14523f, -0.023101f, -0.976424f, 0.214616f, -0.20142f, -0.999669f, 0.024996f, 0.006119f, -0.008333f, 0f, 0f, 0f, 1f } },
            { "Base HumanSpine1", new[] { -1.5e-05f, -0.178823f, -0.983881f, 0.989442f, 0.000784f, -0.98388f, 0.178823f, -0.159469f, -1f, -0.000769f, 0.000155f, -0.000139f, 0f, 0f, 0f, 1f } },
            { "Base HumanRibcage", new[] { 1f, 0f, 0f, -0.000683f, 0f, 0f, 0.999999f, -1.55015f, 0f, -0.999999f, 0f, 0.05604f, 0f, 0f, 0f, 1f } },
            { "Base HumanPelvis", new[] { 0f, -0.003489f, -0.999994f, 0.954889f, 0f, -0.999994f, 0.003489f, 0.01293f, -1f, 0f, 0f, 0f, 0f, 0f, 0f, 1f } },
            { "Base HumanBackpack", new[] { 0.008799f, -0.007587f, -0.999932f, 1.21793f, 0.011156f, -0.999907f, 0.007685f, 0.158797f, -0.999899f, -0.011223f, -0.008713f, 0.013172f, 0f, 0f, 0f, 1f } },
            { "Base HumanNeck", new[] { 0.000482f, 0.333162f, -0.942869f, 1.44249f, 0.003489f, -0.942864f, -0.333158f, 0.572958f, -0.999994f, -0.00313f, -0.001617f, 0.003377f, 0f, 0f, 0f, 1f } },
            { "Base HumanHead", new[] { 0f, 0f, -1f, 1.65808f, 4.9e-05f, -0.999999f, 0f, 0.021803f, -1f, -4.9e-05f, 0f, 0.00063f, 0f, 0f, 0f, 1f } },
            { "Base HumanGear1", new[] { -0.023261f, -0.970651f, 0.239366f, -0.279973f, 0.092011f, -0.240493f, -0.96628f, 1.14305f, 0.995486f, -0.000453f, 0.094905f, -0.273608f, 0f, 0f, 0f, 1f } },
            { "Base HumanGear2", new[] { -0.999529f, -0.030398f, -0.004206f, 0.000681f, 0.004955f, -0.024624f, -0.999684f, 1.18785f, 0.030285f, -0.999234f, 0.024764f, -0.173642f, 0f, 0f, 0f, 1f } },
            { "Base HumanGear3", new[] { -0.070282f, 0.9594f, -0.273154f, 0.313319f, -0.061688f, -0.277487f, -0.958747f, 1.14187f, -0.995618f, -0.050532f, 0.078686f, -0.247897f, 0f, 0f, 0f, 1f } },
            { "Base HumanGear4", new[] { 0.01707f, -0.021435f, 0.999624f, -1.2453f, 0.005452f, -0.999753f, -0.02153f, -0.018066f, 0.999839f, 0.005817f, -0.016949f, 0.212498f, 0f, 0f, 0f, 1f } },
            { "Base HumanGear4_1", new[] { 0.01707f, -0.021435f, 0.999624f, -1.11991f, 0.005452f, -0.999753f, -0.02153f, -0.01955f, 0.999839f, 0.005817f, -0.016949f, 0.213509f, 0f, 0f, 0f, 1f } },
            { "Base HumanGear5", new[] { -0.000156f, 0.001652f, -0.999999f, 1.08102f, 0.000769f, -0.999998f, -0.001653f, -0.174638f, -1f, -0.000769f, 0.000155f, -8.7e-05f, 0f, 0f, 0f, 1f } },
            { "Base HumanLCollarbone", new[] { 0.844204f, -0.377592f, 0.38045f, -0.540928f, -0.419505f, -0.907242f, 0.030439f, -0.071342f, 0.333667f, -0.185298f, -0.924299f, 1.4267f, 0f, 0f, 0f, 1f } },
            { "Base HumanRCollarbone", new[] { -0.954662f, 0.07584f, 0.287868f, -0.390745f, -0.013299f, -0.976903f, 0.213264f, -0.32941f, 0.297393f, 0.199767f, 0.933621f, -1.43948f, 0f, 0f, 0f, 1f } },
            { "Base HumanLUpperarm", new[] { 0.591781f, 0.737594f, 0.325189f, -0.417867f, 0.473126f, -0.644435f, 0.600711f, -0.780519f, 0.652645f, -0.201635f, -0.73034f, 1.19283f, 0f, 0f, 0f, 1f } },
            { "Base HumanRUpperarm", new[] { -0.599795f, 0.7348f, 0.316724f, -0.403145f, -0.496188f, -0.652096f, 0.573207f, -0.735157f, 0.627727f, 0.186653f, 0.755723f, -1.22643f, 0f, 0f, 0f, 1f } },
            { "Base HumanLThigh1", new[] { 0.119674f, 0.077028f, 0.989821f, -0.941191f, -0.05892f, -0.994677f, 0.08453f, -0.091187f, 0.991063f, -0.068437f, -0.114498f, 0.199956f, 0f, 0f, 0f, 1f } },
            { "Base HumanRThigh1", new[] { -0.119678f, 0.077024f, 0.98982f, -0.94119f, 0.058955f, -0.994675f, 0.08453f, -0.091191f, 0.991061f, 0.068471f, 0.1145f, -0.199957f, 0f, 0f, 0f, 1f } },
        };

        // ---------------------------------------------------------------- 4 x 4 maths (row-major float[16])

        public static float[] Mul(float[] a, float[] b)
        {
            var r = new float[16];
            for (int i = 0; i < 4; i++)
                for (int j = 0; j < 4; j++)
                {
                    double s = 0;
                    for (int k = 0; k < 4; k++) s += (double)a[i * 4 + k] * b[k * 4 + j];
                    r[i * 4 + j] = (float)s;
                }
            return r;
        }

        /// <summary>Inverse of a rigid transform (rotation + translation, the bind poses here): R^T, -R^T t.</summary>
        public static float[] InverseRigid(float[] m)
        {
            var r = new float[16];
            for (int i = 0; i < 3; i++)
            {
                for (int j = 0; j < 3; j++) r[i * 4 + j] = m[j * 4 + i];
                r[i * 4 + 3] = -(m[0 * 4 + i] * m[3] + m[1 * 4 + i] * m[7] + m[2 * 4 + i] * m[11]);
            }
            r[15] = 1f;
            return r;
        }

        /// <summary>Rotation matrix of a quaternion (x, y, z, w), row-major 4 x 4.</summary>
        public static float[] FromQuat(float[] q)
        {
            double x = q[0], y = q[1], z = q[2], w = q[3];
            return new[]
            {
                (float)(1 - 2 * (y * y + z * z)), (float)(2 * (x * y - z * w)), (float)(2 * (x * z + y * w)), 0f,
                (float)(2 * (x * y + z * w)), (float)(1 - 2 * (x * x + z * z)), (float)(2 * (y * z - x * w)), 0f,
                (float)(2 * (x * z - y * w)), (float)(2 * (y * z + x * w)), (float)(1 - 2 * (x * x + y * y)), 0f,
                0f, 0f, 0f, 1f,
            };
        }

        /// <summary>Column lengths of the 3 x 3 part (1 for a bind pose without scale).</summary>
        public static float[] AxisScales(float[] m) => Enumerable.Range(0, 3)
            .Select(j => (float)Math.Sqrt(m[j] * m[j] + m[4 + j] * m[4 + j] + m[8 + j] * m[8 + j])).ToArray();

        /// <summary>Rotation angle of the 3 x 3 part in degrees.</summary>
        public static float RotationDegrees(float[] m)
        {
            // atan2 of sin and cos, not acos: acos amplifies rounding near 0 deg (6-digit table values read as ~0.1 deg)
            double c = (m[0] + m[5] + m[10] - 1) / 2;
            double x = m[9] - m[6], y = m[2] - m[8], z = m[4] - m[1];
            double s = Math.Sqrt(x * x + y * y + z * z) / 2;
            return (float)(Math.Atan2(s, c) * 180 / Math.PI);
        }

        /// <summary>
        /// Our mesh space -> vanilla gear mesh space for a skinned item's loot mesh: VanillaBind(b)^-1 * ourBind(b) for
        /// the first LootFrameBones entry the mesh has. bindByBone: our mesh's bind poses by bone leaf name.
        /// </summary>
        public static float[] LootTransform(IDictionary<string, float[]> bindByBone, out string bone)
        {
            foreach (var b in LootFrameBones)
                if (bindByBone.TryGetValue(b, out var ours) && VanillaBind.TryGetValue(b, out var van))
                {
                    bone = b;
                    return Mul(InverseRigid(van), ours);
                }
            bone = null;
            return null;
        }

        /// <summary>Our mesh space -> rigid head item root: HeadQ^-1 * ourBind(Base HumanHead).</summary>
        public static float[] RigidTransform(float[] headBind) =>
            Mul(FromQuat(new[] { -HeadQ[0], -HeadQ[1], -HeadQ[2], HeadQ[3] }), headBind);

        // ---------------------------------------------------------------- trader offers

        public static readonly string[] CurrencyNames = { "Roubles", "Dollars", "Euros" };
        public static readonly string[] WttCurrency = { "MONEY_ROUBLES", "MONEY_DOLLARS", "MONEY_EUROS" };
    }
}
