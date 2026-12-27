using UnityEngine;

namespace RevealStarMap.Runtime;

internal sealed class RevealStarMapController : KMonoBehaviour
{
    private bool initialized;
    private readonly PreviewControls controls = new PreviewControls();
    private int settingsRevision = -1;
    private string? reportedConflict;
    private string? reportedExportConflict;
    private bool reportedSurveyConflict;
    private bool reportedFrontierConflict;
    private Component? frontier;
    private System.Reflection.FieldInfo? debugCommands;
    private bool checkedFrontier;

    protected override void OnSpawn()
    {
        base.OnSpawn();
        Initialize();
    }

    protected override void OnForcedCleanUp()
    {
        // KMonoBehaviour skips OnCleanUp during a scene load or application exit.
        MapExport.Cancel();
        controls.Destroy();
        RevealSessionCoordinator.CleanupSession();
        base.OnForcedCleanUp();
    }

    private void Update()
    {
        if (!initialized)
        {
            Initialize();
        }

        if (SaveGame.Instance == null || Game.Instance == null || Game.Instance.IsLoading() ||
            !DlcManager.FeatureClusterSpaceEnabled()) return;

        if (!RevealSessionCoordinator.Ready()) return;
        // Limit only our own preview. Patching CameraController.Update would
        // disable predictive cameras for the entire session, even while idle.
        RevealSessionCoordinator.EnforcePreviewZoomLimit();
        controls.Refresh();

        // Infinite Galaxy attaches this controller only to its own campaigns. Its debug
        // commands poll Unity directly, so consuming an ONI action cannot arbitrate them.
        if (!checkedFrontier)
        {
            checkedFrontier = true;
            frontier = SaveGame.Instance.GetComponent("RuntimeFrontierController");
            if (frontier != null && frontier.GetType().FullName == "InfiniteGalaxy.Runtime.RuntimeFrontierController")
                debugCommands = frontier.GetType().GetField("debugCommands",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        }
        var settings = RevealStarMapSettingsManager.Current;
        if (frontier != null && debugCommands != null && (Input.anyKeyDown || settingsRevision != RevealStarMapSettingsManager.Revision ||
            Time.frameCount % 60 == 0))
        {
            bool conflict = debugCommands.GetValue(frontier) is true &&
                (FrontierKey(settings.Modifier, settings.FunctionKey) ||
                 FrontierKey(settings.CanvasModifier, settings.CanvasFunctionKey) ||
                 FrontierKey(settings.ExportModifier, settings.ExportFunctionKey));
            if (conflict && !reportedFrontierConflict) RevealSessionCoordinator.Warn("error.frontier.conflict");
            reportedFrontierConflict = conflict;
        }

        if (settingsRevision != RevealStarMapSettingsManager.Revision)
        {
            settingsRevision = RevealStarMapSettingsManager.Revision;
            bool surveyConflict = RevealStarMapSettingsManager.SurveyHotkeyConflict;
            if (surveyConflict && !reportedSurveyConflict)
                RevealSessionCoordinator.Warn("error.survey.conflict", RevealInput.FormatHotkey(settings.Modifier, settings.FunctionKey));
            reportedSurveyConflict = surveyConflict;
            string? conflict = RevealStarMapSettingsManager.HotkeysConflict && !surveyConflict
                ? RevealInput.FormatHotkey(settings.Modifier, settings.FunctionKey)
                : null;
            if (conflict != null && conflict != reportedConflict)
                RevealSessionCoordinator.Warn("error.conflict", conflict);
            reportedConflict = conflict;
            string? exportConflict = RevealStarMapSettingsManager.ExportHotkeyConflict && !surveyConflict
                ? RevealInput.FormatHotkey(settings.ExportModifier, settings.ExportFunctionKey)
                : null;
            if (exportConflict != null && exportConflict != reportedExportConflict)
                RevealSessionCoordinator.Warn("error.export.conflict", exportConflict);
            reportedExportConflict = exportConflict;
        }

        // Screen-stack and text-field queries matter only on a matching key-down.
        if (MapExport.Framing || !Input.anyKeyDown)
        {
            return;
        }

        bool Pressed(RevealModifier modifier, RevealFunctionKey key) =>
            !(reportedFrontierConflict && FrontierKey(modifier, key)) && RevealInput.HotkeyPressed(modifier, key);

        if (Pressed(settings.Modifier, settings.FunctionKey))
        {
            if (RevealInput.CanProcessHotkeys()) RevealStarMapRuntime.TriggerStarmapHotkeyAction();
            return;
        }

        if (!RevealStarMapSettingsManager.HotkeysConflict &&
            Pressed(settings.CanvasModifier, settings.CanvasFunctionKey))
        {
            if (RevealInput.CanProcessHotkeys()) GridRevealRuntime.TriggerCanvasHotkeyAction();
            return;
        }

        if (!RevealStarMapSettingsManager.ExportHotkeyConflict &&
            Pressed(settings.ExportModifier, settings.ExportFunctionKey))
        {
            if (RevealInput.CanProcessHotkeys()) MapExport.Trigger(this);
        }
    }

    internal static bool FrontierKey(RevealModifier modifier, RevealFunctionKey key) =>
        modifier == RevealModifier.Shift && key >= RevealFunctionKey.F5 && key <= RevealFunctionKey.F9;

    private void Initialize()
    {
        if (initialized || SaveGame.Instance == null)
        {
            return;
        }

        initialized = true;
        RevealStarMapSettingsManager.Reload();
        RevealSessionCoordinator.InitializeAndMigrate();
    }
}
