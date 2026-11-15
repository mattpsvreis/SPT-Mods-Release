# Building Fem Reshape Everything

To build the mod, only section 2 is needed: the field file `src/FemReshapeEverything/assets/fem_field.bin` is in this
source. Section 1 is how it was made; its reference .blend files are not included.

## Body model template

`src/FemReshapeEverything/BodyModels/Body Model Template.blend` holds the export button from
`tools/bodymodel_export.py`. After changing the field's body or that script, make it again from this folder:

```bash
blender -b --factory-startup --python tools/make_bodymodel_template.py -- src/FemReshapeEverything/assets/fem_field.bin tools/bodymodel_export.py "src/FemReshapeEverything/BodyModels/Body Model Template.blend"
```

A changed body template stops existing `.fembody` files from loading.

## 1. Field file

Needs Blender 4.4+ and Python with `UnityPy` and `numpy` (for example through `uv run --with UnityPy --with numpy`).
Run from this folder. `<SPT>` is the SPT game folder, `<content>` is
`<SPT>/EscapeFromTarkov_Data/StreamingAssets/Windows/assets/content`.

```bash
# Templates out of the .blend. --factory-startup keeps user add-ons from interrupting the load.
blender -b --factory-startup "references/EFT FemShapekeys.blend" --python tools/export_field.py -- tools/out/field_raw.json

# Bind poses and check meshes from the game
python tools/dump_game_meshes.py tools/out/game_meshes.json \
  "<content>/characters/character/prefabs/top_bear_voin.bundle" \
  "<content>/characters/character/prefabs/pants_wild_bomber.bundle" \
  "<content>/characters/character/prefabs/top_usec_acu.bundle" \
  "<content>/hands/bear/bear_hands_skin.bundle"

# The bust sculpt (a shape key on the fem-shaped body template, in its own .blend)
blender -b --factory-startup "references/EFT FemShapekeys Breast.blend" --python tools/export_bust.py -- tools/out/bust_raw.json

# Pack, and check the result against the hand-made ACU top
python tools/pack_field.py tools/out/field_raw.json tools/out/game_meshes.json src/FemReshapeEverything/assets/fem_field.bin tools/out/bust_raw.json
```

`pack_field.py` prints how far the automatic reshape of the ACU top is from the hand-made one (about 0.8 mm mean).

The field that ships then gets its proportions from a MakeHuman body (below), as the "Natural" body model, and keeps
the hand-made shape as "Classic".

### Natural proportions (the shipped field)

