using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;

namespace RevealStarMap.Runtime.Cards;

// The game's own pixels for the card: UI sprites, starmap art and TextMeshPro type, each read
// back into a CardCanvas through a render texture, so atlas or readability settings never matter.
internal sealed class CardArt : IDisposable
{
    private const int TextLayer = 31;
    private readonly Dictionary<string, CardCanvas?> sprites = new Dictionary<string, CardCanvas?>();
    private readonly Dictionary<(string, float, bool), CardCanvas> labels = new Dictionary<(string, float, bool), CardCanvas>();
    private readonly Queue<(Func<CardCanvas?> Read, TaskCompletionSource<CardCanvas?> Done)> queue =
        new Queue<(Func<CardCanvas?>, TaskCompletionSource<CardCanvas?>)>();
    private TMP_FontAsset? titleFont;
    private volatile bool closed;

    internal void ThrowIfClosed()
    {
        if (closed) throw new OperationCanceledException();
    }

    // One queue per export. Dispose releases every waiting worker even when Unity stops
    // the coroutine on a load; a late request cannot reach the next game's objects.
    public void Dispose()
    {
        lock (queue)
        {
            closed = true;
            while (queue.Count > 0) queue.Dequeue().Done.TrySetCanceled();
        }
        sprites.Clear();
        labels.Clear();
        titleFont = null;
    }

    private CardCanvas? OnMain(Func<CardCanvas?> read)
    {
        var done = new TaskCompletionSource<CardCanvas?>();
        lock (queue)
        {
            ThrowIfClosed();
            queue.Enqueue((read, done));
        }
        return done.Task.GetAwaiter().GetResult();
    }

    internal void Pump()
    {
        // Drain one batch. Requests made during this frame wait for the next frame.
        int count;
        lock (queue) count = queue.Count;
        while (count-- > 0)
        {
            (Func<CardCanvas?> Read, TaskCompletionSource<CardCanvas?> Done) item;
            lock (queue)
            {
                if (closed) return;
                item = queue.Dequeue();
            }
            try { item.Done.TrySetResult(item.Read()); }
            catch (Exception exception) { item.Done.TrySetException(exception); }
        }
    }

    internal CardCanvas? WorldSprite(int worldId) => OnMain(() =>
    {
        var world = ClusterManager.Instance.GetWorld(worldId);
        return world == null ? null : SpriteNow(world.GetComponent<ClusterGridEntity>()?.GetUISprite());
    });

    private static CardCanvas? SpriteNow(Sprite? sprite)
    {
        if (sprite == null) return null;
        Texture texture = sprite.texture;
        Rect rect = sprite.textureRect;
        var rt = RenderTexture.GetTemporary(texture.width, texture.height, 0, RenderTextureFormat.ARGB32);
        RenderTexture previous = RenderTexture.active;
        try
        {
            Graphics.Blit(texture, rt);
            RenderTexture.active = rt;
            return ReadPixels(rect);
        }
        finally
        {
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(rt);
        }
    }

    internal static CardCanvas ReadPixels(Rect rect)
    {
        var image = new Texture2D((int)rect.width, (int)rect.height, TextureFormat.RGBA32, false);
        try
        {
            image.ReadPixels(rect, 0, 0);
            return CardCanvas.FromTexture(image);
        }
        finally { UnityEngine.Object.Destroy(image); }
    }

    internal CardCanvas? Prefab(string id) => OnMain(() =>
    {
        if (sprites.TryGetValue(id, out CardCanvas? cached)) return cached;
        GameObject? prefab = Assets.TryGetPrefab(id);
        CardCanvas? art = prefab != null ? SpriteNow(Def.GetUISprite(prefab).first) : null;
        sprites[id] = art;
        return art;
    });

    internal static CardCanvas? Fit(CardCanvas? art, int size)
    {
        if (art == null) return null;
        float s = size / (float)Mathf.Max(art.W, art.H);
        return art.Scaled(Mathf.Max(1, Mathf.RoundToInt(art.W * s)), Mathf.Max(1, Mathf.RoundToInt(art.H * s)));
    }

    // White text cropped to its ink, line height in pixels; tint and rim are applied by the caller.
    internal CardCanvas Text(string text, float pixels, bool title = false) => OnMain(() =>
    {
        var key = (text, pixels, title);
        if (labels.TryGetValue(key, out var cached)) return cached;
        if (title && titleFont == null)
            titleFont = Resources.FindObjectsOfTypeAll<TMP_FontAsset>().FirstOrDefault(f => f.name == "GRAYSTROKE REGULAR SDF");
        return labels[key] = TextNow(text, title && titleFont != null ? titleFont : Localization.FontAsset, pixels);
    })!;

