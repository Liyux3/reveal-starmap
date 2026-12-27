using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using HarmonyLib;
using RevealStarMap.Runtime.Cards;
using RevealStarMap.State;
using UnityEngine;
using UnityEngine.Rendering;

namespace RevealStarMap.Runtime;

// Prints collectible cards of what the player is looking at: the previewed asteroid, every
// asteroid during Canvas preview (paged set sheets), or otherwise the active world as explored.
// Terrain comes from the game's own timelapse contract (Timelapser.Render): freeze the screen
// and make the target the active world at the end of one frame, render the world cameras into
// an offscreen texture at the end of the next, restore. The card itself is composed on the CPU.
internal static class MapExport
{
    private const int TerrainLongSide = 2400;
    private const int SheetColumns = 4, Gap = 30, Margin = 80, Header = 240;
    private const int MaxBufferedCards = 8;
    internal const int MaxCardsPerSheet = 16;
    private static readonly System.Reflection.FieldInfo? PendingScreenshot =
        AccessTools.Field(typeof(Timelapser), "screenshotPending");
    private static IEnumerator? current;
    private static bool framing;

    internal static bool Capturing => current != null;

    // True only while the camera is held on an export frame; preview zoom limits pause meanwhile.
    internal static bool Framing => framing;

    internal static int SheetCount(int cardCount) =>
        cardCount <= 0 ? 0 : (cardCount + MaxCardsPerSheet - 1) / MaxCardsPerSheet;

    internal static string SetSubject(string baseSubject, int pageIndex, int pageCount) =>
        pageCount <= 1 ? baseSubject : $"{baseSubject} ({pageIndex + 1}-{pageCount})";

    // Whole pixels per cell keep tiles crisp; the long side lands near TerrainLongSide.
    internal static int PixelsPerCell(int widthCells, int heightCells, int maxTextureSize)
    {
        int longCells = Math.Max(1, Math.Max(widthCells, heightCells));
        int cells = Math.Max(1, Math.Min(16, (int)Math.Round(TerrainLongSide / (double)longCells)));
        while (cells > 1 && longCells * cells > maxTextureSize) cells--;
        return cells;
    }

    internal static string FileName(string colony, string subject, int cycle, Func<string, bool> exists)
    {
        char[] invalid = Path.GetInvalidFileNameChars().Concat(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' }).ToArray();
        string Clean(string text) => string.Join(" ", new string(text.Select(c => invalid.Contains(c) || char.IsControl(c) ? ' ' : c).ToArray())
            .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)).Trim('.', ' ');
        string stem = string.Join(" - ", new[] { Clean(colony), Clean(subject), $"Cycle {cycle}" }.Where(s => s.Length > 0));
        string name = stem + ".png";
        for (int copy = 2; exists(name); copy++) name = $"{stem} ({copy}).png";
        return name;
    }

    internal static void Trigger(MonoBehaviour host)
    {
        // Same readiness as the shortcuts: no capture during a world switch fade or another timelapse.
        if (Capturing || DebugHandler.TimelapseMode || CameraController.Instance == null ||
            CameraController.Instance.activeFadeRoutine != null || ClusterManager.Instance == null) return;
        var timelapser = UnityEngine.Object.FindAnyObjectByType<Timelapser>();
        if (timelapser != null && PendingScreenshot?.GetValue(timelapser) is true) return;
        framing = true;
        current = Capture();
        try { host.StartCoroutine(Run(current)); }
        catch { Cancel(); throw; }
    }

    // Unity can stop a coroutine on scene teardown without disposing the iterator.
    // Explicitly dispose the active camera/worker session before the next save takes over.
    internal static void Cancel()
    {
        IEnumerator? run = current;
        current = null;
        try { (run as IDisposable)?.Dispose(); }
        catch (Exception e) { UnityEngine.Debug.LogWarning($"{RevealStarMapMod.Tag} Export cleanup failed: {e}"); }
        finally { framing = false; }
    }

    private static IEnumerator Run(IEnumerator run)
    {
        try
        {
            while (current == run)
            {
                bool more;
                try { more = run.MoveNext(); }
                catch (Exception e)
                {
                    UnityEngine.Debug.LogError($"{RevealStarMapMod.Tag} Map export failed. {e}");
                    RevealSessionCoordinator.Warn("error.export", e.GetBaseException().Message);
                    yield break;
                }
                if (!more) yield break;
                yield return run.Current;
            }
        }
        finally { if (current == run) Cancel(); }
    }

