# Building Test Box

A BepInEx 5 client plugin for SPT 4.1.x. One C# project, no server part, no asset bundle.

## You need
- The .NET SDK (6 or newer; the project targets `netstandard2.1`).
- An SPT 4.1.x install. The build only reads these DLLs from it; none of them is in this repository:
  - `BepInEx\core\BepInEx.dll`
  - `EscapeFromTarkov_Data\Managed\UnityEngine.dll`, `UnityEngine.CoreModule.dll`, `UnityEngine.InputLegacyModule.dll`,
    `UnityEngine.PhysicsModule.dll`, `UnityEngine.IMGUIModule.dll`, `UnityEngine.TextRenderingModule.dll`,
    `UnityEngine.ImageConversionModule.dll`

## Build the released DLL
From this folder:

    dotnet build -c Release -p:Public=true -p:SptPath="<folder with EscapeFromTarkov.exe>"

Output: `bin\Public\TestBox.dll`. This is the file in the release archive, at `BepInEx\plugins\TestBox\TestBox.dll`.

`SptPath` can also be set once in a file `Directory.Build.props` beside the project (it is in `.gitignore`):

    <Project><PropertyGroup><SptPath>D:\SPT</SptPath></PropertyGroup></Project>

## The other build
Without `-p:Public=true` the output is `bin\Release\TestBox.dll`. It also holds `TestBox.Rig.cs`: hooks for the
author's own test setup (a marker file, a build that throws on request, a texture swap). It is never released.

## Files
- `TestBox.cs`: the entries of the F12 menu, finding the player, switching the box on and off, the walls and lights.
- `TestBox.Raid.cs`: bots and clocks in a raid.
- `TestBox.Looks.cs`: saved looks.
- `TestBox.Rig.cs`: see above; compiled out of the released DLL.

The plugin patches no game method. Game types are reached by name through reflection, so no game assembly is
referenced.
