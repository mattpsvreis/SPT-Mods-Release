using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace FemReshapeEverything
{
    /// <summary>
    /// Random gear for the Reshape page's character. It goes on a clone of the equipment made only to be looked at: new items
    /// from the game's item factory that belong to no inventory, shown with no inventory controller. Nothing here takes the
    /// real equipment other than to clone it, nothing goes through an inventory operation, and nothing is sent to the server.
    /// </summary>
    internal static class PreviewGear
    {
        // In this order, each with how often it is worn: what is worn first decides what later slots may hold.
        private static readonly KeyValuePair<EquipmentSlot, float>[] Slots =
        {
            new KeyValuePair<EquipmentSlot, float>(EquipmentSlot.Headwear, 0.85f),
            new KeyValuePair<EquipmentSlot, float>(EquipmentSlot.FaceCover, 0.5f),
            new KeyValuePair<EquipmentSlot, float>(EquipmentSlot.Earpiece, 0.5f),
            new KeyValuePair<EquipmentSlot, float>(EquipmentSlot.Eyewear, 0.4f),
            new KeyValuePair<EquipmentSlot, float>(EquipmentSlot.TacticalVest, 0.75f),
            new KeyValuePair<EquipmentSlot, float>(EquipmentSlot.ArmorVest, 0.75f),
            new KeyValuePair<EquipmentSlot, float>(EquipmentSlot.Backpack, 0.6f),
        };

        private const int Tries = 8;
        private static readonly Dictionary<EquipmentSlot, List<ItemTemplate>> Choices = new Dictionary<EquipmentSlot, List<ItemTemplate>>();

        /// <summary>What to show: the profile's look with random gear on a clone; null if it could not be made apart from the real gear.</summary>
        internal static PlayerVisualRepresentation Make(Profile profile)
        {
            var factory = Singleton<ItemFactory>.Instance;
            if (factory == null || profile?.Inventory?.Equipment == null)
            {
                return null;
            }
            // true asks for a clone, whatever its name says (false hands back the real equipment): the only thing changed below.
            var look = profile.GetVisualEquipmentState(firstLevelItemsOnly: true);
            var equipment = look.Equipment;
            if (equipment == null || ReferenceEquals(equipment, profile.Inventory.Equipment))
            {
                Plugin.Log.LogError("Preview gear: no separate copy of the equipment, nothing changed");
                return null;
            }
            var worn = new List<string>();
            var blocked = new HashSet<string>();
            var placed = new HashSet<string>();
            // What stays as worn goes first, so nothing picked below blocks it.
            foreach (var entry in Slots)
            {
                var kept = Plugin.RandomSlots[entry.Key].Value ? null : equipment.GetSlot(entry.Key)?.ContainedItem;
                if (kept != null)
                {
                    placed.Add(entry.Key.ToString());
                    blocked.UnionWith(kept.GetItemComponent<SlotBlockerComponent>()?.ConflictingSlotNames ?? new string[0]);
                    worn.Add(kept.Template._name);
                }
            }
            foreach (var entry in Slots)
            {
                var slot = equipment.GetSlot(entry.Key);
                if (slot == null || !Plugin.RandomSlots[entry.Key].Value)
                {
                    continue;
                }
                if (slot.ContainedItem != null)
                {
                    slot.RemoveItemWithoutRestrictions();
                }
                string name = entry.Key.ToString();
                if (blocked.Contains(name) || UnityEngine.Random.value > entry.Value)
                {
                    continue;
                }
                var item = Pick(factory, slot, entry.Key, placed, out string[] blocks);
                if (item == null)
                {
                    continue;
                }
                var added = slot.AddWithoutRestrictions(item);
                if (added.Failed)
                {
                    continue;
                }
                placed.Add(name);
                blocked.UnionWith(blocks);
                worn.Add(item.Template._name);
            }
            Plugin.Log.LogInfo($"Preview gear: {(worn.Count > 0 ? string.Join(", ", worn) : "none")}");
            return look;
        }

        /// <summary>The slots the dev browser's GEAR list covers, in the order they are put on.</summary>
        internal static EquipmentSlot[] GearSlots => Slots.Select(s => s.Key).ToArray();

        /// <summary>Every item with a model that each gear slot takes (read from a clone of the equipment's slots).</summary>
        internal static List<KeyValuePair<EquipmentSlot, ItemTemplate>> AllGear(Profile profile)
        {
            var all = new List<KeyValuePair<EquipmentSlot, ItemTemplate>>();
            var factory = Singleton<ItemFactory>.Instance;
            var equipment = Clone(profile);
            if (factory == null || equipment == null)
            {
                return all;
            }
            foreach (var entry in Slots)
            {
                var slot = equipment.GetSlot(entry.Key);
                if (slot != null)
                {
                    all.AddRange(ChoicesFor(factory, slot, entry.Key).Select(t => new KeyValuePair<EquipmentSlot, ItemTemplate>(entry.Key, t)));
                }
            }
            return all;
        }

        /// <summary>A new item of this template that belongs to no inventory, for its picture; null if it cannot be made.</summary>
        internal static Item NewItem(MongoID template)
        {
            try
            {
                return Singleton<ItemFactory>.Instance?.CreateItem(MongoID.Generate(), template, null);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogInfo($"Preview gear: {template} cannot be made: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// What to show: the profile's look with the chosen gear on a clone of the equipment, each in its slot, and whatever
        /// a chosen piece blocks taken off the clone. Null if it could not be made apart from the real gear.
        /// </summary>
        internal static PlayerVisualRepresentation MakeWith(Profile profile, IDictionary<EquipmentSlot, MongoID> chosen)
        {
            var factory = Singleton<ItemFactory>.Instance;
            if (factory == null || profile?.Inventory?.Equipment == null)
            {
                return null;
            }
            var look = profile.GetVisualEquipmentState(firstLevelItemsOnly: true);
            var equipment = look.Equipment;
            if (equipment == null || ReferenceEquals(equipment, profile.Inventory.Equipment))
            {
                Plugin.Log.LogError("Preview gear: no separate copy of the equipment, nothing changed");
                return null;
            }
            var worn = new List<string>();
            var blocked = new HashSet<string>();
            foreach (var entry in Slots)
            {
                if (!chosen.TryGetValue(entry.Key, out var id))
                {
                    continue;
                }
                var slot = equipment.GetSlot(entry.Key);
                if (slot == null)
                {
                    continue;
                }
                if (slot.ContainedItem != null)
                {
                    slot.RemoveItemWithoutRestrictions();
                }
                var item = NewItem(id);
                if (item == null || slot.AddWithoutRestrictions(item).Failed)
                {
                    continue;
                }
                worn.Add(item.Template._name);
                blocked.UnionWith(item.GetItemComponent<SlotBlockerComponent>()?.ConflictingSlotNames ?? new string[0]);
            }
            // What the chosen gear blocks comes off (a chosen piece itself stays, the later one winning).
            foreach (var entry in Slots)
            {
                var slot = equipment.GetSlot(entry.Key);
                if (slot?.ContainedItem != null && blocked.Contains(entry.Key.ToString()) && !chosen.ContainsKey(entry.Key))
                {
                    slot.RemoveItemWithoutRestrictions();
                }
            }
            Plugin.Log.LogInfo($"Preview gear chosen: {(worn.Count > 0 ? string.Join(", ", worn) : "none")}");
            return look;
        }

        /// <summary>A clone of the equipment to read slots from, never the real one; null if none could be made.</summary>
        private static InventoryEquipment Clone(Profile profile)
        {
            if (profile?.Inventory?.Equipment == null)
            {
                return null;
            }
            var equipment = profile.GetVisualEquipmentState(firstLevelItemsOnly: true).Equipment;
            return equipment == null || ReferenceEquals(equipment, profile.Inventory.Equipment) ? null : equipment;
        }

        /// <summary>A new item for the slot that blocks nothing already placed; what it blocks in <paramref name="blocks"/>.</summary>
        private static Item Pick(ItemFactory factory, Slot slot, EquipmentSlot which, HashSet<string> placed, out string[] blocks)
        {
            blocks = new string[0];
            var list = ChoicesFor(factory, slot, which);
            for (int attempt = 0; attempt < Tries && list.Count > 0; attempt++)
            {
                var template = list[UnityEngine.Random.Range(0, list.Count)];
                try
                {
                    var item = factory.CreateItem(MongoID.Generate(), template._id, null);
                    if (item == null || !slot.CheckCompatibility(item))
                    {
                        continue;
                    }
                    var names = item.GetItemComponent<SlotBlockerComponent>()?.ConflictingSlotNames ?? new string[0];
                    if (names.Any(placed.Contains))
                    {
                        continue;
                    }
                    blocks = names;
                    return item;
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogInfo($"Preview gear: {template._name} left out: {ex.Message}");
                    list.Remove(template);
                }
            }
            return null;
        }

        /// <summary>All items in the game the slot takes that have a model: the slot's own filters, read from the templates.</summary>
        private static List<ItemTemplate> ChoicesFor(ItemFactory factory, Slot slot, EquipmentSlot which)
        {
            if (Choices.TryGetValue(which, out var list))
            {
                return list;
            }
            list = new List<ItemTemplate>();
            foreach (var template in factory.ItemTemplates.Values)
            {
                // Most templates have no list of children at all; those with one are groups, not items.
                if (template == null || template.QuestItem || (template.Children != null && template.Children.Count > 0)
                    || template.Prefab == null || string.IsNullOrEmpty(template.Prefab.path))
                {
                    continue;
                }
                if (slot.Filters != null && slot.Filters.Any(f => f != null && Takes(f, template)))
                {
                    list.Add(template);
                }
            }
            Plugin.Log.LogInfo($"Preview gear: {list.Count} items for {which}");
            return Choices[which] = list;
        }

        private static bool Takes(ItemFilter filter, ItemTemplate template)
        {
            return filter.Filter != null && Under(filter.Filter, template)
                   && (filter.ExcludedFilter == null || !Under(filter.ExcludedFilter, template));
        }

        /// <summary>The template or one of its parents is in the list.</summary>
        private static bool Under(MongoID[] ids, ItemTemplate template)
        {
            for (var t = template; t != null; t = t.Parent)
            {
                if (Array.IndexOf(ids, t._id) >= 0)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