    private static IEnumerator Capture()
    {
        using var art = new CardArt();
        var composer = new CardComposer(art);
        CameraController camera = CameraController.Instance;
        Vector3 position = camera.transform.GetPosition();
        float zoom = camera.OrthographicSize;
        Transform? follow = camera.followTarget;
        HashedString overlay = OverlayScreen.Instance != null ? OverlayScreen.Instance.mode : OverlayModes.None.ID;
        Camera? freeze = camera.timelapseFreezeCamera;
        Texture2D? frozen = null;
        bool timelapse = false;
        var timer = Stopwatch.StartNew();
        // Limit simultaneously live supersampled canvases, independent of cluster size.
        var slots = new System.Threading.SemaphoreSlim(Math.Max(1, Math.Min(4, Environment.ProcessorCount - 1)));
        bool restored = false, ownsCamera = false;
        void Restore()
        {
            if (restored) return;
            restored = true;
            framing = false;
            if (!ownsCamera) return;
            try
            {
                if (timelapse && ClusterManager.Instance != null) DebugHandler.SetTimelapseMode(false);
                if (camera != null)
                {
                    camera.SnapTo(position, zoom);
                    if (follow != null) camera.SetFollowTarget(follow);
                }
                if (OverlayScreen.Instance != null && OverlayScreen.Instance.mode != overlay)
                    OverlayScreen.Instance.ToggleOverlay(overlay, false);
            }
            finally
            {
                if (freeze != null && frozen != null) freeze.enabled = false;
                if (frozen != null) UnityEngine.Object.Destroy(frozen);
            }
        }
        bool set = RevealSessionCoordinator.IsCanvasPreviewActive;
        try
        {
            bool preview = set || RevealSessionCoordinator.ActiveMode == RevealPreviewMode.World;
            int id = RevealSessionCoordinator.ActiveMode == RevealPreviewMode.World
                ? RevealSessionCoordinator.ActiveWorldId : ClusterManager.Instance.activeWorldId;
            if (!set)
            {
                WorldContainer? world = ClusterManager.Instance.GetWorld(id);
                if (world == null) yield break;
                if (!preview && !AnyExplored(world.WorldOffset, world.WorldSize))
                {
                    RevealSessionCoordinator.Warn("export.empty");
                    yield break;
                }
            }
            var cards = CardData.ReadCluster(preview, set ? null : (int?)id);
            if (cards.Count == 0) { RevealSessionCoordinator.Warn("export.empty"); yield break; }
            yield return SequenceUtil.WaitForEndOfFrame;
            if (DebugHandler.TimelapseMode || (freeze != null && freeze.enabled)) yield break;
            ownsCamera = true;
            // Hold the current picture on screen and hide UI for the whole capture run.
            if (freeze != null && Camera.main is Camera mainCamera && mainCamera.pixelWidth > 0 && mainCamera.pixelHeight > 0)
            {
                frozen = new Texture2D(mainCamera.pixelWidth, mainCamera.pixelHeight, TextureFormat.RGB24, false);
                frozen.ReadPixels(new Rect(0f, 0f, mainCamera.pixelWidth, mainCamera.pixelHeight), 0, 0);
                frozen.Apply();
                freeze.GetComponent<FillRenderTargetEffect>()?.SetFillTexture(frozen);
                freeze.enabled = true;
            }
            OverlayScreen.Instance?.ToggleOverlay(OverlayModes.None.ID, false);

            // Paginate large clusters (e.g. 50 to 120 worlds in Infinite Galaxy) into
            // 16-card sheets so peak RAM and PNG texture dimensions remain bounded.
            int pageCount = set ? SheetCount(cards.Count) : 1;
            long capturedMs = 0;
            for (int page = 0; page < pageCount; page++)
            {
                int pageStart = page * MaxCardsPerSheet;
                int pageCards = set ? Math.Min(MaxCardsPerSheet, cards.Count - pageStart) : 1;
                string setHeading = pageCount > 1
                    ? $"{RevealText.Format("card.set", cards.Count)} ({page + 1}/{pageCount})"
                    : RevealText.Format("card.set", cards.Count);
                string subtitle = set
                    ? $"{setHeading}     {RevealText.Format("export.cycle", cards[0].Cycle)}     {cards[0].Seed}"
                    : string.Empty;
                Task<CardCanvas>? sheet = set ? Task.Run(() => Sheet(cards[0], pageCards, art, subtitle)) : null;
                CardCanvas? single = null;
                var jobs = new List<Task>(pageCards);

                for (int local = 0; local < pageCards; local++)
                {
                    while (jobs.Count >= MaxBufferedCards)
                    {
                        art.Pump();
                        yield return SequenceUtil.WaitForEndOfFrame;
                        for (int j = jobs.Count - 1; j >= 0; j--)
                        {
                            if (!jobs[j].IsCompleted) continue;
                            jobs[j].GetAwaiter().GetResult();
                            jobs.RemoveAt(j);
                        }
                    }
                    int slot = local;
                    CardData card = cards[pageStart + local];
                    WorldContainer? world = ClusterManager.Instance.GetWorld(card.WorldId);
                    if (world == null) continue;
                    Vector3 center = new Vector3(world.WorldOffset.x + world.WorldSize.x / 2f, world.WorldOffset.y + world.WorldSize.y / 2f, position.z);
                    if (timelapse) DebugHandler.SetTimelapseMode(false);
                    timelapse = true;
                    DebugHandler.SetTimelapseMode(true, world.id);
                    camera.SnapTo(center, GridRevealRuntime.ComputeOrthoSize(world.WorldSize.x, world.WorldSize.y) + 4f);
                    yield return SequenceUtil.WaitForEndOfFrame;
                    Task<CardCanvas> readback = RenderTerrain(camera, world, center);
                    art.Pump();
                    jobs.Add(Task.Run(async () =>
                    {
                        CardCanvas terrain = await readback.ConfigureAwait(false);
                        await slots.WaitAsync().ConfigureAwait(false);
                        try
                        {
                            art.ThrowIfClosed();
                            var paper = sheet == null ? null : await sheet.ConfigureAwait(false);
                            art.ThrowIfClosed();
                            terrain.FlipRows();
                            for (int i = 0; i < terrain.P.Length; i++) terrain.P[i].a = 255;
                            CardCanvas printed = composer.Compose(card, terrain);
                            if (paper == null) single = printed;
                            else paper.Composite(printed, Margin + slot % SheetColumns * (CardComposer.CW + Gap),
                                Header + slot / SheetColumns * (CardComposer.CH + Gap));
                        }
                        finally { slots.Release(); }
                    }));
                }

                // Release the camera as soon as the final terrain frame is in memory.
                if (page == pageCount - 1)
                {
                    Restore();
                    capturedMs = timer.ElapsedMilliseconds;
                    UnityEngine.Debug.Log($"{RevealStarMapMod.Tag} Terrain: {cards.Count} frames across {pageCount} page(s); async readback supported: {SystemInfo.supportsAsyncGPUReadback}");
                }

                while (jobs.Any(j => !j.IsCompleted))
                {
                    art.Pump();
                    yield return null;
                }
                foreach (Task job in jobs) job.GetAwaiter().GetResult();
                CardCanvas output = sheet == null ? single! : sheet.GetAwaiter().GetResult();
                Task<byte[]> encode = Task.Run(() => Encode(output));
                while (!encode.IsCompleted)
                {
                    art.Pump();
                    yield return null;
                }
                Save(encode.GetAwaiter().GetResult(), cards[0], pageCards, cards.Count, set, page, pageCount, timer, notify: page == pageCount - 1);
            }
            UnityEngine.Debug.Log($"{RevealStarMapMod.Tag} Captured terrain in {capturedMs} ms; total export {timer.ElapsedMilliseconds} ms.");
        }
        finally
        {
            Restore();
        }
    }

