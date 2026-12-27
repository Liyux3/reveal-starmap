using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace RevealStarMap.Runtime;

internal static class GridRevealRuntime
{
    // Use the same order for browsing and the collection sheet, including ties.
    internal static List<WorldContainer> Asteroids() =>
        ClusterManager.Instance.WorldContainers
            .Where(w => w != null && !w.IsModuleInterior && w.Width > 0 && w.Height > 0)
            .OrderBy(w => !w.IsStartWorld).ThenByDescending(w => (long)w.Width * w.Height)
            .ThenBy(w => w.id).ToList();

    internal static void Browse(int direction)
    {
        if (MapExport.Framing || ClusterManager.Instance == null ||
            RevealSessionCoordinator.ActiveMode != State.RevealPreviewMode.World) return;
        var worlds = Asteroids();
        int index = worlds.FindIndex(w => w.id == RevealSessionCoordinator.ActiveWorldId);
        if (index < 0 || worlds.Count < 2) return;
        RevealSessionCoordinator.ToggleWorld(worlds[(index + worlds.Count + (direction < 0 ? -1 : 1)) % worlds.Count]);
    }

    internal static void TriggerCanvasHotkeyAction()
    {
        RevealSessionCoordinator.ToggleCanvas();
    }

    internal static void TriggerWorldRevealAction(WorldContainer world)
    {
        RevealSessionCoordinator.ToggleWorld(world);
    }

    internal static bool IsWorldRevealActive(WorldContainer world)
    {
        return world != null && RevealSessionCoordinator.IsWorldPreviewActive(world.id);
    }

    internal static float ComputeOrthoSize(int width, int height)
    {
        float aspect = Camera.main != null && Camera.main.aspect > 0f ? Camera.main.aspect : 16f / 9f;
        float vertical = height * 0.55f;
        float horizontal = width / (2f * aspect) * 1.1f;
        return Mathf.Max(10f, Mathf.Max(vertical, horizontal));
    }

    internal static string GetWorldName(WorldContainer world)
    {
        ClusterGridEntity? entity = world.GetComponent<ClusterGridEntity>();
        return entity != null ? entity.GetProperName() : world.worldName;
    }
}
