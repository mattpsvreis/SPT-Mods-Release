# Building

The Blender add-on (`blender/eft_character_toolkit`) and the Unity tools (`unity/EFTCharacterToolkit`) are plain
source: Blender and Unity compile them when they load them. Nothing needs building for them.

The one compiled file is `unity/EFTCharacterToolkit/Editor/ECTModTemplate.bytes`, the server DLL that every mod the
toolkit makes ships with. Its source is `server_template/ECTModTemplate.cs`.

## Rebuild the server DLL template

Needs the .NET 10 SDK, and an SPT 4.1.x install with WTT-CommonLib 3.0.x (for `WTT-ServerCommonLib.dll`). The SPT
packages come from NuGet.

```
cd server_template
dotnet build -c Release -p:SptDir="<your SPT folder, the one holding SPT_Runtime>"
```

This writes `bin/Release/EFTAutoMod_ZZZZZZZZZZZZZZZZZZZZZZZZ.dll`. Keep the assembly name: the Unity tools replace
that fixed-length placeholder with each mod's own name.

1. Copy the DLL over `unity/EFTCharacterToolkit/Editor/ECTModTemplate.bytes`.
2. A new build has a new module id (MVID). Print it as C# bytes (PowerShell 7):

   ```
   $g = [Reflection.Assembly]::LoadFile("$PWD\bin\Release\EFTAutoMod_ZZZZZZZZZZZZZZZZZZZZZZZZ.dll").ManifestModule.ModuleVersionId
   ($g.ToByteArray() | % { '0x{0:X2}' -f $_ }) -join ', '
   ```

3. Put those 16 bytes into `TemplateMvid` in `unity/EFTCharacterToolkit/Editor/ECTModCore.cs`. Without this the
   Unity tools stop with "Template DLL did not match the expected layout".

## Install for development

- `INSTALL_BLENDER_ADDON.bat` copies the add-on (with a copy of the Unity tools) into your Blender add-ons folder.
- `INSTALL_UNITY_TOOLS.bat` copies the Unity tools into a WTT-SDK Unity project.
