using System.Reflection;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using RevealStarMap;

string gamePath = args[0];
string repo = args.Length > 1 ? args[1] : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../.."));
AssemblyLoadContext.Default.Resolving += (_, name) =>
{
    string path = Path.Combine(gamePath, name.Name + ".dll");
    return File.Exists(path) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(path) : null;
};

int checks = 0;
void Check(bool value, string message)
{
    if (!value) throw new Exception(message);
    checks++;
    Console.WriteLine("PASS " + message);
}

var mod = typeof(RevealStarMapSettings).Assembly;
string version = Regex.Match(File.ReadAllText(Path.Combine(repo, "mod_info.yaml")), @"(?m)^version: (\S+)").Groups[1].Value;
Check(mod.GetName().Version!.ToString() == version, "Assembly identity matches the released package version");
// Merged PLib brings its own string catalogs; these are the mod's.
Check(mod.GetManifestResourceNames().Where(s => s.StartsWith("RevealStarMap.")).OrderBy(s => s).SequenceEqual(
    new[] { "RevealStarMap.en.json", "RevealStarMap.zh-CN.json", "RevealStarMap.zh-TW.json" }),
    "All three shipped languages are embedded for resilient offline fallback");
Check(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(repo, "vendor/PLib.dll")))).ToLowerInvariant() ==
    "b0144f909e00044ebd3b5880676ceb3aba756d579ea3a63aebd7a34b0777fda6",
    "Build uses the reviewed PLib binary");
string shippedText = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(
    Path.Combine(repo, "dist", "liyux.RevealStarMap", "RevealStarMap.dll")));
Check(!shippedText.Contains(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) &&
    !shippedText.Contains("ILRepack-"), "Shipped assembly embeds no local path");
var mergedOptions = mod.GetType("PeterHan.PLib.Options.POptions");
Check(mergedOptions != null && !mergedOptions.IsPublic && mod.GetReferencedAssemblies().All(a => a.Name != "PLib"),
    "PLib is merged and internal, so another mod's PLib cannot replace it");
using (var archive = ZipFile.OpenRead(Path.Combine(repo, "dist", "RevealStarMap-" + version + ".zip")))
{
    string package = Path.Combine(repo, "dist", "liyux.RevealStarMap");
    string[] contents = Directory.GetFiles(package, "*", SearchOption.AllDirectories)
        .Select(p => "liyux.RevealStarMap/" + Path.GetRelativePath(package, p).Replace('\\', '/')).OrderBy(p => p).ToArray();
    var entries = archive.Entries.OrderBy(e => e.FullName).ToArray();
    Check(entries.Select(e => e.FullName).SequenceEqual(contents) && entries.All(e =>
    {
        using var stream = e.Open();
        return SHA256.HashData(stream).SequenceEqual(SHA256.HashData(File.ReadAllBytes(Path.Combine(repo, "dist", e.FullName))));
    }), "Release archive has exactly the packaged files and matching bytes");
    Check(contents.Contains("liyux.RevealStarMap/PLib.LICENSE.txt") && !contents.Contains("liyux.RevealStarMap/PLib.dll") &&
        contents.All(p => !p.Contains("LiveProbe") && !p.Contains("Assembly-CSharp") && !p.Contains("System.Security")),
        "Package includes the PLib license and no separate PLib, game assemblies or test drivers");
}

// ONI's Steam installer requires a ZIP file, with mod.yaml at its root.
using (var archive = ZipFile.OpenRead(Path.Combine(repo, "dist", "RevealStarMap-" + version + "-workshop.zip")))
{
    string package = Path.Combine(repo, "dist", "liyux.RevealStarMap");
    var entries = archive.Entries.ToArray();
    Check(entries.All(e => !e.FullName.EndsWith('/') && !e.FullName.EndsWith('\\')),
        "Workshop ZIP contains only files: ONI calls File.Create even for directory records");
    Check(archive.GetEntry("mod.yaml") != null && archive.GetEntry("mod_info.yaml") != null &&
        archive.GetEntry("RevealStarMap.dll") != null,
        "Workshop payload exposes the files required by ONI at the ZIP root");
    var expected = Directory.GetFiles(package, "*", SearchOption.AllDirectories)
        .Select(p => Path.GetRelativePath(package, p).Replace('\\', '/')).OrderBy(p => p);
    Check(entries.Select(e => e.FullName).OrderBy(p => p).SequenceEqual(expected) && entries.All(e =>
    {
        using var stream = e.Open();
        return SHA256.HashData(stream).SequenceEqual(SHA256.HashData(File.ReadAllBytes(Path.Combine(package, e.FullName))));
    }), "Legacy Workshop ZIP contains exactly the qualified package bytes");
}

