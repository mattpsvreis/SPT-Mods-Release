using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using HarmonyLib;
using UnityEngine;

namespace FemReshapeEverything
{
    /// <summary>Kinds of characters that can be reshaped or left alone.</summary>
    internal enum Group
    {
        Me,
        Players,
        Pmcs,
        Scavs,
        Bosses,
        Raiders,
        Other
    }

    /// <summary>Who a body belongs to and what it wears over its clothes.</summary>
    internal sealed class BodyInfo
    {
        public Group Group;
        public bool Armor;
        public bool Rig;
        public bool Reshaped;
        // Retarged System draws another character in its place: not reshaped, but its gear is fitted to her (GearFit).
        public bool Retargeted;
        // Shown as it is made (Reshape body off): its gear is fitted to its own meshes as to hers, not reshaped by the field.
        public bool OwnBody;

        // Whose body this is. Kept once known, because a corpse can lose its player.
        public string ProfileId;
        public bool Known;
        public Player Player;
        public readonly List<Component> Gear = new List<Component>();
        // Which slot each of those pieces is worn in.
        public readonly Dictionary<Component, EquipmentSlot> GearSlots = new Dictionary<Component, EquipmentSlot>();
        // The models worn on the head: helmets, hats and headsets; face covers and glasses.
        public readonly List<GameObject> HeadGear = new List<GameObject>();
        public readonly List<GameObject> FaceGear = new List<GameObject>();
        // The glasses among the face gear: they rest on the nose, so the face never gives way to them; they sit out instead.
        public readonly List<GameObject> EyeGear = new List<GameObject>();
        // A helmet or hat is among the head gear.
        public bool Headwear;
        // The mod folder each worn model's bundle comes from (absent for the game's own), and the worn top's.
        public readonly Dictionary<GameObject, string> GearMod = new Dictionary<GameObject, string>();
        public string OutfitMod;

        // The worn body armor, chest rig and top, for outfit profiles: their keys and names, and what they came from.
        public string ArmorKey, RigKey, TopKey;
        public string ArmorName, RigName, TopName;
        public Item ArmorItem, RigItem;

        // This character's own shape variation: -1 to 1 per slider (regions, then shape sliders), fixed per profile.
        public readonly float[] Variation = new float[Regions.SliderCount];
        public string Seed;
        // When the worn gear was last read, and the reading that was kept.
        public float ReadAt;
        public int GearSig;
        public int ReadEpoch;
    }

    /// <summary>
    /// Reads who a body is (from its player's profile) and its equipment from its slot views (one per equipment slot,
    /// holding the worn item's visuals).
    /// </summary>
    internal static class GearReader
    {
        private static readonly string[] ScavRoles = { "assault", "marksman", "cursedAssault", "assaultGroup", "crazyAssaultEvent" };
        private static readonly string[] RaiderRoles = { "pmcBot", "exUsec", "arenaFighter", "arenaFighterEvent" };
        private static readonly Dictionary<Type, PropertyInfo> ObservedAi = new Dictionary<Type, PropertyInfo>();

        // Worn on the torso, arms and legs, where the body changes. Head slots and weapons are left alone.
        private static readonly HashSet<EquipmentSlot> BodySlots = new HashSet<EquipmentSlot>
        {
            EquipmentSlot.ArmorVest, EquipmentSlot.TacticalVest, EquipmentSlot.Backpack, EquipmentSlot.ArmBand,
            EquipmentSlot.Holster, EquipmentSlot.Scabbard
        };

        // Worn on the head, for the head to fit under (GearFit): true for face covers and glasses.
        private static readonly Dictionary<EquipmentSlot, bool> HeadSlots = new Dictionary<EquipmentSlot, bool>
        {
            { EquipmentSlot.Headwear, false }, { EquipmentSlot.Earpiece, false },
            { EquipmentSlot.FaceCover, true }, { EquipmentSlot.Eyewear, true }
        };

        // Bodies shown without some or all of their gear (the Reshape page's gear choice): read as not wearing those slots.
        internal static readonly Dictionary<PlayerBody, HashSet<EquipmentSlot>> Bare = new Dictionary<PlayerBody, HashSet<EquipmentSlot>>();

        // Head gear whose levels of detail are already looked at, and how far a sound reference point can be from the body.
        private static readonly HashSet<int> LodsChecked = new HashSet<int>();
        private const float LodFarAway = 20f;

        private static bool _logged;
        private static bool _nameSearched;
        private static MethodInfo _localizedName;
        // Goes up when a setting changes what a read keeps, so the next read does not reuse the old lists.
        private static int _readEpoch;

        internal static void InvalidateReads()
        {
            _readEpoch++;
        }

