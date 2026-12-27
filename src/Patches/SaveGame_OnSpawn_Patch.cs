using HarmonyLib;
using RevealStarMap.Runtime;
using RevealStarMap.State;

namespace RevealStarMap.Patches;

[HarmonyPatch(typeof(SaveGame))]
public static class SaveGame_OnSpawn_Patch
{
    // SaveLoadRoot only deserializes components already present on the prefab.
    [HarmonyPatch("OnPrefabInit")]
    [HarmonyPostfix]
    public static void OnPrefabInitPostfix(SaveGame __instance)
    {
        if (DlcManager.FeatureClusterSpaceEnabled())
            __instance.gameObject.AddOrGet<RevealSnapshotState>();
    }

    [HarmonyPatch("OnSpawn")]
    [HarmonyPostfix]
    public static void Postfix(SaveGame __instance)
    {
        if (!DlcManager.FeatureClusterSpaceEnabled())
        {
            return;
        }

        __instance.gameObject.AddOrGet<RevealSnapshotState>();
        __instance.gameObject.AddOrGet<RevealStarMapController>();
    }
}

// Saves serialize both the active world and the camera. Never serialize a temporary
// export frame, or let vanilla mistake our freeze camera for its own pending capture.
[HarmonyPatch]
internal static class MapExport_ReleaseCamera_Patch
{
    internal static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
    {
        var save = AccessTools.Method(typeof(SaveLoader), nameof(SaveLoader.Save),
            new[] { typeof(string), typeof(bool), typeof(bool) });
        if (save != null) yield return save;
        var screenshot = AccessTools.Method(typeof(Timelapser), "SaveScreenshot", System.Type.EmptyTypes);
        if (screenshot != null) yield return screenshot;
    }

    internal static void Prefix()
    {
        if (MapExport.Framing) MapExport.Cancel();
    }
}
