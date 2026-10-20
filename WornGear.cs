using System;
using System.Linq;
using System.Threading.Tasks;
using Diz.Jobs;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace HideoutUncensored
{
    /// <summary>
    /// The hideout body is dressed from the shooting range copy of the gear (HideoutPlayer.Create hands that copy to
    /// Player.Init). The game fills the copy only while weapons are drawn and strips it again on every holster, so with
    /// weapons away the character wears no helmet, armor, rig or backpack, in first person or in a photo camera.
    /// This keeps a copy of the visible gear on the body while holstered. Containers are copied empty: nothing in them
    /// can be used or weighs anything, and their contents change nothing about how they look.
    /// </summary>
    internal static class WornGear
    {
        private const float CheckSeconds = 0.5f;

        private static readonly EquipmentSlot[] Slots =
        {
            EquipmentSlot.Headwear,
            EquipmentSlot.Earpiece,
            EquipmentSlot.FaceCover,
            EquipmentSlot.Eyewear,
            EquipmentSlot.ArmorVest,
            EquipmentSlot.TacticalVest,
            EquipmentSlot.Backpack,
            EquipmentSlot.ArmBand,
        };

        /// <summary>What the worn copies were made from (see <see cref="Parts"/>); null while nothing of ours is worn.</summary>
        private static string _worn;

        private static HideoutPlayer _player;
        private static bool _dressing;
        private static bool _checkNow = true;
        private static float _nextCheck;

        /// <summary>Compare the worn copies with the real gear at the next chance, not after the usual wait.</summary>
        internal static void CheckNow()
        {
            _checkNow = true;
        }

        /// <summary>Called every frame while the player is holstered and nothing else is changing the copy.</summary>
        internal static void Tick(HideoutPlayer player, float now)
        {
            if (!ReferenceEquals(player, _player))
            {
                _player = player;
                _worn = null;
                _checkNow = true;
            }

            if (_dressing || (!_checkNow && now < _nextCheck))
            {
                return;
            }

            _checkNow = false;
            _nextCheck = now + CheckSeconds;
            if (!Plugin.Enabled.Value || !Plugin.WearGear.Value)
            {
                if (_worn != null)
                {
                    Strip(player);
                }

                return;
            }

            InventoryEquipment real = player.OriginalInventory?.Inventory?.Equipment;
            if (real != null && Parts(real) != _worn)
            {
                _ = DressAsync(player);
            }
        }

        /// <summary>
        /// The worn items and everything fitted to them through slots (plates, visors, mounts, NVGs), by id. Grid
        /// contents are left out: the copies are worn empty, so packing a backpack changes nothing worth re-dressing.
        /// </summary>
        private static string Parts(InventoryEquipment real)
        {
            var parts = new System.Text.StringBuilder();
            foreach (EquipmentSlot slot in Slots)
            {
                Item item = real.GetSlot(slot).ContainedItem;
                parts.Append('|');
                if (item == null)
                {
                    continue;
                }

                parts.Append(item.Id);
                if (item is CompoundItem compound)
                {
                    foreach (Slot fitted in compound.AllSlots)
                    {
                        Item part = fitted.ContainedItem;
                        if (part != null)
                        {
                            parts.Append(',').Append(part.Id);
                        }
                    }
                }
            }

            return parts.ToString();
        }

        private static bool CanDress(HideoutPlayer player)
        {
            HideoutPlayerOwner owner = HideoutSession.Owner;
            return owner != null && owner.HideoutPlayer == player && !owner.InShootingRange
                && !player.IsUpdateHideoutPlayerInventoryInProgress && !HideoutSession.Recovering;
        }

        private static async Task DressAsync(HideoutPlayer player)
        {
            _dressing = true;
            try
            {
                // a helmet or rig taken from the stash since the hideout loaded has no model loaded yet; a draw does the same
                await HideoutPlayer.UpdateHideoutBundles(player.Profile, JobYieldPriority.Low);
                if (player == null || !CanDress(player) || !Plugin.Enabled.Value || !Plugin.WearGear.Value)
                {
                    return;
                }

                InventoryController copy = player.ShootingRangeInventory;
                InventoryEquipment real = player.OriginalInventory?.Inventory?.Equipment;
                if (copy == null || real == null)
                {
                    return;
                }

                TakeOff(copy);
                foreach (EquipmentSlot slot in Slots)
                {
                    Item item = real.GetSlot(slot).ContainedItem;
                    if (item == null)
                    {
                        continue;
                    }

                    Item twin = EmptyCopy(item);
                    var result = ItemManipulator.AddWithoutRestrictions(twin, copy.Inventory.Equipment.GetSlot(slot).CreateItemAddress(), copy);
                    if (result.Failed)
                    {
                        Plugin.Debug($"Worn gear: {slot} could not be dressed: {result.Error}");
                    }
                }

                // recorded even when a slot failed, so a failing item is not retried until the real gear changes
                _worn = Parts(real);
                Plugin.Debug("Worn gear dressed");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Worn gear could not be dressed: {e}");
            }
            finally
            {
                _dressing = false;
            }
        }

        /// <summary>A copy with the same slots filled (plates, visors, mounts) and every grid left empty.</summary>
        private static Item EmptyCopy(Item item)
        {
            Item twin = item.CloneItem();
            foreach (CompoundItem compound in twin.GetAllItems().OfType<CompoundItem>().ToList())
            {
                if (compound.Grids == null)
                {
                    continue;
                }

                foreach (Grid grid in compound.Grids)
                {
                    grid.RemoveAll();
                }
            }

            return twin;
        }

        /// <summary>
        /// Takes the worn copies off. Runs before every draw, because the draw copies the full gear into the same
        /// slots and an occupied slot would refuse it. Out of the range the game keeps these slots empty, so anything
        /// found there is ours.
        /// </summary>
        internal static void Strip(HideoutPlayer player)
        {
            _worn = null;
            _checkNow = true;
            InventoryController copy = player != null ? player.ShootingRangeInventory : null;
            if (copy != null)
            {
                TakeOff(copy);
            }
        }

        private static void TakeOff(InventoryController copy)
        {
            foreach (EquipmentSlot slot in Slots)
            {
                Item item = copy.Inventory.Equipment.GetSlot(slot).ContainedItem;
                if (item == null)
                {
                    continue;
                }

                var result = ItemManipulator.RemoveWithoutRestrictions(item, copy);
                if (result.Failed)
                {
                    Plugin.Debug($"Worn gear: {slot} could not be taken off: {result.Error}");
                }
            }
        }
    }
}