The hand-made fem shape is pulled toward the proportions of a MakeHuman woman: a fuller bust over the ribcage, hips and
thighs in proportion to it and softer shoulders. The release field keeps its own vertices and its gear fit; only
the broad shape changes, by up to about 3 cm. Needs Blender, `numpy` and `scipy`, and these files from the MakeHuman
1.x source (https://github.com/makehumancommunity/makehuman, under `makehuman/data`), all together in one folder:

- `3dobjs/base.obj`
- `targets/macrodetails/african-female-young.target`, `asian-female-young.target` and `caucasian-female-young.target`
- `targets/breast/female-young-averagemuscle-averageweight-maxcup-averagefirmness.target` (for `--bustcup`)

Other settings (`--weight`, `--muscle`, `--cup`, `--firm`) read the matching `universal-female-young-*` targets in
`targets/macrodetails/` and the other breast targets; the shipped field does not use them.

```bash
# The MakeHuman woman, posed onto the template (a mix of the three base bodies, a little fuller, subdivided once)
python tools/makehuman_model.py src/FemReshapeEverything/assets/fem_field.bin <makehuman data> tools/out/makehuman.npz --girth 1.34 --bustcup 0.8 --blender <blender>

# Her surface on the template's body, then the template pulled toward it
python tools/fit_model.py src/FemReshapeEverything/assets/fem_field.bin tools/out/makehuman.npz tools/out/fem_field_mh.bin 0.10
python tools/blend_model.py src/FemReshapeEverything/assets/fem_field.bin tools/out/fem_field_mh.bin tools/out/fem_field_natural.bin --bustbase 0.75
```

Run them on the field `pack_field.py` made, then copy `fem_field_natural.bin` over `assets/fem_field.bin`.
`blend_model.py` should report 0 triangles turned and a fem shape max move of about 35 mm; the points it reports
outside the model are the gloves and boots, which it holds. `--bustbase 0.75` moves three quarters of the bust sculpt
into the shape itself, so the bust at 50 sits on the ribcage like a real one. MakeHuman's data is CC0.

Template objects in the .blend: `EFT_Fem_Shapekey_FullBody` (body) and `Hands_BEAR.001` (first-person hands). The bust
sculpt is the `Breast sculpt` shape key of `EFT_Fem_Shapekey_FullBody_AppliedFem_Breast Sculpt`, the body template with
the fem shape applied (same vertices in the same order); the packer checks that it matches.
Unity mesh space is Blender world space with X mirrored.

### Detailed body template (optional)

A denser fem body model can replace the body template, so the fem shape carries the model's detail. Needs `scipy` as
well as `numpy`.

```bash
blender -b --factory-startup model.blend --python tools/export_model.py -- <object> tools/out/model.npz
python tools/fit_model.py src/FemReshapeEverything/assets/fem_field.bin tools/out/model.npz tools/out/fem_field_model.bin
```

`fit_model.py` finds each model point on the current fem body along its normals and puts the new template point at the
same spot on the game's body, so the hands set, the bones and the game body stay as they are. Check what it prints:
the mean distance to the current fem shape should be a few millimetres, and points it drops or folded triangles should
be few, away from the chest. Then copy the output over `assets/fem_field.bin`.

The model:

- One closed, nude, fem-shaped body as a single object, in the same space and pose as `EFT_Fem_Shapekey_FullBody` with
  its fem shape applied (stand it on it in Blender and match it by eye, within a centimetre or two). Head, hands and
  feet can be left out or kept; points more than 5 cm from the current fem body are dropped.
- About 20,000 to 40,000 vertices after modifiers (a Subdivision Surface modifier is applied on export). Each extra
  10,000 adds about 1 MB to the field file and a little to each outfit's build time.
- No skeleton, weights or UVs needed: they come from the game's body.
- Optional: a shape key named `Bust` with a fuller bust, for the Bust slider above 50. Without one the model's own bust
  is grown as a volume: each breast is scaled around a point inside the chest, its base widening with it, filling
  more below than above and settling a little. It is grown in two stages, a halfway one (Bust 75: fuller and rounder,
  little settling) and the full one (Bust 100: wider and lower), so the bust changes shape as the slider rises. Each
  stage has a teardrop profile: above the tip the growth slopes nearly straight down to it instead of bulging like a
  ball. The two breasts overlap a little at the middle and meet in a rounded valley, and a model split down the
  sternum is joined there first. A
  `Bust` key gives one stage, grown in a straight line.
- Its licence must allow redistribution, because the template ships inside the field file.

A field file (version 3) can also carry more body models on the body template: other fem shapes over the same vertices.
The plugin then shows a "Body model" setting to pick one. The field that ships has two, Natural and Classic.
Version 4 adds an optional halfway bust sculpt to the body template and to each body model, which the
plugin puts in the bust's blend shape as an in-between frame. With more than one body model, "Mix in body model" and
"Mix amount (%)" blend a second one into the chosen one.

## 2. Plugin

```bash
cd src/FemReshapeEverything
dotnet build -c Release -p:TarkovDir="<SPT>"                        # -> dist/, laid out like the SPT folder
dotnet build -c Release -p:TarkovDir="<SPT>" -p:DeployToGame=true   # also copies it into the game
```

The same build makes the Fika add-on (`src/FemReshapeEverything.Fika`, giving `FemReshapeEverything.Fika.dll` in the same dist folder)
when it finds a `Fika.Core.dll`: the game's `BepInEx/plugins/Fika/Fika.Core.dll`, else `lib/Fika.Core.dll` in this
folder, or one passed with `-p:FikaCoreDll=<path>`. Without one, the add-on is skipped. Fika's dll is only compiled
against: it is never committed (`lib/` is ignored) or shipped. The add-on was built against Fika 2.4.4.

The add-on is not a BepInEx plugin. Its types are built on Fika's, and the game scans the types of every loaded
assembly at start (Newtonsoft.Json.UnityConverters), so loading it without Fika breaks the game. The main plugin
loads it (`FikaAddon.cs`) only when Fika's plugin is running and Fika.Core has every type the add-on references,
which it reads from the add-on's metadata without loading it. Keep every Fika-typed member in the add-on, never in
the main plugin.

## 3. Server part

Only CATALOGUE's "Equip on click" with gear uses it. Needs the .NET 10 SDK; the SPT packages come from NuGet.

```bash
cd src/FemReshapeEverything.Server
dotnet build -c Release   # -> ../FemReshapeEverything/dist/SPT_Runtime/user/mods/FemReshapeEverything/
```

Build it after the plugin, so both parts are in the one `dist/` folder.

`dist/` is the release archive's layout: zip its `BepInEx` and `SPT_Runtime` folders and add `LICENSE`.