    private static CardCanvas TextNow(string text, TMP_FontAsset font, float pixels)
    {
        var root = new GameObject("RevealStarMapCardText");
        root.transform.position = new Vector3(-300000f, -300000f, 0f);
        try
        {
            var label = new GameObject("Label") { layer = TextLayer }.AddComponent<TextMeshPro>();
            label.transform.SetParent(root.transform, false);
            label.font = font;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.alignment = TextAlignmentOptions.Center;
            label.color = Color.white;
            label.fontSize = 10f;
            label.text = text;
            float line = label.GetPreferredValues("Hg").y;
            label.fontSize = line > 0f ? 10f * pixels / line : pixels;
            Vector2 size = label.GetPreferredValues(text);
            int w = Mathf.CeilToInt(size.x + 16), h = Mathf.CeilToInt(size.y + 16);
            label.rectTransform.sizeDelta = new Vector2(w, h);
            label.rectTransform.localPosition = Vector3.zero;
            label.ForceMeshUpdate();
            var lens = new GameObject("Camera").AddComponent<Camera>();
            lens.transform.SetParent(root.transform, false);
            lens.transform.localPosition = new Vector3(0f, 0f, -10f);
            lens.orthographic = true;
            lens.orthographicSize = h / 2f;
            lens.aspect = w / (float)h;
            lens.clearFlags = CameraClearFlags.SolidColor;
            lens.backgroundColor = new Color(1f, 1f, 1f, 0f);
            lens.cullingMask = 1 << TextLayer;
            lens.nearClipPlane = 1f;
            lens.farClipPlane = 20f;
            lens.enabled = false;
            var rt = RenderTexture.GetTemporary(w, h, 24, RenderTextureFormat.ARGB32);
            RenderTexture previous = RenderTexture.active;
            try
            {
                lens.targetTexture = rt;
                lens.Render();
                RenderTexture.active = rt;
                return Crop(ReadPixels(new Rect(0, 0, w, h)));
            }
            finally
            {
                RenderTexture.active = previous;
                lens.targetTexture = null;
                RenderTexture.ReleaseTemporary(rt);
            }
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(root);
        }
    }

    private static CardCanvas Crop(CardCanvas c)
    {
        int x0 = c.W, y0 = c.H, x1 = -1, y1 = -1;
        for (int y = 0; y < c.H; y++)
            for (int x = 0; x < c.W; x++)
                if (c.P[y * c.W + x].a > 8) { x0 = Mathf.Min(x0, x); y0 = Mathf.Min(y0, y); x1 = Mathf.Max(x1, x); y1 = Mathf.Max(y1, y); }
        if (x1 < 0) return new CardCanvas(1, 1);
        var o = new CardCanvas(x1 - x0 + 1, y1 - y0 + 1);
        for (int y = 0; y < o.H; y++) System.Array.Copy(c.P, (y0 + y) * c.W + x0, o.P, y * o.W, o.W);
        return o;
    }

    // Recolour an alpha shape, optionally with a vertical gradient (gold foil type).
    internal static CardCanvas Tint(CardCanvas c, Color32 top, Color32? bottom = null)
    {
        var o = new CardCanvas(c.W, c.H);
        for (int y = 0; y < c.H; y++)
        {
            Color32 col = bottom.HasValue ? CardCanvas.Mix(top, bottom.Value, y / (float)Mathf.Max(1, c.H - 1)) : top;
            for (int x = 0; x < c.W; x++)
            {
                byte a = c.P[y * c.W + x].a;
                o.P[y * c.W + x] = new Color32(col.r, col.g, col.b, (byte)(a * col.a / 255));
            }
        }
        return o;
    }

    // Dark ink rim behind type, the way the game sets titles on art.
    internal static CardCanvas Rim(CardCanvas c, int px, Color32 ink)
    {
        var o = new CardCanvas(c.W + 2 * px, c.H + 2 * px);
        for (int y = 0; y < c.H; y++)
            for (int x = 0; x < c.W; x++)
            {
                byte a = c.P[y * c.W + x].a;
                if (a < 40) continue;
                for (int dy = -px; dy <= px; dy++)
                    for (int dx = -px; dx <= px; dx++)
                        if (dx * dx + dy * dy <= px * px)
                        {
                            int i = (y + px + dy) * o.W + x + px + dx;
                            if (o.P[i].a < a) o.P[i] = new Color32(ink.r, ink.g, ink.b, a);
                        }
            }
        o.Composite(c, px, px);
        return o;
    }
}
