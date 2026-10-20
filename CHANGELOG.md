# Changelog

## 1.3.0 (2026-10-20)

- New: "Wear your gear while holstered" (on by default). The game dresses the hideout character from the copy of
  your gear, and only fills that copy while weapons are drawn, so with weapons away you saw no helmet, armor, rig or
  backpack, in first person or in a photo camera. A copy of the visible gear now stays on. Backpacks and rigs are
  worn empty, so they weigh nothing and nothing in them can be used. Gear changed in the inventory is put on when
  the screen closes.

## 1.2.3 (2026-10-17)

- Fix: with weapons anywhere on, Player Inspector's photo mode put the weapon away and nothing could be drawn until
  photo mode ended. The plugin holstered whenever the player was not in first person, and a photo camera around the
  character shows the player from outside. Weapons now stay while that camera is on (needs Player Inspector 0.16.0 or
  later; with an older one, or without it, nothing changes).

## 1.2.2 (2026-10-17)

- Fix: a draw that got stuck while the weapon was being handed over (seen after coming back from a menu screen)
  left the character unusable. The hideout player is now reset 8 s after the gear has been copied, not 45 s after
  the draw started, so the reset comes before the hands stay frozen for long.

## 1.2.1 (2026-10-11)

No behaviour changes.

- The server part's project link points at the releases page.
- Documentation and comments tidied.

## 1.2.0 (2026-10-09)

First public release.

- Vaulting is on by default and no longer marked experimental. Its option is now called "Vaulting" (a value saved
  under the old name "Vaulting (experimental)" is not carried over).

## 1.1.3 (2026-10-08)

- Fix: a rocket fired in the hideout hung in the air with no effects, and the launcher needed a re-holster.
  `RocketProjectile.Initialize` casts the round to `Rocket`, but the hideout's copied gear is made with
  `Item.CloneItem`, and `Ammo.Clone` always builds a plain `Ammo`. The round in the tube is now swapped for a real
  `Rocket` item just before the shot.
- Skills opt-in, clarified: weapon mastery in this game is only awarded when a shot damages a player or bot
  (`Player.ApplyDamageInfo` calls the shooter's `ExecuteShotSkill`). Shooting targets gives none, in a raid or here.
  The option can only matter with a live target in the hideout.

## 1.1.2 (2026-10-08)

- Fix: the grenade key did nothing ("Trying to get owner of discarded item" in the log). The game remembers a
  preferred grenade on the copied gear's equipment object, which survives a holster while the grenade it points at
  does not. It is now forgotten unless you are carrying it.
- "Remember drawn weapons" now defaults to off. An existing config keeps its saved value.
- With "Debug log" on, each shot counted for weapon mastery is logged.
- New: rocket launchers fire in the hideout. `FirearmController.Idling.SetTriggerPressed` returns early when the
  location is "hideout" and the weapon is a rocket launcher. If building the shot throws there, the fire operation is
  finished cleanly instead of sticking.

## 1.1.1 (2026-10-08)

Fixes the "hands floating, the draw key only shows the notification, nothing works until the game is restarted" state.

What happened: Escape started a holster, a second Escape left first person during the animation, and the game then
fast-forwarded the hands operation. Returning the weapon to its pool threw a NullReferenceException in
`RainCondensatorHelper.SetEnabled` (one of the weapon's rain condensator components had already been destroyed). The
exception escaped `HideoutPlayer.ReleaseShootingRangeInventory`, which never cleared its "in progress" flag, so every
later draw and holster waited forever.

- In the hideout, destroyed rain condensators are skipped instead of throwing.
- Escape is ignored while a draw or holster is running, so the animation is not fast-forwarded halfway.
- If a holster is still "running" after 6 s (a draw: 45 s), the hideout player is reset: empty hands, copied gear
  removed, flags cleared, using the game's own forced reset. A notification says so. No restart needed.
- Hold-reload selector: the selected magazine cell is also enlarged in the hideout, because its colour highlight was
  hard to see.

## 1.1.0 (2026-10-08)

- Slot keys draw that weapon directly.
- Quick slots 4-0 keep the weapons and grenades you bound to them while armed. Consumables stay unbound on purpose.
- Drawn weapons can be remembered between hideout visits (option).
- The area info icons key works while armed.
- Discard in the hideout inventory is no longer destructive: the item (with its contents) is removed and sent back
  in a system message, kept for a year. New **server part** for this. Without it, or if the message fails, nothing is
  discarded. Discarding from the main menu stash is unchanged.
- Opt-in: skill and weapon mastery gain in the hideout.

## 1.0.0 (2026-10-08)

First version.

- Weapons anywhere in the hideout in first person, with a draw / holster key.
- No aiming restriction outside the shooting range.
- Hold reload + scroll magazine selector.
- Prone, drop backpack, grenades, vaulting (opt-in).
- Inventory key and hideout area interactions while armed.
- Health HUD panel and hideout flashlight while armed.
