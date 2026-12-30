# Changelog

## 3.0.0

- SPT 5.0 port. Needs SPT ~5.0.0.
- The RESHAPE tab is added to the Character screen on IL2CPP, stays in the tab row, and opens its page.
- Frame time in the hideout and in raid: the reshape no longer searches every loaded object for the Character screen, and it leaves a shape alone once the clothes and the sliders have not changed.

## 1.0.1

- The RESHAPE tab no longer goes missing when other mods add tabs to the Character screen (Wrist Accessories' WARDROBE took its place in the screen's list). It now sits after the tabs before it, beside other mods' tabs, and never past BACK; with no room left it stays at the right end, drawn over its neighbour.
- New Open RESHAPE page hotkey (F12 settings, no key by default): on the Character screen, opens the RESHAPE page however crowded the tab row is. An Open RESHAPE page button sits beside it in F12 and opens the Character screen first when it isn't open (in raid, open the inventory first).
- Bots are no longer reshaped by default, to save frame time in raids: PMC bots, Scavs, Bosses and followers, Raiders and rogues and Other NPCs start off. A settings file with every bot group still on (the old default) is switched off once; one where you had already switched a group off keeps your choices. Switch them on in RESHAPE > BOTS.

## 1.0.0

- First public release.