    // The GPU can transfer one world while the camera frames the next. Each
    // callback owns its texture and no game objects from the source save.
    private static Task<CardCanvas> RenderTerrain(CameraController camera, WorldContainer world, Vector3 center)
    {
        int width = world.WorldSize.x, height = world.WorldSize.y;
        int limit = Math.Min(SystemInfo.maxTextureSize, 16384);
        if (width <= 0 || height <= 0 || Math.Max(width, height) > limit)
            throw new InvalidOperationException($"Unsupported terrain size: {width} x {height}");
        int ppc = PixelsPerCell(width, height, limit);
        var map = new RenderTexture(width * ppc, height * ppc, 24, RenderTextureFormat.ARGB32);
        RenderTexture active = RenderTexture.active;
        bool requested = false;
        try
        {
            camera.SetPosition(center);
            camera.OrthographicSize = height / 2f;
            camera.RenderForTimelapser(ref map);
            if (SystemInfo.supportsAsyncGPUReadback)
            {
                var done = new TaskCompletionSource<CardCanvas>(TaskCreationOptions.RunContinuationsAsynchronously);
                try
                {
                    AsyncGPUReadback.Request(map, 0, TextureFormat.RGBA32, request =>
                    {
                        try
                        {
                            if (map == null) done.TrySetCanceled();
                            else if (request.hasError) done.TrySetResult(ReadNow(map));
                            else
                            {
                                var pixels = request.GetData<Color32>().ToArray();
                                int w = map.width, h = map.height;
                                done.TrySetResult(new CardCanvas(w, h, pixels));
                            }
                        }
                        catch (Exception error) { done.TrySetException(error); }
                        finally { Release(map); }
                    });
                    requested = true;
                    return done.Task;
                }
                catch (Exception error)
                {
                    UnityEngine.Debug.LogWarning($"{RevealStarMapMod.Tag} Falling back to synchronous readback: {error.Message}");
                }
            }
            return Task.FromResult(ReadNow(map));
        }
        finally
        {
            RenderTexture.active = active;
            if (!requested) Release(map);
        }
    }

