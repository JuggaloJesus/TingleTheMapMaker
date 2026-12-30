# Tingle the Map Seller

A mod for [Triforge](https://github.com/Lejiww/Triforge) (the fan-made
*A Link to the Past* port) by **Hyper Kasual Ent.**

Tingle drifts over Hyrule on his balloon, Maple-style, once Link has the
bow. Shoot him down with an arrow, talk to him, and he will sell you any
dungeon map you do not have for **100 rupees**.

## Features

- Random balloon flybys on outdoor screens (1-in-6 roll + roam roll, pity
  guarantee, guaranteed first appearance after getting the bow), with a
  mid-screen hover as your shooting window and a sun/night/weather-aware
  ground shadow (Living World aware, works without it).
- Arrows (silver too) pop the balloon. He falls, steers to safe ground —
  beside trees, never into deep water or pits — lands, and lives on the
  ground: faces Link, hops, dances, checks his map. Sword/bomb him and he
  flinches with a squawk; he is never hostile.
- Talk (A) to open Tingle's Wares, his store screen: all 13 dungeon maps
  listed (owned greyed, never sold twice), 100 rupees each, buy in place.
  Two themes (Parchment/Dark) via the Store Theme setting or in-store
  X/Page Down, Tab, or the theme pill. Broke/decline/all-maps-owned
  dialogue, farewell dance and departure. Link holds up the game's own
  dungeon-map graphic after buying (decoded at runtime from the player's
  game data; no game asset ships in the package). He remembers you per
  game file (met, purchases, flybys seen, last region).
- Fog of war: the world map is fogged where Link has not been; buying a
  map clears the fog around that dungeon. Guaranteed flybys at story
  places on top of the random ones.
- The Tingle Tuner (200 rupees, one-time, featured in Tingle's Wares):
  a real inventory item. Using it unlocks/calls local 2P Tingle — a
  second player flies Tingle on the same keyboard (numpad and/or IJKL;
  two controllers on one PC cannot be told apart by the game) and drops
  the game's real bombs — 10 rupees each from Link's wallet by default,
  aim reticle, indoors allowed, P1's arrows cannot pop P2. NPC
  encounters pause while joined. The 2P Tingle setting is a master
  switch (default On). 2P Tingle is controllable only after buying
  the Tingle Tuner from Tingle for 200 rupees — no debug bypass.
  Tuner art is an original AI-generated image made for this mod.
- Achievements: *Spotted Tingle!* and hidden *Tingle Watcher* (10 spots).
- Settings (in-game: Options → MODS tab → Tingle the Map Seller):
  Encounters Rare/Normal/Often; Map Fog On/Off; Story Spots On/Off;
  Store Theme Parchment/Dark; 2P Tingle Off/On; Bomb Cost
  Free/5/10/20; 2P Keys Both/Numpad/IJKL. (Debug options are owner-only:
  compiled out of this catalogue build entirely; only the author's
  private build carries a Debug Spawn ticker and Spawn Tingle control.)

This is the **catalogue build**: engine sounds only. A private playtest
build adds spliced voice clips; that audio is other-game material and is
deliberately not in this source tree or package (see CREDITS.txt).

## Building

Requires the .NET 9 SDK and Triforge API 14.19 libraries
(`Triforge.Api.dll`, `Triforge.Presentation.dll` — supplied by the game at
runtime, referenced with `Private=false`, never copied).

```sh
dotnet build HyperKasualTingle/HyperKasualTingle.csproj -c Release \
  -p:TriforgeApiDir=<folder containing Triforge.Api.dll and Triforge.Presentation.dll>
```

`<folder>` can be a Triforge install or a built upstream clone
(`src/Triforge.Api/bin/Release/net9.0/`). Alternatively drop the project
into the official mod template (`dotnet new triforge-mod`), whose
`Mod.props` wires the references and `dotnet publish -c Release` produces
the `.tfmod` package. MonoGame.Framework 3.8.6.1 comes from NuGet.

> **Art gate:** `HyperKasualTingle/ArtData.cs` holds the baked sprite
> frames from CuccoDominatePigs' fan sheet. It is git-ignored and must
> not be committed/published until the artist's permission is in hand
> (see CREDITS.txt). Without it the project does not compile — that is
> intentional, not a bug.

## License

Code: MIT (see LICENSE). Sprite art: CuccoDominatePigs, see CREDITS.txt —
not covered by the MIT license. Fan-made; not affiliated with Nintendo.
Triforge needs your own copy of the game; no game data is in this repo.
