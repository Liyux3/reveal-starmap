# Architecture

[Intent and acceptance criteria](../DESIGN.md)

## Preview

`RevealSessionCoordinator` owns mutually exclusive StarMap, World and Canvas previews.
`ClusterMapPreview_Patches` changes display queries in UI scopes; rocket pathfinding
continues to read real fog. `PropertyTextures_FogOfWar_Patch` changes the fog texture
without writing terrain visibility. An immutable PreviewTarget publishes mode and
world ID together to terrain workers. One PreviewCamera spans consecutive terrain
previews and preserves position, zoom, limits, follow target and camera flags. World switching uses the stock Oversee Planetoid
contract, `SetActiveWorld` followed by `SnapTo`, so no delayed fade callback can outlive
a preview. Preview zoom limits clamp both current and target zoom. World/canvas previews end
on reload. The saved world, position and zoom bookmark is consumed once using the
new session's limits. Invalid bookmarks fall back to the loaded view. Starmap preview may persist.

The terrain writer is installed separately from Harmony's assembly scan. U59 exposes
a static method, patched by postfix. U60 stores a private delegate: invoke its full
callback chain first. Overlay only the target world or canvas. Both shapes must accept
`TextureRegion` and four integers and return void. An unknown shape disables terrain
actions with a translated explanation while starmap and settings remain available.
Unallocated cells remain masked. CanvasZonePreview replaces the active-world
predicate only inside the native zone and material mask painters. This lets it draw biome
indices and colors for all asteroids on the canvas. A mode edge repaints once;
native world changes already do this. Missing or ambiguous matches disable
the canvas instead of broadening Grid.IsActiveWorld for unrelated code.
PreviewLighting borrows only the light compositor's _InvalidTex slot during terrain
draws. Its Harmony finalizer puts the previous texture back unless another mod has
already replaced it. Lighting and particles run normally. The shared transparent
pixel is destroyed with the scene; construction and navigation rules are unchanged. Starmap queries reuse the fresh list
returned by the game. The contextual
preview controls track modal visibility while in terrain preview. Arrows and
Shift + brackets browse the same deterministic list used for export, excluding
rocket interiors. The close button uses the original preview camera.

The mod's own world switches go through `PreviewCamera.SwitchTo`. A prefix on
`ClusterManager.SetActiveWorld` sees every other change (world selector, notifications,
rocket interiors) before it is announced: it ends a world or canvas preview where the
player is going, restoring normal zoom limits and cluster effects without moving the view
back. `UserNavigation` records the leaving world's camera on every change and reopens the
world there later. Preserve only the departing entry and whether a preview destination
had a record. A finalizer restores the entry and drops a destination record created
for the preview. The origin retains the player's starting view.

Camera bounds apply in every state as a postfix on `ConstrainToWorld`. Vanilla stops
constraining once the view is larger than the world (common with zoom-out mods), which
let the camera drift into black space; the postfix centers it instead. Running there,
before `Update` publishes the camera to shaders and `VisibleArea`, keeps culling on the
final position. The canvas preview skips the vanilla world constraint and uses the canvas.

`RevealSnapshotState` retains the old serialized field names for compatibility.
It is attached during `SaveGame.OnPrefabInit`, before `SaveLoadRoot.LoadInternal` looks
up components for deserialization. The input controller starts at `OnSpawn`, after loading.
`RevealSnapshotStore` and `GridRevealSnapshotStore` restore legacy mutable previews once.
Legacy axial coordinates restore in native `(R, Q)` order; snapshot validation rejects
missing lists and overflowed dimensions. New previews do not capture or restore exploration progress, preserving research earned
while a preview is active. Camera bounds apply to the active world or full canvas.

## Map Export

Shift + F9 prints collectible cards of what the player is looking at: the previewed asteroid
during World preview, every asteroid of the cluster as one set sheet during Canvas preview, and
otherwise the active world with its real fog (rocket interiors print as unnumbered cards; an
active world with nothing explored gets a message instead). The design and its tier rules are
in [directions](directions.md#map-export-as-collectible-cards-design-approved-2026-11-13).

`MapExport` holds the camera only for the capture. For each card it leaves and re-enters
`DebugHandler.SetTimelapseMode` with the card's world (the override remembers the world it
replaces, and non-active worlds render dimmed), snaps a frame wide enough for tile meshes,
and one frame later renders the world cameras with `CameraController.RenderForTimelapser`
into its own texture at whole pixels per cell (long side near 2400 px). Camera, overlay,
timelapse mode and the freeze camera are restored as soon as the terrain is in memory; preview
zoom limits pause only while the camera is framed.

