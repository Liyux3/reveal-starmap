using System;
using System.Collections.Generic;
using KSerialization;

namespace RevealStarMap.State;

[SerializationConfig(MemberSerialization.OptIn)]
public sealed class RevealSnapshotState : KMonoBehaviour
{
    [Serialize]
    private int previewMode;

    [Serialize]
    private int previewWorldId = -1;

    [Serialize]
    private int cameraSafetyVersion;

    // A save taken mid-preview contains the temporary world and zoom in ONI's own
    // camera record. Return to the player's view once, after ONI finishes loading.
    [Serialize] private int returnWorld = -1;
    [Serialize] private float returnX;
    [Serialize] private float returnY;
    [Serialize] private float returnZoom;

    [Serialize]
    private bool hasSnapshot;

    [Serialize]
    private bool revealApplied;

    [Serialize]
    private List<int> snapshotQs = new List<int>();

    [Serialize]
    private List<int> snapshotRs = new List<int>();

    [Serialize]
    private List<float> snapshotPoints = new List<float>();

    [Serialize]
    private bool hasGridSnapshot;

    [Serialize]
    private bool gridRevealApplied;

    [Serialize]
    private int gridSnapshotKind;

    [Serialize]
    private int gridSnapshotWorldId = -1;

    [Serialize]
    private int gridSnapshotOffsetX;

    [Serialize]
    private int gridSnapshotOffsetY;

    [Serialize]
    private int gridSnapshotWidth;

    [Serialize]
    private int gridSnapshotHeight;

    [Serialize]
    private byte[] gridVisibleSnapshot = Array.Empty<byte>();

    [Serialize]
    private byte[] gridSpawnableSnapshot = Array.Empty<byte>();

    internal bool HasSnapshot => hasSnapshot && snapshotQs != null && snapshotRs != null && snapshotPoints != null &&
        snapshotQs.Count == snapshotRs.Count && snapshotQs.Count == snapshotPoints.Count;

    internal RevealPreviewMode PreviewMode => (RevealPreviewMode)previewMode;

    internal int PreviewWorldId => previewWorldId;

    internal int CameraSafetyVersion => cameraSafetyVersion;

    internal bool RevealApplied => revealApplied;

    internal bool HasGridSnapshot => hasGridSnapshot &&
        gridSnapshotWidth > 0 &&
        gridSnapshotHeight > 0 &&
        gridVisibleSnapshot != null && gridSpawnableSnapshot != null &&
        gridVisibleSnapshot.LongLength == (long)gridSnapshotWidth * gridSnapshotHeight &&
        gridSpawnableSnapshot.Length == gridVisibleSnapshot.Length;

    internal bool GridRevealApplied => gridRevealApplied;

    internal GridRevealSnapshotKind GridSnapshotKind => (GridRevealSnapshotKind)gridSnapshotKind;

    internal int GridSnapshotWorldId => gridSnapshotWorldId;

    internal int GridSnapshotOffsetX => gridSnapshotOffsetX;

    internal int GridSnapshotOffsetY => gridSnapshotOffsetY;

    internal int GridSnapshotWidth => gridSnapshotWidth;

    internal int GridSnapshotHeight => gridSnapshotHeight;

    internal byte[] GridVisibleSnapshot => gridVisibleSnapshot;

    internal byte[] GridSpawnableSnapshot => gridSpawnableSnapshot;

    internal Dictionary<AxialI, float> RestoreSnapshot()
    {
        var restored = new Dictionary<AxialI, float>(snapshotQs.Count);
        for (int i = 0; i < snapshotQs.Count; i++)
        {
            // AxialI's constructor is (R, Q); the legacy lists are explicitly Q then R.
            restored[new AxialI(snapshotRs[i], snapshotQs[i])] = snapshotPoints[i];
        }

        return restored;
    }

    internal void ClearGridSnapshot()
    {
        hasGridSnapshot = false;
        gridRevealApplied = false;
        gridSnapshotKind = (int)GridRevealSnapshotKind.None;
        gridSnapshotWorldId = -1;
        gridSnapshotOffsetX = 0;
        gridSnapshotOffsetY = 0;
        gridSnapshotWidth = 0;
        gridSnapshotHeight = 0;
        gridVisibleSnapshot = Array.Empty<byte>();
        gridSpawnableSnapshot = Array.Empty<byte>();
    }

    internal void ClearSnapshot()
    {
        hasSnapshot = false;
        revealApplied = false;
        snapshotQs.Clear();
        snapshotRs.Clear();
        snapshotPoints.Clear();
    }

    internal void SetPreview(PreviewTarget target)
    {
        previewMode = (int)target.Mode;
        previewWorldId = target.WorldId;
        if (!target.UsesCamera) ClearReturnView();
    }

    internal void RememberView(int world, UnityEngine.Vector3 position, float zoom)
    {
        returnWorld = world;
        returnX = position.x;
        returnY = position.y;
        returnZoom = zoom;
    }

    internal bool TryGetReturnView(out int world, out UnityEngine.Vector3 position, out float zoom)
    {
        world = returnWorld;
        position = new UnityEngine.Vector3(returnX, returnY, -100f);
        zoom = returnZoom;
        return world >= 0 && zoom > 0 && !float.IsInfinity(zoom) &&
            !float.IsNaN(returnX) && !float.IsInfinity(returnX) &&
            !float.IsNaN(returnY) && !float.IsInfinity(returnY);
    }

    private void ClearReturnView()
    {
        returnWorld = -1;
        returnX = returnY = returnZoom = 0;
    }

    internal void MarkCameraSafetyVersion(int version)
    {
        cameraSafetyVersion = version;
    }
}
