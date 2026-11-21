# Changelog

## 1.2.1 (2026-11-21)
- The install scripts and *Build mod* skip every hidden folder when they copy the tools.
- `server_template/ECTModTemplate.csproj` and `BUILDING.md`: how to rebuild the server DLL template.

## 1.2.0 (2026-11-21)
- Blender: **Build mod** builds the whole mod from Blender. Unity runs in the background with no window: it
  checks, exports into the WTT-SDK project, installs or updates the Unity tools there, and builds the prefabs,
  bundles and SPT mod. Set Unity, the project and the SPT mods folder once in the add-on's preferences or in
  panel 6. Unity is found automatically when Unity Hub installed it. When the project is open in Unity, the
  export is still written and the panel says to build there.
- Blender: the panel opens with a status list and the next step, followed by numbered sections you can fold.
- Blender: *Names and prices* gives each top, pants, head and gear item its own name, description and price.
  *Mod settings* sets the mod's name, version, licence, traders, clothing price and loyalty level.
- Blender: test poses (arms up, crouch, walk, aim, reset) on the EFT armature show how your meshes bend.
- Unity: the names, descriptions and prices from Blender are used in the mod. The batch build takes
  `-ectSettings <file>` and `-ectLog <file>`, logs every model's problems, and stops before building when there are any.
- `INSTALL_BLENDER_ADDON.bat` copies the Unity tools into the add-on as well, so *Build mod* can install them.

## 1.1.0 (2026-11-21)
- Blender: a *Pose your model* box for models that come with their own armature: bone map (guess, save, load),
  fit size and place, overlay, compare, align selected bones, save/restore/reset pose, apply pose as rest pose
  (shape keys kept), and move weights to the EFT armature. You still do the posing yourself.
- Unity: the mod's `db` folders are created before the JSON files are written. A mod folder is marked as the
  toolkit's before anything else goes into it, so a build that stopped half way can be run again. The game
  script's harmless PreviewPivot error is no longer logged when gear is built.

## 1.0.0 (2026-11-21)
- First release. The Blender add-on tags clothing and gear by name, adds the EFT armature, binds meshes, makes
  rigid head items, fixes weights, checks the scene and exports the FBX and textures. The Unity tools scan the
  export and build the materials, the clothing and gear prefabs, the bundles and the SPT mod.
