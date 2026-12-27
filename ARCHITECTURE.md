# Reveal StarMap Architecture

Product design: [DESIGN.md](DESIGN.md).

## 1. Four-Layer Module Map

```text
+-----------------------------------------------------------------------+
| Layer 4: Patches/ (Per-class fault-isolated Harmony & delegate hooks) |
|   ClusterMapPreview | FogOfWar | CanvasZone | PreviewLighting | Bounds|
+-----------------------------------+-----------------------------------+
                                    | calls
                                    v
+-----------------------------------------------------------------------+
| Layer 3: Runtime/ (Session state machine, camera & export pipeline)   |
|   RevealSessionCoordinator | PreviewCamera | PreviewControls          |
|   RevealStarMapController  | StarMapSurvey | MapExport (16-card pages)|
+-----------------------------------+-----------------------------------+
                                    | reads / composes
                                    v
+-----------------------------------------------------------------------+
| Layer 2: Runtime/Cards/ (Pure CPU supersampled compositor + main pump)|
|   CardData | CardComposer | CardCanvas | CardArt                      |
+-----------------------------------+-----------------------------------+
                                    | persists / configures
                                    v
+-----------------------------------------------------------------------+
| Layer 1: State/ & Options/ (KSerialization DTO, PLib 4.21, 3 locales) |
|   RevealSnapshotState | RevealStarMapSettings | RevealText            |
+-----------------------------------------------------------------------+
```

## 2. Non-Destructive Preview Pipeline

- **Session Ownership**: `RevealSessionCoordinator` owns mutually exclusive `None`, `StarMap`, `World(id)` and `Canvas` targets via an immutable `PreviewTarget` struct read lock-free by background texture workers.
- **U59 & U60 Terrain Fog Hook**: `PropertyTextures_FogOfWar_Patch` resolves `PropertyTextures.UpdateFogOfWar` dynamically at load. On U59 (static method) it attaches a Harmony postfix; on U60 (cached static delegate) it wraps the full existing invocation list before overlaying `255` on cells belonging to the previewed world or allocated canvas (`Grid.WorldIdx[cell] != 255`). `Grid.Visible` is never mutated.
- **Canvas Biome & Lighting**: `CanvasZonePreview` transpiles the single local `Grid.IsActiveWorld` check inside `SubworldZoneRenderData.OnActiveWorldChanged` and `PropertyTextures.UpdateSolidLiquidGasMass*`, repainting once on mode transition edges. `PreviewLighting` swaps `LightBufferCompositor`'s `_InvalidTex` material slot to a 1x1 transparent texture in a `Prefix`/`Finalizer` pair during `OnRenderImage`, eliminating out-of-world red warning stripes without altering lighting or build predicates.
- **Camera & Navigation Isolation**: `PreviewCamera` snapshots the starting world, position, orthographic size, `maxOrthographicSize`, `FreeCameraEnabled`, `ignoreClusterFX` and follow target. World jumps use synchronous `SetActiveWorld` + `SnapTo`. A `ClusterManager.SetActiveWorld` prefix/finalizer pair ends terrain preview if the player switches worlds manually while undoing temporary `UserNavigation.worldCameraPositions` writes on unseen worlds. `CameraController_ConstrainToWorld_Patch` clamps or centers oversized viewports before shaders and `VisibleArea` read the camera, without patching `CameraController.Update` (preserving `Moono`'s `AsyncCameraView` smooth camera).

## 3. Asynchronous Paged Card Export (`Shift + F9`)

```text
  Main Thread (Unity)                           Worker Pool (<= 4 slots)
  -------------------                           ------------------------
  Freeze screen & hide overlay
  For each page (<= 16 asteroids):
    Start Sheet(header, subtitle) ------------> Allocate 4-col CardCanvas
    For each asteroid on page:
      SetTimelapseMode(worldId) + SnapTo
      RenderForTimelapser -> AsyncGPUReadback -> FlipRows + Compose(2x SSAA)
  Restore camera & overlay immediately          Composite into disjoint rect
  Pump CardArt (TMP text / UI sprites) <------> EncodeArrayToPNG -> FileMode.CreateNew
```

- `MapExport` holds the camera only while capturing offscreen `RenderTexture` frames, releasing the player's view before background CPU composition and PNG encoding finish on the final page.
- Clusters larger than `MaxCardsPerSheet` (`16`) automatically split into numbered pages (`All worlds (1-N)`) so peak sheet memory stays near 58 MB and PNG dimensions stay well below 16384 px even on 120-world `Infinite Galaxy` campaigns.
- `OnForcedCleanUp` disposes active export iterators and cancels `CardArt`'s main-thread queue so reloading a save mid-export never leaks a busy flag or stale Unity asset request.

## 4. Permanent Survey & Cross-Mod Guards

- `RevealStarMapSettings.StarMapAction` defaults globally to `TemporaryPreview`. Selecting `PermanentSurvey` makes the starmap shortcut copy the fog dictionary once in `StarMapSurvey.Prepare`, raise valid allocated cells monotonically to `POINTS_TO_REVEAL`, swap the dictionary atomically, and fire one `ClusterFogOfWarRevealed(null)` event.
- Shared shortcuts fail closed when `PermanentSurvey` is selected. When `Infinite Galaxy`'s `RuntimeFrontierController` has debug hotkeys (`Shift + F5..F9`) active, `RevealStarMapController` yields those keys and displays an actionable notice.
- Transient status notices route through `NotificationScreen.Instance.GetComponent<Notifier>()` rather than `Messenger.Instance`, keeping mod types out of serialized save queues.

## 5. Build, Internalized Dependencies & Workshop Delivery

- `RevealStarMapMod.OnLoad` patches `[HarmonyPatch]` classes individually via `CreateClassProcessor`, recording any incompatible class in `Skipped` rather than failing the whole assembly.
- `scripts/build.sh` compiles against `net48`, embeds `en.json`, `zh-CN.json` and `zh-TW.json` as manifest fallbacks, and merges `vendor/PLib.dll` (`4.21`) via `ilrepack /internalize /ndebug`. No standalone `PLib.dll` or `.pdb` ships, preventing Mono simple-name assembly shadowing and local path leakage.
- Both archives are built with `zip -qrXD` (file entries only, zero directory records) and verified in `scripts/check.sh` against ONI's actual `KMod.ZipFile.TryCopyTo` (`Ionic.Zip`), U59 and U60 managed contracts, KSerialization migration and locale placeholder completeness.
- Steam Workshop updates target item `3839074987` exclusively through `scripts/publish-workshop.sh` (`ISteamRemoteStorage` legacy contract, updating content and change note only).
