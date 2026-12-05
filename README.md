# SE2 Build and Repair

A free Space Engineers 2 plugin that turns a welder block into a build and repair system: it repairs,
finishes and builds the blocks around it by itself, with parts from its conveyor network.

> **Experimental.** This is an unofficial prototype, not made or checked by Keen Software House. Back up
> your world before using it.

## How to use it

1. Place a Welder block and connect it to your conveyor network and power.
2. Select it in the terminal's control panel. Below its settings, press **Open settings** and then
   **Turn on**.
3. Set the welder's **Mode selection** to On.

Look at the welder from close by to see what it is working on, what is left and which parts are missing.

Every welder has its own settings. **Open settings** shows them in a window of their own, with these pages.
If you prefer them in the control panel itself, press **Use the old panel**. It has the same settings in tabs,
and **Use the new window** switches back until the game is closed.

| Page | What is there |
|---|---|
| Overview | What it is doing and every missing component: what the work still needs and isn't in the welder or in connected storage. **Send to be built** queues those on the connected crafting machines. What is already being made isn't ordered twice. |
| Work area | The box it works in: reach in each direction, how far it is moved away from the welder, and a switch that shows it in the world |
| Welding | Weld or grind first, or only one of them. Weld completely, until blocks work, or only place projected blocks. Look everywhere in the area or only on its own ship. A paint colour to leave alone. |
| Grinding | What to grind down: a paint colour, and grids that are neutral, hostile or have no owner |
| Items | Collecting loose items and emptying the welder into storage |
| Priority | Which kinds of block are welded first, and which aren't welded at all |

The settings are kept in the block's name, as in `Welder [Repair 50 #AQDgEO3X]`, so they are saved with the
world and with blueprints. You can also type `[Repair]` or `[Repair 30]` (range in metres, 5 to 150) in the
name yourself. If the code is damaged, the welder goes back to the default settings.

## What it does

- Repairs damaged blocks and finishes unfinished ones, by priority and then the nearest first.
- Builds projected blocks that can attach to something already there.
- Grinds blocks down, but **only after you choose what**. It never grinds other players' grids, itself, or
  your own ship, except for your blocks in the grind colour. It pauses when there is no room for the parts.
- Collects loose items and dropped backpacks in its area and puts them in connected containers. This is on
  by default.
- Smooths out dents when there is nothing else to do.
- Skips blocks whose parts are missing and tries them again later.
- Several systems in range of each other share the work.
- Uses the game's own welding and grinding, so parts, power, ownership, safe zones and block limits count
  as usual.

## Settings for all welders

`%APPDATA%\SpaceEngineers2\BuildAndRepair\settings.json` is created the first time you start the game with
the plugin. Changes work right away, without restarting.

| Setting | Default | Meaning |
|---|---|---|
| `DefaultRange` | 50 | Range in metres of a welder that has no settings yet |
| `Speed` | 1 | Welding and grinding speed compared with the normal blocks |
| `BlocksAtOnce` | 4 | Blocks one welder works on at the same time |
| `PanelScale` | 1.4 | Size of the text and buttons in the old control panel section |
| `BuildProjections` | true | Off: no welder builds projected blocks |

## Before you run it

A plugin is code that runs with the same access to your PC as any other program, and this one isn't
signed. Only run it if you trust where you got it.

You need Space Engineers 2 from Steam, version 4.0.0.3169 or newer. Unzip the download, close the game and
double-click `launch.cmd`. To start from Steam instead, put this in the game's Launch Options:

```text
-plugins:"C:\path\to\SE2BuildAndRepair.dll"
```

## Known limits

- Single player only.
- It only welds grids owned by you or your faction.
- It doesn't repair itself. Two systems in range of each other do.
- Only the main grid of a projection is built, not its subgrids.
- **Send to be built** orders the components, not the ore or ingots they are made from.
- Items from quests aren't collected.

The log is in `%APPDATA%\SpaceEngineers2\BuildAndRepair\`.

## Credits

- Inspired by the Nanobot Build and Repair System mod for Space Engineers 1. None of its code or assets
  are used.
- Made with AI assistance (Claude) and Keen's
  [PrototypeEngineers skill](https://github.com/KeenSoftwareHouse/Se2PrototypeHubandSkill).
- Uses [Harmony](https://github.com/pardeike/Harmony) by Andreas Pardeike.

## Licence

[MIT](LICENSE). Third-party licences are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Space Engineers is a trademark of Keen Software House. This project isn't affiliated with them.
