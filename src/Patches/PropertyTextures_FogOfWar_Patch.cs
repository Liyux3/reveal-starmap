using System;
using System.Reflection;
using HarmonyLib;
using RevealStarMap.Runtime;
using RevealStarMap.State;

namespace RevealStarMap.Patches;

internal static class PropertyTextures_FogOfWar_Patch
{
    private delegate void Writer(TextureRegion region, int x0, int y0, int x1, int y1);
    private static readonly Type[] Signature = { typeof(TextureRegion), typeof(int), typeof(int), typeof(int), typeof(int) };
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    internal static bool Available { get; private set; }

    // U59 dispatches a static method. U60 caches a delegate before the mod loads, so
    // wrap that exact callback instead of patching the name of a compiler-generated lambda.
    internal static MemberInfo? ResolveWriter(Type owner)
    {
        const string name = "UpdateFogOfWar";
        MethodInfo? method = owner.GetMethod(name, Static, null, Signature, null);
        if (method?.ReturnType == typeof(void)) return method;
        FieldInfo? field = owner.GetField(name, Static);
        if (field == null || field.IsInitOnly || !typeof(Delegate).IsAssignableFrom(field.FieldType)) return null;
        return field.FieldType.GetMethod("Invoke", Signature)?.ReturnType == typeof(void) ? field : null;
    }

    internal static void Install(Harmony harmony)
    {
        if (Available) return;
        try
        {
            MemberInfo? writer = ResolveWriter(typeof(PropertyTextures));
            if (writer is MethodInfo method)
                harmony.Patch(method, postfix: new HarmonyMethod(typeof(PropertyTextures_FogOfWar_Patch), nameof(Overlay)));
            else if (writer is FieldInfo field && field.GetValue(null) is Delegate previous)
                WrapWriter(field, previous);
            else
                throw new MissingMemberException("PropertyTextures.UpdateFogOfWar");
            Available = true;
            Debug.Log($"{RevealStarMapMod.Tag} Terrain preview: {writer.MemberType}.");
        }
        catch (Exception e)
        {
            Debug.LogWarning($"{RevealStarMapMod.Tag} Terrain preview unavailable: {e}");
        }
    }

    private static void WrapWriter(FieldInfo field, Delegate previous)
    {
        // Bind the delegate's Invoke, preserving the complete previous invocation list.
        var original = (Writer)Delegate.CreateDelegate(typeof(Writer), previous, previous.GetType().GetMethod("Invoke"));
        Writer wrapper = (region, x0, y0, x1, y1) =>
        {
            original(region, x0, y0, x1, y1);
            Overlay(region, x0, y0, x1, y1);
        };
        field.SetValue(null, Delegate.CreateDelegate(field.FieldType, wrapper.Target, wrapper.Method));
    }

    // Preserve the native writer and earlier mods' contributions outside our target.
    // This runs on texture workers: no Unity object lookups or mutable mode/ID pairs.
    private static void Overlay(TextureRegion __0, int __1, int __2, int __3, int __4)
    {
        PreviewTarget target = RevealSessionCoordinator.Target;
        if (!target.UsesCamera) return;
        bool all = target == PreviewTarget.Canvas;
        for (int y = __2; y <= __4; y++)
            for (int x = __1; x <= __3; x++)
            {
                int cell = Grid.XYToCell(x, y);
                if (!Grid.IsValidCell(cell)) continue;
                int world = Grid.WorldIdx[cell];
                if (!all && world != target.WorldId) continue;
                // Unallocated rows contain the red "outside world" debug texture.
                __0.SetBytes(x, y, world == byte.MaxValue ? (byte)0 : byte.MaxValue);
            }
    }
}
