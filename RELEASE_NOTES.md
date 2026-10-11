## Infinite Everything 2.5.2

For SPT 4.1.x (not 4.0.x). Extract the zip into your SPT folder (the one with `EscapeFromTarkov.exe`), start the server, then in game press F12 > **trappuss-InfiniteEverything**.

A fix release. Everyone who uses Infinite raid time should update.

### Fixed

- Infinite raid time did not work with Fika installed: the raid ended the moment the timer reached zero.
- Without Fika, you could not extract once the raid time had run out: the extraction countdown never finished.
- Turning Infinite raid time off after the time is up now leaves 60 seconds to reach an exit instead of ending the raid at once.
- The hold-R menu showed no highlight on magazines with a light tile colour (seen on mod-added magazines).

### In the zip

- `BepInEx\plugins\InfiniteEverything\` - client plugin
- `SPT_Runtime\user\mods\InfiniteEverything\` - server part (needed for infinite money and hideout fuel/filters)
