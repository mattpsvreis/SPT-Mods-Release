# Building

The server part is one small DLL. It needs the .NET 10 SDK and an SPT 4.1 install with WTT-CommonLib to reference.

1. Build:
   ```
   dotnet build src -c Release -p:SptRuntime="C:\path\to\SPT\SPT_Runtime"
   ```
   or put `SptRuntime` in `src/build.local.props` (not tracked).
2. Make the mod folder `SPT_Runtime/user/mods/DLCCODHeadPack1/` with:
   - `src/bin/Release/DLCCODHeadPack1.dll`
   - everything in `mod/` (`modinfo.json`, `bundles.json`, `db/`)
   - the head bundles in `bundles/heads/` (from the release archive; they are not part of the source)

The SPT and WTT DLLs are referenced from `SptRuntime` and are not copied into the output.