A save, native timelapse request or player world switch takes priority over an export
frame. The controller cancels the iterator on `OnForcedCleanUp`, since KMonoBehaviour
skips `OnCleanUp` on scene changes. The camera is released before composition finishes.
Each export owns its sprite and text caches and its main-thread queue. Disposal cancels
waiting work and rejects late requests, so the next colony cannot inherit a busy flag
or a request for assets from the previous save.

`CardData` resolves the set order and secret rank from seed and the serialized
asteroid name. A rename changes the title only. Missing asteroid identity falls
back to the persistent world ID. Single cards
read detailed facts only for the selected world. One pass over geysers and the native
`GetSpawnables()` list serves the whole selection. Ordinary exports omit fogged pins
and tiles. A tile shows a combined rate only if all its displayed geysers are studied.
World IDs, geometry and translated captions are copied before rendering.

At most four cards compose concurrently. `CardComposer` draws into `CardCanvas` at twice
the final resolution. TextMeshPro, sprites and texture readback go through `CardArt` on
the main thread. Workers assemble the sheet and encode the PNG. File creation is
exclusive under `Util.RootFolder()/RevealStarMap/exports/`; duplicate names gain a suffix.
Eight terrain jobs at most can queue or run. Workers composite into disjoint rectangles
of one sheet. Its rows flip in place for Unity's PNG encoder. Output size still grows
with world count. GPU terrain readback overlaps camera framing
on supported devices. The callback owns the render texture until the copy completes,
even across a cancelled export. A failed request or unsupported GPU uses synchronous
readback. Workers reuse the readback array and flip scanlines before composition.
Small UI textures and the single freeze frame still use synchronous readback.

## Permanent Survey

`RevealStarMapSettings.StarMapAction` defaults to TemporaryPreview. All preferences live in
PLib's shared mod config and apply across saves. Selecting PermanentSurvey explicitly opts
the starmap shortcut into immediate permanent analysis; consequences are disclosed in that
option's tooltip. Loading a save only reads the preference. The shortcut is the sole trigger.
There is no per-save consent or onboarding. The old per-save booleans were removed; native
KSerialization's unknown-field skipping is covered by a managed integration test.

`StarMapSurvey.Prepare` copies the real fog dictionary and raises only the current,
valid cells to `ROCKETRY.CLUSTER_FOW.POINTS_TO_REVEAL`, preserving higher values and other
entries. Preparation is side-effect free; commit swaps the dictionary once. A single
`ClusterFogOfWarRevealed` event with null location invalidates routes and telescope targets
without per-asteroid discovery popups. It retains native fuel, path, range and landing checks.
The resulting points use native serialization, persist without this mod, and have no undo.

No debug/sandbox/instant-build or achievement flags are written. Terrain visibility and
planet visit records are untouched. Telescope work and its Data Bank rewards are skipped.
Third-party event subscribers can have additional effects; callback exceptions are logged
after the dictionary commit. No temporary navigation bypass is used.

## Options and Compatibility

