# EFT Character Toolkit

Make your own clothing, heads, hands and gear for SPT (Single Player Tarkov 4.1) in as few clicks as possible.
You name your meshes with a suffix in Blender. The Unity tools then find them, build the game's prefabs and bundles,
and write a ready-to-run SPT server mod.

- **Blender add-on** (`blender/eft_character_toolkit`): EFT's skeleton, pose helpers for your own armature, tagging,
  weight helpers, test poses, item names and prices, checks, export, and **Build mod**. Build mod runs Unity in the
  background, so you never have to open Unity.
- **Unity tools** (`unity/EFTCharacterToolkit`): one window, *Tools > EFT Character Toolkit*, with a **Build Everything** button.

No game assets are included. Model your clothing on the EFT armature. For fitting, bring your own reference body.

## Requirements
- Blender 4.2 or newer.
- The WTT-SDK Unity 2022.3 project. It provides the game's script stubs and the imposter build for the shader bundles.
- SPT 4.1.x with WTT-CommonLib 3.0.x on the server.

## Install
1. Run `INSTALL_BLENDER_ADDON.bat`. Then in Blender open *Edit > Preferences > Add-ons* and enable **EFT Character Toolkit**.
   The add-on carries a copy of the Unity tools.
2. To build from Blender only: open the add-on's preferences (or panel *6* in the sidebar) and set, once:
   - **Unity.exe**: Unity 2022.3.43f1. Leave it empty if Unity Hub installed it; the add-on finds it.
   - **WTT-SDK project**: your WTT-SDK Unity project folder.
   - **SPT mods folder**: `<SPT>\SPT\user\mods`.
   - **Author**: your name.

   The first *Build mod* copies the Unity tools into the project and updates them after an add-on update.
3. To use Unity yourself as well, run `INSTALL_UNITY_TOOLS.bat` and pick your WTT-SDK project folder. Unity
   recompiles and the Console shows `[EFT Character Toolkit] v1.2.1 loaded`.

## Naming
Clothing names follow `[piece_]<part>[variant][_state][_lodN]`.

| Part | Words | Becomes |
|---|---|---|
| top | `upper`, `top`, `torso` | a top (`clothing/<model>_top.bundle`) with its hands |
| pants | `lower`, `bottom`, `pants`, `legs` | pants, with a pistol holster on the right leg |
| head | `head` | a head in the character menu |
| hands | `hands`, `hand`, `arms`, `arm` | the hands shown with the tops of this model |

- **piece**: anything before the part word. `jacket_upper` and `vest_upper` are two meshes of one top.
- **variant**: digits or one letter after the part word (`upper2`, `upper_b`). It makes another top from the same file.
- **state**: an optional alternative mesh that the game swaps in.
  - `_armor` and `_vest` are for tops. The game uses them while body armour or a rig is worn.
  - `_facecover` is for heads. The game uses it while a face cover is worn.
- **LOD**: `_lod1`, `_lod2` and so on mark lower-detail copies. A name with no LOD suffix is LOD0.

Gear names follow `<name>_Gear_<Backpack|Rig|Armor|Headwear|FaceCover|Eyewear|Headset>[_lodN]`.

Headwear, face covers, eyewear and headsets are built as rigid items (like a helmet) when they are weighted only to
the head bone. Everything else is built skinned (like a backpack or a balaclava).

You don't have to type the names: the add-on's *Tag as clothing* and *Tag as gear* buttons write them for you.

## Workflow
**Blender** (open the sidebar with `N`, then the **EFT** tab)

The top of the panel is a checklist: armature, tagged meshes, binding, the last check and the build setup. Below
it, *Next:* names the step to do now. The numbered sections under it fold away.

1. Press *Add EFT armature*.
2. If your model came with its own armature, pose it to EFT's (see *Posing your own model* below). Otherwise model
   on the EFT armature.
3. Select meshes, choose the part (or gear type), and press *Tag as clothing* or *Tag as gear*.
4. Press *Bind to EFT armature* for automatic weights, or weight paint yourself. For helmets, glasses and headsets,
   press *Make rigid head item*.
5. Set the export folder to a folder inside your Unity project's `Assets`, then press *Export to Unity*. It writes:
   - `<model>/<model>.fbx`
   - `<material>_d.png`: the albedo. For cut-out materials, its alpha is the opacity.
   - `<material>_n.png`: the normal map.
   - `<material>_g.png`: the gloss map (1 - roughness).
   - `<model>.ect.json`

Textures are read from each material's Principled BSDF, from the images plugged into:
- Base Color
- Alpha
- Normal (through a Normal Map node)
- Roughness

