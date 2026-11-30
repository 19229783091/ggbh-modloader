using System.Diagnostics;
using System.Reflection;
using HarmonyLib;

namespace GGBH.Compat;

/// <summary>
/// Minimal world-creation stage logger. Unlike WorldDiagnostics it does not touch Unity's log
/// callback and only wraps a handful of stage boundaries, so it is safe to leave enabled while
/// reproducing a hang. Reports enter/exit with elapsed time and any exception; it never skips
/// the original method. Enabled when ModExportData/ModBridge/world-stage.on exists.
/// </summary>
internal static class WorldStageProbe
{
    private static bool installed;
    private static readonly Dictionary<string, Stopwatch> Running = new(StringComparer.Ordinal);

    internal static void Install()
    {
        if (installed) return;
        installed = true;
        try
        {
            var root = Environment.GetEnvironmentVariable("GGBH_MOD_ROOT");
            var marker = string.IsNullOrEmpty(root) ? null : Path.Combine(root, "ModBridge", "world-stage.on");
            if (marker == null || !File.Exists(marker)) return;
            var harmony = new Harmony("GGBH.Bridge.WorldStage");
            var patched = 0;
            patched += PatchAll(harmony, typeof(WorldMgr), "CreateWorld", "InitMap", "InitMapData", "InitPlayerData", "IntoWorld");
            patched += PatchAll(harmony, typeof(MapCreateTool), "Create", "CreateArea", "CreateBuild", "CreateTerrainSpecial");
            patched += PatchAll(harmony, typeof(WorldSpecialModNpcAddWorld), "InitNpc");
            patched += PatchAll(harmony, typeof(DataWorld), "InitData");
            GameApi.Log("world stage probe installed; hooks=" + patched);
        }
        catch (Exception e) { GameApi.Log("world stage probe failed: " + e); }
    }

    /// <summary>Mod types only exist after their assembly is loaded.</summary>
    internal static void AfterModsLoaded()
    {
        try
        {
            var root = Environment.GetEnvironmentVariable("GGBH_MOD_ROOT");
            var marker = string.IsNullOrEmpty(root) ? null : Path.Combine(root, "ModBridge", "world-stage.on");
            if (marker == null || !File.Exists(marker)) return;
            var harmony = new Harmony("GGBH.Bridge.WorldStage.Mod");
            var patched = 0;
            foreach (var name in new[] { "MOD_Tc85Yz.Brothel", "MOD_Tc85Yz.BringUp", "MOD_Tc85Yz.Birth", "MOD_Tc85Yz.NpcSettings" })
            {
                var type = AccessTools.TypeByName(name);
                if (type == null) continue;
                patched += PatchAll(harmony, type, "InitBuilding", "OnMonthEnd", "HandleMonthStart", "Init", "OnMonthStart");
            }
            GameApi.Log("world stage probe (mod) installed; hooks=" + patched);
        }
        catch (Exception e) { GameApi.Log("world stage probe (mod) failed: " + e.Message); }
    }

    private static int PatchAll(Harmony harmony, Type type, params string[] names)
    {
        var count = 0;
        foreach (var name in names)
        foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static).Where(m => m.Name == name && !m.IsGenericMethod))
        {
            try
            {
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(WorldStageProbe), nameof(Enter)),
                    postfix: new HarmonyMethod(typeof(WorldStageProbe), nameof(Exit)),
                    finalizer: new HarmonyMethod(typeof(WorldStageProbe), nameof(Failed)));
                count++;
            }
            catch (Exception e) { GameApi.Log("world stage patch failed: " + method.DeclaringType?.Name + "." + method.Name + ": " + e.Message); }
        }
        return count;
    }

    private static string Key(MethodBase method) => (method.DeclaringType?.Name ?? "?") + "." + method.Name;

    private static void Enter(MethodBase __originalMethod)
    {
        var key = Key(__originalMethod);
        Running[key] = Stopwatch.StartNew();
        GameApi.Log("world stage enter: " + key);
    }

    private static void Exit(MethodBase __originalMethod)
    {
        var key = Key(__originalMethod);
        if (Running.TryGetValue(key, out var watch))
        {
            Running.Remove(key);
            GameApi.Log($"world stage returned: {key}; elapsed={watch.ElapsedMilliseconds}ms");
        }
        else GameApi.Log("world stage returned: " + key);
    }

    private static void Failed(MethodBase __originalMethod, Exception __exception)
    {
        if (__exception != null) GameApi.Log("world stage exception: " + Key(__originalMethod) + ": " + __exception);
    }
}
