using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using KMod;
using PeterHan.PLib.Core;
using PeterHan.PLib.Options;
using RevealStarMap.Patches;
using UnityEngine;

namespace RevealStarMap;

public sealed class RevealStarMapMod : UserMod2
{
    internal const string ModId = "liyux.RevealStarMap";
    internal const string ModName = "Reveal StarMap";
    internal static string Tag => $"[{ModName}]";
    internal static readonly List<string> Skipped = new List<string>();

    internal static void PatchTypes(Harmony harmony, IEnumerable<Type> types, ICollection<string> skipped)
    {
        foreach (Type type in types)
        {
            if (type.GetCustomAttributes(typeof(HarmonyAttribute), true).Length == 0) continue;
            try { harmony.CreateClassProcessor(type).Patch(); }
            catch (Exception error)
            {
                skipped.Add(type.Name);
                Debug.LogWarning($"{Tag} Skipped {type.Name}: {error.GetBaseException().Message}");
            }
        }
    }

    public override void OnLoad(Harmony harmony)
    {
        Skipped.Clear();
        PatchTypes(harmony, AccessTools.GetTypesFromAssembly(assembly), Skipped);
        PropertyTextures_FogOfWar_Patch.Install(harmony);
        CanvasZonePreview.Install(harmony);
        PreviewLighting.Install(harmony);
        PUtil.InitLibrary();
        new POptions().RegisterOptions(this, typeof(RevealStarMapSettings));
        RevealStarMapSettingsManager.Reload();
        Debug.Log($"{Tag} Loaded.");
    }
}
