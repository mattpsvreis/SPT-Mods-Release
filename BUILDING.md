# Building Infinite Everything

Two projects: a BepInEx client plugin and a small SPT server mod. All paths are relative to this folder.

## Requirements

- .NET SDK 10 or later (the server part targets .NET 10; the client plugin targets netstandard2.1)
- An SPT 4.1.x install (built against SP-Tushonka 4.1.6, EFT 0.16.9.40743). The client plugin references the game's
  and SPT's assemblies from that install; none of them are copied into the output.
- Internet access for NuGet on the first build (the server part uses the `SPTushonka.*` 4.1.6 packages)

## Client plugin

```
dotnet build InfiniteEverything.csproj -c Release -p:TarkovDir="<SPT folder with EscapeFromTarkov.exe>"
```

Output: `dist\BepInEx\plugins\InfiniteEverything\InfiniteEverything.dll`

Add `-p:DeployToGame=true` to also copy it into `<SPT folder>\BepInEx\plugins\InfiniteEverything\`.
`TarkovDir` can also come from the `TARKOV_DIR` environment variable.

## Server part

```
dotnet build Server\InfiniteEverythingServer.csproj -c Release
```

Output: `Server\dist\SPT_Runtime\user\mods\InfiniteEverything\InfiniteEverythingServer.dll`

## One step

`BUILD_AND_INSTALL.bat` runs both builds, installs them into the SPT folder (asked once, saved in `build.local.cfg`,
which is not committed) and writes the release archive `dist\InfiniteEverything-<version>.zip`. Close the game and
the SPT server first.

## Release archive

A zip that extracts into the SPT folder, with a copy of `LICENSE` in each mod folder:

```
BepInEx\plugins\InfiniteEverything\InfiniteEverything.dll
BepInEx\plugins\InfiniteEverything\LICENSE
SPT_Runtime\user\mods\InfiniteEverything\InfiniteEverythingServer.dll
SPT_Runtime\user\mods\InfiniteEverything\LICENSE
```

## Version

One version for both parts. Keep these three the same:

- `Directory.Build.props` `<Version>`
- `Plugin.PluginVersion` in `Plugin.cs`
- `ModMetadata.Version` in `Server\Mod.cs`
