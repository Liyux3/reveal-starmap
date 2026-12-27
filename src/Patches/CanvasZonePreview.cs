using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RevealStarMap.Runtime;
using UnityEngine;

namespace RevealStarMap.Patches;

// Stock zone textures intentionally replace other asteroids' biome data with a
// red placeholder. Reuse the original painter, changing only its local filter.
// Never patch Grid.IsActiveWorld globally: simulation and input need the real answer.
internal static class CanvasZonePreview
{
    internal static bool Available { get; private set; }

    internal static void Install(Harmony harmony)
    {
        if (Available) return;
        try
        {
            MethodInfo paint = AccessTools.Method(typeof(SubworldZoneRenderData), "OnActiveWorldChanged", Type.EmptyTypes)
                ?? throw new MissingMethodException("SubworldZoneRenderData.OnActiveWorldChanged");
            // An empty material mask is not vacuum. ONI uses separate solid,
            // liquid and gas channels, and zeros outside the active world.
            var mass = ResolveMassWriter(typeof(PropertyTextures))
                ?? throw new MissingMethodException("PropertyTextures.UpdateSolidLiquidGasMass");
            var include = new HarmonyMethod(typeof(CanvasZonePreview), nameof(IncludeCanvas));
            harmony.Patch(paint, transpiler: include);
            harmony.Patch(mass, transpiler: include);
            Available = true;
        }
        catch (Exception e)
        {
            Debug.LogWarning($"{RevealStarMapMod.Tag} Full canvas unavailable: {e}");
        }
    }

    internal static MethodInfo? ResolveMassWriter(Type owner)
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        Type[] args = { typeof(TextureRegion), typeof(int), typeof(int), typeof(int), typeof(int), typeof(bool) };
        return owner.GetMethod("UpdateSolidLiquidGasMassImpl", flags, null, args, null) ??
            owner.GetMethod("UpdateSolidLiquidGasMass", flags, null, args, null);
    }

    private static IEnumerable<CodeInstruction> IncludeCanvas(IEnumerable<CodeInstruction> instructions)
    {
        var check = AccessTools.Method(typeof(Grid), nameof(Grid.IsActiveWorld), new[] { typeof(int) });
        var render = AccessTools.Method(typeof(CanvasZonePreview), nameof(ShouldDraw));
        int calls = 0;
        foreach (var step in instructions)
        {
            if (step.Calls(check))
            {
                step.operand = render;
                calls++;
            }
            yield return step;
        }
        if (calls != 1) throw new InvalidOperationException($"Unexpected world checks in zone renderer: {calls}");
    }

    private static bool ShouldDraw(int cell) =>
        RevealSessionCoordinator.IsCanvasPreviewActive ? Grid.WorldIdx[cell] != byte.MaxValue : Grid.IsActiveWorld(cell);

    // ONI refreshes on a native world switch. Entering/leaving canvas in the same
    // world has no such event. Repaint on these edges, never in Update.
    internal static void Refresh()
    {
        var zones = global::World.Instance?.zoneRenderData;
        if (zones != null) zones.OnActiveWorldChanged();
    }
}
