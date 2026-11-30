using System.Reflection;
using HarmonyLib;

namespace GGBH.Compat;

/// <summary>
/// Per-patch-class tolerance for <see cref="Harmony.PatchAll(Assembly)"/>.
///
/// Some Mods are built against a different game build and annotate a patch class with a
/// target type this client does not ship. Harmony decodes those attributes eagerly, so a
/// single unresolvable <c>[HarmonyPatch(typeof(X))]</c> aborts the whole assembly and no
/// patch lands at all. Observed on MOD_Tc85Yz: <c>TypeLoadException: Could not load type
/// UINPCInfoProperty, Assembly-CSharp</c> while decoding custom attribute, thrown from
/// <c>HarmonyMethodExtensions.GetFromType</c> inside <c>Harmony.PatchAll</c>.
///
/// The game dump and the interop assembly both contain no such type, so the class cannot
/// be honoured here. Replacing PatchAll with the same loop plus per-class isolation keeps
/// every resolvable patch working, which is what the original launcher effectively does.
/// </summary>
internal static class HarmonyTolerance
{
    private static bool installed;

    internal static void Install()
    {
        if (installed) return;
        installed = true;
        try
        {
            var target = AccessTools.Method(typeof(Harmony), nameof(Harmony.PatchAll), new[] { typeof(Assembly) });
            if (target == null)
            {
                GameApi.Log("harmony tolerance: Harmony.PatchAll(Assembly) not found");
                return;
            }
            var harmony = new Harmony("GGBH.Bridge.HarmonyTolerance");
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(HarmonyTolerance), nameof(PatchAllTolerant)));
            GameApi.Log("harmony tolerance installed on Harmony.PatchAll(Assembly)");
        }
        catch (Exception e) { GameApi.Log("harmony tolerance install failed: " + e); }
    }

    private static bool PatchAllTolerant(Harmony __instance, Assembly __0)
    {
        var applied = 0;
        var skipped = new List<string>();
        var empty = 0;
        foreach (var type in LoadableTypes(__0))
        {
            List<HarmonyMethod> methods;
            try { methods = HarmonyMethodExtensions.GetFromType(type); }
            catch (Exception e)
            {
                skipped.Add($"{type.FullName} [{e.GetType().Name}: {e.Message.Split('\n')[0]}]");
                continue;
            }
            if (methods == null || methods.Count == 0) { empty++; continue; }
            try
            {
                var patched = __instance.CreateClassProcessor(type).Patch();
                if (patched != null && patched.Count > 0) applied += patched.Count;
            }
            catch (Exception e)
            {
                skipped.Add($"{type.FullName} [{e.GetType().Name}: {e.Message.Split('\n')[0]}]");
            }
        }
        GameApi.Log($"harmony PatchAll tolerant: assembly={__0.GetName().Name}; patched methods={applied}; unattributed types={empty}; skipped classes={skipped.Count}");
        foreach (var entry in skipped) GameApi.Log("harmony patch class skipped: " + entry);
        return false;
    }

    private static Type[] LoadableTypes(Assembly assembly)
    {
        try { return assembly.GetTypes(); }
        catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t != null).ToArray(); }
    }
}