        public static void Read(PlayerBody body, BodyInfo info)
        {
            Identify(body, info);
            int sig = Signature(body);
            if (info.GearSig == sig && info.ReadEpoch == _readEpoch && info.ReadAt > 0f)
            {
                return;
            }
            info.GearSig = sig;
            info.ReadEpoch = _readEpoch;

            info.Armor = info.Rig = info.Headwear = false;
            info.Gear.Clear();
            info.GearSlots.Clear();
            info.HeadGear.Clear();
            info.FaceGear.Clear();
            info.EyeGear.Clear();
            info.GearMod.Clear();
            string seed = info.ProfileId ?? "body" + body.GetInstanceID();
            if (info.Seed != seed)
            {
                info.Seed = seed;
                var random = new System.Random(StableHash(seed ?? ""));
                for (int r = 0; r < Regions.SliderCount; r++)
                {
                    info.Variation[r] = (float)(random.NextDouble() * 2.0 - 1.0);
                }
            }

            ReadTop(body, info);
            Item armor = null, rig = null;
            var views = body.SlotViews;
            if (views == null)
            {
                SetItems(info, armor, rig);
                return;
            }
            int count = 0, worn = 0;
            Bare.TryGetValue(body, out var hidden);
            foreach (var view in views.Where(v => v != null))
            {
                count++;
                var item = view.ContainedItem?.Value;
                if (item == null)
                {
                    continue;
                }
                worn++;
                var slot = view.EquipmentSlot;
                string gearMod = ModBundles.ModOfKey(item.Template?.Prefab?.path);
                if (hidden != null && hidden.Contains(slot))
                {
                    // Hidden on the page: its pieces are still reshaped (ready to show again) but hold nothing in.
                }
                else if (slot == EquipmentSlot.ArmorVest)
                {
                    info.Armor = true;
                    armor = item;
                }
                else if (slot == EquipmentSlot.TacticalVest)
                {
                    info.Rig = true;
                    rig = item;
                    // An armored rig holds the bust like body armor.
                    info.Armor |= CoversChest(item);
                }
                if ((hidden == null || !hidden.Contains(slot)) && HeadSlots.TryGetValue(slot, out bool face))
                {
                    var model = view.ParentedModel?.Value;
                    if (model != null)
                    {
                        RepairLods(body, model);
                        if (gearMod != null)
                        {
                            info.GearMod[model] = gearMod;
                        }
                        (face ? info.FaceGear : info.HeadGear).Add(model);
                        if (slot == EquipmentSlot.Eyewear)
                        {
                            info.EyeGear.Add(model);
                        }
                        info.Headwear |= slot == EquipmentSlot.Headwear;
                    }
                }
                // Gear from a mod is left as made when its switch is off.
                bool keepAsMade = !Plugin.ReshapeModdedGear.Value && ModBundles.IsModded(item.Template?.Prefab?.path);
                if (BodySlots.Contains(slot) && view.Dresses != null && !keepAsMade)
                {
                    foreach (var dress in view.Dresses)
                    {
                        if (dress != null)
                        {
                            info.Gear.Add(dress);
                            info.GearSlots[dress] = slot;
                            if (gearMod != null)
                            {
                                info.GearMod[dress.gameObject] = gearMod;
                            }
                        }
                    }
                }
            }
            SetItems(info, armor, rig);
            if (!_logged && worn > 0)
            {
                _logged = true;
                Plugin.Log.LogInfo($"Gear read: {count} slots, {worn} worn, {info.Gear.Count} gear pieces on the torso and legs" +
                                   (info.Armor ? ", body armor" : "") + (info.Rig ? ", chest rig" : ""));
            }
        }

        /// <summary>
        /// Some head gear (the Black Knight mask) is made with its level of detail measured from a point hundreds of meters
        /// away, and with a far level that is never skinned to the body, so it does not draw on the head. Such a group is
        /// measured from the gear itself and uses the skinned level at every distance.
        /// </summary>
        private static void RepairLods(PlayerBody body, GameObject model)
        {
            if (!model.activeInHierarchy || LodsChecked.Contains(model.GetInstanceID()))
            {
                return;
            }
            bool done = true;
            foreach (var group in model.GetComponentsInChildren<LODGroup>(false))
            {
                var groupTransform = group.transform;
                var bodyPosition = body.transform.position;
                var reference = groupTransform.TransformPoint(group.localReferencePoint);
                if ((reference - bodyPosition).sqrMagnitude < LodFarAway * LodFarAway)
                {
                    continue;
                }
                var lods = group.GetLODs();
                var skinned = new List<Renderer>();
                foreach (var lod in lods)
                {
                    foreach (var r in lod.renderers)
                    {
                        if (r != null && Skinned(r) && (r.bounds.center - bodyPosition).sqrMagnitude < LodFarAway * LodFarAway)
                        {
                            skinned.Add(r);
                        }
                    }
                    if (skinned.Count > 0)
                    {
                        break;
                    }
                }
                if (skinned.Count == 0)
                {
                    done = false; // not on the body yet
                    continue;
                }
                var bounds = skinned[0].bounds;
                foreach (var r in skinned)
                {
                    bounds.Encapsulate(r.bounds);
                }
                Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<Renderer> renderers = skinned.ToArray();
                for (int l = 0; l < lods.Length; l++)
                {
                    var level = lods[l];
                    foreach (var r in level.renderers)
                    {
                        if (r != null && !skinned.Contains(r))
                        {
                            r.enabled = false;
                        }
                    }
                    level.renderers = renderers;
                    lods[l] = level;
                }
                group.SetLODs(lods);
                group.localReferencePoint = groupTransform.InverseTransformPoint(bounds.center);
                Plugin.Log.LogInfo($"Gear levels of detail repaired on {model.name}");
            }
            if (done)
            {
                LodsChecked.Add(model.GetInstanceID());
            }
        }

