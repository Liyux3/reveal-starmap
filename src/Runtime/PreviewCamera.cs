using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using RevealStarMap.Patches;
using RevealStarMap.State;
using UnityEngine;

namespace RevealStarMap.Runtime;

// One owner for an uninterrupted sequence of world and canvas previews.
internal sealed class PreviewCamera
{
    private static readonly AccessTools.FieldRef<CameraController, float> MaxZoom =
        AccessTools.FieldRefAccess<CameraController, float>("maxOrthographicSize");
    private static readonly FieldInfo? Views = AccessTools.Field(typeof(UserNavigation), "worldCameraPositions");

    private readonly CameraController camera;
    private readonly int origin;
    private readonly Vector3 position;
    private readonly float zoom, limit;
    private readonly bool free, ignoreFx;
    private readonly Transform? follow;
    private readonly WorldContainer? originalWorld;
    internal bool Switching { get; private set; }

    internal PreviewCamera(CameraController controller, RevealSnapshotState state)
    {
        camera = controller;
        originalWorld = ClusterManager.Instance.activeWorld;
        origin = ClusterManager.Instance.activeWorldId;
        position = camera.transform.GetPosition();
        zoom = camera.OrthographicSize;
        limit = MaxZoom(camera);
        free = camera.FreeCameraEnabled;
        ignoreFx = camera.ignoreClusterFX;
        follow = camera.followTarget;
        state.RememberView(origin, position, zoom);
    }

    private void SwitchTo(int id)
    {
        if (ClusterManager.Instance.activeWorldId == id) return;
        Switching = true;
        try { ClusterManager.Instance.SetActiveWorld(id); }
        finally { Switching = false; }
    }

    internal void Frame(WorldContainer? world)
    {
        ManagementMenu.Instance?.CloseAll();
        bool canvas = world == null;
        if (camera.ignoreClusterFX != canvas) camera.ToggleClusterFX();
        camera.FreeCameraEnabled = false;
        Vector2I offset = canvas ? default : world!.WorldOffset;
        int width = canvas ? Grid.WidthInCells : world!.Width;
        int height = canvas ? Grid.HeightInCells : world!.Height;
        float size = GridRevealRuntime.ComputeOrthoSize(width, height);
        if (!canvas) SwitchTo(world!.id);
        camera.SetMaxOrthographicSize(size);
        camera.SnapTo(new Vector3(offset.x + width / 2f, offset.y + height / 2f, -100f), size);
        CameraControllerVanillaBounds.Apply(camera);
    }

    internal void EnforceLimit(PreviewTarget target)
    {
        if (camera == null || camera != CameraController.Instance || MapExport.Framing) return;
        WorldContainer? world = target.Mode == RevealPreviewMode.World ? ClusterManager.Instance?.activeWorld : null;
        if (world == null && (target != PreviewTarget.Canvas || !Grid.IsInitialized())) return;
        float size = world == null ? GridRevealRuntime.ComputeOrthoSize(Grid.WidthInCells, Grid.HeightInCells)
            : GridRevealRuntime.ComputeOrthoSize(world.Width, world.Height);
        if (MaxZoom(camera) != size) camera.SetMaxOrthographicSize(size);
        if (camera.targetOrthographicSize > size || camera.OrthographicSize > size)
            camera.SnapTo(camera.transform.GetPosition(), Mathf.Min(camera.targetOrthographicSize, size));
    }

    internal void Release(bool returnHome)
    {
        if (camera == null) return;
        if (camera.ignoreClusterFX != ignoreFx) camera.ToggleClusterFX();
        camera.FreeCameraEnabled = free;
        camera.SetMaxOrthographicSize(limit);
        if (returnHome && originalWorld != null && ClusterManager.Instance != null &&
            ClusterManager.Instance.GetWorld(origin) == originalWorld)
        {
            SwitchTo(origin);
            camera.SnapTo(position, zoom);
            if (follow != null)
            {
                int cell = Grid.PosToCell(follow.position);
                if (Grid.IsValidCell(cell) && Grid.WorldIdx[cell] == origin) camera.SetFollowTarget(follow);
            }
            CameraControllerVanillaBounds.Apply(camera);
        }
        else
        {
            // The player's destination may not yet have its own navigation record.
            camera.SnapTo(camera.transform.GetPosition(), zoom);
        }
    }

    // UserNavigation records the leaving world and seeds an unseen destination with
    // the departure zoom. Undo both preview writes, leaving all other entries alone.
    internal System.Action? PreserveNavigation(int leaving, int destination, bool previewing)
    {
        return PreserveView(leaving, leaving == origin ? position : (Vector3?)null, zoom,
            Switching && previewing ? destination : (int?)null);
    }

    private static System.Action? PreserveView(int world, Vector3? start, float size, int? temporaryDestination = null)
    {
        var navigation = SaveGame.Instance == null ? null : SaveGame.Instance.GetComponent<UserNavigation>();
        if (navigation == null || Views?.GetValue(navigation) is not IDictionary views) return null;
        bool seeded = temporaryDestination.HasValue && !views.Contains(temporaryDestination.Value);
        object? point = views[world];
        if (start.HasValue && Views.FieldType.IsGenericType)
        {
            Type type = Views.FieldType.GetGenericArguments()[1];
            FieldInfo? pos = type.GetField("pos"), ortho = type.GetField("orthoSize");
            if (type.IsValueType && pos?.FieldType == typeof(Vector3) && ortho?.FieldType == typeof(float))
            {
                point = Activator.CreateInstance(type);
                pos.SetValue(point, start.Value);
                ortho.SetValue(point, size);
            }
        }
        return () =>
        {
            if (point == null) views.Remove(world);
            else views[world] = point;
            if (seeded) views.Remove(temporaryDestination!.Value);
        };
    }

    // Called once after the native load. Use the new session's limits, including
    // any zoom mod's current settings. Legacy saves have no return bookmark.
    internal static bool Resume(RevealSnapshotState state)
    {
        CameraController camera = CameraController.Instance;
        ClusterManager manager = ClusterManager.Instance;
        if (camera == null || Camera.main == null || manager == null || manager.activeWorld == null ||
            Game.Instance == null || Game.Instance.IsLoading()) return false;

        Vector3 pos = camera.transform.GetPosition();
        float size = camera.targetOrthographicSize;
        if (state.TryGetReturnView(out int id, out Vector3 saved, out float savedZoom) &&
            manager.GetWorld(id) is WorldContainer world && world != null &&
            saved.x >= world.WorldOffset.x && saved.x <= world.WorldOffset.x + world.Width &&
            saved.y >= world.WorldOffset.y && saved.y <= world.WorldOffset.y + world.Height)
        {
            pos = saved;
            size = savedZoom;
            if (id != manager.activeWorldId)
            {
                var restore = PreserveView(manager.activeWorldId, null, 0);
                try { manager.SetActiveWorld(id); }
                finally { restore?.Invoke(); }
            }
        }
        camera.SnapTo(pos, Mathf.Clamp(size, camera.minOrthographicSize, MaxZoom(camera)));
        CameraControllerVanillaBounds.Apply(camera);
        return true;
    }
}
