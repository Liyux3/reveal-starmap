# Reveal StarMap Design

Present-state implementation: [ARCHITECTURE.md](ARCHITECTURE.md).

## 1. Player Problem and Positioning

Players scout seeds, plan rocket routes and inspect multi-world canvas packing, yet existing options force a permanent cost:
- Vanilla Debug Mode disables achievements and marks every cell visible in `Grid.Visible`, forcing all hidden asteroids into active simulation for the rest of the save.
- Permanent map-reveal mods write directly to world discovery and visibility state without undo.

Reveal StarMap separates **what is drawn** from **what simulates**:
- **Shift + F7** previews the starmap and restores it on a second press.
- **Preview map** on any selected asteroid (with `<` / `>` and **Shift + [** / **Shift + ]** browsing) or **Shift + F8** for the full simulation canvas reveals terrain, biomes and lighting purely in rendering textures, then snaps back to the player's starting world, camera position and zoom.
- **Shift + F9** prints full-art collectible trading cards of the viewed asteroid or the entire cluster set.
- **Permanent survey** remains an explicit opt-in action in global Mod Options for players who want real rocket pathfinding across unvisited starmap hexes without debug flags.

## 2. Native Engine Boundaries That Shape the Design

| Engine Domain | Real Simulation State (Untouched by Preview) | Display / Rendering Input (Scoped Override) |
| --- | --- | --- |
| Spaced Out Starmap | `ClusterFogOfWarManager` points per hex (`100` analyzes, telescopes award 3 Data Banks); read by `ClusterGrid.GetPath` | UI visibility queries in `ClusterMapScreen` and `ClusterMapSelectTool` |
| Asteroid Terrain | `Grid.Visible[cell]` and `WorldContainer.IsDiscovered` gate cell simulation, geyser activation and visit records | `PropertyTextures.UpdateFogOfWar` texture bytes |
| Multi-World Canvas | `Grid.IsActiveWorld(cell)` governs input, chores and local audio | Local active-world predicate inside `SubworldZoneRenderData` and `PropertyTextures.UpdateSolidLiquidGasMass`, plus `LightBufferCompositor._InvalidTex` |
| Achievements | `SaveGame.debugWasUsed` and `sandboxEnabled` | Never written by previews, card exports or permanent survey |

## 3. Collectible Card Specification

Card exports turn seed scouting and colony sharing into deterministic trading cards built strictly from the game's own rendered terrain, sprites and fonts:

- **Terrain Art**: Rendered offscreen at whole pixels per cell (long side near 2400 px) through `CameraController.RenderForTimelapser` with the target asteroid temporarily active so non-active worlds are not dimmed. Geyser UI sprites (`Def.GetUISprite`) pin to their cells; unrevealed `WorldGenSpawner` geysers appear as `?` markers without leaking unstudied output rates.
- **Deterministic Tiers**: Common, Uncommon (2+ geyser kinds or 3+ geysers, silver etched frame), Rare (any metal volcano or 5+ kinds, holographic sheen), Ultra (start asteroid or 3+ metal volcano kinds, gold guilloche and corner rosettes), plus 60%-dominant biome frames (Frost, Molten, Tidal).
- **Hidden Variants**: Computed from `h = sha256(seed | originalWorldName)[:8]` so renaming an asteroid updates its card title without changing its collector edition (`Misprint`, `Golden`, `Shadow`, `Aurora`, numbered beyond set size such as `09/08`).
- **Marks and Pagination**: `REVEALED` red ink stamp when exported from preview versus `SURVEYED` blue ink when explored naturally; printing-pod wax seal on the start asteroid; `CLASSIFIED` tag on Gravitas/satellite sites. Cluster sets paginate automatically at 16 cards per sheet (`4 x 4`) so large modded clusters (up to 120 worlds in Infinite Galaxy) export cleanly within PNG and memory limits.

## 4. Candidate Extensions

1. **Base-Game Support**: Extend `Shift + F8` whole-asteroid preview, `Shift + F7` `SpacecraftManager` destination identity preview, and `Shift + F9` single-asteroid card printing to non-DLC base-game saves.
2. **Canvas Capacity Overlay**: Optional screen-space world bounds and free-canvas readout during `Shift + F8` canvas preview for modders and large-cluster players.