[Moono's optional smooth camera](https://github.com/tigin-backwards/oni-moono/blob/v2026.12.25.01/src/OniMoono.GameTweaks/AsyncCameraView.cs#L215-L246)
stands down for external patches on `CameraController.Update`. The preview
sets the limit after switching worlds, guards it from its own controller
only while previewing, and restores the original limit on release.
`ConstrainToWorld` may be probed repeatedly. The position clamp runs before
the final camera observer, with no zoom, input or history side effects.
Check zoom, picking and capture on Windows or Linux for the smooth camera;
this release leaves it off on Mac.

PLib 4.21 is vendored and merged into `RevealStarMap.dll` with its types internalized, the
packaging PLib's author uses. A separate `PLib.dll` binds by simple name on Mono, so on Mac
and Linux another mod's older copy, loaded first, could stand in for the tested one; that
is the likely cause of the June options crash report. Each PLib copy now draws only the
dialogs of the mods that registered with it. Custom enum entries return actual enums on save. Dropdown minimum
widths use layout units, avoiding the older `SetMinWidthInCharacters` font-metric dependency.
`IOptions.OnOptionsChanged` applies settings immediately; unknown enums select safe defaults.
Input respects application focus, loading, native fades, modal screens, text fields and
exact modifiers. The stock starmap disables colony camera input while open, which does
not disable the mod shortcuts. Settings revisions trigger
actionable shortcut-conflict feedback; mode and preference events refresh the native world
button's label and tooltip. A conflicting binding blocks permanent survey.
Infinite Galaxy's optional debug controller takes priority on Shift + F5 through F9
when detected and enabled. This does not arbitrate arbitrary third-party shortcuts.
General feedback defaults to Off and can be enabled globally.
EveryAction retains its existing numeric enum value; retired first-use values become Off.
Legacy ShowNotification and SurveyConfirmation JSON fields are ignored on read and omitted
when settings are next saved. Existing shortcut and explicit EveryAction values are preserved.

`RevealText` loads keyed catalogs for English, Simplified Chinese and Traditional Chinese.
All three catalogs are embedded in the DLL as fallbacks for their matching locale. Mod language can follow the game or be
overridden; standard PLib window controls follow the game. MessageNotifications
resolve text on demand and stay in the scene's Notifier. Messenger serializes names
that cannot resolve mod messages on load, so ephemeral notices and export paths bypass it.
See [localization](localization.md) for catalog rules.

## Build and Delivery

`build-env.sh` resolves the installed .NET SDK and explicit or default ONI managed path.
The shell build and project file use the pinned `vendor/PLib.dll`; arbitrary subscribed
mod copies are never selected. `build.sh` compiles, merges PLib with ILRepack (pinned as a
local .NET tool in `.config/dotnet-tools.json`), stages a clean package with the PLib MIT
notice, moves the preceding generated folder to system Trash and emits a versioned ZIP.
`check.sh` builds once, lints shell scripts when ShellCheck is installed, and runs the
managed verifier against actual game assemblies. Assembly and package versions,
embedded catalogs, PLib identity and every archive file are verified together.
A released version is immutable: when tag `vVERSION` exists, only its commit can build
archives with that version, so development starts by raising `mod_info.yaml`.

U59 requires a regular ZIP; U60 also accepts directories. Keep the legacy ZIP to
support both. ONI's ZIP copier passes every entry to File.Create, including explicit
directory records. Build both archives with `zip -D`: retain paths like
`translations/en.json`, omit `translations/`. The verifier runs the actual game
`KMod.ZipFile.TryCopyTo` with the game's Ionic.Zip reader in a temporary directory,
then compares the installed files against the package. The publisher rejects directory
records before submitting a content update. Steam download identity alone does not
establish that the game can install the result.

`scripts/publish-workshop.sh VERSION NOTE_FILE` is that legacy path. It downloads the
Workshop ZIP from GitHub release `vVERSION`, so both channels carry identical bytes, then
`workshop-publish.c` stages it in Steam Cloud and commits only the file and a change note
through the uploader's RemoteStorage calls, leaving title, description, tags and preview
alone. Public readback must show a ZIP filename and the exact size, and a final download
as the game must install a regular file equal to the release ZIP. Receipts are written
before and after each remote write under `artifacts/workshop/`.

The Workshop target is `3839074987`, the `ITEM` constant in `publish-workshop.sh`. The first
item, `3695988693`, was converted to modern storage by an ISteamUGC update on 26 October,
after which every legacy upload failed with EResultFail (2); it now only points to the new
item. `publish-workshop.sh VERSION --new LISTING_DIR` created the new one with the
uploader's RemoteStorage `PublishWorkshopFile`, private and tagged like the first, from a
listing folder of title, description and cover, then verified the subscriber install.
`--cover IMAGE NOTE_FILE` replaces only the cover the same legacy way. Gallery images, required
DLC and visibility are set on the item's web pages, which are
metadata and leave storage legacy (the first item had gallery images and a DLC requirement
through legacy updates until July). Nothing may call an ISteamUGC update on the item.
Keep the user-authored Workshop description, with point edits only, when updating.
