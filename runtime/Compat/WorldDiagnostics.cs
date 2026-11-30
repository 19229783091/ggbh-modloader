using System.Reflection;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace GGBH.Compat;

internal static class WorldDiagnostics
{
    private static bool installed;
    private static Application.LogCallback? callback;
    private static int messages;
    [ThreadStatic] private static bool logging;

    internal static void Install()
    {
        if (installed) return;
        installed = true;
        // Crash evidence: exit-info shows the first SIGSEGV (status=11) at 22:13:48,
        // while every exit before v9 (21:40-22:05) was a normal system/package kill.
        // v9 introduced this diagnostics layer: a Unity log callback plus 21 Harmony
        // patches on hot game methods (including SceneGame.OnLog). It is scaffolding,
        // not a compatibility fix, so it stays off unless explicitly requested.
        if (Environment.GetEnvironmentVariable("GGBH_DIAGNOSTICS") != "1")
        {
            GameApi.Log("world diagnostics disabled; set GGBH_DIAGNOSTICS=1 to enable");
            return;
        }
        try
        {
            callback = DelegateSupport.ConvertDelegate<Application.LogCallback>((Action<string, string, LogType>)UnityLog);
            Application.add_logMessageReceived(callback);
            GameApi.Log("world diagnostics: Unity log callback registered");
        }
        catch (Exception e) { GameApi.Log("world diagnostics log registration failed: " + e); }
        var harmony = new Harmony("GGBH.Bridge.WorldDiagnostics");
        var assembly = typeof(WorldMgr).Assembly;
        var hooks = new Dictionary<string, string[]>
        {
            ["WorldMgr"] = new[] { "CreateWorld", "InitMap", "InitMapData", "InitPlayerData", "IntoWorld" },
            ["UICreatePlayer"] = new[] { "OnOkClick", "IntoData", "CreateGameInfo" },
            ["UILoadingCreateGame"] = new[] { "Init", "DestroyUI" },
            ["MapCreateTool"] = new[] { "Create", "CreateArea", "CreateAreaLine", "CreateCommonArea", "CreateBuild", "CreateTerrainSpecial", "CreateCmd", "CreatePlayerPoint", "SetLinePoints" },
            ["WorldSpecialModNpcAddWorld"] = new[] { "InitNpc" },
            ["DataWorld"] = new[] { "InitData" }
        };
        var count = 0;
        foreach (var entry in hooks)
        {
            var type = assembly.GetType(entry.Key);
            if (type == null) continue;
            foreach (var name in entry.Value)
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static).Where(m => m.Name == name && !m.IsGenericMethod))
            {
                try
                {
                    harmony.Patch(method, prefix: new HarmonyMethod(typeof(WorldDiagnostics), nameof(Enter)),
                        postfix: new HarmonyMethod(typeof(WorldDiagnostics), nameof(Returned)),
                        finalizer: new HarmonyMethod(typeof(WorldDiagnostics), nameof(Failed)));
                    count++;
                }
                catch (Exception e) { GameApi.Log("world diagnostic patch failed: " + method + ": " + e); }
            }
        }
        try
        {
            var text = AccessTools.Method(typeof(UILoadingCreateGame), "CreateText");
            if (text != null) harmony.Patch(text, prefix: new HarmonyMethod(typeof(WorldDiagnostics), nameof(LoadingText)));
            var progress = AccessTools.Method(typeof(UILoadingCreateGame), "SetValue");
            if (progress != null) harmony.Patch(progress, prefix: new HarmonyMethod(typeof(WorldDiagnostics), nameof(LoadingProgress)));
            var log = AccessTools.Method(typeof(SceneGame), "OnLog");
            if (log != null) harmony.Patch(log, prefix: new HarmonyMethod(typeof(WorldDiagnostics), nameof(SceneLog)));
        }
        catch (Exception e) { GameApi.Log("world UI diagnostic patch failed: " + e); }
        GameApi.Log("world diagnostics installed; stage hooks=" + count);
    }

    private static void LoadingText(string __0) => GameApi.Log("world loading text: " + __0);
    private static void LoadingProgress(float __0, float __1) => GameApi.Log($"world loading progress: value={__0}; duration={__1}");
    private static void SceneLog(string __0, string __1, LogType __2) => UnityLog(__0, __1, __2);

    private static void Enter(MethodBase __originalMethod)
        => GameApi.Log("world stage enter: " + __originalMethod.DeclaringType?.FullName + "." + __originalMethod.Name);
    private static void Returned(MethodBase __originalMethod)
        => GameApi.Log("world stage returned: " + __originalMethod.DeclaringType?.FullName + "." + __originalMethod.Name);
    private static void Failed(MethodBase __originalMethod, Exception? __exception)
    {
        if (__exception != null) GameApi.Log("world stage exception: " + __originalMethod.DeclaringType?.FullName + "." + __originalMethod.Name + ": " + __exception);
    }
    private static void UnityLog(string condition, string trace, LogType type)
    {
        if (logging) return;
        if (type == LogType.Log && Interlocked.Increment(ref messages) > 1000) return;
        try
        {
            logging = true;
            GameApi.Log("Unity[" + type + "] " + condition + (string.IsNullOrEmpty(trace) ? "" : "\n" + trace));
        }
        finally { logging = false; }
    }
}
