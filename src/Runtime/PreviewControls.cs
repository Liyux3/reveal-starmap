using PeterHan.PLib.UI;
using RevealStarMap.State;
using UnityEngine;

namespace RevealStarMap.Runtime;

// Lives with one SaveGame. Only the overlay canvas owns visual objects; no key
// bindings or screens are registered globally for these contextual actions.
internal sealed class PreviewControls
{
    private GameObject? root, previous, next;
    private LocText? caption;
    private PreviewTarget? displayed;
    private int displayedWorldCount = -1;
    private int revision = -1;

    internal void Refresh()
    {
        var target = RevealSessionCoordinator.Target;
        bool visible = target.UsesCamera && !MapExport.Framing &&
            (ClusterMapScreen.Instance == null || !ClusterMapScreen.Instance.IsScreenActive()) &&
            CameraController.Instance != null && !CameraController.Instance.DisableUserCameraControl &&
            CameraController.Instance.activeFadeRoutine == null && !RevealInput.HasModal();
        if (!visible)
        {
            if (root != null && root.activeSelf) root.SetActive(false);
            return;
        }

        bool world = target.Mode == RevealPreviewMode.World;
        if (root == null || displayed?.Mode != target.Mode || revision != RevealStarMapSettingsManager.Revision)
        {
            var manager = GameScreenManager.Instance;
            if (manager == null || manager.ssOverlayCanvas == null) return;
            Destroy();
            root = new GameObject("RevealStarMapPreview", typeof(RectTransform));
            var row = root.rectTransform();
            row.SetParent(manager.ssOverlayCanvas.transform, false);
            row.anchorMin = row.anchorMax = row.pivot = new Vector2(.5f, 1f);
            row.sizeDelta = new Vector2(world ? 430f : 300f, 36f);
            row.anchoredPosition = new Vector2(0f, -66f);

            if (world)
            {
                previous = Add(new PButton("RevealPrevious") {
                    SpriteSize = new Vector2(17f, 17f),
                    ToolTip = RevealText.Get("world.previous"), OnClick = _ => GridRevealRuntime.Browse(-1)
                }.SetImageLeftArrow().SetKleiBlueStyle().Build(), 0, 38);
                next = Add(new PButton("RevealNext") {
                    SpriteSize = new Vector2(17f, 17f),
                    ToolTip = RevealText.Get("world.next"), OnClick = _ => GridRevealRuntime.Browse(1)
                }.SetImageRightArrow().SetKleiBlueStyle().Build(), 262, 38);
            }
            var label = Add(new PLabel("RevealSubject") { Text = RevealText.Get("category.canvas") }
                .SetKleiBlueColor().Build(), world ? 42 : 0, world ? 216 : 170);
            caption = label.GetComponentInChildren<LocText>(true);
            Add(new PButton("RevealReturn") {
                Text = RevealText.Get("world.end"), ToolTip = RevealText.Get("world.end.hint"),
                OnClick = _ => RevealSessionCoordinator.EndTerrain()
            }.SetKleiPinkStyle().Build(), world ? 306 : 176, 124);
            revision = RevealStarMapSettingsManager.Revision;
        }

        int currentWorldCount = world && ClusterManager.Instance != null ? ClusterManager.Instance.worldCount : -1;
        if (world && (displayed != target || displayedWorldCount != currentWorldCount))
        {
            var worlds = GridRevealRuntime.Asteroids();
            int index = worlds.FindIndex(w => w.id == target.WorldId);
            if (index < 0) { RevealSessionCoordinator.EndTerrain(); return; }
            if (caption != null)
            {
                caption.enableAutoSizing = true;
                caption.fontSizeMin = 11f;
                caption.fontSizeMax = 16f;
                caption.text = $"{index + 1}/{worlds.Count}   {GridRevealRuntime.GetWorldName(worlds[index])}";
            }
            PButton.SetButtonEnabled(previous!, worlds.Count > 1);
            PButton.SetButtonEnabled(next!, worlds.Count > 1);
            displayedWorldCount = currentWorldCount;
        }
        displayed = target;
        if (!root.activeSelf) root.SetActive(true);
        if (!world || !Input.anyKeyDown) return;
        int direction = RevealInput.BrowseDirection();
        if (direction != 0 && RevealInput.CanProcessHotkeys()) GridRevealRuntime.Browse(direction);
    }

    private GameObject Add(GameObject item, int offset, int width)
    {
        RectTransform rect = item.rectTransform();
        rect.SetParent(root!.transform, false);
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, .5f);
        rect.sizeDelta = new Vector2(width, 36f);
        rect.anchoredPosition = new Vector2(offset, 0);
        return item;
    }

    internal void Destroy()
    {
        if (root != null) UnityEngine.Object.Destroy(root);
        root = previous = next = null;
        caption = null;
        displayed = null;
        displayedWorldCount = -1;
    }
}
