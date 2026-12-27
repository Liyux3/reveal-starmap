using System;
using HarmonyLib;
using RevealStarMap.Runtime;
using UnityEngine;

namespace RevealStarMap.Patches;

// LightBufferCompositor draws the game's invalid-area stripes over otherwise
// valid terrain outside the currently controlled asteroid. Keep the lighting,
// particles and normal build restrictions. Borrow only this material slot for
// the duration of the compositor draw, including exceptional exits.
internal static class PreviewLighting
{
    private const string Invalid = "_InvalidTex";
    private static Texture2D? clear;

    internal static void Install(Harmony harmony)
    {
        try
        {
            var render = AccessTools.Method(typeof(LightBufferCompositor), "OnRenderImage",
                new[] { typeof(RenderTexture), typeof(RenderTexture) });
            if (render == null || AccessTools.Field(typeof(LightBufferCompositor), "material")?.FieldType != typeof(Material))
                throw new MissingMemberException("LightBufferCompositor.material or OnRenderImage");
            harmony.Patch(render, prefix: new HarmonyMethod(typeof(PreviewLighting), nameof(Before)),
                finalizer: new HarmonyMethod(typeof(PreviewLighting), nameof(After)));
        }
        catch (Exception e)
        {
            Debug.LogWarning($"{RevealStarMapMod.Tag} Preview may show native boundary stripes: {e}");
        }
    }

    private static void Before(Material ___material, out Texture? __state)
    {
        __state = null;
        if (!RevealSessionCoordinator.Target.UsesCamera || ___material == null ||
            !___material.HasProperty(Invalid)) return;
        Texture original = ___material.GetTexture(Invalid);
        if (original == null || original == clear) return;
        if (clear == null)
        {
            clear = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            clear.SetPixel(0, 0, Color.clear);
            clear.Apply(false, true);
        }
        __state = original;
        ___material.SetTexture(Invalid, clear);
    }

    private static void After(Material ___material, Texture? __state)
    {
        if (__state != null && ___material != null && ___material.GetTexture(Invalid) == clear)
            ___material.SetTexture(Invalid, __state);
    }

    internal static void Cleanup()
    {
        if (clear != null) UnityEngine.Object.Destroy(clear);
        clear = null;
    }
}