A material whose Alpha is plugged in or set below 1 becomes a cut-out (hair, fur, patches).

### Build without opening Unity
Press **Build mod**. It:
1. checks the scene;
2. exports to `<WTT project>/Assets/ECT Exports/<model>`;
3. installs or updates the Unity tools in the project;
4. runs Unity in the background, with no window.

A build takes from under a minute to a few minutes. The panel counts the seconds and has a *Cancel* button. When
it finishes, the panel shows either the mod folder with an *Open mod folder* button, or the errors. *Last build log*
in section 6 has every line.

Unity can't open a project twice. If your WTT project is already open in Unity, Build mod still exports, then tells
you to build in Unity's window or to close Unity and press Build mod again.

### Names, prices and mod settings
- **4 Names and prices**: press *Edit names and prices* to give each top, pants, head and gear item its own name,
  description and price. An empty name or a price of 0 keeps the default. They are saved with the .blend and in
  `<model>.ect.json`, so a build in Unity uses them too.
- **5 Mod settings**: the mod's name, version and licence, the traders for clothing and gear, the clothing price,
  and the loyalty level. *Build mod* uses these; Unity's window has its own copy.

### Test poses
In section *3*, *Arms up*, *Crouch*, *Walk* and *Aim* pose the EFT armature so you can see where your weights
stretch or tear. *Reset pose* puts it back; reset before exporting.

### Posing your own model
Nothing is converted for you: you pose your model to EFT's skeleton yourself. The *Pose your model* box has tools
that make this quicker:

1. Press *Add EFT armature*, then pick your model's armature in the box.
2. Press *Guess bone map*. It fills in what it can from common bone names (Mixamo, Unreal, Rigify and others).
   Open *Bone map* and check every row; fingers are behind the *Fingers* toggle. The save and load buttons reuse a
   map for other models with the same skeleton.
3. *Fit size and place* scales your model so its pelvis-to-head height matches EFT's, and puts its pelvis on EFT's.
   Your model must face -Y (Blender's front view). *Compare* warns you when it doesn't.
4. Pose your armature in Pose Mode. To help:
   - *Overlay* shows both skeletons in front of the meshes.
   - *Compare* lists the worst bones by direction and joint distance. Click a row to select that bone.
   - *Align selected bones* turns the selected mapped bones to point the way EFT's do, without changing your bone
     lengths. Do it limb by limb and adjust by hand.
   - *Save pose*, *Restore* and *Reset* let you try things and go back.
5. *Apply pose as rest pose* bakes the pose into your meshes (shape keys included) and makes it the rest pose.
6. *Move weights to EFT armature* merges your bones' weights into EFT's bones by the map. A bone that isn't in the
   map goes to its nearest mapped parent. The meshes are then deformed by the EFT armature, and you can delete your
   armature.

EFT has twist bones in the forearms and thighs. Moved weights land on the first bone of each (`Forearm1`,
`Thigh1`). Weight paint the twist bones if you want the twist.

**Unity** (only if you build there instead of with *Build mod*)
1. Open *Tools > EFT Character Toolkit* and fill in the mod settings once:
   - SPT mods folder: `<SPT>/SPT/user/mods`
   - mod name
   - author
2. Select the exported `.fbx` (or its folder) in the Project window and press *Scan selection*.
3. Press **Build Everything**. It builds the materials, the prefabs (in `<model folder>/Prefabs`), the LZ4 bundles and the mod.
4. Start the SPT server.
   - Clothing is sold by the clothing trader.
   - Gear is sold by the gear trader.
   - Heads are in the character menu.

Rebuilding keeps every item's id (stored in `ect_mod.json` in the mod folder), so profiles that own the items stay valid.

In batch mode:
```
Unity.exe -batchmode -projectPath <project> -executeMethod EFTCharacterToolkit.ECTWindow.BatchBuild -ectModels Assets/Characters/kit/kit.fbx
```
Separate several models with `;`. `-ectSettings <file.json>` uses those mod settings (the `ECTSettings` field
names) instead of the window's. `-ectLog <file>` writes the result as text; its last line is `OK` or `FAILED`.

## The server DLL
`server_template/ECTModTemplate.cs` is the source of `ECTModTemplate.bytes`. Every mod gets a copy with its own
assembly name, namespace and MVID. The copy reads its id, name and versions from `modinfo.json` and loads the mod's
`db/CustomClothing`, `db/CustomHeads` and `db/CustomItems` through WTT-CommonLib. `BUILDING.md` says how to rebuild it.

## License
MIT, see `LICENSE`.
