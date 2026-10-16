# Infinite Everything

Everything but always ever. A single-player [SPT](https://sp-tarkov.com) mod with 18 switchable "infinite" options: ammo, magazines, grenades, meds, keys, money, health, stamina, turrets, hideout fuel and more. Every option sits in the F12 menu and works alongside the others. One master hotkey turns the whole mod on or off, and it is **unbound by default**.

| | |
|---|---|
| **SPT** | 4.1.x only (built against 4.1.6, EFT 0.16.9.40743). Not for 4.0.x |
| **Parts** | client plugin (BepInEx) + small server part (needed only for money and hideout fuel) |
| **Affects** | the local player only, never bots |
| **License** | MIT |

## Install

1. Download `InfiniteEverything-<version>.zip` from [Releases](https://github.com/trappuss/SPT-Mods-Release/releases).
2. Extract it into your SPT folder, the one that contains `EscapeFromTarkov.exe`. It adds:
   - `BepInEx\plugins\InfiniteEverything\InfiniteEverything.dll`
   - `SPT_Runtime\user\mods\InfiniteEverything\InfiniteEverythingServer.dll`
3. Start the server. It should log `[Infinite Everything] server part <version> loaded`.
4. Start the game, press **F12** and open **trappuss-InfiniteEverything**.

If you used the old **InfiniteAmmo** plugin, remove it first. The two are marked incompatible, so Infinite Everything won't load while it is installed.

## Options

**Infinite ammo** and **Infinite Magazine Options (Hold-R Scroll Menu)** are on by default; every other option starts off. Turning any option (or the mod) off undoes it right away.

The full list is a spreadsheet: [`docs/options.csv`](docs/options.csv) (GitHub shows it as a sortable table).

| Section | Option | Server part |
|---|---|:-:|
| Weapons | Infinite ammo: reloads never use up magazines or rounds, including the double-tap quick reload. Shotguns, bolt-actions, revolvers, break-actions, grenade launchers and flare guns load to full, even with no rounds on you. R re-arms the RShG-2 | |
| Weapons | Infinite Magazine Options (Hold-R Scroll Menu): pick any compatible magazine or round type, even ones you do not carry (borrowed, inventory unchanged at raid end) | |
| Weapons | Infinite magazine: rounds never leave the magazine, an empty gun is refilled, and the RShG-2 gets a new rocket after every shot | |
| Weapons | Infinite weapon durability | |
| Weapons | Weapon reliability: no malfunctions or overheating | |
| Grenades, items, money | Infinite grenades: same type, same slot, stays selected | |
| Grenades, items, money | Infinite item usage: meds, food, drinks, stims | |
| Grenades, items, money | Infinite key usage: keys, keycards, Labs card | |
| Grenades, items, money | Infinite money, incl. GP coins (non-destructive) | ✔ |
| Player | Infinite health (god mode) | |
| Player | Infinite energy and hydration | |
| Player | Infinite stamina: body, arms, breath | |
| Player | Infinite armor durability | |
| Player | Infinite carry weight | |
| Player | Infinite raid time | Turning it off after the time is up ends the raid 60 seconds later. With Fika each player needs it on. The armored trains still leave on their normal schedule. |
| Turrets | Turret ammo: the belt refills when empty | |
| Turrets | Turret magazine: rounds are never used | |
| Hideout | Infinite fuel and filters | ✔ |

```mermaid
pie showData
    title Options per section (18 total)
    "Weapons" : 5
    "Grenades, items, money" : 4
    "Player" : 6
    "Turrets" : 2
    "Hideout" : 1
```

### Infinite money is non-destructive

No money is ever added to or removed from your stash. While the option is on, the server part skips the charge and the client screens accept the purchase. Turn it off and you have exactly what you had before. In raid, money for paid exfils and BTR services is given back right after you pay, but you still need to carry it.

## Compatibility

- **SPT:** 4.1.x only. It does not work on 4.0.x.
- **Fika:** works. Infinite raid time counts per player, so each player needs it on.
- **UIFixes** (checked against 6.0.4): works, including its "Reload Magazines In-Place" options. When UIFixes turns a reload into an in-place swap, the mod lets that swap finish: the borrowed magazine goes into the gun and your own magazine goes to the rig as a spare.
  - **Version 2.5.2 and older:** with Infinite ammo on, pressing R with no spare magazine could leave a flashing magazine in the rig and block weapon switching. Until you update, turn off "Reload Magazines In-Place" in the UIFixes settings (F12, Item Swapping).
- **The old InfiniteAmmo plugin:** remove it first (see Install).

## How it works

```mermaid
flowchart LR
    subgraph Client["Game (BepInEx plugin)"]
        F12["F12 options / hotkey"] --> P["Harmony patches<br/>reload, shot, throw, meds,<br/>keys, health, stamina..."]
        F12 --> S["StateSync"]
    end
    subgraph Server["SPT server (server part)"]
        R["/infiniteeverything/state"] --> ST[("state.json<br/>per profile")]
        ST --> PAY["PaymentService<br/>charge skipped"]
        ST --> HO["HideoutHelper<br/>fuel/filter drain skipped"]
    end
    S -- "money / hideout on-off<br/>(on change + every 60 s)" --> R
    R -- confirmed --> S
```

Everything except money and hideout runs purely on the client. Money and hideout options only take effect after the server part confirms them. Without the server part those two options do nothing; nothing breaks.

## Build from source

You need the .NET 10 SDK and an SPT 4.1.x install. The game DLLs are referenced from your install and never copied into the repo.

- **`BUILD_AND_INSTALL.bat`** builds both parts, installs them into your SPT folder and packages `dist\InfiniteEverything-<version>.zip`. It asks for the SPT folder once and saves it in `build.local.cfg`, which is not committed.
- **`COLLECT_LOG.bat`** gathers the mod's client and server log lines into `_build\ingame.log`, ready for a bug report.
- The same steps without the script are in [`BUILDING.md`](BUILDING.md). Releases are published to [SPT-Mods-Release](https://github.com/trappuss/SPT-Mods-Release/releases); the listing text for The Forge is in [`docs/FORGE_LISTING.md`](docs/FORGE_LISTING.md).

The version lives in one place, `Directory.Build.props`. Also update `Plugin.PluginVersion` and the server `ModMetadata` to match.

## Notes

- This mod is for single-player SPT only. Play fair.
- See [CHANGELOG.md](CHANGELOG.md) for history.
