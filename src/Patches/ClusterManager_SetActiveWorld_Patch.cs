using HarmonyLib;
using RevealStarMap.Runtime;

namespace RevealStarMap.Patches;

[HarmonyPatch(typeof(ClusterManager), nameof(ClusterManager.SetActiveWorld))]
public static class ClusterManager_SetActiveWorld_Patch
{
    // Runs before the change is announced, while the leaving world's camera is still current.
    internal static void Prefix(int __0, out System.Action? __state)
    {
        __state = RevealSessionCoordinator.BeforeActiveWorldChange(__0);
    }

    // Runs after UserNavigation has recorded the leaving world.
    internal static void Finalizer(System.Action? __state)
    {
        __state?.Invoke();
    }
}
