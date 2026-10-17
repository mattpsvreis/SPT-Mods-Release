# Building Hideout Uncensored

Two projects: a BepInEx client plugin and a small SPT server mod. All paths are relative to this folder.

## Requirements

- .NET SDK 10 or later (the server part targets .NET 10; the client plugin targets netstandard2.1)
- An SPT 4.1.x install (built against SP-Tushonka 4.1.6, EFT 0.16.9.40743). The client plugin references the game's
  and SPT's assemblies from that install; none of them are copied into the output.
- Internet access for NuGet on the first build (the server part uses the `SPTushonka.*` 4.1.6 packages)

## Client plugin

```
dotnet build HideoutUncensored.csproj -c Release -p:TarkovDir="<SPT folder with EscapeFromTarkov.exe>"
```

Output: `dist\BepInEx\plugins\HideoutUncensored\HideoutUncensored.dll`

Add `-p:DeployToGame=true` to also copy it into `<SPT folder>\BepInEx\plugins\HideoutUncensored\`.
`TarkovDir` can also come from the `TARKOV_DIR` environment variable.

## Server part

```
dotnet build Server\HideoutUncensoredServer.csproj -c Release
```

Output: `Server\dist\SPT_Runtime\user\mods\HideoutUncensored\HideoutUncensoredServer.dll`

## Release archive

A zip that extracts into the SPT folder, with a copy of `LICENSE` in each mod folder:

```
BepInEx\plugins\HideoutUncensored\HideoutUncensored.dll
BepInEx\plugins\HideoutUncensored\LICENSE
SPT_Runtime\user\mods\HideoutUncensored\HideoutUncensoredServer.dll
SPT_Runtime\user\mods\HideoutUncensored\LICENSE
```

## Version

One version for both parts. Keep these three the same:

- `Directory.Build.props` `<Version>`
- `Plugin.PluginVersion` in `Plugin.cs`
- `ModMetadata.Version` in `Server\Mod.cs`
