// Test-only driver. Built separately and never included in dist or Workshop uploads.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace RevealStarMap.LiveTests;

public sealed class ProbeMod : KMod.UserMod2
{
    public override void OnLoad(Harmony harmony)
    {
        Application.runInBackground = true;
        base.OnLoad(harmony);
        Debug.Log("[Reveal Live Test] Driver patches registered.");
    }

    [HarmonyPatch(typeof(SaveLoader), nameof(SaveLoader.Save), new[] { typeof(string), typeof(bool), typeof(bool) })]
    public static class IsolateSaveWrites
    {
        public static bool Prefix([HarmonyArgument(0)] ref string filename, [HarmonyArgument(1)] bool isAutoSave)
        {
            // SaveLoader prunes older saves before writing an autosave, independently
            // of the output filename. Never run that path in a validation profile.
            if (isAutoSave) return false;
            string root = Path.GetFullPath(Driver.Root).TrimEnd(Path.DirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            if (Path.GetFullPath(filename).StartsWith(root, StringComparison.Ordinal)) return true;
            string folder = Path.Combine(Driver.Root, "auto_save");
            Directory.CreateDirectory(folder);
            filename = Path.Combine(folder, Path.GetFileName(filename));
            Debug.Log("[Reveal Live Test] Redirected a save to " + filename);
            return true;
        }
    }

    [HarmonyPatch(typeof(Steamworks.SteamUserStats))]
    public static class IsolateAccountStats
    {
        public static IEnumerable<MethodBase> TargetMethods() => typeof(Steamworks.SteamUserStats)
            .GetMethods(BindingFlags.Public | BindingFlags.Static).Where(method => method.ReturnType == typeof(bool)
                && new[] { "SetAchievement", "ClearAchievement", "SetStat", "StoreStats", "ResetAllStats" }.Contains(method.Name));

        public static bool Prefix(ref bool __result)
        {
            __result = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(MainMenu), "OnSpawn")]
    public static class MainMenuProbe
    {
      public static void Postfix()
      {
        if (UnityEngine.Object.FindObjectOfType<Driver>() != null) return;
        var go = new GameObject("RevealStarMapLiveProbe");
        UnityEngine.Object.DontDestroyOnLoad(go);
        go.AddComponent<Driver>();
        Debug.Log("[Reveal Live Test] Driver started in main menu.");
      }
    }

    public override void OnAllModsLoaded(Harmony harmony, IReadOnlyList<KMod.Mod> mods)
    {
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            var t = asm.GetType("PeterHan.PLib.Options.OptionsDialog");
            var method = t == null ? null : AccessTools.Method(t, "ShowDialog");
            if (method != null)
                harmony.Patch(method, postfix: new HarmonyMethod(typeof(Driver), nameof(Driver.RecordDialog)));
        }
    }
}

public sealed class Driver : MonoBehaviour
{
    internal static readonly string Root = File.ReadAllText(Path.Combine(
        Path.GetDirectoryName(typeof(Driver).Assembly.Location), "probe-root.txt")).Trim();
    private string lastId = "";
    private float nextPoll;
    private SaveGame lastSave;
    private static object options;

    public static void RecordDialog(object __instance)
    {
        var type = (Type)AccessTools.Field(__instance.GetType(), "optionsType").GetValue(__instance);
        if (type == typeof(RevealStarMapSettings)) options = __instance;
    }

    private static readonly float[] frameSeconds = new float[240];
    private static int frameCount;

    private void Update()
    {
        frameSeconds[frameCount++ % frameSeconds.Length] = Time.unscaledDeltaTime;
        if (SaveGame.Instance != null && !Game.Instance.IsLoading() && SaveGame.Instance != lastSave)
        {
            lastSave = SaveGame.Instance;
            SpeedControlScreen.Instance.Pause(false);
        }
        if (Time.unscaledTime < nextPoll) return;
        nextPoll = Time.unscaledTime + 0.25f;
        string command = Path.Combine(Root, "command.json");
        if (!File.Exists(command)) return;
        JObject input;
        try { input = JObject.Parse(File.ReadAllText(command)); }
        catch { return; }
        string id = (string)input["id"];
        if (id == lastId) return;
        lastId = id;
        try { Reply(id, true, Run(input)); }
        catch (Exception e) { Reply(id, false, e.ToString()); }
    }

    private static void Reply(string id, bool ok, object result) => File.WriteAllText(
        Path.Combine(Root, "result.json"), JsonConvert.SerializeObject(new { id, ok, result }, Formatting.Indented));

    private static object Call(string type, string method, params object[] args) =>
        AccessTools.Method(typeof(RevealStarMapSettings).Assembly.GetType("RevealStarMap.Runtime." + type), method).Invoke(null, args);

    private static string TestSave(string name)
    {
        if (Path.GetFileName(name) != name || !name.EndsWith(".sav")) throw new ArgumentException("Test save basename required");
        return Path.Combine(Root, name);
    }

    private static void RequireLoadedGame()
    {
        if (Game.Instance == null || SaveGame.Instance == null || Game.Instance.IsLoading() || ClusterGrid.Instance == null)
            throw new InvalidOperationException("A fully loaded game is required");
    }