    private static CardCanvas ReadNow(RenderTexture map)
    {
        RenderTexture active = RenderTexture.active;
        try
        {
            RenderTexture.active = map;
            var image = new Texture2D(map.width, map.height, TextureFormat.RGBA32, false);
            try
            {
                image.ReadPixels(new Rect(0, 0, map.width, map.height), 0, 0);
                return new CardCanvas(map.width, map.height, image.GetPixels32());
            }
            finally { UnityEngine.Object.Destroy(image); }
        }
        finally { RenderTexture.active = active; }
    }

    private static void Release(RenderTexture map)
    {
        if (map == null) return;
        map.Release();
        UnityEngine.Object.Destroy(map);
    }

    // Up to 16 cards per sheet: the colony's name in the game's header face over a 4-column grid.
    private static CardCanvas Sheet(CardData first, int count, CardArt art, string subtitle)
    {
        int cols = Math.Min(SheetColumns, Math.Max(1, count));
        int rows = (count + SheetColumns - 1) / SheetColumns;
        int w = 2 * Margin + cols * CardComposer.CW + (cols - 1) * Gap;
        int h = Header + rows * (CardComposer.CH + Gap) + Margin - Gap;
        var sheet = new CardCanvas(w, h, CardCanvas.Rgba(24, 22, 28));
        CardCanvas title = CardArt.Rim(art.Text(first.Colony.ToUpperInvariant(), 72, first.Colony.All(ch => ch < 128)),
            3, CardCanvas.Rgba(23, 22, 28));
        sheet.Composite(title, Margin, 60);
        CardCanvas sub = CardArt.Tint(art.Text(subtitle, 26), CardCanvas.Rgba(170, 166, 156));
        sheet.Composite(sub, Margin + 4, 150);
        return sheet;
    }

    private static byte[] Encode(CardCanvas image)
    {
        image.FlipRows();
        return ImageConversion.EncodeArrayToPNG(image.P, UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_UNorm, (uint)image.W, (uint)image.H);
    }

    private static void Save(byte[] png, CardData first, int pageCards, int totalCards, bool set, int page, int pageCount, Stopwatch timer, bool notify)
    {
        try
        {
            string folder = Path.Combine(Util.RootFolder(), "RevealStarMap", "exports");
            Directory.CreateDirectory(folder);
            string subject = set ? SetSubject(RevealText.Get("export.canvas"), page, pageCount) : first.Name;
            string path = Path.Combine(folder, FileName(first.Colony, subject, first.Cycle, name => File.Exists(Path.Combine(folder, name))));
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.Write(png, 0, png.Length);
            UnityEngine.Debug.Log($"{RevealStarMapMod.Tag} Exported {pageCards}/{totalCards} card(s) (page {page + 1}/{pageCount}) at {timer.ElapsedMilliseconds} ms: {path}");
            if (notify)
                RevealSessionCoordinator.ShowMessage("status.export.done", pageCount > 1 ? folder : path);
        }
        catch (Exception exception)
        {
            UnityEngine.Debug.LogError($"{RevealStarMapMod.Tag} Map export failed. {exception}");
            RevealSessionCoordinator.Warn("error.export", exception.Message);
        }
    }

    private static bool AnyExplored(Vector2I origin, Vector2I size)
    {
        for (int y = origin.y; y < origin.y + size.y; y++)
            for (int x = origin.x; x < origin.x + size.x; x++)
            {
                int cell = Grid.XYToCell(x, y);
                if (Grid.IsValidCell(cell) && Grid.Visible[cell] > 0) return true;
            }
        return false;
    }
}
