# SPT Test Box

A lit, empty box around your character, for looking at a gun. One BepInEx plugin for
SPT 4.1.x: no bundle, no new scene, no patch of the game's code, nothing on the server.

Switch it on in the F12 menu and you stand in a plain room with even light; switch it off and you are back where you
stood, with everything as it was. It works in the hideout (walked in first person) and in a raid on any map.

> Status of 0.12.1: built. Seen in the game with 0.6.0 and 0.7.0: the box in the hideout, the six colours, the live
> sliders and the light setups. Not tried in the game yet: 'Flat box', 'Switch off effects',
> saved looks, previews left alone, raids (freezing bots and time).

## Install
Copy `TestBox.dll` to `<SPT>\BepInEx\plugins\TestBox\`. To remove it, delete that folder and
`<SPT>\BepInEx\config\com.trappuss.testbox.cfg`.

## Use
F12, **trappuss-TestBox**, set **Test box** to a colour. **Off** puts you back. Every entry is read while the box is
on, so a slider shows its effect at once.

While the box is on, everything else of the scene that is drawn is switched off (never destroyed). The game's own 3D
previews (your character in the inventory, a weapon's preview, the modding screen) are left alone: the box's light is
only for cameras that stand in the box. In your own game the box starts Off at every game start and
goes Off by itself when you leave the hideout or the raid.

### Room
| Entry | What it does |
|---|---|
| Test box | Off, White, Grey (neutral mid-grey, for polished parts), Black, Green and Magenta (one flat colour, to cut the gun out of a picture), Custom |
| Custom colour | the colour for Custom |
| Key | optional key: white, grey, off |
| SizeMetres, HeightMetres | the box's size |
| Ceiling | off = open top |
| Grid | a 1 m grid on the floor |
| ApartMetres | how far above you the box is built, so that nothing of the map is inside it; 0 = around you where you stand |

### Look
| Entry | What it does |
|---|---|
| Light setup | Flat, Studio, HardSide, TopDown: sets the sliders below. Move a slider and it goes to Custom |
| Sun, SunPitch, SunYaw | the main light's strength, height and direction |
| Light marker | a small yellow ball on the wall the main light comes from. WhileAdjusting: shown for a few seconds after you move SunPitch or SunYaw. Always, Never |
| Fill | four weaker lights from the other sides and from below |
| Ambient | even light from everywhere |
| Warmth | cool blue to warm orange |
| Shadows | soft shadows from the main light |
| White, GreyValue | how bright the White and the Grey box are |
| Flat box | the walls, floor and top are one flat colour that takes no light and no shadow: their edges cannot be seen and you stand in a plain void. No grid. The gun and hands are still lit |
| Switch off effects | while the box is on, the game's own picture effects on your camera are off: ambient occlusion, bloom, fog and light rays, vignette, grain, colour fringes, drops on the screen. Colour grading, sharpening and anti-aliasing stay |
| SwitchOffVolumes | switch off the scene's post-processing while the box is on |

### Looks
Five slots. Each keeps a whole look under a name: colour, size, ceiling, grid and light. Type a name and
press **Save** to keep the look as it is now; **Load** sets it again; **Clear** empties the slot. A look never
switches the box on: loaded while the box is Off, it sets everything but the colour.

### Raid
| Entry | What it does |
|---|---|
| Use in raids | off = hideout only |
| Freeze AI | while the box is on every bot is switched off, and on again afterwards |
| Freeze time | while the box is on the raid's timer and the map's time of day stand still; you can still move and shoot |

## What the box cannot show
- Light as in a raid (sun, sky, weather, the game's own post-processing): the box is plain on purpose.
- Distances beyond the box (far targets, zeroing).
- Reflections of its own: the floor and walls are matt, and the gun keeps the reflections the game gave it.
- Sound: the place's own reverb stays.
- In a raid your health, hunger and thirst run on while the box is on.

## Check in `BepInEx\LogOutput.log`
Every step writes a line that starts `TestBox:` and says what was done and what was not, for example

    TestBox: on, N hideout renderers off, M lights off, K volumes off; preset white ...
    TestBox: raid: 7 bot(s) switched off, 7 in all
    TestBox: off (switched off), N hideout renderers on again, M lights, K volumes

## Build
    dotnet build -c Release -p:Public=true -p:SptPath="<folder with EscapeFromTarkov.exe>"

Output: `bin\Public\TestBox.dll`. (Without `-p:Public=true` the build also holds hooks for the author's test rig
and goes to `bin\Release`.) The build only reads the game's and BepInEx's DLLs; none of them is in this
repository.

## History
Up to 0.4.4 the mod was called "COD Test Room" (`com.codtestroom`).

## Licence
MIT, see `LICENSE`. It covers this plugin's own code; nothing of the game is in this repository.
