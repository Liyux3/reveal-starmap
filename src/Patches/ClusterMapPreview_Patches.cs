using System.Collections.Generic;
using HarmonyLib;
using RevealStarMap.Runtime;

namespace RevealStarMap.Patches;

internal static class StarMapPreviewQueryScope
{
    [System.ThreadStatic]
    private static int depth;

    internal static bool Active => depth > 0 && RevealSessionCoordinator.IsStarMapPreviewActive;

    internal static void Enter()
    {
        depth++;
    }

    internal static void Exit()
    {
        if (depth > 0)
        {
            depth--;
        }
    }
}

[HarmonyPatch(typeof(ClusterMapScreen), nameof(ClusterMapScreen.GetRevealLevel))]
public static class ClusterMapScreen_GetRevealLevel_Patch
{
    public static void Postfix(ref ClusterRevealLevel __result)
    {
        if (RevealSessionCoordinator.IsStarMapPreviewActive)
        {
            __result = ClusterRevealLevel.Visible;
        }
    }
}

[HarmonyPatch(typeof(ClusterMapHex), nameof(ClusterMapHex.SetRevealed))]
public static class ClusterMapHex_SetRevealed_Patch
{
    public static void Prefix(ref ClusterRevealLevel level)
    {
        if (RevealSessionCoordinator.IsStarMapPreviewActive)
        {
            level = ClusterRevealLevel.Visible;
        }
    }
}

[HarmonyPatch(typeof(ClusterGrid), nameof(ClusterGrid.GetVisibleEntitiesAtCell))]
public static class ClusterGrid_GetVisibleEntitiesAtCell_Patch
{
    public static void Postfix(ClusterGrid __instance, AxialI cell, ref List<ClusterGridEntity> __result)
    {
        if (!StarMapPreviewQueryScope.Active || !__instance.cellContents.TryGetValue(cell, out List<ClusterGridEntity>? entities))
        {
            return;
        }

        // Vanilla returns a fresh list, already populated for analyzed cells.
        if (__result.Count != 0) return;
        foreach (ClusterGridEntity entity in entities)
        {
            if (entity != null && entity.IsVisible)
            {
                __result.Add(entity);
            }
        }
    }
}

[HarmonyPatch(typeof(ClusterGrid), nameof(ClusterGrid.GetVisibleEntityOfLayerAtCell))]
public static class ClusterGrid_GetVisibleEntityOfLayerAtCell_Patch
{
    public static void Postfix(ClusterGrid __instance, AxialI cell, EntityLayer entityLayer, ref ClusterGridEntity __result)
    {
        if (__result != null || !StarMapPreviewQueryScope.Active || !__instance.cellContents.TryGetValue(cell, out List<ClusterGridEntity>? entities))
        {
            return;
        }

        foreach (ClusterGridEntity entity in entities)
        {
            if (entity != null && entity.IsVisible && entity.Layer == entityLayer)
            {
                __result = entity;
                return;
            }
        }
    }
}

[HarmonyPatch]
internal static class StarMapUiScopePatch
{
    private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(ClusterMapScreen), nameof(ClusterMapScreen.SelectHex));
        yield return AccessTools.Method(typeof(ClusterMapScreen), "UpdateVis", new[] { typeof(bool) });
        yield return AccessTools.Method(typeof(ClusterMapSelectTool), "UpdateHoveredSelectables");
        yield return AccessTools.Method(typeof(ClusterMapHex), "TryGoTo");
    }

    internal static void Prefix() => StarMapPreviewQueryScope.Enter();

    internal static void Finalizer() => StarMapPreviewQueryScope.Exit();
}