    private static string RequireTestSave()
    {
        RequireLoadedGame();
        string active = SaveLoader.GetActiveSaveFilePath();
        if (string.IsNullOrEmpty(active)) throw new InvalidOperationException("Active test save required");
        string save = Path.GetFullPath(active);
        string root = Path.GetFullPath(Root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        if (!save.StartsWith(root, StringComparison.Ordinal) || !File.Exists(save))
            throw new InvalidOperationException("Active save must exist within Driver.Root");
        // Reject links below the trusted root, including a linked save file.
        for (string entry = save; entry.Length >= root.Length; entry = Path.GetDirectoryName(entry))
            if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Active test save path contains a symbolic link");
        return save;
    }

    private static Dictionary<AxialI, float> RevealPoints(ClusterFogOfWarManager.Instance fog) =>
        (Dictionary<AxialI, float>)AccessTools.Field(fog.GetType(), "m_revealPointsByCell").GetValue(fog);

    private static object Research(JObject c)
    {
        string save = RequireTestSave();
        if (c["points"] == null || (c["points"].Type != JTokenType.Integer && c["points"].Type != JTokenType.Float))
            throw new ArgumentException("Finite positive numeric points required");
        float amount = (float)c["points"];
        if (float.IsNaN(amount) || float.IsInfinity(amount) || amount <= 0f)
            throw new ArgumentException("Finite positive points required");
        if (c["r"]?.Type != JTokenType.Integer || c["q"]?.Type != JTokenType.Integer)
            throw new ArgumentException("Integer target r and q required");
        var target = new AxialI((int)c["r"], (int)c["q"]);
        if (!ClusterGrid.Instance.IsValidCell(target)) throw new ArgumentException("Invalid research target");
        var fog = SaveGame.Instance.GetSMI<ClusterFogOfWarManager.Instance>();
        if (fog == null) throw new InvalidOperationException("Native fog manager unavailable");
        var points = RevealPoints(fog);
        float before, after;
        bool beforeHadEntry = points.TryGetValue(target, out before);
        bool revealCompleted = fog.EarnRevealPointsForLocation(target, amount);
        bool afterHadEntry = points.TryGetValue(target, out after);
        return new { save, r = target.r, q = target.q, requestedPoints = amount,
            beforeHadEntry, beforePoints = before, afterHadEntry, afterPoints = after, revealCompleted };
    }

    private static object RocketReadiness(Clustercraft rocket)
    {
        var conditions = new List<object>();
        bool? prepped = null, ready = null;
        string gap = null, reading = "CraftModuleInterface";
        try
        {
            var modules = rocket.ModuleInterface;
            if (modules == null) throw new InvalidOperationException("Native module interface unavailable");
            // Matches CraftModuleInterface.CheckReadyToLaunch, including launchpad conditions.
            foreach (var group in new[] { ProcessCondition.ProcessConditionType.RocketPrep,
                ProcessCondition.ProcessConditionType.RocketStorage, ProcessCondition.ProcessConditionType.RocketFlight,
                ProcessCondition.ProcessConditionType.RocketBoard })
            {
                reading = group.ToString();
                var native = new List<ProcessCondition>();
                modules.PopulateConditionSet(group, native);
                foreach (var condition in native)
                {
                    reading = group + "/" + condition.GetType().FullName;
                    var status = condition.EvaluateCondition();
                    conditions.Add(new { group = group.ToString(), type = condition.GetType().FullName,
                        status = status.ToString(), message = condition.GetStatusMessage(status),
                        tooltip = condition.GetStatusTooltip(status), shownInUI = condition.ShowInUI() });
                }
            }
            reading = "CheckPreppedForLaunch/CheckReadyToLaunch";
            prepped = rocket.CheckPreppedForLaunch();
            ready = rocket.CheckReadyToLaunch();
        }
        catch (Exception e) { gap = reading + ": " + e.GetType().Name + ": " + e.Message; }
        return new { id = rocket.GetInstanceID(), rocket.Name, status = rocket.Status.ToString(),
            available = gap == null, preppedForLaunch = prepped, readyToLaunch = ready,
            launchRequested = rocket.LaunchRequested, instantBuild = DebugHandler.InstantBuildMode, conditions, gap };
    }

    private static object Run(JObject c)
    {
        switch ((string)c["action"])
        {
            case "batch":
                return ((JArray)c["commands"]).Select(command => Run((JObject)command)).ToArray();
            case "ui":
                return UnityEngine.Object.FindObjectsOfType<KButton>().Where(b => b.gameObject.activeInHierarchy)
                    .Select(b => new { id = b.GetInstanceID(), name = b.name, active = b.isInteractable,
                        text = string.Join(" / ", b.GetComponentsInChildren<LocText>().Select(t => t.text)),
                        pos = b.transform.position.ToString(), focused = KInputManager.isFocused }).ToArray();
            case "click":
                var button = UnityEngine.Object.FindObjectsOfType<KButton>().Single(b => b.GetInstanceID() == (int)c["button"]);
                button.SignalClick(KKeyCode.Mouse0);
                return button.name;
            case "options":
                // PLib is internal to the mod assembly, so reach its own POptions there.
                typeof(RevealStarMapSettings).Assembly.GetType("PeterHan.PLib.Options.POptions", true)
                    .GetMethod("ShowDialog", BindingFlags.Public | BindingFlags.Static)
                    .Invoke(null, new object[] { typeof(RevealStarMapSettings), null });
                return "Opened real PLib options dialog";
            case "option":
                var cats = (IEnumerable)AccessTools.Field(options.GetType(), "optionCategories").GetValue(options);
                foreach (var cat in cats)
                foreach (var entry in (IEnumerable)cat.GetType().GetProperty("Value").GetValue(cat, null))
                {
                    if ((string)entry.GetType().GetProperty("Field").GetValue(entry, null) != (string)c["field"]) continue;
                    entry.GetType().GetProperty("Value").SetValue(entry, (string)c["value"], null);
                    return new { field = (string)c["field"], value = entry.GetType().GetProperty("Value").GetValue(entry, null) };
                }
                throw new Exception("Option not found");
            case "load":
                LoadingOverlay.Load(() => LoadScreen.DoLoad(TestSave((string)c["name"])));
                return "Loading isolated test save";
            case "save":
                return SaveLoader.Instance.Save(TestSave((string)c["name"]), false, false);
            case "snapshot": return Snapshot();
            case "research": return Research(c);
            case "readiness":
                RequireLoadedGame();
                return c["rocket"] == null ? (object)Components.Clustercrafts.Select(RocketReadiness).ToArray() :
                    RocketReadiness(Components.Clustercrafts.Single(r => r.GetInstanceID() == (int)c["rocket"]));
            case "pause":
                SpeedControlScreen.Instance.Pause(false);
                return Snapshot();
            case "flight":
                RequireTestSave();
                if (DebugHandler.InstantBuildMode) throw new InvalidOperationException("Disable native instant-build mode before flight");
                var flying = Components.Clustercrafts.Single(r => r.GetInstanceID() == (int)c["rocket"]);
                var flightSelector = flying.GetComponent<RocketClusterDestinationSelector>();
                var destination = new AxialI((int)c["r"], (int)c["q"]);
                if (flightSelector == null || !ClusterGrid.Instance.IsValidCell(destination))
                    throw new ArgumentException("Native rocket selector and valid destination required");
                if (flying.Status != Clustercraft.CraftStatus.Grounded && flying.Status != Clustercraft.CraftStatus.InFlight)
                    throw new InvalidOperationException("Rocket must be grounded or in flight");
                string failure;
                var flightPath = ClusterGrid.Instance.GetPath(flying.Location, destination, flightSelector, out failure);
                // Native GetPath omits the starting cell; Count is the travel distance.
                if (flightPath == null || flightPath.Count == 0 || flightPath.Count > flying.GetRangeInTiles())
                    throw new InvalidOperationException("Native rocket route/fuel check failed: " + failure);
                var previous = flying.Destination;
                flightSelector.SetDestination(destination);
                if (flying.Status == Clustercraft.CraftStatus.Grounded)
                {
                    // RequestLaunch starts normal boarding; Launch later checks RocketBoard too.
                    if (!flying.CheckPreppedForLaunch())
                    {
                        string diagnostic = JsonConvert.SerializeObject(RocketReadiness(flying));
                        flightSelector.SetDestination(previous);
                        throw new InvalidOperationException("Native launch preparation check failed: " + diagnostic);
                    }
                    flying.RequestLaunch();
                    if (flying.Status == Clustercraft.CraftStatus.Grounded && !flying.LaunchRequested)
                    {
                        string diagnostic = JsonConvert.SerializeObject(RocketReadiness(flying));
                        flightSelector.SetDestination(previous);
                        throw new InvalidOperationException("Native launch request declined: " + diagnostic);
                    }
                }
                SpeedControlScreen.Instance.SetSpeed(2);
                SpeedControlScreen.Instance.Unpause(false);
                return new { id = flying.GetInstanceID(), rocket = flying.Name, r = flying.Location.r, q = flying.Location.q,
                    targetR = destination.r, targetQ = destination.q, steps = flightPath.Count,
                    status = flying.Status.ToString(), launchRequested = flying.LaunchRequested };
            case "route":
                var craft = Components.Clustercrafts.FirstOrDefault();
                var fixture = craft == null ? new GameObject("TestRouteSelector") : null;
                var selector = craft != null ? craft.GetComponent<RocketClusterDestinationSelector>() : fixture.AddComponent<ClusterDestinationSelector>();
                var start = craft != null ? craft.Location : ClusterManager.Instance.GetStartWorld().GetComponent<ClusterGridEntity>().Location;
                var target = c["r"] != null ? new AxialI((int)c["r"], (int)c["q"]) :
                    ClusterGrid.Instance.cellContents.Keys.First(cell => !ClusterGrid.Instance.IsCellVisible(cell) && ClusterGrid.Instance.GetAsteroidAtCell(cell) == null);
                string reason;
                var path = ClusterGrid.Instance.GetPath(start, target, selector, out reason);
                if (fixture != null) UnityEngine.Object.Destroy(fixture);
                return new { actualRocket = craft != null, start = start.ToString(), targetR = target.r, targetQ = target.q, steps = path?.Count, reason };
            case "resume-pointer":
                string resume = (string)c["path"];
                if (!Path.IsPathRooted(resume) || !File.Exists(resume)) throw new ArgumentException("Existing original save path required");
                SaveLoader.SetActiveSaveFilePath(resume);
                return "Original resume pointer restored";
            case "starmap":
                Call("RevealStarMapRuntime", "TriggerStarmapHotkeyAction");
                return Snapshot();
            case "canvas":
                Call("RevealSessionCoordinator", "ToggleCanvas");
                return Snapshot();
            case "world":
                Call("RevealSessionCoordinator", "ToggleWorld", ClusterManager.Instance.GetWorld((int)c["world"]));
                return "World preview requested";
            case "switch":
                // The world selector's own path: fade, SetActiveWorld, then UserNavigation's camera.
                CameraController.Instance.ActiveWorldStarWipe((int)c["world"]);
                return "Native world switch requested";
            case "perf":
                // Frame times over the last 240 frames; wait that long after a state change.
                var frames = frameSeconds.Take(Math.Min(frameCount, frameSeconds.Length)).Select(s => s * 1000f)
                    .OrderBy(ms => ms).ToArray();
                return new { frames = frames.Length, meanMs = frames.Average(),
                    p95Ms = frames[(int)(frames.Length * 0.95f)], maxMs = frames.Last() };
            case "shot":
                // Unity writes its own frame at the end of this frame; no system capture permission is needed.
                string shot = Path.Combine(Driver.Root, Path.GetFileName((string)c["name"]) + ".png");
                ScreenCapture.CaptureScreenshot(shot, c["scale"] == null ? 1 : (int)c["scale"]);
                return shot;
            case "export":
                // The shortcut's own entry point; the PNG path and timing appear in Player.log.
                Call("MapExport", "Trigger", Game.Instance);
                var exported = ClusterManager.Instance.activeWorld;
                return new { activeWorld = exported.id, name = exported.GetProperName(),
                    visibleCells = Enumerable.Range(0, Grid.CellCount).Count(c => Grid.WorldIdx[c] == exported.id && Grid.Visible[c] > 0) };
            case "export-status":
                var exporter = typeof(RevealStarMapSettings).Assembly.GetType("RevealStarMap.Runtime.MapExport", true);
                return new { capturing = AccessTools.Property(exporter, "Capturing").GetValue(null, null),
                    framing = AccessTools.Property(exporter, "Framing").GetValue(null, null),
                    timelapse = DebugHandler.TimelapseMode, frozen = CameraController.Instance.timelapseFreezeCamera?.enabled };
            case "dump":
                // Cell and landmark data of every asteroid, for designing the information map.
                return DumpWorlds();
            case "assets":
                // The game's own sprites and header type, for designing an export in its visual language.
                return ExportAssets(c["texts"]?.ToObject<string[]>() ?? new string[0]);
            case "tour":
                if (Path.GetFileName(RequireTestSave()) != "galaxy.sav" || !SpeedControlScreen.Instance.IsPaused ||
                    ClusterManager.Instance.activeWorldId != 0 || ClusterMapScreen.Instance.IsScreenActive() ||
                    ClusterManager.Instance.GetWorld(2) == null || CameraController.Instance.activeFadeRoutine != null)
                    throw new InvalidOperationException("Start from the paused neutral galaxy home view");
                var take = Path.GetFileName((string)c["name"]);
                if (string.IsNullOrWhiteSpace(take) || Directory.Exists(Path.Combine(Root, "footage", take)))
                    throw new ArgumentException("A fresh take name is required");
                Game.Instance.StartCoroutine(Tour(take));
                return "Playing neutral camera tour";
            case "record":
                // Footage at real speed for trailers: every frame, downscaled to 1080p, encoded off-thread.
                Game.Instance.StartCoroutine(Record((string)c["name"], (float)c["seconds"]));
                return "Recording " + (string)c["name"];
            case "starmap-zoom":
                // The starmap screen's own zoom (50 to 150; 75 by default), centred, for footage of the whole map.
                var map = ClusterMapScreen.Instance;
                float zoom = c["zoom"] == null ? 50f : (float)c["zoom"];
                AccessTools.Field(typeof(ClusterMapScreen), "m_targetZoomScale").SetValue(map, zoom);
                AccessTools.Field(typeof(ClusterMapScreen), "m_currentZoomScale").SetValue(map, zoom);
                var scroll = (UnityEngine.UI.ScrollRect)AccessTools.Field(typeof(ClusterMapScreen), "mapScrollRect").GetValue(map);
                scroll.normalizedPosition = new Vector2(0.5f, 0.5f);
                return new { zoom };
            case "world-ui":
                ClusterMapScreen.Instance.SelectEntity(ClusterManager.Instance.GetWorld((int)c["world"]).GetComponent<ClusterGridEntity>());
                return "World side screen targeted";
            case "show-map":
                ManagementMenu.Instance.ToggleClusterMap();
                return "Starmap toggled";
            case "camera":
                CameraController.Instance.SnapTo(new Vector3((float)c["x"], (float)c["y"], -100), (float)c["zoom"]);
                return "Camera moved for bounds test";
            case "quit":
                App.Quit();
                return "Graceful quit requested";
            default: throw new ArgumentException("Unknown command");
        }
    }

    private static void SaveSprite(Sprite sprite, string path)
    {
        Texture texture = sprite.texture;
        Rect rect = sprite.textureRect;
        var rt = RenderTexture.GetTemporary(texture.width, texture.height, 0, RenderTextureFormat.ARGB32);
        RenderTexture previous = RenderTexture.active;
        Graphics.Blit(texture, rt);
        RenderTexture.active = rt;
        var image = new Texture2D((int)rect.width, (int)rect.height, TextureFormat.ARGB32, false);
        image.ReadPixels(rect, 0, 0);
        RenderTexture.active = previous;
        RenderTexture.ReleaseTemporary(rt);
        File.WriteAllBytes(path, ImageConversion.EncodeToPNG(image));
        UnityEngine.Object.Destroy(image);
    }

    private static object ExportAssets(string[] texts)
    {
        string root = Path.Combine(Driver.Root, "assets");
        Directory.CreateDirectory(root);
        var saved = new List<object>();
        var wanted = new System.Text.RegularExpressions.Regex("^(GeyserGeneric_|OilWell|Headquarters|WarpPortal|WarpReceiver|WarpConduit|MassiveHeatSink|GeneShuffler|CryoTank|PropFacilityStatue|GravitasCreatureManipulator)");
        foreach (KPrefabID prefab in Assets.Prefabs.Where(p => p != null && wanted.IsMatch(p.PrefabTag.Name)))
        {
            Sprite? sprite = Def.GetUISprite(prefab.gameObject).first;
            if (sprite == null) continue;
            SaveSprite(sprite, Path.Combine(root, prefab.PrefabTag.Name + ".png"));
            saved.Add(new { id = prefab.PrefabTag.Name, name = prefab.GetProperName() });
        }
        foreach (WorldContainer w in ClusterManager.Instance.WorldContainers.Where(w => !w.IsModuleInterior))
        {
            Sprite? sprite = w.GetComponent<ClusterGridEntity>()?.GetUISprite();
            if (sprite != null) SaveSprite(sprite, Path.Combine(root, $"world-{w.id}.png"));
            saved.Add(new { id = $"world-{w.id}", name = w.GetProperName(),
                traits = w.WorldTraitIds?.Select(t => Strings.Get(ProcGen.SettingsCache.GetCachedWorldTrait(t, false)?.name ?? t).String).ToArray() });
        }
        // Header type: render each requested text with every loaded game font face whose name suggests a display face.
        var fonts = Resources.FindObjectsOfTypeAll<TMPro.TMP_FontAsset>().Select(f => f.name).Distinct().OrderBy(n => n).ToArray();
        var faces = Resources.FindObjectsOfTypeAll<TMPro.TMP_FontAsset>().Where(f => f.name.IndexOf("GRAYSTROKE", StringComparison.OrdinalIgnoreCase) >= 0 ||
            f.name.IndexOf("NotoSans-Regular", StringComparison.OrdinalIgnoreCase) >= 0).GroupBy(f => f.name).Select(g => g.First()).ToList();
        var holder = new GameObject("ProbeText");
        holder.transform.position = new Vector3(-200000f, -200000f, 0f);
        var lens = new GameObject("Camera").AddComponent<Camera>();
        lens.transform.SetParent(holder.transform, false);
        lens.orthographic = true; lens.clearFlags = CameraClearFlags.SolidColor; lens.backgroundColor = new Color(0, 0, 0, 0);
        lens.cullingMask = 1 << 31; lens.enabled = false; lens.nearClipPlane = 1f; lens.farClipPlane = 20f;
        var label = new GameObject("Label") { layer = 31 }.AddComponent<TMPro.TextMeshPro>();
        label.transform.SetParent(holder.transform, false);
        label.textWrappingMode = TMPro.TextWrappingModes.NoWrap;
        label.alignment = TMPro.TextAlignmentOptions.Center;
        label.color = Color.white;
        for (int f = 0; f < faces.Count; f++)
            for (int i = 0; i < texts.Length; i++)
            {
                label.font = faces[f];
                label.fontSize = 10f;
                label.text = texts[i];
                Vector2 size = label.GetPreferredValues(texts[i]);
                float scale = 96f / Math.Max(0.01f, label.GetPreferredValues("Hg").y);
                label.fontSize = 10f * scale;
                size = label.GetPreferredValues(texts[i]);
                int w = Mathf.CeilToInt(size.x + 24), h = Mathf.CeilToInt(size.y + 24);
                label.rectTransform.sizeDelta = new Vector2(w, h);
                label.rectTransform.localPosition = Vector3.zero;
                label.ForceMeshUpdate();
                lens.orthographicSize = h / 2f;
                lens.aspect = (float)w / h;
                lens.transform.localPosition = new Vector3(0, 0, -10f);
                var rt = RenderTexture.GetTemporary(w, h, 24, RenderTextureFormat.ARGB32);
                lens.targetTexture = rt;
                lens.Render();
                RenderTexture previous = RenderTexture.active;
                RenderTexture.active = rt;
                var image = new Texture2D(w, h, TextureFormat.ARGB32, false);
                image.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                RenderTexture.active = previous;
                lens.targetTexture = null;
                RenderTexture.ReleaseTemporary(rt);
                File.WriteAllBytes(Path.Combine(root, $"text-{f}-{i}.png"), ImageConversion.EncodeToPNG(image));
                UnityEngine.Object.Destroy(image);
            }
        UnityEngine.Object.DestroyImmediate(holder);
        File.WriteAllText(Path.Combine(root, "assets.json"), JsonConvert.SerializeObject(new { saved, fonts, faces = faces.Select(f => f.name), texts }, Formatting.Indented));
        return new { sprites = saved.Count, fonts = fonts.Length, faces = faces.Select(f => f.name) };
    }

    // Direct a single shot on the project-owned neutral galaxy. Playback and
    // capture share the game's frame clock; no commands are timed by shell sleeps.
    private static IEnumerator Tour(string name)
    {
        var camera = CameraController.Instance;
        var clock = SpeedControlScreen.Instance;
        var map = ClusterMapScreen.Instance;
        var world = ClusterManager.Instance.GetWorld(2).GetComponent<ClusterGridEntity>();
        var scroll = (UnityEngine.UI.ScrollRect)AccessTools.Field(typeof(ClusterMapScreen), "mapScrollRect").GetValue(map);
        var zoomTarget = AccessTools.FieldRefAccess<ClusterMapScreen, float>("m_targetZoomScale");
        var zoomNow = AccessTools.FieldRefAccess<ClusterMapScreen, float>("m_currentZoomScale");
        var home = camera.transform.position;
        int speed = clock.GetSpeed();
        float priorStep = Time.captureDeltaTime;
        // A paused save can have its own pause plus the driver's. Preserve the
        // exact count and never resume through an open modal or a loading screen.
        int pauseDepth = Traverse.Create(clock).Field("pauseCount").GetValue<int>();
        var cues = new List<string>();
        int phase = 0;
        Vector3 from = home, to = home;
        float size = 0, targetSize = 0;
        float Ease(float t) => Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t));
        void Move(Vector3 a, float z, Vector3 b, float w, float progress)
        {
            float u = Ease(progress);
            float zoom = z * Mathf.Pow(w / z, u);
            // Keep the subject in frame as its apparent scale changes.
            float f = Mathf.Abs(z-w) < .001f ? u : (zoom-z)/(w-z);
            camera.SnapTo(Vector3.Lerp(a, b, f), zoom);
        }
        void Click(string button)
        {
            var b = UnityEngine.Object.FindObjectsByType<KButton>(FindObjectsSortMode.None)
                .Single(k => k.name == button && k.isInteractable && k.gameObject.activeInHierarchy);
            b.SignalClick(KKeyCode.Mouse0);
        }
        void Cue(float seconds, string label)
        {
            cues.Add($"{seconds:F3} {label} world={ClusterManager.Instance.activeWorldId} sim={GameClock.Instance.GetTime():F2}");
            phase++;
        }
        var begin = home + new Vector3(-4f, -1f);
        try
        {
            clock.SetSpeed(0);
            if (KScreenManager.Instance != null &&
                Traverse.Create(KScreenManager.Instance).Field("screenStack").GetValue<List<KScreen>>()
                    .Any(s => s != null && s.IsScreenActive() && s.IsModal()))
                throw new InvalidOperationException("Dismiss dialogs before filming");
            for (int i = 0; i < pauseDepth; i++) clock.Unpause(false);
            float simStart = GameClock.Instance.GetTime();
            float deadline = Time.realtimeSinceStartup + 8f;
            while (GameClock.Instance.GetTime() <= simStart && Time.realtimeSinceStartup < deadline)
                yield return null;
            if (GameClock.Instance.GetTime() <= simStart)
                throw new InvalidOperationException("The simulation did not advance before the shot");
            camera.SnapTo(begin, 7f);
            yield return new WaitForEndOfFrame();
            yield return new WaitForEndOfFrame();
            void Direct(float t)
            {
                if (phase == 0) Cue(t, "colony");
                if (t < 3.6f)
                    Move(begin, 7f, home, 13.5f, t / 3.6f);
                if (phase == 1 && t >= 3.6f)
                {
                    ManagementMenu.Instance.ToggleClusterMap();
                    Cue(t, "open");
                }
                if (phase >= 2 && phase <= 5 && t < 10.8f)
                {
                    float u = Ease((t-3.6f)/5.8f);
                    float z = Mathf.Lerp(99f, 50f, u);
                    zoomNow(map) = zoomTarget(map) = z;
                    scroll.content.localScale = new Vector3(z,z,1);
                    scroll.velocity = Vector2.zero;
                    scroll.normalizedPosition = Vector2.Lerp(new Vector2(.48f,.53f),new Vector2(.50f,.50f),u);
                }
                if (phase == 2 && t >= 5.55f)
                {
                    Call("RevealStarMapRuntime", "TriggerStarmapHotkeyAction");
                    Cue(t, "reveal");
                }
                if (phase == 3 && t >= 8.75f)
                {
                    Call("RevealStarMapRuntime", "TriggerStarmapHotkeyAction");
                    Cue(t, "restore");
                }
                if (phase == 4 && t >= 10.15f)
                {
                    Call("RevealStarMapRuntime", "TriggerStarmapHotkeyAction");
                    Cue(t, "reveal-again");
                }
                if (phase == 5 && t >= 10.8f)
                {
                    map.SetTargetFocusPosition(world.Location, 0f);
                    Cue(t, "focus");
                }
                if (phase == 6 && t >= 13.4f)
                {
                    map.SelectEntity(world);
                    Cue(t, "select");
                }
                if (phase == 7 && t >= 15f)
                {
                    Click("RevealStarMapWorldButton");
                    from = camera.transform.position;
                    size = camera.OrthographicSize;
                    Cue(t, "preview");
                }
                if (phase == 8)
                    Move(from, size, from + new Vector3(2f,-10f), 33f, (t-15f)/4.1f);
                if (phase == 8 && t >= 19.25f)
                {
                    Click("RevealNext");
                    from = camera.transform.position;
                    size = camera.OrthographicSize;
                    Cue(t, "next");
                }
                if (phase == 9)
                    Move(from, size, from + new Vector3(-4f,3f), 26f, (t-19.25f)/3.4f);
                if (phase == 9 && t >= 22.7f)
                {
                    from = camera.transform.position;
                    size = camera.OrthographicSize;
                    Call("RevealSessionCoordinator", "ToggleCanvas");
                    to = camera.transform.position;
                    targetSize = camera.OrthographicSize;
                    Cue(t, "canvas");
                }
                if (phase == 10)
                    Move(from, size, to, targetSize, (t-22.7f)/3.85f);
                if (phase == 10 && t >= 28.1f) Cue(t, "homeward");
                if (phase == 11)
                    Move(to, targetSize, home, 13.5f, (t-28.1f)/4.65f);
                if (phase == 11 && t >= 32.8f)
                {
                    Click("RevealReturn");
                    Cue(t, "return");
                }
                if (phase == 12)
                    Move(home,13.5f,home + new Vector3(1f,-1f),9f,(t-32.8f)/2.2f);
            }
            // Unity's movie clock keeps camera motion uniform even on frames
            // that take longer to render as the full canvas comes into view.
            Time.captureDeltaTime = 1f / TourRate;
            yield return Record(name, 35.1f, Direct);
            if (phase != 12) throw new InvalidOperationException("Incomplete camera tour");
            File.WriteAllLines(Path.Combine(Root, "footage", name, "cues.txt"), cues);
        }
        finally
        {
            Time.captureDeltaTime = priorStep;
            int depth = Traverse.Create(clock).Field("pauseCount").GetValue<int>();
            for (int i = depth; i < pauseDepth; i++) clock.Pause(false);
            clock.SetSpeed(speed);
        }
    }

    private const int TourRate = 30;

    private static IEnumerator Record(string name, float seconds, System.Action<float> direct = null)
    {
        // Stay on the GPU: copy the back buffer, scale it to 1080p, read it back asynchronously and
        // encode on a worker, so recording does not slow the game it records.
        string folder = Path.Combine(Driver.Root, "footage", Path.GetFileName(name));
        Directory.CreateDirectory(folder);
        var times = new System.Collections.Concurrent.ConcurrentDictionary<int, float>();
        var jobs = new System.Collections.Concurrent.ConcurrentBag<System.Threading.Tasks.Task>();
        // The back buffer can be larger than Screen.width on Retina displays: size the copy from one real capture.
        yield return new WaitForEndOfFrame();
        Texture2D probe = ScreenCapture.CaptureScreenshotAsTexture();
        var screen = new RenderTexture(probe.width, probe.height, 0, RenderTextureFormat.ARGB32);
        UnityEngine.Object.Destroy(probe);
        // CaptureScreenshotIntoRenderTexture keeps the API's native row order; flip it upright where UVs start at the top.
        Vector2 scale = SystemInfo.graphicsUVStartsAtTop ? new Vector2(1f, -1f) : Vector2.one;
        Vector2 offset = SystemInfo.graphicsUVStartsAtTop ? new Vector2(0f, 1f) : Vector2.zero;
        var small = new RenderTexture(1920, 1080, 0, RenderTextureFormat.ARGB32);
        float start = Time.unscaledTime;
        int index = 0, pending = 0;
        int frameCount = Mathf.RoundToInt(TourRate * seconds);
        while (direct == null ? Time.unscaledTime - start < seconds : index < frameCount)
        {
            yield return new WaitForEndOfFrame();
            if (pending > 6)
            {
                if (direct != null) throw new InvalidOperationException("GPU readback fell behind the camera tour");
                continue;
            }
            float elapsed = direct == null ? Time.unscaledTime - start : index / (float)TourRate;
            direct?.Invoke(elapsed);
            ScreenCapture.CaptureScreenshotIntoRenderTexture(screen);
            Graphics.Blit(screen, small, scale, offset);
            int n = index++;
            times[n] = elapsed;
            pending++;
            UnityEngine.Rendering.AsyncGPUReadback.Request(small, 0, TextureFormat.RGBA32, request =>
            {
                pending--;
                if (request.hasError) return;
                byte[] raw = request.GetData<byte>().ToArray();
                string path = Path.Combine(folder, $"{n:00000}.jpg");
                jobs.Add(System.Threading.Tasks.Task.Run(() => File.WriteAllBytes(path,
                    ImageConversion.EncodeArrayToJPG(raw, UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_UNorm, 1920, 1080, 0, 92))));
            });
        }
        while (pending > 0) yield return null;
        System.Threading.Tasks.Task.WaitAll(jobs.ToArray());
        File.WriteAllLines(Path.Combine(folder, "times.txt"), Enumerable.Range(0, index).Select(k => times.TryGetValue(k, out float v) ? $"{v:F4}" : "nan"));
        screen.Release();
        small.Release();
    }

    private static string Hex(Color color) => "#" + ColorUtility.ToHtmlStringRGB(color);

    private static object DumpWorlds()
    {
        var zones = World.Instance.zoneRenderData;
        var worlds = new List<object>();
        foreach (WorldContainer w in ClusterManager.Instance.WorldContainers)
        {
            if (w.IsModuleInterior) continue;
            Vector2I o = w.WorldOffset, s = w.WorldSize;
            var bytes = new byte[s.x * s.y * 4];
            for (int y = 0; y < s.y; y++)
                for (int x = 0; x < s.x; x++)
                {
                    int cell = Grid.XYToCell(o.x + x, o.y + y), i = (y * s.x + x) * 4;
                    ushort e = Grid.ElementIdx[cell];
                    bytes[i] = (byte)(e & 255);
                    bytes[i + 1] = (byte)(e >> 8);
                    bytes[i + 2] = (byte)zones.GetSubWorldZoneType(cell);
                    bytes[i + 3] = Grid.Visible[cell];
                }
            File.WriteAllBytes(Path.Combine(Driver.Root, $"dump-{w.id}.bin"), bytes);
            AxialI at = w.GetComponent<ClusterGridEntity>().Location;
            worlds.Add(new { id = w.id, name = w.GetProperName(), x = o.x, y = o.y, w = s.x, h = s.y, start = w.IsStartWorld,
                q = at.q, r = at.r, description = Strings.Get(w.worldDescription).String,
                traits = w.WorldTraitIds?.Select(t => Strings.Get(ProcGen.SettingsCache.GetCachedWorldTrait(t, false)?.name ?? t).String).ToArray() });
        }
        var geysers = UnityEngine.Object.FindObjectsOfType<Geyser>().Select(g =>
        {
            int cell = Grid.PosToCell(g);
            var c = g.configuration;
            return (object)new { world = Grid.WorldIdx[cell], x = Grid.CellToXY(cell).x, y = Grid.CellToXY(cell).y,
                prefab = g.GetComponent<KPrefabID>().PrefabTag.Name, name = g.GetProperName(), element = c.geyserType.element.ToString(),
                temperature = c.GetTemperature(), average = c.GetAverageEmission(), emitRate = c.GetEmitRate(),
                onDuration = c.GetOnDuration(), iteration = c.GetIterationLength(), yearOn = c.GetYearOnDuration(), year = c.GetYearLength() };
        }).ToList();
        var marks = new System.Text.RegularExpressions.Regex("Telepad|POI|Gravitas|Warp|Teleporter|OilWell|Headquarters|HeatSink|Artifact|Lonely|Cryo|Vending|Satellite");
        var landmarks = UnityEngine.Object.FindObjectsOfType<KPrefabID>().Where(p => marks.IsMatch(p.PrefabTag.Name)).Select(p =>
        {
            int cell = Grid.PosToCell(p);
            return (object)new { world = Grid.IsValidCell(cell) ? Grid.WorldIdx[cell] : -1, x = Grid.CellToXY(cell).x, y = Grid.CellToXY(cell).y,
                prefab = p.PrefabTag.Name, name = p.GetProperName() };
        }).ToList();
        // Unexplored areas keep their worldgen spawns (geysers, POIs) pending until revealed.
        var pending = ((IEnumerable)AccessTools.Field(typeof(WorldGenSpawner), "spawnables").GetValue(UnityEngine.Object.FindObjectOfType<WorldGenSpawner>()))
            .Cast<object>().Select(o => (TemplateClasses.Prefab)AccessTools.Property(o.GetType(), "spawnInfo").GetValue(o))
            .Where(p => marks.IsMatch(p.id) || p.id.StartsWith("Geyser") || p.id.Contains("Vent") || p.id.Contains("Volcano"))
            .Select(p => (object)new { world = Grid.IsValidCell(Grid.XYToCell(p.location_x, p.location_y)) ? Grid.WorldIdx[Grid.XYToCell(p.location_x, p.location_y)] : -1,
                x = p.location_x, y = p.location_y, prefab = p.id }).ToList();
        var elements = ElementLoader.elements.Select((e, i) => (object)new { i, id = e.id.ToString(), name = e.name,
            state = e.IsSolid ? "solid" : e.IsLiquid ? "liquid" : e.IsGas ? "gas" : "vacuum",
            ui = e.substance != null ? Hex(e.substance.uiColour) : "#000000", colour = e.substance != null ? Hex(e.substance.colour) : "#000000" }).ToList();
        var meta = new { seed = CustomGameSettings.Instance.GetSettingsCoordinate(), cycle = GameClock.Instance.GetCycle() + 1,
            colony = SaveGame.Instance.BaseName, worlds, geysers, landmarks, pending, elements,
            zoneColours = zones.zoneColours.Select(c => Hex(c)).ToList(), zoneNames = Enum.GetNames(typeof(ProcGen.SubWorld.ZoneType)) };
        File.WriteAllText(Path.Combine(Driver.Root, "dump.json"), JsonConvert.SerializeObject(meta, Formatting.Indented));
        return new { worlds = worlds.Count, geysers = geysers.Count, landmarks = landmarks.Count, pending = pending.Count };
    }

    private static object Snapshot()
    {
        if (Game.Instance == null || SaveGame.Instance == null || Game.Instance.IsLoading()) return new { loading = true };
        var fog = SaveGame.Instance.GetSMI<ClusterFogOfWarManager.Instance>();
        if (fog == null || ClusterGrid.Instance == null || CameraController.Instance == null || GameClock.Instance == null)
            return new { loading = true };
        var points = RevealPoints(fog);
        var camera = CameraController.Instance;
        var modeType = typeof(RevealStarMapSettings).Assembly.GetType("RevealStarMap.Runtime.RevealSessionCoordinator");
        var all = ClusterGrid.Instance.cellContents.Keys;
        return new
        {
            save = SaveLoader.GetActiveSaveFilePath(),
            cycle = GameClock.Instance.GetCycle(), simTimeSeconds = GameClock.Instance.GetTime(),
            version = typeof(RevealStarMapSettings).Assembly.GetName().Version.ToString(),
            mapOpen = ClusterMapScreen.Instance != null && ClusterMapScreen.Instance.IsScreenActive(),
            gridWidth = Grid.WidthInCells, gridHeight = Grid.HeightInCells,
            mode = AccessTools.Property(modeType, "ActiveMode").GetValue(null, null).ToString(),
            analyzed = all.Count(c => ClusterGrid.Instance.IsCellVisible(c)), cells = all.Count,
            fog = string.Join(";", points.OrderBy(p => p.Key.r).ThenBy(p => p.Key.q).Select(p => p.Key.r + "," + p.Key.q + ":" + p.Value)),
            revealPoints = points.OrderBy(p => p.Key.r).ThenBy(p => p.Key.q)
                .Select(p => new { r = p.Key.r, q = p.Key.q, points = p.Value }).ToArray(),
            visible = Hash(Grid.Visible), spawnable = Hash(Grid.Spawnable),
            debug = Game.Instance.debugWasUsed, sandbox = SaveGame.Instance.sandboxEnabled,
            camera = new { position = camera.transform.position.ToString(), zoom = camera.OrthographicSize,
                targetZoom = camera.targetOrthographicSize, free = camera.FreeCameraEnabled, fx = camera.ignoreClusterFX,
                fading = camera.activeFadeRoutine != null, inputDisabled = camera.DisableUserCameraControl,
                focused = Application.isFocused, hotkeysReady = Call("RevealInput", "CanProcessHotkeys"),
                maxZoom = AccessTools.Field(typeof(CameraController), "maxOrthographicSize").GetValue(camera) },
            worlds = ClusterManager.Instance.WorldContainers.Select(w => new { w.id, w.worldName, w.IsDiscovered, w.IsDupeVisited,
                w.IsRoverVisted, offset = w.WorldOffset.ToString(), size = w.WorldSize.ToString() }).ToArray(),
            activeWorld = ClusterManager.Instance.activeWorldId,
            previewWorld = AccessTools.Property(modeType, "ActiveWorldId").GetValue(null, null),
            savedViews = SavedViews(),
            rockets = Components.Clustercrafts.Select(RocketSnapshot).ToArray()
        };
    }

    // UserNavigation's per-world camera, restored when the player returns to that world.
    private static object SavedViews()
    {
        var navigation = SaveGame.Instance.GetComponent<UserNavigation>();
        var views = navigation == null ? null :
            AccessTools.Field(typeof(UserNavigation), "worldCameraPositions").GetValue(navigation) as IDictionary;
        if (views == null) return null;
        var result = new List<object>();
        foreach (DictionaryEntry entry in views)
            result.Add(new { world = entry.Key, zoom = Traverse.Create(entry.Value).Field("orthoSize").GetValue<float>() });
        return result;
    }

    private static object RocketSnapshot(Clustercraft rocket)
    {
        var selector = rocket.GetComponent<RocketClusterDestinationSelector>();
        var traveler = rocket.GetComponent<ClusterTraveler>();
        var path = traveler?.CurrentPath;
        var pad = rocket.ModuleInterface.CurrentPad;
        return new { rocket.Name, r = rocket.Location.r, q = rocket.Location.q,
            targetR = rocket.Destination.r, targetQ = rocket.Destination.q, status = rocket.Status.ToString(),
            traveling = rocket.IsFlightInProgress(), range = rocket.GetRangeInTiles(), speed = rocket.Speed,
            id = rocket.GetInstanceID(), launchRequested = rocket.LaunchRequested,
            atDestination = selector == null ? (bool?)null : selector.IsAtDestination(),
            destinationWorld = selector?.GetDestinationWorld(), padWorld = pad == null ? (int?)null : pad.GetMyWorldId(),
            repeat = selector == null ? (bool?)null : selector.Repeat,
            pathAvailable = path != null, remainingNodes = path?.Count,
            moveProgress = traveler?.GetMoveProgress(), etaSeconds = traveler?.TravelETA() };
    }

    private static string Hash(byte[] bytes)
    {
        using (var sha = System.Security.Cryptography.SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
    }
}
