# Building

Requires the .NET SDK (any version that builds `netstandard2.1`) and an SPT 4.1.6 install to reference.

1. Create `src/ComplicatedCharactersCore/build.local.props` (not tracked):
   ```xml
   <Project>
     <PropertyGroup>
       <GamePath>C:\path\to\your\SPT install</GamePath>
     </PropertyGroup>
   </Project>
   ```
   or pass `-p:GamePath=...` on the command line.
2. Build:
   ```
   dotnet build src/ComplicatedCharactersCore -c Release
   ```
3. Copy `src/ComplicatedCharactersCore/bin/Release/ComplicatedCharactersCore.dll` to `BepInEx/plugins/ComplicatedCharactersCore/` in the game folder.

The game's own DLLs are referenced from `GamePath` and are not copied into the output.

## Retarget data

Retarget's data goes in `BepInEx/plugins/ComplicatedCharactersCore/Retarget/` (`characters.txt`, gear placements, `retarget_*.bundle`). While the old `BepInEx/plugins/RetargedSystem/` folder exists and CCC's does not, that one is read instead. Take `RetargedSystem.dll` itself out; CCC carries that plugin now.