// Exercise the installed game's real copier. The ZipFile constructor needs a Unity
// process for streamingAssetsPath, but TryCopyTo only needs the Ionic.Zip reader.
System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
void VerifyGameContract(string managed)
{
    var context = new AssemblyLoadContext("ONI " + managed, isCollectible: true);
    context.Resolving += (ctx, name) =>
    {
        string path = Path.Combine(managed, name.Name + ".dll");
        return File.Exists(path) ? ctx.LoadFromAssemblyPath(path) : null;
    };
    var game = context.LoadFromAssemblyPath(Path.Combine(managed, "Assembly-CSharp.dll"));
    context.LoadFromAssemblyPath(Path.Combine(managed, "Assembly-CSharp-firstpass.dll"));
    var ionic = context.LoadFromAssemblyPath(Path.Combine(managed, "Ionic.Zip.dll")).GetType("Ionic.Zip.ZipFile", true)!;
    var package = context.LoadFromAssemblyPath(Path.Combine(repo, "dist", "liyux.RevealStarMap", "RevealStarMap.dll"));
    var patch = package.GetType("RevealStarMap.Patches.PropertyTextures_FogOfWar_Patch", true)!;
    var writer = patch.GetMethod("ResolveWriter", BindingFlags.NonPublic | BindingFlags.Static)!
        .Invoke(null, new object[] { game.GetType("PropertyTextures", true)! });
    var update = game.GetType("LaunchInitializer", true)!.GetMethod("UpdateNumber")!.Invoke(null, null);
    Check(writer is MethodInfo || writer is FieldInfo, $"U{update}: terrain writer resolves to {((MemberInfo?)writer)?.MemberType}");
    var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    Type GameType(string name) => game.GetType(name, throwOnError: true)!;
    bool HasField(string owner, string fieldName, Type fieldType) =>
        GameType(owner).GetField(fieldName, flags)?.FieldType == fieldType;
    Check(GameType("LightBufferCompositor").GetField("material", flags)?.FieldType.FullName == "UnityEngine.Material" &&
        GameType("LightBufferCompositor").GetMethod("OnRenderImage", flags)?.GetParameters() is {Length:2} fx &&
        fx.All(p => p.ParameterType.FullName == "UnityEngine.RenderTexture"),
        $"U{update}: light compositor accepts a scoped warning texture override");
    Check(HasField("CameraController", "maxOrthographicSize", typeof(float)) &&
        GameType("CameraController").GetMethod("ConstrainToWorld", flags, null, Type.EmptyTypes, null) != null &&
        GameType("ClusterManager").GetMethod("SetActiveWorld", new[] { typeof(int) }) != null &&
        GameType("UserNavigation").GetField("worldCameraPositions", flags)?.FieldType.GetGenericArguments() is {Length:2} nav &&
        nav[1].GetField("orthoSize")?.FieldType == typeof(float) && nav[1].GetField("pos") != null,
        $"U{update}: camera bounds and per-world navigation use supported contracts");
    var zone = GameType("SubworldZoneRenderData").GetMethod("OnActiveWorldChanged", Type.EmptyTypes);
    var material = package.GetType("RevealStarMap.Patches.CanvasZonePreview", true)!
        .GetMethod("ResolveMassWriter", flags)!.Invoke(null, new object[]{GameType("PropertyTextures")}) as MethodInfo;
    var checkCell = GameType("Grid").GetMethod("IsActiveWorld", new[]{typeof(int)});
    foreach (var painter in new[] {zone, material})
    {
        var bodyBytes = painter?.GetMethodBody()?.GetILAsByteArray() ?? Array.Empty<byte>();
        Check(checkCell != null && Enumerable.Range(0, Math.Max(0, bodyBytes.Length - 4)).Count(i =>
            bodyBytes[i] == System.Reflection.Emit.OpCodes.Call.Value &&
            BitConverter.ToInt32(bodyBytes, i+1) == checkCell.MetadataToken) == 1,
            $"U{update}: {painter?.Name} has exactly one local active-world predicate");
    }
    Check(HasField("ClusterGridWorldSideScreen", "targetEntity", GameType("AsteroidGridEntity")) &&
        GameType("ClusterMapScreen").GetMethod("UpdateVis", flags, null, new[] { typeof(bool) }, null) != null &&
        GameType("ClusterMapSelectTool").GetMethod("UpdateHoveredSelectables", flags) != null &&
        GameType("ClusterMapHex").GetMethod("TryGoTo", flags) != null,
        $"U{update}: asteroid details, selection and UI visibility scopes are available");
    if (writer is FieldInfo field)
    {
        // Supply a recording delegate with the game's actual private signature.
        var previous = (Delegate)field.GetValue(null)!;
        var parameters = field.FieldType.GetMethod("Invoke")!.GetParameters()
            .Select(p => System.Linq.Expressions.Expression.Parameter(p.ParameterType)).ToArray();
        int calls = 0;
        System.Action<int, int, int, int> record = (x0, y0, x1, y1) =>
        {
            if ((x0, y0, x1, y1) == (1, 2, 3, 4)) calls++;
        };
        var body = System.Linq.Expressions.Expression.Invoke(System.Linq.Expressions.Expression.Constant(record), parameters.Skip(1));
        var callback = System.Linq.Expressions.Expression.Lambda(field.FieldType, body, parameters).Compile();
        patch.GetMethod("WrapWriter", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, new object[] { field, Delegate.Combine(callback, callback) });
        ((Delegate)field.GetValue(null)!).DynamicInvoke(null, 1, 2, 3, 4);
        Check(calls == 2, $"U{update}: inactive preview forwards both existing fog callbacks and their bounds exactly once");
        field.SetValue(null, previous);
    }
    string zip = Path.Combine(repo, "dist", $"RevealStarMap-{version}-workshop.zip");
    var source = game.GetType("KMod.ZipFile", true)!;
    object boxed = Activator.CreateInstance(source)!;
    using var reader = (IDisposable)ionic.GetMethod("Read", new[] { typeof(string) })!.Invoke(null, new object[] { zip })!;
    source.GetField("zipfile", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(boxed, reader);
    string install = Directory.CreateTempSubdirectory("oni-install-").FullName;
    try
    {
        bool copied = (bool)source.GetMethod("TryCopyTo")!.Invoke(boxed, new object?[] { install, null })!;
        string folder = Path.Combine(repo, "dist", "liyux.RevealStarMap");
        Check(copied && Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).All(path =>
            File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(Path.Combine(install, Path.GetRelativePath(folder, path))))),
            $"U{update}: KMod.ZipFile.TryCopyTo installs every packaged file byte-for-byte");
    }
    finally { Directory.Delete(install, true); context.Unload(); }
}
VerifyGameContract(gamePath);
string? otherGame = Environment.GetEnvironmentVariable("ONI_COMPAT_MANAGED_PATH");
if (!string.IsNullOrEmpty(otherGame)) VerifyGameContract(Path.GetFullPath(otherGame));

