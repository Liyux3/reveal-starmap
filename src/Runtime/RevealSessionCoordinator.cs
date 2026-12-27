using RevealStarMap.Patches;
using RevealStarMap.State;
using UnityEngine;

namespace RevealStarMap.Runtime;

internal static class RevealSessionCoordinator
{
    private const int CurrentCameraSafetyVersion = 3;
    private static volatile PreviewTarget target = PreviewTarget.None;
    private static PreviewCamera? camera;
    private static bool resumePending;

    internal static PreviewTarget Target => target;
    internal static RevealPreviewMode ActiveMode => target.Mode;
    internal static int ActiveWorldId => target.WorldId;
    internal static bool IsStarMapPreviewActive => target == PreviewTarget.StarMap;
    internal static bool IsCanvasPreviewActive => target == PreviewTarget.Canvas;
    internal static event System.Action? PreviewChanged;

    private static RevealSnapshotState? State =>
        SaveGame.Instance == null ? null : SaveGame.Instance.GetComponent<RevealSnapshotState>();

    internal static bool IsWorldPreviewActive(int worldId) =>
        target.Mode == RevealPreviewMode.World && target.WorldId == worldId;

    internal static void InitializeAndMigrate()
    {
        CleanupSession();
        RevealSnapshotState? state = State;
        if (state == null) return;

        var persisted = state.PreviewMode;
        bool starMap = RevealSnapshotStore.ShouldRestore() && RevealSnapshotStore.Restore();
        bool grid = GridRevealSnapshotStore.HasActiveSnapshot() && GridRevealSnapshotStore.Restore();
        resumePending = grid || persisted == RevealPreviewMode.World || persisted == RevealPreviewMode.Canvas;
        if (starMap || persisted == RevealPreviewMode.StarMap)
            target = PreviewTarget.StarMap;
        if (!resumePending) FinishLoad(state);
        if (IsStarMapPreviewActive) RevealSnapshotStore.RefreshClusterMap();
        PreviewChanged?.Invoke();
    }

    private static void FinishLoad(RevealSnapshotState state)
    {
        state.SetPreview(target);
        state.MarkCameraSafetyVersion(CurrentCameraSafetyVersion);
        resumePending = false;
    }

    internal static bool Ready()
    {
        if (!resumePending) return true;
        RevealSnapshotState? state = State;
        if (state == null || !PreviewCamera.Resume(state)) return false;
        FinishLoad(state);
        return true;
    }

    internal static void CleanupSession()
    {
        PreviewLighting.Cleanup();
        target = PreviewTarget.None;
        resumePending = false;
        camera = null; // Scene teardown owns the old camera. Never touch a new scene's singleton.
    }

    internal static void ToggleStarMap()
    {
        bool ending = IsStarMapPreviewActive;
        if (!Transition(ending ? PreviewTarget.None : PreviewTarget.StarMap)) return;
        var settings = RevealStarMapSettingsManager.Current;
        if (ending) Notify("status.star.off");
        else Notify("status.star.on", RevealInput.FormatHotkey(settings.Modifier, settings.FunctionKey));
    }

    internal static void ToggleCanvas()
    {
        bool ending = IsCanvasPreviewActive;
        if (!Transition(ending ? PreviewTarget.None : PreviewTarget.Canvas)) return;
        var settings = RevealStarMapSettingsManager.Current;
        if (ending) Notify("status.canvas.off");
        else Notify("status.canvas.on", RevealInput.FormatHotkey(settings.CanvasModifier, settings.CanvasFunctionKey));
    }

    internal static void ToggleWorld(WorldContainer world)
    {
        if (world == null || ClusterManager.Instance == null || ClusterManager.Instance.GetWorld(world.id) != world) return;
        bool ending = IsWorldPreviewActive(world.id);
        if (!Transition(ending ? PreviewTarget.None : PreviewTarget.World(world.id), world)) return;
        if (ending) Notify("status.world.off");
        else Notify("status.world.on", GridRevealRuntime.GetWorldName(world));
    }

    internal static void EndTerrain()
    {
        if (!target.UsesCamera) return;
        bool canvas = IsCanvasPreviewActive;
        if (Transition(PreviewTarget.None)) Notify(canvas ? "status.canvas.off" : "status.world.off");
    }

    private static bool Transition(PreviewTarget next, WorldContainer? world = null, bool returnHome = true)
    {
        if (MapExport.Framing || Game.Instance == null || Game.Instance.IsLoading() || !Ready()) return false;
        RevealSnapshotState? state = State;
        if (state == null) return false;
        if (next.UsesCamera)
        {
            if (!Grid.IsInitialized() || CameraController.Instance == null || ClusterManager.Instance == null) return false;
            if (next == PreviewTarget.Canvas && !CanvasZonePreview.Available)
            {
                Warn("error.canvas");
                return false;
            }
            if (!PropertyTextures_FogOfWar_Patch.Available)
            {
                Warn("error.terrain");
                return false;
            }
            camera ??= new PreviewCamera(CameraController.Instance, state);
        }

        var previous = target;
        int beforeWorld = ClusterManager.Instance == null ? -1 : ClusterManager.Instance.activeWorldId;
        target = next;
        state.SetPreview(next);
        if (previous == PreviewTarget.StarMap || next == PreviewTarget.StarMap)
            RevealSnapshotStore.RefreshClusterMap();
        if (next.UsesCamera) camera!.Frame(world);
        else if (camera != null)
        {
            try { camera.Release(returnHome); }
            finally { camera = null; }
        }
        if ((previous == PreviewTarget.Canvas || next == PreviewTarget.Canvas) && returnHome &&
            ClusterManager.Instance != null && ClusterManager.Instance.activeWorldId == beforeWorld)
            CanvasZonePreview.Refresh();
        CameraController.Instance?.VisibleArea.Update();
        PreviewChanged?.Invoke();
        return true;
    }

    internal static System.Action? BeforeActiveWorldChange(int worldId)
    {
        if (MapExport.Framing) MapExport.Cancel();
        if (camera == null || ClusterManager.Instance == null || ClusterManager.Instance.activeWorldId == worldId)
            return null;

        var restore = camera.PreserveNavigation(ClusterManager.Instance.activeWorldId, worldId, target.UsesCamera);
        if (!camera.Switching && target.UsesCamera)
        {
            bool canvas = IsCanvasPreviewActive;
            if (Transition(PreviewTarget.None, returnHome: false))
                Notify(canvas ? "status.canvas.off" : "status.world.off");
        }
        return restore;
    }

    internal static void EnforcePreviewZoomLimit() => camera?.EnforceLimit(target);

    internal static void Notify(string key, params object[] values)
    {
        Debug.Log($"{RevealStarMapMod.Tag} {RevealText.Format(key, values)}");
        if (RevealStarMapSettingsManager.Current.Feedback == ActionFeedback.EveryAction)
            ShowMessage(key, values);
    }

    internal static void Warn(string key, params object[] values)
    {
        Debug.LogWarning($"{RevealStarMapMod.Tag} {RevealText.Format(key, values)}");
        ShowMessage(key, values);
    }

    // Use the screen's native notification path without serializing transient UI or
    // local export paths into Messenger's save queue. It can't resolve mod types on load.
    internal static void ShowMessage(string key, params object[] values)
    {
        var screen = NotificationScreen.Instance;
        if (screen != null && NotificationManager.Instance != null)
            screen.GetComponent<Notifier>()?.Add(new MessageNotification(new RevealStarMapMessage(key, values)));
    }
}
