# Building

## Plugins (SPT 4.1.x)

Each 4.1 mod has a small server plugin, one project per mod in `src/<Assembly>/`. It registers the mod's clothing and heads through WTT - CommonLib.

1. Copy nothing into the project. Create `src/build.local.props` (not tracked) pointing at an SPT 4.1 install:

   ```xml
   <Project>
     <PropertyGroup>
       <SptRuntime>path\to\SPT_Runtime</SptRuntime>
     </PropertyGroup>
   </Project>
   ```

2. Build a mod: `dotnet build src/<Assembly>/<Assembly>.csproj -c Release`. The DLL is in `src/<Assembly>/bin/Release/net10.0/`.

The SPT 3.x mods (Lots of Gloves, Lara Croft) are JavaScript and need no build.

## Release layout

There is no other compiling. A release is the mod files, zipped per mod.

1. Put each mod's files in `archive/<SPT version>/<Mod>/`, for example `archive/4.1.6/RCTA-Gundam-CODMW3/`, with the mod's own `SPT_Runtime/user/mods/...` layout inside and the rebuilt DLL in place of the old one.
2. Zip each mod folder as `<Mod>.zip`.
3. One release per SPT version holds that version's zips as downloads.

The `archive/` folder is ignored by git; only the zips on the release carry the files.
