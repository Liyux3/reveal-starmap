namespace RevealStarMap.State;

internal enum RevealPreviewMode
{
    None = 0,
    StarMap = 1,
    World = 2,
    Canvas = 3
}

// Publish mode and world together. A terrain worker can finish an old frame but
// cannot combine a new mode with the previous frame's world ID.
internal sealed class PreviewTarget
{
    internal static readonly PreviewTarget None = new PreviewTarget(RevealPreviewMode.None);
    internal static readonly PreviewTarget StarMap = new PreviewTarget(RevealPreviewMode.StarMap);
    internal static readonly PreviewTarget Canvas = new PreviewTarget(RevealPreviewMode.Canvas);
    internal static PreviewTarget World(int id) => new PreviewTarget(RevealPreviewMode.World, id);

    internal readonly RevealPreviewMode Mode;
    internal readonly int WorldId;
    internal bool UsesCamera => Mode == RevealPreviewMode.World || Mode == RevealPreviewMode.Canvas;

    private PreviewTarget(RevealPreviewMode mode, int worldId = -1)
    {
        Mode = mode;
        WorldId = worldId;
    }
}
