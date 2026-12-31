# Fem Reshape Everything

**SPT 5.0 fork** — Mesh processing reads blend shapes from Unity’s native buffers and avoids extra vertex copies. Inventory tabs release their callbacks when destroyed.

## The successor to [DLC - Vanilla Fem Clothing](https://sp-mod.com/mod/1994/dlc-vanilla-fem-clothing)

A BepInEx client plugin for SPT 5.0 that reshapes the clothing, gear and first-person hands to be more lady-like OOoOooo and It works on any outfit, modded clothing and gear included. No more bundles, no more broken materials and mismatched names. Open the character screen and pick
the **RESHAPE** tab. Change anything and everything in real-time!

I've included the **original body shape** I made for DLC - Vanilla Fem Clothing, along with other body models I think
you'll enjoy. Despite the name, there are **male body models** too.

**Please report any issues in the comments.** It hasn't been tested on anyone else's hardware yet.

---

## Body reshape

Everything, vanilla or modded, is shaped to fit your character.

| Upper body | Lower body |
|---|---|
| ![Upper body reshape](media/body-upper.gif) | ![Lower body reshape](media/body-lower.gif) |

---

## Gear reshape

Armor, rigs, backpacks, helmets and face covers are fitted to the body and head. It works with almost anything you
throw at it, modded gear included.

| Head, side | Upper body, front | Upper body, back |
|---|---|---|
| ![Head gear fitted to the head](media/gear-head.gif) | ![Gear fitted to the upper body, front](media/gear-upper-front.gif) | ![Gear fitted to the upper body, back](media/gear-upper-back.gif) |

---

## Reshape menus

Press Tab at any time to open the character screen, then pick the **RESHAPE** tab on the far right. If it's a little
overwhelming, stay on the **SUMMARY** page in the **EVERYDAY** view: it shows only the basic settings. Point at any
setting to see what it does in the help bar at the bottom. Press **F7** at any time to turn the reshape on or off, for
a quick before and after.

If other mods' tabs crowd the row, the F12 settings have an **Open RESHAPE page** button and an **Open RESHAPE page
hotkey** (no key by default).