        private static bool Skinned(Renderer r)
        {
            if (!(r is SkinnedMeshRenderer smr))
            {
                return true;
            }
            var bones = smr.bones;
            return bones != null && bones.Length > 0 && bones[0] != null;
        }

        /// <summary>Armor in the item (its inserts as fitted now) covers the front of the chest.</summary>
        private static bool CoversChest(Item item)
        {
            try
            {
                var holder = item.GetItemComponent<ArmorHolderComponent>();
                if (holder != null)
                {
                    foreach (var collider in holder.ArmorColliders)
                    {
                        if (collider == EBodyPartColliderType.RibcageUp)
                        {
                            return true;
                        }
                    }
                }
                return false;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void SetItems(BodyInfo info, Item armor, Item rig)
        {
            if (armor != info.ArmorItem)
            {
                info.ArmorItem = armor;
                info.ArmorKey = armor != null ? "item:" + armor.TemplateId : null;
                info.ArmorName = null; // looked up when the profile editor shows it
            }
            if (rig != info.RigItem)
            {
                info.RigItem = rig;
                info.RigKey = rig != null ? "item:" + rig.TemplateId : null;
                info.RigName = null;
            }
        }

        /// <summary>The top's model, by name (the same for everyone wearing it).</summary>
        private static void ReadTop(PlayerBody body, BodyInfo info)
        {
            string top = null;
            if (body.BodySkins != null)
            {
                foreach (var kv in body.BodySkins)
                {
                    if (kv.Key == EBodyModelPart.Body && kv.Value is Component skin && skin != null)
                    {
                        top = skin.name.Replace("(Clone)", "").Trim();
                        break;
                    }
                }
            }
            if (top != info.TopName)
            {
                info.TopName = top;
                info.TopKey = string.IsNullOrEmpty(top) ? null : "top:" + top;
                // Matched by the top's model name to the bundle files the mods hold.
                info.OutfitMod = ModBundles.ModOfKey(top);
            }
            if (info.OutfitMod == null && top != null)
            {
                // Else by the bundle of the top the wearer's profile names, else by the start of the top's name.
                info.OutfitMod = ProfileOutfitMod(body, info) ?? ModBundles.ModOfPrefix(top);
            }
        }

        /// <summary>The mod whose bundle holds the top the body's profile wears (the page's profile for the page's character).</summary>
        private static string ProfileOutfitMod(PlayerBody body, BodyInfo info)
        {
            try
            {
                var profile = info.Player?.Profile ?? (body == ReshapePreview.ActiveBody ? PageTabs.Page?.ShownProfile() : null);
                if (profile?.Customization == null || !Singleton<CustomizationSolver>.Instantiated
                    || !profile.Customization.TryGetValue(EBodyModelPart.Body, out var id))
                {
                    return null;
                }
                var templates = Singleton<CustomizationSolver>.Instance._customizationClothingTemplates;
                return templates.TryGetValue(id, out var clothing) ? ModBundles.ModOfKey(clothing?.Prefab?.path) : null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>An item's name as the game shows it, else its short name or template id.</summary>
        internal static string NameOf(Item item)
        {
            try
            {
                if (!_nameSearched)
                {
                    _nameSearched = true;
                    _localizedName = FindLocalizedName();
                }
                if (_localizedName != null && _localizedName.Invoke(null, new object[] { item }) is string name && name.Length > 0)
                {
                    return name;
                }
            }
            catch (Exception)
            {
                _localizedName = null;
            }
            return string.IsNullOrEmpty(item.ShortName) ? item.TemplateId.ToString() : item.ShortName;
        }

        /// <summary>The game's static LocalizedName(Item), wherever it is.</summary>
        private static MethodInfo FindLocalizedName()
        {
            Type[] types;
            try
            {
                types = typeof(Item).Assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types;
            }
            foreach (var type in types)
            {
                if (type == null || !type.IsAbstract || !type.IsSealed)
                {
                    continue; // only static classes
                }
                var method = type.GetMethod("LocalizedName", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Item) }, null);
                if (method != null && method.ReturnType == typeof(string))
                {
                    return method;
                }
            }
            return null;
        }

        /// <summary>
        /// Who the body belongs to: its player; for a corpse the game rebuilt without one (a late Fika join, a
        /// transit), the corpse's profile and side; with neither (menus, the clothing preview), you.
        /// </summary>
        private static void Identify(PlayerBody body, BodyInfo info)
        {
            // The body stays under the same player object; looking it up is only needed once.
            var player = info.Player != null ? info.Player : info.Player = body.GetComponentInParent<Player>();
            if (player != null)
            {
                info.Group = GroupOf(player);
                info.ProfileId = player.ProfileId;
                info.Known = true;
                return;
            }
            var corpse = body.GetComponentInParent<Corpse>();
            if (corpse != null)
            {
                if (!info.Known || info.ProfileId != corpse.PlayerProfileID)
                {
                    info.ProfileId = corpse.PlayerProfileID;
                    info.Group = CorpseGroup(corpse);
                    info.Known = true;
                }
                return;
            }
            if (!info.Known)
            {
                info.Group = Group.Me;
                info.ProfileId = null;
            }
            // Otherwise the owner went away (the body outlives its player): keep what was known.
        }

        private static Group CorpseGroup(Corpse corpse)
        {
            string id = corpse.PlayerProfileID;
            var me = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance.MainPlayer : null;
            if (me != null && me.ProfileId == id)
            {
                return Group.Me;
            }
            if (SharedShapes.Has(id))
            {
                return Group.Players;
            }
            return corpse.Side == EPlayerSide.Savage ? Group.Scavs : Group.Pmcs;
        }

        private static Group GroupOf(Player player)
        {
            if (player.IsYourPlayer)
            {
                return Group.Me;
            }
            if (!IsBot(player))
            {
                return Group.Players;
            }
            var profile = player.Profile;
            string role = profile?.Info?.Settings != null ? profile.Info.Settings.Role.ToString() : "";
            if (Array.IndexOf(RaiderRoles, role) >= 0)
            {
                return Group.Raiders;
            }
            if (role.StartsWith("boss", StringComparison.Ordinal) || role.StartsWith("follower", StringComparison.Ordinal)
                || role == "tagillaHelperAgro")
            {
                return Group.Bosses;
            }
            if (role.StartsWith("pmc", StringComparison.Ordinal) || (profile != null && profile.Side != EPlayerSide.Savage))
            {
                return Group.Pmcs;
            }
            return Array.IndexOf(ScavRoles, role) >= 0 ? Group.Scavs : Group.Other;
        }

        /// <summary>What is worn, in one number. The same number: the lists from the last read still hold.</summary>
        private static int Signature(PlayerBody body)
        {
            unchecked
            {
                int h = 17;
                if (body.BodySkins != null)
                {
                    foreach (var kv in body.BodySkins)
                    {
                        if (kv.Key == EBodyModelPart.Body && kv.Value is Component skin && skin != null)
                        {
                            h = h * 31 + skin.GetInstanceID();
                            break;
                        }
                    }
                }
                if (Bare.TryGetValue(body, out var hidden) && hidden != null)
                {
                    foreach (var slot in hidden)
                    {
                        h = h * 31 + (int)slot;
                    }
                }
                var views = body.SlotViews;
                if (views == null)
                {
                    return h;
                }
                foreach (var view in views.Where(v => v != null))
                {
                    h = h * 31 + (int)view.EquipmentSlot;
                    var item = view.ContainedItem?.Value;
                    h = h * 31 + (item != null ? item.Id.GetHashCode() : 0);
                    var model = view.ParentedModel?.Value;
                    h = h * 31 + (model != null ? model.GetInstanceID() : 0);
                    if (view.Dresses == null)
                    {
                        continue;
                    }
                    foreach (var dress in view.Dresses)
                    {
                        h = h * 31 + (dress != null ? dress.GetInstanceID() : 0);
                    }
                }
                return h == 0 ? 1 : h;
            }
        }

        /// <summary>Bots say so in IsAI; Fika's copies of bots run by the host say so in IsObservedAI.</summary>
        private static bool IsBot(Player player)
        {
            var type = player.GetType();
            if (!ObservedAi.TryGetValue(type, out var prop))
            {
                ObservedAi[type] = prop = AccessTools.Property(type, "IsObservedAI");
            }
            if (prop != null && prop.GetValue(player) is bool observedAi)
            {
                return observedAi;
            }
            return player.IsAI;
        }

        private static int StableHash(string text)
        {
            unchecked
            {
                int h = (int)2166136261;
                foreach (char c in text)
                {
                    h = (h ^ c) * 16777619;
                }
                return h;
            }
        }
    }
}
