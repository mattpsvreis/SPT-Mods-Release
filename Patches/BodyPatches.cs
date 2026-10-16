using System;
using System.Collections.Generic;
using System.Reflection;
using EFT;
using EFT.HealthSystem;
using EFT.InventoryLogic;
using HarmonyLib;
using SPT.Reflection.Patching;
using UnityEngine;

namespace InfiniteEverything.Patches
{
    /// <summary>
    /// Infinite health backstop. SetDamageCoeff(0) (PlayerTicker) stops all damage, but ActiveHealthController.Kill
    /// itself is not gated by DamageCoeff, so it is blocked here for the local player while god mode is on.
    /// </summary>
    public class KillPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(ActiveHealthController), nameof(ActiveHealthController.Kill));
        }

        [PatchPrefix]
        private static bool Prefix(ActiveHealthController __instance, EDamageType damageType)
        {
            if (Plugin.On(Plugin.InfiniteHealth) && __instance.Player != null && __instance.Player.IsYourPlayer)
            {
                Plugin.Log.LogInfo($"Infinite health: blocked death ({damageType}).");
                return false;
            }

            return true;
        }
    }

    /// <summary>
    /// Infinite energy and hydration: every loss is cancelled where it is applied (ActiveHealthController.ChangeEnergy;
    /// the regular drain, exhaustion, stimulant side effects all go through it), for the local player only. Gains
    /// from food and drink are untouched. Before 2.5.1 the drain was left alone and refilled four times a second, and
    /// the game pays raid experience and Metabolism skill for every rise (HealthStatisticsManager.OnEnergyChanged,
    /// Player.Skills.EnergyChanged): about 6 experience a minute for doing nothing.
    /// </summary>
    public class EnergyDrainPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(ActiveHealthController), nameof(ActiveHealthController.ChangeEnergy));
        }

        [PatchPrefix]
        private static void Prefix(ActiveHealthController __instance, ref float value)
        {
            if (value < 0f && Plugin.On(Plugin.InfiniteEnergyHydration) && __instance.Player != null && __instance.Player.IsYourPlayer)
            {
                value = 0f;
            }
        }
    }

    /// <summary>The hydration half of <see cref="EnergyDrainPatch"/> (ActiveHealthController.ChangeHydration).</summary>
    public class HydrationDrainPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(ActiveHealthController), nameof(ActiveHealthController.ChangeHydration));
        }

        [PatchPrefix]
        private static void Prefix(ActiveHealthController __instance, ref float value)
        {
            if (value < 0f && Plugin.On(Plugin.InfiniteEnergyHydration) && __instance.Player != null && __instance.Player.IsYourPlayer)
            {
                value = 0f;
            }
        }
    }

    /// <summary>
    /// Infinite stamina. Stamina.Process (every frame, from Physical.Update) and Stamina.Consume (jumps, vaults,
    /// throws, hits...) are the only places Current goes down. After either, the local player's body stamina, arm
    /// stamina and breath (PlayerTicker publishes those three objects) are set back to full.
    /// </summary>
    public class StaminaProcessPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(Stamina), nameof(Stamina.Process));
        }

        [PatchPostfix]
        private static void Postfix(Stamina __instance)
        {
            if (PlayerTicker.IsTracked(__instance))
            {
                PlayerTicker.Fill(__instance);
            }
        }
    }

    public class StaminaConsumePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(Stamina), nameof(Stamina.Consume));
        }

        [PatchPostfix]
        private static void Postfix(Stamina __instance)
        {
            if (PlayerTicker.IsTracked(__instance))
            {
                PlayerTicker.Fill(__instance);
            }
        }
    }

    /// <summary>
    /// Infinite armor durability. Every armor hit (bullets and explosions) ends in ArmorComponent.ApplyDurabilityDamage;
    /// for armor in the local player's inventory the damage is set to 0. Protection is untouched.
    /// </summary>
    public class ArmorDurabilityPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(ArmorComponent), nameof(ArmorComponent.ApplyDurabilityDamage));
        }

        [PatchPrefix]
        private static void Prefix(ArmorComponent __instance, ref float armorDamage)
        {
            try
            {
                if (Plugin.On(Plugin.InfiniteArmor) && MainPlayer.Owns(__instance.Item))
                {
                    armorDamage = 0f;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"{nameof(ArmorDurabilityPatch)}: {ex}");
            }
        }
    }

    /// <summary>
    /// Infinite carry weight. PhysicalBase.UpdateWeightLimits sets the overweight thresholds from skills and health; for
    /// bots (and when EncumberDisabled) the game sets them to 9000-10000 kg. For the local player with the option on
    /// (PlayerTicker.NoWeightPhysical) the same values are used, and the inertia limits too, so OnWeightUpdated computes no
    /// overweight, no walk/sprint limit, no extra stamina drain and no inertia from carried weight. The real weight is
    /// still shown in the inventory.
    /// </summary>
    public class CarryWeightPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(PhysicalBase), nameof(PhysicalBase.UpdateWeightLimits));
        }

        [PatchPostfix]
        private static void Postfix(PhysicalBase __instance)
        {
            if (!ReferenceEquals(__instance, PlayerTicker.NoWeightPhysical) || !Plugin.On(Plugin.InfiniteCarryWeight))
            {
                return;
            }

            __instance.WalkOverweightLimits.Set(9000f, 10000f);
            __instance.BaseOverweightLimits.Set(9000f, 10000f);
            __instance.SprintOverweightLimits.Set(9000f, 10000f);
            __instance.WalkSpeedOverweightLimits.Set(9000f, 10000f);
            Vector3 inertia = __instance.BaseInertiaLimits;
            __instance.BaseInertiaLimits = new Vector3(9000f, 10000f, inertia.z);
        }
    }

    /// <summary>
    /// Infinite raid time. EndByTimerScenario.Update ends the raid (StopGame) once GameTimer.PastTime reaches SessionTime.
    /// With the option on that check is skipped; the clock keeps counting. Turning the option off after the time is up
    /// ends the raid on the next frame, as it would have.
    /// </summary>
    public class RaidTimerPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(EndByTimerScenario), nameof(EndByTimerScenario.Update));
        }

        [PatchPrefix]
        private static bool Prefix()
        {
            return !Plugin.On(Plugin.InfiniteRaidTime);
        }
    }

    /// <summary>
    /// Infinite raid time with Fika. Fika ends the raid in its own component (FikaTimeManager.Update), and Unity gives
    /// no order between that Update and this plugin's. After a pause of more than <see cref="RaidTime"/>'s margin with no
    /// frames (a freeze, the PC asleep) Fika could see the time as up before the raid was made longer. So the raid's
    /// length is also checked right before Fika looks. Only registered when Fika is installed.
    /// </summary>
    public class FikaRaidTimePatch : ModulePatch
    {
        private readonly MethodBase _target;

        private FikaRaidTimePatch(MethodBase target)
        {
            _target = target;
        }

        /// <summary>Null when Fika is not installed (or its time manager has changed).</summary>
        internal static FikaRaidTimePatch Find()
        {
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.GetName().Name != "Fika.Core")
                {
                    continue;
                }

                Type type = assembly.GetType("Fika.Core.Main.Components.FikaTimeManager", false);
                MethodInfo update = type?.GetMethod("Update", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
                if (update == null)
                {
                    Plugin.Log.LogWarning("Fika is installed but its raid timer (FikaTimeManager.Update) was not found. Infinite raid time still works, but a freeze of over a minute near the raid's end can end the raid.");
                    return null;
                }

                return new FikaRaidTimePatch(update);
            }

            return null;
        }

        protected override MethodBase GetTargetMethod()
        {
            return _target;
        }

        [PatchPrefix]
        private static void Prefix()
        {
            RaidTime.Tick();
        }
    }

    /// <summary>
    /// Infinite raid time, the raid's length. Skipping EndByTimerScenario is not enough:
    ///  - GameTimer.GetPastTime never returns more than SessionTime, so once the time is up the game's clock stands
    ///    still and an extraction countdown (EndByExitTrigerScenario.Update) never ends;
    ///  - Fika destroys EndByTimerScenario and ends the raid itself (FikaTimeManager.Update), and marks any exit after
    ///    the time as missing in action (CoopGame.Stop).
    /// All of them compare the clock with GameTimer.SessionTime, so with the option on the session is made longer
    /// shortly before it runs out, again and again. The main on-screen timer keeps its own end time and is not changed.
    /// Turning the option off puts the raid's own length back; past that length a minute is left instead.
    /// </summary>
    internal static class RaidTime
    {
        private static readonly TimeSpan Margin = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan Step = TimeSpan.FromMinutes(60);

        private static GameTimer _timer; // the raid whose own length is in _original
        private static TimeSpan _original;
        private static bool _extended;

        internal static void Tick()
        {
            try
            {
                AbstractGame game = Comfort.Common.Singleton<AbstractGame>.Instantiated ? Comfort.Common.Singleton<AbstractGame>.Instance : null;
                GameTimer timer = game != null && game.Status == GameStatus.Started ? game.GameTimer : null;
                if (timer == null || timer.Status != GameTimer.EGameTimerStatus.Started || !timer.SessionTime.HasValue || !timer.StartDateTime.HasValue)
                {
                    if (game == null)
                    {
                        _timer = null;
                        _extended = false;
                    }

                    return;
                }

                if (!ReferenceEquals(_timer, timer))
                {
                    _timer = timer;
                    _original = timer.SessionTime.Value;
                    _extended = false;
                }

                TimeSpan played = DateTimeExtensions.UtcNow - timer.StartDateTime.Value;
                if (!Plugin.On(Plugin.InfiniteRaidTime))
                {
                    if (_extended)
                    {
                        // Past the raid's own length this would end the raid at once as missing in action, so a
                        // minute is left to reach an exit (also when the master hotkey was pressed by mistake).
                        _extended = false;
                        bool late = played + Margin > _original;
                        timer.ChangeSessionTime(late ? played + Margin : _original);
                        Plugin.Log.LogInfo(late
                            ? $"Infinite raid time off after the raid's own length ({_original}): the raid ends in {Margin.TotalSeconds:0} seconds."
                            : $"Infinite raid time off: the raid's length is back to {_original}.");
                        if (late)
                        {
                            Plugin.Notify($"Infinite raid time is off: the raid ends in {Margin.TotalSeconds:0} seconds");
                        }
                    }

                    return;
                }

                TimeSpan left = timer.SessionTime.Value - played;
                if (left > Margin)
                {
                    return;
                }

                TimeSpan longer = timer.SessionTime.Value + Step;
                if (left < TimeSpan.Zero)
                {
                    longer -= left; // the option was turned on after the time was up
                }

                timer.ChangeSessionTime(longer);
                _extended = true;
                Plugin.Log.LogInfo($"Infinite raid time: the raid's length is now {longer} (its own is {_original}).");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"{nameof(RaidTime)}: {ex}");
            }
        }
    }
}