| The RESHAPE page |
|---|
| ![All of the RESHAPE page's menus](media/menus.gif) |

---

## Catalogue

The **CATALOGUE** tab on the RESHAPE page lets you look through every head, upper, lower and piece of gear in the
game, sorted by mod with the newest first, and try them on your character. Nothing you own changes until you toggle **Equip on click**, don't worry before any gear is replaced, a window lists every
item that would be deleted, and nothing changes unless you say yes.

| The CATALOGUE tab |
|---|
| ![The CATALOGUE tab](media/catalogue.gif) |

---

## Body models

Pick the body the sliders work on under **Body model**, and blend a second one in with **Mix in body model**.

- **Classic** is the original hand-made shape from DLC - Vanilla Fem Clothing. **Natural** has real-world
  proportions.
- Extra female models: Athlete, Bulky, Bulky Fit, Husky, Skinny, Small, Stoic, Tactical and Thin.
- Male models: Athlete, Bulky, Husky, Skinny, Small, Stoic and Thin.

Body models are `.fembody` files in `BepInEx/plugins/FemReshapeEverything/BodyModels` or a folder under it, read at
game start. Remove a file to remove that model. A file that can't be used is left out, and the BepInEx log says why.
Body model add-ons on Forge install the same way.

To make your own, `BodyModels` holds `Body Model Template.blend` and `HOW TO MAKE A BODY MODEL.txt`. Sculpt the Body
shape key in Blender 4.4 or newer, press Export in the "Fem Body" sidebar tab, and move the file into the folder.
Only Blender is needed. A body model works on any outfit and with every slider.

---

## Bots

Bots can be reshaped too, using your body model and sliders as the base. They are off by default, to save frame
time in raids. Switch them on in the RESHAPE page's **BOTS** section:

- **Who is reshaped:** one switch each for PMC bots, Scavs, Bosses and followers, Raiders and rogues, and other NPCs.
- **Bot shape strength:** how strongly bots are reshaped, as a share of your own shape.
- **Variation between characters:** gives every other character their own shape around yours, the same each time
  you meet them.
- **Bot bust smallest and largest:** the range bots' bust stays inside.

A body keeps its owner's shape after death and while it's looted.

---

## Fika (Needs more testing)

Fem Reshape works in Fika co-op. Every player picks their own settings: on each PC, "Me" is the person playing there,
and everyone else in the raid is "Other players".

- **Everyone sees the shape each player chose.** `FemReshapeEverything.Fika.dll`, in the plugin folder, sends your
  intensity, body sliders and bust under gear to the other players. A player who turned the reshape off for
  themselves is shown unchanged.
- **Body models aren't sent.** Each player picks their own.
- **Every player needs Fem Reshape** to share shapes. Players without it aren't affected.
- **What you see is still your call.** "Other players (Fika)", "Show Fika players with their own shape" and "Share
  my shape with Fika players" are in the settings. With Fika running, the RESHAPE page's **FIKA** section lists each
  other player: shown or not, with their own shape (SYNC) or one you set.
- **Safe to leave installed.** The add-on is loaded only while Fika is running. If a Fika update no longer has
  everything the add-on uses, it isn't loaded and the BepInEx log says so. Shapes then aren't shared until Fem
  Reshape is updated.

Built against Fika 2.4.4, checked with 2.4.6.

---

## Performance

- **Each outfit is reshaped once.** The work runs on background threads, and the result is saved in `cache/` next to
  the plugin, so the next time that outfit is loaded from the cache. The first time a new outfit shows up can take a
  moment. Deleting `cache/` is always safe.
- **Outfits are prepared ahead.** Outfits and gear the game has loaded but nobody wears yet (bots' outfits while a raid
  loads) are reshaped before they appear. This never runs during a raid.
- **Jiggle is local.** Only characters near the camera and on screen jiggle.
- **The cache cleans itself up.** At game start, results unused for 30 days are deleted, and the cache is kept under
  1000 MB.

If your frame rate drops, try these in the settings:

- Lower "Main thread time per frame (ms)" (default 5) or "Background threads" (default 2).
- Turn off "Bust detail" (it adds a few hundred to a few thousand vertices per outfit).
- Keep bot groups off under "Who is reshaped" (they are off by default).
- With Complicated Characters Core installed, the **Performance** card on SUMMARY makes CCC's head tracking skip bots,
  Fika players and off-screen characters.

---

## Complicated Characters Core

Fem Reshape Everything works with [Complicated Characters Core](https://github.com/trappuss/SPT-Mods-Release/releases/tag/ComplicatedCharactersCore-v1.0.13)
(CCC), my separate mod that makes characters feel alive. CCC is a separate download from its own page.

They are made to work together, and each one also works without the other. Fem Reshape needs nothing from CCC:
turning CCC off or taking it out leaves Fem Reshape working as it does on its own.

| Faces | Physics | Head tracking |
|---|---|---|
| ![Faces](media/ccc-faces.gif) | ![Physics](media/ccc-physics.gif) | ![Head tracking](media/ccc-tracking.gif) |

| Retarget on and off | Gear on a retargeted body | CCC's pages |
|---|---|---|
| ![Retarget on and off](media/ccc-retarget-on-off.gif) | ![Gear fitted to a retargeted body](media/ccc-retarget-gear.gif) | ![CCC's pages in the RESHAPE menu](media/ccc-menus.gif) |

What CCC adds:

- **Faces:** heads play their own face animations for what their wearer does, with natural blinking.
- **Physics:** hair, cloth and gear made with physics bones swing as the character moves.
- **Head tracking:** heads and eyes turn to people, loot and sounds nearby, and can follow the mouse in menus.
- **Retarget:** characters made for it are drawn on their own body and skeleton, and Fem Reshape's gear fit shapes
  worn gear onto them.

With both installed, CCC's pages appear in the RESHAPE page's sidebar under COMPLICATED CHARACTERS CORE, and SUMMARY
gets quick switches for CCC.

---

## Why it replaces my old DLC - Vanilla Fem Clothing Mod

For DLC - Vanilla Fem Clothing, I reshaped every outfit by hand in Blender and rebuilt each one as its own bundle.
That had its limits. Fem Reshape Everything reshapes the clothing while the game runs instead, so it doesn't have them:

| | DLC - Vanilla Fem Clothing | Fem Reshape Everything |
|---|---|---|
| Outfits | 112 made by hand | Every outfit in the game, modded and future ones included |
| Names | Separate copies, without the outfits' real names | The outfits you already own, under their own names |
| Materials | Rebuilt, so they didn't always match vanilla | The vanilla materials and textures, untouched |
| First-person hands | Not reshaped | Reshaped, watches included |
| Gear | Not fitted | Fitted to the body and head |
| Body shape | Fixed | Body models, sliders and presets, applied instantly |
| Download | About 320 MB of bundles | A few MB |
| Profile | Adds clothing to it (needs WTT-CommonLib) | Changes nothing, unless you use Equip on click |

---

## Compatibility

- **Clothing and gear mods:** work as they are. Their outfits and gear are reshaped like the game's own.
- **Female body mods:** for characters that already have a female body, turn off **Reshape body**. Their body and
  clothes then keep their own shape, and worn gear is still fitted to them.
- **DLC - Vanilla Fem Clothing:** not needed. If you keep it installed, its outfits are already reshaped and would be
  reshaped a second time: add their names to "Excluded outfits" to leave them as they are.

---

## Requirements

- SPT 5.0.
- Optional: Fika, for co-op (see [Fika](#fika-needs-more-testing)).
- Optional: [Complicated Characters Core](#complicated-characters-core).

---

## Install

Unzip into your SPT folder. You should end up with:

- `BepInEx/plugins/FemReshapeEverything/FemReshapeEverything.dll`, with `assets/fem_field.bin`, `BodyModels` and
  `FemReshapeEverything.Fika.dll` next to it.
- `SPT_Runtime/user/mods/FemReshapeEverything/FemReshapeEverythingServer.dll`, the server part.

The server part is used only by **Equip on click** in the CATALOGUE, to wear heads and gear for real. Without it,
the plugin works, and heads and gear in the CATALOGUE are a look only.

To uninstall, remove both folders. The plugin folder holds the cache too. Your settings, presets and outfit profiles
stay in `BepInEx/config` as the `com.trappuss.femreshapeeverything` files; delete those too for a clean removal.