// Legacy serialized lists store Q then R; AxialI's constructor takes R then Q.
var stateType = mod.GetType("RevealStarMap.State.RevealSnapshotState", true)!;
var legacyState = RuntimeHelpers.GetUninitializedObject(stateType);
void StateField(string name, object? value) => stateType.GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(legacyState, value);
bool StateFlag(string name) => (bool)stateType.GetProperty(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(legacyState)!;
StateField("hasSnapshot", true);
StateField("snapshotQs", new List<int> { 7, -4 });
StateField("snapshotRs", new List<int> { -2, 9 });
StateField("snapshotPoints", new List<float> { 25, 140 });
var legacyMap = (Dictionary<AxialI, float>)stateType.GetMethod("RestoreSnapshot", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(legacyState, null)!;
Check(StateFlag("HasSnapshot") && legacyMap[new AxialI(-2, 7)] == 25f && legacyMap[new AxialI(9, -4)] == 140f,
    "Legacy asymmetric exploration coordinates restore with R/Q in the native order");
StateField("snapshotRs", null);
Check(!StateFlag("HasSnapshot"), "Incomplete legacy exploration snapshots are rejected safely");
StateField("hasGridSnapshot", true);
StateField("gridSnapshotWidth", 65536);
StateField("gridSnapshotHeight", 65536);
StateField("gridVisibleSnapshot", Array.Empty<byte>());
StateField("gridSpawnableSnapshot", Array.Empty<byte>());
Check(!StateFlag("HasGridSnapshot"), "Legacy canvas dimensions cannot overflow into an accepted empty snapshot");
object?[] returnArgs = { null, null, null };
bool ReturnView() => (bool)stateType.GetMethod("TryGetReturnView", BindingFlags.NonPublic | BindingFlags.Instance)!
    .Invoke(legacyState, returnArgs)!;
Check(!ReturnView(), "A save predating camera bookmarks cannot fabricate a view in world zero");
StateField("returnWorld", 4);
StateField("returnZoom", 15f);
StateField("returnX", float.NaN);
Check(!ReturnView(), "A non-finite camera bookmark is ignored on load");
StateField("returnX", 140f);
Check(ReturnView() && (int)returnArgs[0]! == 4 && (float)returnArgs[2]! == 15f,
    "A valid preview bookmark retains the original world and displayed zoom");

var survey = mod.GetType("RevealStarMap.Runtime.StarMapSurvey", true)!;
var prepare = survey.GetMethod("Prepare", BindingFlags.NonPublic | BindingFlags.Static)!;
(Dictionary<AxialI, float> Map, int Changed) Prepare(Dictionary<AxialI, float> map,
    IEnumerable<AxialI> cells, float points = 100f)
{
    object?[] callArgs = { map, cells, points, null };
    var output = (Dictionary<AxialI, float>)prepare.Invoke(null, callArgs)!;
    return (output, (int)callArgs[3]!);
}

var hidden = new AxialI(0, 1);
var partial = new AxialI(1, 0);
var complete = new AxialI(2, -1);
var beyondOldDebugRadius = new AxialI(140, -10);
var unrelated = new AxialI(-1000, 400);
var cells = new[] { hidden, partial, complete, beyondOldDebugRadius, partial };
var original = new Dictionary<AxialI, float> { [partial] = 25f, [complete] = 140f, [unrelated] = 9f };
var planned = Prepare(original, cells);
Check(original.Count == 3 && original[partial] == 25f && !original.ContainsKey(hidden),
    "Preparing a proposed survey leaves the original fog dictionary untouched");
Check(planned.Changed == 3 && cells.All(c => planned.Map[c] >= 100f),
    "Hidden and partial cells become analyzed, including cells beyond radius 100");
Check(planned.Map[complete] == 140f && planned.Map[unrelated] == 9f,
    "Already earned points and unrelated entries are preserved");
Check(Prepare(planned.Map, cells).Changed == 0, "Repeating a survey is idempotent");
var addedLater = new AxialI(150, -9);
var afterGrowth = Prepare(planned.Map, cells.Append(addedLater));
Check(afterGrowth.Changed == 1 && afterGrowth.Map[addedLater] == 100f,
    "Later cluster growth is surveyed only by a subsequent explicit operation");
original[partial] = 250f;
Check(Prepare(original, cells).Map[partial] == 250f,
    "A new survey preserves research earned since the earlier preparation");
Check(Prepare(original, Array.Empty<AxialI>()).Changed == 0, "Empty clusters leave fog unchanged");
try
{
    Prepare(original, cells, float.NaN);
    throw new Exception("Invalid threshold accepted");
}
catch (TargetInvocationException e) when (e.InnerException is ArgumentOutOfRangeException)
{
    Check(true, "Invalid game tuning fails before any live state mutation");
}

var reloaded = JsonConvert.DeserializeObject<List<SurveyCell>>(JsonConvert.SerializeObject(
    planned.Map.Select(p => new SurveyCell(p.Key.r, p.Key.q, p.Value))))!;
Check(reloaded.All(p => planned.Map[new AxialI(p.R, p.Q)] == p.Points),
    "Surveyed points survive a serialization round trip without a mod-only visibility flag");
var defaults = JsonConvert.DeserializeObject<RevealStarMapSettings>("{\"Modifier\":1,\"FunctionKey\":7}")!;
Check(defaults.StarMapAction == StarMapAction.TemporaryPreview && defaults.FunctionKey == RevealFunctionKey.F7,
    "Existing configs default to reversible preview and preserve bindings");
var configured = new RevealStarMapSettings { StarMapAction = StarMapAction.PermanentSurvey };
var saved = JsonConvert.DeserializeObject<RevealStarMapSettings>(JsonConvert.SerializeObject(configured))!;
Check(saved.StarMapAction == StarMapAction.PermanentSurvey, "Survey preference persists through settings JSON");
var normalize = typeof(RevealStarMapSettings).GetMethod("Normalize", BindingFlags.NonPublic | BindingFlags.Instance)!;
saved.StarMapAction = (StarMapAction)99;
saved.Modifier = (RevealModifier)99;
saved.FunctionKey = (RevealFunctionKey)99;
normalize.Invoke(saved, null);
Check(saved.StarMapAction == StarMapAction.TemporaryPreview && saved.Modifier == RevealModifier.Shift &&
    saved.FunctionKey == RevealFunctionKey.F7, "Unknown enum values fall back to safe preview bindings");

// Exercise the shipped dynamic entry's write-back, which caused the earlier string-to-enum crash.
var entryType = mod.GetType("RevealStarMap.Options.StarMapActionOptionsEntry", true)!;
var actionEntry = Activator.CreateInstance(entryType, "StarMapAction")!;
entryType.GetProperty("Value")!.SetValue(actionEntry, "PermanentSurvey");
entryType.GetMethod("WriteTo")!.Invoke(actionEntry, new object[] { saved });
Check(saved.StarMapAction == StarMapAction.PermanentSurvey,
    "Real PLib OptionsEntry.WriteTo saves the survey enum without a string conversion crash");
var modifierType = mod.GetType("RevealStarMap.Options.RevealModifierOptionsEntry", true)!;
var modifierEntry = Activator.CreateInstance(modifierType, "Modifier")!;
modifierType.GetProperty("Value")!.SetValue(modifierEntry, "Command");
Check(modifierType.GetProperty("Value")!.GetValue(modifierEntry) is RevealModifier.Command,
    "Dropdown converts legacy strings to an actual enum before saving");
var functionType = mod.GetType("RevealStarMap.Options.RevealFunctionKeyOptionsEntry", true)!;
var functionEntry = Activator.CreateInstance(functionType, "CanvasFunctionKey")!;
functionType.GetProperty("Value")!.SetValue(functionEntry, "12");
Check(functionType.GetProperty("Value")!.GetValue(functionEntry) is RevealFunctionKey.F12,
    "Dropdown accepts persisted numeric function keys");
configured.OnOptionsChanged();
var manager = mod.GetType("RevealStarMap.RevealStarMapSettingsManager", true)!;
var activeSettings = (RevealStarMapSettings)manager.GetProperty("Current", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
Check(activeSettings.StarMapAction == StarMapAction.PermanentSurvey,
    "Saving options updates the active session immediately without loading a save or revealing cells");

var legacyMuted = JsonConvert.DeserializeObject<RevealStarMapSettings>("{\"ShowNotification\":false}")!;
Check(legacyMuted.Feedback == ActionFeedback.Off, "Old notification opt-out is preserved");
var explicitFeedback = JsonConvert.DeserializeObject<RevealStarMapSettings>("{\"Feedback\":1,\"ShowNotification\":false}")!;
Check(explicitFeedback.Feedback == ActionFeedback.EveryAction, "Explicit new feedback preference wins regardless of JSON property order");
Check(new RevealStarMapSettings().Feedback == ActionFeedback.Off &&
    new RevealStarMapSettings().StarMapAction == StarMapAction.TemporaryPreview,
    "Default behavior is silent preview for every save");
var oldDraft = JsonConvert.DeserializeObject<RevealStarMapSettings>(
    "{\"Feedback\":0,\"SurveyConfirmation\":1,\"Modifier\":3,\"FunctionKey\":9}")!;
Check(oldDraft.Feedback == ActionFeedback.Off && oldDraft.Modifier == RevealModifier.Alt &&
    oldDraft.FunctionKey == RevealFunctionKey.F9, "Old per-save preferences retire without changing shortcuts");
string globalJson = JsonConvert.SerializeObject(oldDraft);
Check(!globalJson.Contains("SurveyConfirmation") && !globalJson.Contains("ShowNotification"),
    "Settings serialize only the current global preferences");

var upgraded = JsonConvert.DeserializeObject<RevealStarMapSettings>("{\"Modifier\":1,\"FunctionKey\":9}")!;
var apply = manager.GetMethod("Apply", BindingFlags.NonPublic | BindingFlags.Static)!;
var exportConflict = manager.GetProperty("ExportHotkeyConflict", BindingFlags.NonPublic | BindingFlags.Static)!;
var surveyConflict = manager.GetProperty("SurveyHotkeyConflict", BindingFlags.NonPublic | BindingFlags.Static)!;
var permanent = new RevealStarMapSettings { StarMapAction = StarMapAction.PermanentSurvey, FunctionKey = RevealFunctionKey.F9 };
permanent.OnOptionsChanged();
Check((bool)surveyConflict.GetValue(null)!, "A shared export shortcut fails closed for irreversible survey");
permanent.FunctionKey = RevealFunctionKey.F8;
Check((bool)surveyConflict.GetValue(null)!, "A shared canvas shortcut cannot commit permanent survey");
permanent.Modifier = RevealModifier.Command;
Check(!(bool)surveyConflict.GetValue(null)!, "Different modifiers preserve deliberate permanent survey");
var isDebug = mod.GetType("RevealStarMap.Runtime.RevealStarMapController", true)!
    .GetMethod("FrontierKey", BindingFlags.Static | BindingFlags.NonPublic)!;
bool Reserved(RevealModifier modifier, RevealFunctionKey key) => (bool)isDebug.Invoke(null, new object[] { modifier, key })!;
Check(Reserved(RevealModifier.Shift, RevealFunctionKey.F5) && Reserved(RevealModifier.Shift, RevealFunctionKey.F9)
    && !Reserved(RevealModifier.Shift, RevealFunctionKey.F10) && !Reserved(RevealModifier.Command, RevealFunctionKey.F8),
    "Infinite Galaxy debug bindings leave remapped and unrelated shortcuts available");
apply.Invoke(null, new object[] { upgraded });
bool pausedOnClash = (bool)exportConflict.GetValue(null)!;
apply.Invoke(null, new object[] { new RevealStarMapSettings() });
Check(upgraded.ExportModifier == RevealModifier.Shift && upgraded.ExportFunctionKey == RevealFunctionKey.F9 && pausedOnClash &&
    !(bool)exportConflict.GetValue(null)!, "Older configs gain Shift + F9 export, which pauses only when it clashes with an earlier shortcut");
var exportType = mod.GetType("RevealStarMap.Runtime.MapExport", true)!;
int Ppc(int w, int h, int max) => (int)exportType.GetMethod("PixelsPerCell", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, new object[] { w, h, max })!;
Check(Ppc(240, 380, 16384) == 6 && Ppc(64, 96, 16384) == 16 && Ppc(4000, 3000, 8192) == 1 && Ppc(1000, 400, 2048) == 2,
    "Card terrain renders whole cells near a 2400 px long side within the texture limit");
var cardData = mod.GetType("RevealStarMap.Runtime.Cards.CardData", true)!;
var artType = mod.GetType("RevealStarMap.Runtime.Cards.CardArt", true)!;
using (var art = (IDisposable)Activator.CreateInstance(artType, true)!)
{
    var request = artType.GetMethod("Prefab", BindingFlags.NonPublic | BindingFlags.Instance)!;
    var queue = artType.GetField("queue", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(art)!;
    bool Canceled()
    {
        try { request.Invoke(art, new object[] { "Headquarters" }); return false; }
        catch (TargetInvocationException e) when (e.InnerException is OperationCanceledException) { return true; }
    }
    var waiting = Task.Run(Canceled);
    bool queued = SpinWait.SpinUntil(() => { lock (queue) return ((System.Collections.ICollection)queue).Count > 0; }, 5000);
    art.Dispose();
    Check(queued && waiting.Wait(5000) && waiting.Result && Canceled(),
        "Closing an export cancels queued and late sprite requests without another Unity frame");
}
var geyserType = mod.GetType("RevealStarMap.Runtime.Cards.CardGeyser", true)!;
var card = Activator.CreateInstance(cardData, true)!;
const BindingFlags instanceFields = BindingFlags.NonPublic | BindingFlags.Instance;
var geysers = (System.Collections.IList)cardData.GetField("Geysers", instanceFields)!.GetValue(card)!;
var rate = geyserType.GetField("GramsPerSecond", instanceFields)!;
void AddGeyser(float? amount)
{
    var geyser = Activator.CreateInstance(geyserType, true)!;
    geyserType.GetField("Prefab", instanceFields)!.SetValue(geyser, "GeyserGeneric_steam");
    rate.SetValue(geyser, amount);
    geysers.Add(geyser);
}
object Tile() => ((System.Collections.IList)cardData.GetMethod("Tiles", instanceFields)!.Invoke(card, null)!)[0]!;
AddGeyser(100);
AddGeyser(40);
Check((float?)rate.GetValue(Tile()) == 140, "A repeated geyser type shows its combined researched rate");
AddGeyser(null);
Check(rate.GetValue(Tile()) == null, "A partly studied group does not show a misleading total");
uint Hash(string seed, string world) => (uint)cardData.GetMethod("HashOf", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, new object[] { seed, world })!;
uint Identity(string? name, int id) => (uint)cardData.GetMethod("Identity", BindingFlags.NonPublic | BindingFlags.Static)!
    .Invoke(null, new object?[] { "cluster", name, id })!;
Check(Identity("Chillora", 2) == Hash("cluster", "Chillora") && Identity("Chillora", 2) == Identity("Chillora", 12) &&
    Identity(null, 2) != Identity(null, 3), "Generated asteroid identities preserve earlier editions; unnamed worlds are distinct");
var canvasType = mod.GetType("RevealStarMap.Runtime.Cards.CardCanvas", true)!;
var pixels = Enumerable.Range(1, 6).Select(n => new UnityEngine.Color32((byte)n,0,0,255)).ToArray();
var canvas = Activator.CreateInstance(canvasType, BindingFlags.Instance | BindingFlags.NonPublic, null,
    new object[]{2,3,pixels}, null)!;
canvasType.GetMethod("FlipRows", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(canvas, null);
Check(pixels.Select(p => (int)p.r).SequenceEqual(new[]{5,6,3,4,1,2}),
    "A bottom-up GPU readback preserves the center scanline and left-right orientation");
string SetCode(string seed) => (string)cardData.GetMethod("SetCodeOf", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, new object[] { seed })!;
Check(Hash("V-SNDST-C-20261025-0-0-CKZRH4Y1", "Chillora") % 16 == 0 && Hash("V-SNDST-C-20261025-0-0-CKZRH4Y1", "Earthona") % 16 == 6 &&
    SetCode("V-SNDST-C-20261025-0-0-CKZRH4Y1") == "SNDST-C",
    "Card variants follow the seed exactly as the approved reference design draws them");
var fileName = (string)exportType.GetMethod("FileName", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, new object[] {
    "Fe/Colony", "Terra:", 12, new Func<string, bool>(n => n == "Fe Colony - Terra - Cycle 12.png") })!;
Check(fileName == "Fe Colony - Terra - Cycle 12 (2).png", "Export file names are readable, safe and never overwrite an earlier export");
int Sheets(int count) => (int)exportType.GetMethod("SheetCount", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, new object[] { count })!;
string Subject(string label, int page, int total) => (string)exportType.GetMethod("SetSubject", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, new object[] { label, page, total })!;
Check(Sheets(0) == 0 && Sheets(1) == 1 && Sheets(16) == 1 && Sheets(17) == 2 && Sheets(120) == 8 &&
    Subject("All worlds", 0, 1) == "All worlds" && Subject("All worlds", 2, 8) == "All worlds (3-8)",
    "Large clusters paginate into 16-card sheets while ordinary clusters emit a single sheet");
var skippedPatches = new List<string>();
typeof(RevealStarMapMod).GetMethod("PatchTypes", BindingFlags.NonPublic | BindingFlags.Static)!
    .Invoke(null, new object[] { new HarmonyLib.Harmony("reveal.verify.isolation"), new[] { typeof(BrokenPatchFixture) }, skippedPatches });
Check(skippedPatches.Contains(nameof(BrokenPatchFixture)),
    "Per-class Harmony patching isolates a missing native target without aborting mod load");

// Exercise the game's schema migration when the unused per-save booleans disappear.
var oldTemplate = new KSerialization.SerializationTemplate(typeof(LegacyPreferences));
var newTemplate = new KSerialization.SerializationTemplate(typeof(CurrentPreviewState));
using var schemaBytes = new MemoryStream();
using var dataBytes = new MemoryStream();
using (var writer = new BinaryWriter(schemaBytes, System.Text.Encoding.UTF8, true)) oldTemplate.SerializeTemplate(writer);
using (var writer = new BinaryWriter(dataBytes, System.Text.Encoding.UTF8, true))
    oldTemplate.SerializeData(new LegacyPreferences(), writer);
var incoming = new KSerialization.DeserializationTemplate(typeof(CurrentPreviewState).AssemblyQualifiedName!, new FastReader(schemaBytes.ToArray()));
var mapping = new KSerialization.DeserializationMapping(incoming, newTemplate);
var retained = new CurrentPreviewState();
var dataReader = new FastReader(dataBytes.ToArray());
mapping.Deserialize(retained, dataReader);
Check(retained.previewMode == 2 && retained.cameraSafetyVersion == 2 && dataReader.Position == dataBytes.Length,
    "Native KSerialization skips removed preference fields and retains preview state");

var textType = mod.GetType("RevealStarMap.RevealText", true)!;
var resolve = textType.GetMethod("ResolveLanguage", BindingFlags.NonPublic | BindingFlags.Static)!;
string Resolve(UiLanguage preference, string? code) => (string)resolve.Invoke(null, new object?[] { preference, code })!;
Check(Resolve(UiLanguage.Automatic, "zh_Hant_HK") == "zh-TW" &&
    Resolve(UiLanguage.Automatic, "zh-CN") == "zh-CN" && Resolve(UiLanguage.English, "zh") == "en",
    "Chinese locale variants and explicit language override resolve consistently");
Check(Resolve(UiLanguage.Automatic, "../../test") == "en", "Locale names stay inside the translation directory");
Check(Resolve(UiLanguage.Automatic, "zh-Hans-TW") == "zh-CN" &&
    Resolve(UiLanguage.Automatic, "zh-Hant-CN") == "zh-TW",
    "Explicit Chinese script takes precedence over region");
var getText = textType.GetMethod("GetForLanguage", BindingFlags.NonPublic | BindingFlags.Static)!;
string Text(string key, string code) => (string)getText.Invoke(null, new object[] { key, code })!;
var translationDirectory = Path.Combine(AppContext.BaseDirectory, "translations");
var english = JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(Path.Combine(translationDirectory, "en.json")))!;
string Slots(string text) => string.Join(",", Regex.Matches(text, @"\{\d+\}").Select(m => m.Value).OrderBy(s => s));
foreach (string code in new[] { "en", "zh-CN", "zh-TW" })
{
    var catalog = JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(Path.Combine(translationDirectory, code + ".json")))!;
    Check(english.Keys.OrderBy(k => k).SequenceEqual(catalog.Keys.OrderBy(k => k)) &&
        catalog.All(p => !string.IsNullOrWhiteSpace(p.Value) && Slots(p.Value) == Slots(english[p.Key])),
        code + " catalog is complete with matching format placeholders");
    Check(catalog.All(p => Text(p.Key, code) == p.Value), code + " shipped catalog loads with exact text");
}
Check(Text("world.preview", "missing-locale") == english["world.preview"], "Missing translations fall back to embedded English");
var catalogs = (System.Collections.IDictionary)textType.GetField("Catalogs", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
string hiddenTranslations = translationDirectory + "." + Guid.NewGuid().ToString("N");
Directory.Move(translationDirectory, hiddenTranslations);
try
{
    catalogs.Clear();
    Check(Text("world.preview", "zh-CN") == "预览地图" && Text("world.preview", "zh-TW") == "預覽地圖",
        "Chinese remains translated when external catalogs are missing");
}
finally { Directory.Move(hiddenTranslations, translationDirectory); catalogs.Clear(); }
var languageEntryType = mod.GetType("RevealStarMap.Options.LanguageOptionsEntry", true)!;
var languageEntry = Activator.CreateInstance(languageEntryType, "Language")!;
languageEntryType.GetProperty("Value")!.SetValue(languageEntry, "TraditionalChinese");
languageEntryType.GetMethod("WriteTo")!.Invoke(languageEntry, new object[] { defaults });
Check(defaults.Language == UiLanguage.TraditionalChinese, "Language preference uses real enum write-back");
defaults.OnOptionsChanged();
var chineseEntry = Activator.CreateInstance(entryType, "StarMapAction")!;
Check((string)entryType.GetProperty("Title")!.GetValue(chineseEntry)! == "快捷鍵行為",
    "Reopened options use the saved Traditional Chinese language");
var category = textType.GetMethod("Category", BindingFlags.NonPublic | BindingFlags.Static)!;
foreach (var preference in new[] { UiLanguage.English, UiLanguage.SimplifiedChinese, UiLanguage.TraditionalChinese })
{
    new RevealStarMapSettings { Language = preference }.OnOptionsChanged();
    var keys = new[] { "map", "canvas", "export", "preferences" }.Select(name => (string)category.Invoke(null, new object[] { name })!).ToArray();
    Check(keys.SequenceEqual(keys.OrderBy(k => k)) && keys.Select(k => Strings.Get(k).String).All(s => !s.StartsWith("STRINGS.")),
        preference + " options keep Starmap, Canvas, Map export, Preferences order with native labels");
}

Console.WriteLine($"{checks} managed integration checks passed. Unity rendering, dialogs and live rocket flight require in-game testing.");
record SurveyCell(int R, int Q, float Points);

[KSerialization.SerializationConfig(KSerialization.MemberSerialization.OptIn)]
class LegacyPreferences
{
    [KSerialization.Serialize] public bool notificationShown = true;
    [KSerialization.Serialize] public int previewMode = 2;
    [KSerialization.Serialize] public bool permanentSurveyConfirmed = true;
    [KSerialization.Serialize] public int cameraSafetyVersion = 2;
}

[KSerialization.SerializationConfig(KSerialization.MemberSerialization.OptIn)]
class CurrentPreviewState
{
    [KSerialization.Serialize] public int previewMode = -1;
    [KSerialization.Serialize] public int cameraSafetyVersion = -1;
}

[HarmonyLib.HarmonyPatch(typeof(string), "DefinitelyMissingNativeMethodForIsolationTest")]
class BrokenPatchFixture
{
    static void Postfix() { }
}
