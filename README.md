# Complicated Characters Core

**SPT 5.0 fork** — Bundle scans allocate the extraction buffer once. Physics substeps share an animation target, and optional integrations use the IL2CPP plugin registry.

## Makes modded characters feel alive

CCC brings four systems into one plugin: **faces**, **physics**, **head tracking** and **retarget**. Each one can be
turned on or off on its own. Head tracking works on every character. Faces, physics and retarget work on characters
made for them, and CCC comes with none: they come with the character packs that use them.

CCC is my add-on to [Fem Reshape Everything](https://github.com/trappuss/SPT-Mods-Release/releases/tag/FemReshapeEverything-v1.0.0),
and it also runs on its own.

**Please report any issues in the comments.** It hasn't been tested on anyone else's hardware yet.

---

## Faces

A head plays its own face animations for what its wearer does: idle, aim, fire, reload, sprint, hit, death and talk,
with natural blinking. Only heads made with face bones are touched.

| Faces | The FACES page |
|---|---|
| ![Faces](media/faces.gif) | ![The FACES page](media/faces-menu.gif) |

- Heads that come with corrective blend shapes (a `FaceShapes/<name>.json` file in CCC's folder) play those with the
  bones.

---

## Physics

Hair, cloth, gear and weapons made with physics bones swing as the character moves. Hair and cloth hang against the
body's own colliders, and hair is kept out of the head and under head gear.

| Physics |
|---|
| ![Physics](media/physics.gif) |

---

## Head tracking

The head and eyes turn to what is nearby, and on menu screens can follow the mouse.

| Head tracking |
|---|
| ![Head tracking](media/tracking.gif) |

- **Looks around** with small glances and a slow drift when there is nothing to look at.
- **Looks at people and loot** nearby when not busy, with a light turn of the upper body.
- **Turns toward sounds:** gunshots, grenades, footsteps and voices, when not in combat. It stays out of the way while
  aiming, reloading, sprinting, and for a while after you shoot or are hit.
- **Can follow the mouse** on menu screens that show the character ("Mouse in menus" on the TRACKING page, off by
  default).
- **Eyes lead the head** on heads that have eye bones, turning in their sockets.

---

## Retarget

A character made for it is drawn on its own mesh, weights and skeleton in place of the game's body, so its
proportions are its own and not EFT's.

| Retarget on and off | Gear on a retargeted body |
|---|---|
| ![Retarget on and off](media/retarget-on-off.gif) | ![Gear fitted to a retargeted body](media/retarget-gear.gif) |

- **Gear gizmo** (off by default; turn on "Gear gizmo on previews"): on the RETARGET page, pick a worn item on the body
  and move or scale it. The fit is saved per item and applies wherever that item is worn on a retarget character.
- **First person:** a character that comes with first-person arms of its own draws them in place of the game's, set
  on the game's knuckles so a smaller hand still holds the gun in its palm.

Its data (`characters.txt`, gear placements, `retarget_*.bundle`) is read from
`BepInEx/plugins/ComplicatedCharactersCore/Retarget/`.

---

## Menus

With Fem Reshape Everything installed, CCC's pages are in the RESHAPE page's sidebar under COMPLICATED CHARACTERS
CORE. Without it, every CCC setting is in the F12 menu. Point at any setting to see what it does in the help bar at
the bottom.

| CCC's pages |
|---|
| ![CCC's pages in the RESHAPE menu](media/menus.gif) |

- **SUMMARY:** one switch per system.
- **THIS CHARACTER:** tracking and faces for the character shown.
- **TRACKING**, **FACES**, **PHYSICS** and **RETARGET:** each system's own settings.
- **PERFORMANCE:** how far out characters get full head tracking detail, and whether head tracking runs on bots and Fika players at all.

Each page shows its everyday settings first and the rest under ALL.

---

## Bots

Faces, physics and retarget work on bots like on any other character. Head tracking on bots is off by default, so their heads show
where the bot is looking. To turn it on, switch on "Bots" on the TRACKING page (and keep "Bots" on the PERFORMANCE page on).

---

## Fika

CCC works in Fika co-op on the characters Fika shows: other people's players and the bots the host runs. Head tracking
on them is set by "Other players" on the TRACKING page and "Fika players" on the PERFORMANCE page.

Everything CCC does is drawn on your own screen and nothing is sent to other players, so each player sees what their
own CCC install shows.

---

## Performance

- **Head tracking is cheapest far away.** Within "Full detail distance" (25 m) characters get every update, eyes
  included. Beyond it they update less often and the eyes stay still, and past "Reduced detail distance" (60 m) head
  tracking stops for them. At most 8 other characters, nearest first, get full detail at once.
- **Off-screen characters are skipped** by head tracking. Your own character and menu characters always count as
  shown.
- **Faces and physics** each have their own "Distance" setting: characters farther from the camera are left alone.

If your frame rate drops, lower those distances, or turn off head tracking on bots and Fika players. With Fem Reshape
Everything installed, the **Performance** card on its SUMMARY page does both in one click.

---

## Fem Reshape Everything

CCC works with [Fem Reshape Everything](https://github.com/trappuss/SPT-Mods-Release/releases/tag/FemReshapeEverything-v1.0.0),
my separate mod that reshapes the clothing, gear and first-person hands of every character to a feminine figure while
the game runs. Fem Reshape is a separate download from its own page.

They are made to work together, and each one also works without the other. With Fem Reshape installed, CCC's
settings are its own pages in the RESHAPE menu, and Fem Reshape's gear fit shapes worn gear onto retargeted bodies.
Turning CCC off, or taking it out, leaves Fem Reshape working as it does on its own.

| Body reshape | Gear reshape | Catalogue |
|---|---|---|
| ![Fem Reshape's body reshape](media/fre-body-upper.gif) | ![Fem Reshape's gear reshape](media/fre-gear-head.gif) | ![Fem Reshape's CATALOGUE tab](media/fre-catalogue.gif) |

---

## For other mods

Every call takes and returns plain types, so a mod can use them by reflection with no reference to CCC.

- `ComplicatedCharactersCore.CccApi.Tags(kind, key)` says what CCC does for an item: `P` physics, `R` retarget, `F` faces, `H` head tracking, `CCC` when all four apply, `""` for none. The key is a prefab path or a bundle name. R comes from the retarget's characters list. P, F and H are learnt when a system first takes the item on, and are also read from every mod bundle on disk in the background at start (only new or changed files on later launches). They are kept in `BepInEx/config/com.trappuss.complicatedcharacterscore.tags.txt`. `TagsChanged` fires when a letter is learnt and when that read finishes.
- Settings: `ToggleIds`, `ToggleLabel`, `ToggleHelp`, `TogglePage`, `ToggleMain`, `GetToggle`, `SetToggle` and the `TogglesChanged` event list, read and set every on/off setting. `Enabled(system)`, `SetEnabled(system, on)` and `EnabledChanged` do the same for a whole system (`retarget`, `head`, `faces`, `physics` or `all`).
- `SetPaused(true)` holds every character as it is. `SetGearReshape(false)` turns off the retarget's gear shaping.
- `Busy(character)` is true while CCC is still changing how a character looks, and `BusyWhy(character)` says what is left, so a mod can keep a loading cover up until it is done.

---

## Requirements

- SPT 5.0. Client plugin only, no server part.
- Technically Optional: [Fem Reshape Everything](#fem-reshape-everything), which gives CCC its settings pages.
- Optional: Fika.

---

## Install

Unzip into your SPT folder. It installs `BepInEx/plugins/ComplicatedCharactersCore/`.

Retarget characters, face clips, face shapes and physics bones come with the character packs I make that use them.

To uninstall, delete `BepInEx/plugins/ComplicatedCharactersCore`. Your settings stay in `BepInEx/config` as the
`com.trappuss.complicatedcharacterscore` files; delete those too for a clean removal.

---

## Upgrading from the separate plugins

CCC replaces Retarged System, COD Faces and Character Physics. Take the old plugins out: `RetargedSystem.dll` (move the other files in that folder into `BepInEx/plugins/ComplicatedCharactersCore/Retarget/`, then the empty `RetargedSystem` folder can go; left where they are, they are still read), the `CODFaces` folder and the `CharacterPhysics` folder. While an old plugin is still installed, CCC leaves that system to it. Faces and Physics settings are copied from the old plugins' config files once.

---

## Building

See [BUILDING.md](BUILDING.md).
