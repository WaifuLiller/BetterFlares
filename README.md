# Better Flares

![Angel wings and simulated flare smoke](Preview/wake.jpg)

A BepInEx 5 plugin for *Nuclear Option*: flares simulated in Blender, made to look like real ones.

- **Flames and smoke** drawn from gas simulations instead of the game's sprites. Trails widen, break into puffs and fade.
- **Launch effects**: flares blaze as they leave the aircraft, and some go off with a quick pop of sparks.
- **Light**: brighter, warm white-gold, flickering, and dimming as the flare burns out.
- **Longer burn**: flares burn twice as long to the eye.
- **Smoke that reacts to aircraft**: wingtip wake curls it, engine exhaust tears it into wisps, and helicopter rotors blow
  it down and out along the ground.
- **Angel wings**: on the C-75 Mercator, one press of the countermeasure button pours out an AC-130 style salvo.
  Single player only, and only for your own aircraft.

With the sliders below left at 1, aircraft carry and throw their flares as in the base game. Each flare decoys missiles exactly as in
the base game: to a missile it ends when the game's own flare would, even though
the flame burns on. Angel wings do launch more flares at once than the game does (24 of your ammunition in 1.2 seconds by
default). The rest of the salvo is for show and does not decoy anything.

The pictures here are from a test scene, not from the game.

![Flares by day, dusk, night and overcast](Preview/flares.jpg)

## Install

1. Install [BepInEx 5](https://github.com/BepInEx/BepInEx/releases) for Nuclear Option and run the game once.
2. Put `BetterFlares.dll` in `BepInEx\plugins`.
3. Settings are in `BepInEx\config\local.betterflares.cfg` (created on the first launch).

## Settings

| Setting | Default | |
|---|---|---|
| **Flares** | | |
| `Flare amount` | 1 | how many flares aircraft carry, 0 to 5 times the game's own |
| `Flare ejection force` | 1 | how hard flares are thrown out, 0 to 4 times the game's own |
| `Brightness` | 2 | 1 = the game's own |
| `Burn time` | 2 | 1 = the game's own; looks only |
| `Flicker` | 1 | 0 = off |
| `Spark pops` | 0.15 | share of launches with a pop of sparks |
| **Smoke** | | |
| `Thickness` | 1 | 0 = no smoke |
| `Duration` | 20 | seconds; lower it if many flares cost too much frame rate |
| `Aircraft wake` | 2 | how strongly aircraft stir the smoke; 1 = true to life, 0 = off |
| **Angel wings** | | |
| `Used by` | Mercator | `Off`, `Mercator` or `AllAircraft` |
| `Salvo length` | 12 | each step uses 2 flares of your ammunition |

`Flare amount` and `Flare ejection force` work in single player only, for AI aircraft too. A new amount counts from the next aircraft or rearm
on. In the settings window each has a button that opens a list of all aircraft, those of other mods included. An aircraft follows
the main slider until you move its own.

Fine tuning is under `Advanced` in the file. In the
[Configuration Manager](https://github.com/BepInEx/BepInEx.ConfigurationManager) window, tick "Advanced settings" to see it.

## Building

Needs the .NET SDK and the game with BepInEx installed.

```
dotnet build -c Release -p:PublicBuild=true -p:GameDir="<Nuclear Option folder>"
```

The DLL lands in `bin\Public\netstandard2.1`. Without `PublicBuild=true` you get a different version that also changes how
flares decoy missiles.

`Shaders` holds the shader sources, `Simulation` the scripts behind the baked data in `Assets`; they are kept for
reference and expect the author's folders. `Simulation/FACTS.md` lists the real-life photos and sources the look is
based on.

This is fully AI coded, thanks Claude.
