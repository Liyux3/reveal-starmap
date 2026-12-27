using HarmonyLib;
using RevealStarMap.Runtime;
using UnityEngine;

namespace RevealStarMap.Patches;

[HarmonyPatch(typeof(CameraController), "ConstrainToWorld")]
public static class CameraController_ConstrainToWorld_Patch
{
    // Vanilla constrains to the active world; the canvas preview uses the whole canvas.
    public static bool Prefix()
    {
        return !RevealSessionCoordinator.IsCanvasPreviewActive;
    }

    // Vanilla stops constraining once the view is larger than the world. Constrain here, before
    // Update publishes the camera to shaders and VisibleArea, so culling sees the final position.
    // Clamp before a predictive camera's final observer measures the correction.
    [HarmonyPriority(Priority.VeryLow)]
    public static void Postfix(CameraController __instance)
    {
        CameraControllerVanillaBounds.Apply(__instance);
    }
}

internal static class CameraControllerVanillaBounds
{
    internal static void Apply(CameraController controller)
    {
        Camera camera = Camera.main;
        if (Game.Instance == null || Game.Instance.IsLoading() || controller.FreeCameraEnabled ||
            camera == null || MapExport.Framing)
        {
            return;
        }

        Ray lowerRay = camera.ViewportPointToRay(Vector3.one * 0.33f);
        Ray upperRay = camera.ViewportPointToRay(Vector3.one - Vector3.one * 0.33f);
        float lowerDistance = Mathf.Abs(lowerRay.origin.z / lowerRay.direction.z);
        float upperDistance = Mathf.Abs(upperRay.origin.z / upperRay.direction.z);
        Vector3 lowerPoint = lowerRay.GetPoint(lowerDistance);
        Vector3 upperPoint = upperRay.GetPoint(upperDistance);
        Vector2 boundsMin;
        Vector2 boundsMax;
        Vector2 boundsSize;
        float upperBoundsY;

        if (RevealSessionCoordinator.IsCanvasPreviewActive)
        {
            if (!Grid.IsInitialized())
            {
                return;
            }

            boundsMin = Vector2.zero;
            boundsMax = new Vector2(Grid.WidthInMeters, Grid.HeightInMeters);
            boundsSize = boundsMax;
            upperBoundsY = boundsMax.y;
        }
        else
        {
            if (ClusterManager.Instance == null || ClusterManager.Instance.activeWorld == null)
            {
                return;
            }

            WorldContainer world = ClusterManager.Instance.activeWorld;
            boundsMin = world.minimumBounds * Grid.CellSizeInMeters;
            boundsMax = world.maximumBounds * Grid.CellSizeInMeters;
            boundsSize = new Vector2(world.Width, world.Height) * Grid.CellSizeInMeters;
            // The sky allowance belongs to this world, not to its offset on a tall canvas.
            upperBoundsY = boundsMax.y + boundsSize.y * 0.1f;
        }

        Vector3 position = controller.transform.GetPosition();
        float viewportWidth = upperPoint.x - lowerPoint.x;
        float viewportHeight = upperPoint.y - lowerPoint.y;

        if (viewportWidth > boundsSize.x)
        {
            position.x = (boundsMin.x + boundsMax.x) * 0.5f;
        }
        else
        {
            float correction = Mathf.Max(0f, boundsMin.x - lowerPoint.x);
            correction -= Mathf.Max(0f, upperPoint.x + correction - boundsMax.x);
            position.x += correction;
        }

        if (viewportHeight > boundsSize.y)
        {
            position.y = (boundsMin.y + boundsMax.y) * 0.5f;
        }
        else
        {
            float correction = Mathf.Max(0f, boundsMin.y - lowerPoint.y);
            correction -= Mathf.Max(0f, upperPoint.y + correction - upperBoundsY);
            position.y += correction;
        }

        if (position != controller.transform.GetPosition()) controller.transform.SetPosition(position);
    }
}
